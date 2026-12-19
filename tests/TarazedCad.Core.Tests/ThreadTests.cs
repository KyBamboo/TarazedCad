using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Core.Threads;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Thread tables, the Thread feature (cosmetic and modelled) and tapped holes, on both kernels.</summary>
public static class ThreadTests
{
    internal static int CylinderFace(CadSession s, EvalBody b, double radius)
    {
        var mesh = b.Mesh(s.Kernel, s.Evaluator.Tessellation);
        for (int f = 0; f < mesh.Faces.Count; f++)
            if (mesh.Faces[f].Kind == SurfaceKind.Cylinder && Math.Abs(mesh.Faces[f].Radius - radius) < 1e-3) return f;
        throw new AssertionException($"no cylinder of radius {radius} on {b.Key}");
    }

    /// <summary>20×20×10 plate (z 0..10) with a through hole of the given diameter at the origin.</summary>
    internal static EvalBody PlateWithHole(CadSession s, double holeDia)
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "20 mm", ["width"] = "20 mm", ["height"] = "10 mm" }), s);
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = $"{holeDia} mm", ["height"] = "30 mm", ["operation"] = "Cut" }), s);
        Assert.Equal(1, s.State.Bodies.Count);
        return s.State.Bodies[0];
    }

    /// <summary>Volume of an internal ISO 68-1 groove in material outside radius R over an axial window L (exact for a uniform helix).</summary>
    internal static double InternalGrooveVolume(ThreadSize t, double R, double L)
    {
        double P = t.Pitch, rMaj = t.MajorDiameter / 2, rMin = t.BasicMinorDiameter / 2;
        double W(double r) => P / 8 + (rMaj - r) / (rMaj - rMin) * (5 * P / 8); // space width between the nut's flanks
        int n = 2000; double sum = 0, a = Math.Max(R, rMin), h = (rMaj - a) / n;
        for (int i = 0; i < n; i++) { var r = a + (i + 0.5) * h; sum += r * W(r) * h; }
        return L / P * MathX.TwoPi * sum;
    }

    [Test]
    public static void TablesMatchPublishedValues()
    {
        // ISO 261 pitch, ISO 2306 tap drill.
        var m3 = ThreadTables.Find("M3")!;
        Assert.Equal("M3x0.5", m3.Name); Assert.Near(0.5, m3.Pitch, 1e-12); Assert.Near(2.5, m3.TapDrill, 1e-12);
        Assert.Near(10.2, ThreadTables.Find("M12x1.75")!.TapDrill, 1e-12);
        Assert.Near(1.25, ThreadTables.Find("M1.6")!.TapDrill, 1e-12);
        Assert.Near(21.0, ThreadTables.Find("M24")!.TapDrill, 1e-12);
        Assert.Near(8.8, ThreadTables.Find("M10x1.25", ThreadStandard.MetricFine)!.TapDrill, 1e-12);
        // ISO 68-1 basic minor diameter of M3 (ISO 724): 2.459 mm.
        Assert.Near(2.459, m3.BasicMinorDiameter, 5e-4);
        // ASME B1.1: #4-40 major 0.112 in, 1/4-36 UNS for SMA (major 0.250 in, 36 TPI), tap drills #43 / #2.
        var n4 = ThreadTables.Find("#4-40")!;
        Assert.Near(0.112 * 25.4, n4.MajorDiameter, 1e-9); Assert.Near(40, n4.Tpi, 1e-9); Assert.Near(0.0890 * 25.4, n4.TapDrill, 1e-9);
        Assert.Equal(n4, ThreadTables.Find("4-40 UNC-2B"));
        Assert.Equal(n4, ThreadTables.Find("No. 4-40"));
        var sma = ThreadTables.Find("1/4-36")!;
        Assert.Equal(ThreadStandard.UNS, sma.Standard); Assert.Near(36, sma.Tpi, 1e-9); Assert.Near(0.221 * 25.4, sma.TapDrill, 1e-9);
        Assert.Near(0.2010 * 25.4, ThreadTables.Find("1/4-20")!.TapDrill, 1e-9);
        Assert.Near(0.4531 * 25.4, ThreadTables.Find("1/2-20")!.TapDrill, 1e-9);
        // Coverage: M1.6–M24 coarse and fine, #2 through 1/2" UNC/UNF.
        Assert.True(ThreadTables.Of(ThreadStandard.MetricCoarse).Count() == 17);
        Assert.True(ThreadTables.Of(ThreadStandard.MetricFine).Count() >= 20);
        Assert.True(ThreadTables.Find("#2-56") != null && ThreadTables.Find("1/2-13") != null && ThreadTables.Find("#2-64") != null && ThreadTables.Find("1/2-20") != null);
        // Designations.
        Assert.Equal("M3x0.5 - 6H", ThreadTables.Designation(m3, null, true));
        Assert.Equal("M3x0.5 - 6g", ThreadTables.Designation(m3, null, false));
        Assert.Equal("1/4-36 UNS-2B", ThreadTables.Designation(sma, null, true));
        Assert.Equal("#4-40 UNC-2A LH", ThreadTables.Designation(n4, null, false, leftHanded: true));
        // Clearance holes: ISO 273 and ASME B18.2.8.
        Assert.Near(3.2, ThreadTables.ClearanceHole(m3, ClearanceFit.Close)!.Value, 1e-12);
        Assert.Near(3.4, ThreadTables.ClearanceHole(m3, ClearanceFit.Normal)!.Value, 1e-12);
        Assert.Near(3.6, ThreadTables.ClearanceHole(m3, ClearanceFit.Loose)!.Value, 1e-12);
        Assert.Near(9.0, ThreadTables.ClearanceHole(ThreadTables.Find("M8")!, ClearanceFit.Normal)!.Value, 1e-12);
        Assert.Near(0.128 * 25.4, ThreadTables.ClearanceHole(n4, ClearanceFit.Normal)!.Value, 1e-9);
        Assert.Near(0.281 * 25.4, ThreadTables.ClearanceHole(ThreadTables.Find("1/4-20")!, ClearanceFit.Normal)!.Value, 1e-9);
        // Best fits used by Auto sizing.
        Assert.Equal("M3x0.5", ThreadTables.ClosestByHole(ThreadStandard.MetricCoarse, 2.5).Name);
        Assert.Equal("M6x1", ThreadTables.ClosestByMajor(ThreadStandard.MetricCoarse, 6.0).Name);
        Assert.Equal("#6-32", ThreadTables.ClosestByHole(ThreadStandard.UNC, 0.1065 * 25.4).Name);
    }

    [Test]
    public static void ThreadWorldPositionFollowsJoints() => Kernels.ForEach((s, kernel) =>
    {
        // A threaded plate modelled at x = 100 is made a component and seated on a grounded base by a rigid joint: the
        // joint, not the stored component transform, says where the thread is.
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "10 mm", ["name"] = "Base box" }), s);
        Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = "Base", ["bodies"] = new List<string> { "Base box" } }), s);
        Kernels.Ok(s.Call("component.ground", new { Component = "Base" }), s);
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "100 mm", ["length"] = "20 mm", ["width"] = "20 mm", ["height"] = "10 mm", ["operation"] = "NewBody", ["name"] = "Plate box" }), s);
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["center_x"] = "100 mm", ["diameter"] = "2.5 mm", ["height"] = "30 mm", ["operation"] = "Cut" }), s);
        var plate = s.State.Bodies.Single(b => b.Key.StartsWith(s.Doc.Features.First(f => f.Name == "Plate box").Id + ".", StringComparison.Ordinal));
        Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = plate.Key, Index = CylinderFace(s, plate, 1.25) }), s);
        Kernels.Ok(s.Call("feature.thread", new Dictionary<string, object?> { ["size"] = "M3x0.5" }), s);
        Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = "Plate", ["bodies"] = new List<string> { plate.Key } }), s);
        Kernels.Ok(s.Call("assembly.joint", new Dictionary<string, object?> { ["type"] = "Rigid", ["component1"] = "Plate", ["origin1"] = "face -Z", ["component2"] = "Base", ["origin2"] = "face +Z" }), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        var t = ThreadService.Query(s).Single();
        var ec = new EvalContext(s.Kernel, s.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
        var expected = ec.ComponentToWorld(s.State.Body(plate.Key)!.ComponentId).TransformPoint(t.Record.Origin);
        // The plate's bottom centre (100, 0, 0) sits on the base's top centre (0, 0, 10): the hole axis is at x = y = 0.
        Assert.Near(0, Vec3d.Distance(expected, t.WorldStart), 1e-6, $"thread at {t.WorldStart}, plate places it at {expected}");
        Assert.Near(0, t.WorldStart.X, 1e-6); Assert.Near(0, t.WorldStart.Y, 1e-6); Assert.Near(20, t.WorldStart.Z, 1e-3);
    });

    [Test]
    public static void CosmeticThreadStoresSpecWithoutChangingGeometry() => Kernels.ForEach((s, kernel) =>
    {
        var body = PlateWithHole(s, 2.5);
        var vol = Kernels.Volume(s);
        var face = CylinderFace(s, body, 1.25);
        Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = face }), s);
        Kernels.Ok(s.Call("feature.thread", new Dictionary<string, object?> { ["size"] = "M3x0.5" }), s);
        var f = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        Assert.RelNear(vol, Kernels.Volume(s), 1e-12);
        var t = ThreadService.Query(s).Single();
        Assert.Equal("M3x0.5 - 6H", t.Designation);
        Assert.True(t.Internal && !t.Modeled);
        Assert.Near(10, t.Length, 1e-3);
        Assert.Near(2.5, t.FaceDiameter, 1e-6);
        Assert.Equal(face, t.FaceIndex);
        Assert.Equal(body.Key, t.BodyKey);
        // Both ends are open (through hole): the thread starts at the top (higher Z).
        Assert.Near(10, t.WorldStart.Z, 1e-3);
        Assert.Near(-1, t.WorldDirection.Z, 1e-9);
        Assert.True(ThreadService.DisplayLines(t).Count == 3);
        // Auto size from the hole: a 2.5 mm hole is the M3 tap drill; partial length and external class.
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Id, Property = "size", Value = "Auto" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Id, Property = "full_length", Value = false }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Id, Property = "length", Value = "4 mm" }), s);
        t = ThreadService.Query(s).Single();
        Assert.Equal("M3x0.5 - 6H", t.Designation);
        Assert.Near(4, t.Length, 1e-9);
    });

    [Test]
    public static void ModeledInternalThreadCutsTheBasicProfile() => Kernels.ForEach((s, kernel) =>
    {
        var body = PlateWithHole(s, 5.0);
        var vol = Kernels.Volume(s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = CylinderFace(s, body, 2.5) }), s);
        Kernels.Ok(s.Call("feature.thread", new Dictionary<string, object?> { ["size"] = "M6x1", ["modeled"] = true }), s);
        var f = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        var b = s.State.Bodies.Single();
        Assert.True(s.Kernel.IsValid(b.Shape!, out var problem), problem);
        if (kernel == "tarazed") Assert.True(b.Shape is HybridShape { IsNative: true }, "the groove is swept and cut by the Tarazed kernel itself");
        var removed = vol - Kernels.Volume(s);
        var expected = InternalGrooveVolume(ThreadTables.Find("M6x1")!, 2.5, 10);
        // OpenCascade: a through thread runs out before the far end (c1 = L − half groove − 0.32 P); the groove volume in
        // the plate scales with the axial travel of its end.
        if (kernel != "mesh") expected *= (10 - (0.375 + 0.05 * Math.Tan(Math.PI / 6)) - 0.32) / 10;
        Assert.RelNear(expected, removed, kernel == "mesh" ? 0.05 : 0.01);
        var t = ThreadService.Query(s).Single();
        Assert.True(t.Modeled && t.Internal);
        Assert.Equal(-1, t.FaceIndex);
        Assert.Equal("M6x1 - 6H", t.Designation);
    });

    /// <summary>20×20×10 plate (z 0..10) and a point sketch on XY at (x, y) for holes drilled up from the bottom.</summary>
    internal static string PlateAndPoint(CadSession s, double x = 0, double y = 0)
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "20 mm", ["width"] = "20 mm", ["height"] = "10 mm" }), s);
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Kernels.Ok(s.Call("sketch.point", new { X = x, Y = y }), s);
        var id = s.ActiveSketchId!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        return id;
    }

    /// <summary>A sketch on XY with one point at (x, y) (no body).</summary>
    internal static string PlateAndPointOnly(CadSession s, double x, double y)
    {
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Kernels.Ok(s.Call("sketch.point", new { X = x, Y = y }), s);
        var id = s.ActiveSketchId!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        return id;
    }

    [Test]
    public static void TappedHoleUsesTapDrillAndAddsThread() => Kernels.ForEach((s, kernel) =>
    {
        var sk = PlateAndPoint(s);
        Kernels.Ok(s.Call("feature.hole", new Dictionary<string, object?>
        {
            ["point_sketch"] = sk, ["flip"] = true, ["depth"] = "8 mm", ["tap"] = "Tapped", ["tap_size"] = "M3x0.5",
        }), s);
        var hole = (HoleFeature)s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, hole.Health, hole.HealthMessage);
        var body = s.State.Bodies.Single();
        CylinderFace(s, body, 2.5 / 2); // drilled at the ISO 2306 tap drill
        var t = ThreadService.Query(s).Single();
        Assert.Equal("M3x0.5 - 6H", t.Designation);
        Assert.True(t.Internal);
        Assert.Near(8, t.Length, 1e-3);          // full depth of the cylindrical part (the drill point is not threaded)
        Assert.Near(0, t.WorldStart.Z, 1e-3);    // starts at the hole entry
        Assert.Near(1, t.WorldDirection.Z, 1e-9);
        // Partial thread depth and an inch size: #4-40 UNC → #43 drill (0.089 in).
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = hole.Id, Property = "thread_full_depth", Value = false }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = hole.Id, Property = "thread_depth", Value = "5 mm" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = hole.Id, Property = "thread_standard", Value = "UNC" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = hole.Id, Property = "tap_size", Value = "#4-40" }), s);
        Assert.Equal(FeatureHealth.Ok, hole.Health, hole.HealthMessage);
        CylinderFace(s, s.State.Bodies.Single(), 0.0890 * 25.4 / 2);
        t = ThreadService.Query(s).Single();
        Assert.Equal("#4-40 UNC-2B", t.Designation);
        Assert.Near(5, t.Length, 1e-9);
        // Clearance hole: ISO 273 normal (medium) series for M3 = 3.4 mm, no thread.
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = hole.Id, Property = "tap", Value = "Clearance" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = hole.Id, Property = "thread_standard", Value = "MetricCoarse" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = hole.Id, Property = "tap_size", Value = "M3x0.5" }), s);
        CylinderFace(s, s.State.Bodies.Single(), 3.4 / 2);
        Assert.Empty(ThreadService.Query(s));
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = hole.Id, Property = "fit", Value = "Close" }), s);
        CylinderFace(s, s.State.Bodies.Single(), 3.2 / 2);
    });

    [Test]
    public static void ModeledTappedHoleForSmaThread() => Kernels.ForEach((s, kernel) =>
    {
        // 1/4-36 UNS (SMA bulkhead thread) tapped through a 10 mm plate, modelled.
        var sk = PlateAndPoint(s, 3, -2);
        Kernels.Ok(s.Call("feature.hole", new Dictionary<string, object?>
        {
            ["point_sketch"] = sk, ["flip"] = true, ["extent"] = "ThroughAll", ["tap"] = "Tapped", ["thread_standard"] = "UNS",
            ["tap_size"] = "1/4-36", ["thread_modeled"] = true,
        }), s);
        var hole = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, hole.Health, hole.HealthMessage);
        var b = s.State.Bodies.Single();
        Assert.True(s.Kernel.IsValid(b.Shape!, out var problem), problem);
        if (kernel == "tarazed") Assert.True(b.Shape is HybridShape { IsNative: true }, "the tapped hole is the Tarazed kernel's own");
        var drilled = 20 * 20 * 10 - Math.PI * Math.Pow(0.221 * 25.4 / 2, 2) * 10;
        var groove = drilled - Kernels.Volume(s);
        var expected = InternalGrooveVolume(ThreadTables.Find("1/4-36")!, 0.221 * 25.4 / 2, 10);
        if (kernel != "mesh") expected *= (10 - (0.375 + 0.05 * Math.Tan(Math.PI / 6)) * 25.4 / 36 - 0.32 * 25.4 / 36) / 10;
        Assert.RelNear(expected, groove, kernel == "mesh" ? 0.06 : 0.02);
        var t = ThreadService.Query(s).Single();
        Assert.Equal("1/4-36 UNS-2B", t.Designation);
        Assert.True(t.Modeled);
        Assert.Near(3, t.WorldStart.X, 1e-6); Assert.Near(-2, t.WorldStart.Y, 1e-6);
    });

    [Test]
    public static void ModeledExternalThreadOnShaft() => Kernels.ForEach((s, kernel) =>
    {
        // M8x1.25 on a Ø8 × 12 mm shaft standing on the XY plane.
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "8 mm", ["height"] = "12 mm" }), s);
        var body = s.State.Bodies.Single();
        var vol = Kernels.Volume(s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = CylinderFace(s, body, 4) }), s);
        Kernels.Ok(s.Call("feature.thread", new Dictionary<string, object?> { ["size"] = "Auto", ["modeled"] = true }), s);
        var f = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        var t = ThreadService.Query(s).Single();
        Assert.Equal("M8x1.25 - 6g", t.Designation);
        Assert.False(t.Internal);
        Assert.True(s.Kernel.IsValid(s.State.Bodies.Single().Shape!, out var problem), problem);
        if (kernel == "tarazed") Assert.True(s.State.Bodies.Single().Shape is HybridShape { IsNative: true }, "the groove is swept and cut by the Tarazed kernel itself");
        // Groove between the external teeth: width P/4 at the minor diameter growing to 7P/8 at the major diameter.
        var size = ThreadTables.Find("M8x1.25")!;
        double P = size.Pitch, rMaj = 4, rMin = size.BasicMinorDiameter / 2;
        double sum = 0; int n = 2000; double h = (rMaj - rMin) / n;
        for (int i = 0; i < n; i++) { var r = rMin + (i + 0.5) * h; sum += r * (P / 4 + (r - rMin) / (rMaj - rMin) * 5 * P / 8) * h; }
        var expected = 12 / P * MathX.TwoPi * sum;
        if (kernel != "mesh") expected *= (12 - (0.4375 + 0.05 * Math.Tan(Math.PI / 6)) * P - 0.32 * P) / 12;
        Assert.RelNear(expected, vol - Kernels.Volume(s), kernel == "mesh" ? 0.05 : 0.01);
    });

    /// <summary>
    /// A bolt: a shank with a chamfered end, threaded all along and left-handed, then joined to its head, with a
    /// flat milled across the thread and a slot sawn into the end. On the Tarazed kernel all of it is its own work;
    /// the thread goes out through the chamfer, and the flat and the slot cut across the flanks.
    /// </summary>
    [Test]
    public static void AThreadedBoltIsWorkedOnFurther() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["z"] = "5 mm", ["diameter"] = "8 mm", ["height"] = "20 mm" }), s);
        var body = s.State.Bodies.Single();
        Kernels.Ok(s.Call("select.edges", new Dictionary<string, object?> { ["body"] = body.Key, ["kind"] = "circular", ["where"] = "top" }), s);
        Kernels.Ok(s.Call("feature.chamfer", new Dictionary<string, object?> { ["distance"] = "1 mm" }), s);
        Kernels.Ok(s.Call("select.none"), s);
        body = s.State.Bodies.Single();
        double plain = Kernels.Volume(s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = CylinderFace(s, body, 4) }), s);
        Kernels.Ok(s.Call("feature.thread", new Dictionary<string, object?> { ["size"] = "M8x1.25", ["modeled"] = true, ["left_handed"] = true }), s);
        var thread = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, thread.Health, thread.HealthMessage);
        Assert.True(ThreadService.Query(s).Single().Modeled, "modelled, not kept as a cosmetic thread");
        double threaded = Kernels.Volume(s);
        // (Sixteen turns of a groove of about half a square millimetre, each some 23 mm round.)
        Assert.True(threaded < plain - 120 && threaded > plain - 200, $"the thread took {plain - threaded:F1} mm³ off");
        Kernels.Ok(s.Call("select.none"), s);
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "13 mm", ["height"] = "5 mm", ["operation"] = "Join" }), s);
        Assert.RelNear(threaded + Math.PI * 6.5 * 6.5 * 5, Kernels.Volume(s), 1e-6, "the head joined on");
        double headed = Kernels.Volume(s);
        _threaded[kernel] = threaded;
        // The two exact kernels make the same thread (OpenCascade measures its spline faces to seven digits or so).
        if (_threaded.TryGetValue("occt", out double theirs) && _threaded.TryGetValue("tarazed", out double ours))
            Assert.RelNear(theirs, ours, 2e-5, "threaded: the Tarazed kernel and OpenCascade agree");
        // The flat goes deeper than the thread's root, the slot across the chamfered end. (Only on the Tarazed kernel:
        // OpenCascade does not come back from this flat across a thread of its own making.)
        if (kernel == "tarazed")
        {
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["x"] = "7 mm", ["z"] = "12 mm", ["length"] = "8 mm", ["width"] = "20 mm", ["height"] = "8 mm", ["operation"] = "Cut" }), s);
            double flatted = Kernels.Volume(s);
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["z"] = "23 mm", ["length"] = "20 mm", ["width"] = "1.2 mm", ["height"] = "4 mm", ["operation"] = "Cut" }), s);
            double slotted = Kernels.Volume(s);
            Assert.True(flatted < headed - 5 && slotted < flatted - 5, "the flat and the slot each took something off");
        }
        foreach (var f in s.Doc.Features) Assert.Equal(FeatureHealth.Ok, f.Health, $"{f.Name}: {f.HealthMessage}");
        var done = s.State.Bodies.Single();
        Assert.True(s.Kernel.IsValid(done.Shape!, out var problem), problem);
        if (kernel == "tarazed") Assert.True(done.Shape is HybridShape { IsNative: true }, "all of it by the Tarazed kernel itself");
    });
    private static readonly Dictionary<string, double> _threaded = new();
}
