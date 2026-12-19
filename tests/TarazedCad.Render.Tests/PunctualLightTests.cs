using System.Numerics;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Rendering.Tests;

/// <summary>Shared helpers for scenes lit by punctual lamps.</summary>
internal static class Lamp
{
    public static readonly PbrMaterial Matte = new() { Name = "matte", BaseColor = new ColorRgba(0.8f, 0.8f, 0.8f), Roughness = 1, Metallic = 0 };

    /// <summary>No backdrop, no soft boxes, black sky: only the scene's lamps light anything.</summary>
    public static PhotoBoxEnvironment BlackEnv()
    {
        var e = T.Furnace();
        e.SkyTop = e.SkyHorizon = e.SkyBottom = new ColorRgba(0, 0, 0);
        return e;
    }

    /// <summary>A large matte plane at z = 0 plus optional extra instances and lamps.</summary>
    public static RenderScene PlaneScene(PhotoBoxEnvironment? env = null, PbrMaterial? mat = null, params PunctualLight[] lights)
    {
        var scene = new RenderScene { Environment = env ?? BlackEnv() };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Plane(-2000, -2000, 2000, 2000), mat ?? Matte, null, "plane"));
        scene.Lights.AddRange(lights);
        return scene;
    }

    /// <summary>Straight-down orthographic view of the w × h patch centred on (x, y) of the z = 0 plane.</summary>
    public static Image View(RenderScene scene, double x, double y, double w, double h, int pw, int ph, int spp, int bounces = 8)
    {
        scene.Camera = new RenderCamera { Position = new Vec3d(x, y, 1000), Target = new Vec3d(x, y, 0), Up = Vec3d.UnitY, Orthographic = true, OrthoHeight = h };
        var st = T.Small(pw, ph, spp);
        st.MaxBounces = bounces;
        return T.Render(scene, st);
    }

    /// <summary>Largest colour component (ignores alpha).</summary>
    public static float MaxRgb(Image img)
    {
        float m = 0;
        for (int i = 0; i < img.Pixels.Length; i += 4) m = MathF.Max(m, MathF.Max(img.Pixels[i], MathF.Max(img.Pixels[i + 1], img.Pixels[i + 2])));
        return m;
    }

    /// <summary>Mean linear RGB of a 1 mm patch of the plane centred on (x, y).</summary>
    public static Vector3 Patch(RenderScene scene, double x, double y, int spp = 4)
    {
        var img = View(scene, x, y, 1, 1, 6, 6, spp);
        var s = Vector3.Zero;
        for (int i = 0; i < img.Pixels.Length; i += 4) s += new Vector3(img.Pixels[i], img.Pixels[i + 1], img.Pixels[i + 2]);
        return s / (img.Pixels.Length / 4);
    }

    /// <summary>
    /// The renderer's BRDF value f(wo, wi) of <paramref name="mat"/> seen straight on (wo = normal) with light arriving at
    /// cos θ = <paramref name="cosI"/>; reflected radiance = f · irradiance.
    /// </summary>
    public static float Brdf(PbrMaterial mat, float cosI)
    {
        var md = MaterialData.From(mat);
        var wo = Vector3.UnitZ;
        var bsdf = new Bsdf(in md, wo, true, 0f);
        var wi = new Vector3(MathF.Sqrt(MathF.Max(0, 1 - cosI * cosI)), 0, cosI);
        return bsdf.Eval(wo, wi, out _).Y;
    }

    public static PunctualLight Point(double x, double y, double z, double intensity, double radius = 0, double range = 0) =>
        new() { Type = PunctualLightType.Point, Position = new Vec3d(x, y, z), Intensity = intensity, Radius = radius, Range = range };
}

public static class PunctualLightTests
{
    private const double I = 2e4;      // radiant intensity: irradiance 2 at 100 mm

