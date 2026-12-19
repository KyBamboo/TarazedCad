using System.Numerics;
using System.Runtime.CompilerServices;
using TarazedCad.Imaging;
using TarazedCad.Materials;

namespace TarazedCad.Rendering;

/// <summary>Flattened, render-ready version of a <see cref="PbrMaterial"/>.</summary>
internal struct MaterialData
{
    /// <summary>
    /// Base colour in linear RGB (0..1): albedo for dielectrics, F0 (reflectance at normal incidence) for metals.
    /// </summary>
    public Vector3 Base;
    public float Metallic;
    /// <summary>Perceptual roughness (0..1).</summary>
    public float Roughness;
    /// <summary>GGX α = roughness².</summary>
    public float Alpha;
    public float Transmission;
    /// <summary>Index of refraction, clamped to 1.0001..4 (1.5 is typical glass or plastic).</summary>
    public float Ior;
    public float ClearCoat;
    public float ClearCoatAlpha;
    public Vector3 Emission;
    public bool Emissive;
    /// <summary>Colour filter applied on each refraction (√Base so a full pass through an object tints by Base).</summary>
    public Vector3 RefractionTint;
    /// <summary>Per-crossing transmittance for transparent shadow rays (zero for opaque materials).</summary>
    public Vector3 ShadowTransmittance;
    /// <summary>Surface belongs to the photo-box backdrop (background for alpha / shadow-catcher purposes).</summary>
    public bool IsBackdrop;
    /// <summary>
    /// Baked ambient occlusion at the shading point (1 = unoccluded), from an occlusion map. The integrator scales ambient
    /// (environment) and indirect light by it, never soft boxes, lamps or emitters.
    /// </summary>
    public float Occlusion;

    public readonly bool IsTransmissive => Transmission > 0 && Metallic < 1;

    /// <summary>
    /// Copies <paramref name="m"/> into render form: NaN and infinite inputs become 0, factors are clamped to 0..1
    /// and the derived values (GGX α, refraction tint, shadow transmittance) are computed once here instead of per
    /// hit.
    /// </summary>
    public static MaterialData From(PbrMaterial? m, bool isBackdrop = false)
    {
        m ??= MaterialLibrary.Default;
        static float Fin(float v) => float.IsFinite(v) ? v : 0f;
        static float C01(float v) => Math.Clamp(Fin(v), 0f, 1f);
        static Vector3 Col(ColorRgba c) => new(MathF.Max(0, Fin(c.R)), MathF.Max(0, Fin(c.G)), MathF.Max(0, Fin(c.B)));
        var d = new MaterialData
        {
            Base = Vector3.Min(Col(m.BaseColor), Vector3.One),
            Metallic = C01(m.Metallic),
            Roughness = C01(m.Roughness),
            Transmission = C01(m.Transmission),
            Ior = float.IsFinite(m.Ior) ? Math.Clamp(m.Ior, 1.0001f, 4f) : 1.5f,
            ClearCoat = C01(m.ClearCoat),
            IsBackdrop = isBackdrop,
            Occlusion = 1f,
        };
        d.Alpha = d.Roughness * d.Roughness;
        var ccr = C01(m.ClearCoatRoughness);
        d.ClearCoatAlpha = ccr * ccr;
        d.Emission = Col(m.Emission) * MathF.Max(0f, Fin(m.EmissionStrength));
        d.Emissive = d.Emission.X > 0 || d.Emission.Y > 0 || d.Emission.Z > 0;
        // A closed object is crossed twice (in and out), so tinting by √Base at each crossing gives Base overall.
        d.RefractionTint = Vector3.SquareRoot(d.Base);
        if (d.IsTransmissive)
        {
            // One interface crossing at normal incidence (a closed object is crossed twice), plus the coat.
            float f0 = Bsdf.FresnelDielectric(1f, d.Ior);
            float fcc = d.ClearCoat * Bsdf.FresnelDielectric(1f, Bsdf.CoatIor);
            d.ShadowTransmittance = d.RefractionTint * ((1 - d.Metallic) * d.Transmission * (1 - f0) * (1 - fcc));
        }
        return d;
    }
}

