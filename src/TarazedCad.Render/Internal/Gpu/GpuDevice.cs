using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using TarazedCad.Platform;
using TarazedCad.Platform.OpenGL;

namespace TarazedCad.Rendering;

/// <summary>A GPU render could not be set up or failed; the message says why (the tracer then uses the CPU).</summary>
internal sealed class GpuException : Exception
{
    public GpuException(string message) : base(message) { }
}

/// <summary>
/// The process's GPU compute device: a dedicated render thread that owns a hidden OpenGL 4.3+ core context
/// (<see cref="HeadlessGLContext"/>), so long compute work never runs on — or stalls — the UI thread and its context.
/// All GL calls of the GPU tracer run on this thread through <see cref="Invoke{T}"/>. The device is created on first
/// use; when that fails (no driver, no 4.3, no compute) the reason is kept and later renders use the CPU without
/// trying again. A GPU reset (Windows TDR) retires the device; the next render creates a fresh one.
/// </summary>
internal sealed class GpuDevice
{
    /// <summary>Environment variable that turns the GPU tracer off ("0", "off" or "cpu").</summary>
    public const string DisableVariable = "TARAZEDCAD_GPU";
    /// <summary>Storage buffers the path-tracing kernel binds (OpenGL 4.3 guarantees 8 per compute shader).</summary>
    public const int StorageBlocks = 8;

    private static readonly object s_lock = new();
    private static GpuDevice? s_shared;
    private static string? s_failure;

    /// <summary>Test hook: when set, <see cref="Acquire"/> reports this reason instead of creating a device.</summary>
    internal static string? SimulateUnavailable { get; set; }

    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private HeadlessGLContext? _context;
    private string? _initError;
    private uint _program;
    private string? _programError;
    private readonly Dictionary<string, int> _uniforms = new(StringComparer.Ordinal);

    /// <summary>The context's capabilities (renderer name, limits).</summary>
    public ComputeInfo Info { get; private set; } = null!;
    /// <summary>How the context was created (WGL hidden window, EGL surfaceless, …).</summary>
    public string ContextDescription { get; private set; } = "";
    /// <summary>The GPU's name as the driver reports it.</summary>
    public string Name => Info.Renderer;
    /// <summary>Set once the device hit a GPU reset or lost context; it must not be used again.</summary>
    public bool Lost { get; private set; }

