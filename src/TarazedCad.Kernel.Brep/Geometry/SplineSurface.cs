using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// The free-form surface of the exact kernel: a B-spline surface (rational when it has weights, a "NURBS" surface).
//
// A net of control points, Poles[i, j], is blended by two sets of spline basis functions, one in u and one in v:
// S(u, v) = Σ Nᵢ(u)·Mⱼ(v)·Poles[i, j] (with weights: the same sum of weighted points over the sum of the weights).
// It is the one surface that can take any shape, which is what a loft through arbitrary outlines needs, and what the
// exchange formats mean by a free-form surface; lines, circles and ellipses fit it exactly (a circle as a rational
// curve of degree two), so the outlines a loft passes through stay exact.
//
// Like every other surface here it is closed under any affine map: mapping the control points maps the surface and
// leaves every (u, v) where it was.
//
// Unlike the others it has no formula for "which (u, v) is this point at": that is searched (Inverse), with the
// second derivatives so that the search settles as fast on a point off the surface as on one on it.

/// <summary>B-spline surface (NURBS when weighted): the general free-form surface.</summary>
public sealed class BSplineSurface : FreeSurface
{
    public int UDegree { get; }
    public int VDegree { get; }
    /// <summary>Full knot vectors (repeated knots written out): poles in that direction + degree + 1 values each.</summary>
    public double[] UKnots { get; }
    public double[] VKnots { get; }
    /// <summary>Control points, first index along u, second along v.</summary>
    public Vec3d[,] Poles { get; }
    /// <summary>One weight per control point, or null when not rational.</summary>
    public double[,]? Weights { get; }
    /// <summary>True when the surface closes on itself in u: its first and last rows of control points are the same.</summary>
    public override bool UClosed { get; }

    private readonly int _nu, _nv;
    /// <summary>The control points (and the weights) again, row after row in one line: what every point asked of the surface is read from.</summary>
    private readonly Vec3d[] _flat;
    private readonly double[]? _flatW;

    public BSplineSurface(int uDegree, int vDegree, double[] uKnots, double[] vKnots, Vec3d[,] poles, double[,]? weights = null)
    {
        _nu = poles.GetLength(0); _nv = poles.GetLength(1);
        if (uKnots.Length != _nu + uDegree + 1 || vKnots.Length != _nv + vDegree + 1) throw new ArgumentException("B-spline surface: knots must number poles + degree + 1 in each direction.");
        UDegree = uDegree; VDegree = vDegree; UKnots = uKnots; VKnots = vKnots; Poles = poles;
        bool weighted = false;
        if (weights != null)
            foreach (double w in weights) weighted |= Math.Abs(w - weights[0, 0]) > 1e-14;
        Weights = weighted ? weights : null;
        var box = Box3d.Empty;
        foreach (var p in poles) box.Add(p);
        double size = Math.Max(box.Diagonal, 1e-12);
        // (Four rows at least: with three, the first and last the same, it would go out and come back along itself.
        // One piece can close on itself as well as many: other programs write a full turn as a single piece of
        // degree six, ten or fourteen.)
        bool closed = _nu >= 4;
        for (int j = 0; j < _nv && closed; j++)
            closed = Vec3d.Distance(poles[0, j], poles[_nu - 1, j]) <= 1e-10 * size && (Weights == null || Math.Abs(Weights[0, j] - Weights[_nu - 1, j]) <= 1e-12);
        UClosed = closed;
        _flat = new Vec3d[_nu * _nv];
        for (int i = 0; i < _nu; i++)
            for (int j = 0; j < _nv; j++) _flat[i * _nv + j] = poles[i, j];
        if (Weights != null)
        {
            _flatW = new double[_nu * _nv];
            for (int i = 0; i < _nu; i++)
                for (int j = 0; j < _nv; j++) _flatW[i * _nv + j] = Weights[i, j];
        }
    }

    /// <summary>
    /// The point alone: the same sums as <see cref="Eval(double, double, bool, out Vec3d, out Vec3d, out Vec3d, out Vec3d, out Vec3d, out Vec3d)"/>
    /// makes for it, in the same order, and nothing for the derivatives (which are three quarters of that work).
    /// </summary>
    public override Vec3d At(double u, double v)
    {
        u = WrapU(u);
        int pu = UDegree, pv = VDegree;
        int spanU = Geo.FindSpan(UKnots, pu, _nu, u), spanV = Geo.FindSpan(VKnots, pv, _nv, v);
        Span<double> nu = stackalloc double[pu + 1], nv = stackalloc double[pv + 1];
        Geo.Basis(UKnots, pu, spanU, u, nu);
        Geo.Basis(VKnots, pv, spanV, v, nv);
        Vec3d a = Vec3d.Zero; double w = 0;
        for (int i = 0; i <= pu; i++)
        {
            int row = (spanU - pu + i) * _nv + spanV - pv;
            double ni = nu[i];
            if (_flatW is { } weights)
                for (int j = 0; j <= pv; j++) { double wt = weights[row + j], b = ni * nv[j]; a += _flat[row + j] * wt * b; w += wt * b; }
            else
                for (int j = 0; j <= pv; j++) { double b = ni * nv[j]; a += _flat[row + j] * 1.0 * b; w += 1.0 * b; }
        }
        return a / w;
    }

