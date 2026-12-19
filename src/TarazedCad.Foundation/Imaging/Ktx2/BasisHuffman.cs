// Basis Universal bit reader and canonical Huffman decoder, ported from the Basis Universal transcoder
// (transcoder/basisu_transcoder_internal.h: bitwise_decoder, huffman_decoding_table; transcoder/basisu.h: Huffman
// constants), Copyright (C) 2019-2026 Binomial LLC, Apache License 2.0. See docs/notices/basis_universal.txt.

namespace TarazedCad.Imaging;

/// <summary>
/// Huffman decoding table built from code sizes the way basisu's <c>huffman_decoding_table::init</c> does: canonical
/// codes, bit-reversed (LSB-first), a 10-bit direct lookup and a binary tree for longer codes.
/// </summary>
internal sealed class BasisHuffmanTable
{
    public const int FastLookupBits = 10;
    private const int MaxInternalCodeSize = 31;

    /// <summary>Number of symbols; 0 for an empty (invalid) table.</summary>
    public int SymbolCount { get; private set; }

    /// <summary>≥ 0: (code length &lt;&lt; 16) | symbol; &lt; 0: tree root index (~value); 0 means "no code" (symbol 0, length 0).</summary>
    internal int[] Lookup = Array.Empty<int>();
    internal short[] Tree = Array.Empty<short>();

    public bool IsValid => SymbolCount > 0;

    /// <summary>Builds the table; false when the code sizes do not form a valid (complete or single-symbol) prefix code.</summary>
    public bool Init(ReadOnlySpan<byte> codeSizes)
    {
        int totalSyms = codeSizes.Length;
        SymbolCount = 0;
        if (totalSyms == 0) return true;
        Lookup = new int[1 << FastLookupBits];
        Tree = new short[totalSyms * 2];

        Span<uint> symsUsingCodeSize = stackalloc uint[MaxInternalCodeSize + 1];
        foreach (var cs in codeSizes)
        {
            if (cs > MaxInternalCodeSize) return false;
            symsUsingCodeSize[cs]++;
        }
        // Canonical code assignment (as in DEFLATE): codes of each length are consecutive, starting where the shorter
        // lengths left off. The running total must end at exactly 2^31 (a complete code) unless only one symbol is
        // used.
        Span<uint> nextCode = stackalloc uint[MaxInternalCodeSize + 1];
        nextCode[0] = nextCode[1] = 0;
        uint usedSyms = 0, total = 0;
        unchecked
        {
            for (int i = 1; i < MaxInternalCodeSize; i++)
            {
                usedSyms += symsUsingCodeSize[i];
                nextCode[i + 1] = total = (total + symsUsingCodeSize[i]) << 1;
            }
        }
        if ((1U << MaxInternalCodeSize) != total && usedSyms != 1) return false;

        const int lookupSize = 1 << FastLookupBits;
        int treeNext = -1;
        for (int sym = 0; sym < totalSyms; sym++)
        {
            int codeSize = codeSizes[sym];
            if (codeSize == 0) continue;
            uint curCode = nextCode[codeSize]++, revCode = 0;
            // The reader is LSB first, so the first bit of a code arrives in the lowest bit: store codes
            // bit-reversed. A short code fills every lookup slot whose low codeSize bits match it.
            for (int l = codeSize; l > 0; l--, curCode >>= 1) revCode = (revCode << 1) | (curCode & 1);

            if (codeSize <= FastLookupBits)
            {
                int k = (codeSize << 16) | sym;
                while (revCode < lookupSize)
                {
                    if (Lookup[revCode] != 0) return false;
                    Lookup[revCode] = k;
                    revCode += 1U << codeSize;
                }
                continue;
            }

            // Longer codes: the lookup slot of their first 10 bits points (as a negative index) at a binary tree,
            // which is walked one further bit at a time. Tree nodes are pairs of entries; negative entries are
            // further nodes.
            int treeCur = Lookup[revCode & (lookupSize - 1)];
            if (treeCur == 0)
            {
                Lookup[revCode & (lookupSize - 1)] = treeNext;
                treeCur = treeNext;
                treeNext -= 2;
            }
            if (treeCur >= 0) return false;

            revCode >>= FastLookupBits - 1;
            int idx;
            for (int j = codeSize; j > FastLookupBits + 1; j--)
            {
                treeCur -= (int)((revCode >>= 1) & 1);
                idx = -treeCur - 1;
                if (idx < 0) return false;
                EnsureTree(idx);
                if (Tree[idx] == 0)
                {
                    Tree[idx] = (short)treeNext;
                    treeCur = treeNext;
                    treeNext -= 2;
                }
                else
                {
                    treeCur = Tree[idx];
                    if (treeCur >= 0) return false;
                }
            }
            treeCur -= (int)((revCode >>= 1) & 1);
            idx = -treeCur - 1;
            if (idx < 0) return false;
            EnsureTree(idx);
            if (Tree[idx] != 0) return false;
            Tree[idx] = (short)sym;
        }
        SymbolCount = totalSyms;
        return true;
    }

