namespace TarazedCad.Imaging;

/// <summary>
/// JPEG decoder (baseline and progressive Huffman, 8-bit, any sampling factors, restart intervals, greyscale, YCbCr,
/// Adobe RGB/CMYK/YCCK). Enough for the textures found in glTF/GLB files and photos used as decals. Arithmetic coding,
/// lossless and 12-bit JPEGs are rejected with <see cref="NotSupportedException"/>.
/// </summary>
public static class JpegCodec
{
    /// <summary>True when the bytes start with the JPEG SOI marker.</summary>
    public static bool IsJpeg(ReadOnlySpan<byte> data) => data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    // Coefficients are transmitted in zig-zag order, lowest spatial frequencies first (ITU-T T.81 figure A.6); entry
    // k is the row-major position in the 8x8 block of the k-th coefficient sent.
    private static readonly int[] ZigZag =
    {
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21,
        28, 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61,
        54, 47, 55, 62, 63,
    };

    private static readonly float[] IdctTable = BuildIdct();

    // Basis of the 8-point inverse DCT (T.81 section A.3.3). The 2D inverse transform is separable, so Idct applies
    // this 8x8 matrix to the rows and then to the columns: a direct matrix product rather than a fast factorisation.
    private static float[] BuildIdct()
    {
        // t[x * 8 + u] = C(u)/2 · cos((2x+1)uπ/16)
        var t = new float[64];
        for (int x = 0; x < 8; x++)
            for (int u = 0; u < 8; u++)
                t[x * 8 + u] = (float)((u == 0 ? Math.Sqrt(0.5) : 1.0) * 0.5 * Math.Cos((2 * x + 1) * u * Math.PI / 16));
        return t;
    }

    /// <summary>
    /// A canonical Huffman table from a DHT segment (T.81 annex C): codes are assigned in order of length, counting
    /// up. Codes of up to 9 bits decode through a 512-entry lookup on the next 9 bits; longer ones fall back to the
    /// MaxCode/ValPtr/MinCode search of T.81 section F.2.2.3.
    /// </summary>
    private sealed class Huffman
    {
        public readonly byte[] LookLen = new byte[512];
        public readonly byte[] LookVal = new byte[512];
        public readonly int[] MaxCode = new int[18];
        public readonly int[] ValPtr = new int[17];
        public readonly int[] MinCode = new int[17];
        public byte[] Values = Array.Empty<byte>();

        public Huffman(ReadOnlySpan<byte> counts, byte[] values)
        {
            Values = values;
            int code = 0, k = 0;
            for (int len = 1; len <= 16; len++)
            {
                int n = counts[len - 1];
                ValPtr[len] = k; MinCode[len] = code;
                for (int i = 0; i < n; i++, k++, code++)
                {
                    if (len <= 9)
                    {
                        int shift = 9 - len, first = code << shift;
                        for (int f = 0; f < 1 << shift; f++) { LookLen[first + f] = (byte)len; LookVal[first + f] = values[k]; }
                    }
                }
                MaxCode[len] = n > 0 ? code - 1 : -1;
                code <<= 1;
            }
            MaxCode[17] = int.MaxValue;
        }
    }

    private sealed class Component
    {
        // H and V are the component's horizontal and vertical sampling factors (for 4:2:0 chroma at half resolution,
        // luma has 2x2 and chroma 1x1); Tq selects the quantisation table. Coeffs holds 64 coefficients per 8x8
        // block in natural order, Pred the running DC value of the component.
        public int Id, H, V, Tq;
        public int BlocksPerLine, BlocksPerColumn, Stride, Rows;
        public short[] Coeffs = Array.Empty<short>();
        public Huffman? Dc, Ac;
        public int Pred;
        public byte[] Plane = Array.Empty<byte>();
    }

