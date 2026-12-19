// Ported from Draco (https://github.com/google/draco): compression/attributes/attributes_decoder.cc,
// sequential_attribute_decoders_controller.cc, sequential_attribute_decoder.cc,
// sequential_integer_attribute_decoder.cc, sequential_quantization_attribute_decoder.cc,
// sequential_normal_attribute_decoder.cc, linear_sequencer.h, attributes/attribute_quantization_transform.cc,
// attributes/attribute_octahedron_transform.cc, compression/mesh/traverser/*.h,
// compression/attributes/prediction_schemes/prediction_scheme_decoder_factory.h.
// Copyright 2016 The Draco Authors. Licensed under the Apache License, Version 2.0 (see docs/notices/draco.txt).
// C# port and modifications for TarazedCad.

using System.Buffers.Binary;

namespace TarazedCad.Compression.Draco;

// "Portable" values are the integer form an attribute is entropy coded in (quantized positions, octahedral normal
// coordinates, plain integers); prediction schemes of later attributes read these, not the final floats.
/// <summary>A decoded attribute (Draco's PointAttribute) plus its portable (integer) form.</summary>
internal sealed class PointAttr
{
    public int AttId;
    public int Type;
    public int DataType;
    public int Components;
    public bool Normalized;
    public uint UniqueId;
    public int[]? Map;          // point -> value index; null = identity
    public int NumValues;
    public float[] Values = Array.Empty<float>();   // NumValues * Components, original value domain
    public int[]? Portable;     // portable values (quantized / integer), NumValues * portable components
}

internal static class DracoDataType
{
    public const int Invalid = 0, Int8 = 1, UInt8 = 2, Int16 = 3, UInt16 = 4, Int32 = 5, UInt32 = 6, Int64 = 7, UInt64 = 8,
        Float32 = 9, Float64 = 10, Bool = 11, Count = 12;

    public static int Length(int dt) => dt switch
    {
        Int8 or UInt8 or Bool => 1,
        Int16 or UInt16 => 2,
        Int32 or UInt32 or Float32 => 4,
        Int64 or UInt64 or Float64 => 8,
        _ => -1,
    };
}

/// <summary>Shared state of one decode: the mesh being built and the attribute decoders.</summary>
internal sealed class DracoDecodeContext
{
    public required DracoBuffer Buffer;
    public ushort Version => Buffer.Version;
    public readonly List<PointAttr> Attributes = new();
    public readonly List<AttributesDecoder> Decoders = new();
    public int[] AttributeToDecoder = Array.Empty<int>();
    public EdgebreakerDecoder? Edgebreaker;
    public int[] Faces = Array.Empty<int>();    // corner -> point
    public int NumPoints;

    /// <summary>The attribute with id <paramref name="attId"/> if its integer (portable) values have been decoded
    /// already, else null. Used by prediction schemes that read positions.</summary>
    public PointAttr? GetPortableAttribute(int attId)
    {
        if (attId < 0 || attId >= Attributes.Count || attId >= AttributeToDecoder.Length) return null;
        var dec = Decoders[AttributeToDecoder[attId]];
        for (int i = 0; i < dec.AttributeIds.Length; i++)
            if (dec.AttributeIds[i] == attId) return dec.SequentialDecoders[i].Portable == null ? null : Attributes[attId];
        return null;
    }

    public int GetNamedAttributeId(int type)
    {
        foreach (var a in Attributes) if (a.Type == type) return a.AttId;
        return -1;
    }

    private EdgebreakerAttributeData? FindAttributeData(int attId)
    {
        var eb = Edgebreaker!;
        foreach (var ad in eb.AttributeData)
        {
            if (ad.DecoderId < 0 || ad.DecoderId >= Decoders.Count) continue;
            if (Array.IndexOf(Decoders[ad.DecoderId].AttributeIds, attId) >= 0) return ad;
        }
        return null;
    }

