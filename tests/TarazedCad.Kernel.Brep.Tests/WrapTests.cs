using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Flat outlines wrapped round a cylinder (Wrap.cs), and what Emboss does with them: raised on a cylindrical face or
/// cut into it by the kernel's own join and cut.
/// </summary>
/// <remarks>
/// The outline is drawn in a plane (u, v), u the distance round the cylinder on the reference radius R and v the
/// distance along the axis. A patch du by dv of it, wrapped at radius r, is r/R · du wide: so the solid between the
/// radii r0 and r1 over an outline of area A has the volume A · (r1² − r0²) / (2R), exactly, whatever the outline.
/// Its caps have the areas A · r0/R and A · r1/R. The wall under a straight piece of the outline that runs du round
/// and dv along is a strip of a screw surface: its area is the integral from r0 to r1 of √((r·du/R)² + dv²), which
/// has a formula.
/// </remarks>
public static class WrapTests
{
    private static Vec2d P(double x, double y) => new(x, y);
    private static Region2d Outline(params Curve2d[] c) => new(new Loop2d(c));

    /// <summary>The outlines: name, region, area, the faces of its wrapped solid.</summary>
    private static IEnumerable<(string Name, Region2d Region, double Area, int Faces)> Outlines()
    {
        yield return ("rectangle", Profiles.Rect(-6, 4, 6, 12), 96, 6);
        // Every side slanted: every wall a strip of a screw surface, every edge on the caps a helix.
        yield return ("slanted", Outline(new LineSeg2d(P(-6, 4), P(6, 6)), new LineSeg2d(P(6, 6), P(8, 14)), new LineSeg2d(P(8, 14), P(-4, 12)), new LineSeg2d(P(-4, 12), P(-6, 4))), 92, 6);
        yield return ("triangle", Outline(new LineSeg2d(P(-7, 5), P(7, 5)), new LineSeg2d(P(7, 5), P(0, 13)), new LineSeg2d(P(0, 13), P(-7, 5))), 56, 5);
        yield return ("circle", Outline(new CircleSeg2d(P(2, 10), 5)), Math.PI * 25, 3);
        yield return ("ellipse", Outline(new EllipseSeg2d(P(0, 10), 7, 4, 0.5)), Math.PI * 28, 3);
        yield return ("slot", Outline(new LineSeg2d(P(-5, 6), P(5, 6)), ArcSeg2d.FromCenterStartEnd(P(5, 9), P(5, 6), P(5, 12), true), new LineSeg2d(P(5, 12), P(-5, 12)), ArcSeg2d.FromCenterStartEnd(P(-5, 9), P(-5, 12), P(-5, 6), true)), 60 + Math.PI * 9, 6);
        yield return ("plate with a hole", new Region2d(Profiles.Rect(-8, 3, 8, 15).Outer, new List<Loop2d> { new(new Curve2d[] { new CircleSeg2d(P(1, 9), 3) }) }), 192 - Math.PI * 9, 7);
        // A plate with a spline for one end (area by Green's rule along the spline, added up finely).
        var end = new SplineSeg2d(new List<Vec2d> { P(6, 4), P(11, 6), P(4, 9), P(10, 12), P(6, 14) });
        double under = 0;
        for (int i = 0; i < 20000; i++)
        {
            Vec2d a = end.PointAt(i / 20000.0), b = end.PointAt((i + 1) / 20000.0), m = end.PointAt((i + 0.5) / 20000.0);
            under += (a.X + 4 * m.X + b.X) / 6 * (b.Y - a.Y);
        }
        yield return ("plate with a spline end", Outline(new LineSeg2d(P(-6, 4), P(6, 4)), end, new LineSeg2d(P(6, 14), P(-6, 14)), new LineSeg2d(P(-6, 14), P(-6, 4))), under + 60, 6);
    }

