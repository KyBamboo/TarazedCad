using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Step.Geometry;

/// <summary>Parametric surface with analytic or numeric inverse mapping used by the UV triangulator.</summary>
internal abstract class Surface3
{
    public SurfaceKind Kind = SurfaceKind.Other;
    // Period of u / v (2π for angles), 0 when that direction is not periodic.
    public double UPeriod, VPeriod;

    public abstract Vec3d At(double u, double v);
    /// <summary>Unit ∂u×∂v, or zero when degenerate.</summary>
    public abstract Vec3d NormalAt(double u, double v);
    /// <summary>Closest-point parameters. U is NaN when the point lies on a pole (u undefined).</summary>
    public abstract Vec2d Inverse(Vec3d p, double hintU, double hintV);
    /// <summary>v values where the whole iso-line collapses to a single point.</summary>
    public virtual double[] SingularVs => Array.Empty<double>();
    /// <summary>Whole-surface parameter rectangle for closed surfaces; null for open ones.</summary>
    public virtual (double U0, double U1, double V0, double V1)? FullDomain => null;
    public virtual bool IsPlane => false;
    /// <summary>Maps a (possibly unwrapped) parameter pair back to the base domain (used as Newton seed).</summary>
    public virtual Vec2d ReduceToBase(double u, double v) => new(u, v);
    /// <summary>Interior grid lines (strictly inside the box) so shading follows curvature.</summary>
    public virtual void GridLines(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs) { }
    public abstract void FillFace(MeshFace f);

    /// <summary>
    /// Interior values splitting (lo, hi) into equal steps of at most <paramref name="step"/> (at most 4000 steps).
    /// </summary>
    protected static void Uniform(double lo, double hi, double step, List<double> list)
    {
        if (!(hi > lo) || !(step > 0)) return;
        int n = (int)Math.Ceiling((hi - lo) / step - 1e-9);
        if (n > 4000) n = 4000;
        for (int i = 1; i < n; i++) list.Add(lo + (hi - lo) * i / n);
    }

    /// <summary>Adaptive parameter subdivision of a 3D function of one variable.</summary>
    public static List<double> AdaptiveParams(Func<double, Vec3d> f, double a, double b, int n0, double defl, double ang)
    {
        var ts = new List<double> { a };
        for (int i = 0; i < n0; i++)
        {
            double ta = a + (b - a) * i / n0, tb = a + (b - a) * (i + 1) / n0;
            Refine(f, ta, tb, f(ta), f(tb), defl, ang, 0, ts);
        }
        return ts;
    }

    // The same test as curve sampling (midpoint deviation from
    // the chord, turning angle), on samples instead of tangents.
    private static void Refine(Func<double, Vec3d> f, double ta, double tb, Vec3d pa, Vec3d pb, double defl, double ang, int depth, List<double> ts)
    {
        double tm = 0.5 * (ta + tb);
        bool split = false; Vec3d pm = default;
        if (depth < 10)
        {
            pm = f(tm);
            if (Vec3d.Distance(pm, Vec3d.Lerp(pa, pb, 0.5)) > defl) split = true;
            else
            {
                var d1 = pm - pa; var d2 = pb - pm;
                double l1 = d1.Length, l2 = d2.Length;
                if (l1 > 1e-14 && l2 > 1e-14 && Math.Acos(MathX.Clamp(Vec3d.Dot(d1, d2) / (l1 * l2), -1, 1)) > ang) split = true;
            }
        }
        if (!split) { ts.Add(tb); return; }
        Refine(f, ta, tm, pa, pm, defl, ang, depth + 1, ts);
        Refine(f, tm, tb, pm, pb, defl, ang, depth + 1, ts);
    }

    /// <summary>Minimises f over [lo,hi]: coarse scan followed by golden-section refinement.</summary>
    public static double Minimize(Func<double, double> f, double lo, double hi, int samples, bool periodic = false)
    {
        double best = double.MaxValue, bt = lo; int bi = 0;
        for (int i = 0; i <= samples; i++)
        {
            double t = lo + (hi - lo) * i / samples;
            double d = f(t);
            if (d < best) { best = d; bt = t; bi = i; }
        }
        double w = (hi - lo) / samples;
        double a = Math.Max(lo, bt - w), b = Math.Min(hi, bt + w);
        if (periodic) { a = bt - w; b = bt + w; }
        const double gr = 0.6180339887498949;
        double c = b - gr * (b - a), d2 = a + gr * (b - a);
        double fc = f(c), fd = f(d2);
        for (int i = 0; i < 50 && b - a > 1e-12 * Math.Max(1, Math.Abs(a)); i++)
        {
            if (fc < fd) { b = d2; d2 = c; fd = fc; c = b - gr * (b - a); fc = f(c); }
            else { a = c; c = d2; fc = fd; d2 = a + gr * (b - a); fd = f(d2); }
        }
        double r = 0.5 * (a + b);
        if (!periodic) { if (best <= f(r)) r = bt; }
        return r;
    }
}

