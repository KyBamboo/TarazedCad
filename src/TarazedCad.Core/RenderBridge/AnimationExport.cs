using System.Diagnostics;
using System.Globalization;
using TarazedCad.Core.Assemble;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Imaging.Video;
using TarazedCad.Kernel;
using TarazedCad.Materials;
using TarazedCad.Mathematics;
using TarazedCad.Rendering;

namespace TarazedCad.Core.RenderBridge;

/// <summary>What to animate and how to film it (render.animation, the Animation panel, --render-animation).</summary>
public sealed record AnimationOptions
{
    public AnimationKind Kind { get; init; } = AnimationKind.Turntable;
    /// <summary>Frames to render; ≤ 0 = automatic (glTF: the clip's length; otherwise about 4 s).</summary>
    public int Frames { get; init; }
    public double Fps { get; init; } = 30;
    public int Width { get; init; } = 1280;
    public int Height { get; init; } = 720;
    public int Samples { get; init; } = 64;
    /// <summary>Turntable turn in degrees (±360 = seamless loop); positive turns the model counter-clockwise seen from above.</summary>
    public double TurnDegrees { get; init; } = 360;
    /// <summary>Fit camera: elevation in degrees; null = the elevation of <see cref="ViewDirection"/>.</summary>
    public double? ElevationDegrees { get; init; }
    /// <summary>The backdrop and lights turn with the camera (the model spins in a still studio); false = a fixed studio.</summary>
    public bool StudioFollowsCamera { get; init; } = true;
    /// <summary>Joint name, or glTF animation ("name", "number" or "import:animation"); empty = the first.</summary>
    public string Source { get; init; } = "";
    /// <summary>Frames held at the end of an explode or joint motion.</summary>
    public int Hold { get; init; }
    /// <summary>Play the motion back to the start (looping explode/collapse, open/close).</summary>
    public bool Return { get; init; }
    /// <summary>Smoothstep easing of explode and joint motion.</summary>
    public bool Ease { get; init; } = true;
    /// <summary>Camera to orbit (the 3D view's); null = framed automatically.</summary>
    public RenderCamera? ViewCamera { get; init; }
    /// <summary>Fit camera: direction from the model toward the camera at the first frame; null = isometric.</summary>
    public Vec3d? ViewDirection { get; init; }
    /// <summary>Fit camera: vertical field of view in degrees.</summary>
    public double FovDegrees { get; init; } = 35;

    /// <summary>Options from a design's animation settings.</summary>
    public static AnimationOptions From(AnimationSetup s, RenderCamera? viewCamera = null) => new()
    {
        Kind = s.Kind, Frames = s.Frames, Fps = s.Fps, Width = s.Width, Height = s.Height, Samples = s.Samples,
        TurnDegrees = MathX.Deg(s.Turn), ElevationDegrees = s.Camera == AnimationCamera.Fit ? MathX.Deg(s.Elevation) : null,
        StudioFollowsCamera = s.StudioFollowsCamera, Source = s.Source, Hold = s.Hold, Return = s.Return, Ease = s.Ease,
        ViewCamera = s.Camera == AnimationCamera.View ? viewCamera : null,
    };

    /// <summary>Parses "turntable", "explode", "joint", "gltf", "explode+turntable" (and a few spellings).</summary>
    public static AnimationKind ParseKind(string text) => text.Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "") switch
    {
        "turntable" or "spin" or "orbit" => AnimationKind.Turntable,
        "explode" or "exploded" or "explodedview" => AnimationKind.Explode,
        "joint" or "motion" or "jointmotion" => AnimationKind.Joint,
        "gltf" or "glb" or "animation" => AnimationKind.Gltf,
        "explode+turntable" or "explodeturntable" or "explode+spin" or "combined" => AnimationKind.ExplodeTurntable,
        _ => throw new FormatException($"Unknown animation kind '{text}' (turntable, explode, joint, gltf, explode+turntable)."),
    };

    /// <summary>Direction from the model toward the camera for a view name (iso, left-iso, front, top, right, back, left) or "x,y,z".</summary>
    public static Vec3d? ViewDirectionFor(string? view)
    {
        if (string.IsNullOrWhiteSpace(view)) return null;
        switch (view.Trim().ToLowerInvariant())
        {
            case "iso": return new Vec3d(1, -1.25, 0.85);
            case "left-iso" or "iso-left": return new Vec3d(-1, -1.1, 0.75);
            case "front": return new Vec3d(0, -1, 0.15);
            case "back": return new Vec3d(0, 1, 0.15);
            case "right": return new Vec3d(1, 0, 0.15);
            case "left": return new Vec3d(-1, 0, 0.15);
            case "top": return new Vec3d(0.01, -0.01, 1);
        }
        var parts = view.Split(',');
        if (parts.Length != 3) throw new FormatException($"Unknown view '{view}' (iso, left-iso, front, back, left, right, top or x,y,z toward the camera).");
        var v = new double[3];
        for (int i = 0; i < 3; i++)
            if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) throw new FormatException($"'{view}' is not a direction.");
        var d = new Vec3d(v[0], v[1], v[2]);
        return d.LengthSquared > 1e-12 ? d : throw new FormatException("The view direction is zero.");
    }
}

