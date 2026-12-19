using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Hardware;
using TarazedCad.Core.Session;
using TarazedCad.Core.Threads;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Hardware library: catalogue values, geometry of every part, placement and components, on both kernels.</summary>
public static class HardwareTests
{
    private static Box3d WorldBounds(CadSession s, string componentId)
    {
        var box = Box3d.Empty;
        foreach (var b in s.State.Bodies.Where(b => b.ComponentId == componentId))
            box.Add(s.Kernel.Bounds(b.Shape!).Transformed(ThreadService.ComponentToWorld(s.Doc, componentId)));
        return box;
    }

    [Test]
    public static void CatalogMatchesPublishedTables()
    {
        Assert.True(HardwareCatalog.Parts.Count >= 21, $"{HardwareCatalog.Parts.Count} parts");
        var shcs = HardwareCatalog.Find("shcs_iso4762")!.Size("M3")!;
        Assert.Near(5.5, shcs.D[0], 1e-12); Assert.Near(3.0, shcs.D[1], 1e-12); Assert.Near(2.5, shcs.D[2], 1e-12);       // ISO 4762
        Assert.Near(0.183 * 25.4, HardwareCatalog.Find("shcs_b18_3")!.Size("#4-40")!.D[0], 1e-9);                         // ASME B18.3
        Assert.Near(10, HardwareCatalog.Find("nut_iso4032")!.Size("M6")!.D[0], 1e-12);                                    // ISO 4032 s
        Assert.Near(5.2, HardwareCatalog.Find("nut_iso4032")!.Size("M6")!.D[1], 1e-12);                                   // ISO 4032 m
        Assert.Near(10, HardwareCatalog.Find("washer_iso7089")!.Size("M5")!.D[1], 1e-12);                                 // ISO 7089 d2
        Assert.Near(6.72, HardwareCatalog.Find("flat_iso10642")!.Size("M3")!.D[0], 1e-12);                                // ISO 10642 dk
        Assert.Near(5.6, HardwareCatalog.Find("pan_iso7045")!.Size("M3")!.D[0], 1e-12);                                   // ISO 7045 dk
        Assert.Near(4.22, HardwareCatalog.Find("pem_s")!.Size("M3")!.D[3], 1e-12);                                        // PEM hole in sheet
        Assert.Near(5.9, HardwareCatalog.Find("pem_fh")!.Size("M4")!.D[0], 1e-12);                                        // PEM FH-M4 H
        Assert.Equal("1/4-36", HardwareCatalog.Find("sma_bulkhead")!.Sizes[0].Thread);
        Assert.Near(8.0, HardwareCatalog.Find("sma_bulkhead")!.Sizes[0].D[0], 1e-12);                                     // 8 mm hex nut
        // Every part's every thread resolves in the thread tables.
        foreach (var p in HardwareCatalog.Parts) foreach (var z in p.Sizes) Assert.NotNull(ThreadTables.Find(z.Thread), $"{p.Id} {z.Name}: {z.Thread}");
    }

    [Test]
    public static void EveryPartBuildsValidGeometry() => Kernels.ForEach((s, kernel) =>
    {
        foreach (var p in HardwareCatalog.Parts)
        {
            var size = HardwareFeature.DefaultSize(p, "M3");
            var length = p.HasLength ? Math.Max(size.DefaultLength, 8) : 0;
            var model = HardwareBuilder.Build(s.Kernel, p, size, length, 1, 1.6);
            Assert.True(model.Bodies.Count > 0, p.Id);
            foreach (var (shape, name, _) in model.Bodies)
            {
                Assert.True(s.Kernel.IsValid(shape, out var problem), $"{p.Id} {size.Name} {name}: {problem}");
                Assert.True(s.Kernel.MassProperties(shape).Volume > 0, $"{p.Id} {name} volume");
            }
        }
    });

    [Test]
    public static void ScrewInsertedAtOriginInItsOwnComponent() => Kernels.ForEach((s, kernel) =>
    {
        Kernels.Ok(s.Call("insert.hardware", new Dictionary<string, object?> { ["part"] = "shcs_iso4762", ["size"] = "M3", ["length"] = "10 mm" }), s);
        var f = (HardwareFeature)s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        var comp = s.Doc.FindComponent(f.ComponentId)!;
        Assert.True(comp.ParentId == "root" && comp.Name == "ISO 4762 M3x10", comp.Name);
        var body = s.State.Bodies.Single();
        Assert.Equal(f.ComponentId, body.ComponentId);
        Assert.True(s.Kernel.IsValid(body.Shape!, out var problem), problem);
        var bb = s.Kernel.Bounds(body.Shape!);
        Assert.Near(-10, bb.Min.Z, 1e-3); Assert.Near(3, bb.Max.Z, 1e-3);            // shank 10 under the head, head k = 3
        Assert.Near(5.5, bb.Max.X - bb.Min.X, 0.02);                                  // dk = 5.5
        // Head + shank − hex socket (s 2.5, depth t ≥ 1.3) is a little less than the bare head and shank.
        var gross = Math.PI * (5.5 * 5.5 / 4 * 3 + 1.5 * 1.5 * 10);
        var v = Kernels.Volume(s);
        Assert.True(v < gross && v > 0.85 * gross, $"volume {v} vs {gross}");
        var t = ThreadService.Query(s).Single();
        Assert.Equal("M3x0.5 - 6g", t.Designation);
        Assert.False(t.Internal);
        Assert.Near(9.5, t.Length, 1e-6);                                             // fully threaded below the 0.5 mm tip chamfer
        Assert.True(t.FaceIndex >= 0, "thread face on the shank");
    });

