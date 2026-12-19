using TarazedCad.Imaging;
using TarazedCad.Testing;

namespace TarazedCad.Rendering.Tests;

/// <summary>
/// Auto's device choice: the timing race (pure bookkeeping, fed injected times), the verdict store, and — where a GPU
/// context exists — renders whose pass times are injected (<see cref="AutoDevice.SimulatedRaysPerSecond"/>), so the
/// outcome never depends on how fast this machine's CPU or GPU happens to be.
/// </summary>
public static class AutoDeviceTests
{
    [Test]
    public static void RaceSkipsWarmUpAndPicksTheFasterDevice()
    {
        var race = new DeviceRace();
        // Warm-up legs (JIT tiering, dispatch-size probe) are not counted however slow they are.
        race.Record(true, 1_000, 50, counted: false); race.Record(false, 1_000, 50, counted: false); race.PassDone(1);
        Assert.False(race.Measured, "warm-up only");
        Assert.False(race.Decided);
        Assert.Equal(1, race.GpuLegs); Assert.Equal(1, race.CpuLegs);
        // 1 s on the GPU at 2 Mrays/s, 0.5 s on the CPU at 4 Mrays/s.
        race.Record(true, 2_000_000, 1.0, counted: true); race.Record(false, 2_000_000, 0.5, counted: true); race.PassDone(1);
        Assert.True(race.Decided, "both devices have counted time");
        var v = race.Verdict(1000, 640 * 400);
        Assert.False(v.Gpu);
        Assert.Near(4e6, v.CpuRaysPerSecond, 1); Assert.Near(2e6, v.GpuRaysPerSecond, 1);
        Assert.Equal("Auto → CPU (2.0× the GPU here)", v.Describe("Some GPU"));
        Assert.Equal("Auto → GPU · Some GPU (1.5× the CPU here)", new DeviceVerdict(true, 2e6, 3e6, 1, 1).Describe("Some GPU"));

        // Too little counted time: undecided until the sample cap, then decided on what was counted.
        var quick = new DeviceRace();
        quick.Record(true, 10, 0.01, false); quick.Record(false, 10, 0.01, false); quick.PassDone(1);
        quick.Record(true, 300, 0.01, true); quick.Record(false, 100, 0.01, true); quick.PassDone(1);
        Assert.True(quick.Measured);
        Assert.False(quick.Decided, "0.01 s each is below the minimum");
        quick.Record(true, 3000, 0.05, true); quick.Record(false, 1000, 0.05, true); quick.PassDone(DeviceRace.MaxSamples);
        Assert.True(quick.Decided, "sample cap reached");
        Assert.True(quick.Verdict(1, 1).Gpu);
        Assert.Near(3, quick.Verdict(1, 1).Ratio, 1e-9);

        // A CPU still warming up (cold JIT) is not timed: no decision on GPU time alone, even past the sample cap.
        var cold = new DeviceRace();
        cold.Record(true, 10, 1, false); cold.Record(false, 10, 1, false); cold.PassDone(8);
        cold.Record(true, 1000, 1, true); cold.Record(false, 10, 1, false); cold.PassDone(DeviceRace.MaxSamples);
        Assert.False(cold.Measured);
        Assert.False(cold.Decided);
    }

    [Test]
    public static void VerdictsAreKeptPerMachineAndSceneSize()
    {
        var oldPath = AutoDevice.StorePath;
        var file = Path.Combine(Path.GetTempPath(), $"tarazedcad-render-devices-{Environment.ProcessId}.json");
        try
        {
            AutoDevice.StorePath = file;
            AutoDevice.Forget();
            string m = AutoDevice.MachineKey("Radeon", "4.6 driver 1", 16), other = AutoDevice.MachineKey("Radeon", "4.6 driver 2", 16);
            Assert.False(m == other, "the driver version is part of the key");
            Assert.True(m.Contains("16 CPU threads") && m.Contains("build "), m);
            Assert.Null(AutoDevice.Find(m, 100_000, 1_000_000));
            AutoDevice.Record(m, new DeviceVerdict(false, 18e6, 8.6e6, 100_000, 1_024_000));
            // Similar scenes (within 4× in triangles and pixels) share it; very different ones, or another driver, do not.
            Assert.False(AutoDevice.Find(m, 300_000, 400_000)!.Gpu);
            Assert.Null(AutoDevice.Find(m, 500_000, 1_024_000));
            Assert.Null(AutoDevice.Find(m, 100_000, 200_000));
            Assert.Null(AutoDevice.Find(other, 100_000, 1_024_000));
            // The closest measurement wins; a new one replaces one of nearly the same size.
            AutoDevice.Record(m, new DeviceVerdict(true, 1e6, 5e6, 1_000_000, 1_024_000));
            Assert.True(AutoDevice.Find(m, 600_000, 1_024_000)!.Gpu);
            Assert.False(AutoDevice.Find(m, 150_000, 1_024_000)!.Gpu);
            AutoDevice.Record(m, new DeviceVerdict(true, 1e6, 2e6, 120_000, 1_000_000));
            Assert.True(AutoDevice.Find(m, 100_000, 1_024_000)!.Gpu, "re-measured");
            // Persisted: a new session (store re-opened) finds them.
            AutoDevice.StorePath = file;
            var back = AutoDevice.Find(m, 100_000, 1_024_000)!;
            Assert.True(back.Gpu);
            Assert.Near(2e6, back.GpuRaysPerSecond, 1e-3);
            Assert.True(File.ReadAllText(file).Contains("Radeon | 4.6 driver 1"), "keyed by renderer and driver");
            AutoDevice.Forget();
            AutoDevice.StorePath = file;
            Assert.Null(AutoDevice.Find(m, 100_000, 1_024_000));
        }
        finally
        {
            AutoDevice.StorePath = oldPath;
            AutoDevice.Forget();
            File.Delete(file);
        }
    }

