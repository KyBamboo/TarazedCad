using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// Flat outlines wrapped round a cylinder (Emboss and Deboss on cylindrical faces).
//
// The outline is drawn in a plane with coordinates (u, v): u is the distance round the cylinder, measured on the
// reference radius R, v the distance along the axis. A point (u, v) at radius r is the point of the cylinder of that
// radius at the angle u / R and the height v. Each region becomes one solid: everything between the radii r0 and r1
// whose (u, v) lies in the region.
//
// Its faces:
//   - two caps, on the cylinders of radius r0 and r1. In a cylinder's own (angle, height) the cap's outline is the
//     flat outline itself, with u divided by R: a line is a line, an arc a piece of an ellipse. Exact;
//   - one wall for each piece of the outline, made of the straight lines that run from the piece's points on the
//     inner cylinder squarely outwards to the same points on the outer one. Under a line along the axis that is a
//     flat face through the axis, under a line round the cylinder a flat face square to the axis, under anything
//     else a surface of straight lines between the piece wrapped at r0 and the piece wrapped at r1.
//
// The edges round the caps:
//   - a line along the axis stays a straight line, a line round the cylinder becomes an arc of a circle about the
//     axis. Exact;
//   - anything else (a slanted line is a helix, an arc is a curve with no name) has no formula the kernel could
//     hold, and is followed by a spline: once, on the cylinder of radius one, to within 2e-10 mm at the outer radius.
//     That one spline, its control points moved out to radius r, is the edge at radius r, for every r: so the wall's
//     straight lines run exactly radially, and the wall cut by any cylinder about the same axis gives the spline of
//     that radius again. (That is how the wall of an emboss meets the face it stands on.)
//
// Refused here: an outline that goes more than once round (the solid would run into itself). An outline with a piece
// the kernel does not draw.

/// <summary>Solids made by wrapping flat regions round a cylinder.</summary>
internal static class Wrap
{
    private static KernelException NotYet(string what) => new($"The Tarazed kernel cannot wrap this outline round a cylinder yet: {what}.");

    /// <summary>One piece of an outline wrapped round the cylinder: its edge on the inner and on the outer cap, and the trace of both in a cap's (angle, height).</summary>
    private sealed class Piece
    {
        public required Edge Inner, Outer;
        /// <summary>Whether the outline runs along the edges in the direction of their parameter.</summary>
        public required bool Forward;
        /// <summary>The edges' trace in the (angle, height) of either cap, by the edges' own parameter.</summary>
        public required Curve2 Trace;
        /// <summary>The corners (of the flat outline) the piece starts from and ends at, going round the outline.</summary>
        public required Vertex From, To;
        /// <summary>What the wall is: flat (and which way it faces) or a surface of straight lines between the two edges.</summary>
        public Vec3d? FlatNormal;
    }

