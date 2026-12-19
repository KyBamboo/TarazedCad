// Ported from Draco (https://github.com/google/draco): mesh/corner_table.{h,cc},
// mesh/mesh_attribute_corner_table.{h,cc}, mesh/corner_table_iterators.h.
// Copyright 2016 The Draco Authors. Licensed under the Apache License, Version 2.0 (see docs/notices/draco.txt).
// C# port and modifications for TarazedCad.

namespace TarazedCad.Compression.Draco;

// Terms: a corner is one vertex slot of one triangle (three per face, numbered face * 3 + 0..2 in winding order). The
// opposite of corner c is the corner facing c across the edge that does not touch c, in the neighbouring triangle; -1
// there means the edge is on a boundary. Swinging moves from a corner to the corner of the same vertex in the next
// triangle around that vertex, which walks the vertex's fan of triangles.
/// <summary>
/// Corner table (Rossignac's corner data structure) as used by Draco. Corner c belongs to face c / 3; -1 is the
/// invalid corner/vertex. The same class also holds an attribute's seam-aware connectivity (Draco's
/// MeshAttributeCornerTable) in materialised form: opposites across seams are -1 and vertices are attribute
/// vertices.
/// </summary>
internal sealed class CornerTable
{
    public int[] CornerToVertex;
    public int[] OppositeCorners;
    public int[] VertexCorners;   // left-most corner of each vertex
    public int NumVertices;

    public CornerTable(int numFaces, int reserveVertices)
    {
        CornerToVertex = new int[numFaces * 3];
        OppositeCorners = new int[numFaces * 3];
        Array.Fill(CornerToVertex, -1);
        Array.Fill(OppositeCorners, -1);
        VertexCorners = new int[Math.Max(4, Math.Min(reserveVertices, numFaces * 3 + 4))];
    }

    public CornerTable(int[] cornerToVertex, int[] opposite, int[] vertexCorners, int numVertices)
    {
        CornerToVertex = cornerToVertex; OppositeCorners = opposite; VertexCorners = vertexCorners; NumVertices = numVertices;
    }

    public int NumCorners => CornerToVertex.Length;
    public int NumFaces => CornerToVertex.Length / 3;

    // Next/Previous step around the same triangle; negative (invalid) corners pass through unchanged.
    public static int Next(int c) => c < 0 ? c : (c % 3 == 2 ? c - 2 : c + 1);
    public static int Previous(int c) => c < 0 ? c : (c % 3 == 0 ? c + 2 : c - 1);
    public int Opposite(int c) => c < 0 ? -1 : OppositeCorners[c];
    public int Vertex(int c) => c < 0 ? -1 : CornerToVertex[c];
    public int LeftMostCorner(int v) => VertexCorners[v];
    public int SwingRight(int c) => Previous(Opposite(Previous(c)));
    public int SwingLeft(int c) => Next(Opposite(Next(c)));
    public int GetLeftCorner(int c) => c < 0 ? -1 : Opposite(Previous(c));
    public int GetRightCorner(int c) => c < 0 ? -1 : Opposite(Next(c));

    // A vertex's left-most corner is the start of its fan; if swinging left from it fails, the fan is open, so the
    // vertex is on a mesh boundary.
    public bool IsOnBoundary(int v)
    {
        int c = LeftMostCorner(v);
        if (c < 0) return true;
        return SwingLeft(c) < 0;
    }

    public void SetOppositeCorners(int c0, int c1) { OppositeCorners[c0] = c1; OppositeCorners[c1] = c0; }
    public void MapCornerToVertex(int c, int v) => CornerToVertex[c] = v;
    public void SetLeftMostCorner(int v, int c) { if (v >= 0) VertexCorners[v] = c; }
    public void MakeVertexIsolated(int v) => VertexCorners[v] = -1;

    public int AddNewVertex()
    {
        if (NumVertices == VertexCorners.Length) Array.Resize(ref VertexCorners, VertexCorners.Length * 2);
        VertexCorners[NumVertices] = -1;
        return NumVertices++;
    }
}