/// <summary>PLANE: u and v are distances along F.X and F.Y; the normal is F.Z.</summary>
internal sealed class PlaneSurface : Surface3
{
    public readonly Frame F;
    public PlaneSurface(Frame f) { F = f; Kind = SurfaceKind.Plane; }
    public override bool IsPlane => true;
    public override Vec3d At(double u, double v) => F.O + F.X * u + F.Y * v;
    public override Vec3d NormalAt(double u, double v) => F.Z;
    public override Vec2d Inverse(Vec3d p, double hu, double hv) { var d = p - F.O; return new Vec2d(Vec3d.Dot(d, F.X), Vec3d.Dot(d, F.Y)); }
    public override void FillFace(MeshFace f) { f.Kind = SurfaceKind.Plane; f.Origin = F.O; f.Direction = F.Z; }
}

/// <summary>
/// CYLINDRICAL_SURFACE(position, radius): u = angle about F.Z from F.X (radians), v = height along F.Z.
/// </summary>
internal sealed class CylinderSurface : Surface3
{
    public readonly Frame F; public readonly double R;
    public CylinderSurface(Frame f, double r) { F = f; R = r; Kind = SurfaceKind.Cylinder; UPeriod = MathX.TwoPi; }
    public override Vec3d At(double u, double v) => F.O + (F.X * Math.Cos(u) + F.Y * Math.Sin(u)) * R + F.Z * v;
    public override Vec3d NormalAt(double u, double v) => F.X * Math.Cos(u) + F.Y * Math.Sin(u);
    public override Vec2d Inverse(Vec3d p, double hu, double hv)
    {
        var l = F.ToLocal(p);
        double rho = Math.Sqrt(l.X * l.X + l.Y * l.Y);
        return new Vec2d(rho < 1e-12 * Math.Max(1, R) ? double.NaN : Math.Atan2(l.Y, l.X), l.Z);
    }
    public override (double, double, double, double)? FullDomain => null;
    public override void FillFace(MeshFace f) { f.Kind = SurfaceKind.Cylinder; f.Origin = F.O; f.Direction = F.Z; f.Radius = R; }
}

/// <summary>
/// CONICAL_SURFACE(position, radius, semi_angle): u = angle about F.Z, v = distance along the slanted generator from
/// the reference circle of radius R0 (OpenCascade's convention; it only changes parameter values, not the geometry,
/// since boundary points are mapped through Inverse). The apex, where the radius is 0, is a singular v.
/// </summary>
internal sealed class ConeSurface : Surface3
{
    public readonly Frame F; public readonly double R0, Alpha, Sa, Ca;
    public ConeSurface(Frame f, double r0, double alpha) { F = f; R0 = r0; Alpha = alpha; Sa = Math.Sin(alpha); Ca = Math.Cos(alpha); Kind = SurfaceKind.Cone; UPeriod = MathX.TwoPi; }
    public override Vec3d At(double u, double v)
    {
        double r = R0 + v * Sa;
        return F.O + (F.X * Math.Cos(u) + F.Y * Math.Sin(u)) * r + F.Z * (v * Ca);
    }
    public override Vec3d NormalAt(double u, double v) => ((F.X * Math.Cos(u) + F.Y * Math.Sin(u)) * Ca - F.Z * Sa).Normalized();
    public override Vec2d Inverse(Vec3d p, double hu, double hv)
    {
        var l = F.ToLocal(p);
        double rho = Math.Sqrt(l.X * l.X + l.Y * l.Y);
        // Projection onto the generator in the point's meridian plane: radial offset × sin α + axial offset × cos α.
        double v = (rho - R0) * Sa + l.Z * Ca;
        double scale = Math.Max(1e-9, Math.Abs(R0) + Math.Abs(l.Z));
        return new Vec2d(rho < 1e-9 * scale ? double.NaN : Math.Atan2(l.Y, l.X), v);
    }
    public override double[] SingularVs => Math.Abs(Sa) > 1e-9 ? new[] { -R0 / Sa } : Array.Empty<double>();
    public override void FillFace(MeshFace f) { f.Kind = SurfaceKind.Cone; f.Origin = F.O; f.Direction = F.Z; f.Radius = R0; }
}

