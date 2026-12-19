using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;

namespace TarazedCad.Rendering;

/// <summary>Shape of the studio backdrop placed around the model.</summary>
public enum BackdropShape
{
    /// <summary>Seamless floor that curves into a back wall ("infinity cove"); open sides, front and top.</summary>
    Cyclorama,
    /// <summary>Photo booth / light tent: floor, back wall and two side walls joined by rounded coves; open front and top.</summary>
    Box,
    /// <summary>Large flat ground plane only (horizon visible).</summary>
    FloorOnly,
    /// <summary>No backdrop: the model floats in the environment.</summary>
    None,
}

/// <summary>
/// Rectangular soft-box light defined relative to the model. Positions are expressed in the <em>studio frame</em>:
/// +X is the camera's right, +Y points away from the camera toward the back wall, +Z is up. The rectangle faces the
/// model centre.
/// </summary>
public sealed class AreaLight
{
    public string Name { get; set; } = "Light";
    /// <summary>Direction from the scene centre toward the light (studio frame, need not be normalised).</summary>
    public Vec3d Direction { get; set; } = new(-1, -1, 1);
    /// <summary>Distance from the scene centre in multiples of the scene size (bounding-box diagonal).</summary>
    public double DistanceFactor { get; set; } = 2;
    /// <summary>Rectangle width relative to the scene size (horizontal edge).</summary>
    public double Width { get; set; } = 1;
    /// <summary>Rectangle height relative to the scene size.</summary>
    public double Height { get; set; } = 1;
    /// <summary>Linear light colour.</summary>
    public ColorRgba Color { get; set; } = ColorRgba.White;
    /// <summary>
    /// Light strength, normalised so that it is independent of distance and size: a white Lambertian card at the
    /// scene centre facing the light reflects radiance ≈ <c>Intensity × Color</c>.
    /// </summary>
    public double Intensity { get; set; } = 1;
    /// <summary>Whether camera rays see the light's surface (it always appears in reflections).</summary>
    public bool Visible { get; set; }

    public AreaLight Clone() => (AreaLight)MemberwiseClone();
}

/// <summary>A world-space emitting rectangle produced from an <see cref="AreaLight"/>.</summary>
/// <param name="Center">Centre of the rectangle.</param>
/// <param name="HalfU">Half-extent vector along the rectangle's width.</param>
/// <param name="HalfV">Half-extent vector along the rectangle's height.</param>
/// <param name="Normal">Unit emitting direction (front face, toward the model).</param>
/// <param name="Radiance">Emitted radiance (linear RGB).</param>
/// <param name="Visible">Visible to camera rays.</param>
/// <param name="Name">Source light name.</param>
public readonly record struct AreaLightRect(Vec3d Center, Vec3d HalfU, Vec3d HalfV, Vec3d Normal, Vec3d Radiance, bool Visible, string Name)
{
    /// <summary>Area of the rectangle.</summary>
    public double Area => 4 * Vec3d.Cross(HalfU, HalfV).Length;
}

/// <summary>Orthonormal studio frame: origin on the floor below the scene centre, +Y toward the back wall.</summary>
/// <param name="Origin">Point on the floor directly below the scene centre.</param>
/// <param name="Right">Studio +X (camera right).</param>
/// <param name="Back">Studio +Y (away from the camera).</param>
/// <param name="Scale">Scene size used for all relative factors (bounding-box diagonal).</param>
public readonly record struct StudioFrame(Vec3d Origin, Vec3d Right, Vec3d Back, double Scale)
{
    public Vec3d Up => Vec3d.UnitZ;
    public Vec3d ToWorld(Vec3d local) => Origin + Right * local.X + Back * local.Y + Vec3d.UnitZ * local.Z;
    public Vec3d ToLocal(Vec3d world) { var d = world - Origin; return new(Vec3d.Dot(d, Right), Vec3d.Dot(d, Back), d.Z); }
    public Vec3d DirToWorld(Vec3d local) => Right * local.X + Back * local.Y + Vec3d.UnitZ * local.Z;
}

