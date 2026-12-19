using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Bodies as files from other programs leave them, handed to OpenCascade (which the default kernel does for any
/// operation the Tarazed kernel does not do on a body yet). Each is built here by hand from a box, one edge of which
/// is replaced by what such a file has there, so that the case is the one meant and nothing else: an edge that
/// runs a hair beside one of its faces, an arc that a flat face sees edge-on, a boundary that passes one corner
/// twice. OpenCascade has to take each as a valid solid of the box's volume.
/// </summary>
public static class HandOverTests
{
    private static readonly BrepKernel B = K.Brep;

    /// <summary>
    /// The box 10 × 20 × 30 with one of its edges replaced: the edge between the two faces found by
    /// <paramref name="first"/> and <paramref name="second"/> (by their outward normals) is made again by
    /// <paramref name="curve"/> from its two corners and the direction, square to the edge, that lies in the first
    /// face and points into it. Its trace on each face is the curve laid flat on that face's plane.
    /// </summary>
    private static BrepShape BoxWithAnEdge(Vec3d first, Vec3d second, double slack, Func<Vec3d, Vec3d, Vec3d, (Curve3 Curve, double T0, double T1)> curve)
    {
        var box = (BrepShape)B.Box(Frame3d.XY, 10, 20, 30);
        var faces = box.Solids[0].Faces;
        Face Find(Vec3d n) => faces.Single(f => Vec3d.Distance(f.Outward(f.Loops[0].Coedges[0].UvStart.X, f.Loops[0].Coedges[0].UvStart.Y), n) < 1e-9);
        Face f1 = Find(first), f2 = Find(second);
        var old = f1.Loops[0].Coedges.Select(c => c.Edge).Single(e => f2.Loops[0].Coedges.Any(c => ReferenceEquals(c.Edge, e)));
        var along = (old.V1.P - old.V0.P).Normalized();
        // Into the first face: square to the edge, in that face's plane, away from the second face.
        var into = -second;
        var (made, t0, t1) = curve(old.V0.P, old.V1.P, into);
        Assert.Near(0, Vec3d.Distance(made.At(t0), old.V0.P), 1e-12, "the new edge starts at its corner");
        Assert.Near(0, Vec3d.Distance(made.At(t1), old.V1.P), 1e-12, "the new edge ends at its corner");
        var edge = new Edge(made, t0, t1, old.V0, old.V1, slack);
        Face Again(Face f) => new Face(f.Surface, f.Sense, f.Loops.Select(l => new Loop(l.Coedges.Select(c =>
            ReferenceEquals(c.Edge, old) ? new Coedge(edge, c.Forward, Make.OnPlane((PlaneSurface)f.Surface, made)) : c))));
        var shape = new BrepShape(B, new[] { new Solid(faces.Select(f => ReferenceEquals(f, f1) || ReferenceEquals(f, f2) ? Again(f) : f)) });
        Assert.True(B.IsValid(shape, out var problem), "the box with its edge replaced is a valid solid here: " + problem);
        return shape;
    }

    private static void TakenByOpenCascade(string what, BrepShape shape, double volume, double within)
    {
        if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) { Assert.Skip("OpenCascade is not available"); return; }
        using (occ)
        {
            var theirs = occ.Deserialize(B.ToOpenCascade(shape));
            Assert.True(occ.IsValid(theirs, out var problem), $"{what}, handed to OpenCascade: {problem}");
            Assert.RelNear(volume, occ.MassProperties(theirs).Volume, within, what + ": as OpenCascade measures it");
            Assert.RelNear(volume, occ.Tessellate(theirs, new TessellationOptions { LinearDeflection = 0.005, AngularDeflection = 0.05 }).Volume(), Math.Max(within, 1e-3), what + ": as OpenCascade draws it");
            Assert.Equal(6, occ.FaceCount(theirs), what + ": six faces");
        }
    }

    /// <summary>
    /// An edge within this kernel's tolerance of its face and outside OpenCascade's usual one. This kernel asks a
    /// ten-millionth of the body's size (3.7e-6 mm on this box); what is handed over used to be declared exact to
    /// 1e-7 mm whatever it was. The top front edge of the box bows 6e-7 mm into the top face: nothing to this
    /// kernel, an invalid solid to OpenCascade unless the edge is declared as loose as it is.
    /// </summary>
    [Test]
    public static void AnEdgeAHairBesideItsFaceIsDeclaredAsLooseAsItIs()
    {
        // A cubic from corner to corner whose two inner control points stand 8e-7 off the straight line: it bows
        // three quarters of that, 6e-7, at its middle.
        var shape = BoxWithAnEdge(Vec3d.UnitZ, -Vec3d.UnitY, 0, (a, b, into) =>
            (new BSpline3(3, new double[] { 0, 0, 0, 0, 1, 1, 1, 1 }, new[] { a, Vec3d.Lerp(a, b, 1.0 / 3) + into * 8e-7, Vec3d.Lerp(a, b, 2.0 / 3) + into * 8e-7, b }), 0, 1));
        Assert.Equal(0, shape.Edges().Count(e => e.Slack > 0), "no edge is counted as loose here");
        TakenByOpenCascade("a box with an edge 6e-7 beside its face", shape, 6000, 1e-6);
    }

    /// <summary>
    /// An arc that a flat face sees edge-on. Files have these where two faces do not quite meet and the edge the
    /// file gives is kept: here the top front edge of the box is an arc in the top face's plane, bowing a hundredth
    /// of a millimetre into it. On the top face its trace is a proper arc. On the front face, which stands square
    /// to the arc's plane, the trace runs out along a line and back: an "ellipse" with both axes one way.
    /// OpenCascade cannot make that ellipse; its reader then left the record out without a word and took every
    /// later trace in the body for the one before it. Such a trace is now handed over as a spline.
    /// </summary>
    [Test]
    public static void AnArcSeenEdgeOnIsHandedOverAsASpline()
    {
        const double bow = 0.01;
        var shape = BoxWithAnEdge(Vec3d.UnitZ, -Vec3d.UnitY, 2 * bow, (a, b, into) =>
        {
            // The circle through both corners that stands `bow` off the straight line at the middle: its radius
            // from the half-length h, R = (h² + bow²) / (2·bow), its middle R − bow behind the line.
            double h = 0.5 * Vec3d.Distance(a, b), r = (h * h + bow * bow) / (2 * bow), half = Math.Asin(h / r);
            var dir = (b - a).Normalized();
            return (new Ellipse3(Vec3d.Lerp(a, b, 0.5) - into * (r - bow), into * r, dir * r), -half, half);
        });
        Assert.Equal(1, shape.Edges().Count(e => e.Slack > 0), "the arc is kept beside the front face");
        // (The arc lies in the top face's own plane, so both faces are as flat as they were and the box encloses
        // what it did; the top face is short of the front one by a sliver a hundredth wide, which is the slack.)
        TakenByOpenCascade("a box with an arc for an edge", shape, 6000, 1e-4);
    }

    /// <summary>
    /// A boundary that passes one corner twice. The end face of a tube (outside radius 9.5, bore 8.5) with a flat
    /// cut down to it along the chord at y = 8.5, which touches the bore's rim at one point, (0, 8.5). Files write
    /// such a face with one boundary: round the outside to the chord, along the chord to that corner, round the
    /// bore, and on along the chord. This kernel takes it so; OpenCascade's checker calls a wire that passes a
    /// corner twice wrongly oriented and the solid invalid. Handed over, the bore's rim is a ring of its own. The
    /// side of a cylinder also comes back to a corner (its seam is run along twice), but at another place on the
    /// surface each time: that stays one ring.
    /// </summary>
    [Test]
    public static void ABoundaryThatPassesACornerTwiceIsHandedOverAsTwoRings()
    {
        double c = Math.Sqrt(9.5 * 9.5 - 8.5 * 8.5);
        var plane = new PlaneSurface(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY);
        Vertex touch = new(new Vec3d(0, 8.5, 0)), right = new(new Vec3d(c, 8.5, 0)), left = new(new Vec3d(-c, 8.5, 0));
        // The outside from the chord's left end round underneath to its right end: counter-clockwise, the face inside it.
        double from = Math.Atan2(8.5, -c), to = Math.Atan2(8.5, c) + 2 * Math.PI;
        var outside = new Edge(new Ellipse3(Vec3d.Zero, Vec3d.UnitX * 9.5, Vec3d.UnitY * 9.5), from, to, left, right);
        var chordIn = new Edge(new Line3(right.P, -Vec3d.UnitX), 0, c, right, touch);
        var chordOut = new Edge(new Line3(touch.P, -Vec3d.UnitX), 0, c, touch, left);
        // The bore's rim, from the corner once round and back to it (run backwards by the loop: clockwise, the face outside it).
        var rim = new Edge(new Ellipse3(Vec3d.Zero, Vec3d.UnitY * 8.5, -Vec3d.UnitX * 8.5), 0, 2 * Math.PI, touch, touch);
        Coedge On(Edge e, bool forward) => new(e, forward, Make.OnPlane(plane, e.Curve!));
        var loop = new Loop(new[] { On(outside, true), On(chordIn, true), On(rim, false), On(chordOut, true) });
        Assert.Near(0, Vec3d.Distance(rim.At(0), touch.P), 1e-12, "the rim starts at the corner");
        // (What the loop encloses: the ring below the chord. The whole ring, less the piece of the outer circle
        // beyond the chord, r²·acos(d/r) − d·√(r² − d²).)
        double beyond = 9.5 * 9.5 * Math.Acos(8.5 / 9.5) - 8.5 * c;
        Assert.RelNear(Math.PI * (9.5 * 9.5 - 8.5 * 8.5) - beyond, loop.UvArea(), 1e-6, "the face the one boundary goes round");

        var rings = OcctText.Rings(loop);
        Assert.Equal(2, rings.Count, "two rings");
        Assert.True(rings[0].Select(x => x.Edge).SequenceEqual(new[] { outside, chordIn, chordOut }), "the outline: the outside and the chord's two halves");
        Assert.True(rings[1].Count == 1 && ReferenceEquals(rings[1][0].Edge, rim) && !rings[1][0].Forward, "the bore's rim on its own, still run clockwise");

        // Not everything that comes back to a corner is a hole. A speck of a closed edge at the corner, a
        // hundredth of a micron across (files have them), stays in the one ring; so does a lobe of the face itself
        // that hangs on at the corner: a ring of radius 1 above the chord, run the same way round as the outline.
        var speck = new Edge(new Ellipse3(touch.P - Vec3d.UnitY * 1e-5, Vec3d.UnitY * 1e-5, -Vec3d.UnitX * 1e-5), 0, 2 * Math.PI, touch, touch);
        Assert.Equal(1, OcctText.Rings(new Loop(new[] { On(outside, true), On(chordIn, true), On(speck, false), On(chordOut, true) })).Count, "a speck at the corner is no ring of its own");
        var lobe = new Edge(new Ellipse3(touch.P + Vec3d.UnitY, -Vec3d.UnitY, Vec3d.UnitX), 0, 2 * Math.PI, touch, touch);
        Assert.Near(0, Vec3d.Distance(lobe.At(0), touch.P), 1e-12, "the lobe starts at the corner");
        Assert.Equal(1, OcctText.Rings(new Loop(new[] { On(outside, true), On(chordIn, true), On(lobe, true), On(chordOut, true) })).Count, "a lobe run the same way round is part of the outline");

        // A cylinder's side and a box's faces stay as they are.
        foreach (var body in new[] { B.Cylinder(Frame3d.XY, 8, 15), B.Box(Frame3d.XY, 10, 20, 30), B.Sphere(Vec3d.Zero, 5), B.Cone(Frame3d.XY, 5, 0, 8) })
            foreach (var f in ((BrepShape)body).Solids[0].Faces)
                foreach (var l in f.Loops)
                {
                    var same = OcctText.Rings(l);
                    Assert.True(same.Count == 1 && same[0].SequenceEqual(l.Coedges), $"a loop of a {f.Surface.GetType().Name} face is one ring");
                }
    }
    /// <summary>
    /// A spline surface carried on past its last lines is the same surface: the same point and the same
    /// directions at every (u, v), inside its old range and beyond it (where the old one gives its end pieces
    /// carried on, and the new one has them inside its range). A patch of degree 3 by 2 with a knot inside each
    /// way, plain and weighted; and a spline curve likewise.
    /// </summary>
    [Test]
    public static void ASplineCarriedOnPastItsEndsIsTheSameSpline()
    {
        var poles = new Vec3d[5, 4]; var weights = new double[5, 4];
        for (int i = 0; i < 5; i++)
            for (int j = 0; j < 4; j++)
            {
                poles[i, j] = new Vec3d(3 * i + 0.4 * j * j, 2.5 * j - 0.3 * i, Math.Sin(0.9 * i) * 2 + Math.Cos(1.3 * j) + 0.2 * i * j);
                weights[i, j] = 1 + 0.04 * ((i * 3 + j * 5) % 4);
            }
        double[] uKnots = { 0, 0, 0, 0, 0.4, 1, 1, 1, 1 }, vKnots = { 2, 2, 2, 3.5, 5, 5, 5 };
        foreach (bool weighted in new[] { false, true })
        {
            string what = weighted ? "a weighted patch" : "a patch";
            var patch = new BSplineSurface(3, 2, uKnots, vKnots, poles, weighted ? weights : null);
            Assert.True(ReferenceEquals(patch, patch.Extended(0.1, 0.9, 2.5, 4)), what + ": asked no further than it goes, it is itself");
            var more = patch.Extended(-0.2, 1.3, 1.6, 5.5) ?? throw new Exception(what + ": not carried on");
            Assert.Near(-0.2, more.UFirst, 0, what + ": from"); Assert.Near(1.3, more.ULast, 0, what + ": to");
            Assert.Near(1.6, more.VFirst, 0, what + ": from"); Assert.Near(5.5, more.VLast, 0, what + ": to");
            Assert.Equal(weighted, more.Weights != null, what + ": weighted as it was");
            double worst = 0, slope = 0, bend = 0;
            for (int i = 0; i <= 30; i++)
                for (int j = 0; j <= 30; j++)
                {
                    double u = -0.2 + 1.5 * i / 30, v = 1.6 + 3.9 * j / 30;
                    patch.Eval2(u, v, out var p, out var pu, out var pv, out var puu, out var puv, out var pvv);
                    more.Eval2(u, v, out var q, out var qu, out var qv, out var quu, out var quv, out var qvv);
                    worst = Math.Max(worst, Vec3d.Distance(p, q));
                    slope = Math.Max(slope, Math.Max(Vec3d.Distance(pu, qu), Vec3d.Distance(pv, qv)));
                    bend = Math.Max(bend, Math.Max(Vec3d.Distance(puu, quu), Math.Max(Vec3d.Distance(puv, quv), Vec3d.Distance(pvv, qvv))));
                }
            Assert.Near(0, worst, 1e-11, what + ": the same points, inside and beyond");
            Assert.Near(0, slope, 1e-10, what + ": the same directions");
            Assert.Near(0, bend, 1e-9, what + ": the same bend");
            // One way only: the other direction's knots and its number of control points stay as they were.
            var wider = patch.Extended(-0.2, 1, 2, 5)!;
            Assert.True(wider.VKnots.SequenceEqual(vKnots) && wider.UFirst == -0.2 && wider.ULast == 1, what + ": carried on at one end of u only");
            Assert.Near(0, Vec3d.Distance(patch.At(-0.15, 4.1), wider.At(-0.15, 4.1)), 1e-11, what + ": and the same there");
        }

        // Weights that would not stay positive that far out: not carried on (another program wants them positive).
        var uneven = (double[,])weights.Clone();
        uneven[0, 1] = 6; uneven[1, 1] = 0.2;
        Assert.True(new BSplineSurface(3, 2, uKnots, vKnots, poles, uneven).Extended(-0.9, 1, 2, 5) == null, "weights that turn negative beyond the end: not carried on");

        // A surface that closes on itself in u has no end that way to carry on from.
        var ring = new Vec3d[5, 2];
        for (int i = 0; i < 5; i++) { double a = MathX.TwoPi * (i % 4) / 4; ring[i, 0] = new Vec3d(Math.Cos(a), Math.Sin(a), 0); ring[i, 1] = new Vec3d(Math.Cos(a), Math.Sin(a), 3); }
        var tube = new BSplineSurface(2, 1, new double[] { 0, 0, 0, 1, 2, 3, 3, 3 }, new double[] { 0, 0, 1, 1 }, ring);
        Assert.True(tube.UClosed, "the tube closes");
        Assert.True(tube.Extended(-0.5, 3, 0, 1) == null, "a closed direction is not carried on");
        Assert.Near(0, Vec3d.Distance(tube.At(1.3, 1.4), tube.Extended(0, 3, -0.2, 1.5)!.At(1.3, 1.4)), 1e-12, "the other direction is");

        var curve = new BSpline3(3, new double[] { 1, 1, 1, 1, 2, 2.5, 4, 4, 4, 4 }, new[] { new Vec3d(0, 0, 0), new Vec3d(2, 3, 1), new Vec3d(5, 1, -1), new Vec3d(7, 4, 2), new Vec3d(9, 0, 0), new Vec3d(12, 2, 1) },
            new[] { 1, 1.2, 0.9, 1.4, 1, 1.1 });
        var longer = curve.Extended(0.6, 4.5)!;
        Assert.True(longer.First == 0.6 && longer.Last == 4.5 && ReferenceEquals(curve.Extended(1.5, 3), curve), "a curve: its new ends");
        for (int i = 0; i <= 40; i++)
        {
            double t = 0.6 + 3.9 * i / 40;
            Assert.Near(0, Vec3d.Distance(curve.At(t), longer.At(t)), 1e-11, $"a curve: the same point at {t}");
            Assert.Near(0, Vec3d.Distance(curve.Deriv(t), longer.Deriv(t)), 1e-10, $"a curve: the same direction at {t}");
        }
    }

    /// <summary>
    /// The trace of an edge that lies a hair beside its face, turned into a spline for another program. A circle
    /// 3 thousandths of a millimetre outside a ball of radius 10 (as a file's edge may be, kept where the file has
    /// it): its trace in the ball's longitude and latitude is a smooth curve, and a few dozen cubic pieces follow
    /// it to 1e-7 mm. (Built on slopes worked out as if the edge lay on the ball, which are a part in three
    /// thousand off for this one, no number of pieces did: it went out as the most there can be, 2048 pieces and
    /// six thousand control points.)
    /// </summary>
    [Test]
    public static void TheTraceOfAnEdgeBesideItsFaceTakesFewPieces()
    {
        var ball = new SphereSurface(Vec3d.Zero, new Vec3d(10, 0, 0), new Vec3d(0, 10, 0), new Vec3d(0, 0, 10));
        var towards = new Vec3d(0.6, 0.7, 0.39).Normalized();
        var a = Vec3d.Cross(towards, Vec3d.UnitZ).Normalized(); var b = Vec3d.Cross(towards, a);
        foreach (double beside in new[] { 0.0, 0.003 })
        {
            string what = beside == 0 ? "an edge on its face" : "an edge beside its face";
            double far = 10 + beside, r = Math.Sqrt(far * far - 36);
            var circle = new Ellipse3(towards * 6, a * r, b * r);
            var trace = new ProjectedCurve2(ball, circle, 0.3, 2.9, ball.Inverse(circle.At(1.6), new Vec2d(double.NaN, double.NaN)));
            var spline = trace.ToSpline(1e-7);
            double worst = 0;
            for (int i = 0; i <= 500; i++)
            {
                double t = 0.3 + 2.6 * i / 500;
                Vec2d uv = spline.At(t), exact = trace.At(t);
                worst = Math.Max(worst, Vec3d.Distance(ball.At(uv.X, uv.Y), ball.At(exact.X, exact.Y)));
                Assert.Near(beside, Vec3d.Distance(ball.At(exact.X, exact.Y), circle.At(t)), 1e-9, what + ": the trace is the foot of the edge on the ball");
            }
            Assert.True(worst <= 1.2e-7, $"{what}: the spline follows the trace ({worst:G3} mm off)");
            Assert.True(spline.Curve.Poles.Length <= 400, $"{what}: {spline.Curve.Poles.Length} control points");
        }
    }
    /// <summary>
    /// A curve written with more knots than it needs is written with fewer, and is the same curve. A cubic
    /// through five points, carried on at both ends the way this kernel does before it moves a face off it (a
    /// piece that matches the end's direction and bend, joined at a knot written three times: "a corner may be
    /// here", and there is none): thinned, no inner knot is written more than once. A curve that does have a
    /// corner keeps the knots that say so.
    /// </summary>
    [Test]
    public static void AKnotACurveDoesNotNeedIsWrittenLessOften()
    {
        var curve = BSpline3.From(SplineSeg2d.Interpolate(new[] { new Vec2d(40, 20), new Vec2d(30, 26), new Vec2d(20, 21), new Vec2d(10, 27), new Vec2d(0, 20) }), q => new Vec3d(q.X, q.Y, 0));
        var carried = Retarget.Carried(curve, 3) ?? throw new Exception("not carried on");
        Assert.Equal(3, carried.DeepestKnot, "carried on: its old ends are knots written three times");
        var thin = carried.Smoothest();
        Assert.True(thin.DeepestKnot == 1, $"thinned: no inner knot more than once (deepest {thin.DeepestKnot})");
        Assert.Equal(carried.Poles.Length - 4, thin.Poles.Length, "two knots fewer at each old end");
        Assert.True(thin.First == carried.First && thin.Last == carried.Last, "from the same start to the same end");
        for (int i = 0; i <= 400; i++)
        {
            double t = carried.First + (carried.Last - carried.First) * i / 400;
            Assert.Near(0, Vec3d.Distance(carried.At(t), thin.At(t)), 1e-11, $"the same point at {t}");
            Assert.Near(0, Vec3d.Distance(carried.Deriv(t), thin.Deriv(t)), 1e-9, $"the same direction at {t}");
        }
        Assert.True(ReferenceEquals(curve.Smoothest(), curve), "a curve with nothing to spare is itself");

        // Two straight runs that meet in a corner, as one cubic: the knot at the corner is needed, all three times.
        var bent = new BSpline3(3, new double[] { 0, 0, 0, 0, 1, 1, 1, 2, 2, 2, 2 }, new[] { new Vec3d(0, 0, 0), new Vec3d(1, 0, 0), new Vec3d(2, 0, 0), new Vec3d(3, 0, 0), new Vec3d(3, 1, 0), new Vec3d(3, 2, 0), new Vec3d(3, 3, 0) });
        Assert.Equal(3, bent.Smoothest().DeepestKnot, "a corner keeps its knot");
        // The same two runs in line: one straight line written as two pieces, and the knot goes altogether or stays once.
        var straight = new BSpline3(3, new double[] { 0, 0, 0, 0, 1, 1, 1, 2, 2, 2, 2 }, Enumerable.Range(0, 7).Select(i => new Vec3d(i, 0.5 * i, 0)).ToArray());
        Assert.Equal(1, straight.Smoothest().DeepestKnot, "a join with no corner: written once");
    }

    /// <summary>
    /// Asked where a point of it lies, an offset surface that has passed through its basis's centres of curvature
    /// answers with the place itself, not with one a millionth of a millimetre short of it. A tube of radius about
    /// 0.6, a spline surface closed in u (smoothly: its outline leaves and arrives in one direction, though as two
    /// different pieces), moved 1.5 towards its axis and out the far side. The points asked about lie on the line
    /// where the tube closes, where an edge of such a face usually runs, and the asking starts a little to either
    /// side of it, as following an edge does.
    /// </summary>
    /// <remarks>
    /// On such a surface the steps towards the foot of the perpendicular get no shorter by themselves (the
    /// distance to the basis has no hollow to settle into there), and across the closing line they are worked out
    /// from one piece and land on the other. On another program's file of a bottle the search stopped within what
    /// counted as near enough: a point in a few hundred came back up to 7e-7 mm off, and every edge traced on
    /// the surface showed it. It is now finished on the surface itself. (This tube is found to the last digit
    /// either way; it stands here so that it stays so. The bottle is not ours to put among the tests.)
    /// </remarks>
    [Test]
    public static void AnOffsetPastItsCentresOfCurvatureFindsItsOwnPoints()
    {
        const int round = 12;
        var poles = new Vec3d[round + 1, 3];
        for (int i = 0; i <= round; i++)
            for (int j = 0; j < 3; j++)
            {
                int k = i % round;
                double a = MathX.TwoPi * k / round, r = j == 1 ? 0.62 : 0.6;
                // (The control points next to the first stand in line with it: the outline closes without a corner.)
                var at = k == 0 ? new Vec2d(1, 0) : k == 1 ? new Vec2d(1, 0.5) : k == round - 1 ? new Vec2d(1, -0.5) : new Vec2d(Math.Cos(a), Math.Sin(a));
                poles[i, j] = new Vec3d(r * at.X, r * at.Y, 0.35 * j);
            }
        var uKnots = new List<double> { 0, 0, 0, 0 };
        for (int i = 1; i <= round - 3; i++) uKnots.Add(i);
        uKnots.AddRange(new double[] { round - 2, round - 2, round - 2, round - 2 });
        var tube = new BSplineSurface(3, 2, uKnots.ToArray(), new double[] { 0, 0, 0, 1, 1, 1 }, poles);
        Assert.True(tube.UClosed, "the tube closes on itself");
        var through = new OffsetSurface(tube, -1.5, tube.UFirst, tube.ULast, tube.VFirst, tube.VLast);
        Assert.True(through.Folds(tube.UFirst, tube.ULast, 0, 1) && !through.Creases(tube.UFirst, tube.ULast, 0, 1), "through the centres of curvature, without a crease");
        double worst = 0; int asked = 0;
        for (int j = 0; j <= 400; j++)
        {
            double v = 0.01 + 0.98 * j / 400;
            foreach (double u in new[] { tube.UFirst, tube.ULast, tube.UFirst + 3.3 })
            {
                var p = through.At(u, v);
                foreach (double step in new[] { 3e-3, -3e-3, 2e-4, -2e-4 })
                {
                    var uv = through.Inverse(p, new Vec2d(u + step, v + 0.4 * Math.Abs(step)));
                    worst = Math.Max(worst, Vec3d.Distance(through.At(uv.X, uv.Y), p));
                    asked++;
                }
            }
        }
        Assert.True(worst <= 1e-10, $"each of {asked} points found again ({worst:G3} mm off at worst)");
    }
    /// <summary>
    /// A part of a spline is a spline of its own, and so is more than the spline (its end pieces carried on):
    /// the same points and directions at the same parameters. A weighted cubic of four pieces: its middle, a
    /// stretch within one piece, and a stretch that starts before the curve and stops inside it.
    /// </summary>
    [Test]
    public static void APartOfASplineIsASplineOfItsOwn()
    {
        var curve = new BSpline3(3, new double[] { 1, 1, 1, 1, 2, 2.5, 3.5, 4, 4, 4, 4 }, new[] { new Vec3d(0, 0, 0), new Vec3d(2, 3, 1), new Vec3d(5, 1, -1), new Vec3d(7, 4, 2), new Vec3d(9, 0, 0), new Vec3d(12, 2, 1), new Vec3d(14, 5, 3) },
            new[] { 1, 1.2, 0.9, 1.4, 1, 1.1, 1.3 });
        foreach (var (a, b, knots) in new[] { (1.7, 3.8, 3), (2.6, 3.1, 0), (0.7, 2.2, 1), (1.0, 4.0, 3) })
        {
            var part = curve.Part(a, b) ?? throw new Exception($"no part from {a} to {b}");
            Assert.True(part.First == a && part.Last == b, $"{a} to {b}: its ends");
            Assert.Equal(knots + 4, part.Poles.Length, $"{a} to {b}: a control point for each knot between and four besides");
            for (int i = 0; i <= 50; i++)
            {
                double t = a + (b - a) * i / 50;
                Assert.Near(0, Vec3d.Distance(curve.At(t), part.At(t)), 1e-12, $"{a} to {b}: the same point at {t}");
                Assert.Near(0, Vec3d.Distance(curve.Deriv(t), part.Deriv(t)), 1e-10, $"{a} to {b}: the same direction at {t}");
            }
        }
    }

    /// <summary>
    /// A loft surface's spline form reaches as far as it is asked, and is the loft there. A surface of straight
    /// lines from a line to an arc (one side of a square that becomes a circle), asked for from a little before
    /// its first line to a little past its last, both ways: past the loft's ends the loft is its arc carried on
    /// round its circle and its lines carried on, and so is the form (the plain form follows the arc only between
    /// the arc's ends). The same through three sections, one of them a part of a spline, which had no spline form
    /// at all before ("cannot turn a part of a spline into a surface's edge"). And no knot of any of these
    /// forms is written as often as the form's degree: raised to one degree with the others, a curve keeps the
    /// joins it had.
    /// </summary>
    [Test]
    public static void ALoftsSplineFormReachesAsFarAsItIsAsked()
    {
        var side = new Line3(new Vec3d(-10, -10, 0), new Vec3d(20, 0, 0));
        var arc = new Ellipse3(new Vec3d(0, 0, 20), new Vec3d(6, 0, 0), new Vec3d(0, 6, 0));
        var wavy = new BSpline3(3, new double[] { 0, 0, 0, 0, 0.3, 0.55, 0.8, 1, 1, 1, 1 }, new[] { new Vec3d(-14, -9, 8), new Vec3d(-8, -12, 9), new Vec3d(-3, -8, 10), new Vec3d(2, -11, 9), new Vec3d(6, -8, 10), new Vec3d(10, -10, 11), new Vec3d(14, -9, 10) });
        var lofts = new (string Name, LoftSurface Loft, double Within)[]
        {
            ("a line to an arc", new LoftSurface(new Curve3[] { side, arc }, new[] { 0.0, 1.25 * Math.PI }, new[] { 1.0, 1.75 * Math.PI }, new[] { 0.0, 1 }, 1), 5e-9),
            ("a line, a part of a spline and an arc", new LoftSurface(new Curve3[] { side, wavy, arc }, new[] { 0.0, 0.15, 1.25 * Math.PI }, new[] { 1.0, 0.9, 1.75 * Math.PI }, new[] { 0.0, 0.45, 1 }, 2), 5e-9),
            ("two parts of one spline, the second backwards", new LoftSurface(new Curve3[] { wavy, wavy.Transformed(Mat4d.Translate(0, 3, 12)) }, new[] { 0.1, 0.95 }, new[] { 0.7, 0.4 }, new[] { 0.0, 1 }, 1), 1e-11),
        };
        foreach (var (name, loft, within) in lofts)
        {
            var plain = loft.ToSpline(2e-9, false, out _);
            var longer = loft.ToSpline(2e-9, -0.06, 1.08, -0.1, 1.15) ?? throw new Exception(name + ": no longer form");
            Assert.True(longer.UFirst == -0.06 && longer.ULast == 1.08 && longer.VFirst == -0.1 && longer.VLast == 1.15, name + ": from where to where");
            double inside = 0, beyond = 0;
            for (int i = 0; i <= 24; i++)
                for (int j = 0; j <= 24; j++)
                {
                    double u = -0.06 + 1.14 * i / 24, v = -0.1 + 1.25 * j / 24;
                    beyond = Math.Max(beyond, Vec3d.Distance(loft.At(u, v), longer.At(u, v)));
                    if (u >= 0 && u <= 1 && v >= 0 && v <= 1) inside = Math.Max(inside, Vec3d.Distance(loft.At(u, v), plain.At(u, v)));
                }
            Assert.True(inside <= within, $"{name}: the plain form is the loft between its ends ({inside:G3})");
            Assert.True(beyond <= within, $"{name}: the longer form is the loft as far as it reaches ({beyond:G3})");
            foreach (var form in new[] { plain, longer })
            {
                int deepest = 0, run = 0;
                for (int i = form.UDegree + 1; i < form.Poles.GetLength(0); i++)
                {
                    run = form.UKnots[i] == form.UKnots[i - 1] && i > form.UDegree + 1 ? run + 1 : 1;
                    deepest = Math.Max(deepest, run);
                }
                Assert.True(deepest < form.UDegree, $"{name}: no knot written as often as the degree ({deepest} of {form.UDegree})");
            }
        }
        // A loft that closes on itself in u has no end that way; along v it is carried on all the same.
        var round = new LoftSurface(new Curve3[] { new Ellipse3(Vec3d.Zero, new Vec3d(8, 0, 0), new Vec3d(0, 8, 0)), new Ellipse3(new Vec3d(0, 0, 10), new Vec3d(5, 0, 0), new Vec3d(0, 5, 0)) }, new[] { 0.0, 0 }, new[] { MathX.TwoPi, MathX.TwoPi }, new[] { 0.0, 1 }, 1);
        Assert.True(round.UClosed && round.ToSpline(2e-9, -0.1, 1, 0, 1) == null, "a closed loft is not carried on round");
        var taller = round.ToSpline(2e-9, 0, 1, -0.2, 1.3)!;
        Assert.Near(0, Vec3d.Distance(round.At(0.3, 1.25), taller.At(0.3, 1.25)), 5e-9, "a closed loft carried on past its last section");
    }
}
