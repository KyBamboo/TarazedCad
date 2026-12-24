using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Bodies with free-form faces, for hollowing and for moving their faces.</summary>
internal static class FreeFormCases
{
    private static Vec2d P(double x, double y) => new(x, y);
    /// <summary>A 40 × 20 block whose top side is a spline through five points.</summary>
    public static Loop2d Wavy() => new(new Curve2d[] { new LineSeg2d(P(0, 0), P(40, 0)), new LineSeg2d(P(40, 0), P(40, 20)), SplineSeg2d.Interpolate(new[] { P(40, 20), P(30, 26), P(20, 21), P(10, 27), P(0, 20) }), new LineSeg2d(P(0, 20), P(0, 0)) });
    private static PlanarProfile At(double z, Loop2d outline) => new(new Frame3d(new Vec3d(0, 0, z), Vec3d.UnitX, Vec3d.UnitY), new Region2d(outline));

    public static List<(string Name, Func<Shape> Make)> Bodies()
    {
        var b = K.Brep;
        return new List<(string, Func<Shape>)>
        {
            // The side of an extruded spline.
            ("wavy block", () => b.Extrude(At(0, Wavy()), 0, 12)),
            // The same drawn in as it rises: its side is a surface between the spline and a curve fitted to the spline moved in.
            ("tapered wavy block", () => b.Extrude(At(0, Wavy()), 0, 12, 0.08)),
            // A spline turned about an axis, flat at both ends.
            ("vase", () => b.Revolve(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new LineSeg2d(P(0, 0), P(6, 0)), SplineSeg2d.Interpolate(new[] { P(6, 0), P(10, 5), P(7, 12), P(5, 16) }), new LineSeg2d(P(5, 16), P(0, 16)), new LineSeg2d(P(0, 16), P(0, 0))))), new Axis3d(Vec3d.Zero, Vec3d.UnitY), MathX.TwoPi)),
            // A square below and a circle above: four lofted sides that meet at an edge below and run smoothly into each other above.
            ("square to round", () => b.Loft(new[] { At(0, Loop2d.Rectangle(P(-10, -10), P(10, 10))), At(20, Loop2d.Circle(P(0, 0), 6)) }, new LoftOptions())),
            // Three circles: one lofted side, closed round.
            ("barrel", () => b.Loft(new[] { At(0, Loop2d.Circle(P(0, 0), 8)), At(10, Loop2d.Circle(P(0, 0), 12)), At(20, Loop2d.Circle(P(0, 0), 7)) }, new LoftOptions())),
            // Half a squashed ball, its pole at the top.
            ("oval dome", () => OvalDome(15, 10, 8)),
            // A squashed cylinder.
            ("oval post", () => b.Transform(b.Cylinder(Frame3d.XY, 8, 15), Mat4d.Scale(new Vec3d(1.6, 1, 1)))),
            // A quarter ellipse turned about its own axis.
            ("turned oval", () => b.Revolve(new PlanarProfile(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ), new Region2d(new Loop2d(new LineSeg2d(P(0, 0), P(12, 0)), new EllipseSeg2d(Vec2d.Zero, 12, 8, 0, 0, Math.PI / 2), new LineSeg2d(P(0, 8), P(0, 0)))).Normalized()), new Axis3d(Vec3d.Zero, Vec3d.UnitZ), MathX.TwoPi)),
            // Two spline sides that meet in two sharp corners.
            ("leaf", () => b.Extrude(At(0, new Loop2d(new Curve2d[] { SplineSeg2d.Interpolate(new[] { P(0, 0), P(12, -4), P(24, 0), P(28, 10) }), SplineSeg2d.Interpolate(new[] { P(28, 10), P(20, 18), P(8, 16), P(0, 0) }) })), 0, 10)),
        };
    }

    public static Shape OvalDome(double a, double b, double c)
    {
        var ball = K.Brep.Transform(K.Brep.Sphere(Vec3d.Zero, 1), Mat4d.Scale(new Vec3d(a, b, c)));
        return K.Brep.Split(ball, new Plane3d(Vec3d.Zero, Vec3d.UnitZ)).Positive!;
    }

    /// <summary>A spline turned about an axis that comes to a point on the axis: a tip, not a smooth top.</summary>
    public static Shape Pointed() => K.Brep.Revolve(new PlanarProfile(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ), new Region2d(new Loop2d(new Curve2d[] { new LineSeg2d(P(0, 0), P(12, 0)), SplineSeg2d.Interpolate(new[] { P(12, 0), P(10.5, 4), P(6, 7.2), P(0, 8) }), new LineSeg2d(P(0, 8), P(0, 0)) }))), new Axis3d(Vec3d.Zero, Vec3d.UnitZ), MathX.TwoPi);

    public static List<Face> Faces(Shape s) => ((BrepShape)s).Solids.SelectMany(x => x.Faces).ToList();
    public static List<int> Flat(Shape s) { var f = Faces(s); return Enumerable.Range(0, f.Count).Where(i => f[i].Surface is PlaneSurface).ToList(); }
    public static List<int> Free(Shape s) { var f = Faces(s); return Enumerable.Range(0, f.Count).Where(i => f[i].Surface is not PlaneSurface).ToList(); }
}

