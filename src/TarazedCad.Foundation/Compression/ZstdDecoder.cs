// Zstandard (RFC 8878) decoder.
//
// Written from the Zstandard format specification (doc/zstd_compression_format.md) and ported in places from the
// reference decoder (lib/common/entropy_common.c, fse_decompress.c, lib/decompress/huf_decompress.c,
// zstd_decompress_block.c) and xxHash (XXH64):
//   zstd   Copyright (c) Meta Platforms, Inc. and affiliates. All rights reserved. BSD license.
//   xxHash Copyright (c) Yann Collet - Meta Platforms, Inc. BSD license (as distributed with zstd).
// See docs/notices/zstd.txt for the licence text.

using System.Buffers.Binary;
using System.Numerics;

namespace TarazedCad.Compression;

/// <summary>
/// Zstandard decompressor: every frame type and block type of the format (raw, RLE and compressed blocks; raw, RLE,
/// Huffman and treeless literals with 1 or 4 streams; predefined, RLE, FSE-compressed and repeat sequence tables;
/// repeat offsets), skippable frames and the optional XXH64 content checksum, which is verified. Frames that need a
/// dictionary are rejected with <see cref="NotSupportedException"/>; malformed input throws
/// <see cref="InvalidDataException"/>.
/// </summary>
public static class ZstdDecoder
{
    // Magic numbers are little-endian: a Zstandard frame starts with the bytes 28 B5 2F FD. Skippable frames use any
    // of the 16 magics 0x184D2A50..0x184D2A5F (RFC 8878 section 3.1.2). A block regenerates at most 128 KiB.
    private const uint FrameMagic = 0xFD2FB528;
    private const uint SkippableMagicMask = 0xFFFFFFF0, SkippableMagic = 0x184D2A50;
    private const int BlockSizeLimit = 128 * 1024;

    /// <summary>Decompresses all frames in <paramref name="source"/> (skippable frames are ignored).</summary>
    public static byte[] Decompress(ReadOnlySpan<byte> source)
    {
        var o = new Output(null, Math.Clamp(source.Length * 4L, 64, 1 << 20));
        DecodeAll(source, ref o);
        return o.Array!.AsSpan(0, o.Pos).ToArray();
    }

