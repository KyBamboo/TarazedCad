using System.Buffers.Binary;
using TarazedCad.Imaging;
using TarazedCad.Testing;

/// <summary>The application icon assets (assets/icon, from tools/make_icon.py) that the build embeds.</summary>
public static class IconTests
{
    private static string? IconFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "assets", "icon");
            if (File.Exists(Path.Combine(p, "tarazedcad.ico"))) return p;
        }
        return null;
    }

    [Test]
    public static void IcoHoldsEverySizeWindowsAsksFor()
    {
        var dir = IconFolder();
        if (dir == null && TestData.Skip(nameof(IcoHoldsEverySizeWindowsAsksFor), "assets/icon not found")) return;
        var ico = File.ReadAllBytes(Path.Combine(dir!, "tarazedcad.ico"));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(0)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(2)), "type 1 = icon");
        int count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4));
        var sizes = new List<int>();
        for (int i = 0; i < count; i++)
        {
            var e = ico.AsSpan(6 + 16 * i, 16);
            int w = e[0] == 0 ? 256 : e[0], h = e[1] == 0 ? 256 : e[1];
            Assert.Equal(w, h);
            Assert.Equal(32, BinaryPrimitives.ReadUInt16LittleEndian(e[6..]), "32-bit");
            int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[8..]), off = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[12..]);
            Assert.True(off + len <= ico.Length, "entry inside the file");
            var data = ico.AsSpan(off, len);
            if (w == 256)
            {
                Assert.True(PngCodec.IsPng(data), "256 px entry is PNG");
                var (_, pw, ph) = PngCodec.Decode(data.ToArray());
                Assert.Equal(256, pw); Assert.Equal(256, ph);
            }
            else
            {
                Assert.Equal(40, BinaryPrimitives.ReadInt32LittleEndian(data), "BITMAPINFOHEADER");
                Assert.Equal(w, BinaryPrimitives.ReadInt32LittleEndian(data[4..]));
                Assert.Equal(2 * h, BinaryPrimitives.ReadInt32LittleEndian(data[8..]), "XOR + AND mask height");
                Assert.Equal(40 + 4 * w * h + ((w + 31) / 32) * 4 * h, len, "BGRA rows + mask");
            }
            sizes.Add(w);
        }
        foreach (var s in new[] { 16, 20, 24, 32, 40, 48, 64, 256 }) Assert.True(sizes.Contains(s), $"{s} px present");
    }

    [Test]
    public static void PngSizesAreOpaqueInsideAndClearAtTheCorners()
    {
        var dir = IconFolder();
        if (dir == null && TestData.Skip(nameof(PngSizesAreOpaqueInsideAndClearAtTheCorners), "assets/icon not found")) return;
        foreach (var s in new[] { 16, 32, 48, 64, 128, 256 })
        {
            var (rgba, w, h) = PngCodec.Decode(File.ReadAllBytes(Path.Combine(dir!, $"tarazedcad-{s}.png")));
            Assert.Equal(s, w); Assert.Equal(s, h);
            byte A(int x, int y) => rgba[(y * w + x) * 4 + 3];
            Assert.Equal(255, (int)A(w / 2, h / 2), $"{s}: centre opaque");
            Assert.True(A(0, 0) < 128 && A(w - 1, h - 1) < 128, $"{s}: rounded corners");
        }
    }
}
