using TarazedCad.Dxf;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

/// <summary>How imported curve ends that meet are connected.</summary>
public enum SketchJoinMode
{
    /// <summary>Ends within the tolerance share one sketch point (what the line tool does when chaining). No solver cost.</summary>
    Merge,
    /// <summary>
    /// Every curve keeps its own end points, snapped together and tied with Coincident constraints (one fewer than the
    /// points meeting there, so nothing is over-constrained). Each joined chain becomes one solver block: use for small files.
    /// </summary>
    Constrain,
}

/// <summary>A curve to import (sketch coordinates, mm).</summary>
public sealed class SketchImportCurve
{
    public required Curve2d Curve { get; init; }
    public bool Construction { get; init; }
    /// <summary>Fit points of a spline, when known: used if the sketch's fit-point interpolation reproduces the curve.</summary>
    public IReadOnlyList<Vec2d>? FitPoints { get; init; }
}

public sealed class SketchImportOptions
{
    /// <summary>Curve ends closer than this (mm) are joined so profiles close.</summary>
    public double JoinTolerance { get; set; } = 0.01;
    public SketchJoinMode Join { get; set; } = SketchJoinMode.Merge;
    /// <summary>Drop curves that exactly repeat another one (common in DXF exports) and points that repeat a point.</summary>
    public bool RemoveDuplicates { get; set; } = true;
}

public sealed class SketchImportResult
{
    public List<int> CurveIds { get; } = new();
    public List<int> PointIds { get; } = new();
    /// <summary>Curve ends that were joined to another curve end (each end counted once).</summary>
    public int JoinedEnds { get; set; }
    /// <summary>Curve ends that meet no other curve end (open profile ends).</summary>
    public int OpenEnds { get; set; }
    public int Duplicates { get; set; }
    /// <summary>Curves that collapsed to nothing (zero length, or both ends joined into one point).</summary>
    public int Degenerate { get; set; }
    public int CoincidentConstraints { get; set; }
    public int FitPointSplines { get; set; }
    public int ControlPointSplines { get; set; }
    /// <summary>Splines that were exact lines, arcs or circles and were imported as such.</summary>
    public int SimplifiedSplines { get; set; }
    public override string ToString() =>
        $"{CurveIds.Count} curve(s), {PointIds.Count} point(s); joined {JoinedEnds} end(s), {OpenEnds} open end(s)"
        + (Duplicates > 0 ? $", {Duplicates} duplicate(s) dropped" : "") + (Degenerate > 0 ? $", {Degenerate} degenerate" : "");
}

/// <summary>
/// Adds external 2D geometry (DXF, other importers) to a sketch: lines, arcs, circles, ellipses and splines exactly
/// (control-point splines unless the sketch's fit-point interpolation reproduces them), with curve ends joined within a
/// tolerance so profiles close. Arcs whose ends move while joining keep their radius (the centre follows), so the sketch
/// stays solved. Runs in O(n) (grid hashing) and adds entities in bulk.
/// </summary>
public static class SketchImporter
{
    private enum Kind { Line, Arc, Circle, Ellipse, EllipseArc, Spline }

    private sealed class Item
    {
        public Kind Kind;
        public Curve2d Geo = null!;
        public bool Construction;
        public List<Vec2d>? Fit;          // fit-point spline
        public int Start = -1, End = -1;  // end slots
    }

    /// <summary>End point slot: position and rigidity (who keeps its exact position when ends are joined).</summary>
    private sealed class Slot { public Vec2d P; public int Priority; public int Cluster; public int PointId = -1; }

