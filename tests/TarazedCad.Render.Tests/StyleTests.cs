using System.Numerics;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Rendering.Tests;

/// <summary>Clay and the illustrated styles (outlines, creases, bands, backgrounds).</summary>
public static class StyleTests
{
    /// <summary>A 40 mm cube on the floor with one B-rep face id per side.</summary>
    private static ShapeMesh Cube()
    {
        var m = new ShapeMesh();
        void Quad(int face, Vec3d n, Vec3d a, Vec3d b, Vec3d c, Vec3d d)
        {
            int i = m.AddVertex(a, n); m.AddVertex(b, n); m.AddVertex(c, n); m.AddVertex(d, n);
            m.AddTriangle(i, i + 1, i + 2, face); m.AddTriangle(i, i + 2, i + 3, face);
        }
        double s = 20, h = 40;
        Quad(0, new Vec3d(0, 0, 1), new(-s, -s, h), new(s, -s, h), new(s, s, h), new(-s, s, h));
        Quad(1, new Vec3d(0, 0, -1), new(-s, -s, 0), new(-s, s, 0), new(s, s, 0), new(s, -s, 0));
        Quad(2, new Vec3d(1, 0, 0), new(s, -s, 0), new(s, s, 0), new(s, s, h), new(s, -s, h));
        Quad(3, new Vec3d(-1, 0, 0), new(-s, -s, 0), new(-s, -s, h), new(-s, s, h), new(-s, s, 0));
        Quad(4, new Vec3d(0, 1, 0), new(-s, s, 0), new(-s, s, h), new(s, s, h), new(s, s, 0));
        Quad(5, new Vec3d(0, -1, 0), new(-s, -s, 0), new(s, -s, 0), new(s, -s, h), new(-s, -s, h));
        return m;
    }

    private const int W = 200, H = 125;

