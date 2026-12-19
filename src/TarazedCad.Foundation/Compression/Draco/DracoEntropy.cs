// Ported from Draco (https://github.com/google/draco): compression/entropy/ans.h, rans_symbol_decoder.h,
// rans_symbol_coding.h, symbol_decoding.cc and compression/bit_coders/rans_bit_decoder.cc.
// Copyright 2016 The Draco Authors. Licensed under the Apache License, Version 2.0 (see docs/notices/draco.txt).
// C# port and modifications for TarazedCad.

namespace TarazedCad.Compression.Draco;

// rANS (range asymmetric numeral systems) keeps the whole coder state in one integer. Decoding a symbol takes the
// state modulo the probability precision, which falls in that symbol's slice of the cumulative distribution, then
// shrinks the state accordingly; when the state drops below its lower bound (L) bytes are shifted back in. The
// encoder ran backwards, so the decoder consumes the data from its last byte towards its first.
/// <summary>Binary rANS decoder with a fixed 8-bit probability of zero (Draco's RAnsBitDecoder).</summary>
internal struct RAnsBitDecoder
{
    private const uint LBase = 4096, IoBase = 256;
    private byte[] _buf;
    private int _bufStart, _bufOffset;
    private uint _state;
    private byte _probZero;

    public void StartDecoding(DracoBuffer source)
    {
        _probZero = source.ReadByte("rANS bit probability");
        uint size = source.Version < DracoBuffer.V(2, 2) ? source.ReadUInt32("rANS bit data size") : source.ReadVarUInt32("rANS bit data size");
        if (size > source.Remaining) throw DracoBuffer.Corrupt("rANS bit data larger than the buffer");
        _buf = source.Data;
        _bufStart = (int)source.HeadAbs;
        int offset = (int)size;
        if (offset < 1) throw DracoBuffer.Corrupt("empty rANS bit data");
        // The top 2 bits of the final byte say how many bytes (1-3 here, 1-4 for the symbol decoder) at the end of
        // the data hold the initial state; the remaining 6, 14 or 22 bits are the state minus L.
        int x = _buf[_bufStart + offset - 1] >> 6;
        if (x == 0)
        {
            _bufOffset = offset - 1;
            _state = (uint)(_buf[_bufStart + offset - 1] & 0x3F);
        }
        else if (x == 1)
        {
            if (offset < 2) throw DracoBuffer.Corrupt("truncated rANS bit state");
            _bufOffset = offset - 2;
            _state = (uint)(_buf[_bufStart + offset - 2] | (_buf[_bufStart + offset - 1] << 8)) & 0x3FFF;
        }
        else if (x == 2)
        {
            if (offset < 3) throw DracoBuffer.Corrupt("truncated rANS bit state");
            _bufOffset = offset - 3;
            _state = (uint)(_buf[_bufStart + offset - 3] | (_buf[_bufStart + offset - 2] << 8) | (_buf[_bufStart + offset - 1] << 16)) & 0x3FFFFF;
        }
        else throw DracoBuffer.Corrupt("invalid rANS bit state");
        _state += LBase;
        if (_state >= LBase * IoBase) throw DracoBuffer.Corrupt("invalid rANS bit state");
        source.Advance(size);
    }

    public bool DecodeNextBit()
    {
        // Probabilities are in 1/256 units; p is the share of the state range that decodes as a 1 (true).
        uint p = 256u - _probZero;
        if (_state < LBase && _bufOffset > 0) _state = _state * IoBase + _buf[_bufStart + --_bufOffset];
        uint x = _state;
        uint quot = x / 256, rem = x % 256;
        uint xn = quot * p;
        bool val = rem < p;
        _state = val ? xn + rem : x - xn - p;
        return val;
    }
}

/// <summary>Multi-symbol rANS decoder (Draco's RAnsSymbolDecoder) with precision derived from the symbol bit length.</summary>
internal sealed class RAnsSymbolDecoder
{
    private const uint IoBase = 256;
    private readonly int _precisionBits;
    private readonly uint _precision, _lBase;
    private uint[] _lut = Array.Empty<uint>();
    private uint[] _prob = Array.Empty<uint>(), _cumProb = Array.Empty<uint>();
    private byte[] _buf = Array.Empty<byte>();
    private int _bufStart, _bufOffset;
    private uint _state;

