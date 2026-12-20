using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Drafting;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Drawings;

/// <summary>Hidden-line geometry of one drawing view, in its view-plane coordinates (model mm).</summary>
public sealed class ViewGeometry
{
    public required string ViewId { get; init; }
    public required string Key { get; init; }
    public required ViewFrame Frame { get; init; }
    public required HlrResult Hlr { get; init; }
    /// <summary>Body keys by HLR body index.</summary>
    public required IReadOnlyList<string> BodyKeys { get; init; }
    /// <summary>View-plane coordinates of the reference point (projected centre of the bodies' bounding box).</summary>
    public Vec2d Reference { get; init; }
    /// <summary>World bounding box of the source bodies.</summary>
    public Box3d WorldBounds { get; init; }
    public Plane3d? SectionPlane { get; init; }
    /// <summary>The section in effect (full, offset, half or broken-out), null for an uncut view.</summary>
    public SectionCut? Cut { get; init; }
    /// <summary>
    /// The bend lines of the flat pattern bodies in the view, in view-plane coordinates: there when the view looks
    /// square onto the flat sheet and nothing is cut away (empty otherwise).
    /// </summary>
    public IReadOnlyList<ViewBendLine> BendLines { get; init; } = Array.Empty<ViewBendLine>();
    public int BodyIndex(string key) { for (int i = 0; i < BodyKeys.Count; i++) if (BodyKeys[i] == key) return i; return -1; }
}

/// <summary>A stretch of a flat pattern's bend line in a drawing view (view-plane coordinates), and which way it folds.</summary>
public sealed record ViewBendLine(Vec2d A, Vec2d B, bool Up, string Body = "", int Bend = -1)
{
    /// <summary>The bend line's middle and direction in the world (a dimension's hint).</summary>
    public Vec3d Middle3 { get; init; }
    public Vec3d Dir3 { get; init; }
}

/// <summary>A view placed on its sheet: scale, position and its geometry (null while it is computed for the first time).</summary>
public sealed class PlacedView
{
    public required DrawingView View { get; init; }
    public required ViewFrame Frame { get; init; }
    public double Scale { get; init; } = 1;
    public Vec2d Position { get; init; }
    public ViewGeometry? Geometry { get; init; }
    /// <summary>View-plane point mapped to the sheet.</summary>
    public Vec2d ToSheet(Vec2d q) => Position + (q - Reference) * Scale;
    public Vec2d FromSheet(Vec2d p) => Reference + (p - Position) / Scale;
    public Vec2d Reference { get; init; }
    /// <summary>Detail views: clip circle in view-plane coordinates.</summary>
    public Vec2d? ClipCenter { get; init; }
    public double ClipRadius { get; init; }
    /// <summary>Sheet extent of the view geometry (empty while computing).</summary>
    public Box2d SheetBounds { get; init; } = Box2d.Empty;
    public bool Computing { get; init; }
    public string? Problem { get; init; }
}

/// <summary>
/// Regenerates drawing views from the evaluated model (one engine per session). Results are cached under a key made of
/// the view definition and the identity and placement of every shown body, so editing the model (which replaces shapes)
/// recomputes exactly the affected views and undo/redo reuse cached results. Kernel tessellation always runs on the
/// calling thread; hidden-line removal can run in the background (<c>wait: false</c>).
/// </summary>
public sealed class DrawingEngine
{
    private static readonly ConditionalWeakTable<CadSession, DrawingEngine> Engines = new();
    public static DrawingEngine For(CadSession s) => Engines.GetValue(s, x => new DrawingEngine(x));

    /// <summary>Tessellation used for drawings (finer than the display: smooth ellipses and silhouettes).</summary>
    public static TessellationOptions Tessellation { get; } = new() { LinearDeflection = 0.02, AngularDeflection = 0.15 };

