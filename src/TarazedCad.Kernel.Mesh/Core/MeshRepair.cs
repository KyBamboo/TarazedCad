using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>
/// Clean-up of triangle soups produced by epsilon-based boolean splitting: removes triangles that make an edge
/// non-manifold (smallest first) and closes the tiny holes left where sliver fragments were misclassified.
/// </summary>
internal static class MeshRepair
{
    private static long Key(int a, int b) => ((long)a << 32) | (uint)b;

    /// <summary>
    /// Up to three rounds of: stitch the open boundary, prune non-manifold edges, fill small holes (at most
    /// <paramref name="maxHoleEdges"/> edges); stops early when a round changes nothing. Works in place on the lists.
    /// </summary>
    public static void Run(List<Vec3d> pts, List<int> tris, List<int> tf, int maxHoleEdges, double stitchTol)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            int before = tf.Count;
            bool changed = StitchBoundary(pts, tris, tf, stitchTol);
            PruneNonManifold(pts, tris, tf);
            FillHoles(pts, tris, tf, maxHoleEdges);
            if (!changed && tf.Count == before) break;
        }
        PruneNonManifold(pts, tris, tf);
    }

    /// <summary>Removes identical triangles: an oppositely wound pair cancels, an exact duplicate keeps one copy; also drops repeated-index triangles.</summary>
    public static void CancelFolds(List<int> tris, List<int> tf)
    {
        int n = tf.Count;
        var seen = new Dictionary<(int, int, int), List<int>>();
        var dead = new bool[n];
        for (int t = 0; t < n; t++)
        {
            int a = tris[3 * t], b = tris[3 * t + 1], c = tris[3 * t + 2];
            if (a == b || b == c || a == c) { dead[t] = true; continue; }
            var sorted = new[] { a, b, c }; Array.Sort(sorted);
            var key = (sorted[0], sorted[1], sorted[2]);
            if (!seen.TryGetValue(key, out var lst)) { seen[key] = new List<int> { t }; continue; }
            foreach (var o in lst)
            {
                if (dead[o]) continue;
                // Same vertex set: same winding if o's first two corners appear consecutively in t's cyclic order.
                bool same = (tris[3 * o] == a && tris[3 * o + 1] == b) || (tris[3 * o] == b && tris[3 * o + 1] == c) || (tris[3 * o] == c && tris[3 * o + 1] == a);
                dead[o] = true;
                if (!same) dead[t] = true;
                break;
            }
            if (!dead[t]) lst.Add(t);
        }
        if (!dead.Any(x => x)) return;
        var t2 = new List<int>(tris.Count); var f2 = new List<int>(n);
        for (int t = 0; t < n; t++)
        {
            if (dead[t]) continue;
            t2.Add(tris[3 * t]); t2.Add(tris[3 * t + 1]); t2.Add(tris[3 * t + 2]); f2.Add(tf[t]);
        }
        tris.Clear(); tris.AddRange(t2); tf.Clear(); tf.AddRange(f2);
    }

    /// <summary>Half-edges (a → b, owning triangle) whose reverse
    /// b → a belongs to no triangle: the open boundary.</summary>
    private static List<(int a, int b, int t)> OpenHalfEdges(List<int> tris, int nt)
    {
        var half = new HashSet<long>(LongComparer.Instance);
        for (int t = 0; t < nt; t++)
            for (int j = 0; j < 3; j++) half.Add(Key(tris[3 * t + j], tris[3 * t + (j + 1) % 3]));
        var open = new List<(int, int, int)>();
        for (int t = 0; t < nt; t++)
            for (int j = 0; j < 3; j++)
            {
                int a = tris[3 * t + j], b = tris[3 * t + (j + 1) % 3];
                if (!half.Contains(Key(b, a))) open.Add((a, b, t));
            }
        return open;
    }

    /// <summary>
    /// Boundary-only welding with a generous tolerance: near-coincident vertices that both sit on the open boundary are merged,
    /// then boundary vertices lying on another open edge are inserted into it (triangle split).
    /// </summary>
    private static bool StitchBoundary(List<Vec3d> pts, List<int> tris, List<int> tf, double tol)
    {
        int nt = tf.Count;
        var open = OpenHalfEdges(tris, nt);
        if (open.Count == 0) return false;
        bool changed = false;
        var bverts = new SortedSet<int>();
        foreach (var (a, b, _) in open) { bverts.Add(a); bverts.Add(b); }
        double inv = 1.0 / tol;
        var grid = new Dictionary<long, List<int>>(LongComparer.Instance);
        static long CK(long x, long y, long z) => unchecked((x * 73856093L) ^ (y * 19349663L) ^ (z * 83492791L));
        foreach (var v in bverts)
        {
            var p = pts[v];
            var k = CK((long)Math.Floor(p.X * inv), (long)Math.Floor(p.Y * inv), (long)Math.Floor(p.Z * inv));
            if (!grid.TryGetValue(k, out var l)) grid[k] = l = new List<int>(2);
            l.Add(v);
        }
        // Union–find over boundary vertices; the lower index is always kept as the representative, so merging is
        // deterministic and every triangle is then re-pointed at its representatives.
        var parent = new Dictionary<int, int>();
        int Find(int x) { while (parent.TryGetValue(x, out var p) && p != x) x = p; return x; }
        foreach (var v in bverts)
        {
            var p = pts[v];
            long cx = (long)Math.Floor(p.X * inv), cy = (long)Math.Floor(p.Y * inv), cz = (long)Math.Floor(p.Z * inv);
            for (long dx = -1; dx <= 1; dx++) for (long dy = -1; dy <= 1; dy++) for (long dz = -1; dz <= 1; dz++)
                    {
                        if (!grid.TryGetValue(CK(cx + dx, cy + dy, cz + dz), out var l)) continue;
                        foreach (var w in l)
                        {
                            if (w >= v) continue;
                            if (Vec3d.DistanceSquared(pts[w], p) > tol * tol) continue;
                            int rv = Find(v), rw = Find(w);
                            if (rv == rw) continue;
                            int lo = Math.Min(rv, rw), hi = Math.Max(rv, rw);
                            parent[hi] = lo; if (!parent.ContainsKey(lo)) parent[lo] = lo;
                            changed = true;
                        }
                    }
        }
        if (changed)
        {
            for (int i = 0; i < tris.Count; i++) tris[i] = Find(tris[i]);
            CancelFolds(tris, tf);
            nt = tf.Count;
        }

        // Insert boundary vertices into open edges they lie on.
        open = OpenHalfEdges(tris, nt);
        if (open.Count == 0) return changed;
        var verts = new SortedSet<int>();
        foreach (var (a, b, _) in open) { verts.Add(a); verts.Add(b); }
        var splits = new List<(int tri, int a, int b, List<(double t, int id)> mids)>();
        foreach (var (a, b, t) in open)
        {
            var pa = pts[a]; var d = pts[b] - pa; double l2 = d.LengthSquared;
            if (l2 < 1e-30) continue;
            List<(double, int)>? mids = null;
            foreach (var w in verts)
            {
                if (w == a || w == b) continue;
                double u = Vec3d.Dot(pts[w] - pa, d) / l2;
                if (u <= 1e-6 || u >= 1 - 1e-6) continue;
                if (Vec3d.Distance(pa + d * u, pts[w]) > tol) continue;
                (mids ??= new List<(double, int)>()).Add((u, w));
            }
            if (mids != null) splits.Add((t, a, b, mids));
        }
        var done = new HashSet<int>();
        foreach (var sp in splits)
        {
            if (!done.Add(sp.tri)) continue; // one split per triangle per pass
            int owner = sp.tri;
            for (int j = 0; j < 3; j++)
            {
                if (tris[3 * owner + j] != sp.a || tris[3 * owner + (j + 1) % 3] != sp.b) continue;
                // Split triangle (a, b, x) into a fan from x over a, m1, m2, …, b; winding is preserved.
                int x = tris[3 * owner + (j + 2) % 3];
                sp.mids.Sort((p, q) => p.t.CompareTo(q.t));
                var seq = new List<int> { sp.a };
                seq.AddRange(sp.mids.Select(m => m.id)); seq.Add(sp.b);
                tris[3 * owner] = seq[0]; tris[3 * owner + 1] = seq[1]; tris[3 * owner + 2] = x;
                for (int k = 1; k + 1 < seq.Count; k++) { tris.Add(seq[k]); tris.Add(seq[k + 1]); tris.Add(x); tf.Add(tf[owner]); }
                changed = true;
                break;
            }
        }
        return changed;
    }

    private static double Area(List<Vec3d> pts, List<int> tris, int t) =>
        Vec3d.Cross(pts[tris[3 * t + 1]] - pts[tris[3 * t]], pts[tris[3 * t + 2]] - pts[tris[3 * t]]).Length * 0.5;

    /// <summary>
    /// Makes every edge manifold by deleting triangles: where more than two triangles share an edge the smallest are
    /// removed until two remain, and where one directed edge is used twice the smaller triangle goes. Repeats (up to
    /// 8 passes) because removals can expose new problems; the holes left behind are for <see cref="FillHoles"/>.
    /// </summary>
    public static void PruneNonManifold(List<Vec3d> pts, List<int> tris, List<int> tf)
    {
        for (int pass = 0; pass < 8; pass++)
        {
            int nt = tf.Count;
            var edgeTris = new Dictionary<long, List<int>>(nt * 2, LongComparer.Instance);
            for (int t = 0; t < nt; t++)
                for (int j = 0; j < 3; j++)
                {
                    int a = tris[3 * t + j], b = tris[3 * t + (j + 1) % 3];
                    var k = Key(Math.Min(a, b), Math.Max(a, b));
                    if (!edgeTris.TryGetValue(k, out var l)) edgeTris[k] = l = new List<int>(2);
                    l.Add(t);
                }
            var remove = new HashSet<int>();
            foreach (var kv in edgeTris)
            {
                if (kv.Value.Count <= 2) continue;
                var live = kv.Value.Where(t => !remove.Contains(t)).OrderBy(t => Area(pts, tris, t)).ToList();
                while (live.Count > 2)
                {
                    remove.Add(live[0]); live.RemoveAt(0);
                }
            }
            // Directed duplicates (same orientation twice on an edge) are also invalid.
            var directed = new Dictionary<long, int>(nt * 2, LongComparer.Instance);
            for (int t = 0; t < nt; t++)
            {
                if (remove.Contains(t)) continue;
                for (int j = 0; j < 3; j++)
                {
                    var k = Key(tris[3 * t + j], tris[3 * t + (j + 1) % 3]);
                    if (directed.TryGetValue(k, out var o))
                    {
                        int victim = Area(pts, tris, o) < Area(pts, tris, t) ? o : t;
                        remove.Add(victim);
                        if (victim == t) break;
                        directed[k] = t;
                    }
                    else directed[k] = t;
                }
            }
            if (remove.Count == 0) return;
            var t2 = new List<int>(tris.Count); var f2 = new List<int>(nt);
            for (int t = 0; t < nt; t++)
            {
                if (remove.Contains(t)) continue;
                t2.Add(tris[3 * t]); t2.Add(tris[3 * t + 1]); t2.Add(tris[3 * t + 2]); f2.Add(tf[t]);
            }
            tris.Clear(); tris.AddRange(t2); tf.Clear(); tf.AddRange(f2);
        }
    }

    /// <summary>
    /// Follows open half-edges into boundary loops and closes each loop of at most <paramref name="maxHoleEdges"/>
    /// edges: either as a T-junction split (<see cref="TrySplitOwner"/>) or by triangulating the loop with the face id
    /// of a neighbouring triangle. Fill triangles run the loop backwards so they join the existing winding.
    /// </summary>
    public static void FillHoles(List<Vec3d> pts, List<int> tris, List<int> tf, int maxHoleEdges)
    {
        int nt = tf.Count;
        var half = new HashSet<long>(LongComparer.Instance);
        for (int t = 0; t < nt; t++)
            for (int j = 0; j < 3; j++) half.Add(Key(tris[3 * t + j], tris[3 * t + (j + 1) % 3]));
        // Open half-edges: no reverse twin.
        var next = new Dictionary<int, List<(int to, int tri)>>();
        for (int t = 0; t < nt; t++)
            for (int j = 0; j < 3; j++)
            {
                int a = tris[3 * t + j], b = tris[3 * t + (j + 1) % 3];
                if (half.Contains(Key(b, a))) continue;
                if (!next.TryGetValue(a, out var l)) next[a] = l = new List<(int, int)>(1);
                l.Add((b, t));
            }
        if (next.Count == 0) return;
        var used = new HashSet<(int, int)>();
        foreach (var start in next.Keys.OrderBy(k => k).ToList())
        {
            foreach (var first in next[start].ToList())
            {
                if (used.Contains((start, first.to))) continue;
                var loop = new List<int> { start };
                var loopTris = new List<int> { first.tri };
                int cur = first.to; bool ok = true;
                used.Add((start, first.to));
                while (cur != start)
                {
                    if (loop.Count > maxHoleEdges) { ok = false; break; }
                    loop.Add(cur);
                    if (!next.TryGetValue(cur, out var outs)) { ok = false; break; }
                    var cand = outs.Where(o => !used.Contains((cur, o.to))).ToList();
                    if (cand.Count == 0) { ok = false; break; }
                    var pick = cand[0];
                    // Several open edges leave this vertex: holes touch here (or one hole touches itself). The one
                    // that stays on this hole is the sharpest turn towards it; any other would carry the loop on
                    // round the next hole. When the turns cannot be told apart, this loop is left open.
                    if (cand.Count > 1)
                    {
                        if (SharpestTurn(pts, tris, loop[^2], cur, loopTris[^1], cand) is not { } turn) { ok = false; break; }
                        pick = turn;
                    }
                    used.Add((cur, pick.to));
                    loopTris.Add(pick.tri);
                    cur = pick.to;
                }
                if (!ok || loop.Count < 3) continue;
                if (TrySplitOwner(pts, tris, tf, loop, loopTris)) continue;
                // Fill: new triangles traverse the loop in reverse.
                loop.Reverse();
                int face = tf[loopTris[0]];
                var fill = new List<int>();
                if (loop.Count == 3) { fill.Add(loop[0]); fill.Add(loop[1]); fill.Add(loop[2]); }
                else if (!TriangulateLoop(pts, loop, fill)) continue;
                for (int i = 0; i < fill.Count; i += 3)
                {
                    tris.Add(fill[i]); tris.Add(fill[i + 1]); tris.Add(fill[i + 2]); tf.Add(face);
                }
            }
        }
    }

    /// <summary>
    /// Of the open half-edges <paramref name="cand"/> leaving <paramref name="v"/>, the one that continues the boundary
    /// of the hole arrived along from <paramref name="prev"/> (in triangle <paramref name="inTri"/>), or null when that
    /// cannot be told. The surface lies left of its open half-edges and the hole right of them (seen from outside), so
    /// this hole is the wedge swept turning counter-clockwise about the surface normal from the way back to prev: the
    /// edge reached first, i.e. the sharpest right turn.
    /// </summary>
    private static (int to, int tri)? SharpestTurn(List<Vec3d> pts, List<int> tris, int prev, int v, int inTri, List<(int to, int tri)> cand)
    {
        Vec3d Normal(int t) => Vec3d.Cross(pts[tris[3 * t + 1]] - pts[tris[3 * t]], pts[tris[3 * t + 2]] - pts[tris[3 * t]]);
        // The local normal: the triangles along the incoming edge and the candidate edges, area-weighted.
        var n = Normal(inTri);
        foreach (var c in cand) n += Normal(c.tri);
        if (!(n.Length > 1e-300)) return null;
        n = n.Normalized();
        Vec3d Flat(Vec3d d) => d - n * Vec3d.Dot(d, n);
        var back = Flat(pts[prev] - pts[v]);
        if (!(back.Length > 1e-300)) return null;
        (int, int)? best = null; double bestAngle = double.MaxValue, second = double.MaxValue;
        foreach (var c in cand)
        {
            var d = Flat(pts[c.to] - pts[v]);
            if (!(d.Length > 1e-300)) return null;
            // Counter-clockwise angle about n from the way back to this edge, in (0, 2π].
            double ang = Math.Atan2(Vec3d.Dot(n, Vec3d.Cross(back, d)), Vec3d.Dot(back, d));
            if (ang <= 0) ang += 2 * Math.PI;
            if (ang < bestAngle) { second = bestAngle; bestAngle = ang; best = c; }
            else if (ang < second) second = ang;
        }
        // Two edges leaving in the same direction: no telling which belongs to this hole.
        return second - bestAngle > 1e-9 ? best : null;
    }

    /// <summary>
    /// A thin hole whose boundary hugs one long edge p-&gt;q is a T-junction: split the triangle owning p-&gt;q at the
    /// loop's other vertices instead of adding degenerate triangles.
    /// </summary>
    private static bool TrySplitOwner(List<Vec3d> pts, List<int> tris, List<int> tf, List<int> loop, List<int> loopTris)
    {
        int n = loop.Count;
        int li = 0; double best = -1;
        for (int i = 0; i < n; i++)
        {
            double d = Vec3d.Distance(pts[loop[i]], pts[loop[(i + 1) % n]]);
            if (d > best) { best = d; li = i; }
        }
        int p = loop[li], q = loop[(li + 1) % n];
        var a = pts[p]; var dir = pts[q] - a; double len2 = dir.LengthSquared;
        if (len2 < 1e-30) return false;
        var mids = new List<(double t, int id)>();
        for (int k = 2; k < n + 1; k++)
        {
            int id = loop[(li + k) % n];
            if (id == p || id == q) continue;
            double t = Vec3d.Dot(pts[id] - a, dir) / len2;
            if (t <= 0 || t >= 1) return false;
            if (Vec3d.Distance(a + dir * t, pts[id]) > 2e-3 * best) return false;
            mids.Add((t, id));
        }
        if (mids.Count == 0) return false;
        mids.Sort((x, y) => x.t.CompareTo(y.t));
        int owner = loopTris[li];
        for (int j = 0; j < 3; j++)
        {
            if (tris[3 * owner + j] != p || tris[3 * owner + (j + 1) % 3] != q) continue;
            int x = tris[3 * owner + (j + 2) % 3];
            var seq = new List<int> { p };
            seq.AddRange(mids.Select(m => m.id));
            seq.Add(q);
            tris[3 * owner] = seq[0]; tris[3 * owner + 1] = seq[1]; tris[3 * owner + 2] = x;
            for (int k = 1; k + 1 < seq.Count; k++) { tris.Add(seq[k]); tris.Add(seq[k + 1]); tris.Add(x); tf.Add(tf[owner]); }
            return true;
        }
        return false;
    }

    private static bool TriangulateLoop(List<Vec3d> pts, List<int> loop, List<int> tris)
    {
        Vec3d n = Vec3d.Zero;
        for (int i = 0; i < loop.Count; i++) n += Vec3d.Cross(pts[loop[i]], pts[loop[(i + 1) % loop.Count]]);
        n = n.Normalized();
        if (n.IsZero())
        {
            for (int i = 1; i + 1 < loop.Count; i++) { tris.Add(loop[0]); tris.Add(loop[i]); tris.Add(loop[i + 1]); }
            return true;
        }
        var u = n.AnyPerpendicular(); var w = Vec3d.Cross(n, u);
        var o = pts[loop[0]];
        var pv = new List<PolyVertex>(loop.Count);
        foreach (var id in loop) { var d = pts[id] - o; pv.Add(new PolyVertex(new Vec2d(Vec3d.Dot(d, u), Vec3d.Dot(d, w)), id)); }
        int before = tris.Count;
        if (Triangulator.TryTriangulate(new IReadOnlyList<PolyVertex>[] { pv }, tris))
        {
            // Loop vertices that land on the same point in this projection (an edge along the loop's mean normal: the
            // loop is far from flat) are merged by the triangulator, and its triangles then miss loop edges: such a
            // fill cannot close the hole and only adds new open edges, so the loop is left as it is.
            if (tris.Count - before == 3 * (loop.Count - 2)) return true;
            tris.RemoveRange(before, tris.Count - before);
            return false;
        }
        for (int i = 1; i + 1 < loop.Count; i++) { tris.Add(loop[0]); tris.Add(loop[i]); tris.Add(loop[i + 1]); }
        return true;
    }
}