/// <summary>
/// Shell and Offset Face on free-form faces: a spline side, a turned or lofted wall, a squashed cylinder or ball.
/// The face moved lies on the surface a fixed distance off its old one (<see cref="OffsetSurface"/>), kept as that
/// and nothing fitted, so the wall of a hollowed body is its thickness everywhere. Checked against figures worked
/// out apart from the kernel where there are any (the area a parallel curve encloses, the volume of a parallel
/// body), and for soundness everywhere.
/// </summary>
public static class FreeOffsetTests
{
    private static double Volume(Shape s) => K.Brep.MassProperties(s).Volume;

    [Test]
    public static void AnOffsetSurfaceIsItsBasisMovedAlongItsNormals()
    {
        foreach (var (name, make) in FreeFormCases.Bodies())
        {
            var body = make();
            foreach (var face in FreeFormCases.Faces(body).Where(f => f.Surface is not PlaneSurface))
                foreach (double d in new[] { 0.4, -0.4 })
                {
                    var moved = Retarget.Grown(face, d);
                    Assert.True(moved is OffsetSurface, $"{name}: {moved.GetType().Name}");
                    var chords = face.Loops.SelectMany(PlaneSplit.Chords).ToList();
                    double u0 = chords.Min(x => x.A.X), u1 = chords.Max(x => x.A.X), v0 = chords.Min(x => x.A.Y), v1 = chords.Max(x => x.A.Y);
                    for (int i = 0; i <= 6; i++)
                        for (int j = 0; j <= 6; j++)
                        {
                            double u = u0 + (u1 - u0) * i / 6, v = v0 + (v1 - v0) * j / 6;
                            moved.Eval(u, v, out var p, out var pu, out var pv);
                            var on = face.Surface.At(u, v);
                            // The distance off the basis, along the basis's normal, to the last digit.
                            Assert.Near(Math.Abs(d), Vec3d.Distance(p, on), 1e-12, $"{name} at ({u}, {v})");
                            // (On the side of the natural normal for a positive distance; not asked at a pole, where the basis has none of its own.)
                            if (j > 0 && j < 6) Assert.Near(d, Vec3d.Dot(p - on, face.Surface.Normal(u, v, 0.5 * (v0 + v1))), 1e-9, $"{name}: which side");
                            // Its own (u, v), from a guess beside it.
                            var back = moved.Inverse(p, new Vec2d(u + 0.01 * (u1 - u0), v + (j < 3 ? 0.01 : -0.01) * (v1 - v0)));
                            Assert.Near(0, Vec3d.Distance(moved.At(back.X, back.Y), p), 1e-10, $"{name}: the (u, v) of its own point");
                            // Its directions against the points beside (not at the very ends of the face, where
                            // a spline's piece ends and the two sides differ).
                            if (i == 0 || i == 6 || j == 0 || j == 6) continue;
                            double hu = 1e-6 * (u1 - u0), hv = 1e-6 * (v1 - v0);
                            var du = (moved.At(u + hu, v) - moved.At(u - hu, v)) / (2 * hu); var dv = (moved.At(u, v + hv) - moved.At(u, v - hv)) / (2 * hv);
                            Assert.Near(0, Vec3d.Distance(du, pu), 1e-6 * (1e-9 + pu.Length + pv.Length), $"{name}: direction along u");
                            Assert.Near(0, Vec3d.Distance(dv, pv), 1e-6 * (1e-9 + pu.Length + pv.Length), $"{name}: direction along v");
                        }
                    // Moved, turned, mirrored and scaled it is the offset of its basis so mapped.
                    var map = Mat4d.Translate(3, -2, 5) * Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.6) * Mat4d.Scale(new Vec3d(-1.5, 1.5, 1.5));
                    var mapped = moved.Transformed(map);
                    Assert.True(mapped is OffsetSurface, $"{name}: mapped to {mapped.GetType().Name}");
                    double um = 0.5 * (u0 + u1) + 0.1 * (u1 - u0), vm = 0.5 * (v0 + v1) + 0.1 * (v1 - v0);
                    Assert.Near(0, Vec3d.Distance(mapped.At(um, vm), map.TransformPoint(moved.At(um, vm))), 1e-10, $"{name}: mapped point");
                }
        }
        // The offset of an offset is the offset of the first basis by both distances.
        var wavy = FreeFormCases.Faces(FreeFormCases.Bodies()[0].Make()).First(f => f.Surface is ExtrusionSurface);
        var once = (OffsetSurface)Retarget.Grown(wavy, 0.3);
        var twice = new OffsetSurface(once, 0.2, once.UFirst, once.ULast, once.VFirst, once.VLast);
        Assert.True(twice.Basis is ExtrusionSurface);
        Assert.Near(0.5, twice.D, 1e-15);
    }

    [Test]
    public static void ASplineIsCarriedOnWithItsDirectionAndItsBend()
    {
        var side = (BSpline3)((ExtrusionSurface)FreeFormCases.Faces(FreeFormCases.Bodies()[0].Make()).First(f => f.Surface is ExtrusionSurface).Surface).Basis;
        var longer = Retarget.Carried(side, 5)!;
        // The same curve between its old ends.
        for (int i = 0; i <= 50; i++)
        {
            double t = side.First + (side.Last - side.First) * i / 50;
            Assert.Near(0, Vec3d.Distance(side.At(t), longer.At(t)), 1e-13);
        }
        // Each piece 5 long, and joined with the same direction and the same bend on both sides.
        Assert.Near(5, (longer.First - side.First) * -side.Deriv(side.First).Length, 1e-9);
        foreach (double at in new[] { side.First, side.Last })
        {
            double h = 1e-9 * (side.Last - side.First);
            Assert.Near(0, Vec3d.Distance(longer.Deriv(at - h), longer.Deriv(at + h)), 1e-6 * side.Deriv(at).Length);
            Assert.Near(0, Vec3d.Distance(longer.Deriv2(at - h), longer.Deriv2(at + h)), 1e-6 * (1 + side.Deriv2(at).Length));
        }
    }

    /// <summary>The length of an ellipse's outline, added up finely.</summary>
    private static double Around(double a, double b)
    {
        var (x, w) = Geo.GaussLegendre(16);
        double sum = 0;
        const int panels = 256;
        for (int p = 0; p < panels; p++)
            for (int i = 0; i < x.Length; i++)
            {
                double t = MathX.TwoPi * (p + 0.5 + 0.5 * x[i]) / panels;
                sum += w[i] * Math.Sqrt(a * a * Math.Sin(t) * Math.Sin(t) + b * b * Math.Cos(t) * Math.Cos(t)) * Math.PI / panels;
            }
        return sum;
    }

    [Test]
    public static void ASquashedPostMovedOutOrInHasTheAreaOfItsParallelCurve()
    {
        // An ellipse of 12.8 by 8 moved out by d encloses its own area and its outline's length times d and a circle
        // of radius d more (Steiner); moved in, the same with d negative. Exact for any oval, with no fitting in it.
        const double a = 12.8, b = 8, h = 15;
        var post = FreeFormCases.Bodies().First(x => x.Name == "oval post").Make();
        double area = Math.PI * a * b, around = Around(a, b);
        double Within(double d) => area + around * d + Math.PI * d * d;
        foreach (double d in new[] { 0.5, -0.5, 2, -2 })
        {
            var moved = K.Brep.OffsetFaces(post, FreeFormCases.Free(post), d);
            K.Check(moved, $"oval post, side moved by {d}");
            Assert.Equal(3, K.Brep.FaceCount(moved));
            Assert.RelNear(Within(d) * h, Volume(moved), 1e-10, $"oval post, side moved by {d}");
        }
        // Hollowed with a wall of 1, open at the top and closed.
        var open = K.Brep.Shell(post, new[] { FreeFormCases.Flat(post)[^1] }, 1);
        K.Check(open, "oval post hollowed");
        // (The inside's rim, where it comes out through the top, is a curve followed to the kernel's tolerance.)
        Assert.RelNear(area * h - Within(-1) * (h - 1), Volume(open), 2e-8, "oval post hollowed");
        var closed = K.Brep.Shell(post, Array.Empty<int>(), 1);
        K.Check(closed, "oval post hollowed, closed");
        Assert.RelNear(area * h - Within(-1) * (h - 2), Volume(closed), 1e-10, "oval post hollowed, closed");
        // Further in than its ends bend (b²/a = 5 there): refused, for that reason.
        var folded = Assert.Throws<KernelException>(() => K.Brep.OffsetFaces(post, FreeFormCases.Free(post), -5.5));
        Assert.True(folded.Message.Contains("fold over itself"), folded.Message);
    }

    /// <summary>
    /// The area of half an ellipsoid (the half above its middle) and the sum of its mean curvature over it: what the
    /// volume between it and the surface a distance inside it is made of, t·S − t²·M + t³·2π/3 (Steiner again; the
    /// last term is a third of the surface's whole turning, 2π for a half).
    /// </summary>
    private static (double S, double M) HalfEllipsoid(double a, double b, double c)
    {
        var (x, w) = Geo.GaussLegendre(16);
        const int panels = 24;
        double area = 0, mean = 0;
        for (int pu = 0; pu < panels; pu++)
            for (int pv = 0; pv < panels; pv++)
                for (int i = 0; i < x.Length; i++)
                    for (int j = 0; j < x.Length; j++)
                    {
                        double u = MathX.TwoPi * (pu + 0.5 + 0.5 * x[i]) / panels, v = 0.5 * Math.PI * (pv + 0.5 + 0.5 * x[j]) / panels;
                        double weight = w[i] * w[j] * (Math.PI / panels) * (0.25 * Math.PI / panels);
                        double cu = Math.Cos(u), su = Math.Sin(u), cv = Math.Cos(v), sv = Math.Sin(v);
                        Vec3d du = new(-a * cv * su, b * cv * cu, 0), dv = new(-a * sv * cu, -b * sv * su, c * cv);
                        Vec3d duu = new(-a * cv * cu, -b * cv * su, 0), duv = new(a * sv * su, -b * sv * cu, 0), dvv = new(-a * cv * cu, -b * cv * su, -c * sv);
                        var n = Vec3d.Cross(du, dv);
                        double len = n.Length;
                        n /= len;
                        double e = Vec3d.Dot(du, du), f = Vec3d.Dot(du, dv), g = Vec3d.Dot(dv, dv);
                        double l = Vec3d.Dot(duu, n), m = Vec3d.Dot(duv, n), q = Vec3d.Dot(dvv, n);
                        area += weight * len;
                        mean += weight * len * Math.Abs((e * q - 2 * f * m + g * l) / (2 * (e * g - f * f)));
                    }
        return (area, mean);
    }

    [Test]
    public static void AnOvalDomeHollowedHasItsWallTheThicknessEverywhere()
    {
        foreach (var (a, b, c, t) in new[] { (15.0, 10.0, 8.0, 1.0), (30.0, 20.0, 20.0, 2.0), (12.0, 12.0, 8.0, 1.0) })
        {
            // (The third is a quarter ellipse turned about its axis: a turned surface, not a squashed ball.)
            var dome = a == b ? FreeFormCases.Bodies().First(x => x.Name == "turned oval").Make() : FreeFormCases.OvalDome(a, b, c);
            var (area, mean) = HalfEllipsoid(a, b, c);
            double wall = area * t - mean * t * t + MathX.TwoPi / 3 * t * t * t;
            string what = $"dome {a} × {b} × {c}, wall {t}";
            var open = K.Brep.Shell(dome, FreeFormCases.Flat(dome), t);
            K.Check(open, what);
            Assert.Equal(3, K.Brep.FaceCount(open), $"{what}: outside, inside and the rim");
            // (Its inner rim is a curve followed to the kernel's tolerance, not a circle or an ellipse: that is what
            // the volume is good to.)
            Assert.RelNear(wall, Volume(open), 5e-8, what);
            // The inner face is the offset surface itself: every point of it the thickness from the outside.
            var inner = FreeFormCases.Faces(open).First(f => f.Surface is OffsetSurface);
            var outer = FreeFormCases.Faces(dome).First(f => f.Surface is not PlaneSurface).Surface;
            // (The two have the same (u, v): a point of the inside is the outside's point there, moved along the
            // outside's normal.)
            for (int i = 0; i < 12; i++)
                for (int j = 1; j < 8; j++)
                {
                    double u = MathX.TwoPi * i / 12, v = 0.5 * Math.PI * j / 8;
                    Vec3d p = inner.Surface.At(u, v), q = outer.At(u, v);
                    Assert.Near(t, Vec3d.Distance(p, q), 1e-12, $"{what}: wall thickness");
                    Assert.Near(t, Math.Abs(Vec3d.Dot(p - q, outer.Normal(u, v))), 1e-10, $"{what}: straight in from the outside");
                }
            // Moved out by the same: the same sums with the sign of the middle one changed, and the whole of the last.
            var grown = K.Brep.OffsetFaces(dome, FreeFormCases.Free(dome), t);
            K.Check(grown, what + ", grown");
            Assert.RelNear(Volume(dome) + area * t + mean * t * t + MathX.TwoPi / 3 * t * t * t, Volume(grown), 5e-8, what + ", grown");
        }
    }

    /// <summary>
    /// What a flat outline with one spline side encloses after the spline is moved along its normals by d, between
    /// the two straight sides it ends on: worked out from the spline itself (carried on as the kernel carries it
    /// on, since the moved curve has to reach those sides), with none of the kernel's surfaces or edges in it.
    /// </summary>
    /// <param name="across">The coordinate that runs along the spline's chord, and <paramref name="up"/> the one square to it, of a point.</param>
    internal static double UnderParallel(BSpline3 spline, double d, Func<Vec3d, double> across, Func<Vec3d, double> up, double from, double to, Func<double, double, double> band)
    {
        var longer = d == 0 ? spline : Retarget.Carried(spline, 12 * Math.Abs(d))!;   // (not moved at all: as it is)
        double middle = 0.5 * (spline.First + spline.Last);
        // The side "outside" is on: the left of the direction of travel or the right, told at the middle.
        Vec2d Flat(Vec3d p) => new(across(p), up(p));
        Vec2d Left(double t) { var r = Flat(longer.Deriv(t)); return new Vec2d(-r.Y, r.X) / r.Length; }
        double sign = Left(middle).Y > 0 ? 1 : -1;
        Vec2d Moved(double t) => Flat(longer.At(t)) + Left(t) * (sign * d);
        // Where the moved curve crosses the two sides.
        double Cross(double level, double near)
        {
            double t = near;
            for (int it = 0; it < 80; it++)
            {
                double h = 1e-7 * (longer.Last - longer.First), slope = (Moved(t + h).X - Moved(t - h).X) / (2 * h), step = (Moved(t).X - level) / slope;
                t -= step;
                if (Math.Abs(step) < 1e-15 * (longer.Last - longer.First)) break;
            }
            return t;
        }
        double ta = Cross(from, spline.First), tb = Cross(to, spline.Last);
        var cuts = new List<double> { ta };
        cuts.AddRange(longer.Breaks(Math.Min(ta, tb), Math.Max(ta, tb)).OrderBy(k => ta < tb ? k : -k));
        cuts.Add(tb);
        var (x, w) = Geo.GaussLegendre(16);
        double sum = 0;
        for (int k = 0; k + 1 < cuts.Count; k++)
        {
            const int panels = 16;
            for (int p = 0; p < panels; p++)
                for (int i = 0; i < x.Length; i++)
                {
                    double lo = cuts[k] + (cuts[k + 1] - cuts[k]) * p / panels, hi = cuts[k] + (cuts[k + 1] - cuts[k]) * (p + 1) / panels;
                    double t = 0.5 * (lo + hi) + 0.5 * (hi - lo) * x[i], h = 1e-6 * (hi - lo);
                    // (The moved curve's rate across, from the points beside: its formula has the spline's bend in it.)
                    Vec2d rate = (Moved(t + h) - Moved(t - h)) / (2 * h), at = Moved(t);
                    sum += 0.5 * (hi - lo) * w[i] * band(at.X, at.Y) * rate.X;
                }
        }
        return Math.Abs(sum);
    }

    [Test]
    public static void ASplineSideMovedOutOrInEnclosesWhatItsParallelCurveDoes()
    {
        // The wavy block: its outline is the strip under the spline, from x = 0 to x = 40; times its height.
        var block = FreeFormCases.Bodies()[0].Make();
        var side = FreeFormCases.Faces(block).First(f => f.Surface is ExtrusionSurface);
        var spline = (BSpline3)((ExtrusionSurface)side.Surface).Basis;
        foreach (double d in new[] { 0.5, -0.5, 1.5 })
        {
            var moved = K.Brep.OffsetFaces(block, FreeFormCases.Free(block), d);
            K.Check(moved, $"wavy block, side moved by {d}");
            Assert.Equal(6, K.Brep.FaceCount(moved));
            double area = UnderParallel(spline, d, p => p.X, p => p.Y, 40, 0, (_, y) => y);
            // (The two edges of the moved side on the top and bottom are curves followed to the kernel's tolerance.)
            Assert.RelNear(area * 12, Volume(moved), 2e-8, $"wavy block, side moved by {d}");
        }
        // The vase: a spline turned about an axis. Each bit of the moved outline sweeps a disc: π·r²·dz.
        var vase = FreeFormCases.Bodies().First(x => x.Name == "vase").Make();
        var turned = (RevolutionSurface)FreeFormCases.Faces(vase).First(f => f.Surface is RevolutionSurface).Surface;
        var outline = (BSpline3)turned.Gen;
        double z0 = outline.At(outline.First).Z, z1 = outline.At(outline.Last).Z;
        foreach (double d in new[] { 0.5, -0.5 })
        {
            var moved = K.Brep.OffsetFaces(vase, FreeFormCases.Free(vase), d);
            K.Check(moved, $"vase, wall moved by {d}");
            // (The outline lies in the half-plane of x and z about the z axis: x is its distance from the axis.)
            Assert.Near(0, Math.Abs(outline.At(0.3 * outline.First + 0.7 * outline.Last).Y), 1e-12);
            double volume = UnderParallel(outline, d, p => p.Z, p => p.X, z0, z1, (_, r) => Math.PI * r * r);
            Assert.RelNear(volume, Volume(moved), 2e-8, $"vase, wall moved by {d}");
        }
    }

    [Test]
    public static void FreeFormBodiesAreHollowedAndTheirFacesMoved()
    {
        // Each body hollowed with a wall of 1 open at its last flat face, hollowed closed, and its free-form faces
        // moved out and in by 0.5: a sound body with a closed mesh every time, and the volume it had when this was
        // written (those with a figure of their own are in the tests above). OpenCascade makes twenty of these
        // thirty-six, three of them with another volume by a tenth and more.
        var volumes = new Dictionary<string, double[]>
        {
            ["wavy block"] = new[] { 2389.359691, 3243.985379, 12095.101382, 11477.015316 },
            ["tapered wavy block"] = new[] { 2347.365192, 3090.035808, 11342.431511, 10738.429304 },
            ["vase"] = new[] { 974.556502, 1027.825348, 3919.342104, 2962.333550 },
            ["square to round"] = new[] { 1434.220802, 1515.885976, 5477.652492, 4282.356214 },
            ["barrel"] = new[] { 1551.677608, 1668.163850, 7794.629688, 6331.536332 },
            ["oval dome"] = new[] { 678.083141, 1070.366255, 2904.445855, 2157.379430 },
            ["oval post"] = new[] { 1204.769369, 1463.392013, 5333.902601, 4340.631976 },
            ["turned oval"] = new[] { 646.427421, 1023.903487, 2785.926125, 2073.396627 },
            ["leaf"] = new[] { 1190.086363, 1606.611411, 5349.250239, 4544.142721 },
        };
        foreach (var (name, make) in FreeFormCases.Bodies())
        {
            var body = make();
            var free = FreeFormCases.Free(body);
            var made = new (string What, Shape S)[]
            {
                ("hollowed", K.Brep.Shell(body, new[] { FreeFormCases.Flat(body)[^1] }, 1)),
                ("hollowed, closed", K.Brep.Shell(body, Array.Empty<int>(), 1)),
                ("faces out", K.Brep.OffsetFaces(body, free, 0.5)),
                ("faces in", K.Brep.OffsetFaces(body, free, -0.5)),
            };
            for (int i = 0; i < made.Length; i++)
            {
                K.Check(made[i].S, $"{name}, {made[i].What}");
                Assert.Near(volumes[name][i], Volume(made[i].S), 2e-5, $"{name}, {made[i].What}");
            }
            // The faces moved out and back again: the body it was.
            Assert.RelNear(Volume(body), Volume(K.Brep.OffsetFaces(made[2].S, FreeFormCases.Free(made[2].S), -0.5)), 1e-7, $"{name}: out and back");
        }
        // A wall that comes to a point cannot be moved off itself, and says so.
        var tip = FreeFormCases.Pointed();
        foreach (var attempt in new Action[] { () => K.Brep.Shell(tip, FreeFormCases.Flat(tip), 1), () => K.Brep.OffsetFaces(tip, FreeFormCases.Free(tip), 0.5) })
            Assert.True(Assert.Throws<KernelException>(attempt).Message.Contains("comes to a point"));
    }

    [Test]
    public static void AHollowedFreeFormBodyIsSavedMovedScaledWrittenAndDrilled()
    {
        OcctKernel.TryCreate(out var occ, out _);
        foreach (string name in new[] { "wavy block", "vase", "square to round", "oval dome" })
        {
            var body = FreeFormCases.Bodies().First(x => x.Name == name).Make();
            var hollow = K.Brep.Shell(body, new[] { FreeFormCases.Flat(body)[^1] }, 1);
            double v = Volume(hollow);
            // Saved and read again: the same body, offset faces and all. (To the last digit but one or two, not to
            // the last: since v108 the search for the place on a spline surface under a point stops where its steps
            // are down to rounding, which leaves that place's own last digit to where the search set out from, and
            // a body read again sets out from the traces it has worked out afresh.)
            var again = K.Brep.Deserialize(K.Brep.Serialize(hollow));
            K.Check(again, name + ", read again");
            Assert.RelNear(v, Volume(again), 1e-13, name + ", read again");
            Assert.True(FreeFormCases.Faces(again).Any(f => f.Surface is OffsetSurface), name + ": its inside is still an offset surface");
            // Moved, turned, mirrored and scaled the inside is still the offset of the outside.
            var moved = K.Brep.Transform(hollow, Mat4d.Translate(5, 3, 1) * Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.7) * Mat4d.Scale(new Vec3d(-2, 2, 2)));
            K.Check(moved, name + ", moved");
            Assert.RelNear(8 * v, Volume(moved), 1e-8, name + ", moved");
            Assert.True(FreeFormCases.Faces(moved).Any(f => f.Surface is OffsetSurface));
            // Scaled unequally it is no longer the offset of anything: a spline surface that follows it.
            var squashed = K.Brep.Transform(hollow, Mat4d.Scale(new Vec3d(1, 1.5, 0.8)));
            K.Check(squashed, name + ", squashed");
            Assert.RelNear(1.2 * v, Volume(squashed), 1e-8, name + ", squashed");
            Assert.False(FreeFormCases.Faces(squashed).Any(f => f.Surface is OffsetSurface));
            // Written to a STEP file and read back by this kernel.
            string path = Path.Combine(Path.GetTempPath(), $"tarazed-offset-{Guid.NewGuid():N}.step");
            try
            {
                K.Brep.ExportStep(path, new[] { new ExportItem(name, hollow, null, Mat4d.Identity) });
                var read = K.Brep.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(x => x.Node.Bodies).Select(x => x.Shape).First(x => x != null)!;
                K.Check(read, name + ", from STEP");
                Assert.RelNear(v, Volume(read), 1e-7, name + ", from STEP");
            }
            finally { File.Delete(path); }
            // A hole drilled right through both walls.
            var box = K.Brep.Bounds(hollow);
            var centre = (box.Min + box.Max) * 0.5;
            var drilled = K.Brep.Boolean(BooleanOp.Subtract, hollow, new[] { K.Brep.Cylinder(new Frame3d(new Vec3d(box.Min.X - 5, centre.Y, centre.Z), Vec3d.UnitY, Vec3d.UnitZ), 1.5, box.Size.X + 10) });
            K.Check(drilled, name + ", drilled");
            Assert.True(Volume(drilled) < v - 5, name + ", drilled");
            // Handed to OpenCascade: a body it finds valid. (Its own measure of a spline wall is a part in a few
            // thousand off, as of any; it is asked only whether the body is sound.)
            if (occ != null)
            {
                var theirs = occ.Deserialize(K.Brep.ToOpenCascade(hollow));
                Assert.True(occ.IsValid(theirs, out var why), $"{name}, handed to OpenCascade: {why}");
                Assert.RelNear(v, occ.MassProperties(theirs).Volume, 1e-3, name + ", handed to OpenCascade");
            }
        }
    }

    [Test]
    public static void ATurnedOvalAnswersWithTheHalfOfItsCurveTheCallerMeans()
    {
        // An ellipse turned about its own axis has every point twice: at (u, v) and half a turn round on the
        // ellipse's other half, the natural normal pointing the opposite way. A point beside the surface is asked
        // which side it is on by that normal, and must be told the same from any guess at its u.
        var surface = FreeFormCases.Faces(FreeFormCases.Bodies().First(x => x.Name == "turned oval").Make()).First(f => f.Surface is RevolutionSurface).Surface;
        for (int i = 0; i < 12; i++)
            for (int j = 1; j < 8; j++)
            {
                double u = MathX.TwoPi * i / 12, v = 0.5 * Math.PI * j / 8;
                var p = surface.At(u, v) + surface.Normal(u, v) * 0.3;
                foreach (double guess in new[] { u, u + 1, u + Math.PI, u - 2 })
                {
                    var uv = surface.Inverse(p, new Vec2d(guess, 0.25 * Math.PI));
                    Assert.Near(v, uv.Y, 1e-9, "the half of the ellipse the guess is on");
                    Assert.Near(0.3, surface.Offset(p, new Vec2d(guess, 0.25 * Math.PI)), 1e-9, "the side of the surface");
                }
            }
    }

    /// <summary>
    /// An offset further in than its basis bends has come out the other side of the centres of curvature: a smooth
    /// surface again, facing the other way. A cylinder of radius 2 about Z, moved 3 towards its axis, is the
    /// cylinder of radius 1 with every point on the far side of the axis from where it started; moved 2, it is the
    /// axis itself, which is no surface (a crease all over). Files from other programs have such faces (the small
    /// rounds of a hollowed bottle), and a point's place on one has to be found: it is where the point is furthest
    /// from the basis, not nearest.
    /// </summary>
    [Test]
    public static void AnOffsetThroughTheCentresOfCurvatureIsASurfaceToo()
    {
        var cylinder = new CylinderSurface(Vec3d.Zero, new Vec3d(2, 0, 0), new Vec3d(0, 2, 0), Vec3d.UnitZ);
        // (Its natural normal points away from the axis: at u = 0 it is +X.)
        Assert.Near(0, Vec3d.Distance(cylinder.Normal(0, 5), Vec3d.UnitX), 1e-12, "the cylinder's normal");
        var nearer = new OffsetSurface(cylinder, -1, 0, MathX.TwoPi, 0, 10);
        var onAxis = new OffsetSurface(cylinder, -2, 0, MathX.TwoPi, 0, 10);
        var through = new OffsetSurface(cylinder, -3, 0, MathX.TwoPi, 0, 10);
        Assert.True(!nearer.Folds(0, MathX.TwoPi, 0, 10) && !nearer.Creases(0, MathX.TwoPi, 0, 10), "1 in from radius 2: neither folded nor creased");
        Assert.True(onAxis.Folds(0, MathX.TwoPi, 0, 10) && onAxis.Creases(0, MathX.TwoPi, 0, 10), "2 in from radius 2: a crease");
        Assert.True(through.Folds(0, MathX.TwoPi, 0, 10) && !through.Creases(0, MathX.TwoPi, 0, 10), "3 in from radius 2: through, and no crease");

        // Its points: radius 1, on the far side of the axis.
        foreach (double u in new[] { 0.0, 1.0, 2.5, 4.0 })
        {
            var p = through.At(u, 5);
            Assert.Near(0, Vec3d.Distance(p, new Vec3d(-Math.Cos(u), -Math.Sin(u), 5)), 1e-12, $"the point at u = {u}");
            // Found again without being told where to look, and from nearby.
            foreach (var hint in new[] { new Vec2d(double.NaN, double.NaN), new Vec2d(u + 0.2, 4) })
            {
                var uv = through.Inverse(p, hint);
                Assert.Near(0, Vec3d.Distance(through.At(uv.X, uv.Y), p), 1e-9, $"u = {u}: the place found is the point");
                double turns = (uv.X - u) / MathX.TwoPi;
                Assert.Near(0, turns - Math.Round(turns), 1e-9, $"u = {u}: at its own u");
                Assert.Near(5, uv.Y, 1e-9, $"u = {u}: at its own v");
            }
            // Its normal is its own (∂u × ∂v): turned round against the basis's, since going round it now runs the other way.
            through.Eval(u, 5, out _, out var pu, out var pv);
            Assert.True(Vec3d.Dot(through.Normal(u, 5), Vec3d.Cross(pu, pv)) > 0, $"u = {u}: the normal is the surface's own");
            Assert.Near(0, Vec3d.Distance(through.Normal(u, 5), new Vec3d(-Math.Cos(u), -Math.Sin(u), 0)), 1e-9, $"u = {u}: it points away from the axis");
        }
    }

    /// <summary>
    /// At a pole of the basis (all its u at one point) the offset has one point too, where the basis is smooth
    /// there: the pole moved along the normal at the pole. An eighth of a ball of radius 1 as one rational spline
    /// patch, its pole on +Z; moved 0.2 along its normal the whole patch is at 1.2 (or 0.8) from the middle, the
    /// pole included, from whichever u it is asked for.
    /// </summary>
    [Test]
    public static void AnOffsetHasOnePointAtItsBasissPole()
    {
        double h = Math.Sqrt(0.5);
        var poles = new Vec3d[3, 3]; var weights = new double[3, 3];
        // The quarter circle from +X to the pole, (r, z) with weights 1, √½, 1, turned a quarter of the way round Z.
        var arc = new (double R, double Z, double W)[] { (1, 0, 1), (1, 1, h), (0, 1, 1) };
        for (int j = 0; j < 3; j++)
        {
            poles[0, j] = new Vec3d(arc[j].R, 0, arc[j].Z); weights[0, j] = arc[j].W;
            poles[1, j] = new Vec3d(arc[j].R, arc[j].R, arc[j].Z); weights[1, j] = arc[j].W * h;
            poles[2, j] = new Vec3d(0, arc[j].R, arc[j].Z); weights[2, j] = arc[j].W;
        }
        var knots = new double[] { 0, 0, 0, 1, 1, 1 };
        var ball = new BSplineSurface(2, 2, knots, knots, poles, weights);
        foreach (var (u, v) in new[] { (0.2, 0.3), (0.7, 0.6), (0.5, 0.95) }) Assert.Near(1, ball.At(u, v).Length, 1e-12, "the patch is the ball");
        Assert.Near(0, Vec3d.Distance(ball.At(0.3, 1), Vec3d.UnitZ), 1e-12, "its pole");

        foreach (double d in new[] { 0.2, -0.2 })
        {
            var off = new OffsetSurface(ball, d, 0, 1, 0, 1);
            // Which side the patch's own normal is on: read off a point in its middle.
            double radius = off.At(0.5, 0.5).Length;
            Assert.Near(0.2, Math.Abs(radius - 1), 1e-12, $"moved {d}: the middle of the patch");
            foreach (var (u, v) in new[] { (0.2, 0.3), (0.7, 0.6), (0.5, 0.95), (0.9, 0.999999) })
                Assert.Near(radius, off.At(u, v).Length, 1e-9, $"moved {d}: at ({u}, {v})");
            foreach (double u in new[] { 0.0, 0.1, 0.5, 0.9, 1.0 })
            {
                off.Eval(u, 1, out var p, out var pu, out _);
                Assert.Near(0, Vec3d.Distance(p, Vec3d.UnitZ * radius), 1e-9, $"moved {d}: the pole, asked for at u = {u}");
                Assert.True(pu.Length < 1e-6, $"moved {d}: nothing moves on going round the pole (u = {u}: {pu.Length:G3})");
            }
        }
    }
}
