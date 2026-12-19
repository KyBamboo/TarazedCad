using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// An igloo hollowed at every wall: a domed post with a block (the entrance) run into its side, the block's top
/// above where the dome begins. Its inside changes its make-up as the wall grows (JoinedOn.cs), and the hollow
/// is made part by part.
/// </summary>
/// <remarks>
/// What is right is built another way than the kernel makes it, from whole shapes: the hollow is a smaller domed
/// post together with a smaller block that runs on to the post's axis, each made new at its own size (a cylinder
/// with its rim rounded, a box with its edges rounded), and the shell is the igloo less the two. The kernel
/// instead cuts the igloo apart and moves the faces of the pieces.
/// </remarks>
public static class JoinedOnTests
{
    private static readonly Frame3d Ground = new(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY);
    private static double Volume(Shape s) => K.Brep.MassProperties(s).Volume;
    private static bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;

    internal static int Foot(Shape s)
    {
        var faces = ((BrepShape)s).Faces.ToList();
        return Enumerable.Range(0, faces.Count).First(i => faces[i].Surface is PlaneSurface && faces[i].Loops.SelectMany(l => l.Coedges).All(c => Math.Abs(c.Edge.V0.P.Z) < 1e-9));
    }

    /// <summary>A post of that radius with a dome on it, its foot at <paramref name="foot"/> and the dome beginning 40 up from the ground.</summary>
    private static Shape Domed(double radius, double foot)
    {
        var b = K.Brep;
        var post = b.Cylinder(new Frame3d(new Vec3d(0, 0, foot), Vec3d.UnitX, Vec3d.UnitY), radius, 40 + radius - foot);
        var rim = BlendCases.Pick(post, m => Near(m.Z, 40 + radius));
        Assert.Equal(1, rim.Count, "the post's top rim");
        return b.Fillet(post, rim, radius);
    }

    /// <summary>
    /// The entrance: a block from x = <paramref name="far"/> to <paramref name="near"/>, <paramref name="half"/> to
    /// either side, from <paramref name="foot"/> up to <paramref name="top"/>; its two long top edges rounded, or
    /// those and the three edges of its far end (the top one and the two upright ones).
    /// </summary>
    private static Shape Entrance(double far, double near, double half, double foot, double top, double round, bool five)
    {
        var b = K.Brep;
        var block = b.Box(new Frame3d(new Vec3d(far, -half, foot), Vec3d.UnitX, Vec3d.UnitY), near - far, 2 * half, top - foot);
        if (!(round > 1e-9)) return block;
        var edges = BlendCases.Pick(block, m => (Near(m.Z, top) && Near(Math.Abs(m.Y), half)) || (five && Near(m.X, far) && (Near(m.Z, top) || Near(Math.Abs(m.Y), half))));
        Assert.Equal(five ? 5 : 2, edges.Count, "the entrance's edges");
        return b.Fillet(block, edges, round);
    }

    internal static Shape Igloo(double top, double round, bool five) =>
        K.Brep.Boolean(BooleanOp.Union, Domed(50, 0), new[] { Entrance(-90, -30, 20, 0, top, round, five) });

    /// <summary>The igloo hollowed from below, as it must come out: less a smaller domed post and a smaller entrance carried on to the axis.</summary>
    internal static Shape Right(Shape igloo, double top, double round, bool five, double wall)
    {
        var b = K.Brep;
        var insides = new List<Shape> { Domed(50 - wall, -wall) };
        // (An entrance 40 wide has an inside while the wall is under 20. Its rounds have one while they are wider than the wall.)
        if (wall < 20 - 1e-9) insides.Add(Entrance(-90 + wall, 0, 20 - wall, -wall, top - wall, Math.Max(0, round - wall), five));
        return b.Boolean(BooleanOp.Subtract, igloo, insides);
    }

