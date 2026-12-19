using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Profiles used by several tests, with their exact area and centroid where a formula exists.</summary>
internal static class Profiles
{
    public static Region2d Rect(double x0, double y0, double x1, double y1) => new(Loop2d.Rectangle(new Vec2d(x0, y0), new Vec2d(x1, y1)));

    /// <summary>A 40 × 20 plate with rounded right end (a semicircle of radius 10) and a Ø8 hole.</summary>
    public static (Region2d Region, double Area) Slot()
    {
        var outer = new Loop2d(
            new LineSeg2d(new Vec2d(0, 0), new Vec2d(40, 0)),
            new ArcSeg2d(new Vec2d(40, 10), 10, -Math.PI / 2, Math.PI),
            new LineSeg2d(new Vec2d(40, 20), new Vec2d(0, 20)),
            new LineSeg2d(new Vec2d(0, 20), new Vec2d(0, 0)));
        var hole = Loop2d.Circle(new Vec2d(12, 10), 4);
        return (new Region2d(outer, new List<Loop2d> { hole }), 800 + Math.PI * 50 - Math.PI * 16);
    }

    /// <summary>
    /// Area and centroid of a region from its curves themselves (Green's theorem with Gauss points along each segment,
    /// 400 panels each: far finer than any polygon).
    /// </summary>
    public static (double Area, Vec2d Centroid) Measure(Region2d r)
    {
        double[] gx = { -0.906179845938664, -0.538469310105683, 0, 0.538469310105683, 0.906179845938664 };
        double[] gw = { 0.236926885056189, 0.478628670499366, 0.568888888888889, 0.478628670499366, 0.236926885056189 };
        double a = 0, cx = 0, cy = 0;
        foreach (var loop in new[] { r.Outer }.Concat(r.Holes))
            foreach (var seg in loop.Segments)
            {
                const int panels = 400;
                for (int j = 0; j < panels; j++)
                    for (int i = 0; i < 5; i++)
                    {
                        double t = (j + 0.5 + 0.5 * gx[i]) / panels, w = gw[i] * 0.5 / panels;
                        var p = seg.PointAt(t); var d = seg.DerivativeAt(t);
                        double cr = p.X * d.Y - p.Y * d.X;
                        // Area = ½∮(x dy − y dx); the centroid's moments are ⅓∮x·(x dy − y dx) and the same with y.
                        a += w * cr / 2; cx += w * p.X * cr / 3; cy += w * p.Y * cr / 3;
                    }
            }
        return (a, new Vec2d(cx / a, cy / a));
    }
}

public static class ExtrudeTests
{
    [Test]
    public static void PlateWithArcAndHole()
    {
        var (region, area) = Profiles.Slot();
        var frame = new Frame3d(new Vec3d(5, 5, 5), Vec3d.UnitY, Vec3d.UnitZ); // normal = +X
        var s = K.Brep.Extrude(new PlanarProfile(frame, region), 2, 9);
        var mp = K.Check(s, "plate");
        Assert.RelNear(area * 7, mp.Volume, 1e-11);
        // Sides: perimeter × height; the perimeter is 40 + 40 + 20 + π·10 outside and 8π round the hole.
        Assert.RelNear(2 * area + 7 * (100 + Math.PI * 10 + Math.PI * 8), mp.SurfaceArea, 1e-11);
        Assert.Equal(7, K.Brep.FaceCount(s), "4 sides, the hole, bottom and top");
        K.Box(K.Brep.Bounds(s), new Vec3d(7, 5, 5), new Vec3d(14, 55, 25), 1e-9, "plate");
        Assert.RelNear(5 + 5.5, mp.Centroid.X, 1e-11);
        var mesh = K.Brep.Tessellate(s, TessellationOptions.Default);
        Assert.Equal(2, mesh.Faces.Count(f => f.Kind == SurfaceKind.Cylinder), "the round end and the hole are cylinders");
        Assert.Equal(1, mesh.Faces.Count(f => f.Kind == SurfaceKind.Cylinder && Math.Abs(f.Radius - 4) < 1e-12));
        Assert.Equal(1, mesh.Edges.Count(e => e.IsSeam), "the hole's seam");
    }

