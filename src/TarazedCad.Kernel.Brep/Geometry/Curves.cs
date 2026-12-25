using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// The curves of the exact kernel.
//
// Every curve is a formula C(t) that can be evaluated at any parameter t; an edge uses the piece between two
// parameters. The set is chosen so that it is closed under any affine map (move, rotate, mirror, scale, also unequal
// scale and shear): a line stays a line, an ellipse stays an ellipse, a B-spline stays a B-spline with moved control
// points, and in every case the point at parameter t of the mapped curve is the mapped point at t. So transforming a
// shape never changes a parameter anywhere, only the vectors and points stored in the curves and surfaces.

/// <summary>A curve in space, C(t).</summary>
public abstract class Curve3
{
    public abstract Vec3d At(double t);
    /// <summary>dC/dt (not unit length).</summary>
    public abstract Vec3d Deriv(double t);
    /// <summary>d²C/dt²: how the direction changes (what a surface built on the curve needs to know how it bends).</summary>
    public abstract Vec3d Deriv2(double t);
    /// <summary>The point and dC/dt together (a spline works both out in one go, at half the cost of asking twice).</summary>
    public virtual void Eval(double t, out Vec3d point, out Vec3d deriv) { point = At(t); deriv = Deriv(t); }
    public abstract Curve3 Transformed(Mat4d m);
    /// <summary>Parameters inside (a, b) where the curve is less smooth (spline knots): integration and sampling split there.</summary>
    public virtual IEnumerable<double> Breaks(double a, double b) => Array.Empty<double>();
    /// <summary>
    /// Parameters from a to b (both included) of a polyline that stays within <paramref name="defl"/> of the curve and
    /// turns at most <paramref name="ang"/> per piece.
    /// </summary>
    public abstract List<double> Sample(double a, double b, double defl, double ang);
    /// <summary>Kind and analytic hints of the curve for the display mesh.</summary>
    public abstract void Describe(MeshEdge e);
    /// <summary>
    /// The parameter of a point on the curve (of the nearest point of the curve, for a point a little off it). A closed
    /// curve answers with the parameter nearest to <paramref name="near"/>.
    /// </summary>
    public abstract double ParamOf(Vec3d p, double near);
    /// <summary>Parameters in [a, b] where the curve passes through the plane n·p = d, in increasing order.</summary>
    public abstract List<double> PlaneRoots(Vec3d n, double d, double a, double b);

    /// <summary>Evenly spaced parameters from a to b in n pieces.</summary>
    protected static List<double> Even(double a, double b, int n)
    {
        var l = new List<double>(n + 1);
        for (int i = 0; i <= n; i++) l.Add(i == n ? b : a + (b - a) * i / n);
        return l;
    }

    /// <summary>
    /// Sampling by halving: each of n0 starting pieces is split while its middle is further than the deflection from
    /// its chord or the two halves turn by more than the angle (at most 12 times).
    /// </summary>
    protected List<double> Adaptive(double a, double b, int n0, double defl, double ang)
    {
        var ts = new List<double> { a };
        void Refine(double ta, double tb, Vec3d pa, Vec3d pb, int depth)
        {
            double tm = 0.5 * (ta + tb);
            if (depth < 12)
            {
                var pm = At(tm);
                bool split = Vec3d.Distance(pm, Vec3d.Lerp(pa, pb, 0.5)) > defl;
                if (!split)
                {
                    var d1 = pm - pa; var d2 = pb - pm;
                    double l1 = d1.Length, l2 = d2.Length;
                    split = l1 > 1e-14 && l2 > 1e-14 && Math.Acos(MathX.Clamp(Vec3d.Dot(d1, d2) / (l1 * l2), -1, 1)) > ang * 0.5;
                }
                if (split) { Refine(ta, tm, pa, pm, depth + 1); Refine(tm, tb, pm, pb, depth + 1); return; }
            }
            ts.Add(tb);
        }
        for (int i = 0; i < n0; i++)
        {
            double ta = a + (b - a) * i / n0, tb = i == n0 - 1 ? b : a + (b - a) * (i + 1) / n0;
            Refine(ta, tb, At(ta), At(tb), 0);
        }
        return ts;
    }
}

/// <summary>Straight line P + t·D. D need not be a unit vector, so t is not always a distance.</summary>
public sealed class Line3 : Curve3
{
    public Vec3d P { get; }
    public Vec3d D { get; }
    public Line3(Vec3d p, Vec3d d) { P = p; D = d; }
    public override Vec3d At(double t) => P + D * t;
    public override Vec3d Deriv(double t) => D;
    public override Vec3d Deriv2(double t) => Vec3d.Zero;
    public override Curve3 Transformed(Mat4d m) => new Line3(m.TransformPoint(P), m.TransformVector(D));
    public override List<double> Sample(double a, double b, double defl, double ang) => new() { a, b };
    public override void Describe(MeshEdge e) { e.Kind = CurveKind.Line; e.Origin = P; e.Direction = D.Normalized(); }
    public override double ParamOf(Vec3d p, double near) => Vec3d.Dot(p - P, D) / D.LengthSquared;
    public override List<double> PlaneRoots(Vec3d n, double d, double a, double b)
    {
        var roots = new List<double>();
        double s = Vec3d.Dot(n, D);
        // Parallel to the plane: no crossing (a line lying in the plane is the caller's business).
        if (Math.Abs(s) <= 1e-12 * n.Length * D.Length) return roots;
        double t = (d - Vec3d.Dot(n, P)) / s;
        if (t >= a && t <= b) roots.Add(t);
        return roots;
    }
}

/// <summary>
/// Ellipse O + cos t·A + sin t·B. A circle when A and B are perpendicular and equally long; any affine image of a
/// circle in general (A and B need not be perpendicular).
/// </summary>
public sealed class Ellipse3 : Curve3
{
    public Vec3d O { get; }
    public Vec3d A { get; }
    public Vec3d B { get; }
    public Ellipse3(Vec3d o, Vec3d a, Vec3d b) { O = o; A = a; B = b; }
    public override Vec3d At(double t) => O + A * Math.Cos(t) + B * Math.Sin(t);
    public override Vec3d Deriv(double t) => B * Math.Cos(t) - A * Math.Sin(t);
    public override Vec3d Deriv2(double t) => -(A * Math.Cos(t) + B * Math.Sin(t));
    public override Curve3 Transformed(Mat4d m) => new Ellipse3(m.TransformPoint(O), m.TransformVector(A), m.TransformVector(B));

    /// <summary>True (with the radius) when this is a circle.</summary>
    public bool IsCircle(out double radius)
    {
        double la = A.Length, lb = B.Length;
        radius = la;
        return Math.Abs(la - lb) <= 1e-9 * Math.Max(la, lb) && Math.Abs(Vec3d.Dot(A, B)) <= 1e-9 * la * lb;
    }

    public override List<double> Sample(double a, double b, double defl, double ang)
    {
        double r = Math.Max(A.Length, B.Length);
        return Even(a, b, Geo.ArcPieces(r, Math.Abs(b - a), defl, ang));
    }

    public override void Describe(MeshEdge e)
    {
        if (IsCircle(out var r)) { e.Kind = CurveKind.Circle; e.Origin = O; e.Direction = Vec3d.Cross(A, B).Normalized(); e.Radius = r; }
        else { e.Kind = CurveKind.Ellipse; e.Origin = O; e.Direction = Vec3d.Cross(A, B).Normalized(); }
    }

    public override double ParamOf(Vec3d p, double near)
    {
        // p − O = x·A + y·B, solved in the (possibly slanted) basis A, B; the parameter is the angle of (x, y).
        var w = p - O;
        double aa = Vec3d.Dot(A, A), ab = Vec3d.Dot(A, B), bb = Vec3d.Dot(B, B), wa = Vec3d.Dot(w, A), wb = Vec3d.Dot(w, B), det = aa * bb - ab * ab;
        double t = Math.Atan2((wb * aa - wa * ab) / det, (wa * bb - wb * ab) / det);
        // A and B need not be square to each other, and can be all but parallel: a flat face that passes a
        // cylinder almost along its length cuts it in an ellipse thousands of times longer than wide, and, run by
        // the cylinder's own angle, its A and B both point almost along the cylinder. The answer above then keeps
        // only the digits the two differ in (ten of sixteen, in the case that showed it: the point given back for
        // a corner lay 0.000006 from the corner, along the cylinder). For a point on the curve the last digits come
        // from the curve itself: the step along it that brings its point nearest to p, taken twice. (Only where
        // A and B are that close to parallel. Anywhere else the answer above is exact as it stands, and for the
        // point an ellipse starts at it is exactly nothing, which a step of 1e-17 the wrong way would make the
        // end of the turn instead of its beginning.)
        double size = Math.Sqrt(aa) + Math.Sqrt(bb);
        for (int k = 0; k < 2 && det < 1e-3 * aa * bb; k++)
        {
            double c = Math.Cos(t), sn = Math.Sin(t);
            Vec3d off = p - (O + A * c + B * sn), along = B * c - A * sn;
            double speed = along.LengthSquared;
            if (!(off.Length <= 1e-6 * size) || !(speed > 0)) break;
            t += Vec3d.Dot(off, along) / speed;
        }
        return double.IsNaN(near) ? t : t + Math.Round((near - t) / MathX.TwoPi) * MathX.TwoPi;
    }

