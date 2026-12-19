using TarazedCad.Platform.Graphics;
using TarazedCad.Text;

namespace TarazedCad.Platform.Text;

/// <summary>A glyph bitmap placed in the atlas texture, with its placement relative to the pen.</summary>
public readonly struct AtlasGlyph
{
    /// <summary>Left edge in atlas texels.</summary>
    public readonly int X;
    /// <summary>Top edge in atlas texels.</summary>
    public readonly int Y;
    /// <summary>Bitmap width in texels (0 for blank glyphs such as the space).</summary>
    public readonly int Width;
    /// <summary>Bitmap height in texels.</summary>
    public readonly int Height;
    /// <summary>Offset from the pen position to the bitmap's left edge, in pixels.</summary>
    public readonly int OffsetX;
    /// <summary>Offset from the baseline to the bitmap's top edge, in pixels (y down: negative = above the baseline).</summary>
    public readonly int OffsetY;
    /// <summary>Horizontal pen advance in pixels (not rounded).</summary>
    public readonly float Advance;

    /// <summary>Creates a glyph record.</summary>
    public AtlasGlyph(int x, int y, int width, int height, int offsetX, int offsetY, float advance)
    {
        X = x; Y = y; Width = width; Height = height; OffsetX = offsetX; OffsetY = offsetY; Advance = advance;
    }

    /// <summary>True when there is nothing to draw (blank glyph).</summary>
    public bool IsEmpty => Width == 0 || Height == 0;
}

/// <summary>Vertical font metrics at one pixel size, all in pixels and positive (descent is the distance below the baseline).</summary>
public readonly record struct FontPixelMetrics(float PixelSize, float Ascent, float Descent, float LineGap, float CapHeight, float XHeight)
{
    /// <summary>Natural line height (ascent + descent + line gap).</summary>
    public float LineHeight => Ascent + Descent + LineGap;
}

/// <summary>
/// Glyph cache in a single-channel GL texture, built from <see cref="TrueTypeFont"/> outlines rasterized by
/// <see cref="GlyphRasterizer"/>. Glyphs are rasterized on demand per (font, glyph, pixel size, quarter-pixel horizontal
/// phase) and shelf-packed into the atlas. When the atlas is full it doubles in size up to <c>maxSize</c>; beyond that it
/// is cleared (<see cref="Resetting"/> fires first so batched geometry can be flushed, and <see cref="Generation"/> changes).
/// Lowercase and capital heights are grid-fitted to whole pixels at UI sizes, which keeps horizontal edges crisp.
/// Code points the primary font lacks are looked up in the fallback fonts in order. Use from the GL thread only.
/// </summary>
public sealed class FontAtlas : IDisposable
{
    /// <summary>Number of horizontal sub-pixel phases cached per glyph.</summary>
    public const int SubpixelSteps = 4;

    private sealed class SizeData
    {
        public float PixelSize;
        public float[] Scale = Array.Empty<float>(); // per font: pixels per font unit
        public Func<float, float>?[] Fit = Array.Empty<Func<float, float>?>();
        public readonly float[] AsciiAdvance = new float[128];
        public readonly bool[] AsciiKnown = new bool[128];
        public readonly Dictionary<int, float> Advance = new();
        public FontPixelMetrics Metrics;
    }

    private readonly TrueTypeFont[] _fonts;
    private readonly GlyphRasterizer _rasterizer = new();
    private readonly Dictionary<ulong, AtlasGlyph> _glyphs = new();
    private readonly Dictionary<int, SizeData> _sizes = new();
    private readonly Dictionary<int, (int Font, int Glyph)> _resolved = new();
    private readonly int _maxSize;

    private byte[] _pixels;
    private int _shelfX, _shelfY, _shelfH;
    private int _dirtyMin = int.MaxValue, _dirtyMax = -1;
    private bool _dirtyAll;
    private bool _disposed;

    /// <summary>The atlas texture (one channel: coverage). Its handle never changes, even when the atlas grows.</summary>
    public IAtlasTexture Texture { get; }
    /// <summary>Current atlas width in texels.</summary>
    public int Width { get; private set; }
    /// <summary>Current atlas height in texels.</summary>
    public int Height { get; private set; }
    /// <summary>Incremented every time the atlas contents are discarded.</summary>
    public int Generation { get; private set; }
    /// <summary>Raised just before cached glyphs are discarded; flush any geometry that references atlas coordinates.</summary>
    public event Action? Resetting;
    /// <summary>Snap x-height and cap height to whole pixels for sizes up to 28 px (default true).</summary>
    public bool VerticalFitting { get; set; } = true;
    /// <summary>The primary font.</summary>
    public TrueTypeFont Primary => _fonts[0];
    /// <summary>Number of glyphs currently cached.</summary>
    public int CachedGlyphs => _glyphs.Count;

