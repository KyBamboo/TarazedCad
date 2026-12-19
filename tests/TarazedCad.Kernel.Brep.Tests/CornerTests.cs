using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Chamfers with two distances, and rounds and chamfers at corners where more than three faces meet: the point of a
/// pyramid, a corner of an eight-sided body, a corner a slanted cut passes through (Blend.cs, Rolling.cs).
/// </summary>
public static class CornerTests
{
    private static bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;
    /// <summary>What is left of a body on the inner side of a plane.</summary>
    private static Shape Cut(IGeometryKernel k, Shape s, Vec3d at, Vec3d outward) => k.Split(s, new Plane3d(at, outward.Normalized())).Negative!;

    /// <summary>A pyramid on the square 20 by 20 at height z0, its point at the given place (above the square, or below it for a negative height). Four faces meet at the point.</summary>
    internal static Shape Pyramid(double ax, double ay, double h, double z0 = 0, IGeometryKernel? kernel = null)
    {
        IGeometryKernel k = kernel ?? K.Brep;
        var apex = new Vec3d(ax, ay, z0 + h);
        var s = k.Box(new Frame3d(new Vec3d(0, 0, Math.Min(z0, z0 + h)), Vec3d.UnitX, Vec3d.UnitY), 20, 20, Math.Abs(h));
        var corners = new[] { new Vec3d(0, 0, z0), new Vec3d(20, 0, z0), new Vec3d(20, 20, z0), new Vec3d(0, 20, z0) };
        var inside = (corners[0] + corners[2] + apex) / 3;
        for (int i = 0; i < 4; i++)
        {
            var n = Vec3d.Cross(corners[(i + 1) % 4] - corners[i], apex - corners[i]);
            s = Cut(k, s, corners[i], Vec3d.Dot(n, inside - corners[i]) > 0 ? -n : n);
        }
        return s;
    }

    /// <summary>An eight-sided body, |x| + |y| + |z| ≤ 10: four faces meet at every one of its six corners.</summary>
    internal static Shape Octa
    {
        get
        {
            var s = K.Brep.Box(new Frame3d(new Vec3d(-10, -10, -10), Vec3d.UnitX, Vec3d.UnitY), 20, 20, 20);
            foreach (int x in new[] { -1, 1 }) foreach (int y in new[] { -1, 1 }) foreach (int z in new[] { -1, 1 }) s = Cut(K.Brep, s, new Vec3d(10 * x, 0, 0), new Vec3d(x, y, z));
            return s;
        }
    }

    /// <summary>
    /// The plate with a spline bulge that meets its long sides at sharp corners (ChainTests.Kinked), with a slanted
    /// cut through one of those corners on top: the top, the flat side, the bulge's curved side and the cut all meet
    /// there, and the curved top edge of the bulge ends at a corner of four faces, one of them curved.
    /// </summary>
    internal static Shape Notched => Cut(K.Brep, ChainTests.Kinked, new Vec3d(40, 0, 10), new Vec3d(0.5, -1.5, -1));

    /// <summary>A block with a four-sided pit in its top that comes to a point: four inside edges meet at the bottom of the pit.</summary>
    internal static Shape Pit => K.Brep.Boolean(BooleanOp.Subtract, K.Brep.Box(new Frame3d(new Vec3d(-5, -5, -5), Vec3d.UnitX, Vec3d.UnitY), 30, 30, 15), new[] { Pyramid(10, 10, -8, 12) });

    /// <summary>A cube with three edges at one corner chamfered: the three-sided facet between the chamfers has corners of four faces.</summary>
    internal static Shape Faceted
    {
        get
        {
            var cube = K.Brep.Box(Frame3d.XY, 10, 10, 10);
            return K.Brep.Chamfer(cube, BlendCases.Pick(cube, m => (Near(m.Z, 10) && (Near(m.Y, 0) || Near(m.X, 0))) || (Near(m.X, 0) && Near(m.Y, 0))), 3);
        }
    }

    private static bool ToPoint(Vec3d m) => Near(m.Z, 7.5);

