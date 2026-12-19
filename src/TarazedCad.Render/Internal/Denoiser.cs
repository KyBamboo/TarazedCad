using System.Numerics;
using System.Runtime.CompilerServices;

namespace TarazedCad.Rendering;

/// <summary>Per-pixel first-hit features and noise estimate that steer the denoiser.</summary>
internal sealed class DenoiseGuide
{
    public int Width, Height;
    /// <summary>Mean shading normal (not normalised: shorter at silhouettes), 3 floats per pixel.</summary>
    public float[] Normal = null!;
    /// <summary>Mean albedo of the first hit, 3 floats per pixel.</summary>
    public float[] Albedo = null!;
    /// <summary>Mean first-hit position over the samples that hit (render space), 3 floats per pixel.</summary>
    public float[] Position = null!;
    /// <summary>Fraction of the pixel's samples that hit geometry, 1 float per pixel.</summary>
    public float[] Coverage = null!;
    /// <summary>Variance of the pixel's mean luminance, 1 float per pixel.</summary>
    public float[] Variance = null!;
    public Vector3 CameraPos;
    public CameraRig Camera;
}

/// <summary>
/// Edge-aware à-trous wavelet filter (Dammertz et al. 2010, with the variance-guided luminance weights of SVGF,
/// Schied et al. 2017). The B3-spline kernel is applied at dyadic step sizes; each tap is weighted by first-hit normal,
/// albedo, plane distance, coverage and a luminance term whose tolerance follows the pixel's own noise estimate, so
/// converged regions and sharp reflections are left alone while noisy areas are smoothed over large footprints.
/// </summary>
internal static class Denoiser
{
    private struct Feat
    {
        // Normalised normal, albedo, position, coverage, and Foot = world size of one pixel at the hit's distance
        // (scales the plane-distance tolerance with depth).
        public Vector3 N, A, P;
        public float Cov, Foot;
        public bool HasN;
    }

    // 1D B3-spline weights (1 4 6 4 1) / 16; the 2D kernel is their 5 x 5 outer product.
    private static readonly float[] Kernel = { 1f / 16, 1f / 4, 3f / 8, 1f / 4, 1f / 16 };

