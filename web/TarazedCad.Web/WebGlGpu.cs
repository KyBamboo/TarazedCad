using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using TarazedCad.Mathematics;
using TarazedCad.UI.Viewport;

namespace TarazedCad.Web;

/// <summary>
/// The viewport's GPU operations (<see cref="IGpu"/>, the same interface the desktop's renderer draws through) done
/// with WebGL2 on the worker's canvas. Each operation is one call into gpu.js, which keeps the GL objects and hands
/// back their numbers; this side only translates types.
/// </summary>
/// <remarks>
/// <para>
/// What differs from the desktop's <c>GlGpu</c>, and why. The shaders are written for desktop OpenGL 3.3
/// ("#version 330 core"); WebGL2 takes OpenGL ES 3.00, which wants its own first line and a statement of how
/// precise numbers are to be. Nothing else in the viewport's shaders needs changing, so the first line is swapped
/// here. Lines are one pixel wide in WebGL whatever is asked: gpu.js makes up the width asked for with
/// <see cref="SetLineWidth"/> by drawing the lines several times, a pixel apart (see "pen" there). A point's size
/// is set in the shader in WebGL, and the viewport draws no points, so <see cref="SetPointSize"/> does nothing.
/// </para>
/// <para>
/// Arrays of floats and of indices go across as their bytes: the runtime hands JavaScript a view straight into
/// its memory, and GL copies from there, so a mesh is not copied on the way.
/// </para>
/// </remarks>
public sealed partial class WebGlGpu : IGpu
{
    private const string Module = "tarazed-gpu";
    internal const string EsHeader = "#version 300 es\nprecision highp float;\nprecision highp int;";

    /// <summary>The render target numbers handed out, by the number of their colour texture (for <see cref="Present"/>).</summary>
    private readonly Dictionary<int, int> _targetOfTexture = new();

    /// <summary>GL's version and shading-language version, as the browser reports them.</summary>
    public static string Version => JsVersion();

    /// <summary>
    /// The largest texture the device makes, in pixels a side. WebGL2 promises 2048 and nearly every device gives
    /// 4096 or more; the font atlases (which grow as glyphs are needed, up to 4096 on the desktop) stop at this.
    /// </summary>
    public static int MaxTextureSize => JsMaxSize();

    public int CreateProgram(string vertexSource, string fragmentSource, string name) =>
        JsCreateProgram(ForEs(vertexSource), ForEs(fragmentSource), name);

    /// <summary>The shader with the first line OpenGL ES 3.00 wants in place of desktop OpenGL's.</summary>
    internal static string ForEs(string source)
    {
        const string desktop = "#version 330 core";
        if (!source.StartsWith(desktop, StringComparison.Ordinal)) throw new InvalidOperationException("A viewport shader that does not begin with \"#version 330 core\".");
        return EsHeader + source[desktop.Length..];
    }

    public void UseProgram(int program) => JsUseProgram(program);

    public void SetMat4(int program, string name, Mat4d m)
    {
        // Sixteen floats column by column, as GL takes them.
        float[] f = m.ToColumnMajorFloat();
        JsSetMat4(program, name, MemoryMarshal.AsBytes(f.AsSpan()));
    }

    public void SetVec3(int program, string name, Vec3d v) => JsSetVec3(program, name, (float)v.X, (float)v.Y, (float)v.Z);
    public void SetVec4(int program, string name, float x, float y, float z, float w) => JsSetVec4(program, name, x, y, z, w);
    public void SetFloat(int program, string name, float v) => JsSetFloat(program, name, v);
    public void SetInt(int program, string name, int v) => JsSetInt(program, name, v);

    public GpuMesh CreateMesh(float[] vertices, int[] attributeSizes, uint[] indices, bool dynamic = false)
    {
        int fpv = attributeSizes.Sum();
        int id = JsCreateMesh(MemoryMarshal.AsBytes(vertices.AsSpan()), attributeSizes, MemoryMarshal.AsBytes(indices.AsSpan()), dynamic);
        // One number stands for the vertex array and both its buffers (gpu.js keeps the three together).
        return new GpuMesh { Vao = id, Vbo = id, Ebo = id, VertexCount = vertices.Length / Math.Max(1, fpv), IndexCount = indices.Length, FloatsPerVertex = fpv };
    }

