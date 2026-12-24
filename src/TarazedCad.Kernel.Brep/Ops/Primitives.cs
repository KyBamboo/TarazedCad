using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>Small building blocks the constructions share.</summary>
internal static class Make
{
    /// <summary>Lengths below this (mm) count as zero when deciding what a profile touches.</summary>
    public const double Tol = 1e-7;

    /// <summary>Straight edge from a to b, parameter 0 … 1.</summary>
    public static Edge Line(Vertex a, Vertex b) => new(new Line3(a.P, b.P - a.P), 0, 1, a, b);

    /// <summary>A coedge whose pcurve is the straight line of constant v (alongU) or constant u, at edge parameter t: scale·t + offset.</summary>
    public static Coedge Iso(Edge e, bool forward, bool alongU, double fixedValue, double scale = 1, double offset = 0) =>
        new(e, forward, alongU ? new Line2(new Vec2d(offset, fixedValue), new Vec2d(scale, 0)) : new Line2(new Vec2d(fixedValue, offset), new Vec2d(0, scale)));

    /// <summary>
    /// The face of surface s whose (u, v) rectangle is [u0, u1] × [v0, v1]: bottom and top run along u (their edge
    /// parameter is u), left and right along v (their parameter is v). A null bottom or top is a degenerate edge at
    /// the given vertex (a pole or tip).
    /// </summary>
    public static Face Rect(Surface s, bool sense, double u0, double u1, double v0, double v1,
        Edge? bottom, Edge right, Edge? top, Edge left, Vertex? bottomPoint = null, Vertex? topPoint = null)
    {
        bottom ??= new Edge(null, u0, u1, bottomPoint!, bottomPoint!);
        top ??= new Edge(null, u0, u1, topPoint!, topPoint!);
        return new Face(s, sense, new[] { new Loop(new[]
        {
            Iso(bottom, true, true, v0), Iso(right, true, false, u1), Iso(top, false, true, v1), Iso(left, false, false, u0),
        }) });
    }

    /// <summary>A plane through o whose natural normal is n (x fixes the u direction).</summary>
    public static PlaneSurface Plane(Vec3d o, Vec3d n, Vec3d x)
    {
        n = n.Normalized();
        x = (x - n * Vec3d.Dot(x, n)).Normalized();
        return new PlaneSurface(o, x, Vec3d.Cross(n, x));
    }

    /// <summary>Planar face bounded by loops of edges (each with the direction the loop runs along it; any loop direction).</summary>
    public static Face Planar(PlaneSurface s, bool sense, IEnumerable<IEnumerable<(Edge Edge, bool Forward)>> loops) =>
        Face.Make(s, sense, loops.Select(l => new Loop(l.Select(x => new Coedge(x.Edge, x.Forward, OnPlane(s, x.Edge.Curve!))))));

    /// <summary>The curve c (lying in the plane) in the plane's (u, v) coordinates, with the same parameter.</summary>
    public static Curve2 OnPlane(PlaneSurface s, Curve3 c)
    {
        // Coordinates of a vector in the basis X, Y (which need not be perpendicular after a shear).
        double g11 = Vec3d.Dot(s.X, s.X), g12 = Vec3d.Dot(s.X, s.Y), g22 = Vec3d.Dot(s.Y, s.Y), det = g11 * g22 - g12 * g12;
        Vec2d V(Vec3d w) { double a = Vec3d.Dot(w, s.X), b = Vec3d.Dot(w, s.Y); return new Vec2d((a * g22 - b * g12) / det, (b * g11 - a * g12) / det); }
        Vec2d P(Vec3d p) => V(p - s.O);
        return c switch
        {
            Line3 l => new Line2(P(l.P), V(l.D)),
            Ellipse3 e => new Ellipse2(P(e.O), V(e.A), V(e.B)),
            BSpline3 b => new BSpline2(b.Degree, b.Knots, b.Poles.Select(P).ToArray(), b.Weights),
            _ => throw new KernelException("Unsupported curve on a planar face."),
        };
    }

