using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Core.Sheet;
using TarazedCad.Dxf;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Sheet metal, first session: the rule, Flange (a plate), Edge Flange (a bend and a wall on a straight edge) and the
/// Flat Pattern. Every number is worked out by hand in the comment beside it.
/// </summary>
/// <remarks>
/// <para>
/// The rule of these tests: thickness T = 2, inside bend radius R = 2, K-factor 0.44.
/// </para>
/// <para>
/// A 90 degree bend's section is a quarter ring from radius 2 to radius 4: (pi/4)(16 - 4) = 3 pi = 9.42477796 mm².
/// Laid flat the bend is a strip as wide as its allowance, angle × (R + K T) = (pi/2)(2 + 0.88) = 4.52389342 mm.
/// A bend of a square corner takes (R + T) tan 45° = 4 mm of the height measured to the outside corner, and 4 mm
/// of the plate when the wall is to stay inside the plate's old edge.
/// </para>
/// <para>
/// The mesh kernel has triangles only: it makes the folded bodies (to its own accuracy) and refuses the flat pattern,
/// which needs exact faces to read holes and outlines from.
/// </para>
/// </remarks>
public static partial class SheetMetalTests
{
    private static Dictionary<string, object?> A(params (string Key, object? Value)[] kv) => kv.ToDictionary(x => x.Key, x => x.Value);
    private static void Ok(OpStatus st, CadSession s) => Kernels.Ok(st, s);
    private static double Tol(string kernel) => kernel == "mesh" ? 2e-3 : 1e-9;

    private const double T = 2, R = 2, K = 0.44;
    /// <summary>The flat width of a 90 degree bend: (pi/2)(2 + 0.44 × 2) = 4.523893421169302.</summary>
    private static readonly double Ba90 = Math.PI / 2 * (R + K * T);
    /// <summary>The section of a 90 degree bend: 3 pi = 9.42477796076938 mm².</summary>
    private static readonly double Ring90 = 3 * Math.PI;

    private static void Rule(CadSession s, string thickness = "2 mm", string radius = "2 mm", string k = "0.44") =>
        Ok(s.Call("sheet.rule", A(("name", "Test"), ("thickness", thickness), ("bend_radius", radius), ("k_factor", k))), s);

