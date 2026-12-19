using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>
/// The mesh kernel's shape: an immutable, indexed triangle mesh whose vertices are shared between
/// faces (welded topology), a face id per triangle and surface metadata per face. Each connected
/// component is a closed, consistently oriented 2-manifold shell. Lumps of a compound are never welded
/// to each other, so touching solids stay separate shells.
/// </summary>
internal sealed class MeshSolid : Shape
{
    private readonly MeshKernel _kernel;
    /// <summary>Vertex positions (shared between faces).</summary>
    internal readonly Vec3d[] P;
    /// <summary>Triangle vertex indices, three per triangle, counter-clockwise seen from outside.</summary>
    internal readonly int[] T;
    /// <summary>Topological face index of each triangle.</summary>
    internal readonly int[] TF;
    internal readonly FaceInfo[] Faces;

    private MeshTopology? _topology;
    private ShapeMesh? _mesh;
    private string? _key;
    private Box3d? _bounds;

    internal MeshSolid(MeshKernel kernel, Vec3d[] positions, int[] triangles, int[] triangleFace, FaceInfo[] faces)
    {
        _kernel = kernel;
        P = positions; T = triangles; TF = triangleFace; Faces = faces;
    }

    public override IGeometryKernel Kernel => _kernel;
    internal MeshKernel Owner => _kernel;
    internal int TriangleCount => T.Length / 3;
    internal int FaceCount => Faces.Length;
    internal bool IsEmpty => T.Length == 0;
    internal MeshTopology Topology => _topology ??= new MeshTopology(this);

    public override string CacheKey => _key ??= ComputeKey();

    internal Box3d Bounds
    {
        get
        {
            if (_bounds is { } b) return b;
            var box = Box3d.Empty;
            foreach (var t in T) box.Add(P[t]);
            _bounds = box;
            return box;
        }
    }

    internal (Vec3d A, Vec3d B, Vec3d C) Tri(int t) => (P[T[3 * t]], P[T[3 * t + 1]], P[T[3 * t + 2]]);

    /// <summary>Non-normalised triangle normal (length = 2 × area).</summary>
    internal Vec3d TriCross(int t)
    {
        var (a, b, c) = Tri(t);
        return Vec3d.Cross(b - a, c - a);
    }

    /// <summary>
    /// Enclosed volume by the divergence theorem: each triangle with the origin forms
    /// a tetrahedron of signed volume a · (b × c) / 6. Positive for outward-facing
    /// (counter-clockwise from outside) closed shells, negative for cavities.
    /// </summary>
    internal double SignedVolume()
    {
        double v = 0;
        for (int t = 0; t < TriangleCount; t++)
        {
            var (a, b, c) = Tri(t);
            v += Vec3d.Dot(a, Vec3d.Cross(b, c));
        }
        return v / 6.0;
    }

    /// <summary>Display mesh: per-face duplicated vertices with smooth normals inside curved faces.</summary>
    internal ShapeMesh DisplayMesh => _mesh ??= MeshTessellator.Build(this);

    // Content hash for caches: FNV-1a style mixing (offset basis and prime of 64-bit FNV, plus an extra shift) over
    // the exact bits of every position, index and face record, so identical meshes get identical keys.
    private string ComputeKey()
    {
        ulong h = 1469598103934665603UL;
        void Mix(ulong v) { h ^= v; h *= 1099511628211UL; h ^= h >> 29; }
        Mix((ulong)P.Length); Mix((ulong)T.Length); Mix((ulong)Faces.Length);
        foreach (var p in P) { Mix((ulong)BitConverter.DoubleToInt64Bits(p.X)); Mix((ulong)BitConverter.DoubleToInt64Bits(p.Y)); Mix((ulong)BitConverter.DoubleToInt64Bits(p.Z)); }
        foreach (var i in T) Mix((ulong)i);
        foreach (var f in TF) Mix((ulong)f);
        foreach (var f in Faces)
        {
            Mix((ulong)f.Kind);
            Mix((ulong)BitConverter.DoubleToInt64Bits(f.Radius));
            Mix((ulong)BitConverter.DoubleToInt64Bits(f.Origin.X + 3 * f.Origin.Y + 7 * f.Origin.Z));
        }
        return "mesh:" + h.ToString("x16");
    }
}

/// <summary>Edge between two faces: display polyline plus the mesh vertex chain it was built from.</summary>
internal sealed class FeatureEdge
{
    public required MeshEdge Edge { get; init; }
    /// <summary>Mesh vertex indices along the edge (first = last for closed edges).</summary>
    public required int[] Vertices { get; init; }
}

