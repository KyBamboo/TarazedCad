using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

/// <summary>Sketch editing tools: trim, extend, break, fillet, offset, mirror, patterns and projected geometry.</summary>
public sealed partial class SketchModel
{
    // Editing tolerance (mm): 1e-7 of the sketch diagonal, at least 1e-7 mm. Point matching uses 10 × this.
    private double Eps() { var b = Bounds(); return 1e-7 * Math.Max(1, b.IsEmpty ? 1 : b.Size.Length); }

    /// <summary>Intersections of a curve with every other curve: (parameter on the curve, point, other curve id).</summary>
    private List<(double T, Vec2d P, int Other)> CutsOn(SkCurve c, Curve2d g)
    {
        var eps = Eps();
        var res = new List<(double, Vec2d, int)>();
        foreach (var o in Curves)
        {
            if (o.Id == c.Id) continue;
            var go = SafeCurve(o);
            if (go == null || !go.Bounds().Overlaps(g.Bounds(), eps * 10)) continue;
            foreach (var h in CurveMath.Intersect(g, go, eps)) res.Add((h.TA, h.Point, o.Id));
        }
        return res.OrderBy(r => r.Item1).ToList();
    }

    /// <summary>Existing point at a location, or a new point there (optionally constrained onto <paramref name="onCurve"/>).</summary>
    private int PointAtOrNew(Vec2d p, int onCurve, HashSet<int>? exclude = null)
    {
        var eps = Eps() * 10;
        foreach (var pt in Points)
            if ((exclude == null || !exclude.Contains(pt.Id)) && Vec2d.Distance(pt.Position, p) <= eps) return pt.Id;
        var id = AddPoint(p);
        if (onCurve >= 0 && TryCurve(onCurve) != null)
            try { AddConstraint(SkConstraintType.PointOnCurve, id, onCurve); } catch (ArgumentException) { }
        return id;
    }

    /// <summary>Deletes a point if no curve uses it any more (with the constraints referencing it).</summary>
    private void DropIfOrphan(int pid)
    {
        if (TryPoint(pid) == null) return;
        if (Curves.Any(c => c.PointIds.Contains(pid))) return;
        Delete(pid);
    }

    // ------------------------------------------------------------------ splitting

