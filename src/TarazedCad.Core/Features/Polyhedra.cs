using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

// The shapes of the Polyhedron tool, as plain arithmetic: no kernel is used here.
//
// A shape is a list of corner points; its faces are found as the flat sides of the points' convex hull (every shape
// here is convex). From that come the measures the tool needs (how far the points and the flats are from the centre,
// the edges) and the cut-off shape for flat points. The kernel is only given the finished faces (see
// PolyhedronFeature).
//
// The table of what is offered for each count of faces is in Offered below, and in docs/REFERENCE.md.

/// <summary>
/// A solid with flat faces: corners, and each face as a loop of corners anticlockwise seen from outside. Every shape
/// of the tool is convex; the one exception is what <see cref="Polyhedra.Dented"/> makes of one (hollows sunk into
/// its points), whose faces are still flat convex outlines.
/// </summary>
public sealed class Poly
{
    public Vec3d[] Points { get; }
    public int[][] Faces { get; }
    /// <summary>Outward unit normal of each face.</summary>
    public Vec3d[] Normals { get; }
    /// <summary>The centre: the point the sizes are measured from and the points are worked from (the centre of the volume).</summary>
    public Vec3d Centre { get; }

    public Poly(Vec3d[] points, int[][] faces)
    {
        Points = points; Faces = faces;
        Normals = faces.Select(f => Newell(points, f)).ToArray();
        Centre = CentreOfVolume();
    }

    private static Vec3d Newell(Vec3d[] p, int[] f)
    {
        var n = Vec3d.Zero;
        for (int i = 0; i < f.Length; i++) { var a = p[f[i]]; var b = p[f[(i + 1) % f.Length]]; n += Vec3d.Cross(a, b); }
        return n.Normalized();
    }

    /// <summary>Volume, by cones from the origin to each face's triangles.</summary>
    public double Volume
    {
        get
        {
            double v = 0;
            foreach (var f in Faces)
                for (int i = 1; i + 1 < f.Length; i++) v += Vec3d.Dot(Points[f[0]], Vec3d.Cross(Points[f[i]], Points[f[i + 1]])) / 6;
            return v;
        }
    }

    private Vec3d CentreOfVolume()
    {
        double v = 0; var c = Vec3d.Zero;
        foreach (var f in Faces)
            for (int i = 1; i + 1 < f.Length; i++)
            {
                Vec3d a = Points[f[0]], b = Points[f[i]], d = Points[f[i + 1]];
                double t = Vec3d.Dot(a, Vec3d.Cross(b, d)) / 6;
                v += t; c += (a + b + d) * (t / 4);
            }
        return Math.Abs(v) > 1e-300 ? c / v : Vec3d.Zero;
    }

    /// <summary>Distance from the centre to the plane of face i.</summary>
    public double FlatDistance(int i) => Vec3d.Dot(Normals[i], Points[Faces[i][0]] - Centre);
    /// <summary>The furthest corner's distance from the centre.</summary>
    public double FurthestPoint => Points.Max(p => (p - Centre).Length);
    /// <summary>The nearest face's distance from the centre.</summary>
    public double NearestFlat => Enumerable.Range(0, Faces.Length).Min(FlatDistance);
    /// <summary>True when every face is the same distance from the centre (a ball inside touches them all).</summary>
    public bool FlatsAlike { get { double d = NearestFlat; return Enumerable.Range(0, Faces.Length).All(i => Math.Abs(FlatDistance(i) - d) < 1e-9 * Math.Max(1, d)); } }

    /// <summary>Each edge once, as a pair of corners.</summary>
    public List<(int A, int B)> Edges()
    {
        var seen = new HashSet<(int, int)>(); var list = new List<(int, int)>();
        foreach (var f in Faces)
            for (int i = 0; i < f.Length; i++)
            {
                int a = f[i], b = f[(i + 1) % f.Length];
                var k = a < b ? (a, b) : (b, a);
                if (seen.Add(k)) list.Add(k);
            }
        return list;
    }

