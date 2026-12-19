using System.Globalization;
using TarazedCad.Core.Data;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Core.Rna;
using TarazedCad.Imaging;
using TarazedCad.Imaging.Video;
using TarazedCad.Rendering;

namespace TarazedCad.Core.Ops;

/// <summary>An animation ready to render: the prepared plan and where its frames go.</summary>
public sealed record AnimationJob(AnimationPlan Plan, string Path, FrameWriterOptions Writer);

/// <summary>
/// Implemented by an interactive host (the UI) that renders animations in the background with progress and cancel.
/// Without one (scripts, --exec in batch runs, tests) render.animation renders synchronously.
/// </summary>
public interface IAnimationRenderHost
{
    /// <summary>The 3D view's camera for an output aspect ratio (orbits start from it); null without a view.</summary>
    RenderCamera? AnimationViewCamera(double aspect);
    /// <summary>Starts rendering <paramref name="job"/> in the background; returns an error message, or null.</summary>
    string? StartAnimation(AnimationJob job);
    /// <summary>
    /// Stops the in-canvas render so a benchmark has the machine to itself; returns why it cannot (an animation is
    /// rendering), or null.
    /// </summary>
    string? StopPreviewRender() => null;
}

[Operator("render.animation", "Render Animation", Description = "Render a turntable, exploded-view, joint-motion or glTF animation to .avi (Motion-JPEG), .gif or a numbered .png/.jpg sequence. Unset values come from the design's animation settings.", Icon = "render", Flags = OpFlags.Register)]
public sealed class RenderAnimationOp : Operator
{
    [Prop("Kind", Description = "turntable, explode, joint, gltf or explode+turntable; empty = the animation settings'.")] public string Kind { get; set; } = "";
    [Prop("Frames", Description = "Frames to render; 0 = automatic (glTF: the clip's length, otherwise about 4 s).")] public int? Frames { get; set; }
    [Prop("Frame Rate")] public double? Fps { get; set; }
    [Prop("File Path", Subtype = PropSubtype.FilePath, Description = "spin.avi, preview.gif, frames/%04d.png (or frames/####.jpg).")] public string FilePath { get; set; } = "";
    [Prop("Width")] public int? Width { get; set; }
    [Prop("Height")] public int? Height { get; set; }
    [Prop("Samples")] public int? Samples { get; set; }
    [Prop("Quality", Description = "JPEG quality 1–100 (AVI, JPEG sequences).")] public int? Quality { get; set; }
    [Prop("Elevation", Description = "Camera elevation in degrees: frames the model automatically from this height (otherwise the 3D view's camera, or isometric).")] public double? Elevation { get; set; }
    [Prop("Degrees", Description = "Turntable turn in degrees; ±360 loops. Positive = the model turns counter-clockwise seen from above.")] public double? Degrees { get; set; }
    [Prop("Source", Description = "Joint name, or glTF animation (name, number or 'import:animation').")] public string? Source { get; set; }
    [Prop("Hold", Description = "Frames held at the end of an explode or joint motion.")] public int? Hold { get; set; }
    [Prop("Return", Description = "Play the motion back to the start so the video loops.")] public bool? Return { get; set; }
    [Prop("Ease", Description = "Smooth start and stop of explode and joint motion.")] public bool? Ease { get; set; }
    [Prop("View", Description = "Start direction of an automatically framed camera: iso, left-iso, front, back, left, right, top or x,y,z; empty = the 3D view's camera.")] public string View { get; set; } = "";
    [Prop("Fixed Environment", Description = "Keep the studio still while the camera orbits (default: backdrop and lights turn with the camera, the model spins).")] public bool? FixedEnvironment { get; set; }
    [Prop("Subsampling", Description = "JPEG chroma: 420 (default) or 444.")] public string Subsampling { get; set; } = "";
    [Prop("Background", Description = "In the interactive app: render in the background with progress (default). False blocks until done.")] public bool? Background { get; set; }

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            var setup = ctx.Doc.Animation;
            var ext = AnimationSetup.Extension(setup.Format);
            var label = setup.Format switch
            {
                AnimationFormat.Gif => "Animated GIF", AnimationFormat.PngSequence => "PNG sequence (numbered files)",
                AnimationFormat.JpegSequence => "JPEG sequence (numbered files)", _ => "AVI video (Motion-JPEG)",
            };
            // Image sequences get a printf-style frame-number placeholder (%04d → 0001, 0002, ...) in the default name.
            var name = ctx.Doc.Name + "_" + setup.Kind.ToString().ToLowerInvariant() + (setup.Format is AnimationFormat.PngSequence or AnimationFormat.JpegSequence ? "_%04d" : "") + ext;
            var p = ctx.Ui?.PickFile("Render Animation", true, new[] { (label, "*" + ext) }, name);
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (string.IsNullOrWhiteSpace(FilePath)) return Fail(ctx, "No file path (spin.avi, preview.gif or frames/%04d.png).");
        if (FrameWriters.Unsupported(FilePath) is { } why) return Fail(ctx, why);
        var setup = ctx.Doc.Animation;
        AnimationKind kind;
        try { kind = Kind.Length > 0 ? AnimationOptions.ParseKind(Kind) : setup.Kind; }
        catch (FormatException e) { return Fail(ctx, e.Message); }
        var host = ctx.Ui as IAnimationRenderHost;
        int width = Width ?? setup.Width, height = Height ?? setup.Height;
        if (width < 1 || height < 1 || width > 16384 || height > 16384) return Fail(ctx, "Width and height must be 1–16384 pixels.");
        Mathematics.Vec3d? viewDir;
        try { viewDir = AnimationOptions.ViewDirectionFor(View); }
        catch (FormatException e) { return Fail(ctx, e.Message); }
        // Each unset (null) argument falls back to the design's animation settings. The 3D view's camera is used
        // only when no view direction was asked for and the settings say View; headless runs have no view.
        var viewCamera = viewDir == null && setup.Camera == AnimationCamera.View ? host?.AnimationViewCamera(width / (double)height) : null;
        var o = AnimationOptions.From(setup, viewCamera) with
        {
            Kind = kind, Width = width, Height = height,
            // A different kind than the settings' gets automatic length (0) rather than a frame count meant for
            // the other kind of animation.
            Frames = Frames ?? (Kind.Length > 0 && kind != setup.Kind ? 0 : setup.Frames),
            Fps = Fps ?? setup.Fps, Samples = Samples ?? setup.Samples,
            TurnDegrees = Degrees ?? Mathematics.MathX.Deg(setup.Turn),
            Source = Source ?? setup.Source, Hold = Hold ?? setup.Hold, Return = Return ?? setup.Return, Ease = Ease ?? setup.Ease,
            StudioFollowsCamera = FixedEnvironment is { } fe ? !fe : setup.StudioFollowsCamera,
            ViewDirection = viewDir,
        };
        if (Elevation is { } el) o = o with { ElevationDegrees = el };
        if (viewDir != null && o.ElevationDegrees == null) o = o with { ViewCamera = null };
        // !(x > 0) also rejects NaN.
        if (!(o.Fps > 0)) return Fail(ctx, "The frame rate must be positive.");
        // JPEG chroma subsampling: 4:2:0 stores colour at half resolution both ways (what video players expect),
        // 4:2:2 halves it horizontally only, 4:4:4 keeps full colour resolution.
        JpegSubsampling? chroma = Subsampling.Trim() switch
        {
            "444" or "4:4:4" => JpegSubsampling.Yuv444, "422" or "4:2:2" => JpegSubsampling.Yuv422, "420" or "4:2:0" => JpegSubsampling.Yuv420,
            "" => setup.FullChroma ? JpegSubsampling.Yuv444 : JpegSubsampling.Yuv420,
            _ => null,
        };
        if (chroma == null) return Fail(ctx, $"Unknown subsampling '{Subsampling}' (420, 422 or 444).");
        var writer = new FrameWriterOptions { Quality = Math.Clamp(Quality ?? setup.Quality, 1, 100), Subsampling = chroma.Value };
        AnimationPlan plan;
        try { plan = AnimationPlan.Create(ctx.Session, o); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or Kernel.KernelException) { return Fail(ctx, "Animation: " + e.Message); }

