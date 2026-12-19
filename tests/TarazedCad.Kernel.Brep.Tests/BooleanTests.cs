using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The Tarazed kernel's own join, cut and intersect: against formulas, and (every pair of <see cref="BoolCases"/>, all
/// three operations) against OpenCascade.
/// </summary>
public static class BooleanTests
{
    private static Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);
    private static double V(Shape s) => K.Brep.MassProperties(s).Volume;
    // Spheres at this fineness are a third of a percent small as meshes; two of them joined just pass the usual limit.
    private static MassProperties Sound(Shape s, string what)
    {
        // Bodies that only touch along a line are checked one at a time: together, their meshes share that line
        // four ways, which for one body would be a fault.
        var parts = K.Brep.Solids(s);
        if (parts.Count > 1) foreach (var part in parts) { K.Check(part, what, null, 0.015); Assert.Equal(0, K.OpenEdges(K.Brep.Tessellate(part, TessellationOptions.Default)), what + ": open edges in the coarser display mesh"); }
        else { K.Check(s, what, null, 0.015); Assert.Equal(0, K.OpenEdges(K.Brep.Tessellate(s, TessellationOptions.Default)), what + ": open edges in the coarser display mesh"); }
        return K.Brep.MassProperties(s);
    }

    [Test]
    public static void HolesBossesAndBlocks()
    {
        var b = K.Brep;
        var block = b.Box(Frame3d.XY, 40, 30, 10);
        var drill = b.Cylinder(At(20, 15, -5), 5, 20);
        var holed = b.Boolean(BooleanOp.Subtract, block, new[] { drill });
        Sound(holed, "block with a hole");
        Assert.RelNear(12000 - Math.PI * 250, V(holed), 1e-12);
        Assert.Equal(7, b.FaceCount(holed));
        var mesh = b.Tessellate(holed, TessellationOptions.Default);
        Assert.Equal(1, mesh.Faces.Count(f => f.Kind == SurfaceKind.Cylinder));
        Assert.RelNear(Math.PI * 250, V(b.Boolean(BooleanOp.Intersect, block, new[] { drill })), 1e-12);
        Assert.RelNear(12000 + Math.PI * 250, V(b.Boolean(BooleanOp.Union, block, new[] { drill })), 1e-12);

        // A boss standing on the block: its foot circle lies in the block's top face.
        var boss = b.Cylinder(At(20, 15, 10), 6, 8);
        var joined = b.Boolean(BooleanOp.Union, block, new[] { boss });
        Sound(joined, "block with a boss");
        Assert.RelNear(12000 + Math.PI * 36 * 8, V(joined), 1e-12);
        Assert.Equal(1, b.Solids(joined).Count);
        Assert.Equal(8, b.FaceCount(joined));
        // Cutting it off again leaves the block (the boss only touched it).
        Assert.RelNear(12000, V(b.Boolean(BooleanOp.Subtract, block, new[] { boss })), 1e-12);

        // Several tools in one go, then a pocket flush with the top, then a hollow.
        var two = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(At(10, 15, -5), 3, 20), b.Cylinder(At(30, 15, -5), 3, 20) });
        Assert.RelNear(12000 - 2 * Math.PI * 90, V(two), 1e-12);
        var pocket = b.Boolean(BooleanOp.Subtract, two, new[] { b.Box(At(16, 10, 5), 8, 10, 5) });
        Sound(pocket, "pocketed block");
        Assert.RelNear(12000 - 2 * Math.PI * 90 - 400, V(pocket), 1e-12);
        var hollow = b.Boolean(BooleanOp.Subtract, block, new[] { b.Box(At(10, 10, 3), 10, 10, 4) });
        Sound(hollow, "hollow block");
        Assert.RelNear(12000 - 400, V(hollow), 1e-12);
        Assert.Equal(1, b.Solids(hollow).Count); Assert.Equal(12, b.FaceCount(hollow));

        // Two holes placed diagonally (the flat faces then have two holes each), meshed at every fineness.
        var twice = b.Boolean(BooleanOp.Subtract, b.Box(At(-40, -20, 0), 80, 40, 20), new[] { b.Cylinder(At(-20, -8, -5), 4, 30), b.Cylinder(At(20, 8, -5), 3, 30) });
        Assert.RelNear(64000 - Math.PI * (16 + 9) * 20, V(twice), 1e-12);
        foreach (var fineness in new[] { TessellationOptions.Coarse, TessellationOptions.Default, TessellationOptions.Fine })
            Assert.Equal(0, K.OpenEdges(b.Tessellate(twice, fineness)), "open edges in the mesh of the twice-drilled plate");

        // Corner in corner; apart (joined they stay two solids, in common they have nothing).
        var corner = b.Box(At(20, 15, 5), 40, 30, 10);
        Assert.RelNear(12000 + 12000 - 1500, V(b.Boolean(BooleanOp.Union, block, new[] { corner })), 1e-12);
        Assert.RelNear(1500, V(b.Boolean(BooleanOp.Intersect, block, new[] { corner })), 1e-12);
        var far = b.Box(At(60, 0, 0), 10, 10, 10);
        Assert.Equal(2, b.Solids(b.Boolean(BooleanOp.Union, block, new[] { far })).Count);
        Assert.Throws<KernelException>(() => b.Boolean(BooleanOp.Intersect, block, new[] { far }));
    }

    [Test]
    public static void RoundAgainstRound()
    {
        var b = K.Brep;
        var post = b.Cylinder(Frame3d.XY, 10, 20);
        // A bore along the axis: the two cylinders never meet, only the end faces are cut.
        var tube = b.Boolean(BooleanOp.Subtract, post, new[] { b.Cylinder(At(0, 0, -5), 4, 30) });
        Sound(tube, "tube");
        Assert.RelNear(Math.PI * (100 - 16) * 20, V(tube), 1e-12);
        // A countersink: cone and cylinder on one axis meet in a circle.
        var sunk = b.Boolean(BooleanOp.Subtract, tube, new[] { b.Cone(At(0, 0, 14), 2, 8, 6) });
        Sound(sunk, "countersunk tube");
        // The cone is 4 wide where it leaves the bore (2 mm up) and 8 at the top: a frustum less the bore inside it.
        Assert.RelNear(Math.PI * (100 - 16) * 20 - (Math.PI * 4 / 3 * (16 + 32 + 64) - Math.PI * 16 * 4), V(sunk), 1e-12);

        // A hole drilled across the post: the edge of the hole is a curve of the fourth degree, kept as a spline.
        var across = b.Transform(b.Cylinder(At(0, 0, -15), 4, 30), Mat4d.Translate(0, 0, 10) * Mat4d.Rotate(Vec3d.UnitX, Math.PI / 2));
        var drilled = b.Boolean(BooleanOp.Subtract, post, new[] { across });
        Sound(drilled, "cross-drilled post");
        // What two crossed cylinders (radii 10 and 4) have in common: ∫ 4·√(100 − x²)·√(16 − x²) dx over −4 … 4.
        const double common = 984.779688131582;
        // (The spline is fitted to 1e-8 of the bodies' size, which shows in the eighth digit of the volume.)
        Assert.RelNear(Math.PI * 2000 - common, V(drilled), 1e-8);
        Assert.RelNear(common, V(b.Boolean(BooleanOp.Intersect, post, new[] { across })), 1e-8);
        Assert.Equal(2, b.Tessellate(drilled, TessellationOptions.Default).Edges.Count(e => e.Kind == CurveKind.BSpline), "two openings of the hole");
        // The result is a body like any other: saved, loaded, and drilled again along the axis.
        var again = b.Deserialize(b.Serialize(drilled));
        Assert.Equal(drilled.CacheKey, again.CacheKey);
        var both = b.Boolean(BooleanOp.Subtract, again, new[] { b.Cylinder(At(0, 0, -5), 2, 30) });
        Sound(both, "post drilled twice");
        // The second hole (radius 2) lies inside the first (radius 4) for the 8 mm it crosses it.
        Assert.RelNear(Math.PI * 2000 - common - Math.PI * 4 * 20 + CrossedCommon(4, 2), V(both), 1e-8);

        // Two balls: the lens they share is two caps.
        var one = b.Sphere(Vec3d.Zero, 10); var other = b.Sphere(new Vec3d(12, 0, 0), 7);
        double h1 = 10 - (144 + 100 - 49) / 24.0, h2 = 7 - (144 + 49 - 100) / 24.0;
        double lens = Math.PI * h1 * h1 * (30 - h1) / 3 + Math.PI * h2 * h2 * (21 - h2) / 3;
        Assert.RelNear(lens, V(b.Boolean(BooleanOp.Intersect, one, new[] { other })), 1e-11);
        var pair = b.Boolean(BooleanOp.Union, one, new[] { other });
        Sound(pair, "two balls");
        Assert.RelNear(4.0 / 3 * Math.PI * (1000 + 343) - lens, V(pair), 1e-11);
    }

    /// <summary>The volume two cylinders with crossing axes at right angles have in common (radii big ≥ small), by Simpson's rule.</summary>
    private static double CrossedCommon(double big, double small)
    {
        int n = 200000; double sum = 0;
        for (int i = 0; i <= n; i++)
        {
            // x = small·sin θ turns the square root at the ends into a smooth function.
            double th = -Math.PI / 2 + Math.PI * i / n, x = small * Math.Sin(th);
            double f = 4 * Math.Sqrt(big * big - x * x) * small * Math.Cos(th) * small * Math.Cos(th);
            sum += f * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
        }
        return sum * Math.PI / n / 3;
    }

    /// <summary>How many faces some of the joined bodies must have: faces on one surface with an edge between them are made one.</summary>
    private static readonly Dictionary<string, int> Tidy = new()
    {
        ["blocks side by side, Union"] = 6, ["small block against a side, Union"] = 10, ["blocks overlapping, sides flush, Union"] = 6,
        ["block in a corner of a block, Union"] = 6, ["block in a corner, standing proud, Union"] = 9, ["block standing on an end, sides flush, Union"] = 8,
        ["step, Union"] = 8, ["the same block twice, Union"] = 6, ["half of a block, Union"] = 6, ["two slabs of a block, Union"] = 6,
        ["post on a post of the same size, Union"] = 3, ["the same post twice, Union"] = 3, ["posts of one size overlapping, Union"] = 3,
        ["pin filling a hole, Union"] = 6, ["two halves of a post, Union"] = 3, ["two halves of a ball, Union"] = 1, ["cone and its own lower part, Union"] = 3,
        ["notch from a top edge, Subtract"] = 10, ["slot across the top, end to end, Subtract"] = 10,
    };

    /// <summary>
    /// Bodies that touch: corners on corners, corners on edges, edges along edges. Every one is done here (none
    /// handed on), comes out a proper solid with the volume the arithmetic gives, and OpenCascade accepts the result.
    /// </summary>
    [Test]
    public static void BodiesThatTouch()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out string? _);
        using var closing = occ;
        var wrong = new List<string>();
        foreach (var (name, x, y, join, cut, both) in BoolCases.Touching())
            foreach (var (op, want) in new[] { (BooleanOp.Union, join), (BooleanOp.Subtract, cut), (BooleanOp.Intersect, both) })
            {
                string tag = $"{name}, {op}";
                try
                {
                    Shape r;
                    try { r = b.Boolean(op, x, new[] { y }); }
                    catch (KernelException e) when (want == 0 && e.Message.Contains("got nothing")) { continue; }
                    Assert.True(want > 0, tag + ": a body where nothing should be left");
                    Sound(r, tag);
                    Assert.RelNear(want, V(r), 1e-10, tag + ": volume");
                    if (Tidy.TryGetValue(tag, out int faces)) Assert.Equal(faces, b.FaceCount(r), tag + ": faces (neighbours on one surface are merged)");
                    // The other way round, where the result is the same body.
                    if (op != BooleanOp.Subtract) Assert.RelNear(want, V(b.Boolean(op, y, new[] { x })), 1e-10, tag + ": volume, bodies swapped");
                    if (occ == null) continue;
                    var handed = occ.Deserialize(b.ToOpenCascade(r));
                    Assert.True(occ.IsValid(handed, out var problem), $"{tag}: OpenCascade's checker on the result: {problem}");
                    Assert.RelNear(want, occ.MassProperties(handed).Volume, 1e-6, tag + ": volume of the result in OpenCascade");
                }
                catch (Exception e) { wrong.Add($"{tag}: {e.Message.Split('\n')[0]}"); }
            }
        Assert.True(wrong.Count == 0, wrong.Count + " wrong:\n  " + string.Join("\n  ", wrong));
    }

    /// <summary>
    /// Three parts that touch along one line and nowhere else: three blocks 10 × 3 × 5 with an upright edge each
    /// on the Z axis, a third of a turn apart. Six faces meet in that line; each block keeps an edge of its own
    /// there, and the three stay three solids (450 mm³). The same whether they are joined one after another (the
    /// third then meets a line that already carries two edges) or the second and third go in as one tool. Under a
    /// plate that joins their tops they are one solid, thinned to nothing along the line (1250 mm³), with three
    /// edges in that one place. (Declined before: "more than two faces are left meeting in one edge" for six, and
    /// "an edge of one runs along an edge of the other without their ends meeting" for the third after two.)
    /// </summary>
    [Test]
    public static void PartsThatTouchAlongOneLineEachKeepAnEdgeThere()
    {
        var b = K.Brep;
        var first = b.Box(Frame3d.XY, 10, 3, 5);
        var second = b.Transform(first, Mat4d.Rotate(Vec3d.UnitZ, MathX.TwoPi / 3));
        var third = b.Transform(first, Mat4d.Rotate(Vec3d.UnitZ, 2 * MathX.TwoPi / 3));
        int OnTheAxis(Shape s) => ((BrepShape)s).Edges().Count(e => e.Curve is Line3 && Math.Abs(e.At(e.T0).X) + Math.Abs(e.At(e.T0).Y) + Math.Abs(e.At(e.T1).X) + Math.Abs(e.At(e.T1).Y) < 1e-9);
        foreach (var (how, joined) in new[]
        {
            ("one after another", b.Boolean(BooleanOp.Union, first, new[] { second, third })),
            ("two as one tool", b.Boolean(BooleanOp.Union, first, new[] { b.Compound(new[] { second, third }) })),
        })
        {
            Sound(joined, "three blocks on a line, " + how);
            Assert.Equal(3, b.Solids(joined).Count, how + ": three solids still");
            Assert.RelNear(450, V(joined), 1e-12, how + ": volume");
            Assert.Equal(18, b.FaceCount(joined), how + ": faces");
            Assert.Equal(3, OnTheAxis(joined), how + ": an edge on the line for each");
        }
        var plate = b.Box(At(-10, -10, 5), 20, 20, 2);
        OcctKernel.TryCreate(out var occ, out string? _);
        using var closing = occ;
        foreach (var (how, under) in new[]
        {
            ("one after another", b.Boolean(BooleanOp.Union, plate, new[] { first, second, third })),
            ("all three as one tool", b.Boolean(BooleanOp.Union, plate, new[] { b.Compound(new[] { first, second, third }) })),
        })
        {
            // (Its mesh meets itself along the line, which the check of a mesh would take for a hole.)
            Assert.True(b.IsValid(under, out var problem), $"under a plate, {how}: {problem}");
            Assert.Equal(1, b.Solids(under).Count, $"under a plate, {how}: one solid");
            Assert.RelNear(800 + 450, V(under), 1e-12, $"under a plate, {how}: volume");
            Assert.Equal(3, OnTheAxis(under), $"under a plate, {how}: three edges in the one place");
            if (occ == null) continue;
            var handed = occ.Deserialize(b.ToOpenCascade(under));
            Assert.True(occ.IsValid(handed, out problem), $"under a plate, {how}: OpenCascade's checker: {problem}");
            Assert.RelNear(1250, occ.MassProperties(handed).Volume, 1e-9, $"under a plate, {how}: volume in OpenCascade");
        }
    }

    /// <summary>
    /// A tool of several solids that touch along a round wall: a plug of radius 5 and the block 20 × 20 × 10 it
    /// was cut out of, handed over as one tool. Taken as one body that is a block with a wall inside it, two
    /// round faces back to back, and it was declined. It goes in solid by solid: joined to a slab 40 × 40 × 4
    /// that it stands 6 above, the slab and a block (8800 mm³); cut out of the slab, the slab less the block's
    /// footprint (4800); and what the slab has in common with it is that footprint 4 high (1600), the plug and
    /// its block made one first.
    /// </summary>
    [Test]
    public static void AToolOfSolidsThatTouchGoesInSolidBySolid()
    {
        var b = K.Brep;
        var slab = b.Box(At(-20, -20, 0), 40, 40, 4);
        var plug = b.Cylinder(Frame3d.XY, 5, 10);
        var around = b.Boolean(BooleanOp.Subtract, b.Box(At(-10, -10, 0), 20, 20, 10), new[] { plug });
        var tool = b.Compound(new[] { plug, around });
        Assert.Equal(2, b.Solids(tool).Count, "the tool: two solids");
        foreach (var (op, want, faces) in new[] { (BooleanOp.Union, 8800.0, 11), (BooleanOp.Subtract, 4800.0, 10), (BooleanOp.Intersect, 1600.0, 6) })
        {
            var made = b.Boolean(op, slab, new[] { tool });
            Sound(made, $"{op} with the plug and its block");
            Assert.RelNear(want, V(made), 1e-12, $"{op}: volume");
            Assert.Equal(faces, b.FaceCount(made), $"{op}: faces (no wall left inside)");
        }
    }

    /// <summary>
    /// Round faces that only touch, or cross only in part. The three results of each pair must add up (what the two
    /// have together and what they share is what the two have apiece; the first less the second is the first less
    /// what they share), which is exact and so a sharper test than OpenCascade's own volumes of such bodies; each is
    /// a proper solid, and OpenCascade accepts it and agrees roughly.
    /// </summary>
    [Test]
    public static void RoundFacesThatTouchOrPartlyCross()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out string? _);
        using var closing = occ;
        var wrong = new List<string>();
        foreach (var (name, x, y, knife) in BoolCases.Round())
        {
            try
            {
                var volume = new Dictionary<BooleanOp, double>();
                foreach (var op in new[] { BooleanOp.Union, BooleanOp.Subtract, BooleanOp.Intersect })
                {
                    string tag = $"{name}, {op}";
                    Shape r;
                    try { r = b.Boolean(op, x, new[] { y }); }
                    catch (KernelException e) when (e.Message.Contains("got nothing")) { volume[op] = 0; continue; }
                    // A part thinned to nothing along a line has its mesh meet itself there, which the check of
                    // the mesh would take for a hole; the body and its volume are checked all the same.
                    if (knife && op == BooleanOp.Subtract) Assert.True(b.IsValid(r, out var problem), $"{tag}: {problem}");
                    else Sound(r, tag);
                    volume[op] = V(r);
                    if (occ == null) continue;
                    var handed = occ.Deserialize(b.ToOpenCascade(r));
                    Assert.True(occ.IsValid(handed, out var complaint), $"{tag}: OpenCascade's checker on the result: {complaint}");
                    // (OpenCascade measures a body with spline edges to a few parts in a thousand.)
                    Assert.RelNear(volume[op], occ.MassProperties(handed).Volume, 5e-3, tag + ": volume of the result in OpenCascade");
                }
                Assert.RelNear(V(x) + V(y), volume[BooleanOp.Union] + volume[BooleanOp.Intersect], 2e-8, name + $": together and shared add up to the two ({V(x) + V(y):R} against {volume[BooleanOp.Union] + volume[BooleanOp.Intersect]:R})");
                Assert.RelNear(V(x) - volume[BooleanOp.Intersect], volume[BooleanOp.Subtract], 2e-8, name + $": the first less the second ({V(x) - volume[BooleanOp.Intersect]:R} against {volume[BooleanOp.Subtract]:R})");
            }
            catch (Exception e) { wrong.Add($"{name}: {e.Message.Split('\n')[0]}"); }
        }
        Assert.True(wrong.Count == 0, wrong.Count + " wrong:\n  " + string.Join("\n  ", wrong));

        // Two pipes of radius 10 crossing square share the body Archimedes measured: 16 r³ / 3.
        Frame3d At(double px, double py, double pz) => new(new Vec3d(px, py, pz), Vec3d.UnitX, Vec3d.UnitY);
        var shaft = b.Cylinder(At(0, 0, -20), 10, 40);
        var across = b.Cylinder(new Frame3d(new Vec3d(-20, 0, 0), Vec3d.UnitY, Vec3d.UnitZ), 10, 40);
        Assert.RelNear(16000.0 / 3, V(b.Boolean(BooleanOp.Intersect, shaft, new[] { across })), 1e-12, "what two crossed pipes share");
        Assert.RelNear(2 * Math.PI * 4000 - 16000.0 / 3, V(b.Boolean(BooleanOp.Union, shaft, new[] { across })), 1e-12, "two crossed pipes together");
        // A post lying on a block leaves both as they were, as two bodies; the block keeps its six faces.
        var lying = b.Boolean(BooleanOp.Union, b.Box(Frame3d.XY, 40, 30, 10), new[] { b.Cylinder(new Frame3d(new Vec3d(5, 15, 15), Vec3d.UnitY, Vec3d.UnitZ), 5, 30) });
        Assert.Equal(2, b.Solids(lying).Count, "a post lying on a block: bodies");
        Assert.Equal(9, b.FaceCount(lying), "a post lying on a block: faces");
    }

    /// <summary>
    /// The validity check knows a skin that touches itself: a plate with a three-cornered hole one corner of which
    /// lies on the plate's edge. Every edge has its two faces, yet that corner sits on an edge that is not divided.
    /// </summary>
    [Test]
    public static void ACornerOnAnUndividedEdgeIsNotValid()
    {
        var b = K.Brep;
        Loop2d Ring(params Vec2d[] p) => new(Enumerable.Range(0, p.Length).Select(i => (Curve2d)new LineSeg2d(p[i], p[(i + 1) % p.Length])).ToList());
        var outline = Ring(new Vec2d(0, 0), new Vec2d(40, 0), new Vec2d(40, 30), new Vec2d(0, 30));
        // A hole well inside is fine.
        var inside = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(outline, new List<Loop2d> { Ring(new Vec2d(20, 5), new Vec2d(10, 20), new Vec2d(30, 20)) })), 0, 10);
        Assert.True(b.IsValid(inside, out var problem), problem);
        // The same hole with its first corner on the bottom edge of the outline.
        var touching = b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(outline, new List<Loop2d> { Ring(new Vec2d(20, 0), new Vec2d(10, 20), new Vec2d(30, 20)) })), 0, 10);
        Assert.False(b.IsValid(touching, out problem), "a hole touching the outline passed as valid");
        Assert.True(problem!.Contains("corner lies on an edge"), problem);
    }

    [Test]
    public static void AgreesWithOpenCascadeOnEveryPair()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var _ = occ;
        var b = K.Brep;
        int done = 0;
        var declined = new List<string>();
        foreach (var (name, x, y) in BoolCases.All())
        {
            var ox = occ.Deserialize(b.ToOpenCascade(x)); var oy = occ.Deserialize(b.ToOpenCascade(y));
            foreach (var op in new[] { BooleanOp.Union, BooleanOp.Subtract, BooleanOp.Intersect })
            {
                string tag = $"{name}, {op}";
                double want;
                try { want = occ.MassProperties(occ.Boolean(op, ox, new[] { oy })).Volume; } catch (KernelException) { want = 0; }
                Shape r;
                try { r = b.Boolean(op, x, new[] { y }); }
                catch (KernelException e)
                {
                    // Nothing left (bodies apart, intersected) is not a body; OpenCascade has nothing there either.
                    if (e.Message.Contains("got nothing")) { Assert.Near(0, want, 1e-9, tag); done++; continue; }
                    // Declining is allowed, for the reasons known not to be covered yet.
                    declined.Add($"{tag} ({e.Message})");
                    continue;
                }
                Sound(r, tag);
                // OpenCascade's volume of bodies with spline edges is loose: for the post drilled at a slant its join
                // is 3e-5 more than its own two bodies less its own intersection. Ours is held to formulas elsewhere.
                Assert.RelNear(want, V(r), 1e-4, tag + ": volume");
                var handed = occ.Deserialize(b.ToOpenCascade(r));
                Assert.True(occ.IsValid(handed, out var problem), $"{tag}: OpenCascade's checker on the result: {problem}");
                Assert.RelNear(V(r), occ.MassProperties(handed).Volume, 1e-4, tag + ": volume of the result in OpenCascade");
                Assert.Equal(b.FaceCount(r), occ.FaceCount(handed), tag + ": faces of the result in OpenCascade");
                done++;
            }
        }
        // Every pair is done here: none is handed on.
        Assert.True(declined.Count == 0, "declined: " + string.Join("; ", declined));
        Assert.True(done >= 153, $"only {done} done");
    }

    [Test]
    public static void TheCombinedKernelCombinesItsOwnShapes()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var k = new HybridKernel(occ);
        var block = k.Box(Frame3d.XY, 40, 30, 10);
        var holed = k.Boolean(BooleanOp.Subtract, block, new[] { k.Cylinder(At(20, 15, -5), 5, 20) });
        Assert.True(((HybridShape)holed).IsNative, "cut by the Tarazed kernel");
        Assert.RelNear(12000 - Math.PI * 250, k.MassProperties(holed).Volume, 1e-12);
        // Still an Tarazed shape, so the design is written to STEP by TarazedCad, and its edges can be rounded.
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-bool-{Guid.NewGuid():N}.step");
        try
        {
            k.ExportStep(path, new[] { new ExportItem("Holed", holed, null, Mat4d.Identity) });
            Assert.True(File.ReadAllText(path).Contains("'TarazedCad STEP export'"));
            var body = k.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).Single();
            Assert.RelNear(12000 - Math.PI * 250, k.MassProperties(body.Shape!).Volume, 1e-9);
        }
        finally { File.Delete(path); }
        var rounded = k.Fillet(holed, new[] { 0 }, 1);
        Assert.True(k.IsValid(rounded, out var problem), problem);
        // Two equal cylinders crossing, which used to go to OpenCascade, stay with the Tarazed kernel.
        var a = k.Cylinder(Frame3d.XY, 5, 20);
        var c = k.Transform(k.Cylinder(At(0, 0, -15), 5, 30), Mat4d.Translate(0, 0, 10) * Mat4d.Rotate(Vec3d.UnitX, Math.PI / 2));
        var cross = k.Boolean(BooleanOp.Union, a, new[] { c });
        Assert.True(((HybridShape)cross).IsNative);
        Assert.RelNear(Math.PI * 25 * 50 - 16 * 125.0 / 3, k.MassProperties(cross).Volume, 1e-12);
        // A turned curve's surface cut at a slant, which went to OpenCascade until v106, stays with the Tarazed kernel
        // too (the cut is followed step by step), and holds what OpenCascade's own cut of the same two bodies holds.
        var curve = SplineSeg2d.Interpolate(new[] { new Vec2d(3, 0), new Vec2d(7, 3), new Vec2d(5, 8), new Vec2d(2, 10) });
        var vaseProfile = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new LineSeg2d(new Vec2d(0, 0), new Vec2d(3, 0)), curve, new LineSeg2d(new Vec2d(2, 10), new Vec2d(0, 10)), new LineSeg2d(new Vec2d(0, 10), new Vec2d(0, 0)))));
        var vase = k.Revolve(vaseProfile, new Axis3d(Vec3d.Zero, Vec3d.UnitY), MathX.TwoPi);
        var slanted = k.Transform(k.Box(At(-15, 5, -15), 30, 20, 30), Mat4d.Rotate(Vec3d.UnitX, 0.3));
        var cutOff = k.Boolean(BooleanOp.Subtract, vase, new[] { slanted });
        Assert.True(((HybridShape)cutOff).IsNative, "a vase cut at a slant is the Tarazed kernel's own");
        Assert.True(k.IsValid(cutOff, out problem), problem);
        Assert.True(k.MassProperties(cutOff).Volume < k.MassProperties(vase).Volume);
        var own = K.Brep;
        var theirs = occ.Boolean(BooleanOp.Subtract, occ.Deserialize(own.ToOpenCascade(own.Revolve(vaseProfile, new Axis3d(Vec3d.Zero, Vec3d.UnitY), MathX.TwoPi))),
            new[] { occ.Deserialize(own.ToOpenCascade(own.Transform(own.Box(At(-15, 5, -15), 30, 20, 30), Mat4d.Rotate(Vec3d.UnitX, 0.3)))) });
        Assert.RelNear(occ.MassProperties(theirs).Volume, k.MassProperties(cutOff).Volume, 1e-6, "the vase cut at a slant: volume against OpenCascade's own");
    }

    /// <summary>
    /// A curved face's share of a body's volume, centroid and inertia is measured once, about a point of the face's
    /// own, kept, and moved to the middle of whatever body the face is then in. A cylinder that stands at a slant,
    /// away from the origin, is measured whole; its top quarter is cut off; what is left has the bottom of the
    /// cylinder as it was (kept) and a side that ends lower (measured afresh), about a middle that has moved, and
    /// has to be the shorter cylinder to the last figure: volume, area, centroid and all of the inertia.
    /// </summary>
    [Test]
    public static void WhatIsLeftOfAMeasuredBodyIsMeasuredFromWhatWasKept()
    {
        var b = K.Brep;
        Vec3d o = new(30, -20, 50), x = new Vec3d(2, 1, 2) / 3, y = new Vec3d(1, 2, -2) / 3, z = Vec3d.Cross(x, y);
        double r = 3;
        void Holds(Shape shape, double h, string what)
        {
            var m = b.MassProperties(shape);
            double v = Math.PI * r * r * h;
            Assert.RelNear(v, m.Volume, 1e-11, what + ": volume");
            Assert.RelNear(2 * Math.PI * r * h + 2 * Math.PI * r * r, m.SurfaceArea, 1e-11, what + ": area");
            Assert.True(Vec3d.Distance(o + z * (h / 2), m.Centroid) < 1e-10, $"{what}: centroid off by {Vec3d.Distance(o + z * (h / 2), m.Centroid):G3}");
            // About its middle: half the mass times the radius squared about its axis, and a twelfth of the mass
            // times (three radii squared and the height squared) about any line across it.
            double about = 0.5 * v * r * r, across = v * (3 * r * r + h * h) / 12;
            double[] axis = { z.X, z.Y, z.Z };
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                {
                    double want = across * ((i == j ? 1 : 0) - axis[i] * axis[j]) + about * axis[i] * axis[j];
                    Assert.True(Math.Abs(want - m.InertiaAboutCentroid[3 * i + j]) < 1e-10 * v * h * h, $"{what}: inertia [{i},{j}] {m.InertiaAboutCentroid[3 * i + j]} for {want}");
                }
        }
        var whole = b.Cylinder(new Frame3d(o, x, y), r, 40);
        Holds(whole, 40, "the whole cylinder");
        var top = b.Box(new Frame3d(o + z * 30 - x * 10 - y * 10, x, y), 20, 20, 20);
        var left = b.Boolean(BooleanOp.Subtract, whole, new[] { top });
        K.Check(left, "the cylinder with its top cut off");
        Holds(left, 30, "the cylinder with its top cut off");
        // And cut again, lower down, from what was left: every face of it has been measured in a body before.
        var lower = b.Box(new Frame3d(o + z * 12 - x * 10 - y * 10, x, y), 20, 20, 40);
        Holds(b.Boolean(BooleanOp.Subtract, left, new[] { lower }), 12, "the cylinder cut off again");
    }

    /// <summary>
    /// A small flat face that just grazes a large free-form one: a barrel (circles of radius 5, 6 and 5 lofted
    /// smoothly, 20 long) with a block 1 mm square set against its belly, half a micron deep and then a hundredth
    /// of a millimetre deep. What the block's face cuts out of the barrel's is a patch a fraction of a millimetre
    /// across, smaller than a cell of the net of points the barrel's face is searched with; and the block is put
    /// where the patch falls between the points of that net (turned half a cell round the barrel), as well as on
    /// one of them. The patch is found all the same, by the net being made finer wherever the face comes near the
    /// plane: the barrel loses the same sliver either way. (Missed, the body came back as it was, or open.)
    /// </summary>
    [Test]
    public static void ASmallFlatFaceThatGrazesALargeFreeFormOneCutsIt()
    {
        var b = K.Brep;
        PlanarProfile Ring(double z, double r) => new(new Frame3d(new Vec3d(0, 0, z), Vec3d.UnitX, Vec3d.UnitY), new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(new Vec2d(0, 0), r, 0, false) })));
        var barrel = b.Loft(new[] { Ring(0, 5), Ring(10, 6), Ring(20, 5) }, new LoftOptions());
        double whole = b.MassProperties(barrel).Volume;
        foreach (var (off, faces) in new[] { (5.9995, 4), (5.99, 6) })
        {
            double? first = null;
            foreach (double turn in new[] { 0.0, 0.065 })
            {
                string what = $"a block {6 - off:G2} deep into the barrel, turned {turn}";
                Vec3d n = new(Math.Cos(turn), Math.Sin(turn), 0), t = new(-Math.Sin(turn), Math.Cos(turn), 0);
                var block = b.Box(new Frame3d(n * off - t * 0.5 + Vec3d.UnitZ * 9.5, t, Vec3d.UnitZ), 1, 1, 2);
                var cut = b.Boolean(BooleanOp.Subtract, barrel, new[] { block });
                K.Check(cut, what);
                Assert.Equal(faces, b.FaceCount(cut), what + ": faces");
                double less = whole - b.MassProperties(cut).Volume;
                Assert.True(less > 1e-6 && less < 0.01, $"{what}: lost {less:G4}");
                first ??= less;
                Assert.RelNear(first.Value, less, 1e-5, what + ": as much as where it lies on a point of the net");
            }
        }
    }

    /// <summary>
    /// Thin things against a thick shaft. Where a cylinder's side meets another round surface the meeting is
    /// found by looking along the cylinder's straight lines, 720 of them all round; on a shaft of 100 mm those
    /// are 0.44 mm apart, and a pin of 0.4 mm or less straight through the shaft stood between two of them as
    /// often as not. The shaft's side was then taken not to meet the pin's at all: the hole was not made and the
    /// body came back whole, with nothing said. (With the pin given first it came out right: its own lines all
    /// pass through the shaft.) As many lines are now looked at as the other surface is thin (Booleans.Looks).
    /// Pins of 0.4, 0.2 and 0.1 mm through the axis, turned a quarter and a third of a degree off the first
    /// line: the shaft less the pin against the worked-out volume. A pin half out of the shaft's side, a small
    /// ball on its side and in it, a pin through a tapered shaft and a ball on one: the cut and the common part
    /// add up, the common part is there, and is the same whichever body is given first.
    /// </summary>
    [Test]
    public static void ThinThingsAgainstAThickShaftAreNotSteppedOver()
    {
        var b = K.Brep;
        double R = 50, h = 20;
        var shaft = b.Cylinder(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY), R, h);
        var taper = b.Cone(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY), 50, 40, h);
        // What a round pin of radius rho straight through the axis takes out of the shaft: over the pin's circle,
        // the shaft's width there.
        double Taken(double rho)
        {
            int n = 200000; double sum = 0;
            for (int i = 0; i < n; i++) { double y = -rho + 2 * rho * (i + 0.5) / n; sum += 2 * Math.Sqrt(R * R - y * y) * 2 * Math.Sqrt(rho * rho - y * y); }
            return sum * 2 * rho / n;
        }
        foreach (double degrees in new[] { 0.25, 0.37 })
        {
            double a = degrees * Math.PI / 180;
            Vec3d along = new(Math.Cos(a), Math.Sin(a), 0), side = new(-Math.Sin(a), Math.Cos(a), 0);
            foreach (double rho in new[] { 0.2, 0.1, 0.05 })
            {
                var pin = b.Cylinder(new Frame3d(new Vec3d(0, 0, h / 2) - along * 80, Vec3d.UnitZ, Vec3d.Cross(along, Vec3d.UnitZ)), rho, 160);
                string what = $"a pin of radius {rho} through the shaft, {degrees} degrees round";
                var less = b.Boolean(BooleanOp.Subtract, shaft, new[] { pin });
                Assert.Equal(4, ((BrepShape)less).Faces.Count(), what + ": faces");
                Assert.Near(V(shaft) - Taken(rho), V(less), 1e-5 * Taken(rho) + 1e-10 * V(shaft), what + ": the shaft less the pin");
            }
            foreach (var (what, big, thin) in new (string, Shape, Shape)[]
            {
                ("a pin half out of the shaft's side", shaft, b.Cylinder(new Frame3d(along * 49.95 + new Vec3d(0, 0, h / 2) - side * 30, Vec3d.UnitZ, Vec3d.Cross(side, Vec3d.UnitZ)), 0.1, 60)),
                ("a small ball on the shaft's side", shaft, b.Sphere(along * 50 + new Vec3d(0, 0, h / 2), 0.1)),
                ("a small ball mostly in the shaft's side", shaft, b.Sphere(along * 49.95 + new Vec3d(0, 0, h / 2), 0.1)),
                ("a pin through a tapered shaft", taper, b.Cylinder(new Frame3d(new Vec3d(0, 0, h / 2) - along * 80, Vec3d.UnitZ, Vec3d.Cross(along, Vec3d.UnitZ)), 0.1, 160)),
                ("a small ball on a tapered shaft", taper, b.Sphere(along * 45 + new Vec3d(0, 0, h / 2), 0.1)),
            })
            {
                string name = $"{what}, {degrees} degrees round";
                double less = V(b.Boolean(BooleanOp.Subtract, big, new[] { thin })), common = V(b.Boolean(BooleanOp.Intersect, big, new[] { thin })), other = V(b.Boolean(BooleanOp.Intersect, thin, new[] { big }));
                Assert.True(common > 1e-4, name + ": there is a common part");
                Assert.RelNear(V(big), less + common, 1e-9, name + ": the cut and the common part add up");
                Assert.RelNear(other, common, 1e-6, name + ": the same common part whichever is first");
            }
        }
    }

    /// <summary>
    /// A ball a few thousandths of a millimetre larger than the bore it sits in, half way along a post a hundred
    /// long. Ball and post have one axis, so their sides meet in two circles, and the heights of those are where
    /// the post's outline passes through the ball's surface: looked for at 256 steps along the post. The two here
    /// are a third of a millimetre apart and the steps more, so with the ball between two steps the outline
    /// dipped through and came back unseen; the search for a place where it only touches then came to rest on
    /// one of the two crossings and gave one circle, and the body did not close. Both are found now. The common
    /// part against its formula: the ball less the band of it outside the bore.
    /// </summary>
    [Test]
    public static void ABallAHairLargerThanItsBore()
    {
        var b = K.Brep;
        double R = 5;
        var post = b.Cylinder(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY), R, 100);
        foreach (double over in new[] { 0.05, 0.003, 0.001, 0.0002 })
            foreach (double at in new[] { 50.0, 50.1, 37.3 })
            {
                double r = R + over, want = 4.0 / 3 * Math.PI * (r * r * r - Math.Pow(r * r - R * R, 1.5));
                var ball = b.Sphere(new Vec3d(0, 0, at), r);
                string what = $"a ball {over} over, at {at}";
                double common = V(b.Boolean(BooleanOp.Intersect, post, new[] { ball })), less = V(b.Boolean(BooleanOp.Subtract, post, new[] { ball }));
                Assert.RelNear(want, common, 1e-9, what + ": the common part");
                Assert.RelNear(V(post), less + common, 1e-9, what + ": the cut and the common part add up");
            }
    }

    /// <summary>
    /// Thin pins standing in the side of a thick shaft, half in and half out, their axes along the shaft's. Shaft
    /// and pin meet in two straight lines, by formula; what failed until v121 was the shaft's rim. A rim of 100 mm
    /// is walked in 256 steps of 1.2 mm when it is asked where it passes through the pin's side, and a pin of
    /// 0.6 mm or less crosses it twice between two steps unless a step happens to land in it: the shaft's end face
    /// was then not cut and the body did not close. (Booleans.Dipped looks between the steps now.) The second
    /// thing: a pin wholly within the shaft's length cuts a slot in the shaft's side, and where that slot lay
    /// within a tenth of a millimetre of the line the side is sewn up along, the point that was to say which
    /// piece of the face the slot is a hole of fell on the far side of that line (PlaneSplit.Owner).
    /// The common part is the lens the two circles have in common times the length; cut, common part (both ways
    /// round) and join against that.
    /// </summary>
    [Test]
    public static void ThinPinsStandingInAShaftsSide()
    {
        var b = K.Brep;
        double R = 50, h = 20;
        var shaft = b.Cylinder(At(0, 0, 0), R, h);
        // The area two circles of radii R and r have in common, their middles d apart.
        static double Lens(double R, double r, double d)
        {
            double a = Math.Acos((d * d + r * r - R * R) / (2 * d * r)), c = Math.Acos((d * d + R * R - r * r) / (2 * d * R));
            return r * r * a + R * R * c - 0.5 * Math.Sqrt((-d + r + R) * (d + r - R) * (d - r + R) * (d + r + R));
        }
        foreach (double rho in new[] { 0.3, 0.1, 0.05 })
            foreach (double degrees in new[] { 0.25, 0.37, 10.0 })
                foreach (double d in new[] { 50.0, 49.97 })
                    foreach (bool through in new[] { true, false })
                    {
                        double a = degrees * Math.PI / 180;
                        var foot = new Vec3d(d * Math.Cos(a), d * Math.Sin(a), through ? -5 : 5);
                        var pin = b.Cylinder(new Frame3d(foot, Vec3d.UnitX, Vec3d.UnitY), rho, through ? h + 10 : 10);
                        double common = Lens(R, rho, d) * (through ? h : 10);
                        string what = $"a pin of radius {rho}, {degrees} degrees round, {d} out, {(through ? "through both ends" : "within the length")}";
                        Assert.Near(V(shaft) - common, V(b.Boolean(BooleanOp.Subtract, shaft, new[] { pin })), 1e-7 * common + 1e-10 * V(shaft), what + ": the shaft less the pin");
                        Assert.Near(common, V(b.Boolean(BooleanOp.Intersect, shaft, new[] { pin })), 1e-7 * common, what + ": the common part");
                        Assert.Near(common, V(b.Boolean(BooleanOp.Intersect, pin, new[] { shaft })), 1e-7 * common, what + ": the common part, pin first");
                        Assert.Near(V(shaft) + V(pin) - common, V(b.Boolean(BooleanOp.Union, shaft, new[] { pin })), 1e-7 * common + 1e-10 * V(shaft), what + ": joined");
                    }
    }

    /// <summary>
    /// Small things in the side and on the rim of a thick shaft that did not come out until v121, each for another
    /// reason. The common part is held against a figure added up outside the kernel (the thing cut into some
    /// millions of thin rods or cells and the part of each inside the shaft added up: good to a part in a
    /// hundred thousand for the ball and the pins, in ten thousand for the rings), and cut and common part must
    /// add up and the common part be the same whichever body is first.
    /// A ring through the shaft's side: the curve in which ring and shaft meet is followed step by step, and was
    /// kept to the tolerance of the two bodies together (by the shaft's size), where the common part, a piece of
    /// the ring a tenth as large, is checked by its own: its edges were found off its faces (March).
    /// A ball on the rim, and a thin pin leaning out through the shaft's end: the rim crossed twice between two
    /// steps, as for the upright pins, but here the body closed without the rim's cut and was wrong, with no
    /// error: the ball's common part a quarter too large.
    /// A pin lying across in the side: its cut, followed by the pin's own lines, kept to the larger tolerance in
    /// the same way (Trace). A thin pin leaning in the side: the piece of the shaft's side inside it is a sliver,
    /// and the point looked for inside it was looked for at its tip only (PlaneSplit.InteriorPoint).
    /// </summary>
    [Test]
    public static void SmallThingsInAShaftsSideAndOnItsRim()
    {
        var b = K.Brep;
        double R = 50, h = 20;
        var shaft = b.Cylinder(At(0, 0, 0), R, h);
        (Vec3d Along, Vec3d Side, Vec3d At) Place(double degrees, double d, double z)
        {
            double a = degrees * Math.PI / 180;
            return (new Vec3d(Math.Cos(a), Math.Sin(a), 0), new Vec3d(-Math.Sin(a), Math.Cos(a), 0), new Vec3d(d * Math.Cos(a), d * Math.Sin(a), z));
        }
        Frame3d On(Vec3d origin, Vec3d axis) { var x = Vec3d.Cross(axis, Math.Abs(axis.Z) < 0.9 ? Vec3d.UnitZ : Vec3d.UnitX).Normalized(); return new Frame3d(origin, x, Vec3d.Cross(axis, x)); }
        var things = new List<(string What, Shape Thing, double Common, double Within)>();
        {
            var (along, side, at) = Place(0.25, 49, 10);
            things.Add(("a ring lying flat, where the shaft's side is sewn up", b.Torus(new Frame3d(at, along, side), 3, 1), 35.4704, 5e-4));
            (along, side, at) = Place(33.3, 50, 10);
            things.Add(("a ring standing in the side", b.Torus(new Frame3d(at, (Vec3d.UnitZ + along).Normalized(), (along - Vec3d.UnitZ).Normalized()), 3, 1), 29.5931, 5e-4));
            (along, side, at) = Place(0.2, 50.4, 10);
            things.Add(("a ring of thin wire standing in the side", b.Torus(new Frame3d(at, (Vec3d.UnitZ + along).Normalized(), (along - Vec3d.UnitZ).Normalized()), 3, 0.1), 0.270878, 5e-4));
            (along, side, at) = Place(200.1, 49.3, 10);
            var x = (along * 0.6 + side * 0.3 + Vec3d.UnitZ * 0.74).Normalized();
            things.Add(("a ring askew in the side", b.Torus(new Frame3d(at, x, Vec3d.Cross(new Vec3d(0.31, -0.52, 0.8), along * 0.6 + side * 0.3 + Vec3d.UnitZ * 0.74).Normalized()), 3, 1), 36.2156, 5e-4));
            (along, side, at) = Place(263.65, 50.13, 0.08);
            things.Add(("a small ball on the rim", b.Sphere(at, 0.25), 0.0074629, 1e-4));
            (along, side, at) = Place(40.33, 49.95, 0);
            var lean = (Vec3d.UnitZ + along * 0.3 + side * 0.2).Normalized();
            things.Add(("a thin pin leaning out through the end", b.Cylinder(On(at - lean * 2, lean), 0.08, 4), 0.0036992, 1e-4));
            (along, side, at) = Place(30.45, 49.11, 4.61);
            things.Add(("a pin lying across in the side", b.Cylinder(On(at - side * 2, side), 1.96, 4), 37.4101, 1e-4));
            (along, side, at) = Place(268.16, 49.966, 5.51);
            lean = (Vec3d.UnitZ + along * 0.12 - side * 0.18).Normalized();
            things.Add(("a thin pin leaning in the side", b.Cylinder(On(at - lean * 2, lean), 0.05, 4), 0.0179816, 1e-4));
        }
        foreach (var (what, thing, want, within) in things)
        {
            double less = V(b.Boolean(BooleanOp.Subtract, shaft, new[] { thing })), common = V(b.Boolean(BooleanOp.Intersect, shaft, new[] { thing })), other = V(b.Boolean(BooleanOp.Intersect, thing, new[] { shaft }));
            Assert.RelNear(want, common, within, what + ": the common part");
            Assert.RelNear(V(shaft), less + common, 1e-9, what + ": the cut and the common part add up");
            Assert.RelNear(common, other, 2e-5, what + ": the same common part whichever is first");
        }
    }

    /// <summary>
    /// A ring of thin wire in a long wall. The wall is the side of an extruded profile, a spline through five
    /// points of a circle of 200 mm, 419 mm long; the ring is 6 mm across, of wire 0.4 mm or 1 mm thick, lying in
    /// the wall, standing in it or tilted, its middle on the wall, 0.4 mm outside or 0.7 mm inside. Where the two
    /// meet is worked out along the wall's straight lines, and up to v121 those were taken 1.6 mm apart whatever
    /// was being cut: wire 0.4 mm thick lay between two of them unseen, the common part "came to nothing", and the
    /// wall less the ring came back as the wall, whole and with no word said. Two more things the same bodies
    /// showed: a ring lying 0.1 mm deep cuts the wall in two ovals, one inside the other, and the hole of the
    /// piece between them, 0.6 mm wide, was given to the wall around it (PlaneSplit.Owner); and a ring standing across
    /// the wall cuts it in two ovals, one above the other, that begin at the same line to the last digit, which
    /// was taken for something that could not be followed.
    /// The ring's whole volume is 2 pi^2 R r^2, so its part in the wall and its part outside must add up to that;
    /// the common part itself is against OpenCascade's.
    /// </summary>
    [Test]
    public static void AThinRingInALongWall()
    {
        var b = K.Brep;
        var on = Enumerable.Range(0, 5).Select(i => { double a = (-60 + 30.0 * i) * Math.PI / 180; return new Vec2d(200 * Math.Cos(a), 200 * Math.Sin(a)); }).ToArray();
        var outline = new Loop2d(new Curve2d[] { new LineSeg2d(new Vec2d(30, -20), on[0]), SplineSeg2d.Interpolate(on), new LineSeg2d(on[^1], new Vec2d(30, 20)), new LineSeg2d(new Vec2d(30, 20), new Vec2d(30, -20)) });
        var wall = (BrepShape)b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(outline)), 0, 20);
        foreach (var (wire, lie, d, degrees, theirs) in new[]
        {
            (0.2, "flat", 200.0, 0.0, 1.178430), (0.2, "flat", 199.3, 3.3, 1.352752), (0.2, "tilted", 200.4, 0.0, 1.082073),
            (0.2, "radial", 200.0, 0.0, 1.095348), (0.5, "radial", 200.4, 0.0, 0.641999), (0.5, "upright", 200.4, 3.3, 6.750278),
        })
        {
            string what = $"wire {2 * wire} mm, {lie}, at {d} and {degrees} degrees";
            double a = degrees * Math.PI / 180;
            Vec3d along = new(Math.Cos(a), Math.Sin(a), 0), side = new(-Math.Sin(a), Math.Cos(a), 0), up = Vec3d.UnitZ;
            var o = along * d + up * 10;
            var frame = lie == "flat" ? new Frame3d(o, along, side) : lie == "radial" ? new Frame3d(o, side, up)
                : lie == "upright" ? new Frame3d(o, (up + along).Normalized(), (along - up).Normalized())
                : new Frame3d(o, (along * 0.6 + side * 0.3 + up * 0.74).Normalized(), Vec3d.Cross(new Vec3d(0.31, -0.52, 0.8), along * 0.6 + side * 0.3 + up * 0.74).Normalized());
            var ring = b.Torus(frame, 3, wire);
            double less = V(b.Boolean(BooleanOp.Subtract, wall, new[] { ring })), common = V(b.Boolean(BooleanOp.Intersect, wall, new[] { ring }));
            double outside = V(b.Boolean(BooleanOp.Subtract, ring, new[] { wall }));
            Assert.RelNear(theirs, common, 1e-5, what + ": the common part");
            Assert.RelNear(V(wall), less + common, 1e-9, what + ": the cut and the common part add up");
            Assert.RelNear(2 * Math.PI * Math.PI * 3 * wire * wire, common + outside, 1e-6, what + ": the ring's two parts add up to the ring");
        }
    }

    /// <summary>
    /// The same narrow piece on a flat face: a ring of 1 mm wire lying on a plate a metre square, a thousandth of
    /// a millimetre short of clear of it. It cuts the top in two circles 0.063 mm apart, and a ten-thousandth of
    /// that face is 0.1 mm: the point that was to say which piece the inner circle is a hole of fell beyond the
    /// outer one. What is cut away is a sliver of the ring's wire all the way round: the segment of the wire's
    /// circle below the top, times the ring's length (Pappus).
    /// </summary>
    [Test]
    public static void ARingBarelyInALargePlate()
    {
        var b = K.Brep;
        var plate = b.Box(At(-500, -500, -10), 1000, 1000, 10);
        foreach (double h in new[] { 0.499, 0.49, 0.4 })
        {
            var ring = b.Torus(At(1.7, -2.3, h), 3, 0.5);
            double want = 2 * Math.PI * 3 * (0.25 * Math.Acos(h / 0.5) - h * Math.Sqrt(0.25 - h * h));
            double less = V(b.Boolean(BooleanOp.Subtract, plate, new[] { ring })), common = V(b.Boolean(BooleanOp.Intersect, plate, new[] { ring }));
            Assert.RelNear(want, common, 1e-6, $"ring {h} above: the common part");
            Assert.RelNear(1e7, less + common, 1e-12, $"ring {h} above: the cut and the common part add up");
        }
    }

    /// <summary>
    /// A ball cut through its pole. A ball's face is a map with the two poles drawn out into its top and bottom
    /// sides, so a cut that runs through a pole has to end there on the map and begin again half a turn on; that
    /// was in place, but only for a curve that passes through the pole exactly, and a fitted curve passes it
    /// within a thousand-millionth of a millimetre. Whether that was near enough turned on the last digits: of
    /// 126 balls on a shaft with a pole in the shaft's surface, 49 could not be combined ("two edges leave a point
    /// of a face in the same direction").
    /// Two more things the same balls showed. A ball of 0.2 mm on a shaft of 10 mm: the curve round it, followed
    /// from one straight line of the shaft to the next, was closed off with its two sides still 0.00003 mm apart,
    /// because a line whose two crossings were closer than that was taken to miss the ball (see
    /// SphereSurface.LineRoots); and, sitting on the line
    /// the shaft's side is sewn up along, it fell between the points the shaft's side is looked at by, the side was
    /// taken to lie clear of it, and the common part came back as the whole ball with no word said.
    /// The common part of a ball and a shaft, against the same worked out by rings about the ball's middle.
    /// </summary>
    [Test]
    public static void ACutThroughABallsPole()
    {
        var b = K.Brep;
        // The ball's part inside an endless shaft of radius R, the ball's middle d from the axis (Simpson's rule
        // over rings about the line through the ball's middle along the shaft).
        static double BallInShaft(double R, double d, double rho)
        {
            double Angle(double s) => s <= R - d ? 2 * Math.PI : s >= R + d || s <= d - R ? 0 : 2 * Math.Acos(Math.Clamp((d * d + s * s - R * R) / (2 * d * s), -1, 1));
            double F(double t) { double s = rho * Math.Sin(t); return s <= 0 ? 0 : 2 * rho * rho * rho * Math.Cos(t) * Math.Cos(t) * Math.Sin(t) * Angle(s); }
            int n = 100000; double h = 0.5 * Math.PI / n, sum = F(0) + F(0.5 * Math.PI);
            for (int i = 1; i < n; i++) sum += F(i * h) * (i % 2 == 1 ? 4 : 2);
            return sum * h / 3;
        }
        foreach (var (R, rho, degrees, towards, spin) in new[]
        {
            // (towards: the way the ball's axis points, by the shaft's own directions there: out, round, up.
            // 0, 0, 1 is a ball as it is made, its middle on the shaft's surface and both poles in it.)
            (50.0, 1.0, 33.3, new Vec3d(0.3, 0.5, 0.6), 77.0), (50.0, 3.0, 0.0, new Vec3d(-0.4, 0.2, -0.7), 0.0), (50.0, 1.0, 180.0, new Vec3d(0, 1, 0), 0.0),
            (5.0, 0.1, 0.0, new Vec3d(0, 0, 1), 0.0), (5.0, 0.1, 33.3, new Vec3d(0, 0, 1), 0.0), (5.0, 0.1, 0.0, new Vec3d(0, 1, 0), 77.0), (5.0, 3.0, 180.0, new Vec3d(0.3, 0.5, 0.6), 0.0),
        })
        {
            string what = $"shaft {R}, ball {rho}, at {degrees} degrees, axis {towards}, spun {spin}";
            var shaft = b.Cylinder(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY), R, 20);
            double a = degrees * Math.PI / 180;
            Vec3d along = new(Math.Cos(a), Math.Sin(a), 0), side = new(-Math.Sin(a), Math.Cos(a), 0);
            var axis = (along * towards.X + side * towards.Y + Vec3d.UnitZ * towards.Z).Normalized();
            // The pole is in the shaft's surface (for a ball as it is made: both are, and the middle between them).
            var pole = along * R + Vec3d.UnitZ * 10 + (towards.Z == 1 ? Vec3d.UnitZ * rho : Vec3d.Zero);
            var centre = pole - axis * rho;
            Shape ball = b.Transform(b.Sphere(centre, rho), Mat4d.RotateAbout(centre, Vec3d.UnitZ, spin * Math.PI / 180));
            var turn = Vec3d.Cross(Vec3d.UnitZ, axis);
            if (turn.Length > 1e-12) ball = b.Transform(ball, Mat4d.RotateAbout(centre, turn.Normalized(), Math.Atan2(turn.Length, axis.Z)));
            double want = BallInShaft(R, Math.Sqrt(centre.X * centre.X + centre.Y * centre.Y), rho);
            double less = V(b.Boolean(BooleanOp.Subtract, shaft, new[] { ball })), common = V(b.Boolean(BooleanOp.Intersect, shaft, new[] { ball }));
            double other = V(b.Boolean(BooleanOp.Intersect, ball, new[] { shaft })), join = V(b.Boolean(BooleanOp.Union, shaft, new[] { ball }));
            Assert.RelNear(want, common, 2e-6, what + ": the common part");
            Assert.RelNear(V(shaft), less + common, 1e-9, what + ": the cut and the common part add up");
            Assert.RelNear(common, other, 2e-5, what + ": the same common part whichever is first");
            Assert.RelNear(V(shaft) + V(ball), join + common, 1e-9, what + ": the join and the common part add up");
        }
    }

    /// <summary>
    /// Where a straight line passes through a ball does not depend on where the line was started. It did:
    /// whether the line passes through or only touches was asked of the difference of two numbers the size of the
    /// square of the way from the line's start to the ball, so a line begun a metre from a ball of 0.1 mm was
    /// taken to miss it wherever its two crossings were less than 0.002 mm apart, and one begun 10 m away, 0.02
    /// mm. (The curve round a small thing in a large one is followed along the large one's straight lines, which
    /// start at its end: see Trace.Closed, and v122's ball of 0.2 mm on a shaft.) A line passing a ten-millionth
    /// of a millimetre inside a ball of radius 0.05 mm has its two crossings 0.0002 mm apart, and is found so from
    /// a tenth of a millimetre away and from ten metres; one that touches has none, from anywhere.
    /// (Cylinders and cones still go by where the line starts: see SphereSurface's Touches for why.)
    /// </summary>
    [Test]
    public static void ALinesCrossingsDoNotDependOnWhereItStarts()
    {
        double r = 0.05, inside = 1e-7;
        var surfaces = new (string What, Surface S)[]
        {
            ("a ball", new SphereSurface(new Vec3d(3, 4, 5), Vec3d.UnitX * r, Vec3d.UnitY * r, Vec3d.UnitZ * r)),
            ("a ball turned and off the round", new SphereSurface(new Vec3d(3, 4, 5), Vec3d.UnitZ * (2 * r), Vec3d.UnitY * r, Vec3d.UnitX * -r)),
        };
        foreach (var (what, surface) in surfaces)
            foreach (double from in new[] { 0.1, 10.0, 1000.0, 10000.0 })
            {
                string where = $"{what}, the line begun {from} mm away";
                var through = surface.LineRoots(new Line3(new Vec3d(3 - from, 4 + r - inside, 5), Vec3d.UnitX));
                Assert.True(through is { Count: 2 }, where + ": two crossings");
                Assert.Near(from, 0.5 * (through![0] + through[1]), 1e-7, where + ": the middle between them");
                Assert.RelNear(2 * Math.Sqrt(r * r - (r - inside) * (r - inside)), through[1] - through[0], 1e-3, where + ": how far apart they are");
                var touching = surface.LineRoots(new Line3(new Vec3d(3 - from, 4 + r, 5), Vec3d.UnitX));
                Assert.True(touching is { Count: 0 }, where + ": none where it only touches");
                var clear = surface.LineRoots(new Line3(new Vec3d(3 - from, 4 + r + inside, 5), Vec3d.UnitX));
                Assert.True(clear is { Count: 0 }, where + ": none where it passes outside");
            }
    }

    /// <summary>
    /// A pin of 1 mm lying across a ball of 100 mm, most of it outside. v122 broke this (and said so: "an edge does
    /// not lie on the face's surface"): it took a line to pass through a ball, not just touch it, only where the two
    /// crossings were more than a millionth of the ball's radius or so apart, and the curve round the pin, followed
    /// along the pin's own straight lines, was closed off with its two sides 0.00014 mm apart. See Surface.Touches.
    /// Cut, common part (both ways round) and join against each other, and the common part against OpenCascade's.
    /// </summary>
    [Test]
    public static void ASmallPinAcrossALargeBall()
    {
        var b = K.Brep;
        var ball = b.Sphere(new Vec3d(0, 0, 10), 50);
        Vec3d along = Vec3d.UnitX, side = Vec3d.UnitY, up = Vec3d.UnitZ, axis = (side + up * 0.2).Normalized();
        var x = Vec3d.Cross(axis, up).Normalized();
        var pin = b.Cylinder(new Frame3d(along * 50 + up * 10 + along * 0.3 - side + up * 0.3, x, Vec3d.Cross(axis, x)), 0.5, 2);
        double less = V(b.Boolean(BooleanOp.Subtract, ball, new[] { pin })), common = V(b.Boolean(BooleanOp.Intersect, ball, new[] { pin }));
        double other = V(b.Boolean(BooleanOp.Intersect, pin, new[] { ball })), join = V(b.Boolean(BooleanOp.Union, ball, new[] { pin }));
        Assert.RelNear(0.2136371, common, 1e-5, "the common part, OpenCascade's on record");
        Assert.RelNear(V(ball), less + common, 1e-9, "the cut and the common part add up");
        Assert.RelNear(common, other, 2e-5, "the same common part whichever is first");
        Assert.RelNear(V(ball) + V(pin), join + common, 1e-9, "the join and the common part add up");
    }

    /// <summary>
    /// Small things sitting on a long wall, half in it: a ball of 0.2 mm and one of 0.04, a pin of 0.2 mm standing
    /// in it, a cone of 0.2 mm pointing out of it. Two walls: the side of an extruded spline 419 mm long, and a
    /// lofted wall through three sections.
    /// On the extruded wall the cut is worked out along the wall's straight lines, 128 to the wall, 3 mm apart:
    /// none of them met a thing that small, which read as "these faces do not meet". The wall less the ball came
    /// back as the wall, and what the wall and the cone have in common as the whole cone, with nothing said; the
    /// pin was refused. On the lofted wall the cut was found (it is followed step by step there) and then lost:
    /// it happened to begin 0.0001 mm from where it crosses the ball's own seam, the piece between the two was
    /// taken to lie along the seam, neither face's cut closed, both were dropped as loose ends, and the common
    /// part came back as the whole ball.
    /// The ball's part in the wall is all but a ball's cap cut off flat (the wall bends 200 mm round, the ball is
    /// 0.1): against that to 0.03%. Pin and cone against OpenCascade's figures, on record.
    /// </summary>
    [Test]
    public static void SmallThingsOnALongWallAndOnALoftedOne()
    {
        var b = K.Brep;
        PlanarProfile Section(double z, double radius, double bulge)
        {
            var on = Enumerable.Range(0, 5).Select(i => { double a = (-60 + 30.0 * i) * Math.PI / 180, r = radius + bulge * Math.Cos(3 * a); return new Vec2d(r * Math.Cos(a), r * Math.Sin(a)); }).ToArray();
            var outline = new Loop2d(new Curve2d[] { new LineSeg2d(new Vec2d(30, -20), on[0]), SplineSeg2d.Interpolate(on), new LineSeg2d(on[^1], new Vec2d(30, 20)), new LineSeg2d(new Vec2d(30, 20), new Vec2d(30, -20)) });
            return new PlanarProfile(new Frame3d(new Vec3d(0, 0, z), Vec3d.UnitX, Vec3d.UnitY), new Region2d(outline));
        }
        var extruded = (BrepShape)b.Extrude(Section(0, 200, 0), 0, 20);
        var lofted = (BrepShape)b.Loft(new[] { Section(0, 200, 0), Section(15, 190, 4), Section(30, 205, -3) }, new LoftOptions { Ruled = false });
        double Cap(double rho, double outside) { double h = rho - outside; return Math.PI * h * h * (3 * rho - h) / 3; }
        foreach (var (name, wall, face, fu, fv) in new[]
        {
            ("the extruded wall", extruded, extruded.Faces.First(f => f.Surface is ExtrusionSurface), 0.37, 0.41),
            ("the lofted wall", lofted, lofted.Faces.First(f => f.Surface is LoftSurface), 0.11, 0.67),
        })
        {
            // A place on the wall, by shares of the face's stretch of its surface, and the way out of the body there.
            var at = face.Loops.SelectMany(l => l.Coedges).SelectMany(c => new[] { c.Pcurve.At(c.Edge.T0), c.Pcurve.At(0.5 * (c.Edge.T0 + c.Edge.T1)), c.Pcurve.At(c.Edge.T1) }).ToList();
            double u = at.Min(x => x.X) + (at.Max(x => x.X) - at.Min(x => x.X)) * fu, v = at.Min(x => x.Y) + (at.Max(x => x.Y) - at.Min(x => x.Y)) * fv;
            face.Surface.Eval(u, v, out var place, out var su, out _);
            var n = face.Surface.Normal(u, v).Normalized() * (face.Sense ? 1 : -1);
            Vec3d t1 = su.Normalized(), t2 = Vec3d.Cross(n, t1);
            Frame3d On(Vec3d origin, Vec3d axis) { axis = axis.Normalized(); var x = Vec3d.Cross(axis, t1).Normalized(); return new Frame3d(origin, x, Vec3d.Cross(axis, x)); }
            foreach (var (what, thing, want, within) in new (string, Shape, double, double)[]
            {
                ("a ball of 0.2 mm", b.Sphere(place + n * 0.03, 0.1), Cap(0.1, 0.03), 3e-4),
                ("a ball of 0.04 mm", b.Sphere(place + n * 0.005, 0.02), Cap(0.02, 0.005), 3e-4),
                ("a pin standing in it", b.Cylinder(On(place - n * 0.5, n + t1 * 0.1), 0.1, 1), name == "the extruded wall" ? 1.57859e-2 : double.NaN, 1e-5),
                ("a cone pointing out of it", b.Cone(On(place - n * 0.3, n + t2 * 0.1), 0.1, 0, 0.6), name == "the extruded wall" ? 5.50915e-3 : double.NaN, 1e-5),
            })
            {
                string label = $"{what} on {name}";
                double less = V(b.Boolean(BooleanOp.Subtract, wall, new[] { thing })), common = V(b.Boolean(BooleanOp.Intersect, wall, new[] { thing })), other = V(b.Boolean(BooleanOp.Intersect, thing, new[] { wall }));
                Assert.True(common > 0.05 * V(thing) && common < 0.95 * V(thing), label + ": part of it is in the wall and part is not");
                if (!double.IsNaN(want)) Assert.RelNear(want, common, within, label + ": the common part");
                Assert.RelNear(V(wall), less + common, 1e-9, label + ": the cut and the common part add up");
                Assert.RelNear(common, other, 1e-5, label + ": the same common part whichever is first");
            }
        }
    }

    /// <summary>
    /// A cone whose tip lies exactly in another body's surface, its side running through that surface (a centre
    /// punch mark begun, a countersink that just breaks through).
    /// On a shaft, at the line the shaft's side is sewn up along: v122 had this right with the shaft named first
    /// and refused it with the cone first, because the cut was then followed along the cone's own straight lines,
    /// every one of which meets the shaft at the tip (Booleans.TipIn). Both ways round now, with cut and join,
    /// against the cone's part inside the shaft integrated outside the kernel. (OpenCascade gives 10.409588 and
    /// 12.484425 for these two.)
    /// On a flat face, the cone leaning into the block: the plane through the tip cuts the same share off every
    /// cross-section of the cone, so the common part is that share of the cone.
    /// And in a ring's surface, where the cut is not made yet: v122 gave "nothing in common" there, with a tenth
    /// of the cone inside the ring. It has to be refused or right.
    /// </summary>
    [Test]
    public static void AConesTipInAnotherBodysSurface()
    {
        var b = K.Brep;
        void Four(string what, Shape body, Shape cone, double want, double within)
        {
            double less = V(b.Boolean(BooleanOp.Subtract, body, new[] { cone })), common = V(b.Boolean(BooleanOp.Intersect, body, new[] { cone }));
            double other = V(b.Boolean(BooleanOp.Intersect, cone, new[] { body })), join = V(b.Boolean(BooleanOp.Union, body, new[] { cone }));
            Assert.RelNear(want, common, within, what + ": the common part");
            Assert.RelNear(V(body), less + common, 1e-9, what + ": the cut and the common part add up");
            Assert.RelNear(common, other, 1e-5, what + ": the same common part whichever is first");
            Assert.RelNear(V(body) + V(cone), join + common, 1e-9, what + ": the join and the common part add up");
        }
        var shaft = b.Cylinder(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY), 50, 20);
        var tip = new Vec3d(50, 0, 10);
        // (A cone is made base first: 6 mm on along its axis, where it comes to its point, is the tip.)
        Four("tip in a shaft's side, the cone lying round the shaft", shaft, b.Cone(new Frame3d(tip - Vec3d.UnitY * 6, Vec3d.UnitX, Vec3d.UnitZ * -1), 2, 0, 6), 10.40902698061897, 1e-6);
        Four("tip in a shaft's side, the cone lying along it", shaft, b.Cone(new Frame3d(tip - Vec3d.UnitZ * 6, Vec3d.UnitY, Vec3d.UnitX * -1), 2, 0, 6), 12.486368480839506, 1e-6);
        var block = b.Box(new Frame3d(new Vec3d(-20, -20, -20), Vec3d.UnitX, Vec3d.UnitY), 40, 40, 40);
        var axis = new Vec3d(0.9, 0.2, -0.2).Normalized();
        var x = Vec3d.Cross(axis, Vec3d.UnitZ).Normalized();
        double k = 3 * Math.Abs(axis.Z) / Math.Sqrt(1 - axis.Z * axis.Z), share = (Math.Acos(k) - k * Math.Sqrt(1 - k * k)) / Math.PI;
        Four("tip in a block's top, the cone leaning in", block, b.Cone(new Frame3d(new Vec3d(3, -4, 20) - axis * 6, x, Vec3d.Cross(axis, x)), 2, 0, 6), share * Math.PI * 4 * 6 / 3, 1e-6);
        // In a ring's surface, the cone lying along the ring's tube: about 2.46 mm3 of it is inside the ring.
        var ring = b.Torus(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY), 40, 10);
        var face = ((BrepShape)ring).Faces.First(f => f.Surface is TorusSurface);
        var at = face.Loops.SelectMany(l => l.Coedges).SelectMany(c => new[] { c.Pcurve.At(c.Edge.T0), c.Pcurve.At(c.Edge.T1) }).ToList();
        double u = at.Min(q => q.X) + (at.Max(q => q.X) - at.Min(q => q.X)) * 0.37, v = at.Min(q => q.Y) + (at.Max(q => q.Y) - at.Min(q => q.Y)) * 0.41;
        face.Surface.Eval(u, v, out var on, out var su, out _);
        var n = face.Surface.Normal(u, v).Normalized() * (face.Sense ? 1 : -1);
        var round = Vec3d.Cross(n, su.Normalized());
        var cx = Vec3d.Cross(round, n).Normalized();
        var lying = b.Cone(new Frame3d(on - round * 6, cx, Vec3d.Cross(round, cx)), 2, 0, 6);
        try
        {
            double common = V(b.Boolean(BooleanOp.Intersect, ring, new[] { lying })), less = V(b.Boolean(BooleanOp.Subtract, ring, new[] { lying }));
            Assert.RelNear(2.46, common, 2e-2, "tip in a ring's surface: the common part, if it is made");
            Assert.RelNear(V(ring), less + common, 1e-9, "tip in a ring's surface: the cut and the common part add up");
        }
        catch (KernelException refused)
        {
            Assert.True(!refused.Message.Contains("got nothing"), "tip in a ring's surface: refused, and not as having nothing in common");
        }
    }
}
