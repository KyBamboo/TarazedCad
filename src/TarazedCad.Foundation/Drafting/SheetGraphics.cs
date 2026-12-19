using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Drafting;

/// <summary>Line classes of an engineering drawing (ASME Y14.2 / ISO 128): each has a weight and a dash pattern.</summary>
public enum LineClass
{
    /// <summary>Visible object lines (thick).</summary>
    Visible,
    /// <summary>Hidden lines (thin, dashed).</summary>
    Hidden,
    /// <summary>Tangent edges between smoothly joined faces (thin, continuous).</summary>
    Tangent,
    /// <summary>Centre lines of cylinders (thin, long-short dashes).</summary>
    Center,
    /// <summary>Centre marks of holes, already broken into dashes (thin, continuous).</summary>
    CenterMark,
    /// <summary>Dimension, extension and leader lines, arrowheads (thin).</summary>
    Dimension,
    /// <summary>Section hatching (thin).</summary>
    Hatch,
    /// <summary>Sheet frame and title block outline (thick).</summary>
    Border,
    /// <summary>Title block grid, zone ticks, detail circles (thin).</summary>
    Thin,
    /// <summary>Cutting-plane lines of section views (thick, long-short-short dashes).</summary>
    CuttingPlane,
    /// <summary>Text.</summary>
    Text,
}

/// <summary>Stroke of a line class: width (mm on paper) and dash pattern (mm, dash/gap alternating; null = continuous).</summary>
public sealed record LineStyle(double Width, double[]? Dash);

/// <summary>Line weights, dash patterns and DXF layers per <see cref="LineClass"/>, shared by every output.</summary>
public static class DraftStyles
{
    // ASME Y14.2: thick 0.6 mm, thin 0.3 mm; slightly lighter visible weight reads better at A/B sizes.
    // Dash arrays are paper mm: hidden = 3 dash / 1.5 gap; centre = 16 long, gap, 3 short, gap; cutting plane = one
    // long dash and two short ones (the "phantom" pattern).
    public static LineStyle For(LineClass c) => c switch
    {
        LineClass.Visible => new(0.5, null),
        LineClass.Hidden => new(0.3, new[] { 3.0, 1.5 }),
        LineClass.Tangent => new(0.25, null),
        LineClass.Center => new(0.25, new[] { 16.0, 1.5, 3.0, 1.5 }),
        LineClass.CenterMark => new(0.25, null),
        LineClass.Dimension => new(0.25, null),
        LineClass.Hatch => new(0.18, null),
        LineClass.Border => new(0.7, null),
        LineClass.Thin => new(0.25, null),
        LineClass.CuttingPlane => new(0.6, new[] { 20.0, 2.0, 3.0, 2.0, 3.0, 2.0 }),
        _ => new(0.25, null),
    };

    /// <summary>DXF layer of a line class.</summary>
    public static string Layer(LineClass c) => c switch
    {
        LineClass.Visible or LineClass.Tangent => "VISIBLE",
        LineClass.Hidden => "HIDDEN",
        LineClass.Center or LineClass.CenterMark or LineClass.CuttingPlane => "CENTER",
        LineClass.Dimension => "DIM",
        LineClass.Hatch => "HATCH",
        LineClass.Text => "TEXT",
        _ => "BORDER",
    };
}

public enum TextH { Left, Center, Right }
public enum TextV { Baseline, Bottom, Middle, Top }

public abstract class SheetItem
{
    public LineClass Class { get; init; }
    /// <summary>Owner of the item ("view:ID", "dim:ID", "note:ID", "title"), for picking in the editor.</summary>
    public string? Tag { get; init; }
}

public sealed class SheetCurve : SheetItem { public required Curve2d Curve { get; init; } }

/// <summary>Filled polygon (arrowheads, the projection symbol's solid parts).</summary>
public sealed class SheetFill : SheetItem { public required List<Vec2d> Polygon { get; init; } }

