using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Offset Face, Shell and Draft by the Tarazed kernel: faces moved onto new surfaces, edges and corners found again.</summary>
public static class MoveTests
{
    /// <summary>The numbers of the faces that pass a test on (a point of the face, its outward direction there, its surface).</summary>
    private static List<int> Faces(Shape s, Func<Vec3d, Vec3d, Surface, bool> want)
    {
        var fs = (s is HybridShape h ? h.Native! : (BrepShape)s).Faces.ToList();
        var list = new List<int>();
        for (int i = 0; i < fs.Count; i++)
        {
            var c = fs[i].Loops[0].Coedges[0];
            var uv = c.Pcurve.At(0.5 * (c.Edge.T0 + c.Edge.T1));
            if (want(fs[i].Surface.At(uv.X, uv.Y), fs[i].Outward(uv.X, uv.Y).Normalized(), fs[i].Surface)) list.Add(i);
        }
        return list;
    }

    /// <param name="Declined">Part of the reason when the Tarazed kernel is expected to refuse the case.</param>
    /// <param name="Right">For a case OpenCascade's own operation gives up on or gets wrong: the volume, worked out another way.</param>
    private sealed record Case(string Name, Func<IGeometryKernel, Shape, Shape> Do, Shape S, string? Declined = null, Func<double>? Right = null);

