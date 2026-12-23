using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;

namespace TarazedCad.Core.Eval;

/// <summary>
/// An evaluated body (Blender's evaluated object). Immutable: modifying a body produces a new
/// EvalBody with the same <see cref="Key"/>. Tessellation is computed lazily and cached.
/// </summary>
public sealed class EvalBody
{
    // Tessellation (the exact kernel surfaces turned into triangles, with face/edge tables) and the options it was made
    // with. For a reference body the mesh is the body itself and is never recomputed.
    private ShapeMesh? _mesh;
    private TessellationOptions? _meshOptions;
    // Guards the lazy tessellation, so concurrent callers share one mesh instead of tessellating twice.
    private readonly object _gate = new();

    public EvalBody(string key, Shape? shape, string componentId, string createdBy, int order, ShapeMesh? displayMesh = null)
    {
        Key = key; Shape = shape; ComponentId = componentId; CreatedBy = createdBy; Order = order;
        if (displayMesh != null) { _mesh = displayMesh; _meshOptions = null; }
    }

    /// <summary>
    /// Stable identity of the body across recomputes: "&lt;feature id&gt;.&lt;n&gt;" from the feature that created it
    /// (extra lumps split off by a later boolean get "&lt;old key&gt;/&lt;feature id&gt;.&lt;i&gt;"). Body settings in
    /// the document (name, appearance, visibility) and later features' body and face references are all keyed by it.
    /// </summary>
    public string Key { get; }
    /// <summary>Kernel shape; null for display-only reference bodies (e.g. a mesh STEP import without a kernel shape).</summary>
    public Shape? Shape { get; }
    public string ComponentId { get; }
    /// <summary>Feature id that created this body.</summary>
    public string CreatedBy { get; }
    /// <summary>Creation order across the timeline (used for default names Body1, Body2, ...).</summary>
    public int Order { get; }
    /// <summary>How this body came to be, for naming its faces and edges (<see cref="TopoNames"/>); null where unknown.</summary>
    internal NameOrigin? NameOrigin { get; set; }
    /// <summary>
    /// How the body has been moved as a whole since it was made (v193): the Moves and Copies, Aligns, Scales, pattern and
    /// mirror copies and moves into another component it has had, applied in turn; the identity for a body never moved.
    /// A face or edge picked on it is noted in its own frame (<see cref="TopoNote"/>), so the pick still holds when a
    /// Move before it later turns the body another way.
    /// </summary>
    public Mat4d Placed { get; internal set; } = Mat4d.Identity;
    /// <summary>Colour from an imported file.</summary>
    public ColorRgba? SourceColor { get; init; }
    public string? SourceName { get; init; }
    /// <summary>Material from an imported file that carries full appearances (glTF/GLB, with textures).</summary>
    public Materials.PbrMaterial? SourceMaterial { get; init; }
    /// <summary>Re-poses this (imported, animated) body's mesh; null for ordinary bodies.</summary>
    public IPoseSource? PoseSource { get; init; }
    /// <summary>This body's part index in <see cref="PoseSource"/>.</summary>
    public int PosePart { get; init; } = -1;

    /// <summary>
    /// The imported mesh (with UVs / vertex colours) a solid body was converted from. Tessellations of the solid — also
    /// after later features change it — get their texture coordinates and colours from it (<see cref="Appearance"/>).
    /// </summary>
    public ShapeMesh? SourceMesh { get; init; }

    /// <summary>
    /// Face colours from an imported file (STEP styled faces), each held by a reference to its face in body coordinates.
    /// They are resolved strictly (<see cref="FaceColors"/>): a face that later features change or remove loses its colour.
    /// </summary>
    public IReadOnlyList<(TopoRef Face, ColorRgba Color)>? SourceFaceColors { get; internal set; }

    /// <summary>
    /// Paint the feature that made the body put on some of its faces (the Polyhedron's Points' Appearance), in body
    /// coordinates. It is found again on the body's tessellations by <see cref="RenderBridge.FaceAppearance"/>'s rule,
    /// goes along when the body is moved or copied, and the user's own paint (<see cref="Data.BodyMeta.FacePaint"/>)
    /// goes over it. The list is never changed in place.
    /// </summary>
    public IReadOnlyList<Data.FacePaint>? FacePaint { get; set; }

    /// <summary><see cref="FacePaint"/> moved by <paramref name="m"/> (for moved bodies, copies and patterns).</summary>
    public IReadOnlyList<Data.FacePaint>? FacePaintMoved(Mat4d m) => FacePaint?.Select(p => p.Moved(m)).ToList();

