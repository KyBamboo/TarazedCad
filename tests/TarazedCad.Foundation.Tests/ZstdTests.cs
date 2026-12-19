using System.Diagnostics;
using System.Text;
using TarazedCad.Compression;
using TarazedCad.Testing;

/// <summary>
/// Zstandard decoder tests. Data/zstd/*.zst were written by python-zstandard (make_zstd_data.py) at levels 1–22;
/// the payloads are regenerated here with the same xorshift32 generator and compared byte for byte. Between them
/// the files use raw, RLE and compressed blocks; raw, RLE, Huffman (FSE-coded and direct weights) and treeless
/// literals in 1 and 4 streams; predefined, RLE, FSE and repeat sequence tables; all repeat-offset forms
/// (including "offset 1 minus one"); literals-only blocks; content checksums; frames without a content size;
/// and several frames with a skippable frame between them.
/// </summary>
public static class ZstdTests
{
    private static string DataDir => Path.Combine(AppContext.BaseDirectory, "Data", "zstd");

    // ---- payload generator (mirrors make_zstd_data.py)

    private static IEnumerable<uint> XorShift(uint seed)
    {
        uint x = seed;
        while (true)
        {
            x ^= x << 13; x ^= x >> 17; x ^= x << 5;
            yield return x;
        }
    }

    private static readonly string[] Words =
        ("the quick brown fox jumps over lazy dog zstandard frame block literal sequence offset match huffman " +
         "entropy table window checksum decoder encoder texture basis universal transcoder level stream bit " +
         "state repeat").Split(' ');

    private static byte[] Text(int n, uint seed)
    {
        var sb = new StringBuilder();
        int col = 0;
        using var g = XorShift(seed).GetEnumerator();
        while (sb.Length < n)
        {
            g.MoveNext();
            sb.Append(Words[g.Current % (uint)Words.Length]);
            col++;
            sb.Append(col % 12 == 0 ? '\n' : ' ');
        }
        return Encoding.ASCII.GetBytes(sb.ToString(0, n));
    }

    private static byte[] Binary(int n, uint seed)
    {
        var o = new List<byte>(n + 16);
        using var g = XorShift(seed).GetEnumerator();
        for (uint i = 0; o.Count < n; i++)
        {
            g.MoveNext();
            uint r = g.Current;
            o.AddRange(BitConverter.GetBytes(i));
            o.AddRange(BitConverter.GetBytes((ushort)(i * 7 % 1000)));
            o.Add((byte)r);
            o.Add((r & 0x100) != 0 ? (byte)0 : (byte)0xFF);
            o.AddRange(new byte[8]);
        }
        return o.Take(n).ToArray();
    }

    private static byte[] Random(int n, uint seed, uint mask = 0xFF) => XorShift(seed).Take(n).Select(v => (byte)(v & mask)).ToArray();

    private static byte[] Records(int n, uint seed)
    {
        var o = new List<byte>(n + 16);
        int p0 = -1, p1 = -1;
        using var g = XorShift(seed).GetEnumerator();
        while (o.Count < n)
        {
            g.MoveNext();
            int b0 = (int)(g.Current & 0xFF), b1 = (int)((g.Current >> 8) & 0xFF);
            if (b0 == p0) b0 ^= 0x80;
            if (b1 == p1) b1 ^= 0x80;
            o.Add((byte)b0); o.Add((byte)b1);
            o.AddRange("0123456789ABCD"u8.ToArray());
            p0 = b0; p1 = b1;
        }
        return o.Take(n).ToArray();
    }

    private static byte[] Shifted(int n, uint seed)
    {
        var o = new List<byte>(n + 160);
        using var g = XorShift(seed).GetEnumerator();
        while (o.Count < n)
        {
            var x = new byte[64];
            for (int i = 0; i < 64; i++) { g.MoveNext(); x[i] = (byte)g.Current; }
            o.AddRange(x); o.AddRange(x.Take(32)); o.AddRange(x.Skip(33));
        }
        return o.Take(n).ToArray();
    }

    private static byte[] Payload(string name) => name switch
    {
        "empty" => Array.Empty<byte>(),
        "text" => Text(24000, 1),
        "binary" => Binary(16000, 2),
        "random" => Random(4000, 3),
        "large" => Text(60000, 4).Concat(new byte[70000]).Concat(Random(3000, 5)).Concat(Binary(8000, 6)).ToArray(),
        "repetitive" => Enumerable.Repeat((byte)'A', 300000).Concat(Enumerable.Repeat(Encoding.ASCII.GetBytes("abcabcabd"), 4000).SelectMany(b => b)).ToArray(),
        "records" => Records(4800, 7),
        "nibbles" => Random(3000, 8, 0x0F),
        "sixbit" => Random(2500, 9, 0x3F),
        "shifted" => Shifted(4000, 10),
        "multi" => Payload("text").Concat(Payload("binary")).ToArray(),
        _ => throw new ArgumentException(name),
    };

