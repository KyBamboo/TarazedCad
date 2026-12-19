// Ported from Draco (https://github.com/google/draco): compression/mesh/mesh_edgebreaker_decoder_impl.{h,cc},
// mesh_edgebreaker_traversal_decoder.h, mesh_edgebreaker_traversal_valence_decoder.h, mesh_edgebreaker_shared.h.
// Copyright 2016 The Draco Authors. Licensed under the Apache License, Version 2.0 (see docs/notices/draco.txt).
// C# port and modifications for TarazedCad.

namespace TarazedCad.Compression.Draco;

/// <summary>Per-attribute data carried by the edgebreaker connectivity (attribute seams and encoding order).</summary>
internal sealed class EdgebreakerAttributeData
{
    public int DecoderId = -1;
    public AttributeCornerTable Connectivity = null!;
    public bool IsConnectivityUsed = true;
    public readonly EncodingData Encoding = new();
    public readonly List<int> SeamCorners = new();
}

/// <summary>Draco's MeshAttributeIndicesEncodingData: the order in which attribute values were encoded.</summary>
internal sealed class EncodingData
{
    public readonly List<int> ValueToCorner = new();   // encoded_attribute_value_index_to_corner_map
    public int[] VertexToValue = Array.Empty<int>();   // vertex_to_encoded_attribute_value_index_map
    public int NumValues;

    public void Init(int numVertices) => VertexToValue = new int[numVertices];
}

// Edgebreaker (Rossignac, 1999) codes a mesh's connectivity as a traversal that visits every triangle once and labels
// each with one of five symbols, C, L, E, R or S, according to how it touches the region visited so far; that costs
// about 2 bits per triangle and no explicit indices. Draco decodes the symbols in reverse order ("Spirale Reversi"),
// rebuilding the triangles into a corner table. Vertex numbers come out in decode order; the attribute decoders later
// map them to points.
/// <summary>Decodes edgebreaker-coded connectivity (standard and valence traversal, bitstream 2.0–2.2).</summary>
internal sealed class EdgebreakerDecoder
{
    // EdgebreakerTopologyBitPattern
    // Standard traversal bit codes, read least significant bit first: C is the single bit 0; the others are a 1
    // followed by two more bits (S 001, L 011, R 101, E 111 as values).
    private const uint TopologyC = 0x0, TopologyS = 0x1, TopologyL = 0x3, TopologyR = 0x5, TopologyE = 0x7, TopologyInvalid = 0x9;
    private static readonly uint[] SymbolToTopology = { TopologyC, TopologyS, TopologyL, TopologyR, TopologyE };

    private readonly DracoBuffer _buffer;      // the decoder's main buffer
    private readonly ushort _version;
    private readonly bool _valence;
    private readonly long _dataLength;

    public CornerTable Corners = null!;
    public EdgebreakerAttributeData[] AttributeData = Array.Empty<EdgebreakerAttributeData>();
    public readonly EncodingData PosEncoding = new();
    public int PosDataDecoderId = -1;
    public int[] Faces = Array.Empty<int>();   // corner -> point
    public int NumPoints;

    private bool[] _isVertHole = Array.Empty<bool>();
    private int _numFaces;
    private long _traversalSize;
    // Topology splits record where an S symbol (which joins two open regions in reverse decoding) attaches: the
    // encoder symbol ids of the split and of the source face, and which edge (left or right) of the source face
    // continues.
    private readonly List<(uint Split, uint Source, uint Edge)> _topologySplits = new();

    // Traversal decoder state.
    private DracoBuffer _travBuffer = null!, _symbolBuffer = null!, _startFaceBuffer = null!;
    private RAnsBitDecoder _startFaceDecoder;
    private RAnsBitDecoder[] _seamDecoders = Array.Empty<RAnsBitDecoder>();
    // Valence state.
    // Valence traversal: instead of bits, each symbol is taken from one of six lists chosen by the valence (number of
    // edges seen so far, clamped to 2-7) of the vertex at the active corner's next corner. The symbol that follows
    // depends strongly on that valence, so each list is more predictable and entropy-codes better.
    private int[] _vertexValences = Array.Empty<int>();
    private uint _lastSymbol = unchecked((uint)-1);
    private int _activeContext = -1;
    private const int MinValence = 2, MaxValence = 7;
    private uint[][] _contextSymbols = Array.Empty<uint[]>();
    private int[] _contextCounters = Array.Empty<int>();

