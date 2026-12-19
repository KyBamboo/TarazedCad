using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

public sealed partial class MeshKernel
{
    private static void CheckFinite(params double[] v)
    {
        foreach (var d in v) if (double.IsNaN(d) || double.IsInfinity(d)) throw new KernelException("Dimension is not a finite number.");
    }

    /// <summary>Box faces: 0 -X, 1 +X, 2 -Y, 3 +Y, 4 -Z, 5 +Z (frame axes). Negative sizes extend toward the negative axis.</summary>
    public Shape Box(Frame3d frame, double sx, double sy, double sz)
    {
        CheckFinite(sx, sy, sz);
        if (Math.Abs(sx) < 1e-9 || Math.Abs(sy) < 1e-9 || Math.Abs(sz) < 1e-9) throw new KernelException("Box dimensions must be non-zero.");
        var b = new MeshBuilder(WeldTol(new Box3d(Vec3d.Zero, new Vec3d(Math.Abs(sx), Math.Abs(sy), Math.Abs(sz)))));
        var c = new int[8];
        for (int k = 0; k < 2; k++)
            for (int j = 0; j < 2; j++)
                for (int i = 0; i < 2; i++)
                    c[i + 2 * j + 4 * k] = b.AddVertex(frame.Origin + frame.XDir * (sx * i) + frame.YDir * (sy * j) + frame.ZDir * (sz * k));
        int V(int i, int j, int k) => c[i + 2 * j + 4 * k];
        var o = frame.Origin;
        int f;
        f = b.AddFace(FaceInfo.Plane(o, -frame.XDir)); b.AddQuad(V(0, 0, 0), V(0, 0, 1), V(0, 1, 1), V(0, 1, 0), f);
        f = b.AddFace(FaceInfo.Plane(o, frame.XDir)); b.AddQuad(V(1, 0, 0), V(1, 1, 0), V(1, 1, 1), V(1, 0, 1), f);
        f = b.AddFace(FaceInfo.Plane(o, -frame.YDir)); b.AddQuad(V(0, 0, 0), V(1, 0, 0), V(1, 0, 1), V(0, 0, 1), f);
        f = b.AddFace(FaceInfo.Plane(o, frame.YDir)); b.AddQuad(V(0, 1, 0), V(0, 1, 1), V(1, 1, 1), V(1, 1, 0), f);
        f = b.AddFace(FaceInfo.Plane(o, -frame.ZDir)); b.AddQuad(V(0, 0, 0), V(0, 1, 0), V(1, 1, 0), V(1, 0, 0), f);
        f = b.AddFace(FaceInfo.Plane(o, frame.ZDir)); b.AddQuad(V(0, 0, 1), V(1, 0, 1), V(1, 1, 1), V(0, 1, 1), f);
        return b.Build(this);
    }

    /// <summary>Cylinder faces: 0 side, 1 bottom (-Z), 2 top (+Z).</summary>
    public Shape Cylinder(Frame3d frame, double radius, double height)
    {
        CheckFinite(radius, height);
        if (radius <= 1e-9 || Math.Abs(height) <= 1e-9) throw new KernelException("Cylinder radius and height must be positive.");
        return ConeLike(frame, radius, radius, height);
    }

    /// <summary>Cone faces: 0 side, then bottom (if r1 &gt; 0), then top (if r2 &gt; 0). A cone with r1 == r2 is a cylinder.</summary>
    public Shape Cone(Frame3d frame, double r1, double r2, double height)
    {
        CheckFinite(r1, r2, height);
        if (r1 < 0 || r2 < 0 || (r1 <= 1e-9 && r2 <= 1e-9)) throw new KernelException("Cone radii must be non-negative and not both zero.");
        if (Math.Abs(height) <= 1e-9) throw new KernelException("Cone height must be positive.");
        return ConeLike(frame, r1, r2, height);
    }

