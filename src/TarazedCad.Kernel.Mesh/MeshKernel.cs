using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>
/// Dependency-free geometry kernel. A shape is an immutable closed triangle mesh with a face id per triangle and
/// analytic surface metadata per face (plane/cylinder/cone/sphere/torus). Curved surfaces are faceted at
/// <see cref="ChordTolerance"/>; the tessellation resolution is therefore fixed when a shape is created
/// (<see cref="TessellationOptions"/> are accepted but ignored by <see cref="Tessellate"/>).
/// There is no exact B-rep: no ExactBrep/FilletAny/ChamferAny/Offset capabilities.
/// </summary>
public sealed partial class MeshKernel : IGeometryKernel
{
    private readonly Func<string, TessellationOptions, ImportedDocument>? _stepImporter;
    private readonly Action<string, IReadOnlyList<ExportItem>>? _stepExporter;

    public MeshKernel(Func<string, TessellationOptions, ImportedDocument>? stepImporter = null,
                      Action<string, IReadOnlyList<ExportItem>>? stepExporter = null)
    {
        _stepImporter = stepImporter;
        _stepExporter = stepExporter;
    }

    /// <summary>Maximum chordal deviation (mm) used when faceting curved surfaces of new shapes.</summary>
    public double ChordTolerance { get; init; } = 0.02;

    public string Name => "Mesh kernel (pure C#)";

    public KernelCaps Capabilities
    {
        get
        {
            var c = KernelCaps.Primitives | KernelCaps.Extrude | KernelCaps.ExtrudeTaper | KernelCaps.Revolve | KernelCaps.Sweep
                    | KernelCaps.Loft | KernelCaps.Booleans | KernelCaps.FilletStraight | KernelCaps.ChamferStraight | KernelCaps.FilletCurved
                    | KernelCaps.Shell | KernelCaps.Draft | KernelCaps.Split | KernelCaps.FromMesh | KernelCaps.Serialize
                    | KernelCaps.FaceProfile;
            if (_stepImporter != null) c |= KernelCaps.StepImport;
            if (_stepExporter != null) c |= KernelCaps.StepExport;
            return c;
        }
    }

    public void Dispose() { }

    // ------------------------------------------------------------------ helpers

    internal MeshSolid S(Shape shape)
    {
        if (shape is MeshSolid m && ReferenceEquals(m.Owner, this)) return m;
        if (shape is MeshSolid other && other.Owner.GetType() == typeof(MeshKernel)) return other; // another mesh kernel instance: shapes are plain data
        throw new KernelException("Shape was not created by the mesh kernel.");
    }

    /// <summary>Weld tolerance for a shape with the given bounds.</summary>
    /// <remarks>1e-7 of the bounds diagonal, never below 1e-7 mm (a 100 mm part welds points within 1e-5 mm).</remarks>
    internal static double WeldTol(Box3d b) => Math.Max(1e-9, (b.IsEmpty ? 1.0 : Math.Max(1.0, b.Diagonal)) * 1e-7);

    /// <summary>Largest angle one facet of a circular feature may span (5°).</summary>
    internal const double MaxArcStep = 5 * Math.PI / 180;

    /// <summary>
    /// Facet count for an arc of <paramref name="radius"/> (mm) and <paramref name="sweep"/>
    /// (radians): enough to keep the chord error within <see cref="ChordTolerance"/> and
    /// each facet within <see cref="MaxArcStep"/>, clamped to [min, 720].
    /// </summary>
    internal int Segments(double radius, double sweep, int min = 8) =>
        Math.Clamp(Math.Max(Curve2d.ArcSegments(radius, sweep, ChordTolerance, min, 720), (int)Math.Ceiling(Math.Abs(sweep) / MaxArcStep)), min, 720);

    internal MeshSolid Empty() => new(this, Array.Empty<Vec3d>(), Array.Empty<int>(), Array.Empty<int>(), Array.Empty<FaceInfo>());

    // ------------------------------------------------------------------ query

    public ShapeMesh Tessellate(Shape shape, TessellationOptions options) => S(shape).DisplayMesh.Clone();

    public Box3d Bounds(Shape shape) => S(shape).Bounds;

    public int FaceCount(Shape shape) => S(shape).FaceCount;

    public int EdgeCount(Shape shape) => S(shape).Topology.Edges.Count;

