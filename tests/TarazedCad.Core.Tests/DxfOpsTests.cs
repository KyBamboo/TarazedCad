using System.Diagnostics;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Dxf;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

/// <summary>
/// sketch.import_dxf / export.dxf and the DXF paths of insert.file / export.file / wm.open. Data/dxf/panel.dxf is written
/// by make_panel_dxf.py (separate lines and arcs with gaps, a mirrored-OCS arc, a bulge slot, a MINSERT hole pattern, a
/// periodic spline, centre lines, text, a dimension and an off layer).
/// </summary>
public static class DxfOpsTests
{
    private static string Panel => Path.Combine(AppContext.BaseDirectory, "Data", "dxf", "panel.dxf");
    private static string Temp(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad-dxf-tests");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    private static string LastReport(CadSession s) => s.Journal.Entries.Where(j => j.Operator == "report").Select(j => j.Message).LastOrDefault() ?? "";

    private static Dictionary<string, object?> Args(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);

    /// <summary>Area of the plate profile: outline with r6 corners minus slot, four Ø6 holes and the spline cut-out.</summary>
    private static double PanelPlateArea()
    {
        var spline = DxfReader.ReadFile(Panel).Curves.Select(c => c.Curve).OfType<SplineSeg2d>().Single();
        var splineArea = Math.Abs(Polygon2d.SignedArea(DxfGeometry.Flatten(spline, 1e-6)));
        return 120 * 80 - (4 - Math.PI) * 36 - (30 * 10 + Math.PI * 25) - 4 * Math.PI * 9 - splineArea;
    }

    [Test]
    public static void ImportedPanelClosesExtrudesAndExportsItsFaceOnBothKernels() => Kernels.ForEach((s, kernel) =>
    {
        var infos = new List<string>();
        s.Reported += (_, msg) => infos.Add(msg);
        Kernels.Ok(s.Call("sketch.import_dxf", Args(("file_path", Panel), ("construction_layers", "CENTER"))), s);
        var report = infos.LastOrDefault(x => x.StartsWith("Imported")) ?? "";
        Assert.True(report.Contains("panel.dxf") && report.Contains("R2000") && report.Contains("text") && report.Contains("DIMENSION"), report);
        var sk = s.Doc.Features.OfType<SketchFeature>().Last();
        Assert.Equal("panel", sk.Name);
        var m = sk.Model;
        Assert.Equal(2, m.Curves.Count(c => c.Construction));
        Assert.Equal(4, m.Curves.Count(c => c.Type == SkCurveType.Circle));
        Assert.Equal(6, m.Curves.Count(c => c.Type == SkCurveType.Arc));
        Assert.Equal(1, m.Curves.Count(c => c.Type == SkCurveType.Spline && c.Nurbs != null));
        Assert.Equal(6 + 2, m.Curves.Count(c => c.Type == SkCurveType.Line), "4 outline + 2 slot lines + 2 construction");
        Assert.False(m.Constraints.Any(), "merge mode adds no constraints");
        // The off NOTES layer is not imported; ends are joined into closed profiles.
        var ev = s.State.Sketches[sk.Id];
        Assert.True(ev.Solve.Ok, ev.Solve.ToString());
        Assert.Equal(7, ev.Regions.Count, "plate, slot, 4 holes, spline cut-out");
        int plate = ev.Regions.FindIndex(r => r.Holes.Count == 6);
        Assert.True(plate >= 0);
        var area = PanelPlateArea();
        Assert.RelNear(area, ev.Regions[plate].Area(1e-4), 1e-5);
        var b = m.Bounds();
        Assert.True(b.Min.ApproxEquals(new Vec2d(0, 0), 1e-6) && b.Max.ApproxEquals(new Vec2d(120, 80), 1e-6), b.ToString());

        // Extrude the plate profile.
        Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = sk.Id, Index = plate }), s);
        Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "3 mm" }), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        Assert.RelNear(area * 3, Kernels.Volume(s), 2e-3);

        // Export the top face: outline on layer 0, holes on HOLES, exact arcs/circles on both kernels.
        var body = s.State.Bodies.Single();
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        var top = Enumerable.Range(0, mesh.Faces.Count).First(i => mesh.Faces[i].Kind == SurfaceKind.Plane && mesh.FaceNormal(i).Z > 0.99 && mesh.FaceCentroid(i).Z > 2.9);
        Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = top }), s);
        var path = Temp($"panel_face_{kernel}.dxf");
        Kernels.Ok(s.Call("export.dxf", Args(("file_path", path), ("hole_layer", "HOLES"))), s);
        var d = DxfReader.ReadFile(path);
        var outer = d.Curves.Where(c => c.Layer == "0").Select(c => c.Curve).ToList();
        var holes = d.Curves.Where(c => c.Layer == "HOLES").Select(c => c.Curve).ToList();
        Assert.Equal(4, outer.Count(c => c is LineSeg2d), $"{kernel}: outline lines");
        Assert.Equal(4, outer.OfType<ArcSeg2d>().Count(a => Math.Abs(a.Radius - 6) < 1e-6), $"{kernel}: r6 corners as arcs");
        Assert.Equal(8, outer.Count);
        Assert.Equal(4, holes.OfType<CircleSeg2d>().Count(c => Math.Abs(2 * c.Radius - 6) < 1e-6), $"{kernel}: Ø6 holes as circles");
        Assert.Equal(2, holes.OfType<ArcSeg2d>().Count(a => Math.Abs(a.Radius - 5) < 1e-6), $"{kernel}: slot ends as arcs");
        var all = d.Bounds();
        Assert.True(all.Min.ApproxEquals(Vec2d.Zero, 1e-6) && all.Max.ApproxEquals(new Vec2d(120, 80), 1e-6), $"{kernel}: {all}");
        // Holes sit where the DXF put them (corner anchor = the plate's own lower-left corner).
        var centres = holes.OfType<CircleSeg2d>().Select(c => c.Center).OrderBy(c => c.X).ThenBy(c => c.Y).ToList();
        Assert.True(centres[0].ApproxEquals(new Vec2d(90, 20), 1e-6) && centres[3].ApproxEquals(new Vec2d(105, 60), 1e-6), $"{kernel}: {string.Join(" ", centres)}");
        // The spline cut-out comes back exactly (OCCT) or as its faithful polyline (mesh kernel).
        var rest = holes.Where(c => c is not CircleSeg2d && !(c is ArcSeg2d a && Math.Abs(a.Radius - 5) < 1e-6) && !(c is LineSeg2d l && Math.Abs(l.Length - 30) < 1e-6)).ToList();
        Assert.True(rest.Count >= 1);
        if (kernel != "mesh") Assert.True(rest.All(c => c is SplineSeg2d), "exact spline");
        var spline = DxfReader.ReadFile(Panel).Curves.Select(c => c.Curve).OfType<SplineSeg2d>().Single();
        foreach (var c in rest)
            for (int i = 0; i <= 10; i++)
            {
                var dist = DxfGeometry.DistanceTo(spline, c.PointAt(i / 10.0));
                Assert.True(dist < 0.03, $"{kernel}: cut-out {c} point {c.PointAt(i / 10.0)} is {dist:G3} off the spline");
            }
        Assert.Equal(DxfUnit.Millimeters, d.FileUnits);
        Console.WriteLine($"       [{kernel}] plate {area:F3} mm², face DXF: {outer.Count} outline + {holes.Count} hole entities");
    });

    [Test]
    public static void ImportIntoActiveSketchWithPlacementUnitsAndConstrainMode()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XZ" }), s);
        var sk = s.ActiveSketch!;
        sk.Model.AddCircle(new Vec2d(0, 0), 1);
        // File units forced to inches, centred at (10, −5), rotated 90°, half size.
        Kernels.Ok(s.Call("sketch.import_dxf", Args(("file_path", Panel), ("units", "in"), ("anchor", "Center"), ("x", 10.0), ("y", -5.0),
            ("rotation", 90.0), ("scale", 0.5), ("join_tolerance", 0.1), ("layers", "OUTLINE, HOLES"))), s);
        Assert.Equal(sk.Id, s.ActiveSketchId);
        Assert.Equal(1, s.Doc.Features.OfType<SketchFeature>().Count());
        var imported = sk.Model.Curves.Skip(1).ToList();
        var b = Box2d.Empty;
        foreach (var c in imported) b.Add(sk.Model.ToCurve2d(c).Bounds());
        double w = 80 * 25.4 * 0.5, h = 120 * 25.4 * 0.5;
        Assert.True(b.Min.ApproxEquals(new Vec2d(10 - w / 2, -5 - h / 2), 1e-6) && b.Max.ApproxEquals(new Vec2d(10 + w / 2, -5 + h / 2), 1e-6), b.ToString());
        Assert.False(imported.Any(c => c.Construction), "CENTER layer filtered out");
        Assert.Equal(7 + 1, s.State.Sketches[sk.Id].Regions.Count, "panel profiles + the existing circle");
        Kernels.Ok(s.Call("sketch.finish"), s);

        // Constrain mode: coincident constraints instead of shared points; still solved and closed.
        using var s2 = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s2.Call("sketch.import_dxf", Args(("file_path", Panel), ("join", "Constrain"), ("layers", "OUTLINE"))), s2);
        var sk2 = s2.Doc.Features.OfType<SketchFeature>().Single();
        Assert.Equal(8, sk2.Model.Constraints.Count(c => c.Type == SkConstraintType.Coincident), "one per outline joint");
        var ev = s2.State.Sketches[sk2.Id];
        Assert.True(ev.Solve.Ok && ev.Solve.ConflictingConstraints.Count == 0, ev.Solve.ToString());
        Assert.Equal(2, ev.Regions.Count, "plate + spline cut-out");
    }

    [Test]
    public static void InsertFileAndOpenTakeDxfAndBadFilesFailCleanly()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.construction_plane", new Dictionary<string, object?> { ["distance"] = "25 mm" }), s);
        var plane = s.Doc.Features.Last().Id;
        Kernels.Ok(s.Call("select.item", new { Kind = "ConstructionPlane", Key = plane }), s);
        Kernels.Ok(s.Call("insert.file", Args(("file_path", Panel))), s);
        var sk = s.Doc.Features.OfType<SketchFeature>().Single();
        Assert.Equal(25, s.State.Sketches[sk.Id].Frame.Origin.Z, "sketch on the selected construction plane");
        // Without construction_layers the CENTER lines are real curves: they split the slot and one hole.
        Assert.Equal(9, s.State.Sketches[sk.Id].Regions.Count);

        Kernels.Ok(s.Call("wm.open", Args(("file_path", Panel))), s);
        Assert.Equal("panel", s.Doc.Name);
        Assert.Equal(1, s.Doc.Features.Count);

        var bin = Temp("binary.dxf");
        File.WriteAllBytes(bin, System.Text.Encoding.ASCII.GetBytes("AutoCAD Binary DXF\r\n\u001a\0garbage"));
        Assert.Equal(OpStatus.Cancelled, s.Call("sketch.import_dxf", Args(("file_path", bin))));
        Assert.True(LastReport(s).Contains("binary DXF"), LastReport(s));
        Assert.Equal(OpStatus.Cancelled, s.Call("sketch.import_dxf", Args(("file_path", Panel), ("layers", "NOSUCHLAYER"))));
        Assert.True(LastReport(s).Contains("OUTLINE"), "lists the layers: " + LastReport(s));
        Assert.Equal(1, s.Doc.Features.Count, "failed imports add nothing");
    }

    [Test]
    public static void SketchExportIsExactWithOptions()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Kernels.Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = 40.0, Y2 = 20.0 }), s);
        Kernels.Ok(s.Call("sketch.circle", new { X = 10.0, Y = 10.0, Radius = 3.0 }), s);
        Kernels.Ok(s.Call("sketch.arc", new { X1 = 50.0, Y1 = 0.0, Xm = 55.0, Ym = 5.0, X2 = 60.0, Y2 = 0.0 }), s);
        Kernels.Ok(s.Call("sketch.spline", new { Points = "0,30; 10,40; 20,32; 30,38" }), s);
        Kernels.Ok(s.Call("sketch.line", new { X1 = 0.0, Y1 = 10.0, X2 = 40.0, Y2 = 10.0, Construction = true }), s);
        var model = s.ActiveSketch!.Model;
        model.AddEllipse(new Vec2d(70, 20), new Vec2d(78, 22), 3);
        model.AddControlPointSpline(new SplineSeg2d(new List<Vec2d> { new(50, 30), new(55, 40), new(62, 31), new(70, 36) }, 2, new List<double> { 0, 0, 0, 0.5, 1, 1, 1 }, new List<double> { 1, 2, 1, 1 }));
        model.AddPoint(new Vec2d(90, 5));
        var expected = model.Curves.Where(c => !c.Construction).Select(c => model.ToCurve2d(c)).ToList();

        var path = Temp("sketch.dxf");
        Kernels.Ok(s.Call("export.dxf", Args(("file_path", path))), s);
        var d = DxfReader.ReadFile(path);
        Assert.Equal(expected.Count, d.Curves.Count);
        Assert.Equal(4, d.Curves.Count(c => c.EntityType == "LINE"));
        Assert.Equal(1, d.Curves.Count(c => c.EntityType == "CIRCLE"));
        Assert.Equal(1, d.Curves.Count(c => c.EntityType == "ARC"));
        Assert.Equal(1, d.Curves.Count(c => c.EntityType == "ELLIPSE"));
        Assert.Equal(2, d.Curves.Count(c => c.EntityType == "SPLINE"));
        Assert.Equal(0, d.Points.Count);
        foreach (var e in expected)
            Assert.True(d.Curves.Any(c => DxfGeometry.Deviation(e, c.Curve, 24) < 1e-9), $"{e} not exported exactly");

        // Construction + points, mirrored, inches, polylines, fit points.
        Kernels.Ok(s.Call("export.dxf", Args(("file_path", path), ("construction", true), ("points", true), ("mirror", "Horizontal"),
            ("units", "in"), ("polylines", true), ("spline_fit_points", true))), s);
        d = DxfReader.ReadFile(path, new DxfReadOptions { Units = DxfUnit.Inches });
        Assert.Equal(DxfUnit.Inches, d.FileUnits);
        Assert.True(d.Curves.Any(c => c.Layer == "CONSTRUCTION" && c.Linetype == "DASHED"));
        Assert.Equal(1, d.Points.Count);
        Assert.True(d.Points[0].Position.ApproxEquals(new Vec2d(-90, 5), 1e-9), d.Points[0].ToString());
        Assert.True(d.Bounds().Max.X <= 1e-9, "mirrored to negative X");
        Assert.True(d.Curves.Any(c => c.EntityType == "LWPOLYLINE"), "rectangle chained into a polyline");
        Assert.Equal(1, d.Curves.Count(c => c.FitPoints != null), "fit points of the fit-point spline");
        // Fit-point spline round trip: back into a sketch as a fit-point spline.
        var back = new SketchModel();
        DxfExchange.AddToSketch(back, d, new DxfImportSettings());
        Assert.Equal(1, back.Curves.Count(c => c.Type == SkCurveType.Spline && c.Nurbs == null));
        Assert.Equal(1, back.Curves.Count(c => c.Type == SkCurveType.Spline && c.Nurbs != null));

        // R12 for legacy CAM, through export.file.
        var r12 = Temp("sketch_r12.dxf");
        Kernels.Ok(s.Call("export.dxf", Args(("file_path", r12), ("version", "R12"))), s);
        var t = File.ReadAllText(r12);
        Assert.True(t.Contains("AC1009") && !t.Contains("SPLINE") && !t.Contains("ELLIPSE") && !t.Contains("LWPOLYLINE"));
        Kernels.Ok(s.Call("sketch.finish"), s);
        var viaExport = Temp("via_export_file.dxf");
        Kernels.Ok(s.Call("export.file", Args(("file_path", viaExport))), s);
        Assert.Equal(expected.Count, DxfReader.ReadFile(viaExport).Curves.Count);
    }

    [Test]
    public static void SavedDesignKeepsImportedControlPointSplines()
    {
        var apx = Temp("panel.apx");
        Curve2d original;
        using (var s = new CadSession(KernelFactory.CreateMeshKernel()))
        {
            Kernels.Ok(s.Call("sketch.import_dxf", Args(("file_path", Panel), ("construction_layers", "CENTER"))), s);
            var sk = s.Doc.Features.OfType<SketchFeature>().Single();
            original = sk.Model.ToCurve2d(sk.Model.Curves.Single(c => c.Type == SkCurveType.Spline));
            Kernels.Ok(s.Call("wm.save", Args(("file_path", apx))), s);
        }
        using var s2 = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s2.Call("wm.open", Args(("file_path", apx))), s2);
        var sk2 = s2.Doc.Features.OfType<SketchFeature>().Single();
        var spline = sk2.Model.Curves.Single(c => c.Type == SkCurveType.Spline);
        Assert.NotNull(spline.Nurbs);
        Assert.True(DxfGeometry.Deviation(original, sk2.Model.ToCurve2d(spline)) < 1e-12);
        Assert.Equal(7, s2.State.Sketches[sk2.Id].Regions.Count);
    }

    [Test]
    public static void ThousandsOfEntitiesImportInReasonableTime()
    {
        var w = new DxfWriter();
        for (int i = 0; i < 1500; i++)
        {
            var o = new Vec2d(i % 50 * 20, i / 50 * 20);
            // A rounded tab as loose entities plus a hole: 5 entities each.
            w.Line(o, o + new Vec2d(12, 0));
            w.Arc(o + new Vec2d(12, 3), 3, -Math.PI / 2, Math.PI / 2);
            w.Line(o + new Vec2d(12, 6), o + new Vec2d(0, 6));
            w.Line(o + new Vec2d(0, 6), o);
            w.Circle(o + new Vec2d(6, 12), 2);
        }
        var path = Temp("large.dxf");
        w.Save(path);
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        var sw = Stopwatch.StartNew();
        Kernels.Ok(s.Call("sketch.import_dxf", Args(("file_path", path))), s);
        var ms = sw.ElapsedMilliseconds;
        var ev = s.State.Sketches.Values.Single();
        Assert.Equal(7500, ev.Model.Curves.Count);
        Assert.Equal(3000, ev.Regions.Count);
        Console.WriteLine($"       7500 entities: import + solve + profiles in {ms} ms");
        Assert.True(ms < 20000, $"took {ms} ms");
    }
}