    private static void Hollowed(string what, double top, double round, bool five, double[] walls)
    {
        var b = K.Brep;
        var igloo = Igloo(top, round, five);
        K.Check(igloo, what);
        foreach (double wall in walls)
        {
            double right = Volume(Right(igloo, top, round, five, wall));
            var made = b.Shell(igloo, new[] { Foot(igloo) }, wall);
            K.Check(made, $"{what}, wall {wall}");
            Assert.Near(right, Volume(made), 2e-7 * Volume(igloo), $"{what}, wall {wall}");
            // Part by part gives the same at the thin walls too, where the faces can still be moved in together.
            var faces = ((BrepShape)igloo).Faces.ToList();
            var apart = JoinedOn.Shell(b, (BrepShape)igloo, new[] { faces[Foot(igloo)] }, wall);
            Assert.Near(right, Volume(apart), 2e-7 * Volume(igloo), $"{what}, wall {wall}, part by part");
        }
    }

    /// <summary>
    /// Sharp-edged entrance 55 high on a dome that begins at 40. Up to a wall of 15 the entrance's ceiling still
    /// runs into the dome inside; from 15 to 20 it ends on the post's side; from 20 on the entrance is too
    /// narrow to have an inside, and the hollow is the post's and dome's alone, up to a wall of nearly 50.
    /// </summary>
    [Test]
    public static void AnIglooAtEveryWall() =>
        Hollowed("igloo", 55, 0, false, new[] { 2.0, 8, 14.5, 15.5, 19, 20.5, 30, 45, 49.5 });

    /// <summary>
    /// The entrance's two long top edges rounded 15, the rounds running from 35 to 50 up, across where the dome
    /// begins (as on the author's igloo of 18 Nov). The rounds leave the dome at a wall of 10 (their top, 50 less the wall,
    /// reaches down to 40), and have no inside from 15 on.
    /// </summary>
    [Test]
    public static void AnIglooWithARoundedEntrance() =>
        Hollowed("rounded entrance", 50, 15, false, new[] { 1.0, 4, 9, 9.9, 10.5, 12, 14, 16, 19.5, 26, 40 });

    /// <summary>The far end of the entrance rounded as well: five edges, two ball corners.</summary>
    [Test]
    public static void AnIglooWithItsEntranceRoundedAllOver() =>
        Hollowed("entrance rounded all over", 50, 15, true, new[] { 3.0, 9.5, 11, 14, 17, 22, 35 });

    /// <summary>
    /// No face removed: the hollow is closed inside the body. And the plain way, all the faces moved in together,
    /// at the thin walls it is good for: every wall up to where the entrance's ceiling leaves the dome.
    /// </summary>
    [Test]
    public static void AnIgloosInsideClosedAndThePlainWay()
    {
        var b = K.Brep;
        var igloo = (BrepShape)Igloo(50, 15, false);
        // Closed: less a domed post and an entrance that begin a wall above the ground.
        foreach (double wall in new[] { 5.0, 12, 25 })
        {
            var insides = new List<Shape> { Domed(50 - wall, wall) };
            if (wall < 20) insides.Add(Entrance(-90 + wall, 0, 20 - wall, wall, 50 - wall, Math.Max(0, 15 - wall), false));
            double right = Volume(b.Boolean(BooleanOp.Subtract, igloo, insides));
            var made = b.Shell(igloo, Array.Empty<int>(), wall);
            K.Check(made, $"closed, wall {wall}");
            Assert.Near(right, Volume(made), 2e-7 * Volume(igloo), $"closed, wall {wall}");
        }
        // The plain way (a corner where the entrance's round crosses the seam between post and dome is on three
        // faces of which two only touch; until v80 it was found to within the tolerance and no nearer, and the
        // edges that end in it could not then be followed at some walls: 1 and 14 mm on the author's igloo).
        var foot = new[] { igloo.Faces.ToList()[Foot(igloo)] };
        foreach (double wall in new[] { 0.3, 0.7, 1, 1.5, 2, 3, 4, 5, 6, 7, 8, 9 })
        {
            var inside = b.Inside(igloo, foot, wall, null);
            double right = Volume(Right(igloo, 50, 15, false, wall));
            Assert.Near(right, Volume(b.Boolean(BooleanOp.Subtract, igloo, new[] { inside })), 2e-7 * Volume(igloo), $"the plain way, wall {wall}");
        }
    }