    /// <summary>
    /// The edges of one sketch loop placed on a plane, in loop order, each with whether the loop runs along it in the
    /// direction of its parameter. Consecutive edges share a vertex.
    /// </summary>
    public static List<(Edge Edge, bool Forward, Curve2d Source)> ProfileEdges(Frame3d plane, Loop2d loop)
    {
        var segs = loop.Segments;
        int n = segs.Count;
        // Vertex i is where segment i starts (= where segment i − 1 ends).
        var verts = new Vertex[n];
        for (int i = 0; i < n; i++) verts[i] = new Vertex(plane.PointAt(segs[i].Start));
        var list = new List<(Edge, bool, Curve2d)>(n);
        for (int i = 0; i < n; i++)
        {
            var s = segs[i];
            Vertex a = verts[i], b = verts[(i + 1) % n];
            Vec3d Vec(Vec2d d) => plane.VectorAt(d);
            switch (s)
            {
                case LineSeg2d:
                    list.Add((Line(a, b), true, s));
                    break;
                case ArcSeg2d arc:
                    list.Add(Conic(plane.PointAt(arc.Center), plane.XDir * arc.Radius, plane.YDir * arc.Radius, arc.StartAngle, arc.Sweep, a, b, s));
                    break;
                case CircleSeg2d c:
                    list.Add(Conic(plane.PointAt(c.Center), plane.XDir * c.Radius, plane.YDir * c.Radius, c.StartAngle, c.Clockwise ? -MathX.TwoPi : MathX.TwoPi, a, a, s));
                    break;
                case EllipseSeg2d e:
                    {
                        var major = Vec(Vec2d.FromAngle(e.Rotation, e.MajorRadius)); var minor = Vec(Vec2d.FromAngle(e.Rotation + Math.PI / 2, e.MinorRadius));
                        list.Add(Conic(plane.PointAt(e.Center), major, minor, e.StartParam, e.Sweep, a, e.IsClosed ? a : b, s));
                        break;
                    }
                case SplineSeg2d sp:
                    {
                        var curve = BSpline3.From(sp, plane.PointAt);
                        list.Add((new Edge(curve, curve.First, curve.Last, a, sp.Start.ApproxEquals(sp.End, Tol) ? a : b), true, s));
                        break;
                    }
                default: throw new KernelException($"Unsupported profile segment {s.GetType().Name}.");
            }
        }
        return list;

        // A conic from angle start, sweeping by sweep: the edge's own parameter always increases, so a clockwise
        // piece is an edge the loop runs along backwards.
        static (Edge, bool, Curve2d) Conic(Vec3d o, Vec3d major, Vec3d minor, double start, double sweep, Vertex a, Vertex b, Curve2d src)
        {
            var curve = new Ellipse3(o, major, minor);
            return sweep >= 0 ? (new Edge(curve, start, start + sweep, a, b), true, src) : (new Edge(curve, start + sweep, start, b, a), false, src);
        }
    }

    /// <summary>
    /// The same loop with a spline that closes on itself in a corner made two edges, cut at its middle (v198).
    /// </summary>
    /// <remarks>
    /// A spline drawn through points and ended on its first point comes back to it in another direction than it
    /// left: a teardrop. As one edge, the side it sweeps out is one face whose seam is a sharp corner of the body,
    /// a corner between a face and itself. Such a face cannot be moved (Shell, Offset Face, Draft): moved, its
    /// seam is no longer a line of its own surface but where the surface crosses itself. As two edges the corner
    /// is an edge between two faces like any other. A spline that closes smoothly stays one edge.
    /// </remarks>
    public static List<(Edge Edge, bool Forward, Curve2d Source)> CornerClosedInTwo(List<(Edge Edge, bool Forward, Curve2d Source)> edges)
    {
        if (!edges.Any(Cornered)) return edges;
        var list = new List<(Edge, bool, Curve2d)>();
        foreach (var x in edges)
        {
            var e = x.Edge;
            double middle = 0.5 * (e.T0 + e.T1);
            if (!Cornered(x) || ((BSpline3)e.Curve!).Part(e.T0, middle) is not { } first || ((BSpline3)e.Curve).Part(middle, e.T1) is not { } second) { list.Add(x); continue; }
            var half = new Vertex(e.Curve.At(middle));
            list.Add((new Edge(first, first.First, first.Last, e.V0, half), x.Forward, x.Source));
            list.Add((new Edge(second, second.First, second.Last, half, e.V1), x.Forward, x.Source));
        }
        return list;

        static bool Cornered((Edge Edge, bool Forward, Curve2d Source) x) =>
            x.Edge.Curve is BSpline3 c && ReferenceEquals(x.Edge.V0, x.Edge.V1) && x.Forward
            && Vec3d.Dot(c.Deriv(x.Edge.T0).Normalized(), c.Deriv(x.Edge.T1).Normalized()) < 1 - 1e-9;
    }

    /// <summary>A copy of an edge mapped by m; vertices are mapped through <paramref name="vmap"/> so shared ones stay shared.</summary>
    public static Edge Moved(Edge e, Mat4d m, Dictionary<Vertex, Vertex> vmap)
    {
        Vertex V(Vertex v) => vmap.TryGetValue(v, out var n) ? n : vmap[v] = new Vertex(m.TransformPoint(v.P));
        return new Edge(e.Curve?.Transformed(m), e.T0, e.T1, V(e.V0), V(e.V1));
    }

    public static Dictionary<Vertex, Vertex> VertexMap() => new(ReferenceEqualityComparer.Instance);
}