    [Test]
    public static void EllipseAndSpline()
    {
        // An elliptic cylinder: π a b h.
        var ell = new Region2d(new Loop2d(new EllipseSeg2d(new Vec2d(1, 2), 8, 3, 0.4)));
        var s = K.Brep.Extrude(new PlanarProfile(Frame3d.XY, ell), 0, 10);
        var mp = K.Check(s, "elliptic cylinder");
        Assert.RelNear(Math.PI * 24 * 10, mp.Volume, 1e-11);
        K.Near(new Vec3d(1, 2, 5), mp.Centroid, 1e-10, "elliptic cylinder centroid");

        // A closed outline of two splines through fit points: volume = area × height, with the area measured on a
        // very fine polygon of the same curves.
        var top = SplineSeg2d.Interpolate(new[] { new Vec2d(0, 0), new Vec2d(10, 6), new Vec2d(22, 3), new Vec2d(30, 0) });
        var back = new LineSeg2d(new Vec2d(30, 0), new Vec2d(30, -5));
        var low = SplineSeg2d.Interpolate(new[] { new Vec2d(30, -5), new Vec2d(15, -9), new Vec2d(0, -5) });
        var close = new LineSeg2d(new Vec2d(0, -5), new Vec2d(0, 0));
        var region = new Region2d(new Loop2d(top, back, low, close));
        var (area, c) = Profiles.Measure(region.Normalized());
        s = K.Brep.Extrude(new PlanarProfile(Frame3d.XY, region), -3, 4);
        mp = K.Check(s, "spline prism");
        Assert.RelNear(Math.Abs(area) * 7, mp.Volume, 1e-8);
        K.Near(new Vec3d(c.X, c.Y, 0.5), mp.Centroid, 1e-6, "spline prism centroid");
        Assert.Equal(2, K.Brep.Tessellate(s, TessellationOptions.Default).Faces.Count(f => f.Kind == SurfaceKind.Extrusion));
    }

    [Test]
    public static void SeveralRegionsAndBadInput()
    {
        var s = K.Brep.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Rect(0, 0, 10, 10), Profiles.Rect(20, 0, 25, 5)), 0, 2);
        Assert.Equal(2, K.Brep.Solids(s).Count);
        Assert.RelNear(250, K.Check(s, "two blocks").Volume, 1e-12);
        Assert.Throws<KernelException>(() => K.Brep.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Rect(0, 0, 1, 1)), 2, 2));
        // (A tapered extrude is in TaperTests.)
    }
}

public static class RevolveTests
{
    private static readonly Axis3d Y = new(Vec3d.Zero, Vec3d.UnitY);

