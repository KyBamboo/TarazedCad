using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

public sealed partial class MeshKernel
{
    /// <summary>
    /// Union, subtract or intersect: the tools are applied one after another to the
    /// running result, and every intermediate result must be a closed, consistently
    /// oriented manifold (every edge shared by exactly two triangles).
    /// </summary>
    public Shape Boolean(BooleanOp op, Shape target, IReadOnlyList<Shape> tools)
    {
        var current = S(target);
        if (tools.Count == 0) return current;
        foreach (var t in tools)
        {
            var tool = S(t);
            var a = current;
            current = RunLargeStack(() => BooleanPair(op, a, tool));
            var topo = current.Topology;
            if (!topo.IsClosedManifold && op == BooleanOp.Union && OnlyTouch(a, tool))
                // Two bodies meeting only along an edge: four faces would share that edge, which no closed mesh can
                // have. Say what is wrong instead of blaming the mesh kernel.
                throw new KernelException("These bodies only touch along an edge, so joined they would not form one solid. " +
                                          "Overlap them a little, or keep them as separate bodies.");
            if (!topo.IsClosedManifold)
                throw new KernelException($"The boolean {op.ToString().ToLowerInvariant()} could not produce a closed solid " +
                                          $"({topo.OpenEdges} open, {topo.NonManifoldEdges} non-manifold edges): the operands are too degenerate for the mesh kernel.");
        }
        return current;
    }

    /// <summary>
    /// True when the two solids share no volume: their surfaces meet (an edge, a point or a face) but their insides do
    /// not overlap. Checked with an intersect, so it costs one more boolean and is only used to explain a failure.
    /// </summary>
    private bool OnlyTouch(MeshSolid a, MeshSolid b)
    {
        try
        {
            var common = RunLargeStack(() => BooleanPair(BooleanOp.Intersect, a, b));
            if (common.IsEmpty) return true;
            // Tolerance: a millionth of the smaller body's volume.
            double tiny = 1e-6 * Math.Min(MassProperties(a).Volume, MassProperties(b).Volume);
            return MassProperties(common).Volume <= tiny;
        }
        catch (KernelException e) when (e.Message == NoOverlap) { return true; }
        catch (KernelException) { return false; } // the intersect failed too: no verdict
    }

    /// <summary>The message of an intersect whose operands share no volume.</summary>
    private const string NoOverlap = "The shapes do not intersect.";

    /// <summary>BSP trees over convex inputs degenerate into linked lists; run on a thread with a generous stack.</summary>
    /// <remarks>
    /// Building and walking the tree are iterative, but <see cref="BNode.ClipPolygons"/> recurses once per tree level,
    /// so it gets a 512 MB stack. Exceptions are carried back to the calling thread as <see cref="KernelException"/>.
    /// </remarks>
    internal static T RunLargeStack<T>(Func<T> f)
    {
        T result = default!;
        Exception? error = null;
        var th = new Thread(() =>
        {
            try { result = f(); } catch (Exception e) { error = e; }
        }, 512 * 1024 * 1024);
        th.Start();
        th.Join();
        if (error != null)
        {
            if (error is KernelException ke) throw new KernelException(ke.Message, ke);
            throw new KernelException("Boolean operation failed: " + error.Message, error);
        }
        return result;
    }

    /// <summary>Use the corefinement boolean (falls back to BSP when it fails). Off only for comparison tests.</summary>
    internal bool UseCorefinement { get; init; } = Environment.GetEnvironmentVariable("TARAZEDCAD_BSP_ONLY") != "1";

