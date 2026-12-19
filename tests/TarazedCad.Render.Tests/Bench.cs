using System.Diagnostics;
using System.Numerics;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Rendering.Tests;

/// <summary>Single-thread micro benchmarks (CPU time, so they are meaningful on a shared machine): <c>--bench</c>.</summary>
public static class Bench
{
    private static double Cpu() => Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds;

    public static int Run()
    {
        var scene = Gallery.BuildProductScene("Photo Booth", 1.6);
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0.3, 1.0, -0.4), 0.5, 1.6, 1.22);
        var st = new RenderSettings { Width = 240, Height = 150, SamplesPerPixel = 4, Threads = 1, Denoise = false, Device = RenderDevice.Cpu };
        var ps = PreparedScene.Build(scene, st, st.Width, st.Height);
        Console.WriteLine($"triangles {ps.TriangleCount}, nodes {ps.Bvh.NodeCount}, lights {ps.NumLights}");

        // camera rays
        int n = 200000;
        var rng = new Random(5);
        var os = new Vector3[n]; var ds = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            ps.Camera.GenerateRay((float)(rng.NextDouble() * st.Width), (float)(rng.NextDouble() * st.Height), default, out os[i], out ds[i]);
        }
        double c0 = Cpu(); int hits = 0;
        for (int i = 0; i < n; i++) { float t = 1e30f; if (ps.Bvh.Intersect(os[i], ds[i], ref t, out _, out _, out _)) hits++; }
        double dt = Cpu() - c0;
        Console.WriteLine($"closest-hit (camera rays): {dt / n * 1e9:F0} ns/ray  ({hits} hits)");

        // random scattered rays from hit points (diffuse-like)
        var rs = new Vector3[n]; var rd = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            float t = 1e30f;
            if (!ps.Bvh.Intersect(os[i], ds[i], ref t, out _, out _, out _)) { rs[i] = os[i]; rd[i] = ds[i]; continue; }
            var p = os[i] + ds[i] * t;
            var u = new Vector2((float)rng.NextDouble(), (float)rng.NextDouble());
            var dir = Warp.CosineHemisphere(u); dir = new Vector3(dir.X, dir.Z, dir.Y) * new Vector3(1, 1, 1);
            rs[i] = p - ds[i] * 1e-3f * ps.SceneScale; rd[i] = Vector3.Normalize(dir.Z < 0 ? -dir : dir);
        }
        c0 = Cpu(); hits = 0;
        for (int i = 0; i < n; i++) { float t = 1e30f; if (ps.Bvh.Intersect(rs[i], rd[i], ref t, out _, out _, out _)) hits++; }
        dt = Cpu() - c0;
        Console.WriteLine($"closest-hit (scattered rays): {dt / n * 1e9:F0} ns/ray ({hits} hits)");

        var tr = Vector3.One;
        c0 = Cpu(); hits = 0;
        for (int i = 0; i < n; i++) { tr = Vector3.One; if (ps.Bvh.Occluded(rs[i], rd[i], 1e30f, ps.ShadowTransmittance != null ? ps.TriMaterial : null, ps.ShadowTransmittance, ref tr)) hits++; }
        dt = Cpu() - c0;
        Console.WriteLine($"occluded (scattered rays): {dt / n * 1e9:F0} ns/ray ({hits} blocked)");

        // spherical rect
        var rl = ps.Rects[1];
        c0 = Cpu(); double acc = 0;
        for (int i = 0; i < n; i++)
        {
            var sr = new SphericalRect(in rl, new Vector3(i % 50 - 25, i % 31 - 15, 0));
            var q = sr.Sample(new Vector2((i & 255) / 256f, (i >> 8 & 255) / 256f));
            acc += q.X;
        }
        dt = Cpu() - c0;
        Console.WriteLine($"SphericalRect ctor+sample: {dt / n * 1e9:F0} ns  ({acc:F0})");
        c0 = Cpu();
        for (int i = 0; i < n; i++) { var sr = new SphericalRect(in rl, new Vector3(i % 50 - 25, i % 31 - 15, 0)); acc += sr.SolidAngle; }
        dt = Cpu() - c0;
        Console.WriteLine($"SphericalRect ctor only: {dt / n * 1e9:F0} ns");

        // bsdf
        var m = MaterialData.From(MaterialLibrary.Get("Paint - Gloss Red"));
        var wo = Vector3.Normalize(new Vector3(0.3f, 0.2f, 0.8f));
        c0 = Cpu(); float acc2 = 0;
        for (int i = 0; i < n; i++)
        {
            var b = new Bsdf(in m, wo, true, 0f);
            var wi = Vector3.Normalize(new Vector3((i & 15) / 16f - 0.5f, (i >> 4 & 15) / 16f - 0.5f, 0.6f));
            var f = b.Eval(wo, wi, out var pdf);
            acc2 += f.X + pdf;
        }
        dt = Cpu() - c0;
        Console.WriteLine($"Bsdf ctor+eval (coated paint): {dt / n * 1e9:F0} ns ({acc2:F1})");
        c0 = Cpu();
        for (int i = 0; i < n; i++)
        {
            var b = new Bsdf(in m, wo, true, 0f);
            b.Sample(wo, new Vector2((i & 255) / 256f, (i >> 8 & 255) / 256f), (i * 0.618f) % 1f, out var s);
            acc2 += s.Weight.X;
        }
        dt = Cpu() - c0;
        Console.WriteLine($"Bsdf ctor+sample: {dt / n * 1e9:F0} ns ({acc2:F1})");

        // whole path
        var integ = new PathIntegrator(ps, st, false);
        long rays = 0; var res = new SampleResult();
        int px = 20000;
        c0 = Cpu();
        for (int i = 0; i < px; i++)
        {
            var sampler = new PathSampler((uint)i * 2654435761u, 0);
            ps.Camera.GenerateRay(rng.Next(st.Width), rng.Next(st.Height), default, out var o, out var d);
            integ.Trace(o, d, ref sampler, ref rays, ref res);
        }
        dt = Cpu() - c0;
        Console.WriteLine($"full path: {dt / px * 1e9:F0} ns/path, {rays / (double)px:F2} rays/path, {rays / dt / 1e6:F2} Mrays/s");
        return 0;
    }
}

