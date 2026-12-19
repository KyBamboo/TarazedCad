using System.Numerics;
using System.Runtime.InteropServices;
using TarazedCad.Platform.Graphics;
using TarazedCad.Platform.OpenGL;
using TarazedCad.Platform.Text;
using TarazedCad.Text;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Host;

/// <summary>
/// Batched OpenGL 3.3 core implementation of <see cref="IPainter"/>. All primitives go into one vertex stream drawn with a
/// single shader: rounded rectangles, circles and lines are analytic signed-distance shapes (exact anti-aliasing),
/// polylines and convex polygons use a one-pixel alpha fringe, text comes from <see cref="FontAtlas"/> glyph quads,
/// and images sample a user texture. Output is premultiplied alpha (blend ONE, ONE_MINUS_SRC_ALPHA).
/// Coordinates are logical pixels; <see cref="Scale"/> physical pixels per logical pixel. Rectangle edges are snapped to
/// the physical pixel grid so borders and dividers stay crisp. Strokes of rectangles lie inside the rectangle; strokes of
/// circles, arcs and lines are centred on the geometry.
/// Batches break on clip changes and image texture changes. Use only on the GL thread between <see cref="Begin"/> and <see cref="End"/>.
/// </summary>
public sealed unsafe class GlPainter : IPainter, IDisposable
{
    // ---------------------------------------------------------------- vertex format

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public float X, Y;       // physical pixels
        public float U, V;       // kind-specific: SDF local position / atlas texels / image uv
        public uint Color;       // RGBA bytes, straight alpha
        public float P0, P1, P2, P3; // SDF: half width, half height, stroke or blur, kind
        public float R0, R1, R2, R3; // SDF corner radii: top-left, top-right, bottom-right, bottom-left
    }

    // Primitive kinds, passed per vertex in P3 and branched on in the fragment shader: solid colour, signed-distance
    // rounded box (fills, strokes, circles, lines), blurred box (shadows), text from the UI atlas, image, gradient
    // (dithered against banding), text from the monospace atlas, and text on a warped quad.
    private const float KSolid = 0, KSdf = 1, KShadow = 2, KText = 3, KImage = 4, KGradient = 5, KTextMono = 6, KTextWarped = 7;

    // Vertex positions arrive in physical pixels with y down; the shader maps them to NDC (−1..1, y up).
    private const string VertexSource = @"
layout(location = 0) in vec2 aPos;
layout(location = 1) in vec2 aUV;
layout(location = 2) in vec4 aColor;
layout(location = 3) in vec4 aParam;
layout(location = 4) in vec4 aRadii;
uniform vec2 uHalfInv; // 2/width, 2/height of the framebuffer
out vec2 vUV;
out vec4 vColor;
flat out vec4 vParam;
flat out vec4 vRadii;
void main()
{
    gl_Position = vec4(aPos.x * uHalfInv.x - 1.0, 1.0 - aPos.y * uHalfInv.y, 0.0, 1.0);
    vUV = aUV; vColor = aColor; vParam = aParam; vRadii = aRadii;
}";

    // Fragment shader: works out a coverage (0–1) per kind, then outputs premultiplied colour (rgb × alpha, alpha).
    // sdRoundBox is the signed distance to a box with per-corner radii (negative inside); coverage 0.5 − distance
    // gives a one-pixel anti-aliased edge. A stroke of width t keeps only the band from −t to 0, just inside the
    // shape's edge.
    private const string FragmentSource = @"
in vec2 vUV;
in vec4 vColor;
flat in vec4 vParam;
flat in vec4 vRadii;
uniform sampler2D uAtlas;
uniform sampler2D uAtlasMono;
uniform sampler2D uImage;
uniform vec2 uAtlasInv;
uniform vec2 uAtlasMonoInv;
uniform float uTextGamma;
out vec4 oColor;

float sdRoundBox(vec2 p, vec2 b, vec4 r)
{
    float rad = p.x < 0.0 ? (p.y < 0.0 ? r.x : r.w) : (p.y < 0.0 ? r.y : r.z);
    vec2 q = abs(p) - b + rad;
    return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - rad;
}

float ditherNoise(vec2 fc)
{
    return fract(52.9829189 * fract(dot(fc, vec2(0.06711056, 0.00583715)))) - 0.5;
}

