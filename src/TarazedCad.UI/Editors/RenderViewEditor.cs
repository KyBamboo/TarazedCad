using System.Diagnostics;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Imaging;
using TarazedCad.Rendering;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// Render workspace canvas: the model in the photo-box studio, path traced progressively in the
/// background (Fusion's in-canvas render). The camera is taken from the 3D viewport.
/// </summary>
/// <remarks>
/// Threads: the path tracer runs on a thread-pool task and calls back after every pass with the image so far
/// (linear light, floating point). The callback tone-maps it to sRGB bytes and leaves them in <c>_pending</c> under
/// <c>_gate</c>; the UI thread picks them up in <see cref="Draw"/> and uploads them to the GPU texture, because only
/// the UI thread may make OpenGL calls. A newer pass simply overwrites an image the UI has not shown yet.
/// </remarks>
public sealed partial class RenderViewEditor : Editor
{
    private CancellationTokenSource? _cts;
    private Task? _task;
    /// <summary>Lock for the fields shared with the render threads (_pending and its size, progress, last image).</summary>
    private readonly object _gate = new();
    private byte[]? _pending; private int _pw, _ph;
    private int _texture; private int _tw, _th;
    private Image? _lastImage;
    private RenderProgress? _progress;
    private readonly Stopwatch _clock = new();
    /// <summary>The shown image no longer matches the design or settings: the canvas offers Render instead of it.</summary>
    private bool _dirty = true;
    /// <summary><see cref="SceneKey"/> of the settings the current image was rendered with.</summary>
    private string? _sceneKey;

    public RenderViewEditor(Workbench wb) : base(wb) { }
    public override SpaceType Type => SpaceType.RenderView;
    public override string Title => "Render";
    public override string Icon => "render";

    public bool IsRendering => _task is { IsCompleted: false } || IsAnimating || _job != null;
    /// <summary>A render on other threads is running: the host draws frame after frame to show its passes. (A render in slices asks for a frame when it has something to show.)</summary>
    public bool NeedsFrames => _task is { IsCompleted: false } || IsAnimating;
    public bool HasImage => _lastImage != null;
    public Image? LastImage => _lastImage;
    public string StatusText => IsAnimating || _animShown ? AnimationStatus : _slicedStatus != null ? _slicedStatus : _progress is { } p
        ? $"{(IsRendering ? "Rendering" : "Done")} · {p.Device} · pass {p.Pass}/{p.TotalPasses} · {p.SecondsElapsed:F1}s · {p.RaysPerSecond / 1e6:F2} Mrays/s"
        : IsRendering ? "Preparing scene…" : Core.Registry.PlatformLimits.WhyNot("render.start") ?? "Renderer idle — press Render";

    public void MarkDirty() => _dirty = true;

    /// <summary>Everything in the render setup except the display transform (exposure, tone mapping).</summary>
    private static string SceneKey(Core.Data.RenderSetup r) =>
        $"{r.Environment}|{r.Width}x{r.Height}|{r.Samples}|{r.MaxBounces}|{r.Denoise}|{r.TransparentBackground}|{r.EnvironmentRotation}|{r.FloorReflectivity}|{r.FloorGap}|{r.SceneLights}|{r.SceneLightScale}|{r.DepthOfField}|{r.Aperture}" +
        $"|{r.Style}|{System.Text.Json.JsonSerializer.Serialize(r.StyleOptions())}|{r.LightAngle}|{r.LightHeight}|{r.Device}";

    /// <summary>Exposure and tone curve the image is shown with (illustrated styles: none).</summary>
    private static (double Exposure, ToneMapping Tone) Display(Core.Data.RenderSetup r)
    {
        var st = RenderService.Settings(r);
        return (st.Exposure, st.ToneMapping);
    }

    /// <summary>
    /// Called after the render settings change: a new exposure or tone mapping re-tones the finished (or running) image in
    /// place — the radiance doesn't change — while any other change means the image no longer matches and must be redone.
    /// </summary>
    public void SettingsChanged()
    {
        var setup = Wb.Session.Doc.Render;
        if (_lastImage is { } img && _sceneKey == SceneKey(setup))
        {
            var (exposure, tone) = Display(setup);
            var bytes = img.ToSrgb8((float)exposure, tone);
            lock (_gate) { _pending = bytes; _pw = img.Width; _ph = img.Height; }
            _display = (exposure, tone);
            Wb.RequestRedraw();
            return;
        }
        MarkDirty();
    }

