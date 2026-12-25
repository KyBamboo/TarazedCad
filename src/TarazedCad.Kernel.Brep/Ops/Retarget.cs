// Moving faces: offset, shell and draft (stage 3).
//
// All three change the surfaces some faces lie on and leave the body's make-up alone: the same faces, joined along
// the same edges at the same corners. A face moved outward lies on a plane further out, or on a cylinder that is
// wider; a drafted flat face lies on a tilted plane, a drafted cylinder on a cone. So the work is the same for all of
// them: give the chosen faces their new surfaces, then find every corner and every edge again where the surfaces now
// meet.
//
// * A corner is where the faces round it meet. It is found from where it was, by stepping onto all their (new)
//   surfaces at once, each step the shortest that would do it if the surfaces were flat (so a corner on only two
//   surfaces, like the end of a cylinder's seam on its rim, moves no further than it must and stays where it was
//   round the cylinder). If no point lies on all of them any more, the body's make-up has changed (a step has
//   appeared, a face has gone), and that is not done here.
// * A straight edge is the line through its two corners; it is checked to lie on its faces (it no longer does
//   where, say, a cylinder has become a cone at a slant to the edge).
// * A round edge is the circle through three of its points, each moved onto its faces the same way; checked too.
// * The trace of each edge in each face's (u, v) plane is made anew, as when the faces were first built.
// * Any other edge (and a straight or round one that is no longer straight or a circle: the upright side of a
//   post with a flat on it, when the flat is tilted) is found again as the line in which its two faces now meet,
//   between its corners. Where one of the two is flat that line has a formula (an ellipse, a parabola or
//   hyperbola on a cone: Sections.cs). Otherwise points of the old edge are each stepped onto both faces, and the
//   edge is the line, circle or ellipse through them if there is one, else a smooth spline through them with more
//   points added until it stays on both faces.
// * What no moved face touches stays as it is: the same corners, edges and faces. An edge between two faces that
//   stay, one of whose ends has moved along it (the line in which two rounds meet, when the wall below them is
//   tilted), keeps its curve and gets its new stretch of it.
// * A corner cannot be stepped to where a moved face only touched its neighbour before (a wall that ran smoothly
//   into a round, and now cuts into it: at the old corner the two have the same direction, and "the shortest step
//   onto both" says nothing about which way along them to go). Such a corner is looked for along an edge that
//   ends in it and has not changed, the nearest place where that edge now passes through the moved face: first
//   within the edge (the face has cut it short), then beyond its end. So is a corner that stepping would take off
//   such an edge (the end of a round hole's seam in a face that is tilted: it has to stay on the seam).
//
// The result must pass the kernel's validity check, which catches a face turned inside out (an offset wider than the
// face); each face's outlines must still lie clear of each other; and no two faces that share no corner may pass
// through each other, which is looked for on the display mesh (see PassThrough for what that can miss).
// What is not covered (a make-up that changes: a face or an edge that goes, a wall that has left the round it ran
// into; two curved faces that only touch along their edge after the move) is refused, and the combined kernel then
// hands the body to OpenCascade.
//
// One change of make-up is done, as a step of its own before the faces are moved: rounds that the move would shrink
// to nothing (a shell with a wall thicker than the radius of a round on the body's edge) are taken out, and the
// faces either side of each carried on to meet where the edge was before it was rounded. Run does it when it is
// given faces that go (see there); the body it gives back is then moved like any other.

using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

internal static class Retarget
{
    private static KernelException NotYet(string what) => new($"The Tarazed kernel cannot move these faces yet: {what}.");

    /// <summary>
    /// A face's surface moved along its own normal (the natural one, ∂u × ∂v) by a distance, with the same (u, v) for
    /// the point that moved straight out from each of its points. A plane, and a round cylinder, cone, ball or ring,
    /// is again one of its own kind. Any other surface (a spline side, a lofted or turned wall, a squashed cylinder
    /// or ball) has no kind of its own to become: it is kept as what it is, the surface and the distance
    /// (<see cref="OffsetSurface"/>), provided it does not bend more tightly than the distance anywhere on the face.
    /// </summary>
    public static Surface Grown(Face face, double along)
    {
        var s = face.Surface;
        if (along == 0) return s;
        if (Kindred(s, along) is { } same) return same;
        if (s is PlaneSurface || (s is CylinderSurface c && c.TryRound(out _, out _)) || (s is SphereSurface b && b.TryRound(out _)) || (s is TorusSurface t && t.TryRound(out _)) || (s is ConeSurface k && k.TryRound(out _)))
            throw NotYet("a round face would shrink to nothing");

        // Where the face lies in its surface's (u, v).
        var chords = face.Loops.SelectMany(PlaneSplit.Chords).ToList();
        double u0 = chords.Min(x => x.A.X), u1 = chords.Max(x => x.A.X), v0 = chords.Min(x => x.A.Y), v1 = chords.Max(x => x.A.Y);
        // A surface that ends where its curve ends (the side of an extruded or turned spline, a surface between
        // splines) is wanted a little beyond that: the face moved out has to reach the faces round it, which have
        // moved too or have not, and seldom ends where it did. The curve is carried on with the direction and the
        // bend it has at its end (see Carried).
        double reach = 12 * Math.Abs(along);
        Surface basis = s;
        // (Not a spline that comes round to itself smoothly: its face is the whole ring, with nothing beyond it to
        // reach, and carried on the surface would lie over itself at the join.)
        if (s is ExtrusionSurface { Basis: BSpline3 round } ring && Ring(round)) { u0 = round.First; u1 = round.Last; }   // (the whole ring, whatever stretch of it the face is)
        else if (s is ExtrusionSurface { Basis: BSpline3 side } swept && Carried(side, reach) is { } longer)
        {
            basis = new ExtrusionSurface(longer, swept.D);
            u0 = Math.Min(u0, longer.First); u1 = Math.Max(u1, longer.Last);
        }
        else if (s is RevolutionSurface { Gen: BSpline3 outline } turned && Carried(outline, reach) is { } taller)
        {
            basis = new RevolutionSurface(turned.Local, taller);
            v0 = Math.Min(v0, taller.First); v1 = Math.Max(v1, taller.Last);
        }
        else if (s is LoftSurface { UClosed: false } loft && loft.Curves.Any(c => c is BSpline3))
        {
            var rows = loft.Curves.Select(c => c is BSpline3 row ? Carried(row, reach) ?? c : c).ToList();
            basis = new LoftSurface(rows, loft.From, loft.To, loft.Stations, loft.VDegree, loft.Local, loft.Kinks);
        }
        // Along a direction in which the surface is straight and goes on for ever it is given room as well.
        if (s is ExtrusionSurface x) { double room = 0.5 * (v1 - v0) + reach / x.D.Length; v0 -= room; v1 += room; }
        if (s is CylinderSurface y) { double room = 0.5 * (v1 - v0) + reach / y.C.Length; v0 -= room; v1 += room; }
        var moved = new OffsetSurface(basis, along, u0, u1, v0, v1);
        double fu0 = chords.Min(q => q.A.X), fu1 = chords.Max(q => q.A.X), fv0 = chords.Min(q => q.A.Y), fv1 = chords.Max(q => q.A.Y);
        if (moved.Folds(fu0, fu1, fv0, fv1)) throw new KernelException("It does not fit: a face bends more tightly than the distance, and moved that far it would fold over itself.");
        return moved;
    }

    /// <summary>
    /// A spline with a piece put on at each end that leaves the end with the spline's own direction and bend there
    /// (a parabola, at the speed the spline has at the end, so that its parameter runs on evenly): the same curve
    /// between its old ends, to the last digit. Null for a spline that has weights or does not start and end at
    /// its first and last poles.
    /// </summary>
    /// <remarks>
    /// Why neither of the two simpler ways. Past its last knot a spline's own formula is that of its last piece run
    /// on; a spline fitted to a curve has hundreds of short pieces, and the last of them run on for a few times its
    /// own length is all rounding (measured: a tenth of a nanometre two pieces out, on a side 40 mm long, and
    /// growing with the fifth power from there). A straight piece (Rolling.Straightened, for a rolling ball) has no
    /// bend where the spline's end has: the offset surface's own rate along the curve, which goes with the bend,
    /// would jump at the join.
    /// </remarks>
    /// <param name="reach">How long each piece is, about.</param>
    /// <summary>Whether a spline ends where it starts, running the same way there.</summary>
    internal static bool Ring(BSpline3 c)
    {
        if (!c.ComesRound) return false;
        Vec3d from = c.Deriv(c.First).Normalized(), to = c.Deriv(c.Last).Normalized();
        return Vec3d.Dot(from, to) > 0 && Vec3d.Cross(from, to).Length <= 1e-9;
    }

    internal static BSpline3? Carried(BSpline3 c, double reach)
    {
        int p = c.Degree, n = c.Poles.Length;
        if (c.Weights != null || p < 2) return null;
        for (int i = 1; i <= p; i++)
            if (c.Knots[i] != c.Knots[0] || c.Knots[n + i] != c.Knots[n]) return null;
        double a = c.First, b = c.Last;
        Vec3d d0 = c.Deriv(a), d1 = c.Deriv(b), e0 = c.Deriv2(a), e1 = c.Deriv2(b);
        if (!(d0.Length > 1e-12 * reach) || !(d1.Length > 1e-12 * reach)) return null;
        double before = reach / d0.Length, after = reach / d1.Length;
        // A parabola from parameter s0 to s1 as a piece of degree p: its three control points as a parabola (the
        // ends, and the point where the directions at the two ends cross), raised to the degree one step at a time.
        Vec3d[] Piece(Vec3d at, Vec3d rate, Vec3d bend, double s0, double s1)
        {
            Vec3d Q(double s) => at + rate * s + bend * (0.5 * s * s);
            var poles = new[] { Q(s0), Q(s0) + (rate + bend * s0) * (0.5 * (s1 - s0)), Q(s1) };
            for (int degree = 2; degree < p; degree++)
            {
                var raised = new Vec3d[degree + 2];
                raised[0] = poles[0]; raised[degree + 1] = poles[degree];
                for (int i = 1; i <= degree; i++) raised[i] = poles[i - 1] * ((double)i / (degree + 1)) + poles[i] * (1 - (double)i / (degree + 1));
                poles = raised;
            }
            return poles;
        }
        Vec3d[] head = Piece(c.Poles[0], d0, e0, -before, 0), tail = Piece(c.Poles[n - 1], d1, e1, 0, after);
        // Each piece joins the curve at a knot p deep, which leaves the curve's own pieces as they were.
        var knots = new List<double>();
        for (int i = 0; i <= p; i++) knots.Add(a - before);
        for (int i = 0; i < p; i++) knots.Add(a);
        for (int i = p + 1; i < n; i++) knots.Add(c.Knots[i]);
        for (int i = 0; i < p; i++) knots.Add(b);
        for (int i = 0; i <= p; i++) knots.Add(b + after);
        var all = new List<Vec3d>();
        for (int i = 0; i < p; i++) all.Add(head[i]);
        all.AddRange(c.Poles);
        for (int i = 1; i <= p; i++) all.Add(tail[i]);
        return new BSpline3(p, knots.ToArray(), all.ToArray());
    }

    /// <summary>
    /// Whether a face is a round one that moving it by a distance along its natural normal would shrink to nothing
    /// or turn inside out: a cylinder, ball or ring (its tube) whose radius is no more than the distance it is moved
    /// inward. (A round 5 across the corner of a block, in a shell with a wall of 6.)
    /// </summary>
    public static bool ShrinksAway(Face face, double along) =>
        along != 0 && Kindred(face.Surface, along) == null
        && ((face.Surface is CylinderSurface c && c.TryRound(out _, out _)) || (face.Surface is SphereSurface b && b.TryRound(out _)) || (face.Surface is TorusSurface t && t.TryRound(out _)));

