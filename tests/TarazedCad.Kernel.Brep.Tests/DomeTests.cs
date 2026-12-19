using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// A rim's round or chamfer as large as the rim itself: it takes the whole flat face inside the rim away and
/// leaves a dome, a point, or the ball end of a hole (Blend.ToTheMiddle).
/// </summary>
/// <remarks>
/// Every volume here is worked out by hand from balls, cones and cylinders, not from what the kernel made.
/// </remarks>
public static class DomeTests
{
    private static readonly Frame3d Ground = new(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY);
    private static double Volume(Shape s) => K.Brep.MassProperties(s).Volume;
    private static string Faces(Shape s) => string.Join(" ", ((BrepShape)s).Faces.Select(f => f.Surface.GetType().Name.Replace("Surface", "")).OrderBy(n => n));

    /// <summary>The number of the circle of that radius at that height.</summary>
    private static int Rim(Shape s, double z, double r)
    {
        var all = ((BrepShape)s).Edges().ToList();
        return Enumerable.Range(0, all.Count).First(i => !all[i].IsDegenerate && all[i].Curve is Ellipse3 c && Math.Abs(all[i].V0.P.Z - z) < 1e-9 && Math.Abs(c.A.Length - r) < 1e-9);
    }
    private static Shape Post(double radius, double height) => K.Brep.Cylinder(Ground, radius, height);
    /// <summary>The number of the flat face at the body's foot.</summary>
    private static int Foot(Shape s)
    {
        var faces = ((BrepShape)s).Faces.ToList();
        return Enumerable.Range(0, faces.Count).First(i => faces[i].Surface is PlaneSurface && faces[i].Loops.SelectMany(l => l.Coedges).All(c => Math.Abs(c.Edge.V0.P.Z) < 1e-9));
    }

    /// <summary>
    /// A post of radius 50 and 90 high, its top rim rounded 50: the flat top is gone and half a ball of radius 50
    /// stands on a post 40 high. Three faces: the side, the foot and the ball.
    /// </summary>
    [Test]
    public static void APostRoundedAsLargeAsItIsEndsInADome()
    {
        var b = K.Brep;
        var post = Post(50, 90);
        var dome = b.Fillet(post, new[] { Rim(post, 90, 50) }, 50);
        K.Check(dome, "the dome");
        Assert.Equal("Cylinder Plane Sphere", Faces(dome));
        Assert.Near(Math.PI * 2500 * 40 + 2.0 / 3 * Math.PI * 125000, Volume(dome), 1e-6, "a post 40 high and half a ball");

        // Both rims of a post 120 high: a rod with two ball ends. Of a post 100 high: a ball, one face.
        var tall = Post(50, 120);
        var rod = b.Fillet(tall, new[] { Rim(tall, 120, 50), Rim(tall, 0, 50) }, 50);
        K.Check(rod, "the rod");
        Assert.Equal("Cylinder Sphere Sphere", Faces(rod));
        Assert.Near(Math.PI * 2500 * 20 + 4.0 / 3 * Math.PI * 125000, Volume(rod), 1e-6, "a post 20 high and a whole ball");
        var square = Post(50, 100);
        var ball = b.Fillet(square, new[] { Rim(square, 100, 50), Rim(square, 0, 50) }, 50);
        K.Check(ball, "the ball");
        Assert.Equal("Sphere", Faces(ball));
        Assert.Near(4.0 / 3 * Math.PI * 125000, Volume(ball), 1e-6, "a ball");
        // Of a post 90 high the two rounds would run into each other.
        Assert.True(Assert.Throws<KernelException>(() => b.Fillet(post, new[] { Rim(post, 90, 50), Rim(post, 0, 50) }, 50)).Message.Contains("does not fit"), "two domes on a post too short for them");
    }

