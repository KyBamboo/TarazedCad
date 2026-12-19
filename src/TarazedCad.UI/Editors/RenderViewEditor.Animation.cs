using System.Globalization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Ops;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Imaging;
using TarazedCad.Rendering;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// Animation side of the render view: renders an <see cref="AnimationJob"/> frame by frame on a background thread
/// (never the UI thread), shows each frame's progressive passes in the canvas, reports progress, cancels, and draws the
/// Animation panel of the Render workspace.
/// </summary>
public sealed partial class RenderViewEditor
{
    private CancellationTokenSource? _animCts;
    private Task? _animTask;
    private AnimationJob? _animJob;
    private AnimationProgress? _animProgress;
    private AnimationResult? _animFinished;   // set by the worker, picked up on the UI thread
    private string? _animError;
    private string? _animLast;                // summary of the last animation (panel)
    private bool _animShown;                  // the canvas still shows the last animation's frame

    public bool IsAnimating => _animTask is { IsCompleted: false };

    /// <summary>Starts rendering <paramref name="job"/> in the background; returns an error message or null.</summary>
    public string? StartAnimation(AnimationJob job)
    {
        if (IsAnimating) return "An animation is already rendering; cancel it first.";
        // A still render in progress gives way.
        _cts?.Cancel();
        try { _task?.Wait(2000); } catch (AggregateException) { }
        _animCts = new CancellationTokenSource();
        var ct = _animCts.Token;
        _animJob = job;
        _animProgress = new AnimationProgress(0, job.Plan.FrameCount, null, 0, null);
        _animFinished = null; _animError = null;
        _animShown = true;
        _dirty = false;
        _progress = null;
        var settings = job.Plan.Settings;
        _sceneKey = null; // the canvas shows animation frames, not the render settings' image
        _display = (settings.Exposure, settings.ToneMapping);
        // Same hand-off as a still render: each pass of each frame lands in _pending for the canvas. The result or the
        // error is left under the lock for PollAnimation on the UI thread, which reports it.
        _animTask = Task.Run(() =>
        {
            try
            {
                var result = AnimationExport.Render(job.Plan, job.Path, job.Writer, ct,
                    p => { _animProgress = p; Wb.RequestRedraw(); },
                    (frame, img, prog) =>
                    {
                        var bytes = img.ToSrgb8(settings.Exposure, settings.ToneMapping);
                        lock (_gate) { _pending = bytes; _pw = img.Width; _ph = img.Height; _progress = prog; _lastImage = img; }
                        Wb.RequestRedraw();
                    });
                lock (_gate) _animFinished = result;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                lock (_gate) _animError = "Animation: " + e.Message;
            }
            Wb.RequestRedraw();
        });
        Wb.RequestRedraw();
        return null;
    }

    /// <summary>Stops the animation after the current pass; the file keeps the frames rendered so far.</summary>
    public void CancelAnimation() => _animCts?.Cancel();

    /// <summary>UI thread: reports a finished animation.</summary>
    private void PollAnimation()
    {
        AnimationResult? done; string? error;
        lock (_gate) { done = _animFinished; error = _animError; _animFinished = null; _animError = null; }
        if (done != null)
        {
            _animLast = done.Summary();
            Wb.Session.Report(done.Cancelled ? Core.Ops.ReportLevel.Warning : Core.Ops.ReportLevel.Info, _animLast);
        }
        if (error != null) { _animLast = error; Wb.Session.Report(Core.Ops.ReportLevel.Error, error); }
    }

    private string AnimationStatus
    {
        get
        {
            var p = _animProgress;
            if (!IsAnimating && _animLast != null) return _animLast;
            if (p == null || _animJob == null) return "Preparing animation…";
            var sb = $"Animation · frame {Math.Min(p.Frame + 1, p.FrameCount)}/{p.FrameCount}";
            if (p.Pass is { } pass) sb += $" · {pass.Device} · pass {pass.Pass}/{pass.TotalPasses}";
            sb += $" · {Duration(p.SecondsElapsed)}";
            if (p.SecondsRemaining is { } left) sb += $" · ~{Duration(left)} left";
            return sb;
        }
    }

