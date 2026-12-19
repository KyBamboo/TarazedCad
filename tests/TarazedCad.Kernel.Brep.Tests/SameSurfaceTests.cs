using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Join, cut and intersect of bodies whose faces lie in one another (<see cref="SameSurfaceCases"/>): every rung of
/// the ladder, all three operations, both orders, done by the Tarazed kernel alone, sound, drawn closed, and with the
/// volume worked out by hand.
/// </summary>
public static class SameSurfaceTests
{
    private static double V(Shape s) => K.Brep.MassProperties(s).Volume;

    /// <summary>One operation of one rung: "made", or what was wrong (declined in which words, unsound, the wrong volume).</summary>
    internal static string Try(Func<Shape> make, double want, double slack, OcctKernel? occ = null)
    {
        var b = K.Brep;
        Shape r;
        try { r = make(); }
        catch (KernelException e) when (want == 0 && e.Message.Contains("got nothing")) { return "made"; }
        catch (KernelException e) { return "DECLINED: " + e.Message.Split('\n')[0]; }
        catch (Exception e) { return "THREW " + e.GetType().Name + ": " + e.Message.Split('\n')[0]; }
        if (want == 0) return $"WRONG: a body of {V(r):R} where nothing should be left";
        try
        {
            var parts = b.Solids(r);
            foreach (var part in parts.Count > 1 ? parts : new[] { r })
            {
                K.Check(part, "", null, 0.015);
                if (K.OpenEdges(b.Tessellate(part, TessellationOptions.Default)) != 0) return "UNSOUND: open edges in the coarser display mesh";
            }
        }
        catch (Exception e) { return "UNSOUND" + e.Message.Split('\n')[0]; }
        double got = V(r);
        if (Math.Abs(got - want) > slack * Math.Max(1, Math.Abs(want))) return $"WRONG: volume {got:R}, wanted {want:R}";
        if (occ != null)
        {
            var handed = occ.Deserialize(b.ToOpenCascade(r));
            if (!occ.IsValid(handed, out var problem)) return "made (OpenCascade's checker: " + problem + ")";
        }
        return "made";
    }

    internal static IEnumerable<(string What, Func<Shape> Make, double Want)> Operations(SameSurfaceCases.Rung r)
    {
        var b = K.Brep;
        yield return ("join", () => b.Boolean(BooleanOp.Union, r.A, new[] { r.B }), r.Join);
        yield return ("join, swapped", () => b.Boolean(BooleanOp.Union, r.B, new[] { r.A }), r.Join);
        yield return ("first less second", () => b.Boolean(BooleanOp.Subtract, r.A, new[] { r.B }), r.AlessB);
        yield return ("second less first", () => b.Boolean(BooleanOp.Subtract, r.B, new[] { r.A }), r.BlessA);
        yield return ("in both", () => b.Boolean(BooleanOp.Intersect, r.A, new[] { r.B }), r.Both);
        yield return ("in both, swapped", () => b.Boolean(BooleanOp.Intersect, r.B, new[] { r.A }), r.Both);
    }

    [Test]
    public static void EveryRungOfTheLadder()
    {
        bool print = Environment.GetEnvironmentVariable("TARAZEDCAD_LADDER_PRINT") == "1";
        string? only = Environment.GetEnvironmentVariable("TARAZEDCAD_LADDER_ONLY");
        OcctKernel.TryCreate(out var occ, out string? _);
        using var closing = occ;
        var wrong = new List<string>();
        string? meshes = Environment.GetEnvironmentVariable("TARAZEDCAD_JOIN_MESH");
        int number = 0;
        foreach (var rung in SameSurfaceCases.Ladder())
        {
            number++;
            if (only != null && !rung.Name.Contains(only)) continue;
            if (meshes is { Length: > 0 })
            {
                // For the pictures: the two bodies, and the three bodies made of them.
                var b = K.Brep;
                Directory.CreateDirectory(meshes);
                File.AppendAllText(Path.Combine(meshes, "rungs.txt"), $"{number:00}\t{rung.Name}\t{rung.Join:R}\t{rung.AlessB:R}\t{rung.Both:R}\n");
                foreach (var (tag, make) in new (string, Func<Shape>)[] { ("a", () => rung.A), ("b", () => rung.B), ("join", () => b.Boolean(BooleanOp.Union, rung.A, new[] { rung.B })),
                    ("less", () => b.Boolean(BooleanOp.Subtract, rung.A, new[] { rung.B })), ("both", () => b.Boolean(BooleanOp.Intersect, rung.A, new[] { rung.B })) })
                    try { JoinedPiecesTests.WriteMesh(meshes, $"rung{number:00}_{tag}", make(), TessellationOptions.Default); } catch (KernelException) { }
            }
            foreach (var (what, make, want) in Operations(rung))
            {
                string said = Try(make, want, rung.Slack, occ);
                if (print) Console.WriteLine($"LADDER\t{rung.Name}\t{what}\t{said}");
                if (said != "made") wrong.Add($"{rung.Name}, {what}: {said}");
            }
        }
        Assert.True(wrong.Count == 0, wrong.Count + " wrong:\n  " + string.Join("\n  ", wrong));
    }
}