    public override List<double> PlaneRoots(Vec3d n, double d, double a, double b)
    {
        // n·O + (n·A)·cos t + (n·B)·sin t = d is r·cos(t − φ) = g: t = φ ± acos(g / r), and every full turn on.
        var roots = new List<double>();
        double al = Vec3d.Dot(n, A), be = Vec3d.Dot(n, B), g = d - Vec3d.Dot(n, O), r = Math.Sqrt(al * al + be * be);
        if (r <= 1e-14 * n.Length * Math.Max(A.Length, B.Length)) return roots;
        double q = g / r;
        if (Math.Abs(q) > 1) return roots;
        double phi = Math.Atan2(be, al), delta = Math.Acos(q);
        foreach (double start in delta < 1e-12 ? new[] { phi } : new[] { phi - delta, phi + delta })
            for (double t = start + Math.Ceiling((a - start) / MathX.TwoPi) * MathX.TwoPi; t <= b; t += MathX.TwoPi)
                roots.Add(t);
        roots.Sort();
        return roots;
    }
}

/// <summary>
/// B-spline curve (rational when it has weights): the general free-form curve. Parameters run over the knot vector's
/// own range, from Knots[Degree] to Knots[Poles.Length].
/// </summary>
public sealed class BSpline3 : Curve3
{
    public int Degree { get; }
    /// <summary>Full knot vector (repeated knots written out), Poles.Length + Degree + 1 values.</summary>
    public double[] Knots { get; }
    public Vec3d[] Poles { get; }
    /// <summary>One weight per pole, or null when not rational.</summary>
    public double[]? Weights { get; }

    public BSpline3(int degree, double[] knots, Vec3d[] poles, double[]? weights = null)
    {
        if (knots.Length != poles.Length + degree + 1) throw new ArgumentException("B-spline: knots must number poles + degree + 1.");
        Degree = degree; Knots = knots; Poles = poles;
        Weights = weights is { Length: > 0 } && weights.Any(w => Math.Abs(w - weights[0]) > 1e-14) ? weights : null;
    }

    public double First => Knots[Degree];
    public double Last => Knots[Poles.Length];

    /// <summary>The point alone: the same sums as <see cref="Eval"/> makes for it, in the same order, and nothing for the derivative.</summary>
    public override Vec3d At(double t)
    {
        int p = Degree;
        int span = Geo.FindSpan(Knots, p, Poles.Length, t);
        Span<double> n = stackalloc double[p + 1];
        Geo.Basis(Knots, p, span, t, n);
        Vec3d s = Vec3d.Zero; double w = 0;
        if (Weights is { } weights)
            for (int i = 0; i <= p; i++) { int k = span - p + i; double wi = weights[k]; s += Poles[k] * (n[i] * wi); w += n[i] * wi; }
        else
            for (int i = 0; i <= p; i++) { s += Poles[span - p + i] * (n[i] * 1.0); w += n[i] * 1.0; }
        return s / w;
    }
    public override Vec3d Deriv(double t) { Eval(t, out _, out var d); return d; }

    /// <summary>Point and first derivative (Cox–de Boor basis functions; the quotient rule for rational curves).</summary>
    public override void Eval(double t, out Vec3d point, out Vec3d deriv)
    {
        int p = Degree;
        int span = Geo.FindSpan(Knots, p, Poles.Length, t);
        Span<double> n = stackalloc double[p + 1], dn = stackalloc double[p + 1];
        Geo.BasisAndDeriv(Knots, p, span, t, n, dn);
        Vec3d s = Vec3d.Zero, ds = Vec3d.Zero; double w = 0, dw = 0;
        for (int i = 0; i <= p; i++)
        {
            int k = span - p + i;
            double wi = Weights?[k] ?? 1;
            s += Poles[k] * (n[i] * wi); ds += Poles[k] * (dn[i] * wi);
            w += n[i] * wi; dw += dn[i] * wi;
        }
        point = s / w;
        deriv = (ds - point * dw) / w;
    }

    public override Vec3d Deriv2(double t)
    {
        int p = Degree;
        int span = Geo.FindSpan(Knots, p, Poles.Length, t);
        Span<double> n = stackalloc double[p + 1], d1 = stackalloc double[p + 1], d2 = stackalloc double[p + 1];
        Geo.BasisAndTwoDerivs(Knots, p, span, t, n, d1, d2);
        Vec3d s = Vec3d.Zero, ds = Vec3d.Zero, dds = Vec3d.Zero; double w = 0, dw = 0, ddw = 0;
        for (int i = 0; i <= p; i++)
        {
            int k = span - p + i;
            double wi = Weights?[k] ?? 1;
            s += Poles[k] * (n[i] * wi); ds += Poles[k] * (d1[i] * wi); dds += Poles[k] * (d2[i] * wi);
            w += n[i] * wi; dw += d1[i] * wi; ddw += d2[i] * wi;
        }
        // The quotient rule twice over.
        var point = s / w;
        var deriv = (ds - point * dw) / w;
        return (dds - deriv * (2 * dw) - point * ddw) / w;
    }

    public override Curve3 Transformed(Mat4d m) => new BSpline3(Degree, Knots, Poles.Select(m.TransformPoint).ToArray(), Weights);

    /// <summary>
    /// The inner knots between a and b at which the curve's rate of bending may change at a stroke: those written
    /// at least one time fewer than the degree (direction kept, bend not), each once.
    /// </summary>
    public IEnumerable<double> Kinks(double a, double b)
    {
        for (int i = Degree + 1; i < Poles.Length; )
        {
            int often = 1;
            while (i + often < Poles.Length && Knots[i + often] == Knots[i]) often++;
            if (often >= Degree - 1 && Knots[i] > a && Knots[i] < b) yield return Knots[i];
            i += often;
        }
    }

    /// <summary>
    /// The stretch of the curve from a to b as a spline of its own (a part of it, or more than it: past its ends
    /// its end pieces carried on), with the same parameter; see <see cref="Nurbs.Window"/>. Null where it cannot
    /// be done (a weighted curve whose weights do not stay positive that far out).
    /// </summary>
    public BSpline3? Part(double a, double b)
    {
        var poles = Poles.Select((q, i) => new Nurbs.Pole(q * (Weights?[i] ?? 1), Weights?[i] ?? 1)).ToArray();
        if (Nurbs.Window(Degree, Knots, poles, a, b) is not { } made || made.Poles.Any(q => !(q.W > 1e-9))) return null;
        return new BSpline3(Degree, made.Knots, made.Poles.Select(q => q.Point).ToArray(), Weights == null ? null : made.Poles.Select(q => q.W).ToArray());
    }

    /// <summary>
    /// The same curve made to pass through <paramref name="p"/> at <paramref name="t"/> exactly, where it now
    /// passes close by: a knot is written at t as often as the degree, which changes nothing of the curve and
    /// leaves one of its control points lying on it there, and that point is put at p. The curve moves by no
    /// more than p is off it, and only in the pieces either side of t. Null for a weighted curve, or where t is
    /// outside the curve.
    /// </summary>
    /// <remarks>
    /// For a cut that runs through a pole of a ball or the tip of a cone. A fitted curve passes such a point within
    /// a thousand-millionth of a millimetre, not through it, and a place that close to a pole is not the pole: it
    /// has a u of its own, a quarter turn off the way the curve is going, where the pole has none.
    /// </remarks>
    public BSpline3? Through(double t, Vec3d p)
    {
        if (Weights != null || !(t >= First && t <= Last)) return null;
        double near = 1e-12 * (1 + Math.Abs(First) + Math.Abs(Last));
        if (t - First <= near || Last - t <= near)
        {
            // At an end the curve is at its end point already; a curve that comes round takes both ends there.
            var ends = (Vec3d[])Poles.Clone();
            bool round = Vec3d.Distance(Poles[0], Poles[^1]) <= 1e-12 * (1 + Poles[0].Length) || Vec3d.Distance(Poles[0], p) + Vec3d.Distance(Poles[^1], p) <= 2 * Vec3d.Distance(At(t), p) + 1e-300;
            if (t - First <= near || round) ends[0] = p;
            if (Last - t <= near || round) ends[^1] = p;
            return new BSpline3(Degree, Knots, ends);
        }
        var knots = new List<double>(Knots); var poles = new List<Vec3d>(Poles);
        // (A knot already written there, to the last digits, is the place.)
        int at = knots.FindIndex(k => Math.Abs(k - t) <= near);
        if (at >= 0) t = knots[at];
        for (int written = knots.Count(k => k == t); written < Degree; written++)
        {
            int k = knots.FindLastIndex(x => x <= t);
            var next = new List<Vec3d>(poles.Count + 1);
            for (int i = 0; i <= poles.Count; i++)
            {
                if (i <= k - Degree) next.Add(poles[i]);
                else if (i > k) next.Add(poles[i - 1]);
                else { double share = (t - knots[i]) / (knots[i + Degree] - knots[i]); next.Add(poles[i - 1] * (1 - share) + poles[i] * share); }
            }
            knots.Insert(k + 1, t); poles = next;
        }
        int on = knots.IndexOf(t) - 1;
        if (on < 0 || on >= poles.Count || Vec3d.Distance(poles[on], At(t)) > 1e-9 * (1 + p.Length)) return null;
        poles[on] = p;
        return new BSpline3(Degree, knots.ToArray(), poles.ToArray());
    }

