using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// Splitting a shape with a plane.
//
// The steps, each on exact geometry:
//
//  1. Edges. Every edge is cut where it passes through the plane. Both faces at the edge get the same pieces, so
//     they stay joined.
//  2. Faces. On each face the plane leaves cut curves (Sections). Each is trimmed to the stretches inside the face,
//     which run from one boundary point on the plane to the next (or close on themselves inside the face).
//  3. The face's boundary pieces and its cut stretches are a map drawn in the face's (u, v) plane. Walking round
//     every region of that map, always taking the sharpest turn that keeps the region on the left, gives the loops
//     of the pieces the face falls into. Each piece lies wholly on one side of the plane.
//  4. Caps. The cut edges of all faces together outline the section of the solid in the plane. They are chained
//     into loops, the loops sorted into outlines and holes, and each outline becomes a flat face: once facing one
//     way to close the part below the plane, once the other way to close the part above.
//  5. The faces of each side are grouped into solids.
//
// Because a closed surface is cut open along its seam and a pole is a side of the (u, v) rectangle, every face is an
// ordinary flat region in (u, v), whatever its surface, and step 3 needs no special cases for cylinders or spheres.
//
// What is not handled is refused with a KernelException rather than guessed at: the plane lying in one of the body's
// own faces, touching an edge or a surface without crossing it, and the slanted cuts Sections does not know.

/// <summary>Cuts a shape into the part on the plane's normal side and the part on the other side.</summary>
internal static class PlaneSplit
{
    private static KernelException NotYet(string what) => new($"The Tarazed kernel cannot split here yet: {what}.");

    /// <summary>A piece of an edge and its side of the plane: +1, −1, or 0 when it lies in the plane.</summary>
    private sealed record Piece(Edge Edge, int Side);

    /// <summary>A corner of the map: a vertex at one place in the face's (u, v) plane, and the pieces that leave it.</summary>
    internal sealed class Node
    {
        public required Vertex V; public required Vec2d Uv;
        public readonly List<Half> Out = new();
    }

    /// <summary>One direction along a piece of the map. Boundary pieces have one (the face on its left), cut stretches two.</summary>
    internal sealed class Half
    {
        public required Edge E; public required bool Forward; public required Curve2 Pc;
        public required Node From, To;
        public int Side; public bool Cut; public bool Used;
        public double TStart => Forward ? E.T0 : E.T1;
        public double TEnd => Forward ? E.T1 : E.T0;
        /// <summary>Direction of travel in (u, v) at the start and at the end.</summary>
        public Vec2d DirStart => Dir(TStart, TEnd);
        public Vec2d DirEnd => Dir(TEnd, TStart);
        private Vec2d Dir(double t, double other)
        {
            var d = Pc.Deriv(t) * (Forward ? 1 : -1);
            if (d.LengthSquared > 1e-24) return d;
            // No direction at this very point: use the chord to a point a little further on.
            double t2 = t + (other - t) * 1e-3;
            return (Pc.At(t2) - Pc.At(t)) * (t == TStart ? 1 : -1);
        }

        /// <summary>How far the piece reaches from its start in (u, v).</summary>
        public double Span { get { var a = Pc.At(TStart); return Math.Max(Vec2d.Distance(a, Pc.At(TEnd)), Vec2d.Distance(a, Pc.At(0.5 * (TStart + TEnd)))); } }
        /// <summary>From the start to the point about <paramref name="reach"/> further on: the way it leaves, with its bend in it.</summary>
        public Vec2d Leaving(double reach) => Chord(TStart, TEnd, reach);
        /// <summary>From the point about <paramref name="reach"/> before the end to the end: the way it arrives.</summary>
        public Vec2d Arriving(double reach) => -Chord(TEnd, TStart, reach);
        private Vec2d Chord(double t, double other, double reach)
        {
            var at = Pc.At(t);
            double speed = Pc.Deriv(t).Length * Math.Abs(other - t);
            double f = speed > 0 ? Math.Min(0.25, reach / speed) : 1e-3;
            var p = Pc.At(t + (other - t) * f);
            double got = Vec2d.Distance(p, at);
            if (got > 0) { f = Math.Min(0.25, f * reach / got); p = Pc.At(t + (other - t) * f); }
            return p - at;
        }
    }

