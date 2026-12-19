using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// A profile moved along a screw: turned about an axis while it advances along it, the pitch for every full turn
// (the groove of a thread).
//
// Every corner of the profile runs along a helix. A helix has no formula the kernel could hold, so it is followed by
// a spline: once, for the angle of one piece (half a turn or less) on the circle of radius one, to within 2e-10 mm
// at the profile's outermost corner. Every helix of the sweep is that one spline: its control points moved out to
// the corner's radius, turned to where the piece starts, and raised by the pitch in step with the spline's own
// parameter, which is the angle turned. So at any parameter all the helices of a piece are at the same angle, to the
// last digit, and the height gained is exact.
//
// The sweep is made in pieces of half a turn or less, each piece a ring of faces, one for every side of the profile:
//   - under a line along the axis, a piece of the cylinder about the axis (exact);
//   - under any other line, the surface of the straight lines between the helices of the line's two ends (a
//     helicoid: the flank of a thread). What is round about the same axis cuts it in a curve that is known exactly:
//     a cylinder in the helix of its radius, a flat end and a chamfer's cone in a spiral (see Meets, which
//     Booleans.Meet asks).
// The two ends are the profile itself, flat, where the sweep starts and where it ends.
//
// Pieces rather than one face for the whole length: a face then never goes more than half round, so a point has one
// place on it and a plane or line meets it in one stretch.
//
// Refused for good (no kernel can make it): a profile as long along the axis as the pitch or longer, whose turns
// would run into each other. Refused here and left to OpenCascade: a profile with arcs or free curves in it, one
// that touches or crosses the axis, one whose plane runs along the axis but beside it.

/// <summary>Solids made by moving a profile along a screw.</summary>
internal static class Helical
{
    private static KernelException NotYet(string what) => new($"The Tarazed kernel cannot make this helical sweep yet: {what}.");
    private static KernelException DoesNotFit(string what)
    {
        var refusal = new KernelException($"Helical sweep: {what}.");
        refusal.Data[ForGood] = true;
        return refusal;
    }
    private const string ForGood = "TarazedCad.Helical.DoesNotFit";
    /// <summary>Whether a refusal says that the sweep asked for cannot be a solid (no kernel can make it), not that this kernel cannot make it yet.</summary>
    public static bool DoesNotFit(KernelException refusal) => refusal.Data.Contains(ForGood);

    /// <summary>Pieces to a full turn: no face goes further round than a turn divided by this.</summary>
    private const int PerTurn = 2;

