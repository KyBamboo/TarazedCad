using TarazedCad.Mathematics;

namespace TarazedCad.UI.Viewport;

/// <summary>GPU vertex/index buffer pair.</summary>
public sealed class GpuMesh
{
    /// <summary>
    /// GL object names: vertex array (the attribute layout), vertex buffer and element (index) buffer.
    /// </summary>
    public int Vao, Vbo, Ebo;
    public int VertexCount, IndexCount;
    /// <summary>Interleaved floats per vertex (the sum of the attribute sizes).</summary>
    public int FloatsPerVertex;
    /// <summary>Set once the GL objects are deleted; drawing a disposed mesh does nothing.</summary>
    public bool Disposed;
}

/// <summary>Offscreen render target (colour texture + depth), optionally multisampled with a resolve texture.</summary>
public sealed class RenderTarget
{
    /// <summary>
    /// Single-sample framebuffer with the colour texture the UI samples and a depth/stencil renderbuffer; size in
    /// pixels. <c>Samples</c> is the MSAA sample count actually obtained (0 when not multisampled).
    /// </summary>
    public int Fbo, ColorTex, DepthRb, Width, Height, Samples;
    /// <summary>
    /// Multisampled framebuffer and its renderbuffers (0 when not multisampled), resolved into the texture.
    /// </summary>
    public int MsaaFbo, MsaaColorRb, MsaaDepthRb;
}

/// <summary>
/// The small set of GPU operations the viewport needs (Blender's GPU module API). Implemented over the
/// platform OpenGL bindings by <see cref="GlGpu"/>.
/// </summary>
public interface IGpu
{
    /// <summary>Compiles and links a GLSL program; throws with the driver's log when either step fails.</summary>
    int CreateProgram(string vertexSource, string fragmentSource, string name);
    void UseProgram(int program);
    void SetMat4(int program, string name, Mat4d m);
    void SetVec3(int program, string name, Vec3d v);
    void SetVec4(int program, string name, float x, float y, float z, float w);
    void SetFloat(int program, string name, float v);
    void SetInt(int program, string name, int v);

    /// <summary>Creates a mesh with float attributes of the given component counts (location 0, 1, ...).</summary>
    GpuMesh CreateMesh(float[] vertices, int[] attributeSizes, uint[] indices, bool dynamic = false);
    void UpdateMesh(GpuMesh mesh, float[] vertices, uint[] indices);
    /// <summary>Replaces only the index buffer (same vertices), e.g. to re-sort transparent triangles.</summary>
    void UpdateIndices(GpuMesh mesh, uint[] indices);
    void DeleteMesh(GpuMesh mesh);
    /// <summary>
    /// Draws an index range of the mesh (counted in indices; −1 = to the end) as triangles; DrawLines and DrawPoints
    /// do the same as line segments and points.
    /// </summary>
    void DrawTriangles(GpuMesh mesh, int firstIndex = 0, int indexCount = -1);
    void DrawLines(GpuMesh mesh, int firstIndex = 0, int indexCount = -1);
    void DrawPoints(GpuMesh mesh, int firstIndex = 0, int indexCount = -1);

    /// <summary>Uploads an RGBA8 texture (row 0 = texture v 0) with mipmaps; sRGB textures sample as linear.</summary>
    int CreateTexture(byte[] rgba, int width, int height, bool srgb, bool repeatU, bool repeatV);
    void DeleteTexture(int texture);
    /// <summary>Binds a texture to a unit for the current program's sampler.</summary>
    void BindTexture(int unit, int texture);

    RenderTarget CreateTarget(int width, int height, int samples);
    void DeleteTarget(RenderTarget target);
    /// <summary>Binds a target for drawing (null = window back buffer); sets the viewport to its size.</summary>
    void BindTarget(RenderTarget? target);
    /// <summary>Resolves MSAA into the colour texture (no-op when not multisampled).</summary>
    void Resolve(RenderTarget target);
    /// <summary>Reads RGBA8 pixels (bottom-left origin, like GL) from a non-MSAA target.</summary>
    byte[] ReadPixels(RenderTarget target, int x, int y, int w, int h);

    void Clear(float r, float g, float b, float a, bool depth = true);
    void SetDepthTest(bool enabled, bool lessEqual = false);
    void SetDepthWrite(bool enabled);
    void SetBlend(bool enabled);
    void SetCull(bool enabled);
    void SetPolygonOffset(bool enabled, float factor = 1, float units = 1);
    void SetLineWidth(float width);
    void SetPointSize(float size);
    /// <summary>Restores the 2D painter's expected state (call after 3D passes).</summary>
    void ResetState();
}