    /// <summary>
    /// Splits a curve at the given interior parameters. Returns the piece curve ids in parameter order (closed curves:
    /// the piece starting at the first parameter first). The original id is kept by piece <paramref name="keepIndex"/>.
    /// New pieces of lines are made collinear with the original; arc and ellipse pieces share the centre and get equal radii.
    /// </summary>
    private List<int> SplitCurve(SkCurve c, List<(double T, Vec2d P, int Other)> cuts, int keepIndex)
    {
        var g = ToCurve2d(c);
        var pieces = new List<int>();
        if (cuts.Count == 0) { pieces.Add(c.Id); return pieces; }
        var eps = Eps();
        bool closed = g.IsClosed;
        // Points at the cuts.
        var exclude = new HashSet<int>(c.PointIds);
        var cutPts = cuts.Select(k => PointAtOrNew(k.P, k.Other, exclude)).ToList();
        // Intervals.
        // Closed curve with k cuts: k pieces, the last wrapping past t = 1 back to the first cut (T1 = first + 1).
        // Open curve: k + 1 pieces from the start point through the cut points to the end point.
        var iv = new List<(double T0, double T1, int P0, int P1)>();
        if (closed)
        {
            for (int i = 0; i < cuts.Count; i++)
            {
                int j = (i + 1) % cuts.Count;
                iv.Add((cuts[i].T, j == 0 ? cuts[0].T + 1 : cuts[j].T, cutPts[i], cutPts[j]));
            }
        }
        else
        {
            int s = c.StartPointId, e = c.EndPointId;
            double prev = 0; int prevP = s;
            for (int i = 0; i < cuts.Count; i++) { iv.Add((prev, cuts[i].T, prevP, cutPts[i])); prev = cuts[i].T; prevP = cutPts[i]; }
            iv.Add((prev, 1, prevP, e));
        }
        keepIndex = Math.Clamp(keepIndex, 0, iv.Count - 1);
        var originalPoints = new List<int>(c.PointIds);
        var origType = c.Type;
        var origRadius = c.Radius; var origMinor = c.MinorRadius;
        for (int i = 0; i < iv.Count; i++)
        {
            var (t0, t1, p0, p1) = iv[i];
            int id;
            switch (origType)
            {
                case SkCurveType.Line:
                    if (i == keepIndex) { c.PointIds = new() { p0, p1 }; id = c.Id; }
                    else id = AddLine(p0, p1);
                    break;
                case SkCurveType.Arc:
                case SkCurveType.Circle:
                    {
                        int ctr = originalPoints[0];
                        bool ccw = origType == SkCurveType.Circle || c.Ccw;
                        if (i == keepIndex)
                        {
                            c.Type = SkCurveType.Arc; c.PointIds = new() { ctr, p0, p1 }; c.Ccw = ccw;
                            c.Radius = Vec2d.Distance(Pos(ctr), Pos(p0)); id = c.Id;
                        }
                        else id = AddArc(ctr, p0, p1, ccw);
                        break;
                    }
                case SkCurveType.Ellipse:
                    {
                        int ctr = originalPoints[0], maj = originalPoints[1];
                        bool ccw = originalPoints.Count < 4 || c.Ccw;
                        if (i == keepIndex) { c.PointIds = new() { ctr, maj, p0, p1 }; c.Ccw = ccw; id = c.Id; }
                        else
                        {
                            id = NewId();
                            Curves.Add(new SkCurve { Id = id, Type = SkCurveType.Ellipse, PointIds = new() { ctr, maj, p0, p1 }, MinorRadius = origMinor, Radius = origRadius, Ccw = ccw, Construction = c.Construction });
                        }
                        break;
                    }
                case SkCurveType.Spline when c.Nurbs != null && g is SplineSeg2d sg:
                    {
                        // Control-point spline: exact piece by knot insertion; its end control points are the cut points.
                        var piece = t1 <= 1 + 1e-12 ? SplineMath.Sub(sg, Math.Max(0, t0), Math.Min(1, t1))
                            : SplineMath.Join(SplineMath.Sub(sg, t0, 1), SplineMath.Sub(sg, 0, t1 - 1));
                        var ids = new List<int> { p0 };
                        for (int k = 1; k < piece.ControlPoints.Count - 1; k++) ids.Add(AddPoint(piece.ControlPoints[k]));
                        ids.Add(p1);
                        var nb = MakeNurbs(ids.Count, piece.Degree, piece.Knots, piece.Weights.Count == piece.ControlPoints.Count ? piece.Weights : null);
                        if (i == keepIndex) { c.PointIds = ids; c.Nurbs = nb; id = c.Id; }
                        else
                        {
                            id = NewId();
                            Curves.Add(new SkCurve { Id = id, Type = SkCurveType.Spline, PointIds = ids, Construction = c.Construction, Nurbs = nb });
                        }
                        break;
                    }
                default: // spline: re-fit the piece through samples.
                    {
                        var sub = CurveMath.Sub(g, t0, t1);
                        int n = Math.Max(3, Math.Min(12, originalPoints.Count));
                        var fit = new List<int> { p0 };
                        for (int k = 1; k < n - 1; k++) fit.Add(AddPoint(sub.PointAt((double)k / (n - 1))));
                        fit.Add(p1);
                        if (i == keepIndex) { c.PointIds = fit; id = c.Id; }
                        else id = AddSpline(fit, c.Construction);
                        break;
                    }
            }
            if (id != c.Id) TryCurve(id)!.Construction = c.Construction;
            pieces.Add(id);
        }
        Touch();
        // Relations between the pieces.
        foreach (var id in pieces)
        {
            if (id == c.Id) continue;
            try
            {
                if (origType == SkCurveType.Line) AddConstraint(SkConstraintType.Collinear, c.Id, id);
                else if (origType is SkCurveType.Arc or SkCurveType.Circle or SkCurveType.Ellipse) AddConstraint(SkConstraintType.Equal, c.Id, id);
            }
            catch (ArgumentException) { }
        }
        // Spline fit points no longer used.
        foreach (var p in originalPoints) DropIfOrphan(p);
        return pieces;
    }

    /// <summary>Cut parameters bounding parameter t (exclusive of the curve ends for open curves).</summary>
    private static (int Lo, int Hi) Bracket(List<(double T, Vec2d P, int Other)> cuts, double t)
    {
        int lo = -1, hi = -1;
        for (int i = 0; i < cuts.Count; i++)
        {
            if (cuts[i].T <= t) lo = i;
            if (cuts[i].T > t && hi < 0) hi = i;
        }
        return (lo, hi);
    }