    /// <summary>
    /// The edges rolled one after another (Rolling.cs), each as what is left of it by then, whatever kind they are:
    /// the kernel itself makes the rounds of straight edges between flat faces with tools and booleans (Blend.cs),
    /// so the two ways of making one body can be held against each other.
    /// </summary>
    private static Shape Rolled(Shape body, List<int> edges, double size, bool flat)
    {
        var shape = (BrepShape)body;
        var all = shape.Edges();
        var shorter = new Dictionary<Edge, Edge>(ReferenceEqualityComparer.Instance);
        Edge Now(Edge e) { while (shorter.TryGetValue(e, out var next)) e = next; return e; }
        var original = new HashSet<Edge>(all, ReferenceEqualityComparer.Instance);
        foreach (int i in edges)
        {
            shape = Rolling.Run(K.Brep, shape, Now(all[i]), size, shorter, x => original.Contains(x), flat);
            foreach (var made in shorter.Values) original.Add(made);
        }
        return shape;
    }

    private sealed record Case(string Name, Shape Body, Func<Vec3d, bool> Edge, double Size, bool Rolled = false);

    /// <summary>Bodies and edges for a chamfer with two distances: every kind of edge and corner a chamfer with one distance is made at.</summary>
    private static IEnumerable<Case> Uneven()
    {
        Shape block = BlendCases.Block, plate = BlendCases.Plate, pocket = BlendCases.Pocket, tab = ChainTests.Tab;
        yield return new("block, one top edge", block, m => Near(m.Z, 10) && Near(m.Y, 0), 2);
        yield return new("block, an upright edge", block, m => Near(m.Z, 5) && Near(m.X, 0) && Near(m.Y, 0), 2);
        // Two at a corner: mitred where each is the other's mirror image, cut through each other where not.
        yield return new("block, all round its top", block, m => Near(m.Z, 10), 2);
        yield return new("block, two top edges at a corner", block, m => Near(m.Z, 10) && (Near(m.Y, 0) || Near(m.X, 0)), 2);
        yield return new("block, its upright edges", block, m => Near(m.Z, 5), 2);
        yield return new("block, round its bottom and one upright edge", block, m => Near(m.Z, 0) || (Near(m.Z, 5) && Near(m.X, 0) && Near(m.Y, 0)), 2);
        // Three at a corner: the facet between them.
        yield return new("block, three edges at a corner", block, m => (Near(m.Z, 10) && (Near(m.Y, 0) || Near(m.X, 0))) || (Near(m.X, 0) && Near(m.Y, 0)), 2);
        yield return new("block, every edge", block, m => true, 2);
        // A run of straight edges and arcs, a rim, inside edges.
        yield return new("plate, round its top", plate, m => Near(m.Z, 10), 2);
        yield return new("post, its top rim", K.Brep.Cylinder(Frame3d.XY, 10, 20), m => Near(m.Z, 20), 2);
        yield return new("pocket, round its floor", pocket, m => Near(m.Z, 4), 1.5);
        yield return new("pocket, one edge of its floor", pocket, m => Near(m.Z, 4) && Near(m.Y, 8), 1.5);
        // Along curved edges (rolled): a chain, and the chain with the straight edge that closes the outline.
        yield return new("tab, the chain along its top", tab, m => Near(m.Z, 10) && m.X > 1, 2, true);
        yield return new("tab, all round its top", tab, m => Near(m.Z, 10), 2, true);
        // At corners of more than three faces.
        yield return new("pyramid, an edge up to its point", Pyramid(10, 10, 15), m => ToPoint(m) && m.X < 10 && m.Y < 10, 1.5);
        yield return new("pyramid, an edge of its foot", Pyramid(10, 10, 15), m => Near(m.Z, 0) && Near(m.Y, 0), 1.5);
        yield return new("lopsided pyramid, an edge up to its point", Pyramid(14, 12, 15), m => ToPoint(m) && m.X < 10 && m.Y < 10, 1.5);
        yield return new("pyramid, two opposite edges", Pyramid(10, 10, 15), m => ToPoint(m) && ((m.X < 10 && m.Y < 10) || (m.X > 10 && m.Y > 10)), 1.5);
        yield return new("eight-sided body, one edge", Octa, m => Near(m.X, 5) && Near(m.Y, 5), 1);
        yield return new("notched plate, its straight top edge", Notched, m => Near(m.Z, 10) && Near(m.Y, 0), 1.5);
        yield return new("pit, an edge down to its point", Pit, m => Near(m.Z, 7) && m.X < 10 && m.Y < 10, 1);
    }

