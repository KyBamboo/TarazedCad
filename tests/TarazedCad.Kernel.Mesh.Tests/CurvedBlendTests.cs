using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Fillets and chamfers on circular, arc and polyline edges and on tangent chains (mesh kernel).</summary>
public static class CurvedBlendTests
{
    /// <summary>Index of the circle/arc/polyline edge whose points all lie at height z (and optionally radius r about the Z axis).</summary>
    public static int CircleEdgeAt(Shape s, double z, double? r = null, Vec2d? axis = null)
    {
        var m = T.Mesh(s);
        var c = axis ?? Vec2d.Zero;
        for (int e = 0; e < m.Edges.Count; e++)
        {
            var ed = m.Edges[e];
            if (ed.Kind == CurveKind.Line) continue;
            if (!ed.Points.All(p => Math.Abs(p.Z - z) < 1e-6)) continue;
            if (r is { } rr && !ed.Points.All(p => Math.Abs(new Vec2d(p.X - c.X, p.Y - c.Y).Length - rr) < 1e-6)) continue;
            return e;
        }
        return -1;
    }

    /// <summary>Edges whose points all lie at height z (the rim of a face at that height).</summary>
    static List<int> EdgesAt(Shape s, double z)
    {
        var m = T.Mesh(s);
        return Enumerable.Range(0, m.Edges.Count).Where(e => m.Edges[e].Points.All(p => Math.Abs(p.Z - z) < 1e-6)).ToList();
    }

    /// <summary>Area of the corner region a fillet of radius r removes (or adds) between two perpendicular faces.</summary>
    static double Spandrel(double r) => (1 - Math.PI / 4) * r * r;

    /// <summary>Distance of that region's centroid from the edge, measured along either face.</summary>
    static double SpandrelOffset(double r) => r - r / (6 * (1 - Math.PI / 4));

    static Loop2d RoundedRect(double w, double h, double rc) => new(
        new LineSeg2d(new Vec2d(rc, 0), new Vec2d(w - rc, 0)),
        new ArcSeg2d(new Vec2d(w - rc, rc), rc, -Math.PI / 2, Math.PI / 2),
        new LineSeg2d(new Vec2d(w, rc), new Vec2d(w, h - rc)),
        new ArcSeg2d(new Vec2d(w - rc, h - rc), rc, 0, Math.PI / 2),
        new LineSeg2d(new Vec2d(w - rc, h), new Vec2d(rc, h)),
        new ArcSeg2d(new Vec2d(rc, h - rc), rc, Math.PI / 2, Math.PI / 2),
        new LineSeg2d(new Vec2d(0, h - rc), new Vec2d(0, rc)),
        new ArcSeg2d(new Vec2d(rc, rc), rc, Math.PI, Math.PI / 2));

    [Test]
    public static void FilletTopEdgeOfCylinderIsATorus()
    {
        var cyl = T.K.Cylinder(Frame3d.XY, 5, 10);
        int circle = CircleEdgeAt(cyl, 10);
        Assert.True(circle >= 0);
        double r = 1;
        var res = T.K.Fillet(cyl, new[] { circle }, r);
        T.Valid(res);
        // Pappus: the corner region revolved about the axis at its centroid's distance.
        double expected = Spandrel(r) * 2 * Math.PI * (5 - SpandrelOffset(r));
        Assert.RelNear(expected, T.Vol(cyl) - T.Vol(res), 0.02);
        var m = T.Mesh(res);
        Assert.Empty(m.Validate());
        var tori = m.Faces.Where(f => f.Kind == SurfaceKind.Torus).ToList();
        Assert.Equal(1, tori.Count);
        Assert.Equal(4, m.Faces.Count);
        var bb = T.K.Bounds(res);
        Assert.Near(10, bb.Max.Z, 1e-9);
        Assert.Near(5, bb.Max.X, 1e-6);
    }

    [Test]
    public static void ChamferTopEdgeOfCylinderIsACone()
    {
        var cyl = T.K.Cylinder(Frame3d.XY, 5, 10);
        int circle = CircleEdgeAt(cyl, 10);
        var res = T.K.Chamfer(cyl, new[] { circle }, 1);
        T.Valid(res);
        double expected = 0.5 * 2 * Math.PI * (5 - 1.0 / 3);
        Assert.RelNear(expected, T.Vol(cyl) - T.Vol(res), 0.02);
        var m = T.Mesh(res);
        Assert.Equal(1, m.Faces.Count(f => f.Kind == SurfaceKind.Cone));
        // two-distance chamfer on a circular edge
        var res2 = T.K.Chamfer(cyl, new[] { circle }, 1, 2);
        T.Valid(res2);
        double removed2 = T.Vol(cyl) - T.Vol(res2);
        Assert.True(removed2 > 2 * Math.PI * 3 * 1.0 * 0.8 && removed2 < 2 * Math.PI * 5 * 1.0 * 1.2, $"removed {removed2}");
    }

