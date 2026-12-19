// Ported from Draco (https://github.com/google/draco): compression/decode.cc,
// compression/point_cloud/point_cloud_decoder.cc, compression/mesh/mesh_decoder.cc,
// mesh_sequential_decoder.cc, mesh_edgebreaker_decoder.cc, mesh_edgebreaker_decoder_impl.cc
// (CreateAttributesDecoder), metadata/metadata_decoder.cc.
// Copyright 2016 The Draco Authors. Licensed under the Apache License, Version 2.0 (see docs/notices/draco.txt).
// C# port and modifications for TarazedCad.

namespace TarazedCad.Compression.Draco;

/// <summary>
/// Decoder for Draco-compressed triangle meshes (as used by glTF's KHR_draco_mesh_compression): bitstream versions
/// 2.0–2.2, sequential and edgebreaker (standard and valence) connectivity, every attribute prediction scheme current
/// encoders emit plus the deprecated multi-parallelogram one, quantization and octahedron normal transforms.
/// Point and face order match Google's reference decoder. Point clouds and pre-2.0 streams are rejected with
/// <see cref="NotSupportedException"/>; malformed data throws <see cref="InvalidDataException"/>.
/// </summary>
public static class DracoDecoder
{
    private const int MeshSequentialEncoding = 0, MeshEdgebreakerEncoding = 1;
    private const int EdgebreakerStandard = 0, EdgebreakerPredictive = 1, EdgebreakerValence = 2;

    /// <summary>True when the bytes start with the Draco signature.</summary>
    public static bool IsDraco(ReadOnlySpan<byte> data) => data.Length >= 5 && data[..5].SequenceEqual("DRACO"u8);

    /// <summary>
    /// Decodes a complete Draco mesh buffer (the bytes referenced by a glTF KHR_draco_mesh_compression primitive).
    /// The stages are: header, optional metadata (skipped), connectivity (sequential or edgebreaker), then the
    /// attribute values, which are predicted from already decoded neighbours and corrected by entropy-coded
    /// residuals.
    /// </summary>
    public static DracoMesh Decode(ReadOnlySpan<byte> data)
    {
        try
        {
            return DecodeCore(data.ToArray());
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException
                                      or DivideByZeroException or ArgumentException and not ArgumentNullException)
        {
            // Safety net: the decoder checks counts and indices explicitly, so this indicates an inconsistency the
            // checks did not anticipate.
            throw new InvalidDataException($"Corrupt Draco data: inconsistent indices or sizes ({e.GetType().Name}: {e.Message}).", e);
        }
        catch (OutOfMemoryException e)
        {
            throw new InvalidDataException("Draco data declares more geometry than can be decoded in the available memory.", e);
        }
    }

    private static DracoMesh DecodeCore(byte[] bytes)
    {
        var b = new DracoBuffer(bytes);
        if (!IsDraco(bytes)) throw new InvalidDataException("Not a Draco buffer (missing DRACO signature).");
        b.Advance(5);
        // Header after the 5-byte "DRACO" signature: version major and minor, geometry type (0 point cloud, 1
        // triangle mesh), encoding method (0 sequential, 1 edgebreaker), then 16-bit flags (0x8000 = metadata
        // present).
        byte major = b.ReadByte("header"), minor = b.ReadByte("header");
        byte encoderType = b.ReadByte("header"), method = b.ReadByte("header");
        ushort flags = b.ReadUInt16("header");
        if (encoderType == 0) throw new NotSupportedException("Draco point clouds are not supported; expected a triangle mesh.");
        if (encoderType != 1) throw new InvalidDataException($"Corrupt Draco data: unknown geometry type {encoderType}.");
        if (major != 2 || minor > 2)
            throw new NotSupportedException($"Draco bitstream version {major}.{minor} is not supported (versions 2.0 to 2.2 are).");
        b.Version = DracoBuffer.V(major, minor);
        DracoTrace.Note($"bitstream-{major}.{minor}");
        if ((flags & 0x8000) != 0) { DracoTrace.Note("metadata"); SkipGeometryMetadata(b); }

        var ctx = new DracoDecodeContext { Buffer = b };
        if (method == MeshSequentialEncoding)
        {
            DracoTrace.Note("sequential");
            DecodeSequentialConnectivity(ctx, bytes.Length);
        }
        else if (method == MeshEdgebreakerEncoding)
        {
            byte traversal = b.ReadByte("edgebreaker traversal type");
            if (traversal == EdgebreakerPredictive) throw new NotSupportedException("Draco: the deprecated predictive edgebreaker traversal is not supported.");
            if (traversal != EdgebreakerStandard && traversal != EdgebreakerValence) throw DracoBuffer.Corrupt($"unknown edgebreaker traversal {traversal}");
            DracoTrace.Note(traversal == EdgebreakerValence ? "edgebreaker-valence" : "edgebreaker-standard");
            var eb = new EdgebreakerDecoder(b, traversal == EdgebreakerValence, bytes.Length);
            eb.DecodeConnectivity();
            ctx.Edgebreaker = eb;
            ctx.Faces = eb.Faces;
            ctx.NumPoints = eb.NumPoints;
        }
        else throw DracoBuffer.Corrupt($"unknown mesh encoding method {method}");

        DecodePointAttributes(ctx);
        return BuildMesh(ctx);
    }

