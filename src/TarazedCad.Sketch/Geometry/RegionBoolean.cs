using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

/// <summary>
/// Exact-curve 2D boolean: fills a set of oriented closed loops with the non-zero winding rule and returns the filled
/// area as regions (outer CCW, holes CW). Curves are split at every intersection, each piece is kept when the fill
/// state differs on its two sides, and the kept pieces are traced into boundaries with the filled side on the left.
/// The winding numbers beside a piece are exact: a ray from the piece's midpoint is intersected with the input curves
/// (re-aimed when it grazes a vertex or touches a curve tangentially), and curves running along the piece contribute
/// their orientation analytically — so slivers far thinner than any probe offset (nearly collinear tool-path stadiums,
/// touching glyphs) are classified correctly. Used for glyph contours (fonts are filled non-zero and
/// some, e.g. variable fonts, overlap their contours) and for the union of tool paths (engraving strokes widened by a
/// tool radius). The pieces are sub-curves of the inputs (lines, arcs, B-splines), so no geometry is approximated.
/// </summary>
public static class RegionBoolean
{
    private sealed class Piece
    {
        public Curve2d C = null!;
        public int V0, V1;
        public bool Dead;
    }

    /// <summary>Non-zero fill of <paramref name="loops"/>; <paramref name="tol"/> is the vertex-merge distance (mm).</summary>
    public static List<Region2d> FillNonZero(IReadOnlyList<Loop2d> loops, double tol = 1e-6)
    {
        var result = new List<Region2d>();
        // ---- input curves (closed curves split in two so every piece is open)
        var curves = new List<Curve2d>();
        var bounds = Box2d.Empty;
        foreach (var l in loops)
            foreach (var c in l.Segments)
            {
                if (c.IsClosed) { curves.Add(CurveMath.Sub(c, 0, 0.5)); curves.Add(CurveMath.Sub(c, 0.5, 1)); }
                else curves.Add(c);
                bounds.Add(ExactBounds(c));
            }
        if (curves.Count == 0 || bounds.IsEmpty) return result;
        double size = Math.Max(bounds.Size.Length, 1e-9);
        double eps = Math.Max(tol, 1e-9 * size);
        double tau = Math.Max(eps, size * 2e-6);   // polygonisation tolerance of the winding probes
        double delta = Math.Max(25 * tau, 50 * eps); // probe offset from a piece

        // ---- winding probes: the input loops as polygons
        var polys = new List<(List<Vec2d> P, Box2d B)>();
        foreach (var l in loops)
        {
            var p = l.ToPolygon(tau);
            if (p.Count < 3) continue;
            var b = Box2d.Empty; foreach (var q in p) b.Add(q);
            polys.Add((p, b));
        }
        // Winding number of p over the polygonised loops (Sunday's crossing rule: an upward edge with p on its left
        // counts +1, a downward edge with p on its right counts −1). Only the fallback when no exact ray works.
        int Winding(Vec2d p)
        {
            int w = 0;
            foreach (var (poly, b) in polys)
            {
                if (!b.Contains(p)) continue;
                for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                {
                    var a = poly[j]; var c = poly[i];
                    if (a.Y <= p.Y)
                    {
                        if (c.Y > p.Y && Vec2d.Cross(c - a, p - a) > 0) w++;
                    }
                    else if (c.Y <= p.Y && Vec2d.Cross(c - a, p - a) < 0) w--;
                }
            }
            return w;
        }

        // ---- split parameters (sweep over x-sorted bounding boxes)
        int n = curves.Count, n0 = n;
        var boxes = curves.Select(ExactBounds).ToArray();
        var order = Enumerable.Range(0, n).OrderBy(i => boxes[i].Min.X).ToArray();
        var splits = curves.Select(_ => new List<double> { 0, 1 }).ToArray();
        for (int oi = 0; oi < n; oi++)
        {
            int i = order[oi];
            for (int oj = oi + 1; oj < n; oj++)
            {
                int j = order[oj];
                if (boxes[j].Min.X > boxes[i].Max.X + 2 * eps) break;
                if (!boxes[i].Overlaps(boxes[j], 2 * eps)) continue;
                foreach (var h in CurveMath.Intersect(curves[i], curves[j], eps)) { splits[i].Add(h.TA); splits[j].Add(h.TB); }
            }
        }

        // ---- pieces and merged vertices (spatial hash)
        var verts = new List<Vec2d>();
        var grid = new Dictionary<(long, long), List<int>>();
        double cell = 8 * eps;
        int Vertex(Vec2d p)
        {
            long gx = (long)Math.Floor(p.X / cell), gy = (long)Math.Floor(p.Y / cell);
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    if (grid.TryGetValue((gx + dx, gy + dy), out var l))
                        foreach (var v in l) if (Vec2d.Distance(verts[v], p) <= 4 * eps) return v;
            verts.Add(p);
            var key = (gx, gy);
            if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>();
            list.Add(verts.Count - 1);
            return verts.Count - 1;
        }
        var pieces = new List<Piece>();
        for (int i = 0; i < n; i++)
        {
            var g = curves[i];
            var ts = splits[i].Select(t => MathX.Clamp(t, 0, 1)).OrderBy(t => t).ToList();
            var uniq = new List<double>();
            foreach (var t in ts)
                if (uniq.Count == 0 || Vec2d.Distance(g.PointAt(uniq[^1]), g.PointAt(t)) > 4 * eps) uniq.Add(t);
            if (uniq.Count < 2) continue;
            uniq[0] = 0; uniq[^1] = 1;
            for (int k = 0; k + 1 < uniq.Count; k++)
            {
                var piece = uniq[k] == 0 && uniq[k + 1] == 1 ? g : CurveMath.Sub(g, uniq[k], uniq[k + 1]);
                int v0 = Vertex(piece.Start), v1 = Vertex(piece.End);
                if (v0 == v1 && piece.Length <= 8 * eps) continue;
                pieces.Add(new Piece { C = piece, V0 = v0, V1 = v1 });
            }
        }
        // Coincident pieces (shared boundaries, overlapping arcs of one circle): keep one.
        var byEnds = new Dictionary<(int, int), List<Piece>>();
        foreach (var p in pieces)
        {
            var key = p.V0 < p.V1 ? (p.V0, p.V1) : (p.V1, p.V0);
            if (!byEnds.TryGetValue(key, out var l)) byEnds[key] = l = new List<Piece>();
            var mid = p.C.PointAt(0.5);
            if (l.Any(q => Vec2d.Distance(q.C.PointAt(0.5), mid) <= 8 * eps)) { p.Dead = true; continue; }
            l.Add(p);
        }

        // ---- classify: keep pieces separating filled from empty, oriented with the fill on the left
        double rayLen = 2 * size + 1;
        // Winding number just left of a piece: cast a ray from the midpoint, roughly along the left normal, out past
        // the whole drawing, and add ±1 for every input curve it crosses (+1 when the curve crosses it right to left).
        // A hit at a curve end point or a near-tangent hit (|sin| < 1e-6) is ambiguous, so the next angle is tried;
        // null when all nine angles fail.
        int? ExactWindingLeft(Vec2d mid, Vec2d perp)
        {
            foreach (var ang in RayAngles)
            {
                var n = perp.Rotate(ang);
                var ray = new LineSeg2d(mid, mid + n * rayLen);
                var rb = ray.Bounds();
                int w = 0;
                bool bad = false;
                for (int ci = 0; ci < n0 && !bad; ci++)
                {
                    if (!boxes[ci].Overlaps(rb, 2 * eps)) continue;
                    foreach (var h in CurveMath.Intersect(ray, curves[ci], eps * 0.1))
                    {
                        if (h.TA * rayLen <= 4 * eps) continue;           // curves through the start: handled analytically
                        if (h.TB < 1e-9 || h.TB > 1 - 1e-9) { bad = true; break; } // through a vertex: re-aim
                        var dc = CurveMath.Deriv(curves[ci], h.TB);
                        double len = dc.Length;
                        if (len <= 0) { bad = true; break; }
                        double cr = Vec2d.Cross(n, dc / len);
                        if (Math.Abs(cr) < 1e-6) { bad = true; break; }     // tangent touch: re-aim
                        w += cr > 0 ? 1 : -1;
                    }
                }
                if (!bad) return w;
            }
            return null;
        }
        var kept = new List<(Curve2d C, int V0, int V1)>();
        foreach (var p in pieces)
        {
            if (p.Dead) continue;
            var mid = p.C.PointAt(0.5);
            var d = CurveMath.Deriv(p.C, 0.5);
            if (d.LengthSquared <= 0) d = p.C.End - p.C.Start;
            if (d.LengthSquared <= 0) continue;
            var dn = d.Normalized();
            var nrm = dn.Perp();
            bool left, right;
            if (ExactWindingLeft(mid, nrm) is int wl)
            {
                // Crossing the piece from left to right drops the winding by the orientations of the curves along it.
                int jump = 0;
                for (int ci = 0; ci < n0; ci++)
                {
                    if (!boxes[ci].Contains(mid, 4 * eps)) continue;
                    var (tc, _, dist) = CurveMath.Closest(curves[ci], mid);
                    if (dist > 4 * eps) continue;
                    jump += Vec2d.Dot(CurveMath.Deriv(curves[ci], tc), dn) >= 0 ? 1 : -1;
                }
                left = wl != 0; right = wl - jump != 0;
            }
            else
            {
                left = Winding(mid + nrm * delta) != 0; right = Winding(mid - nrm * delta) != 0;
            }
            // Filled on both sides or on neither: an interior or exterior piece, not part of the result boundary.
            if (left == right) continue;
            if (left) kept.Add((p.C, p.V0, p.V1));
            else kept.Add((p.C.Reversed(), p.V1, p.V0));
        }
        if (kept.Count == 0) return result;

        // ---- trace boundaries
        // Same face tracing as the sketch's region finder: angles of each kept piece where it leaves its start (out)
        // and, reversed, where it arrives at its end (in), with a bend term to order pieces that leave tangentially.
        int nk = kept.Count;
        var outAngle = new double[nk]; var outBend = new double[nk];
        var inAngle = new double[nk]; var inBend = new double[nk]; // reversed direction at the head
        for (int e = 0; e < nk; e++)
        {
            var c = kept[e].C;
            var d0 = CurveMath.Deriv(c, 0); var q0 = c.PointAt(0.002) - c.Start;
            outAngle[e] = MathX.WrapAngle(d0.LengthSquared > 0 ? d0.Angle : q0.Angle);
            outBend[e] = MathX.WrapAngleSigned((q0.LengthSquared > 0 ? q0.Angle : outAngle[e]) - outAngle[e]);
            var d1 = -CurveMath.Deriv(c, 1); var q1 = c.PointAt(0.998) - c.End;
            inAngle[e] = MathX.WrapAngle(d1.LengthSquared > 0 ? d1.Angle : q1.Angle);
            inBend[e] = MathX.WrapAngleSigned((q1.LengthSquared > 0 ? q1.Angle : inAngle[e]) - inAngle[e]);
        }
        var outgoing = new List<int>[verts.Count];
        for (int v = 0; v < verts.Count; v++) outgoing[v] = new List<int>();
        for (int e = 0; e < nk; e++) outgoing[kept[e].V0].Add(e);
        int Compare(double a1, double b1, double a2, double b2)
        {
            var diff = MathX.WrapAngleSigned(a1 - a2);
            if (Math.Abs(diff) > 1e-7) return a1.CompareTo(a2);
            return b1.CompareTo(b2);
        }
        int Next(int e)
        {
            var list = outgoing[kept[e].V1];
            if (list.Count == 0) return -1;
            if (list.Count == 1) return list[0];
            // First outgoing piece clockwise from the reversed incoming direction (the fill is on the left).
            int best = -1; double bestA = 0, bestB = 0;
            int bestBelow = -1; double belowA = 0, belowB = 0; // largest entry ordered before the twin
            double ta = inAngle[e], tb = inBend[e];
            foreach (var f in list)
            {
                if (Compare(outAngle[f], outBend[f], ta, tb) < 0)
                {
                    if (bestBelow < 0 || Compare(outAngle[f], outBend[f], belowA, belowB) > 0) { bestBelow = f; belowA = outAngle[f]; belowB = outBend[f]; }
                }
                if (best < 0 || Compare(outAngle[f], outBend[f], bestA, bestB) > 0) { best = f; bestA = outAngle[f]; bestB = outBend[f]; }
            }
            return bestBelow >= 0 ? bestBelow : best; // wrap around: the largest angle overall
        }
        var used = new bool[nk];
        var outers = new List<(Loop2d Loop, double Area, List<Vec2d> Poly)>();
        var holes = new List<(Loop2d Loop, Vec2d Probe)>();
        for (int e0 = 0; e0 < nk; e0++)
        {
            if (used[e0]) continue;
            var segs = new List<Curve2d>();
            int e = e0, guard = 0;
            bool ok = true;
            do
            {
                if (used[e]) { ok = false; break; }
                used[e] = true;
                segs.Add(kept[e].C);
                e = Next(e);
                if (e < 0 || ++guard > nk) { ok = false; break; }
            } while (e != e0);
            if (!ok || segs.Count == 0) continue;
            var loop = new Loop2d(segs);
            var poly = loop.ToPolygon(tau);
            if (poly.Count < 3) continue;
            double area = Polygon2d.SignedArea(poly);
            if (Math.Abs(area) <= eps * eps) continue;
            if (area > 0) outers.Add((loop, area, poly));
            else
            {
                // Probe just inside the filled side (left of the hole boundary = outside the hole).
                var c = segs[0];
                var d = CurveMath.Deriv(c, 0.5);
                var probe = c.PointAt(0.5) + d.Normalized().Perp() * delta;
                holes.Add((loop, probe));
            }
        }
        var holeLists = outers.Select(_ => new List<Loop2d>()).ToList();
        foreach (var (loop, probe) in holes)
        {
            int best = -1; double bestArea = double.MaxValue;
            for (int i = 0; i < outers.Count; i++)
            {
                if (outers[i].Area >= bestArea) continue;
                if (Polygon2d.Contains(outers[i].Poly, probe)) { best = i; bestArea = outers[i].Area; }
            }
            if (best >= 0) holeLists[best].Add(loop);
        }
        for (int i = 0; i < outers.Count; i++) result.Add(new Region2d(outers[i].Loop, holeLists[i]));
        return result;
    }

