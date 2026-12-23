using System.Globalization;
using System.Runtime.CompilerServices;

namespace TarazedCad.UI.Toolkit;

/// <summary>Axis-aligned rectangle in logical pixels (origin top-left).</summary>
/// <remarks>
/// y grows downwards. Width and height are clamped to zero, so insetting or cutting too much gives an empty rectangle
/// rather than a negative one. Logical pixels are scaled to device pixels by the painter (<see cref="IPainter.Scale"/>).
/// The helpers come in two families: Take* keeps a strip of the rectangle, Cut* removes one and keeps the rest.
/// </remarks>
public readonly struct Rect : IEquatable<Rect>
{
    public readonly float X, Y, W, H;
    public Rect(float x, float y, float w, float h) { X = x; Y = y; W = Math.Max(0, w); H = Math.Max(0, h); }
    public static Rect FromLTRB(float l, float t, float r, float b) => new(l, t, r - l, b - t);
    public static readonly Rect Empty = new(0, 0, 0, 0);
    public float Right => X + W;
    public float Bottom => Y + H;
    public float CenterX => X + W * 0.5f;
    public float CenterY => Y + H * 0.5f;
    public bool IsEmpty => W <= 0 || H <= 0;
    // Half-open: the left and top edges are inside, the right and bottom edges are not, so two rectangles that share
    // an edge never both contain the mouse.
    public bool Contains(float px, float py) => px >= X && py >= Y && px < X + W && py < Y + H;
    public bool Contains(Vec2f p) => Contains(p.X, p.Y);
    public Rect Inset(float d) => new(X + d, Y + d, W - 2 * d, H - 2 * d);
    public Rect Inset(float dx, float dy) => new(X + dx, Y + dy, W - 2 * dx, H - 2 * dy);
    public Rect Offset(float dx, float dy) => new(X + dx, Y + dy, W, H);
    public Rect WithHeight(float h) => new(X, Y, W, h);
    public Rect WithWidth(float w) => new(X, Y, w, H);
    /// <summary>True when the two have some area in common (touching edges do not count).</summary>
    public bool Overlaps(Rect o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;

    /// <summary>
    /// This box (a dialog, a card) moved off <paramref name="keep"/>, the view cube's corner, by the smaller of two
    /// moves: to its left, where the box then still fits inside <paramref name="within"/>, or down below it. The box as
    /// it is when it does not overlap, or when there is nothing to keep clear.
    /// </summary>
    public Rect KeptOff(Rect keep, Rect within, float gap = 8)
    {
        if (keep.IsEmpty || !Overlaps(keep)) return this;
        float leftX = keep.X - gap - W, downY = keep.Bottom + gap;
        bool leftFits = leftX >= within.X + 4;
        return leftFits && X - leftX <= downY - Y ? new Rect(leftX, Y, W, H) : new Rect(X, downY, W, H);
    }

    public Rect Intersect(Rect o)
    {
        var l = Math.Max(X, o.X); var t = Math.Max(Y, o.Y); var r = Math.Min(Right, o.Right); var b = Math.Min(Bottom, o.Bottom);
        return r <= l || b <= t ? new Rect(l, t, 0, 0) : FromLTRB(l, t, r, b);
    }
    public (Rect Left, Rect Right) SplitX(float leftWidth) => (new(X, Y, leftWidth, H), new(X + leftWidth, Y, W - leftWidth, H));
    public (Rect Top, Rect Bottom) SplitY(float topHeight) => (new(X, Y, W, topHeight), new(X, Y + topHeight, W, H - topHeight));
    public Rect TakeLeft(float w) => new(X, Y, Math.Min(w, W), H);
    public Rect TakeRight(float w) => new(Right - Math.Min(w, W), Y, Math.Min(w, W), H);
    public Rect TakeTop(float h) => new(X, Y, W, Math.Min(h, H));
    public Rect TakeBottom(float h) => new(X, Bottom - Math.Min(h, H), W, Math.Min(h, H));
    public Rect CutLeft(float w) => new(X + w, Y, W - w, H);
    public Rect CutRight(float w) => new(X, Y, W - w, H);
    public Rect CutTop(float h) => new(X, Y + h, W, H - h);
    public Rect CutBottom(float h) => new(X, Y, W, H - h);
    public bool Equals(Rect o) => X == o.X && Y == o.Y && W == o.W && H == o.H;
    public override bool Equals(object? obj) => obj is Rect r && Equals(r);
    public override int GetHashCode() => HashCode.Combine(X, Y, W, H);
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"[{X:F0},{Y:F0} {W:F0}x{H:F0}]");
}

