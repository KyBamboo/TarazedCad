// Ported from meshoptimizer (https://github.com/zeux/meshoptimizer), src/vertexcodec.cpp, version 1.3
// (commit f0a684f11ead064e176775c9b796f82a55910e92).
// meshoptimizer is distributed under the MIT License, Copyright (c) 2016-2026 Arseny Kapoulkine.
// The full license notice is in docs/notices/meshoptimizer.txt.

using System.Numerics;

namespace TarazedCad.Compression;

/// <summary>
/// Decoder for meshoptimizer-compressed buffer views, as used by the glTF extensions <c>EXT_meshopt_compression</c> and
/// <c>KHR_meshopt_compression</c>: the attribute codec (versions 0 and 1, including v1 control and channel modes), the
/// triangle index codec (versions 0 and 1), the index sequence codec and the octahedral, quaternion, exponential and
/// colour filters.
/// <para>
/// This is a scalar port of meshoptimizer's reference decoder. Decoded bytes are identical to
/// <c>meshopt_decodeVertexBuffer</c>, <c>meshopt_decodeIndexBuffer</c> and <c>meshopt_decodeIndexSequence</c>; the
/// filters reproduce meshoptimizer's scalar code path bit for bit (its SIMD paths may differ by one unit in the last
/// place, which the extension specification allows). Streams the reference rejects throw
/// <see cref="InvalidDataException"/>; invalid call arguments throw <see cref="ArgumentException"/>.
/// </para>
/// All methods are thread-safe and allocate nothing except the result array of <see cref="Decode"/>.
/// </summary>
public static partial class MeshoptDecoder
{
    // Attribute stream layout (vertex codec, described in the KHR_meshopt_compression specification): one header byte
    // 0xA0 | version, then the vertices in blocks of up to 256, then a tail holding the "last vertex" that seeds the
    // delta prediction (plus, in version 1, one channel-mode byte per 4 bytes of stride), padded to a minimum size so
    // group decoding may always read 24 bytes ahead without running off the end.
    private const int VertexHeader = 0xa0;
    private const int VertexBlockSizeBytes = 8192;
    private const int VertexBlockMaxSize = 256;
    private const int ByteGroupSize = 16;
    private const int ByteGroupDecodeLimit = 24;
    private const int TailMinSizeV0 = 32;
    private const int TailMinSizeV1 = 24;

    // Bit widths selected by a group's 2-bit header: [0..3] version 0, [4..7] version 1 control mode 0,
    // [8..11] version 1 control mode 1.
    private static ReadOnlySpan<byte> GroupBits => new byte[] { 0, 2, 4, 8, 0, 1, 2, 4, 1, 2, 4, 8 };

