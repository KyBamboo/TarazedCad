using System.Numerics;
using System.Runtime.CompilerServices;
using TarazedCad.Imaging;

namespace TarazedCad.Rendering;

/// <summary>
/// Ray-traced illustration styles (<see cref="RenderStyle.Cartoon"/>, <see cref="RenderStyle.Technical"/>,
/// <see cref="RenderStyle.Blueprint"/>, <see cref="RenderStyle.Sketch"/>), rendered progressively through the same
/// passes, tiles and film as the path tracer.
/// <para>
/// Every sample traces a camera ray (jittered, with depth of field) and, for the lines, four probe rays offset by half
/// the line width in directions rotated per sample. A probe that lands on something else — the background, another part,
/// a surface at another depth, or another B-rep face meeting this one at more than the crease angle — puts the sample
/// on a line. Averaging the samples gives anti-aliased outlines of the requested width wherever the geometry changes,
/// exactly, at any resolution, with no screen-space buffers. Shading uses one key light from above the camera's left
/// shoulder with ray-traced shadows (glass lets light through); the studio backdrop only catches ground shadows.
/// </para>
/// Colours are linear and display-referred: the image is shown without exposure or a tone curve.
/// </summary>
[SkipLocalsInit]
internal sealed class StyleIntegrator
{
    private const float Far = 1e30f;
    private const int MaxGlassLayers = 3;

    private readonly PreparedScene _s;
    private readonly RenderStyle _style;
    private readonly StyleOptions _o;
    private readonly Vector3 _bg, _line, _key, _paper;
    private readonly float _radius, _cosCrease, _pixelScale;
    private readonly bool _transparent;
    private readonly Vector3[] _shadowTransmit;

    public StyleIntegrator(PreparedScene scene, RenderSettings st)
    {
        _s = scene;
        _style = st.Style;
        _o = st.StyleOptions;
        _transparent = st.TransparentBackground;
        // Line widths and hatch spacing are given for an 800-pixel-high image and scale with the output.
        _pixelScale = Math.Max(0.25f, st.Height / 800f);
        _radius = Math.Max(0f, _o.LineWidth) * 0.5f * _pixelScale;
        // Crease angle (degrees) between two faces' normals beyond which their shared edge is drawn; stored as a
        // cosine.
        _cosCrease = MathF.Cos(Math.Clamp(_o.CreaseAngle, 1f, 179f) * MathF.PI / 180f);
        _bg = Lin(_o.Background ?? DefaultBackground(_style));
        _line = Lin(_o.LineColor ?? DefaultLine(_style));
        _paper = _bg;
        var cam = scene.Camera;
        _key = KeyDirection(cam.Fwd, cam.Up, _o.LightAzimuth, _o.LightElevation, _o.LightFollowsCamera);
        // Shadow rays pass through glass, a little dimmed.
        _shadowTransmit = scene.Materials.Select(m => m.IsTransmissive ? Vector3.Clamp(m.RefractionTint * 0.85f, Vector3.Zero, Vector3.One) : Vector3.Zero).ToArray();
    }

    /// <summary>
    /// World direction towards the key light. Azimuth is measured in the horizontal plane from the side the camera is on
    /// (0°; negative = left, positive = right, ±180° = behind the model), using the camera's horizontal heading (its up
    /// vector's when it looks straight down) or, when the light does not follow the camera, the world front (looking +Y).
    /// Elevation is above the horizontal. The same convention places the studio key light (<see cref="PhotoBoxEnvironment.KeyAzimuth"/>).
    /// </summary>
    public static Vector3 KeyDirection(Vector3 camFwd, Vector3 camUp, float azimuthDeg, float elevationDeg, bool followCamera)
    {
        var f = Vector3.UnitY;
        if (followCamera)
        {
            var h = new Vector3(camFwd.X, camFwd.Y, 0);
            if (h.LengthSquared() < 1e-6f) h = new Vector3(camUp.X, camUp.Y, 0);
            if (h.LengthSquared() > 1e-12f) f = Vector3.Normalize(h);
        }
        var right = Vector3.Normalize(Vector3.Cross(f, Vector3.UnitZ));
        float az = azimuthDeg * MathF.PI / 180f, el = Math.Clamp(elevationDeg, -89f, 89.9f) * MathF.PI / 180f;
        // Azimuth 0 points back towards the camera's side of the model (-f); positive azimuths turn towards its
        // right.
        var horizontal = -f * MathF.Cos(az) + right * MathF.Sin(az);
        return Vector3.Normalize(horizontal * MathF.Cos(el) + Vector3.UnitZ * MathF.Sin(el));
    }

