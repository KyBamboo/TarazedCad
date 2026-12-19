using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Tapered extrudes: the outline drawn in (or let out) as it rises, every side by the same distance at each height
/// (Taper.cs).
/// </summary>
/// <remarks>
/// The volume of such a body is the area of its section, added up over its height, and the section at height s is
/// the outline moved in by d = s·tan(angle). For the outlines here that area is known exactly, with no kernel in it:
/// a polygon's is A − L·d + c·d², with A its area, L the length of its outline and c the sum over its corners of
/// tan(half the angle the outline turns through there) (a rectangle's c is 4, an L's too: five corners one way
/// and one the other); an outline of lines and arcs that run smoothly into each other has π for c (Steiner); and
/// what a circle and a line, or two circles, cut off between them is a segment or a lens, by the usual formulas.
/// An ellipse moved in is no ellipse, but its area is still A − L·d + π·d², and half of one is added up from its
/// own points. For plates with a spline for one end the figure is the one the spline-end tests work out in the
/// sketch plane: what a chamfer of size r all round the top takes off is r − (distance from the outline) over
/// every point nearer than r, and a taper that draws in by r over its height takes off that, over tan(angle).
/// </remarks>
public static class TaperTests
{
    private static Vec2d P(double x, double y) => new(x, y);
    private static PlanarProfile On(params Region2d[] regions) => new(Frame3d.XY, regions);
    private static Region2d Outline(params Curve2d[] sides) => new(new Loop2d(sides));
    private static double Deg(double a) => a * Math.PI / 180;

    /// <summary>A section's area added up from the sketch plane to a height (Simpson's rule, far finer than it needs).</summary>
    private static double Sum(Func<double, double> area, double k, double height)
    {
        const int n = 2000;
        double sum = 0;
        for (int i = 0; i <= n; i++) sum += area(k * height * i / n) * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
        return sum * height / n / 3;
    }

    /// <summary>The part of a circle of radius r beyond a straight cut that passes its centre at distance a (on the far side for a negative a).</summary>
    private static double Segment(double r, double a) => r * r * Math.Acos(a / r) - a * Math.Sqrt(r * r - a * a);

    /// <summary>Round an ellipse with half axes a and b.</summary>
    private static double Round(double a, double b)
    {
        double sum = 0;
        for (int i = 0; i < 4096; i++) { double t = MathX.TwoPi * i / 4096; sum += Math.Sqrt(a * a * Math.Sin(t) * Math.Sin(t) + b * b * Math.Cos(t) * Math.Cos(t)); }
        return sum * MathX.TwoPi / 4096;
    }

    /// <summary>
    /// The area of the upper half of an ellipse (half axes a along x and b) once its outline has moved in by d: what
    /// lies above the line y = d inside the ellipse's own curve moved in by d, added up from that curve's points.
    /// </summary>
    private static double HalfEllipse(double a, double b, double d)
    {
        // The moved curve's point at the ellipse's own angle t, and how fast its x changes with t.
        double Y(double t) => b * Math.Sin(t) - d * a * Math.Sin(t) / Math.Sqrt(b * b * Math.Cos(t) * Math.Cos(t) + a * a * Math.Sin(t) * Math.Sin(t));
        double RateX(double t)
        {
            double c = Math.Cos(t), s = Math.Sin(t), w = Math.Sqrt(b * b * c * c + a * a * s * s);
            return -a * s + d * b * s / w + d * b * c * (a * a - b * b) * s * c / (w * w * w);
        }
        // From where the moved curve crosses y = d on the right to where it does on the left.
        double lo = -0.5, hi = 1;
        for (int i = 0; i < 80; i++) { double m = 0.5 * (lo + hi); if (Y(m) < d) lo = m; else hi = m; }
        double from = 0.5 * (lo + hi), to = Math.PI - from, sum = 0;
        // Under the curve and above the line: (y - d) times the step in x, added up along the curve by Gauss's
        // five-point rule on 48 stretches (the curve is smooth, so this is exact to the last digits).
        double[] at = { 0, 0.5384693101056831, -0.5384693101056831, 0.9061798459386640, -0.9061798459386640 };
        double[] weight = { 0.5688888888888889, 0.4786286704993665, 0.4786286704993665, 0.2369268850561891, 0.2369268850561891 };
        const int n = 48;
        double half = (to - from) / n / 2;
        for (int i = 0; i < n; i++)
            for (int g = 0; g < 5; g++)
            {
                double t = from + (2 * i + 1 + at[g]) * half;
                sum -= weight[g] * half * (Y(t) - d) * RateX(t);
            }
        return sum;
    }

