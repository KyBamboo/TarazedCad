using System.Numerics;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Rendering.Tests;

/// <summary>A 20 × 20 quad in z = 0 facing +Z (corners (−10,−10), (10,−10), (10,10), (−10,10)), seen straight down.</summary>
internal static class Quad
{
    /// <summary>u along +X, image-up along +Y.</summary>
    public static readonly Vec2d[] StandardUv = { new(0, 1), new(1, 1), new(1, 0), new(0, 0) };

    public static Vec2d[] Constant(double u, double v) => Enumerable.Repeat(new Vec2d(u, v), 4).ToArray();

    public static ShapeMesh Mesh(Vec2d[]? uv0, Vec2d[]? uv1 = null)
    {
        var mesh = new ShapeMesh();
        mesh.Faces.Add(new MeshFace { Kind = SurfaceKind.Plane, Name = "Quad" });
        var corners = new[] { new Vec3d(-10, -10, 0), new Vec3d(10, -10, 0), new Vec3d(10, 10, 0), new Vec3d(-10, 10, 0) };
        for (int i = 0; i < 4; i++)
        {
            mesh.AddVertex(corners[i], Vec3d.UnitZ);
            if (uv0 != null) mesh.UVs.Add(uv0[i]);
            if (uv1 != null) mesh.UVs2.Add(uv1[i]);
        }
        mesh.AddTriangle(0, 1, 2, 0); mesh.AddTriangle(0, 2, 3, 0);
        return mesh;
    }

    public static Image Render(ShapeMesh mesh, PbrMaterial mat, PhotoBoxEnvironment env, PunctualLight[]? lights = null, int spp = 16,
        int bounces = 2, Action<RenderScene>? extra = null, double cameraHeight = 100)
    {
        var scene = new RenderScene { Environment = env };
        scene.Instances.Add(new RenderInstance(mesh, mat, null, "quad"));
        if (lights != null) scene.Lights.AddRange(lights);
        extra?.Invoke(scene);
        scene.Camera = new RenderCamera { Position = new Vec3d(0, 0, cameraHeight), Target = Vec3d.Zero, Up = Vec3d.UnitY, Orthographic = true, OrthoHeight = 20 };
        var st = T.Small(16, 16, spp);
        st.MaxBounces = bounces;
        st.ClampIndirect = 0;   // exact ratios: no firefly clamping
        return T.Render(scene, st);
    }

    /// <summary>Mean linear RGB of the inner 10 × 10 pixels (well inside the quad).</summary>
    public static Vector3 Mean(Image img)
    {
        var s = Vector3.Zero; int n = 0;
        for (int y = 3; y < 13; y++)
            for (int x = 3; x < 13; x++) { var c = img[x, y]; s += new Vector3(c.R, c.G, c.B); n++; }
        return s / n;
    }

    public static ImageTexture Ao(byte r, bool srgb = false) => new(new byte[] { r, r, r, 255 }, 1, 1, srgb);
}

public static class OcclusionMapTests
{
    private static PbrMaterial White(ImageTexture? ao = null, float strength = 1) =>
        new() { Name = "white", BaseColor = new ColorRgba(1, 1, 1), Roughness = 1, Metallic = 0, OcclusionTexture = ao, OcclusionStrength = strength };

    [Test]
    public static void AoScalesAmbientLightInTheFurnace()
    {
        var mesh = Quad.Mesh(Quad.StandardUv);
        float plain = Quad.Mean(Quad.Render(mesh, White(), T.Furnace())).Y;
        Assert.Near(1, plain, 0.03, $"white quad in a white furnace: {plain:F4}");
        float r = 128 / 255f;
        foreach (var (strength, expect) in new[] { (1f, r), (0.5f, 1 + 0.5f * (r - 1)), (0f, 1f) })
        {
            float got = Quad.Mean(Quad.Render(mesh, White(Quad.Ao(128), strength), T.Furnace())).Y;
            Assert.RelNear(expect, got / plain, 1e-3, $"strength {strength}: ratio {got / plain:F5}, expected {expect:F5}");
        }
        // The map is data: an sRGB-flagged texture is not linearised.
        float srgb = Quad.Mean(Quad.Render(mesh, White(Quad.Ao(128, srgb: true)), T.Furnace())).Y;
        Assert.RelNear(r, srgb / plain, 1e-3, "occlusion texture read as data");
        // White AO (no occlusion) changes nothing.
        var a = Quad.Render(mesh, White(), T.Furnace()); var b = Quad.Render(mesh, White(Quad.Ao(255)), T.Furnace());
        Assert.True(a.Pixels.SequenceEqual(b.Pixels), "ao = 1 is a no-op");
    }

