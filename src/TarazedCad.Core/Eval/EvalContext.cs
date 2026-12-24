using TarazedCad.Core.Data;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Eval;

/// <summary>
/// Everything a feature needs while evaluating: the kernel, the document, the evaluated state so far,
/// parameters, and helpers for references and Fusion-style body operations. Features never touch the
/// kernel's previous results directly — they read bodies from <see cref="State"/> and write new ones.
/// </summary>
public sealed class EvalContext
{
    // Bodies created by this feature so far; numbers the keys "<feature id>.0", ".1", ... Because evaluation is
    // deterministic, a recompute creates the same bodies in the same order and so the same keys, which is what lets
    // body names, appearances and later features' references survive edits upstream.
    private int _bodyCounter;
    private readonly List<string> _warnings = new();

    public EvalContext(IGeometryKernel kernel, Document doc, EvalState state, Feature feature, ParameterTable parameters, TessellationOptions tessellation)
    {
        Kernel = kernel; Doc = doc; State = state; Feature = feature; Parameters = parameters; Tessellation = tessellation;
    }

    public IGeometryKernel Kernel { get; }
    /// <summary>The document being evaluated; read only (features must not change it while evaluating).</summary>
    public Document Doc { get; }
    /// <summary>
    /// The working state: a copy of the state after the previous feature, which this feature reads and changes. It is
    /// kept only when the feature succeeds.
    /// </summary>
    public EvalState State { get; }
    /// <summary>The feature being evaluated (its id is the prefix of new body keys).</summary>
    public Feature Feature { get; }
    public ParameterTable Parameters { get; }
    /// <summary>Tessellation used to resolve face and edge references (the same as for display, so picks
    /// match).</summary>
    public TessellationOptions Tessellation { get; }
    /// <summary>Non-fatal problems; any makes the feature show a warning on the timeline.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    public void Warning(string message) => _warnings.Add(message);

    private readonly List<PickUpgrade> _upgrades = new();
    /// <summary>Old picks of this feature found exactly as they were made, with what they lacked (<see cref="PickUpgrade"/>).</summary>
    public IReadOnlyList<PickUpgrade> Upgrades => _upgrades;

    /// <summary>
    /// A profile pick without the sketch curves around it (made before v194) that found its region exactly as it was
    /// picked (the same area, its point inside), or with something drawn inside it since (its outside enclosing
    /// exactly the area picked, the point inside that): noted with that region's curves.
    /// </summary>
    private void NoteCurves(ProfileRef r, IReadOnlyList<Region2d> regions, int idx)
    {
        if (r.Curves != null || r.TextId != 0 || r.Area <= 0 || idx < 0 || idx >= regions.Count) return;
        var region = regions[idx];
        if (region.Outer.CurveIds == null) return;
        bool asPicked = Math.Abs(region.Area() - r.Area) <= 1e-6 * r.Area && region.Contains(r.Hint);
        bool around = Math.Abs(Math.Abs(region.Outer.SignedArea(0.001)) - r.Area) <= 1e-6 * r.Area && region.Outer.Contains(r.Hint);
        if (asPicked || around) _upgrades.Add(new PickUpgrade(r, r with { Curves = region.Outer.CurveIdSet() }));
    }

    /// <summary>
    /// A face or edge pick without a name (made before v194) found by where it was, exactly there (to a millionth of
    /// the part's size, its direction too): noted with the name of the one found, where that name is its alone.
    /// </summary>
    private void NoteName(EvalBody body, TopoRef r, int idx)
    {
        if (r.Name != null || body.Shape == null) return;
        if (TopoResolver.At(MeshOf(body), r, 1e-6) != idx) return;
        var name = TopoNames.Of(body, r.Kind, idx, Kernel, Tessellation);
        if (name == null || TopoNames.Find(body, r.Kind, name, Kernel, Tessellation) != idx) return;
        _upgrades.Add(new PickUpgrade(new BodyTopoRef(body.Key, r), new BodyTopoRef(body.Key, r with { Name = name })));
    }

    // ---------------- values ----------------

    // Expressions are evaluated before the timeline runs (ParameterTable.Build writes Value/Error onto each Expr), so
    // these only read the result and turn an error into a feature error. Values are in base units: mm and radians.
    private static double Value(Expr e, string what)
    {
        if (e.Error != null) throw new FeatureException($"{what}: {e.Error}");
        if (double.IsNaN(e.Value)) throw new FeatureException($"{what} is not evaluated.");
        return e.Value;
    }

    /// <summary>Evaluated length (mm) of an expression property.</summary>
    public double Length(Expr e, string what = "Value") => Value(e, what);
    /// <summary>Evaluated angle (radians).</summary>
    public double Angle(Expr e, string what = "Angle") => Value(e, what);
    public double Number(Expr e, string what = "Value") => Value(e, what);
    public int Count(Expr e, string what = "Count")
    {
        var v = Value(e, what);
        if (v < 1 || v > 100000 || Math.Abs(v - Math.Round(v)) > 1e-9) throw new FeatureException($"{what} must be a whole number between 1 and 100000.");
        return (int)Math.Round(v);
    }

    // ---------------- references ----------------

    /// <summary>
    /// World-space frame of a plane reference. Flip keeps the origin and X direction and negates Y, which reverses the
    /// normal (Z = X × Y) and mirrors local v coordinates.
    /// </summary>
    public Frame3d ResolvePlane(PlaneRef r)
    {
        Frame3d f = r.Kind switch
        {
            PlaneRefKind.OriginXY => Frame3d.XY,
            PlaneRefKind.OriginXZ => Frame3d.XZ,
            PlaneRefKind.OriginYZ => Frame3d.YZ,
            PlaneRefKind.Construction => State.Construction.TryGetValue(r.FeatureId ?? "", out var c) && c.Kind == ConstructionKind.Plane
                ? c.Plane : throw new FeatureException($"Construction plane '{r.FeatureId}' is missing."),
            PlaneRefKind.Face => FacePlane(r.BodyKey!, r.Face!.Value, r.FaceNote),
            PlaneRefKind.Custom => r.Frame ?? Frame3d.XY,
            _ => Frame3d.XY,
        };
        return r.Flip ? new Frame3d(f.Origin, f.XDir, -f.YDir) : f;
    }

