// Tapered extrude.
//
// A straight extrude carries the sketch outline up unchanged. A tapered one draws the outline in as it rises (a
// positive angle) or lets it out (a negative one): at height s above the sketch the body's section is the outline
// moved towards its inside by s·tan(angle), every side by that same distance, measured square to the side. So:
//
// * A straight side of the outline leaves a flat face leaning in by the angle. It turns about the side itself.
// * An arc leaves a cone on the arc's own axis, its radius less by s·tan(angle) at height s (more, where the arc
//   bulges into the body: the wall of a hole, an inside corner's round). A whole circle leaves a whole cone.
// * Where two sides meet smoothly (a line running into an arc, as at a rounded corner) their faces still meet
//   smoothly at every height, along the straight line that leans in from the meeting point.
// * Where two sides meet at a corner, their faces meet along the curve the corner follows as the outline draws in.
//   Between two straight sides that is a straight line (the mitre). Between a straight side and an arc it is a
//   parabola: the flat face leans exactly as steeply as the cone's side, and a plane as steep as a cone's side
//   cuts it in a parabola. Between two arcs it is a hyperbola or an ellipse (the two cones have the same slope,
//   and what lies on both lies in one plane). Each of these is put down exactly, as a conic arc: a curve of the
//   second degree through its two ends with a weight on its middle point (see Sections.cs).
//
// * An ellipse or a spline leaves the surface of straight lines from each of its points to the point that lies
//   the full distance to its inside, at the full height. Half way up, that surface is the curve moved in by half
//   the distance, exactly: every one of its lines leans by the angle, square to the curve. The curve moved in is
//   no ellipse and no spline, so the top edge is a spline fitted to it, within 2e-10 mm, and the face lies on the
//   surface between the curve itself and that spline (a loft surface of two curves). Where such a side meets
//   another at a corner, the corner's path is no conic either, and is fitted the same way. A spline that ends at a
//   corner is carried on straight past its end where the corner's path leaves it (as for rounds, Rolling.cs).
//
// The corner is followed in the sketch plane: for a distance d it is the point that lies d to the inside of both
// sides. It is found by stepping from the corner itself, d growing a little at a time, so that of the two places
// where a moved line meets a moved circle the one that came from the corner is the one kept.
//
// The top is the outline at the full distance: each side's own line, circle or curve moved in, between the two
// corners' places there. The body has the faces the straight extrude would have had, on these surfaces.
//
// With the sketch plane between start and end (a two-sided extrude) the outline is whole at the sketch plane and
// draws in both ways from it, each half as above; the two halves share the outline's own edges, and no face lies
// between them.
//
// Refused: a side that shrinks to nothing before the end (the taper would change which sides the top has); an arc
// drawn in to its centre, or a curve past its own bend; a top that crosses itself (two parts of the outline have
// run into each other); an outline that is one closed curve with a corner in it; a spline with weights.
//
// Of these, what does not fit (the outline shrinks away or runs into itself: a smaller angle or a shorter distance
// is the only way) is refused for good, by the combined kernel too. OpenCascade is not asked: it tapers each side
// face on its own and does not look whether the faces still enclose a body, so a circle drawn in past its centre
// comes back from it as two cones tip to tip, and a hole grown through the side of its plate as a body that fails
// its own check. What this kernel cannot do yet (the last two) the combined kernel passes to OpenCascade, which
// can taper outlines of lines and arcs only.

using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

internal static class Taper
{
    private static KernelException NotYet(string what) => new($"The Tarazed kernel cannot taper this extrude yet: {what}.");
    private static KernelException DoesNotFit(string what)
    {
        var refusal = new KernelException($"Taper: {what}. Use a smaller angle or a shorter distance.");
        refusal.Data[ForGood] = true;
        return refusal;
    }
    private const string ForGood = "TarazedCad.Taper.DoesNotFit";
    /// <summary>Whether a refusal says that the taper asked for does not fit the outline (no kernel can make it), not that this kernel cannot make it yet.</summary>
    public static bool DoesNotFit(KernelException refusal) => refusal.Data.Contains(ForGood);

    /// <summary>One side of the outline, in the sketch plane: how far a point lies to its inside.</summary>
    private abstract class Side
    {
        /// <summary>The side's edge in the sketch plane, and whether the outline runs along it in the edge's own direction.</summary>
        public Edge Edge = null!; public bool Forward;
        /// <summary>
        /// How far q lies to the left of the side as the outline runs (the region's side), and the direction in
        /// which that grows fastest (a unit vector; the side's inward normal at the point nearest q).
        /// </summary>
        /// <param name="at">For a curve: the parameter of its point nearest q, looked for from the value given.</param>
        public abstract double Left(Vec2d q, ref double at, out Vec2d normal);
        /// <summary>The edge's parameter where the outline comes onto the side (or leaves it).</summary>
        public double End(bool first) => first == Forward ? Edge.T0 : Edge.T1;
    }

