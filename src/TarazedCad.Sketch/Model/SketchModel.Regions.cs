using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

public sealed partial class SketchModel
{
    /// <summary>
    /// Edge of the planar arrangement: one piece of a sketch curve between two intersection vertices (V0 at the piece's
    /// start, V1 at its end; equal for a closed loop).
    /// </summary>
    private sealed class ArrEdge
    {
        public int V0, V1;
        public Curve2d Piece = null!;
        public int CurveId;
        public bool Removed;
    }

    /// <summary>Uniform grid over boxes for point queries (boxes spanning very many cells are kept in a separate list).</summary>
    private sealed class BoxGrid
    {
        private readonly Dictionary<(long, long), List<int>> _cells = new();
        private readonly List<int> _big = new();
        private readonly double _cell;

        public BoxGrid(Box2d[] boxes, double pad)
        {
            var sizes = boxes.Where(b => !b.IsEmpty).Select(b => Math.Max(b.Max.X - b.Min.X, b.Max.Y - b.Min.Y)).OrderBy(s => s).ToList();
            _cell = Math.Max(sizes.Count > 0 ? sizes[sizes.Count / 2] : 1, pad * 4);
            if (!(_cell > 0) || !double.IsFinite(_cell)) _cell = 1;
            for (int i = 0; i < boxes.Length; i++)
            {
                var b = boxes[i];
                if (b.IsEmpty) continue;
                long x0 = C(b.Min.X - pad), x1 = C(b.Max.X + pad), y0 = C(b.Min.Y - pad), y1 = C(b.Max.Y + pad);
                if ((x1 - x0 + 1) * (y1 - y0 + 1) > 256) { _big.Add(i); continue; }
                for (long x = x0; x <= x1; x++)
                    for (long y = y0; y <= y1; y++)
                    {
                        if (!_cells.TryGetValue((x, y), out var l)) _cells[(x, y)] = l = new List<int>();
                        l.Add(i);
                    }
            }
        }

        private long C(double v) => (long)Math.Floor(v / _cell);

        /// <summary>Indices of boxes that may contain p (each at most once).</summary>
        public IEnumerable<int> Query(Vec2d p)
        {
            if (_cells.TryGetValue((C(p.X), C(p.Y)), out var l)) foreach (var i in l) yield return i;
            foreach (var i in _big) yield return i;
        }
    }

