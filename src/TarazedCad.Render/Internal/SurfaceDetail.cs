using System.Numerics;
using System.Runtime.CompilerServices;
using TarazedCad.Imaging;
using TarazedCad.Materials;

namespace TarazedCad.Rendering;

/// <summary>Texture maps of one material (glTF metal/roughness conventions); each map is sampled with its own <see cref="ImageTexture.UvSet"/>.</summary>
internal sealed class MaterialMaps
{
    public ImageTexture? BaseColor, MetallicRoughness, Normal, Emissive;
    /// <summary>Baked ambient occlusion (red channel, data texture).</summary>
    public ImageTexture? Occlusion;
    public float NormalScale = 1, OcclusionStrength = 1;
    /// <summary>Untextured factors the maps multiply.</summary>
    public Vector3 BaseFactor, EmissionFactor;
    public float RoughnessFactor, MetallicFactor;

    public static MaterialMaps? From(PbrMaterial? m, in MaterialData d)
    {
        if (m == null || !m.HasTextures) return null;
        var occ = m.OcclusionTexture;
        if (occ is { Srgb: true }) occ = occ.With(false, occ.WrapU, occ.WrapV);   // occlusion is data, never colour
        return new MaterialMaps
        {
            BaseColor = m.BaseColorTexture, MetallicRoughness = m.MetallicRoughnessTexture, Normal = m.NormalTexture, Emissive = m.EmissiveTexture,
            Occlusion = occ,
            NormalScale = float.IsFinite(m.NormalScale) ? m.NormalScale : 1,
            OcclusionStrength = float.IsFinite(m.OcclusionStrength) ? m.OcclusionStrength : 1,
            BaseFactor = d.Base, EmissionFactor = d.Emission, RoughnessFactor = d.Roughness, MetallicFactor = d.Metallic,
        };
    }
}

/// <summary>A decal flattened into the render frame (re-centred world space).</summary>
internal readonly struct DecalSampler
{
    public readonly Vector3 Origin, RightScaled, UpScaled, Normal;
    public readonly float Depth, Front;
    public readonly ImageTexture Image;
    public readonly Vector3 Color;
    public readonly float Opacity, Roughness, Metallic, ClearCoat;

    public DecalSampler(Vector3 origin, Vector3 rightScaled, Vector3 upScaled, Vector3 normal, float depth, float front,
        ImageTexture image, Vector3 color, float opacity, float roughness, float metallic, float clearCoat)
    {
        Origin = origin; RightScaled = rightScaled; UpScaled = upScaled; Normal = normal; Depth = depth; Front = front;
        Image = image; Color = color; Opacity = opacity; Roughness = roughness; Metallic = metallic; ClearCoat = clearCoat;
    }
}

/// <summary>
/// Per-hit surface detail of a prepared scene: texture maps sampled with interpolated UVs of the set each texture names
/// (base colour, metal/roughness, tangent-space normals, emission, ambient occlusion) and projected decals. Decals blend
/// their colour and finish over the material by the artwork's alpha, so a marking is lit, shadowed and reflected like the
/// surface it sits on.
/// </summary>
internal sealed class SurfaceDetail
{
    /// <summary>Leaf-ordered UVs, 6 floats per triangle (null when no textured material has UVs).</summary>
    public float[]? Uv;
    /// <summary>
    /// Leaf-ordered second UV set (glTF TEXCOORD_1), laid out like <see cref="Uv"/>; null when no texture uses set 1.
    /// Triangles of meshes without a second set repeat the first.
    /// </summary>
    public float[]? Uv2;
    /// <summary>Leaf-ordered instance index per triangle (-1 = backdrop); null when there are no decals.</summary>
    public int[]? TriInstance;
    /// <summary>Per material index (null = untextured).</summary>
    public MaterialMaps?[] Maps = Array.Empty<MaterialMaps?>();
    /// <summary>Per instance index.</summary>
    public DecalSampler[][] Decals = Array.Empty<DecalSampler[]>();
    /// <summary>Leaf-ordered vertex colours, 12 floats (3 × RGBA) per triangle; null when no mesh has colours.</summary>
    public float[]? Colors;
    /// <summary>Per material index: alpha handling of materials that cut out or blend (null = opaque).</summary>
    public AlphaInfo?[] Alpha = Array.Empty<AlphaInfo?>();
    /// <summary>Leaf-ordered material index per triangle (set by the scene).</summary>
    public int[] TriMaterial = Array.Empty<int>();