    /// <summary>How often the inner knot written most often is written (0 for a curve of one piece).</summary>
    public int DeepestKnot
    {
        get
        {
            int deepest = 0, run = 0;
            for (int i = Degree + 1; i < Poles.Length; i++)
            {
                run = Knots[i] == Knots[i - 1] && i > Degree + 1 ? run + 1 : 1;
                deepest = Math.Max(deepest, run);
            }
            return deepest;
        }
    }

    /// <summary>
    /// The same curve with no inner knot written as often as its degree unless the curve needs that: where two
    /// pieces join at such a knot more smoothly than in a corner (in direction, in bend, as far as it goes), the
    /// knot is written fewer times, down to once. Itself where nothing can go, or for a weighted curve.
    /// </summary>
    /// <remarks>
    /// How often a knot is written is how sharp a join the spline may have there: as often as the degree, a
    /// corner. A curve can be smoother than its knots say (a piece put on at an end to match the end's direction
    /// and bend is joined at a knot written as often as the degree, and has no corner there), and a program that
    /// goes by the knots takes it for a curve with corners: OpenCascade will not read a STEP offset surface off
    /// such a curve at all, and leaves the face out of the body without a word.
    /// The curve with a knot written fewer times is found by asking for it: the spline on the thinner knots that
    /// passes through this curve at as many places as it has control points. If the knot was not needed, that
    /// spline is this curve everywhere, which is then looked at; if it was, it is not, and the knot stays.
    /// </remarks>
    public BSpline3 Smoothest()
    {
        if (Weights != null || Poles.Length > 4000 || DeepestKnot < Degree) return this;
        var box = Box3d.Empty;
        foreach (var q in Poles) box.Add(q);
        double within = 1e-12 * Math.Max(box.Diagonal, 1e-9);
        var now = this;
        int tried = 0;
        for (int at = Degree + 1; at < now.Poles.Length; )
        {
            // The run of this knot: written `often` times from index `at`.
            int often = 1;
            while (at + often < now.Poles.Length && now.Knots[at + often] == now.Knots[at]) often++;
            BSpline3? thinner = null;
            if (often >= Degree && tried++ < 8)
                for (int keep = 1; keep < often && thinner == null; keep++)
                    thinner = now.Refitted(now.Knots.Take(at + keep).Concat(now.Knots.Skip(at + often)).ToArray(), within);
            if (thinner != null) { int kept = often - (now.Poles.Length - thinner.Poles.Length); now = thinner; at += kept; }
            else at += often;
        }
        return now;
    }

    /// <summary>The spline on other knots that is this curve, if there is one (see <see cref="Smoothest"/>); else null.</summary>
    private BSpline3? Refitted(double[] knots, double within)
    {
        int p = Degree, n = knots.Length - p - 1;
        // Through this curve at each control point's own place along the curve (the mean of the knots after it).
        var a = new double[n, n]; var rhs = new Vec3d[n];
        Span<double> basis = stackalloc double[p + 1], slope = stackalloc double[p + 1];
        for (int i = 0; i < n; i++)
        {
            double t = 0;
            for (int k = 1; k <= p; k++) t += knots[i + k];
            t /= p;
            int span = Geo.FindSpan(knots, p, n, t);
            Geo.BasisAndDeriv(knots, p, span, t, basis, slope);
            for (int k = 0; k <= p; k++) a[i, span - p + k] = basis[k];
            rhs[i] = At(t);
        }
        // Solved by elimination. Each row has entries only within the degree of the diagonal (a control point
        // bears on a few pieces), and rows of this kind need no reordering: only that band is touched.
        for (int c = 0; c < n; c++)
        {
            if (!(Math.Abs(a[c, c]) > 1e-12)) return null;
            int reach = Math.Min(n - 1, c + p);
            for (int r = c + 1; r <= reach; r++)
            {
                double f = a[r, c] / a[c, c];
                if (f == 0) continue;
                for (int k = c; k <= reach; k++) a[r, k] -= f * a[c, k];
                rhs[r] -= rhs[c] * f;
            }
        }
        var poles = new Vec3d[n];
        for (int r = n - 1; r >= 0; r--)
        {
            var sum = rhs[r];
            for (int k = r + 1; k <= Math.Min(n - 1, r + p); k++) sum -= poles[k] * a[r, k];
            poles[r] = sum / a[r, r];
        }
        var made = new BSpline3(p, knots, poles);
        // The same curve? Looked at within every piece of this one, and at its joins.
        for (int i = p; i < Poles.Length; i++)
        {
            double lo = Knots[i], hi = Knots[i + 1];
            if (!(hi > lo)) continue;
            for (int k = 0; k <= 6; k++)
            {
                double t = lo + (hi - lo) * k / 6;
                if (Vec3d.Distance(made.At(t), At(t)) > within) return null;
            }
        }
        return made;
    }

    /// <summary>
    /// The same curve reaching at least from a to b: where that is past its ends, its end knots moved out and its
    /// outer control points worked out again, every polynomial piece the one it was (see
    /// <see cref="Nurbs.Reclamped"/>). Itself where nothing has to move; null where it cannot be done.
    /// </summary>
    public BSpline3? Extended(double a, double b)
    {
        if (a >= First && b <= Last) return this;
        var poles = Poles.Select((q, i) => new Nurbs.Pole(q * (Weights?[i] ?? 1), Weights?[i] ?? 1)).ToArray();
        if (Nurbs.Reclamped(Degree, Knots, poles, a, b) is not { } made || made.Poles.Any(q => !(q.W > 1e-9))) return null;
        return new BSpline3(Degree, made.Knots, made.Poles.Select(q => q.Point).ToArray(), Weights == null ? null : made.Poles.Select(q => q.W).ToArray());
    }

    public override IEnumerable<double> Breaks(double a, double b)
    {
        double last = double.NaN;
        foreach (var k in Knots)
            if (k > a + 1e-12 && k < b - 1e-12 && k != last) { last = k; yield return k; }
    }

    public override List<double> Sample(double a, double b, double defl, double ang)
    {
        // Start from the knot spans (a spline can wiggle once per span), then halve where needed. A spline fitted to
        // a smooth curve has hundreds of short spans and no wiggles: it starts from a few even pieces instead, 12
        // for the whole curve and in proportion for a part of it, and the halving does the rest. (More to start
        // with would sample a short edge far more finely than the faces either side of it are meshed.)
        var cuts = new List<double> { a };
        cuts.AddRange(Breaks(a, b));
        cuts.Add(b);
        // (A part of such a spline is of the same kind however few of its spans it covers: a quarter of a cut
        // curve of 128 pieces is not to be sampled five times in each of its 32.)
        if (cuts.Count > 34 || Spans > 34) cuts = Even(a, b, Math.Clamp((int)Math.Ceiling(12 * (b - a) / (Last - First)), 2, 12));
        var ts = new List<double> { a };
        for (int i = 0; i + 1 < cuts.Count; i++)
        {
            var part = Adaptive(cuts[i], cuts[i + 1], Math.Max(1, Degree), defl, ang);
            ts.AddRange(part.Skip(1));
        }
        // Samples that add nothing are left out. First those that fall together in space, a thousandth of the
        // deflection or less from the sample kept before them or from the curve's end: a spline may all but stand
        // still over part of its range (the side line of a lofted surface whose sections turn about one point of
        // it), and two points that close make a triangle of no width, or are taken for one point by one face and
        // for two by its neighbour. Then those within a thousandth of the deflection of the straight line between
        // the samples kept either side of them: a spline fitted through many points of a nearly straight curve
        // (where a round ends on a flat face) has several samples to each of its short pieces, and three such in a
        // row make a triangle thinner than the curve is true to its face, with no direction of its own. (And
        // within a ten-thousandth of that line's own length: an edge a few thousandths of a millimetre long is all
        // within a thousandth of the deflection of its chord however it bends, and is not to be drawn as its
        // chord for that alone.)
        if (ts.Count > 2)
        {
            var points = ts.Select(At).ToList();
            var kept = new List<double> { ts[0] };
            int last = 0;
            for (int i = 1; i + 1 < ts.Count; i++)
            {
                Vec3d from = points[last], along = points[i + 1] - from;
                double length = along.Length;
                bool needed = false, apart = Vec3d.Distance(points[i], from) > 1e-3 * defl && Vec3d.Distance(points[i], points[^1]) > 1e-3 * defl;
                for (int k = last + 1; k <= i && apart && !needed; k++)
                {
                    var off = points[k] - from;
                    double reach = length > 0 ? Vec3d.Dot(off, along) / (length * length) : 0;
                    needed = Vec3d.Distance(points[k], from + along * Math.Clamp(reach, 0, 1)) > Math.Min(1e-3 * defl, 1e-4 * length);
                }
                if (!needed) continue;
                kept.Add(ts[i]); last = i;
            }
            kept.Add(ts[^1]);
            ts = kept;
        }
        // A curve of high degree (from a file: other programs write an arc as one piece of degree ten or fourteen,
        // where this kernel's own curves are cubics) has been given as many samples to each of its pieces as its
        // degree, whatever the deflection asked for, because a piece of that degree could wiggle that often. Such
        // curves do not: they are arcs. Drawn that way the half-millimetre edges of a knurled grip had 120 points
        // each, and the face they bound 27 000. So what the samples show is now drawn with as few of them as stay
        // true to it: each chord within the deflection of every sample it passes over, and the curve turning no
        // more than the angle along it. (The same measure an arc of a circle is drawn by.)
        if (Degree > 3 && ts.Count > 3)
        {
            var points = ts.Select(At).ToList();
            var kept = new List<double> { ts[0] };
            int from = 0;
            while (from < ts.Count - 1)
            {
                int to = from + 1;
                double turned = 0;
                for (int next = from + 2; next < ts.Count; next++)
                {
                    // How far the curve has turned by the sample before this one.
                    Vec3d before = points[next - 1] - points[next - 2], after = points[next] - points[next - 1];
                    double l1 = before.Length, l2 = after.Length;
                    if (l1 > 1e-14 && l2 > 1e-14) turned += Math.Acos(MathX.Clamp(Vec3d.Dot(before, after) / (l1 * l2), -1, 1));
                    if (turned > ang) break;
                    Vec3d start = points[from], along = points[next] - start;
                    double length = along.Length;
                    bool within = true;
                    for (int k = from + 1; k < next && within; k++)
                    {
                        double reach = length > 0 ? Vec3d.Dot(points[k] - start, along) / (length * length) : 0;
                        within = Vec3d.Distance(points[k], start + along * Math.Clamp(reach, 0, 1)) <= defl;
                    }
                    if (!within) break;
                    to = next;
                }
                kept.Add(ts[to]);
                from = to;
            }
            ts = kept;
        }
        return ts;
    }

