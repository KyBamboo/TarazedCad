using TarazedCad.Core.Session;
using TarazedCad.Core.Data;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Features;
using TarazedCad.Core.Sheet;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Closed corners (v189): where two flanges meet at a corner, the walls stand exactly the Corner Gap apart, Butt
/// (one wall runs to the corner) or Mitre (both cut on the plane between them), with a corner relief cut where the
/// two bends meet. Found using v185: the corner from before left the walls the bend radius AND the gap
/// apart. Designs saved before keep the corner they were made with.
/// </summary>
/// <remarks>
/// The tray every test starts from: a 100 × 60 plate (rule: 2 thick, radius 2, K 0.44), metal from z = 0 to 2,
/// with 20 mm walls (measured from the outside corner) on its four edges, in one Edge Flange, Material Inside.
/// Each bend is set back r + t into the plate, so the base is (100 − 2s) × (60 − 2s) with s = r + t, and the walls'
/// outside faces lie on the plate's old edges. At a closed corner each bend stops where the other bend begins, less
/// the corner relief's reach ρ (the rule's: thickness + bend radius = 4), and a quarter round of radius ρ is cut
/// from the base where the two bends begin.
/// </remarks>
public static partial class SheetMetalTests
{
    /// <summary>The section of a 90 degree bend of inside radius r, 2 thick: a quarter of the ring.</summary>
    private static double BendSection(double r) => Math.PI / 4 * ((r + 2) * (r + 2) - r * r);

    /// <summary>
    /// The closed tray's volume: base less the four reliefs, four bends, four walls. Butt: the long walls run the
    /// whole 100, the short walls stop the gap short of the long walls' inside faces (60 − 2t − 2g long). Mitre:
    /// every wall is cut on the plane halfway between it and its neighbour, the gap across the cuts: a wall's
    /// outside face is √2 g shorter than its edge, its inside face 2t shorter again.
    /// </summary>
    private static double ClosedTray(double r, double g, string corner = "Butt", string relief = "Round", double rho = 4, double tear = 0.25)
    {
        double s = r + 2, wall = 20 - s;
        double bite = relief == "Round" ? Math.PI * rho * rho / 4 : relief == "Square" ? rho * rho : relief == "TearDrop" ? TearDropArea(rho) : 0;
        double pull = relief == "Tear" ? tear : rho;
        double baseV = (100 - 2 * s) * (60 - 2 * s) * 2 - 4 * bite * 2;
        double bends = BendSection(r) * (2 * (100 - 2 * (s + pull)) + 2 * (60 - 2 * (s + pull)));
        double walls = corner == "Mitre"
            ? 2 * wall * (2 * (100 - 2 - Math.Sqrt(2) * g) + 2 * (60 - 2 - Math.Sqrt(2) * g))
            : 2 * wall * (2 * 100 + 2 * (60 - 4 - 2 * g));
        return baseV + bends + walls;
    }

    /// <summary>
    /// A tear-drop corner relief of reach ρ at a square corner: straight sides ρ long along the two bends' starting
    /// lines from the corner point, closed by a round end of radius ρ that touches both lines where the sides end (its
    /// centre ρ from each line): the square ρ × ρ and three quarters of the circle, ρ² (1 + 3π/4).
    /// </summary>
    private static double TearDropArea(double rho) => rho * rho * (1 + 3 * Math.PI / 4);

    /// <summary>How much metal lies in a small box (the corner's opening is measured with it).</summary>
    private static double MetalIn(CadSession s, double x0, double y0, double z0, double x1, double y1, double z1)
    {
        var box = s.Kernel.Box(new Frame3d(new Vec3d(x0, y0, z0), Vec3d.UnitX, Vec3d.UnitY), x1 - x0, y1 - y0, z1 - z0);
        // (When nothing is common to the two, the mesh and Tarazed kernels say so where OpenCascade gives an empty shape.)
        try { return s.Kernel.MassProperties(s.Kernel.Boolean(BooleanOp.Intersect, Body(s), new[] { box })).Volume; }
        catch (Exception e) when (e.Message.Contains("do not intersect") || e.Message.Contains("got nothing out of combining")) { return 0; }
    }

    private static readonly string[] TrayEdges = { "X: 50, 60, 2", "X: 50, 0, 2", "Y: 0, 30, 2", "Y: 100, 30, 2" };

