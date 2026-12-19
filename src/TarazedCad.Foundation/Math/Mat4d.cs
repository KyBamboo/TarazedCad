using System.Globalization;

namespace TarazedCad.Mathematics;

/// <summary>
/// 4x4 double matrix, column-vector convention: p' = M * p. Element (r, c) is row r, column c.
/// Translation lives in column 3 (M03, M13, M23).
/// </summary>
public readonly struct Mat4d : IEquatable<Mat4d>
{
    public readonly double M00, M01, M02, M03;
    public readonly double M10, M11, M12, M13;
    public readonly double M20, M21, M22, M23;
    public readonly double M30, M31, M32, M33;

    public Mat4d(double m00, double m01, double m02, double m03,
                 double m10, double m11, double m12, double m13,
                 double m20, double m21, double m22, double m23,
                 double m30, double m31, double m32, double m33)
    {
        M00 = m00; M01 = m01; M02 = m02; M03 = m03;
        M10 = m10; M11 = m11; M12 = m12; M13 = m13;
        M20 = m20; M21 = m21; M22 = m22; M23 = m23;
        M30 = m30; M31 = m31; M32 = m32; M33 = m33;
    }

    public static readonly Mat4d Identity = new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);

    public double this[int r, int c] => (r * 4 + c) switch
    {
        0 => M00, 1 => M01, 2 => M02, 3 => M03,
        4 => M10, 5 => M11, 6 => M12, 7 => M13,
        8 => M20, 9 => M21, 10 => M22, 11 => M23,
        12 => M30, 13 => M31, 14 => M32, 15 => M33,
        _ => throw new IndexOutOfRangeException()
    };

    public static Mat4d FromRowMajor(ReadOnlySpan<double> m) => new(
        m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);

    /// <summary>Row-major order (M00, M01, M02, M03, M10, ...), the same order the constructor takes.</summary>
    public double[] ToRowMajor() => new[] { M00, M01, M02, M03, M10, M11, M12, M13, M20, M21, M22, M23, M30, M31, M32, M33 };

    /// <summary>Column-major float array for OpenGL uniform upload.</summary>
    public float[] ToColumnMajorFloat() => new[]
    {
        (float)M00, (float)M10, (float)M20, (float)M30,
        (float)M01, (float)M11, (float)M21, (float)M31,
        (float)M02, (float)M12, (float)M22, (float)M32,
        (float)M03, (float)M13, (float)M23, (float)M33,
    };

    public Vec3d Translation => new(M03, M13, M23);
    // Columns 0-2 are where the local X, Y and Z unit vectors end up (scaled, if the matrix scales).
    public Vec3d AxisX => new(M00, M10, M20);
    public Vec3d AxisY => new(M01, M11, M21);
    public Vec3d AxisZ => new(M02, M12, M22);
    public bool IsIdentity => Equals(Identity);

    public static Mat4d Translate(Vec3d t) => new(1, 0, 0, t.X, 0, 1, 0, t.Y, 0, 0, 1, t.Z, 0, 0, 0, 1);
    public static Mat4d Translate(double x, double y, double z) => Translate(new Vec3d(x, y, z));
    public static Mat4d Scale(double s) => new(s, 0, 0, 0, 0, s, 0, 0, 0, 0, s, 0, 0, 0, 0, 1);
    public static Mat4d Scale(Vec3d s) => new(s.X, 0, 0, 0, 0, s.Y, 0, 0, 0, 0, s.Z, 0, 0, 0, 0, 1);

    /// <summary>Rotation by <paramref name="angle"/> radians about unit <paramref name="axis"/> through the origin.</summary>
    public static Mat4d Rotate(Vec3d axis, double angle)
    {
        axis = axis.Normalized();
        double c = Math.Cos(angle), s = Math.Sin(angle), t = 1 - c;
        double x = axis.X, y = axis.Y, z = axis.Z;
        // Rodrigues' rotation formula in matrix form: R = cos·I + sin·[axis]× + (1 − cos)·axis·axisᵀ.
        // Positive angle turns counter-clockwise when looking back down the axis (right-hand rule).
        return new Mat4d(
            t * x * x + c, t * x * y - s * z, t * x * z + s * y, 0,
            t * x * y + s * z, t * y * y + c, t * y * z - s * x, 0,
            t * x * z - s * y, t * y * z + s * x, t * z * z + c, 0,
            0, 0, 0, 1);
    }

    // Read right to left: move the pivot to the origin, rotate, move it back.
    /// <summary>Rotation about an axis passing through <paramref name="origin"/>.</summary>
    public static Mat4d RotateAbout(Vec3d origin, Vec3d axis, double angle) => Translate(origin) * Rotate(axis, angle) * Translate(-origin);

    /// <summary>Matrix whose columns are the frame axes and whose translation is the origin (local→world).</summary>
    public static Mat4d FromBasis(Vec3d origin, Vec3d x, Vec3d y, Vec3d z) => new(
        x.X, y.X, z.X, origin.X,
        x.Y, y.Y, z.Y, origin.Y,
        x.Z, y.Z, z.Z, origin.Z,
        0, 0, 0, 1);

    /// <summary>Reflection across the plane through <paramref name="point"/> with unit normal <paramref name="n"/>.</summary>
    public static Mat4d Mirror(Vec3d point, Vec3d n)
    {
        n = n.Normalized();
        // Householder reflection I − 2·n·nᵀ, plus a translation of −2·d·n so the plane need not pass through the
        // origin (plane equation n·p + d = 0). The determinant is −1, so it flips handedness (see IsMirroring).
        var d = -Vec3d.Dot(n, point);
        return new Mat4d(
            1 - 2 * n.X * n.X, -2 * n.X * n.Y, -2 * n.X * n.Z, -2 * n.X * d,
            -2 * n.Y * n.X, 1 - 2 * n.Y * n.Y, -2 * n.Y * n.Z, -2 * n.Y * d,
            -2 * n.Z * n.X, -2 * n.Z * n.Y, 1 - 2 * n.Z * n.Z, -2 * n.Z * d,
            0, 0, 0, 1);
    }

    /// <summary>Right-handed view matrix (camera looks down -Z in view space).</summary>
    public static Mat4d LookAt(Vec3d eye, Vec3d target, Vec3d up)
    {
        // f = forward, s = side (camera right), u = true up re-derived so the three are orthonormal even when the
        // given up is not perpendicular to the view direction. Falls back to any side vector when up ∥ forward.
        var f = (target - eye).Normalized();
        var s = Vec3d.Cross(f, up).Normalized();
        if (s.IsZero()) s = f.AnyPerpendicular();
        var u = Vec3d.Cross(s, f);
        // Rows are the camera axes (the transpose of the camera's rotation, i.e. its inverse); the last column
        // moves the eye to the origin. Maps world coordinates to view coordinates.
        return new Mat4d(
            s.X, s.Y, s.Z, -Vec3d.Dot(s, eye),
            u.X, u.Y, u.Z, -Vec3d.Dot(u, eye),
            -f.X, -f.Y, -f.Z, Vec3d.Dot(f, eye),
            0, 0, 0, 1);
    }

    /// <summary>OpenGL-style perspective projection (clip z in [-1, 1]).</summary>
    public static Mat4d Perspective(double fovY, double aspect, double near, double far)
    {
        // fovY is the full vertical field of view in radians; aspect = width / height. f scales so the edge of the
        // view maps to ±1. The −1 in row 3 puts −z_view into w, which the GPU's divide by w turns into foreshortening.
        var f = 1.0 / Math.Tan(fovY * 0.5);
        return new Mat4d(
            f / aspect, 0, 0, 0,
            0, f, 0, 0,
            0, 0, (far + near) / (near - far), 2 * far * near / (near - far),
            0, 0, -1, 0);
    }

    // Maps the box [left, right] × [bottom, top] × [−near, −far] in view space linearly onto the [−1, 1] cube.
    /// <summary>OpenGL-style orthographic projection.</summary>
    public static Mat4d Orthographic(double left, double right, double bottom, double top, double near, double far) => new(
        2 / (right - left), 0, 0, -(right + left) / (right - left),
        0, 2 / (top - bottom), 0, -(top + bottom) / (top - bottom),
        0, 0, -2 / (far - near), -(far + near) / (far - near),
        0, 0, 0, 1);

    // With column vectors, (a * b) * p applies b first, then a.
    public static Mat4d operator *(Mat4d a, Mat4d b) => new(
        a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20 + a.M03 * b.M30,
        a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21 + a.M03 * b.M31,
        a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22 + a.M03 * b.M32,
        a.M00 * b.M03 + a.M01 * b.M13 + a.M02 * b.M23 + a.M03 * b.M33,
        a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20 + a.M13 * b.M30,
        a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31,
        a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32,
        a.M10 * b.M03 + a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33,
        a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20 + a.M23 * b.M30,
        a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31,
        a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32,
        a.M20 * b.M03 + a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33,
        a.M30 * b.M00 + a.M31 * b.M10 + a.M32 * b.M20 + a.M33 * b.M30,
        a.M30 * b.M01 + a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31,
        a.M30 * b.M02 + a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32,
        a.M30 * b.M03 + a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33);

    public static Vec4d operator *(Mat4d m, Vec4d v) => new(
        m.M00 * v.X + m.M01 * v.Y + m.M02 * v.Z + m.M03 * v.W,
        m.M10 * v.X + m.M11 * v.Y + m.M12 * v.Z + m.M13 * v.W,
        m.M20 * v.X + m.M21 * v.Y + m.M22 * v.Z + m.M23 * v.W,
        m.M30 * v.X + m.M31 * v.Y + m.M32 * v.Z + m.M33 * v.W);

    /// <summary>Transforms a point (w = 1), applying the perspective divide if the matrix is projective.</summary>
    public Vec3d TransformPoint(Vec3d p)
    {
        var x = M00 * p.X + M01 * p.Y + M02 * p.Z + M03;
        var y = M10 * p.X + M11 * p.Y + M12 * p.Z + M13;
        var z = M20 * p.X + M21 * p.Y + M22 * p.Z + M23;
        var w = M30 * p.X + M31 * p.Y + M32 * p.Z + M33;
        // Affine matrices give w exactly 1, so the divide is skipped; a w of ~0 (point at infinity) is left undivided.
        return w == 1.0 || Math.Abs(w) < MathX.Eps ? new Vec3d(x, y, z) : new Vec3d(x / w, y / w, z / w);
    }

    /// <summary>Transforms a direction (w = 0).</summary>
    public Vec3d TransformVector(Vec3d v) => new(
        M00 * v.X + M01 * v.Y + M02 * v.Z,
        M10 * v.X + M11 * v.Y + M12 * v.Z,
        M20 * v.X + M21 * v.Y + M22 * v.Z);

    /// <summary>Transforms a surface normal (inverse-transpose of the linear part), normalised.</summary>
    public Vec3d TransformNormal(Vec3d n)
    {
        // Normals must stay perpendicular to the transformed surface; under non-uniform scale, transforming them like
        // directions would tilt them. The inverse-transpose undoes that. Inverts the full matrix on every call.
        var inv = Inverse();
        return new Vec3d(
            inv.M00 * n.X + inv.M10 * n.Y + inv.M20 * n.Z,
            inv.M01 * n.X + inv.M11 * n.Y + inv.M21 * n.Z,
            inv.M02 * n.X + inv.M12 * n.Y + inv.M22 * n.Z).Normalized();
    }

    public Mat4d Transposed() => new(M00, M10, M20, M30, M01, M11, M21, M31, M02, M12, M22, M32, M03, M13, M23, M33);

    /// <summary>
    /// Determinant of the rotation/scale part: the volume scale factor, negative when the matrix mirrors.
    /// </summary>
    public double Determinant3x3 => M00 * (M11 * M22 - M12 * M21) - M01 * (M10 * M22 - M12 * M20) + M02 * (M10 * M21 - M11 * M20);

    /// <summary>True if the linear part flips handedness (mirror).</summary>
    public bool IsMirroring => Determinant3x3 < 0;

    /// <summary>
    /// Rotation plus translation only: orthonormal axes within 1e-9, no mirror, and a bottom row of 0 0 0 1 within 1e-12
    /// (no projective part or homogeneous scale; tighter, because w divides every coordinate). What an axis placement can
    /// express (STEP placements, export tree nodes).
    /// </summary>
    public bool IsRigid
    {
        get
        {
            var x = AxisX; var y = AxisY; var z = AxisZ;
            const double t = 1e-9, w = 1e-12;
            return Math.Abs(x.Length - 1) < t && Math.Abs(y.Length - 1) < t && Math.Abs(z.Length - 1) < t
                && Math.Abs(Vec3d.Dot(x, y)) < t && Math.Abs(Vec3d.Dot(x, z)) < t && Math.Abs(Vec3d.Dot(y, z)) < t
                && Determinant3x3 > 0 && Math.Abs(M30) < w && Math.Abs(M31) < w && Math.Abs(M32) < w && Math.Abs(M33 - 1) < w;
        }
    }

    /// <summary>General 4x4 inverse; throws <see cref="InvalidOperationException"/> for a singular matrix.</summary>
    public Mat4d Inverse()
    {
        // Cofactor (adjugate) method, unrolled as in the well-known MESA gluInvertMatrix: each inv[i] is a signed 3x3
        // minor, the determinant is expanded along the first row, and adjugate / determinant is the inverse.
        Span<double> m = stackalloc double[16];
        m[0] = M00; m[1] = M01; m[2] = M02; m[3] = M03; m[4] = M10; m[5] = M11; m[6] = M12; m[7] = M13;
        m[8] = M20; m[9] = M21; m[10] = M22; m[11] = M23; m[12] = M30; m[13] = M31; m[14] = M32; m[15] = M33;
        Span<double> inv = stackalloc double[16];
        inv[0] = m[5] * m[10] * m[15] - m[5] * m[11] * m[14] - m[9] * m[6] * m[15] + m[9] * m[7] * m[14] + m[13] * m[6] * m[11] - m[13] * m[7] * m[10];
        inv[4] = -m[4] * m[10] * m[15] + m[4] * m[11] * m[14] + m[8] * m[6] * m[15] - m[8] * m[7] * m[14] - m[12] * m[6] * m[11] + m[12] * m[7] * m[10];
        inv[8] = m[4] * m[9] * m[15] - m[4] * m[11] * m[13] - m[8] * m[5] * m[15] + m[8] * m[7] * m[13] + m[12] * m[5] * m[11] - m[12] * m[7] * m[9];
        inv[12] = -m[4] * m[9] * m[14] + m[4] * m[10] * m[13] + m[8] * m[5] * m[14] - m[8] * m[6] * m[13] - m[12] * m[5] * m[10] + m[12] * m[6] * m[9];
        inv[1] = -m[1] * m[10] * m[15] + m[1] * m[11] * m[14] + m[9] * m[2] * m[15] - m[9] * m[3] * m[14] - m[13] * m[2] * m[11] + m[13] * m[3] * m[10];
        inv[5] = m[0] * m[10] * m[15] - m[0] * m[11] * m[14] - m[8] * m[2] * m[15] + m[8] * m[3] * m[14] + m[12] * m[2] * m[11] - m[12] * m[3] * m[10];
        inv[9] = -m[0] * m[9] * m[15] + m[0] * m[11] * m[13] + m[8] * m[1] * m[15] - m[8] * m[3] * m[13] - m[12] * m[1] * m[11] + m[12] * m[3] * m[9];
        inv[13] = m[0] * m[9] * m[14] - m[0] * m[10] * m[13] - m[8] * m[1] * m[14] + m[8] * m[2] * m[13] + m[12] * m[1] * m[10] - m[12] * m[2] * m[9];
        inv[2] = m[1] * m[6] * m[15] - m[1] * m[7] * m[14] - m[5] * m[2] * m[15] + m[5] * m[3] * m[14] + m[13] * m[2] * m[7] - m[13] * m[3] * m[6];
        inv[6] = -m[0] * m[6] * m[15] + m[0] * m[7] * m[14] + m[4] * m[2] * m[15] - m[4] * m[3] * m[14] - m[12] * m[2] * m[7] + m[12] * m[3] * m[6];
        inv[10] = m[0] * m[5] * m[15] - m[0] * m[7] * m[13] - m[4] * m[1] * m[15] + m[4] * m[3] * m[13] + m[12] * m[1] * m[7] - m[12] * m[3] * m[5];
        inv[14] = -m[0] * m[5] * m[14] + m[0] * m[6] * m[13] + m[4] * m[1] * m[14] - m[4] * m[2] * m[13] - m[12] * m[1] * m[6] + m[12] * m[2] * m[5];
        inv[3] = -m[1] * m[6] * m[11] + m[1] * m[7] * m[10] + m[5] * m[2] * m[11] - m[5] * m[3] * m[10] - m[9] * m[2] * m[7] + m[9] * m[3] * m[6];
        inv[7] = m[0] * m[6] * m[11] - m[0] * m[7] * m[10] - m[4] * m[2] * m[11] + m[4] * m[3] * m[10] + m[8] * m[2] * m[7] - m[8] * m[3] * m[6];
        inv[11] = -m[0] * m[5] * m[11] + m[0] * m[7] * m[9] + m[4] * m[1] * m[11] - m[4] * m[3] * m[9] - m[8] * m[1] * m[7] + m[8] * m[3] * m[5];
        inv[15] = m[0] * m[5] * m[10] - m[0] * m[6] * m[9] - m[4] * m[1] * m[10] + m[4] * m[2] * m[9] + m[8] * m[1] * m[6] - m[8] * m[2] * m[5];
        var det = m[0] * inv[0] + m[1] * inv[4] + m[2] * inv[8] + m[3] * inv[12];
        if (Math.Abs(det) < 1e-300) throw new InvalidOperationException("Matrix is singular.");
        det = 1.0 / det;
        for (int i = 0; i < 16; i++) inv[i] *= det;
        return FromRowMajor(inv);
    }

    public bool Equals(Mat4d o) =>
        M00 == o.M00 && M01 == o.M01 && M02 == o.M02 && M03 == o.M03 &&
        M10 == o.M10 && M11 == o.M11 && M12 == o.M12 && M13 == o.M13 &&
        M20 == o.M20 && M21 == o.M21 && M22 == o.M22 && M23 == o.M23 &&
        M30 == o.M30 && M31 == o.M31 && M32 == o.M32 && M33 == o.M33;
    public override bool Equals(object? obj) => obj is Mat4d m && Equals(m);
    public override int GetHashCode() => HashCode.Combine(HashCode.Combine(M00, M01, M02, M03, M10, M11, M12, M13), HashCode.Combine(M20, M21, M22, M23, M30, M31, M32, M33));
    public bool ApproxEquals(Mat4d o, double tol = 1e-9)
    {
        var a = ToRowMajor(); var b = o.ToRowMajor();
        for (int i = 0; i < 16; i++) if (Math.Abs(a[i] - b[i]) > tol) return false;
        return true;
    }
    public override string ToString()
    {
        var self = this;
        return string.Join(" | ", Enumerable.Range(0, 4).Select(r =>
            string.Join(", ", Enumerable.Range(0, 4).Select(c => self[r, c].ToString("G5", CultureInfo.InvariantCulture)))));
    }
}

