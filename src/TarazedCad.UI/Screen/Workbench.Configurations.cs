using TarazedCad.UI.Editors;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Screen;

public sealed partial class Workbench
{
    /// <summary>Opens the configuration table in the bottom dock (optionally with the export options).</summary>
    public void ShowConfigurations(bool export = false)
    {
        Prefs.BottomDockOpen = true;
        Prefs.BottomEditor = SpaceType.Configurations;
        // Tall enough for every row (tabs, banner, export options, header, base + rows + "add" row), within reason.
        var rows = (Session.Doc.Configurations?.Rows.Count ?? 0) + 2;
        var needed = 26 + 26 + (export ? 34 : 0) + 28 + rows * 26 + 18;
        Prefs.BottomDockHeight = Math.Max(Prefs.BottomDockHeight, Math.Clamp(needed, 240, 440));
        if (export) ((ConfigurationsEditor)EditorOf(SpaceType.Configurations)).ShowExport();
        RequestRedraw();
    }

    /// <summary>Quick configuration switcher next to the design name in the app bar (design workspace).</summary>
    private void DrawConfigurationSwitcher(Rect bar, float titleRight)
    {
        if (Workspace != Workspace.Design) return;
        // (Configurations switched off in Settings > Features: no switcher. The design keeps the configuration it has.)
        if (!Core.Registry.FeatureSets.PanelOn("Configurations")) return;
        var t = Session.Doc.Configurations;
        var active = t?.ActiveRow;
        var label = t?.ActiveName ?? "Default";
        var w = Math.Clamp(Ui.P.MeasureText(label).X + 50, 96, 220);
        var r = new Rect(titleRight + 12, bar.Y + 6, w, bar.H - 12);
        var tip = t is not { Rows.Count: > 0 }
            ? "Configurations: variants of this design (band, size, options). Click to create one or open the table."
            : active != null
                ? $"Configuration \"{active.Name}\"{(active.PartNumber.Length > 0 ? $" ({active.PartNumber})" : "")} is active.\nEdits to configured items go to it; other edits change the base design. Click to switch."
                : $"The base design ({t.BaseName}) is active. Click to switch configuration.";
        // Drawn by hand from Behavior rather than as a Button: it is tinted with the accent while a configuration other
        // than the base design is active, as a reminder of where edits go.
        var id = Ui.Id("appbar:config");
        var (hov, held, clicked) = Ui.Behavior(id, r);
        var th = Ui.Theme;
        var bg = active != null ? th.Accent.WithAlpha(hov ? (byte)70 : (byte)45) : held ? th.ButtonPressed : hov ? th.ButtonHover : th.AppBar;
        Ui.P.FillRoundRect(r, th.Rounding, bg);
        Ui.P.StrokeRoundRect(r, th.Rounding, 1, active != null ? th.Accent : th.ButtonBorder);
        Icons.Draw(Ui.P, "config", new Rect(r.X + 6, r.CenterY - 8, 16, 16), th.IconColor);
        Ui.P.TextIn(Ui.P.Fit(label, r.W - 44), new Rect(r.X + 26, r.Y, r.W - 44, r.H), active != null ? th.Text : th.AppBarText);
        Icons.Draw(Ui.P, "chevron_down", new Rect(r.Right - 17, r.CenterY - 6, 12, 12), th.TextDim);
        Ui.SetTooltip(id, tip, r);
        if (clicked) Ui.OpenMenu("appbar:configmenu", new Vec2f(r.X, r.Bottom + 2), ConfigUi.SwitchMenu(this), Math.Max(220, r.W));
    }
}
