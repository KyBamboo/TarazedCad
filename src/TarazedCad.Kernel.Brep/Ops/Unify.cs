using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// Tidying a combined body: faces that lie on one surface and share an edge become one face, and edges that then run
// on along one curve through a corner where nothing else ends become one edge. A block joined flush to the side of
// another has one flat side afterwards, not two with a line between them; a cap the size of the post under it leaves
// one round face.
//
// Faces. Two faces are merged across an edge when they lie on the same surface, face the same way, and the edge is
// at the same place in the (u, v) of both. The second face may have its own surface object (the other body's plane,
// with another origin and other axes); its (u, v) are then carried over to the first one's by a straight-line rule
// (u' = a + b·u + c·v, the same for v'), which holds between two descriptions of one plane, cylinder, cone, sphere
// or torus about one axis, and is checked before it is used. On a closed surface a neighbour may have to be taken a
// whole turn further round (the surface's own seam lies between the two: the half hole left at the edge of a plate),
// which is done as long as the merged face stays within one turn; if it goes all the way round, the last edge is
// left in as its seam.
//
// Edges. Where exactly two edges meet in a corner and the second lies on the first one's curve, they are replaced
// by one edge on that curve in both faces that use them.
internal static partial class Booleans
{
    /// <summary>The faces with neighbours on one surface merged and edges in line joined.</summary>
    internal static List<Face> Unify(List<Face> faces, double tol)
    {
        try { return JoinEdges(JoinFaces(faces, tol), tol); }
        // Tidying is not needed for a correct body: if a merge does not work out, the faces stay as they were.
        catch (KernelException) { return faces; }
    }

    /// <summary>(u, v) of one surface from the (u, v) of another description of it: At + U·u + V·v.</summary>
    private sealed record Carry(Vec2d At, Vec2d U, Vec2d V, bool Same)
    {
        public static readonly Carry Nothing = new(Vec2d.Zero, new Vec2d(1, 0), new Vec2d(0, 1), true);
        public Vec2d Of(Vec2d uv) => At + U * uv.X + V * uv.Y;
        /// <summary>Whether it turns the (u, v) plane over (anticlockwise there is clockwise here).</summary>
        public bool Turned => U.X * V.Y - U.Y * V.X < 0;
    }

    private static (double ULo, double UHi, double VLo, double VHi) Window(Face f)
    {
        var outline = f.Loops.SelectMany(PlaneSplit.Polygon).ToList();
        return (outline.Min(x => x.A.X), outline.Max(x => x.A.X), outline.Min(x => x.A.Y), outline.Max(x => x.A.Y));
    }

