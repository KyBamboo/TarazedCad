using System.Numerics;
using System.Text;
using TarazedCad.Mathematics;
using TarazedCad.Platform.OpenGL;

namespace TarazedCad.Platform.Graphics;

/// <summary>
/// A linked GLSL program with a uniform-location cache and typed setters. Sources without a <c>#version</c> line get
/// <c>#version 330 core</c> prepended; optional <c>#define</c>s are inserted after the version line with a
/// <c>#line</c> directive so compiler messages keep the original line numbers.
/// </summary>
public sealed class ShaderProgram : IDisposable
{
    /// <summary>Default GLSL version line.</summary>
    public const string DefaultVersion = "#version 330 core";

    private readonly Dictionary<string, int> _locations = new(StringComparer.Ordinal);

    /// <summary>GL program name.</summary>
    public uint Handle { get; private set; }
    /// <summary>Debug name used in error messages.</summary>
    public string Name { get; }

    /// <summary>Compiles and links a vertex + fragment (+ optional geometry) program.</summary>
    /// <param name="vertexSource">Vertex shader source.</param>
    /// <param name="fragmentSource">Fragment shader source.</param>
    /// <param name="name">Debug name for errors.</param>
    /// <param name="defines">Optional preprocessor defines ("NAME" or "NAME VALUE").</param>
    /// <param name="geometrySource">Optional geometry shader source.</param>
    /// <param name="attributeLocations">Optional explicit attribute bindings applied before linking.</param>
    /// <exception cref="ShaderCompileException">On compile/link failure (message includes annotated source).</exception>
    public ShaderProgram(string vertexSource, string fragmentSource, string name = "shader", IEnumerable<string>? defines = null,
        string? geometrySource = null, IReadOnlyDictionary<string, uint>? attributeLocations = null)
    {
        Name = name;
        var defs = defines?.ToArray() ?? Array.Empty<string>();
        uint vs = 0, fs = 0, gs = 0;
        try
        {
            vs = GL.CompileShader(GL.VERTEX_SHADER, Preprocess(vertexSource, defs), name);
            fs = GL.CompileShader(GL.FRAGMENT_SHADER, Preprocess(fragmentSource, defs), name);
            if (geometrySource != null) gs = GL.CompileShader(GL.GEOMETRY_SHADER, Preprocess(geometrySource, defs), name);

            var program = GL.CreateProgram();
            GL.AttachShader(program, vs);
            GL.AttachShader(program, fs);
            if (gs != 0) GL.AttachShader(program, gs);
            if (attributeLocations != null)
                foreach (var (attr, loc) in attributeLocations) GL.BindAttribLocation(program, loc, attr);
            GL.LinkProgram(program);
            GL.DetachShader(program, vs);
            GL.DetachShader(program, fs);
            if (gs != 0) GL.DetachShader(program, gs);
            if (GL.GetProgram(program, GL.LINK_STATUS) == 0)
            {
                var log = GL.GetProgramInfoLog(program);
                GL.DeleteProgram(program);
                throw new ShaderCompileException($"{name} failed to link:\n{log}", log, string.Empty);
            }
            Handle = program;
        }
        finally
        {
            if (vs != 0) GL.DeleteShader(vs);
            if (fs != 0) GL.DeleteShader(fs);
            if (gs != 0) GL.DeleteShader(gs);
        }
    }

