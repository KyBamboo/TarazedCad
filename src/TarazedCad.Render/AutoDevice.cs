using System.Text.Json;
using System.Text.Json.Serialization;

namespace TarazedCad.Rendering;

/// <summary>
/// What Auto found on one machine for one kind of scene: the ray rates both devices measured on it and the faster one.
/// </summary>
/// <param name="Gpu">The GPU was faster.</param>
/// <param name="CpuRaysPerSecond">CPU rate over the timed passes (warm-up excluded).</param>
/// <param name="GpuRaysPerSecond">GPU rate over the timed passes (context, shader compile, scene upload and warm-up excluded).</param>
/// <param name="Triangles">Triangles of the scene it was measured on.</param>
/// <param name="Pixels">Pixels of the image it was measured on.</param>
public sealed record DeviceVerdict(bool Gpu, double CpuRaysPerSecond, double GpuRaysPerSecond, int Triangles, long Pixels)
{
    /// <summary>When it was measured (UTC).</summary>
    public DateTime Measured { get; init; } = DateTime.UtcNow;

    /// <summary>The winner's rate over the loser's (≥ 1).</summary>
    [JsonIgnore]
    public double Ratio => Gpu ? GpuRaysPerSecond / Math.Max(CpuRaysPerSecond, 1e-9) : CpuRaysPerSecond / Math.Max(GpuRaysPerSecond, 1e-9);

    /// <summary>Status-line text: "Auto → CPU (2.1× the GPU here)" or "Auto → GPU · name (1.4× the CPU here)".</summary>
    public string Describe(string gpuName) =>
        Gpu ? $"Auto → GPU · {gpuName} ({Ratio:0.0}× the CPU here)" : $"Auto → CPU ({Ratio:0.0}× the GPU here)";
}

/// <summary>
/// Auto's device choice. Which device is faster depends on the machine (a discrete GPU, an integrated one sharing the
/// CPU's memory, the core count) and on the scene, so Auto measures instead of assuming: the first render of a kind
/// times both devices on its own first passes (<see cref="DeviceRace"/>) and continues on the faster one. The verdict
/// is kept for the session and, when <see cref="StorePath"/> is set, on disk, keyed by the GPU and driver (renderer and
/// version strings), the CPU threads used and the tracer build (a new build re-measures). A scene with more than
/// <see cref="SimilarFactor"/>× fewer or more triangles or pixels than every stored measurement is timed again.
/// Renders below <see cref="SmallRenderWork"/> pixel·samples use the CPU without timing: there the GPU's fixed costs
/// (scene upload, per-pass dispatch and read-back) dominate and a race could not measure anything.
/// </summary>
public static class AutoDevice
{
    /// <summary>Pixel·samples below which Auto renders on the CPU without timing.</summary>
    public const long SmallRenderWork = 1_000_000;
    /// <summary>A stored verdict applies to scenes within this factor of its triangle and pixel counts.</summary>
    public const double SimilarFactor = 4;
    private const int MaxPerMachine = 16;

    private static readonly object s_lock = new();
    private static Dictionary<string, List<DeviceVerdict>>? s_verdicts;
    private static string? s_storePath;

    /// <summary>JSON file the verdicts persist in between sessions; null (the default) keeps them for this process only.</summary>
    public static string? StorePath
    {
        get { lock (s_lock) return s_storePath; }
        set { lock (s_lock) { s_storePath = value; s_verdicts = null; } }
    }

    /// <summary>Test hook: when set, timed passes take rays / rate seconds (CPU, GPU) instead of their wall-clock time.</summary>
    internal static (double Cpu, double Gpu)? SimulatedRaysPerSecond { get; set; }

    /// <summary>Forgets every verdict (this session's and, when <see cref="StorePath"/> is set, the stored ones).</summary>
    public static void Forget()
    {
        lock (s_lock)
        {
            s_verdicts = new();
            Save();
        }
    }

    /// <summary>The machine part of the key: GPU renderer and driver version, CPU threads, tracer build.</summary>
    internal static string MachineKey(string gpuRenderer, string gpuVersion, int cpuThreads) =>
        $"{gpuRenderer} | {gpuVersion} | {cpuThreads} CPU threads | build {typeof(AutoDevice).Assembly.ManifestModule.ModuleVersionId:N}";

    /// <summary>The stored verdict closest to a scene of <paramref name="triangles"/> and <paramref name="pixels"/>, or null.</summary>
    internal static DeviceVerdict? Find(string machine, int triangles, long pixels)
    {
        lock (s_lock)
        {
            if (!Load().TryGetValue(machine, out var list)) return null;
            DeviceVerdict? best = null; double bestDist = double.MaxValue;
            foreach (var v in list)
            {
                double d = Distance(v, triangles, pixels);
                if (d <= Math.Log(SimilarFactor) && d < bestDist) { best = v; bestDist = d; }
            }
            return best;
        }
    }

