using System.Text.Json;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

namespace TarazedCad.UI.Screen;

public enum Workspace { Design, Render, Drawing }
public enum NavigationStyle { Fusion, Blender }
public enum UiCursor { Arrow, Hand, Crosshair, IBeam, ResizeH, ResizeV, Move }

/// <summary>OS services the UI needs (implemented by the app over the platform layer).</summary>
public interface IPlatformServices
{
    string? GetClipboard();
    void SetClipboard(string text);
    /// <summary>Native file dialog; null when cancelled or unavailable (then the in-app browser is used).</summary>
    string? FileDialog(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, out bool available);
    void SetCursor(UiCursor cursor);
    void SetTitle(string title);
    void RequestClose();
}

/// <summary>
/// For a platform whose own dialogs answer later and not at once: a web page, where the browser's file picker and
/// its confirm box are shown by the page while the program runs on in a worker and cannot wait for them. A platform
/// that also implements this is asked when its <see cref="IPlatformServices.FileDialog"/> says it is not available
/// (and when there is no native confirm box). The operator that asked ends without an answer; when the answer
/// comes, the Workbench makes the same call again with it, as it does from its own file browser. The desktop does
/// not implement this, and nothing changes for it.
/// </summary>
public interface ILaterDialogs
{
    /// <summary>
    /// Asks for a file with the platform's own picker. <paramref name="chosen"/> is called with the path once a file
    /// is chosen (to save: the path to write to, before it is written) and never if the user gives up. False when
    /// the platform cannot ask here.
    /// </summary>
    bool PickFileLater(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, Action<string> chosen);
    /// <summary>Asks a yes-or-no question. <paramref name="accepted"/> is called if the answer is yes. False when the platform cannot ask here.</summary>
    bool ConfirmLater(string title, string message, string acceptLabel, Action accepted);
}

/// <summary>User preferences persisted between sessions.</summary>
public sealed class Preferences
{
    public string Theme { get; set; } = "Light";
    public NavigationStyle Navigation { get; set; } = NavigationStyle.Fusion;
    public float LeftDockWidth { get; set; } = 270;
    public float RightDockWidth { get; set; } = 300;
    public float BottomDockHeight { get; set; } = 220;
    public bool RightDockOpen { get; set; }
    public bool BottomDockOpen { get; set; }
    public SpaceType LeftEditor { get; set; } = SpaceType.Browser;
    public SpaceType RightEditor { get; set; } = SpaceType.Properties;
    public SpaceType BottomEditor { get; set; } = SpaceType.History;
    public List<string> RecentFiles { get; set; } = new();
    public float UiScale { get; set; } = 1;
    /// <summary>Seconds after the last keystroke before a value typed in a command dialog updates the preview (0 = off).</summary>
    public double LivePreviewDelay { get; set; } = 2.3;
    /// <summary>
    /// While a sketch is drawn the view has no perspective, and when the sketch is left it goes back to the projection
    /// it had and turns to an angle the result can be seen from. Off: entering a sketch only turns the view to face it.
    /// </summary>
    public bool SketchFlatView { get; set; } = true;
    /// <summary>
    /// While the ViewCube is turned or a number is dragged up or down, hide the cursor and hold it in place, so the
    /// drag does not stop at the edge of the screen. Off = the cursor moves as usual and the drag ends at the edge.
    /// </summary>
    public bool EndlessDrag { get; set; } = true;
    /// <summary>
    /// What stands in the 3D view's top-right corner to show which way the view looks: "Car" (the default), "Plane",
    /// "Box" (the labelled cube alone), "Bird", "Boat", "Helicopter", "Submarine", "House", "Dog", "Rocket" or
    /// "Sleigh" (Viewport.ViewCubeShapes). A name that is none of these counts as the car. Which one is shown also
    /// depends on <see cref="ViewCubeChosen"/> and the time of year (Viewport.ViewCubeShapes.Shown).
    /// </summary>
    public string ViewCube { get; set; } = "Car";
    /// <summary>
    /// Whether a shape was ever chosen (Preferences > View Cube, or prefs.view_cube in a script). Until one is, the
    /// car is only the default, and in the Christmas season (Screen.Season) Santa's sleigh stands in for it. A
    /// preferences file from before this was kept reads as not chosen; a shape in it other than the car was chosen.
    /// </summary>
    public bool ViewCubeChosen { get; set; }
    /// <summary>
    /// With a shape in the corner: the labelled cube comes up round it while the pointer is over the corner, so that a
    /// face, an edge or a corner can be clicked as on the cube alone. Off = no cube; a click goes by which way the
    /// clicked part of the shape faces.
    /// </summary>
    public bool ViewCubeBoxOnHover { get; set; } = true;
    /// <summary>
    /// The library's folder (desktop), as chosen at the first start or in Preferences; empty until it is chosen (the
    /// first save into the library keeps the default one). Changing it moves no files.
    /// </summary>
    public string LibraryRoot { get; set; } = "";
    /// <summary>Minutes between crash-recovery autosaves of a design with unsaved changes (0 = off).</summary>
    public double AutosaveMinutes { get; set; } = 2;
    /// <summary>Folders searched for KiCad 3D models (${KICADn_3DMODEL_DIR} paths) of every inserted board, ';'-separated.</summary>
    public string KicadModelFolders { get; set; } = "";
    /// <summary>Slicer program for 3D Print (its .exe or .app); empty = the first installed of OrcaSlicer, Bambu Studio, PrusaSlicer, UltiMaker Cura.</summary>
    public string Slicer { get; set; } = "";
    /// <summary>
    /// The graphics card TarazedCad asks Windows to run it on: "Any" (Windows decides), "PowerSaving" or
    /// "HighPerformance" (see Platform.Win32.GraphicsCards). Kept here as well as in Windows' own list, which goes
    /// by the program's full path: after the program's folder is moved or renamed the wish is still known, and is
    /// made again at the next start.
    /// </summary>
    public string GraphicsCard { get; set; } = "Any";
    /// <summary>
    /// The feature sets that are switched off (Settings > Features), by id: "sheet_metal", "addon:FlowLab". Everything
    /// not named is on, so a file written before there were feature sets has them all on.
    /// </summary>
    public List<string> FeaturesOff { get; set; } = new();
    /// <summary>
    /// What is known of the add-ons, so that one that is switched off (and so not loaded when the program starts)
    /// can still be listed by its name, and loaded when a design needs its features.
    /// </summary>
    public List<TarazedCad.Core.Registry.AddonMemo> Addons { get; set; } = new();