/// <summary>Result of sampling a <see cref="Bsdf"/>.</summary>
internal struct BsdfSample
{
    /// <summary>Incident direction in the local shading frame.</summary>
    public Vector3 Wi;
    /// <summary>f · |cos θi| / pdf (already divided by the lobe selection probability).</summary>
    public Vector3 Weight;
    /// <summary>Solid-angle pdf of the combined non-delta lobes (0 for delta samples).</summary>
    public float Pdf;
    public bool IsDelta;
    public bool IsTransmission;
}

/// <summary>
/// Directional albedo E(μ, α) of the GGX dielectric reflection lobe (IOR 1.5, height-correlated Smith), used to couple
/// the diffuse base energy-conservingly to the specular layer (Kelemen &amp; Szirmay-Kalos 2001 / Kulla &amp; Conty 2017).
/// </summary>
internal static class GgxAlbedo
{
    public const int N = 32;
    private static readonly float[] Table;
    private static readonly float[] Average;

    static GgxAlbedo()
    {
        // Worker threads must not touch this class's static fields while the type initialiser runs (they would block
        // on it and deadlock the Parallel.For), so fill local arrays and publish them afterwards.
        const int M = 512;
        var table = new float[N * N];
        var average = new float[N];
        // Monte Carlo integral of the GGX reflection lobe for each (α, μ) table entry, with M points of a Hammersley
        // set (stratified u.x, bit-reversed u.y). With visible-normal sampling the estimator of ∫ f cos dω reduces to
        // F · G2 / G1, which with height-correlated Smith is F · (1 + Λo) / (1 + Λo + Λi).
        Parallel.For(0, N, ia =>
        {
            float alpha = MathF.Max(ia / (float)(N - 1), 0f);
            float a2 = alpha * alpha;
            for (int im = 0; im < N; im++)
            {
                float mu = MathF.Max(im / (float)(N - 1), 1e-3f);
                var wo = new Vector3(MathF.Sqrt(1 - mu * mu), 0, mu);
                double sum = 0;
                // Smooth limit: the lobe is a perfect mirror, so the albedo is just the Fresnel reflectance.
                if (alpha < Bsdf.DeltaAlpha) sum = Bsdf.FresnelDielectric(mu, Bsdf.CoatIor) * M;
                else
                    for (int k = 0; k < M; k++)
                    {
                        var u = new Vector2((k + 0.5f) / M, OwenSobol.ReverseBits((uint)k) * (1f / 4294967296f));
                        var h = Bsdf.SampleVndf(wo, alpha, u);
                        var wi = 2f * Vector3.Dot(wo, h) * h - wo;
                        if (wi.Z <= 0) continue;
                        float lo = Bsdf.Lambda(wo, a2), li = Bsdf.Lambda(wi, a2);
                        sum += Bsdf.FresnelDielectric(Vector3.Dot(wo, h), Bsdf.CoatIor) * (1 + lo) / (1 + lo + li);
                    }
                table[ia * N + im] = (float)(sum / M);
            }
            // E_avg = 2 ∫ E(μ) μ dμ (trapezoid).
            double avg = 0;
            for (int im = 0; im + 1 < N; im++)
            {
                float m0 = im / (float)(N - 1), m1 = (im + 1) / (float)(N - 1);
                avg += 0.5 * (table[ia * N + im] * m0 + table[ia * N + im + 1] * m1) * (m1 - m0);
            }
            average[ia] = (float)Math.Min(0.999, 2 * avg);
        });
        Table = table;
        Average = average;
    }

    /// <summary>E(μ, α) table (row α, column μ) and its averages, for the GPU tracer's copy.</summary>
    internal static (float[] Table, float[] Average) Tables => (Table, Average);

