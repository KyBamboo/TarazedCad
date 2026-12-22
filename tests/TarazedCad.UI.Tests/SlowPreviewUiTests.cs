using System.Diagnostics;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Testing;

/// <summary>
/// The window while a feature dialog's preview is slow (the author's connector, 21 Dec 2026: a 12 s join at every
/// change of Extrude's dialog, "a full blown dead lock"): with previews worked out apart from the window, as the
/// desktop and the page have them, it goes on drawing frames and taking input, the dialog says "Working it out…",
/// and a newer change takes the place of the older one, whose result is never shown.
/// </summary>
public static class SlowPreviewUiTests
{
    private static void Ok(OpStatus st, CadSession s) =>
        Assert.True(st == OpStatus.Finished, s.Journal.Entries.Where(j => j.Operator == "report").Select(j => j.Message).LastOrDefault() ?? st.ToString());

    /// <summary>
    /// An Extrude whose preview takes half a second: every frame of the window meanwhile is quick, the dialog says
    /// it is working, a distance typed while the first is worked out is the one shown, and the window takes one
    /// preview only, the newest.
    /// </summary>
    [Test]
    public static void TheWindowGoesOnWhileASlowPreviewIsWorkedOut()
    {
        var kernel = new SlowKernel(KernelFactory.CreateMeshKernel());
        using var d = new DialogDriver(kernel: kernel);
        d.Wb.BackgroundPreviews = true;
        var s = d.Session;
        Ok(s.Call("sketch.create", new Dictionary<string, object?> { ["plane"] = "XY" }), s);
        Ok(s.Call("sketch.rectangle", new Dictionary<string, object?> { ["x1"] = 0.0, ["y1"] = 0.0, ["x2"] = 20.0, ["y2"] = 10.0 }), s);
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new Dictionary<string, object?> { ["kind"] = "Profile", ["key"] = s.Doc.Features.Last().Id, ["index"] = 0 }), s);
        d.Frame();
        int taken = 0;
        s.Background.Taken += () => taken++;

        kernel.ExtrudeMilliseconds = 500;
        var open = Stopwatch.StartNew();
        Assert.True(d.Wb.Call("feature.extrude", invoke: true), "Extrude's dialog opens");
        Assert.True(open.ElapsedMilliseconds < 250, $"at once, not after the preview ({open.ElapsedMilliseconds} ms)");
        var edit = d.Wb.Dialog.Session!;
        d.Frame();
        Assert.True(d.Painter.Said!.Any(x => x.Contains("Working it out")), "the dialog says it is working: " + d.AllSaid);

        // Frames while it is worked out: each one quick; halfway, a new distance is typed in.
        double slowest = 0; int frames = 0; bool changed = false;
        var clock = Stopwatch.StartNew();
        while (s.Background.Busy && clock.ElapsedMilliseconds < 10000)
        {
            var frame = Stopwatch.StartNew();
            d.Frame();
            slowest = Math.Max(slowest, frame.Elapsed.TotalMilliseconds);
            frames++;
            if (!changed && clock.ElapsedMilliseconds > 150) { changed = true; edit.Set("Distance", (TarazedCad.Core.Expressions.Expr)"20 mm"); }
            Thread.Sleep(10);
        }
        d.Frame(); d.Frame();
        Assert.True(changed, "the distance was changed while the first was worked out");
        Assert.True(frames >= 10, $"the window went on drawing ({frames} frames)");
        Assert.True(slowest < 200, $"no frame waited for the preview (the slowest took {slowest:F0} ms; the preview takes 500)");
        Assert.False(d.Painter.Said!.Any(x => x.Contains("Working it out")), "done: the dialog no longer says it is working");
        Assert.Equal(1, taken, "the window took one preview: the newest");
        var body = s.State.Bodies.Single(b => b.Shape != null);
        Assert.Near(20, s.Kernel.Bounds(body.Shape!).Max.Z, 1e-6, "the newer distance is shown, never the older");
        Assert.True(kernel.Stopped >= 1, $"the older was stopped before it was done ({kernel.Extrudes} begun, {kernel.Stopped} stopped)");
        d.Wb.Dialog.Cancel();
    }
}
