using System.Diagnostics;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Rendering.Tests;

/// <summary>
/// The GPU (OpenGL 4.3 compute) path tracer against the CPU one. Both trace the same Owen-Sobol/PCG sample sequence,
/// so with one seed they follow the same paths up to floating-point rounding (GPU transcendental functions and fused
/// multiply-adds differ in the last bits; a path whose Russian roulette or lobe choice sits on that edge then goes
/// elsewhere). Agreement is therefore judged on means: over the image per channel and over a grid of regions, with
/// the tolerances in <see cref="Compare"/>. Every test skips, saying why, where no 4.3 compute context can be created.
/// </summary>
public static class GpuTests
{
    /// <summary>Skips the test when this machine has no GPU compute device.</summary>
    internal static void RequireGpu()
    {
        if (GpuDevice.Acquire(out var why) == null) Assert.Skip(why ?? "no GPU");
    }

    internal static RenderSettings Settings(int w, int h, int spp, bool denoise = false) => new()
    {
        Width = w, Height = h, SamplesPerPixel = spp, Denoise = denoise, MaxBounces = 8, MaxSamplesPerPass = 32,
    };

    internal static (Image Img, string Device, double Seconds) RenderOn(RenderScene scene, RenderSettings st, RenderDevice device)
    {
        var s = st.Clone();
        s.Device = device;
        var sw = Stopwatch.StartNew();
        using var tr = new PathTracer(scene, s);
        var img = tr.Render(default);
        return (img, tr.Device, sw.Elapsed.TotalSeconds);
    }

