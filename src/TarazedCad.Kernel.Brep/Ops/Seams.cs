using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// Turning a face's seam out of the way. A ball's skin, or a ring's, closes on itself, and the kernel keeps such a
/// face as a rectangle of (u, v) whose two sides are one line of the surface, the seam: an edge the face has twice.
/// Where that line lies is nobody's choice in particular (it is where the surface's own first axis happens to
/// point), and nothing about the body changes if it lies elsewhere. But work that leaves a new curve on the face
/// has to divide that curve wherever it crosses the seam, and to know how the seam is to be cut there. The round
/// along an edge knows that for a seam that ends on the edge. It does not for a seam the edge never meets, which
/// the round's touching line can still cross where the ball touches far from the edge (a knife edge: a ring's
/// tunnel breaking out through a ball's skin leaves a rim with 5 to 23 degrees of material in it, and a ball of
/// 0.8 rolled inside touches the two faces up to 10 mm away from it).
///   So the seam is moved first: the same face on the same surface with its first axis turned about its own axis,
/// the seam put on the far side of the surface from the edge.
/// </summary>
/// <remarks>
/// Done for a ball's skin (the seam from pole to pole) and a ring's (the seam round its tube; the one round its
/// axis stays where it is, cut where the new seam crosses it and whole again where the old one did). Only where the old seam is one edge that nothing but the face's
/// other own lines meets, and the line the new seam takes is clear of everything else in the face's outline.
/// </remarks>
internal static class Seams
{
    /// <summary>
    /// The body with the seams of the two faces beside an edge turned away from that edge (and from the other edges
    /// between the same two faces), or null where neither face has a seam that can be turned.
    /// </summary>
    internal static BrepShape? Away(BrepKernel k, BrepShape shape, Edge e)
    {
        var beside = Rolling.Between(shape, e);
        if (beside.Count != 2 || ReferenceEquals(beside[0].F, beside[1].F)) return null;
        Face a = beside[0].F, b = beside[1].F;
        bool In(Face f, Edge x) => f.Loops.Any(l => l.Coedges.Any(c => ReferenceEquals(c.Edge, x)));
        var run = shape.Edges().Where(x => !x.IsDegenerate && In(a, x) && In(b, x)).ToList();
        var now = new Dictionary<Face, Face>(ReferenceEqualityComparer.Instance);
        foreach (var f in new[] { a, b })
            if (Turned(f, run) is { } turned) now[f] = turned;
        if (now.Count == 0) return null;
        return new BrepShape(k, shape.Solids.Select(s => s.Faces.Any(now.ContainsKey) ? new Solid(s.Faces.Select(f => now.GetValueOrDefault(f, f))) : s).ToList());
    }

