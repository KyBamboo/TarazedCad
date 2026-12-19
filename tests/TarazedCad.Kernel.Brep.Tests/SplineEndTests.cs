using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Rounds and chamfers along the edge of an extruded sketch where a spline ends at sharp corners: a spline of a few
/// points, as the sketcher makes them, that leaves its corner at a shallow angle, in a tight bend, steeply, or with
/// more bends to come. The ball is rolled on past the spline's ends along the spline carried on straight
/// (Rolling.cs), and the round is fitted where it needs it and no closer elsewhere.
/// </summary>
/// <remarks>
/// The sketcher makes splines two ways. Drawn by control points, a spline leaves its end along the first leg of the
/// points' polygon, so its angle there is what was drawn. Drawn through fit points (the spline tool's own way,
/// <see cref="SplineSeg2d.Interpolate"/>), it goes through every point and leaves its end whichever way that takes:
/// where the second point is close to the first and off to one side, the spline swings out past the neighbouring
/// edge's line before it comes back, and the corner is no longer an outside corner but one that turns the other
/// way, by a few degrees (see <see cref="Overshooting"/>). Both kinds are here.
/// </remarks>
/// <remarks>
/// Every figure here is worked out in the plane of the sketch, with no kernel in it: the body's top is flat and its
/// sides are upright, so what a round or chamfer takes off above a point of the top depends only on how far that
/// point is from the outline (see <see cref="Expected"/>). OpenCascade's own fillet and chamfer are not the measure
/// for these bodies: of the 64 cases tried all round the top it has a third right to a thousandth of a cubic
/// millimetre, and twelve wrong by more than one, some by hundreds.
/// </remarks>
public static class SplineEndTests
{
    private static Vec2d P(double x, double y) => new(x, y);
    private static bool Near(double a, double c) => Math.Abs(a - c) < 1e-6;

