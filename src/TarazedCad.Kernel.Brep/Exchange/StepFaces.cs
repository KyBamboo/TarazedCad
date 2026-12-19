using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// STEP import, part 3: each face's boundary in the (u, v) plane of its surface.
//
// The file says which edges go round a face, in order. This kernel also needs each edge's trace in the face's own
// parameter plane (its "pcurve"), and the traces have to join up into closed loops there. On a flat face that is
// just the edges seen in the plane. On a surface that closes on itself it takes more care, because a point of the
// surface has many (u, v): one per turn. So a loop is followed edge by edge ("chained"): each edge's trace is slid
// by whole turns to start where the one before ended.
//
// Following a loop round tells what kind it is:
//
//   * it comes back to where it started in (u, v): an ordinary boundary (the outer one, or the rim of a hole);
//   * it comes back one whole turn further on: it goes right round the surface (the rim of a cylinder's end).
//
// Loops of the second kind cannot bound a face of this kernel on their own. The surface is cut open along a seam,
// an edge used twice by the same face (once at each side of the cut), running from one such loop to the other, or
// to the point where the surface closes (a cone's tip, a ball's pole). Files written by OpenCascade already have
// the seam; files from kernels that do without get one here (Seamed). A ball or ring with no edges at all is cut
// open the way this kernel's own are (Whole).
//
// Where a loop passes through a point at which the surface shrinks to nothing (a pole, a tip), u jumps there: the
// edge arriving has one longitude, the edge leaving another. This kernel fills the jump with a collapsed edge that
// runs along the shrunken side of the (u, v) rectangle (Join).

internal sealed partial class StepSolid
{
    /// <summary>One step round a face's boundary: an edge with its trace in the face's (u, v) plane, or a collapsed edge at a pole.</summary>
    private sealed class Use
    {
        public E? Edge;
        /// <summary>The loop runs along the edge from A to B.</summary>
        public bool Fwd;
        public Curve2 Pc = null!;
        /// <summary>A collapsed edge instead: at this corner, from u = Ua to u = Ub along v = Vp.</summary>
        public V? Pole;
        public double Ua, Ub, Vp;

        public Vec2d Start => Pole != null ? new Vec2d(Ua, Vp) : Pc.At(Fwd ? Edge!.T0 : Edge!.T1);
        public Vec2d End => Pole != null ? new Vec2d(Ub, Vp) : Pc.At(Fwd ? Edge!.T1 : Edge!.T0);
        public Vec2d Mid => Pole != null ? new Vec2d(0.5 * (Ua + Ub), Vp) : Pc.At(0.5 * (Edge!.T0 + Edge.T1));
        public V From => Pole ?? (Fwd ? Edge!.A : Edge!.B);
        public V To => Pole ?? (Fwd ? Edge!.B : Edge!.A);
        public Use Turned() => Pole != null ? new Use { Pole = Pole, Ua = Ub, Ub = Ua, Vp = Vp } : new Use { Edge = Edge, Fwd = !Fwd, Pc = Pc };
    }

    /// <summary>A loop followed round in (u, v). Ku, Kv: how many whole turns further on in u and v it ends than it began.</summary>
    private sealed class Chain
    {
        public List<Use> Uses = new();
        public int Ku, Kv;
        /// <summary>It passes through a pole or tip (it has collapsed edges).</summary>
        public bool Poles;
    }

    private readonly Dictionary<F, List<Chain>> _chains = new(ReferenceEqualityComparer.Instance);
    /// <summary>Each face's finished boundary: the outer loop first, then the holes.</summary>
    private readonly Dictionary<F, List<List<Use>>> _bounds = new(ReferenceEqualityComparer.Instance);
    /// <summary>Edges that were divided in two (to let a seam end on them), with their halves in order.</summary>
    private readonly Dictionary<E, (E First, E Second)> _split = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// How far on in u the surface comes round to itself (0: it does not). An ellipse pushed along a line closes too,
    /// though the kernel's surface for it does not say so.
    /// </summary>
    private static double PeriodU(Surface s) => s.UPeriod > 0 ? s.UPeriod : s is ExtrusionSurface { Basis: Ellipse3 } ? MathX.TwoPi : 0;
    private static double PeriodV(Surface s) => s.VPeriod;

    /// <summary>True where the surface shrinks to a point: its line of constant v there has no length (a pole, a tip).</summary>
    private bool Collapsed(Surface s, Vec2d uv)
    {
        if (s is PlaneSurface or CylinderSurface or ExtrusionSurface) return false;
        s.Eval(uv.X, uv.Y, out _, out var su, out _);
        return su.Length <= _tol;
    }

    /// <summary>The edge's trace in the surface's (u, v) plane, on the turn nearest to <paramref name="hint"/>.</summary>
    private Curve2 Pcurve(Surface s, E e, Vec2d hint)
    {
        if (s is PlaneSurface plane) return Make.OnPlane(plane, e.Curve!);
        var traced = PlaneSplit.Pcurve(s, e.Curve!, e.T0, e.T1, s.Inverse(e.Curve!.At(0.5 * (e.T0 + e.T1)), hint), quick: true);
        if (traced is ProjectedCurve2 projected && s is FreeSurface && (Collapsed(s, traced.At(e.T0)) || Collapsed(s, traced.At(e.T1))))
            return IntoPole(s, e, projected) ?? traced;
        // (An edge that lies on the surface has a trace that does: where the trace as followed does not, see Refound.)
        if (traced is ProjectedCurve2 followed && s is FreeSurface && followed.Refound(Math.Max(_tol, e.Slack)) is { } found) return found;
        return traced;
    }

