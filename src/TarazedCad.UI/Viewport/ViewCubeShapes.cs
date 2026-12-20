using TarazedCad.Mathematics;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>
/// What stands in the 3D view's top-right corner to show which way the view looks. Box is the labelled cube; the
/// others are small models of the program's own design, each with a plain front and top. The names are what the
/// preferences file keeps (Preferences.ViewCube), so they must not be renamed.
/// </summary>
public enum ViewCubeShape { Car, Plane, Box, Bird, Boat, Helicopter, Submarine, House, Dog, Rocket, Sleigh }

/// <summary>
/// A small model for the view cube's corner: triangles with a colour each, made in code. Coordinates are the cube's
/// own: half-size 1, X to the RIGHT face, Y to the BACK face (so the FRONT face is at −Y), Z to the TOP face.
/// </summary>
/// <remarks>
/// Every triangle carries three normals (the same three on a flat face, different ones on a rounded part, so that it
/// is shaded smoothly) and a group number. The picture gets a thin dark line wherever two groups meet and round the
/// outside (ViewCubeRaster), which is what makes a model this small readable: a flat face is a group of its own, a
/// rounded skin is one group. Which way round a triangle is given does not matter: the picture lights whichever side
/// faces the eye.
/// </remarks>
internal sealed class CubeMesh
{
    /// <summary>Three points a triangle.</summary>
    public readonly List<Vec3d> P = new();
    /// <summary>Three normals a triangle, for shading.</summary>
    public readonly List<Vec3d> N = new();
    /// <summary>One colour a triangle.</summary>
    public readonly List<Col> C = new();
    /// <summary>One group a triangle (from 1): lines are drawn where groups meet.</summary>
    public readonly List<int> G = new();
    private int _groups;

    public int Triangles => C.Count;
    private int NewGroup() => ++_groups;

    private void Tri(Vec3d a, Vec3d b, Vec3d c, Vec3d na, Vec3d nb, Vec3d nc, Col col, int group)
    {
        // A triangle with no area (a loft's ring drawn down to a point) is left out.
        if (Vec3d.Cross(b - a, c - a).LengthSquared < 1e-16) return;
        P.Add(a); P.Add(b); P.Add(c); N.Add(na); N.Add(nb); N.Add(nc); C.Add(col); G.Add(group);
    }

    /// <summary>A flat face with any number of corners in order round it (it must bulge outward everywhere): a group of its own.</summary>
    public void Flat(Col col, params Vec3d[] corners) => Flat(col, NewGroup(), corners);

    /// <summary>A group to give to several flat faces that make one skin (a hull's side): no line is drawn between them.</summary>
    public int Skin() => NewGroup();

    /// <summary>A flat face that belongs to a skin begun with <see cref="Skin"/>.</summary>
    public void Flat(Col col, int skin, params Vec3d[] corners)
    {
        if (corners.Length < 3) return;
        var n = Vec3d.Zero;
        for (int i = 1; i + 1 < corners.Length && n.LengthSquared < 1e-16; i++) n = Vec3d.Cross(corners[i] - corners[0], corners[i + 1] - corners[0]);
        n = n.Normalized();
        for (int i = 1; i + 1 < corners.Length; i++) Tri(corners[0], corners[i], corners[i + 1], n, n, n, col, skin);
    }

