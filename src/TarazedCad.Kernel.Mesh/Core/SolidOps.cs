using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>Structural helpers on <see cref="MeshSolid"/>: extraction, concatenation, orientation fixes.</summary>
internal static class SolidOps
{
    /// <summary>New solid made of the given triangles of <paramref name="s"/> (vertices/faces compacted).</summary>
    public static MeshSolid Extract(MeshKernel k, MeshSolid s, IReadOnlyList<int> triangles)
    {
        var tris = new int[triangles.Count * 3];
        var tf = new int[triangles.Count];
        for (int i = 0; i < triangles.Count; i++)
        {
            int t = triangles[i];
            tris[3 * i] = s.T[3 * t]; tris[3 * i + 1] = s.T[3 * t + 1]; tris[3 * i + 2] = s.T[3 * t + 2];
            tf[i] = s.TF[t];
        }
        return MeshBuilder.Finish(k, s.P, tris, tf, s.Faces, false);
    }

    /// <summary>Concatenates solids into one compound (no welding between them).</summary>
    public static MeshSolid Concat(MeshKernel k, IReadOnlyList<MeshSolid> parts)
    {
        int nv = parts.Sum(p => p.P.Length), nt = parts.Sum(p => p.TriangleCount), nf = parts.Sum(p => p.Faces.Length);
        var pos = new Vec3d[nv]; var tris = new int[nt * 3]; var tf = new int[nt]; var faces = new FaceInfo[nf];
        int vo = 0, to = 0, fo = 0;
        foreach (var p in parts)
        {
            Array.Copy(p.P, 0, pos, vo, p.P.Length);
            for (int i = 0; i < p.T.Length; i++) tris[3 * to + i] = p.T[i] + vo;
            for (int i = 0; i < p.TF.Length; i++) tf[to + i] = p.TF[i] + fo;
            Array.Copy(p.Faces, 0, faces, fo, p.Faces.Length);
            vo += p.P.Length; to += p.TriangleCount; fo += p.Faces.Length;
        }
        return new MeshSolid(k, pos, tris, tf, faces);
    }

    /// <summary>Copy with every triangle flipped (inside-out). Planar metadata is flipped too.</summary>
    public static MeshSolid Flipped(MeshKernel k, MeshSolid s)
    {
        var tris = (int[])s.T.Clone();
        for (int t = 0; t < tris.Length; t += 3) (tris[t + 1], tris[t + 2]) = (tris[t + 2], tris[t + 1]);
        var faces = s.Faces.Select(f => f.Flipped()).ToArray();
        return new MeshSolid(k, s.P, tris, s.TF, faces);
    }

    /// <summary>Flips each connected component whose signed volume is negative (outward orientation).</summary>
    public static MeshSolid OrientOutward(MeshKernel k, MeshSolid s)
    {
        var topo = s.Topology;
        var vol = new double[topo.ComponentCount];
        for (int t = 0; t < s.TriangleCount; t++)
        {
            var (a, b, c) = s.Tri(t);
            vol[topo.Component[t]] += Vec3d.Dot(a, Vec3d.Cross(b, c));
        }
        if (vol.All(v => v >= 0)) return s;
        var tris = (int[])s.T.Clone();
        for (int t = 0; t < s.TriangleCount; t++)
            if (vol[topo.Component[t]] < 0) (tris[3 * t + 1], tris[3 * t + 2]) = (tris[3 * t + 2], tris[3 * t + 1]);
        return MeshBuilder.Finish(k, s.P, tris, s.TF, s.Faces, false);
    }
}

/// <summary>Point-in-solid test by ray parity (several jittered directions, majority vote).</summary>
internal static class Inside
{
    private static readonly Vec3d[] Dirs =
    {
        new Vec3d(0.5773, 0.5731, 0.5819).Normalized(),
        new Vec3d(-0.3351, 0.9013, 0.2767).Normalized(),
        new Vec3d(0.2113, -0.4217, 0.8821).Normalized(),
    };

