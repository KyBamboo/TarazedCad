using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using TarazedCad.Compression.Draco;
using TarazedCad.Testing;

/// <summary>
/// Draco decoder against Google's reference decoder. Data/draco holds .drc buffers and the reference decode of each
/// (made with DracoPy by Data/draco/make_draco_tests.py, which documents the encoder settings of every case).
/// </summary>
public static class DracoTests
{
    private static string DataFile(string name) => Path.Combine(AppContext.BaseDirectory, "Data", "draco", name);

    private sealed record RefAttribute(int UniqueId, int Type, int DataType, int Components, float[] Values);
    private sealed record RefMesh(int Points, int[] Indices, RefAttribute[] Attributes);

    private static string[] CaseNames() =>
        JsonDocument.Parse(File.ReadAllText(DataFile("cases.json"))).RootElement.EnumerateArray()
            .Select(e => e.GetProperty("name").GetString()!).ToArray();

    private static RefMesh ReadReference(string name)
    {
        using var gz = new GZipStream(File.OpenRead(DataFile(name + ".ref.gz")), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        var r = new BinaryReader(new MemoryStream(ms.ToArray()));
        if (new string(r.ReadChars(4)) != "DREF" || r.ReadInt32() != 1) throw new InvalidDataException("bad reference file " + name);
        int points = r.ReadInt32(), numIndices = r.ReadInt32(), numAttributes = r.ReadInt32();
        var indices = Unshuffle<int>(r, numIndices);
        var attrs = new RefAttribute[numAttributes];
        for (int i = 0; i < numAttributes; i++)
        {
            int id = r.ReadInt32(), type = r.ReadInt32(), dt = r.ReadInt32(), comps = r.ReadInt32();
            attrs[i] = new RefAttribute(id, type, dt, comps, Unshuffle<float>(r, points * comps));
        }
        return new RefMesh(points, indices, attrs);
    }

    /// <summary>Reads <paramref name="count"/> 4-byte values stored as four byte planes.</summary>
    private static T[] Unshuffle<T>(BinaryReader r, int count) where T : unmanaged
    {
        var planes = r.ReadBytes(count * 4);
        var bytes = new byte[count * 4];
        for (int i = 0; i < count; i++)
            for (int b = 0; b < 4; b++) bytes[i * 4 + b] = planes[b * count + i];
        var result = new T[count];
        Buffer.BlockCopy(bytes, 0, result, 0, bytes.Length);
        return result;
    }

    private static bool IsIntegerType(int dataType) => dataType is >= 1 and <= 8 or 11;

    /// <summary>Decodes a case and compares it with the reference; returns null when they agree.</summary>
    private static string? Compare(string name, ref int inexactFloats)
    {
        var mesh = DracoDecoder.Decode(File.ReadAllBytes(DataFile(name + ".drc")));
        var reference = ReadReference(name);
        if (mesh.VertexCount != reference.Points) return $"{name}: {mesh.VertexCount} points, reference {reference.Points}";
        if (mesh.Indices.Length != reference.Indices.Length) return $"{name}: {mesh.Indices.Length} indices, reference {reference.Indices.Length}";
        for (int i = 0; i < mesh.Indices.Length; i++)
            if (mesh.Indices[i] != reference.Indices[i]) return $"{name}: index {i} is {mesh.Indices[i]}, reference {reference.Indices[i]}";
        if (mesh.Attributes.Count != reference.Attributes.Length) return $"{name}: {mesh.Attributes.Count} attributes, reference {reference.Attributes.Length}";
        for (int a = 0; a < reference.Attributes.Length; a++)
        {
            var mine = mesh.Attributes[a];
            var refA = reference.Attributes[a];
            if (mine.UniqueId != refA.UniqueId || (int)mine.Type != refA.Type || mine.DataType != refA.DataType || mine.Components != refA.Components)
                return $"{name}: attribute {a} is {mine}, reference id {refA.UniqueId} type {refA.Type} DT{refA.DataType} ×{refA.Components}";
            if (mine.Values.Length != refA.Values.Length) return $"{name}: attribute {a} has {mine.Values.Length} values, reference {refA.Values.Length}";
            bool exact = IsIntegerType(refA.DataType);
            for (int i = 0; i < refA.Values.Length; i++)
            {
                float x = mine.Values[i], y = refA.Values[i];
                if (x == y) continue;
                if (exact || !(Math.Abs(x - y) <= 1e-5f))
                    return $"{name}: attribute {a} ({mine.Type}) value {i} (point {i / refA.Components}) is {x:R}, reference {y:R}";
                inexactFloats++;
            }
        }
        return null;
    }

    private static void CheckCases(Func<string, bool> filter)
    {
        var names = CaseNames().Where(filter).ToArray();
        Assert.True(names.Length > 0, "no test cases found");
        int inexact = 0;
        var failures = new List<string>();
        foreach (var n in names)
        {
            try
            {
                var f = Compare(n, ref inexact);
                if (f != null) failures.Add(f);
            }
            catch (Exception e) { failures.Add($"{n}: {e.GetType().Name}: {e.Message}"); }
        }
        Assert.Empty(failures);
        Console.WriteLine($"       {names.Length} buffers match the reference decoder ({inexact} float values not bit-identical)");
    }

    [Test]
    public static void SyntheticMeshesMatchReferenceDecoder() =>
        CheckCases(n => !n.StartsWith("draco_") && !n.EndsWith("_gltf"));

    [Test]
    public static void GltfSampleBuffersMatchReferenceDecoder() => CheckCases(n => n.EndsWith("_gltf"));

    [Test]
    public static void OlderBitstreamsAndMetadataMatchReferenceDecoder() => CheckCases(n => n.StartsWith("draco_"));

    [Test]
    public static void TestDataCoversEveryCodingPath()
    {
        var trace = typeof(DracoDecoder).Assembly.GetType("TarazedCad.Compression.Draco.DracoTrace")!;
        var seen = (HashSet<string>)trace.GetMethod("Start", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null)!;
        try
        {
            foreach (var n in CaseNames()) DracoDecoder.Decode(File.ReadAllBytes(DataFile(n + ".drc")));
        }
        finally { trace.GetMethod("Stop", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null); }
        string[] expected =
        {
            "bitstream-2.0", "bitstream-2.1", "bitstream-2.2", "metadata",
            "sequential", "indices-raw", "indices-compressed",
            "edgebreaker-standard", "edgebreaker-valence", "topology-split", "attribute-seam-connectivity",
            "traversal-depth-first", "traversal-prediction-degree",
            "symbols-tagged", "symbols-raw", "values-raw-integers",
            "SequentialAttributeDecoder", "SequentialIntegerAttributeDecoder", "SequentialQuantizationAttributeDecoder",
            "SequentialNormalAttributeDecoder",
            "DeltaPrediction", "ParallelogramPrediction", "MultiParallelogramPrediction", "ConstrainedMultiParallelogramPrediction",
            "TexCoordsPortablePrediction", "GeometricNormalPrediction",
            "WrapTransform", "OctahedronTransform", "OctahedronTransformCanonicalized",
        };
        var missing = expected.Where(e => !seen.Contains(e)).ToList();
        Assert.Empty(missing, "coding paths not exercised by the test data: " + string.Join(", ", missing));
        Console.WriteLine("       exercised: " + string.Join(", ", seen.OrderBy(s => s)));
    }

    [Test]
    public static void BoxBufferHasGltfSemantics()
    {
        // Box.gltf maps NORMAL to unique id 0 and POSITION to unique id 1; the accessors give a ±0.5 cube.
        var mesh = DracoDecoder.Decode(File.ReadAllBytes(DataFile("box_gltf.drc")));
        Assert.Equal(24, mesh.VertexCount);
        Assert.Equal(36, mesh.Indices.Length);
        var pos = mesh.ByUniqueId(1)!;
        var nrm = mesh.ByUniqueId(0)!;
        Assert.Equal(DracoAttributeType.Position, pos.Type);
        Assert.Equal(DracoAttributeType.Normal, nrm.Type);
        Assert.Null(mesh.ByUniqueId(7));
        for (int i = 0; i < pos.Values.Length; i++) Assert.Near(0.5, Math.Abs(pos.Values[i]), 1e-3);
        for (int t = 0; t < mesh.Indices.Length; t += 3)
        {
            int a = mesh.Indices[t], b = mesh.Indices[t + 1], c = mesh.Indices[t + 2];
            float P(int v, int k) => pos.Values[v * 3 + k];
            float ux = P(b, 0) - P(a, 0), uy = P(b, 1) - P(a, 1), uz = P(b, 2) - P(a, 2);
            float vx = P(c, 0) - P(a, 0), vy = P(c, 1) - P(a, 1), vz = P(c, 2) - P(a, 2);
            float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
            float dot = nx * nrm.Values[a * 3] + ny * nrm.Values[a * 3 + 1] + nz * nrm.Values[a * 3 + 2];
            Assert.True(dot > 0, $"triangle {t / 3} winds against its normals");
        }
    }

    [Test]
    public static void RejectsPointCloudsAndOldBitstreams()
    {
        var e = Assert.Throws<NotSupportedException>(() => DracoDecoder.Decode(File.ReadAllBytes(DataFile("pointcloud.drc"))));
        Assert.True(e.Message.Contains("point cloud"), e.Message);
        e = Assert.Throws<NotSupportedException>(() => DracoDecoder.Decode(File.ReadAllBytes(DataFile("old_v1_2.drc"))));
        Assert.True(e.Message.Contains("1.2"), e.Message);
        Assert.Throws<InvalidDataException>(() => DracoDecoder.Decode(ReadOnlySpan<byte>.Empty));
        Assert.Throws<InvalidDataException>(() => DracoDecoder.Decode("glTF"u8));
        Assert.Throws<InvalidDataException>(() => DracoDecoder.Decode("DRACO\u0002\u0002"u8));
        Assert.True(DracoDecoder.IsDraco(File.ReadAllBytes(DataFile("box_gltf.drc"))));
    }

    private static byte[] Varint(uint v)
    {
        var o = new List<byte>();
        do { byte b = (byte)(v & 0x7F); v >>= 7; o.Add(v != 0 ? (byte)(b | 0x80) : b); } while (v != 0);
        return o.ToArray();
    }

    [Test]
    public static void ImplausibleCountsAreRejectedBeforeDecoding()
    {
        // Edgebreaker header declaring a million faces whose traversal data holds only 16 bytes of symbols.
        var b = new List<byte>("DRACO"u8.ToArray()) { 2, 2, 1, 1, 0, 0, 0 };
        b.AddRange(Varint(600_000)); b.AddRange(Varint(1_000_000)); b.Add(0);
        b.AddRange(Varint(1_000_000)); b.AddRange(Varint(0)); b.AddRange(Varint(0));
        b.AddRange(Varint(16)); b.AddRange(new byte[16]);
        b.AddRange(new byte[] { 0x80, 0x01, 0x00 }); // start-face bit coder
        b.AddRange(new byte[8192]);
        var sw = Stopwatch.StartNew();
        var e = Assert.Throws<InvalidDataException>(() => DracoDecoder.Decode(b.ToArray()));
        Assert.True(e.Message.Contains("fewer traversal symbols"), e.Message);
        // Sequential header declaring more faces than the data could index.
        var s = new List<byte>("DRACO"u8.ToArray()) { 2, 2, 1, 0, 0, 0 };
        s.AddRange(Varint(50_000_000)); s.AddRange(Varint(3)); s.Add(1); s.AddRange(new byte[64]);
        e = Assert.Throws<InvalidDataException>(() => DracoDecoder.Decode(s.ToArray()));
        Assert.True(e.Message.Contains("faces"), e.Message);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"rejection took {sw.ElapsedMilliseconds} ms");
    }