    public double ShortestEdge => Edges().Min(e => (Points[e.A] - Points[e.B]).Length);
    public bool EdgesAlike { get { var l = Edges().Select(e => (Points[e.A] - Points[e.B]).Length).ToList(); return l.Max() - l.Min() < 1e-9 * Math.Max(1, l.Max()); } }

    /// <summary>The corners joined to corner v by an edge.</summary>
    public List<int> Neighbours(int v)
    {
        var n = new List<int>();
        foreach (var f in Faces)
            for (int i = 0; i < f.Length; i++)
                if (f[i] == v) { int a = f[(i + 1) % f.Length], b = f[(i + f.Length - 1) % f.Length]; if (!n.Contains(a)) n.Add(a); if (!n.Contains(b)) n.Add(b); }
        return n;
    }

    /// <summary>The same shape with every point put through a map (one that keeps flat faces flat and does not turn it inside out).</summary>
    public Poly Mapped(Func<Vec3d, Vec3d> map) => new(Points.Select(map).ToArray(), Faces);

    /// <summary>Area of face i and the middle of its area.</summary>
    public (double Area, Vec3d Middle) FaceMiddle(int i)
    {
        var f = Faces[i]; double area = 0; var m = Vec3d.Zero;
        for (int k = 1; k + 1 < f.Length; k++)
        {
            Vec3d a = Points[f[0]], b = Points[f[k]], c = Points[f[k + 1]];
            double t = Vec3d.Cross(b - a, c - a).Length / 2;
            area += t; m += (a + b + c) * (t / 3);
        }
        return (area, area > 0 ? m / area : Points[f[0]]);
    }
}

public static class Polyhedra
{
    public const int FewestFaces = 4, MostFaces = 30;

    // ---- what is offered ----

    public const string Pyramid = "Pyramid", Prism = "Prism", Bipyramid = "Bipyramid", Trapezohedron = "Trapezohedron", Antiprism = "Antiprism";

    /// <summary>The named solids, by their count of faces. The first of a count is that count's usual shape.</summary>
    private static readonly (int Faces, string Name)[] Named =
    {
        (4, "Tetrahedron"), (6, "Cube"), (8, "Octahedron"), (8, "Truncated Tetrahedron"),
        (12, "Dodecahedron"), (12, "Rhombic Dodecahedron"),
        (14, "Truncated Octahedron"), (14, "Cuboctahedron"), (14, "Truncated Cube"),
        (20, "Icosahedron"), (24, "Deltoidal Icositetrahedron"), (24, "Tetrakis Cube"),
        (26, "Rhombicuboctahedron"), (30, "Rhombic Triacontahedron"),
    };

    /// <summary>The counts whose usual shape is a named solid with all faces alike (the die of that count).</summary>
    private static readonly HashSet<int> NamedFirst = new() { 4, 6, 8, 12, 20, 24, 30 };

    /// <summary>
    /// The shapes offered for a count of faces, the usual one first. Every count from 4 to 30 has at least a pyramid;
    /// from 5 a prism; even counts from 6 a bipyramid and a trapezohedron (the shape of a ten-sided die); even counts
    /// from 8 an antiprism. The usual shape is the named solid whose faces are all alike where there is one (4, 6, 8,
    /// 12, 20, 24, 30), else the trapezohedron for an even count and the pyramid for an odd one.
    /// </summary>
    public static IReadOnlyList<string> Offered(int faces)
    {
        var list = new List<string>();
        if (faces < FewestFaces || faces > MostFaces) return list;
        var named = Named.Where(n => n.Faces == faces).Select(n => n.Name).ToList();
        if (NamedFirst.Contains(faces)) list.AddRange(named);
        if (faces % 2 == 0 && faces >= 6) list.Add(Trapezohedron);
        if (!NamedFirst.Contains(faces)) { if (faces % 2 == 1) list.Add(Pyramid); list.AddRange(named); }
        if (faces % 2 == 0 && faces >= 6) list.Add(Bipyramid);
        if (faces % 2 == 0 && faces >= 8) list.Add(Antiprism);
        if (faces >= 5) list.Add(Prism);
        if (!list.Contains(Pyramid)) list.Add(Pyramid);
        return list;
    }