    /// <summary>
    /// One boolean between two solids (a = target, b = tool). The pipeline, step by step:
    /// <list type="number">
    /// <item>Pick the triangles of each operand that overlap the other's (slightly enlarged) bounding box.</item>
    /// <item>Among those, find the triangles that really intersect the other surface (triangle–triangle tests). If none
    /// do, the surfaces never touch and the answer follows from containment alone.</item>
    /// <item>Corefinement (<see cref="Corefine"/>): compute the exact intersection curves, re-triangulate only the cut
    /// triangles along them, classify each patch between curves as inside or outside, keep the right patches.</item>
    /// <item>If corefinement cannot produce a closed solid, fall back to a BSP (binary space partition) clip of the cut
    /// triangles, csg.js style, and keep or drop the uncut patches by an inside test.</item>
    /// <item>Weld, repair and re-triangulate the resulting polygons,
    /// then merge faces that lie on the same surface.</item>
    /// </list>
    /// Face ids in the result: a's faces keep their ids, b's are offset by a.FaceCount (their metadata is flipped for
    /// subtract, because the tool's surface becomes the inside wall of the cut).
    /// </summary>
    internal MeshSolid BooleanPair(BooleanOp op, MeshSolid a, MeshSolid b)
    {
        if (a.IsEmpty || b.IsEmpty)
        {
            if (op == BooleanOp.Union) return a.IsEmpty ? b : a;
            if (op == BooleanOp.Subtract && !a.IsEmpty) return a;
            throw new KernelException("Boolean operand is empty.");
        }
        // Tolerances (mm): scale is the larger bounds diagonal (at least 1 mm); eps = 1e-8 of it is
        // the distance below which a vertex counts as lying on a plane (1e-6 mm for a 100 mm part).
        // The candidate zone is each box enlarged by 1 % of the smaller part (at least 100 eps).
        var boxA = a.Bounds; var boxB = b.Bounds;
        double scale = Math.Max(1.0, Math.Max(boxA.Diagonal, boxB.Diagonal));
        double eps = 1e-8 * scale;
        double margin = Math.Max(eps * 100, 0.01 * Math.Min(boxA.Diagonal, boxB.Diagonal));
        var zoneB = boxB.Inflated(margin); var zoneA = boxA.Inflated(margin);

        // Step 1: candidates near the other operand. Triangles outside the zone cannot touch the other surface.
        int na3 = a.TriangleCount, nb3 = b.TriangleCount;
        var inZoneA = new bool[na3]; var inZoneB = new bool[nb3];
        var aInt = new List<int>(); var bInt = new List<int>();
        for (int t = 0; t < na3; t++) if (TriOverlaps(a, t, zoneB)) { aInt.Add(t); inZoneA[t] = true; }
        for (int t = 0; t < nb3; t++) if (TriOverlaps(b, t, zoneA)) { bInt.Add(t); inZoneB[t] = true; }
        if (aInt.Count == 0 || bInt.Count == 0) return Containment(op, a, b);

        // Triangles that actually intersect the other operand's surface (conservative, eps-slack).
        var aCross = new bool[na3]; var bCross = new bool[nb3];
        bool any = Crossing.Find(a, aInt, b, bInt, eps, aCross, bCross);
        if (!any) return Containment(op, a, b);

        // Corefinement first; the BSP algorithm below is the fallback for configurations it cannot resolve.
        if (UseCorefinement)
        {
            var core = Corefine.Run(this, op, a, b, aInt, bInt, eps);
            if (core != null && !core.IsEmpty) return core;
        }

        // BSP fallback.
        // Triangles that do not cross are wholly inside or outside the other operand; classify per connected patch.
        var aIn = Crossing.InsideFlags(a, aCross, inZoneA, b);
        var bIn = Crossing.InsideFlags(b, bCross, inZoneB, a);

        int na = a.FaceCount;
        // Selected triangles as BSP polygons with their unit normal, plane offset (n·p) and global face id. Triangles
        // with near-zero area (|cross| below 1e-14 scale²) have no usable plane and are skipped.
        List<BPoly> ToPolys(MeshSolid s, Func<int, bool> pick, int faceOffset, bool flip)
        {
            var list = new List<BPoly>();
            for (int t = 0; t < s.TriangleCount; t++)
            {
                if (!pick(t)) continue;
                var (p, q, r) = s.Tri(t);
                var cr = Vec3d.Cross(q - p, r - p);
                double len = cr.Length;
                if (len < 1e-14 * scale * scale) continue;
                var n = cr / len;
                var poly = new BPoly(new[] { p, q, r }, n, Vec3d.Dot(n, p), s.TF[t] + faceOffset);
                if (flip) poly.Flip();
                list.Add(poly);
            }
            return list;
        }

        // Only the crossing triangles go into the trees, which keeps them small; the uncut patches are added back
        // afterwards by their inside flag: union keeps a-outside-b and b-outside-a, subtract keeps a-outside-b and
        // b-inside-a (reversed, as the wall of the cut), intersect keeps a-inside-b and b-inside-a. The tree operation
        // sequences are those of csg.js (Evan Wallace): ClipTo removes a tree's polygons inside the other tree's solid,
        // Invert turns a tree into its complement (inside ↔ outside).
        var nodeA = new BNode(eps); nodeA.Build(ToPolys(a, t => aCross[t], 0, false));
        var nodeB = new BNode(eps); nodeB.Build(ToPolys(b, t => bCross[t], na, false));
        List<BPoly> result;
        switch (op)
        {
            // a ∪ b: a's parts outside b, b's parts outside a. The invert / clip / invert on b removes b's polygons
            // that are coplanar with a's and face the same way, so shared faces are not doubled.
            case BooleanOp.Union:
                nodeA.ClipTo(nodeB);
                nodeB.ClipTo(nodeA);
                nodeB.Invert(); nodeB.ClipTo(nodeA); nodeB.Invert();
                nodeA.Build(nodeB.AllPolygons());
                result = nodeA.AllPolygons();
                result.AddRange(ToPolys(a, t => !aCross[t] && !aIn[t], 0, false));
                result.AddRange(ToPolys(b, t => !bCross[t] && !bIn[t], na, false));
                break;
            // a − b = complement(complement(a) ∪ b).
            case BooleanOp.Subtract:
                nodeA.Invert();
                nodeA.ClipTo(nodeB);
                nodeB.ClipTo(nodeA);
                nodeB.Invert(); nodeB.ClipTo(nodeA); nodeB.Invert();
                nodeA.Build(nodeB.AllPolygons());
                nodeA.Invert();
                result = nodeA.AllPolygons();
                result.AddRange(ToPolys(a, t => !aCross[t] && !aIn[t], 0, false));
                result.AddRange(ToPolys(b, t => !bCross[t] && bIn[t], na, true));
                break;
            // a ∩ b = complement(complement(a) ∪ complement(b)).
            default:
                nodeA.Invert();
                nodeB.ClipTo(nodeA);
                nodeB.Invert();
                nodeA.ClipTo(nodeB);
                nodeB.ClipTo(nodeA);
                nodeA.Build(nodeB.AllPolygons());
                nodeA.Invert();
                result = nodeA.AllPolygons();
                result.AddRange(ToPolys(a, t => !aCross[t] && aIn[t], 0, false));
                result.AddRange(ToPolys(b, t => !bCross[t] && bIn[t], na, false));
                break;
        }
        var faces = new FaceInfo[na + b.FaceCount];
        Array.Copy(a.Faces, faces, na);
        for (int i = 0; i < b.FaceCount; i++) faces[na + i] = op == BooleanOp.Subtract ? b.Faces[i].Flipped() : b.Faces[i];
        // BSP splitting produces a polygon soup with duplicated vertices: weld within 4 eps, then merge coplanar
        // fragments of the same surface within 10 eps.
        var solid = PolygonsToSolid(result, faces, eps * 4);
        if (solid.IsEmpty) throw new KernelException(op == BooleanOp.Intersect ? NoOverlap : "The boolean operation produced an empty shape.");
        var merged = FaceMerge.Run(this, solid, eps * 10);
        return merged;
    }

