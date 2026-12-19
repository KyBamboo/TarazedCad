using TarazedCad.Mathematics;

namespace TarazedCad.Drafting;

/// <summary>The geometric characteristics of ASME Y14.5-2018 §3.3 (concentricity and symmetry were removed in 2018 but are kept for older drawings).</summary>
public enum GdtCharacteristic
{
    Straightness, Flatness, Circularity, Cylindricity, ProfileOfALine, ProfileOfASurface,
    Angularity, Perpendicularity, Parallelism, Position, Concentricity, Symmetry, CircularRunout, TotalRunout,
}

/// <summary>Material condition modifier of a tolerance or datum reference (RFS, the 2018 default, needs no symbol).</summary>
public enum MaterialCondition { None, MMC, LMC }

/// <summary>A primitive of a vector glyph (local coordinates).</summary>
public abstract record GlyphShape;
public sealed record GlyphPolyline(List<Vec2d> Points, bool Closed = false) : GlyphShape;
public sealed record GlyphCircle(Vec2d Center, double Radius) : GlyphShape;
public sealed record GlyphArc(Vec2d Center, double Radius, double Start, double Sweep) : GlyphShape;
public sealed record GlyphFill(List<Vec2d> Polygon) : GlyphShape;

/// <summary>
/// Vector geometry of the GD&amp;T symbols (geometric characteristics, circled modifiers, the diameter sign), so frames
/// and notes print identically in the editor, PDF and DXF whatever fonts the reader has. Proportions follow the symbol
/// figures of ASME Y14.5-2018 (§3.3, Fig. 3-1/3-2) relative to the glyph size. The Unicode characters (⌖ ⏥ ⟂ Ⓜ …)
/// may be typed in any drawing text; they are drawn as these strokes.
/// </summary>
public static class GdtGlyphs
{
    public const char Straightness = '⏤', Flatness = '⏥', Circularity = '○', Cylindricity = '⌭', ProfileOfALine = '⌒', ProfileOfASurface = '⌓',
        Angularity = '∠', Perpendicularity = '⟂', Parallelism = '∥', Position = '⌖', Concentricity = '◎', Symmetry = '⌯',
        CircularRunout = '↗', TotalRunout = '⌰';
    public const char Mmc = 'Ⓜ', Lmc = 'Ⓛ', Projected = 'Ⓟ', FreeState = 'Ⓕ', TangentPlane = 'Ⓣ', Unequal = 'Ⓤ', Rfs = 'Ⓢ';

    // Same order as GdtCharacteristic, so the enum value indexes its character.
    private const string Characteristics = "⏤⏥○⌭⌒⌓∠⟂∥⌖◎⌯↗⌰";
    private const string Circled = "ⓂⓁⓅⒻⓉⓊⓈ";

    public static char Char(GdtCharacteristic c) => Characteristics[(int)c];
    public static char Char(MaterialCondition m) => m == MaterialCondition.MMC ? Mmc : m == MaterialCondition.LMC ? Lmc : '\0';

    public static bool IsGlyph(char ch) => Characteristics.IndexOf(ch) >= 0 || Circled.IndexOf(ch) >= 0;
    public static bool IsCircled(char ch) => Circled.IndexOf(ch) >= 0;

    /// <summary>Datum reference frames make sense for these (orientation, location, runout and profile).</summary>
    public static bool TakesDatums(GdtCharacteristic c) => c is not (GdtCharacteristic.Straightness or GdtCharacteristic.Flatness or GdtCharacteristic.Circularity or GdtCharacteristic.Cylindricity);

    /// <summary>Display name ("Position", "Profile of a Surface").</summary>
    public static string Name(GdtCharacteristic c) => c switch
    {
        GdtCharacteristic.ProfileOfALine => "Profile of a Line",
        GdtCharacteristic.ProfileOfASurface => "Profile of a Surface",
        GdtCharacteristic.CircularRunout => "Circular Runout",
        GdtCharacteristic.TotalRunout => "Total Runout",
        _ => c.ToString(),
    };

