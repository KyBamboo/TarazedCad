using System.Diagnostics;
using System.Numerics;
using TarazedCad.Imaging;

namespace TarazedCad.Rendering;

/// <summary>
/// Path tracer for the photo-box studio (Fusion 360 "Render" workspace back end). Builds a SAH BVH over the scene
/// once, then renders in progressive passes of Owen-scrambled Sobol samples spread over tiles on all cores. Results are
/// bit-identical for a given <see cref="RenderSettings.Seed"/> regardless of thread count. Dispose releases the BVH
/// and film buffers.
/// <para>
/// Realistic and Clay can run on the GPU instead (<see cref="RenderSettings.Device"/>): the same prepared scene, sample
/// sequence and integrator, ported to an OpenGL 4.3 compute shader on a render thread with its own hidden context. The
/// GPU accumulates the same film, which is read back after each pass and resolved and denoised here exactly like the
/// CPU's, so progress, cancellation and the returned images behave the same. <see cref="Device"/> says which device
/// renders and, when the GPU was wanted but not used, why. A GPU failure mid-render continues on the CPU.
/// </para>
/// <para>
/// <see cref="RenderDevice.Auto"/> measures (<see cref="AutoDevice"/>): without a verdict for this machine and kind of
/// scene, the first passes run on both devices — the same samples, the GPU into its own film — until their ray rates
/// are known, and the render continues on the faster one with that device's film, so the image is exactly what that
/// device alone would have rendered.
/// </para>
/// </summary>
public sealed partial class PathTracer : IDisposable
{
    // Square blocks of pixels; one tile is the unit of work handed to a thread.
    private const int TileSize = 16;
    /// <summary>Radius (pixels) of the tent reconstruction filter applied to the jittered camera samples.</summary>
    private const float FilterRadius = 1.0f;
    // Floats per pixel in the feature (AOV, "arbitrary output variable") buffer; layout in the _aov comment below.
    private const int AovStride = 10;

    private readonly RenderSettings _st;
    private readonly int _w, _h, _threads;
    private readonly uint _seed;
    private PreparedScene? _scene;
    private PathIntegrator? _integrator;
    private StyleIntegrator? _style;
    private GpuTracer? _gpu;
    private string _gpuName = "";
    private string? _machine;          // key of Auto's verdicts for this machine (set once a GPU device is acquired)
    private bool _autoTiming;          // Auto has no verdict for this machine and scene: renders time both devices
    private DeviceRace? _race;         // the running render's race
    private readonly object _runLock = new();
    private bool _disposed;

    private float[]? _acc;      // 4 per pixel: Σ premultiplied RGB, Σ alpha
    private float[]? _aov;      // 10 per pixel: Σ normal(3), Σ albedo(3), Σ position(3), hit count
    private float[]? _lum;      // 2 per pixel: Σ luminance, Σ luminance²
    private float[]? _catch;    // 3 per pixel: Σ lit-with-model, Σ lit-without-model, backdrop sample count

    /// <summary>Output width in pixels.</summary>
    public int Width => _w;
    /// <summary>Output height in pixels.</summary>
    public int Height => _h;
    /// <summary>Triangles in the traced scene (model plus backdrop).</summary>
    public int TriangleCount => _scene?.TriangleCount ?? 0;
    /// <summary>Copy of the (sanitised) settings the tracer renders with.</summary>
    public RenderSettings Settings => _st.Clone();
    /// <summary>
    /// What traces the render: "GPU · name", "CPU", "CPU (why the GPU is not used)", or Auto's choice and why
    /// ("Auto → CPU (2.1× the GPU here)"; "Auto (timing CPU and GPU)" while it measures). Updated when Auto decides and
    /// if the GPU fails mid-render.
    /// </summary>
    public string Device { get; private set; } = "CPU";
    /// <summary>The render runs on the GPU.</summary>
    public bool UsesGpu => _gpu != null;
    /// <summary>The GPU back end (dispatch statistics for tests and benchmarks); null on the CPU.</summary>
    internal GpuTracer? Gpu => _gpu;

