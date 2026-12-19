using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Sweeps and lofts nobody chose. A sweep is one of eight profiles, along one of fourteen paths, one of seven ways
/// (plainly; keeping its direction; with a twist; growing or shrinking; both; set off to one side of the path;
/// tilted against it): 784 sweeps. A loft is through sections of eight kinds set out six ways, all of one kind or
/// of different kinds, smooth or ruled, and round into a closed ring: 384 lofts. Sizes, angles and where the whole
/// thing sits in space are drawn by lot from the case's number.
/// </summary>
public static class SweepLoftSurveyTests
{
    /// <summary>
    /// A sweep to ask for. Meant: where the path is a row of chords of an arc, the arc itself and the profile stood
    /// square to it, which is what the sweep is judged against (the kernel is to sweep such a row as its arc).
    /// </summary>
    internal sealed record SweepCase(string Name, PlanarProfile Profile, Path3d Path, SweepOptions Options, double? Volume, SweepCase? Meant = null);
    internal sealed record LoftCase(string Name, List<PlanarProfile> Sections, LoftOptions Options);

    internal const int Sweeps = 8 * 14 * 7, Lofts = 8 * 6 * 3 * 2 + 8 * 3 * 2 * 2;

    private static Vec2d P(double x, double y) => new(x, y);
    private static double Between(Random lot, double lo, double hi) => lo + (hi - lo) * lot.NextDouble();

    // ---- outlines ----

    internal static readonly string[] Shapes = { "circle", "rectangle", "hexagon", "slot", "tube", "L", "ellipse", "egg", "rounded rectangle", "triangle" };

    /// <summary>
    /// An outline of a kind, about <paramref name="size"/> across from its middle, with the middle of its area at
    /// (0, 0), and its area where a formula gives it.
    /// </summary>
    internal static (Region2d Region, double? Area) Shape(int kind, Random lot, double size)
    {
        switch (kind)
        {
            case 0: return (new Region2d(Loop2d.Circle(P(0, 0), size)), Math.PI * size * size);
            case 1:
                {
                    double w = size * Between(lot, 0.7, 1.0), h = size * Between(lot, 0.4, 0.7);
                    return (new Region2d(Loop2d.Rectangle(P(-w, -h), P(w, h))), 4 * w * h);
                }
            case 2: return (new Region2d(Loop2d.RegularPolygon(P(0, 0), size, 6, Between(lot, 0, 1))), 1.5 * Math.Sqrt(3) * size * size);
            case 3:
                {
                    double r = size * 0.45, a = size * 0.55;
                    var loop = new Loop2d(new LineSeg2d(P(-a, -r), P(a, -r)), new ArcSeg2d(P(a, 0), r, -Math.PI / 2, Math.PI), new LineSeg2d(P(a, r), P(-a, r)), new ArcSeg2d(P(-a, 0), r, Math.PI / 2, Math.PI));
                    return (new Region2d(loop), 4 * a * r + Math.PI * r * r);
                }
            case 4:
                {
                    double inner = size * Between(lot, 0.45, 0.7);
                    return (new Region2d(Loop2d.Circle(P(0, 0), size), new List<Loop2d> { Loop2d.Circle(P(0, 0), inner).Reversed() }), Math.PI * (size * size - inner * inner));
                }
            case 5:
                {
                    // An L: a w by h rectangle with its upper right part, from (t, t) on, taken out.
                    double w = 1.6 * size, h = 1.4 * size, t = 0.55 * size;
                    var pts = new[] { P(0, 0), P(w, 0), P(w, t), P(t, t), P(t, h), P(0, h) };
                    double area = w * t + t * (h - t);
                    var c = (P(w / 2, t / 2) * (w * t) + P(t / 2, (t + h) / 2) * (t * (h - t))) / area;
                    return (new Region2d(new Loop2d(Enumerable.Range(0, 6).Select(i => (Curve2d)new LineSeg2d(pts[i] - c, pts[(i + 1) % 6] - c)).ToList())), area);
                }
            case 6:
                {
                    double minor = size * Between(lot, 0.5, 0.8);
                    return (new Region2d(new Loop2d(new EllipseSeg2d(P(0, 0), size, minor, Between(lot, 0, 1)))), Math.PI * size * minor);
                }
            case 7:
                {
                    // An egg: two splines, upper and lower, that run into each other smoothly at both ends.
                    double a = size, b = size * 0.7, top = size * Between(lot, 0.8, 1.1), under = size * Between(lot, 0.5, 0.8);
                    var upper = new SplineSeg2d(new List<Vec2d> { P(a, 0), P(a, b), P(0, top), P(-a, b * 0.8), P(-a, 0) });
                    var lower = new SplineSeg2d(new List<Vec2d> { P(-a, 0), P(-a, -b * 0.8), P(0, -under), P(a, -b), P(a, 0) });
                    var polygon = new Loop2d(upper, lower).ToPolygon(1e-5);
                    double area = Polygon2d.SignedArea(polygon);
                    Vec2d c = default;
                    for (int i = 0; i < polygon.Count; i++)
                    {
                        Vec2d p = polygon[i], q = polygon[(i + 1) % polygon.Count];
                        c += (p + q) * (p.X * q.Y - q.X * p.Y);
                    }
                    c /= 6 * area;
                    return (new Region2d(new Loop2d(upper.Transformed(p => p - c), lower.Transformed(p => p - c))), null);
                }
            case 8:
                {
                    double w = size * Between(lot, 0.8, 1.0), h = size * Between(lot, 0.5, 0.7), r = size * Between(lot, 0.15, 0.3);
                    var loop = new Loop2d(
                        new LineSeg2d(P(-w + r, -h), P(w - r, -h)), new ArcSeg2d(P(w - r, -h + r), r, -Math.PI / 2, Math.PI / 2),
                        new LineSeg2d(P(w, -h + r), P(w, h - r)), new ArcSeg2d(P(w - r, h - r), r, 0, Math.PI / 2),
                        new LineSeg2d(P(w - r, h), P(-w + r, h)), new ArcSeg2d(P(-w + r, h - r), r, Math.PI / 2, Math.PI / 2),
                        new LineSeg2d(P(-w, h - r), P(-w, -h + r)), new ArcSeg2d(P(-w + r, -h + r), r, Math.PI, Math.PI / 2));
                    return (new Region2d(loop), 4 * w * h - (4 - Math.PI) * r * r);
                }
            default: return (new Region2d(Loop2d.RegularPolygon(P(0, 0), size, 3, Between(lot, 0, 1))), 0.75 * Math.Sqrt(3) * size * size);
        }
    }

    // ---- sweeps ----

    internal static readonly string[] Paths =
    {
        "a line", "line, arc, line", "an arc", "an S of two arcs", "two lines at a corner", "a bent line in space", "a line and an arc at a corner",
        "a spline", "part of an ellipse", "two arcs in two planes", "a circle", "a rounded rectangle", "a rectangle", "an arc as a row of chords",
    };
    internal static readonly string[] Ways = { "plain", "keeping its direction", "twisted", "growing", "twisted and growing", "off the path", "tilted" };