public readonly struct Vec2f
{
    public readonly float X, Y;
    public Vec2f(float x, float y) { X = x; Y = y; }
    public static Vec2f operator +(Vec2f a, Vec2f b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2f operator -(Vec2f a, Vec2f b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2f operator *(Vec2f a, float s) => new(a.X * s, a.Y * s);
    public float Length => MathF.Sqrt(X * X + Y * Y);
    public override string ToString() => $"({X:F1}, {Y:F1})";
}

/// <summary>sRGB 8-bit colour as used by the UI theme.</summary>
public readonly struct Col : IEquatable<Col>
{
    public readonly byte R, G, B, A;
    public Col(byte r, byte g, byte b, byte a = 255) { R = r; G = g; B = b; A = a; }
    public static Col Hex(string hex)
    {
        hex = hex.TrimStart('#');
        byte P(int i) => byte.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new Col(P(0), P(2), P(4), hex.Length >= 8 ? P(6) : (byte)255);
    }
    public static Col Rgb(int r, int g, int b, int a = 255) => new((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255), (byte)Math.Clamp(a, 0, 255));
    public Col WithAlpha(byte a) => new(R, G, B, a);
    /// <summary>Same colour with alpha given as 0..1.</summary>
    public Col WithAlpha(float a) => new(R, G, B, (byte)Math.Clamp(a * 255, 0, 255));
    // Mul/Darken scale towards black and Lighten mixes towards white by the fraction f. All of this arithmetic, and
    // Lerp below, works directly on the 8-bit sRGB values (not in linear light): fine for UI shading.
    public Col Mul(float f) => Rgb((int)(R * f), (int)(G * f), (int)(B * f), A);
    public Col Lighten(float f) => Rgb((int)(R + (255 - R) * f), (int)(G + (255 - G) * f), (int)(B + (255 - B) * f), A);
    public Col Darken(float f) => Mul(1 - f);
    public static Col Lerp(Col a, Col b, float t)
    {
        t = Math.Clamp(t, 0, 1);
        return Rgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t), (int)(a.A + (b.A - a.A) * t));
    }
    public static readonly Col White = new(255, 255, 255);
    public static readonly Col Black = new(0, 0, 0);
    public static readonly Col Transparent = new(0, 0, 0, 0);
    public bool IsTransparent => A == 0;
    public bool Equals(Col o) => R == o.R && G == o.G && B == o.B && A == o.A;
    public override bool Equals(object? obj) => obj is Col c && Equals(c);
    public override int GetHashCode() => HashCode.Combine(R, G, B, A);
}

/// <summary>The UI's four text sizes (11, 13, 16 and 20 logical px by default in the OpenGL painter).</summary>
public enum FontSize { Small, Normal, Large, Title }

/// <summary>Which corners of a rounded rectangle are rounded; the combined values name the corners of one side.</summary>
[Flags]
public enum Corners { None = 0, TopLeft = 1, TopRight = 2, BottomRight = 4, BottomLeft = 8, Top = 3, Bottom = 12, Left = 9, Right = 6, All = 15 }

public enum HAlign { Left, Center, Right }