    /// <summary>
    /// The radius of a circle drawn by hand is shown to two places while it is drawn (50.4993 reads 50.5), so that
    /// is what gets typed for the round. A size within 0.005 mm of the rim's radius, and within a thousandth of it,
    /// is the rim's radius: the same dome, to the last digit. Outside that it is what was typed.
    /// </summary>
    [Test]
    public static void ASizeThatReadsAsTheRadiusIsTheRadius()
    {
        var b = K.Brep;
        var post = Post(50, 90);
        double dome = Volume(b.Fillet(post, new[] { Rim(post, 90, 50) }, 50));
        foreach (double typed in new[] { 49.9951, 49.9999, 50.0001, 50.0049 })
        {
            var made = b.Fillet(post, new[] { Rim(post, 90, 50) }, typed);
            Assert.Equal("Cylinder Plane Sphere", Faces(made), $"typed {typed}");
            Assert.Equal(dome, Volume(made), $"typed {typed}: the dome of 50");
        }
        // A circle drawn by hand, 50.49933807295307 in radius, rounded by the "50.5" it read.
        double r = 50.49933807295307;
        var drawn = Post(r, 87.9);
        var igloo = b.Fillet(drawn, new[] { Rim(drawn, 87.9, r) }, 50.5);
        K.Check(igloo, "the igloo");
        Assert.Equal("Cylinder Plane Sphere", Faces(igloo));
        Assert.Near(Math.PI * r * r * (87.9 - r) + 2.0 / 3 * Math.PI * r * r * r, Volume(igloo), 1e-6, "the dome of the post as it is, not of 50.5");

        // A little under: the flat top is still there, 0.2 across, and the round is a ring.
        var under = b.Fillet(post, new[] { Rim(post, 90, 50) }, 49.9);
        Assert.Equal("Cylinder Plane Plane Torus", Faces(under));
        // On a small rim "near" is a thousandth of the radius: 0.3 is 0.3, and 0.3003 is too much.
        var pin = Post(0.3, 2);
        Assert.Equal("Cylinder Plane Sphere", Faces(b.Fillet(pin, new[] { Rim(pin, 2, 0.3) }, 0.30002)));
        Assert.True(Assert.Throws<KernelException>(() => b.Fillet(pin, new[] { Rim(pin, 2, 0.3) }, 0.3004)).Message.Contains("past the middle"), "0.3004 on a rim of 0.3");
    }

    /// <summary>
    /// A round larger than the rim cannot be made by any kernel: a ball bigger than the post does not touch its
    /// side. It is refused in words that give the largest that fits, and the combined kernel does not go on to ask
    /// OpenCascade (whose answer to the dome itself, on the author's post of 18 Nov, was a body that passed as valid, was
    /// not one, and could not be hollowed).
    /// </summary>
    [Test]
    public static void ARoundPastTheMiddleIsRefusedForGood()
    {
        var b = K.Brep;
        var post = Post(50, 90);
        foreach (double typed in new[] { 50.006, 50.1, 60, 500 })
        {
            var refusal = Assert.Throws<KernelException>(() => b.Fillet(post, new[] { Rim(post, 90, 50) }, typed));
            Assert.True(Blend.CannotBe(refusal) && refusal.Message.Contains("The largest that fits there is 50 mm") && refusal.Message.Contains("a dome"), $"typed {typed}: {refusal.Message}");
        }
        var cut = Assert.Throws<KernelException>(() => b.Chamfer(post, new[] { Rim(post, 90, 50) }, 51));
        Assert.True(Blend.CannotBe(cut) && cut.Message.Contains("The chamfer does not fit") && cut.Message.Contains("to a point"), cut.Message);
        // A round that is merely too large for something else is not refused for good.
        var tube = b.Boolean(BooleanOp.Subtract, post, new[] { b.Cylinder(new Frame3d(new Vec3d(0, 0, -5), Vec3d.UnitX, Vec3d.UnitY), 10, 100) });
        Assert.False(Blend.CannotBe(Assert.Throws<KernelException>(() => b.Fillet(tube, new[] { Rim(tube, 90, 50) }, 50))), "a dome on a tube: the hole is in the way");

        if (!OcctKernel.TryCreate(out var occ, out _)) return;
        using var hybrid = new HybridKernel(occ!);
        var theirs = hybrid.Cylinder(Ground, 50, 90);
        var said = Assert.Throws<KernelException>(() => hybrid.Fillet(theirs, new[] { Rim(post, 90, 50) }, 50.1));
        Assert.True(said.Message.Contains("The largest that fits there is 50 mm"), "the combined kernel says the same: " + said.Message);
        var dome = hybrid.Fillet(theirs, new[] { Rim(post, 90, 50) }, 50.004);
        Assert.True(((HybridShape)dome).IsNative, "the dome is the Tarazed kernel's own");
    }