/// <summary>One frame's state: camera turn, explode amount, joint value or glTF time.</summary>
public readonly record struct AnimationFrameState(double TurnRadians, double? Explode, double? JointValue, double? GltfTime);

/// <summary>
/// An animation, prepared up front from the session (on the thread that owns it): the frames' cameras, assembly poses,
/// the body meshes and materials, and the studio fitted to everything the animation shows. <see cref="Scene"/> builds
/// frame i from that alone — no wall clock, no session or document access — so frames are deterministic, can be rendered
/// on another thread, and the document (explode amount, drive values, stored poses, live previews) is never touched:
/// the frames use poses of their own (see <see cref="AssemblyPresentation"/>, <see cref="IPoseSource"/>).
/// </summary>
public sealed class AnimationPlan
{
    // Part: which faces of the body the item shows when its faces are painted differently (null = all). With a section
    // cut, Mesh is then still the whole body: it is cut whole each frame (the cap needs the closed body) and the part
    // taken from what is left.
    private sealed record BodyItem(EvalBody Body, ShapeMesh Mesh, PbrMaterial Material, PbrMaterial? CapMaterial, List<RenderDecal> Decals, string Name, Mat4d Template,
        FaceAppearance.BodyPart? Part = null);

    private readonly List<BodyItem> _bodies = new();
    private RenderScene _template = null!;
    private Mat4d[][]? _worlds;                  // per frame, per body item (moving kinds)
    private ShapeMesh?[]? _trails;               // per frame (rendered trail lines)
    private PbrMaterial _trailMaterial = AssemblyPose.TrailMaterial();
    private RenderCamera[] _cameras = Array.Empty<RenderCamera>();
    private Plane3d? _cut; private bool _caps;
    private IPoseSource? _poseSource; private int _animation;
    private readonly object _gate = new();
    private (Mat4d World, ShapeMesh Source, ShapeMesh? Clipped, ShapeMesh? Cap)[]? _cutCache;

    private AnimationPlan() { }

    public AnimationOptions Options { get; private set; } = new();
    public int FrameCount => States.Count;
    public double FramesPerSecond => Options.Fps;
    public double DurationSeconds => FrameCount / Options.Fps;
    /// <summary>Per-frame state (camera turn, explode amount, joint value, glTF time).</summary>
    public IReadOnlyList<AnimationFrameState> States { get; private set; } = Array.Empty<AnimationFrameState>();
    /// <summary>Path-tracer settings of every frame (the design's render settings with the animation's size and samples).</summary>
    public RenderSettings Settings { get; private set; } = new();
    /// <summary>Bounds of everything the animation shows (the studio is fitted to it).</summary>
    public Box3d LayoutBounds { get; private set; }
    /// <summary>The joint or glTF animation that moves, for messages.</summary>
    public string SourceLabel { get; private set; } = "";
    /// <summary>Whether frames move parts (otherwise only the camera moves).</summary>
    public bool MovesParts => _worlds != null || _poseSource != null;

    public RenderCamera Camera(int frame) => Clone(_cameras[frame]);

    /// <summary>World transform of a body's component in frame <paramref name="frame"/> (null when the body is not shown).</summary>
    public Mat4d? BodyWorld(int frame, string bodyKey)
    {
        int k = _bodies.FindIndex(b => b.Body.Key == bodyKey);
        if (k < 0) return null;
        return _worlds != null ? _worlds[frame][k] : _bodies[k].Template;
    }