    // ---- the shape leads (the dialog) ----
    // In the dialog the Shape is chosen on its own and Faces goes through the counts that shape has. The five
    // regular solids are one entry there, "Regular Solid", whose counts are 4, 6, 8, 12 and 20: one shape of dice
    // that Faces steps through. What is kept in a design is still the solid's own name ("Cube") and its count.

    public const string RegularSolid = "Regular Solid";
    private static readonly (int Faces, string Name)[] Regular = { (4, "Tetrahedron"), (6, "Cube"), (8, "Octahedron"), (12, "Dodecahedron"), (20, "Icosahedron") };

    /// <summary>Everything the dialog's Shape list holds, whatever the count: Regular Solid, the five families, then the other named solids.</summary>
    public static IReadOnlyList<string> Shapes { get; } = new[] { RegularSolid, Pyramid, Prism, Bipyramid, Trapezohedron, Antiprism }
        .Concat(Named.Where(n => Regular.All(r => r.Name != n.Name)).Select(n => n.Name)).ToList();

    /// <summary>The regular solid with this many faces, or null.</summary>
    public static string? RegularOf(int faces) => Regular.Where(r => r.Faces == faces).Select(r => r.Name).FirstOrDefault();

    /// <summary>What the Shape list shows for a shape as kept: Regular Solid for the five regular ones, else the shape itself.</summary>
    public static string Listed(string shape) => Regular.Any(r => r.Name == shape) ? RegularSolid : shape;

    /// <summary>The shape as kept, for an entry of the Shape list at a count it has: the regular solid of that count, else the entry itself.</summary>
    public static string Kept(string listed, int faces) => listed == RegularSolid ? RegularOf(faces) ?? listed : listed;

    /// <summary>The counts of faces an entry of the Shape list has, smallest first (one count for a named solid; none for a name not in the list).</summary>
    public static IReadOnlyList<int> CountsOf(string listed) =>
        listed == RegularSolid ? Regular.Select(r => r.Faces).ToList()
        : Enumerable.Range(FewestFaces, MostFaces - FewestFaces + 1).Where(n => Offered(n).Contains(listed)).ToList();

    /// <summary>The count nearest to the one wanted, of those a shape has; of two equally near, the larger.</summary>
    public static int Nearest(IReadOnlyList<int> counts, int wanted)
    {
        int best = counts[0];
        foreach (int c in counts) if (Math.Abs(c - wanted) <= Math.Abs(best - wanted)) best = c;
        return best;
    }

    /// <summary>The counts in words, for the dialog's note: "5 to 30", "6, 8, 10 … 30", "4, 6, 8, 12 or 20".</summary>
    public static string CountsInWords(IReadOnlyList<int> counts)
    {
        if (counts.Count == 1) return counts[0].ToString();
        int step = counts[1] - counts[0];
        bool even = Enumerable.Range(1, counts.Count - 1).All(i => counts[i] - counts[i - 1] == step);
        if (even && step == 1) return $"{counts[0]} to {counts[^1]}";
        if (even && counts.Count > 4) return $"{counts[0]}, {counts[1]}, {counts[2]} … {counts[^1]}";
        return string.Join(", ", counts.Take(counts.Count - 1)) + " or " + counts[^1];
    }

    /// <summary>True for the shapes that have an axis and can be stretched along it.</summary>
    public static bool HasAxis(string shape) => shape is Pyramid or Prism or Bipyramid or Trapezohedron or Antiprism;

    /// <summary>What a shape is called with its count, for names and notes: "Pentagonal Trapezohedron", "Cube".</summary>
    public static string FullName(int faces, string shape) => shape switch
    {
        Pyramid => $"{Sided(faces - 1)} Pyramid",
        Prism => $"{Sided(faces - 2)} Prism",
        Bipyramid => $"{Sided(faces / 2)} Bipyramid",
        Trapezohedron => $"{Sided(faces / 2)} Trapezohedron",
        Antiprism => $"{Sided((faces - 2) / 2)} Antiprism",
        _ => shape,
    };

    private static string Sided(int n) => n switch
    {
        3 => "Triangular", 4 => "Square", 5 => "Pentagonal", 6 => "Hexagonal", 8 => "Octagonal", _ => $"{n}-Sided",
    };

