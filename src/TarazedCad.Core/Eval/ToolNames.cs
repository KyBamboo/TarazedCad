using System.Globalization;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Eval;

/// <summary>
/// A surface a feature knows it makes, and its name: a cylinder's side, a box's far end, what one line of a profile
/// sweeps out when it is revolved.
/// </summary>
/// <param name="Name">The name, without the feature's id in front.</param>
/// <param name="Flat">Whether it is flat: a flat face is only ever held against flat surfaces, a curved one against curved ones.</param>
/// <param name="Away">How far a point (world coordinates) is from it.</param>
public sealed record NamedSurface(string Name, bool Flat, Func<Vec3d, double> Away);

/// <summary>
/// Names for the faces of a feature's tool: the solid it makes before that is joined to, cut from or kept with the
/// bodies (v196). An extrude says beforehand which surface each of its faces lies on (<see cref="NameSource"/>); for
/// the other features the tool itself is looked at, each of its faces named, and the faces of the finished body that
/// lie on one of the tool's faces take that face's name.
/// </summary>
/// <remarks>
/// Worked out only when a name is asked for, and then once: a design none of whose later features picks a face or edge
/// pays nothing for it.
/// </remarks>
public sealed class ToolNames
{
    private readonly Shape? _tool;
    private readonly Func<ShapeMesh, string?[]>? _namer;
    private readonly ToolNames? _of;
    private readonly Mat4d _moved = Mat4d.Identity;
    private readonly object _once = new();
    private FaceSet? _faces;

    /// <param name="tool">The tool, in world coordinates.</param>
    /// <param name="namer">The names of the faces of its mesh, by face index; null for a face it has no name for.</param>
    public ToolNames(Shape tool, Func<ShapeMesh, string?[]> namer) { _tool = tool; _namer = namer; }
    private ToolNames(ToolNames of, Mat4d moved) { _of = of; _moved = moved; }

    /// <summary>The same names for the tool in other coordinates (a component's).</summary>
    public ToolNames Transformed(Mat4d m) => new(this, m);

    /// <summary>The tool's faces with their names.</summary>
    internal FaceSet Faces(IGeometryKernel kernel, TessellationOptions tess)
    {
        lock (_once)
        {
            if (_faces != null) return _faces;
            if (_of != null)
            {
                var from = _of.Faces(kernel, tess);
                return _faces = new FaceSet(from.Mesh.Transformed(_moved), from.Names, tess);
            }
            var mesh = kernel.Tessellate(_tool!, tess);
            return _faces = new FaceSet(mesh, _namer!(mesh), tess);
        }
    }

    // ---------------- which face of the tool a face lies on ----------------

    /// <summary>The faces of a mesh with a name each, to be asked which of them another face lies on.</summary>
    internal sealed class FaceSet
    {
        public ShapeMesh Mesh { get; }
        public string?[] Names { get; }
        private readonly List<(Vec3d A, Vec3d B, Vec3d C)>[] _triangles;
        private readonly Box3d[] _boxes;
        private readonly SurfaceKey?[] _keys;
        /// <summary>How far a point on one mesh of a curved surface may be from another mesh of it.</summary>
        private readonly double _sag;

        public FaceSet(ShapeMesh mesh, string?[] names, TessellationOptions tess)
        {
            Mesh = mesh; Names = names;
            _triangles = Triangles(mesh);
            double size = Math.Max(1.0, mesh.Bounds().Diagonal);
            _keys = Enumerable.Range(0, mesh.Faces.Count).Select(f => TopoNames.KeyOf(mesh, f, size)).ToArray();
            _boxes = _triangles.Select(list => { var b = Box3d.Empty; foreach (var (a, c, d) in list) { b.Add(a); b.Add(c); b.Add(d); } return b; }).ToArray();
            _sag = Sag(tess, size);
        }

        /// <summary>
        /// The name of the face that a face lies on, null for none: on the same surface as its record has it (the nearest
        /// of several), and for a curved face whose record differs or has none, the one it lies on by its triangles.
        /// </summary>
        public string? On(SurfaceKey? key, IReadOnlyList<Vec3d> samples, double tol)
        {
            if (samples.Count == 0) return null;
            string? Nearest(Func<int, bool> asked, double within)
            {
                int best = -1; double least = within;
                for (int g = 0; g < Names.Length; g++)
                {
                    if (Names[g] == null || !asked(g)) continue;
                    double most = 0;
                    foreach (var p in samples)
                    {
                        most = Math.Max(most, Away(g, p, least));
                        if (most >= least) break;
                    }
                    if (most < least) { least = most; best = g; }
                }
                return best >= 0 ? Names[best] : null;
            }
            if (key is { } k)
            {
                // (Not held to a distance: a face a join has grown past the tool's own is still on its surface.)
                var same = Enumerable.Range(0, Names.Length).Where(g => Names[g] != null && _keys[g] is { } o && k.Same(o, tol)).ToList();
                if (same.Select(g => Names[g]).Distinct().Count() == 1) return Names[same[0]];
                if (same.Count > 1) return Nearest(same.Contains, double.MaxValue);
                if (k.Kind == SurfaceKind.Plane) return null;
            }
            return Nearest(g => _keys[g] is not { Kind: SurfaceKind.Plane }, _sag);
        }

