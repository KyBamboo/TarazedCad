using System.Runtime.CompilerServices;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// Where a flat face cuts a surface of straight lines between two curves (the flank of a thread, the wall of a tapered
// extrude or of an outline wrapped round a cylinder).
//
// Each of the surface's straight lines meets the plane in one point, and there is a formula for where: with a and b
// the two curves' points at u, the line is a + v·(b − a), and it is in the plane n·x = h at
//
//     v(u) = (h − n·a) / (n·(b − a)).
//
// So the cut is the curve a + v(u)·(b − a) by u, wherever v(u) is between the two curves; nothing has to be searched
// for or followed step by step (which is what a free-form face against a plane otherwise takes: March.cs, a tenth
// of a second for each pair of faces, and a flat cut across a thread meets dozens of flanks). The curve is not a
// spline, so one is fitted to it (Followed), stretch by stretch between the knots of the surface's curves, and a
// second one to (u, v(u)), which is the same curve drawn on the surface's own map: the cut is told that trace
// (TraceOf) and does not have to find it again by looking for the nearest point of the surface to each point of the
// curve.
//
// A round hole across such a surface is cut by formula as well: each straight line meets the cylinder in two points
// or none, and where the two run into each other the cut is followed by a parameter that passes smoothly through
// (CylinderSections).
//
// Left to the general way: a plane that holds one of the surface's own straight lines and is also cut by the rest of
// the surface near it, a surface that closes on itself, a surface through more than two curves.

/// <summary>Cuts through surfaces of straight lines by formula.</summary>
internal static class Ruled
{
    // The traces of the curves made here, each on the surface it was cut from. (Kept as long as the curve is.)
    private static readonly ConditionalWeakTable<Curve3, List<(Surface On, Curve2 Trace)>> Traces = new();

    /// <summary>The trace of a curve on a surface, where the curve was made here and came with one.</summary>
    public static Curve2? TraceOf(Curve3 curve, Surface on)
    {
        if (Traces.TryGetValue(curve, out var list))
            foreach (var (surface, trace) in list)
                if (ReferenceEquals(surface, on)) return trace;
        return null;
    }

    /// <summary>
    /// A surface as straight lines, one for each u: the point a(u) where the line starts (v = 0), the step across to
    /// where v = 1, and how both change with u.
    /// </summary>
    private sealed class Lines
    {
        public required Surface Surface;
        /// <summary>The stretch of u the surface has lines for.</summary>
        public double First, Last;
        public required RulingAt At;
    }
    private delegate void RulingAt(double u, out Vec3d a, out Vec3d da, out Vec3d across, out Vec3d dacross);

    /// <summary>
    /// The surface's straight lines, if it is made of them and has an end in u: the surface between two curves, and
    /// a spline carried straight along a direction (the side of an extruded spline). Null for any other.
    /// </summary>
    private static Lines? LinesOf(Surface surface)
    {
        if (surface is LoftSurface { VDegree: 1, Curves.Count: 2, UClosed: false } loft)
        {
            Curve3 first = loft.Curves[0], second = loft.Curves[1];
            double from0 = loft.From[0], from1 = loft.From[1], rate0 = loft.To[0] - from0, rate1 = loft.To[1] - from1;
            return new Lines
            {
                Surface = loft, First = 0, Last = 1,
                At = (double u, out Vec3d a, out Vec3d da, out Vec3d across, out Vec3d dacross) =>
                {
                    first.Eval(from0 + u * rate0, out a, out da);
                    second.Eval(from1 + u * rate1, out var b, out var db);
                    da *= rate0; db *= rate1;
                    across = b - a; dacross = db - da;
                },
            };
        }
        if (surface is ExtrusionSurface { Basis: BSpline3 basis } swept)
        {
            var along = swept.D;
            return new Lines
            {
                Surface = swept, First = basis.First, Last = basis.Last,
                At = (double u, out Vec3d a, out Vec3d da, out Vec3d across, out Vec3d dacross) =>
                {
                    basis.Eval(u, out a, out da);
                    across = along; dacross = Vec3d.Zero;
                },
            };
        }
        // The side of an extruded spline moved off itself (the inside of such a body hollowed, v198): still straight
        // lines along the same direction, each starting the distance off the spline, square to it.
        if (surface is OffsetSurface { Basis: ExtrusionSurface { Basis: BSpline3 spline } pushed } off)
        {
            Vec3d along = pushed.D;
            double d = off.D;
            return new Lines
            {
                Surface = off, First = Math.Max(spline.First, off.UFirst), Last = Math.Min(spline.Last, off.ULast),
                At = (double u, out Vec3d a, out Vec3d da, out Vec3d across, out Vec3d dacross) =>
                {
                    spline.Eval(u, out var at, out var rate);
                    // The natural normal, rate × along made a unit; how it turns with u takes the spline's bend.
                    Vec3d cross = Vec3d.Cross(rate, along), bent = Vec3d.Cross(spline.Deriv2(u), along);
                    double length = cross.Length;
                    var n = cross / length;
                    a = at + n * d;
                    da = rate + (bent - n * Vec3d.Dot(bent, n)) * (d / length);
                    across = along; dacross = Vec3d.Zero;
                },
            };
        }
        // A cylinder or a cone: its own lines, round and round (no end in u; the caller says which stretch). Not
        // among the surfaces Has answers for: where two bodies are joined these have older ways of their own, and
        // this is asked for only where a face mover's edge could not be followed otherwise (see Retarget.Between).
        if (surface is CylinderSurface or ConeSurface)
            return new Lines
            {
                Surface = surface, First = double.NegativeInfinity, Last = double.PositiveInfinity,
                At = (double u, out Vec3d a, out Vec3d da, out Vec3d across, out Vec3d dacross) =>
                {
                    // (Straight in v: the point at v is a + v·across, and how across turns with u is the
                    // difference of ∂u between v = 1 and v = 0.)
                    surface.Eval(u, 0, out a, out da, out across);
                    surface.Eval(u, 1, out _, out var further, out _);
                    dacross = further - da;
                },
            };
        return null;
    }

    /// <summary>Whether a surface is one of straight lines that this file has formulas for.</summary>
    public static bool Has(Surface surface) => surface is LoftSurface or ExtrusionSurface or OffsetSurface { Basis: ExtrusionSurface { Basis: BSpline3 } };