    private sealed class Straight : Side
    {
        public Vec2d P, N;
        public override double Left(Vec2d q, ref double at, out Vec2d normal) { normal = N; return Vec2d.Dot(N, q - P); }
    }

    private sealed class Round : Side
    {
        public Vec2d C; public double R;
        /// <summary>The outline runs counter-clockwise round the centre: the region is on the centre's side.</summary>
        public bool Ccw;
        /// <summary>The arc's radius once the outline has moved in by d.</summary>
        public double Radius(double d) => Ccw ? R - d : R + d;
        public override double Left(Vec2d q, ref double at, out Vec2d normal)
        {
            var away = q - C; double r = away.Length;
            away = r > 0 ? away / r : new Vec2d(1, 0);
            normal = Ccw ? -away : away;
            return Ccw ? R - r : r - R;
        }
    }

    /// <summary>An ellipse or a spline of the outline (a spline carried on straight past its ends).</summary>
    private sealed class Curved : Side
    {
        public Frame3d Plane; public Curve3 Path = null!;
        /// <summary>The spline itself, where Path is that spline carried on past its ends.</summary>
        public BSpline3? Own;
        /// <summary>How far the curve goes (a whole ellipse goes round for ever).</summary>
        public double Low = double.NegativeInfinity, High = double.PositiveInfinity;
        private Vec2d Flat(Vec3d v) => new(Vec3d.Dot(v, Plane.XDir), Vec3d.Dot(v, Plane.YDir));
        public Vec2d Point(double u) => Plane.ToLocal(Path.At(u));
        public Vec2d Rate(double u) => Flat(Path.Deriv(u));
        /// <summary>The inward direction at u: to the left of the way the outline runs.</summary>
        public Vec2d Normal(double u) => (Rate(u).Normalized() * (Forward ? 1 : -1)).Perp();
        /// <summary>How sharply the curve bends towards its inside at u (1 over the radius; negative: away from it).</summary>
        public double Bend(double u) { var d1 = Rate(u); return (Forward ? 1 : -1) * Vec2d.Cross(d1, Flat(Path.Deriv2(u))) / Math.Pow(d1.Length, 3); }
        public override double Left(Vec2d q, ref double at, out Vec2d normal)
        {
            // The nearest point of the curve: where the line to q stands square to the curve.
            double u = at;
            for (int it = 0; ; it++)
            {
                Vec2d c = Point(u), d1 = Rate(u);
                double slope = d1.LengthSquared - Vec2d.Dot(q - c, Flat(Path.Deriv2(u)));
                // (Nothing to divide by: q is as far in as the curve's own centre of bend.)
                if (!(slope > 1e-9 * d1.LengthSquared)) throw DoesNotFit("a curve of the outline is drawn in past its own bend");
                double step = Vec2d.Dot(q - c, d1) / slope;
                u += step;
                if (!(u >= Low && u <= High)) throw DoesNotFit("a corner of the outline runs off the end of a curve");
                if (Math.Abs(step) <= 1e-14 * (1 + Math.Abs(u)) || it == 60) break;
            }
            at = u;
            normal = Normal(u);
            return Vec2d.Dot(normal, q - Point(u));
        }
    }

    /// <summary>
    /// An unweighted spline of the fifth degree that follows a curve from a to b at the curve's own rate, within
    /// 2e-10 mm (see <see cref="Followed"/>).
    /// </summary>
    private static BSpline3 Fit(Func<double, Vec3d> at, Func<double, Vec3d> rate, double a, double b, IEnumerable<double> breaks) =>
        Followed.Spline(at, rate, null, a, b, breaks, 2e-10, () => NotYet("a curve of its outline, moved in, cannot be followed closely enough"));

    /// <summary>
    /// A corner of the outline, followed as the outline moves in: where it is at each distance, and which way it
    /// is going.
    /// </summary>
    private sealed class Corner
    {
        private readonly Side _before, _after;
        private readonly Vec2d _at;
        private readonly double _reach;
        private const int Steps = 32;
        private readonly Vec2d[] _places = new Vec2d[Steps + 1];
        // (For curved sides: the parameter of the curve's point nearest the corner's place, at each step.)
        private readonly double[] _onBefore = new double[Steps + 1], _onAfter = new double[Steps + 1];
        /// <summary>The two sides run smoothly into each other here: the corner moves straight in.</summary>
        public bool Smooth { get; }

