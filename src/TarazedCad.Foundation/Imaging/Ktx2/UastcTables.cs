// UASTC LDR 4x4 constant tables, extracted with a script from the Basis Universal transcoder
// (transcoder/basisu_transcoder.cpp), Copyright (C) 2019-2026 Binomial LLC, Apache License 2.0.
// See docs/notices/basis_universal.txt.

namespace TarazedCad.Imaging;

internal static class UastcTables
{
    // Mode lookup by the block's low 7 bits; ModeHuffCodes holds (code, code length) per mode.
    // g_uastc_huff_modes (128 values)
    public static readonly byte[] HuffModes =
    {
        11, 0, 10, 3, 11, 15, 12, 7, 11, 18, 10, 5, 11, 14, 12, 9, 11, 0, 10, 4, 11, 16, 12, 8, 11, 18, 10, 6, 11, 2, 12, 13,
        11, 0, 10, 3, 11, 17, 12, 7, 11, 18, 10, 5, 11, 14, 12, 9, 11, 0, 10, 4, 11, 1, 12, 8, 11, 18, 10, 6, 11, 2, 12, 13,
        11, 0, 10, 3, 11, 19, 12, 7, 11, 18, 10, 5, 11, 14, 12, 9, 11, 0, 10, 4, 11, 16, 12, 8, 11, 18, 10, 6, 11, 2, 12, 13,
        11, 0, 10, 3, 11, 17, 12, 7, 11, 18, 10, 5, 11, 14, 12, 9, 11, 0, 10, 4, 11, 1, 12, 8, 11, 18, 10, 6, 11, 2, 12, 13,
    };

    // g_uastc_mode_huff_codes (40 values)
    public static readonly uint[] ModeHuffCodes =
    {
        1, 4, 53, 6, 29, 5, 3, 5, 19, 5, 11, 5, 27, 5, 7, 5, 23, 5, 15, 5,
        2, 3, 0, 2, 6, 3, 31, 5, 13, 5, 5, 7, 21, 6, 37, 6, 9, 4, 69, 7,
    };

    // Per-mode properties, indexed by mode 0-18: bits per weight, BISE endpoint range, subset count, weight planes,
    // endpoint components and hint bits to skip.
    // g_uastc_mode_weight_bits (19 values)
    public static readonly byte[] ModeWeightBits =
    {
        4, 2, 3, 2, 2, 3, 2, 2, 0, 2, 4, 2, 3, 1, 2, 4, 2, 2, 5,
    };

    // g_uastc_mode_endpoint_ranges (19 values)
    public static readonly byte[] ModeEndpointRanges =
    {
        19, 20, 8, 7, 12, 20, 18, 12, 0, 8, 13, 13, 19, 20, 20, 20, 20, 20, 11,
    };

    // g_uastc_mode_subsets (19 values)
    public static readonly byte[] ModeSubsets =
    {
        1, 1, 2, 3, 2, 1, 1, 2, 0, 2, 1, 1, 1, 1, 1, 1, 2, 1, 1,
    };

    // g_uastc_mode_planes (19 values)
    public static readonly byte[] ModePlanes =
    {
        1, 1, 1, 1, 1, 1, 2, 1, 0, 1, 1, 2, 1, 2, 1, 1, 1, 2, 1,
    };

    // g_uastc_mode_comps (19 values)
    public static readonly byte[] ModeComps =
    {
        3, 3, 3, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4, 4, 2, 2, 2, 3,
    };

    // g_uastc_mode_total_hint_bits (19 values)
    public static readonly byte[] ModeTotalHintBits =
    {
        15, 15, 15, 15, 15, 15, 15, 15, 0, 23, 17, 17, 17, 23, 23, 23, 23, 23, 15,
    };

