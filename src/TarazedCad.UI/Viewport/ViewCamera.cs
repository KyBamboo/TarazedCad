using TarazedCad.Mathematics;
using TarazedCad.Rendering;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>
/// Orbit camera for the 3D viewport (Z up). Supports perspective and orthographic projection, orbit about a
/// pivot, pan, zoom toward the cursor, animated transitions (ViewCube clicks) and screen↔world mapping.
/// </summary>
public sealed class ViewCamera
{
    /// <summary>World point the camera looks at and orbits about by default (model units, mm).</summary>
    public Vec3d Target { get; set; } = Vec3d.Zero;
    /// <summary>Distance from target to eye.</summary>
    public double Distance { get; set; } = 250;
    /// <summary>Orientation: rotation taking camera space (x right, y up, -z forward) to world.</summary>
    public Quatd Rotation { get; set; } = IsoRotation();
    /// <summary>
    /// Parallel projection. The visible height stays <see cref="ViewHeight"/> (derived from the distance and the field
    /// of view), so switching between perspective and orthographic keeps the framing.
    /// </summary>
    public bool Orthographic { get; set; }
    /// <summary>Vertical field of view in radians (40°).</summary>
    public double FovY { get; set; } = MathX.Rad(40);
    /// <summary>
    /// The viewport rectangle in toolkit logical pixels (top-left origin, y down). <see cref="Project"/> returns and
    /// <see cref="RayAt"/> takes positions in this space.
    /// </summary>
    public Rect Viewport { get; set; } = new(0, 0, 800, 600);

    // Animation.
    // _animStart is -1 when idle, NaN when queued (it takes the time of the next Update), else the start time in
    // seconds; _animLen is the transition length in seconds.
    private Quatd _fromRot, _toRot; private Vec3d _fromTarget, _toTarget; private double _fromDist, _toDist;
    private double _animStart = -1, _animLen = 0.35;
    public bool IsAnimating => _animStart >= 0;

    /// <summary>Fusion's home view: looking from the front-right-top corner (eye along +X, −Y, +Z), Z up.</summary>
    public static Quatd IsoRotation()
    {
        // Looking from (+X? no) Fusion's home view: from front-right-top.
        var eyeDir = new Vec3d(1, -1, 0.8).Normalized();
        return LookRotation(eyeDir, Vec3d.UnitZ);
    }

    /// <summary>Rotation for a camera whose eye sits along <paramref name="eyeDirection"/> from the target.</summary>
    public static Quatd LookRotation(Vec3d eyeDirection, Vec3d upHint)
    {
        var z = eyeDirection.Normalized(); // camera +Z points from target to eye
        // Right = up × back. When the up hint is parallel to the view direction there is no right vector, so world Y
        // serves as the up hint instead.
        var x = Vec3d.Cross(upHint, z);
        if (x.LengthSquared < 1e-10) x = Vec3d.Cross(Vec3d.UnitY, z);
        x = x.Normalized();
        // Up is re-derived from back and right so the three axes are exactly orthonormal.
        var y = Vec3d.Cross(z, x);
        return FromBasis(x, y, z);
    }

