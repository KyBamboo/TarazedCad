using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Rounds along an arc of a circle that ends at a sharp corner (the round rim of a boss with a flat on it, the floor
/// of a D-shaped pocket, the rim of a half hole at the edge of a plate). The round is a piece of a ring, exactly,
/// that runs out through the face at each end; with the next edge round the corner rounded too, the two rounds
/// cross each other from the face they share to the corner.
/// </summary>
public static class ArcEndTests
{
    private static Vec2d P(double x, double y) => new(x, y);
    private static bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;
    private static Shape Block => BlendCases.Block;
    /// <summary>A circle of radius √72 about (20, 15) with a flat at x = 26: the outline of the boss and of the pocket.</summary>
    private static Loop2d FlatSided => new(new Curve2d[] { new LineSeg2d(P(26, 9), P(26, 21)), ArcSeg2d.FromCenterStartEnd(P(20, 15), P(26, 21), P(26, 9), true) });
    /// <summary>The block with a flat-sided boss 8 high on it.</summary>
    private static Shape Boss => K.Brep.Boolean(BooleanOp.Union, Block, new[] { K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(FlatSided)), 10, 18) });
    /// <summary>The block with a pocket of the same outline, 6 deep.</summary>
    private static Shape Pocket => K.Brep.Boolean(BooleanOp.Subtract, Block, new[] { K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(FlatSided)), 4, 20) });
    /// <summary>A quarter of a ring of square section: from 4 to 12 from the z axis, 6 high.</summary>
    private static Shape Pie
    {
        get
        {
            var section = new Loop2d(new Curve2d[] { new LineSeg2d(P(4, 0), P(12, 0)), new LineSeg2d(P(12, 0), P(12, 6)), new LineSeg2d(P(12, 6), P(4, 6)), new LineSeg2d(P(4, 6), P(4, 0)) });
            return K.Brep.Revolve(new PlanarProfile(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ), new Region2d(section)), new Axis3d(Vec3d.Zero, Vec3d.UnitZ), Math.PI / 2);
        }
    }
    /// <summary>The block with a hole of radius 6 drilled half out of its long side: its axis this far inside that side.</summary>
    private static Shape Notch(double inside) => K.Brep.Boolean(BooleanOp.Subtract, Block, new[] { K.Brep.Cylinder(BlendCases.At(20, inside, -5), 6, 20) });
    /// <summary>A boss on the block whose outline is two arcs of different circles meeting in two sharp corners.</summary>
    private static Shape Lens
    {
        get
        {
            var outline = new Loop2d(new Curve2d[] { ArcSeg2d.FromCenterStartEnd(P(20, 9), P(28, 15), P(12, 15), true), ArcSeg2d.FromCenterStartEnd(P(20, 19), P(12, 15), P(28, 15), true) });
            return K.Brep.Boolean(BooleanOp.Union, Block, new[] { K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(outline)), 10, 16) });
        }
    }
    /// <summary>A taper (10 at the foot, 6 at the top, 12 high) with a flat cut down one side at x = 4.</summary>
    private static Shape FlatTaper => K.Brep.Boolean(BooleanOp.Subtract, K.Brep.Cone(Frame3d.XY, 10, 6, 12), new[] { K.Brep.Box(BlendCases.At(4, -20, -5), 20, 40, 30) });
    private static double FromBossAxis(Vec3d m) => Math.Sqrt((m.X - 20) * (m.X - 20) + (m.Y - 15) * (m.Y - 15));
    private static double FromZ(Vec3d m) => Math.Sqrt(m.X * m.X + m.Y * m.Y);

    /// <summary>What a round of radius r takes from a whole rim, by Pappus (corner: how far from the axis the sharp edge is; centre: how far the round's own centre is).</summary>
    private static double Ring(double corner, double centre, double r) => MathX.TwoPi * (r * r * (corner + (centre - corner) / 2) - Math.PI * r * r / 4 * (centre + (corner - centre) * 4 / (3 * Math.PI)));

    /// <summary>The faces of a result that the body it was made from did not have.</summary>
    private static List<Face> NewFaces(Shape made, Shape from) => ((BrepShape)made).Faces.Where(f => !((BrepShape)from).Faces.Contains(f)).ToList();

    /// <summary>Rounds the edges, checks the body, and returns it with its volume.</summary>
    private static (BrepShape Made, double Volume) Rounded(string what, Shape s, List<int> edges, double r, int picked)
    {
        Assert.Equal(picked, edges.Count, what + ": edges picked");
        var made = (BrepShape)K.Brep.Fillet(s, edges, r);
        double volume = 0;
        foreach (var part in K.Brep.Solids(made)) volume += K.Check(part, what, null, 0.015).Volume;
        return (made, volume);
    }

    [Test]
    public static void ARoundAlongAnArcIsAPieceOfARingAndEndsOnTheFaceAtItsCorner()
    {
        var b = K.Brep;
        // Where the face at the end is square to the arc (it holds the arc's axis), the round ends in the ball's own
        // arc and everything is exact: a quarter, or a half, of what the round of the whole rim takes.
        var pie = Pie;
        double pieVolume = Math.PI * (144 - 16) / 4 * 6;
        var (outer, outerVolume) = Rounded("pie, outer top arc", pie, BlendCases.Pick(pie, m => Near(m.Z, 6) && Near(FromZ(m), 12)), 1.5, 1);
        Assert.RelNear(pieVolume - Ring(12, 10.5, 1.5) / 4, outerVolume, 1e-12, "pie, outer top arc");
        var (inner, innerVolume) = Rounded("pie, inner top arc", pie, BlendCases.Pick(pie, m => Near(m.Z, 6) && Near(FromZ(m), 4)), 1, 1);
        Assert.RelNear(pieVolume - Ring(4, 5, 1) / 4, innerVolume, 1e-12, "pie, inner top arc");
        var onLine = Notch(0);
        var (half, halfVolume) = Rounded("half hole, rim", onLine, BlendCases.Pick(onLine, m => Near(m.Z, 10) && m.Y > 5 && m.Y < 7 && Math.Abs(m.X - 20) < 1), 1, 1);
        Assert.RelNear(12000 - Math.PI * 36 * 10 / 2 - Ring(6, 7, 1) / 2, halfVolume, 1e-12, "half hole, rim");
        foreach (var (made, from, r) in new[] { (outer, pie, 1.5), (inner, pie, 1.0), (half, onLine, 1.0) })
        {
            // One new round face, a ring whose tube has the round's radius; its two ends are arcs of that radius.
            var ring = NewFaces(made, from).Single(f => f.Surface is TorusSurface);
            Assert.Near(r, ((TorusSurface)ring.Surface).Rt, 1e-12, "the ring's tube");
            var ends = ring.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).Where(e => e.Curve is Ellipse3 c && c.IsCircle(out double radius) && Math.Abs(radius - r) < 1e-9).ToList();
            Assert.Equal(2, ends.Count, "the round ends in two arcs of the ball's radius");
        }

        // Where the face at the end is not square to the arc (the flat on a boss, parallel to the boss's axis), the
        // round is the same piece of a ring; its end is the curve in which the ring passes through the flat, which
        // has no formula of its own and is followed on both.
        var boss = Boss;
        double bossVolume = b.MassProperties(boss).Volume;
        var (rim, rimVolume) = Rounded("boss, the round part of its top", boss, BlendCases.Pick(boss, m => Near(m.Z, 18) && m.X < 25), 1.5, 1);
        Assert.Equal(10, b.FaceCount(rim));
        var round = NewFaces(rim, boss).Single(f => f.Surface is TorusSurface);
        var torus = (TorusSurface)round.Surface;
        Assert.Near(Math.Sqrt(72) - 1.5, torus.R, 1e-12, "the ring's own radius: the boss's less the round's");
        Assert.Near(1.5, torus.Rt, 1e-12, "the ring's tube");
        var endCurves = round.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).Where(e => e.Curve is BSpline3).ToList();
        Assert.Equal(2, endCurves.Count, "two end curves");
        foreach (var e in endCurves)
            for (int i = 0; i <= 20; i++)
            {
                var p = e.At(e.T0 + (e.T1 - e.T0) * i / 20);
                Assert.True(Math.Abs(p.X - 26) < 1e-7, "the end curve lies on the flat");
                Assert.True(Math.Abs(torus.Offset(p, new Vec2d(double.NaN, double.NaN))) < 1e-7, "the end curve lies on the ring");
            }
        // The flat keeps one outline: each top corner replaced by an end curve, its top edge shorter by what the two take.
        var flat = rim.Faces.Single(f => f.Surface is PlaneSurface && Math.Abs(f.Outward(0, 0).Normalized().X - 1) < 1e-9 && f.Loops.SelectMany(l => l.Coedges).Any(c => Near(c.Edge.At(c.Edge.T0).X, 26)));
        Assert.True(endCurves.All(e => flat.Loops.SelectMany(l => l.Coedges).Any(c => ReferenceEquals(c.Edge, e))), "the flat's outline has both end curves");
        var topEdge = flat.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).Single(e => e.Curve is Line3 && Near(e.V0.P.Z, 18) && Near(e.V1.P.Z, 18));
        // (The ring leaves the top face along a circle of radius √72 − 1.5 about the boss's axis; that circle
        // meets the flat's line, 6 from the axis, this far either side of the middle.)
        double reach = Math.Sqrt((Math.Sqrt(72) - 1.5) * (Math.Sqrt(72) - 1.5) - 36);
        Assert.Near(2 * reach, Vec3d.Distance(topEdge.V0.P, topEdge.V1.P), 1e-9, "the flat's top edge, cut back to where the round leaves the top face");

        // Inside the same way: the floor of a pocket of the same outline. What the round adds in the pocket is
        // what the round took off the boss, the same shape turned over.
        var pocket = Pocket;
        double pocketVolume = b.MassProperties(pocket).Volume;
        var (floor, floorVolume) = Rounded("pocket, the round part of its floor", pocket, BlendCases.Pick(pocket, m => Near(m.Z, 4) && m.X < 25), 1.5, 1);
        Assert.True(NewFaces(floor, pocket).Count(f => f.Surface is TorusSurface) == 1, "pocket floor: a ring");
        Assert.True(floorVolume > pocketVolume, "an inside round adds");
        Assert.Near(bossVolume - rimVolume, floorVolume - pocketVolume, 1e-7, "the pocket's round adds what the boss's takes");

        // The body lying any way up.
        var lean = Mat4d.Translate(5, -3, 2) * Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.7);
        var tilted = b.Transform(boss, lean);
        var (_, tiltedVolume) = Rounded("tilted boss, the round part of its top", tilted, BlendCases.Pick(tilted, m => { var back = lean.Inverse().TransformPoint(m); return Near(back.Z, 18) && back.X < 25; }), 1.5, 1);
        Assert.Near(rimVolume, tiltedVolume, 1e-7, "the same round on the body turned");

        // The same kind of boss made another way: a whole post joined on, then a flat cut on the side away from the
        // post's seam. (Tidying takes the seam out of what is left of the wall, so the rim is one arc again.) Rounded,
        // it is the body made from a sketched outline.
        var sketched = new Loop2d(new Curve2d[] { new LineSeg2d(P(14, 15 + Math.Sqrt(28)), P(14, 15 - Math.Sqrt(28))), ArcSeg2d.FromCenterStartEnd(P(20, 15), P(14, 15 - Math.Sqrt(28)), P(14, 15 + Math.Sqrt(28)), true) });
        var plain = b.Boolean(BooleanOp.Union, Block, new[] { b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(sketched)), 10, 18) });
        var cutFlat = b.Boolean(BooleanOp.Subtract, b.Boolean(BooleanOp.Union, Block, new[] { b.Cylinder(BlendCases.At(20, 15, 10), 8, 8) }), new[] { b.Box(BlendCases.At(4, 0, 10), 10, 30, 10) });
        Assert.RelNear(b.MassProperties(plain).Volume, b.MassProperties(cutFlat).Volume, 1e-12, "the two ways of making the boss");
        var (_, plainVolume) = Rounded("sketched boss, rim", plain, BlendCases.Pick(plain, m => Near(m.Z, 18) && m.X > 14.5), 1.5, 1);
        var (_, cutVolume) = Rounded("post with a flat cut on it, rim", cutFlat, BlendCases.Pick(cutFlat, m => Near(m.Z, 18) && m.X > 14.5), 1.5, 1);
        Assert.Near(plainVolume, cutVolume, 1e-9, "the rim, made either way");
        var (_, plainTop) = Rounded("sketched boss, top", plain, BlendCases.Pick(plain, m => Near(m.Z, 18)), 1.5, 2);
        var (_, cutTop) = Rounded("post with a flat cut on it, top", cutFlat, BlendCases.Pick(cutFlat, m => Near(m.Z, 18)), 1.5, 2);
        Assert.Near(plainTop, cutTop, 1e-9, "the whole top, made either way");

        // A half hole whose axis is inside the plate's side: the side cuts the rim's round at a slant.
        var notch = Notch(2);
        var (_, notchVolume) = Rounded("notch, rim", notch, BlendCases.Pick(notch, m => Near(m.Z, 10) && m.Y > 5 && m.Y < 9 && Math.Abs(m.X - 20) < 1), 1, 1);
        Assert.True(notchVolume < b.MassProperties(notch).Volume);
    }

    [Test]
    public static void TwoRoundsCrossEachOtherAtASharpCorner()
    {
        var b = K.Brep;
        // The whole top of the flat-sided boss: the ring along its round rim and the cylinder along the flat's edge.
        var boss = Boss;
        double bossVolume = b.MassProperties(boss).Volume;
        var (top, topVolume) = Rounded("boss, top", boss, BlendCases.Pick(boss, m => Near(m.Z, 18)), 1.5, 2);
        Assert.Equal(11, b.FaceCount(top));
        var ring = NewFaces(top, boss).Single(f => f.Surface is TorusSurface);
        var rod = NewFaces(top, boss).Single(f => f.Surface is CylinderSurface c && Math.Abs(c.A.Length - 1.5) < 1e-9 && Math.Abs(Math.Abs(c.C.Normalized().Y) - 1) < 1e-9);
        // They share two edges, one at each corner: the curve in which they cross, from a point on the top face
        // (where the two lines along which they leave it cross) to the corner where the flat, the wall and both
        // rounds meet, one radius below the top.
        var crossings = ring.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).Where(e => rod.Loops.SelectMany(l => l.Coedges).Any(c => ReferenceEquals(c.Edge, e))).ToList();
        Assert.Equal(2, crossings.Count, "the rounds share two edges");
        double reach = Math.Sqrt((Math.Sqrt(72) - 1.5) * (Math.Sqrt(72) - 1.5) - 4.5 * 4.5);
        foreach (var e in crossings)
        {
            Assert.True(e.Curve is BSpline3, "a curve followed on both rounds");
            for (int i = 0; i <= 20; i++)
            {
                var p = e.At(e.T0 + (e.T1 - e.T0) * i / 20);
                Assert.True(Math.Abs(ring.Surface.Offset(p, new Vec2d(double.NaN, double.NaN))) < 1e-7, "the crossing lies on the ring");
                Assert.True(Math.Abs(rod.Surface.Offset(p, new Vec2d(double.NaN, double.NaN))) < 1e-7, "the crossing lies on the cylinder");
            }
            var (high, low) = e.V0.P.Z > e.V1.P.Z ? (e.V0.P, e.V1.P) : (e.V1.P, e.V0.P);
            double side = Math.Sign(high.Y - 15);
            K.Near(new Vec3d(24.5, 15 + side * reach, 18), high, 1e-8, "the crossing starts on the top face");
            K.Near(new Vec3d(26, 15 + side * 6, 16.5), low, 1e-8, "the crossing ends at the corner on the wall");
        }
        // The flat is left with four straight edges: the curve the ring alone would end in is used up.
        var flat = top.Faces.Single(f => f.Surface is PlaneSurface && Math.Abs(f.Outward(0, 0).Normalized().X - 1) < 1e-9 && f.Loops.SelectMany(l => l.Coedges).Any(c => Near(c.Edge.At(c.Edge.T0).X, 26)));
        Assert.True(flat.Loops.Single().Coedges.Count == 4 && flat.Loops.Single().Coedges.All(c => c.Edge.Curve is Line3), "the flat has four straight edges");

        // Inside: the whole floor of the pocket. It gains what the boss's top lost.
        var pocket = Pocket;
        var (floor, floorVolume) = Rounded("pocket, floor", pocket, BlendCases.Pick(pocket, m => Near(m.Z, 4)), 1.5, 2);
        Assert.Equal(11, b.FaceCount(floor));
        Assert.Near(bossVolume - topVolume, floorVolume - b.MassProperties(pocket).Volume, 1e-7, "the pocket's floor gains what the boss's top loses");

        // Whichever edge is named first, and the body lying any way up.
        var reversed = BlendCases.Pick(boss, m => Near(m.Z, 18));
        reversed.Reverse();
        Assert.Near(topVolume, b.MassProperties(b.Fillet(boss, reversed, 1.5)).Volume, 1e-9, "the edges named the other way round");
        var lean = Mat4d.Translate(5, -3, 2) * Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.7);
        var tilted = b.Transform(boss, lean);
        var (_, tiltedVolume) = Rounded("tilted boss, top", tilted, BlendCases.Pick(tilted, m => Near(lean.Inverse().TransformPoint(m).Z, 18)), 1.5, 2);
        Assert.Near(topVolume, tiltedVolume, 1e-7, "the same rounds on the body turned");

        // Other corners of the kind: the rim of a half hole with the plate's edge either side of it (three edges),
        // the whole top outline of the quarter ring (two arcs and two straight edges, four corners), two arcs of
        // different circles (two rings crossing), and the foot of the flat-sided taper (a ring on a cone and a
        // cylinder on its flat).
        var notch = Notch(2);
        var (notched, _) = Rounded("notch, rim and the edge it ends on", notch, BlendCases.Pick(notch, m => Near(m.Z, 10) && m.Y < 9 && (Math.Abs(m.X - 20) < 1 || Near(m.Y, 0))), 1, 3);
        Assert.Equal(11, b.FaceCount(notched));
        var pie = Pie;
        var (outline, _) = Rounded("pie, top outline", pie, BlendCases.Pick(pie, m => Near(m.Z, 6)), 1, 4);
        Assert.Equal(2, NewFaces(outline, pie).Count(f => f.Surface is TorusSurface), "pie: two rings");
        var lens = Lens;
        var (lensTop, _) = Rounded("lens, top", lens, BlendCases.Pick(lens, m => Near(m.Z, 16)), 1, 2);
        Assert.Equal(2, NewFaces(lensTop, lens).Count(f => f.Surface is TorusSurface), "lens: two rings");
        var taper = FlatTaper;
        var (foot, _) = Rounded("flat-sided taper, foot", taper, BlendCases.Pick(taper, m => Near(m.Z, 0)), 1.5, 2);
        Assert.Equal(6, b.FaceCount(foot));
        // And its top, where the two rounds leave the wall beside the corner at different heights (the ring leaves
        // the cone higher up than the cylinder leaves the flat): the cylinder's side line then comes in a little
        // past the ring's own end, over the top face the ring runs into, and its end is followed there.
        foreach (double r in new[] { 0.5, 1, 2 })
        {
            var (narrow, _) = Rounded($"flat-sided taper, top, radius {r}", taper, BlendCases.Pick(taper, m => Near(m.Z, 12)), r, 2);
            Assert.Equal(6, b.FaceCount(narrow));
            Assert.Equal(1, NewFaces(narrow, taper).Count(f => f.Surface is TorusSurface), "taper: a ring");
            Assert.Equal(1, NewFaces(narrow, taper).Count(f => f.Surface is CylinderSurface), "taper: and a cylinder");
        }
    }

    [Test]
    public static void RoundsAtSharpCornersAgreeWithOpenCascade()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var closing = occ;
        var b = K.Brep;
        Shape boss = Boss, pocket = Pocket, pie = Pie, notch = Notch(2), lens = Lens, taper = FlatTaper;
        int compared = 0;
        foreach (var (name, s, edges, r) in new (string, Shape, List<int>, double)[]
        {
            ("boss, the round part of its top", boss, BlendCases.Pick(boss, m => Near(m.Z, 18) && m.X < 25), 1.5),
            ("boss, top", boss, BlendCases.Pick(boss, m => Near(m.Z, 18)), 1.5),
            ("pocket, the round part of its floor", pocket, BlendCases.Pick(pocket, m => Near(m.Z, 4) && m.X < 25), 1.5),
            ("pocket, floor", pocket, BlendCases.Pick(pocket, m => Near(m.Z, 4)), 1.5),
            ("notch, rim", notch, BlendCases.Pick(notch, m => Near(m.Z, 10) && m.Y > 5 && m.Y < 9 && Math.Abs(m.X - 20) < 1), 1),
            ("notch, rim and the edge it ends on", notch, BlendCases.Pick(notch, m => Near(m.Z, 10) && m.Y < 9 && (Math.Abs(m.X - 20) < 1 || Near(m.Y, 0))), 1),
            ("pie, outer top arc", pie, BlendCases.Pick(pie, m => Near(m.Z, 6) && Near(FromZ(m), 12)), 1.5),
            ("pie, top outline", pie, BlendCases.Pick(pie, m => Near(m.Z, 6)), 1),
            ("lens, one arc", lens, BlendCases.Pick(lens, m => Near(m.Z, 16) && m.Y > 15), 1),
            ("lens, top", lens, BlendCases.Pick(lens, m => Near(m.Z, 16)), 1),
            ("flat-sided taper, the round part of its narrow end", taper, BlendCases.Pick(taper, m => Near(m.Z, 12) && m.X < 3.9), 1),
            ("flat-sided taper, foot", taper, BlendCases.Pick(taper, m => Near(m.Z, 0)), 1.5),
            ("flat-sided taper, top", taper, BlendCases.Pick(taper, m => Near(m.Z, 12)), 1),
        })
        {
            Assert.True(edges.Count > 0, name + ": edges picked");
            var made = b.Fillet(s, edges, r);
            double volume = b.MassProperties(made).Volume;
            // OpenCascade takes the result as a sound body. (It measures it by the fitted curves' traces on the
            // faces, which it is handed to within 1e-7 mm: its own figure for the same body is that much less sharp.)
            var handed = occ.Deserialize(b.ToOpenCascade(made));
            Assert.True(occ.IsValid(handed, out var problem), $"{name}: OpenCascade finds fault with the result ({problem})");
            Assert.RelNear(volume, occ.MassProperties(handed).Volume, 2e-6, name + ": volume as OpenCascade measures it");
            // And its own fillet of the same edges is the same thing: the same number of faces, the same volume to
            // a part in five million (its rounds at such corners are fitted surfaces).
            var theirs = occ.Fillet(occ.Deserialize(b.ToOpenCascade(s)), edges, r);
            Assert.Equal(occ.FaceCount(theirs), b.FaceCount(made), name + ": faces against OpenCascade's own");
            Assert.RelNear(occ.MassProperties(theirs).Volume, volume, 2e-7, name + ": volume against OpenCascade's own");
            compared++;
            // Saved and loaded: the same body. Written to a STEP file and read back by OpenCascade: a sound body
            // with the same faces and the same volume (STEP holds the curves themselves, not their traces).
            Assert.RelNear(volume, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, name + ": saved and loaded");
            string path = Path.Combine(Path.GetTempPath(), $"tarazed-arc-{Guid.NewGuid():N}.step");
            try
            {
                b.ExportStep(path, new[] { new ExportItem(name, made, null, Mat4d.Identity) });
                var read = occ.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).Single().Shape!;
                Assert.True(occ.IsValid(read, out var wrong), $"{name}: the STEP file read back is not valid ({wrong})");
                Assert.Equal(b.FaceCount(made), occ.FaceCount(read), name + ": faces read back from STEP");
                Assert.RelNear(volume, occ.MassProperties(read).Volume, 2e-6, name + ": volume read back from STEP");
            }
            finally { File.Delete(path); }
        }
        Assert.Equal(13, compared);
    }

    [Test]
    public static void WhatASharpCornerDoesNotAllowIsRefused()
    {
        var b = K.Brep;
        void Refused(string what, Shape s, List<int> edges, double r, string why)
        {
            Assert.True(edges.Count > 0, what + ": edges picked");
            try { b.Fillet(s, edges, r); Assert.True(false, what + ": should have been refused"); }
            catch (KernelException e) { Assert.True(e.Message.Contains(why), $"{what}: refused for another reason ({e.Message})"); }
        }
        Shape boss = Boss, pocket = Pocket, lens = Lens, taper = FlatTaper;
        // A round so large that the line along which it leaves the top face never reaches the flat: it does not
        // end on the flat's edge at all. Since v148 that is said as what it is, a round that does not fit, with the
        // radius at which the ball does come clear of the flat; and at that radius the round is made.
        var topArc = BlendCases.Pick(boss, m => Near(m.Z, 18) && m.X < 25);
        Refused("boss, the round part of its top, large", boss, topArc, 3, "does not fit: the round has nowhere to end at the corner where a picked edge ends");
        Refused("boss, the round part of its top, large: the radius said", boss, topArc, 3, "with a radius of about 2.3 or less it does");
        K.Check(b.Fillet(boss, topArc, 2.3), "boss, the round part of its top, at the radius said");
        // An outside edge that ends where an inside edge comes up (the mouth of the pocket: its round rim ends at
        // the upright inside corner between wall and flat), and an inside edge that ends at an outside one (the
        // foot of the lens): refused once, since all round the mouth the round turns that corner. Picked by itself
        // the pocket's rim ends there instead, against the one face that stands across its end, which still cuts
        // it off (see BlendSurveyTests.ARoundEndsAtACornerWhereOneFaceGoesOnAndTheOtherStops). The foot of the
        // lens is tried the same way now and is still refused: its end there cannot be followed closely enough.
        var rim = BlendCases.Pick(pocket, m => Near(m.Z, 10) && m.X < 25 && FromBossAxis(m) < 9);
        Assert.True(rim.Count > 0, "pocket, the round part of its mouth: edges picked");
        var ended = b.Fillet(pocket, rim, 1);
        K.Check(ended, "pocket, the round part of its mouth");
        Assert.Null(BlendSurveyTests.Fault((BrepShape)pocket, ended, 1, true), "pocket, the round part of its mouth");
        Refused("lens, foot", lens, BlendCases.Pick(lens, m => Near(m.Z, 10) && m.X > 11 && m.X < 29 && m.Y > 10 && m.Y < 20), 1, "cannot round here yet");
        // Two rounds at the top of the flat-sided taper, so large that the cylinder's end is never clear of the ring
        // by a tenth of the radius at any whole step past the corner. Refused for that until v88; found now by
        // the second, finer look (Rolling: RunOut), and the same body as OpenCascade's own.
        var largeTop = b.Fillet(taper, BlendCases.Pick(taper, m => Near(m.Z, 12)), 2.5);
        K.Check(largeTop, "flat-sided taper, top, large");
        Assert.True(b.MassProperties(largeTop).Volume < b.MassProperties(taper).Volume, "flat-sided taper, top, large: takes away");
        if (OcctKernel.TryCreate(out var other, out _) && other != null)
        {
            using var done = other;
            Assert.RelNear(other.MassProperties(other.Fillet(other.Deserialize(b.ToOpenCascade((BrepShape)taper)), BlendCases.Pick(taper, m => Near(m.Z, 12)), 2.5)).Volume, b.MassProperties(largeTop).Volume, 1e-7, "flat-sided taper, top, large: OpenCascade's own");
        }

        // The combined kernel hands these to OpenCascade.
        if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) return;
        using var k = new HybridKernel(occ);
        var block = k.Box(Frame3d.XY, 40, 30, 10);
        var both = k.Boolean(BooleanOp.Union, block, new[] { k.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(FlatSided)), 10, 18) });
        Assert.True(((HybridShape)both).IsNative);
        List<int> Pick(Shape s, Func<Vec3d, bool> want) => BlendCases.Pick(((HybridShape)s).Native!, want);
        var rounded = k.Fillet(both, Pick(both, m => Near(m.Z, 18)), 1.5);
        Assert.True(((HybridShape)rounded).IsNative, "the boss's top rounded by the Tarazed kernel");
        var large = k.Fillet(both, Pick(both, m => Near(m.Z, 18) && m.X < 25), 3);
        Assert.False(((HybridShape)large).IsNative, "the large round handed to OpenCascade");
        Assert.True(k.IsValid(large, out var problem), problem);
    }
}
