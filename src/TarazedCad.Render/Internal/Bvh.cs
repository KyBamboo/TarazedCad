using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace TarazedCad.Rendering;

/// <summary>
/// 8-wide bounding volume hierarchy over world-space triangles.
/// <para>
/// Build: binned SAH (32 bins, all three axes) into a binary tree — large subtrees are built in parallel —
/// then collapsed greedily (largest-surface-area child first) into 8-wide nodes stored as a flat SoA array, so one
/// <see cref="Vector256{T}"/> slab test processes all eight children. Triangles are re-ordered into leaf order.
/// </para>
/// <para>
/// Traversal: ordered (near-to-far) closest-hit with a conservative slab test (Ize 2013 robust max-distance
/// scaling) and the watertight ray/triangle test of Woop, Benthin and Wald (JCGT 2013), with a double precision
/// fallback for edge hits. The any-hit query optionally lets shadow rays pass through transmissive triangles.
/// </para>
/// </summary>
[SkipLocalsInit]
internal sealed class Bvh
{
    // A leaf holds 1..MaxLeafSize triangles; the leaf encoding (EncodeLeaf) has room for up to 8.
    private const int MaxLeafSize = 4;
    private const int BinCount = 32;
    // Traversal stack entries; an 8-wide tree adds at most 7 entries per level, far beyond any real depth.
    private const int StackSize = 1024;
    // Subtrees with more triangles than this build their two halves on separate threads.
    private const int ParallelThreshold = 32 * 1024;
    // Below this depth the split is chosen by SAH; deeper (pathological input) falls back to a median split.
    private const int MaxSahDepth = 48;
    // Floats per 8-wide node: 6 bounds planes (min/max for X, Y, Z) times 8 children.
    private const int NodeFloats = 48;
    /// <summary>Conservative far-distance scale (1 + 2·γ₃) so box tests never reject a hit the triangle test accepts.</summary>
    private const float RobustScale = 1.0000004f;

    /// <summary>Leaf-ordered triangle vertices, 9 floats (v0, v1, v2) per triangle.</summary>
    public float[] Vertices { get; }
    /// <summary>For each leaf-ordered triangle, its index in the input order.</summary>
    public int[] OriginalIndex { get; }
    public int TriangleCount { get; }
    /// <summary>World bounds of all triangles.</summary>
    public Vector3 BoundsMin { get; }
    public Vector3 BoundsMax { get; }
    public int NodeCount => _nodeCount;

    /// <summary>Leaf-ordered unit geometric normals of one-sided triangles (zero vector for two-sided ones), or null.</summary>
    private readonly float[]? _cullNormals;
    /// <summary>Leaf-ordered per-triangle user flags (see the <c>exclude</c> masks of the queries), or null.</summary>
    private readonly byte[]? _flags;
    private readonly float[] _nodeBounds;   // NodeFloats per node: minX[8] maxX[8] minY[8] maxY[8] minZ[8] maxZ[8]
    private readonly int[] _nodeChildren;   // 8 per node: >= 0 inner node, < 0 encoded leaf
    private readonly int[] _nodeChildCount;
    private readonly int _nodeCount;

    /// <summary>
    /// Builds a BVH over <paramref name="triangleCount"/> triangles given as 9 floats each. Triangles flagged in
    /// <paramref name="oneSided"/> are only hit from their front side (counter-clockwise winding).
    /// </summary>
    public Bvh(float[] vertices, int triangleCount, bool[]? oneSided = null, byte[]? flags = null)
    {
        TriangleCount = triangleCount;
        if (triangleCount == 0)
        {
            Vertices = Array.Empty<float>(); OriginalIndex = Array.Empty<int>();
            _nodeBounds = Array.Empty<float>(); _nodeChildren = Array.Empty<int>(); _nodeChildCount = Array.Empty<int>();
            BoundsMin = new Vector3(float.MaxValue); BoundsMax = new Vector3(float.MinValue);
            return;
        }

        var builder = new BinaryBuilder(vertices, triangleCount);
        builder.Build();
        BoundsMin = builder.Nodes[0].Min; BoundsMax = builder.Nodes[0].Max;

        // Re-order triangles into leaf order.
        // The builder only permutes an index array; copy the vertices (and per-triangle extras) into that leaf order
        // so each leaf's triangles sit next to each other in memory.
        OriginalIndex = builder.Indices;
        Vertices = new float[triangleCount * 9];
        for (int i = 0; i < triangleCount; i++)
            Array.Copy(vertices, OriginalIndex[i] * 9, Vertices, i * 9, 9);
        if (flags != null)
        {
            _flags = new byte[triangleCount];
            for (int i = 0; i < triangleCount; i++) _flags[i] = flags[OriginalIndex[i]];
        }
        if (oneSided != null && Array.IndexOf(oneSided, true) >= 0)
        {
            _cullNormals = new float[triangleCount * 3];
            for (int i = 0; i < triangleCount; i++)
            {
                if (!oneSided[OriginalIndex[i]]) continue;
                var a = new Vector3(Vertices.AsSpan(i * 9, 3)); var b = new Vector3(Vertices.AsSpan(i * 9 + 3, 3)); var c = new Vector3(Vertices.AsSpan(i * 9 + 6, 3));
                // Front side = counter-clockwise winding, normal (b - a) x (c - a). Two-sided ones keep zero.
                var n = Vector3.Cross(b - a, c - a);
                var l = n.Length();
                if (l > 0) n /= l;
                _cullNormals[3 * i] = n.X; _cullNormals[3 * i + 1] = n.Y; _cullNormals[3 * i + 2] = n.Z;
            }
        }

        // Collapse into 8-wide nodes.
        // Each 8-wide node absorbs at least one binary inner node, so the binary inner count bounds the 8-wide count.
        // Max(1, ...) covers a tree that is a single leaf, which still gets one wide root node.
        int innerCount = Math.Max(1, builder.InnerNodeCount);
        _nodeBounds = new float[innerCount * NodeFloats];
        _nodeChildren = new int[innerCount * 8];
        _nodeChildCount = new int[innerCount];
        int count = 0;
        Collapse(builder.Nodes, 0, ref count);
        _nodeCount = count;
    }

