using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

return TestRunner.Run(args);

/// <summary>Shared helpers: the kernel under test and the checks every shape gets.</summary>
internal static class K
{
    public static readonly BrepKernel Brep = new();

    /// <summary>
    /// The shape passes the kernel's validity check, its display mesh is closed (every triangle edge has exactly one
    /// partner running the other way) and the mesh's volume agrees with the exact one within the facets' error.
    /// </summary>
    /// <param name="facing">How nearly a triangle must face the way its corners' normals do (the cosine of the
    /// angle between them at least). Where a thread's groove runs out through a flat end or a chamfer, its edge
    /// meets the rim there at the thread's own slope, a degree or two, and the face beside it comes to a point as
    /// thin as a hair. The first triangle in that point is a thousandth of a millimetre high and half a millimetre
    /// long; the rim's chord under it sags ten times its height, so the triangle leans any way at all, and its
    /// neighbour on the other face leans against it. The mesh is closed and its volume right all the same. Such a
    /// body is checked with −1 here: no triangle is asked which way it faces.</param>
    public static MassProperties Check(Shape s, string what, TessellationOptions? tess = null, double meshSlack = 0.011, double facing = 0.5)
    {
        Assert.True(Brep.IsValid(s, out var problem), $"{what}: {problem}");
        var mp = Brep.MassProperties(s);
        var mesh = Brep.Tessellate(s, tess ?? TessellationOptions.Fine);
        Assert.Equal(0, OpenEdges(mesh), $"{what}: open edges in the display mesh");
        Assert.Equal(Brep.FaceCount(s), mesh.Faces.Count, $"{what}: face count");
        Assert.Equal(Brep.EdgeCount(s), mesh.Edges.Count, $"{what}: edge count");
        for (int f = 0; f < mesh.Faces.Count; f++) Assert.True(mesh.TriangleFace.Contains(f), $"{what}: face {f} has no triangles");
        // Facets cut inside curved faces: the mesh volume is a little off, by about area × deflection at most.
        Assert.Near(mp.Volume, mesh.Volume(), mp.SurfaceArea * meshSlack + 1e-9, $"{what}: mesh volume");
        // Normals of the mesh point out of the solid: each triangle's own normal agrees with its vertex normals.
        // (Not asked of a triangle that is thinner than the mesh is true to the body: one between a ball's pole
        // and two points of a cut that passes the pole close by is a few thousandths of a millimetre high and a
        // third of one long, and which way so thin a triangle faces is settled by where the mesh's points happen
        // to fall, within what they are allowed to be off. It closes the mesh and holds its sliver of volume, and
        // both of those are asked above.)
        double true_to = (tess ?? TessellationOptions.Fine) is { Relative: false } given ? given.LinearDeflection : 0;
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (a, b, c) = mesh.Triangle(t);
            var across = Vec3d.Cross(b - a, c - a);
            double longest = Math.Max(Vec3d.Distance(a, b), Math.Max(Vec3d.Distance(b, c), Vec3d.Distance(c, a)));
            if (longest > 0 && across.Length / longest < true_to) continue;
            var n = across.Normalized();
            for (int k = 0; k < 3; k++)
            {
                var vn = mesh.Normals[mesh.Indices[3 * t + k]];
                if (vn.LengthSquared < 0.5) continue; // a pole or tip has no normal of its own
                Assert.True(Vec3d.Dot(n, vn) > facing, $"{what}: triangle {t} faces away from its vertex normal");
            }
        }
        return mp;
    }

    /// <summary>Triangle edges (between welded vertices) that are not matched by exactly one edge running the other way.</summary>
    public static int OpenEdges(ShapeMesh m)
    {
        var ids = new Dictionary<(long, long, long), int>();
        int Id(Vec3d p)
        {
            var key = ((long)Math.Round(p.X * 1e7), (long)Math.Round(p.Y * 1e7), (long)Math.Round(p.Z * 1e7));
            return ids.TryGetValue(key, out var i) ? i : ids[key] = ids.Count;
        }
        var count = new Dictionary<(int, int), int>();
        for (int t = 0; t < m.TriangleCount; t++)
        {
            int a = Id(m.Positions[m.Indices[3 * t]]), b = Id(m.Positions[m.Indices[3 * t + 1]]), c = Id(m.Positions[m.Indices[3 * t + 2]]);
            if (a == b || b == c || a == c) continue;
            foreach (var e in new[] { (a, b), (b, c), (c, a) }) count[e] = count.GetValueOrDefault(e) + 1;
        }
        return count.Count(kv => kv.Value != 1 || count.GetValueOrDefault((kv.Key.Item2, kv.Key.Item1)) != 1);
    }

    public static void Near(Vec3d expected, Vec3d actual, double tol, string what) =>
        Assert.True(Vec3d.Distance(expected, actual) <= tol, $"{what}: expected {expected}, got {actual}");

    public static void Box(Box3d b, Vec3d min, Vec3d max, double tol, string what)
    {
        Near(min, b.Min, tol, what + " (bounds min)"); Near(max, b.Max, tol, what + " (bounds max)");
    }
}

