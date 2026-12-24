using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>Extrude and revolve: solids swept from a sketch profile, with exact faces.</summary>
internal static class Sweeps
{
    /// <summary>
    /// Extrudes each region of the profile from <paramref name="start"/> to <paramref name="end"/> along the plane's
    /// normal. Every profile segment sweeps one side face: a line a plane, an arc or ellipse a cylinder, a spline a
    /// surface of extrusion. One solid per region.
    /// </summary>
    public static List<Solid> Extrude(PlanarProfile profile, double start, double end)
    {
        if (!(end > start)) throw new KernelException("Extrude: the end must be beyond the start.");
        if (profile.Regions.Count == 0) throw new KernelException("Extrude: the profile is empty.");
        var f0 = profile.Plane.Offset(start);
        Vec3d z = f0.ZDir; double h = end - start;
        var lift = Mat4d.Translate(z * h);
        var solids = new List<Solid>();
        foreach (var region in profile.Regions.Select(r => r.Normalized()))
        {
            var faces = new List<Face>();
            var bottomLoops = new List<List<(Edge, bool)>>(); var topLoops = new List<List<(Edge, bool)>>();
            foreach (var loop in new[] { region.Outer }.Concat(region.Holes))
            {
                var edges = Make.CornerClosedInTwo(Make.ProfileEdges(f0, loop));
                var vmap = Make.VertexMap();
                var tops = edges.Select(e => Make.Moved(e.Edge, lift, vmap)).ToList();
                faces.AddRange(ExtrudeSides(edges, z, h, vmap, tops));
                bottomLoops.Add(edges.Select(x => (x.Edge, x.Forward)).ToList());
                topLoops.Add(edges.Select((x, i) => (tops[i], x.Forward)).ToList());
            }
            faces.Add(Make.Planar(new PlaneSurface(f0), false, bottomLoops));
            faces.Add(Make.Planar(new PlaneSurface(f0.Offset(h)), true, topLoops));
            solids.Add(new Solid(faces));
        }
        return solids;
    }

    /// <summary>
    /// The side faces a loop's edges leave when they move by <paramref name="h"/> along the unit direction
    /// <paramref name="z"/> (which need not stand square to them): a line a plane, an arc or ellipse a cylinder, a
    /// spline a surface of extrusion. <paramref name="tops"/> are the edges where they arrive, one for each edge,
    /// and <paramref name="vmap"/> says for each corner which corner it arrives at.
    /// </summary>
    internal static List<Face> ExtrudeSides(List<(Edge Edge, bool Forward, Curve2d Source)> edges, Vec3d z, double h, Dictionary<Vertex, Vertex> vmap, List<Edge> tops)
    {
        var faces = new List<Face>();
        // One edge along z per profile vertex, shared by the two side faces that meet there.
        var risers = new Dictionary<Vertex, Edge>(ReferenceEqualityComparer.Instance);
        Edge Riser(Vertex v) => risers.TryGetValue(v, out var r) ? r : risers[v] = new Edge(new Line3(v.P, z), 0, h, v, vmap[v]);
        for (int i = 0; i < edges.Count; i++)
        {
            var (e, fwd, _) = edges[i];
            // In each case u is the edge's own parameter and v the height, and the natural normal is the
            // curve's direction × z: the right-hand side of the curve seen from above. The region is on the
            // left of its loops, so that side is the outside exactly when the loop runs along the edge.
            Surface s = e.Curve switch
            {
                Line3 l => new PlaneSurface(l.P, l.D, z),
                // (A cylinder where the ellipse lies square to the way it moves; moved aslant it leaves a
                // surface of extrusion like any other curve.)
                Ellipse3 c when Math.Abs(Vec3d.Dot(Vec3d.Cross(c.A, c.B).Normalized(), z)) > 1 - 1e-12 => new CylinderSurface(c.O, c.A, c.B, z),
                var other => new ExtrusionSurface(other!, z),
            };
            faces.Add(Make.Rect(s, fwd, e.T0, e.T1, 0, h, e, Riser(e.V1), tops[i], Riser(e.V0)));
        }
        return faces;
    }

