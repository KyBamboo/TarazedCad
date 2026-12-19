using TarazedCad.Mathematics;

namespace TarazedCad.Drafting;

/// <summary>Projection convention of a drawing: where projected views are placed relative to their parent.</summary>
public enum ProjectionAngle
{
    /// <summary>ASME (US): a view is placed on the side it is seen from (right view to the right of the front view).</summary>
    Third,
    /// <summary>ISO (Europe): a view is placed opposite the side it is seen from.</summary>
    First,
}

/// <summary>
/// Orientation of an orthographic drawing view: unit screen-right, screen-up and toward-the-viewer directions in world
/// space (right-handed: <c>Right = Up × Toward</c>). A world point projects to <c>(p·Right, p·Up)</c> in the view plane
/// (model millimetres) with depth <c>p·Toward</c> (larger = nearer the viewer).
/// </summary>
public readonly record struct ViewFrame(Vec3d Right, Vec3d Up, Vec3d Toward)
{
    public Vec2d Project(Vec3d p) => new(Vec3d.Dot(p, Right), Vec3d.Dot(p, Up));
    public double Depth(Vec3d p) => Vec3d.Dot(p, Toward);
    /// <summary>
    /// Inverse of <see cref="Project"/>: the world point at view-plane position q and the given depth.
    /// </summary>
    public Vec3d Unproject(Vec2d q, double depth = 0) => Right * q.X + Up * q.Y + Toward * depth;
    /// <summary>A world direction expressed in view-plane coordinates (its depth component dropped).</summary>
    public Vec2d ProjectVector(Vec3d v) => new(Vec3d.Dot(v, Right), Vec3d.Dot(v, Up));

    /// <summary>Frame looking along <c>-toward</c> with the screen up as close to <paramref name="upHint"/> as possible.</summary>
    public static ViewFrame FromToward(Vec3d toward, Vec3d upHint)
    {
        var z = toward.Normalized();
        if (z.IsZero()) z = Vec3d.UnitZ;
        var up = upHint - z * Vec3d.Dot(upHint, z);
        if (up.LengthSquared < 1e-12)
        {
            // Looking straight along the hint: use +Y (or +X) as the up direction, like the ViewCube.
            var alt = Math.Abs(z.Y) < 0.9 ? Vec3d.UnitY * (z.Z >= 0 ? 1 : -1) : Vec3d.UnitX;
            up = alt - z * Vec3d.Dot(alt, z);
        }
        up = up.Normalized();
        // Up × Toward gives screen-right for a right-handed (right, up, toward) set.
        var right = Vec3d.Cross(up, z).Normalized();
        return new ViewFrame(right, up, z);
    }

    /// <summary>
    /// Standard orientations (Z up, front seen from −Y): front, back, top, bottom, left, right, iso (front-right-top),
    /// iso-left (front-left-top), iso-back (back-right-top), iso-bottom (front-right-bottom); or "x,y,z" toward the viewer.
    /// </summary>
    public static ViewFrame? Standard(string name)
    {
        switch (name.Trim().ToLowerInvariant())
        {
            case "front": return new ViewFrame(Vec3d.UnitX, Vec3d.UnitZ, -Vec3d.UnitY);
            case "back": return new ViewFrame(-Vec3d.UnitX, Vec3d.UnitZ, Vec3d.UnitY);
            case "right": return new ViewFrame(Vec3d.UnitY, Vec3d.UnitZ, Vec3d.UnitX);
            case "left": return new ViewFrame(-Vec3d.UnitY, Vec3d.UnitZ, -Vec3d.UnitX);
            case "top": return new ViewFrame(Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ);
            case "bottom": return new ViewFrame(Vec3d.UnitX, -Vec3d.UnitY, -Vec3d.UnitZ);
            case "iso": case "isometric": case "iso-right": return FromToward(new Vec3d(1, -1, 1), Vec3d.UnitZ);
            case "iso-left": return FromToward(new Vec3d(-1, -1, 1), Vec3d.UnitZ);
            case "iso-back": return FromToward(new Vec3d(1, 1, 1), Vec3d.UnitZ);
            case "iso-bottom": return FromToward(new Vec3d(1, -1, -1), Vec3d.UnitZ);
        }
        var parts = name.Split(',');
        if (parts.Length == 3 && parts.All(p => double.TryParse(p.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)))
        {
            var v = parts.Select(p => double.Parse(p.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var t = new Vec3d(v[0], v[1], v[2]);
            if (t.LengthSquared > 1e-18) return FromToward(t, Vec3d.UnitZ);
        }
        return null;
    }

    /// <summary>
    /// The view projected from this one in the sheet direction <paramref name="placement"/> (unit, from this view toward
    /// the new one). Axis-aligned placements give orthographic projections (90° about the axis perpendicular to both views),
    /// diagonal ones an isometric-style view from that corner.
    /// </summary>
    public ViewFrame Projected(Vec2d placement, ProjectionAngle angle)
    {
        var d = placement.Normalized();
        // 0.38 ≈ sin 22.5°: the sheet direction is split into eight 45° sectors, four axis-aligned and four diagonal.
        bool diagonal = Math.Abs(d.X) > 0.38 && Math.Abs(d.Y) > 0.38;
        // Third angle looks from the side the new view is placed on; first angle looks from the opposite side.
        double sign = angle == ProjectionAngle.Third ? 1 : -1;
        if (diagonal)
        {
            // Toward + right + up (with signs) is a (1, 1, 1)-type direction in this view's axes: an isometric corner.
            var dir = Right * (Math.Sign(d.X) * sign) + Up * (Math.Sign(d.Y) * sign);
            return FromToward(Toward + dir, Up);
        }
        // d3 = the world side the new view looks from. Rotating the whole frame 90° about k = Toward × d3 swings
        // Toward onto d3 and carries Right and Up along with it, which is what folding the view out on paper does.
        var ax = Math.Abs(d.X) >= Math.Abs(d.Y) ? new Vec2d(Math.Sign(d.X), 0) : new Vec2d(0, Math.Sign(d.Y));
        var d3 = (Right * ax.X + Up * ax.Y) * sign;
        var k = Vec3d.Cross(Toward, d3).Normalized();
        return new ViewFrame(Vec3d.RotateAround(Right, k, MathX.HalfPi), Vec3d.RotateAround(Up, k, MathX.HalfPi), Vec3d.RotateAround(Toward, k, MathX.HalfPi)).Orthonormalized();
    }

    /// <summary>Removes rounding drift and snaps components within 1e-12 of 0/±1.</summary>
    public ViewFrame Orthonormalized()
    {
        static Vec3d Snap(Vec3d v)
        {
            static double S(double x) => Math.Abs(x) < 1e-12 ? 0 : Math.Abs(x - 1) < 1e-12 ? 1 : Math.Abs(x + 1) < 1e-12 ? -1 : x;
            return new Vec3d(S(v.X), S(v.Y), S(v.Z));
        }
        var z = Snap(Toward).Normalized();
        var up = Snap(Up - z * Vec3d.Dot(Up, z)).Normalized();
        var right = Vec3d.Cross(up, z).Normalized();
        return new ViewFrame(Snap(right), up, z);
    }

    /// <summary>True when the frames look the same way with the same up (within 1e-9).</summary>
    public bool ApproxEquals(ViewFrame o, double tol = 1e-9) => Right.ApproxEquals(o.Right, tol) && Up.ApproxEquals(o.Up, tol) && Toward.ApproxEquals(o.Toward, tol);
}
