using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace TarazedCad.Rendering;

/// <summary>Integer hashing helpers used to derive decorrelated seeds.</summary>
internal static class HashUtil
{
    /// <summary>"lowbias32" integer finaliser (Chris Wellons) — good avalanche, cheap.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Mix(uint x)
    {
        x ^= x >> 16; x *= 0x7feb352dU;
        x ^= x >> 15; x *= 0x846ca68bU;
        x ^= x >> 16;
        return x;
    }

    /// <summary>
    /// Folds <paramref name="v"/> into <paramref name="seed"/> (in the style of boost::hash_combine, then
    /// <see cref="Mix"/>) so seeds derived from (pixel, dimension) pairs are unrelated to each other.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Combine(uint seed, uint v) => Mix(seed ^ (v * 0x9e3779b9u + 0x7f4a7c15u + (seed << 6) + (seed >> 2)));
}

/// <summary>PCG32 pseudo random generator (O'Neill). Used for path dimensions beyond the QMC budget.</summary>
internal struct Pcg32
{
    private ulong _state;
    private readonly ulong _inc;

    public Pcg32(ulong seed, ulong sequence)
    {
        // The increment must be odd; the warm-up steps move the state away from the seed so close seeds diverge.
        _state = 0; _inc = (sequence << 1) | 1u;
        NextUInt(); _state += seed; NextUInt();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint NextUInt()
    {
        // 64-bit LCG step; the output is a 32-bit xorshift of the old state rotated by its top 5 bits (PCG-XSH-RR).
        var old = _state;
        _state = old * 6364136223846793005UL + _inc;
        var xorShifted = (uint)(((old >> 18) ^ old) >> 27);
        return BitOperations.RotateRight(xorShifted, (int)(old >> 59));
    }

    /// <summary>
    /// Uniform float in [0, 1) from the top 24 bits (the float mantissa width), so 1.0 is never returned.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float NextFloat() => (NextUInt() >> 8) * (1f / 16777216f);
}

/// <summary>
/// Owen-scrambled 2D Sobol sampler with hash-based nested uniform scrambling and index shuffling
/// (Burley 2020, "Practical Hash-based Owen Scrambling"; permutation by N. Vegdahl). Each dimension pair gets its
/// own seed ("padding"), so any power-of-two prefix of the per-pixel sample indices is a stratified (0,m,2)-net.
/// </summary>
internal static class OwenSobol
{
    private static readonly uint[] Dir1 = BuildDir1();

    private static uint[] BuildDir1()
    {
        // Second Sobol dimension: primitive polynomial x + 1, m1 = 1.
        var v = new uint[32];
        v[0] = 1u << 31;
        for (int k = 1; k < 32; k++) v[k] = v[k - 1] ^ (v[k - 1] >> 1);
        return v;
    }

    /// <summary>Reverses the 32 bits: swap adjacent bits, then pairs, then nibbles, then the four bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ReverseBits(uint v)
    {
        v = ((v >> 1) & 0x55555555u) | ((v & 0x55555555u) << 1);
        v = ((v >> 2) & 0x33333333u) | ((v & 0x33333333u) << 2);
        v = ((v >> 4) & 0x0F0F0F0Fu) | ((v & 0x0F0F0F0Fu) << 4);
        return BinaryPrimitives.ReverseEndianness(v);
    }

    /// <summary>
    /// Laine–Karras style hash that only lets each bit depend on the bits below it. Applied to bit-reversed values
    /// that means each bit of the fraction is flipped based on the bits above it, which is exactly an Owen scramble.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint LaineKarras(uint x, uint seed)
    {
        x ^= x * 0x3d20adeau;
        x += seed;
        x *= (seed >> 16) | 1u;
        x ^= x * 0x05526c56u;
        x ^= x * 0x53a22864u;
        return x;
    }

    /// <summary>Nested uniform (Owen) scramble of a 32-bit fixed-point fraction.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Scramble(uint x, uint seed) => ReverseBits(LaineKarras(ReverseBits(x), seed));

