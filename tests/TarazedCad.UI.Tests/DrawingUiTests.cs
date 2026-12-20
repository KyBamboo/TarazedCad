using TarazedCad.Core.Drawings;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Screen;

/// <summary>
/// The drawing tools of this release, used the way a hand uses them: the Fold Dimensions tool clicked on the edges of a
/// blank, and the front of a view picked by clicking one of its faces, then turned with the panel's buttons.
/// </summary>
public static class DrawingUiTests
{
    private static Dictionary<string, object?> A(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);
    private static void Ok(CadSession s, string op, object? args = null) => Assert.Equal(TarazedCad.Core.Ops.OpStatus.Finished, s.Call(op, args), op);
    private static void Ok(CadSession s, string op, Dictionary<string, object?> args) => Assert.Equal(TarazedCad.Core.Ops.OpStatus.Finished, s.Call(op, (IReadOnlyDictionary<string, object?>)args), op);

    /// <summary>Clicks a point of the paper (mm) where the sheet now shows it.</summary>
    private static void ClickSheet(DialogDriver w, Vec2d p)
    {
        var at = w.Wb.Drawings.ScreenOf(p);
        w.ClickAt(at.X, at.Y);
    }

    [Test]
    public static void TheFoldToolDimensionsEachFoldAlongTheEdgeClicked()
    {
        using var w = new DialogDriver(exact: true);
        var s = w.Session;
        // A 100 x 60 plate: a wall with a lip at the back and a flange down at the front (three folds along X), a
        // flange up on the right end (one along Y); its blank seen from above.
        Ok(s, "sheet.rule", A(("name", "Test"), ("thickness", "2 mm"), ("bend_radius", "2 mm"), ("k_factor", "0.44")));
        Ok(s, "sketch.create", new { Plane = "XY" });
        Ok(s, "sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = 100.0, Y2 = 60.0 });
        var sketch = s.ActiveSketchId!;
        Ok(s, "sketch.finish");
        Ok(s, "select.item", new { Kind = "Profile", Key = sketch, Index = 0 });
        Ok(s, "feature.sheet_flange", A(("rule", "Test"), ("name", "Plate")));
        foreach (var (edge, h, flip, name) in new[] { ("X: 50, 60, 2", "30 mm", false, "Wall"), ("X: 50, 58, 30", "15 mm", false, "Lip"), ("X: 50, 0, 2", "20 mm", true, "Front"), ("Y: 100, 30, 2", "15 mm", false, "Side") })
        {
            var part = edge.Split(':');
            Ok(s, "select.edges", A(("kind", part[0].Trim()), ("near", part[1].Trim()), ("extend", false)));
            Ok(s, "feature.sheet_edge_flange", A(("height", h), ("flip", flip), ("name", name)));
        }
        Ok(s, "select.none");
        Ok(s, "feature.sheet_flat_pattern", A(("bodies", new List<string> { s.State.Bodies.First().Key }), ("name", "Flat")));
        Assert.True(s.Doc.Features.All(x => x.Health != FeatureHealth.Error), string.Join(" | ", s.Doc.Features.Select(x => x.Name + ": " + x.HealthMessage)));
        string blank = s.State.FlatPatterns[s.Doc.Features.Last().Id].FlatBodyKey;
        Ok(s, "drawing.base_view", A(("orientation", "top"), ("scale", "1:1"), ("bodies", new List<string> { blank }), ("position", "[180, 140]"), ("name", "Blank")));
        Assert.True(w.Wb.Call("workspace.set", new() { ["workspace"] = "Drawing" }));
        w.Frame(); w.Frame(); w.Frame();
        var sheet = s.Doc.Drawing.Sheets[0];
        var pv = DrawingEngine.For(s).Place(s.Doc.Drawing, sheet, wait: true)[sheet.Views[0].Id];
        // The middle, on the paper, of the blank's outermost straight edge along dir: lowest across it (dir's left side
        // is "across"), so (1, 0) gives the front edge and (0, 1) the right end's.
        Vec2d EdgeMiddle(Vec2d dir)
        {
            var across = dir.Perp();
            var e = pv.Geometry!.Hlr.Edges.Where(x => x.Kind == CurveKind.Line && (x.End - x.Start).Length > 1 && Math.Abs(Vec2d.Cross((x.End - x.Start).Normalized(), dir)) < 1e-9)
                .OrderBy(x => Vec2d.Dot(x.Start, across)).ThenByDescending(x => (x.End - x.Start).Length).First();
            return pv.ToSheet((e.Start + e.End) * 0.5);
        }

        // The tool from the Annotate group; it stays on for the next edge.
        Assert.True(w.Wb.Call("drawing.tool_fold_dimensions"));
        Assert.Equal(DrawingTool.FoldDimension, w.Wb.Drawings.Tool);
        ClickSheet(w, EdgeMiddle(new Vec2d(1, 0)));
        var folds = sheet.Dimensions.Where(d => d.Kind == DimensionKind.Fold).ToList();
        Assert.Equal(3, folds.Count);
        Assert.Equal(DrawingTool.FoldDimension, w.Wb.Drawings.Tool);
        SheetComposer.Compose(s, sheet, wait: true, out var layout);
        var texts = folds.Select(d => layout.Dimensions[d.Id].Text).ToList();
        Assert.True(texts[0].EndsWith(" DOWN") && texts[1].EndsWith(" UP") && texts[2].EndsWith(" UP"), string.Join(" | ", texts));

        // The right end's edge: its one fold.
        ClickSheet(w, EdgeMiddle(new Vec2d(0, 1)));
        Assert.Equal(4, sheet.Dimensions.Count(d => d.Kind == DimensionKind.Fold));
        // The same edge again: nothing new, and the reason is in the status line.
        ClickSheet(w, EdgeMiddle(new Vec2d(0, 1)));
        Assert.Equal(4, sheet.Dimensions.Count(d => d.Kind == DimensionKind.Fold));
        Assert.True(w.Wb.StatusMessage?.Contains("already dimensioned") == true, w.Wb.StatusMessage ?? "(nothing said)");
    }

    [Test]
    public static void AFaceClickedOnTheViewBecomesTheFrontAndTheButtonsTurnIt()
    {
        using var w = new DialogDriver();
        var s = w.Session;
        Ok(s, "feature.box", A(("length", "60 mm"), ("width", "40 mm"), ("height", "30 mm")));
        Ok(s, "drawing.base_view", A(("orientation", "iso"), ("scale", "1:1"), ("position", "[150, 150]"), ("name", "Part")));
        Assert.True(w.Wb.Call("workspace.set", new() { ["workspace"] = "Drawing" }));
        var sheet = s.Doc.Drawing.Sheets[0];
        var view = sheet.Views[0];
        w.Wb.Drawings.Select(new[] { view.Id });
        w.Frame(); w.Frame(); w.Frame();

        // The panel's Front Face row: Pick a Face turns the tool on.
        Assert.True(w.Says("Side Shown") && w.Says("Turn"), w.AllSaid);
        var b = w.At("Pick a Face");
        w.ClickAt(b.X + 8, b.Y + 4);
        Assert.Equal(DrawingTool.PickFront, w.Wb.Drawings.Tool);

        // The box's right face (x = 30) as the iso view shows it: it becomes the front, and the tool goes back to Select.
        var pv = DrawingEngine.For(s).Place(s.Doc.Drawing, sheet, wait: true)[view.Id];
        ClickSheet(w, pv.ToSheet(pv.Frame.Project(new Vec3d(30, 0, 15))));
        Assert.Equal("right", view.Orientation);
        Assert.Equal(DrawingTool.Select, w.Wb.Drawings.Tool);

        // A quarter turn each way with the Turn row's buttons, and back.
        w.Frame();
        var left = w.At("↺");
        w.ClickAt(left.X + 4, left.Y + 4);
        Assert.Equal(90, view.Turn);
        w.Frame();
        var right = w.At("↻");
        w.ClickAt(right.X + 4, right.Y + 4);
        Assert.Equal(0, view.Turn);
    }
}
