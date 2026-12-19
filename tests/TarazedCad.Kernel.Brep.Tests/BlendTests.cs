using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Bodies and edges to round or chamfer, shared by the tests below.</summary>
internal static class BlendCases
{
    /// <param name="Declined">Part of the reason when the Tarazed kernel is expected to refuse the case (null when it should do it).</param>
    /// <param name="Tidier">The Tarazed kernel's result has fewer faces than OpenCascade's (it merges faces on one surface that OpenCascade leaves apart).</param>
    /// <param name="ChamferDeclined">The same for the chamfer alone, where the round is done and the chamfer is not.</param>
    /// <param name="RoundDeclined">The same for the round alone.</param>
    /// <param name="RoundFitted">
    /// The round has an edge that is a fitted curve (where it ends on the face at a sharp corner, or crosses the
    /// round of the next edge there). OpenCascade is handed such a curve's trace on each face to within 1e-7 mm and
    /// measures the body by the traces, so its measurement of that body is that much less sharp.
    /// </param>
    /// <param name="RoundTurns">
    /// How many sharp corners the round turns that OpenCascade's does not (round the mouth of a pocket, or the foot
    /// of a block standing on another: see TurnTests). Its own fillet runs the two rounds into each other in a line
    /// at each such corner, which takes a little more off (or puts a little more on) and makes a face fewer.
    /// </param>
    public sealed record Case(string Name, Shape S, List<int> Edges, double Size, string? Declined = null, bool Tidier = false, string? ChamferDeclined = null, string? RoundDeclined = null, bool RoundFitted = false, int RoundTurns = 0)
    {
        /// <summary>Why the Tarazed kernel is expected to refuse the round (true) or the chamfer of this case; null when it should do it.</summary>
        public string? Refused(bool round) => Declined ?? (round ? RoundDeclined : ChamferDeclined);
    }