    /// <summary>
    /// Filters <paramref name="rgba"/> (premultiplied RGB + alpha, 4 floats per pixel) in place.
    /// </summary>
    /// <remarks>
    /// Each iteration spreads the 5 x 5 taps 2^it pixels apart ("à trous" = with holes), so the footprint doubles
    /// each time at the same cost: 5 iterations reach 62 pixels either side. The alpha channel is filtered along with
    /// RGB. <paramref name="lumaSigma"/> is how many standard deviations of noise a luminance difference may span and
    /// still be smoothed over.
    /// </remarks>
    public static void Filter(float[] rgba, DenoiseGuide g, int iterations, int threads, float lumaSigma = 4f)
    {
        int w = g.Width, h = g.Height, n = w * h;
        iterations = Math.Clamp(iterations, 1, 6);
        var po = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) };

        // ---- packed features
        var feat = new Feat[n];
        Parallel.For(0, h, po, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                var f = new Feat
                {
                    Cov = g.Coverage[i],
                    N = new Vector3(g.Normal[3 * i], g.Normal[3 * i + 1], g.Normal[3 * i + 2]),
                    A = new Vector3(g.Albedo[3 * i], g.Albedo[3 * i + 1], g.Albedo[3 * i + 2]),
                    P = new Vector3(g.Position[3 * i], g.Position[3 * i + 1], g.Position[3 * i + 2]),
                };
                float nl = f.N.Length();
                // A short mean normal means the pixel's samples disagreed (silhouette) or missed: treat it as having
                // no normal.
                f.HasN = nl > 0.05f;
                if (f.HasN) f.N /= nl;
                float dist = (f.P - g.CameraPos).Length();
                f.Foot = g.Camera.PixelFootprint(dist);
                feat[i] = f;
            }
        });

        var cur = new Vector4[n];
        var nxt = new Vector4[n];
        var lum = new float[n];
        var var0 = (float[])g.Variance.Clone();
        var var1 = new float[n];
        var varF = new float[n];
        Parallel.For(0, n, po, i => cur[i] = new Vector4(rgba[4 * i], rgba[4 * i + 1], rgba[4 * i + 2], rgba[4 * i + 3]));

        for (int it = 0; it < iterations; it++)
        {
            int step = 1 << it;
            // luminance and 3x3 pre-filtered variance
            Parallel.For(0, n, po, i => lum[i] = 0.2126f * cur[i].X + 0.7152f * cur[i].Y + 0.0722f * cur[i].Z);
            // The variance estimate is itself noisy, so it is blurred with a 3 x 3 kernel (weights 4 / 2 / 1) before
            // use.
            Parallel.For(0, h, po, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    float s = 0, ws = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int yy = y + dy; if ((uint)yy >= (uint)h) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx; if ((uint)xx >= (uint)w) continue;
                            float k = (dx == 0 ? 2f : 1f) * (dy == 0 ? 2f : 1f);
                            s += k * var0[yy * w + xx]; ws += k;
                        }
                    }
                    varF[y * w + x] = s / ws;
                }
            });

            Parallel.For(0, h, po, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    ref readonly var fp = ref feat[p];
                    var cp = cur[p];
                    float lp = lum[p];
                    // Luminance tolerance: lumaSigma standard deviations of this pixel's noise, plus a small absolute
                    // and relative floor so converged pixels still accept tiny differences.
                    float sigL = lumaSigma * MathF.Sqrt(MathF.Max(varF[p], 0f)) + 0.003f + 0.01f * MathF.Abs(lp);
                    float invSigL = 1f / sigL;
                    // Plane-distance tolerance: two pixel footprints. Neighbours further than that off this pixel's
                    // tangent plane are on another surface.
                    float sigD = 2f * fp.Foot + 1e-9f;
                    float invSigD = 1f / sigD;
                    var sum = Vector4.Zero; float wsum = 0, vsum = 0;
                    for (int j = -2; j <= 2; j++)
                    {
                        int yy = y + j * step; if ((uint)yy >= (uint)h) continue;
                        float kj = Kernel[j + 2];
                        for (int i = -2; i <= 2; i++)
                        {
                            int xx = x + i * step; if ((uint)xx >= (uint)w) continue;
                            int q = yy * w + xx;
                            float wgt = kj * Kernel[i + 2];
                            if (q != p)
                            {
                                // Every factor below is 1 for an identical neighbour and falls towards 0 as the
                                // features differ; a neighbour on the other side of an edge in any feature
                                // contributes (almost) nothing.
                                ref readonly var fq = ref feat[q];
                                // coverage / silhouette
                                float wc = 1f - 3f * MathF.Abs(fp.Cov - fq.Cov);
                                if (wc <= 0f) continue;
                                // normal
                                float wn;
                                if (fp.HasN && fq.HasN)
                                {
                                    float dn = MathF.Max(0f, Vector3.Dot(fp.N, fq.N));
                                    dn *= dn; dn *= dn; dn *= dn; dn *= dn; dn *= dn;   // ^32
                                    wn = dn;
                                    if (wn < 1e-3f) continue;
                                }
                                else if (!fp.HasN && !fq.HasN) wn = 1f;
                                else continue;
                                // albedo
                                var da = fp.A - fq.A;
                                float wa = FastExpNeg((MathF.Abs(da.X) + MathF.Abs(da.Y) + MathF.Abs(da.Z)) * 8f);
                                // plane distance
                                float wp = 1f;
                                if (fp.HasN && fp.Cov > 0.5f && fq.Cov > 0.5f)
                                    wp = FastExpNeg(MathF.Abs(Vector3.Dot(fp.N, fq.P - fp.P)) * invSigD);
                                // luminance, tolerance driven by the pixel's own noise level
                                float wl = FastExpNeg(MathF.Abs(lp - lum[q]) * invSigL);
                                wgt *= wc * wn * wa * wp * wl;
                                if (wgt < 1e-5f) continue;
                            }
                            sum += cur[q] * wgt; wsum += wgt; vsum += wgt * wgt * var0[q];
                        }
                    }
                    float iw = wsum > 0 ? 1f / wsum : 0f;
                    nxt[p] = wsum > 0 ? sum * iw : cp;
                    // The filtered variance follows the weighted average: Var(Σ w x / Σ w) = Σ w² Var(x) / (Σ w)²,
                    // used as the next iteration's noise estimate (as in SVGF).
                    var1[p] = vsum * iw * iw;
                }
            });
            // Ping-pong buffers: this iteration's output is the next one's input.
            (cur, nxt) = (nxt, cur);
            (var0, var1) = (var1, var0);
        }

        Parallel.For(0, n, po, i =>
        {
            var c = cur[i];
            rgba[4 * i] = c.X; rgba[4 * i + 1] = c.Y; rgba[4 * i + 2] = c.Z; rgba[4 * i + 3] = c.W;
        });
    }

    /// <summary>
    /// exp(-x) for x ≥ 0 (rational approximation: relative error &lt; 3% below x ≈ 2.3, absolute error &lt; 0.006
    /// everywhere; zero from x = 9).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float FastExpNeg(float x)
    {
        if (x >= 9f) return 0f;
        // (1 - x/4)^4-style approximations lose accuracy in the tail; use 1 / (1 + x + x²/2 + x³/6 + x⁴/24 + x⁵/120)
        float x2 = x * x;
        return 1f / (1f + x + 0.5f * x2 + 0.16666667f * x2 * x + 0.041666668f * x2 * x2 + 0.008333334f * x2 * x2 * x);
    }
}