    public static List<Solid> Sweep(PlanarProfile profile, Axis3d axis, double pitch, double turns, bool leftHanded)
    {
        if (profile == null || profile.Regions.Count == 0) throw new KernelException("Helical sweep: the profile is empty.");
        if (!double.IsFinite(pitch) || !(pitch > 1e-9)) throw new KernelException("Helical sweep: the pitch must be positive.");
        if (!double.IsFinite(turns) || !(turns > 1e-9) || turns > 10000) throw new KernelException("Helical sweep: the number of turns must be positive.");
        if (axis.Direction.IsZero()) throw new KernelException("Helical sweep: the axis direction is zero.");
        var f = profile.Plane;
        Vec3d d = axis.Direction.Normalized(), o = axis.Origin, normal = f.ZDir;
        if (Math.Abs(Vec3d.Dot(normal, d)) > 1e-6) throw new KernelException("Helical sweep: the profile plane must contain the axis.");
        // (Along the axis but beside it: the sides would not turn about the axis as flanks do.)
        if (Math.Abs(Vec3d.Dot(normal, o - f.Origin)) > Make.Tol) throw NotYet("the profile's plane runs along the axis but does not pass through it");

        // Where the profile lies: how far from the axis and to which side of it (in its plane), and over what length
        // of it.
        var aside = Vec3d.Cross(normal, d).Normalized();
        double rMin = double.MaxValue, rMax = double.MinValue, zMin = double.MaxValue, zMax = double.MinValue;
        foreach (var region in profile.Regions)
            foreach (var loop in new[] { region.Outer }.Concat(region.Holes))
                foreach (var p2 in loop.ToPolygon(0.01))
                {
                    var q = f.PointAt(p2) - o;
                    double z = Vec3d.Dot(q, d), r = Vec3d.Dot(q, aside);
                    rMin = Math.Min(rMin, r); rMax = Math.Max(rMax, r); zMin = Math.Min(zMin, z); zMax = Math.Max(zMax, z);
                }
        // (All of it to one side: a profile on both sides of the axis would be swept through itself.)
        if (rMin < 0) (rMin, rMax) = (-rMax, -rMin);
        if (rMin < 1e-6 * Math.Max(1, rMax)) throw NotYet("the profile touches or crosses the axis");
        if (zMax - zMin >= pitch * (1 - 1e-9))
            throw DoesNotFit("the profile is longer along the axis than the pitch, so the turns would run into each other. Use a larger pitch or a shorter profile");

        // The pieces: all of one angle, half a turn at most.
        int pieces = Math.Max(1, (int)Math.Ceiling(turns * PerTurn - 1e-9));
        double angle = MathX.TwoPi * turns / pieces;
        double rise = pitch / MathX.TwoPi;      // gained along the axis for each radian turned
        double way = leftHanded ? -1 : 1;       // which way round the profile turns as it advances

        // One piece of the circle of radius one, from angle 0 to the piece's angle, by the angle.
        var unit = Followed.Spline(t => new Vec3d(Math.Cos(t), Math.Sin(t), 0), t => new Vec3d(-Math.Sin(t), Math.Cos(t), 0), t => new Vec3d(-Math.Cos(t), -Math.Sin(t), 0),
            0, angle, Array.Empty<double>(), 2e-10 / Math.Max(1, rMax), () => NotYet("a helix could not be followed closely enough"));
        // A spline is a straight line by its own parameter when each control point is put at the mean of the knots
        // it reaches over: that is where the height of each control point is taken.
        int degree = unit.Degree, count = unit.Poles.Length;
        var reach = new double[count];
        for (int i = 0; i < count; i++) { double sum = 0; for (int j = 1; j <= degree; j++) sum += unit.Knots[i + j]; reach[i] = sum / degree; }

        // A point of the profile after turning through the angle a (and rising with it).
        Vec3d Placed(Vec3d p, double a)
        {
            var q = p - o; double z = Vec3d.Dot(q, d); var across = q - d * z;
            return o + d * (z + rise * a) + across * Math.Cos(a) + Vec3d.Cross(d, across) * (way * Math.Sin(a));
        }
        // The helix a point of the profile runs along over piece k, by the angle turned since the piece began.
        BSpline3 Helix(Vec3d p, int k)
        {
            double a0 = k * angle;
            var q = p - o; double z = Vec3d.Dot(q, d); var across = q - d * z;
            Vec3d x = across * Math.Cos(a0) + Vec3d.Cross(d, across) * (way * Math.Sin(a0)), y = Vec3d.Cross(d, x) * way;
            var poles = new Vec3d[count];
            for (int i = 0; i < count; i++) poles[i] = o + d * (z + rise * (a0 + reach[i])) + x * unit.Poles[i].X + y * unit.Poles[i].Y;
            return new BSpline3(degree, unit.Knots, poles);
        }

        // Which way the profile moves through its own plane: with the plane's normal or against it. The same for
        // every point, since the whole profile lies to one side of the axis.
        var anywhere = f.PointAt(profile.Regions[0].Outer.Segments[0].Start) - o;
        bool alongNormal = Vec3d.Dot(Vec3d.Cross(d, anywhere) * way, normal) > 0;

        var solids = new List<Solid>();
        foreach (var region in profile.Regions.Select(r => r.Normalized()))
        {
            var faces = new List<Face>();
            var startLoops = new List<List<(Edge, bool)>>(); var endLoops = new List<List<(Edge, bool)>>();
            foreach (var loop in new[] { region.Outer }.Concat(region.Holes))
            {
                var sides = Make.ProfileEdges(f, loop);
                if (sides.Any(s => s.Edge.Curve is not Line3)) throw NotYet("a profile with arcs or free curves in it");
                int n = sides.Count;
                // Corner i is where side i starts. The corners and the profile's sides at every place two pieces
                // meet (and at the two ends), and the helices between.
                var corners = new Vertex[pieces + 1][]; var ribs = new Edge[pieces + 1][]; var rails = new Edge[pieces][];
                corners[0] = sides.Select(s => s.Edge.V0).ToArray();
                ribs[0] = sides.Select(s => s.Edge).ToArray();
                for (int k = 1; k <= pieces; k++)
                {
                    corners[k] = corners[0].Select(c => new Vertex(Placed(c.P, k * angle))).ToArray();
                    ribs[k] = Enumerable.Range(0, n).Select(i => Make.Line(corners[k][i], corners[k][(i + 1) % n])).ToArray();
                }
                for (int k = 0; k < pieces; k++)
                    rails[k] = Enumerable.Range(0, n).Select(i => new Edge(Helix(corners[0][i].P, k), 0, angle, corners[k][i], corners[k + 1][i])).ToArray();

                for (int i = 0; i < n; i++)
                {
                    int next = (i + 1) % n;
                    Vec3d a = corners[0][i].P, b = corners[0][next].P, along = (b - a).Normalized();
                    // Away from the material, in the profile's plane: to the right of the way the outline runs.
                    var outward = Vec3d.Cross(along, normal);
                    var qa = a - o; double za = Vec3d.Dot(qa, d); var acrossA = qa - d * za;
                    var qb = b - o; double zb = Vec3d.Dot(qb, d); var acrossB = qb - d * zb;
                    bool alongAxis = Vec3d.Distance(acrossA, acrossB) <= Make.Tol;
                    // Which side of the surface is outside, settled where the sweep starts (every piece is the
                    // first one moved on). A cylinder's own normal points away from the axis; a helicoid's is the
                    // way it advances crossed with the way across, which at the start is the helix's direction
                    // crossed with the profile's side.
                    bool sense = alongAxis
                        ? Vec3d.Dot(acrossA, outward) > 0
                        : Vec3d.Dot(Vec3d.Cross(rails[0][i].Curve!.Deriv(0) + rails[0][next].Curve!.Deriv(0), b - a), outward) > 0;
                    for (int k = 0; k < pieces; k++)
                    {
                        double a0 = k * angle;
                        Edge low = rails[k][i], high = rails[k][next], before = ribs[k][i], after = ribs[k + 1][i];
                        if (alongAxis)
                        {
                            // A piece of the cylinder of this radius. Its own angle starts where the piece starts
                            // and grows the way the cylinder's axes turn, which a left-handed sweep runs against:
                            // that one starts at a full turn and comes down.
                            Vec3d x = acrossA * Math.Cos(a0) + Vec3d.Cross(d, acrossA) * (way * Math.Sin(a0));
                            var round = new CylinderSurface(o, x, Vec3d.Cross(d, x), d);
                            double u0 = leftHanded ? MathX.TwoPi : 0, u1 = u0 + way * angle;
                            Coedge Rail(Edge e, bool forward, double z) => new(e, forward, new Line2(new Vec2d(u0, z + rise * a0), new Vec2d(way, rise)));
                            Coedge Rib(Edge e, bool forward, double u, double shift) => new(e, forward, new Line2(new Vec2d(u, za + rise * shift), new Vec2d(0, zb - za)));
                            faces.Add(Face.Make(round, sense, new[] { new Loop(new[]
                            {
                                Rail(low, true, za), Rib(after, true, u1, a0 + angle), Rail(high, false, zb), Rib(before, false, u0, a0),
                            }) }));
                        }
                        else
                        {
                            // In the surface's own (u, v): u along the two helices (their angle brought to 0 … 1),
                            // v from this corner's helix (0) straight across to the next one's (1).
                            var flank = new LoftSurface(new[] { low.Curve!, high.Curve! }, new[] { 0.0, 0.0 }, new[] { angle, angle }, new[] { 0.0, 1.0 }, 1);
                            faces.Add(Face.Make(flank, sense, new[] { new Loop(new[]
                            {
                                Make.Iso(low, true, true, 0, 1 / angle), Make.Iso(after, true, false, 1),
                                Make.Iso(high, false, true, 1, 1 / angle), Make.Iso(before, false, false, 0),
                            }) }));
                        }
                    }
                }
                startLoops.Add(Enumerable.Range(0, n).Select(i => (ribs[0][i], true)).ToList());
                endLoops.Add(Enumerable.Range(0, n).Select(i => (ribs[pieces][i], true)).ToList());
            }
            // The two ends: the profile where the sweep starts, facing back the way it came, and where it ends,
            // facing on.
            double total = pieces * angle;
            var startOut = alongNormal ? -normal : normal;
            faces.Add(Make.Planar(Make.Plane(f.Origin, startOut, f.XDir), true, startLoops.Select(l => l.AsEnumerable())));
            Vec3d Turned(Vec3d v) => Placed(o + v, total) - Placed(o, total);
            faces.Add(Make.Planar(Make.Plane(Placed(f.Origin, total), -Turned(startOut), Turned(f.XDir)), true, endLoops.Select(l => l.AsEnumerable())));
            solids.Add(new Solid(faces));
        }
        return solids;
    }

