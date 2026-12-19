using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;
using TarazedCad.Text;

/// <summary>
/// Sketch text, Extrude of text, Emboss/Deboss on planes and cylinders and Hershey stroke engraving, end to end on
/// both kernels. Expected volumes come from the exact 2D regions: planar = area × depth; wrapped on a cylinder of
/// radius R = area × depth × (1 ± depth / 2R) (raised / engraved). The mesh kernel facets curves with a 0.02 mm chord,
/// so its tolerances are looser.
/// </summary>
public static class TextEmbossTests
{
    private static bool HasTrueTypeFont()
    {
        var ok = FontCatalog.Resolve(FontCatalog.DefaultFamily, false, false).Font != null;
        if (!ok) Console.WriteLine("    (no TrueType font installed: outline text checks skipped)");
        return ok;
    }

    private static double Tol(string kernel, double occt, double mesh) => kernel != "mesh" ? occt : mesh;

    /// <summary>
    /// Volume checks measure only the material that changed: before − after (removed) or after − before (added). The
    /// mesh kernel's MassProperties is exact for its facets. OpenCascade's MassProperties (BRepGProp's default fixed-order
    /// integration) is off by 0.1–0.5 % on faces bounded by B-spline text outlines and by up to tens of percent on cylinder
    /// patches trimmed by them, so for the exact kernel the difference solid is tessellated finely instead (validated
    /// against analytic volumes to ~5e-5); tessellating only the small difference keeps memory low.
    /// </summary>
    private static Shape Snapshot(CadSession s) => s.Kernel.Transform(Current(s), Mat4d.Identity);

    private static Shape Current(CadSession s) => s.State.Bodies.First(b => b.Shape != null).Shape!;

    private static double Removed(CadSession s, string kernel, Shape before) => kernel != "mesh"
        ? TessVolume(s.Kernel, s.Kernel.Boolean(BooleanOp.Subtract, before, new[] { Current(s) }))
        : s.Kernel.MassProperties(before).Volume - Kernels.Volume(s);

    private static double Added(CadSession s, string kernel, Shape before) => kernel != "mesh"
        ? TessVolume(s.Kernel, s.Kernel.Boolean(BooleanOp.Subtract, Current(s), new[] { before }))
        : Kernels.Volume(s) - s.Kernel.MassProperties(before).Volume;

    private static double TessVolume(IGeometryKernel k, Shape sh, double deflection = 1e-3)
    {
        var m = k.Tessellate(sh, new TessellationOptions { LinearDeflection = deflection, AngularDeflection = deflection < 1e-2 ? 0.02 : 0.1 });
        double v = 0;
        for (int t = 0; t < m.TriangleCount; t++)
        {
            var (a, c, d) = m.Triangle(t);
            v += Vec3d.Dot(a, Vec3d.Cross(c, d));
        }
        return v / 6;
    }

    /// <summary>Sketch on XY with one text; returns (sketch id, text id). The sketch is finished.</summary>
    private static (string Sketch, int Text) TextSketch(CadSession s, string text, double x, double y, string height, string font, string plane = "XY",
        string hAlign = "Left", string vAlign = "Bottom")
    {
        Kernels.Ok(s.Call("sketch.create", new { Plane = plane }), s);
        var sk = s.ActiveSketch!;
        Kernels.Ok(s.Call("sketch.text", new Dictionary<string, object?>
        {
            ["text"] = text, ["x"] = x, ["y"] = y, ["height"] = height, ["font"] = font, ["h_align"] = hAlign, ["v_align"] = vAlign,
        }), s);
        int id = sk.Model.Texts.Last().Id;
        Kernels.Ok(s.Call("sketch.finish"), s);
        return (sk.Id, id);
    }

    private static SketchModel Evaluated(CadSession s, string sketchId) => s.State.Sketches[sketchId].Model;

    private static int TopFace(CadSession s, EvalBodyLike b, double z)
    {
        var mesh = b.Mesh;
        return Enumerable.Range(0, mesh.Faces.Count).First(i => mesh.Faces[i].Kind == SurfaceKind.Plane && mesh.FaceNormal(i).Z > 0.99 && Math.Abs(mesh.FaceCentroid(i).Z - z) < 1e-6);
    }