    [Test]
    public static void FilletAndChamferTheRimOfAHole()
    {
        var plate = T.K.Box(new Frame3d(new Vec3d(-10, -10, 0), Vec3d.UnitX, Vec3d.UnitY), 20, 20, 10);
        var hole = T.K.Cylinder(new Frame3d(new Vec3d(0, 0, -1), Vec3d.UnitX, Vec3d.UnitY), 4, 12);
        var holed = T.K.Boolean(BooleanOp.Subtract, plate, new[] { hole });
        T.Valid(holed);
        int rim = CircleEdgeAt(holed, 10, 4);
        Assert.True(rim >= 0, "hole rim not found");
        double r = 1;
        var res = T.K.Fillet(holed, new[] { rim }, r);
        T.Valid(res);
        // the corner region is outside the hole wall: its centroid sits at 4 + offset from the axis
        double expected = Spandrel(r) * 2 * Math.PI * (4 + SpandrelOffset(r));
        Assert.RelNear(expected, T.Vol(holed) - T.Vol(res), 0.02);
        Assert.Equal(1, T.Mesh(res).Faces.Count(f => f.Kind == SurfaceKind.Torus));
        // bottom rim, chamfered
        int bottom = CircleEdgeAt(holed, 0, 4);
        var c = T.K.Chamfer(holed, new[] { bottom }, 1.5);
        T.Valid(c);
        Assert.RelNear(0.5 * 1.5 * 1.5 * 2 * Math.PI * (4 + 0.5), T.Vol(holed) - T.Vol(c), 0.02);
    }

    [Test]
    public static void ConcaveFilletAtTheBaseOfABoss()
    {
        var plate = T.K.Box(new Frame3d(new Vec3d(-15, -15, 0), Vec3d.UnitX, Vec3d.UnitY), 30, 30, 5);
        var boss = T.K.Cylinder(new Frame3d(new Vec3d(0, 0, 5), Vec3d.UnitX, Vec3d.UnitY), 5, 10);
        var part = T.K.Boolean(BooleanOp.Union, plate, new[] { boss });
        T.Valid(part);
        int baseEdge = CircleEdgeAt(part, 5, 5);
        Assert.True(baseEdge >= 0, "boss base edge not found");
        double r = 2;
        var res = T.K.Fillet(part, new[] { baseEdge }, r);
        T.Valid(res);
        double expected = Spandrel(r) * 2 * Math.PI * (5 + SpandrelOffset(r));
        Assert.RelNear(expected, T.Vol(res) - T.Vol(part), 0.02);
        Assert.Equal(1, T.Mesh(res).Faces.Count(f => f.Kind == SurfaceKind.Torus));
        // and the boss's top edge in the same call
        int top = CircleEdgeAt(part, 15, 5);
        var both = T.K.Fillet(part, new[] { baseEdge, top }, 1);
        T.Valid(both);
        Assert.Equal(2, T.Mesh(both).Faces.Count(f => f.Kind == SurfaceKind.Torus));
    }

