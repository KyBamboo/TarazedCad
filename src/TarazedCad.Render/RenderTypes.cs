using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;

namespace TarazedCad.Rendering;

/// <summary>One placed mesh in a render scene (a body occurrence with its appearance).</summary>
public sealed class RenderInstance
{
    /// <summary>Triangle mesh in the instance's local coordinates (mm).</summary>
    public ShapeMesh Mesh { get; set; } = new();
    /// <summary>Local → world transform. Mirroring transforms are supported.</summary>
    public Mat4d Transform { get; set; } = Mat4d.Identity;
    /// <summary>Appearance; <c>null</c> renders with <see cref="MaterialLibrary.Default"/>.</summary>
    public PbrMaterial Material { get; set; } = MaterialLibrary.Default;
    /// <summary>Display name (for diagnostics only).</summary>
    public string Name { get; set; } = "";
    /// <summary>Images projected onto this instance (markings, labels, logos), in the instance's local coordinates.</summary>
    public List<RenderDecal> Decals { get; set; } = new();
    /// <summary>Caller data (for example the body this instance shows, so animations can re-place it); ignored by the renderer.</summary>
    public object? Tag { get; set; }
    /// <summary>
    /// Caller data: which part of the tagged thing this instance shows when it was split into several instances (a
    /// body whose faces are painted differently is one instance per paint); null = all of it. Ignored by the renderer.
    /// </summary>
    public object? Part { get; set; }

    public RenderInstance() { }
    public RenderInstance(ShapeMesh mesh, PbrMaterial material, Mat4d? transform = null, string name = "")
    {
        Mesh = mesh; Material = material; Transform = transform ?? Mat4d.Identity; Name = name;
    }

    /// <summary>World-space bounds of the transformed mesh.</summary>
    public Box3d WorldBounds()
    {
        var b = Box3d.Empty;
        var m = Transform;
        foreach (var p in Mesh.Positions) b.Add(m.TransformPoint(p));
        return b;
    }
}

/// <summary>
/// An image projected onto a surface along −<see cref="Normal"/> (Fusion's decal): chip markings, silkscreen, engraved or
/// printed labels. It covers a <see cref="Width"/> × <see cref="Height"/> rectangle centred on <see cref="Origin"/>
/// and reaches surfaces between <see cref="Depth"/> below and a hair above the origin that face the projector. Where the
/// image is opaque its colour and finish replace the surface's; elsewhere the surface shows through.
/// </summary>
public sealed class RenderDecal
{
    /// <summary>Centre of the decal on (or just above) the surface.</summary>
    public Vec3d Origin { get; set; }
    /// <summary>Outward direction of the receiving surface (the decal is seen looking along −Normal).</summary>
    public Vec3d Normal { get; set; } = Vec3d.UnitZ;
    /// <summary>Direction of the image's top edge (made perpendicular to <see cref="Normal"/>).</summary>
    public Vec3d Up { get; set; } = Vec3d.UnitY;
    public double Width { get; set; } = 10;
    public double Height { get; set; } = 10;
    /// <summary>How far below the origin surfaces still receive the decal (mm).</summary>
    public double Depth { get; set; } = 1;
    /// <summary>RGBA artwork (alpha = coverage).</summary>
    public Imaging.ImageTexture Image { get; set; } = null!;
    /// <summary>Multiplies the artwork colour (linear).</summary>
    public Imaging.ColorRgba Color { get; set; } = Imaging.ColorRgba.White;
    public float Opacity { get; set; } = 1;
    public float Roughness { get; set; } = 0.5f;
    public float Metallic { get; set; }
    public float ClearCoat { get; set; }

    /// <summary>Right, up (unit, orthogonal to the normal) of the image.</summary>
    public (Vec3d Right, Vec3d Up, Vec3d Normal) Axes()
    {
        var n = Normal.Normalized();
        if (n.IsZero()) n = Vec3d.UnitZ;
        var r = Vec3d.Cross(Up, n);
        if (r.Length < 1e-9) r = Vec3d.Cross(Math.Abs(n.Z) < 0.9 ? Vec3d.UnitZ : Vec3d.UnitY, n);
        r = r.Normalized();
        return (r, Vec3d.Cross(n, r), n);
    }
}

public enum PunctualLightType { Point, Spot, Directional }

