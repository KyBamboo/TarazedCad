using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Helical sweeps (the groove of a thread) made by the Tarazed kernel itself, and what is cut with them: every volume is
/// compared with the figure worked out by hand.
/// </summary>
public static class HelicalTests
{
    // A groove of triangular section in the XZ plane: 0.8 wide along the axis at radius 4, coming to a point at 5.5.
    private static PlanarProfile Tooth(double along = 0) => new(Frame3d.XZ, new Region2d(new Loop2d(
        new LineSeg2d(new Vec2d(4, along - 0.4), new Vec2d(5.5, along)), new LineSeg2d(new Vec2d(5.5, along), new Vec2d(4, along + 0.4)),
        new LineSeg2d(new Vec2d(4, along + 0.4), new Vec2d(4, along - 0.4)))).Normalized());
    /// <summary>The tooth's width along the axis at a radius.</summary>
    private static double Width(double r) => 0.8 * (5.5 - r) / 1.5;
    /// <summary>The integral of a polynomial of the third degree at most from a to b (Simpson's rule is exact for those).</summary>
    private static double Sum(Func<double, double> f, double a, double b) => (b - a) / 6 * (f(a) + 4 * f(0.5 * (a + b)) + f(b));
    /// <summary>The integral of the distance from the Z axis over a polygon in the XZ plane (x the distance): what one turn about the axis sweeps, per radian.</summary>
    private static double Moment(IReadOnlyList<Vec2d> p)
    {
        double sum = 0;
        for (int i = 0; i < p.Count; i++) { Vec2d a = p[i], b = p[(i + 1) % p.Count]; sum += (a.X + b.X) * (a.X * b.Y - b.X * a.Y); }
        return Math.Abs(sum) / 6;
    }

