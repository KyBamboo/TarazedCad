using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Core.Sheet;
using TarazedCad.Testing;

/// <summary>
/// The Edge Flange's corner in its dialog (v189): Corner Type with the rows that go with it, the note that says how
/// far apart the walls stand, and a design saved before keeping its corner, with a button that closes it at a click.
/// The tray is the one of the Core tests (SheetMetalTests.Corners): a 100 × 60 plate, rule 2 thick, radius 2, K 0.44,
/// four 20 mm walls, so its volume is worked out the same way.
/// </summary>
public static class SheetCornerUiTests
{
    private static Dictionary<string, object?> D(params (string Key, object? Value)[] kv) => kv.ToDictionary(x => x.Key, x => x.Value);
    private static void Ok(OpStatus st, string what) => Assert.True(st == OpStatus.Finished, $"{what}: {st}");
    private static double Volume(CadSession s) => s.State.Bodies.Where(b => b.Shape != null).Sum(b => s.Kernel.MassProperties(b.Shape!).Volume);

    /// <summary>
    /// The closed tray (as SheetMetalTests.ClosedTray): base 92 × 52 × 2 less four reliefs, four bends of section 3π,
    /// each stopping the relief's reach short of the other, and four walls 16 high. Butt: the long walls run the whole
    /// 100, the short ones 60 − 4 − 2g. Mitre: each wall's mean length is its edge less 2 and less √2 g.
    /// </summary>
    private static double ClosedTray(double g, string corner, string relief, double rho)
    {
        double bite = relief == "Round" ? Math.PI * rho * rho / 4 : relief == "Square" ? rho * rho : 0;
        double baseV = 92 * 52 * 2 - 4 * bite * 2;
        double bends = 3 * Math.PI * (2 * (100 - 2 * (4 + rho)) + 2 * (60 - 2 * (4 + rho)));
        double walls = corner == "Mitre"
            ? 32 * (2 * (98 - Math.Sqrt(2) * g) + 2 * (58 - Math.Sqrt(2) * g))
            : 32 * (2 * 100 + 2 * (56 - 2 * g));
        return baseV + bends + walls;
    }

