using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Session;
using TarazedCad.Platform;
using TarazedCad.Platform.Text;
using TarazedCad.Text;
using TarazedCad.UI.Host;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

namespace TarazedCad.Web;

/// <summary>
/// TarazedCad's user interface in the browser: the desktop's own Workbench (panels, toolbars, browser, timeline,
/// menus, the 3D viewport inside it) drawn in a Web Worker onto the page's canvas, and driven by the page's
/// mouse and keyboard. Everything here runs on the worker's one thread; the page is never held up by it.
/// </summary>
/// <remarks>
/// This is the browser's counterpart of the desktop's HostRuntime, and deliberately the same in what it does
/// each frame: input through <see cref="InputBridge"/>, the viewport's own passes, the whole 2D interface through
/// the desktop's painter. What differs is underneath: the painter and the viewport draw through WebGL2
/// (<see cref="WebPaintDevice"/>, <see cref="WebGlGpu"/>), the fonts come with the page, there is no window and
/// no loop: the worker calls <see cref="Frame"/> when the browser is ready for a frame and something has changed.
/// </remarks>
public static partial class WebHost
{
    private static CadSession? _session;
    private static WebGlGpu? _gpu;
    private static WebPaintDevice? _device;
    private static GlPainter? _painter;
    private static Ui? _ui;
    private static InputBridge? _input;
    private static View3DEditor? _view3d;
    private static Workbench? _wb;
    private static Services? _services;
    private static readonly Queue<InputEvent> Pending = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    /// <summary>The canvas in device pixels, and device pixels per CSS pixel.</summary>
    private static int _width = 1, _height = 1;
    private static float _pixelRatio = 1;
    /// <summary>The modifier keys as the last event from the page had them.</summary>
    private static KeyModifiers _mods;
    private static UiCursor _cursorShown = UiCursor.Arrow;
    /// <summary>The last frame: milliseconds in .NET, painter batches, texture uploads.</summary>
    private static double _frameMs;
    private static int _framesDrawn;
    private static int _frameDraws, _frameUploads;

    /// <summary>Greets the page, to show the runtime is up in the worker.</summary>
    [JSExport]
    internal static string Hello() => $".NET {Environment.Version} ({System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier})";

