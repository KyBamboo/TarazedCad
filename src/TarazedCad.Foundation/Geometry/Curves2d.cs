using System.Text.Json.Serialization;
using TarazedCad.Mathematics;

namespace TarazedCad.Geometry;

/// <summary>
/// Bounded planar curve segment. Parameter t runs 0..1 from <see cref="Start"/> to <see cref="End"/>.
/// These are the exchange types between the sketcher, the kernels and the renderer.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$t")]
[JsonDerivedType(typeof(LineSeg2d), "line")]
[JsonDerivedType(typeof(ArcSeg2d), "arc")]
[JsonDerivedType(typeof(CircleSeg2d), "circle")]
[JsonDerivedType(typeof(EllipseSeg2d), "ellipse")]
[JsonDerivedType(typeof(SplineSeg2d), "spline")]
public abstract class Curve2d
{
    [JsonIgnore] public abstract Vec2d Start { get; }
    [JsonIgnore] public abstract Vec2d End { get; }
    /// <summary>True for curves that close on themselves (full circle/ellipse, periodic spline).</summary>
    [JsonIgnore] public virtual bool IsClosed => false;
    public abstract Vec2d PointAt(double t);
    /// <summary>Derivative with respect to t (not unit length).</summary>
    public abstract Vec2d DerivativeAt(double t);
    public Vec2d TangentAt(double t) => DerivativeAt(t).Normalized();
    /// <summary>Same geometry traversed the other way (Start and End swapped).</summary>
    public abstract Curve2d Reversed();
    /// <summary>Applies a 2D point map. Subclasses assume the map is affine (move, rotate, scale, mirror).</summary>
    public abstract Curve2d Transformed(Func<Vec2d, Vec2d> map);
    // Default length: sum of a 0.001 mm chord-tolerance polyline. Line, arc and circle override with exact formulas.
    [JsonIgnore] public virtual double Length { get { var p = Polyline(0.001); double l = 0; for (int i = 1; i < p.Count; i++) l += Vec2d.Distance(p[i - 1], p[i]); return l; } }

    public virtual Box2d Bounds()
    {
        var b = Box2d.Empty;
        foreach (var p in Polyline(0.001)) b.Add(p);
        return b;
    }

    /// <summary>
    /// Tessellates to a polyline including both end points. <paramref name="chordTol"/> is the max
    /// deviation from the true curve in model units.
    /// </summary>
    public abstract List<Vec2d> Polyline(double chordTol);

    /// <summary>Number of segments needed for an arc of given radius and sweep under a chord tolerance.</summary>
    public static int ArcSegments(double radius, double sweep, double chordTol, int min = 2, int max = 512)
    {
        if (radius <= 0) return min;
        // A chord spanning angle θ sits r·(1 − cos(θ/2)) inside the arc at its middle (the sagitta), so the largest
        // step that keeps that gap within chordTol is θ = 2·acos(1 − chordTol / r). The tolerance is floored at
        // r·1e-6 so a tiny tolerance on a large radius does not ask acos for an angle near the limit of precision.
        chordTol = Math.Max(chordTol, radius * 1e-6);
        var maxStep = 2 * Math.Acos(Math.Max(-1, 1 - chordTol / radius));
        if (!(maxStep > 1e-6)) maxStep = 1e-6;
        // Never coarser than 15 degrees so small features still look round.
        maxStep = Math.Min(maxStep, MathX.Rad(15));
        return Math.Clamp((int)Math.Ceiling(Math.Abs(sweep) / maxStep), min, max);
    }
}