    private Bvh(float[] vertices, int[] originalIndex, int triangleCount, Vector3 min, Vector3 max, float[]? cullNormals, byte[]? flags,
        float[] nodeBounds, int[] nodeChildren, int[] nodeChildCount, int nodeCount)
    {
        Vertices = vertices; OriginalIndex = originalIndex; TriangleCount = triangleCount; BoundsMin = min; BoundsMax = max;
        _cullNormals = cullNormals; _flags = flags;
        _nodeBounds = nodeBounds; _nodeChildren = nodeChildren; _nodeChildCount = nodeChildCount; _nodeCount = nodeCount;
    }

    /// <summary>
    /// A BVH over the triangles of <paramref name="a"/> followed by those of <paramref name="b"/> (b's leaf-ordered indices
    /// shift by a's triangle count). Both trees are kept as built, under a new two-child root, so joining a large BVH that
    /// is reused (the model of an animation) with a small one rebuilt every frame (the studio backdrop that turns with the
    /// camera) costs copies, not a rebuild. <see cref="Coverage"/> is not carried over.
    /// </summary>
    public static Bvh Merge(Bvh a, Bvh b)
    {
        if (a.TriangleCount == 0 || b.TriangleCount == 0)
        {
            var only = a.TriangleCount == 0 ? b : a;
            return new Bvh(only.Vertices, only.OriginalIndex, only.TriangleCount, only.BoundsMin, only.BoundsMax, only._cullNormals, only._flags,
                only._nodeBounds, only._nodeChildren, only._nodeChildCount, only._nodeCount);
        }
        int na = a.TriangleCount, nb = b.TriangleCount, n = na + nb;
        var verts = new float[n * 9];
        Array.Copy(a.Vertices, verts, na * 9);
        Array.Copy(b.Vertices, 0, verts, na * 9, nb * 9);
        var orig = new int[n];
        Array.Copy(a.OriginalIndex, orig, na);
        for (int i = 0; i < nb; i++) orig[na + i] = b.OriginalIndex[i] + na;
        byte[]? flags = null;
        if (a._flags != null || b._flags != null)
        {
            flags = new byte[n];
            if (a._flags != null) Array.Copy(a._flags, flags, na);
            if (b._flags != null) Array.Copy(b._flags, 0, flags, na, nb);
        }
        float[]? cull = null;
        if (a._cullNormals != null || b._cullNormals != null)
        {
            cull = new float[n * 3];
            if (a._cullNormals != null) Array.Copy(a._cullNormals, cull, na * 3);
            if (b._cullNormals != null) Array.Copy(b._cullNormals, 0, cull, na * 3, nb * 3);
        }

        int ca = a._nodeCount, cb = b._nodeCount, count = 1 + ca + cb;
        var bounds = new float[count * NodeFloats];
        var children = new int[count * 8];
        var childCount = new int[count];
        // Root: lane 0 = a's tree (node 1), lane 1 = b's tree (node 1 + ca).
        childCount[0] = 2;
        void Lane(int lane, Vector3 min, Vector3 max)
        {
            bounds[lane] = min.X; bounds[8 + lane] = max.X; bounds[16 + lane] = min.Y; bounds[24 + lane] = max.Y; bounds[32 + lane] = min.Z; bounds[40 + lane] = max.Z;
        }
        Lane(0, a.BoundsMin, a.BoundsMax);
        Lane(1, b.BoundsMin, b.BoundsMax);
        children[0] = 1; children[1] = 1 + ca;
        Array.Copy(a._nodeBounds, 0, bounds, NodeFloats, ca * NodeFloats);
        Array.Copy(b._nodeBounds, 0, bounds, (1 + ca) * NodeFloats, cb * NodeFloats);
        Array.Copy(a._nodeChildCount, 0, childCount, 1, ca);
        Array.Copy(b._nodeChildCount, 0, childCount, 1 + ca, cb);
        // a's inner-node indices all shift by one (the new root takes slot 0). Its leaves keep their triangle ranges
        // because a's triangles stay first. Lanes past a node's child count are unused and copied as they are.
        for (int i = 0; i < ca * 8; i++)
        {
            int c = a._nodeChildren[i];
            children[8 + i] = c >= 0 && a._nodeChildCount[i / 8] > i % 8 ? c + 1 : c;
        }
        // b's inner nodes move after the root and a's nodes; its leaf ranges are re-encoded to start after a's
        // triangles.
        for (int i = 0; i < cb * 8; i++)
        {
            int c = b._nodeChildren[i];
            if (b._nodeChildCount[i / 8] <= i % 8) { children[(1 + ca) * 8 + i] = c; continue; }
            if (c >= 0) c += 1 + ca;
            else { int v = ~c; c = EncodeLeaf((v >> 3) + na, (v & 7) + 1); }
            children[(1 + ca) * 8 + i] = c;
        }
        return new Bvh(verts, orig, n, Vector3.Min(a.BoundsMin, b.BoundsMin), Vector3.Max(a.BoundsMax, b.BoundsMax), cull, flags,
            bounds, children, childCount, count);
    }

