using TarazedCad.Core.Drawings;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Drafting;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Choosing which side of the part is the front: a base view shows any of the six sides, turned a quarter at a time,
/// or the flat face clicked in it; the views projected from it follow as third-angle projection has them, and its
/// dimensions keep measuring what they measured or are marked lost.
/// </summary>
public static class DrawingFrontTests
{
    private static Dictionary<string, object?> A(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);
    private static void Ok(CadSession s, string op, Dictionary<string, object?>? args = null) => Kernels.Ok(s.Call(op, args), s);

    private static ViewFrame Frame(CadSession s, string name)
    {
        var d = s.Doc.Drawing; var (sheet, v) = d.FindView(name) is { } f ? (f.Sheet, f.View) : throw new AssertionException("no view " + name);
        return DrawingEngine.For(s).FrameOf(d, sheet, v);
    }

    private static void Same(Vec3d expected, Vec3d actual, string what) =>
        Assert.True(expected.ApproxEquals(actual, 1e-9), $"{what}: expected {expected}, got {actual}");

    /// <summary>A 60 × 40 × 30 box (X × Y × Z, centred in XY, z from 0), a front view with the views above and to the right of it.</summary>
    private static void BoxAndViews(CadSession s)
    {
        Ok(s, "feature.box", A(("length", "60 mm"), ("width", "40 mm"), ("height", "30 mm")));
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 120]")));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "top"), ("name", "Above")));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "right"), ("name", "Beside")));
    }

    [Test]
    public static void EverySideAsTheFrontCarriesTheViewsProjectedFromIt()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        BoxAndViews(s);
        foreach (var side in DrawingView.Sides)
            foreach (int turn in new[] { 0, 90, 180, 270 })
            {
                Ok(s, "drawing.edit_view", A(("view", "Front"), ("orientation", side), ("turn", turn.ToString())));
                var f = Frame(s, "Front");
                Same(ViewFrame.Standard(side)!.Value.Toward, f.Toward, $"{side} {turn}: the side shown");
                // Third angle: the view above looks down on what is at the top of this picture, the one beside it at what
                // is at its right.
                Same(f.Up, Frame(s, "Above").Toward, $"{side} {turn}: the view above");
                Same(f.Right, Frame(s, "Beside").Toward, $"{side} {turn}: the view beside");
            }
        // The right side as the front: the view above still looks down from the top, the one beside from the back.
        Ok(s, "drawing.edit_view", A(("view", "Front"), ("orientation", "right"), ("turn", "0")));
        Same(Vec3d.UnitZ, Frame(s, "Above").Toward, "right as front: above is the top");
        Same(Vec3d.UnitY, Frame(s, "Beside").Toward, "right as front: beside is the back");
    }

    [Test]
    public static void AQuarterTurnTurnsThePictureAndItsDimensions()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        BoxAndViews(s);
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "horizontal"), ("model_points", "[[-30, -20, 0], [30, -20, 0]]")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "vertical"), ("model_points", "[[30, -20, 0], [30, -20, 30]]")));
        var dims = s.Doc.Drawing.Sheets[0].Dimensions;
        var (width, height) = (dims[0].Id, dims[1].Id);
        DimResult R(string id) { SheetComposer.Compose(s, s.Doc.Drawing.Sheets[0], wait: true, out var l); return l.Dimensions[id]; }

        Ok(s, "drawing.edit_view", A(("view", "Front"), ("turn", "+90")));
        var f = Frame(s, "Front");
        Same(-Vec3d.UnitZ, f.Right, "turned 90: down the part is across the sheet");
        Same(Vec3d.UnitX, f.Up, "turned 90: the length goes up the sheet");
        Assert.Equal(DimensionKind.Vertical, dims[0].Kind);
        Assert.Equal(DimensionKind.Horizontal, dims[1].Kind);
        Assert.Near(60, R(width).Value, 1e-6); Assert.Near(30, R(height).Value, 1e-6);
        Assert.False(R(width).Dangling || R(height).Dangling, "both still measure");

        Ok(s, "drawing.edit_view", A(("view", "Front"), ("turn", "+90")));
        Assert.Equal(180, s.Doc.Drawing.Sheets[0].Views[0].Turn);
        Assert.Equal(DimensionKind.Horizontal, dims[0].Kind);
        Assert.Near(60, R(width).Value, 1e-6);
        Ok(s, "drawing.edit_view", A(("view", "Front"), ("turn", "-90")));
        Assert.Equal(90, s.Doc.Drawing.Sheets[0].Views[0].Turn);
        Assert.Equal(OpStatus.Cancelled, s.Call("drawing.edit_view", A(("view", "Front"), ("turn", "45"))));
        Assert.Equal(OpStatus.Cancelled, s.Call("drawing.edit_view", A(("view", "Above"), ("turn", "90"))));

        // Saved and opened: the turn and what the dimensions measure are kept.
        var back = TarazedCad.Core.Serialization.Json.Deserialize<TarazedCad.Core.Data.Document>(TarazedCad.Core.Serialization.Json.Serialize(s.Doc));
        Assert.Equal(90, back.Drawing.Sheets[0].Views[0].Turn);
        Same(dims[0].Along, back.Drawing.Sheets[0].Dimensions[0].Along, "kept");
    }

    [Test]
    public static void AnotherSideKeepsWhatStillLiesAcrossTheSheetAndLosesTheRest()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        BoxAndViews(s);
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "horizontal"), ("model_points", "[[-30, -20, 0], [30, -20, 0]]")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "vertical"), ("model_points", "[[30, -20, 0], [30, -20, 30]]")));
        var dims = s.Doc.Drawing.Sheets[0].Dimensions;
        SheetLayout L() { SheetComposer.Compose(s, s.Doc.Drawing.Sheets[0], wait: true, out var l); return l; }

        // The right side as the front: the length now points into the paper (lost), the height still goes up the sheet.
        Ok(s, "drawing.edit_view", A(("view", "Front"), ("orientation", "right")));
        var l = L();
        Assert.True(l.Dimensions[dims[0].Id].Dangling, "the length cannot be measured looking along it");
        Assert.True(l.Problems.Any(p => p.Contains(dims[0].Id) && p.Contains("another side")), string.Join("; ", l.Problems));
        Assert.False(l.Dimensions[dims[1].Id].Dangling);
        Assert.Near(30, l.Dimensions[dims[1].Id].Value, 1e-6);
        // Back to the front: both measure again.
        Ok(s, "drawing.edit_view", A(("view", "Front"), ("orientation", "front")));
        l = L();
        Assert.False(l.Dimensions[dims[0].Id].Dangling || l.Dimensions[dims[1].Id].Dangling, string.Join("; ", l.Problems));
        Assert.Near(60, l.Dimensions[dims[0].Id].Value, 1e-6);
        Assert.Near(30, l.Dimensions[dims[1].Id].Value, 1e-6);
    }

    [Test]
    public static void AFlatFaceClickedBecomesTheFront() => Kernels.ForEach((s, kernel) =>
    {
        Ok(s, "feature.box", A(("length", "60 mm"), ("width", "40 mm"), ("height", "30 mm")));
        Ok(s, "drawing.base_view", A(("orientation", "iso"), ("scale", "1:1"), ("position", "[150, 120]")));
        var d = s.Doc.Drawing; var sheet = d.Sheets[0]; var v = sheet.Views[0];
        var pv = DrawingEngine.For(s).Place(d, sheet, wait: true)[v.Id];
        Vec2d At(Vec3d model) => pv.ToSheet(pv.Frame.Project(model));
        // The middle of the top face, and of the right face, as the iso view shows them.
        Ok(s, "drawing.edit_view", A(("view", v.Id), ("front_face", At(new Vec3d(0, 0, 30)))));
        Assert.Equal("top", v.Orientation);
        Assert.Equal(0, v.Turn);
        Ok(s, "drawing.edit_view", A(("view", v.Id), ("orientation", "iso")));
        Ok(s, "drawing.edit_view", A(("view", v.Id), ("front_face", At(new Vec3d(30, 0, 15)))));
        Assert.Equal("right", v.Orientation);
        // Off the part, or a curved face: said, and nothing changes.
        Assert.Equal(OpStatus.Cancelled, s.Call("drawing.edit_view", A(("view", v.Id), ("front_face", new Vec2d(5, 5)))));
        Assert.Equal("right", v.Orientation);
        Ok(s, "feature.cylinder", A(("diameter", "20 mm"), ("height", "30 mm"), ("center_x", "80 mm")));
        Ok(s, "drawing.edit_view", A(("view", v.Id), ("orientation", "front")));
        pv = DrawingEngine.For(s).Place(d, sheet, wait: true)[v.Id];
        Assert.Equal(OpStatus.Cancelled, s.Call("drawing.edit_view", A(("view", v.Id), ("front_face", pv.ToSheet(pv.Frame.Project(new Vec3d(80, -10, 15)))))));
        Assert.True(s.Journal.Entries.Any(j => j.Operator == "report" && j.Message?.Contains("curved") == true), "the reason is said");
        Assert.Equal("front", v.Orientation);
    });
}
