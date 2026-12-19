using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Geometry;

/// <summary>
/// Carries texture coordinates and vertex colours from a source mesh (an imported, textured mesh) onto another
/// tessellation of the same surface (the kernel solid made from it, possibly modified by later features). Each target
/// triangle takes the source triangle nearest to it (preferring one facing the same way) and evaluates that triangle's
/// attributes affinely at its corners, so regions that still coincide with the source get exact UVs and new faces get a
/// planar extension of the nearest texture patch. The result is un-indexed (three vertices per triangle) so seams stay
/// sharp; faces, edges and triangle-to-face mapping are unchanged.
/// </summary>
public static class MeshAttributeTransfer
{
    /// <summary>
    /// Returns a copy of <paramref name="target"/> with UVs/colours from <paramref name="source"/>, or
    /// <paramref name="target"/> itself if the source has neither. Both meshes must be in the same coordinates.
    /// </summary>
    public static ShapeMesh Transfer(ShapeMesh target, ShapeMesh source)
    {
        bool uvs = source.UVs.Count == source.Positions.Count && source.UVs.Count > 0;
        bool cols = source.Colors.Count == source.Positions.Count && source.Colors.Count > 0;
        if ((!uvs && !cols) || target.IsEmpty || source.IsEmpty) return target;
        var grid = new TriangleGrid(source);
        var r = new ShapeMesh { Faces = target.Clone().Faces, Edges = target.Clone().Edges };
        bool hasN = target.Normals.Count == target.Positions.Count;
        for (int t = 0; t < target.TriangleCount; t++)
        {
            int ia = target.Indices[3 * t], ib = target.Indices[3 * t + 1], ic = target.Indices[3 * t + 2];
            var a = target.Positions[ia]; var b = target.Positions[ib]; var c = target.Positions[ic];
            var n = Vec3d.Cross(b - a, c - a).Normalized();
            // One source triangle per target triangle, looked up from the target's centroid, so all three corners
            // use the same affine UV map and the target triangle's texture is not torn.
            int s = grid.Nearest((a + b + c) / 3.0, n);
            int first = r.Positions.Count;
            foreach (var (p, vi) in new[] { (a, ia), (b, ib), (c, ic) })
            {
                r.Positions.Add(p);
                r.Normals.Add(hasN ? target.Normals[vi] : n);
                if (s < 0) { if (uvs) r.UVs.Add(default); if (cols) r.Colors.Add(ColorRgba.White); continue; }
                var (w0, w1, w2) = Barycentric(source, s, p);
                int s0 = source.Indices[3 * s], s1 = source.Indices[3 * s + 1], s2 = source.Indices[3 * s + 2];
                if (uvs) r.UVs.Add(source.UVs[s0] * w0 + source.UVs[s1] * w1 + source.UVs[s2] * w2);
                if (cols)
                {
                    // Colours are interpolated inside the triangle only (no extrapolation past its corners).
                    double c0 = Math.Max(0, w0), c1 = Math.Max(0, w1), c2 = Math.Max(0, w2), sum = Math.Max(1e-12, c0 + c1 + c2);
                    var ca = source.Colors[s0]; var cb = source.Colors[s1]; var cc = source.Colors[s2];
                    float f0 = (float)(c0 / sum), f1 = (float)(c1 / sum), f2 = (float)(c2 / sum);
                    r.Colors.Add(new ColorRgba(ca.R * f0 + cb.R * f1 + cc.R * f2, ca.G * f0 + cb.G * f1 + cc.G * f2,
                        ca.B * f0 + cb.B * f1 + cc.B * f2, ca.A * f0 + cb.A * f1 + cc.A * f2));
                }
            }
            r.AddTriangle(first, first + 1, first + 2, target.TriangleFace.Count > t ? target.TriangleFace[t] : -1);
        }
        return r;
    }

    /// <summary>Barycentric coordinates of p projected into the plane of source triangle s (may be outside 0..1).</summary>
    private static (double, double, double) Barycentric(ShapeMesh m, int s, Vec3d p)
    {
        var a = m.Positions[m.Indices[3 * s]]; var b = m.Positions[m.Indices[3 * s + 1]]; var c = m.Positions[m.Indices[3 * s + 2]];
        // Solves p − a ≈ v·(b − a) + w·(c − a) in the least-squares sense (2x2 normal equations, Cramer's rule),
        // which is the same as projecting p into the triangle's plane first. Degenerate triangles return corner a.
        var v0 = b - a; var v1 = c - a; var v2 = p - a;
        double d00 = Vec3d.Dot(v0, v0), d01 = Vec3d.Dot(v0, v1), d11 = Vec3d.Dot(v1, v1), d20 = Vec3d.Dot(v2, v0), d21 = Vec3d.Dot(v2, v1);
        double den = d00 * d11 - d01 * d01;
        if (Math.Abs(den) < 1e-30) return (1, 0, 0);
        double v = (d11 * d20 - d01 * d21) / den, w = (d00 * d21 - d01 * d20) / den;
        return (1 - v - w, v, w);
    }