    public EdgebreakerDecoder(DracoBuffer buffer, bool valence, long dataLength)
    {
        _buffer = buffer;
        _version = buffer.Version;
        _valence = valence;
        _dataLength = dataLength;
    }

    private static InvalidDataException Corrupt(string what) => DracoBuffer.Corrupt("edgebreaker connectivity: " + what);

    public void DecodeConnectivity()
    {
        var b = _buffer;
        if (_version < DracoBuffer.V(2, 2)) b.ReadVarUInt32("edgebreaker new vertex count"); // num_new_vertices (unused)
        // The counts are checked against each other and against the data size before anything is allocated, so a
        // corrupt header cannot make the decoder allocate huge tables.
        uint numEncodedVertices = b.ReadVarUInt32("edgebreaker vertex count");
        uint numFaces = b.ReadVarUInt32("edgebreaker face count");
        if (numFaces > int.MaxValue / 3) throw Corrupt("too many faces");
        if (numFaces > 256 * _dataLength + 65536) throw Corrupt($"{numFaces} faces cannot fit in {_dataLength} bytes");
        if (numEncodedVertices > numFaces * 3) throw Corrupt("more vertices than corners");
        ulong minFaceEdges = 3ul * numFaces / 2;
        ulong maxVertexEdges = (ulong)numEncodedVertices * (numEncodedVertices - 1) / 2;
        if (numEncodedVertices == 0 ? numFaces > 0 : maxVertexEdges < minFaceEdges) throw Corrupt("too few vertices for the face count");
        byte numAttributeData = b.ReadByte("attribute data count");
        uint numEncodedSymbols = b.ReadVarUInt32("edgebreaker symbol count");
        if (numFaces < numEncodedSymbols) throw Corrupt("more symbols than faces");
        uint maxEncodedFaces = numEncodedSymbols + numEncodedSymbols / 3;
        if (numFaces > maxEncodedFaces) throw Corrupt("face count does not match the symbol count");
        uint numSplitSymbols = b.ReadVarUInt32("edgebreaker split symbol count");
        if (numSplitSymbols > numEncodedSymbols) throw Corrupt("more split symbols than symbols");

        AttributeData = new EdgebreakerAttributeData[numAttributeData];
        for (int i = 0; i < numAttributeData; i++) AttributeData[i] = new EdgebreakerAttributeData();
        // The two regions an S symbol joins were decoded with separate copies of one vertex, so decoding creates one
        // extra vertex per split symbol (merged away again by the S), hence the extra slots.
        int numVerticesTotal = (int)(numEncodedVertices + numSplitSymbols);
        _numFaces = (int)numFaces;

        long topologySplitDecodedBytes = -1;
        if (_version < DracoBuffer.V(2, 2))
        {
            uint encodedConnectivitySize = b.ReadVarUInt32("connectivity size");
            if (encodedConnectivitySize == 0 || encodedConnectivitySize > b.Remaining) throw Corrupt("bad connectivity size");
            var events = b.Clone();
            events.Init(b.HeadAbs + encodedConnectivitySize, b.Remaining - encodedConnectivitySize, _version);
            topologySplitDecodedBytes = DecodeHoleAndTopologySplitEvents(events);
        }
        else DecodeHoleAndTopologySplitEvents(b);

        // traversal_decoder_.Init + Start
        _travBuffer = b.Clone();
        _travBuffer.Init(b.HeadAbs, b.Remaining, _version);
        DracoBuffer traversalEnd = StartTraversal(numVerticesTotal, numAttributeData);

        // Check that the symbol data can hold the declared symbols before allocating the connectivity: every
        // standard symbol takes at least one bit, and every valence symbol but the first comes from a context.
        if (_valence)
        {
            long available = 1;
            foreach (int n in _contextCounters) available += n;
            if (numEncodedSymbols > available) throw Corrupt("fewer valence symbols than declared");
            _vertexValences = new int[numVerticesTotal];
        }
        else if (numEncodedSymbols > 8 * _traversalSize + 8) throw Corrupt("fewer traversal symbols than declared");
        Corners = new CornerTable((int)numFaces, numVerticesTotal);
        _isVertHole = new bool[numVerticesTotal];
        Array.Fill(_isVertHole, true);

        int numConnectivityVerts = DecodeConnectivity((int)numEncodedSymbols);

        b.Init(traversalEnd.HeadAbs, traversalEnd.Remaining, _version);
        if (_version < DracoBuffer.V(2, 2)) b.Advance(topologySplitDecodedBytes);

        if (AttributeData.Length > 0)
        {
            bool legacy = _version < DracoBuffer.V(2, 1);
            for (int c = 0; c < Corners.NumCorners; c += 3) DecodeAttributeConnectivitiesOnFace(c, legacy);
        }

        foreach (var ad in AttributeData)
        {
            ad.Connectivity = new AttributeCornerTable(Corners);
            foreach (int c in ad.SeamCorners) ad.Connectivity.AddSeamEdge(c);
            ad.Connectivity.RecomputeVertices();
        }
        PosEncoding.Init(Corners.NumVertices);
        foreach (var ad in AttributeData) ad.Encoding.Init(Math.Max(ad.Connectivity.NumVertices, Corners.NumVertices));
        AssignPointsToCorners(numConnectivityVerts);
    }