    /// <summary>
    /// Bounds that contain the whole curve (<see cref="Curve2d.Bounds"/> boxes a polyline, which lies inside convex arcs by
    /// up to its chord tolerance): arcs by their extreme angles, B-splines by their control polygon.
    /// </summary>
    internal static Box2d ExactBounds(Curve2d c)
    {
        var b = Box2d.Empty;
        switch (c)
        {
            case LineSeg2d l: b.Add(l.A); b.Add(l.B); return b;
            case CircleSeg2d ci: return ci.Bounds();
            case ArcSeg2d a:
                {
                    b.Add(a.Start); b.Add(a.End);
                    double lo = Math.Min(a.StartAngle, a.StartAngle + a.Sweep), hi = Math.Max(a.StartAngle, a.StartAngle + a.Sweep);
                    for (int k = (int)Math.Ceiling(lo / (Math.PI / 2)); k * (Math.PI / 2) <= hi; k++)
                        b.Add(a.Center + Vec2d.FromAngle(k * (Math.PI / 2), a.Radius));
                    return b;
                }
            case SplineSeg2d s:
                foreach (var p in s.ControlPoints) b.Add(p);
                return b;
            default:
                {
                    var bb = c.Bounds();
                    var pad = new Vec2d(1e-3, 1e-3) + bb.Size * 0.01;
                    return new Box2d(bb.Min - pad, bb.Max + pad);
                }
        }
    }