    public static (List<Solid> Positive, List<Solid> Negative) Run(BrepShape shape, Vec3d normal, double offset)
    {
        Vec3d n = normal.Normalized(); double d = offset;
        double size = Math.Max(1, Bounds.Of(shape).Diagonal), tol = 1e-8 * size;
        double Height(Vec3d p) => Vec3d.Dot(n, p) - d;
        int SideOf(double h) => h > tol ? 1 : h < -tol ? -1 : 0;

        // ---- 1. edges ----
        var pieces = new Dictionary<Edge, List<Piece>>(ReferenceEqualityComparer.Instance);
        List<Piece> PiecesOf(Edge e)
        {
            if (pieces.TryGetValue(e, out var done)) return done;
            var list = new List<Piece>();
            if (e.IsDegenerate) { list.Add(new Piece(e, SideOf(Height(e.V0.P)))); return pieces[e] = list; }
            // An edge lying in the plane is not cut by it (and searching it for crossings would find rounding noise).
            if (Enumerable.Range(0, 9).All(k => SideOf(Height(e.Curve!.At(e.T0 + (e.T1 - e.T0) * k / 8))) == 0)) { list.Add(new Piece(e, 0)); return pieces[e] = list; }
            var cuts = new List<double>();
            foreach (double t in e.Curve!.PlaneRoots(n, d, e.T0, e.T1))
            {
                var p = e.Curve.At(t);
                // A crossing at an end is that end's vertex being in the plane, not a new point.
                if (Vec3d.Distance(p, e.V0.P) <= 4 * tol || Vec3d.Distance(p, e.V1.P) <= 4 * tol) continue;
                if (cuts.Count > 0 && Vec3d.Distance(p, e.Curve.At(cuts[^1])) <= 4 * tol) throw NotYet("the plane touches an edge without crossing it");
                var dir = e.Curve.Deriv(t);
                if (Math.Abs(Vec3d.Dot(n, dir)) <= 1e-7 * dir.Length) throw NotYet("the plane touches an edge without crossing it");
                cuts.Add(t);
            }
            var ts = new List<double> { e.T0 }; ts.AddRange(cuts); ts.Add(e.T1);
            var vs = new List<Vertex> { e.V0 }; vs.AddRange(cuts.Select(t => new Vertex(e.Curve.At(t)))); vs.Add(e.V1);
            for (int i = 0; i + 1 < ts.Count; i++)
            {
                // The side of a piece is that of its middle; a piece in the plane has every point in it.
                int side = SideOf(Height(e.Curve.At(0.5 * (ts[i] + ts[i + 1]))));
                if (side == 0)
                    for (int k = 1; k < 8; k++)
                        if (SideOf(Height(e.Curve.At(ts[i] + (ts[i + 1] - ts[i]) * k / 8))) != 0) throw NotYet("the plane touches an edge without crossing it");
                list.Add(new Piece(cuts.Count == 0 ? e : e.Part(ts[i], ts[i + 1], vs[i], vs[i + 1]), side));
            }
            return pieces[e] = list;
        }

        // ---- 2. and 3. faces ----
        var positive = new List<Face>(); var negative = new List<Face>();
        // Edges in the plane (cut stretches, and edges that lay there already) and which sides have a face on them.
        var inPlane = new Dictionary<Edge, (bool Above, bool Below)>(ReferenceEqualityComparer.Instance);

        foreach (var face in shape.Faces)
        {
            var s = face.Surface;
            var nodes = new List<Node>();
            Node NodeAt(Vertex v, Vec2d uv)
            {
                foreach (var x in nodes)
                    if (ReferenceEquals(x.V, v) && Vec2d.Distance(x.Uv, uv) <= 1e-7 * (1 + uv.Length)) return x;
                var made = new Node { V = v, Uv = uv };
                nodes.Add(made);
                return made;
            }
            var halves = new List<Half>();
            Half Add(Edge e, bool forward, Curve2 pc, int side, bool cut)
            {
                var h = new Half
                {
                    E = e, Forward = forward, Pc = pc, Side = side, Cut = cut,
                    From = NodeAt(forward ? e.V0 : e.V1, pc.At(forward ? e.T0 : e.T1)), To = NodeAt(forward ? e.V1 : e.V0, pc.At(forward ? e.T1 : e.T0)),
                };
                h.From.Out.Add(h); halves.Add(h);
                return h;
            }
            // (With every pole edge drawn between its neighbours on the face's map, and one put in where a loop
            // comes to a pole without one: the walk round the face cannot get past a pole otherwise. Bodies this
            // kernel makes have them right; a body read from a file may not. See Booleans.PolesJoined.)
            foreach (var loop in face.Loops)
                foreach (var c in Booleans.PolesJoined(s, loop.Coedges.ToList(), fill: true))
                {
                    var ps = PiecesOf(c.Edge);
                    foreach (var p in c.Forward ? ps : Enumerable.Reverse(ps)) Add(p.Edge, c.Forward, c.Pcurve, p.Side, false);
                }

            bool above = halves.Any(h => h.Side > 0), below = halves.Any(h => h.Side < 0);
            bool touches = halves.Any(h => h.Side == 0) || nodes.Any(x => SideOf(Height(x.V.P)) == 0);

            // The face's region in (u, v), as a polygon, for "is this point inside the face".
            var polygon = Polygon(halves);
            double uLo = polygon.Min(x => x.A.X), uHi = polygon.Max(x => x.A.X), vLo = polygon.Min(x => x.A.Y), vHi = polygon.Max(x => x.A.Y);
            var centre = new Vec2d(0.5 * (uLo + uHi), 0.5 * (vLo + vHi));

            if (s is PlaneSurface flat)
            {
                // A face lying in the plane is not cut. The body is behind it, so it stays with the part on that
                // side; its edges count as lying in the plane with that part beside them.
                var fn = Vec3d.Cross(flat.X, flat.Y).Normalized();
                if (Math.Abs(Math.Abs(Vec3d.Dot(fn, n)) - 1) <= 1e-12 && Math.Abs(Height(flat.O)) <= tol)
                {
                    int side = Vec3d.Dot(fn, n) > 0 == face.Sense ? -1 : 1;
                    (side > 0 ? positive : negative).Add(face);
                    foreach (var h in halves.Where(h => !h.E.IsDegenerate)) Mark(inPlane, h.E, side);
                    continue;
                }
            }

            // A flat face wholly on one side cannot be cut; a curved one can still be cut in a closed curve.
            var stretches = new List<Half>();
            if (!(s is PlaneSurface && !touches && !(above && below)))
            {
                foreach (var curve in Sections.Of(s, n, d, uLo, uHi, vLo, vHi, tol: tol))
                {
                    // The face's boundary points that lie on this curve, by the curve's parameter.
                    var stops = new List<(double T, Vertex V)>();
                    foreach (var x in nodes)
                    {
                        if (SideOf(Height(x.V.P)) != 0 || stops.Any(q => ReferenceEquals(q.V, x.V))) continue;
                        double t = curve.ParamOf(x.V.P, curve is Ellipse3 ? Math.PI : double.NaN);
                        if (Vec3d.Distance(curve.At(t), x.V.P) <= 20 * tol) stops.Add((t, x.V));
                    }
                    stops.Sort((p, q) => p.T.CompareTo(q.T));
                    bool closed = curve is Ellipse3;
                    // A closed spline (a ring cut at a slant) cannot be run past the end of its parameter the way a
                    // circle can, so the point where it closes is made a stop of its own, at both ends.
                    Vertex? joint = null;
                    if (curve is BSpline3 ring && Vec3d.Distance(ring.At(ring.First), ring.At(ring.Last)) <= tol)
                    {
                        double eps = 1e-9 * (ring.Last - ring.First);
                        var atEnds = stops.Where(x => x.T - ring.First <= eps || ring.Last - x.T <= eps).ToList();
                        joint = atEnds.Count > 0 ? atEnds[0].V : new Vertex(ring.At(ring.First));
                        stops.RemoveAll(x => x.T - ring.First <= eps || ring.Last - x.T <= eps);
                        stops.Insert(0, (ring.First, joint)); stops.Add((ring.Last, joint));
                    }
                    var spans = new List<(double Ta, double Tb, Vertex Va, Vertex Vb)>();
                    if (closed && stops.Count == 0)
                    {
                        // Clear of the boundary: all inside the face (a closed cut) or all outside.
                        var v = new Vertex(curve.At(0));
                        spans.Add((0, MathX.TwoPi, v, v));
                    }
                    for (int i = 0; i < stops.Count; i++)
                    {
                        if (i + 1 < stops.Count) spans.Add((stops[i].T, stops[i + 1].T, stops[i].V, stops[i + 1].V));
                        else if (closed) spans.Add((stops[i].T, stops[0].T + MathX.TwoPi, stops[i].V, stops[0].V));
                    }
                    foreach (var (ta, tb, va, vb) in spans)
                    {
                        if (!(tb - ta > 1e-12)) continue;
                        double tm = 0.5 * (ta + tb);
                        var mid = curve.At(tm);
                        // A stretch along an edge that already lies in the plane is that edge, not a new cut.
                        if (halves.Any(h => h.Side == 0 && !h.E.IsDegenerate && !h.Cut && Vec3d.Distance(h.E.Curve!.At(Math.Clamp(h.E.Curve.ParamOf(mid, 0.5 * (h.E.T0 + h.E.T1)), h.E.T0, h.E.T1)), mid) <= 20 * tol)) continue;
                        var uvMid = s.Inverse(mid, centre);
                        if (!Inside(polygon, uvMid)) continue;
                        var edge = new Edge(curve, ta, tb, va, vb);
                        var pc = Pcurve(s, curve, ta, tb, uvMid);
                        // Where the stretch ends at a pole it arrives somewhere along the pole's side of the (u, v)
                        // rectangle: that side is divided there.
                        foreach (var (v, uv) in new[] { (va, pc.At(ta)), (vb, pc.At(tb)) })
                        {
                            DividePole(halves, nodes, v, uv);
                            // Every end has to land on a corner the boundary already has (a closed cut clear of the
                            // boundary brings its own).
                            if (stops.Count > 0 && !ReferenceEquals(v, joint) && !nodes.Any(x => ReferenceEquals(x.V, v) && Vec2d.Distance(x.Uv, uv) <= 1e-7 * (1 + uv.Length)))
                                throw NotYet("a cut does not meet the face's boundary where expected");
                        }
                        foreach (bool forward in new[] { true, false }) stretches.Add(Add(edge, forward, pc, 0, true));
                    }
                }
            }

            if (stretches.Count == 0)
            {
                // Not cut: the whole face goes to one side.
                if (above && below) throw NotYet("a face lies on both sides of the plane but no cut was found in it");
                int side = above ? 1 : below ? -1 : SideOf(Height(InteriorPoint(s, face.Loops[0].Coedges.Select(c => (c.Pcurve, c.Forward ? c.Edge.T0 : c.Edge.T1, c.Forward ? c.Edge.T1 : c.Edge.T0)).ToList(), face.Loops.SelectMany(Chords).ToList())));
                if (side == 0) throw NotYet("the plane lies in one of the body's own faces");
                // Unchanged edges keep the face as it is; otherwise it is rebuilt on the pieces of its edges.
                var same = face.Loops.All(l => l.Coedges.All(c => PiecesOf(c.Edge).Count == 1 && ReferenceEquals(PiecesOf(c.Edge)[0].Edge, c.Edge)));
                var whole = same ? face : new Face(s, face.Sense, face.Loops.Select(l => new Loop(l.Coedges.SelectMany(c =>
                    (c.Forward ? PiecesOf(c.Edge) : Enumerable.Reverse(PiecesOf(c.Edge))).Select(p => new Coedge(p.Edge, c.Forward, c.Pcurve))))));
                (side > 0 ? positive : negative).Add(whole);
                foreach (var h in halves.Where(h => h.Side == 0 && !h.E.IsDegenerate)) Mark(inPlane, h.E, side);
                continue;
            }

            // ---- 3. walk the map ----
            var loops = new List<List<Half>>();
            foreach (var start in halves)
            {
                if (start.Used) continue;
                var walk = new List<Half>();
                var cur = start;
                do
                {
                    if (cur.Used || walk.Count > halves.Count) throw NotYet("the cuts in a face do not close into regions");
                    cur.Used = true; walk.Add(cur);
                    cur = Next(cur);
                } while (!ReferenceEquals(cur, start));
                loops.Add(walk);
            }

            // Counter-clockwise loops are the outlines of the pieces; clockwise ones are holes, each in the smallest
            // outline around it.
            var made = loops.Select(w => (Walk: w, Loop: new Loop(w.Select(h => new Coedge(h.E, h.Forward, h.Pc))))).Select(x => (x.Walk, x.Loop, Area: x.Loop.UvArea())).ToList();
            var outlines = made.Where(x => x.Area > 0).OrderBy(x => x.Area).ToList();
            var holesOf = outlines.Select(_ => new List<(List<Half> Walk, Loop Loop)>()).ToList();
            foreach (var hole in made.Where(x => x.Area <= 0))
            {
                // Tested with a point just outside the hole (to the left of the way its loop runs), not on it: a
                // closed cut is the hole of the piece around it and at the same time the outline of the piece inside
                // it, and a point on the curve itself could not tell the two apart.
                int owner = Owner(hole.Walk[0], Math.Max(uHi - uLo, vHi - vLo), at => outlines.FindIndex(o => Inside(Polygon(o.Walk), at)));
                if (owner < 0) throw NotYet("a hole in a face ended up outside every piece of the face");
                holesOf[owner].Add((hole.Walk, hole.Loop));
            }
            for (int i = 0; i < outlines.Count; i++)
            {
                var all = outlines[i].Walk.Concat(holesOf[i].SelectMany(h => h.Walk)).ToList();
                bool up = all.Any(h => h.Side > 0), down = all.Any(h => h.Side < 0);
                if (up && down) throw NotYet("a piece of a face lies on both sides of the plane");
                int side = up ? 1 : down ? -1 : SideOf(Height(InteriorPoint(s, outlines[i].Walk.Select(h => (h.Pc, h.TStart, h.TEnd)).ToList(), Chords(all))));
                if (side == 0) throw NotYet("a piece of a face lies in the plane");
                (side > 0 ? positive : negative).Add(new Face(s, face.Sense, new[] { outlines[i].Loop }.Concat(holesOf[i].Select(h => h.Loop))));
                foreach (var h in all.Where(h => (h.Side == 0 || h.Cut) && !h.E.IsDegenerate)) Mark(inPlane, h.E, side);
            }
        }

        // ---- 4. caps ----
        // Only edges with the solid on both sides of the plane bound the section; an edge that merely touches the
        // plane from one side does not.
        var rim = inPlane.Where(kv => kv.Value.Above && kv.Value.Below).Select(kv => kv.Key).ToList();
        if (rim.Count > 0)
        {
            var cap = Make.Plane(n * d, n, n.AnyPerpendicular());
            var capLoops = Chain(rim).Select(l => new Loop(l.Select(x => new Coedge(x.Edge, x.Forward, Make.OnPlane(cap, x.Edge.Curve!))))).ToList();
            // Sort into outlines and holes: a loop inside an even number of others is an outline, and a hole belongs
            // to the smallest outline around it.
            var polys = capLoops.Select(l => Polygon(l)).ToList();
            var areas = capLoops.Select(l => Math.Abs(l.UvArea())).ToList();
            var depth = new int[capLoops.Count]; var parent = Enumerable.Repeat(-1, capLoops.Count).ToArray();
            for (int i = 0; i < capLoops.Count; i++)
            {
                var c0 = capLoops[i].Coedges[0];
                var at = c0.Pcurve.At(0.5 * (c0.Edge.T0 + c0.Edge.T1));
                for (int j = 0; j < capLoops.Count; j++)
                {
                    if (i == j || !Inside(polys[j], at)) continue;
                    depth[i]++;
                    if (parent[i] < 0 || areas[j] < areas[parent[i]]) parent[i] = j;
                }
            }
            for (int i = 0; i < capLoops.Count; i++)
            {
                if (depth[i] % 2 != 0) continue;
                var mine = new List<Loop> { capLoops[i] };
                for (int j = 0; j < capLoops.Count; j++) if (depth[j] % 2 == 1 && parent[j] == i) mine.Add(capLoops[j]);
                // The part below the plane is closed by a face looking up along the normal, the part above by the
                // same face looking down.
                negative.Add(Face.Make(cap, true, mine));
                positive.Add(Face.Make(cap, false, mine));
            }
        }
        // Faces that the surface's own seam had kept in two (a half cylinder cut through its axis) become one.
        return (Solids(shape, Booleans.Unify(positive, tol)), Solids(shape, Booleans.Unify(negative, tol)));
    }

