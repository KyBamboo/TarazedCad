namespace TarazedCad.Sketching;

/// <summary>Residual function of local inputs written with dual numbers (exact gradients).</summary>
internal delegate Ad AdFn(ReadOnlySpan<Ad> v);

/// <summary>One scalar equation f(params) = 0 of the solver system.</summary>
internal abstract class SolverEq
{
    /// <summary>Owning constraint id, or -1 for implicit curve equations (arc end on its circle…), which are never dropped.</summary>
    public int Cons = -1;
    /// <summary>Parameter indices this equation depends on (gradient slots).</summary>
    public int[] Slots = Array.Empty<int>();
    /// <summary>Evaluates the residual and its gradient with respect to <see cref="Slots"/>.</summary>
    public abstract double Eval(double[] val, bool[] free, Span<double> grad);
}

/// <summary>Equation over at most <see cref="Ad.Max"/> parameters, differentiated by forward-mode AD.</summary>
internal sealed class AdEq : SolverEq
{
    public required AdFn Fn;

    // Free parameters enter as AD variables (gradient slot i), constant
    // ones as plain constants so their column of the gradient stays zero.
    public override double Eval(double[] val, bool[] free, Span<double> grad)
    {
        int n = Slots.Length;
        Span<Ad> loc = stackalloc Ad[n];
        for (int i = 0; i < n; i++)
        {
            var p = Slots[i];
            loc[i] = free[p] ? Ad.Var(val[p], i) : Ad.C(val[p]);
        }
        var r = Fn(loc);
        for (int i = 0; i < n; i++) grad[i] = r.G[i];
        return r.V;
    }
}

/// <summary>Linearised input of a composite equation: value plus partial derivatives with respect to parameters.</summary>
internal struct LinInput
{
    /// <summary>Value of the virtual input (e.g. the x of a spline point).</summary>
    public double Value;
    /// <summary>Parameter indices it depends on (not read by <see cref="CompositeEq"/>).</summary>
    public int[] Params;
    /// <summary>∂Value/∂Params[i]. Not read by <see cref="CompositeEq"/>,
    /// which takes its virtual partials by differences.</summary>
    public double[] Partials;
}

/// <summary>
/// Equation whose first inputs are "virtual" values computed from many parameters (e.g. a spline point Σ wⱼ(t) Qⱼ that
/// depends on every fit point), followed by direct parameters. The AD part sees only the few local inputs and yields the
/// direct gradients; partials with respect to the virtual parameters are taken by central differences of the whole
/// equation, so dependencies the virtual inputs do not linearise (the interpolation basis moving with the fit points)
/// are captured exactly enough for quadratic convergence. Lets equations depend on more than <see cref="Ad.Max"/> parameters.
/// </summary>
internal sealed class CompositeEq : SolverEq
{
    public required int NumVirtual;
    public required Func<double[], LinInput[]> Virtuals;
    public required int[] Direct;
    public required AdFn Fn;
    private Dictionary<int, int>? _slotOf;
    private int[] _virtualParams = Array.Empty<int>();
    private double[] _steps = Array.Empty<double>();

    /// <summary>Sets <see cref="SolverEq.Slots"/> to the union of direct and virtual parameters; <paramref name="step"/> gives the difference step per parameter.</summary>
    public void Finish(IEnumerable<int> virtualParams, Func<int, double> step)
    {
        var all = new List<int>();
        _slotOf = new Dictionary<int, int>();
        foreach (var p in Direct.Concat(virtualParams))
            if (!_slotOf.ContainsKey(p)) { _slotOf[p] = all.Count; all.Add(p); }
        Slots = all.ToArray();
        // Parameters that are both direct and virtual get the full derivative from the differences.
        _virtualParams = virtualParams.Distinct().ToArray();
        _steps = _virtualParams.Select(step).ToArray();
    }

    /// <summary>Residual only (no gradients), used for the central differences.</summary>
    private double Value(double[] val)
    {
        var vin = Virtuals(val);
        int nl = NumVirtual + Direct.Length;
        Span<Ad> loc = stackalloc Ad[nl];
        for (int v = 0; v < NumVirtual; v++) loc[v] = Ad.C(vin[v].Value);
        for (int d = 0; d < Direct.Length; d++) loc[NumVirtual + d] = Ad.C(val[Direct[d]]);
        return Fn(loc).V;
    }

    public override double Eval(double[] val, bool[] free, Span<double> grad)
    {
        var vin = Virtuals(val);
        int nl = NumVirtual + Direct.Length;
        Span<Ad> loc = stackalloc Ad[nl];
        for (int v = 0; v < NumVirtual; v++) loc[v] = Ad.C(vin[v].Value);
        for (int d = 0; d < Direct.Length; d++)
        {
            var p = Direct[d];
            loc[NumVirtual + d] = free[p] ? Ad.Var(val[p], NumVirtual + d) : Ad.C(val[p]);
        }
        var r = Fn(loc);
        grad.Clear();
        // Direct inputs: exact AD derivatives.
        for (int d = 0; d < Direct.Length; d++) grad[_slotOf![Direct[d]]] += r.G[NumVirtual + d];
        // Virtual inputs: central difference (f(x + h) − f(x − h)) / 2h of the whole equation per parameter, error
        // O(h²). The parameter is restored afterwards because val is the solver's live array.
        for (int k = 0; k < _virtualParams.Length; k++)
        {
            var p = _virtualParams[k];
            if (!free[p]) continue;
            var x = val[p]; var h = _steps[k];
            val[p] = x + h; var fp = Value(val);
            val[p] = x - h; var fm = Value(val);
            val[p] = x;
            grad[_slotOf![p]] = (fp - fm) / (2 * h);
        }
        return r.V;
    }
}