    [Test]
    public static void PointLightFollowsInverseSquareAndCosineLaw()
    {
        double albedo = 0.8;
        // Directly below at h = 100: E = I / h².
        var below = Lamp.Patch(Lamp.PlaneScene(lights: Lamp.Point(0, 0, 100, I)), 0, 0).Y;
        double e0 = I / (100.0 * 100.0);
        Assert.RelNear(albedo / Math.PI * e0, below, 0.03, $"radiance below the lamp {below:F5} vs albedo/π·I/d² {albedo / Math.PI * e0:F5}");
        Assert.RelNear(Lamp.Brdf(Lamp.Matte, 1) * e0, below, 0.005, "radiance below the lamp vs the exact BRDF");

        // Off-axis: d = 125, cos θ = 0.8 → E = I·cos θ / d².
        var off = Lamp.Patch(Lamp.PlaneScene(lights: Lamp.Point(0, 0, 100, I)), 75, 0).Y;
        double e1 = I * 0.8 / (125.0 * 125.0);
        Assert.RelNear(albedo / Math.PI * e1, off, 0.04, $"off-axis radiance {off:F5} vs albedo/π·I·cosθ/d² {albedo / Math.PI * e1:F5}");
        Assert.RelNear(Lamp.Brdf(Lamp.Matte, 0.8f) * e1, off, 0.005, "off-axis radiance vs the exact BRDF");

        // √2 × the distance halves it.
        var far = Lamp.Patch(Lamp.PlaneScene(lights: Lamp.Point(0, 0, 100 * Math.Sqrt(2), I)), 0, 0).Y;
        Assert.RelNear(0.5, far / below, 0.003, $"1/d²: ratio {far / below:F5}");
    }

    [Test]
    public static void SpotConeIsFullInsideZeroOutsideAndSmoothBetween()
    {
        double inner = 20 * Math.PI / 180, outer = 30 * Math.PI / 180;
        var spot = new PunctualLight { Type = PunctualLightType.Spot, Position = new Vec3d(0, 0, 100), Direction = new Vec3d(0, 0, -1), Intensity = I, InnerCone = inner, OuterCone = outer };
        double Ratio(double deg)
        {
            double r = 100 * Math.Tan(deg * Math.PI / 180);
            var s = Lamp.Patch(Lamp.PlaneScene(lights: spot), r, 0).Y;
            var p = Lamp.Patch(Lamp.PlaneScene(lights: Lamp.Point(0, 0, 100, I)), r, 0).Y;
            Assert.True(p > 0, "reference lit");
            return s / p;
        }
        Assert.RelNear(1, Ratio(0), 1e-4, "on the axis");
        Assert.RelNear(1, Ratio(12), 1e-4, "inside the inner cone");
        Assert.True(Ratio(33) == 0, "outside the outer cone");
        double cosI = Math.Cos(inner), cosO = Math.Cos(outer);
        foreach (var deg in new[] { 22.0, 25.0, 28.0 })
        {
            // The patch is 1 mm wide: the cone factor varies a little across it.
            double t = Math.Clamp((Math.Cos(deg * Math.PI / 180) - cosO) / (cosI - cosO), 0, 1);
            double expect = t * t * (3 - 2 * t);
            double got = Ratio(deg);
            Assert.Near(expect, got, 0.01, $"{deg}°: cone factor {got:F4}, smoothstep {expect:F4}");
            Assert.True(got > 0.02 && got < 0.98, $"{deg}° lies in the soft edge: {got:F4}");
        }
    }

    [Test]
    public static void DirectionalLightGivesUniformIrradiance()
    {
        var dir = new Vec3d(1, 0, -2).Normalized();
        double cos = 2 / Math.Sqrt(5);
        var sun = new PunctualLight { Type = PunctualLightType.Directional, Direction = dir, Intensity = 3, Position = new Vec3d(1e6, 1e6, -1e6) };
        var a = Lamp.Patch(Lamp.PlaneScene(lights: sun), 0, 0).Y;
        var b = Lamp.Patch(Lamp.PlaneScene(lights: sun), 700, -300).Y;
        var c = Lamp.Patch(Lamp.PlaneScene(lights: sun), -1200, 1500).Y;
        Assert.RelNear(a, b, 1e-4, "uniform across the plane");
        Assert.RelNear(a, c, 1e-4, "uniform across the plane");
        Assert.RelNear(Lamp.Brdf(Lamp.Matte, (float)cos) * 3 * cos, a, 0.005, "f · I · cos θ");
        Assert.RelNear(0.8 / Math.PI * 3 * cos, a, 0.05, $"≈ albedo/π · I · cos θ: {a:F5}");

        // Head-on: radiance albedo/π · I.
        var top = new PunctualLight { Type = PunctualLightType.Directional, Direction = -Vec3d.UnitZ, Intensity = 3 };
        Assert.RelNear(0.8 / Math.PI * 3, Lamp.Patch(Lamp.PlaneScene(lights: top), 50, 50).Y, 0.03, "head-on sun");
        // From below the plane: nothing.
        var under = new PunctualLight { Type = PunctualLightType.Directional, Direction = Vec3d.UnitZ, Intensity = 3 };
        Assert.True(Lamp.Patch(Lamp.PlaneScene(lights: under), 0, 0).Y == 0, "light from behind the surface");
    }

