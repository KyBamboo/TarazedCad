using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

public static class HelixTests
{
    /// <summary>Thread-like triangle in the XZ plane (x = radius, y = axial position), centred at radius 4.5.</summary>
    private static PlanarProfile Tooth() => new(Frame3d.XZ, new Region2d(new Loop2d(
        new LineSeg2d(new Vec2d(4, -0.4), new Vec2d(5.5, 0)), new LineSeg2d(new Vec2d(5.5, 0), new Vec2d(4, 0.4)),
        new LineSeg2d(new Vec2d(4, 0.4), new Vec2d(4, -0.4)))).Normalized());

    [Test]
    public static void HelicalSweepVolumeFollowsPappus()
    {
        // A screw motion sweeps the same volume as a revolve per turn: V = turns * 2π * r̄ * A.
        var expected = 3 * MathX.TwoPi * 4.5 * 0.6;
        foreach (var left in new[] { false, true })
        {
            var s = T.K.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 3, left);
            T.Valid(s, "helix");
            Assert.RelNear(expected, T.Vol(s), 5e-3); // 5° stations: chords cut ~0.3 %
            var bb = T.K.Bounds(s);
            Assert.Near(-0.4, bb.Min.Z, 1e-6);
            Assert.Near(3.4, bb.Max.Z, 1e-6);
            Assert.Near(5.5, bb.Max.X, 0.01);
        }
    }

    [Test]
    public static void HelicalSweepIsRightHandedAndRejectsOverlap()
    {
        // After a quarter turn a right-hand helix about +Z has moved from +X to +Y.
        var s = T.K.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 0.25);
        var bb = T.K.Bounds(s);
        Assert.True(bb.Max.Y > 5.4 && bb.Min.Y > -0.5, bb.ToString());
        Assert.Throws<KernelException>(() => T.K.HelicalSweep(Tooth(), Axis3d.Z, 0.7, 2));
        // The profile plane must contain the axis.
        Assert.Throws<KernelException>(() => T.K.HelicalSweep(Tooth(), Axis3d.X, 1.0, 2));
    }
}