    /// <summary>Axis-aligned bounding box of triangle t overlaps
    /// <paramref name="zone"/> (separating-axis test on x, y, z).</summary>
    private static bool TriOverlaps(MeshSolid s, int t, Box3d zone)
    {
        var (a, b, c) = s.Tri(t);
        double minX = Math.Min(a.X, Math.Min(b.X, c.X)), maxX = Math.Max(a.X, Math.Max(b.X, c.X));
        if (maxX < zone.Min.X || minX > zone.Max.X) return false;
        double minY = Math.Min(a.Y, Math.Min(b.Y, c.Y)), maxY = Math.Max(a.Y, Math.Max(b.Y, c.Y));
        if (maxY < zone.Min.Y || minY > zone.Max.Y) return false;
        double minZ = Math.Min(a.Z, Math.Min(b.Z, c.Z)), maxZ = Math.Max(a.Z, Math.Max(b.Z, c.Z));
        return !(maxZ < zone.Min.Z || minZ > zone.Max.Z);
    }

    /// <summary>Operands whose surfaces never touch: disjoint, or one strictly inside the other.</summary>
    private MeshSolid Containment(BooleanOp op, MeshSolid a, MeshSolid b)
    {
        // As the surfaces do not cross, one vertex decides: b is inside a if its box fits in a's and its first vertex
        // is inside a (and vice versa). Otherwise they are disjoint.
        static bool Within(Box3d outer, Box3d inner) => outer.Contains(inner.Min) && outer.Contains(inner.Max);
        bool bInsideA = Within(a.Bounds, b.Bounds) && Inside.Contains(a, b.P[b.T[0]]);
        bool aInsideB = !bInsideA && Within(b.Bounds, a.Bounds) && Inside.Contains(b, a.P[a.T[0]]);
        if (bInsideA)
        {
            switch (op)
            {
                case BooleanOp.Union: return a;
                // An enclosed void: a's shell plus b's shell turned inside out (normals pointing into the cavity).
                case BooleanOp.Subtract: return SolidOps.Concat(this, new[] { a, SolidOps.Flipped(this, b) });
                default: return b;
            }
        }
        if (aInsideB)
        {
            switch (op)
            {
                case BooleanOp.Union: return b;
                case BooleanOp.Subtract: throw new KernelException("The tool completely contains the target; nothing would remain.");
                default: return a;
            }
        }
        switch (op)
        {
            case BooleanOp.Union: return SolidOps.Concat(this, new[] { a, b });
            case BooleanOp.Subtract: return a;
            default: throw new KernelException(NoOverlap);
        }
    }