    /// <summary>
    /// A face that is straight one way (a bar's side, a shaft) is meshed from end to end between neighbouring
    /// straight lines, whatever its ends are. A round bar 100 long with a mitre at one end was 11,700 triangles a
    /// side, rows of points all along it as close together as the points round it, where the same bar cut square
    /// is 48: the rod of radius 0.5 round a right-angled corner was 23,424 triangles in all and is 140.
    /// </summary>
    [Test]
    public static void AStraightFaceIsMeshedFromEndToEnd()
    {
        var b = K.Brep;
        Vec2d P(double x, double y) => new(x, y);
        var xz = new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ);
        PlanarProfile Rod(double r) => new(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(P(0, 0), r, 0, false) })));
        Curve3d L(double x0, double y0, double x1, double y1) => new PlanarCurve3d(xz, new LineSeg2d(P(x0, y0), P(x1, y1)));
        var shaft = b.Extrude(Rod(5), 0, 100, 0);
        var drill = b.Transform(b.Extrude(Rod(1.5), 0, 30, 0), Mat4d.Translate(new Vec3d(0, 15, 50)) * Mat4d.Rotate(Vec3d.UnitX, Math.PI / 2));
        var flat = b.Transform(b.Box(Frame3d.XY, 20, 20, 20), Mat4d.Translate(new Vec3d(3.5, -10, 40)));
        foreach (var (what, body, most, mostFine) in new (string, Shape, int, int)[]
        {
            ("a rod of radius 0.5 round a right-angled corner", b.Sweep(Rod(0.5), new Path3d(L(0, 0, 0, 100), L(0, 100, 100, 100)), new SweepOptions()), 200, 400),
            ("a rod of radius 2 round a corner of 150 degrees", b.Sweep(Rod(2), new Path3d(L(0, 0, 0, 100), L(0, 100, 50, 100 - 86.6)), new SweepOptions()), 250, 500),
            ("a rod of radius 2 round two corners", b.Sweep(Rod(2), new Path3d(L(0, 0, 0, 100), L(0, 100, 100, 100), L(100, 100, 100, 0)), new SweepOptions()), 300, 600),
            ("a shaft with a hole drilled across it", b.Boolean(BooleanOp.Subtract, shaft, new[] { drill }), 800, 1600),
            ("a shaft with a flat milled on it", b.Boolean(BooleanOp.Subtract, shaft, new[] { flat }), 250, 500),
        })
        {
            K.Check(body, what);
            double exact = b.MassProperties(body).Volume;
            foreach (var (fineness, options, limit) in new[] { ("default", TessellationOptions.Default, most), ("fine", TessellationOptions.Fine, mostFine) })
            {
                var mesh = b.Tessellate(body, options);
                Assert.True(mesh.TriangleCount <= limit, $"{what}, {fineness} mesh: {mesh.TriangleCount} triangles, more than {limit}");
                Assert.Equal(0, K.OpenEdges(mesh), $"{what}, {fineness} mesh: open edges");
                // (A circle drawn with twenty-four chords holds a hundredth less than the circle.)
                Assert.RelNear(exact, mesh.Volume(), 0.02, $"{what}, {fineness} mesh: volume");
            }
        }
    }

    /// <summary>Pappus: the volume swept is area × the distance its centroid travels; the same for the swept area of the outline.</summary>
    private static void Pappus(Region2d region, double angle, string what, double tol = 1e-10, int? faces = null)
    {
        // Profile on the XY plane, x = distance from the Y axis.
        var s = K.Brep.Revolve(new PlanarProfile(Frame3d.XY, region), Y, angle);
        var mp = K.Check(s, what);
        var (area, c) = Profiles.Measure(region.Normalized());
        Assert.RelNear(Math.Abs(angle) * c.X * area, mp.Volume, tol, what + " volume");
        if (faces is { } n) Assert.Equal(n, K.Brep.FaceCount(s), what + " faces");
    }

    [Test]
    public static void RingsAndSectors()
    {
        var ring = Profiles.Rect(10, 0, 15, 4);
        Pappus(ring, MathX.TwoPi, "ring", faces: 4);
        Pappus(ring, Math.PI / 3, "ring sector", faces: 6);
        Pappus(ring, -2.5, "ring sector, negative angle", faces: 6);
        // Touching the axis: a solid cylinder (3 faces: no face on the axis), and a wedge of it.
        var block = Profiles.Rect(0, 0, 6, 9);
        Pappus(block, MathX.TwoPi, "cylinder", faces: 3);
        Pappus(block, 1.0, "wedge", faces: 5);
        var cyl = K.Brep.Revolve(new PlanarProfile(Frame3d.XY, block), Y, MathX.TwoPi);
        Assert.RelNear(Math.PI * 36 * 9, K.Brep.MassProperties(cyl).Volume, 1e-11);
        K.Box(K.Brep.Bounds(cyl), new Vec3d(-6, 0, -6), new Vec3d(6, 9, 6), 1e-9, "revolved cylinder");
    }

    [Test]
    public static void ConesSpheresAndTori()
    {
        // A triangle with one corner on the axis: two cones (one ends in a tip) and a flat base.
        var tri = new Region2d(new Loop2d(new LineSeg2d(new Vec2d(0, 0), new Vec2d(5, 0)), new LineSeg2d(new Vec2d(5, 0), new Vec2d(2, 6)), new LineSeg2d(new Vec2d(2, 6), new Vec2d(0, 0))));
        Pappus(tri, MathX.TwoPi, "double cone", faces: 3);
        Pappus(tri, 2.0, "double cone sector", faces: 5);

        // A half disc on the axis: a sphere.
        var half = new Region2d(new Loop2d(new ArcSeg2d(new Vec2d(0, 3), 7, -Math.PI / 2, Math.PI), new LineSeg2d(new Vec2d(0, 10), new Vec2d(0, -4))));
        var s = K.Brep.Revolve(new PlanarProfile(Frame3d.XY, half), Y, MathX.TwoPi);
        var mp = K.Check(s, "sphere by revolve");
        Assert.RelNear(4.0 / 3 * Math.PI * 343, mp.Volume, 1e-11);
        Assert.RelNear(4 * Math.PI * 49, mp.SurfaceArea, 1e-11);
        Assert.Equal(1, K.Brep.FaceCount(s));
        Assert.Equal(SurfaceKind.Sphere, K.Brep.Tessellate(s, TessellationOptions.Default).Faces[0].Kind);
        K.Box(K.Brep.Bounds(s), new Vec3d(-7, -4, -7), new Vec3d(7, 10, 7), 1e-9, "sphere by revolve");
        // An orange segment of it.
        s = K.Brep.Revolve(new PlanarProfile(Frame3d.XY, half), Y, 0.75);
        Assert.RelNear(4.0 / 3 * Math.PI * 343 * 0.75 / MathX.TwoPi, K.Check(s, "sphere segment").Volume, 1e-11);
        Assert.Equal(3, K.Brep.FaceCount(s), "sphere segment: the round face and two flat ones");

        // A circle off the axis: a torus, whole and in part; drawn clockwise it is the same torus.
        foreach (var cw in new[] { false, true })
        {
            var disc = new Region2d(new Loop2d(new CircleSeg2d(new Vec2d(12, 1), 3, 0.3, cw)));
            s = K.Brep.Revolve(new PlanarProfile(Frame3d.XY, disc), Y, MathX.TwoPi);
            mp = K.Check(s, "torus by revolve");
            Assert.RelNear(2 * Math.PI * Math.PI * 12 * 9, mp.Volume, 1e-11);
            Assert.RelNear(4 * Math.PI * Math.PI * 36, mp.SurfaceArea, 1e-11);
            Assert.Equal(1, K.Brep.FaceCount(s));
            s = K.Brep.Revolve(new PlanarProfile(Frame3d.XY, disc), Y, 1.2);
            Assert.RelNear(1.2 * 12 * Math.PI * 9, K.Check(s, "torus part").Volume, 1e-11);
        }

        // A quarter-round fillet profile: an arc that is neither on the axis nor a full circle, between lines.
        var bead = new Region2d(new Loop2d(
            new LineSeg2d(new Vec2d(4, 0), new Vec2d(9, 0)), new ArcSeg2d(new Vec2d(9, 3), 3, -Math.PI / 2, Math.PI / 2),
            new LineSeg2d(new Vec2d(12, 3), new Vec2d(12, 5)), new LineSeg2d(new Vec2d(12, 5), new Vec2d(4, 5)), new LineSeg2d(new Vec2d(4, 5), new Vec2d(4, 0))));
        Pappus(bead, MathX.TwoPi, "bead", faces: 5);
        Pappus(bead, -1.1, "bead sector", faces: 7);
    }

    [Test]
    public static void EllipsesSplinesHolesAndOtherPlanes()
    {
        var ell = new Region2d(new Loop2d(new EllipseSeg2d(new Vec2d(14, 2), 5, 2, 0.5)));
        Pappus(ell, MathX.TwoPi, "ellipse ring", 1e-9, faces: 1);
        Pappus(ell, 2.2, "ellipse ring part", 1e-9, faces: 3);

        var curve = SplineSeg2d.Interpolate(new[] { new Vec2d(3, 0), new Vec2d(7, 3), new Vec2d(5, 8), new Vec2d(2, 10) });
        var vase = new Region2d(new Loop2d(new LineSeg2d(new Vec2d(0, 0), new Vec2d(3, 0)), curve, new LineSeg2d(new Vec2d(2, 10), new Vec2d(0, 10)), new LineSeg2d(new Vec2d(0, 10), new Vec2d(0, 0))));
        Pappus(vase, MathX.TwoPi, "vase", 1e-8, faces: 3);
        Pappus(vase, 0.9, "vase part", 1e-8, faces: 5);

        // A frame-shaped profile (a rectangle with a rectangular hole): a hollow ring.
        var hollow = new Region2d(Loop2d.Rectangle(new Vec2d(5, 0), new Vec2d(15, 8)), new List<Loop2d> { Loop2d.Rectangle(new Vec2d(7, 2), new Vec2d(13, 6)) });
        Pappus(hollow, MathX.TwoPi, "hollow ring", faces: 8);
        Pappus(hollow, 1.5, "hollow ring part", faces: 10);

        // A profile on another plane, about an axis that is neither a coordinate axis nor through the origin, on the
        // plane's "other" side: a block 4 × 6 whose near side is 2 from the axis.
        var frame = new Frame3d(new Vec3d(10, 20, 30), new Vec3d(0, 1, 1), new Vec3d(1, 0, 0));
        var axis = new Axis3d(frame.PointAt(3, 9), frame.VectorAt(new Vec2d(1, 0)));
        var profile = new PlanarProfile(frame, Profiles.Rect(0, 3, 6, 7));
        foreach (var angle in new[] { MathX.TwoPi, 1.0, -1.0 })
        {
            var s = K.Brep.Revolve(profile, axis, angle);
            var mp = K.Check(s, $"tilted revolve by {angle}");
            Assert.RelNear(Math.Abs(angle) * 4 * 24, mp.Volume, 1e-11, $"tilted revolve by {angle}");
        }
        Assert.Throws<KernelException>(() => K.Brep.Revolve(new PlanarProfile(Frame3d.XY, Profiles.Rect(-2, 0, 3, 4)), Y, 1));
        Assert.Throws<KernelException>(() => K.Brep.Revolve(new PlanarProfile(Frame3d.XY, Profiles.Rect(1, 0, 3, 4)), new Axis3d(Vec3d.Zero, Vec3d.UnitZ), 1));
    }
}