    /// <summary>
    /// Runs a sample script (one of those built into this assembly: "rocket", "fillets") on the Tarazed kernel
    /// alone and keeps the design. Returns a line about what was built, or throws with the script's errors.
    /// </summary>
    [JSExport]
    internal static string Build(string sample)
    {
        var clock = Stopwatch.StartNew();
        // The samples first: loading the add-ons registers their commands, which makes the menus, and File > Open
        // Sample lists what is in the samples folder at that moment (it was empty, and the list with it, until v192).
        PutSamples();
        Addons();
        string file = Path.Combine(SamplesRoot, sample + ".apxs");
        if (!File.Exists(file)) throw new ArgumentException($"There is no sample called \"{sample}\".");
        string script = File.ReadAllText(file);
        _session?.Dispose();
        // A page carries one exact kernel: "auto" is the Tarazed kernel alone.
        _session = new CadSession(KernelFactory.Create(KernelChoice.Auto, out _));
        string said = new ConsoleInterpreter(_session).ExecuteScript(script);
        var errors = said.Split('\n').Where(l => l.StartsWith("Error", StringComparison.Ordinal)).ToList();
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("; ", errors));
        var result = _session.Result ?? _session.Recompute();
        int failed = result.Statuses.Count(s => s.Health == Core.Features.FeatureHealth.Error);
        int bodies = _session.State.Bodies.Count();
        // The sample is given a file of its own in the page's folders, as if it had been opened from one: it is a
        // saved design then, and opening another does not first ask whether to discard "unsaved changes" nobody made.
        Directory.CreateDirectory(FilesRoot);
        _session.Save(Path.Combine(FilesRoot, sample + ".apx"));
        return $"{sample}: {_session.Doc.Features.Count} features ({failed} failed), {bodies} bodies, {clock.Elapsed.TotalSeconds:F2} s on the Tarazed kernel alone";
    }

    /// <summary>
    /// Sets the Workbench up on the canvas: its size in device pixels and the device pixels in one CSS pixel.
    /// Called once the GL context is there and <see cref="Build"/> has run. Returns GL's version as the browser
    /// gives it.
    /// </summary>
    [JSExport]
    internal static string Show(int width, int height, double pixelRatio)
    {
        if (_session == null) throw new InvalidOperationException("Build comes before Show.");
        _width = Math.Max(1, width); _height = Math.Max(1, height); _pixelRatio = (float)Math.Clamp(pixelRatio, 0.25, 8);
        _gpu = new WebGlGpu();
        _device = new WebPaintDevice();
        // The fonts come with the page (DejaVu Sans and DejaVu Sans Mono, built into this assembly: see fonts/):
        // a browser shows no font folders to look in. The atlases keep their glyphs in WebGL2 textures.
        var ui = Font("DejaVuSans.ttf");
        var mono = Font("DejaVuSansMono.ttf");
        // (An atlas grows as glyphs are needed, to 4096 a side on the desktop; here never beyond what the device's
        // graphics can hold: WebGL2 promises only 2048.)
        int AtlasLimit = Math.Clamp(WebGlGpu.MaxTextureSize, 1024, 4096);
        _painter = new GlPainter(_device,
            new FontAtlas(ui, maxSize: AtlasLimit, makeTexture: _device.CreateAtlasTexture), new FontAtlas(mono, new[] { ui }, maxSize: AtlasLimit, makeTexture: _device.CreateAtlasTexture),
            ownsAtlases: true);
        _ui = new Ui(_painter, Theme.Light);
        _input = new InputBridge(_ui.In);
        _services = new Services();
        SayLimits();
        // The viewport is created before the workbench, which attaches itself to it in its constructor.
        _view3d = new View3DEditor(null, _gpu);
        _wb = new Workbench(_session, _ui, _services, _view3d);
        // Feature dialogs work their previews out between frames, a feature or more at a time (one thread here: the
        // work is sliced, SlicedWork), so the page draws and answers while a slow one is worked out, and a newer
        // change drops it at the next feature. One long feature still holds the page while it runs.
        Core.Session.SlicedWork.Required = true;
        _wb.Wake = RequestFrame;
        _wb.BackgroundPreviews = true;
        StartKeeping();
        _wb.DisplayInfo = () => $"{WebGlGpu.Version}\nin a Web Worker · display scale {_pixelRatio * 100:F0}% · UI scale {Scale() * 100:F0}%" + (_storage.Length > 0 ? "\nStorage: " + _storage : "")
            + "\nThis page: the whole program runs in your browser. Your files stay on your computer; nothing is uploaded."
            + (_source.Length > 0 ? "\nSource code: " + _source + " · MIT licence" : "");
        _wb.RequestRedraw();
        RequestFrame();
        return WebGlGpu.Version;
    }

    private static TrueTypeFont Font(string file)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"font.{file}") ?? throw new InvalidOperationException($"The font {file} is not built in.");
        using var m = new MemoryStream();
        s.CopyTo(m);
        return TrueTypeFont.FromBytes(m.ToArray());
    }

    /// <summary>The least room the Workbench is laid out in, in its own pixels: narrower or lower, it is drawn smaller to fit.</summary>
    private const float LeastWide = 480, LeastHigh = 320;
    /// <summary>With fingers and room to spare the interface is drawn this much larger, and only if it is then still this wide.</summary>
    private const float FingerScale = 1.25f, FingerScaleRoom = 1000;
    /// <summary>The page said at the start that the visitor's pointer is a finger (CSS "pointer: coarse").</summary>
    private static bool _coarse;

    /// <summary>Where the source code is, as the page has it (index.html holds the address, in one place); shown in Help > About.</summary>
    private static string _source = "";

    [JSExport]
    internal static void Source(string url) => _source = url ?? "";

    /// <summary>
    /// The page asks, once the first frames are drawn, for the Welcome dialog over the start-up design. It shows
    /// at every start (it had a checkbox to stop that, taken out again).
    /// </summary>
    [JSExport]
    internal static bool Welcome()
    {
        if (_wb == null) return false;
        _wb.ShowWelcomeDialog();
        _wb.RequestRedraw();
        RequestFrame();
        return true;
    }

    /// <summary>The page says, before <see cref="Show"/>, whether the visitor's pointer is a finger.</summary>
    [JSExport]
    internal static void Coarse(bool coarse) => _coarse = coarse;

    /// <summary>
    /// UI scale: the display's pixel ratio times the user's UI scale preference, as on the desktop, and two things
    /// a browser adds. With fingers, and the preference left at 100%, everything is a quarter larger where the
    /// screen has the room (a large tablet): the rows and buttons are made for a mouse. And on a screen too small
    /// for the Workbench (a phone held upright) it is drawn smaller, whole, rather than cut off: its layout needs
    /// a least width and height.
    /// </summary>
    private static float Scale()
    {
        float ui = _wb?.Prefs.UiScale ?? 1;
        float scale = _pixelRatio * (ui > 0.25f && ui < 4f ? ui : 1f);
        if (_coarse && ui == 1 && _width / (scale * FingerScale) >= FingerScaleRoom) scale *= FingerScale;
        scale = Math.Min(scale, Math.Min(_width / LeastWide, _height / LeastHigh));
        return Math.Clamp(scale, 0.25f, 6f);
    }

    // ---------------------------------------------------------------- input from the page
    // Positions are CSS pixels from the canvas's top left (the desktop's "logical pixels"); `mods` is 1 Shift,
    // 2 Control, 4 Alt, 8 Meta, as the platform's KeyModifiers. Each event is queued and applied at the next frame,
    // in order, exactly as the desktop's loop applies what its window collected.

    /// <summary>The canvas changed size (device pixels) or moved to a display with another pixel ratio.</summary>
    [JSExport]
    internal static void Resize(int width, int height, double pixelRatio)
    {
        _width = Math.Max(1, width); _height = Math.Max(1, height); _pixelRatio = (float)Math.Clamp(pixelRatio, 0.25, 8);
        _wb?.RequestRedraw();
        RequestFrame();
    }

    /// <summary>kind: 0 down, 1 move, 2 up. button: 0 left, 1 middle, 2 right (as the browser numbers them).</summary>
    [JSExport]
    internal static void Pointer(int kind, double x, double y, double dx, double dy, int button, int mods)
    {
        _mods = (KeyModifiers)mods;
        var b = button switch { 1 => MouseButton.Middle, 2 => MouseButton.Right, 3 => MouseButton.Button4, 4 => MouseButton.Button5, _ => MouseButton.Left };
        Queue(kind == 1 ? InputEvent.MouseMoveEvent(_mods, x, y, dx, dy) : InputEvent.MouseButtonEvent(kind == 0, b, _mods, x, y));
    }

    /// <summary>The wheel, in notches: positive <paramref name="dy"/> is away from the user (scrolls up, zooms in).</summary>
    [JSExport]
    internal static void Wheel(double x, double y, double dx, double dy, int mods)
    {
        _mods = (KeyModifiers)mods;
        Queue(InputEvent.ScrollEvent(_mods, x, y, dx, dy));
    }

    /// <summary>A key went down or up. <paramref name="code"/> is the browser's name for the physical key ("KeyA", "Enter", "ArrowLeft").</summary>
    [JSExport]
    internal static void Key(bool down, string code, int mods, bool repeat)
    {
        _mods = (KeyModifiers)mods;
        var key = KeyFor(code);
        if (key != Platform.Key.Unknown) Queue(InputEvent.KeyEvent(down, key, _mods, repeat));
        else RequestFrame();                                     // a modifier alone still changes what a frame shows
    }

    /// <summary>Text typed: one character (its Unicode code point).</summary>
    [JSExport]
    internal static void Char(int codePoint, int mods)
    {
        _mods = (KeyModifiers)mods;
        Queue(InputEvent.CharEvent(codePoint, _mods));
    }

    /// <summary>
    /// The user pasted (Ctrl+V, or the browser's own Paste): the page read the system's clipboard in its paste
    /// event, the one moment a browser gives it without asking, and sends the text. It is kept as the clipboard,
    /// and the Ctrl+V itself follows from here, so that whatever field has the keyboard finds the text already there.
    /// </summary>
    [JSExport]
    internal static void Paste(string text)
    {
        if (_services != null) _services.Clipboard = text;
        var ctrl = (_mods | KeyModifiers.Control) & ~KeyModifiers.Super;
        Queue(InputEvent.KeyEvent(true, Platform.Key.V, ctrl, false));
        Queue(InputEvent.KeyEvent(false, Platform.Key.V, ctrl, false));
    }

    /// <summary>What Help > About says of the browser's storage for this site (set by <see cref="Storage"/>).</summary>
    private static string _storage = "";

    /// <summary>
    /// The page says how the browser's storage for this site stands: what is used of how much room, and whether the
    /// browser has agreed to keep it (navigator.storage.persist, asked by the page once, at the first save). Shown in Help > About; said once in the status line when the browser has just answered.
    /// state: "kept" (agreed earlier), "kept-now" (agreed just now), "refused" (asked just now, not agreed),
    /// "refused-before" (not agreed when last asked; not asked again for a month), "not-asked", "none" (no storage).
    /// </summary>
    [JSExport]
    internal static void Storage(string state, double usedBytes, double roomBytes)
    {
        string used = "about " + Size(usedBytes), room = roomBytes > 0 ? $" of {Size(roomBytes)} the browser allows this site" : "";
        _storage = state switch
        {
            "kept" or "kept-now" => $"settings and autosaves are kept in this browser ({used}{room}); the browser has agreed not to clear them by itself.",
            "refused" or "refused-before" => $"settings and autosaves are kept in this browser ({used}{room}), but the browser has not agreed to keep them: it may clear them when it runs short of room.",
            "not-asked" => $"settings and autosaves are kept in this browser ({used}{room}); the browser is asked to keep them for good at the first save.",
            _ => "this browser gives the page no storage that outlives it: settings and autosaves last until the page is closed.",
        };
        if (state == "kept-now") _wb?.Report(Core.Ops.ReportLevel.Info, "This browser has agreed to keep settings and autosaves.");
        else if (state == "refused") _wb?.Report(Core.Ops.ReportLevel.Info, "This browser may clear settings and autosaves when it runs short of room; saved files are safe.");
        _wb?.RequestRedraw();
        RequestFrame();
    }

    private static string Size(double bytes) => bytes >= 1e9 ? FormattableString.Invariant($"{bytes / 1e9:F1} GB") : bytes >= 1e6 ? FormattableString.Invariant($"{bytes / 1e6:F1} MB") : FormattableString.Invariant($"{Math.Max(0, bytes) / 1e3:F0} KB");

    /// <summary>The page gained or lost the keyboard.</summary>
    [JSExport]
    internal static void Focus(bool focused)
    {
        if (!focused) _mods = KeyModifiers.None;
        Queue(InputEvent.FocusEvent(focused));
    }

    private static void Queue(InputEvent e)
    {
        Pending.Enqueue(e);
        _queued++;
        RequestFrame();
    }

    /// <summary>The platform's key for a browser key code; Unknown for those the interface has no use for.</summary>
    private static Key KeyFor(string code)
    {
        if (code.Length == 4 && code.StartsWith("Key", StringComparison.Ordinal)) return Enum.TryParse<Key>(code[3..], out var letter) ? letter : Platform.Key.Unknown;
        if (code.Length == 6 && code.StartsWith("Digit", StringComparison.Ordinal)) return Platform.Key.D0 + (code[5] - '0');
        return code switch
        {
            "ArrowLeft" => Platform.Key.Left, "ArrowRight" => Platform.Key.Right, "ArrowUp" => Platform.Key.Up, "ArrowDown" => Platform.Key.Down,
            "Quote" => Platform.Key.Apostrophe, "BracketLeft" => Platform.Key.LeftBracket, "BracketRight" => Platform.Key.RightBracket,
            "Backquote" => Platform.Key.GraveAccent, "ShiftLeft" => Platform.Key.LeftShift, "ShiftRight" => Platform.Key.RightShift,
            "ControlLeft" => Platform.Key.LeftControl, "ControlRight" => Platform.Key.RightControl, "AltLeft" => Platform.Key.LeftAlt,
            "AltRight" => Platform.Key.RightAlt, "MetaLeft" => Platform.Key.LeftSuper, "MetaRight" => Platform.Key.RightSuper,
            "ContextMenu" => Platform.Key.Menu,
            // F1..F12, Home, End, PageUp, PageDown, Insert, Delete, Backspace, Tab, Enter, Escape, Space, Numpad0..9,
            // NumpadDecimal/Divide/Multiply/Subtract/Add/Enter/Equal, Comma, Minus, Period, Slash, Semicolon, Equal,
            // Backslash, CapsLock, NumLock, ScrollLock, PrintScreen, Pause: the browser and the platform agree.
            _ => Enum.TryParse<Key>(code, out var same) ? same : Platform.Key.Unknown,
        };
    }

    // ---------------------------------------------------------------- a frame

    /// <summary>
    /// One frame now: the queued input applied, the viewport's own passes, the whole 2D interface. The worker
    /// calls this when the browser is ready for a frame after <see cref="RequestFrame"/> asked for one. Returns
    /// what comes next: 0 nothing until something happens, 1 another frame at once (input settling, an
    /// animation, a render in progress), 2 another one shortly (a caret to blink, a tooltip to show).
    /// </summary>
    [JSExport]
    internal static int Frame()
    {
        if (_wb == null || _ui == null || _input == null || _painter == null || _gpu == null || _view3d == null || _device == null) return 0;
        var clock = Stopwatch.StartNew();
        float scale = Scale();
        // A fault while a frame is drawn (a mistake in a panel, a command that throws what nobody expected) is not
        // the end of the visitor's session: the frame is given up, the status line says what happened, and the
        // next frame starts afresh (a frame's start clears what the last one left open). Three faulty frames in a
        // row are not a slip any more: that fault goes on to the worker, which stops and shows the page's card
        // with the design written for recovery.
        bool hadInput;
        try { hadInput = DrawFrame(scale); _faults = 0; }
        catch (Exception e) when (_faults < 2)
        {
            _faults++;
            Console.Error.WriteLine("A frame was given up: " + e);
            try { _painter.End(); } catch (Exception) { /* (the painter may not have begun) */ }
            _lastSaid = $"Something went wrong ({e.GetType().Name}: {e.Message}). The program carries on; save your design.";
            _wb.Report(Core.Ops.ReportLevel.Error, _lastSaid);
            _wb.RequestRedraw();
            return 1;
        }
        _frameMs = clock.Elapsed.TotalMilliseconds; _frameDraws = _device.Draws; _frameUploads = _device.Uploads;
        // (Whatever goes wrong with files or the browser's storage is said in the status line; the frame stands.)
        try { AfterFrame(Clock.Elapsed.TotalSeconds); }
        catch (Exception e) { if (_lastTrouble != e.Message) { _lastTrouble = e.Message; _wb.Report(Core.Ops.ReportLevel.Error, "Files: " + e.Message); } }

        bool soft = _ui.NeedsRedraw;
        // The first three frames are drawn one after another whatever they ask for: the first lays the interface
        // out and so tells the 3D view its size, the second draws the model, the third shows it fitted to the view.
        if (_framesDrawn < 3) { _framesDrawn++; return 1; }
        _framesAfter++;
        // A render in slices: the worker is told once that there are slices to work (it then calls Slice whenever
        // the page has nothing else to do, and a frame is drawn only when a slice has something new to show).
        if (_wb.RenderView.IsSliced && !_slicing) { _slicing = true; StartSlices(); }
        if (hadInput) _inputAt = Clock.Elapsed.TotalSeconds;
        if (hadInput || Pending.Count > 0 || _view3d.IsAnimating || _wb.RenderView.NeedsFrames) return 1;
        if (_wb.ConsumeRedraw()) return soft ? 2 : 1;
        return 0;
    }

    /// <summary>The worker has been told to call <see cref="Slice"/> (until Slice answers 0).</summary>
    private static bool _slicing;
    /// <summary>When input was last applied (seconds on <see cref="Clock"/>): slices are kept short for a moment after.</summary>
    private static double _inputAt = -10;
    /// <summary>For the tests: frames drawn after the first three.</summary>
    private static int _framesAfter;
    /// <summary>For the tests: slices worked, and the seconds spent in them.</summary>
    private static int _slices;
    private static double _sliceSeconds, _sliceLongest, _sliceLast;

    /// <summary>
    /// One slice of the render in hand: about four hundredths of a second, or one hundredth while the visitor is doing
    /// something (input waiting, or applied in the last third of a second), so that what they do is answered first.
    /// Returns 0 when there is no render in hand any more (the worker stops calling), 1 when there is more to do,
    /// 2 when there is more to do and something new to show (the worker asks for a frame). A slice that throws ends
    /// the render, not the page: the reason is said and the program carries on.
    /// </summary>
    [JSExport]
    internal static int Slice()
    {
        var view = _wb?.RenderView;
        if (view == null || !view.IsSliced) return SliceOther();
        if (view.IsAsking) return 1;                       // held until its question is answered: nothing to work
        bool busy = Pending.Count > 0 || Clock.Elapsed.TotalSeconds - _inputAt < 0.3;
        var clock = Stopwatch.StartNew();
        bool show;
        try { show = view.WorkSlice(busy ? 0.010 : 0.040); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine("The render was given up: " + e);
            view.GiveUpSliced($"{e.GetType().Name}: {e.Message}");
            show = true;
        }
        double took = clock.Elapsed.TotalSeconds;
        _slices++; _sliceSeconds += took;
        // (The longest slice that traced, and apart from it the one slice that cannot be cut up: the noise taken out at the end.)
        if (!view.IsSliced) _sliceLast = took; else if (took > _sliceLongest) _sliceLongest = took;
        if (show) _wb!.RequestRedraw();
        if (!view.IsSliced) { RequestFrame(); if (Core.Session.SlicedWork.Any) return 1; _slicing = false; return 0; }
        return show ? 2 : 1;
    }

    /// <summary>The render in hand waits for the answer to its question: the worker need not hurry back.</summary>
    [JSExport]
    internal static bool RenderWaits() => _wb?.RenderView.IsAsking == true;

    /// <summary>Has the worker call <see cref="Slice"/> again and again, between everything else it does.</summary>
    [JSImport("startSlices", "tarazed-host")]
    private static partial void StartSlices();

    /// <summary>Frames given up one after another (see Frame).</summary>
    private static int _faults;
    /// <summary>For the tests ("sweep fault n"): this many frames to come throw in the middle of being drawn.</summary>
    private static int _testFaults;

    /// <summary>The frame itself: input, the 3D view, the interface. Returns whether any input was applied.</summary>
    private static bool DrawFrame(float scale)
    {
        if (_wb == null || _ui == null || _input == null || _painter == null || _gpu == null || _view3d == null || _device == null) return false;
        _wb.ConsumeRedraw();
        _ui.In.BeginFrame();
        // Mouse positions come in CSS pixels; toolkit pixels are those times the pixel ratio, over the UI scale.
        _input.PositionScale = _pixelRatio / scale;
        bool hadInput = false;
        double now = Clock.Elapsed.TotalSeconds;
        while (Pending.Count > 0)
        {
            var e = Pending.Peek();
            if (_input.Conflicts(e)) break;                       // draw the edge already taken first, this one next frame
            Pending.Dequeue();
            _applied++;
            hadInput |= _input.Apply(e, now);
        }
        _wb.ConsumeRedraw();

        _ui.In.Mods = InputBridge.ToMods(_mods) | _ui.In.PressedMods;
        _ui.In.Time = now;
        _device.Draws = 0; _device.Uploads = 0;
        // As the desktop draws a frame: the 3D viewport's offscreen passes, the canvas cleared, the whole 2D
        // interface in toolkit pixels (canvas size over scale) batched by the painter.
        _view3d.PreRender(scale);
        _gpu.ResetState();
        _gpu.BindTarget(null);
        _gpu.Clear(0.18f, 0.18f, 0.18f, 1f, depth: false);
        _painter.Begin(_width, _height, scale);
        _view3d.PointerOn = View3DEditor.PointerPlace.Elsewhere;   // (until the viewport, if it is drawn, says otherwise)
        _ui.BeginFrame();
        if (_testFaults > 0) { _testFaults--; throw new InvalidOperationException("a fault made for the test"); }
        _wb.Frame(new Rect(0, 0, _width / scale, _height / scale));
        _ui.EndFrame();
        _painter.End();
        if (_services!.Cursor != _cursorShown) { _cursorShown = _services.Cursor; ShowCursor(CssCursor(_cursorShown)); }
        _services.Cursor = UiCursor.Arrow;
        SayTyping();
        TouchAfterFrame();
        return hadInput;
    }

    /// <summary>The last frame, for the page's status line and the tests: "ms|painter batches|texture uploads".</summary>
    [JSExport]
    internal static string FrameCost() => FormattableString.Invariant($"{_frameMs:F2}|{_frameDraws}|{_frameUploads}");

    /// <summary>What the interface says of itself, for the tests: workspace, features, bodies shown.</summary>
    [JSExport]
    internal static string State()
    {
        if (_wb == null || _session == null) return "";
        string welcome = _wb.WelcomeOpen ? ";welcome=1" : "";
        int shown = _session.State.Bodies.Count(b => Core.Ops.ExportOp.BodyIsVisible(_session.Doc, b));
        return FormattableString.Invariant($"workspace={_wb.Workspace};features={_session.Doc.Features.Count};bodies={_session.State.Bodies.Count()};visible={shown};marker={_session.Doc.Marker}{welcome}");
    }

    /// <summary>The design in figures, for the tests: its name, file, whether it has unsaved changes, its bodies and their volume added up.</summary>
    [JSExport]
    internal static string Totals()
    {
        if (_session == null) return "";
        double volume = 0; int bodies = 0;
        foreach (var body in _session.State.Bodies)
        {
            if (body.Shape == null) continue;
            bodies++;
            volume += _session.Kernel.MassProperties(body.Shape).Volume;
        }
        return FormattableString.Invariant($"name={_session.Doc.Name};file={_session.FilePath};dirty={_session.IsDirty};features={_session.Doc.Features.Count};bodies={bodies};volume={volume:F4};unsaved={_dirtyShown};trouble={_lastTrouble}");
    }

    private static string CssCursor(UiCursor c) => c switch
    {
        UiCursor.Hand => "pointer", UiCursor.Crosshair => "crosshair", UiCursor.IBeam => "text",
        UiCursor.ResizeH => "ew-resize", UiCursor.ResizeV => "ns-resize", UiCursor.Move => "move", _ => "default",
    };

    /// <summary>What the Workbench asks of the machine it runs on, in a browser.</summary>
    private sealed partial class Services : IPlatformServices
    {
        public UiCursor Cursor = UiCursor.Arrow;

        // The system's clipboard, by way of the page (a worker cannot reach it, and a browser hands the text over
        // only at the user's own paste). What was last copied here or pasted from outside is kept, because the
        // interface asks for the text at once, as the desktop's clipboard answers at once:
        //   copy, cut:  the text is kept and sent to the page, which puts it on the system's clipboard;
        //   paste:      the page's paste event brings the system's text (WebHost.Paste), which is kept and then
        //               followed by the Ctrl+V the interface is waiting for. So the text is always there first.
        public string? Clipboard;
        public string? GetClipboard() => Clipboard;
        public void SetClipboard(string text) { Clipboard = text; WriteClipboard(text); }

        // No dialog that answers at once: a browser's picker is shown by the page and answers later, which is
        // PickFileLater's business (WebFiles.cs). "Not available" here is what sends the Workbench there.
        public string? FileDialog(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, out bool available)
        {
            available = false;
            return null;
        }

        public void SetCursor(UiCursor cursor) => Cursor = cursor;
        public void SetTitle(string title) => ShowTitle(title);
        public void RequestClose() { }                              // a page is closed by its user, not by the program

        private static void SayOnce(ref bool said, string what)
        {
            if (said) return;
            said = true;
            Console.WriteLine(what);
        }
    }

    /// <summary>Asks the worker for a frame at the browser's next opportunity (asking twice before it comes is one frame).</summary>
    [JSImport("requestFrame", "tarazed-host")]
    private static partial void RequestFrame();
    /// <summary>Has the page show this cursor over the canvas (a CSS cursor name).</summary>
    [JSImport("showCursor", "tarazed-host")]
    private static partial void ShowCursor(string css);
    /// <summary>Has the page put this text on the system's clipboard.</summary>
    [JSImport("writeClipboard", "tarazed-host")]
    private static partial void WriteClipboard(string text);
    /// <summary>Has the page show this as its title.</summary>
    [JSImport("showTitle", "tarazed-host")]
    private static partial void ShowTitle(string title);
}
