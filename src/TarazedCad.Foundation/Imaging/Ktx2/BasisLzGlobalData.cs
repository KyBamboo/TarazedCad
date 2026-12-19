// BasisLZ supercompression global data (KTX2 ETC1S): image descriptors, endpoint/selector codebooks and the slice
// Huffman tables. Ported from the Basis Universal transcoder (transcoder/basisu_transcoder.cpp:
// ktx2_transcoder::decompress_etc1s_global_data, basisu_lowlevel_etc1s_transcoder::decode_palettes and
// decode_tables), Copyright (C) 2019-2026 Binomial LLC, Apache License 2.0. See docs/notices/basis_universal.txt.

using System.Buffers.Binary;

namespace TarazedCad.Imaging;

/// <summary>The decoded BasisLZ global data of a KTX2 ETC1S file.</summary>
internal sealed class BasisLzGlobalData
{
    // ETC1S in brief: every 4x4 block has an endpoint (a 5:5:5 base colour plus a 3-bit index into ETC1's intensity
    // modifier tables) and a selector entry (a 2-bit choice of modifier per pixel). BasisLZ stores one codebook of
    // each for the whole file; slices then say, block by block, which codebook entries to use. A P-frame image
    // (video) may also reuse blocks of the previous image.
    public const uint ImageIsPFrame = 2;
    private const int HeaderSize = 20, ImageDescSize = 20;

    public readonly struct ImageDesc
    {
        public readonly uint Flags, RgbOffset, RgbLength, AlphaOffset, AlphaLength;

        public ImageDesc(ReadOnlySpan<byte> s)
        {
            Flags = BinaryPrimitives.ReadUInt32LittleEndian(s);
            RgbOffset = BinaryPrimitives.ReadUInt32LittleEndian(s[4..]);
            RgbLength = BinaryPrimitives.ReadUInt32LittleEndian(s[8..]);
            AlphaOffset = BinaryPrimitives.ReadUInt32LittleEndian(s[12..]);
            AlphaLength = BinaryPrimitives.ReadUInt32LittleEndian(s[16..]);
        }
    }

    public readonly ImageDesc[] Images;

    /// <summary>Endpoint codebook: 5-bit base colour (R, G, B) and 3-bit intensity table index, 4 bytes per entry.</summary>
    public byte[] Endpoints = Array.Empty<byte>();
    public int EndpointCount;

    /// <summary>Selector codebook: four rows of 2-bit selectors (x = 0 in the low bits), 4 bytes per entry.</summary>
    public byte[] Selectors = Array.Empty<byte>();
    public int SelectorCount;

    public readonly BasisHuffmanTable EndpointPredModel = new(), DeltaEndpointModel = new(), SelectorModel = new(), SelectorHistoryRleModel = new();
    public int SelectorHistorySize;

    public BasisLzGlobalData(ReadOnlySpan<byte> sgd, int imageCount, bool hasAlpha)
    {
        if (sgd.Length < HeaderSize) throw new InvalidDataException("BasisLZ global data is truncated.");
        // Global data layout (KTX2 specification, BasisLZ section): endpointCount, selectorCount (uint16), the byte
        // lengths of the endpoint codebook, selector codebook, tables and extended data (uint32); one 20-byte image
        // descriptor per image (flags, RGB slice offset and length, alpha slice offset and length); then the four
        // sections in that order.
        int endpointCount = BinaryPrimitives.ReadUInt16LittleEndian(sgd);
        int selectorCount = BinaryPrimitives.ReadUInt16LittleEndian(sgd[2..]);
        uint endpointsLength = BinaryPrimitives.ReadUInt32LittleEndian(sgd[4..]);
        uint selectorsLength = BinaryPrimitives.ReadUInt32LittleEndian(sgd[8..]);
        uint tablesLength = BinaryPrimitives.ReadUInt32LittleEndian(sgd[12..]);
        uint extendedLength = BinaryPrimitives.ReadUInt32LittleEndian(sgd[16..]);
        if (endpointsLength == 0 || selectorsLength == 0 || tablesLength == 0 || endpointCount == 0 || selectorCount == 0)
            throw new InvalidDataException("BasisLZ global data has an empty codebook or table section.");
        long needed = HeaderSize + (long)ImageDescSize * imageCount + endpointsLength + selectorsLength + tablesLength + extendedLength;
        if (needed > sgd.Length) throw new InvalidDataException("BasisLZ global data is shorter than its sections.");

        Images = new ImageDesc[imageCount];
        for (int i = 0; i < imageCount; i++)
        {
            var d = new ImageDesc(sgd.Slice(HeaderSize + i * ImageDescSize, ImageDescSize));
            if (d.RgbLength == 0 || (hasAlpha && d.AlphaLength == 0)) throw new InvalidDataException($"BasisLZ image {i} has an empty slice.");
            Images[i] = d;
        }
        int p = HeaderSize + ImageDescSize * imageCount;
        var endpointsData = sgd.Slice(p, (int)endpointsLength);
        var selectorsData = sgd.Slice(p + (int)endpointsLength, (int)selectorsLength);
        var tablesData = sgd.Slice(p + (int)endpointsLength + (int)selectorsLength, (int)tablesLength);

        DecodeTables(tablesData);
        DecodeEndpoints(endpointsData, endpointCount);
        DecodeSelectors(selectorsData, selectorCount);
    }