    public bool IsValid(Shape shape, out string? problem)
    {
        var s = S(shape);
        problem = null;
        if (s.IsEmpty) { problem = "Shape is empty."; return false; }
        var t = s.Topology;
        if (t.OpenEdges > 0) { problem = $"Mesh is not closed ({t.OpenEdges} open edges)."; return false; }
        if (t.NonManifoldEdges > 0) { problem = $"Mesh has {t.NonManifoldEdges} non-manifold edges."; return false; }
        if (t.MisorientedEdges > 0) { problem = $"Mesh is inconsistently oriented ({t.MisorientedEdges} edges)."; return false; }
        var v = s.SignedVolume();
        if (!(v > 1e-12)) { problem = $"Shape has non-positive volume ({v:G6})."; return false; }
        return true;
    }

    public MassProperties MassProperties(Shape shape) => MassCalc.Compute(S(shape));

    // ------------------------------------------------------------------ transform / compound / solids

    public Shape Transform(Shape shape, Mat4d matrix)
    {
        var s = S(shape);
        // The transform is "uniform" (rotation, translation, mirror and one scale factor)
        // when its three axis columns have equal lengths and are mutually perpendicular (to
        // 1e-9 relative); only then do circles stay circles and the analytic face metadata
        // can be carried over. A mirroring matrix reverses winding, so triangles are flipped.
        var ax = matrix.AxisX; var ay = matrix.AxisY; var az = matrix.AxisZ;
        double lx = ax.Length, ly = ay.Length, lz = az.Length;
        if (lx < 1e-12 || ly < 1e-12 || lz < 1e-12) throw new KernelException("Transform is singular.");
        double scale = Math.Pow(lx * ly * lz, 1.0 / 3.0);
        bool uniform = Math.Abs(lx - ly) <= 1e-9 * scale && Math.Abs(ly - lz) <= 1e-9 * scale
                       && Math.Abs(Vec3d.Dot(ax, ay)) <= 1e-9 * lx * ly && Math.Abs(Vec3d.Dot(ax, az)) <= 1e-9 * lx * lz
                       && Math.Abs(Vec3d.Dot(ay, az)) <= 1e-9 * ly * lz;
        var pos = new Vec3d[s.P.Length];
        for (int i = 0; i < pos.Length; i++) pos[i] = matrix.TransformPoint(s.P[i]);
        var tris = (int[])s.T.Clone();
        if (matrix.IsMirroring)
            for (int t = 0; t < tris.Length; t += 3) (tris[t + 1], tris[t + 2]) = (tris[t + 2], tris[t + 1]);
        var faces = new FaceInfo[s.Faces.Length];
        for (int f = 0; f < faces.Length; f++) faces[f] = s.Faces[f].Transformed(matrix, uniform, scale);
        return new MeshSolid(this, pos, tris, (int[])s.TF.Clone(), faces);
    }

    public Shape Compound(IReadOnlyList<Shape> shapes)
    {
        if (shapes.Count == 0) throw new KernelException("Compound needs at least one shape.");
        if (shapes.Count == 1) return S(shapes[0]);
        return SolidOps.Concat(this, shapes.Select(S).ToList());
    }

    public IReadOnlyList<Shape> Solids(Shape shape)
    {
        var s = S(shape);
        var topo = s.Topology;
        if (topo.ComponentCount <= 1) return new[] { (Shape)s };
        int nc = topo.ComponentCount;
        var comps = new List<int>[nc];
        for (int c = 0; c < nc; c++) comps[c] = new List<int>();
        for (int t = 0; t < s.TriangleCount; t++) comps[topo.Component[t]].Add(t);
        var parts = new MeshSolid[nc];
        var vol = new double[nc];
        for (int c = 0; c < nc; c++)
        {
            parts[c] = SolidOps.Extract(this, s, comps[c]);
            vol[c] = parts[c].SignedVolume();
        }
        // Cavity shells (negative volume) belong to the smallest enclosing positive component.
        var owner = new int[nc];
        for (int c = 0; c < nc; c++)
        {
            owner[c] = c;
            if (vol[c] >= 0) continue;
            double best = double.MaxValue;
            var probe = parts[c].P[parts[c].T[0]];
            for (int o = 0; o < nc; o++)
            {
                if (vol[o] <= 0 || vol[o] >= best) continue;
                if (!parts[o].Bounds.Contains(probe)) continue;
                if (Inside.Contains(parts[o], probe)) { best = vol[o]; owner[c] = o; }
            }
        }
        var result = new List<Shape>();
        for (int c = 0; c < nc; c++)
        {
            if (owner[c] != c) continue;
            var group = Enumerable.Range(0, nc).Where(x => owner[x] == c).ToList();
            result.Add(group.Count == 1 ? parts[c] : SolidOps.Concat(this, group.Select(g => parts[g]).ToList()));
        }
        return result;
    }
}