    /// <summary>Returns the <paramref name="index"/>-th point of the scrambled 2D sequence identified by <paramref name="seed"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 Sample(uint index, uint seed)
    {
        // Shuffle the order first (Owen scramble of the index), so each pixel visits the points differently.
        var i = Scramble(index, seed);
        // Dimension 0 (van der Corput) is the bit reversal; scrambling it reduces to one permutation.
        var x = ReverseBits(LaineKarras(i, HashUtil.Mix(seed ^ 0xa511e9b3u)));
        // Dimension 1: XOR of the Sobol direction numbers of the index's set bits (the standard construction).
        uint y = 0;
        var dir = Dir1;
        for (var j = i; j != 0; j &= j - 1) y ^= dir[BitOperations.TrailingZeroCount(j)];
        y = Scramble(y, HashUtil.Mix(seed ^ 0x63d83595u));
        // Top 24 bits to [0, 1).
        return new Vector2((x >> 8) * (1f / 16777216f), (y >> 8) * (1f / 16777216f));
    }
}

/// <summary>
/// Per-path sample source: Owen-scrambled Sobol for the first <see cref="QmcPairs"/> dimension pairs (pixel, lens and
/// the first two bounces, where stratification matters most), PCG32 beyond that. Fully deterministic for a given
/// (pixel, sample index, seed).
/// Low-discrepancy (QMC, quasi Monte Carlo) points cover the square more evenly than random ones, so the image
/// converges faster where most of the variance is.
/// </summary>
internal struct PathSampler
{
    public const int QmcPairs = 8;
    private readonly uint _pixelSeed;
    private readonly uint _index;
    private Pcg32 _rng;

    public PathSampler(uint pixelSeed, uint index)
    {
        _pixelSeed = pixelSeed; _index = index;
        _rng = new Pcg32(((ulong)pixelSeed << 32) | index, pixelSeed ^ 0x5bd1e995u);
    }

    /// <summary>
    /// The 2D sample for dimension pair <paramref name="pair"/>: 0 = pixel jitter, 1 = lens, then for path vertex v
    /// pair 2+2v = BSDF direction and pair 3+2v = light sample. 1D samples always come from the PCG stream.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 Get2D(int pair)
    {
        if (pair < QmcPairs) return OwenSobol.Sample(_index, HashUtil.Combine(_pixelSeed, (uint)pair));
        return new Vector2(_rng.NextFloat(), _rng.NextFloat());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Get1D() => _rng.NextFloat();
}

/// <summary>Sample warping helpers.</summary>
internal static class Warp
{
    public const float Pi = MathF.PI;
    public const float InvPi = 1f / MathF.PI;

    /// <summary>Shirley–Chiu concentric square-to-disk mapping (unit disk).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 ConcentricDisk(Vector2 u)
    {
        // Map [0,1)² to [-1,1)², then send each concentric square ring to a circle of the same radius. Unlike polar
        // mapping this keeps strata compact, which preserves the Sobol stratification.
        float ox = 2f * u.X - 1f, oy = 2f * u.Y - 1f;
        if (ox == 0 && oy == 0) return Vector2.Zero;
        float r, theta;
        if (MathF.Abs(ox) > MathF.Abs(oy)) { r = ox; theta = Pi / 4f * (oy / ox); }
        else { r = oy; theta = Pi / 2f - Pi / 4f * (ox / oy); }
        return new Vector2(r * MathF.Cos(theta), r * MathF.Sin(theta));
    }

    /// <summary>Cosine-weighted direction on the +Z hemisphere (Malley's method).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 CosineHemisphere(Vector2 u)
    {
        // Malley: uniform points on the disk lifted to the hemisphere are distributed with pdf cos θ / π.
        var d = ConcentricDisk(u);
        var z = MathF.Sqrt(MathF.Max(0f, 1f - d.X * d.X - d.Y * d.Y));
        return new Vector3(d.X, d.Y, z);
    }

    /// <summary>Maps a uniform variate to the tent filter on [-1, 1] (importance-sampled pixel filter).</summary>
    /// <remarks>
    /// Inverse CDF of the tent: u below 0.5 maps to [-1, 0], above to [0, 1], densest at the centre.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Tent(float u) => u < 0.5f ? MathF.Sqrt(2f * u) - 1f : 1f - MathF.Sqrt(2f - 2f * u);

    /// <summary>Power heuristic (β = 2) MIS weight for strategy <paramref name="a"/>.</summary>
    /// <remarks>
    /// Multiple importance sampling: when two strategies (sampling the light, sampling the BSDF) can both produce a
    /// direction, each sample is weighted by a²/(a² + b²) of the two pdfs, so the strategy that is better for that
    /// direction dominates and the weights still sum to 1. An infinite <paramref name="a"/> is a Dirac strategy that
    /// the other cannot produce, so it gets the full weight.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float PowerHeuristic(float a, float b)
    {
        if (float.IsInfinity(a)) return 1f;
        a *= a; b *= b;
        return a + b > 0 ? a / (a + b) : 0f;
    }