    /// <summary>A block with its sides along the axes, from one corner to the opposite one.</summary>
    public void Box(Col col, Vec3d lo, Vec3d hi)
    {
        Vec3d V(int i) => new((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z : hi.Z);
        Flat(col, V(0), V(2), V(6), V(4)); Flat(col, V(1), V(5), V(7), V(3));
        Flat(col, V(0), V(4), V(5), V(1)); Flat(col, V(2), V(3), V(7), V(6));
        Flat(col, V(0), V(1), V(3), V(2)); Flat(col, V(4), V(6), V(7), V(5));
    }

    /// <summary>
    /// A flat outline made thick: the outline is given in the plane through <paramref name="origin"/> spanned by u and
    /// v (it must bulge outward everywhere), and the piece runs half its thickness to each side along w.
    /// </summary>
    public void Slab(Col col, Vec3d origin, Vec3d u, Vec3d v, Vec3d w, double half, params (double U, double V)[] outline)
    {
        var near = outline.Select(q => origin + u * q.U + v * q.V - w * half).ToArray();
        var far = outline.Select(q => origin + u * q.U + v * q.V + w * half).ToArray();
        Flat(col, near); Flat(col, far);
        for (int i = 0; i < outline.Length; i++)
        {
            int k = (i + 1) % outline.Length;
            Flat(col, near[i], near[k], far[k], far[i]);
        }
    }

    /// <summary>An outline in the Y-Z plane (seen from the side) made thick across X, from x0 to x1.</summary>
    public void SideSlab(Col col, double x0, double x1, params (double Y, double Z)[] outline)
        => Slab(col, new Vec3d((x0 + x1) / 2, 0, 0), Vec3d.UnitY, Vec3d.UnitZ, Vec3d.UnitX, Math.Abs(x1 - x0) / 2, outline.Select(q => (q.Y, q.Z)).ToArray());

    /// <summary>An outline in the X-Y plane (seen from above) made thick in Z, from z0 to z1.</summary>
    public void TopSlab(Col col, double z0, double z1, params (double X, double Y)[] outline)
        => Slab(col, new Vec3d(0, 0, (z0 + z1) / 2), Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ, Math.Abs(z1 - z0) / 2, outline.Select(q => (q.X, q.Y)).ToArray());

    /// <summary>An outline in the X-Z plane (seen from the front) made thick in Y, from y0 to y1.</summary>
    public void FrontSlab(Col col, double y0, double y1, params (double X, double Z)[] outline)
        => Slab(col, new Vec3d(0, (y0 + y1) / 2, 0), Vec3d.UnitX, Vec3d.UnitZ, Vec3d.UnitY, Math.Abs(y1 - y0) / 2, outline.Select(q => (q.X, q.Z)).ToArray());

    /// <summary>
    /// A rounded skin through a row of rings: each ring has a centre and two half-axes (u and v, with their lengths),
    /// and <paramref name="sides"/> points round it. <paramref name="square"/> below 1 makes the rings squarer (1 is
    /// an ellipse). A ring of no size is a tip. The two ends are closed flat.
    /// </summary>
    public void Loft(Col col, int sides, double square, IReadOnlyList<(Vec3d C, Vec3d U, Vec3d V)> rings)
    {
        int m = rings.Count;
        var pt = new Vec3d[m, sides];
        for (int i = 0; i < m; i++)
            for (int j = 0; j < sides; j++)
            {
                double a = j * Math.PI * 2 / sides, c = Math.Cos(a), s = Math.Sin(a);
                // A squarer ring: the same angle, each part raised to a power below 1.
                c = Math.Sign(c) * Math.Pow(Math.Abs(c), square); s = Math.Sign(s) * Math.Pow(Math.Abs(s), square);
                pt[i, j] = rings[i].C + rings[i].U * c + rings[i].V * s;
            }
        // A normal at every point of the grid: across the ring's direction and the direction along the row, turned to
        // point away from the ring's centre. At a tip (a ring of no size) it points along the row.
        var nrm = new Vec3d[m, sides];
        for (int i = 0; i < m; i++)
            for (int j = 0; j < sides; j++)
            {
                var round = pt[i, (j + 1) % sides] - pt[i, (j + sides - 1) % sides];
                var along = pt[Math.Min(m - 1, i + 1), j] - pt[Math.Max(0, i - 1), j];
                var n = Vec3d.Cross(round, along);
                if (n.LengthSquared < 1e-16) n = i == 0 ? rings[0].C - rings[Math.Min(1, m - 1)].C : rings[m - 1].C - rings[Math.Max(0, m - 2)].C;
                else if (Vec3d.Dot(n, pt[i, j] - rings[i].C) < 0) n = -n;
                nrm[i, j] = n.Normalized();
            }
        int g = NewGroup();
        for (int i = 0; i + 1 < m; i++)
            for (int j = 0; j < sides; j++)
            {
                int k = (j + 1) % sides;
                Tri(pt[i, j], pt[i, k], pt[i + 1, k], nrm[i, j], nrm[i, k], nrm[i + 1, k], col, g);
                Tri(pt[i, j], pt[i + 1, k], pt[i + 1, j], nrm[i, j], nrm[i + 1, k], nrm[i + 1, j], col, g);
            }
        foreach (int end in new[] { 0, m - 1 })
        {
            var ring = new Vec3d[sides];
            for (int j = 0; j < sides; j++) ring[j] = pt[end, j];
            Flat(col, ring);
        }
    }

    /// <summary>A rounded skin along Y (nose to tail): rings given as (y, centre height, half-width, half-height).</summary>
    public void LoftY(Col col, int sides, double square, params (double Y, double Z, double Rx, double Rz)[] rings)
        => Loft(col, sides, square, rings.Select(r => (new Vec3d(0, r.Y, r.Z), Vec3d.UnitX * r.Rx, Vec3d.UnitZ * r.Rz)).ToList());

    /// <summary>A round skin standing up along Z about the point (x, y): rings given as (height, radius).</summary>
    public void LoftZ(Col col, int sides, double x, double y, params (double Z, double R)[] rings)
        => Loft(col, sides, 1, rings.Select(r => (new Vec3d(x, y, r.Z), Vec3d.UnitX * r.R, Vec3d.UnitY * r.R)).ToList());

    /// <summary>A round bar from a to b, <paramref name="ra"/> thick at a and <paramref name="rb"/> at b (half-widths).</summary>
    public void Bar(Col col, Vec3d a, Vec3d b, double ra, double rb, int sides = 10)
    {
        var axis = (b - a).Normalized();
        // Two directions square to the bar and to each other.
        var u = Vec3d.Cross(axis, Math.Abs(axis.Z) < 0.9 ? Vec3d.UnitZ : Vec3d.UnitX).Normalized();
        var v = Vec3d.Cross(axis, u);
        Loft(col, sides, 1, new[] { (a, u * ra, v * ra), (b, u * rb, v * rb) });
    }

    /// <summary>A ball.</summary>
    public void Ball(Col col, Vec3d centre, double r, int sides = 10)
    {
        var rings = new List<(Vec3d, Vec3d, Vec3d)>();
        for (int i = 0; i <= 6; i++)
        {
            double a = -Math.PI / 2 + i * Math.PI / 6, rr = Math.Cos(a) * r;
            rings.Add((centre + Vec3d.UnitZ * (Math.Sin(a) * r), Vec3d.UnitX * rr, Vec3d.UnitY * rr));
        }
        Loft(col, sides, 1, rings);
    }

    /// <summary>
    /// A flat round patch lying on a surface (a porthole, a hub): centre, the way it faces, and its radius. It is set a
    /// hair off the surface it lies on by whoever places it.
    /// </summary>
    public void Disc(Col col, Vec3d centre, Vec3d facing, double r, int sides = 14)
    {
        facing = facing.Normalized();
        var u = Vec3d.Cross(facing, Math.Abs(facing.Z) < 0.9 ? Vec3d.UnitZ : Vec3d.UnitX).Normalized();
        var v = Vec3d.Cross(facing, u);
        var ring = new Vec3d[sides];
        for (int j = 0; j < sides; j++) { double a = j * Math.PI * 2 / sides; ring[j] = centre + u * (Math.Cos(a) * r) + v * (Math.Sin(a) * r); }
        Flat(col, ring);
    }
}

/// <summary>
/// The eleven things the view cube can be, and their models. All are the program's own plain designs, in the light
/// colours of the interface. The sleigh is Santa's: offered all year, and the default in the Christmas season
/// (<see cref="Shown"/>).
/// </summary>
/// <remarks>
/// The convention, the same for every model: its nose (or door, or beak) points to the FRONT face and its roof (or
/// back) to the TOP face, so the Front view looks at its nose and the Top view down on its roof. What stands on the
/// ground (car, house, dog, bird, boat, helicopter, rocket) stands on the cube's bottom face, where the ring is; what
/// flies or floats (plane, submarine) hangs in the middle.
/// </remarks>
internal static class ViewCubeShapes
{
    /// <summary>The shapes in the order they are offered, with the name each is shown by.</summary>
    public static readonly (ViewCubeShape Shape, string Name)[] All =
    {
        (ViewCubeShape.Car, "Car"), (ViewCubeShape.Plane, "Plane"), (ViewCubeShape.Box, "Box"), (ViewCubeShape.Bird, "Bird"),
        (ViewCubeShape.Boat, "Boat"), (ViewCubeShape.Helicopter, "Helicopter"), (ViewCubeShape.Submarine, "Submarine"),
        (ViewCubeShape.House, "House"), (ViewCubeShape.Dog, "Dog"), (ViewCubeShape.Rocket, "Rocket"), (ViewCubeShape.Sleigh, "Sleigh"),
    };

