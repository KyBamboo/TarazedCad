using System.Buffers.Binary;

namespace TarazedCad.Imaging;

/// <summary>Chroma subsampling of a JPEG: how many luma pixels share one Cb/Cr sample.</summary>
public enum JpegSubsampling
{
    /// <summary>4:2:0 — one chroma sample per 2×2 pixels (smallest files; what MJPEG players and editors expect).</summary>
    Yuv420,
    /// <summary>4:2:2 — one chroma sample per 2×1 pixels (webcam MJPEG).</summary>
    Yuv422,
    /// <summary>4:4:4 — full-resolution colour (sharp coloured edges, e.g. text and thin coloured lines).</summary>
    Yuv444,
}

/// <summary>
/// Baseline JPEG encoder (JFIF, 8-bit YCbCr, sequential Huffman with the standard tables of ITU-T T.81 Annex K,
/// quality-scaled Annex K quantisation tables as in the IJG library). Used for MJPEG video frames and JPEG stills; the
/// tables are written into every file, so each frame decodes on its own (no "default Huffman table" MJPEG quirk).
/// </summary>
public static class JpegEncoder
{
    private static readonly int[] ZigZag =
    {
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21,
        28, 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61,
        54, 47, 55, 62, 63,
    };

    // ITU-T T.81 Annex K.1 quantisation tables (natural order) for quality 50.
    private static readonly byte[] LumaQuant =
    {
        16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92, 49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99,
    };
    private static readonly byte[] ChromaQuant =
    {
        17, 18, 24, 47, 99, 99, 99, 99, 18, 21, 26, 66, 99, 99, 99, 99, 24, 26, 56, 99, 99, 99, 99, 99, 47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
    };

    // ITU-T T.81 Annex K.3 Huffman tables: code counts per length 1..16 and the symbols in code order.
    private static readonly byte[] DcLumaBits = { 0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0 };
    private static readonly byte[] DcLumaValues = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
    private static readonly byte[] DcChromaBits = { 0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0 };
    private static readonly byte[] DcChromaValues = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
    private static readonly byte[] AcLumaBits = { 0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7d };
    private static readonly byte[] AcLumaValues =
    {
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
        0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xa1, 0x08, 0x23, 0x42, 0xb1, 0xc1, 0x15, 0x52, 0xd1, 0xf0,
        0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0a, 0x16, 0x17, 0x18, 0x19, 0x1a, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2a, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
        0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
        0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5, 0xa6, 0xa7,
        0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3, 0xc4, 0xc5,
        0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda, 0xe1, 0xe2,
        0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf1, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
        0xf9, 0xfa,
    };
    private static readonly byte[] AcChromaBits = { 0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77 };
    private static readonly byte[] AcChromaValues =
    {
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
        0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91, 0xa1, 0xb1, 0xc1, 0x09, 0x23, 0x33, 0x52, 0xf0,
        0x15, 0x62, 0x72, 0xd1, 0x0a, 0x16, 0x24, 0x34, 0xe1, 0x25, 0xf1, 0x17, 0x18, 0x19, 0x1a, 0x26,
        0x27, 0x28, 0x29, 0x2a, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
        0x49, 0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
        0x69, 0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
        0x88, 0x89, 0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5,
        0xa6, 0xa7, 0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3,
        0xc4, 0xc5, 0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda,
        0xe2, 0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
        0xf9, 0xfa,
    };

    /// <summary>Code and length per symbol of a canonical Huffman table (T.81 Annex C).</summary>
    private sealed class HuffTable
    {
        public readonly ushort[] Code = new ushort[256];
        public readonly byte[] Length = new byte[256];
        public HuffTable(byte[] bits, byte[] values)
        {
            int code = 0, k = 0;
            for (int len = 1; len <= 16; len++)
            {
                for (int i = 0; i < bits[len - 1]; i++)
                {
                    Code[values[k]] = (ushort)code; Length[values[k]] = (byte)len;
                    k++; code++;
                }
                code <<= 1;
            }
        }
    }

