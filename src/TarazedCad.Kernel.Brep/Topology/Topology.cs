using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// Topology: how the pieces of a solid are connected.
//
//   Solid   a closed skin of faces around a volume
//   Face    a piece of one surface, cut out by its boundary loops
//   Loop    a closed chain of coedges (the outer boundary, or the rim of a hole in the face)
//   Coedge  one face's use of an edge: which way the loop runs along it, and where the edge lies in that face's
//           (u, v) plane
//   Edge    a piece of a curve between two vertices, shared by the two faces that meet there
//   Vertex  a point where edges end
//
// Conventions (the same as OpenCascade's, so shapes can be handed over unchanged):
//  * A loop is stored the way it runs in the (u, v) plane of its face: the outer loop counter-clockwise, holes
//    clockwise, so the face's inside is always on the left. This is relative to the surface's natural normal.
//  * Face.Sense says whether the outside of the solid is on the natural normal's side (true) or the other side.
//  * A coedge's pcurve uses the edge's own parameter: the surface at Pcurve(t) is the edge's curve at t.
//  * A surface that closes on itself (a cylinder's side) is cut open along a seam: one edge used twice by the same
//    face, once at u = 0 and once at u = 2π.
//  * Where a surface shrinks to a point (a sphere's pole, a cone's tip) the loop has a degenerate edge: no curve, just
//    the vertex, with a pcurve along the collapsed side of the (u, v) rectangle.
//
// All of these objects are immutable once a shape is built. Operations make new ones.

public sealed class Vertex
{
    public Vec3d P { get; }
    public Vertex(Vec3d p) { P = p; }
}

public sealed class Edge
{
    /// <summary>The edge's curve; null for a degenerate edge (a pole or tip).</summary>
    public Curve3? Curve { get; }
    /// <summary>Parameter range on the curve, T0 &lt; T1; the edge runs from V0 at T0 to V1 at T1.</summary>
    public double T0 { get; }
    public double T1 { get; }
    public Vertex V0 { get; }
    public Vertex V1 { get; }
    public bool IsDegenerate => Curve == null;
    /// <summary>
    /// How far (in mm) the edge's curve may be from the surfaces of its two faces: 0 for nearly every edge this
    /// kernel makes itself, which lies on both to within the modelling tolerance. More than that on an edge read
    /// from a file whose faces do not quite meet where the file says they do (see StepIn.cs): the edge is then kept
    /// where the file has it, and this is the widest gap measured along it. And on an edge of one body that a
    /// boolean has put into the faces of another, where the two bodies' edges ran along each other a little
    /// further apart than the tolerance (see Booleans, "strays"). The validity check allows such an edge that much.
    /// </summary>
    public double Slack { get; }

    public Edge(Curve3? curve, double t0, double t1, Vertex v0, Vertex v1, double slack = 0)
    {
        if (!(t1 > t0)) throw new ArgumentException("Edge: the parameter range must increase.");
        Curve = curve; T0 = t0; T1 = t1; V0 = v0; V1 = v1; Slack = slack;
    }

    /// <summary>A stretch of this edge between two corners: the same curve, as loose as the whole.</summary>
    public Edge Part(double t0, double t1, Vertex v0, Vertex v1) => new(Curve, t0, t1, v0, v1, Slack);

    public Vec3d At(double t) => Curve?.At(t) ?? V0.P;

    /// <summary>The edge's box, kept once it has been worked out (see Bounds.Of): an edge never changes.</summary>
    internal Box3d? Box;
}

public sealed class Coedge
{
    public Edge Edge { get; }
    /// <summary>True when the loop runs along the edge from T0 to T1.</summary>
    public bool Forward { get; }
    /// <summary>The edge in the face's (u, v) plane, by the edge's parameter.</summary>
    public Curve2 Pcurve { get; }
    public Coedge(Edge edge, bool forward, Curve2 pcurve) { Edge = edge; Forward = forward; Pcurve = pcurve; }
    public Vertex Start => Forward ? Edge.V0 : Edge.V1;
    public Vertex End => Forward ? Edge.V1 : Edge.V0;
    public Vec2d UvStart => Pcurve.At(Forward ? Edge.T0 : Edge.T1);
    public Vec2d UvEnd => Pcurve.At(Forward ? Edge.T1 : Edge.T0);
    public Coedge Reversed() => new(Edge, !Forward, Pcurve);
}

public sealed class Loop
{
    public IReadOnlyList<Coedge> Coedges { get; }
    public Loop(IEnumerable<Coedge> coedges) { Coedges = coedges.ToList(); }

    /// <summary>The same boundary run the other way.</summary>
    public Loop Reversed() => new(Coedges.Reverse().Select(c => c.Reversed()));

