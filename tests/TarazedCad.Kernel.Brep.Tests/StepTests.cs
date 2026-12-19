using System.Text.RegularExpressions;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Step;
using TarazedCad.Testing;

/// <summary>
/// The Tarazed kernel's own STEP export. Every file is read back twice: by OpenCascade, whose shape has to be valid and
/// agree with the original in volume, area, centroid, face count and face kinds (skipped where OpenCascade is not
/// available), and by TarazedCad's own STEP reader.
/// </summary>
public static class StepTests
{
    private static string Temp(string name) => Path.Combine(Path.GetTempPath(), $"tarazed-brep-step-{Guid.NewGuid():N}-{name}.step");
    private static int Count(string text, string entity) => Regex.Matches(text, @"=\s*" + entity + @"\(").Count;

    private static OcctKernel? Reference() => OcctKernel.TryCreate(out var k, out _) ? k : null;

    /// <summary>Shapes beyond the usual samples that STEP has to say differently from the kernel.</summary>
    internal static IEnumerable<(string Name, Shape Shape)> Extra()
    {
        var b = K.Brep;
        var y = new Axis3d(Vec3d.Zero, Vec3d.UnitY);
        var tilted = new Frame3d(new Vec3d(3, -4, 5), new Vec3d(1, 2, 0), new Vec3d(0, 1, 3));
        var mirror = Mat4d.Mirror(new Vec3d(1, 2, 3), new Vec3d(1, 1, 2).Normalized());
        // Mirror images: the round surfaces become left-handed.
        yield return ("cylinder, mirrored", b.Transform(b.Cylinder(tilted, 5, 12), mirror));
        yield return ("frustum, mirrored", b.Transform(b.Cone(tilted, 6, 2, 9), mirror));
        yield return ("cone, mirrored", b.Transform(b.Cone(tilted, 0, 4, 9), mirror));
        yield return ("sphere, mirrored", b.Transform(b.Sphere(new Vec3d(1, 2, 3), 4), mirror));
        yield return ("torus, mirrored", b.Transform(b.Torus(tilted, 10, 3), mirror));
        // A torus whose tube reaches past the axis: the outer part (an apple) and the inner part (a lemon).
        double a1 = Math.Acos(-3.0 / 7);
        var apple = new Region2d(new Loop2d(new ArcSeg2d(new Vec2d(3, 0), 7, -a1, 2 * a1), new LineSeg2d(new Vec2d(0, 7 * Math.Sin(a1)), new Vec2d(0, -7 * Math.Sin(a1)))));
        yield return ("apple", b.Revolve(new PlanarProfile(Frame3d.XY, apple), y, MathX.TwoPi));
        double a2 = Math.Acos(3.0 / 7);
        var lemon = new Region2d(new Loop2d(new ArcSeg2d(new Vec2d(-3, 0), 7, -a2, 2 * a2), new LineSeg2d(new Vec2d(0, 7 * Math.Sin(a2)), new Vec2d(0, -7 * Math.Sin(a2)))));
        yield return ("lemon", b.Revolve(new PlanarProfile(Frame3d.XY, lemon), y, MathX.TwoPi));
        yield return ("lemon part, mirrored", b.Transform(b.Revolve(new PlanarProfile(Frame3d.XY, lemon), y, 2.0), mirror));
        // Squashed and sheared: no longer round, written as swept or spline surfaces.
        var squash = Mat4d.Translate(2, 0, -1) * Mat4d.Rotate(new Vec3d(1, 1, 0).Normalized(), 0.5) * Mat4d.Scale(new Vec3d(1, 2, 0.5));
        var shear = new Mat4d(1, 0.3, 0, 0, 0, 1, 0.2, 0, 0.1, 0, 1, 0, 0, 0, 0, 1);
        yield return ("cylinder, squashed", b.Transform(b.Cylinder(tilted, 5, 12), squash));
        yield return ("cylinder, sheared", b.Transform(b.Cylinder(Frame3d.XY, 5, 12), shear));
        yield return ("frustum, squashed", b.Transform(b.Cone(tilted, 6, 2, 9), squash));
        yield return ("cone, sheared", b.Transform(b.Cone(Frame3d.XY, 4, 0, 9), shear));
        yield return ("ellipsoid", b.Transform(b.Sphere(new Vec3d(1, 2, 3), 4), squash));
        yield return ("torus, squashed", b.Transform(b.Torus(tilted, 10, 3), squash));
        yield return ("torus, sheared and mirrored", b.Transform(b.Torus(Frame3d.XY, 10, 3), mirror * shear));
        var curve = SplineSeg2d.Interpolate(new[] { new Vec2d(3, 0), new Vec2d(7, 3), new Vec2d(5, 8), new Vec2d(2, 10) });
        var vase = new Region2d(new Loop2d(new LineSeg2d(new Vec2d(0, 0), new Vec2d(3, 0)), curve, new LineSeg2d(new Vec2d(2, 10), new Vec2d(0, 10)), new LineSeg2d(new Vec2d(0, 10), new Vec2d(0, 0))));
        yield return ("vase part, squashed", b.Transform(b.Revolve(new PlanarProfile(Frame3d.XY, vase), y, 4.0), squash));
        var bead = new Region2d(new Loop2d(
            new LineSeg2d(new Vec2d(4, 0), new Vec2d(9, 0)), new ArcSeg2d(new Vec2d(9, 3), 3, -Math.PI / 2, Math.PI / 2),
            new LineSeg2d(new Vec2d(12, 3), new Vec2d(12, 5)), new LineSeg2d(new Vec2d(12, 5), new Vec2d(4, 5)), new LineSeg2d(new Vec2d(4, 5), new Vec2d(4, 0))));
        yield return ("bead sector, squashed", b.Transform(b.Revolve(new PlanarProfile(Frame3d.XY, bead), y, -1.1), squash));
        yield return ("hollow block", Hollow());
    }

