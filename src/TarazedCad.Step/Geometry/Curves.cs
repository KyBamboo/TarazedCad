using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Step.Geometry;

/// <summary>Right-handed orthonormal placement (AXIS2_PLACEMENT_3D).</summary>
internal readonly struct Frame
{
    public readonly Vec3d O, X, Y, Z;
    public Frame(Vec3d o, Vec3d x, Vec3d y, Vec3d z) { O = o; X = x; Y = y; Z = z; }

    /// <summary>
    /// Frame from an origin, a Z direction and an optional X hint (made perpendicular to Z). Without a hint, X is built
    /// from the two largest components of Z, the same rule as OpenCascade's gp_Ax2. ISO 10303-42 (first_proj_axis)
    /// instead projects (1, 0, 0), or (0, 1, 0) when Z is along X; the two agree for Z = +Z but not in general.
    /// </summary>
    public static Frame FromZX(Vec3d o, Vec3d z, Vec3d? xHint)
    {
        z = z.Normalized();
        if (z.IsZero()) z = Vec3d.UnitZ;
        Vec3d x;
        if (xHint.HasValue)
        {
            x = xHint.Value - z * Vec3d.Dot(xHint.Value, z);
            if (x.Length < 1e-9) x = z.AnyPerpendicular(); else x = x.Normalized();
        }
        else
        {
            double A = z.X, B = z.Y, C = z.Z, aa = Math.Abs(A), ba = Math.Abs(B), ca = Math.Abs(C);
            if (ba <= aa && ba <= ca) x = aa > ca ? new Vec3d(-C, 0, A) : new Vec3d(C, 0, -A);
            else if (aa <= ba && aa <= ca) x = ba > ca ? new Vec3d(0, -C, B) : new Vec3d(0, C, -B);
            else x = aa > ba ? new Vec3d(-B, A, 0) : new Vec3d(B, -A, 0);
            x = x.Normalized();
        }
        var y = Vec3d.Cross(z, x);
        return new Frame(o, x, y, z);
    }

    public Vec3d ToLocal(Vec3d p) { var d = p - O; return new Vec3d(Vec3d.Dot(d, X), Vec3d.Dot(d, Y), Vec3d.Dot(d, Z)); }
    public Vec3d ToWorld(double x, double y, double z) => O + X * x + Y * y + Z * z;
    public Mat4d ToMatrix() => Mat4d.FromBasis(O, X, Y, Z);
}

/// <summary>Non-uniform rational B-spline basis machinery shared by curves and surfaces.</summary>
internal sealed class SplineBasis
{
    public readonly int Degree;
    public readonly double[] Knots;   // expanded knot vector (length n + p + 1)
    public readonly int N;            // number of control points
    public SplineBasis(int degree, double[] knots, int n) { Degree = degree; Knots = knots; N = n; }

    public double Min => Knots[Degree];
    public double Max => Knots[N];

    /// <summary>
    /// Knot span i with Knots[i] &lt;= u &lt; Knots[i+1], clamped to [p, n]; binary search (The NURBS Book, A2.1).
    /// </summary>
    public int FindSpan(double u)
    {
        int p = Degree, n = N - 1;
        if (u >= Knots[n + 1]) return n;
        if (u <= Knots[p]) return p;
        int lo = p, hi = n + 1, mid = (lo + hi) / 2;
        while (u < Knots[mid] || u >= Knots[mid + 1])
        {
            if (u < Knots[mid]) hi = mid; else lo = mid;
            mid = (lo + hi) / 2;
        }
        return mid;
    }

