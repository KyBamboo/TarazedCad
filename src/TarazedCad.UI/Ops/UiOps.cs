using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Rna;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Viewport;

namespace TarazedCad.UI.Ops;

/// <summary>Base for operators that need the interactive UI.</summary>
/// <remarks>
/// These operators drive the window rather than the design: views, panels, workspaces, tools. They reach the UI
/// through <see cref="Workbench.Current"/>, which is null when TarazedCad runs without a window (scripts, batch
/// export), so Poll refuses them there. Most are declared with <c>Flags = OpFlags.None</c>: no undo step and no
/// journal line, since they do not change the document.
/// </remarks>
public abstract class UiOperator : Operator
{
    protected static Workbench? Wb => Workbench.Current;
    public override bool Poll(OpContext ctx) { PollMessage = "Requires the interactive UI."; return Wb != null; }
}

[Operator("view3d.home", "Home View", Icon = "home", Flags = OpFlags.None, Shortcut = "Home")]
public sealed class ViewHomeOp : UiOperator
{ public override OpStatus Execute(OpContext ctx) { Wb!.View3D?.Home(); Wb.View3D?.FitAll(); return OpStatus.Finished; } }

[Operator("view3d.fit", "Fit All", Icon = "fit", Flags = OpFlags.None, Shortcut = "F6")]
public sealed class ViewFitOp : UiOperator
{ public override OpStatus Execute(OpContext ctx) { Wb!.View3D?.FitAll(); return OpStatus.Finished; } }

[Operator("view3d.view", "Standard View", Icon = "camera", Flags = OpFlags.None)]
public sealed class ViewDirectionOp : UiOperator
{
    [Prop("Direction")] public string Direction { get; set; } = "Front";
    public override OpStatus Execute(OpContext ctx) { Wb!.View3D?.SetView(Direction); return OpStatus.Finished; }
}

[Operator("view3d.animation", "Animation Player", Description = "Preview an imported glTF animation in the 3D view without changing the document (Set Pose stores a pose).", Icon = "play", Flags = OpFlags.None)]
public sealed class ViewAnimationOp : UiOperator
{
    [Prop("Feature", Description = "Import feature id or name; empty = the current or first animated import.")] public string Feature { get; set; } = "";
    [Prop("Animation", Description = "Name or number; empty = keep.")] public string Animation { get; set; } = "";
    [Prop("Time", Min = -1, Max = 1e6, Description = "Seconds; −1 = keep.")] public double Time { get; set; } = -1;
    [Prop("Play")] public bool Play { get; set; }
    [Prop("Stop", Description = "Close the preview and show the stored poses.")] public bool Stop { get; set; }
    public override OpStatus Execute(OpContext ctx)
    {
        var v = Wb!.View3D;
        if (v == null) return Fail(ctx, "No 3D view.");
        if (Stop) { v.StopPose(); return OpStatus.Finished; }
        // Time −1 (the default) passes null: keep the player's current time.
        var err = v.ShowPose(Feature, Animation, Time >= 0 ? Time : null, Play);
        return err == null ? OpStatus.Finished : Fail(ctx, err);
    }
}

[Operator("view3d.toggle_ortho", "Perspective/Orthographic", Icon = "camera", Flags = OpFlags.None)]
public sealed class ViewOrthoOp : UiOperator
{
    public override OpStatus Execute(OpContext ctx)
    {
        if (Wb!.View3D is { } v) { v.Camera.Orthographic = !v.Camera.Orthographic; Wb.RequestRedraw(); }
        return OpStatus.Finished;
    }
}

[Operator("view3d.display_mode", "Display Mode", Icon = "display", Flags = OpFlags.None)]
public sealed class ViewDisplayModeOp : UiOperator
{
    [Prop("Mode")] public DisplayMode Mode { get; set; } = DisplayMode.ShadedWithEdges;
    public override OpStatus Execute(OpContext ctx) { if (Wb!.View3D is { } v) v.Mode = Mode; return OpStatus.Finished; }
}