    internal sealed record AlphaInfo(AlphaMode Mode, float Cutoff, float Factor, ImageTexture? Texture);

    /// <summary>Coverage of a triangle point for the BVH alpha test (see <see cref="Bvh.Coverage"/>).</summary>
    public float Coverage(int prim, float b1, float b2)
    {
        int mat = (uint)prim < (uint)TriMaterial.Length ? TriMaterial[prim] : -1;
        if ((uint)mat >= (uint)Alpha.Length || Alpha[mat] is not { } info) return 1f;
        float b0 = 1 - b1 - b2;
        float a = info.Factor;
        if (info.Texture != null && UvsFor(info.Texture) is { } uv)
        {
            int i = prim * 6;
            float u = uv[i] * b0 + uv[i + 2] * b1 + uv[i + 4] * b2, v = uv[i + 1] * b0 + uv[i + 3] * b1 + uv[i + 5] * b2;
            a *= info.Texture.Sample(u, v).W;
        }
        if (Colors != null)
        {
            int c = prim * 12;
            a *= Colors[c + 3] * b0 + Colors[c + 7] * b1 + Colors[c + 11] * b2;
        }
        return info.Mode == AlphaMode.Mask ? (a >= info.Cutoff ? 1f : 0f) : Math.Clamp(a, 0f, 1f);
    }

    public void Apply(int prim, int matIndex, float b0, float b1, float b2, Vector3 p, Vector3 v0, Vector3 v1, Vector3 v2,
        Vector3 ngOut, ref MaterialData m, ref Vector3 nsRaw)
    {
        if (Uv != null && (uint)matIndex < (uint)Maps.Length && Maps[matIndex] is { } maps) ApplyMaps(maps, prim, b0, b1, b2, v0, v1, v2, ref m, ref nsRaw);
        if (Colors != null)
        {
            int c = prim * 12;
            var vc = new Vector3(Colors[c], Colors[c + 1], Colors[c + 2]) * b0 + new Vector3(Colors[c + 4], Colors[c + 5], Colors[c + 6]) * b1
                   + new Vector3(Colors[c + 8], Colors[c + 9], Colors[c + 10]) * b2;
            m.Base = Vector3.Min(m.Base * Vector3.Max(vc, Vector3.Zero), Vector3.One);
            m.RefractionTint = Vector3.SquareRoot(m.Base);
        }
        if (TriInstance != null)
        {
            int inst = TriInstance[prim];
            if (inst >= 0 && inst < Decals.Length && Decals[inst].Length > 0)
            {
                var facing = nsRaw.LengthSquared() > 1e-12f ? Vector3.Normalize(nsRaw) : ngOut;
                foreach (ref readonly var d in Decals[inst].AsSpan()) ApplyDecal(in d, p, facing, ref m);
            }
        }
    }

    /// <summary>UV array a texture samples (its set; set 1 falls back to set 0 when no mesh has a second set).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float[]? UvsFor(ImageTexture tex) => tex.UvSet == 1 && Uv2 != null ? Uv2 : Uv;

    /// <summary>Corner UVs of a triangle in one set and their interpolation at (b0, b1, b2).</summary>
    private readonly struct TriUv
    {
        public readonly Vector2 T0, T1, T2, At;
        public TriUv(float[] uv, int prim, float b0, float b1, float b2)
        {
            int i = prim * 6;
            T0 = new Vector2(uv[i], uv[i + 1]); T1 = new Vector2(uv[i + 2], uv[i + 3]); T2 = new Vector2(uv[i + 4], uv[i + 5]);
            At = T0 * b0 + T1 * b1 + T2 * b2;
        }
    }