    /// <summary>
    /// The path of a kind: drawn in a sketch whose x is the world's X and whose y is the world's Z, from the sketch's
    /// (0, 0) and setting off up its y. Lengths and angles by lot.
    /// </summary>
    private static List<Curve3d> PathOf(int kind, Random lot) => PathOf(kind, lot, out _);

    private static List<Curve3d> PathOf(int kind, Random lot, out List<Curve3d>? meant)
    {
        meant = null;
        var sketch = new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ);
        Curve3d On(Curve2d c) => new PlanarCurve3d(sketch, c);
        double radius = Between(lot, 12, 20), first = Between(lot, 8, 16), last = Between(lot, 8, 16), deg = Math.PI / 180;
        // An arc that leaves a point in a direction, turning right (clockwise seen in the sketch) or left.
        ArcSeg2d Turn(Vec2d from, Vec2d heading, double r, double angle, bool right)
        {
            var side = right ? P(heading.Y, -heading.X) : P(-heading.Y, heading.X);
            var centre = from + side * r;
            var spoke = from - centre;
            return new ArcSeg2d(centre, r, Math.Atan2(spoke.Y, spoke.X), right ? -angle : angle);
        }
        Vec2d up = P(0, 1), start = P(0, 0);
        switch (kind)
        {
            case 0: return new() { On(new LineSeg2d(start, P(0, first + last))) };
            case 1:
                {
                    var arc = Turn(P(0, first), up, radius, Between(lot, 40, 120) * deg, true);
                    return new() { On(new LineSeg2d(start, P(0, first))), On(arc), On(new LineSeg2d(arc.End, arc.End + arc.TangentAt(1) * last)) };
                }
            case 2: return new() { On(Turn(start, up, radius, Between(lot, 30, 200) * deg, true)) };
            case 3:
                {
                    var one = Turn(start, up, radius, Between(lot, 40, 100) * deg, true);
                    return new() { On(one), On(Turn(one.End, one.TangentAt(1), Between(lot, 12, 20), Between(lot, 40, 100) * deg, false)) };
                }
            case 4:
                {
                    double turn = Between(lot, 20, 120) * deg;
                    return new() { On(new LineSeg2d(start, P(0, first))), On(new LineSeg2d(P(0, first), P(0, first) + P(Math.Sin(turn), Math.Cos(turn)) * last)) };
                }
            case 5:
                {
                    double a = Between(lot, 25, 80) * deg, b = Between(lot, 25, 80) * deg;
                    Vec3d p1 = new(0, 0, first), d2 = new(Math.Sin(a), 0, Math.Cos(a)), p2 = p1 + d2 * last;
                    Vec3d d3 = (d2 * Math.Cos(b) + Vec3d.UnitY * Math.Sin(b)).Normalized();
                    return new() { new Polyline3d(new List<Vec3d> { Vec3d.Zero, p1, p2, p2 + d3 * first }) };
                }
            case 6:
                {
                    double kink = Between(lot, 20, 70) * deg;
                    return new() { On(new LineSeg2d(start, P(0, first))), On(Turn(P(0, first), P(Math.Sin(kink), Math.Cos(kink)), radius, Between(lot, 40, 100) * deg, true)) };
                }
            case 7:
                {
                    double across = Between(lot, 6, 14), rise = Between(lot, 6, 12);
                    return new() { On(new SplineSeg2d(new List<Vec2d> { start, P(0, first), P(across, first + rise), P(across + Between(lot, 4, 10), first + rise + last), P(across + Between(lot, 10, 20), first + rise + last + Between(lot, -4, 6)) })) };
                }
            case 8:
                {
                    // (From the end of the ellipse's long or short axis, where it heads straight up.)
                    double major = Between(lot, 14, 22), minor = Between(lot, 10, 16);
                    return new() { On(new EllipseSeg2d(P(major, 0), major, minor, 0, Math.PI, -Between(lot, 60, 150) * deg)) };
                }
            case 9:
                {
                    var one = Turn(start, up, radius, Between(lot, 40, 90) * deg, true);
                    var end = sketch.PointAt(one.End);
                    var heading = sketch.VectorAt(one.TangentAt(1));
                    // The second arc in the plane of that heading and the world's Y: it turns out of the first one's plane.
                    var other = new Frame3d(end, heading, Vec3d.UnitY);
                    return new() { On(one), new PlanarCurve3d(other, Turn(P(0, 0), P(1, 0), Between(lot, 12, 20), Between(lot, 40, 90) * deg, false)) };
                }
            case 10: return new() { On(new CircleSeg2d(P(radius, 0), radius, Math.PI, true)) };
            case 11:
                {
                    // Round a rectangle with round corners, starting half way up its left side.
                    double w = Between(lot, 10, 20), h = Between(lot, 8, 14), r = Between(lot, 10, 14);
                    var list = new List<Curve3d>();
                    Vec2d at = start, heading = up;
                    foreach (double straight in new[] { h, w, 2 * h, w, h })
                    {
                        list.Add(On(new LineSeg2d(at, at + heading * straight)));
                        at += heading * straight;
                        if (list.Count == 9) break;
                        var arc = Turn(at, heading, r, Math.PI / 2, true);
                        list.Add(On(arc));
                        at = arc.End; heading = P(heading.Y, -heading.X);
                    }
                    return list;
                }
            case 12:
                {
                    double w = Between(lot, 14, 24), h = Between(lot, 8, 14);
                    var pts = new[] { start, P(0, h), P(w, h), P(w, -h), P(0, -h), start };
                    return Enumerable.Range(0, 5).Select(i => On(new LineSeg2d(pts[i], pts[i + 1]))).ToList();
                }
            default:
                {
                    // An arc as the app hands on a body's round edge: the chords it is drawn with.
                    var arc = Turn(start, up, radius, Between(lot, 40, 120) * deg, true);
                    meant = new() { On(arc) };
                    return new() { new Polyline3d(arc.Polyline(0.05).Select(sketch.PointAt).ToList()) };
                }
        }
    }

    /// <summary>How long a path is: straight pieces by their ends, the others by Simpson's rule on their speed.</summary>
    internal static double Length(IEnumerable<Curve3d> path)
    {
        double total = 0;
        foreach (var piece in path)
        {
            if (piece is Polyline3d chain) { for (int i = 1; i < chain.Points.Count; i++) total += Vec3d.Distance(chain.Points[i - 1], chain.Points[i]); continue; }
            const int n = 4000;
            double sum = 0;
            for (int i = 0; i <= n; i++) sum += piece.DerivativeAt((double)i / n).Length * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
            total += sum / (3 * n);
        }
        return total;
    }

    /// <summary>
    /// How a twist or a change of size is laid along a path (PathSweep.cs): it rests round every corner, for as far
    /// along each of the corner's two straight stretches as the profile's widest point reaches when laid onto the
    /// cut and a twentieth more, and what is asked for is shared out over the rest of the path in proportion to
    /// its length. For each stretch (a straight line, or a curve as one): its length, how much of it rests at its
    /// start and at its end, and how much of the whole has been made by its start (0 … 1; one more for the end).
    /// </summary>
    internal static (double[] Lengths, double[] RestAtStart, double[] RestAtEnd, double[] Share) Laid(PlanarProfile profile, IReadOnlyList<Curve3d> pieces, SweepOptions options, bool closed)
    {
        var stretches = new List<(Vec3d Leaves, Vec3d Arrives, double Length, bool Line)>();
        foreach (var piece in pieces)
        {
            if (piece is Polyline3d chain)
            {
                for (int i = 1; i < chain.Points.Count; i++)
                {
                    var step = chain.Points[i] - chain.Points[i - 1];
                    if (step.Length > 1e-9) stretches.Add((step.Normalized(), step.Normalized(), step.Length, true));
                }
                continue;
            }
            stretches.Add((piece.DerivativeAt(0).Normalized(), piece.DerivativeAt(1).Normalized(), Length(new List<Curve3d> { piece }), piece is PlanarCurve3d { Curve: LineSeg2d }));
        }
        int count = stretches.Count;
        var lengths = stretches.Select(x => x.Length).ToArray();
        var restAtStart = new double[count]; var restAtEnd = new double[count]; var share = new double[count + 1];
        if ((options.TwistAngle != 0 || Math.Abs(options.EndScale - 1) > 1e-12) && options.Orientation != SweepOrientation.Parallel)
        {
            Vec3d start = pieces[0].Start, heading = stretches[0].Leaves;
            double across = 0, ahead = 0;
            foreach (var loop in profile.Regions.SelectMany(r => new[] { r.Outer }.Concat(r.Holes)))
                foreach (var corner in loop.ToPolygon(0.001))
                {
                    var q = profile.Plane.PointAt(corner) - start;
                    ahead = Math.Max(ahead, Math.Abs(Vec3d.Dot(q, heading)));
                    across = Math.Max(across, (q - heading * Vec3d.Dot(q, heading)).Length);
                }
            double widest = Math.Max(1, options.EndScale);
            for (int k = 0; k < count; k++)
            {
                if (k + 1 >= count && !closed) break;
                double cos = Vec3d.Dot(stretches[k].Arrives, stretches[(k + 1) % count].Leaves);
                if (cos >= 1 - 1e-9) continue;
                // (Only between two straight stretches, where a mitre is cut. Next to a curve the bars are cut and joined.)
                if (!stretches[k].Line || !stretches[(k + 1) % count].Line) continue;
                double rest = 1.05 * widest * (across * Math.Tan(0.5 * Math.Acos(Math.Clamp(cos, -1, 1))) + ahead);
                restAtEnd[k] = rest; restAtStart[(k + 1) % count] = rest;
            }
        }
        double moving = 0, so = 0;
        for (int k = 0; k < count; k++) moving += lengths[k] - restAtStart[k] - restAtEnd[k];
        for (int k = 0; k < count; k++) { share[k] = so / moving; so += lengths[k] - restAtStart[k] - restAtEnd[k]; }
        share[count] = 1;
        return (lengths, restAtStart, restAtEnd, share);
    }

    /// <summary>
    /// The volume of a profile that grows to <c>EndScale</c> times its size along a path through its middle, for
    /// each unit of its area: the path's length with every bit of it counted by the square of the size there
    /// (a third of 1 + e + e² of it where it grows evenly from 1 to e; the stretches that rest counted at the size
    /// they rest at).
    /// </summary>
    private static double Grown(PlanarProfile profile, IReadOnlyList<Curve3d> pieces, SweepOptions options)
    {
        var (lengths, restAtStart, restAtEnd, share) = Laid(profile, pieces, options, false);
        double sum = 0;
        for (int k = 0; k < lengths.Length; k++)
        {
            double a = 1 + (options.EndScale - 1) * share[k], b = 1 + (options.EndScale - 1) * share[k + 1];
            sum += restAtStart[k] * a * a + restAtEnd[k] * b * b + (lengths[k] - restAtStart[k] - restAtEnd[k]) * (a * a + a * b + b * b) / 3;
        }
        return sum;
    }

    /// <summary>The sweep of a number: profile, path and way from the number, sizes and place by lot from it and <paramref name="seed"/>.</summary>
    internal static SweepCase Sweep(int seed, int index)
    {
        int way = index % 7, path = index / 7 % 14, shape = index / 98;
        var lot = new Random(seed + index);
        double size = Between(lot, 2, 3.5), deg = Math.PI / 180;
        var (region, area) = Shape(shape, lot, size);
        var pieces = PathOf(path, lot, out var meantPieces);
        bool closed = path is 10 or 11 or 12;
        // The profile's plane: at the path's start, square to it, with its x along the world's Y (which is square
        // to the sketch the path is drawn in).
        var heading = pieces[0].DerivativeAt(0).Normalized();
        var plane = new Frame3d(Vec3d.Zero, Vec3d.UnitY, Vec3d.Cross(heading, Vec3d.UnitY));
        var options = new SweepOptions();
        double twist = new[] { 30, 90, 180, 360 }[lot.Next(4)] * deg, scale = lot.Next(2) == 0 ? Between(lot, 0.5, 0.8) : Between(lot, 1.2, 1.6);
        double length = Length(meantPieces ?? pieces);
        // (Square to the arc itself, where the path is an arc's chords: turned from the first chord's direction to the arc's.)
        var meantPlane = plane;
        if (meantPieces != null)
        {
            var arcHeading = meantPieces[0].DerivativeAt(0).Normalized();
            meantPlane = new Frame3d(Vec3d.Zero, Vec3d.UnitY, Vec3d.Cross(arcHeading, Vec3d.UnitY));
        }
        double? volume = area * length;
        // (Bars cut and joined at a corner next to an arc hold a little less than a mitre would: there is no formula.)
        bool cutAndJoined = path == 6;
        string detail = "";
        switch (way)
        {
            case 1:
                {
                    options = new SweepOptions { Orientation = SweepOrientation.Parallel };
                    // (The profile's area times how far the path gets along the profile's normal, where the path never turns back against it.)
                    double least = double.MaxValue;
                    foreach (var piece in meantPieces ?? pieces) for (int i = 0; i <= 50; i++) least = Math.Min(least, Vec3d.Dot(piece.DerivativeAt(i / 50.0).Normalized(), meantPlane.ZDir));
                    volume = least > 0.05 && !closed ? area * Vec3d.Dot(pieces[^1].End - pieces[0].Start, meantPlane.ZDir) : null;
                    break;
                }
            case 2: options = new SweepOptions { TwistAngle = twist }; detail = $" by {twist / deg:F0} deg"; if (closed) volume = null; break;
            case 3: options = new SweepOptions { EndScale = scale }; detail = $" to {scale:F2}"; volume = closed ? null : area * Grown(new PlanarProfile(meantPlane, region), meantPieces ?? pieces, options); break;
            case 4: options = new SweepOptions { TwistAngle = twist, EndScale = scale }; detail = $" by {twist / deg:F0} deg to {scale:F2}"; volume = closed ? null : area * Grown(new PlanarProfile(meantPlane, region), meantPieces ?? pieces, options); break;
            case 5:
                {
                    var off = P(Between(lot, -1, 1), Between(lot, -1, 1)).Normalized() * Between(lot, 1.5, 3);
                    region = region.Transformed(p => p + off);
                    volume = null;
                    break;
                }
            case 6:
                {
                    double tilt = Between(lot, 10, 30) * deg * (lot.Next(2) == 0 ? 1 : -1);
                    plane = plane.Transformed(Mat4d.Rotate(plane.XDir, tilt));
                    meantPlane = plane;
                    volume = null;
                    break;
                }
        }
        // Where the whole thing sits: turned about an axis by lot and moved.
        var pose = Mat4d.Translate(new Vec3d(Between(lot, -20, 20), Between(lot, -20, 20), Between(lot, -20, 20)))
            * Mat4d.Rotate(new Vec3d(Between(lot, -1, 1), Between(lot, -1, 1), Between(lot, 0.2, 1)).Normalized(), Between(lot, 0, 2 * Math.PI));
        List<Curve3d> Placed(List<Curve3d> list) => list.Select(piece => piece switch
        {
            PlanarCurve3d flat => (Curve3d)new PlanarCurve3d(flat.Frame.Transformed(pose), flat.Curve),
            Polyline3d chain => new Polyline3d(chain.Points.Select(pose.TransformPoint).ToList()),
            _ => piece,
        }).ToList();
        if (cutAndJoined && way != 1) volume = null;
        string name = $"{Shapes[shape]} along {Paths[path]}, {Ways[way]}{detail}";
        var meant = meantPieces == null ? null : new SweepCase(name, new PlanarProfile(meantPlane.Transformed(pose), region), new Path3d(Placed(meantPieces)), options, volume);
        return new SweepCase(name, new PlanarProfile(plane.Transformed(pose), region), new Path3d(Placed(pieces)), options, volume, meant);
    }

    /// <summary>
    /// Whether a body is the sweep that was asked for, judged from the profile, the path and the way alone: every
    /// point of its skin, carried back along the path to where the profile set out, has to lie on the profile's
    /// outline (or, at the two ends of an open path, within the profile). Carried back means: undo where the path
    /// has got to, the turning of its direction up to there (about the normal of each flat stretch, and at a corner
    /// about the corner's own axis), the twist and the growth, each of the last two in proportion to the length of
    /// path behind. Nothing of how the kernel builds a sweep is used. Null when all is as it should be.
    /// </summary>
    internal static string? Swept(SweepCase c, ShapeMesh mesh, double within = 2e-6)
    {
        c = c.Meant ?? c;
        var plane = c.Profile.Plane;
        bool keeps = c.Options.Orientation == SweepOrientation.Parallel;
        // The path cut into stretches: each a straight line or one flat curve, with tables along it of the place,
        // the heading, the angle the heading has turned through and the length so far.
        var stretches = new List<(Func<double, Vec3d> At, Func<double, Vec3d> Speed, Vec3d Normal, bool Line)>();
        foreach (var piece in c.Path.Segments)
        {
            if (piece is Polyline3d chain)
                for (int i = 1; i < chain.Points.Count; i++)
                {
                    Vec3d from = chain.Points[i - 1], step = chain.Points[i] - from;
                    if (step.Length > 1e-9) stretches.Add((t => from + step * t, _ => step, Vec3d.Zero, true));
                }
            else if (piece is PlanarCurve3d flat)
            {
                // (A sketch's spline gives its direction by differences good to a millionth: taken here by finer ones.)
                Func<double, Vec3d> speed = flat.DerivativeAt;
                if (flat.Curve is SplineSeg2d)
                    speed = t =>
                    {
                        const double h = 1e-4;
                        if (t - 2 * h >= 0 && t + 2 * h <= 1) return (flat.PointAt(t - 2 * h) - flat.PointAt(t - h) * 8 + flat.PointAt(t + h) * 8 - flat.PointAt(t + 2 * h)) / (12 * h);
                        double d = t + 3 * h <= 1 ? h : -h;
                        return (flat.PointAt(t) * -11 + flat.PointAt(t + d) * 18 - flat.PointAt(t + 2 * d) * 9 + flat.PointAt(t + 3 * d) * 2) / (6 * d);
                    };
                stretches.Add((flat.PointAt, speed, flat.Frame.ZDir, flat.Curve is LineSeg2d));
            }
        }
        const int N = 256;
        int count = stretches.Count;
        var turned = new double[count][]; var lengths = new double[count][];
        var arrives = new Mat4d[count + 1];   // how the profile's directions have turned by the start of each stretch
        var behind = new double[count + 1];   // length of path before each stretch
        arrives[0] = Mat4d.Identity;
        for (int k = 0; k < count; k++)
        {
            var (_, speed, normal, line) = stretches[k];
            turned[k] = new double[N + 1]; lengths[k] = new double[N + 1];
            for (int i = 1; i <= N; i++)
            {
                Vec3d a = speed((i - 1.0) / N), b = speed((double)i / N), m = speed((i - 0.5) / N);
                turned[k][i] = turned[k][i - 1] + (line ? 0 : Math.Atan2(Vec3d.Dot(Vec3d.Cross(a, b), normal), Vec3d.Dot(a, b)));
                lengths[k][i] = lengths[k][i - 1] + (a.Length + 4 * m.Length + b.Length) / (6 * N);
            }
            behind[k + 1] = behind[k] + lengths[k][N];
            var end = (line ? Mat4d.Identity : Mat4d.Rotate(normal, turned[k][N])) * arrives[k];
            if (k + 1 < count || c.Path.IsClosed)
            {
                // At a corner: turned about the corner's own axis by the corner's angle.
                Vec3d a = speed(1).Normalized(), b = stretches[(k + 1) % count].Speed(0).Normalized(), axis = Vec3d.Cross(a, b);
                if (axis.Length > 1e-9) end = Mat4d.Rotate(axis.Normalized(), Math.Atan2(axis.Length, Vec3d.Dot(a, b))) * end;
            }
            arrives[k + 1] = end;
        }
        double total = behind[count];
        Vec3d start = stretches[0].At(0), heading = stretches[0].Speed(0).Normalized();
        // A twist or a changing size rests round every corner, and is shared out over the rest of the path (Laid).
        var (_, restAtStart, restAtEnd, share) = Laid(c.Profile, c.Path.Segments, c.Options, c.Path.IsClosed);
        // A point carried back from stretch k at parameter t (beyond 0 … 1 a straight stretch is carried on).
        Vec3d Back(int k, double t, Vec3d p)
        {
            var (at, speed, normal, line) = stretches[k];
            double inside = Math.Clamp(t, 0, 1);
            int i = Math.Min(N - 1, (int)(inside * N));
            double angle = 0, length = lengths[k][N] * t;
            if (!line)
            {
                Vec3d a = speed((double)i / N), b = speed(inside);
                angle = turned[k][i] + Math.Atan2(Vec3d.Dot(Vec3d.Cross(a, b), normal), Vec3d.Dot(a, b));
                length = lengths[k][i] + (a.Length + 4 * speed(0.5 * ((double)i / N + inside)).Length + b.Length) / 6 * (inside - (double)i / N);
            }
            double along = share[k] + (share[k + 1] - share[k]) * Math.Clamp((length - restAtStart[k]) / (lengths[k][N] - restAtStart[k] - restAtEnd[k]), 0, 1);
            // (Past its ends a curve is carried on straight, as it arrives or sets out: by t counted in its own length.)
            var place = line ? at(0) + speed(0) * t : at(inside) + speed(inside).Normalized() * ((t - inside) * lengths[k][N]);
            var v = p - place;
            if (!keeps) v = ((line ? Mat4d.Identity : Mat4d.Rotate(normal, angle)) * arrives[k]).Inverse().TransformVector(v);
            if (c.Options.TwistAngle != 0) v = Mat4d.Rotate(heading, -c.Options.TwistAngle * along).TransformVector(v);
            return start + v / (1 + (c.Options.EndScale - 1) * along);
        }
        // How far a point of the profile's plane is from the outline: from each of its curves, the nearest of a
        // row of places along it and then closer by halving.
        var curves = c.Profile.Regions.SelectMany(r => new[] { r.Outer }.Concat(r.Holes)).SelectMany(l => l.Segments).ToList();
        double FromOutline(Vec2d q)
        {
            double least = double.MaxValue;
            foreach (var curve in curves)
            {
                const int M = 96;
                int best = 0; double near = double.MaxValue;
                for (int i = 0; i <= M; i++) { double d = Vec2d.Distance(curve.PointAt((double)i / M), q); if (d < near) { near = d; best = i; } }
                double lo = Math.Max(0, (best - 1.0) / M), hi = Math.Min(1, (best + 1.0) / M);
                for (int it = 0; it < 60; it++)
                {
                    double m1 = lo + (hi - lo) / 3, m2 = hi - (hi - lo) / 3;
                    if (Vec2d.Distance(curve.PointAt(m1), q) < Vec2d.Distance(curve.PointAt(m2), q)) hi = m2; else lo = m1;
                }
                least = Math.Min(least, Vec2d.Distance(curve.PointAt(0.5 * (lo + hi)), q));
            }
            return least;
        }
        // How far the profile reaches from where the path starts.
        double reach = 0;
        foreach (var curve in curves)
            for (int i = 0; i <= 16; i++) reach = Math.Max(reach, Vec3d.Distance(plane.PointAt(curve.PointAt(i / 16.0)), start));
        int tried = 0, wrong = 0; double worst = 0; string where = "";
        int stride = Math.Max(1, mesh.Positions.Count / 600);
        for (int index = 0; index < mesh.Positions.Count; index += stride)
        {
            var p = mesh.Positions[index];
            tried++;
            double least = double.MaxValue;
            for (int k = 0; k < count && least > within; k++)
            {
                // Where along this stretch the point, carried back, lies in the profile's plane.
                // (A straight stretch is looked along past its ends, as far as a mitre can carry the profile's
                // furthest point: five times that point's distance from the path covers a corner of 157 degrees.)
                // A curve is looked along past an end only where it has a corner there: its bar is carried on
                // straight to the cut (PathSweep.cs, Joined).
                bool line = stretches[k].Line;
                bool Bent(int a, int b) => a >= 0 && b < count && Vec3d.Dot(stretches[a].Speed(1).Normalized(), stretches[b].Speed(0).Normalized()) < 1 - 1e-9;
                double past = line ? Math.Max(0.6, 5 * reach / stretches[k].Speed(0).Length) : 0;
                double pastStart = line ? past : Bent(k - 1, k) ? 5 * reach / lengths[k][N] : 0, pastEnd = line ? past : Bent(k, k + 1) ? 5 * reach / lengths[k][N] : 0;
                double from = -pastStart, to = 1 + pastEnd;
                double Off(double t) => Vec3d.Dot(Back(k, t, p) - plane.Origin, plane.ZDir);
                int M = (int)Math.Ceiling(48 * (to - from));
                double before = Off(from);
                for (int i = 1; i <= M && least > within; i++)
                {
                    double t1 = from + (to - from) * i / M, after = Off(t1);
                    // (Where a sampled place is itself in the plane, to within rounding, there is no change of
                    // sign to find it by: a point of an end face, or one that happens to sit over a sample.)
                    bool here = Math.Abs(after) < 1e-7, first = i == 1 && Math.Abs(before) < 1e-7;
                    if (here || first || before * after < 0)
                    {
                        double lo = from + (to - from) * (i - 1) / M, hi = t1, flo = before;
                        for (int it = 0; it < 60 && !here && !first; it++)
                        {
                            double mid = 0.5 * (lo + hi), f = Off(mid);
                            if (flo * f <= 0) hi = mid; else { lo = mid; flo = f; }
                        }
                        double t = here ? t1 : first ? from : 0.5 * (lo + hi);
                        var q = plane.ToLocal(Back(k, t, p));
                        double d = FromOutline(q);
                        // (At the ends of an open path the skin is the profile itself.)
                        bool end = !c.Path.IsClosed && ((k == 0 && Math.Abs(t) < 1e-6) || (k == count - 1 && Math.Abs(t - 1) < 1e-6));
                        if (end && c.Profile.Regions.Any(r => r.Contains(q))) d = 0;
                        least = Math.Min(least, d);
                    }
                    before = after;
                }
            }
            if (least > within) { wrong++; if (least > worst || worst == 0) { worst = least == double.MaxValue ? -1 : least; where = $"{p.X:F3},{p.Y:F3},{p.Z:F3}"; } }
        }
        return wrong == 0 ? null : $"{wrong} of {tried} points off the profile, by up to {worst:G3} at {where}";
    }

    // ---- lofts ----

    private static readonly int[] Kinds = { 0, 1, 8, 2, 9, 6, 7, 4 };
    internal static readonly string[] Layouts = { "two in line", "three in line", "four, shifted", "three, tilted", "three, each turned", "five round a bend" };

    /// <summary>The loft of a number.</summary>
    internal static LoftCase Loft(int seed, int index)
    {
        var lot = new Random(seed + 100000 + index);
        double deg = Math.PI / 180;
        bool ring = index >= 288;
        int k = ring ? index - 288 : index;
        bool ruled = k % 2 == 1;
        int pairing, layout, kind, count;
        if (ring) { pairing = k / 2 % 2 * 1; count = new[] { 3, 4, 6 }[k / 4 % 3]; kind = k / 12; layout = -1; }
        else { pairing = k / 2 % 3; layout = k / 6 % 6; kind = k / 36; count = new[] { 2, 3, 4, 3, 3, 5 }[layout]; }
        var sections = new List<PlanarProfile>();
        var names = new List<string>();
        double bend = Between(lot, 90, 150) * deg, arm = Between(lot, 18, 26), gap = Between(lot, 8, 14);
        for (int i = 0; i < count; i++)
        {
            // Which kind this section is: the loft's own, or (pairing 1) every other one the next kind in the list, or (2) one by lot.
            int its = pairing == 0 ? kind : pairing == 1 ? (i % 2 == 0 ? kind : (kind + 1) % 8) : (i == 0 ? kind : lot.Next(8));
            names.Add(Shapes[Kinds[its]]);
            var (region, _) = Shape(Kinds[its], lot, Between(lot, 3, 6));
            Frame3d plane;
            if (ring)
            {
                // Round a ring: planes through the world's Z axis, evenly spaced, each section out along its plane's x.
                double at = 2 * Math.PI * i / count;
                var outward = new Vec3d(Math.Cos(at), Math.Sin(at), 0);
                plane = new Frame3d(outward * arm, outward, Vec3d.UnitZ);
            }
            else
            {
                plane = new Frame3d(new Vec3d(0, 0, gap * i), Vec3d.UnitX, Vec3d.UnitY);
                switch (layout)
                {
                    case 2: plane = new Frame3d(new Vec3d(Between(lot, -3, 3), Between(lot, -3, 3), gap * i), Vec3d.UnitX, Vec3d.UnitY); break;
                    case 3: plane = plane.Transformed(Mat4d.RotateAbout(plane.Origin, new Vec3d(Between(lot, -1, 1), Between(lot, -1, 1), 0).Normalized(), Between(lot, 5, 25) * deg)); break;
                    case 4: plane = plane.Transformed(Mat4d.RotateAbout(plane.Origin, Vec3d.UnitZ, i * Between(lot, 15, 40) * deg)); break;
                    case 5:
                        {
                            // Round a bend: the plane z = 0 turned about a line parallel to the world's Y, an arm's length out along X.
                            plane = new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY).Transformed(Mat4d.RotateAbout(new Vec3d(arm, 0, 0), Vec3d.UnitY, -bend * i / (count - 1)));
                            break;
                        }
                }
            }
            sections.Add(new PlanarProfile(plane, region));
        }
        var pose = Mat4d.Translate(new Vec3d(Between(lot, -20, 20), Between(lot, -20, 20), Between(lot, -20, 20)))
            * Mat4d.Rotate(new Vec3d(Between(lot, -1, 1), Between(lot, -1, 1), Between(lot, 0.2, 1)).Normalized(), Between(lot, 0, 2 * Math.PI));
        sections = sections.Select(s => new PlanarProfile(s.Plane.Transformed(pose), s.Regions)).ToList();
        string through = names.Distinct().Count() == 1 ? $"{count} of {names[0]}" : string.Join(", ", names);
        return new LoftCase($"{through}; {(ring ? "round a ring" : Layouts[layout])}; {(ruled ? "ruled" : "smooth")}", sections, new LoftOptions { Ruled = ruled, Closed = ring });
    }

    /// <summary>
    /// Whether a lofted body passes through its sections: every outline it was asked to pass through has to lie on
    /// its skin (asked of nine points along each side of each outline, against the surfaces of the body's faces).
    /// Null when it does. How the body runs between the sections is the kernel's own choice and is not judged here.
    /// </summary>
    internal static string? Through(LoftCase c, BrepShape made)
    {
        var surfaces = made.Faces.Select(f => f.Surface).Distinct().ToList();
        int tried = 0, wrong = 0; double worst = 0;
        for (int k = 0; k < c.Sections.Count; k++)
            foreach (var region in c.Sections[k].Regions)
                foreach (var loop in new[] { region.Outer }.Concat(region.Holes))
                    foreach (var side in loop.Segments)
                        for (int i = 0; i <= 8; i++)
                        {
                            var p = c.Sections[k].Plane.PointAt(side.PointAt(i / 8.0));
                            tried++;
                            double least = double.MaxValue;
                            foreach (var surface in surfaces)
                            {
                                var uv = surface.Inverse(p, new Vec2d(0, 0));
                                least = Math.Min(least, Vec3d.Distance(surface.At(uv.X, uv.Y), p));
                                if (least < 1e-7) break;
                            }
                            if (least >= 1e-7) { wrong++; worst = Math.Max(worst, least); }
                        }
        return wrong == 0 ? null : $"{wrong} of {tried} points of the sections off the body, by up to {worst:G3}";
    }

    // ---- kept: some of each kind out of the list, so that what was made to work stays working ----

    /// <summary>The number the kept cases' sizes and places are drawn with.</summary>
    private const int Drawn = 1000;

    /// <summary>
    /// Sweeps of the list by number, each made and judged: a sound body, a closed mesh, every point of the mesh on
    /// the profile where the sweep's own definition carries it, and the volume a formula gives (the profile's area
    /// times the length of the path through its middle, with (1 + e + e²)/3 of it where it grows to e times its size).
    /// </summary>
    private static void Made(params int[] numbers)
    {
        var b = K.Brep;
        foreach (int n in numbers)
        {
            var c = Sweep(Drawn, n);
            string name = $"S{n} ({c.Name})";
            var body = b.Sweep(c.Profile, c.Path, c.Options);
            K.Check(body, name);
            var mesh = b.Tessellate(body, TessellationOptions.Default);
            Assert.Equal(0, K.OpenEdges(mesh), name + ": open edges in the mesh");
            string? off = Swept(c, mesh);
            Assert.True(off == null, name + ": " + off);
            if (c.Volume is { } v) Assert.RelNear(v, b.MassProperties(body).Volume, 1e-6, name + ": volume");
        }
    }

    /// <summary>Lofts of the list by number: a sound body, a closed mesh, and every section's outline on the body's skin.</summary>
    private static void Lofted(params int[] numbers)
    {
        var b = K.Brep;
        foreach (int n in numbers)
        {
            var c = Loft(Drawn, n);
            string name = $"L{n} ({c.Name})";
            var body = b.Loft(c.Sections, c.Options);
            K.Check(body, name);
            Assert.Equal(0, K.OpenEdges(b.Tessellate(body, TessellationOptions.Default)), name + ": open edges in the mesh");
            string? missed = Through(c, (BrepShape)body);
            Assert.True(missed == null, name + ": " + missed);
        }
    }

    /// <summary>
    /// Round a sharp corner the two bars meet in a mitre: each ends on the plane that halves the corner. Along two
    /// lines, a line bent out of its plane and a whole rectangle; plainly, to one side of the path, tilted against
    /// it, and keeping its direction.
    /// </summary>
    [Test] public static void SweepsRoundCorners() => Made(126, 224, 131, 132, 133, 35, 134, 182, 672, 188, 225);

    /// <summary>
    /// The round edge of a body picked as a path comes as a row of chords. It is swept as the arc it is: the same
    /// faces as along the arc itself (one ring of them, not one length of pipe for every chord).
    /// </summary>
    [Test]
    public static void SweepsAlongAnArcGivenAsChords()
    {
        Made(189, 92, 385, 289, 584, 389, 190, 194, 195);
        var b = K.Brep;
        // A rectangle along the chords, plainly: its four sides round the arc and its two ends, however many chords there are.
        var c = Sweep(Drawn, 189);
        Assert.True(((Polyline3d)c.Path.Segments[0]).Points.Count > 6, "the path is a row of chords");
        Assert.Equal(6, b.FaceCount(b.Sweep(c.Profile, c.Path, c.Options)), "faces of a rectangle swept along an arc given as chords");
    }

    /// <summary>Along a spline, part of an ellipse, and two arcs that lie in different planes; each of the seven ways.</summary>
    [Test]
    public static void SweepsAlongCurves() => Made(245, 246, 639, 150, 249, 544, 153, 546, 253, 548, 157, 158, 159, 160, 259, 162, 163, 262, 263, 166, 167);

    /// <summary>With a twist, a changing size, and both, along a line, an arc, and lines and arcs that run into each other.</summary>
    [Test]
    public static void SweepsWithATwistOrAChangingSize() => Made(198, 199, 200, 107, 108, 207, 114, 115, 508, 121, 122, 515);

    /// <summary>
    /// Round a corner next to an arc, where no mitre can be cut: the two bars are each carried on straight to the
    /// plane that halves the corner, cut off on it and joined. Profiles of straight sides: plainly, to one side of
    /// the path, tilted against it, and twisted. And round ones (a circle, a slot, a tube): plainly, to one side,
    /// and one of them tilted. And the seven that were the last of the list's 48 to be made: an ellipse and an egg,
    /// whose bar round the arc is a turned curve's surface cut at a slant (630, 635, 728); a circle twisted and one
    /// tilted, whose two sections in the plane of the cut part too gently to be told apart at their corner (44,
    /// 48); a tube twisted and growing (438); and a tilted slot whose sections agree to a hair along one side (342).
    /// </summary>
    [Test]
    public static void SweepsRoundACornerNextToAnArc() => Made(140, 145, 238, 243, 532, 537, 146, 534, 42, 47, 336, 434, 440, 630, 635, 728, 44, 48, 438, 342);

    /// <summary>
    /// With a twist, a changing size, and both, round corners: along two lines and along a line bent out of its
    /// plane. The twist and the growing rest round each corner and are shared out over the rest of the path, which
    /// is what the body's points and its volume are held to here.
    /// </summary>
    [Test]
    public static void SweepsWithATwistOrAChangingSizeRoundCorners() => Made(30, 31, 32, 37, 38, 39, 128, 129, 130, 136, 137, 227, 228, 235, 325, 333, 423, 431, 521, 529, 619, 627);

    /// <summary>
    /// Round a closed path (a circle, a rounded rectangle), where the body has no ends: plainly, to one side,
    /// tilted, and with one whole turn of twist (which brings the profile back as it set out). A tube among them,
    /// whose hole twists with it.
    /// </summary>
    [Test] public static void SweepsRoundClosedPaths() => Made(560, 266, 565, 174, 175, 180, 279, 667, 471);

    /// <summary>
    /// Round a closed path that brings the profile back other than it set out: twisted by other than whole turns,
    /// grown or shrunk, or both, round a circle, a rounded rectangle and a rectangle (whose corners are mitres). The
    /// body then has a seam where the path begins and ends: it is made in pieces that end flat there, or are cut
    /// there if it is a corner, and joined like the pieces at any other corner, what the two outlines do not share
    /// left as a step. Round and flat-sided profiles, a tube, an L.
    /// </summary>
    [Test] public static void SweepsRoundClosedPathsThatBringTheProfileBackChanged() => Made(72, 86, 172, 185, 268, 275, 284, 375, 466, 562, 571, 661, 675, 765, 774);

    /// <summary>To one side of the path and tilted against it, along lines and arcs.</summary>
    [Test] public static void SweepsOffThePathAndTilted() => Made(201, 202, 110, 209, 117, 216, 124, 223);

    /// <summary>What sweep still does not cover is refused, and the reason given.</summary>
    [Test]
    public static void WhatSweepDoesNotCoverIsRefused()
    {
        var b = K.Brep;
        foreach (var (n, why) in new[]
        {
            (113, "turns back through the profile's own plane"),
            // (A spline that bends more tightly than the rectangle is wide. Made, the body passes the kernel's check
            // and has the volume the formula gives, and is folded over itself all the same.)
            (147, "would fold over itself"),
        })
        {
            var c = Sweep(Drawn, n);
            try { b.Sweep(c.Profile, c.Path, c.Options); Assert.True(false, $"S{n} ({c.Name}) was made"); }
            catch (KernelException e) { Assert.True(e.Message.Contains(why), $"S{n} ({c.Name}): {e.Message}"); }
        }
    }

    /// <summary>
    /// What the Coil feature asks for: a round wire along a helix given as 48 chords a turn, every corner a mitre.
    /// To the wire's area times the length of the chords, which a mitre leaves as it is.
    /// </summary>
    [Test]
    public static void AWireAlongAHelixOfChords()
    {
        var b = K.Brep;
        double turns = 2, radius = 15, pitch = 8, wire = 3;
        int n = (int)(turns * 48);
        var points = new List<Vec3d>();
        for (int i = 0; i <= n; i++) { double t = turns * i / n, a = t * 2 * Math.PI; points.Add(new Vec3d(radius * Math.Cos(a), radius * Math.Sin(a), pitch * t)); }
        // (The wire's plane square to the first chord: its x the world's X less what of it lies along the chord.)
        PlanarProfile Wire(List<Vec3d> along)
        {
            var heading = (along[1] - along[0]).Normalized();
            var x = (Vec3d.UnitX - heading * Vec3d.Dot(heading, Vec3d.UnitX)).Normalized();
            return new PlanarProfile(new Frame3d(along[0], x, Vec3d.Cross(heading, x)), new Region2d(Loop2d.Circle(P(0, 0), wire / 2)));
        }
        var profile = Wire(points);
        var body = b.Sweep(profile, new Path3d(new Polyline3d(points)), new SweepOptions());
        K.Check(body, "wire along a helix of chords");
        Assert.Equal(n + 2, b.FaceCount(body), "a cylinder to each chord and the two ends");
        double length = 0;
        for (int i = 1; i <= n; i++) length += Vec3d.Distance(points[i - 1], points[i]);
        Assert.RelNear(Math.PI * wire * wire / 4 * length, b.MassProperties(body).Volume, 1e-9, "wire along a helix of chords");
        // Turns that run into each other (the pitch less than the wire) are refused.
        var tight = points.Select(p => new Vec3d(p.X, p.Y, p.Z * 2 / pitch)).ToList();
        Assert.Throws<KernelException>(() => b.Sweep(Wire(tight), new Path3d(new Polyline3d(tight)), new SweepOptions()));
    }

    /// <summary>Lofts between outlines of one kind: in line, shifted, tilted, turned, round a bend; smooth and ruled.</summary>
    [Test] public static void LoftsOfOneKind() => Lofted(0, 18, 94, 150, 174, 192, 49, 91, 205, 229, 265);

    /// <summary>
    /// Lofts between outlines of different kinds, which have different numbers of sides (a circle to a rectangle, a
    /// hexagon to a triangle, an egg to an ellipse): the sides are divided to match.
    /// </summary>
    [Test] public static void LoftsBetweenUnlikeOutlines() => Lofted(9, 29, 56, 76, 112, 130, 111, 131, 149, 167, 185, 71, 214, 250);

    /// <summary>
    /// Lofts closed into a ring: through three, four and six sections set round an axis, of one kind and of two.
    /// (The last two were long reported as missing a section by a point. The bodies were right: it was the search
    /// for the point of a surface nearest a given one that failed. In one, started straight across a round outline
    /// from the point, where the distance is at its greatest, it crept along on rounding error and ran out of
    /// steps a hair short. In the other the surface goes round the ring more than once, and the search came to
    /// rest on the surface as carried on past its own start, which passes close by the point there.)
    /// </summary>
    [Test] public static void LoftsRoundARing() => Lofted(290, 308, 326, 344, 364, 299, 317, 335, 353, 381, 288, 322);

    /// <summary>
    /// A square to a disc, ruled, to its exact volume. Each side of the square goes to a quarter of the circle, the
    /// corner to the point at 45 degrees; half way up the outline is the mean of the two, and so on, which makes
    /// the area at each height a quadratic and the volume h (S + M + C) / 3, with S the square's area 4 a², C the
    /// disc's π r², and M = 8 √2 a r / π what the two have between them.
    /// </summary>
    [Test]
    public static void ASquareToADiscExactly()
    {
        var b = K.Brep;
        double a = 3, r = 2.5, h = 10;
        var square = new PlanarProfile(Frame3d.XY, new Region2d(Loop2d.Rectangle(P(-a, -a), P(a, a))));
        var disc = new PlanarProfile(new Frame3d(new Vec3d(0, 0, h), Vec3d.UnitX, Vec3d.UnitY), new Region2d(Loop2d.Circle(P(0, 0), r)));
        double volume = h * (4 * a * a + 8 * Math.Sqrt(2) * a * r / Math.PI + Math.PI * r * r) / 3;
        foreach (bool discFirst in new[] { false, true })
        {
            var sections = discFirst ? new[] { disc, square } : new[] { square, disc };
            var body = b.Loft(sections, new LoftOptions { Ruled = true });
            K.Check(body, "square to disc");
            Assert.RelNear(volume, b.MassProperties(body).Volume, 1e-9, "square to disc, ruled" + (discFirst ? " (disc first)" : ""));
            // Four sides, each a flat triangle's worth and a quarter of a cone's worth in one ruled face, and the two ends.
            Assert.Equal(6, b.FaceCount(body), "faces of a square to a disc");
            Assert.Equal(0, K.OpenEdges(b.Tessellate(body, TessellationOptions.Default)), "square to disc: open edges in the mesh");
        }
    }

    /// <summary>
    /// Six equal discs set evenly round an axis, lofted smoothly into a ring: all but the ring a lathe would turn
    /// (the loft passes through the six and is not told the rest is a circle).
    /// </summary>
    [Test]
    public static void SixDiscsRoundARing()
    {
        var b = K.Brep;
        double arm = 12, r = 2;
        var sections = Enumerable.Range(0, 6).Select(i =>
        {
            var outward = new Vec3d(Math.Cos(i * Math.PI / 3), Math.Sin(i * Math.PI / 3), 0);
            return new PlanarProfile(new Frame3d(outward * arm, outward, Vec3d.UnitZ), new Region2d(Loop2d.Circle(P(0, 0), r)));
        }).ToList();
        var body = b.Loft(sections, new LoftOptions { Closed = true });
        K.Check(body, "ring of six discs");
        Assert.Equal(0, K.OpenEdges(b.Tessellate(body, TessellationOptions.Default)), "ring of six discs: open edges in the mesh");
        Assert.RelNear(2 * Math.PI * Math.PI * arm * r * r, b.MassProperties(body).Volume, 0.02, "ring of six discs against the true ring");
    }

    // ---- the list ----

    private static string Reason(string m)
    {
        m = m.Split('\n')[0];
        m = System.Text.RegularExpressions.Regex.Replace(m, @"-?\d+(\.\d+)?([eE]-?\d+)?", "N");
        return m.Length > 300 ? m[..300] : m;
    }

    /// <summary>A body's measures on one line: volume, the middle of its mass, its six moments about that middle.</summary>
    internal static string Measures(MassProperties m) =>
        $"v={m.Volume:F6} c={m.Centroid.X:F5},{m.Centroid.Y:F5},{m.Centroid.Z:F5} i={string.Join(",", m.InertiaAboutCentroid.Select(x => x.ToString("G9")))}";

    /// <summary>
    /// Every sweep and loft of the list, one line each. TARAZED_SHAPES=1000 (the number sizes and places are drawn
    /// with), TARAZED_SHAPES_PART=0/2 to share the list between processes, TARAZED_SHAPES_ONLY=S12,L5 for some only.
    /// Fails if anything the kernel made has a fault.
    /// </summary>
    [Test]
    public static void TheWholeList()
    {
        if (Environment.GetEnvironmentVariable("TARAZED_SHAPES") is not { Length: > 0 } seeds) { Assert.Skip("set TARAZED_SHAPES to the numbers to draw sizes and places with (TARAZED_SHAPES=1000)"); return; }
        var b = K.Brep;
        var part = (Environment.GetEnvironmentVariable("TARAZED_SHAPES_PART") ?? "0/1").Split('/').Select(int.Parse).ToArray();
        var only = (Environment.GetEnvironmentVariable("TARAZED_SHAPES_ONLY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        int made = 0, declined = 0; var faulty = new List<string>();
        foreach (int seed in seeds.Split(',').Select(int.Parse))
            for (int n = 0; n < Sweeps + Lofts; n++)
            {
                bool sweep = n < Sweeps;
                string id = sweep ? $"S{n}" : $"L{n - Sweeps}";
                if (n % part[1] != part[0] || (only.Count > 0 && !only.Contains(id))) continue;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string name = "?";
                try
                {
                    Shape body; double? volume = null;
                    if (sweep) { var c = Sweep(seed, n); name = c.Name; volume = c.Volume; clock.Restart(); body = b.Sweep(c.Profile, c.Path, c.Options); }
                    else { var c = Loft(seed, n - Sweeps); name = c.Name; clock.Restart(); body = b.Loft(c.Sections, c.Options); }
                    long took = clock.ElapsedMilliseconds;
                    string note = "";
                    if (!b.IsValid(body, out var problem)) note += " INVALID(" + Reason(problem ?? "") + ")";
                    int open = K.OpenEdges(b.Tessellate(body, TessellationOptions.Default));
                    if (open != 0) note += $" MESH({open})";
                    if (sweep && Swept(Sweep(seed, n), b.Tessellate(body, TessellationOptions.Default)) is { } off) note += " SHAPE(" + off + ")";
                    if (!sweep && Through(Loft(seed, n - Sweeps), (BrepShape)body) is { } missed) note += " SHAPE(" + missed + ")";
                    // The same that every other body in these tests is asked: a fine mesh that is closed, holds the body's volume and faces outwards everywhere.
                    try { K.Check(body, id); } catch (AssertionException e) { note += " CHECK(" + Reason(e.Message) + ")"; }
                    var measures = b.MassProperties(body);
                    if (volume is { } v && Math.Abs(measures.Volume - v) > 1e-6 * v) note += $" VOLUME({measures.Volume:F6} for {v:F6})";
                    if (note.Length > 0) faulty.Add($"{seed}/{id}:{note}");
                    made++;
                    Console.WriteLine($"{id}: {name} :: ok {took}ms{note} {Measures(measures)} f={b.FaceCount(body)}{(volume is { } w ? $" V={w:F6}" : "")}");
                }
                catch (KernelException e) { declined++; Console.WriteLine($"{id}: {name} :: DECLINED {clock.ElapsedMilliseconds}ms [{Reason(e.Message)}]"); }
                catch (Exception e) { faulty.Add($"{seed}/{id}: {e.GetType().Name}"); Console.WriteLine($"{id}: {name} :: CRASHED {clock.ElapsedMilliseconds}ms [{e.GetType().Name}: {Reason(e.Message)}]"); }
                Console.Out.Flush();
            }
        Console.WriteLine($"  {made + declined} sweeps and lofts: {made} made, {declined} declined, {faulty.Count} made with a fault");
        Assert.True(faulty.Count == 0, $"{faulty.Count} made with a fault: " + string.Join("; ", faulty.Take(5)));
    }
}
