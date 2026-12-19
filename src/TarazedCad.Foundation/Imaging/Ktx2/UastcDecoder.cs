// UASTC LDR 4x4 block unpacker, ported from the Basis Universal transcoder (transcoder/basisu_transcoder.cpp:
// unpack_uastc(), get_anchor_indices(), astc_interpolate() in basisu_transcoder_uastc.h),
// Copyright (C) 2019-2026 Binomial LLC, Apache License 2.0. See docs/notices/basis_universal.txt.

using System.Buffers.Binary;
using static TarazedCad.Imaging.UastcTables;

namespace TarazedCad.Imaging;

/// <summary>
/// Unpacks UASTC LDR 4×4 blocks to RGBA8 exactly as Basis Universal does when transcoding to <c>cTFRGBA32</c>
/// (<c>unpack_uastc(block, pixels, srgb: false)</c>): all 19 modes, i.e. solid colour, 1–3 partitions using the
/// UASTC common partition patterns, dual plane, and the trit/quint BISE endpoint packing. Hint bits for transcoding to
/// other GPU formats are skipped.
/// </summary>
internal static class UastcDecoder
{
    public const int BlockSize = 16;
    private const int ModeCount = 19, SolidColorMode = 8;

    /// <summary>Decodes a <paramref name="width"/>×<paramref name="height"/> image of UASTC blocks into RGBA8 (row 0 first).</summary>
    public static void DecodeImage(ReadOnlySpan<byte> data, int width, int height, byte[] rgba)
    {
        int bw = (width + 3) >> 2, bh = (height + 3) >> 2;
        if (data.Length < (long)bw * bh * BlockSize) throw new InvalidDataException("UASTC image data is truncated.");
        if (rgba.Length < (long)width * height * 4) throw new ArgumentException("Output buffer is too small.", nameof(rgba));
        Span<byte> px = stackalloc byte[64];
        for (int by = 0; by < bh; by++)
        {
            int rows = Math.Min(4, height - by * 4);
            for (int bx = 0; bx < bw; bx++)
            {
                if (!UnpackBlock(data.Slice((by * bw + bx) * BlockSize, BlockSize), px))
                    throw new InvalidDataException($"Invalid UASTC block at ({bx}, {by}).");
                int cols = Math.Min(4, width - bx * 4);
                for (int y = 0; y < rows; y++)
                    px.Slice(y * 16, cols * 4).CopyTo(rgba.AsSpan(((by * 4 + y) * width + bx * 4) * 4));
            }
        }
    }

