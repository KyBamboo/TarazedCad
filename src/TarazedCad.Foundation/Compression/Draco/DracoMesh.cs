namespace TarazedCad.Compression.Draco;

/// <summary>Draco attribute semantics (GeometryAttribute::Type).</summary>
public enum DracoAttributeType { Position = 0, Normal = 1, Color = 2, TexCoord = 3, Generic = 4 }

/// <summary>One decoded per-point attribute of a <see cref="DracoMesh"/>.</summary>
public sealed class DracoAttribute
{
    /// <summary>The attribute's unique id; glTF's KHR_draco_mesh_compression maps accessor semantics to these.</summary>
    public int UniqueId { get; init; }
    public DracoAttributeType Type { get; init; }
    public int Components { get; init; }
    /// <summary>Draco DataType of the original attribute (DT_INT8=1, DT_UINT8=2, DT_INT16=3, DT_UINT16=4, DT_INT32=5,
    /// DT_UINT32=6, DT_INT64=7, DT_UINT64=8, DT_FLOAT32=9, DT_FLOAT64=10, DT_BOOL=11) and its normalized flag.</summary>
    public int DataType { get; init; }
    public bool Normalized { get; init; }
    /// <summary>VertexCount × Components values in the attribute's original value domain: dequantized floats for
    /// quantized attributes, decoded unit vectors for octahedron-coded normals, integers as plain numbers (no
    /// normalization).</summary>
    public float[] Values { get; init; } = Array.Empty<float>();

    public override string ToString() => $"{Type} #{UniqueId} ({Components}×DT{DataType}{(Normalized ? ", normalized" : "")})";
}

/// <summary>A decoded Draco triangle mesh in the point order of Google's reference decoder.</summary>
public sealed class DracoMesh
{
    /// <summary>Number of points. Every attribute holds one value (of <see cref="DracoAttribute.Components"/>
    /// numbers) per point, so a point is a unique combination of position, normal, UV and so on, not just a
    /// position.</summary>
    public int VertexCount { get; init; }
    /// <summary>Three point indices per triangle.</summary>
    public int[] Indices { get; init; } = Array.Empty<int>();
    public IReadOnlyList<DracoAttribute> Attributes { get; init; } = Array.Empty<DracoAttribute>();

    /// <summary>The attribute with the given unique id, or null; glTF names attributes by these ids.</summary>
    public DracoAttribute? ByUniqueId(int id)
    {
        foreach (var a in Attributes) if (a.UniqueId == id) return a;
        return null;
    }
}