    /// <summary>How the (u, v) of <paramref name="f"/> carry over to the surface of <paramref name="root"/>, if it is the same surface and the faces face the same way.</summary>
    private static Carry? CarryOver(Face root, Face f, double tol)
    {
        Surface to = root.Surface, from = f.Surface;
        if (ReferenceEquals(to, from)) return root.Sense == f.Sense ? Carry.Nothing : null;
        if (to.GetType() != from.GetType()) return null;
        // (First the quick way to see that it is not: a corner of the one face that is off the other's surface.
        // Two lengths of a pipe that meet in a mitre are both cylinders, and the far end of each is nowhere near
        // the other; a coil has hundreds of such neighbours, and laying each one's outline out to measure it,
        // which is what comes next, is a hundred times the work.)
        // (Asked of the surfaces with a formula, where the nearest place to a point is found outright.)
        if (to is PlaneSurface or CylinderSurface or ConeSurface or SphereSurface or TorusSurface)
            foreach (var l in f.Loops)
                foreach (var c in l.Coedges)
                {
                    var p = c.Start.P;
                    var uv = to.Inverse(p, Vec2d.Zero);
                    if (Vec3d.Distance(to.At(uv.X, uv.Y), p) > Math.Max(tol, 1e-6) * 10) return null;
                }
        var (uLo, uHi, vLo, vHi) = Window(f);
        var rw = Window(root);
        double uc = 0.5 * (uLo + uHi), vc = 0.5 * (vLo + vHi), hu = 0.25 * (uHi - uLo), hv = 0.25 * (vHi - vLo);
        if (!(hu > 0) || !(hv > 0)) return null;
        var a0 = to.Inverse(from.At(uc, vc), new Vec2d(0.5 * (rw.ULo + rw.UHi), 0.5 * (rw.VLo + rw.VHi)));
        var a1 = to.Inverse(from.At(uc + hu, vc), a0);
        var a2 = to.Inverse(from.At(uc, vc + hv), a0);
        Vec2d u = (a1 - a0) / hu, v = (a2 - a0) / hv;
        var carry = new Carry(a0 - u * uc - v * vc, u, v, false);
        // Which turn of a closed surface: the one that puts the face between 0 and one turn, where faces are made.
        var corners = new[] { carry.Of(new Vec2d(uLo, vLo)), carry.Of(new Vec2d(uHi, vLo)), carry.Of(new Vec2d(uLo, vHi)), carry.Of(new Vec2d(uHi, vHi)) };
        double shiftU = to.UPeriod > 0 ? -Math.Floor(corners.Min(c => c.X) / to.UPeriod + 1e-6) * to.UPeriod : 0;
        double shiftV = to.VPeriod > 0 ? -Math.Floor(corners.Min(c => c.Y) / to.VPeriod + 1e-6) * to.VPeriod : 0;
        carry = carry with { At = carry.At + new Vec2d(shiftU, shiftV) };
        // The rule must hold all over the face, and the other face's points must lie on this surface too.
        for (int i = 0; i <= 4; i++)
            for (int j = 0; j <= 4; j++)
            {
                var uv = new Vec2d(uLo + (uHi - uLo) * i / 4, vLo + (vHi - vLo) * j / 4);
                var there = carry.Of(uv);
                if (Vec3d.Distance(to.At(there.X, there.Y), from.At(uv.X, uv.Y)) > tol) return null;
                var mine = new Vec2d(rw.ULo + (rw.UHi - rw.ULo) * i / 4, rw.VLo + (rw.VHi - rw.VLo) * j / 4);
                var p = to.At(mine.X, mine.Y);
                var back = from.Inverse(p, new Vec2d(uc, vc));
                if (Vec3d.Distance(from.At(back.X, back.Y), p) > tol) return null;
            }
        // Facing the same way: the outward sides agree, allowing for a rule that turns (u, v) over (and with it the
        // surface's own normal).
        return (root.Sense == f.Sense) != carry.Turned ? carry : null;
    }

