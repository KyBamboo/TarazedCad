using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// A round or a chamfer whose side leaves its face before the end ("kind 1" in the hand-over record).
//
// The rolled round (Rolling.cs) changes the body directly: each of the edge's two faces loses the strip between the
// edge and the line where the ball touches it. That needs the face to be there as far as the ball reaches. Where
// something joined onto the body covers some of the face (a ball joined on across a thread's groove, hiding the far
// side of the groove's floor and, further on, more and more of it until it hides the edge itself), the line where
// the ball touches the floor runs off the floor's face and onto the part joined on, and the rolled round is
// refused: "an edge that the round does not end on".
//
// The rule (the same as for a part joined onto a post, Blend.HeldBack): the round is made as if the faces it runs
// on were whole, and what was joined on across its path is left as it is. For an inside edge that is the body with
// the round's strip joined on, the strip being what the round adds when the faces are whole; what of the strip
// lies inside the part joined on is in the body already. For an outside edge it is the body less the strip, but
// for what of the strip lies inside the part.
//
// How. The strip is made by the rolled round itself, on the body with the part taken out of the round's way:
//
// 1. Along the run, the place the ball touches each face is looked for on the face. Where it is off the face, the
//    face is narrowed there, and the face across the edge it went over is what narrows it.
// 2. The eased body: the body with each such part taken off the narrowed face.
//    Where the face and the part both have a formula for their solid (a flat face, a round cylinder, a ball, a
//    ring, a cone): the body less what of the part stands on the face's surface. (What is taken is the part's
//    solid on the air side of the face's surface, the face's own surface showing under it. It is taken in pieces
//    divided where the face's own faces are divided round a closed surface, so that the floor uncovered merges
//    into the floor's faces turn by turn: a face is never wider than one turn.)
//    Where the face has no formula (a thread's fitted flank), and only beside an outside edge: the body less a
//    thin slab made on the face's own surface along the narrowed stretch of the run (Slab). The part then
//    overhangs a slot, and the face shows as far as the ball reaches. Beside an outside edge the ball is inside
//    the body, so nothing above the face is in its way.
//    Where such a face is narrowed at the run's own end (its edge on the end face is shorter than the ball
//    reaches, and what cuts it short is a part standing on it), and the end face is flat and meets the face at
//    an inside edge (a thread's start wall): the slab goes to the end, flush with the end face, its end a flat
//    face on the end face's own plane. The round's cross-section at such an end is not on the end face (the
//    other face of the run goes on behind it): all the end needs of it is its edge with this face.
//    A part's solid, for all of this: the part's own formula (a ball, a ring; a cone as long as all that shows
//    of it on the body and a quarter more); a flat face or a post's side has no end of its own and is taken as
//    all that lies behind it, near its faces; and faces of a part that meet at an outside edge bound one part
//    together, whose solid is what lies behind all of them.
// 3. The round or chamfer of the same edges on the eased body, by every way the kernel has.
// 4. The body: the eased body's round with the parts put back, which is the eased body's round joined with what
//    of the body lies in the parts' solids. (What easing took lay in the parts, so the body is the eased body
//    and what of the body lies in the parts; and the rule's body, for an inside edge and an outside one alike,
//    is the eased body's round and the same. Two combinings with bodies of a few faces with formulas.)
//    Should that not be made: by the strip, as it was first done (the difference between the eased body and its
//    round, one solid, joined onto the body or taken from it but for what lies in the parts).
//
// What comes out must be one sound solid, and must change the body by what the round changes the eased body
// outside the parts, each volume measured by itself, to two millionths; and no edge of the body that was not
// picked may lie along the run that was rounded. Anything else, and nothing is made: what was said stands.
//
// Not covered, and refused as before: a face without a formula narrowed beside an inside edge (the slab would
// have to be as high as the round, and would cut into the other face); a face narrowed by a cut and not by a part
// joined on (the face would have to be filled in, and a cut cannot be told from a face that is simply narrow); a
// narrowing at the run's own end other than the one above (a face with a formula; an end face that is not flat,
// or that the run runs out through, which would have to be uncovered itself); picks of more than one run.
//
// Held: KindOneTests (three shapes with a formula for what the rule gives, asked of this directly, the third
// with its narrowing at the run's own end; the list's 135.1, 139.1 and 137.3 against the same round or chamfer
// made before the part was joined on).
internal static class WholeFaces
{
    [ThreadStatic] private static bool _busy;

    /// <summary>Said by a test to have the kernel as it was before this (the refusal stands): nothing else sets it.</summary>
    [ThreadStatic] internal static bool Off;

    /// <summary>Why the last try made nothing (for the tests and the log; nothing is decided by it).</summary>
    [ThreadStatic] internal static string? Why;
    private static BrepShape? No(string why) { Why = why; return null; }

    /// <summary>Told what is found on the way, where a test wants to know (nothing is decided by it).</summary>
    [ThreadStatic] internal static Action<string>? Told;
    private static void Tell(Func<string> what) { if (Told != null) Told(what()); }

    /// <summary>
    /// The round or chamfer of one run of edges made as if the faces beside it were whole, where a part joined onto
    /// the body narrows one of them; or null where this is not such a pick, or any step is not made.
    /// </summary>
    public static BrepShape? Run(BrepKernel k, BrepShape body, IReadOnlyList<int> edges, double size, bool round)
    {
        // (The round of the eased body is asked of the kernel as any round is; it does not come back here.)
        if (_busy || Off) return null;
        StageClock.Mark("the ways before (each refusing)");
        _busy = true;
        Why = null;
        try { return Made(k, body, edges, size, round); }
        catch (KernelException said) { return No("a step was not made: " + said.Message + (Environment.GetEnvironmentVariable("TARAZEDCAD_KIND1_TRACE") == "1" ? " AT " + string.Join(" < ", (said.StackTrace ?? "").Split('\n').Take(6).Select(x => x.Trim())) : "")); }
        finally { _busy = false; }
    }