/// <summary>Straight segment from A (t = 0) to B (t = 1).</summary>
public sealed class LineSeg2d : Curve2d
{
    public Vec2d A { get; }
    public Vec2d B { get; }
    [JsonConstructor] public LineSeg2d(Vec2d a, Vec2d b) { A = a; B = b; }
    public override Vec2d Start => A;
    public override Vec2d End => B;
    public override Vec2d PointAt(double t) => Vec2d.Lerp(A, B, t);
    public override Vec2d DerivativeAt(double t) => B - A;
    public override Curve2d Reversed() => new LineSeg2d(B, A);
    public override Curve2d Transformed(Func<Vec2d, Vec2d> map) => new LineSeg2d(map(A), map(B));
    public override double Length => Vec2d.Distance(A, B);
    public override Box2d Bounds() { var b = Box2d.Empty; b.Add(A); b.Add(B); return b; }
    public override List<Vec2d> Polyline(double chordTol) => new() { A, B };
    public override string ToString() => $"Line{A}->{B}";
}

/// <summary>Circular arc: centre, radius, start angle and signed sweep (positive = counter-clockwise).</summary>
public sealed class ArcSeg2d : Curve2d
{
    public Vec2d Center { get; }
    public double Radius { get; }
    /// <summary>Radians, measured counter-clockwise from +X.</summary>
    public double StartAngle { get; }
    /// <summary>Signed radians; negative runs clockwise. |Sweep| may reach 2π.</summary>
    public double Sweep { get; }
    [JsonConstructor] public ArcSeg2d(Vec2d center, double radius, double startAngle, double sweep) { Center = center; Radius = radius; StartAngle = startAngle; Sweep = sweep; }

    /// <summary>Arc from start to end around centre, going counter-clockwise if <paramref name="ccw"/>.</summary>
    public static ArcSeg2d FromCenterStartEnd(Vec2d center, Vec2d start, Vec2d end, bool ccw)
    {
        var a0 = (start - center).Angle; var a1 = (end - center).Angle;
        // CCW sweep in [0, 2π); coincident start and end means a full turn rather than a zero-length arc.
        var sweep = MathX.WrapAngle(a1 - a0);
        if (sweep < 1e-12) sweep = MathX.TwoPi;
        // The clockwise arc between the same two points is the complement: sweep − 2π (a negative number).
        if (!ccw) sweep -= MathX.TwoPi;
        return new ArcSeg2d(center, Vec2d.Distance(center, start), a0, sweep);
    }

    /// <summary>Arc through three points (start, any interior point, end). Returns null if collinear.</summary>
    public static ArcSeg2d? FromThreePoints(Vec2d p0, Vec2d p1, Vec2d p2)
    {
        // Circumcentre by the closed-form determinant formula; d is four times the signed triangle area, so it
        // vanishes for collinear points.
        var d = 2 * (p0.X * (p1.Y - p2.Y) + p1.X * (p2.Y - p0.Y) + p2.X * (p0.Y - p1.Y));
        if (Math.Abs(d) < 1e-14) return null;
        var s0 = p0.LengthSquared; var s1 = p1.LengthSquared; var s2 = p2.LengthSquared;
        var c = new Vec2d((s0 * (p1.Y - p2.Y) + s1 * (p2.Y - p0.Y) + s2 * (p0.Y - p1.Y)) / d,
                          (s0 * (p2.X - p1.X) + s1 * (p0.X - p2.X) + s2 * (p1.X - p0.X)) / d);
        // Turning left at p1 means the arc through p0 → p1 → p2 runs counter-clockwise.
        var ccw = Vec2d.Cross(p1 - p0, p2 - p1) > 0;
        return FromCenterStartEnd(c, p0, p2, ccw);
    }

