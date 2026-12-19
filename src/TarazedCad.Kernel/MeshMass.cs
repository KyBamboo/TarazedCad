using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel;

/// <summary>Mass properties of a closed triangle mesh (divergence theorem over signed tetrahedra; unit density).</summary>
public static class MeshMass
{
    public static MassProperties Compute(ShapeMesh mesh)
    {
        var box = mesh.Bounds();
        var o = box.IsEmpty ? Vec3d.Zero : box.Center; // integrate relative to the bounds centre for accuracy
        double vol = 0, area = 0;
        Vec3d cm = Vec3d.Zero;
        double xx = 0, yy = 0, zz = 0, xy = 0, xz = 0, yz = 0;
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (a0, b0, c0) = mesh.Triangle(t);
            Vec3d a = a0 - o, b = b0 - o, c = c0 - o;
            area += Vec3d.Cross(b - a, c - a).Length * 0.5;
            // Signed volume of the tetrahedron (o, a, b, c). Summed over a closed mesh whose triangles run
            // counter-clockwise seen from outside, the parts outside the solid cancel: the total is its volume.
            double v = Vec3d.Dot(a, Vec3d.Cross(b, c)) / 6.0;
            vol += v;
            // The tetrahedron's centroid is (0 + a + b + c) / 4, weighted by its volume.
            cm += (a + b + c) * (v / 4.0);
            double sx = a.X + b.X + c.X, sy = a.Y + b.Y + c.Y, sz = a.Z + b.Z + c.Z;
            // Second moments of the tetrahedron: ∫x² dV = V/20 · (a.x² + b.x² + c.x² + (a.x + b.x + c.x)²),
            // and the same pattern for the products ∫xy dV.
            double k = v / 20.0;
            xx += k * (a.X * a.X + b.X * b.X + c.X * c.X + sx * sx);
            yy += k * (a.Y * a.Y + b.Y * b.Y + c.Y * c.Y + sy * sy);
            zz += k * (a.Z * a.Z + b.Z * b.Z + c.Z * c.Z + sz * sz);
            xy += k * (a.X * a.Y + b.X * b.Y + c.X * c.Y + sx * sy);
            xz += k * (a.X * a.Z + b.X * b.Z + c.X * c.Z + sx * sz);
            yz += k * (a.Y * a.Z + b.Y * b.Z + c.Y * c.Z + sy * sz);
        }
        if (Math.Abs(vol) < 1e-300) return new MassProperties(0, area, o, new double[9]);
        // Move the moments to the centroid (parallel-axis theorem) and
        // build the inertia tensor: Ixx = ∫(y² + z²) dV, Ixy = −∫xy dV, ...
        var cl = cm / vol;
        double cxx = xx - vol * cl.X * cl.X, cyy = yy - vol * cl.Y * cl.Y, czz = zz - vol * cl.Z * cl.Z;
        double cxy = xy - vol * cl.X * cl.Y, cxz = xz - vol * cl.X * cl.Z, cyz = yz - vol * cl.Y * cl.Z;
        return new MassProperties(vol, area, o + cl, new[] { cyy + czz, -cxy, -cxz, -cxy, cxx + czz, -cyz, -cxz, -cyz, cxx + cyy });
    }
}
