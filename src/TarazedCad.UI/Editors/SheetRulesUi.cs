using TarazedCad.Core.Sheet;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// The design's sheet metal rules, changed in place in the browser (under "Sheet Metal Rules", as Document Settings
/// are): a row to a rule; the chosen rule's values under its row; Add Rule and Remove. Nothing pops up: a value that
/// cannot stand, or a rule that cannot be removed because features use it, is said in a line under the fields.
/// </summary>
/// <remarks>
/// Every change is the command a script would run (sheet.rule, sheet.rule_remove), so each is an undo step and
/// computes again the features that use the rule. It is checked first (SheetRules.WhyNot), so a refusal is known
/// here and said here. While a feature's dialog is open the change is previewed there too (the dialog's feature may
/// be one made by the rule).
/// </remarks>
internal static class SheetRulesUi
{
    /// <summary>What the editor last had to say (a refusal), and for which rule; a test reads it as the window draws it.</summary>
    internal static string? Said;
    private static string? _saidFor;

    private static readonly string[] Reliefs = { "Rectangular", "Tear" };
    private static readonly string[] CornerReliefs = { "Round", "Square", "Tear", "TearDrop" }; // (in the order of CornerReliefKind)
    private static readonly string[] CornerReliefLabels = { "Round", "Square", "Tear", "Tear-drop" };