    private static void Mark(Dictionary<Edge, (bool Above, bool Below)> map, Edge e, int side)
    {
        map.TryGetValue(e, out var m);
        map[e] = side > 0 ? (true, m.Below) : (m.Above, true);
    }

    /// <summary>
    /// The piece to follow after <paramref name="h"/>, keeping the region on the left: of the pieces leaving the node
    /// where h ends, the first one met when turning clockwise from the way back along h.
    /// </summary>
    /// <param name="alongside">How nearly a piece has to leave along the way back, or along another piece, at the
    /// corner itself for the choice to be put off to a look further on (an angle). See Booleans.Pieces for when more
    /// than the usual is asked.</param>
    internal static Half Next(Half h, double alongside = 1e-5)
    {
        var best = Turn(h, 0, out bool unsure, alongside: alongside);
        // Pieces that leave the corner in the same direction (a circle drawn into a face against one of its straight
        // sides) are told apart a little further on, where they have bent away from each other.
        // (How much further on: a thousandth of the shortest of them first. But two that part as gently as the two
        // sections of a bar's two halves cut on one plane, which touch where they begin and are three millionths
        // of a millionth of a millimetre apart a thousandth of the way along, are not told apart there by curves
        // that are fitted to within a few millionths of their length: what was read off was the fitting, the wrong
        // one of the two was followed as often as the right one, and the regions did not close. So each look
        // counts as telling them apart only if they differ by more than such a curve can be out at that distance,
        // and where it does not, the next look is ten times further on, up to a third of the way.)
        if (unsure)
        {
            // (Of the shortest of them at first, as it was; then of the longest, where a scrap of an edge at the
            // same corner would keep the look from reaching as far as the long ones need. No piece is looked along
            // further than a quarter of its own length, whatever is asked.)
            double least = h.To.Out.Append(h).Min(o => o.Span), most = h.To.Out.Append(h).Max(o => o.Span);
            foreach (var (reach, part) in new[] { (1e-3 * least, 1e-3), (1e-3 * most, 1e-3), (1e-2 * most, 1e-2), (0.1 * most, 0.1), (0.3 * most, 0.3) })
            {
                best = Turn(h, reach, out unsure, 2e-7 / part);
                if (!unsure) break;
            }
        }
        if (best == null) throw NotYet("a cut leads nowhere");
        if (unsure) throw NotYet("two edges leave a point of a face in the same direction (the plane touches the face there)");
        return best;
    }