        /// <summary>The distance from a point to face g; anything not less than <paramref name="within"/> where it is no nearer than that.</summary>
        private double Away(int g, Vec3d p, double within)
        {
            var b = _boxes[g];
            if (b.IsEmpty) return double.MaxValue;
            var q = new Vec3d(Math.Clamp(p.X, b.Min.X, b.Max.X), Math.Clamp(p.Y, b.Min.Y, b.Max.Y), Math.Clamp(p.Z, b.Min.Z, b.Max.Z));
            double box = Vec3d.Distance(p, q);
            if (box >= within) return box;
            double best = double.MaxValue;
            foreach (var (a, c, d) in _triangles[g]) best = Math.Min(best, Vec3d.Distance(p, ProximitySet.OnTriangle(p, a, c, d)));
            return best;
        }
    }

    internal static double Sag(TessellationOptions tess, double size) =>
        3 * (tess.Relative ? tess.LinearDeflection * size : tess.LinearDeflection) + 1e-5 * size;

    /// <summary>The triangles of each face of a mesh.</summary>
    internal static List<(Vec3d A, Vec3d B, Vec3d C)>[] Triangles(ShapeMesh mesh)
    {
        var list = new List<(Vec3d, Vec3d, Vec3d)>[mesh.Faces.Count];
        for (int f = 0; f < list.Length; f++) list[f] = new();
        for (int t = 0; t < mesh.TriangleCount; t++)
            if (mesh.TriangleFace[t] is var f and >= 0 && f < list.Length) list[f].Add(mesh.Triangle(t));
        return list;
    }

    /// <summary>A few points of a face, well inside it: the middles of its three largest triangles.</summary>
    internal static List<Vec3d> Samples(List<(Vec3d A, Vec3d B, Vec3d C)> triangles) =>
        triangles.OrderByDescending(t => Vec3d.Cross(t.B - t.A, t.C - t.A).LengthSquared).Take(3).Select(t => (t.A + t.B + t.C) / 3).ToList();

    // ---------------- naming a tool's faces ----------------

    /// <summary>Every face of the tool by one name (a ball, a ring).</summary>
    public static ToolNames Whole(string id, Shape tool, string name) =>
        new(tool, mesh => Enumerable.Repeat<string?>($"{id}:{name}", mesh.Faces.Count).ToArray());

    /// <summary>
    /// Each face of the tool by the surface it lies on, of those the feature says it makes: the one the middles of its
    /// triangles are nearest to. A flat face must lie on its surface exactly; a curved one is a mesh's sag off it.
    /// </summary>
    public static ToolNames BySurface(string id, Shape tool, IReadOnlyList<NamedSurface> surfaces) => new(tool, mesh =>
    {
        double size = Math.Max(1.0, mesh.Bounds().Diagonal);
        var triangles = Triangles(mesh);
        var names = new string?[mesh.Faces.Count];
        for (int f = 0; f < names.Length; f++)
        {
            if (triangles[f].Count == 0) continue;
            bool flat = TopoNames.KeyOf(mesh, f, size) is { Kind: SurfaceKind.Plane };
            double least = flat ? 1e-5 * size : double.MaxValue;
            foreach (var s in surfaces)
            {
                if (s.Flat != flat) continue;
                double most = 0;
                foreach (var (a, b, c) in triangles[f])
                {
                    most = Math.Max(most, s.Away((a + b + c) / 3));
                    if (!(most < least)) break;
                }
                if (most < least) { least = most; names[f] = $"{id}:{s.Name}"; }
            }
        }
        return names;
    });

    /// <summary>The plane at height <paramref name="z"/> of a frame.</summary>
    public static NamedSurface Level(string name, Frame3d f, double z) => new(name, true, p => Math.Abs(Vec3d.Dot(p - f.Origin, f.ZDir) - z));

    /// <summary>The plane square to a direction at a distance from a frame's origin.</summary>
    public static NamedSurface Side(string name, Frame3d f, Vec3d dir, double at) => new(name, true, p => Math.Abs(Vec3d.Dot(p - f.Origin, dir) - at));

    /// <summary>A surface round a frame's Z axis, its radius given at every height; how steep it is scales the distance.</summary>
    public static NamedSurface Round(string name, Frame3d f, Func<double, double> radius, double slope = 1) => new(name, false, p =>
    {
        var (r, z) = RZ(p, f.Origin, f.ZDir);
        return Math.Abs(r - radius(z)) * slope;
    });

