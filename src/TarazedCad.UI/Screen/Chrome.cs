using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Host;
using TarazedCad.Rendering;

namespace TarazedCad.UI.Screen;

// The window's "chrome": everything around the 3D view. Frame() lays the window out top to bottom every frame:
//   app bar   (logo, File/Edit/View/Help menus, save/undo/redo, document title, configuration switcher, Properties)
//   toolbar   (workspace switcher, then the workspace's command groups from UiRegistry)
//   main      (left dock = Browser, centre = viewport / render / drawing canvas, right dock = Properties,
//              bottom dock = History / Configurations / Console / Info tabs, with draggable splitters between)
//   timeline  (Design workspace only)
// then the overlays (toast, About, shortcuts, file browser, rename popup), and last the keyboard shortcuts.
public sealed partial class Workbench
{
    private float _dragSplitStart; private int _dragSplit; // 1 left, 2 right, 3 bottom
    private float _dragSplitOrig;
    private bool _showAbout, _showShortcuts, _showWelcome, _aboutDetails;

    /// <summary>Draws and processes one UI frame for the whole window.</summary>
    public void Frame(Rect screen)
    {
        // A slow action runs once its message has been on screen for a frame (the window cannot repaint while it runs).
        if (_busy is { Shown: true } busy) { _busy = null; busy.Action(); }
        // Actions posted by widgets during the last frame run here, before anything is drawn, so no panel is half
        // drawn from the old document and half from the new one.
        TabsBeginFrame(); // Workbench.Tabs.cs
        while (_posted.TryDequeue(out var posted)) posted();
        var t = Ui.Theme;
        // What the open workspace shows of the add-on lanes: the design's views show the design alone.
        if (Session.ShownLane != Lane) { Session.ShownLane = Lane; View3D?.SceneChanged(); }
        Ui.P.FillRect(screen, t.Panel);
        var (appBar, rest) = screen.SplitY(t.AppBarHeight);
        // The row of tabs (a window with several designs; the browser page has none), and under it, only while the
        // window was asked to close with unsaved designs, the bar that asks what to do with them.
        var (tabs, afterTabs) = rest.SplitY(TabStripHeight);
        var (quitBar, afterQuit) = afterTabs.SplitY(QuitBarHeight);
        // The first-start line of the library (desktop), until its folder is chosen (Workbench.Library.cs).
        var (libraryBar, afterLibrary) = afterQuit.SplitY(LibraryBarHeight);
        rest = afterLibrary;
        var (toolbar, rest2) = rest.SplitY(t.ToolbarHeight);
        // The timeline belongs to workspaces that work on the design. One whose main panel stands in place of the 3D
        // view has no history of features to show.
        bool history = Workspace == Workspace.Design && !(Addon is { } open && UiRegistry.Panels(open.Key).Any(p => p.Dock == "main"));
        var timeline = rest2.TakeBottom(t.TimelineHeight);
        var main = rest2.CutBottom(history ? t.TimelineHeight : 0);
        if (!history) timeline = Rect.Empty;

        // Drawing order is stacking order: later calls paint over earlier ones (dialogs over the viewport, overlays over
        // everything); input overlap is settled by the layers they Block (see Ui).
        KeysForQuestion();
        DrawAppBar(appBar);
        if (Documents != null) DrawTabStrip(tabs);
        if (QuitBarHeight > 0) DrawQuitBar(quitBar);
        if (LibraryBarHeight > 0) DrawLibraryBar(libraryBar);
        DrawToolbar(toolbar);
        DrawMain(main);
        if (!timeline.IsEmpty) Timeline.Draw(timeline);
        DrawToast(_centerArea);
        if (_showWelcome) DrawWelcome(screen);
        if (_showAbout) DrawAbout(screen);
        if (_showShortcuts) DrawShortcuts(screen);
        _fileBrowser?.Draw(screen);
        DrawRenamePopup(screen);
        DrawQuestion(screen);
        // Last, so the text fields and dialogs drawn above have already taken the keys they use.
        HandleGlobalKeys();
        if (_busy is { } b)
        {
            DrawBusy(screen, b.Message);
            _busy = (b.Message, b.Action, true);
            RequestRedraw();
        }
    }

    // Slow action waiting to run: Shown turns true once a frame with its message has been drawn, and the next frame
    // runs it (at the top of Frame).
    private (string Message, Action Action, bool Shown)? _busy;

    /// <summary>Runs a slow action (seconds) after one frame that shows <paramref name="message"/>, so the menu that started it closes first.</summary>
    public void RunBusy(string message, Action action) { _busy = (message, action, false); RequestRedraw(); }

    private void DrawBusy(Rect screen, string message)
    {
        var t = Ui.Theme; var p = Ui.P;
        float w = Math.Min(screen.W - 40, p.MeasureText(message).X + 56);
        var r = new Rect(screen.CenterX - w / 2, screen.CenterY - 22, w, 44);
        p.Shadow(r, 8, 18, t.Shadow);
        p.FillRoundRect(r, 8, t.FloatingPanel);
        p.StrokeRoundRect(r, 8, 1, t.PanelBorder);
        Icons.Draw(p, "history", new Rect(r.X + 14, r.CenterY - 9, 18, 18), t.Accent);
        p.TextIn(message, new Rect(r.X + 40, r.Y, r.W - 48, r.H), t.Text);
    }

    // ---------------- app bar ----------------

    private int _logoTexture, _logoTextureSize;

    /// <summary>The application icon (its own blue tile), from the embedded image nearest the device size.</summary>
    private void DrawLogo(IPainter p, Rect logo)
    {
        var img = AppIcon.AtLeast(logo.W * p.Scale);
        if (img == null)
        {
            p.FillRoundRect(logo, 5, Ui.Theme.Accent);
            p.TextIn("T", logo, Col.White, HAlign.Center, FontSize.Large);
            return;
        }
        // Uploaded to the GPU once, and again only when the display scale picks another image size.
        if (_logoTexture == 0 || _logoTextureSize != img.Width)
        {
            _logoTexture = p.UpdateTexture(_logoTexture, img.Rgba, img.Width, img.Height);
            _logoTextureSize = img.Width;
        }
        p.Image(_logoTexture, logo, 0, 0, 1, 1, Col.White);
    }

    private void DrawAppBar(Rect r)
    {
        var t = Ui.Theme; var p = Ui.P;
        p.FillRect(r, t.AppBar);
        p.FillRect(r.TakeBottom(1), t.PanelBorder);
        float x = r.X + 6;
        // Logo.
        var logo = new Rect(x, r.Y + 5, r.H - 10, r.H - 10);
        DrawLogo(p, logo);
        x = logo.Right + 8;
        // Create and Modify live in the Design workspace's toolbar (and right-click menu), not in the app bar.
        foreach (var (menu, label) in new[] { ("file", "File"), ("edit", "Edit"), ("view", "View"), ("help", "Help") })
        {
            var w = p.MeasureText(label).X + 18;
            var br = new Rect(x, r.Y + 4, w, r.H - 8);
            if (Ui.Button(br, label, style: ButtonStyle.Flat, idOverride: "appmenu:" + menu))
                Ui.OpenMenu("menu:" + menu, new Vec2f(br.X, br.Bottom + 2), BuildMenu(menu));
            x += w + 2;
        }
        x += 8;
        p.FillRect(new Rect(x, r.Y + 8, 1, r.H - 16), t.Separator);
        x += 8;
        // Quick-access buttons; undo/redo name the step they would undo or redo in their tooltips.
        foreach (var (icon, op, tip) in new[] { ("save", "wm.save", "Save (Ctrl+S)"), ("undo", "ed.undo", "Undo (Ctrl+Z)"), ("redo", "ed.redo", "Redo (Ctrl+Y)") })
        {
            // Undo and redo are the open workspace's own: its steps, not the other workspace's.
            var enabled = op != "ed.undo" || Session.CanUndo;
            if (op == "ed.redo") enabled = Session.CanRedo;
            var tipText = op == "ed.undo" && Session.UndoLabel != null ? $"Undo {Session.UndoLabel} (Ctrl+Z)" : op == "ed.redo" && Session.RedoLabel != null ? $"Redo {Session.RedoLabel} (Ctrl+Y)" : tip;
            if (Ui.IconButton(new Rect(x, r.Y + 5, r.H - 10, r.H - 10), icon, tipText, enabled: enabled)) Call(op, invoke: true);
            x += r.H - 8;
        }
        // Document title (centre).
        var title = (Session.Doc.Name.Length > 0 ? Session.Doc.Name : "Untitled") + (Session.IsDirty ? " *" : "") +
                    (Session.History.Find(Session.History.HeadId)?.Version is { } v ? $"  ·  {v}" : "");
        p.TextIn(title, new Rect(r.CenterX - 200, r.Y, 400, r.H), t.AppBarText, HAlign.Center);
        DrawConfigurationSwitcher(r, r.CenterX + Math.Min(p.MeasureText(title).X, 400) / 2); // Workbench.Configurations.cs
        Platform.SetTitle($"{title} — TarazedCad");
        // Right side: the Properties panel toggle (Console, History and Parameters are tabs of the bottom panel; the
        // Appearance library opens with A or from the right panel's picker).
        float rx = r.Right - 6 - (r.H - 8);
        if (Ui.IconButton(new Rect(rx, r.Y + 5, r.H - 10, r.H - 10), "gear", "Properties panel"))
        {
            Prefs.RightDockOpen = !Prefs.RightDockOpen;
            Prefs.RightEditor = SpaceType.Properties;
        }
    }


