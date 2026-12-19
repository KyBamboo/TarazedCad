using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>
/// Mesh boolean by corefinement: the intersection curves of the two surfaces are computed triangle pair by triangle
/// pair, only the triangles they cross are re-triangulated (with the curves as constraint edges), and every connected
/// patch between curves is classified once as inside or outside the other solid.
/// </summary>
/// <remarks>
/// Intersection points are keyed canonically (edge of one mesh × triangle of the other, edge × edge for coplanar
/// overlaps), so the two triangles sharing an edge, and the two meshes, always use the same point: the pieces fit
/// together without T-junctions. Coplanar overlaps become "on" regions kept or dropped by orientation. Arithmetic is
/// floating point with a small snapping tolerance; when the result is not a closed manifold the caller falls back to
/// the BSP algorithm.
/// </remarks>
internal sealed class Corefine
{
    private static readonly bool Debug = Environment.GetEnvironmentVariable("TARAZEDCAD_COREFINE_DEBUG") == "1";
    private static T? Fail<T>(string why) where T : class { if (Debug) Console.Error.WriteLine("[corefine] " + why); return null; }
    private static bool FailB(string why) { if (Debug) Console.Error.WriteLine("[corefine] " + why); return false; }
    // Kinds of intersection point: edge of A × triangle of B, edge of B × triangle of A, edge × edge (coplanar case).
    private const int KindAE = 1, KindBE = 2, KindEE = 3;

    private readonly MeshSolid[] _m;
    private readonly int _nA;
    private readonly double _eps;
    // One shared point list: A's vertices (0 .. nA−1), then B's, then every intersection point as it is created.
    private readonly List<Vec3d> _pts = new();
    // (kind, edge key, other element key) → point id: the same edge/triangle (or edge/edge) pair always yields the same
    // point, whichever triangle pair asks for it first.
    private readonly Dictionary<(int, long, long), int> _keyed = new();
    // per mesh: triangle -> work, edge key -> points on that edge
    private readonly Dictionary<int, TriWork>[] _work = { new(), new() };
    private readonly Dictionary<long, HashSet<int>>[] _edgePts = { new(LongComparer.Instance), new(LongComparer.Instance) };
    // Per mesh and triangle: unit normal n and plane offset w (n · p = w on the triangle's plane).
    private readonly Vec3d[][] _n; private readonly double[][] _w;

    /// <summary>What one cut triangle must be re-triangulated with.</summary>
    private sealed class TriWork
    {
        /// <summary>Intersection-curve segments across the triangle (point id pairs): constraint edges.</summary>
        public readonly List<(int, int)> Segs = new();
        /// <summary>Every point the new triangulation must contain.</summary>
        public readonly HashSet<int> Points = new();
        public readonly List<int> Coplanar = new(); // partner triangles of the other mesh
    }

    private Corefine(MeshSolid a, MeshSolid b, double eps)
    {
        _m = new[] { a, b };
        _nA = a.P.Length;
        _eps = eps;
        _pts.AddRange(a.P); _pts.AddRange(b.P);
        _n = new Vec3d[2][]; _w = new double[2][];
        for (int m = 0; m < 2; m++)
        {
            var s = _m[m];
            _n[m] = new Vec3d[s.TriangleCount]; _w[m] = new double[s.TriangleCount];
            for (int t = 0; t < s.TriangleCount; t++)
            {
                var n = s.TriCross(t);
                double l = n.Length;
                n = l > 1e-300 ? n / l : Vec3d.Zero;
                _n[m][t] = n; _w[m][t] = Vec3d.Dot(n, s.P[s.T[3 * t]]);
            }
        }
    }

    /// <summary>Global point id of vertex v of mesh m.</summary>
    private int G(int m, int v) => m == 0 ? v : v + _nA;
    /// <summary>Global point id of corner k (0–2) of triangle t of mesh m.</summary>
    private int Corner(int m, int t, int k) => G(m, _m[m].T[3 * t + k]);
    /// <summary>Undirected edge key: smaller id in the high 32 bits, larger in the low 32 bits.</summary>
    private static long EKey(int u, int v) => u < v ? ((long)u << 32) | (uint)v : ((long)v << 32) | (uint)u;
    private TriWork Work(int m, int t) => _work[m].TryGetValue(t, out var w) ? w : _work[m][t] = new TriWork();

    private void OnEdge(int m, long edge, int p)
    {
        if (!_edgePts[m].TryGetValue(edge, out var set)) _edgePts[m][edge] = set = new HashSet<int>();
        set.Add(p);
    }

    private int Keyed(int kind, long e, long o, Func<Vec3d> make)
    {
        if (_keyed.TryGetValue((kind, e, o), out var id)) return id;
        id = _pts.Count; _pts.Add(make());
        _keyed[(kind, e, o)] = id;
        return id;
    }

    /// <summary>Point where edge (u, v) crosses the plane (n, w); computed from the sorted endpoints so it is canonical.</summary>
    private Vec3d EdgePlane(int u, int v, Vec3d n, double w)
    {
        if (u > v) (u, v) = (v, u);
        var a = _pts[u]; var b = _pts[v];
        double da = Vec3d.Dot(n, a) - w, db = Vec3d.Dot(n, b) - w;
        double t = da / (da - db);
        return a + (b - a) * t;
    }

    // ------------------------------------------------------------------ entry point