    public override void Describe(MeshEdge e) { e.Kind = CurveKind.BSpline; }

    /// <summary>Knot spans cut into a few pieces each: fine enough that a search can start from the best of them.</summary>
    private List<double> Steps(double a, double b)
    {
        var cuts = new List<double> { a };
        cuts.AddRange(Breaks(a, b));
        cuts.Add(b);
        var ts = new List<double> { a };
        int per = 4 * Math.Max(1, Degree);
        for (int i = 0; i + 1 < cuts.Count; i++)
            for (int k = 1; k <= per; k++) ts.Add(k == per ? cuts[i + 1] : cuts[i] + (cuts[i + 1] - cuts[i]) * k / per);
        return ts;
    }

    public override double ParamOf(Vec3d p, double near) =>
        Geo.Closest(Steps(First, Last), t => (At(t) - p).LengthSquared, t => { Eval(t, out var c, out var dc); return 2 * Vec3d.Dot(c - p, dc); }, ring: ComesRound);

    /// <summary>How many pieces the spline is made of (the stretches between its knots).</summary>
    internal int Spans => _spans ??= Breaks(First, Last).Count() + 1;
    private int? _spans;

    /// <summary>Whether the spline ends where it starts.</summary>
    /// <summary>
    /// The same closed curve made to begin (and end) at another of its places: its stretch from there to its old
    /// end, then on from its old beginning back to there, as one curve whose parameter runs on from t for the
    /// curve's whole length of parameter. Null where the curve does not close, has weights, or cannot be cut there.
    /// </summary>
    internal BSpline3? BeginningAt(double t)
    {
        if (!ComesRound || Weights != null) return null;
        double span = Last - First;
        if (t <= First + 1e-12 * span || t >= Last - 1e-12 * span) return this;
        if (Part(t, Last) is not { } first || Part(First, t) is not { } second || first.Degree != second.Degree) return null;
        // (Joined end to beginning: the knot they share is kept as often as the degree, which holds the two
        // together and no more; the second's first pole is the first's last.)
        double shift = first.Last - second.First;
        var knots = first.Knots.Take(first.Knots.Length - 1).Concat(second.Knots.Skip(second.Degree + 1).Select(k => k + shift)).ToArray();
        var poles = first.Poles.Concat(second.Poles.Skip(1)).ToArray();
        return new BSpline3(first.Degree, knots, poles);
    }

    internal bool ComesRound => _comesRound ??= Vec3d.Distance(At(First), At(Last)) <= 1e-9 * (1 + At(First).Length);
    private bool? _comesRound;

    public override List<double> PlaneRoots(Vec3d n, double d, double a, double b) => Geo.Roots(Steps(a, b), t => Vec3d.Dot(n, At(t)) - d);

    /// <summary>The spline of a sketch segment placed on a plane, with its own knots as the parameter.</summary>
    public static BSpline3 From(SplineSeg2d s, Func<Vec2d, Vec3d> place) =>
        new(s.Degree, s.Knots.ToArray(), s.ControlPoints.Select(place).ToArray(), s.Weights.Count > 0 ? s.Weights.ToArray() : null);
}

// ------------------------------------------------------------------------------------------------------------------
// Curves in a surface's (u, v) parameter plane ("pcurves"): where an edge runs on one face. A face's boundary is a
// closed chain of these, so everything that needs "the inside of the face" (triangles, integrals, point tests) works
// in the flat (u, v) plane.

/// <summary>A curve in a surface's parameter plane, c(t) = (u, v).</summary>
public abstract class Curve2
{
    public abstract Vec2d At(double t);
    public abstract Vec2d Deriv(double t);
    public virtual IEnumerable<double> Breaks(double a, double b) => Array.Empty<double>();
}

/// <summary>Straight line P + t·D in the parameter plane.</summary>
public sealed class Line2 : Curve2
{
    public Vec2d P { get; }
    public Vec2d D { get; }
    public Line2(Vec2d p, Vec2d d) { P = p; D = d; }
    public override Vec2d At(double t) => P + D * t;
    public override Vec2d Deriv(double t) => D;
}

/// <summary>Ellipse O + cos t·A + sin t·B in the parameter plane (circles and ellipses on planar faces).</summary>
public sealed class Ellipse2 : Curve2
{
    public Vec2d O { get; }
    public Vec2d A { get; }
    public Vec2d B { get; }
    public Ellipse2(Vec2d o, Vec2d a, Vec2d b) { O = o; A = a; B = b; }
    public override Vec2d At(double t) => O + A * Math.Cos(t) + B * Math.Sin(t);
    public override Vec2d Deriv(double t) => B * Math.Cos(t) - A * Math.Sin(t);
}

/// <summary>B-spline in the parameter plane (kept as a space curve with z = 0).</summary>
public sealed class BSpline2 : Curve2
{
    public BSpline3 Curve { get; }
    public BSpline2(BSpline3 flat) { Curve = flat; }
    public BSpline2(int degree, double[] knots, Vec2d[] poles, double[]? weights = null)
        : this(new BSpline3(degree, knots, poles.Select(p => new Vec3d(p.X, p.Y, 0)).ToArray(), weights)) { }
    public override Vec2d At(double t) => Curve.At(t).XY;
    public override Vec2d Deriv(double t) => Curve.Deriv(t).XY;
    public override IEnumerable<double> Breaks(double a, double b) => Curve.Breaks(a, b);
}

/// <summary>
/// A space curve seen in a surface's parameter plane: the (u, v) of each of its points. For curves that lie on the
/// surface but are no straight line, ellipse or spline in its parameter plane, such as the slanted cut of a cylinder
/// (an ellipse in space, a sine wave in the cylinder's unrolled (u, v)).
/// </summary>
/// <remarks>
/// A closed surface gives every point many values of u (one per turn), and at a pole none at all. So the curve is
/// first followed in small steps from a known starting point, each (u, v) taken next to the one before; that table
/// then tells every later question which turn is meant.
/// </remarks>
public sealed class ProjectedCurve2 : Curve2
{
    public Surface Surface { get; }
    public Curve3 Curve { get; }
    public double T0 { get; }
    public double T1 { get; }
    /// <summary>The (u, v) the curve has at the middle of its range (what a saved shape needs to build it again).</summary>
    public Vec2d Middle { get; }
    private const int Steps = 48;
    private readonly Vec2d[] _table = new Vec2d[Steps + 1];

