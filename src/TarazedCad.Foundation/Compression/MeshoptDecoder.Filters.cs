// Ported from meshoptimizer (https://github.com/zeux/meshoptimizer), src/vertexfilter.cpp (scalar code path),
// version 1.3 (commit f0a684f11ead064e176775c9b796f82a55910e92).
// meshoptimizer is distributed under the MIT License, Copyright (c) 2016-2026 Arseny Kapoulkine.
// The full license notice is in docs/notices/meshoptimizer.txt.

using System.Buffers.Binary;

namespace TarazedCad.Compression;

public static partial class MeshoptDecoder
{
    // Filters are post-decode transforms that undo a lossy re-encoding the compressor applied to make attributes
    // compress better; each works in place on the decoded bytes of one buffer view.
    private static readonly float QuatScale = 32767f / MathF.Sqrt(2f);

    /// <summary>
    /// Octahedral filter, in place: <paramref name="count"/> elements of four signed 8-bit (<paramref name="stride"/> 4)
    /// or 16-bit (8) components (x, y, 1.0 at K bits, w) become a unit vector at full precision; w is kept.
    /// </summary>
    public static void DecodeFilterOct(Span<byte> buffer, int count, int stride)
    {
        CheckFilterArguments(buffer, count, stride, stride == 4 || stride == 8, "4 or 8");
        if (stride == 4)
        {
            for (int i = 0; i < count; ++i)
            {
                Span<byte> e = buffer.Slice(i * 4, 4);
                Octahedral((sbyte)e[0], (sbyte)e[1], (sbyte)e[2], 127f, out int x, out int y, out int z);
                e[0] = (byte)x;
                e[1] = (byte)y;
                e[2] = (byte)z;
            }
        }
        else
        {
            for (int i = 0; i < count; ++i)
            {
                Span<byte> e = buffer.Slice(i * 8, 8);
                Octahedral(BinaryPrimitives.ReadInt16LittleEndian(e), BinaryPrimitives.ReadInt16LittleEndian(e.Slice(2)),
                    BinaryPrimitives.ReadInt16LittleEndian(e.Slice(4)), 32767f, out int x, out int y, out int z);
                BinaryPrimitives.WriteInt16LittleEndian(e, (short)x);
                BinaryPrimitives.WriteInt16LittleEndian(e.Slice(2), (short)y);
                BinaryPrimitives.WriteInt16LittleEndian(e.Slice(4), (short)z);
            }
        }
    }

    // Octahedral mapping: a unit vector is scaled onto the octahedron |x| + |y| + |z| = 1 and the lower half (z < 0)
    // is folded over onto the upper, so two numbers describe any direction with nearly uniform precision. Decoding
    // rebuilds z from the 1-norm, unfolds the lower half and renormalises.
    private static void Octahedral(int xi, int yi, int zi, float max, out int xf, out int yf, out int zf)
    {
        // z holds 1.0 at the same bit count as x and y; reconstruct the third component from it
        float x = xi;
        float y = yi;
        float z = zi - MathF.Abs(x) - MathF.Abs(y);

        // fixup octahedral coordinates for z < 0
        float t = z >= 0f ? 0f : z;
        x += x >= 0f ? t : -t;
        y += y >= 0f ? t : -t;

        // normalise and scale to the component range
        float l = MathF.Sqrt(x * x + y * y + z * z);
        float s = max / l;

        xf = Truncate(x * s + (x >= 0f ? 0.5f : -0.5f));
        yf = Truncate(y * s + (y >= 0f ? 0.5f : -0.5f));
        zf = Truncate(z * s + (z >= 0f ? 0.5f : -0.5f));
    }

