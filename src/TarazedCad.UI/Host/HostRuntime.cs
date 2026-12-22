using System.Diagnostics;
using TarazedCad.Core.Session;
using TarazedCad.Platform;
using TarazedCad.Platform.Dialogs;
using TarazedCad.Platform.Graphics;
using TarazedCad.Platform.OpenGL;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

namespace TarazedCad.UI.Host;

/// <summary>
/// The running application: window, GL painter, toolkit, 3D viewport and workbench, plus the frame loop.
/// <para>
/// Frame loop: each iteration waits for OS events (or polls when a redraw is pending), turns them into a
/// <see cref="UiInput"/> snapshot, and renders when there was input, a redraw was requested
/// (<see cref="Workbench.ConsumeRedraw"/>), an animation or progressive render is running, or a one second
/// heartbeat elapsed. A frame is: <c>View3D.PreRender</c> (offscreen 3D passes) then the 2D UI through <see cref="GlPainter"/>
/// then swap. Idle waits are 0.25 s; they shrink to ~33 ms while a render is in progress and drop to zero during camera
/// animations and when a frame itself requested another one.
/// </para>
/// </summary>
internal sealed class HostRuntime : IPlatformServices, IDisposable
{
    private readonly CadSession _session;
    private readonly AppHostOptions _options;
    private IPlatformWindow _window;
    private readonly GlPainter _painter;
    private readonly GlGpu _gpu = new();
    private readonly Ui _ui;
    private readonly View3DEditor _view3d;
    private readonly Workbench _wb;
    private readonly InputBridge _input;
    /// <summary>
    /// Platform events not applied yet; some wait for the next frame (see <see cref="InputBridge.Conflicts"/>).
    /// </summary>
    private readonly Queue<InputEvent> _pending = new();
    private readonly bool _screenshotMode;

    /// <summary>A frame is being built: refresh callbacks must not start another.</summary>
    private bool _inFrame;
    /// <summary>A native dialog is pumping window events: no frames from refresh callbacks meanwhile.</summary>
    private bool _inDialog;
    /// <summary>Cursor asked for during this frame; applied when the frame ends, then reset to the arrow.</summary>
    private UiCursor _cursor = UiCursor.Arrow;
    private string _title = "";
    private bool _closeRequested;
    /// <summary>Screenshot mode clock: advances 1/30 s per frame, so animations are deterministic.</summary>
    private double _syntheticTime;
    private int _errorCount;
    private bool _disposed;
    /// <summary>The window's open designs, one tab each. (The session the window was started with is the first.)</summary>
    private readonly Core.Session.DocumentSet _docs;
    private bool _autosaving;
    private bool _recoveryOffered;