    /// <summary>
    /// Intersections strictly inside the curve, sorted by parameter: hits at an open curve's own end points and hits
    /// closer than 10 eps to the previous one are dropped (and the wrap-around duplicate of a closed curve).
    /// </summary>
    private List<(double T, Vec2d P, int Other)> InteriorCuts(SkCurve c, Curve2d g)
    {
        var eps = Eps();
        var cuts = CutsOn(c, g);
        var res = new List<(double T, Vec2d P, int Other)>();
        foreach (var k in cuts)
        {
            if (!g.IsClosed && (Vec2d.Distance(k.P, g.Start) <= eps * 10 || Vec2d.Distance(k.P, g.End) <= eps * 10)) continue;
            if (res.Count > 0 && Vec2d.Distance(res[^1].P, k.P) <= eps * 10) continue;
            res.Add(k);
        }
        if (g.IsClosed && res.Count > 1 && Vec2d.Distance(res[0].P, res[^1].P) <= eps * 10) res.RemoveAt(res.Count - 1);
        return res;
    }

    // ------------------------------------------------------------------ trim / break / extend

    /// <summary>
    /// Fusion Trim: removes the portion of the curve around <paramref name="near"/> bounded by its nearest intersections with
    /// other curves (the whole curve when it has none). Returns true if something changed.
    /// </summary>
    public bool Trim(int curveId, Vec2d near)
    {
        var c = TryCurve(curveId);
        if (c == null || c.IsReference) return false;
        var g = ToCurve2d(c);
        var cuts = InteriorCuts(c, g);
        var t = CurveMath.Closest(g, near).T;
        if (cuts.Count == 0 || (g.IsClosed && cuts.Count < 2)) { Delete(curveId); return true; }
        if (g.IsClosed)
        {
            int m = cuts.Count, k = -1;
            for (int i = 0; i < m; i++) if (cuts[i].T <= t) k = i;
            if (k < 0) k = m - 1; // before the first cut: the wrapping interval
            var pieces = SplitCurve(c, cuts, (k + 1) % m);
            Delete(pieces[k]);
        }
        else
        {
            // Split only at the cuts on either side of the click (one or two), then delete the piece that was clicked:
            // the first piece when there is no cut before the click, otherwise the second.
            var (lo, hi) = Bracket(cuts, t);
            if (lo < 0 && hi < 0) { Delete(curveId); return true; }
            var use = new List<(double T, Vec2d P, int Other)>();
            if (lo >= 0) use.Add(cuts[lo]);
            if (hi >= 0) use.Add(cuts[hi]);
            int clicked = lo < 0 ? 0 : 1;
            var pieces = SplitCurve(c, use, clicked == 0 ? 1 : 0);
            Delete(pieces[clicked]);
        }
        Touch();
        return true;
    }

    /// <summary>
    /// Fusion Break: splits the curve at the intersections bounding <paramref name="near"/> (or at the picked point when the
    /// curve crosses nothing). Returns the resulting curve ids (the original first).
    /// </summary>
    public List<int> Break(int curveId, Vec2d near)
    {
        var c = TryCurve(curveId);
        if (c == null || c.IsReference) return new();
        var g = ToCurve2d(c);
        var cuts = InteriorCuts(c, g);
        var t = CurveMath.Closest(g, near).T;
        List<(double T, Vec2d P, int Other)> use;
        if (g.IsClosed)
        {
            if (cuts.Count < 2) return new();
            use = cuts;
        }
        else if (cuts.Count == 0)
        {
            if (t <= 1e-6 || t >= 1 - 1e-6) return new();
            use = new() { (t, g.PointAt(t), -1) };
        }
        else
        {
            var (lo, hi) = Bracket(cuts, t);
            use = new();
            if (lo >= 0) use.Add(cuts[lo]);
            if (hi >= 0) use.Add(cuts[hi]);
        }
        var pieces = SplitCurve(c, use, 0);
        Touch();
        return pieces;
    }

