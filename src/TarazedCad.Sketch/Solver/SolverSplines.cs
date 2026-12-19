using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

internal sealed partial class SolverSystem
{
    /// <summary>
    /// Spline in the solver: C(t) = Σ wⱼ(t) Qⱼ — with the interpolation basis of the current fit points for fit-point
    /// splines, or the (rational) B-spline basis Rⱼ(t) for control-point splines (<see cref="Nurbs"/>), which is fixed.
    /// </summary>
    private sealed class SplineData
    {
        public int[] Qx = Array.Empty<int>(), Qy = Array.Empty<int>();
        public double Length = 1;
        public SkNurbs? Nurbs;
        private SplineMath.FitBasis? _basis;
        private double[] _last = Array.Empty<double>();
        public double[] W0 = Array.Empty<double>(), W1 = Array.Empty<double>(), W2 = Array.Empty<double>();

        /// <summary>
        /// Interpolation basis of the fit points at their current values. Rebuilding it is costly and the central
        /// differences call this many times per iteration, so it is cached and rebuilt only when a fit point changes.
        /// </summary>
        public SplineMath.FitBasis Basis(double[] val)
        {
            int n = Qx.Length;
            bool same = _basis != null && _last.Length == 2 * n;
            if (same)
                for (int i = 0; i < n && same; i++) same = _last[2 * i] == val[Qx[i]] && _last[2 * i + 1] == val[Qy[i]];
            if (!same)
            {
                _last = new double[2 * n];
                for (int i = 0; i < n; i++) { _last[2 * i] = val[Qx[i]]; _last[2 * i + 1] = val[Qy[i]]; }
                _basis = SplineMath.FitBasis.Build(_last);
                W0 = new double[n]; W1 = new double[n]; W2 = new double[n];
            }
            return _basis!;
        }

        /// <summary>Fills <see cref="W0"/>, <see cref="W1"/>, <see cref="W2"/> with the point weights and their t-derivatives at t ∈ [0, 1].</summary>
        public void Eval(double[] val, double t)
        {
            if (Nurbs == null) { Basis(val).Weights(t, W0, W1, W2); return; }
            int n = Qx.Length, p = Nurbs.Degree;
            if (W0.Length != n) { W0 = new double[n]; W1 = new double[n]; W2 = new double[n]; }
            Array.Clear(W0); Array.Clear(W1); Array.Clear(W2);
            // Control-point spline: map t ∈ [0, 1] onto the knot domain [U[p], U[n]], find the knot span and evaluate
            // the p + 1 non-zero B-spline basis functions and their first two derivatives (The NURBS Book, A2.1/A2.3).
            var U = Nurbs.Knots;
            double a = U[p], span = U[n] - a;
            double u = a + span * MathX.Clamp(t, 0, 1);
            int k = SplineMath.FindSpan(U, p, n, u);
            int nd = Math.Min(2, p);
            var d = SplineMath.DersBasisFuns(k, u, p, nd, U);
            // Rational case: Rⱼ = Nⱼ wⱼ / W with W = Σ Nⱼ wⱼ; W, W′ and W″ are accumulated first.
            bool rational = Nurbs.Weights.Count == n;
            double W = 0, Wd = 0, Wdd = 0;
            for (int j = 0; j <= p; j++)
            {
                double w = rational ? Nurbs.Weights[k - p + j] : 1;
                W += d[0, j] * w;
                if (nd >= 1) Wd += d[1, j] * w;
                if (nd >= 2) Wdd += d[2, j] * w;
            }
            for (int j = 0; j <= p; j++)
            {
                int i = k - p + j;
                double w = rational ? Nurbs.Weights[i] : 1;
                double A0 = d[0, j] * w, A1 = nd >= 1 ? d[1, j] * w : 0, A2 = nd >= 2 ? d[2, j] * w : 0;
                // Quotient rule for R = A / W.
                double R1 = (A1 * W - A0 * Wd) / (W * W);
                double R2 = (A2 * W * W - 2 * A1 * W * Wd - A0 * W * Wdd + 2 * A0 * Wd * Wd) / (W * W * W);
                // Derivatives are taken in u; du/dt = span, so d/dt multiplies by span and d²/dt² by span².
                W0[i] += A0 / W; W1[i] += R1 * span; W2[i] += R2 * span * span;
            }
        }