    /// <summary>For tests: a file to keep the preferences in instead of the user's own.</summary>
    internal static string? FileOverride { get; set; }

    public static string FilePath
    {
        get
        {
            return FileOverride ?? Path.Combine(TarazedCad.Core.Session.AppFolder.Path, "preferences.json");
        }
    }

    public static Preferences Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// The UI application object (Blender's wmWindowManager + screen): owns the immediate-mode context, the
/// editors and docks, routes input and shortcuts, and implements <see cref="IUiHost"/> for core operators.
/// </summary>
/// <remarks>
/// <para>
/// The class is split over several files: this one (construction, operator calls, selection binding for dialogs,
/// the <see cref="IUiHost"/> services), Chrome.cs (the per-frame layout: app bar, menus, toolbar, docks, toasts,
/// shortcuts, small dialogs), Workbench.Configurations.cs and Workbench.Animation.cs.
/// </para>
/// <para>
/// From a click to a change in the design: a widget returns true, and its caller calls <see cref="Call"/> with an
/// operator id ("timeline.suppress") and its arguments by property name. <c>CadSession.Call</c> creates the operator,
/// sets its [Prop] properties from the arguments through the property system, checks Poll (whether it can run now),
/// runs Invoke (interactive: may ask for a file or open a dialog) or Execute, then records the undo step and the
/// journal line if the operator's flags ask for them. Menus, toolbar buttons, shortcuts, the console and scripts all go through this same path. Property
/// panels are the exception: they write a value straight into the document's data and then call
/// <c>Session.Commit</c>, which records the undo step without a journal entry for an operator.
/// </para>
/// </remarks>
public sealed partial class Workbench : IUiHost
{
    public static Workbench? Current { get; private set; }
    /// <summary>Set to have the program start again after it has closed (a setting that takes a restart was changed and "Restart now" pressed).</summary>
    public static bool RestartRequested { get; set; }

    public Workbench(CadSession session, Ui ui, IPlatformServices platform, View3DEditor? view3d = null)
    {
        Current = this;
        Session = session; Ui = ui; Platform = platform;
        Prefs = Preferences.Load();
        KicadModels.PreferenceFolders = Prefs.KicadModelFolders;
        Slicers.PreferencePath = Prefs.Slicer;
        Ui.Theme = Prefs.Theme == "Dark" ? Theme.Dark : Theme.Light;
        Ui.GetClipboard = platform.GetClipboard;
        Ui.SetClipboard = platform.SetClipboard;
        Ui.EvaluateNumber = EvaluateNumber;
        Props = new PropDrawer(this);
        Dialog = new FeatureDialog(this);
        Timeline = new TimelineBar(this);
        View3D = view3d;
        _editors[SpaceType.Browser] = new BrowserEditor(this);
        _editors[SpaceType.Properties] = new PropertiesEditor(this);
        _editors[SpaceType.History] = new HistoryEditor(this);
        _editors[SpaceType.Console] = new ConsoleEditor(this);
        _editors[SpaceType.Info] = new InfoEditor(this);
        _editors[SpaceType.Configurations] = new ConfigurationsEditor(this);
        _editors[SpaceType.Library] = new LibraryEditor(this);
        RenderView = new RenderViewEditor(this);
        _editors[SpaceType.RenderView] = RenderView;
        Drawings = new DrawingEditor(this);
        _editors[SpaceType.Drawing] = Drawings;
        if (view3d != null) { _editors[SpaceType.View3D] = view3d; view3d.Attach(this); }
        Adopt(session); // Workbench.Tabs.cs: the session's messages and changes reach the window while it is in front
        // Adds the operators defined in this UI assembly (render.start, wm.*, view3d.*, drawing tools) to the core's.
        OperatorRegistry.RegisterAssembly(typeof(Workbench).Assembly);
        // Settings > Features: what the preferences have switched off is off from the first frame; a later switch
        // is kept in the preferences and takes the window out of a workspace that has gone.
        if (!_featureSetsWatched) { _featureSetsWatched = true; FeatureSets.Changed += () => Current?.OnFeatureSetsChanged(); }
        if (!FeatureSets.Pinned) FeatureSets.SetOff(Prefs.FeaturesOff); else OnFeatureSetsChanged();
    }