/// <summary>
/// Fusion-360-style "photo box" studio: a backdrop fitted around the model, a rig of soft-box area lights and a
/// procedural gradient environment. All sizes are relative to the model bounds so the same preset works for a
/// 5 mm connector and a 2 m enclosure.
/// </summary>
public sealed class PhotoBoxEnvironment
{
    public string PresetName { get; set; } = "Custom";
    public BackdropShape Backdrop { get; set; } = BackdropShape.Cyclorama;
    /// <summary>Linear albedo of the backdrop.</summary>
    public ColorRgba BackdropColor { get; set; } = new(0.8f, 0.8f, 0.8f);
    /// <summary>Roughness of the backdrop's base layer.</summary>
    public double BackdropRoughness { get; set; } = 0.6;
    /// <summary>Strength (0..1) of the glossy dielectric coat on the backdrop that produces ground reflections.</summary>
    public double FloorReflectivity { get; set; } = 0.2;
    /// <summary>Roughness of the floor reflection (blur of the mirrored model).</summary>
    public double ReflectionRoughness { get; set; } = 0.1;
    /// <summary>Radius of the cove joining floor and walls, relative to the scene size.</summary>
    public double CoveRadiusFactor { get; set; } = 0.5;
    /// <summary>Overall backdrop size relative to the scene size.</summary>
    public double SizeFactor { get; set; } = 3;
    /// <summary>Environment radiance straight up.</summary>
    public ColorRgba SkyTop { get; set; } = new(1, 1, 1);
    /// <summary>Environment radiance at the horizon.</summary>
    public ColorRgba SkyHorizon { get; set; } = new(0.8f, 0.8f, 0.8f);
    /// <summary>Environment radiance straight down.</summary>
    public ColorRgba SkyBottom { get; set; } = new(0.4f, 0.4f, 0.4f);
    /// <summary>Multiplier on the sky colours.</summary>
    public double EnvironmentIntensity { get; set; } = 1;
    /// <summary>Strength of an optional soft glow lobe added to the sky (window / sun-like hot spot); 0 = none. Multiplied by <see cref="EnvironmentIntensity"/>.</summary>
    public double SkyGlowIntensity { get; set; }
    /// <summary>Direction toward the sky glow in the studio frame (rotated by <see cref="EnvironmentRotation"/>).</summary>
    public Vec3d SkyGlowDirection { get; set; } = new(-1, -1, 1);
    /// <summary>Linear colour of the sky glow.</summary>
    public ColorRgba SkyGlowColor { get; set; } = ColorRgba.White;
    /// <summary>Cosine-power exponent of the glow lobe (larger = smaller, sharper glow).</summary>
    public double SkyGlowSharpness { get; set; } = 8;
    /// <summary>Rotation (radians, counter-clockwise about +Z) applied to the light rig and the environment.</summary>
    public double EnvironmentRotation { get; set; }
    /// <summary>
    /// Where the main light goes (radians), overriding the preset: azimuth in the studio frame (0 = from the camera's
    /// side, negative = from the left, ±π = from behind) and elevation above the floor. The whole rig turns and tilts with
    /// it, so fill and rim lights keep their places relative to the key. Null = as designed (plus <see cref="EnvironmentRotation"/>).
    /// </summary>
    public double? KeyAzimuth { get; set; }
    /// <inheritdoc cref="KeyAzimuth"/>
    public double? KeyElevation { get; set; }

    /// <summary>The main light's direction as designed (studio frame): the strongest soft box, else the sky glow; null if neither.</summary>
    public Vec3d? DesignKeyDirection
    {
        get
        {
            AreaLight? key = null;
            foreach (var l in Lights)
                if (l.Intensity > 0 && !l.Direction.IsZero() && (key == null || l.Intensity > key.Intensity)) key = l;
            if (key != null) return key.Direction.Normalized();
            return SkyGlowIntensity > 0 && !SkyGlowDirection.IsZero() ? SkyGlowDirection.Normalized() : null;
        }
    }

    /// <summary>Azimuth (0 = toward the camera, −π/2 = left) and elevation of a studio-frame direction.</summary>
    public static (double Azimuth, double Elevation) Angles(Vec3d d)
    {
        d = d.Normalized();
        return (Math.Atan2(d.X, -d.Y), Math.Asin(Math.Clamp(d.Z, -1, 1)));
    }

    /// <summary>Studio-frame unit direction for an azimuth and elevation (see <see cref="Angles"/>).</summary>
    public static Vec3d FromAngles(double azimuth, double elevation) =>
        new(Math.Sin(azimuth) * Math.Cos(elevation), -Math.Cos(azimuth) * Math.Cos(elevation), Math.Sin(elevation));

    /// <summary>The main light's azimuth and elevation as rendered (radians), or null when the preset has no main light.</summary>
    public (double Azimuth, double Elevation)? KeyAngles()
    {
        if (DesignKeyDirection is not { } d) return null;
        var (az, el) = Angles(PlaceRigDirection(d));
        return (az, el);
    }

