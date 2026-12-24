using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Shell, Offset Face and Draft on every body of the blend survey's list (<see cref="BlendSurveyTests.Bodies"/>),
/// one line each: hollowed with its top open and closed all round, a face drawn by lot moved out and in, its upright
/// sides tilted, and one of them alone. What the Tarazed kernel makes has to pass its own check and change the volume
/// the way the operation does; what it declines it says in words, and with TARAZED_FACEMOVES_OCC=1 (where
/// OpenCascade is here) what OpenCascade makes of the same is put after it: refused, faulty by its own check, not one
/// closed solid, or a sound solid with the volume it came to. Run by hand: TARAZED_FACEMOVES=1,
/// TARAZED_FACEMOVES_ONLY=14,22 for some bodies only, TARAZED_FACEMOVES_PART=0/2 to share the list between processes,
/// TARAZED_FACEMOVES_CRASHED=126.3,... for cases where OpenCascade took the process down (not asked again).
/// Fails if the kernel made anything with a fault.
/// </summary>
public static class FaceMoveSurveyTests
{
    private sealed record Ask(string Name, Func<IGeometryKernel, Shape, Shape> Run, Func<double, double, bool> Volume);

    [Test]
    public static void TheWholeList()
    {
        if (Environment.GetEnvironmentVariable("TARAZED_FACEMOVES") is not { Length: > 0 }) { Assert.Skip("set TARAZED_FACEMOVES=1 to run the list"); return; }
        var b = K.Brep;
        var bodies = BlendSurveyTests.Bodies();
        var part = (Environment.GetEnvironmentVariable("TARAZED_FACEMOVES_PART") ?? "0/1").Split('/').Select(int.Parse).ToArray();
        var only = (Environment.GetEnvironmentVariable("TARAZED_FACEMOVES_ONLY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var crashed = (Environment.GetEnvironmentVariable("TARAZED_FACEMOVES_CRASHED") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        OcctKernel? occ = null;
        if (Environment.GetEnvironmentVariable("TARAZED_FACEMOVES_OCC") is { Length: > 0 }) OcctKernel.TryCreate(out occ, out _);
        using var closing = occ;
        int made = 0, declined = 0; var faulty = new List<string>();
        for (int bi = 0; bi < bodies.Count; bi++)
        {
            if (bi % part[1] != part[0] || (only.Count > 0 && !only.Contains(bi.ToString()))) continue;
            BrepShape body;
            try { body = (BrepShape)bodies[bi].Make(); }
            catch (Exception e) { Console.WriteLine($"{bi}: {bodies[bi].Name} :: BODY NOT MADE [{e.Message}]"); continue; }
            var box = b.Bounds(body);
            double v0 = b.MassProperties(body).Volume;
            var (top, sides) = Sorted(body, box);
            var lot = new Random(1000 + bi);
            int count = body.Faces.Count();
            int one = lot.Next(count), side = sides.Count > 0 ? sides[lot.Next(sides.Count)] : -1;
            var neutral = new Plane3d(new Vec3d(0, 0, box.Min.Z), Vec3d.UnitZ);
            double tilt = 3 * Math.PI / 180;
            var asks = new List<Ask>
            {
                new($"shell, top open ({top.Count})", (k, s) => k.Shell(s, top, 0.8), (a, z) => z < a),
                new("shell, closed", (k, s) => k.Shell(s, Array.Empty<int>(), 0.8), (a, z) => z < a),
                new($"offset face {one} out", (k, s) => k.OffsetFaces(s, new[] { one }, 0.5), (a, z) => z != a),
                new($"offset face {one} in", (k, s) => k.OffsetFaces(s, new[] { one }, -0.5), (a, z) => z != a),
            };
            if (sides.Count > 0)
            {
                asks.Add(new($"draft the sides ({sides.Count})", (k, s) => k.Draft(s, sides, Vec3d.UnitZ, neutral, tilt), (a, z) => z != a));
                asks.Add(new($"draft side {side}", (k, s) => k.Draft(s, new[] { side }, Vec3d.UnitZ, neutral, tilt), (a, z) => z != a));
            }
            for (int ai = 0; ai < asks.Count; ai++)
            {
                var ask = asks[ai];
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string line = $"{bi}.{ai}: {bodies[bi].Name} / {ask.Name} ::";
                try
                {
                    var result = ask.Run(b, body);
                    long took = clock.ElapsedMilliseconds;
                    double v = b.MassProperties(result).Volume;
                    string? fault = !b.IsValid(result, out var problem) ? $"FAULT {problem}" : !ask.Volume(v0, v) ? $"FAULT the volume {v:F4} of {v0:F4}" : null;
                    if (fault != null) faulty.Add($"{bi}.{ai} {ask.Name}: {fault}");
                    made++;
                    line += $" ok {took}ms v={v:F6} dv={v - v0:F4}{(fault == null ? "" : " " + fault)}";
                }
                catch (KernelException e)
                {
                    declined++;
                    line += $" DECLINED {clock.ElapsedMilliseconds}ms [{e.Message}]";
                    if (occ != null) line += " " + (crashed.Contains($"{bi}.{ai}") ? "{occ CRASHED the process}" : Theirs(occ, b, body, ask, v0));
                }
                catch (Exception e)
                {
                    faulty.Add($"{bi}.{ai} {ask.Name}: {e.GetType().Name}");
                    line += $" CRASHED {clock.ElapsedMilliseconds}ms [{e.GetType().Name}: {e.Message}]";
                }
                Console.WriteLine(line); Console.Out.Flush();
            }
        }
        Console.WriteLine($"  {made + declined} shells, offsets and drafts: {made} made, {declined} declined, {faulty.Count} made with a fault");
        Assert.True(faulty.Count == 0, $"{faulty.Count} made with a fault: " + string.Join("; ", faulty.Take(5)));
    }

    /// <summary>OpenCascade's outcome on the same body: "occ FAILED" with what it said, or "occ ok" with its check, the solids and the volume.</summary>
    private static string Theirs(OcctKernel occ, BrepKernel b, BrepShape body, Ask ask, double v0)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var theirs = occ.Deserialize(b.ToOpenCascade(body));
            var made = ask.Run(occ, theirs);
            double v = occ.MassProperties(made).Volume;
            bool valid = occ.IsValid(made, out _);
            int solids = occ.SolidCount(made);
            return $"{{occ ok {clock.ElapsedMilliseconds}ms {(valid ? "valid" : "INVALID")} {(solids == 1 ? "" : $"SOLIDS={solids} ")}{(ask.Volume(v0, v) ? "" : "VOLUME ")}dv={v - v0:F4}}}";
        }
        catch (Exception e) { return $"{{occ FAILED {clock.ElapsedMilliseconds}ms {e.Message}}}"; }
    }

    /// <summary>The body's top faces (flat, facing up, at the top of the box) and its upright sides (flat or not, facing across), by number.</summary>
    private static (List<int> Top, List<int> Sides) Sorted(BrepShape body, Box3d box)
    {
        var fs = body.Faces.ToList();
        List<int> top = new(), sides = new();
        for (int i = 0; i < fs.Count; i++)
        {
            var c = fs[i].Loops[0].Coedges[0];
            var uv = c.Pcurve.At(0.5 * (c.Edge.T0 + c.Edge.T1));
            var n = fs[i].Outward(uv.X, uv.Y).Normalized();
            var real = fs[i].Loops[0].Coedges.Where(x => !x.Edge.IsDegenerate).ToList();
            var at = real.Aggregate(Vec3d.Zero, (sum, x) => sum + x.Edge.At(0.5 * (x.Edge.T0 + x.Edge.T1))) / Math.Max(1, real.Count);
            if (fs[i].Surface is PlaneSurface && n.Z > 0.99 && Math.Abs(at.Z - box.Max.Z) < 1e-6) top.Add(i);
            else if (Math.Abs(n.Z) < 0.05) sides.Add(i);
        }
        return (top, sides);
    }
}