    /// <summary>Builds a menu from the registry; operator entries poll for enablement and show shortcuts.</summary>
    /// <remarks>
    /// Menus are data (UiRegistry.Menu: label, operator id, arguments), rebuilt each time a menu opens. Each entry's
    /// action is a closure that calls the operator; the entry is greyed when its Poll says no. Entries whose operator
    /// is not registered are left out.
    /// </remarks>
    public List<MenuEntry> BuildMenu(string id)
    {
        var list = new List<MenuEntry>();
        int leftOut = 0;
        foreach (var m in UiRegistry.Menu(id))
        {
            if (m.Separator) { list.Add(MenuEntry.Separator); continue; }
            if (m.SubMenu != null)
            {
                var children = BuildMenu(m.SubMenu);
                // (A submenu whose every command this platform lacks goes with them.)
                if (children.Count == 0 && UiRegistry.Menu(m.SubMenu).Any(c => c.OperatorId != null && !Offered(c.OperatorId))) { leftOut++; continue; }
                list.Add(new MenuEntry(m.Label, Children: children)); continue;
            }
            if (m.OperatorId == null) continue;
            // The library's commands are the desktop window's: where there is no library (the browser page) they are
            // not listed, and where there is one Save a Copy in Library stands in place of Save As.
            if (m.OperatorId.StartsWith("library.", StringComparison.Ordinal) && Library == null) continue;
            if (m.OperatorId == "wm.save_as" && Library != null) continue;
            var info = OperatorRegistry.Find(m.OperatorId);
            if (info == null) continue;
            // A command this platform cannot do (PlatformLimits: the browser version's Quit, 3D Print...) is not listed.
            if (!Offered(m.OperatorId)) { leftOut++; continue; }
            var args = m.Args?.ToDictionary(k => k.Key, k => k.Value);
            // The shortcut shown is the first key binding of the operator without arguments of its own.
            // (Save a Copy in Library is what Ctrl+Shift+S, Save As's key, does in a window with a library.)
            var keyOf = m.OperatorId == "library.save_copy" ? "wm.save_as" : m.OperatorId;
            var shortcut = PlatformLimits.Shown(UiRegistry.KeyMap.FirstOrDefault(k => k.OperatorId == keyOf && k.Args == null)?.Chord);
            Action click = () => Call(m.OperatorId, args, invoke: true);
            // Slow commands (a Busy message in the registry) run one frame later behind a "working" card.
            if (m.Busy != null) { var run = click; click = () => RunBusy(m.Busy, run); }
            list.Add(new MenuEntry(m.Label, click, m.Icon ?? info.Icon, shortcut, Enabled: PollOk(m.OperatorId),
                Tooltip: PlatformLimits.WhyNot(m.OperatorId) ?? m.Tooltip ?? (info.Description.Length > 0 ? info.Description : null)));
        }
        // Where commands were left out, no separator is left standing first, last or beside another.
        if (leftOut > 0)
        {
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i].IsSeparator && (i == 0 || i == list.Count - 1 || list[i - 1].IsSeparator)) list.RemoveAt(i);
            while (list.Count > 0 && list[^1].IsSeparator) list.RemoveAt(list.Count - 1);
        }
        // Open Recent goes third in the File menu (after New and Open), listing up to 10 files that still exist.
        if (id == "file" && Prefs.RecentFiles.Count > 0)
        {
            list.Insert(2, new MenuEntry("Open Recent", Children: Prefs.RecentFiles.Where(File.Exists).Take(10)
                .Select(f => new MenuEntry(Path.GetFileName(f), () => Call("wm.open", new() { ["file_path"] = f }), "file", Tooltip: f)).ToList()));
        }
        if (id == "help")
        {
            list.Clear();
            list.Add(new MenuEntry("Welcome", () => ShowWelcomeDialog(), "info"));
            // (Only where the platform offers it now: a page the browser says can be installed. Never on the desktop.)
            if (Offered(PlatformLimits.InstallOperator))
                list.Add(new MenuEntry("Install TarazedCad...", WelcomeInstall, "install", Tooltip: "Install TarazedCad as an app of its own: its own window, and an icon among your apps."));
            list.Add(new MenuEntry("Keyboard Shortcuts", () => _showShortcuts = true, "menu"));
            list.Add(new MenuEntry("About TarazedCad", ShowAboutDialog, "info"));
        }
        return list;
    }

    /// <summary>
    /// Whether the command is offered at all. One this platform cannot do (PlatformLimits.WhyNot: nothing on the
    /// desktop; in the browser version Quit, 3D Print, Render Animation, Render Benchmark), and one whose feature set
    /// is switched off (Settings > Features), is left out of the menus and the toolbars; reached another way (the
    /// command search, a key, a line in the Console) it still answers with its reason.
    /// </summary>
    public static bool Offered(string op) => PlatformLimits.WhyNot(op) == null && FeatureSets.WhyOff(op) == null;

    /// <summary>
    /// The workspace switcher's list: Design, then Render and Drawing and the add-ons' workspaces, each only while its
    /// feature set is on (Settings > Features).
    /// </summary>
    internal List<MenuEntry> WorkspaceMenu()
    {
        var addon = Addon;
        var list = new List<MenuEntry> { new("Design", () => OpenWorkspace(Workspace.Design), "box", Checked: Workspace == Workspace.Design && addon == null) };
        if (FeatureSets.WorkspaceOn("Render")) list.Add(new MenuEntry("Render", () => OpenWorkspace(Workspace.Render), "render", Checked: Workspace == Workspace.Render));
        if (FeatureSets.WorkspaceOn("Drawing")) list.Add(new MenuEntry("Drawing", () => OpenWorkspace(Workspace.Drawing), "drawing_sheet", Checked: Workspace == Workspace.Drawing));
        list.AddRange(UiRegistry.Workspaces.Where(w => FeatureSets.WorkspaceOn(w.Key)).Select(w =>
            new MenuEntry(w.Label, () => OpenWorkspace(Workspace.Design, w.Key), w.Icon, Checked: addon?.Key == w.Key)));
        return list;
    }

    /// <summary>A workspace's toolbar groups as they are shown: each with the commands that exist and are offered here; a group with none left is not there.</summary>
    internal List<(string Name, int Shown, List<string> Operators)> ToolbarGroups(string workspace) =>
        UiRegistry.Toolbar(workspace).Select(g => (g.Name, g.Shown, Operators: g.Operators.Where(o => OperatorRegistry.Find(o) != null && Offered(o)).ToList()))
            .Where(g => g.Operators.Count > 0).ToList();

    public bool PollOk(string op) => PollOk(op, out _);

    /// <summary>Whether the operator can run now; <paramref name="why"/> is its reason when not (shown on greyed-out commands).</summary>
    public bool PollOk(string op, out string? why)
    {
        why = PlatformLimits.WhyNot(op) ?? FeatureSets.WhyOff(op);
        if (why != null) return false;
        try
        {
            // A throwaway instance just for its Poll; the toolbar asks this for every button every frame.
            var o = OperatorRegistry.Create(op);
            if (o.Poll(new OpContext(Session))) return true;
            why = o.PollMessage;
            return false;
        }
        catch (KeyNotFoundException) { return false; }
    }

    // ---------------- toolbar ----------------

    private void DrawToolbar(Rect r)
    {
        var t = Ui.Theme; var p = Ui.P;
        p.FillRect(r, t.Toolbar);
        p.FillRect(r.TakeBottom(1), t.PanelBorder);
        // Workspace switcher.
        var ws = new Rect(r.X + 8, r.Y + 10, 120, r.H - 20);
        var addon = Addon;
        var wsLabel = InSketch ? "SKETCH" : addon != null ? addon.Label.ToUpperInvariant() : Workspace.ToString().ToUpperInvariant();
        var wsIcon = InSketch ? "sketch" : addon != null ? addon.Icon : Workspace == Workspace.Render ? "render" : Workspace == Workspace.Drawing ? "drawing_sheet" : "box";
        ws = new Rect(ws.X, ws.Y, Math.Max(120, p.MeasureText(wsLabel).X + 52), ws.H);
        if (Ui.Button(ws, wsLabel, wsIcon, ButtonStyle.Normal, !InSketch, "Switch workspace", idOverride: "workspace"))
            Ui.OpenMenu("ws", new Vec2f(ws.X, ws.Bottom + 2), WorkspaceMenu(), 160);
        float x = ws.Right + 14;
        // Editing a sketch has its own toolbar (sketch tools, constraints, Finish Sketch) in place of Design's.
        string wsKey = InSketch ? "Sketch" : Workspace == Workspace.Render ? "Render" : Workspace == Workspace.Drawing ? "Drawing" : addon?.Key ?? "Design";
        if (wsKey == "Render") { DrawRenderToolbar(new Rect(x, r.Y, r.Right - x, r.H)); return; }
        // Fusion-style groups: the first few commands of a group as big icon buttons, the group's name below them as
        // a dropdown with all of its commands. Groups that no longer fit the window width are left out.
        foreach (var g in ToolbarGroups(wsKey))
        {
            var ops = g.Operators;
            // How many of the group's commands get a button of their own (the rest are only in its dropdown).
            int shown = g.Shown > 0 ? g.Shown : g.Name switch { "CREATE" => InSketch ? 6 : 4, "MODIFY" => InSketch ? 3 : 4, "CONSTRAINTS" => 6, "FINISH" => 1, "VIEWS" => 7, "ANNOTATE" => 5, _ => Math.Min(2, ops.Count) };
            shown = Math.Min(shown, ops.Count);
            float bw = g.Name == "FINISH" ? 92 : 46;
            var groupW = Math.Max(shown * bw, p.MeasureText(g.Name + " ▾", FontSize.Small).X + 14);
            if (x + groupW > r.Right - 10) break;
            for (int i = 0; i < shown; i++)
            {
                var info = OperatorRegistry.Find(ops[i])!;
                var br = new Rect(x + (groupW - shown * bw) / 2 + i * bw, r.Y + 4, bw - 2, r.H - 24);
                var enabled = PollOk(info.IdName, out var why);
                var label = g.Name == "FINISH" ? "FINISH SKETCH" : "";
                // Tooltip: label (shortcut), description, and when greyed the operator's reason from Poll.
                var tip = info.Label + (PlatformLimits.Shown(info.Shortcut) is { } keys ? $" ({keys})" : "") + (info.Description.Length > 0 ? "\n" + info.Description : "")
                          + (!enabled && why != null ? "\n" + why : "");
                // A tool button stays highlighted while its interactive tool is running in the viewport or drawing.
                // (So does a command still waiting for clicks in the view: Place Reading.)
                bool activeTool = View3D?.ActiveToolId == info.IdName || (Workspace == Workspace.Drawing && Drawings.ActiveToolId == info.IdName)
                                  || Session.ActiveModal?.Info.IdName == info.IdName;
                if (g.Name == "FINISH")
                {
                    if (Ui.Button(br, "", info.Icon, ButtonStyle.Toolbar, enabled, tip, idOverride: "tb:" + info.IdName)) Call(info.IdName, invoke: true);
                    p.TextIn("FINISH SKETCH", new Rect(br.X, br.Bottom - 16, br.W, 14), Ui.Theme.Success, HAlign.Center, FontSize.Small);
                }
                else if (Ui.Button(br, label, info.Icon, ButtonStyle.Toolbar, enabled, tip, activeTool, idOverride: "tb:" + info.IdName)) Call(info.IdName, invoke: true);
            }
            // Group label with dropdown of all commands.
            var lr = new Rect(x, r.Bottom - 20, groupW - 2, 16);
            var lid = Ui.Id("tbg:" + g.Name);
            var (hov, _, clicked) = Ui.Behavior(lid, lr);
            if (hov) p.FillRoundRect(lr, 3, t.ButtonHover);
            p.TextIn(g.Name + " ▾", lr, t.ToolbarGroupLabel, HAlign.Center, FontSize.Small);
            // A group may register its own dropdown (toolbar.<workspace>.<group>), e.g. Construct's kinds of plane.
            var dropdown = $"toolbar.{wsKey}.{g.Name}";
            if (clicked && UiRegistry.Menu(dropdown).Count > 0) Ui.OpenMenu("tbgm:" + g.Name, new Vec2f(lr.X, lr.Bottom + 2), BuildMenu(dropdown), 200);
            else if (clicked)
                Ui.OpenMenu("tbgm:" + g.Name, new Vec2f(lr.X, lr.Bottom + 2), ops.Select(o =>
                {
                    var info = OperatorRegistry.Find(o)!;
                    var ok = PollOk(o, out var why);
                    return new MenuEntry(info.Label, () => Call(o, invoke: true), info.Icon, PlatformLimits.Shown(info.Shortcut), ok,
                        Tooltip: !ok && why != null ? why : info.Description.Length > 0 ? info.Description : null);
                }).ToList(), 200);
            x += groupW + 10;
            p.FillRect(new Rect(x - 6, r.Y + 10, 1, r.H - 20), t.Separator);
        }
    }

    /// <summary>
    /// The Render workspace's toolbar, built here rather than from the registry: style, appearance, settings, render,
    /// save image, animation.
    /// </summary>
    private void DrawRenderToolbar(Rect r)
    {
        var t = Ui.Theme;
        float x = r.X;
        void Btn(string icon, string label, string tip, Action a, bool enabled = true, bool sel = false)
        {
            var br = new Rect(x, r.Y + 4, 64, r.H - 8);
            if (Ui.Button(br, label, icon, ButtonStyle.Toolbar, enabled, tip, sel, idOverride: "rtb:" + label)) a();
            x += 66;
        }
        Btn("render_style", "Style", "Realistic, Clay, Cartoon, Technical, Blueprint or Sketch (and render settings)", () =>
        {
            ShowProperties();
            var cur = Session.Doc.Render.Style;
            Ui.OpenMenu("render-style", new Vec2f(r.X + 2, r.Bottom), Enum.GetValues<RenderStyle>().Select(st => new MenuEntry(st.ToString(), () =>
            {
                Session.Doc.Render.Style = st;
                Session.Commit("Render style");
                RenderView.SettingsChanged();
            }, Checked: st == cur, Tooltip: st.Describe())).ToList(), 200);
        });
        Btn("appearance", "Appearance", "Appearance of the selected bodies, in their properties (A)", ShowAppearance);
        Btn("light", "Settings", "Render settings: style, quality, environment, brightness; Advanced", ShowProperties);
        x += 10; Ui.P.FillRect(new Rect(x - 6, r.Y + 10, 1, r.H - 20), t.Separator);
        // (Greyed out, with the reason, where the path tracer cannot run: a browser page. On the desktop it always can.)
        var noRender = PlatformLimits.WhyNot("render.start");
        Btn(RenderView.IsRendering ? "suppress" : "render", RenderView.IsRendering ? "Stop" : "Render", noRender ?? "Start/stop the render (F12)", () => { if (RenderView.IsRendering) RenderView.Stop(); else RenderView.Start(final: true); }, noRender == null);
        Btn("save", "Save Image", "Save the render as PNG", () => Call("render.save_image", invoke: true), RenderView.HasImage);
        // (Where animations cannot be rendered, the browser version, the button that leads to them is not shown.)
        if (Offered("render.animation"))
            Btn("motion", "Animation", "Turntable, exploded-view and joint-motion videos (Animation panel)", () => { Prefs.RightDockOpen = true; Prefs.RightEditor = SpaceType.Properties; });
        x += 10;
        Ui.P.TextIn(RenderView.StatusText, new Rect(x, r.Y, r.Right - x - 10, r.H), t.TextDim, HAlign.Left, FontSize.Small);
    }

    // ---------------- docks ----------------

    private void DrawMain(Rect r)
    {
        var t = Ui.Theme;
        // The Browser (left panel) belongs to Design; Render and Drawing use the full width.
        bool browser = Workspace == Workspace.Design;
        // An add-on workspace (Flow) keeps its own dock sizes and shows its own panels in them.
        var addon = Addon;
        var lay = addon != null ? LayoutOf(addon) : null;
        // Dock sizes from the preferences, kept within limits of the window. A closed bottom dock still shows its
        // 26 px tab strip. Without the Browser, left is -3 so that "left + 3" (the splitter) is zero.
        var left = lay?.LeftWidth ?? Prefs.LeftDockWidth;
        var bottom = lay != null ? (lay.BottomOpen ? lay.BottomHeight : 26) : Prefs.BottomDockOpen ? Prefs.BottomDockHeight : 26;
        var right = Prefs.RightDockOpen ? Prefs.RightDockWidth : 0;
        // (In a window too small for these limits the least sizes stand: the upper limit is never below the lower,
        // which Math.Clamp would refuse with an exception.)
        left = browser ? Math.Clamp(left, 160, Math.Max(160, r.W * (lay != null ? 0.5f : 0.4f))) : -3;
        right = Math.Clamp(right, 0, Math.Max(0, r.W * 0.45f));
        bottom = Math.Clamp(bottom, 26, Math.Max(26, r.H * 0.7f));

        // Left and right docks run the full height; the bottom dock spans only the centre column, under the view.
        // 3 px gaps between them are the splitters.
        var leftRect = new Rect(r.X, r.Y, left, r.H);
        var centerAll = Rect.FromLTRB(r.X + left + 3, r.Y, r.Right - (right > 0 ? right + 3 : 0), r.Bottom);
        var bottomRect = centerAll.TakeBottom(bottom);
        var center = centerAll.CutBottom(bottom + 3);
        var rightRect = right > 0 ? new Rect(r.Right - right, r.Y, right, r.H) : Rect.Empty;
        _centerArea = center;

        // Centre: 3D viewport or render view; or the main panel of an add-on workspace that has one.
        var mainPanel = addon != null ? UiRegistry.Panels(addon.Key).FirstOrDefault(p => p.Dock == "main") : null;
        if (mainPanel != null)
        {
            var editor = PanelEditor(mainPanel);
            Ui.P.PushClip(center);
            editor.Draw(center);
            Ui.P.PopClip();
            if (Ui.IsMouseOver(center)) _hoverEditor = editor;
        }
        else if (Workspace == Workspace.Render) RenderView.Draw(center);
        else if (Workspace == Workspace.Drawing) Drawings.Draw(center);
        else if (View3D != null) View3D.Draw(center);
        else Ui.P.GradientRect(center, t.ViewTop, t.ViewBottom);
        // The feature dialog floats over the viewport (layer 50), so it is drawn after it.
        if (Workspace == Workspace.Design && mainPanel == null) Dialog.Draw(center, View3D?.CubeCorner ?? Rect.Empty);

        if (addon != null)
        {
            DrawAddonDock(leftRect, addon, lay!, left: true);
            Splitter(new Rect(leftRect.Right, r.Y, 3, r.H), 1, true);
        }
        else if (browser)
        {
            if (Library != null) DrawLeftDockTabs(leftRect);
            else DrawDock(leftRect, SpaceType.Browser, "left", new[] { SpaceType.Browser });
            Splitter(new Rect(leftRect.Right, r.Y, 3, r.H), 1, true);
        }
        if (right > 0)
        {
            // The right panel is Properties (Parameters and History are tabs of the bottom panel; Appearance is a section of
            // the selected body's properties).
            Prefs.RightEditor = SpaceType.Properties;
            DrawDock(rightRect, SpaceType.Properties, "right", new[] { SpaceType.Properties });
            Splitter(new Rect(rightRect.X - 3, r.Y, 3, r.H), 2, true);
        }
        if (addon != null) DrawAddonDock(bottomRect, addon, lay!, left: false);
        else DrawBottomDock(bottomRect);
        Splitter(new Rect(bottomRect.X, bottomRect.Y - 3, bottomRect.W, 3), 3, false);
    }

    private AddonLayout LayoutOf(WorkspaceDef addon)
    {
        if (!_addonLayouts.TryGetValue(addon.Key, out var lay))
        {
            _addonLayouts[addon.Key] = lay = new AddonLayout();
            // A panel may ask for room: a list with many columns wants a wider dock than the Browser does.
            // (Under a main panel the bottom dock holds only the console: it starts lower.)
            if (Core.Registry.UiRegistry.Panels(addon.Key).Any(p => p.Dock == "main")) lay.BottomHeight = 190;
            foreach (var p in Core.Registry.UiRegistry.Panels(addon.Key).Where(p => p.Size > 0))
                if (p.Dock == "left") lay.LeftWidth = Math.Max(lay.LeftWidth, p.Size); else if (p.Dock == "bottom") lay.BottomHeight = Math.Max(lay.BottomHeight, p.Size);
        }
        return lay;
    }

    /// <summary>The editor that draws an add-on's panel: a chart panel or a sheet panel, made on first use.</summary>
    private Editor PanelEditor(PanelDef def)
    {
        string key = def.Workspace + "/" + def.Key;
        if (!_panelEditors.TryGetValue(key, out var e))
            _panelEditors[key] = e = def.Chart != null ? new Editors.ChartPanel(this, def.Workspace, def.Key) : new Editors.SheetPanel(this, def.Workspace, def.Key);
        return e;
    }

    /// <summary>
    /// The left dock of a window with a library: two tabs, Browser (the design's tree) and Library (the designs on
    /// disk), and the chosen one under them. The choice is kept in the preferences.
    /// </summary>
    private void DrawLeftDockTabs(Rect r)
    {
        var t = Ui.Theme;
        var header = r.TakeTop(28);
        Ui.P.FillRect(header, t.PanelHeader);
        Ui.P.FillRect(header.TakeBottom(1), t.PanelBorder);
        var choices = LeftDockChoices;
        if (!choices.Contains(Prefs.LeftEditor)) Prefs.LeftEditor = SpaceType.Browser;
        float x = header.X + 4;
        LeftDockTabRects.Clear();
        foreach (var st in choices)
        {
            var label = Editor.TitleOf(st);
            var w = Ui.P.MeasureText(label).X + 40;
            var br = new Rect(x, header.Y + 3, w, header.H - 3);
            LeftDockTabRects.Add((st, br));
            if (Ui.Button(br, label, Editor.IconOf(st), ButtonStyle.Tab, selected: Prefs.LeftEditor == st, idOverride: "ltab:" + st)) Prefs.LeftEditor = st;
            x += w + 2;
        }
        var editor = _editors[Prefs.LeftEditor];
        editor.DrawHeader(new Rect(x + 6, header.Y, header.Right - x - 10, header.H));
        var body = r.CutTop(28);
        Ui.P.PushClip(body);
        editor.Draw(body);
        Ui.P.PopClip();
        if (Ui.IsMouseOver(body)) _hoverEditor = editor;
    }

    /// <summary>Where the left dock's tabs were drawn (for tests).</summary>
    internal List<(SpaceType Editor, Rect Rect)> LeftDockTabRects { get; } = new();

    /// <summary>
    /// A dock of an add-on workspace: a row of tabs, the add-on's panels for that side first, then the program's own
    /// that are of use there (the Browser on the left; Console and Info below), and the chosen one under them. On the
    /// bottom dock a click on the open tab folds the dock down to its tab row, as in Design.
    /// </summary>
    private void DrawAddonDock(Rect r, WorkspaceDef addon, AddonLayout lay, bool left)
    {
        var t = Ui.Theme;
        var header = r.TakeTop(left ? 28 : 26);
        Ui.P.FillRect(header, t.PanelHeader);
        if (left) Ui.P.FillRect(header.TakeBottom(1), t.PanelBorder); else Ui.P.FillRect(header.TakeTop(1), t.PanelBorder);
        // Every tab of the dock: its name in the layout, its label, its icon, and the editor that draws it.
        var tabs = UiRegistry.Panels(addon.Key).Where(pd => pd.Dock == (left ? "left" : "bottom"))
            .Select(pd => (Key: pd.Key, Label: pd.Title, Icon: pd.Icon, Editor: PanelEditor(pd))).ToList();
        // (The Browser is the design's tree: a workspace whose main panel stands in place of the 3D view has no use for it.)
        bool noModel = UiRegistry.Panels(addon.Key).Any(pd => pd.Dock == "main");
        foreach (var st in left ? (noModel && tabs.Count > 0 ? Array.Empty<SpaceType>() : new[] { SpaceType.Browser }) : new[] { SpaceType.Console, SpaceType.Info })
            tabs.Add((st.ToString(), Editor.TitleOf(st), Editor.IconOf(st), _editors[st]));
        string? current = left ? lay.Left : lay.Bottom;
        if (current == null || tabs.All(tab => tab.Key != current)) current = tabs[0].Key;
        float x = header.X + 4;
        foreach (var tab in tabs)
        {
            var w = Ui.P.MeasureText(tab.Label).X + 44;
            var br = new Rect(x, header.Y + 2, w, header.H - 2);
            bool sel = tab.Key == current && (left || lay.BottomOpen);
            if (Ui.Button(br, tab.Label, tab.Icon, ButtonStyle.Tab, selected: sel, idOverride: "atab:" + (left ? "l:" : "b:") + tab.Key))
            {
                if (!left && sel) lay.BottomOpen = false;
                else { current = tab.Key; if (!left) lay.BottomOpen = true; }
            }
            x += w + 2;
        }
        if (left) lay.Left = current; else lay.Bottom = current;
        if (!left && !lay.BottomOpen) return;
        var editor = tabs.First(tab => tab.Key == current).Editor;
        editor.DrawHeader(new Rect(x + 10, header.Y, header.Right - x - 14, header.H));
        var body = r.CutTop(header.H);
        Ui.P.PushClip(body);
        editor.Draw(body);
        Ui.P.PopClip();
        if (Ui.IsMouseOver(body)) _hoverEditor = editor;
    }

    /// <summary>Shows a panel of the open add-on workspace (opens the bottom dock for one that lives there).</summary>
    public void ShowPanel(string key)
    {
        if (Addon is not { } addon || UiRegistry.Panels(addon.Key).FirstOrDefault(p => p.Key == key) is not { } def) return;
        var lay = LayoutOf(addon);
        if (def.Dock == "left") lay.Left = key; else if (def.Dock == "bottom") { lay.Bottom = key; lay.BottomOpen = true; }
        RequestRedraw();
    }

    /// <summary>
    /// A side dock: a 28 px header (title or editor picker, then the editor's own header widgets) above the editor,
    /// which draws clipped to the dock body.
    /// </summary>
    private void DrawDock(Rect r, SpaceType current, string id, SpaceType[] choices)
    {
        var t = Ui.Theme;
        var header = r.TakeTop(28);
        Ui.P.FillRect(header, t.PanelHeader);
        Ui.P.FillRect(header.TakeBottom(1), t.PanelBorder);
        Rect dd;
        if (choices.Length == 1)
        {
            // A dock with one editor (the Browser on the left) shows its title, no editor picker.
            current = choices[0];
            dd = new Rect(header.X + 4, header.Y + 3, Math.Min(Ui.P.MeasureText(Editor.TitleOf(current)).X + 8, header.W - 8), 22);
            Ui.P.TextIn(Editor.TitleOf(current), dd.Inset(4, 0), t.Text);
        }
        else
        {
            var names = choices.Select(Editor.TitleOf).ToList();
            var idx = Array.IndexOf(choices, current);
            dd = new Rect(header.X + 4, header.Y + 3, Math.Min(150, header.W - 8), 22);
            var ni = Ui.Dropdown(dd, "dock:" + id, idx, names);
            if (ni != idx && ni >= 0)
            {
                if (id == "left") Prefs.LeftEditor = choices[ni]; else Prefs.RightEditor = choices[ni];
                current = choices[ni];
            }
        }
        var editor = _editors[current];
        editor.DrawHeader(new Rect(dd.Right + 6, header.Y, header.Right - dd.Right - 10, header.H));
        var body = r.CutTop(28);
        Ui.P.PushClip(body);
        editor.Draw(body);
        Ui.P.PopClip();
        if (Ui.IsMouseOver(body)) _hoverEditor = editor;
    }

    /// <summary>Dock editor under the mouse this frame; it gets the first chance at keyboard shortcuts.</summary>
    private Editor? _hoverEditor;

    /// <summary>
    /// The bottom dock: a row of tabs (History, Configurations, Console, Info). Clicking the open tab folds the dock
    /// down to its tab row; clicking another switches to it and opens the dock.
    /// </summary>
    private void DrawBottomDock(Rect r)
    {
        DrawBottomDockTabs(r);
    }

    /// <summary>The bottom dock's tabs: a tab whose feature set is switched off (Configurations) is not there.</summary>
    internal List<SpaceType> BottomTabs() =>
        new[] { SpaceType.History, SpaceType.Configurations, SpaceType.Console, SpaceType.Info }.Where(st => FeatureSets.PanelOn(Editor.TitleOf(st))).ToList();

    private void DrawBottomDockTabs(Rect r)
    {
        var t = Ui.Theme;
        var header = r.TakeTop(26);
        Ui.P.FillRect(header, t.PanelHeader);
        Ui.P.FillRect(header.TakeTop(1), t.PanelBorder);
        float x = header.X + 4;
        foreach (var st in BottomTabs())
        {
            var label = Editor.TitleOf(st);
            var w = Ui.P.MeasureText(label).X + 44;
            var br = new Rect(x, header.Y + 2, w, header.H - 2);
            var sel = Prefs.BottomDockOpen && Prefs.BottomEditor == st;
            if (Ui.Button(br, label, Editor.IconOf(st), ButtonStyle.Tab, selected: sel, idOverride: "btab:" + st))
            {
                if (sel) Prefs.BottomDockOpen = false;
                else { Prefs.BottomDockOpen = true; Prefs.BottomEditor = st; }
            }
            x += w + 2;
        }
        if (!Prefs.BottomDockOpen) return;
        if (!_editors.ContainsKey(Prefs.BottomEditor) || !BottomTabs().Contains(Prefs.BottomEditor)) Prefs.BottomEditor = SpaceType.History; // e.g. the removed Parameters tab, or a tab whose feature set was switched off
        var editor = _editors[Prefs.BottomEditor];
        editor.DrawHeader(new Rect(x + 10, header.Y, header.Right - x - 14, header.H));
        var body = r.CutTop(26);
        Ui.P.PushClip(body);
        editor.Draw(body);
        Ui.P.PopClip();
        if (Ui.IsMouseOver(body)) _hoverEditor = editor;
    }

    /// <summary>
    /// A draggable 3 px divider (its grab area is 2 px wider on each side). The new size is the size at the press plus
    /// the mouse travel since, negated for the right and bottom docks, which grow as the divider moves left or up.
    /// The size is saved to the preferences on release.
    /// </summary>
    private void Splitter(Rect r, int which, bool vertical)
    {
        var id = Ui.Id("split:" + which);
        // In an add-on workspace the left and bottom docks have that workspace's own sizes (not the preferences').
        var lay = Addon is { } addon ? LayoutOf(addon) : null;
        var (hov, held, _) = Ui.Behavior(id, vertical ? r.Inset(-2, 0) : r.Inset(0, -2));
        if (hov || held) Platform.SetCursor(vertical ? UiCursor.ResizeH : UiCursor.ResizeV);
        if (hov && Ui.In.Pressed[0])
        {
            _dragSplit = which; _dragSplitStart = vertical ? Ui.In.Mouse.X : Ui.In.Mouse.Y;
            _dragSplitOrig = which switch { 1 => lay?.LeftWidth ?? Prefs.LeftDockWidth, 2 => Prefs.RightDockWidth, _ => lay?.BottomHeight ?? Prefs.BottomDockHeight };
        }
        if (_dragSplit == which && held)
        {
            var d = (vertical ? Ui.In.Mouse.X : Ui.In.Mouse.Y) - _dragSplitStart;
            switch (which)
            {
                case 1 when lay != null: lay.LeftWidth = Math.Max(160, _dragSplitOrig + d); break;
                case 3 when lay != null: lay.BottomHeight = Math.Max(26, _dragSplitOrig - d); lay.BottomOpen = true; break;
                case 1: Prefs.LeftDockWidth = _dragSplitOrig + d; break;
                case 2: Prefs.RightDockWidth = _dragSplitOrig - d; break;
                case 3: Prefs.BottomDockHeight = _dragSplitOrig - d; Prefs.BottomDockOpen = true; break;
            }
        }
        if (_dragSplit == which && !Ui.In.Down[0]) { _dragSplit = 0; Prefs.Save(); }
        Ui.P.FillRect(r, held ? Ui.Theme.Accent : hov ? Ui.Theme.AccentHover.WithAlpha(120) : Ui.Theme.PanelBorder);
    }

    // ---------------- messages ----------------

    private Rect _centerArea;

    /// <summary>
    /// Reports (saved, exported, warnings, errors) and the active tool's prompt, as a small card at the bottom left of the
    /// view instead of a status bar: info fades after 6 s, warnings and errors after 15 s or when clicked.
    /// </summary>
    private string? _hintText; private double _hintSince, _hintGoneSince = -1;

    /// <summary>
    /// The hint of the tool in use: a small line at the top middle of the view, shown for four seconds when the hint
    /// changes and then faded away. It takes no clicks, so it is never in the way of the model.
    /// </summary>
    private void DrawHintChip(Rect area)
    {
        double now = Ui.In.Time;
        if (string.IsNullOrEmpty(Hint))
        {
            // No hint for a second: forgotten, so the same tool started again shows its hint again.
            if (_hintGoneSince < 0) _hintGoneSince = now;
            if (now - _hintGoneSince > 1) _hintText = null;
        }
        else
        {
            _hintGoneSince = -1;
            if (Hint != _hintText) { _hintText = Hint; _hintSince = now; }
        }
        const double life = 4, fade = 0.6;
        double age = now - _hintSince;
        if (_hintText == null || age >= life) return;
        var t = Ui.Theme; var p = Ui.P;
        float alpha = (float)Math.Clamp((life - age) / fade, 0, 1);
        var line = _hintText.Replace('\n', ' ');
        float maxW = Math.Min(area.W - 40, 620);
        while (line.Length > 8 && p.MeasureText(line, FontSize.Small).X > maxW - 16) line = line[..^4] + "…";
        float w = p.MeasureText(line, FontSize.Small).X + 16;
        // At the top middle; moved aside off an open feature dialog and off the view cube, so it is never under them.
        var r = new Rect(area.X + (area.W - w) / 2, area.Y + 8, w, 20)
            .KeptOff(Dialog.Session != null ? Dialog.Rect : Rect.Empty, area).KeptOff(View3D?.CubeCorner ?? Rect.Empty, area);
        p.FillRoundRect(r, 5, t.FloatingPanel.WithAlpha((int)(215 * alpha)));
        p.TextIn(line, r, t.TextDim.WithAlpha((int)(255 * alpha)), HAlign.Center, FontSize.Small);
        RequestRedraw();
    }

    private void DrawToast(Rect area)
    {
        if (area.IsEmpty) return;
        var t = Ui.Theme; var p = Ui.P;
        string? text = null; Col col = t.Text; string? icon = null;
        if (_status is { } st)
        {
            double age = Ui.In.Time - st.Time, life = st.Level == ReportLevel.Info ? 6 : 15;
            if (age < life)
            {
                text = st.Message;
                col = st.Level switch { ReportLevel.Error => t.Error, ReportLevel.Warning => t.Warning, _ => t.Text };
                icon = st.Level switch { ReportLevel.Error => "error", ReportLevel.Warning => "warning", _ => "info" };
                RequestRedraw();
            }
        }
        // (Only messages are shown here. The standing hint of whatever tool is in use ("Click to select · drag
        // points…") used to fill this card whenever there was no message; the author asked for that banner to go. It is
        // shown small at the top of the view instead, for a few seconds when it changes, and cannot be clicked.)
        DrawHintChip(area);
        if (string.IsNullOrEmpty(text)) return;
        float maxW = Math.Min(area.W - 24, 720);
        // One line only: shortened from the end until it fits; the full text is then the card's tooltip.
        var line = text.Replace('\n', ' ');
        while (line.Length > 8 && p.MeasureText(line, FontSize.Small).X > maxW - (icon != null ? 44 : 24)) line = line[..^4] + "…";
        float w = p.MeasureText(line, FontSize.Small).X + (icon != null ? 44 : 24);
        var r = new Rect(area.X + 10, area.Bottom - 34 - 44, w, 26);
        p.Shadow(r, 6, 10, t.Shadow);
        p.FillRoundRect(r, 6, t.FloatingPanel);
        p.StrokeRoundRect(r, 6, 1, t.PanelBorder);
        float x = r.X + 10;
        if (icon != null) { Icons.Draw(p, icon, new Rect(x, r.CenterY - 8, 16, 16), col); x += 22; }
        p.TextIn(line, new Rect(x, r.Y, r.Right - x - 8, r.H), col, HAlign.Left, FontSize.Small);
        var id = Ui.Id("toast");
        var (_, _, clicked) = Ui.Behavior(id, r);
        if (line != text) Ui.SetTooltip(id, text, r);
        if (clicked && _status != null) _status = null;
    }

    // ---------------- keyboard ----------------

    /// <summary>
    /// Keys left over after the widgets: offered to the editor under the mouse, then the drawing canvas or the 3D
    /// viewport, then the operator search keys, and finally looked up in the key map and run as operator calls.
    /// </summary>
    private void HandleGlobalKeys()
    {
        // Nothing here while typing in a field, while a menu is open or while the file browser is up.
        if (_question != null || Ui.IsEditingText || Ui.HasPopups || _fileBrowser?.IsOpen == true) return;
        foreach (var k in Ui.In.Keys.ToList())
        {
            // Holding a key down must not repeat a command (only deleting repeats).
            if (k.Repeat && k.Key is not ("Delete" or "Backspace")) continue;
            // Dock editor under the mouse first (browser, console...), then the viewport, which owns the modelling
            // keys (sketch tools, Esc, views) wherever the mouse is, as in Fusion.
            if (_hoverEditor?.HandleKey(k) == true) { Ui.In.Keys.Remove(k); continue; }
            if (Workspace == Workspace.Drawing && Drawings.HandleKey(k)) { Ui.In.Keys.Remove(k); continue; }
            if (View3D != null && Workspace == Workspace.Design && View3D.HandleKey(k)) { Ui.In.Keys.Remove(k); continue; }
            if (k.Key == "F3" || (k.Key == "S" && k.Mods == Mods.None && !InSketch && Dialog.Session == null && View3D?.ActiveToolId == null))
            {
                OpenSearch(); Ui.In.Keys.Remove(k); continue;
            }
            var chord = k.Chord;
            // In a sketch, sketch bindings win over global ones for the same chord.
            var ctxName = InSketch ? "sketch" : "global";
            var item = UiRegistry.KeyMap.FirstOrDefault(m => m.Chord.Equals(chord, StringComparison.OrdinalIgnoreCase) && m.Context == ctxName)
                       ?? UiRegistry.KeyMap.FirstOrDefault(m => m.Chord.Equals(chord, StringComparison.OrdinalIgnoreCase) && m.Context == "global");
            if (item == null) continue;
            // While a feature dialog is open, feature shortcuts do not start a second command over it.
            if (Dialog.Session != null && item.OperatorId.StartsWith("feature.", StringComparison.Ordinal)) continue;
            Ui.In.Keys.Remove(k);
            Call(item.OperatorId, item.Args?.ToDictionary(a => a.Key, a => a.Value), invoke: true);
        }
        _hoverEditor = null;
    }

    /// <summary>Operator search (F3 / Fusion's S shortcut box).</summary>
    public void OpenSearch()
    {
        // Every public operator that can run now, as a searchable menu: typing filters it, Enter runs the first match.
        var entries = OperatorRegistry.All.Where(o => (o.Flags & OpFlags.Internal) == 0 && PollOk(o.IdName))
            .OrderBy(o => o.Label)
            .Select(o => new MenuEntry($"{o.Label}   ·  {o.IdName}", () => Call(o.IdName, invoke: true), o.Icon, PlatformLimits.Shown(o.Shortcut), Tooltip: o.Description.Length > 0 ? o.Description : null))
            .ToList();
        var screen = Ui.P.CurrentClip;
        Ui.OpenMenu("search", new Vec2f(screen.CenterX - 220, screen.Y + 120), entries, 440, searchable: true);
    }

    // ---------------- small dialogs ----------------

    /// <summary>
    /// Rename box opened by a feature's context menu. Enter (or clicking away, which commits the field) renames through
    /// timeline.rename; Escape drops the edit and the popup closes once its field has lost focus.
    /// </summary>
    private void DrawRenamePopup(Rect screen)
    {
        if (_renameFeature == null) return;
        var f = Session.Doc.FindFeature(_renameFeature);
        if (f == null) { _renameFeature = null; return; }
        var r = new Rect(screen.CenterX - 160, screen.Y + 140, 320, 74);
        // The frame blocks the mouse below layer 90; the field must be on that layer too, or a click in it counts as
        // a click elsewhere and commits the rename instead of placing the cursor.
        var prev = Ui.Layer; Ui.Layer = 90;
        ModalPanel(r, "Rename " + f.Info.DisplayName);
        if (Ui.TextField(new Rect(r.X + 12, r.Y + 36, r.W - 24, 26), "featrename", ref _renameText, autoFocus: true))
        {
            Call("timeline.rename", new() { ["feature"] = f.Id, ["name"] = _renameText });
            _renameFeature = null;
        }
        else if (!Ui.IsEditingText) _renameFeature = null;
        Ui.Layer = prev;
    }

    /// <summary>
    /// Background, frame and title of a centred dialog; blocks input to everything below layer 90 under it. The caller
    /// sets <c>Ui.Layer</c> to 90 or more for its own widgets so they still receive the mouse.
    /// </summary>
    public void ModalPanel(Rect r, string title, bool opaque = false)
    {
        var t = Ui.Theme;
        Ui.Block(r, 90);
        Ui.P.Shadow(r, 8, 18, t.Shadow);
        // (The theme's floating panels let a little of what is behind them through. A dialog full of words over a 3D
        // model is easier to read without that: "opaque" paints the same colour solid.)
        var fill = t.FloatingPanel;
        Ui.P.FillRoundRect(r, 8, opaque ? new Col(fill.R, fill.G, fill.B) : fill);
        Ui.P.StrokeRoundRect(r, 8, 1, t.PanelBorder);
        Ui.P.TextIn(title, new Rect(r.X + 12, r.Y + 6, r.W - 24, 24), t.Text, HAlign.Left, FontSize.Normal);
    }

    /// <summary>
    /// The About dialog's few lines: what it is, who made it, that it is free, that what one designs with it is one's
    /// own for any use (the author, 20 Dec 2026: "need to state all designs can be used for their commercial use"),
    /// which build this is.
    /// </summary>
    internal IReadOnlyList<string> AboutLines() => new[]
    {
        "Free and easy 3D CAD.",
        $"By {AboutInfo.Author}" + (AboutInfo.Contact.Length > 0 ? $"  ·  {AboutInfo.Contact}" : ""),
        "Free and open source (MIT licence).",
        "What you design is yours, for any use, commercial too.",
        $"Version {AboutInfo.Version}" + (AboutInfo.Build.Length > 0 ? $"  ·  build {AboutInfo.Build}" : ""),
    };

    /// <summary>What a bug report needs (the geometry engine, the graphics, what it runs on): shown under Details.</summary>
    internal string AboutDetailsText()
    {
        // The geometry engine line says whether models are exact or made of flat triangles (the built-in mesh
        // engine).
        var engine = (Session.Kernel.Capabilities & TarazedCad.Kernel.KernelCaps.ExactBrep) != 0
            ? $"{Session.Kernel.Name} (exact surfaces)"
            : $"{Session.Kernel.Name} (flat triangles)";
        return $"Geometry engine: {engine}\n" +
               (DisplayInfo != null ? $"Graphics: {DisplayInfo()}\n" : "") +
               $"Runs on: .NET {Environment.Version}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}";
    }

    /// <summary>Where the Details button of the About dialog was drawn (for the tests' click).</summary>
    internal Rect AboutDetailsButton { get; private set; }

    private void DrawAbout(Rect screen)
    {
        // Very simple: the name, one line of what it is, who made it, that it is free, and the build in small grey.
        // The technical lines stay one press away, under Details.
        var lines = AboutLines();
        // (The motto takes a line or two under the name's block, by the font; what follows stands that much lower.)
        float w = Math.Min(440, screen.W - 24);
        float m = Ui.P.TextWrapped(AboutInfo.Motto, new Rect(0, 0, w - 48, 1000), Ui.Theme.TextDim, FontSize.Small, draw: false) + 8;
        float h = Math.Min((_aboutDetails ? 392 : 252) + m, screen.H - 24);
        var r = new Rect(screen.CenterX - w / 2, screen.CenterY - h / 2, w, h);
        var prev = Ui.Layer; Ui.Layer = 90;
        ModalPanel(r, "About TarazedCad", opaque: true);
        var t = Ui.Theme;
        DrawLogo(Ui.P, new Rect(r.X + 24, r.Y + 46, 48, 48));
        Ui.P.TextIn("TarazedCad", new Rect(r.X + 88, r.Y + 42, r.W - 104, 30), t.Text, HAlign.Left, FontSize.Title);
        Ui.P.TextIn(lines[0], new Rect(r.X + 88, r.Y + 72, r.W - 104, 24), t.Text, HAlign.Left, FontSize.Normal);
        Ui.P.TextWrapped(AboutInfo.Motto, new Rect(r.X + 24, r.Y + 106, r.W - 48, m), t.TextDim, FontSize.Small);
        Ui.P.TextIn(lines[1], new Rect(r.X + 24, r.Y + 112 + m, r.W - 48, 20), t.Text, HAlign.Left, FontSize.Small);
        Ui.P.TextIn(lines[2], new Rect(r.X + 24, r.Y + 132 + m, r.W - 48, 20), t.Text, HAlign.Left, FontSize.Small);
        Ui.P.TextIn(lines[3], new Rect(r.X + 24, r.Y + 152 + m, r.W - 48, 20), t.Text, HAlign.Left, FontSize.Small);
        Ui.P.TextIn(lines[4], new Rect(r.X + 24, r.Y + 176 + m, r.W - 48, 20), t.TextDim, HAlign.Left, FontSize.Small);
        if (_aboutDetails)
            Ui.P.TextWrapped(AboutDetailsText(), new Rect(r.X + 24, r.Y + 206 + m, r.W - 48, r.H - 206 - m - 52), t.TextDim, FontSize.Small);
        AboutDetailsButton = new Rect(r.X + 12, r.Bottom - 40, 88, 28);
        if (Ui.Button(AboutDetailsButton, _aboutDetails ? "Less" : "Details", idOverride: "about.details")) _aboutDetails = !_aboutDetails;
        if (Ui.Button(new Rect(r.Right - 100, r.Bottom - 40, 88, 28), "Close", style: ButtonStyle.Primary) || Ui.In.TakeKey("Escape")) _showAbout = false;
        Ui.Layer = prev;
    }

    /// <summary>The Welcome dialog's words: the big line, who made it, what one does with it, and the host's own line if it has one.</summary>
    internal IReadOnlyList<string> WelcomeLines()
    {
        var lines = new List<string>
        {
            "Free and easy 3D CAD.",
            $"Made by {AboutInfo.Author}. Free to use, commercial too; open source.",
            "Draw a sketch, pull it into a solid, and change any step later.",
        };
        if (PlatformLimits.WelcomeLine is { Length: > 0 } more) lines.Add(more);
        return lines;
    }

    /// <summary>
    /// The Welcome dialog's links, "Buy me a coffee" (the author's page), "GitHub" (the project's page) and "Try our
    /// games": the address opens in the browser (a new tab in the browser version; the system's own browser on the desktop). The
    /// dialog stays as it is.
    /// </summary>
    internal void WelcomeSupport() => WelcomeLink(AboutInfo.Support);
    internal void WelcomeSource() => WelcomeLink(AboutInfo.Source);
    /// <summary>The Welcome dialog's "Try our games": the author's games page, opened as the other two links are.</summary>
    internal void WelcomeGames() => WelcomeLink(AboutInfo.Games);
    /// <summary>The browser version's "Try our desktop version": the page the desktop version is downloaded from.</summary>
    internal void WelcomeDesktop() => WelcomeLink(AboutInfo.Desktop);

    /// <summary>Whether the Welcome dialog offers the desktop version: in the browser version, when the build names a page for it.</summary>
    internal static bool WelcomeOffersDesktop => PlatformLimits.InBrowser && AboutInfo.Desktop.Length > 0;

    /// <summary>Whether the Welcome dialog has its Christmas garland: the browser version, in the season (Season).</summary>
    internal static bool WelcomeHasGarland => PlatformLimits.InBrowser && Season.IsChristmas();

    /// <summary>The height of the garland's strip along the top of the Welcome dialog (toolkit pixels).</summary>
    internal const float GarlandHeight = 34;
    private void WelcomeLink(string url)
    {
        if (url.Length == 0) return;
        try
        {
            if (PlatformLimits.OpenLink is { } open) open(url);
            else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e) { Report(TarazedCad.Core.Ops.ReportLevel.Warning, $"Could not open {url}: {e.Message}"); }
    }

    /// <summary>
    /// The Welcome dialog's "Install as an app" button and Help > Install TarazedCad...: the platform's own question
    /// follows (the browser's "Install app?"). Shown only while <see cref="Offered"/> says the platform offers it.
    /// </summary>
    internal void WelcomeInstall() => Call(PlatformLimits.InstallOperator);

    /// <summary>
    /// The buttons at the Welcome dialog's foot, left of Close, for a dialog <paramref name="width"/> wide: the two
    /// links, and "Install as an app" while the platform offers it (a page the browser says can be installed; never
    /// the desktop). All three beside Close need 580 of width; in a narrower dialog their words are shortened.
    /// </summary>
    internal List<(string Id, string Label, string Icon, string Tip, float Width, Action Do)> WelcomeFoot(float width)
    {
        bool install = Offered(PlatformLimits.InstallOperator), tight = install && width < 580;
        var foot = new List<(string Id, string Label, string Icon, string Tip, float Width, Action Do)>();
        if (AboutInfo.Support.Length > 0) foot.Add(("welcome.support", tight ? "Coffee" : "Buy me a coffee", "coffee", AboutInfo.Support, tight ? 96 : 164, WelcomeSupport));
        if (AboutInfo.Source.Length > 0) foot.Add(("welcome.source", "GitHub", "code", AboutInfo.Source, 104, WelcomeSource));
        if (install) foot.Add(("welcome.install", tight ? "Install" : "Install as an app", "install",
            "Install TarazedCad as an app of its own: its own window, and an icon among your apps.", tight ? 92 : 172, WelcomeInstall));
        return foot;
    }

    /// <summary>The Welcome dialog goes away (a design is being opened some other way: the installed app started with a file).</summary>
    internal void CloseWelcomeDialog() => _showWelcome = false;

    /// <summary>A sample row of the Welcome dialog: the dialog goes and the sample is built (as File > Open Sample does).</summary>
    internal void WelcomeOpenSample(string name)
    {
        _showWelcome = false;
        RunBusy($"Building the sample {name}…", () => Call("wm.open_sample", new() { ["name"] = name }));
    }

    /// <summary>
    /// Whether the Welcome dialog, <paramref name="width"/> wide, shows its banner: it needs 520 of width, the light
    /// dialog colour the picture was drawn on (in another theme its background would stand out as a box), and the
    /// picture itself. Asking reads the picture, the first time.
    /// </summary>
    internal bool WelcomeHasBanner(float width)
    {
        var fill = Ui.Theme.FloatingPanel; var made = Col.Hex("#FAFAFA");
        return width >= 520 && fill.R == made.R && fill.G == made.G && fill.B == made.B && WelcomeBanner.Image != null;
    }

    private int _bannerTexture;

    /// <summary>The banner's picture, handed to the graphics once (the first frame the dialog shows it) and then only drawn.</summary>
    private void DrawWelcomeBanner(IPainter p, Rect r)
    {
        var img = WelcomeBanner.Image!;
        if (_bannerTexture == 0) _bannerTexture = p.UpdateTexture(0, img.Rgba, img.Width, img.Height);
        p.Image(_bannerTexture, r, 0, 0, 1, 1, Col.White);
    }

    /// <summary>
    /// The Christmas garland along the top of the browser version's Welcome dialog: pine branches hung in swags from
    /// one side to the other, a bulb at the bottom of each swag with two small ones beside it, and a red bow where two
    /// swags meet. All of it lines and circles, so it is sharp at any size, and all of it inside its own strip.
    /// </summary>
    internal static void DrawGarland(IPainter p, Rect s)
    {
        int swags = Math.Max(2, (int)MathF.Round(s.W / 130f));
        float inset = 12, span = (s.W - 2 * inset) / swags, top = s.Y + 6, sag = s.H * 0.40f;
        // A point on the garland's line, u from 0 (the left end) to the number of swags (the right end): each swag
        // hangs lowest in its middle.
        Vec2f At(float u)
        {
            int k = Math.Min(swags - 1, (int)u);
            float f = u - k;
            return new Vec2f(s.X + inset + u * span, top + sag * 4 * f * (1 - f));
        }
        // The same small numbers every frame for the same needle (no shimmer).
        static uint Hash(int i) { uint h = (uint)i * 2654435761u; h ^= h >> 15; h *= 2246822519u; h ^= h >> 13; return h; }

        var greens = new[] { Col.Hex("#2E6A3A"), Col.Hex("#3D8749"), Col.Hex("#58A55F") };
        int n = Math.Max(8, (int)(s.W / 2.6f));
        var line = new Vec2f[n + 1];
        for (int i = 0; i <= n; i++) line[i] = At(swags * (float)i / n);
        // The branch's stem, then its needles: short strokes out to both sides, slanting back along it.
        p.Polyline(line, 3.5f, Col.Hex("#2A5532"));
        for (int i = 0; i <= n; i++)
        {
            var along = line[Math.Min(n, i + 1)] - line[Math.Max(0, i - 1)];
            float len0 = along.Length;
            if (len0 < 1e-3f) continue;
            var t = along * (1 / len0);
            var nrm = new Vec2f(-t.Y, t.X);
            for (int j = 0; j < 4; j++)
            {
                uint h = Hash(i * 4 + j);
                float side = j % 2 == 0 ? 1 : -1, back = j < 2 ? 1 : -1;
                float angle = 0.55f + (h & 255) / 255f * 0.55f, len = 5.5f + ((h >> 8) & 255) / 255f * 3.5f;
                var d = t * (MathF.Cos(angle) * back) + nrm * (MathF.Sin(angle) * side);
                p.Line(line[i], line[i] + d * len, 1.3f, greens[(h >> 16) % 3]);
            }
        }

        // The bulbs: a big one at the bottom of each swag, two small ones beside it, each on a short thread with a cap
        // and a glint. The colours go round red, gold, blue and silver.
        var bulbs = new[] { Col.Hex("#D9483B"), Col.Hex("#E9B22E"), Col.Hex("#3F86D6"), Col.Hex("#B9C3CC") };
        void Bulb(Vec2f hang, float r, Col c)
        {
            var centre = hang + new Vec2f(0, 3 + r);
            p.Line(hang, centre - new Vec2f(0, r), 1, Col.Hex("#8A939C"));
            p.FillCircle(centre, r, c);
            p.FillRect(new Rect(centre.X - r * 0.35f, centre.Y - r - 2, r * 0.7f, 2.5f), Col.Hex("#A7AFB7"));
            p.FillCircle(centre + new Vec2f(-r * 0.35f, -r * 0.35f), MathF.Max(1, r * 0.3f), Col.White.WithAlpha(0.75f));
        }
        for (int k = 0; k < swags; k++)
        {
            Bulb(At(k + 0.25f), 3.6f, bulbs[(k * 3 + 1) % 4]);
            Bulb(At(k + 0.75f), 3.6f, bulbs[(k * 3 + 2) % 4]);
            Bulb(At(k + 0.5f), 5.5f, bulbs[(k * 3) % 4]);
        }
        // A red bow where the swags hang from: two loops and a knot.
        var bow = Col.Hex("#C93A30");
        for (int k = 0; k <= swags; k++)
        {
            var c = At(k);
            p.FillTriangle(c, c + new Vec2f(-7, -4), c + new Vec2f(-7, 4), bow);
            p.FillTriangle(c, c + new Vec2f(7, -4), c + new Vec2f(7, 4), bow);
            p.FillTriangle(c, c + new Vec2f(-4, 9), c + new Vec2f(-1, 9), bow);
            p.FillTriangle(c, c + new Vec2f(4, 9), c + new Vec2f(1, 9), bow);
            p.FillCircle(c, 2.4f, Col.Hex("#A92E26"));
        }
    }

    private void DrawWelcome(Rect screen)
    {
        var t = Ui.Theme;
        var lines = WelcomeLines();
        var samples = TarazedCad.Core.Ops.SampleLibrary.InOrder();
        var featured = TarazedCad.Core.Ops.SampleLibrary.FeaturedNames();
        bool examples = _welcomeExamples && samples.Count > 0, games = AboutInfo.Games.Length > 0, desktop = WelcomeOffersDesktop;
        float w = Math.Min(640, screen.W - 24);
        int cols = w >= 520 ? 3 : 1, rows = (samples.Count + cols - 1) / cols;
        // At Christmas the browser version's dialog has a garland in a strip of its own along the top; all the rest
        // of the dialog sits below it.
        float g = WelcomeHasGarland ? GarlandHeight : 0;
        // The links under the samples, "Try our games" and (in the browser version) "Try our desktop version": side
        // by side where there are three columns, one under the other where there is one.
        int links = (games ? 1 : 0) + (desktop ? 1 : 0), linkRows = links == 0 ? 0 : cols == 3 ? 1 : links;
        // The top of the dialog: a banner (the name, the motto in italics, the rendered rocket: one picture, drawn to
        // the dialog's width) where there is room for it and the dialog has the light colour the picture was made
        // on; otherwise the compact header (the logo, two lines and the motto in the dim colour).
        bool banner = WelcomeHasBanner(w);
        float bannerH = banner ? (w - 2) * WelcomeBanner.ShownHeight / WelcomeBanner.ShownWidth : 0;
        // The words at the top and the buttons at the bottom stay put; what lies between scrolls if the window is low.
        // (The host's own line, the browser version's, takes one line or two by the width and the font.)
        float more = lines.Count > 3 ? Ui.P.TextWrapped(lines[3], new Rect(0, 0, w - 48, 1000), t.TextDim, FontSize.Small, draw: false) + 6 : 0;
        // The part between has two faces, and the dialog is as tall as the face shown needs. The front: New Design
        // and Open a File; the featured samples and "More examples" (side by side where there are three columns, one
        // under another where there is one); "Try our games". The other face: Back, "Examples", every sample.
        int across = cols == 3 ? featured.Count + 1 : 1, frontRows = cols == 3 ? 1 : featured.Count + 1;
        float front = 40 + (samples.Count > 0 ? 24 + frontRows * 30 : 0) + (linkRows > 0 ? 4 + linkRows * 30 : 0);
        float inner = 22 + more + 6 + (examples ? 34 + rows * 30 : front) + 8;
        // (Compact header: the motto takes a line or two, by the font, in the dim colour under the name's block.)
        float m = banner ? 0 : Ui.P.TextWrapped(AboutInfo.Motto, new Rect(0, 0, w - 48, 1000), t.TextDim, FontSize.Small, draw: false) + 8;
        float head = g + (banner ? 1 + bannerH + 10 : 104 + m);
        float h = Math.Min(head + inner + 52, screen.H - 24);
        var r = new Rect(screen.CenterX - w / 2, screen.CenterY - h / 2, w, h);
        WelcomeRect = r;
        WelcomeButtons.Clear();
        bool Button(Rect at, string label, string id, string? icon = null, string? tip = null, ButtonStyle style = ButtonStyle.Normal)
        {
            WelcomeButtons[id] = at;
            return Ui.Button(at, label, icon: icon, style: style, tooltip: tip, idOverride: id);
        }
        var prev = Ui.Layer; Ui.Layer = 90;
        // (The banner carries the name, so the panel has no title line of its own above it. Under a garland the
        // title line is drawn below the garland's strip.)
        ModalPanel(r, banner || g > 0 ? "" : "Welcome to TarazedCad", opaque: true);
        WelcomeGarland = g > 0 ? new Rect(r.X + 1, r.Y + 1, r.W - 2, g) : null;
        if (WelcomeGarland is { } strip) DrawGarland(Ui.P, strip);
        if (banner) DrawWelcomeBanner(Ui.P, new Rect(r.X + 1, r.Y + g + 1, r.W - 2, bannerH));
        else
        {
            if (g > 0) Ui.P.TextIn("Welcome to TarazedCad", new Rect(r.X + 12, r.Y + g + 6, r.W - 24, 24), t.Text, HAlign.Left, FontSize.Normal);
            DrawLogo(Ui.P, new Rect(r.X + 24, r.Y + g + 44, 48, 48));
            Ui.P.TextIn(lines[0], new Rect(r.X + 88, r.Y + g + 40, r.W - 104, 32), t.Text, HAlign.Left, FontSize.Title);
            Ui.P.TextIn(lines[1], new Rect(r.X + 88, r.Y + g + 72, r.W - 104, 22), t.Text, HAlign.Left, FontSize.Normal);
            Ui.P.TextWrapped(AboutInfo.Motto, new Rect(r.X + 24, r.Y + g + 102, r.W - 48, m), t.TextDim, FontSize.Small);
        }
        var body = new Rect(r.X + 24, r.Y + head, r.W - 48, r.H - head - 52);
        string scroll = examples ? "welcome.examples" : "welcome";
        var off = Ui.BeginScroll(body, scroll);
        float y = body.Y - off;
        Ui.P.TextIn(lines[2], new Rect(body.X, y, body.W, 20), t.Text, HAlign.Left, FontSize.Small); y += 22;
        if (lines.Count > 3) { Ui.P.TextWrapped(lines[3], new Rect(body.X, y, body.W, more), t.TextDim, FontSize.Small); y += more; }
        y += 6;
        float cw = (body.W - (cols - 1) * 8) / cols;
        if (examples)
        {
            // The other face: a small Back at the top left, the heading, every sample.
            if (Button(new Rect(body.X, y, 72, 24), "Back", "welcome.back", "chevron_left", "Back to the start")) _welcomeExamples = false;
            Ui.P.TextIn("Examples", new Rect(body.X, y, body.W, 24), t.Text, HAlign.Center, FontSize.Normal);
            y += 34;
            for (int i = 0; i < samples.Count; i++)
            {
                var name = samples[i];
                var row = new Rect(body.X + (i % cols) * (cw + 8), y + (i / cols) * 30, cw, 26);
                if (Button(row, TarazedCad.Core.Ops.SampleLibrary.ShortName(name), "welcome.sample." + name, tip: TarazedCad.Core.Ops.SampleLibrary.Description(name))) WelcomeOpenSample(name);
            }
            y += rows * 30;
        }
        else
        {
            float bw = (body.W - 8) / 2;
            if (Button(new Rect(body.X, y, bw, 28), "New Design", "welcome.new", "new"))
            {
                _showWelcome = false;
                // (In a window with tabs the design in front may be the new one already: then there is nothing to make.)
                if (Documents == null || !Session.IsPristine) Call("wm.new");
            }
            if (Button(new Rect(body.X + bw + 8, y, bw, 28), "Open a File...", "welcome.open", "open")) { _showWelcome = false; Call("wm.open", invoke: true); }
            y += 40;
            if (samples.Count > 0)
            {
                Ui.P.TextIn("Or start from a sample", new Rect(body.X, y, body.W, 20), t.TextDim, HAlign.Left, FontSize.Small); y += 24;
                float fw = (body.W - (across - 1) * 8) / across;
                Rect Place(int i) => new(body.X + (i % across) * (fw + 8), y + (i / across) * 30, fw, 26);
                for (int i = 0; i < featured.Count; i++)
                    if (Button(Place(i), TarazedCad.Core.Ops.SampleLibrary.ShortName(featured[i]), "welcome.sample." + featured[i], tip: TarazedCad.Core.Ops.SampleLibrary.Description(featured[i])))
                        WelcomeOpenSample(featured[i]);
                var moreAt = Place(featured.Count);
                if (Button(moreAt, "More examples", "welcome.more", tip: $"All {samples.Count} samples")) _welcomeExamples = true;
                Icons.Draw(Ui.P, "chevron_right", new Rect(moreAt.Right - 22, moreAt.CenterY - 7, 14, 14), t.TextDim);
                y += frontRows * 30;
            }
            if (linkRows > 0)
            {
                y += 4;
                var row = new List<(string Label, string Id, string Icon, string Tip, Action Do)>();
                if (games) row.Add(("Try our games", "welcome.games", "gamepad", AboutInfo.Games, WelcomeGames));
                if (desktop) row.Add(("Try our desktop version", "welcome.desktop", "install",
                    "The desktop version, to download from the project's page on GitHub (Windows; on Linux, built from its source)", WelcomeDesktop));
                int per = cols == 3 ? row.Count : 1;
                float lw = (body.W - (per - 1) * 8) / per;
                for (int i = 0; i < row.Count; i++)
                    if (Button(new Rect(body.X + (i % per) * (lw + 8), y + (i / per) * 30, lw, 26), row[i].Label, row[i].Id, row[i].Icon, row[i].Tip)) row[i].Do();
                y += linkRows * 30;
            }
        }
        Ui.EndScroll(body, scroll, y + off - body.Y);
        float lx = r.X + 16;
        foreach (var b in WelcomeFoot(w))
        {
            if (Button(new Rect(lx, r.Bottom - 40, b.Width, 28), b.Label, b.Id, b.Icon, b.Tip)) b.Do();
            lx += b.Width + 8;
        }
        // Escape on the list of samples goes back to the front; on the front it closes, as Close does on either.
        bool escape = Ui.In.TakeKey("Escape");
        if (Button(new Rect(r.Right - 100, r.Bottom - 40, 88, 28), "Close", "welcome.close", style: ButtonStyle.Primary)) _showWelcome = false;
        else if (escape) { if (examples) _welcomeExamples = false; else _showWelcome = false; }
        Ui.Layer = prev;
    }

    private void DrawShortcuts(Rect screen)
    {
        var r = new Rect(screen.CenterX - 300, screen.Y + 60, 600, screen.H - 120);
        var prev = Ui.Layer; Ui.Layer = 90;
        ModalPanel(r, "Keyboard Shortcuts");
        var body = new Rect(r.X + 12, r.Y + 36, r.W - 24, r.H - 84);
        var off = Ui.BeginScroll(body, "shortcuts");
        float y = body.Y - off;
        // (Not listed: a key the platform never delivers, and a command it cannot carry out. On the desktop, none.)
        foreach (var k in UiRegistry.KeyMap.Where(k => PlatformLimits.Shown(k.Chord) != null && Offered(k.OperatorId)).OrderBy(k => k.Context).ThenBy(k => k.Chord))
        {
            var info = OperatorRegistry.Find(k.OperatorId);
            Ui.P.TextIn(k.Chord, new Rect(body.X, y, 140, 22), Ui.Theme.Accent, HAlign.Left, FontSize.Small, mono: true);
            Ui.P.TextIn((info?.Label ?? k.OperatorId) + (k.Context != "global" ? $"  ({k.Context})" : ""), new Rect(body.X + 150, y, body.W - 150, 22), Ui.Theme.Text, HAlign.Left, FontSize.Small);
            y += 22;
        }
        Ui.EndScroll(body, "shortcuts", y + off - body.Y);
        if (Ui.Button(new Rect(r.Right - 100, r.Bottom - 40, 88, 28), "Close", style: ButtonStyle.Primary) || Ui.In.TakeKey("Escape")) _showShortcuts = false;
        Ui.Layer = prev;
    }

    /// <summary>Author, company and copyright compiled into the assemblies (Directory.Build.props).</summary>
    internal static class AboutInfo
    {
        private static readonly System.Reflection.Assembly Asm = typeof(Workbench).Assembly;
        public static string Author => Asm.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Author")?.Value ?? "";
        public static string Contact => Asm.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Contact")?.Value ?? "";
        /// <summary>The project's motto: shown under the name in the Welcome and About dialogs, and on the web page.</summary>
        public const string Motto = "CAD should be as easy to reach as finding a star without a telescope in the night sky.";
        /// <summary>The author's "buy me a coffee" page, or empty when the build names none.</summary>
        public static string Support => Asm.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Support")?.Value ?? "";
        /// <summary>The project's page on GitHub, or empty when the build names none.</summary>
        public static string Source => Asm.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Source")?.Value ?? "";
        /// <summary>The author's games page (the Welcome dialog's "Try our games"); empty = no button.</summary>
        public static string Games => Asm.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Games")?.Value ?? "";
        /// <summary>Where the desktop version is downloaded (the browser version's "Try our desktop version"); empty = no button.</summary>
        public static string Desktop => Asm.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Desktop")?.Value ?? "";
        public static string Company => (Asm.GetCustomAttributes(typeof(System.Reflection.AssemblyCompanyAttribute), false).FirstOrDefault() as System.Reflection.AssemblyCompanyAttribute)?.Company ?? "";
        public static string Copyright => (Asm.GetCustomAttributes(typeof(System.Reflection.AssemblyCopyrightAttribute), false).FirstOrDefault() as System.Reflection.AssemblyCopyrightAttribute)?.Copyright ?? "";
        private static string Informational => (Asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).FirstOrDefault()
            as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion ?? "";

        /// <summary>
        /// The release, "v195", as it is tagged on GitHub: the informational version "v&lt;release&gt;+&lt;commit&gt;" up to the
        /// "+" (Directory.Build.props, TarazedRelease, which tools/release_version.py sets for each release).
        /// </summary>
        public static string Version
        {
            get
            {
                var v = Informational;
                var plus = v.IndexOf('+');
                var release = plus >= 0 ? v[..plus] : v;
                return release.Length > 0 ? release : "unknown";
            }
        }

        /// <summary>
        /// The git commit this build was made from (first 7 characters), after the "+" the SDK adds; empty where the build
        /// had no git (the page is built from a copy of the source). The desktop's matches VERSION.txt's "Build:" line,
        /// a build on GitHub the public repository's commit.
        /// </summary>
        public static string Build
        {
            get
            {
                var v = Informational;
                var plus = v.IndexOf('+');
                return plus >= 0 && v.Length > plus + 1 ? v[(plus + 1)..Math.Min(v.Length, plus + 8)] : "";
            }
        }
    }

    internal void ShowAboutDialog() { _showAbout = true; _aboutDetails = false; }
    /// <summary>Opens the Welcome dialog, on its front; <paramref name="examples"/> = turned to its other face, the list of every sample.</summary>
    internal void ShowWelcomeDialog(bool examples = false) { _showWelcome = true; _welcomeExamples = examples; RequestRedraw(); }
    /// <summary>
    /// The Welcome dialog has two faces. The front: New Design, Open a File, two samples and "More examples", "Try our
    /// games". The other, after "More examples": every sample, and a small Back. This is whether the other is shown.
    /// </summary>
    private bool _welcomeExamples;
    internal bool WelcomeShowsExamples => _showWelcome && _welcomeExamples;
    internal void WelcomeMore() { _welcomeExamples = true; RequestRedraw(); }
    internal void WelcomeBack() { _welcomeExamples = false; RequestRedraw(); }
    /// <summary>The Welcome dialog's buttons as last drawn, by id ("welcome.more"), and the dialog itself (for tests).</summary>
    internal readonly Dictionary<string, Rect> WelcomeButtons = new();
    internal Rect WelcomeRect { get; private set; }
    /// <summary>Where the Welcome dialog's garland was drawn last (its strip along the top); null when it has none.</summary>
    internal Rect? WelcomeGarland { get; private set; }
    internal bool WelcomeOpen => _showWelcome;
    internal bool AboutOpen => _showAbout;
    internal bool AboutDetailsShown => _aboutDetails;
    internal void ShowShortcutsDialog() => _showShortcuts = true;
}