    /// <summary>
    /// The cube seen along its diagonal: the near vertical edge (a crease between two side faces) runs down the image's
    /// centre column, and the centre pixel's ray hits it.
    /// </summary>
    private static RenderScene Scene(PbrMaterial? mat = null)
    {
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create("Photo Booth") };
        scene.Instances.Add(new RenderInstance(Cube(), mat ?? new PbrMaterial { BaseColor = new ColorRgba(0.5f, 0.5f, 0.5f), Roughness = 0.8f }, Mat4d.Identity, "cube"));
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(-1, -1, -0.6), 0.5, W / (double)H, 1.8);
        return scene;
    }

    private static RenderSettings Settings(RenderStyle style, Action<StyleOptions>? edit = null)
    {
        var st = new RenderSettings { Width = W, Height = H, SamplesPerPixel = 9, Style = style, Threads = 2, Seed = 3, ToneMapping = ToneMapping.None, Device = T.Device };
        st.StyleOptions.LineWidth = 3f * 800f / H; // 3 px lines in this small image
        edit?.Invoke(st.StyleOptions);
        return st;
    }

    private static Image Render(RenderStyle style, Action<StyleOptions>? edit = null, PbrMaterial? mat = null, Action<RenderSettings>? settings = null)
    {
        var st = Settings(style, edit);
        settings?.Invoke(st);
        using var t = new PathTracer(Scene(mat), st);
        return t.Render(default);
    }

    private static (float R, float G, float B, float A) Px(Image img, int x, int y)
    {
        int i = (y * img.Width + x) * 4;
        var p = img.Pixels;
        return (p[i], p[i + 1], p[i + 2], p[i + 3]);
    }

    private static bool Dark((float R, float G, float B, float A) c) => c.R < 0.05f && c.G < 0.05f && c.B < 0.05f;

    /// <summary>Walks left from the centre: (first non-line pixel x, first background-coloured pixel x).</summary>
    private static (int Face, int Background) WalkLeft(Image img, Func<(float, float, float, float), bool> isBackground)
    {
        int y = H / 2, face = -1;
        for (int x = W / 2; x >= 0; x--)
        {
            var c = Px(img, x, y);
            if (face < 0 && !Dark(c)) face = x;
            if (face >= 0 && isBackground(c)) return (face, x);
        }
        return (face, -1);
    }

    [Test]
    public static void CartoonDrawsCreasesOutlinesAndHardBands()
    {
        var img = Render(RenderStyle.Cartoon);
        var bg = StyleIntegrator.DefaultBackground(RenderStyle.Cartoon);
        bool IsBg((float R, float G, float B, float A) c) => Math.Abs(c.R - bg.R) < 0.02f && Math.Abs(c.G - bg.G) < 0.02f && Math.Abs(c.B - bg.B) < 0.02f;
        Assert.True(IsBg(Px(img, 2, 2)), $"corner is the background: {Px(img, 2, 2)}");
        Assert.True(Dark(Px(img, W / 2, H / 2)), $"the near vertical edge is inked: {Px(img, W / 2, H / 2)}");

        var (face, background) = WalkLeft(img, IsBg);
        Assert.True(face > 0 && background > 0 && face - background > 10, $"a face between the crease and the background ({face}, {background})");
        bool outline = false;
        for (int x = background; x < face; x++) outline |= Dark(Px(img, x, H / 2));
        Assert.True(outline, "an outline between the face and the background");

        // Faces are flat light bands of the 0.5 grey: 0.5 × (0.42 + 0.58 q) for q ∈ {0, ½, 1}.
        var left = Px(img, face - 6, H / 2);
        var right = Px(img, W - face + 6, H / 2);
        float[] bands = { 0.5f * 0.42f, 0.5f * 0.71f, 0.5f };
        Assert.True(bands.Any(b => Math.Abs(left.R - b) < 0.01f), $"left face on a band: {left}");
        Assert.True(bands.Any(b => Math.Abs(right.R - b) < 0.01f), $"right face on a band: {right}");
        Assert.True(Math.Abs(left.R - right.R) > 0.05f, "the key light from the left makes the two faces different bands");
    }

    [Test]
    public static void CreaseAngleAndLineWidthControlTheLines()
    {
        // 90° faces are not creases above a 120° crease angle: the centre edge disappears, the outline stays.
        var noCrease = Render(RenderStyle.Cartoon, o => o.CreaseAngle = 120);
        Assert.False(Dark(Px(noCrease, W / 2, H / 2)), $"no crease line: {Px(noCrease, W / 2, H / 2)}");
        bool anyDark = false;
        for (int x = 0; x < W; x++) anyDark |= Dark(Px(noCrease, x, H / 2));
        Assert.True(anyDark, "outline still drawn");

        var none = Render(RenderStyle.Cartoon, o => o.LineWidth = 0);
        int dark = 0;
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) if (Dark(Px(none, x, y))) dark++;
        Assert.Equal(0, dark, "line width 0 draws no lines");
    }

    [Test]
    public static void EachStyleHasItsPageAndInk()
    {
        foreach (var style in new[] { RenderStyle.Technical, RenderStyle.Blueprint, RenderStyle.Sketch })
        {
            var img = Render(style);
            var bg = StyleIntegrator.DefaultBackground(style);
            var line = StyleIntegrator.DefaultLine(style);
            var corner = Px(img, 3, 3);
            // Blueprint corners may sit on a grid line and paper has grain: compare loosely.
            float tol = style == RenderStyle.Technical ? 0.01f : 0.12f;
            Assert.True(Math.Abs(corner.R - bg.R) < tol + 0.25f * bg.R && Math.Abs(corner.B - bg.B) < tol + 0.25f * bg.B, $"{style}: page colour {corner} vs {bg}");
            var edge = Px(img, W / 2, H / 2);
            float dLine = Math.Abs(edge.R - line.R) + Math.Abs(edge.G - line.G) + Math.Abs(edge.B - line.B);
            float dPage = Math.Abs(edge.R - bg.R) + Math.Abs(edge.G - bg.G) + Math.Abs(edge.B - bg.B);
            Assert.True(dLine < dPage, $"{style}: the crease is drawn in the line colour ({edge}, line {line}, page {bg})");
        }
    }

    [Test]
    public static void IllustratedRendersAreDeterministicAndCanBeTransparent()
    {
        var a = Render(RenderStyle.Technical);
        var b = Render(RenderStyle.Technical);
        Assert.True(a.Pixels.AsSpan().SequenceEqual(b.Pixels), "same seed, same image");

        var t = Render(RenderStyle.Technical, settings: st => st.TransparentBackground = true);
        Assert.True(Px(t, 2, 2).A < 0.01f, "background is transparent");
        Assert.True(Px(t, W / 2 - 15, H / 2).A > 0.99f, "the part is opaque");
    }

    [Test]
    public static void ClayReplacesMaterialsButKeepsGlass()
    {
        var red = new PbrMaterial { BaseColor = new ColorRgba(0.8f, 0.05f, 0.05f), Roughness = 0.6f };
        RenderSettings S(RenderStyle style) => new() { Width = 60, Height = 40, SamplesPerPixel = 16, Style = style, Threads = 2, Denoise = false, MaxBounces = 3, Device = T.Device };
        (float R, float G, float B, float A) Centre(RenderStyle style, PbrMaterial mat)
        {
            var scene = Scene(mat);
            scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(-1, -1, -0.6), 0.5, 1.5, 1.2);
            using var tr = new PathTracer(scene, S(style));
            var img = tr.Render(default);
            float r = 0, g = 0, b = 0;
            for (int y = 16; y < 24; y++) for (int x = 22; x < 28; x++) { var p = Px(img, x, y); r += p.R; g += p.G; b += p.B; }
            return (r, g, b, 1);
        }
        var real = Centre(RenderStyle.Realistic, red);
        var clay = Centre(RenderStyle.Clay, red);
        Assert.True(real.R > 4 * real.G, $"realistic is red: {real}");
        Assert.True(clay.R < 1.3f * clay.G && clay.G > 0.5f * clay.R, $"clay is clay-coloured: {clay}");

        var glass = new PbrMaterial { BaseColor = new ColorRgba(0.9f, 0.95f, 1f), Roughness = 0.02f, Transmission = 1 };
        var scene2 = StyleScene.Apply(Scene(glass), new RenderSettings { Style = RenderStyle.Clay });
        Assert.True(ReferenceEquals(scene2.Instances[0].Material, glass), "glass stays glass");
        var scene3 = StyleScene.Apply(Scene(glass), new RenderSettings { Style = RenderStyle.Clay, StyleOptions = new StyleOptions { KeepGlass = false } });
        Assert.Equal("Clay", scene3.Instances[0].Material.Name);
    }

    [Test]
    public static void KeyDirectionIsMeasuredFromTheCamera()
    {
        static void Near(Vector3 want, Vector3 got, string what) =>
            Assert.True(Vector3.Distance(want, got) < 1e-4f, $"{what}: {got} (want {want})");
        var fwd = new Vector3(0, 1, -0.4f); // looking along +Y, slightly down
        Near(new(0, -1, 0), StyleIntegrator.KeyDirection(fwd, Vector3.UnitZ, 0, 0, true), "0° = from the camera's side");
        Near(new(-1, 0, 0), StyleIntegrator.KeyDirection(fwd, Vector3.UnitZ, -90, 0, true), "−90° = from the left");
        Near(new(1, 0, 0), StyleIntegrator.KeyDirection(fwd, Vector3.UnitZ, 90, 0, true), "+90° = from the right");
        Near(new(0, 1, 0), StyleIntegrator.KeyDirection(fwd, Vector3.UnitZ, 180, 0, true), "180° = from behind");
        Assert.True(StyleIntegrator.KeyDirection(fwd, Vector3.UnitZ, 30, 90, true).Z > 0.9999f, "90° up = overhead");
        var e = StyleIntegrator.KeyDirection(fwd, Vector3.UnitZ, -45, 45, true);
        Assert.Near(Math.Sin(Math.PI / 4), e.Z, 1e-5, "45° up");
        Assert.True(e.X < 0 && e.Y < 0, $"front-left: {e}");
        // Turning the camera turns the light with it; a fixed light stays put in the world.
        Near(new(1, 0, 0), StyleIntegrator.KeyDirection(new Vector3(-1, 0, 0), Vector3.UnitZ, 0, 0, true), "follows a camera looking along −X");
        Near(new(0, -1, 0), StyleIntegrator.KeyDirection(new Vector3(-1, 0, 0), Vector3.UnitZ, 0, 0, false), "fixed light ignores the camera");
        // Looking straight down: the camera's up picks "forward".
        Near(new(0, -1, 0), StyleIntegrator.KeyDirection(new Vector3(0, 0, -1), new Vector3(0, 1, 0), 0, 0, true), "top view");
    }

    [Test]
    public static void MovingTheLightSwapsTheLitFace()
    {
        (float Left, float Right) Faces(float azimuth)
        {
            var img = Render(RenderStyle.Cartoon, o => { o.LightAzimuth = azimuth; o.LightElevation = 30; });
            var bg = StyleIntegrator.DefaultBackground(RenderStyle.Cartoon);
            bool IsBg((float R, float G, float B, float A) c) => Math.Abs(c.R - bg.R) < 0.02f && Math.Abs(c.G - bg.G) < 0.02f && Math.Abs(c.B - bg.B) < 0.02f;
            var (face, _) = WalkLeft(img, IsBg);
            return (Px(img, face - 6, H / 2).R, Px(img, W - face + 6, H / 2).R);
        }
        var fromLeft = Faces(-60);
        var fromRight = Faces(60);
        Assert.True(fromLeft.Left > fromLeft.Right + 0.05f, $"light from the left lights the left face: {fromLeft}");
        Assert.True(fromRight.Right > fromRight.Left + 0.05f, $"light from the right lights the right face: {fromRight}");

        // Shadow brightness is the unlit band.
        var dark = Render(RenderStyle.Cartoon, o => { o.LightAzimuth = -170; o.LightElevation = 0; o.ShadowBrightness = 0.2f; });
        var bg2 = StyleIntegrator.DefaultBackground(RenderStyle.Cartoon);
        var (f2, _) = WalkLeft(dark, c => Math.Abs(c.Item1 - bg2.R) < 0.02f && Math.Abs(c.Item2 - bg2.G) < 0.02f && Math.Abs(c.Item3 - bg2.B) < 0.02f);
        Assert.Near(0.5 * 0.2, Px(dark, f2 - 6, H / 2).R, 0.01, "lit from behind: the front faces are in shadow");
    }

    [Test]
    public static void StudioKeyLightGoesWhereItIsAimed()
    {
        var bounds = new Box3d(new Vec3d(-20, -20, 0), new Vec3d(20, 20, 40));
        var view = new Vec3d(0, 1, -0.3); // studio frame = world axes
        foreach (var preset in new[] { "Photo Booth", "Soft Box Studio" })
        {
            var env = PhotoBoxEnvironment.Create(preset);
            var key = env.Lights.OrderByDescending(l => l.Intensity).First();
            var (az0, el0) = PhotoBoxEnvironment.Angles(key.Direction.Normalized());
            var design = env.KeyAngles()!.Value;
            Assert.Near(az0, design.Azimuth, 1e-9, $"{preset}: the preset's own key azimuth");
            Assert.Near(el0, design.Elevation, 1e-9, $"{preset}: the preset's own key elevation");
            Assert.True(az0 < 0, $"{preset}: key light from the left by default ({az0 * 180 / Math.PI:F0}°)");

            env.KeyAzimuth = 60 * Math.PI / 180; env.KeyElevation = 30 * Math.PI / 180;
            var got = env.KeyAngles()!.Value;
            Assert.Near(60, got.Azimuth * 180 / Math.PI, 1e-6, $"{preset}: azimuth");
            Assert.Near(30, got.Elevation * 180 / Math.PI, 1e-6, $"{preset}: elevation");

            var rect = env.BuildLightRects(bounds, view).First(r => r.Name == key.Name);
            var (az, el) = PhotoBoxEnvironment.Angles((rect.Center - bounds.Center).Normalized());
            Assert.Near(60, az * 180 / Math.PI, 0.5, $"{preset}: soft box placed at the azimuth");
            Assert.Near(30, el * 180 / Math.PI, 0.5, $"{preset}: soft box placed at the height");
            Assert.True(Vec3d.Dot(rect.Normal, (bounds.Center - rect.Center).Normalized()) > 0.99, $"{preset}: soft box faces the model");

            // The rest of the rig turns and tilts with it, staying above the floor.
            env.KeyElevation = 89 * Math.PI / 180;
            foreach (var r in env.BuildLightRects(bounds, view))
                Assert.True(r.Center.Z > bounds.Min.Z, $"{preset}: {r.Name} above the floor");
        }
    }
}