    /// <summary>
    /// A surface of straight lines between two splines that is a flank: both splines run at one distance each from an
    /// axis, side by side (at any parameter both in one half plane from the axis), rising along it in step with the
    /// parameter. The straight line across is then the same at every place, only turned and raised.
    /// </summary>
    /// <param name="Origin">A point of the axis.</param>
    /// <param name="RA">Distance of the first spline (v = 0) from the axis; RB the second's (v = 1).</param>
    /// <param name="ZA">Height of the first spline along the axis where it starts (at From), measured from the world's origin; ZB the second's.</param>
    /// <param name="Rise">Height gained for each unit of the splines' parameter.</param>
    internal sealed record Flank(BSpline3 A, BSpline3 B, double From, double To, Vec3d Origin, Vec3d Axis, double RA, double RB, double ZA, double ZB, double Rise);

    // Asked of every pair of faces a cut looks at: worked out once for each surface.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LoftSurface, object> Known = new();
    private static readonly object NoFlank = new();

    /// <summary>
    /// What a surface is as a flank, or null when it is none. Told from the surface alone (its two splines), so a
    /// flank is still one after it was moved, mirrored, saved and loaded.
    /// </summary>
    public static Flank? AsFlank(Surface s) => s is LoftSurface loft ? Known.GetValue(loft, l => (object?)Recognised(l) ?? NoFlank) as Flank : null;