    /// <summary>Rotation of the rig about +Z: from <see cref="KeyAzimuth"/> when set, else <see cref="EnvironmentRotation"/>.</summary>
    public double RigRotation => KeyAzimuth is { } az && DesignKeyDirection is { } d ? az - Angles(d).Azimuth : EnvironmentRotation;

    /// <summary>Elevation change of every rig light from <see cref="KeyElevation"/> (0 when unset).</summary>
    public double RigTilt => KeyElevation is { } el && DesignKeyDirection is { } d ? el - Angles(d).Elevation : 0;

    /// <summary>A studio-frame light direction turned by <see cref="RigRotation"/> and raised by <see cref="RigTilt"/>.</summary>
    public Vec3d PlaceRigDirection(Vec3d d)
    {
        var r = Vec3d.RotateAround(d.Normalized(), Vec3d.UnitZ, RigRotation);
        double tilt = RigTilt;
        if (Math.Abs(tilt) < 1e-12) return r;
        var (az, el) = Angles(r);
        return FromAngles(az, Math.Clamp(el + tilt, -10 * Math.PI / 180, 89 * Math.PI / 180));
    }
    public List<AreaLight> Lights { get; set; } = new();
    /// <summary>"Shadow catcher": the backdrop is invisible except for the shadows the model casts on it.</summary>
    public bool GroundShadowsOnly { get; set; }
    /// <summary>Distance (mm) the floor is lowered below the bottom of the model.</summary>
    public double GroundOffset { get; set; }
    /// <summary>Orient the backdrop and the light rig toward the camera (otherwise the studio +Y axis is world +Y).</summary>
    public bool FaceCamera { get; set; } = true;

    private static readonly string[] PresetNames = { "Photo Booth", "Soft Box Studio", "Graphite Studio", "Dark Studio", "Warm Tabletop", "Grey Room", "Outdoor Overcast", "Black Stage" };

    /// <summary>Names accepted by <see cref="Create"/>.</summary>
    public static IReadOnlyList<string> Presets => PresetNames;

    /// <summary>Deep copy.</summary>
    public PhotoBoxEnvironment Clone()
    {
        var c = (PhotoBoxEnvironment)MemberwiseClone();
        c.Lights = Lights.Select(l => l.Clone()).ToList();
        return c;
    }