    public HostRuntime(CadSession session, AppHostOptions options)
    {
        _session = session;
        _options = options;
        _screenshotMode = !string.IsNullOrEmpty(options.ScreenshotPath);

        // Window: sized in logical pixels; an explicit --scale grows the window so the toolkit's logical size stays the same.
        const int logicalW = 1440, logicalH = 900;
        float requested = options.Scale;
        var probe = new WindowOptions { Width = logicalW, Height = logicalH, Samples = 0, VSync = !_screenshotMode, Title = "TarazedCad", Icon = AppIcon.Images };
        _window = PlatformWindowFactory.Create(probe);
        float contentScale = _window.ContentScale;
        if (requested > 0 && MathF.Abs(requested - contentScale) > 0.01f)
        {
            // An explicit --scale: recreate the window so that it still shows logicalW x logicalH toolkit pixels.
            float factor = requested / contentScale;
            _window.Dispose();
            _window = PlatformWindowFactory.Create(new WindowOptions
            {
                Width = (int)MathF.Round(logicalW * factor), Height = (int)MathF.Round(logicalH * factor),
                Samples = 0, VSync = !_screenshotMode, Title = "TarazedCad", Icon = AppIcon.Images,
            });
        }
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_GL_DEBUG") == "1")
            GL.EnableDebugOutput(m => Console.Error.WriteLine(m));
        Console.WriteLine($"Window: {_window.BackendName}, OpenGL {GL.VersionString} on {GL.Renderer}{StartupClock.Stamp()}");
        if (!string.IsNullOrEmpty(options.KernelDescription)) Console.WriteLine($"Kernel: {options.KernelDescription}");

        _painter = GlPainter.CreateWithSystemFonts();
        Console.WriteLine($"Fonts loaded{StartupClock.Stamp()}");
        _ui = new Ui(_painter, Theme.Light);
        _input = new InputBridge(_ui.In);
        // The viewport is created before the workbench, which attaches itself to it in its constructor.
        _view3d = new View3DEditor(null, _gpu);
        _wb = new Workbench(session, _ui, this, _view3d);
        // Tabs: every further design is a session of its own on the same kernel.
        _docs = new Core.Session.DocumentSet(session, options.NewSession ?? (() => new CadSession(session.Kernel)));
        // The library: the folder chosen at an earlier start, or the default one (nothing is made on disk until the
        // user agrees or saves).
        try { _docs.Library = new Core.Session.Library(string.IsNullOrEmpty(_wb.Prefs.LibraryRoot) ? Core.Session.Library.DefaultRoot() : _wb.Prefs.LibraryRoot); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { _docs.Library = new Core.Session.Library(Core.Session.Library.DefaultRoot()); }
        _wb.UseDocuments(_docs);
        // Feature dialogs work their previews out apart from the window, so a slow one does not freeze it; a finished
        // one wakes the window at once. (Not in a screenshot run: what it shoots is the design as the script left it.)
        _wb.Wake = () => _window.PostEmptyEvent();
        _wb.BackgroundPreviews = !_screenshotMode || options.BackgroundPreviews;
        _wb.DisplayInfo = () => $"OpenGL {GL.VersionString} on {GL.Renderer} ({GL.Vendor})\n{_window.BackendName} window · display scale {Window.ContentScale * 100:F0}% · UI scale {CurrentScale() * 100:F0}%" +
                                (options.LogPath != null ? $"\nLog: {options.LogPath}" : "");
        ApplyOptions();
        _window.RefreshRequested += OnRefreshRequested;
        _wb.RequestRedraw();
    }

    private void ApplyOptions()
    {
        var themeName = _options.Theme?.Trim().ToLowerInvariant();
        if (themeName is "dark" or "light")
        {
            var t = themeName == "dark" ? Theme.Dark : Theme.Light;
            _ui.Theme = t;
            _wb.Prefs.Theme = t.Name; // in memory only: command-line choices are not persisted
        }
        else if (!string.IsNullOrEmpty(themeName)) Console.Error.WriteLine($"Unknown theme '{_options.Theme}' (use light or dark).");

        var ws = _options.Workspace?.Trim().ToLowerInvariant();
        if (ws == "design") _wb.Workspace = Workspace.Design;
        else if (ws == "render") { _wb.Workspace = Workspace.Render; _wb.RenderView.MarkDirty(); }
        else if (ws == "drawing") _wb.Workspace = Workspace.Drawing;
        // A workspace an add-on brought (--workspace "flow").
        else if (Core.Registry.UiRegistry.FindWorkspace(ws) is { } addon) _wb.OpenWorkspace(Workspace.Design, addon.Key);
        else if (!string.IsNullOrEmpty(ws)) Console.Error.WriteLine($"Unknown workspace '{_options.Workspace}' (use design, render or drawing).");

        if (_options.StartupCommands.Count > 0)
        {
            // Each line goes to the design in front when its turn comes: a line may open another tab.
            Core.Scripting.ConsoleInterpreter? console = null;
            CadSession? front = null;
            foreach (var line in _options.StartupCommands)
            {
                // (Between two lines no command is running: a tab the line before closed can be let go.)
                _docs.DisposeClosed();
                if (!ReferenceEquals(front, _wb.Session)) { front = _wb.Session; console = new Core.Scripting.ConsoleInterpreter(front); }
                var output = console!.Execute(line);
                if (!string.IsNullOrWhiteSpace(output)) Console.WriteLine(output);
            }
        }
    }

    // ---------------------------------------------------------------- IPlatformServices

    public string? GetClipboard() => Window.GetClipboard();
    public void SetClipboard(string text) => Window.SetClipboard(text);
    public void SetCursor(UiCursor cursor) => _cursor = cursor;

    public void SetTitle(string title)
    {
        if (title == _title) return;
        _title = title;
        Window.Title = title;
    }

    public void RequestClose() => _closeRequested = true;

    public string? FileDialog(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, out bool available)
    {
        string? path;
        void Idle()
        {
            // Keep the window responsive to the window manager while an external dialog process runs.
            _inDialog = true;
            try { Window.WaitEvents(0.05); }
            finally { _inDialog = false; }
        }
        path = save
            ? NativeDialogs.SaveFile(title, filters, defaultName, out available, Idle)
            : NativeDialogs.OpenFile(title, filters, out available, Idle);
        // Input that piled up while the dialog was open was meant for the dialog.
        foreach (var e in Window.DrainEvents())
            if (e.Type is not (InputEventType.MouseMove or InputEventType.MouseDown or InputEventType.MouseUp or InputEventType.Scroll
                               or InputEventType.KeyDown or InputEventType.KeyUp or InputEventType.Char))
                _pending.Enqueue(e);
        _wb.RequestRedraw();
        return path;
    }

    private IPlatformWindow Window => _window;

    // ---------------------------------------------------------------- scale

    private float CurrentScale()
    {
        if (_options.Scale > 0) return _options.Scale;
        // UI scale = the monitor's content scale × the user's UI scale preference (ignored outside 0.25–4), within
        // 0.5–6. An explicit --scale replaces both.
        float s = Window.ContentScale;
        float ui = _wb.Prefs.UiScale;
        return Math.Clamp(s * (ui > 0.25f && ui < 4f ? ui : 1f), 0.5f, 6f);
    }

    // ---------------------------------------------------------------- frame

    private double Now => _screenshotMode ? _syntheticTime : Window.Time;

    private bool RenderFrame(Func<bool>? captureIf = null)
    {
        var w = Window;
        int fbW = w.FramebufferWidth, fbH = w.FramebufferHeight;
        if (fbW <= 0 || fbH <= 0) return false;
        float scale = CurrentScale();
        // Converts window mouse coordinates (platform logical pixels) to toolkit pixels: × content scale, ÷ UI scale.
        _input.PositionScale = w.ContentScale / scale;
        // (With what was held when a button went down since the last frame: see Input.PressedMods.)
        _ui.In.Mods = InputBridge.ToMods(w.Modifiers) | _ui.In.PressedMods;
        _ui.In.Time = Now;
        _gpu.WindowWidth = fbW;
        _gpu.WindowHeight = fbH;
        _inFrame = true;
        try
        {
            // A frame: (1) the 3D viewport's offscreen passes, (2) clear the window, (3) the whole 2D UI in toolkit
            // pixels (framebuffer size ÷ scale), batched by the painter, (4) the cursor, (5) swap, or save the
            // screenshot.
            _view3d.PreRender(scale);
            _gpu.ResetState();
            GL.Disable(GL.SCISSOR_TEST);
            GL.Viewport(0, 0, fbW, fbH);
            GL.ClearColor(0.18f, 0.18f, 0.18f, 1f);
            GL.Clear(GL.COLOR_BUFFER_BIT);
            _painter.Begin(fbW, fbH, scale);
            _ui.BeginFrame();
            _wb.Frame(new Rect(0, 0, fbW / scale, fbH / scale));
            _ui.EndFrame();
            _painter.End();
            w.SetCursor(MapCursor(_cursor));
            _cursor = UiCursor.Arrow;
            // A drag that must not stop at the edge of the screen (the ViewCube, a number dragged up or down) asks
            // for the endless mouse every frame it lasts.
            // (Document Settings > Interface > Endless drag turns it off.)
            w.SetEndlessMouse(_ui.EndlessMouseWanted && _wb.Prefs.EndlessDrag);
        }
        finally { _inFrame = false; }
        if (captureIf?.Invoke() == true)
        {
            Screenshot.SavePng(_options.ScreenshotPath!, fbW, fbH);
            Console.WriteLine($"Screenshot: {Path.GetFullPath(_options.ScreenshotPath!)} ({fbW}x{fbH}, scale {scale:0.##}, {_painter.DrawCalls} draw calls)");
            return true;
        }
        w.SwapBuffers();
        return false;
    }

    private static CursorShape MapCursor(UiCursor c) => c switch
    {
        UiCursor.Hand => CursorShape.Hand,
        UiCursor.Crosshair => CursorShape.Crosshair,
        UiCursor.IBeam => CursorShape.IBeam,
        UiCursor.ResizeH => CursorShape.ResizeH,
        UiCursor.ResizeV => CursorShape.ResizeV,
        UiCursor.Move => CursorShape.ResizeAll,
        _ => CursorShape.Arrow,
    };

    /// <summary>The first frame's start-up time has been written to the log.</summary>
    private bool _firstFrameLogged;

    /// <summary>Safe wrapper for interactive frames: a bug in one frame must not take the application down.</summary>
    private bool TryRenderFrame()
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        // Reset the session's recompute timer, so a slow frame reports only its own recomputes.
        _wb.Session.TakeRecomputeTime();
        try
        {
            RenderFrame();
            if (!_screenshotMode) LogFrameTime(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            return true;
        }
        catch (Exception e) when (!_screenshotMode && e is not OutOfMemoryException)
        {
            _errorCount++;
            if (_errorCount <= 5 || _errorCount % 200 == 0) Console.Error.WriteLine($"UI frame failed ({_errorCount}): {e}");
            return false;
        }
    }

    /// <summary>Start-up time and frames that stall the UI (long recomputes, first-use loading) go to the log.</summary>
    private void LogFrameTime(double ms)
    {
        if (!_firstFrameLogged)
        {
            _firstFrameLogged = true;
            Console.WriteLine($"UI ready (first frame {ms:F0} ms){StartupClock.Stamp()}");
        }
        else if (ms > 500) Console.WriteLine($"{DateTime.Now:HH:mm:ss} slow frame: {ms:F0} ms{SlowFrameCause()}");
    }

    /// <summary>What a slow frame spent its time on, as far as the session knows: recomputes and the slowest feature, the command.</summary>
    private string SlowFrameCause()
    {
        var s = _wb.Session;
        var (rms, n) = s.TakeRecomputeTime();
        var parts = new List<string>();
        if (n > 0)
        {
            var slowest = s.Doc.Features.Take(s.Doc.ActiveCount).Where(f => !f.Suppressed).MaxBy(f => f.LastEvalMs);
            parts.Add($"recompute {rms:F0} ms" + (n > 1 ? $" ×{n}" : "") + (slowest is { LastEvalMs: > 50 } ? $", slowest {slowest.Name} {slowest.LastEvalMs:F0} ms" : ""));
        }
        if (s.ActiveEdit != null) parts.Add($"editing {s.ActiveEdit.Feature.Name}");
        else if (s.LastCall != null) parts.Add($"last command {s.LastCall.IdName}");
        return parts.Count > 0 ? $" ({string.Join("; ", parts)})" : "";
    }

    private void OnRefreshRequested()
    {
        // Raised from inside PollEvents/WaitEvents (live resize, expose). Never re-enter a frame in progress or a modal wait.
        if (_inFrame || _inDialog || _disposed) return;
        _ui.In.BeginFrame(); // drop stale button edges so a repeated frame cannot re-trigger clicks
        TryRenderFrame();
    }

    // ---------------------------------------------------------------- loops

    public int Run() => _screenshotMode ? RunScreenshot() : RunInteractive();

    private int RunScreenshot()
    {
        // Deterministic loop: no waiting for events and synthetic time. The capture happens once the requested frames
        // are done, no path-traced render is running and the camera animation has ended (at most 90 frames later).
        int frames = Math.Max(1, _options.ScreenshotFrames);
        const double step = 1.0 / 30.0;
        const int maxExtraFrames = 90;
        int extra = 0;
        var renderClock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; ; i++)
        {
            Window.PollEvents();
            _pending.Clear();
            foreach (var e in Window.DrainEvents()) _pending.Enqueue(e);
            _ui.In.BeginFrame();
            _input.PositionScale = Window.ContentScale / CurrentScale();
            while (_pending.Count > 0) _input.Apply(_pending.Dequeue(), Now);
            DispatchDrops();
            _syntheticTime += step;
            // Camera animations (view fit, named views) may need more frames than requested to reach their end state.
            int index = i;
            // A path-traced render started for the shot (--exec "ops.render.start()") is awaited, up to 10 minutes.
            bool rendering = _wb.RenderView.IsRendering && renderClock.Elapsed.TotalMinutes < 10;
            if (rendering) { Thread.Sleep(50); extra++; }
            bool captured = RenderFrame(() => !rendering && index >= frames - 1 + extra && (!_view3d.IsAnimating || index >= frames - 1 + extra + maxExtraFrames));
            if (captured) return 0;
            if (i > frames + extra + maxExtraFrames + 5) return 1; // window never became drawable
        }
    }

