using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Text;

namespace TarazedCad.Sketching;

/// <summary>Placement of a text frame: bottom-left corner, unit text direction and size (mm).</summary>
public readonly record struct TextFrame(Vec2d Origin, Vec2d XDir, double Width, double Height)
{
    public Vec2d YDir => XDir.Perp();
    public Vec2d At(double x, double y) => Origin + XDir * x + YDir * y;
    /// <summary>Rotation of the text direction from +X (radians).</summary>
    public double Angle => XDir.Angle;
    public Vec2d Center => At(Width / 2, Height / 2);
    public bool Contains(Vec2d p, double tol = 0)
    {
        var d = p - Origin;
        double x = Vec2d.Dot(d, XDir), y = Vec2d.Dot(d, YDir);
        return x >= -tol && y >= -tol && x <= Width + tol && y <= Height + tol;
    }
}

public sealed partial class SketchModel
{
    /// <summary>Sketch texts (see <see cref="SkText"/>). Ids share the sketch id space.</summary>
    public List<SkText> Texts { get; set; } = new();

    // Generated geometry, keyed by everything it depends on (immutable, so clones may share it).
    private Dictionary<int, (string Key, TextGeometry Geo)> _textGeo = new();
    private Dictionary<int, (string Key, List<Region2d> Regions)> _textRegions = new();

    public SkText? TryText(int id) { foreach (var t in Texts) if (t.Id == id) return t; return null; }
    public SkText Text(int id) => TryText(id) ?? throw new KeyNotFoundException($"Sketch text {id} does not exist.");
    public bool IsText(int id) => TryText(id) != null;

    /// <summary>
    /// Adds text with a fitted frame. <paramref name="anchor"/> is the alignment point of the frame (bottom-left for
    /// Left/Bottom, centre for Center/Middle, ...); <paramref name="angle"/> rotates the frame about it (radians).
    /// When <paramref name="frameSize"/> is given the frame has that size (no fitting) and its bottom-left corner is at
    /// <paramref name="anchor"/>. Returns the text id; the frame points and lines are in <see cref="SkText.PointIds"/> and
    /// <see cref="SkText.CurveIds"/>.
    /// </summary>
    public int AddText(string text, Vec2d anchor, double height, string? font = null, double angle = 0,
        SkTextHAlign hAlign = SkTextHAlign.Left, SkTextVAlign vAlign = SkTextVAlign.Bottom, Vec2d? frameSize = null,
        bool bold = false, bool italic = false, double letterSpacing = 0, string? heightExpression = null)
    {
        if (string.IsNullOrEmpty(text)) throw new ArgumentException("Text is empty.");
        if (!(height > 0) || double.IsInfinity(height)) throw new ArgumentException("Text height must be positive.");
        var t = new SkText
        {
            Text = text, Font = string.IsNullOrWhiteSpace(font) ? FontCatalog.DefaultFamily : font.Trim(), Height = height,
            HeightExpression = heightExpression, HAlign = hAlign, VAlign = vAlign, Bold = bold, Italic = italic, LetterSpacing = letterSpacing,
            FitFrame = frameSize == null,
        };
        var xd = Vec2d.FromAngle(angle); var yd = xd.Perp();
        double w, h;
        Vec2d bl;
        if (frameSize is { } fs)
        {
            w = Math.Max(fs.X, 0); h = Math.Max(fs.Y, 0);
            bl = anchor;
        }
        else
        {
            var (mw, mh, _) = TextLayout.Measure(t);
            w = mw; h = mh;
            var (fx, fy) = AlignFractions(t);
            bl = anchor - xd * (fx * w) - yd * (fy * h);
        }
        // A frame needs non-degenerate edges for its constraints.
        double minSide = Math.Max(height * 1e-3, 1e-6);
        w = Math.Max(w, minSide); h = Math.Max(h, minSide);
        var p0 = AddPoint(bl); var p1 = AddPoint(bl + xd * w); var p2 = AddPoint(bl + xd * w + yd * h); var p3 = AddPoint(bl + yd * h);
        var l0 = AddLine(p0, p1, true); var l1 = AddLine(p1, p2, true); var l2 = AddLine(p2, p3, true); var l3 = AddLine(p3, p0, true);
        AddConstraint(SkConstraintType.Perpendicular, l0, l1);
        AddConstraint(SkConstraintType.Parallel, l0, l2);
        AddConstraint(SkConstraintType.Parallel, l1, l3);
        t.PointIds = new List<int> { p0, p1, p2, p3 };
        t.CurveIds = new List<int> { l0, l1, l2, l3 };
        t.Id = NewId();
        Texts.Add(t);
        return t.Id;
    }

    private static (double Fx, double Fy) AlignFractions(SkText t) => (
        t.HAlign switch { SkTextHAlign.Center => 0.5, SkTextHAlign.Right => 1, _ => 0 },
        t.VAlign switch { SkTextVAlign.Middle => 0.5, SkTextVAlign.Top => 1, _ => 0 });

