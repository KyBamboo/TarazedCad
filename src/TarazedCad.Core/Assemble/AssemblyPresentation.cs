using System.Runtime.CompilerServices;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Assemble;

/// <summary>A trail line: the path of one point of a part from its assembled to its exploded position (world mm).</summary>
public sealed record TrailLine(string ComponentId, IReadOnlyList<Vec3d> Points);

/// <summary>
/// What the viewport and the renderer show of the assembly on top of the model: drive values being previewed (motion
/// playback, dragging a joint) and the exploded view (stored amount or a live one from the player). Nothing here
/// changes the document; Set Pose / Drive commands store values through operators. One per session.
/// </summary>
public sealed class AssemblyPresentation
{
    private static readonly ConditionalWeakTable<CadSession, AssemblyPresentation> Table = new();
    public static AssemblyPresentation For(CadSession session) => Table.GetValue(session, _ => new AssemblyPresentation());

    /// <summary>Drive values shown instead of the stored ones, by joint id.</summary>
    public Dictionary<string, JointValues> LiveDrives { get; } = new();
    /// <summary>Explode amount shown instead of the stored one (0–1), or null.</summary>
    public double? LiveExplode { get; set; }
    /// <summary>Explode step being created interactively, shown fully done after the stored steps.</summary>
    public ExplodeStep? PendingStep { get; set; }
    /// <summary>Bumped on every change so cached poses are rebuilt.</summary>
    public int Version { get; private set; }
    public void Touch() => Version++;

    /// <summary>
    /// Show the assembled pose (explode steps ignored unless <see cref="LiveExplode"/> is set): joints are driven in
    /// place, so their glyphs sit where the parts are.
    /// </summary>
    public bool Assembled { get; set; }

    public bool IsLive => LiveDrives.Count > 0 || LiveExplode != null || PendingStep != null;

    public void ClearLive() { LiveDrives.Clear(); LiveExplode = null; PendingStep = null; Version++; }

    /// <summary>Explode amount being shown (live or stored), 0–1.</summary>
    public double ShownExplode(Document doc) => Math.Clamp(LiveExplode ?? (Assembled ? 0 : doc.Explode?.Amount ?? 0), 0, 1);

    private (object? Result, int Version, string Explode, AssemblyPose Pose)? _cache;

    /// <summary>The pose to draw: model placements with live drives, then the explode transforms.</summary>
    public AssemblyPose Pose(CadSession s)
    {
        // Cached until the evaluation result (by identity), the live values (Version) or the explode setup (by its
        // JSON) changes.
        var key = s.Doc.Explode == null ? "" : Serialization.Json.Serialize(s.Doc.Explode, compact: true);
        if (_cache is { } c && ReferenceEquals(c.Result, s.Result) && c.Version == Version && c.Explode == key) return c.Pose;
        var pose = AssemblyPose.Compute(s, this);
        _cache = (s.Result, Version, key, pose);
        return pose;
    }
}

/// <summary>Display transforms of every component (joint pose + explode) and the trail lines.</summary>
public sealed class AssemblyPose
{
    private readonly Dictionary<string, Mat4d> _display = new();
    private readonly Dictionary<string, Mat4d> _joint = new();
    private readonly Document _doc;
    private readonly IReadOnlyDictionary<string, Mat4d> _placements;

    private AssemblyPose(Document doc, IReadOnlyDictionary<string, Mat4d> placements) { _doc = doc; _placements = placements; }

    public List<TrailLine> Trails { get; } = new();
    /// <summary>True when something (explode, live drive) moves components away from the model placements.</summary>
    public bool Moved { get; private set; }
    /// <summary>Placements (relative to parents) the joints give with the live drive values.</summary>
    public IReadOnlyDictionary<string, Mat4d> Placements => _placements;

    /// <summary>Component → world as displayed (explode included).</summary>
    public Mat4d World(string componentId) => _display.TryGetValue(componentId, out var m) ? m : JointWorld(componentId);

    /// <summary>Component → world in the joint pose (live drives, no explode).</summary>
    public Mat4d JointWorld(string componentId)
    {
        if (_joint.TryGetValue(componentId, out var m)) return m;
        m = AssemblySolver.ComponentWorld(_doc, _placements, componentId);
        _joint[componentId] = m;
        return m;
    }