        /// <param name="reach">The furthest the outline moves in (negative: out).</param>
        public Corner(Side before, Side after, Vec2d at, double reach)
        {
            _before = before; _after = after; _at = at; _reach = reach;
            double ub = before.End(false), ua = after.End(true);
            before.Left(at, ref ub, out var nb); after.Left(at, ref ua, out var na);
            double across = Vec2d.Cross(nb, na);
            if (Math.Abs(across) <= 1e-7)
            {
                if (Vec2d.Dot(nb, na) < 0) throw DoesNotFit("the outline doubles back on itself at a corner");
                Smooth = true;
                for (int i = 0; i <= Steps; i++) { _places[i] = at + nb * (reach * i / Steps); _onBefore[i] = ub; _onAfter[i] = ua; }
                return;
            }
            // A little further at a time, each place found from the one before.
            _places[0] = at; _onBefore[0] = ub; _onAfter[0] = ua;
            for (int i = 1; i <= Steps; i++)
            {
                _places[i] = Settle(_places[i - 1], reach * i / Steps, ref ub, ref ua);
                _onBefore[i] = ub; _onAfter[i] = ua;
            }
        }

        /// <summary>The point that lies d to the inside of both sides, found from a point near it.</summary>
        private Vec2d Settle(Vec2d q, double d, ref double ub, ref double ua)
        {
            for (int it = 0; it < 60; it++)
            {
                double ra = _before.Left(q, ref ub, out var na) - d, rb = _after.Left(q, ref ua, out var nb) - d;
                if (Math.Abs(ra) + Math.Abs(rb) <= 1e-13 * (1 + Math.Abs(d) + q.Length)) return q;
                // The step that would put right both distances at once, were the sides straight.
                double det = Vec2d.Cross(na, nb);
                if (!(Math.Abs(det) > 1e-12)) break;
                q += new Vec2d((-ra * nb.Y + rb * na.Y) / det, (-na.X * rb + nb.X * ra) / det);
            }
            throw DoesNotFit("a corner of the outline cannot be followed that far in");
        }

        /// <summary>
        /// Where the corner is once the outline has moved in by d (between nothing and the full reach), and for
        /// curved sides the parameters of their points nearest it.
        /// </summary>
        public Vec2d At(double d, out double onBefore, out double onAfter)
        {
            onBefore = _onBefore[0]; onAfter = _onAfter[0];
            if (Smooth) { _before.Left(_at, ref onBefore, out var n); return _at + n * d; }
            double along = _reach == 0 ? 0 : Math.Clamp(d / _reach, 0, 1) * Steps;
            int i = Math.Min((int)along, Steps - 1);
            onBefore = _onBefore[i]; onAfter = _onAfter[i];
            return Settle(Vec2d.Lerp(_places[i], _places[i + 1], along - i), d, ref onBefore, ref onAfter);
        }
        public Vec2d At(double d) => At(d, out _, out _);

        /// <summary>How fast, and which way, the corner moves as d grows: the vector that gains 1 to the inside of both sides.</summary>
        public Vec2d Rate(double d)
        {
            var q = At(d, out double ub, out double ua);
            _before.Left(q, ref ub, out var na); _after.Left(q, ref ua, out var nb);
            if (Smooth) return na;
            double det = Vec2d.Cross(na, nb);
            return new Vec2d((nb.Y - na.Y) / det, (na.X - nb.X) / det);
        }
    }

    /// <summary>
    /// Extrudes each region from <paramref name="start"/> to <paramref name="end"/>, its outline drawn in by
    /// tan(<paramref name="angle"/>) for each unit of height (let out, for a negative angle). One solid per region.
    /// </summary>
    public static List<Solid> Extrude(PlanarProfile profile, double start, double end, double angle)
    {
        if (!(end > start)) throw new KernelException("Extrude: the end must be beyond the start.");
        if (profile.Regions.Count == 0) throw new KernelException("Extrude: the profile is empty.");
        if (!(Math.Abs(angle) < Math.PI / 2 - 1e-6)) throw new KernelException("Taper angle must be less than 90 degrees.");
        double k = Math.Tan(angle);
        // With the sketch plane between start and end the outline is whole there and draws in both ways from it.
        bool twoSided = start < -1e-9 && end > 1e-9;
        var f0 = twoSided ? profile.Plane : profile.Plane.Offset(start);
        var solids = new List<Solid>();
        foreach (var region in profile.Regions.Select(r => r.Normalized()))
        {
            var faces = new List<Face>();
            var loops = new[] { region.Outer }.Concat(region.Holes).Select(l => Make.ProfileEdges(f0, l)).ToList();
            var outlines = loops.Select(edges => edges.Select(x => (x.Edge, x.Forward)).ToList()).ToList();
            if (twoSided)
            {
                faces.Add(Make.Planar(new PlaneSurface(f0.Offset(end)), true, Stack(f0, loops, 1, end, k, faces)));
                faces.Add(Make.Planar(new PlaneSurface(f0.Offset(start)), false, Stack(f0, loops, -1, -start, k, faces)));
            }
            else
            {
                faces.Add(Make.Planar(new PlaneSurface(f0), false, outlines));
                faces.Add(Make.Planar(new PlaneSurface(f0.Offset(end - start)), true, Stack(f0, loops, 1, end - start, k, faces)));
            }
            solids.Add(new Solid(faces));
        }
        return solids;
    }