    /// <summary>
    /// Unpacks one 16-byte UASTC block to 16 RGBA8 pixels (raster order). Returns false for an invalid block (reserved
    /// mode or out-of-range partition pattern), as basisu's unpack_uastc does.
    /// </summary>
    public static bool UnpackBlock(ReadOnlySpan<byte> blk, Span<byte> pixels)
    {
        // Terms: each 4x4 block stores two endpoint colours per subset (a subset, or partition, is a region of the
        // block chosen by a pattern number) and a weight per texel saying where between its subset's endpoints the
        // texel lies. Block layout, a 128-bit little-endian bit string: a Huffman-coded mode (at most 7 bits), hint
        // bits for other transcode targets (skipped), the pattern number for multi-subset modes, the dual-plane
        // channel, the endpoints, then the weights.
        ulong lo = BinaryPrimitives.ReadUInt64LittleEndian(blk), hi = BinaryPrimitives.ReadUInt64LittleEndian(blk[8..]);
        // The mode code is at most 7 bits, so a 128-entry table indexed by the low 7 bits gives the mode directly;
        // its code length is the second number of the mode's ModeHuffCodes pair.
        int mode = HuffModes[blk[0] & 127];
        if (mode >= ModeCount) return false;
        int bitOfs = (int)ModeHuffCodes[mode * 2 + 1];

        if (mode == SolidColorMode)
        {
            uint c = (uint)Bits(lo, hi, bitOfs, 32);
            for (int i = 0; i < 16; i++) BinaryPrimitives.WriteUInt32LittleEndian(pixels[(i * 4)..], c);
            return true;
        }

        bitOfs += ModeTotalHintBits[mode];

        int subsets = 1, commonPattern = 0;
        switch (mode)
        {
            case 2: case 4: case 7: case 9: case 16:
                commonPattern = Read(lo, hi, ref bitOfs, 5);
                subsets = 2;
                break;
            case 3:
                commonPattern = Read(lo, hi, ref bitOfs, 4);
                subsets = 3;
                break;
        }
        ReadOnlySpan<byte> pattern = default, anchors = default;
        if (subsets == 3)
        {
            if (commonPattern >= 11) return false;
            pattern = Patterns3.AsSpan(commonPattern * 16, 16);
            anchors = Anchors3.AsSpan(commonPattern * 3, 3);
        }
        else if (mode == 7)
        {
            if (commonPattern >= 19) return false;
            pattern = Patterns3To2.AsSpan(commonPattern * 16, 16);
            anchors = Anchors3To2.AsSpan(commonPattern * 3, 3);
        }
        else if (subsets == 2)
        {
            if (commonPattern >= 30) return false;
            pattern = Patterns2.AsSpan(commonPattern * 16, 16);
            anchors = Anchors2.AsSpan(commonPattern * 3, 3);
        }

        // Dual-plane modes give one channel (ccs, the component selector) its own second set of weights.
        int planes = 1, ccs = -1;
        switch (mode)
        {
            case 6: case 11: case 13:
                ccs = Read(lo, hi, ref bitOfs, 2);
                planes = 2;
                break;
            case 17:
                ccs = 3;
                planes = 2;
                break;
        }

        int comps = ModeComps[mode], weightBits = ModeWeightBits[mode], range = ModeEndpointRanges[mode];
        int totalValues = comps * 2 * subsets;

        // BISE (bounded integer sequence encoding, from ASTC) stores values whose range is 2^bits, 3 * 2^bits or
        // 5 * 2^bits: the plain low bits, plus a trit (base-3 digit) or quint (base-5 digit) on top. UASTC packs the
        // digits as plain base-3/base-5 numbers, five trits in 8 bits or three quints in 7, all before the plain
        // bits; a final partial group uses only as many bits as its digits need.
        // ---- endpoints: BISE with UASTC's packing of trits (5 per 8 bits) and quints (3 per 7 bits) up front
        Span<byte> ep = stackalloc byte[18];
        int epBits = BiseRanges[range * 3], epTrits = BiseRanges[range * 3 + 1], epQuints = BiseRanges[range * 3 + 2];
        int totalTqs = 0, bundle = 0, mul = 0;
        if (epTrits != 0) { totalTqs = (totalValues + 4) / 5; bundle = 5; mul = 3; }
        else if (epQuints != 0) { totalTqs = (totalValues + 2) / 3; bundle = 3; mul = 5; }
        Span<int> tq = stackalloc int[8];
        for (int i = 0; i < totalTqs; i++)
        {
            int n = epTrits != 0 ? 8 : 7;
            if (i == totalTqs - 1)
            {
                int remaining = totalValues - (totalTqs - 1) * bundle;
                if (epTrits != 0) n = remaining switch { 1 => 2, 2 => 4, 3 => 5, 4 => 7, _ => n };
                else n = remaining switch { 1 => 3, 2 => 5, _ => n };
            }
            tq[i] = Read(lo, hi, ref bitOfs, n);
        }
        int accum = 0, accumRemaining = 0, nextTq = 0;
        for (int i = 0; i < totalValues; i++)
        {
            int value = Read(lo, hi, ref bitOfs, epBits);
            if (totalTqs != 0)
            {
                if (accumRemaining == 0) { accum = tq[nextTq++]; accumRemaining = bundle; }
                int v = accum % mul;
                accum /= mul;
                accumRemaining--;
                value |= v << epBits;
            }
            ep[i] = (byte)value;
        }

        // The encoder orders the endpoints so that each anchor texel's weight has a top bit of 0, hence one bit
        // fewer. Dual-plane weights alternate: plane 0 then plane 1 for each texel.
        // ---- weights (the first texel of each subset, its anchor, drops the top bit)
        Span<byte> w = stackalloc byte[32];
        if (mode == 18)
        {
            for (int i = 0; i < 16; i++) w[i] = (byte)Read(lo, hi, ref bitOfs, i == 0 ? weightBits - 1 : weightBits);
        }
        else
        {
            ulong bits = Bits(lo, hi, bitOfs, 64);
            int o = 0;
            ulong mask = (1UL << weightBits) - 1, anchorMask = (1UL << (weightBits - 1)) - 1;
            if (planes == 2)
            {
                w[0] = (byte)(bits & anchorMask); o += weightBits - 1;
                w[1] = (byte)((bits >> o) & anchorMask); o += weightBits - 1;
                for (int i = 2; i < 32; i++) { w[i] = (byte)((bits >> o) & mask); o += weightBits; }
            }
            else if (subsets == 1)
            {
                w[0] = (byte)(bits & anchorMask); o += weightBits - 1;
                for (int i = 1; i < 16; i++) { w[i] = (byte)((bits >> o) & mask); o += weightBits; }
            }
            else
            {
                int a0 = anchors[0], a1 = anchors[1], a2 = anchors[2];
                for (int i = 0; i < 16; i++)
                {
                    if (i == a0 || i == a1 || i == a2) { w[i] = (byte)((bits >> o) & anchorMask); o += weightBits - 1; }
                    else { w[i] = (byte)((bits >> o) & mask); o += weightBits; }
                }
            }
        }

        // ---- unpack: unquantise endpoints, build each subset's palette, look texels up
        // Endpoint values go through ASTC unquantisation to 0..255. Two-component modes are luminance + alpha, so L
        // is copied to R, G and B; three-component modes get alpha 255.
        int c4 = Math.Min(4, comps);
        Span<byte> e = stackalloc byte[3 * 8];          // [subset][low/high][rgba]
        for (int s = 0; s < subsets; s++)
        {
            int b = s * c4 * 2;
            if (c4 == 2)
            {
                byte ll = Unquant[range * 256 + ep[b]], lh = Unquant[range * 256 + ep[b + 1]];
                byte al = Unquant[range * 256 + ep[b + 2]], ah = Unquant[range * 256 + ep[b + 3]];
                e[s * 8 + 0] = e[s * 8 + 1] = e[s * 8 + 2] = ll; e[s * 8 + 3] = al;
                e[s * 8 + 4] = e[s * 8 + 5] = e[s * 8 + 6] = lh; e[s * 8 + 7] = ah;
            }
            else
            {
                for (int c = 0; c < 4; c++)
                {
                    e[s * 8 + c] = c < c4 ? Unquant[range * 256 + ep[b + c * 2]] : (byte)255;
                    e[s * 8 + 4 + c] = c < c4 ? Unquant[range * 256 + ep[b + c * 2 + 1]] : (byte)255;
                }
            }
        }

        // Precompute every possible interpolated colour of each subset (2^weightBits of them); texels are then
        // lookups.
        int levels = 1 << weightBits;
        int[] wt = weightBits switch { 1 => Weights1, 2 => Weights2, 3 => Weights3, 4 => Weights4, _ => Weights5 };
        Span<byte> pal = stackalloc byte[3 * 32 * 4];    // [subset][level][rgba]
        for (int s = 0; s < subsets; s++)
        {
            for (int l = 0; l < levels; l++)
            {
                int q = (s * 32 + l) * 4, wl = wt[l];
                if (c4 == 2)
                {
                    byte lc = Interpolate(e[s * 8], e[s * 8 + 4], wl), ac = Interpolate(e[s * 8 + 3], e[s * 8 + 7], wl);
                    pal[q] = pal[q + 1] = pal[q + 2] = lc;
                    pal[q + 3] = ac;
                }
                else
                {
                    for (int c = 0; c < 4; c++) pal[q + c] = c < c4 ? Interpolate(e[s * 8 + c], e[s * 8 + 4 + c], wl) : (byte)255;
                }
            }
        }

        if (planes == 1)
        {
            for (int i = 0; i < 16; i++)
            {
                int s = subsets == 1 ? 0 : pattern[i];
                pal.Slice((s * 32 + w[i]) * 4, 4).CopyTo(pixels[(i * 4)..]);
            }
        }
        else
        {
            for (int i = 0; i < 16; i++)
            {
                int q0 = w[i * 2] * 4, q1 = w[i * 2 + 1] * 4;
                for (int c = 0; c < 4; c++) pixels[i * 4 + c] = c == ccs ? pal[q1 + c] : pal[q0 + c];
            }
        }
        return true;
    }

    // The endpoints are widened to 16 bits (x * 257), blended with the weight in 64ths, rounded, and the top 8 bits
    // kept.
    /// <summary>ASTC LDR weight interpolation of 8-bit endpoints (decode_unorm8 off), as basisu's astc_interpolate(srgb: false).</summary>
    private static byte Interpolate(int l, int h, int w)
    {
        l = (l << 8) | l;
        h = (h << 8) | h;
        return (byte)(((l * (64 - w) + h * w + 32) >> 6) >> 8);
    }

    /// <summary>Up to 64 bits of the 128-bit little-endian block starting at bit <paramref name="ofs"/>.</summary>
    private static ulong Bits(ulong lo, ulong hi, int ofs, int n)
    {
        ulong v = ofs >= 128 ? 0 : ofs >= 64 ? hi >> (ofs - 64) : ofs == 0 ? lo : (lo >> ofs) | (hi << (64 - ofs));
        return n >= 64 ? v : v & ((1UL << n) - 1);
    }

    private static int Read(ulong lo, ulong hi, ref int ofs, int n)
    {
        if (n == 0) return 0;
        int v = (int)Bits(lo, hi, ofs, n);
        ofs += n;
        return v;
    }
}
