using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace TarazedCad.Platform.OpenGL;

/// <summary>
/// OpenGL bindings using unmanaged function pointers (no delegates, no marshalling). Call <see cref="Load"/> once a
/// context is current (<see cref="PlatformWindowFactory.Create"/> does this). Entry points are global, i.e. the
/// bindings assume all contexts in the process are compatible (same driver), as on every desktop platform in practice.
/// Raw entry points mirror the C API with the <c>gl</c> prefix dropped; tokens are <c>const int</c> with the
/// <c>GL_</c> prefix dropped. This part adds managed convenience overloads.
/// </summary>
public static unsafe partial class GL
{
    private static readonly HashSet<string> s_extensions = new(StringComparer.Ordinal);

    /// <summary>GL_INVALID_INDEX (0xFFFFFFFF): returned by glGetUniformBlockIndex &amp; friends for unknown names.</summary>
    public const uint INVALID_INDEX = 0xFFFFFFFFu;

    /// <summary>True once <see cref="Load"/> has succeeded.</summary>
    public static bool IsLoaded { get; private set; }
    /// <summary>Context version, e.g. (4, 5).</summary>
    public static (int Major, int Minor) Version { get; private set; }
    /// <summary>GL_RENDERER string of the loaded context.</summary>
    public static string Renderer { get; private set; } = string.Empty;
    /// <summary>GL_VENDOR string of the loaded context.</summary>
    public static string Vendor { get; private set; } = string.Empty;
    /// <summary>GL_VERSION string of the loaded context.</summary>
    public static string VersionString { get; private set; } = string.Empty;
    /// <summary>GL_SHADING_LANGUAGE_VERSION string of the loaded context.</summary>
    public static string GlslVersionString { get; private set; } = string.Empty;
    /// <summary>Optional entry points that could not be resolved (informational).</summary>
    public static IReadOnlyList<string> MissingOptional { get; private set; } = Array.Empty<string>();
    /// <summary>Supported extensions (GL_NUM_EXTENSIONS / glGetStringi).</summary>
    public static IReadOnlyCollection<string> Extensions => s_extensions;
    /// <summary>Largest anisotropic filtering level supported (1 when unsupported).</summary>
    public static float MaxAnisotropy { get; private set; } = 1f;

    /// <summary>When true, <see cref="CheckError"/> calls glGetError; when false it is a no-op (default: true in DEBUG builds).</summary>
    public static bool ErrorChecking { get; set; }
#if DEBUG
        = true;
#endif