    /// <summary>
    /// A chamfer with two distances: the first along the face of each picked edge that comes first among the body's
    /// faces, the second along the other. The result is OpenCascade's own two-distance chamfer of the same edges,
    /// whichever way round the two distances are given.
    /// </summary>
    [Test]
    public static void AChamferTakesTwoDistances()
    {
        var b = K.Brep;
        // Exact figures. A straight edge 40 long: the three-sided strip of 2 by 3 goes, either way round.
        var block = BlendCases.Block;
        var one = BlendCases.Pick(block, m => Near(m.Z, 10) && Near(m.Y, 0));
        Assert.RelNear(12000 - 3 * 40, b.MassProperties(b.Chamfer(block, one, 2, 3)).Volume, 1e-12);
        Assert.RelNear(12000 - 3 * 40, b.MassProperties(b.Chamfer(block, one, 3, 2)).Volume, 1e-12);
        // The same distance twice is the plain chamfer; a distance of nothing is refused.
        Assert.RelNear(b.MassProperties(b.Chamfer(block, one, 2)).Volume, b.MassProperties(b.Chamfer(block, one, 2, 2)).Volume, 1e-14);
        Assert.Throws<KernelException>(() => b.Chamfer(block, one, 2, 0));
        // A rim of radius 10: a strip a wide on the flat end and b down the wall, turned about the axis, is
        // π·a·b·(10 − a/3). The two ways round take off different amounts, and each is one of the two figures.
        var post = b.Cylinder(Frame3d.XY, 10, 20);
        var rim = BlendCases.Pick(post, m => Near(m.Z, 20));
        double whole = Math.PI * 100 * 20;
        double Off(double a, double c) => Math.PI * a * c * (10 - a / 3);
        double first = whole - b.MassProperties(b.Chamfer(post, rim, 2, 3)).Volume, second = whole - b.MassProperties(b.Chamfer(post, rim, 3, 2)).Volume;
        Assert.True(Math.Abs(first - second) > 1, "the two ways round differ");
        Assert.RelNear(Math.Max(Off(2, 3), Off(3, 2)), Math.Max(first, second), 1e-12);
        Assert.RelNear(Math.Min(Off(2, 3), Off(3, 2)), Math.Min(first, second), 1e-12);
        // Round a smooth closed outline with upright sides (rolled along two half ellipses): the strip a wide on top
        // and b down the side takes off its area times the outline's length less 2π times a/3.
        var egg = ChainTests.Egg;
        var top = BlendCases.Pick(egg, m => Near(m.Z, 8));
        double length = ChainTests.EggLength, eggVolume = b.MassProperties(egg).Volume;
        double Swept(double a, double c) => a * c / 2 * (length - MathX.TwoPi * a / 3);
        double firstEgg = eggVolume - K.Check(b.Chamfer(egg, top, 1.5, 2.25), "egg, two distances", null, 0.02).Volume, secondEgg = eggVolume - b.MassProperties(b.Chamfer(egg, top, 2.25, 1.5)).Volume;
        Assert.RelNear(Math.Max(Swept(1.5, 2.25), Swept(2.25, 1.5)), Math.Max(firstEgg, secondEgg), 1e-8);
        Assert.RelNear(Math.Min(Swept(1.5, 2.25), Swept(2.25, 1.5)), Math.Min(firstEgg, secondEgg), 1e-8);

        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        int compared = 0;
        foreach (var c in Uneven())
        {
            var edges = BlendCases.Pick(c.Body, c.Edge);
            Assert.True(edges.Count > 0, c.Name + ": edges picked");
            double before = b.MassProperties(c.Body).Volume;
            foreach (var (d1, d2) in new[] { (c.Size, 1.5 * c.Size), (1.5 * c.Size, c.Size) })
            {
                string name = $"{c.Name}, {d1} and {d2}";
                var made = b.Chamfer(c.Body, edges, d1, d2);
                double after = K.Check(made, name, null, 0.02).Volume;
                Assert.True(Math.Abs(after - before) > 1e-6 * before, name + ": something is taken off or put on");
                Assert.RelNear(after, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, name + ": saved and loaded");
                if (occ == null) continue;
                var handed = occ.Deserialize(b.ToOpenCascade(made));
                Assert.True(occ.IsValid(handed, out var problem), $"{name}: OpenCascade finds fault with the result ({problem})");
                var theirs = occ.Chamfer(occ.Deserialize(b.ToOpenCascade(c.Body)), edges, d1, d2);
                Assert.Equal(occ.FaceCount(theirs), b.FaceCount(made), name + ": faces, as OpenCascade makes them");
                Assert.RelNear(occ.MassProperties(theirs).Volume, after, c.Rolled ? 2e-6 : 1e-9, name + ": OpenCascade's own chamfer");
                compared++;
            }
        }
        if (occ == null) return;
        Assert.True(compared >= 40, "held against OpenCascade");
        // The combined kernel no longer hands these to OpenCascade.
        using var k = new HybridKernel(occ);
        var box = k.Box(Frame3d.XY, 40, 30, 10);
        var cut = k.Chamfer(box, BlendCases.Pick(((HybridShape)box).Native!, m => Near(m.Z, 10)), 2, 3);
        Assert.True(((HybridShape)cut).IsNative, "made by the Tarazed kernel");
    }