    /// <summary>Builds the BVH and light set for <paramref name="scene"/>. The scene may be modified afterwards without affecting the tracer.</summary>
    public PathTracer(RenderScene scene, RenderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(settings);
        _st = Sanitize(settings);
        _w = _st.Width; _h = _st.Height;
        _threads = _st.Threads > 0 ? _st.Threads : Environment.ProcessorCount;
        // Hash the user's seed so seeds 1, 2, 3 ... give unrelated sample patterns.
        _seed = HashUtil.Mix(unchecked((uint)_st.Seed) ^ 0x9e3779b9u);
        // The Clay style swaps materials before the scene is prepared; other styles leave the scene alone.
        scene = StyleScene.Apply(scene, _st);
        _scene = PreparedScene.Build(scene, _st, _w, _h);
        _integrator = new PathIntegrator(_scene, _st, scene.Environment?.GroundShadowsOnly ?? false);
        if (_st.Style.IsIllustrated()) _style = new StyleIntegrator(_scene, _st);
        ChooseDevice(scene.Environment?.GroundShadowsOnly ?? false);
    }

    /// <summary>Renders an already prepared scene (<see cref="SequenceTracer"/> reuses its parts between frames).</summary>
    internal PathTracer(PreparedScene prepared, RenderSettings settings, bool shadowCatcher)
    {
        _st = Sanitize(settings);
        _w = _st.Width; _h = _st.Height;
        _threads = _st.Threads > 0 ? _st.Threads : Environment.ProcessorCount;
        _seed = HashUtil.Mix(unchecked((uint)_st.Seed) ^ 0x9e3779b9u);
        _scene = prepared;
        _integrator = new PathIntegrator(_scene, _st, shadowCatcher);
        if (_st.Style.IsIllustrated()) _style = new StyleIntegrator(_scene, _st);
        ChooseDevice(shadowCatcher);
    }

    /// <summary>
    /// Sets up the GPU tracer when the settings ask for it and it can render this scene, else records why not. Auto
    /// uses its verdict for this machine and kind of scene, or arranges to time both devices when it has none.
    /// </summary>
    private void ChooseDevice(bool shadowCatcher)
    {
        if (_st.Device == RenderDevice.Cpu) { Device = "CPU"; return; }
        if (_style != null) { Device = $"CPU ({_st.Style} style renders on the CPU)"; return; }
        var dev = GpuDevice.Acquire(out var why);
        if (dev == null) { Device = $"CPU ({why})"; return; }
        _gpuName = dev.Name;
        _machine = AutoDevice.MachineKey(dev.Info.Renderer, dev.Info.Version, _threads);
        DeviceVerdict? verdict = null;
        if (_st.Device == RenderDevice.Auto)
        {
            if ((long)_w * _h * _st.SamplesPerPixel < AutoDevice.SmallRenderWork) { Device = "Auto → CPU (small render)"; return; }
            verdict = AutoDevice.Find(_machine, TriangleCount, (long)_w * _h);
            if (verdict is { Gpu: false }) { Device = verdict.Describe(_gpuName); return; }
        }
        try { _gpu = new GpuTracer(dev, _scene!, _st, shadowCatcher, _seed); }
        catch (Exception e) when (e is GpuException or Platform.OpenGL.GLException) { Device = $"CPU ({e.Message})"; return; }
        if (_st.Device == RenderDevice.Gpu) Device = "GPU · " + _gpuName;
        else if (verdict != null) Device = verdict.Describe(_gpuName);
        else { _autoTiming = true; Device = "Auto (timing CPU and GPU)"; }
    }

    /// <summary>A copy of <paramref name="settings"/> with sizes and counts clamped to workable ranges.</summary>
    internal static RenderSettings Sanitize(RenderSettings settings)
    {
        var st = settings.Clone();
        st.Width = Math.Clamp(st.Width, 1, 16384);
        st.Height = Math.Clamp(st.Height, 1, 16384);
        st.SamplesPerPixel = Math.Clamp(st.SamplesPerPixel, 1, 1_000_000);
        st.MaxBounces = Math.Clamp(st.MaxBounces, 0, 256);
        st.MaxSamplesPerPass = Math.Max(1, st.MaxSamplesPerPass);
        if (st.Style.IsIllustrated()) st.Denoise = false; // flat colours and lines: nothing to denoise
        return st;
    }