    private static bool _featureSetsWatched;

    /// <summary>
    /// A feature set was switched, or an add-on's set appeared (Settings > Features, prefs.feature). The list of what
    /// is off goes into the preferences at once; a workspace of a set that is off now is left for Design.
    /// </summary>
    private void OnFeatureSetsChanged()
    {
        Prefs.Addons = FeatureSets.Memos();
        if (!FeatureSets.Pinned && !Prefs.FeaturesOff.SequenceEqual(FeatureSets.Off))
        {
            Prefs.FeaturesOff = FeatureSets.Off.ToList();
            Prefs.Save();
        }
        bool gone = _workspace == Workspace.Render && !FeatureSets.WorkspaceOn("Render")
            || _workspace == Workspace.Drawing && !FeatureSets.WorkspaceOn("Drawing")
            || _workspace == Workspace.Design && _addonKey != null && !FeatureSets.WorkspaceOn(_addonKey);
        if (gone) OpenWorkspace(Workspace.Design);
        RequestRedraw();
    }

    /// <summary>
    /// The design in front. In a window with tabs it changes as tabs do (<see cref="Documents"/>, Workbench.Tabs.cs):
    /// nothing may keep it past a frame; read it again.
    /// </summary>
    public CadSession Session { get; private set; }

    /// <summary>
    /// Whether feature dialogs work their previews out apart from the window (CadSession.Background), so a slow one
    /// leaves the window drawing and answering: the desktop window and the page turn it on; tests and scripts leave
    /// it off and work synchronously.
    /// </summary>
    public bool BackgroundPreviews { get => _backgroundPreviews; set { _backgroundPreviews = value; UseBackground(Session); } }
    private bool _backgroundPreviews;

    /// <summary>Wakes the host's window from another thread (the desktop's posts an empty event); may be null.</summary>
    public Action? Wake { get; set; }

    // The session in front works its previews out as the workbench says, and hands them back through Post.
    private void UseBackground(CadSession s)
    {
        s.Background.Enabled = _backgroundPreviews;
        s.Background.Post = Post;
        s.Background.Wake = () => { _redraw = true; Wake?.Invoke(); };
    }
    public Ui Ui { get; }
    public IPlatformServices Platform { get; }
    public Preferences Prefs { get; }
    public PropDrawer Props { get; }
    public FeatureDialog Dialog { get; }
    public TimelineBar Timeline { get; }
    public View3DEditor? View3D { get; }
    public RenderViewEditor RenderView { get; }
    /// <summary>Sheet canvas of the Drawing workspace.</summary>
    public DrawingEditor Drawings { get; }
    private Workspace _workspace = Workspace.Design;
    /// <summary>Current workspace. Entering Render opens the properties dock, where the render settings are.</summary>
    public Workspace Workspace
    {
        get => _workspace;
        set
        {
            if (value == Workspace.Render && _workspace != Workspace.Render) { Prefs.RightDockOpen = true; Prefs.RightEditor = SpaceType.Properties; }
            _workspace = value;
        }
    }
    private string? _addonKey;
    /// <summary>
    /// The add-on workspace that is open (Flow), or null for the program's own. An add-on workspace uses the 3D
    /// view as Design does, with a toolbar, a lane of the timeline and panels of its own (<see cref="WorkspaceDef"/>);
    /// nothing of it shows in Design, and none of Design's tools show in it.
    /// </summary>
    public WorkspaceDef? Addon => _workspace == Workspace.Design && _addonKey != null ? UiRegistry.Workspaces.FirstOrDefault(w => w.Key == _addonKey) : null;
    /// <summary>The lane of the timeline the open workspace works in: "" for the design, an add-on workspace's own.</summary>
    public string Lane => Addon?.Lane ?? "";

    /// <summary>Opens one of the program's workspaces, or with <paramref name="addon"/> an add-on's (by key).</summary>
    public void OpenWorkspace(Workspace workspace, string? addon = null)
    {
        Workspace = workspace;
        _addonKey = workspace == Workspace.Design ? addon : null;
        // (A picture made in slices stays on show when the workspace is come back to: it may have taken minutes, and it
        // went on while the visitor worked elsewhere. Its own Close button puts it away.)
        if (workspace == Workspace.Render && !RenderView.KeepsPicture) RenderView.MarkDirty();
        RequestRedraw();
    }

    /// <summary>How the docks of an add-on workspace stand: which panels show and how large (kept for the session).</summary>
    private sealed class AddonLayout { public string? Left, Bottom; public bool BottomOpen = true; public float LeftWidth = 364, BottomHeight = 300; }
    private readonly Dictionary<string, AddonLayout> _addonLayouts = new();
    private readonly Dictionary<string, Editor> _panelEditors = new();
    public bool InSketch => Session.ActiveSketchId != null;
    public string? Hint { get; set; }
    public bool QuitRequested { get; private set; }

