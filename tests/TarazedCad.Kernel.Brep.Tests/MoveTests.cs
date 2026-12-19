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
        Assert.Throws<KernelException>(() => b.Shell(block, top, -1));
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
        // What it does not cover goes to OpenCascade: a shell that grows outward. (A block rounded all over and
        // hollowed with its top open is refused by the Tarazed kernel too, as the cases above show, but OpenCascade's
        // own shell does that one only some of the time, so it is no good as a test.)
        var cup = k.Shell(block, Faces(block, (p, n, f) => n.Z > 0.9), -2);
        Assert.False(((HybridShape)cup).IsNative);
        Assert.True(k.IsValid(cup, out problem), problem);
        Assert.True(k.MassProperties(cup).Volume > 1000 && k.MassProperties(cup).Volume < 12000);
    }
}