    public void UpdateMesh(GpuMesh mesh, float[] vertices, uint[] indices)
    {
        JsUpdateMesh(mesh.Vao, MemoryMarshal.AsBytes(vertices.AsSpan()), MemoryMarshal.AsBytes(indices.AsSpan()));
        mesh.VertexCount = vertices.Length / Math.Max(1, mesh.FloatsPerVertex);
        mesh.IndexCount = indices.Length;
    }

    public void UpdateIndices(GpuMesh mesh, uint[] indices)
    {
        JsUpdateIndices(mesh.Vao, MemoryMarshal.AsBytes(indices.AsSpan()));
        mesh.IndexCount = indices.Length;
    }

    public void DeleteMesh(GpuMesh mesh)
    {
        if (mesh.Disposed) return;
        mesh.Disposed = true;
        JsDeleteMesh(mesh.Vao);
    }

    // GL's own numbers for what is drawn: triangles 4, lines 1, points 0.
    private static void Draw(int mode, GpuMesh mesh, int first, int count)
    {
        if (mesh.Disposed) return;
        if (count < 0) count = mesh.IndexCount - first;
        if (count <= 0) return;
        JsDraw(mode, mesh.Vao, first, count);
    }

    public void DrawTriangles(GpuMesh mesh, int firstIndex = 0, int indexCount = -1) => Draw(4, mesh, firstIndex, indexCount);
    public void DrawLines(GpuMesh mesh, int firstIndex = 0, int indexCount = -1) => Draw(1, mesh, firstIndex, indexCount);
    public void DrawPoints(GpuMesh mesh, int firstIndex = 0, int indexCount = -1) => Draw(0, mesh, firstIndex, indexCount);

    public int CreateTexture(byte[] rgba, int width, int height, bool srgb, bool repeatU, bool repeatV) =>
        JsCreateTexture(rgba.AsSpan(), width, height, srgb, repeatU, repeatV);
    public void DeleteTexture(int texture) => JsDeleteTexture(texture);
    public void BindTexture(int unit, int texture) => JsBindTexture(unit, texture);

    public RenderTarget CreateTarget(int width, int height, int samples)
    {
        int id = JsCreateTarget(width, height, samples);
        int got = JsTargetSamples(id);
        var t = new RenderTarget { Width = width, Height = height, Fbo = id, ColorTex = JsTargetTexture(id), DepthRb = id, Samples = got, MsaaFbo = got > 1 ? id : 0, MsaaColorRb = got > 1 ? id : 0, MsaaDepthRb = got > 1 ? id : 0 };
        _targetOfTexture[t.ColorTex] = id;
        return t;
    }

    public void DeleteTarget(RenderTarget target)
    {
        _targetOfTexture.Remove(target.ColorTex);
        JsDeleteTarget(target.Fbo);
    }

    public void BindTarget(RenderTarget? target) => JsBindTarget(target?.Fbo ?? 0);
    public void Resolve(RenderTarget target) => JsResolve(target.Fbo);

    public byte[] ReadPixels(RenderTarget target, int x, int y, int w, int h)
    {
        var data = new byte[w * h * 4];
        JsReadPixels(target.Fbo, x, y, w, h, data.AsSpan());
        return data;
    }

    /// <summary>
    /// Copies a finished render target to the canvas. Not part of <see cref="IGpu"/>: on the desktop the 2D painter
    /// draws the target's texture into the window among the panels. Until the painter runs here as well, the
    /// viewport is the whole canvas.
    /// </summary>
    public void Present(int colorTexture)
    {
        if (_targetOfTexture.TryGetValue(colorTexture, out int id)) JsPresent(id);
    }

    public void Clear(float r, float g, float b, float a, bool depth = true) => JsClear(r, g, b, a, depth);
    public void SetDepthTest(bool enabled, bool lessEqual = false) => JsSetDepthTest(enabled, lessEqual);
    public void SetDepthWrite(bool enabled) => JsSetDepthWrite(enabled);
    public void SetBlend(bool enabled) => JsSetBlend(enabled);
    public void SetCull(bool enabled) => JsSetCull(enabled);
    public void SetPolygonOffset(bool enabled, float factor = 1, float units = 1) => JsSetPolygonOffset(enabled, factor, units);
    public void SetLineWidth(float width) => JsSetLineWidth(width);
    public void SetPointSize(float size) { }
    public void ResetState() => JsResetState();