    /// <param name="b">The cylinder's directions: X at angle 0, Y at a quarter turn, Z along the axis (unit vectors).</param>
    public static List<Solid> OnCylinder(IReadOnlyList<Region2d> regions, Vec3d origin, (Vec3d X, Vec3d Y, Vec3d Z) b, double refRadius, double r0, double r1)
    {
        var solids = new List<Solid>();
        foreach (var region in regions)
        {
            var faces = new List<Face>();
            // The flat outline, as edges in the (u, v) plane: what is wrapped.
            var loops = new[] { region.Outer }.Concat(region.Holes).Select(l => Make.ProfileEdges(Frame3d.XY, l)).ToList();
            // Each corner of the outline at the two radii, and the straight edge between the two.
            var low = Make.VertexMap(); var high = Make.VertexMap();
            var risers = new Dictionary<Vertex, Edge>(ReferenceEqualityComparer.Instance);
            Vec3d Place(Vec3d flat, double r) { double a = flat.X / refRadius; return origin + b.Z * flat.Y + (b.X * Math.Cos(a) + b.Y * Math.Sin(a)) * r; }
            foreach (var (edge, _, _) in loops.SelectMany(l => l))
                foreach (var v in new[] { edge.V0, edge.V1 })
                {
                    if (risers.ContainsKey(v)) continue;
                    low[v] = new Vertex(Place(v.P, r0)); high[v] = new Vertex(Place(v.P, r1));
                    risers[v] = Make.Line(low[v], high[v]);
                }

            var inner = new CylinderSurface(origin, b.X * r0, b.Y * r0, b.Z);
            var outer = new CylinderSurface(origin, b.X * r1, b.Y * r1, b.Z);
            var innerLoops = new List<Loop>(); var outerLoops = new List<Loop>();
            foreach (var loop in loops)
            {
                var pieces = loop.Select(x => Wrapped(x.Edge, x.Forward, origin, b, refRadius, r0, r1, low, high)).ToList();
                innerLoops.Add(new Loop(pieces.Select(p => new Coedge(p.Inner, p.Forward, p.Trace))));
                outerLoops.Add(new Loop(pieces.Select(p => new Coedge(p.Outer, p.Forward, p.Trace))));
                foreach (var p in pieces)
                {
                    // Round the wall: along the inner edge, out along the straight edge at its end, back along the
                    // outer edge, in along the straight edge at its start.
                    Edge atEnd = risers[p.To], atStart = risers[p.From];
                    if (p.FlatNormal is { } n)
                    {
                        var plane = Make.Plane(low[p.From].P, n, high[p.From].P - low[p.From].P);
                        faces.Add(Make.Planar(plane, true, new[] { new[] { (p.Inner, p.Forward), (atEnd, true), (p.Outer, !p.Forward), (atStart, false) } }));
                        continue;
                    }
                    // In the wall's own (u, v): u runs along the two edges (their parameter brought to 0 … 1), v from
                    // the inner edge (0) straight out to the outer one (1). The surface's own normal points the way
                    // the outline's outside lies when the outline runs along the edges' parameter.
                    double t0 = p.Inner.T0, span = p.Inner.T1 - p.Inner.T0;
                    var wall = new LoftSurface(new[] { p.Inner.Curve!, p.Outer.Curve! }, new[] { t0, t0 }, new[] { t0 + span, t0 + span }, new[] { 0.0, 1.0 }, 1);
                    faces.Add(Face.Make(wall, p.Forward, new[] { new Loop(new[]
                    {
                        Make.Iso(p.Inner, p.Forward, true, 0, 1 / span, -t0 / span), Make.Iso(atEnd, true, false, p.Forward ? 1 : 0),
                        Make.Iso(p.Outer, !p.Forward, true, 1, 1 / span, -t0 / span), Make.Iso(atStart, false, false, p.Forward ? 0 : 1),
                    }) }));
                }
            }
            // The caps. A cylinder's own normal points away from the axis: outwards for the outer cap, into the solid
            // for the inner one.
            faces.Add(Face.Make(inner, false, innerLoops));
            faces.Add(Face.Make(outer, true, outerLoops));
            solids.Add(new Solid(faces));
        }
        return solids;
    }

