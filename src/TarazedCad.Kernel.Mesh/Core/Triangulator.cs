using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>A polygon vertex: 2D position plus the caller's vertex id (ids are what triangles are emitted with).</summary>
internal readonly record struct PolyVertex(Vec2d P, int Id);

/// <summary>
/// Ear-clipping triangulator for planar regions with holes that keeps every boundary vertex (including
/// collinear ones, so no T-junctions are introduced against neighbouring faces). Loops may be given in
/// any orientation and nesting order: counter-clockwise loops are outer boundaries, clockwise loops are
/// holes, and each hole is attached to the smallest outer boundary that contains it. A hole may touch its
/// outline (or an earlier hole) at a vertex or run along part of an outline edge.
/// </summary>
internal static class Triangulator
{
    /// <summary>
    /// Triangulates the loops into counter-clockwise id triples appended to <paramref name="tris"/>.
    /// Returns false (leaving <paramref name="tris"/> unchanged) if the input is degenerate or the
    /// triangulation does not reproduce the region's area.
    /// </summary>
    public static bool TryTriangulate(IReadOnlyList<IReadOnlyList<PolyVertex>> loops, List<int> tris)
    {
        var cleaned = new List<List<PolyVertex>>();
        var box = Box2d.Empty;
        foreach (var l in loops) foreach (var v in l) box.Add(v.P);
        if (box.IsEmpty) return false;
        var size = Math.Max(box.Size.X, box.Size.Y);
        if (!(size > 0)) return false;
        double epsLen = size * 1e-12;
        foreach (var l in loops)
        {
            var c = Clean(l, epsLen);
            if (c.Count >= 3 && Math.Abs(SignedArea(c)) > size * size * 1e-24) cleaned.Add(c);
        }
        if (cleaned.Count == 0) return false;

        // Outers sorted by area, smallest first, so a hole goes to the innermost outer that contains it (an island
        // inside a hole inside an outer works).
        var outers = cleaned.Where(c => SignedArea(c) > 0).OrderBy(c => SignedArea(c)).ToList();
        var holes = cleaned.Where(c => SignedArea(c) < 0).ToList();
        if (outers.Count == 0) return false;
        var assigned = outers.Select(_ => new List<List<PolyVertex>>()).ToList();
        foreach (var h in holes)
        {
            int owner = -1;
            var probe = InteriorProbe(h);
            for (int i = 0; i < outers.Count; i++)
                if (Contains(outers[i], probe)) { owner = i; break; } // smallest first
            if (owner < 0) return false;
            assigned[owner].Add(h);
        }

        double expected = outers.Sum(SignedArea) + holes.Sum(SignedArea);
        var result = new List<int>();
        // Holes are joined to their outer one at a time, rightmost hole first (Eberly, "Triangulation
        // by Ear Clipping"), turning outer + holes into one simple ring that ear clipping can handle.
        for (int i = 0; i < outers.Count; i++)
        {
            var ring = new List<PolyVertex>(outers[i]);
            foreach (var h in assigned[i].OrderByDescending(h => h.Max(p => p.P.X)))
                if (!Bridge(ring, h, assigned[i])) return false;
            if (!EarClip(ring, result, size)) return false;
        }
        // Verify area and that no triangle is inverted.
        double got = 0;
        var pos = new Dictionary<int, Vec2d>();
        foreach (var l in cleaned) foreach (var v in l) pos[v.Id] = v.P;
        for (int t = 0; t < result.Count; t += 3)
        {
            var a = Vec2d.Cross(pos[result[t + 1]] - pos[result[t]], pos[result[t + 2]] - pos[result[t]]) * 0.5;
            if (a < -size * size * 1e-12) return false;
            got += a;
        }
        if (Math.Abs(got - expected) > Math.Max(1e-9 * Math.Abs(expected), size * size * 1e-12)) return false;
        tris.AddRange(result);
        return true;
    }

