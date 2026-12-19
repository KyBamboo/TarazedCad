using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Every edge of a face that narrows to nothing rounded at once (v90): the top of the horn of <see cref="CuspTests"/>,
/// the sliver between a circle of radius 12 and the corner it sits in, both straight edges and the arc. Near each
/// tip the face is narrower than two radii and the rounds cross in a ridge (Pinched.cs; the ridge itself is Ridge in
/// Booleans.cs). Until now the Tarazed kernel declined it.
///
/// What is right is worked out here without the kernel: under a place on the top face that is a distance s from a
/// wall, that wall's round takes the height g(s) = r - sqrt(r² - (r - s)²) (nothing beyond s = r). With three
/// walls, the two flat sides and the round one, the most of the three is taken. Summed over the face, that is the
/// volume the rounds take.
/// </summary>
public static class PinchedTests
{
    private const double R = 12, Plate = 10, Top = 22;
    private static Vec2d P(double x, double y) => new(x, y);
    private static Region2d Sliver => new(new Loop2d(new Curve2d[] {
        new LineSeg2d(P(0, 0), P(R, 0)), ArcSeg2d.FromCenterStartEnd(P(R, R), P(R, 0), P(0, R), false), new LineSeg2d(P(0, R), P(0, 0)) }));
    private static Shape Horn => K.Brep.Boolean(BooleanOp.Union, K.Brep.Box(Frame3d.XY, 60, 40, Plate), new[] { K.Brep.Extrude(new PlanarProfile(Frame3d.XY, Sliver), Plate, Top) });

    /// <summary>The volume the three rounds take, summed over the sliver on a fine grid (midpoints; 3000 each way, 8000 for a small radius).</summary>
    private static double Taken(double r)
    {
        double G(double s) => s >= r ? 0 : r - Math.Sqrt(r * r - (r - s) * (r - s));
        int n = r < 0.5 ? 8000 : 3000;
        double h = R / n, sum = 0;
        for (int i = 0; i < n; i++)
        {
            double x = (i + 0.5) * h;
            for (int j = 0; j < n; j++)
            {
                double y = (j + 0.5) * h, fromAxis = Math.Sqrt((x - R) * (x - R) + (y - R) * (y - R));
                if (fromAxis < R) continue;      // inside the circle: not the sliver
                sum += Math.Max(Math.Max(G(x), G(y)), G(fromAxis - R));
            }
        }
        return sum * h * h;
    }

    [Test]
    public static void EveryEdgeOfTheHornsTop()
    {
        var b = K.Brep;
        var horn = Horn;
        double before = b.MassProperties(horn).Volume;
        var top = BlendCases.Pick(horn, m => Math.Abs(m.Z - Top) < 1e-6);
        Assert.Equal(3, top.Count);
        // 0.5 and 1.5: a ridge from each tip, part of the way along each side, and a flat left between. 3, 4 and 6:
        // no flat is left. (The last place to stay flat is the one a radius in from both straight sides, (r, r); it
        // is a distance (12 - r) sqrt 2 from the wall's axis, and still flat while that is at least 12 + r, which is
        // up to r = 12 (sqrt 2 - 1) / (sqrt 2 + 1) = 2.06.)
        // 0.1 and 0.2 are small beside the body (72 across): there the column under the face is rounded on its own
        // and put back, since the Boolean cannot judge pieces that small on the whole body.
        foreach (double r in new[] { 0.1, 0.2, 0.5, 1.5, 3.0, 4.0, 6.0 })
        {
            var made = b.Fillet(horn, top, r);
            K.Check(made, $"all three, {r}");
            double took = before - b.MassProperties(made).Volume, right = Taken(r);
            // The grid's own error is about a thousandth of what is summed here.
            Assert.Near(right, took, 2e-3 * right, $"what the three rounds take, {r}");
            // What is left of the top face: one flat up to a radius of 2.06, none above.
            int flats = ((BrepShape)made).Faces.Count(f => f.Surface is PlaneSurface && Math.Abs(f.Outward(0, 0).Z - 1) < 1e-9 && f.Loops.SelectMany(l => l.Coedges).All(c => Math.Abs(c.Start.P.Z - Top) < 1e-6));
            Assert.Equal(r < 2.06 ? 1 : 0, flats, $"what is left of the top face, {r}");
        }
    }

    /// <summary>
    /// The same way out serves a face with an edge shorter than the rounds beside it take: a block 40 by 30 with one
    /// upright corner cut off 0.5, and every edge of its bottom rounded 2. The usual way declines ("the edge is
    /// shorter than what is taken off at its ends"); with each round cut by its neighbours there is nothing to
    /// decline. What is right is again the most any wall's round takes, summed over the face: here the walls are
    /// five lines, and the distance to each is taken to the whole line, as its tool runs on past the corners.
    /// </summary>
    [Test]
    public static void AnEdgeShorterThanItsNeighboursRounds()
    {
        var b = K.Brep;
        var block = b.Box(Frame3d.XY, 40, 30, 10);
        var cut = b.Chamfer(block, BlendCases.Pick(block, m => Math.Abs(m.X - 40) < 1e-6 && Math.Abs(m.Y) < 1e-6), 0.5);
        var bottom = BlendCases.Pick(cut, m => Math.Abs(m.Z) < 1e-6);
        Assert.Equal(5, bottom.Count);
        const double r = 2;
        var made = b.Fillet(cut, bottom, r);
        K.Check(made, "the bottom of the block with a cut corner");
        // The bottom face: counter-clockwise seen from above.
        var corners = new[] { P(0, 0), P(39.5, 0), P(40, 0.5), P(40, 30), P(0, 30) };
        double G(double s) => s >= r ? 0 : r - Math.Sqrt(r * r - (r - s) * (r - s));
        const int nx = 4000, ny = 3000;
        double sum = 0;
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                var at = P((i + 0.5) * 40.0 / nx, (j + 0.5) * 30.0 / ny);
                double most = 0; bool inside = true;
                for (int k = 0; k < corners.Length && inside; k++)
                {
                    Vec2d from = corners[k], along = (corners[(k + 1) % corners.Length] - from).Normalized();
                    double off = Vec2d.Cross(along, at - from);      // how far inside this side's line
                    if (off < 0) inside = false; else most = Math.Max(most, G(off));
                }
                if (inside) sum += most;
            }
        double right = sum * (40.0 / nx) * (30.0 / ny);
        Assert.Near(right, b.MassProperties(cut).Volume - b.MassProperties(made).Volume, 2e-3 * right, "what the five rounds take");
    }

    /// <summary>
    /// What is not done stays declined, in the words it was declined in: the notch's ceiling, whose arc is an
    /// inside edge. (Where the ceiling is narrower than the radius, a ball in the corner of ceiling and side would
    /// have to touch the ceiling beyond the notch's wall, where there is no ceiling: there is no round to make.)
    /// </summary>
    [Test]
    public static void WhatIsStillDeclined()
    {
        var b = K.Brep;
        var notch = b.Boolean(BooleanOp.Subtract, b.Box(Frame3d.XY, 60, 40, Plate), new[] { b.Extrude(new PlanarProfile(Frame3d.XY, Sliver), 0, 4) });
        var ceiling = BlendCases.Pick(notch, m => Math.Abs(m.Z - 4) < 1e-6 && m.X < R + 1e-6 && m.Y < R + 1e-6);
        Assert.Equal(3, ceiling.Count);
        var no = Assert.Throws<KernelException>(() => b.Fillet(notch, ceiling, 1.0));
        Assert.True(no.Message.Contains("cannot round here yet"), no.Message);
    }
}
