using TarazedCad.Core.Features;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Testing;

/// <summary>Offset Face (Modify) and Press Pull on curved faces: exact on OpenCascade, a clear error on the mesh kernel.</summary>
public static class OffsetFaceFeatureTests
{
    private static void SelectFace(CadSession s, Func<ShapeMesh, int, bool> pick)
    {
        var body = s.State.Bodies[0];
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        var face = Enumerable.Range(0, mesh.Faces.Count).First(i => pick(mesh, i));
        Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = face }), s);
    }

    private static bool Top(ShapeMesh m, int i) => m.Faces[i].Kind == SurfaceKind.Plane && m.FaceNormal(i).Z > 0.99;

    [Test]
    public static void OffsetFaceMovesATopFaceAndIsEditableAndUndoable()
    {
        Kernels.ForEach((s, name) =>
        {
            Kernels.Block(s, 30, 20, "10 mm");
            SelectFace(s, Top);
            Kernels.Ok(s.Call("feature.offset_face", new Dictionary<string, object?> { ["distance"] = "3 mm" }), s);
            var f = (OffsetFaceFeature)s.Doc.Features.Last();
            if (name == "mesh")
            {
                Assert.Equal(FeatureHealth.Error, f.Health);
                Assert.True(f.HealthMessage!.Contains("Tarazed kernel"), f.HealthMessage);
                Assert.RelNear(6000, Kernels.Volume(s), 1e-9, "a failed feature contributes nothing");
                return;
            }
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            Assert.RelNear(30 * 20 * 13, Kernels.Volume(s), 1e-9);
            // timeline edit: shrink instead
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Name, Property = "distance", Value = "-2 mm" }), s);
            Assert.RelNear(30 * 20 * 8, Kernels.Volume(s), 1e-9);
            Kernels.Ok(s.Call("ed.undo"), s);
            Assert.RelNear(30 * 20 * 13, Kernels.Volume(s), 1e-9);
            Kernels.Ok(s.Call("ed.undo"), s);
            Assert.RelNear(6000, Kernels.Volume(s), 1e-9);
            Assert.False(s.Doc.Features.Any(x => x is OffsetFaceFeature));
            Kernels.Ok(s.Call("ed.redo"), s);
            Assert.RelNear(30 * 20 * 13, Kernels.Volume(s), 1e-9);
        });
    }

    [Test]
    public static void ScriptOffsetsAHoleWall()
    {
        Kernels.ForEach((s, name) =>
        {
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "40 mm", ["height"] = "10 mm" }), s);
            Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "10 mm", ["height"] = "30 mm", ["operation"] = "Cut" }), s);
            double before = Kernels.Volume(s);
            SelectFace(s, (m, i) => m.Faces[i].Kind == SurfaceKind.Cylinder);
            var c = new ConsoleInterpreter(s);
            var output = c.Execute("ops.feature.offset_face(distance=\"1.5 mm\")");
            var f = s.Doc.Features.OfType<OffsetFaceFeature>().Single();
            if (name == "mesh") { Assert.Equal(FeatureHealth.Error, f.Health, output); return; }
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage + " / " + output);
            // the hole wall moves into the hole (the body grows): radius 5 -> 3.5
            Assert.RelNear(before + Math.PI * (25 - 3.5 * 3.5) * 10, Kernels.Volume(s), 1e-7);
        });
    }

    [Test]
    public static void PressPullOnACurvedFaceOffsetsIt()
    {
        Kernels.ForEach((s, name) =>
        {
            Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "10 mm", ["height"] = "10 mm" }), s);
            SelectFace(s, (m, i) => m.Faces[i].Kind == SurfaceKind.Cylinder);
            Kernels.Ok(s.Call("feature.press_pull", new Dictionary<string, object?> { ["distance"] = "1 mm" }), s);
            var f = s.Doc.Features.Last();
            if (name == "mesh")
            {
                Assert.Equal(FeatureHealth.Error, f.Health);
                Assert.True(f.HealthMessage!.Contains("Tarazed kernel"), f.HealthMessage);
                return;
            }
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            Assert.RelNear(Math.PI * 36 * 10, Kernels.Volume(s), 1e-7);
            // a planar face still extrudes on both kernels (covered elsewhere); here the cap of the grown cylinder
            SelectFace(s, Top);
            Kernels.Ok(s.Call("feature.press_pull", new Dictionary<string, object?> { ["distance"] = "2 mm" }), s);
            Assert.RelNear(Math.PI * 36 * 12, Kernels.Volume(s), 1e-7);
        });
    }

    [Test]
    public static void OffsetFaceIsOnTheModifyToolbarAndMenu()
    {
        Assert.True(UiRegistry.Toolbar("Design").Any(g => g.Name == "MODIFY" && g.Operators.Contains("feature.offset_face")), "toolbar");
        Assert.True(UiRegistry.Menu("modify").Any(m => m.OperatorId == "feature.offset_face"), "Modify menu");
        Assert.NotNull(FeatureRegistry.All.FirstOrDefault(f => f.IdName == "offset_face"));
    }
}
