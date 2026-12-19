using System.Numerics;
using System.Runtime.CompilerServices;

namespace TarazedCad.Rendering;

/// <summary>What one camera path returns to the film.</summary>
internal struct SampleResult
{
    /// <summary>Radiance, premultiplied by coverage (zero for background pixels of a transparent render).</summary>
    public Vector3 L;
    /// <summary>Coverage of the sample: 1 normally, 0 for background / backdrop in transparent renders.</summary>
    public float Alpha;
    /// <summary>The camera ray hit something (geometry or a visible light) — AOVs below are valid.</summary>
    public bool Hit;
    public Vector3 Normal, Albedo, Position;
    /// <summary>Primary hit is backdrop in a transparent render with a shadow-catcher floor; the two values estimate lit radiance with and without the model.</summary>
    public bool Catcher;
    public float CatchFull, CatchRef;
}

/// <summary>
/// Unidirectional path tracer with next-event estimation on the studio's rectangular soft boxes, the sky gradient,
/// emissive meshes and the scene's punctual lamps, combined with BSDF sampling through multiple importance sampling
/// (power heuristic). One light is picked per shading point from a single discrete distribution over all of them; lamps
/// are delta emitters that BSDF sampling can never hit, so their light samples carry MIS weight 1 while the other lights
/// keep the two-strategy power heuristic with the same selection probability on both sides.
/// <para>
/// Occlusion maps (<see cref="MaterialData.Occlusion"/>) use the usual baked-AO approximation, as real-time glTF viewers
/// do: the factor scales ambient and indirect light — environment light samples, environment hits and everything the
/// BSDF-sampled continuation gathers beyond the next vertex — while direct light from soft boxes, emissive meshes and
/// lamps is left alone on both MIS strategies (so the soft-box and emitter estimators stay consistent). It is an
/// approximation: the tracer already finds occlusion by the actual geometry, so baked AO darkens crevices a second time.
/// </para>
/// </summary>
[SkipLocalsInit]
internal sealed class PathIntegrator
{
    // "No hit yet" ray length.
    private const float Far = 1e30f;
    // Mirror and glass bounces are not counted against MaxBounces but are capped separately, so a ray caught between
    // two mirrors still terminates.
    private const int MaxSpecularEvents = 16;
    // Share of the light-selection probability spread evenly over all contributing lights (see SelectionProbs).
    private const float SelectionFloor = 0.1f;

    private readonly PreparedScene _s;
    private readonly int _maxDiffuse;
    private readonly float _clamp;
    private readonly float _alphaFloor;
    private readonly bool _transparentBg, _catcher, _transparentShadows;
    private readonly float _envWeight;

    public PathIntegrator(PreparedScene scene, RenderSettings st, bool shadowCatcher)
    {
        _s = scene;
        // MaxBounces counts diffuse and glossy (non-Dirac) bounces only.
        _maxDiffuse = Math.Max(0, st.MaxBounces);
        // ClampIndirect caps the brightest channel of each indirect contribution. It is biased (loses energy) but
        // removes fireflies: rare, very bright samples from small bright lights found by indirect paths.
        _clamp = st.ClampIndirect > 0 ? (float)st.ClampIndirect : float.MaxValue;
        // Path regularisation: after the first diffuse bounce, reflection lobes (not glass) are made at least this
        // rough so caustic-like paths that hit a small light through a sharp highlight spread out instead of
        // producing fireflies.
        float rf = Math.Clamp(st.IndirectRoughnessFloor, 0f, 1f);
        _alphaFloor = rf * rf;
        _transparentBg = st.TransparentBackground;
        _catcher = shadowCatcher && st.TransparentBackground;
        _transparentShadows = st.TransparentShadows;
        // π × mean sky luminance of the upper hemisphere: the irradiance a horizontal surface gets from the sky, used
        // as the sky's importance when choosing which light to sample.
        _envWeight = MathF.PI * scene.Env.UpperMeanLuminance;
    }

    public bool UsesCatcher => _catcher;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 ClampMax(Vector3 c, float max)
    {
        float m = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        return m > max ? c * (max / m) : c;
    }