    private void DecodeTables(ReadOnlySpan<byte> data)
    {
        // The four Huffman models that slice decoding uses, then the size of the selector history buffer (13 bits).
        var r = new BasisBitReader(data);
        foreach (var t in new[] { EndpointPredModel, DeltaEndpointModel, SelectorModel, SelectorHistoryRleModel })
            if (!r.ReadHuffmanTable(t) || !t.IsValid) throw new InvalidDataException("Corrupt BasisLZ slice Huffman tables.");
        SelectorHistorySize = (int)r.GetBits(13);
        if (SelectorHistorySize == 0) throw new InvalidDataException("BasisLZ selector history buffer size is 0.");
        r.CheckNotOverrun("BasisLZ table data");
    }

    private void DecodeEndpoints(ReadOnlySpan<byte> data, int count)
    {
        var r = new BasisBitReader(data);
        BasisHuffmanTable color5Delta0 = new(), color5Delta1 = new(), color5Delta2 = new(), intenDelta = new();
        foreach (var t in new[] { color5Delta0, color5Delta1, color5Delta2, intenDelta })
            if (!r.ReadHuffmanTable(t) || !t.IsValid) throw new InvalidDataException("Corrupt BasisLZ endpoint codebook tables.");

        // Endpoints are delta coded against the previous entry: intensity modulo 8, each colour modulo 32. Which of
        // the three colour delta tables is used depends on the previous value of that channel (low, middle or high
        // range).
        bool grayscale = r.GetBits(1) != 0;
        var ep = new byte[count * 4];
        Span<int> prev = stackalloc int[] { 16, 16, 16 };
        int prevInten = 0;
        for (int i = 0; i < count; i++)
        {
            int inten = (r.DecodeHuffman(intenDelta) + prevInten) & 7;
            ep[i * 4 + 3] = (byte)inten;
            prevInten = inten;
            for (int c = 0; c < (grayscale ? 1 : 3); c++)
            {
                // COLOR5_PAL0_PREV_HI = 9, COLOR5_PAL1_PREV_HI = 21
                var model = prev[c] <= 9 ? color5Delta0 : prev[c] <= 21 ? color5Delta1 : color5Delta2;
                int v = (prev[c] + r.DecodeHuffman(model)) & 31;
                ep[i * 4 + c] = (byte)v;
                prev[c] = v;
            }
            if (grayscale) ep[i * 4 + 1] = ep[i * 4 + 2] = ep[i * 4];
        }
        r.CheckNotOverrun("BasisLZ endpoint codebook");
        Endpoints = ep;
        EndpointCount = count;
    }

    private void DecodeSelectors(ReadOnlySpan<byte> data, int count)
    {
        var r = new BasisBitReader(data);
        if (r.GetBits(1) == 1) throw new NotSupportedException("BasisLZ global selector codebooks are not supported.");
        if (r.GetBits(1) == 1) throw new NotSupportedException("BasisLZ hybrid selector codebooks are not supported.");
        // Selector codebook: raw bytes, or the first entry raw and each later one as a Huffman-coded XOR against the
        // previous entry, byte by byte.
        var sel = new byte[count * 4];
        if (r.GetBits(1) == 1)
        {
            for (int i = 0; i < count * 4; i++) sel[i] = (byte)r.GetBits(8);       // raw
        }
        else
        {
            var deltaModel = new BasisHuffmanTable();
            if (!r.ReadHuffmanTable(deltaModel)) throw new InvalidDataException("Corrupt BasisLZ selector codebook table.");
            if (count > 1 && !deltaModel.IsValid) throw new InvalidDataException("BasisLZ selector codebook table is empty.");
            for (int j = 0; j < 4; j++) sel[j] = (byte)r.GetBits(8);
            for (int i = 1; i < count; i++)
                for (int j = 0; j < 4; j++)
                    sel[i * 4 + j] = (byte)(r.DecodeHuffman(deltaModel) ^ sel[(i - 1) * 4 + j]);
        }
        r.CheckNotOverrun("BasisLZ selector codebook");
        Selectors = sel;
        SelectorCount = count;
    }
}