    public static ColorRgba DefaultBackground(RenderStyle s) => s switch
    {
        RenderStyle.Cartoon => ColorRgba.FromHex("#F3F1EC"),
        RenderStyle.Technical => ColorRgba.White,
        RenderStyle.Blueprint => ColorRgba.FromHex("#1C4C8C"),
        RenderStyle.Sketch => ColorRgba.FromHex("#F5F0E4"),
        _ => ColorRgba.White,
    };

    public static ColorRgba DefaultLine(RenderStyle s) => s switch
    {
        RenderStyle.Blueprint => ColorRgba.FromHex("#F2F7FF"),
        RenderStyle.Sketch => ColorRgba.FromHex("#2E2D33"),
        RenderStyle.Technical => ColorRgba.FromHex("#121212"),
        _ => ColorRgba.FromHex("#1B1A1F"),
    };

    private static Vector3 Lin(ColorRgba c) => new(MathF.Max(0, c.R), MathF.Max(0, c.G), MathF.Max(0, c.B));

    /// <summary>What a ray hits, as far as lines and shading need it.</summary>
    private struct Hit
    {
        public bool Model;            // a part (not the backdrop, not nothing)
        public bool Backdrop;
        public int Obj, Face, Prim;
        public float T, B1, B2;
        public Vector3 P, Ng;         // geometric normal facing the ray
    }

    private Hit Probe(Vector3 o, Vector3 d, ref long rays)
    {
        var h = new Hit { Obj = -2, Face = -1, Prim = -1 };
        float t = Far;
        rays++;
        if (!_s.Bvh.Intersect(o, d, ref t, out int prim, out float b1, out float b2)) return h;
        var v = _s.Bvh.Vertices; int vi = prim * 9;
        var v0 = new Vector3(v[vi], v[vi + 1], v[vi + 2]);
        var v1 = new Vector3(v[vi + 3], v[vi + 4], v[vi + 5]);
        var v2 = new Vector3(v[vi + 6], v[vi + 7], v[vi + 8]);
        var ng = Vector3.Normalize(Vector3.Cross(v1 - v0, v2 - v0));
        if (Vector3.Dot(ng, d) > 0) ng = -ng;
        h.Prim = prim; h.T = t; h.B1 = b1; h.B2 = b2;
        h.P = o + d * t; h.Ng = ng;
        h.Obj = _s.TriObject[prim]; h.Face = _s.TriFace[prim];
        h.Backdrop = h.Obj < 0;
        h.Model = !h.Backdrop;
        return h;
    }

