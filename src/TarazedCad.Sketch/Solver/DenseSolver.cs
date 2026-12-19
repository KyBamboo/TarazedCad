namespace TarazedCad.Sketching;

/// <summary>Connected block of equations and the free parameters they couple.</summary>
internal sealed class SolverComponent
{
    public List<SolverEq> Eqs = new();
    public int[] Vars = Array.Empty<int>();
}

/// <summary>Outcome of one Levenberg–Marquardt run (<see cref="DenseSolver.Solve"/>); residuals are in mm.</summary>
internal struct LmResult
{
    public bool Converged;
    public int Iterations;
    public double MaxResidual;
}

/// <summary>Row dependency found by <see cref="DenseSolver.Dependencies"/>.</summary>
internal readonly record struct RowDependency(int Row, List<int> Contributors);

/// <summary>
/// Dense numerical core of the sketch solver: component decomposition, Levenberg–Marquardt with minimum-norm steps
/// (geometry moves as little as possible in under-constrained sketches), rank / null-space analysis for degrees of
/// freedom, and incremental row dependency for redundancy detection.
/// </summary>
internal static class DenseSolver
{
    // ------------------------------------------------------------------ components

    /// <summary>
    /// Splits the equations into independent blocks: two equations are in the same block when
    /// they share a free parameter (directly or through a chain of others). Each block is solved
    /// on its own, which keeps the dense matrices small and stops a conflict in one corner of
    /// the sketch from disturbing the rest. Equations that touch no free parameter cannot be
    /// solved at all; they are returned in <paramref name="constantEqs"/> to be checked only.
    /// </summary>
    public static List<SolverComponent> Components(SolverSystem s, IReadOnlyList<SolverEq> eqs, out List<SolverEq> constantEqs)
    {
        int np = s.ParamCount;
        // Union–find (disjoint-set) over parameter indices; Find uses path halving.
        var parent = new int[np];
        for (int i = 0; i < np; i++) parent[i] = i;
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        constantEqs = new List<SolverEq>();
        // Pass 1: join all free parameters of each equation into one set.
        foreach (var e in eqs)
        {
            int first = -1;
            foreach (var p in e.Slots)
            {
                if (!s.Free[p]) continue;
                if (first < 0) first = p;
                else { var a = Find(first); var b = Find(p); if (a != b) parent[a] = b; }
            }
        }
        // Pass 2: file each equation (in input order, which later code relies on) under the root of its set.
        var byRoot = new Dictionary<int, SolverComponent>();
        var varsByRoot = new Dictionary<int, SortedSet<int>>();
        foreach (var e in eqs)
        {
            int first = -1;
            foreach (var p in e.Slots) if (s.Free[p]) { first = p; break; }
            if (first < 0) { constantEqs.Add(e); continue; }
            var root = Find(first);
            if (!byRoot.TryGetValue(root, out var comp)) { byRoot[root] = comp = new SolverComponent(); varsByRoot[root] = new SortedSet<int>(); }
            comp.Eqs.Add(e);
            foreach (var p in e.Slots) if (s.Free[p]) varsByRoot[root].Add(p);
        }
        foreach (var (root, comp) in byRoot) comp.Vars = varsByRoot[root].ToArray();
        return byRoot.Values.ToList();
    }

    public static int MaxSlots(IReadOnlyList<SolverEq> eqs)
    {
        int m = 1;
        foreach (var e in eqs) m = Math.Max(m, e.Slots.Length);
        return m;
    }

    /// <summary>Residuals and (column-scaled) Jacobian of a set of equations over the given variables.</summary>
    /// <remarks>
    /// Row i of J is the gradient of equation i; column j belongs to parameter vars[j] (<paramref name="col"/> maps
    /// parameter index to column). With <paramref name="scaled"/> each column is multiplied by the parameter's
    /// <see cref="SolverSystem.Scale"/>, i.e. J is taken with respect to the scaled unknowns. Pass J = null to evaluate
    /// residuals only. <paramref name="grad"/> is scratch space at least as long as the longest slot list.
    /// </remarks>
    public static void Assemble(SolverSystem s, IReadOnlyList<SolverEq> eqs, Dictionary<int, int> col, double[] f, double[,]? J, bool scaled, double[] grad)
    {
        int n = col.Count;
        if (J != null) Array.Clear(J);
        for (int i = 0; i < eqs.Count; i++)
        {
            var e = eqs[i];
            var g = grad.AsSpan(0, e.Slots.Length);
            f[i] = e.Eval(s.Val, s.Free, g);
            if (J == null) continue;
            for (int k = 0; k < e.Slots.Length; k++)
            {
                var p = e.Slots[k];
                if (!s.Free[p] || !col.TryGetValue(p, out var j)) continue;
                J[i, j] += g[k] * (scaled ? s.Scale[p] : 1);
            }
        }
    }