    /// <summary>
    /// Quaternion (x, y, z, w) of the rotation matrix whose columns are <paramref name="x"/>, <paramref name="y"/> and
    /// <paramref name="z"/>. Shepperd's method: it branches on the largest of the trace and the diagonal terms, so the
    /// square root and the division are never taken of a value near zero.
    /// </summary>
    private static Quatd FromBasis(Vec3d x, Vec3d y, Vec3d z)
    {
        double m00 = x.X, m01 = y.X, m02 = z.X, m10 = x.Y, m11 = y.Y, m12 = z.Y, m20 = x.Z, m21 = y.Z, m22 = z.Z;
        double tr = m00 + m11 + m22;
        if (tr > 0) { var s = Math.Sqrt(tr + 1) * 2; return new Quatd((m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, 0.25 * s).Normalized(); }
        if (m00 > m11 && m00 > m22) { var s = Math.Sqrt(1 + m00 - m11 - m22) * 2; return new Quatd(0.25 * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s).Normalized(); }
        if (m11 > m22) { var s = Math.Sqrt(1 + m11 - m00 - m22) * 2; return new Quatd((m01 + m10) / s, 0.25 * s, (m12 + m21) / s, (m02 - m20) / s).Normalized(); }
        { var s = Math.Sqrt(1 + m22 - m00 - m11) * 2; return new Quatd((m02 + m20) / s, (m12 + m21) / s, 0.25 * s, (m10 - m01) / s).Normalized(); }
    }

    // Camera axes in world space: Right (screen x), Up (screen up), Back (toward the eye); Forward is the view
    // direction.
    public Vec3d Right => Rotation.Rotate(Vec3d.UnitX);
    public Vec3d Up => Rotation.Rotate(Vec3d.UnitY);
    /// <summary>Unit vector from target toward the eye.</summary>
    public Vec3d Back => Rotation.Rotate(Vec3d.UnitZ);
    public Vec3d Forward => -Back;
    public Vec3d Eye => Target + Back * Distance;

    public double Aspect => Viewport.H > 0 ? Viewport.W / (double)Viewport.H : 1;
    // Clip planes in world units. Orthographic uses a negative near plane so geometry behind the nominal eye position
    // is still drawn (in parallel projection the eye only sets the view direction). Perspective scales the near plane
    // with the distance (0.2%) to keep depth-buffer precision for small parts and large assemblies alike.
    public double NearPlane => Orthographic ? -Distance * 50 : Math.Max(0.01, Distance * 0.002);
    public double FarPlane => Distance * 60 + 5000;
    /// <summary>World height visible at the target distance.</summary>
    public double ViewHeight => 2 * Distance * Math.Tan(FovY / 2);

    public Mat4d View => Mat4d.LookAt(Eye, Target, Up);
    public Mat4d Projection
    {
        get
        {
            if (Orthographic)
            {
                var h = ViewHeight / 2; var w = h * Aspect;
                return Mat4d.Orthographic(-w, w, -h, h, NearPlane, FarPlane);
            }
            return Mat4d.Perspective(FovY, Aspect, NearPlane, FarPlane);
        }
    }
    // Column vectors: ViewProjection * p applies the view (world → camera) first, then the projection (camera → clip).
    public Mat4d ViewProjection => Projection * View;

    /// <summary>Projects a world point to viewport pixel coordinates (z = NDC depth, w&lt;0 means behind).</summary>
    public (Vec2f Screen, double Depth, bool Visible) Project(Vec3d p)
    {
        // World → clip space → normalised device coordinates (NDC, −1..1 with y up) → viewport pixels (y down, so
        // flipped).
        var c = ViewProjection * new Vec4d(p, 1);
        // In perspective a point at or behind the eye plane (w ≤ 0) has no screen position.
        if (c.W <= 1e-9 && !Orthographic) return (new Vec2f(-1e6f, -1e6f), 1, false);
        var w = Orthographic ? 1 : c.W;
        var ndc = new Vec3d(c.X / w, c.Y / w, c.Z / w);
        var sx = Viewport.X + (float)((ndc.X * 0.5 + 0.5) * Viewport.W);
        var sy = Viewport.Y + (float)((1 - (ndc.Y * 0.5 + 0.5)) * Viewport.H);
        return (new Vec2f(sx, sy), ndc.Z, true);
    }

    /// <summary>World-space ray through a viewport pixel.</summary>
    public Ray3d RayAt(Vec2f screen)
    {
        // Pixel → NDC (−1..1, y up): the inverse of the mapping in Project.
        var nx = (screen.X - Viewport.X) / Viewport.W * 2 - 1;
        var ny = 1 - (screen.Y - Viewport.Y) / Viewport.H * 2;
        if (Orthographic)
        {
            var h = ViewHeight / 2; var w = h * Aspect;
            // Orthographic: all rays run along the view direction. The origin is the pixel's point on the plane
            // through the target, pulled back 30 distances so geometry in front of the target is still hit.
            var origin = Target + Right * (nx * w) + Up * (ny * h) + Back * (Distance * 30);
            return new Ray3d(origin, Forward);
        }
        // Perspective: from the eye through the pixel's point on an image plane one unit in front of the eye, whose
        // half-height is tan(FovY / 2). Ray3d normalises the direction, so ray parameters are world distances.
        var th = Math.Tan(FovY / 2);
        var dir = Forward + Right * (nx * th * Aspect) + Up * (ny * th);
        return new Ray3d(Eye, dir);
    }

    /// <summary>World size of one pixel at a given point (for constant-screen-size glyphs and pick tolerances).</summary>
    public double PixelSize(Vec3d at)
    {
        // Depth of the point along the view direction; orthographic uses the target distance (the scale is the same
        // everywhere).
        var d = Orthographic ? Distance : Math.Max(1e-6, Vec3d.Dot(at - Eye, Forward));
        return 2 * d * Math.Tan(FovY / 2) / Math.Max(1, Viewport.H);
    }

    // ---------------- navigation ----------------

    /// <summary>
    /// Turntable orbit from a mouse drag (pixels): horizontal motion yaws about world Z, vertical motion pitches about
    /// the camera's right axis, 0.008 rad per pixel. With a <paramref name="pivot"/> the eye and target swing about
    /// that point, so it stays put on screen; without one the camera turns about its target.
    /// </summary>
    public void Orbit(double dxPixels, double dyPixels, Vec3d? pivot = null)
    {
        StopAnimation();
        var yaw = -dxPixels * 0.008; var pitch = -dyPixels * 0.008;
        var qYaw = Quatd.FromAxisAngle(Vec3d.UnitZ, yaw);
        var qPitch = Quatd.FromAxisAngle(Right, pitch);
        var q = (qYaw * qPitch).Normalized();
        var newRot = (q * Rotation).Normalized();
        // Prevent flipping over the pole.
        var newUp = newRot.Rotate(Vec3d.UnitY);
        // Looking almost straight up or down with the up vector about to tip below the horizon: drop the pitch, keep
        // the yaw.
        if (newUp.Z < 0.02 && Math.Abs(newRot.Rotate(Vec3d.UnitZ).Z) > 0.98) { q = qYaw; newRot = (qYaw * Rotation).Normalized(); }
        if (pivot is { } pv)
        {
            var eye = Eye;
            var newEye = pv + q.Rotate(eye - pv);
            Target = pv + q.Rotate(Target - pv);
            Rotation = newRot;
            // Keep distance consistent with the moved target.
            Distance = Vec3d.Distance(newEye, Target);
        }
        else Rotation = newRot;
    }

    /// <summary>
    /// Moves the target in the view plane so the model follows the cursor (pixel deltas, screen y down).
    /// </summary>
    public void Pan(double dxPixels, double dyPixels)
    {
        StopAnimation();
        // World size of one pixel at the target distance.
        var px = ViewHeight / Math.Max(1, Viewport.H);
        Target += Right * (-dxPixels * px) + Up * (dyPixels * px);
    }

    /// <summary>Zooms by a factor toward a screen point (wheel zoom keeps the point under the cursor fixed).</summary>
    public void ZoomAt(double factor, Vec2f screen)
    {
        StopAnimation();
        // factor scales the distance (below 1 zooms in); clamped so one burst of wheel events cannot jump too far.
        factor = Math.Clamp(factor, 0.2, 5);
        // The model point under the cursor on the plane through the target facing the camera, before and after the
        // change.
        var before = RayAt(screen);
        var planePoint = Target;
        var plane = new Plane3d(planePoint, Forward);
        Vec3d hit = plane.Intersect(before, out var t) && t > 0 ? before.At(t) : Target;
        Distance = Math.Clamp(Distance * factor, 0.01, 1e7);
        // Shift the target so the hit point stays under the cursor.
        var after = RayAt(screen);
        Vec3d hit2 = new Plane3d(Target, Forward).Intersect(after, out var t2) && t2 > 0 ? after.At(t2) : Target;
        Target += hit - hit2;
    }

    /// <summary>
    /// Frames a world box: moves the target to its centre and sets the distance at which its bounding sphere fills the
    /// narrower field of view, with a 5% margin. An empty box frames a 100 mm cube about the origin.
    /// </summary>
    public void Fit(Box3d box, bool animate = true)
    {
        if (box.IsEmpty) box = new Box3d(new Vec3d(-50, -50, -50), new Vec3d(50, 50, 50));
        var radius = Math.Max(1, box.Diagonal * 0.5);
        // A sphere of radius r just fits a cone of half-angle a at distance r / sin(a). FovY × Aspect stands in for
        // the horizontal field of view; the smaller of the two decides.
        var dist = radius / Math.Sin(Math.Min(FovY, FovY * Aspect) / 2) * 1.05;
        // Keep the orientation an animation already heads for (Home = iso rotation + fit in one transition).
        bool pending = double.IsNaN(_animStart) || _animStart >= 0;
        AnimateTo(pending ? _toRot : Rotation, box.Center, dist, animate);
    }

    /// <summary>Moves the camera to an orientation, target and distance, at once or as a 0.35 s transition.</summary>
    public void AnimateTo(Quatd rotation, Vec3d target, double distance, bool animate = true)
    {
        if (!animate) { Rotation = rotation; Target = target; Distance = distance; StopAnimation(); return; }
        _fromRot = Rotation; _toRot = rotation; _fromTarget = Target; _toTarget = target; _fromDist = Distance; _toDist = distance;
        _animStart = double.NaN; // starts on next Update
    }

    public void StopAnimation() => _animStart = -1;

    /// <summary>Ends a transition at once, at the view it was going to.</summary>
    public void Finish()
    {
        if (_animStart < 0) return;
        Rotation = _toRot; Target = _toTarget; Distance = _toDist;
        _animStart = -1;
    }

    /// <summary>Advances the transition animation; returns true while animating.</summary>
    public bool Update(double time)
    {
        if (_animStart < 0) return false;
        if (double.IsNaN(_animStart)) _animStart = time;
        var t = Math.Clamp((time - _animStart) / _animLen, 0, 1);
        // Smoothstep easing (3t² − 2t³): the transition starts and ends at rest. The orientation is interpolated by
        // quaternion slerp (constant angular speed along the shortest arc).
        var e = t * t * (3 - 2 * t);
        Rotation = Quatd.Slerp(_fromRot, _toRot, e);
        Target = Vec3d.Lerp(_fromTarget, _toTarget, e);
        Distance = _fromDist + (_toDist - _fromDist) * e;
        if (t >= 1) { _animStart = -1; return false; }
        return true;
    }

    /// <summary>Camera for the path tracer matching this view.</summary>
    public RenderCamera ToRenderCamera(double aspect) => new()
    {
        Position = Eye, Target = Target, Up = Up, FovY = FovY, Orthographic = Orthographic, OrthoHeight = ViewHeight,
    };
}
