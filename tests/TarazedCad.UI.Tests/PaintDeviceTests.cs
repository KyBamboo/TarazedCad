using TarazedCad.Platform.Graphics;
using TarazedCad.Platform.Text;
using TarazedCad.Testing;
using TarazedCad.Text;
using TarazedCad.UI.Host;
using TarazedCad.UI.Toolkit;

/// <summary>
/// The 2D painter and the device it draws through (v159: <see cref="IPaintDevice"/>, so that the same painter
/// draws through OpenGL on the desktop and WebGL2 in the browser). Here the device is one that only writes down
/// what it is asked, with no graphics card: what is checked is what the painter hands over.
///   a frame of shapes and text is one batch, with the frame's size, the whole frame as its clip, the two font
///   atlases' textures and the white texture as its image;
///   a clip rectangle starts a new batch that carries that rectangle, counted from the bottom as GL counts;
///   an image is uploaded once at its size and starts a batch of its own, drawn with that image;
///   text put the glyphs it needed into the atlas's texture before the batch that uses them.
/// </summary>
public static class PaintDeviceTests
{
    private sealed class Written : IPaintDevice
    {
        public readonly List<(PaintBatch Batch, int Vertices, int Indices)> Draws = new();
        public readonly List<string> Said = new();
        private int _next = 100;
        public int White => 7;
        public int CreateImage(int width, int height) { Said.Add($"image {width}x{height}"); return _next++; }
        public void ResizeImage(int image, int width, int height) => Said.Add($"resize {image} {width}x{height}");
        public void SetImage(int image, ReadOnlySpan<byte> rgba) => Said.Add($"set {image} {rgba.Length}");
        public void DeleteImage(int image) => Said.Add($"delete {image}");
        public void FrameState(int framebufferWidth, int framebufferHeight) { }
        public void Scissor(int x, int y, int width, int height) { }
        public void Draw(in PaintBatch batch, ReadOnlySpan<byte> vertices, ReadOnlySpan<uint> indices)
        {
            Assert.True(vertices.Length % GlPainter.VertexStride == 0, "whole vertices");
            Assert.True(indices.Length % 3 == 0, "whole triangles");
            foreach (uint i in indices) Assert.True(i < vertices.Length / GlPainter.VertexStride, "an index inside the batch");
            Draws.Add((batch, vertices.Length / GlPainter.VertexStride, indices.Length));
            Said.Add("draw");
        }
        public void EndFrame() => Said.Add("end");
        public void Dispose() => Said.Add("disposed");
    }

    private sealed class AtlasWritten : IAtlasTexture
    {
        private readonly List<string> _said;
        public AtlasWritten(int handle, List<string> said) { Handle = handle; _said = said; }
        public int Handle { get; }
        public void Resize(int width, int height) => _said.Add($"atlas {Handle} resize");
        public void SetAll(ReadOnlySpan<byte> pixels) => _said.Add($"atlas {Handle} all");
        public void SetRows(int y0, int rows, ReadOnlySpan<byte> pixels) => _said.Add($"atlas {Handle} rows");
        public void Dispose() { }
    }

    [Test]
    public static void ThePainterHandsItsBatchesToTheDevice()
    {
        var font = FontLocator.LoadUiFont();
        if (font == null) { Assert.Skip("no TrueType font on this machine"); return; }
        var device = new Written();
        using var painter = new GlPainter(device,
            new FontAtlas(font, makeTexture: (w, h) => new AtlasWritten(1, device.Said)),
            new FontAtlas(font, makeTexture: (w, h) => new AtlasWritten(2, device.Said)), ownsAtlases: true);
        device.Said.Clear();

        painter.Begin(800, 600, 1f);
        painter.FillRect(new Rect(10, 10, 100, 50), new Col(255, 0, 0));
        painter.Text("Tarazed", 20, 20, new Col(0, 0, 0));
        painter.PushClip(new Rect(100, 100, 200, 150));
        painter.FillRect(new Rect(0, 0, 800, 600), new Col(0, 255, 0));
        painter.PopClip();
        int image = painter.UpdateTexture(0, new byte[4 * 4 * 4], 4, 4);
        painter.Image(image, new Rect(300, 300, 40, 40), 0, 0, 1, 1, Col.White);
        painter.End();

        Assert.Equal(3, device.Draws.Count, "three batches: the frame, the clipped part, the image");
        var (first, vertices, indices) = device.Draws[0];
        Assert.Equal((800, 600), (first.FramebufferWidth, first.FramebufferHeight));
        Assert.Equal((0, 0, 800, 600), (first.ClipX, first.ClipY, first.ClipWidth, first.ClipHeight), "the whole frame");
        Assert.Equal((1, 7, 2), (first.UiAtlas, first.Image, first.MonoAtlas), "the atlases' textures, and white for no image");
        Assert.True(vertices >= 4 + 7 * 4 && indices >= 6 + 7 * 6, "a rectangle and seven letters");
        var clipped = device.Draws[1].Batch;
        // 100..300 across, 100..250 down from the top: from the bottom that is 350 up.
        Assert.Equal((100, 350, 200, 150), (clipped.ClipX, clipped.ClipY, clipped.ClipWidth, clipped.ClipHeight), "the clip, counted from the bottom");
        Assert.Equal(100, device.Draws[2].Batch.Image, "the image's own batch");
        Assert.True(device.Said.Contains("image 4x4") && device.Said.Contains("set 100 64"), "the image made and filled once");
        int glyphs = device.Said.FindIndex(s => s.StartsWith("atlas 1 ", StringComparison.Ordinal)), drawn = device.Said.IndexOf("draw");
        Assert.True(glyphs >= 0 && glyphs < drawn, "the glyphs are in the atlas's texture before the batch that draws them");
        Assert.Equal("end", device.Said[^1]);

        painter.DeleteTexture(image);
        Assert.True(device.Said.Contains("delete 100"));
    }
}
