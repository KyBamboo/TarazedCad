using TarazedCad.Mathematics;

namespace TarazedCad.Geometry;

/// <summary>The nearest two points of two things: how far apart, where on each, and which piece of each (the tag it was added with).</summary>
public readonly record struct ClosestPair(double Distance, Vec3d OnA, Vec3d OnB, int TagA, int TagB);

/// <summary>
/// A thing to measure to, as pieces: points, straight segments and triangles (a sketch point, an edge's display
/// line, a face's or a whole body's triangles). <see cref="Closest(ProximitySet, ProximitySet)"/> finds the nearest
/// two points of two such things, exactly for the pieces as given: not corner to corner, but wherever on a segment
/// or inside a triangle the nearest place is, and 0 where one passes through the other.
/// </summary>
/// <remarks>
/// The pieces are sorted into a tree of boxes once (each box halved along its longest side until four pieces or fewer
/// are left). Two things are then compared box against box: a pair of boxes further apart than the nearest pair of
/// pieces found so far is not looked into. A body's sixty thousand triangles against another's is a few thousand
/// piece-to-piece distances, not three and a half thousand million.
/// </remarks>
public sealed class ProximitySet
{
    private readonly List<Vec3d> _a = new(), _b = new(), _c = new();
    // How many corners the piece has: 1 a point, 2 a segment, 3 a triangle.
    private readonly List<byte> _corners = new();
    private readonly List<int> _tag = new();

    // The tree: for each node its box, its two children (or -1) and the run of pieces it holds (leaves only).
    private int[] _order = Array.Empty<int>();
    private readonly List<Box3d> _box = new();
    private readonly List<int> _left = new(), _right = new(), _from = new(), _count = new();
    private bool _built;

    public int Count => _corners.Count;
    public Box3d Bounds { get { Build(); return _box.Count > 0 ? _box[0] : Box3d.Empty; } }

    public void AddPoint(Vec3d p, int tag = 0) { _a.Add(p); _b.Add(p); _c.Add(p); _corners.Add(1); _tag.Add(tag); _built = false; }
    public void AddSegment(Vec3d a, Vec3d b, int tag = 0) { _a.Add(a); _b.Add(b); _c.Add(b); _corners.Add(2); _tag.Add(tag); _built = false; }
    public void AddTriangle(Vec3d a, Vec3d b, Vec3d c, int tag = 0) { _a.Add(a); _b.Add(b); _c.Add(c); _corners.Add(3); _tag.Add(tag); _built = false; }

    /// <summary>A line of points as segments (a single point as a point).</summary>
    public void AddPolyline(IReadOnlyList<Vec3d> points, int tag = 0)
    {
        if (points.Count == 1) AddPoint(points[0], tag);
        for (int i = 1; i < points.Count; i++) AddSegment(points[i - 1], points[i], tag);
    }

    private Box3d BoxOf(int i)
    {
        var box = new Box3d(_a[i], _a[i]);
        if (_corners[i] > 1) box.Add(_b[i]);
        if (_corners[i] > 2) box.Add(_c[i]);
        return box;
    }

    private void Build()
    {
        if (_built) return;
        _built = true;
        _box.Clear(); _left.Clear(); _right.Clear(); _from.Clear(); _count.Clear();
        _order = Enumerable.Range(0, Count).ToArray();
        if (Count == 0) return;
        var centres = new Vec3d[Count];
        for (int i = 0; i < Count; i++) centres[i] = BoxOf(i).Center;
        Node(0, Count, centres);
    }

    private int Node(int from, int count, Vec3d[] centres)
    {
        int node = _box.Count;
        var box = Box3d.Empty;
        for (int k = from; k < from + count; k++) box.Add(BoxOf(_order[k]));
        _box.Add(box); _left.Add(-1); _right.Add(-1); _from.Add(from); _count.Add(count);
        if (count <= 4) return node;
        var size = box.Size;
        int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        double Along(Vec3d p) => axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
        Array.Sort(_order, from, count, Comparer<int>.Create((x, y) => Along(centres[x]).CompareTo(Along(centres[y]))));
        int half = count / 2;
        _count[node] = 0;
        int left = Node(from, half, centres), right = Node(from + half, count - half, centres);
        _left[node] = left; _right[node] = right;
        return node;
    }

    /// <summary>The nearest two points of two things, or null when either has no pieces.</summary>
    public static ClosestPair? Closest(ProximitySet a, ProximitySet b)
    {
        a.Build(); b.Build();
        if (a.Count == 0 || b.Count == 0) return null;
        var best = new ClosestPair(double.MaxValue, default, default, 0, 0);
        Visit(a, 0, b, 0, ref best);
        return best;
    }

