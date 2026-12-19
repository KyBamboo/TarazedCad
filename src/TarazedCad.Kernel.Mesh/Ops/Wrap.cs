using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>
/// Cylindrical wrap for Emboss/Deboss on cylinders. Each region is polygonised with the kernel chord tolerance in its
/// (u, v) parameter plane, triangulated, and every triangle is split along iso-angle lines u = k·Δu so no facet spans
/// more angle than the chord tolerance allows on the outer radius. Shared triangle edges are split at the same
/// points (cached by edge), so the result is watertight. The solid is the two cylindrical caps and the radial walls.
/// </summary>
public sealed partial class MeshKernel : ICylinderWrapKernel
{
    public Shape WrapOnCylinder(IReadOnlyList<Region2d> regions, Axis3d axis, Vec3d xRef, double refRadius, double r0, double r1)
    {
        var basis = CylinderWrap.Basis(axis, xRef, refRadius, r0, r1);
        CylinderWrap.CheckSpan(regions, refRadius);
        // Angular grid step: the largest angle whose chord on the outer radius r1 stays within the chord tolerance
        // (sagitta r(1 − cos(Δθ/2)) = tol), capped at 5°. u is arc length at the reference radius, so in the (u, v)
        // plane the grid lines are du = Δθ × refRadius apart.
        double dTheta = Math.Min(MaxArcStep, 2 * Math.Acos(Math.Max(-1, 1 - ChordTolerance / r1)));
        double du = Math.Max(dTheta * refRadius, 1e-9);
        var box = Box2d.Empty;
        foreach (var r in regions) box.Add(r.Bounds());
        double extent = Math.Max(Math.Max(box.Size.X, box.Size.Y), r1) + (axis.Origin.Length);
        var b = new MeshBuilder(WeldTol(new Box3d(Vec3d.Zero, new Vec3d(extent, extent, extent))));
        double eps = Math.Max(1e-12, Math.Max(box.Size.X, box.Size.Y) * 1e-10);
        var z = basis.Z;
        foreach (var region in regions)
        {
            var rn = region.Normalized();
            var loops = new List<LoopPoly> { LoopPoly.Polygonize(rn.Outer, ChordTolerance) };
            foreach (var h in rn.Holes) loops.Add(LoopPoly.Polygonize(h, ChordTolerance));
            loops.RemoveAll(l => l.Count < 3);
            if (loops.Count == 0 || loops[0].SignedArea() <= 0) continue;
            b.BeginLump();
            // ---- 2D vertices: boundary points refined at the grid lines
            var uv = new List<Vec2d>();
            var refined = new List<List<int>>();   // vertex ids per loop
            var refinedSeg = new List<List<int>>(); // source segment per refined edge
            foreach (var l in loops)
            {
                var ids = new List<int>(); var segs = new List<int>();
                for (int i = 0; i < l.Count; i++)
                {
                    var a = l.Pts[i]; var c = l.Pts[(i + 1) % l.Count];
                    ids.Add(uv.Count); uv.Add(a); segs.Add(l.EdgeSeg[i]);
                    foreach (var p in Crossings(a, c, du, eps)) { ids.Add(uv.Count); uv.Add(p); segs.Add(l.EdgeSeg[i]); }
                }
                refined.Add(ids); refinedSeg.Add(segs);
            }
            var polys = refined.Select(ids => (IReadOnlyList<PolyVertex>)ids.Select(id => new PolyVertex(uv[id], id)).ToList()).ToList();
            var tris = new List<int>();
            if (!Triangulator.TryTriangulate(polys, tris)) throw new KernelException("Cylindrical emboss: a profile region could not be triangulated.");
            // ---- split triangles along the grid lines
            var edgeCuts = new Dictionary<(int, int), List<int>>();
            List<int> Cuts(int a, int c)
            {
                var key = a < c ? (a, c) : (c, a);
                if (!edgeCuts.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    foreach (var p in Crossings(uv[key.Item1], uv[key.Item2], du, eps)) { list.Add(uv.Count); uv.Add(p); }
                    edgeCuts[key] = list;
                }
                if (a < c) return list;
                var rev = new List<int>(list); rev.Reverse();
                return rev;
            }
            var pieces = new List<List<int>>();
            for (int t = 0; t < tris.Count; t += 3)
            {
                int a = tris[t], c = tris[t + 1], d = tris[t + 2];
                var poly = new List<int> { a };
                poly.AddRange(Cuts(a, c)); poly.Add(c);
                poly.AddRange(Cuts(c, d)); poly.Add(d);
                poly.AddRange(Cuts(d, a));
                SplitByGrid(poly, uv, du, eps, pieces);
            }
            // ---- caps
            int capOut = b.AddFace(FaceInfo.Cylinder(axis.Origin, z, r1));
            int capIn = b.AddFace(FaceInfo.Cylinder(axis.Origin, z, r0));
            var id0 = new int[uv.Count]; var id1 = new int[uv.Count];
            for (int i = 0; i < uv.Count; i++)
            {
                id0[i] = b.AddVertex(CylinderWrap.Point(axis, basis, refRadius, uv[i].X, uv[i].Y, r0));
                id1[i] = b.AddVertex(CylinderWrap.Point(axis, basis, refRadius, uv[i].X, uv[i].Y, r1));
            }
            foreach (var piece in pieces)
            {
                var pt = new List<int>();
                if (piece.Count == 3) pt.AddRange(piece);
                else if (!Triangulator.TryTriangulate(new[] { (IReadOnlyList<PolyVertex>)piece.Select(id => new PolyVertex(uv[id], id)).ToList() }, pt))
                    for (int k = 1; k + 1 < piece.Count; k++) { pt.Add(piece[0]); pt.Add(piece[k]); pt.Add(piece[k + 1]); }
                // The same 2D triangle is placed on the outer cylinder as is and on the inner
                // one with reversed winding, so both caps face out of the wrapped solid.
                for (int k = 0; k < pt.Count; k += 3)
                {
                    b.AddTriangle(id1[pt[k]], id1[pt[k + 1]], id1[pt[k + 2]], capOut);
                    b.AddTriangle(id0[pt[k]], id0[pt[k + 2]], id0[pt[k + 1]], capIn);
                }
            }
            // ---- radial walls, one face per source curve
            for (int li = 0; li < refined.Count; li++)
            {
                var ids = refined[li]; var segs = refinedSeg[li];
                var faceOf = new Dictionary<int, int>();
                for (int i = 0; i < ids.Count; i++)
                {
                    int p = ids[i], q = ids[(i + 1) % ids.Count];
                    if (!faceOf.TryGetValue(segs[i], out var f)) faceOf[segs[i]] = f = b.AddFace(FaceInfo.Other());
                    b.AddQuad(id0[p], id0[q], id1[q], id1[p], f);
                }
            }
        }
        if (b.TriangleCount == 0) throw new KernelException("Cylindrical emboss: the profile has no closed region.");
        return b.Build(this);
    }