    /// <summary>
    /// The outlines: each with its section's area once it has moved in by d, how many faces its body has, and
    /// whether OpenCascade can taper it too (it cannot where there is an ellipse or a spline).
    /// </summary>
    private static IEnumerable<(string Name, Region2d Region, Func<double, double> Area, int Faces, bool Both)> Outlines()
    {
        foreach (var (name, region, area, faces) in Simple()) yield return (name, region, area, faces, true);
        // A whole ellipse, half axes 20 and 12, turned by 0.4.
        yield return ("ellipse", new Region2d(new Loop2d(new Curve2d[] { new EllipseSeg2d(P(3, 2), 20, 12, 0.4) })), d => Math.PI * 240 - Round(20, 12) * d + Math.PI * d * d, 3, false);
        // The upper half of one, on its long axis: two square corners between a line and an ellipse.
        yield return ("half ellipse", Outline(new LineSeg2d(P(-20, 0), P(20, 0)), new EllipseSeg2d(P(0, 0), 20, 12, 0, 0, Math.PI)), d => HalfEllipse(20, 12, d), 4, false);
        // A spline that closes on itself smoothly (it ends where it starts, going the same way): an egg. Any closed
        // curve without corners, moved in by d, encloses its own area less its length times d, plus π d². The
        // egg's area and length are taken from its straight extrude, one high: its volume, and what its skin has
        // besides the two ends.
        var egg = Outline(new SplineSeg2d(new List<Vec2d> { P(10, 0), P(10, 8), P(-2, 12), P(-12, 0), P(-2, -12), P(10, -8), P(10, 0) }));
        var straight = K.Brep.MassProperties(K.Brep.Extrude(On(egg), 0, 1));
        double within = straight.Volume, round = straight.SurfaceArea - 2 * within;
        yield return ("closed spline", egg, d => within - round * d + Math.PI * d * d, 3, false);
        // A straight side that runs smoothly into a spline at both its ends (the spline leaves each end the way
        // the line arrives): no corners, so the same rule, and the two faces meet along a straight line that
        // leans in from each meeting point.
        var loop = Outline(new LineSeg2d(P(40, 0), P(0, 0)), new SplineSeg2d(new List<Vec2d> { P(0, 0), P(-10, 0), P(-10, 15), P(50, 15), P(50, 0), P(40, 0) }));
        var loopStraight = K.Brep.MassProperties(K.Brep.Extrude(On(loop), 0, 1));
        double loopWithin = loopStraight.Volume, loopRound = loopStraight.SurfaceArea - 2 * loopWithin;
        yield return ("line into spline, smoothly", loop, d => loopWithin - loopRound * d + Math.PI * d * d, 4, false);
        // A plate with an elliptic hole, half axes 8 and 5: the plate draws in, the hole grows by the same distance.
        var holed = new Region2d(Profiles.Rect(0, 0, 40, 30).Outer, new List<Loop2d> { new(new Curve2d[] { new EllipseSeg2d(P(18, 14), 8, 5, 0.3) }) });
        yield return ("plate with an elliptic hole", holed, d => (40 - 2 * d) * (30 - 2 * d) - (Math.PI * 40 + Round(8, 5) * d + Math.PI * d * d), 7, false);
    }

