using System.Reflection;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;

namespace TarazedCad.Core.Registry;

/// <summary>Menu entry: an operator call, a sub-menu, or a separator.</summary>
/// <param name="Tooltip">Shown on hover instead of the operator's description.</param>
/// <param name="Busy">For operators that take seconds: shown while it runs (the menu closes first).</param>
public sealed record MenuItem(string Label, string? OperatorId = null, string? SubMenu = null, IReadOnlyDictionary<string, object?>? Args = null, bool Separator = false, string? Icon = null,
    string? Tooltip = null, string? Busy = null)
{
    public static MenuItem Op(string operatorId, string? label = null, IReadOnlyDictionary<string, object?>? args = null, string? tooltip = null, string? busy = null) =>
        new(label ?? OperatorRegistry.Find(operatorId)?.Label ?? operatorId, operatorId, Args: args, Icon: OperatorRegistry.Find(operatorId)?.Icon, Tooltip: tooltip, Busy: busy);
    public static MenuItem Sub(string label, string menuId) => new(label, SubMenu: menuId);
    public static MenuItem Sep() => new("", Separator: true);
}

/// <summary>A group of tool buttons in a workspace toolbar (Fusion: CREATE, MODIFY, ...).</summary>
public sealed class ToolbarGroup
{
    public required string Workspace { get; init; }
    public required string Name { get; init; }
    public List<string> Operators { get; } = new();
    public int Order { get; init; }
    /// <summary>How many of the group's commands get a button of their own; 0 = the toolbar's usual number.</summary>
    public int Shown { get; set; }
}

/// <summary>
/// A workspace an add-on brings (Flow), beside Design, Render and Drawing in the workspace switcher. It has
/// its own toolbar (the groups registered under <paramref name="Key"/> with <see cref="UiRegistry.AddToolbarButton"/>),
/// its own lane of the timeline (the features whose type has that <see cref="Features.FeatureAttribute.Lane"/>), and
/// its own panels (<see cref="PanelDef"/>). What its features draw in the 3D view is shown only while it is open, and
/// the design's own toolbar, browser and timeline show nothing of it.
/// </summary>
public sealed record WorkspaceDef(string Key, string Label, string Icon, string Lane);

/// <summary>
/// A panel of an add-on workspace: a flow chart or a sheet of rows, built from the session each time it is drawn.
/// </summary>
public sealed class PanelDef
{
    public required string Workspace { get; init; }
    public required string Key { get; init; }
    public required string Title { get; init; }
    public string Icon { get; init; } = "feature";
    /// <summary>
    /// "left" (beside the 3D view, in place of the Browser), "bottom" (a tab of the bottom panel), or "main": in
    /// place of the 3D view itself, for a workspace that has nothing to show in the model (a chart of equipment, say). A
    /// workspace with a main panel has no Browser tab either.
    /// </summary>
    public string Dock { get; init; } = "bottom";
    /// <summary>How wide (docked left) or high (docked at the bottom) the panel would like its dock to start out, in pixels; 0 = the usual.</summary>
    public float Size { get; init; }
    public Func<Session.CadSession, Charts.FlowChart>? Chart { get; init; }
    public Func<Session.CadSession, Charts.Sheet>? Sheet { get; init; }
}

/// <summary>
/// A ball an add-on workspace asks the 3D view to draw over the scene at a place in the model: where a reading was
/// taken. It is drawn on top of everything, so it is seen through walls. A click on it runs
/// <paramref name="ClickOp"/> with <paramref name="ClickArgs"/>. One with a <paramref name="DragOp"/> can be dragged:
/// when it is let go, that operator runs with the same arguments and the line of sight under the cursor (ox, oy, oz:
/// a point on it; dx, dy, dz: its direction), and decides where on that line the ball goes.
/// A strong one with a <paramref name="MoveOp"/> carries X/Y/Z handles like those of a component being moved: arrows
/// along the three axes and squares for the three planes. Dragging a handle moves the ball along that axis or in
/// that plane; when it is let go, that operator runs with the same arguments and the place the ball was moved to
/// (tx, ty, tz, in millimetres).
/// </summary>
/// <param name="Radius">In millimetres of the model; never drawn smaller than a few pixels.</param>
public sealed record ViewMarker(Mathematics.Vec3d At, double Radius, Imaging.ColorRgba Color, string? Label = null, bool Strong = false,
    string? ClickOp = null, IReadOnlyDictionary<string, object?>? ClickArgs = null, string? DragOp = null, string? MoveOp = null);