    /// <summary>
    /// The curves in which the plane n·x = h cuts the surface, within the stretch of it given (a face's own, and a
    /// little more all round so that each curve reaches the face's edges). Null when this is not a case for the
    /// formula.
    /// </summary>
    public static List<Curve3>? PlaneSections(Surface surface, Vec3d n, double h, double uLo, double uHi, double vLo, double vHi, double tol)
    {
        if (LinesOf(surface) is not { } lines) return null;
        var s = lines.Surface;
        // At u: how far the line's start is from the plane and how fast the line across leaves it (g, e), how both
        // change with u, and the line itself.
        void Rails(double u, out Vec3d a, out Vec3d da, out Vec3d across, out Vec3d dacross, out double g, out double e, out double dg, out double de)
        {
            lines.At(u, out a, out da, out across, out dacross);
            g = Vec3d.Dot(n, a) - h; e = Vec3d.Dot(n, across); dg = Vec3d.Dot(n, da); de = Vec3d.Dot(n, dacross);
        }
        double uWide = Math.Max(uHi - uLo, 1e-6), vWide = Math.Max(vHi - vLo, 1e-6);
        double u0 = Math.Max(lines.First, uLo - 0.02 * uWide), u1 = Math.Min(lines.Last, uHi + 0.02 * uWide);
        double v0 = vLo - 0.05 * vWide, v1 = vHi + 0.05 * vWide;
        if (!(u1 - u0 > 1e-9)) return null;

        // Places along u, close enough that the curve does not come into the stretch and leave it again between two.
        var marks = new List<double> { u0 };
        marks.AddRange(s.UBreaks(u0, u1));
        marks.Add(u1);
        int each = Math.Max(2, (int)Math.Ceiling(96.0 / (marks.Count - 1)));
        var steps = new List<double>();
        for (int i = 0; i + 1 < marks.Count; i++)
            for (int j = 0; j < each; j++) steps.Add(marks[i] + (marks[i + 1] - marks[i]) * j / each);
        steps.Add(u1);

        double longest = 0, fastest = 0;
        // Where the line at u meets the plane (v), or that it does not (it lies along the plane): NaN.
        double Where(double u)
        {
            Rails(u, out _, out var da, out var across, out _, out double g, out double e, out _, out _);
            longest = Math.Max(longest, across.Length); fastest = Math.Max(fastest, da.Length);
            return Math.Abs(e) <= 1e-13 * across.Length ? double.NaN : -g / e;
        }
        bool Within(double v) => v >= v0 && v <= v1;      // (false for NaN)
        var at = steps.Select(Where).ToList();
        // Which way the line across leaves the plane at each place. Where that turns over between two places the
        // line lies along the plane somewhere in between, and v runs off to one side and comes back from the other.
        var leaves = steps.Select(u => { Rails(u, out _, out _, out _, out _, out _, out double e, out _, out _); return e > 0; }).ToList();
        // Where that happens, the places either side of it are in two different stretches of the curve, however
        // near each other they are: between them it goes off the top of the surface and comes back at the bottom.
        // So the list of places is given two more there, one on each side as close to the turn-over as numbers go,
        // with the curve infinitely far out, and a wall between them that nothing below looks across. (Left out,
        // a curve that climbs through the whole stretch next to such a place, between two places where it is
        // outside, was not found at all: a flat face that all but holds one of a thread flank's lines cuts the
        // flank along that line, and that was the piece missing.)
        var us = new List<double>(); var vs = new List<double>(); var wall = new List<bool>();
        for (int i = 0; i < steps.Count; i++)
        {
            us.Add(steps[i]); vs.Add(at[i]); wall.Add(false);
            if (i + 1 == steps.Count || leaves[i] == leaves[i + 1]) continue;
            bool ea = leaves[i];
            double lo = steps[i], hi = steps[i + 1];
            for (int k = 0; k < 80; k++)
            {
                double mid = 0.5 * (lo + hi);
                if (mid == lo || mid == hi) break;
                Rails(mid, out _, out _, out _, out _, out _, out double em, out _, out _);
                if (em > 0 == ea) lo = mid; else hi = mid;
            }
            Rails(0.5 * (lo + hi), out _, out _, out _, out _, out double g, out _, out _, out _);
            // A plane that holds one of the surface's own lines: the line itself is a cut, but what else is one
            // near it the formula cannot say (there it is nothing divided by nothing).
            if (Math.Abs(g) <= 100 * tol) return null;
            // v = −g/e: which way it runs off before the turn-over, and the other way after.
            double before = (g > 0) == ea ? double.NegativeInfinity : double.PositiveInfinity;
            if (lo > steps[i]) { us.Add(lo); vs.Add(before); wall.Add(true); } else wall[^1] = true;
            if (hi < steps[i + 1]) { us.Add(hi); vs.Add(-before); wall.Add(false); }
        }

        // The stretches of u over which the curve is inside: runs of places that are, each run carried out to
        // where the curve crosses the stretch's edge (found by halving, between the last place inside and the
        // first outside).
        double Edge(double inside, double outside)
        {
            for (int k = 0; k < 60; k++)
            {
                double mid = 0.5 * (inside + outside);
                if (Within(Where(mid))) inside = mid; else outside = mid;
            }
            return inside;
        }
        var runs = new List<(double From, double To)>();
        for (int i = 0; i < us.Count; i++)
        {
            if (!Within(vs[i]))
            {
                // Out on one side here and on the other at the next place, with the line never along the plane
                // between: the curve crosses the whole stretch in between the two.
                if (i + 1 < us.Count && !wall[i] && !double.IsNaN(vs[i]) && !double.IsNaN(vs[i + 1]) && !Within(vs[i + 1]) && vs[i] < v0 != vs[i + 1] < v0)
                {
                    double lo = us[i], hi = us[i + 1]; bool below = vs[i] < v0;
                    double mid = 0.5 * (lo + hi);
                    for (int k = 0; k < 60; k++)
                    {
                        mid = 0.5 * (lo + hi);
                        double v = Where(mid);
                        if (double.IsNaN(v)) return null;
                        if (Within(v)) break;
                        if (v < v0 == below) lo = mid; else hi = mid;
                    }
                    if (Within(Where(mid))) runs.Add((Edge(mid, us[i]), Edge(mid, us[i + 1])));
                }
                continue;
            }
            int last = i;
            while (last + 1 < us.Count && Within(vs[last + 1])) last++;
            runs.Add((i == 0 ? u0 : Edge(us[i], us[i - 1]), last + 1 == us.Count ? u1 : Edge(us[last], us[last + 1])));
            i = last;
        }

        var found = new List<Curve3>();
        foreach (var (from, to) in runs)
        {
            // (A curve that crosses the stretch within a millionth of it runs all but along one of the surface's
            // lines: by u it cannot be followed.)
            if (!(to - from > 1e-6 * (u1 - u0)))
            {
                // (Unless it only looks in over one edge of the stretch and out again: that is no cut of this face.)
                double a = Where(from), b = Where(to), middle = 0.5 * (v0 + v1);
                if (a < middle == b < middle) continue;
                return null;
            }
            Vec3d Point(double u)
            {
                Rails(u, out var a, out _, out var across, out _, out double g, out double e, out _, out _);
                return a + across * (-g / e);
            }
            Vec3d Rate(double u)
            {
                Rails(u, out _, out var da, out var across, out var dacross, out double g, out double e, out double dg, out double de);
                double v = -g / e, dv = -(dg * e - g * de) / (e * e);
                return da + dacross * v + across * dv;
            }
            Vec3d Mapped(double u) { Rails(u, out _, out _, out _, out _, out double g, out double e, out _, out _); return new Vec3d(u, -g / e, 0); }
            Vec3d MappedRate(double u)
            {
                Rails(u, out _, out _, out _, out _, out double g, out double e, out double dg, out double de);
                return new Vec3d(1, -(dg * e - g * de) / (e * e), 0);
            }
            // A cut that is straight (across a wall between two straight lines, level with them) is a straight line,
            // not a spline that follows one.
            {
                Vec3d start = Point(from), end = Point(to), along = end - start;
                double length = along.Length, off = 0;
                if (length > tol)
                {
                    for (int i = 1; i < 16; i++)
                    {
                        var p = Point(from + (to - from) * i / 16) - start;
                        off = Math.Max(off, (p - along * (Vec3d.Dot(p, along) / (length * length))).Length);
                    }
                    if (off <= 1e-12 * Math.Max(1, length)) { found.Add(new Line3(start, along)); continue; }
                }
            }
            KernelException Refusal() => new("The Tarazed kernel cannot follow closely enough the curve in which a flat face cuts a surface of straight lines.");
            var breaks = s.UBreaks(from, to).ToList();
            BSpline3 curve, trace;
            try
            {
                curve = Followed.Spline(Point, Rate, null, from, to, breaks, 2e-10, Refusal);
                // The trace is followed in lengths, not in (u, v): u times how fast the surface's curves run, v
                // times how long its lines are (see Fit).
                double wide = Math.Max(fastest, 1e-9), tall = Math.Max(longest, 1e-9);
                var lengths = Followed.Spline(u => { var m = Mapped(u); return new Vec3d(m.X * wide, m.Y * tall, 0); }, u => { var m = MappedRate(u); return new Vec3d(m.X * wide, m.Y * tall, 0); }, null, from, to, breaks, 2e-10, Refusal);
                trace = new BSpline3(lengths.Degree, lengths.Knots, lengths.Poles.Select(x => new Vec3d(x.X / wide, x.Y / tall, 0)).ToArray());
            }
            catch (KernelException) { return null; }
            Traces.Add(curve, new List<(Surface, Curve2)> { (s, new BSpline2(trace)) });
            found.Add(curve);
        }
        return found;
    }
    /// <summary>
    /// The curves in which a surface that a line meets where a quadratic says (a cylinder, such as a hole drilled
    /// across a thread; a cone; a ball; each round or squashed) cuts the surface of straight lines, within the
    /// stretch of it given and a little more. Null when this is not a case for the formula.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The surface's straight line at u, a + v·D, is on the other surface where A·v² + B·v + C = 0, with A, B and
    /// C worked out from a and D by the other surface (Surface.LineSquare; all three change with u). So over every stretch
    /// of u where B² − 4·A·C is above nothing there are two cuts, v = (−B ± √(B² − 4AC)) / 2A, and where it comes
    /// down to nothing the two run into each other: the cut turns back there, touching that one line of the
    /// surface. By u it cannot be followed through such a place (it stands upright on the map), but it can by a
    /// parameter that takes the root out:
    /// </para>
    /// <para>
    /// between two such places p and q the cut is a closed ring; with u = middle + half·cos t the root is
    /// half·sin t·√k, where k = (B² − 4AC) / ((u − p)(q − u)) is nowhere nothing, and the ring is one smooth curve
    /// by t from 0 round to a full turn, the upper cut first and the lower one back. With one such place p, and the
    /// far end of the stretch open, u = p + t² and the root is t·√k: the lower cut for t below nothing, the upper
    /// above. With none the two cuts are apart, each a curve by u.
    /// </para>
    /// <para>
    /// A spline is fitted to each curve, and one to its trace on the surface's map, as for a flat cut. The rate
    /// either needs, and how the rate changes, are taken from the curve's own points close by (seven of them, all
    /// within the same smooth stretch), which is good to a dozen digits and spares working out by hand how k
    /// changes.
    /// </para>
    /// <para>
    /// Left to the general way: a surface along one of this surface's own lines, one that only touches it, a cut too
    /// small to show between the places looked at.
    /// </para>
    /// </remarks>
    public static List<Curve3>? SquareSections(Surface surface, Surface other, double uLo, double uHi, double vLo, double vHi, double tol)
    {
        if (LinesOf(surface) is not { } lines) return null;
        var s = lines.Surface;
        // The line at u and the three numbers of its meeting with the other surface.
        bool none = false;
        void Line(double u, out Vec3d a, out Vec3d across, out double qa, out double qb, out double qc)
        {
            lines.At(u, out a, out _, out across, out _);
            if (other.LineSquare(new Line3(a, across)) is not { } square) { none = true; qa = 1; qb = qc = 0; return; }
            (qa, qb, qc) = (square.A, square.B, square.C);
        }
        double Under(double u) { Line(u, out _, out _, out double qa, out double qb, out double qc); return qb * qb - 4 * qa * qc; }

        double uWide = Math.Max(uHi - uLo, 1e-6), vWide = Math.Max(vHi - vLo, 1e-6);
        double u0 = Math.Max(lines.First, uLo - 0.02 * uWide), u1 = Math.Min(lines.Last, uHi + 0.02 * uWide);
        double v0 = vLo - 0.05 * vWide, v1 = vHi + 0.05 * vWide;
        if (!(u1 - u0 > 1e-9)) return null;
        var knots = s.UBreaks(u0, u1).ToList();
        var marks = new List<double> { u0 };
        marks.AddRange(knots);
        marks.Add(u1);
        int each = Math.Max(2, (int)Math.Ceiling(128.0 / (marks.Count - 1)));
        var steps = new List<double>();
        for (int i = 0; i + 1 < marks.Count; i++)
            for (int j = 0; j < each; j++) steps.Add(marks[i] + (marks[i + 1] - marks[i]) * j / each);
        steps.Add(u1);
        // More lines where the other surface is small. The lines above are 128 to the stretch whatever is being
        // cut: over a wall of 419 mm they are 3 mm apart, and a ball of 0.2 mm on the wall, a pin of 0.2 mm
        // through it or the tip of a cone lay between two of them. None of the lines then meets the thing, which
        // reads as "these two faces do not meet": the wall less the ball came back as the wall, and what the wall
        // and a small cone have in common as the whole cone, with nothing said. So between two neighbouring lines
        // that the thing could lie between (how far each passes from it, together, is no more than one and a half
        // times the way from one line to the other: a distance changes by no more than the way gone), a line is
        // put half way, and so on until the lines are half the thing's radius apart or it is clear of them.
        {
            // How far the line at u passes clear of the other surface (below nothing: through it), where on the
            // line that is, and the other surface's radius there.
            (double Clear, Vec3d Foot, double Radius)? Passes(double u)
            {
                lines.At(u, out var a, out _, out var across, out _);
                var d = across.Normalized();
                if (other is SphereSurface ball)
                {
                    var foot = a + d * Vec3d.Dot(ball.O - a, d);
                    double radius = Math.Max(ball.A.Length, Math.Max(ball.B.Length, ball.C.Length));
                    return (Vec3d.Distance(foot, ball.O) - radius, foot, radius);
                }
                Vec3d o, axis; double r0, dr, wide;
                if (other is CylinderSurface pin) { o = pin.O; axis = pin.C; r0 = 1; dr = 0; wide = Math.Max(pin.A.Length, pin.B.Length); }
                else if (other is ConeSurface taper) { o = taper.O; axis = taper.C; r0 = taper.R0; dr = taper.DR; wide = Math.Max(taper.A.Length, taper.B.Length); }
                else return null;
                // The nearest points of the line and of the other surface's axis, and its radius at that height.
                double length = axis.Length; var k = axis / length;
                var w = a - o; double dk = Vec3d.Dot(d, k), wd = Vec3d.Dot(w, d), wk = Vec3d.Dot(w, k), det = 1 - dk * dk;
                double t = det > 1e-12 ? (dk * wk - wd) / det : -wd, z = det > 1e-12 ? (wk - dk * wd) / det : wk;
                var on = a + d * t;
                return (Vec3d.Distance(on, o + k * z) - Math.Abs(r0 + dr * z / length) * wide, on, Math.Abs(r0 + dr * z / length) * wide);
            }
            // (A cone's radius goes down to nothing at its tip: not finer than a hundred tolerances for that.)
            var finer = new List<double>(); int added = 0; bool tooMany = false;
            void Between(double ua, (double Clear, Vec3d Foot, double Radius) pa, double ub, (double Clear, Vec3d Foot, double Radius) pb, int depth)
            {
                double apart = Vec3d.Distance(pa.Foot, pb.Foot), thin = Math.Max(Math.Max(pa.Radius, pb.Radius), 100 * tol);
                if (depth >= 24 || apart <= 0.5 * thin || pa.Clear + pb.Clear > 1.5 * apart) return;
                if (++added > 20000) { tooMany = true; return; }
                double um = 0.5 * (ua + ub);
                if (Passes(um) is not { } pm) return;
                Between(ua, pa, um, pm, depth + 1);
                finer.Add(um);
                Between(um, pm, ub, pb, depth + 1);
            }
            var all = new List<double>(steps.Count);
            for (int i = 0; i < steps.Count; i++)
            {
                all.Add(steps[i]);
                if (i + 1 == steps.Count || Passes(steps[i]) is not { } here || Passes(steps[i + 1]) is not { } next) continue;
                finer.Clear();
                Between(steps[i], here, steps[i + 1], next, 0);
                if (tooMany) return null;
                all.AddRange(finer);
            }
            steps = all;
        }
        var under = new double[steps.Count];
        double largest = 0;
        bool firstSign = true;
        for (int i = 0; i < steps.Count; i++)
        {
            lines.At(steps[i], out var a, out _, out var across, out _);
            if (other.LineSquare(new Line3(a, across)) is not { } square) return null;
            double qa = square.A, qb = square.B, qc = square.C;
            // (A line of the surface along the other surface: no two cuts to speak of. Nor where that changes
            // from one side to the other, as it can on a cone.)
            if (Math.Abs(qa) <= 1e-9 * square.Scale || (i > 0 && qa > 0 != firstSign)) return null;
            if (i == 0) firstSign = qa > 0;
            under[i] = qb * qb - 4 * qa * qc;
            largest = Math.Max(largest, Math.Abs(under[i]));
        }
        if (largest == 0) return null;
        // (Only touching, or all but: what is under the root comes within a hair of nothing between two places
        // without crossing it there.)
        for (int i = 1; i + 1 < steps.Count; i++)
            if (Math.Abs(under[i]) <= 1e-9 * largest && under[i - 1] > 0 == under[i + 1] > 0) return null;

        // Where it crosses nothing, to the last digit, on the side where it is not below.
        double Turn(double above, double below)
        {
            for (int k = 0; k < 80; k++)
            {
                double mid = 0.5 * (above + below);
                if (mid == above || mid == below) break;
                if (Under(mid) >= 0) above = mid; else below = mid;
            }
            return above;
        }
        var found = new List<Curve3>();
        for (int i = 0; i < steps.Count; i++)
        {
            if (!(under[i] > 0)) continue;
            int last = i;
            while (last + 1 < steps.Count && under[last + 1] > 0) last++;
            bool turnsAtStart = i > 0, turnsAtEnd = last + 1 < steps.Count;
            double p = turnsAtStart ? Turn(steps[i], steps[i - 1]) : u0, q = turnsAtEnd ? Turn(steps[last], steps[last + 1]) : u1;
            i = last;
            if (!(q - p > 1e-9 * (u1 - u0))) return null;

            // The ways the cut is run along: its parameter's range, u by it, and what multiplies the root.
            double middle = 0.5 * (p + q), half = 0.5 * (q - p), keep = 1e-8 * (q - p);
            var ways = new List<(double From, double To, Func<double, double> U, Func<double, double> Factor, bool Ring)>();
            if (turnsAtStart && turnsAtEnd) ways.Add((0, 2 * Math.PI, t => middle + half * Math.Cos(t), t => half * Math.Sin(t), true));
            else if (turnsAtStart) { double w = Math.Sqrt(q - p); ways.Add((-w, w, t => p + t * t, t => t, false)); }
            else if (turnsAtEnd) { double w = Math.Sqrt(q - p); ways.Add((-w, w, t => q - t * t, t => t, false)); }
            else { ways.Add((p, q, t => t, _ => 1, false)); ways.Add((p, q, t => t, _ => -1, false)); }
            // What is under the root, divided by what brings it to nothing at the places where the cut turns: k.
            // (Within a hundred-millionth of such a place it is nothing by nothing; k is taken that far inside,
            // where it differs by less than anything here is good to.)
            double K(double u)
            {
                if (turnsAtStart && u - p < keep) u = p + keep;
                if (turnsAtEnd && q - u < keep) u = q - keep;
                double m = (turnsAtStart ? u - p : 1) * (turnsAtEnd ? q - u : 1);
                return Math.Max(0, Under(u)) / m;
            }
            foreach (var (from, to, uOf, factor, ring) in ways)
            {
                // The cut at t: where on the map, and where in space. (The line at u is worked out once for both,
                // and for k as well wherever k is taken at u itself.)
                (double U, double V, Vec3d P) Cut(double t)
                {
                    double u = Math.Clamp(uOf(t), p, q);
                    Line(u, out var a, out var across, out double qa, out double qb, out double qc);
                    bool nearTurn = (turnsAtStart && u - p < keep) || (turnsAtEnd && q - u < keep);
                    double k = nearTurn ? K(u) : Math.Max(0, qb * qb - 4 * qa * qc) / ((turnsAtStart ? u - p : 1) * (turnsAtEnd ? q - u : 1));
                    double v = (-qb + factor(t) * Math.Sqrt(k)) / (2 * qa);
                    return (u, v, a + across * v);
                }
                // Where the surface's curves have their knots, by this parameter: the cut is smooth between.
                var joints = new List<double>();
                foreach (double knot in knots)
                {
                    if (!(knot > p + keep) || !(knot < q - keep)) continue;
                    if (turnsAtStart && turnsAtEnd) { double t = Math.Acos(Math.Clamp((knot - middle) / half, -1, 1)); joints.Add(t); joints.Add(2 * Math.PI - t); }
                    else if (turnsAtStart) { double t = Math.Sqrt(knot - p); joints.Add(t); joints.Add(-t); }
                    else if (turnsAtEnd) { double t = Math.Sqrt(q - knot); joints.Add(t); joints.Add(-t); }
                    else joints.Add(knot);
                }
                joints.Sort();
                if (!Fit(lines, Cut, from, to, ring, joints, v0, v1, p, q, found)) return null;
            }
        }
        if (none) return null;
        return found;
    }
    /// <summary>
    /// The curves in which a ring (a round along an arc, the neck of a turned part) cuts the surface of straight
    /// lines. A line meets a ring where a polynomial of the fourth degree says (Surface.LinePolynomial), in four
    /// points, two or none, so there is no formula for the points themselves; what follows needs none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lines are gone along by u, each one's meeting points in order. Where the number of points changes, two of
    /// them have run into each other: the cut turns back there. That gives the cut's whole layout: stretches that
    /// run on by u (one meeting point followed from line to line), joined in pairs at the places where they turn.
    /// </para>
    /// <para>
    /// Through a turn the cut is followed as for a quadratic, by a parameter that takes the root out, only the
    /// parts of the formula come from the polynomial g(v) of the line at u itself. Between the two points that run
    /// together g has a highest or lowest place m (a root of g′, which is found without trouble however close the
    /// two points are). About m, g is g0 + g2·e² + g3·e³ + g4·e⁴, so the two points are at m + e with
    /// e·√(1 + (g3/g2)·e + (g4/g2)·e²) = ±√(−g0/g2). What is under that last root goes through nothing at the
    /// turn, straight; divided by the distance from the turn it is nowhere nothing (k), and with u = turn + t² the
    /// right-hand side is t·√k: smooth in t, below nothing for the one point and above for the other.
    /// </para>
    /// <para>
    /// Each turn is given the stretch of u next to it (up to half way to the next turn of either of its two
    /// points), where two points turn at both ends of one stretch the whole of it as a closed ring, and what is
    /// left between is followed by u. Where two such pieces join inside a face, the place is reported as a point
    /// the cut has to stop at (the edge is in two pieces there).
    /// </para>
    /// </remarks>
    /// <param name="stops">Filled with the points where one curve ends and the next begins.</param>
    public static List<Curve3>? PolySections(Surface surface, Surface other, double uLo, double uHi, double vLo, double vHi, double tol, List<Vec3d>? stops)
    {
        if (LinesOf(surface) is not { } lines) return null;
        var s = lines.Surface;
        double[]? Poly(double u) { lines.At(u, out var a, out _, out var across, out _); return other.LinePolynomial(new Line3(a, across)); }
        if (Poly(0.5 * (uLo + uHi)) == null) return null;
        double[] RootsAt(double u) => Poly(u) is { } c ? Geo.RealRoots(c) : Array.Empty<double>();

        double uWide = Math.Max(uHi - uLo, 1e-6), vWide = Math.Max(vHi - vLo, 1e-6);
        double u0 = Math.Max(lines.First, uLo - 0.02 * uWide), u1 = Math.Min(lines.Last, uHi + 0.02 * uWide);
        double v0 = vLo - 0.05 * vWide, v1 = vHi + 0.05 * vWide;
        if (!(u1 - u0 > 1e-9)) return null;
        var knots = s.UBreaks(u0, u1).ToList();
        var marks = new List<double> { u0 };
        marks.AddRange(knots);
        marks.Add(u1);
        int each = Math.Max(2, (int)Math.Ceiling(256.0 / (marks.Count - 1)));
        var steps = new List<double>();
        for (int i = 0; i + 1 < marks.Count; i++)
            for (int j = 0; j < each; j++) steps.Add(marks[i] + (marks[i + 1] - marks[i]) * j / each);
        steps.Add(u1);
        // Closer lines where the ring is. (The 256 are spread over the whole face. On a wall 400 mm long they are
        // 1.6 mm apart, and a ring of 0.4 mm wire lying in it was between two of them at every place it crosses:
        // no meeting point was ever seen, the wall was taken not to meet the ring, and the wall less the ring
        // came back as the wall, with no error. Thicker rings were seen, but too coarsely to tell their two
        // closed cuts apart where they graze the wall.) A line that is to meet the ring passes its middle no
        // farther off than the ring reaches; where two neighbouring lines do, or come that near together with
        // the way between them, lines are put between, no farther apart than half the wire's radius.
        if (other is TorusSurface ring)
        {
            double scale = Math.Max(ring.A.Length, Math.Max(ring.B.Length, ring.C.Length)), thin = Math.Abs(ring.Rt) * Math.Min(ring.A.Length, Math.Min(ring.B.Length, ring.C.Length));
            double reach = (Math.Abs(ring.R) + Math.Abs(ring.Rt)) * scale;
            (Vec3d Foot, double Off) Passes(double u)
            {
                lines.At(u, out var a, out _, out var across, out _);
                var d = across.Normalized(); var foot = a + d * Vec3d.Dot(ring.O - a, d);
                return (foot, Vec3d.Distance(foot, ring.O));
            }
            if (thin > 0)
            {
                var closer = new List<double>(steps.Count) { steps[0] };
                var last = Passes(steps[0]);
                int added = 0;
                for (int i = 1; i < steps.Count; i++)
                {
                    var here = Passes(steps[i]);
                    double apart = Vec3d.Distance(last.Foot, here.Foot);
                    if (Math.Min(last.Off, here.Off) <= reach + apart && apart > 0.5 * thin)
                    {
                        int parts = (int)Math.Min(4096, Math.Ceiling(apart / (0.5 * thin)));
                        if (added + parts > 200000) return null;
                        added += parts;
                        for (int k = 1; k < parts; k++) closer.Add(steps[i - 1] + (steps[i] - steps[i - 1]) * k / parts);
                    }
                    closer.Add(steps[i]);
                    last = here;
                }
                steps = closer;
            }
        }

        // The stretches (one meeting point followed along u) and the turns (two of them run together).
        var arcs = new List<Arc>(); var turns = new List<Turn>();
        var current = new List<Arc>();
        var first = RootsAt(steps[0]);
        List<double[]> rootsAtSteps;
        foreach (double v in first) { var arc = new Arc { Start = u0 }; arc.Add(steps[0], v); arcs.Add(arc); current.Add(arc); }
        double At(int count, double with, double without)
        {
            // Where the number of meeting points changes, to the last digit, on the side that has the more.
            for (int k = 0; k < 80; k++)
            {
                double mid = 0.5 * (with + without);
                if (mid == with || mid == without) break;
                if (RootsAt(mid).Length >= count) with = mid; else without = mid;
            }
            return with;
        }
        // Which two neighbours of the longer list are the pair the shorter one has not: the two that leave the rest
        // matching it best.
        int Extra(double[] longer, double[] shorter)
        {
            int best = 0; double least = double.MaxValue;
            for (int j = 0; j + 1 < longer.Length; j++)
            {
                double sum = 0;
                for (int k = 0, m = 0; k < longer.Length; k++) { if (k == j || k == j + 1) continue; sum += Math.Abs(longer[k] - shorter[m++]); }
                if (sum < least) { least = sum; best = j; }
            }
            return best;
        }
        // The same where the longer list has two pairs or more that the shorter has not. Two turns at one and the same
        // place along the lines cannot be told apart by looking between: a ring standing across the wall so that its
        // two cuts lie one above the other comes into being at both at once, to the last digit. Every way of leaving
        // out that many pairs of neighbours is tried, and the one that leaves the rest matching best is it.
        List<int> Extras(double[] longer, double[] shorter)
        {
            int pairs = (longer.Length - shorter.Length) / 2;
            if (pairs == 1) return new List<int> { Extra(longer, shorter) };
            var best = new List<int>(); double least = double.MaxValue; var chosen = new List<int>();
            void Choose(int from)
            {
                if (chosen.Count == pairs)
                {
                    double sum = 0;
                    for (int k = 0, m = 0; k < longer.Length; k++) { if (chosen.Contains(k) || chosen.Contains(k - 1)) continue; sum += Math.Abs(longer[k] - shorter[m++]); }
                    if (sum < least) { least = sum; best = new List<int>(chosen); }
                    return;
                }
                for (int j = from; j + 1 < longer.Length; j++) { chosen.Add(j); Choose(j + 2); chosen.RemoveAt(chosen.Count - 1); }
            }
            Choose(0);
            return best;
        }
        // Where one such pair of several begins or ends: as At, but asking after that pair alone, by whether two
        // meeting points are still found where the pair is (out to half way to its nearest neighbour in the list).
        double AtPair(double[] list, int j, double with, double without)
        {
            double room = v1 - v0;
            if (j > 0) room = Math.Min(room, 0.5 * (list[j] - list[j - 1]));
            if (j + 2 < list.Length) room = Math.Min(room, 0.5 * (list[j + 2] - list[j + 1]));
            double lo = list[j] - room, hi = list[j + 1] + room;
            for (int k = 0; k < 80; k++)
            {
                double mid = 0.5 * (with + without);
                if (mid == with || mid == without) break;
                if (RootsAt(mid).Count(v => v >= lo && v <= hi) >= 2) with = mid; else without = mid;
            }
            return with;
        }
        // More places where the ones chosen are too far apart to tell what happens between two of them: where the
        // number of meeting points changes by more than the one pair a turn accounts for (two turns between two
        // places), and where a point that is in or near the stretch is somewhere else altogether at the next place.
        // That last is what two turns between two places look like when one pair has come and another gone, and
        // the count is what it was: the curve has doubled back on itself in an S, and the point seen after is on
        // another limb of it than the point seen before.
        {
            double tall = v1 - v0;
            bool Near(double v) => v > v0 - tall && v < v1 + tall;
            bool TooFar(double[] a, double[] b)
            {
                int apart = Math.Abs(a.Length - b.Length);
                if (apart != 0 && apart != 2) return true;
                var longer = a.Length >= b.Length ? a : b; var shorter = a.Length >= b.Length ? b : a;
                int skip = apart == 2 ? Extra(longer, shorter) : -2;
                for (int k = 0, m = 0; k < longer.Length; k++)
                {
                    if (k == skip || k == skip + 1) continue;
                    double x = longer[k], y = shorter[m++];
                    if (Math.Abs(x - y) > 0.5 * tall && (Near(x) || Near(y))) return true;
                }
                return false;
            }
            var places = new List<double> { steps[0] }; var seen = new List<double[]> { first };
            void Take(double ua, double[] ra, double ub, double[] rb, int depth)
            {
                if (depth < 16 && ub - ua > 1e-10 * (u1 - u0) && TooFar(ra, rb))
                {
                    double mid = 0.5 * (ua + ub);
                    var rm = RootsAt(mid);
                    Take(ua, ra, mid, rm, depth + 1); Take(mid, rm, ub, rb, depth + 1);
                    return;
                }
                places.Add(ub); seen.Add(rb);
            }
            var last = first;
            for (int i = 0; i + 1 < steps.Count; i++) { var next = RootsAt(steps[i + 1]); Take(steps[i], last, steps[i + 1], next, 0); last = next; }
            steps = places; rootsAtSteps = seen;
        }
        var before = first;
        for (int i = 0; i + 1 < steps.Count; i++)
        {
            var next = rootsAtSteps[i + 1];
            int more = next.Length - before.Length;
            if (more > 0 && more % 2 == 0)
            {
                // (In rising order, so that each pair goes in where it will stay.)
                var pairs = Extras(next, before);
                foreach (int j in pairs)
                {
                    double p = pairs.Count == 1 ? At(next.Length, steps[i + 1], steps[i]) : AtPair(next, j, steps[i + 1], steps[i]);
                    var lower = new Arc { Start = p, StartTurn = turns.Count }; var upper = new Arc { Start = p, StartTurn = turns.Count };
                    turns.Add(new Turn { U = p, Birth = true, Lower = lower, Upper = upper });
                    arcs.Add(lower); arcs.Add(upper);
                    current.Insert(j, lower); current.Insert(j + 1, upper);
                }
            }
            else if (more < 0 && more % 2 == 0)
            {
                var pairs = Extras(before, next);
                for (int n = pairs.Count - 1; n >= 0; n--)
                {
                    int j = pairs[n];
                    double q = pairs.Count == 1 ? At(before.Length, steps[i], steps[i + 1]) : AtPair(before, j, steps[i], steps[i + 1]);
                    current[j].End = q; current[j].EndTurn = turns.Count; current[j + 1].End = q; current[j + 1].EndTurn = turns.Count;
                    turns.Add(new Turn { U = q, Birth = false, Lower = current[j], Upper = current[j + 1] });
                    current.RemoveRange(j, 2);
                }
            }
            else if (more != 0) return null;
            for (int k = 0; k < current.Count; k++) current[k].Add(steps[i + 1], next[k]);
            before = next;
        }
        foreach (var arc in current) arc.End = u1;

        bool Within(double v) => v >= v0 && v <= v1;
        var found = new List<Curve3>();
        // Where a stretch is at u: the meeting point nearest to where its neighbours on record say.
        double OnArc(Arc arc, double u)
        {
            double guess = arc.Guess(u);
            var roots = RootsAt(u);
            if (roots.Length == 0) return guess;
            double best = roots[0];
            foreach (double r in roots) if (Math.Abs(r - guess) < Math.Abs(best - guess)) best = r;
            return best;
        }
        (double U, double V, Vec3d P) Placed(double u, double v) { lines.At(u, out var a, out _, out var across, out _); return (u, v, a + across * v); }
        List<double> JointsBy(Func<double, IEnumerable<double>> of, double from, double to)
        {
            var list = new List<double>();
            foreach (double knot in knots) if (knot > from && knot < to) list.AddRange(of(knot));
            list.Sort();
            return list;
        }

        // What each stretch still has to be followed over, once the turns have taken their share of it.
        foreach (var arc in arcs) { arc.From = arc.Start; arc.To = arc.End; }
        // The two points that run together at a turn, near it: where they are at u by the parameter's factor
        // (see the remarks). Null where the polynomial has no such place there.
        Func<double, double, (double U, double V, Vec3d P)>? Pair(Arc lower, Arc upper, double from, double to, bool turnsAtStart, bool turnsAtEnd)
        {
            double keep = 1e-8 * (to - from);
            // h = −g0/g2 at u, with m and the two ratios.
            bool About(double u, out double m, out double h, out double c3, out double c4)
            {
                m = h = c3 = c4 = 0;
                if (Poly(u) is not { } c) return false;
                var slope = new double[c.Length - 1];
                for (int k = 1; k < c.Length; k++) slope[k - 1] = k * c[k];
                var flat = Geo.RealRoots(slope);
                // m is the one level place between the two points. With three of them there (the polynomial has
                // a second dip between the two points) there is no such place, and the formula is not used.
                double below = lower.Guess(u), above = upper.Guess(u);
                int between = 0;
                foreach (double r in flat) if (r > below && r < above) { between++; m = r; }
                if (between == 0 && flat.Length == 1) m = flat[0];
                else if (between != 1) return false;
                // g about m: g0, and the halves, sixths and so on of its slopes there.
                double g0 = 0, g2 = 0, g3 = 0, g4 = 0;
                for (int k = c.Length - 1; k >= 0; k--) g0 = g0 * m + c[k];
                for (int k = 2; k < c.Length; k++) g2 += c[k] * (k * (k - 1) / 2) * Math.Pow(m, k - 2);
                for (int k = 3; k < c.Length; k++) g3 += c[k] * (k * (k - 1) * (k - 2) / 6) * Math.Pow(m, k - 3);
                if (c.Length > 4) g4 = c[4];
                if (c.Length > 5 || g2 == 0) return false;
                h = -g0 / g2; c3 = g3 / g2; c4 = g4 / g2;
                return true;
            }
            return (u, factor) =>
            {
                u = Math.Clamp(u, from, to);
                // Right at a turn h is nothing over nothing: taken a hair inside (it changes by nothing there).
                double asked = u;
                if (turnsAtStart && asked - from < keep) asked = from + keep;
                if (turnsAtEnd && to - asked < keep) asked = to - keep;
                // The formula about m holds while the two points are close together, next to what else the
                // polynomial does: while its last two parts change what is under the root by less than a quarter
                // each, as far out as either point can be. (Then that grows with e on both sides of m, and there
                // is one answer.) Further from the turn the two points are far apart, each is found to the last
                // digit as a root like any other, and that is what is done: it is the same curve by the same
                // parameter. It has to be, too: the polynomial may by then have a second dip between the two
                // (another pair of points on its way), and m would no longer be one place.
                if (About(asked, out double m, out double h, out double c3, out double c4) && h > 0 && About(u, out m, out _, out c3, out c4))
                {
                    double k = Math.Max(0, h) / ((turnsAtStart ? asked - from : 1) * (turnsAtEnd ? to - asked : 1));
                    double side = factor * Math.Sqrt(k), far = 1.5 * Math.Abs(side);
                    if (Math.Abs(c3) * far < 0.25 && Math.Abs(c4) * far * far < 0.25)
                    {
                        // e·√(1 + c3·e + c4·e²) = side, by Newton's method from e = side.
                        double e = side;
                        for (int it = 0; it < 40; it++)
                        {
                            double under = 1 + c3 * e + c4 * e * e, root = Math.Sqrt(under);
                            double step = (e * root - side) / (root + e * (c3 + 2 * c4 * e) / (2 * root));
                            e -= step;
                            if (Math.Abs(step) <= 1e-15 * (1 + Math.Abs(e))) break;
                        }
                        return Placed(u, m + e);
                    }
                }
                return Placed(u, OnArc(factor < 0 ? lower : upper, u));
            };
        }
        bool Shows(Arc arc, double from, double to) => arc.Any(from, to, Within);
        // (Two points that run together do so somewhere between where each was last seen.)
        bool Between(Arc lower, Arc upper, double u)
        {
            double a = lower.Guess(u), b = upper.Guess(u);
            for (int k = 0; k <= 8; k++) if (Within(a + (b - a) * k / 8)) return true;
            return false;
        }

        // Two points that turn into each other at both ends of one stretch: a closed ring.
        foreach (var birth in turns)
        {
            if (!birth.Birth || birth.Lower.EndTurn < 0 || birth.Lower.EndTurn != birth.Upper.EndTurn) continue;
            var death = turns[birth.Lower.EndTurn];
            if (!ReferenceEquals(death.Lower, birth.Lower) || !ReferenceEquals(death.Upper, birth.Upper)) continue;
            double p = birth.U, q = death.U;
            birth.Done = death.Done = true;
            birth.Lower.From = birth.Lower.To = birth.Upper.From = birth.Upper.To = q;
            if (!(q - p > 1e-9 * (u1 - u0))) return null;
            if (!Shows(birth.Lower, p, q) && !Shows(birth.Upper, p, q) && !Between(birth.Lower, birth.Upper, p) && !Between(birth.Lower, birth.Upper, q)) continue;
            if (Pair(birth.Lower, birth.Upper, p, q, true, true) is not { } pair) return null;
            double middle = 0.5 * (p + q), half = 0.5 * (q - p);
            var joints = JointsBy(knot => { double t = Math.Acos(Math.Clamp((knot - middle) / half, -1, 1)); return new[] { t, 2 * Math.PI - t }; }, p + 1e-8 * (q - p), q - 1e-8 * (q - p));
            if (!Fit(lines, t => pair(middle + half * Math.Cos(t), half * Math.Sin(t)), 0, 2 * Math.PI, true, joints, v0, v1, p, q, found)) return null;
        }
        // Every other turn: the stretch of u beside it, as far as half way to the next turn of either point.
        foreach (var turn in turns)
        {
            if (turn.Done) continue;
            double Reach(Arc arc) => turn.Birth ? (arc.EndTurn >= 0 ? 0.5 : 1) * (arc.End - arc.Start) : (arc.StartTurn >= 0 ? 0.5 : 1) * (arc.End - arc.Start);
            double reach = Math.Min(Reach(turn.Lower), Reach(turn.Upper));
            if (!(reach > 1e-9 * (u1 - u0))) return null;
            double from = turn.Birth ? turn.U : turn.U - reach, to = turn.Birth ? turn.U + reach : turn.U;
            foreach (var arc in new[] { turn.Lower, turn.Upper }) { if (turn.Birth) arc.From = to; else arc.To = from; }
            if (!Shows(turn.Lower, from, to) && !Shows(turn.Upper, from, to) && !Between(turn.Lower, turn.Upper, turn.U)) continue;
            if (Pair(turn.Lower, turn.Upper, from, to, turn.Birth, !turn.Birth) is not { } pair) return null;
            double width = Math.Sqrt(reach), at = turn.U; bool birth = turn.Birth;
            var joints = JointsBy(knot => { double t = Math.Sqrt(Math.Abs(knot - at)); return new[] { t, -t }; }, from + 1e-8 * reach, to - 1e-8 * reach);
            if (!Fit(lines, t => pair(birth ? at + t * t : at - t * t, t), -width, width, false, joints, v0, v1, from, to, found)) return null;
            // Where this piece ends inside the surface and a stretch goes on: a place to stop at.
            foreach (var (arc, t) in new[] { (turn.Lower, -width), (turn.Upper, width) })
            {
                double end = birth ? to : from;
                bool goesOn = birth ? arc.End - end > 1e-9 * (u1 - u0) : end - arc.Start > 1e-9 * (u1 - u0);
                var here = pair(end, t);
                if (goesOn && Within(here.V)) stops?.Add(here.P);
            }
        }
        // What is left of each stretch: followed by u.
        foreach (var arc in arcs)
        {
            if (!(arc.To - arc.From > 1e-9 * (u1 - u0)) || !Shows(arc, arc.From, arc.To)) continue;
            var own = arc;
            var joints = JointsBy(knot => new[] { knot }, arc.From, arc.To);
            if (!Fit(lines, u => Placed(u, OnArc(own, u)), arc.From, arc.To, false, joints, v0, v1, arc.From, arc.To, found)) return null;
        }
        return found;
    }