/// <summary>
/// SPHERICAL_SURFACE(position, radius): u = longitude about F.Z, v = latitude in [-π/2, π/2]; poles are singular.
/// </summary>
internal sealed class SphereSurface : Surface3
{
    public readonly Frame F; public readonly double R;
    public SphereSurface(Frame f, double r) { F = f; R = r; Kind = SurfaceKind.Sphere; UPeriod = MathX.TwoPi; }
    public override Vec3d At(double u, double v)
    {
        double cv = Math.Cos(v);
        return F.O + (F.X * (Math.Cos(u) * cv) + F.Y * (Math.Sin(u) * cv) + F.Z * Math.Sin(v)) * R;
    }
    public override Vec3d NormalAt(double u, double v)
    {
        double cv = Math.Cos(v);
        return F.X * (Math.Cos(u) * cv) + F.Y * (Math.Sin(u) * cv) + F.Z * Math.Sin(v);
    }
    public override Vec2d Inverse(Vec3d p, double hu, double hv)
    {
        var l = F.ToLocal(p);
        double rho = Math.Sqrt(l.X * l.X + l.Y * l.Y);
        return new Vec2d(rho < 1e-9 * Math.Max(1, R) ? double.NaN : Math.Atan2(l.Y, l.X), Math.Atan2(l.Z, rho));
    }
    public override double[] SingularVs => new[] { -MathX.HalfPi, MathX.HalfPi };
    public override (double, double, double, double)? FullDomain => (0, MathX.TwoPi, -MathX.HalfPi, MathX.HalfPi);
    public override void GridLines(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs)
    {
        double step = CircleCurve.AngularStep(R, defl, ang);
        Uniform(u0, u1, step, us); Uniform(v0, v1, step, vs);
    }
    public override void FillFace(MeshFace f) { f.Kind = SurfaceKind.Sphere; f.Origin = F.O; f.Direction = F.Z; f.Radius = R; }
}

/// <summary>
/// TOROIDAL_SURFACE(position, major_radius, minor_radius): u about F.Z, v round the tube, both 2π-periodic.
/// </summary>
/// <remarks>
/// When the tube is wider than the ring (minor &gt; major) the surface passes through itself on the axis and falls
/// into two parts that meet there in two points: the outer one (an apple) where major + minor·cos v is positive and
/// the inner one (a lemon) where it is negative. A face lies on one of them; DEGENERATE_TOROIDAL_SURFACE says which
/// (<see cref="Inner"/>), a plain TOROIDAL_SURFACE is taken to mean the outer one. The two points are poles, like a
/// sphere's: u is undefined there and v has a fixed value (<see cref="SingularVs"/>).
/// </remarks>
internal sealed class TorusSurface : Surface3
{
    public readonly Frame F; public readonly double Major, Minor;
    /// <summary>The face is on the inner (lemon) part of a self-crossing torus.</summary>
    public readonly bool Inner;
    // Where the tube meets the axis: cos v = −major/minor.
    private readonly double _pole = double.NaN;
    public TorusSurface(Frame f, double major, double minor, bool inner = false)
    {
        F = f; Major = major; Minor = minor; Kind = SurfaceKind.Torus; UPeriod = MathX.TwoPi; VPeriod = MathX.TwoPi;
        if (minor > major && major >= 0) { _pole = Math.Acos(-major / minor); Inner = inner; }
    }
    public override Vec3d At(double u, double v)
    {
        double r = Major + Minor * Math.Cos(v);
        return F.O + (F.X * Math.Cos(u) + F.Y * Math.Sin(u)) * r + F.Z * (Minor * Math.Sin(v));
    }
    public override Vec3d NormalAt(double u, double v)
    {
        // ∂u × ∂v: away from the tube's centre line on the outer part, towards it on the inner part.
        double cv = Math.Cos(v), sign = Major + Minor * cv < 0 ? -1 : 1;
        return (F.X * (Math.Cos(u) * cv) + F.Y * (Math.Sin(u) * cv) + F.Z * Math.Sin(v)) * sign;
    }
    public override Vec2d Inverse(Vec3d p, double hu, double hv)
    {
        var l = F.ToLocal(p);
        double rho = Math.Sqrt(l.X * l.X + l.Y * l.Y);
        bool onAxis = rho < 1e-9 * Math.Max(1, Major + Minor);
        if (!Inner) return new Vec2d(onAxis ? double.NaN : Math.Atan2(l.Y, l.X), Math.Atan2(l.Z, rho - Major));
        // On the inner part the point is on the far side of the axis from where u points, and v runs through π.
        double v = Math.Atan2(l.Z, -rho - Major);
        return new Vec2d(onAxis ? double.NaN : Math.Atan2(-l.Y, -l.X), v < 0 ? v + MathX.TwoPi : v);
    }
    public override double[] SingularVs => double.IsNaN(_pole) ? Array.Empty<double>() : Inner ? new[] { _pole, MathX.TwoPi - _pole } : new[] { -_pole, _pole };
    public override (double, double, double, double)? FullDomain =>
        double.IsNaN(_pole) ? (0, MathX.TwoPi, 0, MathX.TwoPi) : Inner ? (0, MathX.TwoPi, _pole, MathX.TwoPi - _pole) : (0, MathX.TwoPi, -_pole, _pole);
    public override void GridLines(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs)
    {
        Uniform(u0, u1, CircleCurve.AngularStep(Math.Abs(Major) + Minor, defl, ang), us);
        Uniform(v0, v1, CircleCurve.AngularStep(Minor, defl, ang), vs);
    }
    public override void FillFace(MeshFace f) { f.Kind = SurfaceKind.Torus; f.Origin = F.O; f.Direction = F.Z; f.Radius = Major; }
}

