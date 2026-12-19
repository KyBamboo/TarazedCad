using System.Numerics;
using System.Runtime.CompilerServices;
using TarazedCad.Mathematics;

namespace TarazedCad.Rendering;

/// <summary>
/// A scene lamp (glTF KHR_lights_punctual) in render space (world − scene origin, single precision; positions and
/// directions are world-space, independent of the studio's rotation).
/// <para>
/// Punctual lights are delta emitters: rays never hit them (they are invisible to the camera and in reflections), so
/// next-event estimation is their only sampling strategy and its MIS weight is 1. A point or spot light with
/// <see cref="Radius"/> &gt; 0 becomes a sphere of uniform radiance I / (πR²) sampled uniformly in the cone it subtends:
/// an unoccluded sphere above the horizon delivers exactly the point light's irradiance I / d², but casts soft shadows.
/// Cone and range attenuation are evaluated from the light's centre in both cases.
/// </para>
/// </summary>
internal readonly struct PunctualLightData
{
    public readonly PunctualLightType Type;
    /// <summary>Centre (point / spot).</summary>
    public readonly Vector3 Position;
    /// <summary>Unit direction the light travels (spot axis, directional rays).</summary>
    public readonly Vector3 Direction;
    /// <summary>Colour × intensity: radiant intensity (point / spot) or irradiance on a facing surface (directional).</summary>
    public readonly Vector3 Intensity;
    public readonly float Luminance;
    /// <summary>1 / range, or 0 for unlimited range.</summary>
    public readonly float InvRange;
    public readonly float CosOuter, CosInner, InvConeWidth;
    public readonly float Radius;

    private PunctualLightData(PunctualLightType type, Vector3 position, Vector3 direction, Vector3 intensity, float invRange,
        float cosOuter, float cosInner, float radius)
    {
        Type = type; Position = position; Direction = direction; Intensity = intensity; Luminance = Bsdf.Luminance(intensity);
        InvRange = invRange; CosOuter = cosOuter; CosInner = cosInner; Radius = radius;
        InvConeWidth = cosInner > cosOuter ? 1f / (cosInner - cosOuter) : 0f;
    }

    /// <summary>Lights beyond this count are dropped (the weakest first); every light costs a little at every shading point.</summary>
    public const int MaxLights = 256;

    /// <summary>Validated render-space lights; invalid lights (non-finite or non-positive intensity, black colour, bad geometry) are skipped.</summary>
    public static PunctualLightData[] Build(IReadOnlyList<PunctualLight>? lights, Vec3d origin)
    {
        if (lights == null || lights.Count == 0) return Array.Empty<PunctualLightData>();
        var list = new List<PunctualLightData>();
        foreach (var l in lights)
            if (l != null && TryCreate(l, origin, out var d)) list.Add(d);
        if (list.Count > MaxLights) list = list.OrderByDescending(d => d.Luminance).Take(MaxLights).ToList();
        return list.ToArray();
    }

    public static bool TryCreate(PunctualLight l, Vec3d origin, out PunctualLightData data)
    {
        data = default;
        double intensity = l.Intensity;
        if (!double.IsFinite(intensity) || !(intensity > 0)) return false;
        static float Ch(float c) => float.IsFinite(c) ? MathF.Max(0f, c) : 0f;
        var col = new Vector3(Ch(l.Color.R), Ch(l.Color.G), Ch(l.Color.B)) * (float)intensity;
        if (!(float.IsFinite(col.X) && float.IsFinite(col.Y) && float.IsFinite(col.Z))) return false;
        if (!(col.X > 0 || col.Y > 0 || col.Z > 0)) return false;

        var dir = Vector3.Zero;
        if (l.Type != PunctualLightType.Point)
        {
            var dd = l.Direction;
            if (!(double.IsFinite(dd.X) && double.IsFinite(dd.Y) && double.IsFinite(dd.Z))) return false;
            double len = dd.Length;
            if (!(len > 1e-12)) return false;
            dir = Vector3.Normalize(new Vector3((float)(dd.X / len), (float)(dd.Y / len), (float)(dd.Z / len)));
        }
        if (l.Type == PunctualLightType.Directional)
        {
            data = new PunctualLightData(PunctualLightType.Directional, Vector3.Zero, dir, col, 0f, -1f, -1f, 0f);
            return true;
        }

        var p = l.Position - origin;
        var pos = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
        if (!(float.IsFinite(pos.X) && float.IsFinite(pos.Y) && float.IsFinite(pos.Z))) return false;
        float invRange = double.IsFinite(l.Range) && l.Range > 0 ? (float)(1.0 / l.Range) : 0f;
        float radius = double.IsFinite(l.Radius) && l.Radius > 0 ? (float)l.Radius : 0f;
        float cosOuter = -1f, cosInner = -1f;
        if (l.Type == PunctualLightType.Spot)
        {
            double outer = double.IsFinite(l.OuterCone) ? Math.Clamp(l.OuterCone, 0, Math.PI) : Math.PI / 4;
            double inner = double.IsFinite(l.InnerCone) ? Math.Clamp(l.InnerCone, 0, outer) : 0;
            cosOuter = (float)Math.Cos(outer);
            cosInner = (float)Math.Cos(inner);
        }
        data = new PunctualLightData(l.Type, pos, dir, col, invRange, cosOuter, cosInner, radius);
        return true;
    }

    /// <summary>
    /// glTF range window clamp(1 − (d/range)⁴, 0, 1)² times the spot cone (smoothstep from cos(outer) to cos(inner)) for a
    /// receiver at distance <paramref name="dist"/> in direction <paramref name="fromLight"/> (unit) from the centre.
    /// The 1/d² falloff is not included.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Attenuation(Vector3 fromLight, float dist)
    {
        float a = 1f;
        if (InvRange > 0)
        {
            float r = dist * InvRange, r2 = r * r;
            float w = 1f - r2 * r2;
            if (!(w > 0)) return 0f;
            a = w * w;
        }
        if (Type == PunctualLightType.Spot)
        {
            float cd = Vector3.Dot(Direction, fromLight);
            if (!(cd > CosOuter)) return 0f;
            if (cd < CosInner)
            {
                float t = (cd - CosOuter) * InvConeWidth;
                a *= t * t * (3f - 2f * t);
            }
        }
        return a;
    }

    /// <summary>Light-selection importance at shading point <paramref name="p"/> with geometric normal <paramref name="ng"/>: approximate irradiance, 0 when the light cannot reach the point.</summary>
    public float SelectionWeight(Vector3 p, Vector3 ng)
    {
        if (Type == PunctualLightType.Directional)
        {
            float c = -Vector3.Dot(ng, Direction);
            return c > 0 ? Luminance * (c + 0.1f) : 0f;
        }
        var v = Position - p;
        float h = Vector3.Dot(ng, v);
        if (!(h + Radius > 0)) return 0f;                 // entirely below the surface's horizon
        float d2 = v.LengthSquared();
        if (!(d2 > 1e-12f)) return 0f;
        float d = MathF.Sqrt(d2);
        float att = Attenuation(-v / d, d);
        if (!(att > 0)) return 0f;
        float cosS = MathF.Max(h / d, 0f);
        return Luminance * att * (cosS + 0.1f) / MathF.Max(d2, MathF.Max(Radius * Radius, 1e-12f));
    }

    /// <summary>
    /// One light sample from <paramref name="p"/>: direction, "radiance" and pdf such that f·Le·cos θ / pdf estimates the
    /// reflected light (for delta lights pdf = 1 and Le is the irradiance at normal incidence), plus the shadow-ray length.
    /// </summary>
    public bool Sample(Vector3 p, Vector2 u, out Vector3 wi, out Vector3 Le, out float pdf, out float tMax)
    {
        if (Type == PunctualLightType.Directional)
        {
            wi = -Direction; Le = Intensity; pdf = 1f; tMax = 1e30f;
            return true;
        }
        wi = default; Le = default; pdf = 0; tMax = 0;
        var v = Position - p;
        float d2 = v.LengthSquared();
        if (!(d2 > 1e-12f)) return false;
        float d = MathF.Sqrt(d2);
        var w = v / d;
        float att = Attenuation(-w, d);
        if (!(att > 0)) return false;
        float r2 = Radius * Radius;
        if (Radius > 0 && d2 > r2 * 1.0002f)
        {
            // Uniform in the cone subtended by the sphere; 1 − cos θmax and sin θ in cancellation-free form.
            float sin2Max = r2 / d2;
            float cosMax = MathF.Sqrt(MathF.Max(0f, 1f - sin2Max));
            float omc = sin2Max / (1f + cosMax);
            float x = u.X * omc;
            float cosT = 1f - x, sinT = MathF.Sqrt(MathF.Max(0f, x * (2f - x)));
            float phi = 2f * MathF.PI * u.Y;
            Warp.Basis(w, out var t, out var b);
            wi = Vector3.Normalize(w * cosT + (t * MathF.Cos(phi) + b * MathF.Sin(phi)) * sinT);
            float dSin = d * sinT;
            float tS = d * cosT - MathF.Sqrt(MathF.Max(0f, r2 - dSin * dSin));   // nearest intersection with the sphere
            pdf = 1f / (2f * MathF.PI * omc);
            Le = Intensity * (att / (MathF.PI * r2));
            tMax = MathF.Max(tS, 0f) * (1f - 1e-3f);
            return pdf > 0 && float.IsFinite(pdf);
        }
        // A point, or a shading point inside the sphere (treated as its centre with the distance clamped to the radius).
        wi = w;
        Le = Intensity * (att / MathF.Max(d2, r2));
        pdf = 1f;
        tMax = d * (1f - 1e-3f);
        return true;
    }
}
