using System.Collections.Concurrent;
using System.Diagnostics;
using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Testing;

/// <summary>
/// A feature dialog's preview worked out apart from the window (CadSession.Background): the window is not held by a
/// slow preview, the result it takes is the design's own worked out by itself (from the cache), a newer change drops
/// the older work, OK pressed meanwhile is done once the preview is ready, and Cancel puts the design back at once.
/// Found with the author's connector, 21 Dec 2026: a 12 s join at every change of Extrude's dialog froze the window.
/// The previews here are slow on purpose: SlowKernel takes its time over Extrude.
/// </summary>
public static class BackgroundRecomputeTests
{
    // A session on the slow kernel, previews apart from the window, handed back through a queue the test empties
    // (the window's Post).
    private static (CadSession S, SlowKernel K, ConcurrentQueue<Action> Posted) Slow(int extrudeMs, int quickMs = 0)
    {
        var k = new SlowKernel(KernelFactory.CreateMeshKernel()) { ExtrudeMilliseconds = extrudeMs };
        var s = new CadSession(k);
        var posted = new ConcurrentQueue<Action>();
        s.Background.Enabled = true;
        s.Background.Post = posted.Enqueue;
        s.Background.QuickMilliseconds = quickMs;
        return (s, k, posted);
    }

    // A rectangle 20 x 10 on XY, its profile selected.
    private static void Rectangle(CadSession s)
    {
        Kernels.Ok(s.Call("sketch.create", new Dictionary<string, object?> { ["plane"] = "XY" }), s);
        Kernels.Ok(s.Call("sketch.rectangle", new Dictionary<string, object?> { ["x1"] = 0.0, ["y1"] = 0.0, ["x2"] = 20.0, ["y2"] = 10.0 }), s);
        Kernels.Ok(s.Call("sketch.finish"), s);
        Kernels.Ok(s.Call("select.item", new Dictionary<string, object?> { ["kind"] = "Profile", ["key"] = s.Doc.Features.Last().Id, ["index"] = 0 }), s);
    }

    // An Extrude dialog opened on the selected profile (what pressing E does).
    private static FeatureEditSession Extrude(CadSession s, string distance = "10 mm")
    {
        var f = new ExtrudeFeature { Distance = distance };
        f.InitFromSelection(s.Selection, s.State, s.Doc);
        return s.BeginFeatureEdit(f, isNew: true);
    }

    private static FeatureEditSession OpenExtrude(CadSession s) { Rectangle(s); return Extrude(s); }

    // What the window does between its frames: runs what the work handed back, until the preview is taken (or the
    // time is up).
    private static void Pump(CadSession s, ConcurrentQueue<Action> posted, int ms = 10000)
    {
        var clock = Stopwatch.StartNew();
        while (s.Background.Busy && clock.ElapsedMilliseconds < ms)
        {
            while (posted.TryDequeue(out var a)) a();
            Thread.Sleep(2);
        }
        while (posted.TryDequeue(out var a)) a();
    }

    private static double Volume(CadSession s) => s.State.Bodies.Where(b => b.Shape != null).Sum(b => s.Kernel.MassProperties(b.Shape!).Volume);

    /// <summary>
    /// A slow preview: the dialog opens at once saying "Working it out…" (the window is not held), and the view keeps
    /// what it had. When the work is done the window works the design out itself and finds every feature in the cache
    /// (nothing is worked out again), the extrusion then shown.
    /// </summary>
    [Test]
    public static void ASlowPreviewLeavesTheWindowAndIsTakenFromTheCache()
    {
        var (s, k, posted) = Slow(400);
        using var _ = s;
        Rectangle(s);
        var clock = Stopwatch.StartNew();
        var edit = Extrude(s);
        Assert.True(clock.ElapsedMilliseconds < 300, $"the dialog opened at once ({clock.ElapsedMilliseconds} ms), the extrusion still being worked out");
        Assert.True(s.Background.Busy, "worked out apart from the window");
        Assert.True(edit.Working?.StartsWith("Working it out", StringComparison.Ordinal) == true && edit.Message == edit.Working, "the dialog says so: " + edit.Message);
        Assert.Equal(0.0, Volume(s), "the view keeps what it had: no extrusion yet");

        Pump(s, posted);
        Assert.False(s.Background.Busy, "taken");
        Assert.True(edit.Working == null, "the dialog no longer says it is working");
        Assert.Equal(0, s.Result!.Recomputed, "the window found every feature in the cache");
        Assert.Near(20 * 10 * 10, Volume(s), 1e-6, "the extrusion shown");
        edit.Cancel();
    }

    /// <summary>
    /// A newer change while the older is worked out: the older is dropped (stopped where the kernel looks, or never
    /// begun), and only the newer is shown: the window takes one preview, the newest.
    /// </summary>
    [Test]
    public static void ANewerChangeDropsTheOlder()
    {
        var (s, k, posted) = Slow(400);
        using var _ = s;
        int taken = 0;
        s.Background.Taken += () => taken++;
        var edit = OpenExtrude(s);
        Thread.Sleep(50); // the first run is under way
        edit.Set("Distance", (TarazedCad.Core.Expressions.Expr)"20 mm");
        Pump(s, posted);
        Assert.Equal(1, taken, "one preview taken: the newest");
        Assert.Near(20 * 10 * 20, Volume(s), 1e-6, "the newer change's extrusion, never the older's");
        Assert.True(k.Stopped >= 1, $"the older stopped before it was done ({k.Extrudes} begun, {k.Stopped} stopped)");
        edit.Cancel();
    }

