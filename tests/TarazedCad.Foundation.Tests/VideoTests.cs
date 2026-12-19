using System.Buffers.Binary;
using TarazedCad.Imaging;
using TarazedCad.Imaging.Video;
using TarazedCad.Testing;

/// <summary>JPEG encoder, MJPEG AVI, GIF and image-sequence writers used by the animation export.</summary>
public static class VideoTests
{
    // ---------------- helpers ----------------

    /// <summary>Test picture: smooth gradients (render backdrop), a saturated disc, hard edges and fine noise.</summary>
    private static byte[] Picture(int w, int h, int seed = 1)
    {
        var rgba = new byte[w * h * 4];
        var rnd = new Random(seed);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                double u = x / (double)Math.Max(1, w - 1), v = y / (double)Math.Max(1, h - 1);
                double r = 40 + 170 * u, g = 60 + 120 * v, b = 200 - 120 * u * v;
                double dx = x - w * 0.62, dy = y - h * 0.45;
                if (dx * dx + dy * dy < (w * 0.18) * (w * 0.18)) { r = 220; g = 150; b = 30; }
                if (x > w * 0.15 && x < w * 0.3 && y > h * 0.2 && y < h * 0.8) { r = g = b = (x / 2 + y / 2) % 2 == 0 ? 20 : 235; }
                int n = rnd.Next(-6, 7);
                rgba[i] = (byte)Math.Clamp(r + n, 0, 255); rgba[i + 1] = (byte)Math.Clamp(g + n, 0, 255); rgba[i + 2] = (byte)Math.Clamp(b + n, 0, 255); rgba[i + 3] = 255;
            }
        return rgba;
    }

    /// <summary>Soft shaded gradient with mild colour (what most of a product render is).</summary>
    private static byte[] Smooth(int w, int h)
    {
        var rgba = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                double t = (x + 2.0 * y) / (w + 2.0 * h);
                rgba[i] = (byte)(90 + 80 * t); rgba[i + 1] = (byte)(95 + 75 * t); rgba[i + 2] = (byte)(110 + 60 * t); rgba[i + 3] = 255;
            }
        return rgba;
    }

    private static double Psnr(byte[] a, byte[] b, int w, int h)
    {
        double se = 0;
        for (int i = 0; i < w * h; i++)
            for (int c = 0; c < 3; c++) { double d = a[4 * i + c] - b[4 * i + c]; se += d * d; }
        double mse = se / (w * h * 3);
        return mse <= 1e-12 ? 99 : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    private static byte[] Solid(int w, int h, byte r, byte g, byte b)
    {
        var p = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++) { p[4 * i] = r; p[4 * i + 1] = g; p[4 * i + 2] = b; p[4 * i + 3] = 255; }
        return p;
    }

    // ---------------- JPEG ----------------

    [Test]
    public static void JpegRoundTripPsnrRisesWithQuality()
    {
        const int w = 97, h = 61; // not multiples of 8 or 16: partial MCUs on both edges
        var img = Picture(w, h);
        foreach (var sub in new[] { JpegSubsampling.Yuv420, JpegSubsampling.Yuv444, JpegSubsampling.Yuv422 })
        {
            double prevPsnr = 0; long prevSize = 0;
            foreach (var q in new[] { 10, 50, 75, 90, 95, 100 })
            {
                var jpg = JpegEncoder.Encode(img, w, h, q, sub);
                var (rgba, dw, dh) = JpegCodec.Decode(jpg);
                Assert.Equal(w, dw); Assert.Equal(h, dh);
                Assert.Equal((w, h), JpegEncoder.ReadSize(jpg)!.Value);
                var p = Psnr(img, rgba, w, h);
                // About 1 dB under what this encoder and libjpeg (Pillow, same quality and subsampling) both give for this
                // picture — they agree within 0.1 dB. The 1-pixel checkerboard and the noise keep 4:2:0 low.
                double min = (sub, q) switch
                {
                    (JpegSubsampling.Yuv420, 10) => 21.3, (JpegSubsampling.Yuv420, 50) => 25.4, (JpegSubsampling.Yuv420, 75) => 27,
                    (JpegSubsampling.Yuv420, 90) => 28.5, (JpegSubsampling.Yuv420, 95) => 29.2, (JpegSubsampling.Yuv420, _) => 29.5,
                    (JpegSubsampling.Yuv422, 10) => 21.8, (JpegSubsampling.Yuv422, 50) => 26.4, (JpegSubsampling.Yuv422, 75) => 28.3,
                    (JpegSubsampling.Yuv422, 90) => 30.4, (JpegSubsampling.Yuv422, 95) => 31.2, (JpegSubsampling.Yuv422, _) => 31.9,
                    (_, 10) => 22.6, (_, 50) => 27.6, (_, 75) => 30.4, (_, 90) => 35, (_, 95) => 39, _ => 50,
                };
                Assert.True(p >= min, $"{sub} q{q}: PSNR {p:F2} dB < {min} dB");
                Assert.True(p > prevPsnr - 0.05, $"{sub} q{q}: PSNR {p:F2} not above q-lower {prevPsnr:F2}");
                Assert.True(jpg.Length > prevSize, $"{sub} q{q}: {jpg.Length} bytes not above the lower quality's {prevSize}");
                prevPsnr = p; prevSize = jpg.Length;
            }
        }
        // Full-resolution colour keeps more of the coloured edges than 4:2:0 at the same quality.
        var p420 = Psnr(img, JpegCodec.Decode(JpegEncoder.Encode(img, w, h, 95, JpegSubsampling.Yuv420)).Rgba, w, h);
        var p444 = Psnr(img, JpegCodec.Decode(JpegEncoder.Encode(img, w, h, 95, JpegSubsampling.Yuv444)).Rgba, w, h);
        Assert.True(p444 > p420 + 1, $"4:4:4 {p444:F2} dB vs 4:2:0 {p420:F2} dB");
    }

    [Test]
    public static void JpegOddAndTinySizesDecode()
    {
        foreach (var (w, h) in new[] { (1, 1), (2, 1), (7, 9), (17, 3), (33, 31), (16, 16), (8, 24) })
            foreach (var sub in new[] { JpegSubsampling.Yuv420, JpegSubsampling.Yuv444 })
            {
                var img = Solid(w, h, 200, 90, 40);
                var (rgba, dw, dh) = JpegCodec.Decode(JpegEncoder.Encode(img, w, h, 90, sub));
                Assert.Equal((w, h), (dw, dh));
                for (int i = 0; i < w * h; i++)
                {
                    Assert.Near(200, rgba[4 * i], 3, $"{w}x{h} {sub} R"); Assert.Near(90, rgba[4 * i + 1], 3, $"{w}x{h} {sub} G"); Assert.Near(40, rgba[4 * i + 2], 3, $"{w}x{h} {sub} B");
                }
                var pic = Smooth(w, h);
                var p = Psnr(pic, JpegCodec.Decode(JpegEncoder.Encode(pic, w, h, 95, sub)).Rgba, w, h);
                Assert.True(p > 36, $"{w}x{h} {sub}: PSNR {p:F1}");
            }
    }

    [Test]
    public static void JpegNoiseExercisesEveryCodeLength()
    {
        // White noise at quality 100 produces large AC coefficients (categories up to 10) and long zero runs never occur:
        // checks the Huffman tables and the 0xFF stuffing end to end.
        const int w = 64, h = 48;
        var rnd = new Random(5);
        var img = new byte[w * h * 4];
        rnd.NextBytes(img);
        for (int i = 3; i < img.Length; i += 4) img[i] = 255;
        // Colour noise at 4:4:4; grey noise at 4:2:0 (subsampling would rightly average away colour noise).
        var grey = (byte[])img.Clone();
        for (int i = 0; i < w * h; i++) grey[4 * i + 1] = grey[4 * i + 2] = grey[4 * i];
        foreach (var (sub, pic) in new[] { (JpegSubsampling.Yuv444, img), (JpegSubsampling.Yuv420, grey) })
        {
            var jpg = JpegEncoder.Encode(pic, w, h, 100, sub);
            var (rgba, _, _) = JpegCodec.Decode(jpg);
            var p = Psnr(pic, rgba, w, h);
            Assert.True(p > 38, $"{sub}: noise PSNR {p:F1}");
        }
        // Black/white checkerboard: extreme coefficients and many 0xFF bytes in the entropy data.
        var cb = new byte[w * h * 4];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { byte v = (byte)(((x + y) & 1) == 0 ? 0 : 255); int i = (y * w + x) * 4; cb[i] = cb[i + 1] = cb[i + 2] = v; cb[i + 3] = 255; }
        var p2 = Psnr(cb, JpegCodec.Decode(JpegEncoder.Encode(cb, w, h, 100, JpegSubsampling.Yuv444)).Rgba, w, h);
        Assert.True(p2 > 35, $"checkerboard PSNR {p2:F1}");
    }

    [Test]
    public static void JpegQuantTablesFollowTheIjgScale()
    {
        Assert.Equal(16, JpegEncoder.QuantTable(50, false)[0]);
        Assert.Equal(17, JpegEncoder.QuantTable(50, true)[0]);
        Assert.True(JpegEncoder.QuantTable(100, false).All(q => q == 1));
        Assert.Equal(255, JpegEncoder.QuantTable(1, false)[63]);
        Assert.Equal(8, JpegEncoder.QuantTable(75, false)[0]); // (16·50 + 50) / 100
    }

    // ---------------- AVI ----------------

    private static byte[] FrameColour(int w, int h, int i) => Solid(w, h, (byte)(30 * i % 256), (byte)(255 - 25 * i % 256), (byte)(90 + 40 * i % 166));

    [Test]
    public static void AviHeadersIndexAndFramesParseBack()
    {
        const int w = 32, h = 24, n = 7;
        using var ms = new MemoryStream();
        using (var avi = AviMjpegWriter.Create(ms, w, h, 30000 / 1001.0, 90))
        {
            for (int i = 0; i < n; i++) avi.WriteFrame(FrameColour(w, h, i));
            Assert.Equal(n, avi.FrameCount);
            avi.Finish();
            Assert.Equal(1, avi.RiffCount);
        }
        var bytes = ms.ToArray();
        // RIFF size = file - 8, and every chunk nests inside its parent (the reader checks it).
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal((uint)(bytes.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        var info = AviInfo.Read(new MemoryStream(bytes));
        Assert.Equal(1, info.Riffs.Count);
        Assert.Equal("vids", info.StreamType); Assert.Equal("MJPG", info.Handler); Assert.Equal("MJPG", info.Compression);
        Assert.Equal((uint)w, info.Width); Assert.Equal((uint)h, info.Height); Assert.Equal(w, info.BitmapWidth); Assert.Equal(h, info.BitmapHeight);
        Assert.Equal(24, info.BitCount);
        Assert.Equal(1u, info.Streams);
        Assert.Equal(30000u, info.Rate); Assert.Equal(1001u, info.Scale);
        Assert.Equal(33367u, info.MicroSecPerFrame);
        Assert.Near(29.97, info.FramesPerSecond, 0.001);
        Assert.Equal((uint)n, info.Length); Assert.Equal((uint)n, info.TotalFramesMain); Assert.Equal((uint)n, info.TotalFramesOdml!.Value);
        Assert.True((info.Flags & 0x10) != 0, "AVIF_HASINDEX");
        Assert.Equal("TarazedCad", info.Software);
        Assert.Equal(n, info.Frames.Count);
        Assert.True(info.SuggestedBufferSize >= info.Frames.Max(f => f.Size));
        // idx1: one key-frame entry per frame, offsets relative to the 'movi' four-cc pointing at the '00dc' headers.
        Assert.Equal(n, info.Idx1.Count);
        for (int i = 0; i < n; i++)
        {
            var e = info.Idx1[i];
            Assert.Equal("00dc", e.ChunkId);
            Assert.Equal(0x10u, e.Flags);
            long hdr = info.FirstMoviFourcc + e.Offset;
            Assert.Equal("00dc", System.Text.Encoding.ASCII.GetString(bytes, (int)hdr, 4));
            Assert.Equal(e.Size, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)hdr + 4)));
            Assert.Equal(info.Frames[i].Offset, hdr + 8);
        }
        // OpenDML: one super-index entry pointing at the segment's ix00, which indexes every frame.
        Assert.Equal(1, info.SuperIndex.Count);
        Assert.Equal((uint)n, info.SuperIndex[0].Duration);
        Assert.Equal("ix00", System.Text.Encoding.ASCII.GetString(bytes, (int)info.SuperIndex[0].Offset, 4));
        Assert.Equal(info.SuperIndex[0].Size, 8 + BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)info.SuperIndex[0].Offset + 4)));
        var ix = info.StdIndexes.Single();
        Assert.Equal("00dc", ix.ChunkId);
        Assert.Equal(n, ix.Entries.Count);
        for (int i = 0; i < n; i++)
        {
            Assert.Equal(info.Frames[i].Offset, (long)ix.BaseOffset + ix.Entries[i].Offset);
            Assert.Equal((uint)info.Frames[i].Size, ix.Entries[i].Size & 0x7FFFFFFF);
            Assert.Equal(0u, ix.Entries[i].Size & 0x80000000, "key frame");
        }
        // Frames decode to what was written, in order.
        var rs = new MemoryStream(bytes);
        for (int i = 0; i < n; i++)
        {
            var (rgba, dw, dh) = JpegCodec.Decode(info.ReadFrame(rs, i));
            Assert.Equal((w, h), (dw, dh));
            var want = FrameColour(w, h, i);
            Assert.True(Psnr(want, rgba, w, h) > 35, $"frame {i}");
        }
    }

    [Test]
    public static void AviSplitsIntoOpenDmlSegments()
    {
        const int w = 64, h = 48, n = 23;
        var rnd = new Random(9);
        var frames = new List<byte[]>();
        for (int i = 0; i < n; i++) { var f = new byte[w * h * 4]; rnd.NextBytes(f); frames.Add(f); }
        using var ms = new MemoryStream();
        int riffs;
        using (var avi = AviMjpegWriter.Create(ms, w, h, 25, 100, JpegSubsampling.Yuv444, maxRiffSize: 64 * 1024))
        {
            foreach (var f in frames) avi.WriteFrame(f);
            avi.Finish();
            riffs = avi.RiffCount;
        }
        var bytes = ms.ToArray();
        var info = AviInfo.Read(new MemoryStream(bytes));
        Assert.True(riffs >= 3, $"expected several RIFF segments, got {riffs}");
        Assert.Equal(riffs, info.Riffs.Count);
        Assert.Equal("AVI ", info.Riffs[0].Type);
        Assert.True(info.Riffs.Skip(1).All(r => r.Type == "AVIX"));
        Assert.True(info.Riffs.All(r => r.Size + 8 <= 64 * 1024 + 70 * 1024), "segments stay near the limit");
        Assert.Equal(info.Riffs[^1].Offset + 8 + info.Riffs[^1].Size, bytes.Length);
        Assert.Equal(n, info.Frames.Count);
        Assert.Equal((uint)n, info.Length);
        Assert.Equal((uint)n, info.TotalFramesOdml!.Value);
        // AVI 1.0 view: the first segment's frames only.
        Assert.True(info.TotalFramesMain < n && info.TotalFramesMain > 0);
        Assert.Equal((int)info.TotalFramesMain, info.Idx1.Count);
        // OpenDML view: every segment has its ix00, together covering every frame in order.
        Assert.Equal(riffs, info.SuperIndex.Count);
        Assert.Equal((uint)n, (uint)info.SuperIndex.Sum(e => e.Duration));
        var all = info.StdIndexes.SelectMany(ix => ix.Entries.Select(e => ((long)ix.BaseOffset + e.Offset, (int)(e.Size & 0x7FFFFFFF)))).ToList();
        Assert.True(info.Frames.SequenceEqual(all), "ix00 entries = frames in file order");
        for (int k = 0; k < riffs; k++) Assert.Equal("ix00", System.Text.Encoding.ASCII.GetString(bytes, (int)info.SuperIndex[k].Offset, 4));
        var rs = new MemoryStream(bytes);
        for (int i = 0; i < n; i += 5)
            Assert.True(Psnr(frames[i], JpegCodec.Decode(info.ReadFrame(rs, i)).Rgba, w, h) > 38, $"frame {i}");
    }

    [Test]
    public static void AviFileRoundTripAndCancelledRenderStaysValid()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad-video-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, "sub", "spin.avi");
            using (var w = FrameWriters.Create(path, 32, 24, 24, new FrameWriterOptions { Quality = 80 }))
            {
                Assert.True(w is AviMjpegWriter);
                w.WriteFrame(FrameColour(32, 24, 1));
                w.WriteFrame(FrameColour(32, 24, 2));
                // Disposed without Finish (a cancelled render): still a complete file.
            }
            var info = AviInfo.Read(path);
            Assert.Equal(2, info.Frames.Count);
            Assert.Equal(2u, info.Length);
            Assert.Equal(24u, info.Rate); Assert.Equal(1u, info.Scale);
            Assert.Throws<ArgumentException>(() => FrameWriters.Create(Path.Combine(dir, "x.mp4"), 8, 8, 30));
            Assert.True(FrameWriters.Unsupported("clip.mp4")!.Contains(".avi"));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Test]
    public static void FrameRatesBecomeExactRatios()
    {
        Assert.Equal((30u, 1u), FrameWriters.Rational(30));
        Assert.Equal((30000u, 1001u), FrameWriters.Rational(29.97));
        Assert.Equal((24000u, 1001u), FrameWriters.Rational(23.976));
        Assert.Equal((60000u, 1001u), FrameWriters.Rational(59.94));
        Assert.Equal((25u, 2u), FrameWriters.Rational(12.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => FrameWriters.Rational(0));
    }

    // ---------------- sequences ----------------

    [Test]
    public static void ImageSequencePatterns()
    {
        Assert.Equal("frames/0007.png", FrameWriters.SequenceFile("frames/%04d.png", 7));
        Assert.Equal("a12.png", FrameWriters.SequenceFile("a%d.png", 12));
        Assert.Equal("f_0012.jpg", FrameWriters.SequenceFile("f_####.jpg", 12));
        Assert.Equal(Path.Combine("out", "spin_%04d.png"), FrameWriters.SequencePattern(Path.Combine("out", "spin.png")));
        Assert.Equal(VideoFormat.PngSequence, FrameWriters.FormatFor("frames/%04d.png"));
        Assert.Equal(VideoFormat.JpegSequence, FrameWriters.FormatFor("frames/%04d.jpg"));
        Assert.Equal(VideoFormat.MjpegAvi, FrameWriters.FormatFor("spin.AVI"));
        Assert.Equal(VideoFormat.Gif, FrameWriters.FormatFor("preview.gif"));
        Assert.Null(FrameWriters.FormatFor("spin.mp4"));
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad-video-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using (var w = FrameWriters.Create(Path.Combine(dir, "frames", "%03d.png"), 5, 4, 30))
            {
                for (int i = 0; i < 3; i++) w.WriteFrame(FrameColour(5, 4, i));
            }
            for (int i = 0; i < 3; i++)
            {
                var (rgba, pw, ph) = PngCodec.Decode(File.ReadAllBytes(Path.Combine(dir, "frames", $"{i:000}.png")));
                Assert.Equal((5, 4), (pw, ph));
                Assert.True(FrameColour(5, 4, i).AsSpan().SequenceEqual(rgba), $"frame {i} pixels");
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // ---------------- GIF ----------------

    /// <summary>Strict GIF decoder for the tests: frames as palette-expanded RGB, delays, loop flag; EOI must arrive at the exact code width.</summary>
    private sealed record GifFrame(byte[] Rgb, int Delay);

    private static (int W, int H, bool Loop, List<GifFrame> Frames) DecodeGif(byte[] d)
    {
        Assert.Equal("GIF89a", System.Text.Encoding.ASCII.GetString(d, 0, 6));
        int w = d[6] | d[7] << 8, h = d[8] | d[9] << 8;
        int p = 13;
        if ((d[10] & 0x80) != 0) p += 3 << ((d[10] & 7) + 1);
        bool loop = false; int delay = 0;
        var frames = new List<GifFrame>();
        while (true)
        {
            int b = d[p++];
            if (b == 0x3B) break;
            if (b == 0x21)
            {
                int label = d[p++];
                var data = new List<byte>();
                while (d[p] != 0) { data.AddRange(d.AsSpan(p + 1, d[p]).ToArray()); p += d[p] + 1; }
                p++;
                if (label == 0xF9) delay = data[1] | data[2] << 8;
                if (label == 0xFF && System.Text.Encoding.ASCII.GetString(data.ToArray(), 0, 11) == "NETSCAPE2.0") loop = true;
                continue;
            }
            Assert.Equal(0x2C, b);
            int fx = d[p] | d[p + 1] << 8, fy = d[p + 2] | d[p + 3] << 8, fw = d[p + 4] | d[p + 5] << 8, fh = d[p + 6] | d[p + 7] << 8, packed = d[p + 8];
            p += 9;
            Assert.Equal((0, 0, w, h), (fx, fy, fw, fh));
            Assert.True((packed & 0x80) != 0, "local colour table");
            int ncol = 1 << ((packed & 7) + 1);
            var pal = d.AsSpan(p, 3 * ncol).ToArray(); p += 3 * ncol;
            int min = d[p++];
            var lzw = new List<byte>();
            while (d[p] != 0) { lzw.AddRange(d.AsSpan(p + 1, d[p]).ToArray()); p += d[p] + 1; }
            p++;
            var idx = LzwDecode(lzw.ToArray(), min, fw * fh);
            var rgb = new byte[fw * fh * 3];
            for (int i = 0; i < idx.Length; i++) { rgb[3 * i] = pal[3 * idx[i]]; rgb[3 * i + 1] = pal[3 * idx[i] + 1]; rgb[3 * i + 2] = pal[3 * idx[i] + 2]; }
            frames.Add(new GifFrame(rgb, delay));
        }
        return (w, h, loop, frames);
    }

    private static byte[] LzwDecode(byte[] data, int min, int expected)
    {
        int clear = 1 << min, eoi = clear + 1;
        int size = min + 1, avail = eoi + 1, prev = -1;
        var prefix = new int[4096]; var suffix = new byte[4096]; var first = new byte[4096];
        for (int i = 0; i < clear; i++) { prefix[i] = -1; suffix[i] = (byte)i; first[i] = (byte)i; }
        var output = new List<byte>(expected);
        int bitPos = 0;
        var stack = new byte[4097];
        while (true)
        {
            Assert.True(bitPos + size <= data.Length * 8, "LZW data ran out before EOI");
            int code = 0;
            for (int k = 0; k < size; k++) { int bp = bitPos + k; code |= ((data[bp >> 3] >> (bp & 7)) & 1) << k; }
            bitPos += size;
            if (code == clear) { size = min + 1; avail = eoi + 1; prev = -1; continue; }
            if (code == eoi) break;
            Assert.True(code <= avail && (code < avail || prev >= 0), $"LZW code {code} out of range (avail {avail})");
            int c = code, sp = 0;
            byte firstByte;
            if (code == avail) { stack[sp++] = first[prev]; c = prev; }
            while (c >= 0) { stack[sp++] = suffix[c]; c = prefix[c]; }
            firstByte = stack[sp - 1];
            while (sp > 0) output.Add(stack[--sp]);
            if (prev >= 0 && avail < 4096)
            {
                prefix[avail] = prev; suffix[avail] = firstByte; first[avail] = first[prev];
                avail++;
                if (avail == 1 << size && size < 12) size++;
            }
            prev = code;
        }
        // Only padding may follow EOI: the stream ends within the last byte.
        Assert.True((bitPos + 7) / 8 == data.Length, $"{data.Length * 8 - bitPos} bits after EOI");
        Assert.Equal(expected, output.Count);
        return output.ToArray();
    }

    [Test]
    public static void GifLzwRoundTripsAcrossCodeWidthsAndResets()
    {
        var rnd = new Random(3);
        // Lengths around the 9→10, 10→11, 11→12 bit switches and past the 4096-entry reset, random and runs.
        var lengths = Enumerable.Range(1, 300).Concat(Enumerable.Range(240, 40).Select(x => x * 2)).Concat(new[] { 1000, 1023, 2047, 3000, 5000, 20000, 70000 });
        foreach (var n in lengths)
            foreach (var mode in new[] { 0, 1 })
            {
                var idx = new byte[n];
                for (int i = 0; i < n; i++) idx[i] = mode == 0 ? (byte)rnd.Next(256) : (byte)(i / 7 % 5);
                using var ms = new MemoryStream();
                GifWriter.Lzw(ms, idx, 8);
                var bytes = ms.ToArray();
                Assert.Equal(8, bytes[0]);
                var data = new List<byte>();
                int p = 1;
                while (bytes[p] != 0) { data.AddRange(bytes.AsSpan(p + 1, bytes[p]).ToArray()); p += bytes[p] + 1; }
                Assert.Equal(bytes.Length - 1, p);
                Assert.True(idx.AsSpan().SequenceEqual(LzwDecode(data.ToArray(), 8, n)), $"LZW round trip n={n} mode={mode}");
            }
    }

    [Test]
    public static void GifFramesDecodeWithDelaysAndLoop()
    {
        const int w = 40, h = 30;
        using var ms = new MemoryStream();
        var pics = new[] { Picture(w, h, 1), Solid(w, h, 10, 200, 30), Picture(w, h, 2) };
        using (var gif = GifWriter.Create(ms, w, h, 30))
        {
            foreach (var p in pics) gif.WriteFrame(p);
            gif.Finish();
        }
        var (gw, gh, loop, frames) = DecodeGif(ms.ToArray());
        Assert.Equal((w, h), (gw, gh));
        Assert.True(loop);
        Assert.Equal(3, frames.Count);
        // 30 fps = 3.33 cs: delays 3/3/4 keep the clock (10 cs for three frames).
        Assert.Equal(10, frames.Sum(f => f.Delay));
        Assert.True(frames.All(f => f.Delay is 3 or 4));
        // Few colours are exact; a many-colour picture is close (256-colour median cut, dithered).
        for (int i = 0; i < w * h; i++) Assert.Equal((10, 200, 30), (frames[1].Rgb[3 * i], frames[1].Rgb[3 * i + 1], frames[1].Rgb[3 * i + 2]));
        double se = 0;
        for (int i = 0; i < w * h; i++) for (int c = 0; c < 3; c++) { double d = pics[0][4 * i + c] - frames[0].Rgb[3 * i + c]; se += d * d; }
        double psnr = 10 * Math.Log10(255.0 * 255 / (se / (w * h * 3)));
        Assert.True(psnr > 28, $"GIF PSNR {psnr:F1}");
    }
}
