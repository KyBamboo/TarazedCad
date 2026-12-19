using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// The surfaces of the exact kernel.
//
// Every surface is a formula S(u, v). Like the curves, the set is closed under any affine map: each surface stores
// plain vectors (not unit axes and radii), so mapping the vectors maps the surface and leaves every (u, v) where it
// was. A cylinder scaled unequally is still a "cylinder" here (an elliptic one); a sphere becomes an ellipsoid of the
// same class. Whether a surface is a true cylinder, cone, sphere or torus (round, with a straight axis) is worked out
// when the display mesh or an exchange format asks (Describe, TryRound).
//
// The natural normal of a surface is ∂S/∂u × ∂S/∂v. Which side of a face is outside the solid is the face's business
// (Face.Sense), not the surface's.

/// <summary>A surface in space, S(u, v).</summary>
public abstract class Surface
{
    /// <summary>Point and the two first derivatives.</summary>
    public abstract void Eval(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv);
    public virtual Vec3d At(double u, double v) { Eval(u, v, out var p, out _, out _); return p; }

    /// <summary>
    /// Unit natural normal ∂u × ∂v. At a point where that vanishes (a pole, a cone's tip) it is the limit from nearby:
    /// from the side of <paramref name="vToward"/> when given (the face's side: beyond a cone's tip the formula carries
    /// on into the mirror-image cone, whose normal points the other way).
    /// </summary>
    public virtual Vec3d Normal(double u, double v, double vToward = double.NaN)
    {
        Eval(u, v, out _, out var su, out var sv);
        var n = Vec3d.Cross(su, sv);
        double scale = su.Length * sv.Length;
        // On a lofted or spline surface one of the two directions may come to a stop at a single point without the
        // other doing so (a side line that stands still as the sections turn about its end). What is left of it
        // there is the fit's own error, a hundred-millionth of the other or less, and points anywhere: the limit
        // from nearby again. (Only there: a surface with a formula is exact however close to its pole or tip.)
        bool stopped = this is FreeSurface && Math.Min(su.Length, sv.Length) <= 1e-7 * Math.Max(su.Length, sv.Length);
        if (!stopped && n.Length > 1e-9 * scale && scale > 0) return n.Normalized();
        double first = double.IsNaN(vToward) || vToward >= v ? 1e-4 : -1e-4;
        // (From the nearest place, on the first side, at which the two directions stand well apart: on a fitted
        // surface they may stay all but parallel for some way from such a point, and their cross product is then
        // no better than the fit. A surface that ends, a lofted or spline one, is asked only within its own
        // range. Failing all that, from whichever place gives anything.)
        Vec3d any = Vec3d.Zero;
        foreach (double further in new[] { 1.0, 10, 100 })
            foreach (var dv in new[] { first * further, -first * further })
            {
                if (this is FreeSurface ends && (v + dv < ends.VFirst || v + dv > ends.VLast)) continue;
                Eval(u, v + dv, out _, out su, out sv);
                n = Vec3d.Cross(su, sv);
                if (!(n.Length > 1e-14)) continue;
                if (this is not FreeSurface) return n.Normalized();
                if (n.Length > 1e-3 * su.Length * sv.Length && Math.Min(su.Length, sv.Length) > 1e-7 * Math.Max(su.Length, sv.Length)) return n.Normalized();
                if (any == Vec3d.Zero) any = n.Normalized();
            }
        return any;
    }

    /// <summary>
    /// Point, first derivatives and second derivatives ∂²/∂u², ∂²/∂u∂v, ∂²/∂v²: how the surface bends, which a
    /// surface that lies a fixed distance off this one (<see cref="OffsetSurface"/>) needs for its own directions.
    /// Every surface with a formula gives them by formula; this is what is left for one that does not, the first
    /// derivatives differenced.
    /// </summary>
    public virtual void Eval2(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv)
    {
        Eval(u, v, out p, out su, out sv);
        double hu = 1e-5 * (1 + Math.Abs(u)), hv = 1e-5 * (1 + Math.Abs(v));
        Eval(u + hu, v, out _, out var a1, out var b1); Eval(u - hu, v, out _, out var a0, out var b0);
        Eval(u, v + hv, out _, out var c1, out var d1); Eval(u, v - hv, out _, out var c0, out var d0);
        suu = (a1 - a0) / (2 * hu); svv = (d1 - d0) / (2 * hv);
        suv = ((b1 - b0) / (2 * hu) + (c1 - c0) / (2 * hv)) * 0.5;
    }

    public abstract Surface Transformed(Mat4d m);

    /// <summary>
    /// The (u, v) of a point on the surface (of the nearest point of it, for a point a little off). Where a parameter
    /// is an angle it is the turn nearest to <paramref name="near"/>; where it is undefined (the longitude at a pole or
    /// tip) it is <paramref name="near"/>'s own.
    /// </summary>
    public abstract Vec2d Inverse(Vec3d p, Vec2d near);

    /// <summary>
    /// How far a point is from the surface, measured along the surface's natural normal at the point's (u, v): zero
    /// on the surface, of one sign on each side of it nearby. What "does this curve pass through the surface" is
    /// asked with.
    /// </summary>
    public double Offset(Vec3d p, Vec2d near)
    {
        var uv = Inverse(p, near);
        Eval(uv.X, uv.Y, out var q, out var su, out var sv);
        var n = Vec3d.Cross(su, sv);
        double len = n.Length;
        return len > 1e-300 ? Vec3d.Dot(p - q, n) / len : Vec3d.Distance(p, q);
    }