    /// <summary>
    /// Decompresses all frames in <paramref name="source"/> into <paramref name="destination"/> and returns the number
    /// of bytes written. Throws <see cref="ArgumentException"/> when the destination is too small.
    /// </summary>
    public static int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var o = new Output(destination);
        DecodeAll(source, ref o);
        return o.Pos;
    }

    // ------------------------------------------------------------------------------------------------ output

    /// <summary>Decoded bytes: either a caller-supplied span or a growable array.</summary>
    private ref struct Output
    {
        public Span<byte> Buf;
        public byte[]? Array;
        public int Pos;

        public Output(Span<byte> fixedBuffer) { Buf = fixedBuffer; Array = null; Pos = 0; }

        public Output(byte[]? _, long initial)
        {
            Array = new byte[(int)initial];
            Buf = Array;
            Pos = 0;
        }

        public void Ensure(long extra)
        {
            long need = Pos + extra;
            if (need <= Buf.Length) return;
            if (Array is null) throw new ArgumentException("Destination buffer is too small for the decompressed data.");
            if (need > System.Array.MaxLength) throw new InvalidDataException("Zstandard output is too large.");
            long cap = Math.Max(need, Math.Min((long)Buf.Length * 2, System.Array.MaxLength));
            var a = new byte[(int)cap];
            Buf[..Pos].CopyTo(a);
            Array = a;
            Buf = a;
        }
    }

    // A Zstandard stream is a plain concatenation of frames; their outputs are appended. A skippable frame is magic
    // (4 bytes) + user-data size (4 bytes, little-endian) + that many bytes of user data, all ignored here.
    private static void DecodeAll(ReadOnlySpan<byte> src, ref Output o)
    {
        int p = 0;
        while (p < src.Length)
        {
            if (src.Length - p < 4) throw new InvalidDataException("Truncated Zstandard frame.");
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(src[p..]);
            if ((magic & SkippableMagicMask) == SkippableMagic)
            {
                if (src.Length - p < 8) throw new InvalidDataException("Truncated skippable frame.");
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(src[(p + 4)..]);
                if (size > (uint)(src.Length - p - 8)) throw new InvalidDataException("Truncated skippable frame.");
                p += 8 + (int)size;
                continue;
            }
            if (magic != FrameMagic) throw new InvalidDataException("Not a Zstandard frame.");
            p += DecodeFrame(src[p..], ref o);
        }
    }

    // ------------------------------------------------------------------------------------------------ frames

    /// <summary>Per-frame decoder state that persists between blocks.</summary>
    private sealed class FrameState
    {
        public HuffmanTable? Huffman;
        public FseTable? LiteralLengths, Offsets, MatchLengths;
        // Repeat-offset history (the three most recent match offsets); the spec fixes the starting values at 1, 4, 8.
        public readonly long[] Rep = { 1, 4, 8 };
        public readonly byte[] Literals = new byte[BlockSizeLimit];
        public int BlockSizeMax;
    }

    /// <summary>
    /// Decodes one Zstandard frame (RFC 8878 section 3.1.1): frame header, a run of blocks ending with the one whose
    /// Last_Block bit is set, then the optional 4-byte checksum. Returns the bytes of <paramref name="src"/>
    /// consumed.
    /// </summary>
    private static int DecodeFrame(ReadOnlySpan<byte> src, ref Output o)
    {
        int p = 4;
        if (src.Length < p + 1) throw new InvalidDataException("Truncated Zstandard frame header.");
        // Frame_Header_Descriptor byte: bits 7-6 Frame_Content_Size_flag, bit 5 Single_Segment_flag, bit 4 unused,
        // bit 3 reserved (must be 0), bit 2 Content_Checksum_flag, bits 1-0 Dictionary_ID_flag.
        int fhd = src[p++];
        int fcsFlag = fhd >> 6;
        bool singleSegment = (fhd & 0x20) != 0;
        bool hasChecksum = (fhd & 4) != 0;
        int didFlag = fhd & 3;
        if ((fhd & 8) != 0) throw new InvalidDataException("Zstandard frame header reserved bit is set.");

        ulong windowSize = 0;
        if (!singleSegment)
        {
            if (src.Length < p + 1) throw new InvalidDataException("Truncated Zstandard frame header.");
            // Window_Descriptor: exponent in the top 5 bits, mantissa in the low 3. Window = 2^(10 + exponent), plus
            // mantissa eighths of that. A single-segment frame has no descriptor; its window is the whole content
            // size.
            int wd = src[p++];
            int windowLog = 10 + (wd >> 3);
            ulong windowBase = 1UL << windowLog;
            windowSize = windowBase + (windowBase >> 3) * (ulong)(wd & 7);
        }
        int didSize = didFlag switch { 0 => 0, 1 => 1, 2 => 2, _ => 4 };
        // Field sizes in bytes. A content-size flag of 0 means "absent" unless the frame is single-segment, which
        // then stores the size in 1 byte.
        int fcsSize = fcsFlag switch { 0 => singleSegment ? 1 : 0, 1 => 2, 2 => 4, _ => 8 };
        if (src.Length < p + didSize + fcsSize) throw new InvalidDataException("Truncated Zstandard frame header.");
        ulong dictId = didSize switch
        {
            0 => 0,
            1 => src[p],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(src[p..]),
            _ => BinaryPrimitives.ReadUInt32LittleEndian(src[p..]),
        };
        p += didSize;
        if (dictId != 0) throw new NotSupportedException("Zstandard frames that need a dictionary are not supported.");
        long contentSize = -1;
        if (fcsSize > 0)
        {
            ulong fcs = fcsSize switch
            {
                1 => src[p],
                // The 2-byte form is offset by 256 because sizes below 256 would fit the 1-byte form.
                2 => BinaryPrimitives.ReadUInt16LittleEndian(src[p..]) + 256u,
                4 => BinaryPrimitives.ReadUInt32LittleEndian(src[p..]),
                _ => BinaryPrimitives.ReadUInt64LittleEndian(src[p..]),
            };
            p += fcsSize;
            // Every block costs at least 3 header bytes and holds at most 128 KiB, which bounds an honest size.
            if (fcs > (ulong)((src.Length - p) / 3 + 1) * BlockSizeLimit || fcs > (ulong)System.Array.MaxLength)
                throw new InvalidDataException("Zstandard frame content size is inconsistent with the input.");
            contentSize = (long)fcs;
            if (singleSegment) windowSize = fcs;
        }

        var st = new FrameState { BlockSizeMax = (int)Math.Min(windowSize, BlockSizeLimit) };
        int frameStart = o.Pos;
        long frameEnd = contentSize >= 0 ? frameStart + contentSize : long.MaxValue;
        if (contentSize > 0) o.Ensure(contentSize);

        while (true)
        {
            if (src.Length - p < 3) throw new InvalidDataException("Truncated Zstandard block header.");
            // Block header, 3 bytes little-endian: bit 0 Last_Block, bits 2-1 Block_Type (0 raw, 1 RLE, 2 compressed,
            // 3 reserved), bits 23-3 Block_Size. For an RLE block Block_Size is the regenerated length and the
            // content is the single byte to repeat.
            int bh = src[p] | (src[p + 1] << 8) | (src[p + 2] << 16);
            p += 3;
            bool last = (bh & 1) != 0;
            int type = (bh >> 1) & 3;
            int size = bh >> 3;
            if (size > st.BlockSizeMax) throw new InvalidDataException("Zstandard block exceeds the maximum block size.");
            switch (type)
            {
                case 0: // raw
                    if (src.Length - p < size) throw new InvalidDataException("Truncated Zstandard raw block.");
                    if (o.Pos + (long)size > frameEnd) throw new InvalidDataException("Zstandard frame is larger than its content size.");
                    o.Ensure(size);
                    src.Slice(p, size).CopyTo(o.Buf[o.Pos..]);
                    o.Pos += size;
                    p += size;
                    break;
                case 1: // RLE
                    if (src.Length - p < 1) throw new InvalidDataException("Truncated Zstandard RLE block.");
                    if (o.Pos + (long)size > frameEnd) throw new InvalidDataException("Zstandard frame is larger than its content size.");
                    o.Ensure(size);
                    o.Buf.Slice(o.Pos, size).Fill(src[p]);
                    o.Pos += size;
                    p += 1;
                    break;
                case 2: // compressed
                    if (src.Length - p < size) throw new InvalidDataException("Truncated Zstandard compressed block.");
                    DecodeCompressedBlock(src.Slice(p, size), ref o, st, frameStart, frameEnd);
                    p += size;
                    break;
                default:
                    throw new InvalidDataException("Reserved Zstandard block type.");
            }
            if (last) break;
        }

        if (contentSize >= 0 && o.Pos - frameStart != contentSize)
            throw new InvalidDataException("Zstandard frame size does not match its content size.");
        if (hasChecksum)
        {
            if (src.Length - p < 4) throw new InvalidDataException("Truncated Zstandard content checksum.");
            uint expected = BinaryPrimitives.ReadUInt32LittleEndian(src[p..]);
            p += 4;
            // The checksum is the low 32 bits of XXH64 (seed 0) over this frame's decompressed bytes.
            if ((uint)XxHash64(o.Buf.Slice(frameStart, o.Pos - frameStart)) != expected)
                throw new InvalidDataException("Zstandard content checksum mismatch.");
        }
        return p;
    }

    // ------------------------------------------------------------------------------------------------ blocks

    /// <summary>
    /// Decodes one compressed block (RFC 8878 section 3.1.1.3). The block is a literals section (the bytes that are
    /// not copied from earlier output, possibly Huffman-coded) followed by a sequences section: a list of (literal
    /// length, match offset, match length) triples coded with FSE. Executing a sequence appends that many literals,
    /// then copies match-length bytes from offset bytes back in the output (LZ77).
    /// </summary>
    private static void DecodeCompressedBlock(ReadOnlySpan<byte> blk, ref Output o, FrameState st, int frameStart, long frameEnd)
    {
        if (blk.Length < 2) throw new InvalidDataException("Zstandard compressed block is too small.");
        int blockStart = o.Pos;

        // ---- literals section
        // Literals_Section_Header byte 0: bits 1-0 Literals_Block_Type (0 raw, 1 RLE, 2 Huffman-compressed, 3
        // treeless = compressed with the previous block's Huffman table), bits 3-2 Size_Format. The sizes follow from
        // bit 4 onwards.
        int litType = blk[0] & 3;
        int sizeFormat = (blk[0] >> 2) & 3;
        int litSize, consumed;
        bool litInBlock = false;
        int litOffset = 0;
        if (litType <= 1)
        {
            // Raw/RLE: Size_Format x0 = 1-byte header with a 5-bit size, 01 = 2 bytes with 12 bits, 11 = 3 bytes with
            // 20 bits.
            int lh;
            switch (sizeFormat)
            {
                case 1: lh = 2; litSize = (blk[0] | (blk[1] << 8)) >> 4; break;
                case 3:
                    lh = 3;
                    if (blk.Length < 3) throw new InvalidDataException("Truncated Zstandard literals header.");
                    litSize = (blk[0] | (blk[1] << 8) | (blk[2] << 16)) >> 4;
                    break;
                default: lh = 1; litSize = blk[0] >> 3; break;
            }
            if (litSize > st.BlockSizeMax) throw new InvalidDataException("Zstandard literals exceed the block size.");
            if (litType == 0)
            {
                if (lh + litSize > blk.Length) throw new InvalidDataException("Truncated Zstandard raw literals.");
                litInBlock = true;
                litOffset = lh;
                consumed = lh + litSize;
            }
            else
            {
                if (lh + 1 > blk.Length) throw new InvalidDataException("Truncated Zstandard RLE literals.");
                st.Literals.AsSpan(0, litSize).Fill(blk[lh]);
                consumed = lh + 1;
            }
        }
        else
        {
            if (blk.Length < 5) throw new InvalidDataException("Truncated Zstandard literals header.");
            uint lhc = BinaryPrimitives.ReadUInt32LittleEndian(blk);
            // Compressed/treeless: Size_Format 00 = 1 stream, 01 = 4 streams, both with a 3-byte header holding two
            // 10-bit sizes (regenerated, compressed); 10 = 4 streams with 14-bit sizes in 4 bytes; 11 = 4 streams
            // with 18 bits in 5.
            int lh, litCSize;
            bool single = false;
            switch (sizeFormat)
            {
                case 2: lh = 4; litSize = (int)((lhc >> 4) & 0x3FFF); litCSize = (int)(lhc >> 18); break;
                case 3: lh = 5; litSize = (int)((lhc >> 4) & 0x3FFFF); litCSize = (int)(lhc >> 22) + (blk[4] << 10); break;
                default: single = sizeFormat == 0; lh = 3; litSize = (int)((lhc >> 4) & 0x3FF); litCSize = (int)((lhc >> 14) & 0x3FF); break;
            }
            if (litSize > st.BlockSizeMax) throw new InvalidDataException("Zstandard literals exceed the block size.");
            if (!single && litSize < 6) throw new InvalidDataException("Too few Zstandard literals for 4 streams.");
            if (lh + litCSize > blk.Length) throw new InvalidDataException("Truncated Zstandard compressed literals.");
            var lit = blk.Slice(lh, litCSize);
            if (litType == 2)
            {
                st.Huffman = HuffmanTable.Read(lit, out int treeSize);
                lit = lit[treeSize..];
            }
            else if (st.Huffman is null) throw new InvalidDataException("Treeless Zstandard literals without a previous Huffman table.");
            var dst = st.Literals.AsSpan(0, litSize);
            if (single) st.Huffman.DecodeStream(lit, dst);
            else st.Huffman.Decode4Streams(lit, dst);
            consumed = lh + litCSize;
        }
        ReadOnlySpan<byte> literals = litInBlock ? blk.Slice(litOffset, litSize) : st.Literals.AsSpan(0, litSize);

        // ---- sequences section
        var seq = blk[consumed..];
        if (seq.Length < 1) throw new InvalidDataException("Missing Zstandard sequences section.");
        // Number_of_Sequences: 1 byte if below 128, 2 bytes if the first is below 255, otherwise 3 bytes (with 0x7F00
        // added).
        int nbSeq = seq[0], sp = 1;
        if (nbSeq >= 128)
        {
            if (nbSeq == 255)
            {
                if (seq.Length < 3) throw new InvalidDataException("Truncated Zstandard sequences header.");
                nbSeq = seq[1] + (seq[2] << 8) + 0x7F00;
                sp = 3;
            }
            else
            {
                if (seq.Length < 2) throw new InvalidDataException("Truncated Zstandard sequences header.");
                nbSeq = ((nbSeq - 128) << 8) + seq[1];
                sp = 2;
            }
        }

        if (nbSeq == 0)
        {
            if (sp != seq.Length) throw new InvalidDataException("Extra data after an empty Zstandard sequences section.");
            CopyLiterals(literals, ref o, frameEnd);
            return;
        }

        if (seq.Length < sp + 1) throw new InvalidDataException("Truncated Zstandard sequences header.");
        // Symbol_Compression_Modes: 2 bits each for literal lengths (bits 7-6), offsets (5-4) and match lengths
        // (3-2); bits 1-0 are reserved. Each is 0 predefined table, 1 RLE, 2 FSE table in the stream, 3 repeat the
        // previous table. The last two arguments are each type's largest symbol and largest accuracy log allowed by
        // the spec.
        int modes = seq[sp++];
        if ((modes & 3) != 0) throw new InvalidDataException("Zstandard sequence modes reserved bits are set.");
        sp += FseTable.ReadSequenceTable(ref st.LiteralLengths, modes >> 6, seq[sp..], FseTable.DefaultLiteralLengths, 35, 9);
        sp += FseTable.ReadSequenceTable(ref st.Offsets, (modes >> 4) & 3, seq[sp..], FseTable.DefaultOffsets, 31, 8);
        sp += FseTable.ReadSequenceTable(ref st.MatchLengths, (modes >> 2) & 3, seq[sp..], FseTable.DefaultMatchLengths, 52, 9);
        ExecuteSequences(seq[sp..], nbSeq, literals, ref o, st, frameStart, frameEnd, blockStart);
    }

    private static void CopyLiterals(ReadOnlySpan<byte> lits, ref Output o, long frameEnd)
    {
        if (o.Pos + (long)lits.Length > frameEnd) throw new InvalidDataException("Zstandard frame is larger than its content size.");
        o.Ensure(lits.Length);
        lits.CopyTo(o.Buf[o.Pos..]);
        o.Pos += lits.Length;
    }

    // Code-to-value tables (RFC 8878 section 3.1.1.3.2.1.1). An FSE symbol is a length "code"; the length is
    // Base[code] plus Bits[code] extra bits read raw from the stream. Match lengths start at 3, the shortest match.
    private static readonly int[] LLBase =
    {
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 32, 40, 48, 64, 128, 256, 512,
        1024, 2048, 4096, 8192, 16384, 32768, 65536,
    };
    private static readonly byte[] LLBits =
    {
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 4, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
    };
    private static readonly int[] MLBase =
    {
        3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32,
        33, 34, 35, 37, 39, 41, 43, 47, 51, 59, 67, 83, 99, 131, 259, 515, 1027, 2051, 4099, 8195, 16387, 32771, 65539,
    };
    private static readonly byte[] MLBits =
    {
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2,
        3, 3, 4, 4, 5, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
    };

    /// <summary>
    /// Decodes the interleaved FSE sequence bitstream and executes each sequence into the output (section 3.1.1.4).
    /// The three FSE decoders share one backward bitstream; the read order below (initial states LL, OF, ML; then per
    /// sequence offset, match and literal extra bits, then state updates LL, ML, OF) is fixed by the format.
    /// </summary>
    private static void ExecuteSequences(ReadOnlySpan<byte> stream, int nbSeq, ReadOnlySpan<byte> lits, ref Output o,
        FrameState st, int frameStart, long frameEnd, int blockStart)
    {
        var llT = st.LiteralLengths!;
        var ofT = st.Offsets!;
        var mlT = st.MatchLengths!;
        var br = new BackwardBits(stream);
        int llState = (int)br.Read(llT.Log);
        int ofState = (int)br.Read(ofT.Log);
        int mlState = (int)br.Read(mlT.Log);
        var rep = st.Rep;
        long r0 = rep[0], r1 = rep[1], r2 = rep[2];
        int litPos = 0;
        long blockEnd = Math.Min(frameEnd, blockStart + (long)BlockSizeLimit);

        for (int i = 0; i < nbSeq; i++)
        {
            int ofCode = ofT.Symbol[ofState];
            int mlCode = mlT.Symbol[mlState];
            int llCode = llT.Symbol[llState];
            if (ofCode > 31) throw new InvalidDataException("Invalid Zstandard offset code.");
            // Offset_Value: values above 3 are a real offset plus 3; values 1-3 select a repeat offset.
            long ofValue = (1L << ofCode) + (long)br.Read(ofCode);
            int ml = MLBase[mlCode] + (int)br.Read(MLBits[mlCode]);
            int ll = LLBase[llCode] + (int)br.Read(LLBits[llCode]);

            long offset;
            if (ofValue > 3)
            {
                offset = ofValue - 3;
                r2 = r1; r1 = r0; r0 = offset;
            }
            else
            {
                // Repeat offsets: with a non-zero literal length, 1/2/3 mean rep[0]/rep[1]/rep[2]; with no literals
                // the choice shifts by one (1 = rep[1], 2 = rep[2], 3 = rep[0] - 1), since repeating rep[0] straight
                // away would be redundant. Whichever offset is used moves to the front of the history.
                int idx = (int)ofValue - 1 + (ll == 0 ? 1 : 0);
                switch (idx)
                {
                    case 0: offset = r0; break;
                    case 1: offset = r1; r1 = r0; r0 = offset; break;
                    case 2: offset = r2; r2 = r1; r1 = r0; r0 = offset; break;
                    default:
                        offset = r0 - 1;
                        if (offset == 0) throw new InvalidDataException("Invalid Zstandard repeat offset.");
                        r2 = r1; r1 = r0; r0 = offset;
                        break;
                }
            }

            // State transition: new state = baseline from the table + NbBits fresh bits. Skipped after the last
            // sequence.
            if (i + 1 < nbSeq)
            {
                llState = llT.NewState[llState] + (int)br.Read(llT.NbBits[llState]);
                mlState = mlT.NewState[mlState] + (int)br.Read(mlT.NbBits[mlState]);
                ofState = ofT.NewState[ofState] + (int)br.Read(ofT.NbBits[ofState]);
            }

            // Execute: literals, then the match.
            if (ll > lits.Length - litPos) throw new InvalidDataException("Zstandard sequence reads past the literals.");
            if (o.Pos + (long)ll + ml > blockEnd) throw new InvalidDataException("Zstandard block decodes to too many bytes.");
            o.Ensure(ll + ml);
            var buf = o.Buf;
            lits.Slice(litPos, ll).CopyTo(buf[o.Pos..]);
            litPos += ll;
            o.Pos += ll;
            if (offset > o.Pos - frameStart) throw new InvalidDataException("Zstandard match offset is out of range.");
            CopyMatch(buf, o.Pos, (int)offset, ml);
            o.Pos += ml;
        }
        if (!br.Finished) throw new InvalidDataException("Zstandard sequence bitstream is not fully consumed.");
        rep[0] = r0; rep[1] = r1; rep[2] = r2;
        if (o.Pos + (long)(lits.Length - litPos) > blockEnd) throw new InvalidDataException("Zstandard block decodes to too many bytes.");
        CopyLiterals(lits[litPos..], ref o, frameEnd);
    }

    /// <summary>
    /// Copies an LZ77 match of <paramref name="length"/> bytes from <paramref name="offset"/> bytes back. When the
    /// offset is shorter than the length the source overlaps the destination and the copy repeats the last
    /// <paramref name="offset"/> bytes as a pattern.
    /// </summary>
    private static void CopyMatch(Span<byte> buf, int dst, int offset, int length)
    {
        int src = dst - offset;
        if (offset >= length)
        {
            buf.Slice(src, length).CopyTo(buf[dst..]);
            return;
        }
        // Overlapping copy of a repeating pattern: copy the period, then keep doubling the copied run.
        int done = 0, chunk = offset;
        while (done < length)
        {
            int c = Math.Min(chunk, length - done);
            buf.Slice(src, c).CopyTo(buf[(dst + done)..]);
            done += c;
            chunk = dst + done - src;
        }
    }

    // ------------------------------------------------------------------------------------------------ bitstreams

    /// <summary>
    /// Bitstream read from its end towards its start, as FSE and Huffman streams are. <see cref="Pos"/> counts the bits
    /// still unread; bits before the start of the stream read as zero (and are reported by <see cref="Overflowed"/>).
    /// </summary>
    private ref struct BackwardBits
    {
        private readonly ReadOnlySpan<byte> _s;
        public long Pos;

        public BackwardBits(ReadOnlySpan<byte> s)
        {
            if (s.Length == 0) throw new InvalidDataException("Empty Zstandard bitstream.");
            int lastByte = s[^1];
            if (lastByte == 0) throw new InvalidDataException("Zstandard bitstream has no end marker.");
            _s = s;
            // The encoder ends the stream with a single 1 bit followed by zero padding up to the byte boundary. The
            // highest set bit of the last byte is that marker; reading starts just below it.
            Pos = (s.Length - 1) * 8L + (31 - BitOperations.LeadingZeroCount((uint)lastByte));
        }

        public readonly bool Overflowed => Pos < 0;
        public readonly bool Finished => Pos == 0;

        /// <summary>Reads <paramref name="n"/> (0–56) bits.</summary>
        public ulong Read(int n)
        {
            if (n == 0) return 0;
            Pos -= n;
            return Extract(Pos, n);
        }

        /// <summary>Returns the next <paramref name="n"/> bits without consuming them.</summary>
        public readonly uint Peek(int n) => (uint)Extract(Pos - n, n);

        public void Skip(int n) => Pos -= n;

        private readonly ulong Extract(long start, int n)
        {
            if (start < 0)
            {
                long have = start + n;
                if (have <= 0) return 0;
                return Extract(0, (int)have) << (int)-start;
            }
            int byteIdx = (int)(start >> 3), shift = (int)(start & 7);
            ulong w;
            if (byteIdx + 8 <= _s.Length) w = BinaryPrimitives.ReadUInt64LittleEndian(_s[byteIdx..]);
            else
            {
                w = 0;
                for (int i = 0; byteIdx + i < _s.Length && i < 8; i++) w |= (ulong)_s[byteIdx + i] << (8 * i);
            }
            // Bits are numbered little-endian (bit 0 = LSB of byte 0), so the n bits just below Pos form the value
            // with the bit nearest the end of the stream as its most significant bit.
            return (w >> shift) & ((1UL << n) - 1);
        }
    }

    // ------------------------------------------------------------------------------------------------ FSE

    /// <summary>
    /// FSE (Finite State Entropy, a table-driven asymmetric numeral system coder) decoding table, RFC 8878 section
    /// 4.1. The decoder's state is an index into the table; each entry gives the symbol emitted in that state, how
    /// many bits to read next (<see cref="NbBits"/>) and the baseline those bits are added to for the next state
    /// (<see cref="NewState"/>). The table has 2^<see cref="Log"/> entries ("accuracy log").
    /// </summary>
    private sealed class FseTable
    {
        public int Log;
        public byte[] Symbol = Array.Empty<byte>();
        public byte[] NbBits = Array.Empty<byte>();
        public ushort[] NewState = Array.Empty<ushort>();

        // Predefined distributions from the spec (Default Distributions), used when a table's mode is 0. Counts sum
        // to 2^log; -1 marks a "less than 1" probability symbol that gets a single table cell.
        public static readonly FseTable DefaultLiteralLengths = Build(new short[]
        {
            4, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 2, 1, 1, 1, 1, 1, -1, -1, -1, -1,
        }, 6);

        public static readonly FseTable DefaultMatchLengths = Build(new short[]
        {
            1, 4, 3, 2, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
            1, 1, 1, 1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1, -1, -1,
        }, 6);

        public static readonly FseTable DefaultOffsets = Build(new short[]
        {
            1, 1, 1, 1, 1, 1, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1,
        }, 5);

        /// <summary>Reads (or selects) the table for one sequence symbol type; returns the bytes consumed.</summary>
        public static int ReadSequenceTable(ref FseTable? current, int mode, ReadOnlySpan<byte> src, FseTable predefined, int maxSymbol, int maxLog)
        {
            switch (mode)
            {
                case 0:
                    current = predefined;
                    return 0;
                case 1:
                    if (src.Length < 1) throw new InvalidDataException("Truncated Zstandard RLE table.");
                    if (src[0] > maxSymbol) throw new InvalidDataException("Zstandard RLE symbol is out of range.");
                    current = new FseTable { Log = 0, Symbol = new[] { src[0] }, NbBits = new byte[1], NewState = new ushort[1] };
                    return 1;
                case 2:
                {
                    Span<short> norm = stackalloc short[maxSymbol + 1];
                    int used = ReadNCount(src, norm, maxSymbol, maxLog, out int log, out int symbols);
                    current = Build(norm[..symbols], log);
                    return used;
                }
                default:
                    if (current is null) throw new InvalidDataException("Zstandard repeat table without a previous table.");
                    return 0;
            }
        }

        /// <summary>Builds a decoding table from a normalised distribution (sum = 1 &lt;&lt; log; -1 = "less than 1").</summary>
        public static FseTable Build(ReadOnlySpan<short> norm, int log)
        {
            int size = 1 << log, mask = size - 1;
            var t = new FseTable { Log = log, Symbol = new byte[size], NbBits = new byte[size], NewState = new ushort[size] };
            Span<int> next = stackalloc int[norm.Length];
            int high = size - 1;
            for (int s = 0; s < norm.Length; s++)
            {
                if (norm[s] == -1) { t.Symbol[high--] = (byte)s; next[s] = 1; }
                else next[s] = norm[s];
            }
            // Spread the other symbols over the table with this fixed odd step (coprime with the size, so every cell
            // is visited once), skipping the cells at the top already taken by "less than 1" symbols. Encoder and
            // decoder must spread identically.
            int step = (size >> 1) + (size >> 3) + 3, pos = 0;
            for (int s = 0; s < norm.Length; s++)
            {
                for (int i = 0; i < norm[s]; i++)
                {
                    t.Symbol[pos] = (byte)s;
                    do pos = (pos + step) & mask; while (pos > high);
                }
            }
            if (pos != 0) throw new InvalidDataException("Invalid Zstandard FSE distribution.");
            // For each cell, the k-th occurrence (from 0) of a symbol with count c gets the value ns = c + k
            // (c..2c-1). The next state is (ns << nb) - size + nb fresh bits, with nb chosen so this lands in
            // 0..size-1.
            for (int u = 0; u < size; u++)
            {
                int ns = next[t.Symbol[u]]++;
                int nb = log - (31 - BitOperations.LeadingZeroCount((uint)ns));
                t.NbBits[u] = (byte)nb;
                t.NewState[u] = (ushort)((ns << nb) - size);
            }
            return t;
        }

        /// <summary>Reads an FSE normalised distribution (forward bitstream); returns the bytes consumed.</summary>
        public static int ReadNCount(ReadOnlySpan<byte> src, Span<short> norm, int maxSymbol, int maxLog, out int tableLog, out int symbolCount)
        {
            norm.Clear();
            long bitPos = 0;
            int Peek(ReadOnlySpan<byte> s, long at, int n)
            {
                int v = 0;
                for (int i = 0; i < n; i++)
                {
                    long b = at + i;
                    int byteIdx = (int)(b >> 3);
                    if (byteIdx < s.Length && ((s[byteIdx] >> (int)(b & 7)) & 1) != 0) v |= 1 << i;
                }
                return v;
            }

            // Layout (section 4.1.1): 4 bits Accuracy_Log - 5, then one variable-width value per symbol,
            // little-endian bit order. Each value is count + 1 (so 0 means "less than 1"). Its width is just enough
            // for the probability still to be assigned ("remaining"); small values take one bit fewer, as in a
            // truncated binary code.
            int log = Peek(src, 0, 4) + 5;
            bitPos = 4;
            if (log > maxLog) throw new InvalidDataException("Zstandard FSE accuracy log is too large.");
            tableLog = log;
            int remaining = (1 << log) + 1, threshold = 1 << log, nbBits = log + 1;
            int charnum = 0;
            bool previous0 = false;
            while (true)
            {
                // After a zero count, 2-bit fields give how many further symbols are also zero; the value 3 means
                // "three more zeros, and another 2-bit field follows".
                if (previous0)
                {
                    int rep;
                    while ((rep = Peek(src, bitPos, 2)) == 3)
                    {
                        charnum += 3;
                        bitPos += 2;
                        if (bitPos > src.Length * 8L + 64) throw new InvalidDataException("Truncated Zstandard FSE distribution.");
                    }
                    charnum += rep;
                    bitPos += 2;
                    if (charnum > maxSymbol) break;
                }
                int max = (2 * threshold - 1) - remaining;
                int bits = Peek(src, bitPos, nbBits);
                int count;
                if ((bits & (threshold - 1)) < max)
                {
                    count = bits & (threshold - 1);
                    bitPos += nbBits - 1;
                }
                else
                {
                    count = bits & (2 * threshold - 1);
                    if (count >= threshold) count -= max;
                    bitPos += nbBits;
                }
                count--;
                remaining -= count >= 0 ? count : -count;
                norm[charnum++] = (short)count;
                previous0 = count == 0;
                if (remaining < threshold)
                {
                    if (remaining <= 1) break;
                    nbBits = (31 - BitOperations.LeadingZeroCount((uint)remaining)) + 1;
                    threshold = 1 << (nbBits - 1);
                }
                if (charnum > maxSymbol) break;
            }
            if (remaining != 1) throw new InvalidDataException("Invalid Zstandard FSE distribution.");
            long used = (bitPos + 7) >> 3;
            if (used > src.Length) throw new InvalidDataException("Truncated Zstandard FSE distribution.");
            symbolCount = charnum;
            return (int)used;
        }
    }

    // ------------------------------------------------------------------------------------------------ Huffman

    /// <summary>
    /// Huffman decoding table for literals (RFC 8878 section 4.2). A single lookup table of 2^log entries is indexed
    /// by the next log bits of the stream; each entry holds the symbol and its true code length, so one peek decodes
    /// one symbol and the reader then skips only that many bits.
    /// </summary>
    private sealed class HuffmanTable
    {
        private int _log;
        private ushort[] _entries = Array.Empty<ushort>(); // symbol | bits << 8

        /// <summary>Reads a Huffman tree description; returns the table and the bytes consumed.</summary>
        public static HuffmanTable Read(ReadOnlySpan<byte> src, out int consumed)
        {
            if (src.Length < 1) throw new InvalidDataException("Missing Zstandard Huffman tree.");
            Span<byte> w = stackalloc byte[256];
            w.Clear();
            // Huffman_Tree_Description (section 4.2.1): a header byte of 128 or more means (header - 127) weights
            // stored directly as 4-bit nibbles; otherwise the header is the byte size of an FSE-compressed weight
            // list. A symbol's weight w gives code length log + 1 - w; weight 0 means the symbol does not occur.
            int header = src[0], n;
            if (header >= 128)
            {
                n = header - 127;
                int bytes = (n + 1) / 2;
                if (1 + bytes > src.Length) throw new InvalidDataException("Truncated Zstandard Huffman tree.");
                for (int i = 0; i < n; i++) w[i] = (byte)((i & 1) == 0 ? src[1 + i / 2] >> 4 : src[1 + i / 2] & 15);
                consumed = 1 + bytes;
            }
            else
            {
                if (1 + header > src.Length) throw new InvalidDataException("Truncated Zstandard Huffman tree.");
                n = DecodeWeights(src.Slice(1, header), w);
                consumed = 1 + header;
            }

            Span<int> rankCount = stackalloc int[16];
            rankCount.Clear();
            int total = 0;
            for (int i = 0; i < n; i++)
            {
                if (w[i] > 12) throw new InvalidDataException("Invalid Zstandard Huffman weight.");
                rankCount[w[i]]++;
                total += (1 << w[i]) >> 1;
            }
            if (total == 0) throw new InvalidDataException("Invalid Zstandard Huffman tree.");
            // The last symbol's weight is not stored: it is the weight that brings the sum of 2^(w-1) up to the next
            // power of two, so the shortfall must itself be a power of two. That power of two is 2^log, log being the
            // longest code length.
            int log = (31 - BitOperations.LeadingZeroCount((uint)total)) + 1;
            if (log > 12) throw new InvalidDataException("Zstandard Huffman tree is too deep.");
            int rest = (1 << log) - total;
            int restLog = 31 - BitOperations.LeadingZeroCount((uint)rest);
            if ((1 << restLog) != rest) throw new InvalidDataException("Invalid Zstandard Huffman tree.");
            w[n] = (byte)(restLog + 1);
            rankCount[restLog + 1]++;
            int symbols = n + 1;
            if (rankCount[1] < 2 || (rankCount[1] & 1) != 0) throw new InvalidDataException("Invalid Zstandard Huffman tree.");

            // Symbols sorted by weight (then value); each takes 2^(w-1) consecutive entries, lowest weight first.
            var t = new HuffmanTable { _log = log, _entries = new ushort[1 << log] };
            Span<int> start = stackalloc int[log + 2];
            int pos = 0;
            for (int wt = 1; wt <= log; wt++) { start[wt] = pos; pos += rankCount[wt] << (wt - 1); }
            for (int s = 0; s < symbols; s++)
            {
                int wt = w[s];
                if (wt == 0) continue;
                int len = 1 << (wt - 1);
                var e = (ushort)(s | ((log + 1 - wt) << 8));
                t._entries.AsSpan(start[wt], len).Fill(e);
                start[wt] += len;
            }
            return t;
        }

        /// <summary>Decodes FSE-compressed Huffman weights (two interleaved states); returns the weight count.</summary>
        // Weights are FSE-coded with an accuracy log of at most 6. The two decoders alternate on one backward
        // bitstream until it runs out; the other decoder then emits one last weight.
        private static int DecodeWeights(ReadOnlySpan<byte> src, Span<byte> weights)
        {
            Span<short> norm = stackalloc short[256];
            int used = FseTable.ReadNCount(src, norm, 255, 6, out int log, out int symbols);
            var t = FseTable.Build(norm[..symbols], log);
            var br = new BackwardBits(src[used..]);
            int s1 = (int)br.Read(log), s2 = (int)br.Read(log);
            if (br.Overflowed) throw new InvalidDataException("Truncated Zstandard Huffman weights.");
            int n = 0;
            while (true)
            {
                if (n > 253) throw new InvalidDataException("Too many Zstandard Huffman weights.");
                weights[n++] = t.Symbol[s1];
                s1 = t.NewState[s1] + (int)br.Read(t.NbBits[s1]);
                if (br.Overflowed) { weights[n++] = t.Symbol[s2]; break; }
                if (n > 253) throw new InvalidDataException("Too many Zstandard Huffman weights.");
                weights[n++] = t.Symbol[s2];
                s2 = t.NewState[s2] + (int)br.Read(t.NbBits[s2]);
                if (br.Overflowed) { weights[n++] = t.Symbol[s1]; break; }
            }
            return n;
        }

        public void DecodeStream(ReadOnlySpan<byte> stream, Span<byte> dst)
        {
            var br = new BackwardBits(stream);
            int log = _log;
            var e = _entries;
            for (int i = 0; i < dst.Length; i++)
            {
                ushort v = e[br.Peek(log)];
                dst[i] = (byte)v;
                br.Skip(v >> 8);
            }
            if (!br.Finished) throw new InvalidDataException("Zstandard Huffman stream is not fully consumed.");
        }

        public void Decode4Streams(ReadOnlySpan<byte> src, Span<byte> dst)
        {
            if (src.Length < 10) throw new InvalidDataException("Truncated Zstandard Huffman streams.");
            // Four-stream literals start with a 6-byte jump table: compressed sizes of streams 1-3 (2 bytes each);
            // stream 4 takes the rest. Each of the first three streams regenerates ceil(total / 4) bytes, the last
            // the remainder.
            int l1 = BinaryPrimitives.ReadUInt16LittleEndian(src);
            int l2 = BinaryPrimitives.ReadUInt16LittleEndian(src[2..]);
            int l3 = BinaryPrimitives.ReadUInt16LittleEndian(src[4..]);
            int l4 = src.Length - 6 - l1 - l2 - l3;
            if (l4 < 1) throw new InvalidDataException("Invalid Zstandard Huffman jump table.");
            int seg = (dst.Length + 3) / 4;
            if (3 * seg > dst.Length) throw new InvalidDataException("Invalid Zstandard literal size for 4 streams.");
            int p = 6;
            DecodeStream(src.Slice(p, l1), dst[..seg]); p += l1;
            DecodeStream(src.Slice(p, l2), dst.Slice(seg, seg)); p += l2;
            DecodeStream(src.Slice(p, l3), dst.Slice(2 * seg, seg)); p += l3;
            DecodeStream(src.Slice(p, l4), dst[(3 * seg)..]);
        }
    }

    // ------------------------------------------------------------------------------------------------ XXH64

    // XXH64 primes. The hash runs four accumulators over 32-byte stripes, merges them, folds in the tail in 8-, 4-
    // and 1-byte steps, then mixes the result ("avalanche") so every input bit affects every output bit.
    private const ulong P1 = 0x9E3779B185EBCA87UL, P2 = 0xC2B2AE3D27D4EB4FUL, P3 = 0x165667B19E3779F9UL,
        P4 = 0x85EBCA77C2B2AE63UL, P5 = 0x27D4EB2F165667C5UL;

    private static ulong XxRound(ulong acc, ulong input) => BitOperations.RotateLeft(acc + input * P2, 31) * P1;
    private static ulong XxMerge(ulong acc, ulong v) => (acc ^ XxRound(0, v)) * P1 + P4;

    /// <summary>XXH64 with seed 0 (the Zstandard content checksum keeps its low 32 bits).</summary>
    private static ulong XxHash64(ReadOnlySpan<byte> data)
    {
        int p = 0, len = data.Length;
        ulong h;
        if (len >= 32)
        {
            ulong v1 = unchecked(P1 + P2), v2 = P2, v3 = 0, v4 = unchecked(0 - P1);
            for (; p + 32 <= len; p += 32)
            {
                v1 = XxRound(v1, BinaryPrimitives.ReadUInt64LittleEndian(data[p..]));
                v2 = XxRound(v2, BinaryPrimitives.ReadUInt64LittleEndian(data[(p + 8)..]));
                v3 = XxRound(v3, BinaryPrimitives.ReadUInt64LittleEndian(data[(p + 16)..]));
                v4 = XxRound(v4, BinaryPrimitives.ReadUInt64LittleEndian(data[(p + 24)..]));
            }
            h = BitOperations.RotateLeft(v1, 1) + BitOperations.RotateLeft(v2, 7) + BitOperations.RotateLeft(v3, 12) + BitOperations.RotateLeft(v4, 18);
            h = XxMerge(h, v1); h = XxMerge(h, v2); h = XxMerge(h, v3); h = XxMerge(h, v4);
        }
        else h = P5;
        h += (ulong)len;
        for (; p + 8 <= len; p += 8)
        {
            h ^= XxRound(0, BinaryPrimitives.ReadUInt64LittleEndian(data[p..]));
            h = BitOperations.RotateLeft(h, 27) * P1 + P4;
        }
        if (p + 4 <= len)
        {
            h ^= BinaryPrimitives.ReadUInt32LittleEndian(data[p..]) * P1;
            h = BitOperations.RotateLeft(h, 23) * P2 + P3;
            p += 4;
        }
        for (; p < len; p++)
        {
            h ^= data[p] * P5;
            h = BitOperations.RotateLeft(h, 11) * P1;
        }
        h ^= h >> 33; h *= P2; h ^= h >> 29; h *= P3; h ^= h >> 32;
        return h;
    }
}