[Operator("wm.quit", "Quit", Icon = "close", Flags = OpFlags.None, Shortcut = "Ctrl+Q")]
public sealed class QuitOp : UiOperator
{ public override OpStatus Execute(OpContext ctx) { Wb!.Quit(); return OpStatus.Finished; } }

[Operator("wm.search_operator", "Search Commands", Icon = "search", Flags = OpFlags.None)]
public sealed class SearchOp : UiOperator
{ public override OpStatus Execute(OpContext ctx) { Wb!.OpenSearch(); return OpStatus.Finished; } }

[Operator("wm.preferences", "Preferences", Icon = "gear", Flags = OpFlags.None)]
public sealed class PreferencesOp : UiOperator
{
    [Prop("Section", Description = "Open it at one of its sections: theme (Interface), viewcube (View Cube), library, features, gpu, kicad, print3d. Empty = as it was left.")]
    public string Section { get; set; } = "";
    public override OpStatus Execute(OpContext ctx) { Wb!.ShowDocumentSettings(Section.Trim().Length > 0 ? Section.Trim() : null); return OpStatus.Finished; }
}

/// <summary>
/// The open dialog's See through (the author's list of 22 Dec, item 6) as a command, for scripts and the command
/// search: every body drawn see-through while a hollow is being made. The view only; not kept, not undoable.
/// </summary>
[Operator("dialog.see_through", "See Through", Description = "While a hollow is being made (a Cylinder, Box, Cone or Dome with Hollow on, or a Shell): draw every body see-through, so every wall inside shows. The view only, for the time being: off again when the dialog closes.", Icon = "eye", Flags = OpFlags.None)]
public sealed class SeeThroughOp : UiOperator
{
    [Prop("On", Description = "True to see through, false to see the bodies as they are. Not given: the other way round from now.")]
    public bool? On { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var dialog = Wb!.Dialog;
        if (dialog.Session?.Feature is not { } f || !Editors.FeatureDialog.OffersSeeThrough(f))
        {
            ctx.Session.Report(ReportLevel.Error, "See through is for a hollow being made: open a Cylinder, Box, Cone or Dome with Hollow on, or a Shell, first.");
            return OpStatus.Cancelled;
        }
        dialog.SeeThrough = On ?? !dialog.SeeThrough;
        Wb.RequestRedraw();
        return OpStatus.Finished;
    }
}

/// <summary>
/// What the 3D view's corner shows (Preferences > View Cube does the same): one of the eleven shapes, and whether the
/// labelled cube comes up round a shape under the pointer. Kept in the preferences, not in the design.
/// </summary>
[Operator("prefs.view_cube", "View Cube", Description = "Choose what the 3D view's corner shows to say which way the view looks: a car, a plane, the labelled box, a bird, a boat, a helicopter, a submarine, a house, a dog, a rocket or Santa's sleigh.", Icon = "home", Flags = OpFlags.None)]
public sealed class ViewCubeOp : UiOperator
{
    [Prop("Shape", Description = "Car, Plane, Box, Bird, Boat, Helicopter, Submarine, House, Dog, Rocket or Sleigh. Empty = leave it as it is. A shape given is kept all year (until it is given, the car gives way to the sleigh at Christmas).")]
    public string Shape { get; set; } = "";
    [Prop("Box on Hover", Description = "With a shape: the labelled box comes up round it while the pointer is over it, so that its faces, edges and corners can be clicked. Not given = leave it as it is.")]
    public bool? BoxOnHover { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var prefs = Wb!.Prefs;
        if (Shape.Trim().Length > 0)
        {
            if (!Viewport.ViewCubeShapes.TryParse(Shape, out var shape))
            {
                ctx.Session.Report(ReportLevel.Error, $"'{Shape}' is not a view cube shape. There are: {string.Join(", ", Viewport.ViewCubeShapes.All.Select(a => a.Name))}.");
                return OpStatus.Cancelled;
            }
            prefs.ViewCube = Viewport.ViewCubeShapes.NameOf(shape);
            // (Chosen: the shape stays whatever the time of year, the car too.)
            prefs.ViewCubeChosen = true;
        }
        if (BoxOnHover is { } on) prefs.ViewCubeBoxOnHover = on;
        prefs.Save();
        Wb.RequestRedraw();
        ctx.Session.Report(ReportLevel.Info, $"View cube: {prefs.ViewCube}" + (Viewport.ViewCubeShapes.Parse(prefs.ViewCube) == Viewport.ViewCubeShape.Box ? "." : prefs.ViewCubeBoxOnHover ? ", with the box under the pointer." : ", without the box under the pointer."));
        return OpStatus.Finished;
    }
}