    // NaN residuals (degenerate geometry, e.g. a zero-length line in a normalised expression) count as infinitely bad.
    public static double MaxAbs(double[] f) { double m = 0; foreach (var v in f) m = Math.Max(m, Math.Abs(v)); return double.IsNaN(m) ? double.PositiveInfinity : m; }
    private static double SumSq(double[] f) { double m = 0; foreach (var v in f) m += v * v; return double.IsNaN(m) ? double.PositiveInfinity : m; }

    // ------------------------------------------------------------------ Levenberg–Marquardt

    /// <summary>
    /// Damped Gauss–Newton (Levenberg–Marquardt) on one component, updating <see cref="SolverSystem.Val"/> in place.
    /// </summary>
    /// <remarks>
    /// Each iteration linearises the equations, f(x + Δ) ≈ f + J Δ, and takes a step that makes the linear model
    /// close to zero while a damping term μ keeps the step short where the linearisation is poor:
    /// <list type="bullet">
    /// <item>m ≤ n (as many or more unknowns than equations, the usual case for an under-constrained sketch): solve
    /// the small m × m system (J Jᵀ + μI) y = f and step Δ = −Jᵀ y. As μ → 0 this is the minimum-norm Newton step,
    /// the smallest change (in scaled units) that satisfies the linearised equations, so unconstrained geometry stays
    /// put.</item>
    /// <item>m &gt; n (more equations than unknowns, only with redundant constraints): the classic normal equations
    /// (JᵀJ + μI) Δ = −Jᵀ f, a least-squares step.</item>
    /// </list>
    /// μ = λ × (mean diagonal of the normal matrix), so the damping is independent of the problem's units. A step is
    /// accepted only if the sum of squared residuals decreases; then λ shrinks ×0.2 (towards Gauss–Newton, fast
    /// quadratic convergence), otherwise the step is undone and λ grows ×8 (towards short gradient-descent steps).
    /// Each real step is also capped at the sketch diagonal in length and clamped to the parameter bounds. The run
    /// stops when the largest |residual| ≤ <see cref="SolverSystem.Tol"/> (converged), λ passes 1e12 (stuck) or after
    /// <paramref name="maxIter"/> iterations.
    /// <para>
    /// Polish. The tolerance says when a sketch counts as solved: a thousand-millionth of its size, 1e-7 mm on a
    /// 100 mm sketch. Stopping there leaves every constraint met only that far: a "horizontal" line a ten-millionth
    /// of a millimetre higher at one end, a corner "on" a circle that far off it. Bodies are made from those
    /// numbers, and the kernels then have faces a thousand-millionth of a turn off square and corners that belong
    /// to two outlines in two places; rounds, joins and shells failed on exactly that (the designs "3 Shell" and
    /// "Still messed up"). Near the solution each step squares the error, so two or three more take it to the last
    /// digits a double holds. The run therefore goes on after it has converged, up to <see cref="MaxPolish"/> steps,
    /// for as long as a step at least halves the largest residual, down to rounding (4e-16 of the sketch's size).
    /// A step that does not help is undone as any other, and one longer than a thousand times the tolerance is
    /// not taken at all (polishing corrects the last digits; it must never move the sketch); either way the sketch
    /// stays converged.
    /// </para>
    /// </remarks>
    /// <summary>The most steps taken after a sketch has converged, to bring its residuals down to rounding.</summary>
    private const int MaxPolish = 6;

