using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Solids from triangle meshes (Facets.cs): what an STL, OBJ or glTF file becomes when it is turned into a body that
/// can be modelled on. Triangles in one plane that hang together become one flat face.
/// </summary>
/// <remarks>
/// The meshes here are the kernel's own triangles of bodies whose faces are known, as they are (to sixteen digits) and
/// with every coordinate rounded to seven digits, which is what a file holds. Rounded, the corners of one flat face
/// are no longer in one plane to the hundred-millionth a face of the kernel has to be: they are put back on their
/// planes, and the body comes out with the faces it was drawn with.
/// </remarks>
public static class FacetTests
{
    private static readonly BrepKernel B = K.Brep;

    /// <summary>The mesh as a file would hold it: every coordinate to single precision.</summary>
    private static ShapeMesh Rounded(ShapeMesh m)
    {
        var c = m.Clone();
        for (int i = 0; i < c.Positions.Count; i++) { var p = c.Positions[i]; c.Positions[i] = new Vec3d((float)p.X, (float)p.Y, (float)p.Z); }
        return c;
    }

    private static readonly Mat4d Askew = Mat4d.Translate(new Vec3d(13.7, -4.2, 7.1)) * Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.83);

    private static BrepShape Checked(Shape made, string what, double volume, double tolerance)
    {
        var measured = K.Check(made, what, null, 0.02);
        Assert.RelNear(volume, measured.Volume, tolerance, what + ": volume");
        Assert.RelNear(measured.Volume, B.MassProperties(B.Deserialize(B.Serialize(made))).Volume, 1e-12, what + ": saved and loaded");
        return (BrepShape)made;
    }

    [Test]
    public static void FlatFacesComeBackAsTheyWereDrawn()
    {
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        // A box; a plate with a round hole (two faces with a hole in them, four sides, and the hole's wall in strips);
        // an L with a step in it. Each lying square to the axes and askew, as it is and rounded.
        var plate = B.Boolean(BooleanOp.Subtract, B.Box(Frame3d.XY, 60, 40, 8), new[] { B.Cylinder(new Frame3d(new Vec3d(20, 20, -1), Vec3d.UnitX, Vec3d.UnitY), 6, 10) });
        var angle = B.Boolean(BooleanOp.Union, B.Box(Frame3d.XY, 50, 20, 10), new[] { B.Box(new Frame3d(new Vec3d(0, 0, 10), Vec3d.UnitX, Vec3d.UnitY), 15, 20, 25) });
        foreach (var (name, body, flat) in new[] { ("box", B.Box(Frame3d.XY, 10, 20, 30), 6), ("plate with a hole", plate, 6), ("angle", angle, 8) })
            foreach (bool askew in new[] { false, true })
                foreach (bool rounded in new[] { false, true })
                {
                    string what = $"{name}{(askew ? ", askew" : "")}{(rounded ? ", rounded to seven digits" : "")}";
                    var mesh = B.Tessellate(askew ? B.Transform(body, Askew) : body, TessellationOptions.Default);
                    if (rounded) mesh = Rounded(mesh);
                    double exact = B.MassProperties(body).Volume;
                    var made = Checked(B.FromMesh(mesh), what, mesh.Volume(), rounded ? 1e-7 : 1e-12);
                    // The strips of the hole's wall stay strips: the plate has its six flat faces and one for each
                    // strip, as many as from the mesh that was never turned or rounded (and those are as many as
                    // OpenCascade makes of that mesh: below).
                    int expected = name == "plate with a hole" ? B.FaceCount(B.FromMesh(B.Tessellate(body, TessellationOptions.Default))) : flat;
                    Assert.Equal(expected, B.FaceCount(made), what + ": faces");
                    if (name == "plate with a hole") Assert.True(expected > 20, $"{what}: {expected} faces");
                    if (name != "plate with a hole") Assert.RelNear(exact, B.MassProperties(made).Volume, rounded ? 1e-6 : 1e-12, what + ": the body's own volume");
                    // Corners that were none are gone: a box has eight, and twelve edges.
                    if (name == "box") { Assert.Equal(12, B.EdgeCount(made), what + ": edges"); Assert.Equal(8, made.Edges().SelectMany(e => new[] { e.V0, e.V1 }).Distinct().Count(), what + ": corners"); }
                    // No corner has been moved further than a few millionths of the body's size.
                    double size = mesh.Bounds().Diagonal;
                    foreach (var v in made.Edges().SelectMany(e => new[] { e.V0, e.V1 }).Distinct())
                        Assert.True(mesh.Positions.Min(p => Vec3d.Distance(p, v.P)) <= 8e-6 * size, what + ": a corner moved too far");
                    if (occ == null) continue;
                    Assert.True(occ.IsValid(occ.Deserialize(B.ToOpenCascade(made)), out var problem), $"{what}: OpenCascade's check ({problem})");
                    // OpenCascade's own: the same faces of a mesh that is exact, one for nearly every triangle of a
                    // rounded one that lies askew.
                    int theirs = occ.FaceCount(occ.FromMesh(mesh));
                    if (!rounded) Assert.Equal(theirs, B.FaceCount(made), what + ": as many faces as OpenCascade's");
                    else Assert.True(B.FaceCount(made) <= theirs, $"{what}: {B.FaceCount(made)} faces, OpenCascade's {theirs}");
                }
    }

    /// <summary>The plate's two large faces have the hole in them: one outline and one hole each.</summary>
    [Test]
    public static void AFaceWithAHoleInItAndCornersAlongStraightEdges()
    {
        var plate = B.Boolean(BooleanOp.Subtract, B.Box(Frame3d.XY, 60, 40, 8), new[] { B.Cylinder(new Frame3d(new Vec3d(20, 20, -1), Vec3d.UnitX, Vec3d.UnitY), 6, 10) });
        var made = (BrepShape)B.FromMesh(Rounded(B.Tessellate(B.Transform(plate, Askew), TessellationOptions.Default)));
        var holed = made.Faces.Where(f => f.Loops.Count == 2).ToList();
        Assert.Equal(2, holed.Count, "faces with a hole");
        foreach (var f in holed) Assert.Equal(4, f.Loops[0].Coedges.Count, "the outline of a face with a hole");
        // A box whose faces came cut into a grid of sixteen squares each: the corners along its edges and in its
        // faces are no corners of the body.
        var grid = new ShapeMesh();
        void Side(Vec3d o, Vec3d x, Vec3d y)
        {
            const int n = 4;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    int at = grid.Positions.Count;
                    foreach (var (u, v) in new[] { (i, j), (i + 1, j), (i + 1, j + 1), (i, j + 1) }) grid.Positions.Add(o + x * (u / (double)n) + y * (v / (double)n));
                    grid.AddTriangle(at, at + 1, at + 2); grid.AddTriangle(at, at + 2, at + 3);
                }
        }
        Vec3d X = new(30, 0, 0), Y = new(0, 20, 0), Z = new(0, 0, 10);
        Side(Vec3d.Zero, Y, X); Side(Z, X, Y); Side(Vec3d.Zero, X, Z); Side(Y, Z, X); Side(Vec3d.Zero, Z, Y); Side(X, Y, Z);
        Assert.Equal(192, grid.TriangleCount);
        var box = Checked(B.FromMesh(grid), "a box in a grid of triangles", 6000, 1e-12);
        Assert.Equal(6, B.FaceCount(box)); Assert.Equal(12, B.EdgeCount(box));
        foreach (var f in box.Faces) Assert.Equal(4, f.Loops.Single().Coedges.Count, "sides of a face of the box");
    }

    /// <summary>
    /// A curved body stays its triangles (or pairs of them, where two lie in one plane): nothing is made up, nothing
    /// moved. It is a body all the same: cut, measured, handed on.
    /// </summary>
    /// <summary>
    /// A hole that comes within a hair of the outline. A disc of radius 10, 2 thick, with a square hole through it
    /// whose corners are a ten-thousandth of a millimetre short of the rim (and turned so that they fall between
    /// the points the rim is drawn with). The rim's chords cut inside the circle by a hundred times that; left as
    /// they are they pass across the square's corners, the disc's two flat faces have outlines that cross, and the
    /// hole is not cut out of them at all (each came to 326 mm²). With the rim drawn finely enough where the
    /// corners are, the mesh is the body: closed, each flat face the disc less the square, π·10² − 2·9.9999².
    /// </summary>
    [Test]
    public static void AHoleThatAllButTouchesTheOutlineIsDrawnInsideIt()
    {
        const double reach = 10 - 1e-4;
        Vec2d Corner(int k) => new(reach * Math.Cos(0.13 + k * Math.PI / 2), reach * Math.Sin(0.13 + k * Math.PI / 2));
        var square = new Loop2d(new Curve2d[] { new LineSeg2d(Corner(0), Corner(1)), new LineSeg2d(Corner(1), Corner(2)), new LineSeg2d(Corner(2), Corner(3)), new LineSeg2d(Corner(3), Corner(0)) });
        var body = B.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(Loop2d.Circle(Vec2d.Zero, 10), new List<Loop2d> { square })), 0, 2);
        double flat = Math.PI * 100 - 2 * reach * reach;
        Assert.RelNear(2 * flat, B.MassProperties(body).Volume, 1e-9, "the body itself");
        K.Check(body, "the disc with the square hole");
        foreach (double deflection in new[] { 0.1, 0.01 })
        {
            var mesh = B.Tessellate(body, new TessellationOptions { LinearDeflection = deflection, AngularDeflection = 0.3 });
            // The two flat faces of the disc: all of a face's triangles at z = 0, or all at z = 2.
            int found = 0;
            for (int f = 0; f < mesh.Faces.Count; f++)
            {
                double area = 0, low = double.MaxValue, high = double.MinValue;
                for (int t = 0; t < mesh.TriangleCount; t++)
                {
                    if (mesh.TriangleFace[t] != f) continue;
                    var (p, q, r) = mesh.Triangle(t);
                    area += 0.5 * Vec3d.Cross(q - p, r - p).Length;
                    foreach (var c in new[] { p, q, r }) { low = Math.Min(low, c.Z); high = Math.Max(high, c.Z); }
                }
                if (high - low > 1e-9) continue;
                found++;
                // (The chords take a little off the disc: no more than the rim's length times how far they cut in.)
                Assert.True(area <= flat + 1e-6 && area >= flat - 2 * Math.PI * 10 * deflection, $"a flat face of the disc at {deflection}: {area:G9} for {flat:G9}");
            }
            Assert.Equal(2, found, $"the disc's two flat faces at {deflection}");
        }
    }

    [Test]
    public static void ACurvedMeshStaysFacetsAndCanBeModelledOn()
    {
        if (!OcctKernel.TryCreate(out var occ, out _)) return;
        using var hybrid = new HybridKernel(occ!);
        var mesh = B.Tessellate(B.Sphere(Vec3d.Zero, 10), TessellationOptions.Default);
        var ball = hybrid.FromMesh(mesh);
        Assert.True(((HybridShape)ball).IsNative, "made by the Tarazed kernel itself");
        Assert.RelNear(mesh.Volume(), hybrid.MassProperties(ball).Volume, 1e-12, "the volume inside the triangles");
        Assert.Equal(occ!.FaceCount(occ.FromMesh(mesh)), hybrid.FaceCount(ball), "as many faces as OpenCascade's");
        Assert.True(hybrid.IsValid(ball, out var problem), problem);
        // A square hole down the middle: the kernel's own cut, and what it leaves is what OpenCascade leaves.
        var bar = hybrid.Box(new Frame3d(new Vec3d(-2.5, -2.5, -15), Vec3d.UnitX, Vec3d.UnitY), 5, 5, 30);
        var cut = hybrid.Boolean(BooleanOp.Subtract, ball, new[] { bar });
        Assert.True(((HybridShape)cut).IsNative, "cut by the Tarazed kernel itself");
        var theirs = occ.Boolean(BooleanOp.Subtract, occ.FromMesh(mesh), new[] { occ.Box(new Frame3d(new Vec3d(-2.5, -2.5, -15), Vec3d.UnitX, Vec3d.UnitY), 5, 5, 30) });
        Assert.RelNear(occ.MassProperties(theirs).Volume, hybrid.MassProperties(cut).Volume, 1e-9, "the volume left");
        Assert.Equal(occ.FaceCount(theirs), hybrid.FaceCount(cut), "the faces left");
        K.Check(K.Brep.Deserialize(hybrid.Serialize(cut)), "a ball of triangles with a square hole", null, 0.02);
        // Rounded: some pairs no longer lie in one plane closely enough to be put back in it, and stay two triangles.
        var rounded = Checked(B.FromMesh(Rounded(mesh)), "a ball of triangles, rounded", mesh.Volume(), 1e-7);
        Assert.True(B.FaceCount(rounded) >= hybrid.FaceCount(ball) && B.FaceCount(rounded) <= mesh.TriangleCount, $"{B.FaceCount(rounded)} faces");
        // A fine one, some tens of thousands of triangles.
        var fine = B.Tessellate(B.Sphere(Vec3d.Zero, 10), new TessellationOptions { LinearDeflection = 0.002, AngularDeflection = 0.03 });
        Assert.True(fine.TriangleCount > 40000, $"{fine.TriangleCount} triangles");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var large = B.FromMesh(fine);
        long made = sw.ElapsedMilliseconds;
        Assert.RelNear(fine.Volume(), B.MassProperties(large).Volume, 1e-11, "the volume inside the fine triangles");
        sw.Restart();
        var holed = B.Boolean(BooleanOp.Subtract, large, new[] { B.Box(new Frame3d(new Vec3d(-2.5, -2.5, -15), Vec3d.UnitX, Vec3d.UnitY), 5, 5, 30) });
        Console.WriteLine($"    {fine.TriangleCount} triangles: a solid of {B.FaceCount(large)} faces in {made} ms, a square hole through it in {sw.ElapsedMilliseconds} ms ({B.FaceCount(holed)} faces)");
        Assert.True(B.IsValid(holed, out problem), problem);
    }

    /// <summary>
    /// Triangles that run the wrong way round, all of them or some; two parts in one mesh; a hollow; a part inside
    /// the hollow.
    /// </summary>
    [Test]
    public static void WhichWayRoundAndSkinsInsideSkins()
    {
        var box = B.Tessellate(B.Box(Frame3d.XY, 10, 10, 10), TessellationOptions.Default);
        var turned = box.Clone();
        for (int t = 0; t < turned.Indices.Count; t += 3) (turned.Indices[t + 1], turned.Indices[t + 2]) = (turned.Indices[t + 2], turned.Indices[t + 1]);
        Checked(B.FromMesh(turned), "every triangle the wrong way round", 1000, 1e-12);
        var mixed = box.Clone();
        for (int t = 0; t < mixed.Indices.Count; t += 9) (mixed.Indices[t + 1], mixed.Indices[t + 2]) = (mixed.Indices[t + 2], mixed.Indices[t + 1]);
        Assert.Equal(6, B.FaceCount(Checked(B.FromMesh(mixed), "every third triangle the wrong way round", 1000, 1e-12)), "faces");

        ShapeMesh Together(params ShapeMesh[] parts)
        {
            var all = new ShapeMesh();
            foreach (var part in parts)
            {
                int at = all.Positions.Count;
                all.Positions.AddRange(part.Positions);
                for (int t = 0; t < part.TriangleCount; t++) all.AddTriangle(at + part.Indices[3 * t], at + part.Indices[3 * t + 1], at + part.Indices[3 * t + 2]);
            }
            return all;
        }
        ShapeMesh Cube(double from, double side) => B.Tessellate(B.Box(new Frame3d(new Vec3d(from, from, from), Vec3d.UnitX, Vec3d.UnitY), side, side, side), TessellationOptions.Default);
        // Two parts side by side: two solids.
        var two = Checked(B.FromMesh(Together(Cube(0, 10), Cube(20, 5))), "two parts in one mesh", 1125, 1e-12);
        Assert.Equal(2, two.Solids.Count, "solids");
        // A cube with a cubic hollow, the hollow's triangles given facing either way: one solid, less the hollow.
        var hollow = Checked(B.FromMesh(Together(Cube(0, 10), Cube(3, 4))), "a cube with a hollow", 1000 - 64, 1e-12);
        Assert.Equal(1, hollow.Solids.Count, "solids"); Assert.Equal(12, B.FaceCount(hollow), "faces");
        var facingIn = Cube(3, 4);
        for (int t = 0; t < facingIn.Indices.Count; t += 3) (facingIn.Indices[t + 1], facingIn.Indices[t + 2]) = (facingIn.Indices[t + 2], facingIn.Indices[t + 1]);
        Assert.Equal(1, Checked(B.FromMesh(Together(Cube(0, 10), facingIn)), "a cube with a hollow facing in", 936, 1e-12).Solids.Count, "solids");
        // And a part loose inside the hollow: two solids.
        var nested = Checked(B.FromMesh(Together(Cube(0, 10), Cube(3, 4), Cube(4.5, 1))), "a part inside the hollow", 936 + 1, 1e-12);
        Assert.Equal(2, nested.Solids.Count, "solids");
    }

    /// <summary>
    /// Where more flat faces meet in a corner than can meet in a point once the corner is rounded (the tip of a
    /// pyramid with six sides), the faces there cannot all be put back in their planes: those at the tip stay triangles.
    /// </summary>
    [Test]
    public static void MorePlanesInACornerThanMeetInAPoint()
    {
        var pyramid = new ShapeMesh();
        var tip = new Vec3d(0.3, -0.2, 17.123456789);
        var rim = Enumerable.Range(0, 6).Select(i => new Vec3d(10 * Math.Cos(i * Math.PI / 3 + 0.1), 10 * Math.Sin(i * Math.PI / 3 + 0.1), 0)).ToList();
        // Each side in two triangles (with a corner half way up one edge), and the base in four.
        pyramid.Positions.Add(tip); pyramid.Positions.AddRange(rim);
        for (int i = 0; i < 6; i++) pyramid.Positions.Add((tip + rim[i]) / 2);
        for (int i = 0; i < 6; i++)
        {
            int a = 1 + i, b = 1 + (i + 1) % 6, m = 7 + i, m2 = 7 + (i + 1) % 6;
            pyramid.AddTriangle(a, b, m2); pyramid.AddTriangle(a, m2, m); pyramid.AddTriangle(m, m2, 0);
        }
        for (int i = 1; i + 1 < 6; i++) pyramid.AddTriangle(1, 1 + i + 1, 1 + i);
        double volume = pyramid.Volume();
        var exact = Checked(B.FromMesh(pyramid), "a pyramid of six sides", volume, 1e-12);
        Assert.Equal(7, B.FaceCount(exact), "faces of the exact one");
        var moved = pyramid.Clone();
        for (int i = 0; i < moved.Positions.Count; i++) moved.Positions[i] = Askew.TransformPoint(moved.Positions[i]);
        var rounded = Checked(B.FromMesh(Rounded(moved)), "a pyramid of six sides, askew and rounded", volume, 1e-6);
        Assert.True(B.FaceCount(rounded) >= 7 && B.FaceCount(rounded) <= 22, $"{B.FaceCount(rounded)} faces");
    }

    [Test]
    public static void WhatIsNoSolidIsRefusedInWords()
    {
        var box = B.Tessellate(B.Box(Frame3d.XY, 10, 10, 10), TessellationOptions.Default);
        var open = box.Clone();
        open.Indices.RemoveRange(0, 6); open.TriangleFace.RemoveRange(0, 2);
        Assert.True(Assert.Throws<KernelException>(() => B.FromMesh(open)).Message.Contains("not closed"), "two triangles missing");
        Assert.True(Assert.Throws<KernelException>(() => B.FromMesh(new ShapeMesh())).Message.Contains("four triangles"), "no triangles");
        // Two cubes that share an edge: four triangles meet in it.
        var pair = new ShapeMesh();
        foreach (var at in new[] { Vec3d.Zero, new Vec3d(10, 10, 0) })
        {
            int first = pair.Positions.Count;
            pair.Positions.AddRange(box.Positions.Select(p => p + at));
            for (int t = 0; t < box.TriangleCount; t++) pair.AddTriangle(first + box.Indices[3 * t], first + box.Indices[3 * t + 1], first + box.Indices[3 * t + 2]);
        }
        Assert.True(Assert.Throws<KernelException>(() => B.FromMesh(pair)).Message.Contains("more than two triangles"), "two cubes sharing an edge");
        var bad = box.Clone();
        bad.Positions[0] = new Vec3d(double.NaN, 0, 0);
        Assert.True(Assert.Throws<KernelException>(() => B.FromMesh(bad)).Message.Contains("not a number"), "a point that is not a number");
    }
}