    /// <summary>
    /// The same surface reaching at least from u0 to u1 and from v0 to v1: where that is past its last line, its
    /// end knots moved out and its outer control points worked out again, so that every polynomial piece is the
    /// one it was (<see cref="Nurbs.Reclamped"/>). Within its old range it is the same point for point; beyond,
    /// it is what this surface gives there anyway (its end pieces carried on), now inside the range. Itself where
    /// nothing has to move; null where it cannot be done: past the ends of a direction that closes on itself, or
    /// a weighted surface whose weights do not stay positive that far out.
    /// </summary>
    /// <remarks>
    /// This kernel uses a spline surface a little past its last line where a face needs it. Another program takes
    /// the surface to end where its knots end; handed this one instead, it has the same surface with room for the face.
    /// </remarks>
    public BSplineSurface? Extended(double u0, double u1, double v0, double v1)
    {
        bool moreU = u0 < UFirst || u1 > ULast, moreV = v0 < VFirst || v1 > VLast;
        if (!moreU && !moreV) return this;
        if (moreU && UClosed) return null;
        var poles = new Nurbs.Pole[_nu, _nv];
        for (int i = 0; i < _nu; i++)
            for (int j = 0; j < _nv; j++) { double w = Weights?[i, j] ?? 1; poles[i, j] = new Nurbs.Pole(Poles[i, j] * w, w); }
        double[] uKnots = UKnots, vKnots = VKnots;
        if (moreU)
        {
            for (int j = 0; j < _nv; j++)
            {
                if (Nurbs.Reclamped(UDegree, UKnots, Enumerable.Range(0, _nu).Select(i => poles[i, j]).ToArray(), u0, u1) is not { } row) return null;
                uKnots = row.Knots;
                for (int i = 0; i < _nu; i++) poles[i, j] = row.Poles[i];
            }
        }
        if (moreV)
        {
            for (int i = 0; i < _nu; i++)
            {
                if (Nurbs.Reclamped(VDegree, VKnots, Enumerable.Range(0, _nv).Select(j => poles[i, j]).ToArray(), v0, v1) is not { } column) return null;
                vKnots = column.Knots;
                for (int j = 0; j < _nv; j++) poles[i, j] = column.Poles[j];
            }
        }
        var points = new Vec3d[_nu, _nv];
        double[,]? weights = Weights == null ? null : new double[_nu, _nv];
        for (int i = 0; i < _nu; i++)
            for (int j = 0; j < _nv; j++)
            {
                if (!(poles[i, j].W > 1e-9)) return null;
                points[i, j] = poles[i, j].Point;
                if (weights != null) weights[i, j] = poles[i, j].W;
            }
        return new BSplineSurface(UDegree, VDegree, uKnots, vKnots, points, weights);
    }

    public override double UFirst => UKnots[UDegree];
    public override double ULast => UKnots[_nu];
    public override double VFirst => VKnots[VDegree];
    public override double VLast => VKnots[_nv];