/// <summary>
/// SURFACE_OF_REVOLUTION: the profile curve C (v = its parameter) turned by u about the axis. Inverse works in the
/// (height, radius) half-plane: a 129-entry table of the profile seeds a golden-section search for v, then u is the
/// angle from the profile point to the point.
/// </summary>
internal sealed class RevolutionSurface : Surface3
{
    public readonly Curve3 C; public readonly Vec3d O, A, E1, E2;
    private readonly double[] _h, _rho, _t;
    private readonly double _maxRho;
    public RevolutionSurface(Curve3 c, Vec3d o, Vec3d axis)
    {
        C = c; O = o; A = axis.Normalized(); Kind = SurfaceKind.Revolution; UPeriod = MathX.TwoPi; VPeriod = c.Period;
        E1 = A.AnyPerpendicular(); E2 = Vec3d.Cross(A, E1);
        double t0 = c.T0, t1 = c.T1;
        if (double.IsInfinity(t0) || double.IsInfinity(t1)) { t0 = -100; t1 = 100; }
        int n = 128;
        _h = new double[n + 1]; _rho = new double[n + 1]; _t = new double[n + 1];
        for (int i = 0; i <= n; i++)
        {
            double t = t0 + (t1 - t0) * i / n;
            _t[i] = t; Radial(c.At(t), out _h[i], out _rho[i]);
            _maxRho = Math.Max(_maxRho, _rho[i]);
        }
    }
    private void Radial(Vec3d p, out double h, out double rho)
    {
        var q = p - O; h = Vec3d.Dot(q, A);
        var r = q - A * h; rho = r.Length;
    }
    private double AngleOf(Vec3d p)
    {
        var q = p - O; q -= A * Vec3d.Dot(q, A);
        return Math.Atan2(Vec3d.Dot(q, E2), Vec3d.Dot(q, E1));
    }
    public override Vec3d At(double u, double v) => O + Vec3d.RotateAround(C.At(v) - O, A, u);
    public override Vec3d NormalAt(double u, double v)
    {
        var p = C.At(v) - O;
        var dr = Vec3d.Cross(A, Vec3d.RotateAround(p, A, u));  // ∂u
        var dv = Vec3d.RotateAround(C.D1(v), A, u);
        return Vec3d.Cross(dr, dv).Normalized();
    }
    public override Vec2d Inverse(Vec3d p, double hu, double hv)
    {
        Radial(p, out double h, out double rho);
        double t0 = _t[0], t1 = _t[^1];
        Func<double, double> f = t => { Radial(C.At(t), out double hc, out double rc); double a = hc - h, b = rc - rho; return a * a + b * b; };
        // coarse scan on the precomputed table
        double best = double.MaxValue; int bi = 0;
        for (int i = 0; i < _t.Length; i++) { double a = _h[i] - h, b = _rho[i] - rho; double d = a * a + b * b; if (d < best) { best = d; bi = i; } }
        double lo = _t[Math.Max(0, bi - 1)], hi = _t[Math.Min(_t.Length - 1, bi + 1)];
        double v = RefineIn(f, lo, hi);
        double u = double.NaN;
        if (rho > 1e-9 * Math.Max(1.0, _maxRho))
            u = MathX.WrapAngleSigned(AngleOf(p) - AngleOf(C.At(v)));
        return new Vec2d(u, v);
    }
    private static double RefineIn(Func<double, double> f, double lo, double hi)
    {
        const double gr = 0.6180339887498949;
        double a = lo, b = hi, c = b - gr * (b - a), d = a + gr * (b - a);
        double fc = f(c), fd = f(d);
        for (int i = 0; i < 50 && b - a > 1e-12 * Math.Max(1, Math.Abs(a)); i++)
        {
            if (fc < fd) { b = d; d = c; fd = fc; c = b - gr * (b - a); fc = f(c); }
            else { a = c; c = d; fc = fd; d = a + gr * (b - a); fd = f(d); }
        }
        double r = 0.5 * (a + b);
        double fr = f(r), fl = f(lo), fh = f(hi);
        if (fl <= fr && fl <= fh) return lo;
        if (fh <= fr && fh <= fl) return hi;
        return r;
    }
    public override double[] SingularVs
    {
        get
        {
            var l = new List<double>();
            double tol = 1e-9 * Math.Max(1.0, _maxRho);
            if (_rho[0] < tol) l.Add(_t[0]);
            if (_rho[^1] < tol) l.Add(_t[^1]);
            return l.ToArray();
        }
    }
    public override (double, double, double, double)? FullDomain => double.IsInfinity(C.T0) || double.IsInfinity(C.T1) ? null : (0, MathX.TwoPi, C.T0, C.T1);
    public override void GridLines(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs)
    {
        Uniform(u0, u1, CircleCurve.AngularStep(Math.Max(_maxRho, 1e-6), defl, ang), us);
        if (!C.IsLine)
        {
            var ts = C.Sample(v0, v1, defl, ang);
            foreach (var t in ts) if (t > v0 + 1e-9 && t < v1 - 1e-9) vs.Add(t);
        }
    }
    public override void FillFace(MeshFace f) { f.Kind = SurfaceKind.Revolution; f.Origin = O; f.Direction = A; f.Radius = _maxRho; }
}