    private readonly CadSession _session;
    // Drawing-quality tessellations by shape object; an entry goes away with its shape.
    private readonly ConditionalWeakTable<Shape, ShapeMesh> _meshes = new();
    // Session-unique numbers for shape and body objects, used in cache keys (a replaced shape gets a new number).
    private readonly ConditionalWeakTable<object, StrongBox<long>> _ids = new();
    private long _nextId;
    private readonly object _gate = new();
    // _cache: results by key, bounded by CacheCapacity (_lru lists keys oldest first); _latest: the last
    // result per view id, shown while a newer one is computed; _running: background computations by key.
    private readonly Dictionary<string, ViewGeometry> _cache = new();
    private readonly Dictionary<string, ViewGeometry> _latest = new();
    private readonly Dictionary<string, Task> _running = new();
    private readonly LinkedList<string> _lru = new();

    private DrawingEngine(CadSession s) { _session = s; }

    /// <summary>Raised (on a worker thread) when a background view computation finished.</summary>
    public event Action? Updated;
    public int CacheCapacity { get; set; } = 64;
    /// <summary>Milliseconds of the last hidden-line computation per view id.</summary>
    public Dictionary<string, double> LastMilliseconds { get; } = new();

    public void Clear() { lock (_gate) { _cache.Clear(); _latest.Clear(); _lru.Clear(); } }

    private long IdOf(object o) => _ids.GetValue(o, _ => new StrongBox<long>(Interlocked.Increment(ref _nextId))).Value;

    // ------------------------------------------------------------------ frames and sources

    /// <summary>Frame of a view (parents first).</summary>
    public ViewFrame FrameOf(DrawingData d, DrawingSheet sheet, DrawingView v, int depth = 0)
    {
        if (depth > 16) return ViewFrame.Standard("front")!.Value;
        var parent = v.ParentId != null ? sheet.View(v.ParentId) ?? d.FindView(v.ParentId)?.View : null;
        switch (v.Kind)
        {
            case DrawingViewKind.Projected when parent != null:
                return FrameOf(d, sheet, parent, depth + 1).Projected(v.ProjectDir, d.Settings.Projection);
            case DrawingViewKind.Section when parent != null:
                {
                    var pf = FrameOf(d, sheet, parent, depth + 1);
                    var (toward, _) = SectionDirections(pf, v, d.Settings.Projection);
                    // Rotate the parent frame about the cutting line's direction so it looks at the cut face.
                    var k = Vec3d.Cross(pf.Toward, toward);
                    if (k.Length < 1e-12) return pf;
                    k = k.Normalized();
                    return new ViewFrame(Vec3d.RotateAround(pf.Right, k, MathX.HalfPi), Vec3d.RotateAround(pf.Up, k, MathX.HalfPi), Vec3d.RotateAround(pf.Toward, k, MathX.HalfPi)).Orthonormalized();
                }
            case DrawingViewKind.Detail when parent != null:
                return FrameOf(d, sheet, parent, depth + 1);
        }
        if (v.Orientation.StartsWith("view:", StringComparison.OrdinalIgnoreCase))
        {
            var name = v.Orientation[5..].Trim();
            var nv = _session.Doc.Views.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (nv != null) return ViewFrame.FromToward(nv.Eye - nv.Target, nv.Up);
        }
        return Turned(ViewFrame.Standard(v.Orientation) ?? ViewFrame.Standard("front")!.Value, v.Turn);
    }

    /// <summary>
    /// A frame whose picture is turned on the sheet by <paramref name="degrees"/> anticlockwise. A model point at (x, y)
    /// in the frame lands at the turned point: x' = x cos t - y sin t, y' = x sin t + y cos t; so the frame's right and up
    /// become right cos t - up sin t and right sin t + up cos t, and it still looks from the same side.
    /// </summary>
    public static ViewFrame Turned(ViewFrame f, int degrees)
    {
        int q = ((degrees % 360) + 360) % 360;
        if (q == 0) return f;
        double t = q * Math.PI / 180, c = Math.Round(Math.Cos(t), 12), s = Math.Round(Math.Sin(t), 12);
        return new ViewFrame(f.Right * c - f.Up * s, f.Right * s + f.Up * c, f.Toward);
    }

