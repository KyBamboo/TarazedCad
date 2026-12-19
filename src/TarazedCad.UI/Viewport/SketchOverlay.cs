using TarazedCad.Core.Data;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.UI.Toolkit;
using TarazedCad.Util;

namespace TarazedCad.UI.Viewport;

/// <summary>Display state for drawing one sketch.</summary>
public sealed class SketchDrawState
{
    public required string SketchId { get; init; }
    public required Frame3d Frame { get; init; }
    public required SketchModel Model { get; init; }
    public required IReadOnlyList<Region2d> Regions { get; init; }
    public HashSet<int> FullyConstrained { get; init; } = new();
    public bool IsActive { get; init; }
    public bool ShowProfiles { get; init; } = true;
    public bool ShowDimensions { get; init; } = true;
    public bool ShowConstraints { get; init; } = true;
    public bool ShowPoints { get; init; } = true;
    public string LengthUnit { get; init; } = "mm";
}

/// <summary>
/// Draws sketches over the 3D view with the 2D painter (crisp anti-aliased curves, always on top like
/// Fusion): profiles, curves coloured by constraint state, points, dimensions and constraint glyphs.
/// </summary>
public sealed partial class SketchOverlay
{
    /// <summary>
    /// Profile fill triangles by (sketch, region index, outline hash); cleared when it passes 2000 entries.
    /// </summary>
    private readonly Dictionary<(string, int, int), List<(Vec2d A, Vec2d B, Vec2d C)>> _triCache = new();
    /// <summary>Screen boxes of the active sketch's dimension labels as last drawn (constraint id → box), for picking.</summary>
    private readonly Dictionary<int, Rect> _labelBoxes = new();

    /// <summary>
    /// Dimension whose value label box (as last drawn, with 2 px slack) contains a screen point, or -1. The label drawn last
    /// (on top) wins.
    /// </summary>
    public int LabelAt(Vec2f screen)
    {
        int hit = -1;
        foreach (var (id, box) in _labelBoxes) if (box.Inset(-2).Contains(screen)) hit = id;
        return hit;
    }

