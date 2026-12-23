using System.Text.Json.Serialization;
using TarazedCad.Mathematics;

namespace TarazedCad.Geometry;

/// <summary>Closed chain of curve segments joined head to tail.</summary>
public sealed class Loop2d
{
    public List<Curve2d> Segments { get; }
    [JsonConstructor] public Loop2d(List<Curve2d> segments) { Segments = segments; }
    public Loop2d(params Curve2d[] segments) { Segments = segments.ToList(); }

    /// <summary>
    /// For a loop found in a sketch: the id of the sketch curve each segment is a piece of, in the same order as
    /// <see cref="Segments"/> (v194). A profile is then known again by the curves around it, whatever else is drawn
    /// in the sketch later; and an extrude's side faces are named after them. Null for loops made otherwise.
    /// </summary>
    [JsonIgnore] public IReadOnlyList<int>? CurveIds { get; init; }

    /// <summary>The distinct ids of the sketch curves around this loop, in increasing order (empty without ids).</summary>
    public IReadOnlyList<int> CurveIdSet() => CurveIds == null ? Array.Empty<int>() : CurveIds.Distinct().OrderBy(i => i).ToList();

    /// <summary>Tessellated closed polygon (no repeated closing vertex).</summary>
    public List<Vec2d> ToPolygon(double chordTol = 0.01)
    {
        var pts = new List<Vec2d>();
        // Each segment's last point is skipped because it is the next segment's first; exact repeats are dropped too.
        foreach (var s in Segments)
        {
            var pl = s.Polyline(chordTol);
            for (int i = 0; i < pl.Count - 1; i++)
                if (pts.Count == 0 || !pts[^1].ApproxEquals(pl[i], 1e-12)) pts.Add(pl[i]);
        }
        if (pts.Count > 1 && pts[0].ApproxEquals(pts[^1], 1e-12)) pts.RemoveAt(pts.Count - 1);
        return pts;
    }

    /// <summary>Signed area; positive = counter-clockwise.</summary>
    public double SignedArea(double chordTol = 0.001) => Polygon2d.SignedArea(ToPolygon(chordTol));
    public bool IsCounterClockwise => SignedArea(0.01) > 0;

    /// <summary>
    /// Opposite winding: segment order reversed and each segment reversed, so the chain stays head to tail.
    /// </summary>
    public Loop2d Reversed() => new(Enumerable.Reverse(Segments).Select(s => s.Reversed()).ToList()) { CurveIds = CurveIds?.Reverse().ToList() };
    public Loop2d Transformed(Func<Vec2d, Vec2d> map) => new(Segments.Select(s => s.Transformed(map)).ToList()) { CurveIds = CurveIds };

    /// <summary>Checks that each segment's end meets the next segment's start.</summary>
    public bool IsClosedChain(double tol = 1e-6)
    {
        if (Segments.Count == 0) return false;
        if (Segments.Count == 1) return Segments[0].IsClosed;
        for (int i = 0; i < Segments.Count; i++)
            if (!Segments[i].End.ApproxEquals(Segments[(i + 1) % Segments.Count].Start, tol)) return false;
        return true;
    }

    public Box2d Bounds() { var b = Box2d.Empty; foreach (var s in Segments) b.Add(s.Bounds()); return b; }
    /// <summary>
    /// Point-in-loop test against a 0.005 mm tessellation; points that close to a curved edge may go either way.
    /// </summary>
    public bool Contains(Vec2d p) => Polygon2d.Contains(ToPolygon(0.005), p);

    public static Loop2d Rectangle(Vec2d min, Vec2d max) => new(
        new LineSeg2d(min, new Vec2d(max.X, min.Y)),
        new LineSeg2d(new Vec2d(max.X, min.Y), max),
        new LineSeg2d(max, new Vec2d(min.X, max.Y)),
        new LineSeg2d(new Vec2d(min.X, max.Y), min));

    public static Loop2d Circle(Vec2d c, double r) => new(new CircleSeg2d(c, r));

    /// <summary>
    /// Polygon with its corners on a circle of <paramref name="circumradius"/>; the first corner sits at
    /// <paramref name="rotation"/> radians from +X.
    /// </summary>
    public static Loop2d RegularPolygon(Vec2d c, double circumradius, int sides, double rotation = 0)
    {
        var segs = new List<Curve2d>();
        for (int i = 0; i < sides; i++)
        {
            var a = c + Vec2d.FromAngle(rotation + MathX.TwoPi * i / sides, circumradius);
            var b = c + Vec2d.FromAngle(rotation + MathX.TwoPi * (i + 1) / sides, circumradius);
            segs.Add(new LineSeg2d(a, b));
        }
        return new Loop2d(segs);
    }
}

/// <summary>A connected planar face region: one outer boundary (CCW) and zero or more holes (CW).</summary>
public sealed class Region2d
{
    public Loop2d Outer { get; }
    public List<Loop2d> Holes { get; }
    [JsonConstructor] public Region2d(Loop2d outer, List<Loop2d>? holes = null) { Outer = outer; Holes = holes ?? new(); }

