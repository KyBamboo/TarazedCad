using TarazedCad.Imaging;
using TarazedCad.Platform.OpenGL;

namespace TarazedCad.Platform.Graphics;

/// <summary>Reads rendered pixels back from GL (window back buffer or an offscreen framebuffer).</summary>
public static unsafe class Screenshot
{
    /// <summary>
    /// Reads the default framebuffer's back buffer (call after rendering, before SwapBuffers) as 8-bit RGBA with
    /// row 0 at the top. Alpha is forced to 255 because window back buffers have undefined/premultiplied alpha.
    /// </summary>
    public static byte[] CaptureRgba(int fbWidth, int fbHeight)
    {
        int prevRead = GL.GetInteger(GL.READ_FRAMEBUFFER_BINDING);
        GL.BindFramebuffer(GL.READ_FRAMEBUFFER, 0);
        GL.ReadBuffer(GL.BACK);
        var px = ReadBoundFramebuffer(0, 0, fbWidth, fbHeight);
        GL.BindFramebuffer(GL.READ_FRAMEBUFFER, (uint)prevRead);
        for (int i = 3; i < px.Length; i += 4) px[i] = 255;
        return px;
    }

    /// <summary>Captures the back buffer as a Foundation <see cref="Image"/> (linear float).</summary>
    public static Image Capture(int fbWidth, int fbHeight) => Image.FromSrgb8(CaptureRgba(fbWidth, fbHeight), fbWidth, fbHeight);

    /// <summary>Captures the back buffer and encodes it as PNG bytes.</summary>
    public static byte[] CapturePng(int fbWidth, int fbHeight) => PngCodec.Encode(CaptureRgba(fbWidth, fbHeight), fbWidth, fbHeight);

    /// <summary>Captures the back buffer and writes a PNG file (creating the directory if needed).</summary>
    public static void SavePng(string path, int fbWidth, int fbHeight)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, CapturePng(fbWidth, fbHeight));
    }

    /// <summary>
    /// glReadPixels of the currently bound READ framebuffer region as RGBA8, flipped so row 0 is the top.
    /// </summary>
    public static byte[] ReadBoundFramebuffer(int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0) return Array.Empty<byte>();
        var raw = new byte[width * height * 4];
        GL.PixelStorei(GL.PACK_ALIGNMENT, 1);
        fixed (byte* p = raw) GL.ReadPixels(x, y, width, height, GL.RGBA, GL.UNSIGNED_BYTE, p);
        GL.PixelStorei(GL.PACK_ALIGNMENT, 4);
        int stride = width * 4;
        var flipped = new byte[raw.Length];
        for (int row = 0; row < height; row++)
            Buffer.BlockCopy(raw, row * stride, flipped, (height - 1 - row) * stride, stride);
        return flipped;
    }
}