    /// <summary>
    /// The parameters at which a straight line meets the surface, where there is a formula for that (planes,
    /// cylinders, cones, spheres); null where there is none and the caller has to search. A line that only touches
    /// is reported as not meeting.
    /// </summary>
    public virtual List<double>? LineRoots(Line3 line) => null;
    /// <summary>
    /// For a surface a line meets where a quadratic says (a cylinder, a cone, a ball, round or squashed): the three
    /// numbers of A·t² + B·t + C = 0 for the line's parameter t, and what A is at most for a line of this direction
    /// (so that an A next to nothing can be told: the line runs along the surface). Null for any other surface.
    /// </summary>
    public virtual (double A, double B, double C, double Scale)? LineSquare(Line3 line) => null;
    /// <summary>
    /// For a surface a line meets where a polynomial says (a ring: of the fourth degree): the polynomial's numbers
    /// for the line's parameter t, the constant first. Null for any other surface.
    /// </summary>
    public virtual double[]? LinePolynomial(Line3 line) => null;

    /// <summary>
    /// Whether a line only touches a ball, asked of the line's point nearest the ball's middle: how far inside
    /// the ball that point is (<paramref name="value"/>, as a share of the ball's size squared; <paramref name="size"/>
    /// is the size of the terms it is the difference of), with a, b and c the line's polynomial counted from its
    /// start.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The curve round a thing is followed from line to line and closed off where the lines stop passing
    /// through, so this mark is how far apart the curve's two sides still are where it is closed. Three things
    /// bound it. The older measure (a millionth of a millionth of b² + 4ac) grows with the square of the way from
    /// the line's start: a shaft's line begun 10 mm below a ball of 0.2 mm stopped 0.00003 mm short, and the curve
    /// was declined. So it is capped, at a millionth of a millionth of the ball's own size (v122). The cap alone
    /// is too coarse for a line that starts close by: a pin of 1 mm lying across a ball of 100 mm was closed off
    /// 0.00014 mm apart and came out with an edge off its face (v122 had only the cap). So: the older measure
    /// where it is the finer, the cap where it is not.
    /// </para>
    /// <para>
    /// And never finer than the value can be known: under a thousand-million-millionth of its terms it is
    /// rounding.
    /// </para>
    /// <para>
    /// Cylinders and cones keep the older measure alone (<see cref="Quadratic"/>). The same change was made for
    /// them and taken out again (v123): in 600 placements of small pins and cones it changed nothing, and it
    /// broke the cut of a horn along the line where it touches its neighbour, which leans on the older
    /// measure's being wide where two round faces lie against each other. Their weakness for a line started
    /// far from a thin thing stands.
    /// </para>
    /// </remarks>
    protected static bool Touches(double a, double b, double c, double value, double size) =>
        Math.Abs(value) <= Math.Max(1e-15 * size, Math.Min(1e-12 * (b * b + Math.Abs(4 * a * c)) / (4 * Math.Abs(a)), 1e-12 * size));

    /// <summary>Real roots of a·t² + b·t + c = 0 for a line against a quadric; none when the line only touches.</summary>
    protected static List<double> Quadratic(double a, double b, double c)
    {
        var roots = new List<double>();
        double scale = Math.Abs(a) + Math.Abs(b) + Math.Abs(c);
        if (Math.Abs(a) <= 1e-14 * scale)
        {
            if (Math.Abs(b) > 1e-14 * scale) roots.Add(-c / b);
            return roots;
        }
        double disc = b * b - 4 * a * c;
        if (disc <= 1e-12 * (b * b + Math.Abs(4 * a * c))) return roots;
        // The numerically safe form: the larger root first, the other from the product of the roots.
        double q = -0.5 * (b + Math.Sign(b == 0 ? 1 : b) * Math.Sqrt(disc));
        roots.Add(q / a); roots.Add(c / q);
        roots.Sort();
        return roots;
    }

    /// <summary>The angle a shifted by whole turns to lie nearest to <paramref name="near"/>.</summary>
    protected static double Turn(double a, double near) => double.IsNaN(near) ? a : a + Math.Round((near - a) / MathX.TwoPi) * MathX.TwoPi;

    /// <summary>Evenly spaced values from a to b for starting a search.</summary>
    protected static List<double> Even(double a, double b, int n)
    {
        var l = new List<double>(n + 1);
        for (int i = 0; i <= n; i++) l.Add(i == n ? b : a + (b - a) * i / n);
        return l;
    }

    /// <summary>Period of u (2π for an angle), 0 when u does not wrap around.</summary>
    public virtual double UPeriod => 0;
    public virtual double VPeriod => 0;

    /// <summary>
    /// Interior grid values for the display mesh of the patch [u0, u1] × [v0, v1]: enough lines that facets stay within
    /// the deflection and the angle. A direction in which the surface is straight gets none.
    /// </summary>
    public abstract void Grid(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs);

    /// <summary>Kind and analytic hints for the display mesh. <paramref name="sense"/>: the face's outside is the natural normal's side.</summary>
    public abstract void Describe(MeshFace f, bool sense);

    /// <summary>Largest width in u over which the surface's formulas are smooth enough for one integration panel.</summary>
    public virtual double UPanel => Math.PI / 4;
    /// <summary>Values of u inside (a, b) where smoothness breaks (knots of a spline the surface is built on).</summary>
    public virtual IEnumerable<double> UBreaks(double a, double b) => Array.Empty<double>();
    /// <summary>Values of v inside (a, b) where smoothness breaks (knots of a spline surface in its other direction).</summary>
    public virtual IEnumerable<double> VBreaks(double a, double b) => Array.Empty<double>();