/// <summary>
/// SURFACE_OF_LINEAR_EXTRUSION: the curve C (u = its parameter) moved by v along the unit direction D.
/// </summary>
internal sealed class ExtrusionSurface : Surface3
{
    public readonly Curve3 C; public readonly Vec3d D;
    private readonly Vec3d[] _proj; private readonly double[] _t;
    public ExtrusionSurface(Curve3 c, Vec3d dir)
    {
        C = c; D = dir.Normalized(); Kind = SurfaceKind.Extrusion; UPeriod = c.Period;
        double t0 = c.T0, t1 = c.T1;
        if (double.IsInfinity(t0) || double.IsInfinity(t1)) { t0 = -100; t1 = 100; }
        int n = 128;
        _proj = new Vec3d[n + 1]; _t = new double[n + 1];
        for (int i = 0; i <= n; i++) { double t = t0 + (t1 - t0) * i / n; _t[i] = t; _proj[i] = Perp(c.At(t)); }
    }
    private Vec3d Perp(Vec3d p) => p - D * Vec3d.Dot(p, D);
    public override Vec3d At(double u, double v) => C.At(u) + D * v;
    public override Vec3d NormalAt(double u, double v) => Vec3d.Cross(C.D1(u), D).Normalized();
    public override Vec2d Inverse(Vec3d p, double hu, double hv)
    {
        // Closest curve parameter in the plane normal to D (a table seeds a bounded minimisation), then v along D.
        var pp = Perp(p);
        double best = double.MaxValue; int bi = 0;
        for (int i = 0; i < _t.Length; i++) { double d = Vec3d.DistanceSquared(_proj[i], pp); if (d < best) { best = d; bi = i; } }
        double lo = _t[Math.Max(0, bi - 1)], hi = _t[Math.Min(_t.Length - 1, bi + 1)];
        double u = Minimize(t => Vec3d.DistanceSquared(Perp(C.At(t)), pp), lo, hi, 8);
        double fl = Vec3d.DistanceSquared(Perp(C.At(lo)), pp), fh = Vec3d.DistanceSquared(Perp(C.At(hi)), pp), fu = Vec3d.DistanceSquared(Perp(C.At(u)), pp);
        if (fl < fu && fl <= fh) u = lo; else if (fh < fu) u = hi;
        double v = Vec3d.Dot(p - C.At(u), D);
        return new Vec2d(u, v);
    }
    public override (double, double, double, double)? FullDomain => null;
    public override void GridLines(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs)
    {
        if (C.IsLine) return;
        var ts = C.Sample(u0, u1, defl, ang);
        foreach (var t in ts) if (t > u0 + 1e-9 && t < u1 - 1e-9) us.Add(t);
    }
    public override void FillFace(MeshFace f) { f.Kind = SurfaceKind.Extrusion; f.Origin = C.At(C.T0 is double t && !double.IsInfinity(t) ? t : 0); f.Direction = D; }
}

/// <summary>
/// OFFSET_SURFACE(basis_surface, distance, self_intersect): every point of the basis moved by the distance along the
/// basis's own normal there (∂u × ∂v; a negative distance goes the other way). The skin of a hollowed bottle is
/// written this way: the inside as the outside's spline surface, offset by the wall.
/// <para>
/// It has the basis's (u, v): the point at (u, v) stands on the basis's normal at (u, v). So the parameters of a
/// point on it are those of the basis's nearest point, and its normal is the basis's (as long as the offset does
/// not go further in than the basis bends, where an offset surface folds over and is not a surface any more).
/// </para>
/// </summary>
internal sealed class OffsetSurface : Surface3
{
    public readonly Surface3 Basis; public readonly double D;
    public OffsetSurface(Surface3 basis, double distance)
    {
        Basis = basis; D = distance; Kind = SurfaceKind.Offset;
        UPeriod = basis.UPeriod; VPeriod = basis.VPeriod;
    }
    public override Vec3d At(double u, double v) => Basis.At(u, v) + Basis.NormalAt(u, v) * D;
    public override Vec3d NormalAt(double u, double v) => Basis.NormalAt(u, v);
    public override Vec2d Inverse(Vec3d p, double hintU, double hintV)
    {
        // The basis's nearest point, then put right on this surface itself: where the basis bends, its nearest
        // point to p is the foot of p's normal only if p is on the offset exactly, and an edge's points are
        // only on it within the file's tolerance. A few steps of Newton's method on (u, v), by differences.
        var uv = Basis.Inverse(p, hintU, hintV);
        if (double.IsNaN(uv.X) || double.IsNaN(uv.Y)) return uv;
        double u = uv.X, v = uv.Y;
        for (int it = 0; it < 6; it++)
        {
            var at = At(u, v);
            var off = p - at;
            if (off.LengthSquared < 1e-24) break;
            double h = 1e-6;
            Vec3d du = (At(u + h, v) - At(u - h, v)) / (2 * h), dv = (At(u, v + h) - At(u, v - h)) / (2 * h);
            // Least squares for (a, b) in off = a du + b dv.
            double e = Vec3d.Dot(du, du), f = Vec3d.Dot(du, dv), g = Vec3d.Dot(dv, dv), det = e * g - f * f;
            if (Math.Abs(det) < 1e-18 * Math.Max(1, e * g)) break;
            double ru = Vec3d.Dot(off, du), rv = Vec3d.Dot(off, dv);
            double a = (ru * g - rv * f) / det, b = (rv * e - ru * f) / det;
            double nu = u + a, nv = v + b;
            if (Vec3d.DistanceSquared(At(nu, nv), p) >= off.LengthSquared) break;   // no nearer: keep what there is
            u = nu; v = nv;
            if (Math.Abs(a) + Math.Abs(b) < 1e-12) break;
        }
        return new Vec2d(u, v);
    }
    public override double[] SingularVs => Basis.SingularVs;
    public override (double U0, double U1, double V0, double V1)? FullDomain => Basis.FullDomain;
    public override Vec2d ReduceToBase(double u, double v) => Basis.ReduceToBase(u, v);
    public override void GridLines(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs) => Basis.GridLines(u0, u1, v0, v1, defl, ang, us, vs);
    public override void FillFace(MeshFace f) { f.Kind = SurfaceKind.Offset; }
}

