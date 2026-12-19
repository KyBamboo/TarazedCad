using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>
/// Surface metadata of one topological face of a mesh solid. Mirrors <see cref="MeshFace"/> plus the
/// extra parameters the mesh kernel needs to recognise and merge faces that lie on the same surface.
/// </summary>
/// <param name="Kind">Analytic surface type, or <see cref="SurfaceKind.Other"/> for free-form facets.</param>
/// <param name="Origin">Plane: point on plane. Cylinder/cone/torus/revolution: point on axis. Sphere: centre.</param>
/// <param name="Direction">Plane: outward unit normal. Axis-symmetric surfaces: unit axis.</param>
/// <param name="Radius">Cylinder/sphere radius, torus major radius, cone radius at <paramref name="Origin"/>.</param>
/// <param name="Radius2">Torus minor radius; cone semi-angle in radians (positive = radius grows along Direction).</param>
internal sealed record FaceInfo(SurfaceKind Kind, Vec3d Origin, Vec3d Direction, double Radius = 0, double Radius2 = 0)
{
    public ColorRgba? Color { get; init; }
    public string? Name { get; init; }

    public static FaceInfo Plane(Vec3d origin, Vec3d normal) => new(SurfaceKind.Plane, origin, normal.Normalized());
    public static FaceInfo Cylinder(Vec3d axisOrigin, Vec3d axis, double radius) => new(SurfaceKind.Cylinder, axisOrigin, axis.Normalized(), radius);
    public static FaceInfo Cone(Vec3d axisOrigin, Vec3d axis, double radiusAtOrigin, double semiAngle) => new(SurfaceKind.Cone, axisOrigin, axis.Normalized(), radiusAtOrigin, semiAngle);
    public static FaceInfo Sphere(Vec3d center, double radius) => new(SurfaceKind.Sphere, center, Vec3d.UnitZ, radius);
    public static FaceInfo Torus(Vec3d center, Vec3d axis, double major, double minor) => new(SurfaceKind.Torus, center, axis.Normalized(), major, minor);
    public static FaceInfo Other(SurfaceKind kind = SurfaceKind.Other) => new(kind, Vec3d.Zero, Vec3d.Zero);

    public bool IsPlane => Kind == SurfaceKind.Plane;

    public MeshFace ToMeshFace() => new() { Kind = Kind, Origin = Origin, Direction = Direction, Radius = Radius, Color = Color, Name = Name };

    public static FaceInfo FromMeshFace(MeshFace f) => new(f.Kind, f.Origin, f.Direction, f.Radius) { Color = f.Color, Name = f.Name };

    /// <summary>Metadata of the same face seen from the other side (used when a boolean flips a tool face).</summary>
    public FaceInfo Flipped() => Kind == SurfaceKind.Plane ? this with { Direction = -Direction } : this;

    /// <summary>
    /// Maps the metadata through an affine transform. Non-uniform scaling keeps planes exact but turns
    /// curved analytic surfaces into generic ones.
    /// </summary>
    public FaceInfo Transformed(Mat4d m, bool uniform, double scale)
    {
        switch (Kind)
        {
            case SurfaceKind.Plane:
                return this with { Origin = m.TransformPoint(Origin), Direction = m.TransformNormal(Direction) };
            case SurfaceKind.Other:
            case SurfaceKind.BSpline:
            case SurfaceKind.Offset:
                return this;
            default:
                if (!uniform) return this with { Kind = SurfaceKind.Other, Origin = Vec3d.Zero, Direction = Vec3d.Zero, Radius = 0, Radius2 = 0 };
                return this with
                {
                    Origin = m.TransformPoint(Origin),
                    Direction = Direction.IsZero() ? Direction : m.TransformVector(Direction).Normalized(),
                    Radius = Radius * scale,
                    Radius2 = Kind == SurfaceKind.Cone ? Radius2 : Radius2 * scale,
                };
        }
    }

    /// <summary>True if both records describe the same analytic surface with the same orientation.</summary>
    public bool SameSurface(FaceInfo o, double tol)
    {
        if (Kind != o.Kind) return false;
        const double angTol = 1e-7;
        switch (Kind)
        {
            case SurfaceKind.Plane:
                return Vec3d.Dot(Direction, o.Direction) > 1 - angTol && Math.Abs(Vec3d.Dot(Direction, o.Origin - Origin)) <= tol;
            case SurfaceKind.Cylinder:
                return Math.Abs(Math.Abs(Vec3d.Dot(Direction, o.Direction)) - 1) < angTol && Math.Abs(Radius - o.Radius) <= tol && AxisDistance(o.Origin) <= tol;
            case SurfaceKind.Sphere:
                return Math.Abs(Radius - o.Radius) <= tol && Vec3d.Distance(Origin, o.Origin) <= tol;
            case SurfaceKind.Torus:
                return Math.Abs(Math.Abs(Vec3d.Dot(Direction, o.Direction)) - 1) < angTol && Vec3d.Distance(Origin, o.Origin) <= tol
                       && Math.Abs(Radius - o.Radius) <= tol && Math.Abs(Radius2 - o.Radius2) <= tol;
            case SurfaceKind.Cone:
                {
                    if (Math.Abs(Math.Abs(Vec3d.Dot(Direction, o.Direction)) - 1) >= angTol || AxisDistance(o.Origin) > tol) return false;
                    // Compare the radius both cones have at o.Origin and their opening angles.
                    var sgn = Vec3d.Dot(Direction, o.Direction) > 0 ? 1.0 : -1.0;
                    var h = Vec3d.Dot(o.Origin - Origin, Direction);
                    var r = Radius + Math.Tan(Radius2) * h;
                    return Math.Abs(r - o.Radius) <= tol && Math.Abs(Radius2 - sgn * o.Radius2) < 1e-7;
                }
            default:
                return false;
        }
    }

    private double AxisDistance(Vec3d p)
    {
        var d = p - Origin;
        return (d - Direction * Vec3d.Dot(d, Direction)).Length;
    }

    /// <summary>Analytic outward-or-inward normal at <paramref name="p"/> for curved kinds (zero when unknown).</summary>
    public Vec3d AnalyticNormal(Vec3d p)
    {
        switch (Kind)
        {
            case SurfaceKind.Plane: return Direction;
            case SurfaceKind.Cylinder:
                {
                    var d = p - Origin;
                    return (d - Direction * Vec3d.Dot(d, Direction)).Normalized();
                }
            case SurfaceKind.Sphere: return (p - Origin).Normalized();
            case SurfaceKind.Torus:
                {
                    var d = p - Origin;
                    var radial = (d - Direction * Vec3d.Dot(d, Direction)).Normalized();
                    if (radial.IsZero()) return Vec3d.Zero;
                    return (p - (Origin + radial * Radius)).Normalized();
                }
            case SurfaceKind.Cone:
                {
                    var d = p - Origin;
                    var radial = (d - Direction * Vec3d.Dot(d, Direction)).Normalized();
                    if (radial.IsZero()) return Vec3d.Zero;
                    return (radial * Math.Cos(Radius2) - Direction * Math.Sin(Radius2)).Normalized();
                }
            default: return Vec3d.Zero;
        }
    }
}