/// <summary>Edit > Features...: the settings, open at the list of feature sets (Settings > Features).</summary>
[Operator("wm.features", "Features", Description = "Choose which sets of tools are shown: Sheet Metal, Drawings, Rendering, each add-on. Designs made with a set that is off still open.", Icon = "gear", Flags = OpFlags.None)]
public sealed class FeaturesOp : UiOperator
{ public override OpStatus Execute(OpContext ctx) { Wb!.ShowDocumentSettings("features"); return OpStatus.Finished; } }

[Operator("wm.about", "About", Icon = "info", Flags = OpFlags.None)]
public sealed class AboutOp : UiOperator
{ public override OpStatus Execute(OpContext ctx) { Wb!.ShowAboutDialog(); return OpStatus.Finished; } }

[Operator("wm.welcome", "Welcome", Description = "What TarazedCad is, how to move the view, and a quick start: a new design, a file, or a sample.", Icon = "info", Flags = OpFlags.None)]
public sealed class WelcomeOp : UiOperator
{
    [Prop("Examples", Description = "Open it at the list of every sample (what its \"More examples\" button shows).")] public bool Examples { get; set; }
    public override OpStatus Execute(OpContext ctx) { Wb!.ShowWelcomeDialog(Examples); return OpStatus.Finished; }
}

/// <summary>
/// Help > Install TarazedCad...: the browser version installed as an app of its own (its own window, an icon among
/// the system's apps). Only where the platform offers it now (PlatformLimits: nowhere on the desktop; in a page when
/// the browser has said the page can be installed); otherwise it is in no menu, and says why if called.
/// </summary>
[Operator(PlatformLimits.InstallOperator, "Install TarazedCad...", Description = "Install TarazedCad as an app of its own: its own window, and an icon among your apps.", Icon = "install", Flags = OpFlags.None)]
public sealed class InstallOp : UiOperator
{
    public override bool Poll(OpContext ctx)
    {
        if (PlatformLimits.WhyNot(PlatformLimits.InstallOperator) is { } why) { PollMessage = why; return false; }
        return base.Poll(ctx);
    }
    public override OpStatus Execute(OpContext ctx) { PlatformLimits.Install?.Invoke(); return OpStatus.Finished; }
}

[Operator("wm.shortcuts", "Keyboard Shortcuts", Icon = "menu", Flags = OpFlags.None)]
public sealed class ShortcutsOp : UiOperator
{ public override OpStatus Execute(OpContext ctx) { Wb!.ShowShortcutsDialog(); return OpStatus.Finished; } }

[Operator("wm.history", "Modification History", Icon = "history", Flags = OpFlags.None, Shortcut = "Ctrl+H")]
public sealed class HistoryOp : UiOperator
{ public override OpStatus Execute(OpContext ctx) { Wb!.ShowHistory(); return OpStatus.Finished; } }

[Operator("wm.appearance", "Appearance", Description = "Open the Appearance section of the selected bodies' properties: pick a material for the selected bodies or faces.", Icon = "appearance", Flags = OpFlags.None, Shortcut = "A")]
public sealed class AppearancePanelOp : UiOperator
{ public override OpStatus Execute(OpContext ctx) { Wb!.ShowAppearance(); return OpStatus.Finished; } }

[Operator("wm.properties", "Properties", Description = "Open the properties panel for the selection.", Icon = "gear", Flags = OpFlags.None)]
public sealed class PropertiesPanelOp : UiOperator
{ public override OpStatus Execute(OpContext ctx) { Wb!.ShowProperties(); return OpStatus.Finished; } }