    private static IEnumerable<(string Name, Region2d Region, Func<double, double> Area, int Faces)> Simple()
    {
        yield return ("rectangle 40 by 30", Profiles.Rect(0, 0, 40, 30), d => (40 - 2 * d) * (30 - 2 * d), 6);
        // An L: 40 by 30 with a 25 by 15 corner taken out. Area 825, outline 140, and c = 4.
        yield return ("L", Outline(new LineSeg2d(P(0, 0), P(40, 0)), new LineSeg2d(P(40, 0), P(40, 15)), new LineSeg2d(P(40, 15), P(15, 15)),
            new LineSeg2d(P(15, 15), P(15, 30)), new LineSeg2d(P(15, 30), P(0, 30)), new LineSeg2d(P(0, 30), P(0, 0))), d => 825 - 140 * d + 4 * d * d, 8);
        // A triangle with sides 30, 40, 50: its corners turn through 90°, 180° − 36.87° and 180° − 53.13°.
        double c3 = 1 + Math.Tan((Math.PI - Math.Atan2(30, 40)) / 2) + Math.Tan((Math.PI - Math.Atan2(40, 30)) / 2);
        yield return ("triangle", Outline(new LineSeg2d(P(0, 0), P(40, 0)), new LineSeg2d(P(40, 0), P(0, 30)), new LineSeg2d(P(0, 30), P(0, 0))), d => 600 - 120 * d + c3 * d * d, 5);
        yield return ("circle of radius 10", new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(P(5, 5), 10) })), d => Math.PI * (10 - d) * (10 - d), 3);
        // A slot: two lines 30 long and two half circles of radius 8, meeting smoothly.
        yield return ("slot", Outline(new LineSeg2d(P(0, -8), P(30, -8)), new ArcSeg2d(P(30, 0), 8, -Math.PI / 2, Math.PI),
            new LineSeg2d(P(30, 8), P(0, 8)), new ArcSeg2d(P(0, 0), 8, Math.PI / 2, Math.PI)), d => 480 + Math.PI * 64 - (60 + 16 * Math.PI) * d + Math.PI * d * d, 6);
        // A plate with a round hole: the hole grows as the plate draws in.
        yield return ("plate with a hole", new Region2d(Profiles.Rect(0, 0, 40, 30).Outer, new List<Loop2d> { new(new Curve2d[] { new CircleSeg2d(P(18, 14), 6) }) }),
            d => (40 - 2 * d) * (30 - 2 * d) - Math.PI * (6 + d) * (6 + d), 7);
        // A D: the smaller part of a circle of radius 15 cut by a line 6 from its centre. Its two corners are
        // between a line and an arc, and the corner's path up the body is a parabola.
        double half = Math.Sqrt(15 * 15 - 6 * 6);
        yield return ("D", Outline(new LineSeg2d(P(half, -6), P(-half, -6)), ArcSeg2d.FromCenterStartEnd(P(0, 0), P(-half, -6), P(half, -6), true)), d => Segment(15 - d, 6 + d), 4);
        // A lens: what two circles of radius 20 and 14, 22 apart, have in common. Its corners are between two arcs.
        double x = (22 * 22 + 20 * 20 - 14 * 14) / (2 * 22.0), y = Math.Sqrt(20 * 20 - x * x);
        yield return ("lens", Outline(ArcSeg2d.FromCenterStartEnd(P(0, 0), P(x, -y), P(x, y), true), ArcSeg2d.FromCenterStartEnd(P(22, 0), P(x, y), P(x, -y), true)), d =>
        {
            double r1 = 20 - d, r2 = 14 - d, a = (22 * 22 + r1 * r1 - r2 * r2) / (2 * 22.0);
            return Segment(r1, a) + Segment(r2, 22 - a);
        }, 4);
        // A plate with a half-round notch in one side: an arc that bulges into the body, between two lines.
        yield return ("notched plate", Outline(new LineSeg2d(P(0, 0), P(14, 0)), new ArcSeg2d(P(20, 0), 6, Math.PI, -Math.PI), new LineSeg2d(P(26, 0), P(40, 0)),
            new LineSeg2d(P(40, 0), P(40, 30)), new LineSeg2d(P(40, 30), P(0, 30)), new LineSeg2d(P(0, 30), P(0, 0))), d => (40 - 2 * d) * (30 - 2 * d) - Segment(6 + d, d), 8);
    }

    [Test]
    public static void ATaperedExtrudeHasItsExactVolume()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        foreach (var (name, region, area, faces, both) in Outlines())
            foreach (double angle in new[] { 5.0, 12.0, -8.0 })
            {
                string what = $"{name}, 10 high, {angle} degrees";
                double k = Math.Tan(Deg(angle));
                var made = b.Extrude(On(region), 0, 10, Deg(angle));
                var measured = K.Check(made, what, null, 0.02);
                Assert.RelNear(Sum(area, k, 10), measured.Volume, both ? 1e-10 : 1e-8, what + ": the sections added up");
                Assert.Equal(faces, b.FaceCount(made), what + ": the faces a straight extrude has");
                // The top is the outline moved in by 10·tan(angle): cut just under it, the cap is that thin. (Where
                // the kernel can cut the body: not yet through the side an ellipse or a spline leaves.)
                if (both) Assert.RelNear(Sum(area, k, 10) - Sum(area, k, 9.99), b.MassProperties(b.Split(made, new Plane3d(new Vec3d(0, 0, 9.99), Vec3d.UnitZ)).Positive!).Volume, 1e-7, what + ": the top hundredth");
                Assert.RelNear(measured.Volume, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, what + ": saved and loaded");
                if (occ == null) continue;
                // OpenCascade takes the body, and its own tapered extrude of the same outline is the same body.
                var theirs = occ.Deserialize(b.ToOpenCascade(made));
                Assert.True(occ.IsValid(theirs, out var problem), $"{what}: OpenCascade's check ({problem})");
                // Of lines and arcs OpenCascade measures the same volume. Where a side leans from an ellipse to a
                // fitted spline, its plain volume integral is right to two digits only (6536.72 for the ellipse at
                // 12 degrees, where the sections add up to 6501.95 and this kernel has 6501.95): there the body it
                // has been handed is told from its own triangles of it, made a thousandth of a millimetre fine,
                // which enclose this kernel's volume to within half of what such triangles can be out by over
                // the whole skin (all of the wall is curved here, and chords run inside it: 7100.92 for 7101.17).
                if (both) Assert.RelNear(measured.Volume, occ.MassProperties(theirs).Volume, 1e-7, what + ": OpenCascade measures the same body");
                else
                {
                    Assert.RelNear(measured.Volume, occ.MassProperties(theirs).Volume, 1e-2, what + ": OpenCascade's volume integral of the same body");
                    // (Such triangles take OpenCascade some seconds a body: made at the first angle only.)
                    if (angle != 5.0) continue;
                    var mesh = occ.Tessellate(theirs, new TessellationOptions { LinearDeflection = 1e-3, AngularDeflection = 0.02 });
                    Assert.Near(measured.Volume, mesh.Volume(), 5e-4 * measured.SurfaceArea, what + ": the volume inside OpenCascade's own triangles of the body");
                }
                if (!both) { Assert.Throws<KernelException>(() => occ.Extrude(On(region), 0, 10, Deg(angle))); continue; }
                var own = occ.Extrude(On(region), 0, 10, Deg(angle));
                Assert.RelNear(measured.Volume, occ.MassProperties(own).Volume, 1e-7, what + ": OpenCascade's own tapered extrude");
                Assert.Equal(occ.FaceCount(own), b.FaceCount(made), what + ": as many faces as OpenCascade's");
            }
    }

    [Test]
    public static void FromAnyStartAndBothWaysFromTheSketchPlane()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        foreach (var (name, region, area, faces, both) in Outlines())
        {
            double k = Math.Tan(Deg(7));
            // Started above the sketch plane (or below it), the outline is whole at the start.
            foreach (var (start, end) in new[] { (3.0, 11.0), (-9.0, -2.0) })
            {
                string what = $"{name}, from {start} to {end}";
                var made = b.Extrude(On(region), start, end, Deg(7));
                Assert.RelNear(Sum(area, k, end - start), K.Check(made, what, null, 0.02).Volume, both ? 1e-10 : 1e-8, what);
                var box = b.Bounds(made);
                Assert.Near(start, box.Min.Z, 1e-9, what + ": starts"); Assert.Near(end, box.Max.Z, 1e-9, what + ": ends");
                if (both) Assert.RelNear(area(0) * 0.01, b.MassProperties(b.Split(made, new Plane3d(new Vec3d(0, 0, start + 0.01), Vec3d.UnitZ)).Negative!).Volume, 2e-3, what + ": whole at the start");
            }
            // With the sketch plane between start and end the outline is whole there and draws in both ways.
            {
                string what = $"{name}, from -4 to 6";
                var made = b.Extrude(On(region), -4, 6, Deg(7));
                var measured = K.Check(made, what, null, 0.02);
                Assert.RelNear(Sum(area, k, 6) + Sum(area, k, 4), measured.Volume, both ? 1e-10 : 1e-8, what);
                Assert.Equal(2 * (faces - 2) + 2, b.FaceCount(made), what + ": each side twice, and the two ends");
                if (occ == null) continue;
                var theirs = occ.Deserialize(b.ToOpenCascade(made));
                Assert.True(occ.IsValid(theirs, out var problem), $"{what}: OpenCascade's check ({problem})");
                if (both) Assert.RelNear(measured.Volume, occ.MassProperties(occ.Extrude(On(region), -4, 6, Deg(7))).Volume, 1e-7, what + ": OpenCascade's own");
            }
        }
    }

    [Test]
    public static void SeveralRegionsAndTheCombinedKernel()
    {
        var b = K.Brep;
        var two = On(Profiles.Rect(0, 0, 10, 10), new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(P(30, 5), 5) })));
        var made = b.Extrude(two, 0, 4, Deg(10));
        double k = Math.Tan(Deg(10));
        Assert.Equal(2, b.Solids(made).Count, "a solid for each region");
        Assert.RelNear(Sum(d => (10 - 2 * d) * (10 - 2 * d) + Math.PI * (5 - d) * (5 - d), k, 4), K.Check(made, "two regions", null, 0.02).Volume, 1e-10);

        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var hybrid = new HybridKernel(occ);
        // A taper that does not fit is refused by the combined kernel in the Tarazed kernel's words, and OpenCascade
        // is not asked: it would answer the first of these with two cones tip to tip (and call that valid), the
        // second with a body that fails its own check.
        var holed = new Region2d(Profiles.Rect(0, 0, 40, 30).Outer, new List<Loop2d> { new(new Curve2d[] { new CircleSeg2d(P(8, 15), 6) }) });
        Assert.True(Assert.Throws<KernelException>(() => hybrid.Extrude(On(new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(P(0, 0), 5) }))), 0, 20, Deg(20))).Message.Contains("to its centre"), "a circle drawn in past its centre");
        Assert.True(Assert.Throws<KernelException>(() => hybrid.Extrude(On(holed), 0, 10, Deg(12))).Message.Contains("run into each other"), "a hole grown through the edge");
        using (var theirs = occ.Extrude(On(holed), 0, 10, Deg(12))) Assert.False(occ.IsValid(theirs, out _), "OpenCascade's own answer to the hole grown through the edge");
        // The combined kernel's tapered extrude is the Tarazed kernel's own, and what follows it too.
        var body = hybrid.Extrude(On(Profiles.Rect(0, 0, 40, 30)), 0, 10, Deg(5));
        Assert.True(((HybridShape)body).IsNative, "a tapered extrude is the Tarazed kernel's own");
        var mesh = hybrid.Tessellate(body, TessellationOptions.Default);
        var top = Enumerable.Range(0, mesh.Edges.Count).Where(i => mesh.Edges[i].Points.All(p => p.Z > 9.99)).ToList();
        Assert.Equal(4, top.Count);
        var rounded = hybrid.Fillet(body, top, 1);
        Assert.True(((HybridShape)rounded).IsNative, "rounding the top of a tapered block");
        Assert.True(hybrid.IsValid(rounded, out var problem), problem);
        // An outline with a spline in it too, which OpenCascade cannot taper at all.
        var spline = On(Plate(SplineSeg2d.Interpolate(new[] { P(40, 0), P(50, 10), P(40, 20) })));
        Assert.True(((HybridShape)hybrid.Extrude(spline, 0, 10, Deg(5))).IsNative, "a tapered extrude of a spline outline");
        Assert.Throws<KernelException>(() => occ.Extrude(spline, 0, 10, Deg(5)));
    }

    /// <summary>A plate 40 by 20 whose right end is the spline, from (40, 0) to (40, 20) (as in SplineEndTests).</summary>
    private static Region2d Plate(SplineSeg2d spline) =>
        Outline(new LineSeg2d(P(0, 0), P(40, 0)), spline, new LineSeg2d(P(40, 20), P(0, 20)), new LineSeg2d(P(0, 20), P(0, 0)));

    [Test]
    public static void AnOutlineWithASplineInItIsTaperedToItsExactVolume()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        foreach (var (name, spline) in SplineEndTests.Splines())
        {
            // The spline's own edge, from the straight plate: the figure is worked out from it.
            var straight = b.Extrude(On(Plate(spline)), 0, 10);
            var edge = ((BrepShape)straight).Edges()[BlendCases.Pick(straight, m => Math.Abs(m.Z - 10) < 1e-9 && m.X > 40.5).Single()];
            double whole = b.MassProperties(straight).Volume;
            // Drawn in by `size` over a height of 10. (The fitted wavy one bends towards its inside in a radius of 1.1.)
            foreach (double size in name == "fitted, wavy" ? new[] { 0.5 } : new[] { 0.5, 1.0 })
            {
                string what = $"{name}, drawn in by {size} over 10";
                double k = size / 10;
                var made = b.Extrude(On(Plate(spline)), 0, 10, Math.Atan(k));
                var measured = K.Check(made, what, null, 0.02);
                Assert.RelNear(whole - SplineEndTests.Expected(edge, false, size, true) / k, measured.Volume, 2e-9, what);
                // (The top edge follows the spline moved in to 2e-10 mm with a spline of its own, of a few
                // hundred control points at most.)
                foreach (var rail in ((BrepShape)made).Edges().Select(x => x.Curve).OfType<BSpline3>().Where(c => c.Degree == 5))
                    Assert.True(rail.Poles.Length < 1200, $"{what}: a fitted edge of {rail.Poles.Length} control points");
                Assert.Equal(6, b.FaceCount(made), what + ": the faces a straight extrude has");
                Assert.RelNear(measured.Volume, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, what + ": saved and loaded");
                if (occ == null) continue;
                Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(made)), out var problem), $"{what}: OpenCascade's check ({problem})");
            }
        }
        // Splines that swing out past their corners (the corner turns the other way there), and both ways from the
        // sketch plane: sound, less than the straight plate, and passed by OpenCascade.
        foreach (var (name, spline) in SplineEndTests.Overshooting())
        {
            string what = $"{name}, from -4 to 6 at 5 degrees";
            var made = b.Extrude(On(Plate(spline)), -4, 6, Deg(5));
            double straight = b.MassProperties(b.Extrude(On(Plate(spline)), -4, 6)).Volume, volume = K.Check(made, what, null, 0.02).Volume;
            Assert.True(volume < straight && volume > 0.9 * straight, $"{what}: {volume} of {straight}");
            Assert.Equal(10, b.FaceCount(made), what);
            if (occ != null) Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(made)), out var problem), $"{what}: OpenCascade's check ({problem})");
        }
    }

    [Test]
    public static void WhatCannotBeTaperedIsRefusedInWords()
    {
        var b = K.Brep;
        string Refused(Region2d region, double height, double angle) => Assert.Throws<KernelException>(() => b.Extrude(On(region), 0, height, Deg(angle))).Message;
        // A rectangle 30 wide drawn in by more than 15 each side has lost two of its sides.
        Assert.True(Refused(Profiles.Rect(0, 0, 40, 30), 20, 40).Contains("shrinks to nothing"), "a rectangle drawn in too far");
        // A circle drawn in to its centre.
        Assert.True(Refused(new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(P(0, 0), 5) })), 20, 20).Contains("to its centre"), "a circle drawn in to a point");
        // A U whose legs are 4 apart, let out by 3 each: the legs run into each other.
        var u = Outline(new LineSeg2d(P(0, 0), P(24, 0)), new LineSeg2d(P(24, 0), P(24, 30)), new LineSeg2d(P(24, 30), P(14, 30)), new LineSeg2d(P(14, 30), P(14, 10)),
            new LineSeg2d(P(14, 10), P(10, 10)), new LineSeg2d(P(10, 10), P(10, 30)), new LineSeg2d(P(10, 30), P(0, 30)), new LineSeg2d(P(0, 30), P(0, 0)));
        string message = Refused(u, 10, -17);
        Assert.True(message.Contains("shrinks to nothing") || message.Contains("run into each other"), message);
        // A hole that grows through the side of its plate.
        var holed = new Region2d(Profiles.Rect(0, 0, 40, 30).Outer, new List<Loop2d> { new(new Curve2d[] { new CircleSeg2d(P(8, 15), 6) }) });
        Assert.True(Refused(holed, 10, 12).Contains("run into each other"), "a hole grown through the edge");
        // A spline that bends towards its inside in a radius of 1.1, drawn in by 2.
        var wavy = Plate(SplineEndTests.Splines().Single(x => x.Name == "fitted, wavy").Spline);
        Assert.True(Refused(wavy, 10, Math.Atan(0.2) * 180 / Math.PI).Contains("past its own bend"), "a spline drawn in past its bend");
        // An ellipse drawn in past the bend at the ends of its long axis (radius 12 · 12 / 20 = 7.2).
        Assert.True(Refused(new Region2d(new Loop2d(new Curve2d[] { new EllipseSeg2d(P(0, 0), 20, 12, 0) })), 10, 40).Contains("past its own bend"), "an ellipse drawn in past its bend");
        Assert.True(Assert.Throws<KernelException>(() => b.Extrude(On(Profiles.Rect(0, 0, 40, 30)), 0, 10, Deg(90))).Message.Contains("less than 90"), "a right angle");
    }
}