    /// <summary>Frame on a planar body face: normal = outward face normal, origin = projection of the world origin.</summary>
    public Frame3d FacePlane(string bodyKey, TopoRef face, TopoNote? note = null)
    {
        var (body, mesh, idx) = ResolveTopo(bodyKey, face, note);
        var mf = mesh.Faces[idx];
        if (mf.Kind != SurfaceKind.Plane) throw new FeatureException($"Face {idx} of {BodyName(body)} is not planar.");
        // The kernel's exact plane normal when it reported one, else the normal averaged from the face's triangles.
        var n = mf.Direction.IsZero() ? mesh.FaceNormal(idx) : mf.Direction.Normalized();
        var world = ComponentToWorld(body.ComponentId);
        var p = mesh.FaceCentroid(idx);
        var plane = new Plane3d(p, n);
        // Origin at the foot of the perpendicular from the component origin, not at the face centroid: it depends only
        // on the plane, so it stays put when the face is resized. Built in component space, then moved to world.
        Frame3d frame;
        if (note?.Since(body.Placed) is { } since)
        {
            // The body was moved as a whole since the face was picked (a Move before the sketch turned it another
            // way): the frame the face had then, carried along with it, so what stands on the face keeps its place on
            // it and turns with it. The frame then is made as below, on the face's plane moved back by that motion.
            var back = since.Inverse();
            var n0 = back.TransformNormal(n);
            var then = Frame3d.FromNormal(new Plane3d(back.TransformPoint(p), n0).Project(Vec3d.Zero), n0);
            frame = Frame3d.FromNormal(plane.Project(since.TransformPoint(then.Origin)), n, since.TransformVector(then.XDir));
        }
        else frame = Frame3d.FromNormal(plane.Project(Vec3d.Zero), n);
        return world.IsIdentity ? frame : frame.Transformed(world);
    }

    /// <summary>World-space axis of an axis reference; Flip reverses its direction.</summary>
    public Axis3d ResolveAxis(AxisRef r)
    {
        Axis3d a;
        switch (r.Kind)
        {
            case AxisRefKind.OriginX: a = Axis3d.X; break;
            case AxisRefKind.OriginY: a = Axis3d.Y; break;
            case AxisRefKind.OriginZ: a = Axis3d.Z; break;
            case AxisRefKind.Construction:
                a = State.Construction.TryGetValue(r.FeatureId ?? "", out var c) && c.Kind == ConstructionKind.Axis ? c.Axis : throw new FeatureException($"Construction axis '{r.FeatureId}' is missing.");
                break;
            case AxisRefKind.SketchLine:
                {
                    var sk = Sketch(r.FeatureId!);
                    if (!sk.Model.Exists(r.SketchCurveId)) throw new FeatureException("The sketch line used as axis was deleted.");
                    var crv = sk.Model.ToCurve2d(r.SketchCurveId);
                    if (crv is not LineSeg2d ln) throw new FeatureException("Axis must be a sketch line.");
                    a = new Axis3d(sk.Frame.PointAt(ln.A), sk.Frame.VectorAt(ln.B - ln.A));
                    break;
                }
            case AxisRefKind.Edge:
                {
                    var (body, mesh, idx) = ResolveTopo(r.BodyKey!, r.Topo!.Value);
                    var e = mesh.Edges[idx];
                    // A straight edge gives the line through its end points (direction start → end); a circle or
                    // ellipse gives its centre axis.
                    a = e.Kind switch
                    {
                        CurveKind.Line => new Axis3d(e.Points.Count > 0 ? e.Points[0] : e.Origin, e.Points.Count > 1 ? e.Points[^1] - e.Points[0] : e.Direction),
                        CurveKind.Circle or CurveKind.Ellipse => new Axis3d(e.Origin, e.Direction),
                        _ => throw new FeatureException("Axis edge must be straight or circular."),
                    };
                    a = a.Transformed(ComponentToWorld(body.ComponentId));
                    break;
                }
            case AxisRefKind.Face:
                {
                    var (body, mesh, idx) = ResolveTopo(r.BodyKey!, r.Topo!.Value);
                    var f = mesh.Faces[idx];
                    // Surfaces of revolution carry their axis in Origin/Direction (a sphere's Origin is its centre).
                    if (f.Kind is not (SurfaceKind.Cylinder or SurfaceKind.Cone or SurfaceKind.Torus or SurfaceKind.Revolution or SurfaceKind.Sphere))
                        throw new FeatureException("Axis face must be cylindrical, conical or toroidal.");
                    a = new Axis3d(f.Origin, f.Direction).Transformed(ComponentToWorld(body.ComponentId));
                    break;
                }
            case AxisRefKind.Custom: a = r.Axis ?? Axis3d.Z; break;
            default: a = Axis3d.Z; break;
        }
        return r.Flip ? new Axis3d(a.Origin, -a.Direction) : a;
    }

    public SketchEval Sketch(string id) =>
        State.Sketches.TryGetValue(id, out var s) ? s : throw new FeatureException($"Sketch '{Doc.FindFeature(id)?.Name ?? id}' is not available at this point of the timeline.");

    /// <summary>
    /// Resolves profile references into planar profiles, one per sketch plane. Region indices are re-matched
    /// by centroid/area when the sketch changed (Fusion keeps your profile selection through edits).
    /// </summary>
    public List<PlanarProfile> ResolveProfiles(IReadOnlyList<ProfileRef> refs)
    {
        if (refs.Count == 0) throw new FeatureException("Select at least one profile.");
        var result = new List<PlanarProfile>();
        // One PlanarProfile per sketch: all regions picked from that sketch share its plane, so the kernel can build
        // them in one go.
        foreach (var group in refs.GroupBy(r => r.SketchId))
        {
            var sk = Sketch(group.Key);
            var regions = new List<Region2d>();
            // Two references that re-match to the same region after an edit must not use it twice.
            var used = new HashSet<int>();
            foreach (var r in group)
            {
                if (r.TextId != 0) { regions.AddRange(TextRegions(sk, r.TextId, group.Key)); continue; }
                // A region cut into pieces by a curve drawn across it later: the pieces, together the region picked.
                if (SplitPieces(sk.Regions, r) is { } pieces)
                {
                    foreach (var i in pieces) if (used.Add(i)) regions.Add(sk.Regions[i]);
                    continue;
                }
                var idx = MatchRegion(sk.Regions, r);
                if (idx < 0) throw new FeatureException($"A profile of {Doc.FindFeature(group.Key)?.Name ?? group.Key} no longer exists. Re-select the profile.");
                NoteCurves(r, sk.Regions, idx);
                if (used.Add(idx)) regions.Add(sk.Regions[idx]);
            }
            result.Add(new PlanarProfile(sk.Frame, regions));
        }
        return result;
    }

    /// <summary>
    /// The pieces a picked region was cut into by curves drawn across it since (v194), or null. Where no region is
    /// bounded by the very curves the pick noted, the regions bounded only by those curves and curves drawn after them
    /// (higher ids), each with at least one of the noted curves round it, are its pieces
    /// if together they have its area (to 1 %): a line drawn across a rectangle leaves the extrude the whole rectangle,
    /// in two pieces joined again, and not one half. Null without noted curves or where that does not hold (the region
    /// changed otherwise: then <see cref="MatchRegion"/>).
    /// </summary>
    public static List<int>? SplitPieces(IReadOnlyList<Region2d> regions, ProfileRef r)
    {
        if (r.Curves is not { Count: > 0 } curves || r.Area <= 0) return null;
        if (regions.Any(g => g.Outer.CurveIdSet().SequenceEqual(curves))) return null;
        int newest = curves.Max();
        var noted = curves.ToHashSet();
        var pieces = new List<int>();
        for (int i = 0; i < regions.Count; i++)
        {
            var ids = regions[i].Outer.CurveIdSet();
            if (ids.Count == 0 || !ids.Any(noted.Contains) || ids.Any(id => !noted.Contains(id) && id <= newest)) continue;
            pieces.Add(i);
        }
        if (pieces.Count < 2) return null;
        double area = pieces.Sum(i => regions[i].Area());
        return Math.Abs(area - r.Area) <= 0.01 * r.Area ? pieces : null;
    }