/// <summary>Single-line text; <see cref="Height"/> is the capital-letter height in mm.</summary>
public sealed class SheetText : SheetItem
{
    public required Vec2d Position { get; init; }
    public required string Text { get; init; }
    public double Height { get; init; } = 3;
    /// <summary>Radians, counter-clockwise.</summary>
    public double Rotation { get; init; }
    public TextH H { get; init; }
    public TextV V { get; init; } = TextV.Baseline;
}

/// <summary>Section hatching of an even-odd region, optionally clipped to a circle (detail views).</summary>
public sealed class SheetHatch : SheetItem
{
    public required List<List<Vec2d>> Loops { get; init; }
    public double AngleDeg { get; init; } = 45;
    public double Spacing { get; init; } = 2.5;
    public Vec2d? ClipCenter { get; init; }
    public double ClipRadius { get; init; }
}

/// <summary>
/// A drawing sheet as device-independent vector graphics in millimetres (origin bottom-left, Y up). The PDF and DXF
/// writers and the editor all render from this list, so they agree.
/// </summary>
public sealed class SheetGraphics
{
    public double Width { get; init; }
    public double Height { get; init; }
    public string Name { get; init; } = "";
    public List<SheetItem> Items { get; } = new();

    public void Curve(Curve2d c, LineClass cls, string? tag = null) => Items.Add(new SheetCurve { Curve = c, Class = cls, Tag = tag });
    public void Line(Vec2d a, Vec2d b, LineClass cls, string? tag = null) { if (!a.ApproxEquals(b, 1e-9)) Items.Add(new SheetCurve { Curve = new LineSeg2d(a, b), Class = cls, Tag = tag }); }
    public void Rect(Vec2d min, Vec2d max, LineClass cls, string? tag = null)
    {
        Line(min, new Vec2d(max.X, min.Y), cls, tag); Line(new Vec2d(max.X, min.Y), max, cls, tag);
        Line(max, new Vec2d(min.X, max.Y), cls, tag); Line(new Vec2d(min.X, max.Y), min, cls, tag);
    }
    public void Fill(List<Vec2d> poly, LineClass cls, string? tag = null) => Items.Add(new SheetFill { Polygon = poly, Class = cls, Tag = tag });
    public void Text(Vec2d p, string text, double height, TextH h = TextH.Left, TextV v = TextV.Baseline, double rotation = 0, string? tag = null, LineClass cls = LineClass.Text)
    {
        if (!string.IsNullOrEmpty(text)) Items.Add(new SheetText { Position = p, Text = text, Height = height, H = h, V = v, Rotation = rotation, Tag = tag, Class = cls });
    }

    /// <summary>Filled arrowhead with its tip at <paramref name="tip"/> pointing along <paramref name="dir"/> (3 : 1 proportion).</summary>
    public void Arrow(Vec2d tip, Vec2d dir, double length, string? tag = null)
    {
        var d = dir.Normalized(); var n = d.Perp();
        var back = tip - d * length;
        Fill(new List<Vec2d> { tip, back + n * (length / 6), back - n * (length / 6) }, LineClass.Dimension, tag);
    }

    /// <summary>Approximate extent of everything with the given tag.</summary>
    public Box2d BoundsOf(Func<string?, bool> tag)
    {
        var b = Box2d.Empty;
        foreach (var it in Items.Where(i => tag(i.Tag))) b.Add(ItemBounds(it));
        return b;
    }

    public static Box2d ItemBounds(SheetItem it)
    {
        switch (it)
        {
            case SheetCurve c: return c.Curve.Bounds();
            case SheetFill f: { var b = Box2d.Empty; foreach (var p in f.Polygon) b.Add(p); return b; }
            case SheetHatch h: { var b = Box2d.Empty; foreach (var l in h.Loops) foreach (var p in l) b.Add(p); return b; }
            case SheetText t:
                {
                    var corners = DraftFont.Box(t);
                    var b = Box2d.Empty; foreach (var p in corners) b.Add(p); return b;
                }
        }
        return Box2d.Empty;
    }
}