    /// <summary>
    /// Shapes of a symbol centred at the origin, sized to fit a <paramref name="size"/> square (feature control frames use
    /// 1.5 × the letter height, inline text about the cap height).
    /// </summary>
    public static List<GlyphShape> Shapes(char ch, double size)
    {
        var r = new List<GlyphShape>();
        double s = size;
        // Coordinates below are fractions of the glyph size, with (0, 0) at the centre, so ±0.5 reaches the box edge.
        Vec2d P(double x, double y) => new(x * s, y * s);
        void L(params double[] xy) { var pts = new List<Vec2d>(); for (int i = 0; i + 1 < xy.Length; i += 2) pts.Add(P(xy[i], xy[i + 1])); r.Add(new GlyphPolyline(pts)); }
        void Arrow(Vec2d tail, Vec2d tip)
        {
            var d = (tip - tail).Normalized(); var n = d.Perp();
            double len = 0.3 * s, half = 0.1 * s;
            var back = tip - d * len;
            r.Add(new GlyphPolyline(new() { tail, back }));
            r.Add(new GlyphFill(new() { tip, back + n * half, back - n * half }));
        }
        switch (ch)
        {
            case Straightness: L(-0.5, 0, 0.5, 0); break;
            case Flatness:
                // Parallelogram, sides at 60°.
                r.Add(new GlyphPolyline(new() { P(-0.5, -0.25), P(0.21, -0.25), P(0.5, 0.25), P(-0.21, 0.25) }, true));
                break;
            case Circularity: r.Add(new GlyphCircle(Vec2d.Zero, 0.42 * s)); break;
            case Cylindricity:
                {
                    r.Add(new GlyphCircle(Vec2d.Zero, 0.3 * s));
                    var d = Vec2d.FromAngle(MathX.Rad(60)); var n = d.Perp();
                    foreach (var side in new[] { -1.0, 1.0 })
                    {
                        var c = n * (side * 0.3 * s);
                        r.Add(new GlyphPolyline(new() { c - d * (0.4 * s), c + d * (0.4 * s) }));
                    }
                    break;
                }
            case ProfileOfALine: r.Add(new GlyphArc(P(0, -0.2), 0.45 * s, 0, Math.PI)); break;
            case ProfileOfASurface:
                r.Add(new GlyphArc(P(0, -0.2), 0.45 * s, 0, Math.PI));
                L(-0.45, -0.2, 0.45, -0.2);
                break;
            case Angularity:
                {
                    var v = P(-0.45, -0.3);
                    r.Add(new GlyphPolyline(new() { v + Vec2d.FromAngle(MathX.Rad(30), 1.0 * s), v, P(0.5, -0.3) }));
                    break;
                }
            case Perpendicularity: L(-0.45, -0.35, 0.45, -0.35); L(0, -0.35, 0, 0.45); break;
            case Parallelism:
                {
                    var d = Vec2d.FromAngle(MathX.Rad(60)) * (0.45 * s);
                    foreach (var x in new[] { -0.15, 0.15 }) r.Add(new GlyphPolyline(new() { P(x, 0) - d, P(x, 0) + d }));
                    break;
                }
            case Position:
                r.Add(new GlyphCircle(Vec2d.Zero, 0.3 * s));
                L(-0.5, 0, 0.5, 0); L(0, -0.5, 0, 0.5);
                break;
            case Concentricity: r.Add(new GlyphCircle(Vec2d.Zero, 0.42 * s)); r.Add(new GlyphCircle(Vec2d.Zero, 0.21 * s)); break;
            case Symmetry: L(-0.3, 0.25, 0.3, 0.25); L(-0.5, 0, 0.5, 0); L(-0.3, -0.25, 0.3, -0.25); break;
            case CircularRunout: Arrow(P(-0.32, -0.38), P(0.32, 0.38)); break;
            case TotalRunout:
                L(-0.55, -0.4, 0.05, -0.4);
                Arrow(P(-0.5, -0.4), P(0.0, 0.42));
                Arrow(P(0.0, -0.4), P(0.5, 0.42));
                break;
            default:
                if (IsCircled(ch))
                {
                    r.Add(new GlyphCircle(Vec2d.Zero, 0.5 * s));
                    r.AddRange(Letter(ch, 0.56 * s));
                }
                break;
        }
        return r;
    }