    /// <param name="middle">Roughly the (u, v) at the middle parameter: says which turn of a closed surface is meant.</param>
    public ProjectedCurve2(Surface surface, Curve3 curve, double t0, double t1, Vec2d middle)
    {
        Surface = surface; Curve = curve; T0 = t0; T1 = t1;
        int mid = Steps / 2;
        _table[mid] = Turned(surface.Inverse(curve.At(Param(mid)), middle), middle);
        for (int i = mid + 1; i <= Steps; i++) _table[i] = Follow(Param(i - 1), _table[i - 1], Param(i), 0);
        for (int i = mid - 1; i >= 0; i--) _table[i] = Follow(Param(i + 1), _table[i + 1], Param(i), 0);
        Middle = _table[mid];
        AtPole(0); AtPole(Steps);
    }

    /// <summary>
    /// The (u, v) at one parameter, carried on from the (u, v) at another. Each point is given the turn nearest
    /// to the one before it, which is the right turn as long as the curve has gone less than half a turn between
    /// the two. A curve that passes close by a pole goes half a turn round it in next to no length (a cylinder
    /// through a ball, a hair from the ball's axis: the cut swings from one side of the ball's map to the other
    /// within a thousandth of a millimetre of the pole), and between two places a forty-eighth of the curve apart
    /// that came out as a little more than half a turn or a little less by chance: the trace then went round the
    /// pole the wrong way. So where two places are far apart round the surface, the way between them is gone in
    /// halves until they are not.
    /// </summary>
    private Vec2d Follow(double ta, Vec2d from, double tb, int depth)
    {
        var to = Turned(Surface.Inverse(Curve.At(tb), from), from);
        bool far = (Surface.UPeriod > 0 && Math.Abs(to.X - from.X) > Surface.UPeriod / 6) || (Surface.VPeriod > 0 && Math.Abs(to.Y - from.Y) > Surface.VPeriod / 6);
        if (!far || depth >= 40) return to;
        double tm = 0.5 * (ta + tb);
        return Follow(tm, Follow(ta, from, tm, depth + 1), tb, depth + 1);
    }

    /// <summary>
    /// An end of the curve that lies on a pole of the surface (a ball's, a cone's tip) has no u of its own there:
    /// it is given the u the curve comes in with, which is the u of the point a little way out from the pole along
    /// the curve's own direction there. (It used to keep the u of the place on record before it, a forty-eighth of
    /// the curve back: near enough to work with, but a different u when the same end was traced again as part of a
    /// longer or shorter piece, and the pole's side of the map, cut at the first, no longer met the second.)
    /// </summary>
    private void AtPole(int k)
    {
        var uv = _table[k];
        Surface.Eval(uv.X, uv.Y, out var pole, out var su, out var sv);
        if (!(su.LengthSquared <= 1e-20 * sv.LengthSquared)) return;
        double t = Param(k), into = k == 0 ? 1 : -1;
        var along = Curve.Deriv(t) * into;
        double reach = 1e-3 * (1 + sv.Length);
        // (A curve at rest at its end, as one that was followed through a pinch is: the way to a point further in.)
        if (!(along.Length > 1e-9 * reach)) along = Curve.At(t + into * 1e-4 * (T1 - T0)) - pole;
        if (!(along.Length > 0)) return;
        _table[k] = new Vec2d(Surface.Inverse(pole + along.Normalized() * reach, _table[k == 0 ? 1 : Steps - 1]).X, uv.Y);
    }

    /// <summary>
    /// The same trace for the surface and curve a matrix has made of this one's: any matrix moves a surface's point
    /// at (u, v) to the new surface's point at the same (u, v), so the trace's (u, v) are what they were and nothing
    /// is worked out again. (It has to be told, all the same: what is asked of a trace later, how far it runs from
    /// its face or what spline follows it, is asked of the surface and curve it holds.)
    /// </summary>
    internal ProjectedCurve2 Carried(Surface surface, Curve3 curve) => new(this, surface, curve);

    private ProjectedCurve2(ProjectedCurve2 from, Surface surface, Curve3 curve)
    {
        Surface = surface; Curve = curve; T0 = from.T0; T1 = from.T1; Middle = from.Middle;
        Array.Copy(from._table, _table, _table.Length);
    }

    /// <summary>
    /// The same trace with every place on record looked for afresh, from nowhere in particular, where the place
    /// found by following is further from the curve than <paramref name="within"/> and the fresh one is under half
    /// as far. Null when no place is changed.
    /// </summary>
    /// <remarks>
    /// A trace is followed from its middle outwards, each place looked for from the one before. Along the very edge
    /// of a surface that is all but folded there (the last line of another program's round, where its surface
    /// moves five hundred-thousandths of a millimetre for a twentieth of its whole range) that search can settle
    /// a little way in from the edge, at a place that is near the curve's point but is not its place, and every
    /// place after it is then looked for from there. A curve that lies on the surface exactly was so given a trace
    /// two ten-thousandths of a millimetre off it.
    /// </remarks>
    internal ProjectedCurve2? Refound(double within)
    {
        ProjectedCurve2? better = null;
        for (int i = 0; i <= Steps; i++)
        {
            var p = Curve.At(Param(i));
            double off = Vec3d.Distance(Surface.At(_table[i].X, _table[i].Y), p);
            if (!(off > within)) continue;
            var fresh = Turned(Surface.Inverse(p, new Vec2d(double.NaN, double.NaN)), _table[i]);
            if (!(Vec3d.Distance(Surface.At(fresh.X, fresh.Y), p) < 0.5 * off)) continue;
            better ??= new ProjectedCurve2(this, Surface, Curve);
            better._table[i] = fresh;
        }
        return better;
    }

    private double Param(int i) => i == Steps ? T1 : T0 + (T1 - T0) * i / Steps;

    /// <summary>
    /// The (u, v) at the forty-nine even steps the trace was followed through when it was made, from
    /// <paramref name="from"/> to <paramref name="to"/>, if those are the trace's own two ends; nothing otherwise.
    /// </summary>
    internal Vec2d[]? Followed(double from, double to)
    {
        double slack = 1e-12 * (1 + Math.Abs(T0) + Math.Abs(T1));
        if (Math.Abs(from - T0) <= slack && Math.Abs(to - T1) <= slack) return _table;
        return null;
    }

    public override Vec2d At(double t)
    {
        double x = Math.Clamp((t - T0) / (T1 - T0) * Steps, 0, Steps);
        int i = Math.Min(Steps - 1, (int)x);
        // (The same places are asked for again and again, by the mesh above all, which wants each point of an edge
        // once for each thing it does with it. The last few hundred answers are kept.)
        lock (_asked)
            if (_asked.TryGetValue(t, out var known)) return known;
        var near = Vec2d.Lerp(_table[i], _table[i + 1], x - i);
        var uv = Turned(Surface.Inverse(Curve.At(t), near), near);
        lock (_asked)
        {
            if (_asked.Count >= 512) _asked.Clear();
            _asked[t] = uv;
        }
        return uv;
    }
    private readonly Dictionary<double, Vec2d> _asked = new();

    /// <summary>
    /// A (u, v) on the turn of a closed surface that is nearest to another. A cylinder or a ball answers "where is
    /// this point" on the turn of the place it is asked to start from; a closed spline surface always answers within
    /// its own one turn, and a trace that had been slid a whole turn on (a face's boundary going round the surface)
    /// then looked half a turn or more away from itself at every step, however short. (Following it "in halves until
    /// it is not" then never ended: a file from CATIA with such a face took for ever to read.)
    /// </summary>
    private Vec2d Turned(Vec2d uv, Vec2d near)
    {
        double pu = Surface.UPeriod, pv = Surface.VPeriod;
        if (pu > 0) uv = new Vec2d(uv.X + Math.Round((near.X - uv.X) / pu) * pu, uv.Y);
        if (pv > 0) uv = new Vec2d(uv.X, uv.Y + Math.Round((near.Y - uv.Y) / pv) * pv);
        return uv;
    }

    public override Vec2d Deriv(double t) => Deriv(t, At(t));

