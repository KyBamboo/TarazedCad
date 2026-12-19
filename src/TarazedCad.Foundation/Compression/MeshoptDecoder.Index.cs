// Ported from meshoptimizer (https://github.com/zeux/meshoptimizer), src/indexcodec.cpp, version 1.3
// (commit f0a684f11ead064e176775c9b796f82a55910e92).
// meshoptimizer is distributed under the MIT License, Copyright (c) 2016-2026 Arseny Kapoulkine.
// The full license notice is in docs/notices/meshoptimizer.txt.

using System.Buffers.Binary;

namespace TarazedCad.Compression;

public static partial class MeshoptDecoder
{
    // Triangle index stream: header byte 0xE0 | version, one code byte per triangle, a variable-length data section
    // (extra code bytes and varint-coded indices), then a 16-byte "codeaux" lookup table. Index sequence stream:
    // header 0xD0 | version, one varint per index, then 4 bytes of padding.
    private const int IndexHeader = 0xe0;
    private const int SequenceHeader = 0xd0;

    /// <summary>
    /// Decodes a triangle index stream (<c>meshopt_decodeIndexBuffer</c>, codec versions 0 and 1) of
    /// <paramref name="count"/> indices (a multiple of 3) as little-endian 16-bit (<paramref name="indexSize"/> 2,
    /// truncating) or 32-bit (4) values into the start of <paramref name="destination"/>.
    /// </summary>
    public static void DecodeIndexBuffer(Span<byte> destination, int count, int indexSize, ReadOnlySpan<byte> source)
    {
        CheckIndexArguments(destination, count, indexSize);
        if (count % 3 != 0) throw new ArgumentException($"count {count} is not a multiple of 3", nameof(count));

        // the minimum valid encoding is header, 1 byte per triangle and a 16-byte codeaux table
        if (source.Length < 1 + count / 3 + 16) throw Truncated("triangle index");
        if ((source[0] & 0xf0) != IndexHeader) throw Invalid($"bad triangle index stream header 0x{source[0]:x2}");
        int version = source[0] & 0x0f;
        if (version > 1) throw Invalid($"unsupported triangle index codec version {version}");

        // the reference fills both FIFOs with ~0 before decoding; streams referencing unwritten entries read that value
        Span<uint> edgeFifo = stackalloc uint[32]; // 16 entries of (a, b)
        Span<uint> vertexFifo = stackalloc uint[16];
        edgeFifo.Fill(uint.MaxValue);
        vertexFifo.Fill(uint.MaxValue);
        int edgeOffset = 0, vertexOffset = 0;

        // The codec relies on the encoder having renumbered vertices in order of first use: "next" is the index the
        // next never-seen vertex will get. "last" is the most recent explicitly coded index, the base for delta-coded
        // ones. Both FIFOs are 16-entry ring buffers of recently used edges and vertices, addressed by distance back
        // from the newest entry.
        uint next = 0, last = 0;
        int fecmax = version >= 1 ? 13 : 15;

        int code = 1;
        int codeEnd = 1 + count / 3;
        int data = codeEnd;
        // each triangle reads at most 16 bytes of data (codeaux byte + three 5-byte varints); the 16-byte codeaux table
        // at the end of the stream doubles as the padding that makes this safe
        int dataSafeEnd = source.Length - 16;
        ReadOnlySpan<byte> codeauxTable = source.Slice(dataSafeEnd, 16);

        int output = 0;
        while (code < codeEnd)
        {
            // Code byte: below 0xF0 the triangle reuses a recent edge (high nibble = edge FIFO distance) and the low
            // nibble says where the third vertex comes from; 0xF0-0xFD is a triangle with no shared edge whose other
            // two vertices are described by codeaux table entry (low nibble); 0xFE/0xFF read a full codeaux byte from
            // the data section instead.
            int codetri = source[code++];

            if (codetri < 0xf0)
            {
                // edge from the edge FIFO + next, a FIFO vertex or a free index
                int fe = codetri >> 4;
                int ei = ((edgeOffset - 1 - fe) & 15) * 2;
                uint a = edgeFifo[ei], b = edgeFifo[ei + 1];
                uint c;

                // Third vertex: 0 = a new vertex (next); 1 up to fecmax - 1 = a vertex FIFO entry counted back from
                // the newest; larger values are explicit (below).
                int fec = codetri & 15;
                if (fec < fecmax)
                {
                    uint cf = vertexFifo[(vertexOffset - 1 - fec) & 15];
                    int fec0 = fec == 0 ? 1 : 0;
                    c = fec0 != 0 ? next : cf;
                    next += (uint)fec0;
                    vertexFifo[vertexOffset] = c;
                    vertexOffset = (vertexOffset + fec0) & 15;
                }
                else
                {
                    if (data > dataSafeEnd) throw Truncated("triangle index");
                    // version 1: 13 and 14 encode last - 1 and last + 1; 15 is an explicit delta-coded index
                    last = c = fec != 15 ? last + (uint)(fec * 2 - 27) : DecodeIndex(source, ref data, last);
                    vertexFifo[vertexOffset] = c;
                    vertexOffset = (vertexOffset + 1) & 15;
                }

                // Edges are pushed reversed (c, b rather than b, c): a neighbouring triangle with the same winding
                // runs along the shared edge in the opposite direction, so it can take (a, b) straight from the FIFO.
                PushEdge(edgeFifo, ref edgeOffset, c, b);
                PushEdge(edgeFifo, ref edgeOffset, a, c);
                WriteTriangle(destination, ref output, indexSize, a, b, c);
            }
            else if (codetri < 0xfe)
            {
                // fast path: feb/fec from the codeaux table (the table never holds 15 for valid streams)
                int codeaux = codeauxTable[codetri & 15];
                int feb = codeaux >> 4;
                int fec = codeaux & 15;

                // next is incremented for all three vertices before reading the FIFO, matching the encoder
                uint a = next++;

                uint bf = vertexFifo[(vertexOffset - feb) & 15];
                int feb0 = feb == 0 ? 1 : 0;
                uint b = feb0 != 0 ? next : bf;
                next += (uint)feb0;

                uint cf = vertexFifo[(vertexOffset - fec) & 15];
                int fec0 = fec == 0 ? 1 : 0;
                uint c = fec0 != 0 ? next : cf;
                next += (uint)fec0;

                WriteTriangle(destination, ref output, indexSize, a, b, c);

                PushVertex(vertexFifo, ref vertexOffset, a, 1);
                PushVertex(vertexFifo, ref vertexOffset, b, feb0);
                PushVertex(vertexFifo, ref vertexOffset, c, fec0);

                PushEdge(edgeFifo, ref edgeOffset, b, a);
                PushEdge(edgeFifo, ref edgeOffset, c, b);
                PushEdge(edgeFifo, ref edgeOffset, a, c);
            }
            else
            {
                if (data > dataSafeEnd) throw Truncated("triangle index");

                // slow path: a full codeaux byte instead of a table lookup
                int codeaux = source[data++];
                // 0xFE: the first vertex is new; 0xFF: it is an explicit delta-coded index.
                int fea = codetri == 0xfe ? 0 : 15;
                int feb = codeaux >> 4;
                int fec = codeaux & 15;

                // reset: codeaux 0 stored as a full byte restarts the next sequence
                if (codeaux == 0) next = 0;

                uint a = fea == 0 ? next++ : 0;
                uint b = feb == 0 ? next++ : vertexFifo[(vertexOffset - feb) & 15];
                uint c = fec == 0 ? next++ : vertexFifo[(vertexOffset - fec) & 15];

                if (fea == 15) last = a = DecodeIndex(source, ref data, last);
                if (feb == 15) last = b = DecodeIndex(source, ref data, last);
                if (fec == 15) last = c = DecodeIndex(source, ref data, last);

                WriteTriangle(destination, ref output, indexSize, a, b, c);

                PushVertex(vertexFifo, ref vertexOffset, a, 1);
                PushVertex(vertexFifo, ref vertexOffset, b, feb == 0 || feb == 15 ? 1 : 0);
                PushVertex(vertexFifo, ref vertexOffset, c, fec == 0 || fec == 15 ? 1 : 0);

                PushEdge(edgeFifo, ref edgeOffset, b, a);
                PushEdge(edgeFifo, ref edgeOffset, c, b);
                PushEdge(edgeFifo, ref edgeOffset, a, c);
            }
        }

        // all extra data must have been consumed, ending exactly at the codeaux table
        if (data != dataSafeEnd)
            throw Invalid($"triangle index stream has {dataSafeEnd - data} unexpected bytes before its tail");
    }