    private readonly record struct EvalBodyLike(string Key, ShapeMesh Mesh);

    private static EvalBodyLike Body(CadSession s, int i = 0)
    {
        var b = s.State.Bodies.Where(x => x.Shape != null).ElementAt(i);
        return new EvalBodyLike(b.Key, b.Mesh(s.Kernel, s.Evaluator.Tessellation));
    }

    private static void Healthy(CadSession s)
    {
        var f = s.Doc.Features.Last();
        Assert.True(f.Health is FeatureHealth.Ok or FeatureHealth.Warning, $"{f.Name}: {f.Health} {f.HealthMessage}");
    }

    [Test]
    public static void TwentyCharacterLabelExtrudeCut()
    {
        if (!HasTrueTypeFont()) return;
        Kernels.ForEach((s, name) =>
        {
            Kernels.Block(s, 120, 20, "10 mm");
            var before = Snapshot(s);
            var (sk, tid) = TextSketch(s, "28 VDC IN J1 RF OUT8", 4, 6, "5 mm", FontCatalog.DefaultFamily);
            var area = Evaluated(s, sk).TextRegions(tid).Sum(r => r.Area(1e-4));
            Assert.True(area > 50, $"label area {area}");
            Kernels.Ok(s.Call("select.text", new { Sketch = sk, TextId = tid }), s);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "0.5 mm", ["operation"] = "Cut" }), s);
            Console.WriteLine($"    [{name}] 20-character label cut in {sw.ElapsedMilliseconds} ms ({area:F2} mm² of ink)");
            Healthy(s);
            Assert.Equal(1, s.State.Bodies.Count(b => b.Shape != null));
            Assert.RelNear(area * 0.5, Removed(s, name, before), Tol(name, 2e-4, 0.02));
            Assert.True(s.Kernel.IsValid(s.State.Bodies[0].Shape!, out var why), why);
        });
    }

    [Test]
    public static void EmbossAndDebossOnAPlanarFace()
    {
        if (!HasTrueTypeFont()) return;
        Kernels.ForEach((s, name) =>
        {
            Kernels.Block(s, 60, 20, "8 mm");
            var (sk, tid) = TextSketch(s, "RF OUT", 30, 10, "6 mm", FontCatalog.DefaultFamily, hAlign: "Center", vAlign: "Middle");
            double area = Evaluated(s, sk).TextRegions(tid).Sum(r => r.Area(1e-4));
            var before = Snapshot(s);
            var top = TopFace(s, Body(s), 8);
            // Raised 1 mm (sketch is on z = 0; the profiles are projected onto the top face at z = 8).
            Kernels.Ok(s.Call("select.text", new { Sketch = sk, TextId = tid }), s);
            Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = Body(s).Key, Index = top, Extend = true }), s);
            Kernels.Ok(s.Call("feature.emboss", new Dictionary<string, object?> { ["mode"] = "Emboss", ["depth"] = "1 mm" }), s);
            Healthy(s);
            var emb = (EmbossFeature)s.Doc.Features.Last();
            Assert.Equal(1, emb.Faces.Count);
            Assert.RelNear(area * 1.0, Added(s, name, before), Tol(name, 2e-4, 0.02), "raised volume");
            var bb = s.Kernel.Bounds(s.State.Bodies[0].Shape!);
            Assert.Near(9, bb.Max.Z, 1e-6);
            // Switch the same feature to Deboss 0.5 mm: the letters are cut instead.
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = emb.Id, Property = "mode", Value = "Deboss" }), s);
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = emb.Id, Property = "depth", Value = "0.5 mm" }), s);
            Healthy(s);
            Assert.RelNear(area * 0.5, Removed(s, name, before), Tol(name, 2e-4, 0.02), "engraved volume");
            Assert.Near(8, s.Kernel.Bounds(s.State.Bodies[0].Shape!).Max.Z, 1e-6);
        });
    }

    [Test]
    public static void RefusedTextEditLeavesTheTextAsItWas()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        var (sk, tid) = TextSketch(s, "J1 28V", 5, 5, "5 mm", FontCatalog.HersheySimplex);
        var m = s.Doc.FindFeature<SketchFeature>(sk)!.Model;
        var t = m.Text(tid);
        // The angle is held by the frame's corner points.
        string State() => $"{t.Text} {t.Font} {t.Height} {t.HeightExpression} {t.Bold} {t.LetterSpacing} {t.LineSpacing} {t.HAlign} {t.Construction} " +
                          string.Join(" ", t.PointIds.Select(id => m.Point(id).Position));
        var before = State();
        int steps = s.Undo.Steps.Count;
        // Each call fails on an input after the first: nothing it asked for may stay (a refused call has no undo step).
        Assert.Equal(OpStatus.Cancelled, s.Call("sketch.edit_text", new { Sketch = sk, TextId = tid, Text = "J2", Height = "0 mm" }));
        Assert.Equal(OpStatus.Cancelled, s.Call("sketch.edit_text", new { Sketch = sk, TextId = tid, Text = "J2", Height = "7 mm", Bold = "On", LineSpacing = "-10" }));
        Assert.Equal(OpStatus.Cancelled, s.Call("sketch.edit_text", new { Sketch = sk, TextId = tid, Font = "Other", Spacing = "wide" }));
        Assert.Equal(OpStatus.Cancelled, s.Call("sketch.edit_text", new { Sketch = sk, TextId = tid, Text = "J2", HAlign = "Center", Angle = "10 mm" }));
        Assert.Equal(OpStatus.Cancelled, s.Call("sketch.edit_text", new { Sketch = sk, TextId = tid, Text = " \n ", Construction = "On" }));
        Assert.Equal(before, State());
        Assert.Equal(steps, s.Undo.Steps.Count);
        // A valid edit applies.
        Kernels.Ok(s.Call("sketch.edit_text", new { Sketch = sk, TextId = tid, Text = "J2", Height = "7 mm", LineSpacing = "120%" }), s);
        Assert.Equal("J2 7 120", $"{t.Text} {t.Height} {t.LineSpacing}");
    }

    [Test]
    public static void HersheyStrokeEngraving()
    {
        Kernels.ForEach((s, name) =>
        {
            Kernels.Block(s, 50, 15, "5 mm");
            var (sk, tid) = TextSketch(s, "J1 28V", 5, 5, "5 mm", FontCatalog.HersheySimplex);
            var model = Evaluated(s, sk);
            Assert.Equal(0, model.TextRegions(tid).Count, "single-line text has no profiles");
            double w = 0.4;
            var grooves = RegionBoolean.StrokeOutline(model.TextStrokes(tid), w / 2);
            double area = grooves.Sum(r => r.Area(1e-4));
            var before = Snapshot(s);
            var top = TopFace(s, Body(s), 5);
            Kernels.Ok(s.Call("select.text", new { Sketch = sk, TextId = tid }), s);
            Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = Body(s).Key, Index = top, Extend = true }), s);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Kernels.Ok(s.Call("feature.emboss", new Dictionary<string, object?> { ["mode"] = "EngraveStrokes", ["depth"] = "0.3 mm", ["tool_width"] = "0.4 mm" }), s);
            Console.WriteLine($"    [{name}] Hershey engraving: {grooves.Count} groove regions, {area:F2} mm², {sw.ElapsedMilliseconds} ms");
            Healthy(s);
            Assert.RelNear(area * 0.3, Removed(s, name, before), Tol(name, 2e-4, 0.03));
            // Extruding single-line text is refused with a clear message.
            Kernels.Ok(s.Call("select.text", new { Sketch = sk, TextId = tid }), s);
            s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "1 mm", ["operation"] = "Cut" });
            var ext = s.Doc.Features.Last();
            Assert.True(ext is ExtrudeFeature && ext.Health == FeatureHealth.Error && ext.HealthMessage!.Contains("Engrave Strokes"), ext.HealthMessage ?? "");
        });
    }

    [Test]
    public static void EmbossWrapsAroundACylinder()
    {
        Kernels.ForEach((s, name) =>
        {
            const double R = 20;
            Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "40 mm", ["height"] = "30 mm" }), s);
            // XZ sketch (normal -Y): the text lands on the -Y side, u = x, v = z.
            var (sk, tid) = TextSketch(s, "J1 RF", 0, 15, "6 mm", FontCatalog.HersheySimplex, plane: "XZ", hAlign: "Center", vAlign: "Middle");
            var body = Body(s);
            int face = Enumerable.Range(0, body.Mesh.Faces.Count).First(i => body.Mesh.Faces[i].Kind == SurfaceKind.Cylinder);
            var grooves = RegionBoolean.StrokeOutline(Evaluated(s, sk).TextStrokes(tid), 0.4);
            double area = grooves.Sum(r => r.Area(1e-4));
            var before = Snapshot(s);
            Kernels.Ok(s.Call("select.text", new { Sketch = sk, TextId = tid }), s);
            Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = face, Extend = true }), s);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // Single-line text: Deboss widens the strokes by the tool width (0.8 mm wide letters), 1 mm deep.
            Kernels.Ok(s.Call("feature.emboss", new Dictionary<string, object?> { ["mode"] = "Deboss", ["depth"] = "1 mm", ["tool_width"] = "0.8 mm" }), s);
            Console.WriteLine($"    [{name}] wrapped deboss: {grooves.Count} regions in {sw.ElapsedMilliseconds} ms");
            Healthy(s);
            double expectCut = area * 1.0 * (1 - 1.0 / (2 * R));
            Assert.RelNear(expectCut, Removed(s, name, before), Tol(name, 5e-4, 0.05), "engraved volume on the cylinder");
            var emb = (EmbossFeature)s.Doc.Features.Last();
            // Raised 1.5 mm instead: the text stands out radially to R + 1.5 on the -Y side only.
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = emb.Id, Property = "mode", Value = "Emboss" }), s);
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = emb.Id, Property = "depth", Value = "1.5 mm" }), s);
            Healthy(s);
            double expectAdd = area * 1.5 * (1 + 1.5 / (2 * R));
            Assert.RelNear(expectAdd, Added(s, name, before), Tol(name, 5e-4, 0.05), "raised volume on the cylinder");
            // Raised letters reach R + 1.5 from the axis, only on the -Y side.
            var shape = s.State.Bodies.First(b => b.Shape != null).Shape!;
            var tm = s.Kernel.Tessellate(shape, TarazedCad.Kernel.TessellationOptions.Fine);
            double rMax = tm.Positions.Max(p => Math.Sqrt(p.X * p.X + p.Y * p.Y));
            Assert.Near(R + 1.5, rMax, 0.02, "outer radius of the raised text");
            Assert.True(tm.Positions.Where(p => Math.Sqrt(p.X * p.X + p.Y * p.Y) > R + 0.1).All(p => p.Y < 0), "text only on the side facing the sketch");
            Assert.True(s.Kernel.IsValid(s.State.Bodies.First(b => b.Shape != null).Shape!, out var why), why);
            if (name != "mesh")
            {
                // Inspect → Properties: the kernel's volume of the trimmed cylinder is right (integration cross-checked).
                // (OpenCascade's own integration was tens of percent off here; both values below are within ~1e-3 of exact.)
                Assert.RelNear(TessVolume(s.Kernel, shape, 0.01), s.Kernel.MassProperties(shape).Volume, 2e-3, "kernel volume of the embossed lid");
                // What goes to the shop: STEP out and back in gives a valid solid with the same volume.
                var path = Path.Combine(Path.GetTempPath(), $"tarazed-emboss-{Guid.NewGuid():N}.step");
                var swStep = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    s.Kernel.ExportStep(path, new[] { new ExportItem("Lid", shape, null, Mat4d.Identity) });
                    var doc = s.Kernel.ImportStep(path, TessellationOptions.Default);
                    var back = doc.Walk().SelectMany(x => x.Node.Bodies).Single().Shape!;
                    Assert.True(s.Kernel.IsValid(back, out var why2), why2);
                    Console.WriteLine($"    [occt] STEP export+import {swStep.ElapsedMilliseconds} ms");
                    // The Tarazed kernel reads the file itself: the body that comes back is then meshed by its mesher, not
                    // OpenCascade's, and the two meshes of the same body differ by what the facets leave out.
                    bool readByTarazed = back is TarazedCad.Kernel.Brep.HybridShape { IsNative: true };
                    Assert.RelNear(TessVolume(s.Kernel, shape, 0.01), TessVolume(s.Kernel, back, 0.01), readByTarazed ? 1e-3 : 1e-4, "STEP round trip volume");
                    if (readByTarazed) Assert.RelNear(s.Kernel.MassProperties(shape).Volume, s.Kernel.MassProperties(back).Volume, 1e-6, "STEP round trip: exact volume");
                }
                finally { File.Delete(path); }
            }
        });
    }

    [Test]
    public static void OutlineTextEmbossedOnACylinder()
    {
        if (!HasTrueTypeFont()) return;
        Kernels.ForEach((s, name) =>
        {
            const double R = 25;
            Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "50 mm", ["height"] = "20 mm" }), s);
            var (sk, tid) = TextSketch(s, "LID 8B", 0, 10, "7 mm", FontCatalog.DefaultFamily, plane: "XZ", hAlign: "Center", vAlign: "Middle");
            var body = Body(s);
            int face = Enumerable.Range(0, body.Mesh.Faces.Count).First(i => body.Mesh.Faces[i].Kind == SurfaceKind.Cylinder);
            double area = Evaluated(s, sk).TextRegions(tid).Sum(r => r.Area(1e-4));
            var before = Snapshot(s);
            Kernels.Ok(s.Call("select.text", new { Sketch = sk, TextId = tid }), s);
            Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = face, Extend = true }), s);
            Kernels.Ok(s.Call("feature.emboss", new Dictionary<string, object?> { ["mode"] = "Deboss", ["depth"] = "0.8 mm" }), s);
            Healthy(s);
            Assert.RelNear(area * 0.8 * (1 - 0.8 / (2 * R)), Removed(s, name, before), Tol(name, 5e-4, 0.05));
        });
    }

    /// <summary>
    /// A label of twenty characters engraved round a cylinder, then raised on it. On the Tarazed kernel the wrapped
    /// letters, the cut and the join are all its own: the body is not handed to OpenCascade.
    /// </summary>
    [Test]
    public static void TwentyCharacterLabelOnACylinder()
    {
        if (!HasTrueTypeFont()) return;
        Kernels.ForEach((s, name) =>
        {
            const double R = 40;
            Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "80 mm", ["height"] = "20 mm" }), s);
            var (sk, tid) = TextSketch(s, "28 VDC IN J1 RF OUT8", 0, 10, "5 mm", FontCatalog.DefaultFamily, plane: "XZ", hAlign: "Center", vAlign: "Middle");
            var body = Body(s);
            int face = Enumerable.Range(0, body.Mesh.Faces.Count).First(i => body.Mesh.Faces[i].Kind == SurfaceKind.Cylinder);
            var regions = Evaluated(s, sk).TextRegions(tid);
            // (The letters' area exactly: the volume of the letters extruded flat, one high. A polygon of each
            // letter, which is what Area goes by, is a millionth out.)
            var flat = new TarazedCad.Kernel.Brep.BrepKernel();
            double area = flat.MassProperties(flat.Extrude(new PlanarProfile(Frame3d.XY, regions), 0, 1)).Volume;
            var before = Snapshot(s);
            Kernels.Ok(s.Call("select.text", new { Sketch = sk, TextId = tid }), s);
            Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = face, Extend = true }), s);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Kernels.Ok(s.Call("feature.emboss", new Dictionary<string, object?> { ["mode"] = "Deboss", ["depth"] = "0.5 mm" }), s);
            long engraved = sw.ElapsedMilliseconds;
            Healthy(s);
            var emb = (EmbossFeature)s.Doc.Features.Last();
            var cut = s.State.Bodies.First(b => b.Shape != null).Shape!;
            if (name == "tarazed")
            {
                Assert.True(cut is TarazedCad.Kernel.Brep.HybridShape { IsNative: true }, "engraved by the Tarazed kernel itself");
                // Exact: every point of the letters' area, between the radii R − 0.5 and R.
                Assert.RelNear(area * 0.5 * (1 - 0.5 / (2 * R)), s.Kernel.MassProperties(before).Volume - s.Kernel.MassProperties(cut).Volume, 1e-9, "engraved volume");
            }
            sw.Restart();
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = emb.Id, Property = "mode", Value = "Emboss" }), s);
            long raised = sw.ElapsedMilliseconds;
            Healthy(s);
            var up = s.State.Bodies.First(b => b.Shape != null).Shape!;
            if (name == "tarazed")
            {
                Assert.True(up is TarazedCad.Kernel.Brep.HybridShape { IsNative: true }, "raised by the Tarazed kernel itself");
                Assert.RelNear(area * 0.5 * (1 + 0.5 / (2 * R)), s.Kernel.MassProperties(up).Volume - s.Kernel.MassProperties(before).Volume, 1e-9, "raised volume");
            }
            Assert.True(s.Kernel.IsValid(up, out var why), why);
            Console.WriteLine($"    [{name}] 20 characters on a cylinder ({regions.Count} regions, {s.Kernel.FaceCount(up)} faces): engraved in {engraved} ms, raised in {raised} ms");
        });
    }

    [Test]
    public static void ParametricHeightSaveLoadAndUnsupportedFaces()
    {
        if (!HasTrueTypeFont()) return;
        Kernels.ForEach((s, name) =>
        {
            Kernels.Ok(s.Call("param.add", new { Name = "lbl_h", Expression = "4 mm" }), s);
            Kernels.Block(s, 80, 20, "6 mm");
            var before = Snapshot(s);
            var (sk, tid) = TextSketch(s, "PN 1234-5", 5, 5, "lbl_h", FontCatalog.DefaultFamily);
            var feature = s.Doc.FindFeature<SketchFeature>(sk)!;
            Assert.Equal("lbl_h", feature.Model.Text(tid).HeightExpression);
            Assert.True(feature.DimensionParams.ContainsKey(tid), "text height is a model parameter");
            Kernels.Ok(s.Call("select.text", new { Sketch = sk, TextId = tid }), s);
            Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "0.5 mm", ["operation"] = "Cut" }), s);
            double cut4 = Removed(s, name, before);
            // Doubling the parameter doubles every length of the text: four times the area.
            Kernels.Ok(s.Call("param.set", new { Name = "lbl_h", Expression = "8 mm" }), s);
            Healthy(s);
            Assert.Near(8, Evaluated(s, sk).Text(tid).Height, 1e-9);
            double cut8 = Removed(s, name, before);
            Assert.RelNear(4, cut8 / cut4, Tol(name, 2e-4, 0.02), "area scales with the square of the height");
            // The model parameter of the text height is editable too.
            var pname = feature.DimensionParams[tid];
            Kernels.Ok(s.Call("param.set", new { Name = pname, Expression = "lbl_h / 2" }), s);
            Assert.Near(4, Evaluated(s, sk).Text(tid).Height, 1e-9);
            Assert.RelNear(cut4, Removed(s, name, before), 1e-6);
            // Editing the text content keeps the profile selection (whole-text reference).
            Kernels.Ok(s.Call("sketch.edit_text", new { Sketch = sk, TextId = tid, Text = "PN 1234-6" }), s);
            Healthy(s);
            Assert.Equal("PN 1234-6", Evaluated(s, sk).Text(tid).Text);
            double cutEdited = Removed(s, name, before);
            Assert.True(Math.Abs(cutEdited - cut4) > 1e-6 && Math.Abs(cutEdited - cut4) < 0.2 * cut4, $"edited label cut {cutEdited} vs {cut4}");
            // Save / load round trip.
            var path = Path.Combine(Path.GetTempPath(), $"tarazed-text-{Guid.NewGuid():N}.apx");
            try
            {
                Kernels.Ok(s.Call("wm.save", new { FilePath = path }), s);
                var vol = Kernels.Volume(s);
                s.New();
                s.Open(path);
                Assert.RelNear(vol, Kernels.Volume(s), 1e-9);
                var t = s.Doc.FindFeature<SketchFeature>(sk)!.Model.Text(tid);
                Assert.Equal("PN 1234-6", t.Text);
                Assert.Equal("lbl_h / 2", t.HeightExpression);
                Assert.Equal(FontCatalog.DefaultFamily, t.Font);
            }
            finally { File.Delete(path); }
            // A side face that is neither planar nor cylindrical: emboss refuses clearly (sphere).
            Kernels.Ok(s.Call("feature.sphere", new Dictionary<string, object?> { ["diameter"] = "10 mm", ["center_x"] = "200 mm" }), s);
            var sph = s.State.Bodies.Last(b => b.Shape != null);
            var sm = sph.Mesh(s.Kernel, s.Evaluator.Tessellation);
            int sf = Enumerable.Range(0, sm.Faces.Count).First(i => sm.Faces[i].Kind == SurfaceKind.Sphere);
            Kernels.Ok(s.Call("select.text", new { Sketch = sk, TextId = tid }), s);
            Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = sph.Key, Index = sf, Extend = true }), s);
            s.Call("feature.emboss", new Dictionary<string, object?> { ["depth"] = "0.5 mm" });
            var bad = s.Doc.Features.Last();
            Assert.True(bad is EmbossFeature && bad.Health == FeatureHealth.Error && bad.HealthMessage!.Contains("planar and cylindrical"), bad.HealthMessage ?? "");
        });
    }

    [Test]
    public static void ScriptedTextAndEmbossFromTheConsole()
    {
        Kernels.ForEach((s, name) =>
        {
            // Box centred on the origin (z 0..5), a cylinder at x = 60; text sketches on XY (under the box top) and XZ (in
            // front of the cylinder). Emboss without a face picks the face each text looks at.
            var script = @"
ops.feature.box(length=""40 mm"", width=""20 mm"", height=""5 mm"")
ops.feature.cylinder(diameter=""30 mm"", height=""20 mm"", center_x=""60 mm"", center_y=""20 mm"")
ops.sketch.create(plane=""XY"")
ops.sketch.text(text=""J1"", x=0, y=0, height=""4 mm"", font=""Hershey Simplex"", h_align=""Center"", v_align=""Middle"")
ops.sketch.finish()
ops.sketch.create(plane=""XZ"")
ops.sketch.text(text=""RF"", x=60, y=10, height=""5 mm"", font=""Hershey Simplex"", h_align=""Center"", v_align=""Middle"")
ops.sketch.finish()
ops.select.text(sketch=""Sketch1"")
ops.feature.emboss(mode=""EngraveStrokes"", depth=""0.3 mm"", tool_width=""0.4 mm"")
ops.select.text(sketch=""Sketch2"")
ops.feature.emboss(mode=""Deboss"", depth=""0.5 mm"", tool_width=""0.6 mm"")
";
            double before = Kernels.Volume(s);
            var outText = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript(script);
            Assert.False(outText.Contains("Error"), outText);
            var sk = s.Doc.Features.OfType<SketchFeature>().First();
            Assert.Equal(1, sk.Model.Texts.Count);
            Assert.True(FontCatalog.IsHershey(sk.Model.Texts[0].Font));
            var f = sk.Model.FrameOf(sk.Model.Texts[0]);
            Assert.True(f.Center.ApproxEquals(Vec2d.Zero, 1e-6), $"centred on the origin: {f.Center}");
            var embosses = s.Doc.Features.OfType<EmbossFeature>().ToList();
            Assert.Equal(2, embosses.Count);
            foreach (var e in embosses) Assert.True(e.Health is FeatureHealth.Ok or FeatureHealth.Warning, $"{e.Name}: {e.HealthMessage}");
            var bodies = s.State.Bodies.Where(b => b.Shape != null).ToList();
            Assert.Equal(2, bodies.Count);
            var box = bodies.First(b => s.Kernel.Bounds(b.Shape!).Max.X < 30);
            var cyl = bodies.First(b => s.Kernel.Bounds(b.Shape!).Min.X > 30);
            // The box lost material at its top (z = 5), not at the bottom face that lies in the sketch plane.
            double vb = s.Kernel.MassProperties(box.Shape!).Volume, vc = s.Kernel.MassProperties(cyl.Shape!).Volume;
            Assert.True(vb < 40 * 20 * 5 - 1, $"box {vb}");
            Assert.Near(5, s.Kernel.Bounds(box.Shape!).Max.Z, 1e-6);
            var mesh = box.Mesh(s.Kernel, s.Evaluator.Tessellation);
            Assert.True(mesh.Positions.Any(p => Math.Abs(p.Z - 4.7) < 1e-6), "groove floor 0.3 mm below the top");
            Assert.False(mesh.Positions.Any(p => Math.Abs(p.Z - 0.3) < 1e-6), "nothing engraved into the bottom");
            Assert.True(vc < Math.PI * 225 * 20 - 1, $"cylinder {vc}");
        });
    }
}