/// <summary>
/// CPU vs GPU wall-clock comparison on the gallery's product scene: <c>--gpu-bench [width height spp] [--gpu-only]</c>. Reports the GPU
/// device's set-up (context and shader compile, paid once per process), each device's render time and ray rate, the
/// dispatch statistics (the longest must stay far below the 2 s Windows watchdog) and the image means, then renders with
/// Auto (no stored verdict) to show what its race picks and costs.
/// </summary>
public static class GpuBench
{
    public static int Run(string[] args)
    {
        var nums = args.Where(a => int.TryParse(a, out _)).Select(int.Parse).ToArray();
        int w = nums.Length > 0 ? nums[0] : 640, h = nums.Length > 1 ? nums[1] : 400, spp = nums.Length > 2 ? nums[2] : 64;
        var scene = Gallery.BuildProductScene("Photo Booth", w / (double)h);
        var sw = Stopwatch.StartNew();
        var dev = GpuDevice.Acquire(out var why);
        Console.WriteLine(dev == null ? $"GPU: unavailable ({why})" : $"GPU: {dev.Name}, {dev.Info.Version}, {dev.ContextDescription}; context {sw.Elapsed.TotalSeconds:F2}s; " +
            $"storage buffers up to {dev.Info.MaxStorageBlockSize >> 20} MB, reset notification {(dev.Info.LosesContextOnReset ? "on" : "off")}");
        if (dev != null)
        {
            sw.Restart();
            dev.Invoke(() => dev.Program());
            Console.WriteLine($"GPU: shader compile {sw.Elapsed.TotalSeconds:F2}s");
        }
        Console.WriteLine($"{w}×{h}, {spp} spp, {Environment.ProcessorCount} logical CPUs");
        Image? cpuImg = null;
        AutoDevice.Forget();
        var devices = dev == null ? new[] { RenderDevice.Cpu } : args.Contains("--gpu-only") ? new[] { RenderDevice.Gpu } : new[] { RenderDevice.Cpu, RenderDevice.Gpu, RenderDevice.Auto };
        foreach (var device in devices)
        {
            var st = new RenderSettings { Width = w, Height = h, SamplesPerPixel = spp, Denoise = true, Device = device };
            sw.Restart();
            using var tr = new PathTracer(scene, st);
            double setup = sw.Elapsed.TotalSeconds;
            RenderProgress? last = null;
            Image? img = null;
            tr.RenderProgressive((im, p) => { last = p; img = im; }, default);
            double total = sw.Elapsed.TotalSeconds;
            double mean = T.MeanLum(img!, 0, 0, w, h);
            var gpu = tr.Gpu;
            Console.WriteLine($"{tr.Device}: {total:F2}s (scene set-up {setup:F2}s), {last!.RaysPerSecond / 1e6:F2} Mrays/s, mean {mean:F4}" +
                              (gpu != null ? $", {gpu.Dispatches} dispatches, longest {gpu.LongestDispatchSeconds * 1000:F0} ms, {gpu.Bytes >> 20} MB on the GPU" : ""));
            if (device == RenderDevice.Cpu) cpuImg = img;
            else if (device == RenderDevice.Gpu && cpuImg != null) Console.WriteLine($"mean |CPU − GPU| per pixel (luminance): {MeanAbsDiff(cpuImg!, img!):F5}");
        }
        return 0;
    }

    private static double MeanAbsDiff(Image a, Image b)
    {
        double s = 0;
        for (int i = 0; i < a.Pixels.Length; i += 4)
            s += Math.Abs((a.Pixels[i] + a.Pixels[i + 1] + a.Pixels[i + 2]) - (b.Pixels[i] + b.Pixels[i + 1] + b.Pixels[i + 2])) / 3;
        return s / (a.Width * a.Height);
    }
}