    /// <summary>The surface of the same kind that lies the distance off this one, if there is one: for a plane, and a round cylinder, cone, ball or ring that does not shrink to nothing.</summary>
    private static Surface? Kindred(Surface s, double along)
    {
        // Which way the natural normal points is told by trying: the point at (u, v) must move by `along` along it.
        s.Eval(0.3, 0.2, out var p, out var su, out var sv);
        var n = Vec3d.Cross(su, sv).Normalized();
        foreach (double change in new[] { along, -along })
        {
            Surface? made = s switch
            {
                PlaneSurface f => new PlaneSurface(f.O + n * change, f.X, f.Y),
                CylinderSurface c when c.TryRound(out _, out double r) && r + change > 1e-9 * r =>
                    new CylinderSurface(c.O, c.A * ((r + change) / r), c.B * ((r + change) / r), c.C),
                SphereSurface b when b.TryRound(out double r) && r + change > 1e-9 * r =>
                    new SphereSurface(b.O, b.A * ((r + change) / r), b.B * ((r + change) / r), b.C * ((r + change) / r)),
                TorusSurface t when t.TryRound(out double scale) && t.Rt * scale + change > 1e-9 * t.Rt * scale =>
                    new TorusSurface(t.O, t.A, t.B, t.C, t.R, t.Rt + change / scale),
                // A cone moved out by d is the same cone slid along its axis; at each height its radius is larger by
                // d over the cosine of its half angle.
                ConeSurface k when k.TryRound(out _) =>
                    new ConeSurface(k.O, k.A, k.B, k.C, k.R0 + change * Math.Sqrt(1 + k.DR * k.DR * k.A.LengthSquared / k.C.LengthSquared) / k.A.Length, k.DR),
                _ => null,
            };
            if (made == null) continue;
            if (Math.Abs(Vec3d.Dot(made.At(0.3, 0.2) - p, n) - along) <= 1e-9 * (Math.Abs(along) + 1e-300) + 1e-12) return made;
        }
        return null;
    }

    /// <summary>
    /// A face's surface tilted for draft: a flat face turns about the line where it crosses the neutral plane, a
    /// cylinder standing along the pull direction becomes a cone that keeps its radius at the neutral plane. A
    /// positive angle makes the body narrower along the pull direction (the face's outside leans towards it).
    /// </summary>
    public static Surface Drafted(Face f, Vec3d pull, Plane3d neutral, double angle)
    {
        pull = pull.Normalized();
        if (f.Surface is PlaneSurface flat)
        {
            var n = f.Outward(0, 0).Normalized();
            var hinge = Vec3d.Cross(n, pull);
            if (hinge.Length < 1e-9) throw NotYet("a face square to the pull direction cannot be drafted");
            hinge = hinge.Normalized();
            // A point on the hinge line: from the face's origin, within the face and square to the hinge, to the
            // neutral plane.
            var across = Vec3d.Cross(hinge, n);
            double reach = Vec3d.Dot(across, neutral.Normal);
            if (Math.Abs(reach) < 1e-9) throw NotYet("a face that runs along the neutral plane cannot be drafted");
            var on = flat.O + across * (Vec3d.Dot(neutral.Point - flat.O, neutral.Normal) / reach);
            var turn = Mat4d.RotateAbout(on, hinge, angle);
            return new PlaneSurface(turn.TransformPoint(flat.O), turn.TransformVector(flat.X), turn.TransformVector(flat.Y));
        }
        if (f.Surface is CylinderSurface round && round.TryRound(out var axis, out double radius) && Math.Abs(Math.Abs(Vec3d.Dot(axis, pull)) - 1) < 1e-12)
        {
            // Outside faces get narrower along the pull direction, holes wider (their outside faces the axis).
            round.Eval(0, 0, out var p, out _, out _);
            double side = Vec3d.Dot(f.Outward(0, 0), p - round.O) > 0 ? 1 : -1, slope = -side * Math.Tan(angle);
            double height = Vec3d.Dot(round.O - neutral.Point, pull), rise = Vec3d.Dot(round.C, pull);
            return new ConeSurface(round.O, round.A, round.B, round.C, 1 + slope * height / radius, slope * rise / radius);
        }
        // The side of an extruded spline, standing along the pull direction (v198): each of its straight lines leans
        // in or out about the point where it passes the neutral plane, so at every height the outline is the spline
        // moved off itself by the height times the tangent of the angle. That is the wall a tapered extrude makes: the
        // straight lines between two such outlines, one below the face and one above it, each a spline that follows
        // the spline moved off itself to within 0.0000000002 mm (see Followed).
        if (f.Surface is ExtrusionSurface { Basis: BSpline3 spline } wall && Vec3d.Cross(wall.D.Normalized(), pull).Length <= 1e-12)
        {
            if (Vec3d.Cross(neutral.Normal.Normalized(), pull).Length > 1e-12) throw NotYet("a spline side can be drafted only from a neutral plane square to the pull direction");
            var chords = f.Loops.SelectMany(PlaneSplit.Chords).ToList();
            double v0 = chords.Min(x => x.A.Y), v1 = chords.Max(x => x.A.Y), more = 0.05 * (v1 - v0);
            // (Which way is out: the natural normal, rate × along, or against it.)
            double side = f.Sense ? 1 : -1, tan = Math.Tan(angle);
            Vec3d along = wall.D;
            // How far off the spline, along its natural normal, at a height: its outside leans in by the height above the plane.
            double Off(double v) => -side * tan * Vec3d.Dot(spline.At(spline.First) + along * v - neutral.Point, pull);
            // Leaning, the side has to reach the faces beside it, which seldom end where they did: the spline is
            // carried on past its ends as a moved side's is (see Grown), unless it comes round to itself.
            if (!Ring(spline) && Carried(spline, 12 * Math.Max(Math.Abs(Off(v0 - more)), Math.Abs(Off(v1 + more)))) is { } longer) spline = longer;
            double a = spline.First, b = spline.Last;
            var places = Enumerable.Range(0, 65 * spline.Spans + 1).Select(i => a + (b - a) * i / (65 * spline.Spans)).ToList();
            if (places.Any(u => Math.Abs(Vec3d.Dot(spline.Deriv(u).Normalized(), pull)) > 1e-12)) throw NotYet("a spline side that does not stand square on the neutral plane cannot be drafted");
            Curve3 Outline(double v)
            {
                double off = Off(v);
                if (Math.Abs(off) <= 1e-13) return spline.Transformed(Mat4d.Translate(along * v));
                Vec3d Normal(double u, out Vec3d turns)
                {
                    Vec3d cross = Vec3d.Cross(spline.Deriv(u), along), bent = Vec3d.Cross(spline.Deriv2(u), along);
                    var n = cross / cross.Length;
                    turns = (bent - n * Vec3d.Dot(bent, n)) / cross.Length;
                    return n;
                }
                Vec3d Rate(double u) { Normal(u, out var turns); return spline.Deriv(u) + turns * off; }
                // (Moved off itself further than it bends, the outline would fold over.)
                if (places.Any(u => { var rate = spline.Deriv(u); return !(Vec3d.Dot(Rate(u), rate) > 1e-3 * rate.LengthSquared); }))
                    throw new KernelException("It does not fit: the side would lean in further than it bends.");
                return Followed.Spline(u => spline.At(u) + along * v + Normal(u, out _) * off, Rate, null, a, b, spline.Breaks(a, b), 2e-10,
                    () => NotYet("a spline side's outline, leaning, cannot be followed closely enough"));
            }
            return new LoftSurface(new[] { Outline(v0 - more), Outline(v1 + more) }, new[] { a, a }, new[] { b, b }, new double[] { 0, 1 }, 1);
        }
        throw NotYet("only flat faces, cylinders and spline sides standing along the pull direction can be drafted");
    }

    /// <summary>
    /// The faces a moved face takes along with it (v197): those it runs smoothly into, edge after edge, and itself. A
    /// flat side that ends in rounds has no place to be moved to by itself (moved out, it no longer touches the round;
    /// there is no edge for it to end in), but the side and its rounds moved together are the same body with each
    /// round's radius changed by the distance. OpenCascade's offset does the same.
    /// </summary>
    /// <param name="onlyNext">Only the faces met directly, not those beyond them.</param>
    public static HashSet<Face> SmoothRun(BrepShape shape, IEnumerable<Face> from, bool onlyNext = false)
    {
        var beside = new Dictionary<Edge, List<(Face F, Coedge C)>>(ReferenceEqualityComparer.Instance);
        foreach (var f in shape.Faces)
            foreach (var c in f.Loops.SelectMany(l => l.Coedges))
            {
                if (c.Edge.IsDegenerate) continue;
                if (!beside.TryGetValue(c.Edge, out var list)) beside[c.Edge] = list = new();
                list.Add((f, c));
            }
        // Smooth: the two faces have one outward direction all along the edge (asked at five places).
        static bool Smooth(Edge e, (Face F, Coedge C) a, (Face F, Coedge C) b)
        {
            for (int i = 0; i <= 4; i++)
            {
                double t = e.T0 + (e.T1 - e.T0) * (0.02 + 0.24 * i);
                Vec2d p = a.C.Pcurve.At(t), q = b.C.Pcurve.At(t);
                Vec3d n = a.F.Outward(p.X, p.Y).Normalized(), m = b.F.Outward(q.X, q.Y).Normalized();
                if (!(Vec3d.Dot(n, m) > 0) || !(Vec3d.Cross(n, m).Length <= 1e-6)) return false;
            }
            return true;
        }
        var run = new HashSet<Face>(from, ReferenceEqualityComparer.Instance);
        var next = new Queue<Face>(run);
        while (next.Count > 0)
            foreach (var c in next.Dequeue().Loops.SelectMany(l => l.Coedges))
                if (beside.TryGetValue(c.Edge, out var sides) && sides.Count == 2 && !ReferenceEquals(sides[0].F, sides[1].F) && Smooth(c.Edge, sides[0], sides[1]))
                    foreach (var (f, _) in sides) if (run.Add(f) && !onlyNext) next.Enqueue(f);
        return run;
    }