    /// <summary>
    /// Point, the two first derivatives and (when asked for) the three second derivatives ∂²/∂u², ∂²/∂u∂v, ∂²/∂v².
    /// Outside the knot range of a direction that is not closed the nearest piece's own polynomial carries on.
    /// </summary>
    public override void Eval(double u, double v, bool second, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv)
    {
        u = WrapU(u);
        int pu = UDegree, pv = VDegree;
        int spanU = Geo.FindSpan(UKnots, pu, _nu, u), spanV = Geo.FindSpan(VKnots, pv, _nv, v);
        Span<double> nu = stackalloc double[pu + 1], du = stackalloc double[pu + 1], ddu = stackalloc double[pu + 1];
        Span<double> nv = stackalloc double[pv + 1], dv = stackalloc double[pv + 1], ddv = stackalloc double[pv + 1];
        if (second)
        {
            Geo.BasisAndTwoDerivs(UKnots, pu, spanU, u, nu, du, ddu);
            Geo.BasisAndTwoDerivs(VKnots, pv, spanV, v, nv, dv, ddv);
        }
        else
        {
            Geo.BasisAndDeriv(UKnots, pu, spanU, u, nu, du);
            Geo.BasisAndDeriv(VKnots, pv, spanV, v, nv, dv);
        }
        // The weighted sums: a for the points (times their weights), w for the weights alone, each with its
        // derivatives. Without weights w is 1 and its derivatives 0.
        Vec3d a = Vec3d.Zero, au = Vec3d.Zero, av = Vec3d.Zero, auu = Vec3d.Zero, auv = Vec3d.Zero, avv = Vec3d.Zero;
        double w = 0, wu = 0, wv = 0, wuu = 0, wuv = 0, wvv = 0;
        for (int i = 0; i <= pu; i++)
        {
            int ki = spanU - pu + i;
            for (int j = 0; j <= pv; j++)
            {
                int kj = spanV - pv + j;
                double wt = _flatW?[ki * _nv + kj] ?? 1;
                var q = _flat[ki * _nv + kj] * wt;
                double b = nu[i] * nv[j], bu = du[i] * nv[j], bv = nu[i] * dv[j];
                a += q * b; au += q * bu; av += q * bv;
                w += wt * b; wu += wt * bu; wv += wt * bv;
                if (!second) continue;
                double buu = ddu[i] * nv[j], buv = du[i] * dv[j], bvv = nu[i] * ddv[j];
                auu += q * buu; auv += q * buv; avv += q * bvv;
                wuu += wt * buu; wuv += wt * buv; wvv += wt * bvv;
            }
        }
        // The quotient rule, once and twice.
        p = a / w;
        su = (au - p * wu) / w;
        sv = (av - p * wv) / w;
        if (second)
        {
            suu = (auu - su * (2 * wu) - p * wuu) / w;
            suv = (auv - su * wv - sv * wu - p * wuv) / w;
            svv = (avv - sv * (2 * wv) - p * wvv) / w;
        }
        else suu = suv = svv = Vec3d.Zero;
    }

    public override Surface Transformed(Mat4d m)
    {
        var poles = new Vec3d[_nu, _nv];
        for (int i = 0; i < _nu; i++)
            for (int j = 0; j < _nv; j++) poles[i, j] = m.TransformPoint(Poles[i, j]);
        return new BSplineSurface(UDegree, VDegree, UKnots, VKnots, poles, Weights);
    }

    // ---- searching, display mesh, integration ----

    public override void Describe(MeshFace f, bool sense) { f.Kind = SurfaceKind.BSpline; }

    /// <summary>A few steps to every knot span (a spline bends at most once per span and degree), not more than 64 a direction.</summary>
    protected override (double[] U, double[] V) NetSteps()
    {
        static double[] Steps(double[] knots, int degree, int n)
        {
            var cuts = new List<double>();
            for (int i = degree; i <= n; i++) if (cuts.Count == 0 || knots[i] > cuts[^1]) cuts.Add(knots[i]);
            int per = Math.Max(1, Math.Min(degree == 1 ? 2 : 4, 64 / Math.Max(1, cuts.Count - 1)));
            var ts = new List<double> { cuts[0] };
            for (int i = 0; i + 1 < cuts.Count; i++)
                for (int k = 1; k <= per; k++) ts.Add(k == per ? cuts[i + 1] : cuts[i] + (cuts[i + 1] - cuts[i]) * k / per);
            return ts.ToArray();
        }
        return (Steps(UKnots, UDegree, _nu), Steps(VKnots, VDegree, _nv));
    }


    /// <summary>Polynomial pieces are integrated exactly in one go; weighted ones in four panels to the knot span.</summary>
    public override double UPanel
    {
        get
        {
            if (Weights == null) return double.PositiveInfinity;
            double least = double.MaxValue;
            for (int i = UDegree; i < _nu; i++) if (UKnots[i + 1] > UKnots[i]) least = Math.Min(least, UKnots[i + 1] - UKnots[i]);
            return least / 4;
        }
    }

    public override IEnumerable<double> UBreaks(double a, double b)
    {
        double period = UClosed ? ULast - UFirst : 0;
        int from = period > 0 ? (int)Math.Floor((a - UFirst) / period) : 0, to = period > 0 ? (int)Math.Floor((b - UFirst) / period) : 0;
        double last = double.NaN;
        for (int turn = from; turn <= to; turn++)
            for (int i = UDegree; i <= _nu; i++)
            {
                double k = UKnots[i] + turn * period;
                if (k > a + 1e-12 && k < b - 1e-12 && k != last) { last = k; yield return k; }
            }
    }

