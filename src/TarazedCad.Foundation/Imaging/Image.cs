using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Serialization;

namespace TarazedCad.Imaging;

/// <summary>Linear-space RGBA colour (components nominally 0..1, HDR values allowed).</summary>
public readonly struct ColorRgba : IEquatable<ColorRgba>
{
    public float R { get; }
    public float G { get; }
    public float B { get; }
    public float A { get; }
    [JsonConstructor] public ColorRgba(float r, float g, float b, float a = 1f) { R = r; G = g; B = b; A = a; }

    public static readonly ColorRgba White = new(1, 1, 1);
    public static readonly ColorRgba Black = new(0, 0, 0);
    public static readonly ColorRgba Transparent = new(0, 0, 0, 0);

    // The sRGB transfer function (IEC 61966-2-1). "Linear" values are proportional to light intensity, which lighting
    // and blending maths needs; sRGB values are spaced roughly evenly to the eye (a gamma of about 2.2), which 8-bit
    // files and displays use. The curve is a short straight segment near black joined to a 2.4 power law.
    public static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    public static float LinearToSrgb(float c) { c = Math.Clamp(c, 0f, 1f); return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f; }

    /// <summary>From 8-bit sRGB components (what colour pickers and hex codes use).</summary>
    public static ColorRgba FromSrgb8(byte r, byte g, byte b, byte a = 255) => new(SrgbToLinear(r / 255f), SrgbToLinear(g / 255f), SrgbToLinear(b / 255f), a / 255f);
    /// <summary>Parses "#RRGGBB" or "#RRGGBBAA" (sRGB).</summary>
    public static ColorRgba FromHex(string hex)
    {
        hex = hex.TrimStart('#');
        byte P(int i) => byte.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return FromSrgb8(P(0), P(2), P(4), hex.Length >= 8 ? P(6) : (byte)255);
    }
    public string ToHex() { var (r, g, b, a) = ToSrgb8(); return $"#{r:X2}{g:X2}{b:X2}" + (a != 255 ? $"{a:X2}" : ""); }
    public (byte R, byte G, byte B, byte A) ToSrgb8() => ((byte)MathF.Round(LinearToSrgb(R) * 255), (byte)MathF.Round(LinearToSrgb(G) * 255), (byte)MathF.Round(LinearToSrgb(B) * 255), (byte)MathF.Round(Math.Clamp(A, 0, 1) * 255));

    // Relative luminance with the Rec. 709 / sRGB weights; only meaningful on linear values.
    public float Luminance => 0.2126f * R + 0.7152f * G + 0.0722f * B;
    public ColorRgba WithAlpha(float a) => new(R, G, B, a);
    public static ColorRgba operator *(ColorRgba c, float s) => new(c.R * s, c.G * s, c.B * s, c.A);
    public static ColorRgba operator *(ColorRgba a, ColorRgba b) => new(a.R * b.R, a.G * b.G, a.B * b.B, a.A * b.A);
    public static ColorRgba operator +(ColorRgba a, ColorRgba b) => new(a.R + b.R, a.G + b.G, a.B + b.B, a.A + b.A);
    public static ColorRgba Lerp(ColorRgba a, ColorRgba b, float t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);

    public bool Equals(ColorRgba o) => R == o.R && G == o.G && B == o.B && A == o.A;
    public override bool Equals(object? obj) => obj is ColorRgba c && Equals(c);
    public override int GetHashCode() => HashCode.Combine(R, G, B, A);
    public override string ToString() => ToHex();
}

/// <summary>Floating-point RGBA image in linear space (row 0 = top).</summary>
public sealed class Image
{
    public int Width { get; }
    public int Height { get; }
    /// <summary>Interleaved RGBA, Width*Height*4 floats.</summary>
    public float[] Pixels { get; }

    public Image(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        Width = width; Height = height; Pixels = new float[width * height * 4];
    }