    /// <summary>
    /// The trace of an edge that runs into a point where a free-form surface shrinks to nothing, along one of the
    /// surface's own lines of constant u (the usual case: the seam or a side of a patch that ends in a point).
    /// </summary>
    /// <remarks>
    /// At such a point u means nothing, and close to it the search for a point's (u, v) leaves u wherever it
    /// happens to stop, so a traced curve wanders in u there and the loop no longer joins up in the (u, v) plane.
    /// (A ball or cone has a formula that says "keep the u you came with"; a spline surface has none.) Here u is
    /// read off the middle of the edge, where it is sound, and the trace is built as that constant u with v as a
    /// smooth function of the edge's parameter. Null when u is not constant along the edge.
    /// </remarks>
    private Curve2? IntoPole(Surface s, E e, ProjectedCurve2 traced)
    {
        var curve = e.Curve!;
        double a = e.T0, b = e.T1, u0 = traced.At(0.5 * (a + b)).X;
        for (int k = 2; k <= 6; k++)
            if (Math.Abs(traced.At(a + (b - a) * k / 8).X - u0) > 1e-9 * (1 + Math.Abs(u0))) return null;
        if (s is FreeSurface free)
        {
            // (On the surface's own first or last line exactly, where that is what it is: the seam.)
            if (Math.Abs(u0 - free.UFirst) < 1e-9) u0 = free.UFirst;
            if (Math.Abs(u0 - free.ULast) < 1e-9) u0 = free.ULast;
        }
        // v and its rate of change at an edge parameter: the v of the edge's point (sound even at the pole, where
        // only u is lost), and how fast the edge moves along the surface's v direction there.
        double vGuess = traced.At(0.5 * (a + b)).Y;
        (double V, double Rate) At(double t)
        {
            double v = t == a ? traced.At(a).Y : t == b ? traced.At(b).Y : s.Inverse(curve.At(t), new Vec2d(u0, vGuess)).Y;
            s.Eval(u0, v, out _, out _, out var sv);
            return (v, Vec3d.Dot(curve.Deriv(t), sv) / sv.LengthSquared);
        }
        var ts = Enumerable.Range(0, 9).Select(i => i == 8 ? b : a + (b - a) * i / 8).ToList();
        for (int round = 0; round < 12; round++)
        {
            // A smooth curve (u0, v(t)) through the values with their rates, as a cubic spline in the edge's own parameter.
            var at = ts.Select(At).ToList();
            var knots = new List<double> { a, a, a, a };
            var poles = new List<Vec2d> { new(u0, at[0].V) };
            for (int i = 1; i < ts.Count; i++)
            {
                double h = ts[i] - ts[i - 1];
                poles.Add(new Vec2d(u0, at[i - 1].V + at[i - 1].Rate * h / 3)); poles.Add(new Vec2d(u0, at[i].V - at[i].Rate * h / 3)); poles.Add(new Vec2d(u0, at[i].V));
                for (int k = 0; k < (i == ts.Count - 1 ? 4 : 3); k++) knots.Add(ts[i]);
            }
            var fitted = new BSpline2(3, knots.ToArray(), poles.ToArray());
            // Where the surface at the fitted (u, v) is not the edge's point, half way between two values, one more value there.
            var more = new List<double>();
            for (int i = 1; i < ts.Count; i++)
            {
                double t = 0.5 * (ts[i - 1] + ts[i]);
                var uv = fitted.At(t);
                double off = Vec3d.Distance(s.At(uv.X, uv.Y), curve.At(t));
                if (off > 0.3 * _tol && ts.Count > 64) return null;       // the edge is not on that line of the surface after all
                if (off > 0.01 * _tol) more.Add(t);
            }
            if (more.Count == 0) return fitted;
            ts.AddRange(more);
            ts.Sort();
        }
        return null;
    }

    /// <summary>
    /// A face on a surface that closes on itself is laid out on the surface's own turn: its boundary slid by whole
    /// turns until its middle is within the surface's range (from nought once round, on a cylinder, cone, ball
    /// or ring; a spline surface's own range).
    /// </summary>
    /// <remarks>
    /// Following a boundary round such a surface may start it a turn before or after: the place of the first
    /// edge's middle is as near one way round as the other. The surface is the same there, and this kernel does
    /// not mind. But a spline surface's numbers are then not the ones it is written with, and OpenCascade, handed
    /// a face of a spline surface a whole turn before the surface's range, says the solid is invalid.
    /// </remarks>
    private void IntoRange(F f)
    {
        double period = PeriodU(f.S);
        if (!(period > 0)) return;
        double first = f.S is FreeSurface free ? free.UFirst : 0, low = double.MaxValue, high = double.MinValue;
        foreach (var loop in _bounds[f])
            foreach (var p in Polygon(loop)) { low = Math.Min(low, p.X); high = Math.Max(high, p.X); }
        if (!(high >= low)) return;
        double turns = Math.Round((0.5 * (low + high) - (first + 0.5 * period)) / period);
        if (turns == 0) return;
        var slid = new HashSet<Use>(ReferenceEqualityComparer.Instance);
        foreach (var loop in _bounds[f])
            foreach (var use in loop)
                if (slid.Add(use)) Shift(use, new Vec2d(-turns * period, 0));
    }

    /// <summary>Slides a step by whole turns (or a collapsed edge along with its loop).</summary>
    private static void Shift(Use u, Vec2d by)
    {
        if (by.X == 0 && by.Y == 0) return;
        if (u.Pole != null) { u.Ua += by.X; u.Ub += by.X; u.Vp += by.Y; return; }
        u.Pc = u.Pc switch
        {
            Line2 l => new Line2(l.P + by, l.D),
            ProjectedCurve2 p => new ProjectedCurve2(p.Surface, p.Curve, p.T0, p.T1, p.Middle + by),
            BSpline2 b => new BSpline2(b.Curve.Degree, b.Curve.Knots, b.Curve.Poles.Select(q => q.XY + by).ToArray(), b.Curve.Weights),
            _ => throw Declined("one of its faces could not be laid out on its surface"),
        };
    }

