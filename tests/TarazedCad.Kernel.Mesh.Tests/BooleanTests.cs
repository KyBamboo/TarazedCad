using System.Diagnostics;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Mesh;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

public static class BooleanTests
{
    static Shape Cube(double x, double y, double z, double s) => T.K.Box(new Frame3d(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY), s, s, s);

    [Test]
    public static void CubeMinusCylinderVolume()
    {
        var cube = Cube(0, 0, 0, 20);
        var cyl = T.K.Cylinder(new Frame3d(new Vec3d(10, 10, -5), Vec3d.UnitX, Vec3d.UnitY), 4, 30);
        var r = T.K.Boolean(BooleanOp.Subtract, cube, new[] { cyl });
        T.Valid(r);
        double cylInside = T.Vol(cyl) * 20.0 / 30.0;
        Assert.RelNear(8000 - cylInside, T.Vol(r), 1e-6);
        Assert.Equal(7, T.K.FaceCount(r)); // 6 box faces + hole wall
        var m = T.Mesh(r);
        Assert.Equal(1, m.Faces.Count(f => f.Kind == SurfaceKind.Cylinder));
        Assert.Equal(2, m.Edges.Count(e => e.Kind == CurveKind.Circle));
    }

    [Test]
    public static void BlindHoleAndCoplanarFaces()
    {
        // tool top coincides with the cube top face (coplanar) - a classic degenerate case
        var cube = Cube(0, 0, 0, 20);
        var cyl = T.K.Cylinder(new Frame3d(new Vec3d(10, 10, 8), Vec3d.UnitX, Vec3d.UnitY), 4, 12);
        var r = T.K.Boolean(BooleanOp.Subtract, cube, new[] { cyl });
        T.Valid(r);
        Assert.RelNear(8000 - T.Vol(cyl), T.Vol(r), 1e-6);
        Assert.Equal(8, T.K.FaceCount(r)); // 6 + wall + bottom
    }

    [Test]
    public static void UnionOfOverlappingCubesMergesCoplanarFaces()
    {
        var a = Cube(0, 0, 0, 10);
        var b = T.K.Box(new Frame3d(new Vec3d(5, 0, 0), Vec3d.UnitX, Vec3d.UnitY), 10, 10, 10);
        var u = T.K.Boolean(BooleanOp.Union, a, new[] { b });
        T.Valid(u);
        Assert.Near(1500, T.Vol(u), 1e-6);
        Assert.Equal(6, T.K.FaceCount(u));
        Assert.Equal(12, T.K.EdgeCount(u));
        // offset in all axes: L-shaped union with more faces
        var c = Cube(5, 5, 5, 10);
        var u2 = T.K.Boolean(BooleanOp.Union, a, new[] { c });
        T.Valid(u2);
        Assert.Near(2000 - 125, T.Vol(u2), 1e-6);
    }

    [Test]
    public static void IntersectAndSubtractCubes()
    {
        var a = Cube(0, 0, 0, 10);
        var c = Cube(5, 5, 5, 10);
        var i = T.K.Boolean(BooleanOp.Intersect, a, new[] { c });
        T.Valid(i);
        Assert.Near(125, T.Vol(i), 1e-6);
        Assert.Equal(6, T.K.FaceCount(i));
        var d = T.K.Boolean(BooleanOp.Subtract, a, new[] { c });
        T.Valid(d);
        Assert.Near(875, T.Vol(d), 1e-6);
        // disjoint / contained
        var far = Cube(100, 0, 0, 5);
        Assert.Equal(2, T.K.Solids(T.K.Boolean(BooleanOp.Union, a, new[] { far })).Count);
        Assert.Throws<KernelException>(() => T.K.Boolean(BooleanOp.Intersect, a, new[] { far }));
        var inner = Cube(3, 3, 3, 2);
        var cavity = T.K.Boolean(BooleanOp.Subtract, a, new[] { inner });
        T.Valid(cavity);
        Assert.Near(1000 - 8, T.Vol(cavity), 1e-6);
        Assert.Equal(1, T.K.Solids(cavity).Count);
        var same = T.K.Boolean(BooleanOp.Union, a, new[] { inner });
        Assert.Near(1000, T.Vol(same), 1e-6);
    }

    [Test]
    public static void TouchingFacesUnion()
    {
        var a = Cube(0, 0, 0, 10);
        var b = Cube(10, 0, 0, 10); // shares the x = 10 face
        var u = T.K.Boolean(BooleanOp.Union, a, new[] { b });
        T.Valid(u);
        Assert.Near(2000, T.Vol(u), 1e-6);
        Assert.Equal(6, T.K.FaceCount(u));
        var smaller = T.K.Box(new Frame3d(new Vec3d(10, 2, 2), Vec3d.UnitX, Vec3d.UnitY), 5, 4, 4);
        var u2 = T.K.Boolean(BooleanOp.Union, a, new[] { smaller });
        T.Valid(u2);
        Assert.Near(1000 + 80, T.Vol(u2), 1e-6);
    }