    public static string NameOf(ViewCubeShape s) => All.First(a => a.Shape == s).Name;

    /// <summary>The shape a preference names ("car", "Car"); the car when it names none of them.</summary>
    public static ViewCubeShape Parse(string? name)
        => TryParse(name, out var s) ? s : ViewCubeShape.Car;

    /// <summary>
    /// The shape the corner shows for a preference (<paramref name="name"/>) and whether one was ever chosen: the one
    /// named, except that in the Christmas season (Screen.Season) the car that only stands there by default gives way
    /// to Santa's sleigh. A shape someone chose, the car too, is kept whatever the day.
    /// </summary>
    public static ViewCubeShape Shown(string? name, bool chosen)
    {
        var named = Parse(name);
        return !chosen && named == ViewCubeShape.Car && Screen.Season.IsChristmas() ? ViewCubeShape.Sleigh : named;
    }

    public static bool TryParse(string? name, out ViewCubeShape shape)
    {
        foreach (var (s, n) in All)
            if (string.Equals(n, name?.Trim(), StringComparison.OrdinalIgnoreCase)) { shape = s; return true; }
        shape = ViewCubeShape.Car;
        return false;
    }

    private static readonly Dictionary<ViewCubeShape, CubeMesh> Made = new();

    /// <summary>The model of a shape (made once). Box has one too, a plain block: it is only used for its small picture in the preferences.</summary>
    public static CubeMesh Mesh(ViewCubeShape shape)
    {
        lock (Made)
        {
            if (Made.TryGetValue(shape, out var m)) return m;
            m = shape switch
            {
                ViewCubeShape.Car => Car(), ViewCubeShape.Plane => Plane(), ViewCubeShape.Bird => Bird(), ViewCubeShape.Boat => Boat(),
                ViewCubeShape.Helicopter => Helicopter(), ViewCubeShape.Submarine => Submarine(), ViewCubeShape.House => House(),
                ViewCubeShape.Dog => Dog(), ViewCubeShape.Rocket => Rocket(), ViewCubeShape.Sleigh => Sleigh(), _ => PlainBox(),
            };
            return Made[shape] = m;
        }
    }

    // The colours: the interface's light greys and its blue, with a few soft warm ones.
    private static readonly Col Blue = Col.Hex("#4F9BE0"), DeepBlue = Col.Hex("#3577C4"), White = Col.Hex("#F4F6F8"), Grey = Col.Hex("#C5CCD3"),
        Dark = Col.Hex("#4A535C"), Glass = Col.Hex("#BFE2F4"), Red = Col.Hex("#E2695A"), Orange = Col.Hex("#F2A44A"), Yellow = Col.Hex("#F6D55C"),
        Tan = Col.Hex("#E3B67E"), Brown = Col.Hex("#99694A"), Cream = Col.Hex("#F4ECDC"), Slate = Col.Hex("#6E8FB0"), DeepSlate = Col.Hex("#56728F");