    /// <summary>
    /// Creates the atlas (a GL context must be current). <c>makeTexture</c> makes the texture of the given size
    /// where it is not an OpenGL one (the browser: WebGL2); left out, it is the desktop's <see cref="GlAtlasTexture"/>.
    /// </summary>
    public FontAtlas(TrueTypeFont primary, IReadOnlyList<TrueTypeFont>? fallbacks = null, int initialSize = 1024, int maxSize = 4096,
        Func<int, int, IAtlasTexture>? makeTexture = null)
    {
        ArgumentNullException.ThrowIfNull(primary);
        var list = new List<TrueTypeFont> { primary };
        if (fallbacks != null)
            foreach (var f in fallbacks)
                if (!ReferenceEquals(f, primary)) list.Add(f);
        _fonts = list.ToArray();
        _maxSize = Math.Max(256, maxSize);
        Width = Height = Math.Clamp(initialSize, 256, _maxSize);
        _pixels = new byte[Width * Height];
        Texture = makeTexture != null ? makeTexture(Width, Height) : new GlAtlasTexture(Width, Height);
        Texture.SetAll(_pixels);
    }

    // ------------------------------------------------------------------ metrics & advances

    private SizeData Size(float pixelSize)
    {
        int key = SizeKey(pixelSize);
        if (_sizes.TryGetValue(key, out var d)) return d;
        float px = key / 8f;
        d = new SizeData { PixelSize = px, Scale = new float[_fonts.Length], Fit = new Func<float, float>?[_fonts.Length] };
        for (int i = 0; i < _fonts.Length; i++)
        {
            d.Scale[i] = _fonts[i].ScaleForPixelSize(px);
            d.Fit[i] = VerticalFitting && px <= 28f ? MakeVerticalFit(_fonts[i], d.Scale[i]) : null;
        }
        var p = _fonts[0];
        float s = d.Scale[0];
        d.Metrics = new FontPixelMetrics(px, p.Ascender * s, -p.Descender * s, p.LineGap * s, p.CapHeight * s, p.XHeight * s);
        _sizes[key] = d;
        return d;
    }

    private static int SizeKey(float pixelSize) => Math.Clamp((int)MathF.Round(pixelSize * 8f), 8, 8191);

    private static Func<float, float>? MakeVerticalFit(TrueTypeFont f, float scale)
    {
        float xh = f.XHeight, ch = f.CapHeight;
        if (xh <= 0 || ch <= xh * 1.05f) return null;
        float xp = MathF.Round(xh * scale), cp = MathF.Round(ch * scale);
        if (xp < 1) return null;
        if (cp <= xp) cp = xp + 1;
        float k1 = xp / xh, k2 = (cp - xp) / (ch - xh);
        return y => y <= 0 ? y * scale : y <= xh ? y * k1 : y <= ch ? xp + (y - xh) * k2 : cp + (y - ch) * scale;
    }

    /// <summary>Vertical metrics of the primary font at a pixel size (pixels per em).</summary>
    public FontPixelMetrics GetMetrics(float pixelSize) => Size(pixelSize).Metrics;

    private (int Font, int Glyph) Resolve(int codepoint)
    {
        if (_resolved.TryGetValue(codepoint, out var r)) return r;
        r = (0, 0);
        for (int i = 0; i < _fonts.Length; i++)
        {
            int g = _fonts[i].GetGlyphIndex(codepoint);
            if (g != 0) { r = (i, g); break; }
        }
        _resolved[codepoint] = r;
        return r;
    }

    /// <summary>True when the primary font or a fallback has a glyph for the code point.</summary>
    public bool HasGlyph(int codepoint) => Resolve(codepoint).Glyph != 0;

    /// <summary>Horizontal advance of a code point in pixels (unrounded).</summary>
    public float GetAdvance(int codepoint, float pixelSize)
    {
        var d = Size(pixelSize);
        if (codepoint < 128)
        {
            if (d.AsciiKnown[codepoint]) return d.AsciiAdvance[codepoint];
            float a = ComputeAdvance(d, codepoint);
            d.AsciiAdvance[codepoint] = a; d.AsciiKnown[codepoint] = true;
            return a;
        }
        if (d.Advance.TryGetValue(codepoint, out var v)) return v;
        v = ComputeAdvance(d, codepoint);
        d.Advance[codepoint] = v;
        return v;
    }

    private float ComputeAdvance(SizeData d, int codepoint)
    {
        var (fi, g) = Resolve(codepoint);
        return _fonts[fi].GetAdvanceWidth(g) * d.Scale[fi];
    }

    /// <summary>Kerning between two code points in pixels (0 when different fonts or no kerning data).</summary>
    public float GetKerning(int left, int right, float pixelSize)
    {
        var (lf, lg) = Resolve(left);
        var (rf, rg) = Resolve(right);
        if (lf != rf || lg == 0 || rg == 0 || !_fonts[lf].HasKerning) return 0f;
        return _fonts[lf].GetKerning(lg, rg) * Size(pixelSize).Scale[lf];
    }