    [Test]
    public static void ChainedBooleansStayValid()
    {
        Shape s = Cube(0, 0, 0, 40);
        double expected = 64000;
        for (int i = 0; i < 4; i++)
        {
            var hole = T.K.Cylinder(new Frame3d(new Vec3d(10 + 20 * (i % 2), 10 + 20 * (i / 2), -1), Vec3d.UnitX, Vec3d.UnitY), 5, 42);
            s = T.K.Boolean(BooleanOp.Subtract, s, new[] { hole });
            expected -= T.Vol(hole) * 40.0 / 42.0;
            T.Valid(s, $"after hole {i}");
        }
        Assert.RelNear(expected, T.Vol(s), 1e-5);
        var boss = T.K.Cylinder(new Frame3d(new Vec3d(20, 20, 40), Vec3d.UnitX, Vec3d.UnitY), 6, 10);
        s = T.K.Boolean(BooleanOp.Union, s, new[] { boss });
        T.Valid(s);
        expected += T.Vol(boss);
        Assert.RelNear(expected, T.Vol(s), 1e-5);
        var slot = T.K.Box(new Frame3d(new Vec3d(-1, 18, 30), Vec3d.UnitX, Vec3d.UnitY), 42, 4, 4);
        s = T.K.Boolean(BooleanOp.Subtract, s, new[] { slot });
        T.Valid(s);
        Assert.True(T.Vol(s) < expected);
    }

    [Test]
    public static void SphereBooleans()
    {
        var a = T.K.Sphere(Vec3d.Zero, 10);
        var b = T.K.Sphere(new Vec3d(8, 0, 0), 10);
        var u = T.K.Boolean(BooleanOp.Union, a, new[] { b });
        var i = T.K.Boolean(BooleanOp.Intersect, a, new[] { b });
        var d = T.K.Boolean(BooleanOp.Subtract, a, new[] { b });
        T.Valid(u); T.Valid(i); T.Valid(d);
        Assert.RelNear(T.Vol(a) + T.Vol(b) - T.Vol(i), T.Vol(u), 1e-6);
        Assert.RelNear(T.Vol(a) - T.Vol(i), T.Vol(d), 1e-6);
        // lens volume of two overlapping spheres
        double h = 10 - 4;
        double lens = 2 * Math.PI * h * h * (3 * 10 - h) / 3;
        Assert.RelNear(lens, T.Vol(i), 0.03);
    }

    [Test]
    public static void LargeSphereBooleanTiming()
    {
        var k = new MeshKernel { ChordTolerance = 0.0025 };
        var a = k.Sphere(Vec3d.Zero, 10);
        var b = k.Sphere(new Vec3d(7, 1, 0.5), 10);
        int triA = k.Tessellate(a, TessellationOptions.Default).TriangleCount;
        Assert.True(triA > 15000, $"expected ~20k triangles, got {triA}");
        var sw = Stopwatch.StartNew();
        var u = k.Boolean(BooleanOp.Union, a, new[] { b });
        var t1 = sw.ElapsedMilliseconds;
        var i = k.Boolean(BooleanOp.Intersect, a, new[] { b });
        var t2 = sw.ElapsedMilliseconds - t1;
        var d = k.Boolean(BooleanOp.Subtract, a, new[] { b });
        var t3 = sw.ElapsedMilliseconds - t1 - t2;
        Console.WriteLine($"       two {triA}-triangle spheres: union {t1} ms, intersect {t2} ms, subtract {t3} ms");
        Assert.True(k.IsValid(u, out var p1), "union: " + p1);
        Assert.True(k.IsValid(i, out var p2), "intersect: " + p2);
        Assert.True(k.IsValid(d, out var p3), "subtract: " + p3);
        Assert.RelNear(k.MassProperties(a).Volume + k.MassProperties(b).Volume - k.MassProperties(i).Volume, k.MassProperties(u).Volume, 1e-6);
        Assert.True(sw.ElapsedMilliseconds < 30000, "too slow");
    }

