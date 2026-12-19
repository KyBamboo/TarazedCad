using TarazedCad.Platform.OpenGL;

namespace TarazedCad.Platform.Graphics;

/// <summary>A GL buffer object (vertex, index, uniform...) that grows on demand.</summary>
public sealed unsafe class GpuBuffer : IDisposable
{
    /// <summary>GL buffer name.</summary>
    public uint Handle { get; private set; }
    /// <summary>Bind target (GL.ARRAY_BUFFER, GL.ELEMENT_ARRAY_BUFFER, GL.UNIFORM_BUFFER...).</summary>
    public int Target { get; }
    /// <summary>Usage hint (GL.STATIC_DRAW, GL.DYNAMIC_DRAW, GL.STREAM_DRAW).</summary>
    public int Usage { get; }
    /// <summary>Allocated storage in bytes.</summary>
    public long CapacityBytes { get; private set; }
    /// <summary>Bytes written by the last <see cref="SetData{T}"/>.</summary>
    public long SizeBytes { get; private set; }

    /// <summary>Creates an empty buffer.</summary>
    public GpuBuffer(int target, int usage = GL.STATIC_DRAW)
    {
        Target = target;
        Usage = usage;
        Handle = GL.GenBuffer();
    }

    /// <summary>Creates a buffer filled with <paramref name="data"/>.</summary>
    public static GpuBuffer Create<T>(int target, ReadOnlySpan<T> data, int usage = GL.STATIC_DRAW) where T : unmanaged
    {
        var b = new GpuBuffer(target, usage);
        b.SetData(data);
        return b;
    }

    /// <summary>Binds the buffer to its target. Note: binding an ELEMENT_ARRAY_BUFFER records it in the bound VAO.</summary>
    public void Bind() => GL.BindBuffer(Target, Handle);

    /// <summary>
    /// Replaces the contents. Storage is re-specified (orphaned) when the data is larger than the capacity or the
    /// buffer is a stream/dynamic buffer, which avoids stalls on in-flight draws.
    /// </summary>
    public void SetData<T>(ReadOnlySpan<T> data) where T : unmanaged
    {
        long bytes = (long)data.Length * sizeof(T);
        Bind();
        if (bytes > CapacityBytes || Usage != GL.STATIC_DRAW)
        {
            long cap = Math.Max(bytes, Usage == GL.STATIC_DRAW ? bytes : Math.Max(CapacityBytes, 256));
            if (cap > CapacityBytes && Usage != GL.STATIC_DRAW) cap = Math.Max(cap, CapacityBytes * 3 / 2);
            GL.BufferData(Target, (nint)cap, Usage);
            CapacityBytes = cap;
        }
        if (bytes > 0) GL.BufferSubData(Target, 0, data);
        SizeBytes = bytes;
    }

    /// <summary>Writes into existing storage at a byte offset (must fit within <see cref="CapacityBytes"/>).</summary>
    public void SetSubData<T>(long offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
    {
        long bytes = (long)data.Length * sizeof(T);
        if (offsetBytes < 0 || offsetBytes + bytes > CapacityBytes) throw new ArgumentOutOfRangeException(nameof(offsetBytes), "Write exceeds buffer capacity.");
        Bind();
        GL.BufferSubData(Target, (nint)offsetBytes, data);
    }

    /// <summary>Allocates uninitialised storage of the given size.</summary>
    public void Allocate(long bytes)
    {
        Bind();
        GL.BufferData(Target, (nint)bytes, Usage);
        CapacityBytes = bytes;
        SizeBytes = 0;
    }

    /// <summary>Binds the buffer to an indexed binding point (uniform blocks).</summary>
    public void BindBase(uint index) => GL.BindBufferBase(Target, index, Handle);

    /// <summary>Deletes the buffer.</summary>
    public void Dispose()
    {
        if (Handle != 0 && GL.IsLoaded) GL.DeleteBuffer(Handle);
        Handle = 0;
    }
}

/// <summary>A vertex array object describing attribute layouts.</summary>
public sealed class VertexArray : IDisposable
{
    /// <summary>GL vertex array name.</summary>
    public uint Handle { get; private set; }

    /// <summary>Creates an empty VAO.</summary>
    public VertexArray() => Handle = GL.GenVertexArray();

    /// <summary>Binds the VAO.</summary>
    public void Bind() => GL.BindVertexArray(Handle);

    /// <summary>Unbinds any VAO.</summary>
    public static void Unbind() => GL.BindVertexArray(0);

    /// <summary>Declares a float attribute sourced from <paramref name="buffer"/> (binds this VAO).</summary>
    /// <param name="index">Attribute location.</param>
    /// <param name="buffer">Source vertex buffer.</param>
    /// <param name="components">1..4.</param>
    /// <param name="type">GL.FLOAT, GL.UNSIGNED_BYTE, GL.SHORT...</param>
    /// <param name="normalized">Normalise integer types to [0,1]/[-1,1].</param>
    /// <param name="strideBytes">Vertex stride in bytes.</param>
    /// <param name="offsetBytes">Offset of the attribute within a vertex.</param>
    /// <param name="divisor">Instancing divisor (0 = per vertex).</param>
    public void Attribute(uint index, GpuBuffer buffer, int components, int type, bool normalized, int strideBytes, int offsetBytes, uint divisor = 0)
    {
        Bind();
        GL.BindBuffer(GL.ARRAY_BUFFER, buffer.Handle);
        GL.EnableVertexAttribArray(index);
        GL.VertexAttribPointer(index, components, type, normalized, strideBytes, offsetBytes);
        GL.VertexAttribDivisor(index, divisor);
    }

    /// <summary>Declares an integer attribute (ivec/uvec in GLSL) sourced from <paramref name="buffer"/>.</summary>
    public void AttributeInt(uint index, GpuBuffer buffer, int components, int type, int strideBytes, int offsetBytes, uint divisor = 0)
    {
        Bind();
        GL.BindBuffer(GL.ARRAY_BUFFER, buffer.Handle);
        GL.EnableVertexAttribArray(index);
        GL.VertexAttribIPointer(index, components, type, strideBytes, offsetBytes);
        GL.VertexAttribDivisor(index, divisor);
    }

    /// <summary>Attaches an index buffer (recorded in the VAO).</summary>
    public void SetIndexBuffer(GpuBuffer buffer)
    {
        Bind();
        GL.BindBuffer(GL.ELEMENT_ARRAY_BUFFER, buffer.Handle);
    }

    /// <summary>Deletes the VAO.</summary>
    public void Dispose()
    {
        if (Handle != 0 && GL.IsLoaded) GL.DeleteVertexArray(Handle);
        Handle = 0;
    }
}