    private static List<Use> Reverse(List<Use> uses) => Enumerable.Reverse(uses).Select(u => u.Turned()).ToList();

    // ------------------------------------------------------------------------------------------------ chaining

    /// <summary>The face's loops, each followed round in (u, v).</summary>
    private List<Chain> ChainsOf(F f)
    {
        var chains = new List<Chain>();
        foreach (var l in f.Loops)
        {
            if (l.Items.Count == 0) continue;
            var chain = TryChain(f.S, l.Items);
            // A loop through a pole has to come back to where it started. Which way u jumps at the pole depends
            // on which way round the loop runs, so a loop written the wrong way round shows up here as one that
            // does not: it is followed the other way round.
            bool Sound(Chain? c) => c != null && !(c.Poles && (c.Ku != 0 || c.Kv != 0));
            if (!Sound(chain))
            {
                var back = TryChain(f.S, Backwards(l.Items));
                if (Sound(back)) chain = back;
            }
            if (!Sound(chain)) throw Declined("the edges round one of its faces do not join up into a closed boundary");
            chains.Add(chain!);
        }
        return chains;
    }

    /// <summary>Follows the edges round in (u, v); null when two edges that should join do not.</summary>
    private Chain? TryChain(Surface s, List<(E Edge, bool Fwd)> items)
    {
        var chain = new Chain();
        Use? prev = null;
        foreach (var (e, fwd) in items)
        {
            var use = new Use { Edge = e, Fwd = fwd, Pc = Pcurve(s, e, prev?.End ?? Blind(s)) };
            if (prev != null && !Join(s, prev, use, chain)) return null;
            chain.Uses.Add(use);
            prev = use;
        }
        // Back to the start: the first edge again, slid to follow the last. How far it had to slide is how many
        // whole turns the loop has gone round.
        var first = chain.Uses[0];
        var again = new Use { Edge = first.Edge, Fwd = first.Fwd, Pc = first.Pc };
        if (!Join(s, prev!, again, chain)) return null;
        double pu = PeriodU(s), pv = PeriodV(s);
        var turns = again.Start - first.Start;
        chain.Ku = pu > 0 ? (int)Math.Round(turns.X / pu) : 0;
        chain.Kv = pv > 0 ? (int)Math.Round(turns.Y / pv) : 0;
        var left = turns - new Vec2d(chain.Ku * pu, chain.Kv * pv);
        return left.Length <= 1e-6 * Math.Max(1, first.Start.Length) ? chain : null;
    }

    /// <summary>
    /// Slides <paramref name="next"/> by whole turns to start where <paramref name="prev"/> ends, and where they meet
    /// at a pole adds the collapsed edge that takes u from the one's longitude to the other's. False when they do not meet.
    /// </summary>
    private bool Join(Surface s, Use prev, Use next, Chain chain)
    {
        double pu = PeriodU(s), pv = PeriodV(s);
        Vec2d a = prev.End, apart = a - next.Start;
        Shift(next, new Vec2d(pu > 0 ? Math.Round(apart.X / pu) * pu : 0, pv > 0 ? Math.Round(apart.Y / pv) * pv : 0));
        Vec2d b = next.Start;
        if (!Collapsed(s, a))
        {
            if (Vec2d.Distance(a, b) <= 1e-6 * Math.Max(1, Math.Max(a.Length, b.Length))) return true;
            // Or the same place on the surface as nearly as the solid is measured at all. (A surface's numbers can
            // run far faster than the surface does: a round half a millimetre across written from 0 to 75. An edge
            // a millionth of a millimetre beside such a surface, which is how exactly another program's circle
            // lies on its own fourteenth-degree copy of one, ends a ten-thousandth further along in those numbers.)
            s.Eval(a.X, a.Y, out _, out var su, out var sv);
            return (su * (b.X - a.X) + sv * (b.Y - a.Y)).Length <= _tol;
        }

        if (Math.Abs(b.Y - a.Y) > 1e-6 * Math.Max(1, Math.Abs(a.Y))) return false;
        double jump = b.X - a.X;
        if (pu > 0)
        {
            // The collapsed edge lies along the side of the (u, v) rectangle that the pole is. With the face on a
            // loop's left, the bottom side (the face above it, at larger v) is run in the direction of growing u
            // and the top side the other way. The same edge arriving and leaving (a seam) means a whole turn.
            double side = next.Mid.Y - a.Y;
            if (Math.Abs(side) < 1e-9) side = prev.Mid.Y - a.Y;
            int want = side > 0 ? 1 : -1;
            // (Told by the edge itself, not by the numbers: after a repair the two longitudes of a seam can differ by a hair.)
            if (ReferenceEquals(prev.Edge, next.Edge) || Math.Abs(jump) < 1e-9) jump = want * pu;
            else if (Math.Sign(jump) != want) jump += want * pu;
            Shift(next, new Vec2d(a.X + jump - b.X, 0));
        }
        if (Math.Abs(jump) > 1e-12)
        {
            chain.Uses.Add(new Use { Pole = prev.To, Ua = a.X, Ub = a.X + jump, Vp = a.Y });
            chain.Poles = true;
        }
        return true;
    }

    // ------------------------------------------------------------------------------------------------ polygons

    /// <summary>The loop as a polygon in (u, v): straight steps as they are, curved ones as 24 short pieces.</summary>
    private static List<Vec2d> Polygon(IEnumerable<Use> uses)
    {
        var poly = new List<Vec2d>();
        foreach (var u in uses)
        {
            if (u.Pole != null || u.Pc is Line2) { poly.Add(u.Start); continue; }
            double from = u.Fwd ? u.Edge!.T0 : u.Edge!.T1, to = u.Fwd ? u.Edge.T1 : u.Edge.T0;
            for (int i = 0; i < 24; i++) poly.Add(u.Pc.At(from + (to - from) * i / 24));
        }
        return poly;
    }

