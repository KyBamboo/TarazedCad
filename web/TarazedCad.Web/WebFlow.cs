using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using TarazedCad.Core.Registry;
using TarazedCad.Flow;

namespace TarazedCad.Web;

/// <summary>
/// The Flow workspace in the page. FlowLab is built into the page (it has no addons folder to load a DLL from) and
/// registered as the add-on FlowLab.dll would be, so Settings > Features can turn it off as on the desktop.
/// </summary>
public static partial class WebHost
{
    private static bool _addons;

    /// <summary>Registers the add-ons built into the page, once (before any design is read: a design may hold their features).</summary>
    private static void Addons()
    {
        if (_addons) return;
        _addons = true;
        // One thread here: long work (a flow study's run) is worked in slices between frames, as a render is.
        Core.Session.SlicedWork.Required = true;
        Core.Session.SlicedWork.Started += () => { if (!_slicing) { _slicing = true; StartSlices(); } };
        foreach (var a in AddonLoader.LoadCompiledIn(typeof(FlowLab.FlowAddon).Assembly, "FlowLab.dll"))
            if (a.Error != null) Console.Error.WriteLine($"Add-on failed: {a.Name}: {a.Error}");
    }

    /// <summary>
    /// A slice of the other long work in hand (a flow study's run), when no render is being worked: as long as a
    /// render's slice, shorter while the visitor is doing something. 0 when nothing is left, 1 when there is more,
    /// 2 when there is more and something new to show.
    /// </summary>
    private static int SliceOther()
    {
        if (!Core.Session.SlicedWork.Any) { _slicing = false; return 0; }
        bool busy = Pending.Count > 0 || Clock.Elapsed.TotalSeconds - _inputAt < 0.3;
        var (more, show) = Core.Session.SlicedWork.Slice(busy ? 0.010 : 0.040);
        if (show) { _wb?.RequestRedraw(); RequestFrame(); }
        if (!more) { _slicing = false; return 0; }
        return show ? 2 : 1;
    }

    /// <summary>
    /// "flow": each flow study of the design in front, one after another: its name, its resolution, where its result
    /// stands against the design, a run in progress (how far, steps, time) or "idle", and the state and numbers of
    /// the result it draws. Read only.
    /// </summary>
    private static string SweepFlow()
    {
        var session = _session!;
        var rows = new List<string>();
        foreach (var f in session.Doc.Features.OfType<FlowLab.FlowStudyFeature>())
        {
            var job = FlowLab.FlowJobs.Of(session, f.Id);
            string result = f.Result is { } r ? $"{FlowLab.FlowSummary.State(r)}. {FlowLab.FlowSummary.Numbers(r)}" : "no result";
            string run = job == null ? "idle" : FormattableString.Invariant($"running {job.Progress:P0}, {job.Note}");
            rows.Add($"{f.Name}|{f.Resolution}|{f.ResultState}|{run}|{result}");
        }
        return rows.Count == 0 ? "no flow study" : string.Join(" || ", rows);
    }

    /// <summary>
    /// "flowbench cells seconds": the solver's speed in this page — a wind tunnel round a block with about that many
    /// cells, stepped for that long. Says the cells, the steps, the cells updated a second and what the runtime gives
    /// it (threads, the width of its vectors). Nothing is drawn or kept.
    /// </summary>
    private static string SweepFlowBench(string[] a)
    {
        int cells = a.Length > 0 ? int.Parse(a[0], CultureInfo.InvariantCulture) : 250_000;
        double seconds = a.Length > 1 ? double.Parse(a[1], CultureInfo.InvariantCulture) : 10;
        // A 100 x 60 x 40 mm block: eight corners, twelve triangles.
        double[] p = { -50, -30, 0, 50, -30, 0, 50, 30, 0, -50, 30, 0, -50, -30, 40, 50, -30, 40, 50, 30, 40, -50, 30, 40 };
        int[] t = { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7 };
        var setup = new WindTunnelSetup { Speed = 10, CellBudget = cells };
        setup.Meshes.Add(new FlowMesh("Block", p, t));
        var clock = Stopwatch.StartNew();
        var run = new FlowRun(FlowStudy.Prepare(setup));
        double built = clock.Elapsed.TotalSeconds;
        clock.Restart();
        long before = run.Solver.Steps;
        while (clock.Elapsed.TotalSeconds < seconds && run.State == RunState.Running) run.Advance(10);
        double took = clock.Elapsed.TotalSeconds;
        long steps = run.Solver.Steps - before;
        double rate = steps * (double)run.Solver.FluidCells / Math.Max(1e-9, took);
        return FormattableString.Invariant(
            $"cells={run.Solver.FluidCells}|steps={steps}|seconds={took:F2}|cells_per_s={rate / 1e6:F2}M|built={built:F2}s|threads={Environment.ProcessorCount}|vector={Vector<float>.Count}|accelerated={Vector.IsHardwareAccelerated}");
    }
}
