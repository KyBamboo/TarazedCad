using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>
/// Builds the display <see cref="ShapeMesh"/> of a <see cref="MeshSolid"/>: vertices are duplicated per
/// face, planar faces get flat normals, curved faces get smooth normals (analytic when the surface is
/// known, otherwise angle-weighted averages of the face's own triangles). Edges are the feature edges
/// between different face ids.
/// </summary>
internal static class MeshTessellator
{
    public static ShapeMesh Build(MeshSolid s)
    {
        var m = new ShapeMesh();
        int nt = s.TriangleCount;
        int nf = s.Faces.Length;

        // Per-face accumulated normal (for planes) and per (face, vertex) accumulated normals (for curved faces).
        var faceN = new Vec3d[nf];
        for (int t = 0; t < nt; t++) faceN[s.TF[t]] += s.TriCross(t);

        var smooth = new Dictionary<long, Vec3d>(LongComparer.Instance);
        static long Key(int f, int v) => ((long)f << 32) | (uint)v;
        for (int t = 0; t < nt; t++)
        {
            int f = s.TF[t];
            if (s.Faces[f].IsPlane) continue;
            var (a, b, c) = s.Tri(t);
            // Angle weighting gives stable normals on fans around a pole/apex.
            var n = Vec3d.Cross(b - a, c - a);
            var ln = n.Length;
            if (ln < 1e-300) continue;
            n /= ln;
            for (int k = 0; k < 3; k++)
            {
                int v = s.T[3 * t + k];
                var p = s.P[v]; var q = s.P[s.T[3 * t + (k + 1) % 3]]; var r = s.P[s.T[3 * t + (k + 2) % 3]];
                double ang = Vec3d.Angle(q - p, r - p);
                var key = Key(f, v);
                smooth[key] = smooth.TryGetValue(key, out var cur) ? cur + n * ang : n * ang;
            }
        }

        // One display vertex per (face, mesh vertex): a vertex on an edge between two faces appears once per face, each
        // copy with that face's normal, which is what keeps the edge visually sharp.
        var map = new Dictionary<long, int>(nt * 2, LongComparer.Instance);
        for (int t = 0; t < nt; t++)
        {
            int f = s.TF[t];
            var info = s.Faces[f];
            var flat = faceN[f].Normalized();
            int[] ids = new int[3];
            for (int k = 0; k < 3; k++)
            {
                int v = s.T[3 * t + k];
                var key = Key(f, v);
                if (!map.TryGetValue(key, out var id))
                {
                    Vec3d n;
                    if (info.IsPlane) n = flat;
                    else
                    {
                        n = smooth.TryGetValue(key, out var sn) ? sn.Normalized() : flat;
                        var an = info.AnalyticNormal(s.P[v]);
                        if (!an.IsZero() && !n.IsZero())
                        {
                            if (Vec3d.Dot(an, n) < 0) an = -an;
                            // Trust the analytic normal only if it agrees with the facets (guards stale metadata).
                            if (Vec3d.Dot(an, n) > 0.8) n = an;
                        }
                        if (n.IsZero()) n = flat;
                    }
                    id = m.AddVertex(s.P[v], n);
                    map[key] = id;
                }
                ids[k] = id;
            }
            m.AddTriangle(ids[0], ids[1], ids[2], f);
        }

        foreach (var f in s.Faces) m.Faces.Add(f.ToMeshFace());
        foreach (var fe in s.Topology.Edges)
        {
            var e = fe.Edge;
            m.Edges.Add(new MeshEdge
            {
                Kind = e.Kind, Points = new List<Vec3d>(e.Points), FaceA = e.FaceA, FaceB = e.FaceB,
                Origin = e.Origin, Direction = e.Direction, Radius = e.Radius, IsSeam = e.IsSeam,
            });
        }
        return m;
    }
}