    /// <summary>Non-zero basis functions N[0..p] (span-p .. span).</summary>
    public void Basis(int span, double u, Span<double> N_)
    {
        int p = Degree;
        Span<double> left = stackalloc double[p + 1];
        Span<double> right = stackalloc double[p + 1];
        // Cox-de Boor recursion in the triangular form of The NURBS Book, algorithm A2.2 (safe with repeated knots).
        N_[0] = 1.0;
        for (int j = 1; j <= p; j++)
        {
            left[j] = u - Knots[span + 1 - j];
            right[j] = Knots[span + j] - u;
            double saved = 0.0;
            for (int r = 0; r < j; r++)
            {
                double den = right[r + 1] + left[j - r];
                double temp = den == 0 ? 0 : N_[r] / den;
                N_[r] = saved + right[r + 1] * temp;
                saved = left[j - r] * temp;
            }
            N_[j] = saved;
        }
    }

    /// <summary>Basis functions and their first derivatives (arrays of length p+1).</summary>
    public void BasisAndDeriv(int span, double u, Span<double> Nb, Span<double> dN)
    {
        int p = Degree;
        Basis(span, u, Nb);
        if (p == 0) { dN[0] = 0; return; }
        // lower-degree basis (degree p-1) at the same span
        Span<double> low = stackalloc double[p + 1];
        {
            int q = p - 1;
            Span<double> left = stackalloc double[p + 1];
            Span<double> right = stackalloc double[p + 1];
            low[0] = 1.0;
            for (int j = 1; j <= q; j++)
            {
                left[j] = u - Knots[span + 1 - j];
                right[j] = Knots[span + j] - u;
                double saved = 0.0;
                for (int r = 0; r < j; r++)
                {
                    double den = right[r + 1] + left[j - r];
                    double temp = den == 0 ? 0 : low[r] / den;
                    low[r] = saved + right[r + 1] * temp;
                    saved = left[j - r] * temp;
                }
                low[j] = saved;
            }
        }
        // Derivatives from the degree p-1 functions:
        // N'(i,p) = p N(i,p-1) / (u[i+p] - u[i]) - p N(i+1,p-1) / (u[i+p+1] - u[i+1]).
        // low[m] = N_{span-p+1+m, p-1}, m = 0..p-1
        for (int k = 0; k <= p; k++)
        {
            int i = span - p + k;
            double a = 0, b = 0;
            if (k - 1 >= 0)
            {
                double den = Knots[i + p] - Knots[i];
                if (den != 0) a = low[k - 1] / den;
            }
            if (k <= p - 1)
            {
                double den = Knots[i + p + 1] - Knots[i + 1];
                if (den != 0) b = low[k] / den;
            }
            dN[k] = p * (a - b);
        }
    }

    /// <summary>Distinct knot values within the valid parameter range.</summary>
    public List<double> DistinctKnots()
    {
        var r = new List<double>();
        for (int i = Degree; i <= N; i++)
            if (r.Count == 0 || Knots[i] > r[^1] + 1e-12) r.Add(Knots[i]);
        return r;
    }

    /// <summary>Expands STEP's distinct knots and their multiplicities into the full knot vector.</summary>
    public static double[] Expand(IReadOnlyList<double> knots, IReadOnlyList<int> mults)
    {
        var l = new List<double>();
        for (int i = 0; i < knots.Count; i++) for (int m = 0; m < (i < mults.Count ? mults[i] : 1); m++) l.Add(knots[i]);
        return l.ToArray();
    }

    /// <summary>Knot vector for forms given without explicit knots.</summary>
    public static double[] Default(int degree, int n, bool uniform)
    {
        int len = n + degree + 1;
        var k = new double[len];
        // Uniform: 0, 1, 2, ...; quasi-uniform (and Bézier): clamped, the end knots repeated degree + 1 times.
        if (uniform) { for (int i = 0; i < len; i++) k[i] = i; return k; }
        int inner = n - degree - 1; // number of interior knots
        for (int i = 0; i <= degree; i++) { k[i] = 0; k[len - 1 - i] = inner + 1; }
        for (int i = 1; i <= inner; i++) k[degree + i] = i;
        return k;
    }
}