/// <summary>
/// (Rational) B-spline surface; control point P[i, j] has i along u and j along v. Directions whose first and last
/// rows of control points coincide are treated as periodic.
/// </summary>
internal sealed class BSplineSurface : Surface3
{
    public readonly SplineBasis BU, BV; public readonly Vec3d[,] P; public readonly double[,]? W;
    public readonly double U0, U1, V0, V1;
    private double[]? _seedU, _seedV; private Vec3d[,]? _seed; private readonly object _lock = new();
    private readonly double _scale;

    public BSplineSurface(SplineBasis bu, SplineBasis bv, Vec3d[,] p, double[,]? w, bool uClosed, bool vClosed)
    {
        BU = bu; BV = bv; P = p; W = w; Kind = SurfaceKind.BSpline;
        U0 = bu.Min; U1 = bu.Max; V0 = bv.Min; V1 = bv.Max;
        var bb = Box3d.Empty;
        foreach (var q in p) bb.Add(q);
        _scale = Math.Max(1e-9, bb.Diagonal);
        // closedness: trust geometry rather than flags (flags are often wrong)
        if (IsClosedAlong(true)) UPeriod = U1 - U0;
        if (IsClosedAlong(false)) VPeriod = V1 - V0;
    }

    private bool IsClosedAlong(bool inU)
    {
        int nu = P.GetLength(0), nv = P.GetLength(1);
        double tol = 1e-6 * _scale;
        if (inU) { for (int j = 0; j < nv; j++) if (Vec3d.Distance(P[0, j], P[nu - 1, j]) > tol) return false; return nu > 2; }
        for (int i = 0; i < nu; i++) if (Vec3d.Distance(P[i, 0], P[i, nv - 1]) > tol) return false;
        return nv > 2;
    }

    private static double Wrap(double x, double lo, double period)
    {
        double r = (x - lo) % period;
        if (r < 0) r += period;
        return lo + r;
    }

    public override Vec2d ReduceToBase(double u, double v)
    {
        if (UPeriod > 0) u = Wrap(u, U0, UPeriod); else u = MathX.Clamp(u, U0, U1);
        if (VPeriod > 0) v = Wrap(v, V0, VPeriod); else v = MathX.Clamp(v, V0, V1);
        return new Vec2d(u, v);
    }

    /// <summary>
    /// Point and partial derivatives dS/du, dS/dv (rational quotient rule, as for curves); u, v clamped.
    /// </summary>
    public void Eval(double u, double v, out Vec3d s, out Vec3d su, out Vec3d sv)
    {
        int p = BU.Degree, q = BV.Degree;
        u = MathX.Clamp(u, U0, U1); v = MathX.Clamp(v, V0, V1);
        int spanU = BU.FindSpan(u), spanV = BV.FindSpan(v);
        Span<double> Nu = stackalloc double[p + 1], dNu = stackalloc double[p + 1];
        Span<double> Nv = stackalloc double[q + 1], dNv = stackalloc double[q + 1];
        BU.BasisAndDeriv(spanU, u, Nu, dNu);
        BV.BasisAndDeriv(spanV, v, Nv, dNv);
        double x = 0, y = 0, z = 0, w = 0;
        double xu = 0, yu = 0, zu = 0, wu = 0, xv = 0, yv = 0, zv = 0, wv = 0;
        for (int a = 0; a <= p; a++)
        {
            int i = spanU - p + a;
            for (int b = 0; b <= q; b++)
            {
                int j = spanV - q + b;
                double wt = W == null ? 1.0 : W[i, j];
                var c = P[i, j];
                double n = Nu[a] * Nv[b] * wt, nu_ = dNu[a] * Nv[b] * wt, nv_ = Nu[a] * dNv[b] * wt;
                x += n * c.X; y += n * c.Y; z += n * c.Z; w += n;
                xu += nu_ * c.X; yu += nu_ * c.Y; zu += nu_ * c.Z; wu += nu_;
                xv += nv_ * c.X; yv += nv_ * c.Y; zv += nv_ * c.Z; wv += nv_;
            }
        }
        if (w == 0) w = 1e-300;
        s = new Vec3d(x / w, y / w, z / w);
        su = new Vec3d((xu - wu * s.X) / w, (yu - wu * s.Y) / w, (zu - wu * s.Z) / w);
        sv = new Vec3d((xv - wv * s.X) / w, (yv - wv * s.Y) / w, (zv - wv * s.Z) / w);
    }