    /// <summary>
    /// The leaning side faces that stand on the outlines' edges and reach a height (below the plane, where
    /// <paramref name="way"/> is −1), added to <paramref name="faces"/>; and the outlines at that height, for the
    /// flat face that closes the body there.
    /// </summary>
    private static List<List<(Edge Edge, bool Forward)>> Stack(Frame3d f0, List<List<(Edge Edge, bool Forward, Curve2d Source)>> loops,
        int way, double height, double k, List<Face> faces)
    {
        Vec3d z = f0.ZDir * way;
        double reach = k * height, size = 1 + loops.SelectMany(l => l).Max(x => Math.Max(x.Edge.V0.P.Length, x.Edge.V1.P.Length));
        Vec3d Lift(Vec2d q, double s) => f0.PointAt(q) + z * s;
        var tops = new List<List<(Edge, bool)>>();
        var polygons = new List<List<Vec2d>>();
        foreach (var loop in loops)
        {
            int n = loop.Count;
            var sides = new Side[n];
            for (int i = 0; i < n; i++)
            {
                var (edge, forward, source) = loop[i];
                sides[i] = source switch
                {
                    LineSeg2d l => new Straight { P = l.A, N = (l.B - l.A).Normalized().Perp() },
                    ArcSeg2d a => new Round { C = a.Center, R = a.Radius, Ccw = a.Sweep >= 0 },
                    CircleSeg2d c => new Round { C = c.Center, R = c.Radius, Ccw = !c.Clockwise },
                    EllipseSeg2d => new Curved { Plane = f0, Path = edge.Curve! },
                    // A spline that ends at a corner is carried on straight past its ends, far enough for any
                    // corner that can be followed at all. One that closes on itself has no ends to pass.
                    SplineSeg2d when ReferenceEquals(edge.V0, edge.V1) => new Curved { Plane = f0, Path = edge.Curve!, Low = edge.T0, High = edge.T1 },
                    SplineSeg2d when Rolling.Straightened((BSpline3)edge.Curve!, 100 * Math.Abs(reach) + size) is { } carried =>
                        new Curved { Plane = f0, Path = carried, Own = (BSpline3)edge.Curve!, Low = carried.First, High = carried.Last },
                    SplineSeg2d => throw NotYet("a spline of its outline has weights, or does not start and end at its first and last points"),
                    _ => throw NotYet($"its outline has a {source.GetType().Name} in it"),
                };
                sides[i].Edge = edge; sides[i].Forward = forward;
                if (sides[i] is Round round && !(Math.Min(round.Radius(reach), round.R) > Make.Tol)) throw DoesNotFit("an arc of the outline is drawn in to its centre");
            }
            // (The outside of a side face is to the right of the way the outline runs, seen from above; below the
            // plane everything is seen from underneath, and it is the other way about.)
            bool Sense(Side s) => s.Forward == way > 0;

            // A whole circle: a whole cone, closed along one straight line from the circle's start.
            if (n == 1 && sides[0] is Round whole)
            {
                var e = whole.Edge; var circle = (Ellipse3)e.Curve!;
                double part = whole.Radius(reach) / whole.R;
                var above = new Vertex(Lift(whole.C + (f0.ToLocal(e.V0.P) - whole.C) * part, height));
                var seam = new Edge(new Line3(e.V0.P, (above.P - e.V0.P) / height), 0, height, e.V0, above);
                var rim = new Edge(new Ellipse3(circle.O + z * height, circle.A * part, circle.B * part), e.T0, e.T1, above, above);
                faces.Add(Make.Rect(Cone(whole), Sense(whole), e.T0, e.T1, 0, height, e, seam, rim, seam));
                tops.Add(new List<(Edge, bool)> { (rim, whole.Forward) });
                polygons.Add(Enumerable.Range(0, 64).Select(i => whole.C + Vec2d.FromAngle(MathX.TwoPi * i / 64 * (whole.Ccw ? 1 : -1), whole.Radius(reach))).ToList());
                continue;
            }
            // A whole ellipse, or a spline that closes on itself smoothly: one face, closed along one straight line.
            if (n == 1)
            {
                var curve = (Curved)sides[0]; var e = curve.Edge;
                if (Vec3d.Angle(curve.Path.Deriv(e.T0), curve.Path.Deriv(e.T1)) > 1e-7) throw NotYet("its outline is one closed curve with a corner in it");
                var (surface, rail) = Leaning(curve, e.T0, e.T1);
                var above = new Vertex(rail.At(e.T0));
                var seam = new Edge(new Line3(e.V0.P, (above.P - e.V0.P) / height), 0, height, e.V0, above);
                var rim = new Edge(rail, e.T0, e.T1, above, above);
                // In the surface's own (u, v): along the curve at the bottom, up the seam where u ends, back along
                // the top, down the seam where u starts. (u is the curve's own parameter brought to 0 … 1, at the
                // bottom and at the top alike, and v is 0 and 1 there exactly: said so outright, not found by
                // looking the edges up on the surface, which would leave v a hair off level and make every sum
                // over the face follow two long curves it has no need to.)
                double span = e.T1 - e.T0;
                faces.Add(new Face(surface, Sense(curve), new[] { new Loop(new[]
                {
                    Make.Iso(e, true, true, 0, 1 / span, -e.T0 / span), Make.Iso(seam, true, false, 1, 1 / height),
                    Make.Iso(rim, false, true, 1, 1 / span, -e.T0 / span), Make.Iso(seam, false, false, 0, 1 / height),
                }) }));
                tops.Add(new List<(Edge, bool)> { (rim, curve.Forward) });
                polygons.Add(Enumerable.Range(0, 64).Select(i => f0.ToLocal(rail.At(curve.Forward ? e.T0 + (e.T1 - e.T0) * i / 64 : e.T1 - (e.T1 - e.T0) * i / 64))).ToList());
                continue;
            }

            // Corner i is where side i starts and side i − 1 ends; its place at the top; the edge it leaves.
            var starts = new Vertex[n];
            for (int i = 0; i < n; i++) starts[i] = sides[i].Forward ? sides[i].Edge.V0 : sides[i].Edge.V1;
            var corners = new Corner[n]; var raised = new Vertex[n]; var risers = new Edge[n];
            for (int i = 0; i < n; i++)
            {
                corners[i] = new Corner(sides[(i + n - 1) % n], sides[i], f0.ToLocal(starts[i].P), reach);
                raised[i] = new Vertex(Lift(corners[i].At(reach), height));
                risers[i] = Riser(corners[i], starts[i], raised[i], sides[(i + n - 1) % n], sides[i]);
            }

            var top = new List<(Edge, bool)>(); var polygon = new List<Vec2d>();
            for (int i = 0; i < n; i++)
            {
                var side = sides[i]; var e = side.Edge; int j = (i + 1) % n;
                // The side must still be there, the right way round, at every height: looked at at eight of them.
                for (int level = 1; level <= 8; level++)
                {
                    double d = reach * level / 8;
                    Vec2d a = corners[i].At(d, out _, out double from), b = corners[j].At(d, out double to, out _);
                    bool there = side switch
                    {
                        Round r => (r.Ccw ? 1 : -1) * (Unwound((b - r.C).Angle, r.End(false)) - Unwound((a - r.C).Angle, r.End(true))) > 1e-9,
                        Curved => (side.Forward ? 1 : -1) * (to - from) > 1e-9 * (e.T1 - e.T0),
                        _ => Vec2d.Dot(b - a, ((Straight)side).N.Perp()) < -Make.Tol,
                    };
                    if (!there) throw DoesNotFit("a side of the outline shrinks to nothing before the end");
                }
                Edge upper; Surface surface;
                // (On a curved side the bottom and the top are level lines of the surface, known exactly.)
                Coedge? level0 = null, level1 = null;
                // Where on the surface each of the face's four edges is, near enough to find it from.
                Vec2d below, across, nearer, further;
                double middle = 0.5 * (e.T0 + e.T1);
                if (side is Round arc)
                {
                    var circle = (Ellipse3)e.Curve!;
                    double part = arc.Radius(reach) / arc.R;
                    // The edge's own parameter is the angle round the centre, and always grows counter-clockwise.
                    Vertex first = arc.Forward ? raised[i] : raised[j], last = arc.Forward ? raised[j] : raised[i];
                    double t0 = Unwound((f0.ToLocal(first.P) - arc.C).Angle, e.T0), t1 = Unwound((f0.ToLocal(last.P) - arc.C).Angle, e.T1);
                    upper = new Edge(new Ellipse3(circle.O + z * height, circle.A * part, circle.B * part), t0, t1, first, last);
                    surface = Cone(arc);
                    below = new Vec2d(middle, 0); across = new Vec2d(middle, height); nearer = further = new Vec2d(middle, 0.5 * height);
                    for (int m = 0; m < 16; m++) polygon.Add(arc.C + Vec2d.FromAngle(arc.Forward ? t0 + (t1 - t0) * m / 16 : t1 + (t0 - t1) * m / 16, arc.Radius(reach)));
                }
                else if (side is Curved curve)
                {
                    // The top edge runs between the points of the curve nearest the two corners' places at the top.
                    corners[i].At(reach, out _, out double from); corners[j].At(reach, out double to, out _);
                    double t0 = Math.Min(from, to), t1 = Math.Max(from, to), lo = Math.Min(e.T0, t0), hi = Math.Max(e.T1, t1);
                    var (leaning, rail) = Leaning(curve, lo, hi);
                    surface = leaning;
                    upper = new Edge(rail, t0, t1, curve.Forward ? raised[i] : raised[j], curve.Forward ? raised[j] : raised[i]);
                    // (The surface's u runs from 0 at lo to 1 at hi, its v from 0 at the plane to 1 at the top.)
                    double U(double t) => (t - lo) / (hi - lo);
                    level0 = Make.Iso(e, side.Forward, true, 0, 1 / (hi - lo), -lo / (hi - lo));
                    level1 = Make.Iso(upper, !side.Forward, true, 1, 1 / (hi - lo), -lo / (hi - lo));
                    corners[i].At(0.5 * reach, out _, out double fromHalf); corners[j].At(0.5 * reach, out double toHalf, out _);
                    below = new Vec2d(U(middle), 0); across = new Vec2d(U(0.5 * (t0 + t1)), 1); nearer = new Vec2d(U(fromHalf), 0.5); further = new Vec2d(U(toHalf), 0.5);
                    for (int m = 0; m < 24; m++) polygon.Add(f0.ToLocal(rail.At(from + (to - from) * m / 24)));
                }
                else
                {
                    upper = Make.Line(raised[i], raised[j]);
                    var line = (Line3)e.Curve!;
                    // u along the side, v the height: a point at height v has moved in by k·v.
                    surface = new PlaneSurface(line.P, line.D, z + f0.VectorAt(((Straight)side).N) * k);
                    below = across = nearer = further = default;
                    polygon.Add(f0.ToLocal(raised[i].P));
                }
                // Once round the face: along the side, up at its far end, back along the top, down at its near end.
                Coedge On(Edge edge, bool forward, Vec2d near) =>
                    new(edge, forward, PlaneSplit.Pcurve(surface, edge.Curve!, edge.T0, edge.T1,
                        surface is PlaneSurface ? default : surface.Inverse(edge.Curve!.At(0.5 * (edge.T0 + edge.T1)), near)));
                faces.Add(Face.Make(surface, Sense(side), new[] { new Loop(new[]
                {
                    level0 ?? On(e, side.Forward, below), On(risers[j], true, further), level1 ?? On(upper, !side.Forward, across), On(risers[i], false, nearer),
                }) }));
                top.Add((upper, side.Forward));
            }
            tops.Add(top); polygons.Add(polygon);
        }
        Clear(polygons);
        return tops;

        // The cone an arc leaves: the arc's own circle at the plane, its radius changing by ∓k for each unit of height.
        ConeSurface Cone(Round r)
        {
            var circle = (Ellipse3)r.Edge.Curve!;
            return new ConeSurface(circle.O, circle.A / r.R, circle.B / r.R, z, r.R, r.Ccw ? -k : k);
        }

        // The surface an ellipse or spline leaves between two of its parameters, and its top edge's curve: the
        // straight lines from each point of the curve to the point the full distance to its inside, at the full
        // height. The top curve has the curve's own parameter, so each line joins two points with the same one.
        (LoftSurface Surface, BSpline3 Rail) Leaning(Curved c, double lo, double hi)
        {
            for (int i = 0; i <= 64; i++)
                if (!(1 - reach * c.Bend(lo + (hi - lo) * i / 64) > 1e-3)) throw DoesNotFit("a curve of the outline is drawn in past its own bend");
            Vec3d At(double u) => c.Path.At(u) + f0.VectorAt(c.Normal(u)) * reach + z * height;
            // (Moved in by d, a curve runs slower where it bends towards its inside: by the part d over its radius.)
            Vec3d Rate(double u) => c.Path.Deriv(u) * (1 - reach * c.Bend(u));
            var rail = Fit(At, Rate, lo, hi, c.Path.Breaks(lo, hi));
            // (The surface's lower curve: the spline carried on no further than the surface goes, so that the
            // surface is the whole of each of its two curves, as a spline surface has to be for other programs.)
            Curve3 foot = c.Own == null ? c.Path : Carried(c.Own, lo, hi);
            return (new LoftSurface(new[] { foot, rail }, new[] { lo, lo }, new[] { hi, hi }, new double[] { 0, 1 }, 1), rail);
        }

        // The edge a corner leaves as the outline draws in, from the corner to its place at the full height.
        Edge Riser(Corner corner, Vertex from, Vertex to, Side before, Side after)
        {
            Vec3d Place(double s) => Lift(corner.At(k * s), s);
            Vec3d Way(double s) => f0.VectorAt(corner.Rate(k * s)) * k + z;
            Edge Line() => new(new Line3(from.P, (to.P - from.P) / height), 0, height, from, to);
            // Straight, where the corner moves straight: between two straight sides, or where the sides meet smoothly.
            if (corner.Smooth || (before is Straight && after is Straight)) return Line();
            // Next to an ellipse or a spline: a spline fitted to the corner's path, its parameter the height. The
            // path's bend changes at a stroke where the nearest point of a spline passes one of the spline's knots.
            if (before is Curved || after is Curved)
            {
                var breaks = new List<double>();
                foreach (bool first in new[] { true, false })
                {
                    if ((first ? before : after) is not Curved c) continue;
                    double Foot(double s) { corner.At(k * s, out double ub, out double ua); return first ? ub : ua; }
                    double u0 = Foot(0), u1 = Foot(height);
                    foreach (double knot in c.Path.Breaks(Math.Min(u0, u1), Math.Max(u0, u1)))
                    {
                        double a = 0, b = height;
                        for (int it = 0; it < 60; it++) { double m = 0.5 * (a + b); if ((Foot(m) < knot) == (u0 < knot)) a = m; else b = m; }
                        breaks.Add(0.5 * (a + b));
                    }
                }
                return new Edge(Fit(Place, Way, 0, height, breaks), 0, height, from, to);
            }
            // Otherwise a conic, in as many arcs as keep the tangents at each arc's ends well apart.
            double turned = 0;
            for (int i = 0; i < 16; i++) turned += Vec3d.Angle(Way(height * i / 16), Way(height * (i + 1) / 16));
            if (turned <= 1e-9) return Line();
            int pieces = Math.Max(1, (int)Math.Ceiling(turned / 1.0));
            var poles = new List<Vec3d>(); var weights = new List<double>(); var knots = new List<double> { 0, 0, 0 };
            for (int m = 0; m < pieces; m++)
            {
                double a = height * m / pieces, b = height * (m + 1) / pieces;
                Vec3d p0 = m == 0 ? from.P : Place(a), p2 = m == pieces - 1 ? to.P : Place(b), t0 = Way(a), t2 = Way(b);
                // Where the tangents at the two ends cross: p0 + s·t0 = p2 + r·t2, in the curve's own plane.
                var across = Vec3d.Cross(t0, t2);
                if (!(across.LengthSquared > 1e-24 * t0.LengthSquared * t2.LengthSquared)) throw NotYet("the path of one of its corners is too nearly straight to put down as a conic");
                var p1 = p0 + t0 * (Vec3d.Dot(Vec3d.Cross(p2 - p0, t2), across) / across.LengthSquared);
                // The point of the true curve on the line from the chord's middle to that crossing gives the weight.
                Vec3d mid = (p0 + p2) * 0.5, side = Vec3d.Cross(across, p1 - mid);
                double ia = a, ib = b;
                bool positive = Vec3d.Dot(p0 - mid, side) > 0;
                for (int it = 0; it < 80; it++)
                {
                    double sm = 0.5 * (ia + ib);
                    if ((Vec3d.Dot(Place(sm) - mid, side) > 0) == positive) ia = sm; else ib = sm;
                }
                double part = Vec3d.Distance(Place(0.5 * (ia + ib)), mid) / Vec3d.Distance(p1, mid);
                if (!(part > 0 && part < 1)) throw NotYet("the path of one of its corners is too nearly straight to put down as a conic");
                if (m == 0) { poles.Add(p0); weights.Add(1); }
                poles.Add(p1); weights.Add(part / (1 - part));
                poles.Add(p2); weights.Add(1);
                knots.Add(m + 1); knots.Add(m + 1);
            }
            knots.Add(pieces);
            var curve = new BSpline3(2, knots.ToArray(), poles.ToArray(), weights.ToArray());
            // It is a conic only if the reasoning at the top of this file holds: every point of it must lie as far
            // inside both sides as it is high.
            for (int i = 1; i < 8 * pieces; i++)
            {
                var p = curve.At(i / 8.0);
                double s = Vec3d.Dot(p - f0.Origin, z), none = 0; var q = f0.ToLocal(p);
                if (Math.Abs(before.Left(q, ref none, out _) - k * s) + Math.Abs(after.Left(q, ref none, out _) - k * s) > 1e-9 * size)
                    throw new KernelException("The Tarazed kernel's tapered corner did not come out as a conic.");
            }
            return new Edge(curve, 0, pieces, from, to);
        }
    }

