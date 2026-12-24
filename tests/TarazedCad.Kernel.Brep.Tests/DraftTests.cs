using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Draft by the Tarazed kernel beyond flat-sided blocks: walls beside rounds they ran into smoothly, faces a hole comes
/// out of, a post with a flat on it, rounded pockets and tongues, a body with a spline side. Each case is a body, the
/// faces to tilt, the neutral plane and the angle.
/// </summary>
internal static class DraftCases
{
    private static Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);
    private static Vec2d P(double x, double y) => new(x, y);
    private static Loop2d Ring(params Vec2d[] p) => new(Enumerable.Range(0, p.Length).Select(i => (Curve2d)new LineSeg2d(p[i], p[(i + 1) % p.Length])).ToList());
    private static List<int> Faces(Shape s, Func<Vec3d, Vec3d, Surface, bool> want)
    {
        var fs = ((BrepShape)s).Faces.ToList();
        var list = new List<int>();
        for (int i = 0; i < fs.Count; i++)
        {
            // A point for the face: the middle of the middles of its outer edges (within a flat face; near enough to a
            // round one to say where it is). Its outward direction: at the middle of its first edge.
            var c = fs[i].Loops[0].Coedges[0];
            var uv = c.Pcurve.At(0.5 * (c.Edge.T0 + c.Edge.T1));
            var real = fs[i].Loops[0].Coedges.Where(x => !x.Edge.IsDegenerate).ToList();
            var at = real.Aggregate(Vec3d.Zero, (sum, x) => sum + x.Edge.At(0.5 * (x.Edge.T0 + x.Edge.T1))) / real.Count;
            if (want(at, fs[i].Outward(uv.X, uv.Y).Normalized(), fs[i].Surface)) list.Add(i);
        }
        return list;
    }
    /// <param name="F">The numbers of the faces to tilt.</param>
    /// <param name="Deg">The angle, in degrees.</param>
    public sealed record Case(string Name, Shape S, List<int> F, Vec3d Pull, Plane3d Neutral, double Deg);
    public static List<Case> Cases()
    {
        var b = K.Brep;
        bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;
        var up = Vec3d.UnitZ;
        Plane3d Z(double z) => new(new Vec3d(0, 0, z), up);
        var block = b.Box(Frame3d.XY, 40, 30, 10);
        var plate = BlendCases.Plate;
        bool Side(Vec3d p, Vec3d n, Surface f) => Math.Abs(n.Z) < 0.1;
        var list = new List<Case>();
        void Add(string name, Shape s, Func<Vec3d, Vec3d, Surface, bool> want, Plane3d neutral, double deg, Vec3d? pull = null) => list.Add(new Case(name, s, Faces(s, want), pull ?? up, neutral, deg));

        Add("block sides, floor", block, Side, Z(0), 5);
        Add("block sides, top", block, Side, Z(10), 5);
        Add("block sides, middle (parting line)", block, Side, Z(5), 5);
        Add("block sides, plane above the body", block, Side, Z(25), 3);
        Add("block one side -8", block, (p, n, f) => n.X > 0.9, Z(0), -8);
        Add("block two neighbouring sides", block, (p, n, f) => n.X > 0.9 || n.Y > 0.9, Z(0), 6);
        Add("rounded plate, all sides", plate, Side, Z(0), 5);
        Add("rounded plate, flats only", plate, (p, n, f) => Side(p, n, f) && f is PlaneSurface, Z(0), 5);
        Add("rounded plate, one flat", plate, (p, n, f) => n.X > 0.9, Z(0), 5);
        // top edges eased, then the sides drafted
        var eased = b.Fillet(block, BlendCases.Pick(block, m => Near(m.Z, 10)), 2);
        Add("eased top, sides", eased, (p, n, f) => Side(p, n, f) && f is PlaneSurface, Z(0), 4);
        var easedPlate = b.Fillet(plate, BlendCases.Pick(plate, m => Near(m.Z, 10)), 2);
        Add("rounded plate with eased top, all sides", easedPlate, (p, n, f) => Side(p, n, f) && p.Z < 7.9, Z(0), 4);
        var chamfered = b.Chamfer(block, BlendCases.Pick(block, m => Near(m.Z, 10)), 2);
        Add("chamfered top, all sides", chamfered, Side, Z(0), 4);
        Add("chamfered top, one side", chamfered, (p, n, f) => n.X > 0.9, Z(0), 4);
        // holes
        var drilled = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(At(20, 15, -5), 6, 20) });
        Add("drilled, hole wall", drilled, (p, n, f) => f is CylinderSurface, Z(0), 4);
        Add("drilled, sides (hole untouched)", drilled, Side, Z(0), 4);
        var cross = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(new Frame3d(new Vec3d(-5, 15, 5), Vec3d.UnitY, Vec3d.UnitZ), 3, 50) });
        Add("cross hole, the two sides it leaves by", cross, (p, n, f) => Math.Abs(n.X) > 0.9, Z(0), 5);
        Add("cross hole, the other two sides", cross, (p, n, f) => Math.Abs(n.Y) > 0.9, Z(0), 5);
        var sunk = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cone(At(20, 15, 6), 3, 7, 4.0001), b.Cylinder(At(20, 15, -5), 3, 20) });
        Add("countersunk hole, sides", sunk, Side, Z(0), 5);
        // bosses, ribs, pockets
        var bossed = b.Boolean(BooleanOp.Union, block, new[] { b.Cylinder(At(20, 15, 10), 6, 8) });
        Add("boss wall, neutral at its foot", bossed, (p, n, f) => f is CylinderSurface, Z(10), 6);
        Add("boss wall, neutral at its top", bossed, (p, n, f) => f is CylinderSurface, Z(18), 6);
        Add("bossed block, block sides", bossed, (p, n, f) => Side(p, n, f) && f is PlaneSurface, Z(0), 5);
        var filletedBoss = b.Fillet(bossed, BlendCases.Pick(bossed, m => Near(m.Z, 10) && Math.Abs(Math.Sqrt((m.X - 20) * (m.X - 20) + (m.Y - 15) * (m.Y - 15)) - 6) < 0.1), 1.5);
        Add("boss with rounded foot, boss wall", filletedBoss, (p, n, f) => f is CylinderSurface, Z(18), 4);
        var rib = b.Boolean(BooleanOp.Union, block, new[] { b.Box(At(8, 13, 10), 24, 4, 12) });
        Add("rib, long sides", rib, (p, n, f) => Math.Abs(n.Y) > 0.9 && p.Z > 10.1, Z(10), 3);
        Add("rib, all four sides", rib, (p, n, f) => Side(p, n, f) && p.Z > 10.1, Z(10), 3);
        Add("rib, all four sides, neutral at top", rib, (p, n, f) => Side(p, n, f) && p.Z > 10.1, Z(22), 3);
        var flushRib = b.Boolean(BooleanOp.Union, block, new[] { b.Box(At(0, 13, 10), 40, 4, 12) });
        Add("rib flush with the block's ends, long sides", flushRib, (p, n, f) => Math.Abs(n.Y) > 0.9 && p.Z > 10.1, Z(10), 3);
        Add("rib flush with the block's ends, an end (one face with the block's)", flushRib, (p, n, f) => n.X > 0.9, Z(0), 3);
        var pocket = BlendCases.Pocket;
        Add("pocket walls", pocket, (p, n, f) => Side(p, n, f) && BlendCases.Inner(p) && p.Z > 3, Z(10), -5);
        var slotPocket = b.Boolean(BooleanOp.Subtract, block, new[] { b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(BlendCases.SlotOutline)), 4, 20) });
        Add("round-ended pocket walls", slotPocket, (p, n, f) => Side(p, n, f) && BlendCases.Inner(p) && p.Z > 3, Z(10), -5);
        Add("round-ended pocket, flats only, the other way", slotPocket, (p, n, f) => Side(p, n, f) && BlendCases.Inner(p) && p.Z > 3, Z(10), 5);
        Add("round-ended pocket, all four walls", slotPocket, (p, n, f) => Side(p, n, f) && p.X > 4 && p.X < 36 && p.Y > 9 && p.Y < 21 && p.Z > 3, Z(10), -5);
        var slotted = BlendCases.Slotted;
        Add("slot right through, its walls", slotted, (p, n, f) => Side(p, n, f) && BlendCases.Inner(p), Z(0), -3);
        var tongue = b.Boolean(BooleanOp.Union, block, new[] { b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(BlendCases.SlotOutline)), 10, 18) });
        Add("round-ended tongue walls", tongue, (p, n, f) => Side(p, n, f) && p.Z > 10.1, Z(10), 5);
        Add("round-ended tongue, flats only", tongue, (p, n, f) => Side(p, n, f) && p.Z > 10.1 && f is PlaneSurface, Z(10), 5);
        // profiles
        var bracket = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(Ring(P(0, 0), P(40, 0), P(40, 10), P(10, 10), P(10, 30), P(0, 30)))), 0, 20);
        Add("L bracket, all sides", bracket, Side, Z(0), 4);
        Add("L bracket, the inside corner's two", bracket, (p, n, f) => (n.Y > 0.9 && Near(p.Y, 10)) || (n.X > 0.9 && Near(p.X, 10)), Z(0), 4);
        var wedge = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(Ring(P(0, 0), P(40, 0), P(10, 25)))), 0, 15);
        Add("three-sided prism, all sides", wedge, Side, Z(0), 6);
        var hex = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(Ring(Enumerable.Range(0, 6).Select(i => P(12 * Math.Cos(i * Math.PI / 3), 12 * Math.Sin(i * Math.PI / 3))).ToArray()))), 0, 15);
        Add("hexagon, all sides", hex, Side, Z(0), 5);
        Add("hexagon, every other side", hex, (p, n, f) => Side(p, n, f) && (Math.Abs(n.Y) > 0.99 || n.X * n.Y < -0.1 && false || Math.Abs(Math.Atan2(n.Y, n.X) * 3 / Math.PI - Math.Round(Math.Atan2(n.Y, n.X) * 3 / Math.PI / 2) * 2) < 0.6), Z(0), 5);
        // a D: a post with a flat; a keyhole: circle and a slot
        var post = b.Cylinder(Frame3d.XY, 10, 20);
        Add("post wall", post, (p, n, f) => f is CylinderSurface, Z(0), 3);
        Add("post wall, neutral in the middle", post, (p, n, f) => f is CylinderSurface, Z(10), 3);
        var dee = b.Boolean(BooleanOp.Subtract, post, new[] { b.Box(At(6, -20, -5), 20, 40, 30) });
        Add("post with a flat, wall and flat", dee, Side, Z(0), 3);
        Add("post with a flat, the flat only", dee, (p, n, f) => f is PlaneSurface && Side(p, n, f), Z(0), 3);
        Add("post with a flat, the wall only", dee, (p, n, f) => f is CylinderSurface, Z(0), 3);
        var keyhole = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(At(15, 15, -5), 5, 20), b.Box(At(15, 13, -5), 14, 4, 20) });
        Add("keyhole right through, its walls", keyhole, (p, n, f) => Side(p, n, f) && p.X > 9 && p.X < 30 && p.Y > 9 && p.Y < 21, Z(0), -3);
        // a spline side
        var wavy = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new LineSeg2d(P(0, 0), P(40, 0)), new LineSeg2d(P(40, 0), P(40, 20)), SplineSeg2d.Interpolate(new[] { P(40, 20), P(30, 26), P(20, 21), P(10, 27), P(0, 20) }), new LineSeg2d(P(0, 20), P(0, 0)) }))), 0, 12);
        Add("wavy block, the flat sides", wavy, (p, n, f) => Side(p, n, f) && f is PlaneSurface, Z(0), 4);
        Add("wavy block, the flat side away from the wave", wavy, (p, n, f) => n.Y < -0.9, Z(0), 4);
        Add("wavy block, the wavy side", wavy, (p, n, f) => Side(p, n, f) && f is not PlaneSurface, Z(0), 4);
        // hollowed
        var shell = b.Shell(block, Faces(block, (p, n, f) => n.Z > 0.9), 2);
        Add("open box, outside walls", shell, (p, n, f) => Side(p, n, f) && (Near(p.X, 0) || Near(p.X, 40) || Near(p.Y, 0) || Near(p.Y, 30)), Z(0), 3);
        Add("open box, inside walls", shell, (p, n, f) => Side(p, n, f) && !(Near(p.X, 0) || Near(p.X, 40) || Near(p.Y, 0) || Near(p.Y, 30)), Z(10), -3);
        // pulled sideways; too far
        Add("block top and bottom, pulled along x", block, (p, n, f) => Math.Abs(n.Z) > 0.9, new Plane3d(Vec3d.Zero, Vec3d.UnitX), 4, Vec3d.UnitX);
        Add("block sides, 80 degrees (the top goes)", block, Side, Z(0), 80);
        Add("thin rib, 20 degrees (its top goes)", rib, (p, n, f) => Math.Abs(n.Y) > 0.9 && p.Z > 10.1, Z(10), 20);
        return list;
    }
}