    private static readonly HuffTable DcLuma = new(DcLumaBits, DcLumaValues), DcChroma = new(DcChromaBits, DcChromaValues);
    private static readonly HuffTable AcLuma = new(AcLumaBits, AcLumaValues), AcChroma = new(AcChromaBits, AcChromaValues);

    /// <summary>DCT basis: Basis[u * 8 + x] = C(u)/2 · cos((2x+1)uπ/16).</summary>
    private static readonly float[] Basis = BuildBasis();

    private static float[] BuildBasis()
    {
        var t = new float[64];
        for (int u = 0; u < 8; u++)
            for (int x = 0; x < 8; x++)
                t[u * 8 + x] = (float)((u == 0 ? Math.Sqrt(0.5) : 1.0) * 0.5 * Math.Cos((2 * x + 1) * u * Math.PI / 16));
        return t;
    }

    /// <summary>
    /// Quality-scaled quantisation table (natural order) exactly as the IJG library scales Annex K: quality 50 is the
    /// table itself, 100 is all ones (near lossless), 1 is the coarsest.
    /// </summary>
    public static int[] QuantTable(int quality, bool chroma)
    {
        quality = Math.Clamp(quality, 1, 100);
        // IJG scaling: percentage factor 5000 / quality below 50, 200 - 2 * quality from 50 up; entries are clamped
        // to 1..255 so they fit the 8-bit tables of a baseline file.
        int scale = quality < 50 ? 5000 / quality : 200 - quality * 2;
        var src = chroma ? ChromaQuant : LumaQuant;
        var q = new int[64];
        for (int i = 0; i < 64; i++) q[i] = Math.Clamp((src[i] * scale + 50) / 100, 1, 255);
        return q;
    }

    /// <summary>Encodes 8-bit RGBA pixels (row 0 = top; alpha ignored) as a baseline JFIF JPEG.</summary>
    /// <param name="quality">1–100 (IJG scale; 85–95 is visually transparent for renders).</param>
    public static byte[] Encode(byte[] rgba, int width, int height, int quality = 90, JpegSubsampling subsampling = JpegSubsampling.Yuv420)
    {
        using var ms = new MemoryStream(Math.Max(1024, width * height / 4));
        Encode(ms, rgba, width, height, quality, subsampling);
        return ms.ToArray();
    }

    /// <summary>Writes a baseline JFIF JPEG of 8-bit RGBA pixels (row 0 = top; alpha ignored) to <paramref name="output"/>.</summary>
    public static void Encode(Stream output, byte[] rgba, int width, int height, int quality = 90, JpegSubsampling subsampling = JpegSubsampling.Yuv420)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(rgba);
        if (width < 1 || height < 1 || width > 65535 || height > 65535) throw new ArgumentOutOfRangeException(nameof(width), "JPEG sizes are 1–65535 pixels.");
        if (rgba.Length < (long)width * height * 4) throw new ArgumentException("Pixel buffer is smaller than width × height × 4.", nameof(rgba));
        // Pipeline: RGB -> level-shifted YCbCr planes -> chroma downsampling -> per MCU, each 8x8 block goes through
        // the forward DCT, quantisation and zig-zag reordering, then Huffman coding (DC as a difference from the
        // previous block, AC as zero-run/size symbols) into the bit writer. hs and vs are luma's sampling factors.
        int hs = subsampling == JpegSubsampling.Yuv444 ? 1 : 2, vs = subsampling == JpegSubsampling.Yuv420 ? 2 : 1;
        int mcuW = 8 * hs, mcuH = 8 * vs;
        int mcusX = (width + mcuW - 1) / mcuW, mcusY = (height + mcuH - 1) / mcuH;
        int pw = mcusX * mcuW, ph = mcusY * mcuH;