    /// <summary>
    /// Revolves each region about an axis lying in the profile's plane. Every segment sweeps one face: a line a plane
    /// (square to the axis), a cylinder (parallel to it) or a cone; a circular arc a sphere (centre on the axis) or a
    /// torus; an ellipse or spline a surface of revolution. A full turn closes each face on itself along a seam; less
    /// than a full turn adds the two flat end faces.
    /// </summary>
    public static List<Solid> Revolve(PlanarProfile profile, Axis3d axis, double angle)
    {
        if (profile.Regions.Count == 0) throw new KernelException("Revolve: the profile is empty.");
        var turning = Turning.Of(profile.Plane, profile.Regions, axis, angle);
        var f = profile.Plane;
        var solids = new List<Solid>();
        foreach (var region in profile.Regions.Select(r => r.Normalized()))
        {
            var faces = new List<Face>();
            var startLoops = new List<List<(Edge, bool)>>(); var endLoops = new List<List<(Edge, bool)>>();
            foreach (var loop in new[] { region.Outer }.Concat(region.Holes))
            {
                var edges = Make.ProfileEdges(f, loop);
                faces.AddRange(RevolveSides(turning, edges, Make.VertexMap(), null, out var startLoop, out var endLoop));
                startLoops.Add(startLoop); endLoops.Add(endLoop);
            }
            if (!turning.Full)
            {
                // The end faces: the profile itself, and its turned copy. The solid lies on the side the profile moves
                // to, so the first one faces against that motion and the second with it.
                faces.Add(Make.Planar(new PlaneSurface(f), !turning.MovesAlongNormal, startLoops));
                faces.Add(Make.Planar(new PlaneSurface(turning.Turn.TransformPoint(f.Origin), turning.Turn.TransformVector(f.XDir), turning.Turn.TransformVector(f.YDir)), turning.MovesAlongNormal, endLoops));
            }
            if (faces.Count == 0) throw new KernelException("Revolve: the profile lies on the axis.");
            solids.Add(new Solid(faces));
        }
        return solids;
    }

    /// <summary>
    /// A turn of a profile about an axis in its plane, worked out once for all its edges: the axes of every surface
    /// the edges sweep, and how an arc's angle in the sketch becomes a latitude on a ball or ring.
    /// </summary>
    internal sealed class Turning
    {
        /// <summary>A point on the axis; A from the axis to the profile, C along the axis, B = C × A the way the profile moves as the angle grows.</summary>
        public Vec3d O, A, B, C;
        public double Angle;
        public bool Full, MovesAlongNormal;
        /// <summary>The profile plane's normal.</summary>
        public Vec3d Normal;
        /// <summary>
        /// An arc's angle a in the sketch is measured from the plane's X towards its Y; its latitude v on a sphere or
        /// torus is measured from A towards C. The two differ by a turn (Phi) and, when (A, C) is the mirror image of
        /// (X, Y), by direction (S).
        /// </summary>
        public double S, Phi;
        public Mat4d Turn, Local, ToLocal;
        public double Rho(Vec3d p) => Vec3d.Dot(p - O, A);
        public double Zed(Vec3d p) => Vec3d.Dot(p - O, C);

