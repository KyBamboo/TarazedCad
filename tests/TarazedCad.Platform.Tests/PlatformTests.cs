using System.Buffers.Binary;
using System.Text;
using TarazedCad.Imaging;
using TarazedCad.Platform.Win32;
using TarazedCad.Testing;

return TestRunner.Run(args);

/// <summary>Shared helpers: test data, pixel comparison and runtime skips (the runner only knows static skips).</summary>
internal static class TestData
{
    public static byte[] Read(string relative) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Data", relative));

    /// <summary>Prints a skip line (the test then counts as passed) and returns true.</summary>
    public static bool Skip(string test, string reason)
    {
        Console.WriteLine($"  SKIP {test}: {reason}");
        return true;
    }

    public static bool NotWindows(string test) => !OperatingSystem.IsWindows() && Skip(test, "the Windows Imaging Component is Windows only");

    /// <summary>Index of the first differing byte, or -1.</summary>
    public static int FirstDifference(byte[] a, byte[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++) if (a[i] != b[i]) return i;
        return a.Length == b.Length ? -1 : n;
    }

    public static void AssertSamePixels(string name, (byte[] Rgba, int Width, int Height) expected, (byte[] Rgba, int Width, int Height) actual)
    {
        Assert.Equal(expected.Width, actual.Width, $"{name}: width");
        Assert.Equal(expected.Height, actual.Height, $"{name}: height");
        int d = FirstDifference(expected.Rgba, actual.Rgba);
        if (d >= 0)
        {
            int px = d / 4, x = px % expected.Width, y = px / expected.Width;
            string Px(byte[] p) => d / 4 * 4 + 3 < p.Length ? $"({p[px * 4]}, {p[px * 4 + 1]}, {p[px * 4 + 2]}, {p[px * 4 + 3]})" : "(missing)";
            Assert.Fail($"{name}: pixel ({x}, {y}) is {Px(actual.Rgba)}, expected {Px(expected.Rgba)}");
        }
    }

    /// <summary>A 72 × 50 RGBA image using every alpha value, including colour under alpha 0 (lost if premultiplied).</summary>
    public static (byte[] Rgba, int Width, int Height) Pattern()
    {
        const int w = 72, h = 50;
        var p = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                p[i] = (byte)(x * 255 / (w - 1)); p[i + 1] = (byte)(y * 255 / (h - 1)); p[i + 2] = (byte)(x * 7 + y * 13);
                p[i + 3] = (byte)(x * 3 + y * 11);
            }
        return (p, w, h);
    }

    /// <summary>An uncompressed 24-bit bottom-up BMP (a format with no built-in decoder; rows padded to 4 bytes).</summary>
    public static byte[] Bmp24((byte[] Rgba, int Width, int Height) img)
    {
        int w = img.Width, h = img.Height, stride = (w * 3 + 3) & ~3, size = 54 + stride * h;
        var b = new byte[size];
        b[0] = (byte)'B'; b[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(2), size);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(18), w);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(22), h); // positive: bottom-up
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(28), 24);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(34), stride * h);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(38), 2835);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(42), 2835);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int s = (y * w + x) * 4, o = 54 + (h - 1 - y) * stride + x * 3;
                b[o] = img.Rgba[s + 2]; b[o + 1] = img.Rgba[s + 1]; b[o + 2] = img.Rgba[s];
            }
        return b;
    }

    public static (byte[] Rgba, int Width, int Height) Opaque((byte[] Rgba, int Width, int Height) img)
    {
        var p = (byte[])img.Rgba.Clone();
        for (int i = 3; i < p.Length; i += 4) p[i] = 255;
        return (p, img.Width, img.Height);
    }
}

/// <summary>The decoder registration hook of <see cref="ImageTexture"/> (all platforms).</summary>
public static class ImageDecoderRegistryTests
{
    private static readonly byte[] Magic = "TARAZEDFAKE"u8.ToArray();
    private static bool IsFake(ReadOnlySpan<byte> d) => d.StartsWith(Magic);
    private static byte[] FakeImage(byte r, byte g, byte b, byte a) => [.. Magic, r, g, b, a];
    private static (byte[], int, int) DecodeFake(byte[] d) => (d[Magic.Length..], 1, 1);