    private GpuDevice()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "TarazedCad GPU render" };
        _thread.Start();
        _ready.Wait();
    }

    /// <summary>The shared device, created on first use; null with the reason when the GPU cannot be used.</summary>
    public static GpuDevice? Acquire(out string? reason)
    {
        if (SimulateUnavailable is { } sim) { reason = sim; return null; }
        var env = Environment.GetEnvironmentVariable(DisableVariable)?.Trim().ToLowerInvariant();
        if (env is "0" or "off" or "cpu" or "false") { reason = $"GPU disabled by {DisableVariable}={env}"; return null; }
        lock (s_lock)
        {
            if (s_shared is { Lost: false } d) { reason = null; return d; }
            if (s_shared is { Lost: true } lost)
            {
                lost._queue.CompleteAdding();     // its thread releases the dead context and ends
                s_shared = null;
            }
            if (s_failure != null) { reason = s_failure; return null; }
            var dev = new GpuDevice();
            if (dev._initError != null)
            {
                s_failure = dev._initError;
                dev._queue.CompleteAdding();
                reason = s_failure;
                return null;
            }
            s_shared = dev;
            reason = null;
            return dev;
        }
    }

    private void Run()
    {
        try
        {
            _context = HeadlessGLContext.Create(4, 3);
            var info = GL.LoadCompute(_context.GetProcAddress, out var why) ?? throw new GpuException(why ?? "no compute support");
            if (info.MaxStorageBlocks < StorageBlocks)
                throw new GpuException($"{info.Renderer} offers {info.MaxStorageBlocks} storage buffers per compute shader, the tracer needs {StorageBlocks}");
            Info = info;
            ContextDescription = _context.Description;
        }
        catch (Exception e) when (e is PlatformException or GLException or GpuException or DllNotFoundException or EntryPointNotFoundException)
        {
            _initError = "GPU unavailable: " + e.Message.TrimEnd('.');
            try { _context?.Dispose(); } catch (Exception) { }
            _context = null;
            _ready.Set();
            return;
        }
        _ready.Set();
        while (!_queue.IsCompleted)
        {
            try
            {
                if (_queue.TryTake(out var work, 50)) work();
                _context.ProcessMessages();
            }
            catch (InvalidOperationException) when (_queue.IsCompleted) { break; }
        }
        try { _context.Dispose(); } catch (Exception) { }
    }

    /// <summary>Runs <paramref name="work"/> on the render thread and returns its result (exceptions are rethrown here).</summary>
    public T Invoke<T>(Func<T> work)
    {
        if (Thread.CurrentThread == _thread) return work();
        T result = default!;
        ExceptionDispatchInfo? error = null;
        using var done = new ManualResetEventSlim();
        try
        {
            _queue.Add(() =>
            {
                try { result = work(); }
                catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
                finally { done.Set(); }
            });
        }
        catch (InvalidOperationException) { throw new GpuException("the GPU render thread has stopped"); }
        done.Wait();
        error?.Throw();
        return result;
    }

    /// <summary>Runs <paramref name="work"/> on the render thread.</summary>
    public void Invoke(Action work) => Invoke(() => { work(); return 0; });

    /// <summary>Queues <paramref name="work"/> on the render thread without waiting (resource release).</summary>
    public void Post(Action work)
    {
        try { _queue.Add(() => { try { work(); } catch (Exception) { } }); }
        catch (InvalidOperationException) { }
    }

    /// <summary>Handles the hidden window's pending messages (Windows) during long work. Render thread only.</summary>
    public void ProcessMessages() => _context?.ProcessMessages();

    /// <summary>Throws (and retires the device) when the driver reset the GPU or reports an error. Render thread only.</summary>
    public void CheckHealthy(string where)
    {
        int reset = GL.HasGetGraphicsResetStatus ? GL.GetGraphicsResetStatus() : GL.NO_ERROR;
        int err = GL.GetError();
        if (reset == GL.NO_ERROR && err == GL.NO_ERROR) return;
        while (GL.GetError() != GL.NO_ERROR) { }
        if (reset != GL.NO_ERROR || err == GL.CONTEXT_LOST)
        {
            Lost = true;
            throw new GpuException($"the GPU was reset by the driver during {where} (Windows TDR or a driver fault)");
        }
        throw new GpuException($"OpenGL error {GL.ErrorName(err)} during {where}");
    }

    // ------------------------------------------------------------------------------------------------ program

    /// <summary>The path-tracing compute program, compiled on first use (a failure is kept, not retried). Render thread only.</summary>
    public uint Program()
    {
        if (_program != 0) return _program;
        if (_programError != null) throw new GpuException(_programError);
        string source = ShaderSource();
        try
        {
            var cs = GL.CompileShader(GL.COMPUTE_SHADER, source, "PathTrace.comp");
            try { _program = GL.LinkProgram("PathTrace", cs); }
            finally { GL.DeleteShader(cs); }
        }
        catch (ShaderCompileException e)
        {
            Console.Error.WriteLine("GPU path tracer: " + e.Message);
            _programError = $"the path-tracing shader did not compile on {Name}: {FirstLine(e.Log)}";
            throw new GpuException(_programError);
        }
        CheckHealthy("shader compilation");
        return _program;
    }

    private uint _probeProgram, _probeResult;
    private long _verifiedBytes;

    /// <summary>
    /// Checks that the kernel can read and write the last element of storage buffer <paramref name="buffer"/> of
    /// <paramref name="bytes"/> bytes when it is larger than GL_MAX_SHADER_STORAGE_BLOCK_SIZE. The spec puts no size
    /// restriction on a storage-buffer binding (the limit applies to declared block sizes) and drivers address far more
    /// than they report (some report the 16 MB minimum), but a driver that clamped the range would render wrongly, so
    /// the first use of each size above the limit is verified: a tiny kernel reads the last element and overwrites it,
    /// and the result is compared on the CPU before the original value is restored. Render thread only.
    /// </summary>
    /// <exception cref="GpuException">The driver does not address the whole buffer.</exception>
    public void VerifyAddressable(uint buffer, long bytes)
    {
        if (bytes <= Info.MaxStorageBlockSize || bytes <= _verifiedBytes) return;
        if (_probeProgram == 0)
        {
            const string src = "#version 430 core\nlayout(local_size_x = 1) in;\n" +
                               "layout(std430, binding = 0) buffer Probe { uint data[]; };\n" +
                               "layout(std430, binding = 1) buffer Result { uint result[]; };\n" +
                               "uniform uint uIndex;\nvoid main() { result[0] = data[uIndex]; data[uIndex] = 0x5EEDF00Du; }\n";
            var cs = GL.CompileShader(GL.COMPUTE_SHADER, src, "Probe.comp");
            try { _probeProgram = GL.LinkProgram("Probe", cs); }
            finally { GL.DeleteShader(cs); }
            _probeResult = GL.GenBuffer();
            GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, _probeResult);
            GL.BufferData(GL.SHADER_STORAGE_BUFFER, 16, GL.DYNAMIC_COPY);
        }
        long last = bytes / 4 - 1;
        uint original = 0, seen = 0xFFFFFFFFu, written = 0;
        unsafe
        {
            GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, buffer);
            GL.GetBufferSubData(GL.SHADER_STORAGE_BUFFER, (nint)(last * 4), 4, &original);
            GL.UseProgram(_probeProgram);
            GL.Uniform1ui(GL.GetUniformLocation(_probeProgram, "uIndex"), (uint)last);
            GL.BindBufferBase(GL.SHADER_STORAGE_BUFFER, 0, buffer);
            GL.BindBufferBase(GL.SHADER_STORAGE_BUFFER, 1, _probeResult);
            GL.DispatchCompute(1, 1, 1);
            GL.MemoryBarrier(GL.BUFFER_UPDATE_BARRIER_BIT);
            GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, _probeResult);
            GL.GetBufferSubData(GL.SHADER_STORAGE_BUFFER, 0, 4, &seen);
            GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, buffer);
            GL.GetBufferSubData(GL.SHADER_STORAGE_BUFFER, (nint)(last * 4), 4, &written);
            GL.BufferSubData(GL.SHADER_STORAGE_BUFFER, (nint)(last * 4), new ReadOnlySpan<uint>(in original));
            GL.BindBuffer(GL.SHADER_STORAGE_BUFFER, 0);
        }
        CheckHealthy("buffer size check");
        if (seen != original || written != 0x5EEDF00Du)
            throw new GpuException($"{Name} does not address storage buffers of {bytes >> 20} MB (it reports {Info.MaxStorageBlockSize >> 20} MB)");
        _verifiedBytes = bytes;
    }

    /// <summary>Location of a uniform of <see cref="Program"/> (-1 when the compiler removed it).</summary>
    public int Uniform(string name)
    {
        if (!_uniforms.TryGetValue(name, out var loc)) _uniforms[name] = loc = GL.GetUniformLocation(_program, name);
        return loc;
    }

    private static string FirstLine(string log)
    {
        foreach (var l in log.Split('\n')) if (l.Trim().Length > 0) return l.Trim();
        return "no log";
    }

    /// <summary>The kernel source with the Sobol direction table filled in.</summary>
    internal static string ShaderSource()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("TarazedCad.Rendering.Gpu.PathTrace.comp")
                      ?? throw new GpuException("the path-tracing shader is missing from the assembly");
        using var r = new StreamReader(s, Encoding.UTF8);
        var text = r.ReadToEnd();
        var dir = new StringBuilder("const uint DIR1[32] = uint[32](");
        uint v = 1u << 31;
        for (int k = 0; k < 32; k++)
        {
            if (k > 0) { v ^= v >> 1; dir.Append(", "); }
            dir.Append("0x").Append(v.ToString("x8")).Append('u');
        }
        dir.Append(");");
        return text.Replace("//@DIR1@", dir.ToString(), StringComparison.Ordinal);
    }
}