    /// <summary>A hair: how far a patch (a window, a lamp) is set off the face it lies on, so that it is the one seen.</summary>
    private const double Hair = 0.012;

    private static Vec3d V(double x, double y, double z) => new(x, y, z);

    private static CubeMesh PlainBox()
    {
        var m = new CubeMesh();
        m.Box(Col.Hex("#F3F5F7"), V(-0.86, -0.86, -0.86), V(0.86, 0.86, 0.86));
        return m;
    }

    /// <summary>A small car: bonnet to the front, glass cabin, four wheels on the ground.</summary>
    private static CubeMesh Car()
    {
        var m = new CubeMesh();
        // The body, seen from the side: nose at the front (−Y), a low bonnet line, the tail at the back.
        m.SideSlab(Blue, -0.62, 0.62, (-0.96, -0.74), (-0.96, -0.40), (-0.84, -0.26), (0.90, -0.26), (0.96, -0.38), (0.96, -0.74));
        // The cabin: glass all round, sloping screens front and back, under a roof of the body's colour.
        m.SideSlab(Glass, -0.52, 0.52, (-0.46, -0.26), (-0.20, 0.32), (0.50, 0.32), (0.74, -0.26));
        m.SideSlab(Blue, -0.545, 0.545, (-0.26, 0.32), (-0.21, 0.42), (0.52, 0.42), (0.56, 0.32));
        // Wheels (axles across the car), each with a light hub.
        foreach (double x in new[] { -1.0, 1.0 })
            foreach (double y in new[] { -0.56, 0.56 })
            {
                m.Bar(Dark, V(x * 0.40, y, -0.72), V(x * 0.68, y, -0.72), 0.28, 0.28, 14);
                m.Disc(Grey, V(x * (0.68 + Hair), y, -0.72), V(x, 0, 0), 0.13);
            }
        // Lamps: two yellow ones and a dark grille on the nose, two red ones on the tail.
        double f = -0.96 - Hair, b = 0.96 + Hair;
        foreach (double x in new[] { -1.0, 1.0 })
        {
            m.Flat(Yellow, V(x * 0.28, f, -0.60), V(x * 0.55, f, -0.60), V(x * 0.55, f, -0.45), V(x * 0.28, f, -0.45));
            m.Flat(Red, V(x * 0.30, b, -0.60), V(x * 0.56, b, -0.60), V(x * 0.56, b, -0.47), V(x * 0.30, b, -0.47));
        }
        m.Flat(Dark, V(-0.19, f, -0.63), V(0.19, f, -0.63), V(0.19, f, -0.48), V(-0.19, f, -0.48));
        return m;
    }

    /// <summary>A small aeroplane: nose to the front, wings across, a fin at the tail.</summary>
    private static CubeMesh Plane()
    {
        var m = new CubeMesh();
        m.LoftY(White, 12, 1, (-0.96, -0.02, 0.0, 0.0), (-0.88, 0.0, 0.11, 0.11), (-0.72, 0.02, 0.19, 0.19), (-0.45, 0.03, 0.23, 0.23),
            (0.25, 0.03, 0.23, 0.23), (0.65, 0.07, 0.14, 0.14), (0.94, 0.11, 0.06, 0.06));
        // The cockpit's glass: a low bubble on top of the nose.
        m.LoftY(Glass, 10, 1, (-0.80, 0.17, 0.0, 0.0), (-0.74, 0.17, 0.09, 0.06), (-0.62, 0.19, 0.13, 0.09), (-0.48, 0.20, 0.11, 0.07), (-0.40, 0.20, 0.0, 0.0));
        // Wings swept back a little, the tailplane, and the fin.
        m.TopSlab(Blue, -0.11, -0.01, (-0.96, 0.04), (0, -0.30), (0.96, 0.04), (0.96, 0.22), (0, 0.26), (-0.96, 0.22));
        m.TopSlab(Blue, 0.07, 0.14, (-0.44, 0.74), (0, 0.56), (0.44, 0.74), (0.44, 0.88), (-0.44, 0.88));
        m.SideSlab(Blue, -0.04, 0.04, (0.50, 0.14), (0.80, 0.62), (0.95, 0.62), (0.93, 0.12));
        // An engine under each wing.
        foreach (double x in new[] { -0.44, 0.44 }) m.Bar(Dark, V(x, -0.26, -0.21), V(x, 0.10, -0.21), 0.095, 0.085, 10);
        return m;
    }

