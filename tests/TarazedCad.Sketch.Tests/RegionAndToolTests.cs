using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

public static class RegionAndToolTests
{
    private static Vec2d P(SketchModel m, int id) => m.Point(id).Position;

    [Test]
    public static void CircleInsideRectangleGivesRingAndIsland()
    {
        var m = new SketchModel();
        m.AddRectangle(new Vec2d(0, 0), new Vec2d(40, 30));
        m.AddCircle(new Vec2d(20, 15), 5);
        var regions = m.FindRegions();
        Assert.Equal(2, regions.Count);
        var areas = regions.Select(r => r.Area(1e-4)).OrderBy(a => a).ToList();
        Assert.Near(Math.PI * 25, areas[0], 0.01);
        Assert.Near(1200 - Math.PI * 25, areas[1], 0.01);
        var ring = regions.First(r => r.Holes.Count == 1);
        Assert.True(ring.Outer.IsCounterClockwise && !ring.Holes[0].IsCounterClockwise);
    }

    [Test]
    public static void OverlappingCirclesGiveThreeRegions()
    {
        var m = new SketchModel();
        m.AddCircle(new Vec2d(0, 0), 10);
        m.AddCircle(new Vec2d(12, 0), 10);
        var regions = m.FindRegions();
        Assert.Equal(3, regions.Count);
        var total = regions.Sum(r => r.Area(1e-4));
        // Union area of two circles r=10, d=12.
        double r = 10, d = 12;
        var lens = 2 * r * r * Math.Acos(d / (2 * r)) - d / 2 * Math.Sqrt(4 * r * r - d * d);
        Assert.Near(2 * Math.PI * r * r - lens, total, 0.05);
    }

    [Test]
    public static void CrossingLinesInsideSquareSplitIntoFour()
    {
        var m = new SketchModel();
        m.AddRectangle(new Vec2d(0, 0), new Vec2d(10, 10));
        m.AddLine(new Vec2d(5, -2), new Vec2d(5, 12));   // dangling ends get pruned
        m.AddLine(new Vec2d(0, 5), new Vec2d(10, 5));    // T junctions on the sides
        var regions = m.FindRegions();
        Assert.Equal(4, regions.Count);
        foreach (var reg in regions) Assert.Near(25, reg.Area(), 1e-6);
    }

    [Test]
    public static void ConstructionGeometryIsIgnoredAndOpenChainsHaveNoProfile()
    {
        var m = new SketchModel();
        m.AddLine(new Vec2d(0, 0), new Vec2d(10, 0));
        m.AddLine(new Vec2d(10, 0), new Vec2d(10, 10));
        m.AddCircle(new Vec2d(50, 50), 5, construction: true);
        Assert.Equal(0, m.FindRegions().Count);
    }

    [Test]
    public static void NestedIslandsAlternate()
    {
        var m = new SketchModel();
        m.AddCircle(new Vec2d(0, 0), 30);
        m.AddCircle(new Vec2d(0, 0), 20);
        m.AddCircle(new Vec2d(0, 0), 10);
        var regions = m.FindRegions().OrderBy(r => r.Area()).ToList();
        Assert.Equal(3, regions.Count);
        Assert.Equal(0, regions[0].Holes.Count);
        Assert.Equal(1, regions[1].Holes.Count);
        Assert.Equal(1, regions[2].Holes.Count);
    }

    [Test]
    public static void TrimRemovesMiddleSegment()
    {
        var m = new SketchModel();
        var h = m.AddLine(new Vec2d(0, 0), new Vec2d(30, 0));
        m.AddLine(new Vec2d(10, -5), new Vec2d(10, 5));
        m.AddLine(new Vec2d(20, -5), new Vec2d(20, 5));
        Assert.True(m.Trim(h, new Vec2d(15, 0.1)));
        var lines = m.Curves.Where(c => c.Type == SkCurveType.Line).Select(c => (LineSeg2d)m.ToCurve2d(c)).ToList();
        Assert.Equal(4, lines.Count);
        Assert.False(lines.Any(l => l.PointAt(0.5).ApproxEquals(new Vec2d(15, 0), 1e-6)));
        Assert.True(lines.Any(l => Math.Abs(l.Length - 10) < 1e-9 && l.PointAt(0.5).ApproxEquals(new Vec2d(5, 0), 1e-9)));
        Assert.True(m.Solve().Ok);
    }

