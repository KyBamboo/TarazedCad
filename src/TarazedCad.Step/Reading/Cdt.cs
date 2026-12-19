using TarazedCad.Mathematics;

namespace TarazedCad.Step.Reading;

/// <summary>
/// Triangulation of a UV-space domain: starts from an ear-clipped triangulation of the boundary rings,
/// restores the (constrained) Delaunay property by edge flips and supports Steiner point insertion.
/// Edges without a twin triangle are domain boundary and never flip.
/// </summary>
internal sealed class Cdt
{
    public readonly List<Vec2d> Pts;
    public readonly List<int> Tri;       // 3 per triangle, CCW
    private readonly List<int> _nb;      // 3 per triangle: neighbour across edge (v[e], v[e+1]) or -1
    // _last: triangle of the previous insertion, where the next point-location walk starts. _eps: area tolerance
    // (1e-12 of the extent squared) for the orientation tests.
    private int _last;
    private readonly double _eps;

    public Cdt(List<Vec2d> pts, List<int> tris)
    {
        Pts = pts; Tri = tris;
        _nb = new List<int>(tris.Count);
        for (int i = 0; i < tris.Count; i++) _nb.Add(-1);
        // Neighbour table from half-edges: a directed edge (a, b) is packed into one long key, and the triangle across
        // it is the one owning the twin (b, a). An edge without a twin is on the domain boundary and keeps -1.
        var map = new Dictionary<long, int>(tris.Count, LongComparer.Instance);
        for (int t = 0; t < tris.Count / 3; t++)
            for (int e = 0; e < 3; e++)
            {
                long key = ((long)tris[3 * t + e] << 32) | (uint)tris[3 * t + (e + 1) % 3];
                map[key] = 3 * t + e;
            }
        for (int t = 0; t < tris.Count / 3; t++)
            for (int e = 0; e < 3; e++)
            {
                long twin = ((long)tris[3 * t + (e + 1) % 3] << 32) | (uint)tris[3 * t + e];
                if (map.TryGetValue(twin, out int other) && other / 3 != t) _nb[3 * t + e] = other / 3;
            }
        double scale = 0;
        var bb = new Vec2d[0];
        double minx = double.MaxValue, maxx = double.MinValue, miny = double.MaxValue, maxy = double.MinValue;
        foreach (var p in pts) { minx = Math.Min(minx, p.X); maxx = Math.Max(maxx, p.X); miny = Math.Min(miny, p.Y); maxy = Math.Max(maxy, p.Y); }
        scale = Math.Max(maxx - minx, maxy - miny);
        _eps = 1e-12 * scale * scale;
    }

    public int TriangleCount => Tri.Count / 3;

    /// <summary>Twice the signed area of (a, b, p): positive when p is left of a → b (counter-clockwise).</summary>
    private double Orient(int a, int b, Vec2d p)
    {
        var pa = Pts[a]; var pb = Pts[b];
        return (pb.X - pa.X) * (p.Y - pa.Y) - (pb.Y - pa.Y) * (p.X - pa.X);
    }