    /// <summary>Points where segment a→c crosses the lines u = k·du strictly between its ends (in order from a).</summary>
    private static IEnumerable<Vec2d> Crossings(Vec2d a, Vec2d c, double du, double eps)
    {
        double lo = Math.Min(a.X, c.X), hi = Math.Max(a.X, c.X);
        if (hi - lo <= 2 * eps) yield break;
        long k0 = (long)Math.Floor((lo + eps) / du) + 1, k1 = (long)Math.Ceiling((hi - eps) / du) - 1;
        if (k1 < k0) yield break;
        bool up = c.X > a.X;
        for (long i = 0; i <= k1 - k0; i++)
        {
            long k = up ? k0 + i : k1 - i;
            double u = k * du;
            if (u <= lo + eps || u >= hi - eps) continue;
            double t = (u - a.X) / (c.X - a.X);
            yield return new Vec2d(u, a.Y + (c.Y - a.Y) * t);
        }
    }

    /// <summary>Splits a convex polygon (vertex ids, crossings already inserted on its edges) into pieces within one grid cell.</summary>
    private static void SplitByGrid(List<int> poly, List<Vec2d> uv, double du, double eps, List<List<int>> outPieces)
    {
        double lo = poly.Min(i => uv[i].X), hi = poly.Max(i => uv[i].X);
        long k = (long)Math.Floor((lo + eps) / du) + 1;
        double u = k * du;
        if (!(u < hi - eps))
        {
            outPieces.Add(poly);
            return;
        }
        // Vertices on the cut line (exactly two for a convex polygon crossing it).
        var on = new List<int>();
        for (int i = 0; i < poly.Count; i++) if (Math.Abs(uv[poly[i]].X - u) <= eps * 4) on.Add(i);
        if (on.Count < 2) { outPieces.Add(poly); return; } // degenerate sliver: keep (sagitta stays tiny)
        int i0 = on[0], i1 = on[^1];
        if (on.Count > 2)
        {
            // Choose the pair farthest apart along v (the actual chord).
            double best = -1;
            for (int x = 0; x < on.Count; x++)
                for (int y = x + 1; y < on.Count; y++)
                {
                    double d = Math.Abs(uv[poly[on[x]]].Y - uv[poly[on[y]]].Y);
                    if (d > best) { best = d; i0 = on[x]; i1 = on[y]; }
                }
            if (i0 > i1) (i0, i1) = (i1, i0);
        }
        var a = new List<int>(); var c = new List<int>();
        for (int i = i0; i <= i1; i++) a.Add(poly[i]);
        for (int i = i1; i != i0; i = (i + 1) % poly.Count) c.Add(poly[i]);
        c.Add(poly[i0]);
        if (a.Count < 3 || c.Count < 3) { outPieces.Add(poly); return; }
        SplitByGrid(a, uv, du, eps, outPieces);
        SplitByGrid(c, uv, du, eps, outPieces);
    }
}
