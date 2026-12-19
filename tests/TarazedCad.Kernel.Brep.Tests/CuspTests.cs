using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Rounds and chamfers on edges that end at a cusp: the place where a circle touches a straight side, and the face
/// between them narrows to nothing (v88). The shape is the sliver between a plate's corner and a circle of radius
/// 12 that touches both sides there, used two ways: raised on the plate as a horn (a column whose inner wall is
/// the circle, hollow side in), and cut out of the plate's bottom as a notch (what is left below is a plate with
/// its corner rounded, under a top whose corner is sharp).
///
/// At a tip of the sliver three faces meet: the plate's side, the round wall, which touches that side there
/// without crossing it, and a flat face (the plate's top beside the horn's foot, the horn's own top, the notch's
/// ceiling). The straight edge and the arc both end there, in one line. Until v88 the Tarazed kernel declined every
/// one of these ("a round that does not run out through the face at the end of the edge", "an edge ends on a face
/// that runs along it"): 15 of the 51 designs it still left to OpenCascade in the hunt were this shape.
///
/// What is right is worked out by hand in each test, with <see cref="Corner"/> for the piece a ball leaves in a
/// square corner, (1 - pi/4) r squared.
/// </summary>
public static class CuspTests
{
    private const double R = 12, Plate = 10, Top = 22, Ceiling = 4;
    private static Vec2d P(double x, double y) => new(x, y);
    /// <summary>The sliver: along the plate's lower side to where the circle touches it, back round the circle to where it touches the left side, and down that.</summary>
    private static Region2d Sliver => new(new Loop2d(new Curve2d[] {
        new LineSeg2d(P(0, 0), P(R, 0)), ArcSeg2d.FromCenterStartEnd(P(R, R), P(R, 0), P(0, R), false), new LineSeg2d(P(0, R), P(0, 0)) }));
    private static Shape Block => K.Brep.Box(Frame3d.XY, 60, 40, Plate);
    private static Shape Horn => K.Brep.Boolean(BooleanOp.Union, Block, new[] { K.Brep.Extrude(new PlanarProfile(Frame3d.XY, Sliver), Plate, Top) });
    private static Shape Notch => K.Brep.Boolean(BooleanOp.Subtract, Block, new[] { K.Brep.Extrude(new PlanarProfile(Frame3d.XY, Sliver), 0, Ceiling) });
    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
    private static double Corner(double r) => (1 - Math.PI / 4) * r * r;
    /// <summary>How far the middle of that corner piece is from either of its flat sides, as a share of r: 0.22336.</summary>
    private static readonly double Middle = (5.0 / 6 - Math.PI / 4) / (1 - Math.PI / 4);
    /// <summary>How wide the sliver is at a place x along a side from the corner: from the side to the circle.</summary>
    private static double Wide(double x) => R - Math.Sqrt(R * R - (R - x) * (R - x));
    /// <summary>What a cut takes along one straight side of the sliver, when its cross-section is taken only as far from the side as the sliver is wide: the cross-section's area out to a width m, summed along the side.</summary>
    private static double Along(Func<double, double> areaTo, double reach)
    {
        int n = 200000; double sum = 0;
        for (int i = 0; i <= n; i++)
        {
            double x = R * i / n;
            sum += areaTo(Math.Min(Wide(x), reach)) * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
        }
        return sum * R / n / 3;
    }
    /// <summary>The corner piece a ball of radius r leaves, out to a width m from one of its flat sides.</summary>
    private static double RoundTo(double m, double r) => r * m - Math.PI * r * r / 4 + 0.5 * ((r - m) * Math.Sqrt(r * r - (r - m) * (r - m)) + r * r * Math.Asin((r - m) / r));
    /// <summary>The corner a chamfer of size d takes, out to a width m from one of its sides.</summary>
    private static double CutTo(double m, double d) => d * m - 0.5 * m * m;