    [Test]
    public static void TrimCircleBecomesArc()
    {
        var m = new SketchModel();
        var c = m.AddCircle(new Vec2d(0, 0), 10);
        m.AddLine(new Vec2d(-20, 0), new Vec2d(20, 0));
        Assert.True(m.Trim(c, new Vec2d(0, -10)));
        var arc = m.Curves.Single(x => x.Type == SkCurveType.Arc);
        var g = (ArcSeg2d)m.ToCurve2d(arc);
        Assert.Near(Math.PI, Math.Abs(g.Sweep), 1e-9);
        Assert.True(g.PointAt(0.5).Y > 0, "upper half kept");
        Assert.Equal(1, m.FindRegions().Count);
    }

    [Test]
    public static void ExtendLineToCircle()
    {
        var m = new SketchModel();
        var l = m.AddLine(new Vec2d(0, 0), new Vec2d(5, 0));
        var c = m.AddCircle(new Vec2d(20, 0), 4);
        Assert.True(m.Extend(l, new Vec2d(4.9, 0)));
        var g = (LineSeg2d)m.ToCurve2d(l);
        Assert.True(g.B.ApproxEquals(new Vec2d(16, 0), 1e-9), g.ToString());
        Assert.True(m.Constraints.Any(k => k.Type == SkConstraintType.PointOnCurve && k.Refs[1] == c));
    }

    [Test]
    public static void FilletRectangleCorner()
    {
        var m = new SketchModel();
        var lines = m.AddRectangle(new Vec2d(0, 0), new Vec2d(20, 10));
        var corner = m.Curve(lines[0]).PointIds[1]; // (20, 0)
        var res = m.FilletCorner(corner, 3);
        Assert.Equal(2, res.Count);
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        var arc = (ArcSeg2d)m.ToCurve2d(res[0]);
        Assert.Near(3, arc.Radius, 1e-9);
        Assert.True(arc.Center.ApproxEquals(new Vec2d(17, 3), 1e-7), arc.Center.ToString());
        var regions = m.FindRegions();
        Assert.Equal(1, regions.Count);
        Assert.Near(200 - (9 - Math.PI * 9 / 4), regions[0].Area(1e-5), 1e-3);
    }

    [Test]
    public static void OffsetClosedRectangleOutward()
    {
        var m = new SketchModel();
        var lines = m.AddRectangle(new Vec2d(0, 0), new Vec2d(20, 10));
        var off = m.Offset(lines, 2);
        Assert.Equal(4, off.Count);
        var regions = m.FindRegions();
        Assert.Equal(2, regions.Count);
        Assert.Near(24 * 14 - 200, regions.Single(r => r.Holes.Count == 1).Area(), 1e-6);
        Assert.True(m.Solve().Ok);
    }

    [Test]
    public static void MirrorCreatesSymmetricCopy()
    {
        var m = new SketchModel();
        var axis = m.AddLine(new Vec2d(0, -10), new Vec2d(0, 10), true);
        m.AddConstraint(SkConstraintType.Fix, axis);
        var l = m.AddLine(new Vec2d(2, 0), new Vec2d(8, 5));
        var c = m.AddCircle(new Vec2d(5, -5), 2);
        var copies = m.Mirror(new[] { l, c }, axis);
        Assert.Equal(2, copies.Count);
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        var ml = (LineSeg2d)m.ToCurve2d(copies[0]);
        Assert.True(ml.A.ApproxEquals(new Vec2d(-2, 0), 1e-9) && ml.B.ApproxEquals(new Vec2d(-8, 5), 1e-9));
        var mc = (CircleSeg2d)m.ToCurve2d(copies[1]);
        Assert.True(mc.Center.ApproxEquals(new Vec2d(-5, -5), 1e-9));
        // Moving the original drags the copy through the symmetric constraints.
        var dr = m.Drag(m.Curve(l).PointIds[1], new Vec2d(8, 5), new Vec2d(9, 6));
        Assert.True(dr.Ok, dr.ToString());
        var ml2 = (LineSeg2d)m.ToCurve2d(copies[0]);
        var ol = (LineSeg2d)m.ToCurve2d(l);
        Assert.True(ml2.B.ApproxEquals(new Vec2d(-ol.B.X, ol.B.Y), 1e-6), $"{ml2.B} vs {ol.B}");
    }