    /// <summary>
    /// Adds the version line (when absent) and defines while preserving source line numbers: the body is preceded by
    /// a <c>#line</c> directive (GLSL 3.30 semantics: the next line gets that number).
    /// </summary>
    public static string Preprocess(string source, IReadOnlyList<string> defines)
    {
        source = source.Replace("\r\n", "\n");
        string version = DefaultVersion;
        string body = source;
        int bodyFirstLine = 1;
        int leading = source.Length - source.TrimStart().Length;
        if (string.CompareOrdinal(source, leading, "#version", 0, 8) == 0)
        {
            int nl = source.IndexOf('\n', leading);
            version = nl < 0 ? source[leading..] : source[leading..nl];
            body = nl < 0 ? string.Empty : source[(nl + 1)..];
            bodyFirstLine = 2 + source.AsSpan(0, nl < 0 ? source.Length : nl).Count('\n');
        }
        var sb = new StringBuilder(source.Length + 64 + defines.Count * 32);
        sb.Append(version).Append('\n');
        foreach (var d in defines)
        {
            var parts = d.Split(new[] { ' ', '=' }, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            sb.Append("#define ").Append(parts[0]);
            if (parts.Length > 1) sb.Append(' ').Append(parts[1]);
            sb.Append('\n');
        }
        sb.Append("#line ").Append(bodyFirstLine).Append('\n');
        sb.Append(body);
        return sb.ToString();
    }

    /// <summary>Makes this program current (glUseProgram).</summary>
    public void Use() => GL.UseProgram(Handle);

    /// <summary>Cached uniform location (-1 when the uniform does not exist or was optimised out).</summary>
    public int Location(string name)
    {
        if (_locations.TryGetValue(name, out var loc)) return loc;
        loc = GL.GetUniformLocation(Handle, name);
        _locations[name] = loc;
        return loc;
    }

    /// <summary>True when the uniform is active in the linked program.</summary>
    public bool HasUniform(string name) => Location(name) >= 0;

    // Typed setters. All require the program to be current (call Use() first). Missing uniforms are ignored.

    /// <summary>Sets an int/sampler/bool uniform.</summary>
    public void Set(string name, int value) { var l = Location(name); if (l >= 0) GL.Uniform1i(l, value); }
    /// <summary>Sets a bool uniform (as int).</summary>
    public void Set(string name, bool value) => Set(name, value ? 1 : 0);
    /// <summary>Sets a float uniform.</summary>
    public void Set(string name, float value) { var l = Location(name); if (l >= 0) GL.Uniform1f(l, value); }
    /// <summary>Sets a vec2 uniform.</summary>
    public void Set(string name, float x, float y) { var l = Location(name); if (l >= 0) GL.Uniform2f(l, x, y); }
    /// <summary>Sets a vec3 uniform.</summary>
    public void Set(string name, float x, float y, float z) { var l = Location(name); if (l >= 0) GL.Uniform3f(l, x, y, z); }
    /// <summary>Sets a vec4 uniform.</summary>
    public void Set(string name, float x, float y, float z, float w) { var l = Location(name); if (l >= 0) GL.Uniform4f(l, x, y, z, w); }
    /// <summary>Sets a vec2 uniform.</summary>
    public void Set(string name, Vector2 v) => Set(name, v.X, v.Y);
    /// <summary>Sets a vec3 uniform.</summary>
    public void Set(string name, Vector3 v) => Set(name, v.X, v.Y, v.Z);
    /// <summary>Sets a vec4 uniform.</summary>
    public void Set(string name, Vector4 v) => Set(name, v.X, v.Y, v.Z, v.W);
    /// <summary>Sets a vec3 uniform from a double vector.</summary>
    public void Set(string name, Vec3d v) => Set(name, (float)v.X, (float)v.Y, (float)v.Z);
    /// <summary>Sets a vec2 uniform from a double vector.</summary>
    public void Set(string name, Vec2d v) => Set(name, (float)v.X, (float)v.Y);
    /// <summary>Sets a vec4 uniform from a linear colour.</summary>
    public void Set(string name, Imaging.ColorRgba c) => Set(name, c.R, c.G, c.B, c.A);
    /// <summary>Sets a vec4 uniform from an sRGB 8-bit colour (components 0..1, not linearised).</summary>
    public void Set(string name, Color32 c) => Set(name, c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);

    /// <summary>Sets a mat4 uniform from a <see cref="Mat4d"/> (column-vector convention).</summary>
    public void Set(string name, Mat4d m)
    {
        var l = Location(name);
        if (l >= 0) GL.UniformMatrix4(l, m.ToColumnMajorFloat());
    }

    /// <summary>Sets a mat4 uniform from a System.Numerics matrix (row-vector convention, uploaded as-is).</summary>
    public void Set(string name, Matrix4x4 m)
    {
        var l = Location(name);
        if (l < 0) return;
        Span<float> f = stackalloc float[16];
        // Matrix4x4 is row-major with row vectors: its memory layout equals the column-major GL matrix of the
        // transposed (column-vector) transform, so it uploads without transposition.
        f[0] = m.M11; f[1] = m.M12; f[2] = m.M13; f[3] = m.M14;
        f[4] = m.M21; f[5] = m.M22; f[6] = m.M23; f[7] = m.M24;
        f[8] = m.M31; f[9] = m.M32; f[10] = m.M33; f[11] = m.M34;
        f[12] = m.M41; f[13] = m.M42; f[14] = m.M43; f[15] = m.M44;
        GL.UniformMatrix4(l, f);
    }

    /// <summary>Sets a mat4 uniform from 16 column-major floats.</summary>
    public void SetMatrix4(string name, ReadOnlySpan<float> columnMajor) { var l = Location(name); if (l >= 0) GL.UniformMatrix4(l, columnMajor); }
    /// <summary>Sets a mat3 uniform from 9 column-major floats.</summary>
    public void SetMatrix3(string name, ReadOnlySpan<float> columnMajor) { var l = Location(name); if (l >= 0) GL.UniformMatrix3(l, columnMajor); }

    /// <summary>
    /// Sets a mat3 uniform to the normal matrix (inverse-transpose of the upper 3x3) of a model or model-view matrix.
    /// </summary>
    public void SetNormalMatrix(string name, Mat4d m)
    {
        var l = Location(name);
        if (l < 0) return;
        double a = m.M00, b = m.M01, c = m.M02, d = m.M10, e = m.M11, f = m.M12, g = m.M20, h = m.M21, i = m.M22;
        double A = e * i - f * h, B = -(d * i - f * g), C = d * h - e * g;
        double det = a * A + b * B + c * C;
        if (Math.Abs(det) < 1e-300) det = 1;
        double inv = 1.0 / det;
        // inverse-transpose = cofactor matrix / det; column-major upload of the cofactor matrix.
        Span<float> n = stackalloc float[9]
        {
            (float)(A * inv), (float)(B * inv), (float)(C * inv),
            (float)(-(b * i - c * h) * inv), (float)((a * i - c * g) * inv), (float)(-(a * h - b * g) * inv),
            (float)((b * f - c * e) * inv), (float)(-(a * f - c * d) * inv), (float)((a * e - b * d) * inv),
        };
        GL.UniformMatrix3(l, n);
    }

    /// <summary>Sets an int[] uniform (e.g. sampler arrays).</summary>
    public void Set(string name, ReadOnlySpan<int> values) { var l = Location(name); if (l >= 0) GL.Uniform1(l, values); }
    /// <summary>Sets a float[] uniform.</summary>
    public void Set(string name, ReadOnlySpan<float> values) { var l = Location(name); if (l >= 0) GL.Uniform1(l, values); }
    /// <summary>Sets a vec3[] uniform (3 floats per element).</summary>
    public void SetVec3Array(string name, ReadOnlySpan<float> xyz) { var l = Location(name); if (l >= 0) GL.Uniform3(l, xyz); }
    /// <summary>Sets a vec4[] uniform (4 floats per element).</summary>
    public void SetVec4Array(string name, ReadOnlySpan<float> xyzw) { var l = Location(name); if (l >= 0) GL.Uniform4(l, xyzw); }

    /// <summary>Binds a uniform block to a binding point; returns false when the block does not exist.</summary>
    public bool BindUniformBlock(string blockName, uint bindingPoint)
    {
        var index = GL.GetUniformBlockIndex(Handle, blockName);
        if (index == GL.INVALID_INDEX) return false;
        GL.UniformBlockBinding(Handle, index, bindingPoint);
        return true;
    }

    /// <summary>Deletes the program.</summary>
    public void Dispose()
    {
        if (Handle != 0 && GL.IsLoaded) GL.DeleteProgram(Handle);
        Handle = 0;
    }
}
