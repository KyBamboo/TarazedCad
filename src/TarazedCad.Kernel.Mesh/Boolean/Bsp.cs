using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>Convex polygon with a supporting plane and the (operation-global) id of the face it came from.</summary>
internal sealed class BPoly
{
    /// <summary>Vertices, counter-clockwise seen from the side N points to (outside).</summary>
    public Vec3d[] V;
    /// <summary>Unit plane normal.</summary>
    public Vec3d N;
    /// <summary>Plane offset: N · p = W for points p on the plane.</summary>
    public double W;
    public int Face;

    public BPoly(Vec3d[] v, Vec3d n, double w, int face) { V = v; N = n; W = w; Face = face; }

    /// <summary>Turns the polygon to face the other way (reversed winding, negated plane).</summary>
    public void Flip()
    {
        Array.Reverse(V);
        N = -N; W = -W;
    }
}

/// <summary>
/// csg.js-style BSP tree (Evan Wallace's algorithm) with an absolute plane tolerance. Coplanar polygons facing the
/// same way as the splitting plane count as "front" (outside), opposite-facing ones as "back" (inside), which removes
/// duplicated coplanar faces during union/intersection. Split points are computed canonically per edge so the two
/// polygons sharing an edge always create bit-identical vertices.
/// </summary>
/// <remarks>
/// A BSP (binary space partition) tree cuts space recursively with planes. Each node takes the
/// plane of one of its polygons, keeps the polygons lying in that plane, and sends the rest to
/// a front child (the side the normal points to, outside the solid) or a back child (inside),
/// splitting polygons that straddle the plane. For a closed surface the tree then answers "is
/// this point inside?": follow the planes down, and ending in an empty back slot means inside.
/// </remarks>
internal sealed class BNode
{
    // Classification bits: Front | Back = Spanning, so OR-ing the vertex classes gives the polygon's class.
    private const int Coplanar = 0, Front = 1, Back = 2, Spanning = 3;
    private readonly double _eps;
    private Vec3d _pn; private double _pw; private bool _hasPlane;
    private BNode? _front, _back;
    private readonly List<BPoly> _polys = new();

    public BNode(double eps) { _eps = eps; }

    /// <summary>
    /// Adds polygons to the tree. A node without a plane takes the first polygon's plane; polygons coplanar with a
    /// node's plane (either facing) stay in that node, the others descend into the front or back child.
    /// </summary>
    public void Build(List<BPoly> polygons)
    {
        // Iterative build: explicit work stack avoids deep recursion for degenerate (convex) inputs.
        var stack = new Stack<(BNode node, List<BPoly> list)>();
        if (polygons.Count > 0) stack.Push((this, polygons));
        while (stack.Count > 0)
        {
            var (node, list) = stack.Pop();
            if (list.Count == 0) continue;
            if (!node._hasPlane) { node._pn = list[0].N; node._pw = list[0].W; node._hasPlane = true; }
            List<BPoly>? front = null, back = null;
            foreach (var p in list)
                Split(p, node._pn, node._pw, node._eps, node._polys, node._polys, ref front, ref back);
            if (front is { Count: > 0 }) { node._front ??= new BNode(node._eps); stack.Push((node._front, front)); }
            if (back is { Count: > 0 }) { node._back ??= new BNode(node._eps); stack.Push((node._back, back)); }
        }
    }