    /// <summary>The nearest point of this thing to a point, or null when it has no pieces.</summary>
    public ClosestPair? Closest(Vec3d p)
    {
        var one = new ProximitySet();
        one.AddPoint(p);
        return Closest(one, this);
    }

    private static double Apart(Box3d a, Box3d b)
    {
        double dx = Math.Max(0, Math.Max(a.Min.X - b.Max.X, b.Min.X - a.Max.X));
        double dy = Math.Max(0, Math.Max(a.Min.Y - b.Max.Y, b.Min.Y - a.Max.Y));
        double dz = Math.Max(0, Math.Max(a.Min.Z - b.Max.Z, b.Min.Z - a.Max.Z));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static void Visit(ProximitySet a, int na, ProximitySet b, int nb, ref ClosestPair best)
    {
        if (best.Distance <= 0 || Apart(a._box[na], b._box[nb]) >= best.Distance) return;
        bool leafA = a._left[na] < 0, leafB = b._left[nb] < 0;
        if (leafA && leafB)
        {
            for (int i = a._from[na]; i < a._from[na] + a._count[na]; i++)
                for (int j = b._from[nb]; j < b._from[nb] + b._count[nb]; j++)
                {
                    int x = a._order[i], y = b._order[j];
                    var (d, p, q) = Pieces(a, x, b, y);
                    if (d < best.Distance) best = new ClosestPair(d, p, q, a._tag[x], b._tag[y]);
                }
            return;
        }
        // The larger box is opened, its nearer half first (which soonest brings the best distance down).
        if (!leafA && (leafB || a._box[na].Diagonal >= b._box[nb].Diagonal))
        {
            int l = a._left[na], r = a._right[na];
            if (Apart(a._box[l], b._box[nb]) > Apart(a._box[r], b._box[nb])) (l, r) = (r, l);
            Visit(a, l, b, nb, ref best); Visit(a, r, b, nb, ref best);
        }
        else
        {
            int l = b._left[nb], r = b._right[nb];
            if (Apart(a._box[na], b._box[l]) > Apart(a._box[na], b._box[r])) (l, r) = (r, l);
            Visit(a, na, b, l, ref best); Visit(a, na, b, r, ref best);
        }
    }

    private static (double D, Vec3d P, Vec3d Q) Pieces(ProximitySet a, int x, ProximitySet b, int y)
    {
        int ca = a._corners[x], cb = b._corners[y];
        if (ca > cb) { var (d, q, p) = Pieces(b, y, a, x); return (d, p, q); }
        // (So the first has no more corners than the second: point, then segment, then triangle.)
        Vec3d a0 = a._a[x], a1 = a._b[x], a2 = a._c[x], b0 = b._a[y], b1 = b._b[y], b2 = b._c[y];
        switch (ca, cb)
        {
            case (1, 1): return (Vec3d.Distance(a0, b0), a0, b0);
            case (1, 2): { var q = OnSegment(a0, b0, b1); return (Vec3d.Distance(a0, q), a0, q); }
            case (1, 3): { var q = OnTriangle(a0, b0, b1, b2); return (Vec3d.Distance(a0, q), a0, q); }
            case (2, 2): return Segments(a0, a1, b0, b1);
            case (2, 3): return SegmentTriangle(a0, a1, b0, b1, b2);
            default:
            {
                // Two triangles: the nearest of each one's three sides to the other triangle (which takes in the
                // corners, and a side that passes through the other triangle).
                var best = SegmentTriangle(a0, a1, b0, b1, b2);
                void Try((double D, Vec3d P, Vec3d Q) t) { if (t.D < best.D) best = t; }
                void Other((double D, Vec3d P, Vec3d Q) t) { if (t.D < best.D) best = (t.D, t.Q, t.P); }
                Try(SegmentTriangle(a1, a2, b0, b1, b2)); Try(SegmentTriangle(a2, a0, b0, b1, b2));
                Other(SegmentTriangle(b0, b1, a0, a1, a2)); Other(SegmentTriangle(b1, b2, a0, a1, a2)); Other(SegmentTriangle(b2, b0, a0, a1, a2));
                return best;
            }
        }
    }

    /// <summary>The point of segment ab nearest to p.</summary>
    public static Vec3d OnSegment(Vec3d p, Vec3d a, Vec3d b)
    {
        var ab = b - a;
        double l2 = ab.LengthSquared;
        if (!(l2 > 0)) return a;
        return a + ab * Math.Clamp(Vec3d.Dot(p - a, ab) / l2, 0, 1);
    }

    /// <summary>The nearest two points of segments p1 q1 and p2 q2.</summary>
    public static (double D, Vec3d P, Vec3d Q) Segments(Vec3d p1, Vec3d q1, Vec3d p2, Vec3d q2)
    {
        // (C. Ericson, "Real-Time Collision Detection", section 5.1.9.) s and t are how far along each segment its
        // nearest point is, 0 to 1. For two endless lines they come from two equations; held between 0 and 1, the
        // one that runs out is set to its end and the other found again for that end.
        Vec3d d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        double a = d1.LengthSquared, e = d2.LengthSquared, f = Vec3d.Dot(d2, r);
        double s, t;
        if (!(a > 0) && !(e > 0)) return (Vec3d.Distance(p1, p2), p1, p2);
        if (!(a > 0)) { s = 0; t = Math.Clamp(f / e, 0, 1); }
        else
        {
            double c = Vec3d.Dot(d1, r);
            if (!(e > 0)) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
            else
            {
                double b = Vec3d.Dot(d1, d2), denom = a * e - b * b;
                // (Parallel segments, denom 0: any s will do for a start.)
                s = denom > 1e-14 * a * e ? Math.Clamp((b * f - c * e) / denom, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
                else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0, 1); }
            }
        }
        Vec3d c1 = p1 + d1 * s, c2 = p2 + d2 * t;
        return (Vec3d.Distance(c1, c2), c1, c2);
    }