    public ColorRgba this[int x, int y]
    {
        get { var i = (y * Width + x) * 4; return new ColorRgba(Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]); }
        set { var i = (y * Width + x) * 4; Pixels[i] = value.R; Pixels[i + 1] = value.G; Pixels[i + 2] = value.B; Pixels[i + 3] = value.A; }
    }

    public void Fill(ColorRgba c) { for (int i = 0; i < Pixels.Length; i += 4) { Pixels[i] = c.R; Pixels[i + 1] = c.G; Pixels[i + 2] = c.B; Pixels[i + 3] = c.A; } }

    /// <summary>Converts to 8-bit sRGB RGBA with optional exposure and ACES-like filmic tone mapping.</summary>
    public byte[] ToSrgb8(float exposure = 1f, bool toneMap = false) => ToSrgb8(exposure, toneMap ? ToneMapping.Filmic : ToneMapping.None);

    /// <summary>Converts to 8-bit sRGB RGBA with exposure and a display transform.</summary>
    public byte[] ToSrgb8(float exposure, ToneMapping mode)
    {
        var o = new byte[Width * Height * 4];
        for (int i = 0; i < Pixels.Length; i += 4)
        {
            // Exposure scales the linear values, then the tone mapping (if any) squeezes the unbounded HDR range into
            // 0..1 and the sRGB transfer function encodes the result for display. AgX's curve already includes the
            // display encoding, so its output is not passed through LinearToSrgb again.
            float r = Pixels[i] * exposure, g = Pixels[i + 1] * exposure, b = Pixels[i + 2] * exposure;
            if (mode is ToneMapping.AgX or ToneMapping.AgXContrast)
            {
                AgX(ref r, ref g, ref b, mode == ToneMapping.AgXContrast);
                o[i] = (byte)MathF.Round(Math.Clamp(r, 0f, 1f) * 255f);
                o[i + 1] = (byte)MathF.Round(Math.Clamp(g, 0f, 1f) * 255f);
                o[i + 2] = (byte)MathF.Round(Math.Clamp(b, 0f, 1f) * 255f);
            }
            else
            {
                if (mode == ToneMapping.Filmic) { r = AcesFilm(r); g = AcesFilm(g); b = AcesFilm(b); }
                o[i] = (byte)MathF.Round(ColorRgba.LinearToSrgb(r) * 255f);
                o[i + 1] = (byte)MathF.Round(ColorRgba.LinearToSrgb(g) * 255f);
                o[i + 2] = (byte)MathF.Round(ColorRgba.LinearToSrgb(b) * 255f);
            }
            o[i + 3] = (byte)MathF.Round(Math.Clamp(Pixels[i + 3], 0f, 1f) * 255f);
        }
        return o;
    }

    /// <summary>
    /// AgX display transform (Blender's default view transform since 4.0), in the widely used fitted form: inset
    /// matrix, log2 encoding over [-12.47, +4.03] EV, sigmoid polynomial, outset matrix. Highlights desaturate toward
    /// white instead of clipping to a hue, which is what keeps bright metal and light sources from looking flat.
    /// The result is display-encoded (sRGB-like) 0..1. <paramref name="contrast"/> adds a punchier look (power 1.2,
    /// saturation 1.1), close to Blender's "Medium High Contrast".
    /// </summary>
    public static void AgX(ref float r, ref float g, ref float b, bool contrast)
    {
        r = MathF.Max(r, 0); g = MathF.Max(g, 0); b = MathF.Max(b, 0);
        // Inset matrix: pulls each colour slightly towards grey, so that very bright saturated colours run out
        // towards white rather than clipping to a pure hue.
        float ir = 0.842479062f * r + 0.0784336f * g + 0.0792237451f * b;
        float ig = 0.0423282423f * r + 0.878468636f * g + 0.0791661275f * b;
        float ib = 0.0423756549f * r + 0.0784336f * g + 0.879142974f * b;
        // log2 encoding maps scene values from 2^-12.47 to 2^4.03 (relative to mid grey at 0.18 this is about -10 to
        // +6.5 stops) onto 0..1; the polynomial is a fitted approximation of AgX's sigmoid "look" curve on that
        // range.
        const float minEv = -12.47393f, maxEv = 4.026069f;
        static float Enc(float v)
        {
            v = Math.Clamp(MathF.Log2(MathF.Max(v, 1e-10f)), minEv, maxEv);
            var x = (v - minEv) / (maxEv - minEv);
            float x2 = x * x, x4 = x2 * x2;
            return 15.5f * x4 * x2 - 40.14f * x4 * x + 31.96f * x4 - 6.868f * x2 * x + 0.4298f * x2 + 0.1191f * x - 0.00232f;
        }
        ir = Enc(ir); ig = Enc(ig); ib = Enc(ib);
        if (contrast)
        {
            ir = MathF.Pow(MathF.Max(ir, 0), 1.2f); ig = MathF.Pow(MathF.Max(ig, 0), 1.2f); ib = MathF.Pow(MathF.Max(ib, 0), 1.2f);
            var luma = 0.2126f * ir + 0.7152f * ig + 0.0722f * ib;
            ir = luma + 1.1f * (ir - luma); ig = luma + 1.1f * (ig - luma); ib = luma + 1.1f * (ib - luma);
        }
        // Outset matrix: restores saturation after the curve.
        r = 1.19687901f * ir - 0.0980208811f * ig - 0.0990297441f * ib;
        g = -0.0528968518f * ir + 1.15190313f * ig - 0.0989611768f * ib;
        b = -0.0529716355f * ir - 0.0980434501f * ig + 1.15107367f * ib;
        // The fitted polynomial dips a hair below 0 at black and the outset can step just outside the gamut.
        r = Math.Clamp(r, 0f, 1f); g = Math.Clamp(g, 0f, 1f); b = Math.Clamp(b, 0f, 1f);
    }

    // Krzysztof Narkowicz's rational-curve fit of the ACES filmic tone curve, applied to each linear channel on its
    // own; the output is still linear and is sRGB-encoded afterwards.
    /// <summary>Narkowicz ACES approximation.</summary>
    public static float AcesFilm(float x)
    {
        const float a = 2.51f, b = 0.03f, c = 2.43f, d = 0.59f, e = 0.14f;
        return Math.Clamp(x * (a * x + b) / (x * (c * x + d) + e), 0f, 1f);
    }

    public static Image FromSrgb8(byte[] rgba, int width, int height)
    {
        var img = new Image(width, height);
        for (int i = 0; i < rgba.Length && i < img.Pixels.Length; i += 4)
        {
            img.Pixels[i] = ColorRgba.SrgbToLinear(rgba[i] / 255f);
            img.Pixels[i + 1] = ColorRgba.SrgbToLinear(rgba[i + 1] / 255f);
            img.Pixels[i + 2] = ColorRgba.SrgbToLinear(rgba[i + 2] / 255f);
            img.Pixels[i + 3] = rgba[i + 3] / 255f;
        }
        return img;
    }

    public void SavePng(string path, float exposure = 1f, bool toneMap = false) => File.WriteAllBytes(path, PngCodec.Encode(ToSrgb8(exposure, toneMap), Width, Height));

    public void SavePng(string path, float exposure, ToneMapping mode) => File.WriteAllBytes(path, PngCodec.Encode(ToSrgb8(exposure, mode), Width, Height));
}