[Operator("wm.console", "Console", Icon = "console", Flags = OpFlags.None, Shortcut = "Ctrl+Grave")]
public sealed class ConsoleOp : UiOperator
{ public override OpStatus Execute(OpContext ctx) { Wb!.ShowConsole(); return OpStatus.Finished; } }

[Operator("workspace.set", "Switch Workspace", Icon = "box", Flags = OpFlags.None)]
public sealed class WorkspaceOp : UiOperator
{
    [Prop("Workspace")] public Workspace Workspace { get; set; } = Workspace.Design;
    public override OpStatus Execute(OpContext ctx)
    {
        // (A workspace whose feature set is switched off is not opened: Settings > Features.)
        if (FeatureSets.OwnerOfWorkspace(Workspace.ToString()) is { } set && !FeatureSets.IsOn(set.Id)) return Fail(ctx, FeatureSets.Message(set));
        Wb!.Workspace = Workspace; Wb.RequestRedraw(); return OpStatus.Finished;
    }
}

/// <summary>Opens a workspace an add-on brought ("Flow"), by its name; "" or "design" goes back to Design.</summary>
[Operator("workspace.open", "Open Workspace", Description = "Open a workspace by its name: Design, Render, Drawing, or one an add-on brought (Flow).", Icon = "box", Flags = OpFlags.None)]
public sealed class OpenWorkspaceOp : UiOperator
{
    [Prop("Name")] public string Name { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var name = Name.Trim();
        // (A workspace whose feature set is switched off is not opened: Settings > Features.)
        var key = name.Equals("render", StringComparison.OrdinalIgnoreCase) ? "Render" : name.Equals("drawing", StringComparison.OrdinalIgnoreCase) ? "Drawing" : UiRegistry.FindWorkspace(name)?.Key;
        if (key != null && FeatureSets.OwnerOfWorkspace(key) is { } set && !FeatureSets.IsOn(set.Id)) return Fail(ctx, FeatureSets.Message(set));
        if (name.Length == 0 || name.Equals("design", StringComparison.OrdinalIgnoreCase)) Wb!.OpenWorkspace(Workspace.Design);
        else if (name.Equals("render", StringComparison.OrdinalIgnoreCase)) Wb!.OpenWorkspace(Workspace.Render);
        else if (name.Equals("drawing", StringComparison.OrdinalIgnoreCase)) Wb!.OpenWorkspace(Workspace.Drawing);
        else if (UiRegistry.FindWorkspace(name) is { } w) Wb!.OpenWorkspace(Workspace.Design, w.Key);
        else return Fail(ctx, $"No workspace '{Name}'.");
        return OpStatus.Finished;
    }
}

/// <summary>Shows a panel of the open add-on workspace by its key (a chart or a list the add-on brought).</summary>
[Operator("workspace.show_panel", "Show Panel", Description = "Show a panel of the open workspace.", Icon = "menu", Flags = OpFlags.None)]
public sealed class ShowPanelOp : UiOperator
{
    [Prop("Panel")] public string Panel { get; set; } = "";
    public override OpStatus Execute(OpContext ctx) { Wb!.ShowPanel(Panel.Trim()); return OpStatus.Finished; }
}

/// <summary>Activates an interactive sketch tool in the viewport ("sketch.tool_line", ...).</summary>
/// <remarks>
/// The operator only switches the tool and finishes at once; the clicks that draw the geometry are handled by the
/// viewport's tool, which commits each finished curve as an undo step. The subclasses below differ only in the tool
/// they select (and the label, icon and shortcut in their attribute).
/// </remarks>
public abstract class SketchToolOp : UiOperator
{
    protected abstract SketchTool Tool { get; }
    public override bool Poll(OpContext ctx) { PollMessage = "Only available while editing a sketch."; return Wb != null && ctx.Session.ActiveSketchId != null; }
    public override OpStatus Execute(OpContext ctx) { Wb!.View3D?.SetSketchTool(Tool); return OpStatus.Finished; }
}

