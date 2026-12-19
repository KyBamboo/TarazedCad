using System.Text;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

public sealed partial class MeshKernel
{
    // ------------------------------------------------------------------ FromMesh

    /// <summary>
    /// Builds a shape from a closed triangle mesh. Vertices are welded; when the mesh carries face information it is used,
    /// otherwise coplanar connected triangles become planar faces and the remaining smooth patches become free-form faces.
    /// </summary>
    public Shape FromMesh(ShapeMesh mesh)
    {
        if (mesh == null || mesh.Indices.Count < 3) throw new KernelException("The mesh has no triangles.");
        var bounds = Box3d.Empty;
        foreach (var p in mesh.Positions) bounds.Add(p);
        double tol = WeldTol(bounds);
        var welder = new VertexWelder(tol, mesh.Positions.Count);
        var map = new int[mesh.Positions.Count];
        for (int i = 0; i < map.Length; i++) map[i] = welder.Add(mesh.Positions[i]);
        bool haveFaces = mesh.Faces.Count > 0 && mesh.TriangleFace.Count == mesh.TriangleCount && mesh.TriangleFace.All(f => f >= 0 && f < mesh.Faces.Count);
        var tris = new List<int>(); var tf = new List<int>();
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int a = map[mesh.Indices[3 * t]], b = map[mesh.Indices[3 * t + 1]], c = map[mesh.Indices[3 * t + 2]];
            if (a == b || b == c || a == c) continue;
            tris.Add(a); tris.Add(b); tris.Add(c);
            tf.Add(haveFaces ? mesh.TriangleFace[t] : 0);
        }
        if (tf.Count == 0) throw new KernelException("The mesh has only degenerate triangles.");
        var pts = welder.Points;
        MeshRepair.CancelFolds(tris, tf);
        var probe = new MeshSolid(this, pts.ToArray(), tris.ToArray(), tf.ToArray(), new[] { FaceInfo.Other() }.Concat(Enumerable.Repeat(FaceInfo.Other(), Math.Max(0, tf.Max()))).ToArray());
        if (probe.Topology.MisorientedEdges > 0) FixWinding(tris);
        if (!new MeshSolid(this, pts.ToArray(), tris.ToArray(), tf.ToArray(), probe.Faces).Topology.IsClosedManifold)
        {
            // Small defects (a missing triangle, hairline gaps) are repaired; anything bigger is not a solid.
            MeshRepair.Run(pts, tris, tf, 64, tol * 8);
            var again = new MeshSolid(this, pts.ToArray(), tris.ToArray(), tf.ToArray(), probe.Faces).Topology;
            if (!again.IsClosedManifold)
                throw new KernelException($"The mesh is not a closed solid ({again.OpenEdges} open, {again.NonManifoldEdges} non-manifold, {again.MisorientedEdges} inconsistently oriented edges).");
        }
        var pos = pts.ToArray();
        FaceInfo[] faces;
        if (haveFaces) faces = mesh.Faces.Select(FaceInfo.FromMeshFace).ToArray();
        else
        {
            var tmp = new MeshSolid(this, pos, tris.ToArray(), tf.ToArray(), new[] { FaceInfo.Other() });
            faces = GroupFaces(tmp, bounds.Diagonal, tf);
        }
        var solid = MeshBuilder.Finish(this, pos, tris.ToArray(), tf.ToArray(), faces, true);
        return SolidOps.OrientOutward(this, solid);
    }

    /// <summary>Makes the winding of edge-connected triangles consistent (flood fill over manifold edges).</summary>
    private static void FixWinding(List<int> tris)
    {
        int nt = tris.Count / 3;
        var edgeTris = new Dictionary<long, List<int>>(LongComparer.Instance);
        static long UK(int a, int b) => ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
        for (int t = 0; t < nt; t++)
            for (int k = 0; k < 3; k++)
            {
                var key = UK(tris[3 * t + k], tris[3 * t + (k + 1) % 3]);
                if (!edgeTris.TryGetValue(key, out var l)) edgeTris[key] = l = new List<int>(2);
                l.Add(t);
            }
        static bool HasDirected(List<int> tris, int t, int u, int v)
        {
            for (int k = 0; k < 3; k++) if (tris[3 * t + k] == u && tris[3 * t + (k + 1) % 3] == v) return true;
            return false;
        }
        var seen = new bool[nt];
        var queue = new Queue<int>();
        for (int seed = 0; seed < nt; seed++)
        {
            if (seen[seed]) continue;
            seen[seed] = true; queue.Enqueue(seed);
            while (queue.Count > 0)
            {
                int t = queue.Dequeue();
                for (int k = 0; k < 3; k++)
                {
                    int u = tris[3 * t + k], v = tris[3 * t + (k + 1) % 3];
                    var l = edgeTris[UK(u, v)];
                    if (l.Count != 2) continue;
                    int o = l[0] == t ? l[1] : l[0];
                    if (seen[o]) continue;
                    if (HasDirected(tris, o, u, v)) (tris[3 * o + 1], tris[3 * o + 2]) = (tris[3 * o + 2], tris[3 * o + 1]);
                    seen[o] = true; queue.Enqueue(o);
                }
            }
        }
    }

    private static FaceInfo[] GroupFaces(MeshSolid s, double diag, List<int> tf)
    {
        int nt = s.TriangleCount;
        var topo = s.Topology;
        var normals = new Vec3d[nt];
        for (int t = 0; t < nt; t++) normals[t] = s.TriCross(t).Normalized();
        double planeTol = Math.Max(1e-9, diag * 1e-6);
        var group = new int[nt]; Array.Fill(group, -1);
        var groupSizes = new List<int>(); var groupSeed = new List<int>();
        var stack = new Stack<int>();
        for (int seed = 0; seed < nt; seed++)
        {
            if (group[seed] >= 0 || normals[seed].IsZero()) continue;
            int g = groupSizes.Count; int size = 0;
            var (p0, _, _) = s.Tri(seed); var n0 = normals[seed];
            stack.Push(seed); group[seed] = g;
            while (stack.Count > 0)
            {
                int t = stack.Pop(); size++;
                for (int k = 0; k < 3; k++)
                {
                    int nb = topo.Neighbor[3 * t + k];
                    if (nb < 0 || group[nb] >= 0 || normals[nb].IsZero()) continue;
                    if (Vec3d.Dot(n0, normals[nb]) < 1 - 1e-6) continue;
                    var (a, b, c) = s.Tri(nb);
                    if (Math.Abs(Vec3d.Dot(n0, a - p0)) > planeTol || Math.Abs(Vec3d.Dot(n0, b - p0)) > planeTol || Math.Abs(Vec3d.Dot(n0, c - p0)) > planeTol) continue;
                    group[nb] = g; stack.Push(nb);
                }
            }
            groupSizes.Add(size); groupSeed.Add(seed);
        }
        // Small groups merge into smooth free-form patches.
        var faceOf = new int[nt]; Array.Fill(faceOf, -1);
        var infos = new List<FaceInfo>();
        var bigFace = new Dictionary<int, int>();
        for (int t = 0; t < nt; t++)
        {
            int g = group[t];
            if (g < 0) { faceOf[t] = -2; continue; }
            if (groupSizes[g] > 2)
            {
                if (!bigFace.TryGetValue(g, out var f))
                {
                    f = infos.Count; bigFace[g] = f;
                    var seed = groupSeed[g];
                    infos.Add(FaceInfo.Plane(s.Tri(seed).A, normals[seed]));
                }
                faceOf[t] = f;
            }
        }
        double cosSmooth = Math.Cos(MathX.Rad(25));
        for (int seed = 0; seed < nt; seed++)
        {
            if (faceOf[seed] != -1) continue;
            int f = infos.Count; infos.Add(FaceInfo.Other());
            stack.Push(seed); faceOf[seed] = f;
            while (stack.Count > 0)
            {
                int t = stack.Pop();
                for (int k = 0; k < 3; k++)
                {
                    int nb = topo.Neighbor[3 * t + k];
                    if (nb < 0 || faceOf[nb] != -1) continue;
                    if (Vec3d.Dot(normals[t], normals[nb]) < cosSmooth) continue;
                    faceOf[nb] = f; stack.Push(nb);
                }
            }
        }
        for (int t = 0; t < nt; t++)
        {
            if (faceOf[t] < 0) { faceOf[t] = infos.Count; infos.Add(FaceInfo.Other()); }
            tf[t] = faceOf[t];
        }
        return infos.ToArray();
    }

    // ------------------------------------------------------------------ binary serialisation

    private const uint Magic = 0x4D585041; // "APXM"
    private const int FormatVersion = 1;

    public byte[] Serialize(Shape shape)
    {
        var s = S(shape);
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
        {
            w.Write(Magic); w.Write(FormatVersion);
            w.Write(s.P.Length); w.Write(s.TriangleCount); w.Write(s.Faces.Length);
            foreach (var p in s.P) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
            foreach (var i in s.T) w.Write(i);
            foreach (var f in s.TF) w.Write(f);
            foreach (var f in s.Faces)
            {
                w.Write((int)f.Kind);
                w.Write(f.Origin.X); w.Write(f.Origin.Y); w.Write(f.Origin.Z);
                w.Write(f.Direction.X); w.Write(f.Direction.Y); w.Write(f.Direction.Z);
                w.Write(f.Radius); w.Write(f.Radius2);
                w.Write(f.Color.HasValue);
                if (f.Color is { } c) { w.Write(c.R); w.Write(c.G); w.Write(c.B); w.Write(c.A); }
                w.Write(f.Name != null);
                if (f.Name != null) w.Write(f.Name);
            }
        }
        return ms.ToArray();
    }

    public Shape Deserialize(byte[] data)
    {
        try
        {
            using var ms = new MemoryStream(data);
            using var r = new BinaryReader(ms, Encoding.UTF8);
            if (r.ReadUInt32() != Magic) throw new KernelException("Not a mesh-kernel shape (bad signature).");
            int version = r.ReadInt32();
            if (version != FormatVersion) throw new KernelException($"Unsupported mesh-kernel shape version {version}.");
            int nv = r.ReadInt32(), nt = r.ReadInt32(), nf = r.ReadInt32();
            if (nv < 0 || nt < 0 || nf < 0 || (long)nv * 24 + (long)nt * 16 > data.Length) throw new KernelException("Corrupt mesh-kernel shape (bad counts).");
            var pos = new Vec3d[nv];
            for (int i = 0; i < nv; i++) pos[i] = new Vec3d(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
            var tris = new int[nt * 3];
            for (int i = 0; i < tris.Length; i++) { tris[i] = r.ReadInt32(); if ((uint)tris[i] >= (uint)nv) throw new KernelException("Corrupt mesh-kernel shape (vertex index out of range)."); }
            var tf = new int[nt];
            for (int i = 0; i < nt; i++) { tf[i] = r.ReadInt32(); if ((uint)tf[i] >= (uint)nf) throw new KernelException("Corrupt mesh-kernel shape (face index out of range)."); }
            var faces = new FaceInfo[nf];
            for (int i = 0; i < nf; i++)
            {
                var kind = (SurfaceKind)r.ReadInt32();
                var o = new Vec3d(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
                var d = new Vec3d(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
                double rad = r.ReadDouble(), rad2 = r.ReadDouble();
                ColorRgba? color = r.ReadBoolean() ? new ColorRgba(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()) : null;
                string? name = r.ReadBoolean() ? r.ReadString() : null;
                faces[i] = new FaceInfo(kind, o, d, rad, rad2) { Color = color, Name = name };
            }
            return new MeshSolid(this, pos, tris, tf, faces);
        }
        catch (EndOfStreamException e) { throw new KernelException("Corrupt mesh-kernel shape (truncated data).", e); }
        catch (IOException e) { throw new KernelException("Corrupt mesh-kernel shape.", e); }
    }

    // ------------------------------------------------------------------ STEP (delegated)

    public ImportedDocument ImportStep(string path, TessellationOptions tessellation)
    {
        if (_stepImporter == null) throw new KernelException("STEP import is not available: no STEP reader was supplied to the mesh kernel.");
        var doc = _stepImporter(path, tessellation);
        void Visit(ImportedNode node)
        {
            foreach (var body in node.Bodies)
            {
                if (body.Mesh == null || body.Mesh.IsEmpty) continue;
                try { body.Shape = FromMesh(body.Mesh); }
                catch (KernelException e) { doc.Warnings.Add($"Body '{body.Name}' could not be converted to a solid: {e.Message}"); }
            }
            foreach (var c in node.Children) Visit(c);
        }
        foreach (var root in doc.Roots) Visit(root);
        return doc;
    }

    public void ExportStep(string path, IReadOnlyList<ExportItem> items)
    {
        if (_stepExporter == null) throw new KernelException("STEP export is not available: no STEP writer was supplied to the mesh kernel.");
        _stepExporter(path, items);
    }

    // ------------------------------------------------------------------ face profile

    public PlanarProfile FaceProfile(Shape shape, int face)
    {
        var s = S(shape);
        if (face < 0 || face >= s.FaceCount) throw new KernelException($"Face index {face} is out of range (0..{s.FaceCount - 1}).");
        var info = s.Faces[face];
        if (!info.IsPlane) throw new KernelException($"Face {face} is not planar; only planar faces can be turned into a profile.");
        var topo = s.Topology;
        // Boundary half-edges of the face, oriented with the face interior on the left (outer loops CCW seen from outside).
        var next = new Dictionary<int, List<int>>();
        for (int t = 0; t < s.TriangleCount; t++)
        {
            if (s.TF[t] != face) continue;
            for (int k = 0; k < 3; k++)
            {
                int n = topo.Neighbor[3 * t + k];
                if (n >= 0 && s.TF[n] == face) continue;
                int u = s.T[3 * t + k], v = s.T[3 * t + (k + 1) % 3];
                if (!next.TryGetValue(u, out var l)) next[u] = l = new List<int>(1);
                l.Add(v);
            }
        }
        if (next.Count == 0) throw new KernelException($"Face {face} has no boundary.");
        var loops3 = new List<List<Vec3d>>();
        foreach (var start in next.Keys.OrderBy(k => k).ToList())
        {
            while (next[start].Count > 0)
            {
                var ids = new List<int> { start };
                int cur = start;
                while (true)
                {
                    var outs = next[cur];
                    if (outs.Count == 0) break;
                    int nxt = outs[0]; outs.RemoveAt(0);
                    if (nxt == start) break;
                    ids.Add(nxt); cur = nxt;
                    if (!next.ContainsKey(cur)) break;
                }
                if (ids.Count >= 3) loops3.Add(ids.Select(i => s.P[i]).ToList());
            }
        }
        if (loops3.Count == 0) throw new KernelException($"Face {face} has no closed boundary loop.");
        var normal = info.Direction;
        var frame = Frame3d.FromNormal(loops3[0][0], normal);
        var polys = new List<List<Vec2d>>();
        foreach (var l3 in loops3)
        {
            var p2 = l3.Select(frame.ToLocal).ToList();
            polys.Add(MergeCollinear(p2));
        }
        polys.RemoveAll(p => p.Count < 3);
        var outers = new List<(List<Vec2d> poly, double area)>();
        var holes = new List<List<Vec2d>>();
        foreach (var p in polys)
        {
            double a = Polygon2d.SignedArea(p);
            if (a > 0) outers.Add((p, a)); else holes.Add(p);
        }
        if (outers.Count == 0) throw new KernelException($"Face {face} has no outer boundary.");
        var regionHoles = outers.Select(_ => new List<Loop2d>()).ToList();
        foreach (var h in holes)
        {
            int owner = -1; double best = double.MaxValue;
            for (int i = 0; i < outers.Count; i++)
                if (outers[i].area < best && Polygon2d.Contains(outers[i].poly, h[0])) { best = outers[i].area; owner = i; }
            if (owner >= 0) regionHoles[owner].Add(ToLoop(h));
        }
        var regions = new List<Region2d>();
        for (int i = 0; i < outers.Count; i++) regions.Add(new Region2d(ToLoop(outers[i].poly), regionHoles[i]));
        return new PlanarProfile(frame, regions);
    }

    private static Loop2d ToLoop(List<Vec2d> poly)
    {
        var segs = new List<Curve2d>(poly.Count);
        for (int i = 0; i < poly.Count; i++) segs.Add(new LineSeg2d(poly[i], poly[(i + 1) % poly.Count]));
        return new Loop2d(segs);
    }

    /// <summary>Drops vertices that lie on the line between their neighbours.</summary>
    private static List<Vec2d> MergeCollinear(List<Vec2d> pts)
    {
        var box = Box2d.Empty; foreach (var p in pts) box.Add(p);
        double tol = Math.Max(1e-9, Math.Max(box.Size.X, box.Size.Y) * 1e-7);
        var res = new List<Vec2d>(pts);
        bool changed = true;
        while (changed && res.Count > 3)
        {
            changed = false;
            for (int i = 0; i < res.Count && res.Count > 3; i++)
            {
                var a = res[(i - 1 + res.Count) % res.Count]; var b = res[i]; var c = res[(i + 1) % res.Count];
                var d = c - a; double len = d.Length;
                if (len < 1e-300) { res.RemoveAt(i); changed = true; i--; continue; }
                if (Math.Abs(Vec2d.Cross(d, b - a)) / len <= tol && Vec2d.Dot(b - a, d) > 0 && Vec2d.Dot(c - b, d) > 0)
                { res.RemoveAt(i); changed = true; i--; }
            }
        }
        return res;
    }
}