    /// <summary>Creates a studio preset (case-insensitive name from <see cref="Presets"/>).</summary>
    /// <exception cref="ArgumentException">Unknown preset name.</exception>
    public static PhotoBoxEnvironment Create(string preset)
    {
        var key = PresetNames.FirstOrDefault(p => string.Equals(p, preset?.Trim(), StringComparison.OrdinalIgnoreCase))
                  ?? throw new ArgumentException($"Unknown photo box preset '{preset}'. Available: {string.Join(", ", PresetNames)}", nameof(preset));
        static ColorRgba G(float v) => new(v, v, v);
        var e = new PhotoBoxEnvironment { PresetName = key };
        switch (key)
        {
            case "Photo Booth":
                e.Backdrop = BackdropShape.Box;
                // A sheen, not a mirror: a crisp, bright reflection reads as the model continuing below the floor.
                e.BackdropColor = G(0.62f); e.BackdropRoughness = 0.55; e.FloorReflectivity = 0.35; e.ReflectionRoughness = 0.22;
                e.CoveRadiusFactor = 0.55; e.SizeFactor = 3.2;
                e.SkyTop = G(1f); e.SkyHorizon = G(0.9f); e.SkyBottom = G(0.55f); e.EnvironmentIntensity = 0.18;
                e.Lights.Add(new AreaLight { Name = "Top", Direction = new(0, 0.25, 1), DistanceFactor = 2.0, Width = 1.0, Height = 1.0, Intensity = 0.15 });
                e.Lights.Add(new AreaLight { Name = "Key", Direction = new(-1, -0.9, 0.8), DistanceFactor = 2.0, Width = 0.7, Height = 0.9, Intensity = 1.3 });
                e.Lights.Add(new AreaLight { Name = "Fill", Direction = new(1.1, -0.6, 0.45), DistanceFactor = 2.2, Width = 1.0, Height = 1.2, Intensity = 0.12 });
                break;
            case "Soft Box Studio":
                e.Backdrop = BackdropShape.Cyclorama;
                e.BackdropColor = G(0.85f); e.BackdropRoughness = 0.65; e.FloorReflectivity = 0.12; e.ReflectionRoughness = 0.28;
                e.CoveRadiusFactor = 0.6; e.SizeFactor = 3.5;
                e.SkyTop = G(1f); e.SkyHorizon = G(0.9f); e.SkyBottom = G(0.6f); e.EnvironmentIntensity = 0.45;
                e.Lights.Add(new AreaLight { Name = "Key Softbox", Direction = new(-1, -0.7, 0.9), DistanceFactor = 2.0, Width = 1.4, Height = 1.8, Intensity = 1.3 });
                e.Lights.Add(new AreaLight { Name = "Fill Softbox", Direction = new(1, -0.5, 0.4), DistanceFactor = 2.2, Width = 1.2, Height = 1.4, Intensity = 0.45 });
                e.Lights.Add(new AreaLight { Name = "Rim Strip", Direction = new(0.6, 0.8, 0.9), DistanceFactor = 1.4, Width = 0.35, Height = 1.4, Intensity = 0.5 });
                break;
            case "Graphite Studio":
                // Product-shot look: a dark graphite floor with a soft sheen, lit by a
                // three-point rig plus a weak top light (key above the camera, cool fill on the right, warm rim behind
                // on the left), the floor running out of frame so the light fall-off is the backdrop.
                e.Backdrop = BackdropShape.FloorOnly;
                // The floor's sheen stays weak and blurred: a strong reflection of a light housing reads as the housing
                // continuing below the floor ("sunk in"), especially at thumbnail size.
                e.BackdropColor = new(0.035f, 0.037f, 0.042f); e.BackdropRoughness = 0.62; e.FloorReflectivity = 0.12; e.ReflectionRoughness = 0.42;
                e.CoveRadiusFactor = 0; e.SizeFactor = 18;
                e.SkyTop = new(0.10f, 0.11f, 0.13f); e.SkyHorizon = new(0.035f, 0.04f, 0.05f); e.SkyBottom = new(0.01f, 0.012f, 0.016f); e.EnvironmentIntensity = 0.6;
                e.Lights.Add(new AreaLight { Name = "Key", Direction = new(0.02, -0.39, 0.35), DistanceFactor = 2.6, Width = 1.75, Height = 1.75, Intensity = 1.25 });
                e.Lights.Add(new AreaLight { Name = "Fill", Direction = new(0.40, 0.16, 0.20), DistanceFactor = 2.35, Width = 2.5, Height = 2.5, Intensity = 0.38, Color = new(0.92f, 0.95f, 1f) });
                e.Lights.Add(new AreaLight { Name = "Rim", Direction = new(-0.23, 0.40, 0.30), DistanceFactor = 2.75, Width = 2.0, Height = 2.0, Intensity = 0.7, Color = new(1f, 0.97f, 0.92f) });
                e.Lights.Add(new AreaLight { Name = "Top", Direction = new(0, 0, 1), DistanceFactor = 3.0, Width = 3.0, Height = 3.0, Intensity = 0.15 });
                break;
            case "Dark Studio":
                e.Backdrop = BackdropShape.Cyclorama;
                e.BackdropColor = new(0.018f, 0.018f, 0.02f); e.BackdropRoughness = 0.55; e.FloorReflectivity = 0.4; e.ReflectionRoughness = 0.14;
                e.CoveRadiusFactor = 0.7; e.SizeFactor = 3.5;
                e.SkyTop = G(0.05f); e.SkyHorizon = G(0.015f); e.SkyBottom = G(0.005f); e.EnvironmentIntensity = 1;
                e.Lights.Add(new AreaLight { Name = "Overhead", Direction = new(0, -0.35, 1), DistanceFactor = 1.8, Width = 1.3, Height = 0.9, Intensity = 0.9 });
                e.Lights.Add(new AreaLight { Name = "Rim Left", Direction = new(-1, 0.45, 0.4), DistanceFactor = 1.5, Width = 0.25, Height = 1.6, Intensity = 0.8, Color = new(0.9f, 0.95f, 1f) });
                e.Lights.Add(new AreaLight { Name = "Rim Right", Direction = new(1, 0.45, 0.4), DistanceFactor = 1.5, Width = 0.25, Height = 1.6, Intensity = 0.8, Color = new(0.9f, 0.95f, 1f) });
                e.Lights.Add(new AreaLight { Name = "Front Kicker", Direction = new(-0.4, -1, 0.35), DistanceFactor = 2.4, Width = 0.8, Height = 0.6, Intensity = 0.25 });
                break;
            case "Warm Tabletop":
                e.Backdrop = BackdropShape.Cyclorama;
                e.BackdropColor = new(0.56f, 0.42f, 0.29f); e.BackdropRoughness = 0.75; e.FloorReflectivity = 0.1; e.ReflectionRoughness = 0.28;
                e.CoveRadiusFactor = 0.8; e.SizeFactor = 3.5;
                e.SkyTop = new(1f, 0.95f, 0.88f); e.SkyHorizon = new(0.85f, 0.75f, 0.6f); e.SkyBottom = new(0.4f, 0.32f, 0.24f); e.EnvironmentIntensity = 0.45;
                e.Lights.Add(new AreaLight { Name = "Window", Direction = new(-1, -0.4, 0.55), DistanceFactor = 2.0, Width = 1.6, Height = 1.2, Intensity = 1.4, Color = new(1f, 0.84f, 0.64f) });
                e.Lights.Add(new AreaLight { Name = "Bounce", Direction = new(1, -0.6, 0.5), DistanceFactor = 2.2, Width = 1.2, Height = 1.2, Intensity = 0.3, Color = new(0.8f, 0.88f, 1f) });
                break;
            case "Grey Room":
                e.Backdrop = BackdropShape.Box;
                e.BackdropColor = G(0.2f); e.BackdropRoughness = 0.7; e.FloorReflectivity = 0.15; e.ReflectionRoughness = 0.28;
                e.CoveRadiusFactor = 0.5; e.SizeFactor = 3.0;
                e.SkyTop = G(1f); e.SkyHorizon = G(0.7f); e.SkyBottom = G(0.3f); e.EnvironmentIntensity = 0.8;
                e.Lights.Add(new AreaLight { Name = "Ceiling", Direction = new(0, 0, 1), DistanceFactor = 1.8, Width = 2.0, Height = 2.0, Intensity = 1.1 });
                e.Lights.Add(new AreaLight { Name = "Left", Direction = new(-1, -0.4, 0.5), DistanceFactor = 2.0, Width = 1.0, Height = 1.2, Intensity = 0.45 });
                e.Lights.Add(new AreaLight { Name = "Right", Direction = new(1, -0.4, 0.5), DistanceFactor = 2.0, Width = 1.0, Height = 1.2, Intensity = 0.45 });
                break;
            case "Outdoor Overcast":
                e.Backdrop = BackdropShape.FloorOnly;
                e.BackdropColor = new(0.2f, 0.2f, 0.19f); e.BackdropRoughness = 0.9; e.FloorReflectivity = 0.05; e.ReflectionRoughness = 0.3;
                e.CoveRadiusFactor = 0; e.SizeFactor = 40;
                e.SkyTop = new(1.05f, 1.08f, 1.15f); e.SkyHorizon = new(0.6f, 0.62f, 0.66f); e.SkyBottom = new(0.18f, 0.18f, 0.17f); e.EnvironmentIntensity = 1.1;
                break;
            case "Black Stage":
                // For scenes lit by their own lamps (imported glTF lights, emissive parts): a dark matte floor in a black
                // void, no soft boxes and no sky, so all the light in the picture comes from the model.
                e.Backdrop = BackdropShape.FloorOnly;
                e.BackdropColor = G(0.05f); e.BackdropRoughness = 0.8; e.FloorReflectivity = 0.04; e.ReflectionRoughness = 0.35;
                e.CoveRadiusFactor = 0; e.SizeFactor = 18;
                e.SkyTop = e.SkyHorizon = e.SkyBottom = G(0f); e.EnvironmentIntensity = 1;
                e.SkyGlowIntensity = 0;
                break;
        }
        return e;
    }