    [Test]
    public static void RegisteredDecoderHandlesUnknownFormat()
    {
        var fake = FakeImage(10, 20, 30, 0);
        Assert.False(ImageTexture.IsSupportedImage(fake));
        Assert.Throws<NotSupportedException>(() => ImageTexture.Decode(fake));
        int calls = 0;
        using (ImageTexture.RegisterDecoder(IsFake, d => { calls++; return DecodeFake(d); }))
        {
            Assert.True(ImageTexture.IsSupportedImage(fake));
            var t = ImageTexture.Decode(fake, srgb: false, name: "fake", wrapU: TextureWrap.Clamp);
            Assert.Equal(1, calls);
            Assert.Equal(1, t.Width); Assert.Equal(1, t.Height);
            Assert.True(t.Rgba.AsSpan().SequenceEqual(new byte[] { 10, 20, 30, 0 }), "decoded pixels");
            Assert.Equal("fake", t.Name); Assert.False(t.Srgb); Assert.Equal(TextureWrap.Clamp, t.WrapU);
            Assert.False(ImageTexture.IsSupportedImage("TARAZEDFAK"u8), "other data stays unsupported");
        }
        Assert.False(ImageTexture.IsSupportedImage(fake), "disposing unregisters");
        Assert.Throws<NotSupportedException>(() => ImageTexture.Decode(fake));
    }

    [Test]
    public static void BuiltInCodecsKeepPriority()
    {
        var img = TestData.Pattern();
        var png = PngCodec.Encode(img.Rgba, img.Width, img.Height);
        int calls = 0;
        using (ImageTexture.RegisterDecoder(_ => true, _ => { calls++; return (new byte[] { 1, 2, 3, 4 }, 1, 1); }))
        {
            var t = ImageTexture.Decode(png);
            TestData.AssertSamePixels("PNG with a greedy decoder registered", img, (t.Rgba, t.Width, t.Height));
            Assert.Equal(0, calls, "the PNG codec decoded the PNG");
            // A corrupt PNG is the PNG codec's to reject: no fall-through to registered decoders.
            try { ImageTexture.Decode(png[..60]); } catch (Exception) { }
            Assert.Equal(0, calls, "corrupt PNG not handed to the registered decoder");
            Assert.True(ImageTexture.IsSupportedImage(new byte[] { 1, 2, 3 }));
            Assert.Equal(1, ImageTexture.Decode(new byte[] { 1, 2, 3 }).Width);
            Assert.Equal(1, calls);
        }
        Assert.False(ImageTexture.IsSupportedImage(new byte[] { 1, 2, 3 }));
    }

    [Test]
    public static void FirstRegisteredDecoderWins()
    {
        var fake = FakeImage(0, 0, 0, 0);
        var a = ImageTexture.RegisterDecoder(IsFake, _ => (new byte[] { 255, 0, 0, 255 }, 1, 1));
        var b = ImageTexture.RegisterDecoder(IsFake, _ => (new byte[] { 0, 255, 0, 255 }, 1, 1));
        try
        {
            Assert.Equal(255, ImageTexture.Decode(fake).Rgba[0], "first registration decodes");
            a.Dispose();
            Assert.Equal(255, ImageTexture.Decode(fake).Rgba[1], "then the next one");
            a.Dispose(); // twice is harmless
            Assert.Equal(255, ImageTexture.Decode(fake).Rgba[1]);
        }
        finally { a.Dispose(); b.Dispose(); }
        Assert.False(ImageTexture.IsSupportedImage(fake));
    }

    [Test]
    public static void DecoderErrorsReachTheCaller()
    {
        var fake = FakeImage(0, 0, 0, 0);
        using (ImageTexture.RegisterDecoder(IsFake, _ => throw new NotSupportedException("codec missing")))
            Assert.Equal("codec missing", Assert.Throws<NotSupportedException>(() => ImageTexture.Decode(fake)).Message);
        using (ImageTexture.RegisterDecoder(IsFake, _ => (new byte[3], 1, 1)))
            Assert.Throws<ArgumentException>(() => ImageTexture.Decode(fake)); // short pixel buffer
    }