    [Test]
    public static void RangeAttenuationAndColour()
    {
        var full = Lamp.Patch(Lamp.PlaneScene(lights: Lamp.Point(0, 0, 100, I)), 0, 0).Y;
        var ranged = Lamp.Patch(Lamp.PlaneScene(lights: Lamp.Point(0, 0, 100, I, range: 150)), 0, 0).Y;
        double w = 1 - Math.Pow(100.0 / 150, 4);
        Assert.RelNear(w * w, ranged / full, 1e-3, $"glTF range window: {ranged / full:F5} vs {w * w:F5}");
        Assert.True(Lamp.Patch(Lamp.PlaneScene(lights: Lamp.Point(0, 0, 100, I, range: 95)), 0, 0).Y == 0, "beyond the range");

        var tinted = Lamp.Point(0, 0, 100, I);
        tinted.Color = new ColorRgba(1f, 0.5f, 0.25f);
        var rgb = Lamp.Patch(Lamp.PlaneScene(lights: tinted), 0, 0);
        Assert.RelNear(full, rgb.X, 1e-4, "red channel = white lamp");
        Assert.RelNear(0.5, rgb.Y / rgb.X, 1e-4, "green / red");
        Assert.RelNear(0.25, rgb.Z / rgb.X, 1e-4, "blue / red");
    }

    /// <summary>
    /// Per-column ratio of direct light (occluded / unoccluded) across x ∈ [11, 31] under a lamp at (0, 0, 200) with a
    /// 20 mm plate at z = 100 (direct light only: the plate's underside would otherwise bounce some light into the shadow).
    /// </summary>
    private static double[] ShadowProfile(double radius, int spp)
    {
        const int W = 80, H = 4;
        Image Strip(bool plate)
        {
            var scene = Lamp.PlaneScene(lights: Lamp.Point(0, 0, 200, 4 * I, radius));
            if (plate) scene.Instances.Add(new RenderInstance(MeshBuilders.Plane(-10, -10, 10, 10, 100), Lamp.Matte, null, "plate"));
            return Lamp.View(scene, 21, 0, 20, 1, W, H, spp, bounces: 0);
        }
        var lit = Strip(false); var shadowed = Strip(true);
        var ratio = new double[W];
        for (int x = 0; x < W; x++)
        {
            double a = 0, b = 0;
            for (int y = 0; y < H; y++) { a += shadowed[x, y].G; b += lit[x, y].G; }
            ratio[x] = a / b;
        }
        return ratio;
    }

