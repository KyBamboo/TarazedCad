using System.Globalization;
using System.Numerics;

namespace TarazedCad.Platform.Graphics;

/// <summary>An axis-aligned rectangle in a y-down coordinate system (X, Y = top-left corner).</summary>
public readonly struct RectF : IEquatable<RectF>
{
    /// <summary>Left edge.</summary>
    public readonly float X;
    /// <summary>Top edge.</summary>
    public readonly float Y;
    /// <summary>Width (may be zero; negative sizes are treated as empty).</summary>
    public readonly float W;
    /// <summary>Height.</summary>
    public readonly float H;

    /// <summary>Creates a rectangle from position and size.</summary>
    public RectF(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; }

    /// <summary>The empty rectangle at the origin.</summary>
    public static readonly RectF Empty = new(0, 0, 0, 0);

    /// <summary>Creates a rectangle from edges.</summary>
    public static RectF FromLTRB(float left, float top, float right, float bottom) => new(left, top, right - left, bottom - top);

    /// <summary>Creates a rectangle of the given size centred on a point.</summary>
    public static RectF FromCenter(float cx, float cy, float w, float h) => new(cx - w * 0.5f, cy - h * 0.5f, w, h);

    /// <summary>Left edge.</summary>
    public float Left => X;
    /// <summary>Top edge.</summary>
    public float Top => Y;
    /// <summary>Right edge (X + W).</summary>
    public float Right => X + W;
    /// <summary>Bottom edge (Y + H).</summary>
    public float Bottom => Y + H;
    /// <summary>Horizontal centre.</summary>
    public float CenterX => X + W * 0.5f;
    /// <summary>Vertical centre.</summary>
    public float CenterY => Y + H * 0.5f;
    /// <summary>Centre point.</summary>
    public Vector2 Center => new(CenterX, CenterY);
    /// <summary>Top-left corner.</summary>
    public Vector2 Position => new(X, Y);
    /// <summary>Size.</summary>
    public Vector2 Size => new(W, H);
    /// <summary>True when the rectangle has no area.</summary>
    public bool IsEmpty => !(W > 0 && H > 0);

    /// <summary>True when the point lies inside (left/top inclusive, right/bottom exclusive).</summary>
    public bool Contains(float px, float py) => px >= X && py >= Y && px < X + W && py < Y + H;
    /// <summary>True when the point lies inside.</summary>
    public bool Contains(Vector2 p) => Contains(p.X, p.Y);
    /// <summary>True when the point lies inside.</summary>
    public bool Contains(Mathematics.Vec2d p) => Contains((float)p.X, (float)p.Y);
    /// <summary>True when <paramref name="r"/> lies entirely inside this rectangle.</summary>
    public bool Contains(RectF r) => r.X >= X && r.Y >= Y && r.Right <= Right && r.Bottom <= Bottom;
    /// <summary>True when the rectangles overlap with positive area.</summary>
    public bool Overlaps(RectF r) => r.X < Right && r.Right > X && r.Y < Bottom && r.Bottom > Y;

    /// <summary>Shrinks every side by <paramref name="d"/> (negative grows). Never produces negative sizes.</summary>
    public RectF Inset(float d) => Inset(d, d, d, d);
    /// <summary>Shrinks horizontally by <paramref name="dx"/> and vertically by <paramref name="dy"/> on each side.</summary>
    public RectF Inset(float dx, float dy) => Inset(dx, dy, dx, dy);
    /// <summary>Shrinks each side independently.</summary>
    public RectF Inset(float left, float top, float right, float bottom) =>
        new(X + left, Y + top, MathF.Max(0, W - left - right), MathF.Max(0, H - top - bottom));
    /// <summary>Grows every side by <paramref name="d"/>.</summary>
    public RectF Expand(float d) => new(X - d, Y - d, W + 2 * d, H + 2 * d);

    /// <summary>Intersection (empty, with zero size, when disjoint).</summary>
    public RectF Intersect(RectF r)
    {
        float l = MathF.Max(X, r.X), t = MathF.Max(Y, r.Y);
        float rr = MathF.Min(Right, r.Right), b = MathF.Min(Bottom, r.Bottom);
        return rr > l && b > t ? FromLTRB(l, t, rr, b) : new RectF(l, t, 0, 0);
    }

    /// <summary>Smallest rectangle containing both (an empty operand is ignored).</summary>
    public RectF Union(RectF r)
    {
        if (IsEmpty) return r;
        if (r.IsEmpty) return this;
        return FromLTRB(MathF.Min(X, r.X), MathF.Min(Y, r.Y), MathF.Max(Right, r.Right), MathF.Max(Bottom, r.Bottom));
    }

    /// <summary>Moved by (dx, dy).</summary>
    public RectF Offset(float dx, float dy) => new(X + dx, Y + dy, W, H);
    /// <summary>Same position, new size.</summary>
    public RectF WithSize(float w, float h) => new(X, Y, w, h);
    /// <summary>Same size, new position.</summary>
    public RectF WithPosition(float x, float y) => new(x, y, W, H);
    /// <summary>Scaled about the origin (e.g. logical to physical pixels).</summary>
    public RectF Scale(float s) => new(X * s, Y * s, W * s, H * s);
    /// <summary>Edges rounded to the nearest integer (pixel snapping).</summary>
    public RectF Round() => FromLTRB(MathF.Round(Left), MathF.Round(Top), MathF.Round(Right), MathF.Round(Bottom));

    /// <summary>Left part of width <paramref name="w"/>.</summary>
    public RectF TakeLeft(float w) => new(X, Y, MathF.Min(w, W), H);
    /// <summary>Right part of width <paramref name="w"/>.</summary>
    public RectF TakeRight(float w) { w = MathF.Min(w, W); return new(Right - w, Y, w, H); }
    /// <summary>Top part of height <paramref name="h"/>.</summary>
    public RectF TakeTop(float h) => new(X, Y, W, MathF.Min(h, H));
    /// <summary>Bottom part of height <paramref name="h"/>.</summary>
    public RectF TakeBottom(float h) { h = MathF.Min(h, H); return new(X, Bottom - h, W, h); }

    /// <summary>A UV rectangle covering a whole texture with v flipped (for GL-rendered textures, whose row 0 is the bottom).</summary>
    public static readonly RectF FlippedUv = new(0, 1, 1, -1);
    /// <summary>A UV rectangle covering a whole texture.</summary>
    public static readonly RectF UnitUv = new(0, 0, 1, 1);

    /// <inheritdoc/>
    public bool Equals(RectF o) => X == o.X && Y == o.Y && W == o.W && H == o.H;
    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is RectF r && Equals(r);
    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(X, Y, W, H);
    /// <summary>Equality.</summary>
    public static bool operator ==(RectF a, RectF b) => a.Equals(b);
    /// <summary>Inequality.</summary>
    public static bool operator !=(RectF a, RectF b) => !a.Equals(b);
    /// <inheritdoc/>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"[{X:G5}, {Y:G5}, {W:G5} x {H:G5}]");
}