    /// <summary>
    /// Fusion Extend: lengthens the end of a line or arc nearest <paramref name="near"/> to the first curve it meets.
    /// The new end is shared with (or constrained onto) that curve. Returns false when nothing is in the way.
    /// </summary>
    public bool Extend(int curveId, Vec2d near)
    {
        var c = TryCurve(curveId);
        if (c == null || c.IsReference || c.Type is not (SkCurveType.Line or SkCurveType.Arc)) return false;
        var g = ToCurve2d(c);
        bool atEnd = Vec2d.Distance(near, g.End) < Vec2d.Distance(near, g.Start);
        var eps = Eps();
        var b = Bounds();
        // Probe curve continuing the picked end: a ray ten sketch diagonals long for a line, the rest of the circle
        // (in the arc's own direction) for an arc. The nearest hit along the probe becomes the new end.
        double far = 10 * Math.Max(1, b.Size.Length);
        Curve2d probe;
        if (c.Type == SkCurveType.Line)
        {
            var l = (LineSeg2d)g;
            var from = atEnd ? l.B : l.A; var dir = (atEnd ? l.B - l.A : l.A - l.B).Normalized();
            probe = new LineSeg2d(from, from + dir * far);
        }
        else
        {
            var a = (ArcSeg2d)g;
            var rem = MathX.TwoPi - Math.Abs(a.Sweep);
            if (rem < 1e-9) return false;
            probe = atEnd ? new ArcSeg2d(a.Center, a.Radius, a.EndAngle, Math.Sign(a.Sweep) * rem)
                          : new ArcSeg2d(a.Center, a.Radius, a.StartAngle, -Math.Sign(a.Sweep) * rem);
        }
        double bestT = double.MaxValue; Vec2d bestP = default; int bestCurve = -1;
        foreach (var o in Curves)
        {
            if (o.Id == c.Id) continue;
            var go = SafeCurve(o);
            if (go == null) continue;
            foreach (var h in CurveMath.Intersect(probe, go, eps))
            {
                var dist = h.TA * probe.Length;
                if (dist <= eps * 10) continue;
                if (h.TA < bestT) { bestT = h.TA; bestP = h.Point; bestCurve = o.Id; }
            }
        }
        if (bestCurve < 0) return false;
        int endIdx = c.Type == SkCurveType.Line ? (atEnd ? 1 : 0) : (atEnd ? 2 : 1);
        // Reuse an existing point at the hit; otherwise move the old end point there if nothing else uses it and it is
        // not fixed; otherwise give the curve a new end point (leaving the shared one where it was).
        int oldPid = c.PointIds[endIdx];
        bool shared = Curves.Any(o => o.Id != c.Id && o.PointIds.Contains(oldPid));
        int existing = -1;
        foreach (var pt in Points)
            if (!c.PointIds.Contains(pt.Id) && Vec2d.Distance(pt.Position, bestP) <= eps * 10) { existing = pt.Id; break; }
        int target;
        if (existing >= 0) { c.PointIds[endIdx] = existing; target = existing; Touch(); DropIfOrphan(oldPid); }
        else if (!shared && !Point(oldPid).Fixed) { Point(oldPid).MoveTo(bestP); target = oldPid; }
        else { target = AddPoint(bestP); c.PointIds[endIdx] = target; Touch(); }
        if (!TryCurve(bestCurve)!.PointIds.Contains(target))
            try { AddConstraint(SkConstraintType.PointOnCurve, target, bestCurve); } catch (ArgumentException) { }
        Touch();
        return true;
    }

    // ------------------------------------------------------------------ fillet