    // ---- Traversal decoder (MeshEdgebreakerTraversalDecoder / ...ValenceDecoder) ----

    // Traversal data layout: the symbol bit sequence (standard, or valence before 2.2), the start-face configuration
    // bits, one rANS bit decoder per attribute for its seam flags, then (valence only) the six context symbol lists.
    private DracoBuffer StartTraversal(int numVertices, int numAttributeData)
    {
        if (!_valence || _version < DracoBuffer.V(2, 2)) DecodeTraversalSymbols();
        DecodeStartFaces();
        _seamDecoders = new RAnsBitDecoder[numAttributeData];
        for (int i = 0; i < numAttributeData; i++) _seamDecoders[i].StartDecoding(_travBuffer);
        var outBuffer = _travBuffer.Clone();
        if (!_valence) return outBuffer;

        if (_version < DracoBuffer.V(2, 2))
        {
            uint numSplitSymbols = outBuffer.ReadVarUInt32("valence split symbol count");
            if (numSplitSymbols >= (uint)numVertices) throw Corrupt("bad valence split symbol count");
            sbyte mode = outBuffer.ReadSByte("valence coding mode");
            if (mode != 0) throw Corrupt($"unknown valence coding mode {mode}");
        }
        int numUnique = MaxValence - MinValence + 1;
        _contextSymbols = new uint[numUnique][];
        _contextCounters = new int[numUnique];
        for (int i = 0; i < numUnique; i++)
        {
            uint numSymbols = outBuffer.ReadVarUInt32("valence context size");
            if (numSymbols > (uint)_numFaces) throw Corrupt("valence context larger than the face count");
            _contextSymbols[i] = new uint[numSymbols];
            if (numSymbols > 0)
            {
                DracoSymbols.Decode((int)numSymbols, 1, outBuffer, _contextSymbols[i]);
                _contextCounters[i] = (int)numSymbols;
            }
        }
        return outBuffer;
    }

    private void DecodeTraversalSymbols()
    {
        _symbolBuffer = _travBuffer.Clone();
        ulong traversalSize = _symbolBuffer.StartBitDecoding(true);
        _travBuffer = _symbolBuffer.Clone();
        if (traversalSize > (ulong)_travBuffer.Remaining) throw Corrupt("traversal data larger than the buffer");
        _travBuffer.Advance((long)traversalSize);
        _traversalSize = (long)traversalSize;
    }