    // ---- the shapes ----

    /// <summary>
    /// The shape at no particular size: centre at the origin, its axis (if it has one) along Z. Stretch draws a shape
    /// with an axis out along it (1 is the usual proportion). Throws ArgumentException for a shape not offered.
    /// </summary>
    public static Poly Make(int faces, string shape, double stretch = 1)
    {
        if (!Offered(faces).Contains(shape)) throw new ArgumentException($"There is no {shape} of {faces} faces.");
        var poly = Hull(PointsOf(faces, shape));
        if (HasAxis(shape) && Math.Abs(stretch - 1) > 1e-12) poly = poly.Mapped(p => new Vec3d(p.X, p.Y, p.Z * stretch));
        var c = poly.Centre;
        return c.Length > 1e-12 ? poly.Mapped(p => p - c) : poly;
    }

    private static readonly double Phi = (1 + Math.Sqrt(5)) / 2;

    private static List<Vec3d> PointsOf(int faces, string shape)
    {
        switch (shape)
        {
            case "Tetrahedron": return new() { new(1, 1, 1), new(1, -1, -1), new(-1, 1, -1), new(-1, -1, 1) };
            case "Cube": return Signs(1, 1, 1);
            case "Octahedron": return Turned(Signs(1, 0, 0));
            case "Truncated Tetrahedron": return Turned(Signs(1, 1, 3)).Where(p => p.X * p.Y * p.Z > 0).ToList();
            case "Dodecahedron": return DodecahedronPoints();
            case "Icosahedron": return Turned(Signs(1, 0, Phi));
            case "Cuboctahedron": return Turned(Signs(1, 1, 0));
            case "Truncated Octahedron": return Every(Signs(0, 1, 2));
            case "Truncated Cube": return Turned(Signs(Math.Sqrt(2) - 1, 1, 1));
            case "Rhombicuboctahedron": return Turned(Signs(1, 1, 1 + Math.Sqrt(2)));
            // The next four are each the other shape "turned inside out": a corner for every face of it, at one over
            // the face's distance along the face's normal (faces become corners and corners faces).
            case "Rhombic Dodecahedron": return Dual(Hull(Turned(Signs(1, 1, 0))));
            case "Tetrakis Cube": return Dual(Hull(Every(Signs(0, 1, 2))));
            case "Deltoidal Icositetrahedron": return Dual(Hull(Turned(Signs(1, 1, 1 + Math.Sqrt(2)))));
            case "Rhombic Triacontahedron": return DodecahedronPoints().Concat(Turned(Signs(1, 0, Phi))).ToList();
            case Pyramid:
                {
                    int n = faces - 1; var p = Ring(n, 0, 0); p.Add(new Vec3d(0, 0, UsualHeight(n))); return p;
                }
            case Bipyramid:
                {
                    int n = faces / 2; var p = Ring(n, 0, 0); double h = UsualHeight(n); p.Add(new Vec3d(0, 0, h)); p.Add(new Vec3d(0, 0, -h)); return p;
                }
            case Prism:
                {
                    int n = faces - 2; double h = Math.Sin(Math.PI / n); // half the side's length: the sides are squares
                    return Ring(n, h, 0).Concat(Ring(n, -h, 0)).ToList();
                }
            case Antiprism: return AntiprismPoints((faces - 2) / 2);
            case Trapezohedron: return TrapezohedronPoints(faces / 2);
        }
        throw new ArgumentException($"Unknown shape '{shape}'.");
    }

    /// <summary>The height of a pyramid of the usual proportion on a base whose corners are 1 from its middle: all edges equal where that can be (3, 4 and 5 sides), else as high as the base's corners are far out.</summary>
    private static double UsualHeight(int n)
    {
        double side = 2 * Math.Sin(Math.PI / n);
        return n <= 5 ? Math.Sqrt(side * side - 1) : 1;
    }

    private static List<Vec3d> Ring(int n, double z, double turn)
    {
        var p = new List<Vec3d>();
        for (int i = 0; i < n; i++) { double a = 2 * Math.PI * i / n + turn; p.Add(new Vec3d(Math.Cos(a), Math.Sin(a), z)); }
        return p;
    }