    public override IEnumerable<double> VBreaks(double a, double b)
    {
        double last = double.NaN;
        for (int i = VDegree; i <= _nv; i++)
        {
            double k = VKnots[i];
            if (k > a + 1e-12 && k < b - 1e-12 && k != last) { last = k; yield return k; }
        }
    }

    /// <summary>The line of control points at the first (or last) value of u: the control points of the surface's edge there, a curve in v.</summary>
    public BSpline3 EdgeAlongV(bool last)
    {
        int i = last ? _nu - 1 : 0;
        var poles = new Vec3d[_nv];
        double[]? weights = Weights == null ? null : new double[_nv];
        for (int j = 0; j < _nv; j++) { poles[j] = Poles[i, j]; if (weights != null) weights[j] = Weights![i, j]; }
        return new BSpline3(VDegree, VKnots, poles, weights);
    }
}

/// <summary>
/// What the free-form surfaces share: no formula says which (u, v) a point is at, so it is searched for, and the
/// lines of the display mesh are placed by measuring how the surface bends.
/// </summary>
public abstract class FreeSurface : Surface
{
    /// <summary>The surface's own range of u and of v.</summary>
    public abstract double UFirst { get; }
    public abstract double ULast { get; }
    public abstract double VFirst { get; }
    public abstract double VLast { get; }
    /// <summary>True when the surface closes on itself in u (its line at the last u is its line at the first).</summary>
    public abstract bool UClosed { get; }
    public override double UPeriod => UClosed ? ULast - UFirst : 0;

    /// <summary>Point, first derivatives and (when asked for) second derivatives ∂²/∂u², ∂²/∂u∂v, ∂²/∂v².</summary>
    public abstract void Eval(double u, double v, bool second, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv);
    public override void Eval(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv) => Eval(u, v, false, out p, out su, out sv, out _, out _, out _);
    public override void Eval2(double u, double v, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv) => Eval(u, v, true, out p, out su, out sv, out suu, out suv, out svv);

    /// <summary>A closed surface carries on round: u outside its range is the same place one or more turns back.</summary>
    protected double WrapU(double u)
    {
        if (!UClosed || (u >= UFirst && u <= ULast)) return u;
        double period = ULast - UFirst;
        return u - Math.Floor((u - UFirst) / period) * period;
    }

    /// <summary>The values of u and of v of a coarse net over the surface, fine enough that a search can start from its nearest point.</summary>
    protected abstract (double[] U, double[] V) NetSteps();

    private double _size;
    /// <summary>How large the surface is (the diagonal of its net's box), for tolerances.</summary>
    protected double Size { get { if (_net == null) Net(); return _size; } }

    // ---- the (u, v) of a point ----

    /// <summary>How far past its last knots a direction that is not closed may be followed (as a part of its range).</summary>
    private const double Beyond = 0.1;

    /// <summary>A coarse net of points over the surface from which a search can start when nothing better is known.</summary>
    private (double[] U, double[] V, Vec3d[,] P)? _net;

    private (double[] U, double[] V, Vec3d[,] P) Net()
    {
        if (_net is { } have) return have;
        var (us, vs) = NetSteps();
        var pts = new Vec3d[us.Length, vs.Length];
        var box = Box3d.Empty;
        for (int i = 0; i < us.Length; i++)
            for (int j = 0; j < vs.Length; j++) box.Add(pts[i, j] = At(us[i], vs[j]));
        _size = Math.Max(box.Diagonal, 1e-12);
        _net = (us, vs, pts);
        return (us, vs, pts);
    }