    /// <summary>
    /// Decodes a compressed glTF buffer view. <paramref name="mode"/> is the extension's <c>mode</c>
    /// (<c>"ATTRIBUTES"</c>, <c>"TRIANGLES"</c> or <c>"INDICES"</c>) and <paramref name="filter"/> its <c>filter</c>
    /// (<c>"NONE"</c>, <c>"OCTAHEDRAL"</c>, <c>"QUATERNION"</c>, <c>"EXPONENTIAL"</c> or <c>"COLOR"</c>; null means
    /// <c>"NONE"</c>). Returns <paramref name="count"/> × <paramref name="byteStride"/> bytes with the filter applied.
    /// Because all parameters come from the file, every violation of the extension's validity rules (unknown mode or
    /// filter, bad stride or count) is reported as <see cref="InvalidDataException"/>, like a malformed stream.
    /// </summary>
    public static byte[] Decode(ReadOnlySpan<byte> source, int count, int byteStride, string mode, string filter = "NONE")
    {
        filter ??= "NONE";
        if (count < 0) throw Invalid($"count {count} is negative");
        if (byteStride <= 0) throw Invalid($"byteStride {byteStride} is not positive");
        long size = (long)count * byteStride;
        if (size > Array.MaxLength) throw Invalid($"decoded size {size} bytes is too large");

        switch (mode)
        {
            case "ATTRIBUTES":
            {
                if (byteStride % 4 != 0 || byteStride > 256)
                    throw Invalid($"ATTRIBUTES byteStride {byteStride} must be a multiple of 4 between 4 and 256");
                CheckFilterStride(filter, byteStride);
                // reject before allocating: a stream can't describe more elements than its size allows
                if (source.Length < MinVertexStreamSize(source, count, byteStride))
                    throw Invalid($"compressed attribute data ({source.Length} bytes) is too short for {count} elements");
                var result = new byte[size];
                DecodeVertexBuffer(result, count, byteStride, source);
                switch (filter)
                {
                    case "OCTAHEDRAL": DecodeFilterOct(result, count, byteStride); break;
                    case "QUATERNION": DecodeFilterQuat(result, count, byteStride); break;
                    case "EXPONENTIAL": DecodeFilterExp(result, count, byteStride); break;
                    case "COLOR": DecodeFilterColor(result, count, byteStride); break;
                }
                return result;
            }
            case "TRIANGLES":
            {
                if (count % 3 != 0) throw Invalid($"TRIANGLES count {count} is not a multiple of 3");
                CheckIndexParameters(mode, byteStride, filter);
                if (source.Length < 1 + count / 3 + 16)
                    throw Invalid($"compressed triangle data ({source.Length} bytes) is too short for {count} indices");
                var result = new byte[size];
                DecodeIndexBuffer(result, count, byteStride, source);
                return result;
            }
            case "INDICES":
            {
                CheckIndexParameters(mode, byteStride, filter);
                if (source.Length < 1L + count + 4)
                    throw Invalid($"compressed index data ({source.Length} bytes) is too short for {count} indices");
                var result = new byte[size];
                DecodeIndexSequence(result, count, byteStride, source);
                return result;
            }
            default:
                throw Invalid($"unknown mode '{mode}'");
        }
    }

    private static void CheckFilterStride(string filter, int byteStride)
    {
        bool ok = filter switch
        {
            "NONE" => true,
            "OCTAHEDRAL" or "COLOR" => byteStride == 4 || byteStride == 8,
            "QUATERNION" => byteStride == 8,
            "EXPONENTIAL" => byteStride % 4 == 0,
            _ => throw Invalid($"unknown filter '{filter}'"),
        };
        if (!ok) throw Invalid($"filter {filter} does not allow byteStride {byteStride}");
    }

    private static void CheckIndexParameters(string mode, int byteStride, string filter)
    {
        if (byteStride != 2 && byteStride != 4) throw Invalid($"{mode} byteStride {byteStride} must be 2 or 4");
        if (filter != "NONE") throw Invalid($"{mode} data cannot use filter '{filter}'");
    }

    /// <summary>Smallest stream that can hold <paramref name="count"/> elements (all-zero blocks), or 0 if the header is bad.</summary>
    private static long MinVertexStreamSize(ReadOnlySpan<byte> source, int count, int stride)
    {
        if (source.Length == 0 || (source[0] & 0xf0) != VertexHeader || (source[0] & 0x0f) > 1) return 0;
        int version = source[0] & 0x0f;
        int blockSize = GetVertexBlockSize(stride);
        long fullBlocks = count / blockSize;
        int rest = count % blockSize;
        // Version 0 needs at least the group headers (2 bits per 16-byte group) for each of the stride byte streams;
        // version 1 needs at least its control bytes, since control mode 2 encodes a whole byte stream as zeros in no
        // bytes.
        long perBlock(int n) => version == 0 ? (long)stride * ((((n + ByteGroupSize - 1) / ByteGroupSize) + 3) / 4) : stride / 4;
        long blocks = fullBlocks * perBlock(blockSize) + (rest > 0 ? perBlock(rest) : 0);
        return 1 + blocks + TailPadSize(stride, version);
    }

    private static int TailPadSize(int stride, int version)
    {
        int tailSize = stride + (version == 0 ? 0 : stride / 4);
        int tailSizeMin = version == 0 ? TailMinSizeV0 : TailMinSizeV1;
        return tailSize < tailSizeMin ? tailSizeMin : tailSize;
    }