    /// <summary>What it is not for is refused, and the refusal says so: a plain post, a block, a wall thicker than the post.</summary>
    [Test]
    public static void WhatIsNotAPostWithPartsIsRefused()
    {
        var b = K.Brep;
        var post = (BrepShape)b.Cylinder(Ground, 20, 40);
        Assert.True(Assert.Throws<KernelException>(() => JoinedOn.Shell(b, post, new[] { post.Faces.ToList()[Foot(post)] }, 3)).Message.Contains("nothing is joined onto the round wall"), "a plain post");
        var block = (BrepShape)b.Box(Ground, 30, 20, 10);
        Assert.True(Assert.Throws<KernelException>(() => JoinedOn.Shell(b, block, new[] { block.Faces.ToList()[Foot(block)] }, 3)).Message.Contains("not one with parts joined onto a round wall or a flat face"), "a block");
        // A wall as thick as the post: no round wall to work from, and the shell as a whole says why.
        var igloo = Igloo(55, 0, false);
        Assert.True(Assert.Throws<KernelException>(() => b.Shell(igloo, new[] { Foot(igloo) }, 51)).Message.StartsWith("Shell: no part of this body is more than twice the thickness through"), "a wall thicker than the post");
    }

    // ---- parts joined onto a flat face ----

    private static Shape Block(double x0, double x1, double y0, double y1, double z0, double z1) =>
        K.Brep.Box(new Frame3d(new Vec3d(x0, y0, z0), Vec3d.UnitX, Vec3d.UnitY), x1 - x0, y1 - y0, z1 - z0);
    private static int FlatFace(Shape s, Vec3d looks, double at)
    {
        var faces = ((BrepShape)s).Faces.ToList();
        return Enumerable.Range(0, faces.Count).Single(i => faces[i].Surface is PlaneSurface p
            && Vec3d.Dot(Vec3d.Cross(p.X, p.Y).Normalized() * (faces[i].Sense ? 1 : -1), looks) > 0.999 && Math.Abs(Vec3d.Dot(p.O, looks) - at) < 1e-9);
    }
    private static void Is(string what, Shape body, int open, double wall, IEnumerable<Shape> insides)
    {
        var b = K.Brep;
        double right = Volume(b.Boolean(BooleanOp.Subtract, body, insides.ToList()));
        var made = b.Shell(body, new[] { open }, wall);
        K.Check(made, what);
        Assert.Near(right, Volume(made), 2e-7 * Volume(body), what);
    }

    /// <summary>
    /// Two blocks side by side, the second taller and narrower (as two rectangles drawn against each other and
    /// each pulled up its own height come out). Where the taller one's side stands on the lower one's top, four
    /// faces meet in a corner and two of them lie in one plane looking opposite ways; with any wall at all those
    /// two part. (Four such bodies in the hunt went to OpenCascade for it.) The hollow is three boxes together:
    /// the first block's inside, the second's as high as the first, and the second's full height.
    /// </summary>
    [Test]
    public static void TwoBlocksSideBySide()
    {
        var b = K.Brep;
        var body = b.Boolean(BooleanOp.Union, Block(0, 50, 0, 30, 0, 20), new[] { Block(50, 70, 0, 26, 0, 22) });
        K.Check(body, "two blocks");
        foreach (double t in new[] { 0.5, 0.98, 1, 1.5, 3, 6, 9.5 })
        {
            // From below: everything open at the foot, so each box starts a wall under the ground.
            Is($"two blocks, from below, wall {t}", body, FlatFace(body, -Vec3d.UnitZ, 0), t, new[]
            {
                Block(t, 50 - t, t, 30 - t, -t, 20 - t), Block(t, 70 - t, t, 26 - t, -t, 20 - t), Block(50 + t, 70 - t, t, 26 - t, -t, 22 - t),
            });
            // From the taller block's top: closed below, and out through that top.
            Is($"two blocks, from the taller one's top, wall {t}", body, FlatFace(body, Vec3d.UnitZ, 22), t, new[]
            {
                Block(t, 50 - t, t, 30 - t, t, 20 - t), Block(t, 70 - t, t, 26 - t, t, 20 - t), Block(50 + t, 70 - t, t, 26 - t, t, 22 + t),
            });
            // From the lower block's far end.
            Is($"two blocks, from the lower one's end, wall {t}", body, FlatFace(body, -Vec3d.UnitX, 0), t, new[]
            {
                Block(-t, 50 - t, t, 30 - t, t, 20 - t), Block(-t, 70 - t, t, 26 - t, t, 20 - t), Block(50 + t, 70 - t, t, 26 - t, t, 22 - t),
            });
        }
    }