    private sealed record End(string Name, Shape Body, Func<Vec3d, bool> Edge, double Size, bool Outside = true, bool Curved = false);

    private static IEnumerable<End> Ends()
    {
        yield return new("pyramid, an edge up to its point", Pyramid(10, 10, 15), m => ToPoint(m) && m.X < 10 && m.Y < 10, 1.5);
        yield return new("lopsided pyramid, an edge up to its point", Pyramid(14, 12, 15), m => ToPoint(m) && m.X < 10 && m.Y < 10, 1.5);
        yield return new("eight-sided body, one edge", Octa, m => Near(m.X, 5) && Near(m.Y, 5), 1);
        yield return new("pit, an edge down to its point", Pit, m => Near(m.Z, 7) && m.X < 10 && m.Y < 10, 1, false);
        var faceted = Faceted;
        yield return new("faceted cube, the edge of a chamfer with the top", faceted, m => Near(m.Z, 10) && Near(m.Y, 3), 0.8);
        // A corner of four faces with a curved one among them: the straight edge that ends there (made with a tool
        // that runs on past the corner), and the curved edge (rolled, and run out over both faces beyond the corner).
        yield return new("notched plate, its straight top edge", Notched, m => Near(m.Z, 10) && Near(m.Y, 0), 1.5);
        yield return new("notched plate, the bulge's top edge", Notched, m => Near(m.Z, 10) && m.X > 40.5, 1.5, true, true);
    }