    private static void Tray(CadSession s)
    {
        Ok(s.Call("sheet.rule", D(("name", "Test"), ("thickness", "2 mm"), ("bend_radius", "2 mm"), ("k_factor", "0.44"))), "rule");
        Ok(s.Call("sketch.create", new { Plane = "XY" }), "sketch");
        Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = 100.0, Y2 = 60.0 }), "rectangle");
        var sketch = s.ActiveSketchId!;
        Ok(s.Call("sketch.finish"), "finish");
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 0 }), "select");
        Ok(s.Call("feature.sheet_flange", D(("rule", "Test"), ("name", "Plate"))), "plate");
        string[] edges = { "50, 60, 2", "50, 0, 2", "0, 30, 2", "100, 30, 2" };
        string[] kinds = { "X", "X", "Y", "Y" };
        for (int i = 0; i < 4; i++) Ok(s.Call("select.edges", D(("kind", kinds[i]), ("near", edges[i]), ("extend", i > 0))), "edge");
        Ok(s.Call("feature.sheet_edge_flange", D(("height", "20 mm"), ("name", "Walls"))), "walls");
    }

    private static void Edit(DialogDriver d, string feature)
    {
        Assert.True(d.Wb.Call("timeline.edit_feature", D(("feature", feature)), invoke: true), "Edit Feature");
        d.Frame(); d.Frame(); d.Park();
    }

    [Test]
    public static void TheEdgeFlangeDialogSaysHowFarApartTheWallsStand()
    {
        using var d = new DialogDriver(exact: true);
        var s = d.Session;
        Tray(s);
        Assert.RelNear(ClosedTray(0.25, "Butt", "Round", 4), Volume(s), 1e-9, "a new flange closes its corners, Butt");
        Edit(d, "Walls");

        // Butt: the toggle that swaps which wall runs through; the relief follows the rule, so its own rows are hidden.
        Assert.Equal("Butt", d.Shown("Corner Type"));
        foreach (var row in new[] { "Corner Gap", "Swap Which Overlaps", "Rule's Corner Relief" })
            Assert.True(d.Says(row), $"the dialog has \"{row}\": {string.Join(" | ", d.Painter.Said!.Where(t => t.Length < 40))}");
        Assert.True(!d.Says("Corner Relief") && !d.Says("Relief Size"), "the relief comes from the rule: its own rows are hidden");
        Assert.True(d.AllSaid.Contains("4 corners: the walls stand exactly 0.25 mm apart (the wall on the longer edge runs through); a round corner relief reaching 4 mm is cut into the plate."), d.AllSaid);

        // The gap typed: the note says it, and the preview is the tray at that gap.
        d.Type("Corner Gap", "1 mm", leaveBy: "Height");
        Assert.True(d.AllSaid.Contains("the walls stand exactly 1 mm apart"), d.AllSaid);
        Assert.RelNear(ClosedTray(1, "Butt", "Round", 4), Volume(s), 1e-9, "the preview at a gap of 1");

        // Mitre: no toggle (both walls are cut alike); the note says so.
        d.Pick("Corner Type", "Mitre");
        Assert.True(!d.Says("Swap Which Overlaps"), "Mitre has no wall that runs through");
        Assert.True(d.AllSaid.Contains("the walls stand exactly 1 mm apart (both walls cut on the plane between them)"), d.AllSaid);
        Assert.RelNear(ClosedTray(1, "Mitre", "Round", 4), Volume(s), 1e-9, "the mitred preview");

        // The relief of the flange's own: Square, 3 across; a tear has no size.
        var (cx, cy) = d.At("Rule's Corner Relief");
        d.ClickAt(cx + 4, cy + 4);
        d.Park();
        Assert.True(d.Says("Corner Relief") && d.Says("Relief Size"), $"the flange's own relief rows are shown: {string.Join(" | ", d.Painter.Said!.Where(t => t.Length < 40))}");
        d.Pick("Corner Relief", "Square");
        d.Type("Relief Size", "3 mm", leaveBy: "Height");
        Assert.True(d.AllSaid.Contains("a square corner relief reaching 3 mm"), d.AllSaid);
        Assert.RelNear(ClosedTray(1, "Mitre", "Square", 3), Volume(s), 1e-9, "square relief 3");
        d.Pick("Corner Relief", "Tear");
        Assert.True(!d.Says("Relief Size"), "a tear has no size");
        Assert.True(d.AllSaid.Contains("the bends stop a tear width short of each other"), d.AllSaid);

        // OK, then Undo: the flange as it was before the dialog.
        d.Wb.Dialog.Commit();
        d.Frame();
        var f = s.Doc.Features.OfType<SheetEdgeFlangeFeature>().Single();
        Assert.True(f.Corner == SheetCornerType.Mitre && f.CornerRelief == CornerReliefKind.Tear && !f.RuleCornerRelief, "kept at OK");
        Ok(s.Call("ed.undo"), "undo");
        f = s.Doc.Features.OfType<SheetEdgeFlangeFeature>().Single();
        Assert.True(f.Corner == SheetCornerType.Butt && f.RuleCornerRelief, "one undo step takes the whole edit back");
        Assert.RelNear(ClosedTray(0.25, "Butt", "Round", 4), Volume(s), 1e-9, "undone");
        Assert.True(!d.Ui.HasPopups, "no pop-up anywhere");
    }

    [Test]
    public static void ADesignSavedBeforeKeepsItsCornerAndOffersToCloseIt()
    {
        // Saved by v188 (the Core tests' file): the tray with the corner from before.
        using var d = new DialogDriver(exact: true);
        var s = d.Session;
        s.Open(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../TarazedCad.Core.Tests/Data/sheet_tray_v188.apx")));
        d.Frame();
        double asBuilt = 9568 + 286 * (3 * Math.PI + 32);
        Assert.RelNear(asBuilt, Volume(s), 1e-9, "opened as built");
        Edit(d, "Walls");
        Assert.Equal("Open", d.Shown("Corner Type"));
        Assert.True(!d.Says("Swap Which Overlaps") && !d.Says("Rule's Corner Relief"), "the corner from before has no relief rows");
        Assert.True(d.AllSaid.Contains("At a square corner the two walls stand 2.25 mm apart (the bend radius 2 mm and the gap 0.25 mm). This flange keeps that corner as built."), d.AllSaid);
        Assert.True(d.Says("Close the corners (Butt)"), "the note offers to close the corners");

        // A click closes them in the preview; Cancel leaves the corner as it was.
        var (bx, by) = d.At("Close the corners (Butt)");
        d.ClickAt(bx + 6, by + 4);
        d.Park();
        var f = (SheetEdgeFlangeFeature)d.Wb.Dialog.Session!.Feature;
        Assert.Equal(SheetCornerType.Butt, f.Corner, "the click set Butt");
        Assert.RelNear(ClosedTray(0.25, "Butt", "Round", 4), Volume(s), 1e-9, "the preview: the walls exactly the gap apart");
        Assert.True(d.Says("Swap Which Overlaps") && !d.Says("Close the corners (Butt)"), "Butt's rows, and the offer is gone");
        d.Wb.Dialog.Cancel();
        d.Frame();
        Assert.Equal(SheetCornerType.Open, s.Doc.Features.OfType<SheetEdgeFlangeFeature>().Single().Corner, "cancelled: as built");
        Assert.RelNear(asBuilt, Volume(s), 1e-9, "cancelled");

        // Again, and OK: one undo step takes it back.
        Edit(d, "Walls");
        (bx, by) = d.At("Close the corners (Butt)");
        d.ClickAt(bx + 6, by + 4);
        d.Wb.Dialog.Commit();
        d.Frame();
        Assert.Equal(SheetCornerType.Butt, s.Doc.Features.OfType<SheetEdgeFlangeFeature>().Single().Corner);
        Assert.RelNear(ClosedTray(0.25, "Butt", "Round", 4), Volume(s), 1e-9, "closed");
        Ok(s.Call("ed.undo"), "undo");
        Assert.Equal(SheetCornerType.Open, s.Doc.Features.OfType<SheetEdgeFlangeFeature>().Single().Corner, "undone");
        Assert.RelNear(asBuilt, Volume(s), 1e-9, "undone: as built");
    }
}
