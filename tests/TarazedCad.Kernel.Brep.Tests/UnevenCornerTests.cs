using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Two rounded edges that meet at a corner of three flat faces, where the angle between the faces is not the same
/// along both (v89). Until now the Tarazed kernel declined these ("two edges meet at a corner with different angles
/// between their faces").
///
/// The shape is a bar whose end is cut at a slope: seen from the front a trapezoid, (0,0) (60,0) (50,10) (0,10),
/// 40 deep. Its top (y = 10) meets the back (z = 0) square, and meets the sloping end at 135 degrees. The edge along
/// the back and the edge along the slope meet at (50, 10, 0); the third edge there, back against slope, stays sharp.
///
/// Both rounds have the one radius and both touch the top, so their axes lie in one plane and cross: the rounds
/// meet in a flat curve. The round along the slope is the shorter way round (it turns 45 degrees, the other 90),
/// so it ends against the back first, and the round along the back runs on until the sloping end cuts it off.
/// What is right is therefore the bar less two plain tools, each the piece a ball leaves in its edge's corner,
/// drawn here by hand and run on past the corner: that is built below with Extrude and the Booleans, none of the
/// rounding code, and compared.
/// </summary>
public static class UnevenCornerTests
{
    private const double Deep = 40;
    private static Vec2d P(double x, double y) => new(x, y);
    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
    private static Region2d Loop(params Curve2d[] c) => new(new Loop2d(c));
    /// <summary>The bar's front: a trapezoid whose right end slopes at 45 degrees. Low is how far down it starts (0 for the bar).</summary>
    private static Region2d Front(double low) => Loop(new LineSeg2d(P(0, low), P(60 - low, low)), new LineSeg2d(P(60 - low, low), P(50, 10)), new LineSeg2d(P(50, 10), P(0, 10)), new LineSeg2d(P(0, 10), P(0, low)));

    /// <summary>The piece a ball of radius r leaves in the square corner between the top and the back, along x past both ends.</summary>
    private static Shape AlongBack(double r)
    {
        // Seen along x: across is y, up is z. The corner is at (10, 0); the ball touches the top at (10, r) and the back at (10 - r, 0).
        var seen = new Frame3d(Vec3d.Zero, Vec3d.UnitY, Vec3d.UnitZ);
        var piece = Loop(new LineSeg2d(P(10, 0), P(10, r)), ArcSeg2d.FromCenterStartEnd(P(10 - r, r), P(10, r), P(10 - r, 0), false), new LineSeg2d(P(10 - r, 0), P(10, 0)));
        return K.Brep.Extrude(new PlanarProfile(seen, piece), -5, 70);
    }

    /// <summary>The piece the ball leaves in the 135 degree corner between the top and the slope, along z past both ends.</summary>
    private static Shape AlongSlope(double r)
    {
        // In a corner of 135 degrees the ball touches each face r / tan(67.5) = r (sqrt 2 - 1) from the edge.
        double d = r * (Math.Sqrt(2) - 1), h = d / Math.Sqrt(2);
        var piece = Loop(new LineSeg2d(P(50, 10), P(50 - d, 10)), ArcSeg2d.FromCenterStartEnd(P(50 - d, 10 - r), P(50 - d, 10), P(50 + h, 10 - h), false), new LineSeg2d(P(50 + h, 10 - h), P(50, 10)));
        return K.Brep.Extrude(new PlanarProfile(Frame3d.XY, piece), -5, Deep + 5);
    }

