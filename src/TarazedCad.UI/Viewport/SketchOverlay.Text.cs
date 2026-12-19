using TarazedCad.Core.Data;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>Viewport picking of sketch text as one profile.</summary>
public static class TextPicking
{
    /// <summary>
    /// Text whose ink is under <paramref name="p"/>: inside a filled glyph region (outline fonts) or within
    /// <paramref name="tol"/> of a stroke (single-line fonts). Construction text is not pickable as a profile. -1 if none.
    /// </summary>
    public static int TextAt(SketchModel m, Vec2d p, double tol)
    {
        foreach (var t in m.Texts)
        {
            if (t.Construction) continue;
            var f = m.FrameOf(t);
            var geo = m.TextGeometryOf(t);
            // Single-line (stroke) fonts have no area: a hit is within the tolerance of a stroke. Outline fonts:
            // inside a glyph.
            if (geo.IsStroke)
            {
                foreach (var s in geo.Strokes)
                    for (int i = 0; i + 1 < s.Count; i++)
                        if (CurveMath.Distance(new LineSeg2d(s[i], s[i + 1]), p) <= tol) return t.Id;
                continue;
            }
            if (!f.Contains(p, f.Height + tol)) continue; // descenders hang below the frame
            foreach (var r in m.TextRegions(t.Id))
                if (r.Bounds().Contains(p) && r.Contains(p)) return t.Id;
        }
        return -1;
    }
}

public sealed partial class SketchOverlay
{
    /// <summary>
    /// Text fill triangles by (sketch, text id, a key of everything that shapes or places the glyphs).
    /// </summary>
    private readonly Dictionary<(string, int, string), List<(Vec2d, Vec2d, Vec2d)>> _textTriCache = new();

    /// <summary>Glyph outlines and pen strokes of the sketch's texts; the whole-text profile fill when selected or hovered.</summary>
    private void DrawTexts(IPainter p, Theme t, SketchDrawState s, Func<Vec2d, Vec2f> S, SelectionView sel, double px)
    {
        var m = s.Model;
        foreach (var text in m.Texts)
        {
            TextGeometry geo;
            try { geo = m.TextGeometryOf(text); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException) { continue; }
            var profileItem = new SelItem(SelKind.Profile, s.SketchId, ProfileRef.TextIndexBase + text.Id);
            bool profSel = sel.IsSelected(profileItem), profHov = sel.IsHover(profileItem);
            bool frameSel = text.CurveIds.Any(c => sel.IsSelected(new SelItem(SelKind.SketchCurve, s.SketchId, c)));
            bool frameHov = text.CurveIds.Any(c => sel.IsHover(new SelItem(SelKind.SketchCurve, s.SketchId, c)));
            if ((profSel || profHov) && !geo.IsStroke)
            {
                var col = profSel ? t.Selected.WithAlpha(120) : t.Preselect.WithAlpha(100);
                foreach (var (a, b, c) in TextTriangles(s, m, text)) p.FillTriangle(S(a), S(b), S(c), col);
            }
            Col ink = text.Construction ? t.SketchConstruction : t.SketchCurve;
            if (!s.IsActive) ink = ink.WithAlpha(150);
            if (profHov || frameHov) ink = t.Preselect;
            if (profSel || frameSel) ink = t.Selected;
            float w = profSel || frameSel || profHov ? 2.2f : 1.4f;
            double tol = Math.Max(px * 0.5, 1e-4);
            foreach (var loop in geo.Contours)
            {
                var pts = loop.ToPolygon(tol);
                if (pts.Count < 2) continue;
                var sp = new Vec2f[pts.Count];
                for (int i = 0; i < pts.Count; i++) sp[i] = S(pts[i]);
                if (text.Construction) DashedPolyline(p, sp.Append(sp[0]).ToArray(), w, ink, 5, 4);
                else p.Polyline(sp, w, ink, closed: true);
            }
            // Single-line text: the strokes are what the cutter follows.
            float sw = geo.IsStroke ? (profSel || profHov || frameSel ? 2.6f : 1.8f) : w;
            foreach (var st in geo.Strokes)
            {
                if (st.Count < 2) continue;
                var sp = new Vec2f[st.Count];
                for (int i = 0; i < st.Count; i++) sp[i] = S(st[i]);
                p.Polyline(sp, sw, ink);
            }
        }
    }

    /// <summary>The perpendicular/parallel constraints that keep a text frame rectangular.</summary>
    private static bool IsTextFrameConstraint(SketchModel m, SkConstraint c) =>
        c.Type is SkConstraintType.Perpendicular or SkConstraintType.Parallel && m.Texts.Count > 0 &&
        m.TextOwning(c.Refs[0]) is { } t && c.Refs.All(t.CurveIds.Contains);

    private List<(Vec2d, Vec2d, Vec2d)> TextTriangles(SketchDrawState s, SketchModel m, SkText text)
    {
        var f = m.FrameOf(text);
        var key = (s.SketchId, text.Id, string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{text.Text}|{text.Font}|{text.Bold}{text.Italic}|{text.Height:R}|{text.LetterSpacing:R}|{text.LineSpacing:R}|{text.HAlign}{text.VAlign}|{f.Origin.X:R},{f.Origin.Y:R},{f.Angle:R},{f.Width:R},{f.Height:R}"));
        if (_textTriCache.TryGetValue(key, out var tris)) return tris;
        if (_textTriCache.Count > 200) _textTriCache.Clear();
        tris = new List<(Vec2d, Vec2d, Vec2d)>();
        try
        {
            foreach (var region in m.TextRegions(text.Id))
            {
                var size = Math.Max(1e-3, region.Bounds().Size.Length);
                // Chord tolerance 0.2% of the glyph region's size, independent of zoom, so the cache stays valid.
                var (v, idx) = region.Triangulate(size * 0.002);
                for (int i = 0; i + 2 < idx.Count; i += 3) tris.Add((v[idx[i]], v[idx[i + 1]], v[idx[i + 2]]));
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IndexOutOfRangeException or KeyNotFoundException) { }
        _textTriCache[key] = tris;
        return tris;
    }
}