    /// <summary>A block with a closed hollow inside it: the inner block's faces turned to face into the hollow.</summary>
    private static Shape Hollow()
    {
        var outer = Primitives.Box(Frame3d.XY, 10, 10, 10);
        var inner = Primitives.Box(new Frame3d(new Vec3d(3, 3, 3), Vec3d.UnitX, Vec3d.UnitY), 2, 3, 4);
        return new BrepShape(K.Brep, new[] { new Solid(outer.Faces.Concat(inner.Faces.Select(f => new Face(f.Surface, !f.Sense, f.Loops)))) });
    }

    [Test]
    public static void EveryShapeIsWrittenExactly()
    {
        using var occ = Reference();
        foreach (var (name, shape) in Samples.All().Concat(Extra()))
        {
            var mine = K.Check(shape, name);
            var path = Temp("one");
            try
            {
                K.Brep.ExportStep(path, new[] { new ExportItem(name, shape, null, Mat4d.Identity) });
                var text = File.ReadAllText(path);
                // Exact geometry: no facets anywhere, one solid entity per solid.
                Assert.Equal(0, Count(text, "POLY_LOOP"), name);
                Assert.Equal(K.Brep.Solids(shape).Count, Count(text, "MANIFOLD_SOLID_BREP") + Count(text, "BREP_WITH_VOIDS"), name + ": solid entities");
                Assert.Equal(K.Brep.FaceCount(shape), Count(text, "ADVANCED_FACE"), name + ": face entities");

                var mesh = K.Brep.Tessellate(shape, TessellationOptions.Default);
                // Swept and spline faces are integrated coarsely by OpenCascade and by a mesh; plain ones closely.
                bool freeForm = mesh.Faces.Any(f => f.Kind is SurfaceKind.Extrusion or SurfaceKind.Revolution or SurfaceKind.Other or SurfaceKind.BSpline);

                // Squashed cones, spheres and tori are written as rational spline surfaces.
                bool spline = mesh.Faces.Any(f => f.Kind is SurfaceKind.Other);

                if (occ != null)
                {
                    var bodies = occ.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                    Assert.Equal(K.Brep.Solids(shape).Count, bodies.Count, name + ": bodies OpenCascade reads");
                    foreach (var body in bodies)
                    {
                        Assert.Equal(name, body.Name, name + ": body name");
                        Assert.True(occ.IsValid(body.Shape!, out var problem), $"{name}: OpenCascade's checker says: {problem}");
                    }
                    // OpenCascade's own integrals are loose on rational spline faces (0.7 % on a squashed cone whose
                    // every mesh vertex is on the true cone to 1e-15), so those are held to the mesh as well.
                    double tol = spline ? 2e-2 : freeForm ? 5e-4 : 1e-9;
                    Assert.Near(mine.Volume, bodies.Sum(x => occ.Tessellate(x.Shape!, TessellationOptions.Fine).Volume()), mine.SurfaceArea * 0.011 + 1e-9, name + ": volume of OpenCascade's mesh");
                    Assert.RelNear(mine.Volume, bodies.Sum(x => occ.MassProperties(x.Shape!).Volume), tol, name + ": volume read by OpenCascade");
                    Assert.RelNear(mine.SurfaceArea, bodies.Sum(x => occ.MassProperties(x.Shape!).SurfaceArea), tol, name + ": area read by OpenCascade");
                    Assert.Equal(K.Brep.FaceCount(shape), bodies.Sum(x => occ.FaceCount(x.Shape!)), name + ": faces read by OpenCascade");
                    if (bodies.Count == 1)
                    {
                        K.Near(mine.Centroid, occ.MassProperties(bodies[0].Shape!).Centroid, (spline ? 2e-2 : freeForm ? 5e-4 : 1e-8) * Math.Max(1, K.Brep.Bounds(shape).Diagonal), name + ": centroid read by OpenCascade");
                        // Round faces arrive as what they are: a cylinder is still a cylinder, not a spline.
                        var theirs = occ.Tessellate(bodies[0].Shape!, TessellationOptions.Default);
                        foreach (var kind in new[] { SurfaceKind.Plane, SurfaceKind.Cylinder, SurfaceKind.Cone, SurfaceKind.Sphere, SurfaceKind.Torus })
                            Assert.Equal(mesh.Faces.Count(f => f.Kind == kind), theirs.Faces.Count(f => f.Kind == kind), $"{name}: {kind} faces read by OpenCascade");
                    }
                }

                // Our own reader: the same number of bodies, each a closed mesh, the same volume within the facets' error.
                var back = StepReader.Read(path, TessellationOptions.Fine);
                var read = back.Walk().SelectMany(n => n.Node.Bodies).ToList();
                Assert.Equal(K.Brep.Solids(shape).Count, read.Count, name + ": bodies our reader reads");
                // The reader (which meshes what it reads) cannot yet mesh a spline surface that closes on itself or
                // runs into a point, so for those shapes only the reading itself is checked here.
                if (spline) continue;
                Assert.True(back.Warnings.Count == 0, $"{name}: our reader warns: {string.Join("; ", back.Warnings)}");
                foreach (var body in read) Assert.Equal(0, K.OpenEdges(body.Mesh), name + ": open edges in the mesh our reader makes");
                // (The reader meshes narrow wedges that end in a pole more coarsely than the kernel does, hence the 3 %.)
                Assert.Near(mine.Volume, read.Sum(x => x.Mesh.Volume()), mine.SurfaceArea * 0.011 + 0.03 * mine.Volume, name + ": volume read by our reader");
            }
            finally { File.Delete(path); }
        }
    }