    /// <summary>Prepares an animation of <paramref name="session"/>'s design as shown (stored poses and live previews).</summary>
    /// <exception cref="InvalidOperationException">Nothing to animate (no explode steps, joints, animations, visible bodies).</exception>
    public static AnimationPlan Create(CadSession session, AnimationOptions options)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!(options.Fps > 0) || !double.IsFinite(options.Fps)) throw new ArgumentException("The frame rate must be positive.");
        var doc = session.Doc;
        var result = session.Result ?? session.Recompute();
        var plan = new AnimationPlan();
        var shown = AssemblyPresentation.For(session);

        // The pose of frame i comes from a presentation of its own, starting from what is shown now.
        AssemblyPresentation Presentation(double? explode, string? joint, JointValues? drive)
        {
            var p = new AssemblyPresentation();
            foreach (var (k, v) in shown.LiveDrives) p.LiveDrives[k] = v;
            p.LiveExplode = explode ?? shown.LiveExplode;
            if (joint != null && drive is { } d) p.LiveDrives[joint] = d;
            p.Touch();
            return p;
        }

        // ---- source of the motion and the frame states
        var kind = options.Kind;
        SolvedJoint? joint = null; JointDof dof = JointDof.Rotation; double from = 0, to = 1; JointValues jointBase = default;
        double gltfDuration = 0;
        if (kind is AnimationKind.Explode or AnimationKind.ExplodeTurntable)
        {
            if (doc.Explode is not { Steps.Count: > 0 }) throw new InvalidOperationException("The design has no explode steps (assembly.explode_step or assembly.auto_explode).");
            plan.SourceLabel = $"exploded view ({doc.Explode.Steps.Count} steps)";
        }
        else if (kind == AnimationKind.Joint)
        {
            var movable = session.State.Joints.Where(j => j.Type != JointType.Rigid).ToList();
            if (movable.Count == 0) throw new InvalidOperationException("The design has no joint that can move.");
            joint = string.IsNullOrWhiteSpace(options.Source) ? movable[0]
                : movable.FirstOrDefault(j => j.Id == options.Source || string.Equals(j.Name, options.Source.Trim(), StringComparison.OrdinalIgnoreCase))
                  ?? throw new InvalidOperationException($"No movable joint '{options.Source}'. Joints: {string.Join(", ", movable.Select(j => j.Name))}.");
            dof = joint.PrimaryDof == JointDof.Auto ? JointDof.Rotation : joint.PrimaryDof;
            jointBase = shown.LiveDrives.TryGetValue(joint.Id, out var live) ? live : joint.Values;
            (from, to) = JointRange(joint, dof, Value(jointBase, dof));
            plan.SourceLabel = $"joint {joint.Name}";
        }
        else if (kind == AnimationKind.Gltf)
        {
            var (src, anim, label) = FindGltf(session, options.Source);
            plan._poseSource = src; plan._animation = anim;
            gltfDuration = Math.Max(0, src.Animations[anim].Duration);
            plan.SourceLabel = label;
        }
        int frames = options.Frames > 0 ? options.Frames : kind switch
        {
            AnimationKind.Gltf => Math.Max(1, (int)Math.Round(gltfDuration * options.Fps) + 1),
            AnimationKind.ExplodeTurntable => (int)Math.Round(6 * options.Fps),
            AnimationKind.Turntable => (int)Math.Round(4 * options.Fps),
            _ => (int)Math.Round(3 * options.Fps) * (options.Return ? 2 : 1) + Math.Max(0, options.Hold),
        };
        frames = Math.Clamp(frames, 1, 1_000_000);
        plan.Options = options with { Frames = frames };
        plan.States = FrameStates(kind, frames, options, from, to, gltfDuration);

        // ---- template scene (meshes, materials, decals, studio, lights) in the base pose
        var tess = TessellationOptions.Fine;
        var basePose = Presentation(null, null, null).Pose(session);
        var aspect = options.Width / (double)Math.Max(1, options.Height);
        var placeholder = new RenderCamera();
        plan._template = RenderService.BuildScene(session, placeholder, tess, basePose);
        if (!plan._template.Instances.Any(i => i.Tag is EvalBody)) throw new InvalidOperationException("Nothing visible to render.");
        plan._cut = doc.Section.Enabled && doc.Render.ApplySection ? doc.Section.CutPlane : null;
        plan._caps = doc.Section.Caps;
        foreach (var inst in plan._template.Instances)
        {
            if (inst.Tag is not EvalBody b) continue; // section caps and trail lines are made per frame
            // With a section cut the template mesh is clipped where the part was; moving parts are clipped per frame.
            var mesh = plan._cut != null ? b.Appearance(b.Shape != null ? session.Kernel.Tessellate(b.Shape, tess) : b.Mesh(session.Kernel, tess)) : inst.Mesh;
            var part = inst.Part as FaceAppearance.BodyPart;
            // The cap is drawn once per body: with the item of its unpainted faces (or of the whole body).
            bool caps = plan._cut != null && part is not { Keep: true };
            plan._bodies.Add(new BodyItem(b, mesh, inst.Material, caps ? RenderService.CapMaterial(inst.Material) : null, inst.Decals, inst.Name, inst.Transform, part));
        }
        bool moves = kind is AnimationKind.Explode or AnimationKind.Joint or AnimationKind.ExplodeTurntable;
        var trailDiameter = doc.Explode is { RenderTrails: true } ex ? ex.TrailDiameter : (double?)null;
        var bounds = Box3d.Empty;
        if (moves)
        {
            plan._worlds = new Mat4d[frames][];
            if (trailDiameter != null) plan._trails = new ShapeMesh?[frames];
            AssemblyPose? prev = null; (double? E, double? J) prevKey = (double.NaN, double.NaN);
            for (int i = 0; i < frames; i++)
            {
                var st = plan.States[i];
                AssemblyPose pose;
                if (prev != null && Nullable.Equals(prevKey.E, st.Explode) && Nullable.Equals(prevKey.J, st.JointValue)) pose = prev;
                else
                {
                    var drive = joint != null && st.JointValue is { } jv ? joint.Clamp(With(jointBase, dof, jv)) : (JointValues?)null;
                    pose = Presentation(st.Explode, joint?.Id, drive).Pose(session);
                }
                // Frames in the same pose share the transforms (so the tracer sees nothing moved).
                Mat4d[] w;
                if (pose == prev) w = plan._worlds[i - 1];
                else
                {
                    w = new Mat4d[plan._bodies.Count];
                    for (int k = 0; k < w.Length; k++) w[k] = pose.World(plan._bodies[k].Body.ComponentId);
                }
                plan._worlds[i] = w;
                if (plan._trails != null && pose.Trails.Count > 0) plan._trails[i] = pose == prev ? plan._trails[i - 1] : pose.TrailMesh(trailDiameter!.Value);
                if (pose != prev) for (int k = 0; k < w.Length; k++) bounds.Add(AssemblyPose.MeshBounds(plan._bodies[k].Mesh).Transformed(w[k]));
                prev = pose; prevKey = (st.Explode, st.JointValue);
            }
        }
        else
        {
            foreach (var item in plan._bodies) bounds.Add(AssemblyPose.MeshBounds(item.Mesh).Transformed(item.Template));
            if (trailDiameter != null && basePose.Trails.Count > 0) plan._trails = Enumerable.Repeat<ShapeMesh?>(basePose.TrailMesh(trailDiameter.Value), frames).ToArray();
            if (plan._poseSource != null)
            {
                // Posed glTF meshes move: sample the clip for the bounds.
                int samples = Math.Min(frames, 24);
                for (int s = 0; s < samples; s++)
                {
                    int i = samples == 1 ? 0 : (int)Math.Round(s * (frames - 1) / (double)(samples - 1));
                    var posed = plan.Posed(plan.States[i].GltfTime ?? 0);
                    foreach (var item in plan._bodies)
                        if (PosedMesh(item.Body, plan._poseSource, posed) is { } pm) bounds.Add(AssemblyPose.MeshBounds(pm).Transformed(item.Template));
                }
            }
        }
        if (bounds.IsEmpty) bounds = plan._template.Bounds();
        plan.LayoutBounds = bounds;

        // ---- cameras
        plan._cameras = Cameras(plan.States, options, bounds, aspect);
        if (doc.Render.DepthOfField)
            foreach (var c in plan._cameras) { c.ApertureRadius = doc.Render.Aperture * 0.5; c.FocusDistance = Vec3d.Distance(c.Position, c.Target); }
        var settings = RenderService.Settings(doc.Render);
        settings.Width = Math.Clamp(options.Width, 1, 16384); settings.Height = Math.Clamp(options.Height, 1, 16384);
        settings.SamplesPerPixel = settings.Style.IsIllustrated() ? RenderService.IllustratedSamples(options.Samples) : Math.Clamp(options.Samples, 1, 1_000_000);
        plan.Settings = settings;
        if (kind is AnimationKind.Turntable or AnimationKind.ExplodeTurntable && !options.StudioFollowsCamera)
            plan._studioDirection = plan._cameras[0].Forward;
        if (plan._cut != null && plan.MovesParts) plan._cutCache = new (Mat4d, ShapeMesh, ShapeMesh?, ShapeMesh?)[plan._bodies.Count];
        return plan;
    }

    private Vec3d? _studioDirection;

    /// <summary>The render scene of frame <paramref name="frame"/> (thread-safe; uses only what <see cref="Create"/> captured).</summary>
    public RenderScene Scene(int frame)
    {
        if ((uint)frame >= (uint)FrameCount) throw new ArgumentOutOfRangeException(nameof(frame));
        var scene = new RenderScene
        {
            Camera = Camera(frame), Environment = _template.Environment, Lights = _template.Lights,
            LayoutBounds = LayoutBounds, StudioDirection = _studioDirection,
        };
        if (!MovesParts)
        {
            // Only the camera moves: the very same instances every frame (the tracer keeps the model's BVH).
            foreach (var inst in _template.Instances) if (!inst.Name.Equals("Trail lines", StringComparison.Ordinal) || inst.Tag != null) scene.Instances.Add(inst);
            AddTrails(scene, frame);
            return scene;
        }
        var posed = _poseSource != null ? Posed(States[frame].GltfTime ?? 0) : null;
        for (int k = 0; k < _bodies.Count; k++)
        {
            var item = _bodies[k];
            var world = _worlds != null ? _worlds[frame][k] : item.Template;
            var mesh = posed != null && PosedMesh(item.Body, _poseSource!, posed) is { } pm ? pm : item.Mesh;
            if (_cut is { } plane)
            {
                var (clipped, cap) = Cut(k, mesh, world, plane);
                if (cap != null && item.CapMaterial != null) scene.Instances.Add(new RenderInstance { Mesh = cap, Transform = Mat4d.Identity, Material = item.CapMaterial, Name = item.Name + " (cut)" });
                if (clipped == null) continue;
                mesh = clipped;
                if (item.Part is { } p) { mesh = FaceAppearance.Part(mesh, p.Faces, p.Keep); if (mesh.IsEmpty) continue; }
            }
            scene.Instances.Add(new RenderInstance { Mesh = mesh, Transform = world, Material = item.Material, Name = item.Name, Decals = item.Decals, Tag = item.Body });
        }
        AddTrails(scene, frame);
        return scene;
    }

    private RenderInstance? _trailInstance;

    private void AddTrails(RenderScene scene, int frame)
    {
        if (_trails?[frame] is not { } mesh) return;
        lock (_gate)
        {
            if (_trailInstance == null || !ReferenceEquals(_trailInstance.Mesh, mesh))
                _trailInstance = new RenderInstance { Mesh = mesh, Material = _trailMaterial, Name = "Trail lines" };
            scene.Instances.Add(_trailInstance);
        }
    }

    /// <summary>Section cut of a moved part (cached while it stays where it was).</summary>
    private (ShapeMesh? Clipped, ShapeMesh? Cap) Cut(int k, ShapeMesh mesh, Mat4d world, Plane3d plane)
    {
        lock (_gate)
        {
            if (_cutCache != null && _cutCache[k].Source == mesh && _cutCache[k].World.Equals(world)) return (_cutCache[k].Clipped, _cutCache[k].Cap);
            ShapeMesh? cap = null;
            if (_caps)
            {
                var c = MeshSection.Cap(MeshSection.Slice(mesh, world, plane), plane);
                if (!c.IsEmpty) cap = c;
            }
            var clipped = MeshSection.Clip(mesh, RenderService.LocalPlane(plane, world));
            ShapeMesh? result = clipped.IsEmpty ? null : clipped;
            if (_cutCache != null) _cutCache[k] = (world, mesh, result, cap);
            return (result, cap);
        }
    }

    private (double Time, IReadOnlyList<ShapeMesh?> Meshes)? _lastPose;

    private IReadOnlyList<ShapeMesh?> Posed(double time)
    {
        lock (_gate)
        {
            if (_lastPose is { } lp && lp.Time == time) return lp.Meshes;
            var meshes = _poseSource!.Pose(_animation, time);
            _lastPose = (time, meshes);
            return meshes;
        }
    }

    private static ShapeMesh? PosedMesh(EvalBody b, IPoseSource src, IReadOnlyList<ShapeMesh?> posed) =>
        ReferenceEquals(b.PoseSource, src) && (uint)b.PosePart < (uint)posed.Count ? posed[b.PosePart] : null;

    // ------------------------------------------------------------------------------------------------ frame states

    // Smoothstep 3t² − 2t³: starts and stops with zero speed; without easing the motion is linear.
    private static double Smooth(double t, bool ease) { t = Math.Clamp(t, 0, 1); return ease ? t * t * (3 - 2 * t) : t; }

    /// <summary>0→1 progress of a motion over <paramref name="frames"/> (hold at the end, optional return without repeating frame 0).</summary>
    internal static double[] MotionCurve(int frames, int hold, bool ret, bool ease)
    {
        hold = Math.Clamp(hold, 0, Math.Max(0, frames - 2));
        var c = new double[frames];
        if (frames == 1) { c[0] = 1; return c; }
        if (!ret)
        {
            int play = frames - hold;     // frames 0 … play-1 go 0 → 1
            for (int i = 0; i < frames; i++) c[i] = i >= play - 1 ? 1 : Smooth(i / (double)(play - 1), ease);
            return c;
        }
        // Out: p + 1 frames 0 … 1, hold, back: p − 1 frames down to (not including) 0 so the video loops.
        int p = Math.Max(1, (frames - hold) / 2);
        int extraHold = frames - hold - 2 * p;
        int k = 0;
        for (int i = 0; i <= p && k < frames; i++) c[k++] = Smooth(i / (double)p, ease);
        for (int i = 0; i < hold + extraHold && k < frames; i++) c[k++] = 1;
        for (int i = 1; i < p && k < frames; i++) c[k++] = Smooth((p - i) / (double)p, ease);
        while (k < frames) c[k++] = 0;
        return c;
    }

    private static List<AnimationFrameState> FrameStates(AnimationKind kind, int n, AnimationOptions o, double from, double to, double duration)
    {
        var list = new List<AnimationFrameState>(n);
        double turn = MathX.Rad(o.TurnDegrees);
        bool loop = Math.Abs(Math.Abs(o.TurnDegrees) - 360) < 1e-9 || Math.Abs(o.TurnDegrees) > 360;
        double Turn(int i, int count) => count <= 1 ? 0 : loop ? turn * i / count : turn * i / (count - 1);
        switch (kind)
        {
            case AnimationKind.Turntable:
                for (int i = 0; i < n; i++) list.Add(new AnimationFrameState(Turn(i, n), null, null, null));
                break;
            case AnimationKind.Explode:
                foreach (var a in MotionCurve(n, o.Hold, o.Return, o.Ease)) list.Add(new AnimationFrameState(0, a, null, null));
                break;
            case AnimationKind.Joint:
                foreach (var a in MotionCurve(n, o.Hold, o.Return, o.Ease)) list.Add(new AnimationFrameState(0, null, from + a * (to - from), null));
                break;
            case AnimationKind.Gltf:
                for (int i = 0; i < n; i++) list.Add(new AnimationFrameState(0, null, null, n <= 1 ? 0 : duration * i / (n - 1)));
                break;
            case AnimationKind.ExplodeTurntable:
                {
                    // Explode (camera still), orbit the exploded model, optionally collapse at the starting angle again.
                    int e = Math.Max(1, (int)Math.Round(n / (o.Return ? 4.0 : 3.0)));
                    int c = o.Return ? e : 0;
                    int t = Math.Max(1, n - e - c);
                    e = Math.Max(0, n - t - c);
                    for (int i = 0; i < e; i++) list.Add(new AnimationFrameState(0, Smooth(i / (double)e, o.Ease), null, null));
                    for (int i = 0; i < t; i++) list.Add(new AnimationFrameState(loop ? turn * i / t : turn * i / Math.Max(1, t - 1), 1, null, null));
                    double endTurn = loop ? 0 : turn;
                    for (int i = 0; i < c; i++) list.Add(new AnimationFrameState(endTurn, Smooth(1 - i / (double)c, o.Ease), null, null));
                    break;
                }
        }
        return list;
    }

    private static double Value(JointValues v, JointDof dof) => dof switch { JointDof.Rotation => v.Rotation, JointDof.Slide2 => v.Slide2, _ => v.Slide };
    private static JointValues With(JointValues v, JointDof dof, double x) => dof switch
    {
        JointDof.Rotation => v with { Rotation = x },
        JointDof.Slide2 => v with { Slide2 = x },
        _ => v with { Slide = x },
    };

    /// <summary>The range a joint's motion plays (as the 3D view's player): its limits, else a full turn or 20 mm from 0.</summary>
    public static (double From, double To) JointRange(SolvedJoint j, JointDof dof, double current)
    {
        double? lo = dof == JointDof.Rotation ? j.RotationMin : j.SlideMin, hi = dof == JointDof.Rotation ? j.RotationMax : j.SlideMax;
        if (lo is { } a && hi is { } b && b - a > 1e-9) return (a, b);
        if (dof == JointDof.Rotation) { var f = lo ?? Math.Min(0, current); return (f, hi ?? f + 2 * Math.PI); }
        var from = lo ?? Math.Min(0, current);
        return (from, hi ?? Math.Max(from + 20, current));
    }

    private static (IPoseSource Source, int Animation, string Label) FindGltf(CadSession session, string source)
    {
        var doc = session.Doc;
        var sources = new List<(string FeatureId, string Name, IPoseSource Source)>();
        foreach (var b in session.State.Bodies)
            if (b.PoseSource is { Animations.Count: > 0 } ps && !sources.Any(x => ReferenceEquals(x.Source, ps)))
                sources.Add((b.CreatedBy, doc.FindFeature(b.CreatedBy)?.Name ?? b.CreatedBy, ps));
        if (sources.Count == 0) throw new InvalidOperationException("Nothing in the design is animated (insert a glTF/GLB with animations, kept as a mesh).");
        static string AnimName(IPoseSource s, int i) => s.Animations[i].Name.Length > 0 ? s.Animations[i].Name : i.ToString(CultureInfo.InvariantCulture);
        static int Find(IPoseSource s, string text)
        {
            for (int i = 0; i < s.Animations.Count; i++) if (s.Animations[i].Name == text) return i;
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var k) && k >= 0 && k < s.Animations.Count ? k : -1;
        }
        source = source?.Trim() ?? "";
        if (source.Length == 0)
        {
            var (fid, name, src) = sources[0];
            int stored = doc.FindFeature(fid) is ImportFeature f && f.Animation.Length > 0 ? Find(src, f.Animation) : -1;
            int anim = Math.Max(0, stored);
            return (src, anim, $"{name}: {AnimName(src, anim)}");
        }
        int colon = source.IndexOf(':');
        if (colon > 0)
        {
            var feat = source[..colon].Trim(); var an = source[(colon + 1)..].Trim();
            var entry = sources.FirstOrDefault(x => x.FeatureId == feat || string.Equals(x.Name, feat, StringComparison.OrdinalIgnoreCase));
            if (entry.Source != null && Find(entry.Source, an) is var k && k >= 0) return (entry.Source, k, $"{entry.Name}: {AnimName(entry.Source, k)}");
        }
        foreach (var (_, name, src) in sources)
            if (Find(src, source) is var k && k >= 0) return (src, k, $"{name}: {AnimName(src, k)}");
        throw new InvalidOperationException($"No animation '{source}'. Available: {string.Join(", ", sources.SelectMany(s => Enumerable.Range(0, s.Source.Animations.Count).Select(i => $"{s.Name}:{AnimName(s.Source, i)}")))}.");
    }

    // ------------------------------------------------------------------------------------------------ cameras

    private static RenderCamera Clone(RenderCamera c) => new()
    {
        Position = c.Position, Target = c.Target, Up = c.Up, FovY = c.FovY, Orthographic = c.Orthographic, OrthoHeight = c.OrthoHeight,
        ApertureRadius = c.ApertureRadius, FocusDistance = c.FocusDistance,
    };

    /// <summary>Rotation about the vertical axis through <paramref name="pivot"/>.</summary>
    private static Mat4d Spin(Vec3d pivot, double angle) => Mat4d.RotateAbout(new Vec3d(pivot.X, pivot.Y, 0), Vec3d.UnitZ, angle);

    private static RenderCamera[] Cameras(IReadOnlyList<AnimationFrameState> states, AnimationOptions o, Box3d bounds, double aspect)
    {
        var cams = new RenderCamera[states.Count];
        var centre = bounds.Center;
        if (o.ViewCamera is { } view && o.ElevationDegrees == null)
        {
            // Orbit the view's camera (its framing kept) about the vertical axis through the model's centre. The model turns
            // counter-clockwise for a positive turn, so the camera goes the other way.
            for (int i = 0; i < cams.Length; i++)
            {
                var m = Spin(centre, -states[i].TurnRadians);
                var c = Clone(view);
                c.Position = m.TransformPoint(view.Position); c.Target = m.TransformPoint(view.Target); c.Up = m.TransformVector(view.Up);
                cams[i] = c;
            }
            return cams;
        }
        // Fit: a fixed distance that frames everything from every direction of the orbit.
        var d0 = o.ViewDirection is { } vd && !vd.IsZero() ? vd.Normalized()
            : o.ViewCamera is { } vc ? (vc.Position - vc.Target).Normalized() : new Vec3d(1, -1.25, 0.85).Normalized();
        // Spherical angles of the start direction (azimuth about world Z, elevation above the XY plane); each frame's
        // direction keeps the elevation and subtracts its turn from the azimuth. The distance is the largest any frame
        // needs, so the framing does not pump in and out as the model turns.
        double az0 = Math.Atan2(d0.Y, d0.X);
        double el = o.ElevationDegrees is { } e ? MathX.Rad(Math.Clamp(e, -89.9, 89.9)) : Math.Asin(Math.Clamp(d0.Z, -1, 1));
        double fov = MathX.Rad(Math.Clamp(o.FovDegrees, 1, 170));
        Vec3d Dir(double turn) { var az = az0 - turn; return new Vec3d(Math.Cos(el) * Math.Cos(az), Math.Cos(el) * Math.Sin(az), Math.Sin(el)); }
        double dist = 0;
        var seen = new HashSet<double>();
        foreach (var st in states)
            if (seen.Add(st.TurnRadians)) dist = Math.Max(dist, RenderCamera.Frame(bounds, -Dir(st.TurnRadians), fov, aspect).FocusDistance);
        for (int i = 0; i < cams.Length; i++)
        {
            var d = Dir(states[i].TurnRadians);
            var c = RenderCamera.Frame(bounds, -d, fov, aspect);
            c.Position = centre + d * dist;
            c.FocusDistance = dist;
            cams[i] = c;
        }
        return cams;
    }
}

