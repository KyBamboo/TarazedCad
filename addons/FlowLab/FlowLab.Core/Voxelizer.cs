namespace TarazedCad.Flow;

/// <summary>
/// Turns closed triangle meshes into solid cells, and finds where the surface crosses the links between fluid
/// cells and solid ones. A cell is inside a mesh when lines through its centre along x, y and z cross the mesh an odd
/// number of times before reaching it — decided by two of the three, so a small hole in a mesh, or a line grazing an
/// edge, does not spoil it. Each mesh is filled on its own and the results joined, so overlapping bodies stay solid.
/// </summary>
public static class Voxelizer
{
    /// <summary>Marks the cells inside any of the meshes solid (cells already solid stay so).</summary>
    public static void Fill(FlowGrid grid, IReadOnlyList<FlowMesh> meshes)
    {
        var votes = new byte[grid.N];
        var valid = new byte[grid.N];
        foreach (var mesh in meshes)
        {
            Array.Clear(votes); Array.Clear(valid);
            for (int axis = 0; axis < 3; axis++) Cast(grid, mesh, axis, votes, valid);
            for (int i = 0; i < grid.N; i++)
                if (valid[i] > 0 && 2 * votes[i] > valid[i]) grid.Solid[i] = 1;
        }
    }

    // Lines along `axis` through every row of cell centres (nudged by a hair so they never run exactly through a
    // corner or along an edge of the mesh); where they cross the mesh, in order, decides inside and outside.
    private static void Cast(FlowGrid g, FlowMesh mesh, int axis, byte[] votes, byte[] valid)
    {
        int ab = (axis + 1) % 3, ac = (axis + 2) % 3;
        int[] dims = { g.Nx, g.Ny, g.Nz };
        double[] origin = { g.OriginX, g.OriginY, g.OriginZ };
        int na = dims[axis], nb = dims[ab], nc = dims[ac];
        double dx = g.Dx;
        double nudgeB = (1.234567e-4 + 0.31e-4 * axis) * dx, nudgeC = (2.345678e-4 + 0.17e-4 * axis) * dx;
        var hits = new List<double>?[nb * nc];
        var p = mesh.Positions; var t = mesh.Triangles;
        for (int k = 0; k < t.Length; k += 3)
        {
            int i0 = 3 * t[k], i1 = 3 * t[k + 1], i2 = 3 * t[k + 2];
            double a0 = p[i0 + axis], b0 = p[i0 + ab], c0 = p[i0 + ac];
            double a1 = p[i1 + axis], b1 = p[i1 + ab], c1 = p[i1 + ac];
            double a2 = p[i2 + axis], b2 = p[i2 + ab], c2 = p[i2 + ac];
            double area = (b1 - b0) * (c2 - c0) - (b2 - b0) * (c1 - c0);
            if (area == 0) continue;     // edge-on to these lines: they never cross it
            double minB = Math.Min(b0, Math.Min(b1, b2)), maxB = Math.Max(b0, Math.Max(b1, b2));
            double minC = Math.Min(c0, Math.Min(c1, c2)), maxC = Math.Max(c0, Math.Max(c1, c2));
            int jb0 = Math.Max(0, (int)Math.Ceiling((minB - origin[ab] - nudgeB) / dx - 0.5));
            int jb1 = Math.Min(nb - 1, (int)Math.Floor((maxB - origin[ab] - nudgeB) / dx - 0.5));
            int jc0 = Math.Max(0, (int)Math.Ceiling((minC - origin[ac] - nudgeC) / dx - 0.5));
            int jc1 = Math.Min(nc - 1, (int)Math.Floor((maxC - origin[ac] - nudgeC) / dx - 0.5));
            for (int jc = jc0; jc <= jc1; jc++)
            {
                double pc = origin[ac] + (jc + 0.5) * dx + nudgeC;
                for (int jb = jb0; jb <= jb1; jb++)
                {
                    double pb = origin[ab] + (jb + 0.5) * dx + nudgeB;
                    // Where the line meets the triangle's plane, by the triangle's own weights at that point.
                    double w0 = (b1 - pb) * (c2 - pc) - (b2 - pb) * (c1 - pc);
                    double w1 = (b2 - pb) * (c0 - pc) - (b0 - pb) * (c2 - pc);
                    double w2 = (b0 - pb) * (c1 - pc) - (b1 - pb) * (c0 - pc);
                    bool inside = area > 0 ? w0 > 0 && w1 > 0 && w2 > 0 : w0 < 0 && w1 < 0 && w2 < 0;
                    if (!inside) continue;
                    double at = (w0 * a0 + w1 * a1 + w2 * a2) / area;
                    (hits[jb + nb * jc] ??= new List<double>()).Add(at);
                }
            }
        }
        int[] stride = { 1, g.Nx, g.Nx * g.Ny };
        for (int jc = 0; jc < nc; jc++)
            for (int jb = 0; jb < nb; jb++)
            {
                var list = hits[jb + nb * jc];
                int rowStart = jb * stride[ab] + jc * stride[ac];
                bool even = list == null || list.Count % 2 == 0;
                if (list != null) list.Sort();
                int next = 0; bool inside = false;
                for (int ja = 0; ja < na; ja++)
                {
                    double ca = origin[axis] + (ja + 0.5) * dx;
                    while (list != null && next < list.Count && list[next] < ca) { inside = !inside; next++; }
                    int i = rowStart + ja * stride[axis];
                    if (!even) continue;          // an odd count: this line went through a gap in the mesh; no vote
                    valid[i]++;
                    if (inside) votes[i]++;
                }
            }
    }