    [Test]
    public static void PatternsCopyGeometry()
    {
        var m = new SketchModel();
        var c = m.AddCircle(new Vec2d(10, 0), 1);
        var circ = m.CircularPattern(new[] { c }, Vec2d.Zero, 6, MathX.TwoPi);
        Assert.Equal(5, circ.Count);
        var centres = m.Curves.Where(x => x.Type == SkCurveType.Circle).Select(x => P(m, x.PointIds[0])).ToList();
        Assert.True(centres.Any(p => p.ApproxEquals(Vec2d.FromAngle(Math.PI / 3, 10), 1e-9)));
        var m2 = new SketchModel();
        var sq = m2.AddRectangle(new Vec2d(0, 0), new Vec2d(2, 2));
        var rect = m2.RectangularPattern(sq, Vec2d.UnitX, 3, 5, Vec2d.UnitY, 2, 4);
        Assert.Equal(4 * 5, rect.Count);
        Assert.Equal(6, m2.FindRegions().Count);
    }

    [Test]
    public static void BreakSplitsLine()
    {
        var m = new SketchModel();
        var h = m.AddLine(new Vec2d(0, 0), new Vec2d(30, 0));
        m.AddLine(new Vec2d(10, -5), new Vec2d(10, 5));
        var pieces = m.Break(h, new Vec2d(20, 0));
        Assert.Equal(2, pieces.Count);
        Assert.True(m.Solve().Ok);
    }

    [Test]
    public static void ReferenceCurvesAreFixedAndFormProfiles()
    {
        var m = new SketchModel();
        var ids = m.AddReferenceCurves(new Curve2d[]
        {
            new LineSeg2d(new Vec2d(0, 0), new Vec2d(10, 0)), new LineSeg2d(new Vec2d(10, 0), new Vec2d(10, 10)),
            new LineSeg2d(new Vec2d(10, 10), new Vec2d(0, 10)), new LineSeg2d(new Vec2d(0, 10), new Vec2d(0, 0)),
        });
        Assert.Equal(4, ids.Count);
        Assert.Equal(4, m.Points.Count);
        var r = m.Solve();
        Assert.Equal(SolveStatus.Solved, r.Status, r.ToString());
        Assert.Equal(1, m.FindRegions().Count);
    }

    [Test]
    public static void HitTestPrefersPoints()
    {
        var m = new SketchModel();
        var l = m.AddLine(new Vec2d(0, 0), new Vec2d(10, 0));
        var h = m.HitTest(new Vec2d(0.05, 0.02), 0.2);
        Assert.Equal(HitKind.Point, h.Kind);
        var h2 = m.HitTest(new Vec2d(5, 0.1), 0.2);
        Assert.Equal(HitKind.Curve, h2.Kind);
        Assert.Equal(l, h2.Id);
        var inBox = m.EntitiesInBox(new Box2d(new Vec2d(-1, -1), new Vec2d(11, 1)), false).ToList();
        Assert.True(inBox.Contains(l));
        Assert.Empty(m.EntitiesInBox(new Box2d(new Vec2d(-1, -1), new Vec2d(5, 1)), false));
        Assert.True(m.EntitiesInBox(new Box2d(new Vec2d(-1, -1), new Vec2d(5, 1)), true).Contains(l));
        Assert.NotNull(m.SnapPoint(new Vec2d(10.05, 0), 0.1, out var sid));
        Assert.Equal(m.Curve(l).PointIds[1], sid);
    }
}