    /// <summary>
    /// The flat face of the view's bodies under a point of the view (view-plane coordinates, model mm): the nearest one to
    /// the viewer, as its outward normal. Null with the reason when the point is off the part or the face there is
    /// curved.
    /// </summary>
    public (Vec3d? Normal, string? Why) FlatFaceAt(DrawingData d, DrawingSheet sheet, DrawingView view, Vec2d q)
    {
        var v = SourceView(d, sheet, view);
        var frame = FrameOf(d, sheet, v);
        var bodies = BodiesOf(d, sheet, v);
        // The line through the point along the view direction: o + Toward * s; the hit nearest the viewer has the largest s.
        var o = frame.Unproject(q, 0);
        double best = double.NegativeInfinity;
        ShapeMesh? hitMesh = null; Mat4d hitWorld = Mat4d.Identity; int hitTri = -1;
        foreach (var b in bodies)
        {
            var mesh = b.Mesh(_session.Kernel, _session.Evaluator.Tessellation);
            var w = WorldOf(b);
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                var a = w.TransformPoint(mesh.Positions[mesh.Indices[3 * t]]);
                var e1 = w.TransformPoint(mesh.Positions[mesh.Indices[3 * t + 1]]) - a;
                var e2 = w.TransformPoint(mesh.Positions[mesh.Indices[3 * t + 2]]) - a;
                // Möller–Trumbore with the line's direction Toward (either way along it).
                var p = Vec3d.Cross(frame.Toward, e2);
                double det = Vec3d.Dot(e1, p);
                if (Math.Abs(det) < 1e-14) continue;   // seen edge-on
                var tv = o - a;
                double u = Vec3d.Dot(tv, p) / det;
                if (u < -1e-9 || u > 1 + 1e-9) continue;
                var qv = Vec3d.Cross(tv, e1);
                double vv = Vec3d.Dot(frame.Toward, qv) / det;
                if (vv < -1e-9 || u + vv > 1 + 1e-9) continue;
                double s = Vec3d.Dot(e2, qv) / det;
                if (s > best) { best = s; hitMesh = mesh; hitWorld = w; hitTri = t; }
            }
        }
        if (hitMesh == null) return (null, "Nothing of the part is under that point.");
        // The face's normal from all its triangles (area-weighted); every triangle must agree for the face to be flat.
        int face = hitMesh.TriangleFace.Count > hitTri ? hitMesh.TriangleFace[hitTri] : -1;
        Vec3d TriNormal(int t) => Vec3d.Cross(hitWorld.TransformPoint(hitMesh.Positions[hitMesh.Indices[3 * t + 1]]) - hitWorld.TransformPoint(hitMesh.Positions[hitMesh.Indices[3 * t]]),
                                              hitWorld.TransformPoint(hitMesh.Positions[hitMesh.Indices[3 * t + 2]]) - hitWorld.TransformPoint(hitMesh.Positions[hitMesh.Indices[3 * t]]));
        var tris = face < 0 ? new List<int> { hitTri } : Enumerable.Range(0, hitMesh.TriangleCount).Where(t => hitMesh.TriangleFace[t] == face).ToList();
        // Flat: every triangle faces the way the clicked one does (a curved face's normals turn, and would even cancel
        // out over a whole cylinder, so they are compared one by one rather than summed first).
        var clicked = TriNormal(hitTri);
        if (clicked.Length < 1e-12) return (null, "That face has no direction to look from.");
        clicked = clicked.Normalized();
        var sum = Vec3d.Zero;
        foreach (var t in tris)
        {
            var tn = TriNormal(t);
            if (tn.Length > 1e-12 && Vec3d.Dot(tn.Normalized(), clicked) < 0.9999) return (null, "That face is curved: pick a flat face to make the front.");
            sum += tn;
        }
        return (sum.Normalized(), null);
    }

    /// <summary>Section view: toward-the-viewer direction (removed side) and the sheet direction of its arrows, from the parent frame.</summary>
    public static (Vec3d Toward, Vec2d Arrow) SectionDirections(ViewFrame parent, DrawingView v, ProjectionAngle angle)
    {
        var line = (v.CutEnd - v.CutStart).Normalized();
        if (line.Length < 0.5) line = new Vec2d(0, 1);
        var n = line.Perp();
        if (Vec2d.Dot(n, v.ProjectDir) < 0) n = -n;
        // Third angle: the view is placed on the side it is seen from; first angle opposite. Arrows point the way of sight.
        var place = angle == ProjectionAngle.Third ? n : -n;
        var toward = parent.Right * place.X + parent.Up * place.Y;
        return (toward.Normalized(), -place);
    }

    /// <summary>The view that owns the model geometry (detail views use their parent's).</summary>
    public DrawingView SourceView(DrawingData d, DrawingSheet sheet, DrawingView v)
    {
        int guard = 0;
        while (v.Kind == DrawingViewKind.Detail && v.ParentId != null && guard++ < 16)
            v = sheet.View(v.ParentId) ?? d.FindView(v.ParentId)?.View ?? v;
        return v;
    }

    /// <summary>Bodies a view shows (its own list, else its ancestors', else every visible body).</summary>
    public List<EvalBody> BodiesOf(DrawingData d, DrawingSheet sheet, DrawingView v)
    {
        var state = _session.State;
        int guard = 0;
        var cur = v;
        while (cur.Bodies.Count == 0 && cur.ParentId != null && guard++ < 16)
            cur = sheet.View(cur.ParentId) ?? d.FindView(cur.ParentId)?.View ?? cur;
        if (cur.Bodies.Count > 0) return cur.Bodies.Select(state.Body).Where(b => b != null).Cast<EvalBody>().ToList();
        return state.Bodies.Where(b => ExportOp.BodyIsVisible(_session.Doc, b)).ToList();
    }

    /// <summary>World placement of a body: root component's transform · ... · parent's · its own component's.</summary>
    public Mat4d WorldOf(EvalBody b)
    {
        var m = Mat4d.Identity;
        var c = _session.Doc.FindComponent(b.ComponentId);
        int guard = 0;
        while (c != null && guard++ < 256)
        {
            m = c.Transform * m;
            c = c.ParentId != null ? _session.Doc.FindComponent(c.ParentId) : null;
        }
        return m;
    }

    private ShapeMesh MeshOf(EvalBody b)
    {
        if (b.Shape != null)
        {
            lock (_meshes)
                if (_meshes.TryGetValue(b.Shape, out var m)) return m;
            var mesh = _session.Kernel.Tessellate(b.Shape, Tessellation);
            lock (_meshes) _meshes.AddOrUpdate(b.Shape, mesh);
            return mesh;
        }
        return b.Mesh(_session.Kernel, _session.Evaluator.Tessellation);
    }

    // ------------------------------------------------------------------ geometry

    /// <summary>
    /// Geometry of a view (for detail views: of the view they magnify). With <paramref name="wait"/> false a changed view is
    /// recomputed in the background and the previous result (possibly null) is returned meanwhile.
    /// </summary>
    public ViewGeometry? Geometry(DrawingData d, DrawingSheet sheet, DrawingView view, bool wait = true)
    {
        var v = SourceView(d, sheet, view);
        var frame = FrameOf(d, sheet, v);
        var bodies = BodiesOf(d, sheet, v);
        var worlds = bodies.Select(WorldOf).ToList();
        var box = Box3d.Empty;
        for (int i = 0; i < bodies.Count; i++)
        {
            var b = bodies[i];
            var bb = b.Shape != null ? _session.Kernel.Bounds(b.Shape) : b.Mesh(_session.Kernel, _session.Evaluator.Tessellation).Bounds();
            box.Add(worlds[i].IsIdentity ? bb : bb.Transformed(worlds[i]));
        }
        Plane3d? section = null;
        SectionCut? cut = null;
        if (v.Kind == DrawingViewKind.Section && v.ParentId != null && (sheet.View(v.ParentId) ?? d.FindView(v.ParentId)?.View) is { } parent)
        {
            var pf = FrameOf(d, sheet, parent);
            var (toward, _) = SectionDirections(pf, v, d.Settings.Projection);
            if (v.SectionType == SectionType.Full) section = new Plane3d(pf.Unproject(v.CutStart, 0), toward);
            else cut = SectionCuts.Stepped(pf, v, toward, d.Settings.Projection);
        }
        else if (v.BreakOuts.Count > 0 && !box.IsEmpty)
        {
            // Depths are measured from the front of the bodies' bounding box.
            double front = double.MinValue;
            for (int i = 0; i < 8; i++) front = Math.Max(front, frame.Depth(new Vec3d((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z)));
            var cuts = v.BreakOuts.Select(b => (b, poly: b.Polygon())).Where(x => x.poly.Count >= 3 && Math.Abs(Polygon2d.SignedArea(x.poly)) > 1e-9)
                .Select(x => (SectionCut)new BrokenOutCut(frame, x.poly, front - x.b.Depth)).ToList();
            if (cuts.Count > 0) cut = cuts.Count == 1 ? cuts[0] : new CompositeCut(cuts);
        }
        // Cache key: view kind, frame axes, display options, section
        // or cut, and per body its key, shape identity and placement.
        var key = new StringBuilder();
        key.Append(CultureInfo.InvariantCulture, $"{v.Kind}|{F(frame.Right)}|{F(frame.Up)}|{F(frame.Toward)}|h{v.HiddenLines}|t{v.TangentEdges}");
        if (section is { } sp) key.Append(CultureInfo.InvariantCulture, $"|s{F(sp.Normal)}:{sp.D:R}");
        if (cut != null) key.Append('|').Append(cut.Key);
        for (int i = 0; i < bodies.Count; i++)
        {
            var b = bodies[i];
            key.Append('|').Append(b.Key).Append('@').Append(IdOf((object?)b.Shape ?? b));
            if (!worlds[i].IsIdentity) key.Append(':').Append(string.Join(",", worlds[i].ToRowMajor().Select(x => x.ToString("R", CultureInfo.InvariantCulture))));
        }
        // A flat pattern body carries its bend lines (the flat pattern knows them; they are no edges of the solid).
        // They are drawn where the view looks square onto the sheet, from either side, and is not a section.
        var bendLines = new List<ViewBendLine>();
        if (section == null && cut == null)
            for (int i = 0; i < bodies.Count; i++)
                foreach (var flat in _session.State.FlatPatterns.Values.Where(f => f.FlatBodyKey == bodies[i].Key))
                {
                    var normal = worlds[i].TransformVector(flat.Placed.ZDir).Normalized();
                    if (Math.Abs(Vec3d.Dot(normal, frame.Toward)) < 1 - 1e-9) continue;
                    for (int bi = 0; bi < flat.Bends.Count; bi++)
                        foreach (var (a, b) in flat.Bends[bi].Pieces)
                        {
                            Vec3d a3 = worlds[i].TransformPoint(flat.Placed.PointAt(a)), b3 = worlds[i].TransformPoint(flat.Placed.PointAt(b));
                            bendLines.Add(new ViewBendLine(frame.Project(a3), frame.Project(b3), flat.Bends[bi].Up, bodies[i].Key, bi)
                            { Middle3 = (a3 + b3) * 0.5, Dir3 = (b3 - a3).Length > 1e-12 ? (b3 - a3).Normalized() : Vec3d.Zero });
                        }
                }
        foreach (var l in bendLines) key.Append(CultureInfo.InvariantCulture, $"|b{(l.Up ? 'u' : 'd')}{l.A.X:R},{l.A.Y:R},{l.B.X:R},{l.B.Y:R}");
        var k = key.ToString();
        lock (_gate)
        {
            if (_cache.TryGetValue(k, out var hit)) { _latest[v.Id] = hit; Touch(k); return hit; }
        }
        // Tessellate on this thread (kernels are single-threaded).
        var hb = new List<HlrBody>();
        for (int i = 0; i < bodies.Count; i++) hb.Add(new HlrBody { Mesh = MeshOf(bodies[i]), World = worlds[i], Key = bodies[i].Key });
        var keys = bodies.Select(b => b.Key).ToList();
        var opts = new HlrOptions { HiddenLines = v.HiddenLines, TangentEdges = v.TangentEdges, Section = section, Cut = cut, Deflection = Tessellation.LinearDeflection };
        var reference = box.IsEmpty ? Vec2d.Zero : frame.Project(box.Center);
        var viewId = v.Id;
        ViewGeometry Run()
        {
            var hlr = HiddenLines.Compute(hb, frame, opts);
            var g = new ViewGeometry { ViewId = viewId, Key = k, Frame = frame, Hlr = hlr, BodyKeys = keys, Reference = reference, WorldBounds = box, SectionPlane = section, Cut = opts.EffectiveCut, BendLines = bendLines };
            lock (_gate)
            {
                _cache[k] = g; _latest[viewId] = g; Touch(k);
                LastMilliseconds[viewId] = hlr.Milliseconds;
                while (_cache.Count > CacheCapacity && _lru.First != null) { _cache.Remove(_lru.First.Value); _lru.RemoveFirst(); }
            }
            return g;
        }
        // Background mode: at most one task per key; meanwhile the view's previous
        // result (or null) is returned, and Updated fires when the new one is ready.
        if (wait) return Run();
        lock (_gate)
        {
            if (!_running.ContainsKey(k))
                _running[k] = Task.Run(() =>
                {
                    try { Run(); }
                    finally { lock (_gate) _running.Remove(k); }
                    Updated?.Invoke();
                });
            return _latest.TryGetValue(v.Id, out var prev) ? prev : null;
        }
    }

    /// <summary>True while background computations are pending.</summary>
    public bool Busy { get { lock (_gate) return _running.Count > 0; } }

    private void Touch(string k)
    {
        var node = _lru.Find(k);
        if (node != null) _lru.Remove(node);
        _lru.AddLast(k);
    }

    private static string F(Vec3d v) => string.Create(CultureInfo.InvariantCulture, $"{v.X:R},{v.Y:R},{v.Z:R}");

    // ------------------------------------------------------------------ placement

    /// <summary>Places every view of a sheet (parents before children): scale, aligned position, geometry.</summary>
    public Dictionary<string, PlacedView> Place(DrawingData d, DrawingSheet sheet, bool wait = true)
    {
        var placed = new Dictionary<string, PlacedView>();
        var visiting = new HashSet<string>();
        PlacedView? PlaceView(DrawingView v)
        {
            if (placed.TryGetValue(v.Id, out var done)) return done;
            if (!visiting.Add(v.Id)) return null;
            PlacedView? parent = null;
            if (v.ParentId != null && sheet.View(v.ParentId) is { } pv) parent = PlaceView(pv);
            var frame = FrameOf(d, sheet, v);
            // Projected and section views take the parent's scale and
            // detail views twice it, unless the view sets its own.
            double scale = v.Kind switch
            {
                DrawingViewKind.Projected or DrawingViewKind.Section when string.IsNullOrWhiteSpace(v.Scale) => parent?.Scale ?? 1,
                DrawingViewKind.Detail when string.IsNullOrWhiteSpace(v.Scale) => (parent?.Scale ?? 1) * 2,
                _ => DrawingScale.Parse(v.Scale, parent?.Scale ?? 1),
            };
            ViewGeometry? geo = null; string? problem = null;
            try { geo = Geometry(d, sheet, v, wait); }
            catch (Exception e) when (e is KernelException or InvalidOperationException or ArgumentException) { problem = e.Message; }
            var pos = v.Position;
            Vec2d reference = geo?.Reference ?? Vec2d.Zero;
            Vec2d? clipC = null; double clipR = 0;
            if (v.Kind == DrawingViewKind.Detail) { reference = v.DetailCenter; clipC = v.DetailCenter; clipR = v.DetailRadius; }
            else if (geo == null && parent != null) reference = parent.Reference;
            if (parent != null && v.Aligned && v.Kind is DrawingViewKind.Projected or DrawingViewKind.Section && parent.View.Kind != DrawingViewKind.Detail)
            {
                var dir = v.Kind == DrawingViewKind.Projected ? v.ProjectDir : SectionPlacement(v);
                // Parent and child project the same 3D reference point (centre of the same bodies) to their positions, and a
                // view projected sideways shares the parent's up axis (vertically: its right axis): share that coordinate.
                bool axisAligned = Math.Abs(dir.X) < 1e-9 || Math.Abs(dir.Y) < 1e-9;
                if (axisAligned)
                    pos = Math.Abs(dir.X) >= Math.Abs(dir.Y) ? new Vec2d(pos.X, parent.Position.Y) : new Vec2d(parent.Position.X, pos.Y);
            }
            var pvw = new PlacedView
            {
                View = v, Frame = frame, Scale = scale, Position = pos, Geometry = geo, Reference = reference, ClipCenter = clipC, ClipRadius = clipR,
                Computing = geo == null && problem == null, Problem = problem,
            };
            pvw = WithBounds(pvw);
            placed[v.Id] = pvw;
            return pvw;
        }
        foreach (var v in sheet.Views) PlaceView(v);
        return placed;
    }

    /// <summary>Sheet direction from the parent toward a section view.</summary>
    public static Vec2d SectionPlacement(DrawingView v)
    {
        var line = (v.CutEnd - v.CutStart).Normalized();
        var n = line.Perp();
        if (Vec2d.Dot(n, v.ProjectDir) < 0) n = -n;
        return n;
    }

    private static PlacedView WithBounds(PlacedView p)
    {
        var b = Box2d.Empty;
        if (p.ClipCenter is { } cc)
        {
            b.Add(p.ToSheet(cc - new Vec2d(p.ClipRadius, p.ClipRadius))); b.Add(p.ToSheet(cc + new Vec2d(p.ClipRadius, p.ClipRadius)));
        }
        else if (p.Geometry is { } g && !g.Hlr.Bounds.IsEmpty)
        {
            b.Add(p.ToSheet(g.Hlr.Bounds.Min)); b.Add(p.ToSheet(g.Hlr.Bounds.Max));
        }
        return new PlacedView
        {
            View = p.View, Frame = p.Frame, Scale = p.Scale, Position = p.Position, Geometry = p.Geometry, Reference = p.Reference,
            ClipCenter = p.ClipCenter, ClipRadius = p.ClipRadius, SheetBounds = b, Computing = p.Computing, Problem = p.Problem,
        };
    }
}

