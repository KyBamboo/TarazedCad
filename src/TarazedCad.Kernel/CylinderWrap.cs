using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel;

/// <summary>
/// Optional kernel capability: solids made by wrapping planar regions around a cylinder (Emboss and Deboss on round
/// lids and cylindrical housings). Both shipped kernels implement it; features test for it with
/// <c>kernel is ICylinderWrapKernel</c> so add-on kernels without it fail with a clear message.
/// </summary>
public interface ICylinderWrapKernel
{
    /// <summary>
    /// Wraps <paramref name="regions"/> around the cylinder of <paramref name="axis"/>. Region coordinates are (u, v):
    /// u = arc length on radius <paramref name="refRadius"/>, counter-clockwise about the axis direction starting at the
    /// radial direction <paramref name="xRef"/>; v = distance along the axis from its origin. So a region drawn on the
    /// plane tangent to the cylinder along the <paramref name="xRef"/> line keeps its size on that radius. Each region
    /// becomes one solid between radii <paramref name="r0"/> &lt; <paramref name="r1"/> with radial side walls; the result
    /// is a compound of them. Regions must span less than one turn.
    /// </summary>
    Shape WrapOnCylinder(IReadOnlyList<Region2d> regions, Axis3d axis, Vec3d xRef, double refRadius, double r0, double r1);
}

/// <summary>Shared argument checks and the (u, v) → 3D map of <see cref="ICylinderWrapKernel"/>.</summary>
public static class CylinderWrap
{
    /// <summary>Validates arguments and returns the unit radial reference (perpendicular to the axis) and circumferential direction.</summary>
    public static (Vec3d X, Vec3d Y, Vec3d Z) Basis(Axis3d axis, Vec3d xRef, double refRadius, double r0, double r1)
    {
        if (!(refRadius > 0) || !(r0 > 0) || !(r1 > r0) || double.IsInfinity(r1)) throw new KernelException($"Cylindrical emboss needs radii 0 < r0 < r1 (got {r0:G4}, {r1:G4}).");
        var z = axis.Direction.Normalized();
        if (z.IsZero()) throw new KernelException("The cylinder axis direction is zero.");
        var x = xRef - z * Vec3d.Dot(xRef, z);
        if (x.Length < 1e-9) throw new KernelException("The wrap reference direction is parallel to the cylinder axis.");
        x = x.Normalized();
        return (x, Vec3d.Cross(z, x), z);
    }

    /// <summary>Point of the wrap at profile coordinates (u, v) and radius r.</summary>
    public static Vec3d Point(Axis3d axis, (Vec3d X, Vec3d Y, Vec3d Z) b, double refRadius, double u, double v, double r)
    {
        // Arc length u on the reference radius → angle about the axis; the point is then placed at radius r.
        double a = u / refRadius;
        return axis.Origin + b.Z * v + (b.X * Math.Cos(a) + b.Y * Math.Sin(a)) * r;
    }

    /// <summary>Checks that the regions span less than one turn (the wrapped solids would overlap themselves).</summary>
    public static void CheckSpan(IReadOnlyList<Region2d> regions, double refRadius)
    {
        if (regions.Count == 0) throw new KernelException("Cylindrical emboss: the profile has no closed region.");
        var box = Box2d.Empty;
        foreach (var r in regions) box.Add(r.Bounds());
        if (box.Size.X >= 2 * Math.PI * refRadius * 0.999)
            throw new KernelException($"The profile is {box.Size.X:G4} mm long but the cylinder circumference is only {2 * Math.PI * refRadius:G4} mm.");
    }
}