/// <summary>
/// 2D drawing backend used by the whole UI (Blender's GPU immediate mode). Implemented over the
/// platform's batched OpenGL renderer; coordinates are logical pixels.
/// </summary>
public interface IPainter
{
    float Scale { get; }
    void FillRect(Rect r, Col c);
    void FillRoundRect(Rect r, float radius, Col c, Corners corners = Corners.All);
    void StrokeRoundRect(Rect r, float radius, float thickness, Col c, Corners corners = Corners.All);
    void GradientRect(Rect r, Col top, Col bottom);
    void Shadow(Rect r, float radius, float blur, Col c);
    void Line(Vec2f a, Vec2f b, float thickness, Col c);
    void Polyline(ReadOnlySpan<Vec2f> points, float thickness, Col c, bool closed = false);
    void FillCircle(Vec2f center, float radius, Col c);
    void StrokeCircle(Vec2f center, float radius, float thickness, Col c);
    void Arc(Vec2f center, float radius, float a0, float a1, float thickness, Col c);
    void FillTriangle(Vec2f a, Vec2f b, Vec2f c, Col col);
    /// <summary>Fills a simple polygon (convex or not; either winding).</summary>
    void FillPolygon(ReadOnlySpan<Vec2f> points, Col c);
    /// <summary>Draws text with its top-left at (x, y).</summary>
    void Text(string text, float x, float y, Col c, FontSize size = FontSize.Normal, bool mono = false);
    Vec2f MeasureText(string text, FontSize size = FontSize.Normal, bool mono = false);
    /// <summary>
    /// Draws text through a mapping from its own layout space (logical pixels, top-left origin, the size MeasureText
    /// gives) to the screen: text lying on a plane in perspective (ViewCube face labels).
    /// </summary>
    void TextWarped(string text, FontSize size, Func<Vec2f, Vec2f> map, Col c);
    float LineHeight(FontSize size = FontSize.Normal, bool mono = false);
    /// <summary>Draws a texture; (u0, v0) maps to the rectangle's top-left and (u1, v1) to its bottom-right.</summary>
    void Image(int texture, Rect r, float u0, float v0, float u1, float v1, Col tint);
    /// <summary>Creates (texture = 0) or updates an RGBA8 texture from top-down pixels; returns its id.</summary>
    int UpdateTexture(int texture, byte[] rgba, int width, int height);
    void DeleteTexture(int texture);
    void PushClip(Rect r);
    void PopClip();
    Rect CurrentClip { get; }
}

public static class PainterExtensions
{
    /// <summary>Text aligned inside a rectangle, vertically centred, truncated with an ellipsis.</summary>
    public static void TextIn(this IPainter p, string text, Rect r, Col c, HAlign align = HAlign.Left, FontSize size = FontSize.Normal, bool mono = false, float padding = 0)
    {
        if (string.IsNullOrEmpty(text) || r.W <= 2) return;
        var avail = r.W - 2 * padding;
        var t = Fit(p, text, avail, size, mono);
        var m = p.MeasureText(t, size, mono);
        var lh = p.LineHeight(size, mono);
        float x = align switch
        {
            HAlign.Center => r.X + (r.W - m.X) * 0.5f,
            HAlign.Right => r.Right - padding - m.X,
            _ => r.X + padding,
        };
        // Whole logical pixels, so the glyphs are not blurred by landing between pixels.
        p.Text(t, MathF.Round(x), MathF.Round(r.Y + (r.H - lh) * 0.5f), c, size, mono);
    }

    /// <summary>Truncates text with "…" to fit a width.</summary>
    public static string Fit(this IPainter p, string text, float width, FontSize size = FontSize.Normal, bool mono = false)
    {
        if (p.MeasureText(text, size, mono).X <= width) return text;
        // Binary search for the longest prefix that still fits with the ellipsis (text width grows with length).
        const string ell = "…";
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (p.MeasureText(text[..mid] + ell, size, mono).X <= width) lo = mid; else hi = mid - 1;
        }
        return lo <= 0 ? "" : text[..lo] + ell;
    }

    public static void StrokeRect(this IPainter p, Rect r, float t, Col c)
    {
        p.FillRect(new Rect(r.X, r.Y, r.W, t), c);
        p.FillRect(new Rect(r.X, r.Bottom - t, r.W, t), c);
        p.FillRect(new Rect(r.X, r.Y + t, t, r.H - 2 * t), c);
        p.FillRect(new Rect(r.Right - t, r.Y + t, t, r.H - 2 * t), c);
    }

    /// <summary>Word-wrapped text; returns the height used.</summary>
    /// <remarks>
    /// Greedy wrap: words are added to a line until the next one would pass the width; '\n' starts a new paragraph.
    /// Only the width of <paramref name="r"/> limits it. With <paramref name="draw"/> = false it only measures, which
    /// callers use to size a box before drawing into it.
    /// </remarks>
    public static float TextWrapped(this IPainter p, string text, Rect r, Col c, FontSize size = FontSize.Normal, bool draw = true)
    {
        var lh = p.LineHeight(size);
        float y = r.Y;
        foreach (var para in text.Split('\n'))
        {
            var words = para.Split(' ');
            var line = "";
            foreach (var w in words)
            {
                var test = line.Length == 0 ? w : line + " " + w;
                if (p.MeasureText(test, size).X > r.W && line.Length > 0)
                {
                    if (draw) p.Text(line, r.X, y, c, size);
                    y += lh; line = w;
                }
                else line = test;
            }
            if (draw) p.Text(line, r.X, y, c, size);
            y += lh;
        }
        return y - r.Y;
    }
}