    /// <summary>
    /// The dome hollowed from its foot: the wall is the dome less a dome smaller by the wall, on a post as much
    /// narrower. Up to 49 of the 50.
    /// </summary>
    [Test]
    public static void ADomeIsHollowed()
    {
        var b = K.Brep;
        var post = Post(50, 90);
        var dome = b.Fillet(post, new[] { Rim(post, 90, 50) }, 50);
        foreach (double wall in new[] { 0.5, 2, 10, 25, 49 })
        {
            var shell = b.Shell(dome, new[] { Foot(dome) }, wall);
            K.Check(shell, $"wall {wall}");
            double r = 50 - wall;
            Assert.Near(Volume(dome) - (Math.PI * r * r * 40 + 2.0 / 3 * Math.PI * r * r * r), Volume(shell), 1e-6, $"wall {wall}");
        }
    }

    /// <summary>
    /// A pin straight up through the roof of a hollowed dome, 22 mm from the pole's axis, is cut by the Tarazed kernel
    /// itself, and every pole edge of the dome joins its neighbours on its face's map (the kernel's own check says
    /// so now: a loop that comes to a pole at one u and leaves it at another cannot be walked round, and no cut
    /// could be made anywhere in such a face. The author's igloo, where hollowing moved the end of the dome's seam and
    /// left the pole edge behind, is in the Core tests as a design file).
    /// </summary>
    [Test]
    public static void AHollowedDomesRoofIsCutThrough()
    {
        var b = K.Brep;
        var post = Post(50, 90);
        var dome = b.Fillet(post, new[] { Rim(post, 90, 50) }, 50);
        var hollow = b.Shell(dome, new[] { Foot(dome) }, 5);
        K.Check(hollow, "the hollowed dome");
        Assert.True(((BrepShape)hollow).Edges().Count(e => e.IsDegenerate) >= 2, "the two domes have their poles");
        var pin = b.Cylinder(new Frame3d(new Vec3d(20, 10, 50), Vec3d.UnitX, Vec3d.UnitY), 3, 60);
        var cut = b.Boolean(BooleanOp.Subtract, hollow, new[] { pin });
        K.Check(cut, "the dome with a hole in its roof");
        double taken = Volume(hollow) - Volume(cut);
        Assert.True(taken > Math.PI * 9 * 5 && taken < Math.PI * 9 * 8, $"the hole takes the wall's thickness, a little more on the slope: {taken:0.###} mm³");
    }

    /// <summary>
    /// An igloo with a bored doorway: a post rounded over into a dome, a round hole bored into its side, and the
    /// whole hollowed, the hole's wall becoming a tube that stands in from the shell. The seam of the hole's wall
    /// runs from the dome to the hole's flat end, with one other face at each end and nothing to hold either off
    /// the line it was on; hollowing was refused all the same ("a face's seam would no longer be one of its
    /// surface's own lines"), each end having been stepped a little to one side. The hollowed igloo is the dome
    /// less the dome 5 mm smaller, the doorway's hole and tube set against each other exactly.
    /// </summary>
    [Test]
    public static void AnIglooWithABoredDoorwayIsHollowed()
    {
        var b = K.Brep;
        var post = Post(50, 90);
        var dome = b.Fillet(post, new[] { Rim(post, 90, 50) }, 50);
        foreach (double from in new[] { -80.0, 20.0 })
        {
            // (From the far side, and from the side where the dome's own seam is, which the doorway then crosses.)
            var doorway = b.Cylinder(new Frame3d(new Vec3d(from, 0, 45), Vec3d.UnitY, Vec3d.UnitZ), 12, 60);
            var open = b.Boolean(BooleanOp.Subtract, dome, new[] { doorway });
            K.Check(open, $"the dome with its doorway, from {from}");
            var igloo = b.Shell(open, new[] { Foot(open) }, 5);
            K.Check(igloo, $"the igloo, from {from}");
            // The same body made the long way: the dome with its doorway, less that body made 5 mm smaller
            // all round (the inner dome less a doorway 5 mm wider and longer).
            var inner = b.Fillet(b.Cylinder(Ground, 45, 85), new[] { Rim(b.Cylinder(Ground, 45, 85), 85, 45) }, 45);
            double start = from < 0 ? from : from - 5;
            var wider = b.Cylinder(new Frame3d(new Vec3d(start, 0, 45), Vec3d.UnitY, Vec3d.UnitZ), 17, 65);
            var core = b.Boolean(BooleanOp.Subtract, inner, new[] { wider });
            Assert.Near(Volume(open) - Volume(core), Volume(igloo), 1e-3, $"the shell's volume, from {from}");
        }
    }