    // ---------------------------------------------------------------- the calls into gpu.js

    [JSImport("version", Module)] private static partial string JsVersion();
    [JSImport("createProgram", Module)] private static partial int JsCreateProgram(string vertexSource, string fragmentSource, string name);
    [JSImport("useProgram", Module)] private static partial void JsUseProgram(int program);
    [JSImport("setMat4", Module)] private static partial void JsSetMat4(int program, string name, [JSMarshalAs<JSType.MemoryView>] Span<byte> sixteenFloats);
    [JSImport("setVec3", Module)] private static partial void JsSetVec3(int program, string name, float x, float y, float z);
    [JSImport("setVec4", Module)] private static partial void JsSetVec4(int program, string name, float x, float y, float z, float w);
    [JSImport("setFloat", Module)] private static partial void JsSetFloat(int program, string name, float v);
    [JSImport("setInt", Module)] private static partial void JsSetInt(int program, string name, int v);
    [JSImport("createMesh", Module)] private static partial int JsCreateMesh([JSMarshalAs<JSType.MemoryView>] Span<byte> vertices, int[] sizes, [JSMarshalAs<JSType.MemoryView>] Span<byte> indices, bool dynamic);
    [JSImport("updateMesh", Module)] private static partial void JsUpdateMesh(int id, [JSMarshalAs<JSType.MemoryView>] Span<byte> vertices, [JSMarshalAs<JSType.MemoryView>] Span<byte> indices);
    [JSImport("updateIndices", Module)] private static partial void JsUpdateIndices(int id, [JSMarshalAs<JSType.MemoryView>] Span<byte> indices);
    [JSImport("deleteMesh", Module)] private static partial void JsDeleteMesh(int id);
    [JSImport("draw", Module)] private static partial void JsDraw(int mode, int id, int first, int count);
    [JSImport("createTexture", Module)] private static partial int JsCreateTexture([JSMarshalAs<JSType.MemoryView>] Span<byte> rgba, int width, int height, bool srgb, bool repeatU, bool repeatV);
    [JSImport("deleteTexture", Module)] private static partial void JsDeleteTexture(int id);
    [JSImport("bindTexture", Module)] private static partial void JsBindTexture(int unit, int id);
    [JSImport("maxSize", Module)] private static partial int JsMaxSize();
    [JSImport("createTarget", Module)] private static partial int JsCreateTarget(int width, int height, int samples);
    [JSImport("targetTexture", Module)] private static partial int JsTargetTexture(int id);
    [JSImport("targetSamples", Module)] private static partial int JsTargetSamples(int id);
    [JSImport("deleteTarget", Module)] private static partial void JsDeleteTarget(int id);
    [JSImport("bindTarget", Module)] private static partial void JsBindTarget(int id);
    [JSImport("resolve", Module)] private static partial void JsResolve(int id);
    [JSImport("readPixels", Module)] private static partial void JsReadPixels(int id, int x, int y, int w, int h, [JSMarshalAs<JSType.MemoryView>] Span<byte> into);
    [JSImport("present", Module)] private static partial void JsPresent(int id);
    [JSImport("clear", Module)] private static partial void JsClear(float r, float g, float b, float a, bool depth);
    [JSImport("setDepthTest", Module)] private static partial void JsSetDepthTest(bool on, bool lessEqual);
    [JSImport("setDepthWrite", Module)] private static partial void JsSetDepthWrite(bool on);
    [JSImport("setBlend", Module)] private static partial void JsSetBlend(bool on);
    [JSImport("setCull", Module)] private static partial void JsSetCull(bool on);
    [JSImport("setPolygonOffset", Module)] private static partial void JsSetPolygonOffset(bool on, float factor, float units);
    [JSImport("resetState", Module)] private static partial void JsResetState();
    [JSImport("setLineWidth", Module)] private static partial void JsSetLineWidth(float width);
}
