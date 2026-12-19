using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>Least-norm solution of a small set of plane constraints through one vertex.</summary>
internal static class PlaneSolver
{
    /// <summary>Minimises |y| subject to n_i . y = rhs_i (n_i unit). Inconsistent or dependent rows are handled in the least-squares sense.</summary>
    /// <remarks>
    /// Minimum-norm solution: y = Σ μᵢ nᵢ (a combination of the normals), with μ from the Gram system (N Nᵀ) μ =
    /// rhs, where (N Nᵀ)ᵢⱼ = nᵢ · nⱼ. A tiny 1e-12 is added to the diagonal so dependent rows do not make the matrix
    /// exactly singular. Geometrically: with three independent planes y is their intersection point; with two it is
    /// the point on their intersection line closest to the start; with one it is the step along its normal.
    /// </remarks>
    public static Vec3d Solve(IReadOnlyList<Vec3d> normals, IReadOnlyList<double> rhs, double rhsTol)
    {
        // Drop rows that repeat an earlier row.
        var n = new List<Vec3d>(normals.Count); var b = new List<double>(normals.Count);
        for (int i = 0; i < normals.Count; i++)
        {
            bool dup = false;
            for (int j = 0; j < n.Count; j++)
                if (Vec3d.Dot(n[j], normals[i]) > 1 - 1e-12 && Math.Abs(b[j] - rhs[i]) <= rhsTol) { dup = true; break; }
            if (!dup) { n.Add(normals[i]); b.Add(rhs[i]); }
        }
        int k = n.Count;
        if (k == 0) return Vec3d.Zero;
        if (k == 1) return n[0] * b[0];
        var g = new double[k, k + 1];
        for (int i = 0; i < k; i++)
        {
            for (int j = 0; j < k; j++) g[i, j] = Vec3d.Dot(n[i], n[j]);
            g[i, i] += 1e-12;
            g[i, k] = b[i];
        }
        // Gaussian elimination with partial pivoting.
        for (int c = 0; c < k; c++)
        {
            int piv = c;
            for (int r = c + 1; r < k; r++) if (Math.Abs(g[r, c]) > Math.Abs(g[piv, c])) piv = r;
            if (piv != c) for (int j = c; j <= k; j++) (g[c, j], g[piv, j]) = (g[piv, j], g[c, j]);
            double d = g[c, c];
            if (Math.Abs(d) < 1e-15) continue;
            for (int r = c + 1; r < k; r++)
            {
                double f = g[r, c] / d;
                if (f == 0) continue;
                for (int j = c; j <= k; j++) g[r, j] -= f * g[c, j];
            }
        }
        var mu = new double[k];
        for (int i = k - 1; i >= 0; i--)
        {
            double sum = g[i, k];
            for (int j = i + 1; j < k; j++) sum -= g[i, j] * mu[j];
            mu[i] = Math.Abs(g[i, i]) < 1e-15 ? 0 : sum / g[i, i];
        }
        var y = Vec3d.Zero;
        for (int i = 0; i < k; i++) y += n[i] * mu[i];
        return y;
    }
}

/// <summary>Per-vertex list of incident faces with the surface normal each face has at that vertex.</summary>
internal sealed class VertexFaceNormals
{
    private readonly MeshSolid _s;
    private readonly List<(int Face, Vec3d Normal)>[] _perVertex;