    /// <summary>Returns a copy with the outer loop CCW and holes CW.</summary>
    public Region2d Normalized()
    {
        var o = Outer.IsCounterClockwise ? Outer : Outer.Reversed();
        var h = Holes.Select(x => x.IsCounterClockwise ? x.Reversed() : x).ToList();
        return new Region2d(o, h);
    }

    /// <summary>Net area in mm²: outer minus holes, independent of how the loops are wound.</summary>
    public double Area(double chordTol = 0.001) => Math.Abs(Outer.SignedArea(chordTol)) - Holes.Sum(h => Math.Abs(h.SignedArea(chordTol)));
    public bool Contains(Vec2d p) => Outer.Contains(p) && !Holes.Any(h => h.Contains(p));
    public Region2d Transformed(Func<Vec2d, Vec2d> map) => new(Outer.Transformed(map), Holes.Select(h => h.Transformed(map)).ToList());
    public Box2d Bounds() => Outer.Bounds();

    /// <summary>Triangulates the region (ear clipping with hole bridging). Returns vertices and index triples.</summary>
    public (List<Vec2d> Vertices, List<int> Indices) Triangulate(double chordTol = 0.01)
    {
        var n = Normalized();
        return Polygon2d.TriangulateWithHoles(n.Outer.ToPolygon(chordTol), n.Holes.Select(h => h.ToPolygon(chordTol)).ToList());
    }
}

/// <summary>Set of planar regions on a sketch plane: the input to extrude/revolve/sweep/loft.</summary>
public sealed class PlanarProfile
{
    /// <summary>
    /// The sketch plane; region coordinates are local (u, v) on it, mapped to world by <c>Plane.PointAt</c>.
    /// </summary>
    public Frame3d Plane { get; }
    public List<Region2d> Regions { get; }
    [JsonConstructor] public PlanarProfile(Frame3d plane, List<Region2d> regions) { Plane = plane; Regions = regions; }
    public PlanarProfile(Frame3d plane, params Region2d[] regions) { Plane = plane; Regions = regions.ToList(); }
    public double Area() => Regions.Sum(r => r.Area());
}

/// <summary>3D curve used for sweep paths, rails and edge display.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$t")]
[JsonDerivedType(typeof(PlanarCurve3d), "planar")]
[JsonDerivedType(typeof(Polyline3d), "polyline")]
public abstract class Curve3d
{
    [JsonIgnore] public abstract Vec3d Start { get; }
    [JsonIgnore] public abstract Vec3d End { get; }
    public abstract Vec3d PointAt(double t);
    public abstract Vec3d DerivativeAt(double t);
    public abstract List<Vec3d> Polyline(double chordTol);
    public abstract Curve3d Reversed();
}

/// <summary>A 2D curve lying on a frame (sketch curves lifted to 3D).</summary>
public sealed class PlanarCurve3d : Curve3d
{
    public Frame3d Frame { get; }
    public Curve2d Curve { get; }
    [JsonConstructor] public PlanarCurve3d(Frame3d frame, Curve2d curve) { Frame = frame; Curve = curve; }
    public override Vec3d Start => Frame.PointAt(Curve.Start);
    public override Vec3d End => Frame.PointAt(Curve.End);
    public override Vec3d PointAt(double t) => Frame.PointAt(Curve.PointAt(t));
    public override Vec3d DerivativeAt(double t) => Frame.VectorAt(Curve.DerivativeAt(t));
    public override List<Vec3d> Polyline(double chordTol) => Curve.Polyline(chordTol).Select(Frame.PointAt).ToList();
    public override Curve3d Reversed() => new PlanarCurve3d(Frame, Curve.Reversed());
}

/// <summary>
/// Straight-segment 3D path, parameterised by arc length: t = 0.5 is halfway along the total length, not at the
/// middle vertex.
/// </summary>
public sealed class Polyline3d : Curve3d
{
    public List<Vec3d> Points { get; }
    [JsonConstructor] public Polyline3d(List<Vec3d> points) { if (points.Count < 2) throw new ArgumentException("Polyline needs two points."); Points = points; }
    public override Vec3d Start => Points[0];
    public override Vec3d End => Points[^1];
    private double[] Cumulative()
    {
        var c = new double[Points.Count];
        for (int i = 1; i < Points.Count; i++) c[i] = c[i - 1] + Vec3d.Distance(Points[i], Points[i - 1]);
        return c;
    }
    public override Vec3d PointAt(double t)
    {
        var c = Cumulative(); var L = c[^1] * MathX.Clamp(t, 0, 1);
        for (int i = 1; i < c.Length; i++)
            if (L <= c[i] || i == c.Length - 1) { var seg = c[i] - c[i - 1]; return Vec3d.Lerp(Points[i - 1], Points[i], seg > 0 ? (L - c[i - 1]) / seg : 0); }
        return Points[^1];
    }
    public override Vec3d DerivativeAt(double t)
    {
        var c = Cumulative(); var L = c[^1] * MathX.Clamp(t, 0, 1);
        // With arc-length parameterisation, d/dt is the segment's unit direction times the total length.
        for (int i = 1; i < c.Length; i++)
            if (L <= c[i] || i == c.Length - 1) return (Points[i] - Points[i - 1]).Normalized() * c[^1];
        return Vec3d.UnitX;
    }
    public override List<Vec3d> Polyline(double chordTol) => new(Points);
    public override Curve3d Reversed() => new Polyline3d(Enumerable.Reverse(Points).ToList());
}