    /// <summary>
    /// Adds a contribution to the path's radiance, dropping NaN and infinite values (which would otherwise poison the
    /// pixel) and clamping indirect light to <see cref="RenderSettings.ClampIndirect"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Add(ref Vector3 L, Vector3 c, bool indirect)
    {
        if (!(float.IsFinite(c.X) && float.IsFinite(c.Y) && float.IsFinite(c.Z))) return;
        if (indirect) c = ClampMax(c, _clamp);
        L += c;
    }

    /// <summary>
    /// Per-light selection probabilities at a shading point (importance from distance, orientation and radiance, plus a
    /// uniform floor so no contributing light ever has probability zero). Returns false if no light can reach the point.
    /// </summary>
    private bool SelectionProbs(Vector3 p, Vector3 ng, Span<float> probs)
    {
        var s = _s;
        int n = s.NumLights;
        float sum = 0; int allowed = 0;
        var rects = s.Rects;
        for (int k = 0; k < rects.Length; k++)
        {
            ref readonly var rl = ref rects[k];
            // Soft box importance: roughly its power arriving at p, luminance × area × cos at the light × cos at the
            // surface over distance². The distance is floored at a quarter of the light's area so lights right next
            // to p do not take all the samples, and 0.1 is added to the surface cosine so grazing lights are not
            // ignored.
            float w = 0;
            var v = rl.Center - p;
            float d2 = v.LengthSquared();
            if (d2 > 1e-12f)
            {
                float inv = 1f / MathF.Sqrt(d2);
                float cosL = -Vector3.Dot(rl.N, v) * inv;
                if (cosL > 1e-4f)
                {
                    // h + ext > 0: some part of the rectangle lies above the tangent plane at p (ext is half its
                    // extent along ng).
                    float h = Vector3.Dot(ng, v);
                    float ext = 0.5f * (MathF.Abs(Vector3.Dot(ng, rl.Ex)) + MathF.Abs(Vector3.Dot(ng, rl.Ey)));
                    if (h + ext > 0)
                    {
                        float cosS = MathF.Max(h * inv, 0f);
                        w = s.RectLuminance[k] * rl.Area * cosL * (cosS + 0.1f) / MathF.Max(d2, 0.25f * rl.Area);
                    }
                }
            }
            probs[k] = w; if (w > 0) { sum += w; allowed++; }
        }
        if (s.EnvIndex >= 0)
        {
            // Sky importance, scaled by how much the surface faces up (Z up), never below 5 %.
            float w = _envWeight * Math.Clamp(0.55f + 0.45f * ng.Z, 0.05f, 1f);
            probs[s.EnvIndex] = w; if (w > 0) { sum += w; allowed++; }
        }
        if (s.EmissiveIndex >= 0)
        {
            // The emissive meshes act as one light: a sphere around their bounds with their total power.
            var v = s.EmissiveCentre - p;
            float d2 = MathF.Max(v.LengthSquared(), s.EmissiveRadius * s.EmissiveRadius);
            float cosS = d2 > 0 ? MathF.Max(Vector3.Dot(ng, v) / MathF.Sqrt(d2), 0f) : 1f;
            float w = s.EmissivePower * (cosS + 0.1f) / MathF.Max(d2, 1e-12f);
            probs[s.EmissiveIndex] = w; if (w > 0) { sum += w; allowed++; }
        }
        if (s.PunctualStart >= 0)
        {
            var pl = s.Punctual;
            for (int j = 0; j < pl.Length; j++)
            {
                float w = pl[j].SelectionWeight(p, ng);
                probs[s.PunctualStart + j] = w; if (w > 0) { sum += w; allowed++; }
            }
        }
        if (!(sum > 0)) { for (int k = 0; k < n; k++) probs[k] = 0; return false; }
        // Mix: 90 % proportional to the importance, 10 % shared evenly between the lights with non-zero importance.
        float a = (1f - SelectionFloor) / sum, b = SelectionFloor / allowed;
        for (int k = 0; k < n; k++) probs[k] = probs[k] > 0 ? probs[k] * a + b : 0f;
        return true;
    }

    /// <summary>
    /// Solid-angle sampling of a rectangle costs a few hundred nanoseconds; it only pays off when the shading point is close
    /// to the light (large, strongly varying subtended angle). Farther away, plain area sampling is nearly as good.
    /// The decision depends only on the shading point and the light so NEE and MIS evaluate it identically.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool UseSolidAngleSampling(in RectLight rl, Vector3 p) => (rl.Center - p).LengthSquared() < 1.5f * rl.Area;