    /// <summary>The piece leaving the end of h first, going clockwise from the way back. <paramref name="reach"/>:
    /// 0 to go by the directions at the corner itself, else by the chords that far from it.</summary>
    private static Half? Turn(Half h, double reach, out bool unsure, double apart = 1e-10, double alongside = 1e-5)
    {
        unsure = false;
        var back = -(reach > 0 ? h.Arriving(reach) : h.DirEnd);
        // (How near "the same direction" is at the corner itself: a curve that was followed step by step and fitted
        // leaves its end in the right direction to some 1e-6 only, and where it leaves alongside another piece (the
        // cut a round's tool makes in a wall, starting off along the wall's top edge, which the tool's surface
        // touches) so small a difference must not decide. A little further on the two have parted properly.)
        double from = Math.Atan2(back.Y, back.X), close = reach > 0 ? apart : alongside;
        Half? best = null; double least = double.MaxValue, second = double.MaxValue;
        foreach (var o in h.To.Out)
        {
            var dir = reach > 0 ? o.Leaving(reach) : o.DirStart;
            double turn = from - Math.Atan2(dir.Y, dir.X);
            turn -= Math.Floor(turn / MathX.TwoPi) * MathX.TwoPi;
            // Straight back along h itself is the last resort (a full turn), not the first.
            if (ReferenceEquals(o.E, h.E) && ReferenceEquals(o.Pc, h.Pc) && o.Forward != h.Forward) turn = MathX.TwoPi;
            // Another piece alongside the way back: just before it or just after, which the directions cannot say.
            else if (turn < close || turn > MathX.TwoPi - close) { unsure = true; if (turn < close) turn += MathX.TwoPi; }
            if (turn < least) { second = least; least = turn; best = o; }
            else if (turn < second) second = turn;
        }
        if (second - least < close) unsure = true;
        return best;
    }

