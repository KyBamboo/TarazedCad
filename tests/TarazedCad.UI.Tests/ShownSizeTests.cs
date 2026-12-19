using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Viewport;

/// <summary>
/// A shape drawn with the mouse gets the sizes its boxes show (SketchToolController.AsShown): the click's point is moved
/// the hair it takes, never more than half the last place shown.
/// </summary>
public static class ShownSizeTests
{
    private const double Step = 0.01;
    private static bool Even(double size) => Math.Abs(size / Step - Math.Round(size / Step)) < 1e-7;

    [Test]
    public static void AFreeClickGivesTheSizesShown()
    {
        var first = new Vec2d(12.3456789, -7.6543211);
        // The circle of the author's that set this off: drawn by hand 100.99867 across, read 101.
        var onCircle = first + Vec2d.FromAngle(0.7) * (100.99867 / 2);
        var circle = SketchToolController.ShownTarget(SketchTool.Circle, first, onCircle, Step);
        Assert.Near(101, 2 * Vec2d.Distance(first, circle), 1e-9, "the diameter shown");
        Assert.True(Vec2d.Distance(circle, onCircle) <= Step / 2 + 1e-12, "within half the last place of the mouse");
        Assert.Near(0.7, (circle - first).Angle, 1e-12, "in the mouse's direction");

        var rng = new Random(7);
        for (int i = 0; i < 200; i++)
        {
            var cursor = first + new Vec2d((rng.NextDouble() - 0.5) * 300, (rng.NextDouble() - 0.5) * 300);
            var d = cursor - first;

            var line = SketchToolController.ShownTarget(SketchTool.Line, first, cursor, Step);
            Assert.True(Even(Vec2d.Distance(first, line)), "a line's length");
            Assert.Near(d.Angle, (line - first).Angle, 1e-9, "a line's direction stays");

            var corner = SketchToolController.ShownTarget(SketchTool.Rectangle, first, cursor, Step) - first;
            Assert.True(Even(Math.Abs(corner.X)) && Even(Math.Abs(corner.Y)), "a rectangle's sides");
            Assert.True(Math.Sign(corner.X) == Math.Sign(d.X) && Math.Sign(corner.Y) == Math.Sign(d.Y), "in the mouse's quarter");

            var half = SketchToolController.ShownTarget(SketchTool.CenterRectangle, first, cursor, Step) - first;
            Assert.True(Even(2 * Math.Abs(half.X)) && Even(2 * Math.Abs(half.Y)), "a centre rectangle's sides, which are twice the way to its corner");

            var rim = SketchToolController.ShownTarget(SketchTool.Polygon, first, cursor, Step);
            Assert.True(Even(2 * Vec2d.Distance(first, rim)), "a polygon's size across");

            foreach (var (what, placed) in new[] { ("line", line), ("rectangle", first + corner), ("centre rectangle", first + half), ("polygon", rim) })
                Assert.True(Vec2d.Distance(placed, cursor) <= Step * 0.7072, $"{what}: no further from the mouse than half the last place each way");
        }

        // Inches: four places of an inch.
        double inch = 1e-4 * 25.4;
        var inInches = SketchToolController.ShownTarget(SketchTool.Circle, first, first + new Vec2d(31.337, 2.1), inch);
        Assert.True(Math.Abs(2 * Vec2d.Distance(first, inInches) / inch - Math.Round(2 * Vec2d.Distance(first, inInches) / inch)) < 1e-7, "a diameter in whole ten-thousandths of an inch");

        // A size that would round to nothing is left alone, and so are the tools with no size boxes.
        var tiny = first + new Vec2d(0.002, 0);
        Assert.Equal(tiny, SketchToolController.ShownTarget(SketchTool.Line, first, tiny, Step));
        Assert.Equal(onCircle, SketchToolController.ShownTarget(SketchTool.Spline, first, onCircle, Step));
    }
}