    private static double Mean(Image img, int c, int x0, int y0, int x1, int y1)
    {
        double s = 0; int n = 0;
        for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) { s += img.Pixels[(y * img.Width + x) * 4 + c]; n++; }
        return s / n;
    }

    /// <summary>
    /// Renders on both devices and checks: the GPU was used; whole-image mean of R, G, B (and A when transparent) within
    /// <paramref name="imageTol"/> (relative, with an absolute floor of 0.002); and the mean luminance of each of
    /// <paramref name="grid"/>×<paramref name="grid"/> regions within <paramref name="regionTol"/> relative to the
    /// brighter of the two, or 0.01 absolute for dark regions. Prints the numbers.
    /// </summary>
    internal static (Image Cpu, Image Gpu) Compare(string what, RenderScene scene, RenderSettings st, double imageTol = 0.01, double regionTol = 0.03, int grid = 4)
    {
        var cpu = RenderOn(scene, st, RenderDevice.Cpu);
        var gpu = RenderOn(scene, st, RenderDevice.Gpu);
        Assert.True(gpu.Device.StartsWith("GPU", StringComparison.Ordinal), $"{what}: expected the GPU, got {gpu.Device}");
        Assert.Equal("CPU", cpu.Device);
        int w = st.Width, h = st.Height;
        var line = new System.Text.StringBuilder($"    {what}: {w}×{h} {st.SamplesPerPixel} spp, CPU {cpu.Seconds:F2}s GPU {gpu.Seconds:F2}s; mean");
        double worstImage = 0;
        for (int c = 0; c < (st.TransparentBackground ? 4 : 3); c++)
        {
            double mc = Mean(cpu.Img, c, 0, 0, w, h), mg = Mean(gpu.Img, c, 0, 0, w, h);
            double d = Math.Abs(mc - mg) / Math.Max(Math.Max(mc, mg), 0.2);
            worstImage = Math.Max(worstImage, d);
            line.Append($" {"RGBA"[c]} {mc:F4}/{mg:F4}");
            Assert.True(Math.Abs(mc - mg) <= Math.Max(imageTol * Math.Max(mc, mg), 0.002), $"{what}: channel {"RGBA"[c]} mean CPU {mc:F5} GPU {mg:F5}");
        }
        double worst = 0; string where = "";
        for (int gy = 0; gy < grid; gy++)
            for (int gx = 0; gx < grid; gx++)
            {
                int x0 = gx * w / grid, x1 = (gx + 1) * w / grid, y0 = gy * h / grid, y1 = (gy + 1) * h / grid;
                double ma = T.MeanLum(cpu.Img, x0, y0, x1, y1), mb = T.MeanLum(gpu.Img, x0, y0, x1, y1);
                double d = Math.Abs(ma - mb), rel = d / Math.Max(Math.Max(ma, mb), 1e-9);
                double score = Math.Min(rel / regionTol, d / 0.01);    // ≤ 1 passes
                if (score > worst) { worst = score; where = $"region ({gx},{gy}) CPU {ma:F4} GPU {mb:F4} ({rel:P2})"; }
            }
        line.Append($"; worst region {where}");
        Console.WriteLine(line);
        Assert.True(worst <= 1, $"{what}: {where} exceeds {regionTol:P0}");
        return (cpu.Img, gpu.Img);
    }

    // ------------------------------------------------------------------------------------------------ scenes

    /// <summary>The studio cube scene: a rounded box, a glossy sphere and a glass sphere in the Photo Booth (backdrop, soft boxes, sky).</summary>
    internal static RenderScene StudioCube(string environment = "Photo Booth")
    {
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create(environment) };
        scene.Instances.Add(new RenderInstance(MeshBuilders.RoundedBox(new Vec3d(-12, -12, 0), new Vec3d(12, 12, 24), 2.5), MaterialLibrary.Get("Aluminum - Anodized Black"), Mat4d.Translate(-6, 8, 0), "cube"));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(8, 48, 24), MaterialLibrary.Get("Paint - Gloss White"), Mat4d.Translate(18, -6, 8), "gloss"));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(7, 48, 24), MaterialLibrary.Get("Glass - Clear"), Mat4d.Translate(-20, -14, 7), "glass"));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Cylinder(5, 10, 1), MaterialLibrary.Get("Brass"), Mat4d.Translate(10, 18, 0), "brass"));
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0.3, 1, -0.55), 0.6, 1.6, 1.3);
        return scene;
    }

    private static ImageTexture Checker(int n, byte[] a, byte[] b, bool srgb = true, TextureWrap wrap = TextureWrap.Repeat, int uvSet = 0)
    {
        var px = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                var c = ((x * 4 / n) + (y * 4 / n)) % 2 == 0 ? a : b;
                // a gradient on top so bilinear filtering and wrap modes matter
                int i = (y * n + x) * 4;
                px[i] = (byte)Math.Clamp(c[0] + x, 0, 255); px[i + 1] = (byte)Math.Clamp(c[1] + y, 0, 255); px[i + 2] = c[2]; px[i + 3] = c[3];
            }
        return new ImageTexture(px, n, n, srgb) { WrapU = wrap, WrapV = wrap, UvSet = uvSet };
    }

    // ------------------------------------------------------------------------------------------------ agreement

    [Test]
    public static void FurnaceMatchesCpu()
    {
        RequireGpu();
        // White furnace: a diffuse sphere is the classic check; rough and smooth glass, metal and a clear coat exercise every BSDF lobe.
        var scene = new RenderScene { Environment = T.Furnace() };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(10, 48, 24), new PbrMaterial { BaseColor = new ColorRgba(0.8f, 0.8f, 0.8f), Roughness = 1 }, Mat4d.Translate(-33, 0, 10)));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(10, 48, 24), MaterialLibrary.Get("Glass - Clear"), Mat4d.Translate(-11, 0, 10)));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(10, 48, 24), MaterialLibrary.Get("Glass - Frosted"), Mat4d.Translate(11, 0, 10)));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(10, 48, 24), new PbrMaterial { BaseColor = new ColorRgba(0.9f, 0.6f, 0.3f), Metallic = 1, Roughness = 0.3f, ClearCoat = 1, ClearCoatRoughness = 0.05f }, Mat4d.Translate(33, 0, 10)));
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0, 1, -0.1), 0.5, 3.0, 1.2);
        var (cpu, gpu) = Compare("furnace", scene, Settings(120, 40, 64), 0.005, 0.02);
        // An ideal diffuse white sphere in a white furnace is as bright as the sky; the 0.8 one close to it.
        Assert.True(T.MeanLum(gpu, 10, 10, 20, 30) > 0.7, "diffuse sphere in the furnace");
    }

    [Test]
    public static void StudioCubeMatchesCpu()
    {
        RequireGpu();
        Compare("studio cube", StudioCube(), Settings(128, 80, 128), 0.01, 0.03);
    }

    [Test]
    public static void TexturedMaterialsMatchCpu()
    {
        RequireGpu();
        // Base colour (sRGB, repeat, UV transform), metal/roughness, normal map, emission and occlusion on the second UV set
        // (clamped), mirror wrap, on two quads in the studio.
        var baseTex = Checker(16, new byte[] { 200, 40, 30, 255 }, new byte[] { 30, 160, 220, 255 }).WithUvTransform(ImageTexture.UvTransformFrom(0.1f, 0.2f, 0.3f, 2f, 1.5f));
        var mr = Checker(8, new byte[] { 0, 30, 255, 255 }, new byte[] { 0, 220, 0, 255 }, srgb: false, wrap: TextureWrap.Mirror);
        var nrm = Checker(8, new byte[] { 200, 128, 220, 255 }, new byte[] { 90, 170, 220, 255 }, srgb: false);
        var emit = Checker(4, new byte[] { 255, 220, 120, 255 }, new byte[] { 0, 0, 0, 255 });
        var ao = Checker(8, new byte[] { 60, 60, 60, 255 }, new byte[] { 255, 255, 255, 255 }, srgb: false, wrap: TextureWrap.Clamp, uvSet: 1);
        var textured = new PbrMaterial
        {
            Name = "textured", BaseColor = new ColorRgba(1, 1, 1), Metallic = 1, Roughness = 1, BaseColorTexture = baseTex, MetallicRoughnessTexture = mr,
            NormalTexture = nrm, NormalScale = 0.8f, OcclusionTexture = ao, OcclusionStrength = 0.9f,
        };
        var glowing = new PbrMaterial { Name = "glow", BaseColor = new ColorRgba(0.3f, 0.3f, 0.3f), Roughness = 0.6f, Emission = new ColorRgba(1, 1, 1), EmissionStrength = 2, EmissiveTexture = emit };
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create("Photo Booth") };
        var uv2 = new[] { new Vec2d(-0.2, 1.2), new Vec2d(1.2, 1.2), new Vec2d(1.2, -0.2), new Vec2d(-0.2, -0.2) };
        scene.Instances.Add(new RenderInstance(Quad.Mesh(Quad.StandardUv, uv2), textured, Mat4d.Translate(-11, 0, 0.5), "textured"));
        scene.Instances.Add(new RenderInstance(Quad.Mesh(Quad.StandardUv), glowing, Mat4d.Translate(11, 0, 0.5), "glow"));
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0, 0.6, -1), 0.6, 1.6, 1.15);
        Compare("textures", scene, Settings(128, 80, 64), 0.01, 0.03);
    }

    [Test]
    public static void DecalsAlphaAndVertexColoursMatchCpu()
    {
        RequireGpu();
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create("Soft Box Studio") };
        // A box with a decal (artwork with alpha) on its top.
        var art = Checker(8, new byte[] { 250, 250, 250, 255 }, new byte[] { 20, 20, 20, 0 });
        var box = new RenderInstance(MeshBuilders.RoundedBox(new Vec3d(-10, -10, 0), new Vec3d(10, 10, 8), 1), MaterialLibrary.Get("ABS - Black Matte"), Mat4d.Translate(-14, 0, 0), "box");
        box.Decals.Add(new RenderDecal { Origin = new Vec3d(0, 0, 8), Normal = Vec3d.UnitZ, Up = Vec3d.UnitY, Width = 16, Height = 12, Depth = 1, Image = art, Color = new ColorRgba(1, 0.8f, 0.2f), Roughness = 0.3f, Metallic = 0.5f });
        scene.Instances.Add(box);
        // Alpha mask (cut-out) and blend quads standing up, vertex-coloured sphere.
        var mask = new PbrMaterial { Name = "mask", BaseColor = new ColorRgba(0.9f, 0.2f, 0.1f), Roughness = 0.5f, BaseColorTexture = art, AlphaMode = AlphaMode.Mask, AlphaCutoff = 0.5f };
        var blend = new PbrMaterial { Name = "blend", BaseColor = new ColorRgba(0.1f, 0.3f, 0.9f, 0.45f), Roughness = 0.4f, AlphaMode = AlphaMode.Blend };
        var up = Mat4d.Translate(10, 6, 10) * Mat4d.Rotate(Vec3d.UnitX, Math.PI / 2);
        scene.Instances.Add(new RenderInstance(Quad.Mesh(Quad.StandardUv), mask, up, "mask"));
        scene.Instances.Add(new RenderInstance(Quad.Mesh(Quad.StandardUv), blend, Mat4d.Translate(4, -8, 10) * Mat4d.Rotate(Vec3d.UnitX, Math.PI / 2), "blend"));
        var ball = MeshBuilders.Sphere(5, 32, 16);
        for (int i = 0; i < ball.Positions.Count; i++) { var p = ball.Positions[i]; ball.Colors.Add(new ColorRgba((float)(0.5 + p.X / 10), (float)(0.5 + p.Y / 10), (float)(0.5 + p.Z / 10))); }
        scene.Instances.Add(new RenderInstance(ball, new PbrMaterial { BaseColor = new ColorRgba(1, 1, 1), Roughness = 0.5f }, Mat4d.Translate(22, -10, 5), "colours"));
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0.1, 1, -0.6), 0.6, 1.6, 1.2);
        Compare("decals/alpha/colours", scene, Settings(128, 80, 64), 0.01, 0.03);
    }

    [Test]
    public static void LampsAndEmittersMatchCpu()
    {
        RequireGpu();
        // Black Stage: lit only by a soft point lamp, a spot, a directional light and an emissive bar.
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create("Black Stage") };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(8, 48, 24), MaterialLibrary.Get("Paint - Gloss White"), Mat4d.Translate(-10, 0, 8)));
        scene.Instances.Add(new RenderInstance(MeshBuilders.RoundedBox(new Vec3d(-6, -6, 0), new Vec3d(6, 6, 12), 1.5), MaterialLibrary.Get("Copper"), Mat4d.Translate(12, 4, 0)));
        var bar = MeshBuilders.RoundedBox(new Vec3d(-15, -1, 0), new Vec3d(15, 1, 2), 0.5);
        scene.Instances.Add(new RenderInstance(bar, new PbrMaterial { BaseColor = new ColorRgba(0, 0, 0), Emission = new ColorRgba(1, 0.6f, 0.3f), EmissionStrength = 4 }, Mat4d.Translate(0, 16, 0)));
        scene.Lights.Add(new PunctualLight { Type = PunctualLightType.Point, Position = new Vec3d(-30, -30, 40), Intensity = 4e3, Color = new ColorRgba(1, 0.9f, 0.8f), Radius = 4 });
        scene.Lights.Add(new PunctualLight { Type = PunctualLightType.Spot, Position = new Vec3d(20, -20, 50), Direction = new Vec3d(-0.3, 0.3, -1).Normalized(), Intensity = 8e3, InnerCone = 0.15, OuterCone = 0.35, Range = 400 });
        scene.Lights.Add(new PunctualLight { Type = PunctualLightType.Directional, Direction = new Vec3d(1, 0.5, -1).Normalized(), Intensity = 0.4, Color = new ColorRgba(0.6f, 0.7f, 1f) });
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0, 1, -0.6), 0.6, 1.6, 1.2);
        Compare("lamps/emitters", scene, Settings(128, 80, 64), 0.015, 0.04);
    }

    [Test]
    public static void TransparentBackgroundAndShadowCatcherMatchCpu()
    {
        RequireGpu();
        var scene = StudioCube();
        scene.Environment.GroundShadowsOnly = true;
        var st = Settings(96, 60, 64);
        st.TransparentBackground = true;
        var (cpu, gpu) = Compare("shadow catcher", scene, st, 0.01, 0.04);
        Assert.Near(0, gpu[0, 0].A, 0.05, "the floor far from the model is transparent");
    }

    [Test]
    public static void DepthOfFieldAndOrthographicMatchCpu()
    {
        RequireGpu();
        var scene = StudioCube();
        scene.Camera.ApertureRadius = 3;
        Compare("depth of field", scene, Settings(96, 60, 64), 0.01, 0.04);
        var ortho = StudioCube();
        ortho.Camera.Orthographic = true;
        Compare("orthographic", ortho, Settings(96, 60, 32), 0.01, 0.04);
    }

    [Test]
    public static void DenoisedRenderMatchesCpu()
    {
        RequireGpu();
        // The denoiser runs on the read-back film: its feature buffers (normal, albedo, position, variance) come from the GPU.
        Compare("denoised", StudioCube(), Settings(96, 60, 16, denoise: true), 0.01, 0.03);
    }

    [Test]
    public static void ClayStyleMatchesCpu()
    {
        RequireGpu();
        var st = Settings(96, 60, 64);
        st.Style = RenderStyle.Clay;
        Compare("clay", StudioCube(), st, 0.01, 0.03);
    }

    [Test]
    public static void AnimationFramesMatchCpu()
    {
        RequireGpu();
        // SequenceTracer prepares frames itself (merged model + studio BVH); the GPU renders what it prepared.
        var scene = StudioCube();
        var st = Settings(80, 50, 32);
        Image Frame(RenderDevice d, double angle)
        {
            var s = st.Clone(); s.Device = d;
            var seq = new SequenceTracer(s);
            var c = scene.Camera;
            var cam = new RenderCamera { Position = Mat4d.Rotate(Vec3d.UnitZ, angle).TransformPoint(c.Position - c.Target) + c.Target, Target = c.Target, FovY = c.FovY, Up = c.Up };
            var frame = new RenderScene { Instances = scene.Instances, Environment = scene.Environment, Camera = cam };
            return seq.Render(frame, default);
        }
        foreach (var angle in new[] { 0.0, 0.8 })
        {
            var a = Frame(RenderDevice.Cpu, angle); var b = Frame(RenderDevice.Gpu, angle);
            double ma = T.MeanLum(a, 0, 0, a.Width, a.Height), mb = T.MeanLum(b, 0, 0, b.Width, b.Height);
            Console.WriteLine($"    frame at {angle:F1} rad: mean CPU {ma:F4} GPU {mb:F4}");
            Assert.RelNear(ma, mb, 0.01);
        }
    }

    [Test]
    public static void BuffersBeyondTheReportedLimitAreAddressed()
    {
        RequireGpu();
        // A 5800×5800 texture is 134.6 MB of texels, above the 128 MB GL_MAX_SHADER_STORAGE_BLOCK_SIZE llvmpipe reports
        // (GpuDevice.VerifyAddressable probes any buffer beyond the device's figure). On a quad filling the frame, the
        // bottom rows of the image sample the last texture rows, past the 128 MB mark: every region must match the CPU.
        var dev = GpuDevice.Acquire(out _)!;
        const int n = 5800;
        var px = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int i = (y * n + x) * 4;
                bool check = ((x / 290) + (y / 290)) % 2 == 0;
                px[i] = (byte)(x * 255 / n); px[i + 1] = (byte)(y * 255 / n); px[i + 2] = (byte)(check ? 230 : 20); px[i + 3] = 255;
            }
        var tex = new ImageTexture(px, n, n);
        Console.WriteLine($"    texels {(long)n * n * 4 >> 20} MB, device reports {dev.Info.MaxStorageBlockSize >> 20} MB");
        var mat = new PbrMaterial { Name = "big texture", BaseColor = new ColorRgba(1, 1, 1), Roughness = 1, BaseColorTexture = tex };
        var scene = new RenderScene { Environment = T.Furnace() };
        scene.Instances.Add(new RenderInstance(Quad.Mesh(Quad.StandardUv), mat, null, "quad"));
        scene.Camera = new RenderCamera { Position = new Vec3d(0, 0, 100), Target = Vec3d.Zero, Up = Vec3d.UnitY, Orthographic = true, OrthoHeight = 20 };
        var st = Settings(96, 96, 16);
        st.MaxBounces = 1;
        var (cpu, gpu) = Compare("big texture", scene, st, 0.01, 0.02, grid: 6);
        // The last texture rows (bottom image rows) are blue-green: green ≈ 1 there, so the comparison is not of zeros.
        Assert.True(Mean(gpu, 1, 0, 88, 96, 96) > 0.5, "bottom rows sample the end of the texture");
        px = null!; GC.Collect();
    }

    // ------------------------------------------------------------------------------------------------ device choice, progress, cancel

    [Test]
    public static void ProgressiveGpuRenderReportsTheDeviceAndCancels()
    {
        RequireGpu();
        var st = Settings(96, 60, 8);
        st.Device = RenderDevice.Gpu;
        using (var tr = new PathTracer(StudioCube(), st))
        {
            Assert.True(tr.UsesGpu, tr.Device);
            var passes = new List<RenderProgress>();
            Image? last = null;
            tr.RenderProgressive((img, p) => { passes.Add(p); last = img; }, default);
            Assert.Equal(PathTracer.Schedule(8, 32).Count, passes.Count);
            Assert.True(passes.All(p => p.Device.StartsWith("GPU", StringComparison.Ordinal)), passes[0].Device);
            Assert.Equal(8, passes[^1].SamplesPerPixel);
            Assert.True(passes[^1].Rays > 96 * 60 * 8, $"rays {passes[^1].Rays}");
            Assert.True(last!.Pixels.All(float.IsFinite));
            // Passes are split into short dispatches (far below the 2 s Windows watchdog).
            var gpu = tr.Gpu!;
            Console.WriteLine($"    {gpu.Dispatches} dispatches, longest {gpu.LongestDispatchSeconds * 1000:F0} ms");
            Assert.True(gpu.Dispatches > passes.Count, $"{gpu.Dispatches} dispatches for {passes.Count} passes");
            Assert.True(gpu.LongestDispatchSeconds < 2.0, $"longest dispatch {gpu.LongestDispatchSeconds:F2}s");
            // A second render of the same tracer starts from a cleared film and, however its passes were split, gives the same image.
            var again = tr.Render(default);
            Assert.True(again.Pixels.SequenceEqual(last.Pixels), "re-rendering gives the same image");
        }
        // Cancelling stops between dispatches: a long render returns promptly.
        var big = Settings(320, 200, 4096);
        big.Device = RenderDevice.Gpu;
        using var slow = new PathTracer(StudioCube(), big);
        using var cts = new CancellationTokenSource();
        var sw = Stopwatch.StartNew();
        var task = Task.Run(() => slow.RenderProgressive((_, _) => { }, cts.Token));
        Thread.Sleep(1500);
        cts.Cancel();
        Assert.True(task.Wait(3000), "cancelled GPU render did not return within 3 s");
        Console.WriteLine($"    cancel returned {sw.Elapsed.TotalSeconds - 1.5:F2}s after the request");
    }

    [Test]
    public static void FallsBackToCpuWithTheReason()
    {
        // No GPU context: Auto and Gpu render on the CPU, say why, and give the CPU's image exactly.
        var scene = StudioCube();
        var st = Settings(48, 30, 4);
        var reference = RenderOn(scene, st, RenderDevice.Cpu);
        GpuDevice.SimulateUnavailable = "GPU unavailable: simulated";
        try
        {
            foreach (var d in new[] { RenderDevice.Auto, RenderDevice.Gpu })
            {
                var r = RenderOn(scene, st, d);
                Assert.Equal("CPU (GPU unavailable: simulated)", r.Device);
                Assert.True(r.Img.Pixels.SequenceEqual(reference.Img.Pixels), "fallback image equals the CPU render");
            }
        }
        finally { GpuDevice.SimulateUnavailable = null; }
        // Illustrated styles always render on the CPU, with the reason; Device = Cpu says just "CPU".
        var toon = st.Clone(); toon.Style = RenderStyle.Cartoon; toon.Device = RenderDevice.Gpu;
        using (var tr = new PathTracer(scene, toon)) Assert.Equal("CPU (Cartoon style renders on the CPU)", tr.Device);
        Assert.Equal("CPU", reference.Device);
        // The progress reports carry the device too.
        GpuDevice.SimulateUnavailable = "simulated";
        try
        {
            using var tr = new PathTracer(scene, st);
            string? seen = null;
            tr.RenderProgressive((_, p) => seen = p.Device, default);
            Assert.Equal("CPU (simulated)", seen);
        }
        finally { GpuDevice.SimulateUnavailable = null; }
    }

    [Test]
    public static void KernelSourceIsAscii()
    {
        // Some Windows OpenGL compilers reject any non-ASCII byte in a shader, comments included.
        var src = GpuDevice.ShaderSource();
        int bad = src.ToList().FindIndex(c => c > 127);
        Assert.True(bad < 0, bad < 0 ? "" : $"non-ASCII '{src[bad]}' at {src[..bad].Count(c => c == '\n') + 1}:{bad - src.LastIndexOf('\n', bad)}");
        Assert.True(src.Contains("const uint DIR1[32]"), "Sobol table filled in");
    }

    [Test]
    public static void DisabledByEnvironmentVariable()
    {
        var old = Environment.GetEnvironmentVariable(GpuDevice.DisableVariable);
        Environment.SetEnvironmentVariable(GpuDevice.DisableVariable, "off");
        try
        {
            Assert.Null(GpuDevice.Acquire(out var why));
            Assert.Equal($"GPU disabled by {GpuDevice.DisableVariable}=off", why);
        }
        finally { Environment.SetEnvironmentVariable(GpuDevice.DisableVariable, old); }
    }
}
