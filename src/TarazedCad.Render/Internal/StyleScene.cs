using TarazedCad.Imaging;
using TarazedCad.Materials;

namespace TarazedCad.Rendering;

/// <summary>Scene changes a style makes before rendering (the clay material override).</summary>
internal static class StyleScene
{
    private static readonly List<RenderDecal> NoDecals = new();

    /// <summary>
    /// The scene to render for <paramref name="st"/>: unchanged except for <see cref="RenderStyle.Clay"/>, where every
    /// instance gets the clay material (transparent ones keep theirs when <see cref="StyleOptions.KeepGlass"/>) and decals
    /// are dropped. <paramref name="cache"/> maps original to clay materials so repeated frames reuse the same objects.
    /// </summary>
    public static RenderScene Apply(RenderScene scene, RenderSettings st, Dictionary<PbrMaterial, PbrMaterial>? cache = null)
    {
        if (st.Style != RenderStyle.Clay) return scene;
        cache ??= new Dictionary<PbrMaterial, PbrMaterial>(ReferenceEqualityComparer.Instance);
        var o = st.StyleOptions;
        var copy = new RenderScene
        {
            Camera = scene.Camera, Environment = scene.Environment, Lights = scene.Lights,
            LayoutBounds = scene.LayoutBounds, StudioDirection = scene.StudioDirection,
        };
        foreach (var inst in scene.Instances)
        {
            var src = inst.Material ?? MaterialLibrary.Default;
            bool glass = o.KeepGlass && (src.Transmission > 0.01f || src.AlphaMode == AlphaMode.Blend && src.BaseColor.A < 0.99f);
            if (!cache.TryGetValue(src, out var clay))
            {
                clay = glass ? src : Clay(o.ClayColor);
                cache[src] = clay;
            }
            copy.Instances.Add(new RenderInstance
            {
                Mesh = inst.Mesh, Transform = inst.Transform, Material = clay, Name = inst.Name, Tag = inst.Tag,
                Decals = glass ? inst.Decals : NoDecals,
            });
        }
        return copy;
    }

    /// <summary>Opaque matte clay.</summary>
    private static PbrMaterial Clay(ColorRgba color) => new()
    {
        Name = "Clay", BaseColor = new ColorRgba(color.R, color.G, color.B, 1f), Metallic = 0f, Roughness = 0.62f, Category = "Clay",
    };
}