/// <summary>
/// A lamp that belongs to the scene (glTF KHR_lights_punctual), lit in addition to the photo-box studio.
/// Units match the renderer's radiance scale: point and spot <see cref="Intensity"/> is radiant intensity, so a surface
/// facing the lamp at d mm receives irradiance Intensity / d²; directional <see cref="Intensity"/> is the irradiance on a
/// surface facing the light. For reference, the uniform white sky of radiance 1 gives irradiance π on an upward surface.
/// </summary>
public sealed class PunctualLight
{
    public string Name { get; set; } = "";
    public PunctualLightType Type { get; set; } = PunctualLightType.Point;
    /// <summary>World position (mm); unused for directional lights.</summary>
    public Vec3d Position { get; set; }
    /// <summary>Direction the light travels (spot axis, directional rays); unit length.</summary>
    public Vec3d Direction { get; set; } = -Vec3d.UnitZ;
    /// <summary>Linear colour (multiplies <see cref="Intensity"/>).</summary>
    public Imaging.ColorRgba Color { get; set; } = Imaging.ColorRgba.White;
    public double Intensity { get; set; } = 1;
    /// <summary>Distance (mm) at which point/spot light fades to zero (glTF range); 0 = unlimited.</summary>
    public double Range { get; set; }
    /// <summary>Spot cone: full intensity inside <see cref="InnerCone"/>, zero outside <see cref="OuterCone"/> (radians from the axis).</summary>
    public double InnerCone { get; set; }
    public double OuterCone { get; set; } = Math.PI / 4;
    /// <summary>Radius (mm) of a spherical emitter for soft shadows; 0 = a point (hard shadows).</summary>
    public double Radius { get; set; }
}

/// <summary>Pinhole / thin-lens or orthographic camera. Image row 0 is the top of the picture.</summary>
public sealed class RenderCamera
{
    public Vec3d Position { get; set; } = new(-300, -400, 250);
    public Vec3d Target { get; set; } = Vec3d.Zero;
    /// <summary>World up hint (Z-up by default).</summary>
    public Vec3d Up { get; set; } = Vec3d.UnitZ;
    /// <summary>Vertical field of view in radians (perspective only).</summary>
    public double FovY { get; set; } = 0.7;
    public bool Orthographic { get; set; }
    /// <summary>Height of the orthographic view volume in model units.</summary>
    public double OrthoHeight { get; set; } = 100;
    /// <summary>Thin-lens aperture radius in model units (0 = pinhole, everything in focus).</summary>
    public double ApertureRadius { get; set; }
    /// <summary>Distance from the camera to the plane in perfect focus; ≤ 0 uses the distance to <see cref="Target"/>.</summary>
    public double FocusDistance { get; set; }

    /// <summary>Unit vector from <see cref="Position"/> toward <see cref="Target"/>.</summary>
    public Vec3d Forward
    {
        get
        {
            var f = (Target - Position).Normalized();
            return f.IsZero() ? -Vec3d.UnitZ : f;
        }
    }