    /// <summary>
    /// Sketch fillet at a corner point shared by two lines: inserts a tangent arc of radius <paramref name="radius"/>,
    /// shortens both lines, and adds tangent constraints and a radius dimension. Returns [arc, radius dimension], or an
    /// empty list when the point is not a valid corner or the radius does not fit.
    /// </summary>
    public List<int> FilletCorner(int pointId, double radius)
    {
        if (!(radius > 0) || TryPoint(pointId) == null) return new();
        var users = Curves.Where(c => c.Type == SkCurveType.Line && (c.PointIds[0] == pointId || c.PointIds[1] == pointId) && !c.IsReference).ToList();
        if (users.Count != 2) return new();
        var P = Pos(pointId);
        var l1 = users[0]; var l2 = users[1];
        int other1 = l1.PointIds[0] == pointId ? l1.PointIds[1] : l1.PointIds[0];
        int other2 = l2.PointIds[0] == pointId ? l2.PointIds[1] : l2.PointIds[0];
        var A = Pos(other1); var B = Pos(other2);
        var u1 = (A - P); var len1 = u1.Length; var u2 = (B - P); var len2 = u2.Length;
        if (len1 <= 0 || len2 <= 0) return new();
        u1 /= len1; u2 /= len2;
        // θ = corner angle between the two lines. A circle of radius r tangent to both
        // touches them at t = r / tan(θ/2) from the corner; its centre is on the
        // bisector at r / sin(θ/2). The radius must leave both lines with some length.
        var theta = Math.Acos(MathX.Clamp(Vec2d.Dot(u1, u2), -1, 1));
        if (theta < 1e-6 || theta > Math.PI - 1e-6) return new();
        var t = radius / Math.Tan(theta / 2);
        if (t >= len1 - 1e-9 || t >= len2 - 1e-9) return new();
        var T1 = P + u1 * t; var T2 = P + u2 * t;
        var w = (u1 + u2).Normalized();
        var C = P + w * (radius / Math.Sin(theta / 2));
        var pt1 = AddPoint(T1); var pt2 = AddPoint(T2); var pc = AddPoint(C);
        l1.PointIds[l1.PointIds.IndexOf(pointId)] = pt1;
        l2.PointIds[l2.PointIds.IndexOf(pointId)] = pt2;
        Touch();
        bool ccw = Vec2d.Cross(T1 - C, T2 - C) > 0;
        var arc = AddArc(pc, pt1, pt2, ccw);
        AddConstraint(SkConstraintType.Tangent, l1.Id, arc);
        AddConstraint(SkConstraintType.Tangent, l2.Id, arc);
        var dim = AddDimension(SkConstraintType.Radius, FormatDimension(SkConstraintType.Radius, radius), arc);
        DropIfOrphan(pointId);
        return new() { arc, dim };
    }

    // ------------------------------------------------------------------ offset

    /// <summary>
    /// Offsets a chain of lines, arcs and circles by <paramref name="distance"/>: outward for closed chains, to the left of
    /// the chain direction for open ones (negative = the other side). Joints are re-intersected; offset lines are made
    /// parallel and arcs concentric with their originals. Returns the new curve ids.
    /// </summary>
    public List<int> Offset(IReadOnlyList<int> curveIds, double distance)
    {
        var sel = curveIds.Select(TryCurve).Where(c => c != null && c.Type is SkCurveType.Line or SkCurveType.Arc or SkCurveType.Circle).Cast<SkCurve>().ToList();
        if (sel.Count == 0 || distance == 0) return new();
        var result = new List<int>();
        // Circles offset on their own.
        foreach (var c in sel.Where(c => c.Type == SkCurveType.Circle))
        {
            var r = c.Radius + distance;
            if (r <= 0) continue;
            var id = AddCircle(Pos(c.PointIds[0]), r);
            AddConstraint(SkConstraintType.Concentric, c.Id, id);
            result.Add(id);
        }
        var open = sel.Where(c => c.Type != SkCurveType.Circle).ToList();
        foreach (var chain in Chains(open))
        {
            // Oriented geometry along the chain.
            var geo = chain.Select(x => x.Forward ? ToCurve2d(x.Curve) : ToCurve2d(x.Curve).Reversed()).ToList();
            bool closed = chain.Count > 1 && ChainClosed(chain);
            double d = distance;
            if (closed)
            {
                var area = new Loop2d(geo).SignedArea(1e-3);
                // Outward = right of a CCW loop.
                d = area > 0 ? -distance : distance;
            }
            var off = geo.Select(g => CurveMath.OffsetLeft(g, d)).ToList();
            if (off.Any(o => o == null)) continue;
            // Joint points.
            int n = off.Count;
            var joints = new Vec2d[closed ? n : n + 1];
            for (int i = 0; i < joints.Length; i++)
            {
                if (!closed && i == 0) { joints[i] = off[0]!.Start; continue; }
                if (!closed && i == n) { joints[i] = off[n - 1]!.End; continue; }
                var prev = off[(i - 1 + n) % n]!; var next = off[i % n]!;
                joints[i] = JoinPoint(prev, next);
            }
            var jointIds = joints.Select(j => AddPoint(j)).ToList();
            for (int i = 0; i < n; i++)
            {
                var src = chain[i].Curve;
                int p0 = jointIds[i], p1 = jointIds[closed ? (i + 1) % n : i + 1];
                int id;
                if (src.Type == SkCurveType.Line)
                {
                    id = AddLine(p0, p1);
                    try { AddConstraint(SkConstraintType.Parallel, src.Id, id); } catch (ArgumentException) { }
                }
                else
                {
                    var a = (ArcSeg2d)off[i]!;
                    var ctr = src.PointIds[0];
                    // Arcs run CCW from start to end in the model; oriented pieces may be reversed.
                    id = a.Sweep > 0 ? AddArc(ctr, p0, p1, true) : AddArc(ctr, p1, p0, true);
                }
                result.Add(id);
            }
        }
        Touch();
        return result;
    }

