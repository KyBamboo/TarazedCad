using System.Globalization;
using System.Runtime.CompilerServices;

namespace TarazedCad.Mathematics;

/// <summary>Shared numeric helpers. All modelling math is double precision; lengths are millimetres, angles radians.</summary>
public static class MathX
{
    /// <summary>
    /// Near-zero threshold for lengths and divisors: far below any meaningful model size, yet well above double
    /// round-off (about 1e-16 relative), so it separates "degenerate" from "small but real".
    /// </summary>
    public const double Eps = 1e-9;
    /// <summary>Default geometric tolerance in model units (mm).</summary>
    public const double LinearTol = 1e-6;
    /// <summary>Angular tolerance in radians.</summary>
    public const double AngularTol = 1e-9;
    public const double Pi = Math.PI;
    public const double TwoPi = 2.0 * Math.PI;
    public const double HalfPi = 0.5 * Math.PI;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Lerp(double a, double b, double t) => a + (b - a) * t;
    public static double Deg(double radians) => radians * (180.0 / Math.PI);
    public static double Rad(double degrees) => degrees * (Math.PI / 180.0);
    /// <summary>
    /// Mixed absolute/relative comparison: below magnitude 1 the tolerance is absolute; above it, it scales with the
    /// larger operand so big coordinates are not held to an absolute 1e-9.
    /// </summary>
    public static bool NearlyEqual(double a, double b, double tol = 1e-9) => Math.Abs(a - b) <= tol * Math.Max(1.0, Math.Max(Math.Abs(a), Math.Abs(b)));

    /// <summary>Normalises an angle into [0, 2π).</summary>
    public static double WrapAngle(double a)
    {
        // C#'s % keeps the sign of the dividend, so a negative input lands in (-2π, 0] and needs one 2π added.
        a %= TwoPi;
        return a < 0 ? a + TwoPi : a;
    }

    /// <summary>Normalises an angle into (-π, π].</summary>
    public static double WrapAngleSigned(double a)
    {
        a = WrapAngle(a);
        return a > Math.PI ? a - TwoPi : a;
    }
}