    public double EndAngle => StartAngle + Sweep;
    public override Vec2d Start => Center + Vec2d.FromAngle(StartAngle, Radius);
    public override Vec2d End => Center + Vec2d.FromAngle(StartAngle + Sweep, Radius);
    public override Vec2d PointAt(double t) => Center + Vec2d.FromAngle(StartAngle + Sweep * t, Radius);
    public override Vec2d DerivativeAt(double t) => Vec2d.FromAngle(StartAngle + Sweep * t, Radius).Perp() * Sweep;
    public override Curve2d Reversed() => new ArcSeg2d(Center, Radius, StartAngle + Sweep, -Sweep);
    public override Curve2d Transformed(Func<Vec2d, Vec2d> map)
    {
        // Rigid/uniform maps only: rebuilt from where the centre and the start go, and which way round a point an
        // eighth of the way along lies from the start (the other way, if the map mirrors). (Not from start, middle
        // and end: an arc of a whole turn starts and ends at one point, three such points are no arc, and what came
        // back was a line of no length. A round rod's outline given as such an arc, swept along a path that set
        // out against the outline's own normal, was mirrored into nothing.)
        Vec2d c = map(Center), s = map(Start), on = map(PointAt(0.125));
        double radius = Vec2d.Distance(c, s);
        if (!(radius > 0)) return new LineSeg2d(s, map(End));
        return new ArcSeg2d(c, radius, (s - c).Angle, Vec2d.Cross(s - c, on - c) < 0 ? -Math.Abs(Sweep) : Math.Abs(Sweep));
    }
    public override double Length => Math.Abs(Sweep) * Radius;
    public override List<Vec2d> Polyline(double chordTol)
    {
        var n = ArcSegments(Radius, Sweep, chordTol);
        var pts = new List<Vec2d>(n + 1);
        for (int i = 0; i <= n; i++) pts.Add(PointAt((double)i / n));
        return pts;
    }
    public override string ToString() => $"Arc(c={Center}, r={Radius:G5}, a0={MathX.Deg(StartAngle):F1}°, sweep={MathX.Deg(Sweep):F1}°)";
}

/// <summary>Full circle, starting and ending at angle <see cref="StartAngle"/>, counter-clockwise unless <see cref="Clockwise"/>.</summary>
public sealed class CircleSeg2d : Curve2d
{
    public Vec2d Center { get; }
    public double Radius { get; }
    public double StartAngle { get; }
    public bool Clockwise { get; }
    [JsonConstructor] public CircleSeg2d(Vec2d center, double radius, double startAngle = 0, bool clockwise = false) { Center = center; Radius = radius; StartAngle = startAngle; Clockwise = clockwise; }
    public override bool IsClosed => true;
    private double Sweep => Clockwise ? -MathX.TwoPi : MathX.TwoPi;
    public override Vec2d Start => Center + Vec2d.FromAngle(StartAngle, Radius);
    public override Vec2d End => Start;
    public override Vec2d PointAt(double t) => Center + Vec2d.FromAngle(StartAngle + Sweep * t, Radius);
    public override Vec2d DerivativeAt(double t) => Vec2d.FromAngle(StartAngle + Sweep * t, Radius).Perp() * Sweep;
    public override Curve2d Reversed() => new CircleSeg2d(Center, Radius, StartAngle, !Clockwise);
    public override Curve2d Transformed(Func<Vec2d, Vec2d> map)
    {
        // Map the centre, start and the quarter-turn point; if the map mirrors, the quarter point lands clockwise of
        // the start and the direction flips with it.
        var c = map(Center); var s = map(Start);
        var mid = map(PointAt(0.25));
        var cw = Vec2d.Cross(s - c, mid - c) < 0;
        return new CircleSeg2d(c, Vec2d.Distance(c, s), (s - c).Angle, cw);
    }
    public override double Length => MathX.TwoPi * Radius;
    public override Box2d Bounds() => new(Center - new Vec2d(Radius, Radius), Center + new Vec2d(Radius, Radius));
    public override List<Vec2d> Polyline(double chordTol)
    {
        var n = ArcSegments(Radius, MathX.TwoPi, chordTol, 8);
        var pts = new List<Vec2d>(n + 1);
        for (int i = 0; i <= n; i++) pts.Add(PointAt((double)i / n));
        return pts;
    }
    public override string ToString() => $"Circle(c={Center}, r={Radius:G5})";
}