    public static Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);
    private static Loop2d Ring(params Vec2d[] p) => new(Enumerable.Range(0, p.Length).Select(i => (Curve2d)new LineSeg2d(p[i], p[(i + 1) % p.Length])).ToList());
    private static bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;

    /// <summary>The numbers of the edges whose middle point passes a test.</summary>
    public static List<int> Pick(Shape s, Func<Vec3d, bool> want)
    {
        var es = ((BrepShape)s).Edges();
        var list = new List<int>();
        for (int i = 0; i < es.Count; i++)
            if (!es[i].IsDegenerate && want(es[i].At(0.5 * (es[i].T0 + es[i].T1)))) list.Add(i);
        return list;
    }

    public static Shape Block => K.Brep.Box(Frame3d.XY, 40, 30, 10);
    private static Vec2d P(double x, double y) => new(x, y);
    /// <summary>The outline of the block with its four corners rounded to 5, as a sketch: four sides and four quarter circles.</summary>
    public static Loop2d RoundedOutline => new(new Curve2d[] {
        new LineSeg2d(P(5, 0), P(35, 0)), ArcSeg2d.FromCenterStartEnd(P(35, 5), P(35, 0), P(40, 5), true),
        new LineSeg2d(P(40, 5), P(40, 25)), ArcSeg2d.FromCenterStartEnd(P(35, 25), P(40, 25), P(35, 30), true),
        new LineSeg2d(P(35, 30), P(5, 30)), ArcSeg2d.FromCenterStartEnd(P(5, 25), P(5, 30), P(0, 25), true),
        new LineSeg2d(P(0, 25), P(0, 5)), ArcSeg2d.FromCenterStartEnd(P(5, 5), P(0, 5), P(5, 0), true) });
    /// <summary>A slot 10 wide with round ends, 30 long over all, in the middle of the block's top.</summary>
    public static Loop2d SlotOutline => new(new Curve2d[] {
        new LineSeg2d(P(10, 10), P(30, 10)), ArcSeg2d.FromCenterStartEnd(P(30, 15), P(30, 10), P(30, 20), true),
        new LineSeg2d(P(30, 20), P(10, 20)), ArcSeg2d.FromCenterStartEnd(P(10, 15), P(10, 20), P(10, 10), true) });
    /// <summary>The block with its upright edges rounded to 5 by the kernel's own fillet.</summary>
    public static Shape Plate => K.Brep.Fillet(Block, Pick(Block, m => Near(m.Z, 5)), 5);
    /// <summary>The block with the slot cut right through it.</summary>
    public static Shape Slotted => K.Brep.Boolean(BooleanOp.Subtract, Block, new[] { K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(SlotOutline)), -5, 20) });
    /// <summary>The block with a square-cornered pocket 20 by 14, 6 deep, in its top.</summary>
    public static Shape Pocket => K.Brep.Boolean(BooleanOp.Subtract, Block, new[] { K.Brep.Box(At(10, 8, 4), 20, 14, 10) });
    /// <summary>Whether a point is over the pocket (or the plinth), edges included.</summary>
    public static bool Inner(Vec3d m) => m.X > 9.9 && m.X < 30.1 && m.Y > 7.9 && m.Y < 22.1;
    private static double FromHole(Vec3d m, double y = 15) => Math.Sqrt((m.X - 20) * (m.X - 20) + (m.Y - y) * (m.Y - y));

    public static List<Case> All()
    {
        var b = K.Brep;
        var block = Block;
        var pocket = Pocket;
        var plinth = b.Boolean(BooleanOp.Union, block, new[] { b.Box(At(10, 8, 10), 20, 14, 6) });
        var cube = b.Box(Frame3d.XY, 10, 10, 10);
        // An L seen from above, a three-sided prism with no right angle in it, and steps with one narrow tread.
        var bracket = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(Ring(new Vec2d(0, 0), new Vec2d(40, 0), new Vec2d(40, 10), new Vec2d(10, 10), new Vec2d(10, 30), new Vec2d(0, 30)))), 0, 20);
        var wedge = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(Ring(new Vec2d(0, 0), new Vec2d(40, 0), new Vec2d(10, 25)))), 0, 15);
        var stair = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(Ring(new Vec2d(0, 0), new Vec2d(30, 0), new Vec2d(30, 10), new Vec2d(20, 10), new Vec2d(20, 20), new Vec2d(18, 20), new Vec2d(18, 30), new Vec2d(0, 30)))), 0, 12);
        var post = b.Cylinder(Frame3d.XY, 10, 20);
        var drum = b.Cylinder(Frame3d.XY, 15, 20);
        var drilled = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(At(20, 15, -5), 6, 20) });
        var blind = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(At(20, 15, 4), 6, 20) });
        var bossed = b.Boolean(BooleanOp.Union, block, new[] { b.Cylinder(At(20, 15, 10), 6, 8) });
        var bossNearEdge = b.Boolean(BooleanOp.Union, block, new[] { b.Cylinder(At(20, 4, 10), 3, 8) });
        var holeNearEdge = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(At(20, 4, -5), 2, 20) });
        // A taper, a countersunk hole (a hole 6 in radius opening at 45° to 9 at the top face), a cone standing on
        // the block, and a spindle: two cones end to end, the waist between them an inside edge.
        var taper = b.Cone(Frame3d.XY, 10, 6, 12);
        Shape Turned(Vec3d at, params Vec2d[] outline) => b.Revolve(new PlanarProfile(new Frame3d(at, Vec3d.UnitX, Vec3d.UnitZ), new Region2d(Ring(outline))), new Axis3d(at, Vec3d.UnitZ), MathX.TwoPi);
        var sunk = b.Boolean(BooleanOp.Subtract, block, new[] { Turned(new Vec3d(20, 15, 0), new Vec2d(0, -5), new Vec2d(6, -5), new Vec2d(6, 7), new Vec2d(10, 11), new Vec2d(0, 11)) });
        var coneBoss = b.Boolean(BooleanOp.Union, block, new[] { b.Cone(At(20, 15, 10), 8, 5, 6) });
        var spindle = Turned(Vec3d.Zero, new Vec2d(0, 0), new Vec2d(10, 0), new Vec2d(6, 12), new Vec2d(9, 20), new Vec2d(0, 20));
        var lean = Mat4d.Translate(5, -3, 2) * Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.7);
        // The taper with a flat cut down one side (its rims are then arcs that end at sharp corners).
        var flatTaper = b.Boolean(BooleanOp.Subtract, taper, new[] { b.Box(At(4, -20, -5), 20, 40, 30) });
        // The same block, and a block with a post on it, lying at a slant in space.
        var tilt = new Frame3d(new Vec3d(5, -3, 7), new Vec3d(1, 2, 2).Normalized(), new Vec3d(2, 1, -2).Normalized());
        var tilted = b.Box(tilt, 40, 30, 10);
        var tiltedPost = b.Boolean(BooleanOp.Union, tilted, new[] { b.Cylinder(new Frame3d(tilt.Origin + tilt.XDir * 20 + tilt.YDir * 15 + tilt.ZDir * 10, tilt.XDir, tilt.YDir), 6, 8) });
        // Every edge of that but the post's seam.
        var everything = Enumerable.Range(0, ((BrepShape)tiltedPost).Edges().Count).Where(i =>
        {
            var e = ((BrepShape)tiltedPost).Edges()[i];
            return !e.IsDegenerate && !(e.Curve is Line3 && Vec3d.Distance(e.V0.P, e.V1.P) < 9);
        }).ToList();

        // Edges that run into each other smoothly: plates with rounded corners (one made by rounding the block, one
        // from a sketch), slots through and blind, a tongue standing on the block, a tray (rounded outside, a
        // rounded pocket inside), the sketched plate lying at a slant; a boss with a flat on it, whose rim has two
        // sharp corners; and a post whose wall is two half cylinders.
        var plate = Plate;
        var sketched = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(RoundedOutline)), 0, 10);
        var slotted = Slotted;
        var blindSlot = b.Boolean(BooleanOp.Subtract, block, new[] { b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(SlotOutline)), 4, 20) });
        var tongue = b.Boolean(BooleanOp.Union, block, new[] { b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(SlotOutline)), 10, 16) });
        var pocketLoop = new Loop2d(new Curve2d[] {
            new LineSeg2d(P(12, 8), P(28, 8)), ArcSeg2d.FromCenterStartEnd(P(28, 12), P(28, 8), P(32, 12), true),
            new LineSeg2d(P(32, 12), P(32, 18)), ArcSeg2d.FromCenterStartEnd(P(28, 18), P(32, 18), P(28, 22), true),
            new LineSeg2d(P(28, 22), P(12, 22)), ArcSeg2d.FromCenterStartEnd(P(12, 18), P(12, 22), P(8, 18), true),
            new LineSeg2d(P(8, 18), P(8, 12)), ArcSeg2d.FromCenterStartEnd(P(12, 12), P(8, 12), P(12, 8), true) });
        var tray = b.Boolean(BooleanOp.Subtract, sketched, new[] { b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(pocketLoop)), 3, 20) });
        var tiltedPlate = b.Extrude(new PlanarProfile(tilt, new Region2d(RoundedOutline)), 0, 10);
        double Up(Vec3d m) => Vec3d.Dot(m - tilt.Origin, tilt.ZDir);
        var flatLoop = new Loop2d(new Curve2d[] { new LineSeg2d(P(26, 9), P(26, 21)), ArcSeg2d.FromCenterStartEnd(P(20, 15), P(26, 21), P(26, 9), true) });
        var flatBoss = b.Boolean(BooleanOp.Union, block, new[] { b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(flatLoop)), 10, 18) });
        var twoArcs = new Loop2d(new Curve2d[] { ArcSeg2d.FromCenterStartEnd(P(0, 0), P(10, 0), P(-10, 0), true), ArcSeg2d.FromCenterStartEnd(P(0, 0), P(-10, 0), P(10, 0), true) });
        var halves = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(twoArcs)), 0, 20);

        // A plate whose outline has two arcs of different radius running into each other.
        var twoRadii = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] {
            new LineSeg2d(P(0, 0), P(30, 0)), ArcSeg2d.FromCenterStartEnd(P(30, 10), P(30, 0), P(40, 10), true),
            ArcSeg2d.FromCenterStartEnd(P(35, 10), P(40, 10), P(35, 15), true), new LineSeg2d(P(35, 15), P(0, 15)), new LineSeg2d(P(0, 15), P(0, 0)) }))), 0, 8);

        // (Three of these, a chamfer where outside and inside edges meet at a corner of flat faces, were declined
        // until v114: the pocket's mouth, the plinth's foot and the bracket's top, each with its upright edges.
        // They are made now, with a facet through each such corner, and are OpenCascade's bodies.)
        const string tooLarge = "does not fit";
        return new List<Case>
        {
            new("plate with two arcs running into each other, its round end", twoRadii, Pick(twoRadii, m => Near(m.Z, 8) && m.X > 31), 1),
            // One edge of a smooth run takes the whole run with it.
            new("plate, one top side", plate, Pick(plate, m => Near(m.Z, 10) && Near(m.Y, 0)), 2),
            new("plate, top and bottom", plate, Pick(plate, m => Near(m.Z, 10) || Near(m.Z, 0)), 2),
            // (A round as large as the plate's corners turns each corner into a piece of a ball, since v114: see
            // BlendSurveyTests.ACornersEdgesRoundedOneAfterAnotherComeToTheSameBall. A chamfer that large would
            // come to a point there and is refused as before.)
            new("plate, top, as large as its corners", plate, Pick(plate, m => Near(m.Z, 10)), 5, ChamferDeclined: tooLarge),
            new("sketched plate, one top corner", sketched, Pick(sketched, m => Near(m.Z, 10) && m.X > 36 && m.Y < 4), 2),
            new("sketched plate, top and bottom", sketched, Pick(sketched, m => Near(m.Z, 10) || Near(m.Z, 0)), 1.5),
            new("tilted plate, top and bottom", tiltedPlate, Pick(tiltedPlate, m => Near(Up(m), 10) || Near(Up(m), 0)), 2),
            new("tilted plate, one top side", tiltedPlate, Pick(tiltedPlate, m => Near(Up(m), 10)).Take(1).ToList(), 3),
            new("slot, mouth", slotted, Pick(slotted, m => Near(m.Z, 10) && Near(m.Y, 10)), 1.5),
            new("slot, both mouths", slotted, Pick(slotted, m => (Near(m.Z, 10) || Near(m.Z, 0)) && Near(m.Y, 10)), 1.5),
            new("blind slot, floor", blindSlot, Pick(blindSlot, m => Near(m.Z, 4)), 2),
            new("blind slot, floor and mouth", blindSlot, Pick(blindSlot, m => (Near(m.Z, 4) || Near(m.Z, 10)) && Near(m.Y, 10)), 1.5),
            new("tongue, foot", tongue, Pick(tongue, m => Near(m.Z, 10) && Near(m.Y, 10)), 2),
            new("tongue, foot and top", tongue, Pick(tongue, m => (Near(m.Z, 16) || Near(m.Z, 10)) && Near(m.Y, 10)), 2),
            new("tray, floor", tray, Pick(tray, m => Near(m.Z, 3)), 1.5),
            new("tray, floor, mouth and outside top", tray, Pick(tray, m => Near(m.Z, 3) || Near(m.Z, 10)), 1),
            new("tray, floor too large for its corners", tray, Pick(tray, m => Near(m.Z, 3)), 4.5, tooLarge),
            new("post in two halves, half the top rim", halves, Pick(halves, m => Near(m.Z, 20) && m.Y > 1), 2, Tidier: true),
            // Edges that end at a corner on a face of another kind: the arc of a flat-sided boss's rim ends on the
            // flat, the flat's edge on the round wall; a slot's straight side with a flat end.
            // (The round along the arc is a piece of a ring that runs out through the flat; with the flat's edge
            // rounded too, the ring and that edge's cylinder cross each other from the top face down to the corner.)
            new("flat-sided boss, top", flatBoss, Pick(flatBoss, m => Near(m.Z, 18)), 1.5, RoundFitted: true),
            new("flat-sided boss, the round part of its top", flatBoss, Pick(flatBoss, m => Near(m.Z, 18) && m.X < 25), 1.5, RoundFitted: true),
            new("flat-sided boss, the flat's top edge", flatBoss, Pick(flatBoss, m => Near(m.Z, 18) && m.X > 25), 1.5),

            new("block, one top edge", block, Pick(block, m => Near(m.Z, 10) && Near(m.Y, 0)), 3),
            new("block, four upright edges", block, Pick(block, m => Near(m.Z, 5)), 4),
            new("block, top four edges", block, Pick(block, m => Near(m.Z, 10)), 2),
            new("block, two edges at a corner", block, Pick(block, m => Near(m.Z, 10) && (Near(m.Y, 0) || Near(m.X, 0))), 3),
            new("block, three edges at a corner", block, Pick(block, m => (Near(m.Z, 10) && (Near(m.Y, 0) || Near(m.X, 0))) || (Near(m.X, 0) && Near(m.Y, 0))), 3),
            new("block, all twelve edges", block, Pick(block, m => true), 2),
            new("block, all twelve edges, large", block, Pick(block, m => true), 4.5),
            new("block, as large as its height", block, Pick(block, m => Near(m.Z, 10) && Near(m.Y, 0)), 10),
            new("block, larger than its height", block, Pick(block, m => Near(m.Z, 10) && Near(m.Y, 0)), 12, tooLarge),
            new("cube, all edges, nothing left of them", cube, Pick(cube, m => true), 5, tooLarge),
            new("tilted block, all edges", tilted, Pick(tilted, m => true), 2),
            new("tilted block and post, everything", tiltedPost, everything, 1.5),
            new("pocket, floor edges", pocket, Pick(pocket, m => Near(m.Z, 4)), 2),
            new("pocket, floor and upright edges", pocket, Pick(pocket, m => Inner(m) && m.Z < 9.9), 2),
            new("pocket, upright edges", pocket, Pick(pocket, m => Near(m.Z, 7)), 2),
            new("pocket, mouth edges", pocket, Pick(pocket, m => Inner(m) && Near(m.Z, 10)), 1.5, RoundTurns: 4),
            new("pocket, mouth and upright edges", pocket, Pick(pocket, m => Inner(m) && m.Z > 4.1), 1.5),
            new("plinth, foot edges", plinth, Pick(plinth, m => Inner(m) && Near(m.Z, 10)), 2, RoundTurns: 4),
            new("plinth, top edges", plinth, Pick(plinth, m => Near(m.Z, 16)), 2),
            new("plinth, top and upright edges", plinth, Pick(plinth, m => m.Z > 10.1), 2),
            new("plinth, foot and upright edges", plinth, Pick(plinth, m => Inner(m) && m.Z < 15.9), 2),
            new("bracket, inside edge", bracket, Pick(bracket, m => Near(m.X, 10) && Near(m.Y, 10)), 4),
            new("bracket, upright edges inside and outside", bracket, Pick(bracket, m => Near(m.Z, 10)), 3),
            new("bracket, top edges", bracket, Pick(bracket, m => Near(m.Z, 20)), 2, RoundTurns: 1),
            new("bracket, top edges and the inside edge", bracket, Pick(bracket, m => Near(m.Z, 20) || (Near(m.X, 10) && Near(m.Y, 10))), 2),
            new("wedge, upright edges", wedge, Pick(wedge, m => Near(m.Z, 7.5)), 3),
            new("wedge, top edges", wedge, Pick(wedge, m => Near(m.Z, 15)), 2),
            new("wedge, one top edge", wedge, Pick(wedge, m => Near(m.Z, 15) && Near(m.Y, 0)), 2),
            new("stair, edge above a narrow tread", stair, Pick(stair, m => Near(m.X, 20) && Near(m.Y, 10)), 3),
            new("stair, edge of a narrow tread", stair, Pick(stair, m => Near(m.X, 18) && Near(m.Y, 20)), 1.5),
            new("stair, edge of a narrow tread, too large", stair, Pick(stair, m => Near(m.X, 18) && Near(m.Y, 20)), 3, tooLarge),
            new("stair, inside edge by a narrow tread, as large as the tread", stair, Pick(stair, m => Near(m.X, 20) && Near(m.Y, 20)), 2),
            new("stair, inside edge by a narrow tread, too large", stair, Pick(stair, m => Near(m.X, 20) && Near(m.Y, 20)), 3, tooLarge),
            new("post, top rim", post, Pick(post, m => Near(m.Z, 20)), 3),
            new("post, both rims", post, Pick(post, m => Near(m.Z, 20) || (Near(m.Z, 0) && !Near(m.X, 10))), 2),
            // (A dome, and chamfered a point: refused until v79 as reaching the middle of the face. DomeTests.)
            new("post, rim as large as the post", post, Pick(post, m => Near(m.Z, 20)), 10),
            new("post, rim larger than the post", post, Pick(post, m => Near(m.Z, 20)), 10.5, tooLarge),
            new("drum, rims that meet half way up", drum, Pick(drum, m => Near(m.Z, 20) || (Near(m.Z, 0) && !Near(m.X, 15))), 10),
            new("drum, rims too large for its height", drum, Pick(drum, m => Near(m.Z, 20) || (Near(m.Z, 0) && !Near(m.X, 15))), 10.5, tooLarge),
            new("drilled block, top rim of the hole", drilled, Pick(drilled, m => Near(m.Z, 10) && Near(FromHole(m), 6)), 1.5),
            new("blind hole, bottom edge", blind, Pick(blind, m => Near(m.Z, 4) && Near(FromHole(m), 6)), 1.5),
            new("boss, foot", bossed, Pick(bossed, m => Near(m.Z, 10) && Near(FromHole(m), 6)), 2),
            new("boss, top rim", bossed, Pick(bossed, m => Near(m.Z, 18)), 2),
            new("boss near the edge, foot", bossNearEdge, Pick(bossNearEdge, m => Near(m.Z, 10) && Near(FromHole(m, 4), 3)), 0.8),
            new("boss near the edge, foot past the edge", bossNearEdge, Pick(bossNearEdge, m => Near(m.Z, 10) && Near(FromHole(m, 4), 3)), 2, tooLarge),
            new("boss near the edge, foot and the edge by it", bossNearEdge, Pick(bossNearEdge, m => Near(m.Z, 10) && (Near(FromHole(m, 4), 3) || Near(m.Y, 0))), 0.8, tooLarge),
            new("hole near the edge, the edge by it", holeNearEdge, Pick(holeNearEdge, m => Near(m.Z, 10) && Near(m.Y, 0)), 1.5),
            // ("hole near the edge, the edge through it", size 3, was here as refused until v88. It is made now, and
            // held against a figure worked out by hand: see CuspTests.ACutThatReachesOverAHole. OpenCascade's own
            // round of it is 0.73 mm³ off that figure, so it cannot stand in this list, which is held against that.)
            new("hole near the edge, rim past the edge", holeNearEdge, Pick(holeNearEdge, m => Near(m.Z, 10) && Near(FromHole(m, 4), 2)), 2.5, tooLarge),
            // Circles between cones and the flat faces, cylinders and cones they share an axis with.
            new("taper, wide end", taper, Pick(taper, m => Near(m.Z, 0)), 2),
            new("taper, narrow end", taper, Pick(taper, m => Near(m.Z, 12)), 1.5),
            new("taper, both ends", taper, Pick(taper, m => Near(m.Z, 0) || Near(m.Z, 12)), 2),
            new("taper, narrow end, larger than its top", taper, Pick(taper, m => Near(m.Z, 12)), 9, tooLarge),
            new("taper, both ends, more than its side is long", taper, Pick(taper, m => Near(m.Z, 0) || Near(m.Z, 12)), 7, tooLarge),
            new("countersink, mouth", sunk, Pick(sunk, m => Near(m.Z, 10) && Near(FromHole(m), 9)), 1),
            new("countersink, foot", sunk, Pick(sunk, m => Near(m.Z, 7) && Near(FromHole(m), 6)), 1),
            new("countersink, mouth and foot", sunk, Pick(sunk, m => (Near(m.Z, 10) && Near(FromHole(m), 9)) || (Near(m.Z, 7) && Near(FromHole(m), 6))), 0.8),
            // (Rounds of 3 take 1.24 of the slope each and fit; chamfers of 3 take 3 each of its 5.66.)
            new("countersink, mouth and foot, chamfers longer than the slope", sunk, Pick(sunk, m => (Near(m.Z, 10) && Near(FromHole(m), 9)) || (Near(m.Z, 7) && Near(FromHole(m), 6))), 3, ChamferDeclined: tooLarge),
            new("cone boss, foot", coneBoss, Pick(coneBoss, m => Near(m.Z, 10) && Near(FromHole(m), 8)), 1.5),
            new("cone boss, top rim", coneBoss, Pick(coneBoss, m => Near(m.Z, 16)), 1),
            new("cone boss, foot and top rim", coneBoss, Pick(coneBoss, m => (Near(m.Z, 10) && Near(FromHole(m), 8)) || Near(m.Z, 16)), 1),
            new("spindle, waist", spindle, Pick(spindle, m => Near(m.Z, 12)), 2),
            new("spindle, waist and both ends", spindle, Pick(spindle, m => Near(m.Z, 12) || Near(m.Z, 0) || Near(m.Z, 20)), 1.5),
            new("flat-sided taper, the round part of its narrow end", flatTaper, Pick(flatTaper, m => Near(m.Z, 12) && m.X < 3.9), 1, RoundFitted: true),
            new("flat-sided taper, the round part of its wide end", flatTaper, Pick(flatTaper, m => Near(m.Z, 0) && m.X < 3.9), 1.5, RoundFitted: true),
            new("tilted taper, narrow end", b.Transform(taper, lean), Pick(b.Transform(taper, lean), m => Near(Vec3d.Dot(m - lean.TransformPoint(new Vec3d(0, 0, 12)), lean.TransformVector(Vec3d.UnitZ)), 0)), 1.5),
        };
    }
}