    private double Orient(Vec2d a, Vec2d b, Vec2d c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    /// <summary>
    /// The in-circle determinant: true when d lies inside the circumcircle of the counter-clockwise triangle a, b, c,
    /// by more than a relative tolerance (so near-cocircular points do not flip back and forth).
    /// </summary>
    private bool InCircle(Vec2d a, Vec2d b, Vec2d c, Vec2d d)
    {
        double adx = a.X - d.X, ady = a.Y - d.Y, bdx = b.X - d.X, bdy = b.Y - d.Y, cdx = c.X - d.X, cdy = c.Y - d.Y;
        double ab = adx * bdy - bdx * ady, bc = bdx * cdy - cdx * bdy, ca = cdx * ady - adx * cdy;
        double det = (adx * adx + ady * ady) * bc + (bdx * bdx + bdy * bdy) * ca + (cdx * cdx + cdy * cdy) * ab;
        double sc = (adx * adx + ady * ady) + (bdx * bdx + bdy * bdy) + (cdx * cdx + cdy * cdy);
        return det > 1e-10 * sc * sc;
    }

    /// <summary>
    /// Lawson flip: when the far vertex D of the neighbour across edge e of t lies inside t's circumcircle, the shared
    /// edge A-B is replaced by C-D (only if the quad is convex, so both new triangles are valid) and the neighbour
    /// links of the four outer edges are updated. Edges without a neighbour (the boundary) never flip.
    /// </summary>
    private bool TryFlip(int t, int e)
    {
        int n = _nb[3 * t + e];
        if (n < 0) return false;
        int A = Tri[3 * t + e], B = Tri[3 * t + (e + 1) % 3], C = Tri[3 * t + (e + 2) % 3];
        int j = -1;
        for (int k = 0; k < 3; k++) if (Tri[3 * n + k] == B && Tri[3 * n + (k + 1) % 3] == A) { j = k; break; }
        if (j < 0) return false;
        int D = Tri[3 * n + (j + 2) % 3];
        if (!InCircle(Pts[A], Pts[B], Pts[C], Pts[D])) return false;
        // quad A D B C must be strictly convex
        if (Orient(Pts[C], Pts[A], Pts[D]) <= _eps || Orient(Pts[D], Pts[B], Pts[C]) <= _eps) return false;
        int tBC = _nb[3 * t + (e + 1) % 3], tCA = _nb[3 * t + (e + 2) % 3];
        int nAD = _nb[3 * n + (j + 1) % 3], nDB = _nb[3 * n + (j + 2) % 3];
        // t := (C,A,D), n := (D,B,C)
        Tri[3 * t] = C; Tri[3 * t + 1] = A; Tri[3 * t + 2] = D;
        _nb[3 * t] = tCA; _nb[3 * t + 1] = nAD; _nb[3 * t + 2] = n;
        Tri[3 * n] = D; Tri[3 * n + 1] = B; Tri[3 * n + 2] = C;
        _nb[3 * n] = nDB; _nb[3 * n + 1] = tBC; _nb[3 * n + 2] = t;
        Replace(nAD, n, t);
        Replace(tBC, t, n);
        return true;
    }

    private void Replace(int tri, int oldN, int newN)
    {
        if (tri < 0) return;
        for (int k = 0; k < 3; k++) if (_nb[3 * tri + k] == oldN) { _nb[3 * tri + k] = newN; return; }
    }

    /// <summary>Flips edges until the triangulation is (constrained) Delaunay.</summary>
    public void LegalizeAll()
    {
        // Flip-based legalisation is O(n^2) in the worst case (ear-clipped strips need many flips), so the
        // safety limit grows quadratically but is capped to keep pathological faces bounded.
        long limit = 3 * Math.Max(20L * TriangleCount + 100, Math.Min(4L * TriangleCount * TriangleCount, 30_000_000L));
        long guard = 0;
        var stack = new Stack<(int, int)>();
        for (int t = TriangleCount - 1; t >= 0; t--) for (int e = 2; e >= 0; e--) stack.Push((t, e));
        while (stack.Count > 0 && guard++ < limit)
        {
            var (t, e) = stack.Pop();
            if (TryFlip(t, e))
            {
                int n = _nb[3 * t + 2];
                stack.Push((t, 0)); stack.Push((t, 1)); stack.Push((n, 0)); stack.Push((n, 1));
            }
        }
        if (stack.Count > 0) GuardHit = true;
    }

    /// <summary>Set when <see cref="LegalizeAll"/> stopped at its safety limit (the mesh is valid but not fully Delaunay).</summary>
    public bool GuardHit { get; private set; }

    /// <summary>
    /// The triangle containing p: walks from the last one toward p, crossing the edge p lies beyond each time; falls
    /// back to a scan of all triangles when the walk ends at the boundary.
    /// </summary>
    private int Locate(Vec2d p)
    {
        int t = Math.Min(_last, TriangleCount - 1);
        if (t < 0) return -1;
        int steps = 0, max = 3 * TriangleCount + 20;
        while (steps++ < max)
        {
            bool moved = false;
            for (int e = 0; e < 3; e++)
            {
                int a = Tri[3 * t + e], b = Tri[3 * t + (e + 1) % 3];
                if (Orient(a, b, p) < -_eps)
                {
                    int n = _nb[3 * t + e];
                    if (n < 0) continue;
                    t = n; moved = true; break;
                }
            }
            if (!moved)
            {
                // inside, or stuck behind a boundary: verify
                if (Inside(t, p)) return t;
                break;
            }
        }
        for (int i = 0; i < TriangleCount; i++) if (Inside(i, p)) return i;
        return -1;
    }

    private bool Inside(int t, Vec2d p)
    {
        for (int e = 0; e < 3; e++)
            if (Orient(Tri[3 * t + e], Tri[3 * t + (e + 1) % 3], p) < -_eps) return false;
        return true;
    }

    /// <summary>Distance from p to the segment between vertices a and b.</summary>
    private double DistToEdge(int a, int b, Vec2d p)
    {
        var pa = Pts[a]; var pb = Pts[b];
        var ab = pb - pa; double l2 = ab.LengthSquared;
        double s = l2 > 0 ? MathX.Clamp(Vec2d.Dot(p - pa, ab) / l2, 0, 1) : 0;
        return Vec2d.Distance(pa + ab * s, p);
    }

    /// <summary>
    /// Inserts a Steiner point; returns its index or -1 if outside or closer than <paramref name="margin"/> to an
    /// edge of the boundary. A point on an edge between two triangles divides that edge.
    /// </summary>
    public int Insert(Vec2d p, double margin)
    {
        int t = Locate(p);
        if (t < 0) return -1;
        int a = Tri[3 * t], b = Tri[3 * t + 1], c = Tri[3 * t + 2];
        double tiny = margin * 0.02;
        var asked = p;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            double d0 = DistToEdge(a, b, p), d1 = DistToEdge(b, c, p), d2 = DistToEdge(c, a, p);
            if ((_nb[3 * t] < 0 && d0 < margin) || (_nb[3 * t + 1] < 0 && d1 < margin) || (_nb[3 * t + 2] < 0 && d2 < margin)) return -1;
            if (d0 >= tiny && d1 >= tiny && d2 >= tiny) break;
            if (attempt == 1) return OnEdge(t, asked, tiny);
            // (nearly) collinear with an interior edge: nudge towards the centroid
            var cen = new Vec2d((Pts[a].X + Pts[b].X + Pts[c].X) / 3, (Pts[a].Y + Pts[b].Y + Pts[c].Y) / 3);
            var dir = (cen - p).Normalized();
            p = p + dir * (tiny * 4);
        }
        // Split triangle (a, b, c) into (a, b, v), (b, c, v), (c, a, v), reusing slot t for the first, then restore the
        // Delaunay property by flipping edges opposite v.
        int v = Pts.Count; Pts.Add(p);
        int nAB = _nb[3 * t], nBC = _nb[3 * t + 1], nCA = _nb[3 * t + 2];
        int t1 = TriangleCount, t2 = t1 + 1;
        for (int k = 0; k < 6; k++) { Tri.Add(0); _nb.Add(-1); }
        Tri[3 * t] = a; Tri[3 * t + 1] = b; Tri[3 * t + 2] = v;
        Tri[3 * t1] = b; Tri[3 * t1 + 1] = c; Tri[3 * t1 + 2] = v;
        Tri[3 * t2] = c; Tri[3 * t2 + 1] = a; Tri[3 * t2 + 2] = v;
        _nb[3 * t] = nAB; _nb[3 * t + 1] = t1; _nb[3 * t + 2] = t2;
        _nb[3 * t1] = nBC; _nb[3 * t1 + 1] = t2; _nb[3 * t1 + 2] = t;
        _nb[3 * t2] = nCA; _nb[3 * t2 + 1] = t; _nb[3 * t2 + 2] = t1;
        Replace(nBC, t, t1);
        Replace(nCA, t, t2);
        _last = t;
        var stack = new Stack<(int, int)>();
        stack.Push((t, 0)); stack.Push((t1, 0)); stack.Push((t2, 0));
        int guard = 0;
        while (stack.Count > 0 && guard++ < 10000)
        {
            var (tt, e) = stack.Pop();
            if (TryFlip(tt, e))
            {
                int n = _nb[3 * tt + 2];
                stack.Push((tt, 0)); stack.Push((tt, 1)); stack.Push((n, 0)); stack.Push((n, 1));
            }
        }
        return v;
    }
    /// <summary>
    /// A point on an edge of triangle t that has a triangle on its other side too, and which a nudge into t does not
    /// get clear of t's edges (t is a sliver: a long thin triangle between two near points of the boundary and a
    /// far one, with the point on its long side). The point divides that edge, at its foot on it, and the two
    /// triangles on the edge become four. Returns the point's index, or -1 where it is not on just one such edge.
    /// </summary>
    private int OnEdge(int t, Vec2d p, double tiny)
    {
        int e = -1;
        for (int k = 0; k < 3; k++)
        {
            if (DistToEdge(Tri[3 * t + k], Tri[3 * t + (k + 1) % 3], p) >= tiny) continue;
            // (Near two edges is near the corner between them, where there is a point already.)
            if (e >= 0) return -1;
            e = k;
        }
        if (e < 0) return -1;
        int n = _nb[3 * t + e];
        if (n < 0) return -1;
        int a = Tri[3 * t + e], b = Tri[3 * t + (e + 1) % 3], c = Tri[3 * t + (e + 2) % 3];
        int f = -1;
        for (int k = 0; k < 3; k++) if (Tri[3 * n + k] == b && Tri[3 * n + (k + 1) % 3] == a) { f = k; break; }
        if (f < 0) return -1;
        int d = Tri[3 * n + (f + 2) % 3];
        var ab = Pts[b] - Pts[a];
        double along = Vec2d.Dot(p - Pts[a], ab) / ab.LengthSquared;
        var foot = Pts[a] + ab * along;
        // (Each of the four has to be a triangle the right way round, whatever shape the two were.)
        if (Orient(Pts[a], foot, Pts[c]) <= _eps || Orient(foot, Pts[b], Pts[c]) <= _eps || Orient(Pts[b], foot, Pts[d]) <= _eps || Orient(foot, Pts[a], Pts[d]) <= _eps) return -1;
        int v = Pts.Count; Pts.Add(foot);
        int tBC = _nb[3 * t + (e + 1) % 3], tCA = _nb[3 * t + (e + 2) % 3];
        int nAD = _nb[3 * n + (f + 1) % 3], nDB = _nb[3 * n + (f + 2) % 3];
        int t1 = TriangleCount, n1 = t1 + 1;
        for (int k = 0; k < 6; k++) { Tri.Add(0); _nb.Add(-1); }
        // t := (a, v, c), t1 := (v, b, c) on the one side; n := (b, v, d), n1 := (v, a, d) on the other.
        Tri[3 * t] = a; Tri[3 * t + 1] = v; Tri[3 * t + 2] = c;
        _nb[3 * t] = n1; _nb[3 * t + 1] = t1; _nb[3 * t + 2] = tCA;
        Tri[3 * t1] = v; Tri[3 * t1 + 1] = b; Tri[3 * t1 + 2] = c;
        _nb[3 * t1] = n; _nb[3 * t1 + 1] = tBC; _nb[3 * t1 + 2] = t;
        Tri[3 * n] = b; Tri[3 * n + 1] = v; Tri[3 * n + 2] = d;
        _nb[3 * n] = t1; _nb[3 * n + 1] = n1; _nb[3 * n + 2] = nDB;
        Tri[3 * n1] = v; Tri[3 * n1 + 1] = a; Tri[3 * n1 + 2] = d;
        _nb[3 * n1] = t; _nb[3 * n1 + 1] = nAD; _nb[3 * n1 + 2] = n;
        Replace(tBC, t, t1);
        Replace(nAD, n, n1);
        _last = t;
        // Flip until Delaunay again, from the four outer edges.
        var stack = new Stack<(int, int)>();
        stack.Push((t, 2)); stack.Push((t1, 1)); stack.Push((n, 2)); stack.Push((n1, 1));
        int guard = 0;
        while (stack.Count > 0 && guard++ < 10000)
        {
            var (tt, edge) = stack.Pop();
            if (TryFlip(tt, edge))
            {
                int other = _nb[3 * tt + 2];
                stack.Push((tt, 0)); stack.Push((tt, 1)); stack.Push((other, 0)); stack.Push((other, 1));
            }
        }
        return v;
    }
}
