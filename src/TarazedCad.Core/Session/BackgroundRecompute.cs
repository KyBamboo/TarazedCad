using System.Diagnostics;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Serialization;

namespace TarazedCad.Core.Session;

/// <summary>
/// A feature dialog's preview worked out apart from the window, so a slow one does not freeze it (the author, 21 Dec
/// 2026, with a maker's connector: a 12 s join at every change of Extrude's dialog, "a full blown dead lock"). The
/// window keeps drawing and answering while it is worked out; a newer change drops the older work; the dialog says
/// "Working it out…" meanwhile.
/// </summary>
/// <remarks>
/// <para>
/// The work apart from the window is done on a <b>copy</b> of the design (through JSON, as undo does), never on the
/// design itself, which the dialog goes on changing. Its result is not handed to the window: it fills the
/// evaluator's cache, and when it is done, and no newer change was asked for, the window works out the live design
/// itself as it always has (<see cref="CadSession.Recompute"/>), every feature then found in the cache. So what the
/// window shows always comes from the design as it stands, never from an older input; the work apart from it can
/// only make that quick.
/// </para>
/// <para>
/// On the desktop the work runs on a thread of its own, one run at a time, the newest change taken next; a newer
/// change cancels the run in progress, which stops at the next feature, or sooner where the kernel looks at the
/// stop (<see cref="Kernel.KernelWork"/>). In a program without threads (the page) the work runs a slice at a time
/// between frames (<see cref="SlicedWork"/>), a feature or more a slice: the page draws and answers between
/// features, and a newer change drops the older work at the next one; one long feature still holds the page while
/// it is worked out.
/// </para>
/// <para>
/// A preview that is quick shows at once, as before: the window waits for it a few hundredths of a second
/// (<see cref="QuickMilliseconds"/>) before it goes on without it.
/// </para>
/// </remarks>
public sealed class BackgroundRecompute
{
    private readonly CadSession _session;
    // The window thread's own: the latest change asked for, the latest whose result the window has taken, what is
    // to follow when it has, and since when the window is waiting.
    private int _asked, _taken;
    private Action? _whenReady;
    private Stopwatch? _since;
    // Shared with the work: under _gate.
    private readonly object _gate = new();
    private int _worked;
    private CancellationTokenSource? _cts;
    private (int Gen, Document Doc, CancellationToken Ct)? _next;
    private bool _working;

    internal BackgroundRecompute(CadSession session) { _session = session; }

    /// <summary>
    /// Whether previews are worked out apart from the window. The window turns it on (the desktop's and the page's);
    /// scripts, tests and the console work synchronously, as they always have.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>How the work hands something to the window thread (the workbench's Post); needed on the desktop.</summary>
    public Action<Action>? Post { get; set; }

    /// <summary>Wakes the window when the work is done, so it does not wait for its next event (may be null).</summary>
    public Action? Wake { get; set; }

    /// <summary>How long the window waits for a preview before it goes on drawing without it (ms).</summary>
    public int QuickMilliseconds { get; set; } = 40;

    /// <summary>Whether the window is waiting for a preview (its last change not yet shown).</summary>
    public bool Busy => _asked != _taken;

    /// <summary>How long the window has been waiting for the preview (s); 0 when it is not.</summary>
    public double Seconds => Busy && _since != null ? _since.Elapsed.TotalSeconds : 0;

    /// <summary>Raised on the window thread when a preview that was waited for has been taken.</summary>
    public event Action? Taken;