    private int RunInteractive()
    {
        bool lastHadInput = true;
        bool needRender = true;
        double lastRender = -10;
        while (true)
        {
            bool anim = _view3d.IsAnimating;
            bool rendering = _wb.RenderView.IsRendering;
            bool uiFlag = _ui.NeedsRedraw;
            bool flags = _wb.ConsumeRedraw();
            if (flags) needRender = true;

            // Wait for OS events: 0 (poll, do not block) when events are queued or a frame is wanted, 0.25 s when
            // idle. While a path-traced render runs the wait is at least 33 ms, so its redraw requests pace frames to
            // about 30 a second.
            double timeout;
            if (_pending.Count > 0) timeout = 0;
            else if (needRender) timeout = flags && !anim && uiFlag && !lastHadInput ? 0.05 : 0; // caret blink / tooltip delay are soft requests
            else timeout = 0.25;
            if (rendering && !anim) timeout = Math.Max(timeout, 0.033);

            if (timeout <= 0) Window.PollEvents(); else Window.WaitEvents(timeout);
            foreach (var e in Window.DrainEvents()) _pending.Enqueue(e);

            if (Window.ShouldClose || _closeRequested)
            {
                if (ConfirmClose()) break;
                needRender = true;
            }

            _ui.In.BeginFrame();
            _input.PositionScale = Window.ContentScale / CurrentScale();
            bool hadInput = false;
            double now = Now;
            while (_pending.Count > 0)
            {
                var e = _pending.Peek();
                if (_input.Conflicts(e)) break; // render the pending edge first, apply this event next frame
                _pending.Dequeue();
                if (e.Type == InputEventType.Close) continue;
                hadInput |= _input.Apply(e, now);
            }
            DispatchDrops();

            // Applying input and posted actions may have asked for a redraw.
            if (_wb.ConsumeRedraw()) needRender = true;
            double t = Window.Time;
            // At least one frame a second, so time-based UI (timers, progress) stays current without input.
            bool heartbeat = t - lastRender > 1.0;
            if (_autosaving) _docs.TickAutosave(DateTime.UtcNow, TimeSpan.FromMinutes(Math.Max(0, _wb.Prefs.AutosaveMinutes)));
            if (hadInput || needRender || heartbeat || rendering || _pending.Count > 0)
            {
                TryRenderFrame();
                if (!_recoveryOffered) { _recoveryOffered = true; OfferRecovery(); }
                lastRender = Window.Time;
                lastHadInput = hadInput;
                // Immediate-mode UI: input handled mid-frame (a tab, a menu entry, a shortcut) can change layout that
                // was already drawn this frame. One more frame settles it; otherwise the change only appears with the
                // next event or the 1 s heartbeat.
                needRender = hadInput;
            }
        }
        try { _wb.Prefs.Save(); } catch (IOException) { }
        _docs.ClearAutosaves(); // a normal exit: the user saved or chose to quit without saving
        return 0;
    }