    private static double Theirs(Shape body, IReadOnlyList<int> edges, double r)
    {
        if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) return double.NaN;
        try { return occ.MassProperties(occ.Fillet(occ.Deserialize(K.Brep.ToOpenCascade((BrepShape)body)), edges, r)).Volume; }
        catch (KernelException) { return double.NaN; }
    }

    /// <summary>The outside corner: the bar itself.</summary>
    [Test]
    public static void TwoRoundsAtAnOutsideCorner()
    {
        var b = K.Brep;
        var bar = b.Extrude(new PlanarProfile(Frame3d.XY, Front(0)), 0, Deep);
        var back = BlendCases.Pick(bar, m => Near(m.Y, 10) && Near(m.Z, 0));
        var slope = BlendCases.Pick(bar, m => Near(m.Y, 10) && Near(m.X, 50));
        Assert.Equal(1, back.Count); Assert.Equal(1, slope.Count);
        foreach (double r in new[] { 0.5, 2.0, 4.0 })
        {
            var made = b.Fillet(bar, back.Concat(slope).ToList(), r);
            K.Check(made, $"both edges, {r}");
            double right = b.MassProperties(b.Boolean(BooleanOp.Subtract, bar, new[] { AlongBack(r), AlongSlope(r) })).Volume;
            double ours = b.MassProperties(made).Volume;
            Assert.Near(right, ours, 1e-9 * right, $"the bar less the two plain tools, {r}");
            // Each alone is a plain run of its corner piece, cut off by the ends: the two together take less than
            // the two apart, by what both would take at the corner.
            double one = b.MassProperties(b.Fillet(bar, back, r)).Volume, other = b.MassProperties(b.Fillet(bar, slope, r)).Volume, whole = b.MassProperties(bar).Volume;
            Assert.True(whole - ours < (whole - one) + (whole - other) && whole - ours > Math.Max(whole - one, whole - other), $"between the larger and the sum, {r}");
            // The slope's piece by hand: its cross-section is d r - (pi / 8) r^2 with d = r (sqrt 2 - 1), 40 long.
            Assert.Near((Math.Sqrt(2) - 1 - Math.PI / 8) * r * r * Deep, whole - other, 1e-9 * whole, $"the slope's edge alone, {r}");
            // OpenCascade's own, on the same bar: within a hundredth of a cube of the radius.
            double theirs = Theirs(bar, back.Concat(slope).ToList(), r);
            if (!double.IsNaN(theirs)) Assert.Near(theirs, ours, 0.01 * r * r * r, $"OpenCascade's own, {r}");
        }
    }

    /// <summary>
    /// The inside corner: the same bar taken out of a block as a pocket (run on through the block's underside so that
    /// it is open). The same two edges are now inside edges, and the rounds fill instead of cutting: the block with
    /// the same two tools joined on.
    /// </summary>
    [Test]
    public static void TwoRoundsAtAnInsideCorner()
    {
        var b = K.Brep;
        var block = b.Box(new Frame3d(new Vec3d(-10, 0, -10), Vec3d.UnitX, Vec3d.UnitY), 90, 20, 60);
        var pocketed = b.Boolean(BooleanOp.Subtract, block, new[] { b.Extrude(new PlanarProfile(Frame3d.XY, Front(-5)), 0, Deep) });
        var back = BlendCases.Pick(pocketed, m => Near(m.Y, 10) && Near(m.Z, 0));
        var slope = BlendCases.Pick(pocketed, m => Near(m.Y, 10) && Near(m.X, 50));
        Assert.Equal(1, back.Count); Assert.Equal(1, slope.Count);
        foreach (double r in new[] { 0.5, 2.0, 4.0 })
        {
            var made = b.Fillet(pocketed, back.Concat(slope).ToList(), r);
            K.Check(made, $"both edges, {r}");
            double right = b.MassProperties(b.Boolean(BooleanOp.Union, pocketed, new[] { AlongBack(r), AlongSlope(r) })).Volume;
            double ours = b.MassProperties(made).Volume;
            Assert.Near(right, ours, 1e-9 * right, $"the block with the two plain tools joined on, {r}");
            double theirs = Theirs(pocketed, back.Concat(slope).ToList(), r);
            if (!double.IsNaN(theirs)) Assert.Near(theirs, ours, 0.01 * r * r * r, $"OpenCascade's own, {r}");
        }
    }
}