/// <summary>
/// A colour scale an add-on workspace asks the 3D view to show in its corner: what the colours of a picture in the
/// view stand for. <paramref name="Colors"/> run evenly from the bottom of the bar (low) to the top (high);
/// <paramref name="Ticks"/> are labels at places along it (0 = bottom, 1 = top), with their units.
/// </summary>
public sealed record ViewLegend(string Title, IReadOnlyList<Imaging.ColorRgba> Colors, IReadOnlyList<(double At, string Label)> Ticks);

/// <summary>Keyboard shortcut binding (Blender keymap item).</summary>
/// <param name="Chord">Normalised key combination, modifiers ordered Ctrl, Shift, Alt: "Ctrl+Shift+S", "E".</param>
/// <param name="Context">
/// "sketch" bindings apply only while editing a sketch and win over "global" ones for the same chord.
/// </param>
/// <param name="Args">Fixed arguments passed to the operator, or null.</param>
public sealed record KeyMapItem(string Chord, string OperatorId, string Context = "global", IReadOnlyDictionary<string, object?>? Args = null);

/// <summary>
/// UI-independent registration of menus, toolbars and keymaps (Blender registers these from Python; here
/// from C#). The UI renders whatever is registered, so add-ons extend the interface without touching it.
/// </summary>
public static class UiRegistry
{
    private static readonly object Gate = new();
    // Menu id ("file", "file.import", "create", "toolbar.Design.CONSTRUCT") → its entries in display order.
    private static readonly Dictionary<string, List<MenuItem>> MenuTable = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<ToolbarGroup> Groups = new();
    private static readonly List<WorkspaceDef> WorkspaceList = new();
    private static readonly List<PanelDef> PanelList = new();
    private static readonly List<(string Workspace, Func<Session.CadSession, IEnumerable<ViewMarker>> Source)> MarkerSources = new();
    private static readonly List<(string Workspace, Func<Session.CadSession, IEnumerable<ViewLegend>> Source)> LegendSources = new();
    private static readonly List<KeyMapItem> Keys = new();
    public static event Action? Changed;

    // Built on first use. Touching OperatorRegistry in RegisterDefaults also runs its static constructor, so every
    // built-in operator (and its default shortcut) exists before the keymap is filled.
    static UiRegistry()
    {
        RegisterDefaults();
        OperatorRegistry.Changed += SyncOperatorKeys;
    }

    /// <summary>Adds default shortcuts of operators registered after start-up (UI, add-ons).</summary>
    private static void SyncOperatorKeys()
    {
        bool added = false;
        lock (Gate)
            foreach (var op in OperatorRegistry.All)
            {
                // Skip operators that already have a binding, and never take a chord that is already bound in the
                // same context: the first registration of a chord keeps it.
                if (op.Shortcut == null || Keys.Any(k => k.OperatorId == op.IdName)) continue;
                var chord = NormalizeChord(op.Shortcut);
                var ctx = op.Category == "sketch" ? "sketch" : "global";
                if (Keys.Any(k => k.Chord == chord && k.Context == ctx)) continue;
                Keys.Add(new KeyMapItem(chord, op.IdName, ctx));
                added = true;
            }
        if (added) Changed?.Invoke();
    }

    public static IReadOnlyList<MenuItem> Menu(string id) { lock (Gate) return MenuTable.TryGetValue(id, out var l) ? l.ToList() : new List<MenuItem>(); }
    public static IReadOnlyList<string> MenuIds { get { lock (Gate) return MenuTable.Keys.ToList(); } }

