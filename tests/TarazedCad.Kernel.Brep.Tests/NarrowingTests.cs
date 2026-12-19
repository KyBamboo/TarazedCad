using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// A round that narrows to a point (Rolling: End.Fades, Narrowing). The upright corner of a block whose bottom edges
/// were rounded first: the upright edge carries on down the line where the two bottom rounds meet, and that line
/// starts as a square corner and ends, on the bottom face, as no corner at all. The round follows it and closes
/// up to nothing at its end. Until v81 the Tarazed kernel handed these to OpenCascade ("an edge that ends where its
/// two faces run into each other smoothly").
///
/// What the right answer is was worked out a third way, with neither kernel: the body near the corner "opened" by
/// a ball of the round's radius (every point that some ball of that radius lying wholly inside the body covers),
/// counted on a grid of 240 steps a side (narrowing_opening.py, beside this file: python3 narrowing_opening.py 3 2 240 150). For a block with bottom rounds of 3, below the height where the upright
/// edge used to end, that takes away the volumes in <see cref="Narrow"/>. The grid counts about 0.03 % high.
/// OpenCascade's own round of the same edge takes away more than that: 0.2 % more at radius 0.5, 5 % at 2,
/// 17 % at 2.9, so it is not what the body is compared with here; it is asked only whether the Tarazed kernel's
/// body is sound and what it measures.
/// </summary>
public static class NarrowingTests
{
    private const double Round = 3, High = 20;
    /// <summary>For each radius of the upright's round: what the narrowing part takes away, counted on the grid.</summary>
    private static readonly (double R, double Gone)[] Narrow = { (0.5, 0.102434), (1, 0.413674), (2, 1.685809), (2.46, 2.572281), (2.9, 3.604172) };

    /// <summary>The block 40 by 30 by 20 with its four bottom edges rounded 3.</summary>
    private static Shape Body()
    {
        var block = K.Brep.Box(new Frame3d(new Vec3d(0, 0, 0), Vec3d.UnitX, Vec3d.UnitY), 40, 30, High);
        return K.Brep.Fillet(block, BlendCases.Pick(block, m => Math.Abs(m.Z) < 1e-9), Round);
    }
    /// <summary>Its upright edges (what is left of them above the bottom rounds): all four, or the one at the origin.</summary>
    private static List<int> Uprights(Shape body, bool all) =>
        BlendCases.Pick(body, m => Math.Abs(m.Z - 0.5 * (High + Round)) < 1e-6 && (all || (Math.Abs(m.X) < 1e-9 && Math.Abs(m.Y) < 1e-9)));
    /// <summary>What the straight part of an upright's round takes away: a square corner's round, from where the bottom round ends to the top.</summary>
    private static double Straight(double r) => (1 - Math.PI / 4) * r * r * (High - Round);

    [Test]
    public static void AnUprightAfterTheBottomEdges()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        var body = Body();
        double before = b.MassProperties(body).Volume;
        foreach (var (r, gone) in Narrow)
        {
            string what = $"upright rounded {r} after bottom edges rounded {Round}";
            var edge = Uprights(body, false);
            Assert.Equal(1, edge.Count, what + ": the edge picked");
            var made = b.Fillet(body, edge, r);
            K.Check(made, what);
            // One new face, with three sides: across the top, and down either side to the point.
            Assert.Equal(b.FaceCount(body) + 2, b.FaceCount(made), what + ": faces (the upright's round and the narrowing one)");
            double narrow = before - b.MassProperties(made).Volume - Straight(r);
            Assert.RelNear(gone, narrow, 1e-3, what + ": what the narrowing part takes away");
            if (occ == null) continue;
            var handed = occ.Deserialize(b.ToOpenCascade((BrepShape)made));
            Assert.True(occ.IsValid(handed, out var problem), $"{what}: OpenCascade finds fault with the body ({problem})");
            Assert.RelNear(b.MassProperties(made).Volume, occ.MassProperties(handed).Volume, 1e-7, what + ": volume as OpenCascade measures it");
        }
    }

    /// <summary>All four uprights in one go: four times the one, and each bottom round then has a narrowing round at both its ends.</summary>
    [Test]
    public static void AllFourUprights()
    {
        var b = K.Brep;
        var body = Body();
        double before = b.MassProperties(body).Volume;
        var made = b.Fillet(body, Uprights(body, true), 2);
        K.Check(made, "four uprights rounded 2");
        Assert.Equal(b.FaceCount(body) + 8, b.FaceCount(made), "faces");
        Assert.RelNear(4 * (Straight(2) + 1.685809), before - b.MassProperties(made).Volume, 1e-3, "what the four rounds take away");
        // And what is made can be worked on: the top edges rounded as well, which meet the uprights' rounds.
        var topped = b.Fillet(made, BlendCases.Pick(made, m => Math.Abs(m.Z - High) < 1e-9 && (Math.Abs(m.X) < 1e-9 || Math.Abs(m.Y) < 1e-9 || Math.Abs(m.X - 40) < 1e-9 || Math.Abs(m.Y - 30) < 1e-9)), 1);
        K.Check(topped, "and the top edges rounded 1");
    }

    /// <summary>
    /// A ball larger than the bottom rounds cannot roll down the line where they meet (it would have to touch each
    /// of them from inside, and they bend more tightly than it does): refused, not made wrong.
    /// </summary>
    [Test]
    public static void LargerThanTheRoundsItRunsBetween()
    {
        var body = Body();
        Assert.Throws<KernelException>(() => K.Brep.Fillet(body, Uprights(body, false), 3.5));
    }

    /// <summary>The body goes out as STEP and OpenCascade reads it back whole.</summary>
    [Test]
    public static void GoesOutAsStep()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var closing = occ;
        var b = K.Brep;
        var body = Body();
        var made = b.Fillet(body, Uprights(body, false), 2);
        string path = Path.Combine(Path.GetTempPath(), $"tarazedcad-narrowing-{Guid.NewGuid():N}.step");
        try
        {
            b.ExportStep(path, new[] { new ExportItem("Narrowing", made, null, Mat4d.Identity) });
            var bodies = occ.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
            Assert.Equal(1, bodies.Count, "bodies OpenCascade reads");
            Assert.True(occ.IsValid(bodies[0].Shape!, out var problem), $"OpenCascade finds fault with what it read ({problem})");
            Assert.RelNear(b.MassProperties(made).Volume, occ.MassProperties(bodies[0].Shape!).Volume, 1e-6, "volume read by OpenCascade");
        }
        finally { File.Delete(path); }
    }
}