    /// <summary>Right-handed camera basis (right, up, forward).</summary>
    public (Vec3d Right, Vec3d Up, Vec3d Forward) Basis()
    {
        var f = Forward;
        var r = Vec3d.Cross(f, Up).Normalized();
        if (r.IsZero()) r = Vec3d.Cross(f, Math.Abs(f.Y) < 0.9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized();
        var u = Vec3d.Cross(r, f);
        return (r, u, f);
    }

    /// <summary>Effective focus distance (falls back to the target distance).</summary>
    public double EffectiveFocusDistance => FocusDistance > 0 ? FocusDistance : Math.Max(1e-6, (Target - Position).Length);

    /// <summary>
    /// Creates a camera that looks along <paramref name="viewDirection"/> (from the camera toward the model) and frames
    /// all eight corners of <paramref name="bounds"/> with the given relative <paramref name="margin"/>.
    /// The focus distance is set to the target distance; the orthographic height is set to frame the same box.
    /// </summary>
    public static RenderCamera Frame(Box3d bounds, Vec3d viewDirection, double fovY, double aspect, double margin = 1.15)
    {
        if (bounds.IsEmpty) bounds = new Box3d(new Vec3d(-1, -1, -1), new Vec3d(1, 1, 1));
        if (aspect <= 0) aspect = 1;
        if (fovY <= 1e-3 || fovY >= Math.PI - 1e-3) fovY = 0.7;
        margin = Math.Max(1.0, margin);
        var dir = viewDirection.Normalized();
        if (dir.IsZero()) dir = new Vec3d(1, 1, -0.7).Normalized();
        var center = bounds.Center;
        var cam = new RenderCamera { Target = center, FovY = fovY, Position = center - dir, Up = Vec3d.UnitZ };
        if (Math.Abs(Vec3d.Dot(dir, Vec3d.UnitZ)) > 0.999) cam.Up = Vec3d.UnitY;
        var (right, up, fwd) = cam.Basis();
        double tanY = Math.Tan(fovY * 0.5), tanX = tanY * aspect;
        double dist = 0, halfH = 0;
        double minDepth = double.MaxValue;
        foreach (var c in bounds.Corners())
        {
            var q = c - center;
            double a = Math.Abs(Vec3d.Dot(q, right)), b = Math.Abs(Vec3d.Dot(q, up)), d = Vec3d.Dot(q, fwd);
            dist = Math.Max(dist, Math.Max(a * margin / tanX, b * margin / tanY) - d);
            halfH = Math.Max(halfH, Math.Max(b, a / aspect) * margin);
            minDepth = Math.Min(minDepth, d);
        }
        // Keep the whole box in front of the camera.
        dist = Math.Max(dist, -minDepth + 1e-3 * bounds.Diagonal + 1e-6);
        cam.Position = center - dir * dist;
        cam.FocusDistance = dist;
        cam.OrthoHeight = Math.Max(2 * halfH, 1e-6);
        return cam;
    }
}

/// <summary>Quality and output options for <see cref="PathTracer"/>.</summary>
public sealed class RenderSettings
{
    public int Width { get; set; } = 960;
    public int Height { get; set; } = 600;
    public int SamplesPerPixel { get; set; } = 128;
    /// <summary>Maximum number of scattering events per path.</summary>
    public int MaxBounces { get; set; } = 8;
    /// <summary>Worker threads; 0 = all logical processors.</summary>
    public int Threads { get; set; }
    /// <summary>Run the à-trous denoiser on the final (and progressive) image.</summary>
    public bool Denoise { get; set; } = true;
    /// <summary>Display exposure multiplier used by <see cref="RenderOutput"/> when converting to 8-bit.</summary>
    public float Exposure { get; set; } = 1f;
    /// <summary>Display transform used when converting to 8-bit.</summary>
    public TarazedCad.Imaging.ToneMapping ToneMapping { get; set; } = TarazedCad.Imaging.ToneMapping.Filmic;
    /// <summary>Whether a tone curve is applied (true = the filmic curve when none is chosen).</summary>
    public bool ToneMap
    {
        get => ToneMapping != TarazedCad.Imaging.ToneMapping.None;
        set => ToneMapping = value ? (ToneMapping == TarazedCad.Imaging.ToneMapping.None ? TarazedCad.Imaging.ToneMapping.Filmic : ToneMapping) : TarazedCad.Imaging.ToneMapping.None;
    }
    /// <summary>Sampling seed; identical seeds and settings give bit-identical images.</summary>
    public int Seed { get; set; } = 1;
    /// <summary>Maximum per-sample contribution (largest RGB component) of indirect light; ≤ 0 disables clamping.</summary>
    public double ClampIndirect { get; set; } = 10;
    /// <summary>Alpha = 0 where camera rays see the environment or backdrop (shadow-catcher floors still write shadow alpha).</summary>
    public bool TransparentBackground { get; set; }
    /// <summary>
    /// Shadow rays pass through smooth transmissive materials (attenuated by their tint), giving glass objects light,
    /// tinted shadows instead of black ones. Refractive caustics are then not traced to avoid double counting.
    /// </summary>
    public bool TransparentShadows { get; set; } = true;
    /// <summary>
    /// Minimum perceptual roughness of reflective lobes after the first diffuse/glossy bounce (path regularisation).
    /// Suppresses caustic fireflies at the cost of slightly softer indirect reflections; 0 disables.
    /// </summary>
    public float IndirectRoughnessFloor { get; set; } = 0.2f;
    /// <summary>Maximum number of samples per pixel accumulated in one progressive pass.</summary>
    public int MaxSamplesPerPass { get; set; } = 32;
    /// <summary>Look of the image: photoreal path tracing, a clay study, or one of the illustrated styles.</summary>
    public RenderStyle Style { get; set; } = RenderStyle.Realistic;
    /// <summary>Parameters of <see cref="Style"/> (lines, bands, colours); ignored by <see cref="RenderStyle.Realistic"/>.</summary>
    public StyleOptions StyleOptions { get; set; } = new();
    /// <summary>
    /// Where Realistic and Clay are traced. Gpu uses an OpenGL 4.3 compute device when one can be created and the scene
    /// fits it, else the CPU; Auto measures which of the two is faster here (<see cref="AutoDevice"/>).
    /// <see cref="PathTracer.Device"/> says which, and why; illustrated styles always run on the CPU.
    /// </summary>
    public RenderDevice Device { get; set; } = RenderDevice.Auto;

