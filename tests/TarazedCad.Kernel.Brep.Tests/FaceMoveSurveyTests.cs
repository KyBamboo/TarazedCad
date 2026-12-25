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
    internal static (List<int> Top, List<int> Sides) Sorted(BrepShape body, Box3d box)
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

    /// <summary>
    /// One body of the list with the ring on it or cut from it, hollowed and its ring's faces moved, and the same
    /// thing reached another way: the body's own part hollowed or left alone, a ring made thinner or thicker from
    /// scratch, and the two put together by Union or Subtract. For each ask, the volume by moving the faces and
    /// the volume the second way (null where that way is refused), or a note on why there is no saying.
    /// </summary>
    internal static List<(string Ask, double? Moved, double? Made, string Note)> RingCase(int target, bool with)
    {
        int ring = Array.FindIndex(PairTests.Tools, x => x.Name == "ring");
        var (_, a, moved) = PairTests.Pair(1000, (target * 6 + ring) * 4 + 2);
        return RingCase(a, moved, with);
    }

    /// <summary>The same for any body and any ring (a torus, where it is to be).</summary>
    internal static List<(string Ask, double? Moved, double? Made, string Note)> RingCase(Shape a, Shape moved, bool with)
    {
        var b = K.Brep;
        var list = new List<(string, double?, double?, string)>();
        var how = with ? BooleanOp.Union : BooleanOp.Subtract;
        var body = (BrepShape)b.Boolean(how, a, new[] { moved });
        var tube = (TorusSurface)((BrepShape)moved).Faces.First().Surface;
        Shape Ring(double minor) => b.Torus(new Frame3d(tube.O, tube.A, tube.B), tube.R, minor);
        double v0 = b.MassProperties(body).Volume;
        var (top, _) = Sorted(body, b.Bounds(body));
        var (topAlone, _) = Sorted((BrepShape)a, b.Bounds(a));
        void Tell(string ask, Func<Shape> ours, Func<double> other)
        {
            double? x = null, y = null; string note = "";
            try { var made = ours(); if (b.IsValid(made, out var why)) x = b.MassProperties(made).Volume; else note = "FAULT " + why; } catch (KernelException e) { note = "declined: " + e.Message.Split('\n')[0]; }
            try { y = other(); } catch (KernelException e) { note += " no second way: " + e.Message.Split('\n')[0]; }
            list.Add((ask, x, y, note.Trim()));
        }
        int count = ((BrepShape)a).Faces.Count();
        double Inside(bool open) => b.MassProperties(b.Boolean(how, b.OffsetFaces(a, Enumerable.Range(0, count).Where(k => !open || !topAlone.Contains(k)).ToList(), -0.8),
            new[] { Ring(tube.Rt + (with ? -0.8 : 0.8)) })).Volume;
        foreach (bool open in new[] { true, false })
        {
            string ask = open ? "shell, top open" : "shell, closed";
            if (open && (top.Count == 0 || top.Count != topAlone.Count)) { list.Add((ask, null, null, "the top is not the body's own alone")); continue; }
            // (Where rounds lead up to the top, moving them takes the top along (see Offset Face and rounds): the
            // body's own part with its top left open cannot be made by moving faces, and there is no second way.)
            bool along = false;
            try
            {
                along = open && b.MassProperties(b.OffsetFaces(a, Enumerable.Range(0, count).Where(k => !topAlone.Contains(k)).ToList(), -0.8)).Volume
                    <= b.MassProperties(b.OffsetFaces(a, Enumerable.Range(0, count).ToList(), -0.8)).Volume * (1 + 1e-9);
            }
            catch (KernelException) { }
            if (along) { list.Add((ask, null, null, "rounds take the top along")); continue; }
            Tell(ask, () => b.Shell(body, open ? top : new List<int>(), 0.8), () => v0 - Inside(open));
        }
        var faces = body.Faces.ToList();
        var ringFaces = Enumerable.Range(0, faces.Count).Where(k => faces[k].Surface is TorusSurface s && Math.Abs(s.R - tube.R) < 1e-9 && Vec3d.Distance(s.O, tube.O) < 1e-9).ToList();
        if (ringFaces.Count == 0) { list.Add(("ring's faces", null, null, "none left")); return list; }
        foreach (double d in new[] { 0.5, -0.5 })
            Tell($"ring's faces {(d > 0 ? "out" : "in")}", () => b.OffsetFaces(body, ringFaces, d), () => b.MassProperties(b.Boolean(how, a, new[] { Ring(tube.Rt + (with ? d : -d)) })).Volume);
        return list;
    }

    /// <summary>Every body of the list with the ring, as <see cref="RingCase"/> has it. (Set TARAZED_RINGCHECK to "all" or to body numbers; minutes.)</summary>
    [Test]
    public static void RingsMovedAgreeWithRingsMadeThatSize()
    {
        if (Environment.GetEnvironmentVariable("TARAZED_RINGCHECK") is not { Length: > 0 } which) { Assert.Skip("set TARAZED_RINGCHECK to run"); return; }
        var bodies = BlendSurveyTests.Bodies();
        int ring = Array.FindIndex(PairTests.Tools, x => x.Name == "ring");
        int perTarget = 1 + 2 * PairTests.Tools.Length;
        for (int t = 0; t < PairTests.Targets.Length; t++)
            foreach (bool with in new[] { true, false })
            {
                int bi = t * perTarget + 1 + 2 * ring + (with ? 0 : 1);
                if (which != "all" && !which.Split(',').Contains(bi.ToString())) continue;
                try
                {
                    foreach (var (ask, x, y, note) in RingCase(t, with))
                        Console.WriteLine($"{bi} {bodies[bi].Name} / {ask} :: {(x is { } p && y is { } q ? Math.Abs(p - q) <= 2e-7 * Math.Abs(q) ? "AGREE" : $"DISAGREE by {p - q:F4}" : "-")} | moved {x:F6} | made {y:F6} {note}");
                }
                catch (Exception e) { Console.WriteLine($"{bi} {bodies[bi].Name} :: BODY NOT MADE [{e.Message.Split('\n')[0]}]"); }
            }
    }
}
