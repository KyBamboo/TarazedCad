using System.Diagnostics;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO;

namespace TarazedCad.Core.Session;

/// <summary>
/// A design worked out in the background before it is shown (v197; the author, 23 Dec 2026: "automatically open last obj.
/// put a watchdog on to it. Before showing it, open it up in the background and if there is a problem or a run long,
/// error. Then ask"). The host works it a slice at a time (<see cref="Step"/>) and looks at how it stands: ready to be
/// opened, taking long, or with something wrong, said in <see cref="Trouble"/>.
/// </summary>
/// <remarks>
/// It is worked out by the session's own evaluator, apart from the design in front, which is not touched. What it works
/// out stays in the evaluator's cache, so opening the design afterwards (CadSession.OpenChecked) finds every feature
/// done. One feature is one step: a feature that never ends cannot be stopped from here in a program without threads,
/// which is what the host's own watch is for (web/TarazedCad.Web/page.js).
/// </remarks>
public sealed class DesignCheck : IDisposable
{
    private readonly CadSession _session;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource _stop = new();
    private IEnumerator<bool>? _steps;
    private readonly Document? _doc;
    private EvalResult? _result;
    private Queue<EvalBody>? _meshes;

    public DesignCheck(CadSession session, string path)
    {
        _session = session; Path = path;
        try
        {
            _doc = CadSession.ReadDesign(path).Document;
            _steps = session.Evaluator.Steps(_doc, r => _result = r, null, _stop.Token).GetEnumerator();
        }
        // (Whatever is wrong with the file, or with a feature nobody expected: it is a reason to ask, never to stop.)
        catch (Exception e) when (e is not OutOfMemoryException) { Fail("The file could not be read: " + e.Message); CannotOpen = true; }
    }

    public string Path { get; }
    /// <summary>How long it may take before it counts as taking long (s).</summary>
    public double Patience { get; set; } = 20;
    public double Seconds => _clock.Elapsed.TotalSeconds;
    /// <summary>Worked out to the end, or given up.</summary>
    public bool Finished { get; private set; }
    /// <summary>What is wrong with the design, in a sentence or two; null while nothing is known to be.</summary>
    public string? Trouble { get; private set; }
    /// <summary>The file cannot be read at all: there is nothing to open.</summary>
    public bool CannotOpen { get; private set; }
    public bool TakingLong => !Finished && Seconds > Patience;

    /// <summary>Works for about this many seconds (never less than one feature). Returns whether there is more to do.</summary>
    public bool Step(double seconds)
    {
        if (Finished) return false;
        var clock = Stopwatch.StartNew();
        try
        {
            do
            {
                if (_steps != null)
                {
                    if (_steps.MoveNext()) continue;
                    _steps.Dispose(); _steps = null;
                    // What it is drawn from is made here too: a body can take as long to draw as to make.
                    _meshes = new Queue<EvalBody>(_result?.State.Bodies.Where(b => b.Shape != null && b.CachedMesh == null) ?? Enumerable.Empty<EvalBody>());
                }
                else if (_meshes is { Count: > 0 }) _meshes.Dequeue().Mesh(_session.Evaluator.Kernel, _session.Evaluator.Tessellation);
                else { Judge(); return false; }
            }
            while (clock.Elapsed.TotalSeconds < seconds);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Fail($"It could not be worked out: {e.Message}"); return false; }
        return true;
    }

    private void Judge()
    {
        Finished = true;
        var failed = _result?.Statuses.Where(s => s.Health == FeatureHealth.Error).ToList();
        if (failed is not { Count: > 0 }) return;
        var first = failed[0];
        Trouble = (failed.Count == 1 ? "One feature has an error: " : $"{failed.Count} features have errors. The first: ") + $"{_doc?.FindFeature(first.FeatureId)?.Name ?? first.FeatureId}: {first.Message}";
    }

    private void Fail(string why) { Trouble = why; Finished = true; _steps = null; }

    /// <summary>Gives it up: the work stops at the next feature.</summary>
    public void Dispose() { _stop.Cancel(); Finished = true; _steps = null; }
}
