using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using TarazedCad.Core.Drawings;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Drafting;
using TarazedCad.Dxf;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Engineering drawings end to end on every kernel: hidden lines, projected views, sections, dimensions, associativity,
/// PDF/DXF output and persistence.
/// </summary>
public static class DrawingTests
{
    private static Dictionary<string, object?> A(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);
    private static void Ok(CadSession s, string op, Dictionary<string, object?>? args = null) => Kernels.Ok(s.Call(op, args), s);

    private static string Temp(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad-drawing-tests");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    private static void Box(CadSession s, string l = "60 mm", string w = "40 mm", string h = "30 mm") =>
        Ok(s, "feature.box", A(("length", l), ("width", w), ("height", h)));

    /// <summary>60 × 40 × 30 box (X × Y × Z, centred in XY, z from 0) with a Ø10 hole along Y at z = 15.</summary>
    private static void BoxWithHole(CadSession s)
    {
        Box(s);
        Ok(s, "feature.construction_plane", A(("mode", "Offset"), ("reference", "XZ"), ("distance", "-30 mm"), ("name", "Hole Plane")));
        Ok(s, "select.item", A(("kind", "ConstructionPlane"), ("key", "Hole Plane")));
        Ok(s, "feature.cylinder", A(("center_y", "15 mm"), ("diameter", "10 mm"), ("height", "60 mm"), ("operation", "Cut"), ("name", "Hole")));
        Assert.True(s.Doc.Features.All(f => f.Health != TarazedCad.Core.Features.FeatureHealth.Error), string.Join("; ", s.Doc.Features.Select(f => f.HealthMessage)));
    }

    private static PlacedView Placed(CadSession s, string view)
    {
        var (sheet, v) = s.Doc.Drawing.FindView(view) ?? throw new AssertionException($"no view {view}");
        return DrawingEngine.For(s).Place(s.Doc.Drawing, sheet)[v.Id];
    }

    private static HlrResult Hlr(CadSession s, string view) => Placed(s, view).Geometry?.Hlr ?? throw new AssertionException($"{view} has no geometry");

    private static SheetLayout Compose(CadSession s, out SheetGraphics g, string sheet = "")
    {
        var sh = string.IsNullOrEmpty(sheet) ? s.Doc.Drawing.Sheets[0] : s.Doc.Drawing.FindSheet(sheet)!;
        g = SheetComposer.Compose(s, sh, wait: true, out var layout);
        return layout;
    }

    private static string Describe(HlrResult r) => string.Join("\n", r.Curves.Select(c => $"{(c.Visible ? "V" : "H")} {c.Kind} b{c.Body} e{c.Edge} f{c.Face} {c.Curve}"));

    // ------------------------------------------------------------------ hidden lines

    [Test]
    public static void BoxFrontViewIsARectangleOnBothKernels() => Kernels.ForEach((s, kernel) =>
    {
        Box(s);
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("hidden_lines", true), ("position", "[150, 140]")));
        var r = Hlr(s, "Front");
        Assert.Equal(0, r.Curves.Count(c => !c.Visible), Describe(r));
        var vis = r.Curves.Where(c => c.Visible).ToList();
        Assert.Equal(4, vis.Count, Describe(r));
        Assert.True(vis.All(c => c.Curve is LineSeg2d), Describe(r));
        Assert.Near(2 * 60 + 2 * 30, vis.Sum(c => CurveUtil.Length(c.Curve)), 1e-4);
        Assert.Near(60, r.Bounds.Max.X - r.Bounds.Min.X, 1e-6);
        Assert.Near(30, r.Bounds.Max.Y - r.Bounds.Min.Y, 1e-6);
    });

    [Test]
    public static void ThroughHoleIsACircleInFrontAndHiddenInTheSideView() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("hidden_lines", true), ("position", "[120, 160]")));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "right"), ("hidden_lines", true)));
        var front = Hlr(s, "Front");
        var circles = front.Curves.Where(c => c.Visible && c.Curve is CircleSeg2d).Select(c => (CircleSeg2d)c.Curve).ToList();
        Assert.Equal(1, circles.Count, Describe(front));
        Assert.Near(5, circles[0].Radius, 1e-9);
        Assert.True(circles[0].Center.ApproxEquals(new Vec2d(0, 15), 1e-6), circles[0].Center.ToString());
        Assert.Equal(0, front.Curves.Count(c => !c.Visible), "the back rim lies under the front rim:\n" + Describe(front));
        Assert.True(front.Circles.Any(c => c.Drawn && c.Center.ApproxEquals(new Vec2d(0, 15), 1e-6)), "centre mark candidate");
        // The composed sheet carries a centre mark in the front view.
        Compose(s, out var g);
        var frontId = s.Doc.Drawing.FindView("Front")!.Value.View.Id;
        Assert.True(g.Items.OfType<SheetCurve>().Count(i => i.Class == LineClass.CenterMark && i.Tag == "view:" + frontId) >= 4);

        var right = Hlr(s, "Right");
        var hidden = right.Curves.Where(c => !c.Visible).ToList();
        Assert.True(hidden.Count >= 2, Describe(right));
        Assert.True(hidden.All(h => h.Curve is LineSeg2d l && Math.Abs(l.A.Y - l.B.Y) < 1e-6), "bore silhouettes run along the hole:\n" + Describe(right));
        Assert.Near(80, hidden.Sum(h => CurveUtil.Length(h.Curve)), 0.05, Describe(right));
        var ys = hidden.Select(h => ((LineSeg2d)h.Curve).A.Y).Distinct().OrderBy(y => y).ToList();
        Assert.Near(10, ys.First(), 1e-6); Assert.Near(20, ys.Last(), 1e-6);
        Assert.True(right.Axes.Any(a => a.Drawn && Math.Abs(a.Start.Y - 15) < 1e-6), "centre line along the hole axis");
        // Without hidden lines the side view shows only the outline.
        Ok(s, "drawing.edit_view", A(("view", "Right"), ("hidden_lines", false)));
        var right2 = Hlr(s, "Right");
        Assert.Equal(0, right2.Curves.Count(c => !c.Visible));
        Assert.False(right2.Axes.Any(a => a.Drawn), "no centre line for a hidden hole");
    });

    [Test]
    public static void CylinderSideViewHasSilhouetteLines() => Kernels.ForEach((s, kernel) =>
    {
        Ok(s, "feature.cylinder", A(("diameter", "20 mm"), ("height", "30 mm")));
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 140]")));
        var r = Hlr(s, "Front");
        var sil = r.Curves.Where(c => c.Visible && c.Kind == HlrLineKind.Silhouette).ToList();
        Assert.Equal(2, sil.Count, Describe(r));
        foreach (var c in sil)
        {
            var l = (LineSeg2d)c.Curve;
            Assert.Near(10, Math.Abs(l.A.X), 1e-6, $"silhouette on the exact radius ({kernel})");
            Assert.Near(30, l.Length, 1e-3);
        }
        Assert.Equal(1, r.Axes.Count(a => a.Drawn));
        Assert.Near(20, r.Bounds.Max.X - r.Bounds.Min.X, 1e-6);
    });

    // ------------------------------------------------------------------ views

    [Test]
    public static void ProjectedViewsAreAlignedWithTheirParent() => Kernels.ForEach((s, kernel) =>
    {
        Box(s);
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[120, 110]")));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "right")));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "top")));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "top-right")));
        var front = Placed(s, "Front"); var right = Placed(s, "Right"); var top = Placed(s, "Top"); var iso = Placed(s, "Isometric");
        Assert.True(right.Frame.ApproxEquals(ViewFrame.Standard("right")!.Value), "third angle: right view to the right");
        Assert.True(top.Frame.ApproxEquals(ViewFrame.Standard("top")!.Value));
        Assert.True(iso.Frame.Toward.ApproxEquals(new Vec3d(1, -1, 1).Normalized(), 1e-9));
        var corner = new Vec3d(30, -20, 30);
        Assert.Near(front.ToSheet(front.Frame.Project(corner)).Y, right.ToSheet(right.Frame.Project(corner)).Y, 1e-9, "front/right share heights");
        Assert.Near(front.ToSheet(front.Frame.Project(corner)).X, top.ToSheet(top.Frame.Project(corner)).X, 1e-9, "front/top share widths");
        Assert.True(right.SheetBounds.Min.X > front.SheetBounds.Max.X + 10, "right view is spaced from the front view");
        Assert.True(top.SheetBounds.Min.Y > front.SheetBounds.Max.Y + 10);
        // Moving the base view drags aligned children along.
        Ok(s, "drawing.move", A(("item", "Front"), ("position", "[100, 120]")));
        var right2 = Placed(s, "Right"); var top2 = Placed(s, "Top");
        Assert.Near(120, right2.Position.Y, 1e-9);
        Assert.Near(100, top2.Position.X, 1e-9);
        // First angle puts the right-side view on the left.
        Ok(s, "drawing.settings", A(("projection", "First")));
        Assert.True(Placed(s, "Right").Frame.ApproxEquals(ViewFrame.Standard("left")!.Value));
    });

    [Test]
    public static void SectionOfATubeHatchesTheAnnulus() => Kernels.ForEach((s, kernel) =>
    {
        Ok(s, "feature.cylinder", A(("diameter", "40 mm"), ("height", "50 mm"), ("name", "Tube")));
        Ok(s, "feature.construction_plane", A(("mode", "Offset"), ("reference", "XY"), ("distance", "-5 mm"), ("name", "Below")));
        Ok(s, "select.item", A(("kind", "ConstructionPlane"), ("key", "Below")));
        Ok(s, "feature.cylinder", A(("diameter", "30 mm"), ("height", "60 mm"), ("operation", "Cut"), ("name", "Bore")));
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[120, 180]")));
        Ok(s, "drawing.section_view", A(("parent", "Front"), ("point", "[0, 0, 25]"), ("orientation", "horizontal"), ("side", "bottom")));
        var sec = Placed(s, "Section A-A");
        Assert.Equal("A", sec.View.Label);
        var r = sec.Geometry!.Hlr;
        Assert.Equal(1, r.Sections.Count, Describe(r));
        double area = r.Sections[0].EvenOddArea();
        Assert.RelNear(Math.PI * (20 * 20 - 15 * 15), area, 0.01, $"annulus area ({kernel})");
        Assert.True(Math.Abs(Vec3d.Dot(sec.Frame.Toward, Vec3d.UnitZ)) > 1 - 1e-9, "looks along the tube axis");
        Assert.Near(sec.Position.X, Placed(s, "Front").Position.X, 1e-9, "aligned below the front view");
        Compose(s, out var g);
        var hatch = g.Items.OfType<SheetHatch>().Where(h => h.Tag == "view:" + sec.View.Id).ToList();
        Assert.Equal(1, hatch.Count);
        Assert.True(Hatching.Lines(hatch[0].Loops, hatch[0].AngleDeg, hatch[0].Spacing).Count > 10);
        // Cutting-plane line with arrows and labels on the front view; SECTION A-A under the view.
        Assert.True(g.Items.OfType<SheetCurve>().Any(c => c.Class == LineClass.CuttingPlane));
        Assert.True(g.Items.OfType<SheetText>().Any(t => t.Text == "SECTION A-A"));
    });

    [Test]
    public static void DetailViewMagnifiesAndClipsItsParent() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[120, 160]")));
        Ok(s, "drawing.detail_view", A(("parent", "Front"), ("point", "[0, -20, 15]"), ("radius", 8), ("scale", "4:1"), ("position", "[300, 160]")));
        var det = Placed(s, "Detail A");
        Assert.Near(4, det.Scale, 1e-12);
        Compose(s, out var g);
        var curves = g.Items.OfType<SheetCurve>().Where(c => c.Tag == "view:" + det.View.Id && c.Class == LineClass.Visible).ToList();
        // The Ø10 hole at 4:1 is a Ø40 circle, entirely inside the Ø64 detail circle centred on it.
        Assert.True(curves.Any(c => c.Curve is CircleSeg2d ci && Math.Abs(ci.Radius - 20) < 1e-9), string.Join("; ", curves.Select(c => c.Curve)));
        foreach (var c in curves)
            foreach (var (_, p) in CurveUtil.Sample(c.Curve, 0.01))
                Assert.True(Vec2d.Distance(p, new Vec2d(300, 160)) <= 32 + 1e-6, $"clipped to the detail circle: {c.Curve}");
        Assert.True(g.Items.OfType<SheetText>().Any(t => t.Text == "DETAIL A") && g.Items.OfType<SheetText>().Any(t => t.Text == "SCALE 4:1"));
    });

    // ------------------------------------------------------------------ dimensions

    [Test]
    public static void DimensionValuesComeFromTheGeometry() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.auto_dimension", A(("view", "Front")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "diameter"), ("model_points", "[[0, -20, 15]]")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "angle"), ("model_points", "[[0, -20, 0], [-30, -20, 12]]")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "vertical"), ("model_points", "[[0, -20, 15], [-30, -20, 0]]"), ("tolerance", "Symmetric"), ("upper", 0.05), ("precision", 2)));
        Ok(s, "drawing.hole_callout", A(("view", "Front"), ("model_point", "[0, -20, 15]")));
        var layout = Compose(s, out var g);
        var dims = s.Doc.Drawing.Sheets[0].Dimensions;
        double V(DimensionKind k, int nth = 0) => layout.Dimensions[dims.Where(d => d.Kind == k).ElementAt(nth).Id].Value;
        Assert.Near(60, V(DimensionKind.Horizontal), 1e-6);
        Assert.Near(30, V(DimensionKind.Vertical), 1e-6);
        Assert.Near(10, V(DimensionKind.Diameter), 1e-9);
        Assert.Near(Math.PI / 2, V(DimensionKind.Angle), 1e-9);
        Assert.Near(15, V(DimensionKind.Vertical, 1), 1e-6);
        Assert.False(layout.Dimensions.Values.Any(d => d.Dangling), string.Join("; ", layout.Problems));
        var texts = g.Items.OfType<SheetText>().Select(t => t.Text).ToList();
        Assert.True(texts.Contains("60.0") && texts.Contains("30.0") && texts.Contains("Ø10.0") && texts.Contains("90°"), string.Join(" | ", texts));
        Assert.True(texts.Contains("15.00 ±0.05"), string.Join(" | ", texts));
        Assert.Equal("Ø10.0", layout.Dimensions[dims.Single(d => d.Kind == DimensionKind.HoleCallout).Id].Text);
        // Arrowheads are filled triangles on the DIM class.
        Assert.True(g.Items.OfType<SheetFill>().Count(f => f.Class == LineClass.Dimension) >= 8);
    });

    [Test]
    public static void HoleCalloutsComeFromTheHoleFeature() => Kernels.ForEach((s, kernel) =>
    {
        Box(s);
        Ok(s, "sketch.create", A(("plane", "XY")));
        Ok(s, "sketch.point", A(("x", 15.0), ("y", 10.0)));
        Ok(s, "sketch.point", A(("x", -15.0), ("y", 10.0)));
        Ok(s, "sketch.finish");
        var sk = s.Doc.Features.Last().Name;
        Ok(s, "feature.hole", A(("point_sketch", sk), ("diameter", "4.5 mm"), ("extent", "ThroughAll"), ("flip", true), ("type", "Counterbore"), ("counterbore_diameter", "8 mm"), ("counterbore_depth", "3 mm")));
        Ok(s, "drawing.base_view", A(("orientation", "top"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.hole_callout", A(("view", "Top"), ("model_point", "[15, 10, 30]")));
        var layout = Compose(s, out _);
        var text = layout.Dimensions.Values.Single().Text;
        Assert.Equal($"2X Ø4.5 THRU\n{DraftFont.Counterbore} Ø8.0 {DraftFont.Depth}3.0", text);
    });

    [Test]
    public static void TappedHolesGetThreadCallouts() => Kernels.ForEach((s, kernel) =>
    {
        Box(s);
        Ok(s, "sketch.create", A(("plane", "XY")));
        Ok(s, "sketch.point", A(("x", 15.0), ("y", 10.0)));
        Ok(s, "sketch.point", A(("x", -15.0), ("y", 10.0)));
        Ok(s, "sketch.finish");
        var sk = s.Doc.Features.Last().Name;
        Ok(s, "feature.hole", A(("point_sketch", sk), ("flip", true), ("depth", "8 mm"), ("tap", "Tapped"), ("tap_size", "M3x0.5")));
        Ok(s, "drawing.base_view", A(("orientation", "top"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.hole_callout", A(("view", "Top"), ("model_point", "[15, 10, 30]")));
        var text = Compose(s, out _).Dimensions.Values.Single().Text;
        Assert.True(text.StartsWith("2X M3x0.5 - 6H ") && text.EndsWith("8.0"), $"{kernel}: thread callout, got '{text}'");
    });

    [Test]
    public static void DimensionsFollowModelEditsAndFlagLostReferences() => Kernels.ForEach((s, kernel) =>
    {
        Ok(s, "param.add", A(("name", "L"), ("expression", "60 mm"), ("unit", "Length")));
        Box(s, l: "L");
        Ok(s, "feature.construction_plane", A(("mode", "Offset"), ("reference", "XZ"), ("distance", "-30 mm"), ("name", "Hole Plane")));
        Ok(s, "select.item", A(("kind", "ConstructionPlane"), ("key", "Hole Plane")));
        Ok(s, "feature.cylinder", A(("center_y", "15 mm"), ("diameter", "10 mm"), ("height", "60 mm"), ("operation", "Cut"), ("name", "Hole")));
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.auto_dimension", A(("view", "Front")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "diameter"), ("model_points", "[[0, -20, 15]]")));
        var dims = s.Doc.Drawing.Sheets[0].Dimensions;
        var width = dims.First(d => d.Kind == DimensionKind.Horizontal).Id;
        var dia = dims.First(d => d.Kind == DimensionKind.Diameter).Id;
        var key1 = Placed(s, "Front").Geometry!.Key;
        Assert.Near(60, Compose(s, out _).Dimensions[width].Value, 1e-6);

        Ok(s, "param.set", A(("name", "L"), ("expression", "84 mm")));
        var pv = Placed(s, "Front");
        Assert.NotEqual(key1, pv.Geometry!.Key);
        Assert.Near(84, pv.Geometry.Hlr.Bounds.Max.X - pv.Geometry.Hlr.Bounds.Min.X, 1e-6, "view regenerated");
        var layout = Compose(s, out _);
        Assert.Near(84, layout.Dimensions[width].Value, 1e-6, "associative width");
        Assert.Near(10, layout.Dimensions[dia].Value, 1e-9);

        // Removing the hole leaves its dimension without a reference: flagged, still drawn at the old place.
        var hole = s.Doc.Features.First(f => f.Name == "Hole");
        Ok(s, "timeline.suppress", A(("feature", hole.Id), ("suppress", true)));
        layout = Compose(s, out var lost);
        Assert.True(layout.Dimensions[dia].Dangling);
        Assert.True(layout.Problems.Any(p => p.Contains(dia)), string.Join("; ", layout.Problems));
        // It keeps the value it had (Ø10, not a made-up Ø2) and says on the sheet that it is stale.
        Assert.Near(10, layout.Dimensions[dia].Value, 1e-9);
        Assert.True(layout.Dimensions[dia].Text.Contains("10"), layout.Dimensions[dia].Text);
        Assert.True(lost.Items.OfType<SheetText>().Any(t => t.Tag == "dim:" + dia && t.Text == "LOST REF"));
        Assert.False(layout.Dimensions[width].Dangling);
        Ok(s, "timeline.suppress", A(("feature", hole.Id), ("suppress", false)));
        Assert.False(Compose(s, out _).Dimensions[dia].Dangling, "found again when the hole comes back");
        // Undo/redo reuse the cached view geometry.
        s.UndoStep(); s.RedoStep();
        Assert.Equal(Placed(s, "Front").Geometry!.Key, DrawingEngine.For(s).Place(s.Doc.Drawing, s.Doc.Drawing.Sheets[0])[s.Doc.Drawing.FindView("Front")!.Value.View.Id].Geometry!.Key);
    });

    [Test]
    public static void TolerancesOrdinatesAndNamedViews() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        s.Doc.Views.Add(new TarazedCad.Core.Data.NamedView { Name = "Under", Eye = new Vec3d(0, 0, -100), Target = Vec3d.Zero, Up = Vec3d.UnitY });
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.base_view", A(("orientation", "view:Under"), ("scale", "1:1"), ("position", "[300, 150]"), ("name", "Under")));
        Assert.True(Placed(s, "Under").Frame.Toward.ApproxEquals(-Vec3d.UnitZ, 1e-12), "named view orientation");
        var hole = "[[0, -20, 15]]";
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "diameter"), ("model_points", hole), ("tolerance", "Deviation"), ("upper", 0.1), ("lower", 0.05)));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "diameter"), ("model_points", hole), ("tolerance", "Limits"), ("upper", 0.1), ("lower", 0.1)));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "diameter"), ("model_points", hole), ("tolerance", "Basic")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "diameter"), ("model_points", hole), ("tolerance", "Reference")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "ordinate_x"), ("model_points", "[[-30, -20, 0], [0, -20, 15]]")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "ordinate_y"), ("model_points", "[[-30, -20, 0], [0, -20, 15]]")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "radius"), ("model_points", hole), ("prefix", "2X ")));
        var layout = Compose(s, out var g);
        var dims = s.Doc.Drawing.Sheets[0].Dimensions;
        string T(int i) => layout.Dimensions[dims[i].Id].Text;
        Assert.Equal("Ø10.0 +0.1 -0.05", T(0));
        Assert.Equal("Ø10.1 Ø9.9", T(1));
        Assert.Equal("Ø10.0", T(2));
        Assert.Equal("(Ø10.0)", T(3));
        Assert.Near(30, layout.Dimensions[dims[4].Id].Value, 1e-6);
        Assert.Near(15, layout.Dimensions[dims[5].Id].Value, 1e-6);
        Assert.Equal("2X R5.0", T(6));
        // The basic dimension is boxed: four extra dimension lines around its text.
        var basicTag = "dim:" + dims[2].Id;
        Assert.True(g.Items.OfType<SheetCurve>().Count(c => c.Tag == basicTag) >= 6);
        // Inches: no leading zero, three decimals.
        Ok(s, "drawing.settings", A(("units", "Inches"), ("decimals", 3)));
        Assert.Equal("Ø.394", Compose(s, out _).Dimensions[dims[2].Id].Text);
    });

    /// <summary>A thread/hole service plugs in with records keyed by body and axis (what a ThreadService adapter returns).</summary>
    [Test]
    public static void CalloutSourcesPlugInByBodyAndAxis() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        s.Doc.Name = "callout-hook-" + kernel;
        var body = s.State.Bodies.Single().Key;
        HoleCallouts.Register(session => session.Doc.Name != "callout-hook-" + kernel ? Array.Empty<HoleCalloutRecord>() : new[]
        {
            new HoleCalloutRecord
            {
                BodyKey = body, AxisOrigin = new Vec3d(0, 50, 15), AxisDirection = new Vec3d(0, -1, 0), MinRadius = 4.5, MaxRadius = 5.5,
                Lines = new[] { "M10x1.5 - 6H THRU" }, Priority = 50, Source = "test threads",
            },
            // Another body: ignored.
            new HoleCalloutRecord { BodyKey = "other", AxisOrigin = new Vec3d(0, 0, 15), AxisDirection = Vec3d.UnitY, Lines = new[] { "WRONG" }, Priority = 99 },
        });
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.hole_callout", A(("view", "Front"), ("model_point", "[0, -20, 15]")));
        Assert.Equal("M10x1.5 - 6H THRU", Compose(s, out _).Dimensions.Values.Single().Text);
    });

    // ------------------------------------------------------------------ output and persistence

    [Test]
    public static void PdfIsValidVectorWithSheetSizedPages() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        Ok(s, "drawing.title_block", A(("title", "Test Block"), ("part_number", "TB-42"), ("material", "AL 6061-T6")));
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[120, 150]"), ("hidden_lines", true)));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "right"), ("hidden_lines", true)));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "diameter"), ("model_points", "[[0, -20, 15]]"), ("tolerance", "Symmetric"), ("upper", 0.1)));
        Ok(s, "drawing.new_sheet", A(("size", "A3"), ("name", "Second")));
        Ok(s, "drawing.base_view", A(("sheet", "Second"), ("orientation", "iso"), ("scale", "1:1"), ("position", "[200, 150]")));
        var path = Temp($"drawing_{kernel}.pdf");
        Ok(s, "drawing.export_pdf", A(("file_path", path)));
        var bytes = File.ReadAllBytes(path);
        var text = Encoding.Latin1.GetString(bytes);
        Assert.True(text.StartsWith("%PDF-1.7") && text.TrimEnd().EndsWith("%%EOF"));
        Assert.Equal(2, Regex.Matches(text, @"/Type /Page ").Count);
        Assert.True(text.Contains("/MediaBox [0 0 1224 792]"), "ANSI B landscape = 17 × 11 in");
        Assert.True(text.Contains("/MediaBox [0 0 1190.5512 841.8898]"), "A3 landscape");
        Assert.True(text.Contains("/BaseFont /Helvetica /Encoding /WinAnsiEncoding"));
        // Cross-reference table points at every object.
        var start = int.Parse(Regex.Match(text, @"startxref\s+(\d+)").Groups[1].Value);
        Assert.True(text.Substring(start).StartsWith("xref"));
        var entries = Regex.Matches(text.Substring(start), @"(\d{10}) 00000 n").Select(m => int.Parse(m.Groups[1].Value)).ToList();
        for (int i = 0; i < entries.Count; i++) Assert.True(text.Substring(entries[i]).StartsWith($"{i + 1} 0 obj"), $"xref entry {i + 1}");
        // Content: millimetre user space, line weights, dashes, selectable text with Ø and ±.
        var content = new StringBuilder();
        foreach (Match m in Regex.Matches(text, @"/Length (\d+) /Filter /FlateDecode >>\nstream\n"))
        {
            int len = int.Parse(m.Groups[1].Value);
            using var z = new ZLibStream(new MemoryStream(bytes, m.Index + m.Length, len), CompressionMode.Decompress);
            using var r = new StreamReader(z, Encoding.Latin1);
            content.Append(r.ReadToEnd());
        }
        var c = content.ToString();
        Assert.True(c.Contains("2.8346 0 0 2.8346 0 0 cm"), "1 unit = 1 mm");
        Assert.True(c.Contains("0.5 w") && c.Contains("0.3 w") && c.Contains("[3 1.5] 0 d"), "visible/hidden weights and dashes");
        Assert.True(c.Contains("(TB-42) Tj") && c.Contains("(TEST BLOCK) Tj"));
        Assert.True(c.Contains("(\\33010.0 \\2610.1) Tj"), "Ø10.0 ±0.1 in WinAnsi octal");
    });

    [Test]
    public static void DxfHasOneLayerPerLineClass() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[120, 160]"), ("hidden_lines", true)));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "right"), ("hidden_lines", true)));
        Ok(s, "drawing.section_view", A(("parent", "Front"), ("point", "[0, 0, 15]"), ("orientation", "horizontal"), ("side", "top")));
        Ok(s, "drawing.auto_dimension", A(("view", "Front")));
        Ok(s, "drawing.new_sheet", A(("size", "A4"), ("name", "Two")));
        Ok(s, "drawing.base_view", A(("sheet", "Two"), ("orientation", "top"), ("scale", "1:1"), ("position", "[120, 120]")));
        var path = Temp($"drawing_{kernel}.dxf");
        foreach (var f in Directory.GetFiles(Path.GetDirectoryName(path)!, $"drawing_{kernel}*.dxf")) File.Delete(f);
        Ok(s, "drawing.export_dxf", A(("file_path", path)));
        Assert.True(File.Exists(path) && File.Exists(Temp($"drawing_{kernel}-Two.dxf")), "one file per sheet");
        var dxf = DxfReader.ReadFile(path);
        foreach (var layer in new[] { "VISIBLE", "HIDDEN", "CENTER", "DIM", "HATCH", "TEXT", "BORDER" })
            Assert.True(dxf.Layers.Any(l => l.Name == layer), $"layer {layer}");
        var raw = File.ReadAllText(path);
        Assert.True(raw.Contains("HATCH") && raw.Contains("ANSI31") && raw.Contains("CIRCLE") && raw.Contains("SOLID"));
        Assert.True(Regex.IsMatch(raw, @"\n\s*8\r?\nHIDDEN\r?\n"), "hidden lines on HIDDEN");
        // Combined mode: both sheets in one model space.
        var combined = Temp($"drawing_{kernel}_all.dxf");
        Ok(s, "drawing.export_dxf", A(("file_path", combined), ("mode", "Combined")));
        var b = DxfReader.ReadFile(combined).Bounds();
        Assert.True(b.Max.X - b.Min.X > 431.8 + 297 - 30, b.ToString());
    });

    [Test]
    public static void DrawingSurvivesSaveAndLoad() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        Ok(s, "drawing.title_block", A(("company", "ACME"), ("revision", "C")));
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "2:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "top")));
        Ok(s, "drawing.section_view", A(("parent", "Front"), ("point", "[0, 0, 15]"), ("orientation", "vertical"), ("side", "right")));
        Ok(s, "drawing.detail_view", A(("parent", "Front"), ("point", "[0, -20, 15]"), ("radius", 10)));
        Ok(s, "drawing.auto_dimension", A(("view", "Front")));
        Ok(s, "drawing.note", A(("text", "DEBURR\nALL EDGES"), ("position", "[40, 200]"), ("leader", "[100, 150]")));
        var before = Compose(s, out _);
        var path = Temp($"drawing_{kernel}.apx");
        s.Save(path);
        using var s2 = new CadSession(Kernels.All().First(k => k.Name == kernel).Create());
        s2.Open(path);
        Assert.Equal(Json.Serialize(s.Doc.Drawing, compact: true), Json.Serialize(s2.Doc.Drawing, compact: true));
        var after = Compose(s2, out _);
        Assert.Equal(before.Dimensions.Count, after.Dimensions.Count);
        foreach (var (id, d) in before.Dimensions) Assert.Near(d.Value, after.Dimensions[id].Value, 1e-9);
        Assert.Equal("C", s2.Doc.Drawing.TitleBlock.Revision);
        Assert.Equal(4, s2.Doc.Drawing.Sheets[0].Views.Count);
    });

    // ------------------------------------------------------------------ a machined box with holes

    /// <summary>
    /// The model of this test: a shelled box on a flange with four bolt holes (a hole feature), three equal bores in
    /// the front wall (cylinder cuts), a finned lid and a turned boss. (Until the samples were replaced it was read
    /// from the samples folder; the test keeps its own copy so that a sample can change without changing the test.)
    /// </summary>
    private const string HousingScript = """
        param L = 120 mm
        param W = 80 mm
        param H = 36 mm
        param wall = 2.5 mm
        param corner = 8 mm
        param bore_d = 6.5 mm
        ops.feature.box(length="L", width="W", height="H", name="Housing")
        ops.select.edges(body="Body1", kind="Z")
        ops.feature.fillet(radius="corner", name="Corner Rounds")
        ops.select.faces(body="Body1", normal="+Z")
        ops.feature.shell(thickness="wall", name="Hollow")
        ops.sketch.create(plane="XY")
        ops.sketch.rectangle(x1=0, y1=0, x2=L/2 + 12, y2=W/2 - 10, centered=True)
        ops.sketch.finish()
        ops.select.item(kind="Profile", key="Sketch1", index=0)
        ops.feature.extrude(distance="4 mm", operation="Join", name="Flange")
        ops.sketch.create(plane="XY")
        ops.sketch.point(x=L/2 + 6, y=W/2 - 18)
        ops.sketch.point(x=L/2 + 6, y=-(W/2 - 18))
        ops.sketch.point(x=-(L/2 + 6), y=W/2 - 18)
        ops.sketch.point(x=-(L/2 + 6), y=-(W/2 - 18))
        ops.sketch.finish()
        ops.feature.hole(point_sketch="Sketch2", diameter="4.5 mm", extent="ThroughAll", flip=True, name="Bolt Holes")
        ops.feature.cylinder(plane="XZ", center_x="-30 mm", center_y="H/2", diameter="bore_d", height="W", operation="Cut", name="Bore 1")
        ops.feature.cylinder(plane="XZ", center_x="0 mm", center_y="H/2", diameter="bore_d", height="W", operation="Cut", name="Bore 2")
        ops.feature.cylinder(plane="XZ", center_x="30 mm", center_y="H/2", diameter="bore_d", height="W", operation="Cut", name="Bore 3")
        ops.feature.construction_plane(mode="Offset", reference="XY", distance="H + 12 mm", name="Lid Plane")
        ops.select.item(kind="ConstructionPlane", key="Lid Plane")
        ops.feature.box(length="L", width="W", height="wall", operation="NewBody", name="Lid")
        ops.select.item(kind="ConstructionPlane", key="Lid Plane")
        ops.feature.box(center_x="-40 mm", length="3 mm", width="W - 16 mm", height="10 mm", operation="NewBody", name="Fin")
        ops.select.item(kind="Body", key="Body3")
        ops.feature.rectangular_pattern(direction1="X", count1="9", spacing1="10 mm", operation="Join", name="Fins")
        ops.select.item(kind="Body", key="Body2")
        ops.select.bodies(feature="Fin", extend=True)
        ops.feature.combine(operation="Union", name="Lid + Fins")
        ops.sketch.create(plane="XZ")
        ops.sketch.line(x1=0, y1=0, x2=6, y2=0)
        ops.sketch.line(x1=6, y1=0, x2=6, y2=4)
        ops.sketch.line(x1=6, y1=4, x2=4, y2=4)
        ops.sketch.line(x1=4, y1=4, x2=4, y2=16)
        ops.sketch.line(x1=4, y1=16, x2=0, y2=16)
        ops.sketch.line(x1=0, y1=16, x2=0, y2=0)
        ops.sketch.finish()
        ops.select.item(kind="Profile", key="Sketch3", index=0)
        ops.feature.revolve(axis="Z", extent="Full", operation="NewBody", name="Boss")
        ops.select.bodies(feature="Boss")
        ops.feature.move(dx="-52 mm", dz="H + 12 mm + wall", name="Place Boss")
        """;

    [Test]
    public static void HousingViewsAreFastAndCalloutsReadTheHoleFeature() => Kernels.ForEach((s, kernel) =>
    {
        var output = new ConsoleInterpreter(s).ExecuteScript(HousingScript);
        Assert.False(output.Contains("Script stopped"), output);
        var housing = s.State.Bodies.First().Key;
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("bodies", $"[\"{housing}\"]"), ("scale", "1:1"), ("position", "[110, 120]"), ("hidden_lines", true)));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "top"), ("hidden_lines", true)));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "right"), ("hidden_lines", true)));
        Ok(s, "drawing.projected_view", A(("parent", "Front"), ("direction", "top-right")));
        var engine = DrawingEngine.For(s);
        var sw = Stopwatch.StartNew();
        var placed = engine.Place(s.Doc.Drawing, s.Doc.Drawing.Sheets[0]);
        var total = sw.Elapsed.TotalMilliseconds;
        foreach (var pv in placed.Values)
        {
            var ms = engine.LastMilliseconds[pv.View.Id];
            Console.WriteLine($"    [{kernel}] {pv.View.Name}: {pv.Geometry!.Hlr.TriangleCount} occluders, {pv.Geometry.Hlr.Curves.Count} curves, HLR {ms:F0} ms");
            Assert.True(ms < 2000, $"{pv.View.Name} took {ms:F0} ms");
        }
        Assert.True(total < 8000, $"four views took {total:F0} ms");
        Ok(s, "drawing.hole_callout", A(("view", "Top"), ("model_point", "[66, 22, 4]")));
        Ok(s, "drawing.hole_callout", A(("view", "Front"), ("model_point", "[0, -40, 18]")));
        var layout = Compose(s, out _);
        var texts = layout.Dimensions.Values.Select(d => d.Text).ToList();
        Assert.True(texts.Contains("4X Ø4.5 THRU"), string.Join(" | ", texts));
        Assert.True(texts.Contains("3X Ø6.5"), string.Join(" | ", texts));
        // Cached: a second placement does no hidden-line work.
        sw.Restart();
        engine.Place(s.Doc.Drawing, s.Doc.Drawing.Sheets[0]);
        Assert.True(sw.Elapsed.TotalMilliseconds < 500, $"cached placement took {sw.Elapsed.TotalMilliseconds:F0} ms");
    });
}