    /// <summary>Index of the region matching a reference, or -1.</summary>
    public static int MatchRegion(IReadOnlyList<Region2d> regions, ProfileRef r)
    {
        if (regions.Count == 0) return -1;
        // Same region = centroid within 2 % of the region's size (√area) and area within 2 %, with tiny absolute floors
        // so near-zero areas still compare. Sketch coordinates, mm and mm².
        bool Close(Region2d reg)
        {
            var c = GeometryUtil.RegionCentroid(reg);
            var size = Math.Max(1e-6, Math.Sqrt(Math.Max(r.Area, 1e-12)));
            return Vec2d.Distance(c, r.Hint) < 0.02 * size + 1e-6 && Math.Abs(reg.Area() - r.Area) <= 0.02 * Math.Max(r.Area, 1e-9) + 1e-9;
        }
        // First by the curves around it (v194), where the pick has them: the one region whose outside is made of the
        // same sketch curves is the region picked, however its size, place or holes changed; where several are (the
        // two moons and the lens two crossing circles make are all of both circles), the rules below choose among
        // those alone. Where none is (a curve deleted, or one drawn across it), the rules below choose as before.
        if (r.Curves is { Count: > 0 } curves)
        {
            var same = Enumerable.Range(0, regions.Count).Where(i => regions[i].Outer.CurveIdSet().SequenceEqual(curves)).ToList();
            if (same.Count == 1) return same[0];
            if (same.Count > 1)
            {
                if (r.Region >= 0 && same.Contains(r.Region) && Close(regions[r.Region])) return r.Region;
                foreach (var i in same) if (Close(regions[i])) return i;
                foreach (var i in same.OrderBy(i => regions[i].Area())) if (regions[i].Contains(r.Hint)) return i;
                return same.OrderBy(i => Vec2d.Distance(GeometryUtil.RegionCentroid(regions[i]), r.Hint)).First();
            }
        }
        // Order of attempts: the stored index if it still fits, then any region that fits (the list was renumbered).
        if (r.Region >= 0 && r.Region < regions.Count && Close(regions[r.Region])) return r.Region;
        for (int i = 0; i < regions.Count; i++) if (Close(regions[i])) return i;
        // Nothing is where the picked region was, but the region in its place in the list (the list is ordered by
        // position) is exactly its size: the picked region carried along unchanged when the sketch's geometry moved
        // together (a hole drawn on projected edges, when the part it was drawn on is moved). It is taken before the
        // hint point below: that point stays where the region was, inside the region that was around it, and a cut
        // took that whole region instead of the hole. (Found in v193: holes in a sheet metal plate, drawn on its
        // projected outline, and the plate moved by its sketch; the plate was cut away and only the holes' discs left.)
        if (r.Region >= 0 && r.Region < regions.Count && Math.Abs(regions[r.Region].Area() - r.Area) <= 1e-6 * Math.Max(r.Area, 1e-9) + 1e-12) return r.Region;
        // A region whose outside encloses exactly the area picked, the picked point inside that outside: the region
        // picked, with something drawn inside it since (a hole now, its point perhaps in the hole). Before the rule
        // below, which takes the smallest region around the point: a square drawn in the middle of an extruded square
        // in a design made before v194 (its pick noting no curves) took the new square, and the box became it.
        if (r.TextId == 0 && r.Area > 0 && EnclosesPick(regions, r) is var around and >= 0) return around;
        // Geometry changed size (e.g. a dimension edit): fall back to the region containing the hint point,
        // preferring the smallest one (an island rather than the region around it).
        int best = -1; double bestArea = double.MaxValue;
        for (int i = 0; i < regions.Count; i++)
            if (regions[i].Contains(r.Hint)) { var a = regions[i].Area(); if (a < bestArea) { bestArea = a; best = i; } }
        if (best >= 0) return best;
        // Last resort: a sketch with a single region (and a valid stored index, i.e. 0) keeps using it.
        if (r.Region >= 0 && r.Region < regions.Count && regions.Count == 1) return 0;
        return -1;
    }

    /// <summary>
    /// The one region whose outside encloses exactly the area of a pick (to a millionth) with the picked point inside
    /// that outside, or -1 (none, or more than one).
    /// </summary>
    private static int EnclosesPick(IReadOnlyList<Region2d> regions, ProfileRef r)
    {
        int found = -1;
        for (int i = 0; i < regions.Count; i++)
        {
            if (Math.Abs(Math.Abs(regions[i].Outer.SignedArea(0.001)) - r.Area) > 1e-6 * r.Area || !regions[i].Outer.Contains(r.Hint)) continue;
            if (found >= 0) return -1;
            found = i;
        }
        return found;
    }

    /// <summary>Reference to region <paramref name="index"/> with the centroid and area hints <see cref="MatchRegion"/>
    /// uses.</summary>
    public static ProfileRef MakeProfileRef(string sketchId, IReadOnlyList<Region2d> regions, int index) =>
        new(sketchId, index, GeometryUtil.RegionCentroid(regions[index]), regions[index].Area())
        { Curves = regions[index].Outer.CurveIds != null ? regions[index].Outer.CurveIdSet() : null };

    /// <summary>Profile reference standing for a whole sketch text (all its filled glyphs).</summary>
    public static ProfileRef MakeTextProfileRef(string sketchId, Sketching.SketchModel model, int textId)
    {
        var f = model.FrameOf(model.Text(textId));
        return new ProfileRef(sketchId, -1, f.Center, 0) { TextId = textId };
    }

    /// <summary>Filled glyph regions of a sketch text used as a profile.</summary>
    private List<Region2d> TextRegions(SketchEval sk, int textId, string sketchId)
    {
        var name = Doc.FindFeature(sketchId)?.Name ?? sketchId;
        var t = sk.Model.TryText(textId) ?? throw new FeatureException($"A text of {name} used as a profile was deleted. Re-select the profile.");
        if (t.IsStrokeFont) throw new FeatureException($"Single-line (Hershey) text has no closed profiles: use Emboss with Engrave Strokes, or an outline font.");
        if (t.Construction) throw new FeatureException("Construction text has no profiles.");
        var rs = sk.Model.TextRegions(textId);
        if (rs.Count == 0) throw new FeatureException($"The text \"{t.Text}\" has no glyphs to use as a profile{(sk.Model.TextGeometryOf(t).Note is { } n ? ": " + n : ".")}");
        return rs;
    }

    // ---------------- bodies ----------------