/// <summary>Parametric 3D curve.</summary>
internal abstract class Curve3
{
    public CurveKind Kind = CurveKind.Other;
    public abstract Vec3d At(double t);
    public abstract double T0 { get; }
    public abstract double T1 { get; }
    /// <summary>Period of the parameter (2π for circles), 0 if not periodic.</summary>
    public virtual double Period => 0;
    public virtual bool IsLine => false;

    /// <summary>First derivative by central differences (curves with an exact derivative override it).</summary>
    public virtual Vec3d D1(double t)
    {
        double h = Math.Max(1e-6, 1e-6 * Math.Abs(T1 - T0));
        if (double.IsInfinity(h)) h = 1e-6;
        double a = t - h, b = t + h;
        if (Period == 0) { if (a < T0) a = T0; if (b > T1) b = T1; }
        return (At(b) - At(a)) / (b - a);
    }

    /// <summary>Parameter of the point closest to <paramref name="p"/>.</summary>
    public virtual double Project(Vec3d p)
    {
        double t0 = T0, t1 = T1;
        if (double.IsInfinity(t0) || double.IsInfinity(t1)) { t0 = -1; t1 = 1; }
        // Coarse scan of 65 samples, then golden-section refinement
        // around the best one (an infinite range uses [-1, 1]).
        const int N = 64;
        double best = double.MaxValue, bt = t0;
        for (int i = 0; i <= N; i++)
        {
            double t = t0 + (t1 - t0) * i / N;
            double d = Vec3d.DistanceSquared(At(t), p);
            if (d < best) { best = d; bt = t; }
        }
        return RefineProject(p, bt, (t1 - t0) / N);
    }

    protected double RefineProject(Vec3d p, double t, double halfWidth)
    {
        double lo = Period > 0 ? t - halfWidth : Math.Max(T0, t - halfWidth);
        double hi = Period > 0 ? t + halfWidth : Math.Min(T1, t + halfWidth);
        // golden-section search on squared distance (robust, no derivatives needed)
        const double gr = 0.6180339887498949;
        double a = lo, b = hi;
        double c = b - gr * (b - a), d = a + gr * (b - a);
        double fc = Vec3d.DistanceSquared(At(c), p), fd = Vec3d.DistanceSquared(At(d), p);
        for (int i = 0; i < 60 && b - a > 1e-13 * Math.Max(1.0, Math.Abs(a)); i++)
        {
            if (fc < fd) { b = d; d = c; fd = fc; c = b - gr * (b - a); fc = Vec3d.DistanceSquared(At(c), p); }
            else { a = c; c = d; fc = fd; d = a + gr * (b - a); fd = Vec3d.DistanceSquared(At(d), p); }
        }
        double r = 0.5 * (a + b);
        // keep the endpoint if it is better (golden section never evaluates exactly at the bounds)
        if (Period == 0)
        {
            if (Vec3d.DistanceSquared(At(lo), p) <= Vec3d.DistanceSquared(At(r), p)) r = lo;
            if (Vec3d.DistanceSquared(At(hi), p) <= Vec3d.DistanceSquared(At(r), p)) r = hi;
        }
        return r;
    }

    /// <summary>Initial parameter breakpoints for adaptive sampling (knots etc.), within [t0,t1].</summary>
    public virtual void Breakpoints(double t0, double t1, List<double> ts) { ts.Add(t0); ts.Add(t1); }

    /// <summary>Samples [t0,t1] so that chord deviation &lt; defl and neighbouring tangents differ by less than ang.</summary>
    public virtual List<double> Sample(double t0, double t1, double defl, double ang)
    {
        var ts = new List<double>();
        if (IsLine) { ts.Add(t0); ts.Add(t1); return ts; }
        var bp = new List<double>();
        Breakpoints(t0, t1, bp);
        bp.Sort();
        var init = new List<double>();
        foreach (var t in bp) if (init.Count == 0 || t > init[^1] + 1e-12) init.Add(t);
        if (init.Count < 2) { init.Clear(); init.Add(t0); init.Add(t1); }
        // Each interval between breakpoints is cut into InitialSubdivisions pieces, then bisected as needed (Refine).
        int sub = InitialSubdivisions;
        ts.Add(init[0]);
        for (int i = 0; i + 1 < init.Count; i++)
        {
            double a = init[i], b = init[i + 1];
            for (int k = 0; k < sub; k++)
            {
                double ta = a + (b - a) * k / sub, tb = a + (b - a) * (k + 1) / sub;
                Refine(ta, tb, At(ta), At(tb), D1(ta), D1(tb), defl, ang, 0, ts);
            }
        }
        return ts;
    }

