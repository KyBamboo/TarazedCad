using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

/// <summary>A curve/curve intersection: parameters on both curves (0..1, <see cref="Curve2d.PointAt"/>) and the point.</summary>
public readonly record struct CurveHit(double TA, double TB, Vec2d Point);

/// <summary>
/// 2D curve queries used by the sketcher: closest points, intersections, parameter lookup, sub-curves and offsets.
/// Parameters are the normalised <see cref="Curve2d.PointAt"/> parameters in [0, 1].
/// </summary>
public static class CurveMath
{
    /// <summary>Eccentric-anomaly parameter (radians, [0, 2π)) of a point on (or near) an ellipse.</summary>
    public static double EllipseParamOf(EllipseSeg2d e, Vec2d p)
    {
        var d = (p - e.Center).Rotate(-e.Rotation);
        return MathX.WrapAngle(Math.Atan2(d.Y / Math.Max(e.MinorRadius, 1e-300), d.X / Math.Max(e.MajorRadius, 1e-300)));
    }

    /// <summary>Angle of <paramref name="a"/> relative to <paramref name="start"/> along a sweep (sign of sweep), in [0, 2π).</summary>
    private static double SweepParam(double start, double sweep, double a)
    {
        var d = MathX.WrapAngle(sweep >= 0 ? a - start : start - a);
        return d / Math.Max(Math.Abs(sweep), 1e-300);
    }

    // ------------------------------------------------------------------ closest point

    /// <summary>Closest point on a curve. Returns its parameter, the point and the distance.</summary>
    public static (double T, Vec2d Point, double Distance) Closest(Curve2d c, Vec2d p)
    {
        switch (c)
        {
            case LineSeg2d l:
                {
                    var d = l.B - l.A; var len2 = d.LengthSquared;
                    var t = len2 > 0 ? MathX.Clamp(Vec2d.Dot(p - l.A, d) / len2, 0, 1) : 0;
                    var q = l.A + d * t;
                    return (t, q, Vec2d.Distance(p, q));
                }
            case CircleSeg2d ci:
                {
                    var dir = p - ci.Center;
                    var a = dir.LengthSquared > 0 ? dir.Angle : ci.StartAngle;
                    var t = SweepParam(ci.StartAngle, ci.Clockwise ? -1 : 1, a) / MathX.TwoPi;
                    var q = ci.PointAt(t);
                    return (t, q, Vec2d.Distance(p, q));
                }
            case ArcSeg2d ar:
                {
                    var dir = p - ar.Center;
                    var a = dir.LengthSquared > 0 ? dir.Angle : ar.StartAngle;
                    var t = SweepParam(ar.StartAngle, ar.Sweep, a);
                    if (t > 1)
                    {
                        // Outside the sweep: nearest end point.
                        var d0 = Vec2d.Distance(p, ar.Start); var d1 = Vec2d.Distance(p, ar.End);
                        return d0 <= d1 ? (0, ar.Start, d0) : (1, ar.End, d1);
                    }
                    var q = ar.PointAt(t);
                    return (t, q, Vec2d.Distance(p, q));
                }
            default:
                return ClosestNumeric(c, p);
        }
    }

    private static (double T, Vec2d Point, double Distance) ClosestNumeric(Curve2d c, Vec2d p)
    {
        const int n = 96;
        double bestT = 0, bestD = double.MaxValue;
        for (int i = 0; i <= n; i++)
        {
            var t = (double)i / n;
            var d = (c.PointAt(t) - p).LengthSquared;
            if (d < bestD) { bestD = d; bestT = t; }
        }
        // Refine with golden-section search on the bracketing interval (the two sample steps around the best sample);
        // squared distance is unimodal there for all but very tightly curved pieces.
        double lo = Math.Max(0, bestT - 1.0 / n), hi = Math.Min(1, bestT + 1.0 / n);
        const double g = 0.6180339887498949;
        double x1 = hi - g * (hi - lo), x2 = lo + g * (hi - lo);
        double f1 = (c.PointAt(x1) - p).LengthSquared, f2 = (c.PointAt(x2) - p).LengthSquared;
        for (int it = 0; it < 60 && hi - lo > 1e-13; it++)
        {
            if (f1 < f2) { hi = x2; x2 = x1; f2 = f1; x1 = hi - g * (hi - lo); f1 = (c.PointAt(x1) - p).LengthSquared; }
            else { lo = x1; x1 = x2; f1 = f2; x2 = lo + g * (hi - lo); f2 = (c.PointAt(x2) - p).LengthSquared; }
        }
        var tt = 0.5 * (lo + hi);
        var ft = (c.PointAt(tt) - p).LengthSquared;
        if (ft > bestD) { tt = bestT; }
        var q = c.PointAt(tt);
        return (tt, q, Vec2d.Distance(p, q));
    }