        public static Turning Of(Frame3d f, IEnumerable<Region2d> regions, Axis3d axis, double angle)
        {
            if (Math.Abs(angle) < 1e-9) throw new KernelException("Revolve: the angle is zero.");
            if (Math.Abs(angle) > MathX.TwoPi + 1e-9) throw new KernelException("Revolve: the angle is more than a full turn.");
            Vec3d zp = f.ZDir, d = axis.Direction;
            // A negative angle is a positive one about the reversed axis.
            if (angle < 0) { d = -d; angle = -angle; }
            bool full = angle > MathX.TwoPi - 1e-9;
            if (full) angle = MathX.TwoPi;
            if (Math.Abs(Vec3d.Dot(d, zp)) > 1e-9 || Math.Abs(Vec3d.Dot(axis.Origin - f.Origin, zp)) > 1e-6)
                throw new KernelException("Revolve: the axis must lie in the plane of the profile.");

            // In the profile's plane: the axis as a 2D line, and on which side of it the profile lies.
            var a2 = f.ToLocal(axis.Origin);
            var d2 = new Vec2d(Vec3d.Dot(d, f.XDir), Vec3d.Dot(d, f.YDir)).Normalized();
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (var region in regions)
                foreach (var loop in new[] { region.Outer }.Concat(region.Holes))
                    foreach (var p in loop.ToPolygon(0.01)) { double r = Vec2d.Dot(p - a2, d2.Perp()); lo = Math.Min(lo, r); hi = Math.Max(hi, r); }
            if (lo < -1e-6 && hi > 1e-6) throw new KernelException("Revolve: the profile crosses the axis.");
            var n2 = hi > -lo ? d2.Perp() : -d2.Perp();

            // Axes of every swept surface: A points from the axis to the profile, C along the axis, B = C × A is the way
            // the profile moves as the angle grows. A point at distance rho from the axis and height z along it sweeps
            // origin + rho·(cos u·A + sin u·B) + z·C.
            Vec3d o = axis.Origin, A = f.VectorAt(n2), C = d, B = Vec3d.Cross(C, A);
            var local = Mat4d.FromBasis(o, A, B, C);
            return new Turning
            {
                O = o, A = A, B = B, C = C, Angle = angle, Full = full, Normal = zp, MovesAlongNormal = Vec3d.Dot(B, zp) > 0,
                S = Vec2d.Cross(n2, d2) > 0 ? 1 : -1, Phi = n2.Angle,
                Turn = Mat4d.RotateAbout(o, d, angle), Local = local, ToLocal = local.Inverse(),
            };
        }
    }

