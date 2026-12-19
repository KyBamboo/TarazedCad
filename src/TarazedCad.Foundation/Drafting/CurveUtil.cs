using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Drafting;

/// <summary>Open or closed 2D polyline (curves without an exact form in the view: splines, cones, projected loops).</summary>
public sealed class PolylineSeg2d : Curve2d
{
    public PolylineSeg2d(List<Vec2d> points, bool closed = false)
    {
        if (points.Count < 2) throw new ArgumentException("A polyline needs at least two points.");
        Points = points; Closed = closed;
        // _cum[i] = length from the start to point i; a closed polyline gets one more entry for the closing segment.
        _cum = new double[points.Count + (closed ? 1 : 0)];
        for (int i = 1; i < _cum.Length; i++) _cum[i] = _cum[i - 1] + Vec2d.Distance(points[(i - 1) % points.Count], points[i % points.Count]);
    }

    public List<Vec2d> Points { get; }
    public bool Closed { get; }
    private readonly double[] _cum;
    private double Total => _cum[^1];
    private int SegCount => _cum.Length - 1;

    public override Vec2d Start => Points[0];
    public override Vec2d End => Closed ? Points[0] : Points[^1];
    public override bool IsClosed => Closed;
    public override double Length => Total;

    /// <summary>Arc-length parameter in [0, 1].</summary>
    public override Vec2d PointAt(double t)
    {
        var (i, s) = Locate(t);
        return Vec2d.Lerp(P(i), P(i + 1), s);
    }

    public override Vec2d DerivativeAt(double t)
    {
        var (i, _) = Locate(t);
        var d = P(i + 1) - P(i);
        var len = d.Length;
        // Unit segment direction × total length = d(point)/dt for the arc-length parameter t.
        return len > 0 ? d * (Total / len) : d;
    }

    private Vec2d P(int i) => Points[i % Points.Count];

    // Segment index containing arc-length parameter t (binary search for the last _cum[i] ≤ t·Total) and the
    // fraction along that segment.
    private (int Index, double S) Locate(double t)
    {
        if (Total <= 0) return (0, 0);
        double target = MathX.Clamp(t, 0, 1) * Total;
        int lo = 0, hi = SegCount - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_cum[mid] <= target) lo = mid; else hi = mid - 1;
        }
        double seg = _cum[lo + 1] - _cum[lo];
        return (lo, seg > 0 ? (target - _cum[lo]) / seg : 0);
    }

    public override Curve2d Reversed()
    {
        var p = new List<Vec2d>(Points);
        p.Reverse();
        return new PolylineSeg2d(p, Closed);
    }

    public override Curve2d Transformed(Func<Vec2d, Vec2d> map) => new PolylineSeg2d(Points.Select(map).ToList(), Closed);

    public override Box2d Bounds() { var b = Box2d.Empty; foreach (var p in Points) b.Add(p); return b; }

    public override List<Vec2d> Polyline(double chordTol)
    {
        var r = new List<Vec2d>(Points);
        if (Closed) r.Add(Points[0]);
        return r;
    }

    /// <summary>The part between arc-length parameters <paramref name="t0"/> &lt; <paramref name="t1"/>.</summary>
    public PolylineSeg2d Sub(double t0, double t1)
    {
        var (i0, s0) = Locate(t0); var (i1, s1) = Locate(t1);
        var pts = new List<Vec2d> { Vec2d.Lerp(P(i0), P(i0 + 1), s0) };
        for (int i = i0 + 1; i <= i1; i++) pts.Add(P(i));
        pts.Add(Vec2d.Lerp(P(i1), P(i1 + 1), s1));
        // Drop zero-length steps.
        var clean = new List<Vec2d> { pts[0] };
        foreach (var p in pts.Skip(1)) if (!p.ApproxEquals(clean[^1], 1e-12)) clean.Add(p);
        if (clean.Count < 2) clean.Add(pts[^1]);
        return new PolylineSeg2d(clean);
    }
}