    public static double Distance(Curve2d c, Vec2d p) => Closest(c, p).Distance;

    /// <summary>Parameter of a point known to lie on the curve (closest-point parameter).</summary>
    public static double ParamOf(Curve2d c, Vec2d p) => Closest(c, p).T;

    // ------------------------------------------------------------------ intersections

    /// <summary>
    /// All intersections of two curves (within their parameter ranges, end points included). Tangential touches
    /// are reported once. <paramref name="tol"/> is a model-space distance tolerance.
    /// </summary>
    public static List<CurveHit> Intersect(Curve2d a, Curve2d b, double tol = 1e-9)
    {
        var res = new List<CurveHit>();
        switch (a, b)
        {
            case (LineSeg2d la, LineSeg2d lb): LineLine(la, lb, tol, res); break;
            case (LineSeg2d la, _) when IsCircular(b): LineCircle(la, b, tol, res, false); break;
            case (_, LineSeg2d lb) when IsCircular(a): LineCircle(lb, a, tol, res, true); break;
            case (_, _) when IsCircular(a) && IsCircular(b): CircleCircle(a, b, tol, res); break;
            default: Generic(a, b, tol, res); break;
        }
        return Dedup(res, tol);
    }

    private static bool IsCircular(Curve2d c) => c is CircleSeg2d or ArcSeg2d;

    private static (Vec2d C, double R) CircleOf(Curve2d c) => c switch
    {
        CircleSeg2d ci => (ci.Center, ci.Radius),
        ArcSeg2d a => (a.Center, a.Radius),
        _ => throw new ArgumentException("Not a circular curve."),
    };

    /// <summary>Parameter of an angle on a circle/arc, or NaN when outside the arc (with an angular tolerance).</summary>
    private static double CircularParam(Curve2d c, double angle, double angTol)
    {
        switch (c)
        {
            case CircleSeg2d ci: return SweepParam(ci.StartAngle, ci.Clockwise ? -1 : 1, angle) / MathX.TwoPi;
            case ArcSeg2d a:
                {
                    var t = SweepParam(a.StartAngle, a.Sweep, angle);
                    var tolT = angTol / Math.Max(Math.Abs(a.Sweep), 1e-300);
                    if (t <= 1 + tolT) return Math.Min(t, 1);
                    if (t >= MathX.TwoPi / Math.Abs(a.Sweep) - tolT) return 0; // just before the start
                    return double.NaN;
                }
        }
        return double.NaN;
    }

    /// <summary>
    /// Segments A + t r and B + u s meet where t = (q × s) / (r × s) and u = (q × r) / (r × s), q = B − A. The distance
    /// tolerance becomes a parameter tolerance by dividing by each segment's length.
    /// </summary>
    private static void LineLine(LineSeg2d a, LineSeg2d b, double tol, List<CurveHit> res)
    {
        var r = a.B - a.A; var s = b.B - b.A;
        var den = Vec2d.Cross(r, s);
        var la = r.Length; var lb = s.Length;
        if (la < tol || lb < tol) return;
        if (Math.Abs(den) <= 1e-14 * la * lb)
        {
            // Parallel: report overlapping end points (collinear overlap).
            if (Math.Abs(Vec2d.Cross(r, b.A - a.A)) / la > tol) return;
            void Try(Vec2d p)
            {
                var ta = Vec2d.Dot(p - a.A, r) / (la * la); var tb = Vec2d.Dot(p - b.A, s) / (lb * lb);
                if (ta >= -tol / la && ta <= 1 + tol / la && tb >= -tol / lb && tb <= 1 + tol / lb)
                    res.Add(new CurveHit(MathX.Clamp(ta, 0, 1), MathX.Clamp(tb, 0, 1), p));
            }
            Try(a.A); Try(a.B); Try(b.A); Try(b.B);
            return;
        }
        var q = b.A - a.A;
        var t = Vec2d.Cross(q, s) / den; var u = Vec2d.Cross(q, r) / den;
        var et = tol / la; var eu = tol / lb;
        if (t < -et || t > 1 + et || u < -eu || u > 1 + eu) return;
        t = MathX.Clamp(t, 0, 1); u = MathX.Clamp(u, 0, 1);
        res.Add(new CurveHit(t, u, a.A + r * t));
    }