    /// <summary>The diameter sign Ø as strokes: a circle crossed by a slash, centred at the origin, cap height h.</summary>
    public static List<GlyphShape> Diameter(double h) => new()
    {
        new GlyphCircle(Vec2d.Zero, 0.36 * h),
        new GlyphPolyline(new() { new Vec2d(-0.34 * h, -0.56 * h), new Vec2d(0.34 * h, 0.56 * h) }),
    };

    /// <summary>Strokes of a circled modifier's letter, centred at the origin, letter height h.</summary>
    private static List<GlyphShape> Letter(char ch, double h)
    {
        var r = new List<GlyphShape>();
        double w = h * 0.78;
        // Letters are drawn in a unit box (0..1 across, 0..1 up) that is centred and scaled to w × h.
        void L(params double[] xy)
        {
            var pts = new List<Vec2d>();
            for (int i = 0; i + 1 < xy.Length; i += 2) pts.Add(new Vec2d((xy[i] - 0.5) * w, (xy[i + 1] - 0.5) * h));
            r.Add(new GlyphPolyline(pts));
        }
        void Bowl(double cx, double cy, double rx, double ry, double a0, double a1)
        {
            var pts = new List<Vec2d>();
            for (int i = 0; i <= 12; i++)
            {
                double a = a0 + (a1 - a0) * i / 12;
                pts.Add(new Vec2d((cx + rx * Math.Cos(a) - 0.5) * w, (cy + ry * Math.Sin(a) - 0.5) * h));
            }
            r.Add(new GlyphPolyline(pts));
        }
        switch (ch)
        {
            case Mmc: L(0, 0, 0, 1, 0.5, 0.35, 1, 1, 1, 0); break;
            case Lmc: L(0.1, 1, 0.1, 0, 0.9, 0); break;
            case Projected: L(0.1, 0, 0.1, 1, 0.55, 1); Bowl(0.55, 0.75, 0.35, 0.25, Math.PI / 2, -Math.PI / 2); L(0.55, 0.5, 0.1, 0.5); break;
            case FreeState: L(0.85, 1, 0.1, 1, 0.1, 0); L(0.1, 0.52, 0.7, 0.52); break;
            case TangentPlane: L(0, 1, 1, 1); L(0.5, 1, 0.5, 0); break;
            case Unequal: L(0.1, 1, 0.1, 0.38); Bowl(0.5, 0.38, 0.4, 0.38, Math.PI, 2 * Math.PI); L(0.9, 0.38, 0.9, 1); break;
            case Rfs:
                Bowl(0.5, 0.74, 0.38, 0.26, MathX.Rad(10), MathX.Rad(270));
                Bowl(0.5, 0.26, 0.38, 0.26, MathX.Rad(90), MathX.Rad(-180));
                break;
        }
        return r;
    }

    /// <summary>Size of a GD&amp;T glyph used inline in text of cap height h (a little taller than the capitals).</summary>
    public static double InlineSize(double h) => 1.15 * h;

    /// <summary>Advance width of an inline GD&amp;T glyph in text of cap height h (mm).</summary>
    public static double InlineAdvance(double h) => InlineSize(h) + 0.3 * h;

    /// <summary>Polylines of shapes (circles and arcs sampled), offset by <paramref name="origin"/>; fills become closed outlines.</summary>
    public static List<List<Vec2d>> Strokes(IEnumerable<GlyphShape> shapes, Vec2d origin)
    {
        var r = new List<List<Vec2d>>();
        // Circles become 32-segment and arcs 16-segment polylines: smooth enough at symbol sizes of a few mm.
        foreach (var sh in shapes)
            switch (sh)
            {
                case GlyphPolyline p:
                    {
                        var l = p.Points.Select(q => q + origin).ToList();
                        if (p.Closed) l.Add(l[0]);
                        r.Add(l);
                        break;
                    }
                case GlyphFill f: { var l = f.Polygon.Select(q => q + origin).ToList(); l.Add(l[0]); r.Add(l); break; }
                case GlyphCircle c: r.Add(Enumerable.Range(0, 33).Select(i => origin + c.Center + Vec2d.FromAngle(MathX.TwoPi * i / 32, c.Radius)).ToList()); break;
                case GlyphArc a: r.Add(Enumerable.Range(0, 17).Select(i => origin + a.Center + Vec2d.FromAngle(a.Start + a.Sweep * i / 16, a.Radius)).ToList()); break;
            }
        return r;
    }
}