void main()
{
    int kind = int(vParam.w + 0.5);
    vec4 col = vColor;
    float cov = 1.0;
    if (kind == 1)
    {
        float sd = sdRoundBox(vUV, vParam.xy, vRadii);
        float t = vParam.z;
        if (t > 0.0) sd = abs(sd + t * 0.5) - t * 0.5;
        cov = clamp(0.5 - sd, 0.0, 1.0);
    }
    else if (kind == 2)
    {
        float sd = sdRoundBox(vUV, vParam.xy, vRadii);
        float blur = max(vParam.z, 0.5);
        cov = 1.0 - smoothstep(-blur, blur, sd);
    }
    else if (kind == 3)
    {
        cov = textureLod(uAtlas, vUV * uAtlasInv, 0.0).r;
        cov = pow(cov, uTextGamma);
    }
    else if (kind == 6)
    {
        cov = textureLod(uAtlasMono, vUV * uAtlasMonoInv, 0.0).r;
        cov = pow(cov, uTextGamma);
    }
    else if (kind == 7)
    {
        // Text on a transformed quad (ViewCube labels): the atlas is nearest-filtered, so sample it bilinearly here.
        vec2 p = vUV - 0.5;
        vec2 f = fract(p);
        ivec2 i = ivec2(floor(p));
        float a = texelFetch(uAtlas, i, 0).r, b = texelFetch(uAtlas, i + ivec2(1, 0), 0).r;
        float c = texelFetch(uAtlas, i + ivec2(0, 1), 0).r, d = texelFetch(uAtlas, i + ivec2(1, 1), 0).r;
        cov = pow(mix(mix(a, b, f.x), mix(c, d, f.x), f.y), uTextGamma);
    }
    else if (kind == 4)
    {
        col = textureLod(uImage, vUV, 0.0) * vColor;
    }
    else if (kind == 5)
    {
        col.rgb += ditherNoise(gl_FragCoord.xy) / 255.0;
    }
    float a = col.a * cov;
    oColor = vec4(col.rgb * a, a);
}";

    // ---------------------------------------------------------------- state

    private readonly FontAtlas _uiAtlas, _monoAtlas;
    private readonly bool _ownsAtlases;
    /// <summary>
    /// What draws the batches: OpenGL on the desktop, WebGL2 in the browser. Everything else here is plain C#.
    /// </summary>
    private readonly IPaintDevice _device;
    /// <summary>Textures created by <see cref="UpdateTexture"/>, by handle, with their sizes.</summary>
    private readonly Dictionary<int, (int Width, int Height)> _textures = new();
    /// <summary>Clip stack in logical pixels; the top entry is the current scissor rectangle.</summary>
    private readonly List<Rect> _clips = new();
    // The batch being built: vertices and indices (grown on demand), with the counts _vn and _in.
    private Vertex[] _v = new Vertex[4096];
    private uint[] _i = new uint[8192];
    private int _vn, _in;
    /// <summary>
    /// Image texture of the current batch (0 = the white texture); a different image starts a new batch.
    /// </summary>
    private int _imageTex;
    private int _fbW = 1, _fbH = 1;
    /// <summary>
    /// Current clip in physical pixels, top-left origin (glScissor counts from the bottom; converted when set).
    /// </summary>
    private int _clipX0, _clipY0, _clipX1 = 1, _clipY1 = 1;
    private bool _inFrame, _disposed;
    /// <summary>Font faces per (FontSize, mono) slot, built lazily and cleared when the scale changes.</summary>
    private readonly Face?[] _faces = new Face?[8];
    private readonly Dictionary<(string, int), Vec2f> _measureCache = new();
    private Vector2[] _scratch = new Vector2[64];
    private Vector2[] _scratch2 = new Vector2[64];
    // Triangle corner indices and the ear clipper's work list for concave polygons.
    private int[] _triIdx = new int[192];
    private int[] _earWork = new int[64];

    /// <summary>An atlas at one pixel size, with the line metrics in physical pixels.</summary>
    private sealed class Face
    {
        public FontAtlas Atlas = null!;
        public float PixelSize;
        public int LineHeightPx;
        public int BaselinePx;
        public bool Mono;
        public float TextKind;
    }

    /// <summary>Logical em size of <see cref="FontSize.Small"/>.</summary>
    public float SmallSize { get; set; } = 11f;
    /// <summary>Logical em size of <see cref="FontSize.Normal"/>.</summary>
    public float NormalSize { get; set; } = 13f;
    /// <summary>Logical em size of <see cref="FontSize.Large"/>.</summary>
    public float LargeSize { get; set; } = 16f;
    /// <summary>Logical em size of <see cref="FontSize.Title"/>.</summary>
    public float TitleSize { get; set; } = 20f;
    /// <summary>Monospace text is this many logical pixels smaller than proportional text of the same <see cref="FontSize"/>.</summary>
    public float MonoSizeDelta { get; set; } = 0.5f;
    /// <summary>Exponent applied to glyph coverage (below 1 makes text bolder, above 1 lighter).</summary>
    public float TextGamma { get; set; } = 1f;

    /// <summary>Physical pixels per logical pixel.</summary>
    public float Scale { get; private set; } = 1f;
    /// <summary>Number of draw calls issued since the last <see cref="Begin"/>.</summary>
    public int DrawCalls { get; private set; }
    /// <summary>Number of vertices submitted since the last <see cref="Begin"/>.</summary>
    public int VertexCount { get; private set; }

    /// <summary>The current clip rectangle in logical pixels.</summary>
    public Rect CurrentClip => _clips.Count > 0 ? _clips[^1] : new Rect(0, 0, _fbW / Scale, _fbH / Scale);

    /// <summary>The painter's two shaders, for a device that is not OpenGL 3.3 to adapt (the browser swaps the first line).</summary>
    public static (string Vertex, string Fragment) ShaderSources => (VertexSource, FragmentSource);
    /// <summary>Bytes in one vertex of a batch.</summary>
    public static int VertexStride => sizeof(Vertex);

    /// <summary>Creates a painter that uses the given font atlases (a GL context must be current).</summary>
    public GlPainter(FontAtlas uiAtlas, FontAtlas monoAtlas, bool ownsAtlases = false)
        : this(new GlPaintDevice(VertexSource, FragmentSource, sizeof(Vertex)), uiAtlas, monoAtlas, ownsAtlases) { }

    /// <summary>
    /// Creates a painter that draws through the given device (which it then owns), with font atlases whose
    /// textures that device can bind.
    /// </summary>
    public GlPainter(IPaintDevice device, FontAtlas uiAtlas, FontAtlas monoAtlas, bool ownsAtlases = false)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _uiAtlas = uiAtlas ?? throw new ArgumentNullException(nameof(uiAtlas));
        _monoAtlas = monoAtlas ?? throw new ArgumentNullException(nameof(monoAtlas));
        _ownsAtlases = ownsAtlases;
        _uiAtlas.Resetting += FlushBatch;
        _monoAtlas.Resetting += FlushBatch;
        _clips.Add(new Rect(0, 0, 1, 1));
    }

    /// <summary>Creates a painter with system fonts found by <see cref="FontLocator"/>.</summary>
    /// <exception cref="InvalidOperationException">When no usable TrueType font exists on the machine.</exception>
    public static GlPainter CreateWithSystemFonts()
    {
        var ui = FontLocator.LoadUiFont();
        if (ui == null)
            throw new InvalidOperationException("No usable TrueType UI font was found. Install one (Linux: apt install fonts-dejavu-core) or set " +
                                                FontLocator.UiFontEnvironmentVariable + " to a .ttf file.");
        var mono = FontLocator.LoadMonoFont() ?? ui;
        var fallbacks = FontLocator.LoadFallbackFonts();
        return new GlPainter(new FontAtlas(ui, fallbacks), new FontAtlas(mono, fallbacks), ownsAtlases: true);
    }

    // ---------------------------------------------------------------- frame

    /// <summary>Starts a frame on the default framebuffer and resets GL state for 2D drawing.</summary>
    /// <param name="fbWidth">Framebuffer width in physical pixels.</param>
    /// <param name="fbHeight">Framebuffer height in physical pixels.</param>
    /// <param name="scale">Physical pixels per logical pixel.</param>
    public void Begin(int fbWidth, int fbHeight, float scale)
    {
        _fbW = Math.Max(1, fbWidth);
        _fbH = Math.Max(1, fbHeight);
        scale = Math.Clamp(scale, 0.25f, 8f);
        if (MathF.Abs(scale - Scale) > 1e-4f)
        {
            Scale = scale;
            Array.Clear(_faces);
            _measureCache.Clear();
        }
        _vn = _in = 0;
        _imageTex = 0;
        DrawCalls = 0; VertexCount = 0;
        _clips.Clear();
        _clips.Add(new Rect(0, 0, _fbW / Scale, _fbH / Scale));
        _inFrame = true;
        ApplyFrameState();
        ApplyClip();
    }

    /// <summary>
    /// The painter's GL state: default framebuffer, premultiplied-alpha blending, scissor clipping, no depth. Set at the
    /// start of the frame and again before every batch: GPU passes can run in the middle of a UI frame (viewport picking
    /// on mouse move renders into its own framebuffer and resets the state for 3D drawing), and drawing the rest of the
    /// frame with their state made every frame with mouse movement look different from the next one (flicker).
    /// </summary>
    private void ApplyFrameState() => _device.FrameState(_fbW, _fbH);

    /// <summary>Flushes pending geometry and leaves GL in a neutral state.</summary>
    public void End()
    {
        FlushBatch();
        _inFrame = false;
        _device.EndFrame();
    }

    /// <summary>Releases GL objects.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _uiAtlas.Resetting -= FlushBatch;
        _monoAtlas.Resetting -= FlushBatch;
        _textures.Clear();
        _device.Dispose();
        if (_ownsAtlases) { _uiAtlas.Dispose(); _monoAtlas.Dispose(); }
    }

    private void FlushBatch()
    {
        if (_in == 0 || !_inFrame) { _vn = _in = 0; return; }
        // Glyphs rasterised since the last batch are copied into the atlas textures first.
        _uiAtlas.Upload();
        _monoAtlas.Upload();
        ApplyFrameState();
        // One call to the device a batch: the clip (glScissor counts y from the bottom of the framebuffer), the
        // three textures (UI atlas, this batch's image or the white texture, monospace atlas), and the geometry.
        var batch = new PaintBatch(_fbW, _fbH, _clipX0, _fbH - _clipY1, _clipX1 - _clipX0, _clipY1 - _clipY0,
            _uiAtlas.Texture.Handle, _imageTex != 0 ? _imageTex : _device.White, _monoAtlas.Texture.Handle,
            _uiAtlas.Width, _uiAtlas.Height, _monoAtlas.Width, _monoAtlas.Height, TextGamma);
        _device.Draw(batch, MemoryMarshal.AsBytes(new ReadOnlySpan<Vertex>(_v, 0, _vn)), new ReadOnlySpan<uint>(_i, 0, _in));
        DrawCalls++;
        VertexCount += _vn;
        _vn = _in = 0;
    }

    private void ApplyClip()
    {
        var r = CurrentClip;
        _clipX0 = Math.Clamp((int)MathF.Round(r.X * Scale), 0, _fbW);
        _clipY0 = Math.Clamp((int)MathF.Round(r.Y * Scale), 0, _fbH);
        _clipX1 = Math.Clamp((int)MathF.Round(r.Right * Scale), _clipX0, _fbW);
        _clipY1 = Math.Clamp((int)MathF.Round(r.Bottom * Scale), _clipY0, _fbH);
        _device.Scissor(_clipX0, _fbH - _clipY1, _clipX1 - _clipX0, _clipY1 - _clipY0);
    }

    public void PushClip(Rect r)
    {
        // Clips nest by intersection; the batch is flushed only when the scissor really changes.
        var next = CurrentClip.Intersect(r);
        if (!next.Equals(CurrentClip)) FlushBatch();
        _clips.Add(next);
        ApplyClip();
    }

    public void PopClip()
    {
        if (_clips.Count <= 1) return;
        var prev = CurrentClip;
        _clips.RemoveAt(_clips.Count - 1);
        if (!prev.Equals(CurrentClip)) FlushBatch();
        ApplyClip();
    }

    // ---------------------------------------------------------------- buffer helpers

    private void Reserve(int vertices, int indices)
    {
        if (_vn + vertices > _v.Length) Array.Resize(ref _v, Math.Max(_v.Length * 2, _vn + vertices));
        if (_in + indices > _i.Length) Array.Resize(ref _i, Math.Max(_i.Length * 2, _in + indices));
    }

    /// <summary>Colour as RGBA bytes in one uint (R in the low byte), its alpha optionally scaled.</summary>
    private static uint Pack(Col c, float alphaMul = 1f)
    {
        uint a = alphaMul >= 1f ? c.A : (uint)Math.Clamp((int)(c.A * alphaMul + 0.5f), 0, 255);
        return c.R | ((uint)c.G << 8) | ((uint)c.B << 16) | (a << 24);
    }

    private static Vertex V(float x, float y, uint color, float kind, float u = 0, float v = 0) =>
        new() { X = x, Y = y, U = u, V = v, Color = color, P3 = kind };

    private void AddQuad(in Vertex a, in Vertex b, in Vertex c, in Vertex d)
    {
        Reserve(4, 6);
        int o = _vn;
        _v[o] = a; _v[o + 1] = b; _v[o + 2] = c; _v[o + 3] = d;
        _vn += 4;
        _i[_in++] = (uint)o; _i[_in++] = (uint)(o + 1); _i[_in++] = (uint)(o + 2);
        _i[_in++] = (uint)o; _i[_in++] = (uint)(o + 2); _i[_in++] = (uint)(o + 3);
    }

    /// <summary>
    /// Bounding-box test against the current clip (physical pixels): skips geometry the scissor would remove.
    /// </summary>
    private bool Visible(float x0, float y0, float x1, float y1) =>
        x1 > _clipX0 && x0 < _clipX1 && y1 > _clipY0 && y0 < _clipY1 && _clipX1 > _clipX0 && _clipY1 > _clipY0;

    /// <summary>Rounds a logical coordinate to a physical pixel boundary.</summary>
    private float Snap(float logical) => MathF.Round(logical * Scale);

    // ---------------------------------------------------------------- rectangles

    public void FillRect(Rect r, Col c)
    {
        if (c.A == 0) return;
        if (!SnapRect(r, out var x0, out var y0, out var x1, out var y1) || !Visible(x0, y0, x1, y1)) return;
        var col = Pack(c);
        AddQuad(V(x0, y0, col, KSolid), V(x1, y0, col, KSolid), V(x1, y1, col, KSolid), V(x0, y1, col, KSolid));
    }

    public void GradientRect(Rect r, Col top, Col bottom)
    {
        if (top.A == 0 && bottom.A == 0) return;
        if (!SnapRect(r, out var x0, out var y0, out var x1, out var y1) || !Visible(x0, y0, x1, y1)) return;
        uint ct = Pack(top), cb = Pack(bottom);
        AddQuad(V(x0, y0, ct, KGradient), V(x1, y0, ct, KGradient), V(x1, y1, cb, KGradient), V(x0, y1, cb, KGradient));
    }

    private bool SnapRect(Rect r, out float x0, out float y0, out float x1, out float y1)
    {
        x0 = Snap(r.X); y0 = Snap(r.Y); x1 = Snap(r.Right); y1 = Snap(r.Bottom);
        if (r.W <= 0 || r.H <= 0) return false;
        if (x1 <= x0) x1 = x0 + 1; // hairlines never vanish
        if (y1 <= y0) y1 = y0 + 1;
        return true;
    }

    public void FillRoundRect(Rect r, float radius, Col c, Corners corners = Corners.All) => RoundRect(r, radius, c, corners, 0f);

    public void StrokeRoundRect(Rect r, float radius, float thickness, Col c, Corners corners = Corners.All)
    {
        if (thickness <= 0) return;
        float tp = thickness * Scale;
        if (tp >= 0.75f) tp = MathF.Max(1f, MathF.Round(tp)); // whole-pixel borders stay crisp
        RoundRect(r, radius, c, corners, tp);
    }

    private void RoundRect(Rect r, float radius, Col c, Corners corners, float strokePx)
    {
        if (c.A == 0) return;
        if (!SnapRect(r, out var x0, out var y0, out var x1, out var y1) || !Visible(x0, y0, x1, y1)) return;
        float w = x1 - x0, h = y1 - y0;
        float rad = Math.Min(radius * Scale, Math.Min(w, h) * 0.5f);
        var col = Pack(c);
        // Square corners: plain quads (a stroke as four edge strips), no distance field needed.
        if (rad < 0.5f || corners == Corners.None)
        {
            if (strokePx <= 0) { AddQuad(V(x0, y0, col, KSolid), V(x1, y0, col, KSolid), V(x1, y1, col, KSolid), V(x0, y1, col, KSolid)); return; }
            float t = Math.Min(strokePx, Math.Min(w, h) * 0.5f);
            SolidQuad(x0, y0, x1, y0 + t, col);
            SolidQuad(x0, y1 - t, x1, y1, col);
            SolidQuad(x0, y0 + t, x0 + t, y1 - t, col);
            SolidQuad(x1 - t, y0 + t, x1, y1 - t, col);
            return;
        }
        float cx = (x0 + x1) * 0.5f, cy = (y0 + y1) * 0.5f, hw = w * 0.5f, hh = h * 0.5f;
        float tl = (corners & Corners.TopLeft) != 0 ? rad : 0, tr = (corners & Corners.TopRight) != 0 ? rad : 0;
        float br = (corners & Corners.BottomRight) != 0 ? rad : 0, bl = (corners & Corners.BottomLeft) != 0 ? rad : 0;
        SdfQuad(cx, cy, hw, hh, 1f, col, strokePx, tl, tr, br, bl, KSdf);
    }

    private void SolidQuad(float x0, float y0, float x1, float y1, uint col)
    {
        if (x1 <= x0 || y1 <= y0) return;
        AddQuad(V(x0, y0, col, KSolid), V(x1, y0, col, KSolid), V(x1, y1, col, KSolid), V(x0, y1, col, KSolid));
    }

    /// <summary>Axis-aligned SDF quad around a box centred at (cx, cy), grown by <paramref name="margin"/> pixels.</summary>
    private void SdfQuad(float cx, float cy, float hw, float hh, float margin, uint col, float p2, float r0, float r1, float r2, float r3, float kind)
    {
        float mx = hw + margin, my = hh + margin;
        Vertex Mk(float sx, float sy) => new()
        {
            X = cx + sx * mx, Y = cy + sy * my, U = sx * mx, V = sy * my, Color = col,
            P0 = hw, P1 = hh, P2 = p2, P3 = kind, R0 = r0, R1 = r1, R2 = r2, R3 = r3,
        };
        AddQuad(Mk(-1, -1), Mk(1, -1), Mk(1, 1), Mk(-1, 1));
    }

    public void Shadow(Rect r, float radius, float blur, Col c)
    {
        if (c.A == 0 || blur <= 0 || r.W <= 0 || r.H <= 0) return;
        float s = Scale, b = blur * s;
        // The shadow is shifted down by a quarter of the blur and its quad grown by the blur radius.
        float x0 = r.X * s, y0 = r.Y * s + b * 0.25f, x1 = r.Right * s, y1 = r.Bottom * s + b * 0.25f;
        if (!Visible(x0 - b, y0 - b, x1 + b, y1 + b)) return;
        float hw = (x1 - x0) * 0.5f, hh = (y1 - y0) * 0.5f;
        float rad = Math.Min(radius * s, Math.Min(hw, hh));
        SdfQuad((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, hw, hh, b + 1f, Pack(c), b, rad, rad, rad, rad, KShadow);
    }

    // ---------------------------------------------------------------- circles & lines

    public void FillCircle(Vec2f center, float radius, Col c)
    {
        if (c.A == 0 || radius <= 0) return;
        float s = Scale, rp = radius * s, cx = center.X * s, cy = center.Y * s;
        if (!Visible(cx - rp - 1, cy - rp - 1, cx + rp + 1, cy + rp + 1)) return;
        // A circle is a rounded box whose corner radii equal its half size.
        SdfQuad(cx, cy, rp, rp, 1f, Pack(c), 0f, rp, rp, rp, rp, KSdf);
    }

    public void StrokeCircle(Vec2f center, float radius, float thickness, Col c)
    {
        if (c.A == 0 || radius <= 0 || thickness <= 0) return;
        // Outer radius r + t/2 with a band of width t: the stroke is centred on the circle.
        float s = Scale, t = thickness * s, outer = radius * s + t * 0.5f, cx = center.X * s, cy = center.Y * s;
        if (!Visible(cx - outer - 1, cy - outer - 1, cx + outer + 1, cy + outer + 1)) return;
        SdfQuad(cx, cy, outer, outer, 1f, Pack(c), Math.Min(t, outer * 2f), outer, outer, outer, outer, KSdf);
    }

    public void Line(Vec2f a, Vec2f b, float thickness, Col c)
    {
        if (c.A == 0 || thickness <= 0) return;
        float s = Scale, t = thickness * s;
        float ax = a.X * s, ay = a.Y * s, bx = b.X * s, by = b.Y * s;
        float dx = bx - ax, dy = by - ay;
        if (MathF.Abs(dy) < 0.02f && MathF.Abs(dx) >= 0.02f && t >= 0.75f)
        {
            // Horizontal: put both edges on pixel boundaries.
            int n = Math.Max(1, (int)MathF.Round(t));
            t = n;
            // An odd width centres on a pixel centre (k + 0.5), an even width on a pixel boundary: both edges land on
            // whole pixels.
            ay = by = (n & 1) == 1 ? MathF.Floor((ay + by) * 0.5f) + 0.5f : MathF.Round((ay + by) * 0.5f);
            ax = MathF.Round(ax); bx = MathF.Round(bx);
            dx = bx - ax; dy = 0;
        }
        else if (MathF.Abs(dx) < 0.02f && MathF.Abs(dy) >= 0.02f && t >= 0.75f)
        {
            int n = Math.Max(1, (int)MathF.Round(t));
            t = n;
            ax = bx = (n & 1) == 1 ? MathF.Floor((ax + bx) * 0.5f) + 0.5f : MathF.Round((ax + bx) * 0.5f);
            ay = MathF.Round(ay); by = MathF.Round(by);
            dx = 0; dy = by - ay;
        }
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1e-3f)
        {
            // Degenerate: a dot.
            SdfQuad(ax, ay, t * 0.5f, t * 0.5f, 1f, Pack(c), 0f, t * 0.5f, t * 0.5f, t * 0.5f, t * 0.5f, KSdf);
            return;
        }
        // A general line is a box turned along the segment: half length hl, half thickness ht, the quad grown by 1 px
        // for the anti-aliased fringe; U, V are positions in the segment's own axes. The ends are square (butt caps).
        float ux = dx / len, uy = dy / len, nx = -uy, ny = ux;
        float mx = (ax + bx) * 0.5f, my = (ay + by) * 0.5f;
        float hl = len * 0.5f, ht = t * 0.5f, ml = hl + 1f, mt = ht + 1f;
        float minX = Math.Min(ax, bx) - mt - 1, maxX = Math.Max(ax, bx) + mt + 1, minY = Math.Min(ay, by) - mt - 1, maxY = Math.Max(ay, by) + mt + 1;
        if (!Visible(minX, minY, maxX, maxY)) return;
        uint col = Pack(c);
        Vertex Mk(float su, float sn) => new()
        {
            X = mx + ux * su * ml + nx * sn * mt, Y = my + uy * su * ml + ny * sn * mt, U = su * ml, V = sn * mt, Color = col,
            P0 = hl, P1 = ht, P2 = 0, P3 = KSdf,
        };
        AddQuad(Mk(-1, -1), Mk(1, -1), Mk(1, 1), Mk(-1, 1));
    }

    public void Polyline(ReadOnlySpan<Vec2f> points, float thickness, Col c, bool closed = false)
    {
        if (c.A == 0 || thickness <= 0 || points.Length < 2) return;
        if (points.Length == 2 && !closed) { Line(points[0], points[1], thickness, c); return; }
        int n = 0;
        EnsureScratch(points.Length);
        float s = Scale;
        for (int i = 0; i < points.Length; i++)
        {
            var p = new Vector2(points[i].X * s, points[i].Y * s);
            // Points within 0.01 px of the previous one are dropped (their direction would be undefined).
            if (n > 0 && Vector2.DistanceSquared(_scratch[n - 1], p) < 1e-4f) continue;
            _scratch[n++] = p;
        }
        if (closed && n > 1 && Vector2.DistanceSquared(_scratch[0], _scratch[n - 1]) < 1e-4f) n--;
        StrokePath(_scratch, n, thickness * s, c, closed);
    }

    private void EnsureScratch(int n)
    {
        if (_scratch.Length < n) _scratch = new Vector2[Math.Max(n, _scratch.Length * 2)];
        if (_scratch2.Length < n) _scratch2 = new Vector2[Math.Max(n, _scratch2.Length * 2)];
    }

    /// <summary>
    /// Strokes a path in physical pixels with mitred joins. Each path point emits four vertices: an outer fringe vertex
    /// (alpha 0), an inner vertex (alpha 1) on each side, which gives a one pixel anti-aliased edge without overdraw.
    /// </summary>
    private void StrokePath(Vector2[] p, int n, float thickness, Col c, bool closed)
    {
        if (n < 2) return;
        float alphaMul = 1f;
        // Sub-pixel lines are drawn 1 px wide with proportionally less alpha, so thin lines fade instead of breaking
        // up.
        if (thickness < 1f) { alphaMul = Math.Max(thickness, 0.05f); thickness = 1f; }
        float half = thickness * 0.5f, inner = Math.Max(0f, half - 0.5f), outer = half + 0.5f;

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            minX = Math.Min(minX, p[i].X); maxX = Math.Max(maxX, p[i].X);
            minY = Math.Min(minY, p[i].Y); maxY = Math.Max(maxY, p[i].Y);
        }
        float m = outer * 3f + 1f;
        if (!Visible(minX - m, minY - m, maxX + m, maxY + m)) return;

        int segs = closed ? n : n - 1;
        Reserve(n * 4, segs * 18);
        uint colInner = Pack(c, alphaMul), colOuter = Pack(c.WithAlpha((byte)0));
        int baseV = _vn;
        for (int i = 0; i < n; i++)
        {
            Vector2 cur = p[i];
            Vector2 dPrev = default, dNext = default;
            bool hasPrev = closed || i > 0, hasNext = closed || i < n - 1;
            if (hasPrev) dPrev = Vector2.Normalize(cur - p[(i - 1 + n) % n]);
            if (hasNext) dNext = Vector2.Normalize(p[(i + 1) % n] - cur);
            if (!hasPrev) dPrev = dNext;
            if (!hasNext) dNext = dPrev;
            var nPrev = new Vector2(-dPrev.Y, dPrev.X);
            var nNext = new Vector2(-dNext.Y, dNext.X);
            var mid = nPrev + nNext;
            float len2 = mid.LengthSquared();
            Vector2 off; // unit-distance miter offset
            if (len2 < 1e-4f) off = nNext;
            else
            {
                // nPrev + nNext has length 2·cos(θ/2) for a turn of θ; scaling by 2 / |mid|² gives the mitre offset,
                // of length 1 / cos(θ/2). Capping the factor at 2.5 keeps very sharp corners from spiking (their
                // offset shrinks instead).
                float k = Math.Min(2f / len2, 2.5f);
                off = mid * k;
            }
            _v[_vn++] = V2(cur + off * outer, colOuter);
            _v[_vn++] = V2(cur + off * inner, colInner);
            _v[_vn++] = V2(cur - off * inner, colInner);
            _v[_vn++] = V2(cur - off * outer, colOuter);
        }
        for (int i = 0; i < segs; i++)
        {
            int a = baseV + i * 4, b = baseV + ((i + 1) % n) * 4;
            // Three quads per segment (fringe, core, fringe) join the four vertices of neighbouring points.
            for (int k = 0; k < 3; k++)
            {
                _i[_in++] = (uint)(a + k); _i[_in++] = (uint)(a + k + 1); _i[_in++] = (uint)(b + k + 1);
                _i[_in++] = (uint)(a + k); _i[_in++] = (uint)(b + k + 1); _i[_in++] = (uint)(b + k);
            }
        }
    }

    private static Vertex V2(Vector2 p, uint color) => new() { X = p.X, Y = p.Y, Color = color, P3 = KSolid };

    public void Arc(Vec2f center, float radius, float a0, float a1, float thickness, Col c)
    {
        if (c.A == 0 || radius <= 0 || thickness <= 0) return;
        if (a1 < a0) (a0, a1) = (a1, a0);
        float sweep = a1 - a0;
        if (sweep <= 1e-5f) return;
        bool closed = sweep >= MathF.Tau - 1e-3f;
        if (closed) sweep = MathF.Tau;
        float rp = radius * Scale;
        // Angle step whose chord strays at most 0.15 px from the true arc (sagitta r·(1 − cos(step / 2)) = 0.15).
        float step = 2f * MathF.Acos(Math.Clamp(1f - 0.15f / Math.Max(rp, 0.3f), -1f, 1f));
        int segs = Math.Clamp((int)MathF.Ceiling(sweep / Math.Max(step, 0.02f)), 2, 512);
        int count = closed ? segs : segs + 1;
        EnsureScratch(count);
        float cx = center.X * Scale, cy = center.Y * Scale;
        for (int i = 0; i < count; i++)
        {
            float a = a0 + sweep * i / segs;
            _scratch[i] = new Vector2(cx + MathF.Cos(a) * rp, cy + MathF.Sin(a) * rp);
        }
        StrokePath(_scratch, count, thickness * Scale, c, closed);
    }

    // ---------------------------------------------------------------- polygons

    public void FillTriangle(Vec2f a, Vec2f b, Vec2f c, Col col)
    {
        Span<Vec2f> pts = stackalloc Vec2f[3] { a, b, c };
        FillPolygon(pts, col);
    }

    public void FillPolygon(ReadOnlySpan<Vec2f> points, Col c)
    {
        int n = points.Length;
        if (c.A == 0 || n < 3) return;
        EnsureScratch(n);
        float s = Scale, area = 0;
        for (int i = 0; i < n; i++) _scratch[i] = new Vector2(points[i].X * s, points[i].Y * s);
        for (int i = 0; i < n; i++)
        {
            // Twice the signed area (shoelace formula) gives the winding.
            var p = _scratch[i]; var q = _scratch[(i + 1) % n];
            area += p.X * q.Y - q.X * p.Y;
        }
        if (MathF.Abs(area) < 1e-3f) return;
        if (area < 0) Array.Reverse(_scratch, 0, n); // make the winding consistent for outward normals

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            minX = Math.Min(minX, _scratch[i].X); maxX = Math.Max(maxX, _scratch[i].X);
            minY = Math.Min(minY, _scratch[i].Y); maxY = Math.Max(maxY, _scratch[i].Y);
        }
        if (!Visible(minX - 2, minY - 2, maxX + 2, maxY + 2)) return;

        Reserve(n * 2, (n - 2) * 3 + n * 6);
        uint colIn = Pack(c), colOut = Pack(c.WithAlpha((byte)0));
        int baseV = _vn;
        for (int i = 0; i < n; i++)
        {
            var prev = _scratch[(i - 1 + n) % n]; var cur = _scratch[i]; var next = _scratch[(i + 1) % n];
            var e0 = Vector2.Normalize(cur - prev); var e1 = Vector2.Normalize(next - cur);
            if (float.IsNaN(e0.X) || float.IsNaN(e1.X)) { e0 = e1 = new Vector2(1, 0); }
            // outward normal for positive-area winding is (dy, -dx)
            var n0 = new Vector2(e0.Y, -e0.X); var n1 = new Vector2(e1.Y, -e1.X);
            var mid = n0 + n1;
            float len2 = mid.LengthSquared();
            Vector2 off = len2 < 1e-4f ? n1 : mid * Math.Min(2f / len2, 3f);
            // Each corner gets an inner vertex half a pixel inside (full alpha) and an outer one half a pixel outside
            // (alpha 0).
            _v[_vn++] = V2(cur - off * 0.5f, colIn);
            _v[_vn++] = V2(cur + off * 0.5f, colOut);
        }
        // The inner vertices are filled as a triangle fan when the polygon is convex (the common case: one pass, no
        // extra work), else by ear clipping, which a fan cannot replace (it would fill the notches of an arrow or a
        // cross). A ring of quads around it forms the anti-aliased fringe.
        var outline = new ReadOnlySpan<Vector2>(_scratch, 0, n);
        if (PolygonFill.IsConvex(outline))
        {
            for (int i = 2; i < n; i++)
            {
                _i[_in++] = (uint)baseV; _i[_in++] = (uint)(baseV + (i - 1) * 2); _i[_in++] = (uint)(baseV + i * 2);
            }
        }
        else
        {
            if (_triIdx.Length < (n - 2) * 3) _triIdx = new int[Math.Max((n - 2) * 3, _triIdx.Length * 2)];
            if (_earWork.Length < n) _earWork = new int[Math.Max(n, _earWork.Length * 2)];
            int count = PolygonFill.Triangulate(outline, _triIdx, _earWork);
            for (int k = 0; k < count; k++) _i[_in++] = (uint)(baseV + _triIdx[k] * 2);
        }
        for (int i = 0; i < n; i++)
        {
            int a = baseV + i * 2, b = baseV + ((i + 1) % n) * 2;
            _i[_in++] = (uint)a; _i[_in++] = (uint)(a + 1); _i[_in++] = (uint)(b + 1);
            _i[_in++] = (uint)a; _i[_in++] = (uint)(b + 1); _i[_in++] = (uint)b;
        }
    }

    // ---------------------------------------------------------------- text

    private float SizeFor(FontSize size, bool mono)
    {
        float s = size switch { FontSize.Small => SmallSize, FontSize.Large => LargeSize, FontSize.Title => TitleSize, _ => NormalSize };
        return mono ? s - MonoSizeDelta : s;
    }

    private Face GetFace(FontSize size, bool mono)
    {
        int slot = (int)size * 2 + (mono ? 1 : 0);
        if (slot >= _faces.Length) slot = _faces.Length - 1;
        var f = _faces[slot];
        if (f != null) return f;
        var atlas = mono ? _monoAtlas : _uiAtlas;
        float px = SizeFor(size, mono) * Scale;
        var m = atlas.GetMetrics(px);
        // Line box: natural height but at least 1.2 em; the baseline sits so that capital letters are vertically centred in it.
        int lh = Math.Max(1, (int)MathF.Round(Math.Max(m.Ascent + m.Descent + m.LineGap, 1.2f * px)));
        int cap = Math.Max(1, (int)MathF.Round(m.CapHeight));
        int baseline = (int)MathF.Floor((lh + cap) * 0.5f + 0.5f);
        f = new Face { Atlas = atlas, PixelSize = px, LineHeightPx = lh, BaselinePx = baseline, Mono = mono, TextKind = mono ? KTextMono : KText };
        _faces[slot] = f;
        return f;
    }

    public float LineHeight(FontSize size = FontSize.Normal, bool mono = false) => GetFace(size, mono).LineHeightPx / Scale;

    public Vec2f MeasureText(string text, FontSize size = FontSize.Normal, bool mono = false)
    {
        if (string.IsNullOrEmpty(text)) return new Vec2f(0, 0);
        var f = GetFace(size, mono);
        var key = (text, (int)size * 2 + (mono ? 1 : 0));
        if (_measureCache.TryGetValue(key, out var cached)) return cached;
        float w = 0;
        int lines = 1;
        // Fast path without line breaks or tabs; otherwise walk the code points (tab = 4 spaces, kerning between
        // pairs).
        if (text.AsSpan().IndexOfAny('\n', '\t') < 0) w = f.Atlas.MeasureWidth(text, f.PixelSize);
        else
        {
            float cur = 0;
            int prev = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                int cp = rune.Value;
                if (cp == '\n') { w = Math.Max(w, cur); cur = 0; prev = 0; lines++; continue; }
                if (cp == '\t') { cur += f.Atlas.GetAdvance(' ', f.PixelSize) * 4; prev = 0; continue; }
                if (cp < 32) continue;
                if (prev != 0) cur += f.Atlas.GetKerning(prev, cp, f.PixelSize);
                cur += f.Atlas.GetAdvance(cp, f.PixelSize);
                prev = cp;
            }
            w = Math.Max(w, cur);
        }
        var result = new Vec2f(w / Scale, lines * f.LineHeightPx / Scale);
        if (_measureCache.Count > 8192) _measureCache.Clear();
        _measureCache[key] = result;
        return result;
    }

    public void Text(string text, float x, float y, Col c, FontSize size = FontSize.Normal, bool mono = false)
    {
        if (string.IsNullOrEmpty(text) || c.A == 0) return;
        var f = GetFace(size, mono);
        float top = MathF.Round(y * Scale);
        float startX = x * Scale;
        if (top > _clipY1 || startX > _clipX1 || _clipX1 <= _clipX0) return;
        // Cheap vertical reject for single-line strings.
        if (top + f.LineHeightPx < _clipY0 && text.IndexOf('\n') < 0) return;

        uint col = Pack(c);
        float baseline = top + f.BaselinePx;
        float pen = startX;
        int prev = 0;
        var atlas = f.Atlas;
        foreach (var rune in text.EnumerateRunes())
        {
            int cp = rune.Value;
            if (cp == '\n') { baseline += f.LineHeightPx; pen = startX; prev = 0; continue; }
            if (cp == '\t') { pen += atlas.GetAdvance(' ', f.PixelSize) * 4; prev = 0; continue; }
            if (cp < 32 || cp == 127) continue;
            if (prev != 0) pen += atlas.GetKerning(prev, cp, f.PixelSize);
            // Subpixel positioning: the pen's fractional position picks one of the glyph's shifted rasterisations
            // (phase), while the quad itself sits on a whole pixel.
            FontAtlas.SplitSubpixel(pen, out int whole, out int phase);
            var g = atlas.GetGlyph(cp, f.PixelSize, phase);
            pen += g.Advance;
            prev = cp;
            if (g.IsEmpty) continue;
            float gx0 = whole + g.OffsetX, gy0 = baseline + g.OffsetY, gx1 = gx0 + g.Width, gy1 = gy0 + g.Height;
            if (gx0 >= _clipX1) break;
            if (gx1 <= _clipX0 || gy1 <= _clipY0 || gy0 >= _clipY1) continue;
            // Atlas coordinates in texels; the shader scales them by 1 / atlas size.
            float u0 = g.X, v0 = g.Y, u1 = g.X + g.Width, v1 = g.Y + g.Height;
            AddQuad(V(gx0, gy0, col, f.TextKind, u0, v0), V(gx1, gy0, col, f.TextKind, u1, v0),
                    V(gx1, gy1, col, f.TextKind, u1, v1), V(gx0, gy1, col, f.TextKind, u0, v1));
        }
    }

    public void TextWarped(string text, FontSize size, Func<Vec2f, Vec2f> map, Col c)
    {
        if (string.IsNullOrEmpty(text) || c.A == 0) return;
        var f = GetFace(size, false);
        uint col = Pack(c);
        float s = Scale, pen = 0;
        int prev = 0;
        var atlas = f.Atlas;
        Vertex W(float x, float y, float u, float v)
        {
            // Glyph corners go through map in logical text pixels (origin at the line's top-left, y down); map returns
            // screen points.
            var q = map(new Vec2f(x / s, y / s));
            return V(q.X * s, q.Y * s, col, KTextWarped, u, v);
        }
        foreach (var rune in text.EnumerateRunes())
        {
            int cp = rune.Value;
            if (cp < 32 || cp == 127) continue;
            if (prev != 0) pen += atlas.GetKerning(prev, cp, f.PixelSize);
            var g = atlas.GetGlyph(cp, f.PixelSize, 0);
            float gx0 = MathF.Round(pen) + g.OffsetX, gy0 = f.BaselinePx + g.OffsetY;
            pen += g.Advance;
            prev = cp;
            if (g.IsEmpty) continue;
            float gx1 = gx0 + g.Width, gy1 = gy0 + g.Height;
            AddQuad(W(gx0, gy0, g.X, g.Y), W(gx1, gy0, g.X + g.Width, g.Y), W(gx1, gy1, g.X + g.Width, g.Y + g.Height), W(gx0, gy1, g.X, g.Y + g.Height));
        }
    }

    // ---------------------------------------------------------------- images & textures

    public void Image(int texture, Rect r, float u0, float v0, float u1, float v1, Col tint)
    {
        if (texture == 0 || tint.A == 0) return;
        if (!SnapRect(r, out var x0, out var y0, out var x1, out var y1) || !Visible(x0, y0, x1, y1)) return;
        // One image texture per batch: switching images flushes.
        if (texture != _imageTex)
        {
            FlushBatch();
            _imageTex = texture;
        }
        var col = Pack(tint);
        AddQuad(V(x0, y0, col, KImage, u0, v0), V(x1, y0, col, KImage, u1, v0), V(x1, y1, col, KImage, u1, v1), V(x0, y1, col, KImage, u0, v1));
    }

    public int UpdateTexture(int texture, byte[] rgba, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4) throw new ArgumentException("Pixel buffer does not match the texture size.", nameof(rgba));
        if (texture != 0 && texture == _imageTex) FlushBatch(); // pending quads must see the old contents
        if (texture == 0 || !_textures.TryGetValue(texture, out var size))
        {
            // Unknown or zero handle: a new texture (linear filtering, clamped edges), registered under its handle.
            texture = _device.CreateImage(width, height);
        }
        else if (size.Width != width || size.Height != height) _device.ResizeImage(texture, width, height);
        _textures[texture] = (width, height);
        _device.SetImage(texture, rgba.AsSpan(0, width * height * 4));
        return texture;
    }

    public void DeleteTexture(int texture)
    {
        if (!_textures.ContainsKey(texture)) return;
        if (texture == _imageTex) { FlushBatch(); _imageTex = 0; }
        _textures.Remove(texture);
        _device.DeleteImage(texture);
    }
}