    /// <remarks>
    /// Planar faces use their plane normal. Curved faces use the angle-weighted average of their triangles' normals
    /// around the vertex (each triangle weighted by its corner angle there), replaced by the analytic normal when the
    /// two agree to within about 37° (dot &gt; 0.8).
    /// </remarks>
    public VertexFaceNormals(MeshSolid s)
    {
        _s = s;
        int nv = s.P.Length;
        var smooth = new Dictionary<long, Vec3d>(LongComparer.Instance);
        static long Key(int f, int v) => ((long)f << 32) | (uint)v;
        for (int t = 0; t < s.TriangleCount; t++)
        {
            int f = s.TF[t];
            if (s.Faces[f].IsPlane) continue;
            var (a, b, c) = s.Tri(t);
            var nrm = Vec3d.Cross(b - a, c - a);
            double len = nrm.Length;
            if (len < 1e-300) continue;
            nrm /= len;
            for (int k = 0; k < 3; k++)
            {
                int v = s.T[3 * t + k];
                var p = s.P[v]; var q = s.P[s.T[3 * t + (k + 1) % 3]]; var r = s.P[s.T[3 * t + (k + 2) % 3]];
                double ang = Vec3d.Angle(q - p, r - p);
                var key = Key(f, v);
                smooth[key] = smooth.TryGetValue(key, out var cur) ? cur + nrm * ang : nrm * ang;
            }
        }
        _perVertex = new List<(int, Vec3d)>[nv];
        for (int t = 0; t < s.TriangleCount; t++)
        {
            int f = s.TF[t];
            var info = s.Faces[f];
            for (int k = 0; k < 3; k++)
            {
                int v = s.T[3 * t + k];
                var list = _perVertex[v] ??= new List<(int, Vec3d)>(3);
                bool have = false;
                foreach (var e in list) if (e.Face == f) { have = true; break; }
                if (have) continue;
                Vec3d n;
                if (info.IsPlane) n = info.Direction.Normalized();
                else
                {
                    n = smooth.TryGetValue(Key(f, v), out var sn) ? sn.Normalized() : Vec3d.Zero;
                    var an = info.AnalyticNormal(s.P[v]);
                    if (!an.IsZero() && !n.IsZero())
                    {
                        if (Vec3d.Dot(an, n) < 0) an = -an;
                        if (Vec3d.Dot(an, n) > 0.8) n = an;
                    }
                    if (n.IsZero()) n = s.TriCross(t).Normalized();
                }
                list.Add((f, n));
            }
        }
    }

    public IReadOnlyList<(int Face, Vec3d Normal)> At(int v) => _perVertex[v] ?? (IReadOnlyList<(int, Vec3d)>)Array.Empty<(int, Vec3d)>();
}