    [Test]
    public static void ScrewSeatsInSelectedHoleAndOnFacePoint() => Kernels.ForEach((s, kernel) =>
    {
        // Plate 20×20×10 with a Ø3.4 (M3 normal clearance) through hole at (-4, 3).
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "20 mm", ["width"] = "20 mm", ["height"] = "10 mm" }), s);
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "3.4 mm", ["height"] = "30 mm", ["center_x"] = "-4 mm", ["center_y"] = "3 mm", ["operation"] = "Cut" }), s);
        var plate = s.State.Bodies.Single();
        Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = plate.Key, Index = ThreadTests.CylinderFace(s, plate, 1.7) }), s);
        Kernels.Ok(s.Call("insert.hardware", new Dictionary<string, object?> { ["part"] = "Socket head cap screw ISO 4762", ["size"] = "M3", ["length"] = "16 mm" }), s);
        var f = (HardwareFeature)s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        var bb = WorldBounds(s, f.ComponentId);
        Assert.Near(10 - 16, bb.Min.Z, 1e-3); Assert.Near(13, bb.Max.Z, 1e-3);      // head on the top face, shank down the hole
        Assert.Near(-4, bb.Center.X, 1e-3); Assert.Near(3, bb.Center.Y, 1e-3);
        // A nut on the top face at an offset point (face frame: X right, Y up seen from above = world X, Y).
        s.Selection.Clear();
        var mesh = plate.Mesh(s.Kernel, s.Evaluator.Tessellation);
        var top = Enumerable.Range(0, mesh.Faces.Count).First(i => mesh.Faces[i].Kind == SurfaceKind.Plane && mesh.FaceNormal(i).Z > 0.99);
        Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = plate.Key, Index = top }), s);
        Kernels.Ok(s.Call("insert.hardware", new Dictionary<string, object?> { ["part"] = "nut_iso4032", ["size"] = "M4", ["offset_x"] = "5 mm", ["offset_y"] = "-3 mm" }), s);
        var nut = (HardwareFeature)s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, nut.Health, nut.HealthMessage);
        bb = WorldBounds(s, nut.ComponentId);
        Assert.Near(5, bb.Center.X, 1e-3); Assert.Near(-3, bb.Center.Y, 1e-3);
        Assert.Near(10, bb.Min.Z, 1e-3); Assert.Near(13.2, bb.Max.Z, 1e-3);          // ISO 4032 M4 m = 3.2
        Assert.Near(7, bb.Max.X - bb.Min.X, 0.01);                                     // across flats 7 (flats parallel to Y)
        Assert.Near(7 / Math.Cos(Math.PI / 6), bb.Max.Y - bb.Min.Y, 0.01);             // across corners
        Assert.Equal(2, s.Doc.Components.Count(c => c.ParentId == "root"));
        Assert.True(ThreadService.Query(s).Any(t => t.Designation == "M4x0.7 - 6H" && t.Internal));
    });

    [Test]
    public static void SmaBulkheadOnPanel() => Kernels.ForEach((s, kernel) =>
    {
        Kernels.Ok(s.Call("insert.hardware", new Dictionary<string, object?> { ["part"] = "sma_bulkhead", ["panel_thickness"] = "2 mm" }), s);
        var f = (HardwareFeature)s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        Assert.Equal(3, s.State.Bodies.Count);                                         // body, lock washer, nut
        foreach (var b in s.State.Bodies) Assert.True(s.Kernel.IsValid(b.Shape!, out var p), p);
        var t = ThreadService.Query(s).Single();
        Assert.Equal("1/4-36 UNS-2A", t.Designation);
        var body = s.Kernel.Bounds(s.State.Bodies[0].Shape!);
        Assert.Near(-2 - 2 - 6, body.Min.Z, 1e-3);                                     // panel 2 + flange 2 + tail 6 behind the face
        Assert.Near(-2 + 9.5, body.Max.Z, 1e-3);                                       // barrel 9.5 from the flange face
        var nutBox = s.Kernel.Bounds(s.State.Bodies[2].Shape!);
        Assert.Near(0.4, nutBox.Min.Z, 1e-3); Assert.Near(2.4, nutBox.Max.Z, 1e-3);    // on the lock washer, 2 mm thick
        Assert.Near(8, nutBox.Max.X - nutBox.Min.X, 0.01);                             // 8 mm across flats
    });
}
