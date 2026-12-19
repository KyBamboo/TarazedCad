// ETC1S slice decoder for KTX2 BasisLZ data, ported from the Basis Universal transcoder
// (transcoder/basisu_transcoder.cpp: basisu_lowlevel_etc1s_transcoder::transcode_slice and transcode_image for the
// cRGBA32 / cRGB32 / cA32 outputs, decoder_etc_block::get_block_colors5 / get_block_colors5_g; approx_move_to_front in
// basisu_transcoder_internal.h), Copyright (C) 2019-2026 Binomial LLC, Apache License 2.0.
// See docs/notices/basis_universal.txt.

namespace TarazedCad.Imaging;

/// <summary>
/// Decodes ETC1S images from KTX2 files with BasisLZ supercompression to RGBA8, bit-exact with basisu's transcode to
/// <c>cTFRGBA32</c>: the RGB slice gives the colour, and when the DFD has two samples the alpha slice's green channel
/// gives the alpha (otherwise alpha is 255).
/// </summary>
internal static class Etc1sDecoder
{
    // basisu_transcoder_internal.h
    private const int EndpointPredRepeatLastSymbol = 4 * 4 * 4 * 4, EndpointPredMinRepeatCount = 3, EndpointPredCountVlcBits = 4;
    private const int SelectorHistoryRleCountThresh = 3, SelectorHistoryRleCountTotal = 1 << 6;

    /// <summary>ETC1 intensity modifier table (g_etc1_inten_tables): [table][selector].</summary>
    private static readonly int[] IntenTables =
    {
        -8, -2, 2, 8, -17, -5, 5, 17, -29, -9, 9, 29, -42, -13, 13, 42,
        -60, -18, 18, 60, -80, -24, 24, 80, -106, -33, 33, 106, -183, -47, 47, 183,
    };

    /// <summary>Decodes level 0, layer 0, face 0.</summary>
    public static byte[] DecodeBaseImage(Ktx2Container ktx)
    {
        if (ktx.SgdLength == 0) throw new InvalidDataException("BasisLZ KTX2 file has no supercompression global data.");
        bool hasAlpha = ktx.SampleChannels.Length == 2;
        if (ktx.SampleChannels.Length is < 1 or > 2) throw new InvalidDataException("ETC1S DFD must have one or two samples.");
        // The global data has one descriptor per image of every level, layer and face; only image 0 (level 0, layer
        // 0, face 0) is decoded.
        long imageCount = (long)Math.Max(ktx.LayerCount, 1) * ktx.FaceCount * Math.Max(ktx.LevelCount, 1);
        var gd = new BasisLzGlobalData(ktx.Data.AsSpan((int)ktx.SgdOffset, (int)ktx.SgdLength), (int)imageCount, hasAlpha);

        // A KTXanimData key, or P-frames in a 2D array, make this a video whose slices may refer to the previous frame.
        bool isVideo = ktx.KeyValues.ContainsKey("KTXanimData");
        if (!isVideo && ktx.FaceCount == 1 && ktx.LayerCount > 1)
            isVideo = gd.Images.Any(d => (d.Flags & BasisLzGlobalData.ImageIsPFrame) != 0);

        int w = ktx.Width, h = ktx.Height;
        var image = gd.Images[0];
        long levelOffset = ktx.Levels[0].Offset;
        var rgba = new byte[(long)w * h * 4];
        // The alpha slice goes first and writes only the alpha bytes; the RGB slice then writes just R, G and B,
        // leaving the alpha in place (with no alpha slice it writes alpha 255 as well).
        if (hasAlpha)
            DecodeSlice(Slice(ktx.Data, levelOffset + image.AlphaOffset, image.AlphaLength), gd, w, h, rgba, SliceOutput.Alpha, isVideo);
        DecodeSlice(Slice(ktx.Data, levelOffset + image.RgbOffset, image.RgbLength), gd, w, h, rgba,
            hasAlpha ? SliceOutput.Rgb : SliceOutput.RgbOpaque, isVideo);
        return rgba;
    }

    private static ReadOnlySpan<byte> Slice(byte[] data, long offset, uint length)
    {
        if (offset + length > data.Length) throw new InvalidDataException("BasisLZ slice lies outside the file.");
        return data.AsSpan((int)offset, (int)length);
    }

    private enum SliceOutput { RgbOpaque, Rgb, Alpha }