    private void DecodeStartFaces()
    {
        if (_version < DracoBuffer.V(2, 2))
        {
            _startFaceBuffer = _travBuffer.Clone();
            ulong size = _startFaceBuffer.StartBitDecoding(true);
            _travBuffer = _startFaceBuffer.Clone();
            if (size > (ulong)_travBuffer.Remaining) throw Corrupt("start face data larger than the buffer");
            _travBuffer.Advance((long)size);
        }
        else _startFaceDecoder.StartDecoding(_travBuffer);
    }

    private bool DecodeStartFaceConfiguration() =>
        _version < DracoBuffer.V(2, 2) ? _startFaceBuffer.DecodeLeastSignificantBits32(1) != 0 : _startFaceDecoder.DecodeNextBit();

    private uint DecodeStandardSymbol()
    {
        uint symbol = _symbolBuffer.DecodeLeastSignificantBits32(1);
        if (symbol == TopologyC) return symbol;
        uint suffix = _symbolBuffer.DecodeLeastSignificantBits32(2);
        return symbol | (suffix << 1);
    }

    private uint DecodeSymbol()
    {
        if (!_valence) return DecodeStandardSymbol();
        if (_activeContext != -1)
        {
            int counter = --_contextCounters[_activeContext];
            if (counter < 0) return TopologyInvalid;
            uint symbolId = _contextSymbols[_activeContext][counter];
            if (symbolId > 4) return TopologyInvalid;
            _lastSymbol = SymbolToTopology[symbolId];
        }
        else _lastSymbol = _version < DracoBuffer.V(2, 2) ? DecodeStandardSymbol() : TopologyE;
        return _lastSymbol;
    }

    // Valence bookkeeping: add the edges the new triangle gave each of its vertices (depending on the symbol), then
    // choose the context for the next symbol from the valence of the vertex after the active corner.
    private void NewActiveCornerReached(int corner)
    {
        if (!_valence) return;
        var ct = Corners;
        int next = CornerTable.Next(corner), prev = CornerTable.Previous(corner);
        var val = _vertexValences;
        switch (_lastSymbol)
        {
            case TopologyC:
            case TopologyS:
                val[ct.Vertex(next)] += 1;
                val[ct.Vertex(prev)] += 1;
                break;
            case TopologyR:
                val[ct.Vertex(corner)] += 1;
                val[ct.Vertex(next)] += 1;
                val[ct.Vertex(prev)] += 2;
                break;
            case TopologyL:
                val[ct.Vertex(corner)] += 1;
                val[ct.Vertex(next)] += 2;
                val[ct.Vertex(prev)] += 1;
                break;
            case TopologyE:
                val[ct.Vertex(corner)] += 2;
                val[ct.Vertex(next)] += 2;
                val[ct.Vertex(prev)] += 2;
                break;
        }
        int activeValence = val[ct.Vertex(next)];
        int clamped = activeValence < MinValence ? MinValence : activeValence > MaxValence ? MaxValence : activeValence;
        _activeContext = clamped - MinValence;
    }

    private void MergeVertices(int dest, int source)
    {
        if (_valence) _vertexValences[dest] += _vertexValences[source];
    }

    // ---- Events ----