    private static List<Case> Cases()
    {
        var b = K.Brep;
        bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;
        var block = BlendCases.Block;
        var drilled = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(BlendCases.At(20, 15, -5), 6, 20) });
        var bossed = b.Boolean(BooleanOp.Union, block, new[] { b.Cylinder(BlendCases.At(20, 15, 10), 6, 8) });
        var plate = BlendCases.Plate;
        var pocket = BlendCases.Pocket;
        var soap = b.Fillet(block, BlendCases.Pick(block, m => true), 3);
        var post = b.Cylinder(Frame3d.XY, 10, 20);
        var ball = b.Sphere(new Vec3d(0, 0, 0), 10);
        var eased = b.Fillet(plate, BlendCases.Pick(plate, m => Near(m.Z, 10)), 2);
        var up = Vec3d.UnitZ;
        var floor = new Plane3d(Vec3d.Zero, up);
        return new List<Case>
        {
            new("offset block top +2", (k, s) => k.OffsetFaces(s, Faces(block, (p, n, f) => n.Z > 0.9), 2), block),
            new("offset block top -3 and a side +1", (k, s) => k.OffsetFaces(k.OffsetFaces(s, Faces(block, (p, n, f) => n.Z > 0.9), -3), Faces(block, (p, n, f) => n.X > 0.9), 1), block),
            new("offset hole wall +1", (k, s) => k.OffsetFaces(s, Faces(drilled, (p, n, f) => f is CylinderSurface), 1), drilled),
            new("offset hole wall -2", (k, s) => k.OffsetFaces(s, Faces(drilled, (p, n, f) => f is CylinderSurface), -2), drilled),
            new("offset boss wall +1.5", (k, s) => k.OffsetFaces(s, Faces(bossed, (p, n, f) => f is CylinderSurface), 1.5), bossed),
            new("offset boss top +3", (k, s) => k.OffsetFaces(s, Faces(bossed, (p, n, f) => n.Z > 0.9 && p.Z > 15), 3), bossed),
            new("offset plate top -2", (k, s) => k.OffsetFaces(s, Faces(plate, (p, n, f) => n.Z > 0.9), -2), plate),
            new("offset plate all sides +1", (k, s) => k.OffsetFaces(s, Faces(plate, (p, n, f) => Math.Abs(n.Z) < 0.1), 1), plate),
            new("offset soap everything -1", (k, s) => k.OffsetFaces(s, Faces(soap, (p, n, f) => true), -1), soap),
            new("offset ball +2", (k, s) => k.OffsetFaces(s, Faces(ball, (p, n, f) => true), 2), ball),
            new("offset boss wall too far", (k, s) => k.OffsetFaces(s, Faces(bossed, (p, n, f) => f is CylinderSurface), 12), bossed, "past the edge of its face"),
            new("shell block, top open, 2", (k, s) => k.Shell(s, Faces(block, (p, n, f) => n.Z > 0.9), 2), block),
            new("shell block, top and a side open, 1.5", (k, s) => k.Shell(s, Faces(block, (p, n, f) => n.Z > 0.9 || n.X > 0.9), 1.5), block),
            new("shell block, closed, 2", (k, s) => k.Shell(s, new List<int>(), 2), block),
            new("shell plate, top open, 2", (k, s) => k.Shell(s, Faces(plate, (p, n, f) => n.Z > 0.9), 2), plate),
            new("shell post, top open, 2", (k, s) => k.Shell(s, Faces(post, (p, n, f) => n.Z > 0.9), 2), post),
            // Outward (v196): every face but the open ones a wall further out, less the body.
            new("shell block outward, top open, 2", (k, s) => k.Shell(s, Faces(block, (p, n, f) => n.Z > 0.9), -2), block),
            new("shell block outward, top and a side open, 1.5", (k, s) => k.Shell(s, Faces(block, (p, n, f) => n.Z > 0.9 || n.X > 0.9), -1.5), block),
            new("shell block outward, closed, 2", (k, s) => k.Shell(s, new List<int>(), -2), block),
            new("shell drilled outward, top open, 2", (k, s) => k.Shell(s, Faces(drilled, (p, n, f) => n.Z > 0.9), -2), drilled),
            new("shell bossed outward, bottom open, 1.5", (k, s) => k.Shell(s, Faces(bossed, (p, n, f) => n.Z < -0.9), -1.5), bossed),
            new("shell pocket outward, bottom open, 1", (k, s) => k.Shell(s, Faces(pocket, (p, n, f) => n.Z < -0.9), -1), pocket),
            new("shell plate outward, bottom open, 2", (k, s) => k.Shell(s, Faces(plate, (p, n, f) => n.Z < -0.9), -2), plate),
            new("shell eased outward, bottom open, 2", (k, s) => k.Shell(s, Faces(eased, (p, n, f) => n.Z < -0.9), -2), eased),
            new("shell soap outward, closed, 2", (k, s) => k.Shell(s, new List<int>(), -2), soap),
            new("shell post outward, top open, 2", (k, s) => k.Shell(s, Faces(post, (p, n, f) => n.Z > 0.9), -2), post),
            new("shell ball outward, closed, 2", (k, s) => k.Shell(s, new List<int>(), -2), ball),
            new("shell bossed, bottom open, 1.5", (k, s) => k.Shell(s, Faces(bossed, (p, n, f) => n.Z < -0.9), 1.5), bossed),
            // (Until v81 refused, "a corner would come apart": the open top has rounds running into it all the way
            // round, whose insides end a wall below it. Now the inside is made with the top moved in like the
            // other faces and the way out pushed up from it, BrepKernel.Lidded. OpenCascade's shell either gives
            // up on it or gives back the wall with its top still on (3148.953 mm³, the 816 of the opening not
            // taken out; which of the two has differed from run to run). So the volume is held against the soap
            // less a smaller soap made new, 1 in on every side with its edges rounded 2, and less the opening:
            // the smaller soap's flat top, 34 by 24, through the wall.)
            new("shell soap, top open, 1", (k, s) => k.Shell(s, Faces(soap, (p, n, f) => n.Z > 0.9 && f is PlaneSurface), 1), soap, null, () =>
            {
                var smaller = b.Box(new Frame3d(new Vec3d(1, 1, 1), Vec3d.UnitX, Vec3d.UnitY), 38, 28, 8);
                return b.MassProperties(soap).Volume - b.MassProperties(b.Fillet(smaller, BlendCases.Pick(smaller, m => true), 2)).Volume - 34 * 24 * 1;
            }),
            new("shell eased plate, bottom open, 1", (k, s) => k.Shell(s, Faces(eased, (p, n, f) => n.Z < -0.9), 1), eased),
            new("shell drilled, top open, 1.5", (k, s) => k.Shell(s, Faces(drilled, (p, n, f) => n.Z > 0.9), 1.5), drilled),
            new("shell pocket, bottom open, 1", (k, s) => k.Shell(s, Faces(pocket, (p, n, f) => n.Z < -0.9), 1), pocket),
            new("draft block sides 5 deg", (k, s) => k.Draft(s, Faces(block, (p, n, f) => Math.Abs(n.Z) < 0.1), up, floor, 5 * Math.PI / 180), block),
            new("draft block one side -8 deg, neutral at top", (k, s) => k.Draft(s, Faces(block, (p, n, f) => n.X > 0.9), up, new Plane3d(new Vec3d(0, 0, 10), up), -8 * Math.PI / 180), block),
            new("draft post wall 3 deg", (k, s) => k.Draft(s, Faces(post, (p, n, f) => f is CylinderSurface), up, floor, 3 * Math.PI / 180), post),
            new("draft hole wall 4 deg", (k, s) => k.Draft(s, Faces(drilled, (p, n, f) => f is CylinderSurface), up, floor, 4 * Math.PI / 180), drilled),
            new("draft plate sides 5 deg", (k, s) => k.Draft(s, Faces(plate, (p, n, f) => Math.Abs(n.Z) < 0.1), up, floor, 5 * Math.PI / 180), plate),
            new("draft boss wall 6 deg, neutral at its foot", (k, s) => k.Draft(s, Faces(bossed, (p, n, f) => f is CylinderSurface), up, new Plane3d(new Vec3d(0, 0, 10), up), 6 * Math.PI / 180), bossed),
            new("draft pocket walls 5 deg", (k, s) => k.Draft(s, Faces(pocket, (p, n, f) => Math.Abs(n.Z) < 0.1 && BlendCases.Inner(p) && p.Z > 3), up, new Plane3d(new Vec3d(0, 0, 10), up), -5 * Math.PI / 180), pocket),
        };
    }

    [Test]
    public static void MovedFacesGiveTheVolumesTheyShould()
    {
        var b = K.Brep;
        var block = BlendCases.Block;
        void Is(string what, Shape made, double volume, int faces)
        {
            foreach (var part in b.Solids(made)) K.Check(part, what, null, 0.015);
            Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-11, what);
            Assert.Equal(faces, b.FaceCount(made), what + ": faces");
        }
        var top = Faces(block, (p, n, f) => n.Z > 0.9);
        var sides = Faces(block, (p, n, f) => Math.Abs(n.Z) < 0.1);
        Is("top raised by 2", b.OffsetFaces(block, top, 2), 40 * 30 * 12, 6);
        Is("top lowered by 3", b.OffsetFaces(block, top, -3), 40 * 30 * 7, 6);
        // A wall of 2 all round and a floor of 2, the top open; then closed, with the hollow inside.
        Is("hollowed, top open", b.Shell(block, top, 2), 12000 - 36 * 26 * 8, 11);
        Is("hollowed, closed", b.Shell(block, new List<int>(), 2), 12000 - 36 * 26 * 6, 12);
        // Sides leaning in by 5 degrees from the floor up: a frustum of a pyramid, by the prismoidal rule.
        double lean = 10 * Math.Tan(5 * Math.PI / 180), topArea = (40 - 2 * lean) * (30 - 2 * lean), midArea = (40 - lean) * (30 - lean);
        var drafted = b.Draft(block, sides, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), 5 * Math.PI / 180);
        Is("sides drafted", drafted, 10.0 / 6 * (1200 + 4 * midArea + topArea), 6);
        // A post's wall drafted: a frustum of a cone.
        var post = b.Cylinder(Frame3d.XY, 10, 20);
        double small = 10 - 20 * Math.Tan(3 * Math.PI / 180);
        Is("post drafted", b.Draft(post, Faces(post, (p, n, f) => f is CylinderSurface), Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), 3 * Math.PI / 180), Math.PI * 20 / 3 * (100 + 10 * small + small * small), 3);
        // A hole's wall moved out by 1 (its outside faces the axis, so the hole gets narrower).
        var drilled = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(BlendCases.At(20, 15, -5), 6, 20) });
        Is("hole narrowed", b.OffsetFaces(drilled, Faces(drilled, (p, n, f) => f is CylinderSurface), 1), 12000 - Math.PI * 25 * 10, 7);

        // Refused: moves after which faces that did not touch would pass through each other. A pocket 6 deep in a
        // block 10 thick, its floor moved down by 6 (through the bottom); a hole near the side of a block, its wall
        // moved out through that side.
        var pocket = BlendCases.Pocket;
        var deeper = Assert.Throws<KernelException>(() => b.OffsetFaces(pocket, Faces(pocket, (p, n, f) => n.Z > 0.9 && p.Z < 5), -6));
        Assert.True(deeper.Message.Contains("pass through each other"), deeper.Message);
        var nearSide = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(BlendCases.At(20, 5, 2), 3, 20) });
        // (That one is seen sooner: the hole's rim reaches past the edge of the block's top.)
        Assert.Throws<KernelException>(() => b.OffsetFaces(nearSide, Faces(nearSide, (p, n, f) => f is CylinderSurface), -4));
        Assert.True(b.MassProperties(b.OffsetFaces(pocket, Faces(pocket, (p, n, f) => n.Z > 0.9 && p.Z < 5), -3)).Volume < b.MassProperties(pocket).Volume);

        Assert.True(ReferenceEquals(block, b.OffsetFaces(block, new List<int>(), 2)));
        Assert.Throws<KernelException>(() => b.OffsetFaces(block, new[] { 99 }, 1));
        Is("grown a wall outward, top open", b.Shell(block, top, -2), 44 * 34 * 12 - 12000, 11);
        Is("grown a wall outward, closed", b.Shell(block, new List<int>(), -2), 44 * 34 * 14 - 12000, 12);
        // A hole 12 across has no room for a wall of 7 all round inside it: refused, never a wrong body.
        Assert.Throws<KernelException>(() => b.Shell(drilled, Faces(drilled, (p, n, f) => n.Z > 0.9), -7));
        Assert.Throws<KernelException>(() => b.Shell(block, top, 0));
        Assert.Throws<KernelException>(() => b.Shell(block, top, 20));
        Assert.Throws<KernelException>(() => b.Draft(block, top, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), 0.1));
    }

    [Test]
    public static void AgreesWithOpenCascadeOnEveryCase()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var closing = occ;
        var b = K.Brep;
        int compared = 0;
        foreach (var c in Cases())
        {
            if (c.Declined != null)
            {
                try { c.Do(b, c.S); Assert.True(false, c.Name + ": should have been refused"); }
                catch (KernelException e) { Assert.True(e.Message.Contains(c.Declined), $"{c.Name}: refused for another reason ({e.Message})"); }
                continue;
            }
            var made = c.Do(b, c.S);
            foreach (var part in b.Solids(made)) K.Check(part, c.Name, null, 0.015);
            var handed = occ.Deserialize(b.ToOpenCascade(made));
            Assert.True(occ.IsValid(handed, out var problem), $"{c.Name}: OpenCascade finds fault with the result ({problem})");
            // (Where OpenCascade's own is not to be had, the body worked out another way is the judge.)
            if (c.Right != null)
            {
                Assert.RelNear(c.Right(), b.MassProperties(made).Volume, 1e-9, c.Name + ": volume against the body worked out another way");
                continue;
            }
            var theirs = c.Do(occ, occ.Deserialize(b.ToOpenCascade(c.S)));
            Assert.RelNear(occ.MassProperties(theirs).Volume, b.MassProperties(made).Volume, 1e-7, c.Name + ": volume against OpenCascade's own");
            Assert.Equal(occ.FaceCount(theirs), b.FaceCount(made), c.Name + ": faces against OpenCascade's own");
            compared++;
        }
        Assert.True(compared >= 26, $"compared with OpenCascade's own result in {compared} cases");
    }

    [Test]
    public static void TheCombinedKernelMovesFacesOfItsOwnShapes()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var k = new HybridKernel(occ);
        var block = k.Box(Frame3d.XY, 40, 30, 10);
        // Hollowed, drafted and a face moved by the Tarazed kernel, one after the other, the shape staying its own.
        var hollow = k.Shell(block, Faces(block, (p, n, f) => n.Z > 0.9), 2);
        Assert.True(((HybridShape)hollow).IsNative, "hollowed by the Tarazed kernel");
        Assert.RelNear(12000 - 36 * 26 * 8, k.MassProperties(hollow).Volume, 1e-12);
        var leaning = k.Draft(block, Faces(block, (p, n, f) => n.X > 0.9), Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), 0.1);
        Assert.True(((HybridShape)leaning).IsNative, "drafted by the Tarazed kernel");
        Assert.RelNear(12000 - 30 * 10 * 10 * Math.Tan(0.1) / 2, k.MassProperties(leaning).Volume, 1e-12);
        var taller = k.OffsetFaces(leaning, Faces(leaning, (p, n, f) => n.Z > 0.9), 5);
        Assert.True(((HybridShape)taller).IsNative, "moved by the Tarazed kernel");
        Assert.True(k.IsValid(taller, out var problem), problem);
        // A shell that grows outward too (v196; OpenCascade's until then).
        var cup = k.Shell(block, Faces(block, (p, n, f) => n.Z > 0.9), -2);
        Assert.True(((HybridShape)cup).IsNative, "grown outward by the Tarazed kernel");
        Assert.RelNear(44 * 34 * 12 - 12000, k.MassProperties(cup).Volume, 1e-12);
    }

    /// <summary>
    /// A face that runs smoothly into others takes them along (v197): a slot's flat side its round ends, a rounded block's
    /// end its rounds, and nothing beyond them. Held to the same body built at the new size, not to another kernel.
    /// </summary>
    [Test]
    public static void ASmoothRunMovesTogether()
    {
        var b = K.Brep;
        // A slot plate: 40 between the round ends' middles, 20 wide, 10 thick. One flat side moved by d moves the outline.
        BrepShape Slot(double r) => (BrepShape)b.Boolean(BooleanOp.Union, b.Box(BlendCases.At(-20, -r, 0), 40, 2 * r, 10), new[] { b.Cylinder(BlendCases.At(-20, 0, 0), r, 10), b.Cylinder(BlendCases.At(20, 0, 0), r, 10) });
        foreach (double d in new[] { 2.0, 0.5 })
        {
            var slot = Slot(10);
            var side = Faces(slot, (p, n, f) => f is PlaneSurface && n.Y > 0.9);
            Same(b, b.OffsetFaces(slot, side.Take(1).ToList(), d), Slot(10 + d), $"slot's side out {d}");
        }
        // A block 40 x 30 x 10 with its upright edges rounded 4: an end moved out 8 is a block 48 long with the same rounds.
        BrepShape Rounded(double l, double w, double r) { var x = (BrepShape)b.Box(BlendCases.At(-l / 2, -w / 2, 0), l, w, 10); return (BrepShape)b.Fillet(x, Enumerable.Range(0, x.Edges().Count).Where(i => x.Edges()[i] is var e && Math.Abs(e.V0.P.Z - e.V1.P.Z) > 5).ToList(), r); }
        var block = Rounded(40, 30, 4);
        Same(b, b.Transform(b.OffsetFaces(block, Faces(block, (p, n, f) => f is PlaneSurface && n.X > 0.9), 8), Mat4d.Translate(new Vec3d(-4, 0, 0))), Rounded(48, 30, 4), "a rounded block's end out 8: longer, the same rounds");
        foreach (double d in new[] { 1.0, 3, 8, 20 })
            Same(b, b.Transform(b.OffsetFaces(block, Faces(block, (p, n, f) => f is PlaneSurface && n.X > 0.9), -d), Mat4d.Translate(new Vec3d(d / 2, 0, 0))), Rounded(40 - d, 30, 4), $"a rounded block's end in {d}: shorter, the same rounds");
        // Rounded all over, a ball at every corner: the same.
        BrepShape Soap(double l) { var x = (BrepShape)b.Box(BlendCases.At(-l / 2, -15, 0), l, 30, 20); return (BrepShape)b.Fillet(x, Enumerable.Range(0, x.Edges().Count).ToList(), 4); }
        var soap = Soap(40);
        Same(b, b.Transform(b.OffsetFaces(soap, Faces(soap, (p, n, f) => f is PlaneSurface && n.X > 0.9), 8), Mat4d.Translate(new Vec3d(-4, 0, 0))), Soap(48), "a block rounded all over, its end out 8");
        // The rounds alone moved in by more than their radius: refused.
        Assert.Throws<KernelException>(() => b.OffsetFaces(block, Faces(block, (p, n, f) => f is CylinderSurface), -5));
    }

    /// <summary>
    /// A flat side under a round at the top edge, tilted in (v197): four faces met in the corner and no longer do. Held to
    /// the body with a wedge cut off it, and to the volume worked out by hand.
    /// </summary>
    [Test]
    public static void ASideUnderARoundIsDrafted()
    {
        var b = K.Brep;
        var box = (BrepShape)b.Box(BlendCases.At(-20, -15, -10), 40, 30, 20);
        var top = (BrepShape)b.Fillet(box, Enumerable.Range(0, box.Edges().Count).Where(i => box.Edges()[i] is var e && e.V0.P.Z > 9 && e.V1.P.Z > 9).ToList(), 3);
        double tilt = 3 * Math.PI / 180, t = Math.Tan(tilt);
        var made = b.Draft(top, Faces(top, (p, n, f) => f is PlaneSurface && n.X > 0.9), Vec3d.UnitZ, new Plane3d(new Vec3d(0, 0, -10), Vec3d.UnitZ), tilt);
        // The wedge: what of a large block lies past the tilted plane (through x = 20 at z = -10).
        var turned = Mat4d.RotateAbout(new Vec3d(20, 0, -10), Vec3d.UnitY, -tilt);
        var wedge = b.Transform(b.Box(BlendCases.At(20, -50, -60), 30, 100, 120), turned);
        Same(b, made, (BrepShape)b.Boolean(BooleanOp.Subtract, top, new[] { wedge }), "drafted, against a wedge cut off");
        // By hand: slices of the wedge at height z, across the width there (30, less what the rounds take above z = 7).
        double sum = 0; const int slices = 200000;
        for (int i = 0; i < slices; i++)
        {
            double z = 20 * (i + 0.5) / slices, over = Math.Max(0, z - 17), back = 3 - Math.Sqrt(9 - over * over);
            sum += Math.Max(0, t * z - back) * (30 - 2 * back) * 20 / slices;
        }
        Assert.RelNear(sum, b.MassProperties(top).Volume - b.MassProperties(made).Volume, 1e-6, "what the draft takes off, by slices");
        // The same under a chamfer: a block 40 x 30 x 10, its top edges chamfered 2, one end tilted 4 degrees.
        var plain = (BrepShape)b.Box(Frame3d.XY, 40, 30, 10);
        var eased = (BrepShape)b.Chamfer(plain, Enumerable.Range(0, plain.Edges().Count).Where(i => plain.Edges()[i] is var e && e.V0.P.Z > 9 && e.V1.P.Z > 9).ToList(), 2);
        var leaning = b.Draft(eased, Faces(eased, (p, n, f) => n.X > 0.9), Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), 4 * Math.PI / 180);
        double off = 0, slope = Math.Tan(4 * Math.PI / 180);
        for (int i = 0; i < slices; i++) { double z = 10 * (i + 0.5) / slices, back = Math.Max(0, z - 8); off += Math.Max(0, slope * z - back) * (30 - 2 * back) * 10 / slices; }
        Assert.RelNear(off, b.MassProperties(eased).Volume - b.MassProperties(leaning).Volume, 1e-6, "under a chamfer, by slices");
        // Tilted until the top is gone: another body, not this one with a side tilted. Refused.
        Assert.Throws<KernelException>(() => b.Draft(plain, Faces(plain, (p, n, f) => Math.Abs(n.Z) < 0.1), Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), 80 * Math.PI / 180));
    }

    private static void Same(BrepKernel b, Shape made, Shape right, string what)
    {
        Assert.True(b.IsValid(made, out var problem), what + ": " + problem);
        double v = b.MassProperties(right).Volume;
        Assert.RelNear(v, b.MassProperties(made).Volume, 1e-9, what + ": volume");
        Assert.RelNear(b.MassProperties(right).SurfaceArea, b.MassProperties(made).SurfaceArea, 1e-9, what + ": area");
        Box3d x = b.Bounds(made), y = b.Bounds(right);
        Assert.True(Vec3d.Distance(x.Min, y.Min) < 1e-6 && Vec3d.Distance(x.Max, y.Max) < 1e-6, $"{what}: from {x.Min} to {x.Max}, not {y.Min} to {y.Max}");
        Assert.Equal(0, K.OpenEdges(b.Tessellate(made, TessellationOptions.Default)), what + ": open edges of its mesh");
    }

    [Test]
    public static void ARingsSeamsStayItsOwnLines()
    {
        // A ring has two seams: round the tube, and round the ring the long way. A cut that ends on either (the
        // edge of another body the ring is joined to or cut from) has its end kept on that seam's own line when
        // the ring is hollowed or made thinner or thicker; stepped straight onto its two faces it came down to one
        // side, and the seam "would no longer be one of its surface's own lines" (v199). Each body is held to the
        // same thing made another way (FaceMoveSurveyTests.RingCase). OpenCascade's own answers to these are not
        // right: a frustum with a ring hollowed is 11.8 mm³ off, and two rings joined and hollowed come out with
        // the smaller ring solid (267 mm³).
        string[] names = PairTests.Targets.Select(x => x.Name).ToArray();
        foreach (var (target, with, asks) in new[]
        {
            ("frustum", true, new[] { "shell, top open", "shell, closed", "ring's faces out", "ring's faces in" }),
            ("frustum", false, new[] { "ring's faces out", "ring's faces in" }),
            ("ring", true, new[] { "shell, closed", "ring's faces in" }),
            ("knob", false, new[] { "shell, closed", "ring's faces in" }),
        })
        {
            var told = FaceMoveSurveyTests.RingCase(Array.IndexOf(names, target), with);
            foreach (string ask in asks)
            {
                var (_, moved, made, note) = told.Single(x => x.Ask == ask);
                string what = $"{target} {(with ? "with" : "less")} ring, {ask}";
                Assert.True(moved != null && made != null, $"{what}: {note}");
                Assert.RelNear(made!.Value, moved!.Value, 2e-7, what);
            }
        }
        // Two rings joined, the larger one made thicker by 0.5 (the other way about from the above, where it is
        // the ring put on that changes): a ring of that thickness made from scratch, with the smaller put on.
        var b = K.Brep;
        int ring = Array.IndexOf(names, "ring"), tool = Array.FindIndex(PairTests.Tools, x => x.Name == "ring");
        var (_, large, small) = PairTests.Pair(1000, (ring * 6 + tool) * 4 + 2);
        var joined = (BrepShape)b.Boolean(BooleanOp.Union, large, new[] { small });
        var tube = (TorusSurface)((BrepShape)large).Faces.First().Surface;
        var its = Enumerable.Range(0, joined.Faces.Count()).Where(k => joined.Faces.ElementAt(k).Surface is TorusSurface t && Math.Abs(t.R - tube.R) < 1e-9).ToList();
        var thicker = b.OffsetFaces(joined, its, 0.5);
        K.Check(thicker, "two rings joined, the larger made thicker");
        Assert.RelNear(b.MassProperties(b.Boolean(BooleanOp.Union, b.Torus(new Frame3d(tube.O, tube.A, tube.B), tube.R, tube.Rt + 0.5), new[] { small })).Volume,
            b.MassProperties(thicker).Volume, 2e-7, "two rings joined, the larger made thicker");
    }

    [Test]
    public static void ARingOnACupOrAPipeOffToOneSide()
    {
        // A ring that only just comes out of the side of a cup (a cone) or a pipe (a cylinder), for part of the way
        // round: where it comes out, the two meet at next to no angle, and so do their insides when the body is
        // hollowed. The edge between the insides is had along the cup's own straight lines, by formula at each
        // line (v200); stepped point by point onto both faces it was refused ("an edge would become a curve that
        // could not be followed"). Each body is held to the same thing made another way (RingCase).
        var b = K.Brep;
        Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);
        var cup = b.Cone(Frame3d.XY, 25, 17, 40);
        var pipe = b.Cylinder(Frame3d.XY, 21, 40);
        foreach (var (name, body, ring, with, asks) in new (string, Shape, Shape, bool, string[])[]
        {
            ("cup, ring off in y", cup, b.Torus(At(0, 3, 18), 17, 4.5), true, new[] { "shell, top open", "shell, closed", "ring's faces in" }),
            ("cup, ring off in x and y", cup, b.Torus(At(2, 2, 18), 17, 4.5), true, new[] { "shell, top open", "shell, closed" }),
            ("pipe, ring off in y", pipe, b.Torus(At(0, 3, 20), 17, 4.5), true, new[] { "shell, top open", "shell, closed" }),
            ("cup, groove off in y", cup, b.Torus(At(0, 3, 18), 21, 4.5), false, new[] { "ring's faces out", "ring's faces in" }),
        })
        {
            var told = FaceMoveSurveyTests.RingCase(body, ring, with);
            foreach (string ask in asks)
            {
                var (_, moved, made, note) = told.Single(x => x.Ask == ask);
                Assert.True(moved != null && made != null, $"{name}, {ask}: {note}");
                Assert.RelNear(made!.Value, moved!.Value, 2e-7, $"{name}, {ask}");
            }
        }
    }

    [Test]
    public static void ARingWithABlockCutFromItIsHollowed()
    {
        // The survey's ring less block (54): the block's flat sides cut the ring's tube in closed curves that are
        // no circles, and an edge of the hollow runs across the place such a curve happens to begin at. The curve
        // is made to begin at the edge's first corner instead (v200); before, it was left to be stepped point by
        // point and the shell refused. Held to the same thing made another way: what is hollow is a ring 0.8
        // thinner, less the block grown by 0.8 on every side. (OpenCascade's own answer is 153 mm³ off.)
        var b = K.Brep;
        int ring = Array.FindIndex(PairTests.Targets, x => x.Name == "ring"), block = Array.FindIndex(PairTests.Tools, x => x.Name == "block");
        var (_, whole, tool) = PairTests.Pair(1000, (ring * 6 + block) * 4 + 2);
        var body = b.Boolean(BooleanOp.Subtract, whole, new[] { tool });
        var hollowed = b.Shell(body, new List<int>(), 0.8);
        K.Check(hollowed, "ring less block, hollowed");
        var tube = (TorusSurface)((BrepShape)whole).Faces.First().Surface;
        var thinner = b.Torus(new Frame3d(tube.O, tube.A, tube.B), tube.R, tube.Rt - 0.8);
        var grown = b.OffsetFaces(tool, Enumerable.Range(0, ((BrepShape)tool).Faces.Count()).ToList(), 0.8);
        double hollow = b.MassProperties(b.Boolean(BooleanOp.Subtract, thinner, new[] { grown })).Volume;
        Assert.RelNear(b.MassProperties(body).Volume - hollow, b.MassProperties(hollowed).Volume, 2e-7, "ring less block, hollowed");
    }
}