/// <summary>Adjacency, connectivity and feature edges of a <see cref="MeshSolid"/> (computed lazily, cached).</summary>
internal sealed class MeshTopology
{
    /// <summary>For half-edge 3t+k (from T[3t+k] to T[3t+(k+1)%3]): the neighbouring triangle, or -1 if open / non-manifold.</summary>
    public readonly int[] Neighbor;
    public readonly int OpenEdges;
    public readonly int NonManifoldEdges;
    public readonly int MisorientedEdges;
    /// <summary>Connected component (lump/shell) of each triangle.</summary>
    public readonly int[] Component;
    public readonly int ComponentCount;
    public readonly List<FeatureEdge> Edges;

    public MeshTopology(MeshSolid s)
    {
        int nt = s.TriangleCount;
        var T = s.T;
        Neighbor = new int[3 * nt];
        // Half-edge h = 3t + k runs from corner k to corner k+1 of triangle t. In a closed, consistently oriented
        // manifold every directed edge (u, v) occurs once and its reverse (v, u) once, in the neighbouring triangle.
        // A directed edge seen twice means two neighbours wound the same way (misoriented); an undirected edge used by
        // one triangle is open, by more than two non-manifold.
        var directed = new Dictionary<long, int>(3 * nt, LongComparer.Instance);
        var undirected = new Dictionary<long, int>(3 * nt, LongComparer.Instance);
        static long Key(int a, int b) => ((long)a << 32) | (uint)b;
        for (int h = 0; h < 3 * nt; h++)
        {
            int u = T[h], v = T[h - h % 3 + (h % 3 + 1) % 3];
            if (!directed.TryAdd(Key(u, v), h)) MisorientedEdges++;
            var uk = Key(Math.Min(u, v), Math.Max(u, v));
            undirected[uk] = undirected.TryGetValue(uk, out var c) ? c + 1 : 1;
        }
        for (int h = 0; h < 3 * nt; h++)
        {
            int u = T[h], v = T[h - h % 3 + (h % 3 + 1) % 3];
            var count = undirected[Key(Math.Min(u, v), Math.Max(u, v))];
            if (count > 2) { Neighbor[h] = -1; continue; }
            if (directed.TryGetValue(Key(v, u), out var o)) Neighbor[h] = o / 3;
            else Neighbor[h] = -1;
        }
        foreach (var kv in undirected)
        {
            if (kv.Value == 1) OpenEdges++;
            else if (kv.Value > 2) NonManifoldEdges++;
        }
        // Connected components through shared vertices.
        var uf = new UnionFind(s.P.Length);
        for (int t = 0; t < nt; t++) { uf.Union(T[3 * t], T[3 * t + 1]); uf.Union(T[3 * t], T[3 * t + 2]); }
        Component = new int[nt];
        var map = new Dictionary<int, int>();
        for (int t = 0; t < nt; t++)
        {
            var r = uf.Find(T[3 * t]);
            if (!map.TryGetValue(r, out var c)) { c = map.Count; map[r] = c; }
            Component[t] = c;
        }
        ComponentCount = map.Count;
        Edges = BuildFeatureEdges(s);
    }

    public bool IsClosedManifold => OpenEdges == 0 && NonManifoldEdges == 0 && MisorientedEdges == 0;