    // Split events are delta coded: each source symbol id is relative to the previous one and each split id is given
    // as a distance back from its source. One bit per event (two before 2.2, of which only the low one is used) gives
    // the edge.
    private long DecodeHoleAndTopologySplitEvents(DracoBuffer b)
    {
        uint numTopologySplits = b.ReadVarUInt32("topology split count");
        if (numTopologySplits > 0)
        {
            if (numTopologySplits > (uint)_numFaces) throw Corrupt("more topology splits than faces");
            DracoTrace.Note("topology-split");
            uint lastSource = 0;
            for (uint i = 0; i < numTopologySplits; i++)
            {
                uint source = unchecked(b.ReadVarUInt32("topology split") + lastSource);
                uint delta = b.ReadVarUInt32("topology split");
                if (delta > source) throw Corrupt("bad topology split");
                _topologySplits.Add((source - delta, source, 0));
                lastSource = source;
            }
            b.StartBitDecoding(false);
            int bits = _version < DracoBuffer.V(2, 2) ? 2 : 1;
            for (int i = 0; i < _topologySplits.Count; i++)
            {
                uint edge = b.DecodeLeastSignificantBits32(bits);
                var e = _topologySplits[i];
                _topologySplits[i] = (e.Split, e.Source, edge & 1);
            }
            b.EndBitDecoding();
        }
        if (_version < DracoBuffer.V(2, 1))
        {
            uint numHoleEvents = b.ReadVarUInt32("hole event count");
            for (uint i = 0; i < numHoleEvents; i++) b.ReadVarUInt32("hole event"); // not used by the decoder
        }
        return b.DecodedSize;
    }

    private bool IsTopologySplit(int encoderSymbolId, out uint faceEdge, out int encoderSplitSymbolId)
    {
        faceEdge = 0; encoderSplitSymbolId = 0;
        if (_topologySplits.Count == 0) return false;
        var back = _topologySplits[^1];
        if (back.Source > (uint)encoderSymbolId) { encoderSplitSymbolId = -1; return true; }
        if (back.Source != (uint)encoderSymbolId) return false;
        faceEdge = back.Edge;
        encoderSplitSymbolId = (int)back.Split;
        _topologySplits.RemoveAt(_topologySplits.Count - 1);
        return true;
    }

    // ---- Main symbol traversal ----