    /// <summary>
    /// True if p is inside the closed mesh: a ray from p crosses the surface an odd number of times. A single ray can
    /// be fooled by hitting an edge or vertex exactly (counted twice or not at all), so three fixed, deliberately
    /// irrational-looking directions vote and two must agree. Cost: O(triangles) per ray.
    /// </summary>
    public static bool Contains(MeshSolid s, Vec3d p)
    {
        if (s.IsEmpty || !s.Bounds.Contains(p)) return false;
        int votes = 0;
        foreach (var d in Dirs)
            if (Parity(s, p, d)) votes++;
        return votes >= 2;
    }

    private static bool Parity(MeshSolid s, Vec3d o, Vec3d d)
    {
        int hits = 0;
        var ray = new Ray3d(o, d);
        for (int t = 0; t < s.TriangleCount; t++)
        {
            var (a, b, c) = s.Tri(t);
            if (ray.IntersectTriangle(a, b, c, out _, out _, out _)) hits++;
        }
        return (hits & 1) == 1;
    }
}

/// <summary>Mass properties from the divergence theorem (unit density).</summary>
internal static class MassCalc
{
    public static MassProperties Compute(MeshSolid s)
    {
        var o = s.IsEmpty ? Vec3d.Zero : s.Bounds.Center; // integrate relative to the bounds centre for accuracy
        double vol = 0, area = 0;
        Vec3d cm = Vec3d.Zero;
        double xx = 0, yy = 0, zz = 0, xy = 0, xz = 0, yz = 0;
        for (int t = 0; t < s.TriangleCount; t++)
        {
            var (a0, b0, c0) = s.Tri(t);
            Vec3d a = a0 - o, b = b0 - o, c = c0 - o;
            area += Vec3d.Cross(b - a, c - a).Length * 0.5;
            // Tetrahedron (o, a, b, c): signed volume det / 6, centroid (a + b + c) / 4 (o is the origin here), and
            // second moments from the closed-form tetrahedron integrals ∫x² dV = V/20 (Σ xᵢ² + (Σ xᵢ)²) etc.
            double det = Vec3d.Dot(a, Vec3d.Cross(b, c));
            double v = det / 6.0;
            vol += v;
            cm += (a + b + c) * (v / 4.0);
            double sx = a.X + b.X + c.X, sy = a.Y + b.Y + c.Y, sz = a.Z + b.Z + c.Z;
            double k = v / 20.0;
            xx += k * (a.X * a.X + b.X * b.X + c.X * c.X + sx * sx);
            yy += k * (a.Y * a.Y + b.Y * b.Y + c.Y * c.Y + sy * sy);
            zz += k * (a.Z * a.Z + b.Z * b.Z + c.Z * c.Z + sz * sz);
            xy += k * (a.X * a.Y + b.X * b.Y + c.X * c.Y + sx * sy);
            xz += k * (a.X * a.Z + b.X * b.Z + c.X * c.Z + sx * sz);
            yz += k * (a.Y * a.Z + b.Y * b.Z + c.Y * c.Z + sy * sz);
        }
        if (Math.Abs(vol) < 1e-300)
            return new MassProperties(0, area, o, new double[9]);
        var cl = cm / vol; // centroid relative to o
        // Inertia about the centroid: second moments minus the parallel-axis term.
        double cxx = xx - vol * cl.X * cl.X, cyy = yy - vol * cl.Y * cl.Y, czz = zz - vol * cl.Z * cl.Z;
        double cxy = xy - vol * cl.X * cl.Y, cxz = xz - vol * cl.X * cl.Z, cyz = yz - vol * cl.Y * cl.Z;
        // Inertia tensor (row-major 3 × 3, unit density, mm⁵): Ixx = ∫(y² + z²) dV, products of inertia negated.
        var inertia = new[]
        {
            cyy + czz, -cxy, -cxz,
            -cxy, cxx + czz, -cyz,
            -cxz, -cyz, cxx + cyy,
        };
        return new MassProperties(vol, area, o + cl, inertia);
    }
}
