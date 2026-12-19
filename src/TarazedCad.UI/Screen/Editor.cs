using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Screen;

/// <summary>Editor types that can be shown in an area (Blender's space types).</summary>
public enum SpaceType { View3D, Browser, Properties, History, Console, Info, Parameters, Appearance, RenderView, Drawing, Configurations, Panel, Library }

/// <summary>
/// Base class of editors (Blender's SpaceLink + region callbacks). An editor draws into its area rectangle
/// every frame and handles input through the shared immediate-mode <see cref="Ui"/>.
/// </summary>
/// <remarks>
/// One instance of each editor lives for the whole session (created by the <see cref="Workbench"/>), so fields of an
/// editor hold its view state between frames: scroll position, collapsed tree nodes, a rename in progress.
/// The dock that shows an editor clips drawing to its rectangle before calling <see cref="Draw"/>.
/// </remarks>
public abstract class Editor
{
    protected Editor(Workbench wb) { Wb = wb; }
    protected Workbench Wb { get; }
    protected Ui Ui => Wb.Ui;
    protected IPainter P => Wb.Ui.P;
    protected Theme T => Wb.Ui.Theme;

    public abstract SpaceType Type { get; }
    public abstract string Title { get; }
    public abstract string Icon { get; }

    /// <summary>Draws the editor and processes its input.</summary>
    public abstract void Draw(Rect r);

    /// <summary>
    /// Extra header widgets (right of the editor-type selector), drawn into <paramref name="r"/>, the rest of the
    /// dock header.
    /// </summary>
    public virtual void DrawHeader(Rect r) { }

    /// <summary>
    /// What this editor shows of the design in front that should come back when its tab does (the camera, a scroll
    /// position): asked for as the tab is left. Null when there is nothing to keep.
    /// </summary>
    public virtual object? SaveTabState() => null;

    /// <summary>
    /// Another design's tab came to the front. <paramref name="state"/> is what <see cref="SaveTabState"/> gave when
    /// that tab was last left, or null for a tab that has not been shown before (start as for a new design).
    /// </summary>
    public virtual void RestoreTabState(object? state) { }

    /// <summary>Keyboard shortcuts while the mouse is over the editor. Return true if handled.</summary>
    /// <remarks>Called after the frame's widgets, before the viewport and the global key map (see Chrome.cs).</remarks>
    public virtual bool HandleKey(KeyPress key) => false;

    public static string TitleOf(SpaceType t) => t switch
    {
        SpaceType.View3D => "3D Viewport",
        SpaceType.Browser => "Browser",
        SpaceType.Properties => "Properties",
        SpaceType.History => "History",
        SpaceType.Console => "Console",
        SpaceType.Info => "Info",
        SpaceType.Parameters => "Parameters",
        SpaceType.Appearance => "Appearance",
        SpaceType.RenderView => "Render",
        SpaceType.Configurations => "Configurations",
        SpaceType.Library => "Library",
        _ => t.ToString(),
    };

    public static string IconOf(SpaceType t) => t switch
    {
        SpaceType.View3D => "display",
        SpaceType.Browser => "menu",
        SpaceType.Properties => "gear",
        SpaceType.History => "history",
        SpaceType.Console => "console",
        SpaceType.Info => "info",
        SpaceType.Parameters => "param",
        SpaceType.Appearance => "appearance",
        SpaceType.RenderView => "render",
        SpaceType.Configurations => "config",
        SpaceType.Library => "folder",
        _ => "feature",
    };
}