    /// <summary>
    /// Quaternion filter, in place: <paramref name="count"/> elements of four signed 16-bit components
    /// (<paramref name="stride"/> must be 8) holding three components scaled by √2 and 1.0 at K bits with the index of
    /// the omitted largest component in its low two bits become a unit quaternion.
    /// </summary>
    public static void DecodeFilterQuat(Span<byte> buffer, int count, int stride)
    {
        CheckFilterArguments(buffer, count, stride, stride == 8, "8");
        for (int i = 0; i < count; ++i)
        {
            Span<byte> e = buffer.Slice(i * 8, 8);
            int q0 = BinaryPrimitives.ReadInt16LittleEndian(e);
            int q1 = BinaryPrimitives.ReadInt16LittleEndian(e.Slice(2));
            int q2 = BinaryPrimitives.ReadInt16LittleEndian(e.Slice(4));
            int q3 = BinaryPrimitives.ReadInt16LittleEndian(e.Slice(6));

            // "Smallest three" quaternion encoding: the largest-magnitude component is dropped (made positive, which
            // is allowed because q and -q are the same rotation) and rebuilt from the unit length; the other three
            // then lie within +/-1/sqrt(2), hence the sqrt(2) scaling.
            // recover the scale from the last component (1.0 with the bottom two bits set)
            float s = q3 | 3;

            // x/y/z are unscaled here (implied scale 1/sqrt(2) * 1/s)
            float x = q0;
            float y = q1;
            float z = q2;

            // reconstruct w as a square root, clamped to 0 against precision errors
            float ws = s * s;
            float ww = ws * 2f - x * x - y * y - z * z;
            float w = MathF.Sqrt(ww >= 0f ? ww : 0f);

            // out of fixed point (1/s), renormalise (1/sqrt(2)) and into int16 range (32767)
            float ss = QuatScale / s;

            int xf = Truncate(x * ss + (x >= 0f ? 0.5f : -0.5f));
            int yf = Truncate(y * ss + (y >= 0f ? 0.5f : -0.5f));
            int zf = Truncate(z * ss + (z >= 0f ? 0.5f : -0.5f));
            int wf = Truncate(w * ss + 0.5f);

            // the output order is a rotation selected by the omitted component's index
            int qc = q3 & 3;
            BinaryPrimitives.WriteInt16LittleEndian(e.Slice(((qc + 1) & 3) * 2), (short)xf);
            BinaryPrimitives.WriteInt16LittleEndian(e.Slice(((qc + 2) & 3) * 2), (short)yf);
            BinaryPrimitives.WriteInt16LittleEndian(e.Slice(((qc + 3) & 3) * 2), (short)zf);
            BinaryPrimitives.WriteInt16LittleEndian(e.Slice(((qc + 0) & 3) * 2), (short)wf);
        }
    }

    /// <summary>
    /// Exponential filter, in place: each little-endian 32-bit value of <paramref name="count"/> elements of
    /// <paramref name="stride"/> bytes (a multiple of 4), an 8-bit signed exponent over a 24-bit signed mantissa, becomes
    /// the IEEE single <c>m · 2^e</c>. Exact.
    /// </summary>
    public static void DecodeFilterExp(Span<byte> buffer, int count, int stride)
    {
        CheckFilterArguments(buffer, count, stride, stride % 4 == 0, "a multiple of 4");
        int n = count * (stride / 4);
        for (int i = 0; i < n; ++i)
        {
            Span<byte> e = buffer.Slice(i * 4, 4);
            uint v = BinaryPrimitives.ReadUInt32LittleEndian(e);

            // Sign-extend the low 24 bits (mantissa); the arithmetic shift of the top byte gives the signed exponent.
            int m = (int)(v << 8) >> 8;
            int exp = (int)v >> 24;

            // ldexp(m, exp) as the reference computes it: 2^exp built from its bits, times m
            float f = BitConverter.UInt32BitsToSingle((uint)(exp + 127) << 23) * m;
            BinaryPrimitives.WriteUInt32LittleEndian(e, BitConverter.SingleToUInt32Bits(f));
        }
    }