    /// <summary>
    /// Flat faces moved with the rounds beside them carried along (v197): each round between a face that moves and one that
    /// does not keeps its radius and is moved to touch both again, a ball at a corner of three rounds likewise, and every
    /// other face stays. The end of a rounded block moved out is a longer block with the same rounds. Null where the
    /// faces beside are not such rounds (a slot's half round lies between two sides that face each other: no round of its
    /// radius touches both once one has moved).
    /// </summary>
    public static (Dictionary<Face, Surface> Moved, Dictionary<Face, Vec3d> By)? WithRounds(BrepShape shape, IReadOnlyCollection<Face> picked, double distance)
    {
        if (picked.Any(f => f.Surface is not PlaneSurface)) return null;
        var chosen = new HashSet<Face>(picked, ReferenceEqualityComparer.Instance);
        var run = SmoothRun(shape, picked);
        // The faces each face of the run meets smoothly.
        var beside = new Dictionary<Face, HashSet<Face>>(ReferenceEqualityComparer.Instance);
        foreach (var f in run) beside[f] = new(ReferenceEqualityComparer.Instance);
        foreach (var f in run)
            foreach (var g in SmoothRun(shape, new[] { f }, onlyNext: true)) if (!ReferenceEquals(f, g) && beside.ContainsKey(g)) { beside[f].Add(g); beside[g].Add(f); }
        var moved = new Dictionary<Face, Surface>(ReferenceEqualityComparer.Instance);
        var by = new Dictionary<Face, Vec3d>(ReferenceEqualityComparer.Instance);
        foreach (var f in picked) moved[f] = Grown(f, distance * (f.Sense ? 1 : -1));
        foreach (var f in run)
        {
            if (f.Surface is PlaneSurface) continue;
            // The flat faces it touches: its own neighbours, and for a corner's ball those of the rounds it joins.
            var flats = new HashSet<Face>(beside[f].Where(g => g.Surface is PlaneSurface), ReferenceEqualityComparer.Instance);
            Vec3d? along = null;
            if (f.Surface is CylinderSurface c && c.TryRound(out var axis, out _)) along = axis;
            else if (f.Surface is SphereSurface b && b.TryRound(out _))
                foreach (var g in beside[f]) flats.UnionWith(beside[g].Where(h => h.Surface is PlaneSurface));
            else return null;
            if (!flats.Any(chosen.Contains)) continue;                         // (touches nothing that moves)
            // The way it goes: as far as the distance along the outward direction of each face that moves, not at all
            // along that of one that stays, nor along its own axis.
            var asked = flats.Select(g => (N: g.Outward(0, 0).Normalized(), By: chosen.Contains(g) ? distance : 0)).ToList();
            if (along is { } way) asked.Add((way.Normalized(), 0));
            Vec3d? go = null;
            for (int i = 0; i < asked.Count && go == null; i++)
                for (int j = i + 1; j < asked.Count && go == null; j++)
                    for (int k = j + 1; k < asked.Count && go == null; k++)
                    {
                        Vec3d p = asked[i].N, q = asked[j].N, r = asked[k].N;
                        double det = Vec3d.Dot(p, Vec3d.Cross(q, r));
                        if (Math.Abs(det) < 1e-6) continue;
                        go = (Vec3d.Cross(q, r) * asked[i].By + Vec3d.Cross(r, p) * asked[j].By + Vec3d.Cross(p, q) * asked[k].By) / det;
                    }
            if (go is not { } t || asked.Any(x => Math.Abs(Vec3d.Dot(t, x.N) - x.By) > 1e-9 * (1 + Math.Abs(distance)))) return null;
            by[f] = t;
            moved[f] = f.Surface switch
            {
                CylinderSurface y => new CylinderSurface(y.O + t, y.A, y.B, y.C),
                SphereSurface s => new SphereSurface(s.O + t, s.A, s.B, s.C),
                _ => throw new InvalidOperationException(),
            };
        }
        return by.Count > 0 ? (moved, by) : null;
    }