    /// <summary>A design with a component used twice, a placed sub-assembly, body and face colours.</summary>
    private static ExportNode Design()
    {
        var b = K.Brep;
        var red = ColorRgba.FromSrgb8(200, 30, 30); var blue = ColorRgba.FromSrgb8(20, 40, 220); var green = ColorRgba.FromSrgb8(30, 160, 60);
        var plate = b.Box(Frame3d.XY, 100, 60, 10);
        var peg = b.Cylinder(Frame3d.XY, 4, 25);
        var cap = b.Sphere(new Vec3d(0, 0, 25), 6);
        var root = new ExportNode { Name = "Fixture" };
        root.Bodies.Add(new ExportItem("Base plate", plate, red, Mat4d.Identity) { FaceColors = new Dictionary<int, ColorRgba> { [1] = blue } });
        ExportNode Post(string name, Mat4d at)
        {
            var n = new ExportNode { Name = name, Transform = at };
            n.Bodies.Add(new ExportItem("Peg", peg, green, Mat4d.Identity));
            n.Bodies.Add(new ExportItem("Cap", cap, null, Mat4d.Identity));
            return n;
        }
        root.Children.Add(Post("Post", Mat4d.Translate(20, 30, 10)));
        root.Children.Add(Post("Post", Mat4d.Translate(80, 30, 10) * Mat4d.Rotate(Vec3d.UnitZ, 1.0)));
        // A sub-assembly holding a third post and a body of its own that is scaled and mirrored where it stands.
        var arm = new ExportNode { Name = "Arm", Transform = Mat4d.Translate(0, 0, 40) * Mat4d.Rotate(Vec3d.UnitX, 0.5) };
        arm.Bodies.Add(new ExportItem("Bar", b.Box(Frame3d.XY, 30, 5, 5), null, Mat4d.Mirror(Vec3d.Zero, Vec3d.UnitY) * Mat4d.Scale(new Vec3d(2, 1, 1))));
        arm.Children.Add(Post("Post", Mat4d.Translate(50, -2.5, 5)));
        root.Children.Add(arm);
        return root;
    }