    /// <summary>
    /// The foot of the horn. The inside edge round it (plate's top against the horn's wall) runs on at each tip,
    /// without a kink, as the plate's own outside edge (plate's top against its side). A round cannot pass from
    /// the one kind to the other: each stops at the tip with a flat end, square to the edge (Rolling: End.Stops;
    /// Blend.Straight for the straight ones). Together the two flat ends at a tip are one fin-shaped face.
    /// </summary>
    [Test]
    public static void RoundTheFootOfAHorn()
    {
        var b = K.Brep;
        var body = Horn;
        double before = b.MassProperties(body).Volume;
        var foot = BlendCases.Pick(body, m => Near(m.Z, Plate) && Near(Math.Sqrt((m.X - R) * (m.X - R) + (m.Y - R) * (m.Y - R)), R));
        var sideX = BlendCases.Pick(body, m => Near(m.Z, Plate) && Near(m.Y, 0));
        var sideY = BlendCases.Pick(body, m => Near(m.Z, Plate) && Near(m.X, 0));
        var far = BlendCases.Pick(body, m => Near(m.Z, Plate) && (Near(m.X, 60) || Near(m.Y, 40)));
        Assert.Equal(1, foot.Count); Assert.Equal(1, sideX.Count); Assert.Equal(1, sideY.Count); Assert.Equal(2, far.Count);
        foreach (double r in new[] { 0.4, 1.5, 3.0 })
        {
            // The foot alone: the corner piece turned a quarter of the way round the circle's axis, its middle
            // 0.22336 r in from the wall; a ring and a flat end at each tip.
            var footOnly = b.Fillet(body, foot, r);
            K.Check(footOnly, $"the horn's foot rounded {r}");
            Assert.Near(before + Corner(r) * (R - Middle * r) * Math.PI / 2, b.MassProperties(footOnly).Volume, 1e-7, $"the horn's foot rounded {r}: volume");
            Assert.Equal(b.FaceCount(body) + 3, b.FaceCount(footOnly), $"the horn's foot rounded {r}: faces");
            // A side alone, from the far corner to the tip: the corner piece along its whole length, and a flat end at the tip.
            var side = b.Fillet(body, sideX, r);
            K.Check(side, $"the plate's top edge up to the horn rounded {r}");
            Assert.Near(before - Corner(r) * (60 - R), b.MassProperties(side).Volume, 1e-7, $"the plate's top edge up to the horn rounded {r}: volume");
            Assert.Equal(b.FaceCount(body) + 2, b.FaceCount(side), $"the plate's top edge up to the horn rounded {r}: faces");
            // All of the plate's top at once: the outside rounds take what they take on their own, the foot's round
            // adds what it adds on its own (they share nothing but the flat ends).
            var outside = b.Fillet(body, sideX.Concat(sideY).Concat(far).ToList(), r);
            var all = b.Fillet(body, foot.Concat(sideX).Concat(sideY).Concat(far).ToList(), r);
            K.Check(all, $"the whole top of the plate round the horn rounded {r}");
            Assert.Near(b.MassProperties(outside).Volume + Corner(r) * (R - Middle * r) * Math.PI / 2, b.MassProperties(all).Volume, 1e-7, $"the whole top of the plate round the horn rounded {r}: volume");
            // (One fin at each tip in place of the two flat ends: one face fewer each.)
            Assert.Equal(b.FaceCount(outside) + 1, b.FaceCount(all), $"the whole top of the plate round the horn rounded {r}: faces");
            if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) continue;
            using var closing = occ;
            var handed = occ.Deserialize(b.ToOpenCascade((BrepShape)all));
            Assert.True(occ.IsValid(handed, out var problem), $"rounded {r}: OpenCascade finds fault with the body ({problem})");
            Assert.RelNear(b.MassProperties(all).Volume, occ.MassProperties(handed).Volume, 1e-7, $"rounded {r}: volume as OpenCascade measures it");
            // OpenCascade's own round of the same five edges, where it makes one, is the same body.
            double? theirs = null;
            try { theirs = occ.MassProperties(occ.Fillet(occ.Deserialize(b.ToOpenCascade((BrepShape)body)), foot.Concat(sideX).Concat(sideY).Concat(far).ToList(), r)).Volume; } catch (KernelException) { }
            if (theirs is { } volume) Assert.RelNear(volume, b.MassProperties(all).Volume, 1e-6, $"rounded {r}: OpenCascade's own");
        }
    }

    /// <summary>
    /// One straight edge of the horn's top. The top is narrower than the cut near the tip, and beyond its round
    /// edge there is nothing: the tool reaches out past that edge and takes only what is there (Blend.Straight,
    /// where a face stops short at an outside edge). The round's face ends on the horn's wall, in a curve from the
    /// top down to the tip.
    /// </summary>
    [Test]
    public static void AnEdgeOfTheHornsTop()
    {
        var b = K.Brep;
        var body = Horn;
        double before = b.MassProperties(body).Volume;
        var edge = BlendCases.Pick(body, m => Near(m.Z, Top) && Near(m.Y, 0));
        Assert.Equal(1, edge.Count);
        foreach (double size in new[] { 0.5, 1.2, 2.5 })
        {
            var rounded = b.Fillet(body, edge, size);
            K.Check(rounded, $"an edge of the horn's top rounded {size}");
            Assert.RelNear(Along(m => RoundTo(m, size), size), before - b.MassProperties(rounded).Volume, 1e-6, $"an edge of the horn's top rounded {size}: what was taken");
            Assert.Equal(b.FaceCount(body) + 1, b.FaceCount(rounded), $"an edge of the horn's top rounded {size}: faces");
            var cut = b.Chamfer(body, edge, size);
            K.Check(cut, $"an edge of the horn's top chamfered {size}");
            Assert.RelNear(Along(m => CutTo(m, size), size), before - b.MassProperties(cut).Volume, 1e-6, $"an edge of the horn's top chamfered {size}: what was taken");
        }
    }

    /// <summary>
    /// One straight edge of the notch's ceiling: the underside of the plate's sharp corner where it hangs over
    /// the rounded corner below. The ceiling is narrower than the cut near the tip, and beyond its round edge the
    /// body below goes on. That part is carried on up into the tool (Blend.HeldBack, now for straight edges too),
    /// so the cut ends on the lower part's round wall carried on: it takes just what stands over the ceiling, the
    /// same amount as on the horn's top, by quite another way.
    /// </summary>
    [Test]
    public static void AnEdgeOfTheNotchsCeiling()
    {
        var b = K.Brep;
        var body = Notch;
        double before = b.MassProperties(body).Volume;
        var edge = BlendCases.Pick(body, m => Near(m.Z, Ceiling) && Near(m.Y, 0));
        Assert.Equal(1, edge.Count);
        foreach (double size in new[] { 0.5, 1.2, 2.5 })
        {
            var cut = b.Chamfer(body, edge, size);
            K.Check(cut, $"an edge of the notch's ceiling chamfered {size}");
            Assert.RelNear(Along(m => CutTo(m, size), size), before - b.MassProperties(cut).Volume, 1e-6, $"an edge of the notch's ceiling chamfered {size}: what was taken");
            var rounded = b.Fillet(body, edge, size);
            K.Check(rounded, $"an edge of the notch's ceiling rounded {size}");
            Assert.RelNear(Along(m => RoundTo(m, size), size), before - b.MassProperties(rounded).Volume, 1e-6, $"an edge of the notch's ceiling rounded {size}: what was taken");
        }
    }

    /// <summary>
    /// A round along an arc whose wall the flat side at its end all but touches (13 degrees between them): the
    /// ball's path swings out through that side and back within a step or two of the radius, never more than a
    /// tenth of the radius beyond it, and the whole steps the run-out was looked for in stepped over it
    /// (Rolling: RunOut, the second, finer look). The body is the one the hunt found (poly44): a prism whose
    /// outline is three straight sides and a bite taken out of the fourth by a circle.
    /// </summary>
    [Test]
    public static void AnArcThatLeavesItsEndFaceAtAShallowAngle()
    {
        var b = K.Brep;
        Vec2d centre = P(-0.0977460586364, -2.4822), a = P(-8.700183442213474, -0.4624421867136057), c = P(7.8852638136527995, -6.27078855771817);
        // (The circle through both ends about the middle of the hunt's own: its radius to either end, evened out.)
        double radius = 0.5 * ((a - centre).Length + (c - centre).Length);
        centre = Midway(a, c, radius);
        var outline = new Loop2d(new Curve2d[] {
            new LineSeg2d(P(23.108277419030944, 2.578253392401552), P(-8.76312083585864, 20.8539587635895)), new LineSeg2d(P(-8.76312083585864, 20.8539587635895), a),
            ArcSeg2d.FromCenterStartEnd(centre, a, c, false), new LineSeg2d(c, P(23.108277419030944, 2.578253392401552)) });
        var body = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(outline)), 0, 10.465096181475136);
        K.Check(body, "the prism with a bite out of one side");
        double before = b.MassProperties(body).Volume;
        var arc = BlendCases.Pick(body, m => Near(m.Z, 10.465096181475136) && Math.Abs((P(m.X, m.Y) - centre).Length - radius) < 1e-6);
        var top = BlendCases.Pick(body, m => Near(m.Z, 10.465096181475136));
        Assert.Equal(1, arc.Count); Assert.Equal(4, top.Count);
        double r = 2.4934550600141714;
        foreach (var (edges, what, faces) in new[] { (arc, "the bite's top edge", 1), (top, "the whole top outline", 4) })
        {
            var made = b.Fillet(body, edges, r);
            K.Check(made, what + " rounded");
            Assert.Equal(b.FaceCount(body) + faces, b.FaceCount(made), what + " rounded: faces");
            Assert.True(b.MassProperties(made).Volume < before, what + " rounded: takes away");
            if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) continue;
            using var closing = occ;
            double? theirs = null;
            try { theirs = occ.MassProperties(occ.Fillet(occ.Deserialize(b.ToOpenCascade((BrepShape)body)), edges, r)).Volume; } catch (KernelException) { }
            if (theirs is { } volume) Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-6, what + " rounded: OpenCascade's own");
        }
    }

    /// <summary>
    /// The same rule away from any cusp: a block 40 by 30 by 10 with a hole of radius 2 through it, 4 from one long
    /// side, and that side's top edge cut 3. The hole comes a millimetre inside the strip the cut lies on. Until
    /// v88 that was refused ("a face beside the edge is not wide enough"); the top only stops short at the hole's
    /// rim, the tool reaches out over the hole and takes nothing there, and the cut ends on the hole's wall. What
    /// is taken is the whole cut less the bit of it that would lie in the hole: across the strip at a distance y
    /// from the side the hole is 2·sqrt(4 - (4 - y)²) wide and the cut as deep as its cross-section there, for y
    /// from 2 to 3. (OpenCascade's own round of this is 0.73 mm³ less taken; its chamfer agrees.)
    /// </summary>
    [Test]
    public static void ACutThatReachesOverAHole()
    {
        var b = K.Brep;
        var body = b.Boolean(BooleanOp.Subtract, b.Box(Frame3d.XY, 40, 30, 10), new[] { b.Cylinder(BlendCases.At(20, 4, -5), 2, 20) });
        var edge = BlendCases.Pick(body, m => Near(m.Z, 10) && Near(m.Y, 0));
        Assert.Equal(1, edge.Count);
        double before = b.MassProperties(body).Volume, size = 3;
        double InHole(Func<double, double> depth)
        {
            int n = 200000; double sum = 0;
            for (int i = 0; i < n; i++) { double y = 2 + (i + 0.5) / n; sum += depth(y) * 2 * Math.Sqrt(4 - (4 - y) * (4 - y)) / n; }
            return sum;
        }
        var rounded = b.Fillet(body, edge, size);
        K.Check(rounded, "the edge beside the hole rounded 3");
        Assert.Near(before - Corner(size) * 40 + InHole(y => size - Math.Sqrt(size * size - (size - y) * (size - y))), b.MassProperties(rounded).Volume, 1e-6, "the edge beside the hole rounded 3: volume");
        var cut = b.Chamfer(body, edge, size);
        K.Check(cut, "the edge beside the hole chamfered 3");
        Assert.Near(before - 0.5 * size * size * 40 + InHole(y => size - y), b.MassProperties(cut).Volume, 1e-6, "the edge beside the hole chamfered 3: volume");
        // A face too narrow all the way along is still refused: the block is 10 high, the round 12.
        try { b.Fillet(b.Box(Frame3d.XY, 40, 30, 10), BlendCases.Pick(b.Box(Frame3d.XY, 40, 30, 10), m => Near(m.Z, 10) && Near(m.Y, 0)), 12); Assert.True(false, "a round larger than the block is high: should have been refused"); }
        catch (KernelException e) { Assert.True(e.Message.Contains("does not fit"), e.Message); }
    }

    /// <summary>The centre of the circle of a given radius through two points, on the side the bite's own centre is.</summary>
    private static Vec2d Midway(Vec2d a, Vec2d c, double radius)
    {
        Vec2d mid = (a + c) * 0.5, half = (c - a) * 0.5, across = new Vec2d(-half.Y, half.X).Normalized();
        double off = Math.Sqrt(radius * radius - half.LengthSquared);
        // (Towards the body: the bite's circle bulges into the prism.)
        return mid + across * off;
    }
}
