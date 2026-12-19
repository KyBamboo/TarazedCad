using System.Runtime.CompilerServices;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;
using TarazedCad.Rendering;

namespace TarazedCad.Core.RenderBridge;

/// <summary>
/// Paint on single faces of a body: finds the painted faces again on a tessellation of the body and says what each is
/// painted with. The 3D view, the tracer's scene and the exports all ask here, so they agree.
/// </summary>
/// <remarks>
/// <para><b>Where paint comes from.</b> The user's paint is kept with the body's settings
/// (<see cref="BodyMeta.FacePaint"/>). A feature may also paint faces of the body it makes
/// (<see cref="EvalBody.FacePaint"/>: the Polyhedron's Points' Appearance); the user's paint goes over it.</para>
/// <para><b>The rule for finding a painted face again</b> (the body is worked out anew after every change, and its
/// faces are renumbered):</para>
/// <list type="number">
/// <item>Where it was. Every face that lies on the same surface as the painted face (the same plane, the same
/// cylinder, ball, cone or ring; for other surfaces, the same kind) and still covers one of the points remembered on
/// it (up to twelve, spread over it) is painted. So the paint stays through a hole made in the face, a round on one of its edges, and a cut that
/// leaves the face in two parts (both parts are painted).</item>
/// <item>Moved along with the body. If no face is found where it was (the body was made larger, longer, or moved),
/// the face of the same kind at the same place in the body's box takes the paint: the remembered centre and each
/// face's centre are measured as fractions of the box, and they must agree within a twentieth of the box; a flat
/// face must also still face the same way.</item>
/// <item>Otherwise the paint is not shown. It is kept, and comes back if the face does (an undo, the timeline rolled
/// forward again); <see cref="Painted.Lost"/> counts such paint so the Appearance section can list and remove it.</item>
/// </list>
/// A body turned round after it was painted (a Move with a rotation) loses its paint by this rule.
/// </remarks>
public static class FaceAppearance
{
    /// <summary>
    /// The plain colours offered by name (the Appearance section's swatches, and wherever a paint is picked from a
    /// list). The first two are the blue and the orange of the picture sheets.
    /// </summary>
    public static readonly (string Name, string Hex)[] Colours =
    {
        ("Sheet Blue", "#9EBDE6"), ("Sheet Orange", "#FAA84D"), ("White", "#F2F2F2"), ("Light Grey", "#BDBDBD"), ("Dark Grey", "#4A4A4A"), ("Black", "#1A1A1A"),
        ("Red", "#D8342B"), ("Yellow", "#F2C230"), ("Green", "#3E9B4F"), ("Blue", "#2F6FD0"),
    };