    /// <summary>
    /// A dome whose pole edge is not drawn where its neighbours arrive and leave on the face's map (as a body read
    /// from a file may have it: drawn a little to one side here, and left out altogether) is still cut in two by a
    /// plane. Combining bodies has put such an edge right since v131; cutting by a plane walked the face's outline
    /// as it stood and stopped at the pole ("a cut leads nowhere").
    /// </summary>
    [Test]
    public static void ADomeWithItsPoleEdgeDrawnApartIsCutByAPlane()
    {
        var b = K.Brep;
        var post = Post(50, 90);
        var dome = (BrepShape)b.Fillet(post, new[] { Rim(post, 90, 50) }, 50);
        foreach (bool leftOut in new[] { false, true })
        {
            int spoiled = 0;
            var faces = dome.Solids[0].Faces.Select(f => f.Surface is not SphereSurface ? f : new Face(f.Surface, f.Sense, f.Loops.Select(l => new Loop(l.Coedges.SelectMany(c =>
            {
                if (!c.Edge.IsDegenerate) return new[] { c };
                spoiled++;
                if (leftOut) return Array.Empty<Coedge>();
                Vec2d from = c.Pcurve.At(c.Edge.T0), to = c.Pcurve.At(c.Edge.T1);
                var along = (to - from) / (c.Edge.T1 - c.Edge.T0);
                return new[] { new Coedge(c.Edge, c.Forward, new Line2(from + new Vec2d(0.05, 0) - along * c.Edge.T0, along)) };
            }).ToList())).ToList())).ToList();
            Assert.Equal(1, spoiled, "the dome has one pole edge");
            var body = new BrepShape(b, new List<Solid> { new Solid(faces) });
            var (one, other) = b.Split(body, new Plane3d(new Vec3d(10, 0, 0), Vec3d.UnitX));
            string how = leftOut ? "left out" : "drawn to one side";
            Assert.True(one != null && other != null, $"two pieces, the pole edge {how}");
            K.Check(one!, $"the one piece, the pole edge {how}");
            K.Check(other!, $"the other piece, the pole edge {how}");
            Assert.Near(Volume(dome), Volume(one!) + Volume(other!), 1e-6, $"the two pieces together, the pole edge {how}");
        }
    }

    /// <summary>
    /// The same with a straight cut: a post chamfered 50 ends in a point, a cone 50 high on a post 40 high. With two
    /// distances, 50 across the top and 20 down the side, a cone 20 high on a post 70 high.
    /// </summary>
    [Test]
    public static void APostChamferedAsLargeAsItIsEndsInAPoint()
    {
        var b = K.Brep;
        var post = Post(50, 90);
        var point = b.Chamfer(post, new[] { Rim(post, 90, 50) }, 50);
        K.Check(point, "the point");
        Assert.Equal("Cone Cylinder Plane", Faces(point));
        Assert.Near(Math.PI * 2500 * 40 + Math.PI * 2500 * 50 / 3, Volume(point), 1e-6, "a post 40 high and a cone 50 high");
        // (Which of the two distances lies on the top is the kernel's to say; one of the two ways is the low cone.)
        var low = new[] { b.Chamfer(post, new[] { Rim(post, 90, 50) }, 50, 20), b.Chamfer(post, new[] { Rim(post, 90, 50) }, 20, 50) }.Single(s => Faces(s) == "Cone Cylinder Plane");
        K.Check(low, "the low point");
        Assert.Near(Math.PI * 2500 * 70 + Math.PI * 2500 * 20 / 3, Volume(low), 1e-6, "a post 70 high and a cone 20 high");
    }