        // Colour conversion (JFIF full-range YCbCr, level-shifted by −128) into planes padded to whole MCUs by edge replication.
        var Y = new float[pw * ph];
        int cw = pw / hs, ch = ph / vs;
        var cbFull = new float[pw * ph];
        var crFull = new float[pw * ph];
        for (int y = 0; y < ph; y++)
        {
            int sy = Math.Min(y, height - 1);
            for (int x = 0; x < pw; x++)
            {
                int sx = Math.Min(x, width - 1);
                int i = (sy * width + sx) * 4;
                float r = rgba[i], g = rgba[i + 1], b = rgba[i + 2];
                int o = y * pw + x;
                Y[o] = 0.299f * r + 0.587f * g + 0.114f * b - 128f;
                cbFull[o] = -0.168736f * r - 0.331264f * g + 0.5f * b;
                crFull[o] = 0.5f * r - 0.418688f * g - 0.081312f * b;
            }
        }
        float[] Cb, Cr;
        if (hs == 1 && vs == 1) { Cb = cbFull; Cr = crFull; }
        else
        {
            // Box-filter downsampling (sample centred between the pixels it covers, as JFIF specifies).
            Cb = new float[cw * ch]; Cr = new float[cw * ch];
            float inv = 1f / (hs * vs);
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                {
                    float sb = 0, sr = 0;
                    for (int dy = 0; dy < vs; dy++)
                        for (int dx = 0; dx < hs; dx++)
                        {
                            int o = (y * vs + dy) * pw + x * hs + dx;
                            sb += cbFull[o]; sr += crFull[o];
                        }
                    Cb[y * cw + x] = sb * inv; Cr[y * cw + x] = sr * inv;
                }
        }

        var qL = QuantTable(quality, false);
        var qC = QuantTable(quality, true);
        var bw = new BitWriter(output);
        WriteHeaders(output, width, height, qL, qC, hs, vs);