    /// <summary>Finds a body by key, or by its display name (scripts may refer to "Body2").</summary>
    public EvalBody Body(string key) => State.Body(key)
        ?? State.Bodies.FirstOrDefault(b => string.Equals(BodyName(b), key, StringComparison.OrdinalIgnoreCase))
        ?? throw new FeatureException($"Body '{Doc.Bodies.GetValueOrDefault(key)?.Name ?? key}' does not exist at this point of the timeline.");
    public string BodyName(EvalBody b) => Doc.Bodies.TryGetValue(b.Key, out var m) && m.Name != null ? m.Name : b.DefaultName;
    public IEnumerable<EvalBody> SolidBodies => State.Bodies.Where(b => b.Shape != null);

    public ShapeMesh MeshOf(EvalBody b) => b.Mesh(Kernel, Tessellation);

    /// <summary>Resolves a face/edge reference on a body to its current topological index.</summary>
    /// <remarks>
    /// Kernels renumber faces and edges whenever an upstream feature changes the body, so the stored index is only a
    /// first guess: TopoResolver checks it against the stored hint point and direction and otherwise picks the closest
    /// matching face or edge.
    /// </remarks>
    public (EvalBody Body, ShapeMesh Mesh, int Index) ResolveTopo(string bodyKey, TopoRef r, TopoNote? note = null)
    {
        var body = Body(bodyKey);
        var mesh = MeshOf(body);
        var picked = r;
        // By its name first (v194): the face or edge so named is the one picked, wherever it is now and whatever its
        // number. Where the pick has no name (designs saved before), or the name is gone, as before.
        if (ByName(body, r) is var named and >= 0) return (body, mesh, named);
        // With a note of which face or edge it was (v193): the one still where it was picked (whatever its index now:
        // an upstream change that left it in place must not hand it to another face that took its place among the
        // body's faces), else the one the note names while the note fits the body; otherwise, and for picks without a
        // note (designs saved before), by where it was, as before.
        // A note taken in the body's own frame looks for the pick carried along with the body by how it has been moved
        // as a whole since (a Move before it turned another way): where the pick was is then where it is now.
        int idx;
        if (note == null) idx = TopoResolver.Resolve(mesh, r);
        else
        {
            if (note.Since(body.Placed) is { } since) r = TopoNote.Moved(r, since);
            int at = TopoResolver.At(mesh, r);
            idx = at >= 0 ? at : note.Find(mesh, r.Hint, body.Placed) ?? TopoResolver.Resolve(mesh, r);
        }
        var count = r.Kind == TopoKind.Face ? mesh.Faces.Count : mesh.Edges.Count;
        if (idx < 0 || idx >= count) throw new FeatureException($"A selected {r.Kind.ToString().ToLowerInvariant()} of {BodyName(body)} can no longer be found. Re-select it.");
        NotFoundByName(body, r, idx);
        // (Only a pick found where it was made: one carried along with its body by a move since is left as it is.)
        if (picked == r) NoteName(body, picked, idx);
        return (body, mesh, idx);
    }

    /// <summary>
    /// The index of a picked face or edge on a body, -1 where it is not found: by its name first, by where it was
    /// otherwise (with a word where the one found there is not related to the name).
    /// </summary>
    public int FindTopo(EvalBody body, TopoRef r)
    {
        if (ByName(body, r) is var named and >= 0) return named;
        int idx = TopoResolver.Resolve(MeshOf(body), r);
        if (idx >= 0) { NotFoundByName(body, r, idx); NoteName(body, r, idx); }
        return idx;
    }

    /// <summary>The face or edge a pick names on a body (<see cref="TopoNames"/>); -1 where it has no name, or none or
    /// more than one has it now.</summary>
    private int ByName(EvalBody body, TopoRef r)
    {
        if (r.Name == null || body.Shape == null) return -1;
        int named = TopoNames.Find(body, r.Kind, r.Name, Kernel, Tessellation);
        if (named < 0 && Earlier(r.Name)) return ByEarlierName(body, r);
        if (named < 0 || !r.Name.Contains('#')) return named;
        // A name told apart from others of its source by "#k" (the faces of a box, a face cut in two) is held to its
        // order among them, which a change further back can turn round: among those, the one still where the pick
        // was is taken first, the order only where none is.
        var siblings = TopoNames.Siblings(body, r.Kind, r.Name, Kernel, Tessellation);
        int at = TopoResolver.At(MeshOf(body), r);
        return at >= 0 && siblings.Contains(at) ? at : named;
    }

    /// <summary>Whether a name may be one that v194 or v195 gave a face of a feature that then had no names of its own:
    /// "&lt;feature&gt;:new".</summary>
    private static bool Earlier(string name) => name.Contains(":new", StringComparison.Ordinal);

    /// <summary>
    /// A pick saved by v194 or v195 on a face or edge that has a better name now: found just as those found it (by its
    /// order among the feature's faces, the one still in its place first), and noted with its name of today, so that it
    /// is held to that from here on.
    /// </summary>
    private int ByEarlierName(EvalBody body, TopoRef r)
    {
        int named = TopoNames.Find(body, r.Kind, r.Name!, Kernel, Tessellation, old: true);
        if (named < 0) return -1;
        if (r.Name!.Contains('#'))
        {
            int at = TopoResolver.At(MeshOf(body), r);
            if (at >= 0 && TopoNames.Siblings(body, r.Kind, r.Name!, Kernel, Tessellation, old: true).Contains(at)) named = at;
        }
        var now = TopoNames.Of(body, r.Kind, named, Kernel, Tessellation);
        if (now != null && TopoNames.Find(body, r.Kind, now, Kernel, Tessellation) == named)
            _upgrades.Add(new PickUpgrade(new BodyTopoRef(body.Key, r), new BodyTopoRef(body.Key, r with { Name = now })));
        return named;
    }

    /// <summary>
    /// A pick whose name is gone, found by where it was instead: said in words unless the one found is of the same
    /// face (a piece of it, or for an edge one of its faces), so a different edge is never taken without a word.
    /// </summary>
    private void NotFoundByName(EvalBody body, TopoRef r, int idx)
    {
        if (r.Name == null || body.Shape == null) return;
        var now = TopoNames.Of(body, r.Kind, idx, Kernel, Tessellation);
        if (now != null && TopoNames.Related(r.Name, now)) return;
        if (Earlier(r.Name) && TopoNames.Of(body, r.Kind, idx, Kernel, Tessellation, old: true) is { } then && TopoNames.Related(r.Name, then)) return;
        var kind = r.Kind.ToString().ToLowerInvariant();
        Warning($"A selected {kind} of {BodyName(body)} is not there any more; the {kind} now where it was is used. Check it, or re-select it.");
    }

    /// <summary>Resolves many references on one body (used for fillet/chamfer edges, shell faces).</summary>
    public List<int> ResolveTopos(string bodyKey, IEnumerable<TopoRef> refs)
    {
        var body = Body(bodyKey);
        var mesh = MeshOf(body);
        var list = new List<int>();
        foreach (var r in refs)
        {
            // By its name first (v194), then by where it was, as ResolveTopo.
            var idx = ByName(body, r);
            if (idx < 0)
            {
                idx = TopoResolver.Resolve(mesh, r);
                if (idx < 0) throw new FeatureException($"A selected {r.Kind.ToString().ToLowerInvariant()} of {BodyName(body)} can no longer be found. Re-select it.");
                NotFoundByName(body, r, idx);
                NoteName(body, r, idx);
            }
            if (!list.Contains(idx)) list.Add(idx);
        }
        return list;
    }