    /// <summary>
    /// How strongly the sample at <paramref name="a"/> lies on a line, given a probe <paramref name="b"/> whose ray starts
    /// at <paramref name="bo"/> along <paramref name="bd"/> (0 = no line, 1 = full line).
    /// </summary>
    private float Edge(in Hit a, in Hit b, Vector3 bo, Vector3 bd)
    {
        if (!a.Model && !b.Model) return 0f;            // background on both sides
        if (a.Model != b.Model) return 1f;              // outline against the background
        if (a.Obj != b.Obj) return 1f;                  // boundary between two parts
        // Same part: a step in depth (one surface in front of another) is a silhouette.
        var delta = b.P - a.P;
        // lateral: how far apart the two rays are at the hit's depth (the probe offset in world units). gap: the step
        // between the two hit points along either surface normal. A step much larger than the offset means the probe
        // passed an edge onto a surface further away or nearer.
        float lateral = Vector3.Distance(bo + bd * a.T, a.P);
        float gap = MathF.Max(MathF.Abs(Vector3.Dot(delta, a.Ng)), MathF.Abs(Vector3.Dot(delta, b.Ng)));
        if (gap > 2.5f * lateral + _s.RayEps * 4) return 1f;
        if (b.Prim == a.Prim) return 0f;
        float cos = Vector3.Dot(a.Ng, b.Ng);
        if (a.Face >= 0 && b.Face >= 0)
        {
            if (a.Face == b.Face) return 0f;
            if (cos < _cosCrease) return 1f;           // crease between two faces
            return _o.TangentEdges ? 0.4f : 0f;         // smooth (tangent) boundary
        }
        // Meshes without face ids: creases from the triangles' normals alone (a little stricter, for coarse tessellation).
        return cos < MathF.Min(_cosCrease, 0.77f) ? 1f : 0f;
    }

    /// <summary>Shading-normal, base colour and material at a camera hit (texture maps, vertex colours and decals applied).</summary>
    private void Surface(in Hit h, Vector3 d, out Vector3 ns, out MaterialData m)
    {
        var s = _s; var v = s.Bvh.Vertices; var nrm = s.Normals;
        int vi = h.Prim * 9;
        var v0 = new Vector3(v[vi], v[vi + 1], v[vi + 2]);
        var v1 = new Vector3(v[vi + 3], v[vi + 4], v[vi + 5]);
        var v2 = new Vector3(v[vi + 6], v[vi + 7], v[vi + 8]);
        float b0 = 1f - h.B1 - h.B2;
        var ngRaw = Vector3.Normalize(Vector3.Cross(v1 - v0, v2 - v0));
        var nsRaw = new Vector3(nrm[vi], nrm[vi + 1], nrm[vi + 2]) * b0
                  + new Vector3(nrm[vi + 3], nrm[vi + 4], nrm[vi + 5]) * h.B1
                  + new Vector3(nrm[vi + 6], nrm[vi + 7], nrm[vi + 8]) * h.B2;
        int mi = s.TriMaterial[h.Prim];
        m = s.Materials[mi];
        s.Detail?.Apply(h.Prim, mi, b0, h.B1, h.B2, h.P, v0, v1, v2, ngRaw, ref m, ref nsRaw);
        float l2 = nsRaw.LengthSquared();
        ns = l2 > 1e-12f ? nsRaw / MathF.Sqrt(l2) : h.Ng;
        if (Vector3.Dot(ns, h.Ng) < 0) ns = -ns;
        if (Vector3.Dot(ns, -d) < 0.02f) ns = Vector3.Normalize(ns + -d * 0.05f);
    }

    /// <summary>Light from the key reaching <paramref name="p"/> (1 = unshadowed; glass passes some), the backdrop never casts.</summary>
    private float KeyVisibility(Vector3 p, Vector3 ng, ref long rays)
    {
        if (!_o.Shadows && _style is RenderStyle.Cartoon or RenderStyle.Sketch) return 1f;
        if (_style is RenderStyle.Technical or RenderStyle.Blueprint) return 1f;
        rays++;
        var tr = Vector3.One;
        // Offset a little more than the path tracer does; the backdrop is excluded (FlagBackdrop) so the floor never
        // casts.
        var o = p + ng * (_s.RayEps * 4);
        if (_s.Bvh.Occluded(o, _key, Far, _s.TriMaterial, _shadowTransmit, ref tr, PreparedScene.FlagBackdrop)) return 0f;
        // The average transmittance of any glass in the way, as one visibility number.
        return Math.Clamp((tr.X + tr.Y + tr.Z) / 3f, 0f, 1f);
    }