    /// <summary>The trace's direction at a parameter whose (u, v) is already known (so that it is not looked for twice).</summary>
    public Vec2d Deriv(double t, Vec2d uv)
    {
        // The curve's direction in space is ∂u·u' + ∂v·v'; solved for (u', v') by least squares.
        Surface.Eval(uv.X, uv.Y, out var on, out var su, out var sv);
        var d = Curve.Deriv(t);
        double a = Vec3d.Dot(su, su), b = Vec3d.Dot(su, sv), c = Vec3d.Dot(sv, sv), det = a * c - b * b;
        // (Not at a pole, where one of the two directions is nothing: nothing as numbers go, that is, a ball's
        // direction round its axis being some 1e-16 of its radius at the pole itself, not 0. Such a direction passes
        // every test made against its own length, and the answer was a slope of 1e14 along u.)
        if (det > 1e-18 * a * c && a > 1e-20 * c && c > 1e-20 * a)
        {
            // A curve that runs a hair off the surface (a fitted spline, within the tolerance) is the point under
            // it pushed out along the normal by that hair: point = S + off·n. Its direction is then
            // (∂u + off·∂n/∂u)·u' + (∂v + off·∂n/∂v)·v' (+ a part along n), so the two directions to solve with
            // are those, not ∂u and ∂v alone. Left out, (u', v') would be wrong by the hair times the surface's
            // curvature, and so would every area and volume measured along this trace.
            var normal = Vec3d.Cross(su, sv);
            double nl = normal.Length;
            if (nl > 0)
            {
                normal /= nl;
                double off = Vec3d.Dot(Curve.At(t) - on, normal);
                if (Math.Abs(off) > 1e-13 * (1 + on.Length))
                {
                    Vec3d Unit(double u, double v) { Surface.Eval(u, v, out _, out var xu, out var xv); return Vec3d.Cross(xu, xv).Normalized(); }
                    double hu = 1e-5 * (1 + Math.Abs(uv.X)), hv = 1e-5 * (1 + Math.Abs(uv.Y));
                    su += (Unit(uv.X + hu, uv.Y) - Unit(uv.X - hu, uv.Y)) * (off / (2 * hu));
                    sv += (Unit(uv.X, uv.Y + hv) - Unit(uv.X, uv.Y - hv)) * (off / (2 * hv));
                    a = Vec3d.Dot(su, su); b = Vec3d.Dot(su, sv); c = Vec3d.Dot(sv, sv); det = a * c - b * b;
                }
            }
            double e = Vec3d.Dot(d, su), f = Vec3d.Dot(d, sv);
            return new Vec2d((e * c - f * b) / det, (f * a - e * b) / det);
        }
        // At a pole the surface has no usable directions: take the slope of the (u, v) curve itself.
        double h = (T1 - T0) * 1e-5, ta = Math.Max(T0, t - h), tb = Math.Min(T1, t + h);
        return (At(tb) - At(ta)) / (tb - ta);
    }

    public override IEnumerable<double> Breaks(double a, double b) => Curve.Breaks(a, b);

    /// <summary>
    /// The same curve as a cubic spline with the same parameter, for programs that need pcurves of a standard kind.
    /// Built from pieces that match the curve's position and direction at their ends; the number of pieces is doubled
    /// until the surface point of the spline is within <paramref name="tolerance"/> (a length in space) of the trace's.
    /// </summary>
    /// <remarks>
    /// The direction at each join is <see cref="Deriv"/>'s where the edge lies on the surface. That one answers
    /// from the edge's direction in space laid into the surface's two directions, which is the trace's slope
    /// only for such an edge. An edge kept where a file has it, a few thousandths of a millimetre beside its
    /// face, has a trace that runs a little faster or slower than that (by the gap over the radius the surface
    /// bends with: a part in ten thousand), and pieces built on such slopes never came within 1e-7 mm however
    /// many there were: every such trace went out as 2048 pieces, six thousand control points, megabytes of
    /// them a body. For those the direction is taken from the trace's own points at the joins round it (the
    /// slope of the quartic through five of them), and a few dozen pieces do.
    /// And the trace is followed in stretches, from one place where the edge's own curve changes its rate of
    /// bending at a stroke to the next (a spline's knots written all but as often as its degree: other programs
    /// write curves of degree eight with every knot seven times). The trace's slope has a corner in it there, and
    /// a piece laid across one cannot follow it however short; pieces that end there can.
    /// </remarks>
    public BSpline2 ToSpline(double tolerance)
    {
        // Does the edge lie on the surface? Then Deriv is the trace's slope, and is asked: it is exact at every
        // join, whatever the edge's curve does between two joins. Told by holding it against the slope of the
        // trace's own points at a few places.
        bool beside = false;
        double hair = 1e-6 * (T1 - T0);
        for (int k = 1; k <= 5 && !beside; k++)
        {
            double t = T0 + (T1 - T0) * k / 6;
            Vec2d own = (At(t + hair) - At(t - hair)) / (2 * hair), said = Deriv(t);
            beside = (own - said).Length > 1e-5 * Math.Max(own.Length, said.Length);
        }
        // In one run first, which does for a trace that is smooth all along (most are): with the slopes Deriv
        // gives if the edge is on the surface, and if that does not come near enough in 256 pieces, or the edge
        // is beside the surface, with the slopes of the trace's own points. Then stretch by stretch between the
        // places where the edge's own curve changes its rate of bending at a stroke (see the remarks); or, with
        // none of those or too many to give each a few pieces, in one run of as many pieces as there can be.
        var cuts = new List<double> { T0, T1 };
        var (whole, reached) = beside ? (new List<Vec2d>(), false) : Stretch(T0, T1, tolerance, 16, 256, false);
        if (!reached) (whole, reached) = Stretch(T0, T1, tolerance, 16, 256, true);
        var parts = new List<List<Vec2d>> { whole };
        if (!reached)
        {
            var kinks = Curve is BSpline3 spline ? spline.Kinks(T0, T1).Where(k => k > T0 + 1e-9 * (T1 - T0) && k < T1 - 1e-9 * (T1 - T0)).ToList() : new List<double>();
            if (kinks.Count is > 0 and < 128)
            {
                cuts.InsertRange(1, kinks);
                parts.Clear();
                for (int s = 0; s + 1 < cuts.Count; s++) parts.Add(Stretch(cuts[s], cuts[s + 1], tolerance, 4, Math.Max(16, 2048 / (cuts.Count - 1)), true).Poles);
            }
            else parts[0] = Stretch(T0, T1, tolerance, 512, 2048, beside).Poles;
        }
        var knots = new List<double>(); var poles = new List<Vec2d> { parts[0][0] };
        for (int k = 0; k < 4; k++) knots.Add(T0);
        for (int s = 0; s < parts.Count; s++)
        {
            // (Its first point is the last of the stretch before.)
            poles.AddRange(parts[s].Skip(1));
            int pieces = (parts[s].Count - 1) / 3;
            for (int i = 1; i <= pieces; i++)
            {
                double t = i == pieces ? cuts[s + 1] : cuts[s] + (cuts[s + 1] - cuts[s]) * i / pieces;
                for (int k = 0; k < (i == pieces && s == parts.Count - 1 ? 4 : 3); k++) knots.Add(t);
            }
        }
        return new BSpline2(3, knots.ToArray(), poles.ToArray());
    }

    /// <summary>
    /// One stretch of the trace as cubic pieces of equal length in the parameter: their control points, four to
    /// a piece with each join's shared. The number of pieces is doubled from <paramref name="least"/> until the
    /// spline's surface point is within the tolerance of the trace's (Reached), or there are
    /// <paramref name="most"/> of them.
    /// </summary>
    /// <param name="own">The slope at each join from the trace's own points at the joins round it (the slope of
    /// the quartic through five of them); otherwise as <see cref="Deriv"/> gives it.</param>
    private (List<Vec2d> Poles, bool Reached) Stretch(double from, double to, double tolerance, int least, int most, bool own)
    {
        for (int n = least; ; n *= 2)
        {
            double h = (to - from) / n;
            var at = new Vec2d[n + 1];
            for (int i = 0; i <= n; i++) at[i] = At(i == n ? to : from + h * i);
            Vec2d Slope(int i)
            {
                if (!own) return Deriv(i == n ? to : from + h * i);
                if (i == 0) return (at[0] * -25 + at[1] * 48 - at[2] * 36 + at[3] * 16 - at[4] * 3) / (12 * h);
                if (i == 1) return (at[0] * -3 - at[1] * 10 + at[2] * 18 - at[3] * 6 + at[4]) / (12 * h);
                if (i == n - 1) return (at[n] * 3 + at[n - 1] * 10 - at[n - 2] * 18 + at[n - 3] * 6 - at[n - 4]) / (12 * h);
                if (i == n) return (at[n] * 25 - at[n - 1] * 48 + at[n - 2] * 36 - at[n - 3] * 16 + at[n - 4] * 3) / (12 * h);
                return (at[i - 2] - at[i - 1] * 8 + at[i + 1] * 8 - at[i + 2]) / (12 * h);
            }
            var poles = new List<Vec2d>(3 * n + 1) { at[0] };
            Vec2d d0 = Slope(0);
            for (int i = 1; i <= n; i++)
            {
                Vec2d d1 = Slope(i);
                poles.Add(at[i - 1] + d0 * (h / 3)); poles.Add(at[i] - d1 * (h / 3)); poles.Add(at[i]);
                d0 = d1;
            }
            // Compared on the surface with the exact trace (not with the space curve, which may itself be a
            // hair off the surface when it is a fitted intersection curve), at four places within each piece.
            double worst = 0;
            for (int i = 0; i < 4 * n && worst <= tolerance; i++)
            {
                int piece = i / 4;
                double x = (i % 4 + 0.5) / 4, y = 1 - x;
                Vec2d a = poles[3 * piece], b = poles[3 * piece + 1], c = poles[3 * piece + 2], d = poles[3 * piece + 3];
                Vec2d uv = a * (y * y * y) + b * (3 * y * y * x) + c * (3 * y * x * x) + d * (x * x * x), exact = At(from + h * (piece + x));
                worst = Math.Max(worst, Vec3d.Distance(Surface.At(uv.X, uv.Y), Surface.At(exact.X, exact.Y)));
            }
            if (worst <= tolerance) return (poles, true);
            if (n >= most) return (poles, false);
        }
    }
}