    /// <summary>The nearest two points of segment pq and triangle abc; the same point twice, and 0, where the segment passes through the triangle.</summary>
    public static (double D, Vec3d P, Vec3d Q) SegmentTriangle(Vec3d p, Vec3d q, Vec3d a, Vec3d b, Vec3d c)
    {
        // Through it: the two ends on different sides of the triangle's plane, and the place where the segment
        // meets the plane inside all three sides.
        var n = Vec3d.Cross(b - a, c - a);
        double hp = Vec3d.Dot(p - a, n), hq = Vec3d.Dot(q - a, n);
        if (n.LengthSquared > 0 && ((hp <= 0 && hq >= 0) || (hp >= 0 && hq <= 0)) && hp != hq)
        {
            var x = p + (q - p) * (hp / (hp - hq));
            if (Vec3d.Dot(Vec3d.Cross(b - a, x - a), n) >= 0 && Vec3d.Dot(Vec3d.Cross(c - b, x - b), n) >= 0 && Vec3d.Dot(Vec3d.Cross(a - c, x - c), n) >= 0) return (0, x, x);
        }
        // Otherwise the nearest place is at one of the segment's ends or on one of the triangle's sides.
        var onP = OnTriangle(p, a, b, c);
        var best = (D: Vec3d.Distance(p, onP), P: p, Q: onP);
        var onQ = OnTriangle(q, a, b, c);
        if (Vec3d.Distance(q, onQ) < best.D) best = (Vec3d.Distance(q, onQ), q, onQ);
        var s = Segments(p, q, a, b); if (s.D < best.D) best = s;
        s = Segments(p, q, b, c); if (s.D < best.D) best = s;
        s = Segments(p, q, c, a); if (s.D < best.D) best = s;
        return best;
    }

    /// <summary>The point of triangle abc nearest to p.</summary>
    public static Vec3d OnTriangle(Vec3d p, Vec3d a, Vec3d b, Vec3d c)
    {
        // (C. Ericson, "Real-Time Collision Detection", section 5.1.5.) Tests which region round the triangle p
        // falls in, cheapest first: nearest corner a, b or c; nearest side ab, ac or bc (the foot on that side);
        // else over the triangle itself, found from the three weights va, vb, vc. Dot products only.
        var ab = b - a; var ac = c - a; var ap = p - a;
        double d1 = Vec3d.Dot(ab, ap), d2 = Vec3d.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b; double d3 = Vec3d.Dot(ab, bp), d4 = Vec3d.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c; double d5 = Vec3d.Dot(ab, cp), d6 = Vec3d.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        double va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        double sum = va + vb + vc;
        // (A triangle with no area: its corners in a line. The nearest of its sides, then.)
        if (!(Math.Abs(sum) > 0))
        {
            Vec3d x = OnSegment(p, a, b), y = OnSegment(p, b, c), z = OnSegment(p, c, a);
            double dx = Vec3d.Distance(p, x), dy = Vec3d.Distance(p, y), dz = Vec3d.Distance(p, z);
            return dx <= dy && dx <= dz ? x : dy <= dz ? y : z;
        }
        double denom = 1 / sum;
        return a + ab * (vb * denom) + ac * (vc * denom);
    }
}