    /// <summary>
    /// Newton's method for the nearest point of the surface to p, from a starting (u, v): the distance squared has
    /// to stop changing in both directions, and its second derivatives say how far to step. Kept inside the range
    /// (a little beyond it; right round, in a closed direction). Returns the distance reached.
    /// </summary>
    private double Nearest(Vec3d p, ref double u, ref double v)
    {
        double uRange = ULast - UFirst, vRange = VLast - VFirst;
        double uMin = UFirst - Beyond * uRange, uMax = ULast + Beyond * uRange, vMin = VFirst - Beyond * vRange, vMax = VLast + Beyond * vRange;
        // (Not past an end that is one point, the tip of a three-sided patch: followed on through its tip the
        // surface comes back over itself, and a point of the patch is found a second time there, outside the range.)
        var (tipU0, tipU1, tipV0, tipV1) = Shrunk();
        if (tipU0) uMin = UFirst;
        if (tipU1) uMax = ULast;
        if (tipV0) vMin = VFirst;
        if (tipV1) vMax = VLast;
        if (!UClosed) u = Math.Clamp(u, uMin, uMax);
        v = Math.Clamp(v, vMin, vMax);
        double f = (At(u, v) - p).LengthSquared;
        _settled = false;
        double beforeU = 0, beforeV = 0;
        for (int it = 0; it < 60; it++)
        {
            Eval(u, v, true, out var s, out var su, out var sv, out var suu, out var suv, out var svv);
            var r = s - p;
            double gu = Vec3d.Dot(r, su), gv = Vec3d.Dot(r, sv);
            // At a limit of the range, with the distance still falling beyond it: that direction is settled.
            bool fixU = !UClosed && ((u <= uMin && gu > 0) || (u >= uMax && gu < 0));
            bool fixV = (v <= vMin && gv > 0) || (v >= vMax && gv < 0);
            double aa = Vec3d.Dot(su, su), ab = Vec3d.Dot(su, sv), bb = Vec3d.Dot(sv, sv);
            double huu = aa + Vec3d.Dot(r, suu), huv = ab + Vec3d.Dot(r, suv), hvv = bb + Vec3d.Dot(r, svv);
            // Where the curvature terms would make the step uphill (far from the surface, on its hollow side), they
            // are left out: the step is then towards the foot on the tangent plane.
            if (!(huu > 0 && hvv > 0 && huu * hvv - huv * huv > 1e-12 * huu * hvv)) { huu = aa; huv = ab; hvv = bb; }
            double du, dv, det = huu * hvv - huv * huv;
            if (fixU && fixV) { _settled = true; break; }
            if (fixU) { du = 0; dv = hvv > 0 ? -gv / hvv : 0; }
            else if (fixV) { dv = 0; du = huu > 0 ? -gu / huu : 0; }
            else if (det > 1e-14 * huu * hvv && huu > 0 && hvv > 0) { du = -(gu * hvv - gv * huv) / det; dv = -(gv * huu - gu * huv) / det; }
            else { du = huu > 0 ? -gu / huu : 0; dv = hvv > 0 ? -gv / hvv : 0; }
            // No step longer than a quarter of the range at once; halved while it does not bring the point nearer.
            double scale = Math.Min(1, Math.Min(0.25 * uRange / Math.Max(Math.Abs(du), 1e-300), 0.25 * vRange / Math.Max(Math.Abs(dv), 1e-300)));
            du *= scale; dv *= scale;
            bool moved = false;
            // (A step this small is Newton's method closing in: it is taken as it is. The distance no longer
            // tells one such step from the next, being the same to the last digit, and would stop the search a
            // hair short of where it is going.)
            bool closing = Math.Abs(du) <= 1e-6 * uRange && Math.Abs(dv) <= 1e-6 * vRange;
            for (int half = 0; half < 12; half++)
            {
                double un = UClosed ? u + du : Math.Clamp(u + du, uMin, uMax), vn = Math.Clamp(v + dv, vMin, vMax);
                double fn = (At(un, vn) - p).LengthSquared;
                if (fn <= f || closing)
                {
                    moved = un != u || vn != v;
                    du = un - u; dv = vn - v;
                    u = un; v = vn; f = fn;
                    break;
                }
                du *= 0.5; dv *= 0.5;
            }
            if (!moved || (Math.Abs(du) <= 1e-15 * uRange && Math.Abs(dv) <= 1e-15 * vRange)) { _settled = true; break; }
            // At the last digits the steps stop getting smaller and turn back on themselves: what is left of them
            // is rounding (the point's distance from the surface is the difference of two numbers the size of its
            // coordinates, and a part far from the origin has that many digits fewer to find its foot with). A
            // step of a million-millionth of the range that goes back against the one before it is such a step,
            // and the search has come to rest. (Asked to get under a thousand-million-millionth it wandered on
            // there, to and fro, one search in thirteen for all sixty steps it may take, and was then counted as
            // not having come to rest at all. Steps as small that keep going one way are another thing, a search
            // creeping along a hollow: those go on as before, and a search that runs out of steps so is still
            // said not to have come to rest, which sends the caller to look over the whole surface.)
            double stepU = du / uRange, stepV = dv / vRange;
            if (closing && Math.Abs(stepU) <= 1e-12 && Math.Abs(stepV) <= 1e-12 && stepU * beforeU + stepV * beforeV < 0) { _settled = true; break; }
            beforeU = stepU; beforeV = stepV;
        }
        return Math.Sqrt(f);
    }

    /// <summary>
    /// Whether the last search on this thread came to rest, as against running out of steps while still moving.
    /// (A search begun exactly where the distance is greatest along the surface, at the point of a round outline
    /// straight across from the point asked about, has nothing to go by but rounding error, creeps for dozens of
    /// steps and is cut off a hair short of where it was going: a thousandth of a millimetre from a point that
    /// lies on the surface.)
    /// </summary>
    [ThreadStatic] private static bool _settled;