    // Per ASTC range index: (plain bits, trit present, quint present).
    // g_astc_bise_range_table (63 values)
    public static readonly int[] BiseRanges =
    {
        1, 0, 0, 0, 1, 0, 2, 0, 0, 0, 0, 1, 1, 1, 0, 3, 0, 0, 1, 0, 1,
        2, 1, 0, 4, 0, 0, 2, 0, 1, 3, 1, 0, 5, 0, 0, 3, 0, 1, 4, 1, 0,
        6, 0, 0, 4, 0, 1, 5, 1, 0, 7, 0, 0, 5, 0, 1, 6, 1, 0, 8, 0, 0,
    };

    // Weight index -> interpolation factor in 64ths: BC7's tables for 1-3 bit weights, ASTC's for 4 and 5 bits.
    // g_bc7_weights1 (2 values)
    public static readonly int[] Weights1 =
    {
        0, 64,
    };

    // g_bc7_weights2 (4 values)
    public static readonly int[] Weights2 =
    {
        0, 21, 43, 64,
    };

    // g_bc7_weights3 (8 values)
    public static readonly int[] Weights3 =
    {
        0, 9, 18, 27, 37, 46, 55, 64,
    };

    // g_astc_weights4 (16 values)
    public static readonly int[] Weights4 =
    {
        0, 4, 8, 12, 17, 21, 25, 29, 35, 39, 43, 47, 52, 56, 60, 64,
    };

    // g_astc_weights5 (32 values)
    public static readonly int[] Weights5 =
    {
        0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30, 34, 36, 38, 40, 42, 44, 46, 48, 50, 52, 54, 56, 58, 60, 62, 64,
    };

    // Partition patterns: 16 bytes per pattern giving each texel's subset. The anchor tables list, per pattern, the
    // anchor texel of each subset in 3 entries; for two subsets the spare entry is 0, which is always one of the
    // anchors already. Patterns3To2 are mode 7's 2-subset patterns.
    // g_astc_bc7_patterns2 (480 values)
    public static readonly byte[] Patterns2 =
    {
        0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1,
        1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 0, 0, 0, 0, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 0, 0, 0,
        1, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0,
        1, 0, 0, 0, 1, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 1, 0, 0, 0, 1,
        0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 1, 0, 0, 1, 1,
        1, 0, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0,
        1, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 0, 0, 1, 1, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0,
        1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0,
        1, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 0, 1, 1, 0, 0,
    };

    // g_astc_bc7_patterns3 (176 values)
    public static readonly byte[] Patterns3 =
    {
        0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 1, 1, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 2, 2, 2, 2,
        1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 2, 2, 2, 2, 1, 1, 1, 1, 2, 2, 2, 2, 0, 0, 0, 0, 0, 0, 0, 0,
        1, 1, 2, 0, 1, 1, 2, 0, 1, 1, 2, 0, 1, 1, 2, 0, 0, 1, 1, 2, 0, 1, 1, 2, 0, 1, 1, 2, 0, 1, 1, 2,
        0, 2, 1, 1, 0, 2, 1, 1, 0, 2, 1, 1, 0, 2, 1, 1, 2, 0, 0, 0, 2, 0, 0, 0, 2, 1, 1, 1, 2, 1, 1, 1,
        2, 0, 1, 2, 2, 0, 1, 2, 2, 0, 1, 2, 2, 0, 1, 2, 1, 1, 1, 1, 0, 0, 0, 0, 2, 2, 2, 2, 1, 1, 1, 1,
        0, 0, 2, 2, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 2, 2,
    };

    // g_bc7_3_astc2_patterns2 (304 values)
    public static readonly byte[] Patterns3To2 =
    {
        0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0,
        1, 1, 0, 0, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0,
        0, 0, 0, 1, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1,
        1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 1, 1, 1, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 0, 0,
        0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 0, 0, 0,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 1, 0, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 0,
        1, 1, 1, 1, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0,
    };

    // g_astc_bc7_pattern2_anchors (90 values)
    public static readonly byte[] Anchors2 =
    {
        0, 2, 0, 0, 3, 0, 1, 0, 0, 0, 3, 0, 7, 0, 0, 0, 2, 0, 3, 0, 0, 7, 0, 0, 0, 11, 0, 2, 0, 0,
        0, 7, 0, 11, 0, 0, 3, 0, 0, 8, 0, 0, 0, 4, 0, 12, 0, 0, 1, 0, 0, 8, 0, 0, 0, 1, 0, 0, 2, 0,
        0, 4, 0, 8, 0, 0, 1, 0, 0, 0, 2, 0, 4, 0, 0, 0, 1, 0, 4, 0, 0, 1, 0, 0, 4, 0, 0, 1, 0, 0,
    };

