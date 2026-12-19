namespace TarazedCad.Flow;

public enum RunState
{
    /// <summary>Still going.</summary>
    Running,
    /// <summary>The numbers stopped changing (or, for flow that swings, their averages did).</summary>
    Settled,
    /// <summary>The most steps allowed were taken before the numbers settled.</summary>
    StepLimit,
    /// <summary>The run broke down (speeds grew without limit).</summary>
    Unstable,
    /// <summary>Stopped from outside.</summary>
    Stopped,
}

/// <summary>
/// One reading taken every few steps. Wind tunnel: drag, lift and side force (N, averaged over the steps since the
/// last reading). Pipe flow: pressure drop (Pa), flow in and flow out (m³/s).
/// </summary>
public readonly record struct MonitorSample(long Step, double A, double B, double C);

/// <summary>
/// Runs a prepared study a stretch at a time (so a window can show progress, a preview, and stop it), takes its
/// readings, and decides when it has settled.
/// </summary>
public sealed class FlowRun
{
    private readonly List<MonitorSample> _samples = new();
    private readonly int[] _inletInner, _outletInner;
    private int _inSample;
    private double _fx, _fy, _fz;

    // Time averages of the fields: at every reading the speed and pressure of every fluid cell are added to a sum, a
    // stretch (Window readings) at a time; the last two full stretches and the one filling are kept. The pictures are
    // drawn from the same readings the numbers are averaged over (FieldWindow), so the two agree.
    private sealed class FieldSum
    {
        public readonly float[] Rho, Ux, Uy, Uz;
        public int Count;
        public FieldSum(int n) { Rho = new float[n]; Ux = new float[n]; Uy = new float[n]; Uz = new float[n]; }
        public void Clear() { Array.Clear(Rho); Array.Clear(Ux); Array.Clear(Uy); Array.Clear(Uz); Count = 0; }
    }
    private readonly List<FieldSum> _sums = new();

    public FlowRun(FlowCase fc)
    {
        Case = fc;
        Solver = fc.Layout == GridLayout.Sparse ? new SparseLbmSolver(fc.Grid, fc.Solver) : new LbmSolver(fc.Grid, fc.Solver);
        if (fc.Kind == StudyKind.WindTunnel) Solver.Initialise(fc.Solver.InletX, fc.Solver.InletY, fc.Solver.InletZ);
        else { Solver.Initialise(0, 0, 0); Solver.InletScale = 0; }
        SampleEvery = (int)Math.Clamp(fc.WindowSteps / 30, 10, 200);
        _inletInner = Inward(fc, fc.InletCells, fc.InletSide);
        _outletInner = Inward(fc, fc.OutletCells, fc.OutletSide);
    }

    public FlowCase Case { get; }
    public IFlowSolver Solver { get; }
    public RunState State { get; private set; } = RunState.Running;
    public int SampleEvery { get; }
    public IReadOnlyList<MonitorSample> Samples => _samples;
    /// <summary>How much the averages still moved between the last two stretches (share of the value).</summary>
    public double Drift { get; private set; } = double.NaN;
    /// <summary>How far the readings swing within the last stretch, top to bottom (share of the value).</summary>
    public double Swing { get; private set; } = double.NaN;
    /// <summary>
    /// For a run that reached its step limit with its averages settled: how much the average over the last quarter of
    /// the readings differs from the quarter before (share of the value); NaN otherwise.
    /// </summary>
    public double LongDrift { get; private set; } = double.NaN;
    /// <summary>Readings in a stretch (about one pass of the fluid through the grid).</summary>
    public int Window => (int)Math.Max(3, Case.WindowSteps / SampleEvery);

    /// <summary>A guess at how far along the run is, 0..1.</summary>
    public double Progress => State != RunState.Running ? 1 : Math.Min(0.99, Solver.Steps / (double)Math.Max(1, Case.ExpectedSteps));

    /// <summary>Runs up to the given number of steps; false once the run has ended.</summary>
    public bool Advance(int steps)
    {
        int done = 0;
        while (done < steps && State == RunState.Running)
        {
            if (Case.Kind == StudyKind.PipeFlow)
            {
                double t = Math.Min(1, Solver.Steps / (double)Math.Max(1, Case.RampSteps));
                Solver.InletScale = 0.5 * (1 - Math.Cos(Math.PI * t));
            }
            Solver.Step();
            var f = Solver.Force;
            _fx += f.X; _fy += f.Y; _fz += f.Z;
            done++;
            if (++_inSample == SampleEvery) { Take(); _inSample = 0; Decide(); }
        }
        return State == RunState.Running;
    }