    // ---- Connectivity ----

    private static void DecodeSequentialConnectivity(DracoDecodeContext ctx, long dataLength)
    {
        var b = ctx.Buffer;
        bool v22 = b.Version >= DracoBuffer.V(2, 2);
        uint numFaces = v22 ? b.ReadVarUInt32("face count") : b.ReadUInt32("face count");
        uint numPoints = v22 ? b.ReadVarUInt32("point count") : b.ReadUInt32("point count");
        if ((ulong)numFaces > 0xFFFFFFFFul / 3) throw DracoBuffer.Corrupt("too many faces");
        if (numFaces > b.Remaining / 3) throw DracoBuffer.Corrupt($"{numFaces} faces cannot fit in the remaining data");
        if (numPoints > 256 * dataLength + 65536) throw DracoBuffer.Corrupt($"{numPoints} points cannot fit in {dataLength} bytes");
        byte connectivityMethod = b.ReadByte("connectivity method");
        int numIndices = (int)numFaces * 3;
        var faces = new int[numIndices];
        DracoTrace.Note(connectivityMethod == 0 ? "indices-compressed" : "indices-raw");
        if (connectivityMethod == 0)
        {
            var encoded = new uint[numIndices];
            DracoSymbols.Decode(numIndices, 1, b, encoded);
            int last = 0;
            for (int i = 0; i < numIndices; i++)
            {
                uint e = encoded[i];
                // Compressed sequential indices are deltas from the previous index in sign-magnitude form: the low
                // bit is the sign, the rest the magnitude.
                int diff = (int)(e >> 1);
                if ((e & 1) != 0)
                {
                    if (diff > last) throw DracoBuffer.Corrupt("negative point index");
                    diff = -diff;
                }
                else if (diff > int.MaxValue - last) throw DracoBuffer.Corrupt("point index overflow");
                int value = diff + last;
                if (value < 0 || (uint)value >= numPoints) throw DracoBuffer.Corrupt("point index out of range");
                faces[i] = value;
                last = value;
            }
        }
        else
        {
            for (int i = 0; i < numIndices; i++)
            {
                uint val;
                // Raw indices use the narrowest width that can hold the point count: 1, 2 or 4 bytes, or from 2.2 a
                // varint for counts from 2^16 up to 2^21.
                if (numPoints < 256) val = b.ReadByte("face indices");
                else if (numPoints < (1 << 16)) val = b.ReadUInt16("face indices");
                else if (numPoints < (1 << 21) && v22) val = b.ReadVarUInt32("face indices");
                else val = b.ReadUInt32("face indices");
                if (val >= numPoints) throw DracoBuffer.Corrupt("point index out of range");
                faces[i] = (int)val;
            }
        }
        ctx.Faces = faces;
        ctx.NumPoints = (int)numPoints;
    }

    // ---- Attributes ----

    private static void DecodePointAttributes(DracoDecodeContext ctx)
    {
        var b = ctx.Buffer;
        // Attributes are grouped into decoders, each with its own traversal order of the points. The stream stores
        // every decoder's attribute descriptions before any values; the attribute-to-decoder map built in between
        // lets a prediction scheme find another attribute's decoded values (normal and UV prediction read positions).
        byte numDecoders = b.ReadByte("attribute decoder count");
        for (int i = 0; i < numDecoders; i++) ctx.Decoders.Add(CreateAttributesDecoder(ctx, i));
        foreach (var d in ctx.Decoders) d.DecodeAttributesDecoderData(b);
        ctx.AttributeToDecoder = new int[ctx.Attributes.Count];
        for (int i = 0; i < ctx.Decoders.Count; i++)
            foreach (int attId in ctx.Decoders[i].AttributeIds) ctx.AttributeToDecoder[attId] = i;
        foreach (var d in ctx.Decoders) d.DecodeAttributes(b);
    }