/// <summary>Box, cylinder, cone, sphere and torus.</summary>
internal static class Primitives
{
    public static Solid Box(Frame3d f, double sx, double sy, double sz)
    {
        if (!(sx > 0) || !(sy > 0) || !(sz > 0)) throw new KernelException("Box sizes must be positive.");
        // Corner i has bit 0 = +X, bit 1 = +Y, bit 2 = +Z.
        var v = new Vertex[8];
        for (int i = 0; i < 8; i++) v[i] = new Vertex(f.Origin + f.XDir * ((i & 1) != 0 ? sx : 0) + f.YDir * ((i & 2) != 0 ? sy : 0) + f.ZDir * ((i & 4) != 0 ? sz : 0));
        var edges = new Dictionary<(int, int), Edge>();
        // The edge between two corners, made once (from the lower corner to the higher) and used by both faces.
        (Edge, bool) E(int a, int b)
        {
            var key = a < b ? (a, b) : (b, a);
            if (!edges.TryGetValue(key, out var e)) edges[key] = e = Make.Line(v[key.Item1], v[key.Item2]);
            return (e, a < b);
        }
        // Each side: its four corners in order, and its outward normal.
        Face Side(int a, int b, int c, int d, Vec3d n, Vec3d x) =>
            Make.Planar(Make.Plane(v[a].P, n, x), true, new[] { new[] { E(a, b), E(b, c), E(c, d), E(d, a) } });
        return new Solid(new[]
        {
            Side(0, 2, 3, 1, -f.ZDir, f.XDir), Side(4, 5, 7, 6, f.ZDir, f.XDir),
            Side(0, 1, 5, 4, -f.YDir, f.XDir), Side(2, 6, 7, 3, f.YDir, f.XDir),
            Side(0, 4, 6, 2, -f.XDir, f.YDir), Side(1, 3, 7, 5, f.XDir, f.YDir),
        });
    }

    public static Solid Cylinder(Frame3d f, double r, double h)
    {
        if (!(r > 0) || !(h > 0)) throw new KernelException("Cylinder radius and height must be positive.");
        return Cone(f, r, r, h);
    }

    /// <summary>Cylinder or cone frustum (either radius may be 0: a tip).</summary>
    public static Solid Cone(Frame3d f, double r1, double r2, double h)
    {
        if (r1 < 0 || r2 < 0 || !(r1 + r2 > 0) || !(h > 0)) throw new KernelException("Cone radii must not be negative (and not both zero), the height positive.");
        Vec3d o = f.Origin, x = f.XDir, y = f.YDir, z = f.ZDir, top = o + z * h;
        var vb = new Vertex(o + x * r1); var vt = new Vertex(top + x * r2);
        bool tipBottom = r1 < Make.Tol, tipTop = r2 < Make.Tol;
        // The side: a cylinder when the radii agree, else a cone whose radius changes by (r2 − r1)/h per mm of height.
        Surface side = Math.Abs(r1 - r2) < Make.Tol ? new CylinderSurface(o, x * r1, y * r1, z) : new ConeSurface(o, x, y, z, r1, (r2 - r1) / h);
        var seam = new Edge(new Line3(vb.P, (vt.P - vb.P) / h), 0, h, vb, vt);
        Edge? bottom = tipBottom ? null : new Edge(new Ellipse3(o, x * r1, y * r1), 0, MathX.TwoPi, vb, vb);
        Edge? upper = tipTop ? null : new Edge(new Ellipse3(top, x * r2, y * r2), 0, MathX.TwoPi, vt, vt);
        var faces = new List<Face> { Make.Rect(side, true, 0, MathX.TwoPi, 0, h, bottom, seam, upper, seam, vb, vt) };
        if (bottom != null) faces.Add(Make.Planar(Make.Plane(o, -z, x), true, new[] { new[] { (bottom, true) } }));
        if (upper != null) faces.Add(Make.Planar(Make.Plane(top, z, x), true, new[] { new[] { (upper, true) } }));
        return new Solid(faces);
    }

    public static Solid Sphere(Vec3d c, double r)
    {
        if (!(r > 0)) throw new KernelException("Sphere radius must be positive.");
        Vec3d x = Vec3d.UnitX * r, y = Vec3d.UnitY * r, z = Vec3d.UnitZ * r;
        var south = new Vertex(c - z); var north = new Vertex(c + z);
        // The seam is the meridian at longitude 0, from pole to pole, with the latitude as its parameter.
        var seam = new Edge(new Ellipse3(c, x, z), -Math.PI / 2, Math.PI / 2, south, north);
        return new Solid(new[] { Make.Rect(new SphereSurface(c, x, y, z), true, 0, MathX.TwoPi, -Math.PI / 2, Math.PI / 2, null, seam, null, seam, south, north) });
    }

    public static Solid Torus(Frame3d f, double major, double minor)
    {
        if (!(minor > 0) || !(major > minor)) throw new KernelException("Torus: the tube radius must be positive and smaller than the ring radius.");
        Vec3d o = f.Origin, x = f.XDir, y = f.YDir, z = f.ZDir;
        var v = new Vertex(o + x * (major + minor));
        // Two seams through the one vertex: the tube's circle at u = 0 (parameter v) and the outer ring at v = 0
        // (parameter u).
        var tube = new Edge(new Ellipse3(o + x * major, x * minor, z * minor), 0, MathX.TwoPi, v, v);
        var ring = new Edge(new Ellipse3(o, x * (major + minor), y * (major + minor)), 0, MathX.TwoPi, v, v);
        return new Solid(new[] { Make.Rect(new TorusSurface(o, x, y, z, major, minor), true, 0, MathX.TwoPi, 0, MathX.TwoPi, ring, tube, ring, tube) });
    }
}