public sealed partial class MeshKernel
{
    /// <summary>
    /// Hollows the solid with walls of <paramref name="thickness"/> measured inward. Every vertex moves to the intersection of the
    /// inward-offset planes of the faces meeting there, which is exact for planar faces. Curved faces are offset along their
    /// (analytic or smoothed) normals, an approximation near edges between curved faces. The inner skin becomes a cavity; open faces
    /// (planar only) are cut by extruding their inner outline outwards through the wall, perpendicular to the face.
    /// </summary>
    public Shape Shell(Shape shape, IReadOnlyList<int> openFaces, double thickness)
    {
        var s = S(shape);
        if (!(thickness > 0) || double.IsInfinity(thickness)) throw new KernelException("Shell thickness must be a positive number.");
        if (s.IsEmpty) throw new KernelException("Cannot shell an empty shape.");
        var open = openFaces.Distinct().ToList();
        foreach (var f in open)
        {
            if (f < 0 || f >= s.FaceCount) throw new KernelException($"Face index {f} is out of range (0..{s.FaceCount - 1}).");
            if (!s.Faces[f].IsPlane) throw new KernelException($"Face {f} is not planar; only planar faces can be left open when shelling.");
        }
        var topo = s.Topology;
        if (!topo.IsClosedManifold) throw new KernelException("Only closed solids can be shelled.");
        var compVol = new double[topo.ComponentCount];
        for (int t = 0; t < s.TriangleCount; t++)
        {
            var (a, b, c) = s.Tri(t);
            compVol[topo.Component[t]] += Vec3d.Dot(a, Vec3d.Cross(b, c)) / 6;
        }
        if (compVol.Any(v => v < 0)) throw new KernelException("Shelling a solid that already contains cavities is not supported by the mesh kernel.");

        double scale = Math.Max(1.0, s.Bounds.Diagonal);
        var vn = new VertexFaceNormals(s);
        int nv = s.P.Length;
        var inner = new Vec3d[nv];
        var rows = new List<Vec3d>(); var rhs = new List<double>();
        var openSet = new HashSet<int>(open);
        // Inner skin: each vertex moves by y with nᵢ · y = −thickness for every face meeting there, i.e. onto all of
        // those faces' planes offset inwards. A step of more than 50 thicknesses means nearly parallel faces meet at a
        // very sharp edge, where the offset planes intersect far away.
        for (int v = 0; v < nv; v++)
        {
            rows.Clear(); rhs.Clear();
            // Open faces are cut away through the wall afterwards, so they do not constrain the inner skin; offsetting
            // them too would fold vertices that lie within one wall thickness of the opening.
            foreach (var (face, n) in vn.At(v)) { if (openSet.Contains(face)) continue; rows.Add(n); rhs.Add(-thickness); }
            var y = PlaneSolver.Solve(rows, rhs, 1e-12 * scale);
            if (y.Length > 50 * thickness) throw new KernelException("The shell thickness is too large for the sharp features of this shape.");
            inner[v] = s.P[v] + y;
        }

        // Seam vertices (e.g. along a fillet next to a planar face) only see the faces they touch, so a vertex within one wall
        // thickness of a neighbouring planar face ends up outside that face's offset plane and folds the skin. Clamp such
        // vertices onto the offset planes of planar faces around their 1-ring, then weld the vertices that coincide.
        var neighbours = new List<int>[nv];
        for (int t = 0; t < s.TriangleCount; t++)
            for (int k = 0; k < 3; k++)
            {
                int a = s.T[3 * t + k], b = s.T[3 * t + (k + 1) % 3];
                (neighbours[a] ??= new List<int>(6)).Add(b);
            }
        for (int v = 0; v < nv; v++)
        {
            if (neighbours[v] == null) continue;
            var own = new HashSet<int>(vn.At(v).Select(x => x.Face));
            var extra = new List<int>();
            foreach (var u in neighbours[v])
                foreach (var (g, _) in vn.At(u))
                    if (!own.Contains(g) && !openSet.Contains(g) && s.Faces[g].IsPlane && !extra.Contains(g)) extra.Add(g);
            if (extra.Count == 0) continue;
            bool changed = false;
            rows.Clear(); rhs.Clear();
            foreach (var (face, n) in vn.At(v)) { if (openSet.Contains(face)) continue; rows.Add(n); rhs.Add(-thickness); }
            // Only clamp onto a neighbouring plane the vertex has crossed by a small amount (up to two thicknesses);
            // further away the plane belongs to an unrelated part of the shape.
            foreach (var g in extra)
            {
                var ng = s.Faces[g].Direction.Normalized();
                double limit = Vec3d.Dot(ng, s.Faces[g].Origin) - thickness;
                double over = Vec3d.Dot(ng, inner[v]) - limit;
                if (over <= 1e-9 * scale || over > 2 * thickness) continue;
                rows.Add(ng); rhs.Add(limit - Vec3d.Dot(ng, s.P[v]));
                changed = true;
            }
            if (changed) inner[v] = s.P[v] + PlaneSolver.Solve(rows, rhs, 1e-12 * scale);
        }
        var welder = new VertexWelder(1e-7 * scale, nv);
        var remap = new int[nv];
        for (int v = 0; v < nv; v++)
        {
            var idx = welder.Add(inner[v]);
            remap[v] = idx;
        }
        inner = welder.Points.ToArray();
        var mappedT = new int[s.T.Length];
        for (int i = 0; i < mappedT.Length; i++) mappedT[i] = remap[s.T[i]];

        // Planar faces of the inner skin are re-triangulated from their offset outlines: moving the vertices of a
        // sliver triangle (common next to fillets) can flip it even though the offset face itself is fine.
        var (innerT, innerTF) = RetriangulatePlanarFaces(s, inner, mappedT);
        // Every remaining triangle must keep its orientation, otherwise the walls would overlap.
        double innerVol = 0;
        for (int t = 0; t < innerTF.Length; t++)
        {
            var na = inner[innerT[3 * t]]; var nb = inner[innerT[3 * t + 1]]; var nc = inner[innerT[3 * t + 2]];
            innerVol += Vec3d.Dot(na, Vec3d.Cross(nb, nc)) / 6;
        }
        for (int t = 0; t < s.TriangleCount; t++)
        {
            if (s.Faces[s.TF[t]].IsPlane || openSet.Contains(s.TF[t])) continue;
            int ia = mappedT[3 * t], ib = mappedT[3 * t + 1], ic = mappedT[3 * t + 2];
            if (ia == ib || ib == ic || ia == ic) continue; // collapsed by welding
            var (a, b, c) = s.Tri(t);
            var o = Vec3d.Cross(b - a, c - a);
            var na = inner[ia]; var nb = inner[ib]; var nc = inner[ic];
            var nn = Vec3d.Cross(nb - na, nc - na);
            if (Vec3d.Dot(o, nn) <= 1e-9 * o.LengthSquared)
                throw new KernelException($"A shell thickness of {thickness} is too large for this shape (face {s.TF[t]} would turn inside out).");
        }
        if (!(innerVol > 1e-12 * scale * scale * scale) || innerVol >= compVol.Sum()) throw new KernelException($"A shell thickness of {thickness} is too large for this shape.");

        var innerFaces = new FaceInfo[s.FaceCount];
        for (int f = 0; f < innerFaces.Length; f++) innerFaces[f] = openSet.Contains(f) ? s.Faces[f] : InnerFace(s, f, thickness);

        // Closed shell: the result is the original outer skin plus the inner skin turned inside out (a sealed cavity).
        if (open.Count == 0)
        {
            var flipped = (int[])innerT.Clone();
            for (int t = 0; t < flipped.Length; t += 3) (flipped[t + 1], flipped[t + 2]) = (flipped[t + 2], flipped[t + 1]);
            var cavity = MeshBuilder.Finish(this, inner, flipped, (int[])innerTF.Clone(), innerFaces.Select(f => f.Flipped()).ToArray(), false);
            return SolidOps.Concat(this, new[] { s, cavity });
        }

        // Open faces: extend the inner solid outwards through each of them and subtract it from the original.
        var pos = new List<Vec3d>(inner);
        var tris = new List<int>(innerT); var tf = new List<int>(innerTF);
        var faces = new List<FaceInfo>(innerFaces);
        foreach (var f in open) ExtendFace(pos, tris, tf, faces, f, thickness * 1.25);
        var tool = MeshBuilder.Finish(this, pos.ToArray(), tris.ToArray(), tf.ToArray(), faces.ToArray(), false);
        return Boolean(BooleanOp.Subtract, s, new Shape[] { tool });
    }

