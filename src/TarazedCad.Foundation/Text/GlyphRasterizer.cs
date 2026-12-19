namespace TarazedCad.Text;

/// <summary>An 8-bit coverage bitmap (row 0 = top) with its placement relative to the pen position.</summary>
public sealed class GlyphBitmap
{
    /// <summary>Bitmap width in pixels (0 for empty glyphs).</summary>
    public int Width { get; }
    /// <summary>Bitmap height in pixels.</summary>
    public int Height { get; }
    /// <summary>Offset from the pen x position to the bitmap's left edge (pixels).</summary>
    public int OffsetX { get; }
    /// <summary>Offset from the baseline to the bitmap's top edge (pixels, y down: negative = above the baseline).</summary>
    public int OffsetY { get; }
    /// <summary>Coverage, Width*Height bytes, 0 = empty, 255 = fully covered.</summary>
    public byte[] Pixels { get; }

    /// <summary>Creates a bitmap.</summary>
    public GlyphBitmap(int width, int height, int offsetX, int offsetY, byte[] pixels)
    {
        Width = width; Height = height; OffsetX = offsetX; OffsetY = offsetY; Pixels = pixels;
    }

    /// <summary>The empty bitmap.</summary>
    public static readonly GlyphBitmap Empty = new(0, 0, 0, 0, Array.Empty<byte>());
}

/// <summary>
/// Exact-area anti-aliased scanline rasterizer for outlines made of lines and quadratic Béziers (non-zero winding,
/// as TrueType requires). Each line segment deposits signed coverage into an accumulation buffer; a prefix sum per
/// row then yields the analytic pixel coverage (the approach of font-rs and stb_truetype v2). Curves are flattened
/// adaptively with sub-pixel tolerance.
/// </summary>
public sealed class GlyphRasterizer
{
    private float[] _acc = Array.Empty<float>();
    private int _w, _h;

    /// <summary>
    /// Rasterizes an outline at <paramref name="scale"/> pixels per font unit. <paramref name="subpixelX"/> (0..1)
    /// shifts the glyph right for sub-pixel positioning. When <paramref name="vertical"/> is supplied it maps
    /// font-unit y to pixel y (used for x-height grid fitting); otherwise y is scaled linearly.
    /// </summary>
    public GlyphBitmap Rasterize(GlyphOutline outline, float scale, float subpixelX = 0f, Func<float, float>? vertical = null)
    {
        if (outline.IsEmpty || scale <= 0) return GlyphBitmap.Empty;
        Func<float, float> fy = vertical ?? (y => y * scale);

        // Pixel bounds (y down) with one pixel of padding for the AA ramp and bilinear sampling safety.
        float left = outline.XMin * scale + subpixelX, right = outline.XMax * scale + subpixelX;
        float top = -fy(outline.YMax), bottom = -fy(outline.YMin);
        int x0 = (int)MathF.Floor(left) - 1, x1 = (int)MathF.Ceiling(right) + 1;
        int y0 = (int)MathF.Floor(top) - 1, y1 = (int)MathF.Ceiling(bottom) + 1;
        int w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0 || w > 4096 || h > 4096) return GlyphBitmap.Empty;

