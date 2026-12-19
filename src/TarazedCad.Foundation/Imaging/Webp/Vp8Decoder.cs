// Lossy VP8 key-frame decoder for WebP. Ported from libwebp (src/dec/vp8_dec.c, tree_dec.c, quant_dec.c,
// frame_dec.c, src/dsp/dec.c, src/utils/bit_reader*): https://github.com/webmproject/libwebp
// Copyright (c) 2010, Google Inc. All rights reserved. BSD-3-Clause, see docs/notices/libwebp.txt.

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace TarazedCad.Imaging;

// Each bit is decoded with an 8-bit probability p that it is 0: the current range is split at about range * p / 256;
// a value below the split is a 0 and keeps the lower part, otherwise a 1 and the upper part. The range is then
// renormalised (shifted left) back to 128-255, pulling in fresh bits of the value.
/// <summary>VP8 boolean (arithmetic) decoder, RFC 6386 section 7. Same register layout as libwebp (56-bit loads).</summary>
internal struct Vp8BoolReader
{
    private byte[] _buf;
    private int _pos, _end, _max;
    private ulong _value;
    private uint _range; // range - 1, in [126, 254]
    private int _bits;   // number of valid bits left
    public bool Eof;

    /// <summary>Starts reading <paramref name="size"/> bytes at <paramref name="start"/>. False when the first byte is out of range.</summary>
    public bool Init(byte[] buf, int start, int size)
    {
        _buf = buf; _pos = start; _end = start + size;
        _max = size >= 8 ? start + size - 8 + 1 : start;
        _range = 255 - 1; _value = 0; _bits = -8; Eof = false;
        LoadNewBytes();
        return (_value >> _bits) <= _range;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void LoadNewBytes()
    {
        if (_pos < _max)
        {
            ulong inBits = BinaryPrimitives.ReadUInt64BigEndian(_buf.AsSpan(_pos, 8));
            _pos += 7;
            _value = (inBits >> 8) | (_value << 56);
            _bits += 56;
        }
        else LoadFinalBytes();
    }

    private void LoadFinalBytes()
    {
        if (_pos < _end) { _bits += 8; _value = _buf[_pos++] | (_value << 8); }
        else if (!Eof) { _value <<= 8; _bits += 8; Eof = true; }
        else _bits = 0; // keeps shifts defined; the caller reports the truncation
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetBit(int prob)
    {
        uint range = _range;
        if (_bits < 0) LoadNewBytes();
        int pos = _bits;
        uint split = (range * (uint)prob) >> 8;
        uint value = (uint)(_value >> pos);
        int bit;
        if (value > split) { range -= split; _value -= (ulong)(split + 1) << pos; bit = 1; }
        else { range = split + 1; bit = 0; }
        // 7 ^ log2(range) = 7 - log2(range) for range 1..255: the shift that moves the range's top bit back to
        // bit 7.
        int shift = 7 ^ BitOperations.Log2(range);
        range <<= shift;
        _bits -= shift;
        _range = range - 1;
        return bit;
    }

    /// <summary>Applies an equiprobable sign bit to <paramref name="v"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetSigned(int v) => GetBit(0x80) != 0 ? -v : v;

    public int GetValue(int bits)
    {
        int v = 0;
        while (bits-- > 0) v |= GetBit(0x80) << bits;
        return v;
    }

    public int GetSignedValue(int bits)
    {
        int value = GetValue(bits);
        return GetBit(0x80) != 0 ? -value : value;
    }

    public bool Get() => GetBit(0x80) != 0;
}

/// <summary>
/// Decodes a VP8 key frame ("VP8 " chunk payload) to padded Y/U/V planes, then converts them to RGBA with libwebp's
/// "fancy" chroma upsampling and its integer YUV→RGB conversion, so the output is bit-exact with libwebp.
/// </summary>
internal sealed partial class Vp8Decoder
{
    // Work buffer for one macroblock, 32 bytes per row: the 16x16 luma block at YOff with one row of top samples
    // above it and its left neighbours in the column before it; the two 8x8 chroma blocks sit side by side below,
    // with the same kind of border.
    private const int Bps = 32; // stride of the work buffer
    private const int YOff = Bps * 1 + 8, UOff = YOff + Bps * 16 + Bps, VOff = UOff + 16;
    private const int YuvSize = Bps * 17 + Bps * 9;

    // Intra modes (libwebp numbering).
    // DC = average of the neighbours, TM = TrueMotion (left + top - top-left), VE = vertical (copy the row above),
    // HE = horizontal (copy the left column); 4x4 luma blocks add six diagonal modes (RD, VR, LD, VL, HD, HU).
    private const int BDcPred = 0, BTmPred = 1, BVePred = 2, BHePred = 3;
    private const int DcPred = BDcPred, VPred = BVePred, HPred = BHePred, TmPred = BTmPred;
    private const int BDcPredNoTop = 4, BDcPredNoLeft = 5, BDcPredNoTopLeft = 6;

    private readonly byte[] _data;
    public int Width { get; private set; }
    public int Height { get; private set; }
    private int _mbW, _mbH;

    // Segment header.
    private bool _useSegment, _updateMap, _absoluteDelta = true;
    private readonly int[] _segQuantizer = new int[4], _segFilterStrength = new int[4];
    private readonly byte[] _segProba = { 255, 255, 255 };

    // Filter header.
    private bool _simpleFilter, _useLfDelta;
    private int _filterLevel, _sharpness, _filterType;
    private readonly int[] _refLfDelta = new int[4], _modeLfDelta = new int[4];

    // Bitstream partitions.
    private Vp8BoolReader _br;
    private Vp8BoolReader[] _parts = Array.Empty<Vp8BoolReader>();
    private int _numPartsMinusOne;

    // Dequantization per segment.
    private readonly int[] _y1Dc = new int[4], _y1Ac = new int[4], _y2Dc = new int[4], _y2Ac = new int[4], _uvDc = new int[4], _uvAc = new int[4];

    // Coefficient probabilities [type][band][ctx][11].
    private readonly byte[] _proba = new byte[4 * 8 * 3 * 11];
    private bool _useSkipProba;
    private int _skipP;

    // Per-row parsing state.
    private byte[] _intraT = Array.Empty<byte>();
    private readonly byte[] _intraL = new byte[4];
    private byte[] _nzTop = Array.Empty<byte>(), _nzDcTop = Array.Empty<byte>();
    private int _nzLeft, _nzDcLeft;
    private short[] _coeffs = Array.Empty<short>(); // 384 per macroblock of the row
    private byte[] _imodes = Array.Empty<byte>();   // 16 per macroblock of the row
    private byte[] _uvMode = Array.Empty<byte>(), _isI4x4 = Array.Empty<byte>(), _segment = Array.Empty<byte>(), _skip = Array.Empty<byte>();
    private uint[] _nonZeroY = Array.Empty<uint>(), _nonZeroUv = Array.Empty<uint>();
    private readonly short[] _dcScratch = new short[16];

    // Reconstruction.
    private readonly byte[] _yuvB = new byte[YuvSize];
    private byte[] _topY = Array.Empty<byte>(), _topU = Array.Empty<byte>(), _topV = Array.Empty<byte>();

    // Filter strengths per [segment][i4x4] and per macroblock of the frame.
    private readonly byte[] _fsLimit = new byte[8], _fsILevel = new byte[8], _fsHev = new byte[8];
    private byte[] _fLimit = Array.Empty<byte>(), _fILevel = Array.Empty<byte>(), _fInner = Array.Empty<byte>(), _fHev = Array.Empty<byte>();

    /// <summary>Decoded planes, padded to whole macroblocks.</summary>
    public byte[] Y = Array.Empty<byte>(), U = Array.Empty<byte>(), V = Array.Empty<byte>();
    public int YStride, UvStride;

    private Vp8Decoder(byte[] data) { _data = data; }

    private static InvalidDataException Bad(string msg) => new("Invalid WebP (VP8): " + msg);

    /// <summary>Reads the frame size from a VP8 chunk payload without decoding it (libwebp's VP8GetInfo checks).</summary>
    public static (int Width, int Height) GetInfo(byte[] data, int offset, int size)
    {
        if (size < 10) throw Bad("truncated frame header");
        // Frame tag (RFC 6386 section 9.1), 3 bytes little-endian: bit 0 frame type (0 = key frame), bits 3-1
        // version, bit 4 show_frame, bits 23-5 size of the first partition. A key frame follows with the start code
        // 9D 01 2A and two 16-bit fields, each a 14-bit dimension plus a 2-bit upscaling hint.
        uint bits = (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16));
        if (data[offset + 3] != 0x9d || data[offset + 4] != 0x01 || data[offset + 5] != 0x2a) throw Bad("bad start code");
        if ((bits & 1) != 0) throw Bad("not a key frame");
        if (((bits >> 1) & 7) > 3) throw Bad("unknown profile");
        if (((bits >> 4) & 1) == 0) throw Bad("frame not displayable");
        if ((bits >> 5) >= (uint)size) throw Bad("inconsistent partition size");
        int w = ((data[offset + 7] << 8) | data[offset + 6]) & 0x3fff;
        int h = ((data[offset + 9] << 8) | data[offset + 8]) & 0x3fff;
        if (w == 0 || h == 0) throw Bad("zero size");
        return (w, h);
    }

    /// <summary>Decodes the key frame in <paramref name="data"/>[offset..offset+size) to Y/U/V planes.</summary>
    public static Vp8Decoder Decode(byte[] data, int offset, int size)
    {
        var dec = new Vp8Decoder(data);
        dec.ParseHeaders(offset, size);
        dec.DecodeFrame();
        return dec;
    }

    // ------------------------------------------------------------------ headers

    private void ParseHeaders(int offset, int size)
    {
        if (size < 4) throw Bad("truncated header");
        uint bits = (uint)(_data[offset] | (_data[offset + 1] << 8) | (_data[offset + 2] << 16));
        bool keyFrame = (bits & 1) == 0;
        int profile = (int)((bits >> 1) & 7);
        bool show = ((bits >> 4) & 1) != 0;
        uint partitionLength = bits >> 5;
        if (profile > 3) throw Bad("incorrect keyframe parameters");
        if (!show) throw Bad("frame not displayable");
        if (!keyFrame) throw Bad("not a key frame");
        int pos = offset + 3, left = size - 3;
        if (left < 7) throw Bad("cannot parse picture header");
        if (_data[pos] != 0x9d || _data[pos + 1] != 0x01 || _data[pos + 2] != 0x2a) throw Bad("bad code word");
        Width = ((_data[pos + 4] << 8) | _data[pos + 3]) & 0x3fff;
        Height = ((_data[pos + 6] << 8) | _data[pos + 5]) & 0x3fff;
        if (Width == 0 || Height == 0) throw Bad("zero size");
        pos += 7; left -= 7;
        _mbW = (Width + 15) >> 4;
        _mbH = (Height + 15) >> 4;

        if (partitionLength > (uint)left) throw Bad("bad partition length");
        if (!_br.Init(_data, pos, (int)partitionLength)) throw Bad("cannot initialize bit reader");
        pos += (int)partitionLength; left -= (int)partitionLength;

        // The first partition holds the frame header (this order is fixed by RFC 6386 section 19.2) and then every
        // macroblock's prediction modes; the DCT coefficients follow in 1, 2, 4 or 8 separate token partitions.
        _br.Get(); // colour space
        _br.Get(); // clamping type
        ParseSegmentHeader();
        ParseFilterHeader();
        ParsePartitions(pos, left);
        ParseQuant();
        _br.Get(); // update_proba: ignored, a key frame resets them anyway
        ParseProba();
    }

    private void ParseSegmentHeader()
    {
        ref var br = ref _br;
        // Segmentation: up to 4 segments, each with its own quantiser and filter strength (absolute or as deltas).
        // The per-macroblock segment id is coded with a 2-level tree using the three probabilities read here.
        _useSegment = br.Get();
        if (_useSegment)
        {
            _updateMap = br.Get();
            if (br.Get()) // update data
            {
                _absoluteDelta = br.Get();
                for (int s = 0; s < 4; s++) _segQuantizer[s] = br.Get() ? br.GetSignedValue(7) : 0;
                for (int s = 0; s < 4; s++) _segFilterStrength[s] = br.Get() ? br.GetSignedValue(6) : 0;
            }
            if (_updateMap)
                for (int s = 0; s < 3; s++) _segProba[s] = br.Get() ? (byte)br.GetValue(8) : (byte)255;
        }
        else _updateMap = false;
        if (br.Eof) throw Bad("cannot parse segment header");
    }

    private void ParseFilterHeader()
    {
        ref var br = ref _br;
        // Loop filter header: filter type (simple or normal), level 0-63, sharpness 0-7, then optional level
        // adjustments by reference frame and prediction mode.
        _simpleFilter = br.Get();
        _filterLevel = br.GetValue(6);
        _sharpness = br.GetValue(3);
        _useLfDelta = br.Get();
        if (_useLfDelta && br.Get()) // update lf-delta?
        {
            for (int i = 0; i < 4; i++) if (br.Get()) _refLfDelta[i] = br.GetSignedValue(6);
            for (int i = 0; i < 4; i++) if (br.Get()) _modeLfDelta[i] = br.GetSignedValue(6);
        }
        _filterType = _filterLevel == 0 ? 0 : _simpleFilter ? 1 : 2;
        if (br.Eof) throw Bad("cannot parse filter header");
    }

    private void ParsePartitions(int start, int size)
    {
        // The sizes of all token partitions but the last are 3-byte little-endian values right after the first
        // partition; the last one takes whatever is left.
        _numPartsMinusOne = (1 << _br.GetValue(2)) - 1;
        int lastPart = _numPartsMinusOne;
        if (size < 3 * lastPart) throw Bad("cannot parse partitions");
        _parts = new Vp8BoolReader[lastPart + 1];
        int sz = start, partStart = start + lastPart * 3, sizeLeft = size - lastPart * 3, bufEnd = start + size;
        for (int p = 0; p < lastPart; p++)
        {
            int psize = _data[sz] | (_data[sz + 1] << 8) | (_data[sz + 2] << 16);
            if (psize > sizeLeft) psize = sizeLeft;
            if (!_parts[p].Init(_data, partStart, psize)) throw Bad("cannot parse partitions");
            partStart += psize; sizeLeft -= psize; sz += 3;
        }
        if (!_parts[lastPart].Init(_data, partStart, sizeLeft)) throw Bad("cannot parse partitions");
        if (partStart >= bufEnd) throw Bad("truncated partitions");
    }

    private static int Clip(int v, int max) => v < 0 ? 0 : v > max ? max : v;

    private void ParseQuant()
    {
        ref var br = ref _br;
        // Quantiser indices: a 7-bit base plus optional 4-bit signed deltas for the Y1 DC, Y2 DC, Y2 AC, chroma DC
        // and chroma AC factors. Y1 is the ordinary luma blocks, Y2 the block of luma DC values (see ParseResiduals).
        int baseQ0 = br.GetValue(7);
        int dqy1Dc = br.Get() ? br.GetSignedValue(4) : 0;
        int dqy2Dc = br.Get() ? br.GetSignedValue(4) : 0;
        int dqy2Ac = br.Get() ? br.GetSignedValue(4) : 0;
        int dquvDc = br.Get() ? br.GetSignedValue(4) : 0;
        int dquvAc = br.Get() ? br.GetSignedValue(4) : 0;
        for (int i = 0; i < 4; i++)
        {
            int q;
            if (_useSegment) { q = _segQuantizer[i]; if (!_absoluteDelta) q += baseQ0; }
            else q = baseQ0;
            _y1Dc[i] = DcTable[Clip(q + dqy1Dc, 127)];
            _y1Ac[i] = AcTable[Clip(q, 127)];
            _y2Dc[i] = DcTable[Clip(q + dqy2Dc, 127)] * 2;
            // For all x in [0..284], x*155/100 is bitwise equal to (x*101581) >> 16.
            _y2Ac[i] = Math.Max(8, (AcTable[Clip(q + dqy2Ac, 127)] * 101581) >> 16);
            _uvDc[i] = DcTable[Clip(q + dquvDc, 117)];
            _uvAc[i] = AcTable[Clip(q + dquvAc, 127)];
        }
    }

    private void ParseProba()
    {
        ref var br = ref _br;
        for (int i = 0; i < _proba.Length; i++)
            _proba[i] = br.GetBit(CoeffsUpdateProba[i]) != 0 ? (byte)br.GetValue(8) : CoeffsProba0[i];
        _useSkipProba = br.Get();
        if (_useSkipProba) _skipP = br.GetValue(8);
    }

    // ------------------------------------------------------------------ frame

    private void DecodeFrame()
    {
        int mbW = _mbW, mbH = _mbH;
        _intraT = new byte[4 * mbW]; // B_DC_PRED = 0
        _nzTop = new byte[mbW]; _nzDcTop = new byte[mbW];
        _coeffs = new short[384 * mbW];
        _imodes = new byte[16 * mbW];
        _uvMode = new byte[mbW]; _isI4x4 = new byte[mbW]; _segment = new byte[mbW]; _skip = new byte[mbW];
        _nonZeroY = new uint[mbW]; _nonZeroUv = new uint[mbW];
        _topY = new byte[16 * mbW]; _topU = new byte[8 * mbW]; _topV = new byte[8 * mbW];
        YStride = 16 * mbW; UvStride = 8 * mbW;
        Y = new byte[YStride * 16 * mbH];
        U = new byte[UvStride * 8 * mbH];
        V = new byte[UvStride * 8 * mbH];
        if (_filterType > 0)
        {
            PrecomputeFilterStrengths();
            _fLimit = new byte[mbW * mbH]; _fILevel = new byte[mbW * mbH]; _fInner = new byte[mbW * mbH]; _fHev = new byte[mbW * mbH];
        }

        // Macroblock rows: prediction modes come from the first partition, coefficients from token partition (row mod
        // partition count); each row is reconstructed straight away. Intra prediction works on the unfiltered
        // reconstruction (the top samples are stashed before filtering), so the loop filter runs afterwards over the
        // whole frame.
        for (int mbY = 0; mbY < mbH; mbY++)
        {
            ref var tokenBr = ref _parts[mbY & _numPartsMinusOne];
            for (int mbX = 0; mbX < mbW; mbX++) ParseIntraMode(mbX);
            if (_br.Eof) throw Bad("premature end of partition 0");
            for (int mbX = 0; mbX < mbW; mbX++)
            {
                DecodeMb(mbX, mbY, ref tokenBr);
                if (tokenBr.Eof) throw Bad("premature end of file");
            }
            // Prepare for the next scanline.
            _nzLeft = 0; _nzDcLeft = 0;
            Array.Clear(_intraL);
            ReconstructRow(mbY);
        }
        if (_filterType > 0)
            for (int mbY = 0; mbY < mbH; mbY++)
                for (int mbX = 0; mbX < mbW; mbX++) DoFilter(mbX, mbY);
    }

    private void ParseIntraMode(int mbX)
    {
        ref var br = ref _br;
        byte[] top = _intraT, left = _intraL;
        int t = 4 * mbX;
        _segment[mbX] = _updateMap
            ? (byte)(br.GetBit(_segProba[0]) == 0 ? br.GetBit(_segProba[1]) : br.GetBit(_segProba[2]) + 2)
            : (byte)0;
        if (_useSkipProba) _skip[mbX] = (byte)br.GetBit(_skipP);
        // Key-frame mode trees with fixed probabilities (RFC 6386 section 11): either one 16x16 luma mode, or
        // sixteen 4x4 modes each coded with probabilities chosen by its top and left neighbours' modes; then the
        // chroma mode.
        bool isI4x4 = br.GetBit(145) == 0;
        _isI4x4[mbX] = isI4x4 ? (byte)1 : (byte)0;
        int modes = 16 * mbX;
        if (!isI4x4)
        {
            int ymode = br.GetBit(156) != 0
                ? (br.GetBit(128) != 0 ? TmPred : HPred)
                : (br.GetBit(163) != 0 ? VPred : DcPred);
            _imodes[modes] = (byte)ymode;
            top[t] = top[t + 1] = top[t + 2] = top[t + 3] = (byte)ymode;
            left[0] = left[1] = left[2] = left[3] = (byte)ymode;
        }
        else
        {
            for (int y = 0; y < 4; y++)
            {
                int ymode = left[y];
                for (int x = 0; x < 4; x++)
                {
                    int p = (top[t + x] * 10 + ymode) * 9;
                    var prob = BModesProba;
                    ymode = br.GetBit(prob[p]) == 0 ? BDcPred
                        : br.GetBit(prob[p + 1]) == 0 ? BTmPred
                        : br.GetBit(prob[p + 2]) == 0 ? BVePred
                        : br.GetBit(prob[p + 3]) == 0
                            ? (br.GetBit(prob[p + 4]) == 0 ? BHePred : (br.GetBit(prob[p + 5]) == 0 ? 4 /* RD */ : 5 /* VR */))
                            : (br.GetBit(prob[p + 6]) == 0 ? 6 /* LD */
                                : (br.GetBit(prob[p + 7]) == 0 ? 7 /* VL */ : (br.GetBit(prob[p + 8]) == 0 ? 8 /* HD */ : 9 /* HU */)));
                    top[t + x] = (byte)ymode;
                }
                _imodes[modes + 4 * y] = top[t]; _imodes[modes + 4 * y + 1] = top[t + 1];
                _imodes[modes + 4 * y + 2] = top[t + 2]; _imodes[modes + 4 * y + 3] = top[t + 3];
                left[y] = (byte)ymode;
            }
        }
        _uvMode[mbX] = br.GetBit(142) == 0 ? (byte)DcPred
            : br.GetBit(114) == 0 ? (byte)VPred
            : br.GetBit(183) != 0 ? (byte)TmPred : (byte)HPred;
    }

    // ------------------------------------------------------------------ residuals

    // Zigzag: coefficient scan order of a 4x4 block. Bands: probability band of each scan position. Cat3-6: fixed
    // probabilities of the extra bits of the large-value token categories (RFC 6386 section 13.2).
    private static readonly byte[] Zigzag = { 0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15 };
    private static readonly byte[] Bands = { 0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 0 }; // + sentinel
    private static readonly byte[] Cat3 = { 173, 148, 140 };
    private static readonly byte[] Cat4 = { 176, 155, 140, 135 };
    private static readonly byte[] Cat5 = { 180, 157, 141, 134, 130 };
    private static readonly byte[] Cat6 = { 254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129 };
    private static readonly byte[][] Cat3456 = { Cat3, Cat4, Cat5, Cat6 };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ProbaIndex(int type, int band, int ctx) => ((type * 8 + band) * 3 + ctx) * 11;

    // Token tree for magnitudes of 2 and up: 2, 3-4, 5-6 (category 1), 7-10 (category 2), then categories 3-6
    // with 3, 4, 5 and 11 extra bits starting at 11, 19, 35 and 67.
    private int GetLargeValue(ref Vp8BoolReader br, int p)
    {
        byte[] pr = _proba;
        int v;
        if (br.GetBit(pr[p + 3]) == 0)
        {
            if (br.GetBit(pr[p + 4]) == 0) v = 2;
            else v = 3 + br.GetBit(pr[p + 5]);
        }
        else if (br.GetBit(pr[p + 6]) == 0)
        {
            if (br.GetBit(pr[p + 7]) == 0) v = 5 + br.GetBit(159);
            else { v = 7 + 2 * br.GetBit(165); v += br.GetBit(145); }
        }
        else
        {
            int bit1 = br.GetBit(pr[p + 8]);
            int bit0 = br.GetBit(pr[p + 9 + bit1]);
            int cat = 2 * bit1 + bit0;
            v = 0;
            foreach (var t in Cat3456[cat]) v += v + br.GetBit(t);
            v += 3 + (8 << cat);
        }
        return v;
    }

    /// <summary>Reads the tokens of one 4×4 block starting at coefficient <paramref name="n"/>; returns the index after the last non-zero one.</summary>
    private int GetCoeffs(ref Vp8BoolReader br, int type, int ctx, int dq0, int dq1, int n, short[] dst, int d)
    {
        byte[] pr = _proba;
        int p = ProbaIndex(type, Bands[n], ctx);
        // Token tree per coefficient: "end of block?" (not asked straight after a zero), "zero?", "one?", then the
        // large values. The context for the next coefficient is 0 after a zero, 1 after +/-1 and 2 after anything
        // larger.
        for (; n < 16; ++n)
        {
            if (br.GetBit(pr[p]) == 0) return n; // previous coeff was the last non-zero one
            while (br.GetBit(pr[p + 1]) == 0) // run of zero coeffs
            {
                p = ProbaIndex(type, Bands[++n], 0);
                if (n == 16) return 16;
            }
            int v;
            if (br.GetBit(pr[p + 2]) == 0) { v = 1; p = ProbaIndex(type, Bands[n + 1], 1); }
            else { v = GetLargeValue(ref br, p); p = ProbaIndex(type, Bands[n + 1], 2); }
            dst[d + Zigzag[n]] = (short)(br.GetSigned(v) * (n > 0 ? dq1 : dq0));
        }
        return 16;
    }

    // Two bits per 4x4 block saying how much inverse transform it needs: 0 none, 1 DC only, 2 only the first three
    // coefficients in scan order (TransformAc3), 3 the full transform.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint NzCodeBits(uint nzCoeffs, int nz, bool dcNz) =>
        (nzCoeffs << 2) | (nz > 3 ? 3u : nz > 1 ? 2u : dcNz ? 1u : 0u);

    /// <summary>Returns true when the macroblock has no non-zero coefficient at all.</summary>
    private bool ParseResiduals(int mbX, ref Vp8BoolReader br)
    {
        short[] c = _coeffs;
        int dst = 384 * mbX;
        Array.Clear(c, dst, 384);
        int seg = _segment[mbX];
        int first, acType;
        // With 16x16 prediction the sixteen luma DC values are coded together as a separate "Y2" block, which goes
        // through an inverse Walsh-Hadamard transform; each result becomes the DC of one 4x4 block, and the luma
        // blocks themselves then start at coefficient 1.
        if (_isI4x4[mbX] == 0)
        {
            var dc = _dcScratch;
            Array.Clear(dc);
            int ctx = _nzDcTop[mbX] + _nzDcLeft;
            int nz = GetCoeffs(ref br, 1, ctx, _y2Dc[seg], _y2Ac[seg], 0, dc, 0);
            _nzDcTop[mbX] = (byte)(nz > 0 ? 1 : 0);
            _nzDcLeft = nz > 0 ? 1 : 0;
            if (nz > 1) TransformWht(dc, c, dst);
            else
            {
                int dc0 = (dc[0] + 3) >> 3;
                for (int i = 0; i < 16 * 16; i += 16) c[dst + i] = (short)dc0;
            }
            first = 1; acType = 0;
        }
        else { first = 0; acType = 3; }

        // tnz/lnz hold one "had non-zero coefficients" bit per 4x4 block along the top and left edges; the sum of the
        // top and left bits is the token context of each block.
        int tnz = _nzTop[mbX] & 0x0f, lnz = _nzLeft & 0x0f;
        uint nonZeroY = 0, nonZeroUv = 0;
        int y1Dc = _y1Dc[seg], y1Ac = _y1Ac[seg];
        for (int y = 0; y < 4; y++)
        {
            int l = lnz & 1;
            uint nzCoeffs = 0;
            for (int x = 0; x < 4; x++)
            {
                int ctx = l + (tnz & 1);
                int nz = GetCoeffs(ref br, acType, ctx, y1Dc, y1Ac, first, c, dst);
                l = nz > first ? 1 : 0;
                tnz = (tnz >> 1) | (l << 7);
                nzCoeffs = NzCodeBits(nzCoeffs, nz, c[dst] != 0);
                dst += 16;
            }
            tnz >>= 4;
            lnz = ((lnz >> 1) | (l << 7)) & 0xff;
            nonZeroY = (nonZeroY << 8) | nzCoeffs;
        }
        int outTNz = tnz, outLNz = lnz >> 4;
        int uvDc = _uvDc[seg], uvAc = _uvAc[seg];
        for (int ch = 0; ch < 4; ch += 2)
        {
            uint nzCoeffs = 0;
            tnz = _nzTop[mbX] >> (4 + ch);
            lnz = _nzLeft >> (4 + ch);
            for (int y = 0; y < 2; y++)
            {
                int l = lnz & 1;
                for (int x = 0; x < 2; x++)
                {
                    int ctx = l + (tnz & 1);
                    int nz = GetCoeffs(ref br, 2, ctx, uvDc, uvAc, 0, c, dst);
                    l = nz > 0 ? 1 : 0;
                    tnz = (tnz >> 1) | (l << 3);
                    nzCoeffs = NzCodeBits(nzCoeffs, nz, c[dst] != 0);
                    dst += 16;
                }
                tnz >>= 2;
                lnz = ((lnz >> 1) | (l << 5)) & 0xff;
            }
            nonZeroUv |= nzCoeffs << (4 * ch);
            outTNz |= (tnz << 4) << ch;
            outLNz |= (lnz & 0xf0) << ch;
        }
        _nzTop[mbX] = (byte)outTNz;
        _nzLeft = outLNz & 0xff;
        _nonZeroY[mbX] = nonZeroY;
        _nonZeroUv[mbX] = nonZeroUv;
        return (nonZeroY | nonZeroUv) == 0;
    }

    private void DecodeMb(int mbX, int mbY, ref Vp8BoolReader tokenBr)
    {
        bool skip = _useSkipProba && _skip[mbX] != 0;
        if (!skip) skip = ParseResiduals(mbX, ref tokenBr);
        else
        {
            _nzLeft = 0; _nzTop[mbX] = 0;
            if (_isI4x4[mbX] == 0) { _nzDcLeft = 0; _nzDcTop[mbX] = 0; }
            _nonZeroY[mbX] = 0; _nonZeroUv[mbX] = 0;
        }
        if (_filterType > 0)
        {
            int k = _segment[mbX] * 2 + _isI4x4[mbX], i = mbY * _mbW + mbX;
            _fLimit[i] = _fsLimit[k]; _fILevel[i] = _fsILevel[k]; _fHev[i] = _fsHev[k];
            _fInner[i] = (byte)(_isI4x4[mbX] | (skip ? 0 : 1));
        }
    }

    // ------------------------------------------------------------------ transforms

    // VP8's integer inverse DCT (RFC 6386 section 14): two passes of a 4-point butterfly; the result is added to
    // the prediction with rounding (v >> 3) and clamped to 0..255.
    private const int C1 = 20091, C2 = 35468; // (cos(pi/8)*sqrt(2) - 1) and sin(pi/8)*sqrt(2), 16-bit fixed point

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Mul1(int a) => ((a * C1) >> 16) + a;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Mul2(int a) => (a * C2) >> 16;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clip8b(int v) => (v & ~0xff) == 0 ? (byte)v : v < 0 ? (byte)0 : (byte)255;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(byte[] dst, int i, int v) => dst[i] = Clip8b(dst[i] + (v >> 3));

    private static void TransformOne(short[] src, int s, byte[] dst, int d)
    {
        Span<int> tmp = stackalloc int[16];
        for (int i = 0; i < 4; i++) // vertical pass
        {
            int a = src[s + i] + src[s + i + 8];
            int b = src[s + i] - src[s + i + 8];
            int c = Mul2(src[s + i + 4]) - Mul1(src[s + i + 12]);
            int e = Mul1(src[s + i + 4]) + Mul2(src[s + i + 12]);
            tmp[i * 4 + 0] = a + e;
            tmp[i * 4 + 1] = b + c;
            tmp[i * 4 + 2] = b - c;
            tmp[i * 4 + 3] = a - e;
        }
        for (int i = 0; i < 4; i++) // horizontal pass
        {
            int dc = tmp[i] + 4;
            int a = dc + tmp[i + 8];
            int b = dc - tmp[i + 8];
            int c = Mul2(tmp[i + 4]) - Mul1(tmp[i + 12]);
            int e = Mul1(tmp[i + 4]) + Mul2(tmp[i + 12]);
            int o = d + i * Bps;
            Store(dst, o, a + e);
            Store(dst, o + 1, b + c);
            Store(dst, o + 2, b - c);
            Store(dst, o + 3, a - e);
        }
    }

    private static void TransformAc3(short[] src, int s, byte[] dst, int d)
    {
        int a = src[s] + 4;
        int c4 = Mul2(src[s + 4]), d4 = Mul1(src[s + 4]);
        int c1 = Mul2(src[s + 1]), d1 = Mul1(src[s + 1]);
        Store2(dst, d, a + d4, d1, c1);
        Store2(dst, d + Bps, a + c4, d1, c1);
        Store2(dst, d + 2 * Bps, a - c4, d1, c1);
        Store2(dst, d + 3 * Bps, a - d4, d1, c1);
    }

    private static void Store2(byte[] dst, int o, int dc, int d, int c)
    {
        Store(dst, o, dc + d);
        Store(dst, o + 1, dc + c);
        Store(dst, o + 2, dc - c);
        Store(dst, o + 3, dc - d);
    }

    private static void TransformDc(short[] src, int s, byte[] dst, int d)
    {
        int dc = src[s] + 4;
        for (int j = 0; j < 4; j++)
            for (int i = 0; i < 4; i++) Store(dst, d + i + j * Bps, dc);
    }

    private static void TransformUv(short[] src, int s, byte[] dst, int d)
    {
        TransformOne(src, s, dst, d);
        TransformOne(src, s + 16, dst, d + 4);
        TransformOne(src, s + 32, dst, d + 4 * Bps);
        TransformOne(src, s + 48, dst, d + 4 * Bps + 4);
    }

    private static void TransformDcUv(short[] src, int s, byte[] dst, int d)
    {
        if (src[s] != 0) TransformDc(src, s, dst, d);
        if (src[s + 16] != 0) TransformDc(src, s + 16, dst, d + 4);
        if (src[s + 32] != 0) TransformDc(src, s + 32, dst, d + 4 * Bps);
        if (src[s + 48] != 0) TransformDc(src, s + 48, dst, d + 4 * Bps + 4);
    }

    // Inverse Walsh-Hadamard transform of the Y2 block; output k goes to the DC slot of luma block k (16 values
    // apart).
    private static void TransformWht(short[] src, short[] dst, int d)
    {
        Span<int> tmp = stackalloc int[16];
        for (int i = 0; i < 4; i++)
        {
            int a0 = src[i] + src[12 + i];
            int a1 = src[4 + i] + src[8 + i];
            int a2 = src[4 + i] - src[8 + i];
            int a3 = src[i] - src[12 + i];
            tmp[i] = a0 + a1;
            tmp[8 + i] = a0 - a1;
            tmp[4 + i] = a3 + a2;
            tmp[12 + i] = a3 - a2;
        }
        for (int i = 0; i < 4; i++)
        {
            int dc = tmp[i * 4] + 3; // w/ rounder
            int a0 = dc + tmp[3 + i * 4];
            int a1 = tmp[1 + i * 4] + tmp[2 + i * 4];
            int a2 = tmp[1 + i * 4] - tmp[2 + i * 4];
            int a3 = dc - tmp[3 + i * 4];
            dst[d] = (short)((a0 + a1) >> 3);
            dst[d + 16] = (short)((a3 + a2) >> 3);
            dst[d + 32] = (short)((a0 - a1) >> 3);
            dst[d + 48] = (short)((a3 - a2) >> 3);
            d += 64;
        }
    }

    // The block's two NzCodeBits sit in the top bits of the shifted per-macroblock word.
    private static void DoTransform(uint bits, short[] src, int s, byte[] dst, int d)
    {
        switch (bits >> 30)
        {
            case 3: TransformOne(src, s, dst, d); break;
            case 2: TransformAc3(src, s, dst, d); break;
            case 1: TransformDc(src, s, dst, d); break;
        }
    }

    private static void DoUvTransform(uint bits, short[] src, int s, byte[] dst, int d)
    {
        if ((bits & 0xff) == 0) return;          // no non-zero coeff at all
        if ((bits & 0xaa) != 0) TransformUv(src, s, dst, d); // some AC coefficient
        else TransformDcUv(src, s, dst, d);
    }

    // ------------------------------------------------------------------ intra prediction

    private static int Avg3(int a, int b, int c) => (a + 2 * b + c + 2) >> 2;
    private static int Avg2(int a, int b) => (a + b + 1) >> 1;

    // Intra prediction (RFC 6386 section 12): TrueMotion predicts top + (left - top-left), clamped.
    private static void TrueMotion(byte[] b, int d, int size)
    {
        int top = d - Bps, tl = b[top - 1];
        for (int y = 0; y < size; y++)
        {
            int leftMinusTl = b[d - 1] - tl;
            for (int x = 0; x < size; x++)
            {
                int v = b[top + x] + leftMinusTl;
                b[d + x] = v < 0 ? (byte)0 : v > 255 ? (byte)255 : (byte)v;
            }
            d += Bps;
        }
    }

    private static void Fill(byte[] b, int d, int size, int v)
    {
        for (int j = 0; j < size; j++) b.AsSpan(d + j * Bps, size).Fill((byte)v);
    }

    private static void PredLuma16(int mode, byte[] b, int d)
    {
        switch (mode)
        {
            case 0: // DC
                {
                    int dc = 16;
                    for (int j = 0; j < 16; j++) dc += b[d - 1 + j * Bps] + b[d + j - Bps];
                    Fill(b, d, 16, dc >> 5);
                    break;
                }
            case 1: TrueMotion(b, d, 16); break;
            case 2: for (int j = 0; j < 16; j++) Buffer.BlockCopy(b, d - Bps, b, d + j * Bps, 16); break;
            case 3: for (int j = 0; j < 16; j++) b.AsSpan(d + j * Bps, 16).Fill(b[d + j * Bps - 1]); break;
            case 4: // DC, no top
                {
                    int dc = 8;
                    for (int j = 0; j < 16; j++) dc += b[d - 1 + j * Bps];
                    Fill(b, d, 16, dc >> 4);
                    break;
                }
            case 5: // DC, no left
                {
                    int dc = 8;
                    for (int i = 0; i < 16; i++) dc += b[d + i - Bps];
                    Fill(b, d, 16, dc >> 4);
                    break;
                }
            default: Fill(b, d, 16, 0x80); break;
        }
    }

    private static void PredChroma8(int mode, byte[] b, int d)
    {
        switch (mode)
        {
            case 0:
                {
                    int dc = 8;
                    for (int i = 0; i < 8; i++) dc += b[d + i - Bps] + b[d - 1 + i * Bps];
                    Fill(b, d, 8, dc >> 4);
                    break;
                }
            case 1: TrueMotion(b, d, 8); break;
            case 2: for (int j = 0; j < 8; j++) Buffer.BlockCopy(b, d - Bps, b, d + j * Bps, 8); break;
            case 3: for (int j = 0; j < 8; j++) b.AsSpan(d + j * Bps, 8).Fill(b[d + j * Bps - 1]); break;
            case 4: // no top
                {
                    int dc = 4;
                    for (int i = 0; i < 8; i++) dc += b[d - 1 + i * Bps];
                    Fill(b, d, 8, dc >> 3);
                    break;
                }
            case 5: // no left
                {
                    int dc = 4;
                    for (int i = 0; i < 8; i++) dc += b[d + i - Bps];
                    Fill(b, d, 8, dc >> 3);
                    break;
                }
            default: Fill(b, d, 8, 0x80); break;
        }
    }

    private static void PredLuma4(int mode, byte[] b, int d)
    {
        int top = d - Bps;
        switch (mode)
        {
            case 0: // DC
                {
                    int dc = 4;
                    for (int i = 0; i < 4; i++) dc += b[top + i] + b[d - 1 + i * Bps];
                    Fill(b, d, 4, dc >> 3);
                    break;
                }
            case 1: TrueMotion(b, d, 4); break;
            case 2: // VE (smoothed)
                {
                    byte v0 = (byte)Avg3(b[top - 1], b[top], b[top + 1]);
                    byte v1 = (byte)Avg3(b[top], b[top + 1], b[top + 2]);
                    byte v2 = (byte)Avg3(b[top + 1], b[top + 2], b[top + 3]);
                    byte v3 = (byte)Avg3(b[top + 2], b[top + 3], b[top + 4]);
                    for (int j = 0; j < 4; j++)
                    {
                        int o = d + j * Bps;
                        b[o] = v0; b[o + 1] = v1; b[o + 2] = v2; b[o + 3] = v3;
                    }
                    break;
                }
            case 3: // HE (smoothed)
                {
                    int A = b[d - 1 - Bps], B = b[d - 1], C = b[d - 1 + Bps], D = b[d - 1 + 2 * Bps], E = b[d - 1 + 3 * Bps];
                    b.AsSpan(d, 4).Fill((byte)Avg3(A, B, C));
                    b.AsSpan(d + Bps, 4).Fill((byte)Avg3(B, C, D));
                    b.AsSpan(d + 2 * Bps, 4).Fill((byte)Avg3(C, D, E));
                    b.AsSpan(d + 3 * Bps, 4).Fill((byte)Avg3(D, E, E));
                    break;
                }
            case 4: // RD
                {
                    int I = b[d - 1], J = b[d - 1 + Bps], K = b[d - 1 + 2 * Bps], L = b[d - 1 + 3 * Bps];
                    int X = b[top - 1], A = b[top], B = b[top + 1], C = b[top + 2], D = b[top + 3];
                    Set(b, d, 0, 3, Avg3(J, K, L));
                    int v = Avg3(I, J, K); Set(b, d, 1, 3, v); Set(b, d, 0, 2, v);
                    v = Avg3(X, I, J); Set(b, d, 2, 3, v); Set(b, d, 1, 2, v); Set(b, d, 0, 1, v);
                    v = Avg3(A, X, I); Set(b, d, 3, 3, v); Set(b, d, 2, 2, v); Set(b, d, 1, 1, v); Set(b, d, 0, 0, v);
                    v = Avg3(B, A, X); Set(b, d, 3, 2, v); Set(b, d, 2, 1, v); Set(b, d, 1, 0, v);
                    v = Avg3(C, B, A); Set(b, d, 3, 1, v); Set(b, d, 2, 0, v);
                    Set(b, d, 3, 0, Avg3(D, C, B));
                    break;
                }
            case 5: // VR
                {
                    int I = b[d - 1], J = b[d - 1 + Bps], K = b[d - 1 + 2 * Bps];
                    int X = b[top - 1], A = b[top], B = b[top + 1], C = b[top + 2], D = b[top + 3];
                    int v = Avg2(X, A); Set(b, d, 0, 0, v); Set(b, d, 1, 2, v);
                    v = Avg2(A, B); Set(b, d, 1, 0, v); Set(b, d, 2, 2, v);
                    v = Avg2(B, C); Set(b, d, 2, 0, v); Set(b, d, 3, 2, v);
                    Set(b, d, 3, 0, Avg2(C, D));
                    Set(b, d, 0, 3, Avg3(K, J, I));
                    Set(b, d, 0, 2, Avg3(J, I, X));
                    v = Avg3(I, X, A); Set(b, d, 0, 1, v); Set(b, d, 1, 3, v);
                    v = Avg3(X, A, B); Set(b, d, 1, 1, v); Set(b, d, 2, 3, v);
                    v = Avg3(A, B, C); Set(b, d, 2, 1, v); Set(b, d, 3, 3, v);
                    Set(b, d, 3, 1, Avg3(B, C, D));
                    break;
                }
            case 6: // LD
                {
                    int A = b[top], B = b[top + 1], C = b[top + 2], D = b[top + 3], E = b[top + 4], F = b[top + 5], G = b[top + 6], H = b[top + 7];
                    Set(b, d, 0, 0, Avg3(A, B, C));
                    int v = Avg3(B, C, D); Set(b, d, 1, 0, v); Set(b, d, 0, 1, v);
                    v = Avg3(C, D, E); Set(b, d, 2, 0, v); Set(b, d, 1, 1, v); Set(b, d, 0, 2, v);
                    v = Avg3(D, E, F); Set(b, d, 3, 0, v); Set(b, d, 2, 1, v); Set(b, d, 1, 2, v); Set(b, d, 0, 3, v);
                    v = Avg3(E, F, G); Set(b, d, 3, 1, v); Set(b, d, 2, 2, v); Set(b, d, 1, 3, v);
                    v = Avg3(F, G, H); Set(b, d, 3, 2, v); Set(b, d, 2, 3, v);
                    Set(b, d, 3, 3, Avg3(G, H, H));
                    break;
                }
            case 7: // VL
                {
                    int A = b[top], B = b[top + 1], C = b[top + 2], D = b[top + 3], E = b[top + 4], F = b[top + 5], G = b[top + 6], H = b[top + 7];
                    Set(b, d, 0, 0, Avg2(A, B));
                    int v = Avg2(B, C); Set(b, d, 1, 0, v); Set(b, d, 0, 2, v);
                    v = Avg2(C, D); Set(b, d, 2, 0, v); Set(b, d, 1, 2, v);
                    v = Avg2(D, E); Set(b, d, 3, 0, v); Set(b, d, 2, 2, v);
                    Set(b, d, 0, 1, Avg3(A, B, C));
                    v = Avg3(B, C, D); Set(b, d, 1, 1, v); Set(b, d, 0, 3, v);
                    v = Avg3(C, D, E); Set(b, d, 2, 1, v); Set(b, d, 1, 3, v);
                    v = Avg3(D, E, F); Set(b, d, 3, 1, v); Set(b, d, 2, 3, v);
                    Set(b, d, 3, 2, Avg3(E, F, G));
                    Set(b, d, 3, 3, Avg3(F, G, H));
                    break;
                }
            case 8: // HD
                {
                    int I = b[d - 1], J = b[d - 1 + Bps], K = b[d - 1 + 2 * Bps], L = b[d - 1 + 3 * Bps];
                    int X = b[top - 1], A = b[top], B = b[top + 1], C = b[top + 2];
                    int v = Avg2(I, X); Set(b, d, 0, 0, v); Set(b, d, 2, 1, v);
                    v = Avg2(J, I); Set(b, d, 0, 1, v); Set(b, d, 2, 2, v);
                    v = Avg2(K, J); Set(b, d, 0, 2, v); Set(b, d, 2, 3, v);
                    Set(b, d, 0, 3, Avg2(L, K));
                    Set(b, d, 3, 0, Avg3(A, B, C));
                    Set(b, d, 2, 0, Avg3(X, A, B));
                    v = Avg3(I, X, A); Set(b, d, 1, 0, v); Set(b, d, 3, 1, v);
                    v = Avg3(J, I, X); Set(b, d, 1, 1, v); Set(b, d, 3, 2, v);
                    v = Avg3(K, J, I); Set(b, d, 1, 2, v); Set(b, d, 3, 3, v);
                    Set(b, d, 1, 3, Avg3(L, K, J));
                    break;
                }
            default: // HU
                {
                    int I = b[d - 1], J = b[d - 1 + Bps], K = b[d - 1 + 2 * Bps], L = b[d - 1 + 3 * Bps];
                    Set(b, d, 0, 0, Avg2(I, J));
                    int v = Avg2(J, K); Set(b, d, 2, 0, v); Set(b, d, 0, 1, v);
                    v = Avg2(K, L); Set(b, d, 2, 1, v); Set(b, d, 0, 2, v);
                    Set(b, d, 1, 0, Avg3(I, J, K));
                    v = Avg3(J, K, L); Set(b, d, 3, 0, v); Set(b, d, 1, 1, v);
                    v = Avg3(K, L, L); Set(b, d, 3, 1, v); Set(b, d, 1, 2, v);
                    Set(b, d, 3, 2, L); Set(b, d, 2, 2, L); Set(b, d, 0, 3, L); Set(b, d, 1, 3, L); Set(b, d, 2, 3, L); Set(b, d, 3, 3, L);
                    break;
                }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Set(byte[] b, int d, int x, int y, int v) => b[d + x + y * Bps] = (byte)v;

    // DC prediction on the frame's top or left edge averages only the neighbours that exist (or uses 128 for
    // neither).
    private static int CheckMode(int mbX, int mbY, int mode)
    {
        if (mode != BDcPred) return mode;
        if (mbX == 0) return mbY == 0 ? BDcPredNoTopLeft : BDcPredNoLeft;
        return mbY == 0 ? BDcPredNoTop : BDcPred;
    }

    private static readonly int[] Scan =
    {
        0 + 0 * Bps, 4 + 0 * Bps, 8 + 0 * Bps, 12 + 0 * Bps,
        0 + 4 * Bps, 4 + 4 * Bps, 8 + 4 * Bps, 12 + 4 * Bps,
        0 + 8 * Bps, 4 + 8 * Bps, 8 + 8 * Bps, 12 + 8 * Bps,
        0 + 12 * Bps, 4 + 12 * Bps, 8 + 12 * Bps, 12 + 12 * Bps,
    };

    private void ReconstructRow(int mbY)
    {
        byte[] b = _yuvB;
        const int yDst = YOff, uDst = UOff, vDst = VOff;
        // Samples outside the frame, as RFC 6386 specifies: 129 to the left, 127 above, so edge blocks predict from
        // those.
        // Initialize left-most block.
        for (int j = 0; j < 16; j++) b[yDst + j * Bps - 1] = 129;
        for (int j = 0; j < 8; j++) { b[uDst + j * Bps - 1] = 129; b[vDst + j * Bps - 1] = 129; }
        // Init top-left sample on left column too.
        if (mbY > 0) b[yDst - 1 - Bps] = b[uDst - 1 - Bps] = b[vDst - 1 - Bps] = 129;
        else
        {
            // We only need to do this init once at block (0,0); afterwards it stays valid through the whole top row.
            b.AsSpan(yDst - Bps - 1, 16 + 4 + 1).Fill(127);
            b.AsSpan(uDst - Bps - 1, 8 + 1).Fill(127);
            b.AsSpan(vDst - Bps - 1, 8 + 1).Fill(127);
        }

        short[] coeffs = _coeffs;
        for (int mbX = 0; mbX < _mbW; mbX++)
        {
            // Rotate in the left samples from the previously decoded block.
            if (mbX > 0)
            {
                for (int j = -1; j < 16; j++) Buffer.BlockCopy(b, yDst + j * Bps + 12, b, yDst + j * Bps - 4, 4);
                for (int j = -1; j < 8; j++)
                {
                    Buffer.BlockCopy(b, uDst + j * Bps + 4, b, uDst + j * Bps - 4, 4);
                    Buffer.BlockCopy(b, vDst + j * Bps + 4, b, vDst + j * Bps - 4, 4);
                }
            }
            int c0 = 384 * mbX;
            uint bits = _nonZeroY[mbX];
            if (mbY > 0)
            {
                Buffer.BlockCopy(_topY, 16 * mbX, b, yDst - Bps, 16);
                Buffer.BlockCopy(_topU, 8 * mbX, b, uDst - Bps, 8);
                Buffer.BlockCopy(_topV, 8 * mbX, b, vDst - Bps, 8);
            }
            if (_isI4x4[mbX] != 0)
            {
                // 4x4 diagonal modes also read four pixels above and to the right. For the right-hand sub-blocks of
                // rows 1-3 those are not decoded yet, so all of them use the four pixels above-right of the
                // macroblock (copied down here); on the rightmost macroblock the last pixel above is repeated.
                int topRight = yDst - Bps + 16;
                if (mbY > 0)
                {
                    if (mbX >= _mbW - 1) b.AsSpan(topRight, 4).Fill(_topY[16 * mbX + 15]); // on rightmost border
                    else Buffer.BlockCopy(_topY, 16 * mbX + 16, b, topRight, 4);
                }
                // Replicate the top-right pixels below.
                Buffer.BlockCopy(b, topRight, b, topRight + 4 * Bps, 4);
                Buffer.BlockCopy(b, topRight, b, topRight + 8 * Bps, 4);
                Buffer.BlockCopy(b, topRight, b, topRight + 12 * Bps, 4);
                int modes = 16 * mbX;
                for (int n = 0; n < 16; n++, bits <<= 2)
                {
                    int dst = yDst + Scan[n];
                    PredLuma4(_imodes[modes + n], b, dst);
                    DoTransform(bits, coeffs, c0 + n * 16, b, dst);
                }
            }
            else
            {
                PredLuma16(CheckMode(mbX, mbY, _imodes[16 * mbX]), b, yDst);
                if (bits != 0)
                    for (int n = 0; n < 16; n++, bits <<= 2) DoTransform(bits, coeffs, c0 + n * 16, b, yDst + Scan[n]);
            }
            {
                uint bitsUv = _nonZeroUv[mbX];
                int predFunc = CheckMode(mbX, mbY, _uvMode[mbX]);
                PredChroma8(predFunc, b, uDst);
                PredChroma8(predFunc, b, vDst);
                DoUvTransform(bitsUv >> 0, coeffs, c0 + 16 * 16, b, uDst);
                DoUvTransform(bitsUv >> 8, coeffs, c0 + 20 * 16, b, vDst);
            }
            // Stash away the bottom samples for the next block row.
            if (mbY < _mbH - 1)
            {
                Buffer.BlockCopy(b, yDst + 15 * Bps, _topY, 16 * mbX, 16);
                Buffer.BlockCopy(b, uDst + 7 * Bps, _topU, 8 * mbX, 8);
                Buffer.BlockCopy(b, vDst + 7 * Bps, _topV, 8 * mbX, 8);
            }
            // Transfer the reconstructed samples to the (unfiltered) planes.
            int yOut = mbY * 16 * YStride + mbX * 16, uvOut = mbY * 8 * UvStride + mbX * 8;
            for (int j = 0; j < 16; j++) Buffer.BlockCopy(b, yDst + j * Bps, Y, yOut + j * YStride, 16);
            for (int j = 0; j < 8; j++)
            {
                Buffer.BlockCopy(b, uDst + j * Bps, U, uvOut + j * UvStride, 8);
                Buffer.BlockCopy(b, vDst + j * Bps, V, uvOut + j * UvStride, 8);
            }
        }
    }

    // ------------------------------------------------------------------ loop filter

    // Loop filter strengths per segment and per prediction type (RFC 6386 section 15): the interior limit is the
    // level reduced by sharpness, the edge limit 2 * level + interior limit, and the high-edge-variance threshold
    // 0-2.
    private void PrecomputeFilterStrengths()
    {
        for (int s = 0; s < 4; s++)
        {
            int baseLevel;
            if (_useSegment)
            {
                baseLevel = _segFilterStrength[s];
                if (!_absoluteDelta) baseLevel += _filterLevel;
            }
            else baseLevel = _filterLevel;
            for (int i4x4 = 0; i4x4 <= 1; i4x4++)
            {
                int k = s * 2 + i4x4;
                int level = baseLevel;
                if (_useLfDelta)
                {
                    level += _refLfDelta[0];
                    if (i4x4 != 0) level += _modeLfDelta[0];
                }
                level = level < 0 ? 0 : level > 63 ? 63 : level;
                if (level > 0)
                {
                    int ilevel = level;
                    if (_sharpness > 0)
                    {
                        ilevel >>= _sharpness > 4 ? 2 : 1;
                        if (ilevel > 9 - _sharpness) ilevel = 9 - _sharpness;
                    }
                    if (ilevel < 1) ilevel = 1;
                    _fsILevel[k] = (byte)ilevel;
                    _fsLimit[k] = (byte)(2 * level + ilevel);
                    _fsHev[k] = (byte)(level >= 40 ? 2 : level >= 15 ? 1 : 0);
                }
                else _fsLimit[k] = 0; // no filtering
            }
        }
    }

    private void DoFilter(int mbX, int mbY)
    {
        int i = mbY * _mbW + mbX;
        int limit = _fLimit[i];
        if (limit == 0) return;
        int ilevel = _fILevel[i];
        bool inner = _fInner[i] != 0;
        int yBps = YStride;
        int yDst = mbY * 16 * yBps + mbX * 16;
        byte[] y = Y;
        // Edges between macroblocks (left, top) are filtered with the higher limit + 4; inner 4x4 edges only when the
        // macroblock uses 4x4 prediction or has coefficients. The simple filter touches luma only and changes at most
        // one pixel per side; the normal filter also filters chroma, with a 6-tap filter on macroblock edges and 4
        // taps inside, falling back to the 2-pixel filter where the edge itself has high variance.
        if (_filterType == 1) // simple
        {
            if (mbX > 0) SimpleHFilter16(y, yDst, yBps, limit + 4);
            if (inner) { for (int k = 4; k < 16; k += 4) SimpleHFilter16(y, yDst + k, yBps, limit); }
            if (mbY > 0) SimpleVFilter16(y, yDst, yBps, limit + 4);
            if (inner) { for (int k = 4; k < 16; k += 4) SimpleVFilter16(y, yDst + k * yBps, yBps, limit); }
        }
        else // complex
        {
            int uvBps = UvStride;
            int uvDst = mbY * 8 * uvBps + mbX * 8;
            int hev = _fHev[i];
            if (mbX > 0)
            {
                FilterLoop26(y, yDst, 1, yBps, 16, limit + 4, ilevel, hev);
                FilterLoop26(U, uvDst, 1, uvBps, 8, limit + 4, ilevel, hev);
                FilterLoop26(V, uvDst, 1, uvBps, 8, limit + 4, ilevel, hev);
            }
            if (inner)
            {
                for (int k = 4; k < 16; k += 4) FilterLoop24(y, yDst + k, 1, yBps, 16, limit, ilevel, hev);
                FilterLoop24(U, uvDst + 4, 1, uvBps, 8, limit, ilevel, hev);
                FilterLoop24(V, uvDst + 4, 1, uvBps, 8, limit, ilevel, hev);
            }
            if (mbY > 0)
            {
                FilterLoop26(y, yDst, yBps, 1, 16, limit + 4, ilevel, hev);
                FilterLoop26(U, uvDst, uvBps, 1, 8, limit + 4, ilevel, hev);
                FilterLoop26(V, uvDst, uvBps, 1, 8, limit + 4, ilevel, hev);
            }
            if (inner)
            {
                for (int k = 4; k < 16; k += 4) FilterLoop24(y, yDst + k * yBps, yBps, 1, 16, limit, ilevel, hev);
                FilterLoop24(U, uvDst + 4 * uvBps, uvBps, 1, 8, limit, ilevel, hev);
                FilterLoop24(V, uvDst + 4 * uvBps, uvBps, 1, 8, limit, ilevel, hev);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SClip1(int v) => v < -128 ? -128 : v > 127 ? 127 : v;   // [-1020,1020] -> [-128,127]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SClip2(int v) => v < -16 ? -16 : v > 15 ? 15 : v;       // [-112,112] -> [-16,15]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clip1(int v) => v < 0 ? (byte)0 : v > 255 ? (byte)255 : (byte)v; // [-255,511] -> [0,255]

    // 4 pixels in, 2 pixels out
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DoFilter2(byte[] p, int o, int step)
    {
        int p1 = p[o - 2 * step], p0 = p[o - step], q0 = p[o], q1 = p[o + step];
        int a = 3 * (q0 - p0) + SClip1(p1 - q1);
        int a1 = SClip2((a + 4) >> 3);
        int a2 = SClip2((a + 3) >> 3);
        p[o - step] = Clip1(p0 + a2);
        p[o] = Clip1(q0 - a1);
    }

    // 4 pixels in, 4 pixels out
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DoFilter4(byte[] p, int o, int step)
    {
        int p1 = p[o - 2 * step], p0 = p[o - step], q0 = p[o], q1 = p[o + step];
        int a = 3 * (q0 - p0);
        int a1 = SClip2((a + 4) >> 3);
        int a2 = SClip2((a + 3) >> 3);
        int a3 = (a1 + 1) >> 1;
        p[o - 2 * step] = Clip1(p1 + a3);
        p[o - step] = Clip1(p0 + a2);
        p[o] = Clip1(q0 - a1);
        p[o + step] = Clip1(q1 - a3);
    }

    // 6 pixels in, 6 pixels out
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DoFilter6(byte[] p, int o, int step)
    {
        int p2 = p[o - 3 * step], p1 = p[o - 2 * step], p0 = p[o - step];
        int q0 = p[o], q1 = p[o + step], q2 = p[o + 2 * step];
        int a = SClip1(3 * (q0 - p0) + SClip1(p1 - q1));
        int a1 = (27 * a + 63) >> 7; // eq. to ((3 * a + 7) * 9) >> 7
        int a2 = (18 * a + 63) >> 7; // eq. to ((2 * a + 7) * 9) >> 7
        int a3 = (9 * a + 63) >> 7;  // eq. to ((1 * a + 7) * 9) >> 7
        p[o - 3 * step] = Clip1(p2 + a3);
        p[o - 2 * step] = Clip1(p1 + a2);
        p[o - step] = Clip1(p0 + a1);
        p[o] = Clip1(q0 - a1);
        p[o + step] = Clip1(q1 - a2);
        p[o + 2 * step] = Clip1(q2 - a3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Hev(byte[] p, int o, int step, int thresh)
    {
        int p1 = p[o - 2 * step], p0 = p[o - step], q0 = p[o], q1 = p[o + step];
        return Math.Abs(p1 - p0) > thresh || Math.Abs(q1 - q0) > thresh;
    }

    // Filter only where the step across the edge is small enough to be a coding artefact rather than a real edge;
    // NeedsFilter2 also requires the pixels on each side to be smooth.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NeedsFilter(byte[] p, int o, int step, int t)
    {
        int p1 = p[o - 2 * step], p0 = p[o - step], q0 = p[o], q1 = p[o + step];
        return 4 * Math.Abs(p0 - q0) + Math.Abs(p1 - q1) <= t;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NeedsFilter2(byte[] p, int o, int step, int t, int it)
    {
        int p3 = p[o - 4 * step], p2 = p[o - 3 * step], p1 = p[o - 2 * step], p0 = p[o - step];
        int q0 = p[o], q1 = p[o + step], q2 = p[o + 2 * step], q3 = p[o + 3 * step];
        if (4 * Math.Abs(p0 - q0) + Math.Abs(p1 - q1) > t) return false;
        return Math.Abs(p3 - p2) <= it && Math.Abs(p2 - p1) <= it && Math.Abs(p1 - p0) <= it
            && Math.Abs(q3 - q2) <= it && Math.Abs(q2 - q1) <= it && Math.Abs(q1 - q0) <= it;
    }

    private static void SimpleVFilter16(byte[] p, int o, int stride, int thresh)
    {
        int thresh2 = 2 * thresh + 1;
        for (int i = 0; i < 16; i++)
            if (NeedsFilter(p, o + i, stride, thresh2)) DoFilter2(p, o + i, stride);
    }

    private static void SimpleHFilter16(byte[] p, int o, int stride, int thresh)
    {
        int thresh2 = 2 * thresh + 1;
        for (int i = 0; i < 16; i++)
            if (NeedsFilter(p, o + i * stride, 1, thresh2)) DoFilter2(p, o + i * stride, 1);
    }

    private static void FilterLoop26(byte[] p, int o, int hstride, int vstride, int size, int thresh, int ithresh, int hevThresh)
    {
        int thresh2 = 2 * thresh + 1;
        while (size-- > 0)
        {
            if (NeedsFilter2(p, o, hstride, thresh2, ithresh))
            {
                if (Hev(p, o, hstride, hevThresh)) DoFilter2(p, o, hstride);
                else DoFilter6(p, o, hstride);
            }
            o += vstride;
        }
    }

    private static void FilterLoop24(byte[] p, int o, int hstride, int vstride, int size, int thresh, int ithresh, int hevThresh)
    {
        int thresh2 = 2 * thresh + 1;
        while (size-- > 0)
        {
            if (NeedsFilter2(p, o, hstride, thresh2, ithresh))
            {
                if (Hev(p, o, hstride, hevThresh)) DoFilter2(p, o, hstride);
                else DoFilter4(p, o, hstride);
            }
            o += vstride;
        }
    }

    // ------------------------------------------------------------------ YUV -> RGB

    // YUV -> RGB with ITU-R BT.601 "studio range" (Y 16-235) coefficients in 14-bit fixed point: 19077 / 2^14 =
    // 1.164, 26149 = 1.596 (V to R), 6419 = 0.392 and 13320 = 0.813 (U and V to G), 33050 = 2.017 (U to B); the
    // constant terms fold in the -16 and -128 offsets. MultHi leaves 6 fractional bits, which YuvClip8 shifts out.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int MultHi(int v, int coeff) => (v * coeff) >> 8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte YuvClip8(int v) => (v & ~16383) == 0 ? (byte)(v >> 6) : v < 0 ? (byte)0 : (byte)255;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void YuvToRgba(int y, int u, int v, byte[] dst, int o)
    {
        int yy = MultHi(y, 19077);
        dst[o] = YuvClip8(yy + MultHi(v, 26149) - 14234);
        dst[o + 1] = YuvClip8(yy - MultHi(u, 6419) - MultHi(v, 13320) + 8708);
        dst[o + 2] = YuvClip8(yy + MultHi(u, 33050) - 17685);
        dst[o + 3] = 0xff;
    }

    // Chroma is stored at half resolution (4:2:0). "Fancy" upsampling gives each pixel the weighted mix 9:3:3:1 of
    // the four nearest chroma samples (nearest, horizontal, vertical, diagonal neighbour) instead of repeating one
    // sample.
    /// <summary>
    /// libwebp's UpsampleRgbaLinePair: converts one or two luma rows using the chroma rows above (top) and below (cur)
    /// with the 9-3-3-1 interpolation. <paramref name="bottomY"/> &lt; 0 means "top row only".
    /// </summary>
    private void UpsampleLinePair(int topY, int bottomY, int topUv, int curUv, byte[] dst, int topDst, int bottomDst, int len)
    {
        byte[] yp = Y, up = U, vp = V;
        int lastPixelPair = (len - 1) >> 1;
        int tlU = up[topUv], tlV = vp[topUv]; // top-left sample
        int lU = up[curUv], lV = vp[curUv];   // left sample
        YuvToRgba(yp[topY], (3 * tlU + lU + 2) >> 2, (3 * tlV + lV + 2) >> 2, dst, topDst);
        if (bottomY >= 0) YuvToRgba(yp[bottomY], (3 * lU + tlU + 2) >> 2, (3 * lV + tlV + 2) >> 2, dst, bottomDst);
        for (int x = 1; x <= lastPixelPair; x++)
        {
            int tU = up[topUv + x], tV = vp[topUv + x]; // top sample
            int cU = up[curUv + x], cV = vp[curUv + x]; // sample
            // Precompute invariant values associated with first and second diagonals.
            int avgU = tlU + tU + lU + cU + 8, avgV = tlV + tV + lV + cV + 8;
            int diag12U = (avgU + 2 * (tU + lU)) >> 3, diag12V = (avgV + 2 * (tV + lV)) >> 3;
            int diag03U = (avgU + 2 * (tlU + cU)) >> 3, diag03V = (avgV + 2 * (tlV + cV)) >> 3;
            int o = topDst + (2 * x - 1) * 4;
            YuvToRgba(yp[topY + 2 * x - 1], (diag12U + tlU) >> 1, (diag12V + tlV) >> 1, dst, o);
            YuvToRgba(yp[topY + 2 * x], (diag03U + tU) >> 1, (diag03V + tV) >> 1, dst, o + 4);
            if (bottomY >= 0)
            {
                o = bottomDst + (2 * x - 1) * 4;
                YuvToRgba(yp[bottomY + 2 * x - 1], (diag03U + lU) >> 1, (diag03V + lV) >> 1, dst, o);
                YuvToRgba(yp[bottomY + 2 * x], (diag12U + cU) >> 1, (diag12V + cV) >> 1, dst, o + 4);
            }
            tlU = tU; tlV = tV;
            lU = cU; lV = cV;
        }
        if ((len & 1) == 0)
        {
            YuvToRgba(yp[topY + len - 1], (3 * tlU + lU + 2) >> 2, (3 * tlV + lV + 2) >> 2, dst, topDst + (len - 1) * 4);
            if (bottomY >= 0)
                YuvToRgba(yp[bottomY + len - 1], (3 * lU + tlU + 2) >> 2, (3 * lV + tlV + 2) >> 2, dst, bottomDst + (len - 1) * 4);
        }
    }

    /// <summary>Converts the visible area to RGBA (alpha 255), with fancy upsampling as libwebp's EmitFancyRGB.</summary>
    public byte[] ToRgba()
    {
        int w = Width, h = Height, stride = w * 4;
        var dst = new byte[stride * h];
        // First line is special cased: mirror the u/v samples at the boundary.
        UpsampleLinePair(0, -1, 0, 0, dst, 0, 0, w);
        int y = 0, uv = 0;
        for (; y + 2 < h; y += 2) // each output pair of rows
        {
            int topUv = uv;
            uv += UvStride;
            UpsampleLinePair((y + 1) * YStride, (y + 2) * YStride, topUv, uv, dst, (y + 1) * stride, (y + 2) * stride, w);
        }
        if ((h & 1) == 0) UpsampleLinePair((h - 1) * YStride, -1, uv, uv, dst, (h - 1) * stride, 0, w); // last row of even-sized picture
        return dst;
    }
}