    public uint NumSymbols { get; private set; }

    public RAnsSymbolDecoder(int uniqueSymbolsBitLength)
    {
        // Probability precision grows with the symbol alphabet: 1.5 bits per bit of symbol length, clamped to 12-20
        // bits.
        int p = 3 * uniqueSymbolsBitLength / 2;
        _precisionBits = p < 12 ? 12 : p > 20 ? 20 : p;
        _precision = 1u << _precisionBits;
        _lBase = _precision * 4;
    }

    /// <summary>Reads the probability table.</summary>
    public void Create(DracoBuffer buffer)
    {
        NumSymbols = buffer.ReadVarUInt32("rANS symbol count");
        if (NumSymbols / 64 > buffer.Remaining) throw DracoBuffer.Corrupt("rANS symbol count exceeds the data size");
        if (NumSymbols > (1u << 24)) throw DracoBuffer.Corrupt($"rANS symbol table too large ({NumSymbols} symbols)");
        int n = (int)NumSymbols;
        var probs = new uint[n];
        if (n == 0) return;
        for (int i = 0; i < n; i++)
        {
            // Each table entry starts with a byte whose low 2 bits are a token. Token 3: the upper 6 bits are a count
            // of further zero-probability symbols to skip. Tokens 0-2: the probability's low 6 bits are the upper 6
            // bits of this byte and the token is the number of extra bytes that supply 8 more bits each.
            byte probData = buffer.ReadByte("rANS probability table");
            int token = probData & 3;
            if (token == 3)
            {
                int offset = probData >> 2;
                if (i + offset >= n) throw DracoBuffer.Corrupt("rANS probability table run past the last symbol");
                i += offset; // entries are already zero
            }
            else
            {
                uint prob = (uint)(probData >> 2);
                for (int b = 0; b < token; b++)
                    prob |= (uint)buffer.ReadByte("rANS probability table") << (8 * (b + 1) - 2);
                probs[i] = prob;
            }
        }
        // rans_build_look_up_table
        _lut = new uint[_precision];
        _prob = probs;
        _cumProb = new uint[n];
        uint cum = 0, act = 0;
        for (int i = 0; i < n; i++)
        {
            _cumProb[i] = cum;
            cum += probs[i];
            if (cum > _precision || cum < probs[i]) throw DracoBuffer.Corrupt("rANS probabilities exceed the precision");
            for (uint j = act; j < cum; j++) _lut[j] = (uint)i;
            act = cum;
        }
        if (cum != _precision) throw DracoBuffer.Corrupt("rANS probabilities do not sum to the precision");
    }

    public void StartDecoding(DracoBuffer buffer)
    {
        ulong bytes = buffer.ReadVarUInt64("rANS data size");
        if (bytes > (ulong)buffer.Remaining) throw DracoBuffer.Corrupt("rANS data larger than the buffer");
        _buf = buffer.Data;
        _bufStart = (int)buffer.HeadAbs;
        buffer.Advance((long)bytes);
        int offset = (int)bytes;
        if (offset < 1) throw DracoBuffer.Corrupt("empty rANS data");
        int at = _bufStart + offset;
        int x = _buf[at - 1] >> 6;
        switch (x)
        {
            case 0:
                _bufOffset = offset - 1;
                _state = (uint)(_buf[at - 1] & 0x3F);
                break;
            case 1:
                if (offset < 2) throw DracoBuffer.Corrupt("truncated rANS state");
                _bufOffset = offset - 2;
                _state = (uint)(_buf[at - 2] | (_buf[at - 1] << 8)) & 0x3FFF;
                break;
            case 2:
                if (offset < 3) throw DracoBuffer.Corrupt("truncated rANS state");
                _bufOffset = offset - 3;
                _state = (uint)(_buf[at - 3] | (_buf[at - 2] << 8) | (_buf[at - 1] << 16)) & 0x3FFFFF;
                break;
            default:
                if (offset < 4) throw DracoBuffer.Corrupt("truncated rANS state");
                _bufOffset = offset - 4;
                _state = (uint)(_buf[at - 4] | (_buf[at - 3] << 8) | (_buf[at - 2] << 16) | (_buf[at - 1] << 24)) & 0x3FFFFFFF;
                break;
        }
        _state += _lBase;
        if (_state >= _lBase * IoBase) throw DracoBuffer.Corrupt("invalid rANS state");
    }