    /// <summary>
    /// Packs a leaf into a negative child index: bits 3 and up hold the first leaf-ordered triangle, the low 3 bits
    /// hold count - 1 (so 1..8 triangles), and the bitwise NOT makes the value negative to tell it from an inner node
    /// index.
    /// </summary>
    private static int EncodeLeaf(int start, int count) => ~((start << 3) | (count - 1));

    /// <summary>
    /// Turns the binary subtree at <paramref name="root"/> into 8-wide nodes, depth first, and returns the wide node
    /// index. Children are gathered by repeatedly replacing the inner child with the largest surface area by its two
    /// children, until there are 8 or only leaves remain; large boxes are the ones most rays hit, so flattening them
    /// saves the most node visits. A parent is always numbered before its children.
    /// </summary>
    private int Collapse(BinaryBuilder.BNode[] nodes, int root, ref int count)
    {
        Span<int> kids = stackalloc int[8];
        int kc;
        ref readonly var r = ref nodes[root];
        if (r.Count > 0) { kids[0] = root; kc = 1; }
        else
        {
            kids[0] = r.Left; kids[1] = r.Right; kc = 2;
            while (kc < 8)
            {
                int best = -1; float bestArea = -1;
                for (int i = 0; i < kc; i++)
                {
                    ref readonly var k = ref nodes[kids[i]];
                    if (k.Count > 0) continue;
                    var a = HalfArea(k.Min, k.Max);
                    if (a > bestArea) { bestArea = a; best = i; }
                }
                if (best < 0) break;
                var expand = kids[best];
                kids[best] = nodes[expand].Left;
                kids[kc++] = nodes[expand].Right;
            }
        }

        int w = count++;
        _nodeChildCount[w] = kc;
        int bo = w * NodeFloats;
        for (int j = 0; j < 8; j++)
        {
            if (j < kc)
            {
                ref readonly var k = ref nodes[kids[j]];
                _nodeBounds[bo + j] = k.Min.X; _nodeBounds[bo + 8 + j] = k.Max.X;
                _nodeBounds[bo + 16 + j] = k.Min.Y; _nodeBounds[bo + 24 + j] = k.Max.Y;
                _nodeBounds[bo + 32 + j] = k.Min.Z; _nodeBounds[bo + 40 + j] = k.Max.Z;
            }
            else
            {
                // Unused lane: a zero box. It could pass the slab test, so traversal masks lanes by the child count.
                for (int a = 0; a < 6; a++) _nodeBounds[bo + a * 8 + j] = 0f;
                _nodeChildren[w * 8 + j] = 0;
            }
        }
        for (int j = 0; j < kc; j++)
        {
            ref readonly var k = ref nodes[kids[j]];
            _nodeChildren[w * 8 + j] = k.Count > 0 ? EncodeLeaf(k.Start, k.Count) : Collapse(nodes, kids[j], ref count);
        }
        return w;
    }

    /// <summary>
    /// Half the surface area of a box. The surface area heuristic (SAH) only compares areas, so the factor of 2 is
    /// dropped; the area is proportional to the chance that a random ray passing the parent also passes this box.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float HalfArea(Vector3 min, Vector3 max)
    {
        var d = Vector3.Max(max - min, Vector3.Zero);
        return d.X * d.Y + d.Y * d.Z + d.Z * d.X;
    }

    /// <summary>Per-ray constants for the slab and watertight triangle tests.</summary>
    private struct RayPrep
    {
        public Vector256<float> Ox, Oy, Oz, Ix, Iy, Iz;
        public int NearX, NearY, NearZ;
        public int Kx, Ky, Kz;
        public float Sx, Sy, Sz;
        public float OKx, OKy, OKz;