/// <summary>
/// Immutable 2D double vector. Used for sketch-plane (u, v) coordinates, profile loops and drawing-sheet points;
/// what the axes mean depends on the frame the caller is working in.
/// </summary>
public readonly struct Vec2d : IEquatable<Vec2d>
{
    public readonly double X, Y;
    public Vec2d(double x, double y) { X = x; Y = y; }

    public static readonly Vec2d Zero = new(0, 0);
    public static readonly Vec2d UnitX = new(1, 0);
    public static readonly Vec2d UnitY = new(0, 1);

    public double Length => Math.Sqrt(X * X + Y * Y);
    public double LengthSquared => X * X + Y * Y;
    /// <summary>Unit vector in the same direction, or <see cref="Zero"/> (not NaN) for a near-zero vector.</summary>
    public Vec2d Normalized() { var l = Length; return l > MathX.Eps ? new Vec2d(X / l, Y / l) : Zero; }
    /// <summary>Counter-clockwise perpendicular.</summary>
    public Vec2d Perp() => new(-Y, X);
    public double Angle => Math.Atan2(Y, X);

    public static Vec2d operator +(Vec2d a, Vec2d b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2d operator -(Vec2d a, Vec2d b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2d operator -(Vec2d a) => new(-a.X, -a.Y);
    public static Vec2d operator *(Vec2d a, double s) => new(a.X * s, a.Y * s);
    public static Vec2d operator *(double s, Vec2d a) => new(a.X * s, a.Y * s);
    public static Vec2d operator /(Vec2d a, double s) => new(a.X / s, a.Y / s);

    public static double Dot(Vec2d a, Vec2d b) => a.X * b.X + a.Y * b.Y;
    // Positive when b turns counter-clockwise from a, negative when clockwise, zero when parallel; its magnitude is
    // the area of the parallelogram spanned by a and b. Most orientation and side-of-line tests are built on this.
    /// <summary>2D cross product (z component of the 3D cross).</summary>
    public static double Cross(Vec2d a, Vec2d b) => a.X * b.Y - a.Y * b.X;
    public static double Distance(Vec2d a, Vec2d b) => (a - b).Length;
    public static Vec2d Lerp(Vec2d a, Vec2d b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    /// <summary>Point at angle <paramref name="a"/> (radians, CCW from +X) and radius <paramref name="r"/>.</summary>
    public static Vec2d FromAngle(double a, double r = 1) => new(Math.Cos(a) * r, Math.Sin(a) * r);
    /// <summary>Rotates counter-clockwise by <paramref name="angle"/> radians about the origin.</summary>
    public Vec2d Rotate(double angle) { var c = Math.Cos(angle); var s = Math.Sin(angle); return new(X * c - Y * s, X * s + Y * c); }

    // Equality is exact bit-for-bit (as needed for hashing); use ApproxEquals for geometric "same point" tests.
    public bool Equals(Vec2d o) => X == o.X && Y == o.Y;
    public override bool Equals(object? obj) => obj is Vec2d v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(X, Y);
    public static bool operator ==(Vec2d a, Vec2d b) => a.Equals(b);
    public static bool operator !=(Vec2d a, Vec2d b) => !a.Equals(b);
    public bool ApproxEquals(Vec2d o, double tol = MathX.LinearTol) => Math.Abs(X - o.X) <= tol && Math.Abs(Y - o.Y) <= tol;
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"({X:G6}, {Y:G6})");
}

/// <summary>Immutable 3D double vector, used both for points and for directions (model units are mm).</summary>
public readonly struct Vec3d : IEquatable<Vec3d>
{
    public readonly double X, Y, Z;
    public Vec3d(double x, double y, double z) { X = x; Y = y; Z = z; }

    public static readonly Vec3d Zero = new(0, 0, 0);
    public static readonly Vec3d One = new(1, 1, 1);
    public static readonly Vec3d UnitX = new(1, 0, 0);
    public static readonly Vec3d UnitY = new(0, 1, 0);
    public static readonly Vec3d UnitZ = new(0, 0, 1);

    public double this[int i] => i switch { 0 => X, 1 => Y, 2 => Z, _ => throw new IndexOutOfRangeException() };
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public double LengthSquared => X * X + Y * Y + Z * Z;
    public Vec3d Normalized() { var l = Length; return l > MathX.Eps ? new Vec3d(X / l, Y / l, Z / l) : Zero; }
    public bool IsZero(double tol = MathX.Eps) => LengthSquared <= tol * tol;
    public Vec2d XY => new(X, Y);
    public double MaxComponent => Math.Max(X, Math.Max(Y, Z));
    public double MinComponent => Math.Min(X, Math.Min(Y, Z));
    /// <summary>
    /// Index (0 = X, 1 = Y, 2 = Z) of the component with the largest magnitude. Dropping this axis gives the
    /// 2D projection that distorts a plane with this normal least.
    /// </summary>
    public int MaxAxis => Math.Abs(X) >= Math.Abs(Y) ? (Math.Abs(X) >= Math.Abs(Z) ? 0 : 2) : (Math.Abs(Y) >= Math.Abs(Z) ? 1 : 2);

    public static Vec3d operator +(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3d operator -(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3d operator -(Vec3d a) => new(-a.X, -a.Y, -a.Z);
    public static Vec3d operator *(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vec3d operator *(double s, Vec3d a) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vec3d operator /(Vec3d a, double s) => new(a.X / s, a.Y / s, a.Z / s);
    /// <summary>Component-wise product.</summary>
    public static Vec3d Mul(Vec3d a, Vec3d b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z);
    public static Vec3d Min(Vec3d a, Vec3d b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    public static Vec3d Max(Vec3d a, Vec3d b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
    public static Vec3d Abs(Vec3d a) => new(Math.Abs(a.X), Math.Abs(a.Y), Math.Abs(a.Z));

    public static double Dot(Vec3d a, Vec3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vec3d Cross(Vec3d a, Vec3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static double Distance(Vec3d a, Vec3d b) => (a - b).Length;
    public static double DistanceSquared(Vec3d a, Vec3d b) => (a - b).LengthSquared;
    public static Vec3d Lerp(Vec3d a, Vec3d b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
    // atan2(|a×b|, a·b) stays accurate for nearly parallel vectors, where acos of the normalised dot product
    // loses most of its digits; it also needs no normalisation.
    /// <summary>Unsigned angle between two vectors in radians.</summary>
    public static double Angle(Vec3d a, Vec3d b) => Math.Atan2(Cross(a, b).Length, Dot(a, b));

    /// <summary>Returns some unit vector perpendicular to this one.</summary>
    public Vec3d AnyPerpendicular()
    {
        // Cross with the world axis this vector is least aligned with, so the cross product is never near zero.
        var a = Abs(this);
        var other = a.X <= a.Y && a.X <= a.Z ? UnitX : (a.Y <= a.Z ? UnitY : UnitZ);
        return Cross(this, other).Normalized();
    }

    /// <summary>Rotates <paramref name="v"/> about unit <paramref name="axis"/> by <paramref name="angle"/> (Rodrigues).</summary>
    public static Vec3d RotateAround(Vec3d v, Vec3d axis, double angle)
    {
        var c = Math.Cos(angle); var s = Math.Sin(angle);
        // v·cosθ turns the part perpendicular to the axis, (axis×v)·sinθ adds the quarter-turn component, and the last
        // term restores the part along the axis, which a rotation leaves unchanged. Positive angle = right-hand rule.
        return v * c + Cross(axis, v) * s + axis * (Dot(axis, v) * (1 - c));
    }

    public bool Equals(Vec3d o) => X == o.X && Y == o.Y && Z == o.Z;
    public override bool Equals(object? obj) => obj is Vec3d v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    public static bool operator ==(Vec3d a, Vec3d b) => a.Equals(b);
    public static bool operator !=(Vec3d a, Vec3d b) => !a.Equals(b);
    public bool ApproxEquals(Vec3d o, double tol = MathX.LinearTol) => Math.Abs(X - o.X) <= tol && Math.Abs(Y - o.Y) <= tol && Math.Abs(Z - o.Z) <= tol;
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"({X:G6}, {Y:G6}, {Z:G6})");
}

/// <summary>
/// Homogeneous 4D vector: W = 1 for a point, W = 0 for a direction. After a projection matrix, W carries the depth
/// factor that <see cref="PerspectiveDivide"/> removes.
/// </summary>
public readonly struct Vec4d : IEquatable<Vec4d>
{
    public readonly double X, Y, Z, W;
    public Vec4d(double x, double y, double z, double w) { X = x; Y = y; Z = z; W = w; }
    public Vec4d(Vec3d v, double w) { X = v.X; Y = v.Y; Z = v.Z; W = w; }
    public Vec3d Xyz => new(X, Y, Z);
    /// <summary>Divides by W to get back an ordinary 3D point; returns XYZ unchanged when W is near zero.</summary>
    public Vec3d PerspectiveDivide() => Math.Abs(W) > MathX.Eps ? new Vec3d(X / W, Y / W, Z / W) : new Vec3d(X, Y, Z);
    public bool Equals(Vec4d o) => X == o.X && Y == o.Y && Z == o.Z && W == o.W;
    public override bool Equals(object? obj) => obj is Vec4d v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z, W);
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"({X:G6}, {Y:G6}, {Z:G6}, {W:G6})");
}

// float keeps about 7 significant digits, so a coordinate of 1000 mm resolves to about 0.0001 mm; fine for display,
// which is why modelling stays in Vec3d and only converts at upload time.
/// <summary>Single-precision vector for GPU upload.</summary>
public struct Vec3f
{
    public float X, Y, Z;
    public Vec3f(float x, float y, float z) { X = x; Y = y; Z = z; }
    public static implicit operator Vec3f(Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);
}
