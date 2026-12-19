using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Rounds and chamfers along the edges of extruded sketches with splines and ellipses in them, where the edge passes
/// from one side face to the next (a chain), and chamfers along curved edges of any kind (Rolling.cs).
/// </summary>
public static class ChainTests
{
    private static Vec2d P(double x, double y) => new(x, y);
    private static bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;
    private static Shape Prism(double height, params Curve2d[] outline) => K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(outline))), 0, height);
    private static Curve2d[] TabOutline(double x0, double y0, double scale) => new Curve2d[]
    {
        new LineSeg2d(P(x0, y0), P(x0 + 40 * scale, y0)),
        new SplineSeg2d(new List<Vec2d> { P(x0 + 40 * scale, y0), P(x0 + 55 * scale, y0), P(x0 + 55 * scale, y0 + 20 * scale), P(x0 + 40 * scale, y0 + 20 * scale) }),
        new LineSeg2d(P(x0 + 40 * scale, y0 + 20 * scale), P(x0, y0 + 20 * scale)), new LineSeg2d(P(x0, y0 + 20 * scale), P(x0, y0)),
    };

    /// <summary>A plate 40 × 20 × 10 with a spline bulge on its right end that leaves and arrives along the long sides (no corner).</summary>
    internal static Shape Tab => Prism(10, TabOutline(0, 0, 1));
    /// <summary>The same with half an ellipse for the bulge.</summary>
    internal static Shape Oval => Prism(10, new LineSeg2d(P(0, 0), P(40, 0)), new EllipseSeg2d(P(40, 10), 15, 10, 0, -Math.PI / 2, Math.PI), new LineSeg2d(P(40, 20), P(0, 20)), new LineSeg2d(P(0, 20), P(0, 0)));
    /// <summary>The same with a spline bulge that meets the long sides at sharp corners.</summary>
    internal static Shape Kinked => Prism(10, new LineSeg2d(P(0, 0), P(40, 0)), new SplineSeg2d(new List<Vec2d> { P(40, 0), P(50, 5), P(50, 15), P(40, 20) }), new LineSeg2d(P(40, 20), P(0, 20)), new LineSeg2d(P(0, 20), P(0, 0)));
    /// <summary>An egg: two half ellipses of one height and different lengths, joined smoothly. Its outline is one chain all the way round.</summary>
    internal static Shape Egg => Prism(8, new EllipseSeg2d(P(0, 0), 15, 10, 0, -Math.PI / 2, Math.PI), new EllipseSeg2d(P(0, 0), 8, 10, 0, Math.PI / 2, Math.PI));
    /// <summary>A block with a pocket of the tab's shape sunk 6 deep into its top.</summary>
    internal static Shape Pocket => K.Brep.Boolean(BooleanOp.Subtract, K.Brep.Box(Frame3d.XY, 60, 30, 10), new[] { K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(TabOutline(8, 8, 0.7)))), 4, 12) });

    /// <summary>A block with an egg-shaped hollow sunk 6 deep into its top: the hollow's mouth and floor are each one chain all the way round.</summary>
    internal static Shape Hollow => K.Brep.Boolean(BooleanOp.Subtract, K.Brep.Box(Frame3d.XY, 60, 30, 10), new[] { K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(
        new EllipseSeg2d(P(28, 15), 15, 10, 0, -Math.PI / 2, Math.PI), new EllipseSeg2d(P(28, 15), 8, 10, 0, Math.PI / 2, Math.PI)))), 4, 12) });

    /// <summary>The length of the egg's outline (two half ellipses, 15 and 8 long, both 10 high), summed finely.</summary>
    internal static double EggLength
    {
        get
        {
            double length = 0;
            foreach (var (major, minor) in new[] { (15.0, 10.0), (8.0, 10.0) })
                for (int i = 0; i < 20000; i++)
                {
                    double t = -Math.PI / 2 + Math.PI * (i + 0.5) / 20000;
                    length += Math.Sqrt(major * major * Math.Sin(t) * Math.Sin(t) + minor * minor * Math.Cos(t) * Math.Cos(t)) * Math.PI / 20000;
                }
            return length;
        }
    }

    private static bool Top(Vec3d m) => Near(m.Z, 10);
    private static bool Bulge(Vec3d m) => m.X > 40.5;

    private sealed record Case(string Name, Shape Body, Func<Vec3d, bool> Edge, double Size, int NewFaces, bool Outside = true);

    private static IEnumerable<Case> Cases()
    {
        Shape tab = Tab, oval = Oval, kinked = Kinked, egg = Egg, pocket = Pocket, hollow = Hollow;
        // One chain: the bulge and the two straight edges it runs into. Three faces for the three edges.
        yield return new("tab, the chain along its top", tab, m => Top(m) && m.X > 1, 2, 3);
        yield return new("tab, the chain along its bottom", tab, m => Near(m.Z, 0) && m.X > 1, 1.5, 3);
        yield return new("oval, the chain along its top", oval, m => Top(m) && m.X > 1, 2, 3);
        yield return new("egg, round its top", egg, m => Near(m.Z, 8), 1.5, 2);
        // A chain and the edge that closes the outline at two sharp corners: the two meet there, each cut off by the other.
        yield return new("tab, all round its top", tab, Top, 2, 4);
        yield return new("oval, all round its top", oval, Top, 2, 4);
        // Sharp corners at both ends of a curved edge.
        yield return new("kinked, the bulge's top", kinked, m => Top(m) && Bulge(m), 2, 1);
        yield return new("kinked, all round its top", kinked, Top, 2, 4);
        // Inside edges: round the floor of a pocket (a chain and a straight edge, as on the tab).
        yield return new("pocket, its floor", pocket, m => Near(m.Z, 4), 1, 4, false);
        // A hollow with a smooth outline: its floor (inside edges) and its mouth (outside ones), each a closed chain.
        yield return new("hollow, its floor", hollow, m => Near(m.Z, 4), 1, 2, false);
        yield return new("hollow, its mouth", hollow, m => Top(m) && m.X > 10 && m.X < 50 && m.Y > 2 && m.Y < 28, 1, 2);
    }

    /// <summary>
    /// A round follows its edge from face to face: picking one edge of a chain rounds the chain, with a face of the
    /// round for each edge, and the result is OpenCascade's own fillet of the same edges.
    /// </summary>
    [Test]
    public static void ARoundFollowsItsEdgeFromFaceToFace()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        int compared = 0;
        foreach (var c in Cases())
        {
            var edges = BlendCases.Pick(c.Body, c.Edge);
            Assert.True(edges.Count > 0, c.Name + ": edges picked");
            var made = b.Fillet(c.Body, edges, c.Size);
            double before = b.MassProperties(c.Body).Volume, after = K.Check(made, c.Name, null, 0.02).Volume;
            Assert.True(c.Outside ? after < before : after > before, c.Name + ": an outside edge loses material, an inside one gains it");
            Assert.Equal(b.FaceCount(c.Body) + c.NewFaces, b.FaceCount(made), c.Name + ": a face of the round for each edge");
            // Any one edge of a chain stands for the whole chain.
            if (c.NewFaces is 2 or 3)
                foreach (int one in edges)
                    Assert.RelNear(after, b.MassProperties(b.Fillet(c.Body, new[] { one }, c.Size)).Volume, 1e-12, c.Name + ": picked by one of its edges");
            Assert.RelNear(after, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, c.Name + ": saved and loaded");
            if (c.Name.StartsWith("egg"))
            {
                // Round a closed outline with upright sides there is an exact figure for what a round takes off.
                // In section it is the square corner less a quarter disc, r²(1 − π/4), whose own middle is
                // r(5/6 − π/4)/(1 − π/4) in from the side; carried round the outline it sweeps its area times the
                // length of the outline that far in, which is the outline's own length less 2π times that.
                double length = EggLength, r = c.Size;
                // (To seven digits: the round's surface is within 2e-8 mm of the rolled one, which over its whole
                // area is that much of what it takes off.)
                Assert.RelNear(r * r * (1 - Math.PI / 4) * (length - 2 * Math.PI * r * (5.0 / 6 - Math.PI / 4) / (1 - Math.PI / 4)), before - after, 1e-7, c.Name + ": what the round takes off");
            }
            // An edge that ends at sharp corners with nothing else rounded there: the spline's side is carried on
            // straight past its ends, and what the round takes off has an exact figure (SplineEndTests).
            bool alone = c.Name == "kinked, the bulge's top";
            if (alone) Assert.RelNear(before - SplineEndTests.Expected(((BrepShape)c.Body).Edges()[edges[0]], true, c.Size, false), after, 1e-8, c.Name + ": the exact figure");
            if (occ == null) continue;
            var handed = occ.Deserialize(b.ToOpenCascade(made));
            Assert.True(occ.IsValid(handed, out var problem), $"{c.Name}: OpenCascade finds fault with the result ({problem})");
            // (Where the round has a straight run-on in it, OpenCascade's volume integral is only good to four
            // digits: its bend changes at a stroke where the edge ends, and the integral is taken with a fixed
            // number of points across that. Its adaptive integral, VolumePropertiesGK, gives this kernel's figure
            // to ten digits for the same handed-over body; the wrapper uses the plain one. More in SplineEndTests.)
            Assert.RelNear(after, occ.MassProperties(handed).Volume, alone ? 1e-4 : 5e-6, c.Name + ": volume as OpenCascade measures it");
            // (And OpenCascade's own fillet carries the side on in a way of its own there: not the same body.)
            if (alone) continue;
            Shape theirs;
            try { theirs = occ.Fillet(occ.Deserialize(b.ToOpenCascade(c.Body)), edges, c.Size); }
            catch (KernelException) { continue; }       // (not every one of these is within OpenCascade's own reach)
            // (OpenCascade's own round along an ellipse is a fitted surface: on the egg it is a thousandth of the
            // round's volume off the exact figure above, which this kernel's meets to nine digits.)
            Assert.RelNear(occ.MassProperties(theirs).Volume, after, c.Name.StartsWith("egg") ? 2e-5 : 2e-6, c.Name + ": volume against OpenCascade's own fillet");
            compared++;
        }
        if (occ != null) Assert.True(compared >= 9, $"compared with OpenCascade's own: {compared}");
    }

    /// <summary>
    /// A chamfer along a curved edge: on each face its side is the chamfer's size from the old edge (in the plane
    /// square to the edge), all the way along, chains and sharp corners as for a round.
    /// </summary>
    [Test]
    public static void AChamferRunsAlongACurvedEdge()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        var post = b.Split(b.Cylinder(Frame3d.XY, 6, 20), new Plane3d(new Vec3d(0, 0, 12), new Vec3d(0.4, 0, 1).Normalized())).Negative!;
        var ball = b.Split(b.Sphere(Vec3d.Zero, 8), new Plane3d(new Vec3d(0, 0, 4), Vec3d.UnitZ)).Negative!;
        var cases = Cases().Where(c => !c.Name.StartsWith("egg")).Select(c => (c.Name, c.Body, c.Edge, Size: Math.Min(c.Size, 1.5), c.NewFaces, c.Outside, Straight: true)).ToList();
        // (Faces that are curved in the plane square to the edge: the size is then the straight distance to the edge.)
        cases.Add(("post cut at a slant, its rim", post, m => m.Z > 8, 1.0, 2, true, false));
        cases.Add(("ball cut flat, its rim", ball, m => Near(m.Z, 4), 1.0, 2, true, false));
        int compared = 0;
        foreach (var c in cases)
        {
            var edges = BlendCases.Pick(c.Body, c.Edge);
            var made = (BrepShape)b.Chamfer(c.Body, edges, c.Size);
            double before = b.MassProperties(c.Body).Volume, after = K.Check(made, c.Name, null, 0.02).Volume;
            Assert.True(c.Outside ? after < before : after > before, c.Name + ": an outside edge loses material, an inside one gains it");
            if (c.Straight) Assert.Equal(b.FaceCount(c.Body) + c.NewFaces, b.FaceCount(made), c.Name + ": a face of the chamfer for each edge");
            // Every new edge along the chamfer is the chamfer's size from the edge it replaces: measured from points
            // of the old edges, away from their ends, to the nearest point of the new body's edges.
            var old = ((BrepShape)c.Body).Edges();
            // (The chamfer's own lines across it, where it is divided, are not its edges along the run: those lie
            // between a face of the chamfer and a face the body had, on a surface the body had.)
            var had = new HashSet<Surface>(((BrepShape)c.Body).Faces.Select(f => f.Surface), ReferenceEqualityComparer.Instance);
            var now = made.Edges().Where(e => !e.IsDegenerate && !old.Any(o => ReferenceEquals(o, e))
                && made.Faces.Count(f => !had.Contains(f.Surface) && f.Loops.Any(l => l.Coedges.Any(x => ReferenceEquals(x.Edge, e)))) == 1).ToList();
            foreach (int i in edges)
            {
                var e = old[i];
                foreach (double part in new[] { 0.3, 0.5, 0.7 })
                {
                    var p = e.At(e.T0 + (e.T1 - e.T0) * part);
                    double nearest = now.Min(n => Vec3d.Distance(n.At(n.Curve!.ParamOf(p, 0.5 * (n.T0 + n.T1)) is var t && t < n.T0 ? n.T0 : t > n.T1 ? n.T1 : t), p));
                    // (Exactly, where the faces are straight in the plane square to the edge. Where one is curved
                    // there, the chamfer's edge on it is the size away in that plane, and a hair nearer a little
                    // further along.)
                    Assert.Near(c.Size, nearest, c.Straight ? 1e-6 : 0.05 * c.Size, $"{c.Name}: the chamfer's edge is its size from the old edge at {part}");
                    Assert.True(nearest <= c.Size + 1e-6, $"{c.Name}: no nearer than its size at {part}");
                }
            }
            Assert.RelNear(after, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, c.Name + ": saved and loaded");
            // Round the hollow's smooth outline there is an exact figure (as for the egg's round): the chamfer's
            // section is a triangle, size²/2, with its middle a third of the size from the wall; on the floor that
            // is inside the outline, at the mouth outside it.
            if (c.Name == "hollow, its floor") Assert.RelNear(c.Size * c.Size / 2 * (EggLength - 2 * Math.PI * c.Size / 3), after - before, 1e-8, c.Name + ": what the chamfer fills in");
            if (c.Name == "hollow, its mouth") Assert.RelNear(c.Size * c.Size / 2 * (EggLength + 2 * Math.PI * c.Size / 3), before - after, 1e-8, c.Name + ": what the chamfer takes off");
            // (The spline's edge alone, ending at sharp corners: carried on straight, with an exact figure. See the
            // round's test above for what OpenCascade makes of such a body.)
            bool alone = c.Name == "kinked, the bulge's top";
            if (alone) Assert.RelNear(before - SplineEndTests.Expected(old[edges[0]], false, c.Size, false), after, 1e-8, c.Name + ": the exact figure");
            if (occ == null) continue;
            var handed = occ.Deserialize(b.ToOpenCascade(made));
            Assert.True(occ.IsValid(handed, out var problem), $"{c.Name}: OpenCascade finds fault with the result ({problem})");
            Assert.RelNear(after, occ.MassProperties(handed).Volume, alone ? 1e-4 : 5e-6, c.Name + ": volume as OpenCascade measures it");
            if (!c.Straight || alone) continue;
            Shape theirs;
            try { theirs = occ.Chamfer(occ.Deserialize(b.ToOpenCascade(c.Body)), edges, c.Size); }
            catch (KernelException) { continue; }
            // (Along an ellipse OpenCascade's own chamfer is a fitted surface and only roughly this one: there the
            // exact figure above is the test.)
            Assert.RelNear(occ.MassProperties(theirs).Volume, after, c.Name.StartsWith("hollow") ? 1e-3 : 2e-6, c.Name + ": volume against OpenCascade's own chamfer");
            compared++;
        }
        if (occ != null) Assert.True(compared >= 8, $"compared with OpenCascade's own: {compared}");
    }

    /// <summary>What is not covered yet is refused in plain words (and left to OpenCascade by the combined kernel).</summary>
    [Test]
    public static void WhatAChainDoesNotCoverIsRefused()
    {
        var b = K.Brep;
        var kinked = Kinked;
        // The bulge's top and the upright edge at its end: the two rounds leave the flat side at different heights.
        var both = BlendCases.Pick(kinked, m => (Near(m.Z, 5) && Near(m.X, 40) && m.Y < 1) || (Top(m) && Bulge(m)));
        Assert.Equal(2, both.Count);
        var refused = Assert.Throws<KernelException>(() => b.Fillet(kinked, both, 2));
        Assert.True(refused.Message.Contains("cannot round here yet"), refused.Message);
        // The mouth of a pocket with sharp corners, without the straight edge between those corners: the pocket's
        // edges are outside edges, the upright edges in its corners inside ones. Refused once (the chain would
        // have had to turn the corner into an edge that was not picked); it ends at those two corners now, each
        // time against the wall that stands across it. (All round the mouth it turns them: see TurnTests.)
        var pocket = Pocket;
        var chain = BlendCases.Pick(pocket, m => Top(m) && m.X > 8.1 && m.X < 50 && m.Y > 7 && m.Y < 23);
        Assert.Equal(3, chain.Count);
        var mouth = b.Fillet(pocket, chain, 1);
        K.Check(mouth, "pocket mouth, three edges of four");
        Assert.Null(BlendSurveyTests.Fault((BrepShape)pocket, mouth, 1, true), "pocket mouth, three edges of four");
        // Too large for the bulge: the faces beside the edge are used up.
        var large = Assert.Throws<KernelException>(() => b.Fillet(kinked, BlendCases.Pick(kinked, m => Top(m) && Bulge(m)), 9));
        Assert.True(large.Message.Contains("does not fit") || large.Message.Contains("cannot round"), large.Message);
        // A chamfer made the rolled way is refused in a chamfer's words.
        var cut = Assert.Throws<KernelException>(() => b.Chamfer(kinked, BlendCases.Pick(kinked, m => Top(m) && Bulge(m)), 9));
        Assert.True(cut.Message.Contains("chamfer") && !cut.Message.Contains("fillet") && !cut.Message.Contains("cannot round"), cut.Message);
    }
}
