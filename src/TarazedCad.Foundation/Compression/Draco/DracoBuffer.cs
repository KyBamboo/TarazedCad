// Ported from Draco (https://github.com/google/draco): core/decoder_buffer.{h,cc}, core/varint_decoding.h,
// core/bit_utils.h. Copyright 2016 The Draco Authors. Licensed under the Apache License, Version 2.0
// (see docs/notices/draco.txt). C# port and modifications for TarazedCad.

using System.Buffers.Binary;

namespace TarazedCad.Compression.Draco;

/// <summary>
/// Read cursor over the Draco bitstream (Draco's DecoderBuffer). All reads are bounds checked and throw
/// <see cref="InvalidDataException"/> on truncated data. Instances are copied with <see cref="Clone"/> where the
/// reference implementation copies a DecoderBuffer by value.
/// </summary>
internal sealed class DracoBuffer
{
    public readonly byte[] Data;
    private int _start;     // absolute offset of data_[0]
    private long _size;     // data_size_
    private long _pos;      // relative to _start
    public ushort Version;  // DRACO_BITSTREAM_VERSION(major, minor) = major << 8 | minor

    // Bit decoder state (absolute offsets into Data).
    private bool _bitMode;
    private long _bitStart, _bitEnd, _bitOffset;

    public DracoBuffer(byte[] data) { Data = data; _start = 0; _size = data.Length; }

    public DracoBuffer Clone() => (DracoBuffer)MemberwiseClone();

    public static ushort V(int major, int minor) => (ushort)((major << 8) | minor);

    /// <summary>Re-targets the buffer at <paramref name="size"/> bytes starting at absolute offset <paramref name="absStart"/>.</summary>
    public void Init(long absStart, long size, ushort version)
    {
        if (absStart < 0 || size < 0 || absStart + size > Data.Length) throw Corrupt("buffer range out of bounds");
        _start = (int)absStart; _size = size; _pos = 0; Version = version; _bitMode = false;
    }

    public long HeadAbs => _start + _pos;
    public long Remaining => _size - _pos;
    public long DecodedSize => _pos;
    public bool BitDecoderActive => _bitMode;

    public void Advance(long bytes)
    {
        if (bytes < 0 || bytes > Remaining) throw Corrupt("advance past end of data");
        _pos += bytes;
    }

    public static InvalidDataException Corrupt(string what) => new($"Corrupt Draco data: {what}.");
    private static InvalidDataException Eof(string what) => new($"Corrupt Draco data: unexpected end of data while reading {what}.");

    private int Take(int n, string what)
    {
        if (Remaining < n) throw Eof(what);
        int at = (int)(_start + _pos);
        _pos += n;
        return at;
    }

    public byte ReadByte(string what = "a byte") => Data[Take(1, what)];
    public sbyte ReadSByte(string what = "a byte") => (sbyte)Data[Take(1, what)];
    public ushort ReadUInt16(string what = "a uint16") => BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(Take(2, what)));
    public uint ReadUInt32(string what = "a uint32") => BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(Take(4, what)));
    public int ReadInt32(string what = "an int32") => BinaryPrimitives.ReadInt32LittleEndian(Data.AsSpan(Take(4, what)));
    public ulong ReadUInt64(string what = "a uint64") => BinaryPrimitives.ReadUInt64LittleEndian(Data.AsSpan(Take(8, what)));
    public float ReadSingle(string what = "a float") => BinaryPrimitives.ReadSingleLittleEndian(Data.AsSpan(Take(4, what)));

    /// <summary>Returns the absolute offset of <paramref name="n"/> bytes and skips them.</summary>
    public int ReadBlock(long n, string what)
    {
        if (n < 0 || n > Remaining) throw Eof(what);
        return Take((int)n, what);
    }

    /// <summary>LEB128-style varint as written by Draco (low 7 bits first), at most 5 bytes, truncated to 32 bits.</summary>
    public uint ReadVarUInt32(string what = "a varint") => (uint)ReadVarint(5, what);

    public ulong ReadVarUInt64(string what = "a varint") => ReadVarint(10, what);

    private ulong ReadVarint(int maxBytes, string what)
    {
        ulong value = 0;
        for (int i = 0; i < maxBytes; i++)
        {
            byte b = ReadByte(what);
            value |= (ulong)(b & 0x7F) << (7 * i);
            if ((b & 0x80) == 0) return value;
        }
        throw Corrupt($"varint too long while reading {what}");
    }

    // Bit decoding reads from the current byte position to the end of the buffer's range; EndBitDecoding then moves
    // the byte cursor past every byte that was at least partly used.
    /// <summary>Starts bit-level decoding at the current position. When <paramref name="decodeSize"/> is set, the
    /// size of the bit data in bytes is read first (uint64 before bitstream 2.2, varint after) and returned.</summary>
    public ulong StartBitDecoding(bool decodeSize)
    {
        ulong size = 0;
        if (decodeSize) size = Version < V(2, 2) ? ReadUInt64("bit sequence size") : ReadVarUInt64("bit sequence size");
        _bitMode = true;
        _bitStart = HeadAbs;
        _bitEnd = _start + _size;
        _bitOffset = 0;
        return size;
    }

    public void EndBitDecoding()
    {
        _bitMode = false;
        _pos += (_bitOffset + 7) / 8;
    }

    /// <summary>Reads <paramref name="nbits"/> (≤ 32) bits, least significant first. Bits past the end read as 0,
    /// as in the reference decoder.</summary>
    public uint DecodeLeastSignificantBits32(int nbits)
    {
        if (!_bitMode) throw Corrupt("bit read outside a bit sequence");
        if ((uint)nbits > 32) throw Corrupt($"invalid bit length {nbits}");
        uint value = 0;
        int got = 0;
        while (got < nbits)
        {
            long off = _bitOffset;
            long byteAt = _bitStart + (off >> 3);
            if (byteAt >= _bitEnd) break; // remaining bits are zero and the offset does not advance
            int shift = (int)(off & 7);
            int take = Math.Min(8 - shift, nbits - got);
            uint bits = (uint)(Data[byteAt] >> shift) & ((1u << take) - 1);
            value |= bits << got;
            got += take;
            _bitOffset = off + take;
        }
        return value;
    }

    /// <summary>
    /// Undoes Draco's signed-to-unsigned symbol mapping (a zigzag variant): even values are non-negative (v / 2), odd
    /// values negative (-(v + 1) / 2), so 0, 1, 2, 3 map to 0, -1, 1, -2.
    /// </summary>
    public static int ConvertSymbolToSignedInt(uint val)
    {
        bool positive = (val & 1) == 0;
        val >>= 1;
        if (positive) return (int)val;
        return unchecked(-(int)val - 1);
    }
}