    /// <summary>
    /// The edges a user sees and picks: chains of mesh edges separating two different faces. Segments are collected
    /// per face pair, then chained through vertices of degree 2; a vertex where three or more such segments meet (a
    /// corner) ends a chain. Each chain is simplified and classified as a line, circle/arc or polyline.
    /// </summary>
    private List<FeatureEdge> BuildFeatureEdges(MeshSolid s)
    {
        var T = s.T; var TF = s.TF;
        int nt = s.TriangleCount;
        // Segments oriented as the boundary of the lower-numbered face.
        var segA = new List<int>(); var segB = new List<int>(); var segFa = new List<int>(); var segFb = new List<int>();
        for (int h = 0; h < 3 * nt; h++)
        {
            int t = h / 3, u = T[h], v = T[3 * t + (h % 3 + 1) % 3];
            int n = Neighbor[h];
            int fa = TF[t];
            if (n >= 0)
            {
                int fb = TF[n];
                if (fa == fb) continue;
                if (fa > fb) continue; // the twin half-edge (owned by the lower face) records it
                segA.Add(u); segB.Add(v); segFa.Add(fa); segFb.Add(fb);
            }
            else
            {
                // Open or non-manifold: record from every incident half-edge, keyed to its own face.
                segA.Add(u); segB.Add(v); segFa.Add(fa); segFb.Add(-1);
            }
        }
        int ns = segA.Count;
        var degree = new Dictionary<int, int>();
        for (int i = 0; i < ns; i++)
        {
            degree[segA[i]] = degree.TryGetValue(segA[i], out var d) ? d + 1 : 1;
            degree[segB[i]] = degree.TryGetValue(segB[i], out d) ? d + 1 : 1;
        }
        // Outgoing / incoming per (pair, vertex).
        var outgoing = new Dictionary<(int, int, int), List<int>>();
        var incoming = new Dictionary<(int, int, int), List<int>>();
        for (int i = 0; i < ns; i++)
        {
            var ko = (segFa[i], segFb[i], segA[i]);
            if (!outgoing.TryGetValue(ko, out var l)) outgoing[ko] = l = new List<int>(1);
            l.Add(i);
            var ki = (segFa[i], segFb[i], segB[i]);
            if (!incoming.TryGetValue(ki, out var l2)) incoming[ki] = l2 = new List<int>(1);
            l2.Add(i);
        }
        var visited = new bool[ns];
        var result = new List<FeatureEdge>();
        // Continue a chain only through a degree-2 vertex, and only with the single segment of the same face pair.
        int Next(int i)
        {
            var v = segB[i];
            if (degree[v] != 2) return -1;
            return outgoing.TryGetValue((segFa[i], segFb[i], v), out var l) && l.Count == 1 ? l[0] : -1;
        }
        int Prev(int i)
        {
            var v = segA[i];
            if (degree[v] != 2) return -1;
            return incoming.TryGetValue((segFa[i], segFb[i], v), out var l) && l.Count == 1 ? l[0] : -1;
        }
        for (int i = 0; i < ns; i++)
        {
            if (visited[i]) continue;
            // Walk back to the start of the chain first (for a closed loop this stops on returning to i).
            int start = i;
            for (int guard = 0; guard < ns; guard++)
            {
                var p = Prev(start);
                if (p < 0 || visited[p] || p == i) break;
                start = p;
            }
            var chain = new List<int> { segA[start] };
            int cur = start;
            while (cur >= 0 && !visited[cur])
            {
                visited[cur] = true;
                chain.Add(segB[cur]);
                cur = Next(cur);
            }
            result.Add(MakeEdge(s, chain.ToArray(), segFa[start], segFb[start]));
        }
        return result;
    }

    private static FeatureEdge MakeEdge(MeshSolid s, int[] chain, int fa, int fb)
    {
        var pts = Simplify(chain.Select(i => s.P[i]).ToList());
        var e = new MeshEdge { Points = pts, FaceA = fa, FaceB = fb, Kind = CurveKind.Polyline };
        EdgeClassifier.Classify(e);
        return new FeatureEdge { Edge = e, Vertices = chain };
    }

    /// <summary>Drops interior vertices that lie on the straight line between their neighbours (e.g. diagonal crossings on faceted walls).</summary>
    private static List<Vec3d> Simplify(List<Vec3d> pts)
    {
        if (pts.Count < 3) return pts;
        double total = 0;
        for (int i = 1; i < pts.Count; i++) total += Vec3d.Distance(pts[i - 1], pts[i]);
        double tol = 2e-4 * total / (pts.Count - 1);
        var res = new List<Vec3d> { pts[0] };
        for (int i = 1; i < pts.Count - 1; i++)
        {
            var a = res[^1]; var c = pts[i + 1]; var d = c - a; double l2 = d.LengthSquared;
            if (l2 > 1e-30)
            {
                double t = Vec3d.Dot(pts[i] - a, d) / l2;
                if (t > 0 && t < 1 && Vec3d.Distance(a + d * t, pts[i]) <= tol) continue;
            }
            res.Add(pts[i]);
        }
        res.Add(pts[^1]);
        // Closed chain whose seam vertex is itself collinear: rotate the loop start.
        if (res.Count > 3 && res[0].ApproxEquals(res[^1], 1e-12))
        {
            var a = res[^2]; var c = res[1]; var d = c - a; double l2 = d.LengthSquared;
            if (l2 > 1e-30)
            {
                double t = Vec3d.Dot(res[0] - a, d) / l2;
                if (t > 0 && t < 1 && Vec3d.Distance(a + d * t, res[0]) <= tol)
                {
                    res.RemoveAt(0);
                    res[^1] = res[0];
                }
            }
        }
        return res;
    }
}

