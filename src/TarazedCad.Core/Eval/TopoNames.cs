using System.Globalization;
using System.Runtime.CompilerServices;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Eval;

/// <summary>
/// The surface a face lies on, as far as the face's record says it (a plane, a cylinder, a ball and so on): two faces
/// on the same surface are the same face carried through a change, or pieces of it.
/// </summary>
/// <param name="Kind">The kind of surface.</param>
/// <param name="Origin">A plane: a point on it. Cylinder, cone, ring: a point on the axis. Ball: its centre.</param>
/// <param name="Direction">A plane: its normal (either way). An axis-symmetric surface: its axis (either way).</param>
/// <param name="Radius">Cylinder, ball, ring, cone: the radius the face's record gives.</param>
public readonly record struct SurfaceKey(SurfaceKind Kind, Vec3d Origin, Vec3d Direction, double Radius)
{
    public SurfaceKey Transformed(Mat4d m) => new(Kind, m.TransformPoint(Origin),
        (Kind == SurfaceKind.Plane ? m.TransformNormal(Direction) : m.TransformVector(Direction)).Normalized(), Radius);

    /// <summary>Whether this and <paramref name="o"/> are one surface, to within <paramref name="tol"/> (mm).</summary>
    public bool Same(SurfaceKey o, double tol)
    {
        if (Kind != o.Kind) return false;
        bool parallel = Math.Abs(Vec3d.Dot(Direction, o.Direction)) > 1 - 1e-9;
        var dd = Origin - o.Origin;
        double offAxis = (dd - o.Direction * Vec3d.Dot(dd, o.Direction)).Length;
        return Kind switch
        {
            SurfaceKind.Plane => parallel && Math.Abs(Vec3d.Dot(o.Direction, Origin - o.Origin)) <= tol,
            SurfaceKind.Cylinder => parallel && offAxis <= tol && Math.Abs(Radius - o.Radius) <= tol,
            SurfaceKind.Sphere => Vec3d.Distance(Origin, o.Origin) <= tol && Math.Abs(Radius - o.Radius) <= tol,
            // A cone's or ring's record gives a radius at its own origin: the same origin, axis and radius.
            SurfaceKind.Cone or SurfaceKind.Torus or SurfaceKind.Revolution =>
                parallel && Vec3d.Distance(Origin, o.Origin) <= tol && Math.Abs(Radius - o.Radius) <= tol,
            _ => false,
        };
    }
}

/// <summary>
/// A name a feature gives the faces it makes: the surface they lie on where it is known beforehand (an extrude's side
/// from a sketch line lies on the plane through the line along the extrude), and a point near them otherwise (a
/// round's face lies along the edge it replaced). Coordinates are those of the body it is given to.
/// </summary>
/// <param name="Name">The name, or its beginning where <paramref name="BeforeEdge"/> is given.</param>
/// <param name="BeforeEdge">
/// Where not -1: the name ends with the name of this edge of the body before (a round's face is named after the edge
/// it replaced), looked up only when the names are asked for.
/// </param>
public sealed record NameSource(string Name, SurfaceKey? Surface, Vec3d? Anchor, int BeforeEdge = -1)
{
    public NameSource Transformed(Mat4d m) => this with { Surface = Surface?.Transformed(m), Anchor = Anchor is { } a ? m.TransformPoint(a) : null };
}

/// <summary>How a body came to be, for naming its faces: the body it was before (null for a new body), the feature
/// that made it, the names that feature gives the faces it makes, and whether it is the body before only moved (its
/// faces then numbered as they were).</summary>
internal sealed record NameOrigin(EvalBody? Previous, string FeatureId, IReadOnlyList<NameSource>? Sources, Mat4d? Moved = null)
{
    // (v196; the names of v194 and v195 are made without these three, see TopoNames.)
    /// <summary>The names of the faces of the tool the feature made the body with, in the body's coordinates.</summary>
    public ToolNames? Tool { get; init; }
    /// <summary>The other bodies that went into this one (a join of several, Combine's tools), each with its move into
    /// this body's coordinates: their faces keep their names, the body's key in front.</summary>
    public IReadOnlyList<(EvalBody Body, Mat4d To)>? Others { get; init; }
    /// <summary>Skins the feature made under the faces of a body (Shell).</summary>
    public SkinNames? Skins { get; init; }
    public bool Newer => Tool != null || Others is { Count: > 0 } || Skins != null;
}