    /// <summary>Scene size used by all relative factors.</summary>
    public static double SceneScale(Box3d bounds)
    {
        if (bounds.IsEmpty) return 100;
        var d = bounds.Diagonal;
        return d > 1e-9 ? d : 1;
    }

    /// <summary>
    /// Studio frame for <paramref name="sceneBounds"/>. With <see cref="FaceCamera"/> and a view direction, studio +Y is
    /// the horizontal component of the view direction; otherwise world +Y (Fusion's front view).
    /// </summary>
    public StudioFrame GetStudioFrame(Box3d sceneBounds, Vec3d? viewDirection = null)
    {
        if (sceneBounds.IsEmpty) sceneBounds = new Box3d(new Vec3d(-50, -50, 0), new Vec3d(50, 50, 100));
        var back = Vec3d.UnitY;
        if (FaceCamera && viewDirection is { } v)
        {
            var h = new Vec3d(v.X, v.Y, 0);
            if (h.Length > 1e-3 * Math.Max(1e-12, v.Length)) back = h.Normalized();
        }
        var right = Vec3d.Cross(back, Vec3d.UnitZ).Normalized();
        var c = sceneBounds.Center;
        var origin = new Vec3d(c.X, c.Y, sceneBounds.Min.Z - GroundOffset);
        return new StudioFrame(origin, right, back, SceneScale(sceneBounds));
    }