    /// <summary>
    /// Renders the full image (all passes) and returns linear RGBA; denoised when <see cref="RenderSettings.Denoise"/> is set.
    /// <paramref name="progress"/> is reported after every pass. Cancellation is checked at least every few pixels.
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled before the render finished.</exception>
    public Image Render(CancellationToken ct, IProgress<RenderProgress>? progress = null)
    {
        var img = RenderCore(ct, progress, null, out bool cancelled);
        if (cancelled || img == null) throw new OperationCanceledException(ct);
        return img;
    }

    /// <summary>
    /// Renders progressively: after every pass <paramref name="onPass"/> receives a freshly allocated image of the average so
    /// far (denoised on the last pass, and on earlier passes when that is cheap relative to the pass) with its progress.
    /// The callback runs on the calling thread. Returns quietly (without a final callback) when <paramref name="ct"/> is cancelled.
    /// </summary>
    public void RenderProgressive(Action<Image, RenderProgress> onPass, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onPass);
        RenderCore(ct, null, onPass, out _);
    }

    public void Dispose()
    {
        lock (_runLock)
        {
            _disposed = true;
            _scene = null; _integrator = null; _style = null;
            _gpu?.Dispose(); _gpu = null;
            _acc = _aov = _lum = _catch = null;
            _steps = null;
        }
    }

    // ------------------------------------------------------------------------------------------------ passes

    /// <summary>Samples per pass: 1, 1, 2, 4, 8 … capped at MaxSamplesPerPass so the first previews arrive quickly.</summary>
    internal static List<int> Schedule(int spp, int maxPerPass)
    {
        var l = new List<int>();
        int done = 0, next = 1;
        while (done < spp)
        {
            int take = Math.Min(Math.Min(next, Math.Max(1, maxPerPass)), spp - done);
            l.Add(take); done += take;
            // The doubling starts after the second pass, giving 1, 1, 2, 4, 8 ...
            if (l.Count >= 2) next *= 2;
        }
        return l;
    }

    private Image? RenderCore(CancellationToken ct, IProgress<RenderProgress>? progress, Action<Image, RenderProgress>? onPass, out bool cancelled)
    {
        cancelled = false;
        lock (_runLock)
        {
            if (_disposed || _scene == null || _integrator == null) throw new ObjectDisposedException(nameof(PathTracer));
            int px = _w * _h;
            _acc = new float[px * 4];
            _aov = _st.Denoise ? new float[px * AovStride] : null;
            _lum = _st.Denoise ? new float[px * 2] : null;
            _catch = _integrator.UsesCatcher ? new float[px * 3] : null;
            if (_gpu != null)
            {
                try { _gpu.ClearFilm(); }
                catch (GpuException e) { GpuFailed(e); }
            }
            _race = _autoTiming && _gpu != null ? new DeviceRace() : null;

            var sched = Schedule(_st.SamplesPerPixel, _st.MaxSamplesPerPass);
            var clock = Stopwatch.StartNew();
            // denoiseEstimate starts as a guess (0.8 µs per pixel, shared by the threads) and is then measured.
            double traceSeconds = 0, lastPass = 0, denoiseEstimate = px * 8e-7 / Math.Max(1, _threads);
            long totalRays = 0; int done = 0;
            Image? last = null;
            for (int pass = 0; pass < sched.Count; pass++)
            {
                if (ct.IsCancellationRequested) { cancelled = true; return null; }
                var t0 = clock.Elapsed.TotalSeconds;
                totalRays += RunPass(done, sched[pass], ct);
                if (ct.IsCancellationRequested) { cancelled = true; return null; }
                bool final = pass == sched.Count - 1;
                if (_race != null && (_race.Decided || final)) EndRace();
                lastPass = clock.Elapsed.TotalSeconds - t0;
                traceSeconds += lastPass;
                done += sched[pass];
                var prog = new RenderProgress(pass + 1, sched.Count, clock.Elapsed.TotalSeconds, totalRays / Math.Max(traceSeconds, 1e-6))
                { SamplesPerPixel = done, Rays = totalRays, Device = Device };
                if (onPass != null)
                {
                    // Denoise an intermediate pass only when the pass itself took more than twice as long as
                    // denoising, so quick previews are not dominated by the denoiser.
                    bool dn = _st.Denoise && (final || lastPass > 2 * denoiseEstimate);
                    var t1 = clock.Elapsed.TotalSeconds;
                    var img = BuildImage(done, dn);
                    if (dn) denoiseEstimate = Math.Max(1e-3, clock.Elapsed.TotalSeconds - t1);
                    last = img;
                    onPass(img, prog);
                }
                else
                {
                    progress?.Report(prog);
                    if (final) last = BuildImage(done, _st.Denoise);
                }
            }
            return last;
        }
    }

    private long RunPass(int sampleStart, int count, CancellationToken ct)
    {
        if (_race != null && _gpu != null) return RacePass(sampleStart, count, ct);
        if (_gpu != null)
        {
            // The film arrays hold the previous pass until the GPU's read-back replaces them, so a failure leaves them
            // consistent and the CPU redoes this pass from there.
            try { return _gpu.RunPass(sampleStart, count, ct, _acc!, _aov, _lum, _catch); }
            catch (GpuException e) { GpuFailed(e); }
        }
        return CpuPass(sampleStart, count, ct);
    }

    /// <summary>
    /// Auto's race: the pass on the GPU (its film stays there) and then on the CPU (into the image's film), each timed.
    /// Scene upload, context and shader compile happened in the constructor and are not part of either time.
    /// </summary>
    private long RacePass(int sampleStart, int count, CancellationToken ct)
    {
        var race = _race!;
        var sw = Stopwatch.StartNew();
        long gpuRays;
        try { gpuRays = _gpu!.RunPass(sampleStart, count, ct, null, null, null, null); }
        catch (GpuException e) { GpuFailed(e); return CpuPass(sampleStart, count, ct); }
        if (ct.IsCancellationRequested) return gpuRays;
        double gpuSeconds = PassSeconds(true, gpuRays, sw);
        bool cpuWarm = CpuTracedSeconds >= CpuWarmUpSeconds;
        sw.Restart();
        long cpuRays = CpuPass(sampleStart, count, ct);
        if (ct.IsCancellationRequested) return gpuRays + cpuRays;
        // The GPU's first leg sizes its dispatches (and pays any work the driver defers to the first dispatch); the
        // CPU's legs count once the process's tracer code is JIT-tiered.
        race.Record(true, gpuRays, gpuSeconds, counted: race.GpuLegs > 0);
        race.Record(false, cpuRays, PassSeconds(false, cpuRays, sw), counted: cpuWarm);
        race.PassDone(count);
        return gpuRays + cpuRays;
    }

    private static double PassSeconds(bool gpu, long rays, Stopwatch sw) =>
        AutoDevice.SimulatedRaysPerSecond is { } sim ? rays / (gpu ? sim.Gpu : sim.Cpu) : sw.Elapsed.TotalSeconds;

    /// <summary>
    /// Decides Auto's race (both films hold the same samples): keeps the verdict and continues on the faster device —
    /// the GPU's film is read back, or the GPU tracer is released. A race too short to time stays on the CPU.
    /// </summary>
    private void EndRace()
    {
        var race = _race!;
        _race = null;
        if (_gpu == null) return;
        if (!race.Measured)
        {
            _gpu.Dispose(); _gpu = null;
            Device = "Auto → CPU (too short to time)";
            return;
        }
        var v = race.Verdict(TriangleCount, (long)_w * _h);
        AutoDevice.Record(_machine!, v);
        _autoTiming = false;
        if (v.Gpu)
        {
            // The CPU film holds the same samples, so a failed read-back just continues on the CPU.
            try { _gpu.ReadBack(_acc!, _aov, _lum, _catch); }
            catch (GpuException e) { GpuFailed(e); return; }
        }
        else { _gpu.Dispose(); _gpu = null; }
        Device = v.Describe(_gpuName);
    }

    /// <summary>
    /// Seconds of CPU tracing (by any tracer) after which the process's tracer code has been recompiled by .NET's tiered
    /// JIT: CPU passes are timed for Auto and <see cref="RenderBenchmark"/> only after the process has traced this long.
    /// </summary>
    internal const double CpuWarmUpSeconds = 0.5;
    private static double s_cpuTraced;
    private static readonly object s_cpuTracedLock = new();

    /// <summary>Seconds this process has traced on the CPU (simulated seconds while <see cref="AutoDevice.SimulatedRaysPerSecond"/> is set).</summary>
    internal static double CpuTracedSeconds { get { lock (s_cpuTracedLock) return s_cpuTraced; } }

    private long CpuPass(int sampleStart, int count, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        long rays = CpuTiles(sampleStart, count, ct);
        double sec = PassSeconds(false, rays, sw);
        lock (s_cpuTracedLock) s_cpuTraced += sec;
        return rays;
    }

    private long CpuTiles(int sampleStart, int count, CancellationToken ct)
    {
        int tilesX = (_w + TileSize - 1) / TileSize, tilesY = (_h + TileSize - 1) / TileSize;
        long rays = 0;
        var po = new ParallelOptions { MaxDegreeOfParallelism = _threads };
        // Each worker sums its ray count locally and adds it once at the end, instead of contending on one counter.
        Parallel.For(0, tilesX * tilesY, po, () => 0L, (tile, state, local) =>
        {
            if (ct.IsCancellationRequested) { state.Stop(); return local; }
            int x0 = tile % tilesX * TileSize, y0 = tile / tilesX * TileSize;
            return local + RenderTile(x0, y0, Math.Min(x0 + TileSize, _w), Math.Min(y0 + TileSize, _h), sampleStart, count, ct);
        }, local => Interlocked.Add(ref rays, local));
        return rays;
    }

    /// <summary>The GPU's name when a compute device was acquired for this tracer, else empty.</summary>
    internal string GpuName => _gpuName;
    /// <summary>Auto's machine key (GPU, driver, CPU threads, build) when a compute device was acquired, else null.</summary>
    internal string? Machine => _machine;

    /// <summary>
    /// <see cref="RenderBenchmark"/>: traces sample 0 of every pixel untimed as warm-up — on the CPU again until the
    /// process has traced <see cref="CpuWarmUpSeconds"/> — then samples 1 … <paramref name="samples"/> as one timed pass
    /// on this tracer's device (a GPU pass is split into dispatches and read back as in a render). Returns the timed
    /// pass's rays and seconds.
    /// </summary>
    internal (long Rays, double Seconds) TimeSamples(int samples, CancellationToken ct)
    {
        lock (_runLock)
        {
            if (_disposed || _scene == null || _integrator == null) throw new ObjectDisposedException(nameof(PathTracer));
            int px = _w * _h;
            _acc = new float[px * 4];
            _aov = _st.Denoise ? new float[px * AovStride] : null;
            _lum = _st.Denoise ? new float[px * 2] : null;
            _catch = _integrator.UsesCatcher ? new float[px * 3] : null;
            if (_gpu != null)
            {
                try { _gpu.ClearFilm(); }
                catch (GpuException e) { GpuFailed(e); }
            }
            int warm = 0;
            do RunPass(0, 1, ct);
            while (_gpu == null && CpuTracedSeconds < CpuWarmUpSeconds && ++warm < 32 && !ct.IsCancellationRequested);
            var sw = Stopwatch.StartNew();
            long rays = RunPass(1, samples, ct);
            return (rays, sw.Elapsed.TotalSeconds);
        }
    }

    private void GpuFailed(GpuException e)
    {
        _gpu?.Dispose();
        _gpu = null;
        _race = null; _autoTiming = false;
        Device = $"CPU (GPU failed: {e.Message})";
    }

    private long RenderTile(int x0, int y0, int x1, int y1, int sampleStart, int count, CancellationToken ct)
    {
        if (_style != null) return _style.RenderTile(_acc!, _w, x0, y0, x1, y1, sampleStart, count, _seed, ct);
        var integ = _integrator!;
        var cam = _scene!.Camera;
        var acc = _acc!; var aov = _aov; var lumBuf = _lum; var cat = _catch;
        long rays = 0;
        var res = new SampleResult();
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                if (ct.IsCancellationRequested) return rays;
                int pi = y * _w + x;
                // The sampler depends only on (seed, pixel, sample index), never on the thread or tile order, which
                // is what makes renders identical for any thread count.
                uint pixelSeed = HashUtil.Combine(_seed, (uint)pi);
                Vector3 sum = Vector3.Zero, nSum = Vector3.Zero, aSum = Vector3.Zero, pSum = Vector3.Zero;
                float alpha = 0, hits = 0, l1 = 0, l2 = 0, cFull = 0, cRef = 0, bg = 0;
                for (int s = 0; s < count; s++)
                {
                    var sampler = new PathSampler(pixelSeed, (uint)(sampleStart + s));
                    var jit = sampler.Get2D(0);
                    var lens = sampler.Get2D(1);
                    // Jitter inside a tent of radius FilterRadius around the pixel centre: sampling the
                    // reconstruction filter's shape directly means the plain average of the samples is the filtered
                    // pixel value.
                    cam.GenerateRay(x + 0.5f + FilterRadius * Warp.Tent(jit.X), y + 0.5f + FilterRadius * Warp.Tent(jit.Y), lens, out var o, out var d);
                    integ.Trace(o, d, ref sampler, ref rays, ref res);
                    var L = res.L;
                    if (!(float.IsFinite(L.X) && float.IsFinite(L.Y) && float.IsFinite(L.Z))) L = Vector3.Zero;
                    sum += L;
                    alpha += res.Alpha;
                    // Running sums of luminance and its square give each pixel's sample variance for the denoiser.
                    float lum = Bsdf.Luminance(L);
                    l1 += lum; l2 += lum * lum;
                    if (res.Hit) { hits += 1; nSum += res.Normal; aSum += res.Albedo; pSum += res.Position; }
                    if (res.Catcher) { bg += 1; cFull += res.CatchFull; cRef += res.CatchRef; }
                }
                // Each pixel belongs to exactly one tile, so the film arrays are written without locks.
                int a = pi * 4;
                acc[a] += sum.X; acc[a + 1] += sum.Y; acc[a + 2] += sum.Z; acc[a + 3] += alpha;
                if (aov != null)
                {
                    int b = pi * AovStride;
                    aov[b] += nSum.X; aov[b + 1] += nSum.Y; aov[b + 2] += nSum.Z;
                    aov[b + 3] += aSum.X; aov[b + 4] += aSum.Y; aov[b + 5] += aSum.Z;
                    aov[b + 6] += pSum.X; aov[b + 7] += pSum.Y; aov[b + 8] += pSum.Z;
                    aov[b + 9] += hits;
                    lumBuf![pi * 2] += l1; lumBuf[pi * 2 + 1] += l2;
                }
                if (cat != null) { cat[pi * 3] += cFull; cat[pi * 3 + 1] += cRef; cat[pi * 3 + 2] += bg; }
            }
        return rays;
    }

    // ------------------------------------------------------------------------------------------------ resolve

    /// <summary>
    /// The film as an image: the sums divided by <paramref name="n"/> samples. <paramref name="ahead"/> is only given
    /// by a render worked in steps, for a preview in the middle of a pass: the pixels it names already hold
    /// <paramref name="aheadBy"/> samples more than the rest (and a pixel with no sample yet stays empty).
    /// </summary>
    private Image BuildImage(int n, bool denoise, Func<int, bool>? ahead = null, int aheadBy = 0)
    {
        int px = _w * _h;
        float inv = n > 0 ? 1f / n : 0f, invAhead = 1f / (n + aheadBy);
        var rgba = new float[px * 4];
        var acc = _acc!; var cat = _catch;
        bool transparent = _st.TransparentBackground;
        for (int i = 0; i < px; i++)
        {
            if (ahead != null) inv = ahead(i) ? invAhead : n > 0 ? 1f / n : 0f;
            float a = acc[4 * i + 3];
            // Shadow catcher: the backdrop is transparent except where the model shadows it. Shadow = 1 -
            // lit-with-model / lit-without-model, added to the alpha of the backdrop samples.
            if (cat != null && cat[3 * i + 2] > 0)
            {
                float shadow = cat[3 * i + 1] > 0 ? Math.Clamp(1f - cat[3 * i] / cat[3 * i + 1], 0f, 1f) : 0f;
                a += cat[3 * i + 2] * shadow;
            }
            rgba[4 * i] = acc[4 * i] * inv; rgba[4 * i + 1] = acc[4 * i + 1] * inv; rgba[4 * i + 2] = acc[4 * i + 2] * inv;
            rgba[4 * i + 3] = transparent ? a * inv : 1f;
        }

        if (denoise && _aov != null) DenoisePixels(rgba, n);

        var img = new Image(_w, _h);
        var dst = img.Pixels;
        for (int i = 0; i < px; i++)
        {
            float r = rgba[4 * i], g = rgba[4 * i + 1], b = rgba[4 * i + 2], a = rgba[4 * i + 3];
            // The film holds premultiplied colour; the output image has straight (unpremultiplied) alpha.
            if (transparent)
            {
                a = Math.Clamp(a, 0f, 1f);
                if (a > 1e-4f) { float k = 1f / a; r *= k; g *= k; b *= k; } else { r = g = b = 0; }
            }
            else a = 1f;
            if (!float.IsFinite(r)) r = 0; if (!float.IsFinite(g)) g = 0; if (!float.IsFinite(b)) b = 0;
            dst[4 * i] = MathF.Max(0, r); dst[4 * i + 1] = MathF.Max(0, g); dst[4 * i + 2] = MathF.Max(0, b); dst[4 * i + 3] = a;
        }
        return img;
    }

    private void DenoisePixels(float[] rgba, int n)
    {
        int px = _w * _h;
        var aov = _aov!; var lum = _lum!;
        var g = new DenoiseGuide
        {
            Width = _w, Height = _h,
            Normal = new float[px * 3], Albedo = new float[px * 3], Position = new float[px * 3],
            Coverage = new float[px], Variance = new float[px],
            CameraPos = _scene!.Camera.Pos, Camera = _scene.Camera,
        };
        float inv = 1f / n;
        for (int i = 0; i < px; i++)
        {
            int b = i * AovStride;
            float hits = aov[b + 9];
            g.Coverage[i] = hits * inv;
            for (int c = 0; c < 3; c++)
            {
                g.Normal[3 * i + c] = aov[b + c] * inv;
                g.Albedo[3 * i + c] = aov[b + 3 + c] * inv;
                // Position is averaged over the samples that hit something only, so background samples do not drag it
                // to 0.
                g.Position[3 * i + c] = hits > 0 ? aov[b + 6 + c] / hits : 0f;
            }
            if (n > 1)
            {
                // Unbiased sample variance of the luminance, divided by n: the variance of the pixel's mean, which is
                // what the denoiser needs to judge how noisy the current estimate is.
                float mean = lum[2 * i] * inv;
                float sampleVar = Math.Max(0f, (lum[2 * i + 1] - n * mean * mean) / (n - 1));
                g.Variance[i] = sampleVar * inv;
            }
        }
        if (n <= 1)
        {
            // no per-pixel statistics yet: use the spatial luminance variance of the 3x3 neighbourhood
            var l = new float[px];
            for (int i = 0; i < px; i++) l[i] = 0.2126f * rgba[4 * i] + 0.7152f * rgba[4 * i + 1] + 0.0722f * rgba[4 * i + 2];
            for (int y = 0; y < _h; y++)
                for (int x = 0; x < _w; x++)
                {
                    float s = 0, s2 = 0; int c = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            if ((uint)xx >= (uint)_w || (uint)yy >= (uint)_h) continue;
                            float v = l[yy * _w + xx]; s += v; s2 += v * v; c++;
                        }
                    float m = s / c;
                    g.Variance[y * _w + x] = Math.Max(0f, s2 / c - m * m);
                }
        }
        // Fewer à-trous iterations (a smaller footprint) once there are many samples and little noise left.
        Denoiser.Filter(rgba, g, n >= 256 ? 4 : 5, _threads);
    }
}
