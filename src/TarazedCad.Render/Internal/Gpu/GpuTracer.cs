using System.Diagnostics;
using System.Numerics;
using TarazedCad.Platform.OpenGL;

namespace TarazedCad.Rendering;

/// <summary>
/// Path traces a <see cref="PreparedScene"/> on a <see cref="GpuDevice"/> with the compute port of
/// <see cref="PathIntegrator"/>. The film (radiance, alpha, denoiser features, luminance moments, shadow-catcher sums)
/// accumulates on the GPU in the CPU tracer's layout and is read back after every pass into the CPU's arrays, so the
/// <see cref="PathTracer"/> resolves, denoises and reports it exactly as it does its own.
/// <para>
/// A pass is split into dispatches that each take about <see cref="TargetDispatchSeconds"/>: far below the Windows GPU
/// watchdog (TDR, 2 s), and short enough that cancelling takes effect within a fraction of a second. A dispatch covers
/// every <c>stride</c>-th row of 8×8 tiles (interleaved over the whole image) for a few samples, so its cost is a fair
/// sample of the image's average and the next dispatch can be sized from it: a dispatch never lands entirely on the
/// model after being sized on empty sky. The first sweep goes one tile row at a time to measure the cost. The estimate
/// follows any slower dispatch at once (a busy or down-clocked GPU) and relaxes only gradually, so it errs toward
/// smaller dispatches.
/// </para>
/// <para>
/// The kernel's threads are persistent: a dispatch's pixels are work items handed out by a counter, and a thread whose
/// path ends starts its next sample or pixel while the rest of its wave goes on (path regeneration). Half as many
/// threads as items are launched — more than any GPU keeps resident, so it is always full; the surplus finds the
/// counter exhausted and exits at once.
/// </para>
/// </summary>
internal sealed unsafe class GpuTracer : IDisposable
{
    /// <summary>Wall-clock target of one dispatch.</summary>
    public const double TargetDispatchSeconds = 0.05;
    /// <summary>Tile edge in pixels (a dispatch covers whole rows of tiles).</summary>
    private const int Tile = 8;
    /// <summary>Threads per work group (the kernel's local size).</summary>
    private const int GroupSize = 64;

    private readonly GpuDevice _dev;
    private readonly GpuScene _scene;
    private readonly int _w, _h;
    private readonly uint _seed;
    private readonly bool _denoise, _catcher;
    private readonly long _filmFloats;
    private readonly int _aovOff, _lumOff, _catchOff;
    private uint _geo, _nodes, _attr, _sf, _si, _tx, _film, _count;
    private double _cost;               // estimated GPU seconds per pixel·sample: rises at once, decays slowly
    private bool _disposed;

    /// <summary>Total bytes of GPU memory the scene and film occupy.</summary>
    public long Bytes { get; }
    /// <summary>Dispatches issued so far.</summary>
    public int Dispatches { get; private set; }
    /// <summary>Wall-clock time of the longest dispatch so far (it must stay far below the 2 s Windows watchdog).</summary>
    public double LongestDispatchSeconds { get; private set; }

    /// <summary>Lays out and uploads the scene. Throws <see cref="GpuException"/> when it does not fit the device.</summary>
    public GpuTracer(GpuDevice dev, PreparedScene ps, RenderSettings st, bool shadowCatcher, uint seed)
    {
        _dev = dev;
        _w = st.Width; _h = st.Height; _seed = seed;
        _denoise = st.Denoise;
        _catcher = shadowCatcher && st.TransparentBackground;
        _scene = GpuScene.Build(ps, st, shadowCatcher);
        _scene.SetCamera(ps.Camera);
        long px = (long)_w * _h;
        _aovOff = (int)Math.Min(int.MaxValue, 4 * px);
        _lumOff = (int)Math.Min(int.MaxValue, _aovOff + (_denoise ? 10 * px : 0));
        _catchOff = (int)Math.Min(int.MaxValue, _lumOff + (_denoise ? 2 * px : 0));
        _filmFloats = _catchOff + (_catcher ? 3 * px : 0);
        // Float indices are 32-bit and drivers address storage buffers with 32-bit byte offsets: 2 GB per buffer at most.
        long largest = Math.Max(_scene.LargestBufferBytes, _filmFloats * 4);
        if (largest > int.MaxValue)
            throw new GpuException($"the scene needs a {largest >> 20} MB GPU buffer (2048 MB at most)");
        Bytes = ((long)_scene.Geo.Length + _scene.Nodes.Length + _scene.Attr.Length + _scene.SceneF.Count + _scene.SceneI.Count + _scene.TexelCount + _filmFloats) * 4;
        dev.Invoke(Upload);
    }

    private void Upload()
    {
        _dev.Program();
        try { UploadBuffers(); }
        catch
        {
            DeleteBuffers();
            throw;
        }
    }