    /// <summary>Duff et al. 2017 branchless orthonormal basis around unit <paramref name="n"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Basis(Vector3 n, out Vector3 t, out Vector3 b)
    {
        // Tangent t and bitangent b perpendicular to n and to each other, without the branch or the normalisation of
        // the classic cross-product construction; valid for every n including n.Z = -1.
        float sign = MathF.CopySign(1f, n.Z);
        float a = -1f / (sign + n.Z);
        float bb = n.X * n.Y * a;
        t = new Vector3(1f + sign * n.X * n.X * a, sign * bb, -sign * n.X);
        b = new Vector3(bb, sign + n.Y * n.Y * a, -n.Y);
    }
}

/// <summary>Piecewise-constant 2D distribution over [0,1)² (marginal in v, conditional in u), pbrt style.</summary>
/// <remarks>Used to importance sample the environment: u is the column, v the row of the table.</remarks>
internal sealed class Distribution2D
{
    private readonly int _nu, _nv;
    private readonly float[] _func;      // nv * nu
    private readonly float[] _cdf;       // nv * (nu + 1)
    private readonly float[] _rowInt;    // nv
    private readonly float[] _margCdf;   // nv + 1
    private readonly float _margInt;

    public Distribution2D(float[] func, int nu, int nv)
    {
        _nu = nu; _nv = nv; _func = func;
        _cdf = new float[nv * (nu + 1)];
        _rowInt = new float[nv];
        // Per row: running sum of the function as a CDF over u, normalised to end at 1. A row that is all zero gets a
        // uniform CDF so sampling stays well defined.
        for (int v = 0; v < nv; v++)
        {
            int o = v * (nu + 1);
            _cdf[o] = 0;
            for (int u = 0; u < nu; u++) _cdf[o + u + 1] = _cdf[o + u] + func[v * nu + u] / nu;
            var integral = _cdf[o + nu];
            _rowInt[v] = integral;
            for (int u = 1; u <= nu; u++) _cdf[o + u] = integral > 0 ? _cdf[o + u] / integral : (float)u / nu;
        }
        // Marginal CDF over rows, built from each row's integral the same way.
        _margCdf = new float[nv + 1];
        for (int v = 0; v < nv; v++) _margCdf[v + 1] = _margCdf[v] + _rowInt[v] / nv;
        _margInt = _margCdf[nv];
        for (int v = 1; v <= nv; v++) _margCdf[v] = _margInt > 0 ? _margCdf[v] / _margInt : (float)v / nv;
    }

    /// <summary>Integral of the function over the unit square.</summary>
    public float Integral => _margInt;

    /// <summary>The tables as stored (function, conditional and marginal CDFs), for the GPU tracer's copy.</summary>
    internal (int Nu, int Nv, float[] Func, float[] Cdf, float[] MarginalCdf) Tables => (_nu, _nv, _func, _cdf, _margCdf);

    private static int FindInterval(float[] cdf, int offset, int count, float u)
    {
        // Largest index i in [0, count-1] such that cdf[offset + i] <= u.
        int lo = 0, hi = count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (cdf[offset + mid] <= u) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>
    /// Draws a point with density proportional to the function: pick the row from the marginal CDF, the column from
    /// that row's CDF, then place the point linearly within the cell. <paramref name="pdf"/> is with respect to area
    /// on the unit square.
    /// </summary>
    public Vector2 Sample(Vector2 u, out float pdf)
    {
        int v = FindInterval(_margCdf, 0, _nv, u.Y);
        float dv = u.Y - _margCdf[v];
        float wv = _margCdf[v + 1] - _margCdf[v];
        if (wv > 0) dv /= wv;
        int o = v * (_nu + 1);
        int iu = FindInterval(_cdf, o, _nu, u.X);
        float du = u.X - _cdf[o + iu];
        float wu = _cdf[o + iu + 1] - _cdf[o + iu];
        if (wu > 0) du /= wu;
        pdf = _margInt > 0 ? _func[v * _nu + iu] / _margInt : 0f;
        // Clamped just below 1 so a texel lookup of the result stays inside the table.
        return new Vector2(Math.Min((iu + du) / _nu, 0.99999994f), Math.Min((v + dv) / _nv, 0.99999994f));
    }

    /// <summary>
    /// Density (w.r.t. unit-square area) with which <see cref="Sample"/> produces <paramref name="p"/>.
    /// </summary>
    public float Pdf(Vector2 p)
    {
        int iu = Math.Clamp((int)(p.X * _nu), 0, _nu - 1);
        int iv = Math.Clamp((int)(p.Y * _nv), 0, _nv - 1);
        return _margInt > 0 ? _func[iv * _nu + iu] / _margInt : 0f;
    }
}
