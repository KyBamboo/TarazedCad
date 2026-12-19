using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

public sealed partial class SketchModel
{
    private Curve2d? SafeCurve(SkCurve c)
    {
        try { return ToCurve2d(c); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException) { return null; }
    }

    /// <summary>
    /// Picks the entity under <paramref name="p"/>: points (within <paramref name="tol"/>) win over dimension labels
    /// (within 1.5 × tol of <paramref name="labelPosition"/>, when given) which win over curves (within tol). Nearest wins
    /// inside each class.
    /// </summary>
    public SketchHit HitTest(Vec2d p, double tol, Func<SkConstraint, Vec2d>? labelPosition = null)
    {
        var best = SketchHit.None;
        foreach (var pt in Points)
        {
            var d = Vec2d.Distance(pt.Position, p);
            if (d <= tol && d < best.Distance) best = new SketchHit(HitKind.Point, pt.Id, d);
        }
        if (best.Kind != HitKind.None) return best;
        if (labelPosition != null)
        {
            foreach (var c in Constraints)
            {
                if (!c.IsDimension) continue;
                Vec2d lp;
                try { lp = labelPosition(c); } catch (Exception e) when (e is KeyNotFoundException or ArgumentException or InvalidOperationException) { continue; }
                var d = Vec2d.Distance(lp, p);
                if (d <= tol * 1.5 && d < best.Distance) best = new SketchHit(HitKind.Constraint, c.Id, d);
            }
            if (best.Kind != HitKind.None) return best;
        }
        foreach (var c in Curves)
        {
            var g = SafeCurve(c);
            if (g == null) continue;
            var bb = g.Bounds();
            if (!bb.Contains(p, tol)) continue;
            var d = CurveMath.Distance(g, p);
            if (d <= tol && d < best.Distance) best = new SketchHit(HitKind.Curve, c.Id, d);
        }
        return best;
    }

    /// <summary>
    /// Box selection. Window (<paramref name="crossing"/> = false): curves entirely inside; crossing: curves inside or
    /// intersecting the box. Also returns stand-alone points (not part of any curve) inside the box.
    /// </summary>
    public IEnumerable<int> EntitiesInBox(Box2d box, bool crossing)
    {
        var used = new HashSet<int>();
        foreach (var c in Curves) foreach (var p in c.PointIds) used.Add(p);
        var edges = new LineSeg2d[]
        {
            new(box.Min, new Vec2d(box.Max.X, box.Min.Y)), new(new Vec2d(box.Max.X, box.Min.Y), box.Max),
            new(box.Max, new Vec2d(box.Min.X, box.Max.Y)), new(new Vec2d(box.Min.X, box.Max.Y), box.Min),
        };
        foreach (var c in Curves)
        {
            var g = SafeCurve(c);
            if (g == null) continue;
            var poly = g.Polyline(Math.Max(box.Size.Length * 1e-3, 1e-6));
            bool allIn = poly.All(q => box.Contains(q));
            if (allIn) { yield return c.Id; continue; }
            if (!crossing) continue;
            if (poly.Any(q => box.Contains(q)) || edges.Any(e => CurveMath.Intersect(e, g, 1e-9).Count > 0)) yield return c.Id;
        }
        // Stand-alone points; not the sketch origin (a window round it must not pick it up for deletion).
        foreach (var pt in Points)
            if (!used.Contains(pt.Id) && box.Contains(pt.Position) && !(pt.IsReference && pt.X == 0 && pt.Y == 0)) yield return pt.Id;
    }

    /// <summary>
    /// Snaps to the nearest existing point (end points, centres, sketch points) within <paramref name="tol"/>. Returns the
    /// snapped position and the point id, or null.
    /// </summary>
    public Vec2d? SnapPoint(Vec2d p, double tol, out int pointId)
    {
        pointId = -1;
        double best = tol;
        Vec2d? res = null;
        foreach (var pt in Points)
        {
            var d = Vec2d.Distance(pt.Position, p);
            if (d <= best) { best = d; pointId = pt.Id; res = pt.Position; }
        }
        return res;
    }