    /// <summary>The antiprism with all edges equal: two rings of n, one turned half a step.</summary>
    private static List<Vec3d> AntiprismPoints(int n)
    {
        double side = 2 * Math.Sin(Math.PI / n), across = 2 * Math.Sin(Math.PI / (2 * n));
        double h = Math.Sqrt(side * side - across * across) / 2;
        return Ring(n, h, 0).Concat(Ring(n, -h, Math.PI / n)).ToList();
    }

    /// <summary>
    /// The trapezohedron (the shape of a ten-sided die: n kites round each of two poles) of the usual proportion:
    /// every point the same distance from the centre. For three sides that is the cube. A pole is at height 1; the
    /// 2n points of the zigzag belt are at heights ±z with z = (1 − c)/(1 + c), c = cos(π/n), which is what makes each
    /// kite flat, and as far out as puts them on the ball through the poles.
    /// </summary>
    private static List<Vec3d> TrapezohedronPoints(int n)
    {
        double c = Math.Cos(Math.PI / n), z = (1 - c) / (1 + c), r = Math.Sqrt(1 - z * z);
        var p = new List<Vec3d> { new(0, 0, 1), new(0, 0, -1) };
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * i / n, b = a + Math.PI / n;
            p.Add(new Vec3d(r * Math.Cos(a), r * Math.Sin(a), z));
            p.Add(new Vec3d(r * Math.Cos(b), r * Math.Sin(b), -z));
        }
        return p;
    }

    private static List<Vec3d> DodecahedronPoints() => Signs(1, 1, 1).Concat(Turned(Signs(0, 1 / Phi, Phi))).ToList();

    /// <summary>(±x, ±y, ±z), each different point once.</summary>
    private static List<Vec3d> Signs(double x, double y, double z)
    {
        var p = new List<Vec3d>();
        foreach (int sx in new[] { 1, -1 }) foreach (int sy in new[] { 1, -1 }) foreach (int sz in new[] { 1, -1 })
        {
            var q = new Vec3d(sx * x, sy * y, sz * z);
            if (!p.Any(o => (o - q).Length < 1e-12)) p.Add(q);
        }
        return p;
    }

    /// <summary>The points with their coordinates moved round: (x,y,z), (y,z,x), (z,x,y).</summary>
    private static List<Vec3d> Turned(List<Vec3d> pts) => Distinct(pts.SelectMany(p => new[] { p, new Vec3d(p.Y, p.Z, p.X), new Vec3d(p.Z, p.X, p.Y) }));
    /// <summary>The points with their coordinates in every order.</summary>
    private static List<Vec3d> Every(List<Vec3d> pts) => Distinct(pts.SelectMany(p => new[] { p, new Vec3d(p.Y, p.Z, p.X), new Vec3d(p.Z, p.X, p.Y), new Vec3d(p.X, p.Z, p.Y), new Vec3d(p.Y, p.X, p.Z), new Vec3d(p.Z, p.Y, p.X) }));

    private static List<Vec3d> Distinct(IEnumerable<Vec3d> pts)
    {
        var p = new List<Vec3d>();
        foreach (var q in pts) if (!p.Any(o => (o - q).Length < 1e-12)) p.Add(q);
        return p;
    }

    /// <summary>A corner for every face of the shape: along the face's normal, at one over its distance from the centre.</summary>
    private static List<Vec3d> Dual(Poly p)
    {
        var c = p.Centre;
        return Enumerable.Range(0, p.Faces.Length).Select(i => p.Normals[i] / p.FlatDistance(i)).ToList();
    }

    // ---- the hull ----

    /// <summary>
    /// The flat sides of the points' convex hull. For every pair of points the plane through them is turned about
    /// their line until no point is outside it; if that plane has all the points on one side the pair is an edge and
    /// the plane a face. Points within a thousand-millionth of a face's plane (for a shape about 1 across) are its
    /// corners.
    /// </summary>
    public static Poly Hull(IReadOnlyList<Vec3d> given)
    {
        var pts = Distinct(given).ToArray();
        int n = pts.Length;
        if (n < 4) throw new ArgumentException("A solid needs at least four points.");
        double scale = Math.Max(1e-12, pts.Max(p => p.Length));
        double eps = 1e-9 * scale;
        var faces = new List<int[]>(); var keys = new HashSet<string>();
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                var axis = pts[j] - pts[i];
                foreach (int side in new[] { 1, -1 })
                {
                    // Turn the plane about the line i-j: start from any point off the line, and move to each point
                    // found outside (on the side being turned towards).
                    int k = -1; var normal = Vec3d.Zero;
                    for (int m = 0; m < n; m++)
                    {
                        if (m == i || m == j) continue;
                        if (k < 0)
                        {
                            var c = Vec3d.Cross(axis, pts[m] - pts[i]) * side;
                            if (c.Length < 1e-12 * scale * scale) continue;
                            k = m; normal = c.Normalized(); continue;
                        }
                        if (Vec3d.Dot(normal, pts[m] - pts[i]) > eps)
                        {
                            var c = Vec3d.Cross(axis, pts[m] - pts[i]) * side;
                            if (c.Length < 1e-12 * scale * scale) continue;
                            k = m; normal = c.Normalized();
                        }
                    }
                    if (k < 0) continue;
                    // A face only if nothing is outside it (the turning can come full circle when i-j is no edge).
                    bool face = true; var on = new List<int>();
                    for (int m = 0; m < n && face; m++)
                    {
                        double d = Vec3d.Dot(normal, pts[m] - pts[i]);
                        if (d > eps) face = false; else if (d > -eps) on.Add(m);
                    }
                    if (!face || on.Count < 3) continue;
                    on.Sort();
                    if (!keys.Add(string.Join(",", on))) continue;
                    faces.Add(Loop(pts, on, normal));
                }
            }
        if (faces.Count < 4) throw new ArgumentException("The points do not make a solid.");
        // Corners that are on no face (inside the hull) are left out.
        var used = faces.SelectMany(f => f).Distinct().OrderBy(x => x).ToList();
        if (used.Count != n)
        {
            var renumber = new Dictionary<int, int>();
            for (int i = 0; i < used.Count; i++) renumber[used[i]] = i;
            return new Poly(used.Select(u => pts[u]).ToArray(), faces.Select(f => f.Select(v => renumber[v]).ToArray()).ToArray());
        }
        return new Poly(pts, faces.ToArray());
    }

    /// <summary>The corners of one face put in order round it, anticlockwise seen from outside.</summary>
    private static int[] Loop(Vec3d[] pts, List<int> on, Vec3d normal)
    {
        var mid = Vec3d.Zero; foreach (int v in on) mid += pts[v]; mid /= on.Count;
        var x = (pts[on[0]] - mid).Normalized(); var y = Vec3d.Cross(normal, x);
        var ordered = on.OrderBy(v => Math.Atan2(Vec3d.Dot(pts[v] - mid, y), Vec3d.Dot(pts[v] - mid, x))).ToList();
        return ordered.ToArray();
    }

    // ---- flat points ----

    /// <summary>How far along each edge from corner v a plane square to the line from the centre, a depth in from the corner, crosses it.</summary>
    private static IEnumerable<(int To, double Along, double Length)> Crossings(Poly p, int v, double depth)
    {
        var axis = (p.Centre - p.Points[v]).Normalized();
        foreach (int w in p.Neighbours(v))
        {
            var e = p.Points[w] - p.Points[v]; double len = e.Length;
            double cos = Vec3d.Dot(axis, e) / len;
            yield return (w, cos > 1e-12 ? depth / cos : double.PositiveInfinity, len);
        }
    }

    /// <summary>The deepest cut that Flattened takes: where the cuts of two neighbouring points would meet in the middle of an edge.</summary>
    public static double DeepestFlat(Poly p)
    {
        double most = double.PositiveInfinity;
        for (int v = 0; v < p.Points.Length; v++)
            foreach (var c in Crossings(p, v, 1)) most = Math.Min(most, 0.5 * c.Length / c.Along);
        return most;
    }

    /// <summary>
    /// The shape with every point cut off flat: by a plane square to the line from the centre to the point, a depth
    /// in from the point along that line. Null if the depth is not positive or the cuts would pass the middle of an
    /// edge (see <see cref="DeepestFlat"/>).
    /// </summary>
    public static Poly? Flattened(Poly p, double depth)
    {
        if (!(depth > 0) || depth > DeepestFlat(p) * (1 + 1e-9)) return null;
        var pts = new List<Vec3d>();
        for (int v = 0; v < p.Points.Length; v++)
            foreach (var c in Crossings(p, v, depth))
                pts.Add(p.Points[v] + (p.Points[c.To] - p.Points[v]) * Math.Min(0.5, c.Along / c.Length));
        return Hull(pts);
    }

    // ---- flat points going inward (Flat In) ----
    //
    // Each point is cut off flat as above, and a hollow with flat sides is sunk into the cut: a pyramid upside down,
    // its mouth the cut's outline (a triangle where three faces meet at the point, four- or five-sided where more
    // do), its tip a depth below the cut on the line from the point to the centre. The body is no longer convex, but
    // every face of it is still a flat convex outline, so it is still a Poly, and still only arithmetic.

    /// <summary>The deepest cut Flat In takes: a little short of where the cuts of neighbouring points meet (there the hollows would touch at a corner).</summary>
    public static double DeepestCutForDents(Poly p) => 0.95 * DeepestFlat(p);

    /// <summary>The hollow at corner v as points: its mouth (where the cut crosses the corner's edges, in no order) and its tip.</summary>
    private static (List<Vec3d> Mouth, Vec3d Tip, Vec3d Out) Dent(Poly p, int v, double cut, double depth)
    {
        var outward = (p.Points[v] - p.Centre).Normalized();
        var mouth = new List<Vec3d>();
        foreach (var c in Crossings(p, v, cut)) mouth.Add(p.Points[v] + (p.Points[c.To] - p.Points[v]) * (c.Along / c.Length));
        return (mouth, p.Points[v] - outward * (cut + depth), outward);
    }

    /// <summary>
    /// True if the hollows of all the points, this deep, keep clear of each other and stop short of the centre.
    /// (A hollow cannot break out through a face: its tip is on the line from its point to the centre, which is
    /// inside the shape all the way.) Two hollows are clear of each other if a flat sheet can be put between them:
    /// tried with every sheet along a side of either and every sheet along an edge of each.
    /// </summary>
    private static bool DentsFit(Poly p, double cut, double depth)
    {
        int n = p.Points.Length;
        var dents = new (Vec3d[] Points, List<Vec3d> Normals, List<Vec3d> Edges, Vec3d Middle, double Radius)[n];
        for (int v = 0; v < n; v++)
        {
            if (cut + depth >= 0.98 * (p.Points[v] - p.Centre).Length) return false;
            var (mouth, tip, outward) = Dent(p, v, cut, depth);
            // The mouth's corners in order round the line to the centre.
            var mid = Vec3d.Zero; foreach (var q in mouth) mid += q; mid /= mouth.Count;
            var x = (mouth[0] - mid).Normalized(); var y = Vec3d.Cross(outward, x);
            mouth = mouth.OrderBy(q => Math.Atan2(Vec3d.Dot(q - mid, y), Vec3d.Dot(q - mid, x))).ToList();
            var normals = new List<Vec3d> { outward }; var edges = new List<Vec3d>();
            for (int i = 0; i < mouth.Count; i++)
            {
                Vec3d a = mouth[i], b = mouth[(i + 1) % mouth.Count];
                normals.Add(Vec3d.Cross(b - a, tip - a).Normalized());
                edges.Add((b - a).Normalized()); edges.Add((tip - a).Normalized());
            }
            var pts = mouth.Append(tip).ToArray();
            var c = Vec3d.Zero; foreach (var q in pts) c += q; c /= pts.Length;
            dents[v] = (pts, normals, edges, c, pts.Max(q => (q - c).Length));
        }
        double tiny = 1e-9 * p.FurthestPoint;
        bool Parted(Vec3d[] a, Vec3d[] b, Vec3d axis)
        {
            if (axis.Length < 1e-12) return false;
            double aLo = double.PositiveInfinity, aHi = double.NegativeInfinity, bLo = aLo, bHi = aHi;
            foreach (var q in a) { double d = Vec3d.Dot(axis, q); aLo = Math.Min(aLo, d); aHi = Math.Max(aHi, d); }
            foreach (var q in b) { double d = Vec3d.Dot(axis, q); bLo = Math.Min(bLo, d); bHi = Math.Max(bHi, d); }
            return aHi < bLo - tiny || bHi < aLo - tiny;
        }
        for (int v = 0; v < n; v++)
            for (int w = v + 1; w < n; w++)
            {
                var a = dents[v]; var b = dents[w];
                if ((a.Middle - b.Middle).Length > a.Radius + b.Radius + tiny) continue; // far apart
                bool parted = a.Normals.Any(ax => Parted(a.Points, b.Points, ax)) || b.Normals.Any(ax => Parted(a.Points, b.Points, ax));
                for (int i = 0; i < a.Edges.Count && !parted; i++)
                    for (int j = 0; j < b.Edges.Count && !parted; j++)
                        parted = Parted(a.Points, b.Points, Vec3d.Cross(a.Edges[i], b.Edges[j]).Normalized());
                if (!parted) return false;
            }
        return true;
    }

    /// <summary>The deepest hollows Flat In takes at this cut: nine tenths of the depth at which two hollows would touch or one would reach the centre.</summary>
    public static double DeepestDent(Poly p, double cut)
    {
        if (!(cut > 0) || cut > DeepestFlat(p)) return 0;
        double hi = p.Points.Min(q => (q - p.Centre).Length) - cut;
        if (!(hi > 0)) return 0;
        if (DentsFit(p, cut, hi)) return 0.9 * hi;
        double lo = 0;
        for (int i = 0; i < 50; i++) { double mid = (lo + hi) / 2; if (DentsFit(p, cut, mid)) lo = mid; else hi = mid; }
        return 0.9 * lo;
    }

    /// <summary>
    /// The shape with every point cut off flat and a hollow with flat sides sunk into each cut (see above). Null if
    /// the cut or the depth is more than the shape takes (<see cref="DeepestCutForDents"/>, <see cref="DeepestDent"/>).
    /// </summary>
    public static Poly? Dented(Poly p, double cut, double depth)
    {
        if (!(cut > 0) || !(depth > 0) || cut > DeepestCutForDents(p) * (1 + 1e-9) || depth > DeepestDent(p, cut) * (1 + 1e-9)) return null;
        var flat = Flattened(p, cut);
        if (flat == null) return null;
        double near = 1e-9 * Math.Max(1, p.FurthestPoint);
        var points = flat.Points.ToList(); var faces = new List<int[]>();
        var taken = new bool[flat.Faces.Length];
        for (int v = 0; v < p.Points.Length; v++)
        {
            var (_, tip, outward) = Dent(p, v, cut, depth);
            // The cut of this point among the flat shape's faces: the one square to the line from the centre, at the cut's level.
            var level = p.Points[v] - outward * cut;
            int at = -1;
            for (int f = 0; f < flat.Faces.Length && at < 0; f++)
                if (!taken[f] && Vec3d.Dot(flat.Normals[f], outward) > 1 - 1e-9 && Math.Abs(Vec3d.Dot(outward, flat.Points[flat.Faces[f][0]] - level)) < near) at = f;
            if (at < 0) return null;
            taken[at] = true;
            // In place of the cut: a triangle from each side of its outline down to the tip. (The outline runs
            // anticlockwise seen from outside; so does each triangle, seen from inside the hollow.)
            int tipAt = points.Count; points.Add(tip);
            var loop = flat.Faces[at];
            for (int i = 0; i < loop.Length; i++) faces.Add(new[] { loop[i], loop[(i + 1) % loop.Length], tipAt });
        }
        for (int f = 0; f < flat.Faces.Length; f++) if (!taken[f]) faces.Add(flat.Faces[f]);
        return new Poly(points.ToArray(), faces.ToArray());
    }
}