[Operator("sketch.tool_line", "Line", Icon = "line", Flags = OpFlags.None, Shortcut = "L")] public sealed class ToolLineOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Line; }
[Operator("sketch.tool_rectangle", "2-Point Rectangle", Icon = "rectangle", Flags = OpFlags.None, Shortcut = "R")] public sealed class ToolRectOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Rectangle; }
[Operator("sketch.tool_center_rectangle", "Center Rectangle", Icon = "center_rectangle", Flags = OpFlags.None)] public sealed class ToolCRectOp : SketchToolOp { protected override SketchTool Tool => SketchTool.CenterRectangle; }
[Operator("sketch.tool_circle", "Center Diameter Circle", Icon = "circle", Flags = OpFlags.None, Shortcut = "C")] public sealed class ToolCircleOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Circle; }
[Operator("sketch.tool_arc", "3-Point Arc", Icon = "arc", Flags = OpFlags.None)] public sealed class ToolArcOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Arc; }
[Operator("sketch.tool_polygon", "Polygon", Icon = "polygon", Flags = OpFlags.None)] public sealed class ToolPolygonOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Polygon; }
[Operator("sketch.tool_slot", "Center to Center Slot", Icon = "slot", Flags = OpFlags.None)] public sealed class ToolSlotOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Slot; }
[Operator("sketch.tool_spline", "Fit Point Spline", Icon = "spline", Flags = OpFlags.None)] public sealed class ToolSplineOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Spline; }
[Operator("sketch.tool_point", "Point", Icon = "point", Flags = OpFlags.None)] public sealed class ToolPointOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Point; }
[Operator("sketch.tool_trim", "Trim", Icon = "trim", Flags = OpFlags.None, Shortcut = "T")] public sealed class ToolTrimOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Trim; }
[Operator("sketch.tool_extend", "Extend", Icon = "extend", Flags = OpFlags.None)] public sealed class ToolExtendOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Extend; }
[Operator("sketch.tool_fillet", "Fillet", Icon = "fillet", Flags = OpFlags.None)] public sealed class ToolFilletOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Fillet; }
[Operator("sketch.tool_dimension", "Sketch Dimension", Icon = "dimension", Flags = OpFlags.None, Shortcut = "D")] public sealed class ToolDimensionOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Dimension; }
[Operator("sketch.tool_text", "Text", Description = "Place sketch text: font outlines become profiles for Extrude and Emboss; Hershey Simplex is single-line for engraving.", Icon = "text", Flags = OpFlags.None)] public sealed class ToolTextOp : SketchToolOp { protected override SketchTool Tool => SketchTool.Text; }

/// <summary>Activates a tool of the Drawing workspace ("drawing.tool_dimension", ...), switching to it (and adding a first sheet) when needed.</summary>
public abstract class DrawingToolOp : UiOperator
{
    protected abstract Editors.DrawingTool Tool { get; }
    public override OpStatus Execute(OpContext ctx)
    {
        Wb!.Workspace = Workspace.Drawing;
        if (ctx.Doc.Drawing.Sheets.Count == 0) Wb.Call("drawing.new_sheet");
        Wb.Drawings.SetTool(Tool);
        return OpStatus.Finished;
    }
}

