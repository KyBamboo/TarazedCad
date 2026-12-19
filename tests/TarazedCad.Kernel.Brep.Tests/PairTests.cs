using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Pairs of bodies cut, joined and intersected by the Tarazed kernel in positions nobody chose.
/// </summary>
/// <remarks>
/// <para>
/// The list: fourteen bodies to work on (a block, a post, a ball, a frustum, a ring, a plate with a slot and a hole,
/// an extruded spline, a tapered oval, blocks with rounded edges, a threaded shaft, a drilled block, a turned knob,
/// a hollow block), six to work with (a block, a cylinder, a ball, a cone, a ring, an oval cylinder), and four ways
/// of placing the second in the first (through it any way round, at its skin any way round, upright and off centre,
/// upright, turned and half out). Where exactly is drawn by lot, from a number given with the case, so that every
/// case can be made again: 336 cases to a number.
/// </para>
/// <para>
/// What is asked of every case: none of the three operations is declined; each result is drawn as a closed mesh
/// that holds its volume, at the window's fineness and at the finest; the three results agree with each other
/// (joined + common = the two bodies; cut + common = the first; joined − cut = the second), to a ten-millionth of
/// the two volumes; and the common part's volume agrees with a count made without the kernel's combining at all, of
/// points drawn by lot that lie inside the display meshes of both bodies. The three results are bound to each
/// other by two equations only, so a piece wrong in all of them the same way would pass those: the count would
/// not.
/// </para>
/// <para>
/// The cases kept here as tests are 28 of the ones that were declined when the list was first run (eight numbers,
/// 2688 cases, of which 37 were declined, and 58 special positions, of which 3), each under the name of what was
/// wrong. The whole list is run with TARAZED_PAIRS set to the numbers to draw from (TARAZED_PAIRS=1000,2000): three
/// minutes a number.
/// </para>
/// </remarks>
public static class PairTests
{
    private static Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);
    private static Vec2d P(double x, double y) => new(x, y);
    private static Shape Block() => K.Brep.Box(At(-20, -15, -10), 40, 30, 20);
    private static PlanarProfile Oval(double a, double b) => new(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new EllipseSeg2d(Vec2d.Zero, a, b, 0, 0, Math.PI), new EllipseSeg2d(Vec2d.Zero, a, b, 0, Math.PI, Math.PI) })));

    internal static readonly (string Name, Func<Shape> Make)[] Targets =
    {
        ("block", Block),
        ("post", () => K.Brep.Cylinder(At(0, 0, -15), 10, 30)),
        ("ball", () => K.Brep.Sphere(Vec3d.Zero, 12)),
        ("frustum", () => K.Brep.Cone(At(0, 0, -12), 12, 5, 25)),
        ("ring", () => K.Brep.Torus(Frame3d.XY, 15, 5)),
        ("slot plate", () => K.Brep.Transform(K.Brep.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Slot().Region), 0, 12), Mat4d.Translate(-22, -10, -6))),
        ("extruded spline", () => K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new SplineSeg2d(new List<Vec2d> { P(10, 0), P(10, 8), P(-2, 12), P(-12, 0), P(-2, -12), P(10, -8), P(10, 0) }) }))), -8, 8)),
        ("tapered oval", () => K.Brep.Extrude(Oval(14, 9), -8, 8, 0.12)),
        ("rounded block", () => { var blk = Block(); return K.Brep.Fillet(blk, BlendCases.Pick(blk, m => Math.Abs(Math.Abs(m.X) - 20) < 1e-6 && Math.Abs(Math.Abs(m.Y) - 15) < 1e-6), 5); }),
        ("block with rounded top", () => { var blk = Block(); return K.Brep.Fillet(blk, BlendCases.Pick(blk, m => Math.Abs(m.Z - 10) < 1e-6), 3); }),
        ("threaded shaft", ThreadedShaft),
        ("drilled block", () => K.Brep.Boolean(BooleanOp.Subtract, Block(), new[] { K.Brep.Cylinder(At(3, 2, -15), 6, 30) })),
        ("knob", Knob),
        ("hollow block", () => K.Brep.Boolean(BooleanOp.Subtract, Block(), new[] { K.Brep.Box(At(-16, -11, -6), 32, 22, 12) })),
    };

    internal static readonly (string Name, Func<Shape> Make)[] Tools =
    {
        ("block", () => K.Brep.Box(At(-6, -4, -9), 12, 8, 18)),
        ("cylinder", () => K.Brep.Cylinder(At(0, 0, -11), 4.5, 22)),
        ("ball", () => K.Brep.Sphere(Vec3d.Zero, 7)),
        ("cone", () => K.Brep.Cone(At(0, 0, -10), 6, 2, 20)),
        ("ring", () => K.Brep.Torus(Frame3d.XY, 7, 2.5)),
        ("oval", () => K.Brep.Extrude(Oval(6, 3.5), -10, 10)),
    };

    private static readonly string[] Poses = { "through, any way round", "at the skin, any way round", "upright, off centre", "upright and turned, half out" };

    /// <summary>The pair with a number in the list, placed by the lot drawn from the seed.</summary>
    internal static (string Name, Shape Target, Shape Tool) Pair(int seed, int index)
    {
        int ti = index / (Tools.Length * Poses.Length), oi = index / Poses.Length % Tools.Length, pi = index % Poses.Length;
        var b = K.Brep;
        var x = Targets[ti].Make();
        var box = b.Bounds(x);
        var lot = new Random(seed + index);
        double R() => lot.NextDouble() * 2 - 1;
        Vec3d c = box.Center, h = box.Size * 0.5;
        Mat4d pose = pi switch
        {
            0 => Mat4d.Translate(c + new Vec3d(R() * h.X, R() * h.Y, R() * h.Z) * 0.3) * Mat4d.Rotate(new Vec3d(R(), R(), R()).Normalized(), R() * 3),
            1 => Mat4d.Translate(c + new Vec3d(h.X * (0.8 + 0.3 * R()), R() * h.Y * 0.6, R() * h.Z * 0.6)) * Mat4d.Rotate(new Vec3d(R(), R(), R()).Normalized(), R() * 3),
            2 => Mat4d.Translate(c + new Vec3d(R() * h.X * 0.5, R() * h.Y * 0.5, R() * h.Z * 0.4)),
            _ => Mat4d.Translate(c + new Vec3d(h.X * (0.7 + 0.3 * R()), h.Y * (0.5 + 0.4 * R()), R() * h.Z * 0.5)) * Mat4d.Rotate(Vec3d.UnitZ, R() * 3),
        };
        return ($"{seed}/{index}: {Targets[ti].Name} and {Tools[oi].Name}, {Poses[pi]}", x, b.Transform(Tools[oi].Make(), pose));
    }

    /// <summary>
    /// The three operations on a pair. Null when all three were done and agree; else what was wrong.
    /// </summary>
    /// <param name="counted">Also compare the common part with a count of points inside both bodies' meshes.</param>
    /// <param name="thinned">The operations, if any, that leave a body thinned to nothing somewhere (its mesh meets itself there).</param>
    /// <param name="drawn">What was wrong with a result's display mesh, if anything (the first such thing). That
    /// is told apart from the rest: the body is right and measured, and it is the mesher that has to be put right,
    /// not the combining.</param>
    private static string? Combine(Shape x, Shape y, out string? drawn, bool counted = true, BooleanOp[]? thinned = null)
    {
        drawn = null;
        var b = K.Brep;
        double va = b.MassProperties(x).Volume, vb = b.MassProperties(y).Volume, scale = va + vb;
        var volume = new Dictionary<BooleanOp, double>();
        foreach (var op in new[] { BooleanOp.Union, BooleanOp.Subtract, BooleanOp.Intersect })
        {
            try
            {
                var made = b.Boolean(op, x, new[] { y });
                if (!b.IsValid(made, out var problem)) return $"{op}: {problem}";
                volume[op] = b.MassProperties(made).Volume;
                // What is shown of the result is a closed mesh that holds the result's volume, at the fineness the
                // window draws with and at the finest.
                foreach (var (fineness, options) in new[] { ("ordinary", TessellationOptions.Default), ("fine", TessellationOptions.Fine) })
                {
                    var mesh = b.Tessellate(made, options);
                    int open = K.OpenEdges(mesh);
                    if (open != 0 && thinned?.Contains(op) != true) drawn ??= $"{op}: {open} open edges in the {fineness} display mesh";
                    double area = b.MassProperties(made).SurfaceArea, slack = area * (options == TessellationOptions.Fine ? 0.015 : 0.08) + 1e-9;
                    if (Math.Abs(mesh.Volume() - volume[op]) > slack) drawn ??= $"{op}: the {fineness} display mesh holds {mesh.Volume():F3}, the body {volume[op]:F3}";
                }
            }
            // Nothing left (a body cut away whole, two bodies with nothing in common) is an answer, not a refusal.
            catch (KernelException e) when (e.Message.Contains("got nothing")) { volume[op] = 0; }
            catch (KernelException e) { return $"{op} declined: {e.Message.Split('\n')[0]}"; }
        }
        double joined = volume[BooleanOp.Union], cut = volume[BooleanOp.Subtract], common = volume[BooleanOp.Intersect];
        if (Math.Abs(joined + common - scale) > 1e-7 * scale) return $"joined + common is off the two bodies by {(joined + common - scale) / scale:E1} of them";
        if (Math.Abs(cut + common - va) > 1e-7 * scale) return $"cut + common is off the first body by {(cut + common - va) / scale:E1}";
        if (Math.Abs(joined - cut - vb) > 1e-7 * scale) return $"joined − cut is off the second body by {(joined - cut - vb) / scale:E1}";
        if (counted)
        {
            var (count, within) = Counted(x, y);
            if (Math.Abs(common - count) > within) return $"the common part measures {common:F3}, the count of points in both bodies says {count:F3} (give or take {within:F3})";
        }
        return null;
    }

    /// <summary>
    /// The volume common to two bodies by counting: points drawn by lot in the box both bodies' boxes share, each
    /// asked of both display meshes (a point is inside a closed mesh when a line straight up from it passes through
    /// the mesh an odd number of times). With it, how far off the count may fairly be: four times the spread such a
    /// count has, and what the meshes' flat facets leave out of the bodies.
    /// </summary>
    private static (double Volume, double Within) Counted(Shape x, Shape y)
    {
        var b = K.Brep;
        Box3d bx = b.Bounds(x), by = b.Bounds(y);
        Vec3d lo = new(Math.Max(bx.Min.X, by.Min.X), Math.Max(bx.Min.Y, by.Min.Y), Math.Max(bx.Min.Z, by.Min.Z));
        Vec3d hi = new(Math.Min(bx.Max.X, by.Max.X), Math.Min(bx.Max.Y, by.Max.Y), Math.Min(bx.Max.Z, by.Max.Z));
        if (!(hi.X > lo.X && hi.Y > lo.Y && hi.Z > lo.Z)) return (0, 1e-9);
        double box = (hi.X - lo.X) * (hi.Y - lo.Y) * (hi.Z - lo.Z);
        var inX = Above(b.Tessellate(x, TessellationOptions.Default), lo, hi);
        var inY = Above(b.Tessellate(y, TessellationOptions.Default), lo, hi);
        const int Points = 6000;
        var lot = new Random(4711);
        int both = 0;
        for (int k = 0; k < Points; k++)
        {
            var p = new Vec3d(lo.X + (hi.X - lo.X) * lot.NextDouble(), lo.Y + (hi.Y - lo.Y) * lot.NextDouble(), lo.Z + (hi.Z - lo.Z) * lot.NextDouble());
            if (inY(p) && inX(p)) both++;
        }
        double part = (double)both / Points, spread = Math.Sqrt(Math.Max(part * (1 - part), 1.0 / Points) / Points);
        return (part * box, 4 * spread * box + 0.004 * box);
    }

    /// <summary>
    /// Whether a point is inside a closed mesh, by the triangles above it. The triangles are sorted beforehand into
    /// squares of a grid laid over the box asked about (seen from above), so that a point is compared with the few
    /// triangles over its own square only.
    /// </summary>
    private static Func<Vec3d, bool> Above(ShapeMesh mesh, Vec3d lo, Vec3d hi)
    {
        const int N = 48;
        var cells = new List<int>[N * N];
        double dx = (hi.X - lo.X) / N, dy = (hi.Y - lo.Y) / N;
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (a, bb, c) = mesh.Triangle(t);
            double x0 = Math.Min(a.X, Math.Min(bb.X, c.X)), x1 = Math.Max(a.X, Math.Max(bb.X, c.X)), y0 = Math.Min(a.Y, Math.Min(bb.Y, c.Y)), y1 = Math.Max(a.Y, Math.Max(bb.Y, c.Y));
            if (x1 < lo.X || x0 > hi.X || y1 < lo.Y || y0 > hi.Y) continue;
            int i0 = Math.Clamp((int)((x0 - lo.X) / dx), 0, N - 1), i1 = Math.Clamp((int)((x1 - lo.X) / dx), 0, N - 1);
            int j0 = Math.Clamp((int)((y0 - lo.Y) / dy), 0, N - 1), j1 = Math.Clamp((int)((y1 - lo.Y) / dy), 0, N - 1);
            for (int i = i0; i <= i1; i++)
                for (int j = j0; j <= j1; j++) (cells[i * N + j] ??= new List<int>()).Add(t);
        }
        return p =>
        {
            int i = Math.Clamp((int)((p.X - lo.X) / dx), 0, N - 1), j = Math.Clamp((int)((p.Y - lo.Y) / dy), 0, N - 1);
            if (cells[i * N + j] is not { } over) return false;
            int crossings = 0;
            foreach (int t in over)
            {
                var (a, bb, c) = mesh.Triangle(t);
                // Where the point is in the triangle seen from above (its three areas), and how high the triangle is there.
                double area = (bb.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (bb.Y - a.Y);
                if (area == 0) continue;
                double wb = ((p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y)) / area, wc = ((bb.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (bb.Y - a.Y)) / area;
                if (wb < 0 || wc < 0 || wb + wc > 1) continue;
                if (a.Z + (bb.Z - a.Z) * wb + (c.Z - a.Z) * wc > p.Z) crossings++;
            }
            return crossings % 2 == 1;
        };
    }

    private static void Cases(int seed, params int[] indices)
    {
        foreach (int index in indices)
        {
            var (name, x, y) = Pair(seed, index);
            var problem = Combine(x, y, out var drawn);
            Assert.True(problem == null, $"{name}: {problem}");
            Assert.True(drawn == null, $"{name}: {drawn}");
        }
    }

    // A shaft of 10 mm radius with a groove cut round it seven times, 3 mm from turn to turn and 2 mm deep (a
    // helical sweep, taken away): its flanks are surfaces of straight lines between helices.
    private static Shape ThreadedShaft()
    {
        var b = K.Brep;
        var tooth = new PlanarProfile(new Frame3d(Vec3d.Zero, new Vec3d(Math.Cos(0.37), Math.Sin(0.37), 0), Vec3d.UnitZ), new Region2d(new Loop2d(
            new LineSeg2d(P(8, -1.2), P(11.5, 0)), new LineSeg2d(P(11.5, 0), P(8, 1.2)), new LineSeg2d(P(8, 1.2), P(8, -1.2)))).Normalized());
        return b.Boolean(BooleanOp.Subtract, b.Cylinder(At(0, 0, -15), 10, 30), new[] { b.Transform(b.HelicalSweep(tooth, Axis3d.Z, 3.0, 7), Mat4d.Translate(0, 0, -10.5)) });
    }

    // A turned knob: a post of 8 mm radius with a half-round bead of 6 mm on top of it.
    private static Shape Knob() => K.Brep.Revolve(new PlanarProfile(Frame3d.XZ, new Region2d(new Loop2d(new Curve2d[]
    {
        new LineSeg2d(P(0, -10), P(8, -10)), new LineSeg2d(P(8, -10), P(8, 0)), ArcSeg2d.FromCenterStartEnd(P(8, 6), P(8, 0), P(8, 12), true),
        new LineSeg2d(P(8, 12), P(0, 12)), new LineSeg2d(P(0, 12), P(0, -10)),
    })).Normalized()), Axis3d.Z, MathX.TwoPi);

    /// <summary>
    /// A cut curve that is a fitted spline ends within the tolerance of its corner in space. On the face's map that
    /// can be a hair more than a corner was allowed to be from itself (1.7 where 1.6 ten-millionths were allowed):
    /// the cut then hung loose at that end, was dropped, and the face stayed whole beside its neighbours that had
    /// been divided.
    /// </summary>
    [Test]
    public static void ACutEndsAtItsCornerWithinAHair() => Cases(1000, 101, 128);

    /// <summary>
    /// Two cylinders side by side, one of them oval (a slot's round end, a drilled hole, against an oval punch):
    /// they meet in straight lines, which the round-against-round case had and the oval one had not.
    /// </summary>
    [Test]
    public static void ParallelCylindersOneOfThemOval() => Cases(1000, 47, 286);

    /// <summary>
    /// A closed spline extruded: its face has a seam where the spline starts and ends. A point there has two places
    /// on the map; a cut that came up to the seam from the far side was given the near one and jumped across the
    /// whole face. And a point just short of the spline's end was found at its start, as far off as it was from
    /// there.
    /// </summary>
    [Test]
    public static void AnExtrudedSplineIsCutAcrossItsSeam() { Cases(1000, 145); Cases(2000, 161); Cases(4000, 147); }

    /// <summary>
    /// An extruded spline against a ball, a cone and an oval cylinder. Its face is made of straight lines, each of
    /// which meets such a body in two points or none: the cut is followed by that formula, where before it was
    /// marched along step by step and half the time lost.
    /// </summary>
    [Test]
    public static void AnExtrudedSplineAgainstRoundBodies() { Cases(1000, 153, 156, 165); Cases(4000, 153); }

    /// <summary>
    /// A ring against faces made of straight lines (an extruded spline, a tapered oval, the flanks of a thread).
    /// A line meets a ring in up to four points; the cut is laid out from how many there are along the face and
    /// where two of them run together. Kept: a cut that doubles back in an S between two of the places looked at,
    /// a stretch next to a turn that is shorter than those places are apart, and two turns between two places.
    /// </summary>
    [Test]
    public static void ARingAgainstFacesOfStraightLines() { Cases(1000, 161, 162, 185); Cases(4000, 257, 259); }

    /// <summary>A ball and an oval punch against a thread: its flanks by the formula for a line and a ball or a cylinder.</summary>
    [Test]
    public static void AThreadAgainstRoundBodies() => Cases(1000, 251, 262);

    /// <summary>
    /// A flat face that all but holds one of a thread flank's own lines cuts the flank along that line: a stretch
    /// that climbs the whole flank between two of the places looked at, next to where the cut runs off the flank
    /// altogether. It was not found, and the flank stayed whole.
    /// </summary>
    [Test]
    public static void AFlatFaceAlongALineOfAThreadsFlank() => Cases(3000, 240);

    /// <summary>
    /// A cylinder through a ball, passing a hair inside the ball's pole. On the ball's map the cut then runs along
    /// the pole's own side, and the cap it cuts off is a sliver there: the point taken for "inside the cap" was
    /// inside the cap's outline drawn with straight chords, and outside the cap.
    /// </summary>
    [Test]
    public static void ACutPassesAHairFromABallsPole() => Cases(4000, 52);

    /// <summary>
    /// A cylinder through a ball a hair from the ball's axis: the cut passes both poles at a thousandth of a
    /// millimetre and goes half a turn round each in next to no length. Its trace on the ball's map was carried
    /// from place to place by the nearest turn, and went round a pole the wrong way.
    /// </summary>
    [Test]
    public static void ATraceGoesPastAPoleTheRightWay() => Cases(7000, 35);

    /// <summary>
    /// A flat face that passes close by a ring's axis, nearly along it, cuts the tube in two near circles. Followed
    /// along the tube's own circles they lie within a sliver of the way round and were not found; they are followed
    /// round the axis instead.
    /// </summary>
    [Test]
    public static void AFlatFaceCloseByARingsAxis() => Cases(3000, 98);

    /// <summary>
    /// A cut that climbs the side of an extruded body almost along its length runs past a point fast. The nearest
    /// place on it to a corner was looked for from the nearest of some places along it, which was on another
    /// stretch of the cut altogether, and the corner was not put on the cut.
    /// </summary>
    [Test]
    public static void ACornerOnACutThatRunsPastItFast() => Cases(3000, 145);

    /// <summary>
    /// What two large bodies have in common can be small, and is then checked more closely than its edges were
    /// made: the cut curves that are followed (a ring by a flat face, two cylinders) are now followed a thousand
    /// times more closely than the bodies' own tolerance.
    /// </summary>
    [Test]
    public static void ASmallBodyCommonToTwoLargeOnes() { Cases(1000, 96); Cases(5000, 99); Cases(6000, 96); }

    /// <summary>
    /// A flat face that passes a cylinder almost along its length cuts it in an ellipse thousands of times longer
    /// than wide. The place of a corner on such an ellipse was good to ten digits, not sixteen, and two edges that
    /// meet at the corner ended 0.000006 apart.
    /// </summary>
    [Test]
    public static void AFlatFaceAlmostAlongACylinder() => Cases(5000, 125, 288);

    /// <summary>
    /// Bodies in positions that are chosen: one fitting the hole or pocket made with it, flush with another's faces,
    /// touching along a line or at a point, through a centre, a pole, a tip or a seam, the same body twice.
    /// </summary>
    /// <remarks>
    /// Kept from when these were first run: a pipe through a ball that touches it from inside (the cut is a figure
    /// of eight through both the ball's poles: a trace that ends on a pole now has the direction it arrives with,
    /// whatever length of it is traced), a ball in a pipe of its own size (two crossings a ten-millionth apart are
    /// one place where they touch), a ring round a post that touches it.
    /// </remarks>
    [Test]
    public static void BodiesThatTouchOrFitEachOther()
    {
        // Where a body is left thinned to nothing along a line or at a point (a wall between a hole and the side it
        // touches, a rim round a cone that fills its post), its display mesh meets itself there, which counting
        // the mesh's edges takes for a hole in it: there the mesh is asked for its volume only.
        var thinned = new Dictionary<string, BooleanOp[]>
        {
            ["a hole touching a side from inside"] = new[] { BooleanOp.Union, BooleanOp.Subtract },
            ["a post inside a bore, touching it along a line"] = new[] { BooleanOp.Union },
            ["a pipe through a ball, touching it from inside"] = new[] { BooleanOp.Subtract },
            ["a pipe through a ball, touching it from inside, off the seams"] = new[] { BooleanOp.Subtract },
            ["a pipe through a ball, touching it from inside, turned"] = new[] { BooleanOp.Subtract },
            ["a cone inside a post, touching it round its base"] = new[] { BooleanOp.Subtract },
        };
        foreach (var (name, make) in Special())
        {
            var (x, y) = make();
            // (Not counted: where bodies touch or fit, half the points drawn would lie in the skin of both.)
            var problem = Combine(x, y, out var drawn, counted: false, thinned: thinned.GetValueOrDefault(name));
            Assert.True(problem == null, $"{name}: {problem}");
            Assert.True(drawn == null, $"{name}: {drawn}");
        }
    }

    private static List<(string Name, Func<(Shape A, Shape B)> Make)> Special()
    {
        var b = K.Brep;
        Shape Cyl(double x, double y, double z, double r, double h, Vec3d? axis = null)
        {
            var d = (axis ?? Vec3d.UnitZ).Normalized(); var px = d.AnyPerpendicular().Normalized();
            return b.Cylinder(new Frame3d(new Vec3d(x, y, z), px, Vec3d.Cross(d, px)), r, h);
        }
        Shape Less(Shape from, Shape what) => b.Boolean(BooleanOp.Subtract, from, new[] { what });
        Shape Slot() => b.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Slot().Region), 0, 5);
        return new List<(string, Func<(Shape, Shape)>)>
        {
            ("a pin the size of its hole, longer", () => (Less(Block(), Cyl(3, 2, -15, 5, 30)), Cyl(3, 2, -14, 5, 28))),
            ("a pin the size of its hole, flush", () => (Less(Block(), Cyl(3, 2, -15, 5, 30)), Cyl(3, 2, -10, 5, 20))),
            ("a pin the size of its hole, half way in", () => (Less(Block(), Cyl(3, 2, -15, 5, 30)), Cyl(3, 2, 0, 5, 20))),
            ("a pin in a blind hole of its size", () => (Less(Block(), Cyl(3, 2, 0, 5, 30)), Cyl(3, 2, 0, 5, 16))),
            ("a ball in a pocket of its size", () => (Less(Block(), b.Sphere(new Vec3d(0, 0, 10), 7)), b.Sphere(new Vec3d(0, 0, 10), 7))),
            ("a cone in a countersink of its size", () => (Less(Block(), b.Cone(At(0, 0, 4), 2, 8, 6)), b.Cone(At(0, 0, 4), 2, 8, 6))),
            ("a cone in a countersink of its size, standing proud", () => (Less(Block(), b.Cone(At(0, 0, 4), 2, 8, 6)), b.Cone(At(0, 0, 4), 2, 12, 10))),
            ("a ring in a groove of its size", () => (Less(Block(), b.Torus(At(0, 0, 10), 8, 3)), b.Torus(At(0, 0, 10), 8, 3))),
            ("a hole touching a side from inside", () => (Block(), Cyl(15, 0, -15, 5, 30))),
            ("a post touching a side from outside", () => (Block(), Cyl(25, 0, -15, 5, 30))),
            ("two posts touching along a line", () => (Cyl(0, 0, -10, 6, 20), Cyl(10, 0, -5, 4, 20))),
            ("a post inside a bore, touching it along a line", () => (Less(Block(), Cyl(0, 0, -15, 8, 30)), Cyl(3, 0, -10, 5, 20))),
            ("a ball resting on a block", () => (Block(), b.Sphere(new Vec3d(2, 3, 16), 6))),
            ("a ball touching a block's side from inside", () => (Block(), b.Sphere(new Vec3d(14, 0, 0), 6))),
            ("a ball in a bore of its size", () => (Less(Block(), Cyl(0, 0, -15, 6, 30)), b.Sphere(new Vec3d(0, 0, 2), 6))),
            ("two balls touching", () => (b.Sphere(Vec3d.Zero, 8), b.Sphere(new Vec3d(13, 0, 0), 5))),
            ("a ball touching a post", () => (Cyl(0, 0, -15, 8, 30), b.Sphere(new Vec3d(13, 0, 0), 5))),
            ("equal pipes crossing at sixty degrees", () => (Cyl(0, 0, -20, 6, 40), Cyl(-18, 0, -18 * Math.Tan(Math.PI / 6), 6, 42, new Vec3d(Math.Cos(Math.PI / 6), 0, Math.Sin(Math.PI / 6))))),
            ("equal pipes passing, axes apart", () => (Cyl(0, 0, -20, 6, 40), Cyl(-20, 4, 0, 6, 40, Vec3d.UnitX))),
            ("equal pipes passing, just touching", () => (Cyl(0, 0, -20, 6, 40), Cyl(-20, 12, 0, 6, 40, Vec3d.UnitX))),
            ("a pipe through a ball, touching it from inside", () => (b.Sphere(Vec3d.Zero, 10), Cyl(5, 0, -15, 5, 30))),
            ("a pipe through a ball's centre, the ball's size", () => (b.Sphere(Vec3d.Zero, 6), Cyl(0, 0, -15, 6, 30))),
            ("a block cut out of a corner, three faces flush", () => (Block(), b.Box(At(10, 5, 0), 10, 10, 10))),
            ("a block and the same block", () => (Block(), Block())),
            ("a block inside a block that holds all of it", () => (b.Box(At(-5, -5, -5), 10, 10, 10), Block())),
            ("a block through a ring's middle plane", () => (b.Torus(Frame3d.XY, 15, 5), b.Box(At(-30, -30, 0), 60, 60, 20))),
            ("a block touching the inside of a ring's hole", () => (b.Torus(Frame3d.XY, 15, 5), b.Box(At(-10, -30, -10), 20, 60, 20))),
            ("a block touching the outside of a ring", () => (b.Torus(Frame3d.XY, 15, 5), b.Box(At(20, -30, -10), 20, 60, 20))),
            ("a block through a ball's centre and pole", () => (b.Sphere(Vec3d.Zero, 10), b.Box(At(0, -15, 0), 15, 30, 15))),
            ("a block along a post's seam", () => (Cyl(0, 0, -10, 8, 20), b.Box(At(0, 0, -12), 20, 20, 24))),
            ("a block through a post's axis, off its seam", () => (Cyl(0, 0, -10, 8, 20), b.Transform(b.Box(At(0, -20, -12), 20, 40, 24), Mat4d.Rotate(Vec3d.UnitZ, 0.7)))),
            ("a block through a cone's tip", () => (b.Cone(At(0, 0, -10), 10, 0, 20), b.Box(At(0, -15, 0), 15, 30, 15))),
            ("a block across a cone at its tip's height", () => (b.Cone(At(0, 0, -10), 10, 0, 20), b.Box(At(-15, -15, 10), 30, 30, 5))),
            ("a slot plate and a block flush with its end and top", () => (Slot(), b.Box(At(-10, 0, 0), 20, 20, 5))),
            ("a slot plate and a pin the size of its hole", () => (Slot(), Cyl(12, 10, -2, 4, 10))),
            ("a slot plate and a post the size of its round end", () => (Slot(), Cyl(40, 10, -2, 10, 10))),
            ("a corner rounded by hand", () => (Block(), Less(b.Box(At(15, 10, -12), 10, 10, 24), Cyl(15, 10, -14, 5, 28)))),
            ("a cone on a post, its base the post's size", () => (Cyl(0, 0, -10, 8, 10), b.Cone(At(0, 0, 0), 8, 2, 10))),
            ("a cone inside a post, touching it round its base", () => (Cyl(0, 0, -10, 8, 20), b.Cone(At(0, 0, -5), 8, 2, 10))),
            ("a ball on a post of its size", () => (Cyl(0, 0, -10, 8, 10), b.Sphere(Vec3d.Zero, 8))),
            ("a ring round a post, touching it", () => (Cyl(0, 0, -10, 8, 20), b.Torus(Frame3d.XY, 11, 3))),
            ("a ring sunk into a post to its middle", () => (Cyl(0, 0, -10, 8, 20), b.Torus(Frame3d.XY, 8, 3))),
            ("two rings linked", () => (b.Torus(Frame3d.XY, 10, 3), b.Torus(new Frame3d(new Vec3d(10, 0, 0), Vec3d.UnitX, Vec3d.UnitZ), 10, 3))),
            ("two rings crossing on one axis", () => (b.Torus(Frame3d.XY, 10, 3), b.Torus(At(0, 0, 2), 12, 3))),
            ("a ring and the same ring turned", () => (b.Torus(Frame3d.XY, 10, 3), b.Transform(b.Torus(Frame3d.XY, 10, 3), Mat4d.Rotate(Vec3d.UnitZ, 1.0)))),
            ("a post and the same post turned", () => (Cyl(0, 0, -10, 8, 20), b.Transform(Cyl(0, 0, -10, 8, 20), Mat4d.Rotate(Vec3d.UnitZ, 1.0)))),
            ("a post and the same post moved along", () => (Cyl(0, 0, -10, 8, 20), Cyl(0, 0, -2, 8, 20))),
            ("two cones tip to tip", () => (b.Cone(At(0, 0, -10), 8, 0, 10), b.Cone(At(0, 0, 0), 0, 8, 10))),
            ("two cones through each other on one axis", () => (b.Cone(At(0, 0, -10), 8, 2, 20), b.Cone(At(0, 0, -10), 2, 8, 20))),
            ("two cones crossing", () => (b.Cone(At(0, 0, -10), 8, 3, 20), b.Transform(b.Cone(At(0, 0, -10), 7, 2, 20), Mat4d.Rotate(Vec3d.UnitX, 1.2)))),
            ("a cone through a ball off centre", () => (b.Sphere(Vec3d.Zero, 10), b.Cone(At(2, 1, -15), 6, 2, 30))),
            ("a cone and a ring off axis", () => (b.Torus(Frame3d.XY, 12, 4), b.Cone(At(9, 0, -10), 6, 2, 20))),
            ("a ball and a ring off centre", () => (b.Torus(Frame3d.XY, 12, 4), b.Sphere(new Vec3d(10, 3, 2), 7))),
            ("a ball at a ring's centre, touching its hole", () => (b.Torus(Frame3d.XY, 12, 4), b.Sphere(Vec3d.Zero, 8))),
            ("a pipe through a ball, touching it from inside, off the seams", () => (b.Sphere(Vec3d.Zero, 10), Cyl(5 * Math.Cos(0.7), 5 * Math.Sin(0.7), -15, 5, 30))),
            ("a pipe through a ball, touching it from inside, turned", () => (b.Sphere(Vec3d.Zero, 10), b.Transform(Cyl(5, 0, -15, 5, 30), Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.9)))),
            ("a ring round a post, touching it, off the seams", () => (Cyl(0, 0, -10, 8, 20), b.Transform(b.Torus(Frame3d.XY, 11, 3), Mat4d.Rotate(Vec3d.UnitZ, 0.6)))),
            ("a ring round a post, touching it, higher up", () => (Cyl(0, 0, -10, 8, 20), b.Torus(At(0, 0, 3), 11, 3))),
        };
    }

    /// <summary>
    /// The whole list for the numbers given in TARAZED_PAIRS (left out of the ordinary run: three minutes a number). Every case that fails is written out; TARAZED_PAIRS_PART=k/n runs every n-th case from the k-th, for
    /// running the list in n processes at once; TARAZED_PAIRS_ONLY=161,240 runs those cases only and says how long each
    /// took.
    /// </summary>
    /// <remarks>
    /// The test fails for a pair that is declined or whose results do not agree. A result whose display mesh has a
    /// fault is written out and counted, and does not fail it: the eight numbers 1000 to 8000 leave the mesher a
    /// list of its own, 14 pairs of the 2688 (two to six open edges in one result, once 46, at one fineness or the
    /// other: triangles doubled in the fan round a ball's pole that a cut passes close by, a sliver along an edge,
    /// a flat face with a spline outline). Those faults are as old as the mesher; this list is what found them.
    /// </remarks>
    [Test]
    public static void TheWholeList()
    {
        if (Environment.GetEnvironmentVariable("TARAZED_PAIRS") is not { Length: > 0 } seeds) { Assert.Skip("set TARAZED_PAIRS to the numbers to draw from (TARAZED_PAIRS=1000,2000)"); return; }
        var part = (Environment.GetEnvironmentVariable("TARAZED_PAIRS_PART") ?? "0/1").Split('/').Select(int.Parse).ToArray();
        var only = Environment.GetEnvironmentVariable("TARAZED_PAIRS_ONLY")?.Split(',').Select(int.Parse).ToHashSet();
        int cases = 0; var wrong = new List<string>(); var faulty = new List<string>();
        foreach (int seed in seeds.Split(',').Select(int.Parse))
            for (int index = 0; index < Targets.Length * Tools.Length * Poses.Length; index++)
            {
                if (only != null ? !only.Contains(index) : index % part[1] != part[0]) continue;
                cases++;
                string name = $"{seed}/{index}";
                string? problem, drawn = null;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try { Shape x, y; (name, x, y) = Pair(seed, index); clock.Restart(); problem = Combine(x, y, out drawn); }
                catch (Exception e) { problem = $"{e.GetType().Name}: {e.Message.Split('\n')[0]}"; }
                if (only != null) Console.WriteLine($"  {name}: the three operations and their checks took {clock.ElapsedMilliseconds} ms");
                if (drawn != null) { faulty.Add($"{name}: {drawn}"); Console.WriteLine($"  DRAWN {faulty[^1]}"); }
                if (problem == null) continue;
                wrong.Add($"{name}: {problem}");
                Console.WriteLine($"  WRONG {wrong[^1]}");
            }
        Console.WriteLine($"  {cases} cases, {wrong.Count} wrong, {faulty.Count} with a fault in a display mesh");
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {cases} cases: " + string.Join("; ", wrong.Take(5)));
    }
}
