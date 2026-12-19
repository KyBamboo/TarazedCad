using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using TarazedCad.Core.Drawings;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Drafting;
using TarazedCad.Dxf;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Drawings for machining: offset, half and broken-out sections (cut geometry, hatching, outlines, cutting-plane lines),
/// GD&amp;T feature control frames and datum feature symbols (layout, attachment, associativity, undo, PDF/DXF), basic
/// dimensions, and title blocks filled from the active configuration (per-configuration export).
/// </summary>
public static class DrawingGdtTests
{
    private static Dictionary<string, object?> A(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);
    private static void Ok(CadSession s, string op, Dictionary<string, object?>? args = null) => Kernels.Ok(s.Call(op, args), s);

    private static string Temp(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad-gdt-tests");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    private static PlacedView Placed(CadSession s, string view)
    {
        var (sheet, v) = s.Doc.Drawing.FindView(view) ?? throw new AssertionException($"no view {view}");
        return DrawingEngine.For(s).Place(s.Doc.Drawing, sheet)[v.Id];
    }

    private static SheetLayout Compose(CadSession s, out SheetGraphics g, int sheet = 0)
    {
        g = SheetComposer.Compose(s, s.Doc.Drawing.Sheets[sheet], wait: true, out var layout);
        return layout;
    }

    private static string Describe(HlrResult r) => string.Join("\n", r.Curves.Select(c => $"{(c.Visible ? "V" : "H")} {c.Kind} b{c.Body} {c.Curve}"));

    /// <summary>80 × 40 × 20 plate (z 0…20, centred in XY) with through holes along Z: Ø8 at (−20, −8) and Ø6 at (20, 8).</summary>
    private static void PlateWithTwoHoles(CadSession s)
    {
        Ok(s, "feature.box", A(("length", "80 mm"), ("width", "40 mm"), ("height", "20 mm"), ("name", "Plate")));
        Ok(s, "feature.construction_plane", A(("mode", "Offset"), ("reference", "XY"), ("distance", "-5 mm"), ("name", "Under")));
        Ok(s, "select.item", A(("kind", "ConstructionPlane"), ("key", "Under")));
        Ok(s, "feature.cylinder", A(("center_x", "-20 mm"), ("center_y", "-8 mm"), ("diameter", "8 mm"), ("height", "30 mm"), ("operation", "Cut"), ("name", "H1")));
        Ok(s, "select.item", A(("kind", "ConstructionPlane"), ("key", "Under")));
        Ok(s, "feature.cylinder", A(("center_x", "20 mm"), ("center_y", "8 mm"), ("diameter", "6 mm"), ("height", "30 mm"), ("operation", "Cut"), ("name", "H2")));
        Assert.True(s.Doc.Features.All(f => f.Health != TarazedCad.Core.Features.FeatureHealth.Error), string.Join("; ", s.Doc.Features.Select(f => f.HealthMessage)));
    }

    /// <summary>60 × 40 × 30 box with a Ø10 hole along Y at z = 15.</summary>
    private static void BoxWithHole(CadSession s, string height = "30 mm")
    {
        Ok(s, "feature.box", A(("length", "60 mm"), ("width", "40 mm"), ("height", height)));
        Ok(s, "feature.construction_plane", A(("mode", "Offset"), ("reference", "XZ"), ("distance", "-30 mm"), ("name", "Hole Plane")));
        Ok(s, "select.item", A(("kind", "ConstructionPlane"), ("key", "Hole Plane")));
        Ok(s, "feature.cylinder", A(("center_y", "15 mm"), ("diameter", "10 mm"), ("height", "60 mm"), ("operation", "Cut"), ("name", "Hole")));
    }

    private static double Area(HlrResult r) => r.Sections.Sum(x => x.EvenOddArea());

    /// <summary>Total length of visible vertical line pieces at view x (lines and polyline segments).</summary>
    private static double Vertical(HlrResult r, double x, bool visible = true)
    {
        double total = 0;
        foreach (var c in r.Curves.Where(c => c.Visible == visible))
        {
            var pts = c.Curve is LineSeg2d l ? new List<Vec2d> { l.A, l.B } : c.Curve is PolylineSeg2d p ? p.Polyline(0.01) : new List<Vec2d>();
            for (int i = 1; i < pts.Count; i++)
                if (Math.Abs(pts[i].X - x) < 1e-3 && Math.Abs(pts[i - 1].X - x) < 1e-3) total += Math.Abs(pts[i].Y - pts[i - 1].Y);
        }
        return total;
    }

    // ------------------------------------------------------------------ offset sections

    [Test]
    public static void OffsetSectionStepsThroughBothHoles() => Kernels.ForEach((s, kernel) =>
    {
        PlateWithTwoHoles(s);
        Ok(s, "drawing.base_view", A(("orientation", "top"), ("scale", "1:1"), ("position", "[130, 190]")));
        Ok(s, "drawing.section_view", A(("parent", "Top"), ("type", "Offset"), ("model_points", "[[-20, -8, 10], [20, 8, 10]]"), ("side", "bottom")));
        var sec = Placed(s, "Section A-A");
        Assert.Equal(SectionType.Offset, sec.View.SectionType);
        // The stepped line: cut at y = −8 for x < 0, jog at x = 0, cut at y = 8 for x > 0.
        var path = sec.View.CutPath;
        Assert.Equal(4, path.Count, string.Join(" ", path));
        Assert.True(path[0].ApproxEquals(new Vec2d(-20, -8), 1e-9) && path[1].ApproxEquals(new Vec2d(0, -8), 1e-9) && path[2].ApproxEquals(new Vec2d(0, 8), 1e-9) && path[3].ApproxEquals(new Vec2d(20, 8), 1e-9), string.Join(" ", path));
        Assert.True(sec.Frame.ApproxEquals(ViewFrame.Standard("front")!.Value), "seen from the front (placed below the top view)");
        var r = sec.Geometry!.Hlr;
        // Cut faces: 80 × 20 minus the Ø8 and Ø6 holes, each cut through its centre.
        double tol = kernel == "mesh" ? 0.01 : 1e-4;
        Assert.RelNear(80 * 20 - 8 * 20 - 6 * 20, Area(r), tol, $"offset cut area ({kernel})");
        // A full section through the first hole only would lose the second hole.
        Assert.True(r.Sections.Sum(x => x.Loops.Count) >= 3, "two steps, each with its own loop");
        // The change of plane inside material is not drawn.
        Assert.Near(0, Vertical(r, 0), 1e-6, "no outline at the jog");
        // Both holes show as gaps in the cut face outline: vertical section edges at x = −24, −16, 17, 23.
        foreach (var x in new[] { -24.0, -16.0, 17.0, 23.0 })
            Assert.Near(20, Vertical(r, x), 0.05, $"hole wall at x = {x}:\n{Describe(r)}");
        // Cutting-plane line: three thick phantom segments, solid corners, arrows and letters at both ends.
        Compose(s, out var g);
        var marker = "view:" + sec.View.Id + ":marker";
        Assert.Equal(3, g.Items.OfType<SheetCurve>().Count(c => c.Tag == marker && c.Class == LineClass.CuttingPlane));
        Assert.True(g.Items.OfType<SheetCurve>().Count(c => c.Tag == marker && c.Class == LineClass.Visible) >= 2 + 4, "end stubs and corner legs");
        Assert.Equal(2, g.Items.OfType<SheetFill>().Count(f => f.Tag == marker));
        Assert.Equal(2, g.Items.OfType<SheetText>().Count(t => t.Tag == marker && t.Text == "A"));
        Assert.True(g.Items.OfType<SheetText>().Any(t => t.Text == "SECTION A-A"));
        Assert.True(g.Items.OfType<SheetHatch>().Any(h => h.Tag == "view:" + sec.View.Id));
    });

    // ------------------------------------------------------------------ half sections

    [Test]
    public static void HalfSectionOfATubeCutsOneHalfWithACentreLine() => Kernels.ForEach((s, kernel) =>
    {
        Ok(s, "feature.cylinder", A(("diameter", "40 mm"), ("height", "50 mm"), ("name", "Tube")));
        Ok(s, "feature.construction_plane", A(("mode", "Offset"), ("reference", "XY"), ("distance", "-5 mm"), ("name", "Below")));
        Ok(s, "select.item", A(("kind", "ConstructionPlane"), ("key", "Below")));
        Ok(s, "feature.cylinder", A(("diameter", "30 mm"), ("height", "60 mm"), ("operation", "Cut"), ("name", "Bore")));
        Ok(s, "drawing.base_view", A(("orientation", "top"), ("scale", "1:1"), ("position", "[120, 190]")));
        Ok(s, "drawing.section_view", A(("parent", "Top"), ("type", "Half"), ("point", "[0, 0, 25]"), ("orientation", "horizontal"), ("leg", "right"), ("side", "bottom")));
        var sec = Placed(s, "Section A-A");
        Assert.True(sec.Frame.ApproxEquals(ViewFrame.Standard("front")!.Value), sec.Frame.ToString());
        var r = sec.Geometry!.Hlr;
        // Only the right half is cut: the wall x ∈ [15, 20] over the full height.
        double tol = kernel == "mesh" ? 0.01 : 1e-4;
        Assert.RelNear(5 * 50, Area(r), tol, $"half-section cut area ({kernel})");
        Assert.True(r.Sections.All(x => x.Loops.All(l => l.All(p => p.X > 14.9))), "hatching only on the cut half");
        // The unsectioned half shows the outside: the silhouette at x = −20 over the full height.
        Assert.True(r.Curves.Any(c => c.Visible && c.Kind == HlrLineKind.Silhouette && Math.Abs(c.Curve.Bounds().Min.X + 20) < 1e-3 && c.Curve.Bounds().Max.Y - c.Curve.Bounds().Min.Y > 49.9), Describe(r));
        // No visible line where the halves meet; a centre line instead.
        Assert.False(r.Curves.Any(c => c.Visible && Math.Abs(c.Curve.Bounds().Min.X) < 1e-6 && Math.Abs(c.Curve.Bounds().Max.X) < 1e-6 && c.Curve.Bounds().Max.Y - c.Curve.Bounds().Min.Y > 1), Describe(r));
        Compose(s, out var g);
        var x0 = sec.ToSheet(Vec2d.Zero).X;
        var centre = g.Items.OfType<SheetCurve>().Where(c => c.Tag == "view:" + sec.View.Id && c.Class == LineClass.CenterMark && c.Curve is LineSeg2d l && Math.Abs(l.A.X - x0) < 1e-6 && Math.Abs(l.B.X - x0) < 1e-6).ToList();
        Assert.True(centre.Sum(c => CurveUtil.Length(c.Curve)) > 40, "centre line dividing the halves");
        // Cutting plane: the cut leg and the leg along the line of sight, one arrow.
        var marker = "view:" + sec.View.Id + ":marker";
        Assert.Equal(2, g.Items.OfType<SheetCurve>().Count(c => c.Tag == marker && c.Class == LineClass.CuttingPlane));
        Assert.Equal(1, g.Items.OfType<SheetFill>().Count(f => f.Tag == marker));
    });

    // ------------------------------------------------------------------ broken-out sections

    [Test]
    public static void BrokenOutSectionRevealsTheHoleDownToItsAxis() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        Ok(s, "drawing.base_view", A(("orientation", "top"), ("scale", "1:1"), ("position", "[150, 150]"), ("hidden_lines", true)));
        var top = Placed(s, "Top");
        // A rectangular boundary x ∈ [−15, 15], y ∈ [−10, 10] (top view: sheet = view + position), cut down to the hole axis.
        var corners = new[] { new Vec2d(-15, -10), new Vec2d(15, -10), new Vec2d(15, 10), new Vec2d(-15, 10) }.Select(top.ToSheet).ToList();
        Ok(s, "drawing.broken_out_section", A(("view", "Top"), ("boundary", corners), ("spline", false), ("point", "[0, 0, 15]")));
        var b = s.Doc.Drawing.Sheets[0].Views[0].BreakOuts.Single();
        Assert.Near(15, b.Depth, 1e-9, "from the top face (z = 30) to the axis");
        var r = Placed(s, "Top").Geometry!.Hlr;
        // Cut face at z = 15 inside the boundary: 30 × 20 minus the bore's 10 mm wide slot.
        double tol = kernel == "mesh" ? 0.01 : 1e-4;
        Assert.RelNear(30 * 20 - 10 * 20, Area(r), tol, $"broken-out cut area ({kernel})");
        // Break line all round (the boundary lies over material everywhere): 100 mm.
        double brk = r.BreakLines.Sum(l => Enumerable.Range(1, l.Count - 1).Sum(i => Vec2d.Distance(l[i - 1], l[i])));
        Assert.Near(100, brk, 1e-3, "break line length");
        // The bore walls inside the boundary are visible cut-face edges now (hidden outside it).
        foreach (var x in new[] { -5.0, 5.0 })
        {
            Assert.Near(20, Vertical(r, x), 0.05, $"visible bore wall at x = {x}\n{Describe(r)}");
            Assert.Near(20, Vertical(r, x, visible: false), 0.05, $"hidden bore outside the boundary at x = {x}");
        }
        // No thick outline along the boundary (that is the thin break line).
        Assert.False(r.Curves.Any(c => c.Kind == HlrLineKind.SectionEdge && c.Curve is LineSeg2d l && Math.Abs(l.A.Y - l.B.Y) < 1e-6 && Math.Abs(Math.Abs(l.A.Y) - 10) < 1e-6), Describe(r));
        // The rest of the top face outline is intact.
        Assert.True(r.Curves.Where(c => c.Visible && c.Kind == HlrLineKind.Edge).Sum(c => CurveUtil.Length(c.Curve)) >= 2 * (60 + 40) - 0.01);
        Compose(s, out var g);
        var tag = "view:" + top.View.Id;
        Assert.True(g.Items.OfType<SheetHatch>().Any(h => h.Tag == tag), "hatched");
        Assert.True(g.Items.OfType<SheetCurve>().Where(c => c.Tag == tag && c.Class == LineClass.Thin).Sum(c => CurveUtil.Length(c.Curve)) > 99.9, "thin break line on the sheet");
        // Editing the depth recomputes the cut; deleting it restores the plain view.
        Ok(s, "drawing.edit_broken_out", A(("broken_out", b.Id), ("depth", 5.0)));
        Assert.RelNear(30 * 20, Area(Placed(s, "Top").Geometry!.Hlr), tol, "above the bore the cut face is solid");
        Ok(s, "drawing.delete", A(("items", new List<string> { b.Id })));
        Assert.Empty(Placed(s, "Top").Geometry!.Hlr.Sections.Select(x => x.Body));
    });

    [Test]
    public static void SplineBoundaryPassesThroughItsPoints()
    {
        var b = new DrawingBreakOut { Boundary = new() { new(0, 0), new(20, -2), new(24, 12), new(6, 16), new(-4, 8) } };
        var poly = b.Polygon();
        Assert.Equal(5 * 16, poly.Count);
        foreach (var p in b.Boundary) Assert.True(poly.Any(q => q.ApproxEquals(p, 1e-9)), $"passes through {p}");
        Assert.True(Polygon2d.SignedArea(poly) > 0.9 * Polygon2d.SignedArea(b.Boundary), "smooth, not shrunk");
        b.Spline = false;
        Assert.Equal(5, b.Polygon().Count);
    }

    // ------------------------------------------------------------------ GD&T

    [Test]
    public static void GdtGlyphsCoverEveryCharacteristic()
    {
        foreach (var c in Enum.GetValues<GdtCharacteristic>())
        {
            var ch = GdtGlyphs.Char(c);
            Assert.True(GdtGlyphs.IsGlyph(ch) && DraftFont.IsSymbol(ch), c.ToString());
            var shapes = GdtGlyphs.Shapes(ch, 4.5);
            Assert.True(shapes.Count > 0, c.ToString());
            Assert.True(DraftFont.SymbolStrokes(ch, 3).Count > 0, "drawn inline in text: " + c);
            Assert.Equal(c, GdtGraphics.ParseCharacteristic(ch.ToString()));
        }
        Assert.Equal(GdtCharacteristic.Position, GdtGraphics.ParseCharacteristic("true position"));
        Assert.Equal(GdtCharacteristic.ProfileOfASurface, GdtGraphics.ParseCharacteristic("profile_of_a_surface"));
        foreach (var m in new[] { GdtGlyphs.Mmc, GdtGlyphs.Lmc, GdtGlyphs.Projected, GdtGlyphs.FreeState, GdtGlyphs.TangentPlane })
            Assert.True(GdtGlyphs.Shapes(m, 3).OfType<GlyphCircle>().Any() && GdtGlyphs.Shapes(m, 3).OfType<GlyphPolyline>().Any(), "circled letter " + m);
        var d = GdtGraphics.ParseDatums("A, B(M), C Ⓛ");
        Assert.Equal(3, d.Count);
        Assert.Equal(("B", MaterialCondition.MMC), d[1]);
        Assert.Equal(("C", MaterialCondition.LMC), d[2]);
    }

    [Test]
    public static void PositionFrameUnderAHoleCalloutHasAsmeCompartments() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.hole_callout", A(("view", "Front"), ("model_point", "[0, -20, 15]"), ("leader_angle", 45), ("offset", 12)));
        var dim = s.Doc.Drawing.Sheets[0].Dimensions.Single();
        Ok(s, "drawing.feature_control_frame", A(("dimension", dim.Id), ("characteristic", "position"), ("tolerance", 0.1), ("modifier", "MMC"), ("datums", "A, B, C")));
        var f = s.Doc.Drawing.Sheets[0].FeatureControls.Single();
        Assert.True(f.Diameter, "position of a hole: cylindrical zone by default");
        var layout = Compose(s, out var g);
        double h = s.Doc.Drawing.Settings.TextHeight;
        var tag = "gdt:" + f.Id;
        var items = g.Items.Where(i => i.Tag == tag).ToList();
        var L = GdtGraphics.Measure(f, s.Doc.Drawing.Settings, h);
        Assert.Near(2 * h, L.Height, 1e-12);
        Assert.Near(2 * h, L.SymbolWidth, 1e-12);
        Assert.Equal(3, L.DatumWidths.Count);
        Assert.True(L.DatumWidths.All(w => Math.Abs(w - 2 * h) < 1e-9), "single-letter datum compartments are square");
        // The frame outline: its extent is the measured size, upper left corner just under the callout text.
        var lines = items.OfType<SheetCurve>().Where(c => c.Curve is LineSeg2d).Select(c => (LineSeg2d)c.Curve).ToList();
        var box = Box2d.Empty; foreach (var l in lines) { box.Add(l.A); box.Add(l.B); }
        Assert.Near(L.Width, box.Max.X - box.Min.X, 1e-9);
        Assert.Near(L.Height, box.Max.Y - box.Min.Y, 1e-9);
        var label = layout.DimensionAnchors[dim.Id].Label;
        Assert.Near(label.Min.Y - GdtPlacement.UnderGap, box.Max.Y, 1e-9, "directly under the callout");
        Assert.Near(label.Min.X, box.Min.X, 1e-9, "left-aligned with the callout text");
        // 4 outline + 4 dividers (after the symbol, before each datum).
        Assert.Equal(8, lines.Count(l => (Math.Abs(l.A.X - l.B.X) < 1e-9 && Math.Abs(Math.Abs(l.A.Y - l.B.Y) - 2 * h) < 1e-9) || (Math.Abs(l.A.Y - l.B.Y) < 1e-9 && Math.Abs(Math.Abs(l.A.X - l.B.X) - L.Width) < 1e-9)));
        // Vector symbols: position (circle 0.3 × 1.5h) centred in the first compartment, Ø, Ⓜ, letters as text.
        var circles = items.OfType<SheetCurve>().Select(c => c.Curve).OfType<CircleSeg2d>().ToList();
        Assert.True(circles.Any(c => Math.Abs(c.Radius - 0.45 * h) < 1e-9 && c.Center.ApproxEquals(new Vec2d(box.Min.X + h, box.Max.Y - h), 1e-9)), "position symbol");
        Assert.True(circles.Any(c => Math.Abs(c.Radius - 0.36 * h) < 1e-9), "diameter sign");
        Assert.True(circles.Any(c => Math.Abs(c.Radius - 0.625 * h) < 1e-9), "MMC modifier circle");
        var texts = items.OfType<SheetText>().Select(t => t.Text).ToList();
        Assert.True(texts.SequenceEqual(new[] { "0.1", "A", "B", "C" }), string.Join(" ", texts));
        Assert.Equal("⌖ | Ø0.1 Ⓜ | A | B | C", GdtGraphics.Describe(f, s.Doc.Drawing.Settings));
        // Datum references without a datum feature symbol are reported (and stop being reported once defined).
        Assert.True(layout.Problems.Count(p => p.Contains("references datum")) == 3, string.Join("; ", layout.Problems));
        Ok(s, "drawing.datum", A(("letter", "A"), ("position", "[40, 40]")));
        Assert.Equal(2, Compose(s, out _).Problems.Count(p => p.Contains("references datum")));
        // It follows the dimension when that is dragged.
        Ok(s, "drawing.edit_dimension", A(("dimension", dim.Id), ("leader_angle", 135.0)));
        var layout2 = Compose(s, out _);
        Assert.Near(layout2.DimensionAnchors[dim.Id].Label.Max.X - L.Width, layout2.AnnotationPositions[f.Id].X, 1e-9, "under the moved callout, right-aligned (text left of the leader)");
        // Form tolerances take no datums.
        Assert.True(s.Call("drawing.feature_control_frame", A(("dimension", dim.Id), ("characteristic", "flatness"), ("datums", "A"))) != OpStatus.Finished);
    });

    [Test]
    public static void FrameWithLeaderFollowsTheEdgeTheViewAndUndo() => Kernels.ForEach((s, kernel) =>
    {
        Ok(s, "param.add", A(("name", "H"), ("expression", "30 mm"), ("unit", "Length")));
        BoxWithHole(s, "H");
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 150]")));
        int steps = s.Undo.Steps.Count;
        // Flatness of the top face, leader to the top edge 3/4 along it.
        Ok(s, "drawing.feature_control_frame", A(("view", "Front"), ("model_point", "[15, -20, 30]"), ("characteristic", "flatness"), ("tolerance", 0.05)));
        var f = s.Doc.Drawing.Sheets[0].FeatureControls.Single();
        Assert.Equal(DimRefKind.Edge, f.Target!.Kind);
        Assert.Near(0.25, Math.Min(f.TargetT, 1 - f.TargetT), 1e-6, "a quarter from one end");
        Assert.False(f.Diameter);
        var front = Placed(s, "Front");
        Vec2d Tip(SheetGraphics g) => g.Items.OfType<SheetFill>().Single(x => x.Tag == "gdt:" + f.Id).Polygon[0];
        Compose(s, out var g1);
        Assert.True(Tip(g1).ApproxEquals(front.ToSheet(new Vec2d(15, 30)), 1e-6), $"arrow on the top edge: {Tip(g1)}");
        var lay = Compose(s, out _);
        var corner = lay.AnnotationPositions[f.Id];
        // Drag the frame (operator, as the editor does): the offset stays relative to the edge point.
        Ok(s, "drawing.move", A(("item", f.Id), ("position", "[120, 200]")));
        Assert.True(Compose(s, out _).AnnotationPositions[f.Id].ApproxEquals(new Vec2d(120, 200), 1e-9));
        // Moving the view carries the frame along.
        Ok(s, "drawing.move", A(("item", "Front"), ("position", "[160, 140]")));
        Assert.True(Compose(s, out _).AnnotationPositions[f.Id].ApproxEquals(new Vec2d(130, 190), 1e-9), "moved with its view");
        // A taller part: the arrow follows the top edge, the frame keeps its offset from it.
        Ok(s, "param.set", A(("name", "H"), ("expression", "40 mm")));
        Compose(s, out var g2);
        var front2 = Placed(s, "Front");
        Assert.Near(front2.ToSheet(new Vec2d(0, 40)).Y, Tip(g2).Y, 1e-6, "arrow on the moved top edge");
        Assert.False(Compose(s, out _).Problems.Any(p => p.Contains(f.Id)));
        // Editable and undoable.
        Ok(s, "drawing.edit_feature_control_frame", A(("frame", f.Id), ("tolerance", 0.02), ("characteristic", "parallelism"), ("datums", "A")));
        Assert.Equal("∥ | 0.02 | A", GdtGraphics.Describe(f, s.Doc.Drawing.Settings));
        s.UndoStep();
        Assert.Equal("⏥ | 0.05", GdtGraphics.Describe(s.Doc.Drawing.Sheets[0].FeatureControls.Single(), s.Doc.Drawing.Settings));
        while (s.Undo.Steps.Count > steps && s.Doc.Drawing.Sheets[0].FeatureControls.Count > 0) s.UndoStep();
        Assert.Equal(0, s.Doc.Drawing.Sheets[0].FeatureControls.Count, "undo removes the frame");
        s.RedoStep();
        Assert.Equal(1, s.Doc.Drawing.Sheets[0].FeatureControls.Count, "redo brings it back");
    });

    [Test]
    public static void RefusedFrameEditLeavesTheFrameAsItWas()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Ok(s, "drawing.feature_control_frame", A(("position", "[100, 100]"), ("characteristic", "position"), ("tolerance", 0.1), ("datums", "A")));
        var f = s.Doc.Drawing.Sheets[0].FeatureControls.Single();
        var before = GdtGraphics.Describe(f, s.Doc.Drawing.Settings);
        int steps = s.Undo.Steps.Count;
        // Each call fails on an input after the first: nothing it asked for may stay (there is no undo step to take it back).
        Assert.Equal(OpStatus.Cancelled, s.Call("drawing.edit_feature_control_frame", A(("frame", f.Id), ("tolerance", 0.5), ("characteristic", "flatness"))));
        Assert.Equal(OpStatus.Cancelled, s.Call("drawing.edit_feature_control_frame", A(("frame", f.Id), ("tolerance", 0.5), ("datums", "A, B, C, D"))));
        Assert.Equal(OpStatus.Cancelled, s.Call("drawing.edit_feature_control_frame", A(("frame", f.Id), ("tolerance", 0.5), ("modifier2", "XYZ"))));
        Assert.Equal(OpStatus.Cancelled, s.Call("drawing.edit_feature_control_frame", A(("frame", f.Id), ("diameter", true), ("characteristic", "no such thing"))));
        Assert.Equal(before, GdtGraphics.Describe(f, s.Doc.Drawing.Settings));
        Assert.False(f.Diameter);
        Assert.Equal(steps, s.Undo.Steps.Count);
        // A valid edit still applies everything.
        Ok(s, "drawing.edit_feature_control_frame", A(("frame", f.Id), ("tolerance", 0.5), ("characteristic", "flatness"), ("datums", "")));
        Assert.Equal("⏥ | 0.5", GdtGraphics.Describe(f, s.Doc.Drawing.Settings));
    }

    [Test]
    public static void CompositeAndTwoSegmentFrames() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.feature_control_frame", A(("view", "Front"), ("model_point", "[0, -20, 15]"), ("rows", "Composite"), ("tolerance", 0.25), ("modifier", "MMC"), ("datums", "A,B,C"), ("tolerance2", 0.1), ("modifier2", "MMC"), ("datums2", "A"), ("above", "2X")));
        Ok(s, "drawing.feature_control_frame", A(("view", "Front"), ("model_point", "[0, -20, 15]"), ("rows", "TwoSegment"), ("tolerance", 0.25), ("datums", "A,B"), ("characteristic2", "perpendicularity"), ("tolerance2", 0.05), ("datums2", "A")));
        var fs = s.Doc.Drawing.Sheets[0].FeatureControls;
        Assert.True(fs.All(f => f.Diameter && f.Target!.Kind == DimRefKind.Center), "a hole: Ø zone, leader to the circle");
        Compose(s, out var g);
        double h = s.Doc.Drawing.Settings.TextHeight;
        int PositionSymbols(DrawingFeatureControl f) => g.Items.Where(i => i.Tag == "gdt:" + f.Id).OfType<SheetCurve>().Count(c => c.Curve is CircleSeg2d ci && Math.Abs(ci.Radius - 0.45 * h) < 1e-9);
        Assert.Equal(1, PositionSymbols(fs[0]), "composite: one symbol spanning both rows");
        Assert.Equal(1, PositionSymbols(fs[1]), "two-segment: position on row 1 (row 2 is perpendicularity)");
        var L = GdtGraphics.Measure(fs[0], s.Doc.Drawing.Settings, h);
        Assert.Equal(2, L.Rows);
        Assert.True(L.RowWidths[1] < L.RowWidths[0], "the second row has fewer datums");
        var sym = g.Items.Where(i => i.Tag == "gdt:" + fs[0].Id).OfType<SheetCurve>().Select(c => c.Curve).OfType<CircleSeg2d>().First(c => Math.Abs(c.Radius - 0.45 * h) < 1e-9);
        var top = Compose(s, out _).AnnotationPositions[fs[0].Id];
        Assert.Near(top.Y - 2 * h, sym.Center.Y, 1e-9, "the shared symbol is centred on both rows");
        Assert.True(g.Items.OfType<SheetText>().Any(t => t.Tag == "gdt:" + fs[0].Id && t.Text == "2X"));
        // The leader ends on the hole's circle, pointing at its centre.
        var front = Placed(s, "Front");
        var tip = g.Items.OfType<SheetFill>().First(x => x.Tag == "gdt:" + fs[0].Id).Polygon[0];
        Assert.Near(5, Vec2d.Distance(tip, front.ToSheet(new Vec2d(0, 15))), 1e-6, "on the Ø10 circle");
        Assert.Equal("⌖ | Ø0.25 Ⓜ | A | B | C / ⌖ | Ø0.1 Ⓜ | A", GdtGraphics.Describe(fs[0], s.Doc.Drawing.Settings));
        Assert.Equal("⌖ | Ø0.25 | A | B / ⟂ | Ø0.05 | A", GdtGraphics.Describe(fs[1], s.Doc.Drawing.Settings));
    });

    [Test]
    public static void DatumSymbolsSitOnEdgesExtensionsAndDimensions() => Kernels.ForEach((s, kernel) =>
    {
        BoxWithHole(s);
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.datum", A(("view", "Front"), ("model_point", "[0, -20, 0]")));
        Ok(s, "drawing.datum", A(("view", "Front"), ("model_point", "[-30, -20, 10]")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "diameter"), ("model_points", "[[0, -20, 15]]"), ("leader_angle", 30.0), ("offset", 14.0)));
        var dia = s.Doc.Drawing.Sheets[0].Dimensions.Single();
        Ok(s, "drawing.datum", A(("dimension", dia.Id)));
        var ds = s.Doc.Drawing.Sheets[0].Datums;
        Assert.True(ds.Select(d => d.Letter).SequenceEqual(new[] { "A", "B", "C" }));
        var front = Placed(s, "Front");
        double h = s.Doc.Drawing.Settings.TextHeight;
        var layout = Compose(s, out var g);
        SheetFill Tri(DrawingDatum d) => g.Items.OfType<SheetFill>().Single(f => f.Tag == "datum:" + d.Id);
        // A on the bottom edge: triangle base on the edge line, apex below, box 2h square below that.
        var a = Tri(ds[0]).Polygon;
        double bottom = front.ToSheet(new Vec2d(0, 0)).Y;
        Assert.Near(bottom, a[0].Y, 1e-9); Assert.Near(bottom, a[2].Y, 1e-9);
        Assert.True(a[1].Y < bottom - 1.19 * h, "apex points away from the part");
        var boxA = layout.AnnotationPositions[ds[0].Id];
        Assert.True(boxA.Y < bottom - 1.2 * h - h, "box below the triangle");
        Assert.True(g.Items.OfType<SheetText>().Any(t => t.Tag == "datum:" + ds[0].Id && t.Text == "A" && t.Position.ApproxEquals(boxA, 1e-9)));
        // B on the left edge.
        var b = Tri(ds[1]).Polygon;
        double left = front.ToSheet(new Vec2d(-30, 0)).X;
        Assert.Near(left, b[0].X, 1e-9); Assert.True(b[1].X < left);
        // Dragging A past the end of the edge puts the triangle on an extension line.
        Ok(s, "drawing.move", A(("item", ds[0].Id), ("position", new Vec2d(front.ToSheet(new Vec2d(45, 0)).X, boxA.Y))));
        Compose(s, out var g2);
        var ext = g2.Items.OfType<SheetCurve>().Where(c => c.Tag == "datum:" + ds[0].Id && c.Curve is LineSeg2d l && Math.Abs(l.A.Y - bottom) < 1e-9 && Math.Abs(l.B.Y - bottom) < 1e-9).ToList();
        Assert.Equal(1, ext.Count, "extension line of the bottom surface");
        Assert.True(((LineSeg2d)ext[0].Curve).B.X > front.ToSheet(new Vec2d(45, 0)).X, "reaches past the triangle");
        // C on the diameter's leader shoulder: the triangle's base on the shoulder line.
        var anchors = Compose(s, out var g3).DimensionAnchors[dia.Id];
        var c = g3.Items.OfType<SheetFill>().Single(f => f.Tag == "datum:" + ds[2].Id).Polygon;
        Assert.Near(anchors.Elbow.Y, c[0].Y, 1e-9); Assert.Near(anchors.Elbow.Y, c[2].Y, 1e-9);
        Assert.True(Vec2d.Distance(anchors.Elbow, anchors.ShoulderEnd) >= 1.4 * h, "shoulder long enough for the triangle");
        // Letters: I, O, Q are never proposed.
        var d = new DrawingData();
        d.Sheets.Add(new DrawingSheet());
        foreach (var l in "ABCDEFGH") d.Sheets[0].Datums.Add(new DrawingDatum { Letter = l.ToString() });
        Assert.Equal("J", d.NextDatumLetter());
        Assert.True(s.Call("drawing.datum", A(("letter", "O"), ("position", "[50, 50]"))) != OpStatus.Finished);
        // Deleting the dimension leaves C where it was, unattached.
        var at = Compose(s, out _).AnnotationPositions[ds[2].Id];
        Ok(s, "drawing.delete", A(("items", new List<string> { dia.Id })));
        Assert.Null(ds[2].DimensionId);
        Assert.True(Compose(s, out _).AnnotationPositions[ds[2].Id].ApproxEquals(at, 1e-9));
    });

    private static string PdfContent(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = Encoding.Latin1.GetString(bytes);
        var content = new StringBuilder();
        foreach (Match m in Regex.Matches(text, @"/Length (\d+) /Filter /FlateDecode >>\nstream\n"))
        {
            int len = int.Parse(m.Groups[1].Value);
            using var z = new ZLibStream(new MemoryStream(bytes, m.Index + m.Length, len), CompressionMode.Decompress);
            using var r = new StreamReader(z, Encoding.Latin1);
            content.Append(r.ReadToEnd()).Append("\n%%PAGE%%\n");
        }
        return content.ToString();
    }

    [Test]
    public static void GdtSectionsAndBasicDimensionsReachPdfAndDxf() => Kernels.ForEach((s, kernel) =>
    {
        PlateWithTwoHoles(s);
        Ok(s, "drawing.base_view", A(("orientation", "top"), ("scale", "1:1"), ("position", "[120, 190]")));
        Ok(s, "drawing.section_view", A(("parent", "Top"), ("type", "Offset"), ("model_points", "[[-20, -8, 10], [20, 8, 10]]"), ("side", "bottom")));
        Ok(s, "drawing.dimension", A(("view", "Top"), ("kind", "horizontal"), ("model_points", "[[-20, -8, 20], [20, 8, 20]]"), ("tolerance", "Basic")));
        Ok(s, "drawing.hole_callout", A(("view", "Top"), ("model_point", "[-20, -8, 20]")));
        var callout = s.Doc.Drawing.Sheets[0].Dimensions[1];
        Ok(s, "drawing.feature_control_frame", A(("dimension", callout.Id), ("tolerance", 0.1), ("modifier", "MMC"), ("datums", "A, B(M)")));
        Ok(s, "drawing.datum", A(("view", "Top"), ("model_point", "[0, -20, 20]"), ("letter", "A")));
        Ok(s, "drawing.note", A(("text", "⏥ 0.05 ON SURFACE A"), ("position", "[40, 60]")));
        var pdf = Temp($"gdt_{kernel}.pdf");
        Ok(s, "drawing.export_pdf", A(("file_path", pdf)));
        var c = PdfContent(pdf);
        Assert.True(c.Contains("(0.1) Tj") && c.Contains("(A) Tj") && c.Contains("(B) Tj"), "frame text");
        Assert.True(c.Contains("(40.0) Tj"), "basic dimension value");
        Assert.True(c.Contains("( 0.05 ON SURFACE A) Tj"), "note text after its inline flatness symbol");
        Assert.True(c.Contains("(SECTION A-A) Tj"));
        // Symbols are strokes and Bézier circles, never font glyphs: no non-WinAnsi bytes in text.
        Assert.False(Regex.IsMatch(c, @"\([^)]*\?[^)]*\) Tj"), "no unencodable symbol characters");
        Assert.True(Regex.Matches(c, @" c\n").Count > 20, "circles (position, Ø, Ⓜ) as curves");
        var dxfPath = Temp($"gdt_{kernel}.dxf");
        Ok(s, "drawing.export_dxf", A(("file_path", dxfPath)));
        var raw = File.ReadAllText(dxfPath);
        var dxf = DxfReader.ReadFile(dxfPath);
        Assert.True(dxf.Curves.Count(c => c.EntityType == "CIRCLE" && c.Layer == "DIM") >= 3, string.Join(",", dxf.Curves.Where(c => c.Layer == "DIM").Select(c => c.EntityType).Distinct()));
        Assert.True(Regex.Matches(raw, @"\n\s*0\r?\nSOLID\r?\n").Count >= 3, "datum triangle and arrowheads");
        Assert.True(dxf.Texts.Any(t => t.Text == "0.1" && t.Layer == "DIM") && dxf.Texts.Any(t => t.Text == "B" && t.Layer == "DIM"), "frame text as TEXT on DIM");
        Assert.True(dxf.Curves.Any(c => c.EntityType is "LWPOLYLINE" or "POLYLINE" && c.Layer == "TEXT"), "inline symbol strokes in the note");
        Assert.True(Regex.IsMatch(raw, @"\n\s*2\r?\nANSI31\r?\n"), "hatch of the offset section");
        Assert.True(dxf.Curves.Count(c => c.Layer == "CENTER" && c.Linetype == "PHANTOM2") >= 3, "stepped cutting-plane line");
    });

    // ------------------------------------------------------------------ title block from the configuration

    [Test]
    public static void TitleBlockReadsTheActiveConfiguration() => Kernels.ForEach((s, kernel) =>
    {
        Ok(s, "param.add", A(("name", "L"), ("expression", "100 mm"), ("unit", "Length")));
        Ok(s, "feature.box", A(("length", "L"), ("width", "40 mm"), ("height", "20 mm")));
        Ok(s, "drawing.title_block", A(("title", "Housing"), ("part_number", "HSG-BASE"), ("material", "AL 6061-T6")));
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.auto_dimension", A(("view", "Front")));
        Ok(s, "config.add", A(("name", "Long"), ("part_number", "HSG-L"), ("description", "Long variant, 140 mm")));
        Ok(s, "config.add", A(("name", "Short"), ("part_number", "HSG-S")));
        Ok(s, "config.add_column", A(("kind", "parameter"), ("target", "L")));
        Ok(s, "config.add_column", A(("kind", "document"), ("target", "Material")));
        Ok(s, "config.set_cell", A(("config", "Long"), ("column", "L"), ("value", "140 mm")));
        Ok(s, "config.set_cell", A(("config", "Long"), ("column", "Material"), ("value", "AL 7075-T6")));
        Ok(s, "config.set_cell", A(("config", "Short"), ("column", "L"), ("value", "80 mm")));
        List<string> Texts() { Compose(s, out var g); return g.Items.OfType<SheetText>().Where(t => t.Tag == "title").Select(t => t.Text).ToList(); }
        // Base design: the title block's own values; the configuration name is shown.
        var t0 = Texts();
        Assert.True(t0.Contains("HSG-BASE") && t0.Contains("AL 6061-T6") && t0.Contains("CONFIG DEFAULT"), string.Join(" | ", t0));
        // An active configuration's part number, description and configured material win.
        Ok(s, "config.activate", A(("config", "Long")));
        var t1 = Texts();
        Assert.True(t1.Contains("HSG-L") && !t1.Contains("HSG-BASE"), string.Join(" | ", t1));
        Assert.True(t1.Contains("LONG VARIANT, 140 MM") && t1.Contains("HOUSING"), "description under the title");
        Assert.True(t1.Contains("AL 7075-T6") && t1.Contains("CONFIG LONG"));
        // Short has no material cell: the title block's material.
        Ok(s, "config.activate", A(("config", "Short")));
        var t2 = Texts();
        Assert.True(t2.Contains("HSG-S") && t2.Contains("AL 6061-T6"), string.Join(" | ", t2));
        // Sheets of a multi-part drawing number themselves from the configuration's part number.
        Ok(s, "drawing.edit_sheet", A(("part_number", "{partnumber}-1")));
        Assert.True(Texts().Contains("HSG-S-1"));
        Ok(s, "config.activate", A(("config", "Default")));
        Assert.True(Texts().Contains("HSG-BASE-1"));

        // One PDF with every configuration's sheet: each its own part number and geometry; the design is unchanged.
        var before = s.Snapshot();
        var pdf = Temp($"configs_{kernel}.pdf");
        Ok(s, "drawing.export_pdf", A(("file_path", pdf), ("configurations", "all")));
        Assert.Equal(before, s.Snapshot(), "export changed the design");
        var pages = PdfContent(pdf).Split("%%PAGE%%").Where(p => p.Trim().Length > 0).ToList();
        Assert.Equal(2, pages.Count);
        Assert.True(pages[0].Contains("(HSG-L-1) Tj") && pages[0].Contains("(140.0) Tj"), "Long page");
        Assert.True(pages[1].Contains("(HSG-S-1) Tj") && pages[1].Contains("(80.0) Tj"), "Short page");
        Assert.Equal(2, Regex.Matches(Encoding.Latin1.GetString(File.ReadAllBytes(pdf)), @"/Type /Page ").Count);
        // Export Configurations writes a drawing per configuration.
        var dir = Path.Combine(Path.GetTempPath(), $"tarazed-cfg-dwg-{kernel}-{Guid.NewGuid():N}");
        try
        {
            Ok(s, "config.export_all", A(("pattern", "{name}_{partnumber}.pdf"), ("folder", dir), ("configs", "Long, Default")));
            Assert.True(PdfContent(Path.Combine(dir, "Long_HSG-L.pdf")).Contains("(HSG-L-1) Tj"));
            var basePdf = Directory.GetFiles(dir, "Default*.pdf").Single();
            Assert.True(PdfContent(basePdf).Contains("(HSG-BASE-1) Tj"), Path.GetFileName(basePdf));
            Ok(s, "config.export_all", A(("pattern", "{name}.dxf"), ("format", "DrawingDxf"), ("folder", dir), ("configs", "Short")));
            Assert.True(File.ReadAllText(Path.Combine(dir, "Short.dxf")).Contains("HSG-S-1"));
            Assert.Equal(before, s.Snapshot());
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    });

    [Test]
    public static void DimensionsAcrossConfigurationsMeasureTheirEdgeOrAreFlagged() => Kernels.ForEach((s, kernel) =>
    {
        // Suppressing a feature renumbers edges; a dimension must never silently measure a different edge.
        Ok(s, "param.add", A(("name", "L"), ("expression", "100 mm"), ("unit", "Length")));
        Ok(s, "feature.box", A(("length", "L"), ("width", "40 mm"), ("height", "20 mm")));
        Ok(s, "feature.construction_plane", A(("mode", "Offset"), ("reference", "XY"), ("distance", "-5 mm"), ("name", "Under")));
        Ok(s, "select.item", A(("kind", "ConstructionPlane"), ("key", "Under")));
        Ok(s, "feature.cylinder", A(("center_x", "-30 mm"), ("diameter", "8 mm"), ("height", "30 mm"), ("operation", "Cut"), ("name", "Bore")));
        Ok(s, "feature.box", A(("center_x", "20 mm"), ("length", "10 mm"), ("width", "10 mm"), ("height", "30 mm"), ("operation", "Join"), ("name", "Boss")));
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.auto_dimension", A(("view", "Front")));
        var dims = s.Doc.Drawing.Sheets[0].Dimensions;
        var width = dims.First(d => d.Kind == DimensionKind.Horizontal).Id;
        var height = dims.First(d => d.Kind == DimensionKind.Vertical).Id;
        Assert.Near(100, Compose(s, out _).Dimensions[width].Value, 1e-6);
        Assert.Near(30, Compose(s, out _).Dimensions[height].Value, 1e-6, "to the top of the boss");
        Ok(s, "config.add", A(("name", "NoBore")));
        Ok(s, "config.add", A(("name", "Long")));
        Ok(s, "config.add", A(("name", "LongPlain")));
        Ok(s, "config.add_column", A(("kind", "parameter"), ("target", "L")));
        Ok(s, "config.add_column", A(("kind", "suppression"), ("target", "Bore")));
        Ok(s, "config.add_column", A(("kind", "suppression"), ("target", "Boss")));
        Ok(s, "config.set_cell", A(("config", "NoBore"), ("column", "Bore.suppressed"), ("value", "suppressed")));
        Ok(s, "config.set_cell", A(("config", "Long"), ("column", "L"), ("value", "140 mm")));
        Ok(s, "config.set_cell", A(("config", "LongPlain"), ("column", "L"), ("value", "140 mm")));
        Ok(s, "config.set_cell", A(("config", "LongPlain"), ("column", "Bore.suppressed"), ("value", "suppressed")));
        Ok(s, "config.set_cell", A(("config", "LongPlain"), ("column", "Boss.suppressed"), ("value", "suppressed")));
        foreach (var (config, w, h) in new[] { ("NoBore", 100.0, 30.0), ("Long", 140.0, 30.0), ("LongPlain", 140.0, 20.0) })
        {
            Ok(s, "config.activate", A(("config", config)));
            var layout = Compose(s, out var g);
            foreach (var (id, expected) in new[] { (width, w), (height, h) })
            {
                var r = layout.Dimensions[id];
                Assert.True(r.Dangling || Math.Abs(r.Value - expected) < 1e-6, $"{config}: {r.Text} measures another edge (expected {expected} or a flagged reference)");
                // A lost reference is marked on the sheet itself (so also in PDF/DXF).
                Assert.Equal(r.Dangling, g.Items.OfType<SheetText>().Any(t => t.Tag == "dim:" + id && t.Text == "LOST REF"));
                Console.WriteLine($"    [{kernel}] {config}: {r.Text}{(r.Dangling ? " (lost)" : "")}");
            }
        }
        // Where the geometry at the reference is unchanged it is found again exactly.
        Ok(s, "config.activate", A(("config", "NoBore")));
        var nb = Compose(s, out _);
        Assert.False(nb.Dimensions[width].Dangling || nb.Dimensions[height].Dangling, string.Join("; ", nb.Problems));
    });

    [Test]
    public static void TitleFieldsFallBackToDocumentProperties()
    {
        var doc = new TarazedCad.Core.Data.Document { Name = "Bracket" };
        doc.Metadata["PartNumber"] = "BRK-7"; doc.Metadata["Material"] = "CRS 16 GA"; doc.Metadata["Description"] = "Mounting bracket";
        var v = TitleFields.Resolve(doc);
        Assert.Equal(("BRK-7", "Bracket", "Mounting bracket", "CRS 16 GA", ""), (v.PartNumber, v.Title, v.Description, v.Material, v.Configuration));
        doc.Drawing.TitleBlock.PartNumber = "DWG-{partnumber}";
        Assert.Equal("DWG-BRK-7", TitleFields.Resolve(doc).PartNumber);
        Assert.Equal("{unknown} stays", TitleFields.Expand("{unknown} stays", v, "x"));
    }

    // ------------------------------------------------------------------ persistence

    [Test]
    public static void SectionsAndGdtSurviveSaveAndLoad() => Kernels.ForEach((s, kernel) =>
    {
        PlateWithTwoHoles(s);
        Ok(s, "drawing.base_view", A(("orientation", "top"), ("scale", "1:1"), ("position", "[120, 190]")));
        Ok(s, "drawing.section_view", A(("parent", "Top"), ("type", "Offset"), ("model_points", "[[-20, -8, 10], [20, 8, 10]]"), ("side", "bottom")));
        Ok(s, "drawing.section_view", A(("parent", "Top"), ("type", "Half"), ("point", "[-20, -8, 10]"), ("side", "right"), ("position", "[330, 190]")));
        var top = Placed(s, "Top");
        Ok(s, "drawing.broken_out_section", A(("view", "Top"), ("boundary", new List<Vec2d> { top.ToSheet(new(10, 0)), top.ToSheet(new(30, 2)), top.ToSheet(new(28, 16)), top.ToSheet(new(12, 14)) }), ("depth", 10.0)));
        Ok(s, "drawing.feature_control_frame", A(("view", "Top"), ("model_point", "[20, 8, 20]"), ("tolerance", 0.2), ("datums", "A,B")));
        Ok(s, "drawing.datum", A(("view", "Top"), ("model_point", "[0, -20, 20]")));
        Ok(s, "drawing.datum", A(("view", "Top"), ("model_point", "[-40, 0, 20]")));
        var before = Compose(s, out var g1);
        var path = Temp($"gdt_{kernel}.apx");
        s.Save(path);
        using var s2 = new CadSession(Kernels.All().First(k => k.Name == kernel).Create());
        s2.Open(path);
        Assert.Equal(Json.Serialize(s.Doc.Drawing, compact: true), Json.Serialize(s2.Doc.Drawing, compact: true));
        var after = Compose(s2, out var g2);
        Assert.Equal(g1.Items.Count, g2.Items.Count);
        foreach (var (id, p) in before.AnnotationPositions) Assert.True(after.AnnotationPositions[id].ApproxEquals(p, 1e-9), id);
        Assert.Empty(after.Problems);
        Assert.Equal(SectionType.Half, s2.Doc.Drawing.FindView("Section B-B")!.Value.View.SectionType);
    });
}