    // Reverse edgebreaker decoding. The active stack holds one corner per open region; the edge opposite that corner
    // is where the next triangle attaches. E starts a new region with a triangle of three new vertices; R and L
    // attach a triangle with one new vertex; C attaches a triangle that closes the gap between the active edge and
    // the next boundary edge (no new vertex); S joins two regions (top of the stack and the corner below or from a
    // split), merging two vertices into one.
    private int DecodeConnectivity(int numSymbols)
    {
        var ct = Corners;
        var activeStack = new List<int>();
        var splitActiveCorners = new Dictionary<int, int>();
        var invalidVertices = new List<int>();
        bool removeInvalidVertices = AttributeData.Length == 0;
        int maxNumVertices = _isVertHole.Length;
        int numFaces = 0;
        for (int symbolId = 0; symbolId < numSymbols; symbolId++)
        {
            int face = numFaces++;
            bool checkTopologySplit = false;
            uint symbol = DecodeSymbol();
            if (symbol == TopologyC)
            {
                if (activeStack.Count == 0) throw Corrupt("C symbol with an empty stack");
                int cornerA = activeStack[^1];
                int vertexX = ct.Vertex(CornerTable.Next(cornerA));
                int cornerB = CornerTable.Next(ct.LeftMostCorner(vertexX));
                if (cornerA == cornerB) throw Corrupt("degenerate C symbol");
                if (ct.Opposite(cornerA) >= 0 || ct.Opposite(cornerB) >= 0) throw Corrupt("C symbol on an interior edge");
                int corner = 3 * face;
                ct.SetOppositeCorners(cornerA, corner + 1);
                ct.SetOppositeCorners(cornerB, corner + 2);
                int vertAPrev = ct.Vertex(CornerTable.Previous(cornerA));
                int vertBNext = ct.Vertex(CornerTable.Next(cornerB));
                if (vertexX == vertAPrev || vertexX == vertBNext) throw Corrupt("degenerate C face");
                ct.MapCornerToVertex(corner, vertexX);
                ct.MapCornerToVertex(corner + 1, vertBNext);
                ct.MapCornerToVertex(corner + 2, vertAPrev);
                ct.SetLeftMostCorner(vertAPrev, corner + 2);
                _isVertHole[vertexX] = false;
                activeStack[^1] = corner;
            }
            else if (symbol == TopologyR || symbol == TopologyL)
            {
                if (activeStack.Count == 0) throw Corrupt("R/L symbol with an empty stack");
                int cornerA = activeStack[^1];
                if (ct.Opposite(cornerA) >= 0) throw Corrupt("R/L symbol on an interior edge");
                int corner = 3 * face;
                int oppCorner, cornerL, cornerR;
                if (symbol == TopologyR) { oppCorner = corner + 2; cornerL = corner + 1; cornerR = corner; }
                else { oppCorner = corner + 1; cornerL = corner; cornerR = corner + 2; }
                ct.SetOppositeCorners(oppCorner, cornerA);
                int newVert = ct.AddNewVertex();
                if (ct.NumVertices > maxNumVertices) throw Corrupt("too many vertices");
                ct.MapCornerToVertex(oppCorner, newVert);
                ct.SetLeftMostCorner(newVert, oppCorner);
                int vertexR = ct.Vertex(CornerTable.Previous(cornerA));
                ct.MapCornerToVertex(cornerR, vertexR);
                ct.SetLeftMostCorner(vertexR, cornerR);
                ct.MapCornerToVertex(cornerL, ct.Vertex(CornerTable.Next(cornerA)));
                activeStack[^1] = corner;
                checkTopologySplit = true;
            }
            else if (symbol == TopologyS)
            {
                if (activeStack.Count == 0) throw Corrupt("S symbol with an empty stack");
                int cornerB = activeStack[^1];
                activeStack.RemoveAt(activeStack.Count - 1);
                if (splitActiveCorners.TryGetValue(symbolId, out int splitCorner)) activeStack.Add(splitCorner);
                if (activeStack.Count == 0) throw Corrupt("S symbol with an empty stack");
                int cornerA = activeStack[^1];
                if (cornerA == cornerB) throw Corrupt("degenerate S symbol");
                if (ct.Opposite(cornerA) >= 0 || ct.Opposite(cornerB) >= 0) throw Corrupt("S symbol on an interior edge");
                int corner = 3 * face;
                ct.SetOppositeCorners(cornerA, corner + 2);
                ct.SetOppositeCorners(cornerB, corner + 1);
                int vertexP = ct.Vertex(CornerTable.Previous(cornerA));
                ct.MapCornerToVertex(corner, vertexP);
                ct.MapCornerToVertex(corner + 1, ct.Vertex(CornerTable.Next(cornerA)));
                int vertBPrev = ct.Vertex(CornerTable.Previous(cornerB));
                ct.MapCornerToVertex(corner + 2, vertBPrev);
                ct.SetLeftMostCorner(vertBPrev, corner + 2);
                int cornerN = CornerTable.Next(cornerB);
                int vertexN = ct.Vertex(cornerN);
                MergeVertices(vertexP, vertexN);
                ct.SetLeftMostCorner(vertexP, ct.LeftMostCorner(vertexN));
                int firstCorner = cornerN;
                int guard = ct.NumCorners;
                while (cornerN >= 0)
                {
                    ct.MapCornerToVertex(cornerN, vertexP);
                    cornerN = ct.SwingLeft(cornerN);
                    if (cornerN == firstCorner || --guard < 0) throw Corrupt("cyclic S symbol fan");
                }
                ct.MakeVertexIsolated(vertexN);
                if (removeInvalidVertices) invalidVertices.Add(vertexN);
                activeStack[^1] = corner;
            }
            else if (symbol == TopologyE)
            {
                int corner = 3 * face;
                int firstVert = ct.AddNewVertex();
                ct.MapCornerToVertex(corner, firstVert);
                ct.MapCornerToVertex(corner + 1, ct.AddNewVertex());
                ct.MapCornerToVertex(corner + 2, ct.AddNewVertex());
                if (ct.NumVertices > maxNumVertices) throw Corrupt("too many vertices");
                ct.SetLeftMostCorner(firstVert, corner);
                ct.SetLeftMostCorner(firstVert + 1, corner + 1);
                ct.SetLeftMostCorner(firstVert + 2, corner + 2);
                activeStack.Add(corner);
                checkTopologySplit = true;
            }
            else throw Corrupt($"invalid symbol {symbol}");

            NewActiveCornerReached(activeStack[^1]);

            if (checkTopologySplit)
            {
                // Symbols are decoded in reverse of the encoder's order, so encoder and decoder ids are mirrored. A
                // split that starts at this face is remembered so the matching S symbol, decoded later, can push its
                // corner onto the stack.
                int encoderSymbolId = numSymbols - symbolId - 1;
                while (IsTopologySplit(encoderSymbolId, out uint splitEdge, out int encoderSplitSymbolId))
                {
                    if (encoderSplitSymbolId < 0) throw Corrupt("bad split symbol id");
                    int actTopCorner = activeStack[^1];
                    int newActiveCorner = splitEdge == 1 ? CornerTable.Next(actTopCorner) : CornerTable.Previous(actTopCorner);
                    int decoderSplitSymbolId = numSymbols - encoderSplitSymbolId - 1;
                    splitActiveCorners[decoderSplitSymbolId] = newActiveCorner;
                }
            }
        }
        if (ct.NumVertices > maxNumVertices) throw Corrupt("too many vertices");

        // Every region left on the stack is either an open boundary (bit 0) or was the encoder's first triangle of a
        // closed component (bit 1), which fills the remaining three-edge hole.
        // Decode start faces (interior configurations that close a component).
        while (activeStack.Count > 0)
        {
            int corner = activeStack[^1];
            activeStack.RemoveAt(activeStack.Count - 1);
            bool interiorFace = DecodeStartFaceConfiguration();
            if (!interiorFace) continue;
            if (numFaces >= ct.NumFaces) throw Corrupt("more faces than declared");
            int cornerA = corner;
            int vertN = ct.Vertex(CornerTable.Next(cornerA));
            int cornerB = CornerTable.Next(ct.LeftMostCorner(vertN));
            int vertX = ct.Vertex(CornerTable.Next(cornerB));
            int cornerC = CornerTable.Next(ct.LeftMostCorner(vertX));
            if (corner == cornerB || corner == cornerC || cornerB == cornerC) throw Corrupt("degenerate start face");
            if (ct.Opposite(corner) >= 0 || ct.Opposite(cornerB) >= 0 || ct.Opposite(cornerC) >= 0) throw Corrupt("start face on an interior edge");
            int vertP = ct.Vertex(CornerTable.Next(cornerC));
            int face = numFaces++;
            int newCorner = 3 * face;
            ct.SetOppositeCorners(newCorner, corner);
            ct.SetOppositeCorners(newCorner + 1, cornerB);
            ct.SetOppositeCorners(newCorner + 2, cornerC);
            ct.MapCornerToVertex(newCorner, vertX);
            ct.MapCornerToVertex(newCorner + 1, vertP);
            ct.MapCornerToVertex(newCorner + 2, vertN);
            for (int ci = 0; ci < 3; ci++) _isVertHole[ct.Vertex(newCorner + ci)] = false;
        }
        if (numFaces != ct.NumFaces) throw Corrupt($"decoded {numFaces} faces, expected {ct.NumFaces}");

        // Compact the vertex numbering: each vertex merged away by an S symbol is replaced by the current last
        // vertex, whose fan is renumbered. Only done without attribute data, which is what the reference decoder
        // does.
        int numVertices = ct.NumVertices;
        foreach (int invalidVert in invalidVertices)
        {
            int srcVert = numVertices - 1;
            while (ct.LeftMostCorner(srcVert) < 0)
            {
                srcVert = --numVertices - 1;
                if (srcVert < 0) throw Corrupt("no valid vertices left");
            }
            if (srcVert < invalidVert) continue;
            // VertexCornersIterator over src_vert
            int start = ct.LeftMostCorner(srcVert);
            int c = start;
            bool left = true;
            int guard = ct.NumCorners + 2;
            while (c >= 0)
            {
                if (--guard < 0) throw Corrupt("vertex fan does not close");
                if (ct.Vertex(c) != srcVert) throw Corrupt("inconsistent vertex fan");
                ct.MapCornerToVertex(c, invalidVert);
                if (left)
                {
                    c = ct.SwingLeft(c);
                    if (c < 0) { c = ct.SwingRight(start); left = false; }
                    else if (c == start) c = -1;
                }
                else c = ct.SwingRight(c);
            }
            ct.SetLeftMostCorner(invalidVert, ct.LeftMostCorner(srcVert));
            ct.MakeVertexIsolated(srcVert);
            _isVertHole[invalidVert] = _isVertHole[srcVert];
            _isVertHole[srcVert] = false;
            numVertices--;
        }
        return numVertices;
    }