/// <summary>Small numeric helpers shared by the curves and surfaces.</summary>
public static class Geo
{
    /// <summary>
    /// Straight pieces for an arc of this radius and sweep: the chord's sag r·(1 − cos(θ/2)) stays within the
    /// deflection and no piece turns more than the angle.
    /// </summary>
    public static int ArcPieces(double radius, double sweep, double defl, double ang)
    {
        if (!(radius > 0) || !(sweep > 0)) return 1;
        double step = AngleStep(radius, defl, ang);
        int n = Math.Clamp((int)Math.Ceiling(sweep / step - 1e-9), 1, 4096);
        // A full turn in a multiple of four pieces: the points then include the four quarter points, so a circle's
        // mesh is as wide and as high as the circle and looks the same from every side.
        return Math.Abs(sweep - MathX.TwoPi) < 1e-9 ? (n + 3) / 4 * 4 : n;
    }

    /// <summary>Largest angular step on a circle of this radius within the deflection and the angle limit.</summary>
    public static double AngleStep(double radius, double defl, double ang)
    {
        double byChord = radius > 0 ? 2 * Math.Acos(Math.Max(-1, 1 - Math.Max(defl, radius * 1e-7) / radius)) : ang;
        return Math.Max(1e-4, Math.Min(byChord, ang));
    }