    /// <summary>A small bird standing: beak to the front, wings folded, tail behind.</summary>
    private static CubeMesh Bird()
    {
        var m = new CubeMesh();
        m.LoftY(Blue, 12, 1, (-0.46, -0.12, 0.0, 0.0), (-0.38, -0.11, 0.24, 0.24), (-0.08, -0.13, 0.41, 0.40), (0.26, -0.18, 0.36, 0.33),
            (0.54, -0.21, 0.18, 0.15), (0.68, -0.20, 0.0, 0.0));
        m.Ball(Blue, V(0, -0.44, 0.40), 0.33, 12);
        // The beak: a cone out of the head.
        m.LoftY(Orange, 8, 1, (-0.99, 0.33, 0.0, 0.0), (-0.68, 0.37, 0.13, 0.12));
        // An eye on each side of the head.
        foreach (double x in new[] { -1.0, 1.0 }) m.Ball(Dark, V(x * 0.225, -0.63, 0.49), 0.065, 8);
        // Folded wings on the sides, and the tail.
        foreach (double x in new[] { -1.0, 1.0 })
            m.SideSlab(DeepBlue, x * 0.35, x * 0.45, (-0.24, 0.08), (0.46, -0.10), (0.58, -0.27), (0.10, -0.38), (-0.22, -0.27));
        m.TopSlab(DeepBlue, -0.24, -0.15, (-0.18, 0.46), (0.18, 0.46), (0.30, 0.96), (-0.30, 0.96));
        // Legs and feet.
        foreach (double x in new[] { -0.16, 0.16 })
        {
            m.Bar(Orange, V(x, 0.02, -0.46), V(x, 0.02, -1.0), 0.06, 0.06, 8);
            m.Box(Orange, V(x - 0.10, -0.20, -1.0), V(x + 0.10, 0.09, -0.93));
        }
        return m;
    }

    /// <summary>A small boat: the pointed bow to the front, a cabin and a funnel.</summary>
    private static CubeMesh Boat()
    {
        var m = new CubeMesh();
        // The hull in stations from bow to stern: (y, half-width at the deck, half-width at the keel, deck height).
        var st = new (double Y, double Deck, double Keel, double Top)[]
        {
            (-0.97, 0.0, 0.0, -0.28), (-0.62, 0.34, 0.15, -0.37), (-0.20, 0.54, 0.29, -0.42), (0.55, 0.55, 0.32, -0.42), (0.95, 0.48, 0.28, -0.40),
        };
        const double keel = -0.99;
        int port = m.Skin(), starboard = m.Skin(), bottom = m.Skin(), deck = m.Skin();
        for (int i = 0; i + 1 < st.Length; i++)
        {
            var (a, b) = (st[i], st[i + 1]);
            foreach (double x in new[] { -1.0, 1.0 })
                m.Flat(Blue, x < 0 ? port : starboard, V(x * a.Keel, a.Y, keel), V(x * b.Keel, b.Y, keel), V(x * b.Deck, b.Y, b.Top), V(x * a.Deck, a.Y, a.Top));
            m.Flat(DeepBlue, bottom, V(-a.Keel, a.Y, keel), V(a.Keel, a.Y, keel), V(b.Keel, b.Y, keel), V(-b.Keel, b.Y, keel));
            m.Flat(White, deck, V(-a.Deck, a.Y, a.Top), V(a.Deck, a.Y, a.Top), V(b.Deck, b.Y, b.Top), V(-b.Deck, b.Y, b.Top));
        }
        var s = st[^1];
        m.Flat(Blue, V(-s.Keel, s.Y, keel), V(s.Keel, s.Y, keel), V(s.Deck, s.Y, s.Top), V(-s.Deck, s.Y, s.Top));
        // The cabin with its windows, a red roof and a funnel.
        m.Box(White, V(-0.31, -0.08, -0.42), V(0.31, 0.52, 0.08));
        double w0 = -0.22, w1 = -0.02;
        m.Flat(Glass, V(-0.24, -0.08 - Hair, w0), V(0.24, -0.08 - Hair, w0), V(0.24, -0.08 - Hair, w1), V(-0.24, -0.08 - Hair, w1));
        foreach (double x in new[] { -1.0, 1.0 })
            m.Flat(Glass, V(x * (0.31 + Hair), 0.0, w0), V(x * (0.31 + Hair), 0.44, w0), V(x * (0.31 + Hair), 0.44, w1), V(x * (0.31 + Hair), 0.0, w1));
        m.Box(Red, V(-0.37, -0.14, 0.08), V(0.37, 0.58, 0.16));
        m.Bar(Red, V(0, 0.30, 0.16), V(0, 0.30, 0.58), 0.115, 0.115, 12);
        m.Bar(Dark, V(0, 0.30, 0.58), V(0, 0.30, 0.65), 0.13, 0.13, 12);
        return m;
    }