    /// <summary>
    /// A spline with a straight piece put on at an end, or both, so that it runs from lo to hi: along its direction
    /// there and at the speed it has there (its parameter runs on evenly). The same curve between its own ends.
    /// (Rolling.Straightened, to a given parameter at each end and not a given length at both.)
    /// </summary>
    private static BSpline3 Carried(BSpline3 c, double lo, double hi)
    {
        int p = c.Degree, n = c.Poles.Length;
        double a = c.First, b = c.Last;
        bool before = lo < a - 1e-12 * (b - a), after = hi > b + 1e-12 * (b - a);
        if (!before && !after) return c;
        Vec3d d0 = c.Deriv(a), d1 = c.Deriv(b);
        // A straight piece of a spline of degree p: p + 1 poles evenly along it; the knot where it joins the curve
        // is p deep, which leaves the curve's own pieces as they were.
        var knots = new List<double>(); var poles = new List<Vec3d>();
        if (before) { for (int i = 0; i <= p; i++) knots.Add(lo); for (int i = 0; i < p; i++) knots.Add(a); for (int k = p; k >= 1; k--) poles.Add(c.Poles[0] - d0 * ((a - lo) * k / p)); }
        else for (int i = 0; i <= p; i++) knots.Add(a);
        for (int i = p + 1; i < n; i++) knots.Add(c.Knots[i]);
        poles.AddRange(c.Poles);
        if (after) { for (int i = 0; i < p; i++) knots.Add(b); for (int i = 0; i <= p; i++) knots.Add(hi); for (int k = 1; k <= p; k++) poles.Add(c.Poles[n - 1] + d1 * ((hi - b) * k / p)); }
        else for (int i = 0; i <= p; i++) knots.Add(b);
        return new BSpline3(p, knots.ToArray(), poles.ToArray());
    }

