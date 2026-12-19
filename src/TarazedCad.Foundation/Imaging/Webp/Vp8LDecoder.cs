// Lossless VP8L decoder for WebP. Ported from libwebp (src/dec/vp8l_dec.c, src/dsp/lossless.c,
// src/utils/huffman_utils.c, src/utils/bit_reader_utils.c, src/utils/color_cache_utils.h):
// https://github.com/webmproject/libwebp
// Copyright (c) 2010, Google Inc. All rights reserved. BSD-3-Clause, see docs/notices/libwebp.txt.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace TarazedCad.Imaging;

/// <summary>
/// Decodes a VP8L bitstream (RFC 9649 section 3) to ARGB words (alpha in the top byte, blue in the low byte): all four
/// transforms, colour cache, meta prefix codes and LZ77 with the 2-D distance map. Also decodes the header-less VP8L
/// streams that hold compressed alpha planes.
/// </summary>
internal sealed class Vp8LDecoder
{
    private const int NumLiteralCodes = 256, NumLengthCodes = 24, NumDistanceCodes = 40;
    private const int MaxCacheBits = 11, HuffmanTableBits = 8, LengthsTableBits = 7, MaxAllowedCodeLength = 15;
    private const int CodeLengthCodes = 19, DefaultCodeLength = 8;
    private const int PredictorTransform = 0, CrossColorTransform = 1, SubtractGreenTransform = 2, ColorIndexingTransform = 3;
    private const uint ArgbBlack = 0xff000000u;

    // The five prefix codes of a group, in order: green + 24 length prefixes (+ colour cache indices), red, blue,
    // alpha, and the 40 distance prefixes.
    private static readonly int[] AlphabetSize = { NumLiteralCodes + NumLengthCodes, NumLiteralCodes, NumLiteralCodes, NumLiteralCodes, NumDistanceCodes };
    private static readonly byte[] CodeLengthCodeOrder = { 17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };
    private static readonly byte[] CodeLengthExtraBits = { 2, 3, 7 };
    private static readonly byte[] CodeLengthRepeatOffsets = { 3, 3, 11 };

    // 2-D distance map (RFC 9649, LZ77 distance mapping): distance codes 1-120 name the 120 nearest already-decoded
    // pixels. Each byte is (dy << 4) | (8 - dx); PlaneCodeToDistance turns that into a linear distance for the
    // current width.
    private static readonly byte[] CodeToPlane =
    {
        0x18, 0x07, 0x17, 0x19, 0x28, 0x06, 0x27, 0x29, 0x16, 0x1a, 0x26, 0x2a, 0x38, 0x05, 0x37, 0x39, 0x15, 0x1b, 0x36, 0x3a,
        0x25, 0x2b, 0x48, 0x04, 0x47, 0x49, 0x14, 0x1c, 0x35, 0x3b, 0x46, 0x4a, 0x24, 0x2c, 0x58, 0x45, 0x4b, 0x34, 0x3c, 0x03,
        0x57, 0x59, 0x13, 0x1d, 0x56, 0x5a, 0x23, 0x2d, 0x44, 0x4c, 0x55, 0x5b, 0x33, 0x3d, 0x68, 0x02, 0x67, 0x69, 0x12, 0x1e,
        0x66, 0x6a, 0x22, 0x2e, 0x54, 0x5c, 0x43, 0x4d, 0x65, 0x6b, 0x32, 0x3e, 0x78, 0x01, 0x77, 0x79, 0x53, 0x5d, 0x11, 0x1f,
        0x64, 0x6c, 0x42, 0x4e, 0x76, 0x7a, 0x21, 0x2f, 0x75, 0x7b, 0x31, 0x3f, 0x63, 0x6d, 0x52, 0x5e, 0x00, 0x74, 0x7c, 0x41,
        0x4f, 0x10, 0x20, 0x62, 0x6e, 0x30, 0x73, 0x7d, 0x51, 0x5f, 0x40, 0x72, 0x7e, 0x61, 0x6f, 0x50, 0x71, 0x7f, 0x60, 0x70,
    };

    private sealed class Transform
    {
        public int Type, XSize, YSize, Bits;
        public uint[] Data = Array.Empty<uint>();
    }

    /// <summary>The five prefix codes used for one tile class. Table entries pack (value &lt;&lt; 16) | bits.</summary>
    private sealed class HTreeGroup
    {
        public readonly int[][] Trees = new int[5][];
        public bool IsTrivialLiteral, IsTrivialCode;
        public uint LiteralArb;
    }

    private sealed class Metadata
    {
        public int ColorCacheBits;
        public int HuffmanSubsampleBits, HuffmanXSize, HuffmanMask;
        public int[]? HuffmanImage;
        public HTreeGroup[] Groups = Array.Empty<HTreeGroup>();
    }

    // Bit reader (LSB first), same windowing as libwebp's VP8LBitReader.
    private readonly byte[] _buf;
    private readonly int _end;
    private int _pos, _bitPos;
    private ulong _val;
    private bool _eos;

    private readonly List<Transform> _transforms = new();
    private int _transformsSeen;