        Reset(w, h);
        // Font units (y up) → bitmap pixels (y down, origin at the bitmap's top-left corner).
        float ox = -x0 + subpixelX, oy = -y0;
        float px = 0, py = 0, sx = 0, sy = 0;
        foreach (var c in outline.Commands)
        {
            float x = c.X * scale + ox, y = oy - fy(c.Y);
            switch (c.Verb)
            {
                case OutlineVerb.MoveTo:
                    px = sx = x; py = sy = y;
                    break;
                case OutlineVerb.LineTo:
                    Line(px, py, x, y);
                    px = x; py = y;
                    break;
                case OutlineVerb.QuadTo:
                {
                    float cx = c.CX * scale + ox, cy = oy - fy(c.CY);
                    Quad(px, py, cx, cy, x, y);
                    px = x; py = y;
                    break;
                }
                case OutlineVerb.Close:
                    if (px != sx || py != sy) Line(px, py, sx, sy);
                    px = sx; py = sy;
                    break;
            }
        }
        return new GlyphBitmap(w, h, x0, y0, Accumulate());
    }

    private void Reset(int w, int h)
    {
        _w = w;
        _h = h;
        int n = (w + 2) * h; // two spare cells per row: deposits may land at x == w
        if (_acc.Length < n) _acc = new float[Math.Max(n, _acc.Length * 2)];
        else Array.Clear(_acc, 0, n);
    }

    private byte[] Accumulate()
    {
        var o = new byte[_w * _h];
        int stride = _w + 2;
        // Running sum along each row turns the per-cell deltas into coverage. Its sign follows the contour direction;
        // the magnitude, clamped to 1, gives the non-zero fill (overlapping same-direction contours saturate).
        for (int y = 0; y < _h; y++)
        {
            float acc = 0;
            int row = y * stride;
            int orow = y * _w;
            for (int x = 0; x < _w; x++)
            {
                acc += _acc[row + x];
                float a = MathF.Abs(acc);
                o[orow + x] = a >= 1f ? (byte)255 : (byte)(a * 255f + 0.5f);
            }
        }
        return o;
    }

    private void Quad(float x0, float y0, float cx, float cy, float x1, float y1)
    {
        // Number of segments from the curve's deviation from its chord (font-rs heuristic, ~0.1px error).
        // dd = p0 − 2c + p1 is the curve's constant second difference; the curve's midpoint lies |dd|/4 from the
        // chord's midpoint, so dev = |dd|² is 16 × that distance squared (pixels).
        float ddx = x0 - 2 * cx + x1, ddy = y0 - 2 * cy + y1;
        float dev = ddx * ddx + ddy * ddy;
        if (dev < 0.333f)
        {
            Line(x0, y0, x1, y1);
            return;
        }
        int n = 1 + (int)MathF.Floor(MathF.Sqrt(MathF.Sqrt(3f * dev)));
        float px = x0, py = y0;
        float inv = 1f / n;
        for (int i = 1; i <= n; i++)
        {
            float t = i * inv, mt = 1 - t;
            float x = mt * mt * x0 + 2 * mt * t * cx + t * t * x1;
            float y = mt * mt * y0 + 2 * mt * t * cy + t * t * y1;
            Line(px, py, x, y);
            px = x; py = y;
        }
    }

    /// <summary>Deposits the signed area of one line segment (pixel coordinates, y down).</summary>
    private void Line(float x0, float y0, float x1, float y1)
    {
        // Horizontal edges change no row's coverage. The rest are walked top to bottom, with dir = +1 for downward
        // and −1 for upward edges, so opposite sides of a filled shape cancel in the row sums.
        if (MathF.Abs(y0 - y1) <= 1e-6f) return;
        float dir;
        if (y0 < y1) dir = 1f;
        else
        {
            dir = -1f;
            (x0, x1) = (x1, x0);
            (y0, y1) = (y1, y0);
        }
        float dxdy = (x1 - x0) / (y1 - y0);
        float x = x0;
        if (y0 < 0) { x -= y0 * dxdy; y0 = 0; }
        int yStart = (int)y0;
        int yEnd = Math.Min(_h, (int)MathF.Ceiling(y1));
        int stride = _w + 2;
        float maxX = _w; // clamp guards against float drift outside the padded box
        // For each pixel row the edge covers a height dy, crossing x from xa to xb. Every pixel right of xb should gain
        // dy of coverage and every pixel left of xa none; the pixels in between gain the exact trapezoid area right
        // of the edge. Only the differences between neighbouring cells are stored, which Accumulate sums back up.
        for (int y = yStart; y < yEnd; y++)
        {
            int row = y * stride;
            float dy = MathF.Min(y + 1, y1) - MathF.Max(y, y0);
            float xnext = x + dxdy * dy;
            float d = dy * dir;
            float xa = Math.Clamp(MathF.Min(x, xnext), 0, maxX), xb = Math.Clamp(MathF.Max(x, xnext), 0, maxX);
            float xaFloor = MathF.Floor(xa);
            int xai = (int)xaFloor;
            float xbCeil = MathF.Ceiling(xb);
            int xbi = (int)xbCeil;
            if (xbi <= xai + 1)
            {
                // Segment stays within one pixel column: split by the mean x.
                float xmf = 0.5f * (xa + xb) - xaFloor;
                _acc[row + xai] += d - d * xmf;
                _acc[row + xai + 1] += d * xmf;
            }
            else
            {
                // Spans several columns: s = coverage gained per unit of x; a0 is the triangle in the first column,
                // am the one in the last, and the full columns between get s each.
                float s = 1f / (xb - xa);
                float xaf = xa - xaFloor;
                float a0 = 0.5f * s * (1 - xaf) * (1 - xaf);
                float xbf = xb - xbCeil + 1;
                float am = 0.5f * s * xbf * xbf;
                _acc[row + xai] += d * a0;
                if (xbi == xai + 2)
                {
                    _acc[row + xai + 1] += d * (1 - a0 - am);
                }
                else
                {
                    float a1 = s * (1.5f - xaf);
                    _acc[row + xai + 1] += d * (a1 - a0);
                    for (int xi = xai + 2; xi < xbi - 1; xi++) _acc[row + xi] += d * s;
                    float a2 = a1 + (xbi - xai - 3) * s;
                    _acc[row + xbi - 1] += d * (1 - a2 - am);
                }
                _acc[row + xbi] += d * am;
            }
            x = xnext;
        }
    }
}