    protected virtual int InitialSubdivisions => 2;

    /// <summary>
    /// Bisects [ta, tb] until the chord's midpoint is within defl of the curve and the end tangents differ by at most
    /// ang (at most 14 levels deep); appends the accepted end parameters in order.
    /// </summary>
    private void Refine(double ta, double tb, Vec3d pa, Vec3d pb, Vec3d da, Vec3d db, double defl, double ang, int depth, List<double> ts)
    {
        bool split = false;
        double tm = 0.5 * (ta + tb);
        Vec3d pm = default;
        if (depth < 14)
        {
            pm = At(tm);
            var chord = pb - pa;
            double cl = chord.Length;
            if (cl > 1e-12)
            {
                var cm = Vec3d.Lerp(pa, pb, 0.5);
                if (Vec3d.Distance(pm, cm) > defl) split = true;
            }
            else if (Vec3d.Distance(pm, pa) > defl) split = true;
            if (!split)
            {
                double dla = da.Length, dlb = db.Length;
                if (dla > 1e-14 && dlb > 1e-14)
                {
                    double c = Vec3d.Dot(da, db) / (dla * dlb);
                    if (Math.Acos(MathX.Clamp(c, -1, 1)) > ang) split = true;
                }
            }
        }
        if (!split) { ts.Add(tb); return; }
        var dm = D1(tm);
        Refine(ta, tm, pa, pm, da, dm, defl, ang, depth + 1, ts);
        Refine(tm, tb, pm, pb, dm, db, defl, ang, depth + 1, ts);
    }
}

internal sealed class LineCurve : Curve3
{
    public readonly Vec3d O, Dir;
    public LineCurve(Vec3d o, Vec3d dir) { O = o; Dir = dir.Normalized(); Kind = CurveKind.Line; }
    public override Vec3d At(double t) => O + Dir * t;
    public override Vec3d D1(double t) => Dir;
    public override double T0 => double.NegativeInfinity;
    public override double T1 => double.PositiveInfinity;
    public override bool IsLine => true;
    public override double Project(Vec3d p) => Vec3d.Dot(p - O, Dir);
}

/// <summary>CIRCLE(position, radius): in the frame's XY plane, t in radians from F.X toward F.Y.</summary>
internal sealed class CircleCurve : Curve3
{
    public readonly Frame F; public readonly double R;
    public CircleCurve(Frame f, double r) { F = f; R = r; Kind = CurveKind.Circle; }
    public override Vec3d At(double t) => F.O + F.X * (R * Math.Cos(t)) + F.Y * (R * Math.Sin(t));
    public override Vec3d D1(double t) => F.X * (-R * Math.Sin(t)) + F.Y * (R * Math.Cos(t));
    public override double T0 => 0;
    public override double T1 => MathX.TwoPi;
    public override double Period => MathX.TwoPi;
    public override double Project(Vec3d p) { var l = F.ToLocal(p); return Math.Atan2(l.Y, l.X); }
    public override List<double> Sample(double t0, double t1, double defl, double ang)
    {
        double step = AngularStep(R, defl, ang);
        int n = Math.Max(2, (int)Math.Ceiling(Math.Abs(t1 - t0) / step));
        var ts = new List<double>(n + 1);
        for (int i = 0; i <= n; i++) ts.Add(t0 + (t1 - t0) * i / n);
        return ts;
    }
    /// <summary>
    /// Largest angle step on radius r: a chord over angle θ deviates r(1 - cos(θ/2)) from the arc, so θ = 2 acos(1 -
    /// defl/r); never above ang, never below 0.02 rad.
    /// </summary>
    public static double AngularStep(double r, double defl, double ang)
    {
        double s = ang;
        if (r > 1e-12 && defl > 0 && defl < r) s = Math.Min(s, 2 * Math.Acos(1 - defl / r));
        return Math.Max(s, 0.02);
    }
}

