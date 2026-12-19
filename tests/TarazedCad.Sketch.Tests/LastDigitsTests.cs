using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

/// <summary>
/// A solved sketch is solved to the last digits a double holds, and its profiles agree about where their corners
/// are. Bodies are made from these numbers. A sketch solved only to its tolerance (1e-7 mm on a 100 mm sketch) gave
/// "horizontal" lines a ten-millionth of a millimetre out of level and corners "on" a circle that far off it; the
/// kernels then had faces a thousand-millionth of a turn off square, and rounds, joins and shells failed on that
/// (the designs "3 Shell" and "Still messed up").
/// </summary>
public static class LastDigitsTests
{
    private static Vec2d P(SketchModel m, int id) => m.Point(id).Position;

    /// <summary>
    /// The sketch of the design "Still messed up": a circle and a rectangle drawn where the mouse was, the
    /// rectangle's two far corners then put on the circle. Returns the circle and the rectangle's four lines.
    /// </summary>
    private static (SketchModel Model, int Circle, List<int> Lines) PostAndBlock(int seed)
    {
        var random = new Random(seed);
        double U(double a, double b) => a + (b - a) * random.NextDouble();
        var m = new SketchModel();
        double r = U(15, 40), cx = U(-2, 2), cy = U(-2, 2), half = U(0.3, 0.75) * r;
        int circle = m.AddCircle(new Vec2d(cx, cy), r);
        var lines = m.AddRectangle(new Vec2d(cx - r - U(10, 45), cy - half + U(-1, 1)), new Vec2d(cx - U(0.5, 0.8) * r, cy + half + U(-1, 1)));
        var corners = lines.SelectMany(l => m.Curve(l).PointIds).Distinct().OrderByDescending(id => m.Point(id).X).Take(2).ToList();
        foreach (int corner in corners) m.AddConstraint(SkConstraintType.Coincident, corner, circle);
        Assert.True(m.Solve().Ok, "the sketch solves");
        return (m, circle, lines);
    }