    private readonly Dictionary<SpaceType, Editor> _editors = new();
    private (Core.Ops.ReportLevel Level, string Message, double Time)? _status;
    /// <summary>The line in the status bar now, or null (for tests).</summary>
    internal string? StatusMessage => _status?.Message;
    private bool _redraw = true;
    private (string Op, Dictionary<string, object?> Args, bool Invoke)? _currentCall;
    /// <summary>A question that has just been answered "yes" by a platform that answers later (<see cref="ILaterDialogs"/>): the call asking it again is not asked twice.</summary>
    private (string Title, string Message)? _agreed;
    // (Concurrent: work finished on another thread, a flow study run say, hands its result over through Post.)
    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _posted = new();

    public Editor EditorOf(SpaceType t) => _editors[t];
    /// <summary>Asks the host for another frame. It only sets a flag; the background render threads call it too.</summary>
    public void RequestRedraw() => _redraw = true;
    /// <summary>Graphics/display description for About (set by the host).</summary>
    public Func<string>? DisplayInfo { get; set; }
    /// <summary>
    /// Polled by the host loop: whether anything wants a frame (a request, a widget, a camera animation, a running
    /// render). Clears the requests, so each one produces one frame.
    /// </summary>
    public bool ConsumeRedraw() { var r = _redraw || Ui.NeedsRedraw || (View3D?.IsAnimating ?? false) || (View3D?.IsPlaying ?? false) || RenderView.NeedsFrames; _redraw = false; Ui.NeedsRedraw = false; return r; }

    /// <summary>Runs an action after the current frame (safe point for document changes from widgets, or from work on another thread).</summary>
    public void Post(Action a) { _posted.Enqueue(a); _redraw = true; }

    /// <summary>Calls an operator; returns true when it finished (or started a modal/dialog).</summary>
    /// <param name="op">Operator id, e.g. "timeline.suppress".</param>
    /// <param name="args">Operator properties by identifier ("file_path", as the console writes them) or C# name.</param>
    /// <param name="invoke">
    /// True for interactive calls (buttons, menus, shortcuts): runs the operator's Invoke, which may open its dialog,
    /// a file picker or a modal tool. False runs Execute with the arguments as given.
    /// </param>
    public bool Call(string op, Dictionary<string, object?>? args = null, bool invoke = false)
    {
        // Remembered while the operator runs, so PickFile can re-run this same call from the in-app file browser.
        _currentCall = (op, args ?? new(), invoke);
        var st = Session.Call(op, args, invoke);
        _currentCall = null;
        _redraw = true;
        return st is OpStatus.Finished or OpStatus.RunningModal;
    }

    /// <summary>
    /// Evaluates what was typed in a number field as an expression against the design's parameters ("d1 * 2",
    /// "10 in + 3 mm"), so every number field accepts what feature inputs accept. Returns base units (mm, radians).
    /// </summary>
    private double EvaluateNumber(string text, NumberFormat fmt)
    {
        var table = Session.Result?.Parameters ?? ParameterTable.Build(Session.Doc);
        // The kind of quantity comes from the field's unit. A unit that is not a length or angle (seconds, minutes,
        // %) is only a label: "2", "2 s" and "1 + 1" all mean 2 there.
        if (!Util.Units.TryGet(fmt.Unit, out var unitDef) || unitDef.Kind is not (Util.UnitKind.Length or Util.UnitKind.Angle))
        {
            var t = text.Trim();
            if (fmt.Unit.Length > 0 && t.EndsWith(fmt.Unit, StringComparison.OrdinalIgnoreCase)) t = t[..^fmt.Unit.Length].Trim();
            return table.Evaluate(t, Util.UnitKind.None) * fmt.DisplayScale;
        }
        // A length or angle: a bare number means the field's own unit (inches in a field showing inches, degrees in
        // an angle field); text with units is converted. The result is turned into the field's stored value, which
        // is display value × DisplayScale (a "°" field with DisplayScale 1 stores degrees, a "deg" field radians).
        var q = table.EvaluateQuantity(text);
        double displayValue = q.Dimensionless && q.Bare
            ? q.Value
            : Core.Expressions.ExpressionEvaluator.Coerce(q, unitDef.Kind) / unitDef.ToBase;
        return displayValue * fmt.DisplayScale;
    }

    public string BodyName(EvalBody b) => Session.Doc.Bodies.TryGetValue(b.Key, out var m) && m.Name != null ? m.Name : b.DefaultName;

    public Col BodyColor(EvalBody b)
    {
        var m = Core.RenderBridge.RenderService.MaterialFor(Session.Doc, b);
        var (r, g, bb, _) = m.BaseColor.ToSrgb8();
        return new Col(r, g, bb);
    }

    public void SetTheme(Theme t) { Ui.Theme = t; Prefs.Theme = t.Name; Prefs.Save(); RequestRedraw(); }

    public void Isolate(string bodyKey)
    {
        foreach (var b in Session.State.Bodies) Session.Doc.Meta(b.Key).Visible = b.Key == bodyKey;
        Session.Commit("Isolate");
        RequestRedraw();
    }