    [Test]
    public static void TangentChainIsRoundedAsOnePath()
    {
        // rounded rectangle 20 x 10 with corner radius 3, 5 high: the top rim is 4 lines and 4 arcs, all tangent
        var body = T.K.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(RoundedRect(20, 10, 3))), 0, 5);
        T.Valid(body);
        var rim = EdgesAt(body, 5);
        Assert.Equal(8, rim.Count);
        double r = 1;
        var res = T.K.Fillet(body, rim, r);
        T.Valid(res);
        // Pappus along the rim: straight parts keep their length, the corner arcs shrink to radius 3 - offset.
        double centroidPath = 2 * (20 - 6) + 2 * (10 - 6) + 2 * Math.PI * (3 - SpandrelOffset(r));
        Assert.RelNear(Spandrel(r) * centroidPath, T.Vol(body) - T.Vol(res), 0.02);
        var bb = T.K.Bounds(res);
        Assert.Near(5, bb.Max.Z, 1e-9);
        // one smooth band: no step anywhere along the top
        var m = T.Mesh(res);
        Assert.Empty(m.Validate());
        // chamfer of the bottom rim as well
        var c = T.K.Chamfer(res, EdgesAt(res, 0), 0.5);
        T.Valid(c);
    }

    [Test]
    public static void SharpCornersBetweenCurvedEdges()
    {
        // half disc: an arc and a straight edge meeting at sharp corners
        var d = new Loop2d(new ArcSeg2d(Vec2d.Zero, 5, 0, Math.PI), new LineSeg2d(new Vec2d(-5, 0), new Vec2d(5, 0)));
        var body = T.K.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(d)), 0, 4);
        T.Valid(body);
        var rim = EdgesAt(body, 4);
        Assert.Equal(2, rim.Count);
        var res = T.K.Fillet(body, rim, 0.8);
        T.Valid(res);
        double removed = T.Vol(body) - T.Vol(res);
        double arcPart = Spandrel(0.8) * Math.PI * (5 - SpandrelOffset(0.8));
        double linePart = Spandrel(0.8) * 10;
        Assert.True(removed > 0.9 * (arcPart + linePart) && removed < 1.1 * (arcPart + linePart), $"removed {removed}, about {arcPart + linePart} expected");
    }

    [Test]
    public static void SplineEdgesAreRounded()
    {
        // an extruded closed spline-ish polygon (many short straight segments, smooth turning) is a free-form wall
        var pts = Enumerable.Range(0, 72).Select(i =>
        {
            double a = 2 * Math.PI * i / 72;
            double rr = 8 + 1.5 * Math.Cos(3 * a);
            return new Vec2d(rr * Math.Cos(a), rr * Math.Sin(a));
        }).ToList();
        var loop = new Loop2d(Enumerable.Range(0, pts.Count).Select(i => (Curve2d)new LineSeg2d(pts[i], pts[(i + 1) % pts.Count])).ToList());
        var body = T.K.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(loop)), 0, 6);
        T.Valid(body);
        var rim = EdgesAt(body, 6);
        Assert.True(rim.Count >= 1);
        var res = T.K.Fillet(body, rim, 1);
        T.Valid(res);
        double perimeter = Enumerable.Range(0, pts.Count).Sum(i => (pts[(i + 1) % pts.Count] - pts[i]).Length);
        double removed = T.Vol(body) - T.Vol(res);
        double approx = Spandrel(1) * perimeter;
        Assert.True(removed > 0.85 * approx && removed < 1.05 * approx, $"removed {removed}, about {approx} expected");
    }

    [Test]
    public static void ConcaveChainAtTheBottomOfAPocket()
    {
        var block = T.K.Box(Frame3d.XY, 30, 20, 10);
        var pocketTool = T.K.Extrude(new PlanarProfile(new Frame3d(new Vec3d(5, 5, 4), Vec3d.UnitX, Vec3d.UnitY), new Region2d(RoundedRect(20, 10, 3))), 0, 7);
        var part = T.K.Boolean(BooleanOp.Subtract, block, new[] { pocketTool });
        T.Valid(part);
        var floorRim = EdgesAt(part, 4);
        Assert.Equal(8, floorRim.Count);
        double r = 1;
        var res = T.K.Fillet(part, floorRim, r);
        T.Valid(res);
        // concave: material is added along the floor rim; the centroid path runs outside the pocket wall... inside it
        double centroidPath = 2 * (20 - 6) + 2 * (10 - 6) + 2 * Math.PI * (3 - SpandrelOffset(r));
        Assert.RelNear(Spandrel(r) * centroidPath, T.Vol(res) - T.Vol(part), 0.02);
        // and the convex rim at the top of the pocket
        var topRim = EdgesAt(part, 10).Where(e => T.Mesh(part).Edges[e].Points.All(p => p.X > 4.9 && p.X < 25.1 && p.Y > 4.9 && p.Y < 15.1)).ToList();
        Assert.Equal(8, topRim.Count);
        var res2 = T.K.Chamfer(part, topRim, 0.5);
        T.Valid(res2);
    }

    [Test]
    public static void TaperedAndCurvedNeighbours()
    {
        // top edge of a tapered boss: plane meets cone
        var cone = T.K.Cone(Frame3d.XY, 6, 4, 8);
        int top = CircleEdgeAt(cone, 8);
        Assert.True(top >= 0);
        var r1 = T.K.Fillet(cone, new[] { top }, 1);
        T.Valid(r1);
        Assert.True(T.Vol(cone) - T.Vol(r1) > 0.1 && T.Vol(cone) - T.Vol(r1) < 5, $"removed {T.Vol(cone) - T.Vol(r1)}");
        // a cylinder crossing another cylinder: the edge between them is a saddle curve between two curved faces
        var main = T.K.Cylinder(new Frame3d(new Vec3d(-15, 0, 0), Vec3d.UnitY, Vec3d.UnitZ), 6, 30); // along +X
        var branch = T.K.Cylinder(Frame3d.XY, 3, 12);                                               // along +Z
        var tee = T.K.Boolean(BooleanOp.Union, main, new[] { branch });
        T.Valid(tee);
        var m = T.Mesh(tee);
        int saddle = Enumerable.Range(0, m.Edges.Count).First(e =>
            m.Faces[m.Edges[e].FaceA].Kind == SurfaceKind.Cylinder && m.Faces[m.Edges[e].FaceB].Kind == SurfaceKind.Cylinder);
        var r2 = T.K.Fillet(tee, new[] { saddle }, 1);
        T.Valid(r2);
        Assert.True(T.Vol(r2) > T.Vol(tee), "a concave fillet adds material");
        // a plane cutting a sphere
        var ball = T.K.Sphere(Vec3d.Zero, 5);
        var cap = T.K.Boolean(BooleanOp.Subtract, ball, new[] { T.K.Box(new Frame3d(new Vec3d(-6, -6, 2), Vec3d.UnitX, Vec3d.UnitY), 12, 12, 6) });
        T.Valid(cap);
        int rim = CircleEdgeAt(cap, 2);
        Assert.True(rim >= 0);
        var r3 = T.K.Fillet(cap, new[] { rim }, 0.8);
        T.Valid(r3);
    }
}