    /// <summary>
    /// Line against circle: drop the perpendicular from the centre to the line (foot at distance h); hits are at
    /// ± √(r² − h²) from the foot along the line, or one tangent hit at the foot when |h − r| ≤ tol.
    /// </summary>
    private static void LineCircle(LineSeg2d l, Curve2d circ, double tol, List<CurveHit> res, bool swapped)
    {
        var (c, rad) = CircleOf(circ);
        var d = l.B - l.A; var len = d.Length;
        if (len < tol) return;
        var u = d / len;
        var f = l.A - c;
        var proj = -Vec2d.Dot(f, u);
        var foot = l.A + u * proj;
        var h = Vec2d.Distance(foot, c);
        var ts = new List<double>();
        if (h > rad + tol) return;
        if (h >= rad - tol && Math.Abs(h - rad) <= tol) ts.Add(proj);
        else { var k = Math.Sqrt(Math.Max(0, rad * rad - h * h)); ts.Add(proj - k); ts.Add(proj + k); }
        foreach (var s in ts)
        {
            var tl = s / len;
            if (tl < -tol / len || tl > 1 + tol / len) continue;
            var p = l.A + u * s;
            var tc = CircularParam(circ, (p - c).Angle, tol / Math.Max(rad, 1e-300));
            if (double.IsNaN(tc)) continue;
            tl = MathX.Clamp(tl, 0, 1);
            res.Add(swapped ? new CurveHit(tc, tl, p) : new CurveHit(tl, tc, p));
        }
    }

    private static void CircleCircle(Curve2d a, Curve2d b, double tol, List<CurveHit> res)
    {
        var (c0, r0) = CircleOf(a); var (c1, r1) = CircleOf(b);
        var d = Vec2d.Distance(c0, c1);
        if (d < tol)
        {
            // Concentric: overlapping arcs of the same circle meet at end points.
            if (Math.Abs(r0 - r1) > tol) return;
            foreach (var p in EndPoints(a).Concat(EndPoints(b)))
            {
                var ta = CircularParam(a, (p - c0).Angle, tol / r0); var tb = CircularParam(b, (p - c1).Angle, tol / r1);
                if (!double.IsNaN(ta) && !double.IsNaN(tb)) res.Add(new CurveHit(ta, tb, p));
            }
            return;
        }
        if (d > r0 + r1 + tol || d < Math.Abs(r0 - r1) - tol) return;
        // In a frame with x along the centre line: the common chord is at x = (d² + r0² − r1²) / 2d from c0 and the
        // hits are at ± √(r0² − x²) across it (one tangent hit when that is within tol).
        var ex = (c1 - c0) / d;
        var x = (d * d + r0 * r0 - r1 * r1) / (2 * d);
        var y2 = r0 * r0 - x * x;
        var pts = new List<Vec2d>();
        if (y2 <= tol * Math.Max(r0, 1e-300)) pts.Add(c0 + ex * x);
        else { var y = Math.Sqrt(y2); pts.Add(c0 + ex * x + ex.Perp() * y); pts.Add(c0 + ex * x - ex.Perp() * y); }
        foreach (var p in pts)
        {
            var ta = CircularParam(a, (p - c0).Angle, tol / r0); var tb = CircularParam(b, (p - c1).Angle, tol / r1);
            if (!double.IsNaN(ta) && !double.IsNaN(tb)) res.Add(new CurveHit(ta, tb, p));
        }
    }