        public RayPrep(Vector3 o, Vector3 d)
        {
            // Avoid infinities (and 0 * inf = NaN in the slab test) for axis-parallel rays: clamp |d| to 1e-12,
            // keeping its sign.
            static float SafeInv(float v) => 1f / (MathF.Abs(v) < 1e-12f ? MathF.CopySign(1e-12f, v) : v);
            float ix = SafeInv(d.X), iy = SafeInv(d.Y), iz = SafeInv(d.Z);
            Ox = Vector256.Create(o.X); Oy = Vector256.Create(o.Y); Oz = Vector256.Create(o.Z);
            Ix = Vector256.Create(ix); Iy = Vector256.Create(iy); Iz = Vector256.Create(iz);
            // Offsets into a node's SoA bounds of the plane the ray meets first on each axis: the min plane (X 0, Y
            // 16, Z 32) for a positive direction, otherwise the max plane (8 / 24 / 40). XOR 8 gives the other plane
            // of the same axis.
            NearX = ix >= 0 ? 0 : 8; NearY = iy >= 0 ? 16 : 24; NearZ = iz >= 0 ? 32 : 40;

            // Woop et al. set-up: Kz is the axis of largest |direction|, Kx and Ky follow it cyclically, swapped when
            // the ray direction along Kz is negative, so the triangle's winding (and so the sign of the edge tests)
            // is preserved. Sx, Sy, Sz shear and scale space so the ray becomes the +Z axis from the origin; the
            // triangle test then works in 2D.
            float ax = MathF.Abs(d.X), ay = MathF.Abs(d.Y), az = MathF.Abs(d.Z);
            Kz = ax > ay ? (ax > az ? 0 : 2) : (ay > az ? 1 : 2);
            Kx = Kz == 2 ? 0 : Kz + 1;
            Ky = Kx == 2 ? 0 : Kx + 1;
            float dz = Kz == 0 ? d.X : Kz == 1 ? d.Y : d.Z;
            if (dz < 0) (Kx, Ky) = (Ky, Kx);
            float dx = Kx == 0 ? d.X : Kx == 1 ? d.Y : d.Z;
            float dy = Ky == 0 ? d.X : Ky == 1 ? d.Y : d.Z;
            Sz = 1f / dz; Sx = dx * Sz; Sy = dy * Sz;
            OKx = Kx == 0 ? o.X : Kx == 1 ? o.Y : o.Z;
            OKy = Ky == 0 ? o.X : Ky == 1 ? o.Y : o.Z;
            OKz = Kz == 0 ? o.X : Kz == 1 ? o.Y : o.Z;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint SlabTest(ref float nb, int baseOffset, in RayPrep r, Vector256<float> tMin, Vector256<float> tMax, out Vector256<float> tNear)
    {
        // Slab test for all 8 children at once: the parametric distance at which the ray crosses each child's near
        // and far plane on every axis. The ray is inside the box between the latest near crossing and the earliest
        // far crossing.
        var tx0 = (Vector256.LoadUnsafe(ref nb, (nuint)(baseOffset + r.NearX)) - r.Ox) * r.Ix;
        var tx1 = (Vector256.LoadUnsafe(ref nb, (nuint)(baseOffset + (r.NearX ^ 8))) - r.Ox) * r.Ix;
        var ty0 = (Vector256.LoadUnsafe(ref nb, (nuint)(baseOffset + r.NearY)) - r.Oy) * r.Iy;
        var ty1 = (Vector256.LoadUnsafe(ref nb, (nuint)(baseOffset + (r.NearY ^ 8))) - r.Oy) * r.Iy;
        var tz0 = (Vector256.LoadUnsafe(ref nb, (nuint)(baseOffset + r.NearZ)) - r.Oz) * r.Iz;
        var tz1 = (Vector256.LoadUnsafe(ref nb, (nuint)(baseOffset + (r.NearZ ^ 8))) - r.Oz) * r.Iz;
        tNear = Vector256.Max(Vector256.Max(tx0, ty0), Vector256.Max(tz0, tMin));
        var tFar = Vector256.Min(Vector256.Min(tx1, ty1), Vector256.Min(tz1, tMax)) * Vector256.Create(RobustScale);
        // One bit per lane, set where the interval is non-empty (box hit within [tMin, tMax]).
        return Vector256.LessThanOrEqual(tNear, tFar).ExtractMostSignificantBits();
    }

    /// <summary>
    /// Watertight ray/triangle test. On success returns the hit distance and the barycentric weights of v1 and v2.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IntersectTriangle(ref float tri, in RayPrep r, float tMax, out float t, out float b1, out float b2)
    {
        t = b1 = b2 = 0;
        // Vertices relative to the ray origin, sheared so the ray runs along +Z; only the 2D (x, y) positions matter
        // for the inside test and the z values for the hit distance.
        float oKx = r.OKx, oKy = r.OKy, oKz = r.OKz;
        float az = Unsafe.Add(ref tri, r.Kz) - oKz, bz = Unsafe.Add(ref tri, 3 + r.Kz) - oKz, cz = Unsafe.Add(ref tri, 6 + r.Kz) - oKz;
        float ax = Unsafe.Add(ref tri, r.Kx) - oKx - r.Sx * az;
        float ay = Unsafe.Add(ref tri, r.Ky) - oKy - r.Sy * az;
        float bx = Unsafe.Add(ref tri, 3 + r.Kx) - oKx - r.Sx * bz;
        float by = Unsafe.Add(ref tri, 3 + r.Ky) - oKy - r.Sy * bz;
        float cx = Unsafe.Add(ref tri, 6 + r.Kx) - oKx - r.Sx * cz;
        float cy = Unsafe.Add(ref tri, 6 + r.Ky) - oKy - r.Sy * cz;
        // u, v, w: 2D edge functions (twice the signed area of the sub-triangle opposite each vertex). The ray passes
        // inside when all three have the same sign; they are also the unnormalised barycentric weights of v0, v1, v2.
        float u = cx * by - cy * bx;
        float v = ax * cy - ay * cx;
        float w = bx * ay - by * ax;
        // An exact zero means the ray hits an edge or vertex; recompute in double so the test is exact there and a
        // ray can never slip through the crack between two triangles that share the edge.
        if (u == 0f || v == 0f || w == 0f)
        {
            u = (float)((double)cx * by - (double)cy * bx);
            v = (float)((double)ax * cy - (double)ay * cx);
            w = (float)((double)bx * ay - (double)by * ax);
        }
        if ((u < 0 || v < 0 || w < 0) && (u > 0 || v > 0 || w > 0)) return false;
        float det = u + v + w;
        if (det == 0f) return false;
        // Hit distance scaled by det; compared against tMax * det to avoid a division until the hit is accepted.
        float tt = u * (r.Sz * az) + v * (r.Sz * bz) + w * (r.Sz * cz);
        // A negative det means the triangle is seen with the opposite winding (from its other side): flip all signs
        // so the range tests below work for both sides.
        if (det < 0) { tt = -tt; det = -det; u = -u; v = -v; w = -w; }
        if (tt <= 0f || tt >= tMax * det) return false;
        float inv = 1f / det;
        t = tt * inv; b1 = v * inv; b2 = w * inv;
        return true;
    }

    /// <summary>True if triangle <paramref name="i"/> is excluded by <paramref name="exclude"/> or is one-sided and the ray hits its back.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool Culled(int i, Vector3 dir, byte exclude)
    {
        if (exclude != 0 && _flags != null && (_flags[i] & exclude) != 0) return true;
        var cn = _cullNormals;
        if (cn == null) return false;
        // Moving along the normal (dot > 0) means the ray arrives from behind the triangle.
        return cn[3 * i] * dir.X + cn[3 * i + 1] * dir.Y + cn[3 * i + 2] * dir.Z > 0f;
    }

    /// <summary>The 8-wide nodes as stored (SoA bounds, encoded children, child counts), for the GPU tracer's copy.</summary>
    internal (float[] Bounds, int[] Children, int[] ChildCount, int Count) Nodes => (_nodeBounds, _nodeChildren, _nodeChildCount, _nodeCount);

    /// <summary>Leaf-ordered triangle <paramref name="i"/> is hit from its front side only (and has a non-degenerate normal).</summary>
    internal bool IsOneSided(int i) =>
        _cullNormals != null && (_cullNormals[3 * i] != 0f || _cullNormals[3 * i + 1] != 0f || _cullNormals[3 * i + 2] != 0f);

    /// <summary>Leaf-ordered flags of triangle <paramref name="i"/> (0 when no flags were supplied).</summary>
    public byte FlagsOf(int i) => _flags == null ? (byte)0 : _flags[i];

    /// <summary>Triangles with this flag are alpha tested through <see cref="Coverage"/>.</summary>
    public const byte FlagAlphaTested = 4;

    /// <summary>
    /// Coverage (0..1) of an alpha-tested triangle at barycentrics (b1, b2): 1 = solid, 0 = cut out, between = partial
    /// (blended surfaces). Closest-hit queries accept partial hits stochastically; shadow queries attenuate by it.
    /// </summary>
    public Func<int, float, float, float>? Coverage { get; set; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool AlphaTested(int i) => _flags != null && (_flags[i] & FlagAlphaTested) != 0 && Coverage != null;

    /// <summary>Deterministic per (triangle, ray) number in [0, 1) for stochastic transparency.</summary>
    private static float Hash01(int prim, Vector3 o, Vector3 d)
    {
        // Large odd multipliers mix the bit patterns of the triangle index and the ray; the shift/multiply tail is
        // the "lowbias32" integer hash finaliser. The top 24 bits become a float in [0, 1). Being deterministic, the
        // same ray makes the same cut-out decision every time it meets the triangle.
        uint h = (uint)prim * 0x9E3779B1u;
        h ^= BitConverter.SingleToUInt32Bits(o.X) * 0x85EBCA6Bu;
        h ^= BitConverter.SingleToUInt32Bits(o.Y) * 0xC2B2AE35u;
        h ^= BitConverter.SingleToUInt32Bits(o.Z) * 0x27D4EB2Fu;
        h ^= BitConverter.SingleToUInt32Bits(d.X) * 0x165667B1u;
        h ^= BitConverter.SingleToUInt32Bits(d.Y) * 0xD3A2646Cu;
        h ^= BitConverter.SingleToUInt32Bits(d.Z) * 0xFD7046C5u;
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return (h >> 8) * (1f / 16777216f);
    }

    /// <summary>
    /// Closest-hit query on (0, <paramref name="tMax"/>). On hit, <paramref name="tMax"/> is reduced to the hit distance,
    /// <paramref name="prim"/> is the leaf-ordered triangle index and (b1, b2) the barycentrics of vertices 1 and 2.
    /// Triangles whose flags intersect <paramref name="exclude"/> are ignored.
    /// </summary>
    public bool Intersect(Vector3 origin, Vector3 dir, ref float tMax, out int prim, out float b1, out float b2, byte exclude = 0)
    {
        prim = -1; b1 = b2 = 0;
        if (TriangleCount == 0) return false;
        var r = new RayPrep(origin, dir);
        Span<int> stack = stackalloc int[StackSize];
        Span<float> stackT = stackalloc float[StackSize];
        Span<float> laneT = stackalloc float[8];
        Span<int> order = stackalloc int[8];
        ref float nb = ref MemoryMarshal.GetArrayDataReference(_nodeBounds);
        ref int nc = ref MemoryMarshal.GetArrayDataReference(_nodeChildren);
        ref int ncount = ref MemoryMarshal.GetArrayDataReference(_nodeChildCount);
        ref float verts = ref MemoryMarshal.GetArrayDataReference(Vertices);
        var tMinV = Vector256<float>.Zero;
        int sp = 0;
        // Each stack entry carries the near distance its box was entered at, so entries behind a closer hit found
        // since they were pushed are skipped without retesting their box.
        stack[sp] = 0; stackT[sp] = 0; sp++;
        while (sp > 0)
        {
            sp--;
            if (stackT[sp] > tMax) continue;
            int node = stack[sp];
            if (node < 0)
            {
                int v = ~node, start = v >> 3, cnt = (v & 7) + 1;
                for (int i = start; i < start + cnt; i++)
                {
                    if (IntersectTriangle(ref Unsafe.Add(ref verts, i * 9), r, tMax, out var t, out var u1, out var u2) && !Culled(i, dir, exclude))
                    {
                        if (AlphaTested(i))
                        {
                            float a = Coverage!(i, u1, u2);
                            // Partial coverage is stochastic transparency: the hit is kept with probability a, which
                            // averages to a blend.
                            if (a <= 0f || (a < 1f && Hash01(i, origin, dir) >= a)) continue;
                        }
                        tMax = t; prim = i; b1 = u1; b2 = u2;
                    }
                }
                continue;
            }
            // Box test of all children; the mask keeps only lanes that exist in this node.
            uint mask = SlabTest(ref nb, node * NodeFloats, r, tMinV, Vector256.Create(tMax), out var tNear)
                        & ((1u << Unsafe.Add(ref ncount, node)) - 1u);
            if (mask == 0) continue;
            ref int kids = ref Unsafe.Add(ref nc, node * 8);
            // Only one child hit: push it without sorting.
            if ((mask & (mask - 1)) == 0)
            {
                int lane = BitOperations.TrailingZeroCount(mask);
                stack[sp] = Unsafe.Add(ref kids, lane); stackT[sp] = tNear.GetElement(lane); sp++;
                continue;
            }
            tNear.StoreUnsafe(ref MemoryMarshal.GetReference(laneT));
            int n = 0;
            while (mask != 0)
            {
                int lane = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                // Insertion sort by descending distance so the nearest child ends on top of the stack.
                float d = laneT[lane];
                int j = n++;
                while (j > 0 && laneT[order[j - 1]] < d) { order[j] = order[j - 1]; j--; }
                order[j] = lane;
            }
            if (sp + n > StackSize) throw new InvalidOperationException("BVH traversal stack overflow.");
            for (int i = 0; i < n; i++) { stack[sp] = Unsafe.Add(ref kids, order[i]); stackT[sp] = laneT[order[i]]; sp++; }
        }
        return prim >= 0;
    }

    /// <summary>
    /// Any-hit query on (0, <paramref name="tMax"/>). Triangles whose material has a non-zero entry in
    /// <paramref name="materialTransmittance"/> do not block the ray but multiply <paramref name="transmittance"/>.
    /// Returns true when the segment is fully blocked.
    /// </summary>
    public bool Occluded(Vector3 origin, Vector3 dir, float tMax, int[]? triangleMaterial, Vector3[]? materialTransmittance, ref Vector3 transmittance, byte exclude = 0)
    {
        if (TriangleCount == 0) return false;
        var r = new RayPrep(origin, dir);
        Span<int> stack = stackalloc int[StackSize];
        ref float nb = ref MemoryMarshal.GetArrayDataReference(_nodeBounds);
        ref int nc = ref MemoryMarshal.GetArrayDataReference(_nodeChildren);
        ref int ncount = ref MemoryMarshal.GetArrayDataReference(_nodeChildCount);
        ref float verts = ref MemoryMarshal.GetArrayDataReference(Vertices);
        var tMinV = Vector256<float>.Zero;
        var tMaxV = Vector256.Create(tMax);
        int sp = 0;
        stack[sp++] = 0;
        while (sp > 0)
        {
            int node = stack[--sp];
            if (node < 0)
            {
                int v = ~node, start = v >> 3, cnt = (v & 7) + 1;
                for (int i = start; i < start + cnt; i++)
                {
                    if (!IntersectTriangle(ref Unsafe.Add(ref verts, i * 9), r, tMax, out _, out var a1, out var a2) || Culled(i, dir, exclude)) continue;
                    if (AlphaTested(i))
                    {
                        float a = Coverage!(i, a1, a2);
                        if (a <= 0f) continue;
                        if (a < 1f)
                        {
                            // Partially covered: pass the fraction (1 - a) and keep looking for blockers.
                            transmittance *= 1f - a;
                            if (MathF.Max(transmittance.X, MathF.Max(transmittance.Y, transmittance.Z)) < 1e-4f) return true;
                            continue;
                        }
                    }
                    // No transmittance table: every hit blocks. A material with zero transmittance blocks; a clear
                    // one (glass, for instance) tints the shadow by its colour. Each triangle sits in one leaf, so it
                    // is counted once.
                    if (materialTransmittance == null || triangleMaterial == null) return true;
                    var tr = materialTransmittance[triangleMaterial[i]];
                    if (tr == Vector3.Zero) return true;
                    transmittance *= tr;
                    if (MathF.Max(transmittance.X, MathF.Max(transmittance.Y, transmittance.Z)) < 1e-4f) return true;
                }
                continue;
            }
            // Shadow rays need any blocker, not the nearest one: children are pushed unsorted and the search
            // stops at the first opaque hit.
            uint mask = SlabTest(ref nb, node * NodeFloats, r, tMinV, tMaxV, out _) & ((1u << Unsafe.Add(ref ncount, node)) - 1u);
            if (sp + 8 > StackSize) throw new InvalidOperationException("BVH traversal stack overflow.");
            ref int kids = ref Unsafe.Add(ref nc, node * 8);
            while (mask != 0)
            {
                int lane = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                stack[sp++] = Unsafe.Add(ref kids, lane);
            }
        }
        return false;
    }

    /// <summary>Recursive binned-SAH binary tree builder (internal to the BVH construction).</summary>
    private sealed class BinaryBuilder
    {
        public struct BNode
        {
            public Vector3 Min, Max;
            public int Left, Right;   // inner node children
            public int Start, Count;  // leaf range (Count > 0)
        }

        private readonly Vector3[] _min, _max, _cen;
        public readonly int[] Indices;
        public readonly BNode[] Nodes;
        private int _nodeCount;
        private int _innerCount;
        public int InnerNodeCount => _innerCount;

        public BinaryBuilder(float[] v, int n)
        {
            _min = new Vector3[n]; _max = new Vector3[n]; _cen = new Vector3[n];
            Indices = new int[n];
            // Per-triangle box, box min/max and centroid, filled in parallel blocks of 4096 triangles.
            Parallel.For(0, (n + 4095) / 4096, block =>
            {
                int end = Math.Min(n, (block + 1) * 4096);
                for (int i = block * 4096; i < end; i++)
                {
                    var a = new Vector3(v[9 * i], v[9 * i + 1], v[9 * i + 2]);
                    var b = new Vector3(v[9 * i + 3], v[9 * i + 4], v[9 * i + 5]);
                    var c = new Vector3(v[9 * i + 6], v[9 * i + 7], v[9 * i + 8]);
                    var mn = Vector3.Min(a, Vector3.Min(b, c));
                    var mx = Vector3.Max(a, Vector3.Max(b, c));
                    _min[i] = mn; _max[i] = mx; _cen[i] = (mn + mx) * 0.5f;
                    Indices[i] = i;
                }
            });
            // A binary tree with n leaves has at most 2n - 1 nodes, so this never overflows.
            Nodes = new BNode[Math.Max(1, 2 * n - 1)];
        }

        public void Build()
        {
            _nodeCount = 1;
            BuildNode(0, 0, Indices.Length, 0, new Bins());
        }

        // Reserves two consecutive slots (left and right child); atomic as subtrees build on several threads.
        private int AllocPair() => Interlocked.Add(ref _nodeCount, 2) - 2;

        /// <summary>Scratch bin storage, one per building thread.</summary>
        private sealed class Bins
        {
            public readonly Vector3[] Min = new Vector3[3 * BinCount], Max = new Vector3[3 * BinCount];
            public readonly int[] Count = new int[3 * BinCount];
            public readonly float[] RightArea = new float[BinCount];
            public readonly int[] RightCount = new int[BinCount];
        }

        /// <summary>
        /// Builds the node for the leaf-ordered index range [start, end): finds its bounds, picks a split and
        /// recurses. The split candidates are the 31 bin boundaries on each axis; the chosen one minimises the SAH
        /// cost area(left)·count(left) + area(right)·count(right).
        /// </summary>
        private void BuildNode(int nodeIndex, int start, int end, int depth, Bins bins)
        {
            int n = end - start;
            var bmin = new Vector3(float.MaxValue); var bmax = new Vector3(float.MinValue);
            var cmin = new Vector3(float.MaxValue); var cmax = new Vector3(float.MinValue);
            for (int i = start; i < end; i++)
            {
                int p = Indices[i];
                bmin = Vector3.Min(bmin, _min[p]); bmax = Vector3.Max(bmax, _max[p]);
                cmin = Vector3.Min(cmin, _cen[p]); cmax = Vector3.Max(cmax, _cen[p]);
            }
            ref var node = ref Nodes[nodeIndex];
            node.Min = bmin; node.Max = bmax;

            if (n == 1) { MakeLeaf(ref node, start, n); return; }

            int bestAxis = -1, bestBin = -1;
            float bestCost = float.MaxValue;
            var ext = cmax - cmin;
            if (depth < MaxSahDepth)
            {
                // Bin by centroid: 32 equal slices of the centroid range per axis, each bin tracking a count and a
                // bounding box. 0.99999 keeps the largest centroid in bin 31 instead of 32.
                Array.Clear(bins.Count);
                for (int k = 0; k < 3 * BinCount; k++) { bins.Min[k] = new Vector3(float.MaxValue); bins.Max[k] = new Vector3(float.MinValue); }
                var scale = new Vector3(
                    ext.X > 0 ? BinCount * 0.99999f / ext.X : 0f,
                    ext.Y > 0 ? BinCount * 0.99999f / ext.Y : 0f,
                    ext.Z > 0 ? BinCount * 0.99999f / ext.Z : 0f);
                for (int i = start; i < end; i++)
                {
                    int p = Indices[i];
                    var b = (_cen[p] - cmin) * scale;
                    int bx = Math.Min((int)b.X, BinCount - 1), by = BinCount + Math.Min((int)b.Y, BinCount - 1), bz = 2 * BinCount + Math.Min((int)b.Z, BinCount - 1);
                    var mn = _min[p]; var mx = _max[p];
                    bins.Count[bx]++; bins.Min[bx] = Vector3.Min(bins.Min[bx], mn); bins.Max[bx] = Vector3.Max(bins.Max[bx], mx);
                    bins.Count[by]++; bins.Min[by] = Vector3.Min(bins.Min[by], mn); bins.Max[by] = Vector3.Max(bins.Max[by], mx);
                    bins.Count[bz]++; bins.Min[bz] = Vector3.Min(bins.Min[bz], mn); bins.Max[bz] = Vector3.Max(bins.Max[bz], mx);
                }
                for (int axis = 0; axis < 3; axis++)
                {
                    if ((axis == 0 ? ext.X : axis == 1 ? ext.Y : ext.Z) <= 0) continue;
                    int o = axis * BinCount;
                    // Sweep from the right: RightArea[k] and RightCount[k] describe the union of bins k..31.
                    var rmn = new Vector3(float.MaxValue); var rmx = new Vector3(float.MinValue); int rc = 0;
                    for (int k = BinCount - 1; k > 0; k--)
                    {
                        rmn = Vector3.Min(rmn, bins.Min[o + k]); rmx = Vector3.Max(rmx, bins.Max[o + k]); rc += bins.Count[o + k];
                        bins.RightArea[k] = rc > 0 ? HalfArea(rmn, rmx) : 0; bins.RightCount[k] = rc;
                    }
                    // Sweep from the left; a split after bin k puts bins 0..k on the left and k+1..31 on the right.
                    var lmn = new Vector3(float.MaxValue); var lmx = new Vector3(float.MinValue); int lc = 0;
                    for (int k = 0; k < BinCount - 1; k++)
                    {
                        lmn = Vector3.Min(lmn, bins.Min[o + k]); lmx = Vector3.Max(lmx, bins.Max[o + k]); lc += bins.Count[o + k];
                        int rcount = bins.RightCount[k + 1];
                        if (lc == 0 || rcount == 0) continue;
                        float cost = HalfArea(lmn, lmx) * lc + bins.RightArea[k + 1] * rcount;
                        if (cost < bestCost) { bestCost = cost; bestAxis = axis; bestBin = k; }
                    }
                }
            }

            int mid;
            float parentArea = HalfArea(bmin, bmax);
            if (bestAxis >= 0)
            {
                // SAH with traversal cost 1 and intersection cost 1 (relative to the parent's area).
                float splitCost = 1f + (parentArea > 0 ? bestCost / parentArea : n);
                if (n <= MaxLeafSize && splitCost >= n) { MakeLeaf(ref node, start, n); return; }
                float cminA = bestAxis == 0 ? cmin.X : bestAxis == 1 ? cmin.Y : cmin.Z;
                float scaleA = BinCount * 0.99999f / (bestAxis == 0 ? ext.X : bestAxis == 1 ? ext.Y : ext.Z);
                // In-place partition: triangles whose centroid falls in bins 0..bestBin go left. The bin index is
                // recomputed with the same arithmetic as the binning so both agree exactly.
                int lo = start, hi = end - 1;
                while (lo <= hi)
                {
                    var c = _cen[Indices[lo]];
                    float ca = bestAxis == 0 ? c.X : bestAxis == 1 ? c.Y : c.Z;
                    if (Math.Min((int)((ca - cminA) * scaleA), BinCount - 1) <= bestBin) lo++;
                    else { (Indices[lo], Indices[hi]) = (Indices[hi], Indices[lo]); hi--; }
                }
                mid = lo;
                // Should not happen after a valid SAH split, but guards against an empty side from float edge cases.
                if (mid == start || mid == end) mid = start + n / 2;
            }
            else
            {
                if (n <= MaxLeafSize) { MakeLeaf(ref node, start, n); return; }
                // Degenerate centroids or depth limit: split at the median along the widest centroid axis.
                int axis = ext.X >= ext.Y && ext.X >= ext.Z ? 0 : ext.Y >= ext.Z ? 1 : 2;
                mid = start + n / 2;
                if (ext.X + ext.Y + ext.Z > 0)
                {
                    var keys = new float[n];
                    var items = new int[n];
                    for (int i = 0; i < n; i++) { items[i] = Indices[start + i]; var c = _cen[items[i]]; keys[i] = axis == 0 ? c.X : axis == 1 ? c.Y : c.Z; }
                    Array.Sort(keys, items);
                    Array.Copy(items, 0, Indices, start, n);
                }
            }

            int left = AllocPair();
            node.Left = left; node.Right = left + 1; node.Count = 0;
            Interlocked.Increment(ref _innerCount);
            // The left half reuses this thread's bins (the parent is done with them); the right half gets its own.
            if (n > ParallelThreshold)
            {
                Parallel.Invoke(
                    () => BuildNode(left, start, mid, depth + 1, bins),
                    () => BuildNode(left + 1, mid, end, depth + 1, new Bins()));
            }
            else
            {
                BuildNode(left, start, mid, depth + 1, bins);
                BuildNode(left + 1, mid, end, depth + 1, bins);
            }
        }

        private static void MakeLeaf(ref BNode node, int start, int count)
        {
            node.Start = start; node.Count = count; node.Left = node.Right = -1;
        }
    }
}
