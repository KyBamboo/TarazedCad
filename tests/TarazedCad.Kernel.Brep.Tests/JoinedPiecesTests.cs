using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The shapes of the two round/chamfer families that are left (the hand-over record, "The joining"), made by joining
/// pieces on: each piece a body of its own, made by the kernel's own rounds and chamfers on a plainer body, and
/// joined to the body it belongs on along faces that lie in one another.
/// </summary>
public static class JoinedPiecesTests
{
    private static double V(Shape s) => K.Brep.MassProperties(s).Volume;
    private static Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);
    private static void Say(string what) { if (Environment.GetEnvironmentVariable("TARAZEDCAD_LADDER_PRINT") == "1") Console.WriteLine("PIECES\t" + what); }

    /// <summary>The edges of a body between a face on one kind of surface and a face on another, whose middle passes a test.</summary>
    private static List<int> Between(Shape s, Func<Surface, bool> one, Func<Surface, bool> other, Func<Vec3d, bool> where)
    {
        var body = (BrepShape)s;
        var all = body.Edges();
        var faces = body.Solids.SelectMany(x => x.Faces).ToList();
        return Enumerable.Range(0, all.Count).Where(i =>
        {
            var e = all[i];
            if (e.IsDegenerate || e.Curve == null) return false;
            var by = faces.Where(f => f.Loops.Any(l => l.Coedges.Any(c => ReferenceEquals(c.Edge, e)))).Select(f => f.Surface).Distinct().ToList();
            return by.Count == 2 && (one(by[0]) && other(by[1]) || one(by[1]) && other(by[0])) && where(e.Curve.At(0.5 * (e.T0 + e.T1)));
        }).ToList();
    }

    /// <summary>The numbers of the edges of a body that pass through a point.</summary>
    private static List<int> Through(Shape s, Vec3d point)
    {
        var all = ((BrepShape)s).Edges();
        return Enumerable.Range(0, all.Count).Where(i => !all[i].IsDegenerate && all[i].Curve != null
            && Vec3d.Distance(all[i].Curve!.At(Math.Clamp(all[i].Curve!.ParamOf(point, 0.5 * (all[i].T0 + all[i].T1)), all[i].T0, all[i].T1)), point) < 1e-6).ToList();
    }

    /// <summary>
    /// 29.2 (the hand-over record, kind 2): a ball with an upright cylinder through it off centre, the two rings of inside
    /// edges chamfered by 0.8. At each of the four corners where the cylinder's rim comes down to the ball, the
    /// chamfer of the arc (ball against the cylinder's flat end) and the chamfer of the cut (ball against the
    /// cylinder's side) are each carried on and mitred. Made here from pieces, with nothing but the kernel's
    /// chamfers of one run and its joins and cuts: the arc's chamfer as it is on a ball with a wide flat at that
    /// height (the whole circle), the cut's chamfer as it is on a ball with a longer cylinder (the cut carried on),
    /// and of those what lies inside the cylinder, what lies on the body's side of the end, and what lies in both.
    /// Held to the figure worked out without either kernel (chamfer_mitre_29_2.py), piece by piece and in all.
    /// </summary>
    [Test]
    public static void TheMitreOf29_2FromPiecesJoinedOn()
    {
        var b = K.Brep;
        var (_, ball, tool) = PairTests.Pair(1000, (2 * 6 + 1) * 4 + 2);
        var box = b.Bounds(tool);
        double x = box.Center.X, y = box.Center.Y, z0 = box.Min.Z, z1 = box.Max.Z;
        var body = b.Boolean(BooleanOp.Union, ball, new[] { tool });
        double before = V(body);
        // The cylinder carried on 0.5 past each end: the cut at either end goes on that much further (not all the
        // way round: the ball's top is 0.99 above the end), and it is what "inside the cylinder" means beyond the end.
        var longer = b.Cylinder(At(x, y, z0 - 0.5), 4.5, z1 - z0 + 1.0);
        var onLonger = b.Boolean(BooleanOp.Union, ball, new[] { longer });
        var made = body;
        foreach (var (top, arc, cut, corner) in new[] { (false, 1.0212330712, 4.9465240233, 0.0855845483), (true, 0.9995021777, 4.9866385678, 0.0843390393) })
        {
            string end = top ? "top" : "bottom";
            double z = top ? z1 : z0;
            // The cut's chamfer carried on: on the ball with the longer cylinder.
            var cutWedge = b.Boolean(BooleanOp.Subtract, b.Chamfer(onLonger, Between(onLonger, s => s is SphereSurface, s => s is CylinderSurface, m => m.Z > 0 == top), 0.8), new[] { onLonger });
            // The arc's chamfer, whole: on the ball with a wide flat at the end's height (a disc 3 thick, 7 across).
            var onFlat = b.Boolean(BooleanOp.Union, ball, new[] { b.Cylinder(At(0, 0, top ? z - 3 : z), 7, 3) });
            var arcWedge = b.Boolean(BooleanOp.Subtract, b.Chamfer(onFlat, Between(onFlat, s => s is SphereSurface, s => s is PlaneSurface, m => m.Z > 0 == top), 0.8), new[] { onFlat });
            // Of the arc's wedge what is inside the cylinder; of the cut's what is on the body's side of the end;
            // and what is in both: the two mitred corners.
            var inside = b.Boolean(BooleanOp.Intersect, arcWedge, new[] { longer });
            var side = b.Boolean(BooleanOp.Intersect, cutWedge, new[] { b.Box(At(-30, -30, top ? z - 40 : z), 60, 60, 40) });
            var both = b.Boolean(BooleanOp.Intersect, arcWedge, new[] { cutWedge });
            Say($"{end}: the arc's piece {V(inside):R}, the cut's {V(side):R}, the corners {V(both):R} ({b.Solids(both).Count} solids)");
            Assert.Near(arc, V(inside), 2e-6, end + ": the arc's chamfer inside the cylinder");
            Assert.Near(cut, V(side), 1e-5, end + ": the cut's chamfer on the body's side of the end");
            Assert.Equal(2, b.Solids(both).Count, end + ": two corners");
            Assert.Near(2 * corner, V(both), 1e-6, end + ": the two mitred corners");
            foreach (var piece in new[] { inside, side, both }) made = b.Boolean(BooleanOp.Union, made, new[] { piece });
        }
        K.Check(made, "29.2 from pieces");
        Say($"29.2 from pieces: {V(made):R}, added {V(made) - before:R} (figure 12.2937450)");
        Assert.Near(12.2937450, V(made) - before, 3e-5, "29.2 from pieces: what the chamfers add");
    }

    /// <summary>
    /// The same by the kernel's own chamfer (BrepKernel.MitredFromPieces): 29.2 is made, not declined, its new
    /// faces the shape asked for, and what it adds the figure's. And the mitre is not taken where a pick is not of
    /// that kind: the same body with its outside rims picked as well (29.4) is declined as it was.
    /// </summary>
    [Test]
    public static void TheKernelMakes29_2()
    {
        var b = K.Brep;
        var (body, edges, name) = BlendSurveyTests.Case(29, 2);
        double before = V(body);
        var made = (BrepShape)b.Chamfer(body, edges, 0.8);
        Say($"{name}: {V(made):R}, added {V(made) - before:R}, {b.FaceCount(made)} faces");
        Assert.Null(BlendSurveyTests.Fault(body, made, 0.8, false), name);
        K.Check(made, name);
        Assert.Near(12.2937450, V(made) - before, 3e-5, name + ": what the chamfers add");
        Assert.Equal(1, b.Solids(made).Count, name + ": one solid");
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_JOIN_MESH") is { Length: > 0 } dir) { WriteMesh(dir, "body29", body); WriteMesh(dir, "made29", made); }
        var (same, all, whole) = BlendSurveyTests.Case(29, 4);
        var declined = Assert.Throws<KernelException>(() => b.Chamfer(same, all, 0.8));
        Assert.True(declined.Message.Contains("an edge that the round does not end on"), whole + ": " + declined.Message);
    }

    /// <summary>A short threaded shaft (the list's, with two turns), the round of one root edge on it, and the strip that round added.</summary>
    internal static (Shape Plain, Shape Filled, Shape Strip) ShortThread(double turns = 2)
    {
        var b = K.Brep;
        Vec2d P(double x, double y) => new(x, y);
        var tooth = new PlanarProfile(new Frame3d(Vec3d.Zero, new Vec3d(Math.Cos(0.37), Math.Sin(0.37), 0), Vec3d.UnitZ), new Region2d(new Loop2d(
            new LineSeg2d(P(8, -1.2), P(11.5, 0)), new LineSeg2d(P(11.5, 0), P(8, 1.2)), new LineSeg2d(P(8, 1.2), P(8, -1.2)))).Normalized());
        var plain = b.Boolean(BooleanOp.Subtract, b.Cylinder(At(0, 0, -6), 10, 12), new[] { b.Transform(b.HelicalSweep(tooth, Axis3d.Z, 3.0, turns), Mat4d.Translate(0, 0, -1.5 * turns)) });
        var all = ((BrepShape)plain).Edges();
        // A root edge: a helix 8 from the axis, the lower of the groove's two.
        int root = Enumerable.Range(0, all.Count).Where(i => all[i].Curve is BSpline3 && Enumerable.Range(1, 3).All(k => { var p = all[i].Curve!.At(all[i].T0 + (all[i].T1 - all[i].T0) * k / 4); return Math.Abs(Math.Sqrt(p.X * p.X + p.Y * p.Y) - 8) < 1e-6; }))
            .OrderBy(i => all[i].Curve!.At(0.5 * (all[i].T0 + all[i].T1)).Z).First();
        var filled = b.Fillet(plain, new[] { root }, 0.8);
        return (plain, filled, b.Boolean(BooleanOp.Subtract, filled, new[] { plain }));
    }

    /// <summary>
    /// Kind 1's way, as far as joining goes: the round of a thread's root as a body of its own (the strip the round
    /// adds, the whole thread long: its sides lie in the flank and in the root's cylinder, its face is the fitted
    /// round), joined onto the threaded shaft, and onto the shaft with a ball joined on across the groove, on
    /// either side. Each must be the body made the other way about, the round first and the ball after, which
    /// meets no faces that lie in one another: to a millionth of a mm³. (With the ball on the far side the join
    /// was declined, "the cuts in a face do not close into regions": on the ball the round's line leaves along
    /// the root's, and at one corner the walk took the wrong one. See Booleans.Pieces.)
    /// </summary>
    [Test]
    public static void AThreadsRootRoundJoinsOnAsAStrip()
    {
        var b = K.Brep;
        var (plain, filled, strip) = ShortThread();
        Assert.Equal(1, b.Solids(strip).Count, "the strip is one solid");
        Assert.Near(V(filled) - V(plain), V(strip), 1e-6, "the strip is what the round adds");
        foreach (var (what, centre) in new (string, Vec3d?)[] { ("no ball", null), ("a ball across the groove", new Vec3d(2.57886, 0.905973, 0.0361294)), ("a ball across the groove, on the other side", new Vec3d(-2.57886, -0.905973, 0.0361294)) })
        {
            var body = centre is { } c ? b.Boolean(BooleanOp.Union, plain, new[] { b.Sphere(c, 7) }) : plain;
            var roundFirst = centre is { } c2 ? b.Boolean(BooleanOp.Union, filled, new[] { b.Sphere(c2, 7) }) : filled;
            var made = b.Boolean(BooleanOp.Union, body, new[] { strip });
            K.Check(made, what);
            Say($"{what}: the strip joined on {V(made):R}; the round first and the ball after {V(roundFirst):R}");
            Assert.Near(V(roundFirst), V(made), 1e-6, what + ": the strip joined on is the round made first");
            Assert.Near(V(roundFirst), V(b.Boolean(BooleanOp.Union, strip, new[] { body })), 1e-6, what + ": the same, the strip first");
            if (centre != null && Environment.GetEnvironmentVariable("TARAZEDCAD_JOIN_MESH") is { Length: > 0 } dir && what.EndsWith("side")) { WriteMesh(dir, "thread_body", body); WriteMesh(dir, "thread_made", made); WriteMesh(dir, "thread_strip", strip); }
        }
    }

    /// <summary>
    /// 135.1's body (the list's threaded shaft, seven turns, with a ball joined on) and the round of its root, the
    /// whole thread long, made on the shaft before the ball and joined on as a strip. It must be the round made
    /// first and the ball joined after, and its round faces the shape asked for. (Six minutes: run when asked,
    /// TARAZEDCAD_JOIN_LONG=1. Not 135.1's own answer, which rounds one run of the root and not the others the
    /// ball parts it from; and the kernel does not make it from the body alone: see the hand-over record.)
    /// </summary>
    [Test]
    public static void TheRootRoundOfAThreadWithABallJoinedOnAsAStrip()
    {
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_JOIN_LONG") != "1") { Assert.Skip("set TARAZEDCAD_JOIN_LONG=1 (six minutes)"); return; }
        var b = K.Brep;
        var (body, edges, name) = BlendSurveyTests.Case(135, 1);
        var (_, _, ball) = PairTests.Pair(1000, (10 * 6 + 2) * 4 + 2);
        var e = body.Edges()[edges[0]];
        var plain = PairTests.Targets[10].Make();
        var filled = b.Fillet(plain, Through(plain, e.Curve!.At(0.5 * (e.T0 + e.T1))), 0.8);
        var strip = b.Boolean(BooleanOp.Subtract, filled, new[] { plain });
        var made = b.Boolean(BooleanOp.Union, body, new[] { strip });
        var roundFirst = b.Boolean(BooleanOp.Union, filled, new[] { ball });
        Say($"{name}: strip {V(strip):R}; joined on {V(made):R}; the round first and the ball after {V(roundFirst):R}");
        K.Check(made, name);
        Assert.Null(BlendSurveyTests.Fault(body, made, 0.8, true), name);
        Assert.Near(V(roundFirst), V(made), 1e-5, name + ": the strip joined on is the round made first");
    }

    /// <summary>A body's display mesh as a text file, for the pictures (TARAZEDCAD_JOIN_MESH=folder).</summary>
    internal static void WriteMesh(string dir, string name, Shape s, TessellationOptions? how = null)
    {
        Directory.CreateDirectory(dir);
        var m = K.Brep.Tessellate(s, how ?? TessellationOptions.Fine);
        using var w = new StreamWriter(Path.Combine(dir, name + ".mesh"));
        w.WriteLine($"P {m.Positions.Count}"); foreach (var p in m.Positions) w.WriteLine($"{p.X:R} {p.Y:R} {p.Z:R}");
        w.WriteLine($"T {m.Indices.Count / 3}"); for (int i = 0; i < m.Indices.Count; i += 3) w.WriteLine($"{m.Indices[i]} {m.Indices[i + 1]} {m.Indices[i + 2]} {(m.TriangleFace.Count > i / 3 ? m.Faces[m.TriangleFace[i / 3]].Kind.ToString() : "Other")}");
        int n = m.Edges.Count(e => !e.IsSeam); w.WriteLine($"E {n}");
        foreach (var e in m.Edges.Where(e => !e.IsSeam)) w.WriteLine(string.Join(" ", e.Points.Select(p => $"{p.X:R},{p.Y:R},{p.Z:R}")));
    }
}
