using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Materials;
using TarazedCad.Mathematics;
using TarazedCad.Rendering;

namespace TarazedCad.Core.RenderBridge;

/// <summary>Builds path-tracer scenes from the evaluated design (Fusion's Render workspace back end).</summary>
public static class RenderService
{
    public const string DefaultMaterial = "Aluminum - Anodized Black";

    /// <summary>The material a body renders with: its appearance, else its imported colour as plastic, else the default.</summary>
    public static PbrMaterial MaterialFor(Document doc, EvalBody b)
    {
        // Precedence: an assigned library appearance, the imported file's own material, its imported colour, the
        // default. The body's colour override then tints it, and opacity below 1 becomes transmission. Always a clone,
        // so the caller may change it.
        doc.Bodies.TryGetValue(b.Key, out var meta);
        PbrMaterial m;
        if (meta?.Material != null && MaterialLibrary.All.Any(x => x.Name == meta.Material)) m = MaterialLibrary.Get(meta.Material).Clone();
        // A plain colour given to the body (body.color) in place of a material: satin paint of that colour.
        else if (meta?.Color is { } plain && b.SourceMaterial == null) m = FaceAppearance.ColourMaterial(plain);
        else if (b.SourceMaterial != null) m = b.SourceMaterial.Clone();
        else if (b.SourceColor is { } c) m = ImportedColourMaterial(c.WithAlpha(1));
        else m = DefaultViewportMaterial();
        if (meta?.Color is { } tint) m.BaseColor = tint;
        if (meta != null && meta.Opacity < 1) m.Transmission = (float)(1 - meta.Opacity);
        return m;
    }

    /// <summary>
    /// Material for a body that only has a colour from the file it was imported from (STEP colours: KiCad boards and
    /// part models, vendor CAD). The colour picks the kind of surface so imported electronics render like the real
    /// thing without assigning appearances one by one: warm yellow → gold plating, orange-brown → copper, light
    /// neutral grey → satin metal (pins, shields, tin), saturated green/blue/red/black boards → solder mask with a
    /// coat, near-black → moulded package, anything else → glossy plastic. Assigned appearances always win.
    /// </summary>
    public static PbrMaterial ImportedColourMaterial(Imaging.ColorRgba c)
    {
        // Classify in sRGB (the values people and files pick colours in), via the standard RGB → HSV conversion: value
        // = max channel, saturation = (max − min) / max, hue in degrees (0 red, 60 yellow, 120 green, 240 blue).
        float r = Imaging.ColorRgba.LinearToSrgb(c.R), g = Imaging.ColorRgba.LinearToSrgb(c.G), bl = Imaging.ColorRgba.LinearToSrgb(c.B);
        float max = Math.Max(r, Math.Max(g, bl)), min = Math.Min(r, Math.Min(g, bl));
        float value = max, sat = max > 1e-4f ? (max - min) / max : 0;
        float hue = 0;
        if (max - min > 1e-4f)
        {
            hue = max == r ? 60 * ((g - bl) / (max - min)) : max == g ? 60 * ((bl - r) / (max - min) + 2) : 60 * ((r - g) / (max - min) + 4);
            if (hue < 0) hue += 360;
        }
        PbrMaterial Mat(string name, float metallic, float rough, float coat = 0) => new()
        {
            Name = name, Category = "Imported", BaseColor = c, Metallic = metallic, Roughness = rough, ClearCoat = coat, ClearCoatRoughness = 0.2f,
        };
        if (sat > 0.3f && value > 0.5f && hue is >= 30 and <= 62) return Mat("Imported gold", 1, 0.24f);
        if (sat > 0.45f && value > 0.4f && hue is >= 8 and < 30) return Mat("Imported copper", 1, 0.3f);
        if (sat < 0.12f && value is >= 0.6f and <= 0.9f) return Mat("Imported metal", 1, 0.32f);
        if (sat > 0.35f && value is > 0.08f and < 0.6f && hue is > 80 and < 260) return Mat("Imported solder mask", 0, 0.34f, coat: 0.35f);
        if (value < 0.2f) return Mat("Imported black", 0, 0.42f);
        return Mat("Imported plastic", 0, 0.3f);
    }

    /// <summary>Neutral "steel satin" look of unassigned bodies (Fusion's default appearance).</summary>
    public static PbrMaterial DefaultViewportMaterial() => new()
    {
        Name = "Default", BaseColor = new Imaging.ColorRgba(0.62f, 0.64f, 0.66f), Metallic = 0.6f, Roughness = 0.38f, Category = "Default",
    };

    public static RenderScene BuildScene(CadSession session, RenderCamera camera, TessellationOptions? tess = null)
        // The assembly as shown (previewed joint drives, exploded view): components placed by the presentation pose.
        => BuildScene(session, camera, tess, Assemble.AssemblyPresentation.For(session).Pose(session));