    /// <summary>
    /// Triangles of the inner skin: curved faces keep the outer triangulation; planar faces are re-triangulated from their
    /// boundary loops at the inner positions. Throws when an offset outline is no longer a valid polygon.
    /// </summary>
    private static (int[] T, int[] TF) RetriangulatePlanarFaces(MeshSolid s, Vec3d[] inner, int[] T)
    {
        var outT = new List<int>(s.T.Length); var outTF = new List<int>(s.TF.Length);
        var byFace = new Dictionary<int, List<int>>();
        for (int t = 0; t < s.TriangleCount; t++)
        {
            int f = s.TF[t];
            if (T[3 * t] == T[3 * t + 1] || T[3 * t + 1] == T[3 * t + 2] || T[3 * t] == T[3 * t + 2]) continue; // welded away
            if (!s.Faces[f].IsPlane) { outT.Add(T[3 * t]); outT.Add(T[3 * t + 1]); outT.Add(T[3 * t + 2]); outTF.Add(f); continue; }
            if (!byFace.TryGetValue(f, out var list)) byFace[f] = list = new List<int>();
            list.Add(t);
        }
        foreach (var (f, tris) in byFace)
        {
            // Directed boundary edges of the face.
            // An edge is on the face's boundary when its reverse is not also an edge of the face. Following next[]
            // from each start traces the outline loops; a vertex with two outgoing boundary edges (the face touches
            // itself at a point) makes the outline non-simple and falls back to the original triangles.
            var edges = new HashSet<(int, int)>();
            foreach (var t in tris)
                for (int k = 0; k < 3; k++) edges.Add((T[3 * t + k], T[3 * t + (k + 1) % 3]));
            var next = new Dictionary<int, int>();
            bool simple = true;
            foreach (var (a, b) in edges)
                if (!edges.Contains((b, a))) { if (next.ContainsKey(a)) simple = false; next[a] = b; }
            var n = s.Faces[f].Direction.Normalized();
            var u = n.AnyPerpendicular(); var v = Vec3d.Cross(n, u);
            var loops = new List<IReadOnlyList<PolyVertex>>();
            var used = new HashSet<int>();
            foreach (var start in next.Keys)
            {
                if (!simple || used.Contains(start)) continue;
                var loop = new List<PolyVertex>();
                int cur = start, guard = 0;
                while (used.Add(cur) && guard++ < next.Count + 1)
                {
                    loop.Add(new PolyVertex(new Vec2d(Vec3d.Dot(inner[cur], u), Vec3d.Dot(inner[cur], v)), cur));
                    if (!next.TryGetValue(cur, out cur)) { simple = false; break; }
                }
                if (cur != start) simple = false;
                loops.Add(loop);
            }
            var newTris = new List<int>();
            bool okTri = simple && Triangulator.TryTriangulate(loops, newTris);
            if (okTri)
            {
                outT.AddRange(newTris);
                for (int i = 0; i < newTris.Count / 3; i++) outTF.Add(f);
                continue;
            }
            // Fallback: keep the original triangles but insist they did not flip.
            foreach (var t in tris)
            {
                var (a, b, c) = s.Tri(t);
                var o = Vec3d.Cross(b - a, c - a);
                var na = inner[T[3 * t]]; var nb = inner[T[3 * t + 1]]; var nc = inner[T[3 * t + 2]];
                if (Vec3d.Dot(o, Vec3d.Cross(nb - na, nc - na)) <= 1e-9 * o.LengthSquared)
                    throw new KernelException($"The shell thickness is too large for this shape (face {f} would turn inside out).");
                outT.Add(T[3 * t]); outT.Add(T[3 * t + 1]); outT.Add(T[3 * t + 2]); outTF.Add(f);
            }
        }
        return (outT.ToArray(), outTF.ToArray());
    }