    private static List<Face> JoinFaces(List<Face> faces, double tol)
    {
        var uses = new Dictionary<Edge, List<(int F, Coedge C)>>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < faces.Count; i++)
            foreach (var c in faces[i].Loops.SelectMany(l => l.Coedges))
            {
                if (!uses.TryGetValue(c.Edge, out var list)) uses[c.Edge] = list = new();
                list.Add((i, c));
            }
        var carry = new Carry?[faces.Count];
        var result = new List<Face>();
        for (int root = 0; root < faces.Count; root++)
        {
            if (carry[root] != null) continue;
            carry[root] = Carry.Nothing;
            var surface = faces[root].Surface;
            // A coedge's trace and direction as seen on the root's surface.
            var traces = new Dictionary<Coedge, (Curve2 Pc, bool Forward)>(ReferenceEqualityComparer.Instance);
            (Curve2 Pc, bool Forward) Seen(int f, Coedge c, Carry how)
            {
                if (traces.TryGetValue(c, out var known)) return known;
                Curve2 pc;
                double tm = 0.5 * (c.Edge.T0 + c.Edge.T1);
                if (how.Same) pc = c.Pcurve;
                else if (c.Edge.IsDegenerate)
                {
                    // A pole's side of the (u, v) rectangle is a straight stretch, and stays one.
                    if (c.Pcurve is not Line2 side) throw NotYet("a pole is not a straight side of its face");
                    pc = new Line2(how.Of(side.P), how.U * side.D.X + how.V * side.D.Y);
                }
                else pc = PlaneSplit.Pcurve(surface, c.Edge.Curve!, c.Edge.T0, c.Edge.T1, how.Of(c.Pcurve.At(tm)));
                return traces[c] = (pc, how.Turned ? !c.Forward : c.Forward);
            }
            bool SamePlace(Coedge a, Curve2 pa, Curve2 pb)
            {
                foreach (double t in new[] { a.Edge.T0, 0.5 * (a.Edge.T0 + a.Edge.T1), a.Edge.T1 })
                    if (Vec2d.Distance(pa.At(t), pb.At(t)) > 1e-7 * (1 + pa.At(t).Length)) return false;
                return true;
            }

            var members = new List<int> { root };
            // (Measured only when a neighbour is about to be taken in: laying an outline out to measure it is the
            // costly part of all this, and most faces have no neighbour on their own surface.)
            (double ULo, double UHi, double VLo, double VHi)? measured = null;
            // Faces are taken in across edges that are at one place in (u, v) for both. On a closed surface the same
            // edge can be a whole turn away as the next face has it (the surface's own seam lies between them): that
            // face is taken in a turn further round, but only once nothing joins without turning, so that a seam stays
            // where it was whenever it has to stay somewhere, and only while everything still fits in one turn.
            for (bool turning = false; ;)
            {
                bool grew = false;
                foreach (int i in members.ToList())
                    foreach (var c in faces[i].Loops.SelectMany(l => l.Coedges))
                    {
                        // One face at a time while turning.
                        if (turning && grew) break;
                        if (c.Edge.IsDegenerate || uses[c.Edge].Count != 2) continue;
                        var other = ReferenceEquals(uses[c.Edge][0].C, c) ? uses[c.Edge][1] : uses[c.Edge][0];
                        if (carry[other.F] != null) continue;
                        var how = CarryOver(faces[root], faces[other.F], tol);
                        if (how == null) continue;
                        var mine = Seen(i, c, carry[i]!).Pc;
                        double tm = 0.5 * (c.Edge.T0 + c.Edge.T1);
                        var apart = mine.At(tm) - Seen(other.F, other.C, how).Pc.At(tm);
                        traces.Remove(other.C);
                        double turnsU = surface.UPeriod > 0 ? Math.Round(apart.X / surface.UPeriod) : 0, turnsV = surface.VPeriod > 0 ? Math.Round(apart.Y / surface.VPeriod) : 0;
                        if (turnsU != 0 || turnsV != 0)
                        {
                            if (!turning) continue;
                            how = how with { At = how.At + new Vec2d(turnsU * surface.UPeriod, turnsV * surface.VPeriod), Same = false };
                        }
                        if (!SamePlace(c, mine, Seen(other.F, other.C, how).Pc)) { traces.Remove(other.C); continue; }
                        // Everything together must stay within one turn.
                        var w = Window(faces[other.F]);
                        var window = measured ??= Window(faces[root]);
                        var corners = new[] { how.Of(new Vec2d(w.ULo, w.VLo)), how.Of(new Vec2d(w.UHi, w.VLo)), how.Of(new Vec2d(w.ULo, w.VHi)), how.Of(new Vec2d(w.UHi, w.VHi)) };
                        var all = (ULo: Math.Min(window.ULo, corners.Min(p => p.X)), UHi: Math.Max(window.UHi, corners.Max(p => p.X)), VLo: Math.Min(window.VLo, corners.Min(p => p.Y)), VHi: Math.Max(window.VHi, corners.Max(p => p.Y)));
                        if ((surface.UPeriod > 0 && all.UHi - all.ULo > surface.UPeriod + 1e-9) || (surface.VPeriod > 0 && all.VHi - all.VLo > surface.VPeriod + 1e-9)) { traces.Remove(other.C); continue; }
                        measured = all;
                        carry[other.F] = how;
                        members.Add(other.F);
                        grew = true;
                    }
                // After a face taken in by turning, others may join without: start again from there.
                if (grew) turning = false;
                else if (turning) break;
                else turning = true;
            }
            if (members.Count == 1) { result.Add(faces[root]); continue; }
            // Taking faces in by turning can leave the whole a turn or more away from where faces are made (u from
            // 0): it is brought back, all of it together.
            var whole = measured ?? Window(faces[root]);
            double backU = surface.UPeriod > 0 ? -Math.Floor(whole.ULo / surface.UPeriod + 1e-6) * surface.UPeriod : 0;
            double backV = surface.VPeriod > 0 ? -Math.Floor(whole.VLo / surface.VPeriod + 1e-6) * surface.VPeriod : 0;
            if (backU != 0 || backV != 0)
            {
                foreach (int m in members) carry[m] = carry[m]! with { At = carry[m]!.At + new Vec2d(backU, backV), Same = false };
                traces.Clear();
            }

            Face? merged = null;
            try { merged = OneFace(faces, members, carry, uses, Seen, SamePlace); }
            catch (KernelException) { }
            if (merged != null) result.Add(merged);
            else result.AddRange(members.Select(m => faces[m]));
        }
        return result;
    }

    /// <summary>The faces of one group as a single face on the first one's surface, or null if they do not make one region.</summary>
    private static Face? OneFace(List<Face> faces, List<int> members, Carry?[] carry, Dictionary<Edge, List<(int F, Coedge C)>> uses,
        Func<int, Coedge, Carry, (Curve2 Pc, bool Forward)> seen, Func<Coedge, Curve2, Curve2, bool> samePlace)
    {
        var root = faces[members[0]];
        var inGroup = new HashSet<int>(members);
        // What is left of the boundaries: every coedge but those of an edge with the group on both sides of it at
        // the same place in (u, v).
        var nodes = new List<PlaneSplit.Node>();
        var halves = new List<PlaneSplit.Half>();
        PlaneSplit.Node NodeAt(Vertex v, Vec2d uv)
        {
            foreach (var x in nodes)
                if (ReferenceEquals(x.V, v) && Vec2d.Distance(x.Uv, uv) <= 1e-7 * (1 + uv.Length)) return x;
            var made = new PlaneSplit.Node { V = v, Uv = uv };
            nodes.Add(made);
            return made;
        }
        foreach (int m in members)
            foreach (var c in faces[m].Loops.SelectMany(l => l.Coedges))
            {
                var (pc, forward) = seen(m, c, carry[m]!);
                var e = c.Edge;
                if (!e.IsDegenerate && uses[e].Count == 2)
                {
                    var other = ReferenceEquals(uses[e][0].C, c) ? uses[e][1] : uses[e][0];
                    if (inGroup.Contains(other.F) && samePlace(c, pc, seen(other.F, other.C, carry[other.F]!).Pc)) continue;
                }
                var h = new PlaneSplit.Half
                {
                    E = e, Forward = forward, Pc = pc,
                    From = NodeAt(forward ? e.V0 : e.V1, pc.At(forward ? e.T0 : e.T1)), To = NodeAt(forward ? e.V1 : e.V0, pc.At(forward ? e.T1 : e.T0)),
                };
                h.From.Out.Add(h); halves.Add(h);
            }
        if (halves.Count == 0) return null;
        var loops = new List<(Loop Loop, double Area)>();
        foreach (var start in halves)
        {
            if (start.Used) continue;
            var walk = new List<PlaneSplit.Half>();
            var cur = start;
            do
            {
                if (cur.Used || walk.Count > halves.Count) return null;
                cur.Used = true; walk.Add(cur);
                cur = PlaneSplit.Next(cur);
            } while (!ReferenceEquals(cur, start));
            var loop = new Loop(walk.Select(h => new Coedge(h.E, h.Forward, h.Pc)));
            loops.Add((loop, loop.UvArea()));
        }
        // One region has one outline; the other loops are holes in it.
        if (loops.Count(l => l.Area > 0) != 1) return null;
        return new Face(root.Surface, root.Sense, loops.OrderByDescending(l => l.Area).Select(l => l.Loop));
    }

    private static List<Face> JoinEdges(List<Face> faces, double tol)
    {
        faces = faces.Select(JoinPoleSides).ToList();
        for (int round = 0; round < 10000; round++)
        {
            var uses = new Dictionary<Edge, List<(int F, int L, int K)>>(ReferenceEqualityComparer.Instance);
            var at = new Dictionary<Vertex, List<Edge>>(ReferenceEqualityComparer.Instance);
            for (int f = 0; f < faces.Count; f++)
                for (int l = 0; l < faces[f].Loops.Count; l++)
                    for (int k = 0; k < faces[f].Loops[l].Coedges.Count; k++)
                    {
                        var e = faces[f].Loops[l].Coedges[k].Edge;
                        if (!uses.TryGetValue(e, out var list))
                        {
                            uses[e] = list = new();
                            foreach (var v in new[] { e.V0, e.V1 }.Distinct())
                            {
                                if (!at.TryGetValue(v, out var here)) at[v] = here = new();
                                here.Add(e);
                            }
                        }
                        list.Add((f, l, k));
                    }
            bool joined = false;
            foreach (var (v, here) in at)
            {
                if (here.Count != 2 || here.Any(e => e.IsDegenerate || ReferenceEquals(e.V0, e.V1) || uses[e].Count != 2)) continue;
                if (TryJoin(faces, uses, v, here[0], here[1], tol) || TryJoin(faces, uses, v, here[1], here[0], tol)) { joined = true; break; }
            }
            if (!joined) break;
        }
        return faces;
    }

    /// <summary>Replaces edges a and b, which meet at v and nowhere else is anything joined to v, by one edge on a's curve, if b lies on it.</summary>
    private static bool TryJoin(List<Face> faces, Dictionary<Edge, List<(int F, int L, int K)>> uses, Vertex v, Edge a, Edge b, double tol)
    {
        var curve = a.Curve!;
        bool onward = ReferenceEquals(a.V1, v);
        var far = ReferenceEquals(b.V0, v) ? b.V1 : b.V0;
        double turn = curve is Ellipse3 ? MathX.TwoPi : 0;
        double joint = onward ? a.T1 : a.T0, sign = onward ? 1 : -1;
        // b's points in a's parameter, each one further on than the last.
        double last = joint;
        var along = new List<double>();
        for (int i = 1; i <= 4; i++)
        {
            var p = i == 4 ? far.P : b.Curve!.At(ReferenceEquals(b.V0, v) ? b.T0 + (b.T1 - b.T0) * i / 4 : b.T1 - (b.T1 - b.T0) * i / 4);
            double t = curve.ParamOf(p, last);
            if (turn > 0) while (sign * (t - last) <= 1e-12) t += sign * turn;
            if (sign * (t - last) <= 1e-12 || Vec3d.Distance(curve.At(t), p) > 8 * tol) return false;
            along.Add(last = t);
        }
        double end = last;
        // Round a whole circle and back to a's other end: exactly one turn.
        var first = onward ? a.V0 : a.V1;
        if (ReferenceEquals(far, first)) { if (turn == 0) return false; end = (onward ? a.T0 : a.T1) + sign * turn; }
        if (turn > 0 && Math.Abs(end - (onward ? a.T0 : a.T1)) > turn + 1e-9) return false;
        var whole = onward ? new Edge(curve, a.T0, end, a.V0, far, Math.Max(a.Slack, b.Slack)) : new Edge(curve, end, a.T1, far, a.V1, Math.Max(a.Slack, b.Slack));

        // In each face using them, a and b are neighbours in a loop; the new edge takes their place there, with a's
        // trace run on over b's stretch.
        var changes = new List<(int F, int L, int Ka, int Kb, Coedge New)>();
        foreach (var (f, l, k) in uses[a])
        {
            var loop = faces[f].Loops[l].Coedges;
            var ca = loop[k];
            // Travelling towards v along a, b comes next; travelling away from it, b came before.
            int kb = (ca.Forward == onward) ? (k + 1) % loop.Count : (k + loop.Count - 1) % loop.Count;
            var cb = loop[kb];
            if (kb == k || !ReferenceEquals(cb.Edge, b)) return false;
            var surface = faces[f].Surface;
            var jointUv = ca.Pcurve.At(joint);
            var farUv = cb.Pcurve.At(ReferenceEquals(b.V0, v) ? b.T1 : b.T0);
            Curve2? pc = null;
            // a's own trace, if it simply runs on (a straight line or a circle in (u, v) does).
            if (ca.Pcurve is Line2 or Ellipse2 && Vec2d.Distance(ca.Pcurve.At(end), farUv) <= 1e-7 * (1 + farUv.Length)
                && Vec3d.Distance(surface.At(ca.Pcurve.At(along[1]).X, ca.Pcurve.At(along[1]).Y), curve.At(along[1])) <= 8 * tol) pc = ca.Pcurve;
            else
            {
                double tm = 0.5 * (whole.T0 + whole.T1);
                // Worked out afresh, starting from whichever of the two old traces covers the new middle.
                var near = sign * (tm - joint) <= 0 ? ca.Pcurve.At(tm) : surface.Inverse(curve.At(tm), jointUv);
                var made = PlaneSplit.Pcurve(surface, curve, whole.T0, whole.T1, near);
                if (Vec2d.Distance(made.At(joint), jointUv) <= 1e-7 * (1 + jointUv.Length) && Vec2d.Distance(made.At(end), farUv) <= 1e-7 * (1 + farUv.Length)) pc = made;
            }
            if (pc == null) return false;
            changes.Add((f, l, k, kb, new Coedge(whole, ca.Forward, pc)));
        }
        if (changes.Count != 2 || uses[b].Any(u => !changes.Any(c => c.F == u.F && c.L == u.L && c.Kb == u.K))) return false;

        foreach (var group in changes.GroupBy(c => c.F))
        {
            var face = faces[group.Key];
            var loops = face.Loops.Select(l => l.Coedges.ToList()).ToList();
            // Per loop, later positions first, so earlier ones keep their place.
            foreach (var perLoop in group.GroupBy(c => c.L))
            {
                var list = loops[perLoop.Key];
                var drop = new HashSet<int>();
                foreach (var c in perLoop) { list[c.Ka] = c.New; drop.Add(c.Kb); }
                loops[perLoop.Key] = list.Where((_, i) => !drop.Contains(i)).ToList();
            }
            faces[group.Key] = new Face(face.Surface, face.Sense, loops.Select(l => new Loop(l)));
        }
        return true;
    }

    /// <summary>Stretches of a pole's side that follow each other in a loop (left by merging faces round the pole) made one.</summary>
    private static Face JoinPoleSides(Face face)
    {
        if (!face.Loops.Any(l => l.Coedges.Count(c => c.Edge.IsDegenerate) > 1)) return face;
        var loops = new List<Loop>();
        foreach (var loop in face.Loops)
        {
            var list = loop.Coedges.ToList();
            for (int guard = 0; guard < 1000; guard++)
            {
                int k = Enumerable.Range(0, list.Count).FirstOrDefault(i => list.Count > 1 && list[i].Edge.IsDegenerate && list[(i + 1) % list.Count].Edge.IsDegenerate
                    && ReferenceEquals(list[i].Edge.V0, list[(i + 1) % list.Count].Edge.V0), -1);
                if (k < 0) break;
                Coedge a = list[k], b = list[(k + 1) % list.Count];
                Vec2d from = a.Pcurve.At(a.Forward ? a.Edge.T0 : a.Edge.T1), mid = a.Pcurve.At(a.Forward ? a.Edge.T1 : a.Edge.T0), to = b.Pcurve.At(b.Forward ? b.Edge.T1 : b.Edge.T0);
                if (Vec2d.Distance(mid, b.Pcurve.At(b.Forward ? b.Edge.T0 : b.Edge.T1)) > 1e-7 * (1 + mid.Length)) break;
                // One stretch from the start of the first to the end of the second, run over the parameter 0 to 1.
                var side = new Coedge(new Edge(null, 0, 1, a.Edge.V0, a.Edge.V0), true, new Line2(from, to - from));
                list[k] = side; list.RemoveAt((k + 1) % list.Count);
            }
            loops.Add(new Loop(list));
        }
        return new Face(face.Surface, face.Sense, loops);
    }
}