    private void EnsureTree(int idx)
    {
        if (idx >= Tree.Length) Array.Resize(ref Tree, Math.Max(idx + 1, Tree.Length * 2));
    }
}

/// <summary>
/// LSB-first bit reader over a byte span, as basisu's <c>bitwise_decoder</c>: reading past the end yields zero bits.
/// </summary>
internal ref struct BasisBitReader
{
    // Huffman code-length code constants (basisu.h)
    private const int MaxSymsLog2 = 14, MaxSyms = 1 << MaxSymsLog2, TotalCodeLengthCodes = 21;
    private const int SmallZeroRunCode = 17, BigZeroRunCode = 18, SmallRepeatCode = 19;
    private const int SmallZeroRunSizeMin = 3, SmallZeroRunExtraBits = 3, BigZeroRunSizeMin = 11, BigZeroRunExtraBits = 7;
    private const int SmallRepeatSizeMin = 3, SmallRepeatExtraBits = 2, BigRepeatSizeMin = 7, BigRepeatExtraBits = 7;
    private static ReadOnlySpan<byte> SortedCodeLengthCodes => new byte[]
        { 17, 18, 19, 20, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15, 16 };

    private readonly ReadOnlySpan<byte> _buf;
    private long _pos;                  // bytes taken into the bit buffer, including virtual zero bytes past the end
    private ulong _bits;
    private int _count;

    public BasisBitReader(ReadOnlySpan<byte> buf)
    {
        _buf = buf;
        _pos = 0;
        _bits = 0;
        _count = 0;
    }

    /// <summary>
    /// Throws when more bits were consumed than the data holds: the stream was truncated or is corrupt (a well-formed
    /// stream never needs the zero bits that are read past its end).
    /// </summary>
    public readonly void CheckNotOverrun(string what)
    {
        if (_pos * 8 - _count > (long)_buf.Length * 8) throw new InvalidDataException($"{what} is truncated or corrupt.");
    }

    private void Fill()
    {
        while (_count <= 56)
        {
            ulong c = _pos < _buf.Length ? _buf[(int)_pos] : 0UL;
            _pos++;
            _bits |= c << _count;
            _count += 8;
        }
    }

    /// <summary>Reads 0–32 bits.</summary>
    public uint GetBits(int n)
    {
        if (n == 0) return 0;
        if (_count < n) Fill();
        uint v = (uint)(_bits & ((1UL << n) - 1));
        _bits >>= n;
        _count -= n;
        return v;
    }

    /// <summary>Variable-length integer in chunks of <paramref name="chunkBits"/> bits, each followed by a continue bit.</summary>
    public uint DecodeVlc(int chunkBits)
    {
        uint chunkSize = 1U << chunkBits, chunkMask = chunkSize - 1, v = 0;
        int ofs = 0;
        while (true)
        {
            uint s = GetBits(chunkBits + 1);
            v |= (s & chunkMask) << ofs;
            ofs += chunkBits;
            if ((s & chunkSize) == 0 || ofs >= 32) break;
        }
        return v;
    }

    public int DecodeHuffman(BasisHuffmanTable t)
    {
        if (_count < 32) Fill();
        if (!t.IsValid) throw new InvalidDataException("Basis Universal data uses an empty Huffman table.");
        int sym = t.Lookup[(int)(_bits & ((1 << BasisHuffmanTable.FastLookupBits) - 1))], len;
        if (sym >= 0)
        {
            len = sym >> 16;
            sym &= 0xFFFF;
        }
        else
        {
            len = BasisHuffmanTable.FastLookupBits;
            var tree = t.Tree;
            do
            {
                int i = ~sym + (int)((_bits >> len++) & 1);
                if ((uint)i >= (uint)tree.Length || len > 32) throw new InvalidDataException("Corrupt Basis Universal Huffman code.");
                sym = tree[i];
            } while (sym < 0);
        }
        _bits >>= len;
        _count -= len;
        return sym;
    }

    // Table layout (like DEFLATE's code-length code): a 14-bit symbol count; a 5-bit count of code-length-code
    // lengths, each 3 bits, in the order SortedCodeLengthCodes; then each symbol's code length coded with that code:
    // 0-16 literally, 17 a short zero run (3-10), 18 a long zero run (11-138), 19/20 a short (3-6) or long (7-134)
    // repeat of the previous length.
    /// <summary>Reads a Huffman table (code lengths coded with a code-length code); false when it is malformed.</summary>
    public bool ReadHuffmanTable(BasisHuffmanTable table)
    {
        int totalUsedSyms = (int)GetBits(MaxSymsLog2);
        if (totalUsedSyms == 0) return table.Init(ReadOnlySpan<byte>.Empty);
        if (totalUsedSyms > MaxSyms) return false;

        Span<byte> codeLengthCodeSizes = stackalloc byte[TotalCodeLengthCodes];
        codeLengthCodeSizes.Clear();
        int numCodeLengthCodes = (int)GetBits(5);
        if (numCodeLengthCodes < 1 || numCodeLengthCodes > TotalCodeLengthCodes) return false;
        for (int i = 0; i < numCodeLengthCodes; i++) codeLengthCodeSizes[SortedCodeLengthCodes[i]] = (byte)GetBits(3);
        var codeLengthTable = new BasisHuffmanTable();
        if (!codeLengthTable.Init(codeLengthCodeSizes) || !codeLengthTable.IsValid) return false;

        var codeSizes = new byte[totalUsedSyms];
        int cur = 0;
        while (cur < totalUsedSyms)
        {
            int c = DecodeHuffman(codeLengthTable);
            if (c <= 16) codeSizes[cur++] = (byte)c;
            else if (c == SmallZeroRunCode) cur += (int)GetBits(SmallZeroRunExtraBits) + SmallZeroRunSizeMin;
            else if (c == BigZeroRunCode) cur += (int)GetBits(BigZeroRunExtraBits) + BigZeroRunSizeMin;
            else
            {
                if (cur == 0) return false;
                int l = c == SmallRepeatCode
                    ? (int)GetBits(SmallRepeatExtraBits) + SmallRepeatSizeMin
                    : (int)GetBits(BigRepeatExtraBits) + BigRepeatSizeMin;
                byte prev = codeSizes[cur - 1];
                if (prev == 0) return false;
                do
                {
                    if (cur >= totalUsedSyms) return false;
                    codeSizes[cur++] = prev;
                } while (--l > 0);
            }
        }
        if (cur != totalUsedSyms) return false;
        return table.Init(codeSizes);
    }
}