    /// <summary>
    /// Where a drawing tool's click lands: the nearest sketch point within <paramref name="tol"/>, else the sketch origin,
    /// else a curve under the cursor (the position stays at the cursor; the new point gets a point-on-curve constraint).
    /// A real point at the origin wins over the origin itself (a chain closes on its own start point), and the origin
    /// point (<see cref="FindOriginPoint"/>) always reports as <see cref="SketchSnap.Origin"/>. Axis snaps are added by the
    /// tool after its horizontal/vertical inference (<see cref="SnapToAxis"/>).
    /// </summary>
    public SketchSnap Snap(Vec2d p, double tol)
    {
        // Nearest real point (the origin point stands for the origin below).
        int pid = -1; double best = tol;
        foreach (var pt in Points)
        {
            var d = Vec2d.Distance(pt.Position, p);
            if (d <= best && !IsOriginPoint(pt.Id)) { best = d; pid = pt.Id; }
        }
        var toOrigin = p.Length;
        if (pid >= 0 && best <= toOrigin + 1e-12) return new SketchSnap(Point(pid).Position, PointId: pid);
        if (toOrigin <= tol) return new SketchSnap(Vec2d.Zero, Origin: true);
        // Midpoints of lines and arcs (Fusion's triangle snap): a point placed there gets a midpoint constraint.
        if (SnapMidpoint(p, tol, out var mid) is { } m) return new SketchSnap(m, MidCurveId: mid);
        var hit = HitTest(p, tol);
        if (hit.Kind == HitKind.Curve) return new SketchSnap(p, CurveId: hit.Id);
        return new SketchSnap(p);
    }

    /// <summary>
    /// Snaps a free position onto an origin axis within <paramref name="tol"/>: the X axis (y = 0) is tried first, then the
    /// Y axis. Returns the snapped position with <see cref="SketchSnap.Axis"/> set, or null.
    /// </summary>
    public static SketchSnap? SnapToAxis(Vec2d p, double tol, bool allowX = true, bool allowY = true)
    {
        bool nearX = allowX && Math.Abs(p.Y) <= tol, nearY = allowY && Math.Abs(p.X) <= tol;
        if (nearX && (!nearY || Math.Abs(p.Y) <= Math.Abs(p.X))) return new SketchSnap(new Vec2d(p.X, 0), Axis: SketchAxis.X);
        if (nearY) return new SketchSnap(new Vec2d(0, p.Y), Axis: SketchAxis.Y);
        return null;
    }

    // ------------------------------------------------------------------ sketch origin

    /// <summary>
    /// Id of the sketch-origin point — a fixed reference point at (0, 0) that belongs to no curve, like the origin Fusion
    /// projects into every sketch — or -1 if nothing was attached to the origin yet.
    /// </summary>
    public int FindOriginPoint()
    {
        foreach (var pt in Points)
            if (pt.IsReference && pt.X == 0 && pt.Y == 0 && !Curves.Any(c => c.PointIds.Contains(pt.Id))) return pt.Id;
        return -1;
    }

    public bool IsOriginPoint(int id) => TryPoint(id) is { IsReference: true, X: 0, Y: 0 } && !Curves.Any(c => c.PointIds.Contains(id));

    /// <summary>The sketch-origin point (see <see cref="FindOriginPoint"/>), created on first use.</summary>
    public int OriginPoint()
    {
        var id = FindOriginPoint();
        if (id >= 0) return id;
        id = AddPoint(Vec2d.Zero, isFixed: true);
        Point(id).IsReference = true;
        return id;
    }

    /// <summary>
    /// Constrains a point a tool just created to what its click snapped to: coincident with the snapped point or the sketch
    /// origin, on the snapped curve, or on an origin axis (horizontal/vertical with the origin point). Returns the new
    /// constraint id, or -1 when the click was free. A midpoint snap makes a midpoint constraint.
    /// </summary>
    public int Attach(int pointId, SketchSnap snap)
    {
        if (snap.Origin) return AddConstraint(SkConstraintType.Coincident, pointId, OriginPoint());
        if (snap.PointId >= 0) return snap.PointId == pointId ? -1 : AddConstraint(SkConstraintType.Coincident, pointId, snap.PointId);
        if (snap.MidCurveId >= 0) return Curve(snap.MidCurveId).PointIds.Contains(pointId) ? -1 : AddConstraint(SkConstraintType.Midpoint, pointId, snap.MidCurveId);
        if (snap.CurveId >= 0) return AddConstraint(SkConstraintType.PointOnCurve, pointId, snap.CurveId);
        return snap.Axis switch
        {
            SketchAxis.X => AddConstraint(SkConstraintType.Horizontal, pointId, OriginPoint()),
            SketchAxis.Y => AddConstraint(SkConstraintType.Vertical, pointId, OriginPoint()),
            _ => -1,
        };
    }

    /// <summary>Snap candidates on curves near <paramref name="p"/>: midpoints of lines and arcs (virtual points).</summary>
    public Vec2d? SnapMidpoint(Vec2d p, double tol, out int curveId)
    {
        curveId = -1; double best = tol; Vec2d? res = null;
        foreach (var c in Curves)
        {
            if (c.Type is not (SkCurveType.Line or SkCurveType.Arc)) continue;
            var g = SafeCurve(c);
            if (g == null) continue;
            var m = g.PointAt(0.5);
            var d = Vec2d.Distance(m, p);
            if (d <= best) { best = d; curveId = c.Id; res = m; }
        }
        return res;
    }
}