    /// <summary>
    /// For every fluid cell next to a solid one, where the mesh surface crosses the link between their centres, as
    /// the fraction of the way from the fluid cell (stored in <see cref="FlowGrid.WallHit"/>). Links where no surface
    /// is found (a solid that is not a mesh: a cut-off pocket) are left out and bounce halfway.
    /// </summary>
    public static void WallHits(FlowGrid g, IReadOnlyList<FlowMesh> meshes)
    {
        const int binCells = 2;
        int bx = (g.Nx + binCells - 1) / binCells, by = (g.Ny + binCells - 1) / binCells, bz = (g.Nz + binCells - 1) / binCells;
        var bins = new List<(FlowMesh M, int T)>?[bx * by * bz];
        double binSize = binCells * g.Dx;
        foreach (var m in meshes)
        {
            var p = m.Positions; var t = m.Triangles;
            for (int k = 0; k < t.Length; k += 3)
            {
                double[] lo = { double.MaxValue, double.MaxValue, double.MaxValue }, hi = { double.MinValue, double.MinValue, double.MinValue };
                for (int v = 0; v < 3; v++)
                    for (int a = 0; a < 3; a++) { double c = p[3 * t[k + v] + a]; lo[a] = Math.Min(lo[a], c); hi[a] = Math.Max(hi[a], c); }
                int x0 = Bin(lo[0], g.OriginX, binSize, bx), x1 = Bin(hi[0], g.OriginX, binSize, bx);
                int y0 = Bin(lo[1], g.OriginY, binSize, by), y1 = Bin(hi[1], g.OriginY, binSize, by);
                int z0 = Bin(lo[2], g.OriginZ, binSize, bz), z1 = Bin(hi[2], g.OriginZ, binSize, bz);
                if (hi[0] < g.OriginX || hi[1] < g.OriginY || hi[2] < g.OriginZ) continue;
                if (lo[0] > g.OriginX + g.Nx * g.Dx || lo[1] > g.OriginY + g.Ny * g.Dx || lo[2] > g.OriginZ + g.Nz * g.Dx) continue;
                for (int z = z0; z <= z1; z++)
                    for (int y = y0; y <= y1; y++)
                        for (int x = x0; x <= x1; x++)
                            (bins[x + bx * (y + by * z)] ??= new()).Add((m, k));
            }
        }
        var found = new System.Collections.Concurrent.ConcurrentDictionary<long, float>();
        Parallel.For(0, g.Nz, z =>
        {
            for (int y = 0; y < g.Ny; y++)
                for (int x = 0; x < g.Nx; x++)
                {
                    int i = g.Index(x, y, z);
                    if (g.Solid[i] != 0) continue;
                    for (int q = 1; q < 19; q++)
                    {
                        int sx = x - D3Q19.Cx[q], sy = y - D3Q19.Cy[q], sz = z - D3Q19.Cz[q];
                        if (sx < 0 || sy < 0 || sz < 0 || sx >= g.Nx || sy >= g.Ny || sz >= g.Nz) continue;
                        if (g.Solid[g.Index(sx, sy, sz)] == 0) continue;
                        var from = g.Centre(x, y, z); var to = g.Centre(sx, sy, sz);
                        double best = double.MaxValue;
                        int lx = Math.Min(x, sx) / binCells, hx = Math.Max(x, sx) / binCells;
                        int ly = Math.Min(y, sy) / binCells, hy = Math.Max(y, sy) / binCells;
                        int lz = Math.Min(z, sz) / binCells, hz = Math.Max(z, sz) / binCells;
                        for (int cz = lz; cz <= hz; cz++)
                            for (int cy = ly; cy <= hy; cy++)
                                for (int cx = lx; cx <= hx; cx++)
                                {
                                    var list = bins[cx + bx * (cy + by * cz)];
                                    if (list == null) continue;
                                    foreach (var (m, k) in list)
                                    {
                                        double tHit = Segment(m, k, from, to);
                                        if (tHit < best) best = tHit;
                                    }
                                }
                        if (best <= 1) found[(long)i * 19 + q] = (float)Math.Clamp(best, 1e-3, 1);
                    }
                }
        });
        foreach (var kv in found) g.WallHit[kv.Key] = kv.Value;
    }