    [Test]
    public static void RegistrationIsThreadSafe()
    {
        var fake = FakeImage(1, 2, 3, 4);
        var other = "OTHERFMT"u8.ToArray();
        using var keep = ImageTexture.RegisterDecoder(IsFake, DecodeFake);
        int failures = 0;
        Parallel.For(0, 8, t =>
        {
            for (int i = 0; i < 500; i++)
            {
                if (t % 2 == 0)
                {
                    using var r = ImageTexture.RegisterDecoder(d => d.StartsWith(other), _ => (new byte[4], 1, 1));
                    if (!ImageTexture.IsSupportedImage(other)) Interlocked.Increment(ref failures);
                }
                else if (!ImageTexture.IsSupportedImage(fake) || ImageTexture.Decode(fake).Rgba[3] != 4) Interlocked.Increment(ref failures);
            }
        });
        Assert.Equal(0, failures);
        Assert.False(ImageTexture.IsSupportedImage(other), "every temporary registration removed");
    }
}

/// <summary>Recognising AVIF/HEIC by their 'ftyp' brands (all platforms).</summary>
public static class HeifBrandTests
{
    private static byte[] Ftyp(string major, params string[] compatible)
    {
        var b = new List<byte>();
        b.AddRange(new byte[4]);
        b.AddRange(Encoding.ASCII.GetBytes("ftyp" + major));
        b.AddRange(new byte[4]); // minor version
        foreach (var c in compatible) b.AddRange(Encoding.ASCII.GetBytes(c));
        var a = b.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(a, a.Length);
        return [.. a, 0, 0, 0, 8, .. "meta"u8];
    }

    [Test]
    public static void DetectsCodecBrands()
    {
        Assert.Equal(HeifKind.Avif, HeifBrands.Detect(Ftyp("avif", "avif", "mif1", "miaf", "MA1B")));
        Assert.Equal(HeifKind.Avif, HeifBrands.Detect(Ftyp("avis", "avis", "msf1")));
        Assert.Equal(HeifKind.Avif, HeifBrands.Detect(Ftyp("mif1", "mif1", "avif")));
        Assert.Equal(HeifKind.Heic, HeifBrands.Detect(Ftyp("heic", "mif1", "heic")));
        Assert.Equal(HeifKind.Heic, HeifBrands.Detect(Ftyp("mif1", "mif1", "heix")));
        Assert.Equal(HeifKind.Heic, HeifBrands.Detect(Ftyp("msf1", "msf1", "hevc")));
        Assert.Equal(HeifKind.Heif, HeifBrands.Detect(Ftyp("mif1", "mif1", "miaf")));
        Assert.Equal(HeifKind.Heif, HeifBrands.Detect(Ftyp("msf1")));
        Assert.Equal(HeifKind.None, HeifBrands.Detect(Ftyp("isom", "isom", "iso2", "mp41")));
        Assert.Equal(HeifKind.None, HeifBrands.Detect(Ftyp("crx ", "crx ", "isom")));
        Assert.Equal(HeifKind.Avif, HeifBrands.Detect(TestData.Read("avif/scene.avif")), "Pillow's AVIF");
    }

