using System.Diagnostics;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Mesh;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

return TestRunner.Run(args);

public static class T
{
    public static readonly MeshKernel K = new();

    public static PlanarProfile Rect(double w, double h, Frame3d? f = null, double x0 = 0, double y0 = 0) =>
        new(f ?? Frame3d.XY, new Region2d(Loop2d.Rectangle(new Vec2d(x0, y0), new Vec2d(x0 + w, y0 + h))));

    public static double Vol(Shape s) => T.K.MassProperties(s).Volume;

    public static void Valid(Shape s, string what = "shape")
    {
        Assert.True(T.K.IsValid(s, out var problem), $"{what} invalid: {problem}");
    }

    public static ShapeMesh Mesh(Shape s) => T.K.Tessellate(s, TessellationOptions.Default);

    /// <summary>Index of the face whose area-weighted normal is closest to n and whose centroid is furthest along n.</summary>
    public static int FaceFacing(Shape s, Vec3d n)
    {
        var m = Mesh(s);
        int best = -1; double bs = double.MinValue;
        for (int f = 0; f < m.Faces.Count; f++)
        {
            if (m.Faces[f].Kind != SurfaceKind.Plane) continue;
            if (Vec3d.Dot(m.Faces[f].Direction, n) < 0.999) continue;
            double d = Vec3d.Dot(m.FaceCentroid(f), n);
            if (d > bs) { bs = d; best = f; }
        }
        return best;
    }

    /// <summary>Straight edge between the two planar faces facing a and b (outermost).</summary>
    public static int EdgeBetween(Shape s, Vec3d a, Vec3d b)
    {
        var m = Mesh(s);
        int fa = FaceFacing(s, a), fb = FaceFacing(s, b);
        for (int e = 0; e < m.Edges.Count; e++)
        {
            var ed = m.Edges[e];
            if ((ed.FaceA == fa && ed.FaceB == fb) || (ed.FaceA == fb && ed.FaceB == fa)) return e;
        }
        return -1;
    }
}

public static class PrimitiveTests
{
    [Test]
    public static void BoxVolumeAndTopology()
    {
        var s = T.K.Box(Frame3d.XY, 10, 20, 30);
        T.Valid(s);
        Assert.Near(6000, T.Vol(s), 1e-6);
        Assert.Equal(6, T.K.FaceCount(s));
        Assert.Equal(12, T.K.EdgeCount(s));
        var mp = T.K.MassProperties(s);
        Assert.Near(2200, mp.SurfaceArea, 1e-6);
        Assert.True(mp.Centroid.ApproxEquals(new Vec3d(5, 10, 15), 1e-9));
        Assert.Near(6000.0 / 12 * (20 * 20 + 30 * 30), mp.InertiaAboutCentroid[0], 1e-3);
        var m = T.Mesh(s);
        Assert.Empty(m.Validate());
        foreach (var f in m.Faces) Assert.True(f.Kind == SurfaceKind.Plane);
        foreach (var e in m.Edges) { Assert.True(e.Kind == CurveKind.Line); Assert.True(e.FaceA >= 0 && e.FaceB >= 0); }
    }

    [Test]
    public static void BoxInRotatedFrame()
    {
        var f = Frame3d.FromNormal(new Vec3d(1, 2, 3), new Vec3d(1, 1, 1));
        var s = T.K.Box(f, 4, 5, 6);
        T.Valid(s);
        Assert.Near(120, T.Vol(s), 1e-6);
        // Negative size extends the other way and keeps positive volume.
        var n = T.K.Box(Frame3d.XY, -4, 5, 6);
        T.Valid(n);
        Assert.Near(120, T.Vol(n), 1e-6);
    }