/// <summary>Elliptical arc. Full ellipse when |Sweep| = 2π.</summary>
public sealed class EllipseSeg2d : Curve2d
{
    public Vec2d Center { get; }
    public double MajorRadius { get; }
    public double MinorRadius { get; }
    /// <summary>Rotation of the major axis from +X.</summary>
    public double Rotation { get; }
    /// <summary>
    /// Start as the ellipse's parametric angle (point = a·cos, b·sin before rotation), which equals the polar angle
    /// only on the axes. Radians.
    /// </summary>
    public double StartParam { get; }
    /// <summary>Signed parametric sweep in radians; negative runs clockwise.</summary>
    public double Sweep { get; }
    [JsonConstructor]
    public EllipseSeg2d(Vec2d center, double majorRadius, double minorRadius, double rotation, double startParam = 0, double sweep = 2 * Math.PI)
    { Center = center; MajorRadius = majorRadius; MinorRadius = minorRadius; Rotation = rotation; StartParam = startParam; Sweep = sweep; }
    public override bool IsClosed => Math.Abs(Math.Abs(Sweep) - MathX.TwoPi) < 1e-12;
    private Vec2d Eval(double a) => Center + new Vec2d(MajorRadius * Math.Cos(a), MinorRadius * Math.Sin(a)).Rotate(Rotation);
    public override Vec2d Start => Eval(StartParam);
    public override Vec2d End => Eval(StartParam + Sweep);
    public override Vec2d PointAt(double t) => Eval(StartParam + Sweep * t);
    public override Vec2d DerivativeAt(double t) { var a = StartParam + Sweep * t; return new Vec2d(-MajorRadius * Math.Sin(a), MinorRadius * Math.Cos(a)).Rotate(Rotation) * Sweep; }
    public override Curve2d Reversed() => new EllipseSeg2d(Center, MajorRadius, MinorRadius, Rotation, StartParam + Sweep, -Sweep);
    public override Curve2d Transformed(Func<Vec2d, Vec2d> map)
    {
        // Rebuild from the mapped semi-axis vectors. A mirroring map leaves the minor axis clockwise of the major one;
        // negating the parameters then keeps every point (cos is even, sin is odd) on the same physical spot.
        // Only exact for maps that keep the axes perpendicular (rigid motion or uniform scale).
        var c = map(Center); var maj = map(Center + Vec2d.FromAngle(Rotation, MajorRadius)) - c;
        var min = map(Center + Vec2d.FromAngle(Rotation + MathX.HalfPi, MinorRadius)) - c;
        var flip = Vec2d.Cross(maj, min) < 0;
        return new EllipseSeg2d(c, maj.Length, min.Length, maj.Angle, flip ? -StartParam : StartParam, flip ? -Sweep : Sweep);
    }
    public override List<Vec2d> Polyline(double chordTol)
    {
        // Treat it as a circle of the major radius, with the tolerance scaled down by the axis ratio so flatter
        // ellipses get more segments (a conservative choice).
        var n = ArcSegments(MajorRadius, Sweep, chordTol * MinorRadius / Math.Max(MajorRadius, 1e-12), 8);
        var pts = new List<Vec2d>(n + 1);
        for (int i = 0; i <= n; i++) pts.Add(PointAt((double)i / n));
        return pts;
    }
}

// A B-spline is a chain of polynomial pieces of degree p blended by basis functions; the knot vector is the
// non-decreasing list of parameter values where one piece hands over to the next. "Clamped" means the first and last
// knots are repeated p + 1 times, which makes the curve start and end exactly on the first and last control points.
// "Rational" (NURBS) adds a weight per control point, which lets the spline represent conics exactly.
/// <summary>
/// Clamped (optionally rational) B-spline. If <see cref="Knots"/> is empty a clamped uniform knot vector is used.
/// </summary>
public sealed class SplineSeg2d : Curve2d
{
    public List<Vec2d> ControlPoints { get; }
    public int Degree { get; }
    /// <summary>Knot vector, length ControlPoints.Count + Degree + 1. Values are not required to run 0..1.</summary>
    public List<double> Knots { get; }
    /// <summary>Optional weights (same count as control points). Empty = non-rational.</summary>
    public List<double> Weights { get; }