    /// <summary>Seconds as "42s", "3m 05s" or "1h 07m".</summary>
    private static string Duration(double s) => s < 60 ? $"{s:0}s" : s < 3600 ? $"{(int)(s / 60)}m {(int)(s % 60):00}s" : $"{(int)(s / 3600)}h {(int)(s % 3600 / 60):00}m";

    /// <summary>Progress bar and Cancel button over the canvas while an animation renders.</summary>
    private void DrawAnimationOverlay(Rect r, Rect image)
    {
        if (!IsAnimating || _animProgress is not { } p) return;
        // Overall progress: finished frames plus the fraction of passes done in the current frame, over all frames.
        double frac = (p.Frame + (p.Pass is { } pass ? pass.Pass / (double)Math.Max(1, pass.TotalPasses) : 0)) / Math.Max(1, p.FrameCount);
        var track = new Rect(image.X, image.Bottom + 4, image.W, 3);
        P.FillRect(track, Col.White.WithAlpha(0.25f));
        P.FillRect(new Rect(track.X, track.Y, (float)(track.W * Math.Clamp(frac, 0, 1)), 3), T.Accent);
        // Above the viewport underneath (the ViewCube sits in that corner): claim the input like a floating bar.
        var cancel = new Rect(image.Right - 90, image.Y - 24, 90, 22);
        var prev = Ui.Layer; Ui.Layer = 50;
        Ui.Block(cancel, 50);
        if (Ui.Button(cancel, "Cancel", "close", ButtonStyle.Normal, true, "Stop after this pass; the file keeps the frames rendered so far", idOverride: "anim:cancel"))
            CancelAnimation();
        Ui.Layer = prev;
    }

    /// <summary>The Animation panel (Render workspace, right dock): settings, length, Render Animation / Cancel.</summary>
    public void DrawAnimationPanel(Layout l)
    {
        var s = Wb.Session;
        if (!l.Panel("animation", "Animation", true, "motion")) return;
        var a = s.Doc.Animation;
        if (Wb.Props.DrawAll(l, a, "anim")) s.Commit("Animation settings");
        string length = a.Frames > 0
            ? $"{(a.Frames / a.Fps).ToString("0.##", CultureInfo.InvariantCulture)} s · {a.Frames} frames at {a.Fps.ToString("0.###", CultureInfo.InvariantCulture)} fps"
            : a.Kind == AnimationKind.Gltf ? "Length of the glTF clip" : "About 4 s (automatic)";
        l.Label(length, T.TextDim, FontSize.Small);
        var row = l.Row(30);
        if (IsAnimating)
        {
            var halves = Layout.Split(row, 6, 2, 1);
            P.TextIn(AnimationStatus, halves[0], T.TextDim, HAlign.Left, FontSize.Small);
            if (Ui.Button(halves[1], "Cancel", "close", ButtonStyle.Normal, true, "Stop after this pass; the file keeps the frames rendered so far", idOverride: "anim:panel:cancel"))
                CancelAnimation();
        }
        else if (Ui.Button(row, "Render Animation…", "render", ButtonStyle.Primary, Core.Registry.PlatformLimits.WhyNot("render.animation") == null,
                     Core.Registry.PlatformLimits.WhyNot("render.animation") ?? "Choose a file and render every frame in the background", idOverride: "anim:render"))
            Wb.Call("render.animation", invoke: true);
        if (_animLast != null && !IsAnimating) l.Wrapped(_animLast);
        l.Wrapped(a.Format == AnimationFormat.Avi
            ? "AVI (Motion-JPEG) plays in VLC and Windows and imports into video editors; export MP4 from the editor."
            : a.Format == AnimationFormat.Gif ? "GIF: 256 colours per frame, for quick previews." : "Numbered files (e.g. name_0000.png) for editors and compositing.");
    }
}