    protected static void Uniform(double lo, double hi, double step, List<double> list)
    {
        if (!(hi > lo) || !(step > 0)) return;
        int n = Math.Min(4000, (int)Math.Ceiling((hi - lo) / step - 1e-9));
        // A full turn in a multiple of four steps, like the circles that bound it (Geo.ArcPieces).
        if (Math.Abs(hi - lo - MathX.TwoPi) < 1e-9) n = (n + 3) / 4 * 4;
        for (int i = 1; i < n; i++) list.Add(lo + (hi - lo) * i / n);
    }

    /// <summary>True when the three vectors are mutually perpendicular and equally long (a similarity image of unit axes).</summary>
    protected static bool Round(Vec3d a, Vec3d b, Vec3d c, bool cAnyLength = false)
    {
        double la = a.Length, lb = b.Length, lc = c.Length;
        if (!(la > 0) || !(lb > 0) || !(lc > 0)) return false;
        const double e = 1e-9;
        if (Math.Abs(la - lb) > e * la) return false;
        if (!cAnyLength && Math.Abs(la - lc) > e * la) return false;
        return Math.Abs(Vec3d.Dot(a, b)) <= e * la * lb && Math.Abs(Vec3d.Dot(a, c)) <= e * la * lc && Math.Abs(Vec3d.Dot(b, c)) <= e * lb * lc;
    }
}

/// <summary>Plane O + u·X + v·Y.</summary>
public sealed class PlaneSurface : Surface
{
    public Vec3d O { get; }
    public Vec3d X { get; }
    public Vec3d Y { get; }
    public PlaneSurface(Vec3d o, Vec3d x, Vec3d y) { O = o; X = x; Y = y; }
    public PlaneSurface(Frame3d f) : this(f.Origin, f.XDir, f.YDir) { }
    public override void Eval(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv) { p = O + X * u + Y * v; su = X; sv = Y; }
    public override void Eval2(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv)
    { Eval(u, v, out p, out su, out sv); suu = suv = svv = Vec3d.Zero; }
    public override Surface Transformed(Mat4d m) => new PlaneSurface(m.TransformPoint(O), m.TransformVector(X), m.TransformVector(Y));
    public override Vec2d Inverse(Vec3d p, Vec2d near)
    {
        // Coordinates of p − O in the basis X, Y (which need not be perpendicular).
        var w = p - O;
        double xx = Vec3d.Dot(X, X), xy = Vec3d.Dot(X, Y), yy = Vec3d.Dot(Y, Y), a = Vec3d.Dot(w, X), b = Vec3d.Dot(w, Y), det = xx * yy - xy * xy;
        return new Vec2d((a * yy - b * xy) / det, (b * xx - a * xy) / det);
    }
    public override List<double>? LineRoots(Line3 line)
    {
        var n = Vec3d.Cross(X, Y);
        return line.PlaneRoots(n, Vec3d.Dot(n, O), double.NegativeInfinity, double.PositiveInfinity);
    }
    public override void Grid(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs) { }
    public override void Describe(MeshFace f, bool sense)
    {
        var n = Vec3d.Cross(X, Y).Normalized();
        f.Kind = SurfaceKind.Plane; f.Origin = O; f.Direction = sense ? n : -n;
    }
    public override double UPanel => double.PositiveInfinity;
}

/// <summary>Cylinder O + cos u·A + sin u·B + v·C. Round when A ⟂ B ⟂ C with |A| = |B| (the radius); C is one unit of v along the axis.</summary>
public sealed class CylinderSurface : Surface
{
    public Vec3d O { get; }
    public Vec3d A { get; }
    public Vec3d B { get; }
    public Vec3d C { get; }
    public CylinderSurface(Vec3d o, Vec3d a, Vec3d b, Vec3d c) { O = o; A = a; B = b; C = c; }
    public override void Eval(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv)
    {
        double c = Math.Cos(u), s = Math.Sin(u);
        p = O + A * c + B * s + C * v; su = B * c - A * s; sv = C;
    }
    public override void Eval2(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv)
    {
        double c = Math.Cos(u), s = Math.Sin(u);
        p = O + A * c + B * s + C * v; su = B * c - A * s; sv = C;
        suu = -(A * c + B * s); suv = svv = Vec3d.Zero;
    }
    public override Surface Transformed(Mat4d m) => new CylinderSurface(m.TransformPoint(O), m.TransformVector(A), m.TransformVector(B), m.TransformVector(C));
    private Mat4d? _toLocal;
    public override Vec2d Inverse(Vec3d p, Vec2d near)
    {
        // In the frame (O; A, B, C) the surface is the unit cylinder (cos u, sin u, v).
        var l = (_toLocal ??= Mat4d.FromBasis(O, A, B, C).Inverse()).TransformPoint(p);
        return new Vec2d(Turn(Math.Atan2(l.Y, l.X), near.X), l.Z);
    }
    public override List<double>? LineRoots(Line3 line)
    {
        // In the local frame the line p + t·d meets x² + y² = 1.
        var m = _toLocal ??= Mat4d.FromBasis(O, A, B, C).Inverse();
        Vec3d p = m.TransformPoint(line.P), d = m.TransformVector(line.D);
        return Quadratic(d.X * d.X + d.Y * d.Y, 2 * (p.X * d.X + p.Y * d.Y), p.X * p.X + p.Y * p.Y - 1);
    }
    public override (double A, double B, double C, double Scale)? LineSquare(Line3 line)
    {
        var m = _toLocal ??= Mat4d.FromBasis(O, A, B, C).Inverse();
        Vec3d p = m.TransformPoint(line.P), d = m.TransformVector(line.D);
        return (d.X * d.X + d.Y * d.Y, 2 * (p.X * d.X + p.Y * d.Y), p.X * p.X + p.Y * p.Y - 1, Vec3d.Dot(d, d));
    }
    public override double UPeriod => MathX.TwoPi;
    public override void Grid(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs) =>
        Uniform(u0, u1, Geo.AngleStep(Math.Max(A.Length, B.Length), defl, ang), us);
    /// <summary>True (with axis direction and radius) for a round cylinder.</summary>
    public bool TryRound(out Vec3d axis, out double radius)
    {
        axis = C.Normalized(); radius = A.Length;
        return Round(A, B, C, cAnyLength: true);
    }
    public override void Describe(MeshFace f, bool sense)
    {
        if (TryRound(out var axis, out var r)) { f.Kind = SurfaceKind.Cylinder; f.Origin = O; f.Direction = axis; f.Radius = r; }
        // Not round: an ellipse swept along C.
        else { f.Kind = SurfaceKind.Extrusion; f.Direction = C.Normalized(); }
    }
}

