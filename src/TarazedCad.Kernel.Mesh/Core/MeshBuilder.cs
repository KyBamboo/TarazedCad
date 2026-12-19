using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>
/// Incremental constructor for <see cref="MeshSolid"/>s. Vertices are welded within a lump; separate
/// lumps (started with <see cref="BeginLump"/>) never share vertices, so touching solids stay separate.
/// </summary>
internal sealed class MeshBuilder
{
    private readonly List<Vec3d> _pos = new();
    private readonly List<int> _tris = new();
    private readonly List<int> _tf = new();
    private readonly List<FaceInfo> _faces = new();
    private VertexWelder _welder;
    private readonly double _weldTol;
    private int _lumpStart;
    private readonly List<int> _lumpTriStarts = new() { 0 };

    public MeshBuilder(double weldTolerance)
    {
        _weldTol = weldTolerance;
        _welder = new VertexWelder(weldTolerance);
    }

    public int FaceCount => _faces.Count;
    public int TriangleCount => _tf.Count;
    public IReadOnlyList<Vec3d> Positions => _pos;

    /// <summary>Starts a new lump: later vertices never weld to earlier ones.</summary>
    public void BeginLump()
    {
        if (_pos.Count == _lumpStart) return;
        _welder = new VertexWelder(_weldTol);
        _lumpStart = _pos.Count;
        _lumpTriStarts.Add(_tf.Count);
    }

    public int AddFace(FaceInfo f) { _faces.Add(f); return _faces.Count - 1; }

    public FaceInfo GetFace(int i) => _faces[i];
    public void SetFace(int i, FaceInfo f) => _faces[i] = f;

    /// <summary>
    /// Index of the vertex at <paramref name="p"/>: an existing vertex of the current lump within the weld tolerance,
    /// or a new one. Welder indices are local to the lump, hence the offset.
    /// </summary>
    public int AddVertex(Vec3d p)
    {
        var local = _welder.Add(p);
        int idx = _lumpStart + local;
        if (idx == _pos.Count) _pos.Add(p);
        return idx;
    }

    public void AddTriangle(int a, int b, int c, int face)
    {
        if (a == b || b == c || a == c) return;
        _tris.Add(a); _tris.Add(b); _tris.Add(c); _tf.Add(face);
    }

    /// <summary>Adds a quad a-b-c-d (counter-clockwise) as two triangles split along the shorter diagonal.</summary>
    public void AddQuad(int a, int b, int c, int d, int face)
    {
        if (Vec3d.DistanceSquared(_pos[a], _pos[c]) <= Vec3d.DistanceSquared(_pos[b], _pos[d]))
        { AddTriangle(a, b, c, face); AddTriangle(a, c, d, face); }
        else
        { AddTriangle(a, b, d, face); AddTriangle(b, c, d, face); }
    }

    /// <summary>
    /// Triangulates planar loops (given as vertex ids, any orientation; holes inside outers) lying in
    /// <paramref name="frame"/>'s plane and emits triangles facing +frame.Z (or −Z when <paramref name="flip"/>).
    /// </summary>
    public bool AddPlanarRegion(Frame3d frame, IReadOnlyList<IReadOnlyList<int>> loops, int face, bool flip)
    {
        var polys = loops.Select(l => (IReadOnlyList<PolyVertex>)l.Select(id => new PolyVertex(frame.ToLocal(_pos[id]), id)).ToList()).ToList();
        var tris = new List<int>();
        if (!Triangulator.TryTriangulate(polys, tris)) return false;
        for (int i = 0; i < tris.Count; i += 3)
        {
            if (flip) AddTriangle(tris[i], tris[i + 2], tris[i + 1], face);
            else AddTriangle(tris[i], tris[i + 1], tris[i + 2], face);
        }
        return true;
    }

    /// <summary>Triangulates loops given with explicit 2D coordinates (counter-clockwise in 2D = facing "up" unless flipped).</summary>
    public bool AddRegion2D(IReadOnlyList<IReadOnlyList<PolyVertex>> loops, int face, bool flip)
    {
        var tris = new List<int>();
        if (!Triangulator.TryTriangulate(loops, tris)) return false;
        for (int i = 0; i < tris.Count; i += 3)
        {
            if (flip) AddTriangle(tris[i], tris[i + 2], tris[i + 1], face);
            else AddTriangle(tris[i], tris[i + 1], tris[i + 2], face);
        }
        return true;
    }

    /// <summary>Flips the winding of every triangle added so far.</summary>
    public void FlipAll()
    {
        for (int t = 0; t < _tris.Count; t += 3) (_tris[t + 1], _tris[t + 2]) = (_tris[t + 2], _tris[t + 1]);
    }

    /// <summary>Signed volume of the triangles added so far.</summary>
    public double SignedVolume()
    {
        double v = 0;
        for (int t = 0; t < _tris.Count; t += 3)
            v += Vec3d.Dot(_pos[_tris[t]], Vec3d.Cross(_pos[_tris[t + 1]], _pos[_tris[t + 2]]));
        return v / 6;
    }

