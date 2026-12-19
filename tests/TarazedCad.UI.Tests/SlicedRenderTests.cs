using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Rendering;
using TarazedCad.Testing;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Tests;

/// <summary>
/// The Render workspace where the program has one thread (the browser version): the render is worked in slices that
/// the host asks for (RenderViewEditor.WorkSlice), with a question first when it will take long.
/// </summary>
public static class SlicedRenderTests
{
    private static (Workbench Wb, CadSession Session) Make(int width, int height, int samples)
    {
        var ui = new Ui(new AddonWorkspaceTests.NoPainter(), Theme.Light);
        var session = new CadSession(KernelFactory.CreateMeshKernel());
        var wb = new Workbench(session, ui, new AddonWorkspaceTests.NoPlatform());
        Assert.True(session.Call("feature.box", new { length = "40 mm", width = "30 mm", height = "20 mm" }) == OpStatus.Finished, "a box to render");
        var r = session.Doc.Render;
        r.Width = width; r.Height = height; r.Samples = samples;
        return (wb, session);
    }

    /// <summary>Runs the test as the one-thread platform, and puts the settings back.</summary>
    private static void OneThread(Action test, double askAbove = 1e9)
    {
        bool before = PlatformLimits.OneThread; double ask = RenderViewEditor.AskAboveSeconds;
        PlatformLimits.OneThread = true; RenderViewEditor.AskAboveSeconds = askAbove;
        try { test(); }
        finally { PlatformLimits.OneThread = before; RenderViewEditor.AskAboveSeconds = ask; }
    }

    [Test]
    public static void ARenderInSlicesGivesThePictureOfTheRenderOnThreads()
    {
        OneThread(() =>
        {
            var (wb, session) = Make(96, 64, 6);
            using var _s = session;
            var view = wb.RenderView;
            view.Start(final: true);
            Assert.True(view.IsSliced && view.IsRendering, "a render in slices is in hand");
            Assert.False(view.NeedsFrames, "it asks for frames itself: the host need not draw one after another");
            int slices = 0, shown = 0;
            double last = 0;
            while (view.IsSliced)
            {
                if (view.WorkSlice(0.002)) shown++;
                Assert.True(view.SlicedFraction >= last || !view.IsSliced, "it never goes back");
                last = view.SlicedFraction;
                Assert.True(++slices < 100_000, "the render in slices never ends");
            }
            Assert.True(slices > 3, $"more than a few slices of 2 ms ({slices})");
            Assert.True(shown >= 2, "it showed something on the way and at the end");
            Assert.True(view.HasImage, "the picture is there");
            Assert.True(view.StatusText.StartsWith("Done · 96 × 64 · 6 samples", StringComparison.Ordinal), view.StatusText);
            Assert.False(view.IsRendering);
            // The same scene and settings on threads, as the desktop renders them.
            var st = RenderService.Settings(session.Doc.Render);
            st.Device = RenderDevice.Cpu;
            using var tracer = new PathTracer(RenderService.ViewScene(session, null), st);
            var whole = tracer.Render(default);
            var mine = view.LastImage!;
            Assert.Equal(whole.Pixels.Length, mine.Pixels.Length);
            for (int i = 0; i < whole.Pixels.Length; i++) Assert.True(whole.Pixels[i] == mine.Pixels[i], $"value {i} differs from the render on threads");
            // The picture stays when the workspace is left and come back to; Close puts it away.
            wb.OpenWorkspace(Workspace.Design);
            wb.OpenWorkspace(Workspace.Render);
            Assert.True(view.KeepsPicture && view.HasImage, "still on show after coming back");
        });
    }

    [Test]
    public static void StoppedItKeepsThePictureSoFar()
    {
        OneThread(() =>
        {
            var (wb, session) = Make(128, 80, 16);
            using var _s = session;
            var view = wb.RenderView;
            view.Start(final: true);
            while (view.SlicedFraction < 0.3) view.WorkSlice(0.002);
            view.Stop();
            Assert.False(view.IsSliced || view.IsRendering, "stopped at once");
            Assert.True(view.HasImage, "the picture so far is kept");
            Assert.True(view.StatusText.StartsWith("Stopped at ", StringComparison.Ordinal), view.StatusText);
            Assert.Equal(128, view.LastImage!.Width);
            Assert.True(view.LastImage.Pixels.All(float.IsFinite), "finite everywhere");
            Assert.False(view.WorkSlice(0.01), "nothing more to do");
            // A slice that throws (the host catches it) ends the render, not the program: it is given up with the reason said.
            view.Start(final: true);
            view.WorkSlice(0.002);
            view.GiveUpSliced("a fault made for the test");
            Assert.False(view.IsSliced || view.IsRendering, "given up");
            Assert.Equal("The render stopped: a fault made for the test", view.StatusText);
            // Render again runs to the end.
            view.Start(final: true);
            while (view.IsSliced) view.WorkSlice(0.01);
            Assert.True(view.StatusText.StartsWith("Done", StringComparison.Ordinal), view.StatusText);
        });
    }

