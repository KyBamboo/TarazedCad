using System.Reflection;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Bodies as designs give them, not as tests build them: with a sketch solver's last digits in every corner and
/// direction, and with rounds that end on a round wall. (All of it from one design, "3 Shell": a round cup with a
/// box on its side whose five outer edges are rounded. The join that made the body, and then the rounds, went to
/// OpenCascade, whose result had a hole in its mesh.)
/// </summary>
public static class SketchNoiseTests
{
    private const double R = 70.85, Reach = 104.24, Half = 25.4, Top = 31.75, Round = 4.318;

    /// <summary>A round post with a box on its side: the box's top is below the post's, so the post's wall goes on above and beside the box.</summary>
    private static BrepShape Post()
    {
        var post = K.Brep.Cylinder(Frame3d.XY, R, 45.45);
        var box = K.Brep.Box(new Frame3d(new Vec3d(-Reach, -Half, 0), Vec3d.UnitX, Vec3d.UnitY), 44, 2 * Half, Top);
        return (BrepShape)K.Brep.Boolean(BooleanOp.Union, post, new[] { box });
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-3;
    /// <summary>The box's outer edges: the top one across the front (0), the two top ones that run to the wall (1 at −y, 2 at +y), the two upright ones (3 at −y, 4 at +y).</summary>
    private static List<int> Outer(BrepShape body, params int[] which)
    {
        var want = new List<Func<Vec3d, bool>>
        {
            m => Near(m.Z, Top) && Near(m.X, -Reach),
            m => Near(m.Z, Top) && Near(m.Y, -Half) && m.X < -R + 5,
            m => Near(m.Z, Top) && Near(m.Y, Half) && m.X < -R + 5,
            m => Near(m.X, -Reach) && Near(m.Y, -Half),
            m => Near(m.X, -Reach) && Near(m.Y, Half),
        };
        return which.SelectMany(i => BlendCases.Pick(body, want[i])).ToList();
    }

    private static double Removed(Shape body, Shape made) => K.Brep.MassProperties(body).Volume - K.Brep.MassProperties(made).Volume;

    /// <summary>
    /// What a round along a top edge that runs to the wall takes off, worked out apart from the kernel: the sliver
    /// between the square corner and the round (as wide and as deep as the radius), as long at each distance from
    /// the side as it is from the box's front to the wall there.
    /// </summary>
    private static double SliverToTheWall()
    {
        const int n = 200000;
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            // (The sliver's depth has an upright tangent at the side face: stepped evenly in angle, not in distance.)
            double a = (i + 0.5) / n * Math.PI / 2, t = Round * (1 - Math.Cos(a));
            double deep = Round - Math.Sqrt(Math.Max(0, Round * Round - (Round - t) * (Round - t)));
            sum += deep * (Reach - Math.Sqrt(R * R - (Half - t) * (Half - t))) * Round * Math.Sin(a);
        }
        return sum * Math.PI / 2 / n;
    }

    [Test]
    public static void ARoundThatEndsOnARoundWallIsCutOffByTheWall()
    {
        var body = Post();
        // One edge: its tool runs through the wall and is cut off by the wall's own surface, so the round ends on
        // the wall exactly. The two sides are mirror images and come out the same.
        var left = K.Brep.Fillet(body, Outer(body, 1), Round);
        var right = K.Brep.Fillet(body, Outer(body, 2), Round);
        K.Check(left, "round to the wall");
        Assert.Equal(8, K.Brep.FaceCount(left));
        // (The edge the round ends in on the wall is where two cylinders cross, a fitted curve: the measured volume
        // is that much less sharp than where every edge is a line or a circle.)
        Assert.Near(SliverToTheWall(), Removed(body, left), 2e-4);
        Assert.Near(Removed(body, left), Removed(body, right), 1e-7);
        // Both: neither is in the other's way.
        var both = K.Brep.Fillet(body, Outer(body, 1, 2), Round);
        K.Check(both, "both rounds to the wall");
        Assert.Near(2 * Removed(body, left), Removed(body, both), 1e-6);
    }