    /// <summary>A small helicopter: glass nose to the front, a rotor on top, a tail boom behind, on two skids.</summary>
    private static CubeMesh Helicopter()
    {
        var m = new CubeMesh();
        m.LoftY(Glass, 12, 1, (-0.82, -0.36, 0.0, 0.0), (-0.76, -0.36, 0.15, 0.15), (-0.62, -0.33, 0.27, 0.28), (-0.44, -0.31, 0.33, 0.34), (-0.30, -0.30, 0.34, 0.35));
        m.LoftY(Blue, 12, 1, (-0.30, -0.30, 0.34, 0.35), (0.0, -0.28, 0.31, 0.33), (0.24, -0.22, 0.17, 0.19), (0.36, -0.19, 0.08, 0.09));
        // The tail boom, its fin and the small rotor on the fin's side.
        m.Bar(Blue, V(0, 0.28, -0.18), V(0, 0.92, -0.05), 0.09, 0.06, 8);
        m.SideSlab(Blue, -0.035, 0.035, (0.74, -0.10), (0.84, 0.28), (0.97, 0.28), (0.95, -0.10));
        m.Bar(Grey, V(0.04, 0.85, 0.10), V(0.08, 0.85, 0.10), 0.14, 0.14, 12);
        // The mast and two crossed blades.
        m.Bar(Dark, V(0, -0.16, 0.02), V(0, -0.16, 0.24), 0.055, 0.055, 8);
        m.Box(Dark, V(-0.86, -0.23, 0.20), V(0.86, -0.09, 0.25));
        m.Box(Dark, V(-0.07, -0.98, 0.20), V(0.07, 0.66, 0.25));
        // Two skids, each on two struts.
        foreach (double x in new[] { -1.0, 1.0 })
        {
            m.Bar(Dark, V(x * 0.28, -0.66, -0.955), V(x * 0.28, 0.22, -0.955), 0.045, 0.045, 8);
            foreach (double y in new[] { -0.44, 0.02 }) m.Bar(Dark, V(x * 0.20, y, -0.56), V(x * 0.28, y, -0.955), 0.035, 0.035, 6);
        }
        return m;
    }

    /// <summary>A small submarine: the rounded bow to the front, a tower on top, fins at the stern.</summary>
    private static CubeMesh Submarine()
    {
        var m = new CubeMesh();
        const double z = -0.16;
        m.LoftY(Slate, 14, 1, (-0.96, z, 0.0, 0.0), (-0.91, z, 0.14, 0.14), (-0.80, z, 0.25, 0.25), (-0.58, z, 0.33, 0.33), (0.18, z, 0.33, 0.33),
            (0.54, z, 0.24, 0.24), (0.80, z, 0.12, 0.12), (0.92, z, 0.05, 0.05));
        // The tower, a periscope on it, and a short plane on each of its sides.
        m.Loft(DeepSlate, 12, 0.7, new[] { (V(0, -0.20, 0.10), Vec3d.UnitX * 0.11, Vec3d.UnitY * 0.25), (V(0, -0.20, 0.52), Vec3d.UnitX * 0.11, Vec3d.UnitY * 0.25) });
        m.Bar(Dark, V(0, -0.26, 0.52), V(0, -0.26, 0.82), 0.04, 0.04, 8);
        m.Box(Dark, V(-0.04, -0.37, 0.76), V(0.04, -0.22, 0.84));
        m.Box(DeepSlate, V(-0.32, -0.30, 0.30), V(0.32, -0.12, 0.35));
        // The stern: an upright fin, a level one, and the screw's cone.
        m.SideSlab(DeepSlate, -0.035, 0.035, (0.60, z), (0.88, z + 0.36), (0.96, z + 0.36), (0.96, z - 0.36), (0.88, z - 0.36));
        m.TopSlab(DeepSlate, z - 0.035, z + 0.035, (0, 0.60), (0.36, 0.88), (0.36, 0.96), (-0.36, 0.96), (-0.36, 0.88));
        m.LoftY(Orange, 8, 1, (0.92, z, 0.07, 0.07), (1.0, z, 0.0, 0.0));
        // Three portholes on each side.
        foreach (double x in new[] { -1.0, 1.0 })
            foreach (double y in new[] { -0.46, -0.16, 0.14 }) m.Disc(Glass, V(x * (0.33 + Hair), y, z + 0.02), V(x, 0, 0), 0.07, 12);
        return m;
    }

    /// <summary>A small house: the door and the gable to the front, a chimney on the roof.</summary>
    private static CubeMesh House()
    {
        var m = new CubeMesh();
        m.Box(Cream, V(-0.68, -0.60, -1.0), V(0.68, 0.60, -0.04));
        // The roof: a gable seen from the front, overhanging the walls a little.
        m.FrontSlab(Red, -0.70, 0.70, (-0.86, -0.08), (0.86, -0.08), (0, 0.82));
        m.Box(Brown, V(0.30, 0.10, 0.22), V(0.52, 0.34, 0.74));
        // The front: the door in the middle, a window on each side, a round one in the gable.
        double f = -0.60 - Hair;
        m.Flat(DeepBlue, V(-0.15, f, -1.0), V(0.15, f, -1.0), V(0.15, f, -0.42), V(-0.15, f, -0.42));
        foreach (double x in new[] { -1.0, 1.0 })
            m.Flat(Glass, V(x * 0.28, f, -0.64), V(x * 0.56, f, -0.64), V(x * 0.56, f, -0.34), V(x * 0.28, f, -0.34));
        m.Disc(Glass, V(0, -0.70 - Hair, 0.26), V(0, -1, 0), 0.13);
        // Two windows on each side wall, and one at the back.
        foreach (double x in new[] { -1.0, 1.0 })
            foreach (double y in new[] { -0.28, 0.28 })
                m.Flat(Glass, V(x * (0.68 + Hair), y - 0.15, -0.64), V(x * (0.68 + Hair), y + 0.15, -0.64), V(x * (0.68 + Hair), y + 0.15, -0.34), V(x * (0.68 + Hair), y - 0.15, -0.34));
        m.Flat(Glass, V(-0.20, 0.60 + Hair, -0.64), V(0.20, 0.60 + Hair, -0.64), V(0.20, 0.60 + Hair, -0.34), V(-0.20, 0.60 + Hair, -0.34));
        return m;
    }