    public static LmResult Solve(SolverSystem s, IReadOnlyList<SolverEq> eqs, int[] vars, int maxIter = 120)
    {
        var res = new LmResult();
        int m = eqs.Count, n = vars.Length;
        if (m == 0 || n == 0) { res.Converged = true; return res; }
        var col = new Dictionary<int, int>(n);
        for (int j = 0; j < n; j++) col[vars[j]] = j;
        var f = new double[m]; var fNew = new double[m];
        var J = new double[m, n];
        var grad = new double[MaxSlots(eqs)];
        // x keeps the parameter values before a trial step so a rejected step can be undone.
        var x = new double[n];
        Assemble(s, eqs, col, f, J, true, grad);
        double err = SumSq(f);
        double lambda = 1e-4;
        // "Wide" = at most as many equations as unknowns: use the m × m minimum-norm form.
        bool wide = m <= n;
        int dim = wide ? m : n;
        var A = new double[dim, dim];
        var rhs = new double[dim];
        var dx = new double[n];
        double maxStep = s.Size;
        int it;
        // Once within the tolerance the run goes on for a few steps more, as long as each brings the largest residual
        // down to half or less: see the remarks ("polish").
        int polish = 0;
        double before = double.MaxValue, floor = 4e-16 * Math.Max(1, s.Size);
        for (it = 0; it < maxIter; it++)
        {
            var maxRes = MaxAbs(f);
            if (maxRes <= s.Tol)
            {
                res.Converged = true;
                if (maxRes <= floor || polish >= MaxPolish || maxRes > 0.5 * before) break;
                polish++;
                before = maxRes;
            }
            // Normal matrix.
            // Wide: A = J Jᵀ (m × m). Tall: A = Jᵀ J (n × n). Both are symmetric, so only one triangle is summed.
            if (wide)
            {
                for (int a = 0; a < m; a++)
                    for (int b = a; b < m; b++)
                    {
                        double sum = 0;
                        for (int j = 0; j < n; j++) sum += J[a, j] * J[b, j];
                        A[a, b] = A[b, a] = sum;
                    }
            }
            else
            {
                for (int a = 0; a < n; a++)
                    for (int b = a; b < n; b++)
                    {
                        double sum = 0;
                        for (int i = 0; i < m; i++) sum += J[i, a] * J[i, b];
                        A[a, b] = A[b, a] = sum;
                    }
            }
            double avgDiag = 0;
            for (int d = 0; d < dim; d++) avgDiag += A[d, d];
            avgDiag = Math.Max(avgDiag / dim, 1e-30);
            bool accepted = false;
            // Inner loop: try steps with increasing damping until one lowers the error (or damping runs away).
            while (!accepted)
            {
                var L = (double[,])A.Clone();
                var mu = lambda * avgDiag;
                for (int d = 0; d < dim; d++) L[d, d] += mu;
                // A failed Cholesky means the damped matrix is not numerically positive definite: damp harder.
                if (wide)
                {
                    // (J Jᵀ + μI) y = f, then Δ = −Jᵀ y.
                    Array.Copy(f, rhs, m);
                    if (!CholeskySolve(L, rhs)) { lambda *= 10; if (lambda > 1e12) break; continue; }
                    for (int j = 0; j < n; j++) { double sum = 0; for (int i = 0; i < m; i++) sum += J[i, j] * rhs[i]; dx[j] = -sum; }
                }
                else
                {
                    // (JᵀJ + μI) Δ = −Jᵀ f.
                    for (int j = 0; j < n; j++) { double sum = 0; for (int i = 0; i < m; i++) sum += J[i, j] * f[i]; rhs[j] = sum; }
                    if (!CholeskySolve(L, rhs)) { lambda *= 10; if (lambda > 1e12) break; continue; }
                    for (int j = 0; j < n; j++) dx[j] = -rhs[j];
                }
                // Trust region on the real step.
                // dx is in scaled units; the real change of parameter p is dx × Scale[p].
                // If the real step is longer than the sketch diagonal it is shortened
                // (direction kept) so one bad linearisation cannot throw geometry far away.
                double norm = 0;
                for (int j = 0; j < n; j++) { var d = dx[j] * s.Scale[vars[j]]; norm += d * d; }
                norm = Math.Sqrt(norm);
                // A polishing step is a correction of what is already solved: it cannot be long. One that is (the
                // equations nearly depend on each other there, and the step runs off along the way they leave
                // free, to another sketch that also solves them) is not taken, and the sketch stays as it converged.
                if (polish > 0 && norm > 1e3 * s.Tol) break;
                double cap = norm > maxStep ? maxStep / norm : 1;
                for (int j = 0; j < n; j++)
                {
                    var p = vars[j];
                    x[j] = s.Val[p];
                    s.Val[p] = Math.Clamp(x[j] + dx[j] * s.Scale[p] * cap, s.Lo[p], s.Hi[p]);
                }
                // Residuals only for the trial; the Jacobian is rebuilt only once the step is accepted.
                Assemble(s, eqs, col, fNew, null, true, grad);
                double errNew = SumSq(fNew);
                if (errNew < err)
                {
                    accepted = true;
                    lambda = Math.Max(lambda * 0.2, 1e-15);
                    err = errNew;
                    Assemble(s, eqs, col, f, J, true, grad);
                }
                else
                {
                    for (int j = 0; j < n; j++) s.Val[vars[j]] = x[j];
                    lambda *= 8;
                    if (lambda > 1e12) break;
                }
            }
            if (!accepted) break;
        }
        res.Iterations = it;
        res.MaxResidual = MaxAbs(f);
        if (!res.Converged && res.MaxResidual <= s.Tol) res.Converged = true;
        return res;
    }