    /// <summary>
    /// The right-click item that makes bodies into a component (ASSEMBLE > New Component, where it is easier to find):
    /// one body, or several into one component, which the item then says. Null where there is nothing to offer.
    /// </summary>
    public MenuEntry? ConvertToComponent(IReadOnlyList<string> bodyKeys)
    {
        var keys = bodyKeys.Where(k => Session.State.Body(k) is { IsReference: false }).Distinct().ToList();
        if (keys.Count == 0 || Core.Ops.OperatorRegistry.Find("component.from_bodies") == null) return null;
        var label = keys.Count == 1 ? "Convert to Component" : $"Convert {keys.Count} Bodies to One Component";
        return new MenuEntry(label, () => Call("component.from_bodies", new() { ["bodies"] = keys }), "component_new", null, PollOk("component.from_bodies"));
    }

    /// <summary>The right-click item that writes a flat pattern's body out as DXF; null when none of the bodies is a Flat Pattern's.</summary>
    public MenuEntry? ExportFlatPatternOf(IReadOnlyList<string> bodyKeys)
    {
        var made = bodyKeys.Select(k => Session.State.Body(k)?.CreatedBy).FirstOrDefault(id => id != null && Session.Doc.FindFeature(id) is SheetFlatPatternFeature);
        if (made == null) return null;
        return new MenuEntry("Export Flat Pattern (DXF)…", () => Call("export.flat_pattern", new() { ["feature"] = made }, invoke: true), "dxf_export");
    }

    // ---------------- selection binding for feature dialogs ----------------
    // A feature dialog's selection inputs (Profile, Edges, Plane...) are bound to the ordinary selection: the active
    // input's kind decides what the viewport may pick (PickFilter), and each change of the selection is converted
    // into that input's value type and written into the feature, which then re-previews (OnSelectionChanged).

    /// <summary>Selection filter currently required by the active dialog input (null = normal picking).</summary>
    public HashSet<SelKind>? PickFilter
    {
        get => Session.ActiveModal is IModalPickOperator m ? m.PickKinds.ToHashSet() : RowPick != null ? RowPickKinds : _pickFilter;
        private set => _pickFilter = value;
    }
    private HashSet<SelKind>? _pickFilter;

    /// <summary>
    /// A pick asked for by a dialog's own rows and not by one of its selection inputs (a Move's Align rows and its
    /// origin): the next click on a face or an edge in the view is handed to this, with a way to tell how far (in
    /// pixels) a world point is from where the click was. The view then picks from the design as it is shown (the
    /// moved body where it is seen), not as it was before the feature.
    /// </summary>
    public Action<SelItem, Func<Mathematics.Vec3d, double>>? RowPick { get; private set; }
    private static readonly HashSet<SelKind> RowPickKinds = new() { SelKind.Face, SelKind.Edge };

    /// <summary>Starts (or, with null, ends) a pick for a dialog's own rows. Starting one lets go of the active selection input.</summary>
    public void SetRowPick(Action<SelItem, Func<Mathematics.Vec3d, double>>? take)
    {
        if (take != null && Props.ActiveSelectionProp != null) { Props.ActiveSelectionProp = null; SelectionInputChanged(); }
        if (take != null) { _syncing = true; try { Session.Selection.Clear(); } finally { _syncing = false; } }
        RowPick = take;
        RequestRedraw();
    }

    /// <summary>Called when the active selection input changes (a chip clicked, a dialog opened or closed).</summary>
    public void SelectionInputChanged()
    {
        var p = Props.ActiveSelectionProp;
        // (A selection input made active takes over from a pick a dialog's own rows were waiting for.)
        if (p != null) RowPick = null;
        // What each kind of input accepts. Edge inputs are told apart from face inputs by the property name.
        PickFilter = p == null ? null : p.Meta.Subtype switch
        {
            PropSubtype.ProfileSelection => new() { SelKind.Profile, SelKind.Face },
            PropSubtype.TopoSelection when p.Name.Contains("Edge", StringComparison.OrdinalIgnoreCase) => new() { SelKind.Edge },
            PropSubtype.TopoSelection => new() { SelKind.Face },
            PropSubtype.BodySelection => new() { SelKind.Body },
            PropSubtype.PlaneSelection => new() { SelKind.Face, SelKind.OriginPlane, SelKind.ConstructionPlane },
            PropSubtype.AxisSelection => new() { SelKind.Edge, SelKind.Face, SelKind.OriginAxis, SelKind.ConstructionAxis, SelKind.SketchCurve },
            PropSubtype.PathSelection => new() { SelKind.SketchCurve, SelKind.Edge },
            PropSubtype.PointSelection => new() { SelKind.SketchPoint },
            _ => null,
        };
        // Show the input's current value as the selection so the user sees what is picked.
        if (p != null && Dialog.Session != null) SyncSelectionFromProp(p, Dialog.Session.Feature);
        RequestRedraw();
    }

    /// <summary>True while the selection is being set from an input, so OnSelectionChanged does not write it back.</summary>
    private bool _syncing;