    [Test]
    public static void RandomSpherePairsStayValid()
    {
        // Random overlapping sphere pairs at the default resolution: every result must be a valid solid with consistent volumes.
        var rnd = new Random(12345);
        var k = new MeshKernel { ChordTolerance = 0.02 };
        for (int i = 0; i < 12; i++)
        {
            var ca = new Vec3d(rnd.NextDouble() * 2, rnd.NextDouble() * 2, rnd.NextDouble() * 2);
            var cb = new Vec3d(3 + rnd.NextDouble() * 10, rnd.NextDouble() * 6 - 3, rnd.NextDouble() * 6 - 3);
            var a = k.Sphere(ca, 6 + rnd.NextDouble() * 4);
            var b = k.Sphere(cb, 5 + rnd.NextDouble() * 5);
            double va = k.MassProperties(a).Volume, vb = k.MassProperties(b).Volume;
            Shape? u = null, x = null, d = null;
            try { u = k.Boolean(BooleanOp.Union, a, new[] { b }); } catch (KernelException e) { Assert.True(false, $"#{i} union: {e.Message}"); }
            try { x = k.Boolean(BooleanOp.Intersect, a, new[] { b }); } catch (KernelException) { }
            try { d = k.Boolean(BooleanOp.Subtract, a, new[] { b }); } catch (KernelException e) { Assert.True(false, $"#{i} subtract: {e.Message}"); }
            Assert.True(k.IsValid(u!, out var pu), $"#{i} union invalid: {pu}");
            double vu = k.MassProperties(u!).Volume, vd = k.MassProperties(d!).Volume;
            double vx = 0;
            if (x != null) { Assert.True(k.IsValid(x, out var px), $"#{i} intersect invalid: {px}"); vx = k.MassProperties(x).Volume; }
            Assert.True(k.IsValid(d!, out var pd), $"#{i} subtract invalid: {pd}");
            Assert.RelNear(va + vb - vx, vu, 1e-6);
            Assert.RelNear(va - vx, vd, 1e-6);
        }
    }

    [Test]
    public static void BooleansAreDeterministic()
    {
        var a = Cube(0, 0, 0, 20);
        var cyl = T.K.Cylinder(new Frame3d(new Vec3d(10, 10, -5), Vec3d.UnitX, Vec3d.UnitY), 4, 30);
        var sph = T.K.Sphere(new Vec3d(3, 4, 18), 7);
        string? Run()
        {
            var r = T.K.Boolean(BooleanOp.Subtract, a, new[] { cyl });
            r = T.K.Boolean(BooleanOp.Union, r, new[] { sph });
            return r.CacheKey;
        }
        Assert.Equal(Run(), Run());
    }

    [Test]
    public static void CoplanarInTriangleCountsTheBoundaryAsInside()
    {
        // The "on" test of coplanar sub-triangles: inside, on an edge or within eps of one is inside; further out is not.
        // (It used to require more than eps inside, so on and near the edges came out as outside.)
        var a = new Vec3d(0, 0, 0); var b = new Vec3d(10, 0, 0); var c = new Vec3d(0, 10, 0); var n = Vec3d.UnitZ;
        const double eps = 1e-6;
        Assert.True(Corefine.InTriangle(new Vec3d(2, 2, 0), a, b, c, n, eps), "inside");
        Assert.True(Corefine.InTriangle(new Vec3d(5, 0, 0), a, b, c, n, eps), "on an edge");
        Assert.True(Corefine.InTriangle(new Vec3d(5, 0.5 * eps, 0), a, b, c, n, eps), "just inside an edge");
        Assert.True(Corefine.InTriangle(new Vec3d(5, -0.5 * eps, 0), a, b, c, n, eps), "within eps outside an edge");
        Assert.True(Corefine.InTriangle(new Vec3d(5, 5, 0), a, b, c, n, eps), "on the hypotenuse");
        Assert.False(Corefine.InTriangle(new Vec3d(5, -2 * eps, 0), a, b, c, n, eps), "outside");
        Assert.False(Corefine.InTriangle(new Vec3d(6, 6, 0), a, b, c, n, eps), "past the hypotenuse");
        Assert.False(Corefine.InTriangle(new Vec3d(2, 2, 0), a, c, b, n, eps), "clockwise triangle seen from n");
    }

    static Shape Box(double x0, double y0, double z0, double x1, double y1, double z1) =>
        T.K.Box(new Frame3d(new Vec3d(x0, y0, z0), Vec3d.UnitX, Vec3d.UnitY), x1 - x0, y1 - y0, z1 - z0);

    static Shape TurnedBox(Vec3d o, double angle, double side, double height) =>
        T.K.Box(new Frame3d(o, new Vec3d(Math.Cos(angle), Math.Sin(angle), 0), new Vec3d(-Math.Sin(angle), Math.Cos(angle), 0)), side, side, height);

