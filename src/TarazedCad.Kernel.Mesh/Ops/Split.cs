using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

public sealed partial class MeshKernel
{
    /// <summary>
    /// Cuts the shape with a plane: triangles are clipped, the open boundary loops of each side are triangulated into a
    /// planar cap face. <c>Positive</c> is the part on the side the plane normal points to.
    /// A side that holds no material is returned as null.
    /// </summary>
    public (Shape? Positive, Shape? Negative) Split(Shape shape, Plane3d plane)
    {
        var s = S(shape);
        if (s.IsEmpty) throw new KernelException("Cannot split an empty shape.");
        var bounds = s.Bounds;
        double scale = Math.Max(1.0, bounds.Diagonal);
        double eps = 1e-9 * scale;
        int nv = s.P.Length;
        var d = new double[nv];
        double dmin = double.MaxValue, dmax = double.MinValue;
        for (int v = 0; v < nv; v++)
        {
            var x = plane.SignedDistance(s.P[v]);
            if (Math.Abs(x) <= eps) x = 0;
            d[v] = x;
            if (x < dmin) dmin = x;
            if (x > dmax) dmax = x;
        }
        if (dmax <= 0) return (null, s);
        if (dmin >= 0) return (s, null);

        // One new vertex per cut edge, keyed by the sorted vertex pair so the two
        // triangles sharing the edge get the same vertex, and interpolated from the
        // lower index so the result does not depend on which triangle asks first.
        var pos = new List<Vec3d>(s.P);
        var cuts = new Dictionary<long, int>(LongComparer.Instance);
        int Cut(int a, int b)
        {
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            long key = ((long)lo << 32) | (uint)hi;
            if (cuts.TryGetValue(key, out var id)) return id;
            double t = d[lo] / (d[lo] - d[hi]);
            var p = s.P[lo] + (s.P[hi] - s.P[lo]) * t;
            p = plane.Project(p); // keeps the cap exactly planar
            id = pos.Count; pos.Add(p); cuts[key] = id;
            return id;
        }

        var posTris = new List<int>(); var posTf = new List<int>();
        var negTris = new List<int>(); var negTf = new List<int>();
        void Emit(List<int> poly, List<int> tris, List<int> tf, int face)
        {
            for (int i = 1; i + 1 < poly.Count; i++)
            {
                int a = poly[0], b = poly[i], c = poly[i + 1];
                if (a == b || b == c || a == c) continue;
                tris.Add(a); tris.Add(b); tris.Add(c); tf.Add(face);
            }
        }

        var pl = new List<int>(4); var nl = new List<int>(4);
        var sg = new int[3]; var vv = new int[3];
        for (int t = 0; t < s.TriangleCount; t++)
        {
            for (int k = 0; k < 3; k++) { vv[k] = s.T[3 * t + k]; sg[k] = Math.Sign(d[vv[k]]); }
            int face = s.TF[t];
            if (sg[0] == 0 && sg[1] == 0 && sg[2] == 0)
            {
                // Lies in the cutting plane: belongs to the side its material is on.
                var one = new List<int> { vv[0], vv[1], vv[2] };
                if (Vec3d.Dot(s.TriCross(t), plane.Normal) > 0) Emit(one, negTris, negTf, face);
                else Emit(one, posTris, posTf, face);
                continue;
            }
            // Sutherland–Hodgman style clip of the triangle into a positive and a negative polygon
            // (vertices on the plane go to both), each fanned into triangles with the original winding.
            pl.Clear(); nl.Clear();
            for (int i = 0; i < 3; i++)
            {
                int j = (i + 1) % 3;
                if (sg[i] >= 0) pl.Add(vv[i]);
                if (sg[i] <= 0) nl.Add(vv[i]);
                if (sg[i] * sg[j] < 0) { int c = Cut(vv[i], vv[j]); pl.Add(c); nl.Add(c); }
            }
            if (pl.Count >= 3) Emit(pl, posTris, posTf, face);
            if (nl.Count >= 3) Emit(nl, negTris, negTf, face);
        }

        var positive = BuildPart(s, pos, posTris, posTf, plane, +1, scale);
        var negative = BuildPart(s, pos, negTris, negTf, plane, -1, scale);
        return (positive, negative);
    }

    private Shape? BuildPart(MeshSolid src, List<Vec3d> pos, List<int> tris, List<int> tf, Plane3d plane, int side, double scale)
    {
        if (tf.Count == 0) return null;
        // Open boundary of the part = where the cap goes. The cap faces away from the part.
        var capNormal = side > 0 ? -plane.Normal : plane.Normal;
        var half = new Dictionary<long, int>(tris.Count, LongComparer.Instance);
        static long Key(int a, int b) => ((long)a << 32) | (uint)b;
        for (int i = 0; i < tris.Count; i += 3)
            for (int k = 0; k < 3; k++)
                half[Key(tris[i + k], tris[i + (k + 1) % 3])] = i / 3;
        var next = new Dictionary<int, List<int>>();
        int boundary = 0;
        foreach (var kv in half)
        {
            int u = (int)(kv.Key >> 32), v = (int)(kv.Key & 0xFFFFFFFF);
            if (half.ContainsKey(Key(v, u))) continue;
            // Cap edge runs v -> u.
            if (!next.TryGetValue(v, out var l)) next[v] = l = new List<int>(1);
            l.Add(u); boundary++;
        }
        var faces = new List<FaceInfo>(src.Faces);
        if (boundary > 0)
        {
            var loops = new List<List<int>>();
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
                    if (ids.Count >= 3) loops.Add(ids);
                }
            }
            var frame = Frame3d.FromNormal(plane.Point, capNormal);
            var polys = loops.Select(l => (IReadOnlyList<PolyVertex>)l.Select(id => new PolyVertex(frame.ToLocal(pos[id]), id)).ToList()).ToList();
            var capTris = new List<int>();
            if (!Triangulator.TryTriangulate(polys, capTris))
                throw new KernelException("Could not build the cap face of the cut (degenerate section).");
            int capFace = faces.Count;
            faces.Add(FaceInfo.Plane(plane.Point, capNormal));
            for (int i = 0; i < capTris.Count; i += 3)
            {
                tris.Add(capTris[i]); tris.Add(capTris[i + 1]); tris.Add(capTris[i + 2]); tf.Add(capFace);
            }
        }
        var solid = MeshBuilder.Finish(this, pos.ToArray(), tris.ToArray(), tf.ToArray(), faces.ToArray(), true);
        var merged = FaceMerge.Run(this, solid, 1e-8 * scale);
        // A sliver side with practically no volume (below 1e-15 of the bounds diagonal cubed) counts as empty.
        if (!(merged.SignedVolume() > 1e-12 * scale * scale * scale * 1e-3)) return null;
        return merged;
    }
}
