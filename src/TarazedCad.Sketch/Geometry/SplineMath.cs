using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

/// <summary>
/// B-spline helpers the Foundation type does not expose: basis functions with derivatives, exact
/// derivatives, knot-insertion splitting, and the fit-point interpolation matrix used by the solver.
/// </summary>
public static class SplineMath
{
    /// <summary>Knot span index k with U[k] ≤ u &lt; U[k+1], clamped to the valid range [p, n−1].</summary>
    public static int FindSpan(IReadOnlyList<double> U, int p, int nCtrl, double u)
    {
        int n = nCtrl - 1;
        if (u >= U[n + 1]) return n;
        if (u <= U[p]) return p;
        int lo = p, hi = n + 1, mid = (lo + hi) / 2;
        while (u < U[mid] || u >= U[mid + 1])
        {
            if (u < U[mid]) hi = mid; else lo = mid;
            mid = (lo + hi) / 2;
        }
        return mid;
    }

    /// <summary>
    /// Non-zero basis functions N[span−p .. span] and their derivatives up to order <paramref name="nd"/>
    /// (Piegl &amp; Tiller A2.3). Result ders[k, j] = k-th derivative of N_{span−p+j}.
    /// </summary>
    public static double[,] DersBasisFuns(int span, double u, int p, int nd, IReadOnlyList<double> U)
    {
        var ndu = new double[p + 1, p + 1];
        var left = new double[p + 1]; var right = new double[p + 1];
        ndu[0, 0] = 1;
        for (int j = 1; j <= p; j++)
        {
            left[j] = u - U[span + 1 - j]; right[j] = U[span + j] - u;
            double saved = 0;
            for (int r = 0; r < j; r++)
            {
                ndu[j, r] = right[r + 1] + left[j - r];
                var temp = ndu[j, r] == 0 ? 0 : ndu[r, j - 1] / ndu[j, r];
                ndu[r, j] = saved + right[r + 1] * temp;
                saved = left[j - r] * temp;
            }
            ndu[j, j] = saved;
        }
        var ders = new double[nd + 1, p + 1];
        for (int j = 0; j <= p; j++) ders[0, j] = ndu[j, p];
        var a = new double[2, p + 1];
        for (int r = 0; r <= p; r++)
        {
            int s1 = 0, s2 = 1; a[0, 0] = 1;
            for (int k = 1; k <= nd; k++)
            {
                double d = 0; int rk = r - k, pk = p - k;
                if (r >= k) { a[s2, 0] = ndu[pk + 1, rk] == 0 ? 0 : a[s1, 0] / ndu[pk + 1, rk]; d = a[s2, 0] * ndu[rk, pk]; }
                int j1 = rk >= -1 ? 1 : -rk, j2 = (r - 1 <= pk) ? k - 1 : p - r;
                for (int j = j1; j <= j2; j++)
                {
                    a[s2, j] = ndu[pk + 1, rk + j] == 0 ? 0 : (a[s1, j] - a[s1, j - 1]) / ndu[pk + 1, rk + j];
                    d += a[s2, j] * ndu[rk + j, pk];
                }
                if (r <= pk) { a[s2, k] = ndu[pk + 1, r] == 0 ? 0 : -a[s1, k - 1] / ndu[pk + 1, r]; d += a[s2, k] * ndu[r, pk]; }
                ders[k, r] = d;
                (s1, s2) = (s2, s1);
            }
        }
        int f = p;
        for (int k = 1; k <= nd; k++) { for (int j = 0; j <= p; j++) ders[k, j] *= f; f *= p - k; }
        return ders;
    }

