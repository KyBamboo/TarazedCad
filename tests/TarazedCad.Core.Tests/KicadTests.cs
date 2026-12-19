using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO.Kicad;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// KiCad board import (Data/kicad/test_board.kicad_pcb, hand-written in the KiCad 8 format): outline with 3-point and
/// legacy arcs and internal cut-outs, drill holes, footprint placement on both sides, KiCad's model matrix, missing
/// models, named references, update from file with a dependent cut, save/load.
/// </summary>
public static class KicadTests
{
    private static string DataDir => Path.Combine(AppContext.BaseDirectory, "Data", "kicad");

    /// <summary>Copies the test board to a fresh folder and writes models/marker.step (a 4×2×1 box at the origin) there.</summary>
    private static string Workspace(CadSession s)
    {
        var dir = Path.Combine(Path.GetTempPath(), "tarazed-kicad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "models"));
        // LF line endings whatever the checkout uses (Windows: CRLF), so the "edit in KiCad" steps below find their text.
        File.WriteAllText(Path.Combine(dir, "test_board.kicad_pcb"), File.ReadAllText(Path.Combine(DataDir, "test_board.kicad_pcb")).Replace("\r\n", "\n"));
        File.Copy(Path.Combine(DataDir, "models", "cube.wrl"), Path.Combine(dir, "models", "cube.wrl"));
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "4 mm", ["width"] = "2 mm", ["height"] = "1 mm", ["center_x"] = "2 mm", ["center_y"] = "1 mm" }), s);
        Kernels.Ok(s.Call("export.file", new { FilePath = Path.Combine(dir, "models", "marker.step") }), s);
        s.New();
        return dir;
    }

    private static KicadBoardFeature Insert(CadSession s, string dir, Dictionary<string, object?>? extra = null)
    {
        var args = new Dictionary<string, object?> { ["file_path"] = Path.Combine(dir, "test_board.kicad_pcb") };
        if (extra != null) foreach (var (k, v) in extra) args[k] = v;
        Kernels.Ok(s.Call("insert.kicad", args), s);
        var f = s.Doc.Features.OfType<KicadBoardFeature>().Single();
        Assert.True(f.Health != FeatureHealth.Error, f.HealthMessage);
        return f;
    }

    /// <summary>The board's own KiCad → world map (origin = outline centre (130, 120)).</summary>
    private static Vec2d W(double x, double y) => new(x - 130, 120 - y);

    private static Box3d WorldBox(CadSession s, EvalBody b)
    {
        var ctx = new EvalContext(s.Kernel, s.Doc, s.State, new KicadBoardFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
        return ctx.WorldBounds(b);
    }

    private static void Near(Vec3d expected, Vec3d actual, double tol, string what)
    {
        if (!expected.ApproxEquals(actual, tol)) throw new AssertionException($"{what}: expected {expected} but was {actual}");
    }

    private static double Vol(CadSession s, string key) => s.Kernel.MassProperties(s.State.Body(key)!.Shape!).Volume;

    private static EvalBody BodyOf(CadSession s, KicadBoardFeature f, string reference)
    {
        var comp = s.Doc.Components.Single(c => c.Name == reference && c.ParentId == f.BoardComponentId);
        return s.State.Bodies.Single(b => b.ComponentId == comp.Id);
    }

    // ------------------------------------------------------------------ parser

    [Test]
    public static void ParsesBoardFile()
    {
        var b = KicadBoard.Read(File.ReadAllText(Path.Combine(DataDir, "test_board.kicad_pcb")));
        Assert.Equal(20240108, b.Version);
        Assert.Equal("8.0", b.GeneratorVersion);
        Assert.Near(1.6, b.Thickness, 1e-12);
        Assert.Equal("Blue", b.MaskColor(KicadSide.Top));
        Assert.Equal(new Vec2d(100, 140), b.AuxOrigin);
        Assert.Equal(13, b.Footprints.Count);
        var u2 = b.Footprints.Single(f => f.Reference == "U2");
        Assert.Equal(KicadSide.Bottom, u2.Side);
        Assert.Near(90, u2.Angle, 1e-12);
        Assert.Equal(4, u2.Courtyard.Count);
        var sw = b.Footprints.Single(f => f.Reference == "SW1");
        Assert.True(sw.Pads.All(p => p.OvalDrill && p.Drill.Equals(new Vec2d(1, 2))));
        Assert.Near(90, sw.Pads[1].Angle, 1e-12);
        var j3 = b.Footprints.Single(f => f.Reference == "J3").Models.Single();
        Assert.Equal("${KIPRJMOD}/models/marker.step", j3.Path);
        Assert.Equal(new Vec3d(1, 2, 0.5), j3.Offset);
        Assert.Equal(new Vec3d(0, 0, 90), j3.Rotation);
        Assert.Equal(new Vec3d(2, 2, 2), b.Footprints.Single(f => f.Reference == "J4").Models.Single().Scale);
        Assert.Equal(1, b.Vias.Count);
        Assert.True(b.Footprints.Single(f => f.Reference == "H1").IsMountingHole);
        // Edge.Cuts: 5 lines + 2 three-point arcs + 1 legacy arc + rect (4) + circle + triangle (3) + Bézier; footprint slot (4).
        Assert.Equal(17, b.EdgeCuts.Count);
        Assert.Equal(4, b.Footprints.Single(f => f.Reference == "MK1").EdgeCuts.Count);
        // The KiCad 5 arc (centre, start, 90°) ends at the top-left corner tangent point.
        var legacy = b.EdgeCuts.OfType<ArcSeg2d>().Single(a => a.Center.ApproxEquals(new Vec2d(105, 105), 1e-9));
        Assert.True(legacy.Start.ApproxEquals(new Vec2d(100, 105), 1e-9) && legacy.End.ApproxEquals(new Vec2d(105, 100), 1e-9), legacy.ToString());
        Assert.Near(Math.PI / 2, Math.Abs(legacy.Sweep), 1e-9);
        Assert.True(b.EdgeCuts.OfType<SplineSeg2d>().Single().ControlPoints.Count == 4);
    }

    [Test]
    public static void RejectsLegacyAndForeignFiles()
    {
        var e5 = Assert.Throws<KicadFormatException>(() => KicadBoard.Read("(kicad_pcb (version 20171130) (host pcbnew 5.1.9) (general (thickness 1.6)))"));
        Assert.True(e5.Message.Contains("pcbnew 5.1.9") && e5.Message.Contains("KiCad 6"), e5.Message);
        var e4 = Assert.Throws<KicadFormatException>(() => KicadBoard.Read("(kicad_pcb (version 4) (host pcbnew 4.0.7))"));
        Assert.True(e4.Message.Contains("version 4"), e4.Message);
        var legacy = Assert.Throws<KicadFormatException>(() => KicadBoard.Read("PCBNEW-BOARD Version 1 date 01/01/2010\n$GENERAL\n"));
        Assert.True(legacy.Message.Contains("legacy"), legacy.Message);
        Assert.Throws<KicadFormatException>(() => KicadBoard.Read("(footprint \"R_0603\" (layer \"F.Cu\"))"));
        Assert.Throws<KicadFormatException>(() => KicadBoard.Read("(kicad_sch (version 20231120))"));
        Assert.Throws<KicadFormatException>(() => KicadBoard.Read("(kicad_pcb (version 20240108) (general (thickness 1.6)"));
        // insert.kicad reports it without touching the design.
        Kernels.ForEach((s, _) =>
        {
            var path = Path.Combine(Path.GetTempPath(), $"tarazed-k5-{Guid.NewGuid():N}.kicad_pcb");
            File.WriteAllText(path, "(kicad_pcb (version 20171130) (host pcbnew 5.1.9))");
            try
            {
                Assert.Equal(OpStatus.Cancelled, s.Call("insert.file", new { FilePath = path }));
                Assert.Empty(s.Doc.Features);
                Assert.Equal(1, s.Doc.Components.Count);
            }
            finally { File.Delete(path); }
        });
    }

    [Test]
    public static void ModelPathResolution()
    {
        var root = Path.Combine(Path.GetTempPath(), "tarazed-kicad-paths-" + Guid.NewGuid().ToString("N"));
        string Touch(params string[] parts) { var p = Path.Combine(new[] { root }.Concat(parts).ToArray()); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, "x"); return p; }
        var proj = Path.Combine(root, "proj");
        var lib = Path.Combine(root, "lib");
        var a = Touch("proj", "3dmodels", "a.step");
        Touch("lib", "Package_X.3dshapes", "b.wrl");
        var b = Touch("lib", "Package_X.3dshapes", "b.step");
        var c = Touch("lib", "Package_X.3dshapes", "c.wrl");
        var d = Touch("proj", "d.stp");
        var e = Touch("proj", "sub", "deeper", "e.step");
        var saved = KicadModels.PreferenceFolders;
        try
        {
            var none = Array.Empty<string>();
            Assert.Equal(a, KicadModels.Resolve("${KIPRJMOD}/3dmodels/a.step", proj, none));
            // ${KICADn_3DMODEL_DIR} through the board's folders; the STEP next to a .wrl wins.
            Assert.Equal(b, KicadModels.Resolve("${KICAD9_3DMODEL_DIR}/Package_X.3dshapes/b.wrl", proj, new[] { lib }));
            Assert.Equal(c, KicadModels.Resolve("${KICAD6_3DMODEL_DIR}/Package_X.3dshapes/c.wrl", proj, new[] { lib }));
            Assert.Null(KicadModels.Resolve("${KICAD9_3DMODEL_DIR}/Package_X.3dshapes/b.wrl", proj, none));
            // The user preference applies to every board.
            KicadModels.PreferenceFolders = lib;
            Assert.Equal(b, KicadModels.Resolve("${KICAD8_3DMODEL_DIR}/Package_X.3dshapes/b.step", proj, none));
            KicadModels.PreferenceFolders = "";
            // Any environment variable, KiCad's $(VAR) spelling, and Windows separators.
            Environment.SetEnvironmentVariable("TARAZEDCAD_TEST_MODELS", lib);
            Assert.Equal(b, KicadModels.Resolve("$(TARAZEDCAD_TEST_MODELS)\\Package_X.3dshapes\\b.step", proj, none));
            // A path from another machine: the file name next to the board (.step referenced, .stp present).
            Assert.Equal(d, KicadModels.Resolve(@"C:\Users\someone\kicad\models\d.step", proj, none));
            // Last resort: anywhere below the board's folder.
            Assert.Equal(e, KicadModels.Resolve("${UNSET_VARIABLE_XYZ}/elsewhere/e.wrl", proj, none));
            Assert.Null(KicadModels.Resolve("${KICAD9_3DMODEL_DIR}/Nothing.3dshapes/missing.wrl", proj, new[] { lib }));
        }
        finally
        {
            KicadModels.PreferenceFolders = saved;
            Environment.SetEnvironmentVariable("TARAZEDCAD_TEST_MODELS", null);
            Directory.Delete(root, true);
        }
    }

    // ------------------------------------------------------------------ board body

    private const double T = 1.6;
    private static double OutlineArea => 60 * 40 - 3 * (25 - 25 * Math.PI / 4);
    // Rect 10×10, circle r3, triangle 6×5/2, Bézier hump L·h/2 = 9·4/2, footprint slot 4×2.
    private static double CutoutArea => 100 + 9 * Math.PI + 15 + 18 + 8;
    // H1, H2 Ø3.2; J1 3 × Ø1.0; SW1 2 slots 1×2; J2 peg Ø2.2 (TP1 Ø0.4 and the via are below the 0.6 mm default).
    private static double HoleArea => 2 * Math.PI * 1.6 * 1.6 + 3 * Math.PI * 0.25 + 2 * (Math.PI * 0.25 + 1) + Math.PI * 1.1 * 1.1;

    [Test]
    public static void BoardOutlineCutoutsAndHoles() => Kernels.ForEach((s, kernel) =>
    {
        var dir = Workspace(s);
        try
        {
            var f = Insert(s, dir);
            double tol = kernel == "mesh" ? 2e-3 : 1e-6;
            var board = s.State.Body($"{f.Id}.board")!;
            Assert.NotNull(board.Shape);
            Assert.Equal(f.BoardComponentId, board.ComponentId);
            Assert.Equal("test_board", s.Doc.FindComponent(f.BoardComponentId)!.Name);
            Assert.True(s.Kernel.IsValid(board.Shape!, out var problem), problem);
            Assert.RelNear((OutlineArea - CutoutArea - HoleArea) * T, s.Kernel.MassProperties(board.Shape!).Volume, tol);
            var box = s.Kernel.Bounds(board.Shape!);
            Near(new Vec3d(-30, -20, 0), box.Min, 1e-6, "board min");
            Near(new Vec3d(30, 20, T), box.Max, 1e-6, "board max");
            // Solder mask colour from the stackup (KiCad "Blue" = 0, 0, 128).
            Assert.Equal(TarazedCad.Imaging.ColorRgba.FromSrgb8(0, 0, 128), board.SourceColor);

            // The hole list behind it: counts, diameters, slot orientation (pad 1 along Y, pad 2 rotated 90° along X).
            var geo = new KicadGeometry(KicadCache.Board(f.AttachmentId, s.Doc.Attachments[f.AttachmentId]), f.Origin);
            var holes = geo.Holes(0.6, false);
            Assert.Equal(8, holes.Count);
            Assert.Equal(2, holes.Count(h => h.Kind == KicadHoleKind.MountingHole && Math.Abs(h.Diameter - 3.2) < 1e-12 && !h.Plated));
            Assert.Equal(3, holes.Count(h => h.Footprint!.Reference == "J1" && Math.Abs(h.Diameter - 1) < 1e-12 && h.Plated));
            var slots = holes.Where(h => h.SlotLength > 0).OrderBy(h => h.Center.X).ToList();
            Assert.Equal(2, slots.Count);
            var b1 = slots[0].Loop.Bounds(); var b2 = slots[1].Loop.Bounds();
            Assert.True(b1.Min.ApproxEquals(new Vec2d(-17.5, -6), 2e-3) && b1.Max.ApproxEquals(new Vec2d(-16.5, -4), 2e-3), $"slot 1 {b1.Min} {b1.Max}"); // arc bounds are sampled
            Assert.True(b2.Min.ApproxEquals(new Vec2d(-14, -5.5), 2e-3) && b2.Max.ApproxEquals(new Vec2d(-12, -4.5), 2e-3), $"slot 2 {b2.Min} {b2.Max}");
            Assert.True(holes.Single(h => h.Footprint!.Reference == "J2").Center.ApproxEquals(W(148, 112), 1e-12));
            // J1 is rotated 90°: KiCad's RotatePoint puts pin 2 (0, 2.54) at +2.54 in board X.
            Assert.True(holes.Any(h => h.Center.ApproxEquals(W(137.54, 108), 1e-9)));

            // Copper pads on request: display meshes on both faces, the board solid is unchanged.
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Id, Property = "copper_pads", Value = "true" }), s);
            var top = s.State.Body($"{f.Id}.copper.top")!; var bottom = s.State.Body($"{f.Id}.copper.bottom")!;
            Assert.True(top.IsReference && bottom.IsReference);
            Assert.Near(T + 0.02, top.CachedMesh!.Bounds().Min.Z, 1e-9);
            Assert.Near(-0.02, bottom.CachedMesh!.Bounds().Max.Z, 1e-9);
            // Top copper reaches J5's pad at the left edge (x −29.25); the bottom only has U2, J4 and the through-hole pads,
            // the leftmost being SW1's 1.8 mm oval at x −17 (so −17.9).
            Assert.Near(-29.25, top.CachedMesh!.Bounds().Min.X, 1e-6);
            Assert.Near(-17.9, bottom.CachedMesh!.Bounds().Min.X, 1e-3);
            Assert.RelNear((OutlineArea - CutoutArea - HoleArea) * T, s.Kernel.MassProperties(s.State.Body($"{f.Id}.board")!.Shape!).Volume, tol);
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Id, Property = "copper_pads", Value = "false" }), s);

            // Smaller drills and vias on request.
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Id, Property = "min_hole", Value = "0.3 mm" }), s);
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Id, Property = "vias", Value = "true" }), s);
            var v2 = s.Kernel.MassProperties(s.State.Body($"{f.Id}.board")!.Shape!).Volume;
            Assert.RelNear((OutlineArea - CutoutArea - HoleArea - Math.PI * 0.04 - Math.PI * 0.0225) * T, v2, tol);
        }
        finally { Directory.Delete(dir, true); }
    });

    // ------------------------------------------------------------------ placement

    [Test]
    public static void FootprintPlacementTopAndBottom() => Kernels.ForEach((s, _) =>
    {
        var dir = Workspace(s);
        try
        {
            var f = Insert(s, dir);
            var comps = s.Doc.Components.Where(c => c.ParentId == f.BoardComponentId).ToList();
            Assert.Equal(13, comps.Count);
            // U1: top, (130, 130) at 30°.
            var u1 = comps.Single(c => c.Name == "U1").Transform;
            Near(new Vec3d(0, -10, T), u1.TransformPoint(Vec3d.Zero), 1e-12, "U1 origin");
            Near(new Vec3d(Math.Cos(Math.PI / 6), Math.Sin(Math.PI / 6), 0), u1.TransformVector(Vec3d.UnitX), 1e-12, "U1 X");
            Near(Vec3d.UnitZ, u1.TransformVector(Vec3d.UnitZ), 1e-12, "U1 Z");
            // U2: bottom, (115, 110) at 90°: local Z points down, away from the board.
            var u2 = comps.Single(c => c.Name == "U2").Transform;
            Near(new Vec3d(-15, 10, 0), u2.TransformPoint(Vec3d.Zero), 1e-12, "U2 origin");
            Near(Vec3d.UnitY, u2.TransformVector(Vec3d.UnitX), 1e-12, "U2 X");
            Near(-Vec3d.UnitZ, u2.TransformVector(Vec3d.UnitZ), 1e-12, "U2 Z");

            // Placeholders cover the courtyard exactly where KiCad's own 2D math puts it (RotatePoint of the local
            // corners), on the outer side of the board.
            var board = KicadCache.Board(f.AttachmentId, s.Doc.Attachments[f.AttachmentId]);
            foreach (var (refdes, zMin, zMax) in new[] { ("U1", T, T + 1.5), ("U2", -1.5, 0.0) })
            {
                var fp = board.Footprints.Single(x => x.Reference == refdes);
                var exp = Box2d.Empty;
                foreach (var c in fp.Courtyard) exp.Add(W(fp.ToBoard(c.Start).X, fp.ToBoard(c.Start).Y));
                var got = WorldBox(s, BodyOf(s, f, refdes));
                Near(new Vec3d(exp.Min.X, exp.Min.Y, zMin), got.Min, 1e-6, refdes + " min");
                Near(new Vec3d(exp.Max.X, exp.Max.Y, zMax), got.Max, 1e-6, refdes + " max");
            }
            // U2's corners worked by hand: courtyard (−3,−1)…(3,2) at 90° on the bottom → x −16…−13, y 7…13.
            var u2b = WorldBox(s, BodyOf(s, f, "U2"));
            Near(new Vec3d(-16, 7, -1.5), u2b.Min, 1e-6, "U2 by hand");
            Near(new Vec3d(-13, 13, 0), u2b.Max, 1e-6, "U2 by hand");
        }
        finally { Directory.Delete(dir, true); }
    });

    [Test]
    public static void ModelTransformConventions() => Kernels.ForEach((s, _) =>
    {
        var dir = Workspace(s);
        try
        {
            var f = Insert(s, dir);
            // J3: top, (140, 125) at 90°, model offset (1, 2, 0.5), rotate (0, 0, 90): KiCad applies Rz(−90°) to the
            // 4×2×1 marker, then the offset, then the footprint's Rz(+90°) and position on the top surface.
            var j3 = WorldBox(s, BodyOf(s, f, "J3"));
            Near(new Vec3d(8, -4, 2.1), j3.Min, 1e-6, "J3 min");
            Near(new Vec3d(12, -2, 3.1), j3.Max, 1e-6, "J3 max");
            // J4: bottom, (120, 130), model scale 2, rotate (−90, 0, 0), offset (0.5, 0, 0); flipped with Rx(π) under the board.
            var j4 = WorldBox(s, BodyOf(s, f, "J4"));
            Near(new Vec3d(-9.5, -10, -4), j4.Min, 1e-6, "J4 min");
            Near(new Vec3d(-1.5, -8, 0), j4.Max, 1e-6, "J4 max");
            // J4 names marker.wrl; the STEP file of the same name was used instead.
            Assert.True(f.ModelSources["${KIPRJMOD}/models/marker.wrl"].EndsWith("marker.step", StringComparison.Ordinal));
            Assert.Equal(f.ModelAttachments["${KIPRJMOD}/models/marker.step"], f.ModelAttachments["${KIPRJMOD}/models/marker.wrl"]);
            Assert.NotNull(BodyOf(s, f, "J4").Shape);
            // D1: VRML cube in KiCad's legacy units (1 = 0.1 in = 2.54 mm), footprint at 180°: a display body.
            var d1 = BodyOf(s, f, "D1");
            Assert.True(d1.IsReference);
            var db = WorldBox(s, d1);
            Near(new Vec3d(20 - 2.54, -8 - 2.54, T), db.Min, 1e-6, "D1 min");
            Near(new Vec3d(20, -8, T + 2.54), db.Max, 1e-6, "D1 max");
            // The model matrix itself: rotations apply X first, then Y, then Z, each by the negated angle.
            var m = KicadGeometry.ModelMatrix(new KicadModelRef { Rotation = new Vec3d(90, 0, 90) });
            Near(new Vec3d(0, 0, -1), m.TransformVector(Vec3d.UnitY), 1e-12, "Rz(−90)·Rx(−90) of +Y");
            Near(new Vec3d(0, -1, 0), m.TransformVector(Vec3d.UnitX), 1e-12, "Rz(−90)·Rx(−90) of +X");
        }
        finally { Directory.Delete(dir, true); }
    });

    [Test]
    public static void MissingModelsGetPlaceholders() => Kernels.ForEach((s, _) =>
    {
        var dir = Workspace(s);
        try
        {
            var f = Insert(s, dir);
            Assert.Equal(3, f.MissingModels.Count);
            Assert.True(f.MissingModels.Any(m => m.EndsWith("SMA_EdgeMount_Test.wrl", StringComparison.Ordinal)));
            Assert.True(s.Journal.Entries.Any(j => j.Operator == "report" && j.Message!.Contains("3 3D model file(s) not found") && j.Message.Contains("SMA_EdgeMount_Test.wrl")));
            Assert.True(f.DialogNote!.Contains("SOIC-8_3.9x4.9mm_P1.27mm.wrl"));
            string Name(EvalBody b) => s.Doc.Bodies.GetValueOrDefault(b.Key)?.Name ?? b.DefaultName;
            var placeholders = s.State.Bodies.Where(b => Name(b).EndsWith("(placeholder)", StringComparison.Ordinal)).Select(b => Name(b).Split(' ')[0]).OrderBy(x => x).ToList();
            // Missing models (J1, U2, J5) and real parts without a model entry (U1, J2, SW1, TP1); no box for holes or the slot.
            Assert.Equal("J1,J2,J5,SW1,TP1,U1,U2", string.Join(",", placeholders));
            // J5 (8×6 courtyard): auto height = half the smaller side.
            var j5 = WorldBox(s, BodyOf(s, f, "J5"));
            Near(new Vec3d(-35, -3, T), j5.Min, 1e-6, "J5 min");
            Near(new Vec3d(-27, 3, T + 3), j5.Max, 1e-6, "J5 max");
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Id, Property = "placeholder_height", Value = "5 mm" }), s);
            Assert.Near(T + 5, WorldBox(s, BodyOf(s, f, "J5")).Max.Z, 1e-6);
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Id, Property = "placeholders", Value = "false" }), s);
            Assert.False(s.State.Bodies.Any(b => Name(b).EndsWith("(placeholder)", StringComparison.Ordinal)));
            // A model folder for ${KICAD8_3DMODEL_DIR}: the SMA model is found there after Update from File.
            var lib = Path.Combine(dir, "lib3d", "Connector_Coaxial.3dshapes");
            Directory.CreateDirectory(lib);
            File.Copy(Path.Combine(dir, "models", "marker.step"), Path.Combine(lib, "SMA_EdgeMount_Test.step"));
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Id, Property = "model_folders", Value = Path.Combine(dir, "lib3d") }), s);
            Kernels.Ok(s.Call("insert.kicad_resync", new { Feature = f.Id }), s);
            Assert.Equal(2, f.MissingModels.Count);
            Assert.NotNull(BodyOf(s, f, "J5").Shape);
            // A corrupt model file: a warning on the board naming the part, and the placeholder instead.
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Id, Property = "placeholders", Value = "true" }), s);
            File.WriteAllText(Path.Combine(lib, "SMA_EdgeMount_Test.step"), "ISO-10303-21;\nHEADER;\nthis is not STEP\n");
            Kernels.Ok(s.Call("insert.kicad_resync", new { Feature = f.Id }), s);
            Assert.Equal(FeatureHealth.Warning, f.Health);
            Assert.True(f.HealthMessage!.Contains("J5: model SMA_EdgeMount_Test.step could not be read"), f.HealthMessage);
            Assert.True(Name(BodyOf(s, f, "J5")).EndsWith("(placeholder)", StringComparison.Ordinal));
        }
        finally { Directory.Delete(dir, true); }
    });

    // ------------------------------------------------------------------ references

    [Test]
    public static void ReferencesNamedByRefdes() => Kernels.ForEach((s, _) =>
    {
        var dir = Workspace(s);
        try
        {
            var f = Insert(s, dir);
            var st = s.State;
            ConstructionEval Axis(string n) => st.Construction[f.RefKey(n)];
            // Mounting holes: the two mounting-hole footprints and J2's Ø2.2 NPTH peg ("J2.1", so it cannot clash with J2).
            Near(new Vec3d(-25, -15, 0), Axis("H1").Axis.Origin, 1e-9, "H1");
            Near(Vec3d.UnitZ, Axis("H1").Axis.Direction, 1e-12, "H1 dir");
            Near(new Vec3d(25, -15, 0), Axis("H2").Axis.Origin, 1e-9, "H2");
            Near(new Vec3d(18, 8, 0), Axis("J2.1").Axis.Origin, 1e-9, "J2.1");
            var holes = st.Sketches[f.RefKey("Mounting Holes")];
            Assert.Equal(3, holes.Model.Points.Count);
            Assert.Near(-1, holes.Frame.ZDir.Z, 1e-12); // on the board bottom, facing away from it
            var h1 = st.Sketches[f.RefKey("H1")];
            Near(new Vec3d(-25, -15, 0), h1.Frame.PointAt(h1.Model.Point(1).Position), 1e-9, "H1 sketch point");
            Assert.Equal(1, h1.Regions.Count);
            Assert.RelNear(Math.PI * 1.6 * 1.6, h1.Regions[0].Area(1e-5), 1e-4);
            // Connectors: J5 (edge-mounted SMA, placeholder 8×6×3) faces out of the left edge at its body centre;
            // J1 (vertical header) and J3 face up from the top, J4 down from the bottom.
            Near(new Vec3d(-35, 0, T + 1.5), Axis("J5").Axis.Origin, 1e-6, "J5 origin");
            Near(-Vec3d.UnitX, Axis("J5").Axis.Direction, 1e-12, "J5 dir");
            Near(new Vec3d(7.525, 12, T + 1.8), Axis("J1").Axis.Origin, 1e-6, "J1 origin");
            Near(Vec3d.UnitZ, Axis("J1").Axis.Direction, 1e-12, "J1 dir");
            Near(new Vec3d(10, -3, 3.1), Axis("J3").Axis.Origin, 1e-6, "J3 origin");
            Near(new Vec3d(-5.5, -9, -4), Axis("J4").Axis.Origin, 1e-6, "J4 origin");
            Near(-Vec3d.UnitZ, Axis("J4").Axis.Direction, 1e-12, "J4 dir");
            Assert.False(st.Construction.ContainsKey(f.RefKey("U1")));
            var j5 = st.Sketches[f.RefKey("J5")];
            Near(-Vec3d.UnitX, j5.Frame.ZDir, 1e-12, "J5 sketch normal");
            Near(new Vec3d(-35, 0, T + 1.5), j5.Frame.PointAt(j5.Model.Point(1).Position), 1e-9, "J5 sketch point");
            Assert.RelNear(6 * 3, j5.Regions.Single().Area(), 1e-9); // body outline seen from outside
            // Outline sketches on both faces with the board's profile (outline minus cut-outs, no drills).
            foreach (var (name, z, nz) in new[] { ("Outline Top", T, 1.0), ("Outline Bottom", 0.0, -1.0) })
            {
                var sk = st.Sketches[f.RefKey(name)];
                Assert.Near(z, sk.Frame.Origin.Z, 1e-12);
                Assert.Near(nz, sk.Frame.ZDir.Z, 1e-12);
                // Profile 0 is the board (its outline is leftmost); the five cut-outs are profiles of their own, like in any sketch.
                Assert.Equal(6, sk.Regions.Count);
                Assert.RelNear(OutlineArea - CutoutArea, sk.Regions[0].Area(1e-5), 2e-5);
            }
            Assert.Near(T, st.Construction[f.RefKey("Board Top")].Plane.Origin.Z, 1e-12);
            // Board-wide sketches and planes start hidden; per-part references (axis + face sketch) are shown.
            Assert.True(s.Doc.HiddenItems.Contains(f.RefKey("Outline Top")) && s.Doc.HiddenItems.Contains(f.RefKey("Board Top")) && s.Doc.HiddenItems.Contains(f.RefKey("Mounting Holes")));
            Assert.False(s.Doc.HiddenItems.Contains(f.RefKey("J5")) || s.Doc.HiddenItems.Contains(f.RefKey("H1")));
            // Scripts select them by reference designator.
            Kernels.Ok(s.Call("select.item", new { Kind = "ConstructionAxis", Key = "J5" }), s);
            Assert.Equal(f.RefKey("J5"), s.Selection.Items.Single().Key);
            Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = "test_board:Outline Bottom", Index = 0 }), s);
            Assert.Equal(f.RefKey("Outline Bottom"), s.Selection.Items.Single().Key);
            // A component named J5 still resolves as a component.
            Kernels.Ok(s.Call("select.item", new { Kind = "Component", Key = "J5" }), s);
            Assert.Equal(s.Doc.Components.Single(c => c.Name == "J5").Id, s.Selection.Items.Single().Key);
            // Enclosure features use them: a floor plate from the bottom outline, holes at every mounting hole.
            Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = "Outline Bottom", Index = 0 }), s);
            Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "3 mm", ["start_offset"] = "4 mm", ["operation"] = "NewBody", ["name"] = "Floor" }), s);
            var floor = s.State.Bodies.Single(b => b.CreatedBy == s.Doc.Features.Last().Id);
            var fb = s.Kernel.Bounds(floor.Shape!);
            Assert.Near(-7, fb.Min.Z, 1e-6); Assert.Near(-4, fb.Max.Z, 1e-6);
            var v0 = s.Kernel.MassProperties(floor.Shape!).Volume;
            Kernels.Ok(s.Call("feature.hole", new Dictionary<string, object?> { ["point_sketch"] = "Mounting Holes", ["diameter"] = "3.4 mm", ["extent"] = "ThroughAll", ["flip"] = true, ["target_bodies"] = new List<string> { floor.Key } }), s);
            Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
            Assert.RelNear(v0 - 3 * Math.PI * 1.7 * 1.7 * 3, s.Kernel.MassProperties(s.State.Body(floor.Key)!.Shape!).Volume, 3e-3);
        }
        finally { Directory.Delete(dir, true); }
    });

    // ------------------------------------------------------------------ update from file

    [Test]
    public static void ResyncMovesConnectorAndDependentCut() => Kernels.ForEach((s, _) =>
    {
        var dir = Workspace(s);
        try
        {
            var reports = new List<string>();
            s.Reported += (lvl, m) => reports.Add(m);
            var f = Insert(s, dir);
            var j5Comp = s.Doc.Components.Single(c => c.Name == "J5").Id;
            var boardBodies = s.State.Bodies.Count;
            // A wall left of the board and an SMA hole drilled outward from J5's reference point through it.
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "-41 mm", ["length"] = "2 mm", ["width"] = "40 mm", ["height"] = "15 mm", ["name"] = "Wall" }), s);
            var wall = s.State.Bodies.Single(b => b.CreatedBy == s.Doc.Features.Last().Id).Key;
            var vWall = Vol(s, wall);
            Kernels.Ok(s.Call("feature.hole", new Dictionary<string, object?> { ["point_sketch"] = "J5", ["diameter"] = "4 mm", ["extent"] = "ThroughAll", ["flip"] = true, ["target_bodies"] = new List<string> { wall } }), s);
            var hole = s.Doc.Features.Last();
            Assert.Equal(FeatureHealth.Ok, hole.Health, hole.HealthMessage);
            var vCut = Vol(s, wall);
            Assert.RelNear(vWall - Math.PI * 2 * 2 * 2, vCut, 2e-3);
            bool Open(double y) => !s.State.Body(wall)!.Mesh(s.Kernel, s.Evaluator.Tessellation).Raycast(new Ray3d(new Vec3d(-50, y, T + 1.5), Vec3d.UnitX), out double _, out int _);
            Assert.True(Open(0) && !Open(-5));

            // Edit the board in "KiCad": move J5 5 mm down the edge, delete TP1, add C9.
            var path = Path.Combine(dir, "test_board.kicad_pcb");
            var text = File.ReadAllText(path);
            text = text.Replace("(at 100 120)\n\t\t(property \"Reference\" \"J5\"", "(at 100 125)\n\t\t(property \"Reference\" \"J5\"");
            int tp = text.IndexOf("\t(footprint \"TestPoint:", StringComparison.Ordinal), tpEnd = text.IndexOf("\t(footprint \"Test:Edge_Slot\"", StringComparison.Ordinal);
            var c9 = text[tp..tpEnd].Replace("TP1", "C9").Replace("0a000000-0000-4000-8000-00000000000b", "0c000000-0000-4000-8000-000000000001").Replace("(at 125 105)", "(at 135 135)");
            text = text[..tp] + c9 + text[tpEnd..];
            File.WriteAllText(path, text);
            Kernels.Ok(s.Call("insert.kicad_resync", new { Feature = f.Name }), s);
            var msg = reports.Last(m => m.StartsWith("Updated", StringComparison.Ordinal));
            Assert.True(msg.Contains("1 moved (J5 5 mm)") && msg.Contains("1 added (C9)") && msg.Contains("1 removed (TP1)"), msg);

            // Names and ids are stable: same component for J5, its reference point moved, the hole followed.
            Assert.Equal(j5Comp, s.Doc.Components.Single(c => c.Name == "J5").Id);
            Assert.False(s.Doc.Components.Any(c => c.Name == "TP1"));
            Near(new Vec3d(-30, -5, T), s.Doc.FindComponent(j5Comp)!.Transform.TransformPoint(Vec3d.Zero), 1e-12, "J5 placement");
            Near(new Vec3d(-35, -5, T + 1.5), s.State.Construction[f.RefKey("J5")].Axis.Origin, 1e-6, "J5 axis");
            Assert.Equal(FeatureHealth.Ok, hole.Health, hole.HealthMessage);
            Assert.True(Open(-5) && !Open(0));
            Assert.RelNear(vCut, Vol(s, wall), 1e-6);
            Assert.Equal(boardBodies + 1, s.State.Bodies.Count);

            // Unchanged file: nothing to do, and no undo step (Cancelled, like a Blender operator that changed nothing).
            var steps = s.Undo.Steps.Count;
            Assert.Equal(OpStatus.Cancelled, s.Call("insert.kicad_resync"));
            Assert.True(reports[^1].Contains("up to date"), reports[^1]);
            Assert.Equal(steps, s.Undo.Steps.Count);
            // Undo brings the old board back.
            Kernels.Ok(s.Call("ed.undo"), s);
            Assert.True(Open(0) && !Open(-5));
            Near(new Vec3d(-30, 0, T), s.Doc.Components.Single(c => c.Name == "J5").Transform.TransformPoint(Vec3d.Zero), 1e-12, "J5 after undo");

            // A renamed connector breaks the hole with a clear message rather than silently moving it.
            Kernels.Ok(s.Call("ed.redo"), s);
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"Reference\" \"J5\"", "\"Reference\" \"J15\""));
            Kernels.Ok(s.Call("insert.kicad_resync"), s);
            hole = s.Doc.FindFeature(hole.Id)!; // undo/redo replaced the document objects
            Assert.Equal(FeatureHealth.Error, hole.Health);
            Assert.True(reports.Any(m => m.Contains("no longer compute") && m.Contains(hole.Name)), string.Join(" | ", reports.TakeLast(3)));
            Assert.True(reports.Any(m => m.Contains("1 renamed (J5→J15)")), string.Join(" | ", reports.TakeLast(3)));
            Assert.Equal(j5Comp, s.Doc.Components.Single(c => c.Name == "J15").Id);
        }
        finally { Directory.Delete(dir, true); }
    });

    [Test]
    public static void PanelCutoutFollowsConnectorAxis() => Kernels.ForEach((s, kernel) =>
    {
        var dir = Workspace(s);
        try
        {
            var f = Insert(s, dir);
            // A wall from z −5 to 10 left of the board (the D-hole reaches below the board's bottom plane).
            Kernels.Ok(s.Call("feature.construction_plane", new Dictionary<string, object?> { ["mode"] = "Offset", ["reference"] = "XY", ["distance"] = "-5 mm", ["name"] = "Low" }), s);
            Kernels.Ok(s.Call("select.item", new { Kind = "ConstructionPlane", Key = "Low" }), s);
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "-41 mm", ["length"] = "2 mm", ["width"] = "40 mm", ["height"] = "15 mm", ["name"] = "Wall" }), s);
            var wall = s.State.Bodies.Single(b => b.CreatedBy == s.Doc.Features.Last().Id);
            Assert.Near(-5, s.Kernel.Bounds(wall.Shape!).Min.Z, 1e-9);
            // Bodies made after the board are numbered as if the board were not there.
            Assert.Equal("Body1", wall.DefaultName);
            var v0 = Vol(s, wall.Key);
            // The wall's outer face plus J5's axis: an SMA D-hole centred on the connector, D-flat up.
            Kernels.Ok(s.Call("select.faces", new { Body = "Body1", Normal = "-X" }), s);
            Kernels.Ok(s.Call("select.item", new { Kind = "ConstructionAxis", Key = "J5", Extend = true }), s);
            Kernels.Ok(s.Call("feature.panel_cutout", new Dictionary<string, object?> { ["type"] = "SmaDHole" }), s);
            var pc = s.Doc.Features.OfType<PanelCutoutFeature>().Single();
            Assert.True(pc.AlignToAxis && pc.Axis.FeatureId == f.RefKey("J5"));
            Assert.Equal(FeatureHealth.Ok, pc.Health, pc.HealthMessage);
            double r = 3.3, flat = 2.8, dArea = Math.PI * r * r - (r * r * Math.Acos(flat / r) - flat * Math.Sqrt(r * r - flat * flat));
            Assert.RelNear(v0 - dArea * 2, Vol(s, wall.Key), kernel == "mesh" ? 4e-3 : 1e-6);
            bool Open(double y, double z) => !s.State.Body(wall.Key)!.Mesh(s.Kernel, s.Evaluator.Tessellation).Raycast(new Ray3d(new Vec3d(-50, y, z), Vec3d.UnitX), out double _, out int _);
            double zc = T + 1.5;
            Assert.True(Open(0, zc) && Open(0, zc + 2.6) && !Open(0, zc + 3.0) && Open(0, zc - 3.0), "D-hole at J5 with the flat 2.8 above the axis");
            // Move J5 in the board file: the cutout follows on Update from File.
            var path = Path.Combine(dir, "test_board.kicad_pcb");
            File.WriteAllText(path, File.ReadAllText(path).Replace("(at 100 120)\n\t\t(property \"Reference\" \"J5\"", "(at 100 112)\n\t\t(property \"Reference\" \"J5\""));
            Kernels.Ok(s.Call("insert.kicad_resync"), s);
            Assert.Equal(FeatureHealth.Ok, pc.Health, pc.HealthMessage);
            Assert.True(Open(8, zc) && !Open(0, zc));
            Assert.RelNear(v0 - dArea * 2, Vol(s, wall.Key), kernel == "mesh" ? 4e-3 : 1e-6);
        }
        finally { Directory.Delete(dir, true); }
    });

    /// <summary>
    /// The shipped sample (samples/board_case.apxs on samples/kicad/demo_board.kicad_pcb) builds without errors, then
    /// follows a board edit: J2 moved 10 mm along the front edge moves its opening in the case.
    /// </summary>
    [Test]
    public static void SampleCaseFollowsBoardEdit() => Kernels.ForEach((s, _) =>
    {
        string? root = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && root == null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "samples", "board_case.apxs"))) root = d.FullName;
        Assert.NotNull(root, "samples/board_case.apxs not found");
        // Work on a copy of the board (and its models) so the sample stays untouched.
        var dir = Path.Combine(Path.GetTempPath(), "tarazed-kicad-sample-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "3dmodels"));
        foreach (var file in Directory.GetFiles(Path.Combine(root!, "samples", "kicad", "3dmodels"), "*.step"))
            File.Copy(file, Path.Combine(dir, "3dmodels", Path.GetFileName(file)));
        var board = Path.Combine(dir, "demo_board.kicad_pcb");
        File.Copy(Path.Combine(root!, "samples", "kicad", "demo_board.kicad_pcb"), board);
        try
        {
            var script = File.ReadAllText(Path.Combine(root!, "samples", "board_case.apxs")).Replace("\"kicad/demo_board.kicad_pcb\"", "\"" + board.Replace('\\', '/') + "\"");
            var output = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript(script);
            Assert.False(output.Contains("Error"), output);
            Assert.Empty(s.Doc.Features.Where(f => f.Health is FeatureHealth.Error or FeatureHealth.Warning).Select(f => $"{f.Name}: {f.HealthMessage}"));
            var f = s.Doc.Features.OfType<KicadBoardFeature>().Single();
            Assert.Equal(3, f.ModelAttachments.Values.Distinct().Count()); // the jack, USB and D-sub stand-in models
            Assert.Equal(4, s.State.Bodies.Count(b => (s.Doc.Bodies.GetValueOrDefault(b.Key)?.Name ?? b.DefaultName).Contains("standoff", StringComparison.OrdinalIgnoreCase)));
            var housing = s.State.Bodies.Single(b => b.DefaultName == "Body1").Key;
            // A ray along +Y at the J2 axis passes the front wall (first hit: the back wall's inside, ~76 mm on).
            var j2 = s.State.Construction[f.RefKey("J2")].Axis;
            // On the socket's outer face (1 mm out from the edge), at the middle of its height (5.5 mm above the board top).
            Near(new Vec3d(25, -36, 7.1), j2.Origin, 1e-6, "J2 axis");
            Near(-Vec3d.UnitY, j2.Direction, 1e-12, "J2 faces out of the front edge");
            bool Open(double x) => !s.State.Body(housing)!.Mesh(s.Kernel, s.Evaluator.Tessellation).Raycast(new Ray3d(new Vec3d(x, -50, 7.1), Vec3d.UnitY), out double t, out int _) || t > 20;
            Assert.True(Open(25) && !Open(35));
            File.WriteAllText(board, File.ReadAllText(board).Replace("(at 175 150 90)", "(at 185 150 90)"));
            Kernels.Ok(s.Call("insert.kicad_resync"), s);
            Assert.Empty(s.Doc.Features.Where(x => x.Health is FeatureHealth.Error or FeatureHealth.Warning).Select(x => $"{x.Name}: {x.HealthMessage}"));
            Near(new Vec3d(35, -36, 7.1), s.State.Construction[f.RefKey("J2")].Axis.Origin, 1e-6, "J2 axis moved");
            Assert.True(Open(35) && !Open(25));
        }
        finally { Directory.Delete(dir, true); }
    });

    [Test]
    public static void SaveLoadRoundTrip() => Kernels.ForEach((s, _) =>
    {
        var dir = Workspace(s);
        var apx = Path.Combine(dir, "design.apx");
        try
        {
            var f = Insert(s, dir);
            Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = "Outline Top", Index = 0 }), s);
            Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "2 mm", ["start_offset"] = "6 mm", ["operation"] = "NewBody", ["name"] = "Lid" }), s);
            var bodies = s.State.Bodies.Count;
            var volume = Kernels.Volume(s);
            var comps = s.Doc.Components.Count;
            Kernels.Ok(s.Call("wm.save", new { FilePath = apx }), s);
            // Reopen without the source models on disk: everything was embedded.
            Directory.Delete(Path.Combine(dir, "models"), true);
            s.New();
            KicadCache.Clear();
            ImportCache.Clear();
            s.Open(apx);
            var g = s.Doc.Features.OfType<KicadBoardFeature>().Single();
            Assert.Equal(f.Id, g.Id);
            Assert.True(g.Health != FeatureHealth.Error, g.HealthMessage);
            Assert.Equal(bodies, s.State.Bodies.Count);
            Assert.Equal(comps, s.Doc.Components.Count);
            Assert.RelNear(volume, Kernels.Volume(s), 1e-9);
            Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
            Assert.True(s.Doc.HiddenItems.Contains(g.RefKey("Outline Top")));
            // Update from File still works after reopening; the embedded models are kept when the files are gone.
            Kernels.Ok(s.Call("insert.kicad_resync", new { Force = true }), s);
            Assert.Equal(3, g.MissingModels.Count);
            Assert.Equal(bodies, s.State.Bodies.Count);
        }
        finally { Directory.Delete(dir, true); }
    });
}