/// <summary>
/// Cone O + (R0 + v·DR)·(cos u·A + sin u·B) + v·C: the radius changes by DR per unit of v. Round when A, B are
/// perpendicular unit-length-alike vectors square to C. The tip is where R0 + v·DR = 0.
/// </summary>
public sealed class ConeSurface : Surface
{
    public Vec3d O { get; }
    public Vec3d A { get; }
    public Vec3d B { get; }
    public Vec3d C { get; }
    public double R0 { get; }
    public double DR { get; }
    public ConeSurface(Vec3d o, Vec3d a, Vec3d b, Vec3d c, double r0, double dr) { O = o; A = a; B = b; C = c; R0 = r0; DR = dr; }
    public override void Eval(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv)
    {
        double c = Math.Cos(u), s = Math.Sin(u), r = R0 + v * DR;
        var radial = A * c + B * s;
        p = O + radial * r + C * v; su = (B * c - A * s) * r; sv = radial * DR + C;
    }
    public override void Eval2(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv)
    {
        double c = Math.Cos(u), s = Math.Sin(u), r = R0 + v * DR;
        Vec3d radial = A * c + B * s, round = B * c - A * s;
        p = O + radial * r + C * v; su = round * r; sv = radial * DR + C;
        suu = radial * -r; suv = round * DR; svv = Vec3d.Zero;
    }
    public override Surface Transformed(Mat4d m) => new ConeSurface(m.TransformPoint(O), m.TransformVector(A), m.TransformVector(B), m.TransformVector(C), R0, DR);
    private Mat4d? _toLocal;
    public override Vec2d Inverse(Vec3d p, Vec2d near)
    {
        // Local: ((R0 + v·DR)·cos u, (R0 + v·DR)·sin u, v). Past the tip the radius factor is negative and the point
        // lies on the far side of the axis from where u points.
        var l = (_toLocal ??= Mat4d.FromBasis(O, A, B, C).Inverse()).TransformPoint(p);
        double r = R0 + l.Z * DR, rho = Math.Sqrt(l.X * l.X + l.Y * l.Y);
        if (rho <= 1e-12 * Math.Max(1, Math.Abs(R0))) return new Vec2d(near.X, l.Z);
        return new Vec2d(Turn(r >= 0 ? Math.Atan2(l.Y, l.X) : Math.Atan2(-l.Y, -l.X), near.X), l.Z);
    }
    public override List<double>? LineRoots(Line3 line)
    {
        // Locally: x² + y² = (R0 + DR·z)².
        var m = _toLocal ??= Mat4d.FromBasis(O, A, B, C).Inverse();
        Vec3d p = m.TransformPoint(line.P), d = m.TransformVector(line.D);
        double r = R0 + DR * p.Z, dr = DR * d.Z;
        return Quadratic(d.X * d.X + d.Y * d.Y - dr * dr, 2 * (p.X * d.X + p.Y * d.Y - r * dr), p.X * p.X + p.Y * p.Y - r * r);
    }
    public override (double A, double B, double C, double Scale)? LineSquare(Line3 line)
    {
        var m = _toLocal ??= Mat4d.FromBasis(O, A, B, C).Inverse();
        Vec3d p = m.TransformPoint(line.P), d = m.TransformVector(line.D);
        double r = R0 + DR * p.Z, dr = DR * d.Z;
        return (d.X * d.X + d.Y * d.Y - dr * dr, 2 * (p.X * d.X + p.Y * d.Y - r * dr), p.X * p.X + p.Y * p.Y - r * r, d.X * d.X + d.Y * d.Y + dr * dr);
    }
    public override double UPeriod => MathX.TwoPi;
    public override void Grid(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs)
    {
        double r = Math.Max(Math.Abs(R0 + v0 * DR), Math.Abs(R0 + v1 * DR)) * Math.Max(A.Length, B.Length);
        Uniform(u0, u1, Geo.AngleStep(r, defl, ang), us);
    }
    public bool TryRound(out Vec3d axis) { axis = C.Normalized(); return Round(A, B, C, cAnyLength: true); }
    public override void Describe(MeshFace f, bool sense)
    {
        if (TryRound(out var axis)) { f.Kind = SurfaceKind.Cone; f.Origin = O; f.Direction = axis; f.Radius = Math.Abs(R0) * A.Length; }
        else f.Kind = SurfaceKind.Other;
    }
}