/// <summary>
/// Text metrics of the drawing font (Helvetica, the PDF standard font, WinAnsi encoding), so layout is identical in every
/// output. Heights are capital heights. Drafting symbols that Helvetica lacks (counterbore ⌴, countersink ⌵, depth ↧ and
/// the GD&amp;T characteristics and circled modifiers of <see cref="GdtGlyphs"/>) are drawn as strokes by every renderer.
/// </summary>
public static class DraftFont
{
    /// <summary>Cap height of Helvetica as a fraction of the em size.</summary>
    public const double CapHeight = 0.718;
    public const double Descender = 0.207;
    public const char Counterbore = '⌴', Countersink = '⌵', Depth = '↧';

    // Helvetica advance widths (1/1000 em) for WinAnsi codes 32..255 (Adobe AFM).
    private static readonly short[] Widths =
    {
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, // 32-47
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556, // 48-63
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, // 64-79
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556, // 80-95
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, // 96-111
        556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584, 350, // 112-127
        556, 350, 222, 556, 333, 1000, 556, 556, 333, 1000, 667, 333, 1000, 350, 611, 350, // 128-143
        350, 222, 222, 333, 333, 350, 556, 1000, 333, 1000, 500, 333, 944, 350, 500, 667, // 144-159
        278, 333, 556, 556, 556, 556, 260, 556, 333, 737, 370, 556, 584, 333, 737, 333, // 160-175
        400, 584, 333, 333, 333, 556, 537, 278, 333, 333, 365, 556, 834, 834, 834, 611, // 176-191
        667, 667, 667, 667, 667, 667, 1000, 722, 667, 667, 667, 667, 278, 278, 278, 278, // 192-207
        722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667, 611, // 208-223
        556, 556, 556, 556, 556, 556, 889, 500, 556, 556, 556, 556, 278, 278, 278, 278, // 224-239
        556, 556, 556, 556, 556, 556, 556, 584, 611, 556, 556, 556, 556, 500, 556, 500, // 240-255
    };

    private static readonly Dictionary<char, byte> Cp1252 = new()
    {
        ['€'] = 128, ['‚'] = 130, ['ƒ'] = 131, ['„'] = 132, ['…'] = 133, ['†'] = 134, ['‡'] = 135, ['ˆ'] = 136, ['‰'] = 137,
        ['Š'] = 138, ['‹'] = 139, ['Œ'] = 140, ['Ž'] = 142, ['‘'] = 145, ['’'] = 146, ['“'] = 147, ['”'] = 148, ['•'] = 149,
        ['–'] = 150, ['—'] = 151, ['˜'] = 152, ['™'] = 153, ['š'] = 154, ['›'] = 155, ['œ'] = 156, ['ž'] = 158, ['Ÿ'] = 159,
        ['⌀'] = 216, ['∅'] = 216, ['−'] = 45, [' '] = 160,
    };

    /// <summary>WinAnsi code of a character ('?' when it has none).</summary>
    public static byte Encode(char ch)
    {
        // WinAnsi (Windows-1252) equals Unicode for 32-126 and 160-255; only 128-159 hold other characters, which the
        // table maps. The diameter signs ⌀ and ∅ print as Ø (216), the closest WinAnsi glyph.
        if (ch >= 32 && ch <= 126) return (byte)ch;
        if (ch >= 160 && ch <= 255) return (byte)ch;
        return Cp1252.TryGetValue(ch, out var b) ? b : (byte)'?';
    }

    public static bool IsSymbol(char ch) => ch is Counterbore or Countersink or Depth || GdtGlyphs.IsGlyph(ch);

