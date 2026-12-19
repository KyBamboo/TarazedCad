using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Rounds and chamfers along a rim that are larger than the face beside the rim is wide, where that face stops
/// because another part of the body is joined on: the round ends on that part (Blend.HeldBack).
/// </summary>
/// <remarks>
/// What is right is worked out another way than the kernel makes it: the ring the same round takes off the plain
/// post (or plate), less what of that ring lies inside the joined-on part, which each body here is built with
/// reaching well into the post. The kernel instead cuts the joined-on part off at the face and grows it back in.
/// </remarks>
public static class HeldBackTests
{
    private static double Volume(Shape s) => K.Brep.MassProperties(s).Volume;
    private static bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;

    /// <summary>The round or chamfer of a rim, checked as a body and against the ring less the joined-on part.</summary>
    private static void Is(string what, Shape body, Shape plain, Shape joined, Func<Vec3d, bool> rim, double size, bool round, bool reaches)
    {
        var b = K.Brep;
        Shape Cut(Shape s) { var edges = BlendCases.Pick(s, rim); Assert.Equal(1, edges.Count, what + ": the rim"); return round ? b.Fillet(s, edges, size) : b.Chamfer(s, edges, size); }
        var ring = b.Boolean(BooleanOp.Subtract, plain, new[] { Cut(plain) });
        double all = Volume(ring), held = all;
        // (When the ring stays clear of the joined-on part there is nothing to take from it.)
        try { held = Volume(b.Boolean(BooleanOp.Subtract, ring, new[] { joined })); } catch (KernelException) { }
        Assert.Equal(reaches, all - held > 1e-6, $"{what}: the ring {(reaches ? "reaches" : "stays clear of")} the joined-on part ({all - held} mm³ of it)");
        var made = Cut(body);
        foreach (var part in b.Solids(made)) K.Check(part, what, null, 0.015);
        Assert.Equal(1, b.Solids(made).Count, what + ": one body");
        Assert.Near(Volume(body) - held, Volume(made), 1e-7 * Volume(body), what + ": the ring is taken off, but for what lies in the joined-on part");
    }

    /// <summary>
    /// A post 70 high with a block 45.39 high run into its side, the post's top rim rounded: at 27.9 the round
    /// comes down to 42.1, below the block's top, and ends on it. (the author's design of 18 Nov: OpenCascade made the
    /// round and then could not hollow the body.)
    /// </summary>
    [Test]
    public static void ARimRoundEndsOnABlockRunIntoThePostBelowIt()
    {
        var b = K.Brep;
        var post = b.Cylinder(Frame3d.XY, 50, 70);
        var block = b.Box(new Frame3d(new Vec3d(-103, -27.8, 0), Vec3d.UnitX, Vec3d.UnitY), 103, 55.6, 45.39);
        // The same block with its two long top edges rounded 15.75, as in the design.
        var rounded = b.Fillet(block, BlendCases.Pick(block, m => Near(m.Z, 45.39) && !Near(m.Y, 0)), 15.75);
        foreach (var (name, joined) in new[] { ("square block", block), ("block with rounded edges", rounded) })
        {
            var body = b.Boolean(BooleanOp.Union, post, new[] { joined });
            foreach (var (size, reaches) in new[] { (20.0, false), (24.7, true), (27.9, true), (39.0, true), (45.0, true) })
                foreach (bool round in new[] { true, false })
                    Is($"post and {name}, rim {(round ? "rounded" : "chamfered")} {size}", body, post, joined, m => Near(m.Z, 70), size, round, reaches);
        }
    }

    /// <summary>The flat face beside the rim stops short: a boss stands on the post's top, 4 from the rim, and the rim is rounded 8.</summary>
    [Test]
    public static void ARimRoundEndsOnABossStandingByTheRim()
    {
        var b = K.Brep;
        var post = b.Cylinder(Frame3d.XY, 50, 40);
        var boss = b.Cylinder(new Frame3d(new Vec3d(36, 0, 20), Vec3d.UnitX, Vec3d.UnitY), 10, 35);
        var body = b.Boolean(BooleanOp.Union, post, new[] { boss });
        foreach (var (size, reaches) in new[] { (3.0, false), (8.0, true), (12.0, true) })
            foreach (bool round in new[] { true, false })
                Is($"post with a boss by its rim, rim {(round ? "rounded" : "chamfered")} {size}", body, post, boss, m => Near(m.Z, 40) && Near(Math.Sqrt(m.X * m.X + m.Y * m.Y), 50), size, round, reaches);
    }

    /// <summary>The rim of a hole: a bar crosses the hole 6 below its mouth, and the mouth is rounded 10. The body is outside the cylinder here, the bar inside it.</summary>
    [Test]
    public static void ARoundOnAHolesMouthEndsOnABarAcrossTheHole()
    {
        var b = K.Brep;
        var plate = b.Boolean(BooleanOp.Subtract, b.Box(new Frame3d(new Vec3d(-50, -50, 0), Vec3d.UnitX, Vec3d.UnitY), 100, 100, 30),
            new[] { b.Cylinder(new Frame3d(new Vec3d(0, 0, -1), Vec3d.UnitX, Vec3d.UnitY), 20, 32) });
        var bar = b.Box(new Frame3d(new Vec3d(-35, -4, 10), Vec3d.UnitX, Vec3d.UnitY), 70, 8, 14);
        var body = b.Boolean(BooleanOp.Union, plate, new[] { bar });
        foreach (var (size, reaches) in new[] { (4.0, false), (10.0, true) })
            foreach (bool round in new[] { true, false })
                Is($"hole with a bar across it, mouth {(round ? "rounded" : "chamfered")} {size}", body, plate, bar, m => Near(m.Z, 30) && Near(Math.Sqrt(m.X * m.X + m.Y * m.Y), 20), size, round, reaches);
    }

    /// <summary>
    /// Where the face just ends and nothing is joined on (a post on a wider foot: its side ends at the step), a
    /// round wider than the face is still refused: there is nothing for it to end on that this covers.
    /// </summary>
    [Test]
    public static void WhereNothingIsJoinedOnTheRoundStillDoesNotFit()
    {
        var b = K.Brep;
        // A post 20 across whose side is cut away below 6 under the rim (a neck of 6 across).
        var necked = b.Boolean(BooleanOp.Union, b.Cylinder(new Frame3d(new Vec3d(0, 0, 24), Vec3d.UnitX, Vec3d.UnitY), 10, 6), new[] { b.Cylinder(Frame3d.XY, 3, 24) });
        var rim = BlendCases.Pick(necked, m => Near(m.Z, 30));
        Assert.Equal(1, rim.Count);
        Assert.True(Assert.Throws<KernelException>(() => b.Fillet(necked, rim, 8)).Message.Contains("does not fit"), "a round of 8 on a rim with 6 of side below it");
        K.Check(b.Fillet(necked, rim, 5), "a round of 5 fits");
    }
}