    /// <summary>
    /// <see cref="SourceFaceColors"/> on <paramref name="tessellation"/> (a tessellation of <see cref="Shape"/>): face index →
    /// colour for every referenced face that is still there unchanged (same centroid and normal); null when there are none.
    /// </summary>
    public Dictionary<int, ColorRgba>? FaceColors(ShapeMesh tessellation)
    {
        if (SourceFaceColors is not { Count: > 0 } refs || tessellation.Faces.Count == 0) return null;
        // Tolerance relative to the body size (1 ppm of the bounding-box diagonal, at least 1e-6 mm).
        double tol = 1e-6 * Math.Max(1.0, tessellation.Bounds().Diagonal);
        var result = new Dictionary<int, ColorRgba>();
        foreach (var (r, color) in refs)
        {
            // "Unchanged" = centroid within tol and normal within about 0.08° of the stored one. Unlike
            // TopoResolver.Resolve, there is no nearest-match fallback: a moved or resized face loses its colour.
            bool Same(int f) => f >= 0 && f < tessellation.Faces.Count && Vec3d.Distance(tessellation.FaceCentroid(f), r.Hint) <= tol
                                && (r.HintDir.IsZero() || Vec3d.Dot(tessellation.FaceNormal(f), r.HintDir) > 1 - 1e-6);
            // Try the stored face index first; otherwise scan for the face that matches (the faces were renumbered).
            int face = Same(r.Index) ? r.Index : Enumerable.Range(0, tessellation.Faces.Count).FirstOrDefault(Same, -1);
            if (face >= 0) result[face] = color;
        }
        return result.Count > 0 ? result : null;
    }

    // Moves the face references' hint point and normal with the body (points by the full matrix, normals by its inverse
    // transpose), keeping the indices.
    private static IReadOnlyList<(TopoRef, ColorRgba)>? Moved(IReadOnlyList<(TopoRef Face, ColorRgba Color)>? refs, Mat4d m) =>
        refs?.Select(x => (new TopoRef(x.Face.Kind, x.Face.Index, m.TransformPoint(x.Face.Hint), m.TransformNormal(x.Face.HintDir).Normalized()), x.Color)).ToList();

    // Tessellation → copy with transferred UVs/colours. A weak table: an entry goes when its tessellation is collected,
    // so the cache never keeps old meshes alive.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShapeMesh, ShapeMesh> AppearanceCache = new();

    /// <summary>
    /// The tessellation to draw or render: <paramref name="tessellation"/> itself, or a copy carrying the imported
    /// mesh's UVs and colours when the body was converted from a textured mesh.
    /// </summary>
    public ShapeMesh Appearance(ShapeMesh tessellation)
    {
        // (Kernel tessellations may carry surface-parameter UVs of their own; the imported mapping replaces them.)
        if (SourceMesh == null || ReferenceEquals(tessellation, SourceMesh)) return tessellation;
        lock (AppearanceCache)
        {
            if (AppearanceCache.TryGetValue(tessellation, out var cached)) return cached;
            var r = MeshAttributeTransfer.Transfer(tessellation, SourceMesh);
            AppearanceCache.AddOrUpdate(tessellation, r);
            return r;
        }
    }
    public bool IsReference => Shape == null;
    public string DefaultName => SourceName ?? $"Body{Order}";

    /// <summary>
    /// The body with a rigidly or affinely moved shape: the imported source mesh moves along. After a rigid move the
    /// drawn mesh moves along too, rather than the moved shape being tessellated afresh: a body turned and carried
    /// away is the same shape, and its mesh is as close to it as before. That made dragging a Move's arrows slow on
    /// an imported part with spline faces (the author's connector, J01011A2337, 21 Dec 2026: about 50 ms a step on
    /// the desktop for its largest body alone, several times that in the browser), each step tessellating it again.
    /// </summary>
    public EvalBody WithShape(Shape shape, Mat4d moved)
    {
        var body = new EvalBody(Key, shape, ComponentId, CreatedBy, Order)
        {
            SourceColor = SourceColor, SourceName = SourceName, SourceMaterial = SourceMaterial, SourceMesh = SourceMesh?.Transformed(moved),
            SourceFaceColors = Moved(SourceFaceColors, moved), FacePaint = FacePaintMoved(moved), Placed = moved * Placed,
        };
        if (moved.IsRigid)
            lock (_gate)
                if (_mesh != null && Shape != null) { body._mesh = _mesh.Transformed(moved); body._meshOptions = _meshOptions; }
        return body;
    }