/// <summary>Recognises straight lines and circles/arcs in edge polylines.</summary>
internal static class EdgeClassifier
{
    public static void Classify(MeshEdge e)
    {
        var pts = e.Points;
        if (pts.Count < 2) return;
        double len = e.Length();
        // Line test: every point within 1e-7 × length (at least 1e-9 mm) of the chord. Circle test: three spread-out
        // points define a circumcircle and every point must lie on it within 2e-5 × radius.
        double tol = Math.Max(1e-9, 1e-7 * Math.Max(len, 1));
        bool closed = pts.Count > 3 && pts[0].ApproxEquals(pts[^1], tol);
        if (!closed)
        {
            var a = pts[0]; var d = pts[^1] - a; var dl = d.Length;
            if (dl > tol)
            {
                var u = d / dl;
                bool line = true;
                foreach (var p in pts)
                {
                    var w = p - a;
                    if ((w - u * Vec3d.Dot(w, u)).Length > tol) { line = false; break; }
                }
                if (line) { e.Kind = CurveKind.Line; e.Origin = a; e.Direction = u; e.Radius = 0; return; }
            }
        }
        if (pts.Count >= 4 && TryCircle(pts, closed, out var c, out var n, out var r))
        {
            e.Kind = CurveKind.Circle; e.Origin = c; e.Direction = n; e.Radius = r;
            return;
        }
        e.Kind = CurveKind.Polyline;
        e.Origin = pts[0];
        e.Direction = (pts[^1] - pts[0]).Normalized();
    }

    public static bool TryCircle(IReadOnlyList<Vec3d> pts, bool closed, out Vec3d center, out Vec3d normal, out double radius)
    {
        center = default; normal = default; radius = 0;
        int n = closed ? pts.Count - 1 : pts.Count;
        if (n < (closed ? 3 : 4)) return false;
        var p0 = pts[0]; var p1 = pts[n / 3]; var p2 = pts[(2 * n) / 3];
        if (!Circumcircle(p0, p1, p2, out center, out normal, out radius)) return false;
        double tol = Math.Max(1e-9, radius * 2e-5);
        double maxStep = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var w = pts[i] - center;
            if (Math.Abs(Vec3d.Dot(w, normal)) > tol) return false;
            if (Math.Abs(w.Length - radius) > tol) return false;
            if (i > 0) maxStep = Math.Max(maxStep, Vec3d.Angle(pts[i - 1] - center, w));
        }
        // Tessellated circles never step more than 60 degrees; larger steps are polygons with a circumcircle.
        if (maxStep > Math.PI / 3 + 1e-9) return false;
        // Steps must turn the same way.
        double sign = 0;
        for (int i = 1; i < pts.Count; i++)
        {
            var s = Vec3d.Dot(Vec3d.Cross(pts[i - 1] - center, pts[i] - center), normal);
            if (Math.Abs(s) < 1e-15) continue;
            if (sign == 0) sign = Math.Sign(s);
            else if (Math.Sign(s) != sign) return false;
        }
        if (sign < 0) normal = -normal;
        return true;
    }

    public static bool Circumcircle(Vec3d a, Vec3d b, Vec3d c, out Vec3d center, out Vec3d normal, out double radius)
    {
        var ab = b - a; var ac = c - a;
        var n = Vec3d.Cross(ab, ac);
        var n2 = n.LengthSquared;
        center = default; normal = default; radius = 0;
        // Collinear points (|ab × ac| relatively tiny) have no circumcircle. Otherwise the standard 3D circumcentre:
        // a + (|ac|² (n × ab) + |ab|² (ac × n)) / (2 |n|²), n = ab × ac.
        if (n2 < 1e-24 * Math.Max(ab.LengthSquared, 1e-300) * Math.Max(ac.LengthSquared, 1e-300) || n2 == 0) return false;
        var toC = (Vec3d.Cross(n, ab) * ac.LengthSquared + Vec3d.Cross(ac, n) * ab.LengthSquared) / (2 * n2);
        center = a + toC;
        radius = toC.Length;
        normal = n.Normalized();
        return true;
    }
}

/// <summary>Disjoint-set forest with path halving and union by size.</summary>
internal sealed class UnionFind
{
    private readonly int[] _parent;
    private readonly int[] _size;
    public UnionFind(int n)
    {
        _parent = new int[n]; _size = new int[n];
        for (int i = 0; i < n; i++) { _parent[i] = i; _size[i] = 1; }
    }
    public int Find(int x)
    {
        while (_parent[x] != x) { _parent[x] = _parent[_parent[x]]; x = _parent[x]; }
        return x;
    }
    public bool Union(int a, int b)
    {
        a = Find(a); b = Find(b);
        if (a == b) return false;
        if (_size[a] < _size[b]) (a, b) = (b, a);
        _parent[b] = a; _size[a] += _size[b];
        return true;
    }
}