    /// <summary>
    /// After the first frame: starts autosaving (each tab to its own slot) and brings back what a crashed TarazedCad left.
    /// </summary>
    private void OfferRecovery()
    {
        if (!string.IsNullOrEmpty(_options.KernelWarning) && !_screenshotMode) _wb.Report(Core.Ops.ReportLevel.Warning, _options.KernelWarning);
        if (_options.Welcome && !_screenshotMode) _wb.ShowWelcomeDialog();
        // Every tab autosaves to a slot of its own. What a crashed run left behind comes back without a question:
        // each design in its own tab, marked unsaved. Closing such a tab asks in the tab, as for any unsaved design.
        // Once the library's folder is chosen the autosaves live in <library>/.autosave; before that, where they always
        // did (the program's own folder). Recovery reads both places, so nothing left by an older run is missed.
        var oldDir = Core.Session.Autosave.DefaultDirectory;
        var dir = oldDir;
        if (!string.IsNullOrEmpty(_wb.Prefs.LibraryRoot) && _docs.Library is { } lib)
        {
            try { dir = lib.EnsureAutosaveDirectory(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _wb.Report(Core.Ops.ReportLevel.Warning, $"The library's folder cannot be written ({e.Message}): autosaves go to {oldDir}."); }
        }
        _docs.StartAutosave(dir, TimeSpan.FromMinutes(Math.Max(0, _wb.Prefs.AutosaveMinutes)));
        _autosaving = true;
        var (recovered, problems) = _docs.RecoverOrphans(new[] { dir, oldDir });
        // First start: the line under the tabs that says where the library will be (never in a screenshot run).
        if (!_screenshotMode && string.IsNullOrEmpty(_wb.Prefs.LibraryRoot)) _wb.AskLibraryRoot();
        foreach (var problem in problems) _wb.Report(Core.Ops.ReportLevel.Error, problem);
        if (recovered.Count > 0)
            _wb.Report(Core.Ops.ReportLevel.Info, recovered.Count == 1
                ? $"Recovered \"{recovered[0].Title}\" from the autosave of a run that closed unexpectedly. Save it to keep it."
                : $"Recovered {recovered.Count} designs from the autosaves of a run that closed unexpectedly, each in its own tab. Save them to keep them.");
        _wb.RequestRedraw();
    }

    /// <summary>
    /// Posts dropped files to the workbench: .apx designs open with wm.open, anything else is inserted (insert.file).
    /// </summary>
    private void DispatchDrops()
    {
        foreach (var path in _input.TakeDrops())
        {
            var p = path;
            _wb.Post(() =>
            {
                if (!File.Exists(p)) { _wb.Report(Core.Ops.ReportLevel.Warning, $"Not a file: {p}"); return; }
                var args = new Dictionary<string, object?> { ["file_path"] = p };
                if (string.Equals(Path.GetExtension(p), ".apx", StringComparison.OrdinalIgnoreCase)) _wb.Call("wm.open", args);
                else _wb.Call("insert.file", args);
            });
        }
    }

    /// <summary>Handles a close request. Returns true when the application should exit.</summary>
    private bool ConfirmClose()
    {
        _closeRequested = false;
        // With unsaved designs open the window stays and a bar under the tabs asks what to do with them (no dialog);
        // its answer asks to close again, and then the set agrees.
        if (_docs.RequestQuit()) return true;
        Window.ShouldClose = false;
        _wb.RequestRedraw();
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _painter.Dispose(); } catch (Exception e) when (e is GLException or InvalidOperationException) { }
        Window.Dispose();
    }
}

/// <summary>Seconds since the process started, for start-up lines in the log ("[+3.2 s]").</summary>
public static class StartupClock
{
    private static readonly DateTime? s_start = Start();

    private static DateTime? Start()
    {
        try { return System.Diagnostics.Process.GetCurrentProcess().StartTime; }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { return null; }
    }

    public static string Stamp() => s_start is { } t ? $"  [+{(DateTime.Now - t).TotalSeconds:F1} s]" : "";
}