    [Test]
    public static void CorruptOrTruncatedInputThrowsInvalidData()
    {
        var rng = new Random(20261101);
        var sw = Stopwatch.StartNew();
        int decoded = 0, rejected = 0;
        var unexpected = new List<string>();
        void Try(string name, byte[] data, string what)
        {
            try { DracoDecoder.Decode(data); decoded++; }
            catch (InvalidDataException) { rejected++; }
            catch (NotSupportedException) { rejected++; }
            catch (Exception ex) { if (unexpected.Count < 10) unexpected.Add($"{name} {what}: {ex.GetType().Name}: {ex.Message}"); }
        }
        foreach (var name in new[] { "sphere_l10_q11", "sphere_l5_q11", "sphere_preserve_order", "messy_l5", "ico_l0", "intpos_l8",
                                     "handmade_seq_raw", "avocado_gltf", "draco_test_nm_edgebreaker_1_0_0", "draco_test_nm_sequential_1_1_0",
                                     "draco_cube_att_sub_o_2" })
        {
            var data = File.ReadAllBytes(DataFile(name + ".drc"));
            for (int k = 0; k < 60; k++)
            {
                int len = (int)((long)data.Length * k / 60);
                Try(name, data[..len], $"truncated to {len}");
            }
            for (int k = 0; k < 250; k++)
            {
                var copy = (byte[])data.Clone();
                int flips = 1 + rng.Next(3);
                for (int f = 0; f < flips; f++)
                {
                    // Bias towards the header and connectivity, where sizes and counts live.
                    int at = rng.Next(2) == 0 ? rng.Next(Math.Min(copy.Length, 64)) : rng.Next(copy.Length);
                    copy[at] ^= (byte)(1 + rng.Next(255));
                }
                Try(name, copy, $"mutation {k}");
            }
        }
        Assert.Empty(unexpected);
        Assert.True(rejected > 0);
        Console.WriteLine($"       {rejected} rejected, {decoded} decoded without error, {sw.ElapsedMilliseconds} ms");
    }

    [Test]
    public static void DecodeThroughput()
    {
        // About a million triangles in total, mostly valence-coded with the slowest prediction schemes.
        var data = File.ReadAllBytes(DataFile("sphere_l10_q11.drc"));
        var data2 = File.ReadAllBytes(DataFile("intpos_l10.drc"));
        DracoDecoder.Decode(data);
        var sw = Stopwatch.StartNew();
        long faces = 0;
        while (faces < 1_000_000)
        {
            faces += DracoDecoder.Decode(data).Indices.Length / 3;
            faces += DracoDecoder.Decode(data2).Indices.Length / 3;
        }
        double seconds = sw.Elapsed.TotalSeconds;
        Console.WriteLine($"       {faces} triangles in {seconds:F2} s ({faces / seconds / 1e6:F2} M triangles/s)");
        Assert.True(seconds < 20, $"decoding {faces} triangles took {seconds:F1} s");
    }
}