    [Test]
    public static void ComponentsNamesAndColoursAreWritten()
    {
        var root = Design();
        var path = Temp("tree");
        try
        {
            K.Brep.ExportStep(path, root);
            var text = File.ReadAllText(path);
            // Products: Fixture (assembly), its own part of the same name, Post (written once, used three times),
            // Arm (assembly) and Arm's own part.
            Assert.True(Count(text, "PRODUCT") == 5, "products: " + string.Join(", ", Regex.Matches(text, @"=\s*PRODUCT\('([^']*)'").Select(m => m.Groups[1].Value)));
            Assert.Equal(6, Count(text, "NEXT_ASSEMBLY_USAGE_OCCURRENCE"));
            // Solids: the plate, one peg and one cap (shared), the bar.
            Assert.Equal(4, Count(text, "MANIFOLD_SOLID_BREP"));
            Assert.True(text.Contains("MANIFOLD_SOLID_BREP('Base plate'") && text.Contains("MANIFOLD_SOLID_BREP('Cap'"), "body names on the solids");

            double plateV = 60000, pegV = Math.PI * 16 * 25, capV = 4.0 / 3 * Math.PI * 216, barV = 30 * 5 * 5 * 2;
            var red = ColorRgba.FromSrgb8(200, 30, 30); var green = ColorRgba.FromSrgb8(30, 160, 60);
            void CheckTree(ImportedDocument doc, Func<ImportedBody, double> volume, double tol, string who)
            {
                var all = new List<(string Path, Mat4d World, ImportedBody Body)>();
                void Rec(ImportedNode n, string p, Mat4d parent)
                {
                    var w = parent * n.Transform; var here = p.Length == 0 ? n.Name : p + "/" + n.Name;
                    foreach (var body in n.Bodies) all.Add((here, w, body));
                    foreach (var c in n.Children) Rec(c, here, w);
                }
                foreach (var r in doc.Roots) Rec(r, "", Mat4d.Identity);
                Assert.Equal(8, all.Count, who + ": bodies");
                var plate = all.Single(x => x.Body.Name == "Base plate");
                Assert.Equal("Fixture/Fixture", plate.Path, who);
                Assert.RelNear(plateV, volume(plate.Body), tol, who + ": plate volume");
                Assert.NotNull(plate.Body.Color, who + ": plate colour");
                Assert.Near(red.R, plate.Body.Color!.Value.R, 2e-3, who + ": plate colour");
                var pegs = all.Where(x => x.Body.Name == "Peg").ToList(); var caps = all.Where(x => x.Body.Name == "Cap").ToList();
                Assert.Equal(3, pegs.Count, who); Assert.Equal(3, caps.Count, who);
                Assert.Equal(2, pegs.Count(x => x.Path == "Fixture/Post"), who);
                Assert.Equal(1, pegs.Count(x => x.Path == "Fixture/Arm/Post"), who);
                foreach (var p in pegs)
                {
                    Assert.RelNear(pegV, volume(p.Body), tol, who + ": peg volume");
                    Assert.Near(green.G, p.Body.Color!.Value.G, 2e-3, who + ": peg colour");
                }
                foreach (var c in caps) Assert.RelNear(capV, volume(c.Body), tol, who + ": cap volume");
                // Where the posts stand: the placements multiply down the tree.
                var want = new[] { new Vec3d(20, 30, 10), new Vec3d(80, 30, 10), (Mat4d.Translate(0, 0, 40) * Mat4d.Rotate(Vec3d.UnitX, 0.5)).TransformPoint(new Vec3d(50, -2.5, 5)) };
                foreach (var w in want) Assert.True(pegs.Any(p => Vec3d.Distance(p.World.TransformPoint(Vec3d.Zero), w) < 1e-9), $"{who}: a post at {w}");
                var bar = all.Single(x => x.Body.Name == "Bar");
                Assert.Equal("Fixture/Arm/Arm", bar.Path, who);
                Assert.RelNear(barV, volume(bar.Body), tol, who + ": bar volume (scaled where it stands)");
                // The mirror puts the bar on the −Y side of the arm.
                var bb = bar.Body.Mesh.Bounds();
                Assert.Near(-5, bb.Min.Y, 1e-6, who); Assert.Near(60, bb.Max.X, 1e-6, who);
            }

            var back = StepReader.Read(path, TessellationOptions.Fine);
            Assert.True(back.Warnings.Count == 0, "our reader warns: " + string.Join("; ", back.Warnings));
            CheckTree(back, x => x.Mesh.Volume(), 3e-2, "our reader");
            // The one blue face of the plate.
            var plateMesh = back.Walk().SelectMany(n => n.Node.Bodies).Single(x => x.Name == "Base plate").Mesh;
            var blue = ColorRgba.FromSrgb8(20, 40, 220);
            Assert.Equal(1, plateMesh.Faces.Count(f => f.Color is { } c && Math.Abs(c.B - blue.B) < 2e-3 && Math.Abs(c.R - blue.R) < 2e-3));

            using var occ = Reference();
            if (occ != null)
            {
                var doc = occ.ImportStep(path, TessellationOptions.Default);
                CheckTree(doc, x => occ.MassProperties(x.Shape!).Volume, 1e-9, "OpenCascade");
                foreach (var body in doc.Walk().SelectMany(n => n.Node.Bodies)) Assert.True(occ.IsValid(body.Shape!, out var problem), "OpenCascade's checker: " + problem);
            }
        }
        finally { File.Delete(path); }
    }