/// <summary>Triangulation for <see cref="GlPainter.FillPolygon"/>: a convexity test and ear clipping.</summary>
/// <remarks>
/// Polygons are taken with a positive shoelace area (Σ x_i·y_(i+1) − x_(i+1)·y_i > 0), which the painter makes sure of;
/// then a convex corner turns with a positive cross product of its two edges.
/// </remarks>
internal static class PolygonFill
{
    private static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);

    /// <summary>
    /// True when no corner turns the wrong way (straight corners allowed), with a tolerance of a hundredth of a square
    /// pixel per corner for noise. A fan from the first point fills such a polygon exactly.
    /// </summary>
    public static bool IsConvex(ReadOnlySpan<Vector2> p)
    {
        int n = p.Length;
        for (int i = 0; i < n; i++)
            if (Cross(p[(i + n - 1) % n], p[i], p[(i + 1) % n]) < -1e-2f) return false;
        return true;
    }

    /// <summary>
    /// Ear clipping of a simple polygon: writes (n − 2) triangles as vertex indices into <paramref name="tris"/>
    /// (length ≥ 3(n − 2)) and returns how many indices it wrote; <paramref name="work"/> (length ≥ n) is scratch.
    /// </summary>
    /// <remarks>
    /// An ear is a convex (or straight) corner whose triangle has no other remaining corner strictly inside; cutting it
    /// off leaves a simple polygon one corner smaller. Corners on the triangle's edges do not block it, so runs of
    /// collinear points are clipped too. A polygon that crosses itself can run out of ears: the rest is then filled as
    /// a fan, as before. O(n²) on typical outlines; UI shapes have a few dozen points.
    /// </remarks>
    public static int Triangulate(ReadOnlySpan<Vector2> p, Span<int> tris, Span<int> work)
    {
        int n = p.Length, m = n, k = 0;
        if (n < 3) return 0;
        for (int i = 0; i < n; i++) work[i] = i;
        int at = 0, misses = 0;
        while (m > 3 && misses < m)
        {
            int ia = (at + m - 1) % m, ic = (at + 1) % m;
            int a = work[ia], b = work[at], c = work[ic];
            if (IsEar(p, work[..m], a, b, c))
            {
                tris[k++] = a; tris[k++] = b; tris[k++] = c;
                work[(at + 1)..m].CopyTo(work[at..]);
                m--;
                if (at >= m) at = 0;
                misses = 0;
            }
            else { at = (at + 1) % m; misses++; }
        }
        for (int i = 1; i + 1 < m; i++) { tris[k++] = work[0]; tris[k++] = work[i]; tris[k++] = work[i + 1]; }
        return k;
    }

    private static bool IsEar(ReadOnlySpan<Vector2> p, ReadOnlySpan<int> remaining, int a, int b, int c)
    {
        var pa = p[a]; var pb = p[b]; var pc = p[c];
        if (Cross(pa, pb, pc) < 0) return false;
        foreach (var v in remaining)
        {
            if (v == a || v == b || v == c) continue;
            var q = p[v];
            if (q == pa || q == pb || q == pc) continue;
            // Strictly inside: on the left of all three edges.
            if (Cross(pa, pb, q) > 0 && Cross(pb, pc, q) > 0 && Cross(pc, pa, q) > 0) return false;
        }
        return true;
    }
}
