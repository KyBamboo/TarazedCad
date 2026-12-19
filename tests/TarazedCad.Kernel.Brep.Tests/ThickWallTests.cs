using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Shells whose wall is thicker than a round on the body's edge. Such a round has no inside: the hollow has a
/// sharp edge there, just where it would be if the edge had never been rounded (Retarget.Run with faces that go).
/// </summary>
/// <remarks>
/// What is right is worked out another way than the kernel makes it: the hollow is built here from scratch (a
/// smaller block, a narrower post, with whatever rounds are wider than the wall made that much smaller on it) and
/// taken from the body with a plain boolean.
/// </remarks>
public static class ThickWallTests
{
    private static double Volume(Shape s) => K.Brep.MassProperties(s).Volume;
    private static bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;
    private static Shape Block(double x0, double y0, double z0, double x1, double y1, double z1) =>
        K.Brep.Box(new Frame3d(new Vec3d(x0, y0, z0), Vec3d.UnitX, Vec3d.UnitY), x1 - x0, y1 - y0, z1 - z0);
    /// <summary>The number of the body's flat face at z = 0 (the one every shell here is opened at).</summary>
    private static int Bottom(Shape s)
    {
        var mesh = K.Brep.Tessellate(s, TessellationOptions.Default);
        return Enumerable.Range(0, mesh.Faces.Count).Single(f => mesh.Faces[f].Kind == TarazedCad.Geometry.SurfaceKind.Plane && mesh.FaceNormal(f).Z < -0.999 && Near(mesh.FaceCentroid(f).Z, 0));
    }

    /// <summary>The body hollowed from below, checked as a body and against the body less the hollow given.</summary>
    private static void Is(string what, Shape body, double wall, Shape hollow)
    {
        var b = K.Brep;
        var made = b.Shell(body, new[] { Bottom(body) }, wall);
        foreach (var part in b.Solids(made)) K.Check(part, what, null, 0.015);
        Assert.Equal(1, b.Solids(made).Count, what + ": one body");
        double expected = Volume(b.Boolean(BooleanOp.Subtract, body, new[] { hollow }));
        Assert.Near(expected, Volume(made), 1e-7 * Volume(body), what + ": the body less the hollow");
    }

    /// <summary>
    /// A block 40 by 30 by 20 with its four upright edges and the four edges of its top rounded 5 (a ball at each
    /// top corner), hollowed from below. Up to a wall of 5 the hollow has the same rounds, smaller by the wall;
    /// from 5 on it is a plain block.
    /// </summary>
    [Test]
    public static void ARoundedBlockHollowedThickerThanItsRounds()
    {
        var b = K.Brep;
        var block = Block(0, 0, 0, 40, 30, 20);
        var body = b.Fillet(block, BlendCases.Pick(block, m => !Near(m.Z, 0)), 5);
        foreach (double wall in new[] { 3.0, 5.0, 6.0, 9.0 })
        {
            // (The hollow starts below the body: the open face has no wall.)
            var hollow = Block(wall, wall, -1, 40 - wall, 30 - wall, 20 - wall);
            if (wall < 5) hollow = b.Fillet(hollow, BlendCases.Pick(hollow, m => !Near(m.Z, -1)), 5 - wall);
            Is($"rounded block, wall {wall}", body, wall, hollow);
        }
    }

    /// <summary>A post 40 across and 30 high with its top rim rounded 6 (a ring), hollowed from below with walls of 4 and 8.</summary>
    [Test]
    public static void APostWithARoundedRimHollowedThickerThanTheRound()
    {
        var b = K.Brep;
        var post = b.Cylinder(Frame3d.XY, 20, 30);
        var body = b.Fillet(post, BlendCases.Pick(post, m => Near(m.Z, 30)), 6);
        foreach (double wall in new[] { 4.0, 8.0, 14.0 })
        {
            var hollow = b.Cylinder(new Frame3d(new Vec3d(0, 0, -1), Vec3d.UnitX, Vec3d.UnitY), 20 - wall, 31 - wall);
            if (wall < 6) hollow = b.Fillet(hollow, BlendCases.Pick(hollow, m => Near(m.Z, 30 - wall)), 6 - wall);
            Is($"post with a rounded rim, wall {wall}", body, wall, hollow);
        }
    }

