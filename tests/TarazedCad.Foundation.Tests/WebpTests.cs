using System.Diagnostics;
using TarazedCad.Imaging;
using TarazedCad.Testing;

/// <summary>
/// WebP decoder against libwebp: each Data/webp/NAME.webp has NAME.ref.png holding Pillow's (libwebp 1.6) RGBA decode.
/// The files come from Data/webp/make_webp_images.py.
/// </summary>
public static class WebpTests
{
    private static string DataFile(string name) => Path.Combine(AppContext.BaseDirectory, "Data", "webp", name);

    private static (byte[] Rgba, int W, int H, byte[] Ref) Load(string name)
    {
        var (rgba, w, h) = WebpCodec.Decode(File.ReadAllBytes(DataFile(name + ".webp")));
        var (refPx, rw, rh) = PngCodec.Decode(File.ReadAllBytes(DataFile(name + ".ref.png")));
        Assert.Equal(rw, w, $"{name}: width");
        Assert.Equal(rh, h, $"{name}: height");
        Assert.Equal(refPx.Length, rgba.Length, $"{name}: buffer size");
        return (rgba, w, h, refPx);
    }

    /// <summary>Mean and max absolute difference over the colour channels, and the number of differing alpha values.</summary>
    private static (double MeanRgb, int MaxRgb, int AlphaDiffs) Compare(byte[] a, byte[] b)
    {
        double sum = 0; int max = 0, alpha = 0, n = 0;
        for (int i = 0; i < a.Length; i++)
        {
            int d = Math.Abs(a[i] - b[i]);
            if (i % 4 == 3) { if (d != 0) alpha++; continue; }
            sum += d; max = Math.Max(max, d); n++;
        }
        return (sum / n, max, alpha);
    }

    private static readonly string[] Lossless =
    {
        "ll_photo", "ll_photo_alpha", "ll_m0", "ll_palette2", "ll_palette4", "ll_palette16", "ll_palette200",
        "ll_sparse_groups", "ll_predictor14",
    };

    private static readonly string[] Lossy =
    {
        "lossy_q20", "lossy_q75", "lossy_q95", "lossy_q75_m0", "lossy_q100_m6", "lossy_simple_filter", "lossy_sharpness",
        "lossy_sharpness2", "lossy_partitions", "lossy_partitions2", "lossy_strong_filter", "lossy_one_segment",
        "lossy_no_filter", "lossy_sharp_yuv", "lossy_smooth", "lossy_skip", "vp8_libvpx", "vp8_libvpx_q0",
    };

    private static readonly string[] LossyAlpha =
    {
        "lossy_alpha", "alpha_raw", "alpha_vp8l_best", "alpha_levels", "alpha_m0_f1", "alpha_m0_f2", "alpha_m0_f3",
        "alpha_m1_f1", "alpha_m1_f2", "alpha_m1_f3", "ext_metadata",
    };

    [Test]
    public static void WebpLosslessMatchesReferenceExactly()
    {
        // Predictor (all modes), cross-colour, subtract-green, colour indexing with 1/2/4/8 pixels per byte, colour cache,
        // meta prefix codes and LZ77 are all used by these files.
        foreach (var name in Lossless)
        {
            var (rgba, _, _, refPx) = Load(name);
            var (mean, max, alpha) = Compare(rgba, refPx);
            Assert.True(max == 0 && alpha == 0, $"{name}: lossless decode differs (max {max}, {alpha} alpha values)");
        }
    }

    [Test]
    public static void WebpLossyMatchesLibwebpBitExactly()
    {
        // Segments, both loop filters with sharpness and deltas (libvpx frame), 1–8 partitions, all intra modes.
        foreach (var name in Lossy)
        {
            var (rgba, _, _, refPx) = Load(name);
            var (mean, max, alpha) = Compare(rgba, refPx);
            Assert.True(max == 0, $"{name}: lossy decode differs from libwebp (mean {mean:F3}, max {max})");
            Assert.Equal(0, alpha, $"{name}: opaque image has non-255 alpha");
        }
    }

    [Test]
    public static void WebpLossyWithAlphaMatchesLibwebp()
    {
        // ALPH chunk: raw and VP8L-compressed, no/horizontal/vertical/gradient filter, level pre-processing flag.
        foreach (var name in LossyAlpha)
        {
            var (rgba, _, _, refPx) = Load(name);
            var (mean, max, alpha) = Compare(rgba, refPx);
            Assert.Equal(0, alpha, $"{name}: {alpha} alpha values differ");
            Assert.True(max == 0, $"{name}: colour differs from libwebp (mean {mean:F3}, max {max})");
        }
    }

    [Test]
    public static void WebpAnimationDecodesFirstFrameOnTransparentCanvas()
    {
        foreach (var name in new[] { "anim_pillow", "anim_offset" })
        {
            var (rgba, w, h, refPx) = Load(name);
            Assert.Equal(48, w); Assert.Equal(40, h);
            var (mean, max, alpha) = Compare(rgba, refPx);
            Assert.True(max == 0 && alpha == 0, $"{name}: first frame differs (mean {mean:F3}, max {max}, {alpha} alpha values)");
        }
        // The hand-made file puts a 30×20 first frame at (6, 4): everything around it stays transparent black.
        var (px, cw, _) = WebpCodec.Decode(File.ReadAllBytes(DataFile("anim_offset.webp")));
        Assert.Equal(0, (int)px[(2 * cw + 2) * 4 + 3]);
        Assert.Equal(0, (int)px[(30 * cw + 40) * 4 + 3]);
        Assert.True(px[(10 * cw + 20) * 4 + 3] > 0, "frame content missing at its offset");
    }

