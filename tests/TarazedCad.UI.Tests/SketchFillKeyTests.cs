using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Viewport;

/// <summary>The sketch overlay's cache key for a region's fill triangles.</summary>
public static class SketchFillKeyTests
{
    private static Region2d Plate(Vec2d hole, double holeRadius = 2) =>
        new(new Loop2d(new LineSeg2d(new(0, 0), new(20, 0)), new LineSeg2d(new(20, 0), new(20, 10)), new LineSeg2d(new(20, 10), new(0, 10)), new LineSeg2d(new(0, 10), new(0, 0))),
            new List<Loop2d> { new(new CircleSeg2d(hole, holeRadius)) });

    [Test]
    public static void AnyMoveOfAnyLoopChangesTheKey()
    {
        var k = SketchOverlay.RegionHash(Plate(new(5, 5)));
        Assert.Equal(k, SketchOverlay.RegionHash(Plate(new(5, 5))), "same region, same key");
        Assert.NotEqual(k, SketchOverlay.RegionHash(Plate(new(5, 6))), "hole moved in Y only");
        Assert.NotEqual(k, SketchOverlay.RegionHash(Plate(new(6, 5))), "hole moved in X");
        Assert.NotEqual(k, SketchOverlay.RegionHash(Plate(new(5, 5), 3)), "hole radius");
        // An outer corner moved in Y only, and an arc whose ends stay put but whose bulge changes.
        var a = new Region2d(new Loop2d(new LineSeg2d(new(0, 0), new(10, 0)), new LineSeg2d(new(10, 0), new(10, 10)), new ArcSeg2d(new(5, 10), 5, 0, Math.PI), new LineSeg2d(new(0, 10), new(0, 0))));
        var b = new Region2d(new Loop2d(new LineSeg2d(new(0, 0), new(10, 0)), new LineSeg2d(new(10, 0), new(10, 12)), new ArcSeg2d(new(5, 10), 5, 0, Math.PI), new LineSeg2d(new(0, 10), new(0, 0))));
        Assert.NotEqual(SketchOverlay.RegionHash(a), SketchOverlay.RegionHash(b), "outer point moved in Y");
        var r = Math.Sqrt(50);
        var c = new Region2d(new Loop2d(new LineSeg2d(new(0, 0), new(10, 0)), new LineSeg2d(new(10, 0), new(10, 10)), new ArcSeg2d(new(5, 5), r, Math.PI / 4, Math.PI / 2), new LineSeg2d(new(0, 10), new(0, 0))));
        Assert.NotEqual(SketchOverlay.RegionHash(a), SketchOverlay.RegionHash(c), "same arc ends, other bulge");
    }
}