        // Reciprocal quantisers: coefficient × (1/q) rounded to nearest.
        var rqL = new float[64]; var rqC = new float[64];
        for (int i = 0; i < 64; i++) { rqL[i] = 1f / qL[i]; rqC[i] = 1f / qC[i]; }
        Span<float> block = stackalloc float[64];
        Span<float> tmp = stackalloc float[64];
        Span<int> coef = stackalloc int[64];
        // MCU order (T.81 section A.2.3): hs x vs luma blocks left to right, top to bottom, then one Cb and one Cr
        // block.
        int predY = 0, predCb = 0, predCr = 0;
        for (int my = 0; my < mcusY; my++)
            for (int mx = 0; mx < mcusX; mx++)
            {
                for (int by = 0; by < vs; by++)
                    for (int bx = 0; bx < hs; bx++)
                    {
                        Load(Y, pw, mx * mcuW + bx * 8, my * mcuH + by * 8, block);
                        Fdct(block, tmp, rqL, coef);
                        EncodeBlock(bw, coef, ref predY, DcLuma, AcLuma);
                    }
                Load(Cb, cw, mx * 8, my * 8, block);
                Fdct(block, tmp, rqC, coef);
                EncodeBlock(bw, coef, ref predCb, DcChroma, AcChroma);
                Load(Cr, cw, mx * 8, my * 8, block);
                Fdct(block, tmp, rqC, coef);
                EncodeBlock(bw, coef, ref predCr, DcChroma, AcChroma);
            }
        bw.Flush();
        output.WriteByte(0xFF); output.WriteByte(0xD9); // EOI
    }

    private static void Load(float[] plane, int stride, int x0, int y0, Span<float> block)
    {
        for (int y = 0; y < 8; y++)
        {
            int o = (y0 + y) * stride + x0;
            for (int x = 0; x < 8; x++) block[y * 8 + x] = plane[o + x];
        }
    }

    /// <summary>Separable 2-D DCT-II of a level-shifted block, quantised; <paramref name="coef"/> gets zig-zag order.</summary>
    private static void Fdct(Span<float> block, Span<float> tmp, float[] recipQuant, Span<int> coef)
    {
        var c = Basis;
        // Rows: tmp[y, u] = Σx block[y, x]·c[u, x]
        for (int y = 0; y < 8; y++)
            for (int u = 0; u < 8; u++)
            {
                float s = 0;
                for (int x = 0; x < 8; x++) s += block[y * 8 + x] * c[u * 8 + x];
                tmp[y * 8 + u] = s;
            }
        // Columns: F[v, u] = Σy tmp[y, u]·c[v, y]
        for (int v = 0; v < 8; v++)
            for (int u = 0; u < 8; u++)
            {
                float s = 0;
                for (int y = 0; y < 8; y++) s += tmp[y * 8 + u] * c[v * 8 + y];
                block[v * 8 + u] = s;
            }
        for (int k = 0; k < 64; k++)
        {
            int n = ZigZag[k];
            coef[k] = (int)MathF.Round(block[n] * recipQuant[n], MidpointRounding.AwayFromZero);
        }
    }

    // JPEG size category (SSSS): the number of bits needed for |v|. The value itself is then written in that many
    // bits, negative values as v + 2^s - 1 (the one's complement of |v|), which the decoder's EXTEND step reverses.
    private static int Category(int v)
    {
        v = Math.Abs(v);
        int n = 0;
        while (v != 0) { n++; v >>= 1; }
        return n;
    }

    private static void EncodeBlock(BitWriter bw, ReadOnlySpan<int> coef, ref int pred, HuffTable dc, HuffTable ac)
    {
        // DC: Huffman code for the category of the difference, then its bits. AC: runs of more than 15 zeros are
        // split with ZRL (0xF0); each non-zero coefficient is the symbol run << 4 | category plus its bits; EOB
        // (0x00) ends the block early when only zeros remain.
        int diff = coef[0] - pred;
        pred = coef[0];
        int s = Category(diff);
        bw.Write(dc.Code[s], dc.Length[s]);
        if (s > 0) bw.Write(diff < 0 ? diff + (1 << s) - 1 : diff, s);
        int run = 0;
        for (int k = 1; k < 64; k++)
        {
            int v = coef[k];
            if (v == 0) { run++; continue; }
            while (run > 15) { bw.Write(ac.Code[0xF0], ac.Length[0xF0]); run -= 16; }
            int cat = Category(v);
            if (cat > 10) { cat = 10; v = v < 0 ? -1023 : 1023; } // cannot happen with ≥ 1 quantisers on 8-bit data; guards the tables
            int sym = (run << 4) | cat;
            bw.Write(ac.Code[sym], ac.Length[sym]);
            bw.Write(v < 0 ? v + (1 << cat) - 1 : v, cat);
            run = 0;
        }
        if (run > 0) bw.Write(ac.Code[0x00], ac.Length[0x00]); // EOB
    }

    private static void WriteHeaders(Stream o, int width, int height, int[] qL, int[] qC, int hs, int vs)
    {
        void Marker(int m) { o.WriteByte(0xFF); o.WriteByte((byte)m); }
        void U16(int v) { o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v); }
        Marker(0xD8); // SOI
        // APP0 JFIF 1.01, no thumbnail, 1:1 pixel aspect.
        Marker(0xE0); U16(16);
        o.Write("JFIF\0"u8); o.WriteByte(1); o.WriteByte(1); o.WriteByte(0); U16(1); U16(1); o.WriteByte(0); o.WriteByte(0);
        // DQT: two 8-bit tables in zig-zag order.
        Marker(0xDB); U16(2 + 2 * 65);
        o.WriteByte(0); for (int k = 0; k < 64; k++) o.WriteByte((byte)qL[ZigZag[k]]);
        o.WriteByte(1); for (int k = 0; k < 64; k++) o.WriteByte((byte)qC[ZigZag[k]]);
        // SOF0: baseline, 8-bit, three components (Y with the sampling factors, Cb and Cr 1×1).
        Marker(0xC0); U16(8 + 3 * 3); o.WriteByte(8); U16(height); U16(width); o.WriteByte(3);
        o.WriteByte(1); o.WriteByte((byte)((hs << 4) | vs)); o.WriteByte(0);
        o.WriteByte(2); o.WriteByte(0x11); o.WriteByte(1);
        o.WriteByte(3); o.WriteByte(0x11); o.WriteByte(1);
        // DHT: the four standard tables.
        int len = 2 + 4 * 17 + DcLumaValues.Length + AcLumaValues.Length + DcChromaValues.Length + AcChromaValues.Length;
        Marker(0xC4); U16(len);
        void Table(int cls, int id, byte[] bits, byte[] values) { o.WriteByte((byte)((cls << 4) | id)); o.Write(bits); o.Write(values); }
        Table(0, 0, DcLumaBits, DcLumaValues);
        Table(1, 0, AcLumaBits, AcLumaValues);
        Table(0, 1, DcChromaBits, DcChromaValues);
        Table(1, 1, AcChromaBits, AcChromaValues);
        // SOS: all three components, full spectral range.
        Marker(0xDA); U16(6 + 2 * 3); o.WriteByte(3);
        // Per component: id and table selectors (DC << 4 | AC): Y uses tables 0, Cb and Cr tables 1. Then Ss = 0,
        // Se = 63, Ah/Al = 0: a single sequential scan of all coefficients.
        o.WriteByte(1); o.WriteByte(0x00);
        o.WriteByte(2); o.WriteByte(0x11);
        o.WriteByte(3); o.WriteByte(0x11);
        o.WriteByte(0); o.WriteByte(63); o.WriteByte(0);
    }

    /// <summary>Entropy-coded segment writer: MSB-first bits with 0xFF byte stuffing, padded with 1-bits at the end.</summary>
    private sealed class BitWriter
    {
        private readonly Stream _s;
        private readonly byte[] _buf = new byte[8192];
        private int _n;
        private uint _acc;
        private int _bits;
        public BitWriter(Stream s) { _s = s; }

        public void Write(int value, int count)
        {
            if (count == 0) return;
            _acc = (_acc << count) | ((uint)value & ((1u << count) - 1));
            _bits += count;
            while (_bits >= 8)
            {
                _bits -= 8;
                byte b = (byte)(_acc >> _bits);
                Put(b);
                if (b == 0xFF) Put(0);
            }
            _acc &= (1u << _bits) - 1;
        }

        private void Put(byte b)
        {
            if (_n == _buf.Length) { _s.Write(_buf, 0, _n); _n = 0; }
            _buf[_n++] = b;
        }

        public void Flush()
        {
            // Pad the last byte with 1 bits, as T.81 section F.1.2.3 requires.
            if (_bits > 0) Write((1 << (8 - _bits)) - 1, 8 - _bits);
            _s.Write(_buf, 0, _n); _n = 0;
        }
    }

    /// <summary>Reads the frame size of a JPEG (SOF marker) without decoding it; null if none is found.</summary>
    public static (int Width, int Height)? ReadSize(ReadOnlySpan<byte> data)
    {
        if (!JpegCodec.IsJpeg(data)) return null;
        int pos = 2;
        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF) { pos++; continue; }
            int m = data[pos + 1];
            if (m == 0xFF) { pos++; continue; }
            pos += 2;
            if (m is 0xD8 or 0x01 or >= 0xD0 and <= 0xD7) continue;
            if (m == 0xD9 || m == 0xDA) return null;
            int len = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
            // SOFn markers are 0xC0-0xCF except 0xC4 (DHT), 0xC8 (reserved) and 0xCC (DAC). Their payload begins with
            // the precision byte, then height and width (big-endian).
            if (m is >= 0xC0 and <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC && pos + 7 <= data.Length)
                return (BinaryPrimitives.ReadUInt16BigEndian(data[(pos + 5)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(pos + 3)..]));
            pos += len;
        }
        return null;
    }
}