    /// <summary>Ray directions (radians from the left normal) tried for exact winding numbers.</summary>
    private static readonly double[] RayAngles = { 0, 0.3141, -0.2718, 0.5772, -0.4669, 0.7071, -0.6931, 1.0472, -0.9 };

    /// <summary>
    /// The area swept by a round tool of radius <paramref name="radius"/> along open or closed polylines: the union of
    /// one stadium (capsule) per segment, i.e. the strokes offset with round caps and round joins.
    /// </summary>
    public static List<Region2d> StrokeOutline(IEnumerable<IReadOnlyList<Vec2d>> strokes, double radius, double tol = 1e-6)
    {
        if (!(radius > 0)) throw new ArgumentException("The stroke width must be positive.");
        var loops = new List<Loop2d>();
        foreach (var s in strokes)
        {
            var pts = Simplify(s, radius * 1e-3);
            if (pts.Count == 1) { loops.Add(new Loop2d(new CircleSeg2d(pts[0], radius))); continue; }
            for (int i = 0; i + 1 < pts.Count; i++) loops.Add(Capsule(pts[i], pts[i + 1], radius));
        }
        return FillNonZero(loops, tol);
    }

    /// <summary>Counter-clockwise stadium around segment a→b.</summary>
    public static Loop2d Capsule(Vec2d a, Vec2d b, double r)
    {
        var d = b - a;
        var ang = d.Angle;
        var nrm = d.Normalized().Perp();
        return new Loop2d(
            new LineSeg2d(a - nrm * r, b - nrm * r),
            new ArcSeg2d(b, r, ang - Math.PI / 2, Math.PI),
            new LineSeg2d(b + nrm * r, a + nrm * r),
            new ArcSeg2d(a, r, ang + Math.PI / 2, Math.PI));
    }

    /// <summary>Drops duplicate points and merges collinear runs (within <paramref name="tol"/>).</summary>
    private static List<Vec2d> Simplify(IReadOnlyList<Vec2d> s, double tol)
    {
        var pts = new List<Vec2d>();
        foreach (var p in s) if (pts.Count == 0 || Vec2d.Distance(pts[^1], p) > tol) pts.Add(p);
        if (pts.Count <= 2) return pts;
        var outp = new List<Vec2d> { pts[0] };
        for (int i = 1; i + 1 < pts.Count; i++)
        {
            var a = outp[^1]; var b = pts[i]; var c = pts[i + 1];
            var ac = c - a; double len = ac.Length;
            bool collinear = len > 0 && Math.Abs(Vec2d.Cross(ac, b - a)) / len <= tol && Vec2d.Dot(b - a, ac) > 0 && Vec2d.Dot(c - b, ac) > 0;
            if (!collinear) outp.Add(b);
        }
        outp.Add(pts[^1]);
        return outp;
    }
}