    /// <summary>Colour and coverage of the first visible surface along a camera ray (glass is composited over what it shows).</summary>
    private (Vector3 C, float A) Shade(in Hit first, Vector3 o, Vector3 d, float sx, float sy, ref long rays)
    {
        var h = first;
        Vector3 tint = Vector3.One; float glassW = 0; Vector3 glassC = Vector3.Zero;
        for (int layer = 0; ; layer++)
        {
            if (!h.Model) break;
            Surface(in h, d, out var ns, out var m);
            if (m.IsTransmissive && layer < MaxGlassLayers)
            {
                // Glass: a light, partly see-through layer over what is behind it.
                var gc = Style(m.Base * 0.35f + new Vector3(0.6f), ns, d, 1f, in m, sx, sy, glass: true);
                // Each glass layer takes 28 % of the weight still left for what lies behind it.
                float a = 0.28f * (1 - glassW);
                glassC += tint * gc * a; glassW += a;
                tint *= Vector3.Lerp(Vector3.One, m.RefractionTint, 0.6f);
                var no = h.P + d * (_s.RayEps * 8);
                h = Probe(no, d, ref rays);
                continue;
            }
            float vis = KeyVisibility(h.P, h.Ng, ref rays);
            var c = Style(m.Base, ns, d, vis, in m, sx, sy, glass: false);
            if (m.Emissive) c = Vector3.Max(c, Vector3.Min(m.Emission, Vector3.One));
            return (glassC + c * tint * (1 - glassW), 1f);
        }
        // Background (or the backdrop, which only catches ground shadows).
        var bg = Background(sx, sy);
        float alpha = _transparent ? glassW : 1f;
        if (h.Backdrop && _o.Shadows && _style is RenderStyle.Cartoon or RenderStyle.Sketch)
        {
            float vis = KeyVisibility(h.P, h.Ng, ref rays);
            if (vis < 1f)
            {
                float shade = 1 - vis;
                if (_style == RenderStyle.Cartoon) bg *= 1 - 0.22f * shade;
                else bg = Vector3.Lerp(bg, _line, Hatch(0.45f * shade + 0.2f, sx, sy) * 0.7f);
                if (_transparent) alpha = MathF.Max(alpha, 0.35f * shade);
            }
        }
        return (glassC + bg * (1 - glassW), alpha);
    }

    private Vector3 Background(float sx, float sy)
    {
        var bg = _bg;
        if (_style == RenderStyle.Blueprint && _o.Grid)
        {
            float minor = 16f * _pixelScale, major = minor * 5;
            float g = MathF.Max(GridLine(sx, sy, minor, 0.6f) * 0.10f, GridLine(sx, sy, major, 0.9f) * 0.22f);
            bg = Vector3.Lerp(bg, _line, g);
        }
        else if (_style == RenderStyle.Sketch)
            bg *= 0.975f + 0.025f * Noise((int)sx, (int)sy); // paper grain
        return bg;
    }

    private static float GridLine(float x, float y, float spacing, float halfWidth)
    {
        // Distance (pixels) from the nearest grid line on each axis; a pixel within halfWidth of either is on the
        // grid.
        float fx = MathF.Abs(x / spacing - MathF.Round(x / spacing)) * spacing;
        float fy = MathF.Abs(y / spacing - MathF.Round(y / spacing)) * spacing;
        return MathF.Min(fx, fy) < halfWidth ? 1f : 0f;
    }