    public override Vec2d Inverse(Vec3d p, Vec2d near)
    {
        double bestU = double.NaN, bestV = double.NaN, best = double.MaxValue;
        // From where the caller thinks it is: for a point on the surface that is nearly always right, and the search
        // is over in a step or two.
        if (!double.IsNaN(near.X) && !double.IsNaN(near.Y))
        {
            double u = near.X, v = near.Y;
            best = Nearest(p, ref u, ref v); bestU = u; bestV = v;
        }
        // Not on the surface there (a point off the surface, or a guess on the wrong part of it): also from the
        // nearest point of a coarse net over the whole surface, and the nearer of the two results counts.
        // (A point a little way off the surface whose foot was found from the caller's place is taken there: an
        // edge read from a file that runs a micron beside its face is asked about thousands of times, and each time
        // the whole net was gone through for nothing. A thousandth of the surface's size is "a little way".)
        // (Or the search from the caller's place did not come to rest at all: its answer is none. Or it came to
        // rest well outside the range, on the surface as carried on past its edge, and not on the point: carried on,
        // a surface is a guess, and one that goes round more than once, as a loft round a ring does, passes close
        // by its own far side there, so that a point lying on that far side was given a foot out here instead.)
        bool outside = !double.IsNaN(bestU) && (
            !UClosed && (bestU < UFirst - 0.01 * (ULast - UFirst) || bestU > ULast + 0.01 * (ULast - UFirst)) ||
            bestV < VFirst - 0.01 * (VLast - VFirst) || bestV > VLast + 0.01 * (VLast - VFirst));
        if (best > 1e-3 * Size || (!_settled || outside) && best > 1e-9 * Size)
        {
            var (us, vs, pts) = Net();
            int bi = 0, bj = 0; double bd = double.MaxValue;
            for (int i = 0; i < us.Length; i++)
                for (int j = 0; j < vs.Length; j++)
                {
                    double d = (pts[i, j] - p).LengthSquared;
                    if (d < bd) { bd = d; bi = i; bj = j; }
                }
            double u = us[bi], v = vs[bj];
            double reached = Nearest(p, ref u, ref v);
            if (reached < best - 1e-9 * Size) { best = reached; bestU = u; bestV = v; }
        }
        // A surface that comes round almost to where it began (the face of a split ring: its two ends are a
        // fraction of a millimetre apart) has a point of its one end next to its other end too. Begun from the net
        // at the wrong end, the search runs out past that end onto the surface as carried on and rests there, a
        // gap's width from a point that lies exactly on the far end. A result out past an end that is not on the
        // point is asked again from the nearest point of the net's other half in that direction.
        if (best > 1e-9 * Size)
        {
            double uRange = ULast - UFirst, vRange = VLast - VFirst;
            int pastU = UClosed ? 0 : bestU < UFirst - 1e-9 * uRange ? -1 : bestU > ULast + 1e-9 * uRange ? 1 : 0;
            int pastV = bestV < VFirst - 1e-9 * vRange ? -1 : bestV > VLast + 1e-9 * vRange ? 1 : 0;
            if (pastU != 0 || pastV != 0)
            {
                var (us, vs, pts) = Net();
                int bi = -1, bj = -1; double bd = double.MaxValue;
                for (int i = 0; i < us.Length; i++)
                {
                    if (pastU < 0 && 2 * i < us.Length - 1 || pastU > 0 && 2 * i > us.Length - 1) continue;
                    for (int j = 0; j < vs.Length; j++)
                    {
                        if (pastV < 0 && 2 * j < vs.Length - 1 || pastV > 0 && 2 * j > vs.Length - 1) continue;
                        double d = (pts[i, j] - p).LengthSquared;
                        if (d < bd) { bd = d; bi = i; bj = j; }
                    }
                }
                if (bi >= 0)
                {
                    double u = us[bi], v = vs[bj];
                    double reached = Nearest(p, ref u, ref v);
                    if (reached < best - 1e-9 * Size) { best = reached; bestU = u; bestV = v; }
                }
            }
        }
        // Where the surface shrinks to a point at one end (a three-sided patch: every u is at that one point), a
        // search can come to rest at the point with any u: the distance no longer changes along the end, and need
        // not fall on the way in along the line the search happens to be on, though it falls along another. (A
        // patch like an eighth of a ball, asked about a point on one of its two long sides a little way from the
        // tip: on the way in along the other side the distance only grows.) A result at such an end that is not
        // the point asked about is asked again from the nearest point of the net's next line in from that end.
        if (best > 1e-9 * Size)
        {
            var (us, vs, pts) = Net();
            var (atU0, atU1, atV0, atV1) = Shrunk();
            double uRange = ULast - UFirst, vRange = VLast - VFirst;
            int line = -1; bool alongU = false;
            if (vs.Length > 2 && atV0 && bestV <= VFirst + 1e-9 * vRange) line = 1;
            else if (vs.Length > 2 && atV1 && bestV >= VLast - 1e-9 * vRange) line = vs.Length - 2;
            else if (us.Length > 2 && atU0 && bestU <= UFirst + 1e-9 * uRange) { line = 1; alongU = true; }
            else if (us.Length > 2 && atU1 && bestU >= ULast - 1e-9 * uRange) { line = us.Length - 2; alongU = true; }
            if (line >= 0)
            {
                int nearest = 0; double least = double.MaxValue;
                for (int k = 0; k < (alongU ? vs.Length : us.Length); k++)
                {
                    double d = ((alongU ? pts[line, k] : pts[k, line]) - p).LengthSquared;
                    if (d < least) { least = d; nearest = k; }
                }
                double u = alongU ? us[line] : us[nearest], v = alongU ? vs[nearest] : vs[line];
                double reached = Nearest(p, ref u, ref v);
                if (reached < best - 1e-9 * Size) { best = reached; bestU = u; bestV = v; }
            }
        }
        if (UClosed && !double.IsNaN(near.X))
        {
            double period = ULast - UFirst;
            bestU += Math.Round((near.X - bestU) / period) * period;
        }
        return new Vec2d(bestU, bestV);
    }