    /// <summary>
    /// Closed profiles of the sketch, as Fusion detects them: the planar arrangement of all non-construction curves is
    /// split at every intersection, dangling edges are dropped and each bounded face becomes a region. Faces of separate
    /// curve groups nested inside a face become its holes (islands remain separate regions). Regions are normalised
    /// (outer CCW, holes CW). <paramref name="tol"/> is the vertex-merge distance in mm.
    /// </summary>
    public List<Region2d> FindRegions(double tol = 1e-6)
    {
        var curves = ProfileCurves().ToList();
        var result = new List<Region2d>();
        if (curves.Count == 0) return result;
        var bounds = Box2d.Empty;
        foreach (var (_, g) in curves) bounds.Add(g.Bounds());
        double size = Math.Max(bounds.Size.Length, 1e-9);
        // Working tolerance (mm): the requested one, but at least 1e-9 of the sketch diagonal. Derived distances below:
        // 2 eps for box overlap, 4 eps for merging vertices and split points, 8 eps for duplicate edges.
        double eps = Math.Max(tol, 1e-9 * size);

        // Bounds are computed once (Curve2d.Bounds tessellates curved segments); candidate pairs come from a sweep over
        // x-sorted boxes so large imported sketches stay fast. The pairs and their order match the all-pairs loops exactly.
        var boxes = curves.Select(c => c.Curve.Bounds()).ToArray();
        var byMinX = Enumerable.Range(0, curves.Count).OrderBy(i => boxes[i].Min.X).ToArray();

        // 1. Split parameters.
        // Each curve collects the parameters (t ∈ [0, 1]) where it must be cut: its own ends, its intersections with
        // every other curve, and points where another curve's end touches it. Box pairs come from sweep-and-prune:
        // boxes sorted by min x, and the inner loop stops once a box starts right of the current one's max x.
        var splits = curves.Select(c => new List<double>()).ToList();
        var partners = curves.Select(_ => new List<int>()).ToArray();
        for (int k = 0; k < byMinX.Length; k++)
        {
            int i = byMinX[k];
            for (int k2 = k + 1; k2 < byMinX.Length; k2++)
            {
                int j = byMinX[k2];
                if (boxes[j].Min.X > boxes[i].Max.X + eps * 2) break;
                if (!boxes[i].Overlaps(boxes[j], eps * 2)) continue;
                if (i < j) partners[i].Add(j); else partners[j].Add(i);
            }
        }
        for (int i = 0; i < curves.Count; i++)
        {
            var gi = curves[i].Curve;
            if (!gi.IsClosed) { splits[i].Add(0); splits[i].Add(1); }
            partners[i].Sort();
            foreach (var j in partners[i])
            {
                var gj = curves[j].Curve;
                foreach (var h in CurveMath.Intersect(gi, gj, eps)) { splits[i].Add(h.TA); splits[j].Add(h.TB); }
            }
        }
        // End points touching other curves (T junctions) — robust against tolerance differences in the intersectors.
        var boxGrid = new BoxGrid(boxes, eps * 2);
        for (int i = 0; i < curves.Count; i++)
        {
            var gi = curves[i].Curve;
            if (gi.IsClosed) continue;
            foreach (var p in new[] { gi.Start, gi.End })
            {
                var cand = new List<int>();
                foreach (var j in boxGrid.Query(p)) if (j != i && boxes[j].Contains(p, eps * 2)) cand.Add(j);
                cand.Sort();
                foreach (var j in cand)
                {
                    var (t, _, d) = CurveMath.Closest(curves[j].Curve, p);
                    if (d <= eps) splits[j].Add(t);
                }
            }
        }

        // 2. Pieces and vertices (hashed lookup returning the lowest-index vertex within reach, as a linear scan would).
        List<Vec2d> verts = new();
        Dictionary<(long, long), List<int>> vgrid = new();
        double vcell = eps * 4;
        int Vertex(Vec2d p)
        {
            long cx = (long)Math.Floor(p.X / vcell), cy = (long)Math.Floor(p.Y / vcell);
            int found = -1;
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    if (vgrid.TryGetValue((cx + dx, cy + dy), out var l))
                        foreach (var v in l) if ((found < 0 || v < found) && Vec2d.Distance(verts[v], p) <= eps * 4) found = v;
            if (found >= 0) return found;
            verts.Add(p);
            if (!vgrid.TryGetValue((cx, cy), out var own)) vgrid[(cx, cy)] = own = new List<int>();
            own.Add(verts.Count - 1);
            return verts.Count - 1;
        }
        var edges = new List<ArrEdge>();
        // One place for each corner. The pieces that meet at a corner each end where their own curve says, and those
        // places agree only as far as the sketch is solved and the crossing was worked out: a line that ends "on" a
        // circle ends a hair off it, and the circle is cut where the line really crosses it, a hair along. Left so,
        // the profile on one side of the line has that corner in one place and the profile on the other side in the
        // other, and two bodies extruded from them do not quite share an edge. So each corner gets one place, and
        // the straight pieces, which can end anywhere, are redrawn to it (below, once all the pieces are known). The
        // place is the end of a curved piece if one ends there, since an arc cannot be moved off its own circle; else
        // a point within a line that runs on through the corner, so that line stays straight; else the first seen.
        List<Vec2d> cornerAt = new();
        List<int> cornerRank = new();
        void Place(int v, Vec2d p, int r)
        {
            while (cornerAt.Count <= v) { cornerAt.Add(verts[cornerAt.Count]); cornerRank.Add(-1); }
            if (r > cornerRank[v]) { cornerRank[v] = r; cornerAt[v] = p; }
        }
        void AddPiece(Curve2d piece, int curveId, bool closedLoop, bool withinAtStart = false, bool withinAtEnd = false)
        {
            if (!closedLoop && Vec2d.Distance(piece.Start, piece.End) <= eps * 4 && piece.Length <= eps * 8) return;
            var v0 = Vertex(piece.Start);
            var v1 = closedLoop ? v0 : Vertex(piece.End);
            if (v0 == v1 && !closedLoop && piece.Length <= eps * 8) return;
            bool straight = piece is LineSeg2d;
            Place(v0, piece.Start, !straight ? 2 : withinAtStart ? 1 : 0);
            if (!closedLoop) Place(v1, piece.End, !straight ? 2 : withinAtEnd ? 1 : 0);
            edges.Add(new ArrEdge { V0 = v0, V1 = v1, Piece = piece, CurveId = curveId });
        }
        for (int i = 0; i < curves.Count; i++)
        {
            var (cid, g) = curves[i];
            var ts = splits[i].Select(t => MathX.Clamp(t, 0, 1)).OrderBy(t => t).ToList();
            // Dedupe by position along the curve.
            var uniq = new List<double>();
            foreach (var t in ts)
                if (uniq.Count == 0 || Vec2d.Distance(g.PointAt(uniq[^1]), g.PointAt(t)) > eps * 4) uniq.Add(t);
            if (g.IsClosed)
            {
                if (uniq.Count > 1 && Vec2d.Distance(g.PointAt(uniq[0]), g.PointAt(uniq[^1])) <= eps * 4) uniq.RemoveAt(uniq.Count - 1);
                if (uniq.Count == 0)
                {
                    AddPiece(g, cid, true);
                    continue;
                }
                if (uniq.Count == 1)
                {
                    // Touched at a single point: one closed piece starting there.
                    AddPiece(CurveMath.Sub(g, uniq[0], uniq[0] + 1), cid, true);
                    continue;
                }
                for (int k = 0; k < uniq.Count; k++)
                {
                    var t0 = uniq[k]; var t1 = k + 1 < uniq.Count ? uniq[k + 1] : uniq[0] + 1;
                    AddPiece(CurveMath.Sub(g, t0, t1), cid, false);
                }
            }
            else
            {
                if (uniq.Count < 2) continue;
                for (int k = 0; k + 1 < uniq.Count; k++) AddPiece(uniq[k] == 0 && uniq[k + 1] == 1 ? g : CurveMath.Sub(g, uniq[k], uniq[k + 1]), cid, false, uniq[k] > 0, uniq[k + 1] < 1);
            }
        }
        // The straight pieces redrawn from corner to corner.
        foreach (var e in edges)
            if (e.Piece is LineSeg2d line && e.V0 != e.V1 && (line.Start != cornerAt[e.V0] || line.End != cornerAt[e.V1]))
                e.Piece = new LineSeg2d(cornerAt[e.V0], cornerAt[e.V1]);
        // Duplicate edges (overlapping curves): only edges between the same two vertices can match.
        foreach (var group in Enumerable.Range(0, edges.Count).GroupBy(k => (Math.Min(edges[k].V0, edges[k].V1), Math.Max(edges[k].V0, edges[k].V1))))
        {
            var idx = group.ToList();
            if (idx.Count < 2) continue;
            for (int a = 0; a < idx.Count; a++)
            {
                if (edges[idx[a]].Removed) continue;
                for (int b = a + 1; b < idx.Count; b++)
                {
                    var ea = edges[idx[a]]; var eb = edges[idx[b]];
                    if (eb.Removed) continue;
                    if (Vec2d.Distance(ea.Piece.PointAt(0.5), eb.Piece.PointAt(0.5)) <= eps * 8) eb.Removed = true;
                }
            }
        }

        // 3. Prune dangling edges.
        // An edge with an end of degree 1 cannot bound a face; removing it may expose another, so repeat until stable.
        var deg = new int[verts.Count];
        foreach (var e in edges) if (!e.Removed) { deg[e.V0]++; deg[e.V1]++; }
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var e in edges)
            {
                if (e.Removed) continue;
                if (deg[e.V0] <= 1 || deg[e.V1] <= 1) { e.Removed = true; deg[e.V0]--; deg[e.V1]--; changed = true; }
            }
        }
        var live = edges.Where(e => !e.Removed).ToList();
        if (live.Count == 0) return result;

        // 4. Half-edges sorted around vertices.
        // Half-edge h = 2 × edge + direction: even = along the piece (V0 → V1), odd = reversed; h ^ 1 is the twin.
        // Outgoing half-edges at each vertex are sorted counter-clockwise by the angle of their tangent as they leave.
        int nh = live.Count * 2;
        Curve2d HalfCurve(int h) => (h & 1) == 0 ? live[h >> 1].Piece : live[h >> 1].Piece.Reversed();
        int Tail(int h) => (h & 1) == 0 ? live[h >> 1].V0 : live[h >> 1].V1;
        int Head(int h) => (h & 1) == 0 ? live[h >> 1].V1 : live[h >> 1].V0;
        var tangentAngle = new double[nh]; var chordAngle = new double[nh];
        for (int h = 0; h < nh; h++)
        {
            var piece = live[h >> 1].Piece;
            bool fwd = (h & 1) == 0;
            // Tangent angle at the start of the half-edge, and the angle of a short chord (0.2 % along the piece) used
            // to break ties between pieces that leave tangentially (e.g. a line and an arc tangent to it).
            var d = fwd ? CurveMath.Deriv(piece, 0) : -CurveMath.Deriv(piece, 1);
            var start = fwd ? piece.Start : piece.End;
            var q = piece.PointAt(fwd ? 0.002 : 0.998) - start;
            tangentAngle[h] = MathX.WrapAngle(d.LengthSquared > 0 ? d.Angle : q.Angle);
            // A direction a hair short of a full turn is the direction 0, and has to sort beside it: a circle that
            // touches a level line from above leaves the point of touch along the line, at an angle of 0 for the
            // line and of 2π less a rounding error for the circle. Compared as numbers those are a turn apart, the
            // circle's piece sorted to the far end of the list, on the wrong side of the line, and the profiles
            // round the touch were lost (a circle set exactly against the lower side of a rectangle left no
            // profile at all).
            if (tangentAngle[h] > MathX.TwoPi - 1e-7) tangentAngle[h] -= MathX.TwoPi;
            chordAngle[h] = MathX.WrapAngle(q.LengthSquared > 0 ? q.Angle : tangentAngle[h]);
        }
        int Compare(int a, int b)
        {
            var da = tangentAngle[a]; var db = tangentAngle[b];
            var diff = MathX.WrapAngleSigned(da - db);
            if (Math.Abs(diff) > 1e-7) return da.CompareTo(db);
            // Tangent edges leave in the same direction: order by where they bend.
            var ca = MathX.WrapAngleSigned(chordAngle[a] - da); var cb = MathX.WrapAngleSigned(chordAngle[b] - db);
            return ca.CompareTo(cb);
        }
        var outgoing = new List<int>[verts.Count];
        for (int v = 0; v < verts.Count; v++) outgoing[v] = new List<int>();
        for (int h = 0; h < nh; h++) outgoing[Tail(h)].Add(h);
        var posInVertex = new int[nh];
        foreach (var list in outgoing)
        {
            list.Sort(Compare);
            for (int i = 0; i < list.Count; i++) posInVertex[list[i]] = i;
        }
        // Next half-edge around the face on the left of h: at h's head, the outgoing half-edge just clockwise of the
        // way back (the twin), i.e. the sharpest left turn.
        int Next(int h)
        {
            var v = Head(h);
            var twin = h ^ 1;
            var list = outgoing[v];
            var i = posInVertex[twin];
            return list[(i - 1 + list.Count) % list.Count];
        }

        // 5. Trace face cycles.
        // Every half-edge belongs to exactly one cycle. Counter-clockwise cycles (positive area) are bounded faces;
        // clockwise ones are the outside boundary of a connected group of curves. Areas use a chord of 1e-4 × size.
        var visited = new bool[nh];
        var faces = new List<(Loop2d Loop, double Area, int Vertex)>();
        var outers = new List<(Loop2d Loop, double Area, int Vertex)>();
        double chord = Math.Max(size * 1e-4, 1e-6);
        for (int h0 = 0; h0 < nh; h0++)
        {
            if (visited[h0]) continue;
            var segs = new List<Curve2d>();
            var ids = new List<int>();
            int h = h0, guard = 0;
            while (!visited[h] && guard++ <= nh)
            {
                visited[h] = true;
                segs.Add(HalfCurve(h));
                ids.Add(live[h >> 1].CurveId);
                h = Next(h);
            }
            if (h != h0) continue; // malformed cycle
            // Each segment keeps the id of the sketch curve it is a piece of: a profile is known again by the curves
            // around it, and an extrude's side faces are named after them.
            var loop = new Loop2d(segs) { CurveIds = ids };
            var area = loop.SignedArea(chord);
            if (Math.Abs(area) <= eps * eps) continue;
            if (area > 0) faces.Add((loop, area, Tail(h0)));
            else outers.Add((loop, area, Tail(h0)));
        }

        // 6. Nesting: connected components, each component's outer boundary becomes a hole of the smallest face around it.
        var parent = Enumerable.Range(0, verts.Count).ToArray();
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        foreach (var e in live) { var a = Find(e.V0); var b = Find(e.V1); if (a != b) parent[a] = b; }
        var holes = faces.Select(_ => new List<Loop2d>()).ToList();
        var faceBounds = faces.Select(f => f.Loop.Bounds()).ToArray();
        var facePolys = new List<Vec2d>?[faces.Count];
        foreach (var grp in outers.GroupBy(o => Find(o.Vertex)))
        {
            var outer = grp.OrderBy(o => o.Area).First(); // most negative = enclosing boundary of the component
            var testPoint = verts[outer.Vertex];
            int best = -1; double bestArea = double.MaxValue;
            for (int f = 0; f < faces.Count; f++)
            {
                if (Find(faces[f].Vertex) == grp.Key) continue;
                if (faces[f].Area >= bestArea) continue;
                if (!faceBounds[f].Contains(testPoint)) continue;
                if (Polygon2d.Contains(facePolys[f] ??= faces[f].Loop.ToPolygon(chord), testPoint)) { best = f; bestArea = faces[f].Area; }
            }
            if (best >= 0) holes[best].Add(outer.Loop);
        }
        for (int f = 0; f < faces.Count; f++) result.Add(new Region2d(faces[f].Loop, holes[f]).Normalized());

        // Deterministic order: by bounding box, then area.
        // Box corners are bucketed to 1000 eps so tiny numeric differences do not reorder the regions.
        return result
            .OrderBy(r => Math.Round(r.Bounds().Min.X / eps / 1000))
            .ThenBy(r => Math.Round(r.Bounds().Min.Y / eps / 1000))
            .ThenByDescending(r => r.Area(chord))
            .ToList();
    }
}