    // Seam flags: a mesh boundary edge is a seam for every attribute; each interior edge gets one rANS bit per
    // attribute, read once from the face that comes first (or from both faces in pre-2.1 streams).
    private void DecodeAttributeConnectivitiesOnFace(int corner, bool legacy)
    {
        var ct = Corners;
        int c0 = corner, c1 = CornerTable.Next(corner), c2 = CornerTable.Previous(corner);
        int srcFace = corner / 3;
        for (int k = 0; k < 3; k++)
        {
            int c = k == 0 ? c0 : k == 1 ? c1 : c2;
            int opp = ct.Opposite(c);
            if (opp < 0)
            {
                foreach (var ad in AttributeData) ad.SeamCorners.Add(c);
                continue;
            }
            if (!legacy && opp / 3 < srcFace) continue;
            for (int i = 0; i < AttributeData.Length; i++)
                if (_seamDecoders[i].DecodeNextBit()) AttributeData[i].SeamCorners.Add(c);
        }
    }

    // A point is one combination of a position vertex and every attribute's value. Walk each vertex's fan (starting
    // just past an attribute seam if it has one) and start a new point whenever any attribute changes across an edge.
    private void AssignPointsToCorners(int numConnectivityVerts)
    {
        var ct = Corners;
        Faces = new int[ct.NumCorners];
        if (AttributeData.Length == 0)
        {
            for (int c = 0; c < ct.NumCorners; c++) Faces[c] = ct.Vertex(c);
            NumPoints = numConnectivityVerts;
            return;
        }
        int numPoints = 0;
        int guardMax = ct.NumCorners + 2;
        for (int v = 0; v < ct.NumVertices; v++)
        {
            int c = ct.LeftMostCorner(v);
            if (c < 0) continue;
            int dedupFirst = c;
            if (!_isVertHole[v])
            {
                foreach (var ad in AttributeData)
                {
                    if (!ad.Connectivity.IsCornerOnSeam(c)) continue;
                    int vertId = ad.Connectivity.Vertex(c);
                    int actC = ct.SwingRight(c);
                    bool seamFound = false;
                    int guard = guardMax;
                    while (actC != c)
                    {
                        if (actC < 0 || --guard < 0) throw Corrupt("open vertex fan on an interior vertex");
                        if (ad.Connectivity.Vertex(actC) != vertId) { dedupFirst = actC; seamFound = true; break; }
                        actC = ct.SwingRight(actC);
                    }
                    if (seamFound) break;
                }
            }
            c = dedupFirst;
            Faces[c] = numPoints++;
            int prevC = c;
            c = ct.SwingRight(c);
            int guard2 = guardMax;
            while (c >= 0 && c != dedupFirst)
            {
                if (--guard2 < 0) throw Corrupt("vertex fan does not close");
                bool attributeSeam = false;
                foreach (var ad in AttributeData)
                {
                    if (ad.Connectivity.Vertex(c) != ad.Connectivity.Vertex(prevC)) { attributeSeam = true; break; }
                }
                Faces[c] = attributeSeam ? numPoints++ : Faces[prevC];
                prevC = c;
                c = ct.SwingRight(c);
            }
        }
        NumPoints = numPoints;
    }
}
