using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Holes cut through the far side of a block from tools that start on the face, the block turned. The far side of
/// a block extruded from a rectangle is mapped by the rectangle's 100 mm side (one unit of u the whole side, one of
/// v a millimetre), and on that stretched map the test point of the disc the hole cuts out of the face came to rest
/// on the hole's rim: whether the disc lay in the tool's end, and was dropped, was decided by the last digits of
/// the turn (v194; found when GitHub's Windows machine refused a cut that Linux made).
/// </summary>
public static class TurnedFaceTests
{
    [Test]
    public static void HolesThroughTheFarSideOfATurnedBlock()
    {
        var b = K.Brep;
        var pivot = new Vec3d(60, 40, 10);
        double expected = 100 * 60 * 20 - Math.PI * (2.5 * 2.5 + 2 * 2) * 60;
        foreach (var axis in new[] { Vec3d.UnitX, Vec3d.UnitY })
            foreach (double deg in new[] { 30.0, 30 + 1e-13, 30 - 1e-13, 30 + 1e-11, 90 - 1e-9, 180 + 1e-13, 180 - 1e-7 })
            {
                string what = $"holes through the far side of a block turned {deg:R}° about {(axis.X > 0 ? "X" : "Y")}";
                var turn = Mat4d.RotateAbout(pivot, axis, deg * Math.PI / 180);
                var block = b.Transform(b.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Rect(10, 10, 110, 70)), 0, 20), turn);
                // The far side (y = 70 before the turn), as turned: x along the block, y up its height, so the
                // frame faces into the block and the tools start on the face and run through and past it.
                var onFace = new Frame3d(turn.TransformPoint(new Vec3d(10, 70, 0)), turn.TransformNormal(Vec3d.UnitX), turn.TransformNormal(Vec3d.UnitZ));
                var holes = new Region2d[] { new(new Loop2d(new CircleSeg2d(new Vec2d(36, 10), 2.5))), new(new Loop2d(new CircleSeg2d(new Vec2d(63, 10), 2))) };
                var tools = holes.Select(r => b.Extrude(new PlanarProfile(onFace, r), 0, 80)).ToList();
                var cut = b.Boolean(BooleanOp.Subtract, block, tools);
                var mp = K.Check(cut, what);
                Assert.RelNear(expected, mp.Volume, 1e-9, what);
                Assert.Equal(8, b.FaceCount(cut), what + ": the block's six faces and the two holes' walls");
            }
    }
}
