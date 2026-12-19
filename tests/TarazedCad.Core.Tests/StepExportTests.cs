using System.Text.RegularExpressions;
using TarazedCad.Core.Assemble;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Step;
using TarazedCad.Testing;

/// <summary>STEP export of the design's component tree (export.file), read back with the pure C# reader and re-inserted.</summary>
public static class StepExportTests
{
    private static string Temp(string name) => Path.Combine(Path.GetTempPath(), $"tarazed-stepx-{Guid.NewGuid():N}-{name}");

    private static string? AssemblyFixture()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "testdata", "step", "assembly.step"))) d = d.Parent;
        return d == null ? null : Path.Combine(d.FullName, "testdata", "step", "assembly.step");
    }

    private static List<(string Path, Mat4d World, ImportedBody Body)> Bodies(ImportedDocument doc)
    {
        var res = new List<(string, Mat4d, ImportedBody)>();
        void Rec(ImportedNode n, string path, Mat4d parent)
        {
            var world = parent * n.Transform;
            var p = path.Length == 0 ? n.Name : path + "/" + n.Name;
            foreach (var b in n.Bodies) res.Add((p, world, b));
            foreach (var c in n.Children) Rec(c, p, world);
        }
        foreach (var r in doc.Roots) Rec(r, "", Mat4d.Identity);
        return res;
    }

    private static int Count(string text, string entity) => Regex.Matches(text, @"=\s*" + entity + @"\(").Count;

    [Test]
    public static void ExportWritesTheComponentTree()
    {
        Kernels.ForEach((s, name) =>
        {
            s.Doc.Name = "Enclosure";
            Kernels.Block(s, 30, 20, "10 mm");
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "60 mm", ["length"] = "10 mm", ["width"] = "10 mm", ["height"] = "4 mm", ["operation"] = "NewBody", ["name"] = "Lid box" }), s);
            Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = "Lid", ["bodies"] = new List<string> { "Lid box" } }), s);
            var lid = AssemblySolver.FindComponent(s.Doc, "Lid")!;
            Kernels.Ok(s.Call("component.move", new { Component = lid.Id, Z = 50.0 }), s);
            var block = s.State.Bodies.First(b => b.ComponentId == s.Doc.Root.Id);
            var red = ColorRgba.FromSrgb8(200, 30, 30);
            s.Doc.Meta(block.Key).Color = red;
            s.Doc.Meta(block.Key).Name = "Housing";
            var path = Temp($"tree-{name}.step");
            try
            {
                Kernels.Ok(s.Call("export.file", new { FilePath = path }), s);
                var back = StepReader.Read(path, TessellationOptions.Fine);
                var bodies = Bodies(back);
                Assert.Equal(2, bodies.Count);
                var housing = bodies.Single(b => b.Body.Name == "Housing");
                var lidBody = bodies.Single(b => b.Body.Name != "Housing");
                if (name != "mesh")
                {
                    // one product per component, the root named after the design (its bodies in a part of the same name)
                    Assert.Equal("Enclosure/Enclosure", housing.Path);
                    Assert.Equal("Enclosure/Lid", lidBody.Path);
                    Assert.True(lidBody.World.Translation.ApproxEquals(new Vec3d(0, 0, 50), 1e-9), "the Lid occurrence carries the move: " + lidBody.World);
                }
                Assert.RelNear(6000, housing.Body.Mesh.Volume(), 1e-6);
                Assert.NotNull(housing.Body.Color);
                Assert.Near(red.R, housing.Body.Color!.Value.R, 2e-3);
                var lw = lidBody.Body.Mesh.Transformed(lidBody.World).Bounds();
                Assert.True(lw.Center.ApproxEquals(new Vec3d(60, 0, 52), 1e-6), $"[{name}] lid in the world at {lw.Center}");

                // inserting the file gives the components back
                s.New();
                Kernels.Ok(s.Call("insert.file", new { FilePath = path }), s);
                Assert.Equal(2, s.State.Bodies.Count);
                var ctx = new EvalContext(s.Kernel, s.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
                var lb = s.State.Bodies.Single(b => ctx.BodyName(b) != "Housing");
                var c = ctx.MeshOf(lb).Bounds().Transformed(ctx.ComponentToWorld(lb.ComponentId)).Center;
                Assert.True(c.ApproxEquals(new Vec3d(60, 0, 52), 1e-6), $"[{name}] re-inserted lid at {c}");
                if (name != "mesh") Assert.Equal("Lid", s.Doc.FindComponent(lb.ComponentId)!.Name);
            }
            finally { File.Delete(path); }
        });
    }


}