/// <summary>Seam-aware connectivity of one attribute (Draco's MeshAttributeCornerTable).</summary>
// A seam is an edge across which an attribute is discontinuous (for example a UV cut, or a hard edge in the normals):
// the two triangles share a position but not the attribute value. Treating seam edges as boundaries splits each
// position vertex into one attribute vertex per run of triangles between seams.
internal sealed class AttributeCornerTable
{
    private readonly CornerTable _base;
    private readonly bool[] _isEdgeOnSeam;
    private readonly bool[] _isVertexOnSeam;
    private int[] _cornerToVertex = Array.Empty<int>();
    private int[] _leftMost = Array.Empty<int>();
    private int _numVertices;

    /// <summary>The attribute connectivity as a plain corner table (valid after <see cref="RecomputeVertices"/>).</summary>
    public CornerTable Table { get; private set; } = null!;

    public AttributeCornerTable(CornerTable baseTable)
    {
        _base = baseTable;
        _isEdgeOnSeam = new bool[baseTable.NumCorners];
        _isVertexOnSeam = new bool[baseTable.NumVertices];
    }

    public bool IsCornerOnSeam(int c) => _isVertexOnSeam[_base.Vertex(c)];

    public void AddSeamEdge(int c)
    {
        _isEdgeOnSeam[c] = true;
        _isVertexOnSeam[_base.Vertex(CornerTable.Next(c))] = true;
        _isVertexOnSeam[_base.Vertex(CornerTable.Previous(c))] = true;
        int opp = _base.Opposite(c);
        if (opp >= 0)
        {
            _isEdgeOnSeam[opp] = true;
            _isVertexOnSeam[_base.Vertex(CornerTable.Next(opp))] = true;
            _isVertexOnSeam[_base.Vertex(CornerTable.Previous(opp))] = true;
        }
    }

    private int Opposite(int c) => c < 0 || _isEdgeOnSeam[c] ? -1 : _base.Opposite(c);
    private int SwingLeft(int c) => CornerTable.Next(Opposite(CornerTable.Next(c)));

    /// <summary>RecomputeVerticesInternal&lt;false&gt;: assigns attribute vertices by walking each vertex fan and
    /// splitting it at seam edges.</summary>
    public void RecomputeVertices()
    {
        int numCorners = _base.NumCorners;
        _cornerToVertex = new int[numCorners];
        Array.Fill(_cornerToVertex, -1);
        _leftMost = new int[Math.Max(4, _base.NumVertices)];
        _numVertices = 0;
        for (int v = 0; v < _base.NumVertices; v++)
        {
            int c = _base.LeftMostCorner(v);
            if (c < 0) continue;
            // Start at the fan's first triangle: for a seam vertex, swing left until a seam stops the walk; then
            // swing right round the fan, starting a new attribute vertex every time a seam edge is crossed.
            int firstVertId = _numVertices;
            AddVertex(-1);
            int firstC = c;
            if (_isVertexOnSeam[v])
            {
                int actC = SwingLeft(firstC);
                int guard = numCorners;
                while (actC >= 0)
                {
                    firstC = actC;
                    actC = SwingLeft(actC);
                    if (actC == c || --guard < 0) throw DracoBuffer.Corrupt("cyclic attribute seam");
                }
            }
            _cornerToVertex[firstC] = firstVertId;
            _leftMost[firstVertId] = firstC;
            int act = _base.SwingRight(firstC);
            int guard2 = numCorners;
            while (act >= 0 && act != firstC)
            {
                if (--guard2 < 0) throw DracoBuffer.Corrupt("corner fan does not close");
                if (_isEdgeOnSeam[CornerTable.Next(act)])
                {
                    firstVertId = _numVertices;
                    AddVertex(act);
                }
                _cornerToVertex[act] = firstVertId;
                act = _base.SwingRight(act);
            }
        }
        var opposite = new int[numCorners];
        for (int i = 0; i < numCorners; i++) opposite[i] = _isEdgeOnSeam[i] ? -1 : _base.OppositeCorners[i];
        Table = new CornerTable(_cornerToVertex, opposite, _leftMost, _numVertices);
    }

    private void AddVertex(int leftMostCorner)
    {
        if (_numVertices == _leftMost.Length) Array.Resize(ref _leftMost, _leftMost.Length * 2);
        _leftMost[_numVertices++] = leftMostCorner;
    }

    public int Vertex(int c) => _cornerToVertex[c];
    public int NumVertices => _numVertices;
}
