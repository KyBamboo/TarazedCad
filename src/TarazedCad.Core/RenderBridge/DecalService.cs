using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using TarazedCad.Core.Data;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;
using TarazedCad.Rendering;
using TarazedCad.Text;

namespace TarazedCad.Core.RenderBridge;

/// <summary>
/// Turns <see cref="DecalData"/> into render decals: rasterises text (or decodes the attached image) into artwork and
/// places it on the chosen side of the body's bounding box. Artwork and placements are cached, so the viewport can ask
/// every frame.
/// </summary>
public static class DecalService
{
    /// <summary>Artwork pixels per capital-letter height (text decals).</summary>
    public const int TextCapPixels = 64;

    private static readonly ConcurrentDictionary<(string Text, DecalFont Font), (ImageTexture Image, double CapFraction)> TextCache = new();
    private static readonly ConcurrentDictionary<string, ImageTexture> ImageCache = new();
    // Weakly keyed by mesh (entries go with their mesh); StrongBox because the table's values must be reference types.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShapeMesh, StrongBox<Box3d>> BoundsCache = new();

    /// <summary>The finish's surface parameters (roughness, metallic, clear coat).</summary>
    public static (float Roughness, float Metallic, float ClearCoat) FinishParameters(DecalFinish f) => f switch
    {
        DecalFinish.LaserMark => (0.82f, 0f, 0f),
        DecalFinish.Engrave => (0.42f, 0.85f, 0f),
        DecalFinish.Gloss => (0.12f, 0f, 0.4f),
        DecalFinish.Matte => (0.92f, 0f, 0f),
        DecalFinish.Foil => (0.22f, 1f, 0f),
        _ => (0.55f, 0f, 0f),
    };

    /// <summary>Outward normal and image up of a bounding-box side (right = up × normal, as seen from outside).</summary>
    public static (Vec3d Normal, Vec3d Up) SideAxes(DecalSide side) => side switch
    {
        DecalSide.Bottom => (-Vec3d.UnitZ, Vec3d.UnitY),
        DecalSide.Front => (-Vec3d.UnitY, Vec3d.UnitZ),
        DecalSide.Back => (Vec3d.UnitY, Vec3d.UnitZ),
        DecalSide.Right => (Vec3d.UnitX, Vec3d.UnitZ),
        DecalSide.Left => (-Vec3d.UnitX, Vec3d.UnitZ),
        _ => (Vec3d.UnitZ, Vec3d.UnitY),
    };

    /// <summary>Parses "Top", "+Z", "front", "-y"...</summary>
    public static DecalSide ParseSide(string s) => s.Trim().ToLowerInvariant() switch
    {
        "+z" or "z" or "top" or "up" => DecalSide.Top,
        "-z" or "bottom" or "down" => DecalSide.Bottom,
        "-y" or "front" => DecalSide.Front,
        "+y" or "y" or "back" => DecalSide.Back,
        "+x" or "x" or "right" => DecalSide.Right,
        "-x" or "left" => DecalSide.Left,
        _ => throw new FormatException($"Unknown side '{s}' (use Top, Bottom, Front, Back, Left, Right or ±X/±Y/±Z)."),
    };

    /// <summary>The side whose outward normal is closest to <paramref name="normal"/>.</summary>
    public static DecalSide SideFor(Vec3d normal)
    {
        var best = DecalSide.Top; double bd = double.NegativeInfinity;
        foreach (var s in Enum.GetValues<DecalSide>())
        {
            var d = Vec3d.Dot(SideAxes(s).Normal, normal);
            if (d > bd) { bd = d; best = s; }
        }
        return best;
    }

    /// <summary>Artwork of a decal (null when it has neither text nor a readable image).</summary>
    public static (ImageTexture Image, double HeightPerSize, double WidthPerSize)? Artwork(Document doc, DecalData d)
    {
        if (!string.IsNullOrEmpty(d.ImageAttachment))
        {
            if (!doc.Attachments.TryGetValue(d.ImageAttachment, out var bytes)) return null;
            try
            {
                var img = ImageCache.GetOrAdd(d.ImageAttachment, _ => ImageTexture.Decode(bytes, srgb: true, d.ImageFileName ?? "", TextureWrap.Clamp, TextureWrap.Clamp));
                return (img, 1, img.Width / (double)img.Height);
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException) { return null; }
        }
        var text = d.Text.Replace("\\n", "\n");
        if (string.IsNullOrWhiteSpace(text)) return null;
        var art = TextCache.GetOrAdd((text, d.Font), k => RenderText(k.Text, k.Font));
        if (art.Image == null) return null;
        // Size = cap height; the artwork includes line spacing and padding around the caps.
        double h = 1 / art.CapFraction;
        return (art.Image, h, h * art.Image.Width / art.Image.Height);
    }