    [Test]
    public static void BoxSizesAreRespected()
    {
        // Compatible brands end with the box: "avif" in the next box is not one of them.
        Assert.Equal(HeifKind.Heif, HeifBrands.Detect([.. Ftyp("mif1"), .. "avifavif"u8]));
        // size 0: the box runs to the end of the data
        var open = Ftyp("mif1", "avif")[..20];
        BinaryPrimitives.WriteInt32BigEndian(open, 0);
        Assert.Equal(HeifKind.Avif, HeifBrands.Detect(open));
        // size 1: 64-bit size after the type
        byte[] large = [0, 0, 0, 1, .. "ftyp"u8, 0, 0, 0, 0, 0, 0, 0, 24, .. "mif1"u8, 0, 0, 0, 0, .. "heic"u8];
        BinaryPrimitives.WriteInt64BigEndian(large.AsSpan(8), large.Length);
        Assert.Equal(HeifKind.Heic, HeifBrands.Detect(large));
        // too short for major brand + minor version
        var tiny = Ftyp("avif");
        BinaryPrimitives.WriteInt32BigEndian(tiny, 12);
        Assert.Equal(HeifKind.None, HeifBrands.Detect(tiny));
        Assert.Equal(HeifKind.None, HeifBrands.Detect(Ftyp("avif")[..15]));
        Assert.Equal(HeifKind.None, HeifBrands.Detect(ReadOnlySpan<byte>.Empty));
        Assert.Equal(HeifKind.None, HeifBrands.Detect(TestData.Read("png/rgb.png")));
        Assert.Equal(HeifKind.None, HeifBrands.Detect([0, .. Ftyp("avif", "avif")]), "ftyp must be the first box");
    }
}

/// <summary>
/// WicImageDecoder against the built-in PNG codec and Pillow's AVIF decode (Data/make_test_images.py). Windows only: on
/// other platforms each test reports a skip. AVIF is skipped when the AV1 Video Extension is missing (GitHub runners).
/// </summary>
public static class WicDecoderTests
{
    [Test]
    public static void WicIsAvailable()
    {
        if (TestData.NotWindows(nameof(WicIsAvailable))) return;
        Assert.True(WicImageDecoder.IsAvailable);
        Console.WriteLine($"  info: AVIF codec {(WicImageDecoder.IsCodecInstalled(HeifKind.Avif) ? "installed" : "missing")} " +
                          $"(AV1 decoder {(WicImageDecoder.IsVideoDecoderInstalled(HeifKind.Avif) ? "found" : "not found")}), " +
                          $"HEIC codec {(WicImageDecoder.IsCodecInstalled(HeifKind.Heic) ? "installed" : "missing")} " +
                          $"(HEVC decoder {(WicImageDecoder.IsVideoDecoderInstalled(HeifKind.Heic) ? "found" : "not found")})");
    }

    [Test]
    public static void WicDecodesPngLikeThePngCodec()
    {
        if (TestData.NotWindows(nameof(WicDecodesPngLikeThePngCodec))) return;
        var pattern = TestData.Pattern();
        var files = new List<(string Name, byte[] Data)> { ("pattern (all alpha levels)", PngCodec.Encode(pattern.Rgba, pattern.Width, pattern.Height)) };
        foreach (var n in new[] { "rgb", "grey", "palette", "rgba" }) files.Add(($"png/{n}.png", TestData.Read($"png/{n}.png")));
        foreach (var (name, data) in files)
        {
            Assert.True(WicImageDecoder.CanDecode(data), $"{name}: WIC recognises PNG");
            TestData.AssertSamePixels(name, PngCodec.Decode(data), WicImageDecoder.Decode(data));
        }
    }

    [Test]
    public static void WicDecodesBmpThroughImageTexture()
    {
        if (TestData.NotWindows(nameof(WicDecodesBmpThroughImageTexture))) return;
        var img = TestData.Opaque(TestData.Pattern());
        foreach (var (w, h) in new[] { (72, 50), (5, 3) }) // 5 × 3: padded rows
        {
            var crop = new byte[w * h * 4];
            for (int y = 0; y < h; y++) Array.Copy(img.Rgba, y * img.Width * 4, crop, y * w * 4, w * 4);
            var bmp = TestData.Bmp24((crop, w, h));
            Assert.False(ImageTexture.IsSupportedImage(bmp), "no built-in BMP codec");
            using (ImageTexture.RegisterDecoder(WicImageDecoder.CanDecode, WicImageDecoder.Decode))
            {
                Assert.True(ImageTexture.IsSupportedImage(bmp));
                var t = ImageTexture.Decode(bmp);
                TestData.AssertSamePixels($"BMP {w}×{h}", (crop, w, h), (t.Rgba, t.Width, t.Height));
            }
        }
    }

