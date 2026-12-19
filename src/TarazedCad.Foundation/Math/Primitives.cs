using System.Text.Json.Serialization;

namespace TarazedCad.Mathematics;

/// <summary>
/// Right-handed orthonormal coordinate frame. Used for sketch planes, primitive placement and
/// construction geometry. Local (u, v) on the frame maps to Origin + u*XDir + v*YDir; ZDir is the plane normal.
/// </summary>
public readonly struct Frame3d : IEquatable<Frame3d>
{
    public Vec3d Origin { get; }
    public Vec3d XDir { get; }
    public Vec3d YDir { get; }
    public Vec3d ZDir => Vec3d.Cross(XDir, YDir);

    [JsonConstructor]
    public Frame3d(Vec3d origin, Vec3d xDir, Vec3d yDir)
    {
        Origin = origin;
        var x = xDir.Normalized();
        // Gram-Schmidt so callers can pass slightly non-orthogonal axes.
        var y = (yDir - x * Vec3d.Dot(x, yDir)).Normalized();
        if (y.IsZero()) y = Vec3d.Cross(x.AnyPerpendicular(), x).Normalized();
        XDir = x; YDir = y;
    }

    /// <summary>Builds a frame from an origin and a normal, choosing a stable X direction.</summary>
    public static Frame3d FromNormal(Vec3d origin, Vec3d normal, Vec3d? xHint = null)
    {
        var z = normal.Normalized();
        Vec3d x;
        // Use the hint only if it is not (nearly) parallel to the normal; strip its normal component so it lies in
        // the plane. The 1e-12 threshold on the squared cross length means sin(angle) above about 1e-6 for unit inputs.
        if (xHint is { } h && Vec3d.Cross(h, z).LengthSquared > 1e-12) x = (h - z * Vec3d.Dot(h, z)).Normalized();
        else
        {
            // Project world X onto the plane; fall back to world Y when the normal is along X.
            x = Vec3d.UnitX - z * z.X;
            if (x.LengthSquared < 1e-6) x = Vec3d.UnitY - z * z.Y;
            x = x.Normalized();
        }
        // z × x completes a right-handed set, so the frame's ZDir (x × y) equals the requested normal.
        var y = Vec3d.Cross(z, x);
        return new Frame3d(origin, x, y);
    }

    /// <summary>World XY plane (normal +Z).</summary>
    public static readonly Frame3d XY = new(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY);
    /// <summary>World XZ plane (normal -Y in a right-handed frame; matches Fusion's "front" sketch plane orientation).</summary>
    public static readonly Frame3d XZ = new(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ);
    /// <summary>World YZ plane (normal +X).</summary>
    public static readonly Frame3d YZ = new(Vec3d.Zero, Vec3d.UnitY, Vec3d.UnitZ);

    public Vec3d PointAt(double u, double v) => Origin + XDir * u + YDir * v;
    public Vec3d PointAt(Vec2d uv) => PointAt(uv.X, uv.Y);
    public Vec3d VectorAt(Vec2d d) => XDir * d.X + YDir * d.Y;

    /// <summary>Projects a world point to local (u, v) coordinates (drops the normal component).</summary>
    public Vec2d ToLocal(Vec3d p) { var d = p - Origin; return new Vec2d(Vec3d.Dot(d, XDir), Vec3d.Dot(d, YDir)); }
    public Vec3d ToLocal3(Vec3d p) { var d = p - Origin; return new Vec3d(Vec3d.Dot(d, XDir), Vec3d.Dot(d, YDir), Vec3d.Dot(d, ZDir)); }

    /// <summary>Local→world matrix.</summary>
    public Mat4d ToMatrix() => Mat4d.FromBasis(Origin, XDir, YDir, ZDir);
    public static Frame3d FromMatrix(Mat4d m) => new(m.Translation, m.AxisX, m.AxisY);
    public Frame3d Transformed(Mat4d m) => new(m.TransformPoint(Origin), m.TransformVector(XDir), m.TransformVector(YDir));
    /// <summary>Same axes, origin moved <paramref name="distance"/> along the normal (an offset plane).</summary>
    public Frame3d Offset(double distance) => new(Origin + ZDir * distance, XDir, YDir);
    /// <summary>Reverses the normal by negating X (Y kept), which also mirrors local u coordinates.</summary>
    public Frame3d Flipped() => new(Origin, -XDir, YDir);
    public Plane3d Plane => new(Origin, ZDir);

    public bool Equals(Frame3d o) => Origin.Equals(o.Origin) && XDir.Equals(o.XDir) && YDir.Equals(o.YDir);
    public override bool Equals(object? obj) => obj is Frame3d f && Equals(f);
    public override int GetHashCode() => HashCode.Combine(Origin, XDir, YDir);
    public override string ToString() => $"Frame(o={Origin}, x={XDir}, y={YDir})";
}