    /// <summary>Metadata of face <paramref name="f"/> after moving it inwards by <paramref name="t"/> (orientation unchanged).</summary>
    private static FaceInfo InnerFace(MeshSolid s, int f, double t)
    {
        var info = s.Faces[f];
        if (info.IsPlane) return info with { Origin = info.Origin - info.Direction * t };
        if (info.Kind == SurfaceKind.Other || info.Kind == SurfaceKind.BSpline || info.Kind == SurfaceKind.Offset) return info;
        // Is the analytic (radial) normal the outward normal of the solid here?
        double sign = 0;
        for (int tri = 0; tri < s.TriangleCount && sign == 0; tri++)
        {
            if (s.TF[tri] != f) continue;
            var an = info.AnalyticNormal(s.P[s.T[3 * tri]]);
            if (an.IsZero()) continue;
            sign = Vec3d.Dot(an, s.TriCross(tri)) > 0 ? 1 : -1;
        }
        if (sign == 0) return FaceInfo.Other();
        // Moving inwards shrinks a convex surface (radial normal = outward normal, sign +1) and grows a concave one
        // such as a hole. A cone's radius at its origin changes by radial / cos(semi-angle), since the offset is taken
        // perpendicular to the slanted wall.
        double radial = -sign * t; // change of the radial extent
        switch (info.Kind)
        {
            case SurfaceKind.Cylinder:
            case SurfaceKind.Sphere:
                return info.Radius + radial > 0 ? info with { Radius = info.Radius + radial } : FaceInfo.Other();
            case SurfaceKind.Cone:
                {
                    double r = info.Radius + radial / Math.Cos(info.Radius2);
                    return info with { Radius = r };
                }
            case SurfaceKind.Torus:
                return info.Radius2 + radial > 0 ? info with { Radius2 = info.Radius2 + radial } : FaceInfo.Other();
            default:
                return FaceInfo.Other();
        }
    }