    /// <summary>Interior dimensions of the backdrop in the studio frame (floor at z = 0).</summary>
    internal (double HalfWidth, double Front, double Back, double Height, double Cove) RoomExtents(double scale, Vec3d centreLocal)
    {
        double size = Math.Max(1.0, SizeFactor) * scale;
        double back = centreLocal.Y + 0.5 * size;
        double front = centreLocal.Y - 1.5 * size;
        double halfWidth = Backdrop == BackdropShape.Box ? 0.7 * size : 1.6 * size;
        double height = Math.Max(centreLocal.Z * 2, 1.2 * size);
        double cove = Math.Max(0, CoveRadiusFactor) * scale;
        cove = Math.Min(cove, 0.9 * Math.Min(Math.Min(back - front, height), halfWidth));
        if (Backdrop == BackdropShape.FloorOnly) { halfWidth = 2 * size; front = -2 * size; back = 2 * size; }
        return (halfWidth, front, back, height, cove);
    }

    /// <summary>Backdrop geometry fitted to the model, oriented with studio +Y = world +Y.</summary>
    public ShapeMesh BuildBackdrop(Box3d sceneBounds) => BuildBackdrop(sceneBounds, null);

    /// <summary>
    /// World-space backdrop geometry (inward-facing normals) fitted around <paramref name="sceneBounds"/>, with its floor at
    /// <c>sceneBounds.Min.Z - GroundOffset</c>. When <paramref name="viewDirection"/> is given and <see cref="FaceCamera"/>
    /// is set, the back wall is placed opposite the camera.
    /// </summary>
    public ShapeMesh BuildBackdrop(Box3d sceneBounds, Vec3d? viewDirection)
    {
        var mesh = new ShapeMesh();
        if (Backdrop == BackdropShape.None) return mesh;
        var frame = GetStudioFrame(sceneBounds, viewDirection);
        var centreLocal = frame.ToLocal(sceneBounds.IsEmpty ? frame.Origin : sceneBounds.Center);
        var (hw, front, back, height, cove) = RoomExtents(frame.Scale, centreLocal);
        mesh.Faces.Add(new MeshFace { Kind = SurfaceKind.Other, Name = "Backdrop" });

        if (Backdrop == BackdropShape.FloorOnly)
        {
            double t = 0.01 * frame.Scale;
            var lo = new Vec3d(-hw, front, t); var hi = new Vec3d(hw, back, t);
            AddPanel(mesh, frame, lo, hi, t, axis: 2, sign: -1, (-hw, hw), (front, back), 16, 16);
            return mesh;
        }

        double r = Math.Max(cove, 1e-4 * frame.Scale);
        if (Backdrop == BackdropShape.Cyclorama)
        {
            // Inner box: flat along X (no side walls), floor at z = 0, back wall at y = back.
            var lo = new Vec3d(-hw, front, r); var hi = new Vec3d(hw, back - r, height);
            AddPanel(mesh, frame, lo, hi, r, axis: 2, sign: -1, (-hw, hw), (front, back), 24, 28);
            AddPanel(mesh, frame, lo, hi, r, axis: 1, sign: +1, (0, height), (-hw, hw), 20, 24);
        }
        else
        {
            var lo = new Vec3d(-hw + r, front, r); var hi = new Vec3d(hw - r, back - r, height);
            AddPanel(mesh, frame, lo, hi, r, axis: 2, sign: -1, (-hw, hw), (front, back), 24, 28);
            AddPanel(mesh, frame, lo, hi, r, axis: 1, sign: +1, (0, height), (-hw, hw), 20, 24);
            AddPanel(mesh, frame, lo, hi, r, axis: 0, sign: -1, (front, back), (0, height), 28, 20);
            AddPanel(mesh, frame, lo, hi, r, axis: 0, sign: +1, (front, back), (0, height), 28, 20);
        }
        return mesh;
    }