    /// <summary>Advance width of a character in em units.</summary>
    public static double Advance(char ch) => ch switch
    {
        Counterbore => 1.15,
        Countersink => 1.15,
        Depth => 0.85,
        _ when GdtGlyphs.IsGlyph(ch) => GdtGlyphs.InlineAdvance(1) * CapHeight,
        _ => Widths[Encode(ch) - 32] / 1000.0,
    };

    public static double EmSize(double capHeight) => capHeight / CapHeight;

    public static double Width(string text, double capHeight)
    {
        double em = EmSize(capHeight), w = 0;
        foreach (var ch in text) w += Advance(ch) * em;
        return w;
    }

    /// <summary>Offset from the alignment point to the text's baseline-left corner (unrotated).</summary>
    public static Vec2d AnchorOffset(string text, double capHeight, TextH h, TextV v)
    {
        double w = Width(text, capHeight);
        double x = h switch { TextH.Center => -w / 2, TextH.Right => -w, _ => 0 };
        // Top and Middle refer to the cap height; Bottom is the descender line, so the baseline sits above the anchor.
        double y = v switch { TextV.Top => -capHeight, TextV.Middle => -capHeight / 2, TextV.Bottom => EmSize(capHeight) * Descender, _ => 0 };
        return new Vec2d(x, y);
    }

    /// <summary>Corners of the text box (cap height, plus descenders) in sheet coordinates.</summary>
    public static Vec2d[] Box(SheetText t)
    {
        var o = AnchorOffset(t.Text, t.Height, t.H, t.V);
        double w = Width(t.Text, t.Height), d = EmSize(t.Height) * Descender * 0.6;
        var local = new[] { new Vec2d(o.X, o.Y - d), new Vec2d(o.X + w, o.Y - d), new Vec2d(o.X + w, o.Y + t.Height), new Vec2d(o.X, o.Y + t.Height) };
        return local.Select(p => t.Position + p.Rotate(t.Rotation)).ToArray();
    }

    /// <summary>A run of plain text or a single symbol, with its x offset from the text's start (mm, unrotated).</summary>
    public readonly record struct Run(string Text, char Symbol, double X, double Width);

    /// <summary>
    /// Splits text into plain runs (drawn with the font) and single symbols (drawn as strokes), in order.
    /// </summary>
    public static List<Run> Runs(string text, double capHeight)
    {
        var runs = new List<Run>();
        double em = EmSize(capHeight), x = 0;
        var sb = new System.Text.StringBuilder();
        double runX = 0;
        void Flush() { if (sb.Length > 0) { var s = sb.ToString(); runs.Add(new Run(s, '\0', runX, Width(s, capHeight))); sb.Clear(); } }
        foreach (var ch in text)
        {
            if (IsSymbol(ch))
            {
                Flush();
                double w = Advance(ch) * em;
                runs.Add(new Run("", ch, x, w));
                x += w; runX = x;
                continue;
            }
            if (sb.Length == 0) runX = x;
            sb.Append(ch);
            x += Advance(ch) * em;
        }
        Flush();
        return runs;
    }

    /// <summary>Strokes of a drafting symbol in local coordinates (origin at its baseline-left, cap height h).</summary>
    public static List<List<Vec2d>> SymbolStrokes(char symbol, double h)
    {
        double em = EmSize(h);
        var r = new List<List<Vec2d>>();
        switch (symbol)
        {
            case Counterbore:
                {
                    // ⌴: an open-topped square bracket.
                    double w = 0.9 * em, x0 = 0.12 * em;
                    r.Add(new List<Vec2d> { new(x0, h * 0.8), new(x0, 0), new(x0 + w * 0.8, 0), new(x0 + w * 0.8, h * 0.8) });
                    break;
                }
            case Countersink:
                {
                    // ⌵: a 90° V.
                    double x0 = 0.12 * em, half = h * 0.8;
                    r.Add(new List<Vec2d> { new(x0, h * 0.8), new(x0 + half, 0), new(x0 + 2 * half, h * 0.8) });
                    break;
                }
            case Depth:
                {
                    // ↧: stem with a down arrowhead resting on a bar.
                    double cx = 0.42 * em, a = 0.22 * em;
                    r.Add(new List<Vec2d> { new(cx, h), new(cx, 0) });
                    r.Add(new List<Vec2d> { new(cx - a, h * 0.38), new(cx, 0), new(cx + a, h * 0.38) });
                    r.Add(new List<Vec2d> { new(cx - a * 1.4, 0), new(cx + a * 1.4, 0) });
                    break;
                }
            default:
                if (GdtGlyphs.IsGlyph(symbol))
                {
                    // GD&T characteristic or circled modifier, centred on the capitals.
                    double size = GdtGlyphs.InlineSize(h);
                    r.AddRange(GdtGlyphs.Strokes(GdtGlyphs.Shapes(symbol, size), new Vec2d(GdtGlyphs.InlineAdvance(h) / 2, h / 2)));
                }
                break;
        }
        return r;
    }

