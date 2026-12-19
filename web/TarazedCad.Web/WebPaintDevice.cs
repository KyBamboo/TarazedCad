using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using TarazedCad.Platform.Graphics;
using TarazedCad.UI.Host;

namespace TarazedCad.Web;

/// <summary>
/// The browser's <see cref="IPaintDevice"/>: what the desktop's 2D painter asks of a graphics card, done with
/// WebGL2 in gpu.js. The painter itself (shapes, text, batching) is the desktop's, unchanged; this is only where
/// its batches go. One batch is one crossing into JavaScript.
/// </summary>
public sealed partial class WebPaintDevice : IPaintDevice
{
    private const string Module = "tarazed-gpu";
    private readonly double[] _numbers = new double[13];

    /// <summary>Batches drawn since this was last set to 0 (each one a crossing into JavaScript).</summary>
    public int Draws { get; set; }
    /// <summary>Texture uploads since this was last set to 0.</summary>
    public int Uploads { get; set; }

    public WebPaintDevice()
    {
        var (vertex, fragment) = GlPainter.ShaderSources;
        // The painter's shaders come without their first line (the desktop puts "#version 330 core" before them);
        // here it is WebGL2's, and nothing else in them needs changing.
        White = JsInit(WebGlGpu.EsHeader + vertex, WebGlGpu.EsHeader + fragment, GlPainter.VertexStride);
    }

    public int White { get; }

    public int CreateImage(int width, int height)
    {
        int id = JsCreateTexture(width, height, false, true);
        _sizes[id] = (width, height);
        return id;
    }

    private readonly Dictionary<int, (int Width, int Height)> _sizes = new();

    public void ResizeImage(int image, int width, int height)
    {
        JsResizeTexture(image, width, height, false);
        _sizes[image] = (width, height);
    }

    public void SetImage(int image, ReadOnlySpan<byte> rgba)
    {
        var (w, h) = _sizes[image];
        Uploads++;
        JsSetRows(image, 0, w, h, false, Writable(rgba));
    }

    public void DeleteImage(int image)
    {
        if (_sizes.Remove(image)) JsDeleteTexture(image);
    }

    public void FrameState(int framebufferWidth, int framebufferHeight) => JsFrameState(framebufferWidth, framebufferHeight);

    public void Scissor(int x, int y, int width, int height)
    {
        // Nothing to do: every batch carries its own clip rectangle (PaintBatch), and nothing else in the browser
        // draws between the painter's batches. Leaving it out saves a crossing for every clip the UI pushes.
    }

    public void Draw(in PaintBatch b, ReadOnlySpan<byte> vertices, ReadOnlySpan<uint> indices)
    {
        var n = _numbers;
        n[0] = b.FramebufferWidth; n[1] = b.FramebufferHeight;
        n[2] = b.ClipX; n[3] = b.ClipY; n[4] = b.ClipWidth; n[5] = b.ClipHeight;
        n[6] = b.UiAtlas; n[7] = b.Image; n[8] = b.MonoAtlas;
        n[9] = b.UiAtlasWidth; n[10] = b.UiAtlasHeight; n[11] = b.MonoAtlasWidth; n[12] = b.MonoAtlasHeight;
        Draws++;
        JsDraw(n, b.TextGamma, Writable(vertices), Writable(MemoryMarshal.AsBytes(indices)), indices.Length);
    }

    public void EndFrame() => JsEnd();

    public void Dispose() { }

    /// <summary>A font atlas's texture here: one channel, read texel by texel.</summary>
    public IAtlasTexture CreateAtlasTexture(int width, int height) => new AtlasTexture(this, width, height);

    private sealed class AtlasTexture : IAtlasTexture
    {
        private readonly WebPaintDevice _device;
        private int _width, _height;

        public AtlasTexture(WebPaintDevice device, int width, int height)
        {
            _device = device; _width = width; _height = height;
            Handle = JsCreateTexture(width, height, true, false);
        }

        public int Handle { get; }
        public void Resize(int width, int height) { _width = width; _height = height; JsResizeTexture(Handle, width, height, true); }
        public void SetAll(ReadOnlySpan<byte> pixels) { _device.Uploads++; JsSetRows(Handle, 0, _width, _height, true, Writable(pixels)); }
        public void SetRows(int y0, int rows, ReadOnlySpan<byte> pixels) { _device.Uploads++; JsSetRows(Handle, y0, _width, rows, true, Writable(pixels)); }
        public void Dispose() => JsDeleteTexture(Handle);
    }

    // The interop takes a Span; these are only read on the other side.
    private static Span<byte> Writable(ReadOnlySpan<byte> s) => MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(s), s.Length);

    [JSImport("paintInit", Module)] private static partial int JsInit(string vertexSource, string fragmentSource, int stride);
    [JSImport("paintCreateTexture", Module)] private static partial int JsCreateTexture(int width, int height, bool oneChannel, bool smooth);
    [JSImport("paintResizeTexture", Module)] private static partial void JsResizeTexture(int id, int width, int height, bool oneChannel);
    [JSImport("paintSetRows", Module)] private static partial void JsSetRows(int id, int y0, int width, int rows, bool oneChannel, [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels);
    [JSImport("deleteTexture", Module)] private static partial void JsDeleteTexture(int id);
    [JSImport("paintFrameState", Module)] private static partial void JsFrameState(int width, int height);
    [JSImport("paintDraw", Module)] private static partial void JsDraw([JSMarshalAs<JSType.MemoryView>] Span<double> numbers, float gamma, [JSMarshalAs<JSType.MemoryView>] Span<byte> vertices, [JSMarshalAs<JSType.MemoryView>] Span<byte> indices, int indexCount);
    [JSImport("paintEnd", Module)] private static partial void JsEnd();
}