    /// <summary>
    /// Resolves every entry point via <paramref name="getProc"/> (e.g. glfwGetProcAddress / wglGetProcAddress with an
    /// opengl32 fallback). Requires a current context of version 3.3 or newer.
    /// </summary>
    /// <exception cref="GLException">When required (3.3 core) entry points are missing or the context is older than 3.3.</exception>
    public static void Load(Func<string, IntPtr> getProc)
    {
        ArgumentNullException.ThrowIfNull(getProc);
        var missing = new List<string>();
        var missingOpt = new List<string>();
        LoadEntryPoints(getProc, missing, missingOpt);
        if (missing.Count > 0)
            throw new GLException($"OpenGL 3.3 core entry points missing ({missing.Count}): {string.Join(", ", missing.Take(12))}{(missing.Count > 12 ? ", ..." : "")}");

        GetIntegerv(MAJOR_VERSION, out var major);
        GetIntegerv(MINOR_VERSION, out var minor);
        Version = (major, minor);
        Renderer = GetString(RENDERER);
        Vendor = GetString(VENDOR);
        VersionString = GetString(VERSION);
        GlslVersionString = GetString(SHADING_LANGUAGE_VERSION);
        if (major < 3 || (major == 3 && minor < 3))
            throw new GLException($"OpenGL 3.3 core profile required, got {VersionString} ({Renderer}).");

        s_extensions.Clear();
        GetIntegerv(NUM_EXTENSIONS, out var n);
        for (uint i = 0; i < (uint)n; i++)
        {
            var p = GetStringiPtr(EXTENSIONS, i);
            if (p != null) s_extensions.Add(Marshal.PtrToStringUTF8((IntPtr)p) ?? string.Empty);
        }

        // Many loaders (GLX in particular) return non-null stubs for any name, so gate optional entry points on
        // the context version or the matching extension.
        bool At(int maj, int min) => major > maj || (major == maj && minor >= min);
        if (!(At(4, 3) || HasExtension("GL_KHR_debug")))
        {
            _glDebugMessageControl = null; _glDebugMessageInsert = null; _glDebugMessageCallback = null;
            _glGetDebugMessageLog = null; _glPushDebugGroup = null; _glPopDebugGroup = null; _glObjectLabel = null;
        }
        if (!(At(4, 5) || HasExtension("GL_ARB_clip_control"))) _glClipControl = null;
        if (!(At(4, 2) || HasExtension("GL_ARB_texture_storage"))) _glTexStorage2D = null;
        if (!(At(4, 3) || HasExtension("GL_ARB_texture_storage_multisample"))) _glTexStorage2DMultisample = null;
        if (!(At(4, 4) || HasExtension("GL_ARB_clear_texture"))) _glClearTexImage = null;
        // A compute context loaded through LoadCompute keeps its memory barrier even if this context is older.
        if (!(At(4, 2) || HasExtension("GL_ARB_shader_image_load_store")) && s_compute == null) _glMemoryBarrier = null;

        MaxAnisotropy = 1f;
        if (At(4, 6) || HasExtension("GL_EXT_texture_filter_anisotropic") || HasExtension("GL_ARB_texture_filter_anisotropic"))
        {
            float a; GetFloatv(MAX_TEXTURE_MAX_ANISOTROPY, &a);
            MaxAnisotropy = Math.Max(1f, a);
        }
        while (GetError() != NO_ERROR) { /* clear errors raised by probing */ }
        MissingOptional = missingOpt.ToArray();
        IsLoaded = true;
    }

    private static readonly object s_computeLock = new();
    private static ComputeInfo? s_compute;

    /// <summary>
    /// Prepares the bindings for compute work on the context current on the calling thread (a hidden context owned by a
    /// render thread): runs <see cref="Load"/> first when no context has been loaded in the process yet, then resolves
    /// the compute entry points (dispatch, buffer clears, memory barrier, reset status) against this context, gated on
    /// its own version so a UI context of 3.3 neither disables nor enables them. The other entry points are shared with
    /// the UI context, as <see cref="Load"/> assumes for every context of the process (same driver). Returns null with
    /// the reason in <paramref name="unsupported"/> when the context cannot run OpenGL 4.3 compute shaders.
    /// </summary>
    /// <exception cref="GLException">When no context has been loaded and this one lacks the 3.3 core entry points.</exception>
    public static ComputeInfo? LoadCompute(Func<string, IntPtr> getProc, out string? unsupported)
    {
        ArgumentNullException.ThrowIfNull(getProc);
        lock (s_computeLock)
        {
            if (!IsLoaded) Load(getProc);
            int major = 0, minor = 0;
            _glGetIntegerv(MAJOR_VERSION, &major);
            _glGetIntegerv(MINOR_VERSION, &minor);
            string renderer = GetString(RENDERER), vendor = GetString(VENDOR), version = GetString(VERSION);
            while (GetError() != NO_ERROR) { }
            if (major < 4 || (major == 4 && minor < 3))
            {
                unsupported = $"OpenGL {major}.{minor} context ({renderer}); compute shaders need 4.3";
                return null;
            }
            var missing = new List<string>();
            LoadComputeEntryPoints(getProc, missing);
            if (_glMemoryBarrier == null) _glMemoryBarrier = (delegate* unmanaged<int, void>)Resolve(getProc, "glMemoryBarrier", missing);
            if (!(major > 4 || minor >= 5 || HasExtension("GL_KHR_robustness"))) _glGetGraphicsResetStatus = null;
            missing.Remove("glGetGraphicsResetStatus");
            if (_glDispatchCompute == null || _glMemoryBarrier == null || _glClearBufferData == null || _glClearBufferSubData == null)
            {
                unsupported = $"{renderer}: compute entry points missing ({string.Join(", ", missing)})";
                return null;
            }
            int Get(int pname) { int v = 0; _glGetIntegerv(pname, &v); return v; }
            int GetI(int pname, uint i) { int v = 0; _glGetIntegeri_v(pname, i, &v); return v; }
            int reset = 0;
            if (major > 4 || minor >= 5) reset = Get(RESET_NOTIFICATION_STRATEGY);
            long maxBlock = 0;
            _glGetInteger64v(MAX_SHADER_STORAGE_BLOCK_SIZE, &maxBlock);
            var info = new ComputeInfo(major, minor, renderer, vendor, version,
                maxBlock, Get(MAX_COMPUTE_SHADER_STORAGE_BLOCKS), Get(MAX_COMPUTE_WORK_GROUP_INVOCATIONS),
                GetI(MAX_COMPUTE_WORK_GROUP_COUNT, 0), GetI(MAX_COMPUTE_WORK_GROUP_COUNT, 1), reset == LOSE_CONTEXT_ON_RESET);
            while (GetError() != NO_ERROR) { }
            s_compute = info;
            unsupported = null;
            return info;
        }
    }

