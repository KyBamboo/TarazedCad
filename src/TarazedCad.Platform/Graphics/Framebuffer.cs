using TarazedCad.Platform.OpenGL;

namespace TarazedCad.Platform.Graphics;

/// <summary>
/// An offscreen render target: one colour texture plus a depth-stencil renderbuffer. With <c>samples &gt; 0</c> it
/// renders into multisampled renderbuffers and <see cref="Resolve"/> blits into a single-sample colour texture
/// (<see cref="ColorTexture"/>), which is what gets sampled or read back.
/// </summary>
public sealed unsafe class Framebuffer : IDisposable
{
    private uint _fbo;            // render target (multisampled when Samples > 0)
    private uint _resolveFbo;     // single-sample resolve target (only when Samples > 0)
    private uint _msColor;        // MSAA colour renderbuffer
    private uint _depth;          // depth-stencil renderbuffer (multisampled when Samples > 0)

    /// <summary>Width in pixels.</summary>
    public int Width { get; private set; }
    /// <summary>Height in pixels.</summary>
    public int Height { get; private set; }
    /// <summary>MSAA samples actually used (0 = none).</summary>
    public int Samples { get; private set; }
    /// <summary>Colour format.</summary>
    public TextureFormat ColorFormat { get; }
    /// <summary>Whether a depth-stencil buffer is attached.</summary>
    public bool HasDepth { get; }
    /// <summary>Single-sample colour texture (the resolve target when multisampled).</summary>
    public Texture2D ColorTexture { get; private set; }
    /// <summary>GL framebuffer name to render into.</summary>
    public uint Handle => _fbo;
    /// <summary>GL framebuffer name holding the resolved single-sample colour (equals <see cref="Handle"/> without MSAA).</summary>
    public uint ResolvedHandle => Samples > 0 ? _resolveFbo : _fbo;