    /// <summary>A small dog standing: head and snout to the front, hanging ears, tail up behind.</summary>
    private static CubeMesh Dog()
    {
        var m = new CubeMesh();
        m.LoftY(Tan, 12, 0.75, (-0.42, -0.28, 0.16, 0.18), (-0.34, -0.27, 0.31, 0.31), (0.0, -0.28, 0.32, 0.30), (0.48, -0.28, 0.31, 0.30), (0.66, -0.28, 0.17, 0.19));
        // Neck and head, the snout with its dark nose.
        m.Bar(Tan, V(0, -0.30, -0.14), V(0, -0.50, 0.22), 0.21, 0.21, 10);
        m.LoftY(Tan, 12, 0.7, (-0.80, 0.30, 0.17, 0.18), (-0.72, 0.30, 0.28, 0.29), (-0.38, 0.30, 0.29, 0.31), (-0.30, 0.28, 0.17, 0.19));
        m.LoftY(Cream, 10, 0.8, (-0.97, 0.19, 0.09, 0.08), (-0.93, 0.19, 0.14, 0.125), (-0.76, 0.20, 0.155, 0.14));
        m.Ball(Dark, V(0, -0.94, 0.25), 0.06, 8);
        foreach (double x in new[] { -1.0, 1.0 })
        {
            m.Ball(Dark, V(x * 0.14, -0.79, 0.42), 0.052, 8);
            // An ear hanging down the side of the head.
            m.SideSlab(Brown, x * 0.27, x * 0.36, (-0.64, 0.58), (-0.38, 0.58), (-0.36, 0.14), (-0.52, 0.04), (-0.64, 0.16));
        }
        // Four legs and the tail.
        foreach (double x in new[] { -0.185, 0.185 })
            foreach (double y in new[] { -0.24, 0.48 }) m.Bar(Tan, V(x, y, -0.36), V(x, y, -1.0), 0.115, 0.105, 10);
        m.Bar(Tan, V(0, 0.62, -0.16), V(0, 0.90, 0.36), 0.08, 0.05, 8);
        return m;
    }

    /// <summary>A small rocket standing up: a round window to the front, fins at its foot.</summary>
    private static CubeMesh Rocket()
    {
        var m = new CubeMesh();
        m.LoftZ(Dark, 12, 0, 0, (-0.94, 0.21), (-0.72, 0.14));
        m.LoftZ(White, 14, 0, 0, (-0.74, 0.23), (-0.62, 0.30), (0.30, 0.30));
        m.LoftZ(Red, 14, 0, 0, (0.30, 0.30), (0.52, 0.25), (0.74, 0.15), (0.90, 0.06), (0.98, 0.0));
        // Four fins on the diagonals, so that the front is left clear for the window.
        foreach (double dx in new[] { -1.0, 1.0 })
            foreach (double dy in new[] { -1.0, 1.0 })
            {
                var d = new Vec3d(dx, dy, 0).Normalized();
                var side = Vec3d.Cross(Vec3d.UnitZ, d);
                m.Slab(Red, Vec3d.Zero, d, Vec3d.UnitZ, side, 0.04, (0.26, -0.18), (0.68, -0.80), (0.68, -1.0), (0.26, -0.68));
            }
        // The window: a blue frame standing a little out of the body, glass in it.
        m.Bar(DeepBlue, V(0, -0.22, 0.02), V(0, -0.33, 0.02), 0.17, 0.17, 14);
        m.Disc(Glass, V(0, -0.33 - Hair, 0.02), V(0, -1, 0), 0.115);
        return m;
    }

    // Santa's colours: a fuller red for the suit and the sleigh, and a face.
    private static readonly Col SuitRed = Col.Hex("#D9483B"), Skin = Col.Hex("#F2C6A4");

    /// <summary>A rounded skin along Y like LoftY, its rings centred at <paramref name="x"/> across (a reindeer to one side).</summary>
    private static void LoftYAt(CubeMesh m, Col col, int sides, double x, params (double Y, double Z, double Rx, double Rz)[] rings)
        => m.Loft(col, sides, 1, rings.Select(r => (V(x, r.Y, r.Z), Vec3d.UnitX * r.Rx, Vec3d.UnitZ * r.Rz)).ToList());