    private static readonly uint[] BitMask = BuildBitMask();
    private static uint[] BuildBitMask() { var m = new uint[25]; for (int i = 1; i <= 24; i++) m[i] = (1u << i) - 1; return m; }

    private Vp8LDecoder(byte[] data, int offset, int length)
    {
        _buf = data; _end = offset + length;
        int n = Math.Min(length, 8);
        ulong value = 0;
        for (int i = 0; i < n; i++) value |= (ulong)data[offset + i] << (8 * i);
        _val = value; _pos = offset + n; _bitPos = 0;
    }

    private static InvalidDataException Bad(string msg) => new("Invalid WebP (VP8L): " + msg);

    // ------------------------------------------------------------------ bit reader

    private bool IsEndOfStream => _eos || (_pos == _end && _bitPos > 64);

    private void SetEndOfStream() { _eos = true; _bitPos = 0; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint PrefetchBits() => (uint)(_val >> (_bitPos & 63));

    private void ShiftBytes()
    {
        while (_bitPos >= 8 && _pos < _end)
        {
            _val >>= 8;
            _val |= (ulong)_buf[_pos] << 56;
            ++_pos;
            _bitPos -= 8;
        }
        if (IsEndOfStream) SetEndOfStream();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void FillBitWindow()
    {
        if (_bitPos < 32) return;
        if (_pos + 8 < _end)
        {
            _val >>= 32;
            _bitPos -= 32;
            _val |= (ulong)BinaryPrimitives.ReadUInt32LittleEndian(_buf.AsSpan(_pos, 4)) << 32;
            _pos += 4;
            return;
        }
        ShiftBytes();
    }

    private uint ReadBits(int nBits)
    {
        if (!_eos && nBits <= 24)
        {
            uint val = PrefetchBits() & BitMask[nBits];
            _bitPos += nBits;
            ShiftBytes();
            return val;
        }
        SetEndOfStream();
        return 0;
    }

    // Two-level table lookup: the next 8 bits index the root table; an entry whose length exceeds 8 points (offset in
    // its upper half) to a second-level table indexed by the following bits.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ReadSymbol(int[] table)
    {
        uint val = PrefetchBits();
        int idx = (int)(val & 0xff);
        int code = table[idx];
        int nbits = (code & 0xff) - HuffmanTableBits;
        if (nbits > 0)
        {
            _bitPos += HuffmanTableBits;
            val = PrefetchBits();
            idx += code >> 16;
            idx += (int)(val & ((1u << nbits) - 1));
            code = table[idx];
        }
        _bitPos += code & 0xff;
        return code >> 16;
    }

    // ------------------------------------------------------------------ entry points

    /// <summary>Reads the 5-byte VP8L header: (width, height, has-alpha hint).</summary>
    public static (int Width, int Height, bool HasAlpha) GetInfo(byte[] data, int offset, int size)
    {
        if (size < 5 || data[offset] != 0x2f || (data[offset + 4] >> 5) != 0) throw Bad("bad signature");
        var d = new Vp8LDecoder(data, offset, size);
        return d.ReadImageInfo();
    }

    // Header: signature byte 0x2F, width - 1 and height - 1 (14 bits each), an alpha-used hint bit, then a 3-bit
    // version that must be 0.
    private (int, int, bool) ReadImageInfo()
    {
        if (ReadBits(8) != 0x2f) throw Bad("bad signature");
        int w = (int)ReadBits(14) + 1;
        int h = (int)ReadBits(14) + 1;
        bool alpha = ReadBits(1) != 0;
        if (ReadBits(3) != 0) throw Bad("unknown version");
        if (_eos) throw Bad("truncated header");
        return (w, h, alpha);
    }

    /// <summary>Decodes a complete VP8L chunk payload to ARGB pixels (row 0 = top).</summary>
    public static uint[] Decode(byte[] data, int offset, int size, out int width, out int height)
    {
        if (size < 5 || data[offset] != 0x2f || (data[offset + 4] >> 5) != 0) throw Bad("bad signature");
        var d = new Vp8LDecoder(data, offset, size);
        (width, height, _) = d.ReadImageInfo();
        return d.DecodeLevel0(width, height);
    }

    /// <summary>Decodes a header-less VP8L stream of the given size (ALPH chunk) and returns its green channel.</summary>
    public static byte[] DecodeAlpha(byte[] data, int offset, int size, int width, int height)
    {
        var d = new Vp8LDecoder(data, offset, size);
        var argb = d.DecodeLevel0(width, height);
        var a = new byte[argb.Length];
        for (int i = 0; i < a.Length; i++) a[i] = (byte)(argb[i] >> 8);
        return a;
    }

    private uint[] DecodeLevel0(int width, int height)
    {
        var pixels = DecodeImageStream(width, height, isLevel0: true);
        // Inverse transforms, in the reverse order of reading.
        for (int n = _transforms.Count - 1; n >= 0; n--) pixels = InverseTransform(_transforms[n], pixels);
        return pixels;
    }

    private static int SubSampleSize(int size, int bits) => (size + (1 << bits) - 1) >> bits;

    // ------------------------------------------------------------------ image stream

    // An image stream is: (main image only) a list of transforms, an optional colour cache, (main image only)
    // optional meta prefix codes, the prefix codes themselves, then the entropy-coded pixels. Transform data and the
    // entropy image are themselves small sub-images coded the same way, without transforms or meta codes.
    private uint[] DecodeImageStream(int xsize, int ysize, bool isLevel0)
    {
        int transformXSize = xsize;
        if (isLevel0)
            while (ReadBits(1) != 0) ReadTransform(ref transformXSize, ysize);

        int colorCacheBits = 0;
        if (ReadBits(1) != 0)
        {
            colorCacheBits = (int)ReadBits(4);
            if (colorCacheBits < 1 || colorCacheBits > MaxCacheBits) throw Bad("invalid colour cache size");
        }
        var hdr = ReadHuffmanCodes(transformXSize, ysize, colorCacheBits, isLevel0);
        hdr.ColorCacheBits = colorCacheBits;
        hdr.HuffmanXSize = SubSampleSize(transformXSize, hdr.HuffmanSubsampleBits);
        hdr.HuffmanMask = hdr.HuffmanSubsampleBits == 0 ? ~0 : (1 << hdr.HuffmanSubsampleBits) - 1;

        long total = (long)transformXSize * ysize;
        if (total > int.MaxValue / 2) throw Bad("image too large");
        var data = new uint[total];
        DecodeImageData(hdr, data, transformXSize, ysize);
        if (_eos) throw Bad("truncated data");
        return data;
    }

    private void ReadTransform(ref int xsize, int ysize)
    {
        // Transforms (RFC 9649, Transforms): predictor and cross-colour carry a sub-image with one entry per 2^Bits
        // square block; subtract-green has no data; colour indexing carries a palette. They are undone in reverse
        // order.
        int type = (int)ReadBits(2);
        // Each transform type can only be present once in the stream.
        if ((_transformsSeen & (1 << type)) != 0) throw Bad("duplicate transform");
        _transformsSeen |= 1 << type;
        var t = new Transform { Type = type, XSize = xsize, YSize = ysize };
        _transforms.Add(t);
        switch (type)
        {
            case PredictorTransform:
            case CrossColorTransform:
                t.Bits = 2 + (int)ReadBits(3);
                t.Data = DecodeImageStream(SubSampleSize(t.XSize, t.Bits), SubSampleSize(t.YSize, t.Bits), isLevel0: false);
                break;
            case ColorIndexingTransform:
                {
                    int numColors = (int)ReadBits(8) + 1;
                    // With at most 16 colours, 2, 4 or 8 palette indices are bundled into each coded pixel, which
                    // narrows the image.
                    int bits = numColors > 16 ? 0 : numColors > 4 ? 1 : numColors > 2 ? 2 : 3;
                    xsize = SubSampleSize(t.XSize, bits);
                    t.Bits = bits;
                    var raw = DecodeImageStream(numColors, 1, isLevel0: false);
                    // Expand the delta-coded palette to every value a bundled index can take (unused entries: transparent black).
                    var map = new uint[1 << (8 >> bits)];
                    map[0] = raw[0];
                    for (int i = 1; i < numColors; i++) map[i] = AddPixels(raw[i], map[i - 1]);
                    t.Data = map;
                    break;
                }
            case SubtractGreenTransform:
                break;
        }
    }

    // ------------------------------------------------------------------ prefix codes

    private Metadata ReadHuffmanCodes(int xsize, int ysize, int colorCacheBits, bool allowRecursion)
    {
        var hdr = new Metadata();
        int numGroups = 1, numGroupsMax = 1;
        int[]? mapping = null;
        if (allowRecursion && ReadBits(1) != 0)
        {
            // Meta prefix codes: an "entropy image" with one pixel per 2^precision block, whose red and green bytes
            // give the index of the prefix-code group used in that block.
            int precision = 2 + (int)ReadBits(3);
            int hx = SubSampleSize(xsize, precision), hy = SubSampleSize(ysize, precision);
            int pixs = hx * hy;
            var img = DecodeImageStream(hx, hy, isLevel0: false);
            var huffImage = new int[pixs];
            for (int i = 0; i < pixs; i++)
            {
                int group = (int)((img[i] >> 8) & 0xffff);
                huffImage[i] = group;
                if (group >= numGroupsMax) numGroupsMax = group + 1;
            }
            // Very large or sparse group indices: renumber the groups that are actually used.
            if (numGroupsMax > 200 || numGroupsMax > pixs)
            {
                mapping = new int[numGroupsMax];
                Array.Fill(mapping, -1);
                numGroups = 0;
                for (int i = 0; i < pixs; i++)
                {
                    ref int m = ref mapping[huffImage[i]];
                    if (m == -1) m = numGroups++;
                    huffImage[i] = m;
                }
            }
            else numGroups = numGroupsMax;
            if (numGroups > 1) { hdr.HuffmanImage = huffImage; hdr.HuffmanSubsampleBits = precision; }
        }
        if (_eos) throw Bad("truncated prefix codes");

        // Every code needs at least a few bits: reject group counts the remaining data cannot hold.
        if ((long)(_end - _pos) * 8 + 64 < (long)numGroupsMax * 20) throw Bad("too many prefix code groups");
        int maxAlphabetSize = AlphabetSize[0] + (colorCacheBits > 0 ? 1 << colorCacheBits : 0);
        var codeLengths = new int[Math.Max(maxAlphabetSize, 256)];
        var groups = new HTreeGroup[numGroups];
        for (int i = 0; i < numGroupsMax; i++)
        {
            bool keep = mapping == null || mapping[i] != -1;
            var group = keep ? (groups[mapping == null ? i : mapping[i]] = new HTreeGroup()) : null;
            bool isTrivialLiteral = true;
            int totalBits = 0;
            for (int j = 0; j < 5; j++)
            {
                int alphabetSize = AlphabetSize[j];
                if (j == 0 && colorCacheBits > 0) alphabetSize += 1 << colorCacheBits;
                var table = ReadHuffmanCode(alphabetSize, codeLengths, build: keep);
                if (group == null) continue;
                group.Trees[j] = table!;
                if (isTrivialLiteral && j is 1 or 2 or 3) isTrivialLiteral = (table![0] & 0xff) == 0;
                totalBits += table![0] & 0xff;
            }
            if (group == null) continue;
            group.IsTrivialLiteral = isTrivialLiteral;
            if (isTrivialLiteral)
            {
                uint red = (uint)(group.Trees[1][0] >> 16), blue = (uint)(group.Trees[2][0] >> 16), alpha = (uint)(group.Trees[3][0] >> 16);
                group.LiteralArb = (alpha << 24) | (red << 16) | blue;
                int green = group.Trees[0][0] >> 16;
                if (totalBits == 0 && green < NumLiteralCodes)
                {
                    group.IsTrivialCode = true;
                    group.LiteralArb |= (uint)green << 8;
                }
            }
        }
        hdr.Groups = groups;
        return hdr;
    }

    /// <summary>Reads one prefix code. Returns its lookup table, or null when <paramref name="build"/> is false (the code is still validated).</summary>
    private int[]? ReadHuffmanCode(int alphabetSize, int[] codeLengths, bool build)
    {
        Array.Clear(codeLengths, 0, alphabetSize);
        // Simple code: one or two symbols with 1-bit codes (the first symbol in 1 or 8 bits). Normal code: lengths of
        // the code-length code in CodeLengthCodeOrder, then the symbols' code lengths coded with it: 0-15 literal, 16
        // repeats the previous non-zero length 3-6 times, 17 gives 3-10 zeros, 18 gives 11-138 zeros.
        bool simpleCode = ReadBits(1) != 0;
        if (simpleCode) // Read symbols, codes & code lengths directly.
        {
            int numSymbols = (int)ReadBits(1) + 1;
            int firstSymbolLenCode = (int)ReadBits(1);
            int symbol = (int)ReadBits(firstSymbolLenCode == 0 ? 1 : 8);
            codeLengths[symbol] = 1;
            if (numSymbols == 2)
            {
                symbol = (int)ReadBits(8);
                codeLengths[symbol] = 1;
            }
        }
        else // Decode Huffman-coded code lengths.
        {
            Span<int> codeLengthCodeLengths = stackalloc int[CodeLengthCodes];
            int numCodes = (int)ReadBits(4) + 4;
            for (int i = 0; i < numCodes; i++) codeLengthCodeLengths[CodeLengthCodeOrder[i]] = (int)ReadBits(3);
            ReadHuffmanCodeLengths(codeLengthCodeLengths, alphabetSize, codeLengths);
        }
        if (_eos) throw Bad("truncated prefix code");
        int size = BuildHuffmanTable(null, HuffmanTableBits, codeLengths, alphabetSize);
        if (size == 0) throw Bad("invalid prefix code");
        if (!build) return null;
        var table = new int[size];
        BuildHuffmanTable(table, HuffmanTableBits, codeLengths, alphabetSize);
        return table;
    }

    private void ReadHuffmanCodeLengths(ReadOnlySpan<int> codeLengthCodeLengths, int numSymbols, int[] codeLengths)
    {
        var cl = codeLengthCodeLengths.ToArray();
        var table = new int[1 << LengthsTableBits];
        if (BuildHuffmanTable(table, LengthsTableBits, cl, CodeLengthCodes) == 0) throw Bad("invalid code-length code");
        int maxSymbol;
        if (ReadBits(1) != 0) // use length
        {
            int lengthNBits = 2 + 2 * (int)ReadBits(3);
            maxSymbol = 2 + (int)ReadBits(lengthNBits);
            if (maxSymbol > numSymbols) throw Bad("invalid code-length count");
        }
        else maxSymbol = numSymbols;

        int symbol = 0, prevCodeLen = DefaultCodeLength;
        while (symbol < numSymbols)
        {
            if (maxSymbol-- == 0) break;
            FillBitWindow();
            int code = table[PrefetchBits() & ((1 << LengthsTableBits) - 1)];
            _bitPos += code & 0xff;
            int codeLen = code >> 16;
            if (codeLen < 16) // literal length
            {
                codeLengths[symbol++] = codeLen;
                if (codeLen != 0) prevCodeLen = codeLen;
            }
            else
            {
                bool usePrev = codeLen == 16;
                int slot = codeLen - 16;
                int repeat = (int)ReadBits(CodeLengthExtraBits[slot]) + CodeLengthRepeatOffsets[slot];
                if (symbol + repeat > numSymbols) throw Bad("invalid code-length repeat");
                int length = usePrev ? prevCodeLen : 0;
                while (repeat-- > 0) codeLengths[symbol++] = length;
            }
        }
    }

    // Next code in bit-reversed order: the table is indexed by LSB-first bits, so codes are counted from the top bit
    // down (the same trick as zlib's inflate table builder).
    private static uint GetNextKey(uint key, int len)
    {
        uint step = 1u << (len - 1);
        while ((key & step) != 0) step >>= 1;
        return step != 0 ? (key & (step - 1)) + step : key;
    }

    private static void ReplicateValue(int[] table, int baseIdx, int step, int end, int code)
    {
        do
        {
            end -= step;
            table[baseIdx + end] = code;
        } while (end > 0);
    }

    private static int NextTableBitSize(Span<int> count, int len, int rootBits)
    {
        int left = 1 << (len - rootBits);
        while (len < MaxAllowedCodeLength)
        {
            left -= count[len];
            if (left <= 0) break;
            ++len;
            left <<= 1;
        }
        return len - rootBits;
    }

    /// <summary>
    /// Builds a two-level lookup table (libwebp's BuildHuffmanTable). With a null table it only validates the code and
    /// returns the size needed. Returns 0 for an invalid (over- or under-subscribed) code.
    /// </summary>
    private static int BuildHuffmanTable(int[]? table, int rootBits, int[] codeLengths, int codeLengthsSize)
    {
        int totalSize = 1 << rootBits;
        Span<int> count = stackalloc int[MaxAllowedCodeLength + 1];
        Span<int> offset = stackalloc int[MaxAllowedCodeLength + 1];
        for (int symbol = 0; symbol < codeLengthsSize; symbol++)
        {
            int len = codeLengths[symbol];
            if ((uint)len > MaxAllowedCodeLength) return 0;
            ++count[len];
        }
        if (count[0] == codeLengthsSize) return 0; // no symbol at all
        offset[1] = 0;
        for (int len = 1; len < MaxAllowedCodeLength; len++)
        {
            if (count[len] > 1 << len) return 0;
            offset[len + 1] = offset[len] + count[len];
        }
        ushort[]? sorted = table != null ? new ushort[codeLengthsSize] : null;
        for (int symbol = 0; symbol < codeLengthsSize; symbol++)
        {
            int len = codeLengths[symbol];
            if (len > 0)
            {
                if (sorted != null)
                {
                    if (offset[len] >= codeLengthsSize) return 0;
                    sorted[offset[len]++] = (ushort)symbol;
                }
                else offset[len]++;
            }
        }
        // Special case: a single symbol needs no bits.
        if (offset[MaxAllowedCodeLength] == 1)
        {
            if (table != null) ReplicateValue(table, 0, 1, totalSize, sorted![0] << 16);
            return totalSize;
        }

        uint low = 0xffffffffu, mask = (uint)totalSize - 1, key = 0;
        int numNodes = 1, numOpen = 1, tableBits = rootBits, tableSize = 1 << tableBits, sym = 0, tablePos = 0;
        int step = 2;
        for (int len = 1; len <= rootBits; ++len, step <<= 1) // root table
        {
            numOpen <<= 1;
            numNodes += numOpen;
            numOpen -= count[len];
            if (numOpen < 0) return 0;
            if (table == null) continue;
            for (; count[len] > 0; --count[len])
            {
                ReplicateValue(table, (int)key, step, tableSize, (sorted![sym++] << 16) | len);
                key = GetNextKey(key, len);
            }
        }
        step = 2;
        for (int len = rootBits + 1; len <= MaxAllowedCodeLength; ++len, step <<= 1) // second-level tables
        {
            numOpen <<= 1;
            numNodes += numOpen;
            numOpen -= count[len];
            if (numOpen < 0) return 0;
            for (; count[len] > 0; --count[len])
            {
                if ((key & mask) != low)
                {
                    if (table != null) tablePos += tableSize;
                    tableBits = NextTableBitSize(count, len, rootBits);
                    tableSize = 1 << tableBits;
                    totalSize += tableSize;
                    low = key & mask;
                    if (table != null) table[low] = ((tablePos - (int)low) << 16) | (tableBits + rootBits);
                }
                if (table != null) ReplicateValue(table, tablePos + (int)(key >> rootBits), step, tableSize, (sorted![sym++] << 16) | (len - rootBits));
                key = GetNextKey(key, len);
            }
        }
        // Check if the tree is complete.
        if (numNodes != 2 * offset[MaxAllowedCodeLength] - 1) return 0;
        return totalSize;
    }

    // ------------------------------------------------------------------ pixel data

    // Length and distance prefix codes (as in DEFLATE): symbols 0-3 are the values 1-4; above that, (s - 2) / 2 extra
    // bits follow and the base is (2 + (s & 1)) << extraBits.
    private int GetCopyDistance(int distanceSymbol)
    {
        if (distanceSymbol < 4) return distanceSymbol + 1;
        int extraBits = (distanceSymbol - 2) >> 1;
        int offset = (2 + (distanceSymbol & 1)) << extraBits;
        return offset + (int)ReadBits(extraBits) + 1;
    }

    private static int PlaneCodeToDistance(int xsize, int planeCode)
    {
        // Codes above 120 are plain linear distances; smaller ones are looked up in the 2-D neighbourhood map.
        if (planeCode > 120) return planeCode - 120;
        int distCode = CodeToPlane[planeCode - 1];
        int yoffset = distCode >> 4;
        int xoffset = 8 - (distCode & 0xf);
        int dist = yoffset * xsize + xoffset;
        return dist >= 1 ? dist : 1; // dist < 1 can happen if xsize is very small
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static HTreeGroup GetGroup(Metadata hdr, int x, int y)
    {
        if (hdr.HuffmanImage == null) return hdr.Groups[0];
        int bits = hdr.HuffmanSubsampleBits;
        return hdr.Groups[hdr.HuffmanImage[hdr.HuffmanXSize * (y >> bits) + (x >> bits)]];
    }

    private void DecodeImageData(Metadata hdr, uint[] data, int width, int height)
    {
        int row = 0, col = 0, src = 0, lastCached = 0;
        int srcEnd = width * height;
        const int lenCodeLimit = NumLiteralCodes + NumLengthCodes;
        int colorCacheLimit = lenCodeLimit + (hdr.ColorCacheBits > 0 ? 1 << hdr.ColorCacheBits : 0);
        // Colour cache: recently decoded ARGB values in a hash table indexed by (argb * 0x1E35A7BD) >> (32 - bits). A
        // symbol past the literal and length codes picks a cache entry. Insertion is deferred until a cache lookup, a
        // copy or the end of a row, as in libwebp.
        uint[]? cache = hdr.ColorCacheBits > 0 ? new uint[1 << hdr.ColorCacheBits] : null;
        int cacheShift = 32 - hdr.ColorCacheBits;
        int mask = hdr.HuffmanMask;
        var group = GetGroup(hdr, 0, 0);

        while (src < srcEnd)
        {
            if ((col & mask) == 0) group = GetGroup(hdr, col, row);
            uint pixel;
            if (group.IsTrivialCode) pixel = group.LiteralArb;
            else
            {
                FillBitWindow();
                int code = ReadSymbol(group.Trees[0]);
                if (code < NumLiteralCodes) // literal
                {
                    if (group.IsTrivialLiteral) pixel = group.LiteralArb | ((uint)code << 8);
                    else
                    {
                        int red = ReadSymbol(group.Trees[1]);
                        FillBitWindow();
                        int blue = ReadSymbol(group.Trees[2]);
                        int alpha = ReadSymbol(group.Trees[3]);
                        pixel = ((uint)alpha << 24) | ((uint)red << 16) | ((uint)code << 8) | (uint)blue;
                    }
                    if (IsEndOfStream) break;
                }
                else if (code < lenCodeLimit) // backward reference
                {
                    int length = GetCopyDistance(code - NumLiteralCodes);
                    int distSymbol = ReadSymbol(group.Trees[4]);
                    FillBitWindow();
                    int distCode = GetCopyDistance(distSymbol);
                    int dist = PlaneCodeToDistance(width, distCode);
                    if (IsEndOfStream) break;
                    if (src < dist || srcEnd - src < length) throw Bad("invalid backward reference");
                    if (dist >= length) Array.Copy(data, src - dist, data, src, length);
                    else for (int i = 0; i < length; i++) data[src + i] = data[src + i - dist];
                    src += length;
                    col += length;
                    while (col >= width) { col -= width; ++row; }
                    if ((col & mask) != 0) group = GetGroup(hdr, col, row);
                    if (cache != null)
                        while (lastCached < src) { uint p = data[lastCached++]; cache[(p * 0x1e35a7bdu) >> cacheShift] = p; }
                    continue;
                }
                else if (code < colorCacheLimit) // colour cache
                {
                    if (IsEndOfStream) break;
                    while (lastCached < src) { uint p = data[lastCached++]; cache![(p * 0x1e35a7bdu) >> cacheShift] = p; }
                    pixel = cache![code - lenCodeLimit];
                }
                else throw Bad("invalid symbol");
            }
            data[src++] = pixel;
            if (++col >= width)
            {
                col = 0;
                ++row;
                if (cache != null)
                    while (lastCached < src) { uint p = data[lastCached++]; cache[(p * 0x1e35a7bdu) >> cacheShift] = p; }
            }
        }
        _eos = IsEndOfStream;
        if (_eos) throw Bad("truncated data");
    }

    // ------------------------------------------------------------------ inverse transforms

    // Per-channel addition modulo 256: alpha/green and red/blue are added as two masked pairs so carries cannot cross
    // into a neighbouring channel. Average2 is the per-channel floor of (a + b) / 2 by the same kind of trick.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint AddPixels(uint a, uint b)
    {
        uint alphaAndGreen = (a & 0xff00ff00u) + (b & 0xff00ff00u);
        uint redAndBlue = (a & 0x00ff00ffu) + (b & 0x00ff00ffu);
        return (alphaAndGreen & 0xff00ff00u) | (redAndBlue & 0x00ff00ffu);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Average2(uint a0, uint a1) => (((a0 ^ a1) & 0xfefefefeu) >> 1) + (a0 & a1);

    // A negative intermediate arrives wrapped to a huge value, so ~a >> 24 yields 0 for it and 255 for 256..2^24-1.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Clip255(uint a) => a < 256 ? a : ~a >> 24;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint AddSubtractComponentFull(int a, int b, int c) => Clip255((uint)(a + b - c));

    private static uint ClampedAddSubtractFull(uint c0, uint c1, uint c2)
    {
        uint a = AddSubtractComponentFull((int)(c0 >> 24), (int)(c1 >> 24), (int)(c2 >> 24));
        uint r = AddSubtractComponentFull((int)((c0 >> 16) & 0xff), (int)((c1 >> 16) & 0xff), (int)((c2 >> 16) & 0xff));
        uint g = AddSubtractComponentFull((int)((c0 >> 8) & 0xff), (int)((c1 >> 8) & 0xff), (int)((c2 >> 8) & 0xff));
        uint b = AddSubtractComponentFull((int)(c0 & 0xff), (int)(c1 & 0xff), (int)(c2 & 0xff));
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint AddSubtractComponentHalf(int a, int b) => Clip255((uint)(a + (a - b) / 2));

    private static uint ClampedAddSubtractHalf(uint c0, uint c1, uint c2)
    {
        uint ave = Average2(c0, c1);
        uint a = AddSubtractComponentHalf((int)(ave >> 24), (int)(c2 >> 24));
        uint r = AddSubtractComponentHalf((int)((ave >> 16) & 0xff), (int)((c2 >> 16) & 0xff));
        uint g = AddSubtractComponentHalf((int)((ave >> 8) & 0xff), (int)((c2 >> 8) & 0xff));
        uint b = AddSubtractComponentHalf((int)(ave & 0xff), (int)(c2 & 0xff));
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Sub3(int a, int b, int c) => Math.Abs(b - c) - Math.Abs(a - c);

    // Predictor 11: choose top or left according to which is nearer (summed over channels) to the gradient estimate
    // left + top - top-left.
    private static uint Select(uint a, uint b, uint c)
    {
        int paMinusPb = Sub3((int)(a >> 24), (int)(b >> 24), (int)(c >> 24))
            + Sub3((int)((a >> 16) & 0xff), (int)((b >> 16) & 0xff), (int)((c >> 16) & 0xff))
            + Sub3((int)((a >> 8) & 0xff), (int)((b >> 8) & 0xff), (int)((c >> 8) & 0xff))
            + Sub3((int)(a & 0xff), (int)(b & 0xff), (int)(c & 0xff));
        return paMinusPb <= 0 ? a : b;
    }

    private uint[] InverseTransform(Transform t, uint[] pixels)
    {
        switch (t.Type)
        {
            case SubtractGreenTransform:
                for (int i = 0; i < pixels.Length; i++)
                {
                    uint argb = pixels[i];
                    uint green = (argb >> 8) & 0xff;
                    uint redBlue = ((argb & 0x00ff00ffu) + ((green << 16) | green)) & 0x00ff00ffu;
                    pixels[i] = (argb & 0xff00ff00u) | redBlue;
                }
                return pixels;
            case PredictorTransform:
                PredictorInverse(t, pixels);
                return pixels;
            case CrossColorTransform:
                ColorSpaceInverse(t, pixels);
                return pixels;
            default:
                return ColorIndexInverse(t, pixels);
        }
    }

    private static void PredictorInverse(Transform t, uint[] p)
    {
        int width = t.XSize, height = t.YSize;
        // First row follows the L (mode = 1) mode, its first pixel predicts black.
        p[0] = AddPixels(p[0], ArgbBlack);
        for (int x = 1; x < width; x++) p[x] = AddPixels(p[x], p[x - 1]);
        int tileWidth = 1 << t.Bits, mask = tileWidth - 1, tilesPerRow = SubSampleSize(width, t.Bits);
        uint[] modes = t.Data;
        for (int y = 1; y < height; y++)
        {
            int row = y * width, modeBase = (y >> t.Bits) * tilesPerRow;
            p[row] = AddPixels(p[row], p[row - width]); // first column: T
            int x = 1;
            while (x < width)
            {
                // Predictor modes (RFC 9649, Predictor Transform); L = left, T = top, TL/TR = top-left/top-right:
                // 0 black, 1 L, 2 T, 3 TR, 4 TL, 5 avg(avg(L, TR), T), 6 avg(L, TL), 7 avg(L, T), 8 avg(TL, T),
                // 9 avg(T, TR), 10 avg(avg(L, TL), avg(T, TR)), 11 select, 12 clamp(L + T - TL),
                // 13 clamp(avg(L, T) + (avg(L, T) - TL) / 2).
                int mode = (int)((modes[modeBase + (x >> t.Bits)] >> 8) & 0xf);
                int xEnd = Math.Min((x & ~mask) + tileWidth, width);
                int i = row + x, end = row + xEnd;
                switch (mode)
                {
                    case 1: for (; i < end; i++) p[i] = AddPixels(p[i], p[i - 1]); break;
                    case 2: for (; i < end; i++) p[i] = AddPixels(p[i], p[i - width]); break;
                    case 3: for (; i < end; i++) p[i] = AddPixels(p[i], p[i - width + 1]); break;
                    case 4: for (; i < end; i++) p[i] = AddPixels(p[i], p[i - width - 1]); break;
                    case 5: for (; i < end; i++) p[i] = AddPixels(p[i], Average2(Average2(p[i - 1], p[i - width + 1]), p[i - width])); break;
                    case 6: for (; i < end; i++) p[i] = AddPixels(p[i], Average2(p[i - 1], p[i - width - 1])); break;
                    case 7: for (; i < end; i++) p[i] = AddPixels(p[i], Average2(p[i - 1], p[i - width])); break;
                    case 8: for (; i < end; i++) p[i] = AddPixels(p[i], Average2(p[i - width - 1], p[i - width])); break;
                    case 9: for (; i < end; i++) p[i] = AddPixels(p[i], Average2(p[i - width], p[i - width + 1])); break;
                    case 10: for (; i < end; i++) p[i] = AddPixels(p[i], Average2(Average2(p[i - 1], p[i - width - 1]), Average2(p[i - width], p[i - width + 1]))); break;
                    case 11: for (; i < end; i++) p[i] = AddPixels(p[i], Select(p[i - width], p[i - 1], p[i - width - 1])); break;
                    case 12: for (; i < end; i++) p[i] = AddPixels(p[i], ClampedAddSubtractFull(p[i - 1], p[i - width], p[i - width - 1])); break;
                    case 13: for (; i < end; i++) p[i] = AddPixels(p[i], ClampedAddSubtractHalf(p[i - 1], p[i - width], p[i - width - 1])); break;
                    default: for (; i < end; i++) p[i] = AddPixels(p[i], ArgbBlack); break; // 0, and 14/15 as in libwebp
                }
                x = xEnd;
            }
        }
    }

    // Cross-colour transform: per block, three signed 3.5 fixed-point multipliers; red gets green * greenToRed added,
    // blue gets green * greenToBlue and (the restored) red * redToBlue.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ColorTransformDelta(sbyte colorPred, sbyte color) => (colorPred * color) >> 5;

    private static void ColorSpaceInverse(Transform t, uint[] p)
    {
        int width = t.XSize, height = t.YSize, tilesPerRow = SubSampleSize(width, t.Bits);
        uint[] codes = t.Data;
        for (int y = 0; y < height; y++)
        {
            int row = y * width, codeBase = (y >> t.Bits) * tilesPerRow;
            for (int x = 0; x < width; x++)
            {
                uint code = codes[codeBase + (x >> t.Bits)];
                sbyte greenToRed = (sbyte)code, greenToBlue = (sbyte)(code >> 8), redToBlue = (sbyte)(code >> 16);
                uint argb = p[row + x];
                sbyte green = (sbyte)(argb >> 8);
                int newRed = (int)((argb >> 16) & 0xff);
                int newBlue = (int)(argb & 0xff);
                newRed += ColorTransformDelta(greenToRed, green);
                newRed &= 0xff;
                newBlue += ColorTransformDelta(greenToBlue, green);
                newBlue += ColorTransformDelta(redToBlue, (sbyte)newRed);
                newBlue &= 0xff;
                p[row + x] = (argb & 0xff00ff00u) | ((uint)newRed << 16) | (uint)newBlue;
            }
        }
    }

    private static uint[] ColorIndexInverse(Transform t, uint[] src)
    {
        int width = t.XSize, height = t.YSize;
        uint[] map = t.Data;
        int bitsPerPixel = 8 >> t.Bits;
        if (bitsPerPixel == 8)
        {
            for (int i = 0; i < src.Length; i++) src[i] = map[(src[i] >> 8) & 0xff];
            return src;
        }
        var dst = new uint[width * height];
        int pixelsPerByte = 1 << t.Bits, bitMask = (1 << bitsPerPixel) - 1, srcWidth = SubSampleSize(width, t.Bits);
        for (int y = 0; y < height; y++)
        {
            int s = y * srcWidth, d = y * width;
            for (int x = 0; x < width; x += pixelsPerByte)
            {
                uint packed = (src[s++] >> 8) & 0xff;
                int n = Math.Min(pixelsPerByte, width - x);
                for (int k = 0; k < n; k++)
                {
                    dst[d++] = map[packed & bitMask];
                    packed >>= bitsPerPixel;
                }
            }
        }
        return dst;
    }
}