    /// <summary>The style's surface colour for base colour <paramref name="b"/> lit by the key with visibility <paramref name="vis"/>.</summary>
    private Vector3 Style(Vector3 b, Vector3 ns, Vector3 d, float vis, in MaterialData m, float sx, float sy, bool glass)
    {
        float ndl = Vector3.Dot(ns, _key);
        switch (_style)
        {
            case RenderStyle.Cartoon:
            {
                int bands = Math.Clamp(_o.ShadeBands, 2, 6);
                float lit = MathF.Max(0, ndl) * vis;
                // Cel shading: quantise the lit fraction into 'bands' flat levels.
                float q = MathF.Min(1f, MathF.Floor(lit * bands) / (bands - 1));
                // Punchier colours, shadows coloured (not black).
                float lum = 0.2126f * b.X + 0.7152f * b.Y + 0.0722f * b.Z;
                var col = Vector3.Clamp(new Vector3(lum) + (b - new Vector3(lum)) * 1.2f, Vector3.Zero, Vector3.One);
                if (m.Metallic > 0.5f) col = Vector3.Lerp(col, Vector3.One, 0.1f);
                float fill = Math.Clamp(_o.ShadowBrightness, 0f, 1f);
                var c = col * (fill + (1 - fill) * q);
                if (_o.Highlights && !glass && vis > 0.5f && m.Roughness < 0.5f)
                {
                    // Blinn-Phong highlight (sharper for smoother materials), cut hard at 0.5 into a flat toon
                    // highlight.
                    var hv = Vector3.Normalize(_key - d);
                    float spec = MathF.Pow(MathF.Max(0, Vector3.Dot(ns, hv)), 8f / MathF.Max(0.02f, m.Roughness * m.Roughness));
                    if (spec > 0.5f) c = Vector3.Lerp(c, Vector3.One, 0.8f);
                }
                return c;
            }
            case RenderStyle.Technical:
            {
                // Gooch shading: the (lifted) material colour runs from a cool shade to a warm light, so form reads without
                // shadows and the black lines stay visible on dark parts.
                float t = 0.5f + 0.5f * ndl;
                var lifted = b * 0.72f + new Vector3(0.16f);
                var cool = lifted * 0.58f + new Vector3(0.00f, 0.025f, 0.11f);
                var warm = lifted * 1.04f + new Vector3(0.07f, 0.045f, 0.0f);
                var gooch = Vector3.Lerp(cool, warm, t);
                var c = Vector3.Lerp(lifted, gooch, Math.Clamp(_o.Shading, 0f, 1f));
                var hv = Vector3.Normalize(_key - d);
                float spec = MathF.Pow(MathF.Max(0, Vector3.Dot(ns, hv)), 40f) * 0.6f * _o.Shading;
                return Vector3.Min(c + new Vector3(spec), Vector3.One);
            }
            case RenderStyle.Blueprint:
            {
                // A faint lighter fill of the part over the paper.
                float t = 0.5f + 0.5f * ndl;
                return Vector3.Lerp(_bg, _line, 0.035f + 0.075f * t);
            }
            case RenderStyle.Sketch:
            {
                float lit = MathF.Max(0, ndl) * vis;
                float dark = 1f - (0.12f + 0.88f * lit);
                float ink = Hatch(dark, sx, sy);
                var pencil = _o.ColoredPencil ? b * 0.55f : _line;
                var paper = _o.ColoredPencil ? Vector3.Lerp(_paper, _paper * b, 0.35f) : _paper;
                return Vector3.Lerp(paper, pencil, ink * 0.85f);
            }
            default:
                return b;
        }
    }

    /// <summary>Pencil hatching coverage (0..1) for a darkness 0..1 at screen position (sx, sy): up to three crossed layers.</summary>
    private float Hatch(float dark, float sx, float sy)
    {
        float h = Math.Clamp(_o.Hatching, 0f, 1f);
        if (h <= 0) return 0f;
        float sp = 6.5f * _pixelScale;
        float ink = 0;
        // Darker tones add more stroke layers (diagonal, the other diagonal, then horizontal); the Hatching setting
        // lowers the thresholds.
        if (dark > 0.86f - 0.46f * h) ink = MathF.Max(ink, Stroke(sx + sy, sp * 1.414f, 1));
        if (dark > 1.02f - 0.40f * h) ink = MathF.Max(ink, Stroke(sx - sy, sp * 1.414f, 2));
        if (dark > 1.10f - 0.25f * h) ink = MathF.Max(ink, Stroke(sy, sp * 0.85f, 3) * 0.9f);
        return ink;
    }