    [Test]
    public static void ASolvedSketchMeetsItsConstraintsToTheLastDigits()
    {
        for (int seed = 1; seed <= 40; seed++)
        {
            var (m, circle, lines) = PostAndBlock(seed);
            var c = m.Curve(circle);
            var centre = P(m, c.PointIds[0]);
            double size = 2 * c.Radius + 60, last = 1e-13 * size;
            // The rectangle's sides are level and upright: each line's two ends agree in y or in x.
            foreach (int id in lines)
            {
                Vec2d a = P(m, m.Curve(id).PointIds[0]), b = P(m, m.Curve(id).PointIds[1]);
                Assert.True(Math.Min(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)) <= last, $"draw {seed}: a side is out of true by {Math.Min(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)):G3}");
            }
            // The two far corners are on the circle.
            foreach (int corner in lines.SelectMany(l => m.Curve(l).PointIds).Distinct().OrderByDescending(id => m.Point(id).X).Take(2))
                Assert.Near(c.Radius, Vec2d.Distance(P(m, corner), centre), last, $"draw {seed}: a corner put on the circle");
        }
    }

    /// <summary>
    /// Solving again what is solved moves nothing that can be seen: polishing is a correction of the last digits and
    /// never a step to another sketch that also fits. (A circle set against two sides of a rectangle is where the
    /// equations come nearest to depending on each other.)
    /// </summary>
    [Test]
    public static void SolvingASolvedSketchAgainLeavesItWhereItIs()
    {
        for (int seed = 1; seed <= 20; seed++)
        {
            var random = new Random(seed);
            double U(double a, double b) => a + (b - a) * random.NextDouble();
            var m = new SketchModel();
            double w = U(30, 80), d = U(25, 60), x0 = U(-5, 5), y0 = U(-5, 5), r = U(4, 0.3 * Math.Min(w, d));
            var lines = m.AddRectangle(new Vec2d(x0, y0), new Vec2d(x0 + w, y0 + d));
            int circle = m.AddCircle(new Vec2d(x0 + r + U(0.5, 3), y0 + r + U(0.5, 3)), r);
            double MidY(int l) => 0.5 * (P(m, m.Curve(l).PointIds[0]).Y + P(m, m.Curve(l).PointIds[1]).Y);
            double MidX(int l) => 0.5 * (P(m, m.Curve(l).PointIds[0]).X + P(m, m.Curve(l).PointIds[1]).X);
            m.AddConstraint(SkConstraintType.Tangent, lines.OrderBy(MidY).First(), circle);
            m.AddConstraint(SkConstraintType.Tangent, lines.OrderBy(MidX).First(), circle);
            Assert.True(m.Solve().Ok, "the sketch solves");
            var before = m.Points.Select(p => p.Position).ToList();
            double radius = m.Curve(circle).Radius;
            for (int again = 0; again < 3; again++) Assert.True(m.Solve().Ok);
            for (int i = 0; i < before.Count; i++) Assert.True(Vec2d.Distance(before[i], m.Points[i].Position) <= 1e-9, $"draw {seed}: a point moved {Vec2d.Distance(before[i], m.Points[i].Position):G3} on solving again");
            Assert.Near(radius, m.Curve(circle).Radius, 1e-9);
            // And the circle touches both sides: its centre is its radius from each.
            var centre = P(m, m.Curve(circle).PointIds[0]);
            Assert.Near(radius, centre.Y - MidY(lines.OrderBy(MidY).First()), 1e-12 * (w + d), $"draw {seed}: the circle against the lower side");
            Assert.Near(radius, centre.X - MidX(lines.OrderBy(MidX).First()), 1e-12 * (w + d), $"draw {seed}: the circle against the left side");
            // Its profiles are all there: the corner cut off by the circle, the circle, and the rest of the rectangle.
            var regions = m.FindRegions();
            Assert.Equal(3, regions.Count, $"draw {seed}: profiles");
            // (The rectangle as it is now: meeting the circle may have moved its sides.)
            var box = Box2d.Empty;
            foreach (int l in lines) foreach (int id in m.Curve(l).PointIds) box.Add(P(m, id));
            Assert.Near(box.Size.X * box.Size.Y, regions.Sum(g => g.Area(1e-5)), 1e-3 * w, $"draw {seed}: the profiles make up the rectangle");
        }
    }

    /// <summary>
    /// The profiles on either side of a line have its corners in the same place, to rounding: where the
    /// rectangle's side ends on the circle, the profile inside the circle and the one outside it share that corner.
    /// (They did not: the line ended at its own point, the circle was cut where the line really crossed it, and the
    /// two were as far apart as the sketch was from solved. Bodies extruded from the two profiles then did not
    /// quite share an edge, and joining them failed: "more than two faces are left meeting in one edge".)
    /// </summary>
    [Test]
    public static void ProfilesAgreeAboutTheirCorners()
    {
        for (int seed = 1; seed <= 40; seed++)
        {
            var (m, _, _) = PostAndBlock(seed);
            var regions = m.FindRegions();
            Assert.Equal(3, regions.Count, $"draw {seed}: profiles");
            var ends = regions.SelectMany(g => g.Outer.Segments).SelectMany(piece => new[] { piece.Start, piece.End }).ToList();
            foreach (var a in ends)
                foreach (var b in ends)
                {
                    double apart = Vec2d.Distance(a, b);
                    Assert.True(apart <= 1e-12 || apart > 1e-3, $"draw {seed}: one corner in two places, {apart:G3} apart");
                }
        }
    }

    /// <summary>
    /// A circle that exactly touches a line has all its profiles. (Set against the lower side of a rectangle it left
    /// none at all, and in a corner only the corner: the circle leaves the point of touch along the line, at an
    /// angle of 2π less a rounding error where the line's is 0, and was sorted to the wrong side of it. Sketches
    /// solved only to their tolerance never touched exactly, which hid it.)
    /// </summary>
    [Test]
    public static void ACircleTouchingALineExactlyKeepsItsProfiles()
    {
        double disc = Math.PI * 81, corner = (1 - Math.PI / 4) * 81;
        foreach (var (cx, cy, expected) in new[]
        {
            (15.0, 9.0, new[] { disc, 900 - disc }),          // against the lower side
            (9.0, 15.0, new[] { disc, 900 - disc }),          // the left
            (15.0, 21.0, new[] { disc, 900 - disc }),         // the upper
            (21.0, 15.0, new[] { disc, 900 - disc }),         // the right
            (9.0, 9.0, new[] { corner, disc, 900 - disc - corner }),
            (21.0, 9.0, new[] { corner, disc, 900 - disc - corner }),
            (21.0, 21.0, new[] { corner, disc, 900 - disc - corner }),
            (9.0, 21.0, new[] { corner, disc, 900 - disc - corner }),
        })
        {
            var m = new SketchModel();
            m.AddRectangle(new Vec2d(0, 0), new Vec2d(30, 30));
            m.AddCircle(new Vec2d(cx, cy), 9);
            var areas = m.FindRegions().Select(g => g.Area(1e-6)).OrderBy(a => a).ToList();
            Assert.Equal(expected.Length, areas.Count, $"circle at ({cx}, {cy}): profiles");
            for (int i = 0; i < expected.Length; i++) Assert.Near(expected[i], areas[i], 0.01, $"circle at ({cx}, {cy}): profile {i}");
        }
    }
}