    /// <summary>
    /// Appends <paramref name="item"/> to a menu (created if new), or inserts it right after the entry that calls
    /// <paramref name="afterOperator"/>, looking one submenu level deep; appended if that operator is not found.
    /// </summary>
    public static void AddMenuItem(string menuId, MenuItem item, string? afterOperator = null)
    {
        lock (Gate)
        {
            if (!MenuTable.TryGetValue(menuId, out var list)) MenuTable[menuId] = list = new();
            var i = afterOperator == null ? -1 : list.FindIndex(m => m.OperatorId == afterOperator);
            if (i < 0 && afterOperator != null)
            {
                // The operator may sit in a submenu of this menu (File → Import / Export): insert next to it there.
                foreach (var sub in list.Where(m => m.SubMenu != null).Select(m => m.SubMenu!).ToList())
                    if (MenuTable.TryGetValue(sub, out var sl) && sl.FindIndex(m => m.OperatorId == afterOperator) is var j and >= 0)
                    {
                        list = sl; i = j; break;
                    }
            }
            if (i >= 0) list.Insert(i + 1, item); else list.Add(item);
        }
        Changed?.Invoke();
    }

    public static IReadOnlyList<ToolbarGroup> Toolbar(string workspace) { lock (Gate) return Groups.Where(g => g.Workspace == workspace).OrderBy(g => g.Order).ToList(); }

    /// <summary>
    /// Adds a button to a workspace toolbar group (groups are created in first-use order); duplicates are ignored.
    /// </summary>
    public static void AddToolbarButton(string workspace, string group, string operatorId)
    {
        lock (Gate)
        {
            var g = Groups.FirstOrDefault(x => x.Workspace == workspace && x.Name == group);
            if (g == null) Groups.Add(g = new ToolbarGroup { Workspace = workspace, Name = group, Order = Groups.Count(x => x.Workspace == workspace) });
            if (!g.Operators.Contains(operatorId)) g.Operators.Add(operatorId);
        }
        Changed?.Invoke();
    }