    [Test]
    public static void AutoTimesBothDevicesAndKeepsTheFasterOnesImage()
    {
        GpuTests.RequireGpu();
        var scene = GpuTests.StudioCube();
        var st = GpuTests.Settings(160, 100, 64);    // 1.0 M pixel·samples: just above the small-render limit
        var cpuOnly = GpuTests.RenderOn(scene, st, RenderDevice.Cpu).Img;
        var gpuOnly = GpuTests.RenderOn(scene, st, RenderDevice.Gpu).Img;
        try
        {
            // Rates low enough that the second pass (the first timed one, ≥ 16 000 camera rays) gives both devices ≥ 0.25 s.
            foreach (var (cpu, gpu) in new[] { (2e4, 6e4), (4e4, 2e4) })
            {
                AutoDevice.Forget();
                AutoDevice.SimulatedRaysPerSecond = (cpu, gpu);
                bool gpuWins = gpu > cpu;
                var passes = new List<RenderProgress>();
                Image? img = null;
                using (var tr = new PathTracer(scene, st))
                {
                    Assert.Equal("Auto (timing CPU and GPU)", tr.Device);
                    Assert.True(tr.UsesGpu);
                    tr.RenderProgressive((im, p) => { passes.Add(p); img = im; }, default);
                    string expect = gpuWins ? $"Auto → GPU · {GpuDevice.Acquire(out _)!.Name} (3.0× the CPU here)" : "Auto → CPU (2.0× the GPU here)";
                    Assert.Equal(expect, tr.Device);
                    Assert.Equal(gpuWins, tr.UsesGpu);
                    // Pass 1 is both devices' warm-up, pass 2 is timed and decides (both have ≥ 0.25 s of injected time).
                    Console.WriteLine($"    simulated CPU {cpu / 1e3} / GPU {gpu / 1e3} krays/s: {string.Join(" | ", passes.Select(p => p.Device).Distinct())}");
                    Assert.Equal("Auto (timing CPU and GPU)", passes[0].Device);
                    Assert.True(passes.Skip(1).All(p => p.Device == expect), "decided after the second pass");
                }
                // The image is the winner's alone, bit for bit (both traced the same samples; the loser's film is dropped).
                Assert.True(img!.Pixels.AsSpan().SequenceEqual((gpuWins ? gpuOnly : cpuOnly).Pixels), $"image equals the {(gpuWins ? "GPU" : "CPU")}-only render");

                // The next render of a similar scene uses the verdict without timing.
                using (var again = new PathTracer(scene, GpuTests.Settings(200, 120, 64)))
                {
                    Assert.True(again.Device.StartsWith(gpuWins ? "Auto → GPU" : "Auto → CPU", StringComparison.Ordinal), again.Device);
                    Assert.Equal(gpuWins, again.UsesGpu);
                }
                // A very different size is timed again; a small render takes the CPU without timing.
                using (var big = new PathTracer(scene, GpuTests.Settings(400, 260, 16))) Assert.Equal("Auto (timing CPU and GPU)", big.Device);
                using (var small = new PathTracer(scene, GpuTests.Settings(64, 40, 64)))
                {
                    Assert.Equal("Auto → CPU (small render)", small.Device);
                    Assert.False(small.UsesGpu);
                }
            }
            // Forced devices keep their meaning whatever Auto found.
            using (var c = new PathTracer(scene, Forced(st, RenderDevice.Cpu))) Assert.Equal("CPU", c.Device);
            using (var g = new PathTracer(scene, Forced(st, RenderDevice.Gpu))) Assert.True(g.Device.StartsWith("GPU · ", StringComparison.Ordinal), g.Device);
        }
        finally
        {
            AutoDevice.SimulatedRaysPerSecond = null;
            AutoDevice.Forget();
        }
    }