    [Test]
    public static void OccluderCastsHardShadowAndSphereLightAPenumbra()
    {
        // Column c covers x ∈ [11 + c/4, 11 + (c+1)/4]. A point lamp puts the shadow edge at x = 20 (column 36).
        static double X(int c) => 11 + (c + 0.5) / 4;
        var hard = ShadowProfile(0, 4);
        int partialHard = 0;
        for (int c = 0; c < hard.Length; c++)
        {
            if (X(c) < 19.5) Assert.True(hard[c] < 1e-6, $"x = {X(c):F2} in the shadow: {hard[c]:F4}");
            if (X(c) > 20.5) Assert.RelNear(1, hard[c], 1e-4, $"x = {X(c):F2} lit");
            if (hard[c] > 0.05 && hard[c] < 0.95) partialHard++;
        }
        Assert.True(partialHard <= 4, $"hard shadow edge spans {partialHard} columns");

        // A 5 mm sphere: umbra ends near x = 15, penumbra to x = 25, half lit at x = 20.
        var soft = ShadowProfile(5, 128);
        int partialSoft = 0;
        for (int c = 0; c < soft.Length; c++)
        {
            if (X(c) < 14) Assert.True(soft[c] < 0.01, $"umbra at x = {X(c):F2}: {soft[c]:F4}");
            if (X(c) > 26) Assert.True(soft[c] > 0.99, $"fully lit at x = {X(c):F2}: {soft[c]:F4}");
            if (soft[c] > 0.05 && soft[c] < 0.95) partialSoft++;
        }
        Assert.True(partialSoft >= 24, $"penumbra spans only {partialSoft} columns");
        Assert.Near(0.5, (soft[35] + soft[36]) / 2, 0.08, $"half lit at the geometric shadow edge: {(soft[35] + soft[36]) / 2:F3}");
        for (int c = 18; c + 1 < 58; c++) Assert.True(soft[c + 1] >= soft[c] - 0.06, $"penumbra brightens outward at x = {X(c):F2}");

        // Unoccluded, the sphere gives the point lamp's irradiance (exact for a sphere above the horizon).
        var pt = Lamp.Patch(Lamp.PlaneScene(lights: Lamp.Point(0, 0, 200, I)), 30, 0);
        var sph = Lamp.Patch(Lamp.PlaneScene(lights: Lamp.Point(0, 0, 200, I, 5)), 30, 0, 64);
        Assert.RelNear(pt.Y, sph.Y, 0.01, $"sphere lamp {sph.Y:F5} vs point {pt.Y:F5}");
    }

    [Test]
    public static void LampsAreInvisibleAndInvalidOnesIgnored()
    {
        // Looking straight at a large sphere lamp in front of a black void: nothing to see.
        var empty = new RenderScene { Environment = Lamp.BlackEnv() };
        empty.Lights.Add(Lamp.Point(0, 0, 0, 1e6, radius: 30));
        empty.Camera = new RenderCamera { Position = new Vec3d(0, -500, 0), Target = Vec3d.Zero, Up = Vec3d.UnitZ, FovY = 0.3 };
        Assert.True(Lamp.MaxRgb(T.Render(empty, T.Small(12, 12, 4))) == 0, "the lamp is not visible to camera rays");

        var bad = new[]
        {
            Lamp.Point(0, 0, 100, double.NaN), Lamp.Point(0, 0, 100, 0), Lamp.Point(0, 0, 100, -5), Lamp.Point(0, 0, 100, double.PositiveInfinity),
            Lamp.Point(double.NaN, 0, 100, I), new PunctualLight { Type = PunctualLightType.Point, Position = new Vec3d(0, 0, 100), Intensity = I, Color = new ColorRgba(0, 0, 0) },
            new PunctualLight { Type = PunctualLightType.Spot, Position = new Vec3d(0, 0, 100), Direction = Vec3d.Zero, Intensity = I },
            new PunctualLight { Type = PunctualLightType.Directional, Direction = new Vec3d(double.NaN, 0, -1), Intensity = 1 },
        };
        var img = Lamp.View(Lamp.PlaneScene(lights: bad), 0, 0, 50, 50, 8, 8, 4);
        Assert.True(Lamp.MaxRgb(img) == 0 && img.Pixels.All(float.IsFinite), "invalid lamps emit nothing");

        var withBad = Lamp.PlaneScene(lights: bad.Append(Lamp.Point(10, 0, 100, I)).ToArray());
        var alone = Lamp.PlaneScene(lights: Lamp.Point(10, 0, 100, I));
        var a = Lamp.View(withBad, 0, 0, 50, 50, 8, 8, 4); var b = Lamp.View(alone, 0, 0, 50, 50, 8, 8, 4);
        Assert.True(a.Pixels.SequenceEqual(b.Pixels), "invalid lamps are dropped before light selection");
    }

