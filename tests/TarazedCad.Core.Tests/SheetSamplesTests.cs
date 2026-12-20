using TarazedCad.Core.Assemble;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The three sheet metal examples with a screwed pivot (swing arm, tilting stand, hinged box): each builds with every
/// feature healthy, lays its sheet parts flat to the size worked out by hand, and at both ends and the middle of its
/// joint's travel no body cuts into another (the intersection of every pair of bodies in different components,
/// measured by the kernel in world coordinates: 0 mm³).
/// </summary>
/// <remarks>
/// Flat sizes, with the rule T = 2, R = 2, K = 0.44: a 90 degree bend lies flat as 4.523893421169302 mm; a wall whose
/// height is measured to the outside corner gives (height - 4) mm of flat; a plate loses 4 mm at each edge that is
/// folded with the material inside.
/// </remarks>
public static class SheetSamplesTests
{
    private static readonly double Ba90 = Math.PI / 2 * (2 + 0.44 * 2);

    private static CadSession Run(string sample, out string kernel, int blanks = 2)
    {
        string? path = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && path == null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "samples", sample))) path = Path.Combine(d.FullName, "samples", sample);
        Assert.NotNull(path, $"samples/{sample} not found");
        var (name, create) = Kernels.All().Last();   // the exact kernel in use (OpenCascade when present, else Tarazed's own)
        kernel = name;
        var s = new CadSession(create());
        // The sample writes its DXF relative to the working folder: give it a scratch one.
        string old = Directory.GetCurrentDirectory();
        string tmp = Path.Combine(Path.GetTempPath(), "tarazed_sheet_samples"); Directory.CreateDirectory(tmp);
        Directory.SetCurrentDirectory(tmp);
        try
        {
            var output = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript(File.ReadAllText(path!));
            Assert.False(output.Contains("Error"), output);
        }
        finally { Directory.SetCurrentDirectory(old); }
        Assert.Empty(s.Doc.Features.Where(f => f.Health is FeatureHealth.Error or FeatureHealth.Warning).Select(f => $"{f.Name}: {f.HealthMessage}"));
        BlanksLieClear(s, name, blanks);
        if (Environment.GetEnvironmentVariable("SHEET_SAMPLES_BOUNDS") != null)
        {
            var ec = new EvalContext(s.Kernel, s.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
            foreach (var b in s.State.Bodies.Where(b => b.Shape != null)) { var w = ec.WorldBounds(b); Console.WriteLine($"      {ec.BodyName(b),-22} {w.Min.X,8:F2} {w.Min.Y,8:F2} {w.Min.Z,8:F2}  ..  {w.Max.X,8:F2} {w.Max.Y,8:F2} {w.Max.Z,8:F2}"); }
        }
        return s;
    }

    /// <summary>
    /// The blanks (the flat pattern bodies) lie on the floor, and seen from above each is at least 20 mm clear of the
    /// other blanks and of every other body: none under a part, none on top of another.
    /// </summary>
    private static void BlanksLieClear(CadSession s, string kernel, int count)
    {
        var ec = new EvalContext(s.Kernel, s.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
        var all = s.State.Bodies.Where(b => b.Shape != null).Select(b => (Name: ec.BodyName(b), Box: ec.WorldBounds(b))).ToList();
        var blanks = all.Where(b => b.Name.EndsWith(" flat")).ToList();
        Assert.Equal(count, blanks.Count);
        foreach (var blank in blanks)
        {
            Assert.Near(0, blank.Box.Min.Z, 1e-6, $"[{kernel}] {blank.Name} lies on the floor");
            foreach (var other in all.Where(o => o.Name != blank.Name))
            {
                bool clear = other.Box.Min.X > blank.Box.Max.X + 20 || other.Box.Max.X < blank.Box.Min.X - 20 || other.Box.Min.Y > blank.Box.Max.Y + 20 || other.Box.Max.Y < blank.Box.Min.Y - 20;
                Assert.True(clear, $"[{kernel}] {blank.Name} ({blank.Box.Min} to {blank.Box.Max}) is under or over {other.Name} ({other.Box.Min} to {other.Box.Max})");
            }
        }
    }

    /// <summary>Every pair of solid bodies in different components that share volume, in world coordinates, as the joints stand now.</summary>
    private static List<(string A, string B, double Volume)> Overlaps(CadSession s)
    {
        var ec = new EvalContext(s.Kernel, s.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
        var bodies = s.State.Bodies.Where(b => b.Shape != null).ToList();
        var found = new List<(string, string, double)>();
        int pairs = 0;
        for (int i = 0; i < bodies.Count; i++)
            for (int j = i + 1; j < bodies.Count; j++)
            {
                var a = bodies[i]; var b = bodies[j];
                if (a.ComponentId == b.ComponentId) continue;
                if (!ec.WorldBounds(a).Overlaps(ec.WorldBounds(b), 1e-9)) continue;
                var wa = ec.ComponentToWorld(a.ComponentId); var wb = ec.ComponentToWorld(b.ComponentId);
                var sa = wa.IsIdentity ? a.Shape! : s.Kernel.Transform(a.Shape!, wa);
                var sb = wb.IsIdentity ? b.Shape! : s.Kernel.Transform(b.Shape!, wb);
                // The kernel answers "nothing in common" by name; only that counts as 0. Any other failure of the
                // boolean is a failed measurement and fails the test: it is not read as "no interference".
                double v;
                try { v = s.Kernel.MassProperties(s.Kernel.Boolean(BooleanOp.Intersect, sa, new[] { sb })).Volume; }
                catch (KernelException e) when (e.Message.Contains("got nothing out of combining these bodies")) { v = 0; }
                pairs++;
                if (v > 1e-6) found.Add((ec.BodyName(a), ec.BodyName(b), v));
            }
        Assert.True(pairs > 0, "no pair of bodies was close enough to measure");
        Measured = pairs;
        return found;
    }
    private static int Measured;

    /// <summary>
    /// A nut on its screw as the hardware library draws them: the nut's bore is at the thread's minor diameter (4.134 for
    /// M5) and the screw's shank at the major one (5), so the pair shares the thread itself:
    /// (pi/4)(5² - 4.134²) × 4.7 (the nut's height) = 29.1997 mm³. That is the thread, not a collision; it is the one
    /// overlap these designs may have, and it must be exactly that.
    /// </summary>
    private static readonly double ThreadM5 = Math.PI / 4 * (25 - 4.134 * 4.134) * 4.7;

    private static void ClearAt(CadSession s, string kernel, string sample, string joint, int nuts, params double[] degrees) => ClearAt(s, kernel, sample, joint, nuts, ThreadM5, degrees);

    private static void ClearAt(CadSession s, string kernel, string sample, string joint, int nuts, double thread, double[] degrees)
    {
        foreach (double deg in degrees)
        {
            Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = joint, Value = $"{deg.ToString(System.Globalization.CultureInfo.InvariantCulture)} deg" }), s);
            var hits = Overlaps(s);
            var threads = hits.Where(h => (h.A.Contains("nut") && h.B.Contains("ISO")) || (h.B.Contains("nut") && h.A.Contains("ISO"))).ToList();
            var collisions = hits.Except(threads).ToList();
            Console.WriteLine($"    [{kernel}] {sample}, {joint} at {deg} deg: {Measured} pairs of bodies with boxes that meet; collisions {collisions.Sum(h => h.Volume):F6} mm3"
                + $"; nut on screw thread {string.Join(", ", threads.Select(h => h.Volume.ToString("F4")))} mm3"
                + (collisions.Count == 0 ? "" : " (" + string.Join("; ", collisions.Select(h => $"{h.A} x {h.B}: {h.Volume:F4}")) + ")"));
            Assert.Empty(collisions.Select(h => $"{h.A} cuts into {h.B} by {h.Volume:F4} mm3 at {deg} deg"));
            Assert.Equal(nuts, threads.Count);
            foreach (var t in threads) Assert.Near(thread, t.Volume, 0.02, $"[{kernel}] the thread a nut shares with its screw");
        }
    }

    /// <summary>
    /// A straight pin laid through the design as the joints stand now: the volume it shares with the sheet parts (the
    /// bodies that are not hardware). 0 means the holes it should pass through are in line, and wide enough.
    /// </summary>
    private static double PinCuts(CadSession s, Vec3d from, char axis, double diameter, double length)
    {
        var ec = new EvalContext(s.Kernel, s.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
        var frame = axis == 'X' ? new Frame3d(from, Vec3d.UnitY, Vec3d.UnitZ) : axis == 'Y' ? new Frame3d(from, Vec3d.UnitZ, Vec3d.UnitX) : new Frame3d(from, Vec3d.UnitX, Vec3d.UnitY);
        var pin = s.Kernel.Cylinder(frame, diameter / 2, length);
        double sum = 0;
        foreach (var b in s.State.Bodies.Where(b => b.Shape != null && !ec.BodyName(b).Contains("ISO") && !ec.BodyName(b).Contains("nut") && !ec.BodyName(b).Contains("washer") && !ec.BodyName(b).EndsWith(" flat")))
        {
            var w = ec.ComponentToWorld(b.ComponentId);
            var shape = w.IsIdentity ? b.Shape! : s.Kernel.Transform(b.Shape!, w);
            try { sum += s.Kernel.MassProperties(s.Kernel.Boolean(BooleanOp.Intersect, shape, new[] { pin })).Volume; }
            catch (KernelException e) when (e.Message.Contains("got nothing out of combining these bodies")) { }
        }
        return sum;
    }

    private static void Drive(CadSession s, string joint, double deg) =>
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = joint, Value = $"{deg.ToString(System.Globalization.CultureInfo.InvariantCulture)} deg" }), s);

    private static void FlatIs(CadSession s, string kernel, string feature, double w, double h, int bends)
    {
        var f = s.Doc.Features.First(x => x.Name == feature);
        var flat = s.State.FlatPatterns[f.Id];
        var size = flat.Bounds.Size;
        Assert.Near(Math.Max(w, h), Math.Max(size.X, size.Y), 1e-6, $"[{kernel}] {feature}: long side");
        Assert.Near(Math.Min(w, h), Math.Min(size.X, size.Y), 1e-6, $"[{kernel}] {feature}: short side");
        Assert.Equal(bends, flat.Bends.Count);
    }

    [Test]
    public static void SwingArmBuildsLiesFlatAndSwingsClear()
    {
        using var s = Run("swing_arm.apxs", out var k);
        Assert.Equal(1, s.State.Joints.Count);
        // Bracket: base 40 - 2 x 4 = 32, two bends, two ears of 50 - 4 = 46: 32 + 2 x 4.5239 + 92 = 133.0478 by 60.
        FlatIs(s, k, "Bracket Flat Pattern", 60, 32 + 2 * Ba90 + 92, 2);
        // Arm: web 35 - 8 = 27, two bends, two walls of 24 - 4 = 20: 27 + 9.0478 + 40 = 76.0478 by 134.
        FlatIs(s, k, "Arm Flat Pattern", 134, 27 + 2 * Ba90 + 40, 2);
        ClearAt(s, k, "swing arm", "Pivot", 1, -8, 0, 43.5, 90, 95);
        // The locking pin: with the arm down (0) a 4 mm pin goes through both ears and both arm walls at the lower
        // holes (x 44, z 30), and with the arm out (90) at the upper ones (x 30, z 44); holes 4.2.
        Drive(s, "Pivot", 0);
        double down = PinCuts(s, new Vec3d(44, -1, 30), 'Y', 4, 42);
        Drive(s, "Pivot", 45);
        double wrong = PinCuts(s, new Vec3d(44, -1, 30), 'Y', 4, 42);
        Drive(s, "Pivot", 90);
        double outAt90 = PinCuts(s, new Vec3d(30, -1, 44), 'Y', 4, 42);
        Console.WriteLine($"    [{k}] swing arm: a 4 mm locking pin cuts {down:F6} mm3 at 0 deg, {outAt90:F6} mm3 at 90 deg; in the 0 deg holes with the arm at 45 it cuts {wrong:F4} mm3");
        Assert.Near(0, down, 1e-6, $"[{k}] the locking holes line up with the arm down");
        Assert.Near(0, outAt90, 1e-6, $"[{k}] the locking holes line up with the arm out");
        // Half way, the arm's two walls are in the pin's way, whole: 2 × pi × 2² × 2 = 50.2655 mm³.
        Assert.Near(16 * Math.PI, wrong, 1e-3, $"[{k}] half way the arm's walls block the lower holes");
    }

    [Test]
    public static void TiltStandBuildsLiesFlatAndTiltsClear()
    {
        using var s = Run("tilt_stand.apxs", out var k);
        Assert.Equal(1, s.State.Joints.Count);
        // The rule here is T = 1.5, R = 1.5, K = 0.42: a bend takes R + T = 3 mm and lies flat as
        // (pi/2)(1.5 + 0.42 × 1.5) = 3.345795 mm.
        double ba = Math.PI / 2 * (1.5 + 0.42 * 1.5);
        // Base: 120 - 2 × 3 = 114, two bends, two ears of 85 - 3 = 82: 114 + 6.6916 + 164 = 284.6916 by 80.
        FlatIs(s, k, "Base Flat Pattern", 114 + 2 * ba + 164, 80, 2);
        // Cradle: across 116 - 6 = 110, two bends, two cheeks of 30 - 3 = 27: 170.6916; front to back 90 - 3 = 87, a
        // bend, a lip of 12 - 3 = 9: 99.3458.
        FlatIs(s, k, "Cradle Flat Pattern", 110 + 2 * ba + 54, 87 + ba + 9, 3);
        ClearAt(s, k, "tilting stand", "Tilt", 2, -10, 0, 25, 60);
        // The clamp holes: at 0, 15, 30 and 45 degrees a 4 mm pin goes through an ear's hole and the cheek's behind it
        // without touching either (holes 4.5); half way between two holes it does not.
        foreach (double deg in new[] { 0.0, 15, 30, 45 })
        {
            Drive(s, "Tilt", deg);
            double a = deg * Math.PI / 180;
            double cut = PinCuts(s, new Vec3d(-1, 40 + 30 * Math.Cos(a), 55 + 30 * Math.Sin(a)), 'X', 4, 6);
            Console.WriteLine($"    [{k}] tilting stand at {deg} deg: a 4 mm clamp pin through ear and cheek cuts {cut:F6} mm3");
            Assert.Near(0, cut, 1e-6, $"[{k}] the clamp holes line up at {deg} degrees");
        }
        Drive(s, "Tilt", 22.5);
        double off = PinCuts(s, new Vec3d(-1, 40 + 30 * Math.Cos(Math.PI / 6), 55 + 30 * Math.Sin(Math.PI / 6)), 'X', 4, 6);
        Console.WriteLine($"    [{k}] tilting stand at 22.5 deg: the same pin in the 30 degree hole cuts {off:F4} mm3 of the cheek");
        // The cheek's hole (4.5) is by then 2 × 30 × sin(3.75°) = 3.9240 mm from the pin (4): the two circles still share
        // a sliver (a lens of 0.3566 mm²), so the pin meets 1.5 × (pi × 2² - 0.3566) = 18.3147 mm³ of the cheek.
        double d = 60 * Math.Sin(3.75 * Math.PI / 180), r1 = 2, r2 = 2.25;
        double lens = r1 * r1 * Math.Acos((d * d + r1 * r1 - r2 * r2) / (2 * d * r1)) + r2 * r2 * Math.Acos((d * d + r2 * r2 - r1 * r1) / (2 * d * r2))
            - 0.5 * Math.Sqrt((-d + r1 + r2) * (d + r1 - r2) * (d - r1 + r2) * (d + r1 + r2));
        Assert.Near(1.5 * (4 * Math.PI - lens), off, 1e-3, $"[{k}] between two clamp holes the pin meets the cheek");
    }

    [Test]
    public static void HingedBoxBuildsLiesFlatAndOpensClear()
    {
        using var s = Run("hinged_box.apxs", out var k);
        Assert.Equal(1, s.State.Joints.Count);
        Assert.Equal(5, s.Doc.Explode!.Steps.Count);
        // The rule here is T = 1, R = 1, K = 0.44: a bend takes 2 mm and lies flat as (pi/2)(1 + 0.44) = 2.261947 mm.
        double ba = Math.PI / 2 * 1.44;
        // Tray: 140 - 4 = 136, two bends, two walls of 24 - 2 = 22: 184.5239; the other way 90 - 4 = 86: 134.5239.
        FlatIs(s, k, "Tray Flat Pattern", 136 + 2 * ba + 44, 86 + 2 * ba + 44, 4);
        // Lid: 143 - 4 = 139, two bends, two skirts of 28 - 2 = 26: 195.5239; front to back 91.5 - 2 = 89.5, a bend,
        // a skirt of 26: 117.7619.
        FlatIs(s, k, "Lid Flat Pattern", 139 + 2 * ba + 52, 89.5 + ba + 26, 3);
        // The cable slot crosses the back wall's bend: that bend line is drawn in two pieces, either side of the slot,
        // (136 - 2 × 2 - 12) / 2 = 60 mm each. The corners are closed (Corner Type Butt, v189): the back wall runs
        // through, and its bend stops the corner relief's reach (thickness + bend radius = 2) short of each end, where
        // the side walls' bends begin. (Before v189: the corner gap, 0.25, short of each end: (136 - 0.5 - 12) / 2.)
        var tray = s.State.FlatPatterns[s.Doc.Features.First(f => f.Name == "Tray Flat Pattern").Id];
        var cut = tray.Bends.Where(b => b.Pieces.Count == 2).ToList();
        Assert.Equal(1, cut.Count);
        Assert.Near(120, cut[0].Length, 1e-6, $"[{k}] the back bend line less the slot");
        // An M3 nut on its screw shares the thread: (pi/4)(3² - 2.459²) × 2.4 = 5.5667 mm³.
        ClearAt(s, k, "hinged box", "Hinge", 2, Math.PI / 4 * (9 - 2.459 * 2.459) * 2.4, new[] { 0.0, 55, 110 });
        // Open at 110 degrees the lid's back corner is the lowest point of the lid: the pivot is 17 off the table,
        // the corner 8 behind and 19 above it: 17 - 8 sin 110° + 19 cos 110° = 2.984 mm off the table.
        var ec = new EvalContext(s.Kernel, s.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
        var lid = s.State.Bodies.First(b => ec.BodyName(b) == "Lid");
        double low = ec.MeshOf(lid).Positions.Min(p => ec.ComponentToWorld(lid.ComponentId).TransformPoint(p).Z);
        Console.WriteLine($"    [{k}] hinged box at 110 deg: the lid's lowest point is {low:F3} mm off the table");
        Assert.Near(17 - 8 * Math.Sin(110 * Math.PI / 180) + 19 * Math.Cos(110 * Math.PI / 180), low, 1e-3, $"[{k}] the lid's back corner at full travel");
    }

    [Test]
    public static void ToolTrayBuildsWithItsSlotsCutFlatAndLiesFlat()
    {
        using var s = Run("sheet_tray.apxs", out var k, blanks: 1);
        // The rule here is T = 1, R = 1, K = 0.44. A square bend: section (pi/4)(4 - 1) = 0.75 pi, flat width
        // (pi/2)(1.44) = 2.261947. A closed hem (inside radius 0.05): section (pi/2)(1.05² - 0.05²) = 0.55 pi, flat
        // width pi (0.05 + 0.44) = 1.539380; it cuts its wall back 1.05. The 45 degree tool rest: section
        // (pi/8)(3) = 0.375 pi, flat width (pi/4)(1.44) = 1.130973.
        double ba = Math.PI / 2 * 1.44, hem = Math.PI * 0.49, ring = 0.75 * Math.PI, hemRing = 0.55 * Math.PI;
        // Across the tray: back wall 60 - 2 = 58, bend, floor 120 - 4 = 116, bend, front wall 28 - 2 - 1.05 = 24.95,
        // the hem's fold, its return 6: 211.0132738. Along it: floor 220 - 4 = 216 and at each end a bend, a wall of
        // 24.95, a fold and 6: 285.5026542. The tool rest's bend adds nothing: it is made of the wall's own sheet.
        FlatIs(s, k, "Tray Flat Pattern", 58 + ba + 116 + ba + 24.95 + hem + 6, 216 + 2 * (ba + 24.95 + hem + 6), 8);
        var flat = s.State.FlatPatterns[s.Doc.Features.First(f => f.Name == "Tray Flat Pattern").Id];
        Assert.Near(211.0132738, Math.Min(flat.Bounds.Size.X, flat.Bounds.Size.Y), 1e-6);
        Assert.Near(285.5026542, Math.Max(flat.Bounds.Size.X, flat.Bounds.Size.Y), 1e-6);
        // The three drain slots, cut while the tray lay flat, are in the blank as three holes, and the floor's front
        // bend line is drawn in four pieces: 220 less 3 × 6.
        Assert.Equal(3, flat.Regions.Single().Holes.Count);
        var cut = flat.Bends.Where(b => b.Pieces.Count == 4).ToList();
        Assert.Equal(1, cut.Count);
        Assert.Near(202, cut[0].Length, 1e-6, $"[{k}] the front bend line less the slots");
        Assert.Equal("down down down down up up up up", string.Join(" ", flat.Bends.Select(b => b.Up ? "up" : "down").OrderBy(x => x)));
        // The folded tray, by hand:
        //   the section (58 + 116 + 26 + 2 × 0.75 pi) × 220                                   = 45036.7255756
        //   each end: the floor's whole end edge (116) is cut back 2 (-232). The end wall meets the back and front
        //     walls, made before it, at closed corners (Corner Type Butt, v189): they run through, and it stops the
        //     corner gap (0.25) short of their inside faces (x = 1 and 119), so it is 117.5 wide: 26 × 117.5 = 3055.
        //     Its bend stops the corner relief's reach (2) short of theirs (x = 2 and 118): 0.75 pi × 112; and a
        //     quarter round of radius 2 is cut from the floor where the bends meet: -pi at each corner, two.
        //     3080.6105976, twice                                                               =  6161.2211952
        //   the tool rest: 1.130973 × 220 of wall becomes 0.375 pi × 220 of bend              =    10.3672554
        //   the front hem: wall cut back 1.05 (-231), fold 0.55 pi × 220, return 6 × 220      =  1469.1327111
        //   the end hems, 117.5 long: (-1.05 + 0.55 pi + 6) × 117.5, twice                    =  1569.3008505
        //   the slots: each 22 × 6 + 9 pi = 160.2743339 mm² flat; folded, its 6 × 2.261947 of bend strip is
        //     6 × 0.75 pi of bend: 160.8398206 each, three                                    =  -482.5194618
        //                                                                                      = 53764.2281265
        // (Before v189, with the corner from before: the end walls 115.5 wide, their bends as long, no relief, the end
        // hems 115.5 long: 53662.5763543.)
        double tray = (200 + 2 * ring) * 220 + 2 * (-232 + 112 * ring + 117.5 * 26 - 2 * Math.PI) + 220 * (0.375 * Math.PI - Math.PI / 4 * 1.44)
            + 220 * (-1.05 + hemRing + 6) + 2 * 117.5 * (-1.05 + hemRing + 6) - 3 * (132 + 9 * Math.PI - 6 * ba + 6 * ring);
        Assert.Near(53764.2281265, tray, 1e-6);
        var ec = new EvalContext(s.Kernel, s.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
        var body = s.State.Bodies.First(b => ec.BodyName(b) == "Tray");
        Assert.RelNear(tray, s.Kernel.MassProperties(body.Shape!).Volume, 1e-9, $"[{k}] the tray's volume");
        Assert.Equal(1, s.Kernel.Solids(body.Shape!).Count);
        // The blank is the flat pattern, 1 mm thick: what the tray holds less what its bends stretch.
        var blank = s.State.Bodies.First(b => ec.BodyName(b) == "Tray flat");
        Assert.RelNear(flat.Area, s.Kernel.MassProperties(blank.Shape!).Volume, 1e-9, $"[{k}] the blank's volume");
        // It stands on the table inside its drawn sizes: 120 wide but for the tool rest and the front hem (1.1
        // outside the front wall), 220 long but for the end hems; nothing is unfolded any more.
        var box = ec.WorldBounds(body);
        Assert.True(Math.Abs(box.Min.Z) < 1e-7 && Math.Abs(box.Max.X - 121.1) < 1e-7 && Math.Abs(box.Min.Y + 111.1) < 1e-7 && Math.Abs(box.Max.Y - 111.1) < 1e-7, $"[{k}] the tray's box: {box.Min} to {box.Max}");
        Assert.Equal(0, s.State.Unfolded.Count);
        Console.WriteLine($"    [{k}] tool tray: volume {s.Kernel.MassProperties(body.Shape!).Volume:F4} mm3 (by hand {tray:F4}); flat {flat.Bounds.Size.X:F4} x {flat.Bounds.Size.Y:F4} mm");
    }
}