    /// <summary>Shoelace formula: positive for counter-clockwise loops.</summary>
    public static double SignedArea(IReadOnlyList<PolyVertex> poly)
    {
        double a = 0;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++) a += Vec2d.Cross(poly[j].P, poly[i].P);
        return 0.5 * a;
    }

    private static List<PolyVertex> Clean(IReadOnlyList<PolyVertex> l, double eps)
    {
        var r = new List<PolyVertex>(l.Count);
        foreach (var v in l)
            if (r.Count == 0 || (r[^1].Id != v.Id && !r[^1].P.ApproxEquals(v.P, eps))) r.Add(v);
        while (r.Count > 1 && (r[0].Id == r[^1].Id || r[0].P.ApproxEquals(r[^1].P, eps))) r.RemoveAt(r.Count - 1);
        return r;
    }

    /// <summary>
    /// A point strictly inside the loop, off its boundary, to test which outer loop a hole lies in. (A point on the
    /// hole's own boundary, such as the middle of its first edge, can also lie on the outer loop when the hole touches
    /// it, and the containment test then goes either way.)
    /// </summary>
    private static Vec2d InteriorProbe(List<PolyVertex> loop) => TarazedCad.Geometry.Polygon2d.InteriorPoint(loop.Select(v => v.P).ToList());

    /// <summary>Even–odd point-in-polygon test (crossings of a ray towards +x).</summary>
    private static bool Contains(List<PolyVertex> poly, Vec2d p)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[i].P; var b = poly[j].P;
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>Twice the signed area of triangle o, a, b: positive when o → a → b turns counter-clockwise.</summary>
    private static double Cross2(Vec2d o, Vec2d a, Vec2d b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    /// <summary>Segments cross properly, or an end point of one lies
    /// exactly on the other (exact arithmetic, no tolerance).</summary>
    private static bool SegmentsTouch(Vec2d p1, Vec2d p2, Vec2d q1, Vec2d q2)
    {
        double d1 = Cross2(q1, q2, p1), d2 = Cross2(q1, q2, p2), d3 = Cross2(p1, p2, q1), d4 = Cross2(p1, p2, q2);
        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0))) return true;
        if (d1 == 0 && OnSeg(q1, q2, p1)) return true;
        if (d2 == 0 && OnSeg(q1, q2, p2)) return true;
        if (d3 == 0 && OnSeg(p1, p2, q1)) return true;
        if (d4 == 0 && OnSeg(p1, p2, q2)) return true;
        return false;
    }

    private static bool OnSeg(Vec2d a, Vec2d b, Vec2d p) =>
        Math.Min(a.X, b.X) <= p.X && p.X <= Math.Max(a.X, b.X) && Math.Min(a.Y, b.Y) <= p.Y && p.Y <= Math.Max(a.Y, b.Y);

    /// <summary>True if direction from ring vertex i toward <paramref name="m"/> enters the polygon interior.</summary>
    private static bool LocallyInside(List<PolyVertex> ring, int i, Vec2d m)
    {
        var v = ring[i].P;
        var a = ring[(i - 1 + ring.Count) % ring.Count].P;
        var b = ring[(i + 1) % ring.Count].P;
        var d = m - v;
        var turn = Cross2(a, v, b);
        if (turn > 0) return Vec2d.Cross(b - v, d) > 0 && Vec2d.Cross(d, a - v) > 0;
        if (turn < 0) return !(Vec2d.Cross(a - v, d) >= 0 && Vec2d.Cross(d, b - v) >= 0);
        return Vec2d.Cross(b - v, d) > 0;
    }

    /// <summary>
    /// Merges a hole into the ring with a zero-width cut: from the hole's rightmost vertex M to the nearest ring vertex
    /// V that M can see (the segment enters the ring's interior at V and touches no other ring or hole edge). The ring
    /// becomes … V, M, (around the hole), M, V, … so V and M each appear twice. A hole touching the ring is spliced in
    /// where it touches instead (<see cref="SpliceTouching"/>).
    /// </summary>
    private static bool Bridge(List<PolyVertex> ring, List<PolyVertex> hole, List<List<PolyVertex>> allHoles)
    {
        if (SpliceTouching(ring, hole)) return true;
        int hm = 0;
        for (int i = 1; i < hole.Count; i++)
            if (hole[i].P.X > hole[hm].P.X || (hole[i].P.X == hole[hm].P.X && hole[i].P.Y < hole[hm].P.Y)) hm = i;
        var M = hole[hm].P;
        var order = Enumerable.Range(0, ring.Count).OrderBy(i => Vec2d.Distance(ring[i].P, M)).ToList();
        int chosen = -1;
        foreach (var i in order)
        {
            var V = ring[i].P;
            if (V == M) { chosen = i; break; }
            if (!LocallyInside(ring, i, M)) continue;
            bool ok = true;
            for (int k = 0; k < ring.Count && ok; k++)
            {
                var a = ring[k].P; var b = ring[(k + 1) % ring.Count].P;
                if (a == V || b == V) continue;
                if (SegmentsTouch(V, M, a, b)) ok = false;
            }
            foreach (var h in allHoles)
            {
                if (!ok) break;
                for (int k = 0; k < h.Count && ok; k++)
                {
                    var a = h[k].P; var b = h[(k + 1) % h.Count].P;
                    if (a == M || b == M || a == V || b == V) continue;
                    if (SegmentsTouch(V, M, a, b)) ok = false;
                }
            }
            if (ok) { chosen = i; break; }
        }
        if (chosen < 0) return false;
        var insert = new List<PolyVertex>(hole.Count + 2);
        for (int k = 0; k <= hole.Count; k++) insert.Add(hole[(hm + k) % hole.Count]);
        insert.Add(ring[chosen]);
        ring.InsertRange(chosen + 1, insert);
        return true;
    }

    /// <summary>
    /// A hole that touches the ring (one of its vertices on a ring vertex or on a ring edge) is spliced in at that
    /// point with no cut: … A, T, (around the hole), T, B, … where T is the touching hole vertex and A–B the ring
    /// edge it is on (at a ring vertex A, A itself is the first T). A cut from the rightmost vertex would have to pass
    /// the touching point, which the visibility test rightly refuses. False when nothing touches.
    /// </summary>
    private static bool SpliceTouching(List<PolyVertex> ring, List<PolyVertex> hole)
    {
        var box = Box2d.Empty;
        foreach (var v in ring) box.Add(v.P);
        double tol = Math.Max(box.Size.X, box.Size.Y) * 1e-12;
        for (int h = 0; h < hole.Count; h++)
        {
            var t = hole[h].P;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i].P; var b = ring[(i + 1) % ring.Count].P;
                bool atA = a.ApproxEquals(t, tol);
                bool onEdge = !atA && !b.ApproxEquals(t, tol) && Vec2d.Dot(t - a, b - a) > 0 && Vec2d.Dot(t - b, a - b) > 0
                              && Math.Abs(Cross2(a, b, t)) <= tol * (b - a).Length;
                if (!atA && !onEdge) continue;
                // At a ring vertex the ring already passes through T: go round the hole from the next hole vertex
                // and come back to T. On an edge, T is inserted first as well.
                var insert = new List<PolyVertex>(hole.Count + 1);
                if (onEdge) insert.Add(hole[h]);
                for (int k = 1; k <= hole.Count; k++) insert.Add(hole[(h + k) % hole.Count]);
                ring.InsertRange(i + 1, insert);
                // A hole edge lying along the ring edge (the hole is a notch in the outline) leaves a spike at a copy
                // of T: the ring runs to T and straight back. Dropping that copy leaves the notched outline.
                int first = onEdge ? i + 1 : i, second = i + insert.Count;
                foreach (var c in new[] { second, first })
                {
                    int n = ring.Count;
                    var p = ring[(c - 1 + n) % n].P; var q = ring[(c + 1) % n].P; var v = ring[c].P;
                    if (Math.Abs(Cross2(p, v, q)) <= tol * Math.Max((p - v).Length, (q - v).Length) && Vec2d.Dot(p - v, q - v) > 0) ring.RemoveAt(c);
                }
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Ear clipping: an "ear" is three consecutive vertices forming a convex corner with no other vertex inside the
    /// triangle; cutting it off leaves a smaller simple polygon. Repeats until three vertices remain. The ring is a
    /// doubly linked list over indices; a full lap without finding an ear means the polygon is invalid.
    /// </summary>
    private static bool EarClip(List<PolyVertex> ring, List<int> tris, double size)
    {
        int n = ring.Count;
        if (n < 3) return false;
        var prev = new int[n]; var next = new int[n];
        for (int i = 0; i < n; i++) { prev[i] = (i - 1 + n) % n; next[i] = (i + 1) % n; }
        double epsArea = size * size * 1e-15;
        int count = n, cur = 0, stall = 0;
        var removed = new bool[n];
        while (count > 3)
        {
            int p = prev[cur], nx = next[cur];
            if (IsEar(ring, prev, next, removed, p, cur, nx, epsArea, count))
            {
                tris.Add(ring[p].Id); tris.Add(ring[cur].Id); tris.Add(ring[nx].Id);
                next[p] = nx; prev[nx] = p; removed[cur] = true; count--;
                cur = p; stall = 0;
                continue;
            }
            cur = nx;
            if (++stall > count + 1) return false;
        }
        {
            int p = prev[cur], nx = next[cur];
            var c = Cross2(ring[p].P, ring[cur].P, ring[nx].P);
            if (c > epsArea) { tris.Add(ring[p].Id); tris.Add(ring[cur].Id); tris.Add(ring[nx].Id); }
            else if (c < -epsArea) return false;
            else
            {
                // A zero-area remainder is only harmless if two of its corners coincide.
                if (!(ring[p].P == ring[cur].P || ring[cur].P == ring[nx].P || ring[p].P == ring[nx].P)) return false;
            }
        }
        return true;
    }

    private static bool IsEar(List<PolyVertex> ring, int[] prev, int[] next, bool[] removed, int ip, int ic, int inx, double epsArea, int count)
    {
        var a = ring[ip].P; var b = ring[ic].P; var c = ring[inx].P;
        // Reflex or flat corners are never ears; the remaining vertices are checked against the triangle, with a
        // bounding-box rejection first. Vertices at the same position as a corner (bridge duplicates) are ignored.
        if (Cross2(a, b, c) <= epsArea) return false;
        double minX = Math.Min(a.X, Math.Min(b.X, c.X)), maxX = Math.Max(a.X, Math.Max(b.X, c.X));
        double minY = Math.Min(a.Y, Math.Min(b.Y, c.Y)), maxY = Math.Max(a.Y, Math.Max(b.Y, c.Y));
        int k = next[inx];
        for (int guard = 0; k != ip && guard < count; guard++, k = next[k])
        {
            var p = ring[k].P;
            if (p.X < minX || p.X > maxX || p.Y < minY || p.Y > maxY) continue;
            if (p == a || p == b || p == c) continue;
            // Inside or on the boundary of the candidate ear blocks it.
            if (Cross2(a, b, p) >= -epsArea && Cross2(b, c, p) >= -epsArea && Cross2(c, a, p) >= -epsArea) return false;
        }
        return true;
    }
}