    private static IEnumerable<Vec2d> EndPoints(Curve2d c)
    {
        if (c.IsClosed) yield break;
        yield return c.Start; yield return c.End;
    }

    /// <summary>Polyline intersection + Newton refinement for ellipses and splines (and mixed pairs).</summary>
    private static void Generic(Curve2d a, Curve2d b, double tol, List<CurveHit> res)
    {
        if (!a.Bounds().Overlaps(b.Bounds(), tol * 10)) return;
        // Both curves are sampled into polylines; every pair of chords whose boxes overlap and that (nearly, 5 % slack)
        // cross gives a starting guess, which Newton then pulls onto the true curves.
        var (pa, ta) = Sample(a); var (pb, tb) = Sample(b);
        for (int i = 0; i + 1 < pa.Count; i++)
        {
            var sa = new Box2d(pa[i], pa[i]); sa.Add(pa[i + 1]);
            for (int j = 0; j + 1 < pb.Count; j++)
            {
                var sb = new Box2d(pb[j], pb[j]); sb.Add(pb[j + 1]);
                if (!sa.Overlaps(sb, tol + 1e-9)) continue;
                var r = pa[i + 1] - pa[i]; var s = pb[j + 1] - pb[j];
                var den = Vec2d.Cross(r, s);
                double u, v;
                if (Math.Abs(den) < 1e-300) { u = 0.5; v = 0.5; }
                else
                {
                    var q = pb[j] - pa[i];
                    u = Vec2d.Cross(q, s) / den; v = Vec2d.Cross(q, r) / den;
                    if (u < -0.05 || u > 1.05 || v < -0.05 || v > 1.05) continue;
                }
                double t0 = ta[i] + (ta[i + 1] - ta[i]) * MathX.Clamp(u, 0, 1);
                double t1 = tb[j] + (tb[j + 1] - tb[j]) * MathX.Clamp(v, 0, 1);
                if (Refine(a, b, ref t0, ref t1, tol)) res.Add(new CurveHit(t0, t1, a.PointAt(t0)));
            }
        }
        // End points touching the other curve (T junctions the polyline test may miss).
        foreach (var (p, t, onA) in EndPointsWithParam(a, true).Concat(EndPointsWithParam(b, false)))
        {
            var other = onA ? b : a;
            var (tc, q, d) = Closest(other, p);
            if (d <= tol) res.Add(onA ? new CurveHit(t, tc, p) : new CurveHit(tc, t, p));
        }
    }

    private static IEnumerable<(Vec2d P, double T, bool OnA)> EndPointsWithParam(Curve2d c, bool onA)
    {
        if (c.IsClosed) yield break;
        yield return (c.Start, 0, onA); yield return (c.End, 1, onA);
    }

    private static (List<Vec2d> P, List<double> T) Sample(Curve2d c)
    {
        int n = c switch { LineSeg2d => 1, ArcSeg2d a => Math.Max(4, (int)(Math.Abs(a.Sweep) / 0.1)), CircleSeg2d => 64, EllipseSeg2d => 96, SplineSeg2d s => Math.Clamp(24 * (s.ControlPoints.Count - 1), 24, 400), _ => 64 };
        var p = new List<Vec2d>(n + 1); var t = new List<double>(n + 1);
        for (int i = 0; i <= n; i++) { var ti = (double)i / n; t.Add(ti); p.Add(c.PointAt(ti)); }
        return (p, t);
    }

    /// <summary>Newton iteration on A(t0) = B(t1).</summary>
    /// <remarks>
    /// Two unknowns, two equations (x and y of A(t0) − B(t1) = 0); the 2 × 2 Jacobian is [A′(t0), −B′(t1)] and the
    /// step is solved by Cramer's rule. Parameters are clamped to [0, 1]. Success when the points end within tol.
    /// </remarks>
    private static bool Refine(Curve2d a, Curve2d b, ref double t0, ref double t1, double tol)
    {
        for (int it = 0; it < 40; it++)
        {
            var f = a.PointAt(t0) - b.PointAt(t1);
            if (f.Length <= tol * 1e-3) break;
            var da = Deriv(a, t0); var db = Deriv(b, t1);
            var det = Vec2d.Cross(da, -db);
            if (Math.Abs(det) < 1e-300) break;
            // [da, -db] [dt0, dt1]ᵀ = -f
            var d0 = Vec2d.Cross(-f, -db) / det;
            var d1 = Vec2d.Cross(da, -f) / det;
            t0 = MathX.Clamp(t0 + d0, 0, 1); t1 = MathX.Clamp(t1 + d1, 0, 1);
        }
        return Vec2d.Distance(a.PointAt(t0), b.PointAt(t1)) <= Math.Max(tol, 1e-9);
    }

