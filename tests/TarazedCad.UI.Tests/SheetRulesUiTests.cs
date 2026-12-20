using TarazedCad.Core.Data;
using TarazedCad.Core.Rna;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Core.Sheet;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI;
using TarazedCad.UI.Editors;

/// <summary>
/// Sheet metal rules in the window (found using v185: the Flange's Rule field was empty, the design had no rule until
/// OK, there was nowhere to change a rule, and a second outline picked for a Flange was an error). Now: a rule is
/// there the moment a tool asks; the Rule field is a list showing it, with a button to the rules; the rules are
/// changed in place in the browser; and a one-item input takes the newest pick.
/// </summary>
public static class SheetRulesUiTests
{
    private static Dictionary<string, object?> D(params (string Key, object? Value)[] kv) => kv.ToDictionary(x => x.Key, x => x.Value);
    private static void Ok(OpStatus st, string what) => Assert.True(st == OpStatus.Finished, $"{what}: {st}");
    private static double Volume(CadSession s) => s.State.Bodies.Where(b => b.Shape != null).Sum(b => s.Kernel.MassProperties(b.Shape!).Volume);

    /// <summary>A sketch on XY with these rectangles (x1, y1, x2, y2); returns its id.</summary>
    private static string Sketch(CadSession s, params (double, double, double, double)[] rectangles)
    {
        Ok(s.Call("sketch.create", new { Plane = "XY" }), "sketch");
        foreach (var (x1, y1, x2, y2) in rectangles) Ok(s.Call("sketch.rectangle", new { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 }), "rectangle");
        var id = s.ActiveSketchId!;
        Ok(s.Call("sketch.finish"), "finish");
        return id;
    }

    // A field of the rules in the browser, by its label: the label is drawn ending where its field begins.
    private static (float X, float Y) RuleField(DialogDriver d, string label)
    {
        var at = d.Painter.Placed!.Last(t => t.Text == label);
        return (at.X + 7 * label.Length + 6 + 20, at.Y + 4);
    }
    private static void TypeRule(DialogDriver d, string label, string text, string leaveBy)
    {
        var (x, y) = RuleField(d, label);
        d.ClickAt(x, y);
        Assert.True(d.Ui.IsEditingText, $"the rule's {label} has the keyboard");
        d.Frame(() => { d.Ui.In.Mods = Mods.Ctrl; d.Ui.In.Keys.Add(new KeyPress("A", Mods.Ctrl, false)); });
        d.Ui.In.Mods = Mods.None;
        d.Frame(() => d.Ui.In.Text.Append(text));
        var (lx, ly) = RuleField(d, leaveBy);
        d.ClickAt(lx, ly);
        if (d.Ui.IsEditingText) d.Frame(() => d.Ui.In.Keys.Add(new KeyPress("Tab", Mods.None, false)));
        d.Frame(); d.Frame();
    }
    private static void ClickText(DialogDriver d, string text)
    {
        var (x, y) = d.At(text);
        d.ClickAt(x + 6, y + 4);
        d.Frame(); d.Frame();
    }