/// <summary>
/// Unit quaternion (X, Y, Z = axis·sin(θ/2), W = cos(θ/2)) representing a rotation; used where rotations are
/// interpolated, since blending quaternions avoids the gimbal problems of Euler angles.
/// </summary>
public readonly struct Quatd
{
    public readonly double X, Y, Z, W;
    public Quatd(double x, double y, double z, double w) { X = x; Y = y; Z = z; W = w; }
    public static readonly Quatd Identity = new(0, 0, 0, 1);

    public static Quatd FromAxisAngle(Vec3d axis, double angle)
    {
        axis = axis.Normalized();
        var s = Math.Sin(angle * 0.5);
        return new Quatd(axis.X * s, axis.Y * s, axis.Z * s, Math.Cos(angle * 0.5));
    }

    public Quatd Normalized()
    {
        var l = Math.Sqrt(X * X + Y * Y + Z * Z + W * W);
        return l > 0 ? new Quatd(X / l, Y / l, Z / l, W / l) : Identity;
    }

    /// <summary>For a unit quaternion this is the inverse rotation.</summary>
    public Quatd Conjugate => new(-X, -Y, -Z, W);

    // Hamilton product: rotating by a * b applies b first, then a (same order as matrices).
    public static Quatd operator *(Quatd a, Quatd b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

    public Vec3d Rotate(Vec3d v)
    {
        // Expanded form of q·v·q* that needs two cross products instead of two full quaternion products.
        var q = new Vec3d(X, Y, Z);
        var t = 2.0 * Vec3d.Cross(q, v);
        return v + W * t + Vec3d.Cross(q, t);
    }

    public Mat4d ToMatrix()
    {
        double xx = X * X, yy = Y * Y, zz = Z * Z, xy = X * Y, xz = X * Z, yz = Y * Z, wx = W * X, wy = W * Y, wz = W * Z;
        return new Mat4d(
            1 - 2 * (yy + zz), 2 * (xy - wz), 2 * (xz + wy), 0,
            2 * (xy + wz), 1 - 2 * (xx + zz), 2 * (yz - wx), 0,
            2 * (xz - wy), 2 * (yz + wx), 1 - 2 * (xx + yy), 0,
            0, 0, 0, 1);
    }

    /// <summary>Spherical linear interpolation: constant angular speed from a (t = 0) to b (t = 1).</summary>
    public static Quatd Slerp(Quatd a, Quatd b, double t)
    {
        var dot = a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
        // q and −q are the same rotation; flip b if needed so the blend takes the shorter way round.
        if (dot < 0) { b = new Quatd(-b.X, -b.Y, -b.Z, -b.W); dot = -dot; }
        // Nearly identical: sin(θ) → 0 would make the weights unstable, so fall back to normalised linear blend.
        if (dot > 0.9995)
            return new Quatd(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t, a.W + (b.W - a.W) * t).Normalized();
        var th = Math.Acos(dot); var s = Math.Sin(th);
        var wa = Math.Sin((1 - t) * th) / s; var wb = Math.Sin(t * th) / s;
        return new Quatd(a.X * wa + b.X * wb, a.Y * wa + b.Y * wb, a.Z * wa + b.Z * wb, a.W * wa + b.W * wb);
    }
}