public static class DraftTests
{
    private static Shape Drafted(IGeometryKernel k, Shape s, DraftCases.Case c) => k.Draft(s, c.F, c.Pull, c.Neutral, c.Deg * Math.PI / 180);

    /// <summary>What the Tarazed kernel is expected to refuse (the make-up of the body would change, or the face is of a kind that is not tilted), with part of the reason.</summary>
    private static readonly Dictionary<string, string> Refused = new()
    {
        ["cross hole, the other two sides"] = "only flat faces",
        ["round-ended pocket walls"] = "a corner would come apart",
        ["block sides, 80 degrees (the top goes)"] = "an edge would turn round",
        ["thin rib, 20 degrees (its top goes)"] = "shrink to nothing",
    };

    /// <summary>
    /// Cases OpenCascade's own draft gets wrong or cannot be held against: where a tilted wall cuts into a round it
    /// ran into smoothly, its result is a valid body of another volume (the four below are checked by formula in
    /// <see cref="TiltedWallsCutIntoTheRoundsBesideThem"/>); a body with a spline side it measures a ten-thousandth
    /// differently from this kernel before anything is done to it.
    /// </summary>
    private static readonly HashSet<string> NotByOpenCascade = new()
    {
        "rounded plate, flats only", "round-ended pocket, flats only, the other way", "slot right through, its walls", "round-ended tongue, flats only",
        "wavy block, the flat sides", "wavy block, the flat side away from the wave",
        // (OpenCascade's draft takes no spline side at all; held to the spline's own parallel curve below.)
        "wavy block, the wavy side",
        // (By slices, MoveTests.ASideUnderARoundIsDrafted: 11,658.56 mm3; OpenCascade's is 11,688.96.)
        "chamfered top, one side",
    };