    /// <summary>
    /// Rasterises text (white, alpha = coverage), centred line by line. Returns the artwork and the fraction of its
    /// height one capital letter occupies.
    /// </summary>
    public static (ImageTexture Image, double CapFraction) RenderText(string text, DecalFont fontKind)
    {
        var font = (fontKind == DecalFont.Mono ? FontLocator.LoadMonoFont() : null) ?? FontLocator.LoadUiFont() ?? FontLocator.LoadMonoFont();
        if (font == null) return (null!, 1);
        var lines = text.Split('\n');
        // Font units → pixels so that a capital letter is TextCapPixels tall (fonts without a cap height: 0.7 em).
        float cap = font.CapHeight > 0 ? font.CapHeight : font.UnitsPerEm * 0.7f;
        float scale = TextCapPixels / cap;
        float ascent = font.Ascender * scale, descent = -font.Descender * scale;
        float lineGap = TextCapPixels * 0.55f;          // baseline-to-baseline = 1.55 cap heights (marking style)
        float lineHeight = TextCapPixels + lineGap;
        int pad = (int)MathF.Ceiling(TextCapPixels * 0.25f);
        var raster = new GlyphRasterizer();

        // Measure.
        var widths = new float[lines.Length];
        for (int i = 0; i < lines.Length; i++) widths[i] = Measure(font, lines[i], scale);
        int w = (int)MathF.Ceiling(Math.Max(1, widths.Max())) + 2 * pad;
        // Cap-to-baseline boxes plus descender room for the last line.
        int h = (int)MathF.Ceiling(TextCapPixels + (lines.Length - 1) * lineHeight + descent * 0.8f) + 2 * pad;
        if ((long)w * h > 64_000_000) throw new InvalidOperationException("Decal text is too long.");
        // RGBA8, rows top to bottom: white everywhere, alpha 0; glyph coverage is added into alpha (clamped at 255
        // where glyphs overlap). The decal's colour is applied at render time.
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < rgba.Length; i += 4) { rgba[i] = rgba[i + 1] = rgba[i + 2] = 255; }

