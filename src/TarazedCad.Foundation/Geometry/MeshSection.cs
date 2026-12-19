using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Geometry;

/// <summary>
/// Plane cuts of triangle meshes: the closed loops where a plane cuts a (closed) mesh, the filled cap faces bounded by
/// them, and the part of a mesh on one side of a plane. Convention: the plane's normal points at the side that is cut
/// away, so <see cref="Clip"/> keeps <c>SignedDistance ≤ 0</c>. Used by section views (viewport, renders, drawings).
/// </summary>
public static class MeshSection
{
    /// <summary>
    /// Closed loops (world coordinates) where <paramref name="plane"/> cuts <paramref name="mesh"/> placed by
    /// <paramref name="world"/>. Vertices exactly on the plane count as being on the removed side, so every triangle
    /// that crosses gives exactly one segment. Open chains (from meshes with holes) are dropped.
    /// </summary>
    public static List<List<Vec3d>> Slice(ShapeMesh mesh, Mat4d world, Plane3d plane)
    {
        var loops = new List<List<Vec3d>>();
        if (mesh.IsEmpty) return loops;
        var pos = new Vec3d[mesh.Positions.Count];
        var box = Box3d.Empty;
        for (int i = 0; i < pos.Length; i++) { pos[i] = world.TransformPoint(mesh.Positions[i]); box.Add(pos[i]); }
        // Quantisation step for matching vertices: a billionth of the model size, far below any real feature but
        // coarse enough to merge copies of a vertex that differ only by round-off.
        double q = Math.Max(1e-12, box.Diagonal * 1e-9);
        var dist = new double[pos.Length];
        for (int i = 0; i < pos.Length; i++) dist[i] = plane.SignedDistance(pos[i]);

        // Crossing points are keyed by the (quantised) end points of the edge they lie on, so the same edge seen from
        // the two triangles that share it (even through duplicated per-face vertices) gives the same key.
        (long, long, long) Key(Vec3d p) => ((long)Math.Round(p.X / q), (long)Math.Round(p.Y / q), (long)Math.Round(p.Z / q));
        var ids = new Dictionary<((long, long, long), (long, long, long)), int>();
        var points = new List<Vec3d>();
        var adj = new List<List<int>>();
        int Crossing(int a, int b)
        {
            var ka = Key(pos[a]); var kb = Key(pos[b]);
            var key = ka.CompareTo(kb) <= 0 ? (ka, kb) : (kb, ka);
            if (ids.TryGetValue(key, out var id)) return id;
            double da = dist[a], db = dist[b];
            // Interpolate from the lower key so both triangles compute bit-identical points.
            if (ka.CompareTo(kb) > 0) { (a, b) = (b, a); (da, db) = (db, da); }
            // Signed distance varies linearly along the edge, so it is zero at fraction da / (da − db) from a.
            var p = pos[a] + (pos[b] - pos[a]) * (da / (da - db));
            id = points.Count; points.Add(p); adj.Add(new List<int>(2)); ids[key] = id;
            return id;
        }
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int i0 = mesh.Indices[3 * t], i1 = mesh.Indices[3 * t + 1], i2 = mesh.Indices[3 * t + 2];
            bool s0 = dist[i0] >= 0, s1 = dist[i1] >= 0, s2 = dist[i2] >= 0;
            if (s0 == s1 && s1 == s2) continue;
            // The lone vertex is the one whose side differs from the other two.
            int lone, x, y;
            if (s1 == s2) { lone = i0; x = i1; y = i2; }
            else if (s0 == s2) { lone = i1; x = i2; y = i0; }
            else { lone = i2; x = i0; y = i1; }
            // The plane crosses the two edges that touch the lone vertex; those crossings are joined by one segment.
            int a = Crossing(lone, x), b = Crossing(lone, y);
            if (a == b) continue;
            if (!adj[a].Contains(b)) adj[a].Add(b);
            if (!adj[b].Contains(a)) adj[b].Add(a);
        }
        // Walk the graph: in a closed manifold every crossing has exactly two neighbours.
        var used = new bool[points.Count];
        for (int s = 0; s < points.Count; s++)
        {
            if (used[s] || adj[s].Count != 2) continue;
            var loop = new List<Vec3d>();
            int prev = -1, cur = s;
            bool closed = false;
            while (true)
            {
                used[cur] = true; loop.Add(points[cur]);
                // Step to the neighbour we did not come from; returning to the start (after 3+ points) closes the loop.
                int next = -1;
                foreach (var n in adj[cur]) if (n != prev && (!used[n] || (n == s && loop.Count > 2))) { next = n; break; }
                if (next < 0) break;
                if (next == s) { closed = true; break; }
                if (adj[next].Count != 2) break;
                prev = cur; cur = next;
            }
            if (closed && loop.Count >= 3) loops.Add(loop);
        }
        return loops;
    }

    /// <summary>
    /// Triangulated cap faces bounded by <paramref name="loops"/> (from <see cref="Slice"/>), facing along the plane
    /// normal. Loops are nested by containment: even depth = outer boundary, odd depth = hole.
    /// </summary>
    public static ShapeMesh Cap(IReadOnlyList<List<Vec3d>> loops, Plane3d plane)
    {
        var mesh = new ShapeMesh();
        if (loops.Count == 0) return mesh;
        // Work in 2D on the plane: the frame's Z is the plane normal, so CCW triangles in its (u, v) face along it.
        // Loops with (near) zero area are dropped.
        var frame = Frame3d.FromNormal(plane.Point, plane.Normal);
        var polys = loops.Select(l => l.Select(frame.ToLocal).ToList()).Where(p => Math.Abs(Polygon2d.SignedArea(p)) > 1e-18).ToList();
        int n = polys.Count;
        var depth = new int[n];
        var parent = Enumerable.Repeat(-1, n).ToArray();
        var area = polys.Select(p => Math.Abs(Polygon2d.SignedArea(p))).ToArray();
        // depth = how many larger loops contain this one. Loops from a slice never cross, so testing one interior
        // point is enough to decide containment.
        for (int i = 0; i < n; i++)
        {
            var probe = InteriorProbe(polys[i]);
            for (int j = 0; j < n; j++)
            {
                if (i == j || area[j] <= area[i] || !Polygon2d.Contains(polys[j], probe)) continue;
                depth[i]++;
                // The smallest container is the direct parent.
                if (parent[i] < 0 || area[j] < area[parent[i]]) parent[i] = j;
            }
        }
        var normal = plane.Normal;
        for (int i = 0; i < n; i++)
        {
            if (depth[i] % 2 != 0) continue;
            // Holes are this loop's direct children; deeper loops become islands of their own. The loop index i is
            // used as the cap triangles' face id, one face per cap region.
            var holes = Enumerable.Range(0, n).Where(j => parent[j] == i && depth[j] == depth[i] + 1).Select(j => polys[j]).ToList();
            var (verts, tris) = Polygon2d.TriangulateWithHoles(polys[i], holes);
            int baseIndex = mesh.Positions.Count;
            foreach (var v in verts) mesh.AddVertex(frame.PointAt(v), normal);
            for (int k = 0; k + 2 < tris.Count; k += 3)
                mesh.AddTriangle(baseIndex + tris[k], baseIndex + tris[k + 1], baseIndex + tris[k + 2], i);
        }
        return mesh;
    }

    /// <summary>A point just inside the polygon near its first edge, for containment tests between loops.</summary>
    private static Vec2d InteriorProbe(List<Vec2d> poly)
    {
        // Midpoint of the first edge, nudged towards the interior (left for CCW, right for CW) by a tiny amount.
        var a = poly[0]; var b = poly[1];
        var mid = (a + b) * 0.5;
        var d = b - a;
        double len = Math.Max(d.Length, 1e-300);
        var left = new Vec2d(-d.Y / len, d.X / len);
        double scale = Math.Max(1e-9, len * 1e-4);
        var p = mid + left * (Polygon2d.SignedArea(poly) > 0 ? scale : -scale);
        return Polygon2d.Contains(poly, p) ? p : mid;
    }

    /// <summary>
    /// The part of <paramref name="mesh"/> (in its own coordinates) on the kept side of <paramref name="plane"/>
    /// (signed distance ≤ 0). Triangles that cross are split; normals, UVs and colours are interpolated and face
    /// ids kept. Edge polylines are clipped too.
    /// </summary>
    public static ShapeMesh Clip(ShapeMesh mesh, Plane3d plane)
    {
        var r = new ShapeMesh { Faces = mesh.Faces };
        int nv = mesh.Positions.Count;
        bool hasN = mesh.Normals.Count == nv, hasUv = mesh.UVs.Count == nv, hasUv2 = mesh.UVs2.Count == nv, hasCol = mesh.Colors.Count == nv;
        var dist = new double[nv];
        for (int i = 0; i < nv; i++) dist[i] = plane.SignedDistance(mesh.Positions[i]);
        // Old vertex index → new index (−1 = not copied yet), so shared vertices stay shared in the output.
        var keptIndex = new int[nv];
        Array.Fill(keptIndex, -1);
        int Copy(int i)
        {
            if (keptIndex[i] >= 0) return keptIndex[i];
            keptIndex[i] = r.Positions.Count;
            r.Positions.Add(mesh.Positions[i]);
            if (hasN) r.Normals.Add(mesh.Normals[i]);
            if (hasUv) r.UVs.Add(mesh.UVs[i]);
            if (hasUv2) r.UVs2.Add(mesh.UVs2[i]);
            if (hasCol) r.Colors.Add(mesh.Colors[i]);
            return keptIndex[i];
        }
        // New vertex where the plane crosses edge (a, b), made once per edge so neighbouring triangles share it.
        var cut = new Dictionary<(int, int), int>();
        int Cut(int a, int b)
        {
            var key = a < b ? (a, b) : (b, a);
            if (cut.TryGetValue(key, out var id)) return id;
            double t = dist[a] / (dist[a] - dist[b]);
            id = r.Positions.Count;
            r.Positions.Add(Vec3d.Lerp(mesh.Positions[a], mesh.Positions[b], t));
            if (hasN) r.Normals.Add(Vec3d.Lerp(mesh.Normals[a], mesh.Normals[b], t).Normalized());
            if (hasUv) r.UVs.Add(mesh.UVs[a] + (mesh.UVs[b] - mesh.UVs[a]) * t);
            if (hasUv2) r.UVs2.Add(mesh.UVs2[a] + (mesh.UVs2[b] - mesh.UVs2[a]) * t);
            if (hasCol)
            {
                ColorRgba ca = mesh.Colors[a], cb = mesh.Colors[b]; float f = (float)t;
                r.Colors.Add(new ColorRgba(ca.R + (cb.R - ca.R) * f, ca.G + (cb.G - ca.G) * f, ca.B + (cb.B - ca.B) * f, ca.A + (cb.A - ca.A) * f));
            }
            cut[key] = id;
            return id;
        }
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int[] v = { mesh.Indices[3 * t], mesh.Indices[3 * t + 1], mesh.Indices[3 * t + 2] };
            int face = mesh.TriangleFace.Count > t ? mesh.TriangleFace[t] : -1;
            bool k0 = dist[v[0]] <= 0, k1 = dist[v[1]] <= 0, k2 = dist[v[2]] <= 0;
            int kept = (k0 ? 1 : 0) + (k1 ? 1 : 0) + (k2 ? 1 : 0);
            if (kept == 0) continue;
            if (kept == 3) { r.AddTriangle(Copy(v[0]), Copy(v[1]), Copy(v[2]), face); continue; }
            // Rotate so the odd vertex is first, keeping the winding.
            bool[] k = { k0, k1, k2 };
            int o = kept == 1 ? Array.IndexOf(k, true) : Array.IndexOf(k, false);
            int a = v[o], b = v[(o + 1) % 3], c = v[(o + 2) % 3];
            // One kept vertex: a small triangle at that corner survives. Two kept: a is the removed corner and what is
            // left is the quad (ab, b, c, ac), split into two triangles.
            if (kept == 1)
                r.AddTriangle(Copy(a), Cut(a, b), Cut(a, c), face);
            else
            {
                int ab = Cut(a, b), ac = Cut(a, c);
                r.AddTriangle(ab, Copy(b), Copy(c), face);
                r.AddTriangle(ab, Copy(c), ac, face);
            }
        }
        foreach (var e in mesh.Edges)
        {
            var pts = new List<Vec3d>();
            void Flush()
            {
                if (pts.Count >= 2) r.Edges.Add(new MeshEdge { Kind = e.Kind, Points = pts.ToList(), FaceA = e.FaceA, FaceB = e.FaceB, Origin = e.Origin, Direction = e.Direction, Radius = e.Radius, IsSeam = e.IsSeam });
                pts.Clear();
            }
            for (int i = 0; i < e.Points.Count; i++)
            {
                var p = e.Points[i]; double d = plane.SignedDistance(p);
                if (i > 0)
                {
                    var pp = e.Points[i - 1]; double dp = plane.SignedDistance(pp);
                    // Leaving the kept side ends the current run at the crossing; entering starts a new run there.
                    if ((dp <= 0) != (d <= 0))
                    {
                        var x = Vec3d.Lerp(pp, p, dp / (dp - d));
                        if (dp <= 0) { pts.Add(x); Flush(); }
                        else pts.Add(x);
                    }
                }
                if (d <= 0) pts.Add(p);
            }
            Flush();
        }
        return r;
    }
}