    private static IEnumerable<(string File, byte[] Data, byte[] Expected)> Samples()
    {
        var files = Directory.GetFiles(DataDir, "*.zst").OrderBy(f => f).ToList();
        Assert.True(files.Count >= 15, $"expected the zstd sample files, found {files.Count}");
        var cache = new Dictionary<string, byte[]>();
        foreach (var f in files)
        {
            var payload = Path.GetFileNameWithoutExtension(f).Split('_')[0];
            if (!cache.TryGetValue(payload, out var expected)) cache[payload] = expected = Payload(payload);
            yield return (Path.GetFileName(f), File.ReadAllBytes(f), expected);
        }
    }

    // ---- tests

    [Test]
    public static void DecodesReferenceFramesAtAllLevels()
    {
        foreach (var (file, data, expected) in Samples())
        {
            var got = ZstdDecoder.Decompress(data);
            Assert.Equal(expected.Length, got.Length, $"{file}: length");
            Assert.True(expected.AsSpan().SequenceEqual(got), $"{file}: content differs");
        }
    }

    [Test]
    public static void DecodesIntoCallerBuffer()
    {
        foreach (var (file, data, expected) in Samples())
        {
            var dst = new byte[expected.Length + 7];
            int n = ZstdDecoder.Decompress(data, dst);
            Assert.Equal(expected.Length, n, $"{file}: length");
            Assert.True(expected.AsSpan().SequenceEqual(dst.AsSpan(0, n)), $"{file}: content differs");
            if (expected.Length > 0)
                Assert.Throws<ArgumentException>(() => ZstdDecoder.Decompress(data, new byte[expected.Length - 1]), $"{file}: short buffer");
        }
    }

    [Test]
    public static void HandcraftedFramesAndChecksum()
    {
        // Raw block + RLE block in one frame without a content size, followed by a skippable frame.
        var frame = new List<byte> { 0x28, 0xB5, 0x2F, 0xFD, 0x00, 0x00 }; // FHD 0, window 1 KiB
        frame.AddRange(new byte[] { 5 << 3, 0, 0 }); frame.AddRange("hello"u8.ToArray()); // raw, not last
        frame.AddRange(new byte[] { (3 << 3) | 2 | 1, 0, 0, (byte)'!' });                 // RLE ×3, last
        frame.AddRange(new byte[] { 0x5F, 0x2A, 0x4D, 0x18, 2, 0, 0, 0, 9, 9 });
        Assert.Equal("hello!!!", Encoding.ASCII.GetString(ZstdDecoder.Decompress(frame.ToArray())));
        Assert.Equal(0, ZstdDecoder.Decompress(ReadOnlySpan<byte>.Empty).Length);

        // The XXH64 content checksum is verified (text_checksum, large_nosize and multi_frames carry one):
        // flipping a checksum byte is detected.
        var withSum = File.ReadAllBytes(Path.Combine(DataDir, "text_checksum.zst"));
        withSum[^1] ^= 0x40;
        Assert.Throws<InvalidDataException>(() => ZstdDecoder.Decompress(withSum));
        // A frame that needs a dictionary.
        Assert.Throws<NotSupportedException>(() => ZstdDecoder.Decompress(new byte[] { 0x28, 0xB5, 0x2F, 0xFD, 0x01, 0x00, 0x07, 1, 0, 0 }));
    }

    [Test]
    public static void MalformedInputThrowsInvalidData()
    {
        var rng = new System.Random(1234);
        var sw = Stopwatch.StartNew();
        int cases = 0, failures = 0;
        foreach (var (file, data, _) in Samples())
        {
            if (data.Length == 0) continue;
            // Every truncation point of small files, a spread of them for large ones.
            int step = Math.Max(1, data.Length / 200);
            for (int cut = 0; cut < data.Length; cut += step)
            {
                cases++;
                failures += Probe(data.AsSpan(0, cut).ToArray(), $"{file} cut {cut}");
            }
            // Random byte corruption (1–3 bytes).
            for (int k = 0; k < 150; k++)
            {
                var bad = (byte[])data.Clone();
                int flips = 1 + rng.Next(3);
                for (int j = 0; j < flips; j++) bad[rng.Next(bad.Length)] ^= (byte)(1 << rng.Next(8));
                cases++;
                failures += Probe(bad, $"{file} corrupt #{k}");
            }
        }
        Assert.Equal(0, failures, "decoder threw something other than InvalidDataException");
        Assert.True(sw.Elapsed.TotalSeconds < 60, $"fuzzing took {sw.Elapsed.TotalSeconds:F1}s for {cases} cases");
    }

    private static int Probe(byte[] data, string what)
    {
        try
        {
            ZstdDecoder.Decompress(data);
            ZstdDecoder.Decompress(data, new byte[400000]);
            return 0;
        }
        catch (InvalidDataException) { return 0; }
        catch (NotSupportedException) { return 0; }
        catch (Exception e)
        {
            Console.WriteLine($"    {what}: {e.GetType().Name}: {e.Message}");
            return 1;
        }
    }

    [Test]
    public static void LargeOutputIsFast()
    {
        var data = File.ReadAllBytes(Path.Combine(DataDir, "large_l19.zst"));
        ZstdDecoder.Decompress(data);
        var sw = Stopwatch.StartNew();
        long total = 0;
        for (int i = 0; i < 20; i++) total += ZstdDecoder.Decompress(data).Length;
        double mbps = total / 1e6 / sw.Elapsed.TotalSeconds;
        Assert.True(mbps > 20, $"zstd decode only {mbps:F1} MB/s");
    }
}