    /// <summary>Directional albedo for cos θ = <paramref name="mu"/> and GGX α.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float E(float mu, float alpha)
    {
        // Bilinear interpolation in the 32 x 32 table: x runs over μ (cos θ), y over α.
        float x = Math.Clamp(mu, 0f, 1f) * (N - 1), y = Math.Clamp(alpha, 0f, 1f) * (N - 1);
        int x0 = Math.Min((int)x, N - 2), y0 = Math.Min((int)y, N - 2);
        float fx = x - x0, fy = y - y0;
        int i = y0 * N + x0;
        float a = Table[i] + (Table[i + 1] - Table[i]) * fx;
        float b = Table[i + N] + (Table[i + N + 1] - Table[i + N]) * fx;
        return a + (b - a) * fy;
    }

    /// <summary>Hemispherical average 2∫E(μ)μ dμ for GGX α.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Avg(float alpha)
    {
        float y = Math.Clamp(alpha, 0f, 1f) * (N - 1);
        int y0 = Math.Min((int)y, N - 2);
        float fy = y - y0;
        return Average[y0] + (Average[y0 + 1] - Average[y0]) * fy;
    }
}

/// <summary>
/// Principled-style layered BSDF evaluated in a local shading frame (+Z = normal, wo always in the upper hemisphere).
/// Lobes: clear coat (GGX, IOR 1.5) over a base mixing metal (GGX + Schlick, F0 = base colour) and dielectric
/// (GGX reflection with exact Fresnel, smooth or rough GGX refraction, and a Lambertian diffuse coupled to the specular
/// layer through its directional albedo so a white surface conserves energy exactly). Microfacet lobes use the
/// Trowbridge–Reitz distribution, height-correlated Smith masking-shadowing and visible-normal (VNDF) sampling.
/// Lobe selection is one-sample MIS with probabilities that depend only on wo, so <see cref="Eval"/> returns the
/// exact combined pdf of <see cref="Sample"/>.
/// </summary>
internal struct Bsdf
{
    public const float CoatIor = 1.5f;
    /// <summary>GGX α below which a lobe is treated as a perfect (Dirac) reflector/refractor.</summary>
    public const float DeltaAlpha = 1e-3f;

    private readonly Vector3 _base, _tint;
    private readonly float _metallic, _alpha, _ccAlpha, _cc, _eta, _atten, _transmission;
    private readonly float _diffuseScale;    // (1 - E(wo)) / (π (1 - E_avg)) times layer weights
    // Lobe selection probabilities for the current wo, normalised to sum to 1: clear coat, metal, dielectric specular
    // reflection, transmission, diffuse.
    private readonly float _pCc, _pMetal, _pSpec, _pTrans, _pDiff;

    /// <summary>True if every lobe with non-zero probability is a Dirac lobe (no light sampling possible).</summary>
    public readonly bool AllDelta;