    /// <summary>An angle, taken the whole turns round that bring it nearest to another.</summary>
    private static double Unwound(double angle, double near) => angle + Math.Round((near - angle) / MathX.TwoPi) * MathX.TwoPi;

    /// <summary>
    /// The outlines at the top must not cross themselves or each other, and each must still run the way it did:
    /// two parts of the outline that have run into each other would leave a body that passes through itself.
    /// (Drawing in only ever brings parts closer, and letting out likewise, so the top is where it shows.)
    /// </summary>
    private static void Clear(List<List<Vec2d>> polygons)
    {
        for (int a = 0; a < polygons.Count; a++)
        {
            var p = polygons[a];
            double area = 0;
            for (int i = 0; i < p.Count; i++) area += Vec2d.Cross(p[i], p[(i + 1) % p.Count]);
            // The outer outline runs counter-clockwise, the holes clockwise.
            if (a == 0 ? !(area > 0) : !(area < 0)) throw DoesNotFit("the outline turns inside out before the end");
            for (int b = a; b < polygons.Count; b++)
            {
                var q = polygons[b];
                for (int i = 0; i < p.Count; i++)
                    for (int j = a == b ? i + 2 : 0; j < q.Count; j++)
                    {
                        if (a == b && i == 0 && j == q.Count - 1) continue;
                        Vec2d p0 = p[i], p1 = p[(i + 1) % p.Count], q0 = q[j], q1 = q[(j + 1) % q.Count];
                        double d1 = Vec2d.Cross(p1 - p0, q0 - p0), d2 = Vec2d.Cross(p1 - p0, q1 - p0), d3 = Vec2d.Cross(q1 - q0, p0 - q0), d4 = Vec2d.Cross(q1 - q0, p1 - q0);
                        if (d1 * d2 < 0 && d3 * d4 < 0) throw DoesNotFit("parts of the outline run into each other before the end");
                    }
            }
        }
    }
}