    /// <summary>Creates the framebuffer. <paramref name="samples"/> is clamped to GL_MAX_SAMPLES.</summary>
    /// <exception cref="GLException">When the framebuffer is incomplete.</exception>
    public Framebuffer(int width, int height, int samples = 0, TextureFormat colorFormat = TextureFormat.Rgba8, bool depth = true)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Framebuffer size must be positive.");
        ColorFormat = colorFormat;
        HasDepth = depth;
        int maxSamples = GL.GetInteger(GL.MAX_SAMPLES);
        Samples = TextureFormats.IsInteger(colorFormat) ? 0 : Math.Clamp(samples, 0, Math.Max(0, maxSamples));
        ColorTexture = null!;
        Create(width, height);
    }

    private void Create(int width, int height)
    {
        Width = width;
        Height = height;
        var (internalFormat, _, _) = TextureFormats.ToGL(ColorFormat);
        int prevDraw = GL.GetInteger(GL.DRAW_FRAMEBUFFER_BINDING), prevRead = GL.GetInteger(GL.READ_FRAMEBUFFER_BINDING);
        try
        {
            ColorTexture = new Texture2D(width, height, ColorFormat);
            _fbo = GL.GenFramebuffer();
            GL.BindFramebuffer(GL.FRAMEBUFFER, _fbo);
            if (Samples > 0)
            {
                _msColor = GL.GenRenderbuffer();
                GL.BindRenderbuffer(GL.RENDERBUFFER, _msColor);
                GL.RenderbufferStorageMultisample(GL.RENDERBUFFER, Samples, internalFormat, width, height);
                GL.FramebufferRenderbuffer(GL.FRAMEBUFFER, GL.COLOR_ATTACHMENT0, GL.RENDERBUFFER, _msColor);
            }
            else
            {
                GL.FramebufferTexture2D(GL.FRAMEBUFFER, GL.COLOR_ATTACHMENT0, GL.TEXTURE_2D, ColorTexture.Handle, 0);
            }
            if (HasDepth)
            {
                _depth = GL.GenRenderbuffer();
                GL.BindRenderbuffer(GL.RENDERBUFFER, _depth);
                if (Samples > 0) GL.RenderbufferStorageMultisample(GL.RENDERBUFFER, Samples, GL.DEPTH24_STENCIL8, width, height);
                else GL.RenderbufferStorage(GL.RENDERBUFFER, GL.DEPTH24_STENCIL8, width, height);
                GL.FramebufferRenderbuffer(GL.FRAMEBUFFER, GL.DEPTH_STENCIL_ATTACHMENT, GL.RENDERBUFFER, _depth);
            }
            GL.BindRenderbuffer(GL.RENDERBUFFER, 0);
            CheckComplete("render target");

            if (Samples > 0)
            {
                _resolveFbo = GL.GenFramebuffer();
                GL.BindFramebuffer(GL.FRAMEBUFFER, _resolveFbo);
                GL.FramebufferTexture2D(GL.FRAMEBUFFER, GL.COLOR_ATTACHMENT0, GL.TEXTURE_2D, ColorTexture.Handle, 0);
                CheckComplete("resolve target");
            }
        }
        catch
        {
            DeleteObjects();
            throw;
        }
        finally
        {
            GL.BindFramebuffer(GL.DRAW_FRAMEBUFFER, (uint)prevDraw);
            GL.BindFramebuffer(GL.READ_FRAMEBUFFER, (uint)prevRead);
        }
    }

    private static void CheckComplete(string what)
    {
        int status = GL.CheckFramebufferStatus(GL.FRAMEBUFFER);
        if (status != GL.FRAMEBUFFER_COMPLETE)
        {
            var name = status switch
            {
                GL.FRAMEBUFFER_INCOMPLETE_ATTACHMENT => "INCOMPLETE_ATTACHMENT",
                GL.FRAMEBUFFER_INCOMPLETE_MISSING_ATTACHMENT => "MISSING_ATTACHMENT",
                GL.FRAMEBUFFER_INCOMPLETE_MULTISAMPLE => "INCOMPLETE_MULTISAMPLE",
                GL.FRAMEBUFFER_UNSUPPORTED => "UNSUPPORTED",
                _ => $"0x{status:X}",
            };
            throw new GLException($"Framebuffer {what} incomplete: {name}.");
        }
    }

    /// <summary>Binds the render target for drawing and sets the viewport to its full size.</summary>
    public void Bind()
    {
        GL.BindFramebuffer(GL.FRAMEBUFFER, _fbo);
        GL.Viewport(0, 0, Width, Height);
    }

    /// <summary>Binds the default framebuffer (the window) with the given viewport size.</summary>
    public static void BindDefault(int width, int height)
    {
        GL.BindFramebuffer(GL.FRAMEBUFFER, 0);
        GL.Viewport(0, 0, width, height);
    }

    /// <summary>Resolves MSAA samples into <see cref="ColorTexture"/> (no-op without MSAA).</summary>
    public void Resolve()
    {
        if (Samples == 0) return;
        GL.BindFramebuffer(GL.READ_FRAMEBUFFER, _fbo);
        GL.BindFramebuffer(GL.DRAW_FRAMEBUFFER, _resolveFbo);
        GL.BlitFramebuffer(0, 0, Width, Height, 0, 0, Width, Height, GL.COLOR_BUFFER_BIT, GL.NEAREST);
        GL.BindFramebuffer(GL.FRAMEBUFFER, 0);
    }

    /// <summary>
    /// Copies the (resolved) colour into another framebuffer, typically the window (0), with optional scaling.
    /// Call <see cref="Resolve"/> first or set <paramref name="resolveFirst"/>.
    /// </summary>
    public void BlitTo(uint targetFramebuffer, int dstX, int dstY, int dstWidth, int dstHeight, bool resolveFirst = true, int filter = GL.NEAREST)
    {
        if (resolveFirst) Resolve();
        GL.BindFramebuffer(GL.READ_FRAMEBUFFER, ResolvedHandle);
        GL.BindFramebuffer(GL.DRAW_FRAMEBUFFER, targetFramebuffer);
        GL.BlitFramebuffer(0, 0, Width, Height, dstX, dstY, dstX + dstWidth, dstY + dstHeight, GL.COLOR_BUFFER_BIT,
            dstWidth == Width && dstHeight == Height ? GL.NEAREST : filter);
        GL.BindFramebuffer(GL.FRAMEBUFFER, 0);
    }

    /// <summary>Recreates the attachments at a new size (contents are lost). No-op when unchanged.</summary>
    public void Resize(int width, int height)
    {
        if (width == Width && height == Height) return;
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        DeleteObjects();
        Create(width, height);
    }

    /// <summary>
    /// Reads the colour buffer (resolving MSAA first) as 8-bit RGBA with row 0 at the top (ready for
    /// <c>PngCodec.Encode</c>). Only for 8-bit colour formats.
    /// </summary>
    public byte[] ReadPixelsRgba()
    {
        if (ColorFormat is not (TextureFormat.Rgba8 or TextureFormat.Srgb8Alpha8 or TextureFormat.Rgba16F or TextureFormat.Rgba32F))
            throw new InvalidOperationException($"ReadPixelsRgba is not supported for {ColorFormat}.");
        Resolve();
        int prev = GL.GetInteger(GL.READ_FRAMEBUFFER_BINDING);
        GL.BindFramebuffer(GL.READ_FRAMEBUFFER, ResolvedHandle);
        GL.ReadBuffer(GL.COLOR_ATTACHMENT0);
        var data = Screenshot.ReadBoundFramebuffer(0, 0, Width, Height);
        GL.BindFramebuffer(GL.READ_FRAMEBUFFER, (uint)prev);
        return data;
    }

    /// <summary>Reads one uint value (R32UI targets, e.g. object-id picking) at a pixel (origin bottom-left).</summary>
    public uint ReadPixelUInt(int x, int y)
    {
        if (ColorFormat != TextureFormat.R32UI) throw new InvalidOperationException("ReadPixelUInt requires an R32UI framebuffer.");
        if (x < 0 || y < 0 || x >= Width || y >= Height) return 0;
        int prev = GL.GetInteger(GL.READ_FRAMEBUFFER_BINDING);
        GL.BindFramebuffer(GL.READ_FRAMEBUFFER, _fbo);
        GL.ReadBuffer(GL.COLOR_ATTACHMENT0);
        uint v = 0;
        GL.PixelStorei(GL.PACK_ALIGNMENT, 1);
        GL.ReadPixels(x, y, 1, 1, GL.RED_INTEGER, GL.UNSIGNED_INT, &v);
        GL.PixelStorei(GL.PACK_ALIGNMENT, 4);
        GL.BindFramebuffer(GL.READ_FRAMEBUFFER, (uint)prev);
        return v;
    }

    private void DeleteObjects()
    {
        if (!GL.IsLoaded) return;
        GL.DeleteFramebuffer(_fbo); _fbo = 0;
        GL.DeleteFramebuffer(_resolveFbo); _resolveFbo = 0;
        GL.DeleteRenderbuffer(_msColor); _msColor = 0;
        GL.DeleteRenderbuffer(_depth); _depth = 0;
        ColorTexture?.Dispose();
    }

    /// <summary>Deletes all GL objects.</summary>
    public void Dispose() => DeleteObjects();
}
