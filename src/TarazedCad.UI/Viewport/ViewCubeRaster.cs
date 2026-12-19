using TarazedCad.Mathematics;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>
/// Draws a view cube model (<see cref="CubeMesh"/>) into a small picture on the processor, and says what a ray from
/// the pointer hits on it.
/// </summary>
/// <remarks>
/// Why not the 2D painter, as the box is drawn: a box bulges outward everywhere, so its faces can simply be painted
/// back to front. A car does not: a wheel is in front of the body from one side and behind it from another, and no
/// order of painting whole pieces is right from every direction. So this keeps, for every point of the picture, how
/// near the nearest surface there is (a depth buffer), which is right from everywhere.
///
/// The picture is made at three times its size and averaged down, which smooths its edges. It is shown as a texture
/// (IPainter.UpdateTexture) and only made again when the view has turned.
/// </remarks>
internal static class ViewCubeRaster
{
    /// <summary>The light, fixed to the screen (right, up, toward the eye): the same one the box is shaded by.</summary>
    private static readonly Vec3d Light = new Vec3d(-0.35, 0.55, 0.75).Normalized();

    // The working sheets of Render, kept between pictures (one set a thread: the interface draws on one).
    [ThreadStatic] private static float[]? _depth;
    [ThreadStatic] private static int[]? _group, _rgb;
    [ThreadStatic] private static byte[]? _line;

    /// <summary>A colour as the light leaves it on a surface facing (ax, ay, az) in the camera's axes, packed as 0xRRGGBB.</summary>
    private static int Lit(Col col, double ax, double ay, double az, double faceZ)
    {
        double len = Math.Sqrt(ax * ax + ay * ay + az * az);
        if (len < 1e-12) { ax = 0; ay = 0; az = faceZ; len = 1; }
        // A smooth normal that leans away from the eye near the outline is turned to face it.
        if (az < 0) { ax = -ax; ay = -ay; az = -az; }
        double lambert = Math.Max(0, (ax * Light.X + ay * Light.Y + az * Light.Z) / len);
        double shade = 0.70 + 0.34 * lambert;
        return (Clamp(col.R * shade) << 16) | (Clamp(col.G * shade) << 8) | Clamp(col.B * shade);
    }