    [Test]
    public static void RoundsThatMeetAtACornerAndEndOnARoundWall()
    {
        var body = Post();
        // All five: three edges meet in each of the box's two outer top corners (a ball corner each), and two of
        // them run on to the wall.
        var all = K.Brep.Fillet(body, Outer(body, 0, 1, 2, 3, 4), Round);
        K.Check(all, "five rounds");
        Assert.Equal(14, K.Brep.FaceCount(all));
        Assert.Near(732.42883, Removed(body, all), 1e-3);
        // Fewer of them, so that two meet at a corner in a mitre and one of the two runs to the wall. (The mitre
        // is a plane at a slant, and the face each tool leaves in it has to be known for one plane with the next
        // tool's: by where the faces lie, not by the corners of the boxes round them.)
        foreach (var (which, removed) in new[] { (new[] { 1, 0 }, 346.56547), (new[] { 1, 3 }, 270.34113), (new[] { 1, 2, 0 }, 489.86603), (new[] { 2, 0, 3 }, 465.88756), (new[] { 1, 0, 3, 4 }, 587.16896) })
        {
            var some = K.Brep.Fillet(body, Outer(body, which), Round);
            K.Check(some, "rounds " + string.Join(",", which));
            Assert.Near(removed, Removed(body, some), 1e-3, "rounds " + string.Join(",", which));
        }
        // The same as chamfers: flat tools, ended by the wall the same way.
        var cut = K.Brep.Chamfer(body, Outer(body, 0, 1, 2, 3, 4), 3);
        K.Check(cut, "five chamfers");
    }

    [Test]
    public static void TheRoundsOfADesignWithASketchsLastDigitsInIt()
    {
        var body = ShellThreeBody.Load();
        K.Check(body, "the body as the design gave it");
        // As the design has them. (Where a tool's round lies against a flat face of the body along a line, an edge
        // of the body that crosses the line only touches the round, and is found to meet it two ten-thousandths of
        // a millimetre to either side of the tool's own corner there. The corner is the place.)
        var made = K.Brep.Fillet(body, ShellThreeBody.Rounded, ShellThreeBody.Radius);
        K.Check(made, "the design's rounds");
        Assert.Equal(K.Brep.FaceCount(body) + 7, K.Brep.FaceCount(made));
        Assert.Near(732.4326, Removed(body, made), 1e-3);
        // And every way of choosing some of the five.
        for (int some = 1; some < 31; some++)
        {
            var edges = ShellThreeBody.Rounded.Where((_, i) => (some >> i & 1) != 0).ToList();
            K.Check(K.Brep.Fillet(body, edges, ShellThreeBody.Radius), "rounds " + string.Join(",", edges));
        }
    }

