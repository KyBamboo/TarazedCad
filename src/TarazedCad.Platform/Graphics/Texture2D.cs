using TarazedCad.Imaging;
using TarazedCad.Platform.OpenGL;

namespace TarazedCad.Platform.Graphics;

/// <summary>Texture storage formats supported by <see cref="Texture2D"/>.</summary>
public enum TextureFormat
{
    /// <summary>8-bit single channel (fonts, masks).</summary>
    R8,
    /// <summary>8-bit RGBA (UI images, colour targets).</summary>
    Rgba8,
    /// <summary>8-bit RGBA with sRGB decoding on sampling.</summary>
    Srgb8Alpha8,
    /// <summary>Half-float RGBA (HDR colour targets).</summary>
    Rgba16F,
    /// <summary>Float RGBA.</summary>
    Rgba32F,
    /// <summary>32-bit float single channel (depth copies, scalar fields).</summary>
    R32F,
    /// <summary>32-bit unsigned integer single channel (object-id picking buffers).</summary>
    R32UI,
    /// <summary>Depth 24 + stencil 8.</summary>
    Depth24Stencil8,
    /// <summary>32-bit float depth.</summary>
    Depth32F,
}

/// <summary>Maps <see cref="TextureFormat"/> to GL enums.</summary>
public static class TextureFormats
{
    /// <summary>(internalFormat, format, type) for glTexImage2D.</summary>
    public static (int Internal, int Format, int Type) ToGL(TextureFormat f) => f switch
    {
        TextureFormat.R8 => (GL.R8, GL.RED, GL.UNSIGNED_BYTE),
        TextureFormat.Rgba8 => (GL.RGBA8, GL.RGBA, GL.UNSIGNED_BYTE),
        TextureFormat.Srgb8Alpha8 => (GL.SRGB8_ALPHA8, GL.RGBA, GL.UNSIGNED_BYTE),
        TextureFormat.Rgba16F => (GL.RGBA16F, GL.RGBA, GL.HALF_FLOAT),
        TextureFormat.Rgba32F => (GL.RGBA32F, GL.RGBA, GL.FLOAT),
        TextureFormat.R32F => (GL.R32F, GL.RED, GL.FLOAT),
        TextureFormat.R32UI => (GL.R32UI, GL.RED_INTEGER, GL.UNSIGNED_INT),
        TextureFormat.Depth24Stencil8 => (GL.DEPTH24_STENCIL8, GL.DEPTH_STENCIL, GL.UNSIGNED_INT_24_8),
        TextureFormat.Depth32F => (GL.DEPTH_COMPONENT32F, GL.DEPTH_COMPONENT, GL.FLOAT),
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };

    /// <summary>True for depth/stencil formats.</summary>
    public static bool IsDepth(TextureFormat f) => f is TextureFormat.Depth24Stencil8 or TextureFormat.Depth32F;

    /// <summary>True for integer formats (cannot be linearly filtered or blended).</summary>
    public static bool IsInteger(TextureFormat f) => f == TextureFormat.R32UI;
}

/// <summary>A 2D (optionally multisampled) GL texture.</summary>
public sealed unsafe class Texture2D : IDisposable
{
    /// <summary>GL texture name.</summary>
    public uint Handle { get; private set; }
    /// <summary>Width in texels.</summary>
    public int Width { get; private set; }
    /// <summary>Height in texels.</summary>
    public int Height { get; private set; }
    /// <summary>Storage format.</summary>
    public TextureFormat Format { get; }
    /// <summary>MSAA sample count (0 = ordinary texture).</summary>
    public int Samples { get; }
    /// <summary>GL.TEXTURE_2D or GL.TEXTURE_2D_MULTISAMPLE.</summary>
    public int Target => Samples > 0 ? GL.TEXTURE_2D_MULTISAMPLE : GL.TEXTURE_2D;
    /// <summary>True when mip levels were generated.</summary>
    public bool HasMipmaps { get; private set; }