    /// <summary>
    /// The faces a loop's edges sweep in a <see cref="Turning"/>. Every segment sweeps one face: a line a plane
    /// (square to the axis), a cylinder (parallel to it) or a cone; a circular arc a sphere (centre on the axis) or
    /// a torus; an ellipse or spline a surface of revolution. With them, the loop as it sets out and as it arrives.
    /// <paramref name="ends"/>, where given, are the edges the loop's edges arrive at (one for each, with
    /// <paramref name="vmap"/> saying which corner each corner arrives at); otherwise turned copies are made.
    /// </summary>
    internal static List<Face> RevolveSides(Turning w, List<(Edge Edge, bool Forward, Curve2d Source)> edges, Dictionary<Vertex, Vertex> vmap, List<Edge>? ends,
        out List<(Edge, bool)> startLoop, out List<(Edge, bool)> endLoop)
    {
        var faces = new List<Face>();
        Vec3d o = w.O, A = w.A, B = w.B, C = w.C, zp = w.Normal;
        double angle = w.Angle, s = w.S, phi = w.Phi;
        bool full = w.Full;
        // Vertices on the axis do not move; the others get a turned copy (less than a full turn only).
        foreach (var (e, _, _) in edges)
            foreach (var v in new[] { e.V0, e.V1 })
                if (Math.Abs(w.Rho(v.P)) < Make.Tol) vmap[v] = v;
        Vertex Turned(Vertex v) => full ? v : vmap.TryGetValue(v, out var n) ? n : vmap[v] = new Vertex(w.Turn.TransformPoint(v.P));
        // The circle (or arc) a profile vertex sweeps, shared by the faces of the two segments meeting there.
        var rings = new Dictionary<Vertex, Edge>(ReferenceEqualityComparer.Instance);
        Edge Ring(Vertex v)
        {
            if (rings.TryGetValue(v, out var r)) return r;
            double rho = w.Rho(v.P);
            return rings[v] = new Edge(new Ellipse3(o + C * w.Zed(v.P), A * rho, B * rho), 0, angle, v, Turned(v));
        }
        bool OnAxis(Vertex v) => Math.Abs(w.Rho(v.P)) < Make.Tol;
        startLoop = new List<(Edge, bool)>(); endLoop = new List<(Edge, bool)>();

        for (int index = 0; index < edges.Count; index++)
        {
            var (e, fwd, src) = edges[index];
            // A segment lying on the axis sweeps nothing; it only bounds the two end faces.
            if (e.Curve is Line3 && OnAxis(e.V0) && OnAxis(e.V1))
            {
                startLoop.Add((e, fwd)); endLoop.Add((e, fwd));
                continue;
            }
            var eEnd = full ? e : ends != null ? ends[index] : Make.Moved(e, w.Turn, vmap);
            startLoop.Add((e, fwd)); endLoop.Add((eEnd, fwd));
            double tm = 0.5 * (e.T0 + e.T1);
            // The outside at the middle of the segment: the right-hand side of the loop's direction in the
            // sketch plane (the region is on the left).
            var outward = Vec3d.Cross(e.Curve!.Deriv(tm) * (fwd ? 1 : -1), zp);

            double rho0 = w.Rho(e.V0.P), z0 = w.Zed(e.V0.P), rho1 = w.Rho(e.V1.P), z1 = w.Zed(e.V1.P);
            if (e.Curve is Line3 && Math.Abs(z1 - z0) < Make.Tol)
            {
                // A line square to the axis sweeps a flat ring or sector. Its plane's (u, v) are cartesian, so
                // the boundary is given by its edges in space and laid into the plane by projection.
                var plane = new PlaneSurface(o + C * z0, A, B);
                var loops = new List<List<(Edge, bool)>>();
                if (full)
                {
                    if (!OnAxis(e.V0)) loops.Add(new() { (Ring(e.V0), true) });
                    if (!OnAxis(e.V1)) loops.Add(new() { (Ring(e.V1), true) });
                }
                else
                {
                    var l = new List<(Edge, bool)>();
                    if (!OnAxis(e.V0)) l.Add((Ring(e.V0), true));
                    l.Add((eEnd, true));
                    if (!OnAxis(e.V1)) l.Add((Ring(e.V1), false));
                    l.Add((e, false));
                    loops.Add(l);
                }
                faces.Add(Make.Planar(plane, Vec3d.Dot(C, outward) > 0, loops));
                continue;
            }

            // Every other segment sweeps a face whose (u, v) rectangle is [0, angle] × [v at T0, v at T1], with
            // v = alpha·t + beta in terms of the segment's own parameter t.
            Surface surface; double alpha = 1, beta = 0;
            switch (src)
            {
                case LineSeg2d when Math.Abs(rho1 - rho0) < Make.Tol:
                    surface = new CylinderSurface(o + C * z0, A * rho0, B * rho0, C * (z1 - z0));
                    break;
                case LineSeg2d:
                    surface = new ConeSurface(o + C * z0, A, B, C * (z1 - z0), rho0, rho1 - rho0);
                    break;
                case ArcSeg2d or CircleSeg2d:
                    {
                        var circle = (Ellipse3)e.Curve;
                        double r = circle.A.Length, rhoC = w.Rho(circle.O), zC = w.Zed(circle.O);
                        alpha = s;
                        // Latitude of the middle of the arc brought into (−π, π], so the rectangle does not
                        // straddle the ±π jump.
                        double vm = s * (tm - phi);
                        beta = -s * phi - MathX.TwoPi * Math.Round(vm / MathX.TwoPi);
                        surface = Math.Abs(rhoC) < Make.Tol
                            ? new SphereSurface(o + C * zC, A * r, B * r, C * r)
                            : new TorusSurface(o + C * zC, A, B, C, rhoC, r);
                        break;
                    }
                default:
                    surface = new RevolutionSurface(w.Local, e.Curve.Transformed(w.ToLocal));
                    break;
            }
            double v0 = alpha * e.T0 + beta, v1 = alpha * e.T1 + beta;
            // The sides at v0 and v1: the vertex's circle, or a degenerate edge when the vertex is on the axis.
            Edge Side(Vertex v) => OnAxis(v) ? new Edge(null, 0, angle, v, v) : Ring(v);
            var rect = new Loop(new[]
            {
                Make.Iso(Side(e.V0), true, true, v0),
                Make.Iso(eEnd, true, false, angle, alpha, beta),
                Make.Iso(Side(e.V1), false, true, v1),
                Make.Iso(e, false, false, 0, alpha, beta),
            });
            bool sense = Vec3d.Dot(surface.Normal(0, alpha * tm + beta), outward) > 0;
            faces.Add(Face.Make(surface, sense, new[] { rect }));
        }
        return faces;
    }
}