    /// <summary>Display transform the render thread applies to each pass (read by it, set by the UI thread).</summary>
    private (double Exposure, ToneMapping Tone) _display;
    /// <summary>Time (Ui.In.Time, seconds) at which a light change restarts the render; null = none pending.</summary>
    private double? _restartAt;

    /// <summary>
    /// The light moved: the image no longer matches. When a render is showing or running, render again shortly after
    /// the changes stop (dragging the light ball restarts once it pauses), so the light can be judged in the image.
    /// </summary>
    public void LightChanged()
    {
        MarkDirty();
        if (_lastImage != null || IsRendering)
        {
            _restartAt = Ui.In.Time + 0.25;
            Wb.RequestRedraw();
        }
    }

    public void Start(bool final)
    {
        // (Where the path tracer cannot run at all — a browser page — nothing is started and the reason is said.)
        if (Core.Registry.PlatformLimits.WhyNot("render.start") is { } whyNot) { Wb.Session.Report(ReportLevel.Warning, whyNot); return; }
        if (IsAnimating) { Wb.Session.Report(ReportLevel.Warning, "An animation is rendering; cancel it first."); return; }
        Stop();
        _animShown = false;
        var s = Wb.Session;
        var setup = s.Doc.Render;
        var settings = RenderService.Settings(setup);
        // The scene (visible bodies with their materials, and the viewport camera fitted to the output aspect) is built
        // here on the UI thread; the render thread works only from it, not from the live document.
        var aspect = settings.Width / (double)settings.Height;
        RenderScene scene;
        try { scene = RenderService.ViewScene(s, Wb.View3D?.RenderCamera(aspect)); }
        catch (Exception e) when (e is Kernel.KernelException or InvalidOperationException) { s.Report(ReportLevel.Error, "Render: " + e.Message); return; }
        if (scene.Instances.Count == 0) { s.Report(ReportLevel.Warning, "Nothing visible to render."); return; }
        // Where there is one thread (a browser page) the render is worked in slices between the frames.
        if (Core.Registry.PlatformLimits.OneThread)
        {
            _progress = null; _clock.Restart(); _dirty = false; _sceneKey = SceneKey(setup); _display = Display(setup);
            StartSliced(scene, settings, $"{settings.Width}x{settings.Height}|{settings.SamplesPerPixel}|{setup.Style}");
            return;
        }
        _slicedStatus = null; _slicedPicture = false;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _progress = null;
        _clock.Restart();
        _dirty = false;
        _sceneKey = SceneKey(setup);
        _display = Display(setup);
        _task = Task.Run(() =>
        {
            using var tracer = new PathTracer(scene, settings);
            tracer.RenderProgressive((img, prog) =>
            {
                var (exposure, tone) = _display; // follows display changes made while rendering
                var bytes = img.ToSrgb8((float)exposure, tone);
                lock (_gate) { _pending = bytes; _pw = img.Width; _ph = img.Height; _progress = prog; _lastImage = img; }
                Wb.RequestRedraw();
            }, ct);
        }, ct);
    }

    public void Stop()
    {
        StopSliced();
        CancelAnimation();
        // Ask the tracer to stop and wait up to 2 s for it, so a new render does not run alongside the old one.
        _cts?.Cancel();
        try { _task?.Wait(2000); } catch (AggregateException) { }
        _cts = null;
    }

