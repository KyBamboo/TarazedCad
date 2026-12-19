using TarazedCad.Platform.Graphics;
using TarazedCad.Platform.OpenGL;

namespace TarazedCad.UI.Host;

/// <summary>
/// The desktop's <see cref="IPaintDevice"/>: OpenGL 3.3 core. These are the calls <see cref="GlPainter"/> made
/// itself until v159, moved here unchanged and in the same order, so that the painter can also draw through
/// WebGL2 in the browser. A GL context must be current.
/// </summary>
internal sealed class GlPaintDevice : IPaintDevice
{
    private readonly ShaderProgram _program;
    private readonly GpuBuffer _vbo, _ibo;
    private readonly VertexArray _vao;
    private readonly Texture2D _white;
    /// <summary>Image textures, by GL name.</summary>
    private readonly Dictionary<int, Texture2D> _textures = new();
    private bool _disposed;

    /// <param name="vertexSource">The painter's vertex shader.</param>
    /// <param name="fragmentSource">The painter's fragment shader.</param>
    /// <param name="stride">Bytes in one of the painter's vertices.</param>
    public GlPaintDevice(string vertexSource, string fragmentSource, int stride)
    {
        _program = new ShaderProgram(vertexSource, fragmentSource, "ui2d");
        _vbo = new GpuBuffer(GL.ARRAY_BUFFER, GL.STREAM_DRAW);
        _ibo = new GpuBuffer(GL.ELEMENT_ARRAY_BUFFER, GL.STREAM_DRAW);
        _vao = new VertexArray();
        _vbo.Allocate(stride * 4096L);
        // Byte offsets into the painter's vertex: X,Y at 0, U,V at 8, Color at 16 (4 bytes, normalised to 0–1),
        // P0–P3 at 20, R0–R3 at 36.
        _vao.Attribute(0, _vbo, 2, GL.FLOAT, false, stride, 0);
        _vao.Attribute(1, _vbo, 2, GL.FLOAT, false, stride, 8);
        _vao.Attribute(2, _vbo, 4, GL.UNSIGNED_BYTE, true, stride, 16);
        _vao.Attribute(3, _vbo, 4, GL.FLOAT, false, stride, 20);
        _vao.Attribute(4, _vbo, 4, GL.FLOAT, false, stride, 36);
        _vao.SetIndexBuffer(_ibo);
        _ibo.Allocate(8192L * 4);
        VertexArray.Unbind();
        _white = Texture2D.FromRgba8(new byte[] { 255, 255, 255, 255 }, 1, 1);
    }

    public int White => (int)_white.Handle;

    public int CreateImage(int width, int height)
    {
        // Linear filtering, clamped edges, registered under its GL name.
        var t = new Texture2D(width, height, TextureFormat.Rgba8);
        t.SetFilter(GL.LINEAR, GL.LINEAR);
        t.SetWrap(GL.CLAMP_TO_EDGE, GL.CLAMP_TO_EDGE);
        _textures[(int)t.Handle] = t;
        return (int)t.Handle;
    }

    public void ResizeImage(int image, int width, int height) => _textures[image].Resize(width, height);

    public void SetImage(int image, ReadOnlySpan<byte> rgba)
    {
        _textures[image].SetData(rgba);
        GL.BindTexture(GL.TEXTURE_2D, 0);
    }

    public void DeleteImage(int image)
    {
        if (_textures.Remove(image, out var t)) t.Dispose();
    }

    public void FrameState(int framebufferWidth, int framebufferHeight)
    {
        GL.BindFramebuffer(GL.FRAMEBUFFER, 0);
        GL.Viewport(0, 0, framebufferWidth, framebufferHeight);
        GL.Disable(GL.DEPTH_TEST);
        GL.Disable(GL.CULL_FACE);
        GL.Disable(GL.STENCIL_TEST);
        GL.Disable(GL.POLYGON_OFFSET_FILL);
        GL.Disable(GL.MULTISAMPLE);
        GL.Disable(GL.FRAMEBUFFER_SRGB);
        GL.ColorMask(true, true, true, true);
        GL.Enable(GL.BLEND);
        GL.BlendEquation(GL.FUNC_ADD);
        GL.BlendFuncSeparate(GL.ONE, GL.ONE_MINUS_SRC_ALPHA, GL.ONE, GL.ONE_MINUS_SRC_ALPHA);
        GL.Enable(GL.SCISSOR_TEST);
    }

    public void Scissor(int x, int y, int width, int height) => GL.Scissor(x, y, width, height);

    public void Draw(in PaintBatch b, ReadOnlySpan<byte> vertices, ReadOnlySpan<uint> indices)
    {
        GL.Scissor(b.ClipX, b.ClipY, b.ClipWidth, b.ClipHeight);

        _program.Use();
        _program.Set("uHalfInv", 2f / b.FramebufferWidth, 2f / b.FramebufferHeight);
        _program.Set("uAtlas", 0);
        _program.Set("uImage", 1);
        _program.Set("uAtlasMono", 2);
        _program.Set("uAtlasInv", 1f / b.UiAtlasWidth, 1f / b.UiAtlasHeight);
        _program.Set("uAtlasMonoInv", 1f / b.MonoAtlasWidth, 1f / b.MonoAtlasHeight);
        _program.Set("uTextGamma", b.TextGamma);

        // Texture units: 0 UI atlas, 1 image (or the white texture), 2 monospace atlas.
        GL.ActiveTexture(GL.TEXTURE0 + 2);
        GL.BindTexture(GL.TEXTURE_2D, (uint)b.MonoAtlas);
        GL.ActiveTexture(GL.TEXTURE0 + 1);
        GL.BindTexture(GL.TEXTURE_2D, (uint)b.Image);
        GL.ActiveTexture(GL.TEXTURE0);
        GL.BindTexture(GL.TEXTURE_2D, (uint)b.UiAtlas);

        _vao.Bind();
        _vbo.SetData(vertices);
        _ibo.SetData(indices);
        GL.DrawElements(GL.TRIANGLES, indices.Length, GL.UNSIGNED_INT, 0);
    }

    public void EndFrame()
    {
        GL.Disable(GL.SCISSOR_TEST);
        GL.BindVertexArray(0);
        GL.UseProgram(0);
        GL.ActiveTexture(GL.TEXTURE0);
        GL.BindTexture(GL.TEXTURE_2D, 0);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var t in _textures.Values) t.Dispose();
        _textures.Clear();
        _white.Dispose();
        _vao.Dispose(); _vbo.Dispose(); _ibo.Dispose(); _program.Dispose();
    }
}