/// <summary>Minimal PNG codec using the BCL zlib stream: the encoder writes 8-bit RGBA without interlacing; the
/// decoder reads every colour type, bit depth and Adam7 interlacing (see <see cref="Decode"/>).</summary>
public static class PngCodec
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    private static readonly uint[] CrcTable = BuildCrc();

    // CRC-32 as PNG specifies (ISO/IEC 15948 annex D): the reflected polynomial 0xEDB88320, initial value and final
    // XOR of all ones, computed over each chunk's type and data.
    private static uint[] BuildCrc()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    private static uint Crc(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in type) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    // PNG chunk layout: 4-byte big-endian data length, 4-byte ASCII type, the data, then the 4-byte CRC.
    private static void WriteChunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        s.Write(len);
        var t = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(t);
        s.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(len, Crc(t, data));
        s.Write(len);
    }

    /// <summary>Encodes 8-bit RGBA pixels (row 0 = top) to PNG bytes.</summary>
    public static byte[] Encode(byte[] rgba, int width, int height)
    {
        using var ms = new MemoryStream();
        ms.Write(Signature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        // IHDR is width, height (4 bytes each, big-endian), bit depth, colour type, compression method, filter method
        // and interlace method; the last three stay 0 (deflate, adaptive filtering, no interlace).
        ihdr[8] = 8; ihdr[9] = 6; // 8-bit RGBA
        WriteChunk(ms, "IHDR", ihdr);
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
            {
                int stride = width * 4;
                var row = new byte[stride + 1];
                var prev = new byte[stride];
                for (int y = 0; y < height; y++)
                {
                    // Up filter: good general-purpose compression for renders.
                    row[0] = 2;
                    for (int i = 0; i < stride; i++) { var v = rgba[y * stride + i]; row[i + 1] = (byte)(v - prev[i]); prev[i] = v; }
                    z.Write(row);
                }
            }
            WriteChunk(ms, "IDAT", raw.ToArray());
        }
        WriteChunk(ms, "IEND", ReadOnlySpan<byte>.Empty);
        return ms.ToArray();
    }

    /// <summary>True when the bytes start with the PNG signature.</summary>
    public static bool IsPng(ReadOnlySpan<byte> data) => data.Length >= 8 && data[..8].SequenceEqual(Signature);

    /// <summary>
    /// Decodes a PNG to 8-bit RGBA (row 0 = top): every colour type, bit depths 1–16 (16-bit keeps the high byte),
    /// Adam7 interlacing and tRNS transparency.
    /// </summary>
    public static (byte[] Rgba, int Width, int Height) Decode(byte[] png)
    {
        if (!IsPng(png)) throw new InvalidDataException("Not a PNG file.");
        int pos = 8, width = 0, height = 0, bitDepth = 0, colorType = 0, interlace = 0;
        byte[]? palette = null; byte[]? trns = null;
        using var idat = new MemoryStream();
        while (pos + 8 <= png.Length)
        {
            var len = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(pos)); pos += 4;
            var type = System.Text.Encoding.ASCII.GetString(png, pos, 4); pos += 4;
            if (len < 0 || pos + len > png.Length) throw new InvalidDataException("Truncated PNG chunk.");
            var data = png.AsSpan(pos, len);
            switch (type)
            {
                case "IHDR":
                    width = (int)BinaryPrimitives.ReadUInt32BigEndian(data); height = (int)BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                    bitDepth = data[8]; colorType = data[9]; interlace = data[12]; break;
                case "PLTE": palette = data.ToArray(); break;
                case "tRNS": trns = data.ToArray(); break;
                case "IDAT": idat.Write(data); break;
            }
            pos += len + 4;
            if (type == "IEND") break;
        }
        if (width <= 0 || height <= 0 || (long)width * height > 100_000_000) throw new InvalidDataException("Bad PNG size.");
        // Colour types: 0 grey, 2 RGB, 3 palette index, 4 grey + alpha, 6 RGBA.
        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new NotSupportedException($"PNG colour type {colorType}") };
        if (bitDepth is not (1 or 2 or 4 or 8 or 16)) throw new NotSupportedException($"PNG bit depth {bitDepth}");
        int bitsPerPixel = channels * bitDepth;
        int bpp = Math.Max(1, bitsPerPixel / 8); // filter byte distance

        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        using var inflated = new MemoryStream();
        z.CopyTo(inflated);
        var raw = inflated.GetBuffer();
        int rawLen = (int)inflated.Length, rp = 0;

        var o = new byte[width * height * 4];
        int maxV = (1 << bitDepth) - 1;
        // tRNS: for grey and RGB images it holds one colour (16-bit big-endian samples) that is fully transparent;
        // for palette images it holds an alpha byte per palette entry.
        int TrnsKey(int i) => trns != null && trns.Length >= 2 * (i + 1) ? (trns[2 * i] << 8) | trns[2 * i + 1] : -1;
        int keyG = colorType == 0 ? TrnsKey(0) : -1;
        int keyR = colorType == 2 ? TrnsKey(0) : -1, keyGg = colorType == 2 ? TrnsKey(1) : -1, keyB = colorType == 2 ? TrnsKey(2) : -1;

        // Adam7 interlacing splits the image into seven passes over every 8x8 block, each a smaller image with its
        // own scanlines and filters, so a viewer can show a coarse version early.
        // Pass layout: (x0, y0, dx, dy). Non-interlaced = one full pass.
        ReadOnlySpan<int> adam7 = stackalloc int[] { 0, 0, 8, 8, 4, 0, 8, 8, 0, 4, 4, 8, 2, 0, 4, 4, 0, 2, 2, 4, 1, 0, 2, 2, 0, 1, 1, 2 };
        int passes = interlace == 1 ? 7 : 1;
        for (int pass = 0; pass < passes; pass++)
        {
            int x0 = interlace == 1 ? adam7[pass * 4] : 0, y0 = interlace == 1 ? adam7[pass * 4 + 1] : 0;
            int dx = interlace == 1 ? adam7[pass * 4 + 2] : 1, dy = interlace == 1 ? adam7[pass * 4 + 3] : 1;
            int pw = (width - x0 + dx - 1) / dx, ph = (height - y0 + dy - 1) / dy;
            if (pw <= 0 || ph <= 0) continue;
            int stride = (pw * bitsPerPixel + 7) / 8;
            var prev = new byte[stride];
            var cur = new byte[stride];
            for (int py = 0; py < ph; py++)
            {
                if (rp + 1 + stride > rawLen) throw new InvalidDataException("Truncated PNG image data.");
                // Each scanline starts with its filter type (PNG specification section 9). The filter predicts each
                // byte from a (the corresponding byte of the pixel to the left), b (the byte above) and c
                // (above-left); decoding adds the prediction back modulo 256. 0 None, 1 Sub (a), 2 Up (b), 3 Average,
                // 4 Paeth.
                int f = raw[rp++];
                for (int i = 0; i < stride; i++)
                {
                    int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                    int p = f switch
                    {
                        0 => 0, 1 => a, 2 => b, 3 => (a + b) >> 1,
                        4 => Paeth(a, b, c),
                        _ => throw new InvalidDataException("Bad PNG filter.")
                    };
                    cur[i] = (byte)(raw[rp + i] + p);
                }
                rp += stride;
                int y = y0 + py * dy;
                for (int px = 0; px < pw; px++)
                {
                    int x = x0 + px * dx;
                    int oi = (y * width + x) * 4;
                    int Sample(int ch)
                    {
                        // Samples narrower than a byte are packed most significant bit first; 16-bit samples are
                        // big-endian.
                        int bit = (px * channels + ch) * bitDepth;
                        return bitDepth switch
                        {
                            8 => cur[bit >> 3],
                            16 => (cur[bit >> 3] << 8) | cur[(bit >> 3) + 1],
                            _ => (cur[bit >> 3] >> (8 - bitDepth - (bit & 7))) & maxV,
                        };
                    }
                    byte To8(int v) => bitDepth == 16 ? (byte)(v >> 8) : bitDepth == 8 ? (byte)v : (byte)(v * 255 / maxV);
                    switch (colorType)
                    {
                        case 0:
                            {
                                int v = Sample(0); byte g8 = To8(v);
                                o[oi] = o[oi + 1] = o[oi + 2] = g8; o[oi + 3] = v == keyG ? (byte)0 : (byte)255; break;
                            }
                        case 2:
                            {
                                int r = Sample(0), g = Sample(1), b = Sample(2);
                                o[oi] = To8(r); o[oi + 1] = To8(g); o[oi + 2] = To8(b);
                                o[oi + 3] = r == keyR && g == keyGg && b == keyB ? (byte)0 : (byte)255; break;
                            }
                        case 3:
                            {
                                int idx = Sample(0);
                                if (palette != null && idx * 3 + 2 < palette.Length) { o[oi] = palette[idx * 3]; o[oi + 1] = palette[idx * 3 + 1]; o[oi + 2] = palette[idx * 3 + 2]; }
                                o[oi + 3] = trns != null && idx < trns.Length ? trns[idx] : (byte)255; break;
                            }
                        case 4:
                            o[oi] = o[oi + 1] = o[oi + 2] = To8(Sample(0)); o[oi + 3] = To8(Sample(1)); break;
                        case 6:
                            o[oi] = To8(Sample(0)); o[oi + 1] = To8(Sample(1)); o[oi + 2] = To8(Sample(2)); o[oi + 3] = To8(Sample(3)); break;
                    }
                }
                (prev, cur) = (cur, prev);
            }
        }
        return (o, width, height);
    }

    // Paeth predictor: whichever of a, b, c is nearest to a + b - c, ties broken in the order a, b, c.
    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}

/// <summary>How linear render values become display pixels.</summary>
public enum ToneMapping
{
    /// <summary>Clip at 1 (sRGB transfer only).</summary>
    None,
    /// <summary>ACES-style filmic curve (per channel).</summary>
    Filmic,
    /// <summary>AgX (Blender's default view transform).</summary>
    AgX,
    /// <summary>AgX with a punchier contrast look (like Blender's "Medium High Contrast").</summary>
    AgXContrast,
}