    [JsonConstructor]
    public SplineSeg2d(List<Vec2d> controlPoints, int degree = 3, List<double>? knots = null, List<double>? weights = null)
    {
        if (controlPoints.Count < 2) throw new ArgumentException("A spline needs at least two control points.");
        ControlPoints = controlPoints;
        Degree = Math.Clamp(degree, 1, controlPoints.Count - 1);
        Knots = knots is { Count: > 0 } ? knots : ClampedUniformKnots(controlPoints.Count, Degree);
        Weights = weights ?? new List<double>();
        if (Knots.Count != ControlPoints.Count + Degree + 1) throw new ArgumentException("Knot vector length must equal control points + degree + 1.");
    }

    /// <summary>
    /// Knots for <paramref name="n"/> control points of degree <paramref name="p"/>: p + 1 zeros, n − p − 1 evenly
    /// spaced interior knots, p + 1 ones.
    /// </summary>
    public static List<double> ClampedUniformKnots(int n, int p)
    {
        var k = new List<double>(n + p + 1);
        int interior = n - p - 1;
        for (int i = 0; i <= p; i++) k.Add(0);
        for (int i = 1; i <= interior; i++) k.Add((double)i / (interior + 1));
        for (int i = 0; i <= p; i++) k.Add(1);
        return k;
    }

    /// <summary>
    /// Cubic spline interpolating the given fit points (chord-length parametrisation), the way
    /// Fusion's fit-point spline behaves.
    /// </summary>
    public static SplineSeg2d Interpolate(IReadOnlyList<Vec2d> fit, int degree = 3)
    {
        int n = fit.Count;
        if (n < 2) throw new ArgumentException("Need at least two fit points.");
        if (n == 2) return new SplineSeg2d(new List<Vec2d> { fit[0], fit[1] }, 1);
        var p = Math.Min(degree, n - 1);
        // Global interpolation (Piegl & Tiller, The NURBS Book, algorithm A9.1): choose a parameter u for each fit
        // point, build knots from those, then solve for the control points that make the curve pass through them.
        // Chord-length parameters.
        var u = new double[n];
        double total = 0;
        for (int i = 1; i < n; i++) total += Vec2d.Distance(fit[i], fit[i - 1]);
        if (total < 1e-15) total = 1;
        for (int i = 1; i < n; i++) u[i] = u[i - 1] + Vec2d.Distance(fit[i], fit[i - 1]) / total;
        u[n - 1] = 1;
        // Knots by averaging (Piegl & Tiller 9.8).
        // Each interior knot is the mean of p consecutive parameters, which keeps the system below well conditioned.
        var knots = new List<double>();
        for (int i = 0; i <= p; i++) knots.Add(0);
        for (int j = 1; j <= n - p - 1; j++)
        {
            double s = 0;
            for (int i = j; i < j + p; i++) s += u[i];
            knots.Add(s / p);
        }
        for (int i = 0; i <= p; i++) knots.Add(1);
        // Solve N * P = Q (dense; fit point counts are small in sketches).
        // Row r holds every basis function evaluated at u[r]; X and Y are solved separately with the same matrix
        // (cloned for the first solve because SolveDense overwrites it).
        var a = new double[n, n];
        for (int r = 0; r < n; r++)
            for (int c = 0; c < n; c++) a[r, c] = BasisFunction(knots, p, c, u[r], n);
        var bx = fit.Select(f => f.X).ToArray(); var by = fit.Select(f => f.Y).ToArray();
        var x = LinearAlgebra.SolveDense((double[,])a.Clone(), bx);
        var y = LinearAlgebra.SolveDense(a, by);
        var cps = new List<Vec2d>(n);
        for (int i = 0; i < n; i++) cps.Add(new Vec2d(x[i], y[i]));
        return new SplineSeg2d(cps, p, knots);
    }