    /// <summary>Current frame of a text from its corner points (direction from the bottom edge).</summary>
    public TextFrame FrameOf(SkText t)
    {
        if (t.PointIds.Count < 4 || t.PointIds.Any(id => TryPoint(id) == null)) return new TextFrame(Vec2d.Zero, Vec2d.UnitX, 0, 0);
        var p0 = Point(t.PointIds[0]).Position; var p1 = Point(t.PointIds[1]).Position; var p3 = Point(t.PointIds[3]).Position;
        var e = p1 - p0;
        var w = e.Length;
        var xd = w > 1e-12 ? e / w : Vec2d.UnitX;
        var h = Vec2d.Dot(p3 - p0, xd.Perp());
        return new TextFrame(p0, xd, w, Math.Max(0, h));
    }

    /// <summary>
    /// Resizes the frame of a <see cref="SkText.FitFrame"/> text to its text block, keeping the alignment point (e.g.
    /// the centre for centred text) where it is. Returns true when points moved (solve afterwards).
    /// </summary>
    public bool FitTextFrame(SkText t)
    {
        if (!t.FitFrame || t.PointIds.Count < 4 || t.PointIds.Any(id => TryPoint(id) == null)) return false;
        var pts = t.PointIds.Select(Point).ToList();
        if (pts.Any(p => p.Fixed || p.IsReference)) return false;
        var f = FrameOf(t);
        var (w, h, _) = TextLayout.Measure(t);
        double minSide = Math.Max(t.Height * 1e-3, 1e-6);
        w = Math.Max(w, minSide); h = Math.Max(h, minSide);
        if (Math.Abs(w - f.Width) <= 1e-9 && Math.Abs(h - f.Height) <= 1e-9) return false;
        var (fx, fy) = AlignFractions(t);
        var anchor = f.At(fx * f.Width, fy * f.Height);
        var bl = anchor - f.XDir * (fx * w) - f.YDir * (fy * h);
        pts[0].MoveTo(bl);
        pts[1].MoveTo(bl + f.XDir * w);
        pts[2].MoveTo(bl + f.XDir * w + f.YDir * h);
        pts[3].MoveTo(bl + f.YDir * h);
        Touch();
        return true;
    }

    /// <summary>Fits every <see cref="SkText.FitFrame"/> frame (call before solving). Returns true if any frame moved.</summary>
    public bool FitTextFrames()
    {
        bool any = false;
        foreach (var t in Texts) any |= FitTextFrame(t);
        return any;
    }

    /// <summary>Moves a text (its whole frame) by <paramref name="delta"/> without solving.</summary>
    public void MoveText(int id, Vec2d delta)
    {
        var t = Text(id);
        foreach (var pid in t.PointIds) if (TryPoint(pid) is { } p && !p.Fixed) p.MoveTo(p.Position + delta);
        Touch();
    }

    /// <summary>Rotates a text frame about its alignment point to the absolute direction <paramref name="angle"/> (radians).</summary>
    public void SetTextAngle(int id, double angle)
    {
        var t = Text(id);
        if (t.PointIds.Count < 4) return;
        var f = FrameOf(t);
        var (fx, fy) = AlignFractions(t);
        var anchor = f.At(fx * f.Width, fy * f.Height);
        var xd = Vec2d.FromAngle(angle); var yd = xd.Perp();
        var bl = anchor - xd * (fx * f.Width) - yd * (fy * f.Height);
        Point(t.PointIds[0]).MoveTo(bl);
        Point(t.PointIds[1]).MoveTo(bl + xd * f.Width);
        Point(t.PointIds[2]).MoveTo(bl + xd * f.Width + yd * f.Height);
        Point(t.PointIds[3]).MoveTo(bl + yd * f.Height);
        Touch();
    }