    private static readonly ConditionalWeakTable<ShapeMesh, StrongBox<Box3d>> BoundsCache = new();

    /// <summary>Bounds of a mesh, cached per tessellation.</summary>
    public static Box3d MeshBounds(ShapeMesh m) => BoundsCache.GetValue(m, x => new StrongBox<Box3d>(x.Bounds())).Value;

    internal static AssemblyPose Compute(CadSession s, AssemblyPresentation live)
    {
        var doc = s.Doc;
        var state = s.State;
        IReadOnlyDictionary<string, Mat4d> placements = state.Placements;
        if (live.LiveDrives.Count > 0 && state.Joints.Count > 0)
        {
            var sol = AssemblySolver.Solve(doc, state.Joints, live.LiveDrives);
            if (sol.Errors.Count == 0) placements = sol.Placements;
        }
        var pose = new AssemblyPose(doc, placements) { Moved = live.LiveDrives.Count > 0 };
        var steps = doc.Explode?.Steps ?? new List<ExplodeStep>();
        var amount = live.ShownExplode(doc);
        var playing = new List<(ExplodeStep Step, double Progress)>();
        // Steps play one after another as the amount goes from 0 to 1: with N steps, step i runs while amount·N goes
        // from i to i + 1 (progress 0 → 1) and stays done after that.
        for (int i = 0; i < steps.Count; i++)
        {
            var p = Math.Clamp(amount * steps.Count - i, 0, 1);
            if (p > 0) playing.Add((steps[i], p));
        }
        if (live.PendingStep is { } pending) playing.Add((pending, 1));
        if (playing.Count == 0) return pose;
        pose.Moved = true;

        // Body world bounds in the joint pose, grouped by component.
        var bodyBoxes = new Dictionary<string, List<Box3d>>();
        foreach (var b in state.Bodies)
        {
            ShapeMesh mesh;
            try { mesh = b.Mesh(s.Kernel, s.Evaluator.Tessellation); }
            catch (KernelException) { continue; }
            var box = MeshBounds(mesh);
            if (box.IsEmpty) continue;
            (bodyBoxes.TryGetValue(b.ComponentId, out var l) ? l : bodyBoxes[b.ComponentId] = new()).Add(box.Transformed(pose.JointWorld(b.ComponentId)));
        }
        Box3d SubtreeBox(string id)
        {
            var box = Box3d.Empty;
            foreach (var c in doc.Components)
                if (AssemblySolver.IsInside(doc, c.Id, id) && bodyBoxes.TryGetValue(c.Id, out var l)) foreach (var bb in l) box.Add(bb);
            return box;
        }

        // Steps in order. Each component has its own explode transform; its effective one also carries its parent's, so
        // sub-components ride along. A step turns its components as a group about the centre of their current outline.
        var order = Ordered(doc).ToList();
        var own = new Dictionary<string, Mat4d>();
        var eff = new Dictionary<string, Mat4d>();
        // eff = own · parent's eff (world-space moves, the parent's applied first); `order` lists parents before
        // children, so each parent's eff is ready when its children are computed.
        void Refresh()
        {
            foreach (var c in order)
                eff[c.Id] = (own.TryGetValue(c.Id, out var o) ? o : Mat4d.Identity) * (c.ParentId != null && eff.TryGetValue(c.ParentId, out var pe) ? pe : Mat4d.Identity);
        }
        Mat4d Eff(string id) => eff.TryGetValue(id, out var m) ? m : Mat4d.Identity;
        Refresh();
        var anchors = new Dictionary<string, List<Vec3d>>();
        var open = new Dictionary<(string, int), List<Vec3d>>();
        foreach (var (step, p) in playing)
        {
            // Components whose ancestor is in the same step move with it once.
            var comps = step.Components.Where(id => doc.FindComponent(id) is { ParentId: not null })
                .Where(id => !step.Components.Any(o => o != id && AssemblySolver.IsInside(doc, id, o))).Distinct().ToList();
            if (comps.Count == 0) continue;
            var group = Box3d.Empty;
            foreach (var id in comps) { var b = SubtreeBox(id); if (!b.IsEmpty) group.Add(b.Transformed(Eff(id))); }
            var pivot = group.IsEmpty ? Eff(comps[0]).TransformPoint(pose.JointWorld(comps[0]).Translation) : group.Center;
            var dir = step.Direction.IsZero() ? Vec3d.UnitZ : step.Direction.Normalized();
            var turn = Math.Abs(step.Angle) > 1e-12 && !step.Axis.IsZero() ? Mat4d.RotateAbout(pivot, step.Axis.Normalized(), step.Angle * p) : Mat4d.Identity;
            var move = Mat4d.Translate(dir * (step.Distance * p)) * turn;
            var before = comps.ToDictionary(id => id, Eff);
            foreach (var id in comps) own[id] = move * (own.TryGetValue(id, out var o) ? o : Mat4d.Identity);
            Refresh();
            // Trail lines: one polyline per anchor, continued while the part moves on from where it stopped.
            foreach (var id in comps)
            {
                if (!anchors.TryGetValue(id, out var pts))
                    anchors[id] = pts = TrailAnchors(bodyBoxes.GetValueOrDefault(id), SubtreeBox(id), playing.Where(x => x.Step.Components.Contains(id)).ToList());
                for (int k = 0; k < pts.Count; k++)
                {
                    var a = before[id].TransformPoint(pts[k]); var b = Eff(id).TransformPoint(pts[k]);
                    if (open.TryGetValue((id, k), out var line) && Vec3d.Distance(line[^1], a) < 1e-6) line.Add(b);
                    else
                    {
                        open[(id, k)] = line = new List<Vec3d> { a, b };
                        pose.Trails.Add(new TrailLine(id, line));
                    }
                }
            }
        }
        pose.Trails.RemoveAll(t => Vec3d.Distance(t.Points[0], t.Points[^1]) < 1e-6 && t.Points.Count <= 2);
        foreach (var c in doc.Components) pose._display[c.Id] = Eff(c.Id) * pose.JointWorld(c.Id);
        return pose;
    }