    /// <summary>True when the context advertises the named extension (e.g. "GL_KHR_debug").</summary>
    public static bool HasExtension(string name) => s_extensions.Contains(name);

    private static IntPtr Resolve(Func<string, IntPtr> getProc, string name, List<string> missing)
    {
        var p = getProc(name);
        // wglGetProcAddress documents 0 for failure, but some drivers return 1, 2, 3 or -1.
        if (p == IntPtr.Zero || p == 1 || p == 2 || p == 3 || p == -1)
        {
            missing.Add(name);
            return IntPtr.Zero;
        }
        return p;
    }

    // ---------------------------------------------------------------- strings & queries

    /// <summary>glGetString as a managed string ("" when null).</summary>
    public static string GetString(int name)
    {
        var p = GetStringPtr(name);
        return p == null ? string.Empty : Marshal.PtrToStringUTF8((IntPtr)p) ?? string.Empty;
    }

    /// <summary>glGetIntegerv for a single value.</summary>
    public static void GetIntegerv(int pname, out int value)
    {
        int v = 0;
        _glGetIntegerv(pname, &v);
        value = v;
    }

    /// <summary>glGetIntegerv returning a single value.</summary>
    public static int GetInteger(int pname)
    {
        int v = 0;
        _glGetIntegerv(pname, &v);
        return v;
    }

    /// <summary>glGetIntegerv into a span (e.g. GL_VIEWPORT, 4 values).</summary>
    public static void GetIntegerv(int pname, Span<int> values)
    {
        fixed (int* p = values) _glGetIntegerv(pname, p);
    }

    /// <summary>glGetFloatv returning a single value.</summary>
    public static float GetFloat(int pname)
    {
        float v = 0;
        _glGetFloatv(pname, &v);
        return v;
    }

    /// <summary>glGetBooleanv returning a single value.</summary>
    public static bool GetBoolean(int pname)
    {
        byte v = 0;
        _glGetBooleanv(pname, &v);
        return v != 0;
    }

    // ---------------------------------------------------------------- object creation