    /// <summary>Runs to the end, calling back after each stretch.</summary>
    public void RunToEnd(CancellationToken cancel = default, Action<FlowRun>? after = null)
    {
        while (State == RunState.Running)
        {
            if (cancel.IsCancellationRequested) { Stop(); break; }
            Advance(SampleEvery * 5);
            after?.Invoke(this);
        }
    }

    public void Stop() { if (State == RunState.Running) State = RunState.Stopped; }

    private void Take()
    {
        var fc = Case;
        if (fc.Kind == StudyKind.WindTunnel)
        {
            double k = fc.ForceScale / SampleEvery;
            var force = new[] { _fx * k * fc.ForceFactor[0], _fy * k * fc.ForceFactor[1], _fz * k * fc.ForceFactor[2] };
            _fx = _fy = _fz = 0;
            int side = 3 - fc.FlowAxis - fc.UpAxis;
            _samples.Add(new MonitorSample(Solver.Steps, force[fc.FlowAxis] * fc.FlowSign, force[fc.UpAxis] * fc.UpSign, force[side]));
        }
        else
        {
            double dp = (Solver.MeanDensity(fc.InletCells) - Solver.MeanDensity(fc.OutletCells)) * fc.PressureScale;
            double area = fc.CellMetres * fc.CellMetres * fc.VelocityScale;
            int inAxis = (int)fc.InletSide / 2, outAxis = (int)fc.OutletSide / 2;
            int inSign = (int)fc.InletSide % 2 == 0 ? 1 : -1, outSign = (int)fc.OutletSide % 2 == 0 ? -1 : 1;
            double qIn = Solver.SumVelocity(_inletInner, inAxis) * inSign * area;
            double qOut = Solver.SumVelocity(_outletInner, outAxis) * outSign * area;
            _samples.Add(new MonitorSample(Solver.Steps, dp, qIn, qOut));
        }
        AddFields();
    }

    private void AddFields()
    {
        if (_sums.Count == 0 || _sums[^1].Count >= Window)
        {
            FieldSum next;
            if (_sums.Count == 3) { next = _sums[0]; _sums.RemoveAt(0); next.Clear(); }
            else next = new FieldSum(Solver.FluidCells);
            _sums.Add(next);
        }
        var cur = _sums[^1];
        Solver.AddFluidFields(cur.Rho, cur.Ux, cur.Uy, cur.Uz);
        cur.Count++;
    }

    /// <summary>
    /// The time-averaged fields over the last readings: whole stretches back from the newest until at least
    /// <paramref name="atLeast"/> readings are in (or all that are kept). Fills density, speeds (lattice units) and
    /// returns how many readings they average (0: none yet, the arrays are left alone).
    /// </summary>
    public int FieldWindow(int atLeast, float[] rho, float[] ux, float[] uy, float[] uz)
    {
        var parts = new List<FieldSum>();
        int count = 0;
        for (int i = _sums.Count - 1; i >= 0 && count < atLeast; i--) { if (_sums[i].Count == 0) continue; parts.Add(_sums[i]); count += _sums[i].Count; }
        if (count == 0) return 0;
        int n = rho.Length;
        float inv = 1f / count;
        Parallel.For(0, (n + 8191) / 8192, k =>
        {
            for (int id = k * 8192, e = Math.Min(n, id + 8192); id < e; id++)
            {
                float r = 0, x = 0, y = 0, z = 0;
                foreach (var p in parts) { r += p.Rho[id]; x += p.Ux[id]; y += p.Uy[id]; z += p.Uz[id]; }
                rho[id] = 1 + r * inv; ux[id] = x * inv; uy[id] = y * inv; uz[id] = z * inv;
            }
        });
        return count;
    }