    /// <summary>
    /// Decodes one ETC1S slice: per 2×2 block group an endpoint-prediction symbol (left / upper / upper-left / delta-coded,
    /// with run-length repeats), and per block a selector index (direct, from the move-to-front history buffer, or an
    /// RLE run of history entry 0). Each block is written straight to RGBA8.
    /// </summary>
    private static void DecodeSlice(ReadOnlySpan<byte> data, BasisLzGlobalData gd, int width, int height, byte[] rgba, SliceOutput output, bool isVideo)
    {
        int bw = (width + 3) >> 2, bh = (height + 3) >> 2;
        uint totalBlocks = (uint)(bw * bh);
        var r = new BasisBitReader(data);

        // approx_move_to_front
        // Selector history: recently used selector indices. New entries are written round the second half of the
        // buffer; a history hit swaps the entry halfway towards the front ("approximate move to front"), so frequent
        // ones stay cheap.
        int histSize = gd.SelectorHistorySize;
        var hist = new int[histSize];
        int rover = histSize / 2;

        // m_block_endpoint_preds[2][num_blocks_x]: endpoint index of the previous/current row and the next row's pred bits.
        var predEndpoint = new ushort[2][] { new ushort[bw], new ushort[bw] };
        var predBits = new byte[2][] { new byte[bw], new byte[bw] };

        uint numEndpoints = (uint)gd.EndpointCount, numSelectors = (uint)gd.SelectorCount;
        uint historyFirstSymbol = numSelectors, historyRleSymbol = (uint)histSize + numSelectors;
        uint curSelectorRleCount = 0, curPredBits = 0, prevEndpointPredSym = 0, prevEndpointIndex = 0;
        long endpointPredRepeatCount = 0;
        var endpoints = gd.Endpoints;
        var selectors = gd.Selectors;
        Span<byte> colors = stackalloc byte[16];

        for (int by = 0; by < bh; by++)
        {
            int cur = by & 1;
            for (int bx = 0; bx < bw; bx++)
            {
                // ---- endpoint index predictor symbols (one per 2x2 group of blocks, 2 bits per block)
                // One Huffman symbol per 2x2 group of blocks holds a 2-bit predictor for each of the four blocks. The
                // low 4 bits serve this row's two blocks; the high 4 bits are kept for the two blocks below. Symbol
                // 256 (4^4) repeats the previous symbol for a VLC-coded number of further groups.
                if ((bx & 1) == 0)
                {
                    if ((by & 1) == 0)
                    {
                        if (endpointPredRepeatCount != 0)
                        {
                            endpointPredRepeatCount--;
                            curPredBits = prevEndpointPredSym;
                        }
                        else
                        {
                            curPredBits = (uint)r.DecodeHuffman(gd.EndpointPredModel);
                            if (curPredBits == EndpointPredRepeatLastSymbol)
                            {
                                endpointPredRepeatCount = (long)r.DecodeVlc(EndpointPredCountVlcBits) + EndpointPredMinRepeatCount - 1;
                                curPredBits = prevEndpointPredSym;
                            }
                            else prevEndpointPredSym = curPredBits;
                        }
                        predBits[cur ^ 1][bx] = (byte)(curPredBits >> 4);
                    }
                    else curPredBits = predBits[cur][bx];
                }

                // ---- endpoint index
                uint endpointIndex, selectorIndex = 0;
                // Predictor: 0 = same endpoint as the block to the left, 1 = as the block above, 2 = as the block
                // above-left (in video: keep the previous frame's block), 3 = a Huffman-coded delta from the previous
                // index, modulo the count.
                uint pred = curPredBits & 3;
                curPredBits >>= 2;
                if (pred == 0)
                {
                    if (bx == 0) throw Corrupt("left endpoint prediction in the first column");
                    endpointIndex = prevEndpointIndex;
                }
                else if (pred == 1)
                {
                    if (by == 0) throw Corrupt("upper endpoint prediction in the first row");
                    endpointIndex = predEndpoint[cur ^ 1][bx];
                }
                else if (pred == 2)
                {
                    if (isVideo)
                    {
                        // Conditional replenishment from the previous frame; the first frame has none, so all indices are 0.
                        endpointIndex = 0;
                        selectorIndex = 0;
                    }
                    else
                    {
                        if (bx == 0 || by == 0) throw Corrupt("upper-left endpoint prediction on the first row or column");
                        endpointIndex = predEndpoint[cur ^ 1][bx - 1];
                    }
                }
                else
                {
                    endpointIndex = (uint)r.DecodeHuffman(gd.DeltaEndpointModel) + prevEndpointIndex;
                    if (endpointIndex >= numEndpoints) endpointIndex -= numEndpoints;
                }
                predEndpoint[cur][bx] = (ushort)endpointIndex;
                prevEndpointIndex = endpointIndex;

                // ---- selector index
                if (!isVideo || pred != 2)
                {
                    // Selector symbol: below numSelectors it is a codebook index (also added to the history); the
                    // next histSize values are history entries; the last value starts a run of blocks that all reuse
                    // history entry 0.
                    uint selectorSym;
                    if (curSelectorRleCount > 0)
                    {
                        curSelectorRleCount--;
                        selectorSym = numSelectors;
                    }
                    else
                    {
                        selectorSym = (uint)r.DecodeHuffman(gd.SelectorModel);
                        if (selectorSym == historyRleSymbol)
                        {
                            int runSym = r.DecodeHuffman(gd.SelectorHistoryRleModel);
                            unchecked
                            {
                                curSelectorRleCount = runSym == SelectorHistoryRleCountTotal - 1
                                    ? r.DecodeVlc(7) + SelectorHistoryRleCountThresh
                                    : (uint)runSym + SelectorHistoryRleCountThresh;
                            }
                            if (curSelectorRleCount > totalBlocks) throw Corrupt("selector run longer than the slice");
                            selectorSym = numSelectors;
                            curSelectorRleCount--;
                        }
                    }
                    if (selectorSym >= numSelectors)
                    {
                        uint h = selectorSym - historyFirstSymbol;
                        if (h >= (uint)histSize) throw Corrupt("selector history index out of range");
                        selectorIndex = (uint)hist[h];
                        if (h != 0) (hist[h / 2], hist[h]) = (hist[h], hist[h / 2]);
                    }
                    else
                    {
                        selectorIndex = selectorSym;
                        hist[rover++] = (int)selectorIndex;
                        if (rover == histSize) rover = histSize / 2;
                    }
                }

                if (endpointIndex >= numEndpoints || selectorIndex >= numSelectors) throw Corrupt("endpoint or selector index out of range");

                WriteBlock(endpoints.AsSpan((int)endpointIndex * 4, 4), selectors.AsSpan((int)selectorIndex * 4, 4), colors,
                    rgba, width, height, bx, by, output);
            }
        }
        if (endpointPredRepeatCount != 0) throw Corrupt("endpoint prediction run extends past the slice");
        r.CheckNotOverrun("ETC1S slice");
    }