    /// <summary>Creates one buffer object.</summary>
    public static uint GenBuffer() { uint id; _glGenBuffers(1, &id); return id; }
    /// <summary>Deletes one buffer object (0 is ignored).</summary>
    public static void DeleteBuffer(uint id) { if (id != 0) _glDeleteBuffers(1, &id); }
    /// <summary>Creates one vertex array object.</summary>
    public static uint GenVertexArray() { uint id; _glGenVertexArrays(1, &id); return id; }
    /// <summary>Deletes one vertex array object (0 is ignored).</summary>
    public static void DeleteVertexArray(uint id) { if (id != 0) _glDeleteVertexArrays(1, &id); }
    /// <summary>Creates one texture object.</summary>
    public static uint GenTexture() { uint id; _glGenTextures(1, &id); return id; }
    /// <summary>Deletes one texture object (0 is ignored).</summary>
    public static void DeleteTexture(uint id) { if (id != 0) _glDeleteTextures(1, &id); }
    /// <summary>Creates one framebuffer object.</summary>
    public static uint GenFramebuffer() { uint id; _glGenFramebuffers(1, &id); return id; }
    /// <summary>Deletes one framebuffer object (0 is ignored).</summary>
    public static void DeleteFramebuffer(uint id) { if (id != 0) _glDeleteFramebuffers(1, &id); }
    /// <summary>Creates one renderbuffer object.</summary>
    public static uint GenRenderbuffer() { uint id; _glGenRenderbuffers(1, &id); return id; }
    /// <summary>Deletes one renderbuffer object (0 is ignored).</summary>
    public static void DeleteRenderbuffer(uint id) { if (id != 0) _glDeleteRenderbuffers(1, &id); }
    /// <summary>Creates one query object.</summary>
    public static uint GenQuery() { uint id; _glGenQueries(1, &id); return id; }
    /// <summary>Deletes one query object (0 is ignored).</summary>
    public static void DeleteQuery(uint id) { if (id != 0) _glDeleteQueries(1, &id); }

    // ---------------------------------------------------------------- buffers

    /// <summary>glBufferData from a span of unmanaged values.</summary>
    public static void BufferData<T>(int target, ReadOnlySpan<T> data, int usage) where T : unmanaged
    {
        fixed (T* p = data) _glBufferData(target, (nint)data.Length * sizeof(T), p, usage);
    }

    /// <summary>glBufferData allocating <paramref name="sizeBytes"/> bytes of uninitialised storage.</summary>
    public static void BufferData(int target, nint sizeBytes, int usage) => _glBufferData(target, sizeBytes, null, usage);