    /// <summary>One edge of the flat outline wrapped round the cylinder at the two radii.</summary>
    private static Piece Wrapped(Edge flat, bool forward, Vec3d origin, (Vec3d X, Vec3d Y, Vec3d Z) b, double refRadius, double r0, double r1,
        Dictionary<Vertex, Vertex> low, Dictionary<Vertex, Vertex> high)
    {
        Vertex from = forward ? flat.V0 : flat.V1, to = forward ? flat.V1 : flat.V0;
        var curve = flat.Curve ?? throw NotYet("an outline with a piece of no length");
        // In a cap's (angle, height) the flat curve is itself, with u divided by the reference radius.
        var unrolled = new PlaneSurface(Vec3d.Zero, new Vec3d(refRadius, 0, 0), new Vec3d(0, 1, 0));
        if (curve is Line3 line)
        {
            Vec3d a = flat.V0.P, d = flat.V1.P - flat.V0.P;
            // Along the axis: a straight line at each radius, and a flat wall through the axis. It faces the way the
            // outline's outside lies: to the right of the way the outline runs, seen from outside the cylinder.
            if (Math.Abs(d.X) <= 1e-12 * d.Length)
            {
                double angle = a.X / refRadius;
                var radial = b.X * Math.Cos(angle) + b.Y * Math.Sin(angle);
                var along = b.Z * (Math.Sign(d.Y) * (forward ? 1 : -1));
                return new Piece
                {
                    Inner = new Edge(new Line3(low[flat.V0].P, low[flat.V1].P - low[flat.V0].P), 0, 1, low[flat.V0], low[flat.V1]),
                    Outer = new Edge(new Line3(high[flat.V0].P, high[flat.V1].P - high[flat.V0].P), 0, 1, high[flat.V0], high[flat.V1]),
                    Forward = forward, Trace = Make.OnPlane(unrolled, line), From = from, To = to, FlatNormal = Vec3d.Cross(along, radial),
                };
            }
            // Round the cylinder: an arc of a circle about the axis at each radius, and a flat wall square to the
            // axis. The arc's parameter is its angle, counted the way the line runs.
            if (Math.Abs(d.Y) <= 1e-12 * d.Length)
            {
                double turn = Math.Sign(d.X), start = turn * a.X / refRadius, end = turn * (a.X + d.X) / refRadius;
                var centre = origin + b.Z * a.Y;
                Edge Arc(double r, Dictionary<Vertex, Vertex> at) => new(new Ellipse3(centre, b.X * r, b.Y * (turn * r)), start, end, at[flat.V0], at[flat.V1]);
                // (The outline's outside is up the axis when the outline runs clockwise there, seen from outside.)
                var up = b.Z * (-turn * (forward ? 1 : -1));
                return new Piece
                {
                    Inner = Arc(r0, low), Outer = Arc(r1, high), Forward = forward,
                    Trace = new Line2(new Vec2d(0, a.Y), new Vec2d(turn, 0)), From = from, To = to, FlatNormal = up,
                };
            }
        }
        // Anything else: followed once on the cylinder of radius one, about the axis (0, 0, 1): (cos, sin, height) of
        // the flat curve's point, with its rate and how that changes by the chain rule.
        Vec3d At(double t) { var p = curve.At(t); double a = p.X / refRadius; return new Vec3d(Math.Cos(a), Math.Sin(a), p.Y); }
        Vec3d Rate(double t)
        {
            var p = curve.At(t); var d = curve.Deriv(t);
            double a = p.X / refRadius, da = d.X / refRadius;
            return new Vec3d(-Math.Sin(a) * da, Math.Cos(a) * da, d.Y);
        }
        Vec3d Bend(double t)
        {
            var p = curve.At(t); var d = curve.Deriv(t); var dd = curve.Deriv2(t);
            double a = p.X / refRadius, da = d.X / refRadius, dda = dd.X / refRadius;
            return new Vec3d(-Math.Cos(a) * da * da - Math.Sin(a) * dda, -Math.Sin(a) * da * da + Math.Cos(a) * dda, dd.Y);
        }
        var unit = Followed.Spline(At, Rate, Bend, flat.T0, flat.T1, curve.Breaks(flat.T0, flat.T1), 2e-10 / Math.Max(1, r1),
            () => NotYet("a piece of the outline cannot be followed closely enough once it is wrapped"));
        Edge AtRadius(double r, Dictionary<Vertex, Vertex> at) =>
            new(new BSpline3(unit.Degree, unit.Knots, unit.Poles.Select(q => origin + b.X * (r * q.X) + b.Y * (r * q.Y) + b.Z * q.Z).ToArray()), flat.T0, flat.T1, at[flat.V0], at[flat.V1]);
        return new Piece { Inner = AtRadius(r0, low), Outer = AtRadius(r1, high), Forward = forward, Trace = Make.OnPlane(unrolled, curve), From = from, To = to };
    }