/// <summary>
/// ELLIPSE(position, semi_axis_1 along F.X, semi_axis_2 along F.Y); t is the eccentric angle in radians.
/// </summary>
internal sealed class EllipseCurve : Curve3
{
    public readonly Frame F; public readonly double A, B;
    public EllipseCurve(Frame f, double a, double b) { F = f; A = a; B = b; Kind = CurveKind.Ellipse; }
    public override Vec3d At(double t) => F.O + F.X * (A * Math.Cos(t)) + F.Y * (B * Math.Sin(t));
    public override Vec3d D1(double t) => F.X * (-A * Math.Sin(t)) + F.Y * (B * Math.Cos(t));
    public override double T0 => 0;
    public override double T1 => MathX.TwoPi;
    public override double Period => MathX.TwoPi;
    public override double Project(Vec3d p)
    {
        var l = F.ToLocal(p);
        // Eccentric angle of the point scaled onto the unit circle (exact only on the ellipse), then refined.
        double t = Math.Atan2(l.Y / Math.Max(B, 1e-12), l.X / Math.Max(A, 1e-12));
        return RefineProject(p, t, 0.3);
    }
    public override List<double> Sample(double t0, double t1, double defl, double ang)
    {
        double r = Math.Max(A, B);
        double step = CircleCurve.AngularStep(r, defl, ang);
        int n = Math.Max(2, (int)Math.Ceiling(Math.Abs(t1 - t0) / step));
        var ts = new List<double>(n + 1);
        for (int i = 0; i <= n; i++) ts.Add(t0 + (t1 - t0) * i / n);
        return ts;
    }
}

/// <summary>
/// HYPERBOLA(position, semi_axis along F.X, semi_imag_axis along F.Y): the branch on the side F.X points to. The
/// point at t is O + X a cosh t + Y b sinh t; t runs without end both ways. (Where a cone is cut by a plane along
/// its axis, as the six flats of a nut cut its chamfer.)
/// </summary>
internal sealed class HyperbolaCurve : Curve3
{
    public readonly Frame F; public readonly double A, B;
    public HyperbolaCurve(Frame f, double a, double b) { F = f; A = a; B = b; }
    public override Vec3d At(double t) => F.O + F.X * (A * Math.Cosh(t)) + F.Y * (B * Math.Sinh(t));
    public override Vec3d D1(double t) => F.X * (A * Math.Sinh(t)) + F.Y * (B * Math.Cosh(t));
    public override double T0 => double.NegativeInfinity;
    public override double T1 => double.PositiveInfinity;
    /// <summary>Where the point is along the branch: by its height over the axis, which is exact for a point on the curve.</summary>
    public override double Project(Vec3d p) => Math.Asinh(F.ToLocal(p).Y / B);
}

/// <summary>
/// PARABOLA(position, focal_dist): the tip at the frame's origin, opening along F.X. The point at t is
/// O + X f t² + Y 2 f t; t runs without end both ways.
/// </summary>
internal sealed class ParabolaCurve : Curve3
{
    public readonly Frame F; public readonly double Focal;
    public ParabolaCurve(Frame f, double focal) { F = f; Focal = focal; }
    public override Vec3d At(double t) => F.O + F.X * (Focal * t * t) + F.Y * (2 * Focal * t);
    public override Vec3d D1(double t) => F.X * (2 * Focal * t) + F.Y * (2 * Focal);
    public override double T0 => double.NegativeInfinity;
    public override double T1 => double.PositiveInfinity;
    public override double Project(Vec3d p) => F.ToLocal(p).Y / (2 * Focal);
}