    [Test]
    public static void WebpSignatureDetection()
    {
        var webp = File.ReadAllBytes(DataFile("ll_palette2.webp"));
        Assert.True(WebpCodec.IsWebp(webp));
        Assert.False(WebpCodec.IsWebp(webp.AsSpan(0, 11)));
        var png = PngCodec.Encode(new byte[4 * 4], 2, 2);
        Assert.False(WebpCodec.IsWebp(png));
        Assert.Throws<InvalidDataException>(() => WebpCodec.Decode(png));
        var riffWave = (byte[])webp.Clone();
        "WAVE"u8.CopyTo(riffWave.AsSpan(8));
        Assert.False(WebpCodec.IsWebp(riffWave));
        Assert.Throws<InvalidDataException>(() => WebpCodec.Decode(riffWave));
    }

    /// <summary>Decodes, accepting success or a deliberate InvalidDataException (not a wrapped out-of-range access).</summary>
    private static void DecodeOrReject(byte[] data, string what)
    {
        var sw = Stopwatch.StartNew();
        try { WebpCodec.Decode(data); }
        catch (InvalidDataException e)
        {
            Assert.Null(e.InnerException, $"{what}: out-of-range access ({e.InnerException?.GetType().Name}: {e.InnerException?.Message})");
        }
        catch (Exception e) { Assert.Fail($"{what}: {e.GetType().Name}: {e.Message}"); }
        Assert.True(sw.ElapsedMilliseconds < 2000, $"{what}: took {sw.ElapsedMilliseconds} ms");
    }

    [Test]
    public static void WebpMalformedInputIsRejected()
    {
        var rnd = new Random(1234);
        var names = Lossless.Concat(Lossy).Concat(LossyAlpha).Append("anim_pillow").Append("anim_offset");
        foreach (var name in names)
        {
            var good = File.ReadAllBytes(DataFile(name + ".webp"));
            // Truncation anywhere (the RIFF size then exceeds the file) and with a consistent RIFF size.
            for (int len = 0; len < good.Length; len += Math.Max(1, good.Length / 40))
            {
                var cut = good.AsSpan(0, len).ToArray();
                Assert.Throws<InvalidDataException>(() => WebpCodec.Decode(cut), $"{name}: truncated to {len} bytes");
                if (len >= 12)
                {
                    BitConverter.TryWriteBytes(cut.AsSpan(4), len - 8);
                    DecodeOrReject(cut, $"{name}: truncated to {len} bytes, RIFF size patched");
                }
            }
            // Random corruption of the bitstreams.
            for (int trial = 0; trial < 60; trial++)
            {
                var bad = (byte[])good.Clone();
                int flips = 1 + rnd.Next(4);
                for (int k = 0; k < flips; k++)
                {
                    int at = 12 + rnd.Next(bad.Length - 12);
                    bad[at] = trial % 3 == 0 ? (byte)rnd.Next(256) : (byte)(bad[at] ^ (1 << rnd.Next(8)));
                }
                DecodeOrReject(bad, $"{name}: corruption trial {trial}");
            }
        }
        // Structural errors: frame outside the canvas, canvas size different from the bitstream's.
        var anim = File.ReadAllBytes(DataFile("anim_offset.webp"));
        anim[52] = 12; // ANMF x offset 24: 24 + 30 > 48
        Assert.Throws<InvalidDataException>(() => WebpCodec.Decode(anim));
        var ext = File.ReadAllBytes(DataFile("lossy_alpha.webp"));
        ext[24]++; // VP8X canvas width
        Assert.Throws<InvalidDataException>(() => WebpCodec.Decode(ext));
        // Hostile header values.
        var file = File.ReadAllBytes(DataFile("lossy_alpha.webp"));
        foreach (var (offset, value) in new[] { (4, 0xffffffffu), (4, 3u), (16, 0xfffffff0u), (16, 9u), (24, 0xffffffffu) })
        {
            var bad = (byte[])file.Clone();
            BitConverter.TryWriteBytes(bad.AsSpan(offset), value);
            DecodeOrReject(bad, $"header field at {offset} = {value:x}");
        }
        Assert.Throws<InvalidDataException>(() => WebpCodec.Decode("RIFF\x04\0\0\0WEBP"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => WebpCodec.Decode("RIFF\x0c\0\0\0WEBPVP8L\0\0\0\0"u8.ToArray()));
    }

    [Test]
    public static void WebpDecodesFourMegapixelsQuickly()
    {
        // Target: a 2048×2048 image in about a second (measured ≈0.15–0.25 s for photo-like 2048² lossy, lossy+alpha and
        // lossless files). Large files would bloat the repo, so this decodes the small test files until 2048² pixels are done;
        // per-file overhead makes it pessimistic. The bound is loose because test machines are shared.
        var files = new[] { "lossy_q75", "lossy_q95", "lossy_partitions", "alpha_vp8l_best", "ll_photo", "ll_photo_alpha", "anim_pillow" }
            .Select(n => File.ReadAllBytes(DataFile(n + ".webp"))).ToArray();
        foreach (var f in files) WebpCodec.Decode(f); // JIT
        long pixels = 0;
        var sw = Stopwatch.StartNew();
        while (pixels < 2048 * 2048)
            foreach (var f in files) { var (_, w, h) = WebpCodec.Decode(f); pixels += w * h; }
        Assert.True(sw.Elapsed.TotalSeconds < 3, $"{pixels / 1e6:F1} Mpixel took {sw.Elapsed.TotalSeconds:F2} s");
    }
}