    /// <summary>
    /// A wall of a wrapped outline, known again from the surface alone: straight lines running squarely out from an
    /// axis, from one spline on the cylinder of radius R0 to the same spline on the cylinder of radius R1.
    /// </summary>
    public readonly record struct Wall(Vec3d Origin, Vec3d Axis, double R0, double R1, BSpline3 Inner, BSpline3 Outer)
    {
        /// <summary>The wall's line at the radius r: the same spline again, its control points at that radius.</summary>
        public BSpline3 At(double r)
        {
            double v = (r - R0) / (R1 - R0);
            var poles = new Vec3d[Inner.Poles.Length];
            for (int i = 0; i < poles.Length; i++) poles[i] = Inner.Poles[i] + (Outer.Poles[i] - Inner.Poles[i]) * v;
            return new BSpline3(Inner.Degree, Inner.Knots, poles);
        }
    }

    /// <summary>
    /// The surface as a wall of a wrapped outline, if it is one. That is told from the two splines it runs between:
    /// the same knots, each control point of the outer one lying straight out from an axis beyond the inner one's,
    /// by the same share of its distance from that axis; and the inner spline at one distance from the axis all along.
    /// (Told from the shape, not from a mark on it, so that it holds after the body is moved, saved and read again.)
    /// </summary>
    public static Wall? AsWall(Surface s)
    {
        if (s is not LoftSurface { VDegree: 1, Curves.Count: 2 } loft) return null;
        if (loft.Curves[0] is not BSpline3 a || loft.Curves[1] is not BSpline3 b) return null;
        if (a.Weights != null || b.Weights != null || a.Degree != b.Degree || a.Poles.Length != b.Poles.Length || !a.Knots.AsSpan().SequenceEqual(b.Knots)) return null;
        if (loft.From[0] != loft.From[1] || loft.To[0] != loft.To[1]) return null;
        int n = a.Poles.Length;
        var out_ = new Vec3d[n];
        double reach = 0;
        for (int i = 0; i < n; i++) { out_[i] = b.Poles[i] - a.Poles[i]; reach = Math.Max(reach, out_[i].Length); }
        if (!(reach > 0)) return null;
        // The axis is square to every one of the outward steps: along the cross product of the two that differ most.
        int far = 0; double most = 0;
        for (int i = 1; i < n; i++) { double c = Vec3d.Cross(out_[0], out_[i]).Length; if (c > most) { most = c; far = i; } }
        if (!(most > 1e-9 * reach * reach)) return null;
        var z = Vec3d.Cross(out_[0], out_[far]).Normalized();
        // Each inner control point is the axis's point at its height plus k times its outward step (k = R0 / (R1 − R0)):
        // k from the two control points that differ most, then held to by all.
        var w = out_[0] - out_[far];
        var apart = a.Poles[0] - a.Poles[far];
        apart -= z * Vec3d.Dot(apart, z);
        double k = Vec3d.Dot(apart, w) / Vec3d.Dot(w, w);
        if (!(k > 0)) return null;
        var origin = a.Poles[0] - out_[0] * k;
        double size = 1 + reach * (1 + k);
        for (int i = 0; i < n; i++)
        {
            if (Math.Abs(Vec3d.Dot(out_[i], z)) > 1e-9 * size) return null;
            var off = a.Poles[i] - out_[i] * k - origin;
            if ((off - z * Vec3d.Dot(off, z)).Length > 1e-9 * size) return null;
        }
        // The inner spline's own distance from the axis (its control points lie off it).
        double Radius(double t) { var d = a.At(t) - origin; return (d - z * Vec3d.Dot(d, z)).Length; }
        double r0 = Radius(0.5 * (a.First + a.Last));
        for (int i = 0; i <= 16; i++) if (Math.Abs(Radius(a.First + (a.Last - a.First) * i / 16) - r0) > 1e-8 * (1 + r0)) return null;
        return new Wall(origin, z, r0, r0 * (1 + 1 / k), a, b);
    }
}
