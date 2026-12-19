using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Rendering;

/// <summary>
/// Projects a <see cref="RenderDecal"/> onto a triangle mesh, producing the patch of surface it covers with UVs into the
/// artwork — what the viewport draws (the path tracer evaluates the same projection per ray hit instead). Triangles that
/// face away from the projector or lie outside its depth range are skipped; the rest are clipped to the decal rectangle.
/// </summary>
public static class DecalProjector
{
    /// <summary>
    /// Builds the decal patch in the mesh's coordinates, lifted by <paramref name="lift"/> along each surface normal so it
    /// draws over the surface. UVs follow the texture convention (v = 0 at the top of the artwork).
    /// </summary>
    public static ShapeMesh BuildPatch(ShapeMesh mesh, RenderDecal decal, double lift)
    {
        var patch = new ShapeMesh();
        if (!(decal.Width > 0) || !(decal.Height > 0) || mesh.IsEmpty) return patch;
        var (r, u, n) = decal.Axes();
        double hw = decal.Width * 0.5, hh = decal.Height * 0.5;
        double depth = Math.Max(0, decal.Depth) + 1e-6, front = Math.Max(0.002 * decal.Depth, 1e-4) + 0.01;
        var o = decal.Origin;
        bool hasN = mesh.Normals.Count == mesh.Positions.Count;
        var poly = new List<(Vec3d P, Vec3d N, double U, double V, double H)>(8);
        var tmp = new List<(Vec3d P, Vec3d N, double U, double V, double H)>(8);

        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int ia = mesh.Indices[3 * t], ib = mesh.Indices[3 * t + 1], ic = mesh.Indices[3 * t + 2];
            var a = mesh.Positions[ia]; var b = mesh.Positions[ib]; var c = mesh.Positions[ic];
            var gn = Vec3d.Cross(b - a, c - a);
            double gl = gn.Length;
            if (!(gl > 1e-18)) continue;
            gn /= gl;
            if (Vec3d.Dot(gn, n) < 0.2) continue;
            poly.Clear();
            foreach (var (p, vi) in new[] { (a, ia), (b, ib), (c, ic) })
            {
                var q = p - o;
                var vn = hasN ? mesh.Normals[vi] : gn;
                poly.Add((p, vn, Vec3d.Dot(q, r) / hw, Vec3d.Dot(q, u) / hh, Vec3d.Dot(q, n)));
            }
            // Quick reject when all corners are outside one boundary.
            if (poly.All(x => x.U < -1) || poly.All(x => x.U > 1) || poly.All(x => x.V < -1) || poly.All(x => x.V > 1)
                || poly.All(x => x.H < -depth) || poly.All(x => x.H > front)) continue;
            Clip(poly, tmp, x => x.U + 1);
            Clip(poly, tmp, x => 1 - x.U);
            Clip(poly, tmp, x => x.V + 1);
            Clip(poly, tmp, x => 1 - x.V);
            Clip(poly, tmp, x => x.H + depth);
            Clip(poly, tmp, x => front - x.H);
            if (poly.Count < 3) continue;
            int first = patch.Positions.Count;
            foreach (var v in poly)
            {
                var nn = v.N.IsZero() ? gn : v.N.Normalized();
                patch.Positions.Add(v.P + nn * lift);
                patch.Normals.Add(nn);
                patch.UVs.Add(new Vec2d(0.5 + 0.5 * v.U, 0.5 - 0.5 * v.V));
            }
            for (int k = 1; k + 1 < poly.Count; k++) patch.AddTriangle(first, first + k, first + k + 1);
        }
        return patch;
    }

    private static void Clip(List<(Vec3d P, Vec3d N, double U, double V, double H)> poly, List<(Vec3d P, Vec3d N, double U, double V, double H)> tmp,
        Func<(Vec3d P, Vec3d N, double U, double V, double H), double> dist)
    {
        if (poly.Count == 0) return;
        tmp.Clear();
        for (int i = 0; i < poly.Count; i++)
        {
            var cur = poly[i]; var nxt = poly[(i + 1) % poly.Count];
            double dc = dist(cur), dn = dist(nxt);
            if (dc >= 0) tmp.Add(cur);
            if ((dc >= 0) != (dn >= 0))
            {
                double s = dc / (dc - dn);
                tmp.Add((cur.P + (nxt.P - cur.P) * s, cur.N + (nxt.N - cur.N) * s, cur.U + (nxt.U - cur.U) * s, cur.V + (nxt.V - cur.V) * s, cur.H + (nxt.H - cur.H) * s));
            }
        }
        poly.Clear(); poly.AddRange(tmp);
    }
}