    /// <summary>
    /// Draws one sketch over the 3D view in this order: profile fills, texts, curves, then (active sketch only) spline
    /// control polygons, points, the origin dot, dimensions and constraint glyphs. Sketch coordinates map to the
    /// screen through the sketch frame (sketch → world) and the camera (world → screen).
    /// </summary>
    public void Draw(IPainter p, Theme t, ViewCamera cam, SketchDrawState s, SelectionView sel)
    {
        var f = s.Frame;
        Vec2f S(Vec2d q) => cam.Project(f.PointAt(q)).Screen;
        // World size of one pixel at the sketch origin (sketch units are world mm): the chord tolerance for curves.
        var px = cam.PixelSize(f.Origin);
        var m = s.Model;
        // Profiles.
        if (s.ShowProfiles)
        {
            for (int i = 0; i < s.Regions.Count; i++)
            {
                var item = new SelItem(SelKind.Profile, s.SketchId, i);
                bool selected = sel.IsSelected(item), hov = sel.IsHover(item);
                // Inactive sketches fill their profiles only while profiles can be picked, or when selected or
                // hovered.
                if (!s.IsActive && !selected && !hov && !sel.ProfilesPickable) continue;
                var col = selected ? t.Selected.WithAlpha(110) : hov ? t.Preselect.WithAlpha(90) : t.Profile;
                foreach (var (a, b, c) in Triangles(s, i)) p.FillTriangle(S(a), S(b), S(c), col);
            }
        }
        // Text glyphs (and the whole-text profile highlight).
        DrawTexts(p, t, s, S, sel, px);
        // Curves.
        foreach (var c in m.Curves)
        {
            Curve2d geo;
            try { geo = m.ToCurve2d(c.Id); } catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException) { continue; }
            var item = new SelItem(SelKind.SketchCurve, s.SketchId, c.Id);
            bool selected = sel.IsSelected(item), hov = sel.IsHover(item);
            // Colour by kind and state (projected reference, construction, fully constrained, free), dimmed outside
            // the active sketch; hover and selection override it.
            Col col = c.IsReference ? t.SketchReference : c.Construction ? t.SketchConstruction : s.FullyConstrained.Contains(c.Id) ? t.SketchFixed : t.SketchCurve;
            if (!s.IsActive) col = col.WithAlpha(150);
            if (hov) col = t.Preselect;
            if (selected) col = t.Selected;
            // Half-pixel chord tolerance: smooth at any zoom.
            var pts = geo.Polyline(Math.Max(px * 0.5, 1e-4));
            var sp = new Vec2f[pts.Count];
            for (int i = 0; i < pts.Count; i++) sp[i] = S(pts[i]);
            float w = selected || hov ? 2.6f : 1.7f;
            if (c.Construction) DashedPolyline(p, sp, w, col, 7, 5);
            else p.Polyline(sp, w, col);
        }
        if (!s.IsActive)
        {
            // A sketch that is not being edited shows its points only while a command picks them (Wall Infill's Aim
            // Points), and those picked or under the mouse at any time: without them the corner to click, the one
            // about to be taken and the ones already taken could not be told from the lines.
            foreach (var pt in m.Points)
            {
                var item = new SelItem(SelKind.SketchPoint, s.SketchId, pt.Id);
                bool selected = sel.IsSelected(item), hov = sel.IsHover(item);
                if (!selected && !hov && !sel.PointsPickable) continue;
                var sp = S(pt.Position);
                var r = selected || hov ? 4.5f : 3f;
                p.FillRect(new Rect(sp.X - r, sp.Y - r, 2 * r, 2 * r), Col.White);
                p.StrokeRoundRect(new Rect(sp.X - r, sp.Y - r, 2 * r, 2 * r), 1, 1.4f, selected ? t.Selected : hov ? t.Preselect : t.SketchPoint);
            }
            return;
        }
        _labelBoxes.Clear();
        // Control polygons of control-point (NURBS) splines: their points sit off the curve.
        if (s.ShowPoints)
            foreach (var c in m.Curves)
            {
                if (c.Nurbs == null || c.PointIds.Count < 2) continue;
                var cp = new Vec2f[c.PointIds.Count];
                bool ok = true;
                for (int i = 0; i < cp.Length && ok; i++) { if (m.IsPoint(c.PointIds[i])) cp[i] = S(m.Point(c.PointIds[i]).Position); else ok = false; }
                if (ok) DashedPolyline(p, cp, 1f, t.SketchConstruction.WithAlpha(120), 3, 3);
            }
        // Points.
        if (s.ShowPoints)
            foreach (var pt in m.Points)
            {
                var item = new SelItem(SelKind.SketchPoint, s.SketchId, pt.Id);
                bool selected = sel.IsSelected(item), hov = sel.IsHover(item);
                // The sketch-origin point is the origin dot drawn below (boxed only when selected).
                if (!selected && !hov && m.IsOriginPoint(pt.Id)) continue;
                var sp = S(pt.Position);
                var col = selected ? t.Selected : hov ? t.Preselect : pt.Fixed || s.FullyConstrained.Contains(pt.Id) ? t.SketchFixed : t.SketchPoint;
                var r = selected || hov ? 4.5f : 3f;
                p.FillRect(new Rect(sp.X - r, sp.Y - r, 2 * r, 2 * r), Col.White);
                p.StrokeRoundRect(new Rect(sp.X - r, sp.Y - r, 2 * r, 2 * r), 1, 1.4f, col);
            }
        // Origin of the sketch.
        var o = S(Vec2d.Zero);
        p.FillCircle(o, 3, t.SketchFixed.WithAlpha(160));
        // Dimensions.
        if (s.ShowDimensions)
            foreach (var c in m.Constraints.Where(c => c.IsDimension))
                DrawDimension(p, t, cam, s, c, sel, px);
        // Constraint glyphs.
        DrawGlyphs(p, t, s, S, sel);
    }

    private List<(Vec2d, Vec2d, Vec2d)> Triangles(SketchDrawState s, int regionIndex)
    {
        var region = s.Regions[regionIndex];
        var key = (s.SketchId, regionIndex, RegionHash(region));
        if (_triCache.TryGetValue(key, out var tris)) return tris;
        if (_triCache.Count > 2000) _triCache.Clear();
        tris = new List<(Vec2d, Vec2d, Vec2d)>();
        try
        {
            var size = Math.Max(1e-3, region.Bounds().Size.Length);
            // Chord tolerance 0.2% of the region's size, independent of zoom, so cached triangles stay valid.
            var (v, idx) = region.Triangulate(size * 0.002);
            for (int i = 0; i + 2 < idx.Count; i += 3) tris.Add((v[idx[i]], v[idx[i + 1]], v[idx[i + 2]]));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IndexOutOfRangeException) { }
        _triCache[key] = tris;
        return tris;
    }

    /// <summary>
    /// Change key of a region's fill: every segment of the outer loop and of each hole by both coordinates of its ends
    /// and of three points along it (an arc's bulge, a spline's shape), with the segment and hole counts, so moving
    /// any loop in any direction gives a new key.
    /// </summary>
    internal static int RegionHash(Region2d r)
    {
        var h = new HashCode();
        void Add(Vec2d p) { h.Add(p.X); h.Add(p.Y); }
        void Loop(Loop2d loop)
        {
            h.Add(loop.Segments.Count);
            foreach (var seg in loop.Segments)
            {
                Add(seg.Start); Add(seg.PointAt(0.25)); Add(seg.PointAt(0.5)); Add(seg.PointAt(0.75)); Add(seg.End);
            }
        }
        Loop(r.Outer);
        h.Add(r.Holes.Count);
        foreach (var hole in r.Holes) Loop(hole);
        return h.ToHashCode();
    }

    /// <summary>
    /// Dashed polyline whose dash pattern runs on across vertices (acc carries the phase from segment to segment).
    /// </summary>
    public static void DashedPolyline(IPainter p, Vec2f[] pts, float w, Col c, float dash, float gap)
    {
        float period = dash + gap, acc = 0;
        for (int i = 1; i < pts.Length; i++)
        {
            var a = pts[i - 1]; var b = pts[i];
            var len = (b - a).Length;
            if (len < 1e-3f) continue;
            var dir = (b - a) * (1 / len);
            float pos = 0;
            while (pos < len - 1e-4f)
            {
                var phase = acc % period;
                if (phase < dash)
                {
                    var l = Math.Min(dash - phase, len - pos);
                    p.Line(a + dir * pos, a + dir * (pos + l), w, c);
                    pos += l; acc += l;
                }
                else
                {
                    var l = Math.Min(period - phase, len - pos);
                    pos += l; acc += l;
                }
            }
        }
    }

    private void DrawDimension(IPainter p, Theme t, ViewCamera cam, SketchDrawState s, SkConstraint c, SelectionView sel, double px)
    {
        var m = s.Model; var f = s.Frame;
        Vec2f S(Vec2d q) => cam.Project(f.PointAt(q)).Screen;
        DimensionLayout lay;
        // The sketch model lays the dimension out in sketch coordinates (extension lines and arcs, dimension lines and
        // arcs, arrows, label position); here it is mapped to the screen.
        try { lay = m.LayoutDimension(c, px); }
        catch (Exception e) when (e is KeyNotFoundException or ArgumentException or InvalidOperationException or InvalidCastException or IndexOutOfRangeException) { return; }
        var item = new SelItem(SelKind.SketchConstraint, s.SketchId, c.Id);
        var hov = sel.IsHover(item); var selected = sel.IsSelected(item);
        var col = !c.Driving ? t.TextDim : selected ? t.Selected : hov ? t.Preselect : t.Dimension;
        var faint = col.WithAlpha(170);
        var tol = Math.Max(px * 0.5, 1e-4);
        foreach (var (a, b) in lay.Extensions) p.Line(S(a), S(b), 1, faint);
        foreach (var arc in lay.ExtensionArcs) p.Polyline(arc.Polyline(tol).Select(S).ToArray(), 1, faint);
        foreach (var (a, b) in lay.Lines) p.Line(S(a), S(b), 1, col);
        foreach (var arc in lay.Arcs) p.Polyline(arc.Polyline(tol).Select(S).ToArray(), 1, col);
        foreach (var (tip, dir) in lay.Arrows) Arrow(p, S(tip - dir * (px * 8)), S(tip), col);
        var label = lay.Label;
        string text = c.Type switch
        {
            SkConstraintType.Angle => $"{MathX.Deg(c.Value):0.##}°",
            SkConstraintType.Radius => "R" + Fmt(c.Value, s.LengthUnit),
            SkConstraintType.Diameter => "⌀" + Fmt(c.Value, s.LengthUnit),
            _ => Fmt(c.Value, s.LengthUnit),
        };
        // Driven (reference) dimensions read in parentheses, as in Fusion; an expression other than a plain number
        // gets an accent frame.
        if (!c.Driving) text = $"({text})";
        var ls = S(label);
        var tm = p.MeasureText(text, FontSize.Small);
        var box = new Rect(ls.X - tm.X / 2 - 4, ls.Y - 9, tm.X + 8, 18);
        _labelBoxes[c.Id] = box;
        p.FillRoundRect(box, 3, (hov || selected ? t.Preselect : Col.White).WithAlpha(hov || selected ? 60 : 220));
        if (c.Expression != null && !IsPlainNumber(c.Expression)) p.StrokeRoundRect(box, 3, 1, t.Accent.WithAlpha(150));
        p.Text(text, box.X + 4, box.Y + (box.H - p.LineHeight(FontSize.Small)) / 2, col, FontSize.Small);
    }

    private static bool IsPlainNumber(string e) => double.TryParse(e.Replace("mm", "").Replace("deg", "").Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);

    private static string Fmt(double v, string unit)
    {
        // Values are stored in mm and shown in the document's display unit (no suffix for mm).
        var u = Units.Get(unit);
        var d = Math.Round(v / u.ToBase, 3);
        return d.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + (unit == "mm" ? "" : " " + unit);
    }

    private static void Arrow(IPainter p, Vec2f from, Vec2f tip, Col c)
    {
        var d = tip - from; var len = d.Length;
        if (len < 1) return;
        var u = d * (1 / len); var n = new Vec2f(-u.Y, u.X);
        p.FillTriangle(tip, tip - u * 8 + n * 3, tip - u * 8 - n * 3, c);
    }

    /// <summary>
    /// Constraint glyphs. With Show Constraints off only the constraints of selected curves and points are drawn (as in
    /// Fusion), so they can still be inspected and picked.
    /// </summary>
    private static void DrawGlyphs(IPainter p, Theme t, SketchDrawState s, Func<Vec2d, Vec2f> S, SelectionView sel)
    {
        var m = s.Model;
        bool Selected(int id) => sel.IsSelected(new SelItem(SelKind.SketchCurve, s.SketchId, id)) || sel.IsSelected(new SelItem(SelKind.SketchPoint, s.SketchId, id));
        var perCurve = new Dictionary<int, int>();
        foreach (var c in m.Constraints)
        {
            if (c.IsDimension || c.Refs.Count == 0) continue;
            if (IsTextFrameConstraint(m, c)) continue; // a text frame is shown as a box, not as four constrained lines
            if (!HasGlyph(c.Type)) continue; // coincident / point-on-curve drawn implicitly
            // A point snapped onto an origin axis is horizontal/vertical with the sketch origin: shown like point-on-curve
            // (no symbol at the point or at the origin).
            if (c.Type is SkConstraintType.Horizontal or SkConstraintType.Vertical && c.Refs.Any(m.IsOriginPoint)) continue;
            if (!s.ShowConstraints && !c.Refs.Any(Selected)) continue;
            foreach (var r in c.Refs.Take(2))
            {
                Vec2d anchor;
                if (m.Curves.Any(cv => cv.Id == r)) { try { anchor = m.ToCurve2d(r).PointAt(0.5); } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { continue; } }
                else if (m.Points.Any(pt => pt.Id == r)) anchor = m.Point(r).Position;
                else continue;
                perCurve.TryGetValue(r, out var n);
                perCurve[r] = n + 1;
                var sp = S(anchor);
                var item = new SelItem(SelKind.SketchConstraint, s.SketchId, c.Id);
                var hov = sel.IsHover(item) || sel.IsSelected(item);
                var fill = hov ? t.Preselect.WithAlpha(120) : Col.White.WithAlpha(210);
                // Glyph slots run to the right of the anchor, 17 px apart, one per constraint already shown on that
                // entity.
                var slot = new Rect(sp.X + 8 + n * 17, sp.Y + 6, 15, 15);
                if (c.Type is SkConstraintType.Horizontal or SkConstraintType.Vertical)
                {
                    // Fusion's level badge: under a horizontal curve, left of a vertical one (the first glyph on the curve).
                    bool h = c.Type == SkConstraintType.Horizontal;
                    float w = h ? 17 : 8, ht = h ? 8 : 17;
                    var box = n > 0 ? new Rect(slot.CenterX - w / 2, slot.CenterY - ht / 2, w, ht)
                        : h ? new Rect(sp.X - w / 2, sp.Y + 5, w, ht) : new Rect(sp.X - 5 - w, sp.Y - ht / 2, w, ht);
                    DrawLevelBadge(p, box, h, fill, t.Constraint);
                    continue;
                }
                p.FillRoundRect(slot, 3, fill);
                p.StrokeRoundRect(slot, 3, 1, t.Constraint.WithAlpha(160));
                DrawGlyph(p, c.Type, slot, t.Constraint);
            }
        }
    }

    /// <summary>
    /// Horizontal/vertical badge drawn like Fusion's: a small rounded slab along the constrained direction with a solid
    /// line inside one long edge and a row of ticks along the other (a level / ruler).
    /// </summary>
    internal static void DrawLevelBadge(IPainter p, Rect box, bool horizontal, Col fill, Col c)
    {
        p.FillRoundRect(box, 2.5f, fill);
        p.StrokeRoundRect(box, 2.5f, 1, c.WithAlpha(190));
        if (horizontal)
        {
            p.Line(new Vec2f(box.X + 2.5f, box.Y + 2.6f), new Vec2f(box.Right - 2.5f, box.Y + 2.6f), 1.2f, c);
            for (float x = box.X + 3; x < box.Right - 2.5f; x += 2.5f) p.FillRect(new Rect(x, box.Bottom - 3.2f, 1.2f, 1.2f), c);
        }
        else
        {
            p.Line(new Vec2f(box.X + 2.6f, box.Y + 2.5f), new Vec2f(box.X + 2.6f, box.Bottom - 2.5f), 1.2f, c);
            for (float y = box.Y + 3; y < box.Bottom - 2.5f; y += 2.5f) p.FillRect(new Rect(box.Right - 3.2f, y, 1.2f, 1.2f), c);
        }
    }

    private static bool HasGlyph(SkConstraintType type) => type is SkConstraintType.Horizontal or SkConstraintType.Vertical
        or SkConstraintType.Parallel or SkConstraintType.Perpendicular or SkConstraintType.Tangent or SkConstraintType.Equal
        or SkConstraintType.Concentric or SkConstraintType.Midpoint or SkConstraintType.Collinear or SkConstraintType.Symmetric
        or SkConstraintType.Fix;

    /// <summary>
    /// On-canvas constraint symbol: plain strokes sized for the small glyph box (no letters; the toolbar icons are too
    /// detailed at this size): ─ horizontal, │ vertical, // parallel, ⊥ perpendicular, = equal, ◎ concentric, circle and
    /// line tangent, ▼ on a line midpoint, split line collinear, ▶|◀ symmetric, padlock fix.
    /// </summary>
    internal static void DrawGlyph(IPainter p, SkConstraintType type, Rect box, Col c)
    {
        var a = box.Inset(3.5f);
        Vec2f G(float u, float v) => new(a.X + u * a.W, a.Y + v * a.H);
        const float w = 1.5f;
        switch (type)
        {
            case SkConstraintType.Horizontal: p.Line(G(0, 0.5f), G(1, 0.5f), 1.8f, c); break;
            case SkConstraintType.Vertical: p.Line(G(0.5f, 0), G(0.5f, 1), 1.8f, c); break;
            case SkConstraintType.Parallel: p.Line(G(0.05f, 1), G(0.5f, 0), w, c); p.Line(G(0.5f, 1), G(0.95f, 0), w, c); break;
            case SkConstraintType.Perpendicular: p.Line(G(0, 1), G(1, 1), w, c); p.Line(G(0.5f, 1), G(0.5f, 0), w, c); break;
            case SkConstraintType.Equal: p.Line(G(0, 0.25f), G(1, 0.25f), w, c); p.Line(G(0, 0.75f), G(1, 0.75f), w, c); break;
            case SkConstraintType.Concentric:
                p.StrokeCircle(G(0.5f, 0.5f), a.W * 0.5f, 1.2f, c); p.FillCircle(G(0.5f, 0.5f), a.W * 0.17f, c);
                break;
            case SkConstraintType.Tangent:
            {
                var r = a.W * 0.36f; var ctr = G(0.5f, 1) - new Vec2f(0, r);
                p.StrokeCircle(ctr, r, 1.2f, c); p.Line(new Vec2f(a.X, ctr.Y - r), new Vec2f(a.Right, ctr.Y - r), w, c);
                break;
            }
            case SkConstraintType.Midpoint:
                p.Line(G(0, 1), G(1, 1), w, c); p.FillTriangle(G(0.5f, 0.72f), G(0.15f, 0.05f), G(0.85f, 0.05f), c);
                break;
            case SkConstraintType.Collinear:
                p.Line(G(0, 1), G(0.36f, 0.64f), w, c); p.Line(G(0.64f, 0.36f), G(1, 0), w, c); p.FillCircle(G(0.5f, 0.5f), 0.9f, c);
                break;
            case SkConstraintType.Symmetric:
                p.Line(G(0.5f, 0), G(0.5f, 1), 1, c);
                p.FillTriangle(G(0.38f, 0.5f), G(0, 0.15f), G(0, 0.85f), c); p.FillTriangle(G(0.62f, 0.5f), G(1, 0.15f), G(1, 0.85f), c);
                break;
            case SkConstraintType.Fix:
                p.FillRoundRect(new Rect(G(0.1f, 0.45f).X, G(0.1f, 0.45f).Y, a.W * 0.8f, a.H * 0.55f), 1, c);
                p.Arc(G(0.5f, 0.45f), a.W * 0.27f, MathF.PI, 2 * MathF.PI, 1.3f, c);
                break;
        }
    }

}

/// <summary>Selection/hover query facade used by drawing code.</summary>
public sealed class SelectionView
{
    private readonly Selection _sel;
    public SelItem? Hover { get; set; }
    public bool ProfilesPickable { get; set; }
    /// <summary>The command in hand picks sketch points, so sketches that are not being edited show theirs.</summary>
    public bool PointsPickable { get; set; }
    public SelectionView(Selection sel) { _sel = sel; }
    public bool IsSelected(SelItem i) => _sel.Contains(i);
    public bool IsHover(SelItem i) => Hover != null && Hover.SameTarget(i);
}