    public RenderSettings Clone()
    {
        var c = (RenderSettings)MemberwiseClone();
        c.StyleOptions = StyleOptions.Clone();
        return c;
    }
}

/// <summary>Which processor path traces a render.</summary>
public enum RenderDevice
{
    /// <summary>
    /// The faster of the two on this machine for this kind of scene, measured on the first render of its kind
    /// (<see cref="AutoDevice"/>); the CPU when no GPU compute context is available or the scene does not fit it.
    /// </summary>
    Auto,
    /// <summary>Always the CPU path tracer.</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "CPU")]
    Cpu,
    /// <summary>The GPU; falls back to the CPU (with the reason) when no compute context exists or the scene does not fit.</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "GPU")]
    Gpu,
}

/// <summary>How a render looks.</summary>
public enum RenderStyle
{
    /// <summary>Physically based path tracing (materials, soft boxes, global illumination, reflections).</summary>
    Realistic,
    /// <summary>Path traced with every part in one matte clay material: shape and light only.</summary>
    Clay,
    /// <summary>Flat colours in a few hard light bands, ray-traced shadows and ink outlines.</summary>
    Cartoon,
    /// <summary>Technical illustration: cool-to-warm shading, black outlines and edges, white page.</summary>
    Technical,
    /// <summary>White lines on blueprint blue, faint fill, drafting grid.</summary>
    Blueprint,
    /// <summary>Pencil on paper: graphite outlines and cross-hatched shading.</summary>
    Sketch,
}

public static class RenderStyles
{
    /// <summary>The illustrated (non-photoreal) styles, drawn by the style integrator instead of the path tracer.</summary>
    public static bool IsIllustrated(this RenderStyle s) => s is RenderStyle.Cartoon or RenderStyle.Technical or RenderStyle.Blueprint or RenderStyle.Sketch;

    /// <summary>One-line description for menus.</summary>
    public static string Describe(this RenderStyle s) => s switch
    {
        RenderStyle.Realistic => "Photoreal path tracing: materials, studio light, reflections",
        RenderStyle.Clay => "One matte clay material: form and light only",
        RenderStyle.Cartoon => "Flat colours, hard light bands, shadows and ink outlines",
        RenderStyle.Technical => "Technical illustration: cool-warm shading and black edges",
        RenderStyle.Blueprint => "White lines on blueprint blue",
        RenderStyle.Sketch => "Pencil on paper: outlines and cross-hatching",
        _ => "",
    };
}

/// <summary>Parameters of the non-realistic styles. Colours are linear.</summary>
public sealed class StyleOptions
{
    /// <summary>Outline and edge width in output pixels (illustrated styles); 0 = no lines.</summary>
    public float LineWidth { get; set; } = 2f;
    /// <summary>Line colour; null = the style's (ink black, blueprint white, graphite).</summary>
    public ColorRgba? LineColor { get; set; }
    /// <summary>Background; null = the style's (warm white, white, blueprint blue, paper).</summary>
    public ColorRgba? Background { get; set; }
    /// <summary>Lines where two faces meet at more than this angle (degrees).</summary>
    public float CreaseAngle { get; set; } = 30f;
    /// <summary>Also draw (lighter) lines where faces meet smoothly (fillet boundaries).</summary>
    public bool TangentEdges { get; set; }
    /// <summary>Cartoon: number of light bands (2–6).</summary>
    public int ShadeBands { get; set; } = 3;
    /// <summary>Cartoon and Sketch: ray-traced cast shadows (on the parts and the ground).</summary>
    public bool Shadows { get; set; } = true;
    /// <summary>Cartoon: hard specular highlights on glossy materials.</summary>
    public bool Highlights { get; set; } = true;
    /// <summary>Technical: strength of the cool-to-warm shading (0 = flat material colours).</summary>
    public float Shading { get; set; } = 1f;
    /// <summary>Sketch: hatching density (0 = outlines only, 1 = dense).</summary>
    public float Hatching { get; set; } = 0.6f;
    /// <summary>Sketch: coloured pencil (hatch in the material colours) instead of graphite.</summary>
    public bool ColoredPencil { get; set; }
    /// <summary>Blueprint: drafting grid behind the model.</summary>
    public bool Grid { get; set; } = true;
    /// <summary>
    /// Key light azimuth in degrees: 0 = from the camera's side, negative = from the left, positive = from the right,
    /// ±180 = from behind (relative to the view when <see cref="LightFollowsCamera"/>, else to the world front, −Y).
    /// </summary>
    public float LightAzimuth { get; set; } = -45f;
    /// <summary>Key light elevation in degrees above the horizontal (90 = straight down from above).</summary>
    public float LightElevation { get; set; } = 45f;
    /// <summary>The key light keeps its place relative to the camera as the view turns (else it is fixed in the world).</summary>
    public bool LightFollowsCamera { get; set; } = true;
    /// <summary>Cartoon: brightness of the shadow band relative to full light (0 = black shadows).</summary>
    public float ShadowBrightness { get; set; } = 0.42f;
    /// <summary>Clay: the clay colour.</summary>
    public ColorRgba ClayColor { get; set; } = ColorRgba.FromHex("#D9D2C5");
    /// <summary>Clay: glass and other transparent materials stay transparent.</summary>
    public bool KeepGlass { get; set; } = true;

