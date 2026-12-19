using TarazedCad.Drafting;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Drawings;

/// <summary>A snap candidate in a view: what it refers to and where it is on the sheet.</summary>
public sealed record SnapHit(DimRef Ref, Vec2d Sheet, double Distance, string Kind);

/// <summary>Finds view geometry near sheet points (dimension tools, script arguments given in sheet or model coordinates).</summary>
public static class DrawingSnap
{
    /// <summary>The view under a sheet point: the smallest of the views whose padded bounds contain it.</summary>
    public static PlacedView? ViewAt(IEnumerable<PlacedView> views, Vec2d p, double pad = 4)
    {
        PlacedView? best = null; double bd = double.MaxValue;
        foreach (var v in views)
        {
            var b = v.SheetBounds;
            if (b.IsEmpty || !b.Contains(p, pad)) continue;
            double area = (b.Max.X - b.Min.X) * (b.Max.Y - b.Min.Y);
            if (area < bd) { bd = area; best = v; }
        }
        return best;
    }

    // A point as fractions of the view's bodies' bounding box (re-finds geometry after a size change).
    private static Vec3d? Rel(PlacedView pv, Vec3d p) => pv.Geometry is { WorldBounds.IsEmpty: false } g ? DimRef.Relative(g.WorldBounds, p) : null;

    public static DimRef VertexRef(PlacedView pv, HlrEdgeInfo e, int end) => new()
    {
        Kind = DimRefKind.Vertex, Body = pv.Geometry!.BodyKeys[e.Body], Index = e.Edge, End = end, Hint = end == 1 ? e.End3 : e.Start3,
        HintDir = (e.End3 - e.Start3).Normalized(), HintRel = Rel(pv, end == 1 ? e.End3 : e.Start3),
    };

    private static DimRef CenterRef(PlacedView pv, HlrEdgeInfo e) => new()
    {
        Kind = DimRefKind.Center, Body = pv.Geometry!.BodyKeys[e.Body], Index = e.Edge, Hint = e.Center3, HintDir = e.Axis3, HintRel = Rel(pv, e.Center3),
        Radius = e.Radius,
    };

    private static DimRef EdgeRef(PlacedView pv, HlrEdgeInfo e) => new()
    {
        Kind = e.Kind == CurveKind.Circle ? DimRefKind.Center : DimRefKind.Edge, Body = pv.Geometry!.BodyKeys[e.Body], Index = e.Edge,
        Hint = e.Kind == CurveKind.Circle ? e.Center3 : (e.Start3 + e.End3) * 0.5,
        HintDir = e.Kind == CurveKind.Circle ? e.Axis3 : (e.End3 - e.Start3).Normalized(),
        HintRel = Rel(pv, e.Kind == CurveKind.Circle ? e.Center3 : (e.Start3 + e.End3) * 0.5),
        Radius = e.Kind == CurveKind.Circle ? e.Radius : 0,
    };

    /// <summary>Points: edge ends (vertices), circle centres and arc ends near <paramref name="p"/> (sheet mm).</summary>
    public static List<SnapHit> Points(PlacedView pv, Vec2d p, double radius)
    {
        var hits = new List<SnapHit>();
        var g = pv.Geometry;
        if (g == null) return hits;
        foreach (var e in g.Hlr.Edges)
        {
            if (!e.AnyDrawn) continue;
            if (!e.Closed)
                foreach (var end in new[] { 0, 1 })
                {
                    var s = pv.ToSheet(end == 1 ? e.End : e.Start);
                    var d = Vec2d.Distance(s, p);
                    if (d <= radius) hits.Add(new SnapHit(VertexRef(pv, e, end), s, d, "vertex"));
                }
            // Centres count as 10 % nearer, so a centre wins over an arc end at the same spot.
            if (e.Kind == CurveKind.Circle && e.TrueCircle)
            {
                var s = pv.ToSheet(e.Center);
                var d = Vec2d.Distance(s, p);
                if (d <= radius) hits.Add(new SnapHit(CenterRef(pv, e), s, d * 0.9, "center"));
            }
        }
        if (pv.ClipCenter is { } cc) hits.RemoveAll(h => Vec2d.Distance(pv.FromSheet(h.Sheet), cc) > pv.ClipRadius + 1e-9);
        return hits.OrderBy(h => h.Distance).ToList();
    }

    /// <summary>The vertex or circle centre nearest a world point (script arguments in model coordinates).</summary>
    public static SnapHit? PointAt3d(PlacedView pv, Vec3d w, double tol = 0.5)
    {
        var g = pv.Geometry;
        if (g == null) return null;
        SnapHit? best = null;
        foreach (var e in g.Hlr.Edges)
        {
            if (!e.Closed)
                foreach (var end in new[] { 0, 1 })
                {
                    var d = Vec3d.Distance(end == 1 ? e.End3 : e.Start3, w);
                    if (d <= tol && (best == null || d < best.Distance)) best = new SnapHit(VertexRef(pv, e, end), pv.ToSheet(end == 1 ? e.End : e.Start), d, "vertex");
                }
            if (e.Kind == CurveKind.Circle)
            {
                var d = Vec3d.Distance(e.Center3, w);
                if (d <= tol && (best == null || d < best.Distance)) best = new SnapHit(CenterRef(pv, e), pv.ToSheet(e.Center), d, "center");
            }
        }
        // A point that is not a vertex: a fixed view-plane point.
        return best ?? new SnapHit(new DimRef { Kind = DimRefKind.Point, Point = pv.Frame.Project(w), Hint = w }, pv.ToSheet(pv.Frame.Project(w)), 0, "point");
    }