    /// <summary>Next key for a body made by this feature: "&lt;feature id&gt;.&lt;n&gt;", n counting from 0 per
    /// evaluation.</summary>
    public string NewBodyKey() => $"{Feature.Id}.{_bodyCounter++}";

    /// <summary>Adds a new body (Fusion "New Body").</summary>
    public EvalBody AddBody(Shape shape, string? componentId = null, string? key = null, Imaging.ColorRgba? color = null, string? name = null, Materials.PbrMaterial? material = null, ShapeMesh? sourceMesh = null,
        IReadOnlyList<(TopoRef Face, Imaging.ColorRgba Color)>? faceColors = null, EvalBody? from = null)
    {
        State.BodyCounter++;
        var b = new EvalBody(key ?? NewBodyKey(), shape, componentId ?? Feature.ComponentId, Feature.Id, State.BodyCounter)
        { SourceColor = color, SourceName = name, SourceMaterial = material, SourceMesh = sourceMesh, SourceFaceColors = faceColors };
        b.NameOrigin = new NameOrigin(from, Feature.Id, SourcesIn(b.ComponentId)) { Tool = ToolIn(b.ComponentId), Others = _others, Skins = Skins };
        State.AddBody(b);
        return b;
    }

    /// <summary>
    /// The names this feature gives the faces it makes (<see cref="TopoNames"/>), in world coordinates; set by a
    /// feature before it adds or changes bodies (an extrude: one per side and end of its tool). Null: none, the faces it
    /// makes are named "&lt;feature&gt;:new".
    /// </summary>
    public IReadOnlyList<NameSource>? NameSources { get; set; }

    /// <summary>
    /// The names of the faces of the tool this feature makes (v196, world coordinates; <see cref="ToolNames"/>); set by a
    /// feature before it adds or changes bodies with that tool, as <see cref="NameSources"/> is.
    /// </summary>
    public ToolNames? Tool { get; set; }

    /// <summary>The skins this feature makes under a body's faces (Shell), set before the bodies are.</summary>
    internal SkinNames? Skins { get; set; }

    /// <summary>The other bodies that go into the one being stored.</summary>
    private IReadOnlyList<(EvalBody Body, Mat4d To)>? _others;

    /// <summary>Notes the other bodies that go into <paramref name="into"/>, whose faces keep their names in it, while
    /// <paramref name="store"/> puts the result in the model.</summary>
    internal List<string> With(EvalBody into, IEnumerable<EvalBody> others, Func<List<string>> store)
    {
        var toInto = ComponentToWorld(into.ComponentId).Inverse();
        _others = others.Select(o => (o, o.ComponentId == into.ComponentId ? Mat4d.Identity : toInto * ComponentToWorld(o.ComponentId))).ToList();
        try { return store(); } finally { _others = null; }
    }

    private ToolNames? ToolIn(string componentId)
    {
        if (Tool == null) return null;
        var w = ComponentToWorld(componentId);
        return w.IsIdentity ? Tool : Tool.Transformed(w.Inverse());
    }

    /// <summary><see cref="NameSources"/> in the coordinates of a component's bodies.</summary>
    private IReadOnlyList<NameSource>? SourcesIn(string componentId)
    {
        if (NameSources is not { Count: > 0 } sources) return null;
        var w = ComponentToWorld(componentId);
        if (w.IsIdentity) return sources;
        var toLocal = w.Inverse();
        return sources.Select(x => x.Transformed(toLocal)).ToList();
    }

    /// <summary>Adds a display-only body (e.g. mesh-imported geometry when the kernel cannot accept it).</summary>
    public EvalBody AddReferenceBody(ShapeMesh mesh, string componentId, Imaging.ColorRgba? color, string? name, Materials.PbrMaterial? material = null,
        IPoseSource? poseSource = null, int posePart = -1)
    {
        State.BodyCounter++;
        var b = new EvalBody(NewBodyKey(), null, componentId, Feature.Id, State.BodyCounter, mesh)
        { SourceColor = color, SourceName = name, SourceMaterial = material, PoseSource = poseSource, PosePart = posePart };
        State.AddBody(b);
        return b;
    }

    /// <summary>Gives a body a new shape in place (same key, so names, appearance and references carry over).</summary>
    public void ReplaceBody(EvalBody body, Shape shape)
    {
        Writable(body);
        var changed = body.WithShape(shape);
        changed.NameOrigin = new NameOrigin(body, Feature.Id, SourcesIn(body.ComponentId)) { Tool = ToolIn(body.ComponentId), Others = _others, Skins = Skins };
        State.ReplaceBody(changed);
    }

    /// <summary>Replaces a body's shape with a transformed copy (Move, Scale): its imported appearance moves with it.</summary>
    public void ReplaceBodyMoved(EvalBody body, Shape shape, Mat4d moved)
    {
        Writable(body);
        var changed = body.WithShape(shape, moved);
        changed.NameOrigin = new NameOrigin(body, Feature.Id, null, moved);
        State.ReplaceBody(changed);
        Threads.ThreadService.OnBodyMoved(State, body.Key, moved);
        Sheet.SheetService.OnBodyMoved(State, body.Key, moved);
    }

    /// <summary>Adds a transformed copy of a body (Copy, patterns) that keeps its imported colour and appearance.</summary>
    public EvalBody AddBodyCopy(EvalBody source, Shape shape, Mat4d moved)
    {
        var copy = AddBody(shape, source.ComponentId, color: source.SourceColor, material: source.SourceMaterial, sourceMesh: source.SourceMesh?.Transformed(moved),
            faceColors: source.SourceFaceColorsMoved(moved));
        copy.FacePaint = source.FacePaintMoved(moved);
        copy.Placed = moved * source.Placed;
        copy.NameOrigin = new NameOrigin(source, Feature.Id, null, moved);
        Threads.ThreadService.OnBodyCopied(State, source.Key, copy.Key, moved);
        Sheet.SheetService.OnBodyCopied(State, source.Key, copy.Key, moved);
        return copy;
    }
    public void RemoveBody(string key)
    {
        if (State.Bodies.FirstOrDefault(b => b.Key == key) is { } body) Writable(body);
        State.RemoveBody(key); State.Sheets.Remove(key); State.Unfolded.Remove(key);
    }

    /// <summary>
    /// Refuses a change to a body that comes from a linked model (Features/LinkedModelFeature): such bodies are a copy
    /// of another design and stay as they are until the link is broken. The linked model itself may make them.
    /// </summary>
    private void Writable(EvalBody body)
    {
        if (body.CreatedBy == Feature.Id) return;
        if (LinkedModelFeature.Of(Doc, body) is { } link) throw new FeatureException(LinkedModelFeature.ReadOnlyMessage(link.SourceName));
    }