    /// <summary>
    /// A degenerate edge (a pole or tip) is one point in space but a whole side of the (u, v) rectangle. A cut that
    /// reaches the pole arrives at some u along that side; the side is divided there so the cut has a corner to end at.
    /// </summary>
    internal static void DividePole(List<Half> halves, List<Node> nodes, Vertex v, Vec2d uv)
    {
        if (nodes.Any(x => ReferenceEquals(x.V, v) && Vec2d.Distance(x.Uv, uv) <= 1e-7 * (1 + uv.Length))) return;
        foreach (var h in halves.ToList())
        {
            if (!h.E.IsDegenerate || !ReferenceEquals(h.E.V0, v)) continue;
            // The parameter along the pole's side at which its pcurve passes uv.
            var a = h.Pc.At(h.E.T0); var b = h.Pc.At(h.E.T1);
            double w = Vec2d.Dot(uv - a, b - a) / (b - a).LengthSquared;
            if (!(w > 1e-9 && w < 1 - 1e-9) || Vec2d.Distance(Vec2d.Lerp(a, b, w), uv) > 1e-7 * (1 + uv.Length)) continue;
            double t = h.E.T0 + (h.E.T1 - h.E.T0) * w;
            var first = new Edge(null, h.E.T0, t, v, v); var second = new Edge(null, t, h.E.T1, v, v);
            var middle = new Node { V = v, Uv = h.Pc.At(t) };
            nodes.Add(middle);
            // Along the direction of travel the piece nearer the start comes first.
            var (e1, e2) = h.Forward ? (first, second) : (second, first);
            var h1 = new Half { E = e1, Forward = h.Forward, Pc = h.Pc, From = h.From, To = middle, Side = h.Side };
            var h2 = new Half { E = e2, Forward = h.Forward, Pc = h.Pc, From = middle, To = h.To, Side = h.Side };
            h.From.Out[h.From.Out.IndexOf(h)] = h1; middle.Out.Add(h2);
            int at = halves.IndexOf(h);
            halves[at] = h1; halves.Insert(at + 1, h2);
            return;
        }
    }

    /// <summary>
    /// The trace of a curve in a surface's (u, v) plane: exact on a plane; the one the curve came with, if it was
    /// worked out on that plane; a straight line where the curve runs along one of the surface's own parameter lines
    /// at an even pace; otherwise the projected curve.
    /// </summary>
    /// <param name="quick">
    /// Try the straight line through the trace's two ends before the trace is followed (see inside). The line found
    /// so is the one found the long way to the last digit or two, not always to the very last: asked for where
    /// bodies are read from files, a thousand edges at a time, and not where the kernel builds its own.
    /// </param>
    internal static Curve2 Pcurve(Surface s, Curve3 curve, double ta, double tb, Vec2d uvMid, bool quick = false)
    {
        if (s is PlaneSurface plane) return Make.OnPlane(plane, curve);
        // (A curve that was worked out on this surface's own map came with its trace.)
        if (Ruled.TraceOf(curve, s) is { } known) return known;
        // An edge along one of the surface's own lines (the sides of a thread's flank, the straight lines of an
        // outline pushed out) has a trace that is a straight line of the map at an even pace, and whether it has
        // is told from the surface alone: the line through the places of its two ends has to give the curve's own
        // point at every place the test below asks at. That is two searches of the surface where following the
        // trace is forty-nine, and following it is most of what reading a thread from a file takes. Where the line
        // does not hold (a curved trace, an end at a pole, a circle whose two ends are one place) nothing is lost
        // but the two searches.
        if (quick)
        {
            Vec2d Turned(Vec2d uv)
            {
                if (s.UPeriod > 0) uv = new Vec2d(uv.X + Math.Round((uvMid.X - uv.X) / s.UPeriod) * s.UPeriod, uv.Y);
                if (s.VPeriod > 0) uv = new Vec2d(uv.X, uv.Y + Math.Round((uvMid.Y - uv.Y) / s.VPeriod) * s.VPeriod);
                return uv;
            }
            Vec3d first = curve.At(ta), last = curve.At(tb);
            Vec2d from = Turned(s.Inverse(first, uvMid)), to = Turned(s.Inverse(last, uvMid));
            var pace = (to - from) / (tb - ta);
            double close = 1e-9 * (1 + Vec3d.Distance(first, last) + Vec3d.Distance(first, curve.At(0.5 * (ta + tb))));
            bool On(double t) { var uv = from + pace * (t - ta); return Vec3d.Distance(s.At(uv.X, uv.Y), curve.At(t)) <= close; }
            bool holds = On(ta) && On(tb);
            for (int i = 1; i < 48 && holds; i++) holds = On(ta + (tb - ta) * i / 48);
            foreach (double part in new[] { 1.0 / 512, 1.0 / 192, 191.0 / 192, 511.0 / 512 }) holds = holds && On(ta + (tb - ta) * part);
            if (holds) return new Line2(from - pace * ta, pace);
        }
        var projected = new ProjectedCurve2(s, curve, ta, tb, uvMid);
        Vec2d a = projected.At(ta), b = projected.At(tb);
        var slope = (b - a) / (tb - ta);
        double scale = 1 + Math.Max(a.Length, b.Length);
        // Straight in (u, v), and at an even pace? Asked at places all along it, and close to each end as well: on a
        // surface through many curves that stand unevenly along it (a rolled round, its arcs crowded together where
        // the edge's bend changes), a curve can keep an even pace for nine tenths of its length and lose it within a
        // hundredth of one end.
        // "Straight" is asked on the map first, to eleven digits; and where that fails, in space: whether the point
        // of the surface that the straight line gives is the curve's own point, to a thousand-millionth of a
        // millimetre for every millimetre the curve is long. (The map alone is too hard a judge near a pole. An arc
        // of a ball from its rim up to its pole is a line of the map; drawn from a body whose faces are a hundred
        // thousand millionth of a turn off square, as a body made from a sketch is, it passes the pole by that much
        // instead of through it, and its u swings by any amount on the way. It was then kept as a projected curve,
        // which has no direction at the pole, and the face could not be traced round.)
        double near = 1e-9 * (1 + Vec3d.Distance(curve.At(ta), curve.At(tb)) + Vec3d.Distance(curve.At(ta), curve.At(0.5 * (ta + tb))));
        bool Straight(Vec2d from, Vec2d pace)
        {
            bool Off(double t)
            {
                var straight = from + pace * (t - ta);
                if (Vec2d.Distance(projected.At(t), straight) <= 1e-11 * scale) return false;
                return Vec3d.Distance(s.At(straight.X, straight.Y), curve.At(t)) > near;
            }
            // (All along it: at the places the trace was followed through when it was made, which are known
            // without asking it again, forty-seven of them between its ends.)
            if (projected.Followed(ta, tb) is { } record)
            {
                for (int i = 1; i + 1 < record.Length; i++)
                {
                    double t = ta + (tb - ta) * i / (record.Length - 1);
                    var straight = from + pace * (t - ta);
                    if (Vec2d.Distance(record[i], straight) > 1e-11 * scale && Vec3d.Distance(s.At(straight.X, straight.Y), curve.At(t)) > near) return false;
                }
            }
            else
                for (int i = 1; i < 64; i++)
                    if (Off(ta + (tb - ta) * i / 64)) return false;
            foreach (double part in new[] { 1.0 / 512, 1.0 / 192, 191.0 / 192, 511.0 / 512 })
                if (Off(ta + (tb - ta) * part)) return false;
            return Vec3d.Distance(s.At(from.X, from.Y), curve.At(ta)) <= near && Vec3d.Distance(s.At(from.X + pace.X * (tb - ta), from.Y + pace.Y * (tb - ta)), curve.At(tb)) <= near;
        }
        if (Straight(a, slope)) return new Line2(a - slope * ta, slope);
        // An end at a pole (where going round the surface moves nothing): the u found there says nothing, and the
        // line is tried with the u of the other end all the way.
        bool Pole(Vec2d uv) { s.Eval(uv.X, uv.Y, out _, out var su, out var sv); return su.Length <= 1e-9 * (1 + sv.Length); }
        bool poleA = Pole(a), poleB = Pole(b);
        if (poleA != poleB)
        {
            Vec2d a2 = poleA ? new Vec2d(b.X, a.Y) : a, b2 = poleB ? new Vec2d(a.X, b.Y) : b;
            var pace = (b2 - a2) / (tb - ta);
            if (Straight(a2, pace)) return new Line2(a2 - pace * ta, pace);
        }
        // Both ends at poles (a line of the surface from pole to pole: the rim of an oval dome laid on its side):
        // with the u of the curve's middle.
        if (poleA && poleB)
        {
            double u = projected.At(0.5 * (ta + tb)).X;
            Vec2d a2 = new(u, a.Y), b2 = new(u, b.Y);
            var pace = (b2 - a2) / (tb - ta);
            if (Straight(a2, pace)) return new Line2(a2 - pace * ta, pace);
        }
        return projected;
    }

