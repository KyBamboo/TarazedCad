using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;

/// <summary>
/// The ladder for combining bodies whose faces lie in one another: faces of the two on one and the same surface,
/// overlapping over an area, facing the same way or opposite ways. Each rung is two bodies and four figures worked
/// out by hand (no kernel): the two together, the first less the second, the second less the first, and what
/// is in both. (<see cref="BoolCases.Touching"/> has the plain rungs: blocks, posts, a pin in its hole. These go
/// on from there: outlines that cross within the shared surface, cones, balls and rings, and surfaces that were
/// fitted.)
/// </summary>
internal static class SameSurfaceCases
{
    private static Vec2d P(double x, double y) => new(x, y);
    private static Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);
    /// <summary>The plane through the Z axis in which a profile's x is the distance from the axis and its y the height.</summary>
    private static readonly Frame3d Upright = new(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ);
    private static Region2d Polygon(params Vec2d[] p) => new Region2d(new Loop2d(Enumerable.Range(0, p.Length).Select(i => (Curve2d)new LineSeg2d(p[i], p[(i + 1) % p.Length])).ToArray())).Normalized();

    /// <summary>Volume of a cone's slice between two radii.</summary>
    private static double Frustum(double r1, double r2, double h) => Math.PI * h / 3 * (r1 * r1 + r1 * r2 + r2 * r2);

    /// <summary>Bodies left out of the ladder because they could not be cut in two to make a rung of.</summary>
    public static readonly List<string> Skipped = new();

    public sealed record Rung(string Name, Shape A, Shape B, double Join, double AlessB, double BlessA, double Both, double Slack = 1e-10);

    public static IEnumerable<Rung> Ladder()
    {
        var b = K.Brep;
        // ---- flat faces ----
        var block = b.Box(Frame3d.XY, 40, 30, 10);
        yield return new("blocks face to face, the outlines crossing", block, b.Box(At(40, 10, 5), 20, 30, 10), 18000, 12000, 6000, 0);
        yield return new("block standing on a block, turned, hanging over", block, b.Transform(b.Box(Frame3d.XY, 20, 20, 6), Mat4d.Translate(30, 5, 10) * Mat4d.Rotate(Vec3d.UnitZ, 0.5)), 14400, 12000, 2400, 0);
        yield return new("block let into a block, top and side flush", block, b.Box(At(30, 10, 4), 10, 10, 6), 12000, 11400, 0, 600);
        {
            // A plate with a hole through it, flat against the block's side: the block's side shows through the hole.
            var plate = b.Boolean(BooleanOp.Subtract, b.Box(At(40, 0, 0), 5, 30, 10), new[] { b.Cylinder(new Frame3d(new Vec3d(38, 15, 5), Vec3d.UnitY, Vec3d.UnitZ), 3, 10) });
            double v = 1500 - Math.PI * 45;
            yield return new("drilled plate against a block's side", block, plate, 12000 + v, 12000, v, 0);
        }
        {
            // A frame round the block: four of its inside walls lie against the block's four sides.
            var frame = b.Boolean(BooleanOp.Subtract, b.Box(At(-5, -5, 2), 50, 40, 6), new[] { block });
            yield return new("frame round a block", block, frame, 12000 + 4800, 12000, 4800, 0);
        }
        // ---- round sides ----
        var post = b.Cylinder(Frame3d.XY, 10, 20);
        double disc = Math.PI * 100;
        {
            // A quarter of a sleeve on the post: its inside wall lies against the post's side.
            var part = b.Revolve(new PlanarProfile(Upright, Polygon(P(10, 5), P(14, 5), P(14, 15), P(10, 15))), Axis3d.Z, Math.PI / 2);
            double v = Math.PI / 4 * 96 * 10;
            yield return new("quarter sleeve on a post", post, part, disc * 20 + v, disc * 20, v, 0);
        }
        {
            // A post of the same size from z = 10 up, cut off at a slant through (0, 0, 20): the slanted end's edge
            // crosses the first post's top rim within the round side both lie on.
            var slanted = b.Split(b.Cylinder(At(0, 0, 10), 10, 20), new Plane3d(new Vec3d(0, 0, 20), new Vec3d(-0.5, 0, 1).Normalized())).Negative!;
            // Its height over the disc is 10 + x / 2: 1000 pi in all. In both: 10 where x > 0, 10 + x / 2 where x < 0,
            // and the integral of x over the half disc x < 0 is -2/3 r^3.
            double both = 1000 * Math.PI - 1000.0 / 3;
            yield return new("post and a post cut at a slant, overlapping", post, slanted, 3000 * Math.PI - both, 2000 * Math.PI - both, 1000 * Math.PI - both, both);
        }
        {
            // The post in a block bored to its size, the bore reaching half way up the post and open to one side.
            var bored = b.Boolean(BooleanOp.Subtract, b.Box(At(-15, 0, 5), 30, 15, 10), new[] { b.Cylinder(At(0, 0, 0), 10, 20) });
            double v = 30 * 15 * 10 - disc / 2 * 10;
            yield return new("post in half a bored block", post, bored, disc * 20 + v, disc * 20, v, 0);
        }
        // ---- cones ----
        var cone = b.Cone(Frame3d.XY, 10, 4, 12);
        double whole = Frustum(10, 4, 12);
        {
            var upper = b.Cone(At(0, 0, 6), 7, 2, 10);
            double mine = Frustum(7, 2, 10), both = Frustum(7, 4, 6);
            yield return new("cone and the same cone further up, overlapping", cone, upper, whole + mine - both, whole - both, mine - both, both);
        }
        {
            // A collar whose inside wall lies against the cone from z = 3 to 9.
            var collar = b.Revolve(new PlanarProfile(Upright, Polygon(P(8.5, 3), P(12, 3), P(12, 9), P(5.5, 9))), Axis3d.Z, MathX.TwoPi);
            double v = Math.PI * (144 * 6 - 2.0 / 3 * (8.5 * 8.5 * 8.5 - 5.5 * 5.5 * 5.5));
            yield return new("collar on a cone", cone, collar, whole + v, whole, v, 0);
            var half = b.Split(collar, new Plane3d(Vec3d.Zero, Vec3d.UnitY)).Positive!;
            yield return new("half a collar on a cone", cone, half, whole + v / 2, whole, v / 2, 0);
        }
        // ---- balls ----
        var ball = b.Sphere(Vec3d.Zero, 10);
        double sphere = Math.PI * 4000 / 3;
        {
            var up = b.Split(ball, new Plane3d(Vec3d.Zero, Vec3d.UnitZ)).Positive!;
            var right = b.Split(ball, new Plane3d(Vec3d.Zero, Vec3d.UnitX)).Positive!;
            yield return new("half a ball and half of it cut the other way", up, right, sphere * 3 / 4, sphere / 4, sphere / 4, sphere / 4);
            // A cap 5 high on the side: half of it is in the upper half.
            var cap = b.Split(ball, new Plane3d(new Vec3d(5, 0, 0), Vec3d.UnitX)).Positive!;
            double capV = Math.PI * 25 * 25 / 3;
            yield return new("half a ball and a cap across its rim", up, cap, sphere / 2 + capV / 2, sphere / 2 - capV / 2, capV / 2, capV / 2);
            // A block with a socket the ball's size, and the ball in it.
            var socket = b.Boolean(BooleanOp.Subtract, b.Box(At(-15, -15, -15), 30, 30, 15), new[] { ball });
            yield return new("ball in its socket", socket, ball, 13500 + sphere / 2, 13500 - sphere / 2, sphere, 0);
            yield return new("half a ball in its socket, cut the other way", socket, right, 13500, 13500 - sphere / 2, sphere / 2, 0);
        }
        // ---- rings ----
        var ring = b.Torus(Frame3d.XY, 12, 3);
        double torus = 2 * Math.PI * Math.PI * 12 * 9;
        {
            yield return new("the same ring twice", ring, b.Torus(Frame3d.XY, 12, 3), torus, 0, 0, torus);
            yield return new("ring and the same ring turned", ring, b.Transform(b.Torus(Frame3d.XY, 12, 3), Mat4d.Rotate(Vec3d.UnitZ, 1.0)), torus, 0, 0, torus);
            var halves = b.Split(ring, new Plane3d(Vec3d.Zero, Vec3d.UnitX));
            yield return new("two halves of a ring", halves.Positive!, halves.Negative!, torus, torus / 2, torus / 2, 0);
            var upper = b.Split(ring, new Plane3d(Vec3d.Zero, Vec3d.UnitZ)).Positive!;
            yield return new("half a ring and half of it cut the other way", halves.Positive!, upper, torus * 3 / 4, torus / 4, torus / 4, torus / 4);
            var groove = b.Boolean(BooleanOp.Subtract, b.Box(At(-20, -20, -6), 40, 40, 6), new[] { ring });
            yield return new("ring in its groove", groove, ring, 9600 + torus / 2, 9600 - torus / 2, torus, 0);
            yield return new("half a ring in its groove", groove, halves.Positive!, 9600, 9600 - torus / 2, torus / 2, 0);
        }
        // ---- the side of an extruded spline ----
        {
            var spline = SplineSeg2d.Interpolate(new[] { P(40, 20), P(30, 26), P(20, 21), P(10, 27), P(0, 20) });
            var wavy = new Loop2d(new Curve2d[] { new LineSeg2d(P(0, 0), P(40, 0)), new LineSeg2d(P(40, 0), P(40, 20)), spline, new LineSeg2d(P(0, 20), P(0, 0)) });
            // The area under the spline between two x: the integral of y dx along it (x falls steadily from 40 to 0).
            double Under(double x0, double x1) => Simpson(t => -spline.PointAt(t).Y * spline.DerivativeAt(t).X, TAt(spline, x1), TAt(spline, x0));
            double w = Under(0, 40);
            PlanarProfile Low(double z) => new(At(0, 0, z), new Region2d(wavy));
            var block2 = b.Extrude(Low(0), 0, 12);
            yield return new("wavy block and the same block 5 higher", block2, b.Extrude(Low(5), 0, 12), w * 17, w * 5, w * 5, w * 7);
            // The block that fits the wavy side from above: the same spline the other way round.
            var over = new Loop2d(new Curve2d[] { spline.Reversed(), new LineSeg2d(P(40, 20), P(40, 32)), new LineSeg2d(P(40, 32), P(0, 32)), new LineSeg2d(P(0, 32), P(0, 20)) });
            var lid = b.Extrude(new PlanarProfile(At(0, 0, 0), new Region2d(over)), 0, 12);
            yield return new("wavy block and the block that fits its wavy side", block2, lid, 1280.0 * 12, w * 12, (1280 - w) * 12, 0);
            // The same lid, narrower and set higher: its outline crosses the block's within the wavy side.
            var narrow = b.Boolean(BooleanOp.Intersect, b.Extrude(new PlanarProfile(At(0, 0, 0), new Region2d(over)), 5, 17), new[] { b.Box(At(10, 0, 0), 20, 40, 30) });
            double strip = 20 * 32 - Under(10, 30);
            yield return new("wavy block and a narrower lid set higher", block2, narrow, w * 12 + strip * 12, w * 12, strip * 12, 0);
        }
        // ---- a spline turned about an axis ----
        {
            var side = SplineSeg2d.Interpolate(new[] { P(6, 0), P(10, 5), P(7, 12), P(5, 16) });
            Shape Vase() => b.Revolve(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new LineSeg2d(P(0, 0), P(6, 0)), side, new LineSeg2d(P(5, 16), P(0, 16)), new LineSeg2d(P(0, 16), P(0, 0))))), new Axis3d(Vec3d.Zero, Vec3d.UnitY), MathX.TwoPi);
            // Turned about the y axis: pi times the integral of x^2 dy along the side.
            double v = Math.PI * Simpson(t => side.PointAt(t).X * side.PointAt(t).X * side.DerivativeAt(t).Y, 0, 1);
            var vase = Vase();
            yield return new("vase and the same vase turned", vase, b.Transform(Vase(), Mat4d.Rotate(Vec3d.UnitY, 1.0)), v, 0, 0, v, 1e-8);
            var front = b.Split(vase, new Plane3d(Vec3d.Zero, Vec3d.UnitZ)).Positive!;
            var right = b.Split(vase, new Plane3d(Vec3d.Zero, Vec3d.UnitX)).Positive!;
            yield return new("half a vase and half of it cut the other way", front, right, v * 3 / 4, v / 4, v / 4, v / 4, 1e-8);
            var top = b.Split(vase, new Plane3d(new Vec3d(0, 8, 0), Vec3d.UnitY)).Positive!;
            double upper = Math.PI * Simpson(t => side.PointAt(t).X * side.PointAt(t).X * side.DerivativeAt(t).Y, YAt(side, 8), 1);
            yield return new("half a vase and its top across the cut", front, top, v / 2 + upper / 2, v / 2 - upper / 2, upper / 2, upper / 2, 1e-8);
        }
        // ---- lofted sides (held to the kernel's own measure of the whole: a loft has no formula) ----
        foreach (var (name, make) in FreeFormCases.Bodies().Where(x => x.Name is "barrel" or "square to round" or "tapered wavy block" or "oval dome"))
        {
            var whole3 = make();
            double v = b.MassProperties(whole3).Volume;
            var centre = b.Bounds(whole3).Center;
            (Shape? Positive, Shape? Negative) one, other;
            // (A body the kernel cannot cut in two with a plane is no rung: that is another matter.)
            try { one = b.Split(whole3, new Plane3d(centre, Vec3d.UnitX)); other = b.Split(whole3, new Plane3d(centre, Vec3d.UnitY)); }
            catch (KernelException) { Skipped.Add(name); continue; }
            double v1 = b.MassProperties(one.Positive!).Volume, v2 = b.MassProperties(other.Positive!).Volume;
            yield return new($"two halves of a {name}", one.Positive!, one.Negative!, v, v1, v - v1, 0, 1e-8);
            if (name is "barrel" or "square to round" or "oval dome")
                yield return new($"half a {name} and half of it cut the other way", one.Positive!, other.Positive!, v * 3 / 4, v / 4, v / 4, v / 4, 1e-8);
            yield return new($"a {name} and half of it", whole3, other.Positive!, v, v - v2, 0, v2, 1e-8);
        }
        // ---- what a round took off, put back ----
        {
            var blk = b.Box(At(-20, -15, -10), 40, 30, 20);
            var rounded = b.Fillet(blk, BlendCases.Pick(blk, m => Math.Abs(Math.Abs(m.X) - 20) < 1e-6 && Math.Abs(Math.Abs(m.Y) - 15) < 1e-6), 5);
            double off = 4 * (25 - 25 * Math.PI / 4) * 20;
            var strips = b.Boolean(BooleanOp.Subtract, blk, new[] { rounded });
            yield return new("block with rounded corners and the four strips the rounds took off", rounded, strips, 24000, 24000 - off, off, 0);
            var topped = b.Fillet(blk, BlendCases.Pick(blk, m => Math.Abs(m.Z - 10) < 1e-6), 3);
            double v = b.MassProperties(topped).Volume;
            var rim = b.Boolean(BooleanOp.Subtract, blk, new[] { topped });
            yield return new("block with a rounded top and the rim the rounds took off", topped, rim, 24000, v, 24000 - v, 0, 1e-9);
        }
        // ---- a thread: the tooth put back into its groove (flanks against flanks, seven turns long) ----
        {
            var tooth = new PlanarProfile(new Frame3d(Vec3d.Zero, new Vec3d(Math.Cos(0.37), Math.Sin(0.37), 0), Vec3d.UnitZ), new Region2d(new Loop2d(
                new LineSeg2d(P(8, -1.2), P(11.5, 0)), new LineSeg2d(P(11.5, 0), P(8, 1.2)), new LineSeg2d(P(8, 1.2), P(8, -1.2)))).Normalized());
            var helix = b.Transform(b.HelicalSweep(tooth, Axis3d.Z, 3.0, 7), Mat4d.Translate(0, 0, -10.5));
            var shaft = b.Cylinder(At(0, 0, -15), 10, 30);
            var threaded = b.Boolean(BooleanOp.Subtract, shaft, new[] { helix });
            // A profile in a plane through the axis, screwed round it: 2 pi times the turns times the integral of
            // the distance from the axis over the profile. The whole tooth: area 4.2, its middle at 55/6 from the
            // axis. The part outside the shaft: a triangle 1.5 high on a base of 2.4 * 1.5 / 3.5, its middle at 10.5.
            double all = 14 * Math.PI * 4.2 * 55 / 6, outside = 14 * Math.PI * (0.5 * 1.5 * 2.4 * 1.5 / 3.5) * 10.5;
            double cut = 3000 * Math.PI - (all - outside);
            yield return new("threaded shaft and the tooth that cut it", threaded, helix, 3000 * Math.PI + outside, cut, all, 0, 1e-7);
        }
    }

    private static double Simpson(Func<double, double> f, double a, double c, int n = 4000)
    {
        double sum = 0;
        for (int i = 0; i <= n; i++) sum += f(a + (c - a) * i / n) * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
        return sum * (c - a) / n / 3;
    }

    /// <summary>Where along a curve whose x falls steadily its x is the one given.</summary>
    private static double TAt(Curve2d c, double x)
    {
        double lo = 0, hi = 1;
        for (int i = 0; i < 80; i++) { double m = 0.5 * (lo + hi); if (c.PointAt(m).X > x) lo = m; else hi = m; }
        return 0.5 * (lo + hi);
    }

    /// <summary>Where along a curve whose y rises steadily its y is the one given.</summary>
    private static double YAt(Curve2d c, double y)
    {
        double lo = 0, hi = 1;
        for (int i = 0; i < 80; i++) { double m = 0.5 * (lo + hi); if (c.PointAt(m).Y < y) lo = m; else hi = m; }
        return 0.5 * (lo + hi);
    }
}