    /// <summary>A face's surface as a solid with a formula: the solid, and whether the body lies inside it at the face.</summary>
    private static (Shape Solid, bool BodyInside)? Formula(BrepKernel k, Face f, double wide, IReadOnlyList<Face>? shown = null)
    {
        var c = f.Loops[0].Coedges.First(x => !x.Edge.IsDegenerate);
        var uv = c.Pcurve.At(0.5 * (c.Edge.T0 + c.Edge.T1));
        Vec3d at = f.Surface.At(uv.X, uv.Y), outward = f.Outward(uv.X, uv.Y).Normalized();
        static (Vec3d X, Vec3d Y) Square(Vec3d n) { var x = Vec3d.Cross(n, Math.Abs(n.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY).Normalized(); return (x, Vec3d.Cross(n, x)); }
        switch (f.Surface)
        {
            case PlaneSurface:
            {
                // All that lies behind the flat face, as far as the body goes and further.
                var (x, y) = Square(-outward);
                return (k.Box(new Frame3d(at - x * wide - y * wide, x, y), 2 * wide, 2 * wide, 2 * wide), true);
            }
            case CylinderSurface cylinder when cylinder.TryRound(out var axis, out double radius):
            {
                var foot = cylinder.O + axis * Vec3d.Dot(at - cylinder.O, axis);
                var (x, y) = Square(axis);
                return (k.Cylinder(new Frame3d(foot - axis * wide, x, y), radius, 2 * wide), Vec3d.Dot(outward, at - foot) > 0);
            }
            case SphereSurface sphere when sphere.TryRound(out double radius):
                return (k.Sphere(sphere.O, radius), Vec3d.Dot(outward, at - sphere.O) > 0);
            case TorusSurface ring when ring.TryRound(out double scale):
            {
                Vec3d axis = ring.C.Normalized(), x = ring.A.Normalized();
                // The middle of the tube nearest the place.
                var flat = at - ring.O - axis * Vec3d.Dot(at - ring.O, axis);
                if (flat.Length < 1e-9 * (1 + ring.R * scale)) return null;
                var middle = ring.O + flat.Normalized() * (ring.R * scale);
                return (k.Torus(new Frame3d(ring.O, x, Vec3d.Cross(axis, x)), ring.R * scale, ring.Rt * scale), Vec3d.Dot(outward, at - middle) > 0);
            }
            case ConeSurface cone when cone.TryRound(out var axis) && Math.Abs(cone.DR) > 1e-12:
            {
                // The cone's own length of the axis that the face has, and a little more either way, but not past
                // its tip: p = O + (A cos u + B sin u)(R0 + v DR) + C v.
                // (For a part joined on: as long as all that shows of it on the body, every face on this one surface,
                // not only the face that narrows. A cone that shows in two places a turn apart is one cone.)
                var outline = (shown ?? new[] { f }).SelectMany(x => x.Loops).SelectMany(l => PlaneSplit.Polygon(l)).ToList();
                double lo = outline.Min(x => x.A.Y), hi = outline.Max(x => x.A.Y), tip = -cone.R0 / cone.DR, more = 0.25 * (hi - lo) + 1e-6;
                lo -= more; hi += more;
                if (tip < 0.5 * (lo + hi)) lo = Math.Max(lo, tip); else hi = Math.Min(hi, tip);
                if (!(hi > lo)) return null;
                double r1 = Math.Abs(cone.R0 + lo * cone.DR) * cone.A.Length, r2 = Math.Abs(cone.R0 + hi * cone.DR) * cone.A.Length;
                bool forward = Vec3d.Dot(cone.C, axis) > 0;
                var (x, y) = Square(forward ? axis : -axis);
                var foot = cone.O + cone.C * (Vec3d.Dot(at - cone.O, cone.C) / Vec3d.Dot(cone.C, cone.C));
                return (k.Cone(new Frame3d(cone.O + cone.C * lo, x, y), r1, r2, (hi - lo) * cone.C.Length), Vec3d.Dot(outward, at - foot) > 0);
            }
            default: return null;
        }
    }

    /// <summary>One face's share of a slab: a stretch of an edge of the run with one of its two faces; From to To is the way the run goes (To may be the lesser).</summary>
    internal sealed record Piece(Face F, Edge E, Coedge C, double From, double To);

    /// <summary>
    /// A thin slab standing on the faces along one side of a run, on the air side: from the run's edges as far into
    /// the faces as <paramref name="width"/>, and <paramref name="thick"/> high. For faces whose surface has no
    /// formula for a solid (fitted ones). Taken from the body it uncovers the faces' own surfaces under whatever
    /// stands on them there. Null where a surface does not go that far or the slab is not a sound body.
    /// </summary>
    /// <remarks>
    /// One slab for the whole stretch, however many faces it passes over: two slabs set end to end would meet
    /// wall to wall, and walls that all but lie in one another are what the combining cannot take. Its foot is a
    /// face on each surface: the run's edge; at each end a line into the face (where the run passes from one face
    /// to the next, the edge between the two faces, carried on if it is too short: that shortness is the very
    /// thing being cured; elsewhere a straight step in (u, v) square to the run); and the far side, the edge moved
    /// across the surface by a step in (u, v) that changes evenly from the one end line's to the other's. The
    /// other faces are ruled: each between an edge of the foot and the same edge lifted off the surface along its
    /// normal, and the top between the two long lifted edges. Only the foot has to lie anywhere in particular.
    /// </remarks>
    internal static Shape? Slab(BrepKernel k, IReadOnlyList<Piece> pieces, double width, double thick, (Face End, Edge Along)? flushFirst = null, (Face End, Edge Along)? flushLast = null)
    {
        int n = pieces.Count;
        if (n == 0 || pieces.Any(p => !(Math.Abs(p.To - p.From) > 1e-9 * (p.E.T1 - p.E.T0)))) return null;
        static Vec3d On(Piece p, Vec2d uv) => p.F.Surface.At(uv.X, uv.Y);
        static Vec3d Out(Piece p, Vec2d uv) => p.F.Outward(uv.X, uv.Y).Normalized();
        static Vec2d Uv(Piece p, double t) => p.C.Pcurve.At(t);
        // Into the face, square to the edge (a face lies to the left of its boundary, the surface's own normal up).
        static Vec3d Into(Piece p, double t) { var uv = Uv(p, t); var along = p.E.Curve!.Deriv(t).Normalized(); return Vec3d.Cross(p.F.Surface.Normal(uv.X, uv.Y), p.C.Forward ? along : -along).Normalized(); }
        // The step in (u, v) that goes the width that way.
        Vec2d? Step(Piece p, double t)
        {
            var uv = Uv(p, t);
            p.F.Surface.Eval(uv.X, uv.Y, out _, out var su, out var sv);
            var into = Into(p, t);
            double g11 = Vec3d.Dot(su, su), g12 = Vec3d.Dot(su, sv), g22 = Vec3d.Dot(sv, sv), det = g11 * g22 - g12 * g12, r1 = Vec3d.Dot(su, into), r2 = Vec3d.Dot(sv, into);
            if (Math.Abs(det) < 1e-18) return null;
            var step = new Vec2d((r1 * g22 - r2 * g12) / det, (r2 * g11 - r1 * g12) / det) * width;
            double went = Vec3d.Dot(On(p, uv + step) - On(p, uv), into);
            return went > 0.2 * width ? step * (width / went) : null;
        }
        // Whether the surface goes as far as a place: asked for beyond where it ends, it comes back as another.
        static bool Has(Piece p, Vec2d uv) { var back = p.F.Surface.Inverse(On(p, uv), uv); return Vec2d.Distance(back, uv) <= 1e-6 * (1 + uv.Length); }
        KernelException Refused() => new("the foot of a slab on a fitted face cannot be followed closely enough");

        // The lines across the slab: one at each end and one wherever it passes from one piece to the next.
        var footLine = new Edge[n + 1]; var topLine = new Edge[n + 1]; var postNear = new Edge[n + 1]; var postFar = new Edge[n + 1];
        var nearToFar = new bool[n + 1];
        var lineOnBefore = new Curve2?[n + 1]; var lineOnAfter = new Curve2?[n + 1];
        var stepBefore = new Vec2d[n + 1]; var stepAfter = new Vec2d[n + 1];
        // (At an end that is flush with the run's end face: what is added to the surface's own normal there, so that
        // the end of the slab is lifted in that face's plane. Nothing anywhere else.)
        var leanNear = new Vec3d[n + 1]; var leanFar = new Vec3d[n + 1];
        for (int j = 0; j <= n; j++)
        {
            Piece? before = j > 0 ? pieces[j - 1] : null, after = j < n ? pieces[j] : null;
            var one = after ?? before!;
            double at = after != null ? after.From : before!.To;
            var corner = one.E.Curve!.At(at);
            Vec3d farPoint;
            Edge? between = null; Vertex? shared = null;
            var flush = j == 0 ? flushFirst : j == n ? flushLast : null;
            if (flush is { } atEnd)
            {
                // The run's own end, on a flat face that meets this one at an inside edge: the slab ends flush
                // with that face, its end line the edge between the two (carried on, as below).
                if (atEnd.End.Surface is not PlaneSurface) return null;
                between = atEnd.Along;
                shared = Vec3d.Distance(between.V0.P, corner) <= Vec3d.Distance(between.V1.P, corner) ? between.V0 : between.V1;
                if (Vec3d.Distance(shared.P, corner) > 1e-7 || between.Curve == null) return null;
            }
            else if (before != null && after != null && !ReferenceEquals(before.F, after.F))
            {
                // The edge between the two faces that starts at the corner the run passes through.
                shared = Math.Abs(before.To - before.E.T1) < Math.Abs(before.To - before.E.T0) ? before.E.V1 : before.E.V0;
                between = before.F.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).FirstOrDefault(x => !x.IsDegenerate && x.Curve != null && !ReferenceEquals(x, before.E) && !ReferenceEquals(x, after.E)
                    && (ReferenceEquals(x.V0, shared) || ReferenceEquals(x.V1, shared)) && after.F.Loops.SelectMany(l => l.Coedges).Any(c => ReferenceEquals(c.Edge, x)));
                if (between == null) return null;
            }
            if (between != null)
            {
                // Along it (and on past its end, if it is shorter) to the width from the corner.
                bool fromStart = ReferenceEquals(between.V0, shared);
                double t0 = fromStart ? between.T0 : between.T1, way = fromStart ? 1 : -1, speed = between.Curve!.Deriv(t0).Length;
                if (!(speed > 0)) return null;
                double t1 = t0 + way * width / speed;
                for (int i = 0; i < 20; i++)
                {
                    double gone = Vec3d.Distance(between.Curve.At(t1), corner);
                    if (!(gone > 0)) return null;
                    t1 = t0 + (t1 - t0) * width / gone;
                }
                farPoint = between.Curve.At(t1);
                Vertex nearV = new(corner), farV = new(farPoint);
                footLine[j] = t1 > t0 ? new Edge(between.Curve, t0, t1, nearV, farV) : new Edge(between.Curve, t1, t0, farV, nearV);
                nearToFar[j] = t1 > t0;
                double tm = 0.5 * (t0 + t1);
                if (flush != null)
                {
                    var uvO = one.F.Surface.Inverse(between.Curve.At(tm), Uv(one, at));
                    var lineOn = PlaneSplit.Pcurve(one.F.Surface, between.Curve, Math.Min(t0, t1), Math.Max(t0, t1), uvO);
                    var step = lineOn.At(t1) - Uv(one, at);
                    if (!Has(one, Uv(one, at) + step) || Vec3d.Distance(On(one, Uv(one, at) + step), farPoint) > 1e-7) return null;
                    stepBefore[j] = stepAfter[j] = step;
                    lineOnBefore[j] = lineOnAfter[j] = lineOn;
                }
                else
                {
                var uvB = before!.F.Surface.Inverse(between.Curve.At(tm), Uv(before, before.To)); var uvA = after!.F.Surface.Inverse(between.Curve.At(tm), Uv(after, after.From));
                lineOnBefore[j] = PlaneSplit.Pcurve(before.F.Surface, between.Curve, Math.Min(t0, t1), Math.Max(t0, t1), uvB);
                lineOnAfter[j] = PlaneSplit.Pcurve(after.F.Surface, between.Curve, Math.Min(t0, t1), Math.Max(t0, t1), uvA);
                stepBefore[j] = lineOnBefore[j]!.At(t1) - Uv(before, before.To);
                stepAfter[j] = lineOnAfter[j]!.At(t1) - Uv(after, after.From);
                if (!Has(before, Uv(before, before.To) + stepBefore[j]) || !Has(after, Uv(after, after.From) + stepAfter[j])) return null;
                if (Vec3d.Distance(On(before, Uv(before, before.To) + stepBefore[j]), farPoint) > 1e-7 || Vec3d.Distance(On(after, Uv(after, after.From) + stepAfter[j]), farPoint) > 1e-7) return null;
                }
            }
            else
            {
                // A straight step in (u, v), square to the run.
                if (Step(one, at) is not { } step) return null;
                var uv = Uv(one, at);
                if (!Has(one, uv + step)) return null;
                Vec3d Slope(double l) { one.F.Surface.Eval(uv.X + step.X * l, uv.Y + step.Y * l, out _, out var su, out var sv); return su * step.X + sv * step.Y; }
                var line = Followed.Spline(l => On(one, uv + step * l), Slope, null, 0, 1, Array.Empty<double>(), 2e-10, Refused);
                farPoint = line.At(1);
                footLine[j] = new Edge(line, 0, 1, new Vertex(corner), new Vertex(farPoint));
                nearToFar[j] = true;
                stepBefore[j] = stepAfter[j] = step;
                if (before != null) lineOnBefore[j] = new Line2(Uv(before, before.To), step);
                if (after != null) lineOnAfter[j] = new Line2(Uv(after, after.From), step);
            }
            Vertex near = nearToFar[j] ? footLine[j].V0 : footLine[j].V1, far = nearToFar[j] ? footLine[j].V1 : footLine[j].V0;
            var uvNear = Uv(one, at);
            Vec3d upNear = Out(one, uvNear), upFar = Out(one, uvNear + (after != null ? stepAfter[j] : stepBefore[j]));
            if (flush is { } cap)
            {
                // Lifted in the end face's plane (the surface's normal there with what of it leaves the plane taken off).
                var across = cap.End.Surface.Normal(0, 0).Normalized();
                Vec3d inNear = upNear - across * Vec3d.Dot(upNear, across), inFar = upFar - across * Vec3d.Dot(upFar, across);
                if (inNear.Length < 0.5 || inFar.Length < 0.5) return null;
                leanNear[j] = inNear.Normalized() - upNear; leanFar[j] = inFar.Normalized() - upFar;
                upNear += leanNear[j]; upFar += leanFar[j];
            }
            Vertex nearUp = new(corner + upNear * thick), farUp = new(farPoint + upFar * thick);
            topLine[j] = Make.Line(nearUp, farUp); postNear[j] = Make.Line(near, nearUp); postFar[j] = Make.Line(far, farUp);
        }

        // A ruled face between two edges that run the same way, with the two that join their ends; its inside is
        // told by a direction at its middle that points into the slab.
        static Face Ruled(Edge lower, bool lowerForward, Edge upper, bool upperForward, Edge left, Edge right, Vec3d inward)
        {
            // (u runs from the left line to the right one; an edge that runs the other way is followed backwards.)
            var loft = new LoftSurface(new[] { lower.Curve!, upper.Curve! }, new[] { lowerForward ? lower.T0 : lower.T1, upperForward ? upper.T0 : upper.T1 }, new[] { lowerForward ? lower.T1 : lower.T0, upperForward ? upper.T1 : upper.T0 }, new[] { 0.0, 1.0 }, 1);
            Coedge Along(Edge x, bool forward, bool with, double v) => forward
                ? Make.Iso(x, with, true, v, 1 / (x.T1 - x.T0), -x.T0 / (x.T1 - x.T0)) : Make.Iso(x, !with, true, v, -1 / (x.T1 - x.T0), x.T1 / (x.T1 - x.T0));
            return new Face(loft, Vec3d.Dot(loft.Normal(0.5, 0.5), inward) < 0, new[] { new Loop(new[]
            {
                Along(lower, lowerForward, true, 0), Make.Iso(right, true, false, 1), Along(upper, upperForward, false, 1), Make.Iso(left, false, false, 0),
            }) });
        }

        var faces = new List<Face>();
        for (int i = 0; i < n; i++)
        {
            var p = pieces[i];
            var s = p.F.Surface; var pc = p.C.Pcurve;
            double lo = Math.Min(p.From, p.To), hi = Math.Max(p.From, p.To);
            bool up = p.To > p.From;
            Vec2d stepFrom = stepAfter[i], stepTo = stepBefore[i + 1], stepLo = up ? stepFrom : stepTo, stepHi = up ? stepTo : stepFrom;
            Vec2d StepAt(double t) => stepLo + (stepHi - stepLo) * ((t - lo) / (hi - lo));
            Vec2d FarUv(double t) => pc.At(t) + StepAt(t);
            for (int q = 0; q <= 24; q++)
            {
                double t = lo + (hi - lo) * q / 24;
                if (!Has(p, FarUv(t))) return null;
                // (Wide enough all the way: nine tenths of the width at least.)
                if (Vec3d.Dot(On(p, FarUv(t)) - On(p, pc.At(t)), Into(p, t)) < 0.9 * width) return null;
            }
            var breaks = p.E.Curve!.Breaks(lo, hi).Concat(pc.Breaks(lo, hi)).ToList();
            Vec3d FarRate(double t)
            {
                var uv = FarUv(t); s.Eval(uv.X, uv.Y, out _, out var su, out var sv);
                var d = pc.Deriv(t) + (stepHi - stepLo) / (hi - lo);
                return su * d.X + sv * d.Y;
            }
            var far = Followed.Spline(t => On(p, FarUv(t)), FarRate, null, lo, hi, breaks, 2e-10, Refused);
            // The long edges lifted: their rate by differences (only the foot has to be anywhere in particular).
            BSpline3 Lifted(Func<double, Vec2d> where, Vec3d leanFrom, Vec3d leanTo)
            {
                // (The lean of a flush end dies away evenly to the piece's other end; where no end is flush there is none.)
                bool leans = leanFrom.Length > 0 || leanTo.Length > 0;
                Vec3d P(double t)
                {
                    var uv = where(t);
                    if (!leans) return On(p, uv) + Out(p, uv) * thick;
                    double w = (t - p.From) / (p.To - p.From);
                    return On(p, uv) + (Out(p, uv) + leanFrom * (1 - w) + leanTo * w) * thick;
                }
                double h = 1e-6 * (hi - lo);
                Vec3d Rate(double t) => t - h < lo ? (P(t + h) * 4 - P(t + 2 * h) - P(t) * 3) / (2 * h) : t + h > hi ? (P(t) * 3 - P(t - h) * 4 + P(t - 2 * h)) / (2 * h) : (P(t + h) - P(t - h)) / (2 * h);
                return Followed.Spline(P, Rate, null, lo, hi, breaks, 1e-8, Refused);
            }
            int jLo = up ? i : i + 1, jHi = up ? i + 1 : i;
            Vertex NearOf(int j) => nearToFar[j] ? footLine[j].V0 : footLine[j].V1;
            Vertex FarOf(int j) => nearToFar[j] ? footLine[j].V1 : footLine[j].V0;
            Edge near = new(p.E.Curve, lo, hi, NearOf(jLo), NearOf(jHi)), farEdge = new(far, lo, hi, FarOf(jLo), FarOf(jHi));
            Edge nearUp = new(Lifted(t => pc.At(t), leanNear[i], leanNear[i + 1]), lo, hi, topLine[jLo].V0, topLine[jHi].V0), farUp = new(Lifted(FarUv, leanFar[i], leanFar[i + 1]), lo, hi, topLine[jLo].V1, topLine[jHi].V1);
            Curve2 LineOn(int j) => (j == i ? lineOnAfter[j] : lineOnBefore[j])!;
            // The foot, on the face's own surface; the slab's outside there is the face's inside.
            faces.Add(Face.Make(s, !p.F.Sense, new[] { new Loop(new[]
            {
                new Coedge(near, true, pc), new Coedge(footLine[jHi], nearToFar[jHi], LineOn(jHi)),
                new Coedge(farEdge, false, PlaneSplit.Pcurve(s, far, lo, hi, FarUv(0.5 * (lo + hi)))), new Coedge(footLine[jLo], !nearToFar[jLo], LineOn(jLo)),
            }) }));
            double tm = 0.5 * (lo + hi);
            faces.Add(Ruled(nearUp, true, farUp, true, topLine[jLo], topLine[jHi], -Out(p, pc.At(tm))));
            faces.Add(Ruled(near, true, nearUp, true, postNear[jLo], postNear[jHi], Into(p, tm)));
            faces.Add(Ruled(farEdge, true, farUp, true, postFar[jLo], postFar[jHi], -Into(p, tm)));
        }
        // The two ends: between the foot's end line and the same line lifted.
        {
            var first = pieces[0]; var last = pieces[^1];
            var onward = first.E.Curve!.Deriv(first.From) * (first.To > first.From ? 1 : -1);
            // (A flush end: a flat face in the end face's own plane, the slab's outside there the body's inside.)
            Face Flat((Face End, Edge Along) cap, int j) => Make.Planar((PlaneSurface)cap.End.Surface, !cap.End.Sense, new[] { new[] { (footLine[j], nearToFar[j]), (postFar[j], true), (topLine[j], false), (postNear[j], false) } });
            faces.Add(flushFirst is { } capFirst ? Flat(capFirst, 0) : Ruled(footLine[0], nearToFar[0], topLine[0], true, postNear[0], postFar[0], onward));
            var back = last.E.Curve!.Deriv(last.To) * (last.To > last.From ? -1 : 1);
            faces.Add(flushLast is { } capLast ? Flat(capLast, n) : Ruled(footLine[n], nearToFar[n], topLine[n], true, postNear[n], postFar[n], back));
        }
        var slab = new BrepShape(k, new[] { new Solid(faces) });
        return k.IsValid(slab, out _) ? slab : null;
    }