public static class TransformAndFileTests
{
    [Test]
    public static void AnyMatrixIsExact()
    {
        var (region, area) = Profiles.Slot();
        var plate = K.Brep.Extrude(new PlanarProfile(Frame3d.XY, region), 0, 5);
        var v0 = K.Brep.MassProperties(plate);
        var moves = new (string Name, Mat4d M)[]
        {
            ("move and turn", Mat4d.Translate(3, 4, 5) * Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.7)),
            ("mirror", Mat4d.Mirror(new Vec3d(1, 0, 0), new Vec3d(1, 1, 0).Normalized())),
            ("scale", Mat4d.Scale(2.5)),
            ("unequal scale", Mat4d.Scale(new Vec3d(2, 0.5, 3))),
            ("shear", new Mat4d(1, 0.3, 0, 0, 0, 1, 0, 0, 0.2, 0, 1, 0, 0, 0, 0, 1)),
        };
        foreach (var (name, m) in moves)
        {
            var t = K.Brep.Transform(plate, m);
            var mp = K.Check(t, name);
            double det = Vec3d.Dot(Vec3d.Cross(m.TransformVector(Vec3d.UnitX), m.TransformVector(Vec3d.UnitY)), m.TransformVector(Vec3d.UnitZ));
            Assert.RelNear(v0.Volume * Math.Abs(det), mp.Volume, 1e-11, name);
            K.Near(m.TransformPoint(v0.Centroid), mp.Centroid, 1e-9, name + " centroid");
            // Back again gives the same solid.
            var back = K.Brep.MassProperties(K.Brep.Transform(t, m.Inverse()));
            Assert.RelNear(v0.Volume, back.Volume, 1e-11, name + " and back");
            Assert.RelNear(v0.SurfaceArea, back.SurfaceArea, 1e-11, name + " and back");
        }
        // A sphere scaled unequally is an ellipsoid: 4/3 π a b c, and its box is ±(a, b, c).
        var ellipsoid = K.Brep.Transform(K.Brep.Sphere(Vec3d.Zero, 1), Mat4d.Scale(new Vec3d(30, 20, 10)));
        var e = K.Check(ellipsoid, "ellipsoid");
        Assert.RelNear(4.0 / 3 * Math.PI * 6000, e.Volume, 1e-11);
        K.Box(K.Brep.Bounds(ellipsoid), new Vec3d(-30, -20, -10), new Vec3d(30, 20, 10), 1e-8, "ellipsoid");
        Assert.Throws<KernelException>(() => K.Brep.Transform(plate, Mat4d.Scale(new Vec3d(1, 1, 0))));
    }

    [Test]
    public static void SavedShapesReadBackTheSame()
    {
        var curve = SplineSeg2d.Interpolate(new[] { new Vec2d(3, 0), new Vec2d(7, 3), new Vec2d(5, 8), new Vec2d(2, 10) });
        var vase = new Region2d(new Loop2d(new LineSeg2d(new Vec2d(0, 0), new Vec2d(3, 0)), curve, new LineSeg2d(new Vec2d(2, 10), new Vec2d(0, 10)), new LineSeg2d(new Vec2d(0, 10), new Vec2d(0, 0))));
        var shapes = new (string Name, Shape S)[]
        {
            ("box", K.Brep.Box(Frame3d.XY, 1, 2, 3)), ("cone", K.Brep.Cone(Frame3d.XY, 3, 0, 5)), ("sphere", K.Brep.Sphere(Vec3d.Zero, 2)),
            ("torus", K.Brep.Torus(Frame3d.XY, 5, 1)), ("plate", K.Brep.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Slot().Region), 0, 5)),
            ("vase", K.Brep.Revolve(new PlanarProfile(Frame3d.XY, vase), new Axis3d(Vec3d.Zero, Vec3d.UnitY), 2)),
            ("spline prism", K.Brep.Extrude(new PlanarProfile(Frame3d.XY, vase), 0, 5)),
        };
        foreach (var (name, s) in shapes)
        {
            var data = K.Brep.Serialize(s);
            var back = K.Brep.Deserialize(data);
            K.Check(back, name + " read back");
            Assert.Equal(s.CacheKey, back.CacheKey, name + ": identical after a save and load");
            Assert.Equal(K.Brep.MassProperties(s).Volume, K.Brep.MassProperties(back).Volume, name);
        }
        Assert.NotEqual(shapes[0].S.CacheKey, K.Brep.Box(Frame3d.XY, 1, 2, 3.0000001).CacheKey);
        Assert.Throws<KernelException>(() => K.Brep.Deserialize(new byte[] { 1, 2, 3 }));
        Assert.Throws<KernelException>(() => K.Brep.Deserialize(System.Text.Encoding.UTF8.GetBytes("{\"other\":1}")));
    }

    [Test]
    public static void FaceProfilesComeBackAsSketches()
    {
        // The top face of the plate, as a profile, extruded again gives a plate of the same volume on top of it.
        var (region, area) = Profiles.Slot();
        var plate = K.Brep.Extrude(new PlanarProfile(Frame3d.XY, region), 0, 5);
        var mesh = K.Brep.Tessellate(plate, TessellationOptions.Default);
        int top = Enumerable.Range(0, mesh.Faces.Count).Single(i => mesh.Faces[i].Kind == SurfaceKind.Plane && mesh.Faces[i].Direction.Z > 0.9);
        int bottom = Enumerable.Range(0, mesh.Faces.Count).Single(i => mesh.Faces[i].Kind == SurfaceKind.Plane && mesh.Faces[i].Direction.Z < -0.9);
        foreach (var (face, z) in new[] { (top, 1.0), (bottom, -1.0) })
        {
            var p = K.Brep.FaceProfile(plate, face);
            Assert.Near(z, p.Plane.ZDir.Z, 1e-12, "the profile's plane faces out of the solid");
            Assert.True(p.Regions[0].Outer.IsCounterClockwise, "outer loop counter-clockwise");
            Assert.Equal(1, p.Regions[0].Holes.Count);
            Assert.RelNear(area, Profiles.Measure(p.Regions[0]).Area, 1e-11);
            var again = K.Brep.Extrude(p, 0, 3);
            var mp = K.Check(again, "extruded face profile");
            Assert.RelNear(area * 3, mp.Volume, 1e-11);
            Assert.Near(z > 0 ? 6.5 : -1.5, mp.Centroid.Z, 1e-10);
        }
        Assert.Throws<KernelException>(() => K.Brep.FaceProfile(K.Brep.Sphere(Vec3d.Zero, 1), 0));
    }
}