    /// <summary>Components with parents before children.</summary>
    private static IEnumerable<ComponentData> Ordered(Document doc)
    {
        var done = new HashSet<string>();
        var list = new List<ComponentData>();
        void Add(ComponentData c, int depth)
        {
            if (depth > 256 || !done.Add(c.Id)) return;
            list.Add(c);
            foreach (var ch in doc.Components.Where(x => x.ParentId == c.Id)) Add(ch, depth + 1);
        }
        foreach (var r in doc.Components.Where(c => c.ParentId == null)) Add(r, 0);
        foreach (var c in doc.Components) if (!done.Contains(c.Id)) list.Add(c);
        return list;
    }

    /// <summary>
    /// Points a component's trail lines start from: the centres of its bodies, leaving out bodies that sit on a larger
    /// one when seen along the move (a board's chips share the board's trail; each of four screws gets its own).
    /// </summary>
    private static List<Vec3d> TrailAnchors(List<Box3d>? boxes, Box3d whole, List<(ExplodeStep Step, double Progress)> steps)
    {
        var move = Vec3d.Zero;
        foreach (var (st, p) in steps) move += (st.Direction.IsZero() ? Vec3d.UnitZ : st.Direction.Normalized()) * (st.Distance * p);
        if (boxes == null || boxes.Count == 0) return whole.IsEmpty ? new List<Vec3d>() : new List<Vec3d> { whole.Center };
        var d = move.IsZero() ? Vec3d.UnitZ : move.Normalized();
        var u = d.AnyPerpendicular().Normalized();
        var v = Vec3d.Cross(d, u);
        (double U0, double U1, double V0, double V1, double Area) Footprint(Box3d b)
        {
            double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
            foreach (var p in b.Corners()) { var a = Vec3d.Dot(p, u); var w = Vec3d.Dot(p, v); u0 = Math.Min(u0, a); u1 = Math.Max(u1, a); v0 = Math.Min(v0, w); v1 = Math.Max(v1, w); }
            return (u0, u1, v0, v1, (u1 - u0) * (v1 - v0));
        }
        var prints = boxes.Select(Footprint).ToList();
        var anchors = new List<(Vec3d P, double Area)>();
        for (int i = 0; i < boxes.Count; i++)
        {
            var c = boxes[i].Center;
            double cu = Vec3d.Dot(c, u), cv = Vec3d.Dot(c, v);
            bool covered = false;
            for (int j = 0; j < boxes.Count && !covered; j++)
            {
                if (j == i || prints[j].Area <= prints[i].Area * 1.0001) continue;
                covered = cu >= prints[j].U0 && cu <= prints[j].U1 && cv >= prints[j].V0 && cv <= prints[j].V1;
            }
            if (!covered) anchors.Add((c, prints[i].Area));
        }
        return anchors.OrderByDescending(a => a.Area).Take(16).Select(a => a.P).ToList();
    }