    /// <summary>
    /// Signed area of the loop in the (u, v) plane (positive = counter-clockwise), by Green's theorem with Gauss
    /// points along each pcurve: ½∮(u dv − v du).
    /// </summary>
    public double UvArea()
    {
        // (Worked out once: a loop never changes, and on a face with traced edges this is thousands of "where on the
        // surface is this point". It is asked when the face is made and again whenever the solid is checked.)
        if (_uvArea is { } known) return known;
        var (x, w) = Geo.GaussLegendre(8);
        double area = 0;
        foreach (var c in Coedges)
        {
            var cuts = new List<double> { c.Edge.T0 };
            cuts.AddRange(c.Pcurve.Breaks(c.Edge.T0, c.Edge.T1));
            cuts.Add(c.Edge.T1);
            // (The trace of a curve of many pieces, a spline edge from a file, is gone along as one: it is smooth
            // across its pieces' joins, and every point of it asked for is a search of the surface.)
            bool whole = c.Pcurve is ProjectedCurve2 && cuts.Count > 5;
            if (whole) cuts.RemoveRange(1, cuts.Count - 2);
            double part = 0;
            // A trace that is the whole of what was followed when it was made: from the forty-nine places it was
            // followed through, two steps at a time as the curve of the second degree through three of them (what
            // that sweeps out seen from the origin is half P0 x P2 and two thirds of (P0 - P2) x (P1 - their
            // middle)). The area is asked for which way round a loop runs and which of a face's loops is the
            // largest, and that it is good to a part in a million is more than enough; with Gauss points it was a
            // hundred and twenty-eight searches of the surface for every such edge of every face read from a file.
            if (c.Pcurve is ProjectedCurve2 followed && followed.Followed(c.Edge.T0, c.Edge.T1) is { Length: > 2 } table && table.Length % 2 == 1)
            {
                for (int i = 0; i + 2 < table.Length; i += 2)
                {
                    Vec2d p0 = table[i], p1 = table[i + 1], p2 = table[i + 2];
                    part += 0.5 * Vec2d.Cross(p0, p2) + 2.0 / 3 * Vec2d.Cross(p0 - p2, p1 - (p0 + p2) * 0.5);
                }
                area += c.Forward ? part : -part;
                continue;
            }
            for (int k = 0; k + 1 < cuts.Count; k++)
            {
                // Conics need a few panels for 8 points to be enough; so do projected curves (sine-like waves).
                int panels = c.Pcurve is Ellipse2 ? Math.Max(1, (int)Math.Ceiling((cuts[k + 1] - cuts[k]) / (Math.PI / 4))) : c.Pcurve is ProjectedCurve2 ? 16 : 1;
                for (int j = 0; j < panels; j++)
                {
                    double a = cuts[k] + (cuts[k + 1] - cuts[k]) * j / panels, b = cuts[k] + (cuts[k + 1] - cuts[k]) * (j + 1) / panels;
                    for (int i = 0; i < x.Length; i++)
                    {
                        double t = 0.5 * (a + b) + 0.5 * (b - a) * x[i];
                        var p = c.Pcurve.At(t); var d = c.Pcurve is ProjectedCurve2 traced ? traced.Deriv(t, p) : c.Pcurve.Deriv(t);
                        part += 0.5 * (b - a) * w[i] * 0.5 * (p.X * d.Y - p.Y * d.X);
                    }
                }
            }
            area += c.Forward ? part : -part;
        }
        _uvArea = area;
        return area;
    }
    private double? _uvArea;
}

public sealed class Face
{
    public Surface Surface { get; }
    /// <summary>True when the outside of the solid is on the side of the surface's natural normal.</summary>
    public bool Sense { get; }
    /// <summary>Boundary loops: the outer one counter-clockwise in (u, v), holes clockwise.</summary>
    public IReadOnlyList<Loop> Loops { get; }

    public Face(Surface surface, bool sense, IEnumerable<Loop> loops) { Surface = surface; Sense = sense; Loops = loops.ToList(); }

    /// <summary>
    /// The box of what the face's surface adds between its edges (where it bulges past them), once it has been
    /// looked for: empty where it adds nothing. Kept because looking takes thousands of points of a curved
    /// surface, and the box of a body is asked for by everything that needs to know how large the body is.
    /// </summary>
    internal Box3d? Bulge;

    /// <summary>
    /// Builds a face from loops given in any direction: the loop enclosing the most (u, v) area becomes the
    /// counter-clockwise outer loop, the others clockwise holes.
    /// </summary>
    public static Face Make(Surface surface, bool sense, IEnumerable<Loop> loops)
    {
        var list = loops.Select(l => (Loop: l, Area: l.UvArea())).ToList();
        int outer = 0;
        for (int i = 1; i < list.Count; i++) if (Math.Abs(list[i].Area) > Math.Abs(list[outer].Area)) outer = i;
        var result = new List<Loop>();
        for (int i = 0; i < list.Count; i++)
        {
            bool wantCcw = i == outer;
            result.Add(list[i].Area > 0 == wantCcw ? list[i].Loop : list[i].Loop.Reversed());
        }
        // Outer loop first.
        if (outer != 0) (result[0], result[outer]) = (result[outer], result[0]);
        return new Face(surface, sense, result);
    }

    /// <summary>Unit normal pointing out of the solid at (u, v).</summary>
    public Vec3d Outward(double u, double v) { var n = Surface.Normal(u, v); return Sense ? n : -n; }
}