    /// <summary>
    /// Decodes an index sequence stream (<c>meshopt_decodeIndexSequence</c>) of <paramref name="count"/> indices as
    /// little-endian 16-bit (<paramref name="indexSize"/> 2, truncating) or 32-bit (4) values into the start of
    /// <paramref name="destination"/>.
    /// </summary>
    public static void DecodeIndexSequence(Span<byte> destination, int count, int indexSize, ReadOnlySpan<byte> source)
    {
        CheckIndexArguments(destination, count, indexSize);

        // the minimum valid encoding is header, 1 byte per index and a 4-byte tail
        if (source.Length < 1L + count + 4) throw Truncated("index sequence");
        if ((source[0] & 0xf0) != SequenceHeader) throw Invalid($"bad index sequence header 0x{source[0]:x2}");
        int version = source[0] & 0x0f;
        if (version > 1) throw Invalid($"unsupported index sequence codec version {version}");

        int data = 1;
        // each index reads at most 5 bytes; the 4-byte tail after dataSafeEnd makes that safe
        int dataSafeEnd = source.Length - 4;
        uint last0 = 0, last1 = 0;

        for (int i = 0; i < count; ++i)
        {
            if (data >= dataSafeEnd) throw Truncated("index sequence");

            uint v = DecodeVByte(source, ref data);

            // low bit selects one of two baselines; the rest is a zigzag delta from it
            uint current = v & 1;
            v >>= 1;
            uint d = (v >> 1) ^ (uint)-(int)(v & 1);
            uint index;
            if (current == 0) last0 = index = last0 + d;
            else last1 = index = last1 + d;

            if (indexSize == 2) BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(i * 2), (ushort)index);
            else BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(i * 4), index);
        }

        if (data != dataSafeEnd)
            throw Invalid($"index sequence has {dataSafeEnd - data} unexpected bytes before its tail");
    }

    private static void CheckIndexArguments(Span<byte> destination, int count, int indexSize)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count), count, "count must not be negative");
        if (indexSize != 2 && indexSize != 4) throw new ArgumentOutOfRangeException(nameof(indexSize), indexSize, "indexSize must be 2 or 4");
        if (destination.Length < (long)count * indexSize)
            throw new ArgumentException($"destination holds {destination.Length} bytes, {(long)count * indexSize} needed", nameof(destination));
    }

    private static void PushEdge(Span<uint> fifo, ref int offset, uint a, uint b)
    {
        fifo[offset * 2] = a;
        fifo[offset * 2 + 1] = b;
        offset = (offset + 1) & 15;
    }

    private static void PushVertex(Span<uint> fifo, ref int offset, uint v, int cond)
    {
        fifo[offset] = v;
        offset = (offset + cond) & 15;
    }

    private static void WriteTriangle(Span<byte> destination, ref int output, int indexSize, uint a, uint b, uint c)
    {
        if (indexSize == 2)
        {
            Span<byte> t = destination.Slice(output, 6);
            BinaryPrimitives.WriteUInt16LittleEndian(t, (ushort)a);
            BinaryPrimitives.WriteUInt16LittleEndian(t.Slice(2), (ushort)b);
            BinaryPrimitives.WriteUInt16LittleEndian(t.Slice(4), (ushort)c);
            output += 6;
        }
        else
        {
            Span<byte> t = destination.Slice(output, 12);
            BinaryPrimitives.WriteUInt32LittleEndian(t, a);
            BinaryPrimitives.WriteUInt32LittleEndian(t.Slice(4), b);
            BinaryPrimitives.WriteUInt32LittleEndian(t.Slice(8), c);
            output += 12;
        }
    }

    // Callers guarantee at least 5 readable bytes at data.
    private static uint DecodeVByte(ReadOnlySpan<byte> source, ref int data)
    {
        // Variable-length integer (LEB128 style): 7 bits per byte, least significant group first, high bit set on
        // every byte except the last.
        uint lead = source[data++];
        if (lead < 128) return lead;

        // up to 4 extra bytes; the loop always terminates, which matters for malformed data
        uint result = lead & 127;
        int shift = 7;
        for (int i = 0; i < 4; ++i)
        {
            uint group = source[data++];
            result |= (group & 127) << shift;
            shift += 7;
            if (group < 128) break;
        }
        return result;
    }

    // Explicit index: a zigzag-coded signed delta from the previous explicit index.
    private static uint DecodeIndex(ReadOnlySpan<byte> source, ref int data, uint last)
    {
        uint v = DecodeVByte(source, ref data);
        uint d = (v >> 1) ^ (uint)-(int)(v & 1);
        return last + d;
    }
}