    /// <summary>Stroke width used for symbols of a text of cap height h.</summary>
    public static double SymbolWeight(double h) => Math.Max(0.13, h * 0.09);
}

/// <summary>Section hatching: parallel lines through the even-odd area of polygons.</summary>
public static class Hatching
{
    /// <summary>Hatch line segments for <paramref name="loops"/>, anchored at the sheet origin so adjacent regions line up.</summary>
    public static List<(Vec2d A, Vec2d B)> Lines(IReadOnlyList<List<Vec2d>> loops, double angleDeg, double spacing, Vec2d? clipCenter = null, double clipRadius = 0)
    {
        var result = new List<(Vec2d, Vec2d)>();
        if (!(spacing > 0)) return result;
        var box = Box2d.Empty;
        foreach (var l in loops) foreach (var p in l) box.Add(p);
        if (box.IsEmpty) return result;
        // Scan-line fill: hatch line k is the line at distance k·spacing from the origin along nrm. Each one is cut
        // where it crosses the loop edges; sorted, the crossings pair up as (enter, leave) under the even-odd rule.
        var dir = Vec2d.FromAngle(MathX.Rad(angleDeg)); var nrm = dir.Perp();
        double lo = double.MaxValue, hi = double.MinValue;
        foreach (var c in new[] { box.Min, box.Max, new Vec2d(box.Min.X, box.Max.Y), new Vec2d(box.Max.X, box.Min.Y) })
        { var d = Vec2d.Dot(c, nrm); lo = Math.Min(lo, d); hi = Math.Max(hi, d); }
        long k0 = (long)Math.Floor(lo / spacing), k1 = (long)Math.Ceiling(hi / spacing);
        if (k1 - k0 > 100000) return result;
        var ts = new List<double>();
        for (long k = k0; k <= k1; k++)
        {
            var origin = nrm * (k * spacing);
            ts.Clear();
            foreach (var poly in loops)
                for (int i = 0; i < poly.Count; i++)
                {
                    var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                    double da = Vec2d.Dot(a - origin, nrm), db = Vec2d.Dot(b - origin, nrm);
                    // Half-open test: a vertex exactly on the line counts on one side only, so it is not counted twice.
                    if ((da > 0) == (db > 0)) continue;
                    double t = da / (da - db);
                    ts.Add(Vec2d.Dot(a + (b - a) * t - origin, dir));
                }
            ts.Sort();
            for (int i = 0; i + 1 < ts.Count; i += 2)
            {
                if (ts[i + 1] - ts[i] < 1e-9) continue;
                var p = origin + dir * ts[i]; var q = origin + dir * ts[i + 1];
                if (clipCenter is { } cc)
                {
                    foreach (var piece in CurveUtil.ClipToCircle(new LineSeg2d(p, q), cc, clipRadius))
                        if (piece is LineSeg2d ls) result.Add((ls.A, ls.B));
                }
                else result.Add((p, q));
            }
        }
        return result;
    }
}