    private void UploadBuffers()
    {
        _geo = Buffer<float>(_scene.Geo);
        _nodes = Buffer<float>(_scene.Nodes);
        _attr = Buffer<float>(_scene.Attr);
        _sf = Buffer<float>(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_scene.SceneF));
        _si = Buffer<int>(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_scene.SceneI));
        _tx = GL.GenBuffer();
        GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, _tx);
        GL.BufferData(GL.SHADER_STORAGE_BUFFER, (nint)(_scene.TexelCount * 4), GL.STATIC_DRAW);
        foreach (var (rgba, bytes, start) in _scene.TexelSources)
            GL.BufferSubData(GL.SHADER_STORAGE_BUFFER, (nint)((long)start * 4), new ReadOnlySpan<byte>(rgba, 0, bytes));
        _film = GL.GenBuffer();
        GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, _film);
        GL.BufferData(GL.SHADER_STORAGE_BUFFER, (nint)(Math.Max(1, _filmFloats) * 4), GL.DYNAMIC_COPY);
        _count = Buffer<uint>(new uint[4]);
        GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, 0);
        _dev.CheckHealthy("scene upload");
        _dev.VerifyAddressable(_geo, (long)_scene.Geo.Length * 4);
        _dev.VerifyAddressable(_nodes, (long)_scene.Nodes.Length * 4);
        _dev.VerifyAddressable(_attr, (long)_scene.Attr.Length * 4);
        _dev.VerifyAddressable(_sf, (long)_scene.SceneF.Count * 4);
        _dev.VerifyAddressable(_si, (long)_scene.SceneI.Count * 4);
        _dev.VerifyAddressable(_tx, _scene.TexelCount * 4);
        _dev.VerifyAddressable(_film, Math.Max(1, _filmFloats) * 4);
        ClearFilmOnDevice();
    }

    private static uint Buffer<T>(ReadOnlySpan<T> data) where T : unmanaged
    {
        var b = GL.GenBuffer();
        GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, b);
        GL.BufferData(GL.SHADER_STORAGE_BUFFER, data, GL.STATIC_DRAW);
        return b;
    }

    /// <summary>Zeroes the film (start of a render).</summary>
    public void ClearFilm() => _dev.Invoke(ClearFilmOnDevice);

    private void ClearFilmOnDevice()
    {
        GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, _film);
        GL.ClearBufferData(GL.SHADER_STORAGE_BUFFER, GL.R32F, GL.RED, GL.FLOAT, null);
        GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, 0);
        _dev.CheckHealthy("film clear");
    }

    /// <summary>
    /// Adds samples <paramref name="sampleStart"/> … +<paramref name="count"/> of every pixel to the film, then copies
    /// the film into the CPU arrays (which keep their previous contents if the pass is cancelled or fails); with
    /// <paramref name="acc"/> null the film stays on the GPU (Auto's timing race, see <see cref="ReadBack"/>). Returns
    /// the rays traced.
    /// </summary>
    public long RunPass(int sampleStart, int count, CancellationToken ct, float[]? acc, float[]? aov, float[]? lum, float[]? cat)
    {
        return _dev.Invoke(() =>
        {
            if (_disposed) throw new ObjectDisposedException(nameof(GpuTracer));
            long rays = 0;
            var prog = _dev.Program();
            GL.UseProgram(prog);
            SetSceneUniforms();
            GL.BindBufferBase(GL.SHADER_STORAGE_BUFFER, 0, _geo);
            GL.BindBufferBase(GL.SHADER_STORAGE_BUFFER, 1, _attr);
            GL.BindBufferBase(GL.SHADER_STORAGE_BUFFER, 2, _sf);
            GL.BindBufferBase(GL.SHADER_STORAGE_BUFFER, 3, _si);
            GL.BindBufferBase(GL.SHADER_STORAGE_BUFFER, 4, _tx);
            GL.BindBufferBase(GL.SHADER_STORAGE_BUFFER, 5, _film);
            GL.BindBufferBase(GL.SHADER_STORAGE_BUFFER, 6, _count);
            GL.BindBufferBase(GL.SHADER_STORAGE_BUFFER, 7, _nodes);
            int tileRows = (_h + Tile - 1) / Tile, tilesX = (_w + Tile - 1) / Tile;
            double perSample = (double)_w * _h;
            int done = 0;
            var clock = new Stopwatch();
            GL.Uniform1i(_dev.Uniform("uHeight"), _h);
            GL.Uniform1i(_dev.Uniform("uTilesX"), tilesX);
            while (done < count)
            {
                // One sweep adds `samples` samples to every pixel in `stride` dispatches of interleaved tile rows.
                int samples = 1, stride = tileRows;
                if (_cost > 0)
                {
                    double perDispatch = TargetDispatchSeconds / _cost;
                    if (perDispatch >= perSample) { stride = 1; samples = (int)Math.Clamp(perDispatch / perSample, 1, count - done); }
                    else stride = (int)Math.Clamp(Math.Ceiling(perSample / perDispatch), 1, tileRows);
                }
                GL.Uniform1i(_dev.Uniform("uTileRowStride"), stride);
                GL.Uniform1i(_dev.Uniform("uSampleStart"), sampleStart + done);
                GL.Uniform1i(_dev.Uniform("uSampleCount"), samples);
                for (int offset = 0; offset < stride; offset++)
                {
                    if (ct.IsCancellationRequested) return rays;
                    int rowsHere = (tileRows - offset + stride - 1) / stride;
                    long items = (long)rowsHere * tilesX * Tile * Tile;
                    long groups = Math.Clamp((items / 2 + GroupSize - 1) / GroupSize, 1, _dev.Info.MaxGroupsX);
                    GL.Uniform1i(_dev.Uniform("uTileRowOffset"), offset);
                    GL.Uniform1i(_dev.Uniform("uItems"), (int)items);
                    clock.Restart();
                    GL.DispatchCompute((uint)groups, 1, 1);
                    GL.MemoryBarrier(GL.SHADER_STORAGE_BARRIER_BIT | GL.BUFFER_UPDATE_BARRIER_BIT);
                    rays += TakeRayCount();     // waits for the dispatch
                    double took = clock.Elapsed.TotalSeconds;
                    Dispatches++;
                    LongestDispatchSeconds = Math.Max(LongestDispatchSeconds, took);
                    double c = took / ((double)_w * Math.Min(_h - offset * Tile, rowsHere * Tile) * samples);
                    _cost = c > _cost ? c : 0.8 * _cost + 0.2 * c;
                    _dev.CheckHealthy("path tracing");
                    _dev.ProcessMessages();
                }
                done += samples;
            }
            if (acc != null) ReadFilm(acc, aov, lum, cat);
            return rays;
        });
    }

    /// <summary>Copies the film into the CPU arrays (after passes run without read-back).</summary>
    public void ReadBack(float[] acc, float[]? aov, float[]? lum, float[]? cat) => _dev.Invoke(() =>
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GpuTracer));
        ReadFilm(acc, aov, lum, cat);
    });

    /// <summary>The dispatch's ray count; zeroes it and the work-item counter for the next dispatch.</summary>
    private long TakeRayCount()
    {
        uint n = 0;
        GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, _count);
        GL.GetBufferSubData(GL.SHADER_STORAGE_BUFFER, 0, 4, &n);
        GL.ClearBufferSubData(GL.SHADER_STORAGE_BUFFER, GL.R32UI, 0, 8, GL.RED_INTEGER, GL.UNSIGNED_INT, null);
        GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, 0);
        return n;
    }

    private void ReadFilm(float[] acc, float[]? aov, float[]? lum, float[]? cat)
    {
        GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, _film);
        Read(0, acc);
        if (_denoise && aov != null && lum != null) { Read(_aovOff, aov); Read(_lumOff, lum); }
        if (_catcher && cat != null) Read(_catchOff, cat);
        GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, 0);
        _dev.CheckHealthy("film read-back");
    }

    private static void Read(long floatOffset, float[] dst)
    {
        fixed (float* p = dst) GL.GetBufferSubData(GL.SHADER_STORAGE_BUFFER, (nint)(floatOffset * 4), (nint)((long)dst.Length * 4), p);
    }

    private void SetSceneUniforms()
    {
        foreach (var (name, v) in _scene.Ints) GL.Uniform1i(_dev.Uniform(name), v);
        foreach (var (name, v) in _scene.Floats) GL.Uniform1f(_dev.Uniform(name), v);
        foreach (var (name, v) in _scene.Vec3s) GL.Uniform3f(_dev.Uniform(name), v.X, v.Y, v.Z);
        GL.Uniform1ui(_dev.Uniform("uSeed"), _seed);
        GL.Uniform1i(_dev.Uniform("uWidth"), _w);
        GL.Uniform1i(_dev.Uniform("uDenoise"), _denoise ? 1 : 0);
        GL.Uniform1i(_dev.Uniform("uFilmAov"), _aovOff);
        GL.Uniform1i(_dev.Uniform("uFilmLum"), _lumOff);
        GL.Uniform1i(_dev.Uniform("uFilmCatch"), _catchOff);
    }

    private void DeleteBuffers()
    {
        foreach (var b in new[] { _geo, _nodes, _attr, _sf, _si, _tx, _film, _count }) GL.DeleteBuffer(b);
        _geo = _nodes = _attr = _sf = _si = _tx = _film = _count = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _dev.Post(DeleteBuffers);
    }
}