    public StyleOptions Clone() => (StyleOptions)MemberwiseClone();
}

/// <summary>Everything needed to render a frame.</summary>
public sealed class RenderScene
{
    public List<RenderInstance> Instances { get; set; } = new();
    public RenderCamera Camera { get; set; } = new();
    public PhotoBoxEnvironment Environment { get; set; } = PhotoBoxEnvironment.Create("Photo Booth");
    /// <summary>Lamps from the model (imported glTF lights), lit together with the studio.</summary>
    public List<PunctualLight> Lights { get; set; } = new();
    /// <summary>
    /// Bounds the photo box (backdrop, soft boxes, floor height) is fitted to; null = the instances' bounds. Animations set
    /// the bounds of every frame together, so the studio stays put while parts move (exploded views, joint motion).
    /// </summary>
    public Box3d? LayoutBounds { get; set; }
    /// <summary>
    /// Viewing direction the studio faces when <see cref="PhotoBoxEnvironment.FaceCamera"/> is set; null = the camera's. A
    /// fixed direction keeps the backdrop and lights still while the camera moves around (fixed-environment turntables).
    /// </summary>
    public Vec3d? StudioDirection { get; set; }

    /// <summary>World bounds of all instances (empty if there are none).</summary>
    public Box3d Bounds()
    {
        var b = Box3d.Empty;
        foreach (var i in Instances) if (i.Mesh != null) b.Add(i.WorldBounds());
        return b;
    }
}

/// <summary>Progress report after a completed pass.</summary>
/// <param name="Pass">1-based index of the completed pass.</param>
/// <param name="TotalPasses">Number of passes in the render.</param>
/// <param name="SecondsElapsed">Wall-clock time since the render started.</param>
/// <param name="RaysPerSecond">Average ray throughput (camera, bounce and shadow rays) so far.</param>
public sealed record RenderProgress(int Pass, int TotalPasses, double SecondsElapsed, double RaysPerSecond)
{
    /// <summary>Samples per pixel accumulated so far.</summary>
    public int SamplesPerPixel { get; init; }
    /// <summary>Total rays traced so far.</summary>
    public long Rays { get; init; }
    /// <summary>What traced the pass: "GPU · name", "CPU", or "CPU (reason the GPU was not used)".</summary>
    public string Device { get; init; } = "CPU";
}

/// <summary>Helpers to turn a linear render into display pixels.</summary>
public static class RenderOutput
{
    /// <summary>8-bit sRGB RGBA using the exposure/tone-map choice from <paramref name="settings"/>.</summary>
    public static byte[] ToSrgb8(TarazedCad.Imaging.Image image, RenderSettings settings) => image.ToSrgb8(settings.Exposure, settings.ToneMapping);

    /// <summary>Writes a tone-mapped sRGB PNG using the exposure/tone-map choice from <paramref name="settings"/>.</summary>
    public static void SavePng(TarazedCad.Imaging.Image image, string path, RenderSettings settings) => image.SavePng(path, settings.Exposure, settings.ToneMapping);
}