    public static SketchImportResult Import(SketchModel m, IReadOnlyList<SketchImportCurve> curves, IReadOnlyList<Vec2d>? points = null, SketchImportOptions? options = null)
    {
        var o = options ?? new SketchImportOptions();
        var res = new SketchImportResult();
        var box = Box2d.Empty;
        foreach (var c in curves) box.Add(c.Curve.Bounds());
        if (points != null) foreach (var p in points) box.Add(p);
        double size = box.IsEmpty ? 1 : Math.Max(box.Size.Length, 1e-9);
        double eps = Math.Max(1e-9 * size, 1e-12);
        double tol = Math.Max(o.JoinTolerance, eps);

        // 1. Normalise curves.
        var items = new List<Item>();
        var seen = new HashSet<string>();
        foreach (var src in curves)
        {
            foreach (var it in Normalise(src, eps, res))
            {
                if (o.RemoveDuplicates && !seen.Add(Key(it.Geo, eps))) { res.Duplicates++; continue; }
                items.Add(it);
            }
        }

        // 2. End slots (slot 2k and 2k+1 are the two ends of one curve).
        var slots = new List<Slot>();
        int AddSlot(Vec2d p, int priority) { slots.Add(new Slot { P = p, Priority = priority }); return slots.Count - 1; }
        foreach (var it in items)
        {
            if (it.Geo.IsClosed) continue;
            int pr = it.Kind switch { Kind.EllipseArc => 3, Kind.Arc => 2, Kind.Spline => 1, _ => 0 };
            it.Start = AddSlot(it.Geo.Start, pr);
            it.End = AddSlot(it.Geo.End, pr);
        }

        // 3. Join ends. Coincident ends (within ~1e-9 of the drawing size) always merge; the tolerance only closes gaps: a
        //    pair is joined when one side is still a dangling end, nearest pairs first, and never the two ends of one curve
        //    (so finely tessellated polylines with segments shorter than the tolerance are not collapsed).
        var parent = Enumerable.Range(0, slots.Count).ToArray();
        var members = Enumerable.Range(0, slots.Count).Select(i => new List<int> { i }).ToArray();
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        bool Union(int i, int j, bool gap)
        {
            int a = Find(i), b = Find(j);
            if (a == b) return false;
            if (gap && members[a].Count > 1 && members[b].Count > 1) return false;
            var (small, big) = members[a].Count <= members[b].Count ? (a, b) : (b, a);
            foreach (var s in members[small]) if (Find(s ^ 1) == big) return false; // both ends of one curve
            parent[small] = big;
            members[big].AddRange(members[small]);
            members[small].Clear();
            return true;
        }
        var grid = new Dictionary<(long, long), List<int>>();
        (long, long) Cell(Vec2d p) => ((long)Math.Floor(p.X / tol), (long)Math.Floor(p.Y / tol));
        var gaps = new List<(double D, int I, int J)>();
        for (int i = 0; i < slots.Count; i++)
        {
            var (cx, cy) = Cell(slots[i].P);
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    if (grid.TryGetValue((cx + dx, cy + dy), out var list))
                        foreach (var j in list)
                        {
                            if (j == (i ^ 1)) continue;
                            var d = Vec2d.Distance(slots[i].P, slots[j].P);
                            if (d <= eps) Union(i, j, false);
                            else if (d <= tol) gaps.Add((d, i, j));
                        }
            if (!grid.TryGetValue((cx, cy), out var own)) grid[(cx, cy)] = own = new List<int>();
            own.Add(i);
        }
        foreach (var (_, i, j) in gaps.OrderBy(g => g.D)) Union(i, j, true);
        var clusters = new Dictionary<int, List<int>>();
        for (int i = 0; i < slots.Count; i++)
        {
            var r = Find(i);
            slots[i].Cluster = r;
            if (!clusters.TryGetValue(r, out var l)) clusters[r] = l = new List<int>();
            l.Add(i);
        }
        // Representative position: the most rigid member (first one of that rank).
        var rep = new Dictionary<int, Vec2d>();
        foreach (var (key, cl) in clusters)
        {
            var best = cl.OrderByDescending(s => slots[s].Priority).ThenBy(s => s).First();
            rep[key] = slots[best].P;
            if (cl.Count > 1) res.JoinedEnds += cl.Count;
            else res.OpenEnds++;
        }

        // 4. Entities, added in bulk (the model's documented direct-edit path; Touch() at the end).
        int next = Math.Max(m.NextId, MaxId(m) + 1);
        int pointsBefore = m.Points.Count;
        int NewPoint(Vec2d p) { var id = next++; m.Points.Add(new SkPoint { Id = id, X = p.X, Y = p.Y }); return id; }
        int EndPoint(int slot)
        {
            var s = slots[slot];
            var pos = rep[s.Cluster];
            if (o.Join == SketchJoinMode.Constrain) return s.PointId = NewPoint(pos);
            var first = clusters[s.Cluster][0];
            if (slots[first].PointId < 0) slots[first].PointId = NewPoint(pos);
            return s.PointId = slots[first].PointId;
        }
        int AddCurve(SkCurve c) { c.Id = next++; m.Curves.Add(c); res.CurveIds.Add(c.Id); return c.Id; }

        foreach (var it in items)
        {
            switch (it.Kind)
            {
                case Kind.Line:
                    {
                        int a = EndPoint(it.Start), b = EndPoint(it.End);
                        if (a == b || Vec2d.Distance(rep[slots[it.Start].Cluster], rep[slots[it.End].Cluster]) <= eps) { res.Degenerate++; break; }
                        AddCurve(new SkCurve { Type = SkCurveType.Line, PointIds = new() { a, b }, Construction = it.Construction });
                        break;
                    }
                case Kind.Arc:
                    {
                        var arc = (ArcSeg2d)it.Geo;
                        var s = rep[slots[it.Start].Cluster]; var e = rep[slots[it.End].Cluster];
                        if (Vec2d.Distance(s, e) <= eps) { res.Degenerate++; break; }
                        var c = Recenter(arc, s, e);
                        int pc = NewPoint(c), ps = EndPoint(it.Start), pe = EndPoint(it.End);
                        AddCurve(new SkCurve { Type = SkCurveType.Arc, PointIds = new() { pc, ps, pe }, Ccw = true, Radius = Vec2d.Distance(c, s), Construction = it.Construction });
                        break;
                    }
                case Kind.Circle:
                    {
                        var ci = (CircleSeg2d)it.Geo;
                        AddCurve(new SkCurve { Type = SkCurveType.Circle, PointIds = new() { NewPoint(ci.Center) }, Radius = ci.Radius, Construction = it.Construction });
                        break;
                    }
                case Kind.Ellipse:
                case Kind.EllipseArc:
                    {
                        var el = (EllipseSeg2d)it.Geo;
                        if (it.Kind == Kind.EllipseArc && Vec2d.Distance(rep[slots[it.Start].Cluster], rep[slots[it.End].Cluster]) <= eps) { res.Degenerate++; break; }
                        var ids = new List<int> { NewPoint(el.Center), NewPoint(el.Center + Vec2d.FromAngle(el.Rotation, el.MajorRadius)) };
                        if (it.Kind == Kind.EllipseArc) { ids.Add(EndPoint(it.Start)); ids.Add(EndPoint(it.End)); }
                        AddCurve(new SkCurve { Type = SkCurveType.Ellipse, PointIds = ids, Radius = el.MajorRadius, MinorRadius = el.MinorRadius, Ccw = true, Construction = it.Construction });
                        break;
                    }
                case Kind.Spline:
                    {
                        var sp = (SplineSeg2d)it.Geo;
                        bool closed = sp.IsClosed;
                        var pts = it.Fit ?? sp.ControlPoints;
                        var ids = new List<int>(pts.Count);
                        for (int k = 0; k < pts.Count; k++)
                        {
                            if (closed && k == pts.Count - 1) { ids.Add(ids[0]); break; }
                            if (!closed && k == 0) ids.Add(EndPoint(it.Start));
                            else if (!closed && k == pts.Count - 1) ids.Add(EndPoint(it.End));
                            else ids.Add(NewPoint(pts[k]));
                        }
                        if (!closed && ids[0] == ids[^1] && ids.Count <= 3) { res.Degenerate++; break; }
                        var c = new SkCurve { Type = SkCurveType.Spline, PointIds = ids, Construction = it.Construction };
                        if (it.Fit == null)
                        {
                            c.Nurbs = SketchModel.MakeNurbs(ids.Count, sp.Degree, sp.Knots, sp.Weights.Count == sp.ControlPoints.Count ? sp.Weights : null);
                            res.ControlPointSplines++;
                        }
                        else res.FitPointSplines++;
                        AddCurve(c);
                        break;
                    }
            }
        }

        // 5. Coincident constraints (Constrain mode): a chain per cluster, never redundant.
        var constraints = new List<(int, int)>();
        if (o.Join == SketchJoinMode.Constrain)
            foreach (var cl in clusters.Values)
            {
                var ids = cl.Select(s => slots[s].PointId).Where(id => id >= 0).Distinct().ToList();
                for (int i = 1; i < ids.Count; i++) constraints.Add((ids[i - 1], ids[i]));
            }

        // 6. Standalone points (merged with an imported point at the same place, e.g. a hole centre).
        if (points != null)
        {
            var pgrid = new Dictionary<(long, long), List<int>>();
            void Index(SkPoint p) { var k = Cell(p.Position); if (!pgrid.TryGetValue(k, out var l)) pgrid[k] = l = new(); l.Add(p.Id); }
            var byId = new Dictionary<int, SkPoint>();
            for (int i = pointsBefore; i < m.Points.Count; i++) { byId[m.Points[i].Id] = m.Points[i]; Index(m.Points[i]); }
            foreach (var q in points)
            {
                if (o.RemoveDuplicates)
                {
                    var (cx, cy) = Cell(q);
                    int hit = -1;
                    for (long dx = -1; dx <= 1 && hit < 0; dx++)
                        for (long dy = -1; dy <= 1 && hit < 0; dy++)
                            if (pgrid.TryGetValue((cx + dx, cy + dy), out var l))
                                foreach (var id in l) if (Vec2d.Distance(byId[id].Position, q) <= tol) { hit = id; break; }
                    if (hit >= 0) { res.Duplicates++; continue; }
                }
                var nid = NewPoint(q);
                var np = m.Points[^1];
                byId[nid] = np; Index(np);
                res.PointIds.Add(nid);
            }
        }

        m.NextId = next;
        m.Touch();
        foreach (var (a, b) in constraints)
        {
            m.AddConstraint(SkConstraintType.Coincident, a, b);
            res.CoincidentConstraints++;
        }
        return res;
    }