    public override Vec3d At(double u, double v)
    {
        if (UPeriod > 0 && (u < U0 || u > U1)) u = Wrap(u, U0, UPeriod);
        if (VPeriod > 0 && (v < V0 || v > V1)) v = Wrap(v, V0, VPeriod);
        Eval(u, v, out var s, out _, out _);
        return s;
    }

    public override Vec3d NormalAt(double u, double v)
    {
        if (UPeriod > 0 && (u < U0 || u > U1)) u = Wrap(u, U0, UPeriod);
        if (VPeriod > 0 && (v < V0 || v > V1)) v = Wrap(v, V0, VPeriod);
        Eval(u, v, out _, out var su, out var sv);
        var n = Vec3d.Cross(su, sv);
        if (n.Length < 1e-12 * _scale * _scale)
        {
            // degenerate point: nudge towards the interior
            double du = (U1 - U0) * 1e-4, dv = (V1 - V0) * 1e-4;
            double uu = u <= (U0 + U1) * 0.5 ? u + du : u - du, vv = v <= (V0 + V1) * 0.5 ? v + dv : v - dv;
            Eval(uu, vv, out _, out su, out sv);
            n = Vec3d.Cross(su, sv);
            if (n.Length < 1e-14 * _scale * _scale) return Vec3d.Zero;
            // keep orientation consistent with nearby non-degenerate normals
        }
        return n.Normalized();
    }

    /// <summary>
    /// Grid of surface points (several per knot span, at most about 60 × 60) used to seed Inverse; built once, under a
    /// lock (double-checked), on first use.
    /// </summary>
    private void EnsureSeeds()
    {
        if (_seed != null) return;
        lock (_lock)
        {
            if (_seed != null) return;
            var ku = BU.DistinctKnots(); var kv = BV.DistinctKnots();
            var us = new List<double>(); var vs = new List<double>();
            int perU = Math.Max(3, BU.Degree + 1), perV = Math.Max(3, BV.Degree + 1);
            for (int i = 0; i + 1 < ku.Count; i++) for (int k = 0; k < perU; k++) us.Add(ku[i] + (ku[i + 1] - ku[i]) * k / perU);
            us.Add(ku[^1]);
            for (int i = 0; i + 1 < kv.Count; i++) for (int k = 0; k < perV; k++) vs.Add(kv[i] + (kv[i + 1] - kv[i]) * k / perV);
            vs.Add(kv[^1]);
            while (us.Count > 60) us = us.Where((_, i) => i % 2 == 0 || i == us.Count - 1).ToList();
            while (vs.Count > 60) vs = vs.Where((_, i) => i % 2 == 0 || i == vs.Count - 1).ToList();
            var g = new Vec3d[us.Count, vs.Count];
            for (int i = 0; i < us.Count; i++) for (int j = 0; j < vs.Count; j++) g[i, j] = At(us[i], vs[j]);
            _seedU = us.ToArray(); _seedV = vs.ToArray(); _seed = g;
        }
    }

    public override Vec2d Inverse(Vec3d p, double hu, double hv)
    {
        EnsureSeeds();
        // Start from the hint (the previous boundary point's parameters); unless that converges to within 1e-7 of the
        // surface size, also start from the nearest seed point and keep the better result.
        double tol2 = Math.Pow(1e-7 * _scale, 2);
        double u, v, err;
        if (!double.IsNaN(hu) && !double.IsNaN(hv))
        {
            var r = ReduceToBase(hu, hv);
            u = r.X; v = r.Y;
            err = Newton(p, ref u, ref v);
            if (err <= tol2) return new Vec2d(u, v);
        }
        else { u = 0; v = 0; err = double.MaxValue; }
        // grid seeding
        double bd = double.MaxValue; int bi = 0, bj = 0;
        var g = _seed!;
        for (int i = 0; i < _seedU!.Length; i++)
            for (int j = 0; j < _seedV!.Length; j++)
            {
                double d = Vec3d.DistanceSquared(g[i, j], p);
                if (d < bd) { bd = d; bi = i; bj = j; }
            }
        double u2 = _seedU[bi], v2 = _seedV![bj];
        double err2 = Newton(p, ref u2, ref v2);
        if (err2 < err) { u = u2; v = v2; err = err2; }
        return new Vec2d(u, v);
    }