    public override void Draw(Rect r)
    {
        // Live viewport underneath (camera navigation sets up the shot).
        Wb.View3D?.Draw(r);
        PollAnimation();
        if (_restartAt is { } at)
        {
            if (IsAnimating) _restartAt = null;
            else if (Ui.In.Time >= at) { _restartAt = null; Start(final: true); }
            else Wb.RequestRedraw();
        }
        // Upload the newest finished pass, if any (UI thread only: OpenGL).
        lock (_gate)
        {
            if (_pending != null)
            {
                _texture = P.UpdateTexture(_texture, _pending, _pw, _ph);
                _tw = _pw; _th = _ph; _pending = null;
            }
        }
        if (_texture != 0 && !_dirty)
        {
            // Letterbox the render into the canvas.
            var scale = Math.Min(r.W / _tw, r.H / _th);
            var w = _tw * scale; var h = _th * scale;
            var ir = new Rect(r.CenterX - w / 2, r.CenterY - h / 2, w, h);
            P.FillRect(r, Col.Black.WithAlpha(0.35f));
            P.Shadow(ir, 2, 14, T.Shadow);
            P.Image(_texture, ir, 0, 0, 1, 1, Col.White);
            if (IsRendering && _job == null && _progress is { } pr)
            {
                var bar = new Rect(ir.X, ir.Bottom + 4, ir.W * pr.Pass / Math.Max(1, pr.TotalPasses), 3);
                P.FillRect(bar, T.Accent);
            }
            P.TextIn(StatusText, new Rect(ir.X, ir.Y - 22, ir.W, 20), Col.White, HAlign.Left, FontSize.Small);
            DrawAnimationOverlay(r, ir);
            DrawSlicedOverlay(ir);
        }
        else
        {
            // Above the navigation bar, and above the animation player bar when that is showing.
            var cta = new Rect(r.CenterX - 120, r.Bottom - (Wb.View3D?.AnimationBarVisible == true ? 160 : 116), 240, 40);
            var style = Wb.Session.Doc.Render.Style;
            var label = style == RenderStyle.Realistic ? "Render (photo box)" : $"Render ({style})";
            if (Core.Registry.PlatformLimits.WhyNot("render.start") is { } whyNot)
            {
                // Where the path tracer cannot run (a browser page): the reason, in the button's place.
                var note = new Rect(r.CenterX - 230, cta.Bottom - 64, 460, 64);
                P.FillRoundRect(note, 6, T.Panel);
                P.TextWrapped(whyNot, note.Inset(10, 6), T.TextDim, FontSize.Small);
            }
            else if (Ui.Button(cta, IsRendering ? "Rendering…" : label, "render", ButtonStyle.Primary, !IsRendering, style.Describe()))
                Start(final: true);
        }
        DrawSlicedQuestion(r);
    }

    public void SaveImage(string path)
    {
        var img = _lastImage ?? throw new InvalidOperationException("Nothing rendered yet.");
        var (exposure, tone) = Display(Wb.Session.Doc.Render);
        img.SavePng(path, (float)exposure, tone);
    }
}

// The render operators live in the UI assembly because they drive this editor; Flags = None means no undo step and
// no journal line for starting a render.
[Operator("render.start", "Render", Description = "Path trace the current view in the photo-box studio.", Icon = "render", Flags = OpFlags.None, Shortcut = "F12")]
public sealed class RenderStartOp : Operator
{
    public override OpStatus Execute(OpContext ctx)
    {
        var wb = Workbench.Current;
        if (wb == null) return Fail(ctx, "Rendering needs the interactive UI; use the render script command instead.");
        wb.Workspace = Workspace.Render;
        wb.RenderView.Start(final: true);
        return OpStatus.Finished;
    }
}

[Operator("render.save_image", "Save Image", Description = "Save the last render as PNG.", Icon = "save", Flags = OpFlags.Register)]
public sealed class RenderSaveOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";

    public override bool Poll(OpContext ctx) { PollMessage = "Render first."; return Workbench.Current?.RenderView.HasImage == true; }

    // Interactive call (menu, button): ask for the file first, then do what a script call does with a given path.
    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            var p = ctx.Ui?.PickFile("Save Render", true, new[] { ("PNG image", "*.png") }, ctx.Doc.Name + ".png");
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (string.IsNullOrEmpty(FilePath)) return Fail(ctx, "No file path.");
        if (!FilePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) FilePath += ".png";
        Workbench.Current!.RenderView.SaveImage(FilePath);
        ctx.Report(ReportLevel.Info, $"Saved {Path.GetFileName(FilePath)}");
        return OpStatus.Finished;
    }
}