    /// <summary>
    /// An edge that ends at a corner where more faces than one come in: the round (or chamfer) runs out over all of
    /// them, one after another, and its end is a curve on each. The result is OpenCascade's own.
    /// </summary>
    [Test]
    public static void ABlendRunsOutOverEveryFaceAtACorner()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        foreach (var c in Ends())
        {
            var edges = BlendCases.Pick(c.Body, c.Edge);
            Assert.Equal(1, edges.Count, c.Name + ": one edge picked");
            double before = b.MassProperties(c.Body).Volume;
            foreach (bool round in new[] { true, false })
            {
                string name = c.Name + (round ? ", rounded" : ", chamfered");
                var made = round ? b.Fillet(c.Body, edges, c.Size) : b.Chamfer(c.Body, edges, c.Size);
                double after = K.Check(made, name, null, 0.02).Volume;
                Assert.True(c.Outside ? after < before : after > before, name + ": an outside edge loses material, an inside one gains it");
                Assert.Equal(b.FaceCount(c.Body) + 1, b.FaceCount(made), name + ": one new face");
                Assert.RelNear(after, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, name + ": saved and loaded");
                // Made the other way as well (rolled where the kernel used a tool, see Rolled): the same body.
                if (!c.Curved && c.Outside) Assert.RelNear(after, b.MassProperties(Rolled(c.Body, edges, c.Size, !round)).Volume, 1e-9, name + ": rolled instead");
                if (occ == null) continue;
                var handed = occ.Deserialize(b.ToOpenCascade(made));
                Assert.True(occ.IsValid(handed, out var problem), $"{name}: OpenCascade finds fault with the result ({problem})");
                var o = occ.Deserialize(b.ToOpenCascade(c.Body));
                var theirs = round ? occ.Fillet(o, edges, c.Size) : occ.Chamfer(o, edges, c.Size);
                Assert.Equal(occ.FaceCount(theirs), b.FaceCount(made), name + ": faces, as OpenCascade makes them");
                // (Along the spline the two are close and not the same: this kernel carries the spline's side on
                // straight past the corner, OpenCascade in a way of its own. SplineEndTests holds the straight
                // way to its exact figures, which OpenCascade's own fillet misses by more than this.)
                Assert.RelNear(occ.MassProperties(theirs).Volume, after, c.Curved ? 5e-5 : 1e-8, name + ": OpenCascade's own");
            }
        }
    }

    /// <summary>
    /// Two picked edges at a corner of more than three faces: the two rounds (or chamfers) cross each other there,
    /// each cut off by the other. Made two ways that share no code past the edge itself, with tools and booleans
    /// and by rolling, the body is the same to ten digits. It is also OpenCascade's where OpenCascade makes the same
    /// faces (two opposite edges of an even pyramid); elsewhere OpenCascade puts a small curved patch of its own
    /// between the two, and its body differs a little.
    /// </summary>
    [Test]
    public static void TwoBlendsAtACornerOfManyFacesCrossEachOther()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        bool Opposite(Vec3d m) => ToPoint(m) && ((m.X < 10 && m.Y < 10) || (m.X > 10 && m.Y > 10));
        var cases = new (string Name, Shape Body, Func<Vec3d, bool> Edge, double Size, bool Outside, bool Opposite, bool RollRounds)[]
        {
            ("pyramid, two edges next to each other", Pyramid(10, 10, 15), m => ToPoint(m) && m.Y < 10, 1.5, true, false, true),
            ("pyramid, two opposite edges", Pyramid(10, 10, 15), Opposite, 1.5, true, true, true),
            ("lopsided pyramid, two edges next to each other", Pyramid(14, 12, 15), m => ToPoint(m) && m.Y < 10, 1.5, true, false, true),
            // (Rolled, the second of these two rounds is still refused; the kernel makes both with tools.)
            ("lopsided pyramid, two opposite edges", Pyramid(14, 12, 15), Opposite, 1.5, true, true, false),
            ("pit, two edges next to each other", Pit, m => Near(m.Z, 7) && m.Y < 10, 1, false, false, true),
        };
        int same = 0;
        foreach (var c in cases)
        {
            var edges = BlendCases.Pick(c.Body, c.Edge);
            Assert.Equal(2, edges.Count, c.Name + ": two edges picked");
            double before = b.MassProperties(c.Body).Volume;
            foreach (bool round in new[] { true, false })
            {
                string name = c.Name + (round ? ", rounded" : ", chamfered");
                Shape Made(List<int> which) => round ? b.Fillet(c.Body, which, c.Size) : b.Chamfer(c.Body, which, c.Size);
                var made = Made(edges);
                double after = K.Check(made, name, null, 0.02).Volume;
                Assert.Equal(b.FaceCount(c.Body) + 2, b.FaceCount(made), name + ": two new faces");
                // Each alone takes off (or puts on) less; the two together no more than the two alone put together.
                double one = Math.Abs(before - b.MassProperties(Made(edges.Take(1).ToList())).Volume), other = Math.Abs(before - b.MassProperties(Made(edges.Skip(1).ToList())).Volume), both = Math.Abs(before - after);
                Assert.True(c.Outside ? after < before : after > before, name + ": an outside edge loses material, an inside one gains it");
                Assert.True(both > Math.Max(one, other) && both <= (one + other) * (1 + 1e-12), name + ": more than either alone, no more than both");
                if (!round || c.RollRounds) Assert.RelNear(after, b.MassProperties(Rolled(c.Body, edges, c.Size, !round)).Volume, 1e-10, name + ": rolled instead");
                if (occ == null) continue;
                var handed = occ.Deserialize(b.ToOpenCascade(made));
                Assert.True(occ.IsValid(handed, out var problem), $"{name}: OpenCascade finds fault with the result ({problem})");
                // (Where two rounds cross, the edge between them is a fitted curve: OpenCascade measures by its traces.)
                Assert.RelNear(after, occ.MassProperties(handed).Volume, 1e-7, name + ": volume as OpenCascade measures it");
                // OpenCascade's own, where it makes the same faces (it often puts a small curved patch of its own
                // between the two at such a corner, and then takes a little more off than the two edges call for).
                var o = occ.Deserialize(b.ToOpenCascade(c.Body));
                var theirs = round ? occ.Fillet(o, edges, c.Size) : occ.Chamfer(o, edges, c.Size);
                if (occ.FaceCount(theirs) == b.FaceCount(made)) { Assert.RelNear(occ.MassProperties(theirs).Volume, after, 1e-8, name + ": OpenCascade's own"); same++; }
                else Assert.RelNear(occ.MassProperties(theirs).Volume, after, 1e-3, name + ": near OpenCascade's own");
            }
        }

        if (occ != null) Assert.True(same >= 2, "the same as OpenCascade's where it makes no patch: " + same);

        // With a curved edge and a curved face at the corner (the notched plate: the bulge's top edge and the
        // straight top edge that meets it): both rolled. The second crosses the first, comes out through the first
        // one's end and runs on over the slanted cut beyond it.
        var notched = Notched;
        var two = BlendCases.Pick(notched, m => Near(m.Z, 10) && (Near(m.Y, 0) || m.X > 40.5));
        Assert.Equal(2, two.Count, "notched plate: two edges picked");
        double whole = b.MassProperties(notched).Volume;
        foreach (bool round in new[] { true, false })
        {
            string name = "notched plate, both top edges at the corner" + (round ? ", rounded" : ", chamfered");
            Shape Made(List<int> which) => round ? b.Fillet(notched, which, 1.5) : b.Chamfer(notched, which, 1.5);
            var made = Made(two);
            double after = K.Check(made, name, null, 0.02).Volume;
            Assert.Equal(b.FaceCount(notched) + 2, b.FaceCount(made), name + ": two new faces");
            double one = whole - b.MassProperties(Made(two.Take(1).ToList())).Volume, other = whole - b.MassProperties(Made(two.Skip(1).ToList())).Volume, both = whole - after;
            Assert.True(both > Math.Max(one, other) && both < one + other, name + ": more than either alone, less than both");
            Assert.RelNear(after, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, name + ": saved and loaded");
            if (occ == null) continue;
            var handed = occ.Deserialize(b.ToOpenCascade(made));
            Assert.True(occ.IsValid(handed, out var problem), $"{name}: OpenCascade finds fault with the result ({problem})");
            Assert.RelNear(after, occ.MassProperties(handed).Volume, 5e-6, name + ": volume as OpenCascade measures it");
            // (OpenCascade's own has its patch at the corner: near, not the same.)
            var o = occ.Deserialize(b.ToOpenCascade(notched));
            Assert.RelNear((round ? occ.MassProperties(occ.Fillet(o, two, 1.5)) : occ.MassProperties(occ.Chamfer(o, two, 1.5))).Volume, after, 1e-4, name + ": near OpenCascade's own");
        }
    }

    /// <summary>
    /// Three or more picked edges at a corner of more than three faces are refused (they would need a patch of
    /// their own between them); the combined kernel hands them to OpenCascade.
    /// </summary>
    [Test]
    public static void MoreThanTwoAtSuchACornerAreRefused()
    {
        var b = K.Brep;
        var pyramid = Pyramid(10, 10, 15);
        foreach (var pick in new Func<Vec3d, bool>[] { m => ToPoint(m) && (m.Y < 10 || m.X > 10), ToPoint })
        {
            var edges = BlendCases.Pick(pyramid, pick);
            Assert.True(edges.Count >= 3);
            var round = Assert.Throws<KernelException>(() => b.Fillet(pyramid, edges, 1.5));
            Assert.True(round.Message.Contains("more than two of the edges"), round.Message);
            var cut = Assert.Throws<KernelException>(() => b.Chamfer(pyramid, edges, 1.5));
            Assert.True(cut.Message.Contains("more than two of the edges"), cut.Message);
        }
        if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) return;
        using var k = new HybridKernel(occ);
        var theirs = Pyramid(10, 10, 15, 0, k);
        Assert.True(((HybridShape)theirs).IsNative, "the pyramid is the Tarazed kernel's own");
        var all = BlendCases.Pick(((HybridShape)theirs).Native!, ToPoint);
        var rounded = k.Fillet(theirs, all, 1.5);
        Assert.False(((HybridShape)rounded).IsNative, "handed to OpenCascade");
        Assert.True(k.IsValid(rounded, out var problem), problem);
        Assert.True(k.MassProperties(rounded).Volume < k.MassProperties(theirs).Volume);
        // Two of them stay with the Tarazed kernel.
        var two = k.Fillet(theirs, BlendCases.Pick(((HybridShape)theirs).Native!, m => ToPoint(m) && m.Y < 10), 1.5);
        Assert.True(((HybridShape)two).IsNative, "two edges at the point: the Tarazed kernel");
    }
}