    // ------------------------------------------------------------------ polygons -> solid

    /// <summary>
    /// Welds the polygon soup, removes slivers, repairs T-junctions (vertices lying on other polygons' edges are inserted
    /// into those edges) and triangulates every polygon, keeping its boundary vertices.
    /// </summary>
    internal MeshSolid PolygonsToSolid(List<BPoly> polys, FaceInfo[] faces, double weldTol)
    {
        var welder = new VertexWelder(weldTol, polys.Count * 3);
        var loops = new List<int[]>(polys.Count);
        var loopFace = new List<int>(polys.Count);
        foreach (var p in polys)
        {
            var ids = new List<int>(p.V.Length);
            foreach (var v in p.V)
            {
                int id = welder.Add(v);
                if (ids.Count == 0 || ids[^1] != id) ids.Add(id);
            }
            while (ids.Count > 1 && ids[0] == ids[^1]) ids.RemoveAt(ids.Count - 1);
            if (ids.Count < 3) continue;
            if (IsSliver(welder.Points, ids, weldTol)) continue;
            loops.Add(ids.ToArray()); loopFace.Add(p.Face);
        }
        if (loops.Count == 0) return Empty();
        var pts = welder.Points;

        // T-junction repair.
        // A T-junction is a vertex of one polygon lying in the middle of another polygon's edge; left alone, the
        // two sides of that edge do not share vertices and the mesh has a crack. Every used vertex goes into a
        // hashed uniform grid (cell = mean edge length, at least 16 weld tolerances); for each polygon edge the
        // vertices within the weld tolerance of its interior are inserted into it in order along the edge.
        double totalLen = 0; int edgeCount = 0;
        foreach (var l in loops) for (int i = 0; i < l.Length; i++) { totalLen += Vec3d.Distance(pts[l[i]], pts[l[(i + 1) % l.Length]]); edgeCount++; }
        double cell = Math.Max(totalLen / Math.Max(1, edgeCount), weldTol * 16);
        double inv = 1.0 / cell;
        var grid = new Dictionary<long, List<int>>();
        // Spatial hash of integer cell coordinates (the three large primes of Teschner et al. 2003). Collisions only
        // put unrelated points in one bucket; the distance tests below stay exact.
        static long CK(long x, long y, long z) => unchecked((x * 73856093L) ^ (y * 19349663L) ^ (z * 83492791L));
        var used = new bool[pts.Count];
        foreach (var l in loops) foreach (var id in l) used[id] = true;
        for (int id = 0; id < pts.Count; id++)
        {
            if (!used[id]) continue;
            var p = pts[id];
            var key = CK((long)Math.Floor(p.X * inv), (long)Math.Floor(p.Y * inv), (long)Math.Floor(p.Z * inv));
            if (!grid.TryGetValue(key, out var lst)) grid[key] = lst = new List<int>(2);
            lst.Add(id);
        }
        var cand = new List<(double t, int id)>();
        var cellSet = new HashSet<long>();
        for (int li = 0; li < loops.Count; li++)
        {
            var l = loops[li];
            // The loop is only copied once the first insertion is found; untouched loops are kept as they are.
            List<int>? outLoop = null;
            for (int i = 0; i < l.Length; i++)
            {
                int u = l[i], v = l[(i + 1) % l.Length];
                cand.Clear();
                FindOnSegment(pts, grid, cellSet, inv, weldTol, u, v, cand);
                if (cand.Count > 0 && outLoop == null)
                {
                    outLoop = new List<int>(l.Length + 4);
                    for (int k = 0; k < i; k++) outLoop.Add(l[k]);
                }
                outLoop?.Add(u);
                if (cand.Count > 0)
                {
                    cand.Sort((x, y) => x.t.CompareTo(y.t));
                    foreach (var c in cand) outLoop!.Add(c.id);
                }
            }
            if (outLoop != null) loops[li] = outLoop.ToArray();
        }

        // Triangulate.
        var tris = new List<int>(loops.Count * 3);
        var tf = new List<int>(loops.Count);
        var tmp = new List<int>();
        for (int li = 0; li < loops.Count; li++)
        {
            var l = loops[li];
            int before = tris.Count;
            if (l.Length == 3) { tris.Add(l[0]); tris.Add(l[1]); tris.Add(l[2]); }
            else if (!TriangulateLoop(pts, l, tris)) FanFallback(pts, l, tris);
            for (int k = before; k < tris.Count; k += 3) tf.Add(loopFace[li]);
        }
        // Remove coincident triangle pairs, then the generic clean-up: stitch open boundaries within 8 weld tolerances,
        // prune non-manifold edges and fill holes of up to 16 edges.
        MeshRepair.CancelFolds(tris, tf);
        MeshRepair.Run(pts, tris, tf, 16, weldTol * 8);
        return MeshBuilder.Finish(this, pts.ToArray(), tris.ToArray(), tf.ToArray(), faces, true);
    }