/// <summary>
/// Sphere O + cos v·(cos u·A + sin u·B) + sin v·C, u the longitude and v the latitude (−π/2 … π/2, the poles). Round
/// when A, B, C are perpendicular and equally long (the radius); an ellipsoid otherwise.
/// </summary>
public sealed class SphereSurface : Surface
{
    public Vec3d O { get; }
    public Vec3d A { get; }
    public Vec3d B { get; }
    public Vec3d C { get; }
    public SphereSurface(Vec3d o, Vec3d a, Vec3d b, Vec3d c) { O = o; A = a; B = b; C = c; }
    public override void Eval(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv)
    {
        double cu = Math.Cos(u), s = Math.Sin(u), cv = Math.Cos(v), svn = Math.Sin(v);
        var radial = A * cu + B * s;
        p = O + radial * cv + C * svn; su = (B * cu - A * s) * cv; sv = C * cv - radial * svn;
    }
    public override void Eval2(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv)
    {
        double cu = Math.Cos(u), s = Math.Sin(u), cv = Math.Cos(v), svn = Math.Sin(v);
        Vec3d radial = A * cu + B * s, round = B * cu - A * s;
        p = O + radial * cv + C * svn; su = round * cv; sv = C * cv - radial * svn;
        suu = radial * -cv; suv = round * -svn; svv = -(radial * cv + C * svn);
    }
    public override Surface Transformed(Mat4d m) => new SphereSurface(m.TransformPoint(O), m.TransformVector(A), m.TransformVector(B), m.TransformVector(C));
    private Mat4d? _toLocal;
    public override Vec2d Inverse(Vec3d p, Vec2d near)
    {
        // Local: the unit sphere. At a pole every longitude is right, so near's is kept.
        var l = (_toLocal ??= Mat4d.FromBasis(O, A, B, C).Inverse()).TransformPoint(p);
        double rho = Math.Sqrt(l.X * l.X + l.Y * l.Y);
        return new Vec2d(rho <= 1e-12 ? near.X : Turn(Math.Atan2(l.Y, l.X), near.X), Math.Atan2(l.Z, rho));
    }
    public override List<double>? LineRoots(Line3 line)
    {
        var m = _toLocal ??= Mat4d.FromBasis(O, A, B, C).Inverse();
        Vec3d p = m.TransformPoint(line.P), d = m.TransformVector(line.D);
        // Counted from the point of the line nearest the ball's middle, not from where the line happens to start:
        // the two crossings are then that point, give or take one square root, and whether the line passes
        // through the ball or only touches it does not turn on how far off the line was started. (Counted from the
        // start, a line begun 10 mm below a ball of 0.2 mm was taken to miss it wherever its two crossings were
        // less than 0.00003 mm apart: a hundred times the tolerance two such bodies are combined to, and the curve
        // round the ball, followed from line to line, was closed off with its two sides still that far apart.)
        double a = Vec3d.Dot(d, d);
        var roots = new List<double>();
        if (!(a > 0)) return roots;
        double nearest = -Vec3d.Dot(p, d) / a;
        var at = p + d * nearest;
        double inside = 1 - Vec3d.Dot(at, at);
        if (inside <= 0 || Touches(a, 2 * Vec3d.Dot(p, d), Vec3d.Dot(p, p) - 1, inside, 1 + Vec3d.Dot(at, at))) return roots;
        double half = Math.Sqrt(inside / a);
        roots.Add(nearest - half); roots.Add(nearest + half);
        return roots;
    }
    public override (double A, double B, double C, double Scale)? LineSquare(Line3 line)
    {
        var m = _toLocal ??= Mat4d.FromBasis(O, A, B, C).Inverse();
        Vec3d p = m.TransformPoint(line.P), d = m.TransformVector(line.D);
        return (Vec3d.Dot(d, d), 2 * Vec3d.Dot(p, d), Vec3d.Dot(p, p) - 1, Vec3d.Dot(d, d));
    }
    public override double UPeriod => MathX.TwoPi;
    public override void Grid(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs)
    {
        double step = Geo.AngleStep(Math.Max(A.Length, Math.Max(B.Length, C.Length)), defl, ang);
        Uniform(u0, u1, step, us); Uniform(v0, v1, step, vs);
    }
    public bool TryRound(out double radius) { radius = A.Length; return Round(A, B, C); }
    public override void Describe(MeshFace f, bool sense)
    {
        if (TryRound(out var r)) { f.Kind = SurfaceKind.Sphere; f.Origin = O; f.Direction = C.Normalized(); f.Radius = r; }
        else f.Kind = SurfaceKind.Other;
    }
}