    /// <summary>Solid-angle pdf of sampling point <paramref name="hit"/> on <paramref name="rl"/> from <paramref name="from"/>.</summary>
    private static float RectPdf(in RectLight rl, Vector3 from, Vector3 hit)
    {
        if (UseSolidAngleSampling(in rl, from))
        {
            // Uniform over the solid angle the rectangle covers: pdf = 1 / Ω.
            var sr = new SphericalRect(in rl, from);
            if (sr.SolidAngle > SphericalRect.MinSolidAngle) return (float)(1.0 / sr.SolidAngle);
        }
        // Uniform over the rectangle's area, converted to solid angle: pdf = distance² / (area · cos θ at the light).
        var dv = hit - from;
        float d2 = dv.LengthSquared();
        float cosL = -Vector3.Dot(rl.N, dv) / MathF.Sqrt(MathF.Max(d2, 1e-20f));
        return d2 / (rl.Area * MathF.Max(cosL, 1e-6f));
    }

    /// <summary>One light sample from a shading point: direction, emitted radiance, solid-angle pdf and shadow-ray length.</summary>
    private bool SampleLight(int k, Vector3 p, Vector2 u, out Vector3 wi, out Vector3 Le, out float pdf, out float tMax)
    {
        var s = _s;
        wi = default; Le = default; pdf = 0; tMax = Far;
        if (k < s.Rects.Length)
        {
            ref readonly var rl = ref s.Rects[k];
            SphericalRect sr = default;
            bool spherical = false;
            if (UseSolidAngleSampling(in rl, p)) { sr = new SphericalRect(in rl, p); spherical = sr.SolidAngle > SphericalRect.MinSolidAngle; }
            // Point on the rectangle: by solid angle when close (better for large subtended angles), else by area.
            Vector3 q = spherical ? sr.Sample(u) : rl.Corner + rl.Ex * u.X + rl.Ey * u.Y;
            var dv = q - p;
            float d2 = dv.LengthSquared();
            if (!(d2 > 1e-12f)) return false;
            float dist = MathF.Sqrt(d2);
            wi = dv / dist;
            float cosL = -Vector3.Dot(rl.N, wi);
            if (!(cosL > 1e-5f)) return false;
            pdf = spherical ? (float)(1.0 / sr.SolidAngle) : d2 / (rl.Area * cosL);
            Le = rl.Radiance;
            // Stop the shadow ray just short of the light so it is not blocked by the light itself.
            tMax = dist * (1f - 1e-3f);
            return true;
        }
        if (k == s.EnvIndex)
        {
            wi = s.Env.Sample(u, out pdf);
            Le = s.Env.Radiance(wi);
            tMax = Far;
            return pdf > 0;
        }
        if (k == s.EmissiveIndex && s.EmissiveProb != null)
        {
            // pick a triangle by emitted power, then a point on it
            var cdf = s.EmissiveCdf;
            // Binary search of the power CDF for the first entry >= u.X; the rest of u.X within that entry is reused
            // as a fresh uniform number for the point on the triangle.
            int lo = 0, hi = cdf.Length - 1;
            while (lo < hi) { int mid = (lo + hi) >> 1; if (cdf[mid] >= u.X) hi = mid; else lo = mid + 1; }
            float c0 = lo == 0 ? 0f : cdf[lo - 1], c1 = cdf[lo];
            float ux = c1 > c0 ? Math.Clamp((u.X - c0) / (c1 - c0), 0f, 0.99999994f) : 0.5f;
            int tri = s.EmissiveTris[lo];
            var vv = s.Bvh.Vertices; int vi = tri * 9;
            var a = new Vector3(vv[vi], vv[vi + 1], vv[vi + 2]);
            var b = new Vector3(vv[vi + 3], vv[vi + 4], vv[vi + 5]);
            var c = new Vector3(vv[vi + 6], vv[vi + 7], vv[vi + 8]);
            // Uniform point in the triangle: b0 = 1 - √u, b1 = v √u, b2 = the rest.
            float su = MathF.Sqrt(ux);
            float b1 = u.Y * su, b0 = 1f - su;
            var q = a * b0 + b * b1 + c * (su - b1);
            var cr = Vector3.Cross(b - a, c - a);
            float area2 = cr.Length();
            if (!(area2 > 0)) return false;
            var ng = cr / area2;
            var dv = q - p;
            float d2 = dv.LengthSquared();
            if (!(d2 > 1e-12f)) return false;
            float dist = MathF.Sqrt(d2);
            wi = dv / dist;
            float cosL = Vector3.Dot(ng, wi);             // emission is on the front (outward) side: the sample direction p→q enters the front face
            if (!(cosL < -1e-5f)) return false;
            // pdf: P(triangle) / area (area density), times distance² / cos θ at the light to convert it to solid
            // angle.
            pdf = s.EmissiveProb[tri] / (0.5f * area2) * d2 / -cosL;
            Le = s.Materials[s.TriMaterial[tri]].Emission;
            tMax = dist * (1f - 1e-3f) - s.RayEps;
            return tMax > 0;
        }
        if (s.PunctualStart >= 0 && k >= s.PunctualStart && k - s.PunctualStart < s.Punctual.Length)
            return s.Punctual[k - s.PunctualStart].Sample(p, u, out wi, out Le, out pdf, out tMax);
        return false;
    }