    /// <summary>
    /// True when the polygon is degenerate: twice its area (Newell's vector sum Σ pᵢ × pᵢ₊₁) is below tol × its longest
    /// edge, i.e. it is thinner than about the weld tolerance.
    /// </summary>
    private static bool IsSliver(List<Vec3d> pts, List<int> ids, double tol)
    {
        Vec3d n = Vec3d.Zero;
        double maxEdge = 0;
        for (int i = 0; i < ids.Count; i++)
        {
            var a = pts[ids[i]]; var b = pts[ids[(i + 1) % ids.Count]];
            n += Vec3d.Cross(a, b);
            maxEdge = Math.Max(maxEdge, Vec3d.Distance(a, b));
        }
        // |n| = 2 * area (computed about the origin; accurate enough for a coarse test)
        return n.Length < tol * maxEdge;
    }

    /// <summary>
    /// Collects vertices (other than u, v) within <paramref name="tol"/> of the open segment u–v, with their parameter
    /// t ∈ (0, 1) along it. Short segments visit every grid cell of their padded box; long ones (over 64 cells) are
    /// sampled every half cell, visiting the 3 × 3 × 3 block of cells around each sample once.
    /// </summary>
    private static void FindOnSegment(List<Vec3d> pts, Dictionary<long, List<int>> grid, HashSet<long> cellSet, double inv,
                                      double tol, int u, int v, List<(double, int)> found)
    {
        var a = pts[u]; var b = pts[v];
        var d = b - a; double len2 = d.LengthSquared;
        if (len2 < 1e-30) return;
        long x0 = (long)Math.Floor((Math.Min(a.X, b.X) - tol) * inv), x1 = (long)Math.Floor((Math.Max(a.X, b.X) + tol) * inv);
        long y0 = (long)Math.Floor((Math.Min(a.Y, b.Y) - tol) * inv), y1 = (long)Math.Floor((Math.Max(a.Y, b.Y) + tol) * inv);
        long z0 = (long)Math.Floor((Math.Min(a.Z, b.Z) - tol) * inv), z1 = (long)Math.Floor((Math.Max(a.Z, b.Z) + tol) * inv);
        long count = (x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1);
        void Visit(long cx, long cy, long cz)
        {
            if (!grid.TryGetValue(unchecked((cx * 73856093L) ^ (cy * 19349663L) ^ (cz * 83492791L)), out var lst)) return;
            foreach (var id in lst)
            {
                if (id == u || id == v) continue;
                var w = pts[id];
                double t = Vec3d.Dot(w - a, d) / len2;
                if (t <= 1e-9 || t >= 1 - 1e-9) continue;
                var q = a + d * t;
                if (Vec3d.DistanceSquared(q, w) <= tol * tol)
                {
                    bool dup = false;
                    foreach (var f in found) if (f.Item2 == id) { dup = true; break; }
                    if (!dup) found.Add((t, id));
                }
            }
        }
        if (count <= 64)
        {
            for (long x = x0; x <= x1; x++) for (long y = y0; y <= y1; y++) for (long z = z0; z <= z1; z++) Visit(x, y, z);
        }
        else
        {
            cellSet.Clear();
            double len = Math.Sqrt(len2);
            int samples = (int)Math.Ceiling(len * inv * 2) + 1;
            for (int s = 0; s <= samples; s++)
            {
                var p = a + d * ((double)s / samples);
                long cx = (long)Math.Floor(p.X * inv), cy = (long)Math.Floor(p.Y * inv), cz = (long)Math.Floor(p.Z * inv);
                for (long dx = -1; dx <= 1; dx++) for (long dy = -1; dy <= 1; dy++) for (long dz = -1; dz <= 1; dz++)
                    {
                        long key = unchecked(((cx + dx) * 73856093L) ^ ((cy + dy) * 19349663L) ^ ((cz + dz) * 83492791L));
                        if (cellSet.Add(key)) Visit(cx + dx, cy + dy, cz + dz);
                    }
            }
        }
    }