        // In the app the host renders in the background and the command finishes at once; scripts (no host) or
        // background=False render here and block until the file is written.
        var job = new AnimationJob(plan, FilePath, writer);
        if (host != null && Background != false)
        {
            var err = host.StartAnimation(job);
            if (err != null) return Fail(ctx, err);
            ctx.Report(ReportLevel.Info, $"Rendering {plan.FrameCount} frames ({plan.DurationSeconds.ToString("0.##", CultureInfo.InvariantCulture)} s) to {Path.GetFileName(FilePath)} in the background…");
            return OpStatus.Finished;
        }
        AnimationResult result;
        try { result = AnimationExport.Render(plan, FilePath, writer); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return Fail(ctx, "Animation: " + e.Message); }
        ctx.Report(result.Cancelled ? ReportLevel.Warning : ReportLevel.Info, result.Summary());
        return result.Cancelled ? OpStatus.Cancelled : OpStatus.Finished;
    }
}

[Operator("render.animation_setup", "Animation Settings", Description = "Change the design's animation settings (the Animation panel; defaults of render.animation) from scripts.", Icon = "motion")]
public sealed class RenderAnimationSetupOp : Operator
{
    [Prop("Kind", Description = "turntable, explode, joint, gltf or explode+turntable.")] public string? Kind { get; set; }
    [Prop("Frames")] public int? Frames { get; set; }
    [Prop("Frame Rate")] public double? Fps { get; set; }
    [Prop("Degrees", Description = "Turntable turn in degrees.")] public double? Degrees { get; set; }
    [Prop("Camera", Description = "View (the 3D view's camera) or Fit (framed automatically at Elevation).")] public AnimationCamera? Camera { get; set; }
    [Prop("Elevation", Description = "Degrees (Fit camera).")] public double? Elevation { get; set; }
    [Prop("Studio Turns with Camera")] public bool? StudioFollowsCamera { get; set; }
    [Prop("Source")] public string? Source { get; set; }
    [Prop("Ease")] public bool? Ease { get; set; }
    [Prop("Hold")] public int? Hold { get; set; }
    [Prop("Return")] public bool? Return { get; set; }
    [Prop("Format")] public AnimationFormat? Format { get; set; }
    [Prop("Width")] public int? Width { get; set; }
    [Prop("Height")] public int? Height { get; set; }
    [Prop("Samples")] public int? Samples { get; set; }
    [Prop("Quality")] public int? Quality { get; set; }
    [Prop("Full Colour (4:4:4)")] public bool? FullChroma { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var a = ctx.Doc.Animation;
        if (Kind != null)
        {
            try { a.Kind = AnimationOptions.ParseKind(Kind); }
            catch (FormatException ex) { return Fail(ctx, ex.Message); }
        }
        // Script arguments are in degrees; the settings store radians. ±6480° (18 turns) matches the ±36π limit on
        // AnimationSetup.Turn, and the other clamps match its [Prop] limits.
        if (Frames is { } f) a.Frames = Math.Clamp(f, 0, 100000);
        if (Fps is { } fps) { if (!(fps > 0)) return Fail(ctx, "The frame rate must be positive."); a.Fps = Math.Min(fps, 240); }
        if (Degrees is { } d) a.Turn = Mathematics.MathX.Rad(Math.Clamp(d, -6480, 6480));
        if (Camera is { } c) a.Camera = c;
        if (Elevation is { } e) a.Elevation = Mathematics.MathX.Rad(Math.Clamp(e, -90, 90));
        if (StudioFollowsCamera is { } sf) a.StudioFollowsCamera = sf;
        if (Source != null) a.Source = Source;
        if (Ease is { } ease) a.Ease = ease;
        if (Hold is { } h) a.Hold = Math.Clamp(h, 0, 100000);
        if (Return is { } r) a.Return = r;
        if (Format is { } fm) a.Format = fm;
        if (Width is { } w) a.Width = Math.Clamp(w, 16, 8192);
        if (Height is { } ht) a.Height = Math.Clamp(ht, 16, 8192);
        if (Samples is { } sp) a.Samples = Math.Clamp(sp, 1, 100000);
        if (Quality is { } q) a.Quality = Math.Clamp(q, 1, 100);
        if (FullChroma is { } fc) a.FullChroma = fc;
        return OpStatus.Finished;
    }

    public override string UndoLabel => "Animation Settings";
}