    /// <summary>In-place Cholesky solve of a symmetric positive-definite system. Returns false if not SPD.</summary>
    /// <remarks>
    /// Factorises a = L Lᵀ, writing L into the lower triangle of <paramref name="a"/> (the upper triangle is left
    /// untouched and unused), then solves L z = b (forward substitution) and Lᵀ x = z (back substitution), leaving x in
    /// <paramref name="b"/>. A pivot that is not clearly positive (≤ 1e-300, or NaN) means the matrix is not
    /// positive definite.
    /// </remarks>
    public static bool CholeskySolve(double[,] a, double[] b)
    {
        int n = b.Length;
        // Column-by-column (Cholesky–Crout) factorisation.
        for (int j = 0; j < n; j++)
        {
            double d = a[j, j];
            for (int k = 0; k < j; k++) d -= a[j, k] * a[j, k];
            if (!(d > 1e-300)) return false;
            d = Math.Sqrt(d);
            a[j, j] = d;
            for (int i = j + 1; i < n; i++)
            {
                double sum = a[i, j];
                for (int k = 0; k < j; k++) sum -= a[i, k] * a[j, k];
                a[i, j] = sum / d;
            }
        }
        for (int i = 0; i < n; i++)
        {
            double sum = b[i];
            for (int k = 0; k < i; k++) sum -= a[i, k] * b[k];
            b[i] = sum / a[i, i];
        }
        for (int i = n - 1; i >= 0; i--)
        {
            double sum = b[i];
            for (int k = i + 1; k < n; k++) sum -= a[k, i] * b[k];
            b[i] = sum / a[i, i];
        }
        return true;
    }

    // ------------------------------------------------------------------ rank analysis

    /// <summary>
    /// Rank of the Jacobian and, per variable, whether it is determined (its null-space row is zero), via Gauss–Jordan
    /// elimination of the row-normalised, column-scaled Jacobian.
    /// </summary>
    public static (int Rank, bool[] Determined) Rank(SolverSystem s, IReadOnlyList<SolverEq> eqs, int[] vars)
    {
        int m = eqs.Count, n = vars.Length;
        var det = new bool[n];
        if (n == 0) return (0, det);
        var col = new Dictionary<int, int>(n);
        for (int j = 0; j < n; j++) col[vars[j]] = j;
        var f = new double[m]; var J = new double[m, n];
        Assemble(s, eqs, col, f, J, true, new double[MaxSlots(eqs)]);
        // Unit-length rows so the pivot tolerance means the same for every equation, whatever its units.
        NormalizeRows(J, m, n);
        const double tol = 1e-8;
        int row = 0;
        var pivotCol = new List<int>();
        // Reduce J to reduced row echelon form with partial pivoting (largest entry in the column). A column with no
        // entry above tol gets no pivot: that parameter can move without changing any equation to first order.
        for (int c = 0; c < n && row < m; c++)
        {
            int best = -1; double bv = tol;
            for (int r = row; r < m; r++) { var v = Math.Abs(J[r, c]); if (v > bv) { bv = v; best = r; } }
            if (best < 0) continue;
            if (best != row) for (int k = 0; k < n; k++) (J[row, k], J[best, k]) = (J[best, k], J[row, k]);
            var piv = J[row, c];
            for (int k = 0; k < n; k++) J[row, k] /= piv;
            for (int r = 0; r < m; r++)
            {
                if (r == row) continue;
                var fct = J[r, c];
                if (fct == 0) continue;
                for (int k = 0; k < n; k++) J[r, k] -= fct * J[row, k];
            }
            pivotCol.Add(c);
            row++;
        }
        // Rank = number of pivots; degrees of freedom of this component = n − rank. In reduced form each pivot
        // variable equals a combination of the non-pivot (free) variables. A pivot variable is determined when that
        // combination is empty (no entry above 1e-7 in a non-pivot column): moving along any null-space direction
        // leaves it unchanged. Non-pivot variables are never determined.
        var isPivot = new bool[n];
        foreach (var c in pivotCol) isPivot[c] = true;
        for (int i = 0; i < pivotCol.Count; i++)
        {
            bool d = true;
            for (int k = 0; k < n && d; k++) if (!isPivot[k] && Math.Abs(J[i, k]) > 1e-7) d = false;
            det[pivotCol[i]] = d;
        }
        return (row, det);
    }

