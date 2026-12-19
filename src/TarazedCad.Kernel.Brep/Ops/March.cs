// The curve in which any two surfaces cross, followed step by step (stage 2's last piece: the pairs of curved
// surfaces that have no formula and no family of simple curves to go by, such as a ring and a cylinder that is not
// on its axis, two cones, a ball and a ring off centre).
//
// Starting points are looked for over a net of points on each face: where the signed distance from the other surface
// changes sign between two neighbours of the net, the surfaces cross between them. From each start the curve is
// followed both ways: a step along the direction both surfaces share there (square to both their normals), then back
// onto both surfaces at once; the step is made shorter where the curve bends. Following ends when the curve comes
// back to its start (a closed curve) or leaves the stretch of space where the two faces could meet, or either
// face's own stretch of (u, v) (an open one; it is cut off a little outside). The points and directions found give a smooth spline, which is checked against
// the surfaces half way between the points and given more points where it strays. Where the points turn out to lie
// on a straight line, or once round a circle, the curve is given as that line or circle instead.
//
// Not covered, and refused as before: surfaces that touch where they cross (the shared direction vanishes there:
// the curve may cross itself or stop). A meeting so small that it slips between the points of both nets is not
// found; the checks on a boolean's result (a valid body, a volume that is possible) are what guard against that.

using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

internal static partial class Booleans
{
    /// <summary>
    /// How closely the curves that are followed step by step or by a surface's lines (here and in Trace) are to
    /// be kept this time, where that is closer than the tolerance; nothing (no limit) as a rule.
    /// </summary>
    /// <remarks>
    /// The tolerance two bodies are combined to goes by the size of the two together, and what comes of them is
    /// checked by its own size. A ring of 6 mm in the side of a shaft of 100 leaves a common part 10 across: its
    /// edges are asked to lie on its faces to a tenth of what the shaft's size allowed the curve, and a curve
    /// kept to the one was found off by the other. Where a result fails its check and is that much smaller than
    /// what it was made of, BrepKernel.Combine makes it once more with the curves kept to the result's size.
    /// (Not always that close: tried, and every body with such curves in it took half as long again or twice as
    /// long, a closer spline having more pieces for everything after it to go through.)
    /// </remarks>
    internal static double FitWithin { get => _fitWithin > 0 ? _fitWithin : double.MaxValue; set => _fitWithin = value; }
    [ThreadStatic] private static double _fitWithin;

    /// <summary>
    /// Said by a caller who knows that faces of the one body lie against the other body's surface along their own
    /// edges, touching it there, and are to be cut by that very surface (BrepKernel.FlushCorners on a round side:
    /// the helper put on beyond a cone is taken off again by a cut along the cone itself, and the rounds a ball
    /// left on the cone run into it all along their edges). Off as a rule.
    /// </summary>
    /// <remarks>
    /// A round that a ball left touches the cone the ball rolled on along its whole edge. Where the round is a
    /// fitted surface, good to a few hundred-millionths of a millimetre, it dips through the cone by that much
    /// just inside that edge, at some radii and not at others; and close to the edge the two surfaces are so
    /// nearly one that a place cannot be brought onto both. The crossing found there is no cut: it is the
    /// round's own edge with the cone. And a true cut across such a round, which ends at the corner where the
    /// round touches the cone, is lost a little short of that corner (a line in which two surfaces cross is
    /// known, near a place where they touch, only to the square root of what the surfaces are known to).
    ///   With this said, a place within three ten-thousandths of a millimetre of the edge of a face's stretch
    /// where the two surfaces all but touch counts as at that edge: no start is looked for there, a curve
    /// followed to there ends there, and a curve that nowhere leaves that margin is no curve. And the line
    /// across a round that a ball left is not followed at all but found by signs (BySigns, below). It is only
    /// said for a cut that has been refused without it.
    /// </remarks>
    [ThreadStatic] internal static bool AlongEdges;

