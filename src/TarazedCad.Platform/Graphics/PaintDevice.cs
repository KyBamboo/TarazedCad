namespace TarazedCad.Platform.Graphics;

/// <summary>
/// The texture a font atlas keeps its glyphs in: one channel (coverage), sampled texel by texel. On the desktop
/// it is an OpenGL texture (<see cref="GlAtlasTexture"/>); in the browser a WebGL2 one. The handle never changes,
/// even when the atlas grows.
/// </summary>
public interface IAtlasTexture : IDisposable
{
    /// <summary>What the painter's device binds to draw text with it.</summary>
    int Handle { get; }
    void Resize(int width, int height);
    /// <summary>The whole texture, row by row from the top.</summary>
    void SetAll(ReadOnlySpan<byte> pixels);
    /// <summary>Whole rows <paramref name="y0"/> to <paramref name="y0"/> + <paramref name="rows"/>.</summary>
    void SetRows(int y0, int rows, ReadOnlySpan<byte> pixels);
}

/// <summary>The desktop's atlas texture: an R8 OpenGL texture, exactly as the font atlas always made it.</summary>
public sealed class GlAtlasTexture : IAtlasTexture
{
    private readonly Texture2D _texture;

    public GlAtlasTexture(int width, int height)
    {
        _texture = new Texture2D(width, height, TextureFormat.R8);
        _texture.SetFilter(OpenGL.GL.NEAREST, OpenGL.GL.NEAREST);
    }

    public int Handle => (int)_texture.Handle;
    public void Resize(int width, int height) => _texture.Resize(width, height);
    public void SetAll(ReadOnlySpan<byte> pixels) => _texture.SetData(pixels);
    public void SetRows(int y0, int rows, ReadOnlySpan<byte> pixels) => _texture.SetSubData(0, y0, _texture.Width, rows, pixels);
    public void Dispose() => _texture.Dispose();
}

/// <summary>One batch of the 2D painter: where it is drawn, clipped to what, with which textures.</summary>
public readonly record struct PaintBatch(
    int FramebufferWidth, int FramebufferHeight,
    // The clip rectangle in physical pixels, counted from the bottom left as glScissor counts.
    int ClipX, int ClipY, int ClipWidth, int ClipHeight,
    // The proportional font's atlas, the image of this batch (or the white texture), the monospace font's atlas.
    int UiAtlas, int Image, int MonoAtlas,
    int UiAtlasWidth, int UiAtlasHeight, int MonoAtlasWidth, int MonoAtlasHeight,
    float TextGamma);

/// <summary>
/// The few things the 2D painter asks of a graphics card (v159): its one shader and vertex stream, image
/// textures, the state of a 2D frame, a clip rectangle, and "draw this batch". The painter does everything else
/// (shapes, text layout, batching) in plain C#, so the desktop and the browser draw the same user interface:
/// the desktop through OpenGL (GlPaintDevice in TarazedCad.UI), the browser through WebGL2 (web/TarazedCad.Web).
/// One call a batch keeps the number of crossings into JavaScript small there.
/// </summary>
public interface IPaintDevice : IDisposable
{
    /// <summary>A 1 x 1 white texture: the image of a batch that has none.</summary>
    int White { get; }

    /// <summary>A new image texture (RGBA, smoothed, clamped at its edges), not yet filled.</summary>
    int CreateImage(int width, int height);
    void ResizeImage(int image, int width, int height);
    /// <summary>Fills the whole image: RGBA bytes, row by row.</summary>
    void SetImage(int image, ReadOnlySpan<byte> rgba);
    void DeleteImage(int image);

    /// <summary>The state 2D drawing needs: the window's own framebuffer, no depth test, premultiplied blending, clipping on.</summary>
    void FrameState(int framebufferWidth, int framebufferHeight);
    /// <summary>The clip rectangle, in physical pixels counted from the bottom left.</summary>
    void Scissor(int x, int y, int width, int height);
    /// <summary>Draws one batch: the painter's vertices (52 bytes each, see GlPainter.Vertex) and triangle indices.</summary>
    void Draw(in PaintBatch batch, ReadOnlySpan<byte> vertices, ReadOnlySpan<uint> indices);
    /// <summary>Leaves the state as other drawing expects to find it.</summary>
    void EndFrame();
}