    /// <summary>The values of the chosen rule, as rows; returns the rule's name as it now is (it may have been renamed or removed: null).</summary>
    public static string? Draw(Layout l, Workbench wb, string chosen)
    {
        var ui = l.Ui; var t = ui.Theme; var s = wb.Session; var doc = s.Doc;
        int at = doc.SheetMetalRules.FindIndex(r => string.Equals(r.Name, chosen, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return null;
        var rule = doc.SheetMetalRules[at];
        if (_saidFor != rule.Name) { Said = null; _saidFor = rule.Name; }
        string name = rule.Name;

        // One field of the rule: typed over, checked, and then changed by the command (or refused in the line below).
        void Field(string label, string id, string value, string argument, Func<SheetMetalRule, string, SheetMetalRule> with, string tip)
        {
            var (lr, w) = l.PropRow(label, 0.5f);
            ui.SetTooltip(ui.Id("sheetrule:tip:" + id), tip, lr);
            var text = value;
            if (!ui.TextField(w, "sheetrule:" + id, ref text) || text.Trim() == value || text.Trim().Length == 0) return;
            var changed = with(Copy(rule), text.Trim());
            if (SheetRules.WhyNot(doc, at, changed) is { } why) { Said = why; return; }
            Said = null;
            Run(wb, "sheet.rule", new() { ["name"] = name, [argument] = text.Trim() });
            if (argument == "rename_to") { name = text.Trim(); _saidFor = name; }
        }
        Field("Name", "name", rule.Name, "rename_to", (r, v) => { r.Name = v; return r; }, "The rule's name. The features made by it follow a new name.");
        Field("Thickness", "thickness", rule.Thickness, "thickness", (r, v) => { r.Thickness = v; return r; }, "The sheet's thickness, e.g. 1.5 mm.");
        Field("Bend Radius", "bend_radius", rule.BendRadius, "bend_radius", (r, v) => { r.BendRadius = v; return r; }, "The inside radius of a bend, e.g. 2 mm, or \"thickness\" to follow the thickness.");
        Field("K-Factor", "k_factor", rule.KFactor, "k_factor", (r, v) => { r.KFactor = v; return r; }, "Where in the thickness the sheet keeps its length when bent: 0 the inside face, 1 the outside; 0.3 to 0.5 is usual.");
        var (_, rw) = l.PropRow("Bend Relief", 0.5f);
        int relief = rule.BendRelief == BendReliefKind.Tear ? 1 : 0;
        int nr = ui.Dropdown(rw, "sheetrule:relief", relief, Reliefs, "Beside a flange narrower than its edge: a rectangular notch, or a tear (a slit).");
        if (nr != relief && nr >= 0) { Said = null; Run(wb, "sheet.rule", new() { ["name"] = name, ["relief"] = Reliefs[nr] }); }
        Field("Relief Width", "relief_width", rule.ReliefWidth, "relief_width", (r, v) => { r.ReliefWidth = v; return r; }, "The width of a rectangular relief.");
        Field("Relief Depth", "relief_depth", rule.ReliefDepth, "relief_depth", (r, v) => { r.ReliefDepth = v; return r; }, "How far a relief goes from the edge into the plate.");
        Field("Tear Width", "tear_width", rule.TearWidth, "tear_width", (r, v) => { r.TearWidth = v; return r; }, "The width of a tear relief's slit.");
        // Where two bends meet at a closed corner (an Edge Flange with Corner Type Butt or Mitre), unless the flange sets its own.
        var (_, cw) = l.PropRow("Corner Relief", 0.5f);
        int corner = (int)rule.CornerRelief;
        int nc = ui.Dropdown(cw, "sheetrule:corner_relief", corner, CornerReliefLabels, "Where two bends meet at a closed corner (Edge Flange, Corner Type Butt or Mitre): a round hole, a square one, a tear-drop, or a tear (the bends stop a tear width short of each other).");
        if (nc != corner && nc >= 0) { Said = null; Run(wb, "sheet.rule", new() { ["name"] = name, ["corner_relief"] = CornerReliefs[nc] }); }
        Field("Corner Relief Size", "corner_relief_size", rule.CornerReliefSize, "corner_relief_size", (r, v) => { r.CornerReliefSize = v; return r; }, "How far a round, square or tear-drop corner relief reaches from the corner point: the round's radius, the square's side, the tear-drop's straight sides. \"thickness + bend_radius\" to follow the sheet.");

        // What the rule comes to, and who uses it.
        at = doc.SheetMetalRules.FindIndex(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return null;
        var users = SheetRules.Users(doc, at).Select(f => f.Name).ToList();
        string comes;
        try
        {
            var v = SheetRules.Resolve(doc.SheetMetalRules[at], s.Result?.Parameters ?? Core.Eval.ParameterTable.Build(doc));
            comes = $"{v.Thickness:0.###} mm thick, bend radius {v.BendRadius:0.###} mm, K-factor {v.KFactor:0.###}.";
        }
        catch (Core.Features.FeatureException e) { comes = e.Message; }
        l.Wrapped(comes + (users.Count == 0 ? " Not used yet." : $" Used by {string.Join(", ", users)}."), t.TextDim);

        var row = l.Row();
        if (ui.Button(new Rect(row.X, row.Y, 84, row.H), "Remove", "delete", tooltip: "Remove this rule (one that no feature uses)", idOverride: "sheetrule:remove"))
        {
            // A rule in use stays, and the line below says who uses it; nothing pops up.
            if (users.Count > 0) Said = $"{name} is used by {string.Join(", ", users)}, so it stays. Give {(users.Count == 1 ? "that feature" : "those features")} another rule first.";
            else { Said = null; Run(wb, "sheet.rule_remove", new() { ["name"] = name }); return null; }
        }
        if (Said != null) l.Wrapped(Said, t.Error);
        return name;
    }

    /// <summary>The Add Rule button under the rules' rows: a new rule with the starting values and a name of its own; returns its name when pressed.</summary>
    public static string? DrawAdd(Layout l, Workbench wb)
    {
        var row = l.Row();
        if (!l.Ui.Button(new Rect(row.X, row.Y, 96, row.H), "Add rule", "plus", tooltip: "Add a sheet metal rule", idOverride: "sheetrule:add")) return null;
        string name = SheetRules.FreeName(wb.Session.Doc);
        Run(wb, "sheet.rule", new() { ["name"] = name });
        return name;
    }

    private static SheetMetalRule Copy(SheetMetalRule r) => Core.Serialization.Json.Deserialize<SheetMetalRule>(Core.Serialization.Json.Serialize(r, compact: true))!;

    private static void Run(Workbench wb, string op, Dictionary<string, object?> args)
    {
        wb.Call(op, args, invoke: false);
        // A feature's dialog that is open shows its preview from the changed rule at once.
        wb.Dialog.Session?.Preview();
        wb.RequestRedraw();
    }
}