    [Test]
    public static void ALongRenderIsAskedAboutFirstWithAQuickLookOffered()
    {
        // (Every render over a thousandth of a second counts as long here, so the question comes after the first
        // 0.8 s of tracing.)
        OneThread(() =>
        {
            var (wb, session) = Make(320, 200, 128);
            using var _s = session;
            var view = wb.RenderView;
            view.Start(final: true);
            int n = 0;
            while (!view.IsAsking) { view.WorkSlice(0.05); Assert.True(view.IsSliced && ++n < 1000, "the question never came"); }
            var text = view.QuestionText!.Value;
            Assert.True(text.Line.StartsWith("This picture will take about ", StringComparison.Ordinal), text.Line);
            Assert.Equal("Render it (320 × 200, 128 samples)", text.Full);
            Assert.True(text.Quick != null && text.Quick.Contains("320 × 200, 32 samples", StringComparison.Ordinal), text.Quick ?? "no quick look");
            double held = view.SlicedFraction;
            Assert.False(view.WorkSlice(0.05), "held while the question waits");
            Assert.Equal(held, view.SlicedFraction);
            // The quick look: a new, smaller render of the same shot, to its end.
            view.Answer(asAsked: false);
            Assert.True(view.IsSliced && !view.IsAsking, "the quick look is rendering");
            while (view.IsSliced) { view.WorkSlice(0.05); Assert.False(view.IsAsking, "not asked twice"); }
            Assert.True(view.StatusText.StartsWith("Done · 320 × 200 · 32 samples", StringComparison.Ordinal) && view.StatusText.EndsWith("quick look", StringComparison.Ordinal), view.StatusText);
            Assert.Equal(320, view.LastImage!.Width);
            Assert.Equal(128, session.Doc.Render.Samples);       // the design's own settings are not touched
            // Render pressed again for the same size and quality: the answer stands, no second question.
            view.Start(final: true);
            for (int i = 0; i < 40 && view.IsSliced; i++) { view.WorkSlice(0.05); Assert.False(view.IsAsking, "asked again"); }
            view.Stop();
            // Another size is another question; "Render it" lets the held render go on from where it was.
            session.Doc.Render.Width = 300;
            view.Start(final: true);
            n = 0;
            while (!view.IsAsking) { view.WorkSlice(0.05); Assert.True(++n < 1000, "the question never came for the new size"); }
            held = view.SlicedFraction;
            view.Answer(asAsked: true);
            view.WorkSlice(0.05);
            Assert.True(view.IsSliced && !view.IsAsking && view.SlicedFraction > held, "it goes on from where it was held");
            // Cancel on a question: nothing is rendered and the view is back.
            view.Stop();
            session.Doc.Render.Width = 280;
            view.Start(final: true);
            while (!view.IsAsking) view.WorkSlice(0.05);
            view.AnswerCancel();
            Assert.False(view.IsSliced || view.IsRendering || view.IsAsking, "cancelled");
        }, askAbove: 0.001);
    }

    [Test]
    public static void TheQuickLookIsAtMost640PixelsAnd32Samples()
    {
        var big = RenderViewEditor.QuickLook(new RenderSettings { Width = 1280, Height = 800, SamplesPerPixel = 128 })!;
        Assert.Equal(640, big.Width); Assert.Equal(400, big.Height); Assert.Equal(32, big.SamplesPerPixel);
        var tall = RenderViewEditor.QuickLook(new RenderSettings { Width = 600, Height = 1800, SamplesPerPixel = 16 })!;
        Assert.Equal(213, tall.Width); Assert.Equal(640, tall.Height); Assert.Equal(16, tall.SamplesPerPixel);
        Assert.True(RenderViewEditor.QuickLook(new RenderSettings { Width = 640, Height = 400, SamplesPerPixel = 32 }) == null, "nothing quicker to offer");
    }

    [Test]
    public static void OnTheDesktopNothingIsSliced()
    {
        Assert.False(PlatformLimits.OneThread, "the desktop has threads");
        var (wb, session) = Make(48, 32, 2);
        using var _s = session;
        var view = wb.RenderView;
        view.Start(final: true);
        Assert.False(view.IsSliced, "a render on threads");
        Assert.True(view.NeedsFrames || view.HasImage, "running on a thread, or already done");
        Assert.False(view.WorkSlice(0.01), "no slice to work");
        view.Stop();
        Assert.False(view.KeepsPicture, "the picture of a render on threads is put away on coming back, as before");
    }
}
