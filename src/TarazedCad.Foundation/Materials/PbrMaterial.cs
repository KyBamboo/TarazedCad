using System.Text.Json.Serialization;
using TarazedCad.Imaging;

namespace TarazedCad.Materials;

/// <summary>
/// Physically based appearance shared by the viewport and the path tracer
/// (metal/roughness model with transmission and clear coat, similar to Blender's Principled BSDF).
/// </summary>
public sealed class PbrMaterial
{
    public string Name { get; set; } = "Default";
    /// <summary>Linear base colour (albedo for dielectrics, F0 tint for metals).</summary>
    public ColorRgba BaseColor { get; set; } = new(0.6f, 0.6f, 0.62f);
    /// <summary>0 = dielectric (plastic, paint), 1 = metal; values in between are for blending only.</summary>
    public float Metallic { get; set; }
    /// <summary>Perceptual roughness 0 (mirror) .. 1 (fully diffuse-looking).</summary>
    public float Roughness { get; set; } = 0.45f;
    /// <summary>0 = opaque, 1 = fully transmissive (glass, clear plastic).</summary>
    public float Transmission { get; set; }
    /// <summary>
    /// Index of refraction for dielectrics (1.5 ≈ glass and most plastics); sets reflectance and refraction.
    /// </summary>
    public float Ior { get; set; } = 1.5f;
    /// <summary>Strength 0..1 of a thin glossy layer on top of the base (car paint, lacquer).</summary>
    public float ClearCoat { get; set; }
    public float ClearCoatRoughness { get; set; } = 0.05f;
    /// <summary>Linear emitted radiance (W/sr/m² scaled), black = none.</summary>
    public ColorRgba Emission { get; set; } = ColorRgba.Black;
    public float EmissionStrength { get; set; } = 1f;
    /// <summary>Category for the library browser (Metal, Plastic, Glass, ...).</summary>
    public string Category { get; set; } = "Generic";

    // ---- texture maps (glTF metal/roughness conventions); sampled with the mesh's UVs ----

    /// <summary>Multiplies <see cref="BaseColor"/> (rgb) and supplies alpha.</summary>
    [JsonIgnore] public ImageTexture? BaseColorTexture { get; set; }
    /// <summary>Green = roughness, blue = metallic; multiplies <see cref="Roughness"/> and <see cref="Metallic"/>.</summary>
    [JsonIgnore] public ImageTexture? MetallicRoughnessTexture { get; set; }
    /// <summary>Tangent-space normal map (OpenGL / glTF convention, +Y up).</summary>
    [JsonIgnore] public ImageTexture? NormalTexture { get; set; }
    public float NormalScale { get; set; } = 1f;
    /// <summary>Multiplies <see cref="Emission"/>.</summary>
    [JsonIgnore] public ImageTexture? EmissiveTexture { get; set; }
    /// <summary>
    /// Baked ambient occlusion (red channel, glTF occlusionTexture): dims ambient and indirect light by
    /// 1 + strength·(occlusion − 1); direct light from lamps and soft boxes is unaffected.
    /// </summary>
    [JsonIgnore] public ImageTexture? OcclusionTexture { get; set; }
    public float OcclusionStrength { get; set; } = 1f;

    /// <summary>How the base colour's alpha (factor × texture × vertex colour) is used (glTF alphaMode).</summary>
    public AlphaMode AlphaMode { get; set; } = AlphaMode.Opaque;
    /// <summary>Coverage below this is cut out in <see cref="AlphaMode.Mask"/> mode.</summary>
    public float AlphaCutoff { get; set; } = 0.5f;

    [JsonIgnore] public bool HasTextures => BaseColorTexture != null || MetallicRoughnessTexture != null || NormalTexture != null || EmissiveTexture != null || OcclusionTexture != null;

    /// <summary>
    /// Drawn in the 3D view by its own colours with no light or shade (a data picture, such as a flow study's coloured
    /// section: a colour on screen then means the value its legend gives). Not kept in files.
    /// </summary>
    [JsonIgnore] public bool Unlit { get; set; }

    public PbrMaterial Clone() => (PbrMaterial)MemberwiseClone();
    public override string ToString() => Name;
}

/// <summary>glTF alpha modes: ignore alpha, cut out below a threshold, or blend (partial coverage).</summary>
public enum AlphaMode { Opaque, Mask, Blend }