/// <summary>
/// Torus O + (R + r·cos v)·(cos u·A + sin u·B) + r·sin v·C: R the distance of the tube's centre from the axis, r the
/// tube radius, u round the axis, v round the tube. Round when A, B, C are perpendicular and equally long.
/// </summary>
public sealed class TorusSurface : Surface
{
    public Vec3d O { get; }
    public Vec3d A { get; }
    public Vec3d B { get; }
    public Vec3d C { get; }
    public double R { get; }
    public double Rt { get; }
    public TorusSurface(Vec3d o, Vec3d a, Vec3d b, Vec3d c, double major, double minor) { O = o; A = a; B = b; C = c; R = major; Rt = minor; }
    private Mat4d? _local;
    public override double[]? LinePolynomial(Line3 line)
    {
        // In the frame (O; A, B, C) the ring is (x² + y² + z² + R² − Rt²)² = 4·R²·(x² + y²).
        var m = _local ??= Mat4d.FromBasis(O, A, B, C).Inverse();
        Vec3d p = m.TransformPoint(line.P), d = m.TransformVector(line.D);
        double a = Vec3d.Dot(d, d), b = 2 * Vec3d.Dot(p, d), c = Vec3d.Dot(p, p) + R * R - Rt * Rt, four = 4 * R * R;
        return new[]
        {
            c * c - four * (p.X * p.X + p.Y * p.Y),
            2 * b * c - 2 * four * (p.X * d.X + p.Y * d.Y),
            b * b + 2 * a * c - four * (d.X * d.X + d.Y * d.Y),
            2 * a * b,
            a * a,
        };
    }
    public override void Eval(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv)
    {
        double cu = Math.Cos(u), s = Math.Sin(u), cv = Math.Cos(v), svn = Math.Sin(v), rho = R + Rt * cv;
        var radial = A * cu + B * s;
        p = O + radial * rho + C * (Rt * svn); su = (B * cu - A * s) * rho; sv = radial * (-Rt * svn) + C * (Rt * cv);
    }
    public override void Eval2(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv)
    {
        double cu = Math.Cos(u), s = Math.Sin(u), cv = Math.Cos(v), svn = Math.Sin(v), rho = R + Rt * cv;
        Vec3d radial = A * cu + B * s, round = B * cu - A * s;
        p = O + radial * rho + C * (Rt * svn); su = round * rho; sv = radial * (-Rt * svn) + C * (Rt * cv);
        suu = radial * -rho; suv = round * (-Rt * svn); svv = radial * (-Rt * cv) - C * (Rt * svn);
    }
    public override Surface Transformed(Mat4d m) => new TorusSurface(m.TransformPoint(O), m.TransformVector(A), m.TransformVector(B), m.TransformVector(C), R, Rt);
    private Mat4d? _toLocal;
    public override Vec2d Inverse(Vec3d p, Vec2d near)
    {
        // Local: ((R + r·cos v)·cos u, (R + r·cos v)·sin u, r·sin v). A point at distance rho from the axis has the
        // factor R + r·cos v equal to +rho (u towards the point) or −rho (u away from it). On a ring torus only one
        // of the two is possible; where the tube reaches past the axis both occur, on different parts of the surface.
        var l = (_toLocal ??= Mat4d.FromBasis(O, A, B, C).Inverse()).TransformPoint(p);
        double rho = Math.Sqrt(l.X * l.X + l.Y * l.Y), sv = l.Z / Rt;
        double cPlus = (rho - R) / Rt, cMinus = (-rho - R) / Rt;
        double ePlus = Math.Abs(Math.Sqrt(cPlus * cPlus + sv * sv) - 1), eMinus = Math.Abs(Math.Sqrt(cMinus * cMinus + sv * sv) - 1);
        double vPlus = Turn(Math.Atan2(sv, cPlus), near.Y), vMinus = Turn(Math.Atan2(sv, cMinus), near.Y);
        // Both fit only on the axis itself, where the two parts meet: there the one nearer to "near" is meant.
        bool plus = Math.Abs(ePlus - eMinus) > 1e-9 ? ePlus < eMinus : Math.Abs(vPlus - near.Y) <= Math.Abs(vMinus - near.Y);
        if (rho <= 1e-12 * (Math.Abs(R) + Math.Abs(Rt))) return new Vec2d(near.X, plus ? vPlus : vMinus);
        return new Vec2d(Turn(plus ? Math.Atan2(l.Y, l.X) : Math.Atan2(-l.Y, -l.X), near.X), plus ? vPlus : vMinus);
    }
    public override double UPeriod => MathX.TwoPi;
    public override double VPeriod => MathX.TwoPi;
    public override void Grid(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs)
    {
        double scale = Math.Max(A.Length, Math.Max(B.Length, C.Length));
        Uniform(u0, u1, Geo.AngleStep((Math.Abs(R) + Rt) * scale, defl, ang), us);
        Uniform(v0, v1, Geo.AngleStep(Rt * scale, defl, ang), vs);
    }
    public bool TryRound(out double scale) { scale = A.Length; return Round(A, B, C); }
    public override void Describe(MeshFace f, bool sense)
    {
        if (TryRound(out var s)) { f.Kind = SurfaceKind.Torus; f.Origin = O; f.Direction = C.Normalized(); f.Radius = R * s; }
        else f.Kind = SurfaceKind.Other;
    }
}