/// <summary>Cutting surfaces of offset and half section views.</summary>
public static class SectionCuts
{
    /// <summary>Unit cutting-line direction e (along the cut segments) and the parent-plane direction n toward the removed side.</summary>
    public static (Vec2d E, Vec2d N) Axes(DrawingView v, ProjectionAngle angle)
    {
        var e = (v.CutEnd - v.CutStart).Normalized();
        if (e.Length < 0.5) e = new Vec2d(0, 1);
        var n = e.Perp();
        if (Vec2d.Dot(n, v.ProjectDir) < 0) n = -n;
        return (e, angle == ProjectionAngle.Third ? n : -n);
    }

    /// <summary>Steps of an offset or half section in parent view-plane terms: s along e, removed where h = q·n exceeds the step's H.</summary>
    public static List<CutStep> Steps(DrawingView v, Vec2d e, Vec2d n)
    {
        if (v.SectionType == SectionType.Half)
        {
            double sc = Vec2d.Dot(v.CutStart, e), hc = Vec2d.Dot(v.CutStart, n);
            // The cut leg runs from the axis toward CutEnd (+e); the other half stays whole.
            return new() { new CutStep(double.NegativeInfinity, sc, double.PositiveInfinity), new CutStep(sc, double.PositiveInfinity, hc) };
        }
        var cuts = new List<(double S0, double S1, double H)>();
        var path = v.CutPath.Count >= 2 ? v.CutPath : new List<Vec2d> { v.CutStart, v.CutEnd };
        for (int i = 0; i + 1 < path.Count; i++)
        {
            var a = path[i]; var b = path[i + 1]; var dd = b - a;
            double de = Vec2d.Dot(dd, e), dn = Vec2d.Dot(dd, n);
            if (Math.Abs(de) < 1e-9 || Math.Abs(de) < Math.Abs(dn)) continue; // a jog
            cuts.Add((Math.Min(Vec2d.Dot(a, e), Vec2d.Dot(b, e)), Math.Max(Vec2d.Dot(a, e), Vec2d.Dot(b, e)), 0.5 * (Vec2d.Dot(a, n) + Vec2d.Dot(b, n))));
        }
        if (cuts.Count == 0) cuts.Add((0, 0, Vec2d.Dot(v.CutStart, n)));
        cuts.Sort((x, y) => (x.S0 + x.S1).CompareTo(y.S0 + y.S1));
        var steps = new List<CutStep>();
        for (int k = 0; k < cuts.Count; k++)
        {
            double s0 = k == 0 ? double.NegativeInfinity : 0.5 * (cuts[k - 1].S1 + cuts[k].S0);
            double s1 = k == cuts.Count - 1 ? double.PositiveInfinity : 0.5 * (cuts[k].S1 + cuts[k + 1].S0);
            if (steps.Count > 0 && Math.Abs(steps[^1].H - cuts[k].H) < 1e-9) steps[^1] = steps[^1] with { S1 = s1 };
            else steps.Add(new CutStep(s0, s1, cuts[k].H));
        }
        return steps;
    }