    [Test]
    public static void WicDecodesAvif()
    {
        if (TestData.NotWindows(nameof(WicDecodesAvif))) return;
        foreach (var name in new[] { "scene", "scene_limited" })
        {
            var avif = TestData.Read($"avif/{name}.avif");
            Assert.True(WicImageDecoder.CanDecode(avif), $"{name}: AVIF is claimed (so a missing codec is reported clearly)");
            (byte[] Rgba, int Width, int Height) got;
            try { got = WicImageDecoder.Decode(avif); }
            catch (NotSupportedException e)
            {
                Assert.True(e.Message.Contains("AV1 Video Extension"), $"unclear message: {e.Message}");
                TestData.Skip($"{nameof(WicDecodesAvif)} ({name})", e.Message);
                continue;
            }
            var reference = PngCodec.Decode(TestData.Read($"avif/{name}.ref.png"));
            Assert.Equal(reference.Width, got.Width, $"{name}: width");
            Assert.Equal(reference.Height, got.Height, $"{name}: height");
            // Lossy 4:2:0: decoders differ in chroma upsampling and YUV→RGB rounding, so compare statistics. The bounds
            // fail a flipped, mirrored, channel-swapped or mis-strided decode (mean 49+, under 48% within 16) but only
            // report a colour-matrix or range mix-up of the OS decoder (mean about 7, 89–97% within 16).
            double sum = 0; int close = 0, n = 0, alphaOff = 0;
            for (int i = 0; i < got.Rgba.Length; i++)
            {
                if (i % 4 == 3) { if (got.Rgba[i] != 255) alphaOff++; continue; }
                int d = Math.Abs(got.Rgba[i] - reference.Rgba[i]);
                sum += d; n++;
                if (d <= 16) close++;
            }
            double mean = sum / n, closeShare = (double)close / n;
            Console.WriteLine($"  info: {name}.avif vs libavif: mean |Δ| {mean:F2}, {closeShare:P1} of the values within 16");
            Assert.Equal(0, alphaOff, $"{name}: opaque AVIF decoded with alpha");
            Assert.True(mean <= 15, $"{name}: mean difference {mean:F2} from libavif's decode");
            Assert.True(closeShare >= 0.8, $"{name}: only {closeShare:P1} of the values within 16 of libavif's decode");
            if (mean > 4) Console.WriteLine($"  note: {name}.avif colours differ more than decoder rounding explains; Windows may read its colour matrix or range differently");
        }
    }

    [Test]
    public static void WicReportsMissingCodecsAndCorruptData()
    {
        if (TestData.NotWindows(nameof(WicReportsMissingCodecsAndCorruptData))) return;
        // Not an image at all
        var junk = new byte[256];
        new Random(7).NextBytes(junk);
        junk[0] = 0x55;
        Assert.False(WicImageDecoder.CanDecode(junk));
        Assert.Throws<NotSupportedException>(() => WicImageDecoder.Decode(junk));
        Assert.Throws<InvalidDataException>(() => WicImageDecoder.Decode(Array.Empty<byte>()));
        // A cut-off AVIF: corrupt when the codec is there, unsupported otherwise
        var cut = TestData.Read("avif/scene.avif")[..100];
        if (WicImageDecoder.IsCodecInstalled(HeifKind.Avif)) Assert.Throws<InvalidDataException>(() => WicImageDecoder.Decode(cut));
        else Assert.True(Assert.Throws<NotSupportedException>(() => WicImageDecoder.Decode(cut)).Message.Contains("AV1 Video Extension"));
        // HEIC brands get the HEIC message when the codec is missing
        if (!WicImageDecoder.IsCodecInstalled(HeifKind.Heic))
        {
            byte[] heic = [0, 0, 0, 24, .. "ftypheic"u8, 0, 0, 0, 0, .. "mif1heic"u8, 0, 0, 0, 8, .. "meta"u8];
            Assert.True(Assert.Throws<NotSupportedException>(() => WicImageDecoder.Decode(heic)).Message.Contains("HEVC Video Extensions"));
        }
        // Corrupt images of other formats only ever raise the two documented exception types.
        var png = PngCodec.Encode(TestData.Pattern().Rgba, 72, 50);
        var bmp = TestData.Bmp24(TestData.Opaque(TestData.Pattern()));
        foreach (var bad in new[] { png[..40], png[..(png.Length / 2)], bmp[..30], bmp[..(bmp.Length / 2)] })
            try { WicImageDecoder.Decode(bad); }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException) { }
    }

    [Test]
    public static void WicDecodesOnWorkerAndStaThreads()
    {
        if (TestData.NotWindows(nameof(WicDecodesOnWorkerAndStaThreads))) return;
        var data = TestData.Read("png/rgba.png");
        var expected = PngCodec.Decode(data);
        Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 4 }, _ => TestData.AssertSamePixels("worker thread", expected, WicImageDecoder.Decode(data)));
        // An STA thread (like the UI thread: Main is [STAThread]) keeps its apartment.
        Exception? error = null;
        var sta = new Thread(() =>
        {
            try { for (int i = 0; i < 3; i++) TestData.AssertSamePixels("STA thread", expected, WicImageDecoder.Decode(data)); }
            catch (Exception e) { error = e; }
        });
        if (OperatingSystem.IsWindows()) sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (error != null) throw error;
    }

    [Test]
    public static void RegisterIsIdempotent()
    {
        if (TestData.NotWindows(nameof(RegisterIsIdempotent))) return;
        WicImageDecoder.Register();
        WicImageDecoder.Register();
        var img = TestData.Opaque(TestData.Pattern());
        var t = ImageTexture.Decode(TestData.Bmp24(img));
        TestData.AssertSamePixels("BMP after Register()", img, (t.Rgba, t.Width, t.Height));
    }
}