/// <summary>Progress of an animation render: the frame being rendered and its pass.</summary>
public sealed record AnimationProgress(int Frame, int FrameCount, RenderProgress? Pass, double SecondsElapsed, double? SecondsRemaining);

/// <summary>Outcome and timing of an animation render.</summary>
public sealed class AnimationResult
{
    public string Path { get; init; } = "";
    public int FramesWritten { get; set; }
    public int FrameCount { get; init; }
    public double Fps { get; init; }
    public bool Cancelled { get; set; }
    public double Seconds { get; set; }
    public int ModelBuilds { get; set; }
    public int StudioBuilds { get; set; }
    public double PrepareSeconds { get; set; }
    public double TraceSeconds { get; set; }
    public double EncodeSeconds { get; set; }
    public List<SequenceFrameStats> Frames { get; } = new();

    public string Summary()
    {
        var name = System.IO.Path.GetFileName(Path);
        var head = Cancelled
            ? $"Cancelled after {FramesWritten} of {FrameCount} frames; {name} holds the frames rendered so far"
            : $"Wrote {name}: {FramesWritten} frames, {FramesWritten / Fps:0.##} s at {Fps:0.###} fps";
        if (FramesWritten == 0) return head + ".";
        return head + $", in {Seconds:0.#} s ({Seconds / FramesWritten:0.##} s/frame: prepare {PrepareSeconds / FramesWritten:0.###}, trace {TraceSeconds / FramesWritten:0.##}, encode {EncodeSeconds / FramesWritten:0.###}; " +
               $"model BVH built {ModelBuilds}×, backdrop {StudioBuilds}×).";
    }
}

