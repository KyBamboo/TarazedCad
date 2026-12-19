using System.Globalization;

namespace TarazedCad.Rendering;

/// <summary>One device's timed samples in a <see cref="RenderBenchmark"/>.</summary>
/// <param name="Device">What traced them ("CPU", "GPU · name").</param>
/// <param name="Rays">Rays traced (camera, bounce and shadow rays).</param>
/// <param name="Seconds">Wall-clock time of the timed samples.</param>
public sealed record DeviceTiming(string Device, long Rays, double Seconds)
{
    public double RaysPerSecond => Seconds > 0 ? Rays / Seconds : 0;
}

/// <summary>
/// Times the path tracer on both devices on a scene at the render settings' resolution: per device, an untimed
/// warm-up — a sample per pixel, on the CPU repeated until the process has traced 0.5 s (JIT tiering), on the GPU its
/// dispatch sizing and any work the driver defers to the first dispatch — then the timed samples, the same sample
/// indices on both, so both do the same work. Scene preparation (BVH build), GPU
/// context, shader compile and scene upload come before and are not timed. The result is kept as Auto's verdict for
/// this machine and scene size (<see cref="AutoDevice"/>), so later Auto renders use it without timing again.
/// </summary>
/// <param name="Width">Image width the samples were traced at.</param>
/// <param name="Height">Image height.</param>
/// <param name="Samples">Timed samples per pixel on each device.</param>
/// <param name="Triangles">Triangles in the traced scene.</param>
/// <param name="Cpu">The CPU's timing.</param>
/// <param name="Gpu">The GPU's timing; null when it could not run (<paramref name="GpuNote"/> says why).</param>
/// <param name="GpuNote">Why the GPU was not timed, or empty.</param>
/// <param name="Auto">What Auto does for a render with the given settings, as the status line words it.</param>
/// <param name="StyleNote">Set when the settings' style is illustrated (those render on the CPU; Realistic was timed).</param>
public sealed record RenderBenchmark(int Width, int Height, int Samples, int Triangles, DeviceTiming Cpu, DeviceTiming? Gpu, string GpuNote, string Auto, string StyleNote)
{
    /// <summary>Runs the benchmark (blocking; about samples + 1 samples per pixel on each device).</summary>
    public static RenderBenchmark Run(RenderScene scene, RenderSettings settings, int samples, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(settings);
        samples = Math.Clamp(samples, 1, 4096);
        var st = PathTracer.Sanitize(settings);
        string styleNote = "";
        if (st.Style.IsIllustrated())
        {
            styleNote = $"{st.Style} renders on the CPU; this times the Realistic path tracer";
            st.Style = RenderStyle.Realistic;
        }
        st.SamplesPerPixel = samples + 1;
        bool catcher = scene.Environment?.GroundShadowsOnly ?? false;
        var prepared = PreparedScene.Build(StyleScene.Apply(scene, st), st, st.Width, st.Height);

        DeviceTiming cpu;
        var cs = st.Clone(); cs.Device = RenderDevice.Cpu;
        using (var tr = new PathTracer(prepared, cs, catcher))
        {
            var (rays, sec) = tr.TimeSamples(samples, ct);
            cpu = new DeviceTiming("CPU", rays, sec);
        }
        DeviceTiming? gpu = null;
        string note = "", gpuName = "";
        string? machine = null;
        var gs = st.Clone(); gs.Device = RenderDevice.Gpu;
        using (var tr = new PathTracer(prepared, gs, catcher))
        {
            if (!tr.UsesGpu) note = tr.Device;
            else
            {
                var (rays, sec) = tr.TimeSamples(samples, ct);
                // A GPU failure mid-run continues on the CPU: then it was not the GPU that was timed.
                if (tr.UsesGpu) gpu = new DeviceTiming(tr.Device, rays, sec);
                else note = tr.Device;
            }
            gpuName = tr.GpuName; machine = tr.Machine;
        }

        string auto;
        var original = PathTracer.Sanitize(settings);
        if (gpu == null || machine == null) auto = note.Length > 0 ? note : "CPU";
        else
        {
            var verdict = new DeviceVerdict(gpu.RaysPerSecond > cpu.RaysPerSecond, cpu.RaysPerSecond, gpu.RaysPerSecond, prepared.TriangleCount, (long)st.Width * st.Height);
            AutoDevice.Record(machine, verdict);
            auto = original.Style.IsIllustrated() ? $"CPU ({original.Style} style renders on the CPU)"
                : (long)original.Width * original.Height * original.SamplesPerPixel < AutoDevice.SmallRenderWork ? "Auto → CPU (small render)"
                : verdict.Describe(gpuName);
        }
        return new RenderBenchmark(st.Width, st.Height, samples, prepared.TriangleCount, cpu, gpu, note, auto, styleNote);
    }

    private static string Line(DeviceTiming t) =>
        string.Create(CultureInfo.InvariantCulture, $"{t.Device}: {t.Seconds:F2} s, {t.RaysPerSecond / 1e6:F2} Mrays/s");

    /// <summary>Console report: the settings, each device's time and ray rate, and Auto's choice.</summary>
    public string Summary()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"Render benchmark: {Width}×{Height}, {Samples} spp per device after untimed warm-up, {Triangles:N0} triangles");
        if (StyleNote.Length > 0) sb.Append(" (").Append(StyleNote).Append(')');
        sb.Append('\n').Append("  ").Append(Line(Cpu));
        sb.Append('\n').Append("  ").Append(Gpu != null ? Line(Gpu) : "GPU not timed: " + GpuNote);
        sb.Append('\n').Append("  ").Append(Auto);
        return sb.ToString();
    }

    /// <summary>One status-line sentence.</summary>
    public string StatusLine()
    {
        string gpu = Gpu != null ? string.Create(CultureInfo.InvariantCulture, $", GPU {Gpu.RaysPerSecond / 1e6:F1} Mrays/s ({Gpu.Seconds:F1} s)") : ", GPU not timed";
        return string.Create(CultureInfo.InvariantCulture, $"Benchmark {Width}×{Height}, {Samples} spp: CPU {Cpu.RaysPerSecond / 1e6:F1} Mrays/s ({Cpu.Seconds:F1} s){gpu} · {Auto}");
    }
}