        for (int li = 0; li < lines.Length; li++)
        {
            float baseline = pad + TextCapPixels + li * lineHeight;
            float pen = pad + (w - 2 * pad - widths[li]) / 2;
            int prev = 0;
            foreach (var rune in lines[li].EnumerateRunes())
            {
                int g = font.GetGlyphIndex(rune.Value);
                if (prev != 0) pen += font.GetKerning(prev, g) * scale;
                // Whole-pixel position plus the fractional remainder given to the rasteriser (sub-pixel placement), so
                // glyph spacing follows the exact advance widths.
                float x = MathF.Floor(pen);
                var bmp = raster.Rasterize(font.GetGlyphOutline(g), scale, pen - x);
                for (int by = 0; by < bmp.Height; by++)
                {
                    int py = (int)MathF.Round(baseline) + bmp.OffsetY + by;
                    if ((uint)py >= (uint)h) continue;
                    for (int bx = 0; bx < bmp.Width; bx++)
                    {
                        int px = (int)x + bmp.OffsetX + bx;
                        if ((uint)px >= (uint)w) continue;
                        byte cov = bmp.Pixels[by * bmp.Width + bx];
                        int ai = (py * w + px) * 4 + 3;
                        rgba[ai] = (byte)Math.Min(255, rgba[ai] + cov);
                    }
                }
                pen += font.GetAdvanceWidth(g) * scale;
                prev = g;
            }
        }
        _ = ascent;
        return (new ImageTexture(rgba, w, h, srgb: true) { Name = text, WrapU = TextureWrap.Clamp, WrapV = TextureWrap.Clamp }, TextCapPixels / (double)h);
    }

    private static float Measure(TrueTypeFont font, string line, float scale)
    {
        float wsum = 0; int prev = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            int g = font.GetGlyphIndex(rune.Value);
            if (prev != 0) wsum += font.GetKerning(prev, g) * scale;
            wsum += font.GetAdvanceWidth(g) * scale;
            prev = g;
        }
        return wsum;
    }

    /// <summary>Bounds of a body mesh in its own (component) coordinates, cached per mesh.</summary>
    public static Box3d MeshBounds(ShapeMesh mesh)
    {
        lock (BoundsCache)
        {
            if (BoundsCache.TryGetValue(mesh, out var b)) return b.Value;
            var nb = Box3d.Empty;
            foreach (var p in mesh.Positions) nb.Add(p);
            BoundsCache.AddOrUpdate(mesh, new StrongBox<Box3d>(nb));
            return nb;
        }
    }

    /// <summary>Render decal for one decal placed on a body whose mesh (component coordinates) is given.</summary>
    public static RenderDecal? Place(Document doc, DecalData d, ShapeMesh bodyMesh)
    {
        if (!d.Visible) return null;
        var art = Artwork(doc, d);
        if (art is not { } a) return null;
        var box = MeshBounds(bodyMesh);
        if (box.IsEmpty) return null;
        // Decal axes in component coordinates: n out of the chosen box side, up as the side defines it, right = up × n.
        // Offsets are along right/up from the side's centre; Size is the cap height (text) or image height, in mm.
        var (n, up) = SideAxes(d.Side);
        var right = Vec3d.Cross(up, n);
        var c = box.Center;
        // Centre of the side face of the bounding box.
        var centre = new Vec3d(
            n.X > 0.5 ? box.Max.X : n.X < -0.5 ? box.Min.X : c.X,
            n.Y > 0.5 ? box.Max.Y : n.Y < -0.5 ? box.Min.Y : c.Y,
            n.Z > 0.5 ? box.Max.Z : n.Z < -0.5 ? box.Min.Z : c.Z);
        var origin = centre + right * d.OffsetX + up * d.OffsetY;
        double cr = Math.Cos(d.Rotation), sr = Math.Sin(d.Rotation);
        var rotUp = up * cr - right * sr;     // counter-clockwise as seen from outside
        double height = d.Size * a.HeightPerSize;
        double width = d.Width > 0 ? d.Width : d.Size * a.WidthPerSize;
        var (rough, metal, coat) = FinishParameters(d.Finish);
        return new RenderDecal
        {
            Origin = origin, Normal = n, Up = rotUp, Width = width, Height = height, Depth = d.Depth,
            Image = a.Image, Color = d.Color.WithAlpha(1), Opacity = (float)Math.Clamp(d.Opacity, 0, 1),
            Roughness = rough, Metallic = metal, ClearCoat = coat,
        };
    }

    // Decal id → the inputs the placement was made from (the decal's fields below, doubles in round-trip "R" form) and
    // the body mesh, with the result. A changed signature or a different mesh instance means place again.
    private static readonly ConcurrentDictionary<string, (string Signature, ShapeMesh Mesh, RenderDecal? Decal)> Placed = new();

    private static string Signature(DecalData d) => string.Join('|', d.BodyKey, d.Visible, d.Text, d.ImageAttachment, d.Font, d.Side,
        R(d.OffsetX), R(d.OffsetY), R(d.Size), R(d.Width), R(d.Rotation), d.Color.ToHex(), d.Finish, R(d.Opacity), R(d.Depth));
    private static string R(double v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// All visible decals of a body. Results are cached per decal, so the same <see cref="RenderDecal"/> instance comes back
    /// until the decal or the body mesh changes (the viewport keys its GPU patches on it).
    /// </summary>
    public static List<RenderDecal> ForBody(Document doc, string bodyKey, ShapeMesh bodyMesh)
    {
        var list = new List<RenderDecal>();
        foreach (var d in doc.Decals)
        {
            if (d.BodyKey != bodyKey) continue;
            var sig = Signature(d);
            if (Placed.TryGetValue(d.Id, out var c) && c.Signature == sig && ReferenceEquals(c.Mesh, bodyMesh))
            {
                if (c.Decal != null) list.Add(c.Decal);
                continue;
            }
            RenderDecal? rd = null;
            try { rd = Place(doc, d, bodyMesh); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { }
            Placed[d.Id] = (sig, bodyMesh, rd);
            if (rd != null) list.Add(rd);
        }
        return list;
    }

    /// <summary>Drops cached artwork (call when fonts change).</summary>
    public static void ClearCache() { TextCache.Clear(); ImageCache.Clear(); Placed.Clear(); }
}