    /// <summary>
    /// A paint written as one text: a colour as #RRGGBB or by its name in <see cref="Colours"/>, or a library
    /// material's name. Null for an empty text or "None"; an <see cref="ArgumentException"/> for anything else.
    /// </summary>
    public static (string? Material, ColorRgba? Color)? Parse(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0 || t.Equals("None", StringComparison.OrdinalIgnoreCase)) return null;
        var named = Colours.FirstOrDefault(c => c.Name.Equals(t, StringComparison.OrdinalIgnoreCase));
        if (named.Hex != null) return (null, ColorRgba.FromHex(named.Hex.TrimStart('#')));
        var hex = t.TrimStart('#');
        if ((t.StartsWith('#') || hex.Length == 6) && hex.Length == 6 && hex.All(Uri.IsHexDigit)) return (null, ColorRgba.FromHex(hex));
        var m = MaterialLibrary.All.FirstOrDefault(x => x.Name.Equals(t, StringComparison.OrdinalIgnoreCase));
        if (m != null) return (m.Name, null);
        throw new ArgumentException($"'{t}' is neither a colour (#RRGGBB, or {string.Join(", ", Colours.Select(c => c.Name))}) nor a material of the library.");
    }

    /// <summary>Faces painted alike: the material they are drawn with and their numbers in the tessellation.</summary>
    /// <param name="Label">The paint as people read it ("Gold", "#FAA84D").</param>
    /// <param name="User">True for the user's paint (it can be removed in the Appearance section); false for a feature's.</param>
    public sealed record Group(string Label, PbrMaterial Material, int[] Faces, string? MaterialName, ColorRgba? Color, bool User);

    /// <summary>The painted faces of one tessellation.</summary>
    /// <param name="FaceGroup">Face number → index into <see cref="Groups"/>.</param>
    /// <param name="Lost">How many of the user's paints found no face.</param>
    /// <param name="UserFaces">For each of the user's paints, in the order of <see cref="BodyMeta.FacePaint"/>: the faces it is on (empty when lost).</param>
    public sealed record Painted(IReadOnlyList<Group> Groups, IReadOnlyDictionary<int, int> FaceGroup, int Lost, IReadOnlyList<int[]> UserFaces)
    {
        /// <summary>Each group's material and faces, for drawing (made once).</summary>
        public IReadOnlyList<(PbrMaterial Material, int[] Faces)> DrawList { get; } = Groups.Select(g => (g.Material, g.Faces)).ToList();

        /// <summary>Face number → colour, for exports that carry a colour per face.</summary>
        public Dictionary<int, ColorRgba> Colors()
        {
            var d = new Dictionary<int, ColorRgba>();
            foreach (var g in Groups) foreach (var f in g.Faces) d[f] = g.Material.BaseColor.WithAlpha(1);
            return d;
        }
    }

    // Tessellation → its painted faces, remembered while the tessellation lives and the two paint lists are the same
    // objects (both lists are replaced, never changed in place).
    private sealed class Entry { public object? User; public object? Feature; public double Opacity; public Painted? Result; }
    private static readonly ConditionalWeakTable<ShapeMesh, Entry> Cache = new();

    /// <summary>
    /// The painted faces of <paramref name="mesh"/>, a tessellation of <paramref name="b"/> in the body's own
    /// coordinates; null when the body has no paint that found a face (and none that is lost).
    /// </summary>
    public static Painted? For(Document doc, EvalBody b, ShapeMesh mesh)
    {
        doc.Bodies.TryGetValue(b.Key, out var meta);
        var user = meta?.FacePaint is { Count: > 0 } u ? u : null;
        var feature = b.FacePaint is { Count: > 0 } fp ? fp : null;
        if (user == null && feature == null) return null;
        double opacity = meta?.Opacity ?? 1;
        lock (Cache)
        {
            if (Cache.TryGetValue(mesh, out var e) && ReferenceEquals(e.User, user) && ReferenceEquals(e.Feature, feature) && e.Opacity == opacity) return e.Result;
        }
        var result = Work(mesh, user, feature, opacity);
        lock (Cache) Cache.AddOrUpdate(mesh, new Entry { User = user, Feature = feature, Opacity = opacity, Result = result });
        return result;
    }

    private static Painted? Work(ShapeMesh mesh, IReadOnlyList<FacePaint>? user, IReadOnlyList<FacePaint>? feature, double opacity)
    {
        var finder = new Finder(mesh);
        // Feature paint first, the user's over it (a later paint on the same face wins).
        var owner = new Dictionary<int, (FacePaint Paint, bool User)>();
        if (feature != null) foreach (var p in feature) foreach (var f in finder.Find(p)) owner[f] = (p, false);
        var userFaces = new List<int[]>();
        int lost = 0;
        if (user != null)
        {
            // Where-it-was first for every paint, so that a paint looking for its face by place in the box (step 2)
            // never takes a face another paint found where it was.
            var exact = user.Select(p => finder.Where(p)).ToList();
            var taken = exact.SelectMany(x => x).ToHashSet();
            for (int i = 0; i < user.Count; i++)
            {
                var faces = exact[i].Length > 0 ? exact[i] : finder.ByPlace(user[i], taken);
                foreach (var f in faces) { owner[f] = (user[i], true); taken.Add(f); }
                userFaces.Add(faces);
                if (faces.Length == 0) lost++;
            }
        }
        if (owner.Count == 0 && lost == 0) return null;
        // Faces painted alike make one group (one material to set up, one entry in the Appearance section's list).
        var groups = new List<Group>();
        var faceGroup = new Dictionary<int, int>();
        foreach (var g in owner.GroupBy(kv => (kv.Value.Paint.Material, Hex: kv.Value.Paint.Color?.ToHex(), kv.Value.User)).OrderBy(g => g.Min(kv => kv.Key)))
        {
            var first = g.First().Value.Paint;
            var faces = g.Select(kv => kv.Key).OrderBy(f => f).ToArray();
            foreach (var f in faces) faceGroup[f] = groups.Count;
            groups.Add(new Group(first.Label, MaterialOf(first, opacity), faces, first.Material, first.Color, g.Key.User));
        }
        return new Painted(groups, faceGroup, lost, userFaces);
    }

    /// <summary>
    /// The material a paint draws with: its library material (tinted by its colour, if it has one), or for a plain
    /// colour a satin paint of that colour. A see-through body's painted faces are as see-through as the body.
    /// </summary>
    public static PbrMaterial MaterialOf(FacePaint p, double bodyOpacity = 1)
    {
        PbrMaterial m;
        if (p.Material != null && MaterialLibrary.All.Any(x => x.Name == p.Material))
        {
            m = MaterialLibrary.Get(p.Material).Clone();
            if (p.Color is { } tint) m.BaseColor = tint;
        }
        else m = ColourMaterial(p.Color ?? new ColorRgba(0.7f, 0.7f, 0.7f));
        if (bodyOpacity < 1) m.Transmission = (float)(1 - bodyOpacity);
        return m;
    }

    /// <summary>A plain colour as a material: satin paint, not metallic.</summary>
    public static PbrMaterial ColourMaterial(ColorRgba c) => new()
    {
        Name = c.WithAlpha(1).ToHex(), Category = "Colour", BaseColor = c.WithAlpha(1), Metallic = 0, Roughness = 0.5f,
    };

    /// <summary>How much of a plain colour's strength the tracer is given (see <see cref="Traced"/>).</summary>
    /// <remarks>Measured on a block with a tube in the picture sheets' colours (Photo Booth, Filmic): the orange
    /// (250, 168, 77) is traced with a median of (214, 169, 85) at 0.45 and of (238, 212, 129), a pale yellow, at 1;
    /// the blue (158, 189, 230) with (145, 166, 190) at 0.45 and (197, 211, 225) at 1. The 3D view uses the same
    /// figure for the same reason (ViewportRenderer.PlainColourGain).</remarks>
    public const float TracedColourGain = 0.45f;

    /// <summary>
    /// The material the tracer is given for <paramref name="m"/>: itself, except a plain colour, which is turned
    /// down. The studios light a matte face to well over its own colour (a pale colour comes out near white and an
    /// orange goes yellow), so the plain colours are turned down for the tracer as they are for the 3D view, to
    /// come out on their well-lit faces as the colour that was picked. Library materials are left as they are
    /// (their colours were chosen under these lights).
    /// </summary>
    public static PbrMaterial Traced(PbrMaterial m)
    {
        if (m.Category != "Colour") return m;
        var t = m.Clone();
        t.BaseColor = new ColorRgba(m.BaseColor.R * TracedColourGain, m.BaseColor.G * TracedColourGain, m.BaseColor.B * TracedColourGain, m.BaseColor.A);
        return t;
    }

    /// <summary>
    /// Paint for face <paramref name="face"/> of <paramref name="mesh"/> (the body's display tessellation, in its own
    /// coordinates): remembers where the face is, as the class remarks say.
    /// </summary>
    public static FacePaint Make(ShapeMesh mesh, int face, string? material, ColorRgba? color)
    {
        var f = mesh.Faces[face];
        var box = mesh.Bounds();
        return new FacePaint
        {
            Face = TopoRef.Face(mesh, face), Kind = f.Kind, Origin = f.Origin, Direction = f.Direction, Radius = f.Radius,
            Points = SpreadPoints(mesh, face, 12), BoxMin = box.Min, BoxMax = box.Max, Material = material, Color = color,
        };
    }

    /// <summary>
    /// Up to <paramref name="count"/> points on the face, far from one another. They are taken from each triangle's
    /// centre and three points near its corners (a large flat face is often two triangles: their centres alone would
    /// leave its ends without a point). The first is the one nearest the face's centre, each next one the point
    /// farthest from those chosen so far.
    /// </summary>
    private static List<Vec3d> SpreadPoints(ShapeMesh mesh, int face, int count)
    {
        var all = new List<Vec3d>();
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            if (mesh.TriangleFace[t] != face) continue;
            var (a, b, c) = mesh.Triangle(t);
            all.Add((a + b + c) / 3.0);
            all.Add(a * 0.8 + b * 0.1 + c * 0.1); all.Add(a * 0.1 + b * 0.8 + c * 0.1); all.Add(a * 0.1 + b * 0.1 + c * 0.8);
        }
        // On a cylinder or a ball the points are moved out onto the surface itself (the triangles lie a little
        // inside it, by more on a coarse tessellation than on a fine one), so that they do not carry this
        // tessellation's coarseness with them.
        var f = mesh.Faces[face];
        if (f.Radius > 0 && f.Kind is SurfaceKind.Cylinder or SurfaceKind.Sphere)
            for (int i = 0; i < all.Count; i++)
            {
                var d = all[i] - f.Origin;
                if (f.Kind == SurfaceKind.Cylinder) d -= f.Direction * Vec3d.Dot(d, f.Direction);
                if (d.Length > 1e-12) all[i] += d.Normalized() * (f.Radius - d.Length);
            }
        if (all.Count <= count) return all;
        var mid = mesh.FaceCentroid(face);
        var chosen = new List<Vec3d> { all.MinBy(c => (c - mid).LengthSquared) };
        var far = all.Select(c => (c - chosen[0]).LengthSquared).ToArray();
        while (chosen.Count < count)
        {
            int best = 0;
            for (int i = 1; i < far.Length; i++) if (far[i] > far[best]) best = i;
            if (far[best] <= 0) break;
            chosen.Add(all[best]);
            for (int i = 0; i < far.Length; i++) far[i] = Math.Min(far[i], (all[i] - all[best]).LengthSquared);
        }
        return chosen;
    }

    /// <summary>The faces of <paramref name="mesh"/> that <paramref name="paint"/> is on by the rule (empty: not found).</summary>
    public static int[] FacesOf(ShapeMesh mesh, FacePaint paint) => new Finder(mesh).Find(paint);

    /// <summary>
    /// Which faces of a body one tracer instance shows: the given faces (<paramref name="Keep"/> true), or the body
    /// without them (false).
    /// </summary>
    public sealed record BodyPart(IReadOnlySet<int> Faces, bool Keep);

    /// <summary>
    /// The tracer's instances for one body: the body's mesh as it is when no face is painted; otherwise the faces
    /// without paint with the body's material, and one mesh per paint with the paint's material (the tracer draws one
    /// material per mesh). Each with the part it shows, so an animation can cut the body anew every frame.
    /// </summary>
    public static IEnumerable<(ShapeMesh Mesh, PbrMaterial Material, string? Label, BodyPart? Part)> Parts(ShapeMesh mesh, PbrMaterial material, Painted? painted)
    {
        if (painted is not { Groups.Count: > 0 }) { yield return (mesh, material, null, null); yield break; }
        var all = painted.FaceGroup.Keys.ToHashSet();
        var rest = Part(mesh, all, keep: false);
        if (!rest.IsEmpty) yield return (rest, material, null, new BodyPart(all, false));
        foreach (var g in painted.Groups)
        {
            var set = g.Faces.ToHashSet();
            var part = Part(mesh, set, keep: true);
            if (!part.IsEmpty) yield return (part, g.Material, g.Label, new BodyPart(set, true));
        }
    }

    /// <summary>
    /// The triangles of the given faces as a mesh of their own (<paramref name="keep"/> true), or the mesh without them
    /// (false): for the tracer, which draws one material per mesh. Face numbers stay as they are.
    /// </summary>
    public static ShapeMesh Part(ShapeMesh mesh, IReadOnlySet<int> faces, bool keep)
    {
        bool uv = mesh.UVs.Count == mesh.Positions.Count, uv2 = mesh.UVs2.Count == mesh.Positions.Count, col = mesh.Colors.Count == mesh.Positions.Count;
        bool nrm = mesh.Normals.Count == mesh.Positions.Count;
        var r = new ShapeMesh { Faces = mesh.Faces, Edges = mesh.Edges };
        var map = new Dictionary<int, int>();
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int f = mesh.TriangleFace.Count > t ? mesh.TriangleFace[t] : -1;
            if (faces.Contains(f) != keep) continue;
            for (int k = 0; k < 3; k++)
            {
                int i = mesh.Indices[3 * t + k];
                if (!map.TryGetValue(i, out var ni))
                {
                    ni = map[i] = r.Positions.Count;
                    r.Positions.Add(mesh.Positions[i]);
                    if (nrm) r.Normals.Add(mesh.Normals[i]);
                    if (uv) r.UVs.Add(mesh.UVs[i]);
                    if (uv2) r.UVs2.Add(mesh.UVs2[i]);
                    if (col) r.Colors.Add(mesh.Colors[i]);
                }
                r.Indices.Add(ni);
            }
            r.TriangleFace.Add(f);
        }
        return r;
    }

    // Finds a paint's faces on one tessellation (the rule in the class remarks). Holds the faces' triangles, centres
    // and normals, worked out once.
    private sealed class Finder
    {
        private readonly ShapeMesh _mesh;
        private readonly List<int>[] _tris;
        private readonly Vec3d[] _centre, _normal;
        private readonly Box3d _box;
        private readonly double _size;

        public Finder(ShapeMesh mesh)
        {
            _mesh = mesh;
            int n = mesh.Faces.Count;
            _tris = new List<int>[n];
            for (int f = 0; f < n; f++) _tris[f] = new List<int>();
            for (int t = 0; t < mesh.TriangleCount && t < mesh.TriangleFace.Count; t++)
                if (mesh.TriangleFace[t] is >= 0 and var f && f < n) _tris[f].Add(t);
            _centre = new Vec3d[n]; _normal = new Vec3d[n];
            for (int f = 0; f < n; f++)
            {
                // Area-weighted centre and normal of the face's triangles (as ShapeMesh.FaceCentroid / FaceNormal).
                Vec3d sum = Vec3d.Zero, nsum = Vec3d.Zero; double area = 0;
                foreach (var t in _tris[f])
                {
                    var (a, b, c) = mesh.Triangle(t);
                    var cr = Vec3d.Cross(b - a, c - a);
                    double ar = 0.5 * cr.Length;
                    sum += (a + b + c) / 3.0 * ar; area += ar; nsum += cr;
                }
                _centre[f] = area > 0 ? sum / area : Vec3d.Zero;
                _normal[f] = nsum.Length > 1e-300 ? nsum.Normalized() : Vec3d.Zero;
            }
            _box = mesh.Bounds();
            _size = Math.Max(1e-9, _box.Diagonal);
        }

        public int[] Find(FacePaint p) => Where(p) is { Length: > 0 } w ? w : ByPlace(p, null);

        /// <summary>Step 1: the faces on the painted face's surface that cover one of its remembered points.</summary>
        public int[] Where(FacePaint p)
        {
            // A flat face covers a remembered point that lies in one of its triangles, to a millionth of the body's
            // size (the points are in the plane; only the border matters).
            // A curved face is asked differently, because its triangles are not the surface: they lie inside it by
            // the tessellation's coarseness, and this tessellation need not be the one the points were taken from
            // (the tracer makes a finer one, a setting a coarser one). A point is covered by the triangle it stands
            // over or under: its foot on the triangle's plane is in the triangle, and it is no further from the plane
            // than a triangle can be from its surface (a quarter of its longest side, or a five-hundredth of the
            // body's size if that is more). Standing over a triangle, not merely being near one, is what keeps the
            // paint from running over into the next face on the same surface (the other half of a pipe).
            double flat = 1e-6 * _size, curved = 2e-3 * _size;
            var found = new List<int>();
            for (int f = 0; f < _tris.Length; f++)
            {
                if (_tris[f].Count == 0 || !SameSurface(p, f)) continue;
                bool plane = p.Kind == SurfaceKind.Plane;
                bool covers = false;
                foreach (var q in p.Points)
                {
                    foreach (var t in _tris[f])
                    {
                        var (a, b, c) = _mesh.Triangle(t);
                        if (plane ? PointTriangleDistance(q, a, b, c) <= flat : StandsOver(q, a, b, c, curved)) { covers = true; break; }
                    }
                    if (covers) break;
                }
                if (covers) found.Add(f);
            }
            return found.ToArray();
        }

        // True when q's foot on the plane of triangle abc is inside the triangle and q is near enough to the plane
        // (see Where). The foot may be outside by half of q's height over the plane: the triangles of a curved face
        // lean away from one another, and a point above their shared side would otherwise stand over neither.
        private bool StandsOver(Vec3d q, Vec3d a, Vec3d b, Vec3d c, double least)
        {
            var n = Vec3d.Cross(b - a, c - a);
            double twice = n.Length;
            if (twice < 1e-300) return false;
            n /= twice;
            double h = Vec3d.Dot(q - a, n);
            double longest = Math.Sqrt(Math.Max((b - a).LengthSquared, Math.Max((c - b).LengthSquared, (a - c).LengthSquared)));
            if (Math.Abs(h) > Math.Max(least, 0.25 * longest)) return false;
            var foot = q - n * h;
            double slack = 0.5 * Math.Abs(h) + 1e-9 * _size;
            // Inside when the foot is on the inner side of each of the three sides (or within the slack of it).
            return Inner(foot, a, b, n) >= -slack && Inner(foot, b, c, n) >= -slack && Inner(foot, c, a, n) >= -slack;
        }

        // How far x is on the inner side of the side from u to v of a triangle whose unit normal is n.
        private static double Inner(Vec3d x, Vec3d u, Vec3d v, Vec3d n)
        {
            var side = v - u;
            double len = side.Length;
            return len < 1e-300 ? 0 : Vec3d.Dot(Vec3d.Cross(n, side), x - u) / len;
        }

        // The same surface: for a plane, cylinder, ball, cone and ring the surface's own measures agree (to a
        // millionth of the body's size); for any other kind only the kind is compared, and the points decide.
        private bool SameSurface(FacePaint p, int f)
        {
            var face = _mesh.Faces[f];
            if (face.Kind != p.Kind) return false;
            double tol = 1e-6 * _size;
            switch (p.Kind)
            {
                case SurfaceKind.Plane:
                    // same outward normal, and the face's plane passes through the painted face's centre
                    return Vec3d.Dot(_normal[f], p.Face.HintDir) > 1 - 1e-9 && Math.Abs(Vec3d.Dot(_centre[f] - p.Face.Hint, p.Face.HintDir)) <= tol;
                case SurfaceKind.Sphere:
                    return Vec3d.Distance(face.Origin, p.Origin) <= tol && Math.Abs(face.Radius - p.Radius) <= tol;
                case SurfaceKind.Cylinder:
                case SurfaceKind.Cone:
                case SurfaceKind.Torus:
                    {
                        // same axis line (parallel, and the one origin on the other's axis) and the same radius
                        if (Math.Abs(Vec3d.Dot(face.Direction, p.Direction)) < 1 - 1e-9 || Math.Abs(face.Radius - p.Radius) > tol) return false;
                        var d = face.Origin - p.Origin;
                        var off = d - p.Direction * Vec3d.Dot(d, p.Direction);
                        // (a cone's and a ring's origin is one point of the axis, so it must be the same point)
                        return p.Kind == SurfaceKind.Cylinder ? off.Length <= tol : d.Length <= tol;
                    }
                default:
                    return true;
            }
        }

        /// <summary>Step 2: the face of the same kind at the same place in the body's box (not one in <paramref name="taken"/>).</summary>
        public int[] ByPlace(FacePaint p, IReadOnlySet<int>? taken)
        {
            var then = new Box3d(p.BoxMin, p.BoxMax);
            if (then.IsEmpty) return Array.Empty<int>();
            var want = InBox(p.Face.Hint, then);
            int best = -1; double bd = 0.05;
            for (int f = 0; f < _tris.Length; f++)
            {
                if (_tris[f].Count == 0 || _mesh.Faces[f].Kind != p.Kind || taken?.Contains(f) == true) continue;
                // A flat face must still face the same way (within about 25°). Round faces have no one direction.
                if (p.Kind == SurfaceKind.Plane && Vec3d.Dot(_normal[f], p.Face.HintDir) < 0.9) continue;
                double d = (InBox(_centre[f], _box) - want).Length;
                if (d < bd) { bd = d; best = f; }
            }
            return best >= 0 ? new[] { best } : Array.Empty<int>();
        }

        // A point as fractions of a box (0..1 along each side); a side with no length counts as its middle.
        private static Vec3d InBox(Vec3d p, Box3d box)
        {
            var s = box.Size;
            double F(double v, double min, double len) => len > 1e-9 ? (v - min) / len : 0.5;
            return new Vec3d(F(p.X, box.Min.X, s.X), F(p.Y, box.Min.Y, s.Y), F(p.Z, box.Min.Z, s.Z));
        }
    }

    /// <summary>Distance from a point to a triangle (to its inside, an edge or a corner, whichever is nearest).</summary>
    internal static double PointTriangleDistance(Vec3d p, Vec3d a, Vec3d b, Vec3d c)
    {
        // Ericson, Real-Time Collision Detection 5.1.5: the nearest point by the regions of the triangle.
        var ab = b - a; var ac = c - a; var ap = p - a;
        double d1 = Vec3d.Dot(ab, ap), d2 = Vec3d.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return ap.Length;
        var bp = p - b;
        double d3 = Vec3d.Dot(ab, bp), d4 = Vec3d.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return bp.Length;
        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return (p - (a + ab * (d1 / (d1 - d3)))).Length;
        var cp = p - c;
        double d5 = Vec3d.Dot(ab, cp), d6 = Vec3d.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return cp.Length;
        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return (p - (a + ac * (d2 / (d2 - d6)))).Length;
        double va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return (p - (b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6))))).Length;
        double denom = va + vb + vc;
        if (Math.Abs(denom) < 1e-300) return ap.Length;
        return (p - (a + ab * (vb / denom) + ac * (vc / denom))).Length;
    }
}