    private EvalState? _displayState;

    /// <summary>
    /// The evaluated state with component placements replaced so <see cref="EvalContext.ComponentToWorld"/> gives the
    /// displayed transforms (what the renderer and other presentation code place bodies with); the state itself when
    /// nothing is moved.
    /// </summary>
    public EvalState DisplayState(EvalState state)
    {
        if (!Moved) return state;
        if (_displayState != null) return _displayState;
        var d = state.Clone();
        d.Placements.Clear();
        foreach (var c in _doc.Components)
        {
            var parent = c.ParentId != null ? World(c.ParentId) : Mat4d.Identity;
            d.Placements[c.Id] = parent.Inverse() * World(c.Id);
        }
        return _displayState = d;
    }

    /// <summary>Thin dark satin plastic of rendered trail lines.</summary>
    public static Materials.PbrMaterial TrailMaterial() => new()
    {
        Name = "Trail line", Category = "Default", BaseColor = new Imaging.ColorRgba(0.025f, 0.025f, 0.028f), Metallic = 0, Roughness = 0.5f,
    };

    /// <summary>
    /// Trail lines as thin dashed tubes for the path tracer (one mesh, world coordinates).
    /// </summary>
    public ShapeMesh TrailMesh(double diameter)
    {
        var mesh = new ShapeMesh();
        // Dashes 7 tube diameters long (at least 0.6 mm) with gaps of 0.6 dash; each dash is a 10-sided open tube.
        var r = Math.Max(0.005, diameter / 2);
        double dash = Math.Max(0.6, 7 * r * 2), gap = dash * 0.6;
        const int sides = 10;
        foreach (var t in Trails)
        {
            for (int i = 1; i < t.Points.Count; i++)
            {
                var a = t.Points[i - 1]; var b = t.Points[i];
                var len = Vec3d.Distance(a, b);
                if (len < 1e-9) continue;
                var dir = (b - a) / len;
                var x = dir.AnyPerpendicular().Normalized();
                var y = Vec3d.Cross(dir, x);
                for (double s = 0; s < len; s += dash + gap)
                {
                    double s1 = Math.Min(len, s + dash);
                    if (s1 - s > 1e-6) Tube(mesh, a + dir * s, a + dir * s1, x, y, r, sides);
                }
            }
        }
        return mesh;
    }

    private static void Tube(ShapeMesh m, Vec3d p0, Vec3d p1, Vec3d x, Vec3d y, double r, int sides)
    {
        int baseIdx = m.Positions.Count;
        for (int k = 0; k < sides; k++)
        {
            var ang = 2 * Math.PI * k / sides;
            var n = x * Math.Cos(ang) + y * Math.Sin(ang);
            m.AddVertex(p0 + n * r, n);
            m.AddVertex(p1 + n * r, n);
        }
        // Vertices alternate p0-ring / p1-ring per side (2k, 2k + 1); each side quad is two triangles, wrapping round.
        for (int k = 0; k < sides; k++)
        {
            int a = baseIdx + 2 * k, b = baseIdx + 2 * ((k + 1) % sides);
            m.AddTriangle(a, b, a + 1);
            m.AddTriangle(b, b + 1, a + 1);
        }
    }
}