    /// <summary>
    /// Prepares the BSDF for outgoing direction <paramref name="wo"/> (local frame, wo.Z &gt; 0).
    /// <paramref name="entering"/> selects the relative IOR for transmissive materials;
    /// <paramref name="alphaFloor"/> is the path-regularisation lower bound on the reflection lobes' GGX α
    /// (transmissive materials are never regularised so refraction stays consistent with transparent shadows).
    /// </summary>
    public Bsdf(in MaterialData m, Vector3 wo, bool entering, float alphaFloor)
    {
        bool transmissive = m.IsTransmissive;
        if (transmissive) alphaFloor = 0;
        _base = m.Base; _tint = m.RefractionTint;
        _metallic = m.Metallic;
        _alpha = MathF.Max(m.Alpha, alphaFloor);
        _ccAlpha = MathF.Max(m.ClearCoatAlpha, alphaFloor);
        _cc = m.ClearCoat;
        _transmission = transmissive ? m.Transmission : 0f;
        // Relative IOR across the interface (transmitted side over incident side): Ior when entering the object,
        // 1/Ior when leaving it. Opaque materials always see the outside-to-material ratio.
        _eta = transmissive ? (entering ? m.Ior : 1f / m.Ior) : m.Ior;
        // Each lobe's weight is its share of the energy for this wo. The coat reflects cc · F(wo) and lets the rest
        // (_atten) through to the base; the base splits into metal and dielectric by the metallic factor.
        float cosO = MathF.Max(wo.Z, 1e-6f);
        float fcc = _cc > 0 ? FresnelDielectric(cosO, CoatIor) : 0f;
        _atten = 1f - _cc * fcc;
        float dielectric = _atten * (1 - _metallic);
        // e is the directional albedo of the dielectric's specular reflection: what it reflects is not available to
        // the diffuse layer underneath.
        float e = GgxAlbedo.E(cosO, _alpha);
        float specAlbedo = transmissive ? FresnelDielectric(cosO, _eta) : e;
        float diffuseWeight = dielectric * (1 - _transmission);
        // Kelemen / Kulla-Conty coupling: f_diffuse = base · (1 - E(wo)) (1 - E(wi)) / (π (1 - E_avg)). The wo factor
        // is fixed here; Eval multiplies in the wi factor.
        _diffuseScale = transmissive && _transmission >= 1 ? 0f
            : diffuseWeight * (1 - e) / (MathF.PI * (1 - GgxAlbedo.Avg(_alpha)));
        // Sampling probabilities are proportional to each lobe's estimated albedo, so bright lobes get most samples.
        // The tint luminance used for transmission is at least 0.05, so dark glass is still sampled.
        _pCc = _cc * fcc;
        _pMetal = _metallic > 0 ? _atten * _metallic * Luminance(SchlickMetal(_base, cosO)) : 0f;
        _pSpec = dielectric * specAlbedo;
        // Rough interfaces transmit through microfacets that are not totally reflecting even when the macro-surface is
        // (inside glass beyond the critical angle), so the transmission lobe keeps a roughness-dependent minimum probability.
        float transShare = _alpha >= DeltaAlpha ? MathF.Max(1 - specAlbedo, MathF.Min(0.5f, 3f * _alpha)) : 1 - specAlbedo;
        _pTrans = transmissive ? dielectric * _transmission * transShare * MathF.Max(Luminance(_tint), 0.05f) : 0f;
        _pDiff = diffuseWeight * (1 - e) * Luminance(_base);
        float sum = _pCc + _pMetal + _pSpec + _pTrans + _pDiff;
        if (sum > 0)
        {
            float inv = 1f / sum;
            _pCc *= inv; _pMetal *= inv; _pSpec *= inv; _pTrans *= inv; _pDiff *= inv;
        }
        bool baseDelta = _alpha < DeltaAlpha;
        bool ccDelta = _ccAlpha < DeltaAlpha;
        // Dirac lobes cannot be hit by a direction chosen elsewhere (light sampling), so the integrator must rely on
        // following the BSDF sample when everything that remains is Dirac.
        AllDelta = _pDiff == 0 && (_pCc == 0 || ccDelta) && ((_pMetal == 0 && _pSpec == 0 && _pTrans == 0) || baseDelta);
    }

    /// <summary>Base-layer GGX α actually used (after regularisation).</summary>
    public readonly float Alpha => _alpha;

    /// <summary>Rec. 709 luminance of a linear RGB colour.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Luminance(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

    /// <summary>Exact unpolarised Fresnel reflectance for a dielectric with relative IOR <paramref name="eta"/> (transmitted/incident).</summary>
    public static float FresnelDielectric(float cosI, float eta)
    {
        // Fresnel equations for the parallel and perpendicular polarisations, averaged. cosI < 0 means the incident
        // direction is on the transmitted side, so the ratio is inverted. sin²θt >= 1 is total internal reflection.
        cosI = Math.Clamp(cosI, -1f, 1f);
        if (cosI < 0) { eta = 1f / eta; cosI = -cosI; }
        if (MathF.Abs(eta - 1f) < 1e-6f) return 0f;
        float sin2T = (1 - cosI * cosI) / (eta * eta);
        if (sin2T >= 1) return 1f;
        float cosT = MathF.Sqrt(1 - sin2T);
        float rPar = (eta * cosI - cosT) / (eta * cosI + cosT);
        float rPerp = (cosI - eta * cosT) / (cosI + eta * cosT);
        return 0.5f * (rPar * rPar + rPerp * rPerp);
    }