    /// <summary>
    /// Triangulates a planar 3D polygon: Newell normal, projection onto two axes in its plane, then ear clipping.
    /// The 2D frame (u, w, n) is right-handed, so a loop that is counter-clockwise about n stays counter-clockwise.
    /// </summary>
    private static bool TriangulateLoop(List<Vec3d> pts, int[] loop, List<int> tris)
    {
        Vec3d n = Vec3d.Zero;
        for (int i = 0; i < loop.Length; i++) n += Vec3d.Cross(pts[loop[i]], pts[loop[(i + 1) % loop.Length]]);
        n = n.Normalized();
        if (n.IsZero()) return false;
        var u = n.AnyPerpendicular(); var w = Vec3d.Cross(n, u);
        var o = pts[loop[0]];
        var pv = new List<PolyVertex>(loop.Length);
        foreach (var id in loop) { var d = pts[id] - o; pv.Add(new PolyVertex(new Vec2d(Vec3d.Dot(d, u), Vec3d.Dot(d, w)), id)); }
        return Triangulator.TryTriangulate(new IReadOnlyList<PolyVertex>[] { pv }, tris);
    }

    /// <summary>Last resort: a fan from the first vertex, skipping repeated and zero-area triangles.</summary>
    private static void FanFallback(List<Vec3d> pts, int[] loop, List<int> tris)
    {
        for (int i = 1; i + 1 < loop.Length; i++)
        {
            if (loop[0] == loop[i] || loop[i] == loop[i + 1] || loop[0] == loop[i + 1]) continue;
            if (Vec3d.Cross(pts[loop[i]] - pts[loop[0]], pts[loop[i + 1]] - pts[loop[0]]).LengthSquared < 1e-30) continue;
            tris.Add(loop[0]); tris.Add(loop[i]); tris.Add(loop[i + 1]);
        }
    }
}