    /// <summary>Light index <paramref name="k"/> is a scene lamp (delta emitter: light sampling only, MIS weight 1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsPunctual(int k) => _s.PunctualStart >= 0 && k >= _s.PunctualStart;

    /// <summary>Traces one camera path and returns its radiance, coverage and first-hit feature values.</summary>
    public void Trace(Vector3 o, Vector3 d, ref PathSampler sampler, ref long rays, ref SampleResult res)
    {
        var s = _s;
        var bvh = s.Bvh;
        var verts = bvh.Vertices;
        var nrm = s.Normals;
        var rects = s.Rects;
        Span<float> probs = stackalloc float[Math.Max(1, s.NumLights)];
        probs.Clear();

        res = default;
        res.Alpha = 1f;
        // beta is the path throughput: the product of every bounce's BSDF weight (f · cos / pdf) so far, i.e. how
        // much of the light found at the next vertex reaches the camera. nd counts diffuse/glossy bounces, spec Dirac
        // ones, and vertex is the index of the current path vertex (0 = what the camera sees).
        Vector3 L = Vector3.Zero, beta = Vector3.One;
        int nd = 0, spec = 0, vertex = 0;
        // misValid: the ray was produced by BSDF sampling at a vertex that also did light sampling, so a light it
        // hits must be MIS-weighted against that light sample; prevPdf and prevP are that BSDF sample's pdf and
        // origin.
        bool misValid = false;
        float prevPdf = 0; Vector3 prevP = default;
        // Transparent shadows already deliver light through glass on the light-sampling side. dropArmed /
        // transmittedSince track a path that did a diffuse reflection and then went through glass: lights it then
        // hits are skipped, as they were counted by the shadow ray (otherwise they would be counted twice).
        bool dropArmed = false, transmittedSince = false;
        // Baked AO of the vertex that spawned the current ray. It is not yet in beta: light that ray finds directly on a
        // soft box or emitter is direct light (unaffected); sky light and everything after the next vertex is scaled by it.
        float aoPrev = 1f;

        while (true)
        {
            float tHit = Far;
            bool geo = bvh.Intersect(o, d, ref tHit, out int prim, out float b1, out float b2);
            rays++;
            int rectHit = -1;
            // Soft boxes are analytic rectangles outside the BVH. Hidden ones still light the scene but are not seen
            // directly.
            for (int k = 0; k < rects.Length; k++)
            {
                if (vertex == 0 && !rects[k].Visible) continue;
                if (rects[k].Intersect(o, d, ref tHit)) { rectHit = k; geo = false; }
            }

            // ---------------------------------------------------------------- soft box hit
            if (rectHit >= 0)
            {
                ref readonly var rl = ref rects[rectHit];
                var hp = o + d * tHit;
                if (vertex == 0)
                {
                    res.Hit = true; res.Normal = rl.N; res.Albedo = Vector3.One; res.Position = hp;
                    L += rl.Radiance;
                }
                else if (!(dropArmed && transmittedSince))
                {
                    float w = 1f;
                    // Power heuristic between the BSDF sample that found the soft box (prevPdf) and the probability
                    // that light sampling would have picked this light and this point on it.
                    if (misValid) w = Warp.PowerHeuristic(prevPdf, probs[rectHit] * RectPdf(in rl, prevP, hp));
                    // nd >= 2: light that has bounced at least twice counts as indirect (clamped).
                    Add(ref L, beta * rl.Radiance * w, nd >= 2);
                }
                break;
            }

            // ---------------------------------------------------------------- escaped to the environment
            if (!geo)
            {
                if (vertex == 0)
                {
                    if (_transparentBg) { res.Alpha = 0f; return; }
                    L = s.Env.Radiance(d);
                }
                else if (!(dropArmed && transmittedSince))
                {
                    var Le = s.Env.Radiance(d);
                    float w = 1f;
                    if (misValid && s.EnvIndex >= 0) w = Warp.PowerHeuristic(prevPdf, probs[s.EnvIndex] * s.Env.Pdf(d));
                    Add(ref L, beta * Le * (w * aoPrev), nd >= 2);
                }
                break;
            }

            // ---------------------------------------------------------------- surface hit
            int vi = prim * 9;
            var v0 = new Vector3(verts[vi], verts[vi + 1], verts[vi + 2]);
            var v1 = new Vector3(verts[vi + 3], verts[vi + 4], verts[vi + 5]);
            var v2 = new Vector3(verts[vi + 6], verts[vi + 7], verts[vi + 8]);
            // Hit point from the barycentrics. ngRaw is the geometric normal from the winding; ng is flipped to face
            // the ray.
            float b0 = 1f - b1 - b2;
            var p = v0 * b0 + v1 * b1 + v2 * b2;
            var ngRaw = Vector3.Normalize(Vector3.Cross(v1 - v0, v2 - v0));
            int matIndex = s.TriMaterial[prim];
            var shaded = s.Materials[matIndex];
            bool entering = Vector3.Dot(d, ngRaw) < 0f;
            var ng = entering ? ngRaw : -ngRaw;

            // Interpolated vertex normal (shading normal), made to agree with the geometric side and then flipped
            // like ng.
            var nsRaw = new Vector3(nrm[vi], nrm[vi + 1], nrm[vi + 2]) * b0
                      + new Vector3(nrm[vi + 3], nrm[vi + 4], nrm[vi + 5]) * b1
                      + new Vector3(nrm[vi + 6], nrm[vi + 7], nrm[vi + 8]) * b2;
            // Texture maps and decals adjust the material (and the shading normal) at this point.
            s.Detail?.Apply(prim, matIndex, b0, b1, b2, p, v0, v1, v2, ngRaw, ref shaded, ref nsRaw);
            ref readonly var m = ref shaded;
            float nl2 = nsRaw.LengthSquared();
            Vector3 ns;
            if (nl2 > 1e-12f)
            {
                ns = nsRaw / MathF.Sqrt(nl2);
                if (Vector3.Dot(ns, ngRaw) < 0f) ns = -ns;
                if (!entering) ns = -ns;
            }
            else ns = ng;

            // An interpolated normal can tilt wo below its hemisphere at silhouettes; bend it towards wo until cos θo
            // is at least 0.02, so the BSDF sees a valid direction instead of returning black.
            var wo = -d;
            float cosWo = Vector3.Dot(wo, ns);
            if (cosWo < 0.02f) ns = Vector3.Normalize(ns + wo * (0.02f - cosWo));
            // Local shading frame: tx, ty tangent, ns = +Z. The BSDF works in this frame.
            Warp.Basis(ns, out var tx, out var ty);
            var woL = new Vector3(Vector3.Dot(wo, tx), Vector3.Dot(wo, ty), Vector3.Dot(wo, ns));

            if (vertex == 0)
            {
                // The first hit fills the denoiser's guide buffers (normal, albedo, position).
                res.Hit = true; res.Normal = ns; res.Position = p;
                res.Albedo = m.Emissive ? Vector3.One : Bsdf.AovAlbedo(in m);
                if (m.IsBackdrop && _transparentBg)
                {
                    res.Alpha = 0f;
                    if (_catcher) CatcherSample(p, ng, ns, ref sampler, ref rays, ref res);
                    return;
                }
            }

            // emission (front faces only)
            if (m.Emissive && entering && !(dropArmed && transmittedSince))
            {
                float w = 1f;
                if (vertex > 0 && misValid && s.EmissiveIndex >= 0)
                {
                    // Area light pdf for this hit point converted to solid angle, as in SampleLight, for the MIS
                    // weight.
                    float d2 = (p - prevP).LengthSquared();
                    float cosL = MathF.Max(MathF.Abs(Vector3.Dot(ng, d)), 1e-6f);
                    float pdfL = probs[s.EmissiveIndex] * s.EmissiveProb![prim] / MathF.Max(s.TriangleArea(prim), 1e-20f) * d2 / cosL;
                    w = Warp.PowerHeuristic(prevPdf, pdfL);
                }
                Add(ref L, beta * m.Emission * w, vertex > 0 && nd >= 2);
            }
            // Everything gathered from here on is indirect light for the previous vertex.
            if (aoPrev < 1f)
            {
                beta *= aoPrev;
                aoPrev = 1f;
                if (!(MathF.Max(beta.X, MathF.Max(beta.Y, beta.Z)) > 0f)) break;
            }
            float ao = m.Occlusion;

            var bsdf = new Bsdf(in m, woL, entering, nd > 0 ? _alphaFloor : 0f);
            misValid = false;

            // ---------------------------------------------------------------- next-event estimation
            // Next-event estimation (NEE): connect this vertex directly to a point on a light with a shadow ray,
            // instead of waiting for the path to hit a light by chance. Skipped when the BSDF is all Dirac (no
            // direction but its own works).
            bool nee = !bsdf.AllDelta && s.NumLights > 0 && SelectionProbs(p, ng, probs);
            if (nee)
            {
                float ul = sampler.Get1D();
                var u2 = sampler.Get2D(3 + 2 * vertex);
                // Pick one light from the discrete selection distribution (walk the CDF); the light's pdf includes
                // that choice.
                float acc = 0; int k = -1, last = -1;
                for (int i = 0; i < s.NumLights; i++)
                {
                    if (probs[i] <= 0) continue;
                    last = i; acc += probs[i];
                    if (ul < acc) { k = i; break; }
                }
                if (k < 0) k = last;
                if (k >= 0 && SampleLight(k, p, u2, out var wi, out var Le, out float pdfSolid, out float tMaxS))
                {
                    // The light must be above the geometric surface and the shading hemisphere, else it cannot
                    // contribute.
                    float side = Vector3.Dot(wi, ng);
                    if (side > 1e-5f)
                    {
                        var wiL = new Vector3(Vector3.Dot(wi, tx), Vector3.Dot(wi, ty), Vector3.Dot(wi, ns));
                        if (wiL.Z > 1e-5f)
                        {
                            var f = bsdf.Eval(woL, wiL, out float pdfB);
                            if (pdfB > 0f && (f.X > 0f || f.Y > 0f || f.Z > 0f))
                            {
                                var tr = Vector3.One;
                                rays++;
                                // Shadow ray, started RayEps off the surface along ng so it does not hit the triangle
                                // it starts on.
                                if (!bvh.Occluded(p + ng * s.RayEps, wi, tMaxS, s.ShadowTransmittance != null ? s.TriMaterial : null, s.ShadowTransmittance, ref tr))
                                {
                                    // The light's pdf includes the chance of having picked it. Lamps are delta lights
                                    // that BSDF sampling can never hit, so their sample keeps the full weight.
                                    float pdfL = probs[k] * pdfSolid;
                                    float w = IsPunctual(k) ? 1f : Warp.PowerHeuristic(pdfL, pdfB);
                                    if (k == s.EnvIndex) w *= ao;     // baked AO dims ambient (sky) light only
                                    // Monte Carlo estimate of the direct light: beta · f · transmittance · Le · cos θ
                                    // · weight / pdf.
                                    Add(ref L, beta * f * tr * Le * (wiL.Z * w / pdfL), nd >= 1);
                                }
                            }
                        }
                    }
                }
            }

            // ---------------------------------------------------------------- scatter
            // Continue the path in a direction sampled from the BSDF.
            var ub = sampler.Get2D(2 + 2 * vertex);
            float uLobe = sampler.Get1D();
            if (!bsdf.Sample(woL, ub, uLobe, out var smp)) break;
            var wiW = tx * smp.Wi.X + ty * smp.Wi.Y + ns * smp.Wi.Z;
            float sideS = Vector3.Dot(wiW, ng);
            // With shading normals a sampled direction can still end up on the wrong side of the real surface; such
            // paths would leak light through the geometry, so they end here.
            if (smp.IsTransmission ? sideS >= -1e-6f : sideS <= 1e-6f) break;   // shading-normal light leak guard
            if (smp.IsDelta)
            {
                if (++spec > MaxSpecularEvents) break;
            }
            else
            {
                if (nd >= _maxDiffuse) break;
                nd++;
                dropArmed = _transparentShadows && !smp.IsTransmission;
                transmittedSince = false;
            }
            if (smp.IsTransmission && dropArmed) transmittedSince = true;
            beta *= smp.Weight;
            if (!(float.IsFinite(beta.X) && float.IsFinite(beta.Y) && float.IsFinite(beta.Z))) break;
            float bm = MathF.Max(beta.X, MathF.Max(beta.Y, beta.Z));
            if (!(bm > 1e-6f)) break;
            // A light hit by the next ray needs MIS only if light sampling here could have produced that direction
            // too: NEE ran, and the bounce is a non-Dirac reflection (NEE never samples lights below the surface).
            misValid = nee && !smp.IsDelta && !smp.IsTransmission;
            prevPdf = smp.Pdf; prevP = p;
            aoPrev = ao;

            // Russian roulette from the third vertex on: continue with probability q (the throughput's brightest
            // channel, at most 0.95) and divide survivors by q. Dim paths end early, yet on average the estimate
            // stays unbiased.
            if (vertex >= 2)
            {
                float q = MathF.Min(0.95f, bm);
                if (sampler.Get1D() >= q) break;
                beta /= q;
            }

            // Offset the next origin off the surface, to the side the ray leaves through.
            o = p + (smp.IsTransmission ? -ng : ng) * s.RayEps;
            d = wiW;
            vertex++;
        }

        res.L = L;
    }