    private (Vec3d[] Points, double Reach)? _wide;
    /// <summary>
    /// How far a point is from the surface at the least, the surface taken as far past its edges as the search for
    /// its nearest point goes (see Beyond); nothing where the point may be close. Quick: from a net of points over
    /// the surface and how far from one of them a point of the surface can be, with no search. For one who asks
    /// about a row of points only to find where the row passes through the surface (a ray, an edge of another
    /// body): the nearest point need then be searched for only where this is no more than a step of the row.
    /// </summary>
    public double AtLeast(Vec3d p)
    {
        if (_wide is not { } wide)
        {
            double uRange = ULast - UFirst, vRange = VLast - VFirst;
            var (tipU0, tipU1, tipV0, tipV1) = Shrunk();
            double u0 = UClosed || tipU0 ? UFirst : UFirst - Beyond * uRange, u1 = UClosed || tipU1 ? ULast : ULast + Beyond * uRange;
            double v0 = tipV0 ? VFirst : VFirst - Beyond * vRange, v1 = tipV1 ? VLast : VLast + Beyond * vRange;
            // About 1,600 points, in cells about as long as they are wide.
            double longU = 0, longV = 0;
            for (int i = 0; i <= 8; i++)
            {
                double alongU = 0, alongV = 0;
                for (int j = 0; j < 8; j++)
                {
                    alongU += Vec3d.Distance(At(u0 + (u1 - u0) * j / 8, v0 + (v1 - v0) * i / 8), At(u0 + (u1 - u0) * (j + 1) / 8, v0 + (v1 - v0) * i / 8));
                    alongV += Vec3d.Distance(At(u0 + (u1 - u0) * i / 8, v0 + (v1 - v0) * j / 8), At(u0 + (u1 - u0) * i / 8, v0 + (v1 - v0) * (j + 1) / 8));
                }
                longU = Math.Max(longU, alongU); longV = Math.Max(longV, alongV);
            }
            const int cells = 1600;
            int n = (int)Math.Clamp(Math.Round(Math.Sqrt(cells * (longU + 1e-300) / (longV + 1e-300))), 8, cells / 8), m = cells / n;
            var grid = new Vec3d[n + 1, m + 1];
            var points = new Vec3d[(n + 1) * (m + 1)];
            double stepU = 0, stepV = 0;
            for (int i = 0; i <= n; i++)
                for (int j = 0; j <= m; j++)
                {
                    points[i * (m + 1) + j] = grid[i, j] = At(u0 + (u1 - u0) * i / n, v0 + (v1 - v0) * j / m);
                    if (i > 0) stepU = Math.Max(stepU, Vec3d.Distance(grid[i, j], grid[i - 1, j]));
                    if (j > 0) stepV = Math.Max(stepV, Vec3d.Distance(grid[i, j], grid[i, j - 1]));
                }
            // Half a cell each way at most from a point of the net, and a little over for the surface bending between them.
            _wide = wide = (points, 0.6 * (stepU + stepV));
        }
        double least = double.MaxValue;
        foreach (var q in wide.Points) least = Math.Min(least, (q - p).LengthSquared);
        return Math.Max(0, Math.Sqrt(least) - wide.Reach);
    }