    private static (double R, double Z) RZ(Vec3d p, Vec3d origin, Vec3d axis)
    {
        double z = Vec3d.Dot(p - origin, axis);
        return ((p - origin - axis * z).Length, z);
    }

    /// <summary>The curves round the regions of a profile, each with a name that lasts: its sketch curve's number, or
    /// (a profile not from a sketch) its place in its loop.</summary>
    public static IEnumerable<(string Id, Curve2d Curve)> CurvesOf(PlanarProfile profile)
    {
        static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
        for (int ri = 0; ri < profile.Regions.Count; ri++)
        {
            int li = 0;
            foreach (var loop in profile.Regions[ri].Holes.Prepend(profile.Regions[ri].Outer))
            {
                for (int k = 0; k < loop.Segments.Count; k++)
                    yield return (loop.CurveIds is { } ids && k < ids.Count ? N(ids[k]) : $"r{N(ri)}l{N(li)}s{N(k)}", loop.Segments[k]);
                li++;
            }
        }
    }

    /// <summary>A curve as points along it: its two ends for a line, 65 places for any other.</summary>
    private static List<Vec2d> Along(Curve2d c) => c is LineSeg2d l ? new() { l.Start, l.End } : Enumerable.Range(0, 65).Select(i => c.PointAt(i / 64.0)).ToList();

    private static double ToChain(IReadOnlyList<(double X, double Y)> chain, double x, double y)
    {
        double best = double.MaxValue;
        for (int i = 1; i < chain.Count; i++)
        {
            double ax = chain[i - 1].X, ay = chain[i - 1].Y, dx = chain[i].X - ax, dy = chain[i].Y - ay, l2 = dx * dx + dy * dy;
            double u = l2 > 0 ? Math.Clamp(((x - ax) * dx + (y - ay) * dy) / l2, 0, 1) : 0;
            double ex = ax + dx * u - x, ey = ay + dy * u - y;
            best = Math.Min(best, Math.Sqrt(ex * ex + ey * ey));
        }
        return best;
    }

    /// <summary>
    /// What a profile sweeps out turning about an axis: a surface for each of its curves, "side:&lt;profile&gt;.&lt;curve&gt;",
    /// and for a part turn its two ends, "start" (where it starts turning) and "end".
    /// </summary>
    /// <param name="turn">The angle turned, radians; its sign is the way round. A full turn has no ends.</param>
    public static List<NamedSurface> Revolved(PlanarProfile profile, Axis3d axis, double turn, string p)
    {
        var list = new List<NamedSurface>();
        var origin = axis.Origin; var dir = axis.Direction.Normalized();
        Vec3d At(Vec2d q) => profile.Plane.PointAt(q.X, q.Y);
        foreach (var (id, curve) in CurvesOf(profile))
        {
            var chain = Along(curve).Select(q => { var (r, z) = RZ(At(q), origin, dir); return (r, z); }).ToList();
            bool flat = curve is LineSeg2d && Math.Abs(chain[0].z - chain[1].z) <= 1e-9 * Math.Max(1, Math.Abs(chain[0].r - chain[1].r));
            list.Add(new NamedSurface($"side:{p}.{id}", flat, q => { var (r, z) = RZ(q, origin, dir); return ToChain(chain, r, z); }));
        }
        if (Math.Abs(turn) < MathX.TwoPi - 1e-9)
        {
            // The half plane the profile lies in: from the axis out through the profile's point farthest from it.
            var far = CurvesOf(profile).SelectMany(c => Along(c.Curve)).Select(At).OrderByDescending(q => RZ(q, origin, dir).R).First();
            var out0 = far - origin; out0 = (out0 - dir * Vec3d.Dot(out0, dir)).Normalized();
            NamedSurface End(string name, double angle)
            {
                var o = out0 * Math.Cos(angle) + Vec3d.Cross(dir, out0) * Math.Sin(angle);
                var across = Vec3d.Cross(dir, o);
                return new NamedSurface($"{name}:{p}", true, q => { var d = q - origin; double off = Math.Abs(Vec3d.Dot(d, across)), back = -Vec3d.Dot(d, o); return back > 0 ? Math.Sqrt(off * off + back * back) : off; });
            }
            list.Add(End("start", 0));
            list.Add(End("end", turn));
        }
        return list;
    }

    /// <summary>
    /// A section a sweep or loft passes through: the plane it lies in and the curves round it, world coordinates.
    /// </summary>
    public sealed record Section(string Name, PlanarProfile Profile);