    /// <summary>
    /// Adds one face of the interior of a rounded box (the Minkowski sum of box [lo, hi] and a sphere of radius r).
    /// Grid points on the outer face plane are projected onto the rounded surface, so adjacent panels meet exactly at
    /// 45° on the coves and corners become sphere octants. Ranges are given along the face's two tangent axes.
    /// </summary>
    private static void AddPanel(ShapeMesh mesh, StudioFrame frame, Vec3d lo, Vec3d hi, double r, int axis, int sign,
        (double A, double B) rangeU, (double A, double B) rangeV, int flatSegU, int flatSegV)
    {
        int ua = (axis + 1) % 3, va = (axis + 2) % 3;
        var us = Breakpoints(rangeU.A, rangeU.B, lo[ua], hi[ua], r, flatSegU);
        var vs = Breakpoints(rangeV.A, rangeV.B, lo[va], hi[va], r, flatSegV);
        double plane = sign > 0 ? hi[axis] + r : lo[axis] - r;
        int baseIndex = mesh.Positions.Count;
        Span<double> p = stackalloc double[3];
        foreach (var v in vs)
            foreach (var u in us)
            {
                p[axis] = plane; p[ua] = u; p[va] = v;
                var q = new Vec3d(Math.Clamp(p[0], lo.X, hi.X), Math.Clamp(p[1], lo.Y, hi.Y), Math.Clamp(p[2], lo.Z, hi.Z));
                var d = new Vec3d(p[0], p[1], p[2]) - q;
                var n = d.Normalized();
                var pos = q + n * r;
                mesh.AddVertex(frame.ToWorld(pos), frame.DirToWorld(-n));
            }
        int nu = us.Count;
        for (int j = 0; j + 1 < vs.Count; j++)
            for (int i = 0; i + 1 < nu; i++)
            {
                int a = baseIndex + j * nu + i, b = a + 1, c = a + nu, d = c + 1;
                AddOriented(mesh, a, b, d);
                AddOriented(mesh, a, d, c);
            }
    }

    private static void AddOriented(ShapeMesh mesh, int a, int b, int c)
    {
        var pa = mesh.Positions[a]; var pb = mesh.Positions[b]; var pc = mesh.Positions[c];
        var ng = Vec3d.Cross(pb - pa, pc - pa);
        if (ng.LengthSquared < 1e-24) return;
        var ns = mesh.Normals[a] + mesh.Normals[b] + mesh.Normals[c];
        if (Vec3d.Dot(ng, ns) < 0) mesh.AddTriangle(a, c, b, 0); else mesh.AddTriangle(a, b, c, 0);
    }

    /// <summary>Grid coordinates along one tangent axis: dense, angle-uniform spacing on the rounded parts.</summary>
    private static List<double> Breakpoints(double a, double b, double lo, double hi, double r, int flatSeg)
    {
        const int RoundSeg = 16;
        var list = new List<double>();
        void Add(double x) { if (list.Count == 0 || x > list[^1] + 1e-9 * Math.Max(1, Math.Abs(x))) list.Add(x); }
        // Rounded part below lo: x = lo - r·tan(φ), φ from 45° to 0.
        if (a < lo)
            for (int i = RoundSeg; i >= 0; i--)
            {
                var x = lo - r * Math.Tan(Math.PI / 4 * i / RoundSeg);
                if (x >= a - 1e-12) Add(Math.Max(x, a));
            }
        double fa = Math.Max(a, lo), fb = Math.Min(b, hi);
        if (fb > fa)
            for (int i = 0; i <= flatSeg; i++) Add(fa + (fb - fa) * i / flatSeg);
        if (b > hi)
            for (int i = 0; i <= RoundSeg; i++)
            {
                var x = hi + r * Math.Tan(Math.PI / 4 * i / RoundSeg);
                if (x <= b + 1e-12) Add(Math.Min(x, b));
            }
        return list;
    }