    private (bool U0, bool U1, bool V0, bool V1)? _shrunk;
    /// <summary>Which ends of the surface's range are one point (the tip of a three-sided patch), seen at the net's lines.</summary>
    private (bool U0, bool U1, bool V0, bool V1) Shrunk()
    {
        if (_shrunk is { } have) return have;
        var (us, vs, _) = Net();
        double same = 1e-9 * Size;
        bool AlongU(double v) { var first = At(us[0], v); return us.All(u => Vec3d.Distance(At(u, v), first) <= same); }
        bool AlongV(double u) { var first = At(u, vs[0]); return vs.All(v => Vec3d.Distance(At(u, v), first) <= same); }
        var found = (AlongV(UFirst), AlongV(ULast), AlongU(VFirst), AlongU(VLast));
        _shrunk = found;
        return found;
    }

    // ---- display mesh ----

    public override void Grid(double u0, double u1, double v0, double v1, double defl, double ang, List<double> us, List<double> vs)
    {
        // Lines along each direction: as many even steps as the most curved of a few lines across the patch needs
        // to stay within the deflection and the angle (none where the surface is straight that way).
        int Pieces(bool alongU)
        {
            double a = alongU ? u0 : v0, b = alongU ? u1 : v1;
            int n = 1;
            for (; n < 256; n *= 2)
            {
                bool fine = true;
                for (int line = 0; line <= 4 && fine; line++)
                {
                    double other = alongU ? v0 + (v1 - v0) * line / 4 : u0 + (u1 - u0) * line / 4;
                    Vec3d P(double t) => alongU ? At(t, other) : At(other, t);
                    var last = P(a);
                    for (int i = 0; i < n && fine; i++)
                    {
                        double ta = a + (b - a) * i / n, tb = a + (b - a) * (i + 1) / n;
                        Vec3d mid = P(0.5 * (ta + tb)), end = P(tb);
                        if (Vec3d.Distance(mid, (last + end) * 0.5) > defl) fine = false;
                        Vec3d d1 = mid - last, d2 = end - mid;
                        double l1 = d1.Length, l2 = d2.Length;
                        if (fine && l1 > 1e-14 && l2 > 1e-14 && Math.Acos(MathX.Clamp(Vec3d.Dot(d1, d2) / (l1 * l2), -1, 1)) > 0.5 * ang) fine = false;
                        last = end;
                    }
                }
                if (fine) break;
            }
            return n;
        }
        int nu = Pieces(true), nv = Pieces(false);
        // A patch can be straight both ways and still not flat (a twisted strip): the middle of each cell of the
        // grid must lie within the deflection of the middle of either diagonal (one of which the cell's two
        // triangles will share), or the direction that is longer in space gets twice the lines.
        for (int round = 0; round < 16 && nu * nv < 65536; round++)
        {
            double worst = 0, lengthU = 0, lengthV = 0;
            // (The cells' corners, each worked out once: four cells share it.)
            var corners = new Vec3d[nu + 1, nv + 1];
            for (int i = 0; i <= nu; i++)
                for (int j = 0; j <= nv; j++) corners[i, j] = At(u0 + (u1 - u0) * i / nu, v0 + (v1 - v0) * j / nv);
            for (int i = 0; i < nu; i++)
                for (int j = 0; j < nv; j++)
                {
                    double ua = u0 + (u1 - u0) * i / nu, ub = u0 + (u1 - u0) * (i + 1) / nu, va = v0 + (v1 - v0) * j / nv, vb = v0 + (v1 - v0) * (j + 1) / nv;
                    Vec3d a = corners[i, j], b = corners[i + 1, j], c = corners[i + 1, j + 1], d = corners[i, j + 1];
                    var middle = At(0.5 * (ua + ub), 0.5 * (va + vb));
                    double off = Math.Max(Vec3d.Distance(middle, (a + c) * 0.5), Vec3d.Distance(middle, (b + d) * 0.5));
                    if (off > worst) { worst = off; lengthU = Vec3d.Distance(a, b) + Vec3d.Distance(d, c); lengthV = Vec3d.Distance(a, d) + Vec3d.Distance(b, c); }
                }
            if (worst <= defl) break;
            // (Lines one way only put no points inside a patch whose edges are straight: it takes both.)
            if (nu == 1 || nv == 1) { nu = Math.Max(nu, 2); nv = Math.Max(nv, 2); }
            else if (lengthU / nu >= lengthV / nv) nu *= 2; else nv *= 2;
        }
        for (int i = 1; i < nu; i++) us.Add(u0 + (u1 - u0) * i / nu);
        for (int j = 1; j < nv; j++) vs.Add(v0 + (v1 - v0) * j / nv);
    }

}