    /// <summary>
    /// Shadow-catcher estimate for a camera ray that lands on the backdrop of a transparent render: direct light on an ideal
    /// diffuse floor with and without the model's occlusion (their ratio becomes the shadow alpha).
    /// </summary>
    private void CatcherSample(Vector3 p, Vector3 ng, Vector3 ns, ref PathSampler sampler, ref long rays, ref SampleResult res)
    {
        var s = _s;
        res.Catcher = true;
        if (s.NumLights == 0) return;
        Span<float> probs = stackalloc float[s.NumLights];
        if (!SelectionProbs(p, ng, probs)) return;
        float ul = sampler.Get1D();
        var u2 = sampler.Get2D(3);
        float acc = 0; int k = -1, last = -1;
        for (int i = 0; i < s.NumLights; i++)
        {
            if (probs[i] <= 0) continue;
            last = i; acc += probs[i];
            if (ul < acc) { k = i; break; }
        }
        if (k < 0) k = last;
        if (k < 0 || !SampleLight(k, p, u2, out var wi, out var Le, out float pdfSolid, out float tMax)) return;
        float cosS = Vector3.Dot(wi, ns);
        if (Vector3.Dot(wi, ng) <= 1e-5f || cosS <= 1e-5f) return;
        float c = Bsdf.Luminance(Le) * cosS / (probs[k] * pdfSolid);
        // The two shadow rays share one light sample: one sees the whole scene, the other ignores the model's
        // triangles (FlagInstance). Their ratio, resolved per pixel in PathTracer.BuildImage, is how much the model
        // shadows the floor.
        var origin = p + ng * s.RayEps;
        var trFull = Vector3.One; var trRef = Vector3.One;
        var triMat = s.ShadowTransmittance != null ? s.TriMaterial : null;
        rays += 2;
        if (!s.Bvh.Occluded(origin, wi, tMax, triMat, s.ShadowTransmittance, ref trFull)) res.CatchFull = c * Bsdf.Luminance(trFull);
        if (!s.Bvh.Occluded(origin, wi, tMax, null, null, ref trRef, PreparedScene.FlagInstance)) res.CatchRef = c;
    }
}