    /// <summary>
    /// World-space emitters for the light rig. Lights are placed by <see cref="PlaceRigDirection"/> and pulled in
    /// so they stay inside the backdrop walls.
    /// </summary>
    public IReadOnlyList<AreaLightRect> BuildLightRects(Box3d sceneBounds, Vec3d? viewDirection = null)
    {
        var result = new List<AreaLightRect>();
        if (sceneBounds.IsEmpty) sceneBounds = new Box3d(new Vec3d(-50, -50, 0), new Vec3d(50, 50, 100));
        var frame = GetStudioFrame(sceneBounds, viewDirection);
        var centre = sceneBounds.Center;
        var centreLocal = frame.ToLocal(centre);
        var (hw, front, back, _, _) = RoomExtents(frame.Scale, centreLocal);
        double s = frame.Scale;
        foreach (var l in Lights)
        {
            if (l.Intensity <= 0 || l.Width <= 0 || l.Height <= 0) continue;
            var dl = l.Direction.Normalized();
            if (dl.IsZero()) continue;
            dl = PlaceRigDirection(dl);
            double w = l.Width * s, h = l.Height * s;
            double dist = Math.Max(1e-3, l.DistanceFactor) * s;
            double margin = 0.5 * Math.Max(w, h) + 0.02 * s;
            // Keep the soft box inside the room (convex region containing the scene centre).
            if (Backdrop is BackdropShape.Cyclorama or BackdropShape.Box)
            {
                if (dl.Y > 1e-9) dist = Math.Min(dist, Math.Max(0.05 * s, (back - margin - centreLocal.Y) / dl.Y));
                if (Backdrop == BackdropShape.Box && Math.Abs(dl.X) > 1e-9) dist = Math.Min(dist, Math.Max(0.05 * s, (hw - margin - Math.Abs(centreLocal.X)) / Math.Abs(dl.X)));
            }
            if (Backdrop != BackdropShape.None && dl.Z < -1e-9) dist = Math.Min(dist, Math.Max(0.05 * s, (centreLocal.Z - margin) / -dl.Z));
            var dirW = frame.DirToWorld(dl).Normalized();
            var c = centre + dirW * dist;
            var n = -dirW;
            var uAxis = Vec3d.Cross(Vec3d.UnitZ, n);
            if (uAxis.LengthSquared < 1e-8) uAxis = frame.Right;
            uAxis = uAxis.Normalized();
            var vAxis = Vec3d.Cross(n, uAxis).Normalized();
            var halfU = uAxis * (0.5 * w); var halfV = vAxis * (0.5 * h);
            // Radiance such that irradiance at the centre (facing the light) is π·Intensity.
            double a = 0.5 * w, b = 0.5 * h;
            double omega = 4 * Math.Asin(Math.Min(1, a * b / Math.Sqrt((a * a + dist * dist) * (b * b + dist * dist))));
            double scale = l.Intensity * Math.PI / Math.Max(omega, 1e-9);
            var rad = new Vec3d(Math.Max(0, l.Color.R) * scale, Math.Max(0, l.Color.G) * scale, Math.Max(0, l.Color.B) * scale);
            result.Add(new AreaLightRect(c, halfU, halfV, n, rad, l.Visible, l.Name));
        }
        return result;
    }

    /// <summary>Environment radiance seen along world direction <paramref name="direction"/> (vertical gradient).</summary>
    public ColorRgba SkyRadiance(Vec3d direction)
    {
        var d = direction.Normalized();
        return SkyGradient(SkyTop, SkyHorizon, SkyBottom, (float)d.Z, (float)EnvironmentIntensity);
    }

    internal static ColorRgba SkyGradient(ColorRgba top, ColorRgba horizon, ColorRgba bottom, float z, float intensity)
    {
        z = Math.Clamp(z, -1f, 1f);
        float t = MathF.Sqrt(MathF.Abs(z));
        t = t * t * (3 - 2 * t);
        var c = z >= 0 ? ColorRgba.Lerp(horizon, top, t) : ColorRgba.Lerp(horizon, bottom, t);
        return new ColorRgba(MathF.Max(0, c.R) * intensity, MathF.Max(0, c.G) * intensity, MathF.Max(0, c.B) * intensity, 1);
    }

    /// <summary>Material used for the backdrop surfaces.</summary>
    public PbrMaterial BackdropMaterial() => new()
    {
        Name = "Backdrop",
        Category = "Studio",
        BaseColor = BackdropColor,
        Metallic = 0,
        Roughness = (float)Math.Clamp(BackdropRoughness, 0, 1),
        Ior = 1.5f,
        ClearCoat = (float)Math.Clamp(FloorReflectivity, 0, 1),
        ClearCoatRoughness = (float)Math.Clamp(ReflectionRoughness, 0, 1),
    };
}