    private void ApplyMaps(MaterialMaps maps, int prim, float b0, float b1, float b2, Vector3 v0, Vector3 v1, Vector3 v2, ref MaterialData m, ref Vector3 nsRaw)
    {
        var set0 = new TriUv(Uv!, prim, b0, b1, b2);
        var set1 = Uv2 != null ? new TriUv(Uv2, prim, b0, b1, b2) : set0;
        if (maps.BaseColor is { } bc)
        {
            var t = bc.UvSet == 1 ? set1.At : set0.At;
            var c = bc.Sample(t.X, t.Y);
            m.Base = Vector3.Min(maps.BaseFactor * new Vector3(c.X, c.Y, c.Z), Vector3.One);
            m.RefractionTint = Vector3.SquareRoot(m.Base);
        }
        if (maps.MetallicRoughness is { } mr)
        {
            var t = mr.UvSet == 1 ? set1.At : set0.At;
            var c = mr.Sample(t.X, t.Y);
            m.Roughness = Math.Clamp(maps.RoughnessFactor * c.Y, 0f, 1f);
            m.Alpha = m.Roughness * m.Roughness;
            m.Metallic = Math.Clamp(maps.MetallicFactor * c.Z, 0f, 1f);
        }
        if (maps.Emissive is { } em && m.Emissive)
        {
            var t = em.UvSet == 1 ? set1.At : set0.At;
            var c = em.Sample(t.X, t.Y);
            m.Emission = maps.EmissionFactor * new Vector3(c.X, c.Y, c.Z);
        }
        if (maps.Occlusion is { } occ)
        {
            // glTF: occlusion = 1 + strength · (r − 1); consumed by the integrator as baked AO (ambient and indirect light only).
            var t = occ.UvSet == 1 ? set1.At : set0.At;
            float r = occ.Sample(t.X, t.Y).X;
            float ao = 1f + maps.OcclusionStrength * (r - 1f);
            m.Occlusion = float.IsFinite(ao) ? Math.Clamp(ao, 0f, 1f) : 1f;
        }
        if (maps.Normal is { } nm && nsRaw.LengthSquared() > 1e-12f)
        {
            // Tangent frame from the triangle's parameterisation in the normal map's own UV set:
            // X = +u, Y = image up = −v (glTF / OpenGL normal maps).
            ref readonly var uvs = ref (nm.UvSet == 1 ? ref set1 : ref set0);
            var e1 = v1 - v0; var e2 = v2 - v0;
            var d1 = uvs.T1 - uvs.T0; var d2 = uvs.T2 - uvs.T0;
            float det = d1.X * d2.Y - d2.X * d1.Y;
            if (MathF.Abs(det) < 1e-20f) return;
            float r = 1f / det;
            var dpdu = (e1 * d2.Y - e2 * d1.Y) * r;
            var dpdv = (e2 * d1.X - e1 * d2.X) * r;
            var n = Vector3.Normalize(nsRaw);
            var tan = dpdu - n * Vector3.Dot(n, dpdu);
            if (tan.LengthSquared() < 1e-20f) return;
            tan = Vector3.Normalize(tan);
            var bit = Vector3.Cross(n, tan);
            if (Vector3.Dot(bit, -dpdv) < 0) bit = -bit; // mirrored UVs
            var c = nm.Sample(uvs.At.X, uvs.At.Y);
            var tn = new Vector3((c.X * 2 - 1) * maps.NormalScale, (c.Y * 2 - 1) * maps.NormalScale, MathF.Max(c.Z * 2 - 1, 1e-3f));
            var pn = tan * tn.X + bit * tn.Y + n * tn.Z;
            if (pn.LengthSquared() > 1e-12f) nsRaw = Vector3.Normalize(pn);
        }
    }

    private static void ApplyDecal(in DecalSampler d, Vector3 p, Vector3 facing, ref MaterialData m)
    {
        if (Vector3.Dot(facing, d.Normal) < 0.2f) return;
        var q = p - d.Origin;
        float h = Vector3.Dot(q, d.Normal);
        if (h < -d.Depth || h > d.Front) return;
        float u = 0.5f + 0.5f * Vector3.Dot(q, d.RightScaled);
        float v = 0.5f - 0.5f * Vector3.Dot(q, d.UpScaled);
        if (u < 0 || u > 1 || v < 0 || v > 1) return;
        var c = d.Image.Sample(u, v);
        float a = c.W * d.Opacity;
        if (a <= 1e-3f) return;
        var col = Vector3.Min(new Vector3(c.X, c.Y, c.Z) * d.Color, Vector3.One);
        m.Base = Vector3.Lerp(m.Base, col, a);
        m.RefractionTint = Vector3.SquareRoot(m.Base);
        m.Metallic += (d.Metallic - m.Metallic) * a;
        m.Roughness += (d.Roughness - m.Roughness) * a;
        m.Alpha = m.Roughness * m.Roughness;
        m.ClearCoat += (d.ClearCoat - m.ClearCoat) * a;
        m.Transmission *= 1 - a;
        if (m.Emissive) m.Emission *= 1 - a;
    }
}