/// <summary>Connected chain of 3D curves (sweep path / guide rail).</summary>
public sealed class Path3d
{
    public List<Curve3d> Segments { get; }
    [JsonConstructor] public Path3d(List<Curve3d> segments) { Segments = segments; }
    public Path3d(params Curve3d[] segments) { Segments = segments.ToList(); }
    public bool IsClosed => Segments.Count > 0 && Segments[0].Start.ApproxEquals(Segments[^1].End, 1e-6);
    public List<Vec3d> Polyline(double chordTol)
    {
        var pts = new List<Vec3d>();
        foreach (var s in Segments)
            foreach (var p in s.Polyline(chordTol))
                if (pts.Count == 0 || !pts[^1].ApproxEquals(p, 1e-12)) pts.Add(p);
        return pts;
    }
}

/// <summary>Planar polygon utilities (area, containment, triangulation).</summary>
public static class Polygon2d
{
    /// <summary>Shoelace formula: half the sum of cross products of consecutive vertices. Positive = CCW.</summary>
    public static double SignedArea(IReadOnlyList<Vec2d> poly)
    {
        double a = 0;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++) a += Vec2d.Cross(poly[j], poly[i]);
        return 0.5 * a;
    }

    /// <summary>Even-odd point-in-polygon test.</summary>
    public static bool Contains(IReadOnlyList<Vec2d> poly, Vec2d p)
    {
        bool inside = false;
        // Count the edges a ray from p towards +X crosses; an odd count means inside. The half-open "> p.Y" test
        // counts an edge ending exactly at the ray's height once, not twice, and skips horizontal edges.
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[i]; var b = poly[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>
    /// A point strictly inside a simple polygon (either winding), away from its boundary: for telling which loops
    /// contain which when loops may touch (a vertex or edge midpoint of a loop can lie on another loop).
    /// </summary>
    public static Vec2d InteriorPoint(IReadOnlyList<Vec2d> poly)
    {
        int n = poly.Count;
        if (n < 3) return n == 0 ? Vec2d.Zero : poly[0];
        // The lowest vertex (leftmost of equals) is a convex corner v with neighbours a and b. If no other vertex lies in
        // triangle a, v, b, the triangle is inside the polygon and its centroid is the answer. Otherwise the vertex q in
        // it furthest from line ab (nearest v) sees v across the inside, so the middle of v–q is inside.
        int iv = 0;
        for (int i = 1; i < n; i++) if (poly[i].Y < poly[iv].Y || (poly[i].Y == poly[iv].Y && poly[i].X < poly[iv].X)) iv = i;
        int ia = (iv + n - 1) % n, ib = (iv + 1) % n;
        Vec2d v = poly[iv], a = poly[ia], b = poly[ib];
        var ab = b - a;
        double sv = Vec2d.Cross(ab, v - a);
        Vec2d result;
        if (Math.Abs(sv) <= 1e-300) result = (a + v + b) / 3;
        else
        {
            int q = -1; double best = 0;
            for (int i = 0; i < n; i++)
            {
                if (i == iv || i == ia || i == ib || poly[i] == v) continue;
                var p = poly[i];
                if (!PointInTriangle(p, a, v, b)) continue;
                // How far p is from line ab towards v (0 on ab, 1 at v).
                double h = Vec2d.Cross(ab, p - a) / sv;
                if (q < 0 || h > best) { q = i; best = h; }
            }
            result = q < 0 ? (a + v + b) / 3 : (v + poly[q]) * 0.5;
        }
        if (Contains(poly, result)) return result;
        // Degenerate input (repeated or collinear corners): the middle of the first edge nudged inwards.
        var m = (poly[0] + poly[1]) * 0.5; var d = poly[1] - poly[0];
        var inward = new Vec2d(-d.Y, d.X) * (SignedArea(poly) > 0 ? 1e-4 : -1e-4);
        return Contains(poly, m + inward) ? m + inward : m;
    }

    /// <summary>
    /// Groups closed polygons that do not cross into regions by even-odd nesting: a loop inside an even number of others
    /// (0, 2, ...) is an outline, and the loops directly inside it are its holes. Separate islands and islands inside
    /// holes each become a region of their own. Two identical loops cancel, as even-odd filling does.
    /// </summary>
    public static List<(List<Vec2d> Outer, List<List<Vec2d>> Holes)> NestEvenOdd(IReadOnlyList<List<Vec2d>> polys)
    {
        int n = polys.Count;
        var area = polys.Select(p => Math.Abs(SignedArea(p))).ToArray();
        var probe = polys.Select(p => InteriorPoint(p)).ToArray();
        var depth = new int[n];
        var parent = Enumerable.Repeat(-1, n).ToArray();
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                // Only a larger loop can contain this one (the earlier of two equal ones counts as the larger).
                if (i == j || area[j] < area[i] || (area[j] == area[i] && j > i) || !Contains(polys[j], probe[i])) continue;
                depth[i]++;
                // The smallest container is the direct parent.
                if (parent[i] < 0 || area[j] < area[parent[i]]) parent[i] = j;
            }
        var regions = new List<(List<Vec2d>, List<List<Vec2d>>)>();
        for (int i = 0; i < n; i++)
            if (depth[i] % 2 == 0)
                regions.Add((polys[i], Enumerable.Range(0, n).Where(j => parent[j] == i && depth[j] == depth[i] + 1).Select(j => polys[j]).ToList()));
        return regions;
    }

    /// <summary>
    /// Ear-clipping triangulation of a polygon with holes. Outer must be CCW, holes CW (call
    /// <see cref="Region2d.Normalized"/> first). Holes are merged into the outer ring by bridge edges
    /// (Eberly's method). Returns a vertex list and CCW triangle indices into it.
    /// </summary>
    public static (List<Vec2d> Vertices, List<int> Indices) TriangulateWithHoles(List<Vec2d> outer, List<List<Vec2d>> holes)
    {
        var verts = new List<Vec2d>(outer);
        var ring = Enumerable.Range(0, outer.Count).ToList();
        if (SignedArea(outer) < 0) ring.Reverse();
        // Two corners count as the same point (a hole touching the outline there) within this.
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        foreach (var q in outer) { minX = Math.Min(minX, q.X); maxX = Math.Max(maxX, q.X); minY = Math.Min(minY, q.Y); maxY = Math.Max(maxY, q.Y); }
        double same = outer.Count > 0 ? 1e-9 * Math.Max(maxX - minX, maxY - minY) : 0;
        bool touching = false;
        // The corners in the ring so far, by where they are (in squares `same` across): to find a hole's corner
        // that lies on one of them without going through the whole ring for every corner of every hole, which
        // on a plate with fifteen hundred holes is seven hundred million comparisons.
        var places = new Dictionary<(long, long), List<int>>();
        void Place(int vertex)
        {
            if (!(same > 0)) return;
            var key = ((long)Math.Floor(verts[vertex].X / same), (long)Math.Floor(verts[vertex].Y / same));
            (places.TryGetValue(key, out var list) ? list : places[key] = new List<int>()).Add(vertex);
        }
        for (int i = 0; i < outer.Count; i++) Place(i);
        // Merge holes ordered by max X so bridges never cross earlier holes.
        foreach (var hole in holes.Where(h => h.Count >= 3).OrderByDescending(h => h.Max(p => p.X)))
        {
            var hp = new List<Vec2d>(hole);
            if (SignedArea(hp) > 0) hp.Reverse();
            int baseIdx = verts.Count; verts.AddRange(hp);
            // A hole with a corner on a corner of the ring (the tips of a toothed hole that reach the outline) is
            // joined on there, with a bridge of no length: ... B, (the hole from the corner after M round to M), on ...
            // A bridge from anywhere else would have to get past the place where they touch.
            var (at, from) = Touching(verts, ring, hp, same, places);
            if (at >= 0)
            {
                var joined = new List<int>();
                for (int k = 1; k <= hp.Count; k++) joined.Add(baseIdx + (from + k) % hp.Count);
                ring.InsertRange(at + 1, joined);
                for (int k = 0; k < hp.Count; k++) Place(baseIdx + k);
                touching = true;
                continue;
            }
            // M = the hole's right-most vertex (lowest Y on ties); nothing of this hole lies to its right, so a
            // bridge from M rightwards to the outer ring cannot cut through the hole itself.
            int hm = 0;
            for (int i = 1; i < hp.Count; i++) if (hp[i].X > hp[hm].X || (hp[i].X == hp[hm].X && hp[i].Y < hp[hm].Y)) hm = i;
            var M = hp[hm];
            int bridge = FindBridgeVertex(verts, ring, M);
            if (bridge < 0) continue;
            // Splice in: ... B, M, (rest of hole, clockwise), M, B, ... — the bridge is walked twice in opposite
            // directions, which turns outer ring plus hole into one simple-looking ring that ear clipping can handle.
            var insert = new List<int>();
            for (int k = 0; k <= hp.Count; k++) insert.Add(baseIdx + (hm + k) % hp.Count);
            insert.Add(ring[bridge]);
            ring.InsertRange(bridge + 1, insert);
            for (int k = 0; k < hp.Count; k++) Place(baseIdx + k);
        }
        if (!touching) return (verts, EarClip(verts, ring));
        // Where a hole touches the ring in more places than the one it was joined on at, the ring now passes
        // through each of those points twice, and what it encloses is several regions that meet only there (the
        // gaps between the teeth). Each is cut off as a ring of its own and triangulated alone.
        var tris = new List<int>();
        foreach (var piece in Pieces(verts, ring, same)) tris.AddRange(EarClip(verts, piece));
        return (verts, tris);
    }

    /// <summary>
    /// Where a hole has a corner at a corner of the ring: the place in the ring, and the hole's corner. (−1, −1)
    /// when it has none. Of the copies of a ring corner that an earlier bridge left, the one whose inside the hole
    /// leaves into.
    /// </summary>
    private static (int At, int From) Touching(List<Vec2d> verts, List<int> ring, List<Vec2d> hole, double same, Dictionary<(long, long), List<int>> places)
    {
        if (!(same > 0)) return (-1, -1);
        for (int j = 0; j < hole.Count; j++)
        {
            var m = hole[j];
            // The ring's corners at this place, if any: in the square it falls in or one beside it.
            HashSet<int>? here = null;
            long cx = (long)Math.Floor(m.X / same), cy = (long)Math.Floor(m.Y / same);
            for (long x = cx - 1; x <= cx + 1; x++)
                for (long y = cy - 1; y <= cy + 1; y++)
                    if (places.TryGetValue((x, y), out var list))
                        foreach (int v in list)
                            if (Math.Abs(verts[v].X - m.X) <= same && Math.Abs(verts[v].Y - m.Y) <= same) (here ??= new HashSet<int>()).Add(v);
            if (here == null) continue;
            int only = -1, count = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                if (!here.Contains(ring[i])) continue;
                var at = verts[ring[i]];
                count++; only = i;
                // Counter-clockwise ring: the inside at this corner is swept turning left from the way on (to
                // next) round to the way back (to prev). The hole's next corner has to lie in it.
                var prev = verts[ring[(i - 1 + ring.Count) % ring.Count]]; var next = verts[ring[(i + 1) % ring.Count]];
                var to = hole[(j + 1) % hole.Count];
                double start = Math.Atan2(next.Y - at.Y, next.X - at.X), span = Math.Atan2(prev.Y - at.Y, prev.X - at.X) - start, turn = Math.Atan2(to.Y - at.Y, to.X - at.X) - start;
                span -= Math.Floor(span / (2 * Math.PI)) * 2 * Math.PI; turn -= Math.Floor(turn / (2 * Math.PI)) * 2 * Math.PI;
                if (span == 0) span = 2 * Math.PI;
                if (turn > 0 && turn < span) return (i, j);
            }
            if (count == 1) return (only, j);
        }
        return (-1, -1);
    }

    /// <summary>
    /// A ring that passes through the same point more than once, cut at those points into rings that do not,
    /// wherever both parts are regions in their own right (counter-clockwise). A hole joined on by a bridge also
    /// comes back to a point, but one of the two parts would be the hole itself: it is left as it is.
    /// </summary>
    private static List<List<int>> Pieces(List<Vec2d> verts, List<int> ring, double same)
    {
        var done = new List<List<int>>();
        var work = new Stack<List<int>>();
        work.Push(ring);
        while (work.Count > 0)
        {
            var r = work.Pop();
            bool cut = false;
            // (Pairs of corners at the same place: sorted by x, only neighbours in that order need comparing.)
            var order = Enumerable.Range(0, r.Count).OrderBy(i => verts[r[i]].X).ToList();
            for (int a = 0; a < order.Count && !cut; a++)
                for (int b = a + 1; b < order.Count && verts[r[order[b]]].X - verts[r[order[a]]].X <= same; b++)
                {
                    int i = Math.Min(order[a], order[b]), j = Math.Max(order[a], order[b]);
                    if (Math.Abs(verts[r[i]].Y - verts[r[j]].Y) > same) continue;
                    if (j - i < 3 || r.Count - (j - i) < 3) continue;
                    var one = r.GetRange(i, j - i);
                    var two = r.GetRange(j, r.Count - j); two.AddRange(r.GetRange(0, i));
                    if (!(SignedArea(one.Select(k => verts[k]).ToList()) > 0) || !(SignedArea(two.Select(k => verts[k]).ToList()) > 0)) continue;
                    work.Push(one); work.Push(two);
                    cut = true;
                    break;
                }
            if (!cut) done.Add(r);
        }
        return done;
    }

    private static int FindBridgeVertex(List<Vec2d> verts, List<int> ring, Vec2d M)
    {
        // Ray cast +X from M, find closest intersected edge, then pick a visible vertex.
        double bestX = double.MaxValue; int bestEdge = -1;
        Vec2d I = default;
        for (int i = 0; i < ring.Count; i++)
        {
            var a = verts[ring[i]]; var b = verts[ring[(i + 1) % ring.Count]];
            // Keep only non-horizontal edges that span M's height (touching it at an end counts).
            if ((a.Y > M.Y) == (b.Y > M.Y) && a.Y != M.Y && b.Y != M.Y) continue;
            if (a.Y == b.Y) continue;
            if (Math.Min(a.Y, b.Y) > M.Y || Math.Max(a.Y, b.Y) < M.Y) continue;
            var x = a.X + (M.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
            if (x >= M.X - 1e-12 && x < bestX) { bestX = x; bestEdge = i; I = new Vec2d(x, M.Y); }
        }
        if (bestEdge < 0)
        {
            // Fallback: nearest ring vertex.
            int n = 0; double d = double.MaxValue;
            for (int i = 0; i < ring.Count; i++) { var dd = Vec2d.Distance(verts[ring[i]], M); if (dd < d) { d = dd; n = i; } }
            return n;
        }
        // I is where the ray hits; P is that edge's end point further to the right. M can see P unless some other
        // ring vertex pokes into triangle (M, I, P), in which case that vertex is the one to bridge to.
        int ia = bestEdge, ib = (bestEdge + 1) % ring.Count;
        var pa = verts[ring[ia]]; var pb = verts[ring[ib]];
        int P = pa.X > pb.X ? ia : ib;
        var Pp = verts[ring[P]];
        // Any reflex vertex inside triangle (M, I, P) is a better candidate (smallest angle to +X).
        double bestAngle = double.MaxValue; int cand = P;
        for (int i = 0; i < ring.Count; i++)
        {
            if (i == P) continue;
            var v = verts[ring[i]];
            if (v.X < M.X) continue;
            if (!PointInTriangle(v, M, I, Pp)) continue;
            var prev = verts[ring[(i - 1 + ring.Count) % ring.Count]]; var next = verts[ring[(i + 1) % ring.Count]];
            if (Vec2d.Cross(v - prev, next - v) > 0) continue; // convex, skip
            var ang = Math.Abs(Math.Atan2(v.Y - M.Y, v.X - M.X));
            if (ang < bestAngle || (ang == bestAngle && Vec2d.Distance(v, M) < Vec2d.Distance(verts[ring[cand]], M))) { bestAngle = ang; cand = i; }
        }
        // A ring vertex that lies on the way from M to the chosen one, to within rounding: the bridge goes to the
        // nearest such instead. (Holes whose corners are in one line, like the feet of a row of struts on a skin:
        // the corners are level only to the last digit, so a bridge from one hole could skim past the near corner
        // of the next and end on its far corner. Ear clipping then has to make a triangle of the three, which has
        // no area in the flat but on a round face is a flat chip cut straight across the curve.)
        {
            var to = verts[ring[cand]] - M;
            double len2 = to.LengthSquared, nearest = 1;
            if (len2 > 0)
                for (int i = 0; i < ring.Count; i++)
                {
                    var d = verts[ring[i]] - M;
                    double along = Vec2d.Dot(d, to) / len2;
                    if (along <= 1e-12 || along >= nearest - 1e-12 || Math.Abs(Vec2d.Cross(to, d)) > 1e-9 * len2) continue;
                    nearest = along; cand = i;
                }
        }
        // A vertex that already carries a bridge is in the ring twice, once on each side of that bridge. The new bridge
        // has to leave from the copy whose corner (between its two ring edges, on the inside) M lies in; from the
        // other copy it would cross the earlier bridge and the ring would no longer be simple.
        int chosen = ring[cand];
        var at = verts[chosen];
        double toM = Math.Atan2(M.Y - at.Y, M.X - at.X);
        for (int i = 0; i < ring.Count; i++)
        {
            if (ring[i] != chosen) continue;
            var prev = verts[ring[(i - 1 + ring.Count) % ring.Count]]; var next = verts[ring[(i + 1) % ring.Count]];
            // Counter-clockwise ring: the inside at this corner is swept turning left from the way on (to next)
            // round to the way back (to prev).
            double from = Math.Atan2(next.Y - at.Y, next.X - at.X), to = Math.Atan2(prev.Y - at.Y, prev.X - at.X);
            double span = to - from, turn = toM - from;
            span -= Math.Floor(span / (2 * Math.PI)) * 2 * Math.PI; turn -= Math.Floor(turn / (2 * Math.PI)) * 2 * Math.PI;
            if (span == 0) span = 2 * Math.PI;
            if (turn > 0 && turn < span) return i;
        }
        return cand;
    }

    // Inside or on the edge of triangle a, b, c of either winding: p is on the same side of all three edges.
    private static bool PointInTriangle(Vec2d p, Vec2d a, Vec2d b, Vec2d c)
    {
        var d1 = Vec2d.Cross(b - a, p - a); var d2 = Vec2d.Cross(c - b, p - b); var d3 = Vec2d.Cross(a - c, p - c);
        bool neg = d1 < 0 || d2 < 0 || d3 < 0; bool pos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(neg && pos);
    }

    /// <summary>Ear clipping on an index ring (CCW). O(n²) – fine for sketch-scale polygons.</summary>
    /// <param name="plain">The plain way whatever the size of the ring (for comparing the two ways).</param>
    public static List<int> EarClip(List<Vec2d> verts, List<int> ringIn, bool plain = false)
    {
        if (!plain && ringIn.Count > LargeRing) return EarClipLarge(verts, ringIn);
        // An "ear" is a convex corner (prev, cur, next) whose triangle holds no other ring vertex; cutting it off
        // leaves a smaller simple polygon. Repeat until three vertices remain; the guard stops runaway loops.
        var ring = new List<int>(ringIn);
        var tris = new List<int>();
        int guard = 0;
        while (ring.Count > 3 && guard++ < 100000)
        {
            bool clipped = false;
            for (int i = 0; i < ring.Count; i++)
            {
                int ip = ring[(i - 1 + ring.Count) % ring.Count], ic = ring[i], inx = ring[(i + 1) % ring.Count];
                var a = verts[ip]; var b = verts[ic]; var c = verts[inx];
                var cross = Vec2d.Cross(b - a, c - b);
                if (cross <= 1e-18) continue; // reflex or degenerate
                bool ear = true;
                for (int k = 0; k < ring.Count; k++)
                {
                    int ik = ring[k];
                    if (ik == ip || ik == ic || ik == inx) continue;
                    var p = verts[ik];
                    // Bridge vertices appear twice in the ring at one position; such copies do not block an ear.
                    if (p.ApproxEquals(a, 1e-12) || p.ApproxEquals(b, 1e-12) || p.ApproxEquals(c, 1e-12)) continue;
                    if (PointInTriangleStrict(p, a, b, c)) { ear = false; break; }
                }
                if (!ear) continue;
                tris.Add(ip); tris.Add(ic); tris.Add(inx);
                ring.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped)
            {
                // Degenerate input: remove the most collinear vertex and continue (or clip anyway).
                int worst = 0; double best = double.MaxValue;
                for (int i = 0; i < ring.Count; i++)
                {
                    var a = verts[ring[(i - 1 + ring.Count) % ring.Count]]; var b = verts[ring[i]]; var c = verts[ring[(i + 1) % ring.Count]];
                    var cr = Math.Abs(Vec2d.Cross(b - a, c - b));
                    if (cr < best) { best = cr; worst = i; }
                }
                if (best > 1e-12)
                {
                    int ip = ring[(worst - 1 + ring.Count) % ring.Count], inx = ring[(worst + 1) % ring.Count];
                    var cross = Vec2d.Cross(verts[ring[worst]] - verts[ip], verts[inx] - verts[ring[worst]]);
                    if (cross > 0) { tris.Add(ip); tris.Add(ring[worst]); tris.Add(inx); }
                }
                ring.RemoveAt(worst);
            }
        }
        if (ring.Count == 3 && Vec2d.Cross(verts[ring[1]] - verts[ring[0]], verts[ring[2]] - verts[ring[1]]) > 1e-18)
            tris.AddRange(ring);
        return tris;
    }

    /// <summary>From this many corners on, a ring is ear-clipped by <see cref="EarClipLarge"/>.</summary>
    private const int LargeRing = 400;

    /// <summary>
    /// Ear clipping for a ring of many corners (a plate with hundreds of holes joined into its outline): the same
    /// ears in the same order as <see cref="EarClip"/> finds them, found with less looking.
    /// </summary>
    /// <remarks>
    /// The plain way asks, for every corner it considers, whether any other corner of the whole ring lies in its
    /// triangle, and after every ear it cuts off it starts considering again from the first corner. On a ring of
    /// 36 000 corners (a perforated plate) that is seventeen seconds. Here the corners are sorted into a grid of
    /// squares once, and a triangle is compared only with the corners in the squares it reaches; and whether a
    /// corner is an ear is remembered and asked again only for the two corners beside one just cut off, whose
    /// triangles are the only ones that have changed. (A corner that was no ear because of a corner since cut off
    /// would be one now and is not asked again at once. Cutting off an ear cannot do that in a proper outline,
    /// since a triangle that holds a corner holds one that turns inward, and those are never cut off; where
    /// rounding makes it happen all the same, every corner is asked again before the ring is given up on.)
    /// </remarks>
    private static List<int> EarClipLarge(List<Vec2d> verts, List<int> ringIn)
    {
        int n = ringIn.Count;
        var vertex = ringIn.ToArray();
        var prev = new int[n]; var next = new int[n];
        for (int i = 0; i < n; i++) { prev[i] = (i - 1 + n) % n; next[i] = (i + 1) % n; }
        // How many places in the ring each corner still has (two, where a bridge runs out and back through it).
        var uses = new int[verts.Count];
        foreach (int v in vertex) uses[v]++;

        // The grid: about one corner to a square.
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        foreach (int v in vertex) { var q = verts[v]; minX = Math.Min(minX, q.X); maxX = Math.Max(maxX, q.X); minY = Math.Min(minY, q.Y); maxY = Math.Max(maxY, q.Y); }
        double width = Math.Max(maxX - minX, 1e-300), height = Math.Max(maxY - minY, 1e-300);
        double square = Math.Max(Math.Sqrt(width * height / n), 1e-9 * Math.Max(width, height));
        int nx = Math.Clamp((int)(width / square) + 1, 1, 4096), ny = Math.Clamp((int)(height / square) + 1, 1, 4096);
        int Column(double x) => Math.Clamp((int)((x - minX) / width * nx), 0, nx - 1);
        int Row(double y) => Math.Clamp((int)((y - minY) / height * ny), 0, ny - 1);
        var first = new int[nx * ny + 1];
        var listed = new bool[verts.Count];
        foreach (int v in vertex) { if (listed[v]) continue; listed[v] = true; first[Row(verts[v].Y) * nx + Column(verts[v].X) + 1]++; }
        for (int i = 0; i < nx * ny; i++) first[i + 1] += first[i];
        var held = new int[first[nx * ny]]; var filled = new int[nx * ny];
        Array.Clear(listed);
        foreach (int v in vertex) { if (listed[v]) continue; listed[v] = true; int cell = Row(verts[v].Y) * nx + Column(verts[v].X); held[first[cell] + filled[cell]++] = v; }

        bool IsEar(int slot)
        {
            int ip = vertex[prev[slot]], ic = vertex[slot], inx = vertex[next[slot]];
            Vec2d a = verts[ip], b = verts[ic], c = verts[inx];
            if (Vec2d.Cross(b - a, c - b) <= 1e-18) return false;        // turns inward, or no corner at all
            int c0 = Column(Math.Min(a.X, Math.Min(b.X, c.X))), c1 = Column(Math.Max(a.X, Math.Max(b.X, c.X)));
            int r0 = Row(Math.Min(a.Y, Math.Min(b.Y, c.Y))), r1 = Row(Math.Max(a.Y, Math.Max(b.Y, c.Y)));
            for (int r = r0; r <= r1; r++)
                for (int col = c0; col <= c1; col++)
                {
                    int cell = r * nx + col;
                    for (int k = first[cell]; k < first[cell + 1]; k++)
                    {
                        int ik = held[k];
                        if (uses[ik] == 0 || ik == ip || ik == ic || ik == inx) continue;
                        var p = verts[ik];
                        // Bridge vertices appear twice in the ring at one position; such copies do not block an ear.
                        if (p.ApproxEquals(a, 1e-12) || p.ApproxEquals(b, 1e-12) || p.ApproxEquals(c, 1e-12)) continue;
                        if (PointInTriangleStrict(p, a, b, c)) return false;
                    }
                }
            return true;
        }

        var ears = new SortedSet<int>();
        for (int i = 0; i < n; i++) if (IsEar(i)) ears.Add(i);
        var tris = new List<int>();
        int left = n, lowest = 0;      // lowest: a place still in the ring, the first of them
        void Remove(int slot)
        {
            uses[vertex[slot]]--;
            next[prev[slot]] = next[slot]; prev[next[slot]] = prev[slot];
            left--;
            if (slot == lowest) lowest = next[slot];
            ears.Remove(slot);
            foreach (int beside in new[] { prev[slot], next[slot] })
            {
                ears.Remove(beside);
                if (left > 3 && IsEar(beside)) ears.Add(beside);
            }
        }
        // (The first place still in the ring is the lowest-numbered one: places are only ever taken out.)
        int guard = 0;
        while (left > 3 && guard++ < 10 * n + 100)
        {
            if (ears.Count == 0)
            {
                // None remembered: every corner is asked again.
                for (int slot = lowest, k = 0; k < left; k++, slot = next[slot]) if (IsEar(slot)) ears.Add(slot);
            }
            if (ears.Count > 0)
            {
                int ear = ears.Min;
                tris.Add(vertex[prev[ear]]); tris.Add(vertex[ear]); tris.Add(vertex[next[ear]]);
                Remove(ear);
                continue;
            }
            // Degenerate input: remove the most collinear vertex and continue (or clip anyway), as EarClip does.
            int worst = lowest; double best = double.MaxValue;
            for (int slot = lowest, k = 0; k < left; k++, slot = next[slot])
            {
                Vec2d a = verts[vertex[prev[slot]]], b = verts[vertex[slot]], c = verts[vertex[next[slot]]];
                double cr = Math.Abs(Vec2d.Cross(b - a, c - b));
                if (cr < best) { best = cr; worst = slot; }
            }
            if (best > 1e-12)
            {
                int ip = vertex[prev[worst]], inx = vertex[next[worst]];
                if (Vec2d.Cross(verts[vertex[worst]] - verts[ip], verts[inx] - verts[vertex[worst]]) > 0) { tris.Add(ip); tris.Add(vertex[worst]); tris.Add(inx); }
            }
            Remove(worst);
        }
        if (left == 3)
        {
            int s0 = lowest, s1 = next[s0], s2 = next[s1];
            if (Vec2d.Cross(verts[vertex[s1]] - verts[vertex[s0]], verts[vertex[s2]] - verts[vertex[s1]]) > 1e-18) { tris.Add(vertex[s0]); tris.Add(vertex[s1]); tris.Add(vertex[s2]); }
        }
        return tris;
    }

    // Requires a, b, c counter-clockwise. Points on an edge count as inside (all three crosses >= 0), so a vertex
    // touching a candidate ear rejects it.
    private static bool PointInTriangleStrict(Vec2d p, Vec2d a, Vec2d b, Vec2d c)
    {
        var d1 = Vec2d.Cross(b - a, p - a); var d2 = Vec2d.Cross(c - b, p - b); var d3 = Vec2d.Cross(a - c, p - c);
        return d1 >= 0 && d2 >= 0 && d3 >= 0;
    }
}