public static class BlendTests
{
    private static Shape Blended(Shape s, List<int> edges, double size, bool round) => round ? K.Brep.Fillet(s, edges, size) : K.Brep.Chamfer(s, edges, size);

    [Test]
    public static void RoundsAndChamfersTakeOffWhatTheyShould()
    {
        var b = K.Brep;
        var block = BlendCases.Block;
        var pocket = BlendCases.Pocket;
        bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;
        // What a round of radius r leaves in the corner of a square of side r, and what two such rounds along
        // edges at right angles both take where they pass each other.
        double Sliver(double r) => (1 - Math.PI / 4) * r * r;
        double Twice(double r) => (5.0 / 3 - Math.PI / 2) * r * r * r;

        void Is(string what, Shape s, List<int> edges, double size, bool round, double volume, int faces)
        {
            var made = Blended(s, edges, size, round);
            foreach (var part in b.Solids(made)) K.Check(part, what, null, 0.015);
            Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-11, what);
            Assert.Equal(faces, b.FaceCount(made), what + ": faces");
        }

        // One edge 40 long.
        var one = BlendCases.Pick(block, m => Near(m.Z, 10) && Near(m.Y, 0));
        Is("one edge rounded", block, one, 3, true, 12000 - Sliver(3) * 40, 7);
        Is("one edge chamfered", block, one, 3, false, 12000 - 4.5 * 40, 7);
        // The four top edges: the rounds meet in mitres, where each corner loses a little less than both edges ask.
        var top = BlendCases.Pick(block, m => Near(m.Z, 10));
        Is("top edges rounded", block, top, 2, true, 12000 - Sliver(2) * 140 + 4 * Twice(2), 10);
        Is("top edges chamfered", block, top, 2, false, 12000 - 2 * 140 + 4 * 8.0 / 3, 10);
        // All twelve: a block 36 by 26 by 6 grown by 2 all round (slabs on its faces, quarter rods along its edges,
        // an eighth of a ball at each corner).
        var all = BlendCases.Pick(block, m => true);
        Is("all edges rounded", block, all, 2, true, 36 * 26 * 6 + 2 * 2 * (36 * 26 + 26 * 6 + 36 * 6) + Math.PI * 4 * (36 + 26 + 6) + 4.0 / 3 * Math.PI * 8, 26);
        // Chamfered: half a square along every edge, less what is counted twice at each corner.
        Is("all edges chamfered", block, all, 2, false, 12000 - 2 * 4 * (40 + 30 + 10) + 8 * (2.0 / 3) * 8, 26);
        // Inside edges add the same shapes: round the floor of a pocket 20 by 14 by 6, then its upright edges too
        // (each corner of the floor then holds a cube less an eighth of a ball).
        var floor = BlendCases.Pick(pocket, m => Near(m.Z, 4));
        Is("pocket floor rounded", pocket, floor, 2, true, 10320 + Sliver(2) * 68 - 4 * Twice(2), 15);
        var inside = BlendCases.Pick(pocket, m => BlendCases.Inner(m) && m.Z < 9.9);
        Is("pocket rounded inside", pocket, inside, 2, true, 10320 + Sliver(2) * (2 * (16 + 10) + 4 * 4) + 4 * (8 - Math.PI * 8 / 6), 23);