    [Test]
    public static void LampsAddUnbiasedToStudioLights()
    {
        // Soft box + dim sky + lamp: the MIS estimate with all three must equal the sum of the separate renders.
        PhotoBoxEnvironment Env(bool studio)
        {
            var e = Lamp.BlackEnv();
            if (!studio) return e;
            e.SkyTop = e.SkyHorizon = e.SkyBottom = new ColorRgba(0.3f, 0.3f, 0.3f);
            e.Lights.Add(new AreaLight { Direction = new(0.3, 0.2, 1), DistanceFactor = 0.05, Width = 0.03, Height = 0.03, Intensity = 1 });
            return e;
        }
        var lamp = Lamp.Point(20, -10, 80, 6e3, radius: 3);
        double Mean(RenderScene s)
        {
            var img = Lamp.View(s, 10, 5, 4, 4, 8, 8, 256);
            return T.MeanLum(img, 0, 0, 8, 8);
        }
        double both = Mean(Lamp.PlaneScene(Env(true), null, lamp));
        double studio = Mean(Lamp.PlaneScene(Env(true)));
        double lampOnly = Mean(Lamp.PlaneScene(Env(false), null, lamp));
        Assert.True(studio > 0.1 && lampOnly > 0.1 * studio, $"both terms matter: studio {studio:F4}, lamp {lampOnly:F4}");
        Assert.RelNear(studio + lampOnly, both, 0.02, $"combined {both:F4} vs studio {studio:F4} + lamp {lampOnly:F4}");
    }

    [Test]
    public static void LampsIgnoreTheStudioRotation()
    {
        var a = Lamp.PlaneScene(lights: Lamp.Point(30, -20, 60, I));
        var b = Lamp.PlaneScene(lights: Lamp.Point(30, -20, 60, I));
        b.Environment.EnvironmentRotation = 1.3;
        var ia = Lamp.View(a, 0, 0, 120, 120, 16, 16, 4); var ib = Lamp.View(b, 0, 0, 120, 120, 16, 16, 4);
        Assert.True(ia.Pixels.SequenceEqual(ib.Pixels), "lamp positions are world space");
        // The lit spot is centred under the lamp: brighter at (30, −20) than at the mirrored (−30, 20).
        Assert.True(ia[12, 10].G > 2 * ia[3, 5].G, "lit spot under the lamp");
    }

    [Test]
    public static void BlackStageIsLitOnlyByTheScene()
    {
        var names = PhotoBoxEnvironment.Presets;
        Assert.Equal("Black Stage", names[^1]);
        Assert.True(names.Take(7).SequenceEqual(new[] { "Photo Booth", "Soft Box Studio", "Graphite Studio", "Dark Studio", "Warm Tabletop", "Grey Room", "Outdoor Overcast" }), "existing presets keep their order");
        var stage = PhotoBoxEnvironment.Create("black stage");
        Assert.True(stage.Lights.Count == 0 && stage.Backdrop == BackdropShape.FloorOnly, "floor only, no soft boxes");
        Assert.Near(0.05, stage.BackdropColor.G, 0.01);
        Assert.True(stage.FloorReflectivity <= 0.05, "little reflection");

        RenderScene Scene()
        {
            var s = new RenderScene { Environment = PhotoBoxEnvironment.Create("Black Stage") };
            s.Instances.Add(new RenderInstance(MeshBuilders.Sphere(20, 48, 24), Lamp.Matte, Mat4d.Translate(0, 0, 20), "ball"));
            s.Camera = RenderCamera.Frame(new Box3d(new Vec3d(-60, -60, 0), new Vec3d(60, 60, 40)), new Vec3d(0, 1, -0.5), 0.6, 1, 1.2);
            return s;
        }
        var dark = T.Render(Scene(), T.Small(24, 24, 4));
        Assert.True(Lamp.MaxRgb(dark) == 0, $"no lamps → black picture (max {Lamp.MaxRgb(dark)})");

        var lit = Scene();
        lit.Lights.Add(Lamp.Point(-30, -40, 90, 2e4));
        var img = T.Render(lit, T.Small(24, 24, 16));
        Assert.True(img.Pixels.All(float.IsFinite), "finite");
        double ball = T.MeanLumCentre(img, 0.2), corner = T.MeanLum(img, 0, 20, 4, 24);
        Assert.True(ball > 0.05, $"lamp lights the model: {ball:F4}");
        Assert.True(corner < 0.2 * ball, $"dark floor: {corner:F4} vs ball {ball:F4}");
    }
}