    /// <summary>Keeps <paramref name="v"/> for <paramref name="machine"/>, replacing measurements of nearly the same scene size.</summary>
    internal static void Record(string machine, DeviceVerdict v)
    {
        lock (s_lock)
        {
            var all = Load();
            if (!all.TryGetValue(machine, out var list)) all[machine] = list = new();
            list.RemoveAll(o => Distance(o, v.Triangles, v.Pixels) <= Math.Log(2));
            list.Add(v);
            if (list.Count > MaxPerMachine) list.RemoveRange(0, list.Count - MaxPerMachine);
            Save();
        }
    }

    /// <summary>Larger of the log-ratios of triangle and pixel counts.</summary>
    private static double Distance(DeviceVerdict v, int triangles, long pixels) =>
        Math.Max(Math.Abs(Math.Log(Math.Max(1, v.Triangles) / (double)Math.Max(1, triangles))), Math.Abs(Math.Log(Math.Max(1, v.Pixels) / (double)Math.Max(1, pixels))));

    private static Dictionary<string, List<DeviceVerdict>> Load()
    {
        if (s_verdicts != null) return s_verdicts;
        s_verdicts = new();
        if (s_storePath == null) return s_verdicts;
        try
        {
            if (File.Exists(s_storePath) && JsonSerializer.Deserialize<Dictionary<string, List<DeviceVerdict>>>(File.ReadAllText(s_storePath)) is { } stored)
                foreach (var (k, list) in stored)
                    s_verdicts[k] = list.Where(v => v != null && double.IsFinite(v.CpuRaysPerSecond) && double.IsFinite(v.GpuRaysPerSecond)).ToList();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { }
        return s_verdicts;
    }

    private static void Save()
    {
        if (s_storePath == null || s_verdicts == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(s_storePath))!);
            File.WriteAllText(s_storePath, JsonSerializer.Serialize(s_verdicts, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Auto's timing race over the first passes of a render (pure bookkeeping; <see cref="PathTracer"/> feeds it the
/// times and says which legs count). Both devices trace the same samples of each pass — the GPU into its own film, the
/// CPU into the image's — so whichever wins, the image is exactly that device's. Warm-up legs are not counted: the
/// GPU's first (the dispatch-size probe, one tile row per dispatch, and any work the driver defers to the first
/// dispatch) and the CPU's until the process has traced long enough for .NET's tiered JIT to recompile the hot
/// integrator code. The race is decided once both devices have <see cref="MinSeconds"/> of counted time, or after
/// <see cref="MaxSamples"/> samples with counted time on both.
/// </summary>
internal sealed class DeviceRace
{
    /// <summary>Counted time per device that decides the race early.</summary>
    public const double MinSeconds = 0.25;
    /// <summary>Samples per pixel after which the race is decided on whatever was counted.</summary>
    public const int MaxSamples = 16;

    private sealed class Leg { public int Passes; public long Rays; public double Seconds; }
    private readonly Leg _cpu = new(), _gpu = new();

    /// <summary>Samples per pixel raced so far.</summary>
    public int Samples { get; private set; }
    /// <summary>GPU legs recorded so far (counted or not).</summary>
    public int GpuLegs => _gpu.Passes;
    /// <summary>CPU legs recorded so far (counted or not).</summary>
    public int CpuLegs => _cpu.Passes;

    /// <summary>Adds one device's leg of a pass; a warm-up leg (<paramref name="counted"/> false) only counts as done.</summary>
    public void Record(bool gpu, long rays, double seconds, bool counted)
    {
        var l = gpu ? _gpu : _cpu;
        l.Passes++;
        if (!counted) return;
        l.Rays += rays; l.Seconds += seconds;
    }

    /// <summary>Both legs of a pass of <paramref name="samples"/> samples per pixel are done.</summary>
    public void PassDone(int samples) => Samples += samples;

    /// <summary>Both devices have counted (post-warm-up) time.</summary>
    public bool Measured => _cpu.Seconds > 0 && _gpu.Seconds > 0 && _cpu.Rays > 0 && _gpu.Rays > 0;

    /// <summary>The race can be decided now.</summary>
    public bool Decided => Measured && ((_cpu.Seconds >= MinSeconds && _gpu.Seconds >= MinSeconds) || Samples >= MaxSamples);

    public double CpuRaysPerSecond => _cpu.Seconds > 0 ? _cpu.Rays / _cpu.Seconds : 0;
    public double GpuRaysPerSecond => _gpu.Seconds > 0 ? _gpu.Rays / _gpu.Seconds : 0;

    /// <summary>The faster device on the counted passes (requires <see cref="Measured"/>).</summary>
    public DeviceVerdict Verdict(int triangles, long pixels) =>
        new(GpuRaysPerSecond > CpuRaysPerSecond, CpuRaysPerSecond, GpuRaysPerSecond, triangles, pixels);
}