    private static Flank? Recognised(LoftSurface loft)
    {
        if (loft is not { VDegree: 1, Curves.Count: 2, UClosed: false }) return null;
        if (loft.Curves[0] is not BSpline3 a || loft.Curves[1] is not BSpline3 b) return null;
        if (a.Weights != null || b.Weights != null || a.Degree != b.Degree || a.Poles.Length != b.Poles.Length || !a.Knots.AsSpan().SequenceEqual(b.Knots)) return null;
        double from = loft.From[0], to = loft.To[0];
        if (loft.From[1] != from || loft.To[1] != to || !(to > from)) return null;
        int count = a.Poles.Length;
        double size = 1;
        for (int i = 1; i < count; i++) size = Math.Max(size, Math.Max(Vec3d.Distance(a.Poles[i], a.Poles[0]), Vec3d.Distance(b.Poles[i], a.Poles[0])));
        double slack = 1e-9 * size;

        // The axis. From one spline's control point to the other's is the step along the axis, the same for all,
        // and a step straight away from the axis that turns with the control point: so the differences between
        // those steps all lie square to the axis.
        Vec3d Step(int i) => (b.Poles[i] - a.Poles[i]) - (b.Poles[0] - a.Poles[0]);
        int far = 0;
        for (int i = 1; i < count; i++) if (Step(i).Length > Step(far).Length) far = i;
        var first = Step(far);
        if (first.Length <= slack) return null;
        int other = 0;
        for (int i = 1; i < count; i++) if (Vec3d.Cross(first, Step(i)).Length > Vec3d.Cross(first, Step(other)).Length) other = i;
        var square = Vec3d.Cross(first, Step(other));
        if (square.Length <= slack * first.Length) return null;
        var d = square.Normalized();

        // Seen along the axis the second spline is the first one made larger or smaller about the axis' point.
        Vec3d Flat(Vec3d p) => p - d * Vec3d.Dot(p, d);
        var along = Flat(a.Poles[far]) - Flat(a.Poles[0]);
        if (along.Length <= slack) return null;
        double larger = Vec3d.Dot(Flat(b.Poles[far]) - Flat(b.Poles[0]), along) / Vec3d.Dot(along, along);
        if (!(larger > 1e-6) || Math.Abs(larger - 1) <= 1e-9) return null;
        var centre = Vec3d.Zero;
        for (int i = 0; i < count; i++) centre += (Flat(b.Poles[i]) - Flat(a.Poles[i]) * larger) / (1 - larger);
        centre /= count;
        for (int i = 0; i < count; i++)
            if (Vec3d.Distance(Flat(b.Poles[i]) - centre, (Flat(a.Poles[i]) - centre) * larger) > slack) return null;

        // Along the first spline: one distance from the axis, and the height in step with the parameter.
        double ra = 0, za = 0, zb = 0, rise = 0;
        const int Places = 16;
        for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i <= Places; i++)
            {
                double t = from + (to - from) * i / Places;
                Vec3d pa = a.At(t), pb = b.At(t);
                double h = Vec3d.Dot(pa, d), r = Vec3d.Distance(Flat(pa), centre), across = Vec3d.Dot(pb, d) - h;
                if (pass == 0)
                {
                    if (i == 0) { ra = r; za = h; zb = h + across; }
                    if (i == Places) rise = (h - za) / (to - from);
                    continue;
                }
                if (Math.Abs(r - ra) > slack || Math.Abs(h - (za + rise * (t - from))) > slack || Math.Abs(across - (zb - za)) > slack) return null;
            }
        if (ra <= slack) return null;
        return new Flank(a, b, from, to, centre, d, ra, ra * larger, za, zb, rise);
    }

    /// <summary>
    /// The curves in which a flank meets a surface that is round about the flank's own axis and straight along it: a
    /// cylinder, a cone, or a flat face square to the axis. Null when the two are not such a pair.
    ///
    /// Such a surface is a straight line turned about the axis; in the half plane from the axis it is a·r + b·z = c
    /// (r from the axis, z along it). On the flank r and z are both linear in v (across), and z gains the rise with
    /// the parameter along, t. So where the two meet, v is a linear function of t: a straight line on the flank's own
    /// map. A cylinder (b = 0) gives v the same all along, which is one of the flank's own lines; anything else a
    /// line slanting across it, and that curve is a spline of one degree more than the flank's two (Slanted), exact.
    /// Where the surface's line and the flank's are parallel they meet in one of the flank's straight lines.
    /// </summary>
    public static List<Curve3>? Meets(Surface ruled, Surface other, double tol)
    {
        if (AsFlank(ruled) is not { } f) return null;
        var d = f.Axis;
        bool OnAxis(Vec3d p) { var q = p - f.Origin; return (q - d * Vec3d.Dot(q, d)).Length <= tol; }
        var straights = new List<(double A, double B, double C)>();
        switch (other)
        {
            case CylinderSurface c when c.TryRound(out var along, out double radius) && Vec3d.Cross(along, d).Length <= 1e-12 && OnAxis(c.O):
                straights.Add((1, 0, radius));
                break;
            case PlaneSurface flat when Vec3d.Cross(Vec3d.Cross(flat.X, flat.Y).Normalized(), d).Length <= 1e-12:
                straights.Add((0, 1, Vec3d.Dot(flat.O, d)));
                break;
            case ConeSurface k when k.TryRound(out var along) && Vec3d.Cross(along, d).Length <= 1e-12 && OnAxis(k.O):
            {
                // Two points of the cone's straight line: (distance from the axis, height). Past the tip the cone
                // goes on, on the far side of the axis: seen from this side, the line mirrored in the axis.
                double r0 = k.R0 * k.A.Length, r1 = (k.R0 + k.DR) * k.A.Length, z0 = Vec3d.Dot(k.O, d), z1 = Vec3d.Dot(k.O + k.C, d);
                double length = Math.Sqrt((r1 - r0) * (r1 - r0) + (z1 - z0) * (z1 - z0));
                double ka = (z1 - z0) / length, kb = -(r1 - r0) / length, kc = ka * r0 + kb * z0;
                straights.Add((ka, kb, kc));
                if (Math.Abs(k.DR) > 1e-12) straights.Add((-ka, kb, kc));
                break;
            }
            default: return null;
        }
        double dr = f.RB - f.RA, dz = f.ZB - f.ZA, across = Math.Sqrt(dr * dr + dz * dz);
        double slack = tol / across;    // of v, for the tolerance in length
        var found = new List<Curve3>();
        foreach (var (a, b, c) in straights)
        {
            // a·(RA + v·dr) + b·(ZA + rise·(t − From) + v·dz) = c
            double gain = a * dr + b * dz, left = c - a * f.RA - b * f.ZA, pace = b * f.Rise;
            if (Math.Abs(gain) <= 1e-9 * across)
            {
                // Parallel to the flank's lines: the one of them that lies in the surface, if there is one.
                if (Math.Abs(pace) * (f.To - f.From) <= tol) return null;
                double t = f.From + left / pace;
                if (t < f.From - 1e-9 * (f.To - f.From) || t > f.To + 1e-9 * (f.To - f.From)) continue;
                t = Math.Clamp(t, f.From, f.To);
                found.Add(new Line3(f.A.At(t), f.B.At(t) - f.A.At(t)));
                continue;
            }
            // v = v0 + v1·t
            double v1 = -pace / gain, v0 = left / gain - v1 * f.From;
            double atStart = v0 + v1 * f.From, atEnd = v0 + v1 * f.To;
            if (Math.Max(atStart, atEnd) < -slack || Math.Min(atStart, atEnd) > 1 + slack) continue;
            if (Math.Abs(atEnd - atStart) <= 1e-12)
            {
                var poles = new Vec3d[f.A.Poles.Length];
                for (int i = 0; i < poles.Length; i++) poles[i] = f.A.Poles[i] * (1 - atStart) + f.B.Poles[i] * atStart;
                found.Add(new BSpline3(f.A.Degree, f.A.Knots, poles));
            }
            else found.Add(Slanted(f.A, f.B, v0, v1));
        }
        return found;
    }

    /// <summary>
    /// The curve (1 − v)·a(t) + v·b(t) with v = v0 + v1·t: the line slanting across the straight lines between two
    /// splines of the same knots. A spline times a linear function is a spline of one degree more, with every knot
    /// once more; its control points come from the two splines' polar forms (the control point over a run of knots
    /// is the mean, over leaving out each knot of the run in turn, of v at that knot times the polar form at the
    /// others). Nothing is fitted.
    /// </summary>
    internal static BSpline3 Slanted(BSpline3 a, BSpline3 b, double v0, double v1)
    {
        int n = a.Degree; var knots = a.Knots;
        var raised = new List<double>();
        for (int i = 0; i < knots.Length; i++)
        {
            raised.Add(knots[i]);
            if (i + 1 == knots.Length || knots[i + 1] > knots[i]) raised.Add(knots[i]);
        }
        var poles = new Vec3d[raised.Count - n - 2];
        var args = new double[n];
        for (int i = 0; i < poles.Length; i++)
        {
            // A stretch between two knots that this control point reaches over, and the same stretch in the old knots.
            int j = i; while (!(raised[j + 1] > raised[j])) j++;
            double inside = 0.5 * (raised[j] + raised[j + 1]);
            int span = n; while (span + 1 < knots.Length - n - 1 && knots[span + 1] <= inside) span++;
            var sum = Vec3d.Zero;
            for (int skip = 0; skip <= n; skip++)
            {
                int w = 0;
                for (int q = 0; q <= n; q++) if (q != skip) args[w++] = raised[i + 1 + q];
                double v = v0 + v1 * raised[i + 1 + skip];
                sum += Polar(a, span, args) * (1 - v) + Polar(b, span, args) * v;
            }
            poles[i] = sum / (n + 1);
        }
        return new BSpline3(n + 1, raised.ToArray(), poles);
    }

    /// <summary>
    /// The polar form of the piece of a spline between knots[span] and knots[span + 1]: de Boor's steps with a
    /// different value put in at each (the same value at all of them gives the point of the curve there).
    /// </summary>
    private static Vec3d Polar(BSpline3 curve, int span, double[] args)
    {
        int n = curve.Degree; var knots = curve.Knots;
        var d = new Vec3d[n + 1];
        for (int j = 0; j <= n; j++) d[j] = curve.Poles[span - n + j];
        for (int r = 1; r <= n; r++)
            for (int j = n; j >= r; j--)
            {
                int i = span - n + j;
                double part = (args[r - 1] - knots[i]) / (knots[i + n + 1 - r] - knots[i]);
                d[j] = d[j - 1] * (1 - part) + d[j] * part;
            }
        return d[n];
    }
}