    // g_astc_bc7_pattern3_anchors (33 values)
    public static readonly byte[] Anchors3 =
    {
        0, 8, 10, 8, 0, 12, 4, 0, 12, 8, 0, 4, 3, 0, 2, 0, 1, 3, 0, 2, 1, 1, 9, 0, 1, 2, 0, 4, 0, 8, 0, 6, 2,
    };

    // g_bc7_3_astc2_patterns2_anchors (57 values)
    public static readonly byte[] Anchors3To2 =
    {
        0, 4, 0, 0, 2, 0, 2, 0, 0, 0, 7, 0, 8, 0, 0, 0, 1, 0, 0, 3, 0, 0, 1, 0, 2, 0, 0, 0, 1, 0,
        0, 8, 0, 2, 0, 0, 0, 1, 0, 0, 7, 0, 12, 0, 0, 2, 0, 0, 9, 0, 0, 0, 2, 0, 4, 0, 0,
    };

    /// <summary>ASTC endpoint unquantisation parameters per BISE range (bit-replication string B, multiplier C).</summary>
    private static readonly (string B, int C)[] UnquantParams =
    {
        ("", 0), ("", 0), ("", 0), ("", 0), ("000000000", 204), ("", 0), ("000000000", 113), ("b000b0bb0", 93),
        ("", 0), ("b0000bb00", 54), ("cb000cbcb", 44), ("", 0), ("cb0000cbc", 26), ("dcb000dcb", 22), ("", 0),
        ("dcb0000dc", 13), ("edcb000ed", 11), ("", 0), ("edcb0000e", 6), ("fedcb000f", 5), ("", 0),
    };

    /// <summary>Unquantised (0–255) endpoint value for each BISE range and encoded value: Unquant[range * 256 + value].</summary>
    public static readonly byte[] Unquant = BuildUnquant();

    // ASTC endpoint unquantisation (ASTC specification, endpoint unquantization section). Pure bit ranges replicate
    // the bits to fill 8 bits. Trit/quint ranges compute T * C + B, where B is built from the plain bits by the
    // pattern string, XOR with A (the lowest bit spread over 9 bits), then keep A's top bit and drop the low 2 bits.
    private static byte[] BuildUnquant()
    {
        var t = new byte[21 * 256];
        for (int range = 0; range < 21; range++)
        {
            int bits = BiseRanges[range * 3], trits = BiseRanges[range * 3 + 1], quints = BiseRanges[range * 3 + 2];
            if ((trits | quints) != 0 && UnquantParams[range].C == 0) continue;
            int levels = (1 + 2 * trits + 4 * quints) << bits;
            for (int v = 0; v < levels; v++)
            {
                int packedBits = v & ((1 << bits) - 1), packedTq = v >> bits, val;
                if (trits == 0 && quints == 0)
                {
                    // Bit replication to 8 bits.
                    val = 0;
                    int left = 8;
                    while (left > 0)
                    {
                        int n = Math.Min(left, bits);
                        int x = n < bits ? packedBits >> (bits - n) : packedBits;
                        val |= x << (left - n);
                        left -= n;
                    }
                }
                else
                {
                    int a = (packedBits & 1) != 0 ? 511 : 0;
                    var (bStr, c) = UnquantParams[range];
                    int b = 0;
                    for (int i = 0; i < 9; i++)
                    {
                        b <<= 1;
                        if (bStr[i] != '0') b |= (packedBits >> (bStr[i] - 'a')) & 1;
                    }
                    val = packedTq * c + b;
                    val ^= a;
                    val = (a & 0x80) | (val >> 2);
                }
                t[range * 256 + v] = (byte)val;
            }
        }
        return t;
    }
}