    /// <summary>
    /// Colour filter, in place: <paramref name="count"/> elements of four 8-bit (<paramref name="stride"/> 4) or
    /// 16-bit (8) components (Y, signed Co, signed Cg, alpha at K-1 bits with bit K-1 set) become unsigned normalised
    /// RGBA.
    /// </summary>
    public static void DecodeFilterColor(Span<byte> buffer, int count, int stride)
    {
        CheckFilterArguments(buffer, count, stride, stride == 4 || stride == 8, "4 or 8");
        if (stride == 4)
        {
            for (int i = 0; i < count; ++i)
            {
                Span<byte> e = buffer.Slice(i * 4, 4);
                YCoCg(e[0], (sbyte)e[1], (sbyte)e[2], e[3], 255f, out int r, out int g, out int b, out int a);
                e[0] = (byte)r;
                e[1] = (byte)g;
                e[2] = (byte)b;
                e[3] = (byte)a;
            }
        }
        else
        {
            for (int i = 0; i < count; ++i)
            {
                Span<byte> e = buffer.Slice(i * 8, 8);
                YCoCg(BinaryPrimitives.ReadUInt16LittleEndian(e), BinaryPrimitives.ReadInt16LittleEndian(e.Slice(2)),
                    BinaryPrimitives.ReadInt16LittleEndian(e.Slice(4)), BinaryPrimitives.ReadUInt16LittleEndian(e.Slice(6)),
                    65535f, out int r, out int g, out int b, out int a);
                BinaryPrimitives.WriteUInt16LittleEndian(e, (ushort)r);
                BinaryPrimitives.WriteUInt16LittleEndian(e.Slice(2), (ushort)g);
                BinaryPrimitives.WriteUInt16LittleEndian(e.Slice(4), (ushort)b);
                BinaryPrimitives.WriteUInt16LittleEndian(e.Slice(6), (ushort)a);
            }
        }
    }

    // YCoCg is a colour space with luma Y and two chroma differences, Co (orange-blue) and Cg (green-magenta). It
    // decorrelates R, G and B, which makes the per-component deltas smaller. Inverse transform:
    // R = Y + Co - Cg, G = Y + Cg, B = Y - Co - Cg.
    private static void YCoCg(int y, int co, int cg, int alpha, float max, out int rf, out int gf, out int bf, out int af)
    {
        // recover the scale (2^K - 1) from the alpha high bit
        int scale = alpha;
        scale |= scale >> 1;
        scale |= scale >> 2;
        scale |= scale >> 4;
        scale |= scale >> 8;

        int r = y + co - cg;
        int g = y + cg;
        int b = y - co - cg;

        // expand alpha by one bit to match the other components
        int a = ((alpha << 1) & scale) | (alpha & 1);

        float ss = max / scale;

        rf = Truncate(r * ss + 0.5f);
        gf = Truncate(g * ss + 0.5f);
        bf = Truncate(b * ss + 0.5f);
        af = Truncate(a * ss + 0.5f);
    }

    /// <summary>
    /// C's <c>int(float)</c> as x86-64 executes it (cvttss2si): truncation toward zero, and int.MinValue for NaN and
    /// out-of-range values, independent of the .NET runtime's conversion semantics. Only degenerate inputs (a zero
    /// vector, zero alpha) reach the out-of-range case.
    /// </summary>
    private static int Truncate(float v) => v >= -2147483648f && v < 2147483648f ? (int)v : int.MinValue;

    private static void CheckFilterArguments(Span<byte> buffer, int count, int stride, bool strideOk, string strideRule)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count), count, "count must not be negative");
        if (!strideOk || stride <= 0) throw new ArgumentOutOfRangeException(nameof(stride), stride, $"stride must be {strideRule}");
        if (buffer.Length < (long)count * stride)
            throw new ArgumentException($"buffer holds {buffer.Length} bytes, {(long)count * stride} needed", nameof(buffer));
    }
}
