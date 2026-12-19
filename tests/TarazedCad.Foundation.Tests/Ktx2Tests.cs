using System.Buffers.Binary;
using System.Diagnostics;
using TarazedCad.Imaging;
using TarazedCad.Testing;

/// <summary>
/// KTX2 / Basis Universal decoder tests. Data/ktx2 is written by make_ktx2_data.py: basisu encodes (ETC1S and UASTC)
/// whose .ref.png is basisu's own RGBA32 unpack of level 0 (compared exactly), hand-written uncompressed files whose
/// expected pixels are derived here from src64.png/src70x38.png, and two libktx-written textures from the Khronos
/// glTF sample "Car Concept".
/// </summary>
public static class Ktx2Tests
{
    private static string DataDir => Path.Combine(AppContext.BaseDirectory, "Data", "ktx2");
    private static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(DataDir, name));

    private static (byte[] Rgba, int W, int H) Png(string name)
    {
        var (px, w, h) = PngCodec.Decode(Bytes(name));
        return (px, w, h);
    }

    /// <summary>Asserts two RGBA8 images are identical, naming the first differing pixel.</summary>
    private static void AssertSame(byte[] expected, byte[] actual, int w, string what)
    {
        Assert.Equal(expected.Length, actual.Length, $"{what}: size");
        int diff = 0, first = -1;
        for (int i = 0; i < expected.Length; i++)
            if (expected[i] != actual[i]) { diff++; if (first < 0) first = i; }
        if (diff == 0) return;
        int p = first / 4;
        Assert.Fail($"{what}: {diff} bytes differ; first at pixel ({p % w},{p / w}) channel {first % 4}: " +
                    $"expected {Px(expected, p)} got {Px(actual, p)}");
    }

    private static string Px(byte[] a, int p) => $"({a[p * 4]},{a[p * 4 + 1]},{a[p * 4 + 2]},{a[p * 4 + 3]})";

    /// <summary>Source pixels with channels beyond <paramref name="channels"/> replaced by 0 (colour) / 255 (alpha).</summary>
    private static byte[] Expand(byte[] src, int channels)
    {
        var o = (byte[])src.Clone();
        for (int i = 0; i < o.Length; i += 4)
            for (int c = channels; c < 4; c++) o[i + c] = (byte)(c == 3 ? 255 : 0);
        return o;
    }

    // ------------------------------------------------------------------------------------------------ container

    [Test]
    public static void RecognisesKtx2Identifier()
    {
        Assert.True(Ktx2Codec.IsKtx2(Bytes("raw_rgb8_zstd.ktx2")));
        Assert.True(Ktx2Codec.IsKtx2(Bytes("Dot_C.ktx2")));
        Assert.False(Ktx2Codec.IsKtx2(Bytes("src64.png")));
        Assert.False(Ktx2Codec.IsKtx2(new byte[] { 0xAB, 0x4B, 0x54, 0x58 }));
    }

    [Test]
    public static void UncompressedRgba8SrgbWithBottomUpOrientation()
    {
        var (src, sw, sh) = Png("src64.png");
        var (px, w, h, srgb) = Ktx2Codec.DecodeWithInfo(Bytes("raw_rgba8_srgb_ru.ktx2"));
        Assert.Equal((sw, sh), (w, h));
        Assert.True(srgb);
        AssertSame(src, px, w, "raw_rgba8_srgb_ru");
    }

    [Test]
    public static void UncompressedRgb8Zstandard()
    {
        var (src, sw, sh) = Png("src70x38.png");
        var (px, w, h, srgb) = Ktx2Codec.DecodeWithInfo(Bytes("raw_rgb8_zstd.ktx2"));
        Assert.Equal((70, 38), (w, h));
        Assert.Equal((sw, sh), (w, h));
        Assert.False(srgb);
        AssertSame(Expand(src, 3), px, w, "raw_rgb8_zstd");
    }

    [Test]
    public static void UncompressedRg8Zlib()
    {
        var (src, _, _) = Png("src70x38.png");
        var (px, w, _, srgb) = Ktx2Codec.DecodeWithInfo(Bytes("raw_rg8_zlib.ktx2"));
        Assert.False(srgb);
        AssertSame(Expand(src, 2), px, w, "raw_rg8_zlib");
    }

    [Test]
    public static void UncompressedR8SrgbBaseLevelOfMipChain()
    {
        var (src, _, _) = Png("src64.png");
        var (px, w, h, srgb) = Ktx2Codec.DecodeWithInfo(Bytes("raw_r8_srgb_mip.ktx2"));
        Assert.Equal((64, 64), (w, h));
        Assert.True(srgb);
        AssertSame(Expand(src, 1), px, w, "raw_r8_srgb_mip");
    }

    // ------------------------------------------------------------------------------------------------ Basis Universal

    /// <summary>Decodes name.ktx2 and compares it with basisu's own RGBA32 unpack, name.ref.png, exactly.</summary>
    private static void AssertMatchesReference(string name, bool srgb)
    {
        var (refPx, rw, rh) = Png(name + ".ref.png");
        var (px, w, h, s) = Ktx2Codec.DecodeWithInfo(Bytes(name + ".ktx2"));
        Assert.Equal((rw, rh), (w, h), name);
        Assert.Equal(srgb, s, name + ": sRGB flag");
        AssertSame(refPx, px, w, name);
    }

    [Test]
    public static void UastcRgbaUncompressedMatchesBasisu() => AssertMatchesReference("uastc_64_rgba", true);

    [Test]
    public static void UastcRgbaRdoZstdMatchesBasisu() => AssertMatchesReference("uastc_64_rgba_rdo", true);

    [Test]
    public static void UastcRgbLevel0MatchesBasisu() => AssertMatchesReference("uastc_64_rgb_l0", true);

    [Test]
    public static void UastcNonMultipleOf4WithMipsMatchesBasisu() => AssertMatchesReference("uastc_70x38_rgba_zstd", true);

    [Test]
    public static void UastcLinearRgbMatchesBasisu() => AssertMatchesReference("uastc_70x38_rgb_linear", false);

    [Test]
    public static void UastcLibktxNormalMapMatchesBasisu() => AssertMatchesReference("Dot_N", false);

    /// <summary>Modes 12 (RGBA, 3-bit weights) and 18 (RGB, 5-bit weights), which the other encodes never pick.</summary>
    [Test]
    public static void UastcModes12And18MatchBasisu() => AssertMatchesReference("uastc_64_modes", true);

    /// <summary>Random blocks of all 19 modes: every endpoint/weight bit pattern path, dual-plane channel and partition.</summary>
    [Test]
    public static void UastcRandomBlocksOfEveryModeMatchBasisu() => AssertMatchesReference("uastc_64_random", true);

    [Test]
    public static void UastcInvalidBlocksAreRejected()
    {
        var f = Bytes("uastc_64_rgba.ktx2");
        int level = BinaryPrimitives.ReadInt32LittleEndian(f.AsSpan(80));
        var reserved = (byte[])f.Clone();
        reserved[level + 16 * 5] = 0x45;                       // mode code 0x45 (7 bits) is reserved
        Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(reserved));
        var badPattern = (byte[])f.Clone();
        var blk = badPattern.AsSpan(level, 16);
        blk.Clear();
        blk[0] = 0x1D;                                         // mode 2 (5-bit code), 15 hint bits, then the pattern
        blk[2] = 0xF0; blk[3] = 0x01;                          // pattern 31 at bits 20..24 (only 30 exist)
        Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(badPattern));
    }

    [Test]
    public static void Etc1sRgbMatchesBasisu() => AssertMatchesReference("etc1s_64_rgb", true);

    [Test]
    public static void Etc1sRgbaMatchesBasisu() => AssertMatchesReference("etc1s_64_rgba", true);

    [Test]
    public static void Etc1sRgbaWithMipsMatchesBasisu() => AssertMatchesReference("etc1s_64_rgba_mip", true);

    [Test]
    public static void Etc1sNonMultipleOf4Quality255MatchesBasisu() => AssertMatchesReference("etc1s_70x38_rgba_q255", true);

    [Test]
    public static void Etc1sLinearQuality16MatchesBasisu() => AssertMatchesReference("etc1s_70x38_rgb_q16_linear", false);

    [Test]
    public static void Etc1sLibktxBaseColourMatchesBasisu() => AssertMatchesReference("Dot_C", true);

    /// <summary>KTXorientation "lu": columns right-to-left and rows bottom-up, so the decode is the reference flipped both ways.</summary>
    [Test]
    public static void Etc1sLeftUpOrientationIsFlippedBothWays()
    {
        var (refPx, w, h) = Png("etc1s_64_rgba.ref.png");
        var flipped = new byte[refPx.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                Array.Copy(refPx, (y * w + x) * 4, flipped, ((h - 1 - y) * w + (w - 1 - x)) * 4, 4);
        var (px, dw, dh) = Ktx2Codec.Decode(Bytes("etc1s_64_rgba_lu.ktx2"));
        Assert.Equal((w, h), (dw, dh));
        AssertSame(flipped, px, w, "etc1s_64_rgba_lu");
    }

    /// <summary>A KTXanimData video with P-frames: layer 0 (the I-frame) is decoded with video endpoint prediction rules.</summary>
    [Test]
    public static void Etc1sVideoFirstFrameMatchesBasisu() => AssertMatchesReference("etc1s_64_video", true);

    [Test]
    public static void Etc1sTruncatedSlicesAreRejected()
    {
        foreach (var name in new[] { "etc1s_64_rgb.ktx2", "etc1s_64_rgba.ktx2" })
        {
            var f = Bytes(name);
            int sgd = (int)BinaryPrimitives.ReadUInt64LittleEndian(f.AsSpan(12 + 52));
            foreach (int field in new[] { 8, 16 })                       // rgbSliceByteLength, alphaSliceByteLength
            {
                uint len = BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(sgd + 20 + field));
                if (len == 0) continue;
                foreach (uint cut in new uint[] { len - 1, len / 2, 1 })
                    Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(Patch32(f, sgd + 20 + field, cut)), $"{name} field {field} -> {cut}");
            }
            Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(Patch32(f, sgd + 20 + 4, 0x7FFFFFF0)), name);   // slice offset
            Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(Patch32(f, sgd + 4, 0x7FFFFFF0)), name);        // endpoints length
        }
    }

    // ------------------------------------------------------------------------------------------------ performance

    /// <summary>A 2048×2048 UASTC file built by tiling the 256 all-mode random blocks; checks speed and the tiling.</summary>
    [Test]
    public static void Uastc2048DecodesQuickly()
    {
        const int tiles = 32, size = 64 * tiles, bw = size / 4;
        var src = Bytes("uastc_64_random.ktx2");
        int dfdOff = BinaryPrimitives.ReadInt32LittleEndian(src.AsSpan(12 + 36)), dfdLen = BinaryPrimitives.ReadInt32LittleEndian(src.AsSpan(12 + 40));
        int srcLevel = (int)BinaryPrimitives.ReadUInt64LittleEndian(src.AsSpan(80));
        int levelOff = (80 + 24 + dfdLen + 15) & ~15, levelLen = bw * bw * 16;
        var f = new byte[levelOff + levelLen];
        src.AsSpan(0, 12).CopyTo(f);
        var hdr = f.AsSpan(12);
        uint[] fields = { 0, 1, size, size, 0, 0, 1, 1, 0, 80 + 24, (uint)dfdLen, 0, 0 };
        for (int i = 0; i < fields.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(hdr[(i * 4)..], fields[i]);
        BinaryPrimitives.WriteUInt64LittleEndian(f.AsSpan(80), (ulong)levelOff);
        BinaryPrimitives.WriteUInt64LittleEndian(f.AsSpan(88), (ulong)levelLen);
        BinaryPrimitives.WriteUInt64LittleEndian(f.AsSpan(96), (ulong)levelLen);
        src.AsSpan(dfdOff, dfdLen).CopyTo(f.AsSpan(104));
        for (int by = 0; by < bw; by++)
            for (int bx = 0; bx < bw; bx++)
                src.AsSpan(srcLevel + ((by % 16) * 16 + bx % 16) * 16, 16).CopyTo(f.AsSpan(levelOff + (by * bw + bx) * 16));

        var sw = Stopwatch.StartNew();
        var (px, w, h) = Ktx2Codec.Decode(f);
        long ms = sw.ElapsedMilliseconds;
        Assert.Equal((size, size), (w, h));
        Assert.True(ms < 2000, $"2048x2048 UASTC decode took {ms} ms");
        var (refPx, _, _) = Png("uastc_64_random.ref.png");
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x += 64)
                if (!px.AsSpan((y * size + x) * 4, 256).SequenceEqual(refPx.AsSpan((y % 64) * 256, 256)))
                    Assert.Fail($"tiled UASTC row {y} tile {x / 64} differs from the reference");
    }

    /// <summary>ETC1S block throughput equal to a 2048×2048 texture: 256 decodes of the 128×128 Dot_C (BasisLZ tables included).</summary>
    [Test]
    public static void Etc1sThroughputOf2048SquareBlocks()
    {
        var f = Bytes("Dot_C.ktx2");
        Ktx2Codec.Decode(f);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 256; i++) Ktx2Codec.Decode(f);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"256 x 128x128 ETC1S decodes took {sw.ElapsedMilliseconds} ms");
    }

    // ------------------------------------------------------------------------------------------------ errors

    private static byte[] Patch32(byte[] file, int offset, uint value)
    {
        var o = (byte[])file.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(offset), value);
        return o;
    }

    [Test]
    public static void UnsupportedFeaturesThrowNotSupported()
    {
        var raw = Bytes("raw_rgb8_zstd.ktx2");
        Assert.Throws<NotSupportedException>(() => Ktx2Codec.Decode(Patch32(raw, 12, 97)));      // R16G16B16A16_SFLOAT
        Assert.Throws<NotSupportedException>(() => Ktx2Codec.Decode(Patch32(raw, 12 + 32, 4)));  // unknown supercompression
        Assert.Throws<NotSupportedException>(() => Ktx2Codec.Decode(Patch32(raw, 12 + 16, 4)));  // 3D texture
        var uastc = Bytes("uastc_64_rgba.ktx2");
        int dfd = BinaryPrimitives.ReadInt32LittleEndian(uastc.AsSpan(12 + 36));
        var hdr = (byte[])uastc.Clone();
        hdr[dfd + 4 + 8] = 167;                                                                  // KHR_DF_MODEL_UASTC_HDR_4X4
        Assert.Throws<NotSupportedException>(() => Ktx2Codec.Decode(hdr));
        hdr[dfd + 4 + 8] = 162;                                                                  // KHR_DF_MODEL_ASTC
        Assert.Throws<NotSupportedException>(() => Ktx2Codec.Decode(hdr));
    }

    [Test]
    public static void MalformedHeadersThrowInvalidData()
    {
        var raw = Bytes("raw_rgba8_srgb_ru.ktx2");
        Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(raw[..60]));
        Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(raw[..(raw.Length - 1)]));       // truncated level
        Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(Patch32(raw, 12 + 8, 0)));       // width 0
        Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(Patch32(raw, 12 + 24, 3)));      // faceCount 3
        Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(Patch32(raw, 12 + 28, 40)));     // levelCount 40
        Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(Patch32(raw, 12 + 40, 9999)));   // dfdByteLength
        Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(Patch32(raw, 80, 0x7FFFFFF0)));  // level offset
        foreach (var name in new[] { "raw_rgb8_zstd.ktx2", "raw_rg8_zlib.ktx2" })
        {
            var f = Bytes(name);
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(88));
            Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(Patch32(f, 88, len - 40)), name);   // truncated stream
            Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(Patch32(f, 96, 100)), name);         // uncompressed length
            var bad = (byte[])f.Clone();
            bad[BinaryPrimitives.ReadInt32LittleEndian(f.AsSpan(80))] ^= 0xFF;                               // stream header
            Assert.Throws<InvalidDataException>(() => Ktx2Codec.Decode(bad), name);
        }
    }

    /// <summary>
    /// Truncations and random byte corruptions of every test file must either decode or throw
    /// InvalidDataException/NotSupportedException — never another exception and never hang.
    /// </summary>
    [Test]
    public static void CorruptFilesFailCleanly()
    {
        var files = Directory.GetFiles(DataDir, "*.ktx2").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        var rng = new Random(1234);
        var sw = Stopwatch.StartNew();
        int cases = 0;
        foreach (var f in files)
        {
            var good = File.ReadAllBytes(f);
            var variants = new List<byte[]>();
            for (int cut = 0; cut < good.Length; cut += Math.Max(1, good.Length / 40)) variants.Add(good[..cut]);
            for (int k = 0; k < 120; k++)
            {
                var b = (byte[])good.Clone();
                int flips = 1 + rng.Next(k < 60 ? 2 : 12);
                // Most corruptions go past the header so the payload decoders see bad data with a valid container.
                int lo = k % 3 == 0 ? 12 : Math.Min(b.Length - 1, 80);
                for (int j = 0; j < flips; j++) b[rng.Next(lo, b.Length)] ^= (byte)(1 << rng.Next(8));
                variants.Add(b);
            }
            foreach (var v in variants)
            {
                cases++;
                try { Ktx2Codec.Decode(v); }
                catch (InvalidDataException) { }
                catch (NotSupportedException) { }
                catch (Exception e) { Assert.Fail($"{Path.GetFileName(f)} (len {v.Length}): {e.GetType().Name}: {e.Message}\n{e.StackTrace}"); }
            }
        }
        Assert.True(sw.ElapsedMilliseconds < 20000, $"{cases} corrupt decodes took {sw.ElapsedMilliseconds} ms");
    }
}