    /// <summary>True for a body that comes from a linked model (read-only; automatic targets leave it out).</summary>
    public bool IsLinked(EvalBody body) => body.CreatedBy != Feature.Id && LinkedModelFeature.Of(Doc, body) != null;

    /// <summary>
    /// Whether a body is of a part inserted from a file (STEP, STL, glTF, a KiCad footprint's model): its component,
    /// or one above it, came from the import, or the import made it. A tool changes it only when it is chosen.
    /// </summary>
    public bool IsInserted(EvalBody body)
    {
        if (body.CreatedBy != Feature.Id && Doc.FindFeature(body.CreatedBy) is ImportFeature) return true;
        var c = Doc.FindComponent(body.ComponentId);
        for (int guard = 0; c != null && guard < 256; guard++)
        {
            if (c.IsImported) return true;
            c = c.ParentId != null ? Doc.FindComponent(c.ParentId) : null;
        }
        return false;
    }

    /// <summary>Whether a body, or its component or one above it, was hidden when the feature was made (Feature.HiddenWhenMade).</summary>
    public bool HiddenWhenMade(EvalBody body)
    {
        var h = Feature.HiddenWhenMade;
        if (h == null || h.Count == 0) return false;
        if (h.Contains(body.Key)) return true;
        var c = Doc.FindComponent(body.ComponentId);
        for (int guard = 0; c != null && guard < 256; guard++)
        {
            if (h.Contains(c.Id)) return true;
            c = c.ParentId != null ? Doc.FindComponent(c.ParentId) : null;
        }
        return false;
    }

    /// <summary>The name of the inserted part a body is of: its topmost imported component, or the body's own name.</summary>
    private string PartName(EvalBody body)
    {
        string? name = null;
        var c = Doc.FindComponent(body.ComponentId);
        for (int guard = 0; c != null && guard < 256; guard++)
        {
            if (c.IsImported) name = c.Name;
            c = c.ParentId != null ? Doc.FindComponent(c.ParentId) : null;
        }
        return name ?? body.SourceName ?? body.DefaultName;
    }

    // ---------------- components ----------------

    /// <summary>Component-local → world transform (product of occurrence placements up to the root; joints override placements).</summary>
    public Mat4d ComponentToWorld(string componentId) => ComponentToWorld(Doc, State, componentId);

    /// <summary>
    /// Component-local → world transform of an evaluated design: each occurrence's placement solved by the joints
    /// (<see cref="EvalState.Placements"/>) or, for a component no joint moves, its stored transform. With a null
    /// <paramref name="state"/> only the stored transforms are used.
    /// </summary>
    public static Mat4d ComponentToWorld(Document doc, EvalState? state, string componentId)
    {
        var m = Mat4d.Identity;
        var c = doc.FindComponent(componentId);
        int guard = 0;
        // Walk up to the root, pre-multiplying each parent's placement: world = P_root · ... · P_parent · P_self. The
        // guard stops a corrupt (cyclic) parent chain from looping forever.
        while (c != null && guard++ < 256)
        {
            m = (state != null && state.Placements.TryGetValue(c.Id, out var placed) ? placed : c.Transform) * m;
            c = c.ParentId != null ? doc.FindComponent(c.ParentId) : null;
        }
        return m;
    }

    /// <summary>Maps a shape built in world space into a component's local space.</summary>
    public Shape WorldToComponent(Shape s, string componentId)
    {
        var w = ComponentToWorld(componentId);
        return w.IsIdentity ? s : Kernel.Transform(s, w.Inverse());
    }

    // ---------------- Fusion-style operations ----------------