/// <summary>
/// Surface of revolution: the curve Gen(v), given in a local frame whose Z is the axis, turned by the angle u about
/// that axis and then placed by <see cref="Local"/> (any affine map). For profiles that are not lines or circle arcs.
/// </summary>
public sealed class RevolutionSurface : Surface
{
    public Mat4d Local { get; }
    public Curve3 Gen { get; }
    public RevolutionSurface(Mat4d local, Curve3 gen) { Local = local; Gen = gen; }
    public override void Eval(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv)
    {
        var g = Gen.At(v); var d = Gen.Deriv(v);
        double c = Math.Cos(u), s = Math.Sin(u);
        var r = new Vec3d(g.X * c - g.Y * s, g.X * s + g.Y * c, g.Z);
        p = Local.TransformPoint(r);
        su = Local.TransformVector(new Vec3d(-r.Y, r.X, 0));
        sv = Local.TransformVector(new Vec3d(d.X * c - d.Y * s, d.X * s + d.Y * c, d.Z));
    }
    public override void Eval2(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv)
    {
        var g = Gen.At(v); var d = Gen.Deriv(v); var d2 = Gen.Deriv2(v);
        double c = Math.Cos(u), s = Math.Sin(u);
        // The generating curve's point, direction and bend, each turned by u about Z.
        Vec3d r = new(g.X * c - g.Y * s, g.X * s + g.Y * c, g.Z), rd = new(d.X * c - d.Y * s, d.X * s + d.Y * c, d.Z), rdd = new(d2.X * c - d2.Y * s, d2.X * s + d2.Y * c, d2.Z);
        p = Local.TransformPoint(r);
        su = Local.TransformVector(new Vec3d(-r.Y, r.X, 0)); sv = Local.TransformVector(rd);
        suu = Local.TransformVector(new Vec3d(-r.X, -r.Y, 0)); suv = Local.TransformVector(new Vec3d(-rd.Y, rd.X, 0)); svv = Local.TransformVector(rdd);
    }
    public override Surface Transformed(Mat4d m) => new RevolutionSurface(m * Local, Gen);
    private Mat4d? _toLocal;
    public override Vec2d Inverse(Vec3d p, Vec2d near)
    {
        // Locally the point is at distance rho from the Z axis and height z; v is where the generating curve comes
        // nearest to that (distance, height), u the angle from the curve's point there round to the point.
        var l = (_toLocal ??= Local.Inverse()).TransformPoint(p);
        double rho = Math.Sqrt(l.X * l.X + l.Y * l.Y), z = l.Z;
        // A generating ellipse that crosses the axis (a whole ellipse about its own axis: a turned oval) puts every
        // point of the surface on it twice, at (u, v) and half a turn round on the ellipse's other half, with the
        // natural normal pointing the opposite way there. A point of the surface is as near the one as the other,
        // and which of them is meant is told by the caller's v: the half of the ellipse that v is on, the side of
        // the axis it has there. Distance from the axis is then counted with its sign, and the other half is
        // further off. (Which side of the surface a nearby point lies on is asked with the normal, and came out by
        // turns one way and the other between neighbouring points of a net.)
        double side = 0;
        if (Gen is Ellipse3 oval && !double.IsNaN(near.Y) && Math.Abs(oval.O.Y) + Math.Abs(oval.A.Y) + Math.Abs(oval.B.Y) <= 1e-12 * (oval.A.Length + oval.B.Length))
        {
            double x = Gen.At(near.Y).X;
            if (Math.Abs(x) > 1e-9 * (oval.A.Length + oval.B.Length)) side = Math.Sign(x);
        }
        double Radius(Vec3d g) => side != 0 ? side * g.X : Math.Sqrt(g.X * g.X + g.Y * g.Y);
        double F(double t) { var g = Gen.At(t); double dr = Radius(g) - rho, dz = g.Z - z; return dr * dr + dz * dz; }
        double DF(double t)
        {
            var g = Gen.At(t); var d = Gen.Deriv(t);
            double r = Radius(g);
            return 2 * (r - rho) * (side != 0 ? side * d.X : r > 1e-300 ? (g.X * d.X + g.Y * d.Y) / r : 0) + 2 * (g.Z - z) * d.Z;
        }
        double v = Gen switch
        {
            // A straight generating line in the XZ half-plane: the foot of the perpendicular.
            Line3 g when Math.Abs(g.P.Y) <= 1e-12 * (1 + Math.Abs(g.P.X)) && Math.Abs(g.D.Y) <= 1e-12 * g.D.Length =>
                (((g.P.X + g.D.X * (double.IsNaN(near.Y) ? 0 : near.Y) < 0 ? -rho : rho) - g.P.X) * g.D.X + (z - g.P.Z) * g.D.Z) / (g.D.X * g.D.X + g.D.Z * g.D.Z),
            Line3 => Geo.Closest(Even(near.Y - 1e3, near.Y + 1e3, 2000), F, DF),
            // (A spline is looked along a tenth past each of its ends as well, where it carries on as its last
            // piece does: a point just off the end of the surface is then found just off the end, as it is on a
            // surface turned from a line or an arc, and not at the end itself with a gap to it. One who follows a
            // curve across the surface to its edge has to step a little over the edge to know it is there.)
            BSpline3 b => Geo.Closest(Even(b.First - 0.1 * (b.Last - b.First), b.Last + 0.1 * (b.Last - b.First), 20 * b.Poles.Length), F, DF),
            _ => Geo.Closest(Even(near.Y - Math.PI, near.Y + Math.PI, 96), F, DF),
        };
        var at = Gen.At(v);
        bool onAxis = rho <= 1e-12 * (1 + Math.Abs(z)) || at.X * at.X + at.Y * at.Y <= 1e-24;
        return new Vec2d(onAxis ? near.X : Turn(Math.Atan2(l.Y, l.X) - Math.Atan2(at.Y, at.X), near.X), v);
    }
    public override double UPeriod => MathX.TwoPi;
    public override void Grid(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs)
    {
        double scale = Math.Max(Local.TransformVector(Vec3d.UnitX).Length, Local.TransformVector(Vec3d.UnitY).Length);
        var ts = Gen.Sample(v0, v1, defl / Math.Max(scale, 1e-12), ang);
        double rmax = 0;
        foreach (var t in ts) { var g = Gen.At(t); rmax = Math.Max(rmax, Math.Sqrt(g.X * g.X + g.Y * g.Y)); }
        Uniform(u0, u1, Geo.AngleStep(rmax * scale, defl, ang), us);
        for (int i = 1; i + 1 < ts.Count; i++) vs.Add(ts[i]);
    }
    public override void Describe(MeshFace f, bool sense)
    {
        // Squashed or sheared it no longer has an axis it is round about.
        Vec3d x = Local.TransformVector(Vec3d.UnitX), y = Local.TransformVector(Vec3d.UnitY), z = Local.TransformVector(Vec3d.UnitZ);
        if (!Round(x, y, z)) { f.Kind = SurfaceKind.Other; return; }
        f.Kind = SurfaceKind.Revolution; f.Origin = Local.TransformPoint(Vec3d.Zero); f.Direction = z.Normalized();
    }
}