    public EvalBody WithShape(Shape shape) => new(Key, shape, ComponentId, CreatedBy, Order)
    { SourceColor = SourceColor, SourceName = SourceName, SourceMaterial = SourceMaterial, SourceMesh = SourceMesh, SourceFaceColors = SourceFaceColors, FacePaint = FacePaint, Placed = Placed };

    /// <summary>The imported face colours of this body moved by <paramref name="m"/> (for copies and patterns).</summary>
    public IReadOnlyList<(TopoRef Face, ColorRgba Color)>? SourceFaceColorsMoved(Mat4d m) => Moved(SourceFaceColors, m);

    /// <summary>Display/selection tessellation (cached per options).</summary>
    public ShapeMesh Mesh(IGeometryKernel kernel, TessellationOptions options)
    {
        lock (_gate)
        {
            // Reuse the mesh when it was made with equal options (or is a reference body's fixed mesh); only the most
            // recent options are kept, so alternating between two option sets re-tessellates each time.
            if (_mesh != null && (Shape == null || ReferenceEquals(_meshOptions, options) || _meshOptions == options)) return _mesh;
            if (Shape == null) return _mesh ?? new ShapeMesh();
            _mesh = kernel.Tessellate(Shape, options);
            _meshOptions = options;
            return _mesh;
        }
    }

    /// <summary>Cached mesh if it has been computed (no kernel call).</summary>
    public ShapeMesh? CachedMesh { get { lock (_gate) return _mesh; } }
}

/// <summary>Evaluated sketch: plane, solved geometry and closed profiles.</summary>
public sealed class SketchEval
{
    /// <summary>The sketch plane in world coordinates: sketch (x, y) maps to world by
    /// <c>Frame.PointAt(x, y)</c>.</summary>
    public required Frame3d Frame { get; init; }
    /// <summary>The sketch after the constraint solve; positions are in sketch coordinates (mm).</summary>
    public required SketchModel Model { get; init; }
    /// <summary>
    /// Closed areas bounded by the sketch curves (outer loop minus holes), in sketch coordinates. Features refer to
    /// them by <see cref="TarazedCad.Core.Data.ProfileRef"/>, matched again on every recompute by
    /// <see cref="EvalContext.MatchRegion"/>.
    /// </summary>
    public required List<Region2d> Regions { get; init; }
    public required SolveResult Solve { get; init; }
    public bool Visible { get; init; } = true;
}

public enum ConstructionKind { Plane, Axis, Point }

/// <summary>Evaluated construction geometry (work plane / axis / point).</summary>
public sealed class ConstructionEval
{
    public required ConstructionKind Kind { get; init; }
    public Frame3d Plane { get; init; }
    public Axis3d Axis { get; init; }
    public Vec3d Point { get; init; }
    /// <summary>Display size hint (mm).</summary>
    public double Size { get; init; } = 50;
}

/// <summary>
/// Result of evaluating the timeline up to some feature: bodies, sketches and construction geometry.
/// Snapshots are cheap shallow copies (shapes are immutable and shared).
/// </summary>
/// <summary>The tool of a Cut or Intersect (see <see cref="EvalState.Tools"/>): the feature, the operation and the shape in world coordinates.</summary>
public sealed class ToolShown
{
    public ToolShown(string featureId, Features.FeatureOperation operation, Shape shape) { FeatureId = featureId; Operation = operation; Shape = shape; }
    public string FeatureId { get; }
    public Features.FeatureOperation Operation { get; }
    public Shape Shape { get; }
    private ShapeMesh? _mesh;
    /// <summary>The tool's display mesh, made the first time it is asked for and kept (a tool nobody looks at costs nothing).</summary>
    public ShapeMesh Mesh(IGeometryKernel kernel, TessellationOptions options) => _mesh ??= kernel.Tessellate(Shape, options);
}