    /// <summary>
    /// Finishes the solid. With <paramref name="orientOutward"/> each lump whose volume is negative is
    /// flipped. Planar face metadata is re-derived from the triangles so plane normals always point out
    /// of the material; faces left without triangles are dropped.
    /// </summary>
    public MeshSolid Build(MeshKernel kernel, bool orientOutward = true, bool detectPlanes = true)
    {
        var tris = _tris.ToArray();
        if (orientOutward)
        {
            // Per lump: a negative signed volume (Σ a · (b × c)) means the triangles face inwards; flip them all.
            var starts = new List<int>(_lumpTriStarts) { _tf.Count };
            for (int l = 0; l + 1 < starts.Count; l++)
            {
                double v = 0;
                for (int t = starts[l]; t < starts[l + 1]; t++)
                    v += Vec3d.Dot(_pos[tris[3 * t]], Vec3d.Cross(_pos[tris[3 * t + 1]], _pos[tris[3 * t + 2]]));
                if (v < 0)
                    for (int t = starts[l]; t < starts[l + 1]; t++) (tris[3 * t + 1], tris[3 * t + 2]) = (tris[3 * t + 2], tris[3 * t + 1]);
            }
        }
        return Finish(kernel, _pos.ToArray(), tris, _tf.ToArray(), _faces.ToArray(), detectPlanes);
    }

    /// <summary>Compacts faces and vertices and fixes planar metadata. Shared by every operation that makes solids.</summary>
    public static MeshSolid Finish(MeshKernel kernel, Vec3d[] pos, int[] tris, int[] tf, FaceInfo[] faces, bool detectPlanes)
    {
        int nt = tf.Length;
        // Drop degenerate (repeated index) triangles.
        var keep = new List<int>(nt);
        for (int t = 0; t < nt; t++)
        {
            int a = tris[3 * t], b = tris[3 * t + 1], c = tris[3 * t + 2];
            if (a != b && b != c && a != c && tf[t] >= 0) keep.Add(t);
        }
        // Face normals / areas.
        var nsum = new Vec3d[faces.Length];
        var used = new bool[faces.Length];
        foreach (var t in keep)
        {
            var a = pos[tris[3 * t]]; var b = pos[tris[3 * t + 1]]; var c = pos[tris[3 * t + 2]];
            nsum[tf[t]] += Vec3d.Cross(b - a, c - a);
            used[tf[t]] = true;
        }
        var faceMap = new int[faces.Length];
        var newFaces = new List<FaceInfo>();
        for (int f = 0; f < faces.Length; f++)
        {
            if (!used[f]) { faceMap[f] = -1; continue; }
            var info = faces[f];
            if (info.Kind == SurfaceKind.Plane || (detectPlanes && info.Kind == SurfaceKind.Other))
                info = FixPlane(info, f, nsum[f], pos, tris, tf, keep, info.Kind == SurfaceKind.Plane);
            faceMap[f] = newFaces.Count;
            newFaces.Add(info);
        }
        var vmap = new int[pos.Length];
        Array.Fill(vmap, -1);
        var newPos = new List<Vec3d>();
        var newTris = new int[keep.Count * 3];
        var newTf = new int[keep.Count];
        for (int i = 0; i < keep.Count; i++)
        {
            int t = keep[i];
            for (int k = 0; k < 3; k++)
            {
                int v = tris[3 * t + k];
                if (vmap[v] < 0) { vmap[v] = newPos.Count; newPos.Add(pos[v]); }
                newTris[3 * i + k] = vmap[v];
            }
            newTf[i] = faceMap[tf[t]];
        }
        return new MeshSolid(kernel, newPos.ToArray(), newTris, newTf, newFaces.ToArray());
    }

    /// <summary>Recomputes plane metadata from the face's triangles; for Other faces converts to Plane when flat.</summary>
    private static FaceInfo FixPlane(FaceInfo info, int f, Vec3d nsum, Vec3d[] pos, int[] tris, int[] tf, List<int> keep, bool isPlane)
    {
        var n = nsum.Normalized();
        if (n.IsZero()) return info;
        Vec3d origin = default; bool have = false;
        double maxDev = 0; double extent = 0; Vec3d first = default;
        foreach (var t in keep)
        {
            if (tf[t] != f) continue;
            for (int k = 0; k < 3; k++)
            {
                var p = pos[tris[3 * t + k]];
                if (!have) { first = p; have = true; origin = p; }
                maxDev = Math.Max(maxDev, Math.Abs(Vec3d.Dot(p - first, n)));
                extent = Math.Max(extent, Vec3d.Distance(p, first));
            }
        }
        // An "Other" face counts as flat when no vertex is more than 1e-9 × its extent (at least 1e-9 mm) off the plane
        // through its first vertex. A known plane keeps its stored normal when it agrees with the triangles (within
        // about 4.5e-5 rad, sign fixed to point outward) and its stored origin when that is still on the plane.
        if (!isPlane)
        {
            if (maxDev > Math.Max(1e-9, 1e-9 * extent)) return info;
            return FaceInfo.Plane(origin, n) with { Color = info.Color, Name = info.Name };
        }
        var dir = info.Direction;
        if (!dir.IsZero() && Math.Abs(Vec3d.Dot(dir.Normalized(), n)) > 1 - 1e-9)
            dir = Vec3d.Dot(dir, n) > 0 ? dir.Normalized() : -dir.Normalized();
        else dir = n;
        var o = info.Origin;
        if (!have || Math.Abs(Vec3d.Dot(o - origin, dir)) > Math.Max(1e-7, 1e-9 * extent)) o = origin;
        return info with { Origin = o, Direction = dir };
    }
}