    private static AttributesDecoder CreateAttributesDecoder(DracoDecodeContext ctx, int decoderId)
    {
        var eb = ctx.Edgebreaker;
        if (eb == null) return new AttributesDecoder(ctx, new LinearSequencer(ctx.NumPoints));

        var b = ctx.Buffer;
        // Edgebreaker decoders name the connectivity they traverse: -1 = the position mesh, otherwise one of the
        // per-attribute seam connectivities decoded with the edgebreaker data. Element type 0 = values per vertex,
        // 1 = values per corner (attributes with seams).
        sbyte attDataId = b.ReadSByte("attribute data id");
        byte decoderType = b.ReadByte("attribute element type");
        if (attDataId >= 0)
        {
            if (attDataId >= eb.AttributeData.Length) throw DracoBuffer.Corrupt("attribute data id out of range");
            if (eb.AttributeData[attDataId].DecoderId >= 0) throw DracoBuffer.Corrupt("attribute data used twice");
            eb.AttributeData[attDataId].DecoderId = decoderId;
        }
        else
        {
            if (eb.PosDataDecoderId >= 0) throw DracoBuffer.Corrupt("position connectivity used twice");
            eb.PosDataDecoderId = decoderId;
        }
        byte traversalMethod = b.ReadByte("traversal method");
        if (traversalMethod >= 2) throw DracoBuffer.Corrupt($"unknown traversal method {traversalMethod}");

        PointsSequencer sequencer;
        if (decoderType == 0) // MESH_VERTEX_ATTRIBUTE
        {
            EncodingData encoding;
            if (attDataId < 0) encoding = eb.PosEncoding;
            else
            {
                encoding = eb.AttributeData[attDataId].Encoding;
                eb.AttributeData[attDataId].IsConnectivityUsed = false;
            }
            DracoTrace.Note(traversalMethod == 1 ? "traversal-prediction-degree" : "traversal-depth-first");
            sequencer = new MeshTraversalSequencer(ctx, eb.Corners, encoding, traversalMethod == 1);
        }
        else
        {
            if (traversalMethod != 0) throw DracoBuffer.Corrupt("corner attributes need depth-first traversal");
            if (attDataId < 0) throw DracoBuffer.Corrupt("corner attribute without attribute connectivity");
            var ad = eb.AttributeData[attDataId];
            DracoTrace.Note("attribute-seam-connectivity");
            sequencer = new MeshTraversalSequencer(ctx, ad.Connectivity.Table, ad.Encoding, false);
        }
        return new AttributesDecoder(ctx, sequencer);
    }

    private static DracoMesh BuildMesh(DracoDecodeContext ctx)
    {
        int numPoints = ctx.NumPoints;
        var list = new List<DracoAttribute>(ctx.Attributes.Count);
        foreach (var a in ctx.Attributes)
        {
            int comps = a.Components;
            var values = new float[(long)numPoints * comps];
            var src = a.Values;
            for (int p = 0; p < numPoints; p++)
            {
                // Map gives each point's index into the attribute's value array (several points can share a value);
                // without a map the attribute has one value per point.
                int v = a.Map == null ? p : a.Map[p];
                if (v < 0 || (long)(v + 1) * comps > src.Length) continue; // point without a value
                Array.Copy(src, v * comps, values, p * comps, comps);
            }
            list.Add(new DracoAttribute
            {
                UniqueId = (int)a.UniqueId,
                Type = (DracoAttributeType)a.Type,
                Components = comps,
                DataType = a.DataType,
                Normalized = a.Normalized,
                Values = values,
            });
        }
        return new DracoMesh { VertexCount = numPoints, Indices = ctx.Faces, Attributes = list };
    }

    // ---- Metadata (parsed and skipped) ----

    private static void SkipGeometryMetadata(DracoBuffer b)
    {
        uint numAttMetadata = b.ReadVarUInt32("metadata");
        if (numAttMetadata > b.Remaining) throw DracoBuffer.Corrupt("attribute metadata count exceeds the data size");
        for (uint i = 0; i < numAttMetadata; i++)
        {
            b.ReadVarUInt32("metadata attribute id");
            SkipMetadata(b);
        }
        SkipMetadata(b);
    }

    private static void SkipMetadata(DracoBuffer b)
    {
        const int maxLevel = 1000;
        // Depth-first walk; each frame counts the sub-metadata still to read at one nesting level.
        var frames = new Stack<(uint Remaining, int Level)>();
        SkipMetadataBody(b, frames, 0);
        while (frames.Count > 0)
        {
            var (remaining, level) = frames.Pop();
            if (remaining == 0) continue;
            frames.Push((remaining - 1, level));
            if (level > maxLevel) throw DracoBuffer.Corrupt("metadata nested too deeply");
            SkipName(b);
            SkipMetadataBody(b, frames, level + 1);
        }
    }

    private static void SkipMetadataBody(DracoBuffer b, Stack<(uint, int)> frames, int childLevel)
    {
        uint numEntries = b.ReadVarUInt32("metadata entry count");
        for (uint i = 0; i < numEntries; i++)
        {
            SkipName(b);
            uint size = b.ReadVarUInt32("metadata entry size");
            if (size == 0) throw DracoBuffer.Corrupt("empty metadata entry");
            b.ReadBlock(size, "metadata entry");
        }
        uint numSub = b.ReadVarUInt32("sub-metadata count");
        if (numSub > b.Remaining) throw DracoBuffer.Corrupt("sub-metadata count exceeds the data size");
        if (numSub > 0) frames.Push((numSub, childLevel));
    }

    private static void SkipName(DracoBuffer b)
    {
        byte len = b.ReadByte("metadata name");
        b.ReadBlock(len, "metadata name");
    }
}