/// <summary>Infinite plane: points p with Dot(Normal, p) = D.</summary>
public readonly struct Plane3d
{
    public Vec3d Normal { get; }
    public double D { get; }
    public Plane3d(Vec3d point, Vec3d normal) { Normal = normal.Normalized(); D = Vec3d.Dot(Normal, point); }
    /// <summary>The point of the plane closest to the world origin (not the point it was built from).</summary>
    public Vec3d Point => Normal * D;
    /// <summary>Distance from the plane, positive on the side the normal points to.</summary>
    public double SignedDistance(Vec3d p) => Vec3d.Dot(Normal, p) - D;
    public Vec3d Project(Vec3d p) => p - Normal * SignedDistance(p);
    public Vec3d Reflect(Vec3d p) => p - Normal * (2 * SignedDistance(p));
    public Plane3d Flipped() => new(Point, -Normal);

    /// <summary>
    /// Ray/plane hit: t is the distance along the (unit) ray direction, and may be negative (plane behind the
    /// origin). False only when the ray is parallel to the plane.
    /// </summary>
    public bool Intersect(Ray3d ray, out double t)
    {
        var den = Vec3d.Dot(Normal, ray.Direction);
        if (Math.Abs(den) < 1e-12) { t = 0; return false; }
        t = (D - Vec3d.Dot(Normal, ray.Origin)) / den;
        return true;
    }
}

/// <summary>Infinite line through <c>Origin</c> with unit <c>Direction</c>: revolve axes, mirror lines, etc.</summary>
public readonly struct Axis3d
{
    public Vec3d Origin { get; }
    public Vec3d Direction { get; }
    [JsonConstructor]
    public Axis3d(Vec3d origin, Vec3d direction) { Origin = origin; Direction = direction.Normalized(); }
    public static readonly Axis3d X = new(Vec3d.Zero, Vec3d.UnitX);
    public static readonly Axis3d Y = new(Vec3d.Zero, Vec3d.UnitY);
    public static readonly Axis3d Z = new(Vec3d.Zero, Vec3d.UnitZ);
    public Vec3d ClosestPoint(Vec3d p) => Origin + Direction * Vec3d.Dot(p - Origin, Direction);
    public double DistanceTo(Vec3d p) => Vec3d.Distance(p, ClosestPoint(p));
    public Axis3d Transformed(Mat4d m) => new(m.TransformPoint(Origin), m.TransformVector(Direction));
    public override string ToString() => $"Axis(o={Origin}, d={Direction})";
}