    /// <summary>Schlick's approximation F0 + (1 - F0)(1 - cos θ)⁵, per colour channel (metals).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 SchlickMetal(Vector3 f0, float cos)
    {
        float m = Math.Clamp(1 - cos, 0f, 1f);
        float m2 = m * m;
        return f0 + (Vector3.One - f0) * (m2 * m2 * m);
    }

    /// <summary>
    /// GGX (Trowbridge–Reitz) normal distribution D(h) = α² / (π ((n·h)² (α² - 1) + 1)²), where a2 = α²: the density
    /// of microfacets facing direction h, per unit solid angle and projected area.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GgxD(Vector3 h, float a2)
    {
        float c2 = h.Z * h.Z;
        float d = c2 * (a2 - 1) + 1;
        return a2 / (MathF.PI * d * d);
    }

    /// <summary>Smith Λ for GGX.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Lambda(Vector3 w, float a2)
    {
        // Λ(w) = (-1 + √(1 + α² tan² θ)) / 2. Straight overhead there is no masking (0); at grazing angles Λ becomes
        // huge so the masking term 1 / (1 + Λ) goes to 0.
        float c2 = w.Z * w.Z;
        if (c2 >= 1f) return 0f;
        if (c2 <= 1e-12f) return 1e6f;
        float t2 = (1 - c2) / c2;
        return 0.5f * (-1f + MathF.Sqrt(1f + a2 * t2));
    }

    /// <summary>Heitz 2018 visible-normal sampling for isotropic GGX (wo in the upper hemisphere).</summary>
    public static Vector3 SampleVndf(Vector3 wo, float alpha, Vector2 u)
    {
        // Stretch wo so the rough surface becomes a unit hemisphere, sample a point on the disk it projects to (the
        // upper half shrunk by s to match that projection), lift the point onto the hemisphere and unstretch it: the
        // result is a microfacet normal drawn in proportion to how much of it wo sees.
        var vh = Vector3.Normalize(new Vector3(alpha * wo.X, alpha * wo.Y, wo.Z));
        float lensq = vh.X * vh.X + vh.Y * vh.Y;
        var t1v = lensq > 1e-12f ? new Vector3(-vh.Y, vh.X, 0) / MathF.Sqrt(lensq) : new Vector3(1, 0, 0);
        var t2v = Vector3.Cross(vh, t1v);
        float r = MathF.Sqrt(u.X), phi = 2f * MathF.PI * u.Y;
        float t1 = r * MathF.Cos(phi), t2 = r * MathF.Sin(phi);
        float s = 0.5f * (1f + vh.Z);
        t2 = (1 - s) * MathF.Sqrt(MathF.Max(0, 1 - t1 * t1)) + s * t2;
        var nh = t1 * t1v + t2 * t2v + MathF.Sqrt(MathF.Max(0f, 1 - t1 * t1 - t2 * t2)) * vh;
        return Vector3.Normalize(new Vector3(alpha * nh.X, alpha * nh.Y, MathF.Max(1e-6f, nh.Z)));
    }

    /// <summary>Mirror reflection of <paramref name="wo"/> about the normal <paramref name="h"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 Reflect(Vector3 wo, Vector3 h) => 2f * Vector3.Dot(wo, h) * h - wo;

    /// <summary>
    /// Snell refraction of <paramref name="wo"/> through a surface with normal <paramref name="n"/> and relative IOR
    /// <paramref name="eta"/>. Returns false for total internal reflection.
    /// </summary>
    private static bool Refract(Vector3 wo, Vector3 n, float eta, out Vector3 wt)
    {
        float cosI = Vector3.Dot(n, wo);
        float sin2T = MathF.Max(0, 1 - cosI * cosI) / (eta * eta);
        if (sin2T >= 1f) { wt = default; return false; }
        float cosT = MathF.Sqrt(1 - sin2T);
        wt = -wo / eta + (cosI / eta - cosT) * n;
        return true;
    }

