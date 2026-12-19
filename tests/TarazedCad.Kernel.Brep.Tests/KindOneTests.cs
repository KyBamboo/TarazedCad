using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Kind 1 of the round/chamfer cases that are left (the hand-over record, "Kind 1"): the side of the round leaves its
/// face before the end, because a part joined on, or a cut, has taken some of the face. The rule: the round or
/// chamfer is made as if the faces it runs on were whole, and what was joined on across its path is left as it is.
/// </summary>
public static class KindOneTests
{
    private static double V(Shape s) => K.Brep.MassProperties(s).Volume;
    private static Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);
    private static Frame3d Turned(double x, double y, double z, double degrees) { double a = degrees * Math.PI / 180; return new(new Vec3d(x, y, z), new Vec3d(Math.Cos(a), Math.Sin(a), 0), new Vec3d(-Math.Sin(a), Math.Cos(a), 0)); }
    private static void Say(string what) { if (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_PRINT") == "1") Console.WriteLine("KIND1\t" + what); }

    /// <summary>The numbers of the edges of a body that pass through a point.</summary>
    internal static List<int> Through(Shape s, Vec3d point)
    {
        var all = ((BrepShape)s).Edges();
        return Enumerable.Range(0, all.Count).Where(i => !all[i].IsDegenerate && all[i].Curve != null
            && Vec3d.Distance(all[i].Curve!.At(Math.Clamp(all[i].Curve!.ParamOf(point, 0.5 * (all[i].T0 + all[i].T1)), all[i].T0, all[i].T1)), point) < 1e-6).ToList();
    }

    private static string Kind(Surface s) => s.GetType().Name.Replace("Surface", "");

    /// <summary>What lies about an edge: its ends, its faces, and the faces at each corner.</summary>
    internal static string About(BrepShape body, Edge e)
    {
        var faces = body.Solids.SelectMany(x => x.Faces).ToList();
        string At(Vertex v)
        {
            var here = faces.Where(f => f.Loops.Any(l => l.Coedges.Any(c => ReferenceEquals(c.Edge.V0, v) || ReferenceEquals(c.Edge.V1, v)))).ToList();
            var edges = body.Edges().Where(x => !x.IsDegenerate && (ReferenceEquals(x.V0, v) || ReferenceEquals(x.V1, v))).ToList();
            return $"({v.P.X:F3},{v.P.Y:F3},{v.P.Z:F3}) faces [{string.Join(",", here.Select(f => Kind(f.Surface) + "#" + faces.IndexOf(f)))}] edges {edges.Count}";
        }
        var by = faces.Where(f => f.Loops.Any(l => l.Coedges.Any(c => ReferenceEquals(c.Edge, e)))).ToList();
        return $"{e.Curve?.GetType().Name} between [{string.Join(",", by.Select(f => Kind(f.Surface) + "#" + faces.IndexOf(f)))}] from {At(e.V0)} to {At(e.V1)}";
    }

    /// <summary>
    /// Where the time goes (TARAZEDCAD_KIND1_TIMES=135.1r,139.1c@0.5,29.2c): a list's case, round or chamfer, at a
    /// size (0.8 unless said), with the stopwatch on: the whole, and each stage of the last resort that was taken.
    /// </summary>
    [Test]
    public static void Times()
    {
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_TIMES") is not { Length: > 0 } which) { Assert.Skip("a probe: set TARAZEDCAD_KIND1_TIMES"); return; }
        var b = K.Brep;
        foreach (var one in which.Split(','))
        {
            var spec = one.Split('@');
            double size = spec.Length > 1 ? double.Parse(spec[1], System.Globalization.CultureInfo.InvariantCulture) : 0.8;
            bool round = spec[0].EndsWith('r');
            var numbers = spec[0].TrimEnd('r', 'c').Split('.');
            var (body, edges, name) = BlendSurveyTests.Case(int.Parse(numbers[0]), int.Parse(numbers[1]));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            StageClock.Start(deep: Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_DEEP") == "1");
            string said;
            try { var made = round ? b.Fillet(body, edges, size) : b.Chamfer(body, edges, size); said = $"made {V(made):F6}"; }
            catch (KernelException e) { said = "declined: " + e.Message.Split('.')[0] + $" [as if whole: {WholeFaces.Why ?? "not asked"}]"; }
            StageClock.Mark("after (the answer handed back)");
            var stages = StageClock.Stop();
            Console.WriteLine($"TIMES\t{one}\t{watch.Elapsed.TotalSeconds:F2} s\t{said}");
            foreach (var (stage, ms) in stages) Console.WriteLine($"TIMES\t{one}\t  {ms / 1000:F2} s\t{stage}");
        }
    }

    /// <summary>A probe (TARAZEDCAD_KIND1_PROBE=137.3,136.0): a list's case, its picked edges with their faces, and what the kernel says to its round and chamfer.</summary>
    [Test]
    public static void Probe()
    {
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_PROBE") is not { Length: > 0 } which) { Assert.Skip("a probe: set TARAZEDCAD_KIND1_PROBE"); return; }
        var b = K.Brep;
        foreach (var one in which.Split(','))
        {
            int n = int.Parse(one.Split('.')[0]), pick = int.Parse(one.Split('.')[1]);
            var (body, edges, name) = BlendSurveyTests.Case(n, pick);
            Console.WriteLine($"KIND1\t{name}: {body.Solids.Sum(s => s.Faces.Count)} faces, {body.Edges().Count} edges, volume {V(body):R}");
            foreach (int i in edges.Take(12)) Console.WriteLine($"KIND1\t  edge {i}: {About(body, body.Edges()[i])}");
            if (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_PROBE_RUN") == "1")
            {
                // The run of the first picked edge, edge by edge, and every edge of the faces at its two ends.
                var all = body.Edges(); var faces = body.Solids.SelectMany(x => x.Faces).ToList();
                var run = Rolling.RunOf(body, all[edges[0]]);
                foreach (var e in run) Console.WriteLine($"KIND1\t  run edge {all.IndexOf(e)}: {About(body, e)}");
                var corners = run.SelectMany(e => new[] { e.V0, e.V1 }).ToList();
                foreach (var v in corners.Where(v => corners.Count(x => ReferenceEquals(x, v)) == 1))
                    foreach (var f in faces.Where(f => f.Loops.Any(l => l.Coedges.Any(c => ReferenceEquals(c.Edge.V0, v) || ReferenceEquals(c.Edge.V1, v)))))
                    {
                        Console.WriteLine($"KIND1\t  at end ({v.P.X:F3},{v.P.Y:F3},{v.P.Z:F3}) face {Kind(f.Surface)}#{faces.IndexOf(f)}: {f.Loops.Count} loops");
                        foreach (var c in f.Loops.SelectMany(l => l.Coedges).Where(c => !c.Edge.IsDegenerate && c.Edge.Curve != null))
                        {
                            var e = c.Edge; double len = 0; var last = e.Curve!.At(e.T0);
                            for (int q = 1; q <= 16; q++) { var pt = e.Curve.At(e.T0 + (e.T1 - e.T0) * q / 16); len += Vec3d.Distance(last, pt); last = pt; }
                            var other = Rolling.Between(body, e).Select(x => x.F).FirstOrDefault(x => !ReferenceEquals(x, f));
                            Console.WriteLine($"KIND1\t      edge {all.IndexOf(e)} {e.Curve.GetType().Name} ({e.V0.P.X:F3},{e.V0.P.Y:F3},{e.V0.P.Z:F3})->({e.V1.P.X:F3},{e.V1.P.Y:F3},{e.V1.P.Z:F3}) long {len:F3}, across it {(other == null ? "?" : Kind(other.Surface) + "#" + faces.IndexOf(other))}, {Bend(e, other)}");
                        }
                    }
                string Bend(Edge e, Face? other)
                {
                    if (other == null || Rolling.Between(body, e).Count != 2) return "a seam";
                    try { return Blend.Corner(e, Rolling.Between(body, e)).Convex ? "outside" : "inside"; } catch (KernelException) { return "smooth"; }
                }
                var (_, _, part) = PairTests.Pair(1000, ((n / 13) * 6 + (n % 13 - 1) / 2) * 4 + 2);
                var pb = b.Bounds(part);
                Console.WriteLine($"KIND1\t  the part: from ({pb.Min.X:F3},{pb.Min.Y:F3},{pb.Min.Z:F3}) to ({pb.Max.X:F3},{pb.Max.Y:F3},{pb.Max.Z:F3}), volume {V(part):R}");
            }
            WholeFaces.Told = said => Console.WriteLine("KIND1\t    told: " + said);
            foreach (bool round in new[] { true, false })
                try { var made = round ? b.Fillet(body, edges, 0.8) : b.Chamfer(body, edges, 0.8); Console.WriteLine($"KIND1\t  {(round ? "round" : "chamfer")}: made {V(made):R}"); }
                catch (KernelException e) { Console.WriteLine($"KIND1\t  {(round ? "round" : "chamfer")}: {e.Message}  [as if whole: {WholeFaces.Why ?? "not asked"}]"); }
            WholeFaces.Told = null;
        }
    }

    /// <summary>
    /// A case of the list made by the kernel, against the history: the same round or chamfer made on the body
    /// before its part was joined on (the whole run there), what it adds or takes as a body of its own, the pieces
    /// of that outside the part, and the one of them along the picked run joined onto, or taken from, the body.
    /// </summary>
    private static (double Made, double ByHistory, string? Fault, int Pieces) AgainstHistory(int number, int pick, bool round, int target, int tool, double size = 0.8)
    {
        var b = K.Brep;
        var (body, edges, name) = BlendSurveyTests.Case(number, pick);
        Shape? made = null;
        try { made = round ? b.Fillet(body, edges, size) : b.Chamfer(body, edges, size); }
        catch (KernelException said) { Console.WriteLine($"KIND1\t{name}: not made ({said.Message})"); }
        var (_, _, part) = PairTests.Pair(1000, (target * 6 + tool) * 4 + 2);
        var plain = PairTests.Targets[target].Make();
        var e = body.Edges()[edges[0]];
        var mid = e.Curve!.At(0.5 * (e.T0 + e.T1));
        var blended = round ? b.Fillet(plain, Through(plain, mid), size) : b.Chamfer(plain, Through(plain, mid), size);
        bool adds = V(blended) > V(plain);
        var whole = adds ? b.Boolean(BooleanOp.Subtract, blended, new[] { plain }) : b.Boolean(BooleanOp.Subtract, plain, new[] { blended });
        var pieces = b.Solids(b.Boolean(BooleanOp.Subtract, whole, new[] { part }));
        // The piece along the picked run: the one that has the middle of the picked edge on an edge of its own.
        // (Where the kernel made the body, the piece that gives its volume most nearly is taken as before, and
        // must be that same piece.)
        double Away(Shape piece)
        {
            double least = double.MaxValue;
            foreach (var x in ((BrepShape)piece).Edges())
            {
                if (x.IsDegenerate || x.Curve == null) continue;
                for (int q = 0; q <= 32; q++) least = Math.Min(least, Vec3d.Distance(x.Curve.At(x.T0 + (x.T1 - x.T0) * q / 32), mid));
                least = Math.Min(least, Vec3d.Distance(x.Curve.At(Math.Clamp(x.Curve.ParamOf(mid, 0.5 * (x.T0 + x.T1)), x.T0, x.T1)), mid));
            }
            return least;
        }
        double best = double.MaxValue, byHistory = double.NaN, nearest = double.MaxValue, byNearest = double.NaN;
        foreach (var piece in pieces)
        {
            var with = adds ? b.Boolean(BooleanOp.Union, body, new[] { piece }) : b.Boolean(BooleanOp.Subtract, body, new[] { piece });
            double away = Away(piece);
            Console.WriteLine($"KIND1\t{name}, {(round ? "round" : "chamfer")} {size}: a piece of {V(piece):R}, {away:E2} from the picked edge's middle, gives {V(with):R} (sound: {b.IsValid(with, out _)}, {b.Solids(with).Count} solid)");
            if (away < nearest) { nearest = away; byNearest = V(with); }
            if (made != null) { double off = Math.Abs(V(with) - V(made)); if (off < best) { best = off; byHistory = V(with); } }
        }
        if (made == null) byHistory = byNearest;
        else if (byHistory != byNearest) Console.WriteLine($"KIND1\t{name}: THE PIECE NEAREST THE VOLUME IS NOT THE PIECE ON THE PICKED EDGE ({byHistory:R} against {byNearest:R})");
        // Two more figures for the same body, where the whole strip less the part is one piece: the body before
        // the part, blended, with the part joined on; and the volumes alone, each measured by itself.
        if (pieces.Count == 1)
        {
            try { var joined = b.Boolean(BooleanOp.Union, blended, new[] { part }); Console.WriteLine($"KIND1\t{name}, {(round ? "round" : "chamfer")} {size}: the body before its part, blended, and the part joined on after: {V(joined):R} (sound: {b.IsValid(joined, out _)})"); }
            catch (KernelException said) { Console.WriteLine($"KIND1\t{name}: blended and joined after: not made ({said.Message})"); }
            try { double inPart = V(b.Boolean(BooleanOp.Intersect, whole, new[] { part })); Console.WriteLine($"KIND1\t{name}, {(round ? "round" : "chamfer")} {size}: by volumes alone: body {V(body):R} {(adds ? "+" : "-")} (strip {V(whole):R} - strip in the part {inPart:R}) = {V(body) + (adds ? 1 : -1) * (V(whole) - inPart):R}"); }
            catch (KernelException said) { Console.WriteLine($"KIND1\t{name}: by volumes alone: not made ({said.Message})"); }
        }
        return (made == null ? double.NaN : V(made), byHistory, made == null ? "not made" : BlendSurveyTests.Fault(body, made, size, round), pieces.Count);
    }

    [Test]
    public static void ProbeHistory()
    {
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_HISTORY") is not { Length: > 0 } which) { Assert.Skip("a probe: set TARAZEDCAD_KIND1_HISTORY"); return; }
        foreach (var one in which.Split(','))
        {
            var at = one.Split('@'); double size = at.Length > 1 ? double.Parse(at[1], System.Globalization.CultureInfo.InvariantCulture) : 0.8;
            var a = at[0].Split('.');
            int n = int.Parse(a[0]), pick = int.Parse(a[1][..1]); bool round = a[1].EndsWith("r");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (made, history, fault, pieces) = AgainstHistory(n, pick, round, n / 13, (n % 13 - 1) / 2, size);
            Console.WriteLine($"KIND1\t{one}: {watch.Elapsed.TotalSeconds:F1} s");
            Console.WriteLine($"KIND1\t{one}: made {made:R}; by the history {history:R} (of {pieces} pieces); apart {made - history:E3}; fault: {fault ?? "none"}");
        }
    }
    /// <summary>The edges of a body all of whose points pass a test.</summary>
    private static List<int> Where(Shape s, Func<Vec3d, bool> on)
    {
        var all = ((BrepShape)s).Edges();
        return Enumerable.Range(0, all.Count).Where(i => !all[i].IsDegenerate && all[i].Curve != null && Enumerable.Range(0, 5).All(k => on(all[i].Curve!.At(all[i].T0 + (all[i].T1 - all[i].T0) * (k + 0.5) / 5)))).ToList();
    }

    /// <summary>OpenCascade's volume for the same round or chamfer, if it is there and makes one (evidence, not the standard).</summary>
    private static double? Theirs(Shape body, List<int> edges, bool round, double size = 0.8)
    {
        if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) return null;
        using (occ)
        {
            try { var theirs = occ.Deserialize(K.Brep.ToOpenCascade(body)); return occ.MassProperties(round ? occ.Fillet(theirs, edges, size) : occ.Chamfer(theirs, edges, size)).Volume; }
            catch (Exception) { return null; }
        }
    }

    /// <summary>What the kernel said to a round or chamfer before it made such edges as if their faces were whole ("made" if it made it).</summary>
    private static string WasDeclined(Shape body, List<int> edges, bool round)
    {
        WholeFaces.Off = true;
        try { _ = round ? K.Brep.Fillet(body, edges, 0.8) : K.Brep.Chamfer(body, edges, 0.8); return "made"; }
        catch (KernelException e) { return e.Message; }
        finally { WholeFaces.Off = false; }
    }

    /// <summary>A post of radius 10 from z = -15 to 15 with a square groove round its middle (floor at radius 8, from z = -1.2 to 1.2), the floor's seam turned to the given angle.</summary>
    private static Shape GroovedPost(double seam)
    {
        var b = K.Brep;
        var groove = b.Boolean(BooleanOp.Subtract, b.Cylinder(At(0, 0, -1.2), 12, 2.4), new[] { b.Cylinder(Turned(0, 0, -5, seam), 8, 10) });
        return b.Boolean(BooleanOp.Subtract, b.Cylinder(At(0, 0, -15), 10, 30), new[] { groove });
    }
    private static List<int> LowerRoot(Shape body) => Where(body, p => Math.Abs(p.Z + 1.2) < 1e-6 && Math.Abs(Math.Sqrt(p.X * p.X + p.Y * p.Y) - 8) < 1e-6);
    private static List<int> TopRim(Shape body) => Where(body, p => Math.Abs(p.Z - 15) < 1e-6 && Math.Abs(Math.Sqrt(p.X * p.X + p.Y * p.Y) - 10) < 1e-6);

    /// <summary>
    /// Five shapes whose round has a formula (kind1_figures.py), each with the edges to round by 0.8 and what the
    /// round adds (+) or takes (-) by the rule: the round's ring made as if the faces were whole, less what of it
    /// lies in the part joined on.
    /// </summary>
    internal static IEnumerable<(int Number, string Name, Shape Body, List<int> Edges, double Figure)> StandIns()
    {
        var b = K.Brep;
        {
            // 1. The grooved post under a ball of radius 10 about (6, 0, 8.8): the ball covers the groove's floor
            // down to 0.2 mm above the lower root at the x axis; the root itself it never covers.
            var body = b.Boolean(BooleanOp.Union, GroovedPost(12), new[] { b.Sphere(new Vec3d(6, 0, 8.8), 10) });
            yield return (1, "a groove's root, a ball over the floor beside it", body, LowerRoot(body), 6.9024840);
        }
        {
            // 2. A post with a collar of radius 12 up to half a millimetre below its top rim.
            var body = b.Boolean(BooleanOp.Union, b.Cylinder(At(0, 0, -15), 10, 30), new[] { b.Cylinder(At(0, 0, -5), 12, 19.5) });
            yield return (2, "a post's rim, a collar half a millimetre below it", body, TopRim(body), -8.114786871);
        }
        {
            // 3. A post with a ball of radius sqrt(39.04) about (14, 0, 10) on its side, up to 0.2 mm below the rim.
            var body = b.Boolean(BooleanOp.Union, b.Cylinder(Turned(0, 0, -15, 3), 10, 30), new[] { b.Sphere(new Vec3d(14, 0, 10), Math.Sqrt(39.04)) });
            yield return (3, "a post's rim, a ball on the side below it", body, TopRim(body), -8.4138328);
        }
        {
            // 4. The grooved post under a ball of radius sqrt(109): it covers the lower root too, within 18.6 degrees.
            var body = b.Boolean(BooleanOp.Union, GroovedPost(28), new[] { b.Sphere(new Vec3d(6, 0, 8.8), Math.Sqrt(109)) });
            yield return (4, "a groove's root that ends in a ball", body, LowerRoot(body), 6.1805948);
        }
        {
            // 5. A post through a ball of radius sqrt(261) about (5.66, 0, 0): it covers the rim within 32 degrees.
            var body = b.Boolean(BooleanOp.Union, b.Cylinder(Turned(0, 0, -15, 41), 10, 30), new[] { b.Sphere(new Vec3d(5.66, 0, 0), Math.Sqrt(261)) });
            yield return (5, "a post's rim that ends in a ball", body, TopRim(body), -6.6751753);
        }
    }

    /// <summary>
    /// Shape 6, the narrowing at the run's own end (k137/figures.py): a block with a blind straight groove cut
    /// with the thread's own tooth (2.4 wide at 2 deep, to a point 1.5 above the top), from x = 10 to x = 30; its
    /// +y flank held as a fitted face without a formula (a ruled face between its crest and its floor edge: the
    /// same flat face, but nothing the kernel has a solid for), as a thread's flank is. The body: the groove
    /// filled up to 0.455 below the top from its start wall to about x = 17, which leaves the flank's edge on the
    /// start wall 0.481 long, as the cone does in the list's 137.3. The plain body is the same without the fill.
    /// What a chamfer or a round of 0.8 along the +y crest takes by the rule: the strip as if the flank were
    /// whole (its cross-section times 20), less what of it lies in the fill (over the cross-section deeper than
    /// 0.455, the length from the wall to the fill's end face).
    /// </summary>
    internal static (Shape Plain, Shape Body, Shape Fill) EndStandIn(bool fitted = true)
    {
        var b = K.Brep;
        static Vec2d P(double x, double y) => new(x, y);
        var tooth = new PlanarProfile(new Frame3d(new Vec3d(10, 0, 0), Vec3d.UnitY, Vec3d.UnitZ), new Region2d(new Loop2d(
            new LineSeg2d(P(-1.2, 18), P(1.2, 18)), new LineSeg2d(P(1.2, 18), P(0, 21.5)), new LineSeg2d(P(0, 21.5), P(-1.2, 18)))).Normalized());
        var plain = b.Boolean(BooleanOp.Subtract, b.Box(At(0, -15, 0), 40, 30, 20), new[] { b.Extrude(tooth, 0, 20) });
        // (The fill's end face is upright, through the crest at x = 17, and turned ten degrees from square to the
        // groove: square to it, its cut with the slab's top lay along one of the top's own lines, and that the
        // combining does not take.)
        double turn = 10 * Math.PI / 180, crest = 1.2 * 1.5 / 3.5;
        Vec3d along = new(Math.Cos(turn), Math.Sin(turn), 0), across = new(-Math.Sin(turn), Math.Cos(turn), 0);
        var fill = b.Box(new Frame3d(new Vec3d(17, crest, 17) - along * 12 - across * 4, along, across), 12, 8, 3 - 0.455);
        var body = b.Boolean(BooleanOp.Union, plain, new[] { fill });
        if (!fitted) return (plain, body, fill);
        static bool Flank(Vec3d p) => p.Y > 0 && Math.Abs(2 * (p.Y - 1.2 * 1.5 / 3.5) + (1.2 - 1.2 * 1.5 / 3.5) * (p.Z - 20)) < 1e-9;
        var (plainHeld, ruled) = HeldAsFitted((BrepShape)plain, Flank, null);
        // (And the whole of it turned out of square with the axes, for the same reason: the boxes the kernel limits
        // a flat part's solid with are square to them, and would cut the ruled flank along its own lines.)
        return (b.Transform(plainHeld, EndTurn), b.Transform(HeldAsFitted((BrepShape)body, Flank, ruled).Body, EndTurn), b.Transform(fill, EndTurn));
    }
    private static readonly Mat4d EndTurn = Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.7);
    private static readonly Mat4d EndTurnBack = Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), -0.7);
    /// <summary>
    /// A body with one of its flat faces with straight edges (the one all of whose corners pass the test) held as
    /// a ruled face instead: the same place, the same edges, but a surface the kernel has no formula for. The
    /// ruled surface is the one given, or, for a face of four sides, the one between its two longer sides.
    /// </summary>
    private static (Shape Body, LoftSurface Ruled) HeldAsFitted(BrepShape body, Func<Vec3d, bool> on, LoftSurface? ruled)
    {
        var faces = body.Solids.Single().Faces.ToList();
        var flat = faces.Single(f => f.Surface is PlaneSurface && f.Loops.Count == 1 && f.Loops[0].Coedges.All(c => c.Edge.Curve is Line3 && on(c.Edge.V0.P) && on(c.Edge.V1.P)));
        var round = flat.Loops[0].Coedges.ToList();
        if (ruled == null)
        {
            // The two long edges (first and third of the four, or second and fourth), both followed the same way.
            Assert.Equal(4, round.Count, "a face of four sides");
            int first = Vec3d.Distance(round[0].Edge.V0.P, round[0].Edge.V1.P) >= Vec3d.Distance(round[1].Edge.V0.P, round[1].Edge.V1.P) ? 0 : 1;
            Edge low = round[first].Edge, high = round[first + 2].Edge;
            bool same = Vec3d.Dot(low.V1.P - low.V0.P, high.V1.P - high.V0.P) > 0;
            ruled = new LoftSurface(new[] { low.Curve!, high.Curve! }, new[] { low.T0, same ? high.T0 : high.T1 }, new[] { low.T1, same ? high.T1 : high.T0 }, new[] { 0.0, 1.0 }, 1);
        }
        var uvMid = new Vec2d(0.5, 0.5);
        var loop = new Loop(round.Select(c =>
        {
            var e = c.Edge;
            Vec2d from = ruled.Inverse(e.Curve!.At(e.T0), uvMid), to = ruled.Inverse(e.Curve.At(e.T1), uvMid), d = (to - from) / (e.T1 - e.T0);
            Assert.True(Vec3d.Distance(ruled.At(from.X, from.Y), e.Curve.At(e.T0)) < 1e-9 && Vec3d.Distance(ruled.At(to.X, to.Y), e.Curve.At(e.T1)) < 1e-9, "the edge's ends are on the ruled surface");
            return new Coedge(e, c.Forward, new Line2(from - d * e.T0, d));
        }));
        var middle = round[0].Pcurve.At(0.5 * (round[0].Edge.T0 + round[0].Edge.T1));
        var held = Face.Make(ruled, Vec3d.Dot(ruled.Normal(0.5, 0.5), flat.Outward(middle.X, middle.Y)) > 0, new[] { loop });
        faces[faces.IndexOf(flat)] = held;
        var made = new BrepShape(K.Brep, new[] { new Solid(faces) });
        Assert.True(K.Brep.IsValid(made, out var problem), "the body with its flat face held as a fitted one: " + problem);
        return (made, ruled);
    }
    internal static List<int> UpperCrest(Shape body) => Where(body, turned => { var p = EndTurnBack.TransformPoint(turned); return Math.Abs(p.Z - 20) < 1e-6 && Math.Abs(p.Y - 1.2 * 1.5 / 3.5) < 1e-6; });
    /// <summary>What a chamfer (first) and a round of 0.8 take from shape 6: the strip whole, and less what lies in the fill (k137/figures.py).</summary>
    internal static readonly (double Whole, double Taken)[] EndFigures = { (6.05405405405405, 5.71966164204548), (5.75300043760544, 5.4123839611271) };

    [Test]
    public static void ProbeEnd()
    {
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_END") is not { Length: > 0 } what) { Assert.Skip("a probe: set TARAZEDCAD_KIND1_END"); return; }
        var b = K.Brep;
        var (plain, body, fill) = EndStandIn();
        Console.WriteLine($"KIND1\tshape 6: plain {V(plain):R} ({((BrepShape)plain).Solids.Sum(x => x.Faces.Count)} faces), body {V(body):R} ({((BrepShape)body).Solids.Sum(x => x.Faces.Count)} faces), fill {V(fill):R}; crest edges plain {UpperCrest(plain).Count}, body {UpperCrest(body).Count}");
        foreach (int i in UpperCrest(body)) Console.WriteLine($"KIND1\t  crest edge {i}: {About((BrepShape)body, ((BrepShape)body).Edges()[i])}");
        WholeFaces.Told = said => Console.WriteLine("KIND1\t    told: " + said);
        foreach (bool round in new[] { false, true })
        {
            if (what != "1" && what != (round ? "r" : "c")) continue;
            var (whole, taken) = EndFigures[round ? 1 : 0];
            string kind = round ? "round" : "chamfer";
            try { var made = round ? b.Fillet(plain, UpperCrest(plain), 0.8) : b.Chamfer(plain, UpperCrest(plain), 0.8); Console.WriteLine($"KIND1\tshape 6 plain, {kind}: takes {V(plain) - V(made):R}; formula {whole:R}; apart {V(plain) - V(made) - whole:E2}"); }
            catch (KernelException e) { Console.WriteLine($"KIND1\tshape 6 plain, {kind}: {e.Message}"); }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var made = round ? b.Fillet(body, UpperCrest(body), 0.8) : b.Chamfer(body, UpperCrest(body), 0.8);
                Console.WriteLine($"KIND1\tshape 6, {kind}: takes {V(body) - V(made):R}; formula {taken:R}; apart {V(body) - V(made) - taken:E2}; sound {b.IsValid(made, out _)}, {b.Solids(made).Count} solid; fault: {BlendSurveyTests.Fault((BrepShape)body, made, 0.8, round) ?? "none"}; {watch.Elapsed.TotalSeconds:F1} s");
            }
            catch (KernelException e) { Console.WriteLine($"KIND1\tshape 6, {kind}: {e.Message} [as if whole: {WholeFaces.Why ?? "not asked"}]; {watch.Elapsed.TotalSeconds:F1} s"); }
            watch.Restart();
            try
            {
                if (WholeFaces.Run(b, (BrepShape)body, UpperCrest(body), 0.8, round) is { } direct)
                    Console.WriteLine($"KIND1\tshape 6, {kind}, as if whole, asked directly: takes {V(body) - V(direct):R}; formula {taken:R}; apart {V(body) - V(direct) - taken:E2}; sound {b.IsValid(direct, out _)}, {b.Solids(direct).Count} solid; fault: {BlendSurveyTests.Fault((BrepShape)body, direct, 0.8, round) ?? "none"}; {watch.Elapsed.TotalSeconds:F1} s");
                else Console.WriteLine($"KIND1\tshape 6, {kind}, as if whole, asked directly: not made: {WholeFaces.Why}; {watch.Elapsed.TotalSeconds:F1} s");
            }
            catch (Exception e) { Console.WriteLine($"KIND1\tshape 6, {kind}, as if whole, asked directly: threw {e.Message}"); }
        }
        WholeFaces.Told = null;
    }

    /// <summary>A probe: each shape as the kernel was, as it is, and by the new way asked directly; with OpenCascade's.</summary>
    [Test]
    public static void ProbeStandIns()
    {
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_STANDINS") != "1") { Assert.Skip("a probe: set TARAZEDCAD_KIND1_STANDINS"); return; }
        foreach (var (number, name, body, edges, figure) in StandIns())
        {
            string before = WasDeclined(body, edges, true), now;
            try { var made = K.Brep.Fillet(body, edges, 0.8); now = $"made, {(figure > 0 ? "added" : "taken")} {Math.Abs(V(made) - V(body)):R} (figure {Math.Abs(figure):R}), sound {K.Brep.IsValid(made, out _)}, solids {K.Brep.Solids(made).Count}"; }
            catch (KernelException e) { now = $"{e.Message} [as if whole: {WholeFaces.Why ?? "not asked"}]"; }
            string direct;
            try { direct = WholeFaces.Run(K.Brep, (BrepShape)body, edges, 0.8, true) is { } whole ? $"made, {Math.Abs(V(whole) - V(body)):R}, sound {K.Brep.IsValid(whole, out _)}" : "not made: " + WholeFaces.Why; }
            catch (Exception e) { direct = "threw " + e.Message; }
            Console.WriteLine($"KIND1\tshape {number}, {name} ({edges.Count} edges): before: {before}; now: {now}; as if whole, asked directly: {direct}; OpenCascade {Theirs(body, edges, true)?.ToString("R") ?? "does not make it"} from {V(body):R}");
        }
    }

    /// <summary>
    /// The new way held to formulas. On two shapes the round's side leaves its face along the middle of the run,
    /// over a part joined on, and what the rule gives has a figure of its own: shape 1 (an inside edge: the ring
    /// the round adds, less what of it the ball covers, summed to the seventh decimal) and shape 2 (an outside
    /// edge: the ring the round takes above the collar's top, by a formula). The new way is asked directly here,
    /// because the kernel does not come to it for these: shape 2 it made before by rolling alone (the same body),
    /// and shape 1 it declines as not fitting, a face beside the edge being too narrow, which is left as it was
    /// (the refusal the new way answers is the other one, "an edge that the round does not end on", which so far
    /// only thread-like bodies give: there the narrowed face is divided along its length, and a dividing line is
    /// cut short. Those are held against their history below.)
    /// </summary>
    [Test]
    public static void AsIfTheFacesWereWholeGivesTheFormulasFigure()
    {
        foreach (var (number, name, body, edges, figure) in StandIns().Where(x => x.Number <= 2))
        {
            Assert.True(edges.Count >= 1, name + ": the edge is there");
            var made = WholeFaces.Run(K.Brep, (BrepShape)body, edges, 0.8, true);
            Assert.True(made != null, $"shape {number}, {name}: made as if the faces were whole ({WholeFaces.Why})");
            K.Check(made!, name);
            Assert.Equal(1, K.Brep.Solids(made!).Count, name + ": one solid");
            Say($"shape {number}, {name}: as if whole {V(made!) - V(body):R} (figure {figure:R})");
            Assert.Near(figure, V(made!) - V(body), number == 2 ? 1e-8 : 1e-6, $"shape {number}, {name}: what the round adds or takes");
        }
        // What the kernel itself says to them is as it was.
        var all = StandIns().ToList();
        Assert.Equal("The fillet does not fit: a face beside the edge is not wide enough for it.", WasDeclined(all[0].Body, all[0].Edges, true), "shape 1 as the kernel was");
        Assert.Throws<KernelException>(() => K.Brep.Fillet(all[0].Body, all[0].Edges, 0.8), "shape 1 is still declined");
    }

    /// <summary>
    /// The rule is the one the kernel already kept where rolling alone could: four shapes where a part joined on
    /// covers some of a face beside the round (2 and 3: along the middle of an outside edge; 4 and 5: towards
    /// where the round ends in the part), which it made before this work and makes the same now, held here to
    /// their figures for the first time. To five millionths of a mm³: where a ball's sphere crosses the round the
    /// body's edges are fitted curves, good to a ten-millionth of a millimetre over some ten mm² of face.
    /// </summary>
    [Test]
    public static void RoundsBesideAPartJoinedOnHoldTheirFigures()
    {
        foreach (var (number, name, body, edges, figure) in StandIns().Where(x => x.Number >= 2))
        {
            Assert.Equal("made", WasDeclined(body, edges, true), $"shape {number}, {name}: made before, by rolling alone");
            var made = K.Brep.Fillet(body, edges, 0.8);
            K.Check(made, name);
            Assert.Equal(1, K.Brep.Solids(made).Count, name + ": one solid");
            Say($"shape {number}, {name}: {V(made) - V(body):R} (figure {figure:R}); OpenCascade {(Theirs(body, edges, true) is { } theirs ? (theirs - V(body)).ToString("R") : "does not make it")}");
            Assert.Near(figure, V(made) - V(body), number == 2 ? 1e-8 : 5e-6, $"shape {number}, {name}: what the round adds or takes");
        }
    }

    /// <summary>Meshes for the pictures (TARAZEDCAD_KIND1_MESH=folder; add TARAZEDCAD_KIND1_MESH_LONG=1 for the list's two cases, seven minutes).</summary>
    [Test]
    public static void Pictures()
    {
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_MESH") is not { Length: > 0 } dir) { Assert.Skip("pictures: set TARAZEDCAD_KIND1_MESH to a folder"); return; }
        var b = K.Brep;
        void Write(string name, Shape s) => JoinedPiecesTests.WriteMesh(dir, name, s);
        void Theirs(string name, Shape body, List<int> edges, bool round)
        {
            if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) return;
            using var theirKernel = occ;
            try
            {
                var theirs = occ.Deserialize(K.Brep.ToOpenCascade(body));
                var made = round ? occ.Fillet(theirs, edges, 0.8) : occ.Chamfer(theirs, edges, 0.8);
                Console.WriteLine($"KIND1\t{name}: OpenCascade {occ.MassProperties(made).Volume:R}, sound {occ.IsValid(made, out _)}");
                // (Their body drawn from their own display mesh.)
                var m = occ.Tessellate(made, TessellationOptions.Fine);
                using var w = new StreamWriter(Path.Combine(dir, name + ".mesh"));
                w.WriteLine($"P {m.Positions.Count}"); foreach (var p in m.Positions) w.WriteLine($"{p.X:R} {p.Y:R} {p.Z:R}");
                w.WriteLine($"T {m.Indices.Count / 3}"); for (int i = 0; i < m.Indices.Count; i += 3) w.WriteLine($"{m.Indices[i]} {m.Indices[i + 1]} {m.Indices[i + 2]} {(m.TriangleFace.Count > i / 3 ? m.Faces[m.TriangleFace[i / 3]].Kind.ToString() : "Other")}");
                int count = m.Edges.Count(e => !e.IsSeam); w.WriteLine($"E {count}");
                foreach (var e in m.Edges.Where(e => !e.IsSeam)) w.WriteLine(string.Join(" ", e.Points.Select(p => $"{p.X:R},{p.Y:R},{p.Z:R}")));
            }
            catch (Exception e) { Console.WriteLine($"KIND1\t{name}: OpenCascade does not make it ({e.Message})"); }
        }
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_MESH_END") == "1")
        {
            // 137.3 as the kernel makes it, and the same body built by its history (the plain thread's crest
            // blended, the cone joined on after), written where OpenCascade's body is for the other cases.
            var (body, edges, name) = BlendSurveyTests.Case(137, 3);
            Write("c137_body", body);
            var (_, _, part) = PairTests.Pair(1000, ((137 / 13) * 6 + (137 % 13 - 1) / 2) * 4 + 2);
            var plain = PairTests.Targets[137 / 13].Make();
            var e = body.Edges()[edges[0]]; var mid = e.Curve!.At(0.5 * (e.T0 + e.T1));
            foreach (bool round in new[] { false, true })
            {
                string tag = "c137" + (round ? "r" : "c");
                var made = round ? b.Fillet(body, edges, 0.8) : b.Chamfer(body, edges, 0.8);
                Write(tag + "_made", made);
                var blended = round ? b.Fillet(plain, Through(plain, mid), 0.8) : b.Chamfer(plain, Through(plain, mid), 0.8);
                var history = b.Boolean(BooleanOp.Union, blended, new[] { part });
                Write(tag + "_theirs", history);
                Console.WriteLine($"KIND1\t{tag}: {name}: made {V(made):R}, by its history {V(history):R}, apart {V(made) - V(history):E2}; OpenCascade {(KindOneTests.Theirs(body, edges, round) is { } theirs ? theirs.ToString("R") : "does not make it")}");
            }
            return;
        }
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_MESH_LONG") == "1")
        {
            foreach (var (n, round) in new[] { (135, true), (139, true), (139, false) })
            {
                var (body, edges, name) = BlendSurveyTests.Case(n, 1);
                string tag = $"c{n}{(round ? "r" : "c")}";
                if (round || n != 139) Write($"c{n}_body", body);
                var all = ((BrepShape)body).Edges();
                Console.WriteLine($"KIND1\t{tag}: {name}; picked edge from {all[edges[0]].V0.P} to {all[edges[0]].V1.P}");
                var made = round ? b.Fillet(body, edges, 0.8) : b.Chamfer(body, edges, 0.8);
                Console.WriteLine($"KIND1\t{tag}: Tarazed {V(made):R} from {V(body):R}");
                Write(tag + "_made", made);
                Theirs(tag + "_theirs", body, edges, round);
            }
            return;
        }
        // The rule on the two shapes with a formula: the faces whole (the body before its part), the round there,
        // the body as it is, and the round with the part left as it is.
        {
            var plain = GroovedPost(12);
            var rolled = b.Fillet(plain, LowerRoot(plain), 0.8);
            var all = StandIns().ToList();
            var made = WholeFaces.Run(K.Brep, (BrepShape)all[0].Body, all[0].Edges, 0.8, true)!;
            Write("s1_plain", plain); Write("s1_rolled", rolled); Write("s1_body", all[0].Body); Write("s1_made", made);
            Write("s1_strip", b.Boolean(BooleanOp.Subtract, rolled, new[] { plain }));
            Theirs("s1_theirs", all[0].Body, all[0].Edges, true);
        }
        {
            var plain = b.Cylinder(At(0, 0, -15), 10, 30);
            var rolled = b.Fillet(plain, TopRim(plain), 0.8);
            var all = StandIns().ToList();
            var made = b.Fillet(all[1].Body, all[1].Edges, 0.8);
            Write("s2_plain", plain); Write("s2_rolled", rolled); Write("s2_body", all[1].Body); Write("s2_made", made);
            Write("s2_strip", b.Boolean(BooleanOp.Subtract, plain, new[] { rolled }));
            Theirs("s2_theirs", all[1].Body, all[1].Edges, true);
            Write("s3_body", all[2].Body); Write("s3_made", b.Fillet(all[2].Body, all[2].Edges, 0.8)); Theirs("s3_theirs", all[2].Body, all[2].Edges, true);
        }
    }

    /// <summary>
    /// 135.1, one of the nine: the root of a thread rounded where a ball joined onto the shaft covers the far side
    /// of the groove's floor (the floor is a cylinder, the ball a ball: both have a formula, and the ball is taken
    /// off the floor's surface whole). Declined until now. Volume as made; the shape check is the survey's. Held
    /// against the history (the root rounded on the shaft before the ball, that strip less the ball, the piece
    /// along the picked run joined on) by TheListsCasesAgainstTheirHistory, when asked.
    /// </summary>
    [Test]
    public static void TheRootOfAThreadUnderABallJoinedOn()
    {
        var b = K.Brep;
        var (body, edges, name) = BlendSurveyTests.Case(135, 1);
        var made = b.Fillet(body, edges, 0.8);
        Assert.Null(BlendSurveyTests.Fault(body, made, 0.8, true), name);
        K.Check(made, name, facing: -1);
        Say($"{name}: {V(made):R}, added {V(made) - V(body):R}");
        Assert.RelNear(8202.705628, V(made), 1e-8, name + ": volume");
    }

    /// <summary>
    /// 139.1: the crest of a thread rounded where a ring joined onto the shaft covers some of the land (a
    /// cylinder: the ring is taken off its surface) and some of the flank (a fitted face without a formula:
    /// uncovered by a thin slab made on its own surface along the run). Declined until now. (Its chamfer, made the
    /// same way, is held with the long ones below: two more minutes.)
    /// </summary>
    [Test]
    public static void TheCrestOfAThreadUnderARingJoinedOn()
    {
        var b = K.Brep;
        var (body, edges, name) = BlendSurveyTests.Case(139, 1);
        var made = b.Fillet(body, edges, 0.8);
        Assert.Null(BlendSurveyTests.Fault(body, made, 0.8, true), name);
        K.Check(made, name, facing: -1);
        Say($"{name}, round: {V(made):R}, taken {V(body) - V(made):R}");
        Assert.RelNear(8463.977630, V(made), 1e-8, name + ": volume");
    }

    /// <summary>
    /// Shape 6: the narrowing at the run's own end, against its formula. A blind groove whose flank is a fitted
    /// face, filled at its start so that the flank's edge on the start wall is 0.481 long where the chamfer wants
    /// 0.8 and the round 1.12. As if the flank were whole: the slab goes to the run's end, flush with the wall.
    /// Asked of the last resort directly (as shape 1 is): what the kernel says to this body, "does not fit: a face
    /// beside the edge is not wide enough", is left standing.
    /// </summary>
    [Test]
    public static void TheNarrowingAtTheRunsOwnEndGivesTheFormulasFigure()
    {
        var b = K.Brep;
        var (plain, body, _) = EndStandIn();
        Assert.Equal(1, UpperCrest(plain).Count, "the plain groove's crest");
        Assert.Equal(1, UpperCrest(body).Count, "the filled groove's crest");
        foreach (bool round in new[] { false, true })
        {
            var (whole, taken) = EndFigures[round ? 1 : 0];
            string kind = round ? "round" : "chamfer";
            // The plain groove, by rolling alone: the strip whole, flat at the walls.
            var alone = round ? b.Fillet(plain, UpperCrest(plain), 0.8) : b.Chamfer(plain, UpperCrest(plain), 0.8);
            Assert.Near(whole, V(plain) - V(alone), 1e-8, $"shape 6 plain, {kind}: the strip whole");
            Assert.Throws<KernelException>(() => _ = round ? b.Fillet(body, UpperCrest(body), 0.8) : b.Chamfer(body, UpperCrest(body), 0.8), $"shape 6, {kind}: what the kernel says is as it was");
            var made = WholeFaces.Run(b, (BrepShape)body, UpperCrest(body), 0.8, round);
            Assert.True(made != null, $"shape 6, {kind}: made as if the flank were whole ({WholeFaces.Why})");
            K.Check(made!, "shape 6, " + kind);
            Assert.Equal(1, b.Solids(made!).Count, $"shape 6, {kind}: one solid");
            Assert.Null(BlendSurveyTests.Fault((BrepShape)body, made!, 0.8, round), $"shape 6, {kind}: the shape asked for");
            Say($"shape 6, {kind}: takes {V(body) - V(made!):R} (formula {taken:R})");
            Assert.Near(taken, V(body) - V(made!), 1e-7, $"shape 6, {kind}: what it takes");
        }
    }

    /// <summary>
    /// 137.3, one of the nine: the crest of a thread chamfered, and rounded, where a cone joined onto the shaft
    /// fills the start of the groove: the flank's edge on the thread's start wall is 0.481 long, and the cone
    /// crosses the flank again a turn later. Declined until now ("an edge that the round does not end on").
    /// Volumes as made; the shape check is the survey's. Held against the history (the plain thread's crest
    /// blended, the cone joined on after, three ways) by TheListsCasesAgainstTheirHistory, when asked.
    /// </summary>
    [Test]
    public static void TheCrestOfAThreadUnderAConeAtItsStart()
    {
        var b = K.Brep;
        var (body, edges, name) = BlendSurveyTests.Case(137, 3);
        foreach (bool round in new[] { false, true })
        {
            var made = round ? b.Fillet(body, edges, 0.8) : b.Chamfer(body, edges, 0.8);
            Assert.Null(BlendSurveyTests.Fault(body, made, 0.8, round), name);
            K.Check(made, name, facing: -1);
            Say($"{name}, {(round ? "round" : "chamfer")}: {V(made):R}, taken {V(body) - V(made):R}");
            Assert.RelNear(round ? 8015.787163 : 8009.301310, V(made), 1e-9, name + (round ? ", round" : ", chamfer") + ": volume");
        }
    }

    /// <summary>
    /// 139.1's round at other sizes. At 0.5 and 1.0 it was declined while 0.3 and 0.8 were made: not by the rule
    /// but by the strip, the difference of two whole bodies that the combining refused at those two sizes. With
    /// the parts put back there is no strip. (Held against the history at 0.3 and 0.8, long; at 0.5 and 1.0 the
    /// history's own strip is that same difference, which the kernel still cannot make.)
    /// </summary>
    [Test]
    public static void TheCrestOfAThreadUnderARingAtOtherSizes()
    {
        var b = K.Brep;
        var (body, edges, name) = BlendSurveyTests.Case(139, 1);
        foreach (var (size, volume) in new[] { (0.5, 8513.996329), (1.0, 8418.552105) })
        {
            var made = b.Fillet(body, edges, size);
            Assert.Null(BlendSurveyTests.Fault(body, made, size, true), $"{name} at {size}");
            K.Check(made, $"{name} at {size}", facing: -1);
            Say($"{name}, round {size}: {V(made):R}, taken {V(body) - V(made):R}; OpenCascade {(Theirs(body, edges, true, size) is { } theirs ? theirs.ToString("R") : "does not make it")}");
            Assert.RelNear(volume, V(made), 1e-9, $"{name} at {size}: volume");
        }
    }

    /// <summary>
    /// The list's cases of this kind held against the history: the same round or chamfer made on the body before
    /// its part was joined on (which the kernel makes by rolling alone, with nothing in the way), what that adds
    /// or takes as a body of its own, less the part, and the piece of it along the picked run joined onto or taken
    /// from the body. To a millionth of a mm³. (Ten minutes: when asked, TARAZEDCAD_KIND1_LONG=1; run in the proofs.)
    /// With them 139.1's round at 0.3 and 137.3's chamfer and round (the narrowing at the run's own end).
    /// </summary>
    [Test]
    public static void TheListsCasesAgainstTheirHistory()
    {
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_LONG") != "1") { Assert.Skip("set TARAZEDCAD_KIND1_LONG=1 (ten minutes)"); return; }
        foreach (var (n, pick, round, size, volume) in new[] { (135, 1, true, 0.8, 8202.705628), (139, 1, true, 0.8, 8463.977630), (139, 1, false, 0.8, 8459.617890), (139, 1, true, 0.3, 8534.888005), (137, 3, false, 0.8, 8009.301310), (137, 3, true, 0.8, 8015.787163) })
        {
            var (made, history, fault, pieces) = AgainstHistory(n, pick, round, n / 13, (n % 13 - 1) / 2, size);
            Console.WriteLine($"KIND1\t{n}.{pick} {(round ? "round" : "chamfer")} {size}: made {made:R}; by the history {history:R} (of {pieces} pieces); apart {made - history:E3}");
            Assert.Null(fault, $"{n}.{pick}");
            Assert.Near(history, made, 1e-6, $"{n}.{pick} {(round ? "round" : "chamfer")} {size}: as the history has it");
            Assert.RelNear(volume, made, 1e-8, $"{n}.{pick} {(round ? "round" : "chamfer")} {size}: volume");
        }
    }
}