    [Test]
    public static void RaceTooShortToTimeStaysOnTheCpu()
    {
        GpuTests.RequireGpu();
        try
        {
            AutoDevice.Forget();
            AutoDevice.SimulatedRaysPerSecond = (1e6, 5e6);
            // One sample per pixel: the only pass is both devices' warm-up, so nothing was timed and nothing is kept.
            var scene = GpuTests.StudioCube();
            var st = GpuTests.Settings(1280, 800, 1);
            using var tr = new PathTracer(scene, st);
            var img = tr.Render(default);
            Assert.Equal("Auto → CPU (too short to time)", tr.Device);
            Assert.True(img.Pixels.AsSpan().SequenceEqual(GpuTests.RenderOn(scene, st, RenderDevice.Cpu).Img.Pixels), "the CPU's image");
            using var next = new PathTracer(scene, st);
            Assert.Equal("Auto (timing CPU and GPU)", next.Device);
        }
        finally
        {
            AutoDevice.SimulatedRaysPerSecond = null;
            AutoDevice.Forget();
        }
    }

    [Test]
    public static void BenchmarkTimesBothDevicesAndKeepsTheVerdict()
    {
        GpuTests.RequireGpu();
        try
        {
            AutoDevice.Forget();
            var scene = GpuTests.StudioCube();
            var st = GpuTests.Settings(160, 100, 128);
            var b = RenderBenchmark.Run(scene, st, 2);
            Console.WriteLine("    " + b.Summary().Replace("\n", "\n    "));
            Assert.Equal("CPU", b.Cpu.Device);
            Assert.True(b.Gpu != null && b.Gpu.Device.StartsWith("GPU · ", StringComparison.Ordinal), b.GpuNote);
            // Two timed samples per pixel: at least a camera ray each, on both devices.
            Assert.True(b.Cpu.Rays >= 2 * 160 * 100 && b.Gpu!.Rays >= 2 * 160 * 100, $"{b.Cpu.Rays} / {b.Gpu!.Rays}");
            Assert.True(b.Cpu.Seconds > 0 && b.Gpu.Seconds > 0);
            // Both traced the same samples of the same paths: the ray counts agree up to paths that rounding sent elsewhere.
            Assert.RelNear(b.Cpu.Rays, b.Gpu.Rays, 0.02);
            bool gpuFaster = b.Gpu.RaysPerSecond > b.Cpu.RaysPerSecond;
            Assert.True(b.Auto.StartsWith(gpuFaster ? "Auto → GPU · " : "Auto → CPU (", StringComparison.Ordinal), b.Auto);
            Assert.True(b.Summary().Contains("Mrays/s") && b.StatusLine().Contains(b.Auto), b.StatusLine());
            // Auto now uses the measurement without timing.
            using (var tr = new PathTracer(scene, st)) Assert.Equal(b.Auto, tr.Device);
            // A small render is the CPU's whatever was measured; an illustrated style times Realistic and says so.
            Assert.Equal("Auto → CPU (small render)", RenderBenchmark.Run(scene, GpuTests.Settings(48, 30, 4), 1).Auto);
            var toon = GpuTests.Settings(48, 30, 4); toon.Style = RenderStyle.Cartoon;
            var tb = RenderBenchmark.Run(scene, toon, 1);
            Assert.True(tb.StyleNote.Contains("Cartoon") && tb.Auto == "CPU (Cartoon style renders on the CPU)", tb.Summary());
        }
        finally { AutoDevice.Forget(); }
    }

    [Test]
    public static void BenchmarkWithoutGpuTimesTheCpu()
    {
        GpuDevice.SimulateUnavailable = "GPU unavailable: simulated";
        try
        {
            var b = RenderBenchmark.Run(GpuTests.StudioCube(), GpuTests.Settings(48, 30, 4), 1);
            Assert.Null(b.Gpu);
            Assert.Equal("CPU (GPU unavailable: simulated)", b.GpuNote);
            Assert.Equal("CPU (GPU unavailable: simulated)", b.Auto);
            Assert.True(b.Cpu.Rays > 0 && b.Summary().Contains("GPU not timed: CPU (GPU unavailable: simulated)"), b.Summary());
        }
        finally { GpuDevice.SimulateUnavailable = null; }
    }

    private static RenderSettings Forced(RenderSettings st, RenderDevice d)
    {
        var s = st.Clone();
        s.Device = d;
        return s;
    }
}