    /// <summary>
    /// The scene with components placed by <paramref name="pose"/> (an animation frame's explode amount or drive values)
    /// instead of the pose shown. Body instances carry their <see cref="EvalBody"/> in <see cref="RenderInstance.Tag"/>.
    /// </summary>
    public static RenderScene BuildScene(CadSession session, RenderCamera camera, TessellationOptions? tess, Assemble.AssemblyPose pose)
    {
        var doc = session.Doc;
        tess ??= TessellationOptions.Fine;
        var ctx = new EvalContext(session.Kernel, doc, pose.DisplayState(session.State), new RemoveFeature(), session.Result!.Parameters, tess);
        var scene = new RenderScene { Camera = camera, Environment = PhotoBoxEnvironment.Create(doc.Render.Environment) };
        var env = scene.Environment;
        env.EnvironmentRotation = doc.Render.EnvironmentRotation;
        env.KeyAzimuth = doc.Render.LightAngle;
        env.KeyElevation = doc.Render.LightHeight;
        if (doc.Render.FloorReflectivity >= 0) env.FloorReflectivity = doc.Render.FloorReflectivity;
        env.GroundOffset = Math.Max(0, doc.Render.FloorGap);
        Plane3d? cut = doc.Section.Enabled && doc.Render.ApplySection ? doc.Section.CutPlane : null;
        foreach (var b in session.State.Bodies)
        {
            if (!ExportOp.BodyIsVisible(doc, b)) continue;
            // Solids are tessellated afresh at render quality (not the cached display mesh); the mesh stays in body
            // coordinates and the instance transform places it in the world.
            var mesh = b.Appearance(b.Shape != null ? session.Kernel.Tessellate(b.Shape, tess) : b.Mesh(session.Kernel, tess));
            var world = ctx.ComponentToWorld(b.ComponentId);
            var material = MaterialFor(doc, b);
            var decals = DecalService.ForBody(doc, b.Key, mesh);
            // Faces painted on their own (found on this tessellation before it is cut).
            var painted = FaceAppearance.For(doc, b, mesh);
            if (cut is { } plane)
            {
                // Cutaway: keep the part behind the plane and close the cut with caps of the body's material.
                if (doc.Section.Caps)
                {
                    var cap = MeshSection.Cap(MeshSection.Slice(mesh, world, plane), plane);
                    if (!cap.IsEmpty)
                        scene.Instances.Add(new RenderInstance { Mesh = cap, Transform = Mat4d.Identity, Material = CapMaterial(FaceAppearance.Traced(material)), Name = ctx.BodyName(b) + " (cut)" });
                }
                mesh = MeshSection.Clip(mesh, LocalPlane(plane, world));
                if (mesh.IsEmpty) continue;
            }
            // One instance per body; a body with painted faces is one instance for its unpainted faces and one per paint.
            foreach (var (part, look, label, which) in FaceAppearance.Parts(mesh, material, painted))
                scene.Instances.Add(new RenderInstance
                {
                    Mesh = part, Transform = world, Material = FaceAppearance.Traced(look), Name = label == null ? ctx.BodyName(b) : $"{ctx.BodyName(b)} ({label})", Decals = decals, Tag = b, Part = which,
                });
        }
        if (doc.Render.SceneLights) scene.Lights.AddRange(SceneLights(session.State.Lights, doc.Render.SceneLightScale));
        if (doc.Explode is { RenderTrails: true } ex && pose.Trails.Count > 0)
            scene.Instances.Add(new RenderInstance { Mesh = pose.TrailMesh(ex.TrailDiameter), Material = Assemble.AssemblyPose.TrailMaterial(), Name = "Trail lines" });
        return scene;
    }

    /// <summary>A world plane expressed in the coordinates of a body placed by <paramref name="world"/>.</summary>
    public static Plane3d LocalPlane(Plane3d plane, Mat4d world)
    {
        if (world.IsIdentity) return plane;
        // Map a point and two in-plane directions back into body coordinates and rebuild the normal from them, which
        // also holds for a placement with scale.
        var inv = world.Inverse();
        var f = Frame3d.FromNormal(plane.Point, plane.Normal);
        var p0 = inv.TransformPoint(f.Origin); var p1 = inv.TransformPoint(f.Origin + f.XDir); var p2 = inv.TransformPoint(f.Origin + f.YDir);
        var n = Vec3d.Cross(p1 - p0, p2 - p0);
        return new Plane3d(p0, n);
    }

    /// <summary>Untextured version of a material for section caps (the cut face has no texture coordinates).</summary>
    public static PbrMaterial CapMaterial(PbrMaterial m)
    {
        if (!m.HasTextures) return m;
        var c = m.Clone();
        // The texture's average colour is folded into the base colour, so the cap matches the textured surface overall.
        if (m.BaseColorTexture is { } t)
        {
            var avg = t.Average();
            c.BaseColor = new Imaging.ColorRgba(m.BaseColor.R * avg.X, m.BaseColor.G * avg.Y, m.BaseColor.B * avg.Z, m.BaseColor.A);
        }
        c.BaseColorTexture = null; c.MetallicRoughnessTexture = null; c.NormalTexture = null; c.EmissiveTexture = null; c.OcclusionTexture = null;
        c.AlphaMode = AlphaMode.Opaque;
        return c;
    }