/// <summary>Merges adjacent faces that lie on the same analytic surface (e.g. coplanar fragments from two operands).</summary>
internal static class FaceMerge
{
    /// <summary>
    /// Joins face ids across every edge whose two triangles' faces can merge (union–find), then renumbers: each merged
    /// group keeps the metadata of its lowest face id, and groups are numbered in order of that id.
    /// </summary>
    public static MeshSolid Run(MeshKernel k, MeshSolid s, double tol)
    {
        if (s.FaceCount < 2) return s;
        var topo = s.Topology;
        var uf = new UnionFind(s.FaceCount);
        bool any = false;
        for (int h = 0; h < 3 * s.TriangleCount; h++)
        {
            int n = topo.Neighbor[h];
            if (n < 0) continue;
            int t = h / 3;
            int fa = s.TF[t], fb = s.TF[n];
            if (fa == fb || uf.Find(fa) == uf.Find(fb)) continue;
            if (CanMerge(s, fa, fb, t, n, tol)) { uf.Union(fa, fb); any = true; }
        }
        if (!any) return s;
        int nf = s.FaceCount;
        var minId = new Dictionary<int, int>();
        for (int f = 0; f < nf; f++)
        {
            int r = uf.Find(f);
            if (!minId.ContainsKey(r)) minId[r] = f; // ascending f => first is the minimum
        }
        var order = minId.Values.OrderBy(x => x).ToList();
        var newIndex = new Dictionary<int, int>();
        for (int i = 0; i < order.Count; i++) newIndex[order[i]] = i;
        var map = new int[nf];
        for (int f = 0; f < nf; f++) map[f] = newIndex[minId[uf.Find(f)]];
        var faces = order.Select(f => s.Faces[f]).ToArray();
        var tf = new int[s.TF.Length];
        for (int t = 0; t < tf.Length; t++) tf[t] = map[s.TF[t]];
        return MeshBuilder.Finish(k, s.P, s.T, tf, faces, false);
    }

    private static bool CanMerge(MeshSolid s, int fa, int fb, int ta, int tb, double tol)
    {
        var ia = s.Faces[fa]; var ib = s.Faces[fb];
        if (ia.Kind != ib.Kind) return false;
        // Planes: outward normals within about 1.4e-5 rad and the second origin within tol of the first plane. Curved
        // kinds: same analytic surface, and the two triangles must face roughly the same way (within 60°), because
        // SameSurface ignores orientation for curved faces (a cylinder seen from outside and from inside match).
        if (ia.Kind == SurfaceKind.Plane)
            return Vec3d.Dot(ia.Direction, ib.Direction) > 1 - 1e-10 && Math.Abs(Vec3d.Dot(ia.Direction, ib.Origin - ia.Origin)) <= tol;
        if (ia.Kind == SurfaceKind.Other || ia.Kind == SurfaceKind.BSpline) return false;
        if (!ia.SameSurface(ib, tol)) return false;
        var na = s.TriCross(ta).Normalized(); var nb = s.TriCross(tb).Normalized();
        return Vec3d.Dot(na, nb) > 0.5;
    }
}