    /// <summary>True circles (seen along the axis) near a sheet point.</summary>
    public static SnapHit? Circle(PlacedView pv, Vec2d p, double radius)
    {
        var g = pv.Geometry;
        if (g == null) return null;
        SnapHit? best = null;
        foreach (var e in g.Hlr.Edges.Where(e => e.Kind == CurveKind.Circle && e.TrueCircle && e.AnyDrawn))
        {
            var c = pv.ToSheet(e.Center); double r = e.Radius * pv.Scale;
            var d = Math.Abs(Vec2d.Distance(c, p) - r);
            // Arcs: only near their angular extent.
            if (!e.Closed && Vec2d.Distance(c, p) > 1e-9)
            {
                var a = pv.ToSheet(e.Start); var b = pv.ToSheet(e.End);
                if (Math.Min(Vec2d.Distance(a, p), Vec2d.Distance(b, p)) > Math.Max(r * 2, radius) && d > radius * 0.5) continue;
            }
            if (d <= radius && (best == null || d < best.Distance)) best = new SnapHit(EdgeRef(pv, e), c, d, e.Closed ? "circle" : "arc");
        }
        return best;
    }

    /// <summary>A circle around a world point's axis (scripts: the centre of a hole in model coordinates).</summary>
    public static SnapHit? CircleAt3d(PlacedView pv, Vec3d w, double tol = 0.5)
    {
        var g = pv.Geometry;
        if (g == null) return null;
        SnapHit? best = null;
        foreach (var e in g.Hlr.Edges.Where(e => e.Kind == CurveKind.Circle && e.TrueCircle))
        {
            // Distance from the point to the circle's axis line.
            var v = w - e.Center3; var d = (v - e.Axis3 * Vec3d.Dot(v, e.Axis3)).Length;
            // Prefer the nearer (visible) circle along the axis.
            double score = d + 1e-6 * Math.Abs(Vec3d.Dot(v, e.Axis3)) + (e.AnyVisible ? 0 : 1e-3);
            if (d <= tol && (best == null || score < best.Distance)) best = new SnapHit(EdgeRef(pv, e), pv.ToSheet(e.Center), score, e.Closed ? "circle" : "arc");
        }
        return best;
    }

    /// <summary>Straight edges and cylinder silhouettes near a sheet point.</summary>
    public static SnapHit? Line(PlacedView pv, Vec2d p, double radius)
    {
        var g = pv.Geometry;
        if (g == null) return null;
        SnapHit? best = null;
        double Seg(Vec2d a, Vec2d b)
        {
            var ab = b - a; double l2 = Vec2d.Dot(ab, ab);
            double t = l2 > 0 ? MathX.Clamp(Vec2d.Dot(p - a, ab) / l2, 0, 1) : 0;
            return Vec2d.Distance(a + ab * t, p);
        }
        foreach (var e in g.Hlr.Edges.Where(e => e.Kind == CurveKind.Line && e.AnyDrawn))
        {
            var a = pv.ToSheet(e.Start); var b = pv.ToSheet(e.End);
            if (Vec2d.Distance(a, b) < 1e-6) continue;
            var d = Seg(a, b);
            if (d <= radius && (best == null || d < best.Distance)) best = new SnapHit(EdgeRef(pv, e), (a + b) * 0.5, d, "edge");
        }
        foreach (var s in g.Hlr.Silhouettes)
        {
            var a = pv.ToSheet(s.Start); var b = pv.ToSheet(s.End);
            var d = Seg(a, b);
            if (d <= radius && (best == null || d < best.Distance))
                best = new SnapHit(new DimRef { Kind = DimRefKind.Silhouette, Body = g.BodyKeys[s.Body], Index = s.Face, End = s.Side, Hint = pv.Frame.Unproject((s.Start + s.End) * 0.5) }, (a + b) * 0.5, d, "silhouette");
        }
        return best;
    }

    /// <summary>A straight edge through two world points (scripts).</summary>
    public static SnapHit? LineAt3d(PlacedView pv, Vec3d w, double tol = 0.5)
    {
        var g = pv.Geometry;
        if (g == null) return null;
        SnapHit? best = null;
        foreach (var e in g.Hlr.Edges.Where(e => e.Kind == CurveKind.Line))
        {
            var ab = e.End3 - e.Start3; double l2 = Vec3d.Dot(ab, ab);
            double t = l2 > 0 ? MathX.Clamp(Vec3d.Dot(w - e.Start3, ab) / l2, 0, 1) : 0;
            var d = Vec3d.Distance(e.Start3 + ab * t, w);
            if (d <= tol && (best == null || d < best.Distance)) best = new SnapHit(EdgeRef(pv, e), pv.ToSheet((e.Start + e.End) * 0.5), d, "edge");
        }
        return best;
    }
}