    /// <summary>
    /// The model seen with the camera's axes (<paramref name="right"/>, <paramref name="up"/>, <paramref name="back"/>,
    /// each a direction in the cube's coordinates), as a square picture of <paramref name="size"/> pixels a side:
    /// top-down RGBA bytes, see-through where there is nothing. The cube's centre is at the picture's centre, one
    /// cube half-size is <paramref name="halfPx"/> pixels there, and the eye is <paramref name="eye"/> half-sizes away
    /// (the same mild perspective as the box).
    /// </summary>
    public static byte[] Render(CubeMesh m, Vec3d right, Vec3d up, Vec3d back, int size, double halfPx, double eye, int samples = 0)
    {
        // Samples a pixel each way: 3 for the corner's small picture, 2 when the picture is large, unless the caller
        // says how many (the corner asks for 2 while the view is turning, when a picture is made every frame).
        int ss = samples > 0 ? samples : size <= 260 ? 3 : 2;
        int w = size * ss;
        // The working sheets are kept from one picture to the next (a turning view asks for one every frame): the
        // nearness and the group are wiped, the colour and the line marks are only read where a group was written.
        if (_depth == null || _depth.Length < w * w) { _depth = new float[w * w]; _group = new int[w * w]; _rgb = new int[w * w]; _line = new byte[w * w]; }
        float[] depth = _depth; int[] group = _group!, rgb = _rgb!;
        Array.Clear(depth, 0, w * w); Array.Clear(group, 0, w * w);
        double c0 = w / 2.0, k = halfPx * ss;

        int tris = m.Triangles;
        // The part of the sheet the model can have touched (the triangles' own rectangles put together): the passes
        // after this one look no further.
        int bx0 = w, by0 = w, bx1 = -1, by1 = -1;
        Span<double> sx = stackalloc double[3], sy = stackalloc double[3], sw = stackalloc double[3];
        Span<double> nx = stackalloc double[3], ny = stackalloc double[3], nz = stackalloc double[3];
        for (int t = 0; t < tris; t++)
        {
            for (int v = 0; v < 3; v++)
            {
                // Into the camera's axes; then onto the screen with the perspective: a point nearer the eye is drawn
                // larger by eye / (eye − its depth toward the eye). 1 / (eye − depth) is kept as the nearness.
                var p = m.P[t * 3 + v];
                double x = Vec3d.Dot(p, right), y = Vec3d.Dot(p, up), z = Vec3d.Dot(p, back);
                double q = 1 / (eye - z);
                sx[v] = c0 + x * eye * q * k; sy[v] = c0 - y * eye * q * k; sw[v] = q;
                var nv = m.N[t * 3 + v];
                nx[v] = Vec3d.Dot(nv, right); ny[v] = Vec3d.Dot(nv, up); nz[v] = Vec3d.Dot(nv, back);
            }
            double area = (sx[1] - sx[0]) * (sy[2] - sy[0]) - (sx[2] - sx[0]) * (sy[1] - sy[0]);
            if (Math.Abs(area) < 1e-9) continue;
            int x0 = Math.Max(0, (int)Math.Floor(Math.Min(sx[0], Math.Min(sx[1], sx[2])))), x1 = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(sx[0], Math.Max(sx[1], sx[2]))));
            int y0 = Math.Max(0, (int)Math.Floor(Math.Min(sy[0], Math.Min(sy[1], sy[2])))), y1 = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(sy[0], Math.Max(sy[1], sy[2]))));
            if (x0 > x1 || y0 > y1) continue;
            bx0 = Math.Min(bx0, x0); bx1 = Math.Max(bx1, x1); by0 = Math.Min(by0, y0); by1 = Math.Max(by1, y1);
            var col = m.C[t]; int g = m.G[t];
            // The side of the triangle that faces the eye is the one lit: which way round it was given does not matter.
            double faceZ = area < 0 ? 1 : -1; // screen y points down, so a triangle given counter-clockwise has a negative area here
            // The sample's three weights in the triangle (each the share of the area opposite one corner) are all 0 or
            // more exactly when the sample is inside. Each is a plane over the picture: a start, and a step a sample
            // across and a sample down, so a sample costs two multiplications and no division.
            double inv = 1 / area;
            double b0c = (sx[1] * sy[2] - sx[2] * sy[1]) * inv, b0x = (sy[1] - sy[2]) * inv, b0y = (sx[2] - sx[1]) * inv;
            double b1c = (sx[2] * sy[0] - sx[0] * sy[2]) * inv, b1x = (sy[2] - sy[0]) * inv, b1y = (sx[0] - sx[2]) * inv;
            // A flat triangle (its three normals the same: most of a car, a house, a box) has one colour all over.
            bool flat = Math.Abs(nx[0] - nx[1]) + Math.Abs(ny[0] - ny[1]) + Math.Abs(nz[0] - nz[1]) + Math.Abs(nx[0] - nx[2]) + Math.Abs(ny[0] - ny[2]) + Math.Abs(nz[0] - nz[2]) < 1e-12;
            int flatColour = flat ? Lit(col, nx[0], ny[0], nz[0], faceZ) : 0;
            for (int py = y0; py <= y1; py++)
            {
                double fy = py + 0.5, r0 = b0c + b0y * fy, r1 = b1c + b1y * fy;
                for (int px = x0; px <= x1; px++)
                {
                    double fx = px + 0.5;
                    double b0 = r0 + b0x * fx, b1 = r1 + b1x * fx, b2 = 1 - b0 - b1;
                    // (A sample that falls exactly on the line two triangles share must belong to one of them: the
                    // weights are rounded numbers, so "on the line" is taken a hair wide, and the first to come keeps it.)
                    if (b0 < -1e-9 || b1 < -1e-9 || b2 < -1e-9) continue;
                    float near = (float)(b0 * sw[0] + b1 * sw[1] + b2 * sw[2]);
                    int i = py * w + px;
                    if (near <= depth[i]) continue;
                    depth[i] = near; group[i] = g;
                    rgb[i] = flat ? flatColour : Lit(col, b0 * nx[0] + b1 * nx[1] + b2 * nx[2], b0 * ny[0] + b1 * ny[1] + b2 * ny[2], b0 * nz[0] + b1 * nz[1] + b2 * nz[2], faceZ);
                }
            }
        }

        // Lines: a sample whose neighbour belongs to another group gets darker (where parts meet); a sample of the model
        // within two samples of the outside gets darker still (the outline). Marked first, darkened after, so that a
        // darkened sample is not taken for another colour by its neighbour.
        var line = _line!;
        for (int y = by0; y <= by1; y++)
            for (int x = bx0; x <= bx1; x++)
            {
                int i = y * w + x, g = group[i];
                if (g == 0) continue;
                bool outer = false, inner = false;
                for (int d = 1; d <= 2 && !outer; d++)
                {
                    outer = x - d < 0 || x + d >= w || y - d < 0 || y + d >= w
                         || group[i - d] == 0 || group[i + d] == 0 || group[i - d * w] == 0 || group[i + d * w] == 0;
                }
                if (!outer)
                {
                    int l = group[i - 1], r = group[i + 1], u = group[i - w], dn = group[i + w];
                    inner = l != g || r != g || u != g || dn != g;
                }
                line[i] = (byte)(outer ? 2 : inner ? 1 : 0);
            }

        var px8 = new byte[size * size * 4];
        int n = ss * ss;
        for (int y = by0 / ss; y <= by1 / ss; y++)
            for (int x = bx0 / ss; x <= bx1 / ss; x++)
            {
                int r = 0, g = 0, b = 0, cover = 0;
                for (int j = 0; j < ss; j++)
                    for (int i2 = 0; i2 < ss; i2++)
                    {
                        int i = (y * ss + j) * w + x * ss + i2;
                        if (group[i] == 0) continue;
                        int c = rgb[i];
                        int cr = c >> 16, cg = (c >> 8) & 255, cb = c & 255;
                        // The line's colour: the surface's own colour drawn toward a dark blue-grey.
                        if (line[i] == 2) { cr = (cr * 30 + 0x2E * 70) / 100; cg = (cg * 30 + 0x36 * 70) / 100; cb = (cb * 30 + 0x40 * 70) / 100; }
                        else if (line[i] == 1) { cr = (cr * 62 + 0x2E * 38) / 100; cg = (cg * 62 + 0x36 * 38) / 100; cb = (cb * 62 + 0x40 * 38) / 100; }
                        r += cr; g += cg; b += cb; cover++;
                    }
                if (cover == 0) continue;
                int o = (y * size + x) * 4;
                px8[o] = (byte)(r / cover); px8[o + 1] = (byte)(g / cover); px8[o + 2] = (byte)(b / cover); px8[o + 3] = (byte)(255 * cover / n);
            }
        return px8;
    }

    private static int Clamp(double v) => v <= 0 ? 0 : v >= 255 ? 255 : (int)v;

    /// <summary>
    /// What the pointer is on: the pointer's place is given on the screen in cube half-sizes from the cube's centre
    /// (<paramref name="x"/> to the right, <paramref name="y"/> up). Returns the way the surface under it faces (toward
    /// the eye), in the cube's coordinates; null when the pointer is on nothing.
    /// </summary>
    public static Vec3d? Pick(CubeMesh m, Vec3d right, Vec3d up, Vec3d back, double x, double y, double eye)
    {
        // The ray from the eye through that place on the screen (the screen is the plane through the cube's centre).
        var from = back * eye;
        var dir = right * x + up * y - back * eye;
        double best = double.MaxValue; Vec3d? hit = null;
        int tris = m.Triangles;
        for (int t = 0; t < tris; t++)
        {
            // Where the ray meets the triangle's plane, and whether that is inside the triangle (Möller and Trumbore's
            // way: the meeting point written with the triangle's own two edges).
            var a = m.P[t * 3]; var e1 = m.P[t * 3 + 1] - a; var e2 = m.P[t * 3 + 2] - a;
            var pv = Vec3d.Cross(dir, e2);
            double det = Vec3d.Dot(e1, pv);
            if (Math.Abs(det) < 1e-12) continue;
            var tv = from - a;
            double u = Vec3d.Dot(tv, pv) / det;
            if (u < 0 || u > 1) continue;
            var qv = Vec3d.Cross(tv, e1);
            double v = Vec3d.Dot(dir, qv) / det;
            if (v < 0 || u + v > 1) continue;
            double along = Vec3d.Dot(e2, qv) / det;
            if (along <= 0 || along >= best) continue;
            best = along;
            var n = Vec3d.Cross(e1, e2).Normalized();
            hit = Vec3d.Dot(n, dir) > 0 ? -n : n;
        }
        return hit;
    }

    /// <summary>
    /// The nearest of the cube's 26 places to a direction: a face (one axis), an edge (two) or a corner (three), as the
    /// sum of the axes' directions (not of length 1), the same form the box's zones use.
    /// </summary>
    public static Vec3d Snap26(Vec3d d)
    {
        double best = double.MinValue; var pick = Vec3d.UnitZ;
        d = d.Normalized();
        for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
                for (int z = -1; z <= 1; z++)
                {
                    if (x == 0 && y == 0 && z == 0) continue;
                    var c = new Vec3d(x, y, z);
                    double dot = Vec3d.Dot(c.Normalized(), d);
                    if (dot > best) { best = dot; pick = c; }
                }
        return pick;
    }

    /// <summary>The name of the view from one of the 26 places: "Front", "Top Front Right".</summary>
    public static string ViewName(Vec3d place)
    {
        var parts = new List<string>();
        if (place.Z > 0.5) parts.Add("Top"); else if (place.Z < -0.5) parts.Add("Bottom");
        if (place.Y < -0.5) parts.Add("Front"); else if (place.Y > 0.5) parts.Add("Back");
        if (place.X > 0.5) parts.Add("Right"); else if (place.X < -0.5) parts.Add("Left");
        return string.Join(" ", parts);
    }
}