    /// <summary>The stepped cut of an offset or half section view of a parent seen through <paramref name="pf"/>.</summary>
    public static SteppedCut Stepped(ViewFrame pf, DrawingView v, Vec3d toward, ProjectionAngle angle)
    {
        var (e, n) = Axes(v, angle);
        var e3 = (pf.Right * e.X + pf.Up * e.Y).Normalized();
        // h = q·n for parent points (depth 0): n is the projection of toward, which lies in the parent's view plane.
        return new SteppedCut(e3, toward, Steps(v, e, n));
    }

    /// <summary>
    /// Stepped cutting line through <paramref name="points"/> (parent view-plane) along direction <paramref name="e"/>:
    /// a cutting segment through each point, jogs half-way between neighbours. The ends are the outer points.
    /// </summary>
    public static List<Vec2d> OffsetPath(IReadOnlyList<Vec2d> points, Vec2d e)
    {
        e = e.Normalized(); var n = e.Perp();
        var pts = points.OrderBy(p => Vec2d.Dot(p, e)).ToList();
        // Points at the same height along the line share one segment.
        var groups = new List<(double S0, double S1, double H)>();
        foreach (var p in pts)
        {
            double sp = Vec2d.Dot(p, e), hp = Vec2d.Dot(p, n);
            if (groups.Count > 0 && Math.Abs(groups[^1].H - hp) < 1e-6) groups[^1] = (groups[^1].S0, sp, groups[^1].H);
            else groups.Add((sp, sp, hp));
        }
        Vec2d At(double sv, double hv) => e * sv + n * hv;
        var path = new List<Vec2d>();
        for (int k = 0; k < groups.Count; k++)
        {
            var (s0, s1, h) = groups[k];
            double a = k == 0 ? s0 : 0.5 * (groups[k - 1].S1 + s0);
            double b = k == groups.Count - 1 ? s1 : 0.5 * (s1 + groups[k + 1].S0);
            if (k == 0) path.Add(At(a, h));
            else path.Add(At(a, h)); // end of the jog from the previous step
            path.Add(At(b, h));
        }
        // Remove zero-length segments (a single point with no extent at the ends).
        var clean = new List<Vec2d>();
        foreach (var p in path) if (clean.Count == 0 || Vec2d.Distance(clean[^1], p) > 1e-9) clean.Add(p);
        return clean;
    }
}
