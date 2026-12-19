using TarazedCad.Imaging;
using TarazedCad.Materials;

namespace TarazedCad.Rendering;

/// <summary>
/// Built-in appearance library (Fusion-360 style "Appearances"): physically plausible metal/roughness presets grouped
/// by <see cref="PbrMaterial.Category"/>. Library instances are shared — call <see cref="PbrMaterial.Clone"/> before
/// modifying one.
/// </summary>
public static class MaterialLibrary
{
    // Category names (also the order they appear in the library browser).
    public const string Metal = "Metal", Plastic = "Plastic", Glass = "Glass", Paint = "Paint", Rubber = "Rubber",
        Wood = "Wood", Ceramic = "Ceramic", Electronics = "Electronics", Emissive = "Emissive", DefaultCategory = "Default";

    private static readonly PbrMaterial[] Items;
    private static readonly string[] CategoryNames;
    private static readonly Dictionary<string, PbrMaterial> ByName = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, PbrMaterial> ByLooseName = new(StringComparer.Ordinal);

    /// <summary>Neutral satin steel used for bodies without an appearance (matches the viewport default).</summary>
    public static PbrMaterial Default { get; }

    /// <summary>All presets, grouped by category in browser order. The first entry is <see cref="Default"/>.</summary>
    public static IReadOnlyList<PbrMaterial> All => Items;

    /// <summary>Distinct category names in browser order.</summary>
    public static IReadOnlyList<string> Categories => CategoryNames;

    /// <summary>Preset by name (case-insensitive; spaces, hyphens and underscores are ignored when there is no exact match). Unknown or empty names return <see cref="Default"/>.</summary>
    public static PbrMaterial Get(string? name) => TryGet(name, out var m) ? m : Default;

    /// <summary>Looks up a preset by name; false (and <see cref="Default"/>) when it does not exist.</summary>
    public static bool TryGet(string? name, out PbrMaterial material)
    {
        material = Default;
        if (string.IsNullOrWhiteSpace(name)) return false;
        var key = name.Trim();
        if (ByName.TryGetValue(key, out var m) || ByLooseName.TryGetValue(Loose(key), out m)) { material = m; return true; }
        return false;
    }

    /// <summary>True if a preset with this name exists (same matching as <see cref="Get"/>).</summary>
    public static bool Contains(string? name) => TryGet(name, out _);

    /// <summary>Presets of one category (case-insensitive); empty for unknown categories.</summary>
    public static IEnumerable<PbrMaterial> InCategory(string category) =>
        Items.Where(m => string.Equals(m.Category, category, StringComparison.OrdinalIgnoreCase));

    private static string Loose(string s)
    {
        Span<char> buf = stackalloc char[s.Length];
        int n = 0;
        foreach (var c in s) if (c is not (' ' or '-' or '_' or '\t')) buf[n++] = char.ToLowerInvariant(c);
        return new string(buf[..n]);
    }

    private static ColorRgba Hex(string h) => ColorRgba.FromHex(h);
    private static ColorRgba Lin(float r, float g, float b) => new(r, g, b);
    private static ColorRgba Gray(float v) => new(v, v, v);

    private static PbrMaterial M(string name, string cat, ColorRgba color, float metallic, float roughness,
        float transmission = 0, float ior = 1.5f, float coat = 0, float coatRough = 0.05f, ColorRgba? emission = null, float emissionStrength = 1)
        => new()
        {
            Name = name, Category = cat, BaseColor = color, Metallic = metallic, Roughness = roughness, Transmission = transmission,
            Ior = ior, ClearCoat = coat, ClearCoatRoughness = coatRough, Emission = emission ?? ColorRgba.Black, EmissionStrength = emissionStrength,
        };