    /// <summary>One family of parallel pencil strokes along coordinate u: slightly wavy, of varying pressure.</summary>
    private float Stroke(float u, float spacing, int family)
    {
        // Strokes run along lines u = constant · spacing; each stroke gets its own small offset and pressure from a
        // hash.
        float x = u / spacing;
        int line = (int)MathF.Floor(x);
        float f = x - line;
        float jitter = (Noise(line, family * 7919) - 0.5f) * 0.25f;
        float pressure = 0.6f + 0.4f * Noise(line, family * 104729 + 13);
        float dist = MathF.Abs(f - 0.5f - jitter);
        float w = 0.11f + 0.04f * pressure;
        return dist < w ? pressure : 0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Noise(int a, int b)
    {
        uint h = HashUtil.Combine((uint)a * 0x9E3779B1u, (uint)b);
        return (h >> 8) * (1f / 16777216f);
    }

    /// <summary>Renders <paramref name="count"/> samples per pixel of one tile into the film <paramref name="acc"/> (premultiplied RGB + alpha).</summary>
    public long RenderTile(float[] acc, int width, int x0, int y0, int x1, int y1, int sampleStart, int count, uint seed, CancellationToken ct)
    {
        var cam = _s.Camera;
        long rays = 0;
        bool lines = _radius > 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                if (ct.IsCancellationRequested) return rays;
                int pi = y * width + x;
                uint pixelSeed = HashUtil.Combine(seed, (uint)pi);
                Vector3 sum = Vector3.Zero; float alpha = 0;
                for (int s = 0; s < count; s++)
                {
                    var sampler = new PathSampler(pixelSeed, (uint)(sampleStart + s));
                    var jit = sampler.Get2D(0);
                    var lens = sampler.Get2D(1);
                    // A per-sample rotation of the probe cross, so averaged over the samples the lines come out round
                    // and smooth.
                    var rot = sampler.Get2D(2);
                    // Plain box filter: the sample position is uniform within the pixel.
                    float sx = x + jit.X, sy = y + jit.Y;
                    cam.GenerateRay(sx, sy, lens, out var o, out var d);
                    var h0 = Probe(o, d, ref rays);
                    float edge = 0;
                    if (lines)
                    {
                        float ang = rot.X * MathF.PI * 0.5f;
                        float cx = MathF.Cos(ang) * _radius, cy = MathF.Sin(ang) * _radius;
                        for (int k = 0; k < 4 && edge < 1f; k++)
                        {
                            // Four probes at 90° steps around the sample, half a line width away.
                            float ox = k switch { 0 => cx, 1 => -cy, 2 => -cx, _ => cy };
                            float oy = k switch { 0 => cy, 1 => cx, 2 => -cy, _ => -cx };
                            cam.GenerateRay(sx + ox, sy + oy, lens, out var po, out var pd);
                            var hk = Probe(po, pd, ref rays);
                            edge = MathF.Max(edge, Edge(in h0, in hk, po, pd));
                        }
                    }
                    var (c, a) = Shade(in h0, o, d, sx, sy, ref rays);
                    if (edge > 0)
                    {
                        float e = edge * (_style == RenderStyle.Sketch ? 0.55f + 0.4f * Noise(x / 3, y / 3) : 1f);
                        c = Vector3.Lerp(c, _line, e);
                        a = MathF.Max(a, e);
                    }
                    if (!(float.IsFinite(c.X) && float.IsFinite(c.Y) && float.IsFinite(c.Z))) c = Vector3.Zero;
                    // The film holds premultiplied colour, as for the path tracer.
                    sum += c * a; alpha += a;
                }
                int ai = pi * 4;
                acc[ai] += sum.X; acc[ai + 1] += sum.Y; acc[ai + 2] += sum.Z; acc[ai + 3] += alpha;
            }
        return rays;
    }
}