    /// <summary>
    /// Corner point between two consecutive offset pieces: where they (extended) meet, so the offset chain stays
    /// connected. Two lines meet at their carrier lines' intersection; other pairs use the carriers' intersection
    /// nearest both piece ends; with no intersection (or parallel lines) the midpoint of the gap is used.
    /// </summary>
    private static Vec2d JoinPoint(Curve2d prev, Curve2d next)
    {
        var a = prev.End; var b = next.Start;
        if (Vec2d.Distance(a, b) < 1e-9) return a;
        var guess = (a + b) * 0.5;
        if (prev is LineSeg2d l1 && next is LineSeg2d l2)
        {
            var r = l1.B - l1.A; var s = l2.B - l2.A; var den = Vec2d.Cross(r, s);
            if (Math.Abs(den) < 1e-14 * r.Length * s.Length) return guess;
            var t = Vec2d.Cross(l2.A - l1.A, s) / den;
            return l1.A + r * t;
        }
        // Circle-involving joints: intersect the full carriers and take the solution nearest both offset ends.
        Curve2d Carrier(Curve2d c) => c switch
        {
            LineSeg2d l => new LineSeg2d(l.A - (l.B - l.A) * 100, l.B + (l.B - l.A) * 100),
            ArcSeg2d ar => new CircleSeg2d(ar.Center, ar.Radius),
            _ => c,
        };
        var hits = CurveMath.Intersect(Carrier(prev), Carrier(next), 1e-9);
        if (hits.Count == 0) return guess;
        return hits.OrderBy(h => Vec2d.Distance(h.Point, a) + Vec2d.Distance(h.Point, b)).First().Point;
    }

    private bool ChainClosed(List<(SkCurve Curve, bool Forward)> chain)
    {
        var first = chain[0]; var last = chain[^1];
        int s = first.Forward ? first.Curve.StartPointId : first.Curve.EndPointId;
        int e = last.Forward ? last.Curve.EndPointId : last.Curve.StartPointId;
        return s == e || Vec2d.Distance(Pos(s), Pos(e)) < Eps() * 10;
    }

    /// <summary>Groups open curves into chains connected by shared (or coincident) end points, oriented head to tail.</summary>
    private List<List<(SkCurve Curve, bool Forward)>> Chains(List<SkCurve> curves)
    {
        var eps = Eps() * 10;
        bool Same(int a, int b) => a == b || Vec2d.Distance(Pos(a), Pos(b)) <= eps;
        var left = new List<SkCurve>(curves);
        var chains = new List<List<(SkCurve, bool)>>();
        while (left.Count > 0)
        {
            var chain = new LinkedList<(SkCurve C, bool F)>();
            chain.AddLast((left[0], true)); left.RemoveAt(0);
            bool grew = true;
            while (grew)
            {
                grew = false;
                var tail = chain.Last!.Value; int tailPt = tail.F ? tail.C.EndPointId : tail.C.StartPointId;
                var head = chain.First!.Value; int headPt = head.F ? head.C.StartPointId : head.C.EndPointId;
                for (int i = 0; i < left.Count; i++)
                {
                    var c = left[i];
                    if (Same(c.StartPointId, tailPt)) { chain.AddLast((c, true)); left.RemoveAt(i); grew = true; break; }
                    if (Same(c.EndPointId, tailPt)) { chain.AddLast((c, false)); left.RemoveAt(i); grew = true; break; }
                    if (Same(c.EndPointId, headPt)) { chain.AddFirst((c, true)); left.RemoveAt(i); grew = true; break; }
                    if (Same(c.StartPointId, headPt)) { chain.AddFirst((c, false)); left.RemoveAt(i); grew = true; break; }
                }
            }
            chains.Add(chain.Select(x => (x.C, x.F)).ToList());
        }
        return chains;
    }