/// <summary>Half-line from <c>Origin</c> along unit <c>Direction</c>, so a parameter t is a distance in mm.</summary>
public readonly struct Ray3d
{
    public Vec3d Origin { get; }
    public Vec3d Direction { get; }
    public Ray3d(Vec3d origin, Vec3d direction) { Origin = origin; Direction = direction.Normalized(); }
    public Vec3d At(double t) => Origin + Direction * t;

    /// <summary>Möller–Trumbore. Returns true with distance t and barycentrics (u, v) on hit.</summary>
    public bool IntersectTriangle(Vec3d a, Vec3d b, Vec3d c, out double t, out double u, out double v, bool cullBack = false)
    {
        t = u = v = 0;
        // Solves Origin + t·Dir = a + u·(b−a) + v·(c−a) by Cramer's rule, using triple products for the determinants.
        var e1 = b - a; var e2 = c - a;
        var p = Vec3d.Cross(Direction, e2);
        // det is the signed volume of (Dir, e1, e2): ~0 means the ray runs parallel to the triangle's plane. Its sign
        // tells which side was hit; back-face culling rejects det <= 0 (triangle seen clockwise from the ray).
        var det = Vec3d.Dot(e1, p);
        if (cullBack ? det < 1e-14 : Math.Abs(det) < 1e-14) return false;
        var inv = 1.0 / det;
        var s = Origin - a;
        u = Vec3d.Dot(s, p) * inv;
        if (u < 0 || u > 1) return false;
        var q = Vec3d.Cross(s, e1);
        v = Vec3d.Dot(Direction, q) * inv;
        // Inside the triangle when u, v >= 0 and u + v <= 1 (barycentric weights of b and c).
        if (v < 0 || u + v > 1) return false;
        t = Vec3d.Dot(e2, q) * inv;
        // Small positive minimum so a ray starting on a surface does not immediately re-hit it.
        return t > 1e-9;
    }

    /// <summary>Closest approach parameters between this ray and a segment [a, b]. Returns distance.</summary>
    public double DistanceToSegment(Vec3d a, Vec3d b, out double tRay, out double sSeg)
    {
        // Ericson, Real-Time Collision Detection 5.1.9, with the first primitive a half-infinite ray.
        var d1 = Direction; var d2 = b - a; var r = Origin - a;
        double aa = Vec3d.Dot(d1, d1), e = Vec3d.Dot(d2, d2), f = Vec3d.Dot(d2, r), c = Vec3d.Dot(d1, r), bb = Vec3d.Dot(d1, d2);
        double t, s;
        // Zero-length segment: just project its point onto the ray (t clamped to >= 0 because it is a ray).
        if (e < 1e-18) { s = 0; t = Math.Max(0, -c / aa); }
        else
        {
            // den = |d1|²|d2|² − (d1·d2)² is zero for parallel lines; then any t works, so start from the ray origin.
            var den = aa * e - bb * bb;
            t = den > 1e-18 ? Math.Max(0, (bb * f - c * e) / den) : 0;
            s = (bb * t + f) / e;
            // If the best s falls off either end of the segment, clamp it and recompute the ray point for that end.
            if (s < 0) { s = 0; t = Math.Max(0, -c / aa); }
            else if (s > 1) { s = 1; t = Math.Max(0, (bb - c) / aa); }
        }
        tRay = t; sSeg = s;
        return Vec3d.Distance(Origin + d1 * t, a + d2 * s);
    }
}