/// <summary>A set of shapes covering every construction, used by the tests that run over "all kinds of shape".</summary>
internal static class Samples
{
    public static IEnumerable<(string Name, Shape Shape)> All()
    {
        var b = K.Brep;
        var y = new Axis3d(Vec3d.Zero, Vec3d.UnitY);
        var tilted = new Frame3d(new Vec3d(3, -4, 5), new Vec3d(1, 2, 0), new Vec3d(0, 1, 3));
        yield return ("box", b.Box(tilted, 10, 20, 30));
        yield return ("cylinder", b.Cylinder(tilted, 5, 12));
        yield return ("frustum", b.Cone(tilted, 6, 2, 9));
        yield return ("cone, tip up", b.Cone(Frame3d.XY, 4, 0, 9));
        yield return ("cone, tip down", b.Cone(Frame3d.XY, 0, 4, 9));
        yield return ("sphere", b.Sphere(new Vec3d(1, 2, 3), 4));
        yield return ("torus", b.Torus(tilted, 10, 3));
        yield return ("plate", b.Extrude(new PlanarProfile(tilted, Profiles.Slot().Region), 2, 9));
        yield return ("two blocks", b.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Rect(0, 0, 10, 10), Profiles.Rect(20, 0, 25, 5)), 0, 2));
        var top = SplineSeg2d.Interpolate(new[] { new Vec2d(0, 0), new Vec2d(10, 6), new Vec2d(22, 3), new Vec2d(30, 0) });
        var prism = new Region2d(new Loop2d(top, new LineSeg2d(new Vec2d(30, 0), new Vec2d(30, -5)), new LineSeg2d(new Vec2d(30, -5), new Vec2d(0, -5)), new LineSeg2d(new Vec2d(0, -5), new Vec2d(0, 0))));
        yield return ("spline prism", b.Extrude(new PlanarProfile(tilted, prism), -3, 4));
        yield return ("ellipse prism", b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new EllipseSeg2d(new Vec2d(1, 2), 8, 3, 0.4)))), 0, 10));
        var ring = Profiles.Rect(10, 0, 15, 4);
        yield return ("ring", b.Revolve(new PlanarProfile(Frame3d.XY, ring), y, MathX.TwoPi));
        yield return ("ring sector", b.Revolve(new PlanarProfile(Frame3d.XY, ring), y, -2.5));
        yield return ("wedge", b.Revolve(new PlanarProfile(Frame3d.XY, Profiles.Rect(0, 0, 6, 9)), y, 1.0));
        var tri = new Region2d(new Loop2d(new LineSeg2d(new Vec2d(0, 0), new Vec2d(5, 0)), new LineSeg2d(new Vec2d(5, 0), new Vec2d(2, 6)), new LineSeg2d(new Vec2d(2, 6), new Vec2d(0, 0))));
        yield return ("double cone", b.Revolve(new PlanarProfile(Frame3d.XY, tri), y, MathX.TwoPi));
        yield return ("double cone sector", b.Revolve(new PlanarProfile(Frame3d.XY, tri), y, 2.0));
        var half = new Region2d(new Loop2d(new ArcSeg2d(new Vec2d(0, 3), 7, -Math.PI / 2, Math.PI), new LineSeg2d(new Vec2d(0, 10), new Vec2d(0, -4))));
        yield return ("sphere by revolve", b.Revolve(new PlanarProfile(Frame3d.XY, half), y, MathX.TwoPi));
        yield return ("sphere segment", b.Revolve(new PlanarProfile(Frame3d.XY, half), y, 0.75));
        var disc = new Region2d(new Loop2d(new CircleSeg2d(new Vec2d(12, 1), 3, 0.3, true)));
        yield return ("torus by revolve", b.Revolve(new PlanarProfile(Frame3d.XY, disc), y, MathX.TwoPi));
        yield return ("torus part", b.Revolve(new PlanarProfile(Frame3d.XY, disc), y, 1.2));
        var bead = new Region2d(new Loop2d(
            new LineSeg2d(new Vec2d(4, 0), new Vec2d(9, 0)), new ArcSeg2d(new Vec2d(9, 3), 3, -Math.PI / 2, Math.PI / 2),
            new LineSeg2d(new Vec2d(12, 3), new Vec2d(12, 5)), new LineSeg2d(new Vec2d(12, 5), new Vec2d(4, 5)), new LineSeg2d(new Vec2d(4, 5), new Vec2d(4, 0))));
        yield return ("bead sector", b.Revolve(new PlanarProfile(Frame3d.XY, bead), y, -1.1));
        var ell = new Region2d(new Loop2d(new EllipseSeg2d(new Vec2d(14, 2), 5, 2, 0.5)));
        yield return ("ellipse ring", b.Revolve(new PlanarProfile(Frame3d.XY, ell), y, MathX.TwoPi));
        yield return ("ellipse ring part", b.Revolve(new PlanarProfile(Frame3d.XY, ell), y, 2.2));
        var curve = SplineSeg2d.Interpolate(new[] { new Vec2d(3, 0), new Vec2d(7, 3), new Vec2d(5, 8), new Vec2d(2, 10) });
        var vase = new Region2d(new Loop2d(new LineSeg2d(new Vec2d(0, 0), new Vec2d(3, 0)), curve, new LineSeg2d(new Vec2d(2, 10), new Vec2d(0, 10)), new LineSeg2d(new Vec2d(0, 10), new Vec2d(0, 0))));
        yield return ("vase", b.Revolve(new PlanarProfile(Frame3d.XY, vase), y, MathX.TwoPi));
        yield return ("vase part", b.Revolve(new PlanarProfile(tilted, vase), new Axis3d(tilted.Origin, tilted.YDir), 0.9));
        var hollow = new Region2d(Loop2d.Rectangle(new Vec2d(5, 0), new Vec2d(15, 8)), new List<Loop2d> { Loop2d.Rectangle(new Vec2d(7, 2), new Vec2d(13, 6)) });
        yield return ("hollow ring part", b.Revolve(new PlanarProfile(Frame3d.XY, hollow), y, 1.5));
        // Moved, mirrored and scaled copies (similarities keep every surface round).
        var plate = b.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Slot().Region), 0, 5);
        yield return ("plate, mirrored", b.Transform(plate, Mat4d.Mirror(new Vec3d(1, 0, 0), new Vec3d(1, 1, 0).Normalized())));
        yield return ("plate, scaled and turned", b.Transform(plate, Mat4d.Translate(1, 2, 3) * Mat4d.Rotate(Vec3d.UnitX, 0.6) * Mat4d.Scale(2.5)));
        yield return ("torus part, mirrored", b.Transform(b.Revolve(new PlanarProfile(Frame3d.XY, disc), y, 1.2), Mat4d.Mirror(Vec3d.Zero, Vec3d.UnitZ)));
        yield return ("vase part, mirrored and scaled", b.Transform(b.Revolve(new PlanarProfile(Frame3d.XY, vase), y, 0.9), Mat4d.Mirror(Vec3d.Zero, Vec3d.UnitX) * Mat4d.Scale(0.5)));
    }
}