/// <summary>
/// Names for every face and edge of a body (v194, the author's "hidden id"): made from how the body came to be, so a
/// later feature finds the face or edge it was given again by name, however a change further back numbered them.
/// </summary>
/// <remarks>
/// <para>
/// A face is named after where it came from. A face of a body made by a feature is named by that feature: an extrude
/// names each side after the sketch curve it was swept from ("&lt;feature&gt;:side:&lt;profile&gt;.&lt;curve&gt;") and its
/// ends "start" and "end"; a round or chamfer names its faces after the edge each replaced. A face of a body changed by
/// a feature that lies on the surface of a face of the body before keeps that face's name, whether the change trimmed it,
/// grew it or left it; a face on none of them is one the feature made and takes the feature's name for it (or
/// "&lt;feature&gt;:new" where the feature gives none). Where several faces come to one name (a face cut in two), they
/// are told apart by "#1", "#2", in the order of their direction, then of where they are.
/// </para>
/// <para>
/// An edge is named by the names of the two faces it lies between, in alphabetical order, joined by "|"; where two
/// faces meet in more than one edge they are told apart the same way.
/// </para>
/// <para>
/// Names are worked out when they are first asked for, from the body before and the feature, and kept with the body.
/// They need only the faces' records (the kind and place of each face's surface) and so work on every kernel; a face
/// whose record gives no surface is matched to the one before it by its place and kind.
/// </para>
/// </remarks>
public static class TopoNames
{
    private sealed class Names { public required string[] Faces; public required string?[] Edges; }
    private static readonly ConditionalWeakTable<EvalBody, Names> Cache = new();
    /// <summary>The names as v194 and v195 made them (see <see cref="Find"/>'s old).</summary>
    private static readonly ConditionalWeakTable<EvalBody, Names> OldCache = new();

    /// <summary>The names of a body's faces, by face index (as in its tessellation).</summary>
    public static IReadOnlyList<string> Faces(EvalBody body, IGeometryKernel kernel, TessellationOptions tess) => Get(body, kernel, tess).Faces;

    /// <summary>The names of a body's edges, by edge index; null for seams.</summary>
    public static IReadOnlyList<string?> Edges(EvalBody body, IGeometryKernel kernel, TessellationOptions tess) => Get(body, kernel, tess).Edges;

    /// <summary>The name of face or edge <paramref name="index"/> of a body, or null.</summary>
    /// <param name="old">The name v194 and v195 gave it (see <see cref="Find"/>).</param>
    public static string? Of(EvalBody body, TopoKind kind, int index, IGeometryKernel kernel, TessellationOptions tess, bool old = false)
    {
        if (body.Shape == null || index < 0) return null;
        var n = Get(body, kernel, tess, old);
        return kind == TopoKind.Face ? (index < n.Faces.Length ? n.Faces[index] : null) : kind == TopoKind.Edge && index < n.Edges.Length ? n.Edges[index] : null;
    }

    /// <summary>The index of the one face or edge so named, or -1 when none is, or more than one.</summary>
    /// <param name="old">
    /// Look among the names of v194 and v195: only extrudes, rounds and chamfers named their faces then, and those of every
    /// other feature were "&lt;feature&gt;:new", told apart by their order alone. A pick saved then is found as it was then.
    /// </param>
    public static int Find(EvalBody body, TopoKind kind, string name, IGeometryKernel kernel, TessellationOptions tess, bool old = false)
    {
        var n = Get(body, kernel, tess, old);
        IReadOnlyList<string?> list = kind == TopoKind.Face ? n.Faces : n.Edges;
        int found = -1;
        for (int i = 0; i < list.Count; i++)
            if (list[i] == name) { if (found >= 0) return -1; found = i; }
        return found;
    }