    /// <summary>
    /// Rounds of two sizes on one block: one top edge rounded 3, the one across from it 8. A wall of 5 takes the
    /// small one out of the hollow and leaves the large one, 3 across.
    /// </summary>
    [Test]
    public static void OnlyTheRoundsNarrowerThanTheWallGo()
    {
        var b = K.Brep;
        var block = Block(0, 0, 0, 40, 30, 20);
        var once = b.Fillet(block, BlendCases.Pick(block, m => Near(m.Z, 20) && Near(m.Y, 0)), 3);
        var body = b.Fillet(once, BlendCases.Pick(once, m => Near(m.Z, 20) && Near(m.Y, 30)), 8);
        var hollow = Block(5, 5, -1, 35, 25, 15);
        hollow = b.Fillet(hollow, BlendCases.Pick(hollow, m => Near(m.Z, 15) && Near(m.Y, 25)), 3);
        Is("block with rounds of 3 and 8, wall 5", body, 5, hollow);
    }

    /// <summary>
    /// A run of rounds: a block whose upright edges are rounded 6 and whose top outline, straight stretches and
    /// the arcs round the corners in turn, is rounded 4. A wall of 5 takes the top's rounds out of the hollow (the
    /// pieces of ring round the corners with them) and leaves the upright ones, 1 across.
    /// </summary>
    [Test]
    public static void ARunOfRoundsRoundRoundedCornersGoes()
    {
        var b = K.Brep;
        var block = Block(0, 0, 0, 40, 30, 20);
        var plate = b.Fillet(block, BlendCases.Pick(block, m => Near(m.Z, 10)), 6);
        var body = b.Fillet(plate, BlendCases.Pick(plate, m => Near(m.Z, 20)), 4);
        var hollow = Block(5, 5, -1, 35, 25, 15);
        hollow = b.Fillet(hollow, BlendCases.Pick(hollow, m => Near(m.Z, 7)), 1);
        Is("plate with rounded corners and a rounded top, wall 5", body, 5, hollow);
    }

    /// <summary>
    /// The author's body of 18 Nov: a post with a block run into its side, three of the block's top edges and its two
    /// far uprights rounded 26.73, hollowed from below. The shell stopped at a wall of 26.8 on both kernels; the
    /// block is 56.46 wide, so there is room for a wall up to 28. From 28.23 on the block has no room at all and
    /// stays solid, and the post is hollowed as if the block were not there (ThinWalls, with every face layered).
    /// </summary>
    [Test]
    public static void ABlockRunIntoAPostHollowedThickerThanItsRounds()
    {
        var b = K.Brep;
        var post = b.Cylinder(Frame3d.XY, 49, 67.11);
        var block = Block(-78.32, -28.23, 0, 0, 28.23, 32.6);
        var joined = b.Boolean(BooleanOp.Union, post, new[] { block });
        var edges = BlendCases.Pick(joined, m => m.X < -45 && ((Near(m.Z, 32.6) && (Near(Math.Abs(m.Y), 28.23) || Near(m.X, -78.32))) || (Near(m.X, -78.32) && Near(Math.Abs(m.Y), 28.23))));
        Assert.Equal(5, edges.Count, "the block's five edges");
        var body = b.Fillet(joined, edges, 26.73);
        foreach (double wall in new[] { 20.0, 26.8, 27.5, 28.3, 35.0, 45.0 })
        {
            Shell(wall);
            void Shell(double t)
            {
                var inPost = b.Cylinder(new Frame3d(new Vec3d(0, 0, -1), Vec3d.UnitX, Vec3d.UnitY), 49 - t, 68.11 - t);
                var inBlock = t < 28.23 ? Block(-78.32 + t, -28.23 + t, -1, 0, 28.23 - t, 32.6 - t) : inPost;
                if (t < 26.73)
                {
                    var same = BlendCases.Pick(inBlock, m => (Near(m.Z, 32.6 - t) && (Near(Math.Abs(m.Y), 28.23 - t) || Near(m.X, -78.32 + t))) || (Near(m.X, -78.32 + t) && Near(Math.Abs(m.Y), 28.23 - t)));
                    inBlock = b.Fillet(inBlock, same, 26.73 - t);
                }
                Is($"post and rounded block, wall {t}", body, t, t < 28.23 ? b.Boolean(BooleanOp.Union, inPost, new[] { inBlock }) : inPost);
            }
        }
    }
}