    /// <summary>Renderer irradiance per lux: 1000 lux (a bright interior / studio) ≈ the white sky of radiance 1 (irradiance π).</summary>
    public const double IrradiancePerLux = Math.PI / 1000;

    /// <summary>
    /// Imported lamps in renderer units. glTF point/spot intensity is candela (lux at 1 m), directional is lux; distances
    /// here are mm, so radiant intensity = cd · IrradiancePerLux · 10⁶ mm².
    /// </summary>
    public static IEnumerable<PunctualLight> SceneLights(IEnumerable<ImportedLight> lights, double scale)
    {
        foreach (var l in lights)
        {
            if (!(l.Intensity > 0) || !double.IsFinite(l.Intensity) || !(scale > 0)) continue;
            var type = l.Type switch { "spot" => PunctualLightType.Spot, "directional" => PunctualLightType.Directional, _ => PunctualLightType.Point };
            double k = type == PunctualLightType.Directional ? IrradiancePerLux : IrradiancePerLux * 1e6;
            yield return new PunctualLight
            {
                Name = l.Name, Type = type, Position = l.Position, Direction = l.Direction.IsZero() ? -Vec3d.UnitZ : l.Direction.Normalized(),
                Color = l.Color, Intensity = l.Intensity * k * scale, Range = Math.Max(0, l.Range),
                InnerCone = Math.Clamp(l.InnerCone, 0, Math.PI / 2), OuterCone = Math.Clamp(Math.Max(l.OuterCone, l.InnerCone), 0, Math.PI / 2),
            };
        }
    }

    /// <summary>
    /// Render-layer settings for <paramref name="setup"/>. Illustrated styles are display-referred (exposure 1, no tone
    /// curve) and use about 1.5·√samples anti-aliasing samples instead of the path tracer's sample count.
    /// </summary>
    public static RenderSettings Settings(RenderSetup setup)
    {
        bool illustrated = setup.Style.IsIllustrated();
        return new RenderSettings
        {
            Width = setup.Width, Height = setup.Height, MaxBounces = setup.MaxBounces,
            SamplesPerPixel = illustrated ? IllustratedSamples(setup.Samples) : setup.Samples,
            Exposure = illustrated ? 1f : (float)setup.Exposure,
            ToneMapping = illustrated ? Imaging.ToneMapping.None : setup.ToneMapping,
            Denoise = setup.Denoise && !illustrated, TransparentBackground = setup.TransparentBackground,
            Style = setup.Style, StyleOptions = setup.StyleOptions(), Device = setup.Device,
        };
    }

    /// <summary>
    /// The render workspace's shot: the design seen by <paramref name="viewCamera"/> (the 3D view's camera at the image's
    /// aspect; null = framed from the front-left above), with the setup's depth of field. Throws what BuildScene throws.
    /// </summary>
    public static RenderScene ViewScene(CadSession session, RenderCamera? viewCamera)
    {
        var setup = session.Doc.Render;
        var aspect = setup.Width / (double)setup.Height;
        var camera = viewCamera ?? FrameAll(session, new Vec3d(-1, 1.2, -0.8), 0.6, aspect);
        if (setup.DepthOfField) { camera.ApertureRadius = setup.Aperture * 0.5; camera.FocusDistance = Vec3d.Distance(camera.Position, camera.Target); }
        return BuildScene(session, camera);
    }

    /// <summary>Anti-aliasing samples of an illustrated render for a path-traced sample count (32 → 8, 128 → 17, 2048 → 68).</summary>
    public static int IllustratedSamples(int samples) => Math.Clamp((int)Math.Round(Math.Sqrt(Math.Max(1, samples)) * 1.5), 4, 96);

    /// <summary>Camera framing all visible bodies from a direction (used for scripted renders).</summary>
    public static RenderCamera FrameAll(CadSession session, Vec3d viewDirection, double fovY, double aspect)
    {
        var box = Box3d.Empty;
        var ctx = new EvalContext(session.Kernel, session.Doc, session.State, new RemoveFeature(), session.Result!.Parameters, session.Evaluator.Tessellation);
        var pose = Assemble.AssemblyPresentation.For(session).Pose(session);
        foreach (var b in session.State.Bodies.Where(b => ExportOp.BodyIsVisible(session.Doc, b)))
            box.Add(pose.Moved ? ctx.MeshOf(b).Bounds().Transformed(pose.World(b.ComponentId)) : ctx.WorldBounds(b));
        if (box.IsEmpty) box = new Box3d(new Vec3d(-50, -50, 0), new Vec3d(50, 50, 50));
        return RenderCamera.Frame(box, viewDirection, fovY, aspect);
    }
}