    /// <summary>Point and first/second derivatives with respect to the knot parameter u (rational splines supported).</summary>
    public static (Vec2d C, Vec2d D1, Vec2d D2) Derivs(SplineSeg2d s, double u)
    {
        int p = s.Degree, n = s.ControlPoints.Count;
        u = MathX.Clamp(u, s.Knots[p], s.Knots[n]);
        int span = FindSpan(s.Knots, p, n, u);
        int nd = Math.Min(2, p);
        var d = DersBasisFuns(span, u, p, nd, s.Knots);
        bool rational = s.Weights.Count == n;
        double ax = 0, ay = 0, aw = 0, a1x = 0, a1y = 0, a1w = 0, a2x = 0, a2y = 0, a2w = 0;
        for (int j = 0; j <= p; j++)
        {
            var cp = s.ControlPoints[span - p + j]; var w = rational ? s.Weights[span - p + j] : 1.0;
            ax += d[0, j] * cp.X * w; ay += d[0, j] * cp.Y * w; aw += d[0, j] * w;
            if (nd >= 1) { a1x += d[1, j] * cp.X * w; a1y += d[1, j] * cp.Y * w; a1w += d[1, j] * w; }
            if (nd >= 2) { a2x += d[2, j] * cp.X * w; a2y += d[2, j] * cp.Y * w; a2w += d[2, j] * w; }
        }
        // Rational curve C = A / w with A = Σ Nⱼ wⱼ Pⱼ and w = Σ Nⱼ wⱼ (homogeneous sums above). Differentiating
        // A = w C gives C′ = (A′ − w′ C) / w and C″ = (A″ − 2 w′ C′ − w″ C) / w (The NURBS Book, chapter 4).
        var C = new Vec2d(ax / aw, ay / aw);
        var D1 = new Vec2d((a1x - a1w * C.X) / aw, (a1y - a1w * C.Y) / aw);
        var D2 = new Vec2d((a2x - 2 * a1w * D1.X - a2w * C.X) / aw, (a2y - 2 * a1w * D1.Y - a2w * C.Y) / aw);
        return (C, D1, D2);
    }

    // Valid knot domain [U[p], U[n]] of a clamped spline, and the map from the normalised parameter t ∈ [0, 1] into it.
    public static double Domain0(SplineSeg2d s) => s.Knots[s.Degree];
    public static double Domain1(SplineSeg2d s) => s.Knots[s.ControlPoints.Count];
    public static double ToKnot(SplineSeg2d s, double t) => Domain0(s) + (Domain1(s) - Domain0(s)) * t;

    /// <summary>Exact split at curve parameter t ∈ (0, 1) by knot insertion. Pieces get knot vectors normalised to [0, 1].</summary>
    public static (SplineSeg2d Left, SplineSeg2d Right)? Split(SplineSeg2d s, double t)
    {
        double u0 = Domain0(s), u1 = Domain1(s), u = ToKnot(s, t);
        if (u <= u0 + 1e-14 * (u1 - u0) || u >= u1 - 1e-14 * (u1 - u0)) return null;
        int p = s.Degree;
        bool rational = s.Weights.Count == s.ControlPoints.Count;
        // Homogeneous control points.
        var P = new List<(double X, double Y, double W)>();
        for (int i = 0; i < s.ControlPoints.Count; i++)
        {
            var w = rational ? s.Weights[i] : 1.0;
            P.Add((s.ControlPoints[i].X * w, s.ControlPoints[i].Y * w, w));
        }
        var U = new List<double>(s.Knots);
        int Mult() { int m = 0; foreach (var k in U) if (Math.Abs(k - u) <= 1e-15 * Math.Max(1, Math.Abs(u))) m++; return m; }
        // Boehm knot insertion, repeated until u has multiplicity p: then the curve passes through a control point at
        // u and the control polygon splits there into two independent clamped splines. Each insertion replaces the
        // p affected control points by blends of their neighbours (in homogeneous form, so weights are exact).
        int guard = 0;
        while (Mult() < p && guard++ < p + 2)
        {
            int n = P.Count;
            int k = FindSpan(U, p, n, u);
            var Q = new List<(double, double, double)>(n + 1);
            for (int i = 0; i <= n; i++)
            {
                if (i <= k - p) Q.Add(P[i]);
                else if (i >= k + 1) Q.Add(P[i - 1]);
                else
                {
                    var den = U[i + p] - U[i];
                    var a = den == 0 ? 0 : (u - U[i]) / den;
                    Q.Add(((1 - a) * P[i - 1].X + a * P[i].X, (1 - a) * P[i - 1].Y + a * P[i].Y, (1 - a) * P[i - 1].W + a * P[i].W));
                }
            }
            U.Insert(k + 1, u);
            P = Q;
        }
        int j = 0;
        while (j < U.Count && !(Math.Abs(U[j] - u) <= 1e-15 * Math.Max(1, Math.Abs(u)))) j++;
        if (j >= U.Count || j < 1) return null;
        var leftK = U.Take(j + p).ToList(); leftK.Add(u);
        var rightK = new List<double> { u }; rightK.AddRange(U.Skip(j));
        var leftP = P.Take(j).ToList();
        var rightP = P.Skip(j - 1).ToList();
        if (leftP.Count < 2 || rightP.Count < 2 || leftK.Count != leftP.Count + p + 1 || rightK.Count != rightP.Count + p + 1) return null;
        return (Build(leftP, leftK, p, rational), Build(rightP, rightK, p, rational));
    }