    [Test]
    public static void AoLeavesLampsAndSoftBoxesAlone()
    {
        var mesh = Quad.Mesh(Quad.StandardUv);
        var lamp = new[] { Lamp.Point(5, 3, 60, 4e3, radius: 2) };
        var a = Quad.Render(mesh, White(), Lamp.BlackEnv(), lamp); var b = Quad.Render(mesh, White(Quad.Ao(64)), Lamp.BlackEnv(), lamp);
        Assert.True(Quad.Mean(a).Y > 0.1f, "lamp lights the quad");
        Assert.True(a.Pixels.SequenceEqual(b.Pixels), "lamp light (NEE) is direct light");

        // Soft box: both its light samples and BSDF-sampled hits on it are direct light.
        var box = Lamp.BlackEnv();
        box.Lights.Add(new AreaLight { Direction = new(0.2, -0.3, 1), DistanceFactor = 1.5, Width = 1.5, Height = 1.5, Intensity = 1 });
        var c = Quad.Render(mesh, White(), box); var d = Quad.Render(mesh, White(Quad.Ao(64)), box);
        Assert.True(Quad.Mean(c).Y > 0.1f, "soft box lights the quad");
        Assert.True(c.Pixels.SequenceEqual(d.Pixels), "soft-box light is direct light");

        // Sky + lamp: only the sky part is scaled.
        var sky = Quad.Mean(Quad.Render(mesh, White(), T.Furnace(), null, 64)).Y;
        var lampOnly = Quad.Mean(Quad.Render(mesh, White(), Lamp.BlackEnv(), lamp, 64)).Y;
        var both = Quad.Mean(Quad.Render(mesh, White(Quad.Ao(128)), T.Furnace(), lamp, 64)).Y;
        double expect = 128 / 255.0 * sky + lampOnly;
        Assert.RelNear(expect, both, 0.02, $"sky × ao + lamp: {both:F4} vs {expect:F4}");
    }

    [Test]
    public static void AoScalesIndirectBounceLight()
    {
        // A lamp just under a matte ceiling: the quad sees the lamp directly and the lit ceiling indirectly.
        var mesh = Quad.Mesh(Quad.StandardUv);
        var lamp = new[] { Lamp.Point(15, 0, 35, 4e3) };
        void Ceiling(RenderScene s) => s.Instances.Add(new RenderInstance(MeshBuilders.Plane(-300, -300, 300, 300, 50), Lamp.Matte, null, "ceiling"));
        Vector3 Get(PbrMaterial m, int bounces) => Quad.Mean(Quad.Render(mesh, m, Lamp.BlackEnv(), lamp, 64, bounces, Ceiling, cameraHeight: 25));
        var direct = Get(White(), 0).Y; var total = Get(White(), 2).Y;
        var directAo = Get(White(Quad.Ao(128)), 0).Y; var totalAo = Get(White(Quad.Ao(128)), 2).Y;
        Assert.True(total - direct > 0.1 * direct, $"the ceiling bounce matters: direct {direct:F4}, total {total:F4}");
        Assert.RelNear(direct, directAo, 1e-5, "direct lamp light unchanged");
        Assert.RelNear(128 / 255.0, (totalAo - directAo) / (total - direct), 1e-3, $"indirect ratio {(totalAo - directAo) / (total - direct):F5}");
    }
}