/// <summary>The macOS confirmation (osascript "display dialog"); its script and the reading of osascript's result.</summary>
public static class MacConfirmTests
{
    [Test]
    public static void CustomCancelLabelIsTheCancelButton()
    {
        // The crash-recovery prompt: "Recover" / "Set Aside". Without "cancel button" AppleScript only treats a button
        // named exactly "Cancel" as cancel, so osascript exited 0 for Set Aside too and both buttons counted as Recover.
        var script = TarazedCad.Platform.Dialogs.NativeDialogs.MacConfirmScript("TarazedCad — recover design", "Open the \"recovered\" copy?", "Recover", "Set Aside");
        Assert.True(script.StartsWith("button returned of (display dialog ", StringComparison.Ordinal), script);
        Assert.True(script.Contains("buttons {\"Set Aside\", \"Recover\"}", StringComparison.Ordinal), script);
        Assert.True(script.Contains("default button \"Set Aside\"", StringComparison.Ordinal), script);
        Assert.True(script.Contains("cancel button \"Set Aside\"", StringComparison.Ordinal), script);
        Assert.True(script.Contains("\"Open the \\\"recovered\\\" copy?\"", StringComparison.Ordinal), "quotes in the message are escaped: " + script);
        Assert.True(script.EndsWith(")", StringComparison.Ordinal), script);
    }

    [Test]
    public static void OnlyTheAcceptButtonAccepts()
    {
        Assert.True(TarazedCad.Platform.Dialogs.NativeDialogs.MacConfirmAccepted(0, "Recover\n", "Recover"), "accept button");
        Assert.True(TarazedCad.Platform.Dialogs.NativeDialogs.MacConfirmAccepted(0, "Recover\r\n", "Recover"), "CRLF");
        Assert.False(TarazedCad.Platform.Dialogs.NativeDialogs.MacConfirmAccepted(0, "Set Aside\n", "Recover"), "another button returned normally");
        Assert.False(TarazedCad.Platform.Dialogs.NativeDialogs.MacConfirmAccepted(1, "", "Recover"), "cancel button: error -128");
        Assert.False(TarazedCad.Platform.Dialogs.NativeDialogs.MacConfirmAccepted(1, "Recover\n", "Recover"), "osascript failed");
        Assert.False(TarazedCad.Platform.Dialogs.NativeDialogs.MacConfirmAccepted(0, "", "Recover"), "nothing printed");
    }
}
