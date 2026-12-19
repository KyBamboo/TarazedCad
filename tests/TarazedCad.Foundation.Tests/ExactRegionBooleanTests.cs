using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Exact 2D region booleans (lines and arcs stay exact), as used by drawing section cuts.</summary>
public static class ExactRegionBooleanTests
{
    private static Region2d Rect(double x0, double y0, double x1, double y1) => new Region2d(Loop2d.Rectangle(new Vec2d(x0, y0), new Vec2d(x1, y1))).Normalized();
    private static Region2d Disc(double cx, double cy, double r) => new(Loop2d.Circle(new Vec2d(cx, cy), r));

    [Test]
    public static void PiecesSharingEdgesMergeIntoOneOutline()
    {
        // A plate, a narrow strip and a tab side by side, plus a T-junction (the strip is shorter than the plate).
        var parts = new[] { Rect(0, 0, 40, 30), Rect(40, 5, 43.5, 25), Rect(43.5, 5, 60, 25) };
        var u = ExactRegionBoolean.Union(parts);
        Assert.Equal(1, u.Count);
        Assert.Empty(u[0].Holes);
        Assert.Near(40 * 30 + 3.5 * 20 + 16.5 * 20, ExactRegionBoolean.Area(u[0]), 1e-9);
        // Collinear pieces are merged: 4 base sides + 2 steps x 2 + tip = 8 lines.
        Assert.Equal(8, u[0].Outer.Segments.Count, string.Join(" ", u[0].Outer.Segments));
        Assert.True(u[0].Outer.Segments.All(s => s is LineSeg2d));
    }

    [Test]
    public static void DifferenceKeepsArcsExact()
    {
        // Plate with a hole, a notch from the edge and a round corner relief straddling the boundary.
        var plate = Rect(0, 0, 100, 50);
        var cuts = new[] { Disc(30, 25, 5), Rect(60, -1, 70, 10), Disc(100, 50, 4) };
        var d = ExactRegionBoolean.Difference(new[] { plate }, cuts);
        Assert.Equal(1, d.Count);
        Assert.Equal(1, d[0].Holes.Count);
        var expected = 100 * 50 - Math.PI * 25 - 10 * 10 - Math.PI * 16 / 4;
        Assert.Near(expected, ExactRegionBoolean.Area(d[0]), 1e-9);
        var hole = d[0].Holes[0].Segments;
        Assert.True(hole.Count == 1 && hole[0] is CircleSeg2d c && Math.Abs(c.Radius - 5) < 1e-12, string.Join(" ", hole));
        var arcs = d[0].Outer.Segments.OfType<ArcSeg2d>().ToList();
        Assert.Equal(1, arcs.Count);
        Assert.Near(4, arcs[0].Radius, 1e-12);
        Assert.Near(Math.PI / 2, Math.Abs(arcs[0].Sweep), 1e-9);
    }

    [Test]
    public static void IntersectionAndOverlapDetection()
    {
        var a = Rect(0, 0, 10, 10); var b = Rect(5, 5, 15, 15);
        var i = ExactRegionBoolean.Intersection(new[] { a }, new[] { b });
        Assert.Near(25, ExactRegionBoolean.Area(i), 1e-9);
        var u = ExactRegionBoolean.Union(new[] { a, b });
        Assert.Near(175, ExactRegionBoolean.Area(u), 1e-9);
        // Touching only: no overlap.
        Assert.Near(0, ExactRegionBoolean.Area(ExactRegionBoolean.Intersection(new[] { a }, new[] { Rect(10, 0, 20, 10) })), 1e-12);
        // Disc crossing a square edge.
        var lens = ExactRegionBoolean.Intersection(new[] { Rect(0, 0, 10, 10) }, new[] { Disc(10, 5, 3) });
        Assert.Near(Math.PI * 9 / 2, ExactRegionBoolean.Area(lens), 1e-9);
    }

    [Test]
    public static void SquaresTouchingAtACornerStaySeparate()
    {
        var u = ExactRegionBoolean.Union(new[] { Rect(0, 0, 1, 1), Rect(1, 1, 2, 2) });
        Assert.Equal(2, u.Count);
        Assert.True(u.All(r => r.Outer.Segments.Count == 4));
    }

    [Test]
    public static void ClipLineToRegion()
    {
        var r = ExactRegionBoolean.Difference(new[] { Rect(0, 0, 100, 20) }, new[] { Disc(50, 10, 5) });
        var parts = ExactRegionBoolean.ClipLine(r, new Vec2d(-10, 10), new Vec2d(110, 10));
        Assert.Equal(2, parts.Count);
        Assert.True(parts[0].A.ApproxEquals(new Vec2d(0, 10), 1e-9) && parts[0].B.ApproxEquals(new Vec2d(45, 10), 1e-9), parts[0].ToString());
        Assert.True(parts[1].A.ApproxEquals(new Vec2d(55, 10), 1e-9) && parts[1].B.ApproxEquals(new Vec2d(100, 10), 1e-9), parts[1].ToString());
    }

    [Test]
    public static void RotatedPiecesWithFloatingNoiseStillMerge()
    {
        // Pieces placed by rotations share edges only up to round-off.
        var rot = MathX.Rad(33);
        Region2d Map(Region2d r) => r.Transformed(p => p.Rotate(rot) + new Vec2d(12.345, -6.789));
        var parts = new[] { Map(Rect(0, 0, 40, 30)), Map(Rect(40, 0, 42.7, 30)), Map(Rect(42.7, 0, 60, 30)) };
        var u = ExactRegionBoolean.Union(parts);
        Assert.Equal(1, u.Count);
        Assert.Equal(4, u[0].Outer.Segments.Count, string.Join(" ", u[0].Outer.Segments));
        Assert.Near(60 * 30, ExactRegionBoolean.Area(u[0]), 1e-8);
    }
}