        /// <summary>Point (deriv = 0) or first derivative (deriv = 1) at t as linearised inputs (x, y); optional t parameter partial.</summary>
        public void Inputs(double[] val, double t, int deriv, int tParam, Span<LinInput> outXY)
        {
            Eval(val, t);
            // w: weights of the requested quantity; wt: their t-derivative (used for the partial with respect to t).
            var w = deriv == 0 ? W0 : W1; var wt = deriv == 0 ? W1 : W2;
            int n = Qx.Length;
            for (int axis = 0; axis < 2; axis++)
            {
                var q = axis == 0 ? Qx : Qy;
                int extra = tParam >= 0 ? 1 : 0;
                var ps = new int[n + extra]; var pd = new double[n + extra];
                double v = 0, dt = 0;
                for (int j = 0; j < n; j++) { ps[j] = q[j]; pd[j] = w[j]; v += w[j] * val[q[j]]; dt += wt[j] * val[q[j]]; }
                if (extra == 1) { ps[n] = tParam; pd[n] = dt; }
                outXY[axis] = new LinInput { Value = v, Params = ps, Partials = pd };
            }
        }
    }

    /// <summary>Central-difference step: 1e-6 of the sketch size for coordinates, 1e-6 for curve parameters.</summary>
    private double FdStep(int p) => _owner[p] < 0 ? 1e-6 : 1e-6 * Size;

    private SplineData Spline(SkCurve c)
    {
        if (_splines.TryGetValue(c.Id, out var sd)) return sd;
        sd = new SplineData
        {
            Qx = c.PointIds.Select(p => PointParams[p].X).ToArray(),
            Qy = c.PointIds.Select(p => PointParams[p].Y).ToArray(),
            Nurbs = c.Nurbs,
        };
        try { sd.Length = Math.Max(Model.ToCurve2d(c).Length, 1e-9); } catch (Exception) { sd.Length = Size; }
        _splines[c.Id] = sd;
        return sd;
    }

    /// <summary>
    /// Point on spline: a new unknown t ∈ [0, 1] (started at the closest point on the current curve, scaled by
    /// 1 / curve length so one scaled unit is about 1 mm along the curve) and two equations, x(point) = x(C(t)) and
    /// y(point) = y(C(t)). Each depends on every spline point, so they are <see cref="CompositeEq"/>s.
    /// </summary>
    private void PointOnSpline(int k, int pid, SkCurve sp)
    {
        var sd = Spline(sp);
        double t0;
        try { t0 = CurveMath.Closest(Model.ToCurve2d(sp), PosNow(pid)).T; } catch (Exception) { t0 = 0.5; }
        int tp = NewParam(t0, true, -1, 1 / sd.Length, 0, 1);
        var (px, py) = PointParams[pid];
        for (int axis = 0; axis < 2; axis++)
        {
            int ax = axis;
            var eq = new CompositeEq
            {
                Cons = k, NumVirtual = 1, Direct = new[] { ax == 0 ? px : py },
                Fn = v => v[1] - v[0],
                Virtuals = val =>
                {
                    Span<LinInput> xy = new LinInput[2];
                    sd.Inputs(val, val[tp], 0, tp, xy);
                    return new[] { xy[ax] };
                },
            };
            eq.Finish(sd.Qx.Concat(sd.Qy).Append(tp), FdStep);
            Eqs.Add(eq);
        }
    }

    /// <summary>Tangent direction of a curve at one of its points (line, arc, ellipse; not splines).</summary>
    internal delegate AdVec DirFn(ReadOnlySpan<Ad> v, int off);

    private (int[] Slots, DirFn Fn) TangentDir(SkCurve c, int pid)
    {
        switch (c.Type)
        {
            case SkCurveType.Line:
                return (LineSlots(c), (v, o) => V(v, o + 2) - V(v, o));
            case SkCurveType.Circle:
            case SkCurveType.Arc:
                return (Cat(Pt(c.PointIds[0]), Pt(pid)), (v, o) => (V(v, o + 2) - V(v, o)).Perp());
            case SkCurveType.Ellipse:
                // The gradient of the implicit form (u/a)² + (w/b)² is the normal at the point; its perpendicular
                // is the tangent. Valid for a point on (or near) the ellipse without knowing its parametric angle.
                return (Cat(EllSlots(c), Pt(pid)), (v, o) =>
                {
                    ReadEll(v, o, out var ctr, out var mh, out var ea, out var eb);
                    var q = V(v, o + 5) - ctr;
                    var nh = mh.Perp();
                    var n = mh * (AdVec.Dot(q, mh) / (ea * ea)) + nh * (AdVec.Dot(q, nh) / (eb * eb));
                    return n.Perp();
                });
        }
        throw new ArgumentException($"No tangent direction for {c.Type}.");
    }