    static MaterialLibrary()
    {
        Default = M("Default", DefaultCategory, Lin(0.62f, 0.64f, 0.66f), 0.6f, 0.38f);

        // Measured normal-incidence reflectance (F0, linear) of common engineering metals.
        var al = Lin(0.913f, 0.922f, 0.924f);
        var steel = Lin(0.66f, 0.66f, 0.67f);
        var gold = Lin(1.0f, 0.766f, 0.336f);

        var list = new List<PbrMaterial>
        {
            Default,

            // ---------------------------------------------------------------- Metal
            M("Aluminum - Brushed", Metal, al, 1, 0.36f),
            M("Aluminum - Polished", Metal, al, 1, 0.07f),
            M("Aluminum - Bead Blasted", Metal, Lin(0.88f, 0.89f, 0.90f), 1, 0.58f),
            // Dyed anodic oxide: a dark dielectric layer over metal — mostly dark satin with a metallic sheen.
            M("Aluminum - Anodized Black", Metal, Lin(0.055f, 0.056f, 0.060f), 0.45f, 0.36f, coat: 0.15f, coatRough: 0.3f),
            M("Aluminum - Anodized Blue", Metal, Hex("#1F4E9C"), 0.35f, 0.34f, coat: 0.15f, coatRough: 0.3f),
            M("Aluminum - Anodized Red", Metal, Hex("#A31621"), 0.35f, 0.34f, coat: 0.15f, coatRough: 0.3f),
            M("Steel - Stainless Brushed", Metal, steel, 1, 0.33f),
            M("Steel - Polished", Metal, steel, 1, 0.06f),
            M("Steel - Black Oxide", Metal, Lin(0.07f, 0.07f, 0.075f), 0.8f, 0.42f),
            M("Brass", Metal, Lin(0.910f, 0.778f, 0.423f), 1, 0.26f),
            M("Brass - Polished", Metal, Lin(0.910f, 0.778f, 0.423f), 1, 0.08f),
            M("Copper", Metal, Lin(0.955f, 0.638f, 0.538f), 1, 0.22f),
            M("Gold", Metal, gold, 1, 0.14f),
            M("Silver", Metal, Lin(0.972f, 0.960f, 0.915f), 1, 0.10f),
            M("Chrome", Metal, Lin(0.62f, 0.63f, 0.63f), 1, 0.025f),
            M("Titanium", Metal, Lin(0.542f, 0.497f, 0.449f), 1, 0.32f),
            M("Nickel Plated", Metal, Lin(0.660f, 0.609f, 0.526f), 1, 0.15f),
            M("Zinc - Galvanized", Metal, Lin(0.76f, 0.78f, 0.80f), 1, 0.48f),

            // ---------------------------------------------------------------- Plastic
            M("ABS - White Glossy", Plastic, Lin(0.80f, 0.80f, 0.78f), 0, 0.18f),
            M("ABS - Grey", Plastic, Gray(0.20f), 0, 0.38f),
            M("ABS - Black Matte", Plastic, Gray(0.018f), 0, 0.58f),
            M("ABS - Black Glossy", Plastic, Gray(0.012f), 0, 0.14f),
            M("ABS - Red Glossy", Plastic, Hex("#B3121B"), 0, 0.16f),
            M("Nylon - White", Plastic, Lin(0.70f, 0.69f, 0.65f), 0, 0.50f),
            M("PLA - Orange (3D Print)", Plastic, Hex("#E8630A"), 0, 0.48f),
            M("Acrylic - Red Translucent", Plastic, Hex("#C4101A"), 0, 0.06f, transmission: 0.92f, ior: 1.49f),

            // ---------------------------------------------------------------- Glass
            M("Glass - Clear", Glass, ColorRgba.White, 0, 0.0f, transmission: 1, ior: 1.5f),
            M("Glass - Frosted", Glass, ColorRgba.White, 0, 0.35f, transmission: 1, ior: 1.5f),
            M("Glass - Smoke", Glass, Lin(0.30f, 0.30f, 0.32f), 0, 0.0f, transmission: 1, ior: 1.5f),
            M("Glass - Blue Tint", Glass, Lin(0.45f, 0.72f, 0.95f), 0, 0.0f, transmission: 1, ior: 1.5f),
            M("Glass - Green Tint", Glass, Lin(0.58f, 0.88f, 0.70f), 0, 0.0f, transmission: 1, ior: 1.52f),
            M("Acrylic - Clear", Glass, ColorRgba.White, 0, 0.01f, transmission: 1, ior: 1.49f),
            M("Polycarbonate - Clear", Glass, ColorRgba.White, 0, 0.02f, transmission: 1, ior: 1.58f),

            // ---------------------------------------------------------------- Paint
            M("Paint - Gloss White", Paint, Lin(0.84f, 0.84f, 0.82f), 0, 0.30f, coat: 1, coatRough: 0.04f),
            M("Paint - Gloss Black", Paint, Gray(0.012f), 0, 0.30f, coat: 1, coatRough: 0.04f),
            M("Paint - Gloss Red", Paint, Hex("#B01018"), 0, 0.30f, coat: 1, coatRough: 0.04f),
            M("Paint - Satin Blue", Paint, Hex("#1C4FA5"), 0, 0.42f, coat: 0.5f, coatRough: 0.18f),
            M("Paint - Matte Black", Paint, Gray(0.022f), 0, 0.72f),
            M("Paint - Metallic Silver", Paint, Lin(0.80f, 0.81f, 0.83f), 0.75f, 0.30f, coat: 1, coatRough: 0.04f),
            M("Powder Coat - Black", Paint, Gray(0.030f), 0, 0.55f, coat: 0.25f, coatRough: 0.35f),

            // ---------------------------------------------------------------- Rubber
            M("Rubber - Black", Rubber, Gray(0.022f), 0, 0.78f),
            M("Rubber - Grey", Rubber, Gray(0.16f), 0, 0.82f),
            M("Silicone - Blue", Rubber, Hex("#1A55B8"), 0, 0.52f),

            // ---------------------------------------------------------------- Wood (uniform colour, varnished)
            M("Wood - Oak", Wood, Hex("#B58B5A"), 0, 0.50f, coat: 0.3f, coatRough: 0.25f),
            M("Wood - Walnut", Wood, Hex("#5C3D26"), 0, 0.45f, coat: 0.35f, coatRough: 0.2f),
            M("Wood - Maple", Wood, Hex("#D9B88A"), 0, 0.52f, coat: 0.3f, coatRough: 0.25f),

            // ---------------------------------------------------------------- Ceramic
            M("Ceramic - White Glazed", Ceramic, Lin(0.86f, 0.85f, 0.82f), 0, 0.10f, coat: 1, coatRough: 0.03f),
            M("Porcelain", Ceramic, Lin(0.90f, 0.90f, 0.88f), 0, 0.06f, coat: 1, coatRough: 0.02f),
            M("Ceramic - Matte Black", Ceramic, Gray(0.025f), 0, 0.62f),

            // ---------------------------------------------------------------- Electronics
            M("PCB - Green Solder Mask", Electronics, Hex("#0E5A2B"), 0, 0.34f, coat: 0.35f, coatRough: 0.2f),
            M("PCB - Black Solder Mask", Electronics, Gray(0.020f), 0, 0.30f, coat: 0.35f, coatRough: 0.2f),
            M("FR4 - Raw", Electronics, Hex("#C9AE62"), 0, 0.60f),
            M("Gold - ENIG", Electronics, gold, 1, 0.22f),
            M("IC Package - Black", Electronics, Gray(0.018f), 0, 0.40f),

            // ---------------------------------------------------------------- Emissive
            M("Emissive - Warm White", Emissive, Gray(0.02f), 0, 0.5f, emission: Lin(1.0f, 0.78f, 0.52f), emissionStrength: 4),
            M("Emissive - Cool White", Emissive, Gray(0.02f), 0, 0.5f, emission: Lin(0.82f, 0.9f, 1.0f), emissionStrength: 4),
            M("Emissive - Green LED", Emissive, Lin(0.01f, 0.04f, 0.015f), 0, 0.3f, emission: Lin(0.1f, 1.0f, 0.2f), emissionStrength: 6),
            M("Emissive - Red LED", Emissive, Lin(0.04f, 0.01f, 0.01f), 0, 0.3f, emission: Lin(1.0f, 0.08f, 0.05f), emissionStrength: 6),
            M("Emissive - Blue LED", Emissive, Lin(0.01f, 0.015f, 0.04f), 0, 0.3f, emission: Lin(0.1f, 0.3f, 1.0f), emissionStrength: 6),
        };

        Items = list.ToArray();
        var cats = new List<string>();
        foreach (var m in Items)
        {
            if (!ByName.TryAdd(m.Name, m)) throw new InvalidOperationException($"Duplicate material name '{m.Name}'.");
            ByLooseName.TryAdd(Loose(m.Name), m);
            if (!cats.Contains(m.Category)) cats.Add(m.Category);
        }
        CategoryNames = cats.ToArray();
    }
}