    /// <summary>The mesh connectivity a mesh prediction scheme uses for attribute <paramref name="attId"/>, or null
    /// when the mesh was not edgebreaker coded (the scheme then falls back to delta coding).</summary>
    public MeshPredictionData? GetMeshPredictionData(int attId)
    {
        if (Edgebreaker == null) return null;
        var ad = FindAttributeData(attId);
        var encoding = ad?.Encoding ?? Edgebreaker.PosEncoding;
        var table = ad != null && ad.IsConnectivityUsed ? ad.Connectivity.Table : Edgebreaker.Corners;
        return new MeshPredictionData { Table = table, DataToCorner = encoding.ValueToCorner.ToArray(), VertexToData = encoding.VertexToValue };
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Sequencers and traversers

// A sequencer fixes the order in which an attributes decoder stores values, and so which values are already known
// when the next one is predicted. The linear sequencer uses point order (sequential connectivity); the mesh traversal
// sequencer uses the order in which a walk over the triangles first reaches each vertex.
internal abstract class PointsSequencer
{
    public abstract int[] GenerateSequence();
    public abstract void UpdatePointToAttributeIndexMapping(PointAttr attribute);
}

internal sealed class LinearSequencer : PointsSequencer
{
    private readonly int _numPoints;
    public LinearSequencer(int numPoints) => _numPoints = numPoints;

    public override int[] GenerateSequence()
    {
        var ids = new int[_numPoints];
        for (int i = 0; i < ids.Length; i++) ids[i] = i;
        return ids;
    }

    public override void UpdatePointToAttributeIndexMapping(PointAttr attribute) => attribute.Map = null;
}

/// <summary>MeshTraversalSequencer with a depth-first or max-prediction-degree traverser and the
/// MeshAttributeIndicesEncodingObserver inlined.</summary>
internal sealed class MeshTraversalSequencer : PointsSequencer
{
    private readonly DracoDecodeContext _ctx;
    private readonly CornerTable _table;
    private readonly EncodingData _encoding;
    private readonly bool _predictionDegree;
    private readonly bool[] _faceVisited;
    private readonly bool[] _vertexVisited;
    private List<int> _out = new();

    public MeshTraversalSequencer(DracoDecodeContext ctx, CornerTable table, EncodingData encoding, bool predictionDegree)
    {
        _ctx = ctx; _table = table; _encoding = encoding; _predictionDegree = predictionDegree;
        _faceVisited = new bool[table.NumFaces];
        _vertexVisited = new bool[table.NumVertices];
    }

    // Record the encoding order: value n belongs to the vertex first reached through this corner. Mesh predictions
    // use these maps to find a value's neighbours and to check that they were decoded earlier.
    private void OnNewVertexVisited(int vertex, int corner)
    {
        _out.Add(_ctx.Faces[corner]);
        _encoding.ValueToCorner.Add(corner);
        _encoding.VertexToValue[vertex] = _encoding.NumValues++;
    }

    private bool IsFaceVisitedCorner(int corner) => corner < 0 || _faceVisited[corner / 3];

    public override int[] GenerateSequence()
    {
        _out = new List<int>(_table.NumVertices);
        int numFaces = _table.NumFaces;
        if (_predictionDegree)
        {
            var degree = new int[_table.NumVertices];
            var stacks = new[] { new List<int>(), new List<int>(), new List<int>() };
            for (int i = 0; i < numFaces; i++) TraverseMaxPredictionDegree(3 * i, degree, stacks);
        }
        else
        {
            var stack = new List<int>();
            for (int i = 0; i < numFaces; i++) TraverseDepthFirst(3 * i, stack);
        }
        return _out.ToArray();
    }

    private void Visit(int vertex, int corner)
    {
        if (vertex < 0) throw DracoBuffer.Corrupt("traversal reached an unmapped corner");
        if (!_vertexVisited[vertex])
        {
            _vertexVisited[vertex] = true;
            OnNewVertexVisited(vertex, corner);
        }
    }

    // Draco's DepthFirstTraverser: it walks from face to face across edges like the edgebreaker traversal, moving
    // into the right-hand face first. A face with both neighbours unvisited leaves the left one on the stack as a
    // branch.
    private void TraverseDepthFirst(int cornerId, List<int> stack)
    {
        var t = _table;
        if (IsFaceVisitedCorner(cornerId)) return;
        stack.Clear();
        stack.Add(cornerId);
        int nextVert = t.Vertex(CornerTable.Next(cornerId));
        int prevVert = t.Vertex(CornerTable.Previous(cornerId));
        if (nextVert < 0 || prevVert < 0) throw DracoBuffer.Corrupt("traversal reached an unmapped corner");
        Visit(nextVert, CornerTable.Next(cornerId));
        Visit(prevVert, CornerTable.Previous(cornerId));
        while (stack.Count > 0)
        {
            cornerId = stack[^1];
            if (cornerId < 0 || _faceVisited[cornerId / 3]) { stack.RemoveAt(stack.Count - 1); continue; }
            int faceId = cornerId / 3;
            while (true)
            {
                _faceVisited[faceId] = true;
                int vertId = t.Vertex(cornerId);
                if (vertId < 0) throw DracoBuffer.Corrupt("traversal reached an unmapped corner");
                if (!_vertexVisited[vertId])
                {
                    bool onBoundary = t.IsOnBoundary(vertId);
                    _vertexVisited[vertId] = true;
                    OnNewVertexVisited(vertId, cornerId);
                    if (!onBoundary)
                    {
                        cornerId = t.GetRightCorner(cornerId);
                        if (cornerId < 0) throw DracoBuffer.Corrupt("interior vertex without a right face");
                        faceId = cornerId / 3;
                        continue;
                    }
                }
                int right = t.GetRightCorner(cornerId);
                int left = t.GetLeftCorner(cornerId);
                bool rightVisited = IsFaceVisitedCorner(right), leftVisited = IsFaceVisitedCorner(left);
                if (rightVisited)
                {
                    if (leftVisited) { stack.RemoveAt(stack.Count - 1); break; }
                    cornerId = left; faceId = left / 3;
                }
                else
                {
                    if (leftVisited) { cornerId = right; faceId = right / 3; }
                    else
                    {
                        stack[^1] = left;
                        stack.Add(right);
                        break;
                    }
                }
            }
        }
    }

    // Draco's MaxPredictionDegreeTraverser: three stacks by priority, lowest number popped first. 0 = the face adds
    // no new vertex; 1 = its new vertex has now been reached from at least two faces (so a parallelogram prediction
    // has more decoded neighbours to use); 2 = first time that vertex is reached.
    private void TraverseMaxPredictionDegree(int cornerId, int[] degree, List<int>[] stacks)
    {
        const int maxPriority = 3;
        var t = _table;
        if (degree.Length == 0) return;
        stacks[0].Add(cornerId);
        int bestPriority = 0;
        Visit(t.Vertex(CornerTable.Next(cornerId)), CornerTable.Next(cornerId));
        Visit(t.Vertex(CornerTable.Previous(cornerId)), CornerTable.Previous(cornerId));
        Visit(t.Vertex(cornerId), cornerId);

        int ComputePriority(int c)
        {
            int vTip = t.Vertex(c);
            int priority = 0;
            if (!_vertexVisited[vTip])
            {
                int d = ++degree[vTip];
                priority = d > 1 ? 1 : 2;
            }
            if (priority >= maxPriority) priority = maxPriority - 1;
            return priority;
        }

        while (true)
        {
            // PopNextCornerToTraverse
            cornerId = -1;
            for (int i = bestPriority; i < maxPriority; i++)
            {
                var s = stacks[i];
                if (s.Count > 0)
                {
                    cornerId = s[^1];
                    s.RemoveAt(s.Count - 1);
                    bestPriority = i;
                    break;
                }
            }
            if (cornerId < 0) break;
            if (_faceVisited[cornerId / 3]) continue;
            while (true)
            {
                _faceVisited[cornerId / 3] = true;
                Visit(t.Vertex(cornerId), cornerId);
                int right = t.GetRightCorner(cornerId);
                int left = t.GetLeftCorner(cornerId);
                bool rightVisited = IsFaceVisitedCorner(right), leftVisited = IsFaceVisitedCorner(left);
                if (!leftVisited)
                {
                    int priority = ComputePriority(left);
                    if (rightVisited && priority <= bestPriority) { cornerId = left; continue; }
                    stacks[priority].Add(left);
                    if (priority < bestPriority) bestPriority = priority;
                }
                if (!rightVisited)
                {
                    int priority = ComputePriority(right);
                    if (priority <= bestPriority) { cornerId = right; continue; }
                    stacks[priority].Add(right);
                    if (priority < bestPriority) bestPriority = priority;
                }
                break;
            }
        }
    }

    // Each point's value index is its corner's vertex's position in the encoding order.
    public override void UpdatePointToAttributeIndexMapping(PointAttr attribute)
    {
        int numPoints = _ctx.NumPoints;
        var map = new int[numPoints];
        Array.Fill(map, -1);
        var faces = _ctx.Faces;
        var v2v = _encoding.VertexToValue;
        for (int c = 0; c < faces.Length; c++)
        {
            int point = faces[c];
            int vert = _table.Vertex(c);
            if (vert < 0) throw DracoBuffer.Corrupt("attribute mapping reached an unmapped corner");
            int entry = v2v[vert];
            if ((uint)point >= (uint)numPoints || (uint)entry >= (uint)numPoints) throw DracoBuffer.Corrupt("attribute mapping out of range");
            map[point] = entry;
        }
        attribute.Map = map;
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Attribute decoders

/// <summary>SequentialAttributeDecodersController: one group of attributes sharing a point sequence.</summary>
internal sealed class AttributesDecoder
{
    private readonly DracoDecodeContext _ctx;
    private readonly PointsSequencer _sequencer;
    public int[] AttributeIds = Array.Empty<int>();
    public SequentialAttributeDecoder[] SequentialDecoders = Array.Empty<SequentialAttributeDecoder>();
    private int[] _pointIds = Array.Empty<int>();

    public AttributesDecoder(DracoDecodeContext ctx, PointsSequencer sequencer) { _ctx = ctx; _sequencer = sequencer; }

    public void DecodeAttributesDecoderData(DracoBuffer b)
    {
        // Per attribute: type (position, normal, colour, texcoord, generic), data type, component count, normalized
        // flag, unique id; then one decoder-type byte per attribute (0 raw generic, 1 integer, 2 quantized float, 3
        // normal).
        uint numAttributes = b.ReadVarUInt32("attribute count");
        if (numAttributes == 0) throw DracoBuffer.Corrupt("attribute decoder without attributes");
        if (numAttributes > 5 * b.Remaining) throw DracoBuffer.Corrupt("attribute count exceeds the data size");
        AttributeIds = new int[numAttributes];
        for (int i = 0; i < numAttributes; i++)
        {
            byte attType = b.ReadByte("attribute type");
            byte dataType = b.ReadByte("attribute data type");
            byte numComponents = b.ReadByte("attribute component count");
            byte normalized = b.ReadByte("attribute normalized flag");
            if (attType >= 5) throw DracoBuffer.Corrupt($"unknown attribute type {attType}");
            if (dataType == DracoDataType.Invalid || dataType >= DracoDataType.Count) throw DracoBuffer.Corrupt($"unknown attribute data type {dataType}");
            if (numComponents == 0) throw DracoBuffer.Corrupt("attribute with zero components");
            uint uniqueId = b.ReadVarUInt32("attribute unique id");
            var att = new PointAttr
            {
                AttId = _ctx.Attributes.Count, Type = attType, DataType = dataType, Components = numComponents,
                Normalized = normalized > 0, UniqueId = uniqueId,
            };
            _ctx.Attributes.Add(att);
            AttributeIds[i] = att.AttId;
        }
        SequentialDecoders = new SequentialAttributeDecoder[numAttributes];
        for (int i = 0; i < numAttributes; i++)
        {
            byte decoderType = b.ReadByte("attribute decoder type");
            SequentialAttributeDecoder dec = decoderType switch
            {
                0 => new SequentialAttributeDecoder(),
                1 => new SequentialIntegerAttributeDecoder(),
                2 => new SequentialQuantizationAttributeDecoder(),
                3 => new SequentialNormalAttributeDecoder(),
                _ => throw DracoBuffer.Corrupt($"unknown attribute decoder type {decoderType}"),
            };
            DracoTrace.Note(dec.GetType().Name);
            dec.Init(_ctx, _ctx.Attributes[AttributeIds[i]]);
            SequentialDecoders[i] = dec;
        }
    }

    public void DecodeAttributes(DracoBuffer b)
    {
        // For this group the stream holds every attribute's integer values first, then every attribute's transform
        // parameters (such as quantization ranges), and the conversion back to the original value domain comes last.
        _pointIds = _sequencer.GenerateSequence();
        foreach (int id in AttributeIds) _sequencer.UpdatePointToAttributeIndexMapping(_ctx.Attributes[id]);
        foreach (var d in SequentialDecoders) d.DecodePortableAttribute(_pointIds, b);
        foreach (var d in SequentialDecoders) d.DecodeDataNeededByPortableTransform(_pointIds, b);
        foreach (var d in SequentialDecoders) d.TransformAttributeToOriginalFormat(_pointIds);
    }
}

/// <summary>SequentialAttributeDecoder: raw values in the attribute's own data type (the "generic" decoder).</summary>
internal class SequentialAttributeDecoder
{
    protected DracoDecodeContext Ctx = null!;
    public PointAttr Attribute = null!;

    public virtual void Init(DracoDecodeContext ctx, PointAttr attribute) { Ctx = ctx; Attribute = attribute; }

    /// <summary>The portable attribute (integer values that prediction schemes of other attributes can read).</summary>
    public virtual int[]? Portable => null;

    public void DecodePortableAttribute(int[] pointIds, DracoBuffer b)
    {
        if (Attribute.Components <= 0) throw DracoBuffer.Corrupt("attribute without components");
        Attribute.NumValues = pointIds.Length;
        DecodeValues(pointIds, b);
    }

    public virtual void DecodeDataNeededByPortableTransform(int[] pointIds, DracoBuffer b) { }
    public virtual void TransformAttributeToOriginalFormat(int[] pointIds) { }

    protected virtual void DecodeValues(int[] pointIds, DracoBuffer b)
    {
        var a = Attribute;
        int size = DracoDataType.Length(a.DataType);
        long entrySize = (long)size * a.Components;
        long total = entrySize * pointIds.Length;
        int at = b.ReadBlock(total, "raw attribute values");
        var src = b.Data.AsSpan(at, (int)total);
        int n = pointIds.Length * a.Components;
        var values = new float[n];
        for (int i = 0; i < n; i++)
        {
            var s = src.Slice(i * size, size);
            values[i] = a.DataType switch
            {
                DracoDataType.Int8 => (sbyte)s[0],
                DracoDataType.UInt8 or DracoDataType.Bool => s[0],
                DracoDataType.Int16 => BinaryPrimitives.ReadInt16LittleEndian(s),
                DracoDataType.UInt16 => BinaryPrimitives.ReadUInt16LittleEndian(s),
                DracoDataType.Int32 => BinaryPrimitives.ReadInt32LittleEndian(s),
                DracoDataType.UInt32 => BinaryPrimitives.ReadUInt32LittleEndian(s),
                DracoDataType.Int64 => BinaryPrimitives.ReadInt64LittleEndian(s),
                DracoDataType.UInt64 => BinaryPrimitives.ReadUInt64LittleEndian(s),
                DracoDataType.Float32 => BinaryPrimitives.ReadSingleLittleEndian(s),
                DracoDataType.Float64 => (float)BinaryPrimitives.ReadDoubleLittleEndian(s),
                _ => throw DracoBuffer.Corrupt("bad attribute data type"),
            };
        }
        a.Values = values;
    }
}

/// <summary>SequentialIntegerAttributeDecoder: entropy-coded integers with an optional prediction scheme.</summary>
internal class SequentialIntegerAttributeDecoder : SequentialAttributeDecoder
{
    private PredictionScheme? _scheme;
    protected int[]? PortableData;

    public override int[]? Portable => PortableData;
    protected virtual int NumValueComponents => Attribute.Components;

    protected override void DecodeValues(int[] pointIds, DracoBuffer b)
    {
        // Layout: prediction method (-2 = none), prediction transform when a method is used, then the values.
        sbyte method = b.ReadSByte("prediction method");
        if (method < PredictionMethod.None || method >= PredictionMethod.Count) throw DracoBuffer.Corrupt($"unknown prediction method {method}");
        if (method != PredictionMethod.None)
        {
            sbyte transform = b.ReadSByte("prediction transform");
            if (transform < PredictionTransformType.None || transform >= PredictionTransformType.Count) throw DracoBuffer.Corrupt($"unknown prediction transform {transform}");
            _scheme = CreateIntPredictionScheme(method, transform);
        }
        if (_scheme != null)
        {
            DracoTrace.Note(_scheme.GetType().Name);
            DracoTrace.Note(_scheme.TransformName);
            InitPredictionScheme(_scheme);
        }
        DecodeIntegerValues(pointIds, b);
    }

    private void InitPredictionScheme(PredictionScheme ps)
    {
        for (int i = 0; i < ps.NumParentAttributes; i++)
        {
            int attId = Ctx.GetNamedAttributeId(0 /* POSITION */);
            if (attId == -1) throw DracoBuffer.Corrupt("prediction needs a position attribute");
            var pa = Ctx.GetPortableAttribute(attId) ?? throw DracoBuffer.Corrupt("prediction needs integer or quantized positions decoded before this attribute");
            ps.SetParentAttribute(pa);
        }
    }

    protected virtual PredictionScheme? CreateIntPredictionScheme(int method, int transformType)
    {
        if (transformType != PredictionTransformType.Wrap) return null; // only the wrap transform is used here
        return CreatePredictionScheme(method, new WrapTransform());
    }

    /// <summary>CreatePredictionSchemeForDecoder: a mesh scheme when the connectivity allows it, else delta.</summary>
    protected PredictionScheme CreatePredictionScheme(int method, PredictionTransform transform)
    {
        bool meshMethod = method is PredictionMethod.Parallelogram or PredictionMethod.MultiParallelogram
            or PredictionMethod.ConstrainedMultiParallelogram or PredictionMethod.TexCoordsPortable
            or PredictionMethod.GeometricNormal or PredictionMethod.TexCoordsDeprecated;
        if (meshMethod)
        {
            var md = Ctx.GetMeshPredictionData(Attribute.AttId);
            if (md != null)
            {
                bool octahedron = transform.Type is PredictionTransformType.NormalOctahedron or PredictionTransformType.NormalOctahedronCanonicalized;
                if (octahedron)
                {
                    if (method == PredictionMethod.GeometricNormal) return new GeometricNormalPrediction(transform, md);
                }
                else
                {
                    switch (method)
                    {
                        case PredictionMethod.Parallelogram: return new ParallelogramPrediction(transform, md);
                        case PredictionMethod.MultiParallelogram: return new MultiParallelogramPrediction(transform, md);
                        case PredictionMethod.ConstrainedMultiParallelogram: return new ConstrainedMultiParallelogramPrediction(transform, md);
                        case PredictionMethod.TexCoordsPortable: return new TexCoordsPortablePrediction(transform, md);
                        case PredictionMethod.TexCoordsDeprecated:
                            throw new NotSupportedException("Draco: the deprecated texture coordinate prediction of pre-1.3 encoders is not supported.");
                        case PredictionMethod.GeometricNormal:
                            throw DracoBuffer.Corrupt("geometric normal prediction without an octahedron transform");
                    }
                }
            }
        }
        return new DeltaPrediction(transform);
    }

    protected virtual void DecodeIntegerValues(int[] pointIds, DracoBuffer b)
    {
        int numComponents = NumValueComponents;
        if (numComponents <= 0) throw DracoBuffer.Corrupt("attribute without components");
        long numValuesLong = (long)pointIds.Length * numComponents;
        if (numValuesLong > int.MaxValue) throw DracoBuffer.Corrupt("too many attribute values");
        int numValues = (int)numValuesLong;
        var data = new int[numValues];
        PortableData = data;
        Attribute.Portable = data;
        // Values are either entropy coded (symbol coding) or stored raw in up to 4 little-endian bytes each. They are
        // corrections relative to the prediction, mapped to unsigned form unless the transform's corrections are
        // never negative; the prediction scheme then rebuilds the actual values in place.
        byte compressed = b.ReadByte("attribute compression flag");
        if (compressed > 0)
        {
            var u = new uint[numValues];
            DracoSymbols.Decode(numValues, numComponents, b, u);
            Buffer.BlockCopy(u, 0, data, 0, numValues * 4);
        }
        else
        {
            byte numBytes = b.ReadByte("raw integer size");
            DracoTrace.Note("values-raw-integers");
            if (numBytes > 4) throw DracoBuffer.Corrupt($"raw integers of {numBytes} bytes");
            int at = b.ReadBlock((long)numBytes * numValues, "raw integer values");
            var src = b.Data;
            for (int i = 0; i < numValues; i++)
            {
                int v = 0;
                for (int k = 0; k < numBytes; k++) v |= src[at + i * numBytes + k] << (8 * k);
                data[i] = v;
            }
        }
        if (numValues > 0 && (_scheme == null || !_scheme.AreCorrectionsPositive))
        {
            for (int i = 0; i < numValues; i++) data[i] = DracoBuffer.ConvertSymbolToSignedInt((uint)data[i]);
        }
        if (_scheme != null)
        {
            _scheme.SetMaxNumPredictedValues(numValues);
            _scheme.DecodePredictionData(b);
            if (numValues > 0) _scheme.ComputeOriginalValues(data, numValues, numComponents, pointIds);
        }
    }

    public override void TransformAttributeToOriginalFormat(int[] pointIds) => StoreValues(pointIds.Length);

    protected virtual void StoreValues(int numValues)
    {
        var a = Attribute;
        var src = PortableData!;
        int n = numValues * a.Components;
        if (src.Length < n) throw DracoBuffer.Corrupt("attribute value count mismatch");
        var values = new float[n];
        switch (a.DataType)
        {
            case DracoDataType.UInt8: for (int i = 0; i < n; i++) values[i] = unchecked((byte)src[i]); break;
            case DracoDataType.Int8: for (int i = 0; i < n; i++) values[i] = unchecked((sbyte)src[i]); break;
            case DracoDataType.UInt16: for (int i = 0; i < n; i++) values[i] = unchecked((ushort)src[i]); break;
            case DracoDataType.Int16: for (int i = 0; i < n; i++) values[i] = unchecked((short)src[i]); break;
            case DracoDataType.UInt32: for (int i = 0; i < n; i++) values[i] = unchecked((uint)src[i]); break;
            case DracoDataType.Int32: for (int i = 0; i < n; i++) values[i] = src[i]; break;
            default: throw DracoBuffer.Corrupt($"integer-coded attribute with data type {a.DataType}");
        }
        a.Values = values;
    }
}

/// <summary>SequentialQuantizationAttributeDecoder: quantized floats.</summary>
internal sealed class SequentialQuantizationAttributeDecoder : SequentialIntegerAttributeDecoder
{
    private float[] _minValues = Array.Empty<float>();
    private float _range;
    private int _quantizationBits = -1;

    public override void Init(DracoDecodeContext ctx, PointAttr attribute)
    {
        base.Init(ctx, attribute);
        if (attribute.DataType != DracoDataType.Float32) throw DracoBuffer.Corrupt("quantized attribute that is not float32");
    }

    public override void DecodeDataNeededByPortableTransform(int[] pointIds, DracoBuffer b)
    {
        // AttributeQuantizationTransform::DecodeParameters
        _minValues = new float[Attribute.Components];
        for (int i = 0; i < _minValues.Length; i++) _minValues[i] = b.ReadSingle("quantization minimum");
        _range = b.ReadSingle("quantization range");
        byte bits = b.ReadByte("quantization bits");
        if (bits < 1 || bits > 30) throw DracoBuffer.Corrupt($"invalid quantization bits {bits}");
        _quantizationBits = bits;
    }

    protected override void StoreValues(int numValues)
    {
        // Dequantization: value = q * range / (2^bits - 1) + minimum, per component; range is shared by all
        // components.
        // AttributeQuantizationTransform::InverseTransformAttribute
        var a = Attribute;
        int maxQuantizedValue = (int)((1u << _quantizationBits) - 1);
        float delta = _range / (float)maxQuantizedValue;
        int comps = a.Components;
        var src = PortableData!;
        int n = numValues * comps;
        if (src.Length < n) throw DracoBuffer.Corrupt("attribute value count mismatch");
        var values = new float[n];
        for (int i = 0, k = 0; i < numValues; i++)
        {
            for (int c = 0; c < comps; c++, k++)
            {
                float value = (float)src[k] * delta;
                value = value + _minValues[c];
                values[k] = value;
            }
        }
        a.Values = values;
    }
}

/// <summary>SequentialNormalAttributeDecoder: octahedron-coded unit vectors.</summary>
internal sealed class SequentialNormalAttributeDecoder : SequentialIntegerAttributeDecoder
{
    private int _quantizationBits = -1;

    public override void Init(DracoDecodeContext ctx, PointAttr attribute)
    {
        base.Init(ctx, attribute);
        if (attribute.Components != 3) throw DracoBuffer.Corrupt("octahedron-coded normals need 3 components");
        if (attribute.DataType != DracoDataType.Float32) throw DracoBuffer.Corrupt("octahedron-coded normals need float32");
    }

    // Normals are coded as two octahedral coordinates per vector.
    protected override int NumValueComponents => 2;

    protected override PredictionScheme? CreateIntPredictionScheme(int method, int transformType) => transformType switch
    {
        PredictionTransformType.NormalOctahedron => CreatePredictionScheme(method, new OctahedronTransform(false)),
        PredictionTransformType.NormalOctahedronCanonicalized => CreatePredictionScheme(method, new OctahedronTransform(true)),
        _ => null,
    };

    public override void DecodeDataNeededByPortableTransform(int[] pointIds, DracoBuffer b) =>
        _quantizationBits = b.ReadByte("normal quantization bits");

    protected override void StoreValues(int numValues)
    {
        var box = new OctahedronToolBox();
        if (!box.SetQuantizationBits(_quantizationBits)) throw DracoBuffer.Corrupt($"invalid normal quantization bits {_quantizationBits}");
        var src = PortableData!;
        if (src.Length < numValues * 2) throw DracoBuffer.Corrupt("attribute value count mismatch");
        var values = new float[numValues * 3];
        Span<float> v = stackalloc float[3];
        for (int i = 0; i < numValues; i++)
        {
            box.QuantizedOctahedralCoordsToUnitVector(src[2 * i], src[2 * i + 1], v);
            values[3 * i] = v[0]; values[3 * i + 1] = v[1]; values[3 * i + 2] = v[2];
        }
        Attribute.Values = values;
    }
}