    // The block size is implicitly part of the format: a whole number of 16-element groups that fits in 8 KB, at most 256.
    private static int GetVertexBlockSize(int vertexSize)
    {
        int result = (VertexBlockSizeBytes / vertexSize) & ~(ByteGroupSize - 1);
        return result < VertexBlockMaxSize ? result : VertexBlockMaxSize;
    }

    /// <summary>
    /// Decodes an attribute stream (<c>meshopt_decodeVertexBuffer</c>) of <paramref name="count"/> elements of
    /// <paramref name="byteStride"/> bytes (a multiple of 4, at most 256) into the start of <paramref name="destination"/>.
    /// <paramref name="source"/> must be exactly the encoded stream (its tail is located from the end).
    /// </summary>
    public static void DecodeVertexBuffer(Span<byte> destination, int count, int byteStride, ReadOnlySpan<byte> source)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count), count, "count must not be negative");
        if (byteStride <= 0 || byteStride > 256 || byteStride % 4 != 0)
            throw new ArgumentOutOfRangeException(nameof(byteStride), byteStride, "byteStride must be a multiple of 4 between 4 and 256");
        if (destination.Length < (long)count * byteStride)
            throw new ArgumentException($"destination holds {destination.Length} bytes, {(long)count * byteStride} needed", nameof(destination));

        if (source.Length < 1) throw Invalid("attribute stream is empty");
        int header = source[0];
        if ((header & 0xf0) != VertexHeader) throw Invalid($"bad attribute stream header 0x{header:x2}");
        int version = header & 0x0f;
        if (version > 1) throw Invalid($"unsupported attribute codec version {version}");

        int tailSize = byteStride + (version == 0 ? 0 : byteStride / 4);
        int tailSizePad = TailPadSize(byteStride, version);
        if (source.Length - 1 < tailSizePad) throw Truncated("attribute");

        // The tail sits at the very end of the stream, after any padding; its first byteStride bytes are the initial
        // predictor (the "previous vertex" for the first element).
        ReadOnlySpan<byte> tail = source.Slice(source.Length - tailSize);
        Span<byte> lastVertex = stackalloc byte[256];
        tail.Slice(0, byteStride).CopyTo(lastVertex);
        ReadOnlySpan<byte> channels = version == 0 ? default : tail.Slice(byteStride, byteStride / 4);

        Span<byte> buffer = stackalloc byte[VertexBlockMaxSize * 4];
        int blockSize = GetVertexBlockSize(byteStride);
        int pos = 1;

        for (int offset = 0; offset < count; offset += blockSize)
        {
            int n = count - offset < blockSize ? count - offset : blockSize;
            pos = DecodeVertexBlock(source, pos, destination.Slice(offset * byteStride, n * byteStride), n, byteStride,
                lastVertex, channels, version, buffer);
        }

        if (source.Length - pos != tailSizePad)
            throw Invalid($"attribute stream has {source.Length - pos - tailSizePad} unexpected bytes before its tail");
    }

    /// <summary>
    /// Decodes one block of <paramref name="n"/> elements. The encoder transposed the block so that byte j of every
    /// element forms one byte stream; each 4-byte channel's four streams are decoded into <paramref name="buffer"/>
    /// and then un-delta'd into <paramref name="dst"/> against <paramref name="lastVertex"/>, which ends up holding
    /// this block's last element as the predictor for the next block.
    /// </summary>
    private static int DecodeVertexBlock(ReadOnlySpan<byte> src, int pos, Span<byte> dst, int n, int stride,
        Span<byte> lastVertex, ReadOnlySpan<byte> channels, int version, Span<byte> buffer)
    {
        int aligned = (n + ByteGroupSize - 1) & ~(ByteGroupSize - 1);

        int controlSize = version == 0 ? 0 : stride / 4;
        if (src.Length - pos < controlSize) throw Truncated("attribute");
        int controlPos = pos;
        pos += controlSize;

        for (int k = 0; k < stride; k += 4)
        {
            // Version 1 control byte: 2 bits per byte stream (low bits for byte 0). 0 and 1 pick one of two bit-width
            // tables for group coding, 2 means all zero, 3 means stored raw.
            int ctrlByte = version == 0 ? 0 : src[controlPos + k / 4];

            // byte j of the channel decodes into buffer[j * n ..]; the group padding overlaps the next byte's
            // start but is overwritten before use, as in the reference
            for (int j = 0; j < 4; ++j)
            {
                int ctrl = (ctrlByte >> (j * 2)) & 3;
                Span<byte> target = buffer.Slice(j * n, aligned);

                if (ctrl == 3)
                {
                    // literal encoding
                    if (src.Length - pos < n) throw Truncated("attribute");
                    src.Slice(pos, n).CopyTo(target);
                    pos += n;
                }
                else if (ctrl == 2)
                {
                    // zero encoding
                    target.Slice(0, n).Clear();
                }
                else
                {
                    pos = DecodeBytes(src, pos, target, aligned, version == 0 ? 0 : 4 + 4 * ctrl);
                }
            }

            // Channel mode byte from the tail: low 2 bits select the delta type, the high nibble the XOR rotation
            // amount (the decoder rotates by 32 minus it, undoing the encoder's rotation).
            int channel = version == 0 ? 0 : channels[k / 4];
            switch (channel & 3)
            {
                case 0: DecodeDeltas8(buffer, dst, n, stride, k, lastVertex); break;
                case 1: DecodeDeltas16(buffer, dst, n, stride, k, lastVertex); break;
                case 2: DecodeDeltasXor(buffer, dst, n, stride, k, lastVertex, (32 - (channel >> 4)) & 31); break;
                default: throw Invalid($"invalid attribute channel mode 0x{channel:x2}");
            }
        }

        dst.Slice((n - 1) * stride, stride).CopyTo(lastVertex);
        return pos;
    }

    private static int DecodeBytes(ReadOnlySpan<byte> src, int pos, Span<byte> buffer, int size, int bitsBase)
    {
        // A byte stream is coded in groups of 16 values. A header of 2 bits per group (four groups per byte, low bits
        // first) selects each group's bit width from the version's table; the packed groups follow the header.
        int groups = size / ByteGroupSize;
        int headerSize = (groups + 3) / 4;
        if (src.Length - pos < headerSize) throw Truncated("attribute");
        ReadOnlySpan<byte> header = src.Slice(pos, headerSize);
        pos += headerSize;
        ReadOnlySpan<byte> bitsTable = GroupBits.Slice(bitsBase, 4);

        for (int g = 0; g < groups; ++g)
        {
            // every group decodes from at most 24 bytes (the tail guarantees this much padding for valid streams)
            if (src.Length - pos < ByteGroupDecodeLimit) throw Truncated("attribute");
            int bits = bitsTable[(header[g >> 2] >> ((g & 3) * 2)) & 3];
            pos += DecodeBytesGroup(src.Slice(pos, ByteGroupDecodeLimit), buffer.Slice(g * ByteGroupSize, ByteGroupSize), bits);
        }

        return pos;
    }

    /// <summary>Decodes 16 byte deltas of the given bit width; returns the number of bytes consumed (at most 24).</summary>
    private static int DecodeBytesGroup(ReadOnlySpan<byte> data, Span<byte> buffer, int bits)
    {
        switch (bits)
        {
            case 0:
                buffer.Clear();
                return 0;
            case 8:
                data.Slice(0, ByteGroupSize).CopyTo(buffer);
                return ByteGroupSize;
            case 1:
            {
                // two bytes of 1-bit values, least significant bit first; a set bit (the sentinel) takes the next extra byte
                int sel = data[0] | (data[1] << 8);
                int v = 2;
                for (int i = 0; i < 16; ++i)
                {
                    int enc = (sel >> i) & 1;
                    buffer[i] = enc != 0 ? data[v] : (byte)0;
                    v += enc;
                }
                return v;
            }
            case 2:
            {
                // four bytes of 2-bit values, most significant first; 3 is the sentinel for an extra byte
                uint sel = (uint)(data[0] << 24 | data[1] << 16 | data[2] << 8 | data[3]);
                int v = 4;
                for (int i = 0; i < 16; ++i)
                {
                    int enc = (int)(sel >> 30);
                    sel <<= 2;
                    int esc = enc == 3 ? 1 : 0;
                    buffer[i] = esc != 0 ? data[v] : (byte)enc;
                    v += esc;
                }
                return v;
            }
            case 4:
            {
                // eight bytes of 4-bit values, most significant first; 15 is the sentinel for an extra byte
                ulong sel = (ulong)data[0] << 56 | (ulong)data[1] << 48 | (ulong)data[2] << 40 | (ulong)data[3] << 32 |
                            (ulong)data[4] << 24 | (ulong)data[5] << 16 | (ulong)data[6] << 8 | data[7];
                int v = 8;
                for (int i = 0; i < 16; ++i)
                {
                    int enc = (int)(sel >> 60);
                    sel <<= 4;
                    int esc = enc == 15 ? 1 : 0;
                    buffer[i] = esc != 0 ? data[v] : (byte)enc;
                    v += esc;
                }
                return v;
            }
            default:
                throw new InvalidOperationException("unreachable");
        }
    }

    // Zigzag coding maps signed deltas to unsigned values 0, -1, 1, -2, 2 ... -> 0, 1, 2, 3, 4 ... so small deltas of
    // either sign get small codes; (d >> 1) ^ -(d & 1) undoes it. Each value is the previous element's value plus the
    // delta.
    // Channel mode 0: zigzag byte deltas.
    private static void DecodeDeltas8(ReadOnlySpan<byte> buffer, Span<byte> dst, int n, int stride, int k, ReadOnlySpan<byte> lastVertex)
    {
        for (int j = 0; j < 4; ++j)
        {
            ReadOnlySpan<byte> deltas = buffer.Slice(j * n, n);
            int p = lastVertex[k + j];
            int o = k + j;
            for (int i = 0; i < deltas.Length; ++i)
            {
                int d = deltas[i];
                p = (p + ((d >> 1) ^ -(d & 1))) & 0xff;
                dst[o] = (byte)p;
                o += stride;
            }
        }
    }

    // Channel mode 1: zigzag 16-bit deltas (little-endian), byte streams 0/1 and 2/3.
    private static void DecodeDeltas16(ReadOnlySpan<byte> buffer, Span<byte> dst, int n, int stride, int k, ReadOnlySpan<byte> lastVertex)
    {
        for (int h = 0; h < 4; h += 2)
        {
            ReadOnlySpan<byte> lo = buffer.Slice(h * n, n);
            ReadOnlySpan<byte> hi = buffer.Slice((h + 1) * n, n);
            int p = lastVertex[k + h] | (lastVertex[k + h + 1] << 8);
            int o = k + h;
            for (int i = 0; i < lo.Length; ++i)
            {
                int d = lo[i] | (hi[i] << 8);
                p = (p + ((d >> 1) ^ -(d & 1))) & 0xffff;
                dst[o] = (byte)p;
                dst[o + 1] = (byte)(p >> 8);
                o += stride;
            }
        }
    }

    // Channel mode 2: 32-bit XOR deltas with a rotation (little-endian), byte streams 0..3.
    private static void DecodeDeltasXor(ReadOnlySpan<byte> buffer, Span<byte> dst, int n, int stride, int k, ReadOnlySpan<byte> lastVertex, int rot)
    {
        ReadOnlySpan<byte> b0 = buffer.Slice(0, n), b1 = buffer.Slice(n, n), b2 = buffer.Slice(2 * n, n), b3 = buffer.Slice(3 * n, n);
        uint p = (uint)(lastVertex[k] | lastVertex[k + 1] << 8 | lastVertex[k + 2] << 16 | lastVertex[k + 3] << 24);
        int o = k;
        for (int i = 0; i < b0.Length; ++i)
        {
            uint v = (uint)(b0[i] | b1[i] << 8 | b2[i] << 16 | b3[i] << 24);
            p ^= BitOperations.RotateLeft(v, rot);
            Span<byte> e = dst.Slice(o, 4);
            e[0] = (byte)p;
            e[1] = (byte)(p >> 8);
            e[2] = (byte)(p >> 16);
            e[3] = (byte)(p >> 24);
            o += stride;
        }
    }

    private static InvalidDataException Invalid(string message) => new("meshopt: " + message);

    private static InvalidDataException Truncated(string what) => new($"meshopt: {what} stream is truncated");
}
