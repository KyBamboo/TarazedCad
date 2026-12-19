using System.Numerics;

namespace TarazedCad.Imaging;

/// <summary>How texture coordinates outside 0..1 are mapped.</summary>
public enum TextureWrap { Repeat, Clamp, Mirror }

/// <summary>
/// An 8-bit RGBA texture (straight alpha, row 0 = top, texture v = 0 at the top as in glTF) with bilinear sampling.
/// Colour textures are stored sRGB-encoded and returned linear; data textures (normal, metallic/roughness maps) are
/// returned as stored (0..1). Instances are immutable and shared between the viewport, the path tracer and documents.
/// </summary>
public sealed class ImageTexture
{
    // 8-bit value -> float lookup tables: sRGB-decoded (linear) for colour channels, plain v / 255 for data maps and
    // for alpha, which is always stored linearly.
    private static readonly float[] SrgbLut = BuildLut(true);
    private static readonly float[] UnitLut = BuildLut(false);

    private static float[] BuildLut(bool srgb)
    {
        var t = new float[256];
        for (int i = 0; i < 256; i++) t[i] = srgb ? ColorRgba.SrgbToLinear(i / 255f) : i / 255f;
        return t;
    }

    public ImageTexture(byte[] rgba, int width, int height, bool srgb = true)
    {
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4) throw new ArgumentException("Bad texture size.");
        Rgba = rgba; Width = width; Height = height; Srgb = srgb;
    }

    public string Name { get; init; } = "";
    public int Width { get; }
    public int Height { get; }
    /// <summary>Width × Height × 4 bytes.</summary>
    public byte[] Rgba { get; }
    /// <summary>Colour channels are sRGB-encoded (base colour, emission); false for data maps.</summary>
    public bool Srgb { get; }
    public TextureWrap WrapU { get; init; } = TextureWrap.Repeat;
    public TextureWrap WrapV { get; init; } = TextureWrap.Repeat;
    /// <summary>
    /// Texture-coordinate transform applied before sampling (glTF KHR_texture_transform), row-vector convention:
    /// (u', v') = (u, v) · M + (M31, M32).
    /// </summary>
    public Matrix3x2 UvTransform { get; init; } = Matrix3x2.Identity;
    public bool HasUvTransform => !UvTransform.IsIdentity;
    /// <summary>Which texture-coordinate set the texture is sampled with: 0 = UVs, 1 = UVs2 (glTF texCoord).</summary>
    public int UvSet { get; init; }

    /// <summary>The same pixels sampled with another texture-coordinate set.</summary>
    public ImageTexture WithUvSet(int set) =>
        set == UvSet ? this : new ImageTexture(Rgba, Width, Height, Srgb) { Name = Name, WrapU = WrapU, WrapV = WrapV, UvTransform = UvTransform, UvSet = set, _hasAlpha = _hasAlpha };
    /// <summary>True when any texel is not fully opaque.</summary>
    public bool HasAlpha => _hasAlpha ??= ComputeHasAlpha();
    private bool? _hasAlpha;

    private bool ComputeHasAlpha()
    {
        for (int i = 3; i < Rgba.Length; i += 4) if (Rgba[i] != 255) return true;
        return false;
    }

    /// <summary>True for PNG, JPEG, WebP and KTX2 data, and for data a registered decoder accepts.</summary>
    public static bool IsSupportedImage(ReadOnlySpan<byte> data)
    {
        if (PngCodec.IsPng(data) || JpegCodec.IsJpeg(data) || WebpCodec.IsWebp(data) || Ktx2Codec.IsKtx2(data)) return true;
        foreach (var d in Volatile.Read(ref _decoders)) if (d.CanDecode(data)) return true;
        return false;
    }

    /// <summary>Decodes a PNG, JPEG, WebP or KTX2 file, or another format through a registered decoder.</summary>
    public static ImageTexture Decode(byte[] file, bool srgb = true, string name = "", TextureWrap wrapU = TextureWrap.Repeat, TextureWrap wrapV = TextureWrap.Repeat)
    {
        var (rgba, w, h) = PngCodec.IsPng(file) ? PngCodec.Decode(file)
            : JpegCodec.IsJpeg(file) ? JpegCodec.Decode(file)
            : WebpCodec.IsWebp(file) ? WebpCodec.Decode(file)
            : Ktx2Codec.IsKtx2(file) ? Ktx2Codec.Decode(file)
            : DecodeRegistered(file);
        return new ImageTexture(rgba, w, h, srgb) { Name = name, WrapU = wrapU, WrapV = wrapV };
    }

    /// <summary>Header check of a registered decoder: true when it handles the data. Must not throw.</summary>
    public delegate bool ImageSniffer(ReadOnlySpan<byte> data);

    private sealed class RegisteredDecoder(ImageSniffer canDecode, Func<byte[], (byte[] Rgba, int Width, int Height)> decode) : IDisposable
    {
        public readonly ImageSniffer CanDecode = canDecode;
        public readonly Func<byte[], (byte[] Rgba, int Width, int Height)> Decode = decode;

        public void Dispose()
        {
            lock (DecoderLock) _decoders = Array.FindAll(_decoders, d => !ReferenceEquals(d, this));
        }
    }

    private static readonly object DecoderLock = new();
    private static RegisteredDecoder[] _decoders = Array.Empty<RegisteredDecoder>();

    /// <summary>
    /// Adds a decoder for formats without a built-in codec (e.g. the operating system's AVIF/HEIF codecs on Windows).
    /// Registered decoders are consulted after the built-in PNG/JPEG/WebP/KTX2 codecs, in registration order: the first
    /// whose <paramref name="canDecode"/> accepts the data decodes it to 8-bit RGBA (straight alpha, row 0 = top), throwing
    /// <see cref="NotSupportedException"/> or <see cref="InvalidDataException"/> when it cannot. Thread-safe; disposing
    /// the result removes the decoder again.
    /// </summary>
    public static IDisposable RegisterDecoder(ImageSniffer canDecode, Func<byte[], (byte[] Rgba, int Width, int Height)> decode)
    {
        ArgumentNullException.ThrowIfNull(canDecode);
        ArgumentNullException.ThrowIfNull(decode);
        var d = new RegisteredDecoder(canDecode, decode);
        lock (DecoderLock) _decoders = [.. _decoders, d];
        return d;
    }

    private static (byte[] Rgba, int Width, int Height) DecodeRegistered(byte[] file)
    {
        foreach (var d in Volatile.Read(ref _decoders)) if (d.CanDecode(file)) return d.Decode(file);
        if (file.Length >= 12 && file.AsSpan(4, 4).SequenceEqual("ftyp"u8))
            throw new NotSupportedException("AVIF/HEIC images are decoded only on Windows (through its AV1/HEVC codecs); re-export the texture as PNG, JPEG or WebP.");
        throw new NotSupportedException("Only PNG, JPEG, WebP and KTX2 images are supported" + (OperatingSystem.IsWindows() ? ", plus formats Windows has codecs for." : "."));
    }

    /// <summary>The same pixels interpreted in another colour space / wrap mode.</summary>
    public ImageTexture With(bool srgb, TextureWrap wrapU, TextureWrap wrapV) =>
        srgb == Srgb && wrapU == WrapU && wrapV == WrapV ? this : new ImageTexture(Rgba, Width, Height, srgb) { Name = Name, WrapU = wrapU, WrapV = wrapV, UvTransform = UvTransform, UvSet = UvSet };

    /// <summary>The same pixels sampled through a texture-coordinate transform.</summary>
    public ImageTexture WithUvTransform(Matrix3x2 m) =>
        m == UvTransform ? this : new ImageTexture(Rgba, Width, Height, Srgb) { Name = Name, WrapU = WrapU, WrapV = WrapV, UvTransform = m, UvSet = UvSet, _hasAlpha = _hasAlpha };

    /// <summary>
    /// KHR_texture_transform: uv' = offset + R(rotation) · (scale ∘ uv), with the extension's rotation matrix
    /// (u' = c·u + s·v, v' = −s·u + c·v — counter-clockwise in image space, where v points down).
    /// </summary>
    public static Matrix3x2 UvTransformFrom(float offsetU, float offsetV, float rotation, float scaleU, float scaleV)
    {
        float c = MathF.Cos(rotation), s = MathF.Sin(rotation);
        // u' = c·su·u + s·sv·v + ou ; v' = −s·su·u + c·sv·v + ov
        return new Matrix3x2(c * scaleU, -s * scaleU, s * scaleV, c * scaleV, offsetU, offsetV);
    }

    private static int Wrap(int i, int n, TextureWrap mode)
    {
        switch (mode)
        {
            case TextureWrap.Clamp: return i < 0 ? 0 : i >= n ? n - 1 : i;
            case TextureWrap.Mirror:
                {
                    // Mirror repeats with period 2n: forwards over the first n texels, then reflected.
                    int p = 2 * n;
                    i %= p; if (i < 0) i += p;
                    return i < n ? i : p - 1 - i;
                }
            default:
                i %= n; return i < 0 ? i + n : i;
        }
    }

    /// <summary>Bilinear sample at (u, v); rgb linear (or raw for data maps), alpha 0..1.</summary>
    public Vector4 Sample(float u, float v)
    {
        if (!float.IsFinite(u) || !float.IsFinite(v)) return Vector4.Zero;
        if (HasUvTransform)
        {
            var t = Vector2.Transform(new Vector2(u, v), UvTransform);
            u = t.X; v = t.Y;
        }
        // Keep coordinates in a sane range before converting to int (repeat is periodic anyway).
        if (WrapU == TextureWrap.Repeat) u -= MathF.Floor(u);
        if (WrapV == TextureWrap.Repeat) v -= MathF.Floor(v);
        // Texel centres lie at half-integer positions, hence the - 0.5. The four surrounding texels are decoded to
        // linear before they are blended, so filtering happens in linear space as it should.
        float x = Math.Clamp(u, -4f, 5f) * Width - 0.5f, y = Math.Clamp(v, -4f, 5f) * Height - 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        int xa = Wrap(x0, Width, WrapU), xb = Wrap(x0 + 1, Width, WrapU);
        int ya = Wrap(y0, Height, WrapV), yb = Wrap(y0 + 1, Height, WrapV);
        var c00 = Texel(xa, ya); var c10 = Texel(xb, ya); var c01 = Texel(xa, yb); var c11 = Texel(xb, yb);
        return Vector4.Lerp(Vector4.Lerp(c00, c10, fx), Vector4.Lerp(c01, c11, fx), fy);
    }

    /// <summary>Texel (x, y) with colour decoding applied.</summary>
    public Vector4 Texel(int x, int y)
    {
        int i = (y * Width + x) * 4;
        var lut = Srgb ? SrgbLut : UnitLut;
        var px = Rgba;
        return new Vector4(lut[px[i]], lut[px[i + 1]], lut[px[i + 2]], UnitLut[px[i + 3]]);
    }

    /// <summary>Average linear colour (used as the viewport/fallback colour of a textured material).</summary>
    public Vector4 Average()
    {
        var sum = Vector4.Zero;
        // Sample a regular grid of roughly 4096 texels rather than every texel.
        int step = Math.Max(1, (int)Math.Sqrt((double)Width * Height / 4096));
        int n = 0;
        for (int y = 0; y < Height; y += step)
            for (int x = 0; x < Width; x += step) { sum += Texel(x, y); n++; }
        return n > 0 ? sum / n : Vector4.One;
    }

    /// <summary>Encodes the texture as PNG.</summary>
    public byte[] ToPng() => PngCodec.Encode(Rgba, Width, Height);
}
