using System.Globalization;
using TarazedCad.Imaging;

namespace TarazedCad.Platform.Graphics;

/// <summary>
/// An 8-bit-per-channel sRGB colour with straight (non-premultiplied) alpha, as used by UI themes and hex codes.
/// Memory layout is R, G, B, A (matches a GL_UNSIGNED_BYTE x4 vertex attribute).
/// </summary>
public readonly struct Color32 : IEquatable<Color32>
{
    /// <summary>Red (sRGB).</summary>
    public readonly byte R;
    /// <summary>Green (sRGB).</summary>
    public readonly byte G;
    /// <summary>Blue (sRGB).</summary>
    public readonly byte B;
    /// <summary>Alpha (0 = transparent).</summary>
    public readonly byte A;

    /// <summary>Creates a colour from components.</summary>
    public Color32(byte r, byte g, byte b, byte a = 255) { R = r; G = g; B = b; A = a; }

    /// <summary>Creates a colour from int components (clamped to 0..255).</summary>
    public Color32(int r, int g, int b, int a = 255)
    {
        R = (byte)Math.Clamp(r, 0, 255); G = (byte)Math.Clamp(g, 0, 255); B = (byte)Math.Clamp(b, 0, 255); A = (byte)Math.Clamp(a, 0, 255);
    }

    /// <summary>Opaque black.</summary>
    public static readonly Color32 Black = new(0, 0, 0);
    /// <summary>Opaque white.</summary>
    public static readonly Color32 White = new(255, 255, 255);
    /// <summary>Fully transparent black.</summary>
    public static readonly Color32 Transparent = new(0, 0, 0, 0);

    /// <summary>Creates a colour from float components in 0..1 (sRGB).</summary>
    public static Color32 FromFloats(float r, float g, float b, float a = 1f) =>
        new(ToByte(r), ToByte(g), ToByte(b), ToByte(a));

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    /// <summary>Parses "#RGB", "#RGBA", "#RRGGBB" or "#RRGGBBAA" (the '#' is optional).</summary>
    /// <exception cref="FormatException">On malformed input.</exception>
    public static Color32 FromHex(string hex)
    {
        if (!TryParseHex(hex, out var c)) throw new FormatException($"Invalid colour '{hex}'. Expected #RGB, #RGBA, #RRGGBB or #RRGGBBAA.");
        return c;
    }

    /// <summary>Parses a hex colour without throwing.</summary>
    public static bool TryParseHex(string? hex, out Color32 color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        switch (s.Length)
        {
            case 3:
                color = new Color32((byte)(((v >> 8) & 0xF) * 17), (byte)(((v >> 4) & 0xF) * 17), (byte)((v & 0xF) * 17));
                return true;
            case 4:
                color = new Color32((byte)(((v >> 12) & 0xF) * 17), (byte)(((v >> 8) & 0xF) * 17), (byte)(((v >> 4) & 0xF) * 17), (byte)((v & 0xF) * 17));
                return true;
            case 6:
                color = new Color32((byte)(v >> 16), (byte)(v >> 8), (byte)v);
                return true;
            case 8:
                color = new Color32((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
                return true;
            default:
                return false;
        }
    }

    /// <summary>"#RRGGBB" or "#RRGGBBAA" when not opaque.</summary>
    public string ToHex() => A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"#{R:X2}{G:X2}{B:X2}{A:X2}";

    /// <summary>Same colour with a new alpha.</summary>
    public Color32 WithAlpha(byte a) => new(R, G, B, a);

    /// <summary>Same colour with alpha set from a 0..1 float.</summary>
    public Color32 WithAlpha(float a) => new(R, G, B, ToByte(a));

    /// <summary>Same colour with alpha multiplied by <paramref name="factor"/> (0..1).</summary>
    public Color32 MultiplyAlpha(float factor) => factor >= 1f ? this : new Color32(R, G, B, ToByte(A / 255f * Math.Max(0f, factor)));

    /// <summary>Linear interpolation of all channels in sRGB space (what UI gradients and hover fades expect).</summary>
    public static Color32 Lerp(Color32 a, Color32 b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new Color32(
            (byte)MathF.Round(a.R + (b.R - a.R) * t), (byte)MathF.Round(a.G + (b.G - a.G) * t),
            (byte)MathF.Round(a.B + (b.B - a.B) * t), (byte)MathF.Round(a.A + (b.A - a.A) * t));
    }

    /// <summary>Lightens (amount &gt; 0) or darkens (amount &lt; 0) by moving towards white/black; amount in -1..1.</summary>
    public Color32 Shade(float amount) => amount >= 0 ? Lerp(this, White.WithAlpha(A), amount) : Lerp(this, Black.WithAlpha(A), -amount);

    /// <summary>Converts to a linear-space Foundation colour.</summary>
    public ColorRgba ToLinear() => ColorRgba.FromSrgb8(R, G, B, A);

    /// <summary>Converts from a linear-space Foundation colour.</summary>
    public static Color32 FromLinear(ColorRgba c)
    {
        var (r, g, b, a) = c.ToSrgb8();
        return new Color32(r, g, b, a);
    }

    /// <summary>Packed as R | G&lt;&lt;8 | B&lt;&lt;16 | A&lt;&lt;24 (little-endian RGBA bytes in memory).</summary>
    public uint Packed => (uint)(R | (G << 8) | (B << 16) | (A << 24));

    /// <summary>Relative luminance (0..1) in sRGB-ish terms, for choosing contrasting text colours.</summary>
    public float Luminance => (0.2126f * R + 0.7152f * G + 0.0722f * B) / 255f;

    /// <inheritdoc/>
    public bool Equals(Color32 o) => R == o.R && G == o.G && B == o.B && A == o.A;
    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Color32 c && Equals(c);
    /// <inheritdoc/>
    public override int GetHashCode() => (int)Packed;
    /// <summary>Equality.</summary>
    public static bool operator ==(Color32 a, Color32 b) => a.Equals(b);
    /// <summary>Inequality.</summary>
    public static bool operator !=(Color32 a, Color32 b) => !a.Equals(b);
    /// <inheritdoc/>
    public override string ToString() => ToHex();
}