    /// <summary>
    /// End points of two curves that coincide (shared id or an explicit coincident constraint): tangency there is
    /// written as parallel directions, which — unlike the distance form — has a non-degenerate gradient at the solution.
    /// </summary>
    private bool SharedTangentPoints(SkCurve a, SkCurve b, out int pa, out int pb)
    {
        pa = pb = ConstraintRules.SharedEndPoint(a, b);
        if (pa >= 0) return true;
        int[] Ends(SkCurve c) => c.HasEnds || (c.Type == SkCurveType.Ellipse && c.PointIds.Count >= 4)
            ? (c.Type == SkCurveType.Ellipse ? new[] { c.PointIds[2], c.PointIds[3] } : new[] { c.StartPointId, c.EndPointId })
            : Array.Empty<int>();
        var ea = Ends(a); var eb = Ends(b);
        if (ea.Length == 0 || eb.Length == 0) return false;
        foreach (var con in Model.Constraints)
        {
            if (con.Type != SkConstraintType.Coincident || con.Refs.Count != 2 || !IsPt(con.Refs[1])) continue;
            int x = con.Refs[0], y = con.Refs[1];
            if (ea.Contains(x) && eb.Contains(y)) { pa = x; pb = y; return true; }
            if (ea.Contains(y) && eb.Contains(x)) { pa = y; pb = x; return true; }
        }
        return false;
    }

    /// <summary>Tangency at coinciding end points: directions at the two points are parallel.</summary>
    private void SharedPointTangent(int k, SkCurve a, int pa, SkCurve b, int pb)
    {
        double lref = Lref;
        if (a.Type != SkCurveType.Spline && b.Type != SkCurveType.Spline)
        {
            var (sa, fa) = TangentDir(a, pa); var (sb, fb) = TangentDir(b, pb);
            int la = sa.Length;
            Add(k, Cat(sa, sb), v =>
            {
                var d1 = fa(v, 0); var d2 = fb(v, la);
                return AdVec.Cross(d1, d2) / (d1.Length() * d2.Length()) * lref;
            });
            return;
        }
        // Put the spline first.
        if (a.Type != SkCurveType.Spline) { (a, b) = (b, a); (pa, pb) = (pb, pa); }
        var spa = Spline(a);
        // The shared point is the spline's first (t = 0) or last (t = 1) point; t is fixed, not an unknown.
        double ta = a.PointIds[0] == pa ? 0 : 1;
        if (b.Type == SkCurveType.Spline)
        {
            var spb = Spline(b);
            double tb = b.PointIds[0] == pb ? 0 : 1;
            var eq = new CompositeEq
            {
                Cons = k, NumVirtual = 4, Direct = Array.Empty<int>(),
                Fn = v => { var d1 = V(v, 0); var d2 = V(v, 2); return AdVec.Cross(d1, d2) / (d1.Length() * d2.Length()) * lref; },
                Virtuals = val =>
                {
                    var r = new LinInput[4];
                    spa.Inputs(val, ta, 1, -1, r.AsSpan(0, 2));
                    spb.Inputs(val, tb, 1, -1, r.AsSpan(2, 2));
                    return r;
                },
            };
            eq.Finish(spa.Qx.Concat(spa.Qy).Concat(spb.Qx).Concat(spb.Qy), FdStep);
            Eqs.Add(eq);
            return;
        }
        var (direct, fn) = TangentDir(b, pb);
        var e = new CompositeEq
        {
            Cons = k, NumVirtual = 2, Direct = direct,
            Fn = v => { var d1 = V(v, 0); var d2 = fn(v, 2); return AdVec.Cross(d1, d2) / (d1.Length() * d2.Length()) * lref; },
            Virtuals = val => { var r = new LinInput[2]; spa.Inputs(val, ta, 1, -1, r); return r; },
        };
        e.Finish(spa.Qx.Concat(spa.Qy), FdStep);
        Eqs.Add(e);
    }
}