    /// <summary>
    /// A boss on a plate, where moving the faces in together works: taken apart along the plate's top it gives the
    /// same hollow, the plate's inside and the boss's carried down into it.
    /// </summary>
    [Test]
    public static void ABossOnAPlateTakenApartIsTheSame()
    {
        var b = K.Brep;
        var body = (BrepShape)b.Boolean(BooleanOp.Union, Block(0, 60, 0, 40, 0, 10), new[] { Block(20, 40, 10, 30, 10, 25) });
        var faces = body.Faces.ToList();
        int foot = FlatFace(body, -Vec3d.UnitZ, 0);
        foreach (double t in new[] { 1.0, 2.5, 4 })
        {
            double right = Volume(b.Boolean(BooleanOp.Subtract, body, new[] { Block(t, 60 - t, t, 40 - t, -t, 10 - t), Block(20 + t, 40 - t, 10 + t, 30 - t, -t, 25 - t) }));
            Assert.Near(right, Volume(b.Shell(body, new[] { foot }, t)), 2e-7 * Volume(body), $"boss on a plate, wall {t}");
            var apart = JoinedOn.Shell(b, body, new[] { faces[foot] }, t);
            K.Check(apart, $"boss on a plate taken apart, wall {t}");
            Assert.Near(right, Volume(apart), 2e-7 * Volume(body), $"boss on a plate taken apart, wall {t}");
        }
    }

    /// <summary>
    /// A flat face opened beside a round that runs into it smoothly (BrepKernel.Lidded): a block with one top edge
    /// rounded 6, the top opened. The round's inside, 6 less the wall, ends level a wall below the old top, and the
    /// opening goes straight up from that line. Until v81 neither kernel made this. Then the two blocks again, the
    /// taller one's top edge rounded and its top opened (one of the hunt's).
    /// </summary>
    [Test]
    public static void ATopOpenedBesideARoundThatRunsIntoIt()
    {
        var b = K.Brep;
        Shape Rounded(Shape block, double y, double z, double radius)
        {
            var edge = BlendCases.Pick(block, m => Near(m.Y, y) && Near(m.Z, z));
            Assert.Equal(1, edge.Count, "the edge to round");
            return b.Fillet(block, edge, radius);
        }
        var body = Rounded(Block(0, 40, 0, 30, 0, 20), 0, 20, 6);
        foreach (double t in new[] { 1.0, 2, 4, 5.5 })
            Is($"rounded block, top opened, wall {t}", body, FlatFace(body, Vec3d.UnitZ, 20), t, new[]
            {
                // The inside with its own round, up to a wall below the top; and the way out, from where the round ends.
                Rounded(Block(t, 40 - t, t, 30 - t, t, 20 - t), t, 20 - t, 6 - t), Block(t, 40 - t, 6, 30 - t, 20 - t, 20 + t),
            });

        var two = b.Boolean(BooleanOp.Union, Block(0, 50, 0, 40, 0, 20), new[] { Rounded(Block(50, 80, 0, 30, 0, 32), 0, 32, 6) });
        K.Check(two, "two blocks, one rounded");
        foreach (double t in new[] { 1.0, 3, 5 })
            Is($"two blocks, the taller one rounded and opened, wall {t}", two, FlatFace(two, Vec3d.UnitZ, 32), t, new[]
            {
                Block(t, 50 - t, t, 40 - t, t, 20 - t), Block(t, 80 - t, t, 30 - t, t, 20 - t),
                Rounded(Block(50 + t, 80 - t, t, 30 - t, t, 32 - t), t, 32 - t, 6 - t), Block(50 + t, 80 - t, 6, 30 - t, 32 - t, 32 + t),
            });
    }
}
