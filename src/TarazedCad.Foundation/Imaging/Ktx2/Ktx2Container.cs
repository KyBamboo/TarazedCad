// KTX 2.0 container reader, written from the Khronos KTX File Format Specification 2.0 and the Khronos Data Format
// Specification 1.3 (basic data format descriptor block).

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using TarazedCad.Compression;

namespace TarazedCad.Imaging;

/// <summary>DFD colour models used by the decoder (Khronos Data Format Specification, khr_df_model_e).</summary>
internal enum Ktx2ColorModel
{
    Unspecified = 0,
    Rgbsda = 1,
    Astc = 162,
    Etc1s = 163,
    UastcLdr4x4 = 166,
    UastcHdr4x4 = 167,
}

/// <summary>A parsed KTX2 file: header, level index, the basic data format descriptor and key/value data.</summary>
internal sealed class Ktx2Container
{
    // supercompressionScheme values. "Supercompression" is lossless compression applied on top of the (possibly
    // block-compressed) texel data of each mip level.
    public const int SchemeNone = 0, SchemeBasisLz = 1, SchemeZstd = 2, SchemeZlib = 3;
    private const int HeaderSize = 80, LevelEntrySize = 24;

    // The 12-byte file identifier: "«KTX 20»\r\n\x1A\n".
    private static ReadOnlySpan<byte> Identifier => new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A };

    public readonly byte[] Data;
    public readonly uint VkFormat;
    public readonly int TypeSize, Width, Height, Depth, LayerCount, FaceCount, LevelCount, Scheme;
    public readonly long SgdOffset, SgdLength;
    public readonly (long Offset, long Length, long UncompressedLength)[] Levels;

    // Basic DFD block
    public readonly Ktx2ColorModel ColorModel;
    public readonly int ColorPrimaries, TransferFunction, DfdFlags;
    public readonly int BlockWidth, BlockHeight;
    /// <summary>Channel id (low 4 bits of channelType) of each sample, in sample order.</summary>
    public readonly int[] SampleChannels;
    public readonly int[] SampleBitOffsets, SampleBitLengths;

    public readonly Dictionary<string, byte[]> KeyValues = new(StringComparer.Ordinal);

    public bool IsSrgb => TransferFunction == 2;

    public static bool HasIdentifier(ReadOnlySpan<byte> data) => data.Length >= Identifier.Length && data[..Identifier.Length].SequenceEqual(Identifier);

    public Ktx2Container(byte[] data)
    {
        Data = data;
        if (data.Length < HeaderSize || !HasIdentifier(data)) throw new InvalidDataException("Not a KTX2 file.");
        // Header after the identifier: nine uint32 fields (vkFormat .. supercompressionScheme), then the byte offset
        // and length of the data format descriptor and of the key/value data (uint32 each) and of the
        // supercompression global data (uint64 each): 80 bytes in all.
        var h = data.AsSpan(12);
        VkFormat = U32(h, 0);
        TypeSize = Int(U32(h, 4), "typeSize");
        Width = Int(U32(h, 8), "pixelWidth");
        Height = Int(U32(h, 12), "pixelHeight");
        Depth = Int(U32(h, 16), "pixelDepth");
        LayerCount = Int(U32(h, 20), "layerCount");
        FaceCount = Int(U32(h, 24), "faceCount");
        LevelCount = Int(U32(h, 28), "levelCount");
        Scheme = Int(U32(h, 32), "supercompressionScheme");
        uint dfdOffset = U32(h, 36), dfdLength = U32(h, 40), kvdOffset = U32(h, 44), kvdLength = U32(h, 48);
        ulong sgdOffset = U64(h, 52), sgdLength = U64(h, 60);

        if (Width == 0) throw new InvalidDataException("KTX2 pixelWidth is 0.");
        if (Width > 1 << 16 || Height > 1 << 16 || Depth > 1 << 16) throw new InvalidDataException("KTX2 image dimensions are too large.");
        if (FaceCount != 1 && FaceCount != 6) throw new InvalidDataException($"KTX2 faceCount {FaceCount} is invalid.");
        if (Depth > 0) throw new NotSupportedException("3D KTX2 textures are not supported.");
        if (Height == 0) Height = 1;                                   // 1D texture
        if (LayerCount > 1 << 16) throw new InvalidDataException("KTX2 layerCount is too large.");
        int maxLevels = 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Max(Width, Height));
        if (LevelCount > maxLevels) throw new InvalidDataException($"KTX2 levelCount {LevelCount} is too large for a {Width}x{Height} image.");
        if (Scheme > SchemeZlib) throw new NotSupportedException($"KTX2 supercompression scheme {Scheme} is not supported.");

        int n = Math.Max(LevelCount, 1);
        if (HeaderSize + (long)n * LevelEntrySize > data.Length) throw new InvalidDataException("KTX2 level index is truncated.");
        Levels = new (long, long, long)[n];
        for (int i = 0; i < n; i++)
        {
            // Level index entry: byteOffset, byteLength, uncompressedByteLength (uint64 each). Level 0 is the
            // full-size image.
            var e = data.AsSpan(HeaderSize + i * LevelEntrySize);
            ulong off = U64(e, 0), len = U64(e, 8), ulen = U64(e, 16);
            if (off > (ulong)data.Length || len > (ulong)data.Length - off) throw new InvalidDataException($"KTX2 level {i} lies outside the file.");
            if (ulen > int.MaxValue) throw new InvalidDataException($"KTX2 level {i} is too large.");
            Levels[i] = ((long)off, (long)len, (long)ulen);
        }

        if (sgdLength != 0 && (sgdOffset > (ulong)data.Length || sgdLength > (ulong)data.Length - sgdOffset))
            throw new InvalidDataException("KTX2 supercompression global data lies outside the file.");
        SgdOffset = (long)sgdOffset;
        SgdLength = (long)sgdLength;

        // ---- data format descriptor (only the first, basic, block is used)
        if (dfdLength < 4 + 24 || dfdOffset > data.Length || dfdLength > data.Length - dfdOffset)
            throw new InvalidDataException("KTX2 data format descriptor is missing or lies outside the file.");
        var dfd = data.AsSpan((int)dfdOffset, (int)dfdLength);
        if (U32(dfd, 0) != dfdLength) throw new InvalidDataException("KTX2 dfdTotalSize does not match dfdByteLength.");
        var blk = dfd[4..];
        // Basic descriptor block (Khronos Data Format Specification section 5): word 0 = vendorId (17 bits, 0 =
        // Khronos) and descriptorType (15 bits, 0 = basic); then versionNumber and descriptorBlockSize (16 bits
        // each); then colorModel, colorPrimaries, transferFunction (1 linear, 2 sRGB) and flags; then texel block
        // dimensions minus 1 and 8 bytesPlane entries; then one 16-byte sample entry per channel from byte 24.
        uint vendorType = U32(blk, 0);
        int blockSize = BinaryPrimitives.ReadUInt16LittleEndian(blk[6..]);
        if ((vendorType & 0x1FFFF) != 0 || (vendorType >> 17) != 0)
            throw new InvalidDataException("KTX2 file does not start with a Khronos basic data format descriptor block.");
        if (blockSize < 24 || blockSize > blk.Length || (blockSize - 24) % 16 != 0) throw new InvalidDataException("KTX2 basic DFD block size is invalid.");
        ColorModel = (Ktx2ColorModel)blk[8];
        ColorPrimaries = blk[9];
        TransferFunction = blk[10];
        DfdFlags = blk[11];
        BlockWidth = blk[12] + 1;
        BlockHeight = blk[13] + 1;
        int samples = (blockSize - 24) / 16;
        SampleChannels = new int[samples];
        SampleBitOffsets = new int[samples];
        SampleBitLengths = new int[samples];
        for (int i = 0; i < samples; i++)
        {
            var s = blk.Slice(24 + 16 * i, 16);
            // Sample entry: bitOffset (16 bits), bitLength - 1 (8), channelType (8: low 4 bits channel id, high 4
            // flags), then sample positions and the lower/upper value range, which are not needed here.
            SampleBitOffsets[i] = BinaryPrimitives.ReadUInt16LittleEndian(s);
            SampleBitLengths[i] = s[2] + 1;
            SampleChannels[i] = s[3] & 15;
        }

        // ---- key/value data
        if (kvdLength != 0)
        {
            if (kvdOffset > data.Length || kvdLength > data.Length - kvdOffset) throw new InvalidDataException("KTX2 key/value data lies outside the file.");
            var kvd = data.AsSpan((int)kvdOffset, (int)kvdLength);
            int p = 0;
            while (p + 4 <= kvd.Length)
            {
                // Each entry: uint32 byte length, then a NUL-terminated UTF-8 key and the value, padded to a multiple
                // of 4 bytes.
                uint len = U32(kvd, p);
                p += 4;
                if (len > (uint)(kvd.Length - p)) throw new InvalidDataException("KTX2 key/value entry is truncated.");
                var entry = kvd.Slice(p, (int)len);
                int nul = entry.IndexOf((byte)0);
                if (nul < 0) throw new InvalidDataException("KTX2 key is not NUL-terminated.");
                KeyValues.TryAdd(Encoding.UTF8.GetString(entry[..nul]), entry[(nul + 1)..].ToArray());
                p += (int)len;
                p = (p + 3) & ~3;
            }
        }
    }

    /// <summary>The value of a string key without its terminating NUL, or null.</summary>
    public string? GetString(string key)
    {
        if (!KeyValues.TryGetValue(key, out var v)) return null;
        int nul = Array.IndexOf(v, (byte)0);
        return Encoding.UTF8.GetString(v, 0, nul < 0 ? v.Length : nul);
    }

    /// <summary>Raw (still BasisLZ-coded, if that scheme is used) bytes of a level as stored in the file.</summary>
    public ReadOnlySpan<byte> StoredLevel(int level) => Data.AsSpan((int)Levels[level].Offset, (int)Levels[level].Length);

    /// <summary>Number of images (layers × faces) stored in each level.</summary>
    public long ImagesPerLevel => (long)Math.Max(LayerCount, 1) * FaceCount;

    /// <summary>
    /// The bytes of a level after undoing Zstandard/ZLIB supercompression (for no supercompression, the stored bytes).
    /// <paramref name="imageLength"/> is the size of one image (layer/face) of the level, which must be present; the
    /// uncompressed length may not exceed the size of all the level's images, which bounds the allocation.
    /// </summary>
    public ReadOnlySpan<byte> LevelData(int level, long imageLength)
    {
        var stored = StoredLevel(level);
        long ulen = Levels[level].UncompressedLength, levelLength = imageLength * ImagesPerLevel;
        switch (Scheme)
        {
            case SchemeNone:
                if (stored.Length < imageLength) throw new InvalidDataException($"KTX2 level {level} is too short.");
                return stored;
            case SchemeZstd:
            case SchemeZlib:
            {
                if (ulen < imageLength) throw new InvalidDataException($"KTX2 level {level} uncompressedByteLength is too small.");
                if (ulen > levelLength) throw new InvalidDataException($"KTX2 level {level} uncompressedByteLength exceeds the level's size.");
                var outBuf = new byte[ulen];
                int got;
                if (Scheme == SchemeZstd)
                {
                    try { got = ZstdDecoder.Decompress(stored, outBuf); }
                    catch (ArgumentException) { throw new InvalidDataException($"KTX2 level {level} decompresses to more than uncompressedByteLength."); }
                }
                else got = Inflate(stored, outBuf);
                if (got != ulen) throw new InvalidDataException($"KTX2 level {level} decompressed to {got} bytes, expected {ulen}.");
                return outBuf;
            }
            default:
                throw new NotSupportedException($"KTX2 supercompression scheme {Scheme} is not supported.");
        }
    }

    private static int Inflate(ReadOnlySpan<byte> src, byte[] dst)
    {
        try
        {
            using var ms = new MemoryStream(src.ToArray(), false);
            using var z = new ZLibStream(ms, CompressionMode.Decompress);
            int total = 0;
            while (total < dst.Length)
            {
                int r = z.Read(dst, total, dst.Length - total);
                if (r == 0) break;
                total += r;
            }
            if (total == dst.Length && z.ReadByte() >= 0) throw new InvalidDataException("ZLIB level data is longer than uncompressedByteLength.");
            return total;
        }
        catch (InvalidDataException) { throw; }
        catch (Exception e) when (e is IOException or NotSupportedException) { throw new InvalidDataException("Corrupt ZLIB level data: " + e.Message, e); }
    }

    private static uint U32(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadUInt32LittleEndian(s[o..]);
    private static ulong U64(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadUInt64LittleEndian(s[o..]);

    private static int Int(uint v, string what) => v <= int.MaxValue ? (int)v : throw new InvalidDataException($"KTX2 {what} is out of range.");
}