    /// <summary>
    /// The names of a loft's faces, or a sweep's: its flat ends "start" and "end", and each side after the curve of a
    /// section it starts from, the first section it touches: "side:&lt;section&gt;.&lt;curve&gt;". Told by the edges of the tool:
    /// a side has an edge along the section's curve.
    /// </summary>
    /// <param name="joints">For a sweep, the places its path goes from one curve to the next (the plane there: a point, and
    /// the way the path runs) with the name of the curve that begins: the side of one path curve hands its name on to the
    /// side it meets there. Empty for a loft.</param>
    /// <param name="first">For a sweep, the name of the path's first curve.</param>
    /// <param name="end">A sweep's far end: a point on it, and the way the path runs there. Null for a loft (its last section) and a closed path.</param>
    public static ToolNames Swept(string id, Shape tool, IReadOnlyList<Section> sections, bool open,
        IReadOnlyList<(Vec3d At, Vec3d Dir, string Next)>? joints = null, string? first = null, (Vec3d At, Vec3d Dir)? end = null) => new(tool, mesh =>
    {
        double size = Math.Max(1.0, mesh.Bounds().Diagonal), tol = 1e-4 * size;
        var names = new string?[mesh.Faces.Count];
        var triangles = Triangles(mesh);
        // The flat ends first: their edges run along the same curves as the sides'.
        if (open)
            for (int f = 0; f < names.Length; f++)
            {
                if (triangles[f].Count == 0 || TopoNames.KeyOf(mesh, f, size) is not { Kind: SurfaceKind.Plane }) continue;
                bool In(Vec3d at, Vec3d dir) => triangles[f].All(t => Math.Abs(Vec3d.Dot((t.A + t.B + t.C) / 3 - at, dir)) <= 1e-5 * size);
                var a = sections[0].Profile.Plane;
                var (at, dir) = end ?? (sections[^1].Profile.Plane.Origin, sections[^1].Profile.Plane.ZDir);
                if (In(a.Origin, a.ZDir.Normalized())) names[f] = $"{id}:start";
                else if (In(at, dir.Normalized())) names[f] = $"{id}:end";
            }
        double sag = 1e-3 * size;
        var curve = new string?[names.Length]; // the section curve a side goes back to
        foreach (var s in sections)
        {
            var plane = s.Profile.Plane;
            var curves = CurvesOf(s.Profile).Select(c => (c.Id, Chain: Along(c.Curve).Select(q => (q.X, q.Y)).ToList())).ToList();
            foreach (var e in mesh.Edges)
            {
                if (e.Points.Count < 2) continue;
                // An edge in the section's plane, along one of its curves.
                var at = e.Points.Append(e.Midpoint()).Select(p => p - plane.Origin).ToList();
                if (at.Any(p => Math.Abs(Vec3d.Dot(p, plane.ZDir)) > tol)) continue;
                string? along = null; double least = sag;
                foreach (var (cid, chain) in curves)
                {
                    double most = at.Max(p => ToChain(chain, Vec3d.Dot(p, plane.XDir), Vec3d.Dot(p, plane.YDir)));
                    if (most < least) { least = most; along = cid; }
                }
                if (along == null) continue;
                foreach (int f in new[] { e.FaceA, e.FaceB })
                    if (f >= 0 && f < names.Length && names[f] == null)
                    {
                        curve[f] = $"{s.Name}{along}";
                        names[f] = $"{id}:side:{curve[f]}{(first != null ? "@" + first : "")}";
                    }
            }
        }
        // A sweep's sides along the rest of its path, from one path curve to the next.
        foreach (var (at, dir, next) in joints ?? Array.Empty<(Vec3d, Vec3d, string)>())
        {
            var added = new List<(int Face, string Curve)>();
            foreach (var e in mesh.Edges)
            {
                if (e.Points.Count < 2 || e.FaceA < 0 || e.FaceB < 0 || e.FaceA >= names.Length || e.FaceB >= names.Length) continue;
                if (e.Points.Append(e.Midpoint()).Any(p => Math.Abs(Vec3d.Dot(p - at, dir)) > tol)) continue;
                if (curve[e.FaceA] is { } a && names[e.FaceB] == null) added.Add((e.FaceB, a));
                else if (curve[e.FaceB] is { } b && names[e.FaceA] == null) added.Add((e.FaceA, b));
            }
            foreach (var (f, c) in added) { curve[f] = c; names[f] = $"{id}:side:{c}@{next}"; }
        }
        return names;
    });
}

/// <summary>
/// What Shell makes of a body: skins at given depths under (or over) its faces, each named after the face it lies
/// under, "&lt;feature&gt;:in:(&lt;face&gt;)".
/// </summary>
/// <param name="Of">The body that is hollowed.</param>
/// <param name="Depths">Each skin's name and how far it lies from the body's own.</param>
internal sealed record SkinNames(EvalBody Of, IReadOnlyList<(string Name, double Depth)> Depths);