    /// <summary>Signed area: positive when the polygon runs counter-clockwise.</summary>
    private static double Area(List<Vec2d> poly)
    {
        double twice = 0;
        for (int i = 0; i < poly.Count; i++) { Vec2d p = poly[i], q = poly[(i + 1) % poly.Count]; twice += p.X * q.Y - p.Y * q.X; }
        return 0.5 * twice;
    }

    private static bool Inside(List<Vec2d> poly, Vec2d p)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            Vec2d a = poly[i], b = poly[j];
            if (a.Y > p.Y != b.Y > p.Y && p.X < a.X + (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y)) inside = !inside;
        }
        return inside;
    }

    /// <summary>The loop slid by whole turns to lie inside the outer boundary (a hole followed on its own may have come out a turn away).</summary>
    private static List<Use> Within(Surface s, List<Use> uses, List<Vec2d> frame)
    {
        double pu = PeriodU(s), pv = PeriodV(s);
        if (pu == 0 && pv == 0) return uses;
        var at = uses[0].Mid;
        foreach (int ku in pu > 0 ? new[] { 0, 1, -1, 2, -2 } : new[] { 0 })
            foreach (int kv in pv > 0 ? new[] { 0, 1, -1, 2, -2 } : new[] { 0 })
            {
                var by = new Vec2d(ku * pu, kv * pv);
                if (!Inside(frame, at + by)) continue;
                foreach (var u in uses) Shift(u, by);
                return uses;
            }
        throw Declined("a hole in one of its faces is not inside the face");
    }

    // ------------------------------------------------------------------------------------------------ boundaries

    /// <summary>The face's finished boundary, outer loop first: its chains put in order, with a seam added if it needs one.</summary>
    private List<List<Use>> Bound(F f)
    {
        var chains = _chains[f];
        // (An edge of this face may have been divided since it was chained, for a neighbouring face's seam.)
        foreach (var c in chains) c.Uses = Expand(c.Uses);
        var plain = chains.Where(c => c.Ku == 0 && c.Kv == 0).ToList();
        var roundU = chains.Where(c => Math.Abs(c.Ku) == 1 && c.Kv == 0).ToList();
        var roundV = chains.Where(c => c.Ku == 0 && Math.Abs(c.Kv) == 1).ToList();
        if (plain.Count + roundU.Count + roundV.Count != chains.Count || (roundU.Count > 0 && roundV.Count > 0))
            throw Declined("one of its faces has a boundary that winds round its surface in a way that is not read");
        if (roundU.Count == 0 && roundV.Count == 0)
            return plain.Count == 0 ? new List<List<Use>> { Whole(f, 0, 0) } : Plain(f, plain);
        bool alongV = roundV.Count > 0;
        var round = alongV ? roundV : roundU;
        if (round.Count > 2) throw Declined("one of its faces has more than two boundaries that go right round its surface");
        return Seamed(f, round, plain, alongV, f.Loops.FirstOrDefault(l => l.Point != null)?.Point);
    }

    /// <summary>A face whose loops all close in (u, v): the largest is the outer one, the others holes in it.</summary>
    private List<List<Use>> Plain(F f, List<Chain> plain)
    {
        var s = f.S;
        var polys = plain.Select(c => Polygon(c.Uses)).ToList();
        var areas = polys.Select(Area).ToList();
        var loops = new List<List<Use>>();
        // On a ball or a ring a closed loop has a face on either side of it: the patch inside, or all the rest of
        // the surface. Only the way the file runs the loop says which (the face is on its left).
        if (s is SphereSurface or TorusSurface)
        {
            f.Trusted = true;
            // (A loop that reaches right round the surface is not a hole: it is the cut-open surface's own outline,
            // whichever way the file happens to list its edges.)
            bool Hole(List<Vec2d> p) => p.Max(q => q.X) - p.Min(q => q.X) < MathX.TwoPi - 1e-6 && (s is SphereSurface || p.Max(q => q.Y) - p.Min(q => q.Y) < MathX.TwoPi - 1e-6);
            if (areas.All(a => a < 0) && polys.All(Hole))
            {
                // Every loop is the rim of a hole: the face is the whole surface but for the holes. It is cut
                // open (as a whole ball or ring is) along lines that miss the holes.
                double u0 = ClearOf(polys.Select(p => p.Select(q => q.X)), MathX.TwoPi), v0 = s is TorusSurface ? ClearOf(polys.Select(p => p.Select(q => q.Y)), MathX.TwoPi) : 0;
                loops.Add(Whole(f, u0, v0));
                var all = Polygon(loops[0]);
                foreach (var c in plain) loops.Add(Within(s, c.Uses, all));
                return loops;
            }
        }
        int outer = 0;
        for (int i = 1; i < areas.Count; i++) if (Math.Abs(areas[i]) > Math.Abs(areas[outer])) outer = i;
        // The outer loop counter-clockwise, holes clockwise, whichever way the file wrote them.
        loops.Add(areas[outer] < 0 ? Reverse(plain[outer].Uses) : plain[outer].Uses);
        for (int i = 0; i < plain.Count; i++)
            if (i != outer) loops.Add(Within(s, areas[i] > 0 ? Reverse(plain[i].Uses) : plain[i].Uses, polys[outer]));
        return loops;
    }

    /// <summary>
    /// A value (taken round a circle of the given period) that none of the loops reaches: the middle of the widest
    /// stretch they leave free. Each loop is given by its values of the coordinate.
    /// </summary>
    private static double ClearOf(IEnumerable<IEnumerable<double>> loops, double period)
    {
        // Each loop covers a stretch [lo, hi] of the coordinate; stretches are compared from where they start, round the circle.
        var covered = loops.Select(l => (Lo: l.Min(), Hi: l.Max())).Select(c => (Start: c.Lo - Math.Floor(c.Lo / period) * period, Length: c.Hi - c.Lo)).OrderBy(c => c.Start).ToList();
        if (covered.Count == 0) return 0;
        if (covered.Any(c => c.Length >= period)) throw Declined("no place was found to cut one of its faces open along a seam");
        double best = -1, at = 0, reach = covered.Max(c => c.Start + c.Length) - period;      // how far the last stretches reach round past zero
        foreach (var c in covered)
        {
            if (c.Start - reach > best) { best = c.Start - reach; at = reach + 0.5 * (c.Start - reach); }
            reach = Math.Max(reach, c.Start + c.Length);
        }
        if (!(best > 1e-6)) throw Declined("no place was found to cut one of its faces open along a seam");
        return at;
    }

    /// <summary>
    /// The boundary of a whole ball or ring, cut open at u0 (and a ring at v0 as well) the way this kernel's own
    /// are: a ball along one line from pole to pole, with a collapsed edge at each pole; a ring along one circle
    /// each way.
    /// </summary>
    private List<Use> Whole(F f, double u0, double v0)
    {
        const double turn = MathX.TwoPi, quarter = Math.PI / 2;
        switch (f.S)
        {
            case SphereSurface s:
            {
                V south = new() { P = s.At(u0, -quarter) }, north = new() { P = s.At(u0, quarter) };
                var seam = new E { Curve = Iso(s, false, u0), T0 = -quarter, T1 = quarter, A = south, B = north, Uses = 2 };
                Repaired("seams added to faces that close on themselves");
                return new List<Use>
                {
                    new() { Pole = south, Ua = u0, Ub = u0 + turn, Vp = -quarter },
                    new() { Edge = seam, Fwd = true, Pc = IsoLine(false, u0 + turn) },
                    new() { Pole = north, Ua = u0 + turn, Ub = u0, Vp = quarter },
                    new() { Edge = seam, Fwd = false, Pc = IsoLine(false, u0) },
                };
            }
            case TorusSurface s when Math.Abs(s.R) > s.Rt:
            {
                V corner = new() { P = s.At(u0, v0) };
                var ring = new E { Curve = Iso(s, true, v0), T0 = u0, T1 = u0 + turn, A = corner, B = corner, Uses = 2 };
                var tube = new E { Curve = Iso(s, false, u0), T0 = v0, T1 = v0 + turn, A = corner, B = corner, Uses = 2 };
                Repaired("seams added to faces that close on themselves");
                return new List<Use>
                {
                    new() { Edge = ring, Fwd = true, Pc = IsoLine(true, v0) },
                    new() { Edge = tube, Fwd = true, Pc = IsoLine(false, u0 + turn) },
                    new() { Edge = ring, Fwd = false, Pc = IsoLine(true, v0 + turn) },
                    new() { Edge = tube, Fwd = false, Pc = IsoLine(false, u0) },
                };
            }
            default: throw Declined("one of its faces has no boundary");
        }
    }

    /// <summary>The trace of a seam: the line u = w (its parameter is v), or with <paramref name="alongV"/> the line v = w (its parameter is u).</summary>
    private static Line2 IsoLine(bool alongV, double w) => alongV ? new Line2(new Vec2d(0, w), new Vec2d(1, 0)) : new Line2(new Vec2d(w, 0), new Vec2d(0, 1));

    /// <summary>
    /// The surface's line of constant u = w as a curve whose parameter is v; with <paramref name="alongV"/> (a ring
    /// only) its circle of constant v = w, whose parameter is u. Null for a surface this is not worked out for.
    /// </summary>
    private static Curve3? Iso(Surface s, bool alongV, double w)
    {
        double c = Math.Cos(w), n = Math.Sin(w);
        if (alongV) return s is TorusSurface ring ? new Ellipse3(ring.O + ring.C * (ring.Rt * n), ring.A * (ring.R + ring.Rt * c), ring.B * (ring.R + ring.Rt * c)) : null;
        switch (s)
        {
            case CylinderSurface y: return new Line3(y.O + y.A * c + y.B * n, y.C);
            case ConeSurface k: { var radial = k.A * c + k.B * n; return new Line3(k.O + radial * k.R0, radial * k.DR + k.C); }
            case SphereSurface b: return new Ellipse3(b.O, b.A * c + b.B * n, b.C);
            case TorusSurface t: { var radial = t.A * c + t.B * n; return new Ellipse3(t.O + radial * t.R, radial * t.Rt, t.C * t.Rt); }
            case RevolutionSurface r: return r.Gen.Transformed(r.Local * Mat4d.Rotate(Vec3d.UnitZ, w));
            case ExtrusionSurface x: return new Line3(x.Basis.At(w), x.D);
            case BSplineSurface b:
            {
                // The spline surface along v at this u: the control points of each row blended by the u basis.
                double u = w - Math.Floor((w - b.UFirst) / (b.ULast - b.UFirst)) * (b.ULast - b.UFirst);
                int p = b.UDegree, nu = b.Poles.GetLength(0), nv = b.Poles.GetLength(1), span = Geo.FindSpan(b.UKnots, p, nu, u);
                Span<double> basis = stackalloc double[p + 1], slope = stackalloc double[p + 1];
                Geo.BasisAndDeriv(b.UKnots, p, span, u, basis, slope);
                var poles = new Vec3d[nv];
                var weights = new double[nv];
                for (int j = 0; j < nv; j++)
                {
                    var sum = Vec3d.Zero; double weight = 0;
                    for (int i = 0; i <= p; i++)
                    {
                        double wi = basis[i] * (b.Weights?[span - p + i, j] ?? 1);
                        sum += b.Poles[span - p + i, j] * wi; weight += wi;
                    }
                    poles[j] = sum / weight; weights[j] = weight;
                }
                return new BSpline3(b.VDegree, b.VKnots, poles, b.Weights == null ? null : weights);
            }
            default: return null;
        }
    }

    // ------------------------------------------------------------------------------------------------ seams

    /// <summary>Where a loop passes the value w of the winding coordinate: on a step at parameter T, or exactly at a corner.</summary>
    private sealed record Cross(Use? Use, double T, V? Corner);

    /// <summary>
    /// The places where the loop passes w (in whole turns of it); null when one of them is too close to a corner to
    /// divide an edge at, yet not at the corner.
    /// </summary>
    private static List<Cross>? Crossings(Chain chain, double w, double period, Func<Vec2d, double> coordinate)
    {
        var found = new List<Cross>();
        // How far a value is from w, taking the nearest turn.
        double Off(double value) { double d = value - w; return d - Math.Round(d / period) * period; }
        void Corner(V v) { if (!found.Any(c => ReferenceEquals(c.Corner, v))) found.Add(new Cross(null, 0, v)); }
        const double at = 1e-10;
        foreach (var u in chain.Uses)
        {
            if (u.Pole != null) continue;
            var e = u.Edge!;
            const int n = 24;
            double tPrev = e.T0, gPrev = Off(coordinate(u.Pc.At(e.T0)));
            if (Math.Abs(gPrev) <= at) Corner(e.A);
            for (int i = 1; i <= n; i++)
            {
                double t = i == n ? e.T1 : e.T0 + (e.T1 - e.T0) * i / n, g = Off(coordinate(u.Pc.At(t)));
                if (Math.Abs(g) <= at) { if (i == n) Corner(e.B); else found.Add(new Cross(u, t, null)); }
                else if (Math.Abs(gPrev) > at && gPrev * g < 0 && Math.Abs(g - gPrev) < 0.5 * period)
                {
                    double lo = tPrev, hi = t, gLo = gPrev;
                    for (int it = 0; it < 60; it++)
                    {
                        double mid = 0.5 * (lo + hi), gm = Off(coordinate(u.Pc.At(mid)));
                        if (gm == 0) { lo = hi = mid; break; }
                        if (gm * gLo < 0) hi = mid; else { lo = mid; gLo = gm; }
                    }
                    double root = 0.5 * (lo + hi);
                    if (Math.Min(root - e.T0, e.T1 - root) < 1e-6 * (e.T1 - e.T0)) return null;
                    found.Add(new Cross(u, root, null));
                }
                tPrev = t; gPrev = g;
            }
        }
        return found;
    }

    /// <summary>Divides an edge at parameter t: a new corner there, and two edges for the one. The loops that use it are changed by <see cref="Expand"/>.</summary>
    private V SplitAt(E e, double t)
    {
        var mid = new V { P = e.Curve!.At(t) };
        _split[e] = (new E { Curve = e.Curve, T0 = e.T0, T1 = t, A = e.A, B = mid, Uses = 2 }, new E { Curve = e.Curve, T0 = t, T1 = e.T1, A = mid, B = e.B, Uses = 2 });
        return mid;
    }

    /// <summary>The loop with every divided edge replaced by its two halves, in the order the loop runs.</summary>
    private List<Use> Expand(List<Use> uses)
    {
        if (_split.Count == 0 || !uses.Any(u => u.Edge != null && _split.ContainsKey(u.Edge))) return uses;
        var result = new List<Use>();
        void Put(Use u)
        {
            if (u.Edge == null || !_split.TryGetValue(u.Edge, out var halves)) { result.Add(u); return; }
            // (A traced curve is stored for its edge's own stretch of the curve, so each half gets its own.)
            Use Half(E h) => new()
            {
                Edge = h, Fwd = u.Fwd,
                Pc = u.Pc is ProjectedCurve2 p ? new ProjectedCurve2(p.Surface, p.Curve, h.T0, h.T1, p.At(0.5 * (h.T0 + h.T1))) : u.Pc,
            };
            if (u.Fwd) { Put(Half(halves.First)); Put(Half(halves.Second)); }
            else { Put(Half(halves.Second)); Put(Half(halves.First)); }
        }
        foreach (var u in uses) Put(u);
        return result;
    }

    /// <summary>
    /// A face with loops that go right round its surface: two of them (the two rims of a cylinder's side), or one
    /// with the surface closing to a point on its other side (a cone with its tip, the cap of a ball). The surface is
    /// cut open along a seam from the one to the other, and the outer boundary becomes: along the first loop, up the
    /// seam, back along the second loop (or the collapsed edge at the point), down the seam.
    /// </summary>
    /// <param name="alongV">The loops go round in v (the short way round a ring) instead of in u.</param>
    /// <param name="point">The lone corner the file gives the face, if it does (the tip or pole).</param>
    private List<List<Use>> Seamed(F f, List<Chain> round, List<Chain> plain, bool alongV, V? point)
    {
        var s = f.S;
        // w: the coordinate the loops go round in; x: the other one.
        double period = alongV ? PeriodV(s) : PeriodU(s), crossPeriod = alongV ? PeriodU(s) : PeriodV(s);
        double W(Vec2d p) => alongV ? p.Y : p.X;
        double X(Vec2d p) => alongV ? p.X : p.Y;
        Vec2d Along(double w) => alongV ? new Vec2d(0, w) : new Vec2d(w, 0);
        Vec2d Across(double x) => alongV ? new Vec2d(x, 0) : new Vec2d(0, x);
        int K(Chain c) => alongV ? c.Kv : c.Ku;
        void Turn(Chain c) { c.Uses = Reverse(c.Uses); c.Ku = -c.Ku; c.Kv = -c.Kv; }
        double MeanX(Chain c) => Polygon(c.Uses).Average(X);
        KernelException NoSeam() => Declined("no place was found to cut one of its faces open along a seam");

        // plus: the loop that runs the way w grows; minus: the one that runs back. With the face on the left of
        // both, plus is the one at smaller x when the loops go round in u (the bottom of the rectangle) and at
        // larger x when they go round in v (its right side).
        Chain? plus = null, minus = null;
        double poleX = double.NaN;
        if (round.Count == 2)
        {
            Chain a = round[0], b = round[1];
            if (crossPeriod == 0)
            {
                // Which is which follows from where they lie; a loop written the wrong way round is turned.
                bool aPlus = alongV ? MeanX(a) > MeanX(b) : MeanX(a) < MeanX(b);
                plus = aPlus ? a : b; minus = aPlus ? b : a;
                if (K(plus) != 1) Turn(plus);
                if (K(minus) != -1) Turn(minus);
            }
            else
            {
                // On a ring the two loops have a band between them on either side: the way the file runs them says which.
                if (K(a) == K(b)) throw Declined("the two boundaries of a band round a ring both run the same way");
                plus = K(a) == 1 ? a : b; minus = K(a) == 1 ? b : a;
                f.Trusted = true;
                double apart = MeanX(minus) - MeanX(plus);
                double turns = alongV ? Math.Ceiling(apart / crossPeriod) : Math.Floor(apart / crossPeriod);
                foreach (var u in minus.Uses) Shift(u, Across(-turns * crossPeriod));
            }
        }
        else
        {
            if (alongV) throw Declined("one of its faces has one boundary going right round its surface and nothing to close it");
            var c = round[0];
            var start = c.Uses[0].Start;
            switch (s)
            {
                // A ball closes at both poles: the way the loop runs says which cap the face is.
                case SphereSurface: f.Trusted = true; poleX = K(c) == 1 ? Math.PI / 2 : -Math.PI / 2; break;
                case ConeSurface cone when cone.DR != 0: poleX = -cone.R0 / cone.DR; break;
                // A ring whose tube reaches its own axis (a pin's rounded tip, written as a ring with its tube wider
                // than its round) closes to a point where it does, twice in a turn of the tube. As on a ball, either
                // could close the loop, and the way the loop runs says which: the next one on the face's side.
                case TorusSurface ring when Math.Abs(ring.R) < ring.Rt:
                {
                    double at = Math.Acos(-ring.R / ring.Rt), from = MeanX(c);
                    var points = new[] { at, -at }.SelectMany(v => new[] { -1, 0, 1 }.Select(k => v + 2 * Math.PI * (k + Math.Round((from - v) / (2 * Math.PI))))).ToList();
                    f.Trusted = true;
                    poleX = K(c) == 1 ? points.Where(v => v > from).Min() : points.Where(v => v < from).Max();
                    break;
                }
                // A spline surface closes to a point where one of its ends does (the nearer one, if both do).
                case FreeSurface free when point == null:
                {
                    var ends = new[] { free.VFirst, free.VLast }.Where(v => Collapsed(s, new Vec2d(start.X, v))).OrderBy(v => Math.Abs(v - start.Y)).ToList();
                    if (ends.Count == 0) throw Declined("one of its faces has one boundary going right round its surface and nothing to close it");
                    poleX = ends[0];
                    break;
                }
                default:
                    if (point == null) throw Declined("one of its faces has one boundary going right round its surface and nothing to close it");
                    poleX = X(s.Inverse(point.P, start));
                    break;
            }
            if (!Collapsed(s, new Vec2d(start.X, poleX))) throw Declined("one of its faces has one boundary going right round its surface and nothing to close it");
            // The point above the loop: the loop is the bottom and runs the way u grows. Below it: the other way.
            if (s is not SphereSurface && poleX > MeanX(c) != (K(c) == 1)) Turn(c);
            if (K(c) == 1) plus = c; else minus = c;
        }

        // Where to cut. The seam is a line of constant w, so both loops need a corner at that w; an edge is divided
        // where a loop has none there. Tried: the w of every corner of the loops, then sixteen values evenly round.
        // A place is no good if a hole lies across it, or if a loop wanders back over it (passing it three times).
        var holes = plain.Select(c => Polygon(c.Uses)).ToList();
        bool Blocked(double w) => holes.Any(h =>
        {
            double lo = h.Min(W) - 1e-9, hi = h.Max(W) + 1e-9;
            return w + Math.Ceiling((lo - w) / period) * period <= hi;
        });
        var places = new List<double>();
        foreach (var c in new[] { plus, minus })
            if (c != null) places.AddRange(c.Uses.Select(u => W(u.Start)));
        double w0 = W((plus ?? minus!).Uses[0].Start);
        for (int i = 0; i < 16; i++) places.Add(w0 + (i + 0.5) * period / 16);
        (double W, Cross? Plus, Cross? Minus)? best = null;
        int bestScore = -1;
        foreach (double w in places)
        {
            if (Blocked(w)) continue;
            Cross? cp = null, cm = null;
            if (plus != null) { if (Crossings(plus, w, period, W) is not { Count: 1 } list) continue; cp = list[0]; }
            if (minus != null) { if (Crossings(minus, w, period, W) is not { Count: 1 } list) continue; cm = list[0]; }
            // Best where both loops already have a corner (nothing to divide).
            int score = (cp?.Corner != null ? 1 : 0) + (cm?.Corner != null ? 1 : 0);
            if (score > bestScore) { best = (w, cp, cm); bestScore = score; }
            if (score == round.Count) break;
        }
        if (best is not { } cut) throw NoSeam();

        // Each loop turned round to start at its corner on the seam: plus at ws, minus a whole turn on.
        V? vp = null, vm = null;
        if (plus != null) { vp = cut.Plus!.Corner ?? SplitAt(cut.Plus.Use!.Edge!, cut.Plus.T); plus.Uses = Expand(plus.Uses); }
        if (minus != null) { vm = cut.Minus!.Corner ?? SplitAt(cut.Minus.Use!.Edge!, cut.Minus.T); minus.Uses = Expand(minus.Uses); }
        void StartAt(Chain c, V corner, double w)
        {
            int i = c.Uses.FindIndex(u => ReferenceEquals(u.From, corner));
            if (i < 0) throw NoSeam();
            // (The steps moved from the front to the back come after a whole turn of the loop.)
            var head = c.Uses.Take(i).ToList();
            foreach (var u in head) Shift(u, Along(K(c) * period));
            c.Uses = c.Uses.Skip(i).Concat(head).ToList();
            double by = Math.Round((w - W(c.Uses[0].Start)) / period) * period;
            foreach (var u in c.Uses) Shift(u, Along(by));
        }
        double ws;
        if (plus != null)
        {
            StartAt(plus, vp!, cut.W);
            ws = W(plus.Uses[0].Start);
            if (minus != null) StartAt(minus, vm!, ws + period);
        }
        else
        {
            StartAt(minus!, vm!, cut.W + period);
            ws = W(minus!.Uses[0].Start) - period;
        }

        var iso = Iso(s, alongV, ws) ?? throw NoSeam();
        // The seam between two places on it, as an edge running the way its parameter (x) grows.
        E SeamEdge(double xa, V va, double xb, V vb)
        {
            if (!(Math.Abs(xa - xb) > 1e-9)) throw NoSeam();
            var seam = xa < xb ? new E { Curve = iso, T0 = xa, T1 = xb, A = va, B = vb, Uses = 2 } : new E { Curve = iso, T0 = xb, T1 = xa, A = vb, B = va, Uses = 2 };
            if (Vec3d.Distance(seam.Curve!.At(seam.T0), seam.A.P) > 0.5 * _tol || Vec3d.Distance(seam.Curve.At(seam.T1), seam.B.P) > 0.5 * _tol) throw NoSeam();
            return seam;
        }
        var outer = new List<Use>();
        if (plus != null && minus != null)
        {
            double xp = X(plus.Uses[0].Start), xm = X(minus.Uses[0].Start);
            var seam = SeamEdge(xp, vp!, xm, vm!);
            outer.AddRange(plus.Uses);
            outer.Add(new Use { Edge = seam, Fwd = xp < xm, Pc = IsoLine(alongV, ws + period) });
            outer.AddRange(minus.Uses);
            outer.Add(new Use { Edge = seam, Fwd = !(xp < xm), Pc = IsoLine(alongV, ws) });
        }
        else
        {
            // One loop and the point the surface closes to: the file's own corner there if it gave one, else a new one.
            var tip = s.At(ws, poleX);
            var pole = point != null && Vec3d.Distance(point.P, tip) <= Near ? point : new V { P = tip };
            if (plus != null)
            {
                double xp = X(plus.Uses[0].Start);
                var seam = SeamEdge(xp, vp!, poleX, pole);
                outer.AddRange(plus.Uses);
                outer.Add(new Use { Edge = seam, Fwd = xp < poleX, Pc = IsoLine(false, ws + period) });
                outer.Add(new Use { Pole = pole, Ua = ws + period, Ub = ws, Vp = poleX });
                outer.Add(new Use { Edge = seam, Fwd = !(xp < poleX), Pc = IsoLine(false, ws) });
            }
            else
            {
                double xm = X(minus!.Uses[0].Start);
                var seam = SeamEdge(xm, vm!, poleX, pole);
                outer.AddRange(minus.Uses);
                outer.Add(new Use { Edge = seam, Fwd = xm < poleX, Pc = IsoLine(false, ws) });
                outer.Add(new Use { Pole = pole, Ua = ws, Ub = ws + period, Vp = poleX });
                outer.Add(new Use { Edge = seam, Fwd = !(xm < poleX), Pc = IsoLine(false, ws + period) });
            }
        }
        var frame = Polygon(outer);
        if (!(Area(frame) > 0)) throw NoSeam();
        Repaired("seams added to faces that close on themselves");

        var loops = new List<List<Use>> { outer };
        foreach (var c in plain) loops.Add(Within(s, Area(Polygon(c.Uses)) > 0 ? Reverse(c.Uses) : c.Uses, frame));
        return loops;
    }

    // ------------------------------------------------------------------------------------------------ making

    private static Vertex Made(V v) => v.Made ??= new Vertex(v.P);

    /// <summary>The kernel's coedge for one step of a boundary; the edge and its corners are made the first time they are needed.</summary>
    private Coedge CoedgeOf(Use u)
    {
        if (u.Pole != null)
        {
            // A collapsed edge: no curve, just the corner, with its trace along the shrunken side (its parameter is u).
            var at = Made(u.Pole);
            return new Coedge(new Edge(null, Math.Min(u.Ua, u.Ub), Math.Max(u.Ua, u.Ub), at, at), u.Ua < u.Ub, new Line2(new Vec2d(0, u.Vp), new Vec2d(1, 0)));
        }
        var e = u.Edge!;
        e.Made ??= new Edge(e.Curve, e.T0, e.T1, Made(e.A), Made(e.B), e.Slack);
        return new Coedge(e.Made, u.Fwd, u.Pc);
    }
}