        // Round edges, by Pappus: the area of the cross-section times the way its centre goes round.
        var post = b.Cylinder(Frame3d.XY, 10, 20);
        var rim = BlendCases.Pick(post, m => Near(m.Z, 20));
        double Ring(double corner, double centre, double r) => MathX.TwoPi * (r * r * (corner + (centre - corner) / 2) - Math.PI * r * r / 4 * (centre + (corner - centre) * 4 / (3 * Math.PI)));
        // (corner: how far from the axis the sharp edge is; centre: how far the round's own centre is.)
        Is("post rim rounded", post, rim, 3, true, Math.PI * 2000 - Ring(10, 7, 3), 4);
        Is("post rim chamfered", post, rim, 3, false, Math.PI * 2000 - MathX.TwoPi * 4.5 * 9, 4);
        var drilled = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(BlendCases.At(20, 15, -5), 6, 20) });
        var mouth = BlendCases.Pick(drilled, m => Near(m.Z, 10) && m.X > 13 && m.X < 27 && m.Y > 8 && m.Y < 22);
        Is("hole's rim rounded", drilled, mouth, 1.5, true, 12000 - Math.PI * 360 - Ring(6, 7.5, 1.5), 8);
        Is("hole's rim chamfered", drilled, mouth, 1.5, false, 12000 - Math.PI * 360 - MathX.TwoPi * 1.125 * 6.5, 8);
        var bossed = b.Boolean(BooleanOp.Union, block, new[] { b.Cylinder(BlendCases.At(20, 15, 10), 6, 8) });
        var foot = BlendCases.Pick(bossed, m => Near(m.Z, 10) && m.X > 13 && m.X < 27 && m.Y > 8 && m.Y < 22);
        Is("boss's foot rounded", bossed, foot, 2, true, 12000 + Math.PI * 288 + Ring(6, 8, 2), 9);

        // A run of edges that go smoothly into each other, picked by one of them. The block with its upright edges
        // rounded to 5, then its top outline: the four straight stretches, and round the four corners together one
        // whole ring. The slot through the block, its mouth: two straight sides and one ring round the two ends.
        var plate = BlendCases.Plate;
        double plateVolume = 12000 - Sliver(5) * 40;
        var side = BlendCases.Pick(plate, m => Near(m.Z, 10) && Near(m.Y, 0));
        Is("plate's top rounded", plate, side, 2, true, plateVolume - Sliver(2) * 100 - Ring(5, 3, 2), 18);
        Is("plate's top chamfered", plate, side, 2, false, plateVolume - 2 * 100 - MathX.TwoPi * 2 * (5 - 2.0 / 3), 18);
        var slotted = BlendCases.Slotted;
        var slotSide = BlendCases.Pick(slotted, m => Near(m.Z, 10) && Near(m.Y, 10));
        Is("slot's mouth rounded", slotted, slotSide, 1.5, true, 12000 - (200 + Math.PI * 25) * 10 - Sliver(1.5) * 40 - Ring(5, 6.5, 1.5), 14);

        // No edges: the body as it was. (Chamfers with two distances have tests of their own, in CornerTests.)
        Assert.True(ReferenceEquals(block, b.Fillet(block, new List<int>(), 2)));
        Assert.Throws<KernelException>(() => b.Fillet(block, new[] { 99 }, 2));
        Assert.Throws<KernelException>(() => b.Fillet(block, one, 0));
    }

    [Test]
    public static void WhatDoesNotFitIsRefused()
    {
        foreach (var c in BlendCases.All())
            foreach (bool round in new[] { true, false })
            {
                if (c.Refused(round) == null) continue;
                string what = $"{c.Name}, {(round ? "fillet" : "chamfer")} {c.Size}";
                Assert.True(c.Edges.Count > 0, what + ": edges picked");
                try { Blended(c.S, c.Edges, c.Size, round); Assert.True(false, what + ": should have been refused"); }
                catch (KernelException e) { Assert.True(e.Message.Contains(c.Refused(round)!), $"{what}: refused for another reason ({e.Message})"); }
            }
    }

    [Test]
    public static void AgreesWithOpenCascadeOnEveryCase()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var closing = occ;
        var b = K.Brep;
        int compared = 0;
        foreach (var c in BlendCases.All())
            foreach (bool round in new[] { true, false })
            {
                if (c.Refused(round) != null) continue;
                string what = $"{c.Name}, {(round ? "fillet" : "chamfer")} {c.Size}";
                Assert.True(c.Edges.Count > 0, what + ": edges picked");
                var made = Blended(c.S, c.Edges, c.Size, round);
                foreach (var part in b.Solids(made)) K.Check(part, what, null, 0.015);
                // OpenCascade takes the result as a sound body,
                var handed = occ.Deserialize(b.ToOpenCascade(made));
                Assert.True(occ.IsValid(handed, out var problem), $"{what}: OpenCascade finds fault with the result ({problem})");
                double volume = b.MassProperties(made).Volume;
                Assert.RelNear(volume, occ.MassProperties(handed).Volume, round && c.RoundFitted ? 2e-6 : 1e-7, what + ": volume as OpenCascade measures it");
                // and, given the same body and the same edge numbers, makes the same thing (where it can: it gives
                // up on a round that uses a face up entirely).
                Shape theirs;
                try { var same = occ.Deserialize(b.ToOpenCascade(c.S)); theirs = round ? occ.Fillet(same, c.Edges, c.Size) : occ.Chamfer(same, c.Edges, c.Size); }
                catch (KernelException) { continue; }
                if (round && c.RoundTurns > 0)
                {
                    double was = b.MassProperties(c.S).Volume;
                    Assert.True(Math.Abs(volume - was) < Math.Abs(occ.MassProperties(theirs).Volume - was) - 1e-3, what + ": turning the corners changes the body less than OpenCascade's lines across them");
                    Assert.Equal(occ.FaceCount(theirs) + c.RoundTurns, b.FaceCount(made), what + ": a face more than OpenCascade's own at each corner");
                    compared++;
                    continue;
                }
                Assert.RelNear(occ.MassProperties(theirs).Volume, volume, 1e-7, what + ": volume against OpenCascade's own");
                if (c.Tidier) Assert.True(b.FaceCount(made) < occ.FaceCount(theirs), what + ": fewer faces than OpenCascade's own");
                else Assert.Equal(occ.FaceCount(theirs), b.FaceCount(made), what + ": faces against OpenCascade's own");
                compared++;
            }
        Assert.True(compared >= 132, $"compared with OpenCascade's own result in {compared} cases");
    }

    [Test]
    public static void TheCombinedKernelRoundsItsOwnShapes()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var k = new HybridKernel(occ);
        bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;
        List<int> Pick(Shape s, Func<Vec3d, bool> want) => BlendCases.Pick(((HybridShape)s).Native!, want);
        var block = k.Box(Frame3d.XY, 40, 30, 10);
        // Rounded by the Tarazed kernel, and still its own shape afterwards: drilled and the hole's rim chamfered too.
        var rounded = k.Fillet(block, Pick(block, m => Near(m.Z, 5)), 4);
        Assert.True(((HybridShape)rounded).IsNative, "rounded by the Tarazed kernel");
        Assert.RelNear(12000 - (1 - Math.PI / 4) * 16 * 40, k.MassProperties(rounded).Volume, 1e-12);
        var drilled = k.Boolean(BooleanOp.Subtract, rounded, new[] { k.Cylinder(BlendCases.At(20, 15, -5), 6, 20) });
        var eased = k.Chamfer(drilled, Pick(drilled, m => Near(m.Z, 10) && m.X > 13 && m.X < 27 && m.Y > 8 && m.Y < 22), 1);
        Assert.True(((HybridShape)eased).IsNative, "chamfered by the Tarazed kernel");
        Assert.RelNear(12000 - (1 - Math.PI / 4) * 16 * 40 - Math.PI * 360 - MathX.TwoPi * 0.5 * (6 + 1.0 / 3), k.MassProperties(eased).Volume, 1e-12);
        // A top edge now runs smoothly into the rounded corners: picked alone, it is rounded with the whole outline
        // (four straight stretches and, round the four corners together, one ring), still by the Tarazed kernel.
        var further = k.Fillet(eased, Pick(eased, m => Near(m.Z, 10) && Near(m.Y, 0)), 1);
        Assert.True(((HybridShape)further).IsNative, "the outline rounded by the Tarazed kernel");
        double ring = MathX.TwoPi * (1 * 3.5 - Math.PI / 4 * (3 + 4 / (3 * Math.PI)));
        Assert.RelNear(k.MassProperties(eased).Volume - (1 - Math.PI / 4) * (2 * (32 + 22)) - ring, k.MassProperties(further).Volume, 1e-11);
        // A chamfer where outside and inside edges meet at one corner (the mouth of a pocket with its upright
        // edges) went to OpenCascade until v114. The Tarazed kernel makes the facet at each such corner itself now,
        // and the body is OpenCascade's: 10,275 mm³ and 23 faces. (What still goes to OpenCascade, and what is
        // taken from it, is tried in BlendSurveyTests.WhatOpenCascadeMakesOfADeclinedRoundIsChecked.) A chamfer
        // with two distances is its own.
        var pocket = k.Boolean(BooleanOp.Subtract, block, new[] { k.Box(BlendCases.At(10, 8, 4), 20, 14, 10) });
        var mouth = k.Chamfer(pocket, Pick(pocket, m => BlendCases.Inner(m) && m.Z > 4.1), 1.5);
        Assert.True(((HybridShape)mouth).IsNative, "the mouth of a pocket and its upright edges, chamfered by the Tarazed kernel");
        Assert.True(k.IsValid(mouth, out var problem), problem);
        Assert.RelNear(10275, k.MassProperties(mouth).Volume, 1e-9);
        Assert.True(k.MassProperties(mouth).Volume < k.MassProperties(pocket).Volume + 4 * (1 - Math.PI / 4) * 2.25 * 6);
        var uneven = k.Chamfer(block, Pick(block, m => Near(m.Z, 10) && Near(m.Y, 0)), 2, 3);
        Assert.True(((HybridShape)uneven).IsNative, "a chamfer with two distances, by the Tarazed kernel");
        Assert.RelNear(12000 - 3 * 40, k.MassProperties(uneven).Volume, 1e-12);
        // What fits neither kernel is an error, as before.
        Assert.Throws<KernelException>(() => k.Fillet(block, Pick(block, m => Near(m.Z, 10) && Near(m.Y, 0)), 12));
    }
}