    /// <summary>
    /// Combines a tool shape (in world space) with the model like Fusion's Operation drop-down:
    /// NewBody adds the tool (merging touching pieces, one body per lump); Join unions it with the
    /// targets (or every body it touches); Cut subtracts it; Intersect keeps the common volume.
    /// Bodies split into several lumps become several bodies. Returns the affected/created body keys.
    /// </summary>
    public List<string> ApplyOperation(Shape tool, FeatureOperation op, IReadOnlyList<string>? targets = null)
    {
        var affected = new List<string>();
        var toolBounds = Kernel.Bounds(tool);
        if (toolBounds.IsEmpty) throw new FeatureException("The feature produced no geometry.");
        // A tool that cuts (or is kept only where it meets the bodies) is not in the result: it is noted, so that the
        // feature's dialog can show it see-through while it is open (EvalState.Tools).
        if (op is FeatureOperation.Cut or FeatureOperation.Intersect) State.Tools.Add(new ToolShown(Feature.Id, op, tool));

        // Explicit targets when given; otherwise the solids whose world bounding box overlaps the tool's (a box test
        // only, so a body whose box overlaps the tool's without the solids touching is still a target), less those a
        // tool is not to change by itself (the author's ruling, 21 Dec 2026, after a maker's connector of three solids
        // read from STEP: a sketch drawn on it and extruded took its body and the washer in it into one union, 12 s at
        // every change of the dialog):
        //   - a body of an inserted part (STEP, STL, a KiCad footprint) or of a linked model, read-only as it were:
        //     "Step/STL parts I insert are changed only when picked, like linked models already are";
        //   - a body that was hidden when the feature was made, itself or its component: "If a body is non-visible join
        //     or cut bypasses the obj" (taken when the feature goes into the timeline, Feature.HiddenWhenMade, so that
        //     hiding a body later to look inside does not change what was made);
        //   - for Join, a body of another component than the feature's own: a union takes its targets into one body,
        //     which cannot belong to two components. Cut and Intersect still reach the design's own components:
        //     "Cut still reached my own components when visible".
        // Chosen under Bodies, any of them is joined, cut or intersected as before.
        var leftAlone = new List<EvalBody>();
        List<EvalBody> Targets()
        {
            if (targets is { Count: > 0 })
                return targets.Select(Body).Where(b => b.Shape != null).ToList();
            var tol = 1e-6 * Math.Max(1, toolBounds.Diagonal);
            var near = SolidBodies.Where(b => WorldBounds(b).Overlaps(toolBounds, tol)).ToList();
            var tg = new List<EvalBody>();
            foreach (var b in near)
            {
                if (IsLinked(b) || IsInserted(b) || HiddenWhenMade(b)) leftAlone.Add(b);
                else if (op == FeatureOperation.Join && b.ComponentId != Feature.ComponentId) continue;
                else tg.Add(b);
            }
            return tg;
        }
        // Said when nothing is cut or intersected and bodies were left alone that the tool passes through.
        string LeftAlone(string verb)
        {
            var parts = new List<string>();
            var inserted = leftAlone.Where(b => IsLinked(b) || IsInserted(b)).Select(b => PartName(b)).Distinct().ToList();
            if (inserted.Count > 0)
                parts.Add($"{(inserted.Count == 1 ? "The inserted part " : "The inserted parts ")}{string.Join(", ", inserted)} {(inserted.Count == 1 ? "is" : "are")} {verb} only when chosen under Bodies.");
            int hidden = leftAlone.Count(b => !IsLinked(b) && !IsInserted(b) && HiddenWhenMade(b));
            if (hidden > 0) parts.Add(hidden == 1 ? "A hidden body is left alone." : $"{hidden} hidden bodies are left alone.");
            return parts.Count == 0 ? "" : " " + string.Join(" ", parts);
        }
        switch (op)
        {
            case FeatureOperation.NewBody:
                {
                    // Bodies are stored in their component's local coordinates; features build tools in world space.
                    var local = WorldToComponent(tool, Feature.ComponentId);
                    foreach (var lump in MergedLumps(local)) affected.Add(AddBody(lump).Key);
                    break;
                }
            case FeatureOperation.Join:
                {
                    var tg = Targets();
                    // Automatic targets come from a box test: keep only the bodies the tool really meets. A body whose
                    // box merely overlaps the tool's (a peg standing in a ring's hole) would otherwise be consumed by
                    // the union and come back as a separate piece under a new key, losing its name and references.
                    if (targets is not { Count: > 0 }) tg = tg.Where(t => Meets(t, tool)).ToList();
                    // Joining to nothing behaves like New Body.
                    if (tg.Count == 0) goto case FeatureOperation.NewBody;
                    // One union of the tool and all targets; the result keeps the first target's key and component, the
                    // other targets (moved into that component's coordinates) are consumed and removed.
                    var first = tg[0];
                    // The tool as its solids, those that touch made one first (see OneByOne).
                    var tools = OneByOne(ToComponentOf(tool, first)).ToList();
                    foreach (var other in tg.Skip(1)) tools.Add(Rebase(other, first));
                    var result = Kernel.Boolean(BooleanOp.Union, first.Shape!, tools);
                    foreach (var other in tg.Skip(1)) RemoveBody(other.Key);
                    affected.AddRange(With(first, tg.Skip(1), () => StoreResult(first, result)));
                    break;
                }
            case FeatureOperation.Cut:
                {
                    var tg = Targets();
                    if (tg.Count == 0) { Warning(leftAlone.Count > 0 ? "Nothing to cut." + LeftAlone("cut") : "Nothing to cut: the tool does not touch any body."); break; }
                    // Each target is cut separately and keeps its own key (it may split into several bodies).
                    foreach (var t in tg)
                    {
                        var result = Kernel.Boolean(BooleanOp.Subtract, t.Shape!, OneByOne(ToComponentOf(tool, t)));
                        affected.AddRange(StoreResult(t, result));
                    }
                    break;
                }
            case FeatureOperation.Intersect:
                {
                    // Automatic targets come from a box test, so a body whose box overlaps the tool may share no volume
                    // with it (a tool in a ring's hole). Fusion leaves such a body alone instead of intersecting it to
                    // nothing; explicitly chosen targets are intersected whatever the result.
                    bool automatic = targets is not { Count: > 0 };
                    var tg = Targets();
                    int intersected = 0;
                    foreach (var t in tg)
                    {
                        var local = ToComponentOf(tool, t);
                        Shape result;
                        // The mesh kernel reports "no common volume" as an error, OpenCascade as an empty result.
                        try { result = Kernel.Boolean(BooleanOp.Intersect, t.Shape!, new[] { local }); }
                        catch (KernelException) when (automatic && !SharesVolume(t, local)) { continue; }
                        if (automatic && (Kernel.Solids(result).Count == 0 || Kernel.Bounds(result).IsEmpty)) continue;
                        intersected++;
                        affected.AddRange(StoreResult(t, result));
                    }
                    if (intersected == 0) Warning(leftAlone.Count > 0 ? "Nothing to intersect." + LeftAlone("intersected") : "Nothing to intersect: the tool does not touch any body.");
                    break;
                }
        }
        return affected;
    }

    /// <summary>
    /// Whether a tool is plainly clear of a body, told from their meshes without combining them: no triangle of the
    /// one within reach of a triangle of the other, and neither's box inside the other's (a tool wholly inside a
    /// body touches none of its skin and still meets it; that case is left to the union). Reach is ten times what
    /// a mesh may be out from its surface, so two solids that touch, or nearly, are never called apart here.
    /// </summary>
    /// <remarks>
    /// Why it is worth asking first: the boxes of a block and of a body can overlap with the two a long way apart,
    /// and the union that used to settle it costs as much as a real one. Beside a dome with a thousand hollows in
    /// its wall that was eight seconds each time Extrude's dialog showed its preview (found in v87's check in a
    /// real window: the window stopped answering). This costs a few hundredths of a second once the body's mesh
    /// is there, which in the app it is, being what is drawn.
    /// </remarks>
    private bool PlainlyApart(EvalBody body, Shape localTool)
    {
        Box3d a = Kernel.Bounds(body.Shape!), b = Kernel.Bounds(localTool);
        if (a.IsEmpty || b.IsEmpty) return false;
        bool Inside(Box3d inner, Box3d outer) => outer.Contains(inner.Min) && outer.Contains(inner.Max);
        if (Inside(a, b) || Inside(b, a)) return false;
        double size = Math.Max(a.Diagonal, b.Diagonal);
        double reach = 10 * (Tessellation.Relative ? Tessellation.LinearDeflection * size : Tessellation.LinearDeflection) + 1e-6 * size;
        ProximitySet Set(ShapeMesh m, Box3d near)
        {
            // Only the triangles within reach of the other's box can be within reach of the other.
            var set = new ProximitySet();
            for (int i = 0; i + 2 < m.Indices.Count; i += 3)
            {
                Vec3d p = m.Positions[m.Indices[i]], q = m.Positions[m.Indices[i + 1]], r = m.Positions[m.Indices[i + 2]];
                var box = new Box3d(p, p); box.Add(q); box.Add(r);
                if (box.Overlaps(near, reach)) set.AddTriangle(p, q, r);
            }
            return set;
        }
        var ofBody = Set(MeshOf(body), b);
        if (ofBody.Count == 0) return true;
        var ofTool = Set(Kernel.Tessellate(localTool, Tessellation), a);
        if (ofTool.Count == 0) return true;
        return ProximitySet.Closest(ofBody, ofTool) is { } pair && pair.Distance > reach;
    }

    /// <summary>
    /// Whether a Join tool (in world space) meets the body: their union has fewer pieces than the two have apart. A
    /// failing union counts as meeting, so the real join reports the kernel's error.
    /// </summary>
    internal bool Meets(EvalBody body, Shape worldTool)
    {
        try
        {
            var local = ToComponentOf(worldTool, body);
            if (PlainlyApart(body, local)) return false;
            int apart = Kernel.Solids(body.Shape!).Count + Kernel.Solids(local).Count;
            return Kernel.Solids(Kernel.Boolean(BooleanOp.Union, body.Shape!, new[] { local })).Count < apart;
        }
        catch (KernelException) { return true; }
    }