/// <summary>Shared 2D curve helpers for drawings: sub-curves by parameter, flattening, clipping to circles, simplification.</summary>
public static class CurveUtil
{
    /// <summary>Part of a curve between normalised parameters <paramref name="t0"/> &lt; <paramref name="t1"/> (same parametrisation as PointAt).</summary>
    public static Curve2d Sub(Curve2d c, double t0, double t1)
    {
        t0 = MathX.Clamp(t0, 0, 1); t1 = MathX.Clamp(t1, 0, 1);
        switch (c)
        {
            case LineSeg2d l: return new LineSeg2d(l.PointAt(t0), l.PointAt(t1));
            case ArcSeg2d a: return new ArcSeg2d(a.Center, a.Radius, a.StartAngle + a.Sweep * t0, a.Sweep * (t1 - t0));
            case CircleSeg2d ci:
                {
                    double sweep = ci.Clockwise ? -MathX.TwoPi : MathX.TwoPi;
                    if (t0 <= 0 && t1 >= 1) return ci;
                    return new ArcSeg2d(ci.Center, ci.Radius, ci.StartAngle + sweep * t0, sweep * (t1 - t0));
                }
            case EllipseSeg2d e: return new EllipseSeg2d(e.Center, e.MajorRadius, e.MinorRadius, e.Rotation, e.StartParam + e.Sweep * t0, e.Sweep * (t1 - t0));
            case PolylineSeg2d p: return p.Sub(t0, t1);
            default:
                {
                    int n = 64;
                    var pts = Enumerable.Range(0, n + 1).Select(i => c.PointAt(t0 + (t1 - t0) * i / n)).ToList();
                    return new PolylineSeg2d(pts);
                }
        }
    }

    /// <summary>Points along the curve with their normalised parameters (exact curves sampled within <paramref name="chordTol"/>).</summary>
    public static List<(double T, Vec2d P)> Sample(Curve2d c, double chordTol)
    {
        var r = new List<(double, Vec2d)>();
        switch (c)
        {
            case LineSeg2d l: r.Add((0, l.A)); r.Add((1, l.B)); break;
            case PolylineSeg2d p:
                {
                    double total = p.Length, acc = 0;
                    var pts = p.Polyline(0);
                    r.Add((0, pts[0]));
                    for (int i = 1; i < pts.Count; i++) { acc += Vec2d.Distance(pts[i - 1], pts[i]); r.Add((total > 0 ? acc / total : 1, pts[i])); }
                    break;
                }
            default:
                {
                    double rad = c switch { ArcSeg2d a => a.Radius, CircleSeg2d ci => ci.Radius, EllipseSeg2d e => e.MajorRadius, _ => c.Bounds().Size.Length };
                    double sweep = c switch { ArcSeg2d a => Math.Abs(a.Sweep), EllipseSeg2d e => Math.Abs(e.Sweep), _ => MathX.TwoPi };
                    int n = Curve2d.ArcSegments(Math.Max(rad, 1e-9), sweep, Math.Max(chordTol, 1e-9), 4, 2048);
                    for (int i = 0; i <= n; i++) { double t = i / (double)n; r.Add((t, c.PointAt(t))); }
                    break;
                }
        }
        return r;
    }

    public static double Length(Curve2d c) => c switch
    {
        LineSeg2d l => l.Length,
        ArcSeg2d a => a.Length,
        CircleSeg2d ci => ci.Length,
        PolylineSeg2d p => p.Length,
        _ => SampledLength(c),
    };

    private static double SampledLength(Curve2d c)
    {
        var s = Sample(c, Math.Max(1e-6, c.Bounds().Size.Length * 1e-4));
        double l = 0;
        for (int i = 1; i < s.Count; i++) l += Vec2d.Distance(s[i - 1].P, s[i].P);
        return l;
    }

    /// <summary>Parts of <paramref name="c"/> inside the circle (centre, radius).</summary>
    public static List<Curve2d> ClipToCircle(Curve2d c, Vec2d center, double radius)
    {
        var result = new List<Curve2d>();
        var b = c.Bounds();
        // Entirely inside: all bounding corners within the circle.
        // (Sufficient because a disc is convex: if the box's corners are inside, the whole box and curve are.)
        bool AllIn() => new[] { b.Min, b.Max, new Vec2d(b.Min.X, b.Max.Y), new Vec2d(b.Max.X, b.Min.Y) }.All(p => Vec2d.Distance(p, center) <= radius);
        if (b.IsEmpty) return result;
        if (b.Min.X > center.X + radius || b.Max.X < center.X - radius || b.Min.Y > center.Y + radius || b.Max.Y < center.Y - radius) return result;
        if (AllIn()) { result.Add(c); return result; }
        var ts = new List<double> { 0, 1 };
        // Collect the parameters where the curve crosses the circle, then keep the pieces whose midpoint is inside.
        if (c is LineSeg2d l)
        {
            // Line: solve |A + t·d − centre|² = r² directly.
            var d = l.B - l.A; var f = l.A - center;
            double A = Vec2d.Dot(d, d), B = 2 * Vec2d.Dot(f, d), C = Vec2d.Dot(f, f) - radius * radius;
            double disc = B * B - 4 * A * C;
            if (A > 0 && disc > 0)
            {
                var sq = Math.Sqrt(disc);
                foreach (var t in new[] { (-B - sq) / (2 * A), (-B + sq) / (2 * A) }) if (t > 0 && t < 1) ts.Add(t);
            }
        }
        else
        {
            // Sign changes of (distance − radius) along samples, refined by bisection.
            var s = Sample(c, Math.Max(radius * 1e-4, 1e-9));
            double F(double t) => Vec2d.Distance(c.PointAt(t), center) - radius;
            for (int i = 1; i < s.Count; i++)
            {
                double fa = Vec2d.Distance(s[i - 1].P, center) - radius, fb = Vec2d.Distance(s[i].P, center) - radius;
                if ((fa > 0) == (fb > 0)) continue;
                double lo = s[i - 1].T, hi = s[i].T;
                for (int k = 0; k < 48; k++) { double mid = 0.5 * (lo + hi); if ((F(mid) > 0) == (fa > 0)) lo = mid; else hi = mid; }
                ts.Add(0.5 * (lo + hi));
            }
        }
        ts.Sort();
        for (int i = 0; i + 1 < ts.Count; i++)
        {
            double t0 = ts[i], t1 = ts[i + 1];
            if (t1 - t0 < 1e-12) continue;
            if (Vec2d.Distance(c.PointAt(0.5 * (t0 + t1)), center) <= radius) result.Add(Sub(c, t0, t1));
        }
        return result;
    }