public static class MeshTests
{
    [Test]
    public static void MeshIsClosedAtEveryFineness()
    {
        // From very coarse to very fine: no gaps along any edge, every face has triangles, and the mesh volume closes
        // in on the exact one.
        var settings = new[]
        {
            new TessellationOptions { LinearDeflection = 2, AngularDeflection = 0.8 }, TessellationOptions.Coarse, TessellationOptions.Default, TessellationOptions.Fine,
            new TessellationOptions { LinearDeflection = 0.003, AngularDeflection = 0.08 }, new TessellationOptions { LinearDeflection = 0.01, AngularDeflection = 0.3, Relative = true },
        };
        foreach (var (name, shape) in Samples.All())
        {
            var exact = K.Brep.MassProperties(shape);
            double last = double.MaxValue;
            foreach (var opt in settings)
            {
                var m = K.Brep.Tessellate(shape, opt);
                var what = $"{name} at deflection {opt.LinearDeflection}{(opt.Relative ? " (relative)" : "")}";
                Assert.Equal(0, K.OpenEdges(m), what + ": open edges");
                Assert.Empty(m.Validate(), what);
                for (int f = 0; f < m.Faces.Count; f++) Assert.True(m.TriangleFace.Contains(f), $"{what}: face {f} has no triangles");
                double miss = Math.Abs(m.Volume() - exact.Volume);
                if (!opt.Relative) { Assert.True(miss <= last * 1.05 + 1e-9, $"{what}: volume error {miss} grew from {last}"); last = miss; }
            }
            Assert.True(last <= exact.SurfaceArea * 0.005 + 1e-9, $"{name}: finest mesh volume off by {last}");
        }
    }
}