    /// <summary>glBufferSubData from a span of unmanaged values at a byte offset.</summary>
    public static void BufferSubData<T>(int target, nint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
    {
        fixed (T* p = data) _glBufferSubData(target, offsetBytes, (nint)data.Length * sizeof(T), p);
    }

    /// <summary>glVertexAttribPointer with a byte offset into the bound ARRAY_BUFFER.</summary>
    public static void VertexAttribPointer(uint index, int size, int type, bool normalized, int stride, int offsetBytes) =>
        _glVertexAttribPointer(index, size, type, normalized ? (byte)1 : (byte)0, stride, (void*)offsetBytes);

    /// <summary>glVertexAttribIPointer with a byte offset into the bound ARRAY_BUFFER.</summary>
    public static void VertexAttribIPointer(uint index, int size, int type, int stride, int offsetBytes) =>
        _glVertexAttribIPointer(index, size, type, stride, (void*)offsetBytes);

    /// <summary>glDrawElements with a byte offset into the bound ELEMENT_ARRAY_BUFFER.</summary>
    public static void DrawElements(int mode, int count, int type, int offsetBytes) =>
        _glDrawElements(mode, count, type, (void*)offsetBytes);

    /// <summary>glDrawElementsInstanced with a byte offset into the bound ELEMENT_ARRAY_BUFFER.</summary>
    public static void DrawElementsInstanced(int mode, int count, int type, int offsetBytes, int instanceCount) =>
        _glDrawElementsInstanced(mode, count, type, (void*)offsetBytes, instanceCount);

    /// <summary>glDrawElementsBaseVertex with a byte offset into the bound ELEMENT_ARRAY_BUFFER.</summary>
    public static void DrawElementsBaseVertex(int mode, int count, int type, int offsetBytes, int baseVertex) =>
        _glDrawElementsBaseVertex(mode, count, type, (void*)offsetBytes, baseVertex);

    /// <summary>glDrawElementsInstancedBaseVertex with a byte offset into the bound ELEMENT_ARRAY_BUFFER.</summary>
    public static void DrawElementsInstancedBaseVertex(int mode, int count, int type, int offsetBytes, int instanceCount, int baseVertex) =>
        _glDrawElementsInstancedBaseVertex(mode, count, type, (void*)offsetBytes, instanceCount, baseVertex);

    // ---------------------------------------------------------------- textures & pixels

    /// <summary>glTexImage2D from a span (pass an empty span to allocate without data).</summary>
    public static void TexImage2D<T>(int target, int level, int internalFormat, int width, int height, int format, int type, ReadOnlySpan<T> pixels) where T : unmanaged
    {
        fixed (T* p = pixels) _glTexImage2D(target, level, internalFormat, width, height, 0, format, type, pixels.IsEmpty ? null : p);
    }

    /// <summary>glTexSubImage2D from a span.</summary>
    public static void TexSubImage2D<T>(int target, int level, int x, int y, int width, int height, int format, int type, ReadOnlySpan<T> pixels) where T : unmanaged
    {
        fixed (T* p = pixels) _glTexSubImage2D(target, level, x, y, width, height, format, type, p);
    }

    /// <summary>glReadPixels into a span (caller sizes it; mind GL_PACK_ALIGNMENT).</summary>
    public static void ReadPixels<T>(int x, int y, int width, int height, int format, int type, Span<T> pixels) where T : unmanaged
    {
        fixed (T* p = pixels) _glReadPixels(x, y, width, height, format, type, p);
    }

    /// <summary>glDrawBuffers from a span of attachment tokens.</summary>
    public static void DrawBuffers(ReadOnlySpan<int> buffers)
    {
        fixed (int* p = buffers) _glDrawBuffers(buffers.Length, p);
    }

    // ---------------------------------------------------------------- uniforms

    /// <summary>glUniformMatrix4fv for one column-major matrix (e.g. <c>Mat4d.ToColumnMajorFloat()</c>).</summary>
    public static void UniformMatrix4(int location, ReadOnlySpan<float> columnMajor16, bool transpose = false)
    {
        if (columnMajor16.Length < 16) throw new ArgumentException("Expected 16 floats.", nameof(columnMajor16));
        fixed (float* p = columnMajor16) _glUniformMatrix4fv(location, 1, transpose ? (byte)1 : (byte)0, p);
    }

    /// <summary>glUniformMatrix3fv for one column-major 3x3 matrix.</summary>
    public static void UniformMatrix3(int location, ReadOnlySpan<float> columnMajor9, bool transpose = false)
    {
        if (columnMajor9.Length < 9) throw new ArgumentException("Expected 9 floats.", nameof(columnMajor9));
        fixed (float* p = columnMajor9) _glUniformMatrix3fv(location, 1, transpose ? (byte)1 : (byte)0, p);
    }

    /// <summary>glUniform1iv.</summary>
    public static void Uniform1(int location, ReadOnlySpan<int> values) { fixed (int* p = values) _glUniform1iv(location, values.Length, p); }
    /// <summary>glUniform1fv.</summary>
    public static void Uniform1(int location, ReadOnlySpan<float> values) { fixed (float* p = values) _glUniform1fv(location, values.Length, p); }
    /// <summary>glUniform3fv; <paramref name="values"/> holds count*3 floats.</summary>
    public static void Uniform3(int location, ReadOnlySpan<float> values) { fixed (float* p = values) _glUniform3fv(location, values.Length / 3, p); }
    /// <summary>glUniform4fv; <paramref name="values"/> holds count*4 floats.</summary>
    public static void Uniform4(int location, ReadOnlySpan<float> values) { fixed (float* p = values) _glUniform4fv(location, values.Length / 4, p); }

    /// <summary>glGetUniformLocation by name.</summary>
    public static int GetUniformLocation(uint program, string name)
    {
        var bytes = NullTerminated(name);
        fixed (byte* p = bytes) return _glGetUniformLocation(program, p);
    }

    /// <summary>glGetUniformBlockIndex by name (GL.INVALID_INDEX when absent).</summary>
    public static uint GetUniformBlockIndex(uint program, string name)
    {
        var bytes = NullTerminated(name);
        fixed (byte* p = bytes) return _glGetUniformBlockIndex(program, p);
    }

    /// <summary>glGetAttribLocation by name.</summary>
    public static int GetAttribLocation(uint program, string name)
    {
        var bytes = NullTerminated(name);
        fixed (byte* p = bytes) return _glGetAttribLocation(program, p);
    }

    /// <summary>glBindAttribLocation by name (call before linking).</summary>
    public static void BindAttribLocation(uint program, uint index, string name)
    {
        var bytes = NullTerminated(name);
        fixed (byte* p = bytes) _glBindAttribLocation(program, index, p);
    }

    /// <summary>glBindFragDataLocation by name (call before linking).</summary>
    public static void BindFragDataLocation(uint program, uint color, string name)
    {
        var bytes = NullTerminated(name);
        fixed (byte* p = bytes) _glBindFragDataLocation(program, color, p);
    }

    // ---------------------------------------------------------------- shaders

    /// <summary>glShaderSource with a single managed string.</summary>
    public static void ShaderSource(uint shader, string source)
    {
        var bytes = Encoding.UTF8.GetBytes(source);
        fixed (byte* p = bytes)
        {
            byte* ptr = p;
            int len = bytes.Length;
            _glShaderSource(shader, 1, &ptr, &len);
        }
    }

    /// <summary>Returns the shader info log.</summary>
    public static string GetShaderInfoLog(uint shader)
    {
        int len = 0;
        _glGetShaderiv(shader, INFO_LOG_LENGTH, &len);
        if (len <= 1) return string.Empty;
        var buf = new byte[len];
        fixed (byte* p = buf) _glGetShaderInfoLog(shader, len, &len, p);
        return Encoding.UTF8.GetString(buf, 0, Math.Max(0, Math.Min(len, buf.Length))).TrimEnd('\0', '\n', '\r', ' ');
    }

    /// <summary>Returns the program info log.</summary>
    public static string GetProgramInfoLog(uint program)
    {
        int len = 0;
        _glGetProgramiv(program, INFO_LOG_LENGTH, &len);
        if (len <= 1) return string.Empty;
        var buf = new byte[len];
        fixed (byte* p = buf) _glGetProgramInfoLog(program, len, &len, p);
        return Encoding.UTF8.GetString(buf, 0, Math.Max(0, Math.Min(len, buf.Length))).TrimEnd('\0', '\n', '\r', ' ');
    }

    /// <summary>glGetShaderiv for a single value.</summary>
    public static int GetShader(uint shader, int pname) { int v = 0; _glGetShaderiv(shader, pname, &v); return v; }
    /// <summary>glGetProgramiv for a single value.</summary>
    public static int GetProgram(uint program, int pname) { int v = 0; _glGetProgramiv(program, pname, &v); return v; }

    /// <summary>
    /// Creates and compiles a shader. On failure deletes it and throws <see cref="ShaderCompileException"/> whose
    /// message contains the driver log and the offending source lines with line numbers.
    /// </summary>
    public static uint CompileShader(int type, string source, string? debugName = null)
    {
        var shader = CreateShader(type);
        if (shader == 0) throw new GLException($"glCreateShader failed (error 0x{GetError():X}).");
        ShaderSource(shader, source);
        _glCompileShader(shader);
        if (GetShader(shader, COMPILE_STATUS) == 0)
        {
            var log = GetShaderInfoLog(shader);
            DeleteShader(shader);
            var stage = type switch { VERTEX_SHADER => "vertex", FRAGMENT_SHADER => "fragment", GEOMETRY_SHADER => "geometry", _ => $"0x{type:X}" };
            throw new ShaderCompileException($"{debugName ?? "shader"} ({stage}) failed to compile:\n{log}\n{AnnotateSource(source, log)}", log, source);
        }
        return shader;
    }

    /// <summary>Links a program from compiled shaders; throws <see cref="ShaderCompileException"/> with the link log on failure.</summary>
    public static uint LinkProgram(string? debugName, params uint[] shaders)
    {
        var program = CreateProgram();
        foreach (var s in shaders) AttachShader(program, s);
        _glLinkProgram(program);
        foreach (var s in shaders) DetachShader(program, s);
        if (GetProgram(program, LINK_STATUS) == 0)
        {
            var log = GetProgramInfoLog(program);
            DeleteProgram(program);
            throw new ShaderCompileException($"{debugName ?? "program"} failed to link:\n{log}", log, string.Empty);
        }
        return program;
    }

    private static readonly Regex s_lineRefs = new(@"(?:^|\s|ERROR:\s*)\d+[:(](\d+)[):]", RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>
    /// Returns the source with line numbers, marking lines referenced by the compiler log (Mesa "0:12(5)", NVIDIA
    /// "0(12)", AMD/Intel "ERROR: 0:12:") with "&gt;&gt;". Only a window around the referenced lines is printed.
    /// </summary>
    public static string AnnotateSource(string source, string log)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        var bad = new HashSet<int>();
        foreach (Match m in s_lineRefs.Matches(log))
            if (int.TryParse(m.Groups[1].Value, out var ln)) bad.Add(ln);
        var sb = new StringBuilder();
        for (int i = 0; i < lines.Length; i++)
        {
            int ln = i + 1;
            bool near = bad.Count == 0 || bad.Any(b => Math.Abs(b - ln) <= 2);
            if (!near) continue;
            sb.Append(bad.Contains(ln) ? ">>" : "  ").Append(ln.ToString().PadLeft(4)).Append(": ").AppendLine(lines[i]);
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- errors & debug output

    /// <summary>Name of a GL error code.</summary>
    public static string ErrorName(int error) => error switch
    {
        NO_ERROR => "GL_NO_ERROR",
        INVALID_ENUM => "GL_INVALID_ENUM",
        INVALID_VALUE => "GL_INVALID_VALUE",
        INVALID_OPERATION => "GL_INVALID_OPERATION",
        INVALID_FRAMEBUFFER_OPERATION => "GL_INVALID_FRAMEBUFFER_OPERATION",
        OUT_OF_MEMORY => "GL_OUT_OF_MEMORY",
        STACK_UNDERFLOW => "GL_STACK_UNDERFLOW",
        STACK_OVERFLOW => "GL_STACK_OVERFLOW",
        _ => $"0x{error:X}",
    };

    /// <summary>
    /// Drains glGetError and throws <see cref="GLException"/> naming <paramref name="where"/> if any error was set.
    /// No-op unless <see cref="ErrorChecking"/> is enabled (glGetError stalls some drivers).
    /// </summary>
    public static void CheckError(string where)
    {
        if (!ErrorChecking || !IsLoaded) return;
        List<string>? errors = null;
        for (int guard = 0; guard < 16; guard++)
        {
            var e = GetError();
            if (e == NO_ERROR) break;
            (errors ??= new()).Add(ErrorName(e));
        }
        if (errors != null) throw new GLException($"OpenGL error at {where}: {string.Join(", ", errors)}");
    }

    private static Action<string>? s_debugSink;

    /// <summary>
    /// Routes KHR_debug messages (medium/high severity by default) to <paramref name="sink"/>. Returns false when the
    /// context has no debug output support. Pass null to disable.
    /// </summary>
    public static bool EnableDebugOutput(Action<string>? sink, bool includeLowSeverity = false)
    {
        if (!HasDebugMessageCallback) return false;
        s_debugSink = sink;
        if (sink == null)
        {
            Disable(DEBUG_OUTPUT);
            DebugMessageCallback(0, null);
            return true;
        }
        Enable(DEBUG_OUTPUT);
        Enable(DEBUG_OUTPUT_SYNCHRONOUS);
        DebugMessageCallback((nint)(delegate* unmanaged<int, int, uint, int, int, byte*, void*, void>)&OnDebugMessage, null);
        if (HasDebugMessageControl)
        {
            DebugMessageControl(DONT_CARE, DONT_CARE, DONT_CARE, 0, null, true);
            if (!includeLowSeverity)
            {
                DebugMessageControl(DONT_CARE, DONT_CARE, DEBUG_SEVERITY_LOW, 0, null, false);
                DebugMessageControl(DONT_CARE, DONT_CARE, DEBUG_SEVERITY_NOTIFICATION, 0, null, false);
            }
        }
        return true;
    }

    [UnmanagedCallersOnly]
    private static void OnDebugMessage(int source, int type, uint id, int severity, int length, byte* message, void* user)
    {
        try
        {
            var text = length > 0 ? Encoding.UTF8.GetString(message, length) : Marshal.PtrToStringUTF8((IntPtr)message) ?? string.Empty;
            var sev = severity switch { DEBUG_SEVERITY_HIGH => "high", DEBUG_SEVERITY_MEDIUM => "medium", DEBUG_SEVERITY_LOW => "low", _ => "note" };
            s_debugSink?.Invoke($"[GL {sev} 0x{id:X}] {text}");
        }
        catch
        {
            // Exceptions must never unwind into the driver.
        }
    }

    internal static byte[] NullTerminated(string s)
    {
        var n = Encoding.UTF8.GetByteCount(s);
        var b = new byte[n + 1];
        Encoding.UTF8.GetBytes(s, 0, s.Length, b, 0);
        return b;
    }
}

/// <summary>An OpenGL error or missing capability.</summary>
public class GLException : Exception
{
    /// <summary>Creates the exception.</summary>
    public GLException(string message) : base(message) { }
}

/// <summary>A GLSL compile or link failure. <see cref="Exception.Message"/> includes the log and annotated source.</summary>
public sealed class ShaderCompileException : GLException
{
    /// <summary>The raw driver info log.</summary>
    public string Log { get; }
    /// <summary>The GLSL source that failed (empty for link errors).</summary>
    public string ShaderSource { get; }
    /// <summary>Creates the exception.</summary>
    public ShaderCompileException(string message, string log, string source) : base(message) { Log = log; ShaderSource = source; }
}

/// <summary>What the compute context loaded by <see cref="GL.LoadCompute"/> offers.</summary>
/// <param name="Major">Context major version.</param>
/// <param name="Minor">Context minor version.</param>
/// <param name="Renderer">GL_RENDERER (the GPU's name).</param>
/// <param name="Vendor">GL_VENDOR.</param>
/// <param name="Version">GL_VERSION.</param>
/// <param name="MaxStorageBlockSize">GL_MAX_SHADER_STORAGE_BLOCK_SIZE in bytes (the largest buffer one shader block may address).</param>
/// <param name="MaxStorageBlocks">GL_MAX_COMPUTE_SHADER_STORAGE_BLOCKS.</param>
/// <param name="MaxWorkGroupInvocations">GL_MAX_COMPUTE_WORK_GROUP_INVOCATIONS.</param>
/// <param name="MaxGroupsX">GL_MAX_COMPUTE_WORK_GROUP_COUNT along x.</param>
/// <param name="MaxGroupsY">GL_MAX_COMPUTE_WORK_GROUP_COUNT along y.</param>
/// <param name="LosesContextOnReset">The context reports GPU resets (driver watchdog) through glGetGraphicsResetStatus.</param>
public sealed record ComputeInfo(int Major, int Minor, string Renderer, string Vendor, string Version, long MaxStorageBlockSize,
    int MaxStorageBlocks, int MaxWorkGroupInvocations, int MaxGroupsX, int MaxGroupsY, bool LosesContextOnReset);
