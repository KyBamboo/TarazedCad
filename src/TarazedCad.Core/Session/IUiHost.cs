using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;

namespace TarazedCad.Core.Session;

/// <summary>
/// Services the user interface provides to core operators. The core never depends on a UI toolkit; a
/// headless session (scripts, tests, batch export) simply has no host and operators fall back to
/// non-interactive behaviour.
/// </summary>
public interface IUiHost
{
    /// <summary>Shows a status-bar / info message.</summary>
    void Report(ReportLevel level, string message);
    /// <summary>Opens the feature command dialog for an edit session (Fusion's command panel).</summary>
    void ShowFeatureDialog(FeatureEditSession session);
    /// <summary>Switches the UI into sketch editing for the given sketch feature.</summary>
    void EnterSketch(string sketchFeatureId);
    void ExitSketch();
    /// <summary>Asks the user for a file path (open or save). Null = cancelled.</summary>
    string? PickFile(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName = null);
    /// <summary>Requests a viewport redraw.</summary>
    void Redraw();

    /// <summary>
    /// Runs an action on the window's own thread at its next quiet moment (work finished on another thread hands its
    /// result to the design this way). A host without a thread of its own runs it at once.
    /// </summary>
    void Post(Action action) => action();

    /// <summary>
    /// Show the whole design from the home view. Asked for after a sample has been built: its script leaves the view
    /// looking at the last sketch, at the size of the design that was open before. (A host without a 3D view does nothing.)
    /// </summary>
    void HomeView() { }
    /// <summary>
    /// Turns the 3D view to look at the design from a direction (from the design toward the eye, Z up) and fits it at
    /// the next frame: a sample's own opening view (<c>wm.look</c>). A home view asked for before that fit (as after a
    /// sample is built) looks from the same direction. <paramref name="zoom"/> above 1 comes that much closer than the
    /// fit, toward the design's own solids (a wind tunnel's pictures reach far behind it). A host without a 3D view does nothing.
    /// </summary>
    void LookFrom(TarazedCad.Mathematics.Vec3d eyeDirection, double zoom = 1) { }
    /// <summary>
    /// Opens a workspace by its key or label ("Design", "Render", "Drawing", or an add-on's, as "Flow"), as the
    /// workspace switcher does. False when there is no such workspace (or it is turned off). A host without a window does nothing.
    /// </summary>
    bool OpenWorkspaceNamed(string name) => false;
    /// <summary>
    /// Opens the design's sheet metal rules to be changed (in the browser, in place), with the named rule chosen; null:
    /// the rule chosen before, or the first. A host without a window does nothing.
    /// </summary>
    void ShowSheetRules(string? name) { }
    /// <summary>Opens the properties panel (for what the selection or a command just created).</summary>
    void ShowProperties() { }
    /// <summary>Asks the user to confirm (e.g. discarding unsaved changes). Headless hosts confirm.</summary>
    bool Confirm(string title, string message, string acceptLabel = "OK") => true;
}