/// <summary>POLYLINE: t runs from 0 to n - 1, whole values at the vertices.</summary>
internal sealed class PolylineCurve : Curve3
{
    public readonly Vec3d[] P;
    public PolylineCurve(Vec3d[] pts) { P = pts; Kind = CurveKind.Polyline; }
    public override double T0 => 0;
    public override double T1 => P.Length - 1;
    public override Vec3d At(double t)
    {
        if (t <= 0) return P[0];
        if (t >= P.Length - 1) return P[^1];
        int i = (int)t;
        return Vec3d.Lerp(P[i], P[i + 1], t - i);
    }
    public override Vec3d D1(double t)
    {
        int i = Math.Clamp((int)t, 0, P.Length - 2);
        return P[i + 1] - P[i];
    }
    public override double Project(Vec3d p)
    {
        double best = double.MaxValue, bt = 0;
        for (int i = 0; i + 1 < P.Length; i++)
        {
            var ab = P[i + 1] - P[i];
            double l2 = ab.LengthSquared;
            double s = l2 > 0 ? MathX.Clamp(Vec3d.Dot(p - P[i], ab) / l2, 0, 1) : 0;
            double d = Vec3d.DistanceSquared(P[i] + ab * s, p);
            if (d < best) { best = d; bt = i + s; }
        }
        return bt;
    }
    public override List<double> Sample(double t0, double t1, double defl, double ang)
    {
        var ts = new List<double> { t0 };
        for (int i = (int)Math.Floor(t0) + 1; i < t1 - 1e-9; i++) if (i > t0 + 1e-9) ts.Add(i);
        ts.Add(t1);
        return ts;
    }
}

internal sealed class BSplineCurve : Curve3
{
    public readonly SplineBasis B; public readonly Vec3d[] P; public readonly double[]? W;
    public readonly bool Closed;
    public BSplineCurve(SplineBasis b, Vec3d[] p, double[]? w, bool closed) { B = b; P = p; W = w; Closed = closed; Kind = CurveKind.BSpline; }
    public override double T0 => B.Min;
    public override double T1 => B.Max;
    protected override int InitialSubdivisions => Math.Max(2, B.Degree);
    public override void Breakpoints(double t0, double t1, List<double> ts)
    {
        ts.Add(t0); ts.Add(t1);
        foreach (var k in B.DistinctKnots()) if (k > t0 && k < t1) ts.Add(k);
    }
    public override Vec3d At(double t) { Eval(t, out var p, out _); return p; }
    public override Vec3d D1(double t) { Eval(t, out _, out var d); return d; }

    /// <summary>
    /// Point and first derivative at t (clamped to the domain). Rational curves: with A = sum of wNP and w = sum of wN,
    /// C = A / w and C' = (A' - w' C) / w.
    /// </summary>
    public void Eval(double t, out Vec3d point, out Vec3d deriv)
    {
        int p = B.Degree;
        t = MathX.Clamp(t, B.Min, B.Max);
        int span = B.FindSpan(t);
        Span<double> N = stackalloc double[p + 1];
        Span<double> dN = stackalloc double[p + 1];
        B.BasisAndDeriv(span, t, N, dN);
        double x = 0, y = 0, z = 0, dx = 0, dy = 0, dz = 0, w = 0, dw = 0;
        for (int k = 0; k <= p; k++)
        {
            int i = span - p + k;
            double wi = W == null ? 1.0 : W[i];
            var c = P[i];
            double n = N[k] * wi, dn = dN[k] * wi;
            x += n * c.X; y += n * c.Y; z += n * c.Z; w += n;
            dx += dn * c.X; dy += dn * c.Y; dz += dn * c.Z; dw += dn;
        }
        if (w == 0) w = 1e-300;
        point = new Vec3d(x / w, y / w, z / w);
        deriv = new Vec3d((dx - dw * point.X) / w, (dy - dw * point.Y) / w, (dz - dw * point.Z) / w);
    }