public static class SecondUvSetTests
{
    private static readonly ImageTexture RedGreen = new(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255 }, 2, 1) { WrapU = TextureWrap.Clamp, WrapV = TextureWrap.Clamp };
    // Per-triangle UVs pointing at the left (u = 0.25) or right (u = 0.75) texel.
    private static readonly float[] Left = { 0.25f, 0.5f, 0.25f, 0.5f, 0.25f, 0.5f };
    private static readonly float[] Right = { 0.75f, 0.5f, 0.75f, 0.5f, 0.75f, 0.5f };

    private static MaterialData Plain() => MaterialData.From(new PbrMaterial { BaseColor = new ColorRgba(1, 1, 1), Roughness = 0.5f });

    private static MaterialData Hit(SurfaceDetail detail, ref Vector3 ns)
    {
        var m = Plain();
        detail.Apply(0, 0, 1 / 3f, 1 / 3f, 1 / 3f, new Vector3(0.3f, 0.3f, 0), Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, ref m, ref ns);
        return m;
    }

    [Test]
    public static void EachMapSamplesItsOwnSet()
    {
        foreach (var set in new[] { 0, 1 })
        {
            var expectRed = set == 0;
            var ao = new ImageTexture(new byte[] { 255, 0, 0, 255, 0, 0, 0, 255 }, 2, 1, srgb: false) { WrapU = TextureWrap.Clamp, UvSet = set };
            var detail = new SurfaceDetail
            {
                Uv = Left, Uv2 = Right,
                Maps = new MaterialMaps?[] { new MaterialMaps { BaseColor = RedGreen.WithUvSet(set), Occlusion = ao, OcclusionStrength = 1, BaseFactor = Vector3.One } },
            };
            var ns = Vector3.UnitZ;
            var m = Hit(detail, ref ns);
            Assert.Near(expectRed ? 1 : 0, m.Base.X, 1e-3, $"set {set}: base red {m.Base}");
            Assert.Near(expectRed ? 0 : 1, m.Base.Y, 1e-3, $"set {set}: base green {m.Base}");
            Assert.Near(expectRed ? 1 : 0, m.Occlusion, 1e-3, $"set {set}: occlusion {m.Occlusion}");

            // Alpha coverage follows the base-colour texture's set: transparent on the left, opaque on the right.
            var cut = new ImageTexture(new byte[] { 255, 255, 255, 0, 255, 255, 255, 255 }, 2, 1) { WrapU = TextureWrap.Clamp, UvSet = set };
            var alpha = new SurfaceDetail
            {
                Uv = Left, Uv2 = Right, TriMaterial = new[] { 0 },
                Alpha = new SurfaceDetail.AlphaInfo?[] { new(AlphaMode.Mask, 0.5f, 1f, cut) },
            };
            Assert.Near(expectRed ? 0 : 1, alpha.Coverage(0, 1 / 3f, 1 / 3f), 1e-6, $"set {set}: coverage");
        }
        // Without a second set in the scene, set 1 falls back to set 0.
        var fallback = new SurfaceDetail { Uv = Left, Maps = new MaterialMaps?[] { new MaterialMaps { BaseColor = RedGreen.WithUvSet(1), BaseFactor = Vector3.One } } };
        var n0 = Vector3.UnitZ;
        Assert.Near(1, Hit(fallback, ref n0).Base.X, 1e-3, "fallback to set 0");
    }

    [Test]
    public static void NormalMapUsesTheTangentFrameOfItsSet()
    {
        // Triangle (0,0,0), (1,0,0), (0,1,0). Set A: u along +X, image-up +Y. Set B: u along +Y, image-up −X.
        var setA = new float[] { 0, 1, 1, 1, 0, 0 };
        var setB = new float[] { 0, 0, 0, 1, 1, 0 };
        var bump = new ImageTexture(new byte[] { 204, 128, 230, 255 }, 1, 1, srgb: false);   // tilts toward +tangent
        foreach (var (set, expect) in new[] { (1, new Vector3(0.6f, 0, 0.8f)), (0, new Vector3(0, 0.6f, 0.8f)) })
        {
            var detail = new SurfaceDetail
            {
                Uv = setB, Uv2 = setA,
                Maps = new MaterialMaps?[] { new MaterialMaps { Normal = bump.WithUvSet(set), NormalScale = 1, BaseFactor = Vector3.One, RoughnessFactor = 0.5f } },
            };
            var ns = Vector3.UnitZ;
            Hit(detail, ref ns);
            Assert.True(Vector3.Distance(ns, Vector3.Normalize(expect)) < 0.02f, $"set {set}: normal {ns}, expected {expect}");
        }
    }

    [Test]
    public static void RenderedTextureFollowsUvSetAndFallsBack()
    {
        Vector3 Colour(ShapeMesh mesh, int set)
        {
            var mat = new PbrMaterial { Name = "tex", BaseColor = new ColorRgba(1, 1, 1), Roughness = 1, BaseColorTexture = RedGreen.WithUvSet(set) };
            return Quad.Mean(Quad.Render(mesh, mat, T.Furnace(), spp: 8));
        }
        static bool Red(Vector3 c) => c.X > 0.8f && c.Y < 0.1f;
        static bool Green(Vector3 c) => c.Y > 0.8f && c.X < 0.1f;
        var both = Quad.Mesh(Quad.Constant(0.25, 0.5), Quad.Constant(0.75, 0.5));
        Assert.True(Red(Colour(both, 0)), $"set 0 → red: {Colour(both, 0)}");
        Assert.True(Green(Colour(both, 1)), $"set 1 → green: {Colour(both, 1)}");
        var only0 = Quad.Mesh(Quad.Constant(0.25, 0.5));
        Assert.True(Red(Colour(only0, 1)), $"no UVs2 → set 0: {Colour(only0, 1)}");
        var only1 = Quad.Mesh(null, Quad.Constant(0.75, 0.5));
        Assert.True(Green(Colour(only1, 1)), $"only UVs2 → set 1: {Colour(only1, 1)}");

        // Two instances sharing the material, one with a second set and one without.
        var mat = new PbrMaterial { Name = "shared", BaseColor = new ColorRgba(1, 1, 1), Roughness = 1, BaseColorTexture = RedGreen.WithUvSet(1) };
        var img = Quad.Render(both, mat, T.Furnace(), spp: 8, extra: s => s.Instances.Add(new RenderInstance(only0, mat, Mat4d.Translate(100, 0, 0), "other")));
        Assert.True(Green(Quad.Mean(img)), $"instance with UVs2 still green: {Quad.Mean(img)}");
    }
}