    /// <summary>GGX reflection value (without Fresnel) and its VNDF solid-angle pdf.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GgxReflection(Vector3 wo, Vector3 wi, Vector3 h, float alpha, out float pdf)
    {
        // f = D · G2 / (4 cos θo cos θi) with height-correlated G2 = 1 / (1 + Λo + Λi). The VNDF pdf of h times the
        // reflection Jacobian 1 / (4 wo·h) gives the direction pdf D · G1(wo) / (4 cos θo), G1 = 1 / (1 + Λo).
        float a2 = alpha * alpha;
        float d = GgxD(h, a2);
        float lo = Lambda(wo, a2), li = Lambda(wi, a2);
        pdf = d / (4f * wo.Z * (1 + lo));
        return d / ((1 + lo + li) * 4f * wo.Z * wi.Z);
    }

    /// <summary>Evaluates f(wo, wi) of all non-Dirac lobes and their combined sampling pdf.</summary>
    public readonly Vector3 Eval(Vector3 wo, Vector3 wi, out float pdf)
    {
        // f is the sum of all non-Dirac lobes, and pdf the probability-weighted sum of their pdfs. Because Sample
        // picks a lobe with exactly those probabilities, this is the true density of Sample's output (one-sample
        // MIS).
        pdf = 0;
        var f = Vector3.Zero;
        if (wo.Z <= 0) return f;
        if (wi.Z > 0)
        {
            // Reflection: both directions on the normal's side; the microfacet normal is the half vector.
            var hv = wo + wi;
            float hl = hv.Length();
            if (hl < 1e-8f) return f;
            var h = hv / hl;
            float oh = Vector3.Dot(wo, h);
            if (_pCc > 0 && _ccAlpha >= DeltaAlpha)
            {
                float v = GgxReflection(wo, wi, h, _ccAlpha, out var p);
                f += new Vector3(v * _cc * FresnelDielectric(oh, CoatIor));
                pdf += _pCc * p;
            }
            if (_alpha >= DeltaAlpha && (_pMetal > 0 || _pSpec > 0))
            {
                float v = GgxReflection(wo, wi, h, _alpha, out var p);
                if (_pMetal > 0) { f += SchlickMetal(_base, oh) * (v * _metallic * _atten); pdf += _pMetal * p; }
                if (_pSpec > 0)
                {
                    f += new Vector3(v * FresnelDielectric(oh, _eta) * (1 - _metallic) * _atten);
                    pdf += _pSpec * p;
                }
            }
            if (_pDiff > 0)
            {
                f += _base * (_diffuseScale * (1 - GgxAlbedo.E(wi.Z, _alpha)));
                pdf += _pDiff * wi.Z * Warp.InvPi;
            }
        }
        else if (wi.Z < 0 && _pTrans > 0 && _alpha >= DeltaAlpha)
        {
            // Rough transmission (Walter et al. 2007): wi is below the surface. The generalised half vector wo + η·wi
            // is the microfacet normal that refracts one into the other; the microfacet must face wo and have wi on
            // its far side.
            float eta = _eta;
            var hv = wo + wi * eta;
            float hl = hv.Length();
            if (hl < 1e-8f) return f;
            var h = hv / hl;
            if (h.Z < 0) h = -h;
            float oh = Vector3.Dot(wo, h), ih = Vector3.Dot(wi, h);
            if (oh <= 0 || ih >= 0) return f;
            float a2 = _alpha * _alpha;
            float d = GgxD(h, a2);
            float lo = Lambda(wo, a2), li = Lambda(wi, a2);
            float fr = FresnelDielectric(oh, eta);
            float denomSqrt = ih + oh / eta;
            float denom = denomSqrt * denomSqrt;
            // Radiance (not importance) transport: the 1/η² factor accounts for solid-angle compression.
            float ft = d * (1 - fr) / (1 + lo + li) * MathF.Abs(ih * oh / (denom * wi.Z * wo.Z)) / (eta * eta);
            f += _tint * (ft * (1 - _metallic) * _transmission * _atten);
            // Half-vector pdf converted to a direction pdf by the refraction Jacobian |wi·h| / (wi·h + wo·h / η)².
            float pdfH = d * oh / (wo.Z * (1 + lo));
            pdf += _pTrans * pdfH * MathF.Abs(ih) / denom;
        }
        return f;
    }