    [Test]
    public static void CylinderConeSphereTorus()
    {
        var cyl = T.K.Cylinder(Frame3d.XY, 5, 10);
        T.Valid(cyl);
        Assert.Equal(3, T.K.FaceCount(cyl));
        Assert.RelNear(Math.PI * 25 * 10, T.Vol(cyl), 0.01);
        var mc = T.Mesh(cyl);
        Assert.Equal(1, mc.Faces.Count(f => f.Kind == SurfaceKind.Cylinder));
        Assert.Equal(2, mc.Faces.Count(f => f.Kind == SurfaceKind.Plane));
        Assert.Equal(2, mc.Edges.Count);
        Assert.True(mc.Edges.All(e => e.Kind == CurveKind.Circle && Math.Abs(e.Radius - 5) < 1e-6));

        var cone = T.K.Cone(Frame3d.XY, 5, 2, 10);
        T.Valid(cone);
        Assert.RelNear(Math.PI * 10 / 3 * (25 + 10 + 4), T.Vol(cone), 0.01);
        var apex = T.K.Cone(Frame3d.XY, 5, 0, 10);
        T.Valid(apex);
        Assert.Equal(2, T.K.FaceCount(apex));
        Assert.RelNear(Math.PI * 25 * 10 / 3, T.Vol(apex), 0.01);

        var sph = T.K.Sphere(new Vec3d(1, 2, 3), 10);
        T.Valid(sph);
        Assert.Equal(1, T.K.FaceCount(sph));
        Assert.RelNear(4.0 / 3 * Math.PI * 1000, T.Vol(sph), 0.015);
        Assert.True(T.K.MassProperties(sph).Centroid.ApproxEquals(new Vec3d(1, 2, 3), 1e-3));

        var tor = T.K.Torus(Frame3d.XY, 10, 2);
        T.Valid(tor);
        Assert.RelNear(2 * Math.PI * Math.PI * 10 * 4, T.Vol(tor), 0.02);
    }

    [Test]
    public static void SmoothNormalsOnCurvedFaces()
    {
        var m = T.Mesh(T.K.Cylinder(Frame3d.XY, 5, 10));
        int side = m.Faces.FindIndex(f => f.Kind == SurfaceKind.Cylinder);
        for (int t = 0; t < m.TriangleCount; t++)
        {
            if (m.TriangleFace[t] != side) continue;
            for (int k = 0; k < 3; k++)
            {
                var p = m.Positions[m.Indices[3 * t + k]]; var n = m.Normals[m.Indices[3 * t + k]];
                Assert.Near(1, n.Length, 1e-9);
                Assert.Near(0, n.Z, 1e-9);
                Assert.True(Vec3d.Dot(n, new Vec3d(p.X, p.Y, 0).Normalized()) > 0.9999);
            }
        }
    }

    [Test]
    public static void Determinism()
    {
        var a = T.K.Cylinder(Frame3d.XY, 5, 10);
        var b = T.K.Cylinder(Frame3d.XY, 5, 10);
        Assert.Equal(a.CacheKey, b.CacheKey);
        var ma = T.Mesh(a); var mb = T.Mesh(b);
        Assert.Equal(ma.Edges.Count, mb.Edges.Count);
        for (int i = 0; i < ma.Edges.Count; i++) Assert.True(ma.Edges[i].Midpoint().ApproxEquals(mb.Edges[i].Midpoint(), 0));
    }
}

public static class SketchTests
{
    [Test]
    public static void ExtrudeRectangle()
    {
        var s = T.K.Extrude(T.Rect(10, 20), 0, 5);
        T.Valid(s);
        Assert.Near(1000, T.Vol(s), 1e-6);
        Assert.Equal(6, T.K.FaceCount(s));
        // start/end offsets
        var s2 = T.K.Extrude(T.Rect(10, 20, Frame3d.XY.Offset(3)), 2, 7);
        Assert.True(T.K.Bounds(s2).Min.ApproxEquals(new Vec3d(0, 0, 5), 1e-9));
        Assert.True(T.K.Bounds(s2).Max.ApproxEquals(new Vec3d(10, 20, 10), 1e-9));
    }

    [Test]
    public static void ExtrudeRectangleWithCircularHole()
    {
        var region = new Region2d(Loop2d.Rectangle(new Vec2d(0, 0), new Vec2d(40, 30)), new List<Loop2d> { Loop2d.Circle(new Vec2d(20, 15), 6) });
        var s = T.K.Extrude(new PlanarProfile(Frame3d.XY, region), 0, 10);
        T.Valid(s);
        Assert.RelNear((1200 - Math.PI * 36) * 10, T.Vol(s), 0.005);
        Assert.Equal(7, T.K.FaceCount(s)); // 4 sides + hole + 2 caps
        var m = T.Mesh(s);
        Assert.Equal(1, m.Faces.Count(f => f.Kind == SurfaceKind.Cylinder));
        Assert.Equal(2, m.Edges.Count(e => e.Kind == CurveKind.Circle));
    }