    // ------------------------------------------------------------------ copies: mirror, patterns

    /// <summary>
    /// Copies curves through a point map. <paramref name="map"/> returns the new position of a point, or null to reuse the
    /// original point (points on a mirror line, a pattern centre). Returns new curve ids and the point mapping.
    /// </summary>
    private (List<int> Curves, Dictionary<int, int> PointMap) CopyCurves(IEnumerable<SkCurve> src, Func<Vec2d, Vec2d?> map, bool flipsOrientation)
    {
        var pmap = new Dictionary<int, int>();
        int MapPoint(int pid)
        {
            if (pmap.TryGetValue(pid, out var q)) return q;
            var np = map(Pos(pid));
            q = np is { } v ? AddPoint(v) : pid;
            pmap[pid] = q;
            return q;
        }
        var ids = new List<int>();
        foreach (var c in src.ToList())
        {
            int id;
            switch (c.Type)
            {
                case SkCurveType.Line: id = AddLine(MapPoint(c.PointIds[0]), MapPoint(c.PointIds[1]), c.Construction); break;
                case SkCurveType.Circle: id = AddCircle(MapPoint(c.PointIds[0]), c.Radius, c.Construction); break;
                case SkCurveType.Arc: id = AddArc(MapPoint(c.PointIds[0]), MapPoint(c.PointIds[1]), MapPoint(c.PointIds[2]), flipsOrientation ? !c.Ccw : c.Ccw, c.Construction); break;
                case SkCurveType.Ellipse:
                    {
                        id = NewId();
                        Curves.Add(new SkCurve
                        {
                            Id = id, Type = SkCurveType.Ellipse, PointIds = c.PointIds.Select(MapPoint).ToList(), Radius = c.Radius, MinorRadius = c.MinorRadius,
                            Ccw = flipsOrientation ? !c.Ccw : c.Ccw, Construction = c.Construction,
                        });
                        break;
                    }
                default:
                    id = AddSpline(c.PointIds.Select(MapPoint).ToList(), c.Construction);
                    if (c.Nurbs != null) Curve(id).Nurbs = c.Nurbs.Clone(); // control points map affinely: same knots/weights
                    break;
            }
            ids.Add(id);
        }
        Touch();
        return (ids, pmap);
    }

    /// <summary>Mirrors curves about a line with symmetric constraints between corresponding points. Returns the new curves.</summary>
    public List<int> Mirror(IReadOnlyList<int> curveIds, int mirrorLine)
    {
        var axis = TryCurve(mirrorLine);
        if (axis == null || axis.Type != SkCurveType.Line) throw new ArgumentException("Mirror needs a line as the mirror axis.");
        var A = Pos(axis.PointIds[0]); var n = (Pos(axis.PointIds[1]) - A).Normalized().Perp();
        var eps = Eps() * 10;
        var src = curveIds.Where(id => id != mirrorLine).Select(TryCurve).Where(c => c != null).Cast<SkCurve>().ToList();
        var (ids, pmap) = CopyCurves(src, p =>
        {
            var d = Vec2d.Dot(p - A, n);
            return Math.Abs(d) <= eps ? null : p - n * (2 * d);
        }, true);
        foreach (var (from, to) in pmap)
            if (from != to) { try { AddConstraint(SkConstraintType.Symmetric, from, to, mirrorLine); } catch (ArgumentException) { } }
        for (int i = 0; i < src.Count; i++)
            if (src[i].Type is SkCurveType.Circle or SkCurveType.Ellipse) { try { AddConstraint(SkConstraintType.Equal, src[i].Id, ids[i]); } catch (ArgumentException) { } }
        return ids;
    }

    /// <summary>
    /// Circular pattern: <paramref name="count"/> instances (including the original) over <paramref name="totalAngle"/>
    /// radians about <paramref name="center"/> (2π spaces them evenly around the full circle). Copies get equal-size
    /// constraints. Returns the new curves.
    /// </summary>
    public List<int> CircularPattern(IReadOnlyList<int> curveIds, Vec2d center, int count, double totalAngle)
    {
        if (count < 2) return new();
        var src = curveIds.Select(TryCurve).Where(c => c != null).Cast<SkCurve>().ToList();
        // A full turn spaces count copies over 2π (the last would land on the first); a partial one puts the first and
        // last copies at the two ends of the angle.
        bool full = Math.Abs(Math.Abs(totalAngle) - MathX.TwoPi) < 1e-9;
        double step = full ? totalAngle / count : totalAngle / (count - 1);
        var eps = Eps() * 10;
        var all = new List<int>();
        for (int i = 1; i < count; i++)
        {
            var a = step * i;
            var (ids, _) = CopyCurves(src, p => Vec2d.Distance(p, center) <= eps ? null : center + (p - center).Rotate(a), false);
            EqualCopies(src, ids);
            all.AddRange(ids);
        }
        return all;
    }