    public override double Project(Vec3d p)
    {
        // Seed: the closest of several samples per knot span; then Newton steps with C'' from differences of C'.
        var ks = B.DistinctKnots();
        int per = Math.Max(4, 2 * B.Degree);
        double best = double.MaxValue, bt = T0; int bi = 0;
        var all = new List<double>();
        for (int i = 0; i + 1 < ks.Count; i++)
            for (int k = 0; k < per; k++) all.Add(ks[i] + (ks[i + 1] - ks[i]) * k / per);
        all.Add(ks[^1]);
        for (int i = 0; i < all.Count; i++)
        {
            double d = Vec3d.DistanceSquared(At(all[i]), p);
            if (d < best) { best = d; bt = all[i]; bi = i; }
        }
        double lo = all[Math.Max(0, bi - 1)], hi = all[Math.Min(all.Count - 1, bi + 1)];
        // Newton on f(t) = (C-p).C'
        double t = bt;
        for (int it = 0; it < 12; it++)
        {
            Eval(t, out var c, out var d1);
            double h = Math.Max(1e-7, (hi - lo) * 1e-4);
            Eval(Math.Min(T1, t + h), out _, out var d1b);
            Eval(Math.Max(T0, t - h), out _, out var d1a);
            var d2 = (d1b - d1a) / (Math.Min(T1, t + h) - Math.Max(T0, t - h));
            var diff = c - p;
            double f = Vec3d.Dot(diff, d1);
            double df = Vec3d.Dot(d1, d1) + Vec3d.Dot(diff, d2);
            if (Math.Abs(df) < 1e-18) break;
            double nt = MathX.Clamp(t - f / df, lo - (hi - lo), hi + (hi - lo));
            nt = MathX.Clamp(nt, T0, T1);
            if (Math.Abs(nt - t) < 1e-14 * Math.Max(1, Math.Abs(t))) { t = nt; break; }
            t = nt;
        }
        // guard: Newton may diverge on pathological data
        if (Vec3d.DistanceSquared(At(t), p) > best) t = bt;
        return t;
    }
}

/// <summary>A curve traversed in the opposite direction (parameter t' = -t).</summary>
internal sealed class ReversedCurve : Curve3
{
    public readonly Curve3 Base;
    public ReversedCurve(Curve3 b) { Base = b; Kind = b.Kind; }
    public override Vec3d At(double t) => Base.At(-t);
    public override Vec3d D1(double t) => -Base.D1(-t);
    public override double T0 => -Base.T1;
    public override double T1 => -Base.T0;
    public override double Period => Base.Period;
    public override bool IsLine => Base.IsLine;
    public override double Project(Vec3d p) => -Base.Project(p);
    public override List<double> Sample(double t0, double t1, double defl, double ang)
    {
        var s = Base.Sample(-t1, -t0, defl, ang);
        var r = new List<double>(s.Count);
        for (int i = s.Count - 1; i >= 0; i--) r.Add(-s[i]);
        return r;
    }
    public Curve3 Unwrapped => Base;
}

/// <summary>Composite curve: segments sampled and joined into a polyline.</summary>
internal static class CurveUtil
{
    public static PolylineCurve ToPolyline(IEnumerable<(Curve3 Curve, bool Same)> segs, double defl, double ang)
    {
        var pts = new List<Vec3d>();
        foreach (var (c, same) in segs)
        {
            double a = c.T0, b = c.T1;
            if (double.IsInfinity(a) || double.IsInfinity(b)) continue;
            var ts = c.Sample(a, b, defl, ang);
            var seg = ts.Select(c.At).ToList();
            if (!same) seg.Reverse();
            foreach (var p in seg) if (pts.Count == 0 || !pts[^1].ApproxEquals(p, 1e-12)) pts.Add(p);
        }
        if (pts.Count < 2) pts.Add(pts.Count == 1 ? pts[0] : Vec3d.Zero);
        return new PolylineCurve(pts.ToArray());
    }
}