    /// <summary>One meeting point followed along u: where it was at the places looked at.</summary>
    private sealed class Arc
    {
        public double Start, End, From, To;
        public int StartTurn = -1, EndTurn = -1;
        private readonly List<(double U, double V)> _at = new();
        public void Add(double u, double v) => _at.Add((u, v));
        /// <summary>About where it is at u, from the two places on record either side.</summary>
        public double Guess(double u)
        {
            if (_at.Count == 0) return 0;
            if (u <= _at[0].U) return _at[0].V;
            if (u >= _at[^1].U) return _at[^1].V;
            int lo = 0, hi = _at.Count - 1;
            while (hi - lo > 1) { int mid = (lo + hi) / 2; if (_at[mid].U <= u) lo = mid; else hi = mid; }
            double part = (u - _at[lo].U) / (_at[hi].U - _at[lo].U);
            return _at[lo].V + (_at[hi].V - _at[lo].V) * part;
        }
        /// <summary>
        /// Whether it passes a test anywhere between two values of u, as far as the places on record say: at both
        /// ends (where it is taken from the nearest places on record, which may all lie to one side: a stretch
        /// next to a turn is often shorter than the places are apart), at the places between, and on the way from
        /// each of those to the next (it may pass through the whole strip between two places).
        /// </summary>
        public bool Any(double from, double to, Func<double, bool> test)
        {
            double last = Guess(from);
            if (test(last)) return true;
            bool Reaches(double v)
            {
                for (int k = 1; k <= 8; k++) if (test(last + (v - last) * k / 8)) return true;
                last = v;
                return false;
            }
            foreach (var (u, v) in _at)
            {
                if (u <= from) continue;
                if (u >= to) break;
                if (Reaches(v)) return true;
            }
            return Reaches(Guess(to));
        }
    }