    /// <summary>A face with its seam turned to the far side of its surface from the given edges of it, or null.</summary>
    private static Face? Turned(Face f, List<Edge> run)
    {
        const double turn = MathX.TwoPi;
        Func<double, Surface> make;
        if (f.Surface is SphereSurface ball) make = by => new SphereSurface(ball.O, ball.A * Math.Cos(by) + ball.B * Math.Sin(by), ball.B * Math.Cos(by) - ball.A * Math.Sin(by), ball.C);
        else if (f.Surface is TorusSurface ring) make = by => new TorusSurface(ring.O, ring.A * Math.Cos(by) + ring.B * Math.Sin(by), ring.B * Math.Cos(by) - ring.A * Math.Sin(by), ring.C, ring.R, ring.Rt);
        else return null;

        var all = f.Loops.SelectMany(l => l.Coedges).ToList();
        bool Twice(Coedge c) => all.Count(x => ReferenceEquals(x.Edge, c.Edge)) == 2;
        // (The seam to be moved: a line of constant u at the rectangle's side. The other seam a ring has: of constant v.)
        bool Upright(Coedge c) => !c.Edge.IsDegenerate && Twice(c) && c.Pcurve is Line2 { D.X: 0 } line && (Math.Abs(line.P.X) <= 1e-9 || Math.Abs(line.P.X - turn) <= 1e-9);
        bool Level(Coedge c) => !c.Edge.IsDegenerate && Twice(c) && c.Pcurve is Line2 { D.Y: 0 };
        var old = all.Where(Upright).ToList();
        if (old.Count != 2 || !ReferenceEquals(old[0].Edge, old[1].Edge)) return null;

        // Where everything else in the outline is, round the surface; and where the given edges are.
        static double Wrapped(double u) => u - Math.Floor(u / turn) * turn;
        static double Apart(double u, double w) { double d = Math.Abs(Wrapped(u) - Wrapped(w)); return Math.Min(d, turn - d); }
        var taken = new List<double>();
        double sin = 0, cos = 0;
        foreach (var c in all)
        {
            if (c.Edge.IsDegenerate || Upright(c) || Level(c)) continue;
            bool mine = run.Any(x => ReferenceEquals(x, c.Edge));
            for (int i = 0; i <= 32; i++)
            {
                double u = c.Pcurve.At(c.Edge.T0 + (c.Edge.T1 - c.Edge.T0) * i / 32).X;
                taken.Add(u);
                if (mine) { sin += Math.Sin(u); cos += Math.Cos(u); }
            }
        }
        if (sin == 0 && cos == 0) return null;
        double at = Wrapped(Math.Atan2(sin, cos) + Math.PI);
        // (Nothing to do where the seam is on the far side already, and no way where something lies across the line.)
        if (Apart(at, 0) < 0.5 || taken.Any(u => Apart(u, at) < 0.05)) return null;

        var surface = make(at);
        // A line on the old rectangle, on the new one: back by the turn, and what was before the new seam goes
        // to the far end.
        Vec2d By(double u) => new((u < at ? turn : 0) - at, 0);
        Curve2? Moved(Curve2 line, Vec2d by) => line switch
        {
            Line2 l => new Line2(l.P + by, l.D),
            BSpline2 b => new BSpline2(b.Curve.Degree, b.Curve.Knots, b.Curve.Poles.Select(q => q.XY + by).ToArray(), b.Curve.Weights),
            ProjectedCurve2 p => new ProjectedCurve2(surface, p.Curve, p.T0, p.T1, p.Middle + by),
            _ => null,
        };

        // A ring's other seam (the one round its axis, along the rectangle's bottom and top) is laid out afresh: it
        // is cut where the new seam crosses it, and where the old seam crossed it its two pieces are one again.
        // Each stretch of it from one corner that stays to the next is one edge on the ring's own circle there,
        // used by the face twice as before.
        var level = new List<Coedge>();
        Vertex? crossing = null;
        if (surface is TorusSurface laid)
        {
            if (!ReferenceEquals(old[0].Edge.V0, old[0].Edge.V1)) return null;
            var circle = new Ellipse3(laid.O, laid.A * (laid.R + laid.Rt), laid.B * (laid.R + laid.Rt));
            crossing = new Vertex(circle.At(0));
            foreach (bool top in new[] { false, true })
            {
                var stretches = new List<(double From, double To, Vertex V0, Vertex V1)>();
                int way = 0;
                foreach (var c in all)
                {
                    if (!Level(c)) continue;
                    var line = (Line2)c.Pcurve;
                    if (Math.Abs(line.P.Y - (top ? turn : 0)) > 1e-9) { if (Math.Abs(line.P.Y - (top ? 0 : turn)) > 1e-9) return null; continue; }
                    double u0 = line.At(c.Edge.T0).X, u1 = line.At(c.Edge.T1).X;
                    Vertex v0 = c.Edge.V0, v1 = c.Edge.V1;
                    if (u0 > u1) { (u0, u1) = (u1, u0); (v0, v1) = (v1, v0); }
                    // (Which way round the outline goes along this side of the rectangle: the same for every piece.)
                    int goes = (c.UvEnd.X > c.UvStart.X) ? 1 : -1;
                    if (way != 0 && way != goes) return null;
                    way = goes;
                    if (u0 < at && at < u1) { stretches.Add((u0 + turn - at, turn, v0, crossing)); stretches.Add((0, u1 - at, crossing, v1)); }
                    else { double by = By(0.5 * (u0 + u1)).X; stretches.Add((u0 + by, u1 + by, v0, v1)); }
                }
                stretches.Sort((x, y) => x.From.CompareTo(y.From));
                for (int n = 0; n + 1 < stretches.Count;)
                {
                    if (Math.Abs(stretches[n].To - stretches[n + 1].From) > 1e-9 || !ReferenceEquals(stretches[n].V1, stretches[n + 1].V0)) { n++; continue; }
                    stretches[n] = (stretches[n].From, stretches[n + 1].To, stretches[n].V0, stretches[n + 1].V1);
                    stretches.RemoveAt(n + 1);
                }
                foreach (var x in stretches)
                {
                    // (The bottom's edges are made; the top uses the same ones.)
                    Edge? edge = top ? level.Select(c => c.Edge).FirstOrDefault(e => ReferenceEquals(e.V0, x.V0) && ReferenceEquals(e.V1, x.V1) && Math.Abs(e.T0 - x.From) <= 1e-9 && Math.Abs(e.T1 - x.To) <= 1e-9) : new Edge(circle, x.From, x.To, x.V0, x.V1);
                    if (edge == null || Vec3d.Distance(circle.At(x.From), x.V0.P) > 1e-8 * (1 + laid.R) || Vec3d.Distance(circle.At(x.To), x.V1.P) > 1e-8 * (1 + laid.R)) return null;
                    level.Add(new Coedge(edge, way > 0, new Line2(new Vec2d(0, top ? turn : 0), new Vec2d(1, 0))));
                }
            }
            if (level.Count == 0 || level.Count % 2 != 0) return null;
        }

        // The new seam: the surface's own line where its first axis now points.
        Edge seam;
        if (surface is SphereSurface turnedBall)
        {
            // (From the pole at the bottom of the rectangle to the one at its top.)
            Vertex? Pole(bool top) => all.FirstOrDefault(c => c.Edge.IsDegenerate && Math.Abs(c.UvStart.Y - (top ? 0.5 : -0.5) * Math.PI) <= 1e-9)?.Edge.V0;
            if (Pole(false) is not { } south || Pole(true) is not { } north) return null;
            seam = new Edge(new Ellipse3(turnedBall.O, turnedBall.A, turnedBall.C), -0.5 * Math.PI, 0.5 * Math.PI, south, north);
        }
        else
        {
            var turnedRing = (TorusSurface)surface;
            seam = new Edge(new Ellipse3(turnedRing.O + turnedRing.A * turnedRing.R, turnedRing.A * turnedRing.Rt, turnedRing.C * turnedRing.Rt), 0, turn, crossing!, crossing!);
        }
        if (Vec3d.Distance(seam.At(seam.T0), seam.V0.P) > 1e-9 * (1 + seam.V0.P.Length) || Vec3d.Distance(seam.At(seam.T1), seam.V1.P) > 1e-9 * (1 + seam.V1.P.Length)) return null;

        // Each loop on the new rectangle. One that had the old seam in it is put together again from its pieces and
        // the new seam, by where each piece ends on the rectangle.
        var loops = new List<Loop>();
        var open = new List<Coedge>();
        int place = -1;
        foreach (var loop in f.Loops)
        {
            var list = new List<Coedge>();
            bool seamed = loop.Coedges.Any(c => Upright(c) || (level.Count > 0 && Level(c)));
            foreach (var c in loop.Coedges)
            {
                if (Upright(c)) continue;
                // (An edge of no length at a pole lies along the whole of the rectangle's bottom or top, as before.)
                if (c.Edge.IsDegenerate)
                {
                    double from = c.UvStart.X, to = c.UvEnd.X;
                    if (Math.Abs(Math.Abs(to - from) - turn) > 1e-9) return null;
                    list.Add(c);
                    continue;
                }
                // (A ring's other seam has been laid out afresh, above.)
                if (level.Count > 0 && Level(c)) continue;
                if (Moved(c.Pcurve, By(c.Pcurve.At(0.5 * (c.Edge.T0 + c.Edge.T1)).X)) is not { } moved) return null;
                list.Add(new Coedge(c.Edge, c.Forward, moved));
            }
            if (!seamed) { loops.Add(new Loop(list)); continue; }
            if (place < 0) place = loops.Count;
            open.AddRange(list);
        }
        open.AddRange(level);
        open.Add(new Coedge(seam, true, new Line2(new Vec2d(turn, 0), new Vec2d(0, 1))));
        open.Add(new Coedge(seam, false, new Line2(new Vec2d(0, 0), new Vec2d(0, 1))));
        var made = new List<Loop>();
        while (open.Count > 0)
        {
            var list = new List<Coedge> { open[0] };
            open.RemoveAt(0);
            while (true)
            {
                var last = list[^1];
                if (ReferenceEquals(last.End, list[0].Start) && Vec2d.Distance(last.UvEnd, list[0].UvStart) <= 1e-6) break;
                int next = open.FindIndex(c => ReferenceEquals(c.Start, last.End) && Vec2d.Distance(c.UvStart, last.UvEnd) <= 1e-6);
                if (next < 0) return null;
                list.Add(open[next]);
                open.RemoveAt(next);
            }
            made.Add(new Loop(list));
        }
        loops.InsertRange(place, made);
        return new Face(surface, f.Sense, loops);
    }
}