    private static bool Within(List<(Vec2d A, Vec2d B)> polygon, Surface s, Vec2d uv)
    {
        if (PlaneSplit.Inside(polygon, uv)) return true;
        // (On a face that closes on itself the place may be a turn or more away from where the outline is drawn.)
        double turnU = s.UPeriod, turnV = s.VPeriod;
        if (!(turnU > 0) && !(turnV > 0) || polygon.Count == 0) return false;
        int fromU = 0, toU = 0, fromV = 0, toV = 0;
        if (turnU > 0) { fromU = (int)Math.Floor((polygon.Min(x => x.A.X) - uv.X) / turnU) - 1; toU = (int)Math.Ceiling((polygon.Max(x => x.A.X) - uv.X) / turnU) + 1; }
        if (turnV > 0) { fromV = (int)Math.Floor((polygon.Min(x => x.A.Y) - uv.Y) / turnV) - 1; toV = (int)Math.Ceiling((polygon.Max(x => x.A.Y) - uv.Y) / turnV) + 1; }
        for (int i = fromU; i <= toU; i++)
            for (int j = fromV; j <= toV; j++)
                if ((i != 0 || j != 0) && PlaneSplit.Inside(polygon, new Vec2d(uv.X + i * turnU, uv.Y + j * turnV))) return true;
        return false;
    }

