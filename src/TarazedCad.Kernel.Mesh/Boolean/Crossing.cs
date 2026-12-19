using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>Finds triangles of two meshes that intersect each other and classifies the remaining patches.</summary>
internal static class Crossing
{
    private static long Key(long x, long y, long z) => unchecked((x * 73856093L) ^ (y * 19349663L) ^ (z * 83492791L));

    /// <summary>Marks intersecting triangle pairs (within <paramref name="eps"/>). Returns true if any pair was found.</summary>
    /// <remarks>
    /// Broad phase: b's candidate triangles are binned in a hashed uniform grid whose cell is 1.5 × their mean
    /// bounding-box extent; triangles spanning more than 64 cells go on a "big" list that every query checks. For each
    /// candidate of a, the triangles sharing a cell pass a box test (eps slack) and then the exact
    /// <see cref="TriTri"/> test. Only the flags matter, so a pair whose triangles are both already marked is skipped.
    /// </remarks>
    public static bool Find(MeshSolid a, IReadOnlyList<int> aInt, MeshSolid b, IReadOnlyList<int> bInt, double eps, bool[] aCross, bool[] bCross)
    {
        int nb = b.TriangleCount;
        var bMin = new Vec3d[nb]; var bMax = new Vec3d[nb];
        double sum = 0;
        foreach (var t in bInt)
        {
            Bounds(b, t, out var mn, out var mx);
            bMin[t] = mn; bMax[t] = mx;
            var e = mx - mn; sum += Math.Max(e.X, Math.Max(e.Y, e.Z));
        }
        double cell = Math.Max(sum / Math.Max(1, bInt.Count) * 1.5, eps * 100);
        double inv = 1.0 / cell;
        var grid = new Dictionary<long, List<int>>(bInt.Count * 2, LongComparer.Instance);
        var big = new List<int>();
        foreach (var t in bInt)
        {
            Range(bMin[t], bMax[t], inv, out var x0, out var x1, out var y0, out var y1, out var z0, out var z1);
            if ((x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 64) { big.Add(t); continue; }
            for (long x = x0; x <= x1; x++) for (long y = y0; y <= y1; y++) for (long z = z0; z <= z1; z++)
                    {
                        var k = Key(x, y, z);
                        if (!grid.TryGetValue(k, out var l)) grid[k] = l = new List<int>(2);
                        l.Add(t);
                    }
        }
        // stamp[tb] = last a-triangle that tested tb, so a b-triangle found in several cells is tested once per query.
        var stamp = new int[nb]; Array.Fill(stamp, -1);
        bool any = false;
        void Test(int ta, Vec3d amin, Vec3d amax, int tb)
        {
            if (amax.X < bMin[tb].X - eps || amin.X > bMax[tb].X + eps || amax.Y < bMin[tb].Y - eps || amin.Y > bMax[tb].Y + eps
                || amax.Z < bMin[tb].Z - eps || amin.Z > bMax[tb].Z + eps) return;
            if (aCross[ta] && bCross[tb]) return;
            var (p0, p1, p2) = a.Tri(ta); var (q0, q1, q2) = b.Tri(tb);
            if (TriTri(p0, p1, p2, q0, q1, q2, eps)) { aCross[ta] = true; bCross[tb] = true; any = true; }
        }
        foreach (var ta in aInt)
        {
            Bounds(a, ta, out var amin, out var amax);
            Range(amin, amax, inv, out var x0, out var x1, out var y0, out var y1, out var z0, out var z1);
            if ((x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 64)
            {
                foreach (var tb in bInt) Test(ta, amin, amax, tb);
                continue;
            }
            for (long x = x0; x <= x1; x++) for (long y = y0; y <= y1; y++) for (long z = z0; z <= z1; z++)
                    {
                        if (!grid.TryGetValue(Key(x, y, z), out var l)) continue;
                        foreach (var tb in l)
                        {
                            if (stamp[tb] == ta) continue;
                            stamp[tb] = ta;
                            Test(ta, amin, amax, tb);
                        }
                    }
            foreach (var tb in big) { if (stamp[tb] == ta) continue; stamp[tb] = ta; Test(ta, amin, amax, tb); }
        }
        return any;
    }

    private static void Bounds(MeshSolid s, int t, out Vec3d mn, out Vec3d mx)
    {
        var (a, b, c) = s.Tri(t);
        mn = Vec3d.Min(a, Vec3d.Min(b, c)); mx = Vec3d.Max(a, Vec3d.Max(b, c));
    }

    private static void Range(Vec3d mn, Vec3d mx, double inv, out long x0, out long x1, out long y0, out long y1, out long z0, out long z1)
    {
        x0 = (long)Math.Floor(mn.X * inv); x1 = (long)Math.Floor(mx.X * inv);
        y0 = (long)Math.Floor(mn.Y * inv); y1 = (long)Math.Floor(mx.Y * inv);
        z0 = (long)Math.Floor(mn.Z * inv); z1 = (long)Math.Floor(mx.Z * inv);
    }

    /// <summary>Triangle-triangle intersection test (Moller's interval overlap) with a distance slack; coplanar overlap counts as intersecting.</summary>
    /// <remarks>
    /// Möller (1997): (1) signed distances of a's corners to b's plane; all on one side (beyond eps) means no contact.
    /// (2) The same for b against a's plane. (3) Otherwise both triangles cross the line where the planes meet, with
    /// direction d = na × nb; each triangle covers an interval of that line. The intervals are compared on the
    /// coordinate axis where d is largest (a cheap projection that keeps the order of points), with the eps slack
    /// stretched by that projection. Distances within eps of a plane are snapped to 0 (vertex on the plane). Coplanar
    /// triangles are reported as intersecting without further test: conservative, as callers only need candidates.
    /// </remarks>
    public static bool TriTri(Vec3d a0, Vec3d a1, Vec3d a2, Vec3d b0, Vec3d b1, Vec3d b2, double eps)
    {
        var na = Vec3d.Cross(a1 - a0, a2 - a0); var nb = Vec3d.Cross(b1 - b0, b2 - b0);
        double la = na.Length, lb = nb.Length;
        if (la < 1e-300 || lb < 1e-300) return false;
        na /= la; nb /= lb;
        Span<double> da = stackalloc double[3]; Span<double> db = stackalloc double[3];
        da[0] = Vec3d.Dot(nb, a0 - b0); da[1] = Vec3d.Dot(nb, a1 - b0); da[2] = Vec3d.Dot(nb, a2 - b0);
        for (int i = 0; i < 3; i++) if (Math.Abs(da[i]) < eps) da[i] = 0;
        if ((da[0] > 0 && da[1] > 0 && da[2] > 0) || (da[0] < 0 && da[1] < 0 && da[2] < 0)) return false;
        db[0] = Vec3d.Dot(na, b0 - a0); db[1] = Vec3d.Dot(na, b1 - a0); db[2] = Vec3d.Dot(na, b2 - a0);
        for (int i = 0; i < 3; i++) if (Math.Abs(db[i]) < eps) db[i] = 0;
        if ((db[0] > 0 && db[1] > 0 && db[2] > 0) || (db[0] < 0 && db[1] < 0 && db[2] < 0)) return false;
        if (da[0] == 0 && da[1] == 0 && da[2] == 0) return true; // coplanar: bbox overlap already established
        var d = Vec3d.Cross(na, nb);
        int axis = d.MaxAxis;
        if (!Interval(a0, a1, a2, da, axis, out var amin, out var amax)) return false;
        if (!Interval(b0, b1, b2, db, axis, out var bmin, out var bmax)) return false;
        double slack = eps * 2 / Math.Max(1e-3, Math.Abs(d[axis]) / Math.Max(1e-300, d.Length));
        return Math.Max(amin, bmin) <= Math.Min(amax, bmax) + slack;
    }

    /// <summary>
    /// Interval (on coordinate <paramref name="axis"/>) of the triangle's points that lie on the other plane:
    /// corners with distance 0, and where an edge goes from one side to the other (linear interpolation at d = 0).
    /// </summary>
    private static bool Interval(Vec3d p0, Vec3d p1, Vec3d p2, Span<double> d, int axis, out double lo, out double hi)
    {
        lo = double.MaxValue; hi = double.MinValue;
        Span<Vec3d> p = stackalloc Vec3d[3] { p0, p1, p2 };
        for (int i = 0; i < 3; i++)
        {
            if (d[i] == 0) { double v = p[i][axis]; lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
            int j = (i + 1) % 3;
            if ((d[i] > 0 && d[j] < 0) || (d[i] < 0 && d[j] > 0))
            {
                double t = d[i] / (d[i] - d[j]);
                double v = p[i][axis] + (p[j][axis] - p[i][axis]) * t;
                lo = Math.Min(lo, v); hi = Math.Max(hi, v);
            }
        }
        return lo <= hi;
    }

    /// <summary>
    /// For every non-crossing triangle: is it inside <paramref name="other"/>? Triangles are grouped into patches connected
    /// through shared edges (never crossing the other surface), and each patch is classified once by ray casting.
    /// </summary>
    public static bool[] InsideFlags(MeshSolid s, bool[] cross, bool[] inZone, MeshSolid other)
    {
        int nt = s.TriangleCount;
        var topo = s.Topology;
        var inside = new bool[nt];
        var seen = new bool[nt];
        var stack = new Stack<int>();
        var patch = new List<int>();
        for (int seed = 0; seed < nt; seed++)
        {
            if (cross[seed] || seen[seed]) continue;
            patch.Clear();
            stack.Push(seed); seen[seed] = true;
            bool far = false; int rep = seed; double bestArea = -1;
            while (stack.Count > 0)
            {
                int t = stack.Pop();
                patch.Add(t);
                if (!inZone[t]) far = true;
                double area = s.TriCross(t).LengthSquared;
                if (area > bestArea) { bestArea = area; rep = t; }
                for (int k = 0; k < 3; k++)
                {
                    int n = topo.Neighbor[3 * t + k];
                    if (n < 0 || cross[n] || seen[n]) continue;
                    seen[n] = true; stack.Push(n);
                }
            }
            // A patch that reaches outside the other operand's enlarged box cannot be inside it (the patch never
            // crosses the other surface, so it is all in or all out): no ray cast needed. Otherwise one ray-parity test
            // at the centroid of the patch's largest triangle (the most reliable probe) decides for the whole patch.
            bool ins = false;
            if (!far)
            {
                var (a, b, c) = s.Tri(rep);
                ins = Inside.Contains(other, (a + b + c) / 3.0);
            }
            if (ins) foreach (var t in patch) inside[t] = true;
        }
        return inside;
    }
}