public static class PrimitiveTests
{
    [Test]
    public static void Box()
    {
        var f = new Frame3d(new Vec3d(1, 2, 3), new Vec3d(1, 1, 0), new Vec3d(-1, 1, 0));
        var s = K.Brep.Box(f, 10, 20, 30);
        var mp = K.Check(s, "box");
        Assert.RelNear(6000, mp.Volume, 1e-12);
        Assert.RelNear(2 * (200 + 300 + 600), mp.SurfaceArea, 1e-12);
        K.Near(f.Origin + f.XDir * 5 + f.YDir * 10 + f.ZDir * 15, mp.Centroid, 1e-10, "box centroid");
        Assert.Equal(6, K.Brep.FaceCount(s)); Assert.Equal(12, K.Brep.EdgeCount(s));
        // Inertia of a box about its centroid, in its own axes: Ixx = V (b² + c²) / 12; here the axes are turned 45°
        // about Z, so the trace and Izz are compared instead.
        double v = 6000, ix = v * (400 + 900) / 12, iy = v * (100 + 900) / 12, iz = v * (100 + 400) / 12;
        Assert.RelNear(ix + iy + iz, mp.InertiaAboutCentroid[0] + mp.InertiaAboutCentroid[4] + mp.InertiaAboutCentroid[8], 1e-11);
        Assert.RelNear(iz, mp.InertiaAboutCentroid[8], 1e-11);
    }

    [Test]
    public static void CylinderAndCones()
    {
        var f = Frame3d.XY;
        var cyl = K.Brep.Cylinder(f, 5, 12);
        var mp = K.Check(cyl, "cylinder");
        Assert.RelNear(Math.PI * 25 * 12, mp.Volume, 1e-11);
        Assert.RelNear(2 * Math.PI * 25 + 2 * Math.PI * 5 * 12, mp.SurfaceArea, 1e-11);
        K.Near(new Vec3d(0, 0, 6), mp.Centroid, 1e-10, "cylinder centroid");
        Assert.Equal(3, K.Brep.FaceCount(cyl)); Assert.Equal(3, K.Brep.EdgeCount(cyl), "two circles and the seam");
        K.Box(K.Brep.Bounds(cyl), new Vec3d(-5, -5, 0), new Vec3d(5, 5, 12), 1e-10, "cylinder");
        // Izz = V r²/2, Ixx = V (3r² + h²)/12.
        Assert.RelNear(mp.Volume * 25 / 2, mp.InertiaAboutCentroid[8], 1e-11);
        Assert.RelNear(mp.Volume * (75 + 144) / 12, mp.InertiaAboutCentroid[0], 1e-11);

        var frustum = K.Brep.Cone(f, 6, 2, 9);
        mp = K.Check(frustum, "frustum");
        Assert.RelNear(Math.PI * 9 / 3 * (36 + 12 + 4), mp.Volume, 1e-11);
        double slant = Math.Sqrt(81 + 16);
        Assert.RelNear(Math.PI * (36 + 4) + Math.PI * (6 + 2) * slant, mp.SurfaceArea, 1e-11);

        foreach (var (r1, r2, name) in new[] { (4.0, 0.0, "cone, tip up"), (0.0, 4.0, "cone, tip down") })
        {
            var cone = K.Brep.Cone(f, r1, r2, 9);
            mp = K.Check(cone, name);
            Assert.RelNear(Math.PI * 16 * 9 / 3, mp.Volume, 1e-11, name);
            Assert.RelNear(Math.PI * 16 + Math.PI * 4 * Math.Sqrt(81 + 16), mp.SurfaceArea, 1e-11, name);
            K.Near(new Vec3d(0, 0, r2 == 0 ? 9.0 / 4 : 27.0 / 4), mp.Centroid, 1e-10, name + " centroid");
            Assert.Equal(2, K.Brep.FaceCount(cone), name);
        }
    }

    [Test]
    public static void Sphere()
    {
        var c = new Vec3d(3, -2, 7);
        var s = K.Brep.Sphere(c, 4);
        var mp = K.Check(s, "sphere");
        Assert.RelNear(4.0 / 3 * Math.PI * 64, mp.Volume, 1e-11);
        Assert.RelNear(4 * Math.PI * 16, mp.SurfaceArea, 1e-11);
        K.Near(c, mp.Centroid, 1e-10, "sphere centroid");
        Assert.RelNear(0.4 * mp.Volume * 16, mp.InertiaAboutCentroid[4], 1e-11);
        K.Box(K.Brep.Bounds(s), c - new Vec3d(4, 4, 4), c + new Vec3d(4, 4, 4), 1e-9, "sphere");
        Assert.Equal(1, K.Brep.FaceCount(s)); Assert.Equal(3, K.Brep.EdgeCount(s), "the seam and the two poles");
    }

    [Test]
    public static void Torus()
    {
        var f = new Frame3d(new Vec3d(0, 0, 5), Vec3d.UnitY, Vec3d.UnitZ); // axis along X
        var s = K.Brep.Torus(f, 10, 3);
        var mp = K.Check(s, "torus");
        Assert.RelNear(2 * Math.PI * Math.PI * 10 * 9, mp.Volume, 1e-11);
        Assert.RelNear(4 * Math.PI * Math.PI * 10 * 3, mp.SurfaceArea, 1e-11);
        K.Near(f.Origin, mp.Centroid, 1e-10, "torus centroid");
        K.Box(K.Brep.Bounds(s), new Vec3d(-3, -13, -8), new Vec3d(3, 13, 18), 1e-9, "torus");
        Assert.Equal(1, K.Brep.FaceCount(s)); Assert.Equal(2, K.Brep.EdgeCount(s));
    }
}