    /// <summary>
    /// The swept body by itself: its volume is the profile's area times the way its middle travels round the axis
    /// (Pappus: the advance along the axis adds nothing), both hands, any number of turns, with sides of every kind
    /// (along the axis, straight out from it, slanting).
    /// </summary>
    [Test]
    public static void ASweptProfileHasItsExactVolume()
    {
        var b = K.Brep;
        foreach (bool left in new[] { false, true })
        {
            var s = b.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 3, left);
            string name = left ? "left-handed tooth" : "tooth";
            var m = K.Check(s, name, null, 0.02);
            Assert.RelNear(3 * MathX.TwoPi * 4.5 * 0.6, m.Volume, 1e-9, name + ": volume");
            // Six pieces of half a turn, three faces each, and the two ends.
            Assert.Equal(20, b.FaceCount(s), name + ": faces");
            var box = b.Bounds(s);
            Assert.Near(-0.4, box.Min.Z, 1e-9, name + ": starts where the profile is");
            Assert.Near(3.4, box.Max.Z, 1e-9, name + ": three turns of pitch 1 further on");
            Assert.Near(5.5, box.Max.X, 1e-8, name + ": as far out as the profile");
            Assert.RelNear(m.Volume, b.MassProperties(b.Deserialize(b.Serialize(s))).Volume, 1e-12, name + ": saved and loaded");
        }
        // A quarter turn: right-handed about +Z from the +X side goes towards +Y, left-handed towards −Y.
        var quarter = b.Bounds(b.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 0.25));
        Assert.True(quarter.Min.Y > -1e-9 && quarter.Max.Y > 5.4 && quarter.Min.X > -1e-9, "a right-handed quarter turn");
        Assert.Near(0.65, quarter.Max.Z, 1e-9, "a quarter turn rises a quarter of the pitch");
        quarter = b.Bounds(b.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 0.25, true));
        Assert.True(quarter.Max.Y < 1e-9 && quarter.Min.Y < -5.4, "a left-handed quarter turn");

        // The groove of an M8 thread as the Thread feature draws it, about an axis that lies askew: a flat at the
        // root (a piece of a cylinder), two flanks at 30°, two sides straight out, a flat outside.
        double P = 1.25, rMin = 3.3234, rMaj = 4, rOut = 4.4, wMin = P / 8, wMaj = 0.58;
        var poly = new List<Vec2d> { new(rMin, -wMin), new(rMaj + 0.06, -wMaj), new(rOut, -wMaj), new(rOut, wMaj), new(rMaj + 0.06, wMaj), new(rMin, wMin) };
        var sides = new List<Curve2d>();
        for (int i = 0; i < poly.Count; i++) sides.Add(new LineSeg2d(poly[i], poly[(i + 1) % poly.Count]));
        var start = new Vec3d(3, -2, 5); var dir = new Vec3d(1, 2, -2).Normalized();
        var frame = new Frame3d(start, Vec3d.RotateAround(dir.AnyPerpendicular().Normalized(), dir, 0.3711).Normalized(), dir);
        var groove = b.HelicalSweep(new PlanarProfile(frame, new Region2d(new Loop2d(sides)).Normalized()), new Axis3d(start, dir), P, 7.3);
        var measured = K.Check(groove, "M8 groove", null, 0.02);
        Assert.RelNear(7.3 * MathX.TwoPi * Moment(poly), measured.Volume, 1e-9, "M8 groove: volume");
        // 7.3 turns are 15 pieces; six faces each, and the two ends.
        Assert.Equal(15 * 6 + 2, b.FaceCount(groove), "M8 groove: faces");
    }

    /// <summary>
    /// A groove cut into a shaft: where its flanks pass through the shaft's side the edge is a helix of the shaft's
    /// own radius, known exactly, and what is taken out is the part of the profile inside the shaft, swept.
    /// </summary>
    [Test]
    public static void AGrooveCutIntoAShaft()
    {
        var b = K.Brep;
        // What the tooth takes out of a shaft of radius 5 for each radian it turns.
        double within = Sum(r => Width(r) * r, 4, 5);
        foreach (bool left in new[] { false, true })
        {
            string name = left ? "left-handed groove" : "groove";
            var shaft = b.Cylinder(new Frame3d(new Vec3d(0, 0, -2), Vec3d.UnitX, Vec3d.UnitY), 5, 8);
            var cut = b.Boolean(BooleanOp.Subtract, shaft, new[] { b.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 4, left) });
            var m = K.Check(cut, name, null, 0.02);
            Assert.RelNear(Math.PI * 25 * 8 - 4 * MathX.TwoPi * within, m.Volume, 1e-10, name + ": volume");
            // The shaft's three faces, the groove's two flanks and root in eight pieces each, its two ends.
            Assert.Equal(3 + 8 * 3 + 2, b.FaceCount(cut), name + ": faces");
            Assert.RelNear(m.Volume, b.MassProperties(b.Deserialize(b.Serialize(cut))).Volume, 1e-12, name + ": saved and loaded");

            // Moved, turned and mirrored the flanks are flanks still: the same cut of the moved shaft, the same volume.
            var move = Mat4d.Translate(new Vec3d(12, -7, 3)) * Mat4d.Rotate(new Vec3d(1, 1, 0).Normalized(), 0.7) * Mat4d.Mirror(Vec3d.Zero, Vec3d.UnitX);
            var movedTool = b.Transform(b.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 4, left), move);
            var moved = b.Boolean(BooleanOp.Subtract, b.Transform(shaft, move), new[] { movedTool });
            Assert.RelNear(m.Volume, K.Check(moved, name + ", moved and mirrored", null, 0.02).Volume, 1e-10, name + ", moved and mirrored: volume");
            Assert.Equal(b.FaceCount(cut), b.FaceCount(moved), name + ", moved and mirrored: faces");
        }
    }

    /// <summary>
    /// Where the groove runs out: through the flat ends of a shaft, and through the chamfer at its end. There the
    /// flanks meet the end face and the chamfer's cone in spirals, which are exact splines of one degree more than
    /// the helices; nothing is searched for.
    /// </summary>
    [Test]
    public static void TheGrooveRunsOutThroughAFlatEndAndAChamfer()
    {
        var b = K.Brep;
        // A shaft from 0 to 3.2, the groove from 0 on for four turns: out of both ends. A point of the profile at
        // the height z above the profile's middle is inside the shaft from max(z, 0) to 3.2.
        var shaft = b.Cylinder(Frame3d.XY, 5, 3.2);
        var cut = b.Boolean(BooleanOp.Subtract, shaft, new[] { b.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 4) });
        var m = K.Check(cut, "out of both ends", null, 0.02, facing: -1);
        Assert.RelNear(Math.PI * 25 * 3.2 - MathX.TwoPi * Sum(r => (3.2 * Width(r) - Width(r) * Width(r) / 8) * r, 4, 5), m.Volume, 1e-10, "out of both ends: volume");
        // Every edge the cut made in an end face is a spline of the sixth degree, the helices' fifth and one more.
        var spirals = ((BrepShape)cut).Solids[0].Faces.Where(f => f.Surface is PlaneSurface).SelectMany(f => f.Loops).SelectMany(l => l.Coedges).Select(c => c.Edge.Curve).OfType<BSpline3>().ToList();
        Assert.True(spirals.Count > 0 && spirals.All(s => s.Degree == 6), "out of both ends: the spirals are exact");

        // A shaft of radius 5 from 0 to 8 with a chamfer of 1 at the top; the groove starts inside at 2 and runs
        // eight turns, out through the chamfer. A point of the profile at radius r is inside up to the chamfer's
        // cone, at height 12 − r.
        var outline = new[] { new Vec2d(0, 0), new Vec2d(5, 0), new Vec2d(5, 7), new Vec2d(4, 8), new Vec2d(0, 8) };
        var sides = new List<Curve2d>();
        for (int i = 0; i < outline.Length; i++) sides.Add(new LineSeg2d(outline[i], outline[(i + 1) % outline.Length]));
        var chamfered = b.Revolve(new PlanarProfile(Frame3d.XZ, new Region2d(new Loop2d(sides)).Normalized()), Axis3d.Z, MathX.TwoPi);
        double whole = b.MassProperties(chamfered).Volume;
        Assert.RelNear(Math.PI * 25 * 7 + Math.PI * (25 + 20 + 16) / 3, whole, 1e-12, "chamfered shaft: volume");
        foreach (bool left in new[] { false, true })
        {
            string name = left ? "left-handed, out through the chamfer" : "out through the chamfer";
            var threaded = b.Boolean(BooleanOp.Subtract, chamfered, new[] { b.HelicalSweep(Tooth(2), Axis3d.Z, 1.0, 8, left) });
            var measured = K.Check(threaded, name, null, 0.02, facing: -1);
            Assert.RelNear(whole - MathX.TwoPi * Sum(r => (12 - r - 2) * Width(r) * r, 4, 5), measured.Volume, 1e-10, name + ": volume");
            Assert.RelNear(measured.Volume, b.MassProperties(b.Deserialize(b.Serialize(threaded))).Volume, 1e-12, name + ": saved and loaded");
        }
    }

    /// <summary>
    /// A threaded shaft is worked on further: a flat milled across the thread, a slot sawn into its end. A flat face
    /// cuts a flank where a formula says (each straight line of the flank meets the plane in one point), so this too
    /// is done without following curves step by step. What is taken off and what is left make up the whole.
    /// </summary>
    [Test]
    public static void AFlatAndASlotAcrossAThread()
    {
        var b = K.Brep;
        var shaft = b.Cylinder(new Frame3d(new Vec3d(0, 0, -2), Vec3d.UnitX, Vec3d.UnitY), 5, 8);
        var threaded = b.Boolean(BooleanOp.Subtract, shaft, new[] { b.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 4) });
        double whole = b.MassProperties(threaded).Volume;
        var blocks = new (string Name, Shape Block)[]
        {
            ("a flat", b.Box(new Frame3d(new Vec3d(4.2, -10, 0.3), Vec3d.UnitX, Vec3d.UnitY), 6, 20, 2.9)),
            ("a slot", b.Box(new Frame3d(new Vec3d(-10, -0.6, 2.2), Vec3d.UnitX, Vec3d.UnitY), 20, 1.2, 10)),
            ("a flat askew", b.Box(new Frame3d(new Vec3d(4.4, -10, 0.3), new Vec3d(1, 0.2, 0.1).Normalized(), new Vec3d(-0.2, 1, 0.05)), 6, 20, 2.9)),
        };
        foreach (var (name, block) in blocks)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var left = b.Boolean(BooleanOp.Subtract, threaded, new[] { block });
            long took = sw.ElapsedMilliseconds;
            var off = b.Boolean(BooleanOp.Intersect, threaded, new[] { block });
            double kept = K.Check(left, name + ": what is left", null, 0.02, facing: -1).Volume, taken = K.Check(off, name + ": what came off", null, 0.02, facing: -1).Volume;
            Assert.True(taken > 0.5 && kept < whole - 0.5, name + ": something came off");
            Assert.RelNear(whole, kept + taken, 1e-10, name + ": what is left and what came off make up the whole");
            // (Followed step by step, each of the thirty flanks a flat crosses took a tenth of a second.)
            Assert.True(took < 2500, $"{name}: cut in {took} ms, by formula");
            // The cut edges across the flanks are fitted splines of the fifth degree that came with their traces.
            var across = ((BrepShape)left).Solids[0].Faces.Where(f => f.Surface is LoftSurface).SelectMany(f => f.Loops).SelectMany(l => l.Coedges).Where(c => c.Pcurve is BSpline2).ToList();
            Assert.True(across.Count > 0, name + ": the flanks are cut along curves that are drawn on them");
        }
    }

    /// <summary>
    /// A hole drilled across a thread (for a split pin, a set screw). Each straight line of a flank meets the hole's
    /// cylinder in two points or none, and where the two run into each other the cut turns back; it is followed by
    /// a parameter that passes smoothly through such a place, so this is done by formula too. Small holes and large,
    /// through the middle and off it, square to the thread's axis and askew.
    /// </summary>
    [Test]
    public static void AHoleDrilledAcrossAThread()
    {
        var b = K.Brep;
        var shaft = b.Cylinder(new Frame3d(new Vec3d(0, 0, -2), Vec3d.UnitX, Vec3d.UnitY), 5, 8);
        // (The groove starts a little way round from the shaft's seam, as the Thread feature's does.)
        var turned = new PlanarProfile(new Frame3d(Vec3d.Zero, new Vec3d(Math.Cos(0.3711), Math.Sin(0.3711), 0), Vec3d.UnitZ), Tooth().Regions[0]);
        var threaded = b.Boolean(BooleanOp.Subtract, shaft, new[] { b.HelicalSweep(turned, Axis3d.Z, 1.0, 4) });
        double whole = b.MassProperties(threaded).Volume;
        // A drill along a line through the point given: (name, a point of its axis, the axis, its radius).
        var drills = new (string Name, Vec3d Through, Vec3d Along, double Radius)[]
        {
            ("a pin hole through the middle", new Vec3d(0, 0, 1.3), Vec3d.UnitY, 1.25),
            ("a small hole", new Vec3d(0, 0, 2.05), Vec3d.UnitX, 0.6),
            ("a large hole", new Vec3d(0, 0, 2.2), new Vec3d(1, 1, 0).Normalized(), 2.4),
            ("a hole off the middle", new Vec3d(2.1, 0, 1.7), Vec3d.UnitY, 1.0),
            ("a hole askew", new Vec3d(0.4, 0, 1.9), new Vec3d(0.2, 1, 0.3).Normalized(), 1.1),
        };
        foreach (var (name, through, along, radius) in drills)
        {
            var x = along.AnyPerpendicular().Normalized();
            var drill = b.Cylinder(new Frame3d(through - along * 12, x, Vec3d.Cross(along, x)), radius, 24);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var left = b.Boolean(BooleanOp.Subtract, threaded, new[] { drill });
            long took = sw.ElapsedMilliseconds;
            var off = b.Boolean(BooleanOp.Intersect, threaded, new[] { drill });
            double kept = K.Check(left, name + ": what is left", null, 0.02, facing: -1).Volume, taken = K.Check(off, name + ": what came out", null, 0.02, facing: -1).Volume;
            Assert.True(taken > 0.3 * Math.PI * radius * radius * 10 && taken < Math.PI * radius * radius * 10, $"{name}: {taken:F2} mm³ came out");
            Assert.RelNear(whole, kept + taken, 1e-9, name + ": what is left and what came out make up the whole");
            // (Followed step by step this took three to six seconds, and five times in seven did not come out right.)
            Assert.True(took < 3000, $"{name}: drilled in {took} ms, by formula");
            // Every edge the drill left on a flank came with its trace on that flank.
            var onFlanks = ((BrepShape)left).Solids[0].Faces.Where(f => f.Surface is LoftSurface).SelectMany(f => f.Loops).SelectMany(l => l.Coedges).Where(c => c.Pcurve is not Line2).ToList();
            Assert.True(onFlanks.Count > 0 && onFlanks.All(c => c.Pcurve is BSpline2), name + ": the flanks are cut along curves that are drawn on them");
            // And each such edge lies on the drill's cylinder and on its flank to a hair.
            foreach (var c in onFlanks)
                for (int i = 0; i <= 8; i++)
                {
                    double t = c.Edge.T0 + (c.Edge.T1 - c.Edge.T0) * i / 8;
                    var point = c.Edge.At(t);
                    var from = point - through;
                    Assert.Near(radius, (from - along * Vec3d.Dot(from, along)).Length, 2e-9, name + ": on the drill's cylinder");
                    var uv = c.Pcurve.At(t);
                    Assert.True(Vec3d.Distance(point, ((BrepShape)left).Solids[0].Faces.First(f => f.Loops.Any(l => l.Coedges.Contains(c))).Surface.At(uv.X, uv.Y)) < 2e-9, name + ": on its flank");
                }
        }
    }

    /// <summary>The line slanting across the straight lines between two splines is itself a spline of one degree more, exactly.</summary>
    [Test]
    public static void ALineAcrossAFlankIsAnExactSpline()
    {
        var b = K.Brep;
        var tool = (BrepShape)b.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 1);
        int flanks = 0;
        foreach (var face in tool.Solids[0].Faces)
        {
            if (face.Surface is not LoftSurface loft) continue;
            var flank = Helical.AsFlank(loft);
            Assert.NotNull(flank, "a helicoid is known for one");
            flanks++;
            Assert.Near(1 / MathX.TwoPi, Math.Abs(flank!.Rise), 1e-12, "the pitch for every turn");
            Assert.Near(0, Vec3d.Cross(flank.Axis, Vec3d.UnitZ).Length, 1e-12, "about the Z axis");
            BSpline3 first = (BSpline3)loft.Curves[0], second = (BSpline3)loft.Curves[1];
            double v0 = 0.2, v1 = 0.17;
            var across = Helical.Slanted(first, second, v0, v1);
            Assert.Equal(first.Degree + 1, across.Degree, "one degree more");
            for (int i = 0; i <= 200; i++)
            {
                double t = first.First + (first.Last - first.First) * i / 200, v = v0 + v1 * t;
                Assert.True(Vec3d.Distance(across.At(t), first.At(t) * (1 - v) + second.At(t) * v) < 1e-13, "the same point at every parameter");
            }
            // And such a surface stays one when it is moved and mirrored, and when it has been saved and loaded.
            var moved = loft.Transformed(Mat4d.Translate(new Vec3d(3, 4, 5)) * Mat4d.Rotate(new Vec3d(0, 1, 1).Normalized(), 1.1) * Mat4d.Mirror(Vec3d.Zero, Vec3d.UnitY));
            Assert.NotNull(Helical.AsFlank(moved), "a flank still after being moved and mirrored");
        }
        Assert.Equal(4, flanks, "two pieces, two flanks each");
        var loaded = (BrepShape)b.Deserialize(b.Serialize(tool));
        Assert.Equal(4, loaded.Solids[0].Faces.Count(f => Helical.AsFlank(f.Surface) != null), "flanks still after being saved and loaded");
        // The wall of a cone made the same way (no rise) is none: nor is a tapered wall.
        var taper = (BrepShape)b.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new EllipseSeg2d(Vec2d.Zero, 6, 4, 0, 0, Math.PI), new EllipseSeg2d(Vec2d.Zero, 6, 4, 0, Math.PI, Math.PI) }))), 0, 3, 0.1);
        Assert.True(taper.Solids[0].Faces.All(f => Helical.AsFlank(f.Surface) == null), "a tapered wall is no flank");
    }

    /// <summary>
    /// What cannot be a solid is refused in words and for good (OpenCascade would make a body that passes through
    /// itself); what the Tarazed kernel does not make itself goes to OpenCascade; and a groove made here can be handed
    /// to OpenCascade and cuts the same there.
    /// </summary>
    [Test]
    public static void WhatDoesNotFitIsRefusedAndTheRestGoesToOpenCascade()
    {
        var b = K.Brep;
        var tooLong = Assert.Throws<KernelException>(() => b.HelicalSweep(Tooth(), Axis3d.Z, 0.7, 2));
        Assert.True(tooLong.Message.Contains("longer along the axis than the pitch") && Helical.DoesNotFit(tooLong), tooLong.Message);
        Assert.True(Assert.Throws<KernelException>(() => b.HelicalSweep(Tooth(), Axis3d.Y, 1.0, 2)).Message.Contains("must contain the axis"), "an axis that is not in the profile's plane");
        Assert.True(Assert.Throws<KernelException>(() => b.HelicalSweep(Tooth(), Axis3d.X, 1.0, 2)).Message.Contains("crosses the axis"), "a profile on both sides of the axis");
        Assert.True(Assert.Throws<KernelException>(() => b.HelicalSweep(Tooth(), Axis3d.Z, 0, 2)).Message.Contains("pitch"), "no pitch");
        Assert.True(Assert.Throws<KernelException>(() => b.HelicalSweep(Tooth(), Axis3d.Z, 1, 0)).Message.Contains("turns"), "no turns");
        var round = new PlanarProfile(Frame3d.XZ, new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(new Vec2d(5, 0), 0.3) })));
        var notYet = Assert.Throws<KernelException>(() => b.HelicalSweep(round, Axis3d.Z, 1.0, 2));
        Assert.True(notYet.Message.Contains("arcs") && !Helical.DoesNotFit(notYet), notYet.Message);

        if (!OcctKernel.TryCreate(out var occ, out _)) return;
        using var hybrid = new HybridKernel(occ!);
        // Refused for good by the combined kernel as well.
        Assert.True(Assert.Throws<KernelException>(() => hybrid.HelicalSweep(Tooth(), Axis3d.Z, 0.7, 2)).Message.Contains("longer along the axis than the pitch"), "the combined kernel refuses it too");
        // Straight sides: the Tarazed kernel's own, and the cut with it as well. A round wire: OpenCascade's.
        var own = hybrid.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 4);
        Assert.True(((HybridShape)own).IsNative, "a profile of straight sides is swept by the Tarazed kernel itself");
        var cut = hybrid.Boolean(BooleanOp.Subtract, hybrid.Cylinder(new Frame3d(new Vec3d(0, 0, -2), Vec3d.UnitX, Vec3d.UnitY), 5, 8), new[] { own });
        Assert.True(((HybridShape)cut).IsNative, "and the groove is cut by the Tarazed kernel itself");
        var spring = hybrid.HelicalSweep(round, Axis3d.Z, 1.0, 2);
        Assert.False(((HybridShape)spring).IsNative, "a round wire is swept by OpenCascade");
        Assert.True(hybrid.IsValid(spring, out var why), $"a round wire: {why}");
        Assert.RelNear(2 * MathX.TwoPi * 5 * Math.PI * 0.09, hybrid.MassProperties(spring).Volume, 2e-3, "a round wire: volume");

        // The Tarazed kernel's groove in OpenCascade's hands: valid there, and it cuts OpenCascade's shaft to the same
        // volume (which is where a thread on a body that is OpenCascade's already ends up).
        var handed = occ!.Deserialize(b.ToOpenCascade(b.HelicalSweep(Tooth(), Axis3d.Z, 1.0, 4)));
        Assert.True(occ.IsValid(handed, out var problem), $"OpenCascade's check of the groove ({problem})");
        var theirs = occ.Boolean(BooleanOp.Subtract, occ.Cylinder(new Frame3d(new Vec3d(0, 0, -2), Vec3d.UnitX, Vec3d.UnitY), 5, 8), new[] { handed });
        Assert.True(occ.IsValid(theirs, out problem), $"OpenCascade's check of its cut ({problem})");
        Assert.RelNear(hybrid.MassProperties(cut).Volume, occ.MassProperties(theirs).Volume, 2e-4, "cut by OpenCascade with the Tarazed kernel's groove: volume");
    }
}