    private string TextKey(SkText t, TextFrame f) => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"{t.Text}\u0001{t.Font}\u0001{t.Bold}{t.Italic}\u0001{t.Height:R}\u0001{t.LetterSpacing:R}\u0001{t.LineSpacing:R}\u0001{t.HAlign}{t.VAlign}\u0001{f.Origin.X:R},{f.Origin.Y:R},{f.XDir.X:R},{f.XDir.Y:R},{f.Width:R},{f.Height:R}");

    /// <summary>Glyph geometry of a text in sketch coordinates (cached until the text or its frame changes).</summary>
    public TextGeometry TextGeometryOf(SkText t)
    {
        var f = FrameOf(t);
        var key = TextKey(t, f);
        lock (_textGeo)
        {
            if (_textGeo.TryGetValue(t.Id, out var c) && c.Key == key) return c.Geo;
        }
        TextGeometry geo;
        try { geo = TextLayout.Build(t, f.Origin, f.XDir, f.Width, f.Height); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or InvalidDataException or IndexOutOfRangeException)
        {
            geo = new TextGeometry(Array.Empty<Loop2d>(), Array.Empty<IReadOnlyList<Vec2d>>(), t.IsStrokeFont, t.Font, "Text layout failed: " + e.Message, 0, 0);
        }
        lock (_textGeo) _textGeo[t.Id] = (key, geo);
        return geo;
    }

    /// <summary>
    /// The filled glyph areas of a text (non-zero rule, so letters keep their counters as holes: 'O', 'A', 'B', '8'),
    /// one region per connected piece of ink. Empty for stroke fonts and construction text. Cached.
    /// </summary>
    public List<Region2d> TextRegions(int textId)
    {
        var t = Text(textId);
        if (t.IsStrokeFont) return new List<Region2d>();
        var geo = TextGeometryOf(t);
        var key = TextKey(t, FrameOf(t));
        lock (_textRegions)
        {
            if (_textRegions.TryGetValue(t.Id, out var c) && c.Key == key) return c.Regions;
        }
        var regions = geo.Contours.Count == 0 ? new List<Region2d>() : RegionBoolean.FillNonZero(geo.Contours, 1e-7);
        regions = regions
            .OrderBy(r => r.Bounds().Min.X).ThenBy(r => r.Bounds().Min.Y).ToList();
        lock (_textRegions) _textRegions[t.Id] = (key, regions);
        return regions;
    }

    /// <summary>Engraving paths of a text: Hershey pen strokes, or the outline contours of TrueType text (closed polylines).</summary>
    public IEnumerable<IReadOnlyList<Vec2d>> TextStrokes(int textId, double chordTol = 0.005) => TextGeometryOf(Text(textId)).EngravingPaths(chordTol);

    /// <summary>Text curves taking part in profile detection (outline fonts, non-construction).</summary>
    internal IEnumerable<(int CurveId, Curve2d Curve)> TextProfileCurves()
    {
        foreach (var t in Texts)
        {
            if (t.Construction || t.IsStrokeFont) continue;
            foreach (var loop in TextGeometryOf(t).Contours)
                foreach (var seg in loop.Segments) yield return (t.Id, seg);
        }
    }

    /// <summary>
    /// Text under <paramref name="p"/>: inside its frame or within <paramref name="tol"/> of its glyphs. Returns the text
    /// id or -1. The smallest frame wins.
    /// </summary>
    public int HitText(Vec2d p, double tol)
    {
        int best = -1; double bestArea = double.MaxValue;
        foreach (var t in Texts)
        {
            var f = FrameOf(t);
            bool hit = f.Contains(p, tol);
            if (!hit)
            {
                var geo = TextGeometryOf(t);
                foreach (var s in geo.Strokes)
                {
                    for (int i = 0; i + 1 < s.Count && !hit; i++) hit = CurveMath.Distance(new LineSeg2d(s[i], s[i + 1]), p) <= tol;
                    if (hit) break;
                }
                if (!hit)
                    foreach (var c in geo.Contours)
                    {
                        if (!c.Bounds().Contains(p, tol)) continue;
                        if (c.Segments.Any(seg => seg.Bounds().Contains(p, tol) && CurveMath.Distance(seg, p) <= tol)) { hit = true; break; }
                    }
            }
            if (!hit) continue;
            var area = Math.Max(f.Width * f.Height, 1e-12);
            if (area < bestArea) { bestArea = area; best = t.Id; }
        }
        return best;
    }

    /// <summary>The text whose frame uses this point or line, or null.</summary>
    public SkText? TextOwning(int entityId)
    {
        foreach (var t in Texts) if (t.PointIds.Contains(entityId) || t.CurveIds.Contains(entityId)) return t;
        return null;
    }

    /// <summary>Removes a text together with its frame (points, lines and their constraints).</summary>
    private void DeleteTextInternal(SkText t, HashSet<int> removed)
    {
        Texts.Remove(t);
        removed.Add(t.Id);
        foreach (var cid in t.CurveIds)
            if (TryCurve(cid) is { } c) DeleteCurveInternal(c, removed);
        foreach (var pid in t.PointIds)
            if (TryPoint(pid) is { } p && !Curves.Any(c => c.PointIds.Contains(pid))) { Points.Remove(p); removed.Add(pid); }
        Touch();
    }

    /// <summary>After curves/points were deleted: texts that lost part of their frame are deleted with the rest of it.</summary>
    private void DeleteTextsReferencing(HashSet<int> removed)
    {
        foreach (var t in Texts.Where(t => t.PointIds.Any(removed.Contains) || t.CurveIds.Any(removed.Contains)).ToList())
            DeleteTextInternal(t, removed);
    }

    private void CopyTextCachesFrom(SketchModel other)
    {
        lock (other._textGeo) _textGeo = new Dictionary<int, (string, TextGeometry)>(other._textGeo);
        lock (other._textRegions) _textRegions = new Dictionary<int, (string, List<Region2d>)>(other._textRegions);
    }
}