    internal static List<(Vec2d A, Vec2d B)> Polygon(IEnumerable<Half> walk)
    {
        var poly = new List<(Vec2d, Vec2d)>();
        foreach (var h in walk)
        {
            int steps = h.Pc is Line2 ? 1 : 48;
            Vec2d prev = h.Pc.At(h.TStart);
            for (int i = 1; i <= steps; i++) { var next = h.Pc.At(h.TStart + (h.TEnd - h.TStart) * i / steps); poly.Add((prev, next)); prev = next; }
        }
        return poly;
    }

    internal static List<(Vec2d A, Vec2d B)> Polygon(Loop l)
    {
        var poly = new List<(Vec2d, Vec2d)>();
        foreach (var c in l.Coedges)
        {
            // In the direction the loop runs, so the sides wind one way round.
            int steps = c.Pcurve is Line2 ? 1 : 48;
            double from = c.Forward ? c.Edge.T0 : c.Edge.T1, to = c.Forward ? c.Edge.T1 : c.Edge.T0;
            Vec2d prev = c.Pcurve.At(from);
            for (int i = 1; i <= steps; i++) { var next = c.Pcurve.At(from + (to - from) * i / steps); poly.Add((prev, next)); prev = next; }
        }
        return poly;
    }

    /// <summary>
    /// One side of an outline's polygon together with the curve it is a chord of (none for a side that is straight in
    /// the parameter plane), and how far that curve bulges away from the chord.
    /// </summary>
    internal readonly record struct Chord(Vec2d A, Vec2d B, Curve2? Pc, double Ta, double Tb, double Bulge);

    /// <summary>A loop's outline as chords of its edges' traces, in the direction the loop runs (see <see cref="Polygon(Loop)"/>).</summary>
    internal static List<Chord> Chords(Loop l)
    {
        var chords = new List<Chord>();
        foreach (var c in l.Coedges)
        {
            double from = c.Forward ? c.Edge.T0 : c.Edge.T1, to = c.Forward ? c.Edge.T1 : c.Edge.T0;
            if (c.Pcurve is Line2) { chords.Add(new Chord(c.Pcurve.At(from), c.Pcurve.At(to), null, from, to, 0)); continue; }
            const int steps = 48;
            Vec2d prev = c.Pcurve.At(from);
            for (int i = 1; i <= steps; i++)
            {
                double ta = from + (to - from) * (i - 1) / steps, tb = from + (to - from) * i / steps;
                var next = c.Pcurve.At(tb);
                chords.Add(new Chord(prev, next, c.Pcurve, ta, tb, BulgeOf(c.Pcurve, ta, tb, prev, next)));
                prev = next;
            }
        }
        return chords;
    }

    /// <summary>The same for a walk of half edges (an outline being put together, with its holes).</summary>
    internal static List<Chord> Chords(IEnumerable<Half> walk)
    {
        var chords = new List<Chord>();
        foreach (var h in walk)
        {
            if (h.Pc is Line2) { chords.Add(new Chord(h.Pc.At(h.TStart), h.Pc.At(h.TEnd), null, h.TStart, h.TEnd, 0)); continue; }
            const int steps = 48;
            Vec2d prev = h.Pc.At(h.TStart);
            for (int i = 1; i <= steps; i++)
            {
                double ta = h.TStart + (h.TEnd - h.TStart) * (i - 1) / steps, tb = h.TStart + (h.TEnd - h.TStart) * i / steps;
                var next = h.Pc.At(tb);
                chords.Add(new Chord(prev, next, h.Pc, ta, tb, BulgeOf(h.Pc, ta, tb, prev, next)));
                prev = next;
            }
        }
        return chords;
    }

    /// <summary>How far a curve gets from its chord between two parameters: the most of three places along it (a piece this short bends one way, or nearly).</summary>
    private static double BulgeOf(Curve2 pc, double ta, double tb, Vec2d a, Vec2d b)
    {
        double most = 0;
        foreach (double part in new[] { 0.25, 0.5, 0.75 }) most = Math.Max(most, FromSegment(pc.At(ta + (tb - ta) * part), a, b));
        return most;
    }

