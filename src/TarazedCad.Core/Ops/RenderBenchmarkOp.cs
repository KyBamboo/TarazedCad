using TarazedCad.Core.RenderBridge;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;
using TarazedCad.Rendering;

namespace TarazedCad.Core.Ops;

/// <summary>
/// ops.render.benchmark(samples=16): times the path tracer on the CPU and on the GPU on the current shot (the 3D view's
/// camera, the render settings' resolution, environment and style) and reports seconds and Mrays/s per device and what
/// Auto chooses, in the console and the status line. Each device's warm-up (a sample per pixel; on the CPU until the
/// process has traced 0.5 s) is not timed, nor are scene preparation, GPU context, shader compile or upload. The measurement becomes Auto's verdict for this
/// machine and scene size. Runs in the foreground: the window does not respond until it is done (both devices trace
/// samples + 1 samples per pixel), which also keeps the UI from drawing on the GPU meanwhile.
/// </summary>
[Operator("render.benchmark", "Render Benchmark", Description = "Time the path tracer on CPU and GPU on the current shot (render settings' resolution): seconds and Mrays/s per device, and which one Auto uses. The window waits until it is done.", Icon = "render", Flags = OpFlags.None)]
public sealed class RenderBenchmarkOp : Operator
{
    [Prop("Samples", Min = 1, Max = 4096, Description = "Timed samples per pixel on each device (after an untimed warm-up).")] public int Samples { get; set; } = 16;

    public override OpStatus Execute(OpContext ctx)
    {
        // StopPreviewRender returns a reason when it cannot stop (an animation is rendering); then the benchmark
        // would compete for the machine, so it is refused.
        var host = ctx.Ui as IAnimationRenderHost;
        if (host?.StopPreviewRender() is { } busy) return Fail(ctx, busy);
        var setup = ctx.Doc.Render;
        var settings = RenderService.Settings(setup);
        RenderScene scene;
        try { scene = RenderService.ViewScene(ctx.Session, host?.AnimationViewCamera(setup.Width / (double)setup.Height)); }
        catch (Exception e) when (e is Kernel.KernelException or InvalidOperationException) { return Fail(ctx, "Benchmark: " + e.Message); }
        if (scene.Instances.Count == 0) return Fail(ctx, "Nothing visible to render.");
        Console.WriteLine($"Render benchmark: {settings.Width}×{settings.Height}, {Samples} spp on CPU, then GPU…");
        var result = RenderBenchmark.Run(scene, settings, Samples);
        var text = result.Summary();
        Console.WriteLine(text);
        // Journaled so the console prints it (Info reports alone are not), and on the status line.
        ctx.Session.Journal.Add(new JournalEntry { Time = DateTime.Now, Operator = "report", Label = "Info", Status = "Info", Message = text });
        ctx.Report(ReportLevel.Info, result.StatusLine());
        return OpStatus.Finished;
    }
}