    [Test]
    public static void ItemsBecomePartsOfTheirOwn()
    {
        var b = K.Brep;
        var path = Temp("items");
        try
        {
            var box = b.Box(Frame3d.XY, 10, 10, 10);
            b.ExportStep(path, new[] { new ExportItem("Cube", box, null, Mat4d.Identity), new ExportItem("Far cube", box, null, Mat4d.Translate(40, 0, 0) * Mat4d.Rotate(Vec3d.UnitZ, 0.3)) });
            var text = File.ReadAllText(path);
            Assert.Equal(2, Count(text, "PRODUCT"));
            Assert.Equal(0, Count(text, "NEXT_ASSEMBLY_USAGE_OCCURRENCE"));
            var read = StepReader.Read(path, TessellationOptions.Fine).Walk().SelectMany(n => n.Node.Bodies.Select(x => (x, n.World))).ToList();
            Assert.Equal(2, read.Count);
            var far = read.Single(x => x.x.Name == "Far cube");
            // The item's placement is in the geometry itself.
            Assert.True(far.World.ApproxEquals(Mat4d.Identity, 1e-12));
            K.Near(new Vec3d(40, 0, 0), far.x.Mesh.Bounds().Min + new Vec3d(10 * Math.Sin(0.3), 0, 0), 1e-9, "placed cube");

            Assert.Throws<KernelException>(() => b.ExportStep(Temp("none"), Array.Empty<ExportItem>()));
            Assert.Throws<KernelException>(() => b.ExportStep(Temp("none"), new ExportNode { Name = "Nothing" }));
        }
        finally { File.Delete(path); }
    }

    [Test]
    public static void TheCombinedKernelWritesItsOwnShapesItself()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var k = new HybridKernel(occ);
        var box = k.Box(Frame3d.XY, 40, 30, 10);
        var pin = k.Cylinder(new Frame3d(new Vec3d(20, 15, 10), Vec3d.UnitX, Vec3d.UnitY), 5, 20);
        // A body that is OpenCascade's: a tapered block read from OpenCascade's own format.
        var cut = k.Deserialize(K.Brep.ToOpenCascade(K.Brep.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Rect(0, 0, 40, 30)), 0, 5, 0.1)));
        Assert.False(((HybridShape)cut).IsNative);
        string own = Temp("own"), mixed = Temp("mixed");
        try
        {
            // Tarazed shapes only: written by TarazedCad (its header says so), exact, and both kernels read it back.
            k.ExportStep(own, new[] { new ExportItem("Box", box, null, Mat4d.Identity), new ExportItem("Pin", pin, null, Mat4d.Identity) });
            Assert.True(File.ReadAllText(own).Contains("'TarazedCad STEP export'"), "written by TarazedCad");
            var bodies = k.ImportStep(own, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
            Assert.Equal(2, bodies.Count);
            Assert.RelNear(12000 + Math.PI * 25 * 20, bodies.Sum(x => k.MassProperties(x.Shape!).Volume), 1e-9);

            // With a shape OpenCascade made among them, OpenCascade writes the file.
            var root = new ExportNode { Name = "Mix" };
            root.Bodies.Add(new ExportItem("Pin", pin, null, Mat4d.Identity));
            root.Bodies.Add(new ExportItem("Rounded", cut, null, Mat4d.Identity));
            k.ExportStep(mixed, root);
            Assert.False(File.ReadAllText(mixed).Contains("'TarazedCad STEP export'"), "written by OpenCascade");
            bodies = k.ImportStep(mixed, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
            Assert.RelNear(Math.PI * 25 * 20 + k.MassProperties(cut).Volume, bodies.Sum(x => k.MassProperties(x.Shape!).Volume), 1e-9);
        }
        finally { File.Delete(own); File.Delete(mixed); }
    }
}