    private static double FromSegment(Vec2d p, Vec2d a, Vec2d b)
    {
        var d = b - a;
        double l2 = d.LengthSquared, t = l2 > 0 ? Math.Clamp(Vec2d.Dot(p - a, d) / l2, 0, 1) : 0;
        return Vec2d.Distance(p, a + d * t);
    }

    /// <summary>
    /// Which outline a hole is in, asked with a point just outside the hole: to the left of the way its loop runs,
    /// off the middle of its first edge. The nearest point is asked first, a ten-millionth of the face's extent
    /// off, and farther ones (up to a ten-thousandth) only where that one is in no outline at all. Nearest first
    /// because the piece a hole is in can be far narrower than any share of the face: where a ring 0.5 mm thick
    /// lies 0.1 mm deep in a wall 419 mm long, the piece between its two cuts is 0.6 mm wide, and the point a
    /// ten-thousandth of that face's extent off was beyond the piece, in the wall around it; the same for a ring
    /// 0.001 mm deep in a plate of a metre (a piece 0.06 mm wide, the point 0.1 mm off). The hole then went to
    /// the wall, and the body could not be put together.
    /// </summary>
    internal static int Owner(Half first, double extent, Func<Vec2d, int> outlineAt)
    {
        double tm = 0.5 * (first.TStart + first.TEnd);
        var along = first.Pc.Deriv(tm) * (first.Forward ? 1 : -1);
        Vec2d on = first.Pc.At(tm), left = along.Perp().Normalized();
        foreach (double share in new[] { 1e-7, 1e-6, 1e-5, 1e-4 })
        {
            int owner = outlineAt(on + left * (share * extent));
            if (owner >= 0) return owner;
        }
        return -1;
    }

    /// <summary>
    /// Whether p is inside the region the chords' curves enclose. As <see cref="Inside(List{ValueTuple{Vec2d, Vec2d}}, Vec2d)"/>,
    /// but true to the curves and not to their polygon: a point in the sliver between a chord and its curve (three
    /// hundredths of a millimetre inside the rim of a lid, say, where the rim's polygon of 48 sides passes five
    /// hundredths inside it) would be taken for outside by the polygon. So a chord that the point lies nearer to
    /// than its curve bulges is replaced by two chords of half the length, as often as needed.
    /// </summary>
    internal static bool Inside(List<Chord> chords, Vec2d p)
    {
        double turn = 0;
        foreach (var c in chords) turn += Subtended(c.A, c.B, c.Pc, c.Ta, c.Tb, c.Bulge, p, 0);
        return Math.Abs(turn) > Math.PI;
    }

    private static double Subtended(Vec2d a, Vec2d b, Curve2? pc, double ta, double tb, double bulge, Vec2d p, int depth)
    {
        if (pc != null && bulge > 0 && depth < 40 && FromSegment(p, a, b) <= 2 * bulge)
        {
            double tm = 0.5 * (ta + tb);
            var m = pc.At(tm);
            return Subtended(a, m, pc, ta, tm, BulgeOf(pc, ta, tm, a, m), p, depth + 1) + Subtended(m, b, pc, tm, tb, BulgeOf(pc, tm, tb, m, b), p, depth + 1);
        }
        Vec2d x = a - p, y = b - p;
        return Math.Atan2(Vec2d.Cross(x, y), Vec2d.Dot(x, y));
    }

    /// <summary>
    /// Whether p is inside the region the sides enclose, by how often they wind round it: the angles the sides
    /// subtend at p add up to a full turn inside (outline once round, minus a hole's turn when p is in the hole) and
    /// to nothing outside. Unlike counting crossings of a ray, this cannot be thrown by a corner lying exactly on the
    /// ray, which is the usual case here: cuts run straight through the corners they end at.
    /// </summary>
    internal static bool Inside(List<(Vec2d A, Vec2d B)> polygon, Vec2d p)
    {
        double turn = 0;
        foreach (var (a, b) in polygon)
        {
            Vec2d x = a - p, y = b - p;
            turn += Math.Atan2(Vec2d.Cross(x, y), Vec2d.Dot(x, y));
        }
        return Math.Abs(turn) > Math.PI;
    }

    /// <summary>A point of the surface strictly inside the region: a small step to the left of the middle of one of its outline's pieces.</summary>
    /// <remarks>
    /// Inside is judged with the outline's curves themselves where the point is close to them (the chords know
    /// their curves), not by a polygon of chords alone: a region may be far narrower than its chords are out. (A
    /// ball cut round by a cylinder that passes a hair from the ball's pole: on the ball's map the cut hugs the
    /// pole's line, and the first step off that line, inside the polygon, was outside the region. The piece was
    /// then taken to be on the wrong side of the cylinder.)
    /// </remarks>
    /// <param name="avoid">Points not to be given (the caller has found the first choice unsuitable).</param>
    internal static Vec3d InteriorPoint(Surface s, List<(Curve2 Pc, double TStart, double TEnd)> outline, List<Chord> polygon, Func<Vec3d, bool>? avoid = null)
    {
        double extent = Math.Max(polygon.Max(x => x.A.X) - polygon.Min(x => x.A.X), polygon.Max(x => x.A.Y) - polygon.Min(x => x.A.Y));
        // From the middle of each piece; and if that finds nothing, from its quarters and eighths. (The middle may
        // be the worst place there is. Where a thin pin lies half sunk in the side of a shaft, the piece of the
        // shaft's side inside the pin is a sliver four hundred times as long as wide on the map, its outline one
        // closed curve that starts at one tip and has its middle at the other: there the way in is along the
        // sliver, and a step a hair off that line is out through its side at once.)
        foreach (double part in new[] { 0.5, 0.25, 0.75, 0.125, 0.375, 0.625, 0.875 })
            foreach (var (pc, t0, t1) in outline)
            {
                double tm = t0 + (t1 - t0) * part;
                var at = pc.At(tm);
                var dir = pc.Deriv(tm) * (t1 > t0 ? 1 : -1);
                if (dir.LengthSquared < 1e-24) continue;
                var left = dir.Perp().Normalized();
                for (double step = extent * 1e-2; step > extent * 1e-7; step *= 0.25)
                {
                    var uv = at + left * step;
                    if (Inside(polygon, uv) && Clear(polygon, uv) > 1e-3 * step && (avoid == null || !avoid(s.At(uv.X, uv.Y)))) return s.At(uv.X, uv.Y);
                }
            }
        throw NotYet("no point could be found inside a piece of a face");
    }