    /// <summary>The workspaces add-ons have brought, in the order they were added.</summary>
    public static IReadOnlyList<WorkspaceDef> Workspaces { get { lock (Gate) return WorkspaceList.ToList(); } }
    public static WorkspaceDef? FindWorkspace(string? keyOrLabel)
    {
        if (string.IsNullOrWhiteSpace(keyOrLabel)) return null;
        lock (Gate) return WorkspaceList.FirstOrDefault(w => w.Key.Equals(keyOrLabel.Trim(), StringComparison.OrdinalIgnoreCase) || w.Label.Equals(keyOrLabel.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Adds a workspace; adding the same key again is ignored.</summary>
    public static void AddWorkspace(WorkspaceDef workspace)
    {
        lock (Gate)
        {
            if (WorkspaceList.Any(w => w.Key == workspace.Key)) return;
            WorkspaceList.Add(workspace);
        }
        Changed?.Invoke();
    }

    public static IReadOnlyList<PanelDef> Panels(string workspace) { lock (Gate) return PanelList.Where(p => p.Workspace == workspace).ToList(); }

    /// <summary>Adds a panel to an add-on workspace; one with the same key replaces the earlier.</summary>
    public static void AddPanel(PanelDef panel)
    {
        lock (Gate)
        {
            PanelList.RemoveAll(p => p.Workspace == panel.Workspace && p.Key == panel.Key);
            PanelList.Add(panel);
        }
        Changed?.Invoke();
    }

    /// <summary>The balls the workspace's add-on wants drawn over the 3D view just now (see <see cref="ViewMarker"/>).</summary>
    public static IReadOnlyList<ViewMarker> ViewMarkers(string workspace, Session.CadSession session)
    {
        List<Func<Session.CadSession, IEnumerable<ViewMarker>>> sources;
        lock (Gate) sources = MarkerSources.Where(m => m.Workspace == workspace).Select(m => m.Source).ToList();
        return sources.SelectMany(src => src(session)).ToList();
    }

    public static void AddViewMarkers(string workspace, Func<Session.CadSession, IEnumerable<ViewMarker>> source)
    {
        lock (Gate) MarkerSources.Add((workspace, source));
    }

    /// <summary>The colour scales the workspace's add-on wants shown in the 3D view just now (see <see cref="ViewLegend"/>).</summary>
    public static IReadOnlyList<ViewLegend> ViewLegends(string workspace, Session.CadSession session)
    {
        List<Func<Session.CadSession, IEnumerable<ViewLegend>>> sources;
        lock (Gate) sources = LegendSources.Where(m => m.Workspace == workspace).Select(m => m.Source).ToList();
        return sources.SelectMany(src => src(session)).ToList();
    }

    public static void AddViewLegends(string workspace, Func<Session.CadSession, IEnumerable<ViewLegend>> source)
    {
        lock (Gate) LegendSources.Add((workspace, source));
    }

    /// <summary>Sets how many commands of a toolbar group are drawn as buttons (the rest stay in its dropdown).</summary>
    public static void ShowButtons(string workspace, string group, int count)
    {
        lock (Gate)
        {
            var g = Groups.FirstOrDefault(x => x.Workspace == workspace && x.Name == group);
            if (g != null) g.Shown = count;
        }
        Changed?.Invoke();
    }

    public static IReadOnlyList<KeyMapItem> KeyMap { get { lock (Gate) return Keys.ToList(); } }

    /// <summary>
    /// Binds a chord, replacing whatever that chord did in the same context (add-ons override defaults).
    /// </summary>
    public static void AddKey(KeyMapItem item)
    {
        lock (Gate)
        {
            Keys.RemoveAll(k => k.Chord.Equals(item.Chord, StringComparison.OrdinalIgnoreCase) && k.Context == item.Context);
            Keys.Add(item);
        }
        Changed?.Invoke();
    }

    /// <summary>Normalises a chord: "ctrl+shift+s" → "Ctrl+Shift+S".</summary>
    public static string NormalizeChord(string chord)
    {
        var parts = chord.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var mods = new List<string>();
        string key = "";
        foreach (var p in parts)
        {
            switch (p.ToLowerInvariant())
            {
                case "ctrl": case "control": case "cmd": mods.Add("Ctrl"); break;
                case "shift": mods.Add("Shift"); break;
                case "alt": case "option": mods.Add("Alt"); break;
                // The key itself: single characters upper-cased ("s" → "S"), names capitalised ("enter" → "Enter").
                // "cmd" is folded into Ctrl above, so macOS-style chords map to the same bindings.
                default: key = p.Length == 1 ? p.ToUpperInvariant() : char.ToUpperInvariant(p[0]) + p[1..]; break;
            }
        }
        var ordered = new[] { "Ctrl", "Shift", "Alt" }.Where(mods.Contains);
        return string.Join("+", ordered.Append(key));
    }

    private static void RegisterDefaults()
    {
        // ---- toolbar (Design workspace) ----
        void Tb(string group, params string[] ops) { foreach (var o in ops) AddToolbarButton("Design", group, o); }
        Tb("CREATE", "sketch.create", "feature.extrude", "feature.revolve", "feature.sweep", "feature.loft", "feature.hole",
           "feature.box", "feature.cylinder", "feature.sphere", "feature.dome", "feature.oval_dome", "feature.torus", "feature.cone", "feature.polyhedron", "feature.coil", "feature.pipe", "feature.route_pipe", "feature.mirror", "feature.rectangular_pattern", "feature.circular_pattern");
        Tb("MODIFY", "feature.press_pull", "feature.offset_face", "feature.fillet", "feature.chamfer", "feature.shell", "feature.infill", "feature.draft", "feature.combine",
           "feature.split_body", "feature.move", "feature.scale", "body.appearance", "body.delete");
        Tb("ASSEMBLE", "component.from_bodies", "feature.joint", "assembly.as_built_joint", "component.ground", "assembly.drive_joint", "view3d.motion",
           "view3d.explode_tool", "assembly.auto_explode", "assembly.explode_reset");
        // Sheet metal: the rule first (thickness, bend radius, K-factor), then the tools in the order a part is made.
        Tb("SHEET METAL", "sheet.rule", "feature.sheet_flange", "feature.sheet_contour_flange", "feature.sheet_edge_flange", "feature.sheet_bend", "feature.sheet_hem",
           "feature.sheet_unfold", "feature.sheet_refold", "feature.sheet_flat_pattern", "export.flat_pattern");
        Tb("CONSTRUCT", "feature.construction_plane", "feature.construction_axis", "feature.construction_point");
        Tb("INSPECT", "inspect.measure", "inspect.properties", "inspect.interference", "inspect.section");
        Tb("INSERT", "insert.file", "insert.kicad", "body.decal", "insert.linked_model");
        // Fusion's Utilities → MAKE: send the bodies to a slicer.
        Tb("MAKE", "export.3d_print");
        // ---- sketch contextual toolbar ----
        void Sk(string group, params string[] ops) { foreach (var o in ops) AddToolbarButton("Sketch", group, o); }
        Sk("CREATE", "sketch.tool_line", "sketch.tool_rectangle", "sketch.tool_center_rectangle", "sketch.tool_circle", "sketch.tool_arc",
           "sketch.tool_polygon", "sketch.tool_slot", "sketch.tool_spline", "sketch.tool_point");
        Sk("CREATE", "sketch.tool_text");
        Tb("CREATE", "feature.emboss");
        Sk("MODIFY", "sketch.tool_trim", "sketch.tool_extend", "sketch.tool_fillet", "sketch.offset", "sketch.project", "sketch.toggle_construction");
        Sk("CONSTRAINTS", "sketch.tool_dimension", "sketch.constrain_coincident", "sketch.constrain_horizontal", "sketch.constrain_vertical",
           "sketch.constrain_parallel", "sketch.constrain_perpendicular", "sketch.constrain_tangent", "sketch.constrain_equal",
           "sketch.constrain_concentric", "sketch.constrain_midpoint", "sketch.constrain_collinear", "sketch.constrain_symmetric", "sketch.constrain_fix");
        Sk("FINISH", "sketch.finish");

        // ---- menus ----
        void M(string menu, params MenuItem[] items) { foreach (var i in items) AddMenuItem(menu, i); }
        foreach (var sample in SampleLibrary.Names())
            AddMenuItem("samples", MenuItem.Op("wm.open_sample", SampleLibrary.Label(sample), new Dictionary<string, object?> { ["name"] = sample },
                tooltip: SampleLibrary.Description(sample) + $" ({sample})", busy: $"Building the sample {sample}…"));
        // Imports and exports are grouped in File → Import / Export; items added later next to one of them land in the submenu.
        M("file.import", MenuItem.Op("insert.file"), MenuItem.Op("insert.linked_model"), MenuItem.Op("insert.kicad"));
        M("file.export", MenuItem.Op("export.file"), MenuItem.Sep(), MenuItem.Op("render.save_image", "Save Render..."));
        M("file", MenuItem.Op("wm.new"), MenuItem.Op("wm.open"), MenuItem.Sub("Open Sample", "samples"), MenuItem.Op("wm.tab_close"), MenuItem.Sep(), MenuItem.Op("wm.save"), MenuItem.Op("wm.save_as"), MenuItem.Op("library.save_copy"), MenuItem.Op("library.save_outside"),
            MenuItem.Op("history.mark_version"), MenuItem.Sep(), MenuItem.Sub("Import", "file.import"), MenuItem.Sub("Export", "file.export"), MenuItem.Sep(),
            MenuItem.Op("wm.quit", "Quit"));
        M("edit", MenuItem.Op("ed.undo"), MenuItem.Op("ed.redo"), MenuItem.Op("ed.repeat_last"), MenuItem.Sep(),
            MenuItem.Op("select.all"), MenuItem.Op("select.none"), MenuItem.Sep(), MenuItem.Op("wm.search_operator", "Search Commands..."), MenuItem.Op("wm.preferences", "Preferences..."), MenuItem.Op("wm.features", "Features..."));
        M("create", FeatureRegistry.All.Where(f => f.Category == "Create" && !f.Hidden).OrderBy(f => f.Order).Select(f => MenuItem.Op(f.OperatorId)).Prepend(MenuItem.Op("sketch.create"))
            .Append(MenuItem.Sep()).Append(MenuItem.Sub("Sheet Metal", "sheetmetal")).ToArray());
        M("sheetmetal", FeatureRegistry.All.Where(f => f.Category == "Sheet Metal" && !f.Hidden).OrderBy(f => f.Order).Select(f => MenuItem.Op(f.OperatorId)).Prepend(MenuItem.Sep()).Prepend(MenuItem.Op("sheet.rule"))
            .Append(MenuItem.Sep()).Append(MenuItem.Op("sheet.flat_report")).Append(MenuItem.Op("export.flat_pattern")).ToArray());
        M("modify", FeatureRegistry.All.Where(f => f.Category == "Modify" && !f.Hidden).OrderBy(f => f.Order).Select(f => MenuItem.Op(f.OperatorId))
            .Append(MenuItem.Sep()).Append(MenuItem.Op("body.appearance")).Append(MenuItem.Op("body.decal")).Append(MenuItem.Op("body.visibility")).Append(MenuItem.Op("body.delete")).ToArray());
        // Construct: one entry per kind of plane (Fusion lists Offset Plane, Plane at Angle, Tangent Plane, ... separately);
        // each opens Construction Plane set to that type. The toolbar's CONSTRUCT dropdown shows the same list.
        MenuItem Plane(string label, string mode, string tip, string? angle = null) =>
            new(label, "feature.construction_plane", Args: angle == null ? new Dictionary<string, object?> { ["mode"] = mode } : new Dictionary<string, object?> { ["mode"] = mode, ["angle"] = angle },
                Icon: "plane", Tooltip: tip);
        var construct = new[]
        {
            Plane("Offset Plane", "Offset", "A plane parallel to a plane or planar face, at a distance."),
            Plane("Plane at Angle", "AtAngle", "A plane through an axis, a straight edge or a tube's axis, turned by an angle about it."),
            Plane("Midplane", "Midplane", "A plane halfway between two planes or planar faces."),
            Plane("Tangent to Tube", "TangentToFace", "A plane touching a tube (pick its round face or a circular edge), turned an angle round it and slid along it.", "0 deg"),
            Plane("Across Tube", "AcrossAxis", "The cross-section of a tube or axis, tilted by an angle (miter cuts)."),
            MenuItem.Sep(),
            MenuItem.Op("feature.construction_axis", tooltip: "An axis through a tube (its round face), a straight or circular edge, or a sketch line."),
            MenuItem.Op("feature.construction_point"),
        };
        M("construct", construct);
        M("toolbar.Design.CONSTRUCT", construct);
        M("inspect", MenuItem.Op("inspect.measure"), MenuItem.Op("inspect.properties"), MenuItem.Op("inspect.interference"), MenuItem.Op("inspect.section"));
        M("view", MenuItem.Op("view3d.home", "Home View"), MenuItem.Op("view3d.fit", "Fit All"), MenuItem.Sep(),
            MenuItem.Op("view3d.view", "Front", new Dictionary<string, object?> { ["direction"] = "Front" }),
            MenuItem.Op("view3d.view", "Top", new Dictionary<string, object?> { ["direction"] = "Top" }),
            MenuItem.Op("view3d.view", "Right", new Dictionary<string, object?> { ["direction"] = "Right" }),
            MenuItem.Op("view3d.view", "Isometric", new Dictionary<string, object?> { ["direction"] = "Iso" }), MenuItem.Sep(),
            MenuItem.Op("view3d.toggle_ortho", "Perspective/Orthographic"), MenuItem.Op("view3d.display_mode", "Display Mode"));
        M("help", MenuItem.Op("wm.welcome", "Welcome"), MenuItem.Op(PlatformLimits.InstallOperator, "Install TarazedCad..."), MenuItem.Op("wm.shortcuts", "Keyboard Shortcuts"), MenuItem.Op("wm.about", "About TarazedCad"));
        // DXF: import as a sketch (also into the active sketch), export a sketch or planar faces.
        AddMenuItem("file", MenuItem.Op("sketch.import_dxf"), afterOperator: "insert.file");
        AddMenuItem("file", MenuItem.Op("export.dxf"), afterOperator: "export.file");
        AddMenuItem("file", MenuItem.Op("export.flat_pattern"), afterOperator: "export.dxf");
        AddMenuItem("file", MenuItem.Op("export.3d_print"), afterOperator: "export.file");
        Tb("INSERT", "sketch.import_dxf");
        Sk("CREATE", "sketch.import_dxf");
        // Drawing workspace: sheets, views, annotation, output (tool operators live in the UI assembly).
        void Dw(string group, params string[] ops) { foreach (var o in ops) AddToolbarButton("Drawing", group, o); }
        Dw("SHEET", "drawing.new_sheet");
        Dw("VIEWS", "drawing.tool_base_view", "drawing.tool_projected_view", "drawing.tool_section_view", "drawing.tool_offset_section", "drawing.tool_half_section", "drawing.tool_broken_out", "drawing.tool_detail_view");
        Dw("ANNOTATE", "drawing.tool_dimension", "drawing.tool_fold_dimensions", "drawing.tool_hole_callout", "drawing.tool_note", "drawing.tool_feature_control", "drawing.tool_datum");
        Dw("OUTPUT", "drawing.export_pdf", "drawing.export_dxf");
        AddMenuItem("file", MenuItem.Op("drawing.export_pdf"), afterOperator: "export.dxf");
        AddMenuItem("file", MenuItem.Op("drawing.export_dxf"), afterOperator: "drawing.export_pdf");

        // ---- threads, hardware library, panel cutouts ----
        Tb("MODIFY", "feature.thread");
        Tb("INSERT", "insert.hardware", "feature.panel_cutout");
        M("inspect", MenuItem.Op("inspect.threads"));

        // ---- configurations (design variants) ----
        AddMenuItem("modify", MenuItem.Sep());
        AddMenuItem("modify", new MenuItem("Configurations...", "wm.configurations", Icon: "config"));
        AddMenuItem("file", new MenuItem("Export Configurations...", "wm.configurations", Args: new Dictionary<string, object?> { ["export"] = true }, Icon: "export"), afterOperator: "export.dxf");

        // ---- keymap: from operator and feature attributes ----
        // Operators in the "sketch" category bind in the sketch context, everything else globally (see KeyMapItem).
        foreach (var op in OperatorRegistry.All)
            if (op.Shortcut != null)
                Keys.Add(new KeyMapItem(NormalizeChord(op.Shortcut), op.IdName, op.Category == "sketch" ? "sketch" : "global"));
        Keys.Add(new KeyMapItem("Ctrl+Shift+Z", "ed.redo"));
        Keys.Add(new KeyMapItem("F3", "wm.search_operator"));
    }
}

/// <summary>Add-on contract: a DLL in the add-ons folder with a class implementing this interface.</summary>
public interface IAddon
{
    string Name { get; }
    string Description { get; }
    /// <summary>Register operators, features, menu items, toolbar buttons and keys.</summary>
    void Register(AddonContext context);
}

public sealed class AddonContext
{
    internal AddonContext(Assembly assembly) { Assembly = assembly; }
    public Assembly Assembly { get; }
    public void RegisterOperatorsAndFeatures() { FeatureRegistry.RegisterAssembly(Assembly); OperatorRegistry.RegisterAssembly(Assembly); }
    public void AddMenuItem(string menu, MenuItem item) => UiRegistry.AddMenuItem(menu, item);
    public void AddToolbarButton(string workspace, string group, string operatorId) => UiRegistry.AddToolbarButton(workspace, group, operatorId);
    /// <summary>Adds a workspace of the add-on's own; fill its toolbar with AddToolbarButton(key, group, operator).</summary>
    public void AddWorkspace(string key, string label, string icon, string lane) => UiRegistry.AddWorkspace(new WorkspaceDef(key, label, icon, lane));
    public void AddPanel(PanelDef panel) => UiRegistry.AddPanel(panel);
    public void AddViewMarkers(string workspace, Func<Session.CadSession, IEnumerable<ViewMarker>> source) => UiRegistry.AddViewMarkers(workspace, source);
    /// <summary>Colour scales shown in the 3D view's corner while the workspace is open (see <see cref="ViewLegend"/>).</summary>
    public void AddViewLegends(string workspace, Func<Session.CadSession, IEnumerable<ViewLegend>> source) => UiRegistry.AddViewLegends(workspace, source);
    public void ShowButtons(string workspace, string group, int count) => UiRegistry.ShowButtons(workspace, group, count);
    public void AddShortcut(string chord, string operatorId, string context = "global") => UiRegistry.AddKey(new KeyMapItem(UiRegistry.NormalizeChord(chord), operatorId, context));
}

/// <param name="Skipped">True for an add-on that was not loaded because its feature set is switched off.</param>
public sealed record AddonInfo(string Name, string Description, string Path, string? Error, bool Skipped = false);

/// <summary>Loads add-on assemblies (Blender add-ons, compiled C#).</summary>
public static class AddonLoader
{
    private static readonly List<AddonInfo> Loaded = new();
    public static IReadOnlyList<AddonInfo> Addons => Loaded;

    /// <summary>
    /// Loads every add-on DLL of a folder. One whose feature set is switched off (Settings > Features) is NOT loaded:
    /// it is only listed, from what <paramref name="remembered"/> (the preferences) knows of it, so that it can be
    /// switched on again; an add-on that is off does none of its work at start-up.
    /// </summary>
    public static IReadOnlyList<AddonInfo> LoadDirectory(string dir, IReadOnlyList<AddonMemo>? remembered = null)
    {
        var results = new List<AddonInfo>();
        if (!Directory.Exists(dir)) return results;
        foreach (var dll in Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly))
        {
            var id = FeatureSets.AddonId(dll);
            if (!FeatureSets.IsOn(id))
            {
                var memo = remembered?.FirstOrDefault(m => m.Id == id) ?? new AddonMemo { Id = id };
                FeatureSets.Remember(memo, dll);
                results.Add(new AddonInfo(memo.Name.Length > 0 ? memo.Name : Path.GetFileNameWithoutExtension(dll), memo.Description, dll, null, Skipped: true));
                continue;
            }
            results.AddRange(LoadAssembly(dll));
        }
        return results;
    }

    /// <summary>
    /// Loads one DLL: registers its [Operator] and feature classes, then calls Register on each
    /// <see cref="IAddon"/> in it. A DLL that fails to load is listed with its error instead of stopping the
    /// application.
    /// </summary>
    public static IReadOnlyList<AddonInfo> LoadAssembly(string path) => Load(() => Assembly.LoadFrom(path), path);

    /// <summary>
    /// Registers an add-on that is built into the program rather than found as a DLL in a folder (the browser
    /// version, which has no folders to load DLLs from). <paramref name="fileName"/> is the DLL's name it would have
    /// had ("FlowLab.dll"): its feature set's id comes from it, so Settings > Features and the preferences treat it
    /// as the same add-on. It is registered even when its set is off, as a design holding its features must still be
    /// read (see <see cref="FeatureSets.LoadFor"/>); its tools stay hidden while the set is off.
    /// </summary>
    public static IReadOnlyList<AddonInfo> LoadCompiledIn(Assembly assembly, string fileName)
    {
        if (Loaded.Any(a => a.Path == fileName && a.Error == null)) return Loaded.Where(a => a.Path == fileName).ToList();
        return Load(() => assembly, fileName);
    }

    private static IReadOnlyList<AddonInfo> Load(Func<Assembly> load, string path)
    {
        var results = new List<AddonInfo>();
        // What the DLL brings is what is registered after it that was not there before: its commands, its feature
        // types and its workspaces. That is its feature set (Settings > Features), to be switched as one.
        var opsBefore = OperatorRegistry.All.Select(o => o.IdName).ToHashSet();
        var featuresBefore = FeatureRegistry.All.Select(f => f.IdName).ToHashSet();
        var workspacesBefore = UiRegistry.Workspaces.Select(w => w.Key).ToHashSet();
        try
        {
            var asm = load();
            var addonTypes = asm.GetTypes().Where(t => !t.IsAbstract && typeof(IAddon).IsAssignableFrom(t)).ToList();
            var ctx = new AddonContext(asm);
            ctx.RegisterOperatorsAndFeatures();
            foreach (var t in addonTypes)
            {
                var addon = (IAddon)Activator.CreateInstance(t)!;
                addon.Register(ctx);
                results.Add(new AddonInfo(addon.Name, addon.Description, path, null));
            }
            if (addonTypes.Count == 0) results.Add(new AddonInfo(Path.GetFileNameWithoutExtension(path), "Operators/features only", path, null));
        }
        catch (Exception e) when (e is BadImageFormatException or FileLoadException or ReflectionTypeLoadException or TypeLoadException or ArgumentException or InvalidOperationException)
        {
            results.Add(new AddonInfo(Path.GetFileNameWithoutExtension(path), "", path, e.Message));
        }
        var newFeatures = FeatureRegistry.All.Select(f => f.IdName).Where(f => !featuresBefore.Contains(f)).ToList();
        FeatureSets.RegisterAddon(path, results[0].Name, results[0].Description,
            OperatorRegistry.All.Select(o => o.IdName).Where(o => !opsBefore.Contains(o)).Concat(newFeatures.Select(f => "feature." + f)),
            UiRegistry.Workspaces.Select(w => w.Key).Where(w => !workspacesBefore.Contains(w)), newFeatures, results.FirstOrDefault(r => r.Error != null)?.Error);
        Loaded.RemoveAll(a => a.Path == path);
        Loaded.AddRange(results);
        return results;
    }
}