/// <summary>Renders an <see cref="AnimationPlan"/> frame by frame into a video file, image sequence or GIF.</summary>
public static class AnimationExport
{
    /// <summary>
    /// Renders every frame and writes it as soon as it is done. Cancelling stops after the current pass; the file is then
    /// completed with the frames rendered so far (a valid, shorter video). Writes nothing to the document.
    /// </summary>
    /// <param name="onPass">Each progressive pass of the frame being rendered (preview), on the rendering thread.</param>
    public static AnimationResult Render(AnimationPlan plan, string path, FrameWriterOptions? writerOptions = null, CancellationToken ct = default,
        Action<AnimationProgress>? progress = null, Action<int, Image, RenderProgress>? onPass = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (FrameWriters.Unsupported(path) is { } why) throw new ArgumentException(why, nameof(path));
        var st = plan.Settings;
        var result = new AnimationResult { Path = path, FrameCount = plan.FrameCount, Fps = plan.FramesPerSecond };
        var clock = Stopwatch.StartNew();
        var tracer = new SequenceTracer(st);
        using (var writer = FrameWriters.Create(path, st.Width, st.Height, plan.FramesPerSecond, writerOptions))
        {
            if (writer is ImageSequenceWriter seq) result = new AnimationResult { Path = seq.Path, FrameCount = plan.FrameCount, Fps = plan.FramesPerSecond };
            try
            {
                for (int i = 0; i < plan.FrameCount; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    double elapsed = clock.Elapsed.TotalSeconds;
                    progress?.Invoke(new AnimationProgress(i, plan.FrameCount, null, elapsed, i > 0 ? elapsed / i * (plan.FrameCount - i) : null));
                    int frame = i;
                    var img = tracer.Render(plan.Scene(i), ct, onPass == null && progress == null ? null : (im, p) =>
                    {
                        onPass?.Invoke(frame, im, p);
                        var el = clock.Elapsed.TotalSeconds;
                        progress?.Invoke(new AnimationProgress(frame, plan.FrameCount, p, el, frame > 0 ? el / (frame + (double)p.Pass / p.TotalPasses) * (plan.FrameCount - frame - (double)p.Pass / p.TotalPasses) : null));
                    });
                    var stats = tracer.LastFrame!;
                    result.Frames.Add(stats);
                    result.PrepareSeconds += stats.PrepareSeconds; result.TraceSeconds += stats.TraceSeconds;
                    var t0 = clock.Elapsed.TotalSeconds;
                    writer.WriteFrame(img.ToSrgb8(st.Exposure, st.ToneMapping));
                    result.EncodeSeconds += clock.Elapsed.TotalSeconds - t0;
                    result.FramesWritten++;
                }
            }
            catch (OperationCanceledException) { result.Cancelled = true; }
            writer.Finish();
        }
        result.ModelBuilds = tracer.ModelBuilds; result.StudioBuilds = tracer.StudioBuilds;
        result.Seconds = clock.Elapsed.TotalSeconds;
        return result;
    }
}