    private static SplineSeg2d Build(List<(double X, double Y, double W)> P, List<double> K, int p, bool rational)
    {
        double a = K[0], b = K[^1];
        var knots = K.Select(k => (k - a) / (b - a)).ToList();
        for (int i = 0; i <= p; i++) { knots[i] = 0; knots[^(i + 1)] = 1; }
        var cps = P.Select(q => new Vec2d(q.X / q.W, q.Y / q.W)).ToList();
        return new SplineSeg2d(cps, p, knots, rational ? P.Select(q => q.W).ToList() : null);
    }

    /// <summary>
    /// Joins two clamped splines of the same degree where <paramref name="a"/> ends at <paramref name="b"/>'s start (C0 joint of
    /// knot multiplicity p). The joint parameter is proportional to the lengths; weights of b are rescaled to match a's last.
    /// </summary>
    public static SplineSeg2d Join(SplineSeg2d a, SplineSeg2d b)
    {
        if (a.Degree != b.Degree) throw new ArgumentException("Splines to join must have the same degree.");
        int p = a.Degree;
        double la = a.Length, lb = b.Length;
        double s = la + lb > 0 ? la / (la + lb) : 0.5;
        double a0 = a.Knots[0], a1 = a.Knots[^1], b0 = b.Knots[0], b1 = b.Knots[^1];
        var knots = a.Knots.Take(a.Knots.Count - 1).Select(k => (k - a0) / (a1 - a0) * s).ToList();
        knots.AddRange(b.Knots.Skip(p + 1).Select(k => s + (k - b0) / (b1 - b0) * (1 - s)));
        var cps = new List<Vec2d>(a.ControlPoints);
        cps.AddRange(b.ControlPoints.Skip(1));
        bool ra = a.Weights.Count == a.ControlPoints.Count, rb = b.Weights.Count == b.ControlPoints.Count;
        List<double>? w = null;
        if (ra || rb)
        {
            var wa = ra ? a.Weights : a.ControlPoints.Select(_ => 1.0).ToList();
            var wb = rb ? b.Weights : b.ControlPoints.Select(_ => 1.0).ToList();
            double f = wa[^1] / wb[0];
            w = new List<double>(wa);
            w.AddRange(wb.Skip(1).Select(x => x * f));
        }
        return new SplineSeg2d(cps, p, knots, w);
    }

    /// <summary>Exact sub-curve between parameters 0 ≤ t0 &lt; t1 ≤ 1.</summary>
    public static SplineSeg2d Sub(SplineSeg2d s, double t0, double t1)
    {
        var cur = s;
        if (t1 < 1 - 1e-14) { var sp = Split(cur, t1); if (sp != null) cur = sp.Value.Left; }
        double t0n = t1 > 1e-300 ? t0 / Math.Min(1, t1) : 0;
        if (t0n > 1e-14) { var sp = Split(cur, t0n); if (sp != null) cur = sp.Value.Right; }
        return cur;
    }

    // ------------------------------------------------------------------ interpolation (solver support)

    /// <summary>
    /// Frozen-parametrisation interpolation data for fit points: the same chord-length parameters and averaged knots as
    /// <see cref="SplineSeg2d.Interpolate"/>, plus an LU factorisation of the collocation matrix so the curve can be
    /// written as C(t) = Σ_j w_j(t) Q_j with fit points Q_j.
    /// </summary>
    /// <remarks>
    /// Interpolation solves A D = Q for the control points D, where A[i, j] = Nⱼ(uᵢ) is basis function j at fit point
    /// i's parameter. Then C(t) = N(t)ᵀ D = N(t)ᵀ A⁻¹ Q, so the weight of fit point j at t is (A⁻ᵀ N(t))ⱼ: one
    /// transposed solve per evaluation, with no control points ever formed. The parameters uᵢ are chord-length
    /// fractions, and interior knots are averages of p consecutive uᵢ (knot averaging, The NURBS Book, chapter 9).
    /// </remarks>
    internal sealed class FitBasis
    {
        public int N, P;
        public double[] Knots = Array.Empty<double>();
        private double[,] _lu = new double[0, 0];
        private int[] _piv = Array.Empty<int>();