    private static int MaxId(SketchModel m)
    {
        int max = 0;
        foreach (var p in m.Points) max = Math.Max(max, p.Id);
        foreach (var c in m.Curves) max = Math.Max(max, c.Id);
        foreach (var c in m.Constraints) max = Math.Max(max, c.Id);
        return max;
    }

    /// <summary>Same radius through the joined end points, centre on the original side.</summary>
    private static Vec2d Recenter(ArcSeg2d a, Vec2d s, Vec2d e)
    {
        if (s.ApproxEquals(a.Start, 0) && e.ApproxEquals(a.End, 0)) return a.Center;
        var d = e - s; double chord = d.Length, r = a.Radius;
        if (chord <= 0 || chord > 2 * r) return a.Center;
        var mid = (s + e) * 0.5; var n = d.Perp() / chord; var h = Math.Sqrt(Math.Max(0, r * r - chord * chord / 4));
        var c1 = mid + n * h; var c2 = mid - n * h;
        return Vec2d.Distance(c1, a.Center) <= Vec2d.Distance(c2, a.Center) ? c1 : c2;
    }

    private static IEnumerable<Item> Normalise(SketchImportCurve src, double eps, SketchImportResult res)
    {
        var g = src.Curve;
        bool cons = src.Construction;
        switch (g)
        {
            case LineSeg2d l:
                if (Vec2d.Distance(l.A, l.B) > eps) yield return new Item { Kind = Kind.Line, Geo = l, Construction = cons };
                else res.Degenerate++;
                yield break;
            case CircleSeg2d c:
                if (c.Radius > eps) yield return new Item { Kind = Kind.Circle, Geo = new CircleSeg2d(c.Center, c.Radius), Construction = cons };
                else res.Degenerate++;
                yield break;
            case ArcSeg2d a:
                foreach (var it in ArcItem(a, cons, eps, res)) yield return it;
                yield break;
            case EllipseSeg2d e:
                {
                    if (!(e.MinorRadius > eps)) { res.Degenerate++; yield break; }
                    if (Math.Abs(e.MajorRadius - e.MinorRadius) <= 1e-12 * e.MajorRadius)
                    {
                        if (e.IsClosed) { yield return new Item { Kind = Kind.Circle, Geo = new CircleSeg2d(e.Center, e.MajorRadius), Construction = cons }; yield break; }
                        foreach (var it in ArcItem(ArcSeg2d.FromCenterStartEnd(e.Center, e.Start, e.End, e.Sweep > 0), cons, eps, res)) yield return it;
                        yield break;
                    }
                    if (e.MinorRadius > e.MajorRadius)
                        e = new EllipseSeg2d(e.Center, e.MinorRadius, e.MajorRadius, e.Rotation + MathX.HalfPi, e.StartParam - MathX.HalfPi, e.Sweep);
                    if (e.IsClosed) { yield return new Item { Kind = Kind.Ellipse, Geo = new EllipseSeg2d(e.Center, e.MajorRadius, e.MinorRadius, e.Rotation), Construction = cons }; yield break; }
                    if (e.Sweep < 0) e = (EllipseSeg2d)e.Reversed();
                    if (Vec2d.Distance(e.Start, e.End) <= eps && Math.Abs(e.Sweep) < 1e-9) { res.Degenerate++; yield break; }
                    yield return new Item { Kind = Kind.EllipseArc, Geo = e, Construction = cons };
                    yield break;
                }
            case SplineSeg2d s:
                {
                    if (s.Degree == 1)
                    {
                        res.SimplifiedSplines++;
                        for (int i = 1; i < s.ControlPoints.Count; i++)
                            if (Vec2d.Distance(s.ControlPoints[i - 1], s.ControlPoints[i]) > eps)
                                yield return new Item { Kind = Kind.Line, Geo = new LineSeg2d(s.ControlPoints[i - 1], s.ControlPoints[i]), Construction = cons };
                        yield break;
                    }
                    var circ = DxfGeometry.AsCircular(s);
                    if (circ is CircleSeg2d ci) { res.SimplifiedSplines++; yield return new Item { Kind = Kind.Circle, Geo = ci, Construction = cons }; yield break; }
                    if (circ is ArcSeg2d ar) { res.SimplifiedSplines++; foreach (var it in ArcItem(ar, cons, eps, res)) yield return it; yield break; }
                    if (s.Bounds().Size.Length <= eps) { res.Degenerate++; yield break; }
                    List<Vec2d>? fit = null;
                    if (src.FitPoints is { Count: >= 2 } fp && FitReproduces(fp, s)) fit = fp.ToList();
                    yield return new Item { Kind = Kind.Spline, Geo = s, Construction = cons, Fit = fit };
                    yield break;
                }
            default:
                {
                    // Unknown curve type: as a control-point spline through the exact curve is not available, use lines.
                    var pl = g.Polyline(1e-4 * Math.Max(1, g.Bounds().Size.Length));
                    for (int i = 1; i < pl.Count; i++)
                        if (Vec2d.Distance(pl[i - 1], pl[i]) > eps) yield return new Item { Kind = Kind.Line, Geo = new LineSeg2d(pl[i - 1], pl[i]), Construction = cons };
                    yield break;
                }
        }
    }