    /// <summary>
    /// How far p lies from the nearest of the chords' curves, on the map. A step that comes to rest on the outline
    /// (or a hair from it) has found no point inside the region: on the outline itself "inside" is decided by the
    /// last digits, and the point is no help to the questions it is asked for (is this piece in that face of the
    /// other body, whose rim is the same curve?). A face whose map is stretched (a side of a block made by drawing
    /// a 100 mm line along: one unit of u is the whole line, one of v a millimetre) is stepped across in units of
    /// the map, and the first step across a hole 4 mm wide, a hundredth of the 4 units the hole spans in v, was
    /// 0.04 in u: the hole's width exactly. It came to rest on the far side of the hole's rim, at the rim's
    /// corner, and was taken for inside or not by the last digits of how the block was turned: the disc cut out
    /// of the face was then kept or dropped by chance (v194; holes in the far side of a turned block).
    /// </summary>
    internal static double Clear(List<Chord> chords, Vec2d p)
    {
        double nearest = double.MaxValue;
        foreach (var c in chords) nearest = Math.Min(nearest, FromCurve(c.A, c.B, c.Pc, c.Ta, c.Tb, c.Bulge, p, 0));
        return nearest;
    }

    /// <summary>How far p lies from the curve the chord a–b stands for: the chord halved where p is closer to it than the curve bulges, as in <see cref="Subtended"/>; otherwise the distance to the chord less the bulge (never more than the truth).</summary>
    private static double FromCurve(Vec2d a, Vec2d b, Curve2? pc, double ta, double tb, double bulge, Vec2d p, int depth)
    {
        if (pc != null && bulge > 0 && depth < 40 && FromSegment(p, a, b) <= 2 * bulge)
        {
            double tm = 0.5 * (ta + tb);
            var m = pc.At(tm);
            return Math.Min(FromCurve(a, m, pc, ta, tm, BulgeOf(pc, ta, tm, a, m), p, depth + 1), FromCurve(m, b, pc, tm, tb, BulgeOf(pc, tm, tb, m, b), p, depth + 1));
        }
        return Math.Max(0, FromSegment(p, a, b) - bulge);
    }

    /// <summary>Chains edges that meet end to end into closed loops, each edge with the direction the loop runs along it.</summary>
    private static List<List<(Edge Edge, bool Forward)>> Chain(List<Edge> edges)
    {
        var at = new Dictionary<Vertex, List<Edge>>(ReferenceEqualityComparer.Instance);
        foreach (var e in edges)
            foreach (var v in new[] { e.V0, e.V1 })
            {
                if (!at.TryGetValue(v, out var l)) at[v] = l = new List<Edge>();
                l.Add(e);
            }
        // Exactly two edge ends at every point: anything else is a section that touches itself.
        if (at.Values.Any(l => l.Count != 2)) throw NotYet("the section through the body touches itself at a point");
        // Likewise a corner of the section lying on another of its edges (a tip resting on a face).
        foreach (var v in at.Keys)
            foreach (var e in edges)
            {
                if (ReferenceEquals(e.V0, v) || ReferenceEquals(e.V1, v)) continue;
                double t = Math.Clamp(e.Curve!.ParamOf(v.P, 0.5 * (e.T0 + e.T1)), e.T0, e.T1);
                if (Vec3d.Distance(e.Curve.At(t), v.P) <= 1e-7 * (1 + v.P.Length)) throw NotYet("the section through the body touches itself at a point");
            }
        var used = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
        var loops = new List<List<(Edge, bool)>>();
        foreach (var start in edges)
        {
            if (used.Contains(start)) continue;
            var loop = new List<(Edge, bool)>();
            var e = start; bool forward = true;
            while (used.Add(e))
            {
                loop.Add((e, forward));
                var end = forward ? e.V1 : e.V0;
                var next = at[end].FirstOrDefault(x => !ReferenceEquals(x, e)) ?? e;
                // The next edge is run from the end we arrived at.
                forward = ReferenceEquals(next.V0, end);
                e = next;
            }
            loops.Add(loop);
        }
        return loops;
    }

    /// <summary>
    /// Groups faces into solids: faces joined through shared edges form a skin; a skin with negative volume is a
    /// hollow and goes to the solid whose box holds it.
    /// </summary>
    internal static List<Solid> Solids(BrepShape like, List<Face> faces)
    {
        if (faces.Count == 0) return new List<Solid>();
        var parent = Enumerable.Range(0, faces.Count).ToArray();
        int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        var first = new Dictionary<Edge, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < faces.Count; i++)
            foreach (var l in faces[i].Loops)
                foreach (var c in l.Coedges)
                {
                    if (c.Edge.IsDegenerate) continue;
                    if (first.TryGetValue(c.Edge, out int j)) parent[Find(i)] = Find(j); else first[c.Edge] = i;
                }
        var skins = new List<List<Face>>(); var index = new Dictionary<int, int>();
        for (int i = 0; i < faces.Count; i++)
        {
            int r = Find(i);
            if (!index.TryGetValue(r, out int k)) { index[r] = k = skins.Count; skins.Add(new List<Face>()); }
            skins[k].Add(faces[i]);
        }
        if (skins.Count == 1) return new List<Solid> { new(skins[0]) };
        var kernel = (BrepKernel)like.Kernel;
        var info = skins.Select(s => { var one = new BrepShape(kernel, new[] { new Solid(s) }); return (Faces: s, Volume: MassProps.Compute(one).Volume, Box: Bounds.Of(one)); }).ToList();
        var outer = info.Where(x => x.Volume > 0).Select(x => (x.Box, Faces: new List<Face>(x.Faces))).ToList();
        foreach (var hollow in info.Where(x => !(x.Volume > 0)))
        {
            var home = outer.Where(o => o.Box.Contains(hollow.Box.Min, 1e-9) && o.Box.Contains(hollow.Box.Max, 1e-9)).OrderBy(o => o.Box.Diagonal).FirstOrDefault();
            if (home.Faces == null) throw NotYet("a hollow ended up outside every part");
            home.Faces.AddRange(hollow.Faces);
        }
        return outer.Select(o => new Solid(o.Faces)).ToList();
    }
}