    private static BrepShape? Made(BrepKernel k, BrepShape body, IReadOnlyList<int> edges, double size, bool round)
    {
        var all = body.Edges();
        var picked = edges.Distinct().Where(i => i >= 0 && i < all.Count).Select(i => all[i]).Where(e => !e.IsDegenerate && e.Curve != null).ToList();
        if (picked.Count == 0) return No("no edge picked");
        // One run: the edges that carry on from the first picked, and every picked edge among them.
        var run = Rolling.RunOf(body, picked[0]);
        if (run.Count == 0 || picked.Any(p => !run.Any(x => ReferenceEquals(x, p)))) return No("the picked edges are not one run");
        var box = Bounds.Of(body);
        double extent = box.Diagonal, wide = 4 * extent;

        // The run's edges with their faces, all outside edges or all inside ones.
        var beside = new List<(Edge E, List<(Face F, Coedge C)> By)>();
        var runFaces = new HashSet<Face>(ReferenceEqualityComparer.Instance);
        bool? outside = null;
        foreach (var e in run)
        {
            var by = Rolling.Between(body, e);
            if (by.Count != 2 || ReferenceEquals(by[0].F, by[1].F)) return No("an edge of the run is not between two faces");
            bool convex = Blend.Corner(e, by).Convex;
            if (outside is { } was && was != convex) return No("the run has outside and inside edges");
            outside = convex;
            beside.Add((e, by));
            runFaces.Add(by[0].F); runFaces.Add(by[1].F);
        }
        // Where the run ends (a corner only one of its edges has): near there the face across the end is what the
        // ball's place is off the face for, and that is no narrowing.
        var corners = run.SelectMany(e => new[] { e.V0, e.V1 }).ToList();
        var ends = corners.Where(v => corners.Count(x => ReferenceEquals(x, v)) == 1).Select(v => v.P).ToList();

        // 1. Where the ball's place on a face is off the face, and what narrows the face there.
        var outlines = new Dictionary<Face, List<(Vec2d A, Vec2d B)>>(ReferenceEqualityComparer.Instance);
        List<(Vec2d A, Vec2d B)> Outline(Face f) => outlines.TryGetValue(f, out var have) ? have : outlines[f] = f.Loops.SelectMany(l => PlaneSplit.Polygon(l)).ToList();
        var narrowed = new List<(Face F, Face Part)>();
        // (For a face without a formula: the stretch of each edge along which it is narrowed, and how far the ball reaches there.)
        var stretches = new Dictionary<(Edge E, int Side), (double From, double To, double Reach)>();
        var lengths = new Dictionary<Edge, double>(ReferenceEqualityComparer.Instance);
        double farthest = 0;
        foreach (var (e, by) in beside)
        {
            double length = 0;
            { var last = e.Curve!.At(e.T0); for (int i = 1; i <= 16; i++) { var p = e.Curve.At(e.T0 + (e.T1 - e.T0) * i / 16); length += Vec3d.Distance(last, p); last = p; } }
            lengths[e] = length;
            int places = Math.Clamp((int)Math.Ceiling(length / (0.25 * size)), 8, 400);
            for (int i = 1; i < places; i++)
            {
                double t = e.T0 + (e.T1 - e.T0) * i / places;
                var here = e.Curve.At(t);
                var (_, into1, into2, _) = Blend.Corner(e, by, t);
                double wedge = Math.Acos(Math.Clamp(Vec3d.Dot(into1, into2), -1, 1));
                // How far from the edge the ball touches (a chamfer's side is its size from the edge, or as far as
                // a ball of that radius would touch, whichever is more: its two ways measure differently).
                double touches = size / Math.Tan(0.5 * wedge);
                double reach = Math.Min(1.1 * (round ? touches : Math.Max(size, touches)), 6 * size);
                farthest = Math.Max(farthest, reach);
                if (ends.Any(x => Vec3d.Distance(x, here) < 2 * reach)) continue;
                for (int side = 0; side < 2; side++)
                {
                    var (f, c) = by[side];
                    var uv = f.Surface.Inverse(here + (side == 0 ? into1 : into2) * reach, c.Pcurve.At(t));
                    if (Within(Outline(f), f.Surface, uv)) continue;
                    // Off the face. Over which of its edges: the nearest one to the place.
                    var place = f.Surface.At(uv.X, uv.Y);
                    Edge? over = null; double least = double.MaxValue, where = 0;
                    foreach (var x in f.Loops.SelectMany(l => l.Coedges).Select(x => x.Edge).Distinct())
                    {
                        if (x.IsDegenerate || x.Curve == null || run.Any(r => ReferenceEquals(r, x))) continue;
                        double tx = Math.Clamp(x.Curve.ParamOf(place, 0.5 * (x.T0 + x.T1)), x.T0, x.T1);
                        foreach (double trial in new[] { tx, x.T0, x.T1, 0.5 * (x.T0 + x.T1) })
                        {
                            double d = Vec3d.Distance(x.Curve.At(trial), place);
                            if (d < least) { least = d; over = x; where = trial; }
                        }
                    }
                    if (over == null) return No("no edge of the face found for the ball's place to have gone over");
                    var two = Rolling.Between(body, over);
                    if (two.Count != 2) return No("the edge gone over is not between two faces");
                    var part = ReferenceEquals(two[0].F, f) ? two[1].F : two[0].F;
                    // (Onto the run's next face, or the same surface going on as another face: not narrowed.)
                    if (ReferenceEquals(part, f) || runFaces.Contains(part) || ReferenceEquals(part.Surface, f.Surface)) continue;
                    // The part stands on the face: the edge between them is an inside one. (A face that ends there
                    // at an outside edge was cut, and would have to be filled in: not done.)
                    if (Blend.Corner(over, two, where).Convex) return No($"a face ({f.Surface.GetType().Name}) is narrowed by a cut ({part.Surface.GetType().Name}), not by a part joined on");
                    if (!narrowed.Any(x => ReferenceEquals(x.F, f) && ReferenceEquals(x.Part, part))) narrowed.Add((f, part));
                    stretches[(e, side)] = stretches.TryGetValue((e, side), out var had) ? (Math.Min(had.From, t), Math.Max(had.To, t), Math.Max(had.Reach, reach)) : (t, t, reach);
                }
            }
        }
        // The run's own ends. Within two reaches of an end the ball's place is not looked for (above): off the face
        // there, it is off it over the end face as a rule. But one thing can be told at the end itself, from the
        // body alone: the face's edge on the end face is shorter than the ball reaches, and what cuts it short
        // is a part standing on the face (the next edge round the face, at that edge's far corner, is an inside
        // one with a face that is neither the end face nor the run's). Then the face is narrowed at the run's
        // own end. Taken up only where the slab can cure it: a face without a formula beside an outside edge,
        // that meets a flat end face at an inside edge (the end face goes on behind the other face of the run,
        // so the round's own cross-section is not on it: only its edge with this face has to be long enough).
        var endCuts = new List<(Edge E, int Side, double T, Face End, Edge Along)>();
        if (outside == true)
        {
            var endCorners = corners.Where(v => corners.Count(x => ReferenceEquals(x, v)) == 1).ToList();
            foreach (var corner in endCorners)
            {
                var (e, by) = beside.First(x => ReferenceEquals(x.E.V0, corner) || ReferenceEquals(x.E.V1, corner));
                bool atStart = ReferenceEquals(e.V0, corner);
                double tEnd = atStart ? e.T0 : e.T1, inward = (atStart ? 1 : -1) * (e.T1 - e.T0);
                for (int side = 0; side < 2; side++)
                {
                    var (f, _) = by[side];
                    if (f.Surface is PlaneSurface or CylinderSurface or SphereSurface or TorusSurface or ConeSurface) continue;
                    Edge? Next(Vertex at, Edge from)
                    {
                        var others = f.Loops.SelectMany(l => l.Coedges).Select(x => x.Edge).Distinct()
                            .Where(x => !x.IsDegenerate && x.Curve != null && !ReferenceEquals(x, from) && (ReferenceEquals(x.V0, at) || ReferenceEquals(x.V1, at))).ToList();
                        return others.Count == 1 ? others[0] : null;
                    }
                    if (Next(corner, e) is not { } along) continue;
                    var two = Rolling.Between(body, along);
                    if (two.Count != 2) continue;
                    var endFace = ReferenceEquals(two[0].F, f) ? two[1].F : two[0].F;
                    if (ReferenceEquals(endFace, f) || runFaces.Contains(endFace) || endFace.Surface is not PlaneSurface) continue;
                    bool Inside(Edge x, List<(Face F, Coedge C)> between, double t) { try { return !Blend.Corner(x, between, t).Convex; } catch (KernelException) { return false; } }
                    if (!Inside(along, two, 0.5 * (along.T0 + along.T1))) continue;
                    double has = 0;
                    { var last = along.Curve!.At(along.T0); for (int i = 1; i <= 16; i++) { var q = along.Curve.At(along.T0 + (along.T1 - along.T0) * i / 16); has += Vec3d.Distance(last, q); last = q; } }
                    var (_, into1, into2, _) = Blend.Corner(e, by, tEnd + 1e-3 * inward);
                    double wedge = Math.Acos(Math.Clamp(Vec3d.Dot(into1, into2), -1, 1)), touches = size / Math.Tan(0.5 * wedge);
                    double reach = Math.Min(1.1 * (round ? touches : Math.Max(size, touches)), 6 * size);
                    if (!(has < reach)) continue;
                    var far = ReferenceEquals(along.V0, corner) ? along.V1 : along.V0;
                    if (Next(far, along) is not { } onward) continue;
                    var twoOnward = Rolling.Between(body, onward);
                    if (twoOnward.Count != 2) continue;
                    var part = ReferenceEquals(twoOnward[0].F, f) ? twoOnward[1].F : twoOnward[0].F;
                    if (ReferenceEquals(part, f) || ReferenceEquals(part, endFace) || runFaces.Contains(part) || ReferenceEquals(part.Surface, f.Surface)) continue;
                    if (!Inside(onward, twoOnward, ReferenceEquals(onward.V0, far) ? onward.T0 + 1e-3 * (onward.T1 - onward.T0) : onward.T1 - 1e-3 * (onward.T1 - onward.T0))) continue;
                    if (!narrowed.Any(x => ReferenceEquals(x.F, f) && ReferenceEquals(x.Part, part))) narrowed.Add((f, part));
                    // The stretch: from the end itself to two reaches along (where the looking above takes over).
                    double tTwo = Math.Clamp(tEnd + inward * Math.Min(1, 2 * reach / lengths[e]), e.T0, e.T1);
                    double from = Math.Min(tEnd, tTwo), to = Math.Max(tEnd, tTwo);
                    stretches[(e, side)] = stretches.TryGetValue((e, side), out var had) ? (Math.Min(had.From, from), Math.Max(had.To, to), Math.Max(had.Reach, reach)) : (from, to, reach);
                    farthest = Math.Max(farthest, reach);
                    endCuts.Add((e, side, tEnd, endFace, along));
                }
            }
        }
        StageClock.Mark("looking for the narrowing");
        Tell(() => $"run of {run.Count} edges, {(outside == true ? "outside" : "inside")}; ends {string.Join(" ", ends.Select(x => $"({x.X:F3},{x.Y:F3},{x.Z:F3})"))}; reach up to {farthest:F3}; narrowed: {string.Join("; ", narrowed.Select(x => x.F.Surface.GetType().Name + " by " + x.Part.Surface.GetType().Name))}; stretches: {string.Join("; ", stretches.Select(x => $"edge {all.IndexOf(x.Key.E)} side {x.Key.Side} ({beside.First(y => ReferenceEquals(y.E, x.Key.E)).By[x.Key.Side].F.Surface.GetType().Name}) t {(x.Value.From - x.Key.E.T0) / (x.Key.E.T1 - x.Key.E.T0):F3}..{(x.Value.To - x.Key.E.T0) / (x.Key.E.T1 - x.Key.E.T0):F3} reach {x.Value.Reach:F3} of length {lengths[x.Key.E]:F3}"))}");
        if (narrowed.Count == 0) return No("no face beside the run is narrowed by a part joined on, away from the run's ends");

        // 2. The eased body: each part, where it stands on the narrowed face's surface, taken off.
        var parts = new List<(Surface On, Shape Solid)>();
        var tools = new List<Shape>();
        // For the faces without a formula: one slab along each stretch of the run where one is narrowed, on its
        // side of the run, three reaches further either way (over whatever faces of that side lie there), but
        // stopping half a reach short of the run's own ends: there the face across the end is left as it is (the
        // rolled round finds its own way out through it).
        bool slabsMade = false;
        List<Shape>? Slabs()
        {
            // The run in order: each edge with the way the run goes along it, and where it starts along the run.
            int count = beside.Count;
            var forward = new bool[count]; var starts = new double[count + 1];
            for (int i = 0; i < count; i++)
            {
                var e = beside[i].E;
                if (count == 1) forward[i] = true;
                else if (i + 1 < count)
                {
                    var next = beside[i + 1].E;
                    bool endJoins = ReferenceEquals(e.V1, next.V0) || ReferenceEquals(e.V1, next.V1), startJoins = ReferenceEquals(e.V0, next.V0) || ReferenceEquals(e.V0, next.V1);
                    if (endJoins == startJoins) { Why = "the run's edges are not in one line, each joined to the next"; return null; }
                    forward[i] = endJoins;
                }
                else
                {
                    var last = beside[i - 1].E;
                    bool startJoins = ReferenceEquals(e.V0, last.V0) || ReferenceEquals(e.V0, last.V1), endJoins = ReferenceEquals(e.V1, last.V0) || ReferenceEquals(e.V1, last.V1);
                    if (endJoins == startJoins) { Why = "the run's edges are not in one line, each joined to the next"; return null; }
                    forward[i] = startJoins;
                }
                starts[i + 1] = starts[i] + lengths[e];
            }
            double whole = starts[count];
            double AlongRun(int i, double t) { var e = beside[i].E; double part = (t - e.T0) / (e.T1 - e.T0); return starts[i] + (forward[i] ? part : 1 - part) * lengths[e]; }
            double ParamAt(int i, double along) { var e = beside[i].E; double part = Math.Clamp((along - starts[i]) / lengths[e], 0, 1); return forward[i] ? e.T0 + part * (e.T1 - e.T0) : e.T1 - part * (e.T1 - e.T0); }
            // The same side of the run from edge to edge: the face that goes into the body the same way at the corner.
            var lane = new int[count];
            for (int i = 1; i < count; i++)
            {
                Edge was = beside[i - 1].E, now = beside[i].E;
                double tWas = forward[i - 1] ? was.T1 : was.T0, tNow = forward[i] ? now.T0 : now.T1;
                var (_, was1, was2, _) = Blend.Corner(was, beside[i - 1].By, tWas - (forward[i - 1] ? 1 : -1) * 1e-3 * (was.T1 - was.T0));
                var (_, now1, _, _) = Blend.Corner(now, beside[i].By, tNow + (forward[i] ? 1 : -1) * 1e-3 * (now.T1 - now.T0));
                var kept = lane[i - 1] == 0 ? was1 : was2;
                lane[i] = Vec3d.Dot(now1, kept) > Vec3d.Dot(now1, lane[i - 1] == 0 ? was2 : was1) ? 0 : 1;
            }
            var made = new List<Shape>();
            foreach (int which in new[] { 0, 1 })
            {
                // Where along the run this side is narrowed on a face without a formula.
                var spans = new List<(double From, double To, double Reach)>();
                // (Where the face is narrowed at the run's own end: the slab goes to that end, flush with the end face.)
                (Face End, Edge Along)? flushFirst = null, flushLast = null;
                for (int i = 0; i < count; i++)
                {
                    int side = which == 0 ? lane[i] : 1 - lane[i];
                    if (!stretches.TryGetValue((beside[i].E, side), out var stretch)) continue;
                    var face = beside[i].By[side].F;
                    if (face.Surface is PlaneSurface or SphereSurface or TorusSurface || face.Surface is CylinderSurface c && c.TryRound(out _, out _)) continue;
                    double a = AlongRun(i, stretch.From), b = AlongRun(i, stretch.To), more = 3 * stretch.Reach, stop = 0.5 * stretch.Reach;
                    double from = Math.Max(stop, Math.Min(a, b) - more), to = Math.Min(whole - stop, Math.Max(a, b) + more);
                    foreach (var cut in endCuts)
                    {
                        if (!ReferenceEquals(cut.E, beside[i].E) || cut.Side != side) continue;
                        double at = AlongRun(i, cut.T);
                        if (at <= 1e-9 * (1 + whole)) { from = 0; flushFirst = (cut.End, cut.Along); }
                        else if (at >= whole - 1e-9 * (1 + whole)) { to = whole; flushLast = (cut.End, cut.Along); }
                    }
                    spans.Add((from, to, stretch.Reach));
                }
                spans.Sort((x, y) => x.From.CompareTo(y.From));
                for (int i = 0; i + 1 < spans.Count;)
                {
                    if (spans[i + 1].From <= spans[i].To) { spans[i] = (spans[i].From, Math.Max(spans[i].To, spans[i + 1].To), Math.Max(spans[i].Reach, spans[i + 1].Reach)); spans.RemoveAt(i + 1); }
                    else i++;
                }
                foreach (var span in spans)
                {
                    if (!(span.To > span.From)) continue;
                    var pieces = new List<Piece>();
                    for (int i = 0; i < count; i++)
                    {
                        double a = Math.Max(span.From, starts[i]), b = Math.Min(span.To, starts[i + 1]);
                        if (!(b - a > 1e-6 * (1 + whole))) continue;
                        int side = which == 0 ? lane[i] : 1 - lane[i];
                        var (face, coedge) = beside[i].By[side];
                        pieces.Add(new Piece(face, beside[i].E, coedge, ParamAt(i, a), ParamAt(i, b)));
                    }
                    var first = span.From == 0 ? flushFirst : null; var last = span.To == whole ? flushLast : null;
                    Tell(() => $"slab on side {which} along {span.From:F3}..{span.To:F3} of {whole:F3}, {pieces.Count} faces, wide {1.1 * span.Reach:F3}{(first != null ? ", flush with the end face at the run's start" : "")}{(last != null ? ", flush with the end face at the run's end" : "")}");
                    if (Slab(k, pieces, 1.1 * span.Reach, 0.25 * size, first, last) is not { } slab) { Why = $"no slab could be made along the run from {span.From:F3} to {span.To:F3} of {whole:F3} ({pieces.Count} faces)"; return null; }
                    made.Add(slab);
                }
            }
            return made;
        }
        // A part's solid: all of it where it has an end of its own (a ball, a ring, a cone as long as its face); as
        // far as its faces go and a little further where it has none (a flat face, a post's side), or where the
        // body is what lies outside it.
        Shape Limited((Shape Solid, bool BodyInside) standing, IEnumerable<Face> its)
        {
            var first = its.First();
            if (standing.BodyInside && first.Surface is not (PlaneSurface or CylinderSurface)) return standing.Solid;
            var around = Box3d.Empty;
            foreach (var x in its) around.Add(Bounds.Of(x));
            around = around.Inflated(3 * farthest);
            var limit = k.Box(new Frame3d(around.Min, Vec3d.UnitX, Vec3d.UnitY), around.Size.X, around.Size.Y, around.Size.Z);
            return k.Boolean(standing.BodyInside ? BooleanOp.Intersect : BooleanOp.Subtract, limit, new[] { standing.Solid });
        }
        // Faces of a part that meet one another at an OUTSIDE edge bound the one part together: it lies behind them
        // all, and its solid is what lies behind every one of them (a block joined on shows a top and an end: the
        // block is what is under the top AND before the end, not either). A part with one surface, or whose faces
        // do not meet so, is told by that surface alone, as before.
        var units = new List<(Surface S, List<Face> Faces)>();
        foreach (var (_, face) in narrowed)
        {
            int at = units.FindIndex(x => ReferenceEquals(x.S, face.Surface));
            if (at < 0) { units.Add((face.Surface, new List<Face>())); at = units.Count - 1; }
            if (!units[at].Faces.Any(x => ReferenceEquals(x, face))) units[at].Faces.Add(face);
        }
        var rootOf = Enumerable.Range(0, units.Count).ToArray();
        int Root(int i) { while (rootOf[i] != i) i = rootOf[i]; return i; }
        for (int a = 0; a < units.Count; a++)
            for (int b = a + 1; b < units.Count; b++)
            {
                if (Root(a) == Root(b)) continue;
                bool together = false;
                foreach (var x in units[a].Faces.SelectMany(face => face.Loops.SelectMany(l => l.Coedges)).Select(c => c.Edge).Distinct())
                {
                    if (x.IsDegenerate || x.Curve == null) continue;
                    var two = Rolling.Between(body, x);
                    if (two.Count != 2 || !two.Any(t => units[b].Faces.Any(y => ReferenceEquals(y, t.F)))) continue;
                    try { if (Blend.Corner(x, two, 0.5 * (x.T0 + x.T1)).Convex) { together = true; break; } } catch (KernelException) { }
                }
                if (together) rootOf[Root(b)] = Root(a);
            }
        var everyFace = body.Solids.SelectMany(x => x.Faces).ToList();
        List<Face> Shown(Surface x) => everyFace.Where(y => ReferenceEquals(y.Surface, x)).ToList();
        var solidOf = new Dictionary<int, Shape>();
        var toolsOf = new HashSet<(Surface On, int Part)>();
        int UnitOf(Surface x) => units.FindIndex(u => ReferenceEquals(u.S, x));
        bool Alone(Surface x) { int root = Root(UnitOf(x)); return Enumerable.Range(0, units.Count).Count(i => Root(i) == root) == 1; }
        // (What lies behind every face of a part of more than one surface; null, and Why said, where one has no formula.)
        Shape? Together(Surface x)
        {
            int root = Root(UnitOf(x));
            if (solidOf.TryGetValue(root, out var have)) return have;
            var members = Enumerable.Range(0, units.Count).Where(i => Root(i) == root).ToList();
            var around = Box3d.Empty;
            foreach (int i in members) foreach (var face in units[i].Faces) around.Add(Bounds.Of(face));
            around = around.Inflated(3 * farthest);
            Shape? solid = null;
            foreach (int i in members)
            {
                if (Formula(k, units[i].Faces[0], wide, Shown(units[i].S)) is not { } standing) { Why = $"no formula for the solid of the part joined on ({units[i].S.GetType().Name})"; return null; }
                if (standing.BodyInside && units[i].S is not (PlaneSurface or CylinderSurface)) solid = solid == null ? standing.Solid : k.Boolean(BooleanOp.Intersect, solid, new[] { standing.Solid });
                else solid = k.Boolean(standing.BodyInside ? BooleanOp.Intersect : BooleanOp.Subtract, solid ?? k.Box(new Frame3d(around.Min, Vec3d.UnitX, Vec3d.UnitY), around.Size.X, around.Size.Y, around.Size.Z), new[] { standing.Solid });
            }
            return solidOf[root] = solid!;
        }
        foreach (var group in narrowed.GroupBy(x => (x.F.Surface, x.Part.Surface)))
        {
            var (f, part) = group.First();
            if (Formula(k, part, wide, Shown(part.Surface)) is not { } standing) return No($"no formula for the solid of the part joined on ({part.Surface.GetType().Name})");
            bool alone = Alone(part.Surface);
            Shape? joint = null;
            if (!alone)
            {
                try { joint = Together(part.Surface); }
                catch (KernelException said) { return No($"what lies behind all the faces of the part joined on: {said.Message}"); }
                if (joint == null) return No(Why ?? "no solid for the part joined on");
            }
            if (Formula(k, f, wide) is not { } floor)
            {
                // A face without a formula (a fitted one): uncovered by a thin slab made on its own surface, along
                // each stretch where it is narrowed and three reaches further either way. Only beside an outside
                // edge: there the ball is inside the body, so nothing above the face is in its way and the slab
                // may be thin; and a slab on the one face cannot cut into the body behind the other. (Beside an
                // inside edge the ball is in the air above the faces, the slab would have to be as high as the
                // round, and where the faces meet at less than a right angle it would cut into the other face.)
                if (outside != true) return No($"a face without a formula ({f.Surface.GetType().Name}) is narrowed beside an inside edge");
                if (!slabsMade)
                {
                    slabsMade = true;
                    if (Slabs() is not { } slabs) return No(Why ?? $"no slab could be made on the narrowed face ({f.Surface.GetType().Name})");
                    tools.AddRange(slabs);
                }
                if (!alone) { if (toolsOf.Add((part.Surface, -1 - Root(UnitOf(part.Surface)))) && !parts.Any(x => ReferenceEquals(x.Solid, joint))) parts.Add((part.Surface, joint!)); }
                else if (!parts.Any(x => ReferenceEquals(x.On, part.Surface))) parts.Add((part.Surface, Limited(standing, group.Select(x => x.Part))));
                continue;
            }
            // (A part of more than one surface is taken off a face's surface once, whichever of its faces narrow it.)
            if (!alone && !toolsOf.Add((f.Surface, Root(UnitOf(part.Surface))))) continue;
            var solid = alone ? Limited(standing, group.Select(x => x.Part)) : joint!;
            if (alone || !parts.Any(x => ReferenceEquals(x.Solid, solid))) parts.Add((part.Surface, solid));
            // What of it lies on the air side of the face's surface.
            Shape tool;
            try { tool = k.Boolean(floor.BodyInside ? BooleanOp.Subtract : BooleanOp.Intersect, solid, new[] { floor.Solid }); }
            catch (KernelException said) { return No($"what of the part ({part.Surface.GetType().Name}) stands on the face ({f.Surface.GetType().Name}): {said.Message}"); }
            // In pieces, divided where the face's own faces are divided round a closed surface. (Should the tool
            // not come apart there, the part is divided first and each piece of it taken down to the face's
            // surface; failing that too the tool is used whole, and the floor uncovered merges or does not.)
            var pieces = new List<Shape> { tool };
            if (f.Surface is CylinderSurface or SphereSurface or TorusSurface or ConeSurface && f.Surface.UPeriod > 0)
            {
                var (o, a, b, c) = f.Surface switch
                {
                    CylinderSurface s => (s.O, s.A, s.B, s.C), SphereSurface s => (s.O, s.A, s.B, s.C), TorusSurface s => (s.O, s.A, s.B, s.C), ConeSurface s => (s.O, s.A, s.B, s.C), _ => default,
                };
                var axis = c.Normalized();
                var angles = new List<double>();
                foreach (var x in group.Select(x => x.F).Distinct())
                {
                    var outline = Outline(x);
                    foreach (double u in new[] { outline.Min(p => p.A.X), outline.Max(p => p.A.X) })
                    {
                        double turned = u - Math.PI * Math.Floor(u / Math.PI);
                        if (!angles.Any(v => Math.Abs(v - turned) < 1e-6 || Math.Abs(Math.Abs(v - turned) - Math.PI) < 1e-6)) angles.Add(turned);
                    }
                }
                List<Shape> Divided(Shape whole)
                {
                    var now = new List<Shape> { whole };
                    foreach (double u in angles)
                    {
                        var along = (a * Math.Cos(u) + b * Math.Sin(u)).Normalized();
                        double far = 4 * (extent + Vec3d.Distance(o, box.Center));
                        var half = k.Box(new Frame3d(o - axis * far - along * far, axis, along), 2 * far, 2 * far, far);
                        var next = new List<Shape>();
                        foreach (var piece in now)
                            foreach (var op in new[] { BooleanOp.Intersect, BooleanOp.Subtract })
                            {
                                try { var cut = k.Boolean(op, piece, new[] { half }); if (((BrepShape)cut).Solids.Count > 0) next.Add(cut); }
                                catch (KernelException nothing) when (BrepKernel.CameToNothing(nothing)) { }
                            }
                        now = next;
                    }
                    return now;
                }
                try { pieces = Divided(tool); }
                catch (KernelException)
                {
                    try
                    {
                        var down = new List<Shape>();
                        foreach (var piece in Divided(solid))
                        {
                            try { var cut = k.Boolean(floor.BodyInside ? BooleanOp.Subtract : BooleanOp.Intersect, piece, new[] { floor.Solid }); if (((BrepShape)cut).Solids.Count > 0) down.Add(cut); }
                            catch (KernelException nothing) when (BrepKernel.CameToNothing(nothing)) { }
                        }
                        pieces = down;
                    }
                    catch (KernelException) { pieces = new List<Shape> { tool }; }
                }
            }
            tools.AddRange(pieces);
        }
        StageClock.Mark("the tools (parts, slabs, dividing)");
        Shape eased = body;
        foreach (var tool in tools)
        {
            try { eased = k.Boolean(BooleanOp.Subtract, eased, new[] { tool }); }
            catch (KernelException said) { return No($"the part could not be taken off the face (tool {tools.IndexOf(tool) + 1} of {tools.Count}, {k.MassProperties(tool).Volume:G6} mm³): {said.Message}"); }
        }
        var easedBody = (BrepShape)eased;
        StageClock.Mark("the eased body (tools taken off)");
        if (easedBody.Solids.Count != 1) return No("the eased body is not one solid");

        // 3. The same edges there (those that pass through the middle of a picked edge), rounded.
        var there = easedBody.Edges();
        var numbers = new List<int>();
        foreach (var e in picked)
        {
            var middle = e.Curve!.At(0.5 * (e.T0 + e.T1));
            int found = -1;
            for (int i = 0; i < there.Count && found < 0; i++)
            {
                var x = there[i];
                if (x.IsDegenerate || x.Curve == null || !Bounds.Of(x).Contains(middle, 1e-6 * (1 + extent))) continue;
                double t = Math.Clamp(x.Curve.ParamOf(middle, 0.5 * (x.T0 + x.T1)), x.T0, x.T1);
                if (Vec3d.Distance(x.Curve.At(t), middle) <= 1e-6 * (1 + extent)) found = i;
            }
            if (found < 0) return No("a picked edge is not an edge of the eased body");
            if (!numbers.Contains(found)) numbers.Add(found);
        }
        StageClock.Mark("finding the edges again");
        // Only the picked run: what is rounded on the eased body is the whole run those edges are part of there,
        // and where a part stood across the run that run may now go on beyond it. An edge of the body that lies
        // along it and is not of the picked run is an edge that was not picked.
        {
            var rounded = new List<Edge>();
            foreach (int i in numbers)
                foreach (var x in Rolling.RunOf(easedBody, there[i]))
                    if (!rounded.Any(y => ReferenceEquals(y, x))) rounded.Add(x);
            foreach (var b in all)
            {
                if (b.IsDegenerate || b.Curve == null || run.Any(x => ReferenceEquals(x, b))) continue;
                foreach (double share in new[] { 0.1, 0.3, 0.5, 0.7, 0.9 })
                {
                    var at = b.Curve.At(b.T0 + share * (b.T1 - b.T0));
                    foreach (var x in rounded)
                    {
                        if (!Bounds.Of(x).Contains(at, 1e-6 * (1 + extent))) continue;
                        double t = Math.Clamp(x.Curve!.ParamOf(at, 0.5 * (x.T0 + x.T1)), x.T0, x.T1);
                        if (Vec3d.Distance(x.Curve.At(t), at) <= 1e-6 * (1 + extent)) return No("on the eased body the run goes on along an edge of the body that was not picked");
                    }
                }
            }
        }
        StageClock.Mark("only the picked run");
        Shape rolled;
        try { rolled = round ? k.Fillet(eased, numbers, size) : k.Chamfer(eased, numbers, size); }
        catch (KernelException said) { StageClock.Mark("the eased body's round"); return No("on the eased body: " + said.Message); }
        StageClock.Mark("the eased body's round");

        // 4. The body: the eased body's round with the parts put back (PutBack), or, should a step of that not be
        // made, by the strip (ByTheStrip): the same body either way.
        double before = k.MassProperties(body).Volume, fine = 2e-6;
        string? putBackSaid = null;
        BrepShape? made = null;
        try { made = PutBack(); }
        catch (KernelException said) { putBackSaid = said.Message; }
        StageClock.Mark("the parts put back");
        if (made == null)
        {
            string? first = putBackSaid ?? Why;
            made = ByTheStrip();
            if (made == null) return No((Why ?? "by the strip: not made") + (first != null ? " (and with the parts put back: " + first + ")" : ""));
        }
        Why = null;

        // The parts put back. What was taken off to ease the body lay in the parts' solids (the tools are cut from
        // them; a slab lies under the part it uncovers the face from), so the body is the eased body with what of
        // the body lies in those solids, and what the rule asks for (the body with the strip joined on; or the
        // body less the strip but for what of the strip lies in the parts) is the eased body's round with the same
        // put back: the strip is never made. Held to the body all the same: what is made must differ from the body
        // by what the round added to or took from the eased body outside the parts, each of the four volumes
        // measured by itself, to two millionths. (That fails where easing took something that was not in the
        // parts, or the join came out wrong.)
        BrepShape? PutBack()
        {
            if (parts.Count == 0) { Why = "no part to put back"; return null; }
            Shape solids = parts[0].Solid;
            if (parts.Count > 1) solids = k.Boolean(BooleanOp.Union, solids, parts.Skip(1).Select(x => x.Solid).ToList());
            var back = (BrepShape)k.Boolean(BooleanOp.Intersect, body, new[] { solids });
            if (back.Solids.Count == 0) { Why = "nothing of the body lies in the parts"; return null; }
            StageClock.Mark("put back: what of the body lies in the parts");
            var with = (BrepShape)k.Boolean(BooleanOp.Union, rolled, new[] { (Shape)back });
            StageClock.Mark("put back: joined");
            if (with.Solids.Count != 1) { Why = "the round with the parts put back is not one solid"; return null; }
            double In(Shape whole)
            {
                try { return k.MassProperties(k.Boolean(BooleanOp.Intersect, whole, new[] { (Shape)back })).Volume; }
                catch (KernelException nothing) when (BrepKernel.CameToNothing(nothing)) { return 0; }
            }
            double changed = (k.MassProperties(rolled).Volume - In(rolled)) - (k.MassProperties(eased).Volume - In(eased));
            StageClock.Mark("put back: measured against the body");
            double differs = k.MassProperties(with).Volume - before;
            if (outside == true ? !(changed < 0) : !(changed > 0)) { Why = "the round of the eased body changed nothing outside the parts"; return null; }
            if (Math.Abs(differs - changed) > fine) { Why = $"with the parts put back the body differs by {differs:R}, the round outside the parts by {changed:R}"; return null; }
            if (!k.IsValid(with, out _)) { Why = "the round with the parts put back is not a sound solid"; return null; }
            return with;
        }

        // By the strip: what the round adds to or takes from the eased body, as a body of its own, joined onto
        // the body as it is (an inside edge), or taken from it but for what lies in the parts (an outside edge).
        BrepShape? ByTheStrip()
        {
        BrepShape strip;
        try { strip = (BrepShape)(outside == true ? k.Boolean(BooleanOp.Subtract, eased, new[] { rolled }) : k.Boolean(BooleanOp.Subtract, rolled, new[] { eased })); }
        catch (KernelException said) { return No("the strip (the eased body and its round, one less the other): " + said.Message); }
        StageClock.Mark("the strip (a difference)");
        if (strip.Solids.Count != 1) return No($"the strip is {strip.Solids.Count} solids");
        BrepShape made;
        if (outside == true)
        {
            Shape tool = strip;
            try { foreach (var (_, solid) in parts) tool = k.Boolean(BooleanOp.Subtract, tool, new[] { solid }); }
            catch (KernelException said) { return No("the strip less the parts: " + said.Message); }
            StageClock.Mark("the strip less the parts");
            if (((BrepShape)tool).Solids.Count != 1) return No("the strip less the parts is not one solid");
            try { made = (BrepShape)k.Boolean(BooleanOp.Subtract, body, new[] { tool }); }
            catch (KernelException said) { return No("the body less the strip: " + said.Message); }
            StageClock.Mark("the body with or less the strip");
            if (Math.Abs(before - k.MassProperties(made).Volume - k.MassProperties(tool).Volume) > fine) return No("the body less the strip did not lose what the strip is");
        }
        else
        {
            try { made = (BrepShape)k.Boolean(BooleanOp.Union, body, new[] { (Shape)strip }); }
            catch (KernelException said) { return No("the body with the strip: " + said.Message); }
            StageClock.Mark("the body with or less the strip");
            // (What the strip adds: all of it that is not in the body already.)
            var shows = k.Boolean(BooleanOp.Subtract, strip, new[] { (Shape)body });
            StageClock.Mark("what the strip adds (for the check)");
            if (((BrepShape)shows).Solids.Count != 1) return No("what the strip adds is not one solid");
            if (Math.Abs(k.MassProperties(made).Volume - before - k.MassProperties(shows).Volume) > fine) return No("the body with the strip did not gain what the strip adds");
        }
        StageClock.Mark("measuring");
        bool sound = made.Solids.Count == 1 && k.IsValid(made, out _);
        StageClock.Mark("the last check");
        if (!sound) return No("what came out is not one sound solid");
        return made;
        }
        return made;
    }
}