    private static IEnumerable<Item> ArcItem(ArcSeg2d a, bool cons, double eps, SketchImportResult res)
    {
        if (!(a.Radius > eps) || Math.Abs(a.Sweep) * a.Radius <= eps) { res.Degenerate++; yield break; }
        if (Math.Abs(a.Sweep) >= MathX.TwoPi - 1e-12) { yield return new Item { Kind = Kind.Circle, Geo = new CircleSeg2d(a.Center, a.Radius), Construction = cons }; yield break; }
        if (a.Sweep < 0) a = (ArcSeg2d)a.Reversed();
        yield return new Item { Kind = Kind.Arc, Geo = a, Construction = cons };
    }

    /// <summary>True when the sketch's own fit-point interpolation through <paramref name="fit"/> is the same curve.</summary>
    private static bool FitReproduces(IReadOnlyList<Vec2d> fit, SplineSeg2d s)
    {
        if (!fit[0].ApproxEquals(s.Start, 1e-9 * Math.Max(1, s.Bounds().Size.Length)) || !fit[^1].ApproxEquals(s.End, 1e-9 * Math.Max(1, s.Bounds().Size.Length))) return false;
        SplineSeg2d interp;
        try { interp = SplineSeg2d.Interpolate(fit); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
        double tol = Math.Max(1e-7, 1e-8 * s.Bounds().Size.Length);
        for (int i = 0; i <= 24; i++)
            if (DxfGeometry.DistanceTo(s, interp.PointAt(i / 24.0), 96) > tol) return false;
        return true;
    }

    /// <summary>Duplicate key: kind, ends (unordered) and mid/quarter points, rounded.</summary>
    private static string Key(Curve2d g, double eps)
    {
        double q = Math.Max(eps * 100, 1e-9);
        string R(Vec2d p) => $"{Math.Round(p.X / q)},{Math.Round(p.Y / q)}";
        string Pair(Vec2d a, Vec2d b) { var x = R(a); var y = R(b); return string.CompareOrdinal(x, y) <= 0 ? x + "|" + y : y + "|" + x; }
        var kind = g switch { LineSeg2d => "L", ArcSeg2d => "A", CircleSeg2d => "C", EllipseSeg2d => "E", _ => "S" };
        if (g is CircleSeg2d c) return $"C{R(c.Center)}:{Math.Round(c.Radius / q)}";
        return $"{kind}{Pair(g.Start, g.End)}#{R(g.PointAt(0.5))}#{Pair(g.PointAt(0.25), g.PointAt(0.75))}";
    }
}