        public static FitBasis Build(ReadOnlySpan<double> fitXY)
        {
            int n = fitXY.Length / 2;
            var fb = new FitBasis { N = n, P = Math.Min(3, n - 1) };
            int p = fb.P;
            var u = new double[n];
            double total = 0;
            for (int i = 1; i < n; i++) total += Dist(fitXY, i, i - 1);
            if (total < 1e-15) total = 1;
            for (int i = 1; i < n; i++) u[i] = u[i - 1] + Dist(fitXY, i, i - 1) / total;
            u[n - 1] = 1;
            var knots = new List<double>();
            for (int i = 0; i <= p; i++) knots.Add(0);
            for (int j = 1; j <= n - p - 1; j++)
            {
                double s = 0;
                for (int i = j; i < j + p; i++) s += u[i];
                knots.Add(s / p);
            }
            for (int i = 0; i <= p; i++) knots.Add(1);
            fb.Knots = knots.ToArray();
            var a = new double[n, n];
            for (int r = 0; r < n; r++)
            {
                int span = FindSpan(fb.Knots, p, n, u[r]);
                var d = DersBasisFuns(span, u[r], p, 0, fb.Knots);
                for (int j = 0; j <= p; j++) a[r, span - p + j] = d[0, j];
            }
            fb.Factor(a);
            return fb;
        }

        private static double Dist(ReadOnlySpan<double> f, int i, int j) { var dx = f[2 * i] - f[2 * j]; var dy = f[2 * i + 1] - f[2 * j + 1]; return Math.Sqrt(dx * dx + dy * dy); }

        /// <summary>
        /// In-place LU factorisation with partial pivoting (Doolittle: unit-diagonal L below, U on and above the
        /// diagonal); _piv[c] is the original row now at row c. A zero pivot is replaced by 1e-300 rather than failing.
        /// </summary>
        private void Factor(double[,] a)
        {
            int n = N; _piv = new int[n];
            for (int i = 0; i < n; i++) _piv[i] = i;
            for (int c = 0; c < n; c++)
            {
                int pr = c; double best = Math.Abs(a[c, c]);
                for (int r = c + 1; r < n; r++) if (Math.Abs(a[r, c]) > best) { best = Math.Abs(a[r, c]); pr = r; }
                if (best < 1e-300) a[c, c] = 1e-300;
                if (pr != c) { for (int k = 0; k < n; k++) (a[c, k], a[pr, k]) = (a[pr, k], a[c, k]); (_piv[c], _piv[pr]) = (_piv[pr], _piv[c]); }
                for (int r = c + 1; r < n; r++)
                {
                    var f = a[r, c] / a[c, c]; a[r, c] = f;
                    if (f == 0) continue;
                    for (int k = c + 1; k < n; k++) a[r, k] -= f * a[c, k];
                }
            }
            _lu = a;
        }

        /// <summary>Solves Aᵀ w = b (gives the fit-point weights from basis values).</summary>
        private void SolveTransposed(double[] b, double[] w)
        {
            int n = N;
            // A = Pᵀ L U  (rows permuted) → Aᵀ = Uᵀ Lᵀ P. Solve Uᵀ y = b, Lᵀ z = y, w = Pᵀ z.
            var y = new double[n];
            for (int i = 0; i < n; i++)
            {
                double s = b[i];
                for (int k = 0; k < i; k++) s -= _lu[k, i] * y[k];
                y[i] = s / _lu[i, i];
            }
            for (int i = n - 1; i >= 0; i--)
            {
                double s = y[i];
                for (int k = i + 1; k < n; k++) s -= _lu[k, i] * y[k];
                y[i] = s;
            }
            for (int i = 0; i < n; i++) w[_piv[i]] = y[i];
        }

        /// <summary>Weights w_j(t), w'_j(t), w''_j(t) of the fit points at parameter t ∈ [0, 1].</summary>
        public void Weights(double t, double[] w0, double[] w1, double[] w2)
        {
            int n = N, p = P;
            t = MathX.Clamp(t, 0, 1);
            int span = FindSpan(Knots, p, n, t);
            int nd = Math.Min(2, p);
            var d = DersBasisFuns(span, t, p, nd, Knots);
            var b0 = new double[n]; var b1 = new double[n]; var b2 = new double[n];
            for (int j = 0; j <= p; j++)
            {
                b0[span - p + j] = d[0, j];
                if (nd >= 1) b1[span - p + j] = d[1, j];
                if (nd >= 2) b2[span - p + j] = d[2, j];
            }
            SolveTransposed(b0, w0); SolveTransposed(b1, w1); SolveTransposed(b2, w2);
        }
    }
}