    /// <summary>
    /// Closest point by Gauss-Newton on |S(u,v) - p|^2: solves the 2x2 normal equations [Su.Su Su.Sv; Su.Sv Sv.Sv] d =
    /// -[r.Su; r.Sv] (slightly damped, Levenberg-Marquardt style), halving the step until the distance does not grow,
    /// with the parameters clamped to the domain. Returns the squared distance reached.
    /// </summary>
    private double Newton(Vec3d p, ref double u, ref double v)
    {
        Eval(u, v, out var s, out var su, out var sv);
        double cur = Vec3d.DistanceSquared(s, p);
        for (int it = 0; it < 40; it++)
        {
            var r = s - p;
            double a = Vec3d.Dot(su, su), b = Vec3d.Dot(su, sv), c = Vec3d.Dot(sv, sv);
            double g1 = Vec3d.Dot(r, su), g2 = Vec3d.Dot(r, sv);
            double lam = 1e-9 * (a + c) + 1e-300;
            double det = (a + lam) * (c + lam) - b * b;
            if (Math.Abs(det) < 1e-300) break;
            double du = (-g1 * (c + lam) + g2 * b) / det;
            double dv = (-g2 * (a + lam) + g1 * b) / det;
            double step = 1.0; bool moved = false;
            for (int bt = 0; bt < 8; bt++)
            {
                double nu = MathX.Clamp(u + step * du, U0, U1), nv = MathX.Clamp(v + step * dv, V0, V1);
                Eval(nu, nv, out var s2, out var su2, out var sv2);
                double d2 = Vec3d.DistanceSquared(s2, p);
                if (d2 <= cur || bt == 7)
                {
                    moved = Math.Abs(nu - u) > 1e-15 * (U1 - U0) || Math.Abs(nv - v) > 1e-15 * (V1 - V0);
                    double change = Math.Abs(nu - u) / Math.Max(U1 - U0, 1e-300) + Math.Abs(nv - v) / Math.Max(V1 - V0, 1e-300);
                    u = nu; v = nv; s = s2; su = su2; sv = sv2; cur = d2;
                    if (change < 1e-13) return cur;
                    break;
                }
                step *= 0.5;
            }
            if (!moved) break;
            if (cur < 1e-26 * _scale * _scale) break;
        }
        return cur;
    }

    public override (double, double, double, double)? FullDomain => null;

    public override void GridLines(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs)
    {
        var ku = BU.DistinctKnots(); var kv = BV.DistinctKnots();
        int n0u = Math.Max(2, BU.Degree), n0v = Math.Max(2, BV.Degree);
        // iso-curves in u at several v, and in v at several u
        var uset = new SortedSet<double>(); var vset = new SortedSet<double>();
        void AddU(double t) { if (t > u0 + 1e-9 * (u1 - u0) && t < u1 - 1e-9 * (u1 - u0)) uset.Add(t); }
        void AddV(double t) { if (t > v0 + 1e-9 * (v1 - v0) && t < v1 - 1e-9 * (v1 - v0)) vset.Add(t); }
        // Adaptive samples along 4 iso-curves each way (per knot span) give the u and v lines; values closer than
        // 1/1000 of the range are merged.
        const int Iso = 4;
        for (int k = 0; k < Iso; k++)
        {
            double vf = v0 + (v1 - v0) * (k + 0.5) / Iso;
            double uf = u0 + (u1 - u0) * (k + 0.5) / Iso;
            // split on knot spans so that each span gets sampled
            var ub = new List<double> { u0 }; foreach (var kk in ku) if (kk > u0 + 1e-12 && kk < u1 - 1e-12) ub.Add(kk); ub.Add(u1);
            for (int i = 0; i + 1 < ub.Count; i++)
                foreach (var t in AdaptiveParams(x => At(x, vf), ub[i], ub[i + 1], n0u, defl, ang)) AddU(t);
            var vb = new List<double> { v0 }; foreach (var kk in kv) if (kk > v0 + 1e-12 && kk < v1 - 1e-12) vb.Add(kk); vb.Add(v1);
            for (int i = 0; i + 1 < vb.Count; i++)
                foreach (var t in AdaptiveParams(x => At(uf, x), vb[i], vb[i + 1], n0v, defl, ang)) AddV(t);
        }
        Merge(uset, (u1 - u0) * 1e-3, us); Merge(vset, (v1 - v0) * 1e-3, vs);
    }

    private static void Merge(SortedSet<double> set, double minGap, List<double> into)
    {
        double last = double.NegativeInfinity;
        foreach (var t in set) { if (t - last >= minGap) { into.Add(t); last = t; } }
    }

    public override void FillFace(MeshFace f) { f.Kind = SurfaceKind.BSpline; }
}