    [Test]
    public static void EveryCaseIsDoneOrRefusedForItsReason()
    {
        var b = K.Brep;
        int made = 0;
        foreach (var c in DraftCases.Cases())
        {
            if (Refused.TryGetValue(c.Name, out var reason))
            {
                var e = Assert.Throws<KernelException>(() => Drafted(b, c.S, c));
                Assert.True(e.Message.Contains(reason), $"{c.Name}: refused for another reason ({e.Message})");
                continue;
            }
            var done = Drafted(b, c.S, c);
            foreach (var part in b.Solids(done)) K.Check(part, c.Name, null, 0.015);
            Assert.Equal(b.FaceCount(c.S), b.FaceCount(done), c.Name + ": the body keeps its faces");
            double before = b.MassProperties(c.S).Volume, after = b.MassProperties(done).Volume;
            Assert.True(Math.Abs(after - before) > 1e-6 * before && Math.Abs(after - before) < 0.35 * before, $"{c.Name}: the volume has changed, by a little ({before} to {after})");
            made++;
        }
        Assert.True(made >= 47, $"{made} cases drafted");
    }

    [Test]
    public static void AgreesWithOpenCascadeOnEveryCaseItGetsRight()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var closing = occ;
        var b = K.Brep;
        int compared = 0;
        foreach (var c in DraftCases.Cases())
        {
            if (Refused.ContainsKey(c.Name) || NotByOpenCascade.Contains(c.Name)) continue;
            var made = Drafted(b, c.S, c);
            var handed = occ.Deserialize(b.ToOpenCascade(made));
            Assert.True(occ.IsValid(handed, out var problem), $"{c.Name}: OpenCascade finds fault with the result ({problem})");
            var theirs = Drafted(occ, occ.Deserialize(b.ToOpenCascade(c.S)), c);
            Assert.RelNear(occ.MassProperties(theirs).Volume, b.MassProperties(made).Volume, 1e-7, c.Name + ": volume against OpenCascade's own");
            Assert.Equal(occ.FaceCount(theirs), b.FaceCount(made), c.Name + ": faces against OpenCascade's own");
            compared++;
        }
        Assert.True(compared >= 41, $"compared with OpenCascade's own result in {compared} cases");
    }

    /// <summary>The integral of a function over a stretch, by Simpson's rule.</summary>
    private static double Integral(Func<double, double> f, double a, double b, int n = 4000)
    {
        double sum = f(a) + f(b);
        for (int i = 1; i < n; i++) sum += f(a + (b - a) * i / n) * (i % 2 == 1 ? 4 : 2);
        return sum * (b - a) / (3 * n);
    }

    [Test]
    public static void TiltedWallsCutIntoTheRoundsBesideThem()
    {
        var b = K.Brep;
        var cases = DraftCases.Cases().ToDictionary(c => c.Name);
        Shape Made(string name) { var made = Drafted(b, cases[name].S, cases[name]); K.Check(made, name, null, 0.015); return made; }

        // The plate 40 by 30 by 10 with its upright edges rounded to 5, its four flat sides leaning in by 5 degrees
        // from the floor up and the rounds left upright. At height z the flats have come in by d = z·tan 5°: the
        // section is the rounded outline cut down to the rectangle that far inside it. In each corner that takes
        // off what lies beyond the flats' lines, which is the square of side 5 − d from the round's centre less the
        // part of the round's disc in it.
        double tan = Math.Tan(5 * Math.PI / 180);
        double InSquare(double a) { double x0 = Math.Sqrt(25 - a * a); return a * x0 + 12.5 * (Math.Asin(a / 5) - Math.Asin(x0 / 5)); }
        double Section(double z) { double d = z * tan, a = 5 - d; return (40 - 2 * d) * (30 - 2 * d) - 4 * (a * a - InSquare(a)); }
        Assert.RelNear(Integral(Section, 0, 10), b.MassProperties(Made("rounded plate, flats only")).Volume, 1e-9, "rounded plate, flats only");

        // The round-ended pocket 6 deep (from z = 4 to the top at 10), its two flat walls leaning into the pocket by
        // 5 degrees from the top down and its round ends left upright. A wall 20 long comes in by d = (10 − z)·tan 5°;
        // past each of its ends it runs on until it meets the round end, over a length s with s² = 10d − d², and
        // fills what lies between itself and the round there.
        double Corner(double d) { double s = Math.Sqrt(10 * d - d * d); return (d - 5) * s + 0.5 * (s * Math.Sqrt(25 - s * s) + 25 * Math.Asin(s / 5)); }
        double Added(double z) { double d = (10 - z) * tan; return 2 * 20 * d + 4 * Corner(d); }
        string pocket = "round-ended pocket, flats only, the other way";
        Assert.RelNear(b.MassProperties(cases[pocket].S).Volume + Integral(Added, 4, 10), b.MassProperties(Made(pocket)).Volume, 1e-9, pocket);

        // The same two walls on a tongue of that outline standing 8 high on the block (from z = 10), leaning in from
        // its foot up: each takes off what the pocket's walls put on. And on a slot of that outline right through
        // the block, its walls leaning into the slot by 3 degrees from the floor up.
        string tongue = "round-ended tongue, flats only";
        Assert.RelNear(b.MassProperties(cases[tongue].S).Volume - Integral(z => 2 * 20 * (z - 10) * tan + 4 * Corner((z - 10) * tan), 10, 18), b.MassProperties(Made(tongue)).Volume, 1e-9, tongue);
        double tan3 = Math.Tan(3 * Math.PI / 180);
        string slot = "slot right through, its walls";
        Assert.RelNear(b.MassProperties(cases[slot].S).Volume + Integral(z => 2 * 20 * z * tan3 + 4 * Corner(z * tan3), 0, 10), b.MassProperties(Made(slot)).Volume, 1e-9, slot);

        // A block with a spline side, 12 high: the flat side opposite the spline (40 long) leaning in by 4 degrees
        // takes a wedge off, and the spline side is not touched.
        string wavy = "wavy block, the flat side away from the wave";
        Assert.RelNear(b.MassProperties(cases[wavy].S).Volume - 40 * 0.5 * 12 * 12 * Math.Tan(4 * Math.PI / 180), b.MassProperties(Made(wavy)).Volume, 1e-11, wavy);

        // Its spline side leaning in by 4 degrees (v198): at every height the outline is the strip under the spline
        // moved in by the height times the tangent, between the two flat ends, which stay.
        string wave = "wavy block, the wavy side";
        var spline = (BSpline3)((ExtrusionSurface)FreeFormCases.Faces(cases[wave].S).First(f => f.Surface is ExtrusionSurface).Surface).Basis;
        double tan4 = Math.Tan(4 * Math.PI / 180);
        double leaning = Integral(z => FreeOffsetTests.UnderParallel(spline, -z * tan4, p => p.X, p => p.Y, 40, 0, (_, y) => y), 0, 12, 48);
        Assert.True(leaning < b.MassProperties(cases[wave].S).Volume, "leaning in takes away");
        Assert.RelNear(leaning, b.MassProperties(Made(wave)).Volume, 2e-8, wave);
    }

    [Test]
    public static void WhatNoTiltedFaceTouchesStaysAsItWas()
    {
        var b = K.Brep;
        var c = DraftCases.Cases().First(x => x.Name == "bossed block, block sides");
        var before = ((BrepShape)c.S).Faces.ToList();
        var after = ((BrepShape)Drafted(b, c.S, c)).Faces.ToList();
        Assert.Equal(before.Count, after.Count, "faces");
        // The boss's wall and its top are the very faces they were; the block's sides are new, and so are its top and
        // bottom (their edges have moved).
        int same = Enumerable.Range(0, before.Count).Count(i => ReferenceEquals(before[i], after[i]));
        Assert.Equal(2, same, "faces that are the faces they were");
        Assert.True(ReferenceEquals(before[c.F[0]], after[c.F[0]]) == false, "a tilted face is a new face");
    }

    [Test]
    public static void TheCombinedKernelDraftsThemItself()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var k = new HybridKernel(occ);
        // A post with a flat on it, wall and flat tilted: the upright edges between them become arcs of parabolas.
        var post = k.Boolean(BooleanOp.Subtract, k.Cylinder(Frame3d.XY, 10, 20), new[] { k.Box(new Frame3d(new Vec3d(6, -20, -5), Vec3d.UnitX, Vec3d.UnitY), 20, 40, 30) });
        var sides = Enumerable.Range(0, k.FaceCount(post)).Where(i => { var f = ((HybridShape)post).Native!.Faces.ElementAt(i); return Math.Abs(f.Outward(0.3, 0.2).Z) < 0.5; }).ToList();
        var made = k.Draft(post, sides, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), 3 * Math.PI / 180);
        Assert.True(((HybridShape)made).IsNative, "drafted by the Tarazed kernel");
        Assert.True(k.IsValid(made, out var problem), problem);
        Assert.True(k.MassProperties(made).Volume < k.MassProperties(post).Volume);
    }
}