    /// <summary>
    /// The curves in which a round that a ball left (a surface through the ball's arcs) crosses a post or a cone,
    /// found by signs: over a net on the round, the distance from the post or cone, which costs next to nothing and
    /// has a sign, is worked out at every point; wherever it changes sign along a line of the net the crossing is
    /// closed in on by halving; and the crossings are joined up from cell to cell of the net. Null where that does
    /// not come out (the caller then follows step by step).
    /// </summary>
    /// <remarks>
    /// Following step by step brings each place onto both surfaces at once, which works less and less well as the
    /// two come to touch: and a round cut off level with the very cone its ball rolled on is cut along a line that
    /// ends where the round touches the cone (see AlongEdges, and BrepKernel.OnARoundSide). Step by step that
    /// line was lost two hundredths of a millimetre short of its end at some radii and followed round the corner
    /// onto another line at others. A sign along a line of the net has none of that: the crossing is where it is,
    /// however flat the two surfaces lie to each other, and is only as unsure there as the surfaces themselves.
    ///   Places where the round lies against the cone along its own edge (<paramref name="lying"/>) are no part
    /// of any curve: a curve is cut back to its first and last place that is not one, and one that has none is
    /// dropped. The corner such a curve ends at is joined on by the caller (Booleans, where a cut "was not
    /// followed to its end").
    /// </remarks>
    private static List<Curve3>? BySigns(Side free, Side round, double tol, Func<Vec3d, Vec2d, Vec2d, bool> lying)
    {
        var s = (LoftSurface)free.S; var g = round.S;
        double mu = 0.05 * (free.UHi - free.ULo), mv = 0.05 * (free.VHi - free.VLo);
        // (The round is its arcs and what lies between them: nothing beyond its first and last arc, or their ends.)
        double u0 = Math.Max(0, free.ULo - mu), u1 = Math.Min(1, free.UHi + mu), v0 = Math.Max(0, free.VLo - mv), v1 = Math.Min(1, free.VHi + mv);
        if (!(u1 > u0) || !(v1 > v0)) return null;
        const int n = 96;
        double F(Vec2d uv) => g.Offset(s.At(uv.X, uv.Y), round.Centre);
        Vec2d Node(int i, int j) => new(u0 + (u1 - u0) * i / n, v0 + (v1 - v0) * j / n);
        var f = new double[n + 1, n + 1];
        for (int i = 0; i <= n; i++)
            for (int j = 0; j <= n; j++) { f[i, j] = F(Node(i, j)); if (double.IsNaN(f[i, j])) return null; }
        bool Up(double x) => x > 0;
        // The crossings, each on a side of a cell: sides along u are numbered 2 (i + (n + 1) j), sides along v one more.
        var at = new Dictionary<int, Vec2d>();
        Vec2d Cross(Vec2d a, Vec2d b, double fa)
        {
            for (int it = 0; it < 60; it++)
            {
                var m = (a + b) * 0.5;
                if (Up(F(m)) == Up(fa)) a = m; else b = m;
            }
            return (a + b) * 0.5;
        }
        int Along(int i, int j) => 2 * (i + (n + 1) * j);
        int Across(int i, int j) => 2 * (i + (n + 1) * j) + 1;
        for (int i = 0; i <= n; i++)
            for (int j = 0; j <= n; j++)
            {
                if (i < n && Up(f[i, j]) != Up(f[i + 1, j])) at[Along(i, j)] = Cross(Node(i, j), Node(i + 1, j), f[i, j]);
                if (j < n && Up(f[i, j]) != Up(f[i, j + 1])) at[Across(i, j)] = Cross(Node(i, j), Node(i, j + 1), f[i, j]);
            }
        if (at.Count == 0) return new List<Curve3>();
        // Joined up cell by cell: two crossings on a cell's sides are one piece of curve; four are two pieces, and
        // which two is told by the sign in the middle of the cell.
        var next = new Dictionary<int, List<int>>();
        void Join(int a, int b)
        {
            if (!next.TryGetValue(a, out var la)) next[a] = la = new List<int>();
            if (!next.TryGetValue(b, out var lb)) next[b] = lb = new List<int>();
            la.Add(b); lb.Add(a);
        }
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                int bottom = Along(i, j), top = Along(i, j + 1), left = Across(i, j), right = Across(i + 1, j);
                var on = new[] { bottom, right, top, left }.Where(at.ContainsKey).ToList();
                if (on.Count == 2) Join(on[0], on[1]);
                else if (on.Count == 4)
                {
                    bool middle = Up(F((Node(i, j) + Node(i + 1, j + 1)) * 0.5));
                    if (middle == Up(f[i, j])) { Join(bottom, right); Join(top, left); }
                    else { Join(bottom, left); Join(top, right); }
                }
                else if (on.Count != 0) return null;
            }
        var chains = new List<List<int>>();
        var done = new HashSet<int>();
        foreach (bool ends in new[] { true, false })
            foreach (var (key, list) in next)
            {
                if (done.Contains(key) || (ends && list.Count != 1)) continue;
                var chain = new List<int> { key };
                done.Add(key);
                int cur = key;
                while (true)
                {
                    int go = next[cur].FirstOrDefault(x => !done.Contains(x), -1);
                    if (go < 0) break;
                    chain.Add(go); done.Add(go); cur = go;
                }
                // (A ring: closed with its first place once more.)
                if (!ends && chain.Count > 2 && next[cur].Contains(key)) chain.Add(key);
                chains.Add(chain);
            }