    [Test]
    public static void TwoRegionProfileGivesCompound()
    {
        var p = new PlanarProfile(Frame3d.XY,
            new Region2d(Loop2d.Rectangle(new Vec2d(0, 0), new Vec2d(10, 10))),
            new Region2d(Loop2d.Rectangle(new Vec2d(20, 0), new Vec2d(30, 10))));
        var s = T.K.Extrude(p, 0, 4);
        T.Valid(s);
        Assert.Near(800, T.Vol(s), 1e-6);
        Assert.Equal(2, T.K.Solids(s).Count);
        foreach (var part in T.K.Solids(s)) Assert.Near(400, T.Vol(part), 1e-6);
    }

    [Test]
    public static void TaperedFrustum()
    {
        double r = 10, h = 20, a = MathX.Rad(5);
        var s = T.K.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(Loop2d.Circle(Vec2d.Zero, r))), 0, h, a);
        T.Valid(s);
        double r2 = r - h * Math.Tan(a);
        double expect = Math.PI * h / 3 * (r * r + r * r2 + r2 * r2);
        Assert.RelNear(expect, T.Vol(s), 0.01);
        var m = T.Mesh(s);
        Assert.Equal(1, m.Faces.Count(f => f.Kind == SurfaceKind.Cone));
        // square taper
        var sq = T.K.Extrude(T.Rect(10, 10), 0, 10, MathX.Rad(10));
        T.Valid(sq);
        double d = 10 * Math.Tan(MathX.Rad(10));
        double top = 10 - 2 * d;
        Assert.RelNear(10.0 / 3 * (100 + 10 * top + top * top), T.Vol(sq), 1e-6);
        Assert.Throws<KernelException>(() => T.K.Extrude(T.Rect(10, 10), 0, 100, MathX.Rad(10)));
        // With the profile plane between the two ends the outline is whole there and drawn in both ways from it
        // (as on the other kernels): two frustums base to base, the lower 4 high and the upper 6.
        var both = T.K.Extrude(T.Rect(10, 10), -4, 6, MathX.Rad(10));
        T.Valid(both);
        double k = Math.Tan(MathX.Rad(10));
        double Frustum(double height) { double far = 10 - 2 * k * height; return height / 3 * (100 + 10 * far + far * far); }
        Assert.RelNear(Frustum(4) + Frustum(6), T.Vol(both), 1e-6);
        Assert.Equal(10, T.Mesh(both).Faces.Count);
        var box = T.K.Bounds(both);
        Assert.True(Math.Abs(box.Size.X - 10) < 1e-9 && Math.Abs(box.Min.Z + 4) < 1e-9 && Math.Abs(box.Max.Z - 6) < 1e-9, $"{box.Min} to {box.Max}");
    }

    [Test]
    public static void RevolvePappus()
    {
        // rectangle 4 x 6 at x in [10,14] revolved about Z (profile in XZ plane)
        var prof = new PlanarProfile(Frame3d.XZ, new Region2d(Loop2d.Rectangle(new Vec2d(10, 0), new Vec2d(14, 6))));
        var full = T.K.Revolve(prof, Axis3d.Z, MathX.TwoPi);
        T.Valid(full);
        double expect = 2 * Math.PI * 12 * 24;
        Assert.RelNear(expect, T.Vol(full), 0.01);
        var half = T.K.Revolve(prof, Axis3d.Z, Math.PI);
        T.Valid(half);
        Assert.RelNear(expect / 2, T.Vol(half), 0.01);
        var neg = T.K.Revolve(prof, Axis3d.Z, -Math.PI / 2);
        T.Valid(neg);
        Assert.RelNear(expect / 4, T.Vol(neg), 0.01);
        // profile touching the axis: cylinder via revolve, no degenerate triangles
        var disc = new PlanarProfile(Frame3d.XZ, new Region2d(Loop2d.Rectangle(new Vec2d(0, 0), new Vec2d(5, 10))));
        var cyl = T.K.Revolve(disc, Axis3d.Z, MathX.TwoPi);
        T.Valid(cyl);
        Assert.RelNear(Math.PI * 25 * 10, T.Vol(cyl), 0.01);
        var mesh = T.Mesh(cyl);
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (a, b, c) = mesh.Triangle(t);
            Assert.True(Vec3d.Cross(b - a, c - a).Length > 1e-9, "degenerate triangle");
        }
        // half-disc about its diameter => sphere
        var half2 = new Region2d(new Loop2d(new ArcSeg2d(Vec2d.Zero, 8, -Math.PI / 2, Math.PI), new LineSeg2d(new Vec2d(0, 8), new Vec2d(0, -8))));
        var sph = T.K.Revolve(new PlanarProfile(Frame3d.XZ, half2), Axis3d.Z, MathX.TwoPi);
        T.Valid(sph);
        Assert.RelNear(4.0 / 3 * Math.PI * 512, T.Vol(sph), 0.015);
        Assert.True(T.Mesh(sph).Faces.Any(f => f.Kind == SurfaceKind.Sphere));
        // crossing the axis is rejected
        var bad = new PlanarProfile(Frame3d.XZ, new Region2d(Loop2d.Rectangle(new Vec2d(-1, 0), new Vec2d(1, 5))));
        Assert.Throws<KernelException>(() => T.K.Revolve(bad, Axis3d.Z, MathX.TwoPi));
    }

    [Test]
    public static void SweepStraightEqualsExtrude()
    {
        var prof = T.Rect(10, 6);
        var path = new Path3d(new Polyline3d(new List<Vec3d> { Vec3d.Zero, new Vec3d(0, 0, 25) }));
        var s = T.K.Sweep(prof, path, new SweepOptions());
        T.Valid(s);
        Assert.Near(10 * 6 * 25, T.Vol(s), 1e-6);
        Assert.Equal(6, T.K.FaceCount(s));
        var e = T.K.Extrude(prof, 0, 25);
        Assert.True(T.K.Bounds(s).Max.ApproxEquals(T.K.Bounds(e).Max, 1e-9));
    }

    [Test]
    public static void SweepAlongArcAndTwistAndScale()
    {
        // circle swept along a quarter circle in the XZ plane: Pappus
        var prof = new PlanarProfile(Frame3d.XY.Transformed(Mat4d.Identity), new Region2d(Loop2d.Circle(Vec2d.Zero, 2)));
        // path: start at origin heading +Z, bend toward +X, radius 20
        var pts = new List<Vec3d>();
        for (int i = 0; i <= 40; i++) { double a = Math.PI / 2 * i / 40; pts.Add(new Vec3d(20 - 20 * Math.Cos(a), 0, 20 * Math.Sin(a))); }
        var s = T.K.Sweep(prof, new Path3d(new Polyline3d(pts)), new SweepOptions());
        T.Valid(s);
        double expect = Math.PI * 4 * (2 * Math.PI * 20 / 4);
        Assert.RelNear(expect, T.Vol(s), 0.02);
        // end scale: straight sweep of a square tapering to half size is a frustum
        var sq = T.Rect(10, 10, Frame3d.XY, -5, -5);
        var path = new Path3d(new Polyline3d(new List<Vec3d> { Vec3d.Zero, new Vec3d(0, 0, 30) }));
        var sc = T.K.Sweep(sq, path, new SweepOptions { EndScale = 0.5 });
        T.Valid(sc);
        Assert.RelNear(30.0 / 3 * (100 + 50 + 25), T.Vol(sc), 1e-6);
        // twist keeps the volume of a prism
        var tw = T.K.Sweep(sq, path, new SweepOptions { TwistAngle = Math.PI / 2 });
        T.Valid(tw);
        Assert.RelNear(3000, T.Vol(tw), 0.03);
    }

    [Test]
    public static void LoftSquareToSquareIsPrism()
    {
        var a = T.Rect(10, 10);
        var b = T.Rect(10, 10, Frame3d.XY.Offset(20));
        var s = T.K.Loft(new[] { a, b }, new LoftOptions { Ruled = true });
        T.Valid(s);
        Assert.Near(2000, T.Vol(s), 1e-6);
        Assert.Equal(6, T.K.FaceCount(s));
        var tapered = T.K.Loft(new[] { T.Rect(10, 10), T.Rect(4, 4, Frame3d.XY.Offset(10), 3, 3) }, new LoftOptions());
        T.Valid(tapered);
        Assert.RelNear(10.0 / 3 * (100 + 40 + 16), T.Vol(tapered), 1e-6);
    }

    [Test]
    public static void LoftSquareToCircleAndSmoothAndClosed()
    {
        var sq = T.Rect(10, 10, Frame3d.XY, -5, -5);
        var ci = new PlanarProfile(Frame3d.XY.Offset(15), new Region2d(Loop2d.Circle(Vec2d.Zero, 5)));
        var s = T.K.Loft(new[] { sq, ci }, new LoftOptions { Ruled = true });
        T.Valid(s);
        Assert.True(T.Vol(s) > 100 * 15 * 0.7 && T.Vol(s) < 100 * 15);
        var mid = T.Rect(14, 14, Frame3d.XY.Offset(10), -7, -7);
        var sm = T.K.Loft(new[] { T.Rect(10, 10, Frame3d.XY, -5, -5), mid, T.Rect(10, 10, Frame3d.XY.Offset(20), -5, -5) }, new LoftOptions());
        T.Valid(sm);
        Assert.True(T.Vol(sm) > 2000 && T.Vol(sm) < 14 * 14 * 20);
        // closed loft around a ring of sections (rings in planes through the Z axis)
        var secs = new List<PlanarProfile>();
        for (int i = 0; i < 12; i++)
        {
            double a = MathX.TwoPi * i / 12;
            var o = new Vec3d(Math.Cos(a), Math.Sin(a), 0) * 20;
            var fr = new Frame3d(o, new Vec3d(Math.Cos(a), Math.Sin(a), 0), Vec3d.UnitZ);
            secs.Add(new PlanarProfile(fr, new Region2d(Loop2d.Rectangle(new Vec2d(-2, -2), new Vec2d(2, 2)))));
        }
        var ring = T.K.Loft(secs, new LoftOptions { Closed = true, Ruled = true });
        T.Valid(ring);
        Assert.RelNear(16 * 2 * Math.PI * 20, T.Vol(ring), 0.06);
    }

    [Test]
    public static void LoftKeepsHolesAndRegions()
    {
        // square tube with a round bore, lofted to a smaller square with a smaller bore (frustum minus cone frustum)
        PlanarProfile Holed(double z, double half, double bore, Vec2d holeAt) =>
            new(Frame3d.XY.Offset(z), new Region2d(Loop2d.Rectangle(new Vec2d(-half, -half), new Vec2d(half, half)),
                                                   new List<Loop2d> { Loop2d.Circle(holeAt, bore) }));
        var tube = T.K.Loft(new[] { Holed(0, 10, 4, Vec2d.Zero), Holed(20, 6, 2, Vec2d.Zero) }, new LoftOptions { Ruled = true });
        T.Valid(tube);
        double outer = 20.0 / 3 * (400 + Math.Sqrt(400 * 144) + 144);
        double bore = Math.PI * 20.0 / 3 * (16 + 8 + 4);
        Assert.RelNear(outer - bore, T.Vol(tube), 0.01);
        // two holes, listed in a different order in the second section: matched by position
        var twoA = new PlanarProfile(Frame3d.XY, new Region2d(Loop2d.Rectangle(new Vec2d(-10, -5), new Vec2d(10, 5)),
            new List<Loop2d> { Loop2d.Circle(new Vec2d(-5, 0), 2), Loop2d.Circle(new Vec2d(5, 0), 2) }));
        var twoB = new PlanarProfile(Frame3d.XY.Offset(10), new Region2d(Loop2d.Rectangle(new Vec2d(-10, -5), new Vec2d(10, 5)),
            new List<Loop2d> { Loop2d.Circle(new Vec2d(5, 0), 2), Loop2d.Circle(new Vec2d(-5, 0), 2) }));
        var plate = T.K.Loft(new[] { twoA, twoB }, new LoftOptions { Ruled = true });
        T.Valid(plate);
        Assert.RelNear(200 * 10 - 2 * Math.PI * 4 * 10, T.Vol(plate), 0.01);
        // two separate regions become two lumps
        var pair0 = new PlanarProfile(Frame3d.XY, new Region2d(Loop2d.Rectangle(new Vec2d(0, 0), new Vec2d(4, 4))), new Region2d(Loop2d.Rectangle(new Vec2d(10, 0), new Vec2d(14, 4))));
        var pair1 = new PlanarProfile(Frame3d.XY.Offset(5), new Region2d(Loop2d.Rectangle(new Vec2d(10, 0), new Vec2d(14, 4))), new Region2d(Loop2d.Rectangle(new Vec2d(0, 0), new Vec2d(4, 4))));
        var two = T.K.Loft(new[] { pair0, pair1 }, new LoftOptions { Ruled = true });
        T.Valid(two);
        Assert.Near(2 * 16 * 5, T.Vol(two), 1e-6);
        // mismatched hole counts are reported
        var ex = Assert.Throws<KernelException>(() => T.K.Loft(new[] { Holed(0, 10, 4, Vec2d.Zero), T.Rect(10, 10, Frame3d.XY.Offset(5)) }, new LoftOptions()));
        Assert.True(ex.Message.Contains("holes"), ex.Message);
    }
}