    /// <summary>
    /// Rectangular pattern: nu × nv instances (including the original) spaced <paramref name="spacingU"/> along
    /// <paramref name="dirU"/> and <paramref name="spacingV"/> along <paramref name="dirV"/>. Returns the new curves.
    /// </summary>
    public List<int> RectangularPattern(IReadOnlyList<int> curveIds, Vec2d dirU, int countU, double spacingU, Vec2d dirV, int countV, double spacingV)
    {
        var src = curveIds.Select(TryCurve).Where(c => c != null).Cast<SkCurve>().ToList();
        var u = dirU.LengthSquared > 0 ? dirU.Normalized() : Vec2d.UnitX;
        var v = dirV.LengthSquared > 0 ? dirV.Normalized() : Vec2d.UnitY;
        var all = new List<int>();
        for (int i = 0; i < Math.Max(1, countU); i++)
            for (int j = 0; j < Math.Max(1, countV); j++)
            {
                if (i == 0 && j == 0) continue;
                var off = u * (spacingU * i) + v * (spacingV * j);
                var (ids, _) = CopyCurves(src, p => p + off, false);
                EqualCopies(src, ids);
                all.AddRange(ids);
            }
        return all;
    }

    private void EqualCopies(List<SkCurve> src, List<int> copies)
    {
        for (int k = 0; k < src.Count; k++)
            if (src[k].Type is SkCurveType.Line or SkCurveType.Circle or SkCurveType.Arc)
                try { AddConstraint(SkConstraintType.Equal, src[k].Id, copies[k]); } catch (ArgumentException) { }
    }

    // ------------------------------------------------------------------ projection

    /// <summary>
    /// Adds projected (reference) geometry: fixed points and curves drawn in the reference colour that still form profiles.
    /// Coincident end points are shared. Returns one curve id per input curve, in order.
    /// </summary>
    public List<int> AddReferenceCurves(IEnumerable<Curve2d> curves)
    {
        var created = new List<int>();
        var eps = Eps() * 10;
        int Ref(Vec2d p)
        {
            foreach (var pid in created) if (Vec2d.Distance(Pos(pid), p) <= eps) return pid;
            var id = AddPoint(p, true);
            Point(id).IsReference = true;
            created.Add(id);
            return id;
        }
        var ids = new List<int>();
        foreach (var g in curves)
        {
            int id;
            switch (g)
            {
                case LineSeg2d l: id = AddLine(Ref(l.A), Ref(l.B)); break;
                case ArcSeg2d a: id = a.Sweep > 0 ? AddArc(Ref(a.Center), Ref(a.Start), Ref(a.End), true) : AddArc(Ref(a.Center), Ref(a.End), Ref(a.Start), true); break;
                case CircleSeg2d ci: id = AddCircle(Ref(ci.Center), ci.Radius); break;
                case EllipseSeg2d e when e.IsClosed:
                    {
                        var c0 = Ref(e.Center); var m = Ref(e.Center + Vec2d.FromAngle(e.Rotation, e.MajorRadius));
                        id = NewId();
                        Curves.Add(new SkCurve { Id = id, Type = SkCurveType.Ellipse, PointIds = new() { c0, m }, Radius = e.MajorRadius, MinorRadius = e.MinorRadius });
                        break;
                    }
                default:
                    {
                        int n = g is SplineSeg2d s ? Math.Clamp(s.ControlPoints.Count, 4, 24) : 12;
                        var fit = new List<int>();
                        for (int i = 0; i <= n; i++) fit.Add(Ref(g.PointAt((double)i / n)));
                        id = AddSpline(fit);
                        break;
                    }
            }
            Curve(id).IsReference = true;
            ids.Add(id);
        }
        Touch();
        return ids;
    }
}
