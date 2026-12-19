using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Rounds that turn a corner: two picked outside edges meet at a corner where the third edge is an inside one (the
/// mouth of a pocket at its sharp corners), or two inside edges where the third is an outside one (the foot of a
/// block standing on another). The ball rolls along the first edge, swings round the third edge while it rests on
/// the face the two picked edges share, and rolls on along the second (Rolling.cs).
/// </summary>
public static class TurnTests
{
    private static bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;

    /// <summary>What a round of radius r takes off one unit length of a square outside edge: the corner square less the quarter disc.</summary>
    private static double Strip(double r) => r * r * (1 - Math.PI / 4);
    /// <summary>
    /// What the round takes off in turning one square corner of a mouth (a quarter turn about the pocket's upright
    /// inside edge): the strip's cross-section swept a quarter turn, its centre of area at the distance
    /// r (5/6 − π/4) / (1 − π/4) from that edge (Pappus).
    /// </summary>
    private static double Swing(double r) => Strip(r) * (Math.PI / 2) * r * (5.0 / 6 - Math.PI / 4) / (1 - Math.PI / 4);
    /// <summary>What two rounds of one radius on two edges of a square outside corner both take off (they cross there in a line): r³ (5/3 − π/2).</summary>
    private static double Crossed(double r) => r * r * r * (5.0 / 3 - Math.PI / 2);

    /// <summary>The block with a square notch through its front and its top: 16 wide, from the front face 10 back, from height 4 up.</summary>
    private static Shape Notched => K.Brep.Boolean(BooleanOp.Subtract, BlendCases.Block, new[] { K.Brep.Box(BlendCases.At(12, -5, 4), 16, 15, 10) });
    private static bool Front(Vec3d m) => Near(m.Y, 0) && m.X > 11.9 && m.X < 28.1 && m.Z > 3.9 && m.Z < 9.9;
    private static bool Top(Vec3d m) => Near(m.Z, 10) && m.X > 11.9 && m.X < 28.1 && m.Y < 10.1;

    /// <summary>
    /// A six-sided block with a round-backed pocket cut down into one of its corners, open to both side faces there.
    /// The pocket's floor meets its round back in an arc that comes out through the side faces at a slant, so the
    /// corners at the foot of the mouth are not square: the ball comes to that arc at one place and leaves it at
    /// another.
    /// </summary>
    internal static Shape Bitten
    {
        get
        {
            var k = K.Brep;
            double across = 43.96664211322809, turned = 148.20675923037092 * Math.PI / 180;
            var at = Enumerable.Range(0, 6).Select(i => new Vec2d(across * Math.Cos(turned + i * Math.PI / 3), across * Math.Sin(turned + i * Math.PI / 3))).ToList();
            var block = k.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(Enumerable.Range(0, 6).Select(i => (Curve2d)new LineSeg2d(at[i], at[(i + 1) % 6])).ToList()))), 0, 28.69);
            return k.Boolean(BooleanOp.Subtract, block, new[] { k.Cylinder(new Frame3d(new Vec3d(BiteX, BiteY, 13.55), Vec3d.UnitX, Vec3d.UnitY), BiteRadius, 30) });
        }
    }
    private const double BiteX = -36.07610349, BiteY = 31.46856014, BiteRadius = 18.481215366759706;
    /// <summary>The mouth of that pocket: the two front edges of its floor, the two upright edges, and the arc on top.</summary>
    internal static bool Mouth(Vec3d m)
    {
        double from = Vec2d.Distance(new Vec2d(m.X, m.Y), new Vec2d(BiteX, BiteY));
        return (Near(m.Z, 13.55) && m.X < -20 && m.Y > 10 && from < 18.3) || (Near(m.Z, 21.12) && m.X < -15 && m.Y > 10) || (Near(m.Z, 28.69) && Near(from, BiteRadius));
    }

    /// <summary>The faces a round made: those on a surface the body did not have before.</summary>
    private static List<Face> Made(Shape before, Shape after)
    {
        var had = new HashSet<Surface>(((BrepShape)before).Faces.Select(f => f.Surface), ReferenceEqualityComparer.Instance);
        return ((BrepShape)after).Faces.Where(f => !had.Contains(f.Surface)).ToList();
    }

    /// <summary>
    /// The edges of a body along which the two faces do not run smoothly into each other (their outward directions
    /// differ at the middle of the edge), with the angle between them.
    /// </summary>
    private static List<(Edge E, Face One, Face Other, double Angle)> Creases(Shape s)
    {
        var on = new Dictionary<Edge, List<(Face F, Coedge C)>>(ReferenceEqualityComparer.Instance);
        foreach (var f in ((BrepShape)s).Faces)
            foreach (var c in f.Loops.SelectMany(l => l.Coedges))
            {
                if (c.Edge.IsDegenerate) continue;
                if (!on.TryGetValue(c.Edge, out var list)) on[c.Edge] = list = new();
                list.Add((f, c));
            }
        var creases = new List<(Edge, Face, Face, double)>();
        foreach (var (e, sides) in on)
        {
            Assert.Equal(2, sides.Count, "every edge lies between two faces");
            double t = 0.5 * (e.T0 + e.T1);
            Vec2d p = sides[0].C.Pcurve.At(t), q = sides[1].C.Pcurve.At(t);
            double angle = Math.Acos(Math.Clamp(Vec3d.Dot(sides[0].F.Outward(p.X, p.Y).Normalized(), sides[1].F.Outward(q.X, q.Y).Normalized()), -1, 1));
            if (angle > 1e-6) creases.Add((e, sides[0].F, sides[1].F, angle));
        }
        return creases;
    }

    /// <summary>The round body is sound, saves and loads as itself, and (where OpenCascade is there) passes OpenCascade's own check.</summary>
    /// <param name="facets">
    /// Whether every triangle of the display mesh also has to face the way the surface does at its corners (K.Check).
    /// Not asked where a turn does not come to a point: there the patch is squeezed against the stretch of the
    /// pocket's edge the ball has gone along, a strip some hundredths of a millimetre wide across which the surface
    /// turns a quarter turn, and the mesh has a few triangles there, each a few thousandths of a square millimetre,
    /// that lie askew. (Their corners are on the surface and carry the surface's own normals, so nothing shows.)
    /// </param>
    private static double Sound(Shape made, string what, bool facets = true)
    {
        var b = K.Brep;
        double volume;
        if (facets) volume = K.Check(made, what).Volume;
        else
        {
            Assert.True(b.IsValid(made, out var fault), $"{what}: {fault}");
            var mp = b.MassProperties(made);
            var mesh = b.Tessellate(made, TessellationOptions.Fine);
            Assert.Equal(0, K.OpenEdges(mesh), what + ": open edges in the display mesh");
            Assert.Equal(b.FaceCount(made), mesh.Faces.Count, what + ": face count");
            for (int f = 0; f < mesh.Faces.Count; f++) Assert.True(mesh.TriangleFace.Contains(f), $"{what}: face {f} has no triangles");
            Assert.Near(mp.Volume, mesh.Volume(), mp.SurfaceArea * 0.011, what + ": mesh volume");
            // The corners' own normals are the surface's: none of them points into the body. (At each corner of
            // every triangle that has a direction to speak of, the normal is on the triangle's outer side, or the
            // triangle is one of the few askew ones: those together are next to nothing of the mesh.)
            double all = 0, askew = 0;
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                var (p, q, r) = mesh.Triangle(t);
                var n = Vec3d.Cross(q - p, r - p);
                all += n.Length / 2;
                if (Enumerable.Range(0, 3).Select(k => mesh.Normals[mesh.Indices[3 * t + k]]).Any(vn => vn.LengthSquared > 0.5 && Vec3d.Dot(n.Normalized(), vn) <= 0.5)) askew += n.Length / 2;
            }
            Assert.True(askew < 2e-4 * all, $"{what}: {askew:E2} of {all:E2} square millimetres of the display mesh lie askew");
            volume = mp.Volume;
        }
        Assert.RelNear(volume, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, what + ": saved and loaded");
        if (OcctKernel.TryCreate(out var occ, out _))
            using (occ)
            {
                var theirs = occ!.Deserialize(b.ToOpenCascade(made));
                Assert.True(occ.IsValid(theirs, out var problem), $"{what}: OpenCascade's check ({problem})");
                Assert.RelNear(volume, occ.MassProperties(theirs).Volume, 1e-6, what + ": OpenCascade measures the same body");
            }
        return volume;
    }

    [Test]
    public static void ARoundTurnsTheSquareCornersOfAPocketsMouth()
    {
        var b = K.Brep;
        var pocket = BlendCases.Pocket;   // the block 40 by 30 by 10, a pocket 20 by 14 in its top, 6 deep
        var mouth = BlendCases.Pick(pocket, m => BlendCases.Inner(m) && Near(m.Z, 10));
        Assert.Equal(4, mouth.Count);
        double whole = b.MassProperties(pocket).Volume;
        foreach (double r in new[] { 0.5, 1.5, 3.0 })
        {
            var made = b.Fillet(pocket, mouth, r);
            // Four straight strips and four quarter turns, each turn about one upright inside edge of the pocket.
            Assert.RelNear(whole - Strip(r) * 2 * (20 + 14) - 4 * Swing(r), Sound(made, $"pocket mouth, radius {r}"), 1e-10, $"radius {r}");
            var round = Made(pocket, made);
            Assert.Equal(8, round.Count, "four strips and four turns");
            Assert.Equal(19, b.FaceCount(made));
            // A turn about a square corner is a piece of a ring whose tube reaches its own axis: it comes to a point
            // on the pocket's upright edge.
            Assert.Equal(4, round.Count(f => f.Surface is TorusSurface));
            Assert.Equal(4, round.Count(f => f.Surface is CylinderSurface));
            Assert.Equal(4, round.Sum(f => f.Loops.SelectMany(l => l.Coedges).Count(c => c.Edge.IsDegenerate)), "each turn comes to a point");
            // Smooth all round: no line shows where a strip runs into a turn, or where the round runs into the top
            // or into a wall. (The only sharp edges left are the body's own.)
            Assert.Empty(Creases(made).Where(x => round.Contains(x.One) || round.Contains(x.Other)).Select(x => $"{x.One.Surface.GetType().Name}/{x.Other.Surface.GetType().Name} {x.Angle:E2}"));
            // The upright edges are shorter by the radius, and nothing else moved.
            var box = b.Bounds(made);
            Assert.Near(0, box.Min.Z, 1e-9); Assert.Near(10, box.Max.Z, 1e-9);
        }
        // Too large for the pocket's depth: the ball would have to swing round an edge that is not that long.
        var refused = Assert.Throws<KernelException>(() => b.Fillet(pocket, mouth, 6.5));
        Assert.True(refused.Message.Contains("does not fit"), refused.Message);
    }

    [Test]
    public static void ItTurnsWhereTheMouthIsOpenToAnotherFace()
    {
        var b = K.Brep;
        var notched = Notched;
        double whole = b.MassProperties(notched).Volume, r = 1.5;
        // The notch's mouth on the front face: up one side, along the floor, down the other. Two turns, and at the
        // top the round runs out through the top face.
        var front = b.Fillet(notched, BlendCases.Pick(notched, Front), r);
        Assert.RelNear(whole - Strip(r) * (6 + 16 + 6) - 2 * Swing(r), Sound(front, "notch, its mouth on the front"), 1e-10);
        Assert.Equal(15, b.FaceCount(front));
        Assert.Empty(Creases(front).Where(x => Made(notched, front).Contains(x.One) && Made(notched, front).Contains(x.Other)).Select(x => $"{x.Angle:E2}"));
        // All round the notch, on the front and on top: two such runs, which cross each other at the two outside
        // corners where the front meets the top (rounds on two edges of a square corner cross in a line).
        var all = b.Fillet(notched, BlendCases.Pick(notched, m => Front(m) || Top(m)), r);
        Assert.RelNear(whole - Strip(r) * (28 + 10 + 16 + 10) - 4 * Swing(r) + 2 * Crossed(r), Sound(all, "notch, all round its mouth"), 1e-10);
        Assert.Equal(20, b.FaceCount(all));
        Assert.Equal(2, Creases(all).Count(x => Made(notched, all).Contains(x.One) && Made(notched, all).Contains(x.Other)), "the two lines where the runs cross");
        // The same whichever edge is picked first.
        var picked = BlendCases.Pick(notched, m => Front(m) || Top(m));
        picked.Reverse();
        Assert.RelNear(b.MassProperties(all).Volume, b.MassProperties(b.Fillet(notched, picked, r)).Volume, 1e-10);
    }

    [Test]
    public static void InsideEdgesTurnRoundAnOutsideOne()
    {
        var b = K.Brep;
        // The other way about: a block standing on a block, and the four edges round its foot. They are inside
        // edges, and the upright edges of the upper block between them are outside ones. The ball rolls along the
        // foot of one side, swings round the upright edge at the corner, resting on the lower block's top, and
        // rolls on along the next side: the round goes round the foot without a line.
        var plinth = b.Boolean(BooleanOp.Union, BlendCases.Block, new[] { b.Box(BlendCases.At(10, 8, 10), 20, 14, 6) });
        var foot = BlendCases.Pick(plinth, m => BlendCases.Inner(m) && Near(m.Z, 10));
        Assert.Equal(4, foot.Count);
        double whole = b.MassProperties(plinth).Volume;
        foreach (double r in new[] { 0.5, 2.0, 4.0 })
        {
            var made = b.Fillet(plinth, foot, r);
            // What it puts on: the same strip as a round takes off an outside edge, once round the foot.
            Assert.RelNear(whole + Strip(r) * 2 * (20 + 14) + 4 * Swing(r), Sound(made, $"foot of a block on a block, radius {r}"), 1e-10, $"radius {r}");
            var round = Made(plinth, made);
            Assert.Equal(8, round.Count, "four strips and four turns");
            Assert.Equal(4, round.Sum(f => f.Loops.SelectMany(l => l.Coedges).Count(c => c.Edge.IsDegenerate)), "each turn comes to a point on an upright edge");
            Assert.Empty(Creases(made).Where(x => round.Contains(x.One) || round.Contains(x.Other)).Select(x => $"{x.One.Surface.GetType().Name}/{x.Other.Surface.GetType().Name} {x.Angle:E2}"));
        }
    }

    [Test]
    public static void ATurnAndCrossingsInOneOutline()
    {
        var b = K.Brep;
        // An L seen from above, all round its top. Five of its six corners are outside corners, where the upright
        // edge is an outside edge like the two on top: the rounds of the two top edges cross there in a line, as
        // they always have. The sixth is the inside corner of the L, where the upright edge is an inside one: there
        // the round turns.
        Vec2d[] at = { new(0, 0), new(40, 0), new(40, 10), new(10, 10), new(10, 30), new(0, 30) };
        var bracket = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(Enumerable.Range(0, 6).Select(i => (Curve2d)new LineSeg2d(at[i], at[(i + 1) % 6])).ToList()))), 0, 20);
        var top = BlendCases.Pick(bracket, m => Near(m.Z, 20));
        Assert.Equal(6, top.Count);
        double whole = b.MassProperties(bracket).Volume, r = 2;
        var made = b.Fillet(bracket, top, r);
        Assert.RelNear(whole - Strip(r) * 140 - Swing(r) + 5 * Crossed(r), Sound(made, "bracket, all round its top"), 1e-10);
        var round = Made(bracket, made);
        Assert.Equal(7, round.Count, "six strips and one turn");
        Assert.Equal(5, Creases(made).Count(x => round.Contains(x.One) && round.Contains(x.Other)), "a line at each of the five outside corners, none at the inside one");
    }

    [Test]
    public static void ItTurnsFromAChainIntoAStraightEdge()
    {
        var b = K.Brep;
        // A pocket whose outline is two straight sides running smoothly into a spline bulge, closed by a straight
        // edge at two sharp corners (ChainTests.Pocket). All round its mouth: the chain of three edges, a turn, the
        // straight edge, a turn.
        var pocket = ChainTests.Pocket;
        var mouth = BlendCases.Pick(pocket, m => Near(m.Z, 10) && m.X > 7 && m.X < 50 && m.Y > 7 && m.Y < 23);
        Assert.Equal(4, mouth.Count);
        // (How long the mouth's outline is: measured along its edges.)
        double outline = 0;
        foreach (int i in mouth)
        {
            var e = ((BrepShape)pocket).Edges()[i];
            const int steps = 20000;
            for (int j = 0; j < steps; j++) outline += Vec3d.Distance(e.At(e.T0 + (e.T1 - e.T0) * j / steps), e.At(e.T0 + (e.T1 - e.T0) * (j + 1) / steps));
        }
        double whole = b.MassProperties(pocket).Volume;
        foreach (double r in new[] { 1.0, 2.0 })
        {
            var made = b.Fillet(pocket, mouth, r);
            // Round any closed outline that turns once, sharp corners and all, the strip's cross-section goes once
            // round with it: what the round takes off is that cross-section times the way its centre of area goes,
            // the outline's length and one full turn at that centre's distance from the wall (Pappus; four quarter
            // turns of Swing are one such turn).
            Assert.RelNear(whole - Strip(r) * outline - 4 * Swing(r), Sound(made, $"tab-shaped pocket, its mouth, radius {r}"), 1e-9, $"radius {r}");
            var round = Made(pocket, made);
            Assert.Equal(6, round.Count, "three strips along the chain, the straight strip, and two turns");
            Assert.Equal(2, round.Count(f => f.Surface is TorusSurface), "the turns");
            Assert.Empty(Creases(made).Where(x => round.Contains(x.One) || round.Contains(x.Other)).Select(x => $"{x.One.Surface.GetType().Name}/{x.Other.Surface.GetType().Name} {x.Angle:E2}"));
        }
    }

    [Test]
    public static void ItTurnsACornerThatIsNotSquare()
    {
        var b = K.Brep;
        var body = Bitten;
        var mouth = BlendCases.Pick(body, Mouth);
        Assert.Equal(5, mouth.Count);
        var edges = ((BrepShape)body).Edges();
        // The two corners at the foot of the mouth: where an upright edge meets a front edge of the floor.
        var feet = mouth.Where(i => Math.Abs(edges[i].V0.P.Z - edges[i].V1.P.Z) > 1).Select(i => edges[i].V0.P.Z < edges[i].V1.P.Z ? edges[i].V0.P : edges[i].V1.P).ToList();
        Assert.Equal(2, feet.Count);
        double whole = b.MassProperties(body).Volume, last = 0;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        // (Near 1.03 the ball leaves the pocket's arc within a few thousandths of a millimetre of where it came to
        // it at one of the two corners, and at 1.0283 closer still: neither a point nor a stretch worth the name.)
        foreach (double r in new[] { 0.5, 0.95, 1.0283, 1.03, 1.1, 3, 8 })
        {
            var made = b.Fillet(body, mouth, r);
            double left = Sound(made, $"radius {r}", facets: false);
            Assert.Equal(17, b.FaceCount(made), $"radius {r}: the round on the arc, and a strip, a turn and a strip down each side");
            Assert.True(whole - left > last, $"radius {r}: a larger round takes more off");
            last = whole - left;
            // Smooth round both corners at the foot. The two turns are the only pieces of the round that are neither
            // a cylinder nor a ring, one at each foot, and each runs smoothly into the strip either side of it and
            // into the side face. Its fourth side is the stretch of the pocket's inside edge the ball has gone
            // along, and that is still an edge: the pocket's inside edge does not stop short, it closes up along
            // that stretch, from square where the floor's strip takes over to nothing where the ball left the wall.
            // (The other lines that show are elsewhere: where the uprights cross the round on top, whose third edge
            // there is sharp, and where the two floor strips meet at the block's own corner.)
            // (Edges a few thousandths of a millimetre long are passed over. Near radius 1.03 that stretch is that
            // short, and so is the piece of the next arc beside it; the sliver of the patch between the two has no
            // direction that could be measured.)
            var round = Made(body, made);
            var turns = round.Where(f => f.Surface is LoftSurface).ToList();
            Assert.Equal(2, turns.Count, $"radius {r}: one turn at each foot");
            foreach (var p in feet) Assert.True(turns.Any(f => f.Loops.SelectMany(l => l.Coedges).Any(c => Vec3d.Distance(c.Start.P, p) < 3 * r)), $"radius {r}: a turn at each foot");
            foreach (var x in Creases(made).Where(x => turns.Contains(x.One) || turns.Contains(x.Other)))
            {
                if (Vec3d.Distance(x.E.V0.P, x.E.V1.P) < 0.02 * r) continue;
                var mid = x.E.At(0.5 * (x.E.T0 + x.E.T1));
                bool insideEdge = !(round.Contains(x.One) && round.Contains(x.Other)) && Near(x.E.V0.P.Z, 13.55) && Near(x.E.V1.P.Z, 13.55) && x.Angle < Math.PI / 2 + 1e-6;
                Assert.True(insideEdge, $"radius {r}: a line shows along a turn at ({mid.X:F3} {mid.Y:F3} {mid.Z:F3}), {x.Angle:E2} ({x.One.Surface.GetType().Name}/{x.Other.Surface.GetType().Name})");
            }
            // OpenCascade does not turn these corners: it runs the two rounds into each other in a line there, which
            // takes more off (and makes two faces fewer).
            if (occ != null && r >= 3)
            {
                var theirs = occ.Fillet(occ.Deserialize(b.ToOpenCascade(body)), mouth, r);
                Assert.Equal(15, occ.FaceCount(theirs));
                Assert.True(occ.MassProperties(theirs).Volume < left - 1, $"radius {r}: turning the corner leaves more than a line there does");
            }
        }
        // Too large: the ball would have to leave the pocket's arc beyond its end.
        var refused = Assert.Throws<KernelException>(() => b.Fillet(body, mouth, 11.76));
        Assert.True(refused.Message.Contains("does not fit") && refused.Message.Contains("a corner the run turns"), refused.Message);
    }

    [Test]
    public static void PartOfAMouthEndsWhereItCouldHaveTurned()
    {
        var b = K.Brep;
        // Two of the four edges of a pocket's mouth: the run turns the corner between the two, and at each of its
        // ends, a corner it could have turned had the next edge been picked, it ends against the wall that stands
        // across it there.
        var pocket = BlendCases.Pocket;
        var two = BlendCases.Pick(pocket, m => BlendCases.Inner(m) && Near(m.Z, 10) && (Near(m.Y, 8) || Near(m.X, 10)));
        Assert.Equal(2, two.Count);
        var part = b.Fillet(pocket, two, 1.5);
        K.Check(part, "pocket mouth, two edges of four");
        Assert.Null(BlendSurveyTests.Fault((BrepShape)pocket, part, 1.5, true), "pocket mouth, two edges of four");
        // A chamfer does not turn: the two flats still meet in a line at each corner, as they did.
        var mouth = BlendCases.Pick(pocket, m => BlendCases.Inner(m) && Near(m.Z, 10));
        var bevelled = b.Chamfer(pocket, mouth, 1.5);
        K.Check(bevelled, "pocket mouth, chamfered");
        Assert.Equal(15, b.FaceCount(bevelled));
    }
}