    [Test]
    public static void CoplanarAndTouchingBooleansCorefine()
    {
        // Face-to-face, flush, partly flush and edge-touching boxes against a 10 mm cube: corefinement itself (not the
        // BSP fallback) must give a closed solid of the right volume, and the kernel's result must agree.
        var a = Cube(0, 0, 0, 10);
        var cases = new (string Name, Shape B, double? Union, double? Subtract, double? Intersect)[]
        {
            ("stacked", Box(0, 0, 10, 10, 10, 20), 2000, 1000, null),
            ("stacked, offset", Box(5, 3, 10, 15, 13, 20), 2000, 1000, null),
            ("flush half", Box(0, 0, 0, 10, 5, 10), 1000, 500, 500),
            ("flush corner", Box(0, 0, 0, 5, 5, 5), 1000, 875, 125),
            ("overlap with four shared planes", Box(5, 0, 0, 15, 10, 10), 1500, 500, 500),
            ("patch on a side", Box(10, 2, 2, 20, 8, 8), 1360, 1000, null),
            ("turned box on top", TurnedBox(new Vec3d(5, -2, 10), 0.7, 6, 5), 1180, 1000, null),
            ("box turned a hair on top", TurnedBox(new Vec3d(2, 2, 10), 1e-7, 5, 5), 1125, 1000, null),
            ("turned box sunk flush with the top", TurnedBox(new Vec3d(5, -2, 4), 0.7, 6, 6), null, null, null),
            ("touching along an edge", Box(10, 10, 0, 20, 20, 10), null, 1000, null),
            ("touching along a top edge", Box(10, 0, 10, 20, 10, 20), null, 1000, null),
            ("thin flush slab", Box(0, 0, 0, 10, 1e-4, 10), 1000, 1000 - 0.01, 0.01),
        };
        var sa = T.K.S(a);
        var allA = Enumerable.Range(0, sa.TriangleCount).ToList();
        foreach (var (name, b, vu, vs, vi) in cases)
        {
            var sb = T.K.S(b);
            double eps = 1e-8 * Math.Max(1.0, Math.Max(sa.Bounds.Diagonal, sb.Bounds.Diagonal));
            var allB = Enumerable.Range(0, sb.TriangleCount).ToList();
            var got = new Dictionary<BooleanOp, double>();
            foreach (var (op, want) in new[] { (BooleanOp.Union, vu), (BooleanOp.Subtract, vs), (BooleanOp.Intersect, vi) })
            {
                var core = Corefine.Run(T.K, op, sa, sb, allA, allB, eps);
                bool expectCore = want != null || name.StartsWith("turned box sunk");
                if (!expectCore) continue;
                Assert.NotNull(core, $"{name} {op}: corefinement failed (fell back to BSP)");
                Assert.True(core!.Topology.IsClosedManifold, $"{name} {op}: corefinement result not closed");
                double v = T.K.MassProperties(core).Volume;
                if (want is { } w) Assert.Near(w, v, 1e-6, $"{name} {op} (corefinement)");
                var full = T.K.Boolean(op, a, new[] { b });
                T.Valid(full, $"{name} {op}");
                Assert.Near(v, T.Vol(full), 1e-6, $"{name} {op} (kernel)");
                got[op] = v;
            }
            if (got.Count == 3)
            {
                // Inclusion-exclusion for the case without a simple closed form.
                double va = T.Vol(a), vb = T.Vol(b);
                Assert.Near(va + vb - got[BooleanOp.Intersect], got[BooleanOp.Union], 1e-6, $"{name}: union");
                Assert.Near(va - got[BooleanOp.Intersect], got[BooleanOp.Subtract], 1e-6, $"{name}: subtract");
            }
        }
    }

    [Test]
    public static void UnionOfBodiesTouchingAlongAnEdgeSaysSo()
    {
        // Two cubes meeting only along an edge cannot be joined into one closed mesh (four faces would share the
        // edge). The union must fail with a message that says why, never return a solid of the wrong volume.
        var a = Cube(0, 0, 0, 10);
        foreach (var (name, b) in new[] { ("side edge", Box(10, 10, 0, 20, 20, 10)), ("top edge", Box(10, 0, 10, 20, 10, 20)) })
        {
            var e = Assert.Throws<KernelException>(() => T.K.Boolean(BooleanOp.Union, a, new[] { b }), name);
            Assert.True(e.Message.Contains("only touch along an edge"), $"{name}: {e.Message}");
            // Subtracting a body that only touches leaves the target as it was.
            Assert.Near(1000, T.Vol(T.K.Boolean(BooleanOp.Subtract, a, new[] { b })), 1e-6, $"{name} subtract");
        }
        // Cubes that really overlap still join, and the extra check is not reached.
        Assert.Near(1500, T.Vol(T.K.Boolean(BooleanOp.Union, a, new[] { Box(5, 0, 0, 15, 10, 10) })), 1e-6, "overlapping");
    }
}