    /// <summary>Index of the knot span holding t (the last span for the end of the range). n = number of poles.</summary>
    public static int FindSpan(double[] knots, int degree, int n, double t)
    {
        if (t >= knots[n]) return n - 1;
        if (t <= knots[degree]) return degree;
        int lo = degree, hi = n;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (t < knots[mid]) hi = mid; else lo = mid;
        }
        return lo;
    }

    /// <summary>
    /// The degree + 1 nonzero basis functions at t in the given span, by themselves: the same numbers to the last
    /// digit as <see cref="BasisAndDeriv"/> gives (the same steps in the same order), without what the
    /// derivatives take. Most of what is asked of a spline is where it is, not which way it goes.
    /// </summary>
    public static void Basis(double[] knots, int p, int span, double t, Span<double> n)
    {
        Span<double> left = stackalloc double[p + 1], right = stackalloc double[p + 1];
        n[0] = 1;
        for (int j = 1; j <= p; j++)
        {
            left[j] = t - knots[span + 1 - j];
            right[j] = knots[span + j] - t;
            double saved = 0;
            for (int r = 0; r < j; r++)
            {
                double tmp = n[r] / (right[r + 1] + left[j - r]);
                n[r] = saved + right[r + 1] * tmp;
                saved = left[j - r] * tmp;
            }
            n[j] = saved;
        }
    }

    /// <summary>The degree + 1 nonzero basis functions at t in the given span, and their first derivatives.</summary>
    public static void BasisAndDeriv(double[] knots, int p, int span, double t, Span<double> n, Span<double> dn)
    {
        // Cox–de Boor recursion, keeping the basis of degree p − 1 to form the derivative:
        // N'(i,p) = p·( N(i,p−1)/(k[i+p] − k[i]) − N(i+1,p−1)/(k[i+p+1] − k[i+1]) ).
        Span<double> left = stackalloc double[p + 1], right = stackalloc double[p + 1], lower = stackalloc double[p + 1];
        n[0] = 1;
        for (int j = 1; j <= p; j++)
        {
            if (j == p) for (int r = 0; r < p; r++) lower[r] = n[r];
            left[j] = t - knots[span + 1 - j];
            right[j] = knots[span + j] - t;
            double saved = 0;
            for (int r = 0; r < j; r++)
            {
                double tmp = n[r] / (right[r + 1] + left[j - r]);
                n[r] = saved + right[r + 1] * tmp;
                saved = left[j - r] * tmp;
            }
            n[j] = saved;
        }
        if (p == 0) { dn[0] = 0; return; }
        for (int r = 0; r <= p; r++)
        {
            // Basis r of degree p belongs to pole i = span − p + r; the lower-degree functions involved are
            // lower[r − 1] (pole i) and lower[r] (pole i + 1).
            int i = span - p + r;
            double d = 0;
            if (r > 0) { double den = knots[i + p] - knots[i]; if (den > 0) d += lower[r - 1] / den; }
            if (r < p) { double den = knots[i + p + 1] - knots[i + 1]; if (den > 0) d -= lower[r] / den; }
            dn[r] = p * d;
        }
    }

    /// <summary>
    /// The degree + 1 nonzero basis functions at t in the given span with their first and second derivatives (what
    /// a closest-point search on a spline surface needs: the surface's curvature as well as its slope).
    /// </summary>
    public static void BasisAndTwoDerivs(double[] knots, int p, int span, double t, Span<double> n, Span<double> d1, Span<double> d2)
    {
        // The NURBS Book, algorithm A2.3. A table is filled whose upper triangle holds the basis functions of every
        // degree up to p and whose lower triangle holds the knot differences they were divided by; a derivative of
        // order k is then a sum of basis functions of degree p − k over those differences.
        int w = p + 1;
        Span<double> ndu = stackalloc double[w * w], left = stackalloc double[w], right = stackalloc double[w];
        ndu[0] = 1;
        for (int j = 1; j <= p; j++)
        {
            left[j] = t - knots[span + 1 - j];
            right[j] = knots[span + j] - t;
            double saved = 0;
            for (int r = 0; r < j; r++)
            {
                ndu[j * w + r] = right[r + 1] + left[j - r];
                double tmp = ndu[r * w + j - 1] / ndu[j * w + r];
                ndu[r * w + j] = saved + right[r + 1] * tmp;
                saved = left[j - r] * tmp;
            }
            ndu[j * w + j] = saved;
        }
        for (int j = 0; j <= p; j++) { n[j] = ndu[j * w + p]; d1[j] = 0; d2[j] = 0; }
        Span<double> a = stackalloc double[2 * w];
        for (int r = 0; r <= p; r++)
        {
            int s1 = 0, s2 = 1;
            a[0] = 1;
            for (int k = 1; k <= Math.Min(2, p); k++)
            {
                double d = 0;
                int rk = r - k, pk = p - k;
                if (r >= k) { a[s2 * w] = a[s1 * w] / ndu[(pk + 1) * w + rk]; d = a[s2 * w] * ndu[rk * w + pk]; }
                int j1 = rk >= -1 ? 1 : -rk, j2 = r - 1 <= pk ? k - 1 : p - r;
                for (int j = j1; j <= j2; j++)
                {
                    a[s2 * w + j] = (a[s1 * w + j] - a[s1 * w + j - 1]) / ndu[(pk + 1) * w + rk + j];
                    d += a[s2 * w + j] * ndu[(rk + j) * w + pk];
                }
                if (r <= pk) { a[s2 * w + k] = -a[s1 * w + k - 1] / ndu[(pk + 1) * w + r]; d += a[s2 * w + k] * ndu[r * w + pk]; }
                if (k == 1) d1[r] = d * p; else d2[r] = d * p * (p - 1);
                (s1, s2) = (s2, s1);
            }
        }
    }

    /// <summary>Gauss–Legendre nodes and weights on [−1, 1] (computed once per order by Newton's method on the Legendre polynomial).</summary>
    public static (double[] X, double[] W) GaussLegendre(int n)
    {
        lock (GlCache)
        {
            if (GlCache.TryGetValue(n, out var hit)) return hit;
            var x = new double[n]; var w = new double[n];
            for (int i = 0; i < (n + 1) / 2; i++)
            {
                double z = Math.Cos(Math.PI * (i + 0.75) / (n + 0.5)), pp = 0;
                for (int it = 0; it < 100; it++)
                {
                    double p1 = 1, p2 = 0;
                    for (int j = 1; j <= n; j++) { double p3 = p2; p2 = p1; p1 = ((2.0 * j - 1) * z * p2 - (j - 1.0) * p3) / j; }
                    pp = n * (z * p1 - p2) / (z * z - 1);
                    double dz = p1 / pp;
                    z -= dz;
                    if (Math.Abs(dz) < 1e-15) break;
                }
                x[i] = -z; x[n - 1 - i] = z;
                w[i] = w[n - 1 - i] = 2 / ((1 - z * z) * pp * pp);
            }
            return GlCache[n] = (x, w);
        }
    }

    private static readonly Dictionary<int, (double[], double[])> GlCache = new();

    /// <summary>
    /// The parameter where f is smallest, searched from the best of the given steps: golden-section search between
    /// its neighbours, then (with f's derivative) a few secant steps on the derivative, which is far sharper than
    /// values of f can be near a minimum.
    /// </summary>
    /// <remarks>
    /// The best of the steps is not always next to the answer. Where f falls and rises steeply between two steps
    /// (the distance to a curve that runs past the point fast: a cut that climbs the side of a body almost along
    /// its length), the steps either side of the true place can both be worse than a step somewhere else altogether,
    /// by another stretch of the curve. So every step that is better than its neighbours is searched from (the best
    /// four of them at most), and the best answer kept.
    /// </remarks>
    /// <param name="ring">The first step and the last are one place (a curve that closes on itself, gone round
    /// once). When that place is the best of the steps, the answer may lie just after the first or just before the
    /// last, and both are looked at: looked for from the first only, a point just short of the curve's end would be
    /// given the end itself, as far off as the point is from there.</param>
    public static double Closest(IReadOnlyList<double> steps, Func<double, double> f, Func<double, double>? df = null, bool ring = false)
    {
        int n = steps.Count;
        var values = new double[n];
        int best = 0; double fb = double.MaxValue, most = 0;
        for (int i = 0; i < n; i++) { double v = values[i] = f(steps[i]); if (v < fb) { fb = v; best = i; } if (v > most) most = v; }
        double found = Closest(steps, f, df, best), least = f(found);
        // Another answer is taken only if it is better by more than rounding can make it: the two ends of a curve
        // that closes are one place, a point there is as near the one as the other to the last digit, and which
        // of them is given must not turn on that digit (it is the first, as it always was).
        double clearly = 1e-14 * most;
        void Try(int from)
        {
            if (from == best) return;
            double other = Closest(steps, f, df, from), value = f(other);
            if (value < least - clearly) { found = other; least = value; }
        }
        if (ring && n > 2 && (best == 0 || best == n - 1)) Try(best == 0 ? n - 1 : 0);
        // The other steps that are better than their neighbours, the best first.
        List<int>? dips = null;
        for (int i = 0; i < n; i++)
        {
            if (i == best || (i > 0 && !(values[i] < values[i - 1])) || (i < n - 1 && !(values[i] <= values[i + 1]))) continue;
            (dips ??= new List<int>()).Add(i);
        }
        if (dips != null)
        {
            dips.Sort((a, b) => values[a].CompareTo(values[b]));
            for (int k = 0; k < dips.Count && k < 3; k++) Try(dips[k]);
        }
        return found;
    }

    private static double Closest(IReadOnlyList<double> steps, Func<double, double> f, Func<double, double>? df, int best)
    {
        double lo = steps[Math.Max(0, best - 1)], hi = steps[Math.Min(steps.Count - 1, best + 1)];
        const double g = 0.6180339887498949;
        double x1 = hi - g * (hi - lo), x2 = lo + g * (hi - lo), f1 = f(x1), f2 = f(x2);
        for (int it = 0; it < 48 && hi - lo > 1e-14 * (1 + Math.Abs(lo)); it++)
        {
            if (f1 < f2) { hi = x2; x2 = x1; f2 = f1; x1 = hi - g * (hi - lo); f1 = f(x1); }
            else { lo = x1; x1 = x2; f1 = f2; x2 = lo + g * (hi - lo); f2 = f(x2); }
        }
        double t = 0.5 * (lo + hi);
        if (df == null) return t;
        // Secant steps on the derivative, kept inside the bracket the search started from.
        double a = steps[Math.Max(0, best - 1)], b = steps[Math.Min(steps.Count - 1, best + 1)];
        double t0 = t, d0 = df(t0), h = Math.Max(1e-6 * (b - a), 1e-9);
        double t1 = Math.Clamp(t0 + (t0 + h <= b ? h : -h), a, b), d1 = df(t1);
        for (int it = 0; it < 8 && d1 != d0 && Math.Abs(d1) > 0; it++)
        {
            double t2 = t1 - d1 * (t1 - t0) / (d1 - d0);
            if (!(t2 >= a && t2 <= b)) break;
            t0 = t1; d0 = d1; t1 = t2; d1 = df(t1);
            if (Math.Abs(t1 - t0) <= 1e-15 * (1 + Math.Abs(t1))) break;
        }
        // Which of the two is the better answer is told by the derivative (zero at the answer), not by f: near its
        // smallest value f is flat, and its values there differ by less than they can be computed to. (Judged by
        // f, the search's own answer, good to eight digits or so, would now and then be taken over the sharper one,
        // and whatever was then measured along a curve found this way would not settle.)
        return Math.Abs(d1) <= Math.Abs(df(t)) ? t1 : t;
    }

    /// <summary>
    /// The real roots of a polynomial (its numbers given the constant first), in order, each to full precision. A
    /// place where it only touches nothing is not one. Found between the roots of its slope, where it goes one way
    /// only: the slope's roots first, in the same manner, down to a straight line.
    /// </summary>
    public static double[] RealRoots(double[] c)
    {
        int n = c.Length - 1;
        double largest = 0;
        foreach (double x in c) largest = Math.Max(largest, Math.Abs(x));
        while (n > 0 && Math.Abs(c[n]) <= 1e-14 * largest) n--;
        if (n <= 0) return Array.Empty<double>();
        if (n == 1) return new[] { -c[0] / c[1] };
        double Value(double x) { double y = 0; for (int k = n; k >= 0; k--) y = y * x + c[k]; return y; }
        var slope = new double[n];
        for (int k = 1; k <= n; k++) slope[k - 1] = k * c[k];
        var flats = RealRoots(slope);
        // No root lies further out than this (Cauchy).
        double bound = 0;
        for (int k = 0; k < n; k++) bound = Math.Max(bound, Math.Abs(c[k] / c[n]));
        bound = 1 + bound;
        var ends = new List<double> { -bound };
        foreach (double f in flats) if (f > -bound && f < bound) ends.Add(f);
        ends.Add(bound);
        var roots = new List<double>();
        for (int i = 0; i + 1 < ends.Count; i++)
        {
            double a = ends[i], b = ends[i + 1], fa = Value(a), fb = Value(b);
            if (fa == 0) { if (i == 0) roots.Add(a); continue; }
            if (fb == 0) { roots.Add(b); continue; }
            if (fa > 0 == fb > 0) continue;
            for (int it = 0; it < 200; it++)
            {
                double mid = 0.5 * (a + b);
                if (mid == a || mid == b) break;
                double fm = Value(mid);
                if (fm == 0) { a = b = mid; break; }
                if (fm > 0 == fa > 0) { a = mid; fa = fm; } else b = mid;
            }
            roots.Add(0.5 * (a + b));
        }
        return roots.ToArray();
    }

    /// <summary>Where f changes sign between consecutive steps, each found by halving to full precision.</summary>
    /// <summary>
    /// The root of f between a and b, where it is known to have one sign at a (fa) and the other at b (fb): by
    /// Brent's method, which halves the stretch only when the curve through the last points does no better. Found
    /// to the last digit or two of the parameter in eight or ten askings, where halving alone takes near fifty;
    /// for an f that is costly to ask (the trace of an edge on a spline surface).
    /// </summary>
    public static double Root(double a, double fa, double b, double fb, Func<double, double> f)
    {
        double c = a, fc = fa, d = b - a, e = d;
        for (int it = 0; it < 100; it++)
        {
            if ((fb > 0) == (fc > 0)) { c = a; fc = fa; d = b - a; e = d; }
            if (Math.Abs(fc) < Math.Abs(fb)) { a = b; b = c; c = a; fa = fb; fb = fc; fc = fa; }
            double tol = 2e-16 * (1 + Math.Abs(b)), m = 0.5 * (c - b);
            if (Math.Abs(m) <= tol || fb == 0) return b;
            if (Math.Abs(e) >= tol && Math.Abs(fa) > Math.Abs(fb))
            {
                // The curve through two points, or through three where there are three, turned on its side.
                double p, q, s = fb / fa;
                if (a == c) { p = 2 * m * s; q = 1 - s; }
                else
                {
                    double r = fb / fc; q = fa / fc;
                    p = s * (2 * m * q * (q - r) - (b - a) * (r - 1));
                    q = (q - 1) * (r - 1) * (s - 1);
                }
                if (p > 0) q = -q; else p = -p;
                if (2 * p < Math.Min(3 * m * q - Math.Abs(tol * q), Math.Abs(e * q))) { e = d; d = p / q; }
                else { d = m; e = m; }
            }
            else { d = m; e = m; }
            a = b; fa = fb;
            b += Math.Abs(d) > tol ? d : (m > 0 ? tol : -tol);
            fb = f(b);
        }
        return b;
    }

    public static List<double> Roots(IReadOnlyList<double> steps, Func<double, double> f)
    {
        var roots = new List<double>();
        double ta = steps[0], fa = f(ta);
        if (fa == 0) roots.Add(ta);
        for (int i = 1; i < steps.Count; i++)
        {
            double tb = steps[i], fb = f(tb);
            if (fb == 0) roots.Add(tb);
            else if (fa != 0 && (fa < 0) != (fb < 0))
            {
                double lo = ta, hi = tb, flo = fa;
                for (int it = 0; it < 100 && hi - lo > 4e-16 * (1 + Math.Abs(lo)); it++)
                {
                    double mid = 0.5 * (lo + hi), fm = f(mid);
                    if (fm == 0) { lo = hi = mid; break; }
                    if ((fm < 0) == (flo < 0)) { lo = mid; flo = fm; } else hi = mid;
                }
                roots.Add(0.5 * (lo + hi));
            }
            ta = tb; fa = fb;
        }
        return roots;
    }
}