    private static int Bin(double c, double origin, double size, int count) =>
        Math.Clamp((int)Math.Floor((c - origin) / size), 0, count - 1);

    // Where the segment from `a` to `b` meets triangle k, as the fraction of the way (Möller–Trumbore); MaxValue if not.
    private static double Segment(FlowMesh m, int k, (double X, double Y, double Z) a, (double X, double Y, double Z) b)
    {
        var p = m.Positions; var t = m.Triangles;
        int i0 = 3 * t[k], i1 = 3 * t[k + 1], i2 = 3 * t[k + 2];
        double e1x = p[i1] - p[i0], e1y = p[i1 + 1] - p[i0 + 1], e1z = p[i1 + 2] - p[i0 + 2];
        double e2x = p[i2] - p[i0], e2y = p[i2 + 1] - p[i0 + 1], e2z = p[i2 + 2] - p[i0 + 2];
        double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
        double px = dy * e2z - dz * e2y, py = dz * e2x - dx * e2z, pz = dx * e2y - dy * e2x;
        double det = e1x * px + e1y * py + e1z * pz;
        if (Math.Abs(det) < 1e-18) return double.MaxValue;
        double inv = 1 / det;
        double sx = a.X - p[i0], sy = a.Y - p[i0 + 1], sz = a.Z - p[i0 + 2];
        double u = (sx * px + sy * py + sz * pz) * inv;
        if (u < -1e-9 || u > 1 + 1e-9) return double.MaxValue;
        double qx = sy * e1z - sz * e1y, qy = sz * e1x - sx * e1z, qz = sx * e1y - sy * e1x;
        double v = (dx * qx + dy * qy + dz * qz) * inv;
        if (v < -1e-9 || u + v > 1 + 1e-9) return double.MaxValue;
        double tt = (e2x * qx + e2y * qy + e2z * qz) * inv;
        return tt >= 0 && tt <= 1 ? tt : double.MaxValue;
    }
}