    /// <summary>
    /// Value of the single basis function N(i, p) at <paramref name="u"/> (Piegl &amp; Tiller algorithm A2.4,
    /// the Cox-de Boor recursion done bottom-up).
    /// </summary>
    internal static double BasisFunction(IReadOnlyList<double> U, int p, int i, double u, int nCtrl)
    {
        int m = U.Count - 1;
        // Clamped ends: the half-open spans below would give 0 at u = U[m], but the curve must equal the end point.
        if ((i == 0 && u == U[0]) || (i == nCtrl - 1 && u == U[m])) return 1.0;
        // N(i, p) is non-zero only on [U[i], U[i + p + 1]).
        if (u < U[i] || u >= U[i + p + 1]) return 0.0;
        // Degree-0 functions are 1 on their own knot span and 0 elsewhere; each pass of k raises the degree by one.
        var N = new double[p + 1];
        for (int j = 0; j <= p; j++) N[j] = (u >= U[i + j] && u < U[i + j + 1]) ? 1.0 : 0.0;
        for (int k = 1; k <= p; k++)
        {
            double saved = N[0] == 0 ? 0 : ((u - U[i]) * N[0]) / (U[i + k] - U[i]);
            for (int j = 0; j < p - k + 1; j++)
            {
                double Uleft = U[i + j + 1], Uright = U[i + j + k + 1];
                if (N[j + 1] == 0) { N[j] = saved; saved = 0; }
                else
                {
                    var temp = N[j + 1] / (Uright - Uleft);
                    N[j] = saved + (Uright - u) * temp;
                    saved = (u - Uleft) * temp;
                }
            }
        }
        return N[0];
    }

    // Index of the knot span [Knots[k], Knots[k + 1]) containing u, by binary search (Piegl & Tiller A2.1).
    // Only control points k − p .. k affect the curve there. u at or past the domain end maps to span n, the last.
    private int FindSpan(double u)
    {
        int n = ControlPoints.Count - 1;
        if (u >= Knots[n + 1]) return n;
        if (u <= Knots[Degree]) return Degree;
        int lo = Degree, hi = n + 1, mid = (lo + hi) / 2;
        while (u < Knots[mid] || u >= Knots[mid + 1])
        {
            if (u < Knots[mid]) hi = mid; else lo = mid;
            mid = (lo + hi) / 2;
        }
        return mid;
    }

    // Valid parameter range is Knots[p] .. Knots[Count]; outside it the basis functions no longer sum to one.
    private double Domain0 => Knots[Degree];
    private double Domain1 => Knots[ControlPoints.Count];

    /// <summary>Evaluates at knot-domain parameter u via de Boor.</summary>
    public Vec2d Evaluate(double u)
    {
        u = MathX.Clamp(u, Domain0, Domain1);
        int k = FindSpan(u), p = Degree;
        bool rational = Weights.Count == ControlPoints.Count;
        Span<double> dx = stackalloc double[p + 1];
        Span<double> dy = stackalloc double[p + 1];
        Span<double> dw = stackalloc double[p + 1];
        // Work in homogeneous coordinates (x·w, y·w, w) so the rational case is the same blending; divide at the end.
        for (int j = 0; j <= p; j++)
        {
            var w = rational ? Weights[j + k - p] : 1.0;
            var cp = ControlPoints[j + k - p];
            dx[j] = cp.X * w; dy[j] = cp.Y * w; dw[j] = w;
        }
        // de Boor: p rounds of linear interpolation between neighbouring points; each round has one fewer point and
        // the last one left (index p) is the curve point. Running j downwards lets the arrays be updated in place.
        for (int r = 1; r <= p; r++)
            for (int j = p; j >= r; j--)
            {
                var den = Knots[j + 1 + k - r] - Knots[j + k - p];
                var alpha = den == 0 ? 0 : (u - Knots[j + k - p]) / den;
                dx[j] = (1 - alpha) * dx[j - 1] + alpha * dx[j];
                dy[j] = (1 - alpha) * dy[j - 1] + alpha * dy[j];
                dw[j] = (1 - alpha) * dw[j - 1] + alpha * dw[j];
            }
        return new Vec2d(dx[p] / dw[p], dy[p] / dw[p]);
    }