    private Shape ConeLike(Frame3d frame, double r1, double r2, double height)
    {
        double rmax = Math.Max(r1, r2);
        int n = Segments(rmax, MathX.TwoPi, 12);
        var b = new MeshBuilder(WeldTol(new Box3d(Vec3d.Zero, new Vec3d(rmax * 2, rmax * 2, Math.Abs(height)))));
        bool apex0 = r1 <= 1e-9, apex1 = r2 <= 1e-9;
        var ring0 = new int[apex0 ? 1 : n]; var ring1 = new int[apex1 ? 1 : n];
        var z = frame.ZDir;
        for (int i = 0; i < n; i++)
        {
            double a = MathX.TwoPi * i / n;
            var dir = frame.XDir * Math.Cos(a) + frame.YDir * Math.Sin(a);
            if (!apex0) ring0[i] = b.AddVertex(frame.Origin + dir * r1);
            if (!apex1) ring1[i] = b.AddVertex(frame.Origin + z * height + dir * r2);
        }
        if (apex0) ring0[0] = b.AddVertex(frame.Origin);
        if (apex1) ring1[0] = b.AddVertex(frame.Origin + z * height);
        bool cyl = Math.Abs(r1 - r2) <= 1e-9 * Math.Max(1, rmax);
        int side = b.AddFace(cyl ? FaceInfo.Cylinder(frame.Origin, z, r1) : FaceInfo.Cone(frame.Origin, z, r1, Math.Atan2(r2 - r1, height)));
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            int a0 = ring0[apex0 ? 0 : i], b0 = ring0[apex0 ? 0 : j], a1 = ring1[apex1 ? 0 : i], b1 = ring1[apex1 ? 0 : j];
            b.AddQuad(a0, b0, b1, a1, side);
        }
        if (!apex0)
        {
            int f = b.AddFace(FaceInfo.Plane(frame.Origin, -z));
            if (!b.AddPlanarRegion(frame, new[] { (IReadOnlyList<int>)ring0 }, f, true)) throw new KernelException("Could not triangulate cone/cylinder base.");
        }
        if (!apex1)
        {
            int f = b.AddFace(FaceInfo.Plane(frame.Origin + z * height, z));
            if (!b.AddPlanarRegion(frame, new[] { (IReadOnlyList<int>)ring1 }, f, false)) throw new KernelException("Could not triangulate cone/cylinder top.");
        }
        return b.Build(this);
    }

    /// <summary>Sphere: a single face (latitude/longitude facets, poles are single vertices).</summary>
    public Shape Sphere(Vec3d center, double radius)
    {
        CheckFinite(radius, center.X, center.Y, center.Z);
        if (radius <= 1e-9) throw new KernelException("Sphere radius must be positive.");
        int n = Segments(radius, MathX.TwoPi, 12);
        int m = Math.Max(6, (n / 2) & ~1);
        return SphereGrid(center, radius, n, m);
    }

    /// <summary>Sphere with explicit longitude/latitude segment counts (used by tests and benchmarks).</summary>
    internal Shape SphereGrid(Vec3d center, double radius, int n, int m)
    {
        var b = new MeshBuilder(Math.Max(1e-9, radius * 1e-7));
        int north = b.AddVertex(center + new Vec3d(0, 0, radius));
        var rings = new int[m - 1][];
        for (int j = 1; j < m; j++)
        {
            double th = Math.PI * j / m;
            rings[j - 1] = new int[n];
            for (int i = 0; i < n; i++)
            {
                double ph = MathX.TwoPi * i / n;
                rings[j - 1][i] = b.AddVertex(center + new Vec3d(Math.Sin(th) * Math.Cos(ph), Math.Sin(th) * Math.Sin(ph), Math.Cos(th)) * radius);
            }
        }
        int south = b.AddVertex(center + new Vec3d(0, 0, -radius));
        int f = b.AddFace(FaceInfo.Sphere(center, radius));
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            b.AddTriangle(north, rings[0][i], rings[0][j], f);
            for (int r = 0; r + 1 < m - 1; r++)
                b.AddQuad(rings[r][i], rings[r + 1][i], rings[r + 1][j], rings[r][j], f);
            b.AddTriangle(south, rings[m - 2][j], rings[m - 2][i], f);
        }
        return b.Build(this);
    }

    /// <summary>Torus: a single face; axis = frame Z.</summary>
    public Shape Torus(Frame3d frame, double majorRadius, double minorRadius)
    {
        CheckFinite(majorRadius, minorRadius);
        if (minorRadius <= 1e-9 || majorRadius <= minorRadius) throw new KernelException("Torus needs 0 < minor radius < major radius.");
        int nu = Segments(majorRadius + minorRadius, MathX.TwoPi, 12);
        int nv = Segments(minorRadius, MathX.TwoPi, 8);
        var b = new MeshBuilder(Math.Max(1e-9, minorRadius * 1e-7));
        var ids = new int[nu, nv];
        for (int i = 0; i < nu; i++)
        {
            double u = MathX.TwoPi * i / nu;
            var radial = frame.XDir * Math.Cos(u) + frame.YDir * Math.Sin(u);
            for (int j = 0; j < nv; j++)
            {
                double v = MathX.TwoPi * j / nv;
                ids[i, j] = b.AddVertex(frame.Origin + radial * (majorRadius + minorRadius * Math.Cos(v)) + frame.ZDir * (minorRadius * Math.Sin(v)));
            }
        }
        int f = b.AddFace(FaceInfo.Torus(frame.Origin, frame.ZDir, majorRadius, minorRadius));
        for (int i = 0; i < nu; i++)
            for (int j = 0; j < nv; j++)
            {
                int i2 = (i + 1) % nu, j2 = (j + 1) % nv;
                b.AddQuad(ids[i, j], ids[i2, j], ids[i2, j2], ids[i, j2], f);
            }
        return b.Build(this);
    }
}