    /// <summary>Squared distance from p to triangle (a, b, c) (Ericson, Real-Time Collision Detection 5.1.5).</summary>
    internal static double DistanceSquared(Vec3d p, Vec3d a, Vec3d b, Vec3d c)
    {
        // Works out which Voronoi region of the triangle p projects into (one of the 3 corners, 3 edges, or the
        // interior), testing corners first, and measures to the closest point of that feature.
        var ab = b - a; var ac = c - a; var ap = p - a;
        double d1 = Vec3d.Dot(ab, ap), d2 = Vec3d.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return ap.LengthSquared;
        var bp = p - b; double d3 = Vec3d.Dot(ab, bp), d4 = Vec3d.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return bp.LengthSquared;
        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) { double v = d1 / (d1 - d3); return (p - (a + ab * v)).LengthSquared; }
        var cp = p - c; double d5 = Vec3d.Dot(ab, cp), d6 = Vec3d.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return cp.LengthSquared;
        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) { double w = d2 / (d2 - d6); return (p - (a + ac * w)).LengthSquared; }
        double va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) { double w = (d4 - d3) / (d4 - d3 + (d5 - d6)); return (p - (b + (c - b) * w)).LengthSquared; }
        double den = 1 / (va + vb + vc);
        double vv = vb * den, ww = vc * den;
        return (p - (a + ab * vv + ac * ww)).LengthSquared;
    }

    /// <summary>Uniform grid over source triangles for nearest-triangle queries.</summary>
    private sealed class TriangleGrid
    {
        private readonly ShapeMesh _m;
        private readonly Vec3d _min;
        private readonly double _cell;
        private readonly int _nx, _ny, _nz;
        private readonly Dictionary<long, List<int>> _cells = new();
        private readonly Vec3d[] _normals;

        public TriangleGrid(ShapeMesh m)
        {
            _m = m;
            var box = Box3d.Empty;
            foreach (var p in m.Positions) box.Add(p);
            var size = box.Max - box.Min;
            double diag = Math.Max(1e-9, size.Length);
            // Cell size shrinks with the cube root of the triangle count, so the cell count grows roughly in step
            // with the triangle count; floored at 1e-4 of the diagonal to bound memory on huge meshes.
            _cell = Math.Max(diag / Math.Max(1, Math.Cbrt(m.TriangleCount) * 1.5), diag * 1e-4);
            _min = box.Min;
            _nx = (int)(size.X / _cell) + 1; _ny = (int)(size.Y / _cell) + 1; _nz = (int)(size.Z / _cell) + 1;
            _normals = new Vec3d[m.TriangleCount];
            for (int t = 0; t < m.TriangleCount; t++)
            {
                var (a, b, c) = m.Triangle(t);
                _normals[t] = Vec3d.Cross(b - a, c - a).Normalized();
                // Register the triangle in every cell its bounding box touches (conservative, may over-cover).
                var lo = Cell(Vec3d.Min(a, Vec3d.Min(b, c))); var hi = Cell(Vec3d.Max(a, Vec3d.Max(b, c)));
                for (int x = lo.X; x <= hi.X; x++)
                    for (int y = lo.Y; y <= hi.Y; y++)
                        for (int z = lo.Z; z <= hi.Z; z++)
                        {
                            long k = Key(x, y, z);
                            if (!_cells.TryGetValue(k, out var list)) _cells[k] = list = new List<int>(4);
                            list.Add(t);
                        }
            }
        }

        private (int X, int Y, int Z) Cell(Vec3d p) => (
            Math.Clamp((int)Math.Floor((p.X - _min.X) / _cell), 0, _nx - 1),
            Math.Clamp((int)Math.Floor((p.Y - _min.Y) / _cell), 0, _ny - 1),
            Math.Clamp((int)Math.Floor((p.Z - _min.Z) / _cell), 0, _nz - 1));

        // Spatial hash with large primes (Teschner et al. 2003). Two cells can share a key; that only adds extra
        // candidate triangles to a lookup, never loses one, since distances are computed exactly afterwards.
        private static long Key(int x, int y, int z) => ((long)x * 73856093) ^ ((long)y * 19349663) ^ ((long)z * 83492791);

        /// <summary>
        /// Nearest source triangle to p; a triangle facing away from n (by more than ~80°) counts as farther, so thin
        /// walls take the texture of their own side.
        /// </summary>
        public int Nearest(Vec3d p, Vec3d n)
        {
            var (cx, cy, cz) = Cell(p);
            int best = -1; double bestD = double.PositiveInfinity;
            int maxRing = Math.Max(_nx, Math.Max(_ny, _nz));
            // Search outward in cubic shells of cells around p's cell: ring 0 is the cell itself, ring k the cells
            // exactly k steps away along the farthest axis.
            for (int ring = 0; ring <= maxRing; ring++)
            {
                // Stop when the closest point any cell of this ring could hold is farther than the best found.
                if (best >= 0 && (ring - 1) * _cell > Math.Sqrt(bestD)) break;
                for (int x = cx - ring; x <= cx + ring; x++)
                    for (int y = cy - ring; y <= cy + ring; y++)
                        for (int z = cz - ring; z <= cz + ring; z++)
                        {
                            if (Math.Max(Math.Abs(x - cx), Math.Max(Math.Abs(y - cy), Math.Abs(z - cz))) != ring) continue;
                            if (x < 0 || y < 0 || z < 0 || x >= _nx || y >= _ny || z >= _nz) continue;
                            if (!_cells.TryGetValue(Key(x, y, z), out var list)) continue;
                            foreach (var t in list)
                            {
                                var (a, b, c) = _m.Triangle(t);
                                double d = DistanceSquared(p, a, b, c);
                                // 0.17 ≈ cos 80°: a triangle facing further away is penalised (4x the squared
                                // distance plus one cell²), not excluded, so it still wins if nothing else is near.
                                if (!n.IsZero() && Vec3d.Dot(_normals[t], n) < 0.17) d = d * 4 + _cell * _cell;
                                if (d < bestD) { bestD = d; best = t; }
                            }
                        }
            }
            return best;
        }
    }
}