    /// <summary>Samples an incident direction. Returns false if the sample was absorbed / invalid.</summary>
    /// <remarks>
    /// <paramref name="uLobe"/> picks the lobe, <paramref name="u"/> the direction within it. A Dirac lobe returns
    /// its weight directly (the cosine and the delta pdf cancel). A rough lobe only chooses the direction; the weight
    /// then comes from <see cref="Eval"/> over all lobes, which keeps Sample and Eval consistent for MIS.
    /// </remarks>
    public readonly bool Sample(Vector3 wo, Vector2 u, float uLobe, out BsdfSample s)
    {
        s = default;
        if (wo.Z <= 0) return false;
        float c0 = _pCc, c1 = c0 + _pMetal, c2 = c1 + _pSpec, c3 = c2 + _pTrans;
        float total = c3 + _pDiff;
        if (total <= 0) return false;
        uLobe *= total;

        if (uLobe < c0)
        {
            if (_ccAlpha < DeltaAlpha)
            {
                // Perfect mirror: reflect about the shading normal (+Z). The weight is the coat's reflectance divided
                // by the probability of having picked the coat lobe.
                s.Wi = new Vector3(-wo.X, -wo.Y, wo.Z);
                s.Weight = new Vector3(_cc * FresnelDielectric(wo.Z, CoatIor) / _pCc);
                s.IsDelta = true;
                return true;
            }
            s.Wi = Reflect(wo, SampleVndf(wo, _ccAlpha, u));
            if (s.Wi.Z <= 0) return false;
        }
        else if (uLobe < c2)
        {
            if (_alpha < DeltaAlpha)
            {
                s.Wi = new Vector3(-wo.X, -wo.Y, wo.Z);
                s.Weight = uLobe < c1
                    ? SchlickMetal(_base, wo.Z) * (_metallic * _atten / _pMetal)
                    : new Vector3(FresnelDielectric(wo.Z, _eta) * (1 - _metallic) * _atten / _pSpec);
                s.IsDelta = true;
                return true;
            }
            s.Wi = Reflect(wo, SampleVndf(wo, _alpha, u));
            if (s.Wi.Z <= 0) return false;
        }
        else if (uLobe < c3)
        {
            if (_alpha < DeltaAlpha)
            {
                if (!Refract(wo, Vector3.UnitZ, _eta, out var wt)) return false;
                float fr = FresnelDielectric(wo.Z, _eta);
                s.Wi = wt;
                // Divided by η² because radiance is concentrated or spread out as the beam's solid angle changes on
                // refraction.
                s.Weight = _tint * ((1 - fr) * (1 - _metallic) * _transmission * _atten / (_eta * _eta) / _pTrans);
                s.IsDelta = true;
                s.IsTransmission = true;
                return true;
            }
            // Sample a microfacet normal and refract through it; total internal reflection at that facet loses the
            // sample.
            var h = SampleVndf(wo, _alpha, u);
            if (!Refract(wo, h, _eta, out var wi) || wi.Z >= 0) return false;
            s.Wi = wi;
            s.IsTransmission = true;
        }
        else
        {
            s.Wi = Warp.CosineHemisphere(u);
            if (s.Wi.Z <= 0) return false;
        }

        var f = Eval(wo, s.Wi, out var pdf);
        if (!(pdf > 0)) return false;
        s.Pdf = pdf;
        s.Weight = f * (MathF.Abs(s.Wi.Z) / pdf);
        return float.IsFinite(s.Weight.X) && float.IsFinite(s.Weight.Y) && float.IsFinite(s.Weight.Z);
    }

    /// <summary>Weight of a perfect-specular continuation used to propagate the albedo AOV through mirrors and glass.</summary>
    public readonly Vector3 DeltaAovTint(bool transmission) => transmission ? _tint : Vector3.Lerp(Vector3.One, _base, _metallic);

    /// <summary>Approximate albedo for the denoiser's albedo AOV.</summary>
    public static Vector3 AovAlbedo(in MaterialData m)
    {
        var dielectric = Vector3.Lerp(m.Base, m.RefractionTint, m.Transmission);
        return Vector3.Lerp(dielectric, m.Base, m.Metallic);
    }
}