    /// <summary>
    /// Flat faces moved in or tilted in, done as cuts (v197): null where they are not such faces or it does not come out.
    /// </summary>
    /// <remarks>
    /// Where a flat side ends in a round, four faces can meet in a corner (the side, the one round the corner from it, and
    /// the round on each), and with the side tilted they no longer do: the corner becomes two, with a new edge between
    /// them. But a flat face on the outside of the body (all of the body behind its plane) that only moves inward needs
    /// no corner to be found: what is left is the body behind the face's new plane. So the body is cut by it. Held to:
    /// the body lies behind the old plane; no point of the face lies behind the new one; and what is cut away is one
    /// piece (a second leg a little lower than the face that moves would otherwise lose its top as well); and every face of
    /// the body is still there.
    /// </remarks>
    public static BrepShape? CutIn(BrepKernel k, BrepShape body, IReadOnlyDictionary<Face, Surface> moved)
    {
        if (body.Solids.Count() != 1) return null;
        double size = Bounds.Of(body).Size.Length, tol = 1e-7 * (1 + size);
        var planes = new List<(Vec3d O, Vec3d N, Vec3d Was, Vec3d WasN)>();
        foreach (var (face, surface) in moved)
        {
            if (face.Surface is not PlaneSurface old || surface is not PlaneSurface now) return null;
            Vec3d was = face.Outward(0, 0).Normalized(), n = Vec3d.Cross(now.X, now.Y).Normalized();
            if (Vec3d.Dot(was, n) < 0) n = -n;
            foreach (var e in face.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge))
                for (int i = 0; i <= 8; i++)
                    if (Vec3d.Dot(e.At(e.T0 + (e.T1 - e.T0) * i / 8) - now.O, n) < -tol) return null;
            planes.Add((now.O, n, old.O, was));
        }
        var mesh = k.MeshToJudge(body, TessellationOptions.Default);
        if (planes.Any(p => mesh.Positions.Any(q => Vec3d.Dot(q - p.Was, p.WasN) > tol))) return null;
        try
        {
            var left = body;
            foreach (var p in planes)
            {
                var (gone, kept) = k.Split(left, new Plane3d(p.O, p.N));
                if (gone is not BrepShape off || kept is not BrepShape rest || off.Solids.Count() != 1 || rest.Solids.Count() != 1) return null;
                left = rest;
            }
            // (Every face is still there: sides tilted until they meet and the top is gone, or a cut that takes a round
            // away whole, is not the body that was asked for but another one.)
            return left.Faces.Count() == body.Faces.Count() ? left : null;
        }
        catch (KernelException) { return null; }
    }

    /// <summary>The body with some of its faces on new surfaces (see the file's header).</summary>
    /// <param name="gone">
    /// Round faces to take out of the body (see below at "Faces that go"); the faces beside them are carried on to
    /// meet. Meant to be used with no face moved: the result is the body before those edges were rounded.
    /// </param>
    /// <param name="carried">Faces that were moved as they are, and how far (<see cref="WithRounds"/>); null for none.</param>
    /// <param name="became">If given, filled with the face each face of the body has become (faces that go have none).</param>
    public static BrepShape Run(BrepKernel k, BrepShape shape, IReadOnlyDictionary<Face, Surface> moved, IReadOnlyCollection<Face>? gone = null, Dictionary<Face, Face>? became = null, IReadOnlyDictionary<Face, Vec3d>? carried = null)
    {
        double size = Bounds.Of(shape).Size.Length, tol = 1e-9 * (1 + size);
        Surface Now(Face f) => moved.TryGetValue(f, out var s) ? s : f.Surface;

        // Where a face was moved as it stands (a round carried along, WithRounds): a corner or an edge on it is looked for
        // from where it would be moved the same way, not from where it was: a round and the side it touches have the
        // same direction where they touch, and from further off nothing says which way along them to go.
        Vec3d Shift(IEnumerable<Face> on)
        {
            if (carried == null) return Vec3d.Zero;
            // (A corner's ball knows it best: it is held by three faces, a round by two.)
            foreach (var f in on.OrderBy(f => f.Surface is SphereSurface ? 0 : 1)) if (carried.TryGetValue(f, out var by)) return by;
            return Vec3d.Zero;
        }

        // The faces at every corner and along every edge, each with a (u, v) near it on that face.
        Dictionary<Vertex, List<(Face F, Vec2d Uv)>> facesAt = new(ReferenceEqualityComparer.Instance);
        Dictionary<Edge, List<(Face F, Coedge C)>> facesBy = new(ReferenceEqualityComparer.Instance);
        foreach (var f in shape.Faces)
            foreach (var l in f.Loops)
                foreach (var c in l.Coedges)
                {
                    if (!facesBy.TryGetValue(c.Edge, out var by)) facesBy[c.Edge] = by = new();
                    by.Add((f, c));
                    if (!facesAt.TryGetValue(c.Start, out var at)) facesAt[c.Start] = at = new();
                    if (!at.Any(x => ReferenceEquals(x.F, f))) at.Add((f, c.UvStart));
                }

        // A point stepped onto all of some surfaces at once (see the header). Null when there is no such point.
        Vec3d? Onto(Vec3d p, List<(Surface S, Vec2d Uv)> surfaces) => Stepped(p, surfaces, 1e-9, 60) is not { } found ? null
            // Found, but not exactly: two of the surfaces only touch each other there (a post's side and the dome
            // it runs into, where a third face crosses their seam). Along the seam their normals are the same, so
            // the direction along the third face that would bring the point onto the seam is one "they hardly span",
            // and it was left alone: the point is then off the two by what is left, some 0.0000001 where it came to
            // rest 0.004 from the seam, and an edge that ends in it can never be made to lie on its faces more
            // nearly than its own end does. Such a point is stepped again with that direction given its due; each
            // step then halves what is left. Kept only if it ends nearer the surfaces and has not gone far.
            : found.Off <= 1e-11 * (1 + size) || Stepped(found.At, surfaces, 1e-13, 60) is not { } nearer || nearer.Off >= found.Off
                || Vec3d.Distance(nearer.At, found.At) > 10 * Math.Sqrt(found.Off * (1 + size)) ? found.At : nearer.At;

        // (weak: how little of the largest the normals may span a direction, for a step to be taken along it.)
        (Vec3d At, double Off)? Stepped(Vec3d p, List<(Surface S, Vec2d Uv)> surfaces, double weak, int most)
        {
            var near = surfaces.Select(x => x.Uv).ToArray();
            for (int it = 0; it < most; it++)
            {
                // Each surface asks for a step along its normal that would bring the point onto it; the step taken
                // is the shortest that answers them all as well as can be (the least squares one, by the three
                // directions the normals span most to least; a direction they hardly span is left alone).
                var m = new double[3, 3];
                var rhs = new double[3];
                double worst = 0;
                for (int i = 0; i < surfaces.Count; i++)
                {
                    var s = surfaces[i].S;
                    near[i] = s.Inverse(p, near[i]);
                    var foot = s.At(near[i].X, near[i].Y);
                    var n = s.Normal(near[i].X, near[i].Y);
                    // (At a ball's pole or a cone's tip the surface has no normal of its own to give: the way from
                    // the nearest point of it to the point is one.)
                    if (!(n.Length > 0.5) || double.IsNaN(n.X))
                    {
                        if (Vec3d.Distance(p, foot) <= 1e-13 * (1 + size)) continue;
                        n = (p - foot).Normalized();
                    }
                    double off = Vec3d.Dot(p - foot, n);
                    // (Beside the surface's edge rather than over it: the distance is not along the normal.)
                    worst = Math.Max(worst, Vec3d.Distance(p, foot));
                    double[] nv = { n.X, n.Y, n.Z };
                    for (int a = 0; a < 3; a++) { rhs[a] -= off * nv[a]; for (int b = 0; b < 3; b++) m[a, b] += nv[a] * nv[b]; }
                }
                if (worst <= 1e-13 * (1 + size)) return (p, worst);
                var (values, vectors) = Eigen(m);
                var step = Vec3d.Zero;
                for (int e = 0; e < 3; e++)
                {
                    if (values[e] < weak * Math.Max(values[0], Math.Max(values[1], values[2]))) continue;
                    var v = new Vec3d(vectors[0, e], vectors[1, e], vectors[2, e]);
                    step += v * (Vec3d.Dot(v, new Vec3d(rhs[0], rhs[1], rhs[2])) / values[e]);
                }
                if (step.Length <= 1e-15 * (1 + size)) return worst <= tol ? (p, worst) : null;
                p += step;
            }
            return null;
        }

        bool Moved(Face f) => moved.ContainsKey(f);
        // The edges that end in each corner.
        Dictionary<Vertex, List<Edge>> edgesAt = new(ReferenceEqualityComparer.Instance);
        foreach (var e in facesBy.Keys)
            foreach (var v in new[] { e.V0, e.V1 })
            {
                if (!edgesAt.TryGetValue(v, out var list)) edgesAt[v] = list = new();
                if (!list.Contains(e)) list.Add(e);
            }

        // Faces that go. A round along an edge is a strip: down each long side it runs smoothly into the face
        // there, and across each end it stops at a face it meets at an angle, or carries on as another round (a
        // ball at a corner where three meet, the next stretch of a run). Taking the rounds out:
        // * an edge across the end of a strip, and any edge between two faces that go (all the edges of a
        //   corner's ball), closes up to a point: its two corners become one;
        // * the two long sides of a strip become one edge, the line in which the faces either side now meet;
        // * the corner each group of corners becomes is where the faces that stay round them meet, found by
        //   stepping onto them from the middle of the group (three flat faces at the corner of a rounded block:
        //   the corner it had).
        // A strip that is anything else (more than two long sides, or two that do not run between the same corners)
        // is not done.
        HashSet<Face> away = new(gone ?? Array.Empty<Face>(), ReferenceEqualityComparer.Instance);
        HashSet<Edge> shut = new(ReferenceEqualityComparer.Instance), leads = new(ReferenceEqualityComparer.Instance);
        Dictionary<Edge, (Edge Lead, bool Opposite)> follows = new(ReferenceEqualityComparer.Instance);
        Dictionary<Vertex, Vertex> head = new(ReferenceEqualityComparer.Instance);
        Vertex Head(Vertex v) { while (head.TryGetValue(v, out var up) && !ReferenceEquals(up, v)) v = up; return v; }
        Dictionary<Vertex, List<Vertex>> groups = new(ReferenceEqualityComparer.Instance);
        if (away.Count > 0)
        {
            Dictionary<Face, List<Edge>> longSides = new(ReferenceEqualityComparer.Instance);
            foreach (var (e, sides) in facesBy)
            {
                var going = sides.Where(x => away.Contains(x.F)).ToList();
                if (going.Count == 0) continue;
                var staying = sides.Where(x => !away.Contains(x.F)).ToList();
                bool smooth = false;
                if (staying.Count == 1 && going.Count == 1 && !e.IsDegenerate)
                {
                    // Smoothly into the face that stays: the two faces have the same outward direction along the edge.
                    double middle = 0.5 * (e.T0 + e.T1);
                    Vec2d a = staying[0].C.Pcurve.At(middle), b = going[0].C.Pcurve.At(middle);
                    Vec3d n1 = staying[0].F.Outward(a.X, a.Y), n2 = going[0].F.Outward(b.X, b.Y);
                    smooth = Vec3d.Cross(n1, n2).Length <= 1e-6 && Vec3d.Dot(n1, n2) > 0;
                }
                if (!smooth) { shut.Add(e); head[Head(e.V0)] = Head(e.V1); continue; }
                if (!longSides.TryGetValue(going[0].F, out var list)) longSides[going[0].F] = list = new();
                list.Add(e);
            }
            foreach (var (strip, sides) in longSides)
            {
                if (sides.Count != 2) throw NotYet("a round that would shrink to nothing does not lie between just two faces");
                Edge first = sides[0], second = sides[1];
                // The second long side runs the same way as the first or the other way: told by their directions
                // at the middle of the first and the point of the second nearest to it, and it has to agree with
                // the corners they run between.
                double middle = 0.5 * (first.T0 + first.T1), step = 1e-4 * (first.T1 - first.T0);
                double beside = second.Curve!.ParamOf(first.At(middle), 0.5 * (second.T0 + second.T1)), step2 = 1e-4 * (second.T1 - second.T0);
                bool opposite = Vec3d.Dot(first.At(middle + step) - first.At(middle - step), second.At(beside + step2) - second.At(beside - step2)) < 0;
                var (from, to) = opposite ? (second.V1, second.V0) : (second.V0, second.V1);
                if (!ReferenceEquals(Head(first.V0), Head(from)) || !ReferenceEquals(Head(first.V1), Head(to)))
                    throw NotYet("a round that would shrink to nothing does not end where the faces beside it could meet");
                var (keepA, keepB) = (facesBy[first].First(x => !away.Contains(x.F)), facesBy[second].First(x => !away.Contains(x.F)));
                if (ReferenceEquals(keepA.F, keepB.F)) throw NotYet("a round that would shrink to nothing has the same face on both sides");
                leads.Add(first);
                follows[second] = (first, opposite);
                // From here on the first long side stands for the new edge: between the two faces that stay. (The
                // second face's place in its (u, v) is given as one point, the middle of its own old edge: the
                // old trace runs by the other edge's parameter.)
                facesBy[first] = new() { keepA, (keepB.F, new Coedge(first, true, new Line2(keepB.C.Pcurve.At(0.5 * (second.T0 + second.T1)), new Vec2d(0, 0)))) };
            }
            foreach (var v in facesAt.Keys)
            {
                if (!facesAt[v].Any(x => away.Contains(x.F))) continue;
                var top = Head(v);
                if (!groups.TryGetValue(top, out var members)) groups[top] = members = new();
                members.Add(v);
            }
        }

        // Where an edge that has not changed passes through the moved faces at one of its ends (see the header).
        Vec3d? AlongAnEdge(Vertex v, List<(Surface S, Vec2d Uv)> surfaces)
        {
            foreach (var e in edgesAt[v])
            {
                if (e.Curve == null || ReferenceEquals(e.V0, e.V1) || facesBy[e].Any(x => Moved(x.F))) continue;
                bool atStart = ReferenceEquals(e.V0, v);
                double from = atStart ? e.T0 : e.T1, span = e.T1 - e.T0;
                // The first moved face at the corner says where; the others have to agree.
                int which = facesAt[v].FindIndex(x => Moved(x.F));
                if (which < 0) continue;
                var (face, near) = surfaces[which];
                double Height(double t)
                {
                    var p = e.Curve.At(t);
                    near = face.Inverse(p, near);
                    return Vec3d.Dot(p - face.At(near.X, near.Y), face.Normal(near.X, near.Y));
                }
                // Into the edge first, then out beyond its end (as far again as the edge is long; a spline has no beyond).
                foreach (double way in new[] { atStart ? span : -span, atStart ? -span : span })
                {
                    double last = from, lastHeight = Height(from);
                    if (lastHeight == 0) break;
                    const int steps = 96;
                    for (int k = 1; k <= steps; k++)
                    {
                        double t = from + way * k / steps;
                        if (e.Curve is BSpline3 spline && (t < spline.First || t > spline.Last)) break;
                        double height = Height(t);
                        if (height * lastHeight > 0) { last = t; lastHeight = height; continue; }
                        // Between the two: halved until it is found.
                        double lo = last, hi = t, loHeight = lastHeight;
                        for (int it = 0; it < 200 && Math.Abs(hi - lo) > 1e-15 * (1 + Math.Abs(lo) + Math.Abs(hi)); it++)
                        {
                            double mid = 0.5 * (lo + hi), midHeight = Height(mid);
                            if (midHeight == 0) { lo = hi = mid; break; }
                            if (midHeight * loHeight < 0) hi = mid; else { lo = mid; loHeight = midHeight; }
                        }
                        var found = e.Curve.At(0.5 * (lo + hi));
                        // On every face of the corner? (Where the others do not pass through this place, it is not
                        // the corner: the faces have come apart.)
                        if (surfaces.All(x => { var uv = x.S.Inverse(found, x.Uv); return Vec3d.Distance(x.S.At(uv.X, uv.Y), found) <= tol; })) return found;
                        break;
                    }
                }
            }
            return null;
        }

        // The seam of a moved face that now lies on an offset surface: the edge both of whose sides are that face,
        // along a line of constant u. Such a seam has to stay that line of the new surface (the place where the
        // surface closes on itself is where its u starts again), and on an offset surface that line is no line,
        // circle or ellipse: it is not the cut of two faces either, having only the one. So it is followed, and its
        // ends are looked for along it.
        (Face F, Line2 Line)? SeamOf(Edge e)
        {
            if (e.IsDegenerate || !facesBy.TryGetValue(e, out var sides) || sides.Count != 2 || !ReferenceEquals(sides[0].F, sides[1].F)) return null;
            if (!Moved(sides[0].F) || Now(sides[0].F) is not OffsetSurface || sides[0].C.Pcurve is not Line2 line) return null;
            return Math.Abs(line.D.X) <= 1e-12 * Math.Abs(line.D.Y) ? (sides[0].F, line) : null;
        }
        // The corner at the end of such a seam: the point of the seam's line that lies on the other faces there (a
        // corner the other faces do not reach, a pole, is the line's own point at that end).
        Vec3d? OnSeam(Vertex v)
        {
            foreach (var e in edgesAt[v])
            {
                if (SeamOf(e) is not { } seam) continue;
                var surface = Now(seam.F);
                var from = seam.Line.At(ReferenceEquals(e.V0, v) ? e.T0 : e.T1);
                var others = facesAt[v].Where(x => !ReferenceEquals(x.F, seam.F)).Select(x => (S: Now(x.F), x.Uv)).ToList();
                if (others.Count == 0)
                {
                    // (A top that is a point, not a smooth pole: the face's normals there stand round in a cone,
                    // and the face moved along them would open in a hole or cross itself.)
                    Vec3d here = surface.At(from.X, from.Y), across = surface.At(from.X + Math.PI, from.Y);
                    if (Vec3d.Distance(here, across) > tol) throw new KernelException("It does not fit: a face comes to a point (a tip, not a smooth top), and moved off itself it would open up there or cross itself.");
                    return here;
                }
                var (first, near) = others[0];
                double Height(double w) { var p = surface.At(from.X, w); near = first.Inverse(p, near); return first.Offset(p, near); }
                double w = from.Y, reach = Math.Abs(seam.Line.D.Y) * (e.T1 - e.T0), step = 1e-6 * reach;
                for (int it = 0; it < 60; it++)
                {
                    double h = Height(w);
                    if (Math.Abs(h) <= 1e-13 * (1 + size)) break;
                    double slope = (Height(w + step) - Height(w - step)) / (2 * step);
                    if (!(Math.Abs(slope) > 0)) return null;
                    // (No further at once than a quarter of the seam.)
                    w -= Math.Clamp(h / slope, -0.25 * reach, 0.25 * reach);
                }
                var found = surface.At(from.X, w);
                if (others.All(x => { var uv = x.S.Inverse(found, x.Uv); return Vec3d.Distance(x.S.At(uv.X, uv.Y), found) <= tol; })) return found;
                return null;
            }
            return null;
        }
        // The seam of a face that is again one of its own kind (a post's wall, moved in or out) can be any of the
        // new surface's lines of constant u, and is that line still if both its ends moved straight in or out. But
        // one end may be a corner that other faces fix: a block run into the post, its side ending on the seam.
        // Hollowed, the block's side moves in beside the post's wall, and the corner where they meet goes a little
        // round the post. The seam's other end, on the post's top, where nothing but the wall and the top meet, is
        // free to follow: it is put on the line of constant u through the corner's new place, where that line
        // meets the one other face there, and the seam is then the surface's own line from corner to corner. (Left
        // where stepping straight onto its two faces takes it, it stays at the old u and the seam would have to
        // cross the wall on a slant: "a face's seam would no longer be one of its surface's own lines".) Both ends
        // fixed by other faces, and to different u, is a seam that cannot stay one: that is still declined.
        //
        // A ring has a second seam, round it the long way, where its v starts again: a line of constant v, and the
        // same holds for it with u and v changed about (v199). And the far end may have no other face at all: the
        // place where a ring's two seams cross, or a pole. Nothing holds that end, so the seam keeps its own old
        // line, and this end is where that line meets the one other face here. (A ring cut by a ball, the ring
        // then made thinner: the cut moves along the ring a long way, and its end stepped straight onto the two
        // faces came down 0.8 of a radian off the seam.)
        (Face F, Line2 Line, bool Across)? PlainSeam(Edge e)
        {
            if (e.IsDegenerate || ReferenceEquals(e.V0, e.V1) || !facesBy.TryGetValue(e, out var sides) || sides.Count != 2 || !ReferenceEquals(sides[0].F, sides[1].F)) return null;
            if (!Moved(sides[0].F) || Now(sides[0].F) is OffsetSurface || sides[0].C.Pcurve is not Line2 line) return null;
            if (Math.Abs(line.D.X) <= 1e-12 * Math.Abs(line.D.Y)) return (sides[0].F, line, false);
            // (Across: along u, at one v.)
            return Now(sides[0].F) is TorusSurface && Math.Abs(line.D.Y) <= 1e-12 * Math.Abs(line.D.X) ? (sides[0].F, line, true) : null;
        }
        Vec3d? AtSeamEnd(Vertex v)
        {
            foreach (var e in edgesAt[v])
            {
                if (PlainSeam(e) is not { } seam) continue;
                var surface = Now(seam.F);
                List<(Surface S, Vec2d Uv)> Others(Vertex x) => facesAt[x].Select(f => (S: Now(f.F), f.Uv)).Where(f => !ReferenceEquals(f.S, surface))
                    .GroupBy(f => f.S, ReferenceEqualityComparer.Instance).Select(g => g.First()).ToList();
                var far = ReferenceEquals(e.V0, v) ? e.V1 : e.V0;
                var mine = Others(v);
                int fixing = Others(far).Count;
                if (mine.Count != 1) continue;
                var from = seam.Line.At(ReferenceEquals(e.V0, v) ? e.T0 : e.T1);
                // (The seam's own parameter, which stays, and the one along it: u and v, or v and u for a seam across.)
                double Kept(Vec2d uv) => seam.Across ? uv.Y : uv.X;
                double Along(Vec2d uv) => seam.Across ? uv.X : uv.Y;
                Vec3d At(double kept, double along) => seam.Across ? surface.At(along, kept) : surface.At(kept, along);
                // The u of the fixed end's new place, counted on from the seam's old u. Or, where the far end is as
                // free as this one (one other face at each: a hole bored into a dome, its wall's seam running from
                // the dome to the hole's flat end), the seam's old u, for both: each end stepped straight onto its
                // two faces lands a little to one side or the other (the nearest place of a curve that is not
                // square to the seam there), the two at different u, and the seam "would no longer be one of its
                // surface's own lines" though nothing holds either end off the old one.
                double u = fixing >= 2 ? Kept(surface.Inverse(V(far).P, seam.Line.At(ReferenceEquals(e.V0, far) ? e.T0 : e.T1))) : Kept(from);
                var (first, near) = mine[0];
                double Height(double w) { var p = At(u, w); near = first.Inverse(p, near); return first.Offset(p, near); }
                double w = Along(from), reach = Math.Abs(Along(seam.Line.D)) * (e.T1 - e.T0), step = 1e-6 * reach;
                for (int it = 0; it < 60; it++)
                {
                    double h = Height(w);
                    if (Math.Abs(h) <= 1e-13 * (1 + size)) break;
                    double slope = (Height(w + step) - Height(w - step)) / (2 * step);
                    if (!(Math.Abs(slope) > 0)) return null;
                    w -= Math.Clamp(h / slope, -0.25 * reach, 0.25 * reach);
                }
                var found = At(u, w);
                var back = first.Inverse(found, near);
                return Vec3d.Distance(first.At(back.X, back.Y), found) <= tol ? found : null;
            }
            return null;
        }
        // A corner that is a pole of a moved face on an offset surface (all of the face's u at one place: the ends
        // of an oval dome laid on its side, on the dome's rim) is the pole of the new surface, exactly: the same
        // (u, v) there. Stepping onto the faces would bring it to within the tolerance of that and no nearer, and
        // the face's outline, which runs through the pole itself, would not close. (Where the other faces at the
        // corner no longer pass through the new pole the body's make-up has changed.)
        Vec3d? AtPole(Vertex v)
        {
            foreach (var e in edgesAt[v])
            {
                if (!e.IsDegenerate || !facesBy.TryGetValue(e, out var sides) || sides.Count == 0) continue;
                var (face, coedge) = sides[0];
                if (!Moved(face) || Now(face) is not OffsetSurface surface) continue;
                var uv = coedge.UvStart;
                var pole = surface.At(uv.X, uv.Y);
                foreach (var x in facesAt[v])
                {
                    if (ReferenceEquals(x.F, face)) continue;
                    var other = Now(x.F);
                    var at = other.Inverse(pole, x.Uv);
                    if (Vec3d.Distance(other.At(at.X, at.Y), pole) > tol) throw NotYet("a corner would come apart (a face's pole no longer lies on the faces round it)");
                }
                return pole;
            }
            return null;
        }
        // The seam itself between its corners as they are now: the surface's line at the seam's u, followed by a
        // spline (to a hundredth of the tolerance, so that its trace is known again for the straight line it is),
        // with the parameter the old seam had.
        Edge? SeamEdge(Edge e, Vertex v0, Vertex v1)
        {
            if (SeamOf(e) is not { } seam) return null;
            var surface = Now(seam.F);
            Vec2d start = seam.Line.At(e.T0), end = seam.Line.At(e.T1);
            double rate = seam.Line.D.Y, u = start.X;
            double t0 = e.T0 + (surface.Inverse(v0.P, start).Y - start.Y) / rate, t1 = e.T1 + (surface.Inverse(v1.P, end).Y - end.Y) / rate;
            if (!(t1 - t0 > 1e-9 * (e.T1 - e.T0))) throw NotYet("an edge would shrink to nothing");
            double W(double t) => start.Y + (t - e.T0) * rate;
            var breaks = surface.VBreaks(Math.Min(W(t0), W(t1)), Math.Max(W(t0), W(t1))).Select(w => e.T0 + (w - start.Y) / rate).ToList();
            var curve = Followed.Spline(t => surface.At(u, W(t)), t => { surface.Eval(u, W(t), out _, out _, out var sv); return sv * rate; }, null, t0, t1, breaks, 0.01 * tol,
                () => NotYet("a face's seam could not be followed closely enough"));
            if (Vec3d.Distance(curve.At(t0), v0.P) > tol || Vec3d.Distance(curve.At(t1), v1.P) > tol) return null;
            return new Edge(curve, t0, t1, v0, v1);
        }

        Dictionary<Vertex, Vertex> vmap = new(ReferenceEqualityComparer.Instance);
        Vertex V(Vertex v)
        {
            if (vmap.TryGetValue(v, out var done)) return done;
            if (groups.TryGetValue(Head(v), out var group) && group.Any(m => ReferenceEquals(m, v)))
            {
                // One corner for the whole group: where the faces that stay round its corners meet.
                var meet = new List<(Surface S, Vec2d Uv)>();
                var seen = new HashSet<Face>(ReferenceEqualityComparer.Instance);
                var middle = Vec3d.Zero;
                foreach (var m in group)
                {
                    middle += m.P / group.Count;
                    foreach (var x in facesAt[m])
                        if (!away.Contains(x.F) && seen.Add(x.F)) meet.Add((Now(x.F), x.Uv));
                }
                if (meet.Count < 2 || Onto(middle, meet) is not { } corner)
                    throw NotYet("a round that would shrink to nothing could not be taken out (the faces beside it do not meet in a corner where it ends)");
                var made = new Vertex(corner);
                foreach (var m in group) vmap[m] = made;
                return made;
            }
            // (A corner no moved face touches is the corner it was.)
            if (!facesAt[v].Any(x => Moved(x.F))) return vmap[v] = v;
            var surfaces = facesAt[v].Select(x => (Now(x.F), x.Uv)).ToList();
            if (OnSeam(v) is { } onSeam) return vmap[v] = new Vertex(onSeam);
            if (AtPole(v) is { } atPole) return vmap[v] = new Vertex(atPole);
            if (AtSeamEnd(v) is { } atEnd) return vmap[v] = new Vertex(atEnd);
            var at = Onto(v.P + Shift(facesAt[v].Select(x => x.F)), surfaces);
            // (A corner at the end of an edge that stays, between two faces that stay, has to stay on that edge:
            // the end of a round hole's seam, when the face the hole comes out of is tilted. Stepping onto the
            // faces alone would take it the shortest way, a little round the hole.)
            if (at is { } stepped && !edgesAt[v].All(e => e.Curve == null || facesBy[e].Any(x => Moved(x.F))
                    || Vec3d.Distance(e.Curve.At(e.Curve.ParamOf(stepped, ReferenceEquals(e.V0, v) ? e.T0 : e.T1)), stepped) <= tol)) at = null;
            at ??= AlongAnEdge(v, surfaces);
            if (at is not { } place) throw NotYet("a corner would come apart (the faces round it no longer meet in one point)");
            return vmap[v] = new Vertex(place);
        }

        var emap = new Dictionary<Edge, Edge>(ReferenceEqualityComparer.Instance);
        Edge E(Edge e)
        {
            if (emap.TryGetValue(e, out var done)) return done;
            // (The second long side of a round that goes is the edge the first has become.)
            if (follows.TryGetValue(e, out var other)) return emap[e] = E(other.Lead);
            Vertex v0 = V(e.V0), v1 = V(e.V1);
            bool same = ReferenceEquals(v0, e.V0) && ReferenceEquals(v1, e.V1);
            if (e.IsDegenerate) return emap[e] = same ? e : new Edge(null, e.T0, e.T1, v0, v1);
            if (!leads.Contains(e) && !facesBy[e].Any(x => Moved(x.F)))
            {
                // Between two faces that stay: the edge it was, or its curve's stretch between the corners as they are now.
                if (same) return emap[e] = e;
                double t0 = e.Curve!.ParamOf(v0.P, e.T0), t1 = ReferenceEquals(e.V0, e.V1) ? t0 + (e.T1 - e.T0) : e.Curve.ParamOf(v1.P, e.T1);
                if (Vec3d.Distance(e.Curve.At(t0), v0.P) > tol || Vec3d.Distance(e.Curve.At(t1), v1.P) > tol) throw NotYet("a corner would leave the edge it is on");
                if (!(t1 - t0 > 1e-9 * (e.T1 - e.T0))) throw NotYet("an edge would shrink to nothing");
                return emap[e] = e.Part(t0, t1, v0, v1);
            }
            var asked = e;
            if (e.Curve != null && Shift(facesBy[e].Select(x => x.F)) is { Length: > 0 } by)
            {
                var from = new Vertex(e.V0.P + by);
                e = new Edge(e.Curve.Transformed(Mat4d.Translate(by)), e.T0, e.T1, from, ReferenceEquals(e.V0, e.V1) ? from : new Vertex(e.V1.P + by));
                facesBy[e] = facesBy[asked];
            }
            var beside = facesBy[e].Select(x => (S: Now(x.F), Uv: x.C.Pcurve.At(0.5 * (e.T0 + e.T1)))).ToList();
            bool Lies(Vec3d p) => beside.All(x => { var uv = x.S.Inverse(p, x.Uv); return Vec3d.Distance(x.S.At(uv.X, uv.Y), p) <= tol; });
            Edge? made = null;
            if (e.Curve is Line3)
            {
                double length = Vec3d.Distance(v0.P, v1.P);
                if (length <= tol) throw NotYet("an edge would shrink to nothing");
                var line = new Line3(v0.P, (v1.P - v0.P) / length);
                if (Lies(line.At(0.5 * length)) && Lies(line.At(0.25 * length))) made = new Edge(line, 0, length, v0, v1);
            }
            else if (e.Curve is Ellipse3 old && Math.Abs(old.A.Length - old.B.Length) <= 1e-9 * old.A.Length && Math.Abs(Vec3d.Dot(old.A, old.B)) <= 1e-9 * old.A.LengthSquared)
                made = StillRound(e, old, v0, v1, Lies);
            made ??= SeamEdge(e, v0, v1) ?? Between(e, v0, v1, Lies);
            // An edge that now runs the other way between its corners than it did has been through nothing on the
            // way: the face beside it has shrunk away and come out on the other side, and the make-up is not the
            // body's any more, though every corner and edge was found. (An igloo's entrance, its ceiling 55 up and
            // the dome beginning at 40, hollowed with a wall of 15.5: the ceiling's inside is at 39.5, below the
            // dome, but the dome's ball goes on below where the dome ends, and the ceiling's edge on it was found
            // there, half a millimetre down the wrong half. The body that made was wrong by 0.005 mm³ and passed.)
            if (!ReferenceEquals(e.V0, e.V1) && made.Curve != null)
            {
                Vec3d was = e.V1.P - e.V0.P, now = made.V1.P - made.V0.P;
                Vec3d wasAlong = e.Curve!.Deriv(0.5 * (e.T0 + e.T1)), nowAlong = made.Curve.Deriv(0.5 * (made.T0 + made.T1));
                if (was.Length > tol && now.Length > tol && Vec3d.Dot(was, now) < 0 && Vec3d.Dot(wasAlong, nowAlong) < 0)
                    throw NotYet("an edge would turn round (the face beside it has shrunk to nothing and come out the other side)");
            }
            return emap[asked] = made;
        }

        // A round edge again: three points of the old circle, each moved onto the edge's faces; the new circle is the
        // one through them, turning the same way about the same kind of axis. Null when it is a circle no longer.
        Edge? StillRound(Edge e, Ellipse3 old, Vertex v0, Vertex v1, Func<Vec3d, bool> lies)
        {
            bool whole = ReferenceEquals(e.V0, e.V1);
            double sweep = e.T1 - e.T0;
            var three = new Vec3d[3];
            for (int i = 0; i < 3; i++)
            {
                double t = whole ? e.T0 + sweep * i / 3 : e.T0 + sweep * i / 2;
                var uvs = facesBy[e].Select(x => (Now(x.F), x.C.Pcurve.At(t))).ToList();
                if (!whole && i == 0 || whole && i == 0) { three[i] = v0.P; continue; }
                if (!whole && i == 2) { three[i] = v1.P; continue; }
                if (Onto(old.At(t), uvs) is not { } on) return null;
                three[i] = on;
            }
            Vec3d a = three[1] - three[0], b = three[2] - three[0], normal = Vec3d.Cross(a, b);
            if (normal.Length <= 1e-12 * (a.Length * b.Length + 1e-300)) return null;
            // The centre: equally far from all three, in their plane.
            var centre = three[0] + (Vec3d.Cross(normal, a) * b.LengthSquared + Vec3d.Cross(b, normal) * a.LengthSquared) / (2 * normal.LengthSquared);
            double radius = Vec3d.Distance(centre, three[0]);
            var axis = normal.Normalized();
            if (Vec3d.Dot(axis, Vec3d.Cross(old.A, old.B)) < 0) axis = -axis;
            var first = old.A - axis * Vec3d.Dot(old.A, axis);
            if (first.Length < 1e-9 * old.A.Length || radius <= tol) return null;
            first = first.Normalized();
            var circle = new Ellipse3(centre, first * radius, Vec3d.Cross(axis, first) * radius);
            // Its parameter is the angle from `first`: where the corners are now, counted on from where they were.
            double Angle(Vec3d p, double like) { var d = p - centre; double t = Math.Atan2(Vec3d.Dot(d, Vec3d.Cross(axis, first)), Vec3d.Dot(d, first)); return t + Math.Round((like - t) / MathX.TwoPi) * MathX.TwoPi; }
            double t0 = Angle(v0.P, e.T0), t1 = whole ? t0 + MathX.TwoPi : Angle(v1.P, e.T1);
            if (!(t1 - t0 > 1e-9) || Vec3d.Distance(circle.At(t0), v0.P) > tol || Vec3d.Distance(circle.At(t1), v1.P) > tol) return null;
            for (int i = 1; i < 8; i++)
                if (!lies(circle.At(t0 + (t1 - t0) * i / 8))) return null;
            return new Edge(circle, t0, t1, v0, v1);
        }

        // The same curve run the other way (its parameter negated).
        static Curve3? Backwards(Curve3 c) => c switch
        {
            Line3 l => new Line3(l.P, -l.D),
            Ellipse3 o => new Ellipse3(o.O, o.A, -o.B),
            BSpline3 b => new BSpline3(b.Degree, b.Knots.Reverse().Select(k => -k).ToArray(), b.Poles.Reverse().ToArray(), b.Weights?.Reverse().ToArray()),
            _ => null,
        };

        // An edge as the line in which its two faces now meet, from corner to corner (see the header).
        Edge Between(Edge e, Vertex v0, Vertex v1, Func<Vec3d, bool> lies)
        {
            bool whole = ReferenceEquals(e.V0, e.V1);
            if (!whole && Vec3d.Distance(v0.P, v1.P) <= tol) throw NotYet("an edge would shrink to nothing");
            var sides = facesBy[e];
            var two = sides.Select(x => Now(x.F)).Distinct(ReferenceEqualityComparer.Instance).Cast<Surface>().ToList();
            if (two.Count != 2) throw NotYet("a face's seam would no longer be one of its surface's own lines");
            double span = e.T1 - e.T0;
            // Where the old edge's middle and its first quarter are now, as nearly as can be said before the edge is
            // known: stepped onto both faces if that can be done, else left where they were. The middle tells the two
            // halves of a closed curve apart, the quarter the two ways round it.
            Vec3d Now2(double part)
            {
                var was = e.At(e.T0 + part * span);
                return Onto(was, sides.Select(x => (Now(x.F), x.C.Pcurve.At(e.T0 + part * span))).ToList()) ?? was;
            }
            Vec3d guide = Now2(0.5), quarter = Now2(0.25);
            bool Good(Edge made)
            {
                Vec3d before = made.At(made.T0), step = Vec3d.Zero;
                for (int i = 1; i <= 16; i++)
                {
                    var at = made.At(made.T0 + (made.T1 - made.T0) * i / 16);
                    if (i < 16 && !lies(at)) return false;
                    // (And it does not double back on itself: no sixteenth of it runs against the one before.)
                    var next = at - before;
                    if (!whole && step.Length > tol && next.Length > tol && Vec3d.Dot(step, next) < -0.5 * step.Length * next.Length) return false;
                    before = at; step = next;
                }
                return Vec3d.Distance(made.At(made.T0), v0.P) <= tol && Vec3d.Distance(made.At(made.T1), v1.P) <= tol;
            }

            // Of the curves the two surfaces meet in, the stretch from corner to corner that lies nearest to where
            // the old edge's middle and first quarter now are; either way along each curve. A curve that closes on
            // itself (not a circle or an ellipse, whose parameter goes on round) is first made to begin at the
            // first corner, so that a stretch across the place it happened to begin at can be told as well, and an
            // edge that goes all the way round (v200).
            Edge? Chosen(List<Curve3> cuts)
            {
                Edge? best = null;
                double bestOff = double.MaxValue;
                foreach (var cut in cuts)
                    foreach (var way in new[] { cut, Backwards(cut) })
                    {
                        if (way == null) continue;
                        var curve = way;
                        double t0 = curve.ParamOf(v0.P, double.NaN);
                        if (Vec3d.Distance(curve.At(t0), v0.P) > tol) continue;
                        double t1;
                        if (curve is Ellipse3)
                        {
                            t1 = whole ? t0 + MathX.TwoPi : curve.ParamOf(v1.P, t0);
                            while (t1 <= t0 + 1e-12) t1 += MathX.TwoPi;
                            while (t1 > t0 + MathX.TwoPi + 1e-12) t1 -= MathX.TwoPi;
                        }
                        else if (curve is BSpline3 { ComesRound: true } round)
                        {
                            if (round.BeginningAt(t0) is not { } again) continue;
                            curve = again;
                            t0 = again.First;
                            t1 = whole ? again.Last : again.ParamOf(v1.P, 0.5 * (again.First + again.Last));
                            if (!(t1 > t0)) continue;
                        }
                        else
                        {
                            if (whole) continue;
                            t1 = curve.ParamOf(v1.P, t0);
                            if (!(t1 > t0)) continue;
                        }
                        if (Vec3d.Distance(curve.At(t1), v1.P) > tol) continue;
                        var made = new Edge(curve, t0, t1, v0, v1);
                        double off = Vec3d.Distance(made.At(0.5 * (t0 + t1)), guide) + Vec3d.Distance(made.At(0.75 * t0 + 0.25 * t1), quarter);
                        if (off < bestOff && Good(made)) { best = made; bestOff = off; }
                    }
                return best;
            }

            // One of the two flat: the cut of the other by its plane. Or one of them made of straight lines (the side of an
            // extruded spline moved in, a leaning wall) and the other round: the cut each line makes, by formula (v198;
            // followed point by point instead, such a curve wants thousands of points before a spline through them
            // lies as close to both faces as an edge must, and was given up).
            var flat = two[0] as PlaneSurface ?? two[1] as PlaneSurface;
            var lined = flat == null ? two.FirstOrDefault(x => Ruled.Has(x)) : null;
            if (flat != null || lined != null)
            {
                var other = lined ?? (ReferenceEquals(two[0], flat) ? two[1] : two[0]);
                // The stretch of that surface to look at: about where its face was and where the corners are now.
                var side = sides.First(x => ReferenceEquals(Now(x.F), other));
                double uLow = double.MaxValue, uHigh = double.MinValue, vLow = double.MaxValue, vHigh = double.MinValue;
                void Reach(Vec2d uv) { uLow = Math.Min(uLow, uv.X); uHigh = Math.Max(uHigh, uv.X); vLow = Math.Min(vLow, uv.Y); vHigh = Math.Max(vHigh, uv.Y); }
                foreach (var l in side.F.Loops)
                    foreach (var (a, b) in PlaneSplit.Polygon(l)) { Reach(a); Reach(b); }
                var hint = side.C.Pcurve.At(e.T0 + 0.5 * span);
                Reach(other.Inverse(v0.P, hint)); Reach(other.Inverse(v1.P, hint));
                double du = 0.5 * (uHigh - uLow) + 1e-3, dv = 0.5 * (vHigh - vLow) + 1e-3;
                List<Curve3> cuts = new();
                try
                {
                    if (flat != null)
                    {
                        var n = Vec3d.Cross(flat.X, flat.Y).Normalized();
                        cuts = Sections.Of(other, n, Vec3d.Dot(n, flat.O), uLow - du, uHigh + du, vLow - dv, vHigh + dv, tol: 0.1 * tol);
                        if (cuts.Count == 0 && other is OffsetSurface) cuts = Ruled.PlaneSections(other, n, Vec3d.Dot(n, flat.O), uLow - du, uHigh + du, vLow - dv, vHigh + dv, 0.1 * tol) ?? cuts;
                    }
                    else
                    {
                        var round = ReferenceEquals(two[0], other) ? two[1] : two[0];
                        cuts = round switch
                        {
                            CylinderSurface or ConeSurface or SphereSurface => Ruled.SquareSections(other, round, uLow - du, uHigh + du, vLow - dv, vHigh + dv, 0.1 * tol),
                            TorusSurface => Ruled.PolySections(other, round, uLow - du, uHigh + du, vLow - dv, vHigh + dv, 0.1 * tol, null),
                            _ => null,
                        } ?? cuts;
                    }
                }
                catch (KernelException) { cuts = new(); }
                if (Chosen(cuts) is { } best) return best;
            }

            // Otherwise: points of the old edge, each stepped onto both faces. The points are taken between the
            // places on the old edge that are nearest to the corners as they are now, not between its old ends:
            // where the edge has become shorter (the inside of a hollowed body: every edge ends short of where it
            // did by about the wall), points taken from its old ends on would come to lie beyond the new corners,
            // and a curve through them would set off backwards from its corner and turn round.
            // (Unless stepping the old ends themselves brings them nearer to the new corners than stepping those
            // nearest places does. The inside of a round all but as wide as the wall: an arc of 26.73 has become
            // one of 0.03, close by the old arc's own middle point, from where every place on the old arc is as
            // near as every other. "The nearest" was then anywhere, the points taken from there began on the
            // far side of the corner, and the edge set off backwards after all: a hook 0.012 long on an edge
            // 0.047 long, lying on both faces all the way, so that nothing found fault with it until the body
            // was drawn and its mesh did not close.)
            const int pieces = 16;
            double from = e.T0, to = e.T1;
            if (!whole)
            {
                double a = e.Curve!.ParamOf(v0.P, e.T0), b = e.Curve.ParamOf(v1.P, e.T1);
                if (b - a > 1e-6 * span && Math.Abs(a - e.T0) < span && Math.Abs(b - e.T1) < span)
                {
                    double Off(double t0, double t1)
                    {
                        Vec3d Stepped(double t) { var was = e.Curve!.At(t); double hint = Math.Clamp(t, e.T0, e.T1); return Onto(was, sides.Select(x => (Now(x.F), x.C.Pcurve.At(hint))).ToList()) ?? was; }
                        return Vec3d.Distance(Stepped(t0), v0.P) + Vec3d.Distance(Stepped(t1), v1.P);
                    }
                    if (Off(a, b) <= Off(e.T0, e.T1)) { from = a; to = b; }
                }
            }
            var points = new List<Vec3d> { v0.P };
            for (int i = 1; i < pieces; i++)
            {
                double t = from + (to - from) * i / pieces, hint = Math.Clamp(t, e.T0, e.T1);
                if (Onto(e.Curve!.At(t), sides.Select(x => (Now(x.F), x.C.Pcurve.At(hint))).ToList()) is not { } stepped) { points.Clear(); break; }
                points.Add(stepped);
            }
            if (points.Count > 0) points.Add(v1.P);
            // The points have to run from the one corner to the other without turning back. Where they do not (or
            // one could not be stepped onto the faces at all), stepping from the old edge has not found the new
            // one: it is too far off, or too small beside how far it has moved. Then the new edge is followed
            // on the faces themselves, from its first corner to its second (see Traced).
            bool Run(List<Vec3d> p)
            {
                if (p.Count < 3) return false;
                for (int i = 1; i + 1 < p.Count; i++)
                {
                    Vec3d back = p[i] - p[i - 1], on = p[i + 1] - p[i];
                    if (!(back.Length > tol) || !(on.Length > tol) || Vec3d.Dot(back, on) < -0.5 * back.Length * on.Length) return false;
                }
                return true;
            }
            if (!whole && !Run(points)) points = Traced(e, v0, v1, sides, two) ?? (points.Count > 0 ? points : throw NotYet("an edge would come apart (its two faces no longer meet all along it)"));
            else if (points.Count == 0) throw NotYet("an edge would come apart (its two faces no longer meet all along it)");
            Edge? simple = null;
            if (!whole && StepSolid.StraightThrough(points, 0.1 * tol)) simple = new Edge(new Line3(v0.P, (v1.P - v0.P).Normalized()), 0, Vec3d.Distance(v0.P, v1.P), v0, v1);
            else if (StepSolid.CircleThrough(points, whole, 0.1 * tol) is { } arc) simple = new Edge(arc.Circle, 0, arc.Sweep, v0, v1);
            else if (StepSolid.EllipseThrough(points, whole, 0.1 * tol) is { } oval) simple = new Edge(oval.Ellipse, 0, oval.Sweep, v0, v1);
            if (simple != null && Good(simple)) return simple;

            // A smooth spline through the points, each piece leaving and arriving along the direction both faces share
            // there; where it strays from the faces half way between two points, the true point there is added.
            var on = two;
            for (int round = 0; round < 14; round++)
            {
                if (points.Count > 2000) break;
                var dirs = StepSolid.Directions(points, on, whole);
                var knots = new List<double> { 0, 0, 0, 0 };
                var poles = new List<Vec3d> { points[0] };
                double length = 0;
                for (int i = 1; i < points.Count; i++)
                {
                    double h = Vec3d.Distance(points[i - 1], points[i]);
                    length += h;
                    poles.Add(points[i - 1] + dirs[i - 1] * (h / 3)); poles.Add(points[i] - dirs[i] * (h / 3)); poles.Add(points[i]);
                    for (int k = 0; k < (i == points.Count - 1 ? 4 : 3); k++) knots.Add(length);
                }
                if (!(length > 0)) break;
                var spline = new BSpline3(3, knots.ToArray(), poles.ToArray());
                var more = new List<(int At, Vec3d Point)>();
                double at = 0;
                bool lost = false;
                for (int i = 1; i < points.Count; i++)
                {
                    double h = Vec3d.Distance(points[i - 1], points[i]);
                    // (Looked at a quarter and three quarters of the way as well as half way: where the faces' bend
                    // changes at a stroke part way along a piece, a knot of a spline side, the piece is furthest
                    // off to one side of its middle and may be right at the middle itself.)
                    (double Off, Vec3d Point)? worst = null;
                    foreach (double part in new[] { 0.5, 0.25, 0.75 })
                    {
                        var guess = spline.At(at + part * h);
                        if (Onto(guess, on.Select(x => (x, new Vec2d(double.NaN, double.NaN))).ToList()) is not { } exact) { lost = true; break; }
                        double off = Vec3d.Distance(exact, guess);
                        if (off > 0.2 * tol && (worst == null || off > worst.Value.Off)) worst = (off, exact);
                    }
                    if (lost) break;
                    if (worst is { } add) more.Add((i, add.Point));
                    at += h;
                }
                if (lost) break;
                if (more.Count == 0)
                {
                    var made = new Edge(spline, 0, length, v0, v1);
                    if (Good(made)) return made;
                    break;
                }
                for (int m = more.Count - 1; m >= 0; m--) points.Insert(more[m].At, more[m].Point);
            }
            // Not followed that way. Where one of the two is a cylinder or a cone, the curve it meets a round face
            // in can be had along its own straight lines, by formula at each line (Ruled, as for a spline side),
            // and the edge is the stretch of it between the corners (v200). A ring joined onto a cup off to one
            // side, the cup hollowed: where the ring only just comes out of the cup's side the two insides meet
            // at next to no angle, points stepped onto both land a little here and a little there, and no number
            // of them made a curve that lay as close to both as an edge must.
            if (two.FirstOrDefault(x => x is CylinderSurface or ConeSurface) is { } straight)
            {
                var other = ReferenceEquals(two[0], straight) ? two[1] : two[0];
                var side = sides.First(x => ReferenceEquals(Now(x.F), straight));
                // The stretch of the cylinder or cone to look at: two turns about the old edge's middle (so that
                // a curve is whole in it wherever round the face it lies), and along it as far as the face went
                // and the corners now are, and half as far again.
                double about = side.C.Pcurve.At(e.T0 + 0.5 * span).X, vLow = double.MaxValue, vHigh = double.MinValue;
                foreach (var l in side.F.Loops)
                    foreach (var (a, b) in PlaneSplit.Polygon(l)) { vLow = Math.Min(vLow, Math.Min(a.Y, b.Y)); vHigh = Math.Max(vHigh, Math.Max(a.Y, b.Y)); }
                foreach (var corner in new[] { v0.P, v1.P }) { double v = straight.Inverse(corner, new Vec2d(about, 0.5 * (vLow + vHigh))).Y; vLow = Math.Min(vLow, v); vHigh = Math.Max(vHigh, v); }
                double dv = 0.5 * (vHigh - vLow) + 1e-3;
                List<Curve3>? cuts = null;
                try
                {
                    cuts = other switch
                    {
                        TorusSurface => Ruled.PolySections(straight, other, about - MathX.TwoPi, about + MathX.TwoPi, vLow - dv, vHigh + dv, 0.1 * tol, null),
                        CylinderSurface or ConeSurface or SphereSurface => Ruled.SquareSections(straight, other, about - MathX.TwoPi, about + MathX.TwoPi, vLow - dv, vHigh + dv, 0.1 * tol),
                        _ => null,
                    };
                }
                catch (KernelException) { }
                if (cuts != null && Chosen(cuts) is { } along) return along;
            }
            throw NotYet("an edge would become a curve that could not be followed");
        }

        // The line in which an edge's two faces now meet, followed from its first corner to its second: a step
        // along the direction the two faces share (square to both their normals), then back onto both, and so on
        // until the second corner is a step away. Which of the two ways along that line to set off is the way
        // the old edge set off from its first corner between the old faces. Null where it cannot be followed
        // (the faces only touch there, or the second corner is not come to).
        List<Vec3d>? Traced(Edge e, Vertex v0, Vertex v1, List<(Face F, Coedge C)> sides, List<Surface> two)
        {
            double chord = Vec3d.Distance(v0.P, v1.P);
            if (!(chord > tol)) return null;
            static Vec3d Shared(Surface a, Surface b, Vec3d p)
            {
                var ua = a.Inverse(p, new Vec2d(double.NaN, double.NaN)); var ub = b.Inverse(p, new Vec2d(double.NaN, double.NaN));
                var d = Vec3d.Cross(a.Normal(ua.X, ua.Y), b.Normal(ub.X, ub.Y));
                return d.Length > 1e-9 ? d.Normalized() : Vec3d.Zero;
            }
            // (The old faces in the same order as the new ones: each new surface is its old face's, moved.)
            var first = sides.First(x => ReferenceEquals(Now(x.F), two[0])).F.Surface; var second = sides.First(x => ReferenceEquals(Now(x.F), two[1])).F.Surface;
            var set = e.Curve!.Deriv(e.T0);
            double way = Vec3d.Dot(set, Shared(first, second, e.V0.P));
            if (Math.Abs(way) < 1e-6 * set.Length) return null;
            way = Math.Sign(way);
            var on = two.Select(x => (x, new Vec2d(double.NaN, double.NaN))).ToList();
            var points = new List<Vec3d> { v0.P };
            double step = chord / 12;
            var p = v0.P;
            for (int i = 0; i < 2000; i++)
            {
                var d = Shared(two[0], two[1], p) * way;
                if (d.Length < 0.5) return null;
                // (Near enough, and ahead: the last step is to the corner itself.)
                var left = v1.P - p;
                if (points.Count > 1 && left.Length <= 1.5 * step && Vec3d.Dot(left, d) > 0) { points.Add(v1.P); return points; }
                if (Onto(p + d * step, on) is not { } next) return null;
                // Where the line bends more than a sixth of a turn in one step, the step is halved and taken again.
                var after = Shared(two[0], two[1], next) * way;
                if (Vec3d.Dot(d, after) < 0.5 && step > 1e-3 * chord) { step /= 2; continue; }
                points.Add(next);
                p = next;
            }
            return null;
        }

        var solids = new List<Solid>();
        foreach (var solid in shape.Solids)
            solids.Add(new Solid(solid.Faces.Where(f => !away.Contains(f)).Select(f =>
            {
                var s = Now(f);
                // (A face that stays, all of whose edges stay, is the face it was.)
                if (!Moved(f) && f.Loops.All(l => l.Coedges.All(c => !shut.Contains(c.Edge) && ReferenceEquals(E(c.Edge), c.Edge))))
                {
                    if (became != null) became[f] = f;
                    return f;
                }
                // (An edge that has closed up to a point is no longer part of the outline; an outline cannot be
                // left with nothing.)
                var loops = f.Loops.Select(l => l.Coedges.Where(c => !shut.Contains(c.Edge)).ToList()).ToList();
                if (loops.Any(l => l.Count == 0)) throw NotYet("a round that would shrink to nothing is all there is round a face's outline");
                // (A pole edge is then drawn between its neighbours as they now are: see Booleans.PolesJoined.)
                var face = new Face(s, f.Sense, loops.Select(l => new Loop(Booleans.PolesJoined(s, l.Select(c =>
                {
                    var e = E(c.Edge);
                    // A point edge (a pole, a cone's tip) keeps its trace for now: the surface's (u, v) are as they
                    // were. (Not always where its neighbours now arrive and leave: that is put right below.)
                    // So does an edge that has not changed, on a face that has not.
                    if (e.IsDegenerate || (!Moved(f) && ReferenceEquals(e, c.Edge))) return new Coedge(e, c.Forward, c.Pcurve);
                    // (The second long side of a round that has gone may have run the other way to the first.)
                    bool forward = follows.TryGetValue(c.Edge, out var led) && led.Opposite ? !c.Forward : c.Forward;
                    double middle = 0.5 * (e.T0 + e.T1);
                    var uv = s.Inverse(e.At(middle), c.Pcurve.At(0.5 * (c.Edge.T0 + c.Edge.T1)));
                    return new Coedge(e, forward, PlaneSplit.Pcurve(s, e.Curve!, e.T0, e.T1, uv));
                }).ToList()))));
                if (became != null) became[f] = face;
                return face;
            })));
        var result = new BrepShape(k, solids);
        if (BrepKernel.Problem(result) is { } problem) throw NotYet($"the body would not come out right ({problem})");
        // Within each face the outlines must still lie clear of each other: a hole (or a boss's foot) that has grown
        // past the face's outer edge, or into another hole, is a change of make-up as well.
        foreach (var f in result.Faces)
        {
            if (f.Loops.Count < 2) continue;
            var outlines = f.Loops.Select(PlaneSplit.Polygon).ToList();
            for (int i = 1; i < outlines.Count; i++)
                foreach (var (a, _) in outlines[i])
                {
                    if (!PlaneSplit.Inside(outlines[0], a)) throw NotYet("a hole or a foot would reach past the edge of its face");
                    for (int j = 1; j < outlines.Count; j++)
                        if (j != i && PlaneSplit.Inside(outlines[j], a)) throw NotYet("two holes in one face would run into each other");
                }
        }
        if (PassThrough(k, result)) throw NotYet("faces that did not touch before would pass through each other");
        return result;
    }

    /// <summary>
    /// Whether two faces of a body that share no corner pass through each other (a boss's wall moved out through
    /// the side of the plate it stands on, a pocket's floor moved down through the bottom). Looked for on the
    /// display mesh: a side of a triangle of the one face passing cleanly through a triangle of the other. A
    /// mesh only follows the faces to within its fineness, so faces that pass through each other by less than
    /// that can be missed; none that keep clear of each other by more are reported.
    /// </summary>
    /// <param name="everywhere">Also look within one face and between faces that share a corner (a loft bent back
    /// through itself has few faces, all of which share corners): any two triangles of the mesh that have no
    /// point in common.</param>
    internal static bool PassThrough(BrepKernel k, BrepShape shape, bool everywhere = false)
    {
        var faces = shape.Faces.ToList();
        var mesh = k.MeshToJudge(shape, TessellationOptions.Default);
        // Which faces share a corner (those may meet, along their edges).
        var corners = faces.Select(f => f.Loops.SelectMany(l => l.Coedges).Select(c => c.Start).ToHashSet<object>(ReferenceEqualityComparer.Instance)).ToList();
        int count = mesh.Indices.Count / 3;
        if (mesh.TriangleFace.Count != count) return false;
        var lows = new Vec3d[count];
        var highs = new Vec3d[count];
        for (int t = 0; t < count; t++)
        {
            Vec3d a = mesh.Positions[mesh.Indices[3 * t]], b = mesh.Positions[mesh.Indices[3 * t + 1]], c = mesh.Positions[mesh.Indices[3 * t + 2]];
            lows[t] = new Vec3d(Math.Min(a.X, Math.Min(b.X, c.X)), Math.Min(a.Y, Math.Min(b.Y, c.Y)), Math.Min(a.Z, Math.Min(b.Z, c.Z)));
            highs[t] = new Vec3d(Math.Max(a.X, Math.Max(b.X, c.X)), Math.Max(a.Y, Math.Max(b.Y, c.Y)), Math.Max(a.Z, Math.Max(b.Z, c.Z)));
        }
        // A side p-q passing through the triangle a, b, c, well inside both.
        static bool Through(Vec3d p, Vec3d q, Vec3d a, Vec3d b, Vec3d c)
        {
            Vec3d d = q - p, e1 = b - a, e2 = c - a, h = Vec3d.Cross(d, e2);
            double det = Vec3d.Dot(e1, h);
            if (Math.Abs(det) < 1e-12 * d.Length * e1.Length * e2.Length) return false;
            var s = p - a;
            double u = Vec3d.Dot(s, h) / det;
            var w = Vec3d.Cross(s, e1);
            double v = Vec3d.Dot(d, w) / det, t = Vec3d.Dot(e2, w) / det;
            const double clear = 1e-3;
            return u > clear && v > clear && u + v < 1 - clear && t > clear && t < 1 - clear;
        }
        // Every two triangles whose boxes overlap, found by sorting the triangles into the cells of a grid a little
        // coarser than the triangles themselves: only triangles that share a cell are held against each other.
        // (Each against every other is two thousand million pairs for a coil of five turns, most of a minute.) A
        // pair that shares several cells is looked at in the first of them only.
        Vec3d least = lows.Aggregate(new Vec3d(double.MaxValue, double.MaxValue, double.MaxValue), (m, p) => new Vec3d(Math.Min(m.X, p.X), Math.Min(m.Y, p.Y), Math.Min(m.Z, p.Z)));
        double extent = 0;
        for (int t = 0; t < count; t++) extent += Math.Max(highs[t].X - lows[t].X, Math.Max(highs[t].Y - lows[t].Y, highs[t].Z - lows[t].Z));
        double cell = Math.Max(2 * extent / Math.Max(count, 1), 1e-9);
        (int, int, int) Cell(Vec3d p) => ((int)Math.Floor((p.X - least.X) / cell), (int)Math.Floor((p.Y - least.Y) / cell), (int)Math.Floor((p.Z - least.Z) / cell));
        var first = new (int X, int Y, int Z)[count];
        var cells = new Dictionary<(int, int, int), List<int>>();
        for (int t = 0; t < count; t++)
        {
            var (x0, y0, z0) = Cell(lows[t]); var (x1, y1, z1) = Cell(highs[t]);
            first[t] = (x0, y0, z0);
            // (A triangle far larger than the rest would fill thousands of cells: such a one is kept apart and held against every other.)
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 512) { first[t] = (int.MinValue, 0, 0); continue; }
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                    for (int z = z0; z <= z1; z++)
                    {
                        if (!cells.TryGetValue((x, y, z), out var list)) cells[(x, y, z)] = list = new List<int>();
                        list.Add(t);
                    }
        }
        var large = Enumerable.Range(0, count).Where(t => first[t].X == int.MinValue).ToList();
        bool Pair(int i, int j)
        {
            int fi = mesh.TriangleFace[i], fj = mesh.TriangleFace[j];
            if (fi < 0 || fi >= faces.Count || (fj == fi && !everywhere) || fj < 0 || fj >= faces.Count) return false;
            if (lows[i].X > highs[j].X || lows[j].X > highs[i].X || lows[i].Y > highs[j].Y || lows[j].Y > highs[i].Y || lows[i].Z > highs[j].Z || lows[j].Z > highs[i].Z) return false;
            if (!everywhere && corners[fi].Overlaps(corners[fj])) return false;
            Vec3d a0 = mesh.Positions[mesh.Indices[3 * i]], a1 = mesh.Positions[mesh.Indices[3 * i + 1]], a2 = mesh.Positions[mesh.Indices[3 * i + 2]];
            Vec3d b0 = mesh.Positions[mesh.Indices[3 * j]], b1 = mesh.Positions[mesh.Indices[3 * j + 1]], b2 = mesh.Positions[mesh.Indices[3 * j + 2]];
            // (Neighbours in the mesh, which share a point, meet there and nowhere else.)
            if (everywhere && (a0 == b0 || a0 == b1 || a0 == b2 || a1 == b0 || a1 == b1 || a1 == b2 || a2 == b0 || a2 == b1 || a2 == b2)) return false;
            return Through(a0, a1, b0, b1, b2) || Through(a1, a2, b0, b1, b2) || Through(a2, a0, b0, b1, b2)
                || Through(b0, b1, a0, a1, a2) || Through(b1, b2, a0, a1, a2) || Through(b2, b0, a0, a1, a2);
        }
        foreach (var (key, list) in cells)
            for (int a = 0; a < list.Count; a++)
                for (int b = a + 1; b < list.Count; b++)
                {
                    int i = list[a], j = list[b];
                    // The first cell the two share: the larger of where each starts, each way.
                    if (key != (Math.Max(first[i].X, first[j].X), Math.Max(first[i].Y, first[j].Y), Math.Max(first[i].Z, first[j].Z))) continue;
                    if (Pair(i, j)) return true;
                }
        foreach (int i in large)
            for (int j = 0; j < count; j++)
                if (j != i && (first[j].X != int.MinValue || j > i) && Pair(i, j)) return true;
        return false;
    }

    /// <summary>The three eigenvalues and (in columns) eigenvectors of a symmetric 3 by 3 matrix, by Jacobi's rotations.</summary>
    private static (double[] Values, double[,] Vectors) Eigen(double[,] m)
    {
        var a = (double[,])m.Clone();
        var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int sweep = 0; sweep < 50; sweep++)
        {
            double off = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
            if (off < 1e-300) break;
            for (int p = 0; p < 2; p++)
                for (int q = p + 1; q < 3; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-300) continue;
                    double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    if (theta == 0) t = 1;
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int i = 0; i < 3; i++)
                    {
                        double ip = a[i, p], iq = a[i, q];
                        a[i, p] = c * ip - s * iq; a[i, q] = s * ip + c * iq;
                    }
                    for (int i = 0; i < 3; i++)
                    {
                        double pi = a[p, i], qi = a[q, i];
                        a[p, i] = c * pi - s * qi; a[q, i] = s * pi + c * qi;
                    }
                    for (int i = 0; i < 3; i++)
                    {
                        double ip = v[i, p], iq = v[i, q];
                        v[i, p] = c * ip - s * iq; v[i, q] = s * ip + c * iq;
                    }
                }
        }
        return (new[] { a[0, 0], a[1, 1], a[2, 2] }, v);
    }
}