    /// <summary>Width of a single line of text in pixels, including kerning.</summary>
    public float MeasureWidth(ReadOnlySpan<char> text, float pixelSize)
    {
        float w = 0;
        int prev = 0;
        for (int i = 0; i < text.Length;)
        {
            int cp = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])
                ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
            i += cp > 0xFFFF ? 2 : 1;
            if (cp < 32) continue;
            if (prev != 0) w += GetKerning(prev, cp, pixelSize);
            w += GetAdvance(cp, pixelSize);
            prev = cp;
        }
        return w;
    }

    /// <summary>Splits a pen x position into a whole pixel and a quarter-pixel phase (0..<see cref="SubpixelSteps"/>-1).</summary>
    public static void SplitSubpixel(float x, out int whole, out int phase)
    {
        float fl = MathF.Floor(x);
        int ph = (int)MathF.Round((x - fl) * SubpixelSteps);
        whole = (int)fl;
        if (ph >= SubpixelSteps) { ph = 0; whole++; }
        phase = ph;
    }

    // ------------------------------------------------------------------ glyph cache

    /// <summary>
    /// Returns the cached glyph for a code point at a pixel size and horizontal phase, rasterizing and packing it on first use.
    /// Blank glyphs return an empty record carrying only the advance.
    /// </summary>
    public AtlasGlyph GetGlyph(int codepoint, float pixelSize, int phase = 0)
    {
        var (fi, g) = Resolve(codepoint);
        var d = Size(pixelSize);
        phase = Math.Clamp(phase, 0, SubpixelSteps - 1);
        ulong key = ((ulong)(uint)fi << 40) | ((ulong)(uint)g << 24) | ((ulong)(uint)SizeKey(pixelSize) << 2) | (uint)phase;
        if (_glyphs.TryGetValue(key, out var cached)) return cached;

        var font = _fonts[fi];
        float advance = font.GetAdvanceWidth(g) * d.Scale[fi];
        var bmp = _rasterizer.Rasterize(font.GetGlyphOutline(g), d.Scale[fi], phase / (float)SubpixelSteps, d.Fit[fi]);
        AtlasGlyph glyph;
        if (bmp.Width == 0 || bmp.Height == 0)
            glyph = new AtlasGlyph(0, 0, 0, 0, 0, 0, advance);
        else if (!Allocate(bmp.Width, bmp.Height, out int x, out int y))
            return new AtlasGlyph(0, 0, 0, 0, 0, 0, advance); // larger than the whole atlas
        else
        {
            // Allocate may have reset the cache; the key is still valid for the fresh cache.
            for (int row = 0; row < bmp.Height; row++)
                Buffer.BlockCopy(bmp.Pixels, row * bmp.Width, _pixels, (y + row) * Width + x, bmp.Width);
            MarkDirty(y, y + bmp.Height);
            glyph = new AtlasGlyph(x, y, bmp.Width, bmp.Height, bmp.OffsetX, bmp.OffsetY, advance);
        }
        _glyphs[key] = glyph;
        return glyph;
    }

    private bool Allocate(int w, int h, out int x, out int y)
    {
        const int Gap = 1;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (w + Gap <= Width)
            {
                if (_shelfX + w + Gap > Width) { _shelfY += _shelfH + Gap; _shelfX = 0; _shelfH = 0; }
                if (_shelfY + h + Gap <= Height)
                {
                    x = _shelfX; y = _shelfY;
                    _shelfX += w + Gap;
                    _shelfH = Math.Max(_shelfH, h);
                    return true;
                }
            }
            if (Width < _maxSize) Grow();
            else if (attempt == 0) Reset();
            else break;
        }
        x = y = 0;
        return false;
    }

    private void Grow()
    {
        int nw = Math.Min(_maxSize, Width * 2), nh = Math.Min(_maxSize, Height * 2);
        var np = new byte[nw * nh];
        for (int row = 0; row < Height; row++) Buffer.BlockCopy(_pixels, row * Width, np, row * nw, Width);
        _pixels = np;
        Width = nw; Height = nh;
        Texture.Resize(nw, nh);
        _dirtyAll = true;
    }

    private void Reset()
    {
        Resetting?.Invoke();
        _glyphs.Clear();
        Array.Clear(_pixels);
        _shelfX = _shelfY = _shelfH = 0;
        Generation++;
        _dirtyAll = true;
    }

    /// <summary>Discards every cached glyph (for example after a font or scale change).</summary>
    public void Clear() { Reset(); _sizes.Clear(); }

    private void MarkDirty(int y0, int y1)
    {
        _dirtyMin = Math.Min(_dirtyMin, y0);
        _dirtyMax = Math.Max(_dirtyMax, y1);
    }

    /// <summary>Uploads glyphs rasterized since the last call. Call before drawing with <see cref="Texture"/>.</summary>
    public void Upload()
    {
        if (_dirtyAll)
        {
            Texture.SetAll(_pixels);
            _dirtyAll = false;
        }
        else if (_dirtyMax > _dirtyMin)
        {
            int y0 = Math.Max(0, _dirtyMin), y1 = Math.Min(Height, _dirtyMax);
            Texture.SetRows(y0, y1 - y0, new ReadOnlySpan<byte>(_pixels, y0 * Width, (y1 - y0) * Width));
        }
        _dirtyMin = int.MaxValue; _dirtyMax = -1;
    }

    /// <summary>Releases the GL texture.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Texture.Dispose();
    }
}
