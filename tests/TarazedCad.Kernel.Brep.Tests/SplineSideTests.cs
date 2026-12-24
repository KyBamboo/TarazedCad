using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Bodies with a spline for a side (a sketch with a spline in it, extruded): hollowed, the side moved, the side
/// drafted (v198). Every volume here is worked out a second way from the spline alone, as the area its parallel
/// curve encloses, with none of the kernel's surfaces, edges or sections in it.
/// </summary>
public static class SplineSideTests
{
    private static Vec2d P(double x, double y) => new(x, y);

    /// <summary>A post whose outline is one closed spline, smooth all the way round: 16 high, from z = −8.</summary>
    internal static Shape Post() => K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] {
        new SplineSeg2d(new List<Vec2d> { P(10, 0), P(10, 8), P(-2, 12), P(-12, 0), P(-2, -12), P(10, -8), P(10, 0) }) }))), -8, 8);

    /// <summary>An arch: a straight base and a spline over it, meeting in two corners: 12 high, from z = 0.</summary>
    internal static Shape Arch() => K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] {
        new LineSeg2d(P(-15, 0), P(15, 0)), new SplineSeg2d(new List<Vec2d> { P(15, 0), P(11, 9), P(0, 14), P(-11, 9), P(-15, 0) }) }))), 0, 12);

    private static double Volume(Shape s) => K.Brep.MassProperties(s).Volume;
    private static List<Face> All(Shape s) => ((BrepShape)s).Faces.ToList();
    private static List<int> Which(Shape s, Func<Face, bool> want) => Enumerable.Range(0, All(s).Count).Where(k => want(All(s)[k])).ToList();
    private static bool Faces(Face f, double z) => f.Surface is PlaneSurface && Math.Abs(f.Outward(0, 0).Normalized().Z - z) < 1e-9;
    private static BSpline3 Side(Shape s) => (BSpline3)((ExtrusionSurface)All(s).First(f => f.Surface is ExtrusionSurface).Surface).Basis;

    /// <summary>
    /// The spline's parallel curve, the distance to the side the given point is on (less than nothing: to the other
    /// side), as a many-sided outline. Each point is the spline's own point moved square to the spline there.
    /// </summary>
    private static List<Vec2d> Parallel(BSpline3 c, double d, Vec2d within, int n = 200000)
    {
        double middle = 0.5 * (c.First + c.Last);
        Vec2d Left(double t) { var r = c.Deriv(t); return new Vec2d(-r.Y, r.X) / Math.Sqrt(r.X * r.X + r.Y * r.Y); }
        var m = c.At(middle);
        double sign = Vec2d.Dot(Left(middle), within - new Vec2d(m.X, m.Y)) > 0 ? 1 : -1;
        var list = new List<Vec2d>(n + 1);
        for (int k = 0; k <= n; k++)
        {
            double t = c.First + (c.Last - c.First) * k / n;
            var p = c.At(t);
            list.Add(new Vec2d(p.X, p.Y) + Left(t) * (sign * d));
        }
        return list;
    }

    /// <summary>The area of an outline (closed straight across from its last point to its first) above a level of y.</summary>
    private static double Above(List<Vec2d> outline, double floor)
    {
        double sum = 0;
        for (int k = 0; k < outline.Count; k++)
        {
            Vec2d a = outline[k], b = outline[(k + 1) % outline.Count];
            bool ina = a.Y >= floor, inb = b.Y >= floor;
            if (!ina && !inb) continue;
            // (The part of the side above the level; what the level itself closes it with lies along y = floor and
            // adds nothing to the sum once y is measured from there.)
            if (ina != inb)
            {
                var cut = a + (b - a) * ((floor - a.Y) / (b.Y - a.Y));
                if (ina) b = cut; else a = cut;
            }
            sum += 0.5 * (a.X * (b.Y - floor) - b.X * (a.Y - floor));
        }
        return Math.Abs(sum);
    }

    /// <summary>The length of a closed spline and the area inside it.</summary>
    private static (double Length, double Area) Round(BSpline3 c)
    {
        var (x, w) = Geo.GaussLegendre(16);
        var cuts = new List<double> { c.First };
        cuts.AddRange(c.Breaks(c.First, c.Last).OrderBy(k => k));
        cuts.Add(c.Last);
        double length = 0, area = 0;
        for (int k = 0; k + 1 < cuts.Count; k++)
            for (int i = 0; i < x.Length; i++)
            {
                double t = 0.5 * (cuts[k] + cuts[k + 1]) + 0.5 * (cuts[k + 1] - cuts[k]) * x[i], weight = 0.5 * (cuts[k + 1] - cuts[k]) * w[i];
                Vec3d p = c.At(t), r = c.Deriv(t);
                length += weight * r.Length;
                area += weight * 0.5 * (p.X * r.Y - p.Y * r.X);
            }
        return (length, Math.Abs(area));
    }

    /// <summary>A sum over heights from one to another of what a function gives at each (Gauss, in four stretches).</summary>
    private static double Over(double from, double to, Func<double, double> f)
    {
        var (x, w) = Geo.GaussLegendre(8);
        double sum = 0;
        for (int p = 0; p < 4; p++)
            for (int i = 0; i < x.Length; i++)
            {
                double lo = from + (to - from) * p / 4, hi = from + (to - from) * (p + 1) / 4;
                sum += 0.5 * (hi - lo) * w[i] * f(0.5 * (lo + hi) + 0.5 * (hi - lo) * x[i]);
            }
        return sum;
    }

    [Test]
    public static void APostWithASplineOutlineIsHollowedAndItsSideMoved()
    {
        var b = K.Brep;
        var post = Post();
        var (length, area) = Round(Side(post));
        Assert.RelNear(16 * area, Volume(post), 1e-10, "the post itself");
        var top = Which(post, f => Faces(f, 1));
        var wall = Which(post, f => f.Surface is ExtrusionSurface);
        // A closed curve's parallel curve, where it does not fold, encloses A − L·d + π·d² (d inwards).
        double Inside(double d) => area - length * d + Math.PI * d * d;

        var open = b.Shell(post, top, 0.8);
        K.Check(open, "post, hollowed, top open");
        Assert.Equal(5, b.FaceCount(open), "outside, bottom, rim, inside, floor");
        Assert.RelNear(16 * area - 15.2 * Inside(0.8), Volume(open), 2e-8, "post, hollowed, top open");
        // The inside is the offset of the outside: the same (u, v), every point the wall from the outside's.
        var inner = (OffsetSurface)All(open).First(f => f.Surface is OffsetSurface).Surface;
        var outer = All(post).First(f => f.Surface is ExtrusionSurface).Surface;
        for (int i = 0; i < 24; i++)
        {
            double u = inner.UFirst + (inner.ULast - inner.UFirst) * (i + 0.5) / 24, v = 0.5 * (inner.VFirst + inner.VLast);
            Vec3d p = inner.At(u, v), q = outer.At(u, v);
            Assert.Near(0.8, Vec3d.Distance(p, q), 1e-12, "wall thickness");
            Assert.Near(0.8, Math.Abs(Vec3d.Dot(p - q, outer.Normal(u, v))), 1e-10, "straight in from the outside");
        }

        var closed = b.Shell(post, new List<int>(), 0.8);
        K.Check(closed, "post, hollowed, closed");
        Assert.RelNear(16 * area - 14.4 * Inside(0.8), Volume(closed), 2e-8, "post, hollowed, closed");

        foreach (double d in new[] { 0.5, -0.5, 1.5 })
        {
            var moved = b.OffsetFaces(post, wall, d);
            K.Check(moved, $"post, side moved by {d}");
            Assert.Equal(3, b.FaceCount(moved));
            Assert.RelNear(16 * Inside(-d), Volume(moved), 2e-8, $"post, side moved by {d}");
        }
    }

    [Test]
    public static void ASplineSideIsDraftedAsALeaningWall()
    {
        var b = K.Brep;
        var post = Post();
        var (length, area) = Round(Side(post));
        var wall = Which(post, f => f.Surface is ExtrusionSurface);
        // The outline at a height is the spline's parallel curve, tan(angle) times the height above the neutral
        // plane inwards: A − L·t·h + π·t²·h², summed over the heights.
        foreach (var (degrees, neutral) in new[] { (5.0, -8.0), (-3.0, -8.0), (4.0, 0.0), (2.0, 8.0) })
        {
            double t = Math.Tan(degrees * Math.PI / 180), lo = -8 - neutral, hi = 8 - neutral;
            var made = b.Draft(post, wall, Vec3d.UnitZ, new Plane3d(new Vec3d(0, 0, neutral), Vec3d.UnitZ), degrees * Math.PI / 180);
            string what = $"post, side drafted {degrees}° from z = {neutral}";
            K.Check(made, what);
            Assert.Equal(3, b.FaceCount(made), what);
            Assert.RelNear(16 * area - length * t * (hi * hi - lo * lo) / 2 + Math.PI * t * t * (hi * hi * hi - lo * lo * lo) / 3, Volume(made), 2e-8, what);
        }
        // Leaning in further than the outline bends, the wall would fold over itself: refused, and why.
        var e = Assert.Throws<KernelException>(() => b.Draft(post, wall, Vec3d.UnitZ, new Plane3d(new Vec3d(0, 0, -8), Vec3d.UnitZ), 40 * Math.PI / 180));
        Assert.True(e.Message.Contains("does not fit"), e.Message);
        // Pulled sideways, the side does not stand along the pull: not this kind of draft.
        e = Assert.Throws<KernelException>(() => b.Draft(post, wall, Vec3d.UnitX, new Plane3d(new Vec3d(0, 0, 0), Vec3d.UnitX), 3 * Math.PI / 180));
        Assert.True(e.Message.Contains("only flat faces"), e.Message);
    }

    [Test]
    public static void AnArchIsHollowedMovedAndDrafted()
    {
        var b = K.Brep;
        var arch = Arch();
        var spline = Side(arch);
        var within = P(0, 5);
        // (What is above a level of y inside the spline moved in by d: the arch's outline with its side moved in,
        // and its base too where that is moved.)
        double In(double d, double floor) => Above(Parallel(spline, d, within, 100000), floor);
        double whole = 12 * In(0, 0);
        Assert.RelNear(whole, Volume(arch), 1e-9, "the arch itself");
        var top = Which(arch, f => Faces(f, 1));
        var wall = Which(arch, f => f.Surface is ExtrusionSurface);
        var sides = Which(arch, f => f.Surface is ExtrusionSurface || f.Surface is PlaneSurface && Math.Abs(f.Outward(0, 0).Normalized().Z) < 0.1);
        Assert.Equal(2, sides.Count, "the spline side and the flat one under it");

        void Is(string what, Shape made, double volume, int faces)
        {
            K.Check(made, what);
            Assert.Equal(faces, b.FaceCount(made), what);
            Assert.RelNear(volume, Volume(made), 2e-8, what);
        }
        Is("arch, hollowed 0.8, top open", b.Shell(arch, top, 0.8), whole - 11.2 * In(0.8, 0.8), 7);
        Is("arch, hollowed 2, top open", b.Shell(arch, top, 2), whole - 10 * In(2, 2), 7);
        Is("arch, hollowed 1, closed", b.Shell(arch, new List<int>(), 1), whole - 10 * In(1, 1), 8);
        Is("arch, side moved in 1", b.OffsetFaces(arch, wall, -1), 12 * In(1, 0), 4);

        double t = Math.Tan(4 * Math.PI / 180);
        var floor = new Plane3d(Vec3d.Zero, Vec3d.UnitZ);
        Is("arch, spline side drafted 4°", b.Draft(arch, wall, Vec3d.UnitZ, floor, 4 * Math.PI / 180), Over(0, 12, z => In(t * z, 0)), 4);
        Is("arch, both sides drafted 4°", b.Draft(arch, sides, Vec3d.UnitZ, floor, 4 * Math.PI / 180), Over(0, 12, z => In(t * z, t * z)), 4);

        // Outwards the spline has to be carried on past its ends to reach the base; there is no second way to that
        // but the kernel's own carrying on. What can be said: the bodies are sound, and leaning out from the
        // bottom is leaning in from the top, upside down.
        var outFromBottom = b.Draft(arch, sides, Vec3d.UnitZ, floor, -4 * Math.PI / 180);
        var inFromTop = b.Draft(arch, sides, Vec3d.UnitZ, new Plane3d(new Vec3d(0, 0, 12), Vec3d.UnitZ), 4 * Math.PI / 180);
        K.Check(outFromBottom, "arch, sides drafted −4°");
        K.Check(inFromTop, "arch, sides drafted 4° from the top");
        Assert.RelNear(Volume(inFromTop), Volume(outFromBottom), 1e-9, "the two are mirror images");
        Assert.True(Volume(outFromBottom) > whole, "leaning out makes it larger");
        var grown = b.OffsetFaces(arch, wall, 1);
        K.Check(grown, "arch, side moved out 1");
        Assert.True(Volume(grown) > whole + 12 * 1 * 30, "moved out by 1 along more than its chord of 30");
        var thick = b.Shell(arch, top, -1);
        K.Check(thick, "arch, wall put on outside");
        Assert.Equal(7, b.FaceCount(thick));
    }

    /// <summary>A spline through points that ends on its first point, as the sketcher draws it: it closes in a corner.</summary>
    internal static Shape Teardrop() => K.Brep.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] {
        SplineSeg2d.Interpolate(new List<Vec2d> { P(24, 0), P(18, 16), P(-4, 22), P(-26, 0), P(-4, -22), P(18, -16), P(24, 0) }) }))), 0, 24);

    [Test]
    public static void ASplineThatClosesInACornerIsTwoSides()
    {
        var b = K.Brep;
        var drop = Teardrop();
        K.Check(drop, "teardrop");
        // Two sides, cut at the spline's middle: the corner it closes in is an edge between two faces.
        Assert.Equal(4, b.FaceCount(drop), "two sides, top and bottom");
        var halves = All(drop).Where(f => f.Surface is ExtrusionSurface).Select(f => (BSpline3)((ExtrusionSurface)f.Surface).Basis).OrderBy(c => -c.At(0.5 * (c.First + c.Last)).Y).ToList();
        var upper = halves[0];
        // The outline is the same above and below the x axis: twice what the upper half has over the axis.
        Assert.Near(0, upper.At(upper.Last).Y, 1e-9, "cut on the axis");
        var within = P(0, 5);
        Assert.RelNear(24 * 2 * Above(Parallel(upper, 0, within), 0), Volume(drop), 1e-9, "teardrop");
        var top = Which(drop, f => Faces(f, 1));
        var sides = Which(drop, f => f.Surface is ExtrusionSurface);

        // The corner points into the body, so with the sides moved in they have to be carried on past it to meet
        // again: as the kernel carries a spline on (its direction and its bend kept), the moved half still has
        // the axis for its mirror.
        double In(double d) => 2 * Above(Parallel(Retarget.Carried(upper, 12 * Math.Abs(d) + 1)!, d, within), 0);
        var open = b.Shell(drop, top, 2);
        K.Check(open, "teardrop, hollowed, top open");
        Assert.Equal(7, b.FaceCount(open), "two sides outside and two inside, the bottom, the floor, the rim");
        Assert.RelNear(24 * In(0) - 22 * In(2), Volume(open), 2e-8, "teardrop, hollowed, top open");
        var closed = b.Shell(drop, new List<int>(), 1.5);
        K.Check(closed, "teardrop, hollowed, closed");
        Assert.RelNear(24 * In(0) - 21 * In(1.5), Volume(closed), 2e-8, "teardrop, hollowed, closed");
        foreach (double d in new[] { -1.0, 1.0 })
        {
            var moved = b.OffsetFaces(drop, sides, d);
            K.Check(moved, $"teardrop, sides moved by {d}");
            Assert.RelNear(24 * In(-d), Volume(moved), 2e-8, $"teardrop, sides moved by {d}");
        }
        double t = Math.Tan(5 * Math.PI / 180);
        var drafted = b.Draft(drop, sides, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), 5 * Math.PI / 180);
        K.Check(drafted, "teardrop, sides drafted 5°");
        Assert.RelNear(Over(0, 24, z => In(t * z)), Volume(drafted), 2e-8, "teardrop, sides drafted 5°");
        // A spline that closes smoothly is one side still.
        Assert.Equal(3, b.FaceCount(Post()));
    }

    /// <summary>
    /// What a ring whose axis stands upright has outside (or inside) a flat outline's column, between two heights:
    /// row by row across the ring, the outline's crossings of each row found, the ring's height summed between them.
    /// </summary>
    private static double RingPart(List<Vec2d> outline, bool inside, Vec3d o, double R, double r, double low, double high, int rows)
    {
        double sum = 0, dy = 2 * (R + r) / rows;
        var cuts = new List<double>();
        for (int j = 0; j < rows; j++)
        {
            double y = o.Y - (R + r) + (j + 0.5) * dy, yy = y - o.Y;
            cuts.Clear();
            for (int k = 0; k < outline.Count; k++)
            {
                Vec2d a = outline[k], c = outline[(k + 1) % outline.Count];
                if ((a.Y > y) != (c.Y > y)) cuts.Add(a.X + (y - a.Y) / (c.Y - a.Y) * (c.X - a.X));
            }
            cuts.Sort();
            // The stretches of the row the ring stands over: one, or two with the hole between.
            double far = Math.Sqrt(Math.Max(0, (R + r) * (R + r) - yy * yy)), near = (R - r) * (R - r) > yy * yy ? Math.Sqrt((R - r) * (R - r) - yy * yy) : 0;
            var spans = near > 0 ? new[] { (-far, -near), (near, far) } : new[] { (-far, far) };
            foreach (var (s0, s1) in spans)
            {
                // Cut further at the outline's crossings, each piece wholly in the outline's column or out of it.
                var ends = new List<double> { o.X + s0 };
                foreach (double c in cuts) if (c > o.X + s0 && c < o.X + s1) ends.Add(c);
                ends.Add(o.X + s1);
                for (int e = 0; e + 1 < ends.Count; e++)
                {
                    double mid = 0.5 * (ends[e] + ends[e + 1]);
                    if ((cuts.Count(c => c < mid) % 2 == 1) != inside) continue;
                    const int steps = 400;
                    // (Evenly in an angle, not in x: the height falls off like a square root at a stretch's ends.)
                    for (int q = 0; q < steps; q++)
                    {
                        double t = Math.PI * (q + 0.5) / steps, x = mid - 0.5 * (ends[e + 1] - ends[e]) * Math.Cos(t);
                        double d = Math.Sqrt((x - o.X) * (x - o.X) + yy * yy) - R, h2 = r * r - d * d;
                        if (h2 <= 0) continue;
                        double h = Math.Sqrt(h2), top = Math.Min(o.Z + h, high), bottom = Math.Max(o.Z - h, low);
                        if (top > bottom) sum += (top - bottom) * 0.5 * (ends[e + 1] - ends[e]) * Math.Sin(t) * Math.PI / steps * dy;
                    }
                }
            }
        }
        return sum;
    }

    [Test]
    public static void ASplinePostWithARingOnItOrCutFromIt()
    {
        // The edges between the moved spline side and the ring are found by formula, line by line of the side
        // (followed point by point they wanted thousands of points, and were given up). OpenCascade's own answers
        // to these two are not right: its hollowed body is 12.3 mm³ too small, and moving the cut post's side out
        // by 0.5 adds 938.6 mm³ where the layer added is 423.7.
        var b = K.Brep;
        var post = Post();
        var spline = Side(post);
        var o = new Vec3d(3.25, 2.5, 3.125);
        var ring = b.Torus(new Frame3d(o, Vec3d.UnitX, Vec3d.UnitY), 7, 2.5);
        var within = P(0, 0);
        const int rows = 8000, n = 20000;
        var outline = Parallel(spline, 0, within, n);
        double flat = Above(outline, -100);

        var with = b.Boolean(BooleanOp.Union, post, new[] { ring });
        double whole = 16 * flat + RingPart(outline, false, o, 7, 2.5, -100, 100, rows);
        Assert.RelNear(whole, Volume(with), 2e-6, "the post with the ring on it");
        // Hollowed with the top open: what is hollow is the post's inside (the outline moved in, from the floor
        // up) together with the ring's (a ring 0.8 thinner), the part they share counted once.
        var inner = Parallel(spline, 0.8, within, n);
        double hollow = 15.2 * Above(inner, -100) + RingPart(inner, false, o, 7, 1.7, -100, 100, rows) + RingPart(inner, true, o, 7, 1.7, -100, -7.2, rows);
        var open = b.Shell(with, Which(with, f => Faces(f, 1)), 0.8);
        K.Check(open, "post with a ring, hollowed, top open");
        Assert.RelNear(whole - hollow, Volume(open), 5e-6, "post with a ring, hollowed, top open");

        var less = b.Boolean(BooleanOp.Subtract, post, new[] { ring });
        Assert.RelNear(16 * flat - RingPart(outline, true, o, 7, 2.5, -8, 8, rows), Volume(less), 2e-6, "the post with the ring cut from it");
        // Its side moved out by 0.5: the outline moved out, less what of the ring is then inside it.
        var outer = Parallel(spline, -0.5, within, n);
        var moved = b.OffsetFaces(less, Which(less, f => f.Surface is ExtrusionSurface), 0.5);
        K.Check(moved, "post less a ring, side moved out");
        Assert.RelNear(16 * Above(outer, -100) - RingPart(outer, true, o, 7, 2.5, -8, 8, rows), Volume(moved), 2e-6, "post less a ring, side moved out");
    }
}