    /// <summary>Allocates an uninitialised texture (linear filtering, clamp-to-edge).</summary>
    public Texture2D(int width, int height, TextureFormat format = TextureFormat.Rgba8, int samples = 0)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Texture size must be positive.");
        Format = format;
        Samples = Math.Max(0, samples);
        Handle = GL.GenTexture();
        Allocate(width, height);
        if (Samples == 0)
        {
            bool nearest = TextureFormats.IsInteger(format) || TextureFormats.IsDepth(format);
            SetFilter(nearest ? GL.NEAREST : GL.LINEAR, nearest ? GL.NEAREST : GL.LINEAR);
            SetWrap(GL.CLAMP_TO_EDGE, GL.CLAMP_TO_EDGE);
        }
    }

    private void Allocate(int width, int height)
    {
        Width = width;
        Height = height;
        var (internalFormat, format, type) = TextureFormats.ToGL(Format);
        GL.BindTexture(Target, Handle);
        if (Samples > 0) GL.TexImage2DMultisample(GL.TEXTURE_2D_MULTISAMPLE, Samples, internalFormat, width, height, true);
        else GL.TexImage2D(GL.TEXTURE_2D, 0, internalFormat, width, height, 0, format, type, null);
        HasMipmaps = false;
    }

    /// <summary>Creates an RGBA8 texture from 8-bit sRGB RGBA pixels (row 0 = top, as decoded from PNG).</summary>
    /// <param name="rgba">Width*Height*4 bytes.</param>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    /// <param name="mipmaps">Generate mipmaps with trilinear filtering.</param>
    /// <param name="srgb">Store as SRGB8_ALPHA8 so sampling returns linear values (for 3D materials); false for UI.</param>
    public static Texture2D FromRgba8(ReadOnlySpan<byte> rgba, int width, int height, bool mipmaps = false, bool srgb = false)
    {
        if (rgba.Length < width * height * 4) throw new ArgumentException("Pixel buffer too small.", nameof(rgba));
        var t = new Texture2D(width, height, srgb ? TextureFormat.Srgb8Alpha8 : TextureFormat.Rgba8);
        t.SetData(rgba);
        if (mipmaps) t.GenerateMipmaps();
        return t;
    }

    /// <summary>Creates an RGBA8 texture from a Foundation <see cref="Image"/> (linear float, converted to sRGB 8-bit).</summary>
    public static Texture2D FromImage(Image image, bool mipmaps = false) =>
        FromRgba8(image.ToSrgb8(), image.Width, image.Height, mipmaps);

    /// <summary>Loads a PNG file into an RGBA8 texture.</summary>
    public static Texture2D FromPngFile(string path, bool mipmaps = false)
    {
        var (rgba, w, h) = PngCodec.Decode(File.ReadAllBytes(path));
        return FromRgba8(rgba, w, h, mipmaps);
    }

    /// <summary>Binds to a texture unit (0-based).</summary>
    public void Bind(int unit = 0)
    {
        GL.ActiveTexture(GL.TEXTURE0 + unit);
        GL.BindTexture(Target, Handle);
    }

    /// <summary>Uploads the whole texture. Data must match the format (bytes for R8/RGBA8, floats for float formats...).</summary>
    public void SetData<T>(ReadOnlySpan<T> pixels) where T : unmanaged => SetSubData(0, 0, Width, Height, pixels);

    /// <summary>Uploads a sub-rectangle (texel rows bottom-to-top in GL convention; this class treats row 0 as the first row in memory).</summary>
    public void SetSubData<T>(int x, int y, int width, int height, ReadOnlySpan<T> pixels) where T : unmanaged
    {
        if (Samples > 0) throw new InvalidOperationException("Multisample textures cannot be uploaded to.");
        if (x < 0 || y < 0 || x + width > Width || y + height > Height) throw new ArgumentOutOfRangeException(nameof(x), "Region outside the texture.");
        var (_, format, type) = TextureFormats.ToGL(Format);
        GL.BindTexture(GL.TEXTURE_2D, Handle);
        GL.PixelStorei(GL.UNPACK_ALIGNMENT, 1);
        GL.PixelStorei(GL.UNPACK_ROW_LENGTH, 0);
        GL.TexSubImage2D(GL.TEXTURE_2D, 0, x, y, width, height, format, type, pixels);
        GL.PixelStorei(GL.UNPACK_ALIGNMENT, 4);
    }

    /// <summary>Sets min/mag filters (GL.LINEAR, GL.NEAREST, GL.LINEAR_MIPMAP_LINEAR...).</summary>
    public void SetFilter(int min, int mag)
    {
        GL.BindTexture(Target, Handle);
        GL.TexParameteri(Target, GL.TEXTURE_MIN_FILTER, min);
        GL.TexParameteri(Target, GL.TEXTURE_MAG_FILTER, mag);
    }

    /// <summary>Sets wrap modes (GL.CLAMP_TO_EDGE, GL.REPEAT, GL.MIRRORED_REPEAT).</summary>
    public void SetWrap(int s, int t)
    {
        GL.BindTexture(Target, Handle);
        GL.TexParameteri(Target, GL.TEXTURE_WRAP_S, s);
        GL.TexParameteri(Target, GL.TEXTURE_WRAP_T, t);
    }

    /// <summary>Sets anisotropic filtering (clamped to <see cref="GL.MaxAnisotropy"/>; no-op when unsupported).</summary>
    public void SetAnisotropy(float level)
    {
        if (GL.MaxAnisotropy <= 1f) return;
        GL.BindTexture(Target, Handle);
        GL.TexParameterf(Target, GL.TEXTURE_MAX_ANISOTROPY, Math.Clamp(level, 1f, GL.MaxAnisotropy));
    }

    /// <summary>Generates the mip chain and switches to trilinear filtering.</summary>
    public void GenerateMipmaps()
    {
        if (Samples > 0) return;
        GL.BindTexture(GL.TEXTURE_2D, Handle);
        GL.GenerateMipmap(GL.TEXTURE_2D);
        GL.TexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MIN_FILTER, GL.LINEAR_MIPMAP_LINEAR);
        HasMipmaps = true;
    }

    /// <summary>Reallocates storage at a new size (contents become undefined).</summary>
    public void Resize(int width, int height)
    {
        if (width == Width && height == Height) return;
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        Allocate(width, height);
    }

    /// <summary>Deletes the texture.</summary>
    public void Dispose()
    {
        if (Handle != 0 && GL.IsLoaded) GL.DeleteTexture(Handle);
        Handle = 0;
    }
}