/// <summary>Axis-aligned bounding box. Mutable so it can be grown in place with <see cref="Add(Vec3d)"/>.</summary>
public struct Box3d
{
    public Vec3d Min, Max;
    public Box3d(Vec3d min, Vec3d max) { Min = min; Max = max; }
    /// <summary>
    /// Inverted box (Min = +max, Max = -max) so the first <see cref="Add(Vec3d)"/> sets both corners.
    /// </summary>
    public static Box3d Empty => new(new Vec3d(double.MaxValue, double.MaxValue, double.MaxValue), new Vec3d(double.MinValue, double.MinValue, double.MinValue));
    public readonly bool IsEmpty => Min.X > Max.X || Min.Y > Max.Y || Min.Z > Max.Z;
    public readonly Vec3d Center => (Min + Max) * 0.5;
    public readonly Vec3d Size => IsEmpty ? Vec3d.Zero : Max - Min;
    public readonly double Diagonal => Size.Length;
    public void Add(Vec3d p) { Min = Vec3d.Min(Min, p); Max = Vec3d.Max(Max, p); }
    public void Add(Box3d b) { if (b.IsEmpty) return; Add(b.Min); Add(b.Max); }
    public readonly Box3d Inflated(double d) => new(Min - new Vec3d(d, d, d), Max + new Vec3d(d, d, d));
    public readonly bool Contains(Vec3d p, double tol = 0) => p.X >= Min.X - tol && p.Y >= Min.Y - tol && p.Z >= Min.Z - tol && p.X <= Max.X + tol && p.Y <= Max.Y + tol && p.Z <= Max.Z + tol;
    public readonly bool Overlaps(Box3d b, double tol = 0) => !(b.Min.X > Max.X + tol || b.Max.X < Min.X - tol || b.Min.Y > Max.Y + tol || b.Max.Y < Min.Y - tol || b.Min.Z > Max.Z + tol || b.Max.Z < Min.Z - tol);
    public readonly IEnumerable<Vec3d> Corners()
    {
        // Bits 0, 1, 2 of i choose Min or Max for X, Y, Z respectively.
        for (int i = 0; i < 8; i++)
            yield return new Vec3d((i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z);
    }
    /// <summary>
    /// Box around the 8 transformed corners. Still axis-aligned, so a rotated box comes back larger than the
    /// rotated shape.
    /// </summary>
    public readonly Box3d Transformed(Mat4d m)
    {
        if (IsEmpty) return this;
        var b = Empty;
        foreach (var c in Corners()) b.Add(m.TransformPoint(c));
        return b;
    }
    /// <summary>Slab test; returns entry/exit distances.</summary>
    public readonly bool IntersectRay(Ray3d r, out double tMin, out double tMax)
    {
        // Each axis gives an interval of t where the ray is between that axis's two faces (a "slab"); the box is hit
        // where all three intervals overlap. Narrow [tMin, tMax] one axis at a time and stop once it is empty.
        tMin = double.NegativeInfinity; tMax = double.PositiveInfinity;
        for (int a = 0; a < 3; a++)
        {
            var o = r.Origin[a]; var d = r.Direction[a];
            // Ray parallel to this slab: it is either always inside it or never.
            if (Math.Abs(d) < 1e-300) { if (o < Min[a] || o > Max[a]) return false; continue; }
            var t1 = (Min[a] - o) / d; var t2 = (Max[a] - o) / d;
            if (t1 > t2) (t1, t2) = (t2, t1);
            tMin = Math.Max(tMin, t1); tMax = Math.Min(tMax, t2);
            if (tMin > tMax) return false;
        }
        // tMax < 0 means the whole box is behind the ray origin. tMin may be negative (origin inside the box).
        return tMax >= 0;
    }
    public override readonly string ToString() => IsEmpty ? "Box(empty)" : $"Box({Min} .. {Max})";
}

/// <summary>2D axis-aligned bounding box; same "inverted when empty" convention as <see cref="Box3d"/>.</summary>
public struct Box2d
{
    public Vec2d Min, Max;
    public Box2d(Vec2d min, Vec2d max) { Min = min; Max = max; }
    public static Box2d Empty => new(new Vec2d(double.MaxValue, double.MaxValue), new Vec2d(double.MinValue, double.MinValue));
    public readonly bool IsEmpty => Min.X > Max.X || Min.Y > Max.Y;
    public readonly Vec2d Center => (Min + Max) * 0.5;
    public readonly Vec2d Size => IsEmpty ? Vec2d.Zero : Max - Min;
    public void Add(Vec2d p) { Min = new Vec2d(Math.Min(Min.X, p.X), Math.Min(Min.Y, p.Y)); Max = new Vec2d(Math.Max(Max.X, p.X), Math.Max(Max.Y, p.Y)); }
    public void Add(Box2d b) { if (b.IsEmpty) return; Add(b.Min); Add(b.Max); }
    public readonly bool Contains(Vec2d p, double tol = 0) => p.X >= Min.X - tol && p.Y >= Min.Y - tol && p.X <= Max.X + tol && p.Y <= Max.Y + tol;
    public readonly bool Overlaps(Box2d b, double tol = 0) => !(b.Min.X > Max.X + tol || b.Max.X < Min.X - tol || b.Min.Y > Max.Y + tol || b.Max.Y < Min.Y - tol);
}