    /// <summary>The outline of a plate 40 by 20 whose right end is the spline, from (40, 0) to (40, 20), moved by (dx, dy).</summary>
    private static Loop2d Outline(SplineSeg2d spline, double dx = 0, double dy = 0)
    {
        var by = new Vec2d(dx, dy);
        return new Loop2d(new Curve2d[]
        {
            new LineSeg2d(P(0, 0) + by, P(40, 0) + by), spline.Transformed(p => p + by),
            new LineSeg2d(P(40, 20) + by, P(0, 20) + by), new LineSeg2d(P(0, 20) + by, P(0, 0) + by),
        });
    }
    /// <summary>That plate, 10 thick.</summary>
    internal static Shape Plate(SplineSeg2d spline) => K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(Outline(spline))), 0, 10);
    /// <summary>A block 70 by 30 by 10 with a pocket of that outline, moved by (8, 5), sunk 6 deep into its top.</summary>
    internal static Shape Pocket(SplineSeg2d spline) => K.Brep.Boolean(BooleanOp.Subtract, K.Brep.Box(Frame3d.XY, 70, 30, 10),
        new[] { K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(Outline(spline, 8, 5))), 4, 12) });

    private static SplineSeg2d Drawn(params Vec2d[] controlPoints) => new(controlPoints.ToList());
    private static SplineSeg2d Fitted(params Vec2d[] fitPoints) => SplineSeg2d.Interpolate(fitPoints);

    /// <summary>
    /// The splines whose corners are outside corners: what each is like where it leaves the corner at (40, 0). The
    /// first eight are drawn by control points, the last three fitted through their points.
    /// </summary>
    internal static IEnumerable<(string Name, SplineSeg2d Spline)> Splines()
    {
        yield return ("leaves at 27 degrees", Drawn(P(40, 0), P(50, 5), P(50, 15), P(40, 20)));
        yield return ("leaves at 8 degrees", Drawn(P(40, 0), P(47, 1), P(52, 10), P(47, 19), P(40, 20)));
        yield return ("leaves at 3 degrees", Drawn(P(40, 0), P(46, 0.3), P(52, 10), P(46, 19.7), P(40, 20)));
        yield return ("through three points", Drawn(P(40, 0), P(50, 10), P(40, 20)));
        yield return ("leaves in a tight bend", Drawn(P(40, 0), P(41, 1.5), P(48, 10), P(41, 18.5), P(40, 20)));
        yield return ("leaves at 80 degrees", Drawn(P(40, 0), P(41, 6), P(44, 10), P(41, 14), P(40, 20)));
        yield return ("wavy", Drawn(P(40, 0), P(44, 3), P(42, 8), P(46, 12), P(42, 17), P(40, 20)));
        yield return ("lopsided, 8 and 22 degrees", Drawn(P(40, 0), P(55, 2), P(50, 16), P(40, 20)));
        // (Fitted: leaves at 27 degrees; at 63; and at 5 degrees and arrives square to the far side in a bend of
        // radius 1.5, with a bend of radius 1.1 towards the inside on the way.)
        yield return ("fitted through three points", Fitted(P(40, 0), P(50, 10), P(40, 20)));
        yield return ("fitted, a steep bulge", Fitted(P(40, 0), P(41, 1.5), P(48, 10), P(41, 18.5), P(40, 20)));
        yield return ("fitted, wavy", Fitted(P(40, 0), P(44, 3), P(42, 8), P(46, 12), P(42, 17), P(40, 20)));
    }

    /// <summary>
    /// Fitted splines that swing out past the long sides' lines before they come back: at (40, 0) the outline turns
    /// the other way, by 18, 9, 23 and half a degree, and the upright edge there is an inside edge between two
    /// outside ones.
    /// </summary>
    internal static IEnumerable<(string Name, SplineSeg2d Spline)> Overshooting()
    {
        yield return ("fitted, overshoots by 18 degrees", Fitted(P(40, 0), P(47, 1), P(52, 10), P(47, 19), P(40, 20)));
        yield return ("fitted through four points, overshoots by 9 degrees", Fitted(P(40, 0), P(50, 5), P(50, 15), P(40, 20)));
        yield return ("fitted, lopsided, overshoots by 23 and 11 degrees", Fitted(P(40, 0), P(55, 2), P(50, 16), P(40, 20)));
        yield return ("fitted, overshoots by half a degree", Fitted(P(40, 0), P(46, 1.5), P(50, 5), P(52, 10), P(50, 15), P(46, 18.5), P(40, 20)));
    }

    // ---- what a round or chamfer takes off, worked out in the plane of the sketch ----

    /// <summary>
    /// The cross-section of the strip a round (or chamfer) takes off along an edge, from the distance
    /// <paramref name="from"/> in from the edge to <paramref name="to"/>, each bit of it counted (1 − k·d) times: along
    /// an edge that bends with curvature k towards the inside, what lies d in from it is that much shorter than the
    /// edge. Above a point d in from the edge a round of radius r takes r − √(r² − (r − d)²), a chamfer r − d.
    /// </summary>
    private static double Section(bool round, double r, double from, double to, double k)
    {
        from = Math.Clamp(from, 0, r); to = Math.Clamp(to, 0, r);
        if (!(to > from)) return 0;
        const int n = 400;
        double sum = 0;
        if (round)
        {
            // (By the angle the ball's arc has turned through from the side: the height is smooth in that, which
            // it is not in d, where the arc leaves the side straight down.)
            double a = Math.Acos((r - from) / r), b = Math.Acos((r - to) / r);
            for (int i = 0; i <= n; i++)
            {
                double psi = a + (b - a) * i / n, d = r * (1 - Math.Cos(psi));
                sum += (r - r * Math.Sin(psi)) * (1 - k * d) * r * Math.Sin(psi) * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
            }
            return sum * (b - a) / n / 3;
        }
        for (int i = 0; i <= n; i++)
        {
            double d = from + (to - from) * i / n;
            sum += (r - d) * (1 - k * d) * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
        }
        return sum * (to - from) / n / 3;
    }

    /// <summary>
    /// What rounding (or chamfering) takes off the plate, or puts on round the floor of the pocket: along the spline's
    /// edge alone, the spline's side carried on straight past its two ends; or all round, where every point counts by
    /// its distance from the outline, which near an outside corner is its distance from the nearer of two edges, and
    /// near a corner that turns the other way (<see cref="Overshooting"/>) its distance from the corner itself for
    /// every point in the wedge between the two edges' own strips: that wedge is what the ball sweeps as it swings
    /// round the upright edge there (TurnTests).
    /// </summary>
    /// <param name="spline">The spline's edge, on the plate or in the pocket.</param>
    /// <param name="dx">How far the outline has been moved (the pocket's: 8 and 5).</param>
    internal static double Expected(Edge spline, bool round, double r, bool all, double dx = 0, double dy = 0)
    {
        var c = spline.Curve!;
        const int n = 40000;
        // (The outline runs anticlockwise, the spline from its corner at y = 0 to the one at y = 20: the inside is on
        // the left going that way.)
        bool forward = c.At(spline.T0).Y < c.At(spline.T1).Y;
        // The spline at a parameter: the point, the direction to the inside, the speed and the curvature.
        (Vec2d P, Vec2d N, double Speed, double K) At(double t)
        {
            Vec3d p = c.At(t), d1 = c.Deriv(t), d2 = c.Deriv2(t);
            double speed = Math.Sqrt(d1.X * d1.X + d1.Y * d1.Y);
            return (new Vec2d(p.X - dx, p.Y - dy), new Vec2d(-d1.Y, d1.X) / speed * (forward ? 1 : -1), speed, (d1.X * d2.Y - d1.Y * d2.X) / (speed * speed * speed) * (forward ? 1 : -1));
        }
        // From a point of the spline (or of its straight run-on) inwards: between which distances the strip counts.
        (double From, double To) Reach(Vec2d p, Vec2d normal)
        {
            double from = 0, to = r;
            if (all)
            {
                // All round: as far as the place that is as near one of the three straight sides as it is to the
                // spline. (How much nearer the spline is than the sides only ever falls, going inwards.)
                double Spare(double d) { var q = p + normal * d; return Math.Min(Math.Min(Far(q, P(0, 0), P(40, 0)), Far(q, P(40, 20), P(0, 20))), Far(q, P(0, 20), P(0, 0))) - d; }
                if (Spare(r) >= -1e-12) return (0, r);
                double near = 0, far = r;
                for (int i = 0; i < 60; i++) { double mid = 0.5 * (near + far); if (Spare(mid) >= 0) near = mid; else far = mid; }
                return (0, near);
            }
            foreach (var (height, sign) in new[] { (0.0, 1.0), (20.0, -1.0) })
            {
                double gap = (p.Y - height) * sign, turn = normal.Y * sign;
                // Alone: where it is inside the body, between the two long sides
                if (Math.Abs(turn) < 1e-14) { if (gap < 0) to = 0; continue; }
                if (turn > 0) from = Math.Max(from, -gap / turn); else to = Math.Min(to, -gap / turn);
            }
            if (!all)
            {
                // and short of the far end, x = 0 (a run that leaves its corner at three degrees gets that far).
                if (Math.Abs(normal.X) < 1e-14) { if (p.X < 0) to = 0; }
                else if (normal.X > 0) from = Math.Max(from, -p.X / normal.X);
                else to = Math.Min(to, -p.X / normal.X);
            }
            return (from, Math.Max(from, to));
        }
        double total = 0, sum = 0;
        for (int i = 0; i <= n; i++)
        {
            var (p, normal, speed, k) = At(spline.T0 + (spline.T1 - spline.T0) * i / n);
            var (from, to) = Reach(p, normal);
            sum += Section(round, r, from, to, k) * speed * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
        }
        total += sum * (spline.T1 - spline.T0) / n / 3;
        if (!all)
        {
            // The straight runs past the two ends, as far as any of the strip is still inside the body.
            foreach (double t in new[] { spline.T0, spline.T1 })
            {
                var (p, normal, speed, _) = At(t);
                var d1 = c.Deriv(t);
                var away = new Vec2d(d1.X, d1.Y) / speed * (t == spline.T0 ? -1 : 1);
                double far = 200 * r;
                sum = 0;
                for (int i = 0; i <= n; i++)
                {
                    var (from, to) = Reach(p + away * (far * i / n), normal);
                    sum += Section(round, r, from, to, 0) * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
                }
                total += sum * far / n / 3;
            }
            return total;
        }
        // All round: the three straight edges as well, each a full strip less what its two corners take. At a square
        // corner between two straight edges the strip reaches in as far as it is from the corner.
        double whole = Section(round, r, 0, r, 0);
        total += whole * (40 + 20 + 40);
        sum = 0;
        for (int i = 0; i <= n; i++) sum += (whole - Section(round, r, 0, r * i / n, 0)) * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
        total -= 4 * sum * r / n / 3;
        // Next to the spline a long side's strip reaches in as far as the places that are as near the spline as the
        // side. Those are found from the spline (the same places as above), each with where along the side it
        // stands, and what the strip is short of there is summed along the side.
        foreach (var (height, sign, start) in new[] { (0.0, 1.0, true), (20.0, -1.0, false) })
        {
            // Where the spline leaves this corner beyond the long side's line, the side's strip is whole to its
            // end, and between it and the spline's strip is the wedge: each bit of it at its distance from the
            // corner, through the angle the outline turns back by.
            var d1 = c.Deriv(start == forward ? spline.T0 : spline.T1);
            var leaving = new Vec2d(d1.X, d1.Y) * (start == forward ? 1 : -1);
            if (leaving.Y * sign < 0)
            {
                total += Math.Atan2(-leaving.Y * sign, leaving.X) * (Section(round, r, 0, r, 0) - Section(round, r, 0, r, 1));
                continue;
            }
            double last = double.NaN, lastLack = 0, lack = 0;
            for (int i = 0; i <= 4 * n; i++)
            {
                var (p, normal, _, _) = At(start == forward ? spline.T0 + (spline.T1 - spline.T0) * i / (4.0 * n) : spline.T1 - (spline.T1 - spline.T0) * i / (4.0 * n));
                double gap = (p.Y - height) * sign, turn = normal.Y * sign, d = turn < 1 - 1e-14 ? gap / (1 - turn) : double.MaxValue;
                if (d >= r && i > 0) break;
                double x = p.X + normal.X * d, missing = whole - Section(round, r, 0, Math.Min(d, r), 0);
                if (!double.IsNaN(last)) lack += 0.5 * (missing + lastLack) * Math.Abs(x - last);
                (last, lastLack) = (x, missing);
            }
            total -= lack;
        }
        return total;
    }

    /// <summary>How far a point is from a straight side.</summary>
    private static double Far(Vec2d q, Vec2d a, Vec2d b)
    {
        var along = b - a;
        double reach = Math.Clamp(Vec2d.Dot(q - a, along) / Vec2d.Dot(along, along), 0, 1);
        return (q - (a + along * reach)).Length;
    }

    /// <summary>The body is sound, saves and loads as itself, and passes OpenCascade's own check where OpenCascade is there.</summary>
    /// <param name="triangles">Whether OpenCascade's own fine triangles of the body are made and measured as well (some seconds a body: asked for a third of them).</param>
    private static double Sound(Shape made, string what, OcctKernel? occ, bool triangles = false)
    {
        var b = K.Brep;
        var measured = K.Check(made, what, null, 0.02);
        double volume = measured.Volume;
        Assert.RelNear(volume, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, what + ": saved and loaded");
        if (occ == null) return volume;
        var theirs = occ.Deserialize(b.ToOpenCascade(made));
        Assert.True(occ.IsValid(theirs, out var problem), $"{what}: OpenCascade's check ({problem})");
        // That OpenCascade has been handed the same body is told from its own triangles of it: made a thousandth
        // of a millimetre fine, they enclose this kernel's volume to within a tenth of what such triangles could be
        // out by over the whole skin (nine tenths of these bodies' skin is flat), a few parts in a hundred
        // thousand, and made finer still they come closer (8849.838, 8849.847, 8849.854 for 8849.857296).
        if (triangles)
        {
            var mesh = occ.Tessellate(theirs, new TessellationOptions { LinearDeflection = 1e-3, AngularDeflection = 0.02 });
            Assert.Near(volume, mesh.Volume(), 1e-4 * measured.SurfaceArea, what + ": the volume inside OpenCascade's own triangles of the body");
        }
        // Its volume integral is not the measure. It takes a fixed number of points across each face, and on a
        // round through a spline's many arcs, or one whose bend changes at a stroke where the edge ends, that is
        // right to two digits at worst and four at best: the round of 2 along the fitted steep bulge it puts at
        // 8868.014 where the exact figure, and this kernel's, is 8849.857. Its adaptive integral,
        // VolumePropertiesGK, gives 8849.857296 for that same handed-over body, and this kernel's figure to ten
        // digits for most of these bodies; for a few it is out in the sixth digit. The wrapper uses the plain one,
        // which is held here to no more than it can do.
        Assert.RelNear(volume, occ.MassProperties(theirs).Volume, 5e-3, what + ": OpenCascade's volume integral of the same body");
        return volume;
    }

    [Test]
    public static void ASplineEdgeAloneRunsOutAtBothEnds()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        foreach (var (name, spline) in Splines())
        {
            var plate = Plate(spline);
            var top = BlendCases.Pick(plate, m => Near(m.Z, 10) && m.X > 40.5);
            Assert.Equal(1, top.Count, name + ": the spline's top edge");
            var edge = ((BrepShape)plate).Edges()[top[0]];
            double whole = b.MassProperties(plate).Volume;
            foreach (bool round in new[] { true, false })
                // (The fitted wavy one bends towards the inside in a radius of 1.1: see the last test.)
                foreach (double size in name == "fitted, wavy" ? new[] { 0.5, 0.8 } : new[] { 1.0, 2.0 })
                {
                    string what = $"{name}, {(round ? "round" : "chamfer")} {size}";
                    // (At three degrees a round of 2 leaves the long side 39.5 along it, at the plate's far end: see the last test.)
                    if (name.Contains("3 degrees") && round && size == 2) continue;
                    var made = round ? b.Fillet(plate, top, size) : b.Chamfer(plate, top, size);
                    Assert.RelNear(whole - Expected(edge, round, size, false), Sound(made, what, occ, triangles: size <= 1 && round), 1e-8, what);
                    Assert.Equal(7, b.FaceCount(made), what + ": one face more");
                }
        }
    }

    [Test]
    public static void AllRoundTheTopTheRoundsMeetAtTheSharpCorners()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        foreach (var (name, spline) in Splines())
        {
            var plate = Plate(spline);
            var top = BlendCases.Pick(plate, m => Near(m.Z, 10));
            Assert.Equal(4, top.Count, name + ": the top's edges");
            var edge = ((BrepShape)plate).Edges()[BlendCases.Pick(plate, m => Near(m.Z, 10) && m.X > 40.5)[0]];
            double whole = b.MassProperties(plate).Volume;
            double size = name == "fitted, wavy" ? 0.5 : 1;
            foreach (bool round in new[] { true, false })
            {
                string what = $"{name}, all round, {(round ? "round" : "chamfer")} {size}";
                var made = round ? b.Fillet(plate, top, size) : b.Chamfer(plate, top, size);
                Assert.RelNear(whole - Expected(edge, round, size, true), Sound(made, what, occ, triangles: !round), 1e-8, what);
                Assert.Equal(10, b.FaceCount(made), what + ": a face for each edge");
            }
        }
    }

    [Test]
    public static void InsideEdgesOfAPocketWithSuchASpline()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        foreach (var (name, spline) in Splines().Where(x => x.Name.Contains("27 degrees") || x.Name.Contains("8 degrees") || x.Name.Contains("tight")))
        {
            var pocket = Pocket(spline);
            double whole = b.MassProperties(pocket).Volume;
            // The floor's edge along the spline, alone: an inside edge, and the round puts on what a round takes
            // off the same outline's outside edge.
            var floor = BlendCases.Pick(pocket, m => Near(m.Z, 4) && m.X > 48.5);
            Assert.Equal(1, floor.Count, name + ": the floor's edge along the spline");
            var edge = ((BrepShape)pocket).Edges()[floor[0]];
            foreach (bool round in new[] { true, false })
            {
                string what = $"pocket, {name}, floor, {(round ? "round" : "chamfer")} 1";
                var made = round ? b.Fillet(pocket, floor, 1) : b.Chamfer(pocket, floor, 1);
                Assert.RelNear(whole + Expected(edge, round, 1, false, 8, 5), Sound(made, what, occ), 1e-8, what);
            }
            // All round the floor.
            var all = BlendCases.Pick(pocket, m => Near(m.Z, 4));
            Assert.Equal(4, all.Count);
            Assert.RelNear(whole + Expected(edge, true, 1, true, 8, 5), Sound(b.Fillet(pocket, all, 1), $"pocket, {name}, all round its floor", occ), 1e-8, name + ": all round the floor");
            // All round the mouth, where the round turns the two sharp corners (TurnTests): the strip's cross-section
            // goes once round the outline on its outer side, so what it takes is that cross-section times the
            // outline's length, and its moment about the outline times one full turn, however the outline bends.
            var mouth = BlendCases.Pick(pocket, m => Near(m.Z, 10) && m.X > 7.9 && m.X < 62 && m.Y > 4.9 && m.Y < 25.1);
            Assert.Equal(4, mouth.Count);
            double length = 100;
            for (int i = 0; i < 40000; i++) length += Vec3d.Distance(edge.At(edge.T0 + (edge.T1 - edge.T0) * i / 40000), edge.At(edge.T0 + (edge.T1 - edge.T0) * (i + 1) / 40000));
            double moment = Section(true, 1, 0, 1, 0) - Section(true, 1, 0, 1, 1);
            Assert.RelNear(whole - Section(true, 1, 0, 1, 0) * length - 2 * Math.PI * moment, Sound(b.Fillet(pocket, mouth, 1), $"pocket, {name}, all round its mouth", occ), 1e-8, name + ": all round the mouth");
        }
    }

    [Test]
    public static void WhatDoesNotFitIsRefusedInWords()
    {
        var b = K.Brep;
        var splines = Splines().ToDictionary(x => x.Name, x => x.Spline);
        // At three degrees a round of 2 runs 39.5 along the long side before it is clear of it, and only just
        // reaches round the plate's far corner onto its end face. Not followed.
        var shallow = Plate(splines["leaves at 3 degrees"]);
        var refused = Assert.Throws<KernelException>(() => b.Fillet(shallow, BlendCases.Pick(shallow, m => Near(m.Z, 10) && m.X > 40.5), 2));
        Assert.True(refused.Message.Contains("cannot round here yet"), refused.Message);
        // (A larger one runs right off the far end, and is made.)
        Assert.Equal(7, b.FaceCount(b.Fillet(shallow, BlendCases.Pick(shallow, m => Near(m.Z, 10) && m.X > 40.5), 3)));
        // A ball larger than the spline's tightest bend cannot touch the side all the way along.
        var tight = Plate(splines["leaves in a tight bend"]);
        var large = Assert.Throws<KernelException>(() => b.Fillet(tight, BlendCases.Pick(tight, m => Near(m.Z, 10) && m.X > 40.5), 8));
        Assert.True(large.Message.Contains("does not fit") || large.Message.Contains("cannot round"), large.Message);
        // The fitted wavy spline bends towards the inside in a radius of 1.1 on its way: a round or chamfer of 2
        // would fold over itself there.
        var wavy = Plate(splines["fitted, wavy"]);
        var edge = BlendCases.Pick(wavy, m => Near(m.Z, 10) && m.X > 40.5);
        Assert.True(Assert.Throws<KernelException>(() => b.Fillet(wavy, edge, 2)).Message.Contains("does not fit"), "the round of 2");
        Assert.True(Assert.Throws<KernelException>(() => b.Chamfer(wavy, edge, 2)).Message.Contains("does not fit"), "the chamfer of 2");
    }

    [Test]
    public static void AFittedSplineThatOvershootsItsCornerIsTurnedRound()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        foreach (var (name, spline) in Overshooting())
        {
            var plate = Plate(spline);
            var top = BlendCases.Pick(plate, m => Near(m.Z, 10));
            Assert.Equal(4, top.Count, name + ": the top's edges");
            var alone = BlendCases.Pick(plate, m => Near(m.Z, 10) && m.X > 40.5);
            Assert.Equal(1, alone.Count, name + ": the spline's top edge");
            var edge = ((BrepShape)plate).Edges()[alone[0]];
            double whole = b.MassProperties(plate).Volume;
            // Rounded all round the top, the round goes round each of the two corners where the spline has swung
            // out past the long side: the ball swings round the upright edge there, which is an inside edge, through
            // the few degrees the outline turns back by (TurnTests). What that takes off has its exact figure like
            // the rest: the wedge between the two strips, each bit of it at its distance from the corner.
            string what = $"{name}, all round, round 1";
            var made = b.Fillet(plate, top, 1);
            Assert.RelNear(whole - Expected(edge, true, 1, true), Sound(made, what, occ, triangles: true), 1e-8, what);
            Assert.Equal(12, b.FaceCount(made), what + ": a face for each edge, and one for each of the two turns");
            // Not yet: the spline's edge alone (the round would have to end at a corner it could turn, running
            // out over the long side carried on, which it meets at a few degrees), and chamfers there, which do
            // not turn.
            var refused = Assert.Throws<KernelException>(() => b.Fillet(plate, alone, 1));
            Assert.True(refused.Message.Contains("cannot round here yet"), refused.Message);
            refused = Assert.Throws<KernelException>(() => b.Chamfer(plate, top, 1));
            Assert.True(refused.Message.Contains("cannot chamfer here yet"), refused.Message);
        }
    }
}