    /// <summary>A place where two meeting points run together: born there as u grows, or gone.</summary>
    private sealed class Turn
    {
        public double U;
        public bool Birth, Done;
        public required Arc Lower, Upper;
    }

    /// <summary>
    /// Fits splines to the stretches of a cut that lie inside a face's own strip of v (and a little more): the curve
    /// in space, and its trace on the surface's map, which is kept for the cut to ask for (TraceOf).
    /// </summary>
    /// <param name="cut">The cut by its parameter: where on the map (u, v), and where in space.</param>
    /// <param name="ring">The cut comes round to where it started (a turn of the parameter from <paramref name="from"/> to <paramref name="to"/>).</param>
    /// <param name="joints">Parameters at which the cut is less smooth (the knots of the surface's curves).</param>
    /// <param name="uFrom">The stretch of u the cut lies in, from here to <paramref name="uTo"/> (for how long the surface's lines are there).</param>
    /// <returns>False when a stretch could not be followed closely enough.</returns>
    /// <summary>
    /// How closely these cuts are followed: two millionths of a micrometre. (Not the 2e-10 of a flat cut, whose
    /// points and rates come from one division. Here the rates are taken from the cut's own points seven at a
    /// time, and next to a turn the points themselves are good to a few parts in 1e10: asked for 2e-10, a third
    /// of the cuts through a thread's flanks never got there and were given the most pieces a spline is allowed,
    /// 3075 control points where 100 to 1100 do, and everything done with such a curve afterwards took three
    /// times as long.)
    /// </summary>
    private const double FitTo = 2e-9;
    private static bool Fit(Lines lines, Func<double, (double U, double V, Vec3d P)> cut, double from, double to, bool ring, List<double> joints, double v0, double v1, double uFrom, double uTo, List<Curve3> found)
    {
        bool Within(double v) => v >= v0 && v <= v1;
        (double U, double V) On(double t) { var (u, v, _) = cut(t); return (u, v); }
        Vec3d Point(double t) => cut(t).P;
        // The trace is followed in lengths, not in (u, v): u times how fast the surface's curves run, v times how
        // long its lines are. Followed to one closeness in both as they stand, the one that counts for little in
        // space (v, where a whole turn of an outline is one unit of u) would be asked for digits it has not got.
        double longest = 0, fastest = 0;
        for (int a = 0; a <= 8; a++)
        {
            lines.At(uFrom + (uTo - uFrom) * a / 8, out _, out var da, out var across, out _);
            longest = Math.Max(longest, across.Length); fastest = Math.Max(fastest, da.Length);
        }
        longest = Math.Max(longest, 1e-9); fastest = Math.Max(fastest, 1e-9);
        Vec3d Mapped(double t) { var (u, v, _) = cut(t); return new Vec3d(u * fastest, v * longest, 0); }
        // The stretches of it inside the face's own strip (and a little more), as for a flat cut. A ring is
        // started where it is outside, so that no stretch runs on over the place the parameter starts.
        double start = from;
        if (ring)
        {
            bool outside = false;
            for (int k = 0; k < 256 && !outside; k++) { start = from + (to - from) * k / 256; outside = !Within(On(start).V); }
            if (!outside) start = from;
        }
        (double U, double V) Round(double t) => On(ring && t > to ? t - (to - from) : t);
        const int Places = 384;
        var at = new double[Places + 1];
        for (int k = 0; k <= Places; k++) at[k] = Round(start + (to - from) * k / Places).V;
        double Edge(double inside, double outside)
        {
            for (int k = 0; k < 60; k++)
            {
                double mid = 0.5 * (inside + outside);
                if (Within(Round(mid).V)) inside = mid; else outside = mid;
            }
            return inside;
        }
        for (int k = 0; k <= Places; k++)
        {
            if (!Within(at[k])) continue;
            int end = k;
            while (end < Places && Within(at[end + 1])) end++;
            double step = (to - from) / Places;
            double ta = k == 0 ? start : Edge(start + step * k, start + step * (k - 1)), tb = end == Places ? start + (to - from) : Edge(start + step * end, start + step * (end + 1));
            k = end;
            if (!(tb - ta > 1e-7 * (to - from))) continue;
            // The smooth stretches of this run, and the rate of anything along it from seven of its own
            // points within one of them.
            List<double> cuts = new() { ta };
            foreach (double j in joints)
                foreach (double turned in ring ? new[] { j, j + (to - from) } : new[] { j })
                    if (turned > ta + 1e-9 * (tb - ta) && turned < tb - 1e-9 * (tb - ta)) cuts.Add(turned);
            cuts.Add(tb);
            cuts.Sort();
            // The rate at t, and how the rate changes there: those of the curve of the sixth degree
            // through seven of the curve's points round t, h apart and none outside t's own stretch. (The
            // last answer is kept: the two are asked for one after the other at the same t.)
            (Vec3d Rate, Vec3d Bend) Slopes(Func<double, Vec3d> f, double t)
            {
                int piece = 0;
                while (piece + 2 < cuts.Count && t > cuts[piece + 1]) piece++;
                double lo = cuts[piece], hi = cuts[piece + 1], h = (hi - lo) * 1e-3;
                double low = Math.Clamp(t - 3 * h, lo, hi - 6 * h);
                Span<double> x = stackalloc double[7];
                for (int a = 0; a < 7; a++) x[a] = low + a * h;
                Vec3d rate = Vec3d.Zero, bend = Vec3d.Zero;
                for (int a = 0; a < 7; a++)
                {
                    // Lagrange's polynomial for point a: its first and second slopes at t.
                    double one = 0, two = 0, below = 1;
                    for (int b = 0; b < 7; b++) if (b != a) below *= x[a] - x[b];
                    for (int b = 0; b < 7; b++)
                    {
                        if (b == a) continue;
                        double term = 1;
                        for (int c = 0; c < 7; c++) if (c != a && c != b) term *= t - x[c];
                        one += term;
                        for (int c = 0; c < 7; c++)
                        {
                            if (c == a || c == b) continue;
                            double part = 1;
                            for (int e = 0; e < 7; e++) if (e != a && e != b && e != c) part *= t - x[e];
                            two += part;
                        }
                    }
                    var value = f(x[a]);
                    rate += value * (one / below); bend += value * (two / below);
                }
                return (rate, bend);
            }
            Vec3d PointRound(double t) => Point(ring && t > to ? t - (to - from) : t);
            Vec3d MappedRound(double t) => Mapped(ring && t > to ? t - (to - from) : t);
            (double T, Vec3d Rate, Vec3d Bend) keptPoint = (double.NaN, default, default), keptMapped = (double.NaN, default, default);
            (Vec3d Rate, Vec3d Bend) OfPoint(double t) { if (keptPoint.T != t) { var (r, b2) = Slopes(PointRound, t); keptPoint = (t, r, b2); } return (keptPoint.Rate, keptPoint.Bend); }
            (Vec3d Rate, Vec3d Bend) OfMapped(double t) { if (keptMapped.T != t) { var (r, b2) = Slopes(MappedRound, t); keptMapped = (t, r, b2); } return (keptMapped.Rate, keptMapped.Bend); }
            KernelException Refusal() => new("The Tarazed kernel cannot follow closely enough the curve in which a round face cuts a surface of straight lines.");
            var inner = cuts.Skip(1).Take(cuts.Count - 2).ToList();
            BSpline3 curve, trace;
            try
            {
                curve = Followed.Spline(PointRound, t => OfPoint(t).Rate, t => OfPoint(t).Bend, ta, tb, inner, FitTo, Refusal);
                var lengths = Followed.Spline(MappedRound, t => OfMapped(t).Rate, t => OfMapped(t).Bend, ta, tb, inner, FitTo, Refusal);
                trace = new BSpline3(lengths.Degree, lengths.Knots, lengths.Poles.Select(x => new Vec3d(x.X / fastest, x.Y / longest, 0)).ToArray());
            }
            catch (KernelException) { return false; }
            Traces.Add(curve, new List<(Surface, Curve2)> { (lines.Surface, new BSpline2(trace)) });
            found.Add(curve);
        }
        return true;
    }
}