    /// <summary>The opposite direction: shows an input's current value as the selection.</summary>
    private void SyncSelectionFromProp(RnaProperty p, Feature f)
    {
        _syncing = true;
        try
        {
            var items = new List<SelItem>();
            var v = p.Get(f);
            switch (v)
            {
                case List<ProfileRef> prs: items.AddRange(prs.Select(pr => new SelItem(SelKind.Profile, pr.SketchId, pr.Region, Profile: pr))); break;
                case List<BodyTopoRef> trs:
                    items.AddRange(trs.Select(tr => new SelItem(tr.Topo.Kind == TopoKind.Edge ? SelKind.Edge : SelKind.Face, tr.BodyKey, ResolveIndex(tr), tr.Topo)));
                    break;
                case List<string> keys: items.AddRange(keys.Select(k => new SelItem(SelKind.Body, k))); break;
                case List<SketchPointRef> pts: items.AddRange(pts.Select(pt => new SelItem(SelKind.SketchPoint, pt.SketchId, pt.PointId))); break;
                case PathRef path:
                    if (path.SketchId != null) items.AddRange(path.CurveIds.Select(c => new SelItem(SelKind.SketchCurve, path.SketchId, c)));
                    items.AddRange(path.Edges.Select(e => new SelItem(SelKind.Edge, e.BodyKey, ResolveIndex(e), e.Topo)));
                    break;
            }
            Session.Selection.Set(items.ToArray());
        }
        finally { _syncing = false; }
    }

    /// <summary>
    /// Current face or edge index of a stored topology reference. Indices change when the body is rebuilt, so the
    /// reference is matched against the body's present mesh; the stored index is the fallback when that fails.
    /// </summary>
    private int ResolveIndex(BodyTopoRef r)
    {
        // The feature's inputs live in the state before it (InputState): that is where its references are looked up
        // when it is evaluated, and the mesh the viewport highlights them on while its dialog is open.
        var b = Session.InputState.Body(r.BodyKey);
        if (b == null) return r.Topo.Index;
        var idx = TopoResolver.Resolve(b.Mesh(Session.Kernel, Session.Evaluator.Tessellation), r.Topo);
        return idx < 0 ? r.Topo.Index : idx;
    }

    /// <summary>Called by editors after the user changed the selection (browser clicks).</summary>
    public void OnSelectionChangedByUser() => OnSelectionChanged();