    /// <summary>Clips a polygon (any orientation, possibly non-convex) to a circle approximated by a 256-gon (Sutherland–Hodgman).</summary>
    public static List<Vec2d> ClipPolygonToCircle(IReadOnlyList<Vec2d> poly, Vec2d center, double radius, int sides = 256)
    {
        // The 256-gon's edges sag at most r·(1 − cos(π/256)) ≈ 7.5e-5·r inside the true circle. Sutherland-Hodgman
        // clips the subject against one edge's half-plane at a time (here: left of each CCW edge); it needs a convex
        // clip shape, which the polygonised circle is, but accepts any subject polygon.
        var clip = Enumerable.Range(0, sides).Select(i => center + Vec2d.FromAngle(MathX.TwoPi * i / sides, radius)).ToList();
        var output = new List<Vec2d>(poly);
        for (int e = 0; e < clip.Count && output.Count > 0; e++)
        {
            var a = clip[e]; var b = clip[(e + 1) % clip.Count];
            var input = output; output = new List<Vec2d>(input.Count + 4);
            bool Inside(Vec2d p) => Vec2d.Cross(b - a, p - a) >= 0;
            Vec2d Cut(Vec2d p, Vec2d q)
            {
                double dp = Vec2d.Cross(b - a, p - a), dq = Vec2d.Cross(b - a, q - a);
                return Vec2d.Lerp(p, q, dp / (dp - dq));
            }
            for (int i = 0; i < input.Count; i++)
            {
                var cur = input[i]; var prev = input[(i + input.Count - 1) % input.Count];
                bool ci = Inside(cur), pi = Inside(prev);
                if (ci) { if (!pi) output.Add(Cut(prev, cur)); output.Add(cur); }
                else if (pi) output.Add(Cut(prev, cur));
            }
        }
        return output;
    }

    /// <summary>Replaces a polyline whose points all lie within <paramref name="tol"/> of its chord by a line.</summary>
    public static Curve2d SimplifyLine(PolylineSeg2d p, double tol)
    {
        if (p.Closed) return p;
        var a = p.Points[0]; var b = p.Points[^1];
        var d = b - a; var len = d.Length;
        if (len <= tol) return p;
        var n = d / len;
        foreach (var q in p.Points)
        {
            var w = q - a;
            if (Math.Abs(Vec2d.Cross(n, w)) > tol) return p;
            var s = Vec2d.Dot(n, w);
            if (s < -tol || s > len + tol) return p;
        }
        return new LineSeg2d(a, b);
    }

    /// <summary>
    /// Applies a uniform scale about <paramref name="origin"/> followed by a move to <paramref name="offset"/>
    /// (no rotation), keeping exact types. Angles are kept as they are, so <paramref name="scale"/> must be positive.
    /// </summary>
    public static Curve2d Map(Curve2d c, Vec2d origin, double scale, Vec2d offset)
    {
        Vec2d M(Vec2d p) => offset + (p - origin) * scale;
        return c switch
        {
            LineSeg2d l => new LineSeg2d(M(l.A), M(l.B)),
            ArcSeg2d a => new ArcSeg2d(M(a.Center), a.Radius * scale, a.StartAngle, a.Sweep),
            CircleSeg2d ci => new CircleSeg2d(M(ci.Center), ci.Radius * scale, ci.StartAngle, ci.Clockwise),
            EllipseSeg2d e => new EllipseSeg2d(M(e.Center), e.MajorRadius * scale, e.MinorRadius * scale, e.Rotation, e.StartParam, e.Sweep),
            PolylineSeg2d p => new PolylineSeg2d(p.Points.Select(M).ToList(), p.Closed),
            _ => c.Transformed(M),
        };
    }
}
