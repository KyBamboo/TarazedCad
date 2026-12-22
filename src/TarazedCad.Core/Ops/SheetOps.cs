using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Sheet;
using TarazedCad.Dxf;

namespace TarazedCad.Core.Ops;

/// <summary>The bend relief asked for in the rule command: one of the two kinds, or leave the rule's as it is.</summary>
public enum SheetReliefChoice { Unchanged, Rectangular, Tear }

/// <summary>The corner relief asked for in the rule command: one of the three kinds, or leave the rule's as it is.</summary>
public enum SheetCornerReliefChoice { Unchanged, Round, Square, Tear, [System.ComponentModel.DataAnnotations.Display(Name = "Tear-drop")] TearDrop }

/// <summary>
/// Makes a sheet metal rule or changes one: the thickness, inside bend radius and K-factor that every sheet feature
/// of a body reads, and how a bend is relieved beside a narrow flange. Named by <see cref="Name"/>: an existing
/// rule of that name is changed, otherwise a new one is added. Changing a rule computes the design again.
/// </summary>
[Operator("sheet.rule", "Sheet Metal Rule...", Description = "Add or change a sheet metal rule: thickness, bend radius, K-factor, relief.", Icon = "sheet_rule", Flags = OpFlags.Register | OpFlags.Undo)]
public sealed class SheetRuleOp : Operator
{
    [Prop("Name", Description = "The rule's name. An existing rule of this name is changed; a new name adds a rule.")] public string Name { get; set; } = "";
    [Prop("Thickness", Description = "The sheet's thickness, e.g. 1.5 mm. Empty: leave as it is.")] public string Thickness { get; set; } = "";
    [Prop("Bend Radius", Description = "The inside radius of a bend, e.g. 2 mm or \"thickness\". Empty: leave as it is.")] public string BendRadius { get; set; } = "";
    [Prop("K-Factor", Description = "Where in the thickness the sheet keeps its length when bent: 0 the inside face, 1 the outside; 0.3 to 0.5 is usual. Empty: leave as it is.")] public string KFactor { get; set; } = "";
    [Prop("Bend Relief", Description = "Beside a flange narrower than its edge: a rectangular notch, or a tear (a slit). Unchanged: leave as it is (a new rule gets Rectangular).")] public SheetReliefChoice Relief { get; set; } = SheetReliefChoice.Unchanged;
    [Prop("Relief Width", Description = "Empty: leave as it is.")] public string ReliefWidth { get; set; } = "";
    [Prop("Relief Depth", Description = "From the edge into the plate. Empty: leave as it is.")] public string ReliefDepth { get; set; } = "";
    [Prop("Tear Width", Description = "Empty: leave as it is.")] public string TearWidth { get; set; } = "";
    [Prop("Corner Relief", Description = "Where two bends meet at a closed corner: a round, square or tear-drop cut into the plate, or a tear (the bends stop the tear width short of each other). Unchanged: leave as it is (a new rule gets Round).")] public SheetCornerReliefChoice CornerRelief { get; set; } = SheetCornerReliefChoice.Unchanged;
    [Prop("Corner Relief Size", Description = "How far a round or square corner relief reaches from the corner point. Empty: leave as it is.")] public string CornerReliefSize { get; set; } = "";
    [Prop("Rename To", Description = "A new name for the rule (the features that use it follow). Empty: keep the name.")] public string RenameTo { get; set; } = "";

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        // In the window (the SHEET METAL menu, the button beside a Rule field, a double-click on a rule in the
        // browser): the rules are opened to be changed, the named one chosen. A design that has no rule yet gets the
        // starting ones there and then. (Before this, the command was run at once with the rule as it was, which
        // changed nothing: there was nowhere to change a rule.)
        if (ctx.Ui != null)
        {
            bool had = ctx.Doc.SheetMetalRules.Count > 0;
            SheetRules.Ensure(ctx.Doc);
            if (!had) ctx.Session.Commit("Sheet metal rules");
            ctx.Ui.ShowSheetRules(Name.Trim().Length > 0 ? Name.Trim() : null);
            return OpStatus.Cancelled;   // nothing was changed by the command itself
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        var name = Name.Trim();
        if (name.Length == 0) return Fail(ctx, "Give the rule a name.");
        var doc = ctx.Doc;
        int at = doc.SheetMetalRules.FindIndex(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        // A rule that is there, named with nothing to change, in a window (the console's `ops.sheet.rule(name="X")`):
        // the rule is shown, to be changed in place.
        bool asksNothing = Relief == SheetReliefChoice.Unchanged && CornerRelief == SheetCornerReliefChoice.Unchanged && new[] { Thickness, BendRadius, KFactor, ReliefWidth, ReliefDepth, TearWidth, CornerReliefSize, RenameTo }.All(v => v.Trim().Length == 0);
        if (at >= 0 && asksNothing && ctx.Ui != null) { ctx.Ui.ShowSheetRules(doc.SheetMetalRules[at].Name); return OpStatus.Cancelled; }
        // The change is made on a copy and checked there; the design's rule is replaced only when all of it is good.
        var rule = at < 0 ? new SheetMetalRule { Name = name } : Serialization.Json.Deserialize<SheetMetalRule>(Serialization.Json.Serialize(doc.SheetMetalRules[at], compact: true))!;
        string oldName = rule.Name;
        if (Thickness.Trim().Length > 0) rule.Thickness = Thickness.Trim();
        if (BendRadius.Trim().Length > 0) rule.BendRadius = BendRadius.Trim();
        if (KFactor.Trim().Length > 0) rule.KFactor = KFactor.Trim();
        if (ReliefWidth.Trim().Length > 0) rule.ReliefWidth = ReliefWidth.Trim();
        if (ReliefDepth.Trim().Length > 0) rule.ReliefDepth = ReliefDepth.Trim();
        if (TearWidth.Trim().Length > 0) rule.TearWidth = TearWidth.Trim();
        if (Relief == SheetReliefChoice.Rectangular) rule.BendRelief = BendReliefKind.Rectangular;
        if (Relief == SheetReliefChoice.Tear) rule.BendRelief = BendReliefKind.Tear;
        if (CornerRelief != SheetCornerReliefChoice.Unchanged) rule.CornerRelief = CornerRelief switch { SheetCornerReliefChoice.Square => CornerReliefKind.Square, SheetCornerReliefChoice.Tear => CornerReliefKind.Tear, SheetCornerReliefChoice.TearDrop => CornerReliefKind.TearDrop, _ => CornerReliefKind.Round };
        if (CornerReliefSize.Trim().Length > 0) rule.CornerReliefSize = CornerReliefSize.Trim();
        string newName = RenameTo.Trim();
        if (newName.Length > 0 && !string.Equals(newName, rule.Name, StringComparison.Ordinal)) rule.Name = newName;
        // The name must be the rule's own and the values must work out before the rule is kept: a rule that cannot
        // be evaluated would break every sheet feature.
        if (SheetRules.WhyNot(doc, at, rule) is { } why) return Fail(ctx, why);
        var v = SheetRules.Resolve(rule, ParameterTable.Build(doc));
        if (at < 0) doc.SheetMetalRules.Add(rule);
        else
        {
            doc.SheetMetalRules[at] = rule;
            // The features that name the rule follow a new name (Flange and Contour Flange alike).
            if (!string.Equals(rule.Name, oldName, StringComparison.Ordinal))
                foreach (var f in doc.Features.OfType<ISheetRuleUser>().Where(f => string.Equals(f.Rule.Trim(), oldName, StringComparison.OrdinalIgnoreCase))) f.Rule = rule.Name;
        }
        ctx.Session.Recompute();
        ctx.Report(ReportLevel.Info, $"Sheet metal rule '{rule.Name}': {v.Thickness:0.###} mm thick, bend radius {v.BendRadius:0.###} mm, K-factor {v.KFactor:0.###}.");
        return OpStatus.Finished;
    }
}

/// <summary>Removes a sheet metal rule that no feature uses.</summary>
[Operator("sheet.rule_remove", "Remove Sheet Metal Rule", Description = "Remove a sheet metal rule that no feature uses.", Icon = "sheet_rule", Flags = OpFlags.Register | OpFlags.Undo)]
public sealed class SheetRuleRemoveOp : Operator
{
    [Prop("Name")] public string Name { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var doc = ctx.Doc;
        int i = doc.SheetMetalRules.FindIndex(r => string.Equals(r.Name, Name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (i < 0) return Fail(ctx, $"There is no sheet metal rule named '{Name}'.");
        // A flange with no rule named uses the first rule: that one cannot go while such a flange is there either.
        var users = SheetRules.Users(doc, i).Select(f => f.Name).ToList();
        if (users.Count > 0) return Fail(ctx, $"The rule is used by {string.Join(", ", users)}.");
        doc.SheetMetalRules.RemoveAt(i);
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
}

/// <summary>Finding a design's flat patterns for the two operators below.</summary>
internal static class FlatPatterns
{
    /// <summary>The pattern of the named Flat Pattern feature; with no name, of the last one in the timeline.</summary>
    public static (FlatPattern? Flat, string Name, string? Error) Find(OpContext ctx, string feature)
    {
        var all = ctx.Doc.Features.OfType<SheetFlatPatternFeature>().ToList();
        if (all.Count == 0) return (null, "", "The design has no Flat Pattern feature. Make one first (Sheet Metal > Flat Pattern).");
        var f = feature.Trim().Length == 0 ? all[^1] : all.FirstOrDefault(x => string.Equals(x.Name, feature.Trim(), StringComparison.OrdinalIgnoreCase) || x.Id == feature.Trim());
        if (f == null) return (null, "", $"There is no Flat Pattern feature named '{feature}'.");
        if (!ctx.Session.State.FlatPatterns.TryGetValue(f.Id, out var flat))
            return (null, f.Name, f.Health == FeatureHealth.Error ? $"{f.Name} failed: {f.HealthMessage}" : $"{f.Name} is not computed at this point of the timeline.");
        return (flat, f.Name, null);
    }
}

/// <summary>Says a flat pattern's size and its bend table.</summary>
[Operator("sheet.flat_report", "Flat Pattern Report", Description = "The flat pattern's size and its bends: up or down, angle, radius, length, allowance.", Icon = "sheet_flat_pattern", Flags = OpFlags.Register)]
public sealed class SheetFlatReportOp : Operator
{
    [Prop("Flat Pattern", Description = "The Flat Pattern feature's name. Empty: the last one.")] public string Feature { get; set; } = "";
    public string LastReport { get; private set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var (flat, name, error) = FlatPatterns.Find(ctx, Feature);
        if (flat == null) return Fail(ctx, error!);
        LastReport = flat.Report();
        foreach (var line in LastReport.Split('\n')) ctx.Report(ReportLevel.Info, $"{name}: {line}");
        return OpStatus.Finished;
    }
}

/// <summary>Writes a flat pattern as a cutting drawing (DXF): OUTLINE, BEND_UP, BEND_DOWN.</summary>
[Operator("export.flat_pattern", "Export Flat Pattern (DXF)...", Description = "Write a sheet metal flat pattern as DXF: outline and holes on OUTLINE, bend lines on BEND_UP and BEND_DOWN.", Icon = "dxf_export", Flags = OpFlags.Register)]
public sealed class ExportFlatPatternOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";
    [Prop("Flat Pattern", Description = "The Flat Pattern feature's name. Empty: the last one.")] public string Feature { get; set; } = "";
    [Prop("Units", Description = "mm, cm, m, in, ft, mil, um.")] public string Units { get; set; } = "mm";
    [Prop("Version", Description = "R2000 (default, widest support) or R12 (legacy CAM).")] public DxfVersion Version { get; set; } = DxfVersion.R2000;
    [Prop("Polylines", Description = "Chain the outline's lines and arcs into polylines with bulges (exact).")] public bool Polylines { get; set; } = true;
    public string LastReport { get; private set; } = "";

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            var (flat, name, error) = FlatPatterns.Find(ctx, Feature);
            if (flat == null) return Fail(ctx, error!);
            var p = ctx.Ui?.PickFile("Export Flat Pattern", true, new[] { ("DXF drawing", "*.dxf") }, ctx.Doc.Name + " flat.dxf");
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (string.IsNullOrEmpty(FilePath)) return Fail(ctx, "No file path.");
        var (flat, name, error) = FlatPatterns.Find(ctx, Feature);
        if (flat == null) return Fail(ctx, error!);
        var settings = new DxfExportSettings { Version = Version, Units = DxfUnits.Parse(Units) ?? DxfUnit.Millimeters, Polylines = Polylines };
        var w = DxfExchange.ExportFlatPattern(flat, settings);
        try
        {
            // A folder that is not there yet is made (a script exporting to out/part/...).
            var folder = Path.GetDirectoryName(Path.GetFullPath(FilePath));
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            w.Save(FilePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Fail(ctx, $"Cannot write {FilePath}: {e.Message}"); }
        var size = flat.Bounds.Size;
        LastReport = $"Exported {name} to {Path.GetFileName(FilePath)}: {size.X:0.###} x {size.Y:0.###} mm, {flat.Regions.Sum(r => r.Holes.Count)} hole(s), {flat.Bends.Count} bend line(s) (DXF {Version}, {DxfUnits.Symbol(settings.Units)}).";
        ctx.Report(ReportLevel.Info, LastReport);
        foreach (var note in flat.Notes) ctx.Report(ReportLevel.Info, note);
        return OpStatus.Finished;
    }
}