    private void OnSelectionChanged()
    {
        _redraw = true;
        if (_syncing) return;
        var edit = Dialog.Session;
        var p = Props.ActiveSelectionProp;
        if (edit == null || p == null || !edit.IsOpen) return;
        var f = edit.Feature;
        var sel = Session.Selection.Items;
        // Convert the selection to the input's type: lists keep every matching item; plane and axis inputs take the
        // last item picked; anything that does not fit gives null and leaves the input as it was.
        object? value = p.Meta.Subtype switch
        {
            PropSubtype.ProfileSelection => sel.Where(s => s.Profile != null).Select(s => s.Profile!).ToList(),
            PropSubtype.TopoSelection => sel.Where(s => s.Topo != null && (s.Kind == SelKind.Edge || s.Kind == SelKind.Face)).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList(),
            PropSubtype.BodySelection => sel.Where(s => s.Kind is SelKind.Body or SelKind.Face or SelKind.Edge).Select(s => s.Key).Distinct().ToList(),
            PropSubtype.PointSelection => sel.Where(s => s.Kind == SelKind.SketchPoint).Select(s => new SketchPointRef(s.Key, s.Index)).ToList(),
            PropSubtype.PlaneSelection => sel.LastOrDefault() is { } last ? last.Kind switch
            {
                SelKind.Face when last.Topo != null => PlaneRef.OfFace(last.Key, last.Topo.Value, CreateSketchOp.FaceNote(Session, last.Key, last.Index)),
                SelKind.ConstructionPlane => PlaneRef.OfConstruction(last.Key),
                SelKind.OriginPlane => last.Key switch { "XZ" => PlaneRef.XZ, "YZ" => PlaneRef.YZ, _ => PlaneRef.XY },
                _ => null,
            } : null,
            PropSubtype.AxisSelection => sel.LastOrDefault() is { } la ? la.Kind switch
            {
                SelKind.Edge when la.Topo != null => AxisRef.OfEdge(la.Key, la.Topo.Value),
                SelKind.Face when la.Topo != null => AxisRef.OfFace(la.Key, la.Topo.Value),
                SelKind.ConstructionAxis => new AxisRef { Kind = AxisRefKind.Construction, FeatureId = la.Key },
                SelKind.OriginAxis => la.Key switch { "X" => AxisRef.X, "Y" => AxisRef.Y, _ => AxisRef.Z },
                SelKind.SketchCurve => AxisRef.OfSketchLine(la.Key, la.Index),
                _ => null,
            } : null,
            PropSubtype.PathSelection => BuildPath(sel),
            _ => null,
        };
        // Faces picked for a profile input become face profiles.
        if (p.Meta.Subtype == PropSubtype.ProfileSelection && f is ProfileFeature pf)
            pf.FaceProfiles = sel.Where(s => s.Kind == SelKind.Face && s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        if (value == null) return;
        // The preview consumed picked bodies (Combine's tools, removed bodies): the evaluation dropped them from the
        // selection, but they are still the input — keep it.
        if (value is List<string> left && p.Get(f) is List<string> had && left.Count < had.Count && left.All(had.Contains)
            && had.Except(left).All(k => !Session.State.HasBody(k)))
            return;
        // A one-item input keeps the newest pick, then the dialog moves on to its next empty input. (Whatever the
        // input holds: a body, a sketch outline, a sketch line. The pick before it is let go, with no word about
        // one too many: SyncSelectionFromProp below takes it out of the selection too.)
        bool single = p.Meta.Single && value is System.Collections.IList { Count: > 0 } or PathRef { CurveIds.Count: > 0 };
        if (single && value is List<string> keys && keys.Count > 1) value = new List<string> { keys[^1] };
        if (single && value is List<ProfileRef> outlines && outlines.Count > 1) value = new List<ProfileRef> { outlines[^1] };
        if (single && value is PathRef lines && lines.CurveIds.Count + lines.Edges.Count > 1)
        {
            // The newest sketch curve picked (of whichever sketch: BuildPath keeps to the first sketch's).
            var newest = sel.LastOrDefault(i => i.Kind == SelKind.SketchCurve);
            if (newest != null) value = new PathRef { SketchId = newest.Key, CurveIds = new List<int> { newest.Index } };
        }
        p.Set(f, value);
        edit.Preview();
        if (!single) return;
        if (Dialog.NextEmptyInput(p) is { } next) { Props.ActiveSelectionProp = next; SelectionInputChanged(); }
        else SyncSelectionFromProp(p, f);
    }

    /// <summary>Sweep path from the selection: the sketch curves of the first sketch picked, plus any model edges.</summary>
    private static PathRef BuildPath(IReadOnlyList<SelItem> sel)
    {
        var path = new PathRef();
        var curves = sel.Where(s => s.Kind == SelKind.SketchCurve).ToList();
        if (curves.Count > 0) { path.SketchId = curves[0].Key; path.CurveIds = curves.Where(c => c.Key == curves[0].Key).Select(c => c.Index).ToList(); }
        path.Edges = sel.Where(s => s.Kind == SelKind.Edge && s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        return path;
    }

    // ---------------- IUiHost ----------------

    public void Report(ReportLevel level, string message) { _status = (level, message, Ui.In.Time); _redraw = true; }
    public void ShowFeatureDialog(FeatureEditSession session) { Dialog.Open(session); _redraw = true; }
    public void EnterSketch(string sketchFeatureId) { Workspace = Workspace.Design; View3D?.EnterSketch(sketchFeatureId); _redraw = true; }
    public void ExitSketch() { View3D?.ExitSketch(); _redraw = true; }
    public void Redraw() => _redraw = true;
    public void HomeView() { View3D?.HomeWhenShown(); _redraw = true; }
    public void LookFrom(TarazedCad.Mathematics.Vec3d eyeDirection, double zoom = 1) { View3D?.LookFromWhenShown(eyeDirection, zoom); _redraw = true; }

    public bool OpenWorkspaceNamed(string name)
    {
        if (Enum.TryParse<Workspace>(name, ignoreCase: true, out var own)) { OpenWorkspace(own); return true; }
        var def = UiRegistry.Workspaces.FirstOrDefault(w => string.Equals(w.Key, name, StringComparison.OrdinalIgnoreCase) || string.Equals(w.Label, name, StringComparison.OrdinalIgnoreCase));
        if (def == null || !FeatureSets.WorkspaceOn(def.Key)) return false;
        OpenWorkspace(Workspace.Design, def.Key);
        return true;
    }

    public bool Confirm(string title, string message, string acceptLabel = "OK")
    {
        if (_agreed == (title, message)) { _agreed = null; return true; }
        var answer = TarazedCad.Platform.Dialogs.NativeDialogs.Confirm(title, message, acceptLabel, "Cancel");
        // No native box, but a platform that asks in its own time: this call ends as "not agreed"; if the answer is
        // yes, the same call is made again and finds its question answered.
        if (answer == null && Platform is ILaterDialogs later && _currentCall is { } call &&
            later.ConfirmLater(title, message, acceptLabel, () =>
            {
                _agreed = (title, message);
                try { Call(call.Op, call.Args, call.Invoke); }
                finally { _agreed = null; }
            })) return false;
        if (answer == null) Report(ReportLevel.Warning, "No confirmation dialog is available here: save the design first, then try again.");
        return answer == true;
    }

    public string? PickFile(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName = null)
    {
        var path = Platform.FileDialog(title, save, filters, defaultName, out var available);
        if (available) return path;
        // No native dialog: the operator is re-run with the chosen path, from the platform's own picker if it has
        // one that answers later (a browser's), otherwise from the in-app browser.
        if (_currentCall is { } call)
        {
            void Rerun(string chosen)
            {
                var args = new Dictionary<string, object?>(call.Args) { ["file_path"] = chosen };
                Call(call.Op, args, invoke: false);
            }
            if (Platform is ILaterDialogs later && later.PickFileLater(title, save, filters, defaultName, Rerun)) return null;
            FileBrowser.Open(title, save, filters, defaultName, Rerun);
        }
        return null;
    }

    public FileBrowserOverlay FileBrowser => _fileBrowser ??= new FileBrowserOverlay(this);
    private FileBrowserOverlay? _fileBrowser;

    /// <summary>Document Settings are a node of the Browser (Design workspace): switch there and expand it.</summary>
    /// <param name="section">A section to open as well, by its panel's id: "features".</param>
    public void ShowDocumentSettings(string? section = null)
    {
        if (Workspace != Workspace.Design) Workspace = Workspace.Design;
        (_editors[SpaceType.Browser] as Editors.BrowserEditor)?.ExpandDocumentSettings(section);
        RequestRedraw();
    }
    /// <summary>The sheet metal rules are a node of the Browser, changed in place: switch there, open it, and show the named rule's values.</summary>
    public void ShowSheetRules(string? name)
    {
        if (Workspace != Workspace.Design) Workspace = Workspace.Design;
        Prefs.LeftEditor = SpaceType.Browser;
        (_editors[SpaceType.Browser] as Editors.BrowserEditor)?.ExpandSheetRules(name);
        RequestRedraw();
    }
    public void ShowProperties() { Prefs.RightDockOpen = true; Prefs.RightEditor = SpaceType.Properties; RequestRedraw(); }
    /// <summary>
    /// Opens the Appearance section of the selected body's properties (A, the context menus, the Render toolbar). The
    /// section only exists while a body or face is selected; with nothing selected this says so.
    /// </summary>
    public void ShowAppearance()
    {
        Prefs.RightDockOpen = true; Prefs.RightEditor = SpaceType.Properties;
        if (Session.Selection.OfKind(SelKind.Body, SelKind.Face).Any()) ExpandAppearance = true;
        else Session.Report(ReportLevel.Info, "Select a body or face to change its appearance.");
        RequestRedraw();
    }

    /// <summary>Set by <see cref="ShowAppearance"/>: the Properties panel opens its Appearance section once.</summary>
    public bool ExpandAppearance { get; set; }
    public void ShowHistory() { Prefs.BottomDockOpen = true; Prefs.BottomEditor = SpaceType.History; RequestRedraw(); }
    public void ShowConsole() { Prefs.BottomDockOpen = true; Prefs.BottomEditor = SpaceType.Console; RequestRedraw(); }
    public void RenderViewDirty() => RenderView.MarkDirty();

    public void Quit() { QuitRequested = true; Prefs.Save(); Platform.RequestClose(); }

    // ---------------- context menus ----------------

    /// <summary>
    /// Right-click menu of a feature, shared by the timeline and the Browser. Every entry is an operator call, except
    /// Rename, which opens the rename popup drawn by Chrome.cs (DrawRenamePopup).
    /// </summary>
    public IReadOnlyList<MenuEntry> FeatureContextMenu(Feature f)
    {
        var doc = Session.Doc;
        var idx = doc.IndexOf(f.Id);
        var list = new List<MenuEntry>
        {
            new("Edit Feature", () => Call("timeline.edit_feature", new() { ["feature"] = f.Id }, invoke: true), "edit"),
        };
        if (f is ProfileFeature pf && pf.Profiles.Count > 0)
            list.Add(new("Edit Profile Sketch", () => Call("sketch.edit", new() { ["sketch"] = pf.Profiles[0].SketchId }), "sketch"));
        // A Flat Pattern: written out as DXF from here (the same command as File > Export and SHEET METAL have), and its report.
        if (f is SheetFlatPatternFeature)
        {
            list.Add(new("Export Flat Pattern (DXF)…", () => Call("export.flat_pattern", new() { ["feature"] = f.Id }, invoke: true), "dxf_export"));
            list.Add(new("Flat Pattern Report", () => Call("sheet.flat_report", new() { ["feature"] = f.Id }), "sheet_flat_pattern"));
        }
        // Feature-specific commands (a KiCad board's Update from File).
        if (f is IFeatureCommands fc)
            foreach (var (label, op, icon) in fc.Commands) list.Add(new(label, () => Call(op, new() { ["feature"] = f.Id }), icon));
        list.Add(new("Rename", () => { _renameFeature = f.Id; _renameText = f.Name; Ui.FocusText("featrename", f.Name); }, "rename"));
        list.Add(new(f.Suppressed ? "Unsuppress Feature" : "Suppress Feature", () => Call("timeline.suppress", new() { ["feature"] = f.Id, ["suppress"] = !f.Suppressed }), "suppress"));
        // The marker sits between features: position idx + 1 keeps this feature and rolls back everything after it.
        list.Add(new("Roll Timeline Here", () => Call("timeline.move_marker", new() { ["position"] = idx + 1 }), "marker"));
        list.Add(Editors.ConfigUi.FeatureMenu(this, f));
        list.Add(MenuEntry.Separator);
        list.Add(new("Delete", () => Call("timeline.delete_feature", new() { ["feature"] = f.Id }), "delete"));
        return list;
    }

    private string? _renameFeature;
    private string _renameText = "";
}