    /// <summary>Derivative with respect to the normalised parameter (analytic for splines).</summary>
    public static Vec2d Deriv(Curve2d c, double t)
    {
        if (c is SplineSeg2d s)
        {
            var u = SplineMath.ToKnot(s, MathX.Clamp(t, 0, 1));
            var (_, d1, _) = SplineMath.Derivs(s, u);
            return d1 * (SplineMath.Domain1(s) - SplineMath.Domain0(s));
        }
        return c.DerivativeAt(t);
    }

    /// <summary>Keeps the first of any hits closer than 10 × tol
    /// (e.g. one crossing found from two adjacent chords).</summary>
    private static List<CurveHit> Dedup(List<CurveHit> hits, double tol)
    {
        var res = new List<CurveHit>();
        foreach (var h in hits)
            if (!res.Any(r => Vec2d.Distance(r.Point, h.Point) <= Math.Max(tol * 10, 1e-9))) res.Add(h);
        return res;
    }

    // ------------------------------------------------------------------ sub-curves

    /// <summary>Piece of a curve between normalised parameters t0 &lt; t1. Closed curves wrap when t1 &gt; 1.</summary>
    public static Curve2d Sub(Curve2d c, double t0, double t1)
    {
        switch (c)
        {
            case LineSeg2d l: return new LineSeg2d(l.PointAt(t0), l.PointAt(t1));
            case ArcSeg2d a: return new ArcSeg2d(a.Center, a.Radius, a.StartAngle + a.Sweep * t0, a.Sweep * (t1 - t0));
            case CircleSeg2d ci:
                {
                    var sweep = ci.Clockwise ? -MathX.TwoPi : MathX.TwoPi;
                    return new ArcSeg2d(ci.Center, ci.Radius, ci.StartAngle + sweep * t0, sweep * (t1 - t0));
                }
            case EllipseSeg2d e: return new EllipseSeg2d(e.Center, e.MajorRadius, e.MinorRadius, e.Rotation, e.StartParam + e.Sweep * t0, e.Sweep * (t1 - t0));
            case SplineSeg2d s:
                {
                    if (t1 <= 1 + 1e-12) return SplineMath.Sub(s, Math.Max(0, t0), Math.Min(1, t1));
                    // Wrapping piece of a closed spline: approximate by interpolation through samples.
                    var pts = new List<Vec2d>();
                    const int n = 24;
                    for (int i = 0; i <= n; i++) { var t = t0 + (t1 - t0) * i / n; pts.Add(s.PointAt(t > 1 ? t - 1 : t)); }
                    return SplineSeg2d.Interpolate(pts);
                }
        }
        throw new ArgumentException($"Unsupported curve {c.GetType().Name}.");
    }

    /// <summary>Offset of a single curve by <paramref name="d"/> to its left (for CCW circles/arcs: inward when d &gt; 0).</summary>
    public static Curve2d? OffsetLeft(Curve2d c, double d)
    {
        switch (c)
        {
            case LineSeg2d l:
                {
                    var n = (l.B - l.A).Normalized().Perp();
                    return new LineSeg2d(l.A + n * d, l.B + n * d);
                }
            case ArcSeg2d a:
                {
                    var r = a.Radius + (a.Sweep > 0 ? -d : d);
                    return r > 1e-12 ? new ArcSeg2d(a.Center, r, a.StartAngle, a.Sweep) : null;
                }
            case CircleSeg2d ci:
                {
                    var r = ci.Radius + (ci.Clockwise ? d : -d);
                    return r > 1e-12 ? new CircleSeg2d(ci.Center, r, ci.StartAngle, ci.Clockwise) : null;
                }
        }
        return null;
    }
}
