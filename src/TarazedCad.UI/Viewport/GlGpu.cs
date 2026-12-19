using System.Text;
using TarazedCad.Mathematics;
using TarazedCad.Platform.OpenGL;

namespace TarazedCad.UI.Viewport;

/// <summary><see cref="IGpu"/> over the platform's raw OpenGL 3.3 core bindings.</summary>
public sealed unsafe class GlGpu : IGpu
{
    /// <summary>
    /// Uniform locations per (program, name): looking one up in GL is a string search, so it is done once.
    /// </summary>
    private readonly Dictionary<(int Program, string Name), int> _uniforms = new();
    /// <summary>Target last bound with <see cref="BindTarget"/> (null = the window).</summary>
    private RenderTarget? _bound;
    /// <summary>Window framebuffer size in pixels, used whenever the window's back buffer is bound.</summary>
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }

    public int CreateProgram(string vertexSource, string fragmentSource, string name)
    {
        // One shader stage from UTF-8 source; a compile error throws with the driver's log (up to 8 KB).
        uint Compile(int type, string src)
        {
            var sh = GL.CreateShader(type);
            var bytes = Encoding.UTF8.GetBytes(src);
            fixed (byte* p = bytes)
            {
                var len = bytes.Length;
                var pp = p;
                GL.ShaderSource(sh, 1, &pp, &len);
            }
            GL.CompileShader(sh);
            int ok;
            GL.GetShaderiv(sh, GL.COMPILE_STATUS, &ok);
            if (ok == 0)
            {
                var log = new byte[8192]; int l;
                fixed (byte* lp = log) GL.GetShaderInfoLog(sh, log.Length, &l, lp);
                throw new InvalidOperationException($"Shader '{name}' ({(type == GL.VERTEX_SHADER ? "vertex" : "fragment")}) failed to compile:\n{Encoding.UTF8.GetString(log, 0, l)}");
            }
            return sh;
        }
        var vs = Compile(GL.VERTEX_SHADER, vertexSource);
        var fs = Compile(GL.FRAGMENT_SHADER, fragmentSource);
        var prog = GL.CreateProgram();
        GL.AttachShader(prog, vs);
        GL.AttachShader(prog, fs);
        GL.LinkProgram(prog);
        int linked;
        GL.GetProgramiv(prog, GL.LINK_STATUS, &linked);
        if (linked == 0)
        {
            var log = new byte[8192]; int l;
            fixed (byte* lp = log) GL.GetProgramInfoLog(prog, log.Length, &l, lp);
            throw new InvalidOperationException($"Shader program '{name}' failed to link:\n{Encoding.UTF8.GetString(log, 0, l)}");
        }
        // The linked program keeps what it needs: the shader objects can go.
        GL.DeleteShader(vs); GL.DeleteShader(fs);
        return (int)prog;
    }

    public void UseProgram(int program) => GL.UseProgram((uint)program);

    private int Loc(int program, string name)
    {
        // −1 (an unknown name, or a uniform the GLSL compiler removed as unused) is cached too; the setters then do
        // nothing.
        if (_uniforms.TryGetValue((program, name), out var l)) return l;
        var bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = bytes) l = GL.GetUniformLocation((uint)program, p);
        _uniforms[(program, name)] = l;
        return l;
    }

    public void SetMat4(int program, string name, Mat4d m)
    {
        var l = Loc(program, name); if (l < 0) return;
        // GL takes the 16 floats column by column, the order ToColumnMajorFloat produces (so no transpose).
        var f = m.ToColumnMajorFloat();
        fixed (float* p = f) GL.UniformMatrix4fv(l, 1, false, p);
    }

    public void SetVec3(int program, string name, Vec3d v) { var l = Loc(program, name); if (l >= 0) GL.Uniform3f(l, (float)v.X, (float)v.Y, (float)v.Z); }
    public void SetVec4(int program, string name, float x, float y, float z, float w) { var l = Loc(program, name); if (l >= 0) GL.Uniform4f(l, x, y, z, w); }
    public void SetFloat(int program, string name, float v) { var l = Loc(program, name); if (l >= 0) GL.Uniform1f(l, v); }
    public void SetInt(int program, string name, int v) { var l = Loc(program, name); if (l >= 0) GL.Uniform1i(l, v); }

    public GpuMesh CreateMesh(float[] vertices, int[] attributeSizes, uint[] indices, bool dynamic = false)
    {
        uint vao, vbo, ebo;
        GL.GenVertexArrays(1, &vao);
        GL.GenBuffers(1, &vbo);
        GL.GenBuffers(1, &ebo);
        GL.BindVertexArray(vao);
        GL.BindBuffer(GL.ARRAY_BUFFER, vbo);
        // Interleaved layout: attribute i (shader location i) is attributeSizes[i] floats; stride = floats per vertex
        // × 4 bytes. The VAO records the layout and the element-buffer binding, so a draw only has to bind the VAO.
        int fpv = attributeSizes.Sum();
        fixed (float* p = vertices) GL.BufferData(GL.ARRAY_BUFFER, (nint)(vertices.Length * 4), p, dynamic ? GL.DYNAMIC_DRAW : GL.STATIC_DRAW);
        GL.BindBuffer(GL.ELEMENT_ARRAY_BUFFER, ebo);
        fixed (uint* p = indices) GL.BufferData(GL.ELEMENT_ARRAY_BUFFER, (nint)(indices.Length * 4), indices.Length == 0 ? null : p, dynamic ? GL.DYNAMIC_DRAW : GL.STATIC_DRAW);
        int offset = 0;
        for (int i = 0; i < attributeSizes.Length; i++)
        {
            GL.EnableVertexAttribArray((uint)i);
            GL.VertexAttribPointer((uint)i, attributeSizes[i], GL.FLOAT, false, fpv * 4, (void*)(offset * 4));
            offset += attributeSizes[i];
        }
        GL.BindVertexArray(0);
        return new GpuMesh { Vao = (int)vao, Vbo = (int)vbo, Ebo = (int)ebo, VertexCount = vertices.Length / Math.Max(1, fpv), IndexCount = indices.Length, FloatsPerVertex = fpv };
    }

    /// <summary>
    /// Replaces vertices and indices; the buffers are re-allocated at the new sizes, the layout is kept.
    /// </summary>
    public void UpdateMesh(GpuMesh mesh, float[] vertices, uint[] indices)
    {
        GL.BindVertexArray((uint)mesh.Vao);
        GL.BindBuffer(GL.ARRAY_BUFFER, (uint)mesh.Vbo);
        fixed (float* p = vertices) GL.BufferData(GL.ARRAY_BUFFER, (nint)(vertices.Length * 4), p, GL.DYNAMIC_DRAW);
        GL.BindBuffer(GL.ELEMENT_ARRAY_BUFFER, (uint)mesh.Ebo);
        fixed (uint* p = indices) GL.BufferData(GL.ELEMENT_ARRAY_BUFFER, (nint)(indices.Length * 4), indices.Length == 0 ? null : p, GL.DYNAMIC_DRAW);
        GL.BindVertexArray(0);
        mesh.VertexCount = vertices.Length / Math.Max(1, mesh.FloatsPerVertex);
        mesh.IndexCount = indices.Length;
    }

    public void UpdateIndices(GpuMesh mesh, uint[] indices)
    {
        GL.BindVertexArray((uint)mesh.Vao);
        GL.BindBuffer(GL.ELEMENT_ARRAY_BUFFER, (uint)mesh.Ebo);
        fixed (uint* p = indices) GL.BufferData(GL.ELEMENT_ARRAY_BUFFER, (nint)(indices.Length * 4), indices.Length == 0 ? null : p, GL.DYNAMIC_DRAW);
        GL.BindVertexArray(0);
        mesh.IndexCount = indices.Length;
    }

    public void DeleteMesh(GpuMesh mesh)
    {
        if (mesh.Disposed) return;
        mesh.Disposed = true;
        uint vao = (uint)mesh.Vao, vbo = (uint)mesh.Vbo, ebo = (uint)mesh.Ebo;
        GL.DeleteVertexArrays(1, &vao);
        GL.DeleteBuffers(1, &vbo);
        GL.DeleteBuffers(1, &ebo);
    }

    private static void Draw(int mode, GpuMesh mesh, int first, int count)
    {
        if (mesh.Disposed) return;
        // first and count are in indices; the element-buffer offset is in bytes (4 per uint index).
        if (count < 0) count = mesh.IndexCount - first;
        if (count <= 0) return;
        GL.BindVertexArray((uint)mesh.Vao);
        GL.DrawElements(mode, count, GL.UNSIGNED_INT, (void*)(first * 4));
        GL.BindVertexArray(0);
    }

    public void DrawTriangles(GpuMesh mesh, int firstIndex = 0, int indexCount = -1) => Draw(GL.TRIANGLES, mesh, firstIndex, indexCount);
    public void DrawLines(GpuMesh mesh, int firstIndex = 0, int indexCount = -1) => Draw(GL.LINES, mesh, firstIndex, indexCount);
    public void DrawPoints(GpuMesh mesh, int firstIndex = 0, int indexCount = -1) => Draw(GL.POINTS, mesh, firstIndex, indexCount);

    public RenderTarget CreateTarget(int width, int height, int samples)
    {
        var t = new RenderTarget { Width = width, Height = height };
        uint fbo, tex, rb;
        // Resolve / single-sample target: colour texture + depth renderbuffer.
        GL.GenFramebuffers(1, &fbo);
        GL.BindFramebuffer(GL.FRAMEBUFFER, fbo);
        GL.GenTextures(1, &tex);
        GL.BindTexture(GL.TEXTURE_2D, tex);
        GL.TexImage2D(GL.TEXTURE_2D, 0, GL.RGBA8, width, height, 0, GL.RGBA, GL.UNSIGNED_BYTE, null);
        GL.TexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MIN_FILTER, GL.LINEAR);
        GL.TexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MAG_FILTER, GL.LINEAR);
        GL.TexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_S, GL.CLAMP_TO_EDGE);
        GL.TexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_T, GL.CLAMP_TO_EDGE);
        GL.FramebufferTexture2D(GL.FRAMEBUFFER, GL.COLOR_ATTACHMENT0, GL.TEXTURE_2D, tex, 0);
        GL.GenRenderbuffers(1, &rb);
        GL.BindRenderbuffer(GL.RENDERBUFFER, rb);
        // 24-bit depth plus 8-bit stencil in one renderbuffer.
        GL.RenderbufferStorage(GL.RENDERBUFFER, GL.DEPTH24_STENCIL8, width, height);
        GL.FramebufferRenderbuffer(GL.FRAMEBUFFER, GL.DEPTH_STENCIL_ATTACHMENT, GL.RENDERBUFFER, rb);
        Check("target");
        t.Fbo = (int)fbo; t.ColorTex = (int)tex; t.DepthRb = (int)rb;
        // Multisampled twin (MSAA: several samples per pixel, averaged on resolve for smooth edges): colour and depth
        // renderbuffers with the sample count clamped to the driver's maximum. Rendering goes there and Resolve copies
        // the result into the texture; if the driver rejects it, the target stays single-sample.
        if (samples > 1)
        {
            int maxSamples;
            GL.GetIntegerv(GL.MAX_SAMPLES, &maxSamples);
            samples = Math.Min(samples, Math.Max(1, maxSamples));
            if (samples > 1)
            {
                uint mfbo, mc, md;
                GL.GenFramebuffers(1, &mfbo);
                GL.BindFramebuffer(GL.FRAMEBUFFER, mfbo);
                GL.GenRenderbuffers(1, &mc);
                GL.BindRenderbuffer(GL.RENDERBUFFER, mc);
                GL.RenderbufferStorageMultisample(GL.RENDERBUFFER, samples, GL.RGBA8, width, height);
                GL.FramebufferRenderbuffer(GL.FRAMEBUFFER, GL.COLOR_ATTACHMENT0, GL.RENDERBUFFER, mc);
                GL.GenRenderbuffers(1, &md);
                GL.BindRenderbuffer(GL.RENDERBUFFER, md);
                GL.RenderbufferStorageMultisample(GL.RENDERBUFFER, samples, GL.DEPTH24_STENCIL8, width, height);
                GL.FramebufferRenderbuffer(GL.FRAMEBUFFER, GL.DEPTH_STENCIL_ATTACHMENT, GL.RENDERBUFFER, md);
                if (GL.CheckFramebufferStatus(GL.FRAMEBUFFER) == GL.FRAMEBUFFER_COMPLETE)
                {
                    t.MsaaFbo = (int)mfbo; t.MsaaColorRb = (int)mc; t.MsaaDepthRb = (int)md; t.Samples = samples;
                }
                else
                {
                    GL.DeleteFramebuffers(1, &mfbo); GL.DeleteRenderbuffers(1, &mc); GL.DeleteRenderbuffers(1, &md);
                }
            }
        }
        GL.BindFramebuffer(GL.FRAMEBUFFER, 0);
        GL.BindTexture(GL.TEXTURE_2D, 0);
        return t;
    }

    private static void Check(string what)
    {
        var st = GL.CheckFramebufferStatus(GL.FRAMEBUFFER);
        if (st != GL.FRAMEBUFFER_COMPLETE) throw new InvalidOperationException($"Framebuffer {what} incomplete (0x{st:X}).");
    }

    public void DeleteTarget(RenderTarget t)
    {
        uint fbo = (uint)t.Fbo, tex = (uint)t.ColorTex, rb = (uint)t.DepthRb;
        GL.DeleteFramebuffers(1, &fbo); GL.DeleteTextures(1, &tex); GL.DeleteRenderbuffers(1, &rb);
        if (t.MsaaFbo != 0)
        {
            uint m = (uint)t.MsaaFbo, c = (uint)t.MsaaColorRb, d = (uint)t.MsaaDepthRb;
            GL.DeleteFramebuffers(1, &m); GL.DeleteRenderbuffers(1, &c); GL.DeleteRenderbuffers(1, &d);
        }
    }

    public void BindTarget(RenderTarget? target)
    {
        _bound = target;
        if (target == null)
        {
            GL.BindFramebuffer(GL.FRAMEBUFFER, 0);
            GL.Viewport(0, 0, WindowWidth, WindowHeight);
            return;
        }
        // Draw into the multisampled framebuffer when there is one. The scissor (left on by the 2D painter) is
        // switched off.
        GL.BindFramebuffer(GL.FRAMEBUFFER, DrawFramebuffer(target));
        GL.Viewport(0, 0, target.Width, target.Height);
        GL.Disable(GL.SCISSOR_TEST);
    }

    public void Resolve(RenderTarget target)
    {
        if (target.MsaaFbo == 0) return;
        // Blit the multisampled colour into the texture's framebuffer (the samples of each pixel are averaged), then
        // bind again what BindTarget bound: the bound target's framebuffer it draws into (multisampled or not), or 0,
        // the window, when no target is bound.
        GL.BindFramebuffer(GL.READ_FRAMEBUFFER, (uint)target.MsaaFbo);
        GL.BindFramebuffer(GL.DRAW_FRAMEBUFFER, (uint)target.Fbo);
        GL.BlitFramebuffer(0, 0, target.Width, target.Height, 0, 0, target.Width, target.Height, GL.COLOR_BUFFER_BIT, GL.NEAREST);
        GL.BindFramebuffer(GL.FRAMEBUFFER, _bound == null ? 0 : DrawFramebuffer(_bound));
    }

    // The framebuffer rendering into a target goes to: its multisampled twin when it has one, else its own.
    private static uint DrawFramebuffer(RenderTarget t) => (uint)(t.MsaaFbo != 0 ? t.MsaaFbo : t.Fbo);

    public byte[] ReadPixels(RenderTarget target, int x, int y, int w, int h)
    {
        var data = new byte[w * h * 4];
        GL.BindFramebuffer(GL.FRAMEBUFFER, (uint)target.Fbo);
        // Rows come bottom-up (GL's origin is the bottom-left); alignment 1 packs rows of any width without padding.
        GL.PixelStorei(GL.PACK_ALIGNMENT, 1);
        fixed (byte* p = data) GL.ReadPixels(x, y, w, h, GL.RGBA, GL.UNSIGNED_BYTE, p);
        return data;
    }

    public void Clear(float r, float g, float b, float a, bool depth = true)
    {
        GL.ClearColor(r, g, b, a);
        GL.ClearDepth(1.0);
        // glClear only clears depth while depth writes are enabled.
        GL.DepthMask(true);
        GL.Clear(GL.COLOR_BUFFER_BIT | (depth ? GL.DEPTH_BUFFER_BIT | GL.STENCIL_BUFFER_BIT : 0));
    }

    public void SetDepthTest(bool enabled, bool lessEqual = false)
    {
        if (enabled) { GL.Enable(GL.DEPTH_TEST); GL.DepthFunc(lessEqual ? GL.LEQUAL : GL.LESS); }
        else GL.Disable(GL.DEPTH_TEST);
    }

    public void SetDepthWrite(bool enabled) => GL.DepthMask(enabled);

    public void SetBlend(bool enabled)
    {
        // Straight (not premultiplied) alpha: colour = src·a + dst·(1 − a); alpha accumulates as src + dst·(1 − src).
        if (enabled) { GL.Enable(GL.BLEND); GL.BlendFuncSeparate(GL.SRC_ALPHA, GL.ONE_MINUS_SRC_ALPHA, GL.ONE, GL.ONE_MINUS_SRC_ALPHA); }
        else GL.Disable(GL.BLEND);
    }

    public void SetCull(bool enabled) { if (enabled) GL.Enable(GL.CULL_FACE); else GL.Disable(GL.CULL_FACE); }

    public void SetPolygonOffset(bool enabled, float factor = 1, float units = 1)
    {
        // Shifts the depth of filled polygons by factor × depth slope + units × the smallest depth step: positive
        // values push them away from the eye, negative ones pull them closer. Lines and points are not affected.
        if (enabled) { GL.Enable(GL.POLYGON_OFFSET_FILL); GL.PolygonOffset(factor, units); }
        else GL.Disable(GL.POLYGON_OFFSET_FILL);
    }

    public void SetLineWidth(float width)
    {
        // Core profiles only guarantee width 1; clamp to the implementation's aliased range.
        float* range = stackalloc float[2];
        GL.GetFloatv(GL.ALIASED_LINE_WIDTH_RANGE, range);
        GL.LineWidth(Math.Clamp(width, range[0], Math.Max(range[0], range[1])));
    }

    public void SetPointSize(float size) => GL.PointSize(size);

    public int CreateTexture(byte[] rgba, int width, int height, bool srgb, bool repeatU, bool repeatV)
    {
        var id = GL.GenTexture();
        // Upload through a scratch unit so the material units (3 = base colour, 4 = occlusion) keep their bindings.
        GL.ActiveTexture(GL.TEXTURE0 + 7);
        GL.BindTexture(GL.TEXTURE_2D, id);
        GL.PixelStorei(GL.UNPACK_ALIGNMENT, 4);
        // SRGB8_ALPHA8 makes the GPU convert sRGB to linear when sampling (colour textures); other textures stay
        // linear RGBA8. Filtering is trilinear: mipmaps from GenerateMipmap, blended between levels.
        fixed (byte* p = rgba) GL.TexImage2D(GL.TEXTURE_2D, 0, srgb ? GL.SRGB8_ALPHA8 : GL.RGBA8, width, height, 0, GL.RGBA, GL.UNSIGNED_BYTE, p);
        GL.GenerateMipmap(GL.TEXTURE_2D);
        GL.TexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MIN_FILTER, GL.LINEAR_MIPMAP_LINEAR);
        GL.TexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MAG_FILTER, GL.LINEAR);
        GL.TexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_S, repeatU ? GL.REPEAT : GL.CLAMP_TO_EDGE);
        GL.TexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_T, repeatV ? GL.REPEAT : GL.CLAMP_TO_EDGE);
        GL.BindTexture(GL.TEXTURE_2D, 0);
        GL.ActiveTexture(GL.TEXTURE0);
        return (int)id;
    }

    public void DeleteTexture(int texture) => GL.DeleteTexture((uint)texture);

    public void BindTexture(int unit, int texture)
    {
        // Unit 0 is made active again afterwards, so later texture uploads cannot disturb this binding.
        GL.ActiveTexture(GL.TEXTURE0 + unit);
        GL.BindTexture(GL.TEXTURE_2D, (uint)texture);
        GL.ActiveTexture(GL.TEXTURE0);
    }

    public void ResetState()
    {
        GL.ActiveTexture(GL.TEXTURE0);
        GL.BindFramebuffer(GL.FRAMEBUFFER, 0);
        GL.Viewport(0, 0, WindowWidth, WindowHeight);
        GL.Disable(GL.DEPTH_TEST);
        GL.Disable(GL.CULL_FACE);
        GL.Disable(GL.POLYGON_OFFSET_FILL);
        GL.DepthMask(true);
        GL.Enable(GL.BLEND);
        GL.BlendFuncSeparate(GL.SRC_ALPHA, GL.ONE_MINUS_SRC_ALPHA, GL.ONE, GL.ONE_MINUS_SRC_ALPHA);
        GL.BindVertexArray(0);
        GL.UseProgram(0);
        GL.LineWidth(1);
    }
}