        var curves = new List<Curve3>();
        double close = Math.Min(tol, FitWithin);
        foreach (var chain in chains)
        {
            var uvs = chain.Select(k => at[k]).ToList();
            // Cut back to the first and the last place that does not lie against the cone along the round's edge.
            bool Lies(Vec2d uv) { var x = s.At(uv.X, uv.Y); return lying(x, uv, round.Centre); }
            int from = 0, to = uvs.Count - 1;
            while (from <= to && Lies(uvs[from])) from++;
            while (to >= from && Lies(uvs[to])) to--;
            if (to - from < 1) continue;
            bool ring = from == 0 && to == chain.Count - 1 && chain.Count > 2 && chain[0] == chain[^1];
            // (The place of the curve beside a place between two of its places: on the line square to the stretch.)
            Vec2d? Beside(Vec2d a, Vec2d b, double part)
            {
                Vec2d m = a + (b - a) * part, square = new(-(b.Y - a.Y), b.X - a.X);
                foreach (double reach in new[] { 0.02, 0.1, 0.5 })
                {
                    Vec2d lo = m - square * reach, hi = m + square * reach;
                    if (lo.X < u0 || lo.X > u1 || lo.Y < v0 || lo.Y > v1 || hi.X < u0 || hi.X > u1 || hi.Y < v0 || hi.Y > v1) continue;
                    double flo = F(lo);
                    if (Up(flo) == Up(F(hi))) continue;
                    return Cross(lo, hi, flo);
                }
                return null;
            }
            // (Where the curve was cut back: on to the last place before the cone is lain against, which is nearer
            // than the net's next line.)
            Vec2d? Last(Vec2d kept, Vec2d cut)
            {
                double lo = 0, hi = 1; Vec2d? best = null;
                for (int it = 0; it < 14; it++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (Beside(kept, cut, mid) is { } here && !Lies(here)) { lo = mid; best = here; } else hi = mid;
                }
                return best;
            }
            Vec2d? before = from > 0 ? Last(uvs[from], uvs[from - 1]) : null, after = to < uvs.Count - 1 ? Last(uvs[to], uvs[to + 1]) : null;
            uvs = uvs.GetRange(from, to - from + 1);
            if (before is { } b0) uvs.Insert(0, b0);
            if (after is { } a0) uvs.Add(a0);
            // Each place with the direction of the curve there: square to the way the distance from the cone grows
            // over the round (where it grows no way at all, at a touching, the way to the next place instead).
            (Vec3d X, Vec3d Along) Place(Vec2d uv, Vec3d toward)
            {
                s.Eval(uv.X, uv.Y, out var x, out var su, out var sv);
                var w = g.Inverse(x, round.Centre);
                var normal = g.Normal(w.X, w.Y);
                double fu = Vec3d.Dot(normal, su), fv = Vec3d.Dot(normal, sv);
                var along = su * -fv + sv * fu;
                if (!(along.Length > 1e-9 * (su.Length + sv.Length) * (Math.Abs(fu) + Math.Abs(fv) + 1e-300)) || double.IsNaN(along.X)) along = toward;
                if (!(along.Length > 0)) return (x, toward);
                along = along.Normalized();
                return (x, Vec3d.Dot(along, toward) < 0 ? -along : along);
            }
            Vec3d Toward(List<Vec2d> list, int i)
            {
                Vec2d a = list[Math.Max(0, i - 1)], b = list[Math.Min(list.Count - 1, i + 1)];
                var d = s.At(b.X, b.Y) - s.At(a.X, a.Y);
                return d.Length > 0 ? d.Normalized() : d;
            }
            var points = new List<(Vec2d Uv, Vec3d X, Vec3d Along)>();
            for (int i = 0; i < uvs.Count; i++) { var pl = Place(uvs[i], Toward(uvs, i)); points.Add((uvs[i], pl.X, pl.Along)); }
            // (Two crossings on sides of the net that meet at a corner can be all but one place.)
            for (int i = points.Count - 1; i > 0; i--)
                if (Vec3d.Distance(points[i].X, points[i - 1].X) <= 100 * tol && points.Count > 2) points.RemoveAt(i == points.Count - 1 ? i - 1 : i);
            if (points.Count < 2 || Vec3d.Distance(points[0].X, points[^1].X) <= 100 * tol && !ring) continue;
            // The spline through the places; more places where it strays (each found on the line square to the
            // stretch it lies in, half way along, by the sign again).
            BSpline3? fitted = null;
            var sure = points.Select(_ => false).ToList();
            for (int pass = 0; pass < 14 && fitted == null; pass++)
            {
                if (points.Count > 6000) return null;
                var knots = new List<double> { 0, 0, 0, 0 };
                var poles = new List<Vec3d> { points[0].X };
                double run = 0;
                for (int i = 1; i < points.Count; i++)
                {
                    double h = Vec3d.Distance(points[i - 1].X, points[i].X);
                    run += h;
                    poles.Add(points[i - 1].X + points[i - 1].Along * (h / 3)); poles.Add(points[i].X - points[i].Along * (h / 3)); poles.Add(points[i].X);
                    for (int k = 0; k < (i == points.Count - 1 ? 4 : 3); k++) knots.Add(run);
                }
                var spline = new BSpline3(3, knots.ToArray(), poles.ToArray());
                var more = new List<(int After, (Vec2d Uv, Vec3d X, Vec3d Along) Point)>();
                double along = 0;
                for (int i = 1; i < points.Count; i++)
                {
                    double h = Vec3d.Distance(points[i - 1].X, points[i].X);
                    if (sure[i]) { along += h; continue; }
                    var guess = spline.At(along + 0.5 * h);
                    along += h;
                    Vec2d? found = Beside(points[i - 1].Uv, points[i].Uv, 0.5);
                    // (No crossing found beside the stretch: it is as short as the net can tell, or at a touching.)
                    if (found is not { } exact) { sure[i] = true; continue; }
                    var here = Place(exact, (points[i].X - points[i - 1].X).Normalized());
                    if (Vec3d.Distance(here.X, guess) > close) more.Add((i, (exact, here.X, here.Along)));
                    else sure[i] = true;
                }
                if (more.Count == 0) { fitted = spline; break; }
                for (int k = more.Count - 1; k >= 0; k--) { points.Insert(more[k].After, more[k].Point); sure.Insert(more[k].After, false); }
            }
            if (fitted == null) return null;
            curves.Add(fitted);
        }
        return curves;
    }

    /// <summary>The curves in which the surfaces of two faces cross, near the two faces. Null when they cannot be followed.</summary>
    private static List<Curve3>? General(Side sa, Side sb, double tol)
    {
        Surface p = sa.S, q = sb.S;
        // The stretch of space both faces lie in, and a little more.
        var lo = new Vec3d(Math.Max(sa.Box.Min.X, sb.Box.Min.X), Math.Max(sa.Box.Min.Y, sb.Box.Min.Y), Math.Max(sa.Box.Min.Z, sb.Box.Min.Z));
        var hi = new Vec3d(Math.Min(sa.Box.Max.X, sb.Box.Max.X), Math.Min(sa.Box.Max.Y, sb.Box.Max.Y), Math.Min(sa.Box.Max.Z, sb.Box.Max.Z));
        double larger = Math.Max((sa.Box.Max - sa.Box.Min).Length, (sb.Box.Max - sb.Box.Min).Length), pad = 0.02 * larger + 100 * tol;
        lo -= new Vec3d(pad, pad, pad); hi += new Vec3d(pad, pad, pad);
        if (lo.X > hi.X || lo.Y > hi.Y || lo.Z > hi.Z) return new List<Curve3>();
        double size = (hi - lo).Length;
        bool Within(Vec3d x) => x.X >= lo.X && x.X <= hi.X && x.Y >= lo.Y && x.Y <= hi.Y && x.Z >= lo.Z && x.Z <= hi.Z;
        // A face also ends where its own stretch of (u, v) ends: a curve followed a twentieth of that stretch past it
        // has left the face for good. (Not asked in a direction that closes on itself, where the same face carries
        // on a whole turn further.) A free-form surface, unlike a plane or cylinder, does not go on for ever: this
        // is what stops a curve before it runs off the end of one.
        static bool Left(Side side, Vec2d uv)
        {
            double mu = 0.05 * (side.UHi - side.ULo), mv = 0.05 * (side.VHi - side.VLo);
            return (side.S.UPeriod == 0 && (uv.X < side.ULo - mu || uv.X > side.UHi + mu)) || (side.S.VPeriod == 0 && (uv.Y < side.VLo - mv || uv.Y > side.VHi + mv));
        }

        // A point brought onto both surfaces at once, by the shortest step that would do it if both were flat, as
        // often as needed; with the direction the surfaces share there. Null where they touch (no such direction).
        (Vec3d X, Vec3d Along)? Onto(Vec3d x, ref Vec2d ua, ref Vec2d ub)
        {
            for (int it = 0; it < 40; it++)
            {
                ua = p.Inverse(x, ua); ub = q.Inverse(x, ub);
                Vec3d fa = p.At(ua.X, ua.Y), fb = q.At(ub.X, ub.Y), na = p.Normal(ua.X, ua.Y), nb = q.Normal(ub.X, ub.Y);
                if (double.IsNaN(na.X) || double.IsNaN(nb.X)) return null;
                double da = Vec3d.Dot(x - fa, na), db = Vec3d.Dot(x - fb, nb), c = Vec3d.Dot(na, nb), det = 1 - c * c;
                if (det < 1e-10) return null;
                if (Math.Max(Vec3d.Distance(x, fa), Vec3d.Distance(x, fb)) <= 1e-13 * (1 + size)) return (x, Vec3d.Cross(na, nb).Normalized());
                x += na * ((-da + c * db) / det) + nb * ((-db + c * da) / det);
            }
            return null;
        }

        // Whether a place is at the very edge of a face's own stretch of (u, v), or beyond it (not asked in a
        // direction that closes on itself). Where the two surfaces touch at such a place, the face comes down
        // onto the other surface at its own edge: the piece a round follows another round with, cut off level
        // with the flat face that round runs into, only touches that face at the end of its last line. No place
        // there can be brought onto both surfaces (they have no direction in common to go by), and none needs to
        // be: see where the starts are used, and where the curve is fitted.
        static bool AtEdge(Side side, Vec2d uv)
        {
            double mu = 1e-6 * (side.UHi - side.ULo), mv = 1e-6 * (side.VHi - side.VLo);
            return (side.S.UPeriod == 0 && (uv.X < side.ULo + mu || uv.X > side.UHi - mu)) || (side.S.VPeriod == 0 && (uv.Y < side.VLo + mv || uv.Y > side.VHi - mv));
        }

        // What is asked when the caller has said that faces of the one body lie against the other's surface
        // along their own edges (see AlongEdges). Whether a place is within three ten-thousandths of a millimetre
        // of the edge of a face's stretch, in space; and whether the two surfaces all but touch at a place (their
        // normals within two thousandths of a turn of 57 degrees of each other).
        static bool BesideEdge(Side side, Vec2d uv)
        {
            if (!AlongEdges) return false;
            const double reach = 3e-4;
            var x = side.S.At(uv.X, uv.Y);
            if (side.S.UPeriod == 0 && (Vec3d.Distance(x, side.S.At(side.ULo, uv.Y)) <= reach || Vec3d.Distance(x, side.S.At(side.UHi, uv.Y)) <= reach)) return true;
            return side.S.VPeriod == 0 && (Vec3d.Distance(x, side.S.At(uv.X, side.VLo)) <= reach || Vec3d.Distance(x, side.S.At(uv.X, side.VHi)) <= reach);
        }
        bool Touching(Vec2d ua, Vec2d ub)
        {
            Vec3d na = p.Normal(ua.X, ua.Y), nb = q.Normal(ub.X, ub.Y);
            if (double.IsNaN(na.X) || double.IsNaN(nb.X)) return true;
            double c = Vec3d.Dot(na, nb);
            return 1 - c * c < 4e-6;
        }
        // (A face lying against the other surface along its own edge, at this place.)
        bool Lying(Vec3d x, Vec2d ua, Vec2d ub)
        {
            if (!AlongEdges) return false;
            Vec2d a = p.Inverse(x, ua), b = q.Inverse(x, ub);
            return (BesideEdge(sa, a) || BesideEdge(sb, b)) && Touching(a, b);
        }

        // Said (see AlongEdges): a round a ball left, against the very post or cone it is to be cut off level
        // with, is not followed step by step but found by signs, see BySigns.
        var curves = new List<Curve3>();
        bool bySigns = false;
        if (AlongEdges)
            foreach (var (free, round, first) in new[] { (sa, sb, true), (sb, sa, false) })
                if (!bySigns && free.S is LoftSurface { UClosed: false } && round.S is ConeSurface or CylinderSurface
                    && BySigns(free, round, tol, (x, uf, ur) => first ? Lying(x, uf, ur) : Lying(x, ur, uf)) is { } found)
                { curves.AddRange(found); bySigns = true; }

        // Starts: sign changes of the distance from the other surface along the lines of a net on each face.
        var starts = new List<(Vec3d X, Vec2d Ua, Vec2d Ub, bool AtEdge)>();
        foreach (var (own, other, first) in bySigns ? Array.Empty<(Side, Side, bool)>() : new[] { (sa, sb, true), (sb, sa, false) })
        {
            // A flat face against a free-form one is given no net of its own. At each point of such a net the
            // distance from the free-form surface has to be searched for (the nearest point of it, by Newton's
            // method: some seventy times the work of one point of the surface), 2,401 times over, and that was
            // nearly all the time it took to cut a twisted bar with a plane. What that net was there for (a
            // meeting that is large on the flat face and yet slips between the points of the free-form face's
            // net, as where a small flat face cuts into a large free-form one) is looked for on the free-form
            // face instead, where the distance from a plane costs next to nothing: see Finer, below.
            if (own.S is PlaneSurface && other.S is FreeSurface) continue;
            const int n = 48;
            var value = new double[n + 1, n + 1];
            Vec2d At(double i, double j) => new(own.ULo + (own.UHi - own.ULo) * i / n, own.VLo + (own.VHi - own.VLo) * j / n);
            double Off(Vec2d uv) => other.S.Offset(own.S.At(uv.X, uv.Y), other.Centre);
            for (int i = 0; i <= n; i++)
                for (int j = 0; j <= n; j++) value[i, j] = Off(At(i, j));
            void Between(Vec2d a, Vec2d b, double va, double vb)
            {
                if (!(va * vb < 0)) return;
                for (int it = 0; it < 50; it++)
                {
                    var m = (a + b) * 0.5;
                    double vm = Off(m);
                    if (vm == 0) { a = b = m; break; }
                    if (vm * va < 0) { b = m; vb = vm; } else { a = m; va = vm; }
                }
                var uv = (a + b) * 0.5;
                var x = own.S.At(uv.X, uv.Y);
                if (!Within(x)) return;
                starts.Add(first ? (x, uv, other.Centre, AtEdge(own, uv)) : (x, other.Centre, uv, AtEdge(own, uv)));
            }
            for (int i = 0; i <= n; i++)
                for (int j = 0; j <= n; j++)
                {
                    if (i < n) Between(At(i, j), At(i + 1, j), value[i, j], value[i + 1, j]);
                    if (j < n) Between(At(i, j), At(i, j + 1), value[i, j], value[i, j + 1]);
                }
            if (own.S is not FreeSurface || other.S is not PlaneSurface level) continue;

            // A free-form face against a flat one: the net made as fine as the flat face's own would have been,
            // where that is finer and where it can matter. The distance from a plane changes by no more than the
            // way gone, so a cell of the net whose corners are all further from the plane than any point of the
            // cell is from a corner holds no meeting, and neither does one that lies clear of the stretch of
            // space the two faces share. Any other cell that is larger across than a cell of the flat face's net
            // is quartered, and its quarters looked at the same way.
            double fine = Math.Max(level.X.Length * (other.UHi - other.ULo), level.Y.Length * (other.VHi - other.VLo)) / n;
            int left = 40000;
            bool Near(Vec3d x, double by) => x.X >= lo.X - by && x.X <= hi.X + by && x.Y >= lo.Y - by && x.Y <= hi.Y + by && x.Z >= lo.Z - by && x.Z <= hi.Z + by;
            void Finer(Vec2d a, Vec2d b, Vec3d p00, Vec3d p10, Vec3d p01, Vec3d p11, double f00, double f10, double f01, double f11, int depth)
            {
                double across = Math.Max(Vec3d.Distance(p00, p11), Vec3d.Distance(p10, p01));
                // (No point of the cell is further from all four corners than a little over half of that: the
                // little is for the surface bending between them.)
                double reach = 0.6 * across;
                if (across <= fine || depth >= 6 || left <= 0) return;
                if (Math.Min(Math.Min(Math.Abs(f00), Math.Abs(f10)), Math.Min(Math.Abs(f01), Math.Abs(f11))) > reach) return;
                if (!Near(p00, reach) && !Near(p10, reach) && !Near(p01, reach) && !Near(p11, reach)) return;
                Vec2d m = (a + b) * 0.5, s = new(m.X, a.Y), t = new(m.X, b.Y), w = new(a.X, m.Y), e = new(b.X, m.Y);
                Vec3d pm = own.S.At(m.X, m.Y), ps = own.S.At(s.X, s.Y), pt = own.S.At(t.X, t.Y), pw = own.S.At(w.X, w.Y), pe = own.S.At(e.X, e.Y);
                double fm = other.S.Offset(pm, other.Centre), fs = other.S.Offset(ps, other.Centre), ft = other.S.Offset(pt, other.Centre), fw = other.S.Offset(pw, other.Centre), fe = other.S.Offset(pe, other.Centre);
                left -= 5;
                // A side of the cell with the same sign at both ends and the other in its middle is crossed
                // twice. (A side with different signs at its ends has been dealt with as a whole already.)
                void Side(Vec2d from, Vec2d mid, Vec2d to, double vFrom, double vMid, double vTo)
                {
                    if (!(vFrom * vTo > 0 && vFrom * vMid < 0)) return;
                    Between(from, mid, vFrom, vMid); Between(mid, to, vMid, vTo);
                }
                Side(a, s, new Vec2d(b.X, a.Y), f00, fs, f10); Side(new Vec2d(a.X, b.Y), t, b, f01, ft, f11);
                Side(a, w, new Vec2d(a.X, b.Y), f00, fw, f01); Side(new Vec2d(b.X, a.Y), e, b, f10, fe, f11);
                // The four lines from the middle of the cell to the middles of its sides.
                Between(s, m, fs, fm); Between(m, t, fm, ft); Between(w, m, fw, fm); Between(m, e, fm, fe);
                Finer(a, m, p00, ps, pw, pm, f00, fs, fw, fm, depth + 1);
                Finer(s, e, ps, p10, pm, pe, fs, f10, fm, fe, depth + 1);
                Finer(w, t, pw, pm, p01, pt, fw, fm, f01, ft, depth + 1);
                Finer(m, b, pm, pe, pt, p11, fm, fe, ft, f11, depth + 1);
            }
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    Vec2d a = At(i, j), b = At(i + 1, j + 1);
                    Finer(a, b, own.S.At(a.X, a.Y), own.S.At(b.X, a.Y), own.S.At(a.X, b.Y), own.S.At(b.X, b.Y), value[i, j], value[i + 1, j], value[i, j + 1], value[i + 1, j + 1], 0);
                }
        }

        var traced = new List<Vec3d>();
        double longest = 0.02 * size, shortest = 1e-6 * size;
        foreach (var start in starts)
        {
            Vec2d ua = start.Ua, ub = start.Ub;
            // (A start beyond the end of either face is none: past the end of a free-form surface there is nothing
            // to stand on, and the signs that changed there were those of the distance from its last tangent plane.)
            if (Left(sa, p.Inverse(start.X, ua)) || Left(sb, q.Inverse(start.X, ub))) continue;
            // (Said: no start where a face lies against the other surface along its own edge; and none at a place
            // that is on one face's net and not on the other surface at all, having been found past its end.)
            if (AlongEdges)
            {
                Vec2d wa = p.Inverse(start.X, ua), wb = q.Inverse(start.X, ub);
                if (Math.Max(Vec3d.Distance(p.At(wa.X, wa.Y), start.X), Vec3d.Distance(q.At(wb.X, wb.Y), start.X)) > 1e-3 * size) continue;
                if (Lying(start.X, ua, ub)) continue;
            }
            if (Onto(start.X, ref ua, ref ub) is not { } origin)
            {
                // The surfaces touch there. At the edge of the face's stretch that is no start, and no reason to
                // give up: the distance from the other surface is nothing there, give or take the last digit,
                // which by chance has the other sign. A curve that does cross near by has starts of its own.
                // (At the edge of either face, or past it: the start was found on the one face's net, and may
                // lie a little beyond the end of the other, where a free-form surface is only its last flat
                // carried on and there is nothing to bring a place onto.)
                if (start.AtEdge || AtEdge(sa, p.Inverse(start.X, start.Ua)) || AtEdge(sb, q.Inverse(start.X, start.Ub))) continue;
                // (Said: or within a hair of the edge, in space, see BesideEdge.)
                if (BesideEdge(sa, p.Inverse(start.X, start.Ua)) || BesideEdge(sb, q.Inverse(start.X, start.Ub))) continue;
                return null;
            }
            // On a curve already followed? (Its points lie closer together than the curve bends between them.)
            bool known = false;
            for (int i = 0; i + 1 < traced.Count && !known; i++)
            {
                Vec3d a = traced[i], d = traced[i + 1] - a;
                if (d.Length > 2 * longest) continue;
                double t = d.LengthSquared > 0 ? Math.Clamp(Vec3d.Dot(origin.X - a, d) / d.LengthSquared, 0, 1) : 0;
                known = Vec3d.Distance(origin.X, a + d * t) < 0.1 * longest;
            }
            if (known) continue;

            // Followed one way from the start, then (unless it came back round) the other way.
            bool closed = false;
            // (Whether following came to nothing within a hair of the edge of a face, see BesideEdge: the curve
            // ends there, or was nothing but a face's own edge on the other surface.)
            bool hair = false;
            List<(Vec3d X, Vec3d Along)>? Follow(double way)
            {
                var found = new List<(Vec3d X, Vec3d Along)>();
                Vec3d x = origin.X, along = origin.Along * way;
                Vec2d a = ua, b = ub;
                double h = 0.25 * longest;
                for (int step = 0; step < 100000; step++)
                {
                    Vec2d ta = a, tb = b;
                    // (No way on, by however short a step, from a place that is already at the edge of a face or
                    // past it: the curve has been followed as far as the faces go, and that is its end. Past the
                    // end of a free-form surface there is nothing to stand on.)
                    if (Onto(x + along * h, ref ta, ref tb) is not { } next) { h /= 2; if (h < shortest) { if (found.Count > 0 && (AtEdge(sa, a) || AtEdge(sb, b))) return found; if (BesideEdge(sa, a) || BesideEdge(sb, b)) { hair = true; return found; } return null; } continue; }
                    var dir = Vec3d.Dot(next.Along, along) < 0 ? -next.Along : next.Along;
                    // Too sharp a turn, or the point pulled far from where the step put it: a shorter step.
                    if (Vec3d.Dot(dir, along) < 0.978 || Vec3d.Distance(next.X, x + along * h) > 0.2 * h) { h /= 2; if (h < shortest) { if (found.Count > 0 && (AtEdge(sa, a) || AtEdge(sb, b))) return found; if (BesideEdge(sa, a) || BesideEdge(sb, b)) { hair = true; return found; } return null; } continue; }
                    // Back at the start: it lies on the step just taken (ahead of where the step began, not ahead
                    // of where it ended, and close beside it).
                    var back = origin.X - x;
                    if (found.Count >= 2 && Vec3d.Dot(back, along) > 0 && Vec3d.Dot(origin.X - next.X, dir) <= 0
                        && Vec3d.Distance(origin.X, x + along * Math.Clamp(Vec3d.Dot(back, along), 0, h)) < 0.3 * h && Vec3d.Dot(origin.Along * way, dir) > 0.5)
                    {
                        closed = true;
                        return found;
                    }
                    double straight = Vec3d.Dot(dir, along);
                    // (Said: where the curve comes to a face's own edge and the surfaces all but touch there, it
                    // ends, short of the edge by what is left: nearer the touching a place found is less sure
                    // than the way still to go. The corner it ends at is joined on by the caller, see Booleans.)
                    if (AlongEdges && (BesideEdge(sa, ta) || BesideEdge(sb, tb)) && Touching(ta, tb)) { hair = true; return found; }
                    found.Add((next.X, dir));
                    x = next.X; along = dir; a = ta; b = tb;
                    if (!Within(x) || Left(sa, a) || Left(sb, b)) return found;
                    if (straight > 0.998) h = Math.Min(h * 1.5, longest);
                }
                return null;
            }
            if (Follow(1) is not { } ahead) return null;
            var points = new List<(Vec3d X, Vec3d Along)> { (origin.X, origin.Along) };
            points.AddRange(ahead);
            if (closed) points.Add((origin.X, origin.Along));
            else
            {
                if (Follow(-1) is not { } behind) return null;
                if (closed) return null;
                behind.Reverse();
                points.InsertRange(0, behind.Select(x => (x.X, -x.Along)));
            }
            // (Nothing but a face's own edge where it lies against the other surface: every place found is within
            // a hair of that edge. No cut. See BesideEdge.)
            if (AlongEdges && (points.Count < 2 || points.All(x => Lying(x.X, ua, ub)))) continue;
            traced.AddRange(points.Select(x => x.X));
            // (A gap in the list of points followed, so that the next curve's points are not joined to these.)
            traced.Add(new Vec3d(double.MaxValue, 0, 0));

            // A curve that turns out to be a straight line or a circle (a flat face across a ruled one along one
            // of its lines; a plane across a loft of circles, square to it) is given as that: an exact edge, not a
            // spline that follows it.
            if (Plain(points.Select(x => x.X).ToList(), closed, 0.01 * tol) is { } plain) { curves.Add(plain); continue; }

            // The spline through the points with the directions found; more points where it strays by more than
            // the tolerance (or than what the caller has asked curves to be kept to this time, see FitWithin).
            double close = Math.Min(tol, FitWithin);
            BSpline3? fitted = null;
            // (Which stretches, each from the point before to this one, have been found close enough: a stretch
            // is the same curve as long as its two ends are, and is asked about once.)
            var sure = points.Select(_ => false).ToList();
            for (int round = 0; round < 14 && fitted == null; round++)
            {
                if (points.Count > 6000) return null;
                var knots = new List<double> { 0, 0, 0, 0 };
                var poles = new List<Vec3d> { points[0].X };
                double s = 0;
                for (int i = 1; i < points.Count; i++)
                {
                    double h = Vec3d.Distance(points[i - 1].X, points[i].X);
                    s += h;
                    poles.Add(points[i - 1].X + points[i - 1].Along * (h / 3)); poles.Add(points[i].X - points[i].Along * (h / 3)); poles.Add(points[i].X);
                    for (int k = 0; k < (i == points.Count - 1 ? 4 : 3); k++) knots.Add(s);
                }
                var spline = new BSpline3(3, knots.ToArray(), poles.ToArray());
                var more = new List<(int After, (Vec3d X, Vec3d Along) Point)>();
                double at = 0;
                for (int i = 1; i < points.Count; i++)
                {
                    double h = Vec3d.Distance(points[i - 1].X, points[i].X);
                    if (sure[i]) { at += h; continue; }
                    var guess = spline.At(at + 0.5 * h);
                    Vec2d a = ua, b = ub;
                    // (Between the last two points at either end there may be nothing to bring the place onto: the
                    // curve was followed a little past the faces there, and past the end of a free-form surface
                    // there is nothing to stand on. That stretch is beyond both faces and is left as it is.)
                    // (Or the curve passes there through a place where the surfaces touch at the edge of a face,
                    // see AtEdge: followed, it stepped over that place, and the stretch across it stays as it is.)
                    if (Onto(guess, ref a, ref b) is not { } exact)
                    {
                        if (!closed && (i == 1 || i == points.Count - 1)) { at += h; sure[i] = true; continue; }
                        if (AtEdge(sa, p.Inverse(guess, ua)) || AtEdge(sb, q.Inverse(guess, ub))) { at += h; sure[i] = true; continue; }
                        if (hair && (BesideEdge(sa, p.Inverse(guess, ua)) || BesideEdge(sb, q.Inverse(guess, ub)))) { at += h; sure[i] = true; continue; }
                        return null;
                    }
                    if (Vec3d.Distance(exact.X, guess) > close)
                        more.Add((i, (exact.X, Vec3d.Dot(exact.Along, points[i].X - points[i - 1].X) < 0 ? -exact.Along : exact.Along)));
                    else sure[i] = true;
                    at += h;
                }
                if (more.Count == 0) { fitted = spline; break; }
                for (int m = more.Count - 1; m >= 0; m--) { points.Insert(more[m].After, more[m].Point); sure.Insert(more[m].After, false); }
            }
            if (fitted == null) return null;
            curves.Add(fitted);
        }
        // A curve that at no place lies on both faces is none of theirs: the two surfaces cross there, beyond the end
        // of one face or the other (the curves are followed a little past the faces, to be sure of reaching their
        // edges). Left in, such a stub is a cut that leads nowhere on the face it does lie on. It turns up where two
        // surfaces touch at a point on the edge of both faces, and cross in two curves through that point: a round
        // along the top of a wall that thins to nothing, where its tool meets the wall's far side. One curve is the
        // cut, up to the point; the other only passes through it, off one face before and off the other after.
        bool OnBoth(Curve3 curve)
        {
            if (curve is not BSpline3 spline) return true;
            // (At 31 places along it; and if at none of those, at 255 before it is given up: a plane that cuts
            // the corner off a face, a fiftieth of the way along a curve followed on across the next face and
            // round the bar, is on that face at one place in fifty.)
            foreach (int places in new[] { 32, 256 })
                for (int i = 1; i < places; i++)
                {
                    if (places == 256 && i % 8 == 0) continue;
                    var x = spline.At(spline.First + (spline.Last - spline.First) * i / places);
                    if (PlaneSplit.Inside(sa.Chords, p.Inverse(x, sa.Centre)) && PlaneSplit.Inside(sb.Chords, q.Inverse(x, sb.Centre))) return true;
                }
            return false;
        }
        curves.RemoveAll(curve => !OnBoth(curve));
        return curves;
    }

    /// <summary>
    /// The straight line all the points lie on (an open curve), or the circle (a closed one, which the points run
    /// once round), to within <paramref name="within"/>; null when they lie on neither.
    /// </summary>
    private static Curve3? Plain(List<Vec3d> points, bool closed, double within)
    {
        if (!closed)
        {
            Vec3d first = points[0], dir = points[^1] - first;
            double length = dir.Length;
            if (!(length > 100 * within)) return null;
            dir /= length;
            foreach (var x in points)
                if ((x - first - dir * Vec3d.Dot(x - first, dir)).Length > within) return null;
            return new Line3(first, dir);
        }
        // (The last point of a closed curve is its first again.) Three points a third of the way round from each
        // other give the plane, the centre and the radius; every point must then be at that radius in that plane.
        int n = points.Count - 1;
        if (n < 6) return null;
        Vec3d a = points[0], b = points[n / 3], c = points[2 * n / 3];
        Vec3d ab = b - a, ac = c - a, normal = Vec3d.Cross(ab, ac);
        double twice = normal.Length;
        if (!(twice > 1e-9 * ab.Length * ac.Length)) return null;
        normal /= twice;
        // The centre of the circle through a, b, c: a + (|ac|²·(ab × ac) × ab + |ab|²·ac × (ab × ac)) / (2·|ab × ac|²).
        var cross = Vec3d.Cross(ab, ac);
        var centre = a + (Vec3d.Cross(cross, ab) * ac.LengthSquared + Vec3d.Cross(ac, cross) * ab.LengthSquared) / (2 * cross.LengthSquared);
        double radius = Vec3d.Distance(a, centre);
        foreach (var x in points)
            if (Math.Abs(Vec3d.Dot(x - centre, normal)) > within || Math.Abs(Vec3d.Distance(x, centre) - radius) > within) return null;
        // Turning the way the points run: from a towards b the short way round.
        return new Ellipse3(centre, a - centre, Vec3d.Cross(normal, a - centre));
    }
}
