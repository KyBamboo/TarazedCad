using System.Text;
using TarazedCad.Core.Drawings;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Drafting;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Fold dimensions on a flat pattern: an edge of the blank picked, every fold line running along it measured from that
/// edge with UP or DOWN, the way the press brake's back gauge is set.
/// </summary>
public static class DrawingFoldTests
{
    private static Dictionary<string, object?> A(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);
    private static void Ok(CadSession s, string op, Dictionary<string, object?>? args = null) => Kernels.Ok(s.Call(op, args), s);
    private static void Ok(CadSession s, string op, object args) => Kernels.Ok(s.Call(op, args), s);

    // The rule: 2 mm sheet, 2 mm bend radius, K 0.44. A 90 degree bend lays flat (pi/2)(2 + 0.44 x 2) long, and its
    // bend line is drawn at its middle.
    private const double T = 2, R = 2, K = 0.44;
    private static readonly double Ba90 = Math.PI / 2 * (R + K * T);

    /// <summary>
    /// A 100 x 60 plate with, along X, a wall up at the back with a lip on its top and a flange down at the front (three
    /// folds along X), and a flange up on its right end (one fold along Y); its flat pattern seen from above.
    /// </summary>
    private static (PlacedView View, DrawingSheet Sheet) Part(CadSession s)
    {
        Ok(s, "sheet.rule", A(("name", "Test"), ("thickness", "2 mm"), ("bend_radius", "2 mm"), ("k_factor", "0.44")));
        Ok(s, "sketch.create", new { Plane = "XY" });
        Ok(s, "sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = 100.0, Y2 = 60.0 });
        var sketch = s.ActiveSketchId!;
        Ok(s, "sketch.finish");
        Ok(s, "select.item", new { Kind = "Profile", Key = sketch, Index = 0 });
        Ok(s, "feature.sheet_flange", A(("rule", "Test"), ("name", "Plate")));
        void Flange(string edge, params (string K, object? V)[] args)
        {
            var part = edge.Split(':');
            Ok(s, "select.edges", A(("kind", part[0].Trim()), ("near", part[1].Trim()), ("extend", false)));
            Ok(s, "feature.sheet_edge_flange", A(args));
        }
        Flange("X: 50, 60, 2", ("height", "30 mm"), ("name", "Wall"));
        Flange("X: 50, 58, 30", ("height", "15 mm"), ("name", "Lip"));
        Flange("X: 50, 0, 2", ("height", "20 mm"), ("flip", true), ("name", "Front"));
        Flange("Y: 100, 30, 2", ("height", "15 mm"), ("name", "Side"));
        Ok(s, "select.none");
        Ok(s, "feature.sheet_flat_pattern", A(("bodies", new List<string> { s.State.Bodies.First().Key }), ("name", "Flat")));
        var f = s.Doc.Features.Last();
        Assert.True(s.Doc.Features.All(x => x.Health != FeatureHealth.Error), string.Join(" | ", s.Doc.Features.Select(x => x.Name + ": " + x.HealthMessage)));
        string blank = s.State.FlatPatterns[f.Id].FlatBodyKey;
        Ok(s, "drawing.base_view", A(("orientation", "top"), ("scale", "1:1"), ("bodies", new List<string> { blank }), ("position", "[180, 140]"), ("name", "Blank")));
        var sheet = s.Doc.Drawing.Sheets[0];
        return (DrawingEngine.For(s).Place(s.Doc.Drawing, sheet, wait: true)[sheet.Views[0].Id], sheet);
    }

    /// <summary>A world point on the blank's straight edge running along <paramref name="dir"/> that lies lowest across it.</summary>
    private static Vec3d EdgeOfTheBlank(PlacedView pv, Vec2d dir)
    {
        var across = dir.Perp();
        var e = pv.Geometry!.Hlr.Edges.Where(x => x.Kind == CurveKind.Line && (x.End - x.Start).Length > 1 && Math.Abs(Vec2d.Cross((x.End - x.Start).Normalized(), dir)) < 1e-9)
            .OrderBy(x => Vec2d.Dot(x.Start, across)).ThenByDescending(x => (x.End - x.Start).Length).First();
        return (e.Start3 + e.End3) * 0.5;
    }

    [Test]
    public static void TheFoldsAlongAnEdgeAreMeasuredFromItWithTheirWay() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;   // a flat pattern needs exact faces
        var (pv, sheet) = Part(s);
        var view = pv.View;
        Assert.Equal(4, pv.Geometry!.BendLines.Select(l => l.Bend).Distinct().Count());

        // The front edge of the blank (along X): its three folds, nearest first.
        var front = EdgeOfTheBlank(pv, new Vec2d(1, 0));
        Ok(s, "drawing.fold_dimensions", A(("view", view.Id), ("edge_point", front)));
        var folds = sheet.Dimensions.Where(d => d.Kind == DimensionKind.Fold).ToList();
        Assert.Equal(3, folds.Count);
        SheetComposer.Compose(s, sheet, wait: true, out var layout);
        var r = folds.Select(d => layout.Dimensions[d.Id]).ToList();
        Assert.False(r.Any(x => x.Dangling), string.Join("; ", layout.Problems));
        // The front flange (16 mm flat, then its bend) is the nearest; the wall's fold is the plate's 52 mm and one bend
        // further on; the lip's fold the wall's flat and one bend more again.
        Assert.Near(16 + Ba90 / 2, r[0].Value, 1e-6, "the front fold");
        Assert.Near(52 + Ba90, r[1].Value - r[0].Value, 1e-6, "front fold to the wall's fold");
        Assert.True(r[2].Value > r[1].Value + Ba90, "the lip's fold is beyond the wall's");
        Assert.True(r[0].Text.EndsWith(" DOWN") && r[1].Text.EndsWith(" UP") && r[2].Text.EndsWith(" UP"), string.Join(" | ", r.Select(x => x.Text)));
        // Each value is the distance square across from the edge to its bend line as the view has them.
        var lines = pv.Geometry.BendLines;
        foreach (var (d, res) in folds.Zip(r))
        {
            var l = lines.First(x => x.Body == d.Refs[1].Body && x.Bend == d.Refs[1].Index);
            Assert.Near(Math.Abs(l.A.Y - pv.Frame.Project(front).Y), res.Value, 1e-6, "square across");
        }
        // Stacked: each outside the one before, beyond the edge's end.
        Assert.True(Math.Abs(folds[1].Offset) > Math.Abs(folds[0].Offset) && Math.Abs(folds[2].Offset) > Math.Abs(folds[1].Offset));

        // An edge along Y (the end of the right flange): its fold, the flange's 15 mm less the bend's 4 and half a bend
        // away. Up.
        var end = EdgeOfTheBlank(pv, new Vec2d(0, 1));
        Ok(s, "drawing.fold_dimensions", A(("view", view.Id), ("edge_point", end)));
        var side = sheet.Dimensions.Where(d => d.Kind == DimensionKind.Fold).Skip(3).ToList();
        Assert.Equal(1, side.Count);
        SheetComposer.Compose(s, sheet, wait: true, out layout);
        Assert.Near(15 - (R + T) + Ba90 / 2, layout.Dimensions[side[0].Id].Value, 1e-6, "the side fold");
        Assert.True(layout.Dimensions[side[0].Id].Text.EndsWith(" UP"));

        // Readable as placed: every fold's text clears the blank, the other texts, and the other fold dimensions' lines.
        var g = SheetComposer.Compose(s, sheet, wait: true, out layout);
        var blank = Box2d.Empty;
        foreach (var x in pv.Geometry.Hlr.Edges) { blank.Add(layout.Views[view.Id].ToSheet(x.Start)); blank.Add(layout.Views[view.Id].ToSheet(x.End)); }
        var all = sheet.Dimensions.Where(d => d.Kind == DimensionKind.Fold).ToList();
        Box2d TextBox(string id)
        {
            var b = Box2d.Empty;
            foreach (var t in g.Items.OfType<SheetText>().Where(t => t.Tag == "dim:" + id))
            {
                b.Add(t.Position + new Vec2d(0, -0.2 * t.Height));
                b.Add(t.Position + new Vec2d(DraftFont.Width(t.Text, t.Height), t.Height));
            }
            return b;
        }
        static bool Overlap(Box2d a, Box2d b) => a.Min.X < b.Max.X - 0.1 && b.Min.X < a.Max.X - 0.1 && a.Min.Y < b.Max.Y - 0.1 && b.Min.Y < a.Max.Y - 0.1;
        foreach (var d in all)
        {
            var tb = TextBox(d.Id);
            Assert.False(tb.IsEmpty, "a text for " + d.Id);
            Assert.False(Overlap(tb, blank), $"{layout.Dimensions[d.Id].Text} lies over the blank");
            foreach (var o in all.Where(o => o != d))
            {
                Assert.False(Overlap(tb, TextBox(o.Id)), $"{layout.Dimensions[d.Id].Text} over {layout.Dimensions[o.Id].Text}");
                foreach (var c in g.Items.OfType<SheetCurve>().Where(c => c.Tag == "dim:" + o.Id && c.Curve is LineSeg2d))
                {
                    var l = (LineSeg2d)c.Curve;
                    var lb = Box2d.Empty; lb.Add(l.A); lb.Add(l.B);
                    Assert.False(Overlap(tb, new Box2d(lb.Min - new Vec2d(0.05, 0.05), lb.Max + new Vec2d(0.05, 0.05))), $"{layout.Dimensions[d.Id].Text} crossed by a line of {layout.Dimensions[o.Id].Text}");
                }
            }
        }

        // Again from the same edge: nothing new, and said. A view with no fold lines: said.
        Assert.Equal(OpStatus.Cancelled, s.Call("drawing.fold_dimensions", A(("view", view.Id), ("edge_point", front))));
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[60, 60]"), ("name", "Folded")));
        Assert.Equal(OpStatus.Cancelled, s.Call("drawing.fold_dimensions", A(("view", "Folded"), ("edge_point", new Vec3d(50, 0, 0)))));
        Assert.True(s.Journal.Entries.Any(j => j.Operator == "report" && j.Message?.Contains("no fold lines") == true), "said");

        // The part changes: the wall 10 mm taller moves the lip's fold 10 mm further; the others stay.
        var wall = s.Doc.Features.First(f => f.Name == "Wall");
        TarazedCad.Core.Rna.Rna.Apply(wall, new Dictionary<string, object?> { ["height"] = "40 mm" });
        s.Recompute();
        SheetComposer.Compose(s, sheet, wait: true, out var after);
        Assert.Near(r[0].Value, after.Dimensions[folds[0].Id].Value, 1e-6);
        Assert.Near(r[1].Value, after.Dimensions[folds[1].Id].Value, 1e-6);
        Assert.Near(r[2].Value + 10, after.Dimensions[folds[2].Id].Value, 1e-6, "the lip's fold follows the wall");
        Assert.False(folds.Any(d => after.Dimensions[d.Id].Dangling), string.Join("; ", after.Problems));

        // Saved and opened, and in the PDF and DXF.
        var back = TarazedCad.Core.Serialization.Json.Deserialize<TarazedCad.Core.Data.Document>(TarazedCad.Core.Serialization.Json.Serialize(s.Doc));
        Assert.Equal(4, back.Drawing.Sheets[0].Dimensions.Count(d => d.Kind == DimensionKind.Fold && d.Refs[1].Kind == DimRefKind.Bend));
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad-fold-tests"); Directory.CreateDirectory(dir);
        var dxf = Path.Combine(dir, $"folds_{kernel}.dxf");
        foreach (var x in Directory.GetFiles(dir, $"folds_{kernel}*.dxf")) File.Delete(x);
        Ok(s, "drawing.export_dxf", A(("file_path", dxf)));
        var text = File.ReadAllText(dxf);
        Assert.True(text.Contains(" DOWN") && text.Contains(" UP"), "DXF text");
    });
}