    [Test]
    public static void ButtCornersStandTheWallsExactlyTheGapApart() => Kernels.ForEach((s, kernel) =>
    {
        // The rule's radius 2 at gaps 0.25, 0 and 3, and a radius of the feature's own (0.5) at 0.25. With the rule's
        // radius and gap 0.25: base 92 × 52 × 2 − 4 × 4π × 2 = 9568 − 32π; bends 3π (2 × 84 + 2 × 44) = 768π; walls
        // 32 (2 × 100 + 2 × 55.5) = 9952; the tray 19520 + 736π = 21832.21...
        Assert.Near(19520 + 736 * Math.PI, ClosedTray(2, 0.25), 1e-9);
        foreach (var (own, r, gap) in new[] { (false, 2.0, 0.25), (false, 2.0, 0.0), (false, 2.0, 3.0), (true, 0.5, 0.25) })
        {
            s.New();
            Plate(s);
            var f = (SheetEdgeFlangeFeature)Flange(s, TrayEdges, ("height", "20 mm"), ("corner_gap", $"{gap} mm"), ("rule_radius", !own), ("bend_radius", "0.5 mm"));
            string what = $"radius {r}, gap {gap}";
            Assert.Equal(SheetCornerType.Butt, f.Corner, $"{what}: a new flange is Butt");
            Expect(s, kernel, ClosedTray(r, gap), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), what);
            Assert.True(f.DialogNote!.Contains($"4 corners: the walls stand exactly {gap:0.###} mm apart (the wall on the longer edge runs through); a round corner relief reaching 4 mm"), f.DialogNote);
            // The opening at the corner (100, 60), halfway up the walls: the short wall ends the gap short of the long
            // wall's inside face (y = 58); between them there is no metal, on either side there is.
            double tol = kernel == "mesh" ? 2e-3 : 1e-9;
            if (gap > 0) Assert.Near(0, MetalIn(s, 98.5, 58 - gap + 0.01, 10, 99.5, 57.99, 11), tol, $"{what}: the opening is empty");
            Assert.RelNear(0.24, MetalIn(s, 98.5, 58 - gap - 0.25, 10, 99.5, 58 - gap - 0.01, 11), tol, $"{what}: the short wall runs to the gap");
            Assert.RelNear(1.98, MetalIn(s, 98.5, 58.01, 10, 99.5, 59.99, 11), tol, $"{what}: the long wall runs past the short wall's end");
        }
    });

    [Test]
    public static void MitreCornersCutBothWallsHalfwayWithTheGapBetween() => Kernels.ForEach((s, kernel) =>
    {
        // Mitre, gap 0.25: walls 32 (2 (98 − 0.3536) + 2 (58 − 0.3536)) = 9938.745; with base and bends as for Butt.
        Plate(s);
        var f = (SheetEdgeFlangeFeature)Flange(s, TrayEdges, ("height", "20 mm"), ("corner", "Mitre"));
        Expect(s, kernel, ClosedTray(2, 0.25, "Mitre"), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "mitre");
        Assert.True(f.DialogNote!.Contains("both walls cut on the plane between them"), f.DialogNote);
        // At the corner (100, 60) the cut faces lie 0.125 either side of the line x − y = 40: a box round (99, 59)
        // reaching 0.07 from it holds no metal; one 0.42 off it is in the short wall.
        double tol = kernel == "mesh" ? 2e-3 : 1e-9;
        Assert.Near(0, MetalIn(s, 98.95, 58.95, 10, 99.05, 59.05, 11), tol, "the gap between the mitres");
        Assert.RelNear(0.01, MetalIn(s, 99.25, 58.65, 10, 99.35, 58.75, 11), tol, "past the gap, the short wall");
        Assert.RelNear(0.01, MetalIn(s, 98.65, 59.25, 10, 98.75, 59.35, 11), tol, "past the gap, the long wall");
    });

    [Test]
    public static void TheCornerReliefIsRoundSquareOrATear() => Kernels.ForEach((s, kernel) =>
    {
        // Square and Tear of the feature's own, and Square of the rule's. Square 3: the base loses four 3 × 3 squares
        // and the bends stop 3 short; Tear: nothing is cut from the base and the bends stop the rule's tear width
        // (0.25) short of where the other begins.
        foreach (var (kind, rho, fromRule) in new[] { ("Square", 3.0, false), ("Tear", 0.0, false), ("Square", 4.0, true) })
        {
            s.New();
            Plate(s);
            if (fromRule) Ok(s.Call("sheet.rule", A(("name", "Test"), ("corner_relief", "Square"))), s);
            var f = (SheetEdgeFlangeFeature)Flange(s, TrayEdges, ("height", "20 mm"), ("rule_corner_relief", fromRule), ("corner_relief", kind), ("corner_relief_size", $"{rho} mm"));
            Expect(s, kernel, ClosedTray(2, 0.25, "Butt", kind, rho), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), $"{kind} {(fromRule ? "of the rule" : "of its own")}");
            Assert.True(f.DialogNote!.Contains(kind == "Tear" ? "the bends stop a tear width short of each other" : $"a square corner relief reaching {rho:0.###} mm"), f.DialogNote);
        }
    });

    /// <summary>
    /// The corner relief may be a tear-drop (v193; the author's ruling of 20 Dec 2026: "Round by default, Square and Tear-drop
    /// offered", where v189 made a plain tear): the bends stop the reach short of the corner point, as for Round, and
    /// a tear-drop is cut into the plate there, of the feature's own reach (3) or the rule's (thickness + bend radius
    /// = 4). The folded tray, the metal inside the round end (where a round relief leaves metal), the flat pattern and
    /// its drawing.
    /// </summary>
    [Test]
    public static void TheCornerReliefMayBeATearDrop() => Kernels.ForEach((s, kernel) =>
    {
        // ρ = 4: the base loses 4 × 16 (1 + 3π/4) = 64 + 48π (four quarter rounds would be 16π).
        Assert.Near(64 + 48 * Math.PI, 4 * TearDropArea(4), 1e-9);
        foreach (var (rho, fromRule) in new[] { (3.0, false), (4.0, true) })
        {
            s.New();
            Plate(s);
            if (fromRule) Ok(s.Call("sheet.rule", A(("name", "Test"), ("corner_relief", "TearDrop"))), s);
            var f = (SheetEdgeFlangeFeature)Flange(s, TrayEdges, ("height", "20 mm"), ("rule_corner_relief", fromRule), ("corner_relief", "TearDrop"), ("corner_relief_size", $"{rho} mm"));
            string what = $"tear-drop {rho} {(fromRule ? "of the rule" : "of its own")}";
            Expect(s, kernel, ClosedTray(2, 0.25, "Butt", "TearDrop", rho), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), what);
            Assert.True(f.DialogNote!.Contains($"a tear-drop corner relief reaching {rho:0.###} mm"), f.DialogNote);
            // At the corner (100, 60) the bends begin on x = 96 and y = 56; the round end's centre is ρ from each line,
            // at (96 − ρ, 56 − ρ). A small box round the centre holds no metal (a round relief, reaching ρ from
            // (96, 56), would leave it whole); one just past the round end, on the line halfway between, is metal.
            double tol = kernel == "mesh" ? 2e-3 : 1e-9;
            double cx = 96 - rho, cy = 56 - rho;
            Assert.Near(0, MetalIn(s, cx - 0.5, cy - 0.5, 0.5, cx + 0.5, cy + 0.5, 1.5), tol, $"{what}: the round end is cut");
            double past = rho / Math.Sqrt(2) + 0.3;
            Assert.RelNear(0.04, MetalIn(s, cx - past - 0.2, cy - past - 0.2, 0.5, cx - past, cy - past, 1.5), tol, $"{what}: past the round end, metal");
            var flat = Flat(s, kernel);
            if (flat == null) continue;
            // Flat: the base 92 × 52 less four tear-drops, the bends' strips (92 − 2ρ, 52 − 2ρ long), the walls 16 deep.
            double area = 4784 - 4 * TearDropArea(rho) + Ba90 * (2 * (92 - 2 * rho) + 2 * (52 - 2 * rho)) + 16 * (2 * 100 + 2 * 55.5);
            FlatSize(flat, 133.0477868423386, 93.0477868423386, area, 4, $"{what}: flat");
            // The cutting drawing has each round end as one arc of three quarters of a turn: in its polyline (the
            // starting choice) a vertex whose bulge is tan(270° / 4); with polylines off, an ARC of radius ρ.
            string path = Path.Combine(Path.GetTempPath(), $"tarazed-teardrop-{Guid.NewGuid():N}.dxf");
            try
            {
                Ok(s.Call("export.flat_pattern", A(("file_path", path))), s);
                var lines = File.ReadAllLines(path);
                int ends = Enumerable.Range(0, lines.Length - 1).Count(i => lines[i].Trim() == "42"
                    && Math.Abs(Math.Abs(double.Parse(lines[i + 1].Trim(), System.Globalization.CultureInfo.InvariantCulture)) - Math.Tan(3 * Math.PI / 8)) < 1e-6);
                Assert.Equal(4, ends, $"{what}: four round ends in the polyline");
                Ok(s.Call("export.flat_pattern", A(("file_path", path), ("polylines", false))), s);
                var arcs = DxfArcs(File.ReadAllLines(path)).Where(a => Math.Abs(a.Radius - rho) < 1e-6).ToList();
                Assert.Equal(4, arcs.Count, $"{what}: four round ends in the drawing ({arcs.Count} arcs of radius {rho})");
                foreach (var a in arcs)
                {
                    double span = ((a.End - a.Start) % 360 + 360) % 360;
                    // (To 1e-5 degree: at ρ = 3 that is 5e-7 µm; the Tarazed kernel's faces give 269.9999988.)
                    Assert.Near(270, span, 1e-5, $"{what}: a round end turns three quarters");
                }
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }
    });

    /// <summary>The ARC entities of a DXF file: radius and start and end angles (degrees).</summary>
    private static List<(double Radius, double Start, double End)> DxfArcs(string[] lines)
    {
        var arcs = new List<(double, double, double)>();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        for (int i = 0; i + 1 < lines.Length; i += 2)
        {
            if (lines[i].Trim() != "0" || lines[i + 1].Trim() != "ARC") continue;
            double r = double.NaN, a0 = double.NaN, a1 = double.NaN;
            for (int j = i + 2; j + 1 < lines.Length && lines[j].Trim() != "0"; j += 2)
            {
                string code = lines[j].Trim(), v = lines[j + 1].Trim();
                if (code == "40") r = double.Parse(v, inv); else if (code == "50") a0 = double.Parse(v, inv); else if (code == "51") a1 = double.Parse(v, inv);
            }
            arcs.Add((r, a0, a1));
        }
        return arcs;
    }

    [Test]
    public static void MaterialOutsideClosesTheCornerToo() => Kernels.ForEach((s, kernel) =>
    {
        // Material Outside: the walls' inside faces on the old edges, each bend set back r = 2: the base is 96 × 56,
        // the box grows by the thickness all round. The long walls run to the short walls' outside faces: 104 long;
        // the short walls stop the gap short of the long walls' inside faces (y = 60 and 0): 59.5 long. The bends stop
        // 2 + 4 short of each corner: 88 and 48.
        //   10752 − 32π + 3π (2 × 88 + 2 × 48) + 32 (2 × 104 + 2 × 59.5) = 21216 + 784π
        Plate(s);
        Flange(s, TrayEdges, ("height", "20 mm"), ("position", "MaterialOutside"));
        Expect(s, kernel, 21216 + 784 * Math.PI, new Vec3d(-2, -2, 0), new Vec3d(102, 62, 20), "material outside");
    });

    [Test]
    public static void AWallMadeEarlierRunsThroughAndTheNewOneStopsTheGapShort() => Kernels.ForEach((s, kernel) =>
    {
        // The tray in two steps: first the long walls (no corner yet: bends and walls the whole 100), then the short
        // walls, which meet the long walls at their corners: their bends stop the relief (4) short of the long bends
        // (44 long), their walls stop the gap short of the long walls (55.5), and the round relief is cut.
        //   9568 − 32π + 3π (2 × 100 + 2 × 44) + 32 (2 × 100 + 2 × 55.5) = 19520 + 832π
        // A Mitre asked for in the second step is a Butt there (a mitre would have to cut the earlier wall).
        foreach (var corner in new[] { "Butt", "Mitre" })
        {
            s.New();
            Plate(s);
            Flange(s, new[] { "X: 50, 60, 2", "X: 50, 0, 2" }, ("height", "20 mm"), ("name", "Long"));
            Flange(s, new[] { "Y: 0, 30, 2", "Y: 100, 30, 2" }, ("height", "20 mm"), ("name", "Short"), ("corner", corner));
            Expect(s, kernel, 19520 + 832 * Math.PI, new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), $"in two steps, {corner}");
            double tol = kernel == "mesh" ? 2e-3 : 1e-9;
            Assert.Near(0, MetalIn(s, 98.5, 57.76, 10, 99.5, 57.99, 11), tol, "the opening");
            var flat = Flat(s, kernel);
            if (flat == null) continue;
            // Flat: as the one-feature tray (below) but the long bends are whole: area 9760 − 16π + BA (2 × 100 + 2 × 44).
            FlatSize(flat, 133.0477868423386, 93.0477868423386, 9760 - 16 * Math.PI + Ba90 * 288, 4, $"flat, in two steps, {corner}");
        }
    });

    [Test]
    public static void AClosedTrayLiesFlatAndFoldsBack() => Kernels.ForEach((s, kernel) =>
    {
        // The Butt tray laid flat. The base 92 × 52 less four quarter rounds (16π); the strips of the bends
        // (4.5238934... wide) 84, 84, 44 and 44 long; the walls 16 deep, 100, 100, 55.5 and 55.5 long, the long ones
        // running on past their strips to the corners. Size: 92 + 2 (BA + 16) by 52 + 2 (BA + 16), as for the open
        // tray: 133.0477868423386 by 93.0477868423386.  Area 4784 − 16π + 256 BA + 16 × 311 = 10867.85...
        Plate(s);
        Flange(s, TrayEdges, ("height", "20 mm"));
        double folded = Volume(s);
        var flat = Flat(s, kernel);
        if (flat == null) return;
        FlatSize(flat, 133.0477868423386, 93.0477868423386, 9760 - 16 * Math.PI + 256 * Ba90, 4, "closed tray");
        Assert.Equal("44 44 84 84", string.Join(" ", flat.Bends.Select(b => b.Length).OrderBy(x => x).Select(x => x.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))));
        // Mitre: the walls laid flat at their full extent (the outside face's), with the bevel said in the notes.
        s.New();
        Plate(s);
        Flange(s, TrayEdges, ("height", "20 mm"), ("corner", "Mitre"));
        var mitre = Flat(s, kernel)!;
        FlatSize(mitre, 133.0477868423386, 93.0477868423386, 4784 - 16 * Math.PI + 256 * Ba90 + 16 * (2 * (100 - Math.Sqrt(2) * 0.25) + 2 * (60 - Math.Sqrt(2) * 0.25)), 4, "mitre tray");
        Assert.True(mitre.Notes.Any(n => n.Contains("bevelled")), string.Join(" | ", mitre.Notes));
        // Unfold and Refold give the folded tray back.
        s.New();
        Plate(s);
        Flange(s, TrayEdges, ("height", "20 mm"));
        Ok(s.Call("feature.sheet_unfold", A(("name", "Unfold"))), s);
        Good(s);
        Ok(s.Call("feature.sheet_refold", A(("name", "Refold"))), s);
        Expect(s, kernel, folded, new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "unfolded and refolded");
    });

    [Test]
    public static void ADesignSavedBeforeKeepsItsCorner() => Kernels.ForEach((s, kernel) =>
    {
        // Saved by v188 (12ce048): the four-wall tray with the corner from before. Its flange has no Corner Type in the
        // file: it opens as Open and builds the body it was made as (ATrayOfFourFlangesWithOpenCorners: 21415.486...).
        s.Open(Path.Combine(AppContext.BaseDirectory, "Data", "sheet_tray_v188.apx"));
        var f = s.Doc.Features.OfType<SheetEdgeFlangeFeature>().Single();
        Assert.Equal(SheetCornerType.Open, f.Corner);
        Expect(s, kernel, 9568 + 286 * (Ring90 + 32), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "the v188 tray");
        Assert.True(f.DialogNote!.Contains("Corner Type Open (the corner from before)") && f.DialogNote.Contains("Choose Butt or Mitre"), f.DialogNote);
        // Saved again and opened, it stays Open; switching it to Butt closes the corners, and undo opens them again.
        string path = Path.Combine(Path.GetTempPath(), $"sheet_tray_{Guid.NewGuid():N}.apx");
        try { s.Save(path); s.Open(path); } finally { File.Delete(path); }
        f = s.Doc.Features.OfType<SheetEdgeFlangeFeature>().Single();
        Assert.Equal(SheetCornerType.Open, f.Corner, "saved again");
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "corner"), ("value", "Butt"))), s);
        Expect(s, kernel, ClosedTray(2, 0.25), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "switched to Butt");
        Assert.True(s.UndoStep());
        Expect(s, kernel, 9568 + 286 * (Ring90 + 32), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "undone");
        Assert.Equal(SheetCornerType.Open, s.Doc.Features.OfType<SheetEdgeFlangeFeature>().Single().Corner);
    });

    [Test]
    public static void CornersThatAreNotSquareAreClosedOrRefusedInWords() => Kernels.ForEach((s, kernel) =>
    {
        // A plate with a slanted end: (0, 0) (100, 0) (80, 40) (0, 40). The corner at (100, 0) is 63.4 degrees; the
        // bottom edge and the slanted one, flanged together, Butt and Mitre. And walls at 120 degrees on the tray's
        // corners. Each is a sound body of one solid that lies flat, or a refusal in words: never a wrong body.
        foreach (var (corner, angle, slanted) in new[] { ("Butt", "90 deg", true), ("Mitre", "90 deg", true), ("Butt", "120 deg", false), ("Mitre", "60 deg", false) })
        {
            s.New();
            Rule(s);
            if (slanted)
            {
                Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
                foreach (var (x1, y1, x2, y2) in new[] { (0.0, 0.0, 100.0, 0.0), (100.0, 0.0, 80.0, 40.0), (80.0, 40.0, 0.0, 40.0), (0.0, 40.0, 0.0, 0.0) })
                    Ok(s.Call("sketch.line", new { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 }), s);
                var sketch = s.ActiveSketchId!;
                Ok(s.Call("sketch.finish"), s);
                Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 0 }), s);
                Ok(s.Call("feature.sheet_flange", A(("rule", "Test"), ("name", "Plate"))), s);
                Pick(s, "X: 50, 0, 2");
                Ok(s.Call("select.edges", A(("kind", "line"), ("near", "90, 20, 2"), ("extend", true))), s);
                Ok(s.Call("feature.sheet_edge_flange", A(("height", "15 mm"), ("corner", corner), ("angle", angle))), s);
            }
            else
            {
                Plate(s);
                Flange(s, TrayEdges, ("height", "20 mm"), ("corner", corner), ("angle", angle));
            }
            string what = $"{corner} at {angle}{(slanted ? " on the slanted corner" : "")}";
            var f = s.Doc.Features.Last();
            if (f.Health == FeatureHealth.Error)
            {
                Assert.True(f.HealthMessage!.Contains("Corner Type Open"), $"{what}: refused, but not in words that say what to do: {f.HealthMessage}");
                continue;
            }
            Assert.True(s.Kernel.IsValid(Body(s), out var problem), $"{what}: the body is not sound: {problem}");
            Assert.Equal(1, s.Kernel.Solids(Body(s)).Count, $"{what}: one solid");
            Assert.True(((IDialogNote)f).DialogNote!.Contains("walls stand exactly 0.25 mm apart"), $"{what}: {((IDialogNote)f).DialogNote}");
            // Laid flat: one outline, or, for mitred walls that lean outward, a refusal in words. Such walls are cut on a
            // slant through their thickness, and their outer faces reach past the corner further than the bends unroll:
            // laid flat, the outer face of one would lie over the outer face of the other near the corner (about 0.15 mm²
            // at each of the four), so the part cannot be cut from one sheet as it is (it can be folded and welded).
            if (kernel == "mesh") continue;
            Ok(s.Call("select.none"), s);
            Ok(s.Call("feature.sheet_flat_pattern", A(("bodies", new List<string> { s.State.Bodies.First().Key }), ("name", "Flat"))), s);
            var ff = s.Doc.Features.Last();
            if (ff.Health == FeatureHealth.Error) Assert.True(corner == "Mitre" && angle == "60 deg" && ff.HealthMessage!.Contains("would overlap itself"), $"{what}: {ff.HealthMessage}");
            else Assert.Equal(1, s.State.FlatPatterns[ff.Id].Regions.Count, $"{what}: one flat outline");
        }
    });
}