public sealed class EvalState
{
    // Bodies in creation order; a replaced body keeps its position.
    private readonly List<EvalBody> _bodies;
    public EvalState() { _bodies = new(); Sketches = new(); Construction = new(); Lights = new(); Threads = new(); Tools = new(); }
    // Copy for the next feature: new collections holding the same immutable items, so a feature can add, replace and
    // remove entries without touching the state cached for the feature before it.
    private EvalState(EvalState o)
    {
        _bodies = new List<EvalBody>(o._bodies);
        Sketches = new Dictionary<string, SketchEval>(o.Sketches);
        Lights = new List<ImportedLight>(o.Lights);
        Construction = new Dictionary<string, ConstructionEval>(o.Construction);
        Threads = new List<Threads.ThreadRecord>(o.Threads);
        BodyCounter = o.BodyCounter;
        Placements = new Dictionary<string, Mat4d>(o.Placements);
        Joints = new List<Assemble.SolvedJoint>(o.Joints);
        Sheets = new Dictionary<string, Sheet.SheetRecord>(o.Sheets);
        FlatPatterns = new Dictionary<string, Sheet.FlatPattern>(o.FlatPatterns);
        Unfolded = new Dictionary<string, Sheet.UnfoldedSheet>(o.Unfolded);
        // (Not carried on: the tools are those of the feature this state is made by.)
        Tools = new List<ToolShown>();
    }

    /// <summary>
    /// What the feature that made this state cut with, or kept the common part with (Operation Cut or Intersect): the
    /// tool as it stood in the world, which is gone from the result. Kept so that the feature's dialog can show it
    /// see-through over the preview. Each state has its own feature's tools only.
    /// </summary>
    public List<ToolShown> Tools { get; }

    public IReadOnlyList<EvalBody> Bodies => _bodies;
    /// <summary>Evaluated sketches by sketch feature id (or derived key "&lt;feature id&gt;:&lt;name&gt;", see
    /// <see cref="DerivedReferences"/>).</summary>
    public Dictionary<string, SketchEval> Sketches { get; }
    /// <summary>Construction planes, axes and points by feature id (or derived key), in world coordinates.</summary>
    public Dictionary<string, ConstructionEval> Construction { get; }
    /// <summary>Lamps brought in by imported files (world mm; glTF units: candela / lux).</summary>
    public List<ImportedLight> Lights { get; }
    /// <summary>Thread specifications on body faces, cosmetic or modelled (query them with <see cref="Threads.ThreadService"/>).</summary>
    public List<Threads.ThreadRecord> Threads { get; }
    /// <summary>Running count of bodies created so far (for default names).</summary>
    public int BodyCounter { get; set; }
    /// <summary>Component placements (relative to the parent) set by the joints so far; they replace the stored placement.</summary>
    public Dictionary<string, Mat4d> Placements { get; } = new();
    /// <summary>Joints evaluated so far, in timeline order (the assembly the placements were solved from).</summary>
    public List<Assemble.SolvedJoint> Joints { get; } = new();
    /// <summary>
    /// What the sheet metal features know about each sheet body, by body key: its rule, plates and bends (the records
    /// are immutable, so states share them as they share shapes).
    /// </summary>
    public Dictionary<string, Sheet.SheetRecord> Sheets { get; } = new();
    /// <summary>The flat pattern each Flat Pattern feature worked out, by feature id (for its report and its DXF).</summary>
    public Dictionary<string, Sheet.FlatPattern> FlatPatterns { get; } = new();
    /// <summary>
    /// The sheet bodies that lie unfolded just now, by body key: the folded body Unfold put away, for Refold to
    /// bring back (immutable, shared between states like the shapes).
    /// </summary>
    public Dictionary<string, Sheet.UnfoldedSheet> Unfolded { get; } = new();

    public EvalState Clone() => new(this);
    public EvalBody? Body(string key) => _bodies.FirstOrDefault(b => b.Key == key);
    public bool HasBody(string key) => _bodies.Any(b => b.Key == key);

    internal void AddBody(EvalBody b)
    {
        if (HasBody(b.Key)) throw new InvalidOperationException($"Duplicate body key {b.Key}.");
        _bodies.Add(b);
    }

    /// <summary>Puts <paramref name="b"/> in place of the body with the same key (keeping its list position), or adds
    /// it.</summary>
    internal void ReplaceBody(EvalBody b)
    {
        var i = _bodies.FindIndex(x => x.Key == b.Key);
        if (i < 0) _bodies.Add(b); else _bodies[i] = b;
    }

    internal void RemoveBody(string key) => _bodies.RemoveAll(b => b.Key == key);

    /// <summary>
    /// Union of the bodies' bounding boxes in their own component coordinates (component placements are not applied),
    /// so only a rough size of the design. "Through all" tools use <see cref="EvalContext.ThroughAllSpan"/>, which
    /// works in world coordinates.
    /// </summary>
    public Box3d Bounds(IGeometryKernel kernel)
    {
        var box = Box3d.Empty;
        foreach (var b in _bodies)
            box.Add(b.Shape != null ? kernel.Bounds(b.Shape) : b.CachedMesh?.Bounds() ?? Box3d.Empty);
        return box;
    }
}