    /// <summary>
    /// An inside rim: a hole of radius 10 sunk 25 into a block, the rim of its floor rounded 10. The floor is gone
    /// and the hole ends in half a ball, what a ball-nosed cutter leaves. The round adds what lies between the
    /// hole's last 10 and that half ball.
    /// </summary>
    [Test]
    public static void AHolesFloorRoundedAsLargeAsTheHoleIsABallEnd()
    {
        var b = K.Brep;
        var block = b.Box(new Frame3d(new Vec3d(-30, -30, 0), Vec3d.UnitX, Vec3d.UnitY), 60, 60, 40);
        var holed = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(new Frame3d(new Vec3d(0, 0, 15), Vec3d.UnitX, Vec3d.UnitY), 10, 40) });
        var made = b.Fillet(holed, new[] { Rim(holed, 15, 10) }, 10);
        K.Check(made, "the ball-ended hole");
        Assert.Equal(1, ((BrepShape)made).Faces.Count(f => f.Surface is SphereSurface), "the hole's end is a ball");
        Assert.Equal(6, ((BrepShape)made).Faces.Count(f => f.Surface is PlaneSurface), "the floor is gone: only the block's six faces are flat");
        Assert.Near(60 * 60 * 40 - (Math.PI * 100 * 15 + 2.0 / 3 * Math.PI * 1000), Volume(made), 1e-6, "the block less a hole 15 deep and half a ball");
        var refusal = Assert.Throws<KernelException>(() => b.Fillet(holed, new[] { Rim(holed, 15, 10) }, 10.2));
        Assert.True(Blend.CannotBe(refusal) && refusal.Message.Contains("a ball end"), refusal.Message);
    }

    /// <summary>
    /// A rim between a flat top and a sloping side: a cone 50 at the foot and 30 at the top, 40 high. The largest
    /// round is not the rim's radius there but the radius of the ball that touches the side and passes through the
    /// middle of the top: 30 times the tangent of half the corner's angle, 48.54. It leaves the cone up to where
    /// the ball touches it (13.17 up, 43.42 out) and a cap of that ball.
    /// </summary>
    [Test]
    public static void AConesTopRoundedAway()
    {
        var b = K.Brep;
        var cone = b.Cone(Ground, 50, 30, 40);
        double slope = Math.Atan2(20, 40), corner = Math.PI / 2 + slope, largest = 30 * Math.Tan(corner / 2);
        Assert.Near(48.54101966249685, largest, 1e-9);
        var made = b.Fillet(cone, new[] { Rim(cone, 40, 30) }, largest);
        K.Check(made, "the cone with its top rounded away");
        Assert.Equal("Cone Plane Sphere", Faces(made));
        // The ball touches the side 30 along it from the rim.
        double z = 40 - 30 * Math.Cos(slope), r = 30 + 30 * Math.Sin(slope), below = Math.PI * z / 3 * (2500 + 50 * r + r * r);
        double centre = 40 - largest, h = largest - (z - centre), cap = Math.PI * h * h * (3 * largest - h) / 3;
        Assert.Near(below + cap, Volume(made), 1e-6, "the cone below the ball and the ball's cap");
        var refusal = Assert.Throws<KernelException>(() => b.Fillet(cone, new[] { Rim(cone, 40, 30) }, largest + 1));
        Assert.True(Blend.CannotBe(refusal) && refusal.Message.Contains("48.541 mm"), refusal.Message);
    }
}