    private static void NormalizeRows(double[,] J, int m, int n)
    {
        for (int i = 0; i < m; i++)
        {
            double s = 0;
            for (int j = 0; j < n; j++) s += J[i, j] * J[i, j];
            s = Math.Sqrt(s);
            if (s < 1e-300) continue;
            for (int j = 0; j < n; j++) J[i, j] /= s;
        }
    }

    /// <summary>
    /// Processes rows in order and reports each row that is (numerically) a linear combination of earlier rows, with
    /// the earlier rows taking part in that combination. Modified Gram–Schmidt with re-orthogonalisation.
    /// </summary>
    public static List<RowDependency> Dependencies(SolverSystem s, IReadOnlyList<SolverEq> eqs, int[] vars)
    {
        int m = eqs.Count, n = vars.Length;
        var result = new List<RowDependency>();
        var col = new Dictionary<int, int>(n);
        for (int j = 0; j < n; j++) col[vars[j]] = j;
        var f = new double[m]; var J = new double[m, n];
        Assemble(s, eqs, col, f, J, true, new double[MaxSlots(eqs)]);
        NormalizeRows(J, m, n);
        // Q: orthonormal basis of the rows accepted so far. T[k]: how q_k is built from the original (normalised)
        // rows, q_k = Σ_l T[k][l] row_l, so a dependency found against Q can be traced back to actual equations.
        var Q = new List<double[]>(); var T = new List<double[]>();
        var coef = new List<double>();
        for (int i = 0; i < m; i++)
        {
            var w = new double[n];
            double norm0 = 0;
            for (int j = 0; j < n; j++) { w[j] = J[i, j]; norm0 += w[j] * w[j]; }
            // An all-zero row (the equation does not respond to any free parameter here) is dependent on nothing.
            if (norm0 < 1e-24) { result.Add(new RowDependency(i, new List<int>())); continue; }
            coef.Clear();
            for (int k = 0; k < Q.Count; k++) coef.Add(0);
            // Subtract the projections onto every basis vector, twice ("twice is enough" re-orthogonalisation) to
            // remove the rounding error a single Gram–Schmidt pass leaves; coef accumulates the projection lengths.
            for (int pass = 0; pass < 2; pass++)
                for (int k = 0; k < Q.Count; k++)
                {
                    var q = Q[k]; double d = 0;
                    for (int j = 0; j < n; j++) d += q[j] * w[j];
                    if (d == 0) continue;
                    coef[k] += d;
                    for (int j = 0; j < n; j++) w[j] -= d * q[j];
                }
            double norm = 0;
            for (int j = 0; j < n; j++) norm += w[j] * w[j];
            norm = Math.Sqrt(norm);
            // What is left of a unit row after removing its projections: below 1e-7 the row lies in the span of
            // earlier rows (to about 1e-7 rad), i.e. the equation is implied by earlier ones to first order.
            if (norm < 1e-7)
            {
                // row_i ≈ Σ coef_k q_k, q_k = Σ_l T_k[l] row_l.
                var a = new double[m];
                for (int k = 0; k < Q.Count; k++) { var c = coef[k]; if (c == 0) continue; var t = T[k]; for (int l = 0; l < m; l++) a[l] += c * t[l]; }
                double amax = 0; foreach (var v in a) amax = Math.Max(amax, Math.Abs(v));
                // Rows whose weight in the combination is more than 1e-6 of the largest weight take part in it.
                var contrib = new List<int>();
                for (int l = 0; l < m; l++) if (Math.Abs(a[l]) > 1e-6 * Math.Max(amax, 1e-300)) contrib.Add(l);
                result.Add(new RowDependency(i, contrib));
                continue;
            }
            // Independent row: add its normalised remainder to the basis. Since w = row_i − Σ coef_k q_k, its
            // expansion in original rows is (e_i − Σ coef_k T[k]) / norm.
            var qn = new double[n];
            for (int j = 0; j < n; j++) qn[j] = w[j] / norm;
            var tn = new double[m];
            tn[i] = 1;
            for (int k = 0; k < Q.Count; k++) { var c = coef[k]; if (c == 0) continue; var t = T[k]; for (int l = 0; l < m; l++) tn[l] -= c * t[l]; }
            for (int l = 0; l < m; l++) tn[l] /= norm;
            Q.Add(qn); T.Add(tn);
        }
        return result;
    }
}