    /// <summary>OK pressed while the preview is worked out: the dialog stays, saying so, and the feature is committed once it is ready.</summary>
    [Test]
    public static void OkWhileWorkingIsDoneWhenReady()
    {
        var (s, k, posted) = Slow(300);
        using var _ = s;
        Rectangle(s);
        int steps = s.Undo.Steps.Count;
        var edit = Extrude(s);
        edit.Commit();
        Assert.True(edit.IsOpen && edit.CommitWaiting, "not done yet: waiting for the preview");
        Assert.True(edit.Message?.Contains("OK when it is ready") == true, "the dialog says so: " + edit.Message);
        Pump(s, posted);
        Assert.False(edit.IsOpen, "done once it was ready");
        var f = s.Doc.Features.OfType<ExtrudeFeature>().Single();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        Assert.Near(20 * 10 * 10, Volume(s), 1e-6, "committed with its extrusion");
        Assert.Equal(steps + 1, s.Undo.Steps.Count, "one undo step, as for any OK");
    }

    /// <summary>Cancel while the preview is worked out: the design is put back at once, and what the work brings back later changes nothing.</summary>
    [Test]
    public static void CancelWhileWorkingPutsTheDesignBack()
    {
        var (s, k, posted) = Slow(300);
        using var _ = s;
        Kernels.Ok(s.Call("sketch.create", new Dictionary<string, object?> { ["plane"] = "XY" }), s);
        Kernels.Ok(s.Call("sketch.rectangle", new Dictionary<string, object?> { ["x1"] = 0.0, ["y1"] = 0.0, ["x2"] = 20.0, ["y2"] = 10.0 }), s);
        Kernels.Ok(s.Call("sketch.finish"), s);
        var before = s.Snapshot();
        Kernels.Ok(s.Call("select.item", new Dictionary<string, object?> { ["kind"] = "Profile", ["key"] = s.Doc.Features.Last().Id, ["index"] = 0 }), s);
        var f = new ExtrudeFeature();
        f.InitFromSelection(s.Selection, s.State, s.Doc);
        var edit = s.BeginFeatureEdit(f, isNew: true);
        Assert.True(s.Background.Busy, "worked out apart from the window");
        edit.Cancel();
        Assert.False(s.Background.Busy, "nothing waited for");
        Assert.Equal(before, s.Snapshot(), "the design as it was");
        Thread.Sleep(400);
        Pump(s, posted, 100);
        Assert.Equal(before, s.Snapshot(), "and still, after the work would have ended");
        Assert.Equal(0.0, Volume(s), "no extrusion");
    }

    /// <summary>
    /// A run stopped in the middle (a feature the kernel was stopped in) leaves nothing in the cache: the window then
    /// works that feature out itself, and it is sound, not a failure the stop left.
    /// </summary>
    [Test]
    public static void AStoppedRunLeavesNothingInTheCache()
    {
        var (s, k, posted) = Slow(0);
        using var _ = s;
        Kernels.Ok(s.Call("sketch.create", new Dictionary<string, object?> { ["plane"] = "XY" }), s);
        Kernels.Ok(s.Call("sketch.rectangle", new Dictionary<string, object?> { ["x1"] = 0.0, ["y1"] = 0.0, ["x2"] = 20.0, ["y2"] = 10.0 }), s);
        Kernels.Ok(s.Call("sketch.finish"), s);
        Kernels.Ok(s.Call("select.item", new Dictionary<string, object?> { ["kind"] = "Profile", ["key"] = s.Doc.Features.Last().Id, ["index"] = 0 }), s);
        s.Background.Enabled = false;
        Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "10 mm" }), s);
        var f = (ExtrudeFeature)s.Doc.Features.Last();
        f.Distance = "15 mm"; // a new input: not in the cache
        k.ExtrudeMilliseconds = 400;
        var copy = Json.Deserialize<Document>(Json.Serialize(s.Doc, compact: true));
        var cts = new CancellationTokenSource();
        var run = Task.Run(() => { try { s.Evaluator.Evaluate(copy, null, cts.Token); return false; } catch (OperationCanceledException) { return true; } });
        Thread.Sleep(80);
        cts.Cancel();
        Assert.True(run.Wait(2000) && run.Result, "the run stopped");
        k.ExtrudeMilliseconds = 0;
        s.Recompute();
        Assert.True(s.Result!.Statuses.Single(x => x.FeatureId == f.Id) is { FromCache: false, Health: FeatureHealth.Ok }, "worked out by the window itself, sound");
        Assert.Near(20 * 10 * 15, Volume(s), 1e-6, "the extrusion of the change");
    }

    /// <summary>A quick preview shows at once, as before: the window waits for it a little and does not say it is working.</summary>
    [Test]
    public static void AQuickPreviewShowsAtOnce()
    {
        var (s, k, posted) = Slow(0, quickMs: 5000);
        using var _ = s;
        var edit = OpenExtrude(s);
        Assert.False(s.Background.Busy, "not waited for");
        Assert.True(edit.Working == null, "the dialog does not say it is working");
        Assert.Near(20 * 10 * 10, Volume(s), 1e-6, "the extrusion shown at once");
        edit.Cancel();
    }
}