    /// <summary>
    /// Replaces planar face <paramref name="face"/> of a closed mesh by a prism of height <paramref name="h"/> along its outward
    /// normal. The new side walls continue the neighbouring faces (they reuse their face id when coplanar).
    /// </summary>
    private static void ExtendFace(List<Vec3d> pos, List<int> tris, List<int> tf, List<FaceInfo> faces, int face, double h)
    {
        var n = faces[face].Direction.Normalized();
        int nt = tf.Count;
        static long Key(int a, int b) => ((long)a << 32) | (uint)b;
        var owner = new Dictionary<long, int>(3 * nt, LongComparer.Instance);
        for (int t = 0; t < nt; t++)
            for (int k = 0; k < 3; k++) owner[Key(tris[3 * t + k], tris[3 * t + (k + 1) % 3])] = t;
        var boundary = new List<(int U, int V, int NbFace)>();
        for (int t = 0; t < nt; t++)
        {
            if (tf[t] != face) continue;
            for (int k = 0; k < 3; k++)
            {
                int u = tris[3 * t + k], v = tris[3 * t + (k + 1) % 3];
                if (owner.TryGetValue(Key(v, u), out var twin) && tf[twin] != face) boundary.Add((u, v, tf[twin]));
            }
        }
        if (boundary.Count == 0) throw new KernelException($"Face {face} has no boundary to open.");
        // Drop the face's triangles.
        var t2 = new List<int>(tris.Count); var f2 = new List<int>(nt);
        for (int t = 0; t < nt; t++)
        {
            if (tf[t] == face) continue;
            t2.Add(tris[3 * t]); t2.Add(tris[3 * t + 1]); t2.Add(tris[3 * t + 2]); f2.Add(tf[t]);
        }
        tris.Clear(); tris.AddRange(t2); tf.Clear(); tf.AddRange(f2);
        var up = new Dictionary<int, int>();
        int Up(int v)
        {
            if (!up.TryGetValue(v, out var id)) { id = pos.Count; pos.Add(pos[v] + n * h); up[v] = id; }
            return id;
        }
        var wallFace = new Dictionary<int, int>();
        foreach (var (u, v, nbFace) in boundary)
        {
            int u2 = Up(u), v2 = Up(v);
            var wn = Vec3d.Cross(pos[v] - pos[u], n).Normalized();
            int wf;
            var nbInfo = faces[nbFace];
            if (!nbInfo.IsPlane || Vec3d.Dot(nbInfo.Direction, wn) > 1 - 1e-6) wf = nbFace; // continue the neighbour's surface
            else
            {
                // not a continuation of the neighbour: give the wall its own plane (one per neighbour face)
                if (!wallFace.TryGetValue(nbFace, out wf)) { wf = faces.Count; faces.Add(FaceInfo.Plane(pos[u], wn)); wallFace[nbFace] = wf; }
            }
            if (Vec3d.DistanceSquared(pos[u], pos[v2]) <= Vec3d.DistanceSquared(pos[v], pos[u2]))
            { AddTri(u, v, v2, wf); AddTri(u, v2, u2, wf); }
            else
            { AddTri(u, v, u2, wf); AddTri(v, v2, u2, wf); }
        }
        // Cap on top: boundary loops of the old face lifted by h.
        var next = new Dictionary<int, List<int>>();
        foreach (var (u, v, _) in boundary)
        {
            if (!next.TryGetValue(u, out var l)) next[u] = l = new List<int>(1);
            l.Add(v);
        }
        var frame = Frame3d.FromNormal(pos[boundary[0].U] + n * h, n);
        var loops = new List<IReadOnlyList<PolyVertex>>();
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
                if (ids.Count >= 3) loops.Add(ids.Select(i => new PolyVertex(frame.ToLocal(pos[Up(i)]), Up(i))).ToList());
            }
        }
        var capTris = new List<int>();
        if (!Triangulator.TryTriangulate(loops, capTris)) throw new KernelException($"Could not open face {face}: its outline cannot be triangulated.");
        int capFace = faces.Count;
        faces.Add(FaceInfo.Plane(pos[boundary[0].U] + n * h, n));
        for (int i = 0; i < capTris.Count; i += 3) AddTri(capTris[i], capTris[i + 1], capTris[i + 2], capFace);

        void AddTri(int a, int b, int c, int f)
        {
            if (a == b || b == c || a == c) return;
            tris.Add(a); tris.Add(b); tris.Add(c); tf.Add(f);
        }
    }

    // ------------------------------------------------------------------ draft

    /// <summary>
    /// Tilts planar faces about the line where they meet the neutral plane (that line stays fixed). A positive angle tilts the
    /// outward normal towards the pull direction, so the part narrows towards +pull. All faces of the solid must be planar;
    /// neighbouring faces keep their planes and the vertices are re-solved on them.
    /// </summary>
    public Shape Draft(Shape shape, IReadOnlyList<int> faces, Vec3d pullDirection, Plane3d neutralPlane, double angle)
    {
        var s = S(shape);
        if (s.Faces.Any(f => !f.IsPlane)) throw new KernelException("Draft is supported only for solids bounded entirely by planar faces in the mesh kernel.");
        if (pullDirection.Length < 1e-12) throw new KernelException("The pull direction must not be zero.");
        if (double.IsNaN(angle) || Math.Abs(angle) >= Math.PI / 2 - 1e-6) throw new KernelException("The draft angle must be between -90 and +90 degrees.");
        var pull = pullDirection.Normalized();
        var list = faces.Distinct().ToList();
        foreach (var f in list)
            if (f < 0 || f >= s.FaceCount) throw new KernelException($"Face index {f} is out of range (0..{s.FaceCount - 1}).");
        if (list.Count == 0 || Math.Abs(angle) < 1e-12) return s;
        double scale = Math.Max(1.0, s.Bounds.Diagonal);

        var newN = s.Faces.Select(f => f.Direction.Normalized()).ToArray();
        var newO = s.Faces.Select(f => f.Origin).ToArray();
        var nn = neutralPlane.Normal;
        // For each drafted face: the hinge is the line where the face's plane meets the neutral plane, with direction
        // l = n1 × nn and through the point p0 = ((nn × l) d1 + (l × n1) d2) / |l|² (the standard two-plane formula,
        // n · p = d for each plane). The new normal is n1 rotated about l by φ, n1 cos φ + (l × n1) sin φ, with the
        // sign of φ chosen so that a positive angle tilts it towards the pull direction.
        foreach (var f in list)
        {
            var n1 = newN[f];
            var lraw = Vec3d.Cross(n1, nn);
            if (lraw.Length < 1e-9) throw new KernelException($"Face {f} is parallel to the neutral plane and cannot be drafted.");
            var l = lraw.Normalized();
            double d1 = Vec3d.Dot(n1, s.Faces[f].Origin), d2 = neutralPlane.D;
            var p0 = (Vec3d.Cross(nn, lraw) * d1 + Vec3d.Cross(lraw, n1) * d2) / lraw.LengthSquared;
            var lxn = Vec3d.Cross(l, n1);
            double dir = Vec3d.Dot(lxn, pull);
            if (Math.Abs(dir) < 1e-9) throw new KernelException($"Face {f} cannot be drafted about this neutral plane for the given pull direction.");
            double phi = Math.Sign(dir) * angle;
            newN[f] = (n1 * Math.Cos(phi) + lxn * Math.Sin(phi)).Normalized();
            newO[f] = p0;
        }

        var vn = new VertexFaceNormals(s);
        int nv = s.P.Length;
        var moved = new Vec3d[nv];
        var rows = new List<Vec3d>(); var rhs = new List<double>();
        var isDrafted = new bool[s.FaceCount];
        foreach (var f in list) isDrafted[f] = true;
        // Vertices of drafted faces are moved the least distance that puts them on the (new) planes of all their
        // faces; other vertices stay where they are.
        for (int v = 0; v < nv; v++)
        {
            var at = vn.At(v);
            bool touched = false;
            foreach (var (f, _) in at) if (isDrafted[f]) { touched = true; break; }
            if (!touched) { moved[v] = s.P[v]; continue; }
            rows.Clear(); rhs.Clear();
            foreach (var (f, _) in at)
            {
                rows.Add(newN[f]);
                rhs.Add(Vec3d.Dot(newN[f], newO[f] - s.P[v]));
            }
            moved[v] = s.P[v] + PlaneSolver.Solve(rows, rhs, 1e-12 * scale);
        }
        // Every vertex must still lie on all of its faces (otherwise a neighbouring face would warp) and no triangle may flip.
        double tol = 1e-7 * scale;
        for (int v = 0; v < nv; v++)
            foreach (var (f, _) in vn.At(v))
                if (Math.Abs(Vec3d.Dot(newN[f], moved[v] - newO[f])) > tol)
                    throw new KernelException("Drafting these faces would warp a neighbouring face; the faces meeting at a corner cannot stay planar.");
        for (int t = 0; t < s.TriangleCount; t++)
        {
            var (a, b, c) = s.Tri(t);
            var o = Vec3d.Cross(b - a, c - a);
            var na = moved[s.T[3 * t]]; var nb = moved[s.T[3 * t + 1]]; var nc = moved[s.T[3 * t + 2]];
            if (Vec3d.Dot(o, Vec3d.Cross(nb - na, nc - na)) <= 1e-9 * o.LengthSquared)
                throw new KernelException("The draft angle is too large for this shape (a face would collapse or turn inside out).");
        }
        var infos = new FaceInfo[s.FaceCount];
        for (int f = 0; f < infos.Length; f++) infos[f] = s.Faces[f] with { Origin = newO[f], Direction = newN[f] };
        var result = MeshBuilder.Finish(this, moved, (int[])s.T.Clone(), (int[])s.TF.Clone(), infos, true);
        if (!(result.SignedVolume() > 0)) throw new KernelException("Drafting produced an invalid solid.");
        return result;
    }
}