    /// <summary>
    /// Santa's sleigh: two reindeer side by side to the front, the sleigh behind them on gold runners, Santa sitting in
    /// it with the reins. The reindeer are plain ones (dark noses); Santa is the old folk figure: a red suit with white
    /// fur and a dark belt, a white beard, a red hat with a white brim and bobble.
    /// </summary>
    private static CubeMesh Sleigh()
    {
        var m = new CubeMesh();
        // The sleigh's body, seen from the side: a low hull from the front to the back, a high seat back behind Santa
        // and a high curled dash at the front (each outline bulging outward everywhere). The dash also fills the
        // middle of the corner, where a drag on the shape begins.
        m.SideSlab(SuitRed, -0.50, 0.50, (-0.06, -0.56), (0.04, -0.80), (0.92, -0.80), (0.95, -0.42), (-0.04, -0.42));
        m.SideSlab(SuitRed, -0.50, 0.50, (0.64, -0.43), (0.95, -0.43), (0.97, 0.12), (0.84, 0.20), (0.68, 0.0));
        m.SideSlab(SuitRed, -0.50, 0.50, (-0.10, -0.44), (0.12, -0.44), (0.10, 0.0), (-0.02, 0.10), (-0.12, -0.06));
        // A gold line along the top of each side of the hull.
        foreach (double x in new[] { -1.0, 1.0 })
            m.Box(Yellow, V(x > 0 ? 0.495 : -0.515, -0.04, -0.47), V(x > 0 ? 0.515 : -0.495, 0.93, -0.42));
        // The runners on the floor, curled up at the front, and the struts that hold the hull on them.
        foreach (double x in new[] { -0.42, 0.42 })
        {
            m.Bar(Yellow, V(x, -0.10, -0.955), V(x, 0.94, -0.955), 0.04, 0.04, 6);
            m.Bar(Yellow, V(x, -0.10, -0.955), V(x, -0.22, -0.82), 0.04, 0.036, 6);
            m.Bar(Yellow, V(x, -0.22, -0.82), V(x, -0.17, -0.70), 0.036, 0.03, 6);
            foreach (double y in new[] { 0.10, 0.80 }) m.Bar(Yellow, V(x, y, -0.95), V(x, y, -0.80), 0.028, 0.028, 6);
        }

        // Santa, sitting on the hull: his coat with its dark belt, his arms forward holding the reins.
        const double sy = 0.46;
        m.LoftZ(SuitRed, 12, 0, sy, (-0.42, 0.30), (-0.08, 0.29), (0.10, 0.21));
        m.LoftZ(Dark, 12, 0, sy, (-0.25, 0.302), (-0.18, 0.302));
        foreach (double x in new[] { -1.0, 1.0 }) m.Bar(SuitRed, V(x * 0.26, 0.42, 0.0), V(x * 0.18, 0.22, -0.14), 0.08, 0.07, 8);
        // His face, the white beard over the front of it, and his hat: a red cone on a white brim, a white bobble.
        m.Ball(Skin, V(0, 0.44, 0.26), 0.17, 8);
        m.FrontSlab(White, 0.27, 0.33, (-0.15, 0.26), (0.15, 0.26), (0.12, 0.10), (0.0, 0.02), (-0.12, 0.10));
        m.LoftZ(White, 12, 0, sy, (0.35, 0.185), (0.41, 0.185));
        m.LoftZ(SuitRed, 10, 0, sy, (0.38, 0.175), (0.56, 0.11), (0.74, 0.0));
        m.Bar(White, V(0, sy, 0.71), V(0, sy, 0.81), 0.055, 0.055, 6);

        // Two reindeer side by side, heads to the front: body, legs to the floor, neck, head, a dark nose, antlers.
        foreach (double x in new[] { -0.28, 0.28 })
        {
            LoftYAt(m, Tan, 10, x, (-0.64, -0.40, 0.08, 0.09), (-0.57, -0.40, 0.135, 0.15), (-0.33, -0.40, 0.135, 0.15), (-0.26, -0.41, 0.08, 0.09));
            foreach (double dx in new[] { -0.065, 0.065 })
                foreach (double y in new[] { -0.55, -0.32 }) m.Bar(Brown, V(x + dx, y, -0.48), V(x + dx, y, -0.99), 0.04, 0.036, 6);
            m.Bar(Tan, V(x, -0.57, -0.34), V(x, -0.68, -0.10), 0.07, 0.06, 8);
            LoftYAt(m, Tan, 8, x, (-0.63, -0.06, 0.08, 0.085), (-0.76, -0.09, 0.062, 0.062), (-0.87, -0.11, 0.04, 0.04));
            m.Bar(Dark, V(x, -0.87, -0.11), V(x, -0.91, -0.11), 0.04, 0.036, 6);
            foreach (double side in new[] { -1.0, 1.0 })
            {
                m.Bar(Brown, V(x + side * 0.04, -0.66, -0.01), V(x + side * 0.16, -0.64, 0.20), 0.024, 0.018, 6);
                m.Bar(Brown, V(x + side * 0.11, -0.65, 0.10), V(x + side * 0.07, -0.73, 0.22), 0.018, 0.014, 6);
            }
            // The traces from the reindeer back to the sleigh, and the reins from Santa's hands to the reindeer.
            m.Bar(Dark, V(x, -0.26, -0.44), V(x * 1.2, -0.10, -0.55), 0.016, 0.016, 6);
            m.Bar(Dark, V(x > 0 ? 0.18 : -0.18, 0.22, -0.14), V(x, -0.60, -0.28), 0.013, 0.013, 6);
        }
        // The gold yoke across both reindeer's shoulders.
        m.Bar(Yellow, V(-0.36, -0.56, -0.32), V(0.36, -0.56, -0.32), 0.026, 0.026, 6);
        return m;
    }
}
