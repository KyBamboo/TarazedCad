using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// Settings > Features: a checkbox for each feature set (<see cref="FeatureSets"/>), with what it is in one line. A
/// switch takes effect at once and is kept in the preferences. A set the platform cannot run at all (3D Print in a
/// page) is shown greyed with the platform's reason; an add-on that did not load stays listed with why.
/// </summary>
internal static class FeaturesUi
{
    /// <summary>One row of the list: the set, whether its box is ticked, and why it cannot be switched here (null when it can).</summary>
    internal readonly record struct Row(FeatureSet Set, bool On, string? Unavailable);

    /// <summary>The rows, in the order drawn. (Kept apart from the drawing so that a test reads what the list offers.)</summary>
    internal static List<Row> Rows()
    {
        var rows = new List<Row>();
        foreach (var set in FeatureSets.All)
        {
            string? why = PlatformReason(set);
            rows.Add(new Row(set, why == null && FeatureSets.IsOn(set.Id), why));
        }
        return rows;
    }

    /// <summary>
    /// The platform's reason when it can run none of the set's commands (a page has no slicer to send bodies to):
    /// the set is then not there to switch. Null when at least one of its commands works here.
    /// </summary>
    internal static string? PlatformReason(FeatureSet set)
    {
        string? first = null;
        int known = 0;
        foreach (var op in OperatorRegistry.All)
        {
            if (!set.Owns(op.IdName)) continue;
            known++;
            var why = PlatformLimits.WhyNot(op.IdName);
            if (why == null) return null;
            first ??= why;
        }
        return known > 0 ? first : null;
    }

    /// <summary>
    /// The line under a set's name. The program's own sets have a short one; an add-on describes itself at any length,
    /// so its line is that description's opening ("Water and airflow (FlowLab): a wind tunnel..." gives
    /// "Add-on: water and airflow (FlowLab)") and the whole of it is the tooltip.
    /// </summary>
    internal static string Short(FeatureSet set)
    {
        if (!set.IsAddon) return set.Description;
        var d = set.Description.Trim();
        int cut = d.IndexOfAny(new[] { ':', '.', ';' });
        if (cut > 0) d = d[..cut].TrimEnd();
        if (d.Length == 0 || d.Length > 44) return "Add-on";
        return "Add-on: " + char.ToLowerInvariant(d[0]) + d[1..];
    }

    /// <summary>Where each set's checkbox was drawn last (by the set's id), and "all" for the Turn all on button: a test clicks there.</summary>
    internal static readonly Dictionary<string, Rect> Drawn = new();

    public static void Draw(Layout l, Workbench wb)
    {
        var ui = l.Ui; var t = ui.Theme;
        Drawn.Clear();
        l.Wrapped("Put away the tools you do not use. Designs made with them still open.");
        foreach (var row in Rows())
        {
            var set = row.Set;
            bool on = row.On;
            var box = l.Row();
            Drawn[set.Id] = box;
            if (ui.Checkbox(box, set.Name, ref on, row.Unavailable ?? (set.Detail.Length > 0 ? set.Detail : set.Description), enabled: row.Unavailable == null) && on != row.On)
                wb.Call("prefs.feature", new() { ["id"] = set.Id, ["on"] = on });
            float indent = l.Indent;
            l.Indent += 21;
            if (row.Unavailable != null) l.Wrapped(row.Unavailable, t.TextDisabled);
            else if (Short(set) is { Length: > 0 } line) l.Wrapped(line);
            if (set.Error != null) l.Wrapped("Did not load: " + set.Error, t.Warning);
            else if (set.IsAddon && !set.Loaded) l.Wrapped(on ? "Add-on: it will be loaded at the next start." : "Add-on: not loaded. Turning it on loads it.");
            else if (set.IsAddon && !on) l.Wrapped("Add-on: hidden now, and not loaded from the next start.");
            l.Indent = indent;
        }
        l.Space(2);
        var all = l.Row();
        Drawn["all"] = all;
        if (ui.Button(all, "Turn all on", enabled: FeatureSets.Off.Count > 0))
            wb.Call("prefs.feature", new() { ["id"] = "all", ["on"] = true });
    }
}