    [Test]
    public static void ARuleIsThereWhenTheFlangeAsksAndTheRulesAreChangedInTheBrowser()
    {
        using var d = new DialogDriver();
        var s = d.Session;
        var sketch = Sketch(s, (0, 0, 100, 60));
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 0 }), "select");
        Assert.Equal(0, s.Doc.SheetMetalRules.Count, "a design with no sheet metal in it has no rules");

        // SHEET METAL > Flange. The design has its rules at once, the Rule field shows the first, and the plate is
        // previewed. (v185: no rule until OK; the dialog said "The design has no sheet metal rule" and Rule was empty.)
        Assert.True(d.Wb.Call("feature.sheet_flange", null, invoke: true));
        d.Frame(); d.Frame();
        var dialog = d.Wb.Dialog.Session!;
        var f = (SheetFlangeFeature)dialog.Feature;
        Assert.Equal(3, s.Doc.SheetMetalRules.Count, "the rules are there the moment the tool asks");
        Assert.Equal(FeatureHealth.Ok, dialog.Health, dialog.Message ?? "");
        Assert.Equal("Steel 1.5 mm", f.Rule);
        Assert.Equal("Steel 1.5 mm", d.Shown("Rule"), "the Rule field shows the rule");
        Assert.RelNear(100 * 60 * 1.5, Volume(s), 1e-6, "the plate is previewed at the rule's thickness");

        // Cancelled, the tool leaves the design as it was: the rules it was given, untouched, go with it. Started
        // again they are there again.
        d.Wb.Dialog.Cancel();
        d.Frame(); d.Frame();
        Assert.Equal(0, s.Doc.SheetMetalRules.Count, "a cancelled Flange leaves no rules behind");
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 0 }), "select");
        Assert.True(d.Wb.Call("feature.sheet_flange", null, invoke: true));
        d.Frame(); d.Frame();
        dialog = d.Wb.Dialog.Session!;
        f = (SheetFlangeFeature)dialog.Feature;
        Assert.True(s.Doc.SheetMetalRules.Count == 3 && f.Rule == "Steel 1.5 mm" && dialog.Health == FeatureHealth.Ok, "started again: the rules are there again");

        // The field is a list of the design's rules.
        d.Pick("Rule", "Aluminium 2 mm");
        Assert.Equal("Aluminium 2 mm", f.Rule);
        Assert.RelNear(100 * 60 * 2.0, Volume(s), 1e-6, "another rule, another thickness");

        // The small button beside the list opens the rules in the browser, this rule's values shown.
        var browser = (BrowserEditor)d.Wb.EditorOf(SpaceType.Browser);
        Assert.True(browser.OpenSheetRule == null && !d.Says("K-Factor"), "the rules are not open yet");
        var r = d.Wb.Dialog.Rect;
        d.ClickAt(r.Right - 12 - 11, d.At("Rule").Y + 4);
        d.Frame(); d.Frame();
        Assert.Equal("Aluminium 2 mm", browser.OpenSheetRule);
        foreach (var word in new[] { "Sheet Metal Rules", "Name", "Thickness", "Bend Radius", "K-Factor", "Bend Relief", "Relief Width", "Relief Depth", "Tear Width", "Remove", "Add rule" })
            Assert.True(d.Says(word), $"the rules show \"{word}\": {string.Join(" | ", d.Painter.Said!.Where(t => t.Length < 30))}");
        Assert.True(d.AllSaid.Contains("2 mm thick, bend radius 2 mm, K-factor 0.44."), d.AllSaid);
        Assert.True(d.Wb.Dialog.Session != null, "the Flange's dialog is still open beside it");

        // Thickness typed in the rule: the rule is changed, and the plate in the open dialog follows at once.
        TypeRule(d, "Thickness", "3", leaveBy: "K-Factor");
        Assert.Equal("3", s.Doc.SheetMetalRules[1].Thickness);
        Assert.RelNear(100 * 60 * 3.0, Volume(s), 1e-6, "the preview is the plate at the new thickness");
        // A value that cannot stand is refused in a line under the fields; the rule is as it was. Nothing pops up.
        TypeRule(d, "K-Factor", "7", leaveBy: "Thickness");
        Assert.Equal("0.44", s.Doc.SheetMetalRules[1].KFactor);
        Assert.True(SheetRulesUi.Said != null && SheetRulesUi.Said.Contains("the K-factor must lie between 0"), SheetRulesUi.Said ?? "nothing said");
        Assert.True(d.AllSaid.Contains("K-factor must lie between 0"), "the refusal is drawn in the browser");
        Assert.True(!d.Ui.HasPopups, "no pop-up");

        // OK: the plate is made by the rule picked.
        d.Wb.Dialog.Commit();
        d.Frame(); d.Frame();
        var plate = s.Doc.Features.OfType<SheetFlangeFeature>().Single();
        Assert.True(plate.Rule == "Aluminium 2 mm" && plate.Health == FeatureHealth.Ok);
        string plateName = plate.Name;

        // The rule renamed: the feature follows. Its thickness changed: the plate is built again.
        TypeRule(d, "Name", "Alu 3", leaveBy: "Thickness");
        Assert.Equal("Alu 3", s.Doc.SheetMetalRules[1].Name);
        Assert.Equal("Alu 3", plate.Rule, "the feature follows the rule's new name");
        Assert.Equal("Alu 3", browser.OpenSheetRule);
        TypeRule(d, "Thickness", "2.5", leaveBy: "K-Factor");
        Assert.RelNear(100 * 60 * 2.5, Volume(s), 1e-6, "editing a rule builds again what uses it");
        Assert.True(d.AllSaid.Contains($"Used by {plateName}."), d.AllSaid);
        // A name another rule has is refused in the line.
        TypeRule(d, "Name", "Steel 1.5 mm", leaveBy: "Thickness");
        Assert.True(s.Doc.SheetMetalRules[1].Name == "Alu 3" && SheetRulesUi.Said!.Contains("already a rule named 'Steel 1.5 mm'"), SheetRulesUi.Said ?? "");

        // Remove: a rule in use stays, and the line says who uses it.
        ClickText(d, "Remove");
        Assert.Equal(3, s.Doc.SheetMetalRules.Count);
        Assert.True(SheetRulesUi.Said!.Contains($"Alu 3 is used by {plateName}, so it stays."), SheetRulesUi.Said);
        Assert.True(d.AllSaid.Contains("so it stays") && !d.Ui.HasPopups, "said in the browser, not in a pop-up");

        // Add rule: a new one with a name of its own, its values open; unused, it can be removed.
        ClickText(d, "Add rule");
        Assert.Equal(4, s.Doc.SheetMetalRules.Count);
        Assert.Equal("Rule 4", browser.OpenSheetRule);
        Assert.True(d.AllSaid.Contains("Not used yet."), d.AllSaid);
        TypeRule(d, "Bend Radius", "0.5 mm", leaveBy: "Thickness");
        Assert.Equal("0.5 mm", s.Doc.SheetMetalRules[3].BendRadius);
        ClickText(d, "Remove");
        Assert.Equal(3, s.Doc.SheetMetalRules.Count, "the unused rule is removed");
        Assert.True(s.Doc.SheetMetalRules.All(x => x.Name != "Rule 4"));

        // Each change was an undo step: the last one back, and the rule is there again.
        Ok(s.Call("ed.undo"), "undo");
        Assert.Equal(4, s.Doc.SheetMetalRules.Count, "undo brings the removed rule back");

        // SHEET METAL > Sheet Metal Rule... comes to the same place; a rule in the browser is opened by a click.
        browser.ExpandSheetRules(null);
        d.Frame();
        ClickText(d, "Stainless 1 mm");
        Assert.Equal("Stainless 1 mm", browser.OpenSheetRule);
        d.Wb.Call("sheet.rule", D(("name", "Steel 1.5 mm")), invoke: true);
        d.Frame(); d.Frame();
        Assert.Equal("Steel 1.5 mm", browser.OpenSheetRule);
        Assert.True(d.AllSaid.Contains("1.5 mm thick, bend radius 1.5 mm, K-factor 0.44."), d.AllSaid);
    }

    [Test]
    public static void TheRulesCommandOnADesignWithoutRulesGivesItTheStartingRules()
    {
        using var d = new DialogDriver();
        Assert.Equal(0, d.Session.Doc.SheetMetalRules.Count);
        d.Wb.Call("sheet.rule", null, invoke: true);
        d.Frame(); d.Frame();
        Assert.Equal(3, d.Session.Doc.SheetMetalRules.Count, "the rules are there to be changed");
        var browser = (BrowserEditor)d.Wb.EditorOf(SpaceType.Browser);
        Assert.Equal("Steel 1.5 mm", browser.OpenSheetRule);
        Assert.True(d.Says("Sheet Metal Rules") && d.Says("K-Factor") && d.Says("Add rule"), "shown in the browser");
        // From the console, a rule named with nothing to change is shown too (and is not changed by it).
        var before = TarazedCad.Core.Serialization.Json.Serialize(d.Session.Doc.SheetMetalRules, compact: true);
        d.Wb.Call("sheet.rule", D(("name", "Stainless 1 mm")), invoke: false);
        d.Frame(); d.Frame();
        Assert.Equal("Stainless 1 mm", browser.OpenSheetRule);
        Assert.Equal(before, TarazedCad.Core.Serialization.Json.Serialize(d.Session.Doc.SheetMetalRules, compact: true));
        // With something to change it changes the rule, as in a script.
        d.Wb.Call("sheet.rule", D(("name", "Stainless 1 mm"), ("thickness", "0.8 mm")), invoke: false);
        Assert.Equal("0.8 mm", d.Session.Doc.SheetMetalRules[2].Thickness);
    }

    [Test]
    public static void AOneItemInputTakesTheNewestPickAndTheOthersKeepAdding()
    {
        using var d = new DialogDriver();
        var s = d.Session;
        // Two outlines in one sketch. The Flange takes one: the second picked takes the first one's place.
        var sketch = Sketch(s, (0, 0, 100, 60), (150, 0, 200, 40));
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 0 }), "select");
        Assert.True(d.Wb.Call("feature.sheet_flange", null, invoke: true));
        d.Frame(); d.Frame();
        var dialog = d.Wb.Dialog.Session!;
        var flange = (SheetFlangeFeature)dialog.Feature;
        Assert.Equal(1, flange.Profiles.Count);
        var first = flange.Profiles[0];
        double firstVolume = Volume(s);
        // The second outline clicked (a click in a dialog adds to the selection).
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 1, Extend = true }), "pick the other outline");
        d.Frame(); d.Frame();
        Assert.Equal(1, flange.Profiles.Count, "one outline: the newest");
        Assert.True(!flange.Profiles[0].Equals(first), "the second outline took the first one's place");
        Assert.Equal(FeatureHealth.Ok, dialog.Health, dialog.Message ?? "");
        Assert.True(!(dialog.Message ?? "").Contains("one plate"), "no word about one too many (v185: \"A flange is one plate: pick one closed outline\")");
        Assert.Equal(1, s.Selection.Items.Count(i => i.Kind == SelKind.Profile), "the first outline is no longer selected");
        Assert.True(Math.Abs(Volume(s) - firstVolume) > 1, "the plate previewed is the other outline's");
        Assert.True(Math.Abs(Volume(s) - 100 * 60 * 1.5) < 1e-6 * 9000 || Math.Abs(Volume(s) - 50 * 40 * 1.5) < 1e-6 * 3000, $"one plate of one outline: {Volume(s)}");
        d.Wb.Dialog.Commit();
        d.Frame(); d.Frame();
        Assert.Equal(1, s.State.Bodies.Count(b => b.Shape != null));

        // Edge Flange takes several edges: a second edge picked is added to the first.
        var body = s.State.Bodies.Single(b => b.Shape != null);
        var box = s.Kernel.Bounds(body.Shape!);
        string name = s.Doc.Bodies.TryGetValue(body.Key, out var meta) && meta.Name is { Length: > 0 } given ? given : body.DefaultName;
        Ok(s.Call("select.edges", D(("body", name), ("kind", "X"), ("near", $"{(box.Min.X + box.Max.X) / 2}, {box.Min.Y}, 1.5"))), "an edge");
        Assert.True(d.Wb.Call("feature.sheet_edge_flange", null, invoke: true));
        d.Frame(); d.Frame();
        var walls = (SheetEdgeFlangeFeature)d.Wb.Dialog.Session!.Feature;
        Assert.Equal(1, walls.Edges.Count);
        Ok(s.Call("select.edges", D(("body", name), ("kind", "Y"), ("near", $"{box.Min.X}, {(box.Min.Y + box.Max.Y) / 2}, 1.5"), ("extend", true))), "a second edge");
        d.Frame(); d.Frame();
        Assert.Equal(2, walls.Edges.Count, "Edge Flange keeps both edges");
        d.Wb.Dialog.Cancel();
        d.Frame();

        // Bend takes one line: the second line picked takes the first one's place.
        Ok(s.Call("sketch.create", new { Plane = "XY" }), "sketch");
        Ok(s.Call("sketch.line", new { X1 = box.Min.X - 5, Y1 = 10.0, X2 = box.Max.X + 5, Y2 = 10.0 }), "line 1");
        Ok(s.Call("sketch.line", new { X1 = box.Min.X - 5, Y1 = 25.0, X2 = box.Max.X + 5, Y2 = 25.0 }), "line 2");
        var lines = s.ActiveSketchId!;
        var ids = s.ActiveSketch!.Model.Curves.Select(c => c.Id).ToList();
        Ok(s.Call("sketch.finish"), "finish");
        Ok(s.Call("select.item", new { Kind = "SketchCurve", Key = lines, Index = ids[0] }), "the first line");
        Assert.True(d.Wb.Call("feature.sheet_bend", null, invoke: true));
        d.Frame(); d.Frame();
        var bend = (SheetBendFeature)d.Wb.Dialog.Session!.Feature;
        Assert.True(bend.Line.CurveIds.SequenceEqual(new[] { ids[0] }), "the bend line picked before the tool");
        Ok(s.Call("select.item", new { Kind = "SketchCurve", Key = lines, Index = ids[1], Extend = true }), "the second line");
        d.Frame(); d.Frame();
        Assert.True(bend.Line.CurveIds.SequenceEqual(new[] { ids[1] }), $"one bend line, the newest: {string.Join(",", bend.Line.CurveIds)}");
        Assert.True(!(d.Wb.Dialog.Session!.Message ?? "").Contains("ONE straight sketch line"), "no word about one too many");
        d.Wb.Dialog.Cancel();
        d.Frame();
    }

    [Test]
    public static void CornerGapMovesTheWallsWhetherOrNotTheRulesRadiusIsUsed()
    {
        using var d = new DialogDriver();
        var s = d.Session;
        var sketch = Sketch(s, (0, 0, 100, 60));
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 0 }), "select");
        Ok(s.Call("feature.sheet_flange", D(("name", "Plate"))), "flange");
        Ok(s.Call("select.edges", D(("body", "Body1"), ("kind", "X"), ("near", "50, 0, 1.5"))), "edge 1");
        Ok(s.Call("select.edges", D(("body", "Body1"), ("kind", "Y"), ("near", "0, 30, 1.5"), ("extend", true))), "edge 2");
        Assert.True(d.Wb.Call("feature.sheet_edge_flange", null, invoke: true));
        d.Frame(); d.Frame();
        var dialog = d.Wb.Dialog.Session!;
        var f = (SheetEdgeFlangeFeature)dialog.Feature;
        Assert.True(f.RuleRadius && f.Edges.Count == 2, "two edges that meet at a corner, the rule's bend radius used");
        Assert.Equal(SheetCornerType.Butt, f.Corner, "a new flange closes its corner");
        // What a wall is in section: the bend's quarter ring and the flat wall past it (height 20 measured outside).
        double Section(double r) => Math.PI / 4 * ((r + 1.5) * (r + 1.5) - r * r) + 1.5 * (20 - r - 1.5);
        // Butt (v189): the long wall runs through, the short one ends the gap short of the long wall's inside face,
        // so the walls stand exactly the gap apart whatever the radius. A wider gap takes that much off the short
        // wall alone, and off its flat part only (the bends stop at the corner relief, which the gap does not move).
        d.Type("Corner Gap", "0.25", leaveBy: "Height");
        double narrow = Volume(s);
        Assert.True(d.AllSaid.Contains("1 corner: the walls stand exactly 0.25 mm apart"), d.AllSaid);
        d.Type("Corner Gap", "3", leaveBy: "Height");
        Assert.Equal(FeatureHealth.Ok, dialog.Health, dialog.Message ?? "");
        double wide = Volume(s);
        Assert.RelNear(2.75 * 1.5 * (20 - 1.5 - 1.5), narrow - wide, 2e-2, "the rule's radius: 2.75 mm more gap is off the short wall");
        Assert.True(d.AllSaid.Contains("1 corner: the walls stand exactly 3 mm apart"), d.AllSaid);
        // With a radius of its own (0.5), the same: the gap does as much, and is the whole opening again.
        f.RuleRadius = false; f.BendRadius = "0.5 mm";
        dialog.Preview();
        d.Frame(); d.Frame();
        d.Type("Corner Gap", "0.25", leaveBy: "Height");
        double ownNarrow = Volume(s);
        Assert.True(d.AllSaid.Contains("1 corner: the walls stand exactly 0.25 mm apart"), d.AllSaid);
        d.Type("Corner Gap", "3", leaveBy: "Height");
        double ownWide = Volume(s);
        Assert.RelNear(2.75 * 1.5 * (20 - 0.5 - 1.5), ownNarrow - ownWide, 2e-2, "a radius of its own: the same 2.75 mm is off the short wall");

        // Corner Type Open, the corner from before: a wall ends 3 + gap from the corner with the rule's radius (1.5),
        // where its bend ends the gap short of the other wall's bend. A wider gap takes that much off each of the two
        // walls; with a radius of its own (0.5) the gap does as much, but is 0.25 of an opening of 0.75.
        d.Pick("Corner Type", "Open");
        d.Type("Corner Gap", "0.25", leaveBy: "Height");
        ownNarrow = Volume(s);
        Assert.True(d.AllSaid.Contains("the two walls stand 0.75 mm apart (the bend radius 0.5 mm and the gap 0.25 mm)"), d.AllSaid);
        d.Type("Corner Gap", "3", leaveBy: "Height");
        ownWide = Volume(s);
        Assert.RelNear(2 * 2.75 * Section(0.5), ownNarrow - ownWide, 2e-2, "Open, a radius of its own: 2.75 mm off the end of both walls");
        f.RuleRadius = true;
        dialog.Preview();
        d.Frame(); d.Frame();
        d.Type("Corner Gap", "0.25", leaveBy: "Height");
        narrow = Volume(s);
        Assert.True(d.AllSaid.Contains("the two walls stand 1.75 mm apart (the bend radius 1.5 mm and the gap 0.25 mm)"), d.AllSaid);
        d.Type("Corner Gap", "3", leaveBy: "Height");
        wide = Volume(s);
        Assert.RelNear(2 * 2.75 * Section(1.5), narrow - wide, 2e-2, "Open, the rule's radius: 2.75 mm off the end of both walls");
        Assert.True(d.AllSaid.Contains("the two walls stand 4.5 mm apart (the bend radius 1.5 mm and the gap 3 mm)"), d.AllSaid);
        d.Wb.Dialog.Cancel();
        d.Frame();
    }
}