    /// <summary>A name without the "#k" that tells apart faces or edges of one source (an edge: of both its faces).</summary>
    public static string Bare(string name) => string.Join("|", Parts(name).Select(BareFace));

    /// <summary>The names of the faces in an edge's name (one for a face's): parted at "|", but not inside brackets,
    /// where the name of a face of another body or an earlier one stands whole.</summary>
    private static List<string> Parts(string name)
    {
        var parts = new List<string>();
        int depth = 0, from = 0;
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] == '(') depth++;
            else if (name[i] == ')') depth--;
            else if (name[i] == '|' && depth == 0) { parts.Add(name[from..i]); from = i + 1; }
        }
        parts.Add(name[from..]);
        return parts;
    }

    /// <summary>A face's name without its "#k": what comes after the brackets, if it has any (a "#k" inside them tells
    /// apart the faces it was made from, which are different faces).</summary>
    private static string BareFace(string s)
    {
        int k = s.IndexOf('#', s.LastIndexOf(')') + 1);
        return k < 0 ? s : s[..k];
    }

    /// <summary>The faces or edges whose name is <paramref name="name"/> but for the "#k" that tells them apart.</summary>
    public static List<int> Siblings(EvalBody body, TopoKind kind, string name, IGeometryKernel kernel, TessellationOptions tess, bool old = false)
    {
        var n = Get(body, kernel, tess, old);
        IReadOnlyList<string?> list = kind == TopoKind.Face ? n.Faces : n.Edges;
        var bare = Bare(name);
        var found = new List<int>();
        for (int i = 0; i < list.Count; i++) if (list[i] is { } x && Bare(x) == bare) found.Add(i);
        return found;
    }

    /// <summary>
    /// Whether two names are of the same thing as far as their faces go: the same face (pieces of it told apart or
    /// not), or for edges a face in common.
    /// </summary>
    public static bool Related(string a, string b)
    {
        var fa = Parts(a).Select(BareFace).ToHashSet();
        return Parts(b).Select(BareFace).Any(fa.Contains);
    }

    private static Names Get(EvalBody body, IGeometryKernel kernel, TessellationOptions tess, bool old = false)
    {
        var cache = old ? OldCache : Cache;
        if (cache.TryGetValue(body, out var known)) return known;
        // The bodies back to the first already named (or the first of all), named from the oldest on: each from the
        // one before it, kept with it.
        var chain = new List<EvalBody>();
        for (var b = body; b != null && !cache.TryGetValue(b, out _); b = b.NameOrigin?.Previous is { Shape: not null } p ? p : null) chain.Add(b);
        Names made = null!;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            made = Make(chain[i], kernel, tess, old);
            cache.AddOrUpdate(chain[i], made);
        }
        return made;
    }

    private static Names Make(EvalBody body, IGeometryKernel kernel, TessellationOptions tess, bool old)
    {
        var mesh = body.Mesh(kernel, tess);
        int nf = mesh.Faces.Count;
        var origin = body.NameOrigin;
        var bases = new string[nf];
        var scale = Math.Max(1.0, mesh.Bounds().Diagonal);
        double tol = 1e-6 * scale + 1e-9;

        Names? before = null;
        ShapeMesh? beforeMesh = null;
        if (origin?.Previous is { Shape: not null } prev && (old ? OldCache : Cache).TryGetValue(prev, out var k))
        {
            before = k;
            beforeMesh = prev.Mesh(kernel, tess);
        }

        // Moved as a whole (a Move, a scale, a copy): the faces are numbered as they were, so they keep their names.
        if (origin?.Moved != null && before != null && before.Faces.Length == nf && beforeMesh!.Edges.Count == mesh.Edges.Count)
            return new Names { Faces = before.Faces, Edges = before.Edges };

        var keys = new SurfaceKey?[nf];
        var centres = new Vec3d[nf];
        for (int f = 0; f < nf; f++) { keys[f] = KeyOf(mesh, f, scale); centres[f] = mesh.FaceCentroid(f); }

        SurfaceKey?[] bkeys = Array.Empty<SurfaceKey?>();
        Vec3d[] bcentres = Array.Empty<Vec3d>();
        if (before != null)
        {
            var m = origin!.Moved ?? Mat4d.Identity;
            bkeys = new SurfaceKey?[beforeMesh!.Faces.Count];
            bcentres = new Vec3d[beforeMesh.Faces.Count];
            for (int f = 0; f < bkeys.Length; f++)
            {
                bkeys[f] = KeyOf(beforeMesh, f, scale) is { } bk ? bk.Transformed(m) : null;
                bcentres[f] = m.TransformPoint(beforeMesh.FaceCentroid(f));
            }
        }
        // A name made from an edge of the body before is looked up now.
        var sources = (origin?.Sources ?? Array.Empty<NameSource>()).Select(src => src.BeforeEdge < 0 ? src
            : src with { Name = src.Name + (before != null && src.BeforeEdge < before.Edges.Length ? before.Edges[src.BeforeEdge] ?? "e" + src.BeforeEdge : "e" + src.BeforeEdge), BeforeEdge = -1 }).ToList();
        // Where the feature says more than it did in v195 (a tool, other bodies, skins), a face none of that names is
        // "other" and not "new": a "new" is then always a name of v194 or v195, looked for among those.
        bool newer = !old && origin is { Newer: true };
        string fresh = (origin?.FeatureId ?? body.CreatedBy) + (newer ? ":other" : ":new");
        var made = newer ? new Makings(origin!, mesh, kernel, tess) : null;

        for (int f = 0; f < nf; f++)
        {
            string? name = null;
            // 1. A face of the body before on the same surface: the same face (nearest, where several are).
            if (before != null)
            {
                int best = -1; double bd = double.MaxValue;
                for (int g = 0; g < bkeys.Length; g++)
                {
                    bool same = keys[f] is { } a && bkeys[g] is { } b ? a.Same(b, tol)
                        // A face with no surface of its own on record: the one before of the same kind in its place.
                        : keys[f] == null && bkeys[g] == null && mesh.Faces[f].Kind == beforeMesh!.Faces[g].Kind && Vec3d.Distance(centres[f], bcentres[g]) <= 1e-4 * scale;
                    if (!same) continue;
                    double d = Vec3d.Distance(centres[f], bcentres[g]);
                    if (d < bd) { bd = d; best = g; }
                }
                if (best >= 0) name = before.Faces[best];
            }
            // 2. A face of another body that went into this one, of the feature's tool, or of a skin it made (v196).
            name ??= made?.Name(f, keys[f], tol);
            // 3. A face the feature names by its surface.
            if (name == null && keys[f] is { } key)
            {
                NameSource? best = null; double bd = double.MaxValue;
                foreach (var s in sources)
                    if (s.Surface is { } sk && key.Same(sk, tol))
                    {
                        double d = s.Anchor is { } a ? Vec3d.Distance(a, centres[f]) : 0;
                        if (d < bd) { bd = d; best = s; }
                    }
                name = best?.Name;
            }
            // 4. A face the feature names by a point near it (a round along its edge; a tapered side).
            if (name == null)
            {
                NameSource? best = null; double bd = 0.25 * scale;
                foreach (var s in sources)
                    if (s.Anchor is { } a && (s.Surface == null || keys[f] == null))
                    {
                        double d = Vec3d.Distance(a, centres[f]);
                        if (d < bd) { bd = d; best = s; }
                    }
                name = best?.Name;
            }
            bases[f] = name ?? fresh;
        }

        var faces = Distinguish(bases, f => (mesh.Faces[f].Kind, Dir(mesh, f), centres[f]), tol);
        var edges = new string?[mesh.Edges.Count];
        var ebases = new string[mesh.Edges.Count];
        for (int e = 0; e < edges.Length; e++)
        {
            var ed = mesh.Edges[e];
            string a = ed.FaceA >= 0 && ed.FaceA < nf ? faces[ed.FaceA] : "?", b = ed.FaceB >= 0 && ed.FaceB < nf ? faces[ed.FaceB] : "?";
            ebases[e] = string.CompareOrdinal(a, b) <= 0 ? a + "|" + b : b + "|" + a;
        }
        var named = Distinguish(ebases, e => (SurfaceKind.Other, EdgeDir(mesh.Edges[e]), mesh.Edges[e].Midpoint()), tol);
        for (int e = 0; e < edges.Length; e++) edges[e] = mesh.Edges[e].IsSeam ? null : named[e];
        return new Names { Faces = faces, Edges = edges };
    }

    /// <summary>
    /// What a feature made a body from, to be asked for a face's name: the faces of the other bodies that went into it,
    /// of its tool, and the skins under a body's faces.
    /// </summary>
    private sealed class Makings
    {
        private readonly List<(Vec3d A, Vec3d B, Vec3d C)>[] _triangles;
        private readonly List<ToolNames.FaceSet> _sets = new();
        private readonly string _feature;
        private readonly SkinNames? _skins;
        private readonly string[] _skinFaces = Array.Empty<string>();
        private readonly List<(Vec3d A, Vec3d B, Vec3d C)>[] _skinTriangles = Array.Empty<List<(Vec3d, Vec3d, Vec3d)>>();
        private readonly SurfaceKey?[] _skinKeys = Array.Empty<SurfaceKey?>();
        private readonly double _sag, _exact;

        public Makings(NameOrigin origin, ShapeMesh mesh, IGeometryKernel kernel, TessellationOptions tess)
        {
            _triangles = ToolNames.Triangles(mesh);
            _feature = origin.FeatureId;
            foreach (var (other, to) in origin.Others ?? Array.Empty<(EvalBody, Mat4d)>())
            {
                if (other.Shape == null) continue;
                var m = other.Mesh(kernel, tess);
                _sets.Add(new ToolNames.FaceSet(to.IsIdentity ? m : m.Transformed(to), Get(other, kernel, tess).Faces.Select(n => (string?)$"{other.Key}:({n})").ToArray(), tess));
            }
            if (origin.Tool != null) _sets.Add(origin.Tool.Faces(kernel, tess));
            _skins = origin.Skins;
            if (_skins != null)
            {
                var m = _skins.Of.Mesh(kernel, tess);
                _skinFaces = Get(_skins.Of, kernel, tess).Faces;
                _skinTriangles = ToolNames.Triangles(m);
                double size = Math.Max(1.0, m.Bounds().Diagonal);
                _skinKeys = Enumerable.Range(0, m.Faces.Count).Select(g => KeyOf(m, g, size)).ToArray();
                _sag = ToolNames.Sag(tess, size);
                _exact = 1e-5 * size;
            }
        }

        public string? Name(int f, SurfaceKey? key, double tol)
        {
            var samples = ToolNames.Samples(_triangles[f]);
            foreach (var set in _sets) if (set.On(key, samples, tol) is { } n) return n;
            return _skins == null || samples.Count == 0 ? null : Skin(samples, key);
        }

        /// <summary>
        /// The face a skin lies under. A flat skin: the flat face whose plane is the skin's depth from its own, the
        /// nearest of several. A curved one: the face its middle is that depth from, straight under it, off by no more
        /// than two meshes of one curved surface are.
        /// </summary>
        private string? Skin(List<Vec3d> samples, SurfaceKey? key)
        {
            bool flat = key is { Kind: SurfaceKind.Plane };
            string? best = null; double least = double.MaxValue;
            for (int g = 0; g < _skinTriangles.Length; g++)
            {
                if (flat != (_skinKeys[g] is { Kind: SurfaceKind.Plane })) continue;
                if (flat && Math.Abs(Vec3d.Dot(key!.Value.Direction, _skinKeys[g]!.Value.Direction)) < 1 - 1e-9) continue;
                double low = double.MaxValue, high = 0, away = 0; bool under = true;
                foreach (var p in samples)
                {
                    double d = double.MaxValue; Vec3d foot = p, normal = Vec3d.Zero;
                    foreach (var (a, b, c) in _skinTriangles[g])
                    {
                        var q = ProximitySet.OnTriangle(p, a, b, c);
                        double x = Vec3d.Distance(p, q);
                        if (x < d) { d = x; foot = q; normal = Vec3d.Cross(b - a, c - a).Normalized(); }
                    }
                    if (d == double.MaxValue) { under = false; break; }
                    away = Math.Max(away, d);
                    if (flat) d = Math.Abs(Vec3d.Dot(p - foot, normal));
                    // Straight under the face, not off past its rim (0.3 rad: what one facet turns from the next).
                    else if (d > _sag && Math.Abs(Vec3d.Dot((p - foot).Normalized(), normal)) < 0.95) { under = false; break; }
                    low = Math.Min(low, d); high = Math.Max(high, d);
                }
                if (!under) continue;
                foreach (var (skin, depth) in _skins!.Depths)
                {
                    double off = Math.Max(Math.Abs(low - depth), Math.Abs(high - depth));
                    if (off > (flat ? _exact : _sag)) continue;
                    double rank = flat ? away : off;
                    if (rank < least) { least = rank; best = $"{_feature}:{skin}:({_skinFaces[g]})"; }
                }
            }
            return best;
        }
    }

    /// <summary>Names made unique: where several share one, "#1", "#2"... in the order of kind, direction, then place.</summary>
    private static string[] Distinguish(string[] bases, Func<int, (SurfaceKind Kind, Vec3d Dir, Vec3d At)> order, double tol)
    {
        var result = (string[])bases.Clone();
        foreach (var group in Enumerable.Range(0, bases.Length).GroupBy(i => bases[i]).Where(g => g.Count() > 1))
        {
            double R(double v) => Math.Round(v / tol) * tol;
            var sorted = group.OrderBy(i => order(i).Kind)
                .ThenBy(i => R(order(i).Dir.X)).ThenBy(i => R(order(i).Dir.Y)).ThenBy(i => R(order(i).Dir.Z))
                .ThenBy(i => R(order(i).At.X)).ThenBy(i => R(order(i).At.Y)).ThenBy(i => R(order(i).At.Z)).ToList();
            for (int k = 0; k < sorted.Count; k++) result[sorted[k]] = bases[sorted[k]] + "#" + (k + 1).ToString(CultureInfo.InvariantCulture);
        }
        return result;
    }

    private static Vec3d Dir(ShapeMesh m, int f) => m.Faces[f].Kind == SurfaceKind.Plane || m.Faces[f].Direction.IsZero() ? m.FaceNormal(f) : m.Faces[f].Direction;
    private static Vec3d EdgeDir(MeshEdge e) => e.Kind == CurveKind.Line ? e.Direction : e.Points.Count > 1 ? (e.Points[^1] - e.Points[0]).Normalized() : e.Direction;

    /// <summary>
    /// The names an extrude gives the faces of its tool (world coordinates): each side after the sketch curve it is
    /// swept from, "&lt;feature&gt;:side:&lt;profile&gt;.&lt;curve&gt;" (a side from a curve split into pieces gives one name
    /// to each piece, told apart later), and its two ends "start" and "end". A line's side lies on the plane through it
    /// along the extrude, an arc's or circle's on the cylinder round its centre; a tapered extrude's sides, and those of
    /// other curves, are named by a point halfway up them. A profile of loops not from a sketch (a face's) names its
    /// sides by their place in their loop.
    /// </summary>
    public static List<NameSource> Extruded(string featureId, PlanarProfile profile, int profileIndex, double start, double end, bool tapered)
    {
        var list = new List<NameSource>();
        var frame = profile.Plane;
        var dir = frame.ZDir.Normalized();
        double mid = 0.5 * (start + end);
        string p = profileIndex.ToString(CultureInfo.InvariantCulture);
        Vec3d At(Vec2d q) => frame.PointAt(q.X, q.Y);
        for (int ri = 0; ri < profile.Regions.Count; ri++)
        {
            var region = profile.Regions[ri];
            int li = 0;
            foreach (var loop in region.Holes.Prepend(region.Outer))
            {
                for (int k = 0; k < loop.Segments.Count; k++)
                {
                    var seg = loop.Segments[k];
                    string id = loop.CurveIds is { } ids && k < ids.Count ? ids[k].ToString(CultureInfo.InvariantCulture)
                        : $"r{ri.ToString(CultureInfo.InvariantCulture)}l{li.ToString(CultureInfo.InvariantCulture)}s{k.ToString(CultureInfo.InvariantCulture)}";
                    var anchor = At(seg.PointAt(0.5)) + dir * mid;
                    SurfaceKey? key = null;
                    if (!tapered)
                        key = seg switch
                        {
                            LineSeg2d l when Vec2d.Distance(l.Start, l.End) > 1e-12 =>
                                new SurfaceKey(SurfaceKind.Plane, At(l.Start), Vec3d.Cross((At(l.End) - At(l.Start)).Normalized(), dir).Normalized(), 0),
                            ArcSeg2d a => new SurfaceKey(SurfaceKind.Cylinder, At(a.Center), dir, a.Radius),
                            CircleSeg2d c => new SurfaceKey(SurfaceKind.Cylinder, At(c.Center), dir, c.Radius),
                            _ => null,
                        };
                    list.Add(new NameSource($"{featureId}:side:{p}.{id}", key, anchor));
                }
                li++;
            }
        }
        list.Add(new NameSource($"{featureId}:start:{p}", new SurfaceKey(SurfaceKind.Plane, frame.Origin + dir * start, dir, 0), null));
        list.Add(new NameSource($"{featureId}:end:{p}", new SurfaceKey(SurfaceKind.Plane, frame.Origin + dir * end, dir, 0), null));
        return list;
    }

    /// <summary>
    /// The names a round or chamfer gives the faces it makes: each after the edge of the body before it replaced
    /// ("&lt;feature&gt;:blend:&lt;edge's name&gt;"), found by a point halfway along that edge.
    /// </summary>
    public static List<NameSource> Blended(string featureId, ShapeMesh before, IEnumerable<int> edges) =>
        edges.Where(e => e >= 0 && e < before.Edges.Count).Select(e => new NameSource($"{featureId}:blend:", null, before.Edges[e].Midpoint(), e)).ToList();

    /// <summary>The surface a face lies on, from its record; a face of flat triangles with no record is taken as flat.</summary>
    public static SurfaceKey? KeyOf(ShapeMesh m, int f, double scale)
    {
        var mf = m.Faces[f];
        switch (mf.Kind)
        {
            case SurfaceKind.Plane:
                {
                    var n = mf.Direction.IsZero() ? m.FaceNormal(f) : mf.Direction.Normalized();
                    var o = mf.Direction.IsZero() ? m.FaceCentroid(f) : mf.Origin;
                    return new SurfaceKey(SurfaceKind.Plane, o, n, 0);
                }
            case SurfaceKind.Cylinder or SurfaceKind.Cone or SurfaceKind.Torus or SurfaceKind.Revolution when !mf.Direction.IsZero():
                return new SurfaceKey(mf.Kind, mf.Origin, mf.Direction.Normalized(), mf.Radius);
            case SurfaceKind.Sphere:
                return new SurfaceKey(SurfaceKind.Sphere, mf.Origin, Vec3d.UnitZ, mf.Radius);
        }
        // No surface on record: flat if all its corners lie in one plane.
        var c = m.FaceCentroid(f); var nn = m.FaceNormal(f);
        if (nn.IsZero()) return null;
        bool any = false;
        for (int t = 0; t < m.TriangleCount; t++)
        {
            if (m.TriangleFace[t] != f) continue;
            any = true;
            var (a, b, d) = m.Triangle(t);
            if (Math.Abs(Vec3d.Dot(a - c, nn)) > 1e-6 * scale || Math.Abs(Vec3d.Dot(b - c, nn)) > 1e-6 * scale || Math.Abs(Vec3d.Dot(d - c, nn)) > 1e-6 * scale) return null;
        }
        return any ? new SurfaceKey(SurfaceKind.Plane, c, nn, 0) : null;
    }
}