    /// <summary>
    /// Runs the corefinement boolean on the candidate triangles <paramref name="aInt"/> / <paramref name="bInt"/>:
    /// (1) find intersecting triangle pairs, (2) intersect each pair into a segment (or clip coplanar overlaps),
    /// (3) re-triangulate the cut triangles, classify patches and keep the right ones. Returns null when the result
    /// would not be a closed manifold, so the caller can fall back to the BSP boolean.
    /// </summary>
    public static MeshSolid? Run(MeshKernel k, BooleanOp op, MeshSolid a, MeshSolid b, IReadOnlyList<int> aInt, IReadOnlyList<int> bInt, double eps)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var c = new Corefine(a, b, eps);
        var pairs = c.FindPairs(aInt, bInt);
        if (pairs.Count == 0) return null;
        long tPairs = sw.ElapsedMilliseconds;
        foreach (var (ta, tb) in pairs) c.Intersect(ta, tb);
        long tInt = sw.ElapsedMilliseconds;
        var r = c.Assemble(k, op);
        if (Debug) Console.Error.WriteLine($"[corefine] {a.TriangleCount}+{b.TriangleCount} tris, {pairs.Count} pairs: pairs {tPairs} ms, intersect {tInt - tPairs} ms, assemble {sw.ElapsedMilliseconds - tInt} ms");
        return r;
    }

    /// <summary>
    /// All (a-triangle, b-triangle) pairs that pass <see cref="Crossing.TriTri"/>. Same broad phase as
    /// <see cref="Crossing.Find"/> (hashed grid over b's triangles, a "big" list for triangles spanning more than 64
    /// cells, box test with eps slack), but every pair is kept, not just a flag per triangle.
    /// </summary>
    private List<(int, int)> FindPairs(IReadOnlyList<int> aInt, IReadOnlyList<int> bInt)
    {
        var a = _m[0]; var b = _m[1];
        var bMin = new Dictionary<int, (Vec3d Min, Vec3d Max)>(bInt.Count);
        double sum = 0;
        foreach (var t in bInt)
        {
            var (p, q, r) = b.Tri(t);
            var mn = Vec3d.Min(p, Vec3d.Min(q, r)); var mx = Vec3d.Max(p, Vec3d.Max(q, r));
            bMin[t] = (mn, mx);
            var e = mx - mn; sum += Math.Max(e.X, Math.Max(e.Y, e.Z));
        }
        double cell = Math.Max(sum / Math.Max(1, bInt.Count) * 1.5, _eps * 100);
        double inv = 1.0 / cell;
        var grid = new Dictionary<long, List<int>>(LongComparer.Instance);
        static long CK(long x, long y, long z) => unchecked((x * 73856093L) ^ (y * 19349663L) ^ (z * 83492791L));
        var big = new List<int>();
        foreach (var t in bInt)
        {
            var (mn, mx) = bMin[t];
            long x0 = (long)Math.Floor((mn.X - _eps) * inv), x1 = (long)Math.Floor((mx.X + _eps) * inv);
            long y0 = (long)Math.Floor((mn.Y - _eps) * inv), y1 = (long)Math.Floor((mx.Y + _eps) * inv);
            long z0 = (long)Math.Floor((mn.Z - _eps) * inv), z1 = (long)Math.Floor((mx.Z + _eps) * inv);
            if ((x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 64) { big.Add(t); continue; }
            for (long x = x0; x <= x1; x++) for (long y = y0; y <= y1; y++) for (long z = z0; z <= z1; z++)
                    {
                        var key = CK(x, y, z);
                        if (!grid.TryGetValue(key, out var l)) grid[key] = l = new List<int>(2);
                        l.Add(t);
                    }
        }
        var pairs = new List<(int, int)>();
        var seen = new HashSet<int>();
        foreach (var ta in aInt)
        {
            var (p, q, r) = a.Tri(ta);
            var mn = Vec3d.Min(p, Vec3d.Min(q, r)); var mx = Vec3d.Max(p, Vec3d.Max(q, r));
            seen.Clear();
            void Test(int tb)
            {
                if (!seen.Add(tb)) return;
                var (bmn, bmx) = bMin[tb];
                if (mx.X < bmn.X - _eps || mn.X > bmx.X + _eps || mx.Y < bmn.Y - _eps || mn.Y > bmx.Y + _eps || mx.Z < bmn.Z - _eps || mn.Z > bmx.Z + _eps) return;
                var (q0, q1, q2) = b.Tri(tb);
                if (Crossing.TriTri(p, q, r, q0, q1, q2, _eps)) pairs.Add((ta, tb));
            }
            long x0 = (long)Math.Floor((mn.X - _eps) * inv), x1 = (long)Math.Floor((mx.X + _eps) * inv);
            long y0 = (long)Math.Floor((mn.Y - _eps) * inv), y1 = (long)Math.Floor((mx.Y + _eps) * inv);
            long z0 = (long)Math.Floor((mn.Z - _eps) * inv), z1 = (long)Math.Floor((mx.Z + _eps) * inv);
            if ((x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 64)
            {
                foreach (var tb in bInt) Test(tb);
                continue;
            }
            for (long x = x0; x <= x1; x++) for (long y = y0; y <= y1; y++) for (long z = z0; z <= z1; z++)
                        if (grid.TryGetValue(CK(x, y, z), out var l)) foreach (var tb in l) Test(tb);
            foreach (var tb in big) Test(tb);
        }
        return pairs;
    }

    // ------------------------------------------------------------------ pairwise intersection

    /// <summary>
    /// Intersection of triangle ta (mesh A) with triangle tb (mesh B), recorded as one constraint segment on both.
    /// </summary>
    /// <remarks>
    /// da = signed distances of A's corners from B's plane, db = of B's corners from A's plane, snapped
    /// to 0 within eps. Each triangle meets the other's plane in a segment of the line L where the two
    /// planes meet; its end points are corners lying on the plane, or edge crossings (made canonical
    /// through <see cref="Keyed"/>). Positions along L are measured as dir · p with dir = na × nb. The
    /// intersection of the two triangles is the overlap of their two intervals; its ends are the inner
    /// end of each interval, so they are always existing points and both triangles share them exactly.
    /// </remarks>
    private void Intersect(int ta, int tb)
    {
        var na = _n[0][ta]; var nb = _n[1][tb];
        if (na.IsZero() || nb.IsZero()) return;
        Span<int> ga = stackalloc int[3] { Corner(0, ta, 0), Corner(0, ta, 1), Corner(0, ta, 2) };
        Span<int> gb = stackalloc int[3] { Corner(1, tb, 0), Corner(1, tb, 1), Corner(1, tb, 2) };
        Span<double> da = stackalloc double[3]; Span<double> db = stackalloc double[3];
        for (int i = 0; i < 3; i++)
        {
            da[i] = Vec3d.Dot(nb, _pts[ga[i]]) - _w[1][tb]; if (Math.Abs(da[i]) < _eps) da[i] = 0;
            db[i] = Vec3d.Dot(na, _pts[gb[i]]) - _w[0][ta]; if (Math.Abs(db[i]) < _eps) db[i] = 0;
        }
        if (SameSide(da) || SameSide(db)) return;
        if (da[0] == 0 && da[1] == 0 && da[2] == 0) { Coplanar(ta, tb); return; }
        if (db[0] == 0 && db[1] == 0 && db[2] == 0) { Coplanar(ta, tb); return; }

        var dir = Vec3d.Cross(na, nb);
        // Candidate interval ends for each triangle: corners on the other plane (kind 0) and edges crossing it.
        var candA = new List<(double T, int Id, int Kind, long Edge)>(2);
        var candB = new List<(double T, int Id, int Kind, long Edge)>(2);
        for (int i = 0; i < 3; i++)
        {
            int j = (i + 1) % 3;
            if (da[i] == 0) candA.Add((Vec3d.Dot(dir, _pts[ga[i]]), ga[i], 0, 0));
            if (da[i] * da[j] < 0)
            {
                long e = EKey(ga[i], ga[j]);
                int u = ga[i], v = ga[j]; var nbb = nb; double wb = _w[1][tb];
                int id = Keyed(KindAE, e, tb, () => EdgePlane(u, v, nbb, wb));
                candA.Add((Vec3d.Dot(dir, _pts[id]), id, KindAE, e));
            }
            if (db[i] == 0) candB.Add((Vec3d.Dot(dir, _pts[gb[i]]), gb[i], 0, 0));
            if (db[i] * db[j] < 0)
            {
                long e = EKey(gb[i], gb[j]);
                int u = gb[i], v = gb[j]; var naa = na; double wa = _w[0][ta];
                int id = Keyed(KindBE, e, ta, () => EdgePlane(u, v, naa, wa));
                candB.Add((Vec3d.Dot(dir, _pts[id]), id, KindBE, e));
            }
        }
        if (candA.Count == 0 || candB.Count == 0) return;
        // Overlap [max(lo), min(hi)] of the two intervals.
        var aLo = candA.MinBy(c => c.T); var aHi = candA.MaxBy(c => c.T);
        var bLo = candB.MinBy(c => c.T); var bHi = candB.MaxBy(c => c.T);
        var lo = aLo.T >= bLo.T ? aLo : bLo;
        var hi = aHi.T <= bHi.T ? aHi : bHi;
        // dir is not unit length (|dir| = sine of the angle between the planes), so T differences are lengths × |dir|.
        double scale = dir.Length;
        if (hi.T - lo.T <= _eps * scale) return; // touching at a point or apart
        if (lo.Id == hi.Id) return;
        // The segment constrains both triangles; an end that is an edge crossing is also registered on that edge so
        // the neighbouring triangle across it includes the point in its boundary.
        Work(0, ta).Segs.Add((lo.Id, hi.Id));
        Work(1, tb).Segs.Add((lo.Id, hi.Id));
        foreach (var c in new[] { lo, hi })
        {
            Work(0, ta).Points.Add(c.Id); Work(1, tb).Points.Add(c.Id);
            if (c.Kind == KindAE) OnEdge(0, c.Edge, c.Id);
            else if (c.Kind == KindBE) OnEdge(1, c.Edge, c.Id);
        }
    }

    private static bool SameSide(Span<double> d) =>
        (d[0] > 0 && d[1] > 0 && d[2] > 0) || (d[0] < 0 && d[1] < 0 && d[2] < 0);

    /// <summary>Coplanar overlap: each triangle's edges clipped to the other become constraints.</summary>
    private void Coplanar(int ta, int tb)
    {
        Work(0, ta).Coplanar.Add(tb);
        Work(1, tb).Coplanar.Add(ta);
        ClipEdgesInto(1, tb, 0, ta);
        ClipEdgesInto(0, ta, 1, tb);
    }

    /// <summary>Clips the edges of triangle <paramref name="tSrc"/> (mesh <paramref name="mSrc"/>) to triangle <paramref name="tDst"/> and adds the pieces as constraints of tDst.</summary>
    private void ClipEdgesInto(int mSrc, int tSrc, int mDst, int tDst)
    {
        var n = _n[mDst][tDst];
        int[] gd = { Corner(mDst, tDst, 0), Corner(mDst, tDst, 1), Corner(mDst, tDst, 2) };
        int[] gs = { Corner(mSrc, tSrc, 0), Corner(mSrc, tSrc, 1), Corner(mSrc, tSrc, 2) };
        // Each source edge p0→p1 (parameter s ∈ [0, 1]) is clipped against the three inner half-planes of the
        // destination triangle (Cyrus–Beck clipping). f0, f1 are the signed distances of the ends from a destination
        // edge, positive inside. loEdge / hiEdge remember which destination edge produced each clipped end (−1 = the
        // source vertex itself survived).
        for (int i = 0; i < 3; i++)
        {
            int q0 = gs[i], q1 = gs[(i + 1) % 3];
            var p0 = _pts[q0]; var p1 = _pts[q1];
            double sLo = 0, sHi = 1; int loEdge = -1, hiEdge = -1;
            bool outside = false;
            for (int k = 0; k < 3; k++)
            {
                var a = _pts[gd[k]]; var b = _pts[gd[(k + 1) % 3]];
                var inward = Vec3d.Cross(n, b - a); // points into the triangle for a counter-clockwise triangle
                double len = (b - a).Length;
                double f0 = Vec3d.Dot(inward, p0 - a) / len, f1 = Vec3d.Dot(inward, p1 - a) / len;
                if (Math.Abs(f0) < _eps) f0 = 0;
                if (Math.Abs(f1) < _eps) f1 = 0;
                if (f0 < 0 && f1 < 0) { outside = true; break; }
                if (f0 >= 0 && f1 >= 0) continue;
                double s = f0 / (f0 - f1);
                if (f0 < 0) { if (s > sLo) { sLo = s; loEdge = k; } }
                else { if (s < sHi) { sHi = s; hiEdge = k; } }
            }
            if (outside || sHi - sLo <= 1e-12) continue;
            if ((sHi - sLo) * (p1 - p0).Length <= _eps) continue;
            long eSrc = EKey(q0, q1);
            // A clipped end is the crossing of the source edge with a destination edge: an edge × edge point keyed by
            // (A edge, B edge) so both triangles and both meshes get the same id, registered on both edges.
            int End(double s, int edgeIdx, int vertexId)
            {
                if (edgeIdx < 0) return vertexId;
                int a = gd[edgeIdx], b = gd[(edgeIdx + 1) % 3];
                long eDst = EKey(a, b);
                long eA = mDst == 0 ? eDst : eSrc, eB = mDst == 0 ? eSrc : eDst;
                int id = Keyed(KindEE, eA, eB, () => EdgeEdge(a, b, q0, q1));
                OnEdge(mDst, eDst, id); OnEdge(mSrc, eSrc, id);
                return id;
            }
            int lo = End(sLo, loEdge, q0), hi = End(sHi, hiEdge, q1);
            if (lo == hi) continue;
            var w = Work(mDst, tDst);
            w.Segs.Add((lo, hi)); w.Points.Add(lo); w.Points.Add(hi);
        }
    }

    /// <summary>Closest point between two (coplanar, crossing) segments; computed from sorted ids so it is canonical.</summary>
    private Vec3d EdgeEdge(int a, int b, int c, int d)
    {
        if (a > b) (a, b) = (b, a);
        if (c > d) (c, d) = (d, c);
        if (a > c || (a == c && b > d)) { (a, c) = (c, a); (b, d) = (d, b); }
        // Closest points of segments p + s·u and q + t·v (s, t clamped to [0, 1]) from the 2 × 2 normal equations;
        // the midpoint of the two closest points is returned. Parallel segments (den ≈ 0) use the first end points.
        var p = _pts[a]; var u = _pts[b] - p; var q = _pts[c]; var v = _pts[d] - q;
        var w0 = p - q;
        double A = Vec3d.Dot(u, u), B = Vec3d.Dot(u, v), C = Vec3d.Dot(v, v), D = Vec3d.Dot(u, w0), E = Vec3d.Dot(v, w0);
        double den = A * C - B * B;
        double s = den > 1e-300 ? Math.Clamp((B * E - C * D) / den, 0, 1) : 0;
        double t = den > 1e-300 ? Math.Clamp((A * E - B * D) / den, 0, 1) : 0;
        return ((p + u * s) + (q + v * t)) * 0.5;
    }

    // ------------------------------------------------------------------ assembly

    /// <summary>
    /// Builds the result from the recorded intersections: weld (4 eps), re-triangulate every cut triangle, mark
    /// sub-triangles lying on a coplanar face of the other mesh, classify patches inside/outside, keep the pieces the
    /// operation needs, then check the result is a closed manifold and merge same-surface faces (10 eps).
    /// </summary>
    private MeshSolid? Assemble(MeshKernel k, BooleanOp op)
    {
        // Weld every point (originals first, so intersection points snap onto existing vertices).
        var welder = new VertexWelder(_eps * 4, _pts.Count);
        var map = new int[_pts.Count];
        for (int i = 0; i < _pts.Count; i++) map[i] = welder.Add(_pts[i]);
        var P = welder.Points;

        // Points lying on a triangle's edge are registered on that edge, so the neighbour across it gets them too.
        for (int m = 0; m < 2; m++)
            foreach (var (t, w) in _work[m])
                for (int k2 = 0; k2 < 3; k2++)
                {
                    int u = Corner(m, t, k2), v = Corner(m, t, (k2 + 1) % 3);
                    var a = _pts[u]; var b = _pts[v];
                    foreach (var p in w.Points)
                    {
                        int pm = map[p];
                        if (pm == map[u] || pm == map[v]) continue;
                        if (DistToSegment(P[pm], a, b, out var s) <= _eps * 4 && s > 0 && s < 1) OnEdge(m, EKey(u, v), p);
                    }
                }

        // barriers: intersection-curve edges (welded ids) that patches must not flood across. subTris / subParent: the
        // output triangles of each mesh and the original triangle each came from (for its face id and normal).
        // Triangles with no intersection work and no extra points on their edges are copied as they are.
        var barriers = new HashSet<long>(LongComparer.Instance);
        var subTris = new List<int>[2] { new(), new() };
        var subParent = new List<int>[2] { new(), new() };
        for (int m = 0; m < 2; m++)
        {
            var s = _m[m];
            for (int t = 0; t < s.TriangleCount; t++)
            {
                _work[m].TryGetValue(t, out var w);
                bool edgePts = false;
                for (int k2 = 0; k2 < 3 && !edgePts; k2++)
                    edgePts = _edgePts[m].ContainsKey(EKey(Corner(m, t, k2), Corner(m, t, (k2 + 1) % 3)));
                if (w == null && !edgePts)
                {
                    int c0 = map[Corner(m, t, 0)], c1 = map[Corner(m, t, 1)], c2 = map[Corner(m, t, 2)];
                    if (c0 == c1 || c1 == c2 || c0 == c2) continue;
                    subTris[m].Add(c0); subTris[m].Add(c1); subTris[m].Add(c2); subParent[m].Add(t);
                    continue;
                }
                if (!Retriangulate(m, t, w, map, P, subTris[m], subParent[m], barriers)) return Fail<MeshSolid>($"retriangulation of mesh {m} triangle {t} failed");
            }
        }

        if (Debug)
        {
            var degree = new Dictionary<int, int>();
            foreach (var e in barriers) { int u = (int)(e >> 32), v = (int)(e & 0xffffffff); degree[u] = degree.GetValueOrDefault(u) + 1; degree[v] = degree.GetValueOrDefault(v) + 1; }
            foreach (var kv in degree.Where(kv => kv.Value % 2 == 1).Take(8)) Console.Error.WriteLine($"[corefine] curve end at {P[kv.Key]} (degree {kv.Value})");
        }

        // "On" sub-triangles: inside a coplanar partner triangle of the other mesh.
        var on = new int[2][]; // 0 = not on, 1 = on with the same orientation, -1 = on, opposite
        for (int m = 0; m < 2; m++)
        {
            int nt = subParent[m].Count;
            on[m] = new int[nt];
            for (int i = 0; i < nt; i++)
            {
                if (!_work[m].TryGetValue(subParent[m][i], out var w) || w.Coplanar.Count == 0) continue;
                var c = (P[subTris[m][3 * i]] + P[subTris[m][3 * i + 1]] + P[subTris[m][3 * i + 2]]) / 3.0;
                foreach (var o in w.Coplanar)
                {
                    int om = 1 - m;
                    if (!InTriangle(c, _pts[Corner(om, o, 0)], _pts[Corner(om, o, 1)], _pts[Corner(om, o, 2)], _n[om][o], _eps)) continue;
                    on[m][i] = Vec3d.Dot(_n[m][subParent[m][i]], _n[om][o]) > 0 ? 1 : -1;
                    break;
                }
            }
        }

        if (Debug) Console.Error.WriteLine($"[corefine] retriangulated: {subParent[0].Count}+{subParent[1].Count} tris at {Clock.ElapsedMilliseconds} ms");
        // Inside flags per patch (patches end at intersection curves and at "on" regions).
        var inside = new bool[2][];
        for (int m = 0; m < 2; m++)
        {
            var flags = ClassifyPatches(subTris[m], on[m], barriers, P, _m[1 - m]);
            if (flags == null) return null;
            inside[m] = flags;
        }

        // Selection rules (o = "on" flag: 1 coplanar with a same-facing face of the other mesh, −1 opposite-facing):
        //   union:     A outside B, plus A's copy of same-facing shared faces;  B outside A.
        //   subtract:  A outside B, plus A's faces touching B face to face (opposite-facing); B inside A, reversed.
        //   intersect: A inside B, plus A's copy of same-facing shared faces;   B inside A.
        // Coplanar regions are always taken from A only, so they never appear twice.
        var tris = new List<int>(); var tf = new List<int>();
        int na = _m[0].FaceCount;
        for (int m = 0; m < 2; m++)
        {
            var st = subTris[m];
            for (int i = 0; i < subParent[m].Count; i++)
            {
                bool keep; bool flip = false;
                int o = on[m][i];
                if (op == BooleanOp.Union)
                    keep = m == 0 ? (o == 1 || (o == 0 && !inside[m][i])) : (o == 0 && !inside[m][i]);
                else if (op == BooleanOp.Subtract)
                {
                    keep = m == 0 ? (o == -1 || (o == 0 && !inside[m][i])) : (o == 0 && inside[m][i]);
                    flip = m == 1;
                }
                else
                    keep = m == 0 ? (o == 1 || (o == 0 && inside[m][i])) : (o == 0 && inside[m][i]);
                if (!keep) continue;
                int a = st[3 * i], b = st[3 * i + 1], c = st[3 * i + 2];
                if (flip) (b, c) = (c, b);
                tris.Add(a); tris.Add(b); tris.Add(c);
                tf.Add(_m[m].TF[subParent[m][i]] + (m == 0 ? 0 : na));
            }
        }
        if (tris.Count == 0) return null;
        if (Debug)
        {
            var cnt = new Dictionary<long, List<int>>();
            for (int i = 0; i < tris.Count / 3; i++)
                for (int k2 = 0; k2 < 3; k2++)
                {
                    var key = EKey(tris[3 * i + k2], tris[3 * i + (k2 + 1) % 3]);
                    if (!cnt.TryGetValue(key, out var l)) cnt[key] = l = new List<int>();
                    l.Add(i);
                }
            foreach (var kv in cnt.Where(kv => kv.Value.Count > 2).Take(4))
            {
                int u = (int)(kv.Key >> 32), v = (int)(kv.Key & 0xffffffff);
                Console.Error.WriteLine($"[corefine] non-manifold edge {P[u]} - {P[v]}: tris " + string.Join(" ", kv.Value.Select(i => $"face{tf[i]}({tris[3 * i]},{tris[3 * i + 1]},{tris[3 * i + 2]})")));
            }
        }
        var faces = new FaceInfo[na + _m[1].FaceCount];
        Array.Copy(_m[0].Faces, faces, na);
        for (int i = 0; i < _m[1].FaceCount; i++) faces[na + i] = op == BooleanOp.Subtract ? _m[1].Faces[i].Flipped() : _m[1].Faces[i];
        if (Debug) Console.Error.WriteLine($"[corefine] classified at {Clock.ElapsedMilliseconds} ms");
        var solid = MeshBuilder.Finish(k, P.ToArray(), tris.ToArray(), tf.ToArray(), faces, true);
        if (Debug) Console.Error.WriteLine($"[corefine] finished at {Clock.ElapsedMilliseconds} ms");
        if (!solid.Topology.IsClosedManifold) return Fail<MeshSolid>($"result not closed: {solid.Topology.OpenEdges} open, {solid.Topology.NonManifoldEdges} non-manifold");
        if (Debug) Console.Error.WriteLine($"[corefine] topology at {Clock.ElapsedMilliseconds} ms");
        var merged = FaceMerge.Run(k, solid, _eps * 10);
        if (Debug) Console.Error.WriteLine($"[corefine] merged at {Clock.ElapsedMilliseconds} ms");
        return merged;
    }

    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

    private static double DistToSegment(Vec3d p, Vec3d a, Vec3d b, out double s)
    {
        var d = b - a; double l2 = d.LengthSquared;
        s = l2 > 1e-300 ? Vec3d.Dot(p - a, d) / l2 : 0;
        var q = a + d * Math.Clamp(s, 0, 1);
        return Vec3d.Distance(p, q);
    }

    /// <summary>
    /// p (in the triangle's plane) lies inside triangle abc with normal n, or on or within <paramref name="eps"/> of its
    /// boundary: the signed distance from each edge line (positive on its left, inside) is at least −eps.
    /// </summary>
    /// <remarks>
    /// Used to mark sub-triangles lying on a coplanar partner triangle, tested at their centroid. They were cut along
    /// every partner edge, so each lies wholly inside or outside a partner and its centroid is a third of its height or
    /// more from every partner edge; only slivers come within eps. Those are judged the way the cut made them:
    /// <see cref="ClipEdgesInto"/> counts an end within eps of an edge as on it, so on the edge counts as inside here
    /// too. (Requiring more than eps inside, as before, also rejected a sliver lying inside a partner along an edge it
    /// shares with the next partner triangle, a point inside the face itself.)
    /// </remarks>
    internal static bool InTriangle(Vec3d p, Vec3d a, Vec3d b, Vec3d c, Vec3d n, double eps)
    {
        return Vec3d.Dot(Vec3d.Cross(b - a, p - a), n) / Math.Max((b - a).Length, 1e-300) >= -eps
               && Vec3d.Dot(Vec3d.Cross(c - b, p - b), n) / Math.Max((c - b).Length, 1e-300) >= -eps
               && Vec3d.Dot(Vec3d.Cross(a - c, p - c), n) / Math.Max((a - c).Length, 1e-300) >= -eps;
    }

    /// <summary>
    /// Inside flags per patch (connected sub-triangles not separated by an intersection curve or an "on" region).
    /// Each patch is tested at three far-apart triangles: disagreement means a curve has a gap and the patch leaked
    /// across it, so the result is rejected (null) rather than built wrong.
    /// </summary>
    private bool[]? ClassifyPatches(List<int> st, int[] on, HashSet<long> barriers, List<Vec3d> P, MeshSolid other)
    {
        int nt = on.Length;
        // Directed half-edge (u → v) → sub-triangle. The neighbour across edge u → v is the triangle owning v → u.
        var he = new Dictionary<long, int>(nt * 3, LongComparer.Instance);
        for (int i = 0; i < nt; i++)
            for (int k = 0; k < 3; k++)
                he[((long)st[3 * i + k] << 32) | (uint)st[3 * i + (k + 1) % 3]] = i;
        var inside = new bool[nt];
        var seen = new bool[nt];
        var stack = new Stack<int>();
        var patch = new List<int>();
        Vec3d Centroid(int t) => (P[st[3 * t]] + P[st[3 * t + 1]] + P[st[3 * t + 2]]) / 3.0;
        // Flood fill from each unvisited, not-"on" triangle, stopping at barrier edges and at "on" triangles. The
        // largest triangle of the patch is the main probe (its centroid is far from the patch boundary).
        for (int seed = 0; seed < nt; seed++)
        {
            if (seen[seed] || on[seed] != 0) continue;
            patch.Clear();
            stack.Push(seed); seen[seed] = true;
            int rep = seed; double best = -1;
            bool touchesCurve = false;
            while (stack.Count > 0)
            {
                int t = stack.Pop();
                patch.Add(t);
                var a = P[st[3 * t]]; var b = P[st[3 * t + 1]]; var c = P[st[3 * t + 2]];
                double area = Vec3d.Cross(b - a, c - a).LengthSquared;
                if (area > best) { best = area; rep = t; }
                for (int k = 0; k < 3; k++)
                {
                    int u = st[3 * t + k], v = st[3 * t + (k + 1) % 3];
                    if (barriers.Contains(EKey(u, v))) { touchesCurve = true; continue; }
                    if (!he.TryGetValue(((long)v << 32) | (uint)u, out var nb)) continue;
                    if (on[nb] != 0) { touchesCurve = true; continue; }
                    if (seen[nb]) continue;
                    seen[nb] = true; stack.Push(nb);
                }
            }
            var c0 = Centroid(rep);
            bool ins = Inside.Contains(other, c0);
            if (touchesCurve && patch.Count > 2)
            {
                // two more probes, far from the first and from each other (the larger of two candidates each)
                int far1 = patch.MaxBy(t => Vec3d.DistanceSquared(Centroid(t), c0));
                var c1 = Centroid(far1);
                int far2 = patch.MaxBy(t => Math.Min(Vec3d.DistanceSquared(Centroid(t), c0), Vec3d.DistanceSquared(Centroid(t), c1)));
                foreach (var probe in new[] { far1, far2 })
                {
                    var a = P[st[3 * probe]]; var b = P[st[3 * probe + 1]]; var c = P[st[3 * probe + 2]];
                    if (Vec3d.Cross(b - a, c - a).Length < 1e-9 * Math.Max(1e-300, Math.Sqrt(best))) continue; // sliver: unreliable probe
                    if (Inside.Contains(other, Centroid(probe)) != ins)
                        return Fail<bool[]>($"patch of {patch.Count} triangles is inside and outside at once (an intersection curve has a gap): {c0} is {(ins ? "in" : "out")}, {Centroid(probe)} is not");
                }
            }
            if (ins) foreach (var t in patch) inside[t] = true;
            if (Debug && Environment.GetEnvironmentVariable("TARAZEDCAD_COREFINE_PATCHES") == "1")
            {
                var bb = Box3d.Empty; foreach (var t in patch) for (int k = 0; k < 3; k++) bb.Add(P[st[3 * t + k]]);
                Console.Error.WriteLine($"[corefine] patch {patch.Count} tris inside={ins} rep={c0} box={bb.Min}..{bb.Max}");
            }
        }
        return inside;
    }

    // ------------------------------------------------------------------ per-triangle re-triangulation

    /// <summary>
    /// Re-triangulates one triangle with its edge points, interior points and constraint segments: the planar
    /// arrangement of boundary and constraints is traced into faces, each face is ear-clipped. Constraint pieces are
    /// recorded as patch barriers. Returns false on an inconsistent arrangement (dangling constraint, failed triangulation).
    /// </summary>
    private bool Retriangulate(int m, int t, TriWork? w, int[] map, List<Vec3d> P, List<int> outTris, List<int> outParent, HashSet<long> barriers)
    {
        var n = _n[m][t];
        if (n.IsZero()) return true; // degenerate input triangle: drop
        int c0 = Corner(m, t, 0), c1 = Corner(m, t, 1), c2 = Corner(m, t, 2);
        // 2D frame in the triangle's plane: origin at corner 0, x along edge 0→1, y = n × x. The triangle is
        // counter-clockwise in this frame, so traced faces with positive area are the bounded ones.
        var o = P[map[c0]];
        var ux = (P[map[c1]] - o).Normalized();
        var vy = Vec3d.Cross(n, ux);
        Vec2d To2(int id) { var d = P[id] - o; return new Vec2d(Vec3d.Dot(d, ux), Vec3d.Dot(d, vy)); }
        double tol2d = _eps * 4;

        // Boundary chain.
        // The three corners with, between them, the points registered on each edge, sorted by position along it.
        var verts = new List<int>();
        var vset = new HashSet<int>();
        void AddV(int id) { if (vset.Add(id)) verts.Add(id); }
        var boundary = new List<int>();
        int[] cs = { c0, c1, c2 };
        for (int k = 0; k < 3; k++)
        {
            int u = cs[k], v = cs[(k + 1) % 3];
            int mu = map[u], mv = map[v];
            boundary.Add(mu);
            if (_edgePts[m].TryGetValue(EKey(u, v), out var ep))
            {
                var a = P[mu]; var d = P[mv] - a; double l2 = d.LengthSquared;
                foreach (var pid in ep.Select(p => map[p]).Distinct().Where(p => p != mu && p != mv)
                                      .OrderBy(p => Vec3d.Dot(P[p] - a, d) / l2))
                    boundary.Add(pid);
            }
        }
        // collapse consecutive duplicates
        var bnd = new List<int>();
        foreach (var id in boundary) if (bnd.Count == 0 || bnd[^1] != id) bnd.Add(id);
        while (bnd.Count > 1 && bnd[0] == bnd[^1]) bnd.RemoveAt(bnd.Count - 1);
        if (bnd.Count < 3) return true; // collapsed by welding
        foreach (var id in bnd) AddV(id);
        if (w != null) foreach (var p in w.Points) AddV(map[p]);
        var pos = verts.ToDictionary(id => id, To2);

        // Edges: boundary + constraint pieces (split at points lying on them).
        var edges = new HashSet<long>(LongComparer.Instance);
        var constraint = new HashSet<long>(LongComparer.Instance);
        for (int i = 0; i < bnd.Count; i++) edges.Add(EKey(bnd[i], bnd[(i + 1) % bnd.Count]));
        if (w != null)
        {
            foreach (var (s0, s1) in w.Segs)
            {
                int a = map[s0], b = map[s1];
                if (a == b) continue;
                var pa = pos[a]; var pb = pos[b]; var d = pb - pa; double l2 = d.LengthSquared;
                if (l2 < 1e-300) continue;
                var on = verts.Where(id => id != a && id != b)
                              .Select(id => (id, s: Vec2d.Dot(pos[id] - pa, d) / l2))
                              .Where(x => x.s > 1e-12 && x.s < 1 - 1e-12 && Vec2d.Distance(pa + d * x.s, pos[x.id]) <= tol2d)
                              .OrderBy(x => x.s).Select(x => x.id).ToList();
                int prev = a;
                foreach (var id in on.Append(b))
                {
                    var key = EKey(prev, id);
                    edges.Add(key); constraint.Add(key);
                    prev = id;
                }
            }
        }
        foreach (var key in constraint) barriers.Add(key);

        // Adjacency sorted by angle.
        // Boundary and constraint edges together form a planar graph (an "arrangement"); its faces are the pieces the
        // triangle is cut into. Neighbours of each vertex are sorted counter-clockwise by direction.
        var adj = new Dictionary<int, List<int>>();
        foreach (var e in edges)
        {
            int a = (int)(e >> 32), b = (int)(e & 0xffffffff);
            if (!adj.TryGetValue(a, out var la)) adj[a] = la = new List<int>();
            if (!adj.TryGetValue(b, out var lb)) adj[b] = lb = new List<int>();
            la.Add(b); lb.Add(a);
        }
        // Prune dangling ends (a constraint ending inside the triangle means the curves are inconsistent).
        var deg = adj.ToDictionary(kv => kv.Key, kv => kv.Value.Count);
        var dangling = new Queue<int>(deg.Where(kv => kv.Value == 1).Select(kv => kv.Key));
        while (dangling.Count > 0)
        {
            int v = dangling.Dequeue();
            if (deg[v] != 1) continue;
            foreach (var nb in adj[v])
            {
                var key = EKey(v, nb);
                if (!edges.Remove(key)) continue;
                // A constraint ending inside the triangle (a curve touching the surface at a point) bounds no face.
                if (Debug && constraint.Contains(key)) Console.Error.WriteLine($"[corefine] dangling constraint at {P[v]} (mesh {m} tri {t}) pruned");
                deg[v]--; deg[nb]--;
                if (deg[nb] == 1) dangling.Enqueue(nb);
            }
        }
        foreach (var kv in adj)
        {
            var p = pos[kv.Key];
            kv.Value.RemoveAll(nb => !edges.Contains(EKey(kv.Key, nb)));
            kv.Value.Sort((x, y) => Math.Atan2(pos[x].Y - p.Y, pos[x].X - p.X).CompareTo(Math.Atan2(pos[y].Y - p.Y, pos[y].X - p.X)));
        }

        // Trace faces (counter-clockwise, face on the left of each half-edge).
        // Every edge is used once in each direction. Arriving at v from u, the next edge is the one just clockwise of
        // the way back (v → u): the tightest left turn, which walks around the smallest face on the left.
        var used = new HashSet<long>(LongComparer.Instance);
        var cycles = new List<List<int>>();
        foreach (var e in edges)
        {
            int a = (int)(e >> 32), b = (int)(e & 0xffffffff);
            foreach (var (u0, v0) in new[] { (a, b), (b, a) })
            {
                long hk = ((long)u0 << 32) | (uint)v0;
                if (used.Contains(hk)) continue;
                var cyc = new List<int>();
                int u = u0, v = v0;
                for (int guard = 0; guard < 4 * edges.Count + 8; guard++)
                {
                    long h = ((long)u << 32) | (uint)v;
                    if (!used.Add(h)) break;
                    cyc.Add(u);
                    // at v: the edge just clockwise of (v -> u)
                    var lst = adj[v];
                    int idx = lst.IndexOf(u);
                    int next = lst[(idx - 1 + lst.Count) % lst.Count];
                    u = v; v = next;
                }
                if (cyc.Count >= 3) cycles.Add(cyc);
            }
        }
        double Area(List<int> c)
        {
            double s = 0;
            for (int i = 0; i < c.Count; i++) { var p = pos[c[i]]; var q = pos[c[(i + 1) % c.Count]]; s += p.X * q.Y - p.Y * q.X; }
            return s * 0.5;
        }
        // Positive (counter-clockwise) cycles are faces. Negative cycles are the outside of a connected piece of the
        // graph: the most negative one is the triangle's own outline seen from outside (discarded), any other is the
        // outline of a separate piece floating inside a face, i.e. a hole of that face.
        var faces = new List<List<int>>(); var holes = new List<List<int>>();
        List<int>? outer = null; double outerArea = 0;
        foreach (var c in cycles)
        {
            double a = Area(c);
            if (a > 0) faces.Add(c);
            else if (a < outerArea) { if (outer != null) holes.Add(outer); outer = c; outerArea = a; }
            else holes.Add(c);
        }
        var faceHoles = faces.Select(_ => new List<List<int>>()).ToList();
        foreach (var h in holes)
        {
            if (Math.Abs(Area(h)) < 1e-30) continue;
            // A hole cycle is traced with the surrounding face on its left: probe just left of its first edge.
            var p0 = pos[h[0]]; var p1 = pos[h[1]]; var dd = p1 - p0; double dl = dd.Length;
            if (dl < 1e-300) continue;
            var probe = (p0 + p1) * 0.5 + new Vec2d(-dd.Y, dd.X) / dl * (1e-4 * dl);
            int owner = -1; double ownerArea = double.MaxValue;
            for (int f = 0; f < faces.Count; f++)
            {
                double fa = Area(faces[f]);
                if (fa < ownerArea && PointInPolygon(probe, faces[f], pos)) { owner = f; ownerArea = fa; }
            }
            if (owner < 0) return FailB($"hole without owner (mesh {m} tri {t})");
            faceHoles[owner].Add(h);
        }
        // Each face (outer loop plus its holes) is ear-clipped; a convex fan is the fallback for faces without holes.
        int before = outTris.Count;
        for (int f = 0; f < faces.Count; f++)
        {
            var loops = new List<IReadOnlyList<PolyVertex>> { faces[f].Select(id => new PolyVertex(pos[id], id)).ToList() };
            foreach (var h in faceHoles[f]) loops.Add(h.Select(id => new PolyVertex(pos[id], id)).ToList());
            var tl = new List<int>();
            if (faces[f].Count == 3 && faceHoles[f].Count == 0) { tl.AddRange(faces[f]); }
            else if (!Triangulator.TryTriangulate(loops, tl) && !(faceHoles[f].Count == 0 && FanConvex(faces[f], pos, tl)))
            {
                if (Debug) Console.Error.WriteLine("[corefine] face: " + string.Join(" ", faces[f].Select(id => $"{id}:({pos[id].X:G9},{pos[id].Y:G9})")) + $" holes={faceHoles[f].Count} bnd=" + string.Join(" ", bnd.Select(id => $"{id}:({pos[id].X:G6},{pos[id].Y:G6})")) + " segs=" + string.Join(" ", w?.Segs.Select(sg => $"{map[sg.Item1]}-{map[sg.Item2]}") ?? Array.Empty<string>()));
                return FailB($"triangulation failed (mesh {m} tri {t}, face of {faces[f].Count})");
            }
            for (int i = 0; i + 2 < tl.Count; i += 3)
            {
                outTris.Add(tl[i]); outTris.Add(tl[i + 1]); outTris.Add(tl[i + 2]);
                outParent.Add(t);
            }
        }
        // The pieces must cover the triangle.
        // Sum of the signed piece areas against the triangle's area, to 1e-6 relative: a gap or overlap here would
        // leave a crack or a double layer in the result.
        double covered = 0;
        for (int i = before; i < outTris.Count; i += 3)
        {
            var a = pos[outTris[i]]; var b = pos[outTris[i + 1]]; var c = pos[outTris[i + 2]];
            covered += ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) * 0.5;
        }
        double full = Area(bnd);
        if (Math.Abs(covered - full) <= 1e-6 * Math.Max(full, 1e-300) + 1e-12) return true;
        return FailB($"coverage {covered} of {full} (mesh {m} tri {t}, {faces.Count} faces, {holes.Count} holes, {constraint.Count} constraints)");
    }

    /// <summary>
    /// Fan triangulation for polygons that defeat ear clipping (collinear vertices on every candidate ear, slivers):
    /// fans from a vertex whose fan has only positive triangles that add up to the polygon's area.
    /// </summary>
    private static bool FanConvex(List<int> poly, Dictionary<int, Vec2d> pos, List<int> tris)
    {
        int n = poly.Count;
        double Cross(Vec2d a, Vec2d b, Vec2d c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        double area2 = 0; // relative to the first vertex: small faces far from the origin lose no precision
        var o = pos[poly[0]];
        for (int i = 1; i + 1 < n; i++) area2 += Cross(o, pos[poly[i]], pos[poly[i + 1]]);
        if (!(area2 > 0)) return false;
        double scale2 = 0;
        for (int i = 0; i < n; i++) scale2 = Math.Max(scale2, (pos[poly[i]] - pos[poly[(i + 1) % n]]).LengthSquared);
        // First pass: a fan of strictly positive triangles. Second pass (pinched slivers, e.g. a vertex lying on the
        // opposite edge of an already degenerate triangle): allow micro-triangles of either sign, still adding up.
        foreach (var strict in new[] { true, false })
        {
            double minArea = strict ? 1e-14 * area2 : -1e-9 * scale2;
            double sumTol = strict ? 1e-9 * area2 : 1e-9 * scale2;
            for (int v = 0; v < n; v++)
            {
                bool ok = true; double sum = 0;
                for (int k = 1; k + 1 < n && ok; k++)
                {
                    double c = Cross(pos[poly[v]], pos[poly[(v + k) % n]], pos[poly[(v + k + 1) % n]]);
                    ok = c > minArea;
                    sum += c;
                }
                if (!ok || Math.Abs(sum - area2) > sumTol) continue;
                for (int k = 1; k + 1 < n; k++) { tris.Add(poly[v]); tris.Add(poly[(v + k) % n]); tris.Add(poly[(v + k + 1) % n]); }
                return true;
            }
        }
        return false;
    }

    /// <summary>Even–odd rule: count crossings of a ray from p towards +x with the polygon's edges.</summary>
    private static bool PointInPolygon(Vec2d p, List<int> poly, Dictionary<int, Vec2d> pos)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = pos[poly[i]]; var b = pos[poly[j]];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }
}
