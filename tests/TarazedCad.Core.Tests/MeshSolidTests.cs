using TarazedCad.Core.Data;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Mesh files turned into solids on insert (Convert Meshes to Solids), on each kernel.</summary>
public static class MeshSolidTests
{
    /// <summary>
    /// A plate with a hole, turned askew, written to an STL file (which holds seven digits) and read back: a solid
    /// that can be cut again. On the Tarazed kernel it is the kernel's own, and its flat faces are whole again: the two
    /// large ones with the hole in them and the four sides, and one for each strip of the hole's wall.
    /// </summary>
    [Test]
    public static void AnStlFileComesBackAsASolid() => Kernels.ForEach((s, kernel) =>
    {
        Kernels.Block(s, 60, 40, "8 mm");
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "12 mm", ["height"] = "20 mm", ["operation"] = "Cut", ["center_x"] = "20 mm", ["center_y"] = "20 mm", ["z"] = "-5 mm" }), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Body", Key = s.State.Bodies.Single().Key }), s);
        Kernels.Ok(s.Call("feature.move", new Dictionary<string, object?> { ["rx"] = "20 deg", ["ry"] = "35 deg", ["dz"] = "7.3 mm" }), s);
        double volume = Kernels.Volume(s);
        Assert.True(volume < 60 * 40 * 8 - 800, $"the plate has its hole: {volume}");
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-plate-{kernel}-{Guid.NewGuid():N}.stl");
        try
        {
            Kernels.Ok(s.Call("export.file", new { FilePath = path }), s);
            s.New();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Kernels.Ok(s.Call("insert.file", new { FilePath = path }), s);
            var body = s.State.Bodies.Single();
            Assert.True(body.Shape != null, $"{kernel}: the mesh became a solid");
            var shape = body.Shape!;
            Assert.True(s.Kernel.IsValid(shape, out var problem), $"{kernel}: {problem}");
            int triangles = body.Mesh(s.Kernel, s.Evaluator.Tessellation).TriangleCount, faces = s.Kernel.FaceCount(shape);
            Console.WriteLine($"    [{kernel}] STL of a plate with a hole, askew: a solid of {faces} faces in {sw.ElapsedMilliseconds} ms");
            // (The hole is a prism in the file, so a little is missing of the volume it was drawn with.)
            Assert.RelNear(volume, s.Kernel.MassProperties(shape).Volume, 2e-3, $"{kernel}: volume");
            if (kernel == "tarazed")
            {
                Assert.True(shape is HybridShape { IsNative: true }, "made by the Tarazed kernel itself");
                // Six flat faces and the strips of the hole: far fewer than there were triangles in the file.
                Assert.True(faces >= 6 + 8 && faces <= 6 + 200, $"{faces} faces");
                var planes = s.Kernel.Tessellate(shape, TessellationOptions.Default).Faces;
                Assert.Equal(faces, planes.Count(f => f.Kind == TarazedCad.Geometry.SurfaceKind.Plane), "every face is flat");
            }
            // It can be modelled on: a second hole.
            var middle = s.Kernel.Bounds(shape).Center;
            string Mm(double v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + " mm";
            // (Chosen under Bodies: an inserted part is changed only when chosen, the author's ruling of 21 Dec 2026.)
            Kernels.Ok(s.Call("feature.sphere", new Dictionary<string, object?> { ["diameter"] = "10 mm", ["operation"] = "Cut", ["center_x"] = Mm(middle.X + 12), ["center_y"] = Mm(middle.Y), ["center_z"] = Mm(middle.Z), ["target_bodies"] = s.State.Bodies.Select(b => b.Key).ToList() }), s);
            var cut = s.State.Bodies.Single().Shape!;
            Assert.True(s.Kernel.MassProperties(cut).Volume < volume - 1, $"{kernel}: cut again");
            if (kernel == "tarazed") Assert.True(cut is HybridShape { IsNative: true }, "cut again by the Tarazed kernel itself");
        }
        finally { File.Delete(path); }
    });
}