    public override Vec2d Start => Evaluate(Domain0);
    public override Vec2d End => Evaluate(Domain1);
    public override bool IsClosed => Start.ApproxEquals(End, 1e-9) && ControlPoints.Count > 3;
    public override Vec2d PointAt(double t) => Evaluate(Domain0 + (Domain1 - Domain0) * MathX.Clamp(t, 0, 1));
    public override Vec2d DerivativeAt(double t)
    {
        // Numerical central difference in the normalised t (one-sided at the ends), so the result is d/dt, not d/du.
        const double h = 1e-6;
        var t0 = Math.Max(0, t - h); var t1 = Math.Min(1, t + h);
        return (PointAt(t1) - PointAt(t0)) / (t1 - t0);
    }
    public override Curve2d Reversed()
    {
        var cps = Enumerable.Reverse(ControlPoints).ToList();
        // Reversing needs the knot vector mirrored about its midpoint (k → a + b − k) as well as the point order.
        var a = Knots[0]; var b = Knots[^1];
        var knots = Enumerable.Reverse(Knots).Select(k => a + b - k).ToList();
        var w = Weights.Count > 0 ? Enumerable.Reverse(Weights).ToList() : null;
        return new SplineSeg2d(cps, Degree, knots, w);
    }
    // B-splines are affine-invariant: transforming the control points transforms the curve exactly.
    public override Curve2d Transformed(Func<Vec2d, Vec2d> map) => new SplineSeg2d(ControlPoints.Select(map).ToList(), Degree, new List<double>(Knots), Weights.Count > 0 ? new List<double>(Weights) : null);
    public override List<Vec2d> Polyline(double chordTol)
    {
        // A degree-1 spline is its own control polygon, so it is returned as-is.
        if (Degree == 1) return new List<Vec2d>(ControlPoints);
        // Adaptive-ish: segment count from control polygon length, bounded.
        double poly = 0;
        for (int i = 1; i < ControlPoints.Count; i++) poly += Vec2d.Distance(ControlPoints[i], ControlPoints[i - 1]);
        // Segments grow with sqrt(length / tolerance), as for a circle, up to 1024; but never fewer than 8 per
        // control-polygon leg, which wins over the 1024 for a long spline (129 legs and more) so it keeps its detail.
        int legs = ControlPoints.Count - 1;
        var byLength = (int)Math.Min(1024, Math.Ceiling(Math.Sqrt(poly / Math.Max(chordTol, 1e-6)) * 2));
        var n = Math.Max(8 * legs, byLength);
        var pts = new List<Vec2d>(n + 1);
        for (int i = 0; i <= n; i++) pts.Add(PointAt((double)i / n));
        return pts;
    }
}

/// <summary>Small dense linear algebra helpers shared by several subsystems.</summary>
public static class LinearAlgebra
{
    /// <summary>Gaussian elimination with partial pivoting. Destroys <paramref name="a"/>.</summary>
    public static double[] SolveDense(double[,] a, double[] b)
    {
        int n = b.Length;
        var x = (double[])b.Clone();
        // Forward elimination: for each column, swap up the row with the largest entry (partial pivoting, which keeps
        // round-off small), then subtract multiples of it to zero the column below. Leaves `a` upper-triangular.
        for (int c = 0; c < n; c++)
        {
            int piv = c; double best = Math.Abs(a[c, c]);
            for (int r = c + 1; r < n; r++) if (Math.Abs(a[r, c]) > best) { best = Math.Abs(a[r, c]); piv = r; }
            if (best < 1e-300) throw new InvalidOperationException("Singular system.");
            if (piv != c)
            {
                for (int k = 0; k < n; k++) (a[c, k], a[piv, k]) = (a[piv, k], a[c, k]);
                (x[c], x[piv]) = (x[piv], x[c]);
            }
            for (int r = c + 1; r < n; r++)
            {
                var f = a[r, c] / a[c, c];
                if (f == 0) continue;
                for (int k = c; k < n; k++) a[r, k] -= f * a[c, k];
                x[r] -= f * x[c];
            }
        }
        // Back substitution, last unknown first.
        for (int r = n - 1; r >= 0; r--)
        {
            var s = x[r];
            for (int k = r + 1; k < n; k++) s -= a[r, k] * x[k];
            x[r] = s / a[r, r];
        }
        return x;
    }
}