    // Bit reader over entropy-coded data, most significant bit first. A 0xFF data byte is followed by a stuffed 0x00
    // that is dropped; any other byte after 0xFF is a marker, and from there on the reader supplies zero bits.
    private ref struct Reader
    {
        public readonly ReadOnlySpan<byte> Data;
        public int Pos;
        public uint Buf;
        public int Count;
        public bool Marker;

        public Reader(ReadOnlySpan<byte> data, int pos) { Data = data; Pos = pos; Buf = 0; Count = 0; Marker = false; }

        public void Reset() { Buf = 0; Count = 0; Marker = false; }

        private void Fill()
        {
            while (Count <= 24)
            {
                uint b = 0;
                if (!Marker && Pos < Data.Length)
                {
                    b = Data[Pos];
                    if (b == 0xFF)
                    {
                        int nb = Pos + 1 < Data.Length ? Data[Pos + 1] : 0xD9;
                        if (nb == 0) Pos += 2;
                        else if (nb == 0xFF) { Pos++; continue; } // fill bytes
                        else { Marker = true; b = 0; }
                    }
                    else Pos++;
                }
                Buf |= b << (24 - Count);
                Count += 8;
            }
        }

        public int Bits(int n)
        {
            if (n == 0) return 0;
            Fill();
            int v = (int)(Buf >> (32 - n));
            Buf <<= n; Count -= n;
            return v;
        }

        public int Bit() => Bits(1);

        public int Decode(Huffman h)
        {
            Fill();
            int peek = (int)(Buf >> 23);
            int l = h.LookLen[peek];
            if (l != 0) { Buf <<= l; Count -= l; return h.LookVal[peek]; }
            for (int len = 10; len <= 16; len++)
            {
                int code = (int)(Buf >> (32 - len));
                if (code <= h.MaxCode[len])
                {
                    Buf <<= len; Count -= len;
                    int idx = h.ValPtr[len] + code - h.MinCode[len];
                    return (uint)idx < (uint)h.Values.Length ? h.Values[idx] : 0;
                }
            }
            Buf <<= 16; Count -= 16; // corrupt data: skip
            return 0;
        }

        // T.81 EXTEND (section F.2.2.1): an s-bit value whose top bit is 0 encodes a negative number.
        public int Receive(int s)
        {
            if (s == 0) return 0;
            int v = Bits(s);
            return v < 1 << (s - 1) ? v - (1 << s) + 1 : v;
        }
    }