    /// <summary>Turns the tree's solid inside out: flips every
    /// polygon and plane and swaps front and back children.</summary>
    public void Invert()
    {
        var stack = new Stack<BNode>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            foreach (var p in n._polys) p.Flip();
            n._pn = -n._pn; n._pw = -n._pw;
            (n._front, n._back) = (n._back, n._front);
            if (n._front != null) stack.Push(n._front);
            if (n._back != null) stack.Push(n._back);
        }
    }

    /// <summary>Removes the parts of <paramref name="polys"/> that lie inside this tree's solid.</summary>
    public List<BPoly> ClipPolygons(List<BPoly> polys)
    {
        if (!_hasPlane) return new List<BPoly>(polys);
        List<BPoly>? front = null, back = null;
        var cf = new List<BPoly>(); var cb = new List<BPoly>();
        foreach (var p in polys)
            Split(p, _pn, _pw, _eps, cf, cb, ref front, ref back);
        // csg.js: coplanar-front joins front, coplanar-back joins back.
        if (cf.Count > 0) (front ??= new List<BPoly>()).AddRange(cf);
        if (cb.Count > 0) (back ??= new List<BPoly>()).AddRange(cb);
        // Front pieces with no front child are in open space outside the solid: kept.
        // Back pieces with no back child are inside the solid: discarded. Otherwise
        // recurse into the child (this recursion is why booleans run on a large stack).
        List<BPoly> rf = front == null ? new List<BPoly>() : _front != null ? _front.ClipPolygons(front) : front;
        List<BPoly> rb = back == null || _back == null ? new List<BPoly>() : _back.ClipPolygons(back);
        if (rb.Count == 0) return rf;
        rf.AddRange(rb);
        return rf;
    }

    /// <summary>Removes every polygon of this tree that lies inside <paramref name="bsp"/>.</summary>
    public void ClipTo(BNode bsp)
    {
        var stack = new Stack<BNode>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n._polys.Count > 0)
            {
                var clipped = bsp.ClipPolygons(n._polys);
                n._polys.Clear(); n._polys.AddRange(clipped);
            }
            if (n._front != null) stack.Push(n._front);
            if (n._back != null) stack.Push(n._back);
        }
    }

    /// <summary>Every polygon stored in the tree.</summary>
    public List<BPoly> AllPolygons()
    {
        var res = new List<BPoly>();
        // Pre-order with stack; order is deterministic (front pushed last => visited first).
        var stack = new Stack<BNode>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            res.AddRange(n._polys);
            if (n._back != null) stack.Push(n._back);
            if (n._front != null) stack.Push(n._front);
        }
        return res;
    }

    // ------------------------------------------------------------------ splitting

    /// <summary>Lexicographic (x, then y, then z) order, used to put an edge's end points in a fixed order.</summary>
    private static int Compare(Vec3d a, Vec3d b)
    {
        int c = a.X.CompareTo(b.X); if (c != 0) return c;
        c = a.Y.CompareTo(b.Y); if (c != 0) return c;
        return a.Z.CompareTo(b.Z);
    }

    /// <summary>
    /// Point where edge vi–vj crosses the plane, always interpolated from the lexicographically smaller end point so
    /// that the two polygons sharing the edge (which traverse it in opposite directions) get the same bits.
    /// </summary>
    private static Vec3d Intersect(Vec3d vi, Vec3d vj, Vec3d pn, double pw)
    {
        bool swap = Compare(vi, vj) > 0;
        var a = swap ? vj : vi; var b = swap ? vi : vj;
        double da = Vec3d.Dot(pn, a) - pw, db = Vec3d.Dot(pn, b) - pw;
        double t = da / (da - db);
        return new Vec3d(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
    }

    /// <summary>
    /// Classifies a polygon against the plane (pn, pw), each vertex being front, back or on the plane within
    /// <paramref name="eps"/>: coplanar polygons go to the coplanar list matching their facing, one-sided ones
    /// to front or back, and spanning ones are cut in two. The pieces keep the original plane and face id.
    /// </summary>
    private static void Split(BPoly poly, Vec3d pn, double pw, double eps,
                              List<BPoly> coplanarFront, List<BPoly> coplanarBack,
                              ref List<BPoly>? front, ref List<BPoly>? back)
    {
        var v = poly.V;
        int n = v.Length;
        int type = 0;
        Span<int> types = n <= 32 ? stackalloc int[n] : new int[n];
        for (int i = 0; i < n; i++)
        {
            double t = pn.X * v[i].X + pn.Y * v[i].Y + pn.Z * v[i].Z - pw;
            int ty = t < -eps ? Back : t > eps ? Front : Coplanar;
            type |= ty; types[i] = ty;
        }
        switch (type)
        {
            case Coplanar:
                (Vec3d.Dot(pn, poly.N) > 0 ? coplanarFront : coplanarBack).Add(poly);
                break;
            case Front: (front ??= new List<BPoly>()).Add(poly); break;
            case Back: (back ??= new List<BPoly>()).Add(poly); break;
            default:
                {
                    // Walk the edges: a vertex goes to the side(s) it is on (on-plane vertices to both), and an edge
                    // running from front to back adds its crossing point to both pieces.
                    var f = new List<Vec3d>(n + 2); var b = new List<Vec3d>(n + 2);
                    for (int i = 0; i < n; i++)
                    {
                        int j = (i + 1) % n;
                        int ti = types[i], tj = types[j];
                        var vi = v[i]; var vj = v[j];
                        if (ti != Back) f.Add(vi);
                        if (ti != Front) b.Add(vi);
                        if ((ti | tj) == Spanning)
                        {
                            var x = Intersect(vi, vj, pn, pw);
                            f.Add(x); b.Add(x);
                        }
                    }
                    if (f.Count >= 3) (front ??= new List<BPoly>()).Add(new BPoly(f.ToArray(), poly.N, poly.W, poly.Face));
                    if (b.Count >= 3) (back ??= new List<BPoly>()).Add(new BPoly(b.ToArray(), poly.N, poly.W, poly.Face));
                    break;
                }
        }
    }
}