[Operator("drawing.tool_base_view", "Base View", Description = "Place a view of the model (selected bodies, else all visible) on the sheet; then click around it for projected views.", Icon = "drawing_base", Flags = OpFlags.None)]
public sealed class DrawingToolBaseOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.BaseView; }
[Operator("drawing.tool_projected_view", "Projected View", Description = "Click a view, then where the projected view goes (diagonal = isometric).", Icon = "drawing_projected", Flags = OpFlags.None)]
public sealed class DrawingToolProjectedOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.ProjectedView; }
[Operator("drawing.tool_section_view", "Section View", Description = "Click a view, draw the cutting line (two clicks), then place the section.", Icon = "drawing_section", Flags = OpFlags.None)]
public sealed class DrawingToolSectionOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.SectionView; }
[Operator("drawing.tool_offset_section", "Offset Section", Description = "Click a view, click the features the cut passes through (hole centres snap), then click outside the view to place the stepped section.", Icon = "drawing_offset_section", Flags = OpFlags.None)]
public sealed class DrawingToolOffsetSectionOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.OffsetSection; }
[Operator("drawing.tool_half_section", "Half Section", Description = "Click a view, click the axis (centre), then the outer end of the half to cut, then place the view: half sectioned, half outside, divided by a centre line.", Icon = "drawing_half_section", Flags = OpFlags.None)]
public sealed class DrawingToolHalfSectionOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.HalfSection; }
[Operator("drawing.tool_broken_out", "Broken-Out Section", Description = "Click points of a closed boundary on a view (click the first point or press Enter to close): material inside is removed half way through; set the depth in the panel.", Icon = "drawing_broken_out", Flags = OpFlags.None)]
public sealed class DrawingToolBrokenOutOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.BrokenOut; }
[Operator("drawing.tool_feature_control", "Feature Control Frame", Description = "GD&T frame: set characteristic, tolerance, modifiers and datums in the panel, then click a dimension (frame under it), an edge or hole (leader), or empty paper.", Icon = "drawing_fcf", Flags = OpFlags.None)]
public sealed class DrawingToolFeatureControlOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.FeatureControl; }
[Operator("drawing.tool_datum", "Datum Feature", Description = "Datum feature symbol: click an edge (or a feature-of-size dimension), then where the letter box goes.", Icon = "drawing_datum", Flags = OpFlags.None)]
public sealed class DrawingToolDatumOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.Datum; }
[Operator("drawing.tool_detail_view", "Detail View", Description = "Click a view, the detail centre and radius, then place the magnified view.", Icon = "drawing_detail", Flags = OpFlags.None)]
public sealed class DrawingToolDetailOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.DetailView; }
[Operator("drawing.tool_dimension", "Dimension", Description = "Smart dimension: two points (linear), a circle (diameter/radius), an edge (length) or two edges (angle).", Icon = "dimension", Flags = OpFlags.None)]
public sealed class DrawingToolDimensionOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.Dimension; }
[Operator("drawing.tool_hole_callout", "Hole Callout", Description = "Click a hole, then place its callout (diameter, THRU/depth, counterbore, countersink, count).", Icon = "drawing_callout", Flags = OpFlags.None)]
public sealed class DrawingToolCalloutOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.HoleCallout; }
[Operator("drawing.tool_fold_dimensions", "Fold Dimensions", Description = "On a flat pattern: click an edge of the blank; every fold line along it is dimensioned from that edge, UP or DOWN, as the press brake's back gauge is set.", Icon = "dimension", Flags = OpFlags.None)]
public sealed class DrawingToolFoldOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.FoldDimension; }
[Operator("drawing.tool_note", "Note", Description = "Click a leader point on the geometry (optional), then where the text goes, and type.", Icon = "drawing_note", Flags = OpFlags.None)]
public sealed class DrawingToolNoteOp : DrawingToolOp { protected override Editors.DrawingTool Tool => Editors.DrawingTool.Note; }

// Internal: hidden from menus and search; meant for scripts and the console (selection is UI state, not saved).
[Operator("drawing.select", "Select Drawing Items", Description = "Select views (id or name), dimensions or notes in the Drawing workspace.", Icon = "select", Flags = OpFlags.Internal)]
public sealed class DrawingSelectOp : UiOperator
{
    [Prop("Items")] public List<string> Items { get; set; } = new();
    public override OpStatus Execute(OpContext ctx)
    {
        Wb!.Workspace = Workspace.Drawing;
        Wb.Drawings.Select(Items);
        return OpStatus.Finished;
    }
}

/// <summary>Shows the Library panel (the left dock's Library tab). Only where the window has a library (the desktop).</summary>
[Operator("wm.library_panel", "Library Panel", Description = "Show the library: its folders and designs, in the left panel.", Icon = "folder", Flags = OpFlags.None)]
public sealed class LibraryPanelOp : UiOperator
{
    public override OpStatus Execute(OpContext ctx)
    {
        if (Wb!.Library == null) return Fail(ctx, "The library belongs to the desktop window: this session has no library.");
        Wb.ShowLibraryPanel();
        return OpStatus.Finished;
    }
}