    /// <summary>Writes one ETC1S block: base colour 5:5:5 expanded to 8 bits plus the intensity modifier, clamped.</summary>
    private static void WriteBlock(ReadOnlySpan<byte> ep, ReadOnlySpan<byte> sel, Span<byte> colors, byte[] rgba,
        int width, int height, int bx, int by, SliceOutput output)
    {
        // 5-bit channels expand to 8 bits by repeating their top 3 bits below them. Each pixel's colour is the base
        // colour plus the intensity modifier its 2-bit selector picks (x = 0 in the low bits of each row's byte),
        // clamped. The alpha slice uses only the green channel.
        int t = ep[3] * 4;
        int maxX = Math.Min(4, width - bx * 4), maxY = Math.Min(4, height - by * 4);
        if (output == SliceOutput.Alpha)
        {
            int g = (ep[1] << 3) | (ep[1] >> 2);
            for (int i = 0; i < 4; i++) colors[i] = Clamp255(g + IntenTables[t + i]);
            for (int y = 0; y < maxY; y++)
            {
                int s = sel[y], o = ((by * 4 + y) * width + bx * 4) * 4 + 3;
                for (int x = 0; x < maxX; x++) rgba[o + x * 4] = colors[(s >> (x * 2)) & 3];
            }
            return;
        }
        int r = (ep[0] << 3) | (ep[0] >> 2), gg = (ep[1] << 3) | (ep[1] >> 2), b = (ep[2] << 3) | (ep[2] >> 2);
        for (int i = 0; i < 4; i++)
        {
            int m = IntenTables[t + i];
            colors[i * 4] = Clamp255(r + m);
            colors[i * 4 + 1] = Clamp255(gg + m);
            colors[i * 4 + 2] = Clamp255(b + m);
            colors[i * 4 + 3] = 255;
        }
        int n = output == SliceOutput.RgbOpaque ? 4 : 3;
        for (int y = 0; y < maxY; y++)
        {
            int s = sel[y], o = ((by * 4 + y) * width + bx * 4) * 4;
            for (int x = 0; x < maxX; x++)
                colors.Slice(((s >> (x * 2)) & 3) * 4, n).CopyTo(rgba.AsSpan(o + x * 4));
        }
    }

    // Branch-light clamp to 0..255: outside the range, ~(i >> 31) is 0 for negative values and all ones (255) above.
    private static byte Clamp255(int i) => (byte)((i & 0xFFFFFF00) != 0 ? ~(i >> 31) : i);

    private static InvalidDataException Corrupt(string what) => new($"Corrupt ETC1S slice data: {what}.");
}