    private void Decide()
    {
        var last = _samples[^1];
        if (double.IsNaN(last.A) || double.IsNaN(last.B) || double.IsNaN(last.C) || double.IsInfinity(last.A))
        { State = RunState.Unstable; return; }
        if (_samples.Count % 10 == 0)
        {
            double top = Solver.MaxSpeed();
            if (double.IsNaN(top) || top > 0.4) { State = RunState.Unstable; return; }
        }
        // Settled: compare the averages of the last three stretches. The last change, plus what is still to come if
        // the changes are shrinking the way they have been (a slow creep counts in full), must be under 0.5 % of the
        // value (1.5 % for flow that swings, whose averages wander more).
        int w = (int)Math.Max(3, Case.WindowSteps / SampleEvery);
        if (Solver.Steps >= Case.MinSteps && _samples.Count >= 3 * w)
        {
            List<MonitorSample> Stretch(int k) => _samples.Skip(_samples.Count - (k + 1) * w).Take(w).ToList();
            var s2 = Stretch(0); var s1 = Stretch(1); var s0 = Stretch(2);
            bool wind = Case.Kind == StudyKind.WindTunnel;
            double m2 = s2.Average(s => s.A), scale = Math.Max(Math.Abs(m2), 1e-30);
            double swing = (s2.Max(s => s.A) - s2.Min(s => s.A)) / scale;
            if (wind) swing = Math.Max(swing, (s2.Max(s => s.B) - s2.Min(s => s.B)) / scale);
            double Coming(Func<MonitorSample, double> f)
            {
                double a0 = s0.Average(f), a1 = s1.Average(f), a2 = s2.Average(f);
                double d1 = a1 - a0, d2 = a2 - a1;
                if (d1 * d2 > 0 && Math.Abs(d2) < Math.Abs(d1)) { double r = d2 / d1; return Math.Abs(d2) + Math.Abs(d2) * r / (1 - r); }
                return Math.Abs(d2) * (d1 * d2 > 0 ? 10 : 1);
            }
            double drift = Coming(s => s.A) / scale;
            if (wind) drift = Math.Max(drift, Coming(s => s.B) / scale);
            double leak = 0;
            if (!wind)
            {
                double qIn = s2.Average(s => s.B), qOut = s2.Average(s => s.C);
                leak = Math.Abs(qIn - qOut) / Math.Max(Math.Abs(qIn), 1e-30);
            }
            // A swing still shrinking from one stretch to the next is the start dying away, not the flow's own:
            // wait for it (a swing that holds is the flow's own, and its averages are what count).
            double swingBefore = (s1.Max(s => s.A) - s1.Min(s => s.A)) / scale;
            if (wind) swingBefore = Math.Max(swingBefore, (s1.Max(s => s.B) - s1.Min(s => s.B)) / scale);
            bool dying = swing >= 0.02 && swing < 0.7 * swingBefore;
            Swing = swing; Drift = Math.Max(drift, leak);
            if (!dying && drift < (swing < 0.02 ? 0.005 : 0.015) && leak < 0.01) { State = RunState.Settled; return; }
        }
        if (Solver.Steps >= Case.MaxSteps)
        {
            // At the limit, flow that keeps swinging may still have settled on average: the last quarter of the
            // readings against the quarter before (long stretches, over which the swing averages out). Within 0.5 %
            // (and, for pipes, flow in and out agreeing within 1 % over the last quarter), its averages have settled.
            int q = _samples.Count / 4;
            if (q >= Window)
            {
                var lastQ = _samples.Skip(_samples.Count - q).ToList();
                var beforeQ = _samples.Skip(_samples.Count - 2 * q).Take(q).ToList();
                bool wind = Case.Kind == StudyKind.WindTunnel;
                double scale = Math.Max(Math.Abs(lastQ.Average(t => t.A)), 1e-30);
                double drift = Math.Abs(lastQ.Average(t => t.A) - beforeQ.Average(t => t.A)) / scale;
                if (wind) drift = Math.Max(drift, Math.Abs(lastQ.Average(t => t.B) - beforeQ.Average(t => t.B)) / scale);
                // Flow in against flow out: under 1 %, or a difference that holds still from one quarter to the next
                // (the method's own, not fluid still filling or draining; the note gives it).
                static double Leak(List<MonitorSample> q) => (q.Average(t => t.B) - q.Average(t => t.C)) / Math.Max(Math.Abs(q.Average(t => t.B)), 1e-30);
                bool leakOk = wind || Math.Abs(Leak(lastQ)) < 0.01 || Math.Abs(Leak(lastQ) - Leak(beforeQ)) < 0.002;
                if (drift < 0.005 && leakOk) { LongDrift = drift; State = RunState.Settled; return; }
            }
            State = RunState.StepLimit;
        }
    }

    // The cells one step in from an opening's cells (where the flow through it is read).
    private static int[] Inward(FlowCase fc, int[] cells, GridSide side)
    {
        if (cells.Length == 0) return cells;
        var g = fc.Grid;
        int axis = (int)side / 2, step = (int)side % 2 == 0 ? 1 : -1;
        var list = new List<int>();
        foreach (var i in cells)
        {
            var (x, y, z) = g.Cell(i);
            if (axis == 0) x += step; else if (axis == 1) y += step; else z += step;
            if (x < 0 || y < 0 || z < 0 || x >= g.Nx || y >= g.Ny || z >= g.Nz) continue;
            int j = g.Index(x, y, z);
            if (g.Solid[j] == 0) list.Add(j);
        }
        return list.ToArray();
    }

    /// <summary>The result as it stands now (also part way, as a preview).</summary>
    public FlowResult Result() => FlowResult.From(this);
}