/// <summary>One closed solid: the faces of its skin (outer skin and the skins of any enclosed voids together).</summary>
public sealed class Solid
{
    public IReadOnlyList<Face> Faces { get; }
    public Solid(IEnumerable<Face> faces) { Faces = faces.ToList(); }
}

/// <summary>A shape of the exact kernel: one or more solids.</summary>
public sealed class BrepShape : Shape
{
    private readonly BrepKernel _kernel;
    private string? _key;
    /// <summary>The shape's volume, area, centre and inertia once they have been measured (see MassProps.Compute).</summary>
    internal MassProperties? Measured;
    /// <summary>Each solid's own volume, in the order of <see cref="Solids"/>: measured together with <see cref="Measured"/>.</summary>
    internal double[]? SolidVolumes;
    public IReadOnlyList<Solid> Solids { get; }

    internal BrepShape(BrepKernel kernel, IEnumerable<Solid> solids) { _kernel = kernel; Solids = solids.ToList(); }

    public override IGeometryKernel Kernel => _kernel;
    /// <summary>Hash of the shape's saved form: equal shapes have equal keys.</summary>
    public override string? CacheKey => _key ??= Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(BrepFile.Write(this, compress: false)));

    /// <summary>All faces in topological order (the indices the display mesh and the modify operations use).</summary>
    public IEnumerable<Face> Faces => Solids.SelectMany(s => s.Faces);

    /// <summary>
    /// All edges, each once, in order of first use (the edge indices of the display mesh and of the modify
    /// operations). Degenerate edges are listed too: OpenCascade numbers them, and the numbers have to agree.
    /// </summary>
    public List<Edge> Edges()
    {
        var seen = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
        var list = new List<Edge>();
        foreach (var f in Faces)
            foreach (var l in f.Loops)
                foreach (var c in l.Coedges)
                    if (seen.Add(c.Edge)) list.Add(c.Edge);
        return list;
    }

    /// <summary>
    /// The shape mapped by any affine matrix. Parameters stay as they are; a mirror (negative determinant) turns every
    /// face's outside to the other side of its surface's natural normal.
    /// </summary>
    internal BrepShape Transformed(Mat4d m)
    {
        bool mirror = Det3(m) < 0;
        // (A loose edge is as loose afterwards as the matrix makes its gap: by the scale, where the matrix only
        // turns, moves and scales evenly; otherwise by no more than its three columns' lengths taken together.)
        Vec3d cx = m.TransformVector(Vec3d.UnitX), cy = m.TransformVector(Vec3d.UnitY), cz = m.TransformVector(Vec3d.UnitZ);
        double stretch = Math.Sqrt(cx.LengthSquared + cy.LengthSquared + cz.LengthSquared);
        if (Math.Abs(cx.Length - cy.Length) <= 1e-9 * cx.Length && Math.Abs(cx.Length - cz.Length) <= 1e-9 * cx.Length
            && Math.Abs(Vec3d.Dot(cx, cy)) + Math.Abs(Vec3d.Dot(cy, cz)) + Math.Abs(Vec3d.Dot(cz, cx)) <= 1e-9 * cx.LengthSquared) stretch = cx.Length;
        Dictionary<Vertex, Vertex> vmap = new(ReferenceEqualityComparer.Instance);
        Dictionary<Edge, Edge> emap = new(ReferenceEqualityComparer.Instance);
        Vertex V(Vertex v) => vmap.TryGetValue(v, out var n) ? n : vmap[v] = new Vertex(m.TransformPoint(v.P));
        Edge E(Edge e) => emap.TryGetValue(e, out var n) ? n : emap[e] = new Edge(e.Curve?.Transformed(m), e.T0, e.T1, V(e.V0), V(e.V1), e.Slack * stretch);
        // An edge's place on its face stays what it is, in the face's own (u, v). One kind of pcurve holds the
        // surface and the curve it was traced from, and is given the new ones.
        Dictionary<Curve3, Curve3> traced = new(ReferenceEqualityComparer.Instance);
        Curve3 Traced(Curve3 c, Edge of)
        {
            if (ReferenceEquals(c, of.Curve)) return E(of).Curve!;
            if (!traced.TryGetValue(c, out var moved)) traced[c] = moved = c.Transformed(m);
            return moved;
        }
        Face F(Face f)
        {
            var surface = f.Surface.Transformed(m);
            return new Face(surface, f.Sense != mirror, f.Loops.Select(l => new Loop(l.Coedges.Select(c =>
                new Coedge(E(c.Edge), c.Forward, c.Pcurve is ProjectedCurve2 trace ? trace.Carried(surface, Traced(trace.Curve, c.Edge)) : c.Pcurve)))));
        }
        return new BrepShape(_kernel, Solids.Select(s => new Solid(s.Faces.Select(F))));
    }

    internal static double Det3(Mat4d m)
    {
        var x = m.TransformVector(Vec3d.UnitX); var y = m.TransformVector(Vec3d.UnitY); var z = m.TransformVector(Vec3d.UnitZ);
        return Vec3d.Dot(Vec3d.Cross(x, y), z);
    }
}