    /// <summary>The rule and a plate w × h on XY with its corner at the origin: metal from z = 0 to z = 2, top face up.</summary>
    private static void Plate(CadSession s, double w = 100, double h = 60)
    {
        Rule(s);
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = w, Y2 = h }), s);
        var sketch = s.ActiveSketchId!;
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 0 }), s);
        Ok(s.Call("feature.sheet_flange", A(("rule", "Test"), ("name", "Plate"))), s);
        Good(s);
    }

    /// <summary>Selects straight edges, each "direction: x, y, z" (the edge of that direction nearest the point).</summary>
    private static void Pick(CadSession s, params string[] edges)
    {
        for (int i = 0; i < edges.Length; i++)
        {
            var part = edges[i].Split(':');
            Ok(s.Call("select.edges", A(("kind", part[0].Trim()), ("near", part[1].Trim()), ("extend", i > 0))), s);
        }
    }

    private static Feature Flange(CadSession s, string[] edges, params (string Key, object? Value)[] args)
    {
        Pick(s, edges);
        Ok(s.Call("feature.sheet_edge_flange", A(args)), s);
        return s.Doc.Features.Last();
    }

    private static void Good(CadSession s)
    {
        // (On the mesh kernel a flat pattern in the design is refused, which Flat() checks where it is made.)
        var bad = s.Doc.Features.Where(f => f.Health == FeatureHealth.Error && !(f is SheetFlatPatternFeature && f.HealthMessage!.Contains("needs exact faces"))).Select(f => f.Name + ": " + f.HealthMessage).ToList();
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
    }

    /// <summary>Everything the session reports while the action runs, one line each.</summary>
    private static string Said(CadSession s, Action action)
    {
        var lines = new List<string>();
        void Hear(ReportLevel level, string message) => lines.Add(message);
        s.Reported += Hear;
        try { action(); } finally { s.Reported -= Hear; }
        return string.Join("\n", lines);
    }

    private static Shape Body(CadSession s) => s.State.Bodies.First().Shape!;
    private static double Volume(CadSession s) => s.Kernel.MassProperties(Body(s)).Volume;

    private static void Expect(CadSession s, string kernel, double volume, Vec3d min, Vec3d max, string what)
    {
        Good(s);
        Assert.True(s.Kernel.IsValid(Body(s), out var problem), $"{what}: the body is not sound: {problem}");
        Assert.Equal(1, s.Kernel.Solids(Body(s)).Count, $"{what}: one solid");
        Assert.RelNear(volume, Volume(s), Tol(kernel), $"{what}: volume");
        var box = s.Kernel.Bounds(Body(s));
        double tol = kernel == "mesh" ? 5e-3 : 1e-7;   // the mesh kernel's arcs are chords
        Assert.True(Vec3d.Distance(box.Min, min) < tol && Vec3d.Distance(box.Max, max) < tol, $"{what}: bounds {box.Min} to {box.Max}, expected {min} to {max}");
    }

    /// <summary>
    /// Adds a Flat Pattern of the first body and returns it; on the mesh kernel checks the refusal and returns null.
    /// </summary>
    private static FlatPattern? Flat(CadSession s, string kernel, string name = "Flat")
    {
        Ok(s.Call("select.none"), s);
        Ok(s.Call("feature.sheet_flat_pattern", A(("bodies", new List<string> { s.State.Bodies.First().Key }), ("name", name))), s);
        var f = s.Doc.Features.Last();
        if (kernel == "mesh")
        {
            Assert.Equal(FeatureHealth.Error, f.Health);
            Assert.True(f.HealthMessage!.Contains("needs exact faces"), f.HealthMessage);
            return null;
        }
        Assert.True(f.Health != FeatureHealth.Error, $"{name}: {f.HealthMessage}");
        return s.State.FlatPatterns[f.Id];
    }

    private static void FlatSize(FlatPattern flat, double x, double y, double area, int bends, string what)
    {
        var size = flat.Bounds.Size;
        Assert.True(Math.Abs(size.X - x) < 1e-6 && Math.Abs(size.Y - y) < 1e-6, $"{what}: flat size {size.X:R} x {size.Y:R}, expected {x:R} x {y:R}");
        Assert.RelNear(area, flat.Area, 1e-9, $"{what}: flat area");
        Assert.Equal(bends, flat.Bends.Count, $"{what}: bend lines");
        Assert.Equal(1, flat.Regions.Count, $"{what}: one outline");
    }

    /// <summary>The circles of a flat pattern, as (x, y, radius), sorted by x.</summary>
    private static List<(double X, double Y, double R)> Circles(FlatPattern flat) =>
        flat.Regions.SelectMany(r => r.Holes).Where(h => h.Segments.Count == 1 && h.Segments[0] is CircleSeg2d)
            .Select(h => (CircleSeg2d)h.Segments[0]).Select(c => (c.Center.X, c.Center.Y, c.Radius)).OrderBy(c => c.X).ToList();

    // ------------------------------------------------------------------------------------------------------------------

    [Test]
    public static void ARuleIsKeptWithTheDesignAndItsNamesWorkInside() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel != "mesh") return;   // no geometry in this test
        Ok(s.Call("sheet.rule", A(("name", "Case 1.5"), ("thickness", "1.5 mm"), ("bend_radius", "thickness * 2"), ("k_factor", "0.4"))), s);
        var rule = s.Doc.SheetMetalRules.Single();
        var v = SheetRules.Resolve(rule, TarazedCad.Core.Eval.ParameterTable.Build(s.Doc));
        Assert.Near(1.5, v.Thickness, 1e-12);
        Assert.Near(3.0, v.BendRadius, 1e-12, "the rule's own thickness is a name inside the rule");
        Assert.Near(1.5 + 3.0, v.ReliefDepth, 1e-12, "thickness + bend_radius");
        // Allowance of a square bend: (pi/2)(3 + 0.4 × 1.5) = 5.654866776461628.
        Assert.Near(5.654866776461628, v.BendAllowance(Math.PI / 2, v.BendRadius), 1e-12);
        // A design parameter in a rule.
        Ok(s.Call("param.add", A(("name", "gauge"), ("expression", "3 mm"))), s);
        Ok(s.Call("sheet.rule", A(("name", "Case 1.5"), ("thickness", "gauge"))), s);
        Assert.Near(3.0, SheetRules.Resolve(s.Doc.SheetMetalRules.Single(), TarazedCad.Core.Eval.ParameterTable.Build(s.Doc)).Thickness, 1e-12);
        Assert.Equal("0.4", s.Doc.SheetMetalRules.Single().KFactor, "an empty field leaves the value as it is");
        // Refused, and nothing kept: a thickness of nothing, a K-factor outside 0..1.
        Assert.Equal(OpStatus.Cancelled, s.Call("sheet.rule", A(("name", "Case 1.5"), ("thickness", "0 mm"))));
        Assert.Equal(OpStatus.Cancelled, s.Call("sheet.rule", A(("name", "Case 1.5"), ("k_factor", "1.5"))));
        Assert.Equal("gauge", s.Doc.SheetMetalRules.Single().Thickness);
        // The relief is left alone unless it is asked for; a change that is refused changes nothing at all.
        Ok(s.Call("sheet.rule", A(("name", "Case 1.5"), ("relief", "Tear"))), s);
        Ok(s.Call("sheet.rule", A(("name", "Case 1.5"), ("tear_width", "0.3 mm"))), s);
        Assert.Equal(BendReliefKind.Tear, s.Doc.SheetMetalRules.Single().BendRelief);
        Assert.Equal(OpStatus.Cancelled, s.Call("sheet.rule", A(("name", "Case 1.5"), ("tear_width", "0.9 mm"), ("relief", "Rectangular"), ("bend_radius", "0 mm"))));
        Assert.Equal("0.3 mm", s.Doc.SheetMetalRules.Single().TearWidth);
        Assert.Equal(BendReliefKind.Tear, s.Doc.SheetMetalRules.Single().BendRelief);
        // A second rule, renamed, removed; undo brings it back; the file keeps the rules.
        Ok(s.Call("sheet.rule", A(("name", "Thin"), ("thickness", "0.8 mm"))), s);
        Ok(s.Call("sheet.rule", A(("name", "Thin"), ("rename_to", "Shim"))), s);
        Assert.Equal("Case 1.5, Shim", string.Join(", ", s.Doc.SheetMetalRules.Select(r => r.Name)));
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-test-{Guid.NewGuid():N}.apx");
        try
        {
            s.Save(path);
            Ok(s.Call("sheet.rule_remove", A(("name", "Shim"))), s);
            Assert.Equal(1, s.Doc.SheetMetalRules.Count);
            Assert.True(s.UndoStep());
            Assert.Equal(2, s.Doc.SheetMetalRules.Count);
            s.New();
            Assert.Equal(0, s.Doc.SheetMetalRules.Count);
            s.Open(path);
            Assert.Equal("Case 1.5, Shim", string.Join(", ", s.Doc.SheetMetalRules.Select(r => r.Name)));
            Assert.Equal("0.8 mm", s.Doc.SheetMetalRules[1].Thickness);
        }
        finally { File.Delete(path); }
    });

    [Test]
    public static void AFlangeIsAPlateOfTheRulesThickness() => Kernels.ForEach((s, kernel) =>
    {
        Plate(s);
        Expect(s, kernel, 100 * 60 * 2, new Vec3d(0, 0, 0), new Vec3d(100, 60, 2), "plate");
        Assert.True(s.State.Sheets.ContainsKey(s.State.Bodies.First().Key), "the body is a sheet metal body");
        // With no bend the flat pattern is the plate itself.
        var flat = Flat(s, kernel);
        if (flat != null) FlatSize(flat, 100, 60, 6000, 0, "plate");
    });

    [Test]
    public static void OneSquareFlange() => Kernels.ForEach((s, kernel) =>
    {
        // Height 30 to the outside corner, wall inside the plate's old edge: the plate is cut back 4 (to y = 56), the
        // bend rises from there, the wall is 30 - 4 = 26 long and its outside face is the plane y = 60.
        //   plate 100 × 56 × 2 = 11200;  bend 100 × 3 pi = 942.477796;  wall 100 × 26 × 2 = 5200
        //   volume 17342.4777960769
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"), ("name", "Lip"));
        Expect(s, kernel, 11200 + 100 * Ring90 + 5200, new Vec3d(0, 0, 0), new Vec3d(100, 60, 30), "one flange");
        Assert.Near(17342.4777960769, Volume(s), kernel == "mesh" ? 40 : 1e-7);
        var flat = Flat(s, kernel);
        if (flat == null) return;
        // Flat: 56 of plate, 4.523893421169302 of bend, 26 of wall = 86.5238934211693 long, 100 wide.
        FlatSize(flat, 100, 56 + Ba90 + 26, 100 * (56 + Ba90 + 26), 1, "one flange");
        Assert.Near(86.5238934211693, flat.Bounds.Size.Y, 1e-9);
        // The bend line is the middle of the strip: y = 56 + 4.523893421169302 / 2 = 58.261946710584651, from x = 0 to 100.
        var line = flat.Bends[0];
        Assert.True(line.Up, "the wall turns to the top face: an up bend");
        Assert.Near(58.261946710584651, line.A.Y, 1e-9); Assert.Near(58.261946710584651, line.B.Y, 1e-9);
        Assert.Near(100, Math.Abs(line.A.X - line.B.X), 1e-9);
        Assert.Near(Math.PI / 2, line.Angle, 1e-12); Assert.Near(2, line.Radius, 1e-12); Assert.Near(4.523893421169302, line.Allowance, 1e-12);
        var report = flat.Report();
        Assert.True(report.Contains("Flat size 100 x 86.524 mm") && report.Contains("up 90 deg") && report.Contains("allowance 4.5239 mm"), report);
        // The flat body: one more body, of the flat area times the thickness, lying beside the part and not on it.
        Assert.Equal(2, s.State.Bodies.Count);
        var flatBody = s.State.Bodies[1];
        Assert.RelNear(2 * 100 * (56 + Ba90 + 26), s.Kernel.MassProperties(flatBody.Shape!).Volume, 1e-9);
        var fb = s.Kernel.Bounds(flatBody.Shape!);
        Assert.True(fb.Min.X > 100 + 1 || fb.Min.Y > 60 + 1 || fb.Max.X < -1 || fb.Max.Y < -1, $"the flat body is beside the part: {fb.Min} to {fb.Max}");
        Assert.Near(2, fb.Size.Z, 1e-9);
    });

    [Test]
    public static void HeightDatumsAndPositions() => Kernels.ForEach((s, kernel) =>
    {
        // Height 30 measured from the inside corner, wall's INSIDE face on the old edge: the bend takes R tan 45° = 2
        // of each, so the plate is cut back 2 (to y = 58), the wall is 28 long, stands from y = 60 to 62 and reaches
        // z = 2 + 30 = 32.   volume 100 × 58 × 2 + 942.477796 + 100 × 28 × 2 = 18142.4777960769
        Plate(s);
        var f = Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"), ("datum", "Inner"), ("position", "MaterialOutside"));
        Expect(s, kernel, 11600 + 100 * Ring90 + 5600, new Vec3d(0, 0, 0), new Vec3d(100, 62, 32), "inner, material outside");
        // The same wall with the bend beginning at the old edge: nothing is cut from the plate; everything moves out 2.
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "position"), ("value", "BendOutside"))), s);
        Expect(s, kernel, 12000 + 100 * Ring90 + 5600, new Vec3d(0, 0, 0), new Vec3d(100, 64, 32), "inner, bend outside");
        // Height as the flat wall alone: 20 of wall, top at z = 4 + 20.
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "datum"), ("value", "Bend"))), s);
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "height"), ("value", "20 mm"))), s);
        Expect(s, kernel, 12000 + 100 * Ring90 + 4000, new Vec3d(0, 0, 0), new Vec3d(100, 64, 24), "from the bend, bend outside");
        var flat = Flat(s, kernel);
        if (flat != null) FlatSize(flat, 100, 60 + Ba90 + 20, 100 * (60 + Ba90 + 20), 1, "from the bend");
    });

    [Test]
    public static void AnglesOtherThanSquare() => Kernels.ForEach((s, kernel) =>
    {
        // Bend at the old edge, 20 of wall past the bend, turned by A. Section of the bend: (A/2)(4² - 2²) = 6 A.
        //   volume = 12000 + 600 A + 4000;   flat length = 60 + 2.88 A + 20
        //   A = 45°:  16471.2388980385,  82.261946710584651        A = 135°: 17413.7166941154,  86.785840131753953
        // 45°: the wall's far end is at y = 60 + 4 sin45 + 20 cos45 = 76.9705627, its top at z = 4 - 2 cos45 ... the
        // highest point is the far end of the wall's inner face: z = 4 - 2 cos 45° + 20 sin 45° = 16.7279220613579.
        Plate(s);
        var f = Flange(s, new[] { "X: 50, 60, 2" }, ("height", "20 mm"), ("datum", "Bend"), ("position", "BendOutside"), ("angle", "45 deg"));
        double c = Math.Sqrt(0.5);
        Expect(s, kernel, 16000 + 600 * Math.PI / 4, new Vec3d(0, 0, 0), new Vec3d(100, 60 + 4 * c + 20 * c, 4 - 2 * c + 20 * c), "45 degrees");
        Assert.Near(16471.2388980385, Volume(s), kernel == "mesh" ? 40 : 1e-7);
        var flat = Flat(s, kernel, "Flat45");
        if (flat != null) { FlatSize(flat, 100, 82.261946710584651, 8226.1946710584651, 1, "45 degrees"); Assert.Near(Math.PI / 4, flat.Bends[0].Angle, 1e-12); }
        // 135°: the wall leans back over the plate. The highest point is the far end of its OUTSIDE face:
        // z = 4 + 4 cos 45° + 20 sin 45° = 20.9705627484771; the bend's outside reaches y = 60 + 4 (the outside radius).
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "angle"), ("value", "135 deg"))), s);
        Expect(s, kernel, 16000 + 600 * 3 * Math.PI / 4, new Vec3d(0, 0, 0), new Vec3d(100, 64, 4 + 4 * c + 20 * c), "135 degrees");
        Assert.Near(17413.7166941154, Volume(s), kernel == "mesh" ? 40 : 1e-7);
        if (kernel != "mesh")
        {
            var again = s.State.FlatPatterns.Values.Single();
            FlatSize(again, 100, 86.785840131753953, 8678.5840131753953, 1, "135 degrees");
        }
        // Angles outside 1..179 are refused in words.
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "angle"), ("value", "180 deg"))), s);
        Assert.Equal(FeatureHealth.Error, f.Health);
        Assert.Equal("The angle must lie between 1 and 179 degrees.", s.Doc.Features.First(x => x.Id == f.Id).HealthMessage);
    });

    [Test]
    public static void AFlangeTurnedDownAndABendRadiusOfItsOwn() => Kernels.ForEach((s, kernel) =>
    {
        // Flip: the wall goes to the plate's bottom face. The outside corner is then on the top face (z = 2), the wall
        // ends 30 below it: z = -28. Same metal as the wall turned up.
        Plate(s);
        var f = Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"), ("flip", true));
        Expect(s, kernel, 11200 + 100 * Ring90 + 5200, new Vec3d(0, 0, -28), new Vec3d(100, 60, 2), "turned down");
        var flat = Flat(s, kernel);
        if (flat != null)
        {
            FlatSize(flat, 100, 56 + Ba90 + 26, 100 * (56 + Ba90 + 26), 1, "turned down");
            Assert.False(flat.Bends[0].Up, "a down bend");
            Assert.True(flat.Report().Contains("down 90 deg"), flat.Report());
        }
        // A radius of 5 for this bend alone: setback (5 + 2) = 7, wall 23, ring (pi/4)(49 - 25) = 6 pi.
        //   volume 100 × 53 × 2 + 100 × 6 pi + 100 × 23 × 2 = 17084.9555921539;  allowance (pi/2)(5 + 0.88) = 9.236282401553991
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "rule_radius"), ("value", "false"))), s);
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "bend_radius"), ("value", "5 mm"))), s);
        Expect(s, kernel, 10600 + 600 * Math.PI + 4600, new Vec3d(0, 0, -28), new Vec3d(100, 60, 2), "radius 5");
        if (kernel != "mesh")
        {
            var again = s.State.FlatPatterns.Values.Single();
            Assert.Near(53 + 9.236282401553991 + 23, again.Bounds.Size.Y, 1e-9);
            Assert.Near(5, again.Bends[0].Radius, 1e-12);
        }
    });

    [Test]
    public static void ATrayOfFourFlangesWithOpenCorners() => Kernels.ForEach((s, kernel) =>
    {
        // Four flanges, 20 high, in one feature. Each takes 4 of the plate: the base is 92 × 52. At a corner each
        // wall stops the corner gap (0.25) short of the corner of the base, so the walls are 91.5 and 51.5 long and
        // do not touch.
        //   one millimetre of flange: 3 pi + 16 × 2 = 41.42477796076938 mm³
        //   volume 92 × 52 × 2 + 2 (91.5 + 51.5) × 41.42477796076938 = 9568 + 11847.486496780043 = 21415.486496780043
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2", "X: 50, 0, 2", "Y: 0, 30, 2", "Y: 100, 30, 2" }, ("height", "20 mm"), ("name", "Walls"), ("corner", "Open"));
        Expect(s, kernel, 9568 + 286 * (Ring90 + 32), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "tray");
        Assert.Near(21415.486496780043, Volume(s), kernel == "mesh" ? 60 : 1e-7);
        var flat = Flat(s, kernel);
        if (flat == null) return;
        // Flat: 92 + 2 (4.523893421169302 + 16) = 133.0477868423386 by 52 + 41.0477868423386 = 93.0477868423386;
        // area 92 × 52 + 286 × 20.523893421169302 = 10653.83351845442. Four bend lines, all up.
        FlatSize(flat, 133.0477868423386, 93.0477868423386, 10653.83351845442, 4, "tray");
        Assert.True(flat.Bends.All(b => b.Up));
        Assert.Equal("51.5 51.5 91.5 91.5", string.Join(" ", flat.Bends.Select(b => Vec2d.Distance(b.A, b.B)).OrderBy(x => x).Select(x => x.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))));
    });

    [Test]
    public static void TwoFlangesAtACornerAndATrayMadeInTwoSteps() => Kernels.ForEach((s, kernel) =>
    {
        // Two flanges at the corner (100, 60): the base is 96 × 56; the walls stop 0.25 short of its corner:
        // 95.75 and 55.75 long.   volume 96 × 56 × 2 + 151.5 × 41.42477796076938 = 17027.853861056561
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2", "Y: 100, 30, 2" }, ("height", "20 mm"), ("corner", "Open"));
        Expect(s, kernel, 10752 + 151.5 * (Ring90 + 32), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "two flanges");
        Assert.Near(17027.853861056561, Volume(s), kernel == "mesh" ? 60 : 1e-7);
        // A wider gap moves both walls: 4 mm → 92 and 52 long: 10752 + 144 × 41.42477796076938 = 16717.168026350791.
        Ok(s.Call("timeline.set_property", A(("feature", s.Doc.Features.Last().Name), ("property", "corner_gap"), ("value", "4 mm"))), s);
        Expect(s, kernel, 10752 + 144 * (Ring90 + 32), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "gap 4");

        // In two steps: first the two long walls over the whole 100, then the two short ones on what is left of the
        // base's ends (52 long, between the first bends): they stop the gap short of the first bends, 51.5 long.
        //   base 92 × 52 × 2 = 9568;  walls (200 + 103) × 41.42477796076938 = 12551.707722113122;  22119.707722113122
        s.New();
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2", "X: 50, 0, 2" }, ("height", "20 mm"), ("name", "Long"), ("corner", "Open"));
        Flange(s, new[] { "Y: 0, 30, 2", "Y: 100, 30, 2" }, ("height", "20 mm"), ("name", "Short"), ("corner", "Open"));
        Expect(s, kernel, 9568 + 303 * (Ring90 + 32), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "tray in two steps");
        var flat = Flat(s, kernel);
        // Flat area 92 × 52 + 303 × 20.523893421169302 = 11002.739706614299.
        if (flat != null) FlatSize(flat, 133.0477868423386, 93.0477868423386, 11002.739706614299, 4, "tray in two steps");
    });

    [Test]
    public static void AFlangeOnAFlange() => Kernels.ForEach((s, kernel) =>
    {
        // A channel: a wall 30 high on the back edge, then a lip 15 on the wall's top edge, picked on the wall's
        // inside face (y = 58), so it turns back over the plate. The first wall is cut back 4 (to z = 26), the lip's
        // top face is z = 30 and it reaches y = 60 - 15 = 45.
        //   plate 11200, bend 942.477796, wall 100 × (26 - 4) × 2 = 4400, bend 942.477796, lip 100 × 11 × 2 = 2200
        //   volume 19684.955592153876;  flat 56 + 4.5239 + 22 + 4.5239 + 11 = 98.0477868423386
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"), ("name", "Wall"));
        Flange(s, new[] { "X: 50, 58, 30" }, ("height", "15 mm"), ("name", "Lip"));
        Expect(s, kernel, 11200 + 4400 + 2200 + 200 * Ring90, new Vec3d(0, 0, 0), new Vec3d(100, 60, 30), "channel");
        var flat = Flat(s, kernel);
        if (flat != null)
        {
            FlatSize(flat, 100, 98.0477868423386, 9804.77868423386, 2, "channel");
            Assert.True(flat.Bends.All(b => b.Up), "both bends turn the same way");
        }
        // A Z: the lip picked on the wall's outside face (y = 60) turns away from the plate. Outside corner at y = 58,
        // lip to y = 58 + 15 = 73. The same metal; the second bend is a down bend.
        s.New();
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"), ("name", "Wall"));
        Flange(s, new[] { "X: 50, 60, 30" }, ("height", "15 mm"), ("name", "Lip"));
        Expect(s, kernel, 11200 + 4400 + 2200 + 200 * Ring90, new Vec3d(0, 0, 0), new Vec3d(100, 73, 30), "Z");
        flat = Flat(s, kernel);
        if (flat != null)
        {
            FlatSize(flat, 100, 98.0477868423386, 9804.77868423386, 2, "Z");
            Assert.Equal("up down", string.Join(" ", flat.Bends.OrderBy(b => b.A.Y).Select(b => b.Up ? "up" : "down")));
        }
    });

    [Test]
    public static void ANarrowFlangeGetsBendRelief() => Kernels.ForEach((s, kernel) =>
    {
        // A flange 40 wide in the middle of the 100 edge (x = 30 to 70), 20 high. The plate is cut back 4 under it,
        // and beside it a relief notch of the rule: 2 wide (the thickness), 4 deep (thickness + radius).
        //   volume 12000 - 44 × 4 × 2 + 40 × 41.42477796076938 = 13304.991118430775
        Plate(s);
        var f = Flange(s, new[] { "X: 50, 60, 2" }, ("height", "20 mm"), ("width_mode", "Centered"), ("width", "40 mm"));
        Expect(s, kernel, 12000 - 352 + 40 * (Ring90 + 32), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "narrow, rectangular relief");
        var flat = Flat(s, kernel);
        // Flat: the plate less the notch (6000 - 176) and 40 × (4.5239 + 16); 60 of plate stays beside the flange,
        // the flange reaches 56 + 20.5239 = 76.5238934211693.
        if (flat != null) FlatSize(flat, 100, 76.5238934211693, 5824 + 40 * (Ba90 + 16), 1, "narrow");
        // A tear instead: a slit 0.25 wide, as deep as the plate is cut back (4).
        //   volume 12000 - 40.5 × 4 × 2 + 1656.9911184307752 = 13332.991118430775
        Ok(s.Call("sheet.rule", A(("name", "Test"), ("relief", "Tear"))), s);
        Expect(s, kernel, 12000 - 324 + 40 * (Ring90 + 32), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "narrow, tear relief");
        // By offsets, 10 from the start and 30 from the end of the edge: 60 wide.
        //   volume 12000 - 60.5 × 4 × 2 + 60 × 41.42477796076938 = 14001.486677646163
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "width_mode"), ("value", "Offsets"))), s);
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "start_offset"), ("value", "10 mm"))), s);
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "end_offset"), ("value", "30 mm"))), s);
        Expect(s, kernel, 12000 - 484 + 60 * (Ring90 + 32), new Vec3d(0, 0, 0), new Vec3d(100, 60, 20), "offsets");
        // The bend beginning at the edge needs no relief: nothing is cut.   12000 + 60 × 41.42477796076938
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "position"), ("value", "BendOutside"))), s);
        Expect(s, kernel, 12000 + 60 * (Ring90 + 32), new Vec3d(0, 0, 0), new Vec3d(100, 64, 20), "bend outside, no relief");
        // A width that does not fit the edge is refused in words.
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "width_mode"), ("value", "Centered"))), s);
        Ok(s.Call("timeline.set_property", A(("feature", f.Name), ("property", "width"), ("value", "140 mm"))), s);
        Assert.Equal("A width of 140 mm does not fit the edge (100 mm long).", s.Doc.Features.First(x => x.Id == f.Id).HealthMessage);
    });

    [Test]
    public static void HolesLandWhereTheyBelongInTheFlatPattern() => Kernels.ForEach((s, kernel) =>
    {
        // One square flange (the wall's inside face is y = 58, the bend ends at z = 4). A hole of 8 through the base
        // at (30, 20); a hole of 6 through the wall at x = 50, z = 17, which is 13 up the wall from the bend.
        //   flat: (30, 20) radius 4;   (50, 56 + 4.523893421169302 + 13 = 73.5238934211693) radius 3
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        Ok(s.Call("feature.cylinder", A(("x", "30 mm"), ("y", "20 mm"), ("z", "-1 mm"), ("diameter", "8 mm"), ("height", "4 mm"), ("operation", "Cut"), ("name", "Base Hole"))), s);
        Ok(s.Call("feature.cylinder", A(("x", "50 mm"), ("y", "55 mm"), ("z", "17 mm"), ("axis", "Y"), ("diameter", "6 mm"), ("height", "10 mm"), ("operation", "Cut"), ("name", "Wall Hole"))), s);
        Good(s);
        Assert.RelNear(17342.4777960769 - 2 * Math.PI * 16 - 2 * Math.PI * 9, Volume(s), kernel == "mesh" ? 3e-3 : 1e-9);
        var flat = Flat(s, kernel);
        if (flat == null) return;
        FlatSize(flat, 100, 86.5238934211693, 8652.38934211693 - Math.PI * 16 - Math.PI * 9, 1, "holes");
        var holes = Circles(flat);
        Assert.Equal(2, holes.Count);
        Assert.True(Math.Abs(holes[0].X - 30) < 1e-7 && Math.Abs(holes[0].Y - 20) < 1e-7 && Math.Abs(holes[0].R - 4) < 1e-7, $"base hole {holes[0]}");
        Assert.True(Math.Abs(holes[1].X - 50) < 1e-7 && Math.Abs(holes[1].Y - 73.5238934211693) < 1e-7 && Math.Abs(holes[1].R - 3) < 1e-7, $"wall hole {holes[1]}");
        Assert.Empty(flat.Notes);
        // A hole made BEFORE the flange is carried the same way.
        s.New();
        Plate(s);
        Ok(s.Call("feature.cylinder", A(("x", "30 mm"), ("y", "20 mm"), ("z", "-1 mm"), ("diameter", "8 mm"), ("height", "4 mm"), ("operation", "Cut"))), s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        flat = Flat(s, kernel)!;
        Assert.Equal(1, Circles(flat).Count);
        Assert.Near(8652.38934211693 - Math.PI * 16, flat.Area, 1e-6);
    });

    [Test]
    public static void WhatIsNotCutThroughIsShownAsWhatIsCutThroughAndSaid() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;   // no flat pattern on triangles
        // A hole of 8 at (30, 20) with a counterbore of 14, 1 deep, from the top; a pocket of 10, 1 deep, at (70, 20)
        // that goes nowhere; a countersink (a cone cut from the top) on a hole of 5 at (50, 40).
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        Ok(s.Call("feature.cylinder", A(("x", "30 mm"), ("y", "20 mm"), ("z", "-1 mm"), ("diameter", "8 mm"), ("height", "4 mm"), ("operation", "Cut"))), s);
        Ok(s.Call("feature.cylinder", A(("x", "30 mm"), ("y", "20 mm"), ("z", "1 mm"), ("diameter", "14 mm"), ("height", "4 mm"), ("operation", "Cut"), ("name", "Counterbore"))), s);
        Ok(s.Call("feature.cylinder", A(("x", "70 mm"), ("y", "20 mm"), ("z", "1 mm"), ("diameter", "10 mm"), ("height", "4 mm"), ("operation", "Cut"), ("name", "Pocket"))), s);
        Ok(s.Call("feature.cylinder", A(("x", "50 mm"), ("y", "40 mm"), ("z", "-1 mm"), ("diameter", "5 mm"), ("height", "4 mm"), ("operation", "Cut"))), s);
        Ok(s.Call("feature.cone", A(("x", "50 mm"), ("y", "40 mm"), ("z", "1 mm"), ("base_diameter", "5 mm"), ("top_diameter", "7 mm"), ("height", "1 mm"), ("operation", "Cut"), ("name", "Countersink"))), s);
        Good(s);
        var flat = Flat(s, kernel)!;
        // The pattern: the outline and the two THROUGH holes (8 and 5); the counterbore, the cone and the pocket are
        // not in it, and the report says so.
        var holes = Circles(flat);
        Assert.Equal("30,20,4 50,40,2.5", string.Join(" ", holes.Select(h => FormattableString.Invariant($"{h.X:0.###},{h.Y:0.###},{h.R:0.###}"))));
        Assert.Near(8652.38934211693 - Math.PI * 16 - Math.PI * 6.25, flat.Area, 1e-6);
        Assert.Equal(2, flat.Notes.Count, string.Join(" | ", flat.Notes));
        Assert.Equal("2 holes are wider on one face (countersunk, counterbored or bevelled): shown as their through holes.", flat.Notes[0]);
        Assert.Equal("1 pocket that does not go through is not shown.", flat.Notes[1]);
        Assert.True(flat.Report().Contains("shown as their through holes"));
        var f = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Warning, f.Health, "the feature carries the notes as a warning");
        Assert.True(f.HealthMessage!.Contains("through holes") && f.HealthMessage.Contains("pocket"), f.HealthMessage);

        // A bevel along a free edge of the plate: shown at the plate's full extent, and said.
        s.New();
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        Pick(s, "X: 50, 0, 2");
        Ok(s.Call("feature.chamfer", A(("distance", "0.5 mm"))), s);
        Good(s);
        flat = Flat(s, kernel)!;
        FlatSize(flat, 100, 86.5238934211693, 8652.38934211693, 1, "bevelled edge");
        Assert.True(flat.Notes.Single().Contains("shown at its full extent"), flat.Notes.Single());
    });

    [Test]
    public static void WhatCannotBeLaidFlatIsRefusedInWords() => Kernels.ForEach((s, kernel) =>
    {
        // A body no sheet feature made.
        Kernels.Block(s, 30, 20, "10 mm");
        Ok(s.Call("feature.sheet_flat_pattern", A(("bodies", new List<string> { s.State.Bodies.First().Key }))), s);
        var f = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Error, f.Health);
        Assert.True(f.HealthMessage!.Contains("is not a sheet metal body, so it has no flat pattern"), f.HealthMessage);
        // ... and an edge flange on it.
        Pick(s, "X: 15, 20, 10");
        Ok(s.Call("feature.sheet_edge_flange", A(("height", "20 mm"))), s);
        f = s.Doc.Features.Last();
        Assert.True(f.Health == FeatureHealth.Error && f.HealthMessage!.Contains("is not a sheet metal body"), f.HealthMessage);
        // With no sheet body at all and nothing picked.
        Ok(s.Call("select.none"), s);
        Ok(s.Call("feature.sheet_flat_pattern"), s);
        Assert.True(s.Doc.Features.Last().HealthMessage!.StartsWith("There is no sheet metal body to lay flat."), s.Doc.Features.Last().HealthMessage);

        // A lump joined on top of the plate.
        s.New();
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        Ok(s.Call("feature.box", A(("x", "30 mm"), ("y", "10 mm"), ("z", "2 mm"), ("length", "10 mm"), ("width", "10 mm"), ("height", "5 mm"), ("operation", "Join"), ("name", "Lump"))), s);
        Good(s);
        if (kernel != "mesh")
        {
            Ok(s.Call("feature.sheet_flat_pattern"), s);
            f = s.Doc.Features.Last();
            Assert.Equal(FeatureHealth.Error, f.Health);
            Assert.True(f.HealthMessage!.Contains("cannot be laid flat") && f.HealthMessage.Contains("is neither a plate, a bend, nor a cut within a plate's thickness"), f.HealthMessage);
            Assert.Equal(1, s.State.Bodies.Count, "no flat body from a refusal");
        }

        // A cut in a bend that cannot be laid flat exactly: a round hole on the bend, and a cut with slanted walls
        // (their edges on the bend are not straight lines when the bend is unrolled).
        s.New();
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        Ok(s.Call("feature.cylinder", A(("x", "50 mm"), ("y", "58 mm"), ("z", "-1 mm"), ("diameter", "6 mm"), ("height", "12 mm"), ("operation", "Cut"), ("name", "Hole On The Bend"))), s);
        Good(s);
        if (kernel != "mesh")
        {
            Ok(s.Call("feature.sheet_flat_pattern"), s);
            f = s.Doc.Features.Last();
            Assert.Equal(FeatureHealth.Error, f.Health);
            Assert.True(f.HealthMessage!.Contains("cuts into the bend made by '") && f.HealthMessage.Contains("a round hole or a curved cut on a bend is not"), f.HealthMessage);
        }
        s.New();
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.polygon", new { X = 50.0, Y = 58.0, Radius = 8.0, Sides = 3 }), s);
        var slant = s.ActiveSketchId!;
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new { Kind = "Profile", Key = slant, Index = 0 }), s);
        Ok(s.Call("feature.extrude", A(("extent", "Symmetric"), ("distance", "40 mm"), ("operation", "Cut"), ("name", "Slanted Cut"))), s);
        Good(s);
        if (kernel != "mesh")
        {
            Ok(s.Call("select.none"), s);
            Ok(s.Call("feature.sheet_flat_pattern"), s);
            f = s.Doc.Features.Last();
            Assert.Equal(FeatureHealth.Error, f.Health);
            Assert.True(f.HealthMessage!.Contains("at a slant or along a curve"), f.HealthMessage);
        }

        // Edges an edge flange cannot take: a round one, one where a bend begins, one across the thickness.
        s.New();
        Plate(s);
        Ok(s.Call("feature.cylinder", A(("x", "30 mm"), ("y", "20 mm"), ("z", "-1 mm"), ("diameter", "8 mm"), ("height", "4 mm"), ("operation", "Cut"))), s);
        Ok(s.Call("select.edges", A(("kind", "circular"), ("near", "30, 20, 2"))), s);
        Ok(s.Call("feature.sheet_edge_flange", A(("height", "20 mm"))), s);
        Assert.Equal("An edge flange needs a straight edge. (Flanges on curved edges are not done yet.)", s.Doc.Features.Last().HealthMessage);
        Pick(s, "Z: 0, 0, 1");
        Ok(s.Call("feature.sheet_edge_flange", A(("height", "20 mm"))), s);
        Assert.True(s.Doc.Features.Last().HealthMessage!.StartsWith("Pick an edge where a plate's big face meets its side"), s.Doc.Features.Last().HealthMessage);
        // Too little height for the bend: 3 mm to the outside corner, of which the bend alone takes 4.
        Pick(s, "X: 50, 60, 2");
        Ok(s.Call("feature.sheet_edge_flange", A(("height", "3 mm"))), s);
        Assert.True(s.Doc.Features.Last().HealthMessage!.StartsWith("A height of 3 mm is less than the bend itself takes (4 mm"), s.Doc.Features.Last().HealthMessage);
        // A lip that would run into the wall opposite: in a channel 18 wide outside, a lip 17 long from the back wall
        // would end at y = 1, inside the front wall (y = 0 to 2).
        s.New();
        Plate(s, 100, 18);
        Flange(s, new[] { "X: 50, 18, 2", "X: 50, 0, 2" }, ("height", "30 mm"));
        Good(s);
        Pick(s, "X: 50, 16, 30");
        Ok(s.Call("feature.sheet_edge_flange", A(("height", "17 mm"))), s);
        Assert.True(s.Doc.Features.Last().Health == FeatureHealth.Error && s.Doc.Features.Last().HealthMessage!.StartsWith("The flange runs into the part"), s.Doc.Features.Last().HealthMessage);
    });

    [Test]
    public static void CutsAcrossABendAreLaidFlat() => Kernels.ForEach((s, kernel) =>
    {
        // One square flange on the back edge of the 100 x 60 plate, 30 high. In section (y, z): the plate runs to
        // y = 56, the bend turns about (56, 4) from there up to the wall, whose inside face is y = 58 and which begins
        // at z = 4. Laid flat: plate to y = 56, the bend's strip 4.523893421169302 wide, then 26 of wall.
        //
        // A SLOT over the bend: a box x 45..55, y 53..63, z -1..11 takes 3 mm of plate, the whole bend and 7 mm of
        // wall, 10 wide.
        //   folded: 17342.4777960769 - 10 x (3 x 2 + 3 pi + 7 x 2) = 17048.2300164692
        //   flat: a hole x 45..55, y 53..(56 + 4.523893421169302 + 7 = 67.5238934211693)
        //         area 8652.38934211693 - 10 x 14.523893421169302 = 8507.15040790524
        //         the bend line in two pieces, 0..45 and 55..100, at y = 58.26194671058465: 90 mm folded
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        Ok(s.Call("feature.box", A(("x", "50 mm"), ("y", "58 mm"), ("z", "-1 mm"), ("length", "10 mm"), ("width", "10 mm"), ("height", "12 mm"), ("operation", "Cut"), ("name", "Slot"))), s);
        Good(s);
        Assert.RelNear(17342.4777960769 - 10 * (6 + Ring90 + 14), Volume(s), kernel == "mesh" ? 3e-3 : 1e-9, "slot: folded volume");
        var flat = Flat(s, kernel);
        if (flat == null) return;
        FlatSize(flat, 100, 86.5238934211693, 8652.38934211693 - 10 * (3 + Ba90 + 7), 1, "slot over a bend");
        Assert.Equal(1, flat.Regions[0].Holes.Count, "the slot is one hole");
        var hole = flat.Regions[0].Holes[0].Bounds();
        Assert.True(Vec2d.Distance(hole.Min, new Vec2d(45, 53)) < 1e-7 && Vec2d.Distance(hole.Max, new Vec2d(55, 56 + Ba90 + 7)) < 1e-7, $"slot {hole.Min} to {hole.Max}");
        Assert.Equal(2, flat.Bends[0].Pieces.Count, "the bend line is in two pieces");
        Assert.Near(90, flat.Bends[0].Length, 1e-7);
        var first = flat.Bends[0].Pieces.OrderBy(q => Math.Min(q.A.X, q.B.X)).First();
        Assert.True(Math.Abs(Math.Min(first.A.X, first.B.X)) < 1e-7 && Math.Abs(Math.Max(first.A.X, first.B.X) - 45) < 1e-7 && Math.Abs(first.A.Y - (56 + Ba90 / 2)) < 1e-7, $"first piece {first.A} to {first.B}");
        Assert.Empty(flat.Notes);
        Assert.True(flat.Report().Contains("90 mm long in 2 pieces"), flat.Report());
        // The cutting drawing has the line in its two pieces.
        string path = Path.Combine(Path.GetTempPath(), $"tarazed-slot-{Guid.NewGuid():N}.dxf");
        try
        {
            Ok(s.Call("export.flat_pattern", A(("file_path", path))), s);
            var text = File.ReadAllText(path);
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, "\nLINE\r?\n(?:.*\r?\n){1,12}?BEND_UP").Count, "two bend lines in the DXF");
        }
        finally { if (File.Exists(path)) File.Delete(path); }

        // A NOTCH at the bend's end, the whole height: a box x -1..10, y 50..61, z -1..40 takes the plate's corner
        // (6 deep), 10 mm of the bend and 10 mm of the wall.
        //   flat: 8652.38934211693 - 10 x (6 + 4.523893421169302 + 26) = 8287.15040790524, one outline, no hole;
        //         the bend line 10..100: 90 mm
        s.New();
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        Ok(s.Call("feature.box", A(("x", "4.5 mm"), ("y", "55.5 mm"), ("z", "-1 mm"), ("length", "11 mm"), ("width", "11 mm"), ("height", "41 mm"), ("operation", "Cut"), ("name", "Notch"))), s);
        Good(s);
        flat = Flat(s, kernel)!;
        FlatSize(flat, 100, 86.5238934211693, 8652.38934211693 - 10 * (6 + Ba90 + 26), 1, "notch at a bend's end");
        Assert.Equal(0, flat.Regions[0].Holes.Count);
        Assert.Equal(1, flat.Bends[0].Pieces.Count);
        Assert.Near(90, flat.Bends[0].Length, 1e-7);
        Assert.Empty(flat.Notes);

        // A cut that ends INSIDE the bend, not square through the sheet: a box x 45..55, y 50..61, z -1..3 takes the
        // plate to the bend and the bend's lower part. Its top, z = 3, meets the bend's inside face (radius 2 about
        // z = 4) at 60 degrees round the bend and its outside face (radius 4) at acos(1/4) = 75.52 degrees. The flat
        // pattern shows the metal that is there on either face: from 60 degrees on. Said in a note.
        //   flat: the slot runs y 50..(56 + 60/90 x 4.523893421169302 = 59.0159289474462)
        //         area 8652.38934211693 - 10 x 9.0159289474462 = 8562.23005264247
        s.New();
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        Ok(s.Call("feature.box", A(("x", "50 mm"), ("y", "55.5 mm"), ("z", "-1 mm"), ("length", "10 mm"), ("width", "11 mm"), ("height", "4 mm"), ("operation", "Cut"), ("name", "Half Cut"))), s);
        Good(s);
        flat = Flat(s, kernel)!;
        FlatSize(flat, 100, 86.5238934211693, 8652.38934211693 - 10 * (6 + Ba90 * 2 / 3), 1, "a cut that ends in the bend");
        Assert.True(flat.Notes.Any(n => n.Contains("not square through the sheet")), string.Join(" | ", flat.Notes));
        Assert.Equal(2, flat.Bends[0].Pieces.Count, "the middle of the bend is cut there");
    });

    [Test]
    public static void BendLinesLieOnTheFlatBodyAndAnOpenOutlineNamesContourFlange() => Kernels.ForEach((s, kernel) =>
    {
        // The flat pattern knows which body it made and where the pattern lies on it, so the 3D view can draw the
        // bend line there: for one square flange the line runs x 0..100 at y = 58.26194671058465 of the pattern, on
        // the flat body's top face (z = 2, the first plate's top), and the flat body lies beside the part.
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        var flat = Flat(s, kernel);
        if (flat != null)
        {
            var body = s.State.Body(flat.FlatBodyKey);
            Assert.True(body != null, "the pattern names its flat body");
            var box = s.Kernel.Bounds(body!.Shape!);
            var line = flat.Bends[0].Pieces[0];
            Vec3d a = flat.Placed.PointAt(line.A), b = flat.Placed.PointAt(line.B);
            Assert.True(Math.Abs(a.Z - 2) < 1e-9 && Math.Abs(b.Z - 2) < 1e-9, "on the top face");
            Assert.True(Math.Abs(Math.Min(a.X, b.X) - box.Min.X) < 1e-7 && Math.Abs(Math.Max(a.X, b.X) - box.Max.X) < 1e-7, $"across the blank: {a} to {b}, blank {box.Min} to {box.Max}");
            Assert.True(Math.Abs(a.Y - box.Min.Y - (56 + Ba90 / 2)) < 1e-7, $"at the middle of the bend's strip: {a.Y - box.Min.Y}");
            Assert.True(box.Min.X > 100, "beside the folded part");
        }
        // An open outline has no closed region to pick: the flange says what it needs and names the tool for it.
        s.New();
        Rule(s);
        Ok(s.Call("select.none"), s);
        var said = Said(s, () => s.Call("feature.sheet_flange", A(("rule", "Test"))));
        Assert.True(said.Contains("An open outline, the part seen from the side, is for Contour Flange."), said);
    });

    [Test]
    public static void ChangingTheRuleRemakesEverything() => Kernels.ForEach((s, kernel) =>
    {
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        var flat = Flat(s, kernel);
        // Thickness 3, radius still 2: the bend takes 5; plate 100 × 55 × 3, ring (pi/4)(25 - 4) = 5.25 pi, wall 25 × 3.
        //   volume 16500 + 525 pi + 7500 = 25649.336143134641;  allowance (pi/2)(2 + 1.32) = 5.215043804959056
        Ok(s.Call("sheet.rule", A(("name", "Test"), ("thickness", "3 mm"))), s);
        Good(s);
        Assert.RelNear(25649.336143134641, Volume(s), Tol(kernel));
        var box = s.Kernel.Bounds(Body(s));
        Assert.Near(3, box.Min.Z + 3, 1e-6); Assert.Near(30, box.Max.Z, 1e-6); Assert.Near(60, box.Max.Y, 1e-6);
        if (flat != null)
        {
            var again = s.State.FlatPatterns.Values.Single();
            Assert.Near(55 + 5.215043804959056 + 25, again.Bounds.Size.Y, 1e-9);
            Assert.Near(3, again.Thickness, 1e-12);
            Assert.RelNear(3 * 100 * (55 + 5.215043804959056 + 25), s.Kernel.MassProperties(s.State.Bodies[1].Shape!).Volume, 1e-9);
        }
        // A K-factor of 0.3 changes the flat length alone: allowance (pi/2)(2 + 0.9) = 4.555309347705201.
        double folded = Volume(s);
        Ok(s.Call("sheet.rule", A(("name", "Test"), ("k_factor", "0.3"))), s);
        Assert.RelNear(folded, Volume(s), 1e-12);
        if (flat != null) Assert.Near(55 + 4.555309347705201 + 25, s.State.FlatPatterns.Values.Single().Bounds.Size.Y, 1e-9);
        // Undo walks back through both.
        Assert.True(s.UndoStep()); Assert.True(s.UndoStep());
        Good(s);
        Assert.RelNear(17342.4777960769, Volume(s), Tol(kernel));
        if (flat != null) Assert.Near(86.5238934211693, s.State.FlatPatterns.Values.Single().Bounds.Size.Y, 1e-9);
        // The rule in use cannot be removed.
        Assert.Equal(OpStatus.Cancelled, s.Call("sheet.rule_remove", A(("name", "Test"))));
    });

    [Test]
    public static void UndoSaveReopenParametersAndConfigurations() => Kernels.ForEach((s, kernel) =>
    {
        Ok(s.Call("param.add", A(("name", "lip"), ("expression", "30 mm"))), s);
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "lip"), ("name", "Lip"));
        Ok(s.Call("feature.cylinder", A(("x", "30 mm"), ("y", "20 mm"), ("z", "-1 mm"), ("diameter", "8 mm"), ("height", "4 mm"), ("operation", "Cut"))), s);
        var flat = Flat(s, kernel);
        double v30 = 17342.4777960769 - 2 * Math.PI * 16;
        Assert.RelNear(v30, Volume(s), kernel == "mesh" ? 3e-3 : 1e-9);
        // Ten more of height is ten more of wall: 100 × 10 × 2 = 2000 mm³, and 10 on the flat length.
        Ok(s.Call("param.set", A(("name", "lip"), ("expression", "40 mm"))), s);
        Good(s);
        Assert.Near(2000, Volume(s) - v30, kernel == "mesh" ? 60 : 1e-7);
        if (flat != null) Assert.Near(96.5238934211693, s.State.FlatPatterns.Values.Single().Bounds.Size.Y, 1e-9);
        Assert.True(s.UndoStep());
        Assert.RelNear(v30, Volume(s), kernel == "mesh" ? 3e-3 : 1e-9);
        Assert.True(s.RedoStep());
        Assert.Near(2000, Volume(s) - v30, kernel == "mesh" ? 60 : 1e-7);
        Assert.True(s.UndoStep());

        // Configurations: a tall one and a low one.
        Ok(s.Call("config.add", A(("name", "Tall"))), s);
        Ok(s.Call("config.add", A(("name", "Low"))), s);
        Ok(s.Call("config.add_column", A(("kind", "parameter"), ("target", "lip"))), s);
        Ok(s.Call("config.set_cell", A(("config", "Tall"), ("column", "lip"), ("value", "50 mm"))), s);
        Ok(s.Call("config.set_cell", A(("config", "Low"), ("column", "lip"), ("value", "12 mm"))), s);
        Ok(s.Call("config.activate", A(("config", "Tall"))), s);
        Good(s);
        Assert.Near(4000, Volume(s) - v30, kernel == "mesh" ? 60 : 1e-7);
        if (flat != null) Assert.Near(106.5238934211693, s.State.FlatPatterns.Values.Single().Bounds.Size.Y, 1e-9);
        Ok(s.Call("config.activate", A(("config", "Low"))), s);
        Good(s);
        Assert.Near(-3600, Volume(s) - v30, kernel == "mesh" ? 60 : 1e-7);
        if (flat != null) Assert.Near(68.5238934211693, s.State.FlatPatterns.Values.Single().Bounds.Size.Y, 1e-9);
        Ok(s.Call("config.activate", A(("config", "Default"))), s);

        // Save, start again, reopen: the same body, the same flat pattern, still a sheet body that takes a flange.
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-test-{Guid.NewGuid():N}.apx");
        try
        {
            s.Save(path);
            s.New();
            s.Open(path);
            Good(s);
            Assert.RelNear(v30, Volume(s), kernel == "mesh" ? 3e-3 : 1e-9);
            if (flat != null)
            {
                var again = s.State.FlatPatterns.Values.Single();
                Assert.Near(86.5238934211693, again.Bounds.Size.Y, 1e-9);
                Assert.Equal(1, Circles(again).Count);
            }
            Flange(s, new[] { "X: 50, 0, 2" }, ("height", "10 mm"), ("name", "Front"));
            Good(s);
            // A second flange, 10 high, on the front edge: 4 less of plate (100 × 4 × 2 = 800), a bend, 6 of wall.
            Assert.Near(-800 + 100 * (Ring90 + 12), Volume(s) - v30, kernel == "mesh" ? 60 : 1e-7, "a second flange after reopening");
        }
        finally { File.Delete(path); }
    });

    [Test]
    public static void BlanksAreLaidBesideOneAnotherNotStacked() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;
        // Two plates of 100 × 60, the second 30 mm above the first. Each blank goes beside its part, 10 mm clear
        // (a tenth of its longer side). The first lies from x = 110 to 210 under the first plate's plane; the second
        // would lie right above it, so it goes on past it: x = 220 to 320, in its own plate's plane (z 30 to 32).
        void Two()
        {
            Plate(s);
            Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
            Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = 100.0, Y2 = 60.0 }), s);
            var sketch = s.ActiveSketchId!;
            Ok(s.Call("sketch.finish"), s);
            Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 0 }), s);
            Ok(s.Call("feature.sheet_flange", A(("rule", "Test"), ("name", "Upper"))), s);
            Ok(s.Call("select.item", new { Kind = "Body", Key = s.State.Bodies.Last().Key }), s);
            Ok(s.Call("feature.move", A(("dz", "30 mm"))), s);
            Good(s);
        }
        void Check(string what)
        {
            Good(s);
            Assert.Equal(4, s.State.Bodies.Count);
            var a = s.Kernel.Bounds(s.State.Bodies[2].Shape!); var b = s.Kernel.Bounds(s.State.Bodies[3].Shape!);
            Assert.True(Vec3d.Distance(a.Min, new Vec3d(110, 0, 0)) < 1e-7 && Vec3d.Distance(a.Max, new Vec3d(210, 60, 2)) < 1e-7, $"{what}: first blank {a.Min} to {a.Max}");
            Assert.True(Vec3d.Distance(b.Min, new Vec3d(220, 0, 30)) < 1e-7 && Vec3d.Distance(b.Max, new Vec3d(320, 60, 32)) < 1e-7, $"{what}: second blank {b.Min} to {b.Max}");
        }
        // One Flat Pattern of both bodies ...
        Two();
        Ok(s.Call("select.none"), s);
        Ok(s.Call("feature.sheet_flat_pattern", A(("bodies", s.State.Bodies.Select(b => b.Key).ToList()), ("name", "Both"))), s);
        Check("one feature");
        // ... and one Flat Pattern each.
        s.New();
        Two();
        var keys = s.State.Bodies.Select(b => b.Key).ToList();
        Ok(s.Call("select.none"), s);
        Ok(s.Call("feature.sheet_flat_pattern", A(("bodies", new List<string> { keys[0] }), ("name", "Lower flat pattern"))), s);
        Ok(s.Call("feature.sheet_flat_pattern", A(("bodies", new List<string> { keys[1] }), ("name", "Upper flat pattern"))), s);
        Check("two features");
    });

    [Test]
    public static void MovingKeepsASheetBodyAndMirroringSaysItIsNoLongerOne() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        // Moved and turned, the body still lays flat to the same pattern.
        Ok(s.Call("select.item", new { Kind = "Body", Key = s.State.Bodies.First().Key }), s);
        Ok(s.Call("feature.move", A(("dx", "40 mm"), ("dy", "-15 mm"), ("dz", "7 mm"), ("rz", "30 deg"))), s);
        Good(s);
        var flat = Flat(s, kernel)!;
        FlatSize(flat, 100, 86.5238934211693, 8652.38934211693, 1, "moved");
        // A mirror image is a different part (its bends turn the other way round): the copy is an ordinary body, and
        // asking for its flat pattern says so. The body it was made from is still a sheet body.
        s.New();
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"));
        Ok(s.Call("select.item", new { Kind = "Body", Key = s.State.Bodies.First().Key }), s);
        Ok(s.Call("feature.mirror", A(("plane", "YZ"), ("name", "Mirror"))), s);
        Good(s);
        Assert.Equal(2, s.State.Bodies.Count);
        var copy = s.State.Bodies.First(b => !s.State.Sheets.ContainsKey(b.Key));
        Ok(s.Call("select.none"), s);
        Ok(s.Call("feature.sheet_flat_pattern", A(("bodies", new List<string> { copy.Key }), ("name", "Flat of the copy"))), s);
        Assert.True(s.Doc.Features.Last().Health == FeatureHealth.Error && s.Doc.Features.Last().HealthMessage!.Contains("is not a sheet metal body"), s.Doc.Features.Last().HealthMessage);
        Ok(s.Call("feature.sheet_flat_pattern", A(("bodies", new List<string> { s.State.Bodies.First(b => s.State.Sheets.ContainsKey(b.Key)).Key }), ("name", "Flat of the first"))), s);
        Assert.True(s.Doc.Features.Last().Health != FeatureHealth.Error, s.Doc.Features.Last().HealthMessage);
        // With nothing picked, Flat Pattern takes every sheet body: here the one.
        Ok(s.Call("feature.sheet_flat_pattern", A(("name", "Flat of all"))), s);
        Assert.True(s.Doc.Features.Last().Health != FeatureHealth.Error, s.Doc.Features.Last().HealthMessage);
        Assert.Equal(4, s.State.Bodies.Count, "the part, its mirror image, and two flat bodies");
    });

    [Test]
    public static void TheFlatPatternGoesOutAsDxfOnThreeLayers() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;
        // A wall up at the back and a wall down at the front, a hole in the base and one in the back wall.
        //   base 100 × 52; back: bend 4.5239 + wall 26; front (turned down, 20 high): bend 4.5239 + wall 16
        //   flat 100 × (16 + 4.523893421169302 + 52 + 4.523893421169302 + 26) = 100 × 103.0477868423386
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"), ("name", "Back"));
        Flange(s, new[] { "X: 50, 0, 2" }, ("height", "20 mm"), ("flip", true), ("name", "Front"));
        Ok(s.Call("feature.cylinder", A(("x", "30 mm"), ("y", "20 mm"), ("z", "-1 mm"), ("diameter", "8 mm"), ("height", "4 mm"), ("operation", "Cut"))), s);
        Ok(s.Call("feature.cylinder", A(("x", "50 mm"), ("y", "55 mm"), ("z", "17 mm"), ("axis", "Y"), ("diameter", "6 mm"), ("height", "10 mm"), ("operation", "Cut"))), s);
        var flat = Flat(s, kernel)!;
        FlatSize(flat, 100, 103.0477868423386, 10304.77868423386 - Math.PI * 25, 2, "two walls");
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-test-{Guid.NewGuid():N}.dxf");
        try
        {
            Ok(s.Call("export.flat_pattern", A(("file_path", path))), s);
            var d = DxfReader.ReadFile(path);
            Assert.Equal("BEND_DOWN BEND_UP OUTLINE", string.Join(" ", d.Curves.Select(c => c.Layer).Distinct().OrderBy(x => x)));
            // OUTLINE: the outline (four lines, as one polyline or four) and the two holes.
            var outline = d.Curves.Where(c => c.Layer == "OUTLINE").Select(c => c.Curve).ToList();
            var circles = outline.OfType<CircleSeg2d>().OrderBy(c => c.Center.X).ToList();
            Assert.Equal(2, circles.Count);
            var box = Box2d.Empty;
            foreach (var c in outline.Where(c => c is not CircleSeg2d)) { box.Add(c.Start); box.Add(c.End); }
            // The drawing's lower left corner is the origin; the size is the flat size.
            Assert.True(box.Min.Length < 1e-9, $"lower left corner {box.Min}");
            Assert.Near(100, box.Size.X, 1e-9); Assert.Near(103.0477868423386, box.Size.Y, 1e-9);
            // The base hole: the base's front edge was cut back to y = 4, so the hole is 16 from it, and that edge
            // lies 16 + 4.523893421169302 up the drawing: 36.523893421169302. The wall hole: 16 + 4.5239 + 52 + 4.5239
            // + 13 = 90.0477868423386.
            Assert.Near(30, circles[0].Center.X, 1e-9); Assert.Near(36.523893421169302, circles[0].Center.Y, 1e-9); Assert.Near(4, circles[0].Radius, 1e-9);
            Assert.Near(50, circles[1].Center.X, 1e-9); Assert.Near(90.0477868423386, circles[1].Center.Y, 1e-9); Assert.Near(3, circles[1].Radius, 1e-9);
            // One bend line each way, each across the whole 100, at the middle of its strip.
            var up = d.Curves.Where(c => c.Layer == "BEND_UP").Select(c => c.Curve).OfType<LineSeg2d>().Single();
            var down = d.Curves.Where(c => c.Layer == "BEND_DOWN").Select(c => c.Curve).OfType<LineSeg2d>().Single();
            Assert.Near(16 + 4.523893421169302 + 52 + 4.523893421169302 / 2, up.A.Y, 1e-9); Assert.Near(100, Math.Abs(up.A.X - up.B.X), 1e-9);
            Assert.Near(16 + 4.523893421169302 / 2, down.A.Y, 1e-9); Assert.Near(down.A.Y, down.B.Y, 1e-12);
            var report = Said(s, () => Ok(s.Call("export.flat_pattern", A(("file_path", path))), s));
            Assert.True(report.Contains("Exported Flat to") && report.Contains("100 x 103.048 mm, 2 hole(s), 2 bend line(s)"), report);
            // In inches the numbers in the file are 25.4 times smaller, and the file says inches (the reader turns it
            // back to millimetres: the hole of radius 4 mm is written as 0.15748 in).
            Ok(s.Call("export.flat_pattern", A(("file_path", path), ("units", "in"))), s);
            var inches = DxfReader.ReadFile(path);
            Assert.Equal(DxfUnit.Inches, inches.Units);
            Assert.Near(25.4, inches.ScaleToMm, 1e-12);
            Assert.Near(4, inches.Curves.Where(c => c.Layer == "OUTLINE").Select(c => c.Curve).OfType<CircleSeg2d>().OrderBy(c => c.Center.X).First().Radius, 1e-9);
            Assert.True(File.ReadAllText(path).Contains("0.15748"), "the radius in inches is in the file");
        }
        finally { File.Delete(path); }
        // The report of the flat pattern on its own.
        var text = Said(s, () => Ok(s.Call("sheet.flat_report"), s));
        Assert.True(text.Contains("2 bends") && text.Contains("(Back): up 90 deg") && text.Contains("(Front): down 90 deg"), text);
        // With no flat pattern in the design there is nothing to export, in words.
        s.New();
        Assert.Equal(OpStatus.Cancelled, s.Call("export.flat_pattern", A(("file_path", path))));
        Assert.False(File.Exists(path));
    });

    // ==================================================================================================================
    // Session three: Contour Flange, Hem, Bend, Unfold and Refold. The rule is the same: T 2, R 2, K 0.44.
    //   a 90 degree bend: section 3 pi = 9.42477796076938 mm², flat width 4.523893421169302 mm
    //   a closed hem (inside radius 0.05): section (pi/2)(2.05² - 0.05²) = 2.1 pi = 6.597344572538566 mm²,
    //     flat width pi (0.05 + 0.88) = 2.921681167838508 mm
    //   an open hem with a 2 mm gap (inside radius 1): section (pi/2)(9 - 1) = 4 pi = 12.566370614359172 mm²,
    //     flat width pi (1 + 0.88) = 5.906194188748811 mm
    // ==================================================================================================================

    /// <summary>A sketch of straight lines on a plane, finished and selected as a whole (as a script names it).</summary>
    private static string Lines(CadSession s, string plane, params (double X1, double Y1, double X2, double Y2)[] lines)
    {
        Ok(s.Call("sketch.create", new { Plane = plane }), s);
        foreach (var l in lines) Ok(s.Call("sketch.line", new { l.X1, l.Y1, l.X2, l.Y2 }), s);
        var sketch = s.ActiveSketchId!;
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.none"), s);
        Ok(s.Call("select.item", new { Kind = "Sketch", Key = sketch }), s);
        return sketch;
    }

    /// <summary>The last feature failed, saying these words; it is then taken out again.</summary>
    private static void Refused(CadSession s, params string[] words)
    {
        var f = s.Doc.Features.Last();
        Assert.True(f.Health == FeatureHealth.Error, $"{f.Name} was not refused");
        foreach (var w in words) Assert.True(f.HealthMessage!.Contains(w), $"{f.Name} said '{f.HealthMessage}', not '{w}'");
        Assert.True(s.UndoStep());
        Good(s);
    }

    private static void Cylinder(CadSession s, double x, double y, double z, double diameter, string axis = "Z", double height = 4) =>
        Ok(s.Call("feature.cylinder", A(("x", $"{x:R} mm"), ("y", $"{y:R} mm"), ("z", $"{z:R} mm"), ("axis", axis), ("diameter", $"{diameter:R} mm"), ("height", $"{height:R} mm"), ("operation", "Cut"))), s);

    /// <summary>A box cut through the sheet: centred at (x, y), from z = -1 to z = 3.</summary>
    private static void Slot(CadSession s, double x, double y, double length, double width) =>
        Ok(s.Call("feature.box", A(("x", $"{x:R} mm"), ("y", $"{y:R} mm"), ("z", "-1 mm"), ("length", $"{length:R} mm"), ("width", $"{width:R} mm"), ("height", "4 mm"), ("operation", "Cut"))), s);

    private const double HemRing = 2.1 * Math.PI, HemFlat = 0.93 * Math.PI, OpenRing = 4 * Math.PI, OpenFlat = 1.88 * Math.PI;

    [Test]
    public static void AClosedHemFoldsTheEdgeRightBackOverThePlate() => Kernels.ForEach((s, kernel) =>
    {
        // A 100 × 60 plate, its back edge hemmed over the top face, 8 mm of return. Closed: the return lies 0.1 off
        // the plate, so the fold's inside radius is 0.05 and its outside 2.05. The part keeps its size (Material
        // Inside): the plate is cut back 2.05 to y = 57.95 and the fold's outside is on the old edge.
        //   section: plate 57.95 × 2 = 115.9, fold 2.1 pi = 6.597344572538566, return 8 × 2 = 16
        //   volume 100 × 138.497344572538566 = 13849.7344572538566; the return's top is at 2 + 0.1 + 2 = 4.1
        //   flat 57.95 + 2.921681167838508 + 8 = 68.871681167838508
        Plate(s);
        Pick(s, "X: 50, 60, 2");
        Ok(s.Call("feature.sheet_hem", A(("length", "8 mm"), ("name", "Hem"))), s);
        Expect(s, kernel, 100 * (115.9 + HemRing + 16), new Vec3d(0, 0, 0), new Vec3d(100, 60, 4.1), "closed hem");
        Assert.Equal("Closed Hem 8 mm", s.Doc.Features.Last().Summary());
        var flat = Flat(s, kernel);
        if (flat != null)
        {
            FlatSize(flat, 100, 57.95 + HemFlat + 8, 100 * (57.95 + HemFlat + 8), 1, "closed hem");
            Assert.Near(68.871681167838508, flat.Bounds.Size.Y, 1e-9);
            var b = flat.Bends.Single();
            Assert.True(b.Up, "over the top face is up");
            Assert.Near(Math.PI, b.Angle, 1e-12); Assert.Near(0.05, b.Radius, 1e-12); Assert.Near(2.921681167838508, b.Allowance, 1e-12);
        }
        // Flip Side: under the plate instead. The same metal; it now reaches down to -0.1 - 2 = -2.1.
        s.New();
        Plate(s);
        Pick(s, "X: 50, 60, 2");
        Ok(s.Call("feature.sheet_hem", A(("length", "8 mm"), ("flip", true))), s);
        Expect(s, kernel, 100 * (115.9 + HemRing + 16), new Vec3d(0, 0, -2.1), new Vec3d(100, 60, 2), "closed hem, flipped");
        // On the top edge of a wall, over its outer face: the wall (26 flat) is cut back 2.05, the return hangs
        // outside it, its outer face at y = 60 + 0.1 + 2 = 62.1; the top stays at 30.
        //   section: base 56 × 2, bend 3 pi, wall 23.95 × 2, fold 2.1 pi, return 6 × 2: 171.9 + 5.1 pi
        //   flat 56 + 4.523893421169302 + 23.95 + 2.921681167838508 + 6 = 93.39557458900781
        s.New();
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"), ("name", "Back"));
        Pick(s, "X: 50, 60, 30");
        Ok(s.Call("feature.sheet_hem", A(("length", "6 mm"), ("name", "Rim"))), s);
        Expect(s, kernel, 100 * (171.9 + 5.1 * Math.PI), new Vec3d(0, 0, 0), new Vec3d(100, 62.1, 30), "hem on a wall");
        flat = Flat(s, kernel);
        if (flat != null)
        {
            FlatSize(flat, 100, 56 + Ba90 + 23.95 + HemFlat + 6, 100 * (56 + Ba90 + 23.95 + HemFlat + 6), 2, "hem on a wall");
            Assert.Near(93.39557458900781, flat.Bounds.Size.Y, 1e-9);
        }
    });

    [Test]
    public static void AnOpenHemHasItsGapAndTheKindsNotBuiltSaySo() => Kernels.ForEach((s, kernel) =>
    {
        // Open, gap 2: inside radius 1, outside 3; the plate is cut back 3 to y = 57.
        //   section: 57 × 2 = 114, fold 4 pi, return 16: volume 100 × (130 + 4 pi) = 14256.6370614359172; top at 6
        //   flat 57 + 5.906194188748811 + 8 = 70.906194188748811
        Plate(s);
        Pick(s, "X: 50, 60, 2");
        Ok(s.Call("feature.sheet_hem", A(("type", "Open"), ("gap", "2 mm"), ("length", "8 mm"), ("name", "Hem"))), s);
        Expect(s, kernel, 100 * (130 + OpenRing), new Vec3d(0, 0, 0), new Vec3d(100, 60, 6), "open hem");
        Assert.Equal("Open Hem 8 mm", s.Doc.Features.Last().Summary());
        // A second one on the front edge, under the plate (the edge picked is on the bottom face), standing outside
        // the old edge (Bend Outside): the plate keeps its 57 and the fold reaches to y = -3, down to z = -4.
        //   volume + 100 × (4 pi + 16) = 100 × (146 + 8 pi) = 17113.2741228718345
        //   flat + 5.906194188748811 + 8 = 84.812388377497622
        Pick(s, "X: 50, 0, 0");
        Ok(s.Call("feature.sheet_hem", A(("type", "Open"), ("gap", "2 mm"), ("length", "8 mm"), ("position", "BendOutside"), ("name", "Under"))), s);
        Expect(s, kernel, 100 * (146 + 2 * OpenRing), new Vec3d(0, -3, -4), new Vec3d(100, 60, 6), "two open hems");
        var flat = Flat(s, kernel);
        if (flat != null)
        {
            FlatSize(flat, 100, 57 + 2 * OpenFlat + 16, 100 * (57 + 2 * OpenFlat + 16), 2, "two open hems");
            Assert.Near(84.812388377497622, flat.Bounds.Size.Y, 1e-9);
            Assert.Equal("down up", string.Join(" ", flat.Bends.Select(b => b.Up ? "up" : "down").OrderBy(x => x)));
            Assert.True(flat.Bends.All(b => Math.Abs(b.Radius - 1) < 1e-12 && Math.Abs(b.Angle - Math.PI) < 1e-12));
        }
        // The list names the two kinds that are not built, and choosing one is refused in words.
        Assert.Equal("Closed|Open|Teardrop (not built)|Rolled (not built)", string.Join("|", TarazedCad.Core.Rna.RnaProperty.EnumLabelsOf(typeof(SheetHemKind))));
        foreach (var kind in new[] { "Teardrop", "Rolled" })
        {
            Pick(s, "Y: 100, 30, 2");
            Ok(s.Call("feature.sheet_hem", A(("type", kind))), s);
            Refused(s, "Teardrop and rolled hems are not built. Choose Closed or Open.");
        }
        Pick(s, "Y: 100, 30, 2");
        Ok(s.Call("feature.sheet_hem", A(("type", "Open"), ("gap", "0.001 mm"))), s);
        Refused(s, "The gap of an open hem must be at least 0.02 mm");
        Pick(s, "Y: 100, 30, 2");
        Ok(s.Call("feature.sheet_hem", A(("length", "0 mm"))), s);
        Refused(s, "The hem's length (the flat return past the fold) must be more than 0.");
    });

    [Test]
    public static void AContourFlangeIsASheetFromItsSideView() => Kernels.ForEach((s, kernel) =>
    {
        // A Z drawn on XZ: 30 along, 20 up, 30 along; 50 long; the metal to the left of the chain (above the first
        // line). The first corner turns toward the metal, so the drawn lines are its OUTSIDE (radius 4, 4 off each
        // line); the second turns away, so they are its inside (radius 2, 2 off each line).
        //   plates 30 - 4 = 26, 20 - 4 - 2 = 14, 30 - 2 = 28: 68; section 68 × 2 + 2 × 3 pi = 136 + 6 pi
        //   volume 50 × (136 + 6 pi) = 7742.477796076938; flat 68 + 2 × 4.523893421169302 = 77.04778684233861 by 50
        // The sketch on XZ looks along -Y, so the part runs from y = 0 to y = -50; the metal is from z = 0 to 22.
        Rule(s);
        var z = new[] { (0.0, 0.0, 30.0, 0.0), (30.0, 0.0, 30.0, 20.0), (30.0, 20.0, 60.0, 20.0) };
        Lines(s, "XZ", z);
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"), ("length", "50 mm"), ("name", "Zed"))), s);
        Expect(s, kernel, 50 * (136 + 6 * Math.PI), new Vec3d(0, -50, 0), new Vec3d(60, 0, 22), "Z");
        Assert.Equal("Contour Flange 50 mm", s.Doc.Features.Last().Summary());
        var flat = Flat(s, kernel);
        if (flat != null)
        {
            FlatSize(flat, 68 + 2 * Ba90, 50, 50 * (68 + 2 * Ba90), 2, "Z");
            Assert.Near(77.04778684233861, flat.Bounds.Size.X, 1e-9);
            Assert.Equal("down up", string.Join(" ", flat.Bends.Select(b => b.Up ? "up" : "down").OrderBy(x => x)));
        }
        // The other way from the sketch, and half each way.
        s.New(); Rule(s); Lines(s, "XZ", z);
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"), ("length", "50 mm"), ("flip_direction", true))), s);
        Expect(s, kernel, 50 * (136 + 6 * Math.PI), new Vec3d(0, 0, 0), new Vec3d(60, 50, 22), "Z, flipped");
        s.New(); Rule(s); Lines(s, "XZ", z);
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"), ("length", "50 mm"), ("extent", "Symmetric"))), s);
        Expect(s, kernel, 50 * (136 + 6 * Math.PI), new Vec3d(0, -25, 0), new Vec3d(60, 25, 22), "Z, symmetric");
        // The metal to the other side: under the first line (z from -2 to 20), right of the second (x to 32).
        // The corners change places (inside 2 first, outside 4 second): plates 28, 14, 26, the same 68.
        s.New(); Rule(s); Lines(s, "XZ", z);
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"), ("length", "50 mm"), ("side", "Side2"))), s);
        Expect(s, kernel, 50 * (136 + 6 * Math.PI), new Vec3d(0, -50, -2), new Vec3d(60, 0, 20), "Z, other side");

        // One corner of 60 degrees (the second line 30 long at 60 degrees: to (55, 25.98076211353316)), metal inside:
        //   the drawn corner is outside: 4 tan 30° = 2.309401076758503 off each line; plates 37.690598923241497 +
        //   27.690598923241497 = 65.38119784648299; the bend's section (pi/3)/2 × (16 - 4) = 2 pi; its flat width
        //   (pi/3)(2.88) = 3.015928947446201
        //   volume 50 × (130.76239569296598 + 2 pi) = 6852.279050007578; flat 68.3971267939292
        s.New(); Rule(s);
        Lines(s, "XZ", (0, 0, 40, 0), (40, 0, 55, 25.98076211353316));
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"), ("length", "50 mm"))), s);
        Good(s);
        Assert.RelNear(6852.279050007578, Volume(s), Tol(kernel), "60 degree corner");
        flat = Flat(s, kernel);
        if (flat != null) FlatSize(flat, 68.3971267939292, 50, 50 * 68.3971267939292, 1, "60 degree corner");

        // A channel 50 wide and 20 high outside, 80 long, half each way; then an Edge Flange on one rim: the record
        // of plates and bends is there for the other tools.
        //   plates 20 - 4 = 16, 50 - 8 = 42, 16: 74; volume 80 × (148 + 6 pi) = 13347.9644737231
        //   the lip, 10 to its outside corner, inside the old edge: the wall is cut back 4 (-640), bend 3 pi × 80,
        //   wall 6 × 2 × 80 = 960: + 1073.9822368615503 = 14421.94671058465
        //   flat 74 + 2 × 4.5239 - 4 + 4.5239 + 6 = 89.57168026350791 by 80
        s.New(); Rule(s);
        Lines(s, "XZ", (0, 20, 0, 0), (0, 0, 50, 0), (50, 0, 50, 20));
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"), ("length", "80 mm"), ("extent", "Symmetric"), ("name", "Channel"))), s);
        Expect(s, kernel, 80 * (148 + 6 * Math.PI), new Vec3d(0, -40, 0), new Vec3d(50, 40, 20), "channel");
        Flange(s, new[] { "Y: 50, 0, 20" }, ("height", "10 mm"), ("name", "Lip"));
        Good(s);
        Assert.RelNear(80 * (148 + 6 * Math.PI) + 80 * (3 * Math.PI + 12 - 8), Volume(s), Tol(kernel), "channel with a lip");
        flat = Flat(s, kernel);
        if (flat != null)
        {
            FlatSize(flat, 76 + 3 * Ba90, 80, 80 * (76 + 3 * Ba90), 3, "channel with a lip");
            Assert.Near(89.57168026350791, flat.Bounds.Size.X, 1e-9);
        }
    });

    [Test]
    public static void AContourFlangeRefusesWhatIsNotAnOpenChainOfLines() => Kernels.ForEach((s, kernel) =>
    {
        Rule(s);
        // An arc in the side view.
        Ok(s.Call("sketch.create", new { Plane = "XZ" }), s);
        Ok(s.Call("sketch.line", new { X1 = 0.0, Y1 = 0.0, X2 = 30.0, Y2 = 0.0 }), s);
        Ok(s.Call("sketch.arc", new { X1 = 30.0, Y1 = 0.0, Xm = 37.0, Ym = 3.0, X2 = 40.0, Y2 = 10.0 }), s);
        var arc = s.ActiveSketchId!;
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new { Kind = "Sketch", Key = arc }), s);
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"))), s);
        Refused(s, "A contour flange is drawn with straight lines only", "An arc in the side view is not taken");
        // A closed outline: that is a plate, and the message names the tool for it.
        Lines(s, "XZ", (0, 40, 30, 40), (30, 40, 30, 60), (30, 60, 0, 60), (0, 60, 0, 40));
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"))), s);
        Refused(s, "The side view is a closed outline", "use Flange");
        // Two chains, and a branch.
        Lines(s, "XZ", (0, 80, 30, 80), (40, 80, 60, 80));
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"))), s);
        Refused(s, "The side view must be ONE chain of lines joined end to end");
        Lines(s, "XZ", (0, 100, 30, 100), (30, 100, 60, 100), (30, 100, 30, 120));
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"))), s);
        Refused(s, "The side view must be ONE chain of lines joined end to end");
        // A line too short for the bend at its end: 3 mm where the bend takes 4.
        Lines(s, "XZ", (0, 140, 30, 140), (30, 140, 30, 143));
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"))), s);
        Refused(s, "Line 2 of the side view (3 mm) is too short for the bend at its end (4 mm at this radius and thickness)");
        // A corner that folds right back, and a length of nothing.
        Lines(s, "XZ", (0, 160, 30, 160), (30, 160, 0, 160.2));
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"))), s);
        Refused(s, "turns back by more than 179 degrees", "is a Hem");
        Lines(s, "XZ", (0, 180, 30, 180), (30, 180, 30, 200));
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"), ("length", "0 mm"))), s);
        Refused(s, "The length must be more than 0.");
        // Nothing selected: the dialog says what to pick.
        Ok(s.Call("select.none"), s);
        var said = Said(s, () => s.Call("feature.sheet_contour_flange", A(("rule", "Test"))));
        Assert.True(said.Contains("Select the sketch lines of the side view (an open chain of straight lines)."), said);
    });

    /// <summary>A 100 × 60 plate and the bend line across it at x = 60 (drawn past both edges), selected.</summary>
    private static void PlateAndLine(CadSession s, double x = 60)
    {
        Plate(s);
        Lines(s, "XY", (x, -5, x, 65));
    }

    [Test]
    public static void ABendFoldsAPlateAlongALineAndItsFlatPatternIsThePlateAsItWas() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh")
        {
            PlateAndLine(s);
            Ok(s.Call("feature.sheet_bend", A(("name", "Bend"))), s);
            Refused(s, "Bend needs exact faces to read the sheet from");
            return;
        }
        // A 100 × 60 plate with a hole on each side of the line x = 60; 90 degrees up, the line the bend's middle.
        // The strip of plate from x = 60 - 2.2619 to 60 + 2.2619 (one allowance wide) becomes the bend; the side to
        // the right of the line (drawn toward +y: the side x > 60) stays, the other side turns up.
        //   volume 60 × (2 × (100 - 4.523893421169302) + 3 pi) - 2 (16 pi + 9 pi)
        //        = 12022.619467105846 - 157.07963267948966 = 11865.539834426357
        //   the bend begins at x = 62.26194671058465; its outside ends at x = 58.26194671058465, where the moved
        //   plate stands on end from z = 4 to z = 4 + 57.73805328941535 = 61.73805328941535
        //   flat pattern: the plate as it was, 100 × 60, its holes where they were, the bend line at x = 60
        PlateAndLine(s);
        Ok(s.Call("select.none"), s);
        Cylinder(s, 20, 30, -1, 8);
        Cylinder(s, 80, 20, -1, 6);
        Ok(s.Call("select.item", new { Kind = "Sketch", Key = "Sketch2" }), s);
        Ok(s.Call("feature.sheet_bend", A(("name", "Bend"))), s);
        Expect(s, kernel, 60 * (2 * (100 - Ba90) + Ring90) - 50 * Math.PI, new Vec3d(60 + Ba90 / 2 - 4, 0, 0), new Vec3d(100, 60, 4 + 60 - Ba90 / 2), "bend");
        Assert.Near(11865.539834426357, Volume(s), 1e-6);
        Assert.Equal("Bend 90 deg up", s.Doc.Features.Last().Summary());
        var flat = Flat(s, kernel)!;
        FlatSize(flat, 100, 60, 6000 - 25 * Math.PI, 1, "bend");
        Assert.True(flat.Bounds.Min.Length < 1e-9, $"the flat pattern is the plate where it was: corner {flat.Bounds.Min}");
        var holes = Circles(flat);
        Assert.Equal(2, holes.Count);
        Assert.True(Math.Abs(holes[0].X - 20) < 1e-9 && Math.Abs(holes[0].Y - 30) < 1e-9 && Math.Abs(holes[0].R - 4) < 1e-9, $"{holes[0]}");
        Assert.True(Math.Abs(holes[1].X - 80) < 1e-9 && Math.Abs(holes[1].Y - 20) < 1e-9 && Math.Abs(holes[1].R - 3) < 1e-9, $"{holes[1]}");
        var line = flat.Bends.Single();
        Assert.True(line.Up && Math.Abs(line.A.X - 60) < 1e-9 && Math.Abs(line.B.X - 60) < 1e-9 && Math.Abs(Math.Abs(line.A.Y - line.B.Y) - 60) < 1e-9, $"bend line {line.A} to {line.B}");
        Assert.Near(Ba90, line.Allowance, 1e-12);

        // Where the line sits: at the bend's start (the bend then runs from x = 60 to 60 - 4.5239 and its middle is
        // at 57.73805328941535) or its end (middle at 62.26194671058465). The flat pattern is the plate either way.
        foreach (var (where, middle) in new[] { ("Start", 60 - Ba90 / 2), ("End", 60 + Ba90 / 2) })
        {
            s.New(); PlateAndLine(s);
            Ok(s.Call("feature.sheet_bend", A(("line_position", where))), s);
            Assert.RelNear(60 * (2 * (100 - Ba90) + Ring90), Volume(s), 1e-9, where);
            flat = Flat(s, kernel)!;
            FlatSize(flat, 100, 60, 6000, 1, where);
            Assert.Near(middle, flat.Bends[0].A.X, 1e-9);
        }
        // 45 degrees down with the other side staying: allowance (pi/4)(2.88) = 2.261946710584651, section
        // (pi/8)(16 - 4) = 1.5 pi: volume 60 × (2 × (100 - 2.261946710584651) + 1.5 pi) = 12011.309733552923.
        // The side x < 60 stays flat (the bend begins at x = 58.869026644707675); the other side goes down: nothing
        // is above z = 2.
        s.New(); PlateAndLine(s);
        Ok(s.Call("feature.sheet_bend", A(("angle", "45 deg"), ("up", false), ("flip_fixed", true), ("name", "Down"))), s);
        Good(s);
        Assert.RelNear(12011.309733552923, Volume(s), 1e-9, "45 down");
        var box = s.Kernel.Bounds(Body(s));
        Assert.True(Math.Abs(box.Min.X) < 1e-7 && Math.Abs(box.Max.Z - 2) < 1e-7 && box.Min.Z < -20, $"45 down: {box.Min} to {box.Max}");
        Assert.Equal("Bend 45 deg down", s.Doc.Features.Last().Summary());
        flat = Flat(s, kernel)!;
        FlatSize(flat, 100, 60, 6000, 1, "45 down");
        Assert.False(flat.Bends[0].Up);

        // A slot square to the line and across it (x 50 to 70, y 25 to 35) is bent with the plate: 10 of the bend's
        // 60 is open.
        //   plates 2 × (6000 - 200 - 50 × 4.523893421169302) + bend 50 × 3 pi = 11618.849555921539
        s.New(); PlateAndLine(s);
        Ok(s.Call("select.none"), s);
        Slot(s, 60, 30, 20, 10);
        Ok(s.Call("select.item", new { Kind = "Sketch", Key = "Sketch2" }), s);
        Ok(s.Call("feature.sheet_bend", A(("name", "Bend"))), s);
        Good(s);
        Assert.RelNear(11618.849555921539, Volume(s), 1e-9, "slot across the bend");
        Assert.Equal(1, s.Kernel.Solids(Body(s)).Count);
        flat = Flat(s, kernel)!;
        FlatSize(flat, 100, 60, 5800, 1, "slot across the bend");
        Assert.Equal(2, flat.Bends[0].Pieces.Count);
    });

    [Test]
    public static void ABendCarriesTheWallsOnItsMovingSideAndASecondBendFollows() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;
        // A wall 20 high on the left edge (x = 0), then a bend at x = 60 whose moving side is the left: the wall
        // goes along. Before the bend: plate 96, bend, wall 16:
        //   volume 60 × (96 × 2 + 3 pi + 16 × 2) = 14005.486677646163; flat (16 + 4.5239 + 96) = 116.5238934211693 by 60
        // The bend swaps 60 × 2 × 4.5239 of plate for 60 × 3 pi of bend: 14028.10614475202. Flat: unchanged.
        Plate(s);
        Flange(s, new[] { "Y: 0, 30, 2" }, ("height", "20 mm"), ("name", "Left"));
        Assert.RelNear(14005.486677646163, Volume(s), 1e-9);
        Lines(s, "XY", (60, -5, 60, 65));
        Ok(s.Call("feature.sheet_bend", A(("name", "Bend"))), s);
        Good(s);
        Assert.RelNear(14005.486677646163 - 120 * Ba90 + 60 * Ring90, Volume(s), 1e-9, "bend with a wall on the moving side");
        Assert.Near(14028.10614475202, Volume(s), 1e-6);
        Assert.Equal(1, s.Kernel.Solids(Body(s)).Count);
        var rec = s.State.Sheets[s.State.Bodies.First().Key];
        Assert.Equal(3, rec.Plates.Count); Assert.Equal(2, rec.Bends.Count);
        // A second bend on the side that stayed (x = 85, 30 degrees down, the right of that line staying): the
        // flat pattern is still what it was before either bend.
        //   allowance (pi/6)(2.88) = 1.5079644737231006, section (pi/12)(12) = pi
        Lines(s, "XY", (85, -5, 85, 65));
        Ok(s.Call("feature.sheet_bend", A(("angle", "30 deg"), ("up", false), ("name", "Bend2"))), s);
        Good(s);
        Assert.RelNear(14028.10614475202 - 120 * 1.5079644737231006 + 60 * Math.PI, Volume(s), 1e-9, "second bend");
        var flat = Flat(s, kernel)!;
        FlatSize(flat, 16 + Ba90 + 96, 60, 60 * (16 + Ba90 + 96), 3, "two bends and a wall");
        Assert.Equal("Bend Bend2 Left", string.Join(" ", flat.Bends.Select(b => b.FeatureName).OrderBy(x => x)));
        // An Edge Flange still works on the bent part (on the far end of the piece that stayed).
        Flange(s, new[] { "Y: 100, 30, 2" }, ("height", "10 mm"), ("name", "Right"));
        Good(s);
        flat = Flat(s, kernel, "Flat2")!;
        Assert.Equal(4, flat.Bends.Count);
    });

    [Test]
    public static void ABendRefusesWhatItCannotFoldTruly() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;
        // A line that stops short of the plate's edges.
        Plate(s);
        Lines(s, "XY", (60, 10, 60, 50));
        Ok(s.Call("feature.sheet_bend", A()), s);
        Refused(s, "The bend line does not run right across the plate: the plate is 60 mm wide there and the line covers 40 mm of it.");
        // Two lines, a line off the plate, an angle outside 1 to 179.
        Lines(s, "XY", (60, -5, 60, 65), (30, -5, 30, 65));
        Ok(s.Call("feature.sheet_bend", A()), s);
        Refused(s, "A bend is made along ONE straight sketch line.");
        Lines(s, "XY", (160, -5, 160, 65));
        Ok(s.Call("feature.sheet_bend", A()), s);
        Refused(s, "The bend line does not lie on a plate of a sheet metal body.");
        foreach (var angle in new[] { "0 deg", "180 deg" })
        {
            Lines(s, "XY", (60, -5, 60, 65));
            Ok(s.Call("feature.sheet_bend", A(("angle", angle))), s);
            Refused(s, "The angle must lie between 1 and 179 degrees.");
        }
        // A round hole on the line: folded, its edge would be no arc and no line.
        Ok(s.Call("select.none"), s);
        Cylinder(s, 60, 30, -1, 8);
        Ok(s.Call("select.item", new { Kind = "Sketch", Key = "Sketch2" }), s);
        Ok(s.Call("feature.sheet_bend", A()), s);
        Refused(s, "crosses the bend line at a slant or on a curve", "a slot with straight sides square to the line can be bent across");
        // A line too near the plate's end (1 mm from it, where half the bend is 2.26): nothing is left of the side
        // that stays, or of the side that moves.
        Lines(s, "XY", (99, -5, 99, 65));
        Ok(s.Call("feature.sheet_bend", A()), s);
        Refused(s, "would use up the plate", "no sheet is left on the side that stays");
        Lines(s, "XY", (1, -5, 1, 65));
        Ok(s.Call("feature.sheet_bend", A()), s);
        Refused(s, "would use up the plate", "no sheet is left on the side that moves");

        // A line across an earlier bend (the wall at the back runs the whole width, so its bend crosses x = 60).
        s.New();
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"), ("name", "Back"));
        Lines(s, "XY", (60, -5, 60, 65));
        Ok(s.Call("feature.sheet_bend", A()), s);
        Refused(s, "The bend line runs through the bend made by 'Back'");
        // A body that is not sheet metal.
        s.New();
        Ok(s.Call("feature.box", A(("length", "100 mm"), ("width", "60 mm"), ("height", "2 mm"))), s);
        Lines(s, "XY", (10, -50, 10, 50));
        Ok(s.Call("feature.sheet_bend", A()), s);
        Refused(s, "The bend line does not lie on a plate of a sheet metal body.", "a sheet metal body starts with Flange or Contour Flange");
    });

    /// <summary>A 100 × 60 plate with a wall 30 high at the back: base 56, bend, wall 26. Volume 16400 + 300 pi.</summary>
    private static void PlateWithBack(CadSession s)
    {
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"), ("name", "Back"));
        Ok(s.Call("select.none"), s);
    }
    private static readonly double BackVolume = 16400 + 300 * Math.PI, BackFlat = 82 + Math.PI / 2 * (R + K * T);

    [Test]
    public static void UnfoldLaysThePartFlatAndRefoldCarriesTheCutsBack() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh")
        {
            PlateWithBack(s);
            Ok(s.Call("feature.sheet_unfold", A()), s);
            Refused(s, "Unfold needs exact faces to read the sheet from");
            return;
        }
        // Folded: 100 × (56 × 2 + 3 pi + 26 × 2) = 17342.47779607694. Flat: 56 + 4.523893421169302 + 26 =
        // 86.5238934211693 by 100, where the base is: 17304.77868423386 mm³, from z = 0 to 2.
        PlateWithBack(s);
        Assert.RelNear(17342.47779607694, Volume(s), 1e-9);
        Ok(s.Call("feature.sheet_unfold", A(("name", "Unfold"))), s);
        Expect(s, kernel, 200 * BackFlat, new Vec3d(0, 0, 0), new Vec3d(100, BackFlat, 2), "unfolded");
        Assert.Near(17304.77868423386, Volume(s), 1e-6);
        // Between Unfold and Refold the body is a sheet body of one plate: its flat pattern is itself.
        var rec = s.State.Sheets[s.State.Bodies.First().Key];
        Assert.Equal(1, rec.Plates.Count); Assert.Equal(0, rec.Bends.Count);
        Assert.True(s.State.Unfolded.ContainsKey(s.State.Bodies.First().Key));
        var itself = Flat(s, kernel, "Itself")!;
        FlatSize(itself, 100, BackFlat, 100 * BackFlat, 0, "the flat body's own pattern");
        Assert.True(s.UndoStep());
        // Cut flat with ordinary features: a hole in the base (30, 20), a hole in what is the wall (70, 75).
        Cylinder(s, 30, 20, -1, 8);
        Cylinder(s, 70, 75, -1, 6);
        Assert.RelNear(200 * BackFlat - 50 * Math.PI, Volume(s), 1e-9, "cut flat");
        Ok(s.Call("feature.sheet_refold", A(("name", "Refold"))), s);
        // Folded back: the folded part less the two holes through 2 mm, in the box it had.
        Expect(s, kernel, BackVolume - 50 * Math.PI, new Vec3d(0, 0, 0), new Vec3d(100, 60, 30), "refolded");
        Assert.Near(17185.39816339745, Volume(s), 1e-6);
        Assert.False(s.State.Unfolded.ContainsKey(s.State.Bodies.First().Key));
        Assert.Equal(1, s.State.Sheets[s.State.Bodies.First().Key].Bends.Count);
        var centroid = s.Kernel.MassProperties(Body(s)).Centroid;
        var flat = Flat(s, kernel)!;
        FlatSize(flat, 100, BackFlat, 100 * BackFlat - 25 * Math.PI, 1, "refolded");
        var holes = Circles(flat);
        Assert.True(Math.Abs(holes[0].X - 30) < 1e-9 && Math.Abs(holes[0].Y - 20) < 1e-9 && Math.Abs(holes[0].R - 4) < 1e-9, $"{holes[0]}");
        Assert.True(Math.Abs(holes[1].X - 70) < 1e-9 && Math.Abs(holes[1].Y - 75) < 1e-9 && Math.Abs(holes[1].R - 3) < 1e-9, $"{holes[1]}");

        // The same part cut folded, directly: the wall's hole is 75 - 56 - 4.523893421169302 = 14.476106578830698
        // up the wall, which begins at z = 4: z = 18.476106578830698, drilled along y through the wall.
        s.New();
        PlateWithBack(s);
        Cylinder(s, 30, 20, -1, 8);
        Cylinder(s, 70, 57, 18.476106578830698, 6, "Y");
        Good(s);
        Assert.RelNear(BackVolume - 50 * Math.PI, Volume(s), 1e-9, "cut folded");
        var direct = s.Kernel.MassProperties(Body(s)).Centroid;
        Assert.True(Vec3d.Distance(centroid, direct) < 1e-7, $"centre of mass {centroid} refolded, {direct} cut folded");
        var flatDirect = Flat(s, kernel)!;
        var holesDirect = Circles(flatDirect);
        for (int i = 0; i < 2; i++)
            Assert.True(Math.Abs(holes[i].X - holesDirect[i].X) < 1e-9 && Math.Abs(holes[i].Y - holesDirect[i].Y) < 1e-9 && Math.Abs(holes[i].R - holesDirect[i].R) < 1e-9, $"hole {i}: {holes[i]} and {holesDirect[i]}");
        Assert.RelNear(flat.Area, flatDirect.Area, 1e-12);

        // A slot square to the bend, right across it: x 40 to 50, flat y 50 to 66. On the base 6 (120 mm³), the
        // whole bend (10 × 3 pi = 94.2477796076938), on the wall 66 - 60.5238934211693 = 5.4761065788307
        // (109.522131576614): 323.7699111843078 comes off the folded part, 320 off the flat one.
        s.New();
        PlateWithBack(s);
        Ok(s.Call("feature.sheet_unfold", A()), s);
        Slot(s, 45, 58, 10, 16);
        Assert.RelNear(200 * BackFlat - 320, Volume(s), 1e-9);
        Ok(s.Call("feature.sheet_refold", A()), s);
        Expect(s, kernel, BackVolume - 120 - 10 * Ring90 - 20 * (66 - 56 - Ba90), new Vec3d(0, 0, 0), new Vec3d(100, 60, 30), "slot across the bend, refolded");
        Assert.Near(17018.70788489263, Volume(s), 1e-6);
        flat = Flat(s, kernel)!;
        FlatSize(flat, 100, BackFlat, 100 * BackFlat - 160, 1, "slot across the bend, refolded");
        Assert.Equal(2, flat.Bends[0].Pieces.Count);
        // A cut that ends on the bend (x 60 to 70, flat y 50 to 58: 2 of the 4.5239 into the bend) folds as far
        // round as it reaches: 2 / 4.523893421169302 of the bend's section.
        Assert.True(s.UndoStep()); Assert.True(s.UndoStep());
        Slot(s, 65, 54, 10, 8);
        Ok(s.Call("feature.sheet_refold", A()), s);
        Good(s);
        Assert.RelNear(BackVolume - 120 - 10 * Ring90 - 20 * (66 - 56 - Ba90) - 120 - 10 * Ring90 * 2 / Ba90, Volume(s), 1e-9, "a cut ending on the bend");
        // Nothing cut: Refold gives the folded part back as it was.
        s.New();
        PlateWithBack(s);
        Ok(s.Call("feature.sheet_unfold", A()), s);
        Ok(s.Call("feature.sheet_refold", A()), s);
        Expect(s, kernel, BackVolume, new Vec3d(0, 0, 0), new Vec3d(100, 60, 30), "unfold and refold");
    });

    [Test]
    public static void RefoldRefusesWhatCannotBeFoldedExactly() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;
        PlateWithBack(s);
        // Nothing is unfolded yet; a block is no sheet metal.
        Ok(s.Call("feature.sheet_refold", A()), s);
        Refused(s, "There is no unfolded sheet metal body to fold back.");
        Ok(s.Call("feature.sheet_unfold", A()), s);
        Ok(s.Call("feature.sheet_unfold", A()), s);
        Refused(s, "There is no folded sheet metal body to unfold.");
        Ok(s.Call("feature.sheet_unfold", A(("bodies", new List<string> { s.State.Bodies.First().Key }))), s);
        Refused(s, "is already unfolded. Refold it first.");
        // A round hole on the bend (flat y 56 to 60.52): refused at Refold, naming the bend.
        Cylinder(s, 30, 58, -1, 8);
        Ok(s.Call("feature.sheet_refold", A()), s);
        Refused(s, "crosses the bend made by 'Back' with a side that is neither square to the bend line nor along it", "Move it off the bend, or make it a slot with straight sides square to the bend line.");
        Assert.True(s.UndoStep());
        // A pocket (cut part way): only what goes right through is carried back.
        Cylinder(s, 30, 20, 1, 8);
        Ok(s.Call("feature.sheet_refold", A()), s);
        Refused(s, "Something was cut only part way into", "Make such a feature after Refold");
        Assert.True(s.UndoStep());
        // Metal added while flat: outside the old outline, and inside a hole that was there.
        Ok(s.Call("feature.box", A(("x", "110 mm"), ("y", "20 mm"), ("z", "1 mm"), ("length", "30 mm"), ("width", "10 mm"), ("height", "2 mm"), ("operation", "Join"))), s);
        Ok(s.Call("feature.sheet_refold", A()), s);
        Refused(s, "was changed while it lay flat into something that is no flat sheet", "Make that feature after Refold");
        Assert.True(s.UndoStep());
        // Moved while flat.
        Ok(s.Call("feature.move", A(("bodies", new List<string> { s.State.Bodies.First().Key }), ("dx", "5 mm"))), s);
        Good(s);
        Ok(s.Call("feature.sheet_refold", A()), s);
        Refused(s, "was moved while it lay flat");
        Assert.True(s.UndoStep());
        // After all that the part still folds back whole.
        Ok(s.Call("feature.sheet_refold", A()), s);
        Expect(s, kernel, BackVolume, new Vec3d(0, 0, 0), new Vec3d(100, 60, 30), "refolded after the refusals");

        s.New();
        Ok(s.Call("feature.box", A(("length", "100 mm"), ("width", "60 mm"), ("height", "2 mm"))), s);
        Ok(s.Call("feature.sheet_unfold", A(("bodies", new List<string> { s.State.Bodies.First().Key }))), s);
        Refused(s, "is not a sheet metal body, so it cannot be unfolded");
    });

    [Test]
    public static void UnfoldAndRefoldGoThroughHemsContourFlangesAndBends() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;
        // A channel from its side view (50 wide, 20 high outside, 80 long), a closed hem on one rim, a bend line
        // across the floor: unfolded it is one flat sheet; a hole cut flat in the floor is 2 mm of metal less
        // folded, and the flat pattern afterwards is the flat sheet that was cut.
        Rule(s);
        Lines(s, "XZ", (0, 20, 0, 0), (0, 0, 50, 0), (50, 0, 50, 20));
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Test"), ("length", "80 mm"), ("extent", "Symmetric"), ("name", "Channel"))), s);
        Pick(s, "Y: 50, 0, 20");
        Ok(s.Call("feature.sheet_hem", A(("length", "5 mm"), ("name", "Rim"))), s);
        Good(s);
        // channel 80 × (148 + 6 pi); the hem: wall cut back 2.05, fold 2.1 pi, return 5: 80 × (2.1 pi + 10 - 4.1)
        double folded = 80 * (148 + 6 * Math.PI) + 80 * (HemRing + 5.9);
        Assert.RelNear(folded, Volume(s), 1e-9, "channel with a hem");
        // flat: 74 + 2 × 4.5239 - 2.05 + 2.921681167838508 + 5 = 88.91946801017711 by 80
        double flatLength = 74 + 2 * Ba90 - 2.05 + HemFlat + 5;
        Assert.Near(88.91946801017711, flatLength, 1e-9);
        var before = Flat(s, kernel)!;
        FlatSize(before, flatLength, 80, 80 * flatLength, 3, "channel with a hem");
        Assert.True(s.UndoStep());
        Ok(s.Call("select.none"), s);
        Ok(s.Call("feature.sheet_unfold", A()), s);
        Good(s);
        Assert.RelNear(160 * flatLength, Volume(s), 1e-9, "unfolded");
        // The part lies flat on its longest plate, the floor (42 against the walls' 16): the sheet is where the
        // floor is, from z = 0 to 2, 80 along y. The floor runs from x = 4 to 46; the first wall and its bend lie
        // before it (to 4 - 4.5239 - 16 = -16.5239), the rest after it.
        var box = s.Kernel.Bounds(Body(s));
        Assert.True(Math.Abs(box.Min.Z) < 1e-7 && Math.Abs(box.Max.Z - 2) < 1e-7 && Math.Abs(box.Min.Y + 40) < 1e-7 && Math.Abs(box.Max.Y - 40) < 1e-7, $"flat on the floor: {box.Min} to {box.Max}");
        Assert.Near(4 - Ba90 - 16, box.Min.X, 1e-7);
        Assert.Near(4 - Ba90 - 16 + flatLength, box.Max.X, 1e-7);
        Cylinder(s, 25, 0, -1, 8);
        Assert.RelNear(160 * flatLength - 32 * Math.PI, Volume(s), 1e-9, "cut flat");
        Ok(s.Call("feature.sheet_refold", A()), s);
        Good(s);
        Assert.RelNear(folded - 32 * Math.PI, Volume(s), 1e-9, "refolded");
        Assert.Equal(1, s.Kernel.Solids(Body(s)).Count);
        var after = Flat(s, kernel)!;
        FlatSize(after, flatLength, 80, 80 * flatLength - 16 * Math.PI, 3, "refolded");
        Assert.Equal(1, Circles(after).Count);
    });

    [Test]
    public static void TheConsoleShowsWhatAnInspectToolFound() => Kernels.ForEach((s, kernel) =>
    {
        // A tool that only tells something has its answer in its report: the Console prints it under the status.
        Ok(s.Call("feature.box", A(("length", "20 mm"), ("width", "20 mm"), ("height", "20 mm"))), s);
        var console = new TarazedCad.Core.Scripting.ConsoleInterpreter(s);
        Assert.Equal("{'FINISHED'}\nNo interference.", console.Execute("ops.inspect.interference()"));
        Ok(s.Call("feature.box", A(("x", "10 mm"), ("length", "20 mm"), ("width", "20 mm"), ("height", "20 mm"), ("operation", "NewBody"))), s);
        var said = console.Execute("ops.inspect.interference()");
        Assert.True(said.StartsWith("{'FINISHED'}\n") && said.Contains("∩") && said.Contains("4000.000 mm³"), said);
        // A feature's own Info lines are not results and stay out.
        Assert.Equal("{'FINISHED'}", console.Execute("ops.select.none()"));
    });

    [Test]
    public static void ADrawingViewOfAFlatPatternShowsItsBendLines() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;
        // A wall up at the back and a wall down at the front: flat 100 × 103.0477868423386, the down line at
        // 16 + 2.2619 from the front, the up line 52 + 4.523893421169302 = 56.523893421169302 further on.
        Plate(s);
        Flange(s, new[] { "X: 50, 60, 2" }, ("height", "30 mm"), ("name", "Back"));
        Flange(s, new[] { "X: 50, 0, 2" }, ("height", "20 mm"), ("flip", true), ("name", "Front"));
        var flat = Flat(s, kernel)!;
        string blank = s.State.FlatPatterns[s.Doc.Features.Last().Id].FlatBodyKey;
        // A view from above of the blank alone, full size: its two bend lines are in the view, 100 long each.
        Ok(s.Call("drawing.base_view", A(("orientation", "top"), ("scale", "1:1"), ("bodies", new List<string> { blank }), ("position", "[150, 140]"), ("name", "Blank"))), s);
        var sheet = s.Doc.Drawing.Sheets[0];
        var g = TarazedCad.Core.Drawings.SheetComposer.Compose(s, sheet, wait: true, out _);
        var view = s.Doc.Drawing.FindView("Blank")!.Value.View;
        var lines = TarazedCad.Core.Drawings.DrawingEngine.For(s).Place(s.Doc.Drawing, sheet)[view.Id].Geometry!.BendLines;
        Assert.Equal(2, lines.Count);
        Assert.Equal(1, lines.Count(l => l.Up));
        foreach (var l in lines) Assert.Near(100, Vec2d.Distance(l.A, l.B), 1e-9);
        var up = lines.Single(l => l.Up); var down = lines.Single(l => !l.Up);
        Assert.Near(52 + Ba90, Math.Abs(up.A.Y - down.A.Y), 1e-9, "the two bend lines apart");
        Assert.Near(up.A.Y, up.B.Y, 1e-9);
        // On the sheet: the bend down is one dashed line 100 long (nothing else is dashed: hidden lines are off);
        // the bend up is a chain line, its dashes together shorter than 100 and longer than half of it.
        var tag = "view:" + view.Id;
        var dashed = g.Items.OfType<TarazedCad.Drafting.SheetCurve>().Where(c => c.Tag == tag && c.Class == TarazedCad.Drafting.LineClass.Hidden).ToList();
        Assert.Equal(1, dashed.Count);
        Assert.Near(100, TarazedCad.Drafting.CurveUtil.Length(dashed[0].Curve), 1e-9);
        var chain = g.Items.OfType<TarazedCad.Drafting.SheetCurve>().Where(c => c.Tag == tag && c.Class == TarazedCad.Drafting.LineClass.CenterMark).Sum(c => TarazedCad.Drafting.CurveUtil.Length(c.Curve));
        Assert.True(chain > 50 && chain < 100, $"the chain line's dashes: {chain}");
        // A view from the front sees the blank on edge: no bend lines there. Nor in a view of the folded part.
        Ok(s.Call("drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("bodies", new List<string> { blank }), ("position", "[150, 60]"), ("name", "Edge"))), s);
        Ok(s.Call("drawing.base_view", A(("orientation", "top"), ("scale", "1:1"), ("bodies", new List<string> { s.State.Bodies.First().Key }), ("position", "[300, 140]"), ("name", "Folded"))), s);
        TarazedCad.Core.Drawings.SheetComposer.Compose(s, sheet, wait: true, out _);
        var placed = TarazedCad.Core.Drawings.DrawingEngine.For(s).Place(s.Doc.Drawing, sheet);
        Assert.Equal(0, placed[s.Doc.Drawing.FindView("Edge")!.Value.View.Id].Geometry!.BendLines.Count);
        Assert.Equal(0, placed[s.Doc.Drawing.FindView("Folded")!.Value.View.Id].Geometry!.BendLines.Count);
        Assert.Equal(2, placed[view.Id].Geometry!.BendLines.Count);
    });

    // ---- rules: there when a tool asks, named by the tools, followed and guarded (found using v185) ----

    [Test]
    public static void AToolThatAsksForARuleGetsOneAndNamesIt() => Kernels.ForEach((s, kernel) =>
    {
        // A design with no rule. A Flange made with no rule named: the design gets its starting rules, and the
        // feature names the first (v185 left its Rule empty, and the rules came only after the feature was made).
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = 100.0, Y2 = 60.0 }), s);
        var sketch = s.ActiveSketchId!;
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 0 }), s);
        Assert.Equal(0, s.Doc.SheetMetalRules.Count);
        Ok(s.Call("feature.sheet_flange", A(("name", "Plate"))), s);
        Good(s);
        var plate = (SheetFlangeFeature)s.Doc.Features.Last();
        Assert.Equal(3, s.Doc.SheetMetalRules.Count);
        Assert.Equal("Steel 1.5 mm", plate.Rule, "the Rule is never empty: it names the design's first rule");
        Assert.True(plate.ChoicesFor(nameof(SheetFlangeFeature.Rule))!.SequenceEqual(new[] { "Steel 1.5 mm", "Aluminium 2 mm", "Stainless 1 mm" }), "the Rule field is a list of the design's rules");
        Assert.Equal("sheet.rule", plate.ChoiceEditor(nameof(SheetFlangeFeature.Rule))!.Value.Operator, "with a button to the rules");
        Assert.RelNear(100 * 60 * 1.5, Volume(s), Tol(kernel) * 10, "a plate of the first rule's thickness");
        // A rule named that is not there is said, not swapped for another.
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 0 }), s);
        s.Call("feature.sheet_flange", A(("rule", "Brass"), ("name", "Other")));
        Assert.True(s.Doc.Features.Last().Health == FeatureHealth.Error && s.Doc.Features.Last().HealthMessage!.Contains("There is no sheet metal rule named 'Brass'"), s.Doc.Features.Last().HealthMessage ?? "sound?");
        Ok(s.Call("ed.undo"), s);

        // A design saved with an empty Rule (as v185 wrote it) is the plate it was, and its Rule is named when its
        // dialog is opened.
        plate.Rule = "";
        s.Recompute();
        Good(s);
        Assert.RelNear(100 * 60 * 1.5, Volume(s), Tol(kernel) * 10, "an empty Rule is still the first rule");
        Assert.True(plate.OnInputs(s.Doc, s.State, InputsEvent.Opened) && plate.Rule == "Steel 1.5 mm", "opened: the Rule is named");

        // The rules follow and guard every feature that names them, a Contour Flange as a Flange.
        Ok(s.Call("sketch.create", new { Plane = "XZ" }), s);
        Ok(s.Call("sketch.line", new { X1 = 200.0, Y1 = 30.0, X2 = 200.0, Y2 = 0.0 }), s);
        Ok(s.Call("sketch.line", new { X1 = 200.0, Y1 = 0.0, X2 = 260.0, Y2 = 0.0 }), s);
        var side = s.ActiveSketchId!;
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new { Kind = "Sketch", Key = side }), s);
        Ok(s.Call("feature.sheet_contour_flange", A(("rule", "Stainless 1 mm"), ("length", "40 mm"), ("name", "Angle"))), s);
        Good(s);
        var angle = (SheetContourFlangeFeature)s.Doc.Features.Last();
        Assert.True(SheetRules.Users(s.Doc, 2).Select(f => f.Name).SequenceEqual(new[] { "Angle" }) && SheetRules.Users(s.Doc, 0).Select(f => f.Name).SequenceEqual(new[] { "Plate" }));
        Assert.Equal(0, SheetRules.Users(s.Doc, 1).Count, "nobody uses the aluminium");
        // Renamed: the Contour Flange follows (v185 renamed only for a Flange).
        Ok(s.Call("sheet.rule", A(("name", "Stainless 1 mm"), ("rename_to", "Inox"))), s);
        Assert.Equal("Inox", angle.Rule);
        Good(s);
        // In use: it cannot be removed (v185 let a rule go that only a Contour Flange used, which then failed).
        string said = Said(s, () => Assert.True(s.Call("sheet.rule_remove", A(("name", "Inox"))) == OpStatus.Cancelled));
        Assert.True(said.Contains("The rule is used by Angle"), said);
        Assert.Equal(3, s.Doc.SheetMetalRules.Count);
        // Its thickness changed: the Contour Flange is built again from it.
        double before = s.State.Bodies.Sum(b => s.Kernel.MassProperties(b.Shape!).Volume);
        Ok(s.Call("sheet.rule", A(("name", "Inox"), ("thickness", "2 mm"), ("bend_radius", "2 mm"))), s);
        Good(s);
        Assert.True(s.State.Bodies.Sum(b => s.Kernel.MassProperties(b.Shape!).Volume) > before * 1.2, "editing a rule builds again what uses it");
        // What may stand as a rule, in a sentence; and a name of its own for a new one.
        Assert.Equal("Give the rule a name.", SheetRules.WhyNot(s.Doc, -1, new SheetMetalRule { Name = " " }));
        Assert.Equal("There is already a rule named 'inox'.", SheetRules.WhyNot(s.Doc, -1, new SheetMetalRule { Name = "inox" }));
        Assert.True(SheetRules.WhyNot(s.Doc, 2, new SheetMetalRule { Name = "Inox", Thickness = "0 mm" })!.Contains("the thickness must be more than 0"));
        Assert.Equal(null, SheetRules.WhyNot(s.Doc, 2, new SheetMetalRule { Name = "Inox" }));
        Assert.Equal("Rule 4", SheetRules.FreeName(s.Doc));
    });

    [Test]
    public static void CornerGapIsTakenOffBothWallsWhereverTheRadiusComesFrom() => Kernels.ForEach((s, kernel) =>
    {
        // Corner Type Open, the corner from before (v189 closes the corner to the gap: SheetMetalTests.Corners.cs).
        // Two edges that meet at a corner of a 100 × 60 plate (rule: 2 thick, radius 2). Each wall's bend stops Corner
        // Gap short of the other's, so a gap wider by d takes d off the end of each wall. That is so with the rule's
        // radius and with a radius of the feature's own alike (asked after using v185, where a small gap looked as
        // if it did nothing: with the rule's radius the opening is that radius and the gap, 2.25 mm, 2.5 mm, ...).
        double Section(double r) => Math.PI / 4 * ((r + 2) * (r + 2) - r * r) + 2 * (20 - r - 2);
        foreach (var (own, r) in new[] { (false, 2.0), (true, 0.5) })
        {
            var volumes = new List<double>();
            foreach (var gap in new[] { "0 mm", "0.25 mm", "3 mm" })
            {
                s.New();
                Plate(s);
                var f = (SheetEdgeFlangeFeature)Flange(s, new[] { "X: 50, 0, 2", "Y: 0, 30, 2" }, ("height", "20 mm"), ("corner_gap", gap), ("rule_radius", !own), ("bend_radius", "0.5 mm"), ("corner", "Open"));
                Good(s);
                volumes.Add(Volume(s));
                double g = double.Parse(gap.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
                Assert.True(f.DialogNote!.Contains($"the two walls stand {r + g:0.###} mm apart (the bend radius {r:0.###} mm and the gap {g:0.###} mm)"), f.DialogNote);
            }
            double tol = kernel == "mesh" ? 2e-2 : 1e-7;
            Assert.RelNear(2 * 0.25 * Section(r), volumes[0] - volumes[1], tol, $"{(own ? "own radius" : "the rule's radius")}: a quarter of a millimetre of gap is off both walls");
            Assert.RelNear(2 * 3 * Section(r), volumes[0] - volumes[2], tol, $"{(own ? "own radius" : "the rule's radius")}: 3 mm of gap is off both walls");
        }
    });
}
