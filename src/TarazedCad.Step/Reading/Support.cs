using System.Collections.Concurrent;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;
using TarazedCad.Step.Geometry;

namespace TarazedCad.Step.Reading;

/// <summary>Thread-safe collector that aggregates repeated warnings into one line each.</summary>
internal sealed class WarningSink
{
    private readonly ConcurrentDictionary<string, int> _counts = new();
    public void Add(string message) => _counts.AddOrUpdate(message, 1, (_, c) => c + 1);
    public List<string> Summarize() =>
        _counts.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value > 1 ? $"{kv.Key} (x{kv.Value})" : kv.Key).ToList();
}

/// <summary>Colour assigned to STEP items (solids, shells, faces) by styled items. Colours are linear.</summary>
internal sealed class StyleMap
{
    public readonly Dictionary<long, ColorRgba> Colors = new();
    public ColorRgba? Get(long id) => Colors.TryGetValue(id, out var c) ? c : null;
}

/// <summary>
/// An EDGE_CURVE shared by the faces that use it: end vertices, the sampled points (from A to B), curve kind and
/// geometry for the mesh edge, and the faces it bounds.
/// </summary>
internal sealed class EdgeInfo
{
    public long Id;
    public Vec3d A, B;
    public StepEntityRef? Entity;
    public Vec3d[] Pts = Array.Empty<Vec3d>();
    public CurveKind Kind = CurveKind.Line;
    public Vec3d Origin, Dir;
    public double Radius;
    // The edge's curve is a SEAM_CURVE: the line where a periodic face (a cylinder, say) closes on itself.
    public bool SeamGeometry;
    public readonly List<int> Faces = new();
    // Index in ShapeMesh.Edges once emitted (-1 = not yet).
    public int MeshIndex = -1;
}

/// <summary>Holder to avoid a dependency cycle in this file; the entity is only needed during sampling.</summary>
internal sealed class StepEntityRef
{
    public readonly Parsing.StepEntity E;
    public StepEntityRef(Parsing.StepEntity e) { E = e; }
}

/// <summary>
/// A face boundary: oriented edges (EDGE_LOOP), a point list (POLY_LOOP, faceted B-reps) or a single vertex
/// (VERTEX_LOOP, e.g. the apex of a cone).
/// </summary>
internal sealed class LoopDef
{
    public List<(EdgeInfo Edge, bool Fwd)>? Edges;
    public Vec3d[]? Poly;
    public bool Outer;
    public bool VertexOnly;
}

/// <summary>
/// One face: its surface (null for faceted or unsupported faces), same_sense, the flips gathered from ORIENTED_FACE and
/// oriented shells, its boundary loops and colour.
/// </summary>
internal sealed class FaceDef
{
    public long Id;
    public string Name = "";
    public Surface3? Surf;
    public bool UnsupportedSurface;
    public bool Sense = true;
    public bool Flip;
    public List<LoopDef> Loops = new();
    public ColorRgba? Color;
}

/// <summary>Triangles of one face before assembly: points (file units), unit normals and indices.</summary>
internal sealed class FaceMesh
{
    public List<Vec3d> P = new();
    public List<Vec3d> N = new();
    public List<int> I = new();
}