/// <summary>Surface of extrusion Basis(u) + v·D: a curve swept straight along D (the side of an extruded spline or ellipse).</summary>
public sealed class ExtrusionSurface : Surface
{
    public Curve3 Basis { get; }
    public Vec3d D { get; }
    public ExtrusionSurface(Curve3 basis, Vec3d d) { Basis = basis; D = d; }
    public override void Eval(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv) { p = Basis.At(u) + D * v; su = Basis.Deriv(u); sv = D; }
    public override void Eval2(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv)
    { p = Basis.At(u) + D * v; su = Basis.Deriv(u); sv = D; suu = Basis.Deriv2(u); suv = svv = Vec3d.Zero; }
    public override Surface Transformed(Mat4d m) => new ExtrusionSurface(Basis.Transformed(m), m.TransformVector(D));
    public override Vec2d Inverse(Vec3d p, Vec2d near)
    {
        // u is where the basis curve comes nearest to the line through p along D; v how far along D p is from there.
        double dd = D.LengthSquared;
        Vec3d Off(double t) { var w = p - Basis.At(t); return w - D * (Vec3d.Dot(w, D) / dd); }
        double F(double t) => Off(t).LengthSquared;
        double DF(double t) => -2 * Vec3d.Dot(Off(t), Basis.Deriv(t));
        // A point that lies on the surface, asked for with a good idea of where (the usual question: an edge's trace
        // across a face is followed point by point, each from the one before), is found from there by Newton's
        // method in a few steps. The search over the whole curve below costs a hundred times that, and is kept for
        // points that are off the surface or come without a hint (where the nearest of several places has to be found).
        if (Basis is BSpline3 spline && !double.IsNaN(near.X))
        {
            double range = spline.Last - spline.First, t = Math.Clamp(near.X, spline.First, spline.Last);
            for (int it = 0; it < 12; it++)
            {
                Vec3d off = Off(t), d1 = Basis.Deriv(t), d2 = Basis.Deriv2(t);
                // (The slope of DF: twice (|d1|² − off·d2), d1 and d2 taken square to D.)
                Vec3d flat1 = d1 - D * (Vec3d.Dot(d1, D) / dd), flat2 = d2 - D * (Vec3d.Dot(d2, D) / dd);
                double slope = Vec3d.Dot(flat1, flat1) - Vec3d.Dot(off, flat2);
                if (!(slope > 0)) break;
                double step = Vec3d.Dot(off, flat1) / slope;
                t += step;
                if (!(t >= spline.First && t <= spline.Last)) break;
                if (Math.Abs(step) > 1e-15 * (1 + Math.Abs(t)) + 1e-16 * range) continue;
                if (Off(t).Length <= 1e-7 * (1 + (p - Basis.At(t)).Length))
                {
                    // (Right at the end of a spline that closes on itself: see below.)
                    if (t - spline.First <= 1e-9 * range || spline.Last - t <= 1e-9 * range) break;
                    return new Vec2d(t, Vec3d.Dot(p - Basis.At(t), D) / dd);
                }
                break;
            }
        }
        double u = Basis switch
        {
            BSpline3 b => Geo.Closest(Even(b.First, b.Last, 16 * b.Poles.Length), F, DF, ring: b.ComesRound),
            Ellipse3 => Geo.Closest(Even(near.X - Math.PI, near.X + Math.PI, 96), F, DF),
            _ => Geo.Closest(Even(near.X - 1e3, near.X + 1e3, 2000), F, DF),
        };
        // A spline that closes on itself has its first point and its last at one place: a point there is given the
        // end the hint is nearer to. (A cut that comes up to the seam from the far side would otherwise have its
        // trace jump back across the whole face at its last point.)
        if (Basis is BSpline3 { ComesRound: true } ring && !double.IsNaN(near.X))
        {
            double range = ring.Last - ring.First;
            if (u - ring.First <= 1e-9 * range || ring.Last - u <= 1e-9 * range) u = near.X - ring.First > 0.5 * range ? ring.Last : ring.First;
        }
        return new Vec2d(u, Vec3d.Dot(p - Basis.At(u), D) / dd);
    }
    public override void Grid(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs)
    {
        var ts = Basis.Sample(u0, u1, defl, ang);
        for (int i = 1; i + 1 < ts.Count; i++) us.Add(ts[i]);
    }
    public override void Describe(MeshFace f, bool sense) { f.Kind = SurfaceKind.Extrusion; f.Direction = D.Normalized(); }
    public override double UPanel => Basis is Line3 ? double.PositiveInfinity : Basis is BSpline3 ? double.PositiveInfinity : Math.PI / 4;
    public override IEnumerable<double> UBreaks(double a, double b) => Basis.Breaks(a, b);
}