    /// <summary>
    /// Asks for the design as it now stands to be worked out. Returns true when it is ready at once (the caller then
    /// works the design out itself, quickly, as it always has); otherwise <paramref name="whenReady"/> runs on the
    /// window thread once it is, unless a newer change was asked for meanwhile (only the newest one's runs).
    /// </summary>
    public bool Ask(Action whenReady)
    {
        int gen = ++_asked;
        _whenReady = whenReady;
        _since ??= Stopwatch.StartNew();
        var copy = Copy(_session.Doc);
        CancellationToken ct;
        lock (_gate)
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            ct = _cts.Token;
        }
        bool ready = SlicedWork.Required ? Slices(gen, copy, ct) : Thread(gen, copy, ct);
        if (!ready) return false;
        _taken = gen; _whenReady = null; _since = null;
        return true;
    }

    /// <summary>Stops the work and forgets the change asked for (the dialog was cancelled or has ended).</summary>
    public void Drop()
    {
        lock (_gate) { _cts?.Cancel(); _next = null; }
        _taken = _asked; _whenReady = null; _since = null;
    }

    // ------------------------------------------------------------------------------------------ the desktop

    private bool Thread(int gen, Document copy, CancellationToken ct)
    {
        lock (_gate)
        {
            _next = (gen, copy, ct);
            if (!_working) { _working = true; Task.Run(Work); }
            // A quick preview: wait for it a little, so it shows at once.
            var clock = Stopwatch.StartNew();
            while (_worked < gen)
            {
                int left = QuickMilliseconds - (int)clock.ElapsedMilliseconds;
                if (left <= 0) break;
                Monitor.Wait(_gate, left);
            }
            return _worked >= gen;
        }
    }

    // The thread apart from the window: one run at a time, the newest change asked for next.
    private void Work()
    {
        while (true)
        {
            (int Gen, Document Doc, CancellationToken Ct) job;
            lock (_gate)
            {
                if (_next == null) { _working = false; return; }
                job = _next.Value; _next = null;
            }
            if (job.Ct.IsCancellationRequested) continue;
            try
            {
                var result = _session.Evaluator.Evaluate(job.Doc, null, job.Ct);
                Meshes(result, job.Ct);
            }
            catch (OperationCanceledException) { continue; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Something the evaluator does not take as a feature's failure: the window's own evaluation meets it
                // again and says what it is, as it always has.
                Debug.WriteLine("Preview worked out apart from the window: " + e);
            }
            lock (_gate) { if (job.Gen > _worked) _worked = job.Gen; Monitor.PulseAll(_gate); }
            Post?.Invoke(() => Done(job.Gen));
            Wake?.Invoke();
        }
    }

    // The display meshes of the bodies worked out, made here and kept on the bodies (the window finds the same bodies
    // in the cache): the window thread then does not tessellate them, nor wait for a kernel busy with the next run.
    private void Meshes(EvalResult result, CancellationToken ct)
    {
        foreach (var b in result.State.Bodies)
        {
            if (ct.IsCancellationRequested) return;
            if (b.Shape == null || b.CachedMesh != null) continue;
            try { b.Mesh(_session.Evaluator.Kernel, _session.Evaluator.Tessellation); }
            catch (Exception e) when (e is Kernel.KernelException or InvalidOperationException or ArgumentException) { }
        }
    }

    // ------------------------------------------------------------------------------------------ the page

    // A feature or more a slice between frames; the first slice at once, within the quick wait.
    private bool Slices(int gen, Document copy, CancellationToken ct)
    {
        var steps = _session.Evaluator.Steps(copy, _ => { }, null, ct).GetEnumerator();
        bool finished = false;
        // Works for about the time given; true when there is no more to do (finished, or dropped).
        bool Run(double seconds)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                do
                {
                    if (ct.IsCancellationRequested) return true;
                    if (!steps.MoveNext()) { finished = true; return true; }
                }
                while (clock.Elapsed.TotalSeconds < seconds);
            }
            catch (OperationCanceledException) { return true; }
            catch (Exception e) when (e is not OutOfMemoryException) { Debug.WriteLine("Preview worked out between frames: " + e); finished = true; return true; }
            return false;
        }
        if (Run(QuickMilliseconds / 1000.0))
        {
            if (!finished) return false;
            lock (_gate) if (gen > _worked) _worked = gen;
            return true;
        }
        SlicedWork.Add(seconds =>
        {
            if (!Run(seconds)) return (true, false);
            if (finished)
            {
                lock (_gate) if (gen > _worked) _worked = gen;
                if (Post != null) Post(() => Done(gen)); else Done(gen);
            }
            return (false, finished);
        });
        return false;
    }

    // ------------------------------------------------------------------------------------------ the window thread

    // The work for a change is done: if it is still the newest asked for, the window takes it.
    private void Done(int gen)
    {
        if (gen != _asked || _taken == _asked) return;
        _taken = gen; _since = null;
        var then = _whenReady; _whenReady = null;
        then?.Invoke();
        Taken?.Invoke();
    }

    /// <summary>
    /// The design as it stands, as a document of its own for the work apart from the window: its JSON read back (what
    /// undo restores, and the evaluator's cache keys are the same), with what is kept out of the JSON shared.
    /// </summary>
    private static Document Copy(Document doc)
    {
        var copy = Json.Deserialize<Document>(Json.Serialize(doc, compact: true));
        copy.Attachments = doc.Attachments;
        copy.Kept = doc.Kept;
        copy.ShownLane = doc.ShownLane;
        copy.SortLanes();
        return copy;
    }
}