    // Pipeline: read marker segments (tables, frame header); each scan Huffman-decodes quantised DCT coefficients
    // into the component blocks (a progressive file refines them over several scans); then dequantise and inverse-DCT
    // every block into a component plane, upsample subsampled chroma and convert YCbCr (or CMYK/YCCK) to RGB.
    /// <summary>Decodes a JPEG file to 8-bit RGBA (row 0 = top).</summary>
    public static (byte[] Rgba, int Width, int Height) Decode(byte[] data)
    {
        if (!IsJpeg(data)) throw new InvalidDataException("Not a JPEG file.");
        var quant = new ushort[4][];
        var dcTables = new Huffman?[4];
        var acTables = new Huffman?[4];
        Component[] comps = Array.Empty<Component>();
        int width = 0, height = 0, maxH = 1, maxV = 1, mcusPerLine = 0, mcusPerColumn = 0, restart = 0;
        bool progressive = false, frameSeen = false, scanSeen = false;
        int adobeTransform = -1;
        bool jfif = false;
        int pos = 2;

        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF) { pos++; continue; }
            int marker = data[pos + 1];
            if (marker == 0xFF) { pos++; continue; }
            pos += 2;
            if (marker == 0xD9) break;                                // EOI
            if (marker is >= 0xD0 and <= 0xD7 || marker == 0x01) continue; // stray RST / TEM
            // Every other marker is followed by a 2-byte big-endian length that counts itself.
            int len = (data[pos] << 8) | data[pos + 1];
            if (len < 2 || pos + len > data.Length) throw new InvalidDataException("Truncated JPEG segment.");
            var seg = data.AsSpan(pos + 2, len - 2);
            // Every field read below is checked against the segment's length first: a malformed file is rejected with
            // InvalidDataException, never an index error.
            switch (marker)
            {
                case 0xDB: // DQT
                    for (int p = 0; p < seg.Length;)
                    {
                        // DQT: Pq = precision (0 = 8-bit, 1 = 16-bit entries), Tq = table id; 64 entries in zig-zag
                        // order.
                        int pq = seg[p] >> 4, tq = seg[p] & 3; p++;
                        if (pq > 1 || p + 64 * (pq + 1) > seg.Length) throw new InvalidDataException("Bad JPEG quantisation table.");
                        var q = new ushort[64];
                        for (int k = 0; k < 64; k++)
                        {
                            q[ZigZag[k]] = pq == 0 ? seg[p] : (ushort)((seg[p] << 8) | seg[p + 1]);
                            p += pq == 0 ? 1 : 2;
                        }
                        quant[tq] = q;
                    }
                    break;
                case 0xC4: // DHT
                    for (int p = 0; p + 17 <= seg.Length;)
                    {
                        // DHT: Tc = class (0 DC, 1 AC), Th = table id, then 16 counts of codes per length 1-16 and
                        // the symbol values.
                        int tc = seg[p] >> 4, th = seg[p] & 3;
                        var counts = seg.Slice(p + 1, 16);
                        int total = 0; foreach (var c in counts) total += c;
                        // A length can hold at most 2^length codes, fewer the more shorter codes there are.
                        for (int len1 = 1, room = 2; len1 <= 16; len1++, room *= 2)
                        {
                            room -= counts[len1 - 1];
                            if (room < 0) throw new InvalidDataException("Bad JPEG Huffman table (too many codes).");
                        }
                        if (tc > 1 || p + 17 + total > seg.Length) throw new InvalidDataException("Bad JPEG Huffman table.");
                        var values = seg.Slice(p + 17, total).ToArray();
                        var h = new Huffman(counts, values);
                        if (tc == 0) dcTables[th] = h; else acTables[th] = h;
                        p += 17 + total;
                    }
                    break;
                // DRI: restart interval in MCUs. APP0 "JFIF" means YCbCr; the APP14 "Adobe" segment's transform flag
                // says whether the components are untransformed (0, RGB or CMYK), YCbCr (1) or YCCK (2).
                case 0xDD:
                    if (seg.Length < 2) throw new InvalidDataException("Bad JPEG restart interval segment.");
                    restart = (seg[0] << 8) | seg[1];
                    break;
                case 0xE0: if (seg.Length >= 5 && seg[0] == 'J' && seg[1] == 'F' && seg[2] == 'I' && seg[3] == 'F') jfif = true; break;
                case 0xEE:
                    if (seg.Length >= 12 && seg[0] == 'A' && seg[1] == 'd' && seg[2] == 'o' && seg[3] == 'b' && seg[4] == 'e') adobeTransform = seg[11];
                    break;
                case 0xC0: case 0xC1: case 0xC2:
                    {
                        if (frameSeen) throw new InvalidDataException("Multiple JPEG frames.");
                        frameSeen = true;
                        progressive = marker == 0xC2;
                        if (seg.Length < 6) throw new InvalidDataException("Truncated JPEG frame header.");
                        if (seg[0] != 8) throw new NotSupportedException($"{seg[0]}-bit JPEG is not supported.");
                        // SOF0/1/2 frame header: precision, height, width, component count, then per component its
                        // id, (H << 4) | V and Tq. An MCU (minimum coded unit) covers 8 * maxH by 8 * maxV pixels;
                        // component planes are padded to whole MCUs.
                        height = (seg[1] << 8) | seg[2]; width = (seg[3] << 8) | seg[4];
                        int nf = seg[5];
                        if (nf < 1 || seg.Length < 6 + 3 * nf) throw new InvalidDataException("Bad JPEG frame header (component list).");
                        if (width <= 0 || height <= 0) throw new NotSupportedException("JPEG without a height in the frame header is not supported.");
                        if ((long)width * height > 100_000_000) throw new NotSupportedException("JPEG is too large.");
                        comps = new Component[nf];
                        for (int i = 0; i < nf; i++)
                        {
                            // Sampling factors are 1 to 4 (T.81 B.2.2); larger ones would also overflow the plane sizes.
                            int hv = seg[7 + i * 3];
                            if (hv >> 4 is < 1 or > 4 || (hv & 15) is < 1 or > 4) throw new InvalidDataException("Bad JPEG sampling factors.");
                            var c = comps[i] = new Component { Id = seg[6 + i * 3], H = hv >> 4, V = hv & 15, Tq = seg[8 + i * 3] & 3 };
                            maxH = Math.Max(maxH, c.H); maxV = Math.Max(maxV, c.V);
                        }
                        mcusPerLine = (width + 8 * maxH - 1) / (8 * maxH);
                        mcusPerColumn = (height + 8 * maxV - 1) / (8 * maxV);
                        foreach (var c in comps)
                        {
                            c.BlocksPerLine = ((width * c.H + maxH - 1) / maxH + 7) / 8;
                            c.BlocksPerColumn = ((height * c.V + maxV - 1) / maxV + 7) / 8;
                            c.Stride = mcusPerLine * c.H;
                            c.Rows = mcusPerColumn * c.V;
                            // Padding to whole MCUs can push a tall, thin frame past the array limit.
                            if ((long)c.Stride * c.Rows * 64 > Array.MaxLength) throw new NotSupportedException("JPEG is too large.");
                            c.Coeffs = new short[c.Stride * c.Rows * 64];
                        }
                        break;
                    }
                case 0xC3: case 0xC5: case 0xC6: case 0xC7: case 0xC9: case 0xCA: case 0xCB: case 0xCD: case 0xCE: case 0xCF:
                    throw new NotSupportedException("Lossless, hierarchical and arithmetic-coded JPEGs are not supported.");
                case 0xDA: // SOS
                    {
                        if (!frameSeen) throw new InvalidDataException("JPEG scan before frame header.");
                        // SOS: per scan component its DC and AC table ids; then Ss..Se, the zig-zag range of
                        // coefficients this scan carries (spectral selection), and Ah/Al, the bit positions for
                        // progressive refinement (successive approximation).
                        int ns = seg.Length > 0 ? seg[0] : 0;
                        if (ns is < 1 or > 4 || ns > comps.Length || seg.Length < 4 + 2 * ns) throw new InvalidDataException("Bad JPEG scan header.");
                        int ss = seg[1 + ns * 2], se = seg[2 + ns * 2], ah = seg[3 + ns * 2] >> 4, al = seg[3 + ns * 2] & 15;
                        // Progressive scans (T.81 G.1.1.1): a DC scan has Ss = Se = 0, an AC scan one component and
                        // 1 <= Ss <= Se <= 63; bit positions up to 13. A sequential scan always covers 0..63, whatever
                        // it says.
                        if (progressive && ((ss == 0 ? se != 0 : (ss > se || se > 63 || ns != 1)) || ah > 13 || al > 13))
                            throw new InvalidDataException("Bad JPEG progressive scan parameters.");
                        // The tables the scan decodes with: baseline needs both; a progressive DC first pass the DC
                        // table, an AC pass the AC table, a DC refinement neither.
                        bool needDc = !progressive || (ss == 0 && ah == 0), needAc = !progressive || ss > 0;
                        var scomp = new Component[ns];
                        for (int i = 0; i < ns; i++)
                        {
                            int id = seg[1 + i * 2], t = seg[2 + i * 2];
                            var c = comps.FirstOrDefault(x => x.Id == id) ?? throw new InvalidDataException("JPEG scan references an unknown component.");
                            if (t >> 4 > 3 || (t & 15) > 3) throw new InvalidDataException("Bad JPEG Huffman table id.");
                            c.Dc = dcTables[t >> 4]; c.Ac = acTables[t & 15];
                            if ((needDc && c.Dc == null) || (needAc && c.Ac == null)) throw new InvalidDataException("JPEG scan uses a missing Huffman table.");
                            scomp[i] = c;
                        }
                        scanSeen = true;
                        pos += len;
                        pos = DecodeScan(data, pos, scomp, progressive, ss, se, ah, al, restart, mcusPerLine);
                        continue;
                    }
            }
            pos += len;
        }
        if (!frameSeen) throw new InvalidDataException("JPEG has no frame.");
        if (!scanSeen) throw new InvalidDataException("JPEG has no image data (no scan).");

        // Dequantise + inverse DCT into component planes.
        Span<float> tmp = stackalloc float[64];
        Span<float> blk = stackalloc float[64];
        foreach (var c in comps)
        {
            var q = quant[c.Tq] ?? throw new InvalidDataException("Missing JPEG quantisation table.");
            int pw = c.Stride * 8;
            c.Plane = new byte[pw * c.Rows * 8];
            for (int by = 0; by < c.Rows; by++)
                for (int bx = 0; bx < c.Stride; bx++)
                {
                    int off = (by * c.Stride + bx) * 64;
                    // Coefficient times quantiser step gives the DCT value; after the inverse DCT, add 128 to undo
                    // the encoder's level shift (samples are coded as -128..127).
                    for (int i = 0; i < 64; i++) blk[i] = c.Coeffs[off + i] * q[i];
                    Idct(blk, tmp);
                    for (int y = 0; y < 8; y++)
                    {
                        int row = (by * 8 + y) * pw + bx * 8;
                        for (int x = 0; x < 8; x++)
                        {
                            float v = blk[y * 8 + x] + 128f;
                            c.Plane[row + x] = (byte)(v <= 0 ? 0 : v >= 255 ? 255 : (int)(v + 0.5f));
                        }
                    }
                }
            c.Coeffs = Array.Empty<short>();
        }

        var o = new byte[width * height * 4];
        int n = comps.Length;
        // Colour transform decision as libjpeg makes it: an Adobe flag wins; otherwise three components are YCbCr
        // unless their ids spell 'R', 'G', 'B' in a file without a JFIF marker.
        bool transform = n == 4 ? adobeTransform == 2
            : n == 3 && (adobeTransform == 1 || (adobeTransform != 0 && (jfif || !(comps[0].Id == 'R' && comps[1].Id == 'G' && comps[2].Id == 'B'))));
        Span<int> sample = stackalloc int[4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                for (int i = 0; i < n && i < 4; i++)
                {
                    var c = comps[i];
                    int pw = c.Stride * 8;
                    if (c.H == maxH && c.V == maxV) { sample[i] = c.Plane[y * pw + x]; continue; }
                    // Subsampled channel: bilinear between sample centres (libjpeg's "fancy" upsampling).
                    float fx = (x + 0.5f) * c.H / maxH - 0.5f, fy = (y + 0.5f) * c.V / maxV - 0.5f;
                    int cw = (width * c.H + maxH - 1) / maxH, ch = (height * c.V + maxV - 1) / maxV;
                    int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
                    float tx = fx - x0, ty = fy - y0;
                    int xa = Math.Clamp(x0, 0, cw - 1), xb = Math.Clamp(x0 + 1, 0, cw - 1);
                    int ya = Math.Clamp(y0, 0, ch - 1), yb = Math.Clamp(y0 + 1, 0, ch - 1);
                    float top = c.Plane[ya * pw + xa] * (1 - tx) + c.Plane[ya * pw + xb] * tx;
                    float bot = c.Plane[yb * pw + xa] * (1 - tx) + c.Plane[yb * pw + xb] * tx;
                    sample[i] = (int)(top * (1 - ty) + bot * ty + 0.5f);
                }
                int r, g, b;
                if (n == 1) r = g = b = sample[0];
                else if (n == 3 || n == 4)
                {
                    if (transform)
                    {
                        // JFIF YCbCr -> RGB (ITU-R BT.601 coefficients, full 0..255 range).
                        float Y = sample[0], cb = sample[1] - 128f, cr = sample[2] - 128f;
                        r = Clamp(Y + 1.402f * cr); g = Clamp(Y - 0.344136f * cb - 0.714136f * cr); b = Clamp(Y + 1.772f * cb);
                    }
                    else { r = sample[0]; g = sample[1]; b = sample[2]; }
                    if (n == 4)
                    {
                        // Adobe CMYK/YCCK is stored inverted: the decoded values are 255 − ink.
                        int k = sample[3];
                        r = r * k / 255; g = g * k / 255; b = b * k / 255;
                    }
                }
                else { r = g = b = sample[0]; }
                int oi = (y * width + x) * 4;
                o[oi] = (byte)r; o[oi + 1] = (byte)g; o[oi + 2] = (byte)b; o[oi + 3] = 255;
            }
        return (o, width, height);
    }

    private static int Clamp(float v) => v <= 0 ? 0 : v >= 255 ? 255 : (int)(v + 0.5f);

    private static void Idct(Span<float> blk, Span<float> tmp)
    {
        var t = IdctTable;
        // Rows: tmp[y, x] = Σ_u blk[y, u] · t[x, u]
        for (int y = 0; y < 8; y++)
        {
            int r = y * 8;
            float c0 = blk[r], c1 = blk[r + 1], c2 = blk[r + 2], c3 = blk[r + 3], c4 = blk[r + 4], c5 = blk[r + 5], c6 = blk[r + 6], c7 = blk[r + 7];
            for (int x = 0; x < 8; x++)
            {
                int k = x * 8;
                tmp[r + x] = c0 * t[k] + c1 * t[k + 1] + c2 * t[k + 2] + c3 * t[k + 3] + c4 * t[k + 4] + c5 * t[k + 5] + c6 * t[k + 6] + c7 * t[k + 7];
            }
        }
        // Columns: blk[y, x] = Σ_v tmp[v, x] · t[y, v]
        for (int x = 0; x < 8; x++)
        {
            float c0 = tmp[x], c1 = tmp[8 + x], c2 = tmp[16 + x], c3 = tmp[24 + x], c4 = tmp[32 + x], c5 = tmp[40 + x], c6 = tmp[48 + x], c7 = tmp[56 + x];
            for (int y = 0; y < 8; y++)
            {
                int k = y * 8;
                blk[y * 8 + x] = c0 * t[k] + c1 * t[k + 1] + c2 * t[k + 2] + c3 * t[k + 3] + c4 * t[k + 4] + c5 * t[k + 5] + c6 * t[k + 6] + c7 * t[k + 7];
            }
        }
    }

    private static int DecodeScan(byte[] data, int pos, Component[] comps, bool progressive, int ss, int se, int ah, int al,
        int restart, int mcusPerLine)
    {
        var rd = new Reader(data, pos);
        int acState = 0, acNext = 0;
        int localEob = 0;

        void Block(ref Reader r, Component c, int off)
        {
            var co = c.Coeffs;
            if (!progressive)
            {
                // Baseline block: the DC symbol is the bit length of the difference from the previous block's DC,
                // followed by that many bits. Each AC symbol packs a zero run (high nibble) and a bit length (low
                // nibble); 0x00 ends the block (EOB) and 0xF0 skips 16 zeros (ZRL).
                int t = r.Decode(c.Dc!);
                c.Pred += t == 0 ? 0 : r.Receive(t);
                co[off] = (short)c.Pred;
                for (int k = 1; k < 64;)
                {
                    int rs = r.Decode(c.Ac!), s = rs & 15, rr = rs >> 4;
                    if (s == 0) { if (rr < 15) break; k += 16; continue; }
                    k += rr;
                    if (k > 63) break;
                    co[off + ZigZag[k]] = (short)r.Receive(s);
                    k++;
                }
                return;
            }
            // Progressive DC scans: the first sends the DC value shifted down by Al, each refinement scan adds one
            // more bit.
            if (ss == 0)
            {
                if (ah == 0)
                {
                    int t = r.Decode(c.Dc!);
                    c.Pred += (t == 0 ? 0 : r.Receive(t)) * (1 << al);
                    co[off] = (short)c.Pred;
                }
                else if (r.Bit() != 0) co[off] |= (short)(1 << al);
                return;
            }
            if (ah == 0)
            {
                // Progressive first AC scan for band Ss..Se. An EOB run (symbol with run r < 15 and size 0) ends a
                // run of 2^r + (r extra bits) blocks, this one included; localEob counts the blocks of the run still
                // to skip.
                if (localEob > 0) { localEob--; return; }
                for (int k = ss; k <= se;)
                {
                    int rs = r.Decode(c.Ac!), s = rs & 15, rr = rs >> 4;
                    if (s == 0)
                    {
                        if (rr < 15) { localEob = r.Bits(rr) + (1 << rr) - 1; break; }
                        k += 16; continue;
                    }
                    k += rr;
                    if (k > 63) break;
                    co[off + ZigZag[k]] = (short)(r.Receive(s) * (1 << al));
                    k++;
                }
                return;
            }
            // State machine for an AC refinement scan (T.81 section G.1.2.3). Each already non-zero coefficient
            // passed gets one correction bit; new coefficients are +/-1 at bit Al. States: 0 read the next symbol; 1
            // skip 16 zero coefficients (ZRL); 2 skip run zeros, then 3 place the new coefficient at the next zero; 4
            // inside an EOB run, refine only.
            // AC refinement
            {
                int k = ss, run = 0;
                while (k <= se)
                {
                    int z = off + ZigZag[k];
                    int sign = co[z] < 0 ? -1 : 1;
                    switch (acState)
                    {
                        case 0:
                            {
                                int rs = r.Decode(c.Ac!), s = rs & 15;
                                run = rs >> 4;
                                if (s == 0)
                                {
                                    if (run < 15) { localEob = r.Bits(run) + (1 << run); acState = 4; }
                                    else { run = 16; acState = 1; }
                                }
                                else
                                {
                                    acNext = r.Receive(s);
                                    acState = run != 0 ? 2 : 3;
                                }
                                continue;
                            }
                        case 1:
                        case 2:
                            if (co[z] != 0) co[z] += (short)(sign * (r.Bit() << al));
                            else { run--; if (run == 0) acState = acState == 2 ? 3 : 0; }
                            break;
                        case 3:
                            if (co[z] != 0) co[z] += (short)(sign * (r.Bit() << al));
                            else { co[z] = (short)(acNext << al); acState = 0; }
                            break;
                        case 4:
                            if (co[z] != 0) co[z] += (short)(sign * (r.Bit() << al));
                            break;
                    }
                    k++;
                }
                if (acState == 4) { localEob--; if (localEob == 0) acState = 0; }
            }
        }

        // A scan of one component runs over that component's own blocks in raster order; an interleaved scan runs MCU
        // by MCU, each holding V x H blocks of every component. Every restart interval resets the DC predictors and
        // EOB run.
        int total = comps.Length == 1 ? comps[0].BlocksPerLine * comps[0].BlocksPerColumn : mcusPerLine * (comps[0].Rows / comps[0].V);
        int mcu = 0;
        while (mcu < total)
        {
            int toRead = restart > 0 ? Math.Min(total - mcu, restart) : total - mcu;
            foreach (var c in comps) c.Pred = 0;
            localEob = 0; acState = 0;
            for (int n = 0; n < toRead; n++, mcu++)
            {
                if (comps.Length == 1)
                {
                    var c = comps[0];
                    int row = mcu / c.BlocksPerLine, col = mcu % c.BlocksPerLine;
                    Block(ref rd, c, (row * c.Stride + col) * 64);
                }
                else
                {
                    int mr = mcu / mcusPerLine, mc = mcu % mcusPerLine;
                    foreach (var c in comps)
                        for (int j = 0; j < c.V; j++)
                            for (int k = 0; k < c.H; k++)
                            {
                                int row = mr * c.V + j, col = mc * c.H + k;
                                Block(ref rd, c, (row * c.Stride + col) * 64);
                            }
                }
            }
            if (mcu >= total) break;
            // Expect a restart marker.
            rd.Reset();
            int p = rd.Pos;
            while (p + 1 < data.Length && !(data[p] == 0xFF && data[p + 1] is >= 0xD0 and <= 0xD7)) p++;
            if (p + 1 >= data.Length) break;
            rd.Pos = p + 2;
        }
        // Skip to the next marker.
        int q = rd.Pos;
        while (q + 1 < data.Length && !(data[q] == 0xFF && data[q + 1] != 0 && data[q + 1] is not (>= 0xD0 and <= 0xD7) && data[q + 1] != 0xFF)) q++;
        return q;
    }

}