    [Test]
    public static void FacesInOnePlaneToWithinASketchsLastDigitsAreJoinedAsOne()
    {
        // Two blocks side by side, the second drawn a hundred thousand millionth of a turn askew (4.3e-11, what
        // two pieces of one sketch line differed by) and a millionth of a micron out of place. Their tops, bottoms
        // and sides are one plane each to within anything that can be measured, and the join has six faces.
        const double askew = 4.3e-11;
        var first = K.Brep.Box(Frame3d.XY, 50, 50, 30);
        var frame = new Frame3d(new Vec3d(50 - 2e-9, 1e-9, -1e-9), new Vec3d(1, askew, askew).Normalized(), new Vec3d(-askew, 1, askew).Normalized());
        var second = K.Brep.Box(frame, 20, 50, 30);
        var joined = K.Brep.Boolean(BooleanOp.Union, first, new[] { second });
        K.Check(joined, "joined");
        Assert.Equal(6, K.Brep.FaceCount(joined));
        Assert.Near(70 * 50 * 30, K.Brep.MassProperties(joined).Volume, 1e-3);
        // The same with the faces at a slant to the axes, where the box round a face has corners far off its plane.
        var turn = Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.7);
        var slanted = K.Brep.Boolean(BooleanOp.Union, K.Brep.Transform(first, turn), new[] { K.Brep.Transform(second, turn) });
        K.Check(slanted, "joined at a slant");
        Assert.Equal(6, K.Brep.FaceCount(slanted));
        // Planes that do differ, by a thousandth of a millimetre, are still two: the join keeps the step.
        var off = K.Brep.Box(new Frame3d(new Vec3d(50, 0, 0.001), Vec3d.UnitX, Vec3d.UnitY), 20, 50, 30);
        var stepped = K.Brep.Boolean(BooleanOp.Union, first, new[] { off });
        K.Check(stepped, "joined with a step");
        Assert.Equal(10, K.Brep.FaceCount(stepped), "a face a thousandth of a millimetre out of the plane is not in it");
    }

    [Test]
    public static void AnArcThatPassesAPoleByAHairIsStillALineOfTheMap()
    {
        // A ball's meridian from its rim to its pole is a straight line of the ball's map (u fixed, v from 0 to a
        // quarter turn). Tipped a hundred thousand millionth of a turn it passes the pole by that much, and its u
        // swings round as it goes by; it is the same arc to within any tolerance, and is traced as the same line.
        var ball = new SphereSurface(Vec3d.Zero, Vec3d.UnitX * 5, Vec3d.UnitY * 5, Vec3d.UnitZ * 5);
        foreach (double tip in new[] { 0, 4.3e-11, -4.3e-11 })
        {
            var up = new Vec3d(0, tip, 1).Normalized();
            var arc = new Ellipse3(Vec3d.Zero, Vec3d.UnitX * 5, up * 5);
            var trace = PlaneSplit.Pcurve(ball, arc, 0, Math.PI / 2, new Vec2d(0, Math.PI / 4));
            Assert.True(trace is Line2, $"tipped by {tip}: traced as {trace.GetType().Name}");
            var end = trace.At(Math.PI / 2);
            Assert.Near(0, Vec3d.Distance(ball.At(end.X, end.Y), arc.At(Math.PI / 2)), 1e-8);
        }
        // An arc that is not a meridian stays what it is.
        var slant = new Ellipse3(Vec3d.Zero, Vec3d.UnitX * 5, new Vec3d(0, 0.3, 1).Normalized() * 5);
        Assert.True(PlaneSplit.Pcurve(ball, slant, 0, 1, new Vec2d(0.1, 0.5)) is not Line2, "a slanted arc is no line of the map");
    }

    /// <summary>OpenCascade, except that the body its fillet returns is reported inside out (a negative volume), as its own fillet did report for an edge of the design above.</summary>
    public class InsideOut : DispatchProxy
    {
        public IGeometryKernel Inner = null!;
        public bool Lie;
        private Shape? _made;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            object? result;
            try { result = method!.Invoke(Inner, args); }
            catch (TargetInvocationException e) when (e.InnerException != null) { throw e.InnerException; }
            if (method.Name == nameof(IGeometryKernel.Fillet)) _made = (Shape?)result;
            if (Lie && method.Name == nameof(IGeometryKernel.MassProperties) && ReferenceEquals(args![0], _made)) { var mp = (MassProperties)result!; return mp with { Volume = -mp.Volume }; }
            return result;
        }
    }

    [Test]
    public static void AnInsideOutBodyFromOpenCascadeIsRefused()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        var proxy = DispatchProxy.Create<IGeometryKernel, InsideOut>();
        ((InsideOut)(object)proxy).Inner = occ;
        using var k = new HybridKernel(proxy);
        // A body that is OpenCascade's own, so that the round is asked of it.
        var theirs = k.Deserialize(occ.Serialize(occ.Box(Frame3d.XY, 40, 30, 10)));
        var made = k.Fillet(theirs, new[] { 0 }, 2);
        Assert.True(k.MassProperties(made).Volume > 0);
        ((InsideOut)(object)proxy).Lie = true;
        var refused = Assert.Throws<KernelException>(() => k.Fillet(theirs, new[] { 0 }, 2));
        Assert.True(refused.Message.Contains("inside out"), refused.Message);
    }

    // ---- the design "Still messed up": a post with a block run into it, the block's five outer edges rounded ----

    /// <summary>
    /// The body of the design "Still messed up" before its round, as the Tarazed kernel wrote it out: a round post
    /// (33.07 across its radius, 36.28 high) with a block 22.43 high run into its side, drawn in one sketch as a
    /// circle and a rectangle whose two far corners lie on the circle. The post was extruded from the two parts
    /// the rectangle cuts the circle into, so its wall closes on itself (its seam) exactly on the upright line
    /// where one side of the block ends; and the block's sides are a million millionth of a turn off square.
    /// </summary>
    private static BrepShape StillMessedUp() => (BrepShape)K.Brep.Deserialize(Convert.FromBase64String(StillMessedUpData));
    private const string StillMessedUpData =
        "H4sIAAAAAAAEA71Xy27jMAz8F51lQ5Sol+/9isCHbOouAgRtkKRFi6L/vpBEOU78TJvtLYjpITkkh/QnW++b9z+HZs8q4OytOZy2m+bIqtWqkLYEjRqNs8opobXjBbjSGQdoPABocFJzUfMLW+mdRM" +
        "M7lspZD2aBoVGopEUuZYlqKawypXRXxlPxtuDGlcIhovfWOmeM78ZsrJRoKOi+5SURwlnioW/Z4SFjTkQwgJusa842r4e3WJpPdmIVa3a77f7YMM5eWLUqfOm00yCtVyC88PqhAMFtqZXy0kjvPFqt" +
        "TPxX1JytWbVSqhTGSJRKeylBGi7isz+sWgk+8LT+4sn5bvscPO+D506fTNWePUZUwaFF+UEKVPUfpvGDAKiIPwxghMep/g3F61M5AtQvSJ6xDFOgKL30XigQ6AVKxVVpPXiwzgvrMYwvdc1Q9Rd1fH" +
        "YmeKFsaZWRXjlpnQIp+XBX9XEHZiPjdnMQ2gDyAkslrDFaKa1RG2HxoQBY7GxgbLMzcdHDNxOfGyfU8P7kT5A0Hnef64H0u3Hfu45d7JtqWXPWPP4lVdywSnB2EqxSpUXn0INGh16it5ydgFWudGC1" +
        "BNRe2dDq7E3El96AVRDaexP3YMAIUMCqGFqyCwsy/HNpRwbBNopSspXJVpGtTHHJUitUyoCW4NEgToUVvAZQglCTEEMZh9woDiSQ4HAwN5GcZTt9YRcSF+lAAFZpwjJDNjrhGLIJvJ/9EY5JNoJs3I" +
        "VNh2/CsmTnL+wIi/LLNkAN0C8eOXUEBjCEZlNkrRGVjdDIZagwsApD8x1fD0/rdDClxbj52G2fH5vD765lHvr2asD3u3Xc0eE6CKMf5OudVSug3x/x/64iXr+Rd+zyt6Zvge7qCZi3qB+neLvnQzfe" +
        "ZRqWORjRr284GdHbkN4tQjbnORQwi+RIOUI3vuy2j/F4/2THqGDH5vnYsOp0eG0427287OlpE58+5Sd7VvXuutQxYUvFHglz00QNmHyrp7DnrQl1BpH8DiAqgjytd8cmHqIDCeQGvk4i+Z94taPT0m" +
        "nlHA7mgTN5nGt2HYGeC35Azy+ZrOM1dowVoSpTQgvK/P27d/zLoeZj3w1t3c0MX4vkg87fxeLRerdz3pecQe3x3T9kW0fudkd9GSFHi0Wk/jq3hOS5JYYGPw1OetIO/q93RNu/ajLYuZYZVik/U4Gg" +
        "aPkr6ixL4Xh4YnmMWmo6F/74QMPcq4UutbXorPfaS60cPBTx46cbR0sKTpIy18nDpISTZ1K7R1iZVctxVlIdJoT2HGlc7GcC9CQBcxN2hu3uriS6V43fqe5I/gsWTV7N1zJPlH+HADNJQNo817i/Ps" +
        "R0E6S5GSf2/+o6NeiE+3sJO7XCTZ7upex1/fUP7ooaIa0VAAA=";

    private const double PostR = 33.06624235922126, BlockFront = -68.08444997788669, BlockHalf = 18.868146914, BlockTop = 22.43;

    /// <summary>The block's five outer edges on such a body: three along its top, two upright at its front.</summary>
    private static List<int> BlockEdges(BrepShape body) => BlendCases.Pick(body, m =>
    {
        bool top = Math.Abs(m.Z - BlockTop) < 1e-3, front = Math.Abs(m.X - BlockFront) < 1e-2, side = Math.Abs(Math.Abs(m.Y) - BlockHalf) < 1e-2;
        return (top && front) || (top && side) || (front && side);
    });

    /// <summary>The same post and block from round numbers; <paramref name="skew"/> puts the block out of square first.</summary>
    private static BrepShape PostAndBlock(Mat4d? skew = null, double to = -20)
    {
        var post = K.Brep.Cylinder(Frame3d.XY, PostR, 36.28);
        Shape block = K.Brep.Box(new Frame3d(new Vec3d(BlockFront, -BlockHalf, 0), Vec3d.UnitX, Vec3d.UnitY), to - BlockFront, 2 * BlockHalf, BlockTop);
        if (skew is { } m) block = K.Brep.Transform(block, m);
        return (BrepShape)K.Brep.Boolean(BooleanOp.Union, post, new[] { block });
    }

    /// <summary>
    /// The design's own body is rounded by the Tarazed kernel at every radius the block has room for, to the figure
    /// the same block gives when it is drawn from round numbers. (It was not: the ball that shapes a corner was
    /// placed by the block's edges, which are not quite square to each other, and stood a few million millionths
    /// of a millimetre through a face it should only touch. The round then went to OpenCascade.)
    /// </summary>
    [Test]
    public static void ABlockWhoseRoundEndsOnThePostsSeamIsRounded()
    {
        var body = StillMessedUp();
        var clean = PostAndBlock();
        var edges = BlockEdges(body);
        Assert.Equal(5, edges.Count);
        Assert.RelNear(K.Brep.MassProperties(clean).Volume, K.Brep.MassProperties(body).Volume, 1e-8, "the design's body is the post and block");
        foreach (double radius in new[] { 0.1, 0.5, 2.38, 8, 18.8 })
        {
            var made = K.Brep.Fillet(body, edges, radius);
            K.Check(made, $"rounded at {radius}");
            Assert.RelNear(Removed(clean, K.Brep.Fillet(clean, BlockEdges(clean), radius)), Removed(body, made), 1e-6, $"what a round of {radius} takes off");
        }
        // With OpenCascade behind it, the Tarazed kernel still does this itself.
        if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) return;
        using var both = new HybridKernel(occ);
        var theirs = both.Fillet(both.Deserialize(K.Brep.Serialize(body)), edges, 2.38);
        Assert.True(theirs is HybridShape { IsNative: true }, "rounded by the Tarazed kernel, not handed on");
    }

    /// <summary>
    /// Blocks a little out of square are rounded like square ones. Each block is sheared by a different few parts
    /// in a hundred thousand million (or in ten thousand million) before it is joined to the post: in its own
    /// plane, as a sketch's solver leaves a rectangle, and out of it, as a body turned by a feature is. Rounds of
    /// three sizes; what each takes off is what it takes off the square block.
    /// </summary>
    [Test]
    public static void BlocksALittleOutOfSquareAreRoundedLikeSquareOnes()
    {
        var clean = PostAndBlock();
        var radii = new[] { 0.5, 2.38, 7.0 };
        var square = radii.Select(r => Removed(clean, K.Brep.Fillet(clean, BlockEdges(clean), r))).ToList();
        foreach (var (amount, flat, seeds) in new[] { (1e-11, true, 6), (1e-10, true, 6), (1e-11, false, 6) })
            for (int seed = 1; seed <= seeds; seed++)
            {
                var random = new Random(seed);
                double N() => (2 * random.NextDouble() - 1) * amount;
                var skew = flat ? new Mat4d(1, N(), 0, 0, N(), 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1) : new Mat4d(1, N(), N(), 0, N(), 1, N(), 0, N(), N(), 1, 0, 0, 0, 0, 1);
                var body = PostAndBlock(skew);
                var edges = BlockEdges(body);
                Assert.Equal(5, edges.Count);
                for (int i = 0; i < radii.Length; i++)
                {
                    string what = $"{(flat ? "in its plane" : "every way")} by {amount}, draw {seed}, radius {radii[i]}";
                    var made = (BrepShape)K.Brep.Fillet(body, edges, radii[i]);
                    Assert.True(K.Brep.IsValid(made, out var problem), what + ": " + problem);
                    Assert.RelNear(square[i], Removed(body, made), 1e-6, what);
                }
            }
    }

    /// <summary>
    /// OpenCascade's fillet leaves the body it is given as it was. (It did not always: rounding the design's block
    /// at 18 mm, the body that went in came out 6 mm³ larger, and that body is the one the design goes on with
    /// when the round is refused. The fillet and the chamfer now work on a copy.)
    /// </summary>
    [Test]
    public static void OpenCascadesFilletLeavesTheBodyItIsGivenAlone()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        var body = StillMessedUp();
        var edges = BlockEdges(body);
        foreach (double radius in new[] { 2.38, 18.0 })
        {
            var given = occ.Deserialize(K.Brep.ToOpenCascade(body));
            double before = occ.MassProperties(given).Volume;
            try { occ.Fillet(given, edges, radius); } catch (KernelException) { }
            Assert.Equal(before, occ.MassProperties(given).Volume, $"the body given, after a round of {radius}");
            try { occ.Chamfer(given, edges, radius); } catch (KernelException) { }
            Assert.Equal(before, occ.MassProperties(given).Volume, $"the body given, after a chamfer of {radius}");
        }
    }

    /// <summary>
    /// The design's body hollowed, open at the bottom and at the top: the wall is what is left of the body when
    /// the post and the block, each smaller by the wall all round, are taken out of it. (The Tarazed kernel declined
    /// it: "a face's seam would no longer be one of its surface's own lines". The post's wall closes on itself
    /// along the upright line where the block's side ends. Hollowed, the block's side moves in beside the post's
    /// wall and the corner where they meet goes a little way round the post; the seam's other end, up on the post's
    /// top, stayed where it was, and the seam would have had to cross the wall on a slant. That end now follows.)
    /// </summary>
    [Test]
    public static void AHollowedPostTakesItsSeamWithTheBlocksSide()
    {
        var body = StillMessedUp();
        double whole = K.Brep.MassProperties(body).Volume, high = 36.28;
        int Level(double z) => body.Faces.ToList().FindIndex(f => f.Surface is PlaneSurface p && Math.Abs(p.O.Z - z) < 1e-9 && Math.Abs(Vec3d.Cross(p.X, p.Y).Normalized().Z) > 0.999);
        foreach (double wall in new[] { 0.4, 1.3, 2.5 })
            foreach (bool top in new[] { false, true })
            {
                string what = $"a wall of {wall}, open at the {(top ? "top" : "bottom")}";
                var made = K.Brep.Shell(body, new[] { Level(top ? high : 0) }, wall);
                K.Check(made, what);
                // What is taken out: the post and the block less the wall, through the open end.
                double from = top ? wall : 0;
                var post = K.Brep.Cylinder(new Frame3d(new Vec3d(0, 0, from), Vec3d.UnitX, Vec3d.UnitY), PostR - wall, (top ? high : high - wall) - from);
                var block = K.Brep.Box(new Frame3d(new Vec3d(BlockFront + wall, -BlockHalf + wall, from), Vec3d.UnitX, Vec3d.UnitY), -20 - (BlockFront + wall), 2 * (BlockHalf - wall), BlockTop - wall - from);
                double hollow = K.Brep.MassProperties(K.Brep.Boolean(BooleanOp.Union, post, new[] { block })).Volume;
                Assert.RelNear(whole - hollow, K.Brep.MassProperties(made).Volume, 1e-7, what);
            }
    }
}