    /// <summary>
    /// After a failed intersection: whether the tool (in the body's coordinates) shares volume with the body, i.e.
    /// cutting the tool away would change the body's volume. A failing test counts as sharing, so the original error
    /// is reported.
    /// </summary>
    private bool SharesVolume(EvalBody body, Shape localTool)
    {
        try
        {
            var before = Kernel.MassProperties(body.Shape!).Volume;
            var rest = Kernel.Boolean(BooleanOp.Subtract, body.Shape!, new[] { localTool });
            var after = Kernel.Solids(rest).Count == 0 ? 0 : Kernel.MassProperties(rest).Volume;
            return Math.Abs(before - after) > 1e-9 * Math.Max(1, Math.Abs(before));
        }
        catch (KernelException) { return true; }
    }

    /// <summary>Stores a boolean result into a body: first lump keeps the key, extra lumps become new bodies, empty removes it.</summary>
    public List<string> StoreResult(EvalBody target, Shape result)
    {
        // Lumps = the separate solids in the result (a cut through the middle of a bar gives two).
        var lumps = Kernel.Solids(result);
        if (lumps.Count == 0 || Kernel.Bounds(result).IsEmpty)
        {
            RemoveBody(target.Key);
            Warning($"{BodyName(target)} was completely removed.");
            return new List<string>();
        }
        var keys = new List<string>();
        ReplaceBody(target, lumps.Count == 1 ? result : lumps[0]);
        keys.Add(target.Key);
        // Split-off pieces get keys derived from the original body's key and this feature, so they are stable across
        // recomputes. Which lump comes first is the kernel's order.
        for (int i = 1; i < lumps.Count; i++)
        {
            var piece = AddBody(lumps[i], target.ComponentId, $"{target.Key}/{Feature.Id}.{i}", from: target);
            piece.Placed = target.Placed; // placed as the body it came from (a face picked on it is noted in that frame)
            keys.Add(piece.Key);
        }
        return keys;
    }

    /// <summary>
    /// A tool for joining or cutting, as the solids it is made of, those that touch made one first.
    /// </summary>
    /// <remarks>
    /// A feature made from several profiles has a tool of several solids, and profiles that lie side by side (the
    /// two parts a line cuts a circle into) give solids that touch along a whole face. Handed to a kernel as one
    /// tool, that is a body with a wall inside it, two faces back to back, and where that wall ends on the body
    /// being joined four or six faces meet in one edge: "more than two faces are left meeting in one edge". (A
    /// rectangle with two corners on a circle, the part of it outside the circle and the part inside it both picked
    /// and joined to the rest of the circle: the design "Still messed up", picked one profile differently.) A new
    /// body made from such profiles was already put together first; a join or a cut now is as well.
    /// </remarks>
    private IReadOnlyList<Shape> OneByOne(Shape tool) => Kernel.Solids(tool).Count > 1 ? MergedLumps(tool) : new[] { tool };

    /// <summary>Unions touching lumps of a multi-region result so adjacent profiles make one body (Fusion behaviour).</summary>
    public IReadOnlyList<Shape> MergedLumps(Shape s)
    {
        // When the kernel reports no solids the shape is used whole. If the union fails, the lumps stay separate bodies
        // rather than failing the feature.
        var lumps = Kernel.Solids(s);
        if (lumps.Count <= 1) return lumps.Count == 0 ? new[] { s } : lumps;
        try
        {
            var fused = Kernel.Boolean(BooleanOp.Union, lumps[0], lumps.Skip(1).ToList());
            var merged = Kernel.Solids(fused);
            return merged.Count == 0 ? lumps : merged;
        }
        catch (KernelException) { return lumps; }
    }

    /// <summary>
    /// How far a "through all" tool must run from <paramref name="origin"/> along <paramref name="direction"/> to
    /// pass every body: the signed distances (mm) along that direction of the nearest and farthest corners of all
    /// bodies' world bounding boxes (component placements and joints applied), widened by a margin of 10 mm plus a
    /// tenth of the bodies' overall size. (-1000, 1000) when there are no bodies yet.
    /// </summary>
    /// <remarks>
    /// Measured from the profile itself, so a profile far from the bodies still reaches them. A tool from a start
    /// distance s that has to pass everything one way runs to max(Far, s + something): bodies wholly behind the start
    /// are not reached that way, as with any one-sided extent.
    /// </remarks>
    public (double Near, double Far) ThroughAllSpan(Vec3d origin, Vec3d direction)
    {
        var box = Box3d.Empty;
        foreach (var b in State.Bodies) box.Add(WorldBounds(b));
        if (box.IsEmpty) return (-1000, 1000);
        var d = direction.Normalized();
        double near = double.MaxValue, far = double.MinValue;
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vec3d((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
            var t = Vec3d.Dot(corner - origin, d);
            near = Math.Min(near, t); far = Math.Max(far, t);
        }
        var margin = 10 + 0.1 * box.Diagonal;
        return (near - margin, far + margin);
    }

    /// <summary>Axis-aligned bounding box of a body in world coordinates (the local box transformed, so it may be
    /// loose).</summary>
    public Box3d WorldBounds(EvalBody b)
    {
        var box = b.Shape != null ? Kernel.Bounds(b.Shape) : MeshOf(b).Bounds();
        var w = ComponentToWorld(b.ComponentId);
        return w.IsIdentity ? box : box.Transformed(w);
    }

    private Shape ToComponentOf(Shape worldTool, EvalBody body) => WorldToComponent(worldTool, body.ComponentId);

    // Re-expresses another body's shape in the coordinates of the component of `into`: other's local → world → into's
    // local.
    private Shape Rebase(EvalBody other, EvalBody into)
    {
        if (other.ComponentId == into.ComponentId) return other.Shape!;
        var m = ComponentToWorld(into.ComponentId).Inverse() * ComponentToWorld(other.ComponentId);
        return Kernel.Transform(other.Shape!, m);
    }
}

/// <summary>Small geometric helpers used by features.</summary>
public static class GeometryUtil
{
    /// <summary>Area centroid of a region (outer minus holes) from a fine polygonisation.</summary>
    public static Vec2d RegionCentroid(Region2d r)
    {
        // Shoelace formula: a accumulates twice the signed area, (cx, cy) six times the first moments, hence the
        // division by 3a at the end. The outer loop counts positive and holes negative whatever their winding. Curves
        // are polygonised with a 0.01 mm chord tolerance.
        double cx = 0, cy = 0, a = 0;
        void Acc(List<Vec2d> poly, double sign)
        {
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                var cr = Vec2d.Cross(poly[j], poly[i]);
                a += sign * cr; cx += sign * (poly[j].X + poly[i].X) * cr; cy += sign * (poly[j].Y + poly[i].Y) * cr;
            }
        }
        var outer = r.Outer.ToPolygon(0.01);
        Acc(outer, Polygon2d.SignedArea(outer) >= 0 ? 1 : -1);
        foreach (var h in r.Holes)
        {
            var hp = h.ToPolygon(0.01);
            Acc(hp, Polygon2d.SignedArea(hp) >= 0 ? -1 : 1);
        }
        if (Math.Abs(a) < 1e-15) return outer.Count > 0 ? outer[0] : Vec2d.Zero;
        return new Vec2d(cx / (3 * a), cy / (3 * a));
    }
}