    /// <summary>The area of the wall under a straight piece of outline that runs du round and dv along, between r0 and r1.</summary>
    private static double Screw(double du, double dv, double refRadius, double r0, double r1)
    {
        double a = Math.Abs(du) / refRadius, b = Math.Abs(dv);
        if (a < 1e-15) return b * (r1 - r0);
        if (b < 1e-15) return a * (r1 * r1 - r0 * r0) / 2;
        double F(double r) => r / 2 * Math.Sqrt(a * a * r * r + b * b) + b * b / (2 * a) * Math.Asinh(a * r / b);
        return F(r1) - F(r0);
    }

    [Test]
    public static void AWrappedOutlineHasItsExactVolume()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        // A cylinder lying askew, and the outline measured from a direction that is not one of its own.
        var axis = new Axis3d(new Vec3d(3, -2, 5), new Vec3d(1, 2, 2));
        var from = new Vec3d(2, -1, 0.3);
        const double R = 10;
        foreach (var (name, region, area, faces) in Outlines())
            foreach (var (r0, r1) in new[] { (9.5, 11.0), (10.0, 10.4), (7.0, 10.05) })
            {
                string what = $"{name}, between {r0} and {r1}";
                var made = b.WrapOnCylinder(new[] { region }, axis, from, R, r0, r1);
                var measured = K.Check(made, what, null, 0.02);
                Assert.RelNear(area * (r1 * r1 - r0 * r0) / (2 * R), measured.Volume, 1e-10, what + ": volume");
                Assert.Equal(faces, b.FaceCount(made), what + ": faces");
                // Every point of it lies between the two radii.
                var mesh = b.Tessellate(made, TessellationOptions.Fine);
                var z = axis.Direction.Normalized();
                foreach (var p in mesh.Positions)
                {
                    var d = p - axis.Origin;
                    double r = (d - z * Vec3d.Dot(d, z)).Length;
                    Assert.True(r > r0 - 1e-6 && r < r1 + 1e-6, $"{what}: a point at radius {r}");
                }
                // The skin of the ones made of straight pieces: the two caps and a strip of a screw surface (or a
                // flat strip) under each piece.
                if (name is "rectangle" or "slanted" or "triangle")
                {
                    double skin = area * (r0 + r1) / R;
                    foreach (var seg in region.Outer.Segments) skin += Screw(seg.End.X - seg.Start.X, seg.End.Y - seg.Start.Y, R, r0, r1);
                    Assert.RelNear(skin, measured.SurfaceArea, 1e-10, what + ": skin");
                }
                Assert.RelNear(measured.Volume, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, what + ": saved and loaded");
                if (occ == null) continue;
                // OpenCascade takes the body, and its own wrap of the same outline encloses the same volume.
                var theirs = occ.Deserialize(b.ToOpenCascade(made));
                Assert.True(occ.IsValid(theirs, out var problem), $"{what}: OpenCascade's check ({problem})");
                var own = occ.WrapOnCylinder(new[] { region }, axis, from, R, r0, r1);
                // (To seven digits; to four where the outline has a spline in it, which is as good as OpenCascade's
                // volume integral is on faces with a spline for an edge.)
                Assert.RelNear(measured.Volume, occ.MassProperties(own).Volume, name.Contains("spline") ? 2e-4 : 2e-7, what + ": OpenCascade's own wrap");
            }
    }

    /// <summary>
    /// Raised on a cylinder and cut into it, as Emboss does it: the wrapped solid starts a little inside the face (or
    /// ends a little outside it) and is joined to the body (or cut from it). The kernel's own join and cut do that:
    /// where a wall of the wrapped solid passes through the cylinder's face, the two meet in the wall's own line at
    /// that radius, which is known exactly.
    /// </summary>
    [Test]
    public static void RaisedOnACylinderAndCutIntoIt()
    {
        if (!OcctKernel.TryCreate(out var occ, out _)) return;
        using var hybrid = new HybridKernel(occ!);
        const double R = 10, H = 20, depth = 0.8, over = 0.08;
        double solid = Math.PI * R * R * H;
        // Four ways the outline can lie on the cylinder: on its side away from the seam, across the seam (the line
        // where the cylinder's own face begins and ends), on a cylinder with a bore, and on one lying askew.
        foreach (string where in new[] { "side", "seam", "bored", "askew" })
            foreach (var (name, region, area, _) in Outlines())
                foreach (bool raise in new[] { true, false })
                {
                    string what = $"{name}, {(raise ? "raised" : "cut in")}, {where}";
                    var frame = where == "askew" ? Frame3d.FromNormal(new Vec3d(3, -2, 5), new Vec3d(1, 2, 2)) : Frame3d.XY;
                    var body = hybrid.Cylinder(frame, R, H);
                    double before = solid;
                    if (where == "bored")
                    {
                        body = hybrid.Boolean(BooleanOp.Subtract, body, new[] { hybrid.Cylinder(new Frame3d(frame.Origin - frame.ZDir, frame.XDir, frame.YDir), R - 2, H + 2) });
                        before -= Math.PI * (R - 2) * (R - 2) * H;
                    }
                    // The cylinder's own seam is at its frame's X direction: the outline is laid across it, or a third of a turn on.
                    var toward = where == "seam" ? frame.XDir : frame.XDir * Math.Cos(2.1) + frame.YDir * Math.Sin(2.1);
                    double r0 = raise ? R - over : R - depth, r1 = raise ? R + depth : R + over;
                    var tool = hybrid.WrapOnCylinder(new[] { region }, new Axis3d(frame.Origin, frame.ZDir), toward, R, r0, r1);
                    Assert.True(((HybridShape)tool).IsNative, what + ": the wrapped solid is the Tarazed kernel's own");
                    var made = hybrid.Boolean(raise ? BooleanOp.Union : BooleanOp.Subtract, body, new[] { tool });
                    Assert.True(((HybridShape)made).IsNative, what + ": joined or cut by the Tarazed kernel itself");
                    var measured = K.Check(K.Brep.Deserialize(hybrid.Serialize(made)), what, null, 0.02);
                    double changed = area * Math.Abs((raise ? r1 * r1 : r0 * r0) - R * R) / (2 * R);
                    Assert.RelNear(before + (raise ? changed : -changed), measured.Volume, 1e-11, what + ": volume");
                    var theirs = occ!.Deserialize(K.Brep.ToOpenCascade(K.Brep.Deserialize(hybrid.Serialize(made))));
                    Assert.True(occ.IsValid(theirs, out var problem), $"{what}: OpenCascade's check ({problem})");
                }
    }

    /// <summary>
    /// Several outlines at once (lettering is some dozens), and the body moved, saved and read again in between: the
    /// walls are known for what they are from their shape alone.
    /// </summary>
    [Test]
    public static void SeveralOutlinesAndAMovedBody()
    {
        if (!OcctKernel.TryCreate(out var occ, out _)) return;
        using var hybrid = new HybridKernel(occ!);
        const double R = 15, H = 30, depth = 0.5, over = 0.05;
        // Two rows of five outlines round a third of the cylinder.
        var regions = new List<Region2d>(); double area = 0;
        var kinds = Outlines().Take(5).ToList();
        for (int row = 0; row < 2; row++)
            for (int i = 0; i < 5; i++)
            {
                var (_, region, a, _) = kinds[(i + row) % 5];
                // Each outline lies within 9 of (0, 9): shrunk to a third and moved to its place.
                var to = P(-14 + 7 * i, 5 + 12 * row);
                regions.Add(region.Transformed(p => p / 3 + to).Normalized());
                area += a / 9;
            }
        var body = hybrid.Cylinder(Frame3d.XY, R, H);
        var move = Mat4d.Translate(new Vec3d(40, -10, 7)) * Mat4d.Rotate(new Vec3d(1, 1, 0).Normalized(), 0.7);
        var cutter = hybrid.WrapOnCylinder(regions, new Axis3d(Vec3d.Zero, Vec3d.UnitZ), new Vec3d(-1, 0.2, 0), R, R - depth, R + over);
        // Moved, and through a file: what was a wall of a wrapped outline still is one.
        var moved = hybrid.Deserialize(hybrid.Serialize(hybrid.Transform(cutter, move)));
        var cut = hybrid.Boolean(BooleanOp.Subtract, hybrid.Transform(body, move), new[] { moved });
        Assert.True(((HybridShape)cut).IsNative, "cut by the Tarazed kernel itself");
        var measured = K.Check(K.Brep.Deserialize(hybrid.Serialize(cut)), "ten outlines cut in", null, 0.02);
        Assert.RelNear(Math.PI * R * R * H - area * (R * R - (R - depth) * (R - depth)) / (2 * R), measured.Volume, 1e-11, "ten outlines cut in: volume");
        Assert.Equal(3 + regions.Count + regions.Sum(r => r.Outer.Segments.Count + r.Holes.Sum(h => h.Segments.Count)), hybrid.FaceCount(cut), "ten outlines cut in: a floor and a wall for every piece");
        var raised = hybrid.Boolean(BooleanOp.Union, body, new[] { hybrid.WrapOnCylinder(regions, new Axis3d(Vec3d.Zero, Vec3d.UnitZ), new Vec3d(-1, 0.2, 0), R, R - over, R + depth) });
        Assert.True(((HybridShape)raised).IsNative, "joined by the Tarazed kernel itself");
        measured = K.Check(K.Brep.Deserialize(hybrid.Serialize(raised)), "ten outlines raised", null, 0.02);
        Assert.RelNear(Math.PI * R * R * H + area * ((R + depth) * (R + depth) - R * R) / (2 * R), measured.Volume, 1e-11, "ten outlines raised: volume");
        Assert.True(occ!.IsValid(occ.Deserialize(K.Brep.ToOpenCascade(K.Brep.Deserialize(hybrid.Serialize(raised)))), out var problem), $"ten outlines raised: OpenCascade's check ({problem})");
    }

    /// <summary>
    /// An outline that runs past the end of the cylinder, and one that lies across a hole in its side: there a wall
    /// meets a face that is no cylinder about its own axis, and the curve is followed step by step. Still the Tarazed
    /// kernel's own, to the figure.
    /// </summary>
    [Test]
    public static void PastTheEndOfTheCylinderAndAcrossAHole()
    {
        if (!OcctKernel.TryCreate(out var occ, out _)) return;
        using var hybrid = new HybridKernel(occ!);
        const double R = 25, H = 24, over = 0.1;
        double solid = Math.PI * R * R * H;
        var axis = new Axis3d(Vec3d.Zero, Vec3d.UnitZ);
        var toward = new Vec3d(0, -1, 0);
        // A circle of radius 5 whose centre is 2 below the top rim: what lies on the cylinder is the circle less the
        // segment above the rim.
        var disc = new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(P(0, 22), 5) }));
        double above = 25 * Math.Acos(0.4) - 2 * Math.Sqrt(21), on = Math.PI * 25 - above;
        var cut = hybrid.Boolean(BooleanOp.Subtract, hybrid.Cylinder(Frame3d.XY, R, H), new[] { hybrid.WrapOnCylinder(new[] { disc }, axis, toward, R, R - 1, R + over) });
        Assert.True(((HybridShape)cut).IsNative, "cut in past the top: by the Tarazed kernel itself");
        var measured = K.Check(K.Brep.Deserialize(hybrid.Serialize(cut)), "cut in past the top", null, 0.02);
        Assert.RelNear(solid - on * (R * R - (R - 1) * (R - 1)) / (2 * R), measured.Volume, 1e-9, "cut in past the top: volume");
        // Raised: what is past the rim stands free, at its full thickness from just inside the face.
        var raised = hybrid.Boolean(BooleanOp.Union, hybrid.Cylinder(Frame3d.XY, R, H), new[] { hybrid.WrapOnCylinder(new[] { disc }, axis, toward, R, R - over, R + 1) });
        Assert.True(((HybridShape)raised).IsNative, "raised past the top: by the Tarazed kernel itself");
        measured = K.Check(K.Brep.Deserialize(hybrid.Serialize(raised)), "raised past the top", null, 0.02);
        Assert.RelNear(solid + on * ((R + 1) * (R + 1) - R * R) / (2 * R) + above * ((R + 1) * (R + 1) - (R - over) * (R - over)) / (2 * R), measured.Volume, 1e-9, "raised past the top: volume");

        // A rectangle 16 by 10 cut in half a millimetre deep over a hole of radius 3 drilled into the side: less what
        // the hole had already taken of that layer, which is the hole's disc times the layer's thickness along the
        // hole, added up across the disc.
        var bored = hybrid.Boolean(BooleanOp.Subtract, hybrid.Cylinder(Frame3d.XY, R, H), new[] { hybrid.Cylinder(new Frame3d(new Vec3d(0, -R - 5, 12), Vec3d.UnitZ, Vec3d.UnitX), 3, 15) });
        Assert.True(hybrid.MassProperties(bored).Volume < solid - 250, "the hole is in the body");
        const int n = 20000;
        double taken = 0;
        for (int i = 0; i < n; i++)
        {
            double Layer(double x) => 2 * Math.Sqrt(Math.Max(0, 9 - x * x)) * (Math.Sqrt(R * R - x * x) - Math.Sqrt((R - 0.5) * (R - 0.5) - x * x));
            // (In steps even in the angle across the disc, where the integrand is smooth to its ends.)
            double a0 = Math.PI * i / n, a1 = Math.PI * (i + 1) / n, am = 0.5 * (a0 + a1);
            taken += (Layer(-3 * Math.Cos(a0)) * Math.Sin(a0) + 4 * Layer(-3 * Math.Cos(am)) * Math.Sin(am) + Layer(-3 * Math.Cos(a1)) * Math.Sin(a1)) / 6 * 3 * (a1 - a0);
        }
        double before = hybrid.MassProperties(bored).Volume;
        var plate = Profiles.Rect(-8, 7, 8, 17);
        var across = hybrid.Boolean(BooleanOp.Subtract, bored, new[] { hybrid.WrapOnCylinder(new[] { plate }, axis, toward, R, R - 0.5, R + over) });
        Assert.True(((HybridShape)across).IsNative, "cut in across a hole: by the Tarazed kernel itself");
        measured = K.Check(K.Brep.Deserialize(hybrid.Serialize(across)), "cut in across a hole", null, 0.02);
        Assert.RelNear(before - (160 * (R * R - (R - 0.5) * (R - 0.5)) / (2 * R) - taken), measured.Volume, 1e-9, "cut in across a hole: volume");
    }

    [Test]
    public static void WhatCannotBeWrappedIsRefusedInWords()
    {
        var b = K.Brep;
        var axis = new Axis3d(Vec3d.Zero, Vec3d.UnitZ);
        // More than once round: the solid would run into itself.
        Assert.True(Assert.Throws<KernelException>(() => b.WrapOnCylinder(new[] { Profiles.Rect(0, 0, 70, 5) }, axis, Vec3d.UnitX, 10, 9, 11)).Message.Contains("circumference"), "more than a turn");
        Assert.True(Assert.Throws<KernelException>(() => b.WrapOnCylinder(new[] { Profiles.Rect(0, 0, 7, 5) }, axis, Vec3d.UnitX, 10, 11, 9)).Message.Contains("radii"), "radii the wrong way round");
        Assert.True(Assert.Throws<KernelException>(() => b.WrapOnCylinder(new[] { Profiles.Rect(0, 0, 7, 5) }, axis, Vec3d.UnitZ, 10, 9, 11)).Message.Contains("parallel"), "measured from along the axis");
    }
}