    public uint DecodeSymbol()
    {
        while (_state < _lBase && _bufOffset > 0) _state = _state * IoBase + _buf[_bufStart + --_bufOffset];
        // rem picks the symbol through the lookup table; the new state is prob[sym] * quo plus rem's offset within
        // the symbol's slice (rem - cumProb[sym]).
        uint quo = _state >> _precisionBits;
        uint rem = _state & (_precision - 1);
        uint sym = _lut[rem];
        _state = unchecked(quo * _prob[sym] + rem - _cumProb[sym]);
        return sym;
    }
}

/// <summary>Draco's DecodeSymbols: tagged or raw rANS-coded unsigned integers.</summary>
internal static class DracoSymbols
{
    private const int SymbolCodingTagged = 0, SymbolCodingRaw = 1;

    public static void Decode(int numValues, int numComponents, DracoBuffer src, uint[] outValues, int outOffset = 0)
    {
        if (numValues == 0) return;
        if (numValues < 0 || outOffset + (long)numValues > outValues.Length) throw DracoBuffer.Corrupt("symbol count out of range");
        byte scheme = src.ReadByte("symbol coding scheme");
        DracoTrace.Note(scheme == SymbolCodingTagged ? "symbols-tagged" : "symbols-raw");
        if (scheme == SymbolCodingTagged) DecodeTagged(numValues, numComponents, src, outValues, outOffset);
        else if (scheme == SymbolCodingRaw) DecodeRaw(numValues, src, outValues, outOffset);
        else throw DracoBuffer.Corrupt($"unknown symbol coding scheme {scheme}");
    }

    // Tagged scheme: for each group of numComponents values, rANS decodes a "tag" that is the values' bit length, and
    // the values themselves follow as raw bits in a separate bit sequence. Raw scheme: rANS codes every value
    // directly.
    private static void DecodeTagged(int numValues, int numComponents, DracoBuffer src, uint[] outValues, int outOffset)
    {
        if (numComponents <= 0 || numValues % numComponents != 0) throw DracoBuffer.Corrupt("tagged symbols do not match the component count");
        var tag = new RAnsSymbolDecoder(5);
        tag.Create(src);
        tag.StartDecoding(src);
        if (tag.NumSymbols == 0) throw DracoBuffer.Corrupt("empty tagged symbol table");
        src.StartBitDecoding(false);
        int id = outOffset;
        for (int i = 0; i < numValues; i += numComponents)
        {
            uint bitLength = tag.DecodeSymbol();
            if (bitLength > 32) throw DracoBuffer.Corrupt($"tagged symbol bit length {bitLength}");
            for (int j = 0; j < numComponents; j++) outValues[id++] = src.DecodeLeastSignificantBits32((int)bitLength);
        }
        src.EndBitDecoding();
    }

    private static void DecodeRaw(int numValues, DracoBuffer src, uint[] outValues, int outOffset)
    {
        byte maxBitLength = src.ReadByte("raw symbol bit length");
        if (maxBitLength < 1 || maxBitLength > 18) throw DracoBuffer.Corrupt($"raw symbol bit length {maxBitLength}");
        var dec = new RAnsSymbolDecoder(maxBitLength);
        dec.Create(src);
        if (dec.NumSymbols == 0) throw DracoBuffer.Corrupt("empty raw symbol table");
        dec.StartDecoding(src);
        for (int i = 0; i < numValues; i++) outValues[outOffset + i] = dec.DecodeSymbol();
    }
}
