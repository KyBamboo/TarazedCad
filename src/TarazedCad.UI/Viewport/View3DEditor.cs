using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Inspect;
using TarazedCad.Core.Ops;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Rendering;
using TarazedCad.Sketching;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>
/// The 3D viewport editor: navigation (Fusion or Blender mouse scheme), ViewCube, picking and selection of
/// bodies/faces/edges/profiles/guides with pre-selection, sketch mode with interactive tools, overlays.
/// </summary>
/// <remarks>
/// Each frame the host calls <see cref="PreRender"/> before the 2D UI pass (3D passes into an offscreen texture, only
/// when something changed), then the workbench calls <see cref="Draw"/>: the texture is drawn as an image, sketch
/// overlays and handles are painted over it, and <c>HandleInput</c> routes the mouse in priority order: navigation,
/// Move/Copy handles, joint and explode handles, sketch tools, then hover picking and click selection. A stage that
/// takes the mouse sets <c>MouseConsumed</c> or returns early. Floating widgets (ViewCube, bars, palettes) register
/// <c>Ui.Block</c> rectangles, which keep the viewport from seeing the mouse there from the next frame on.
/// </remarks>
public sealed partial class View3DEditor : Editor
{
    private readonly IGpu _gpu;
    private ViewportRenderer? _renderer;
    private readonly ViewCube _cube = new();
    /// <summary>The view cube's corner as last drawn: no dialog or card is put over it.</summary>
    public Rect CubeCorner => _cube.Corner;
    /// <summary>The corner's view cube (for tests).</summary>
    internal ViewCube Cube => _cube;
    private readonly SketchOverlay _sketchOverlay = new();
    private SketchToolController? _tools;
    private Rect _rect;
    /// <summary>Framebuffer pixels per toolkit pixel, as passed to <see cref="PreRender"/>.</summary>
    private float _scale = 1;
    /// <summary>
    /// The offscreen 3D image is stale (camera, evaluation, selection, hover or display settings changed).
    /// </summary>
    private bool _dirty = true;
    /// <summary>View-projection of the last render: a change means the camera moved.</summary>
    private Mat4d _lastVp;
    /// <summary>Pre-selection: what the cursor is over (drawn highlighted; a click selects it).</summary>
    private SelItem? _hover;
    private SelectionView? _selView;
    /// <summary>
    /// Fully constrained entities of the active sketch, drawn in the fixed colour (_statusSketch: whose).
    /// </summary>
    private HashSet<int> _sketchStatus = new();
    private string? _statusSketch;
    /// <summary>
    /// Mouse position of the last hover pick: picking repeats only after the mouse moves or the view changes.
    /// </summary>
    private (Vec2f Pos, bool Valid) _lastPickPos;
    private bool _navigating;
    /// <summary>
    /// Button driving the current navigation drag (0 left with a navigation-bar tool, 1 right, 2 middle); −1 none.
    /// </summary>
    private int _navButton = -1;
    /// <summary>Navigation bar tool (Fusion's Orbit / Pan / Zoom buttons): the left button navigates until Esc.</summary>
    private NavTool _navTool;
    private Vec2f _navAnchor;
    /// <summary>Right button: a drag orbits, a click (no movement) opens the context menu.</summary>
    private bool _rightArmed;
    private Vec2f _rightPress;
    /// <summary>Point the current orbit turns about (the model point under the cursor where it started).</summary>
    private Vec3d? _orbitPivot;
    private enum NavTool { None, Orbit, Pan, Zoom }
    private bool _firstFit = true;
    /// <summary>Where the left button went down over the viewport; a release within 5 px of it is a click.</summary>
    private Vec2f _pressPos;
    private bool _pressedHere;

    public View3DEditor(Workbench? wb, IGpu gpu) : base(wb!) { _gpu = gpu; }

    public void Attach(Workbench wb)
    {
        _wbOverride = wb;
        _tools = new SketchToolController(wb) { LabelAt = _sketchOverlay.LabelAt, ModelSnapAt = ModelSnapAt };
        _selView = new SelectionView(wb.Session.Selection);
        // After every recompute: redraw, rebuild the ID buffer when next needed and recheck which sketch entities are
        // fully constrained.
        // (Every design the window opens is listened to; only the one in front has anything to redraw.)
        wb.Adopted += s =>
        {
            s.Evaluated += _ => { if (ReferenceEquals(s, Wb.Session)) { _dirty = true; _renderer?.InvalidatePick(); RefreshSketchStatus(); } };
            s.Selection.Changed += () => { if (ReferenceEquals(s, Wb.Session)) _dirty = true; };
        };
    }

    /// <summary>The camera and display of one tab, kept while another is in front.</summary>
    private sealed record TabView(Vec3d Target, double Distance, Quatd Rotation, bool Orthographic, double FovY, DisplayMode Mode, bool FirstFit,
        bool SketchView, bool SketchWasParallel, Frame3d SketchFrame);

    public override object? SaveTabState()
    {
        // (A view that was still turning is kept where it was going: the animation is not carried over.)
        Camera.Finish();
        return new TabView(Camera.Target, Camera.Distance, Camera.Rotation, Camera.Orthographic, Camera.FovY, Mode, _firstFit, _sketchView, _sketchWasParallel, _sketchFrame);
    }

    public override void RestoreTabState(object? state)
    {
        Camera.StopAnimation();
        if (state is TabView v)
        {
            Camera.Target = v.Target; Camera.Distance = v.Distance; Camera.Rotation = v.Rotation;
            Camera.Orthographic = v.Orthographic; Camera.FovY = v.FovY;
            Mode = v.Mode; _firstFit = v.FirstFit;
            // (A sketch being drawn in that tab: its view, and what to go back to when it is left, are that tab's.)
            _sketchView = v.SketchView; _sketchWasParallel = v.SketchWasParallel; _sketchFrame = v.SketchFrame;
        }
        else
        {
            // A tab shown for the first time: the home view, fitted to the design once its bodies are there.
            Camera.Rotation = ViewCamera.IsoRotation();
            _firstFit = true;
            _sketchView = false;
        }
        // Everything tied to the design that was in front is let go: the tool in hand, what the mouse was over, the
        // selection the overlays ask, the navigation in progress.
        _selView = new SelectionView(Wb.Session.Selection);
        _hover = null; _navButton = -1; _navTool = NavTool.None; _orbitPivot = null; _rightArmed = false; _pressedHere = false;
        _tools?.SetTool(SketchTool.Select);
        OnDocumentReplaced();
        SceneChanged();
        RefreshSketchStatus();
    }

    // The base Editor is built without a workbench (the host creates the viewport before it); Attach supplies it.
    private Workbench? _wbOverride;
    private new Workbench Wb => _wbOverride!;
    private new Ui Ui => Wb.Ui;
    private new IPainter P => Wb.Ui.P;
    private new Theme T => Wb.Ui.Theme;

    public override SpaceType Type => SpaceType.View3D;
    public override string Title => "3D Viewport";
    public override string Icon => "display";

    public ViewCamera Camera { get; } = new();

    /// <summary>What the mouse was over in the viewport's last frame of input: see <see cref="PointerOn"/>.</summary>
    public enum PointerPlace
    {
        /// <summary>Not over the viewport, or over something above it (a bar, a palette, a dialog, the ViewCube).</summary>
        Elsewhere,
        /// <summary>Over the bare view: the model or the background.</summary>
        View,
        /// <summary>Over the view where the left button has a drag of its own: a handle, or a navigation tool is on.</summary>
        Handle,
    }

    /// <summary>
    /// What the mouse was over when the viewport last looked at its input. Nothing here reads it; it is for a host
    /// that turns a finger into mouse input (the browser version) and has to choose what a drag there should do.
    /// The host may set it back to Elsewhere before a frame, to tell a frame in which the viewport was not drawn.
    /// </summary>
    public PointerPlace PointerOn { get; set; }
    // Kept here as well: the renderer only exists after the first GPU frame, and a mode set before that (a script line
    // run at start-up, --exec with --screenshot) must not be lost.
    private DisplayMode _mode = DisplayMode.ShadedWithEdges;
    public DisplayMode Mode { get => _mode; set { _mode = value; if (_renderer != null) _renderer.Mode = value; _dirty = true; } }
    public bool IsAnimating => Camera.IsAnimating;
    /// <summary>True while the animation player is running (the view redraws every frame).</summary>
    public bool IsPlaying => _player.Playing && _player.Live;
    public string? ActiveToolId => _tools?.Tool switch
    {
        null or SketchTool.Select => null,
        var t => "sketch.tool_" + ToolSuffix(t.Value),
    };
    public SketchToolController? Tools => _tools;

    public static string ToolSuffix(SketchTool t) => t switch
    {
        SketchTool.CenterRectangle => "center_rectangle",
        _ => t.ToString().ToLowerInvariant(),
    };

    public RenderCamera RenderCamera(double aspect) => Camera.ToRenderCamera(aspect);

    /// <summary>What is on show changed without the model changing (another workspace was opened): build the scene again.</summary>
    public void SceneChanged() { _dirty = true; _renderer?.InvalidatePick(); _hover = null; }

    public void OnDocumentReplaced() { _dirty = true; _tools?.Cancel(); OnAssemblyDocumentReplaced(); }

    // ---------------- sketch mode ----------------

    // The view a sketch is drawn in: straight on to its plane and with no perspective (what is drawn is then true to
    // shape everywhere, not only at the middle of the view). Leaving the sketch, by Finish or by Cancel, the
    // projection goes back to what it was before and the view turns to an angle the result can be seen from. With
    // the preference off (Settings > Interface > Sketch view) the view only turns to face the plane, as it used to.
    private bool _sketchView, _sketchWasParallel;
    private Frame3d _sketchFrame = Frame3d.XY;

    public void EnterSketch(string id)
    {
        _tools?.SetTool(SketchTool.Select);
        RefreshSketchStatus();
        // Look at the sketch plane (Fusion does this automatically).
        if (Wb.Session.State.Sketches.TryGetValue(id, out var sk))
        {
            LookAt(sk.Frame);
            _sketchFrame = sk.Frame;
            if (Wb.Prefs.SketchFlatView)
            {
                // (From one sketch straight into another: what is remembered is the projection before the first.)
                if (!_sketchView) _sketchWasParallel = Camera.Orthographic;
                _sketchView = true;
                Camera.Orthographic = true;
            }
        }
        _dirty = true;
    }

    public void ExitSketch()
    {
        _tools?.SetTool(SketchTool.Select);
        if (_sketchView)
        {
            _sketchView = false;
            Camera.Orthographic = _sketchWasParallel;
            Camera.AnimateTo(AngledRotation(_sketchFrame), Camera.Target, Camera.Distance);
            FitAll();
        }
        _dirty = true;
    }

    /// <summary>
    /// The angle a sketch's result is looked at from when the sketch is left: from the side the sketch faces, turned
    /// off to one side and up, so that depth shows. For a sketch facing up that is the home view itself.
    /// </summary>
    internal static Quatd AngledRotation(Frame3d sketch)
    {
        var n = sketch.ZDir.Normalized();
        if (n.Z > 0.9) return ViewCamera.IsoRotation();
        // Facing down: the home view's side, from below. Otherwise: out from the plane, to one side along it, and up.
        if (n.Z < -0.9) return ViewCube.RotationFor(new Vec3d(1, -1, -1).Normalized());
        var side = Vec3d.Cross(Vec3d.UnitZ, n).Normalized();
        return ViewCube.RotationFor((n + side * 0.8 + Vec3d.UnitZ * 0.8).Normalized());
    }

    public void LookAt(Frame3d f)
    {
        var dir = f.ZDir;
        // Keep the sketch's Y axis pointing up on screen.
        var rot = ViewCamera.LookRotation(dir, f.YDir);
        // The target slides along the plane normal onto the sketch plane, so the view turns to face it without
        // panning.
        Camera.AnimateTo(rot, Camera.Target - dir * Vec3d.Dot(Camera.Target - f.Origin, dir), Camera.Distance);
    }

    public void RefreshSketchStatus()
    {
        var sk = Wb.Session.ActiveSketch;
        if (sk == null) { _sketchStatus = new(); _statusSketch = null; return; }
        try { _sketchStatus = sk.Model.AnalyzeStatus().FullyConstrainedEntities; }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { _sketchStatus = new(); }
        _statusSketch = sk.Id;
        _dirty = true;
    }

    public void SetSketchTool(SketchTool t) { _tools?.SetTool(t); _dirty = true; }

    // ---------------- view ops ----------------

    public void Home() => Camera.AnimateTo(ViewCamera.IsoRotation(), Camera.Target, Camera.Distance);

    /// <summary>The home view, fitted to the design at the next frame that has bodies to show (a design just opened or built).</summary>
    public void HomeWhenShown() { Camera.StopAnimation(); Camera.Rotation = _lookFrom is { } d ? ViewCube.RotationFor(d) : ViewCamera.IsoRotation(); _firstFit = true; _dirty = true; }

    // A sample's own opening view (wm.look): the direction to look from until the next first fit, so the home view
    // asked for after the sample is built looks from there too, and how much closer than the fit. The first fit clears both.
    private Vec3d? _lookFrom;
    private double _lookZoom = 1;

    /// <summary>Looks at the design from a direction (from the design toward the eye) and fits it at the next frame that has bodies.</summary>
    public void LookFromWhenShown(Vec3d eyeDir, double zoom = 1)
    {
        _lookFrom = eyeDir; _lookZoom = Math.Max(1, zoom);
        Camera.StopAnimation(); Camera.Rotation = ViewCube.RotationFor(eyeDir); _firstFit = true; _dirty = true;
    }

    // Closer than the fit by a factor, the target moved toward the design's own solids (not the display-only bodies
    // drawn round them) by as much as the zoom takes in.
    private void ZoomToSolids(double zoom)
    {
        var solid = Wb.Session.State.Bodies.Where(b => !b.IsReference).Select(b => b.Key).ToHashSet();
        var box = Box3d.Empty;
        foreach (var b in _bodies) if (solid.Contains(b.Key)) box.Add(b.Mesh.Bounds().Transformed(b.World));
        if (!box.IsEmpty) Camera.Target += (box.Center - Camera.Target) * (1 - 1 / zoom);
        Camera.Distance /= zoom;
    }

    public void FitAll(bool animate = true)
    {
        var box = SceneBounds();
        Camera.Fit(box, animate);
    }

    public Box3d SceneBounds()
    {
        var s = Wb.Session;
        var box = Box3d.Empty;
        foreach (var b in VisibleBodies()) box.Add(b.Mesh.Bounds().Transformed(b.World));
        // Visibility is read from the document (not the cached evaluation, which outlives eye toggles).
        foreach (var sk in s.State.Sketches.Where(x => !s.Doc.HiddenItems.Contains(x.Key)).Select(x => x.Value))
            // Sketch curves count too, sampled coarsely (the bounds need not be exact).
            foreach (var c in sk.Model.Curves)
                try { foreach (var p in sk.Model.ToCurve2d(c.Id).Polyline(1)) box.Add(sk.Frame.PointAt(p)); } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
        return box;
    }

    public void SetView(string direction)
    {
        // Eye directions (from the target toward the eye), Z up: the front view looks from −Y, as in Fusion.
        Vec3d dir = direction.ToLowerInvariant() switch
        {
            "front" => -Vec3d.UnitY, "back" => Vec3d.UnitY, "right" => Vec3d.UnitX, "left" => -Vec3d.UnitX,
            "top" => Vec3d.UnitZ, "bottom" => -Vec3d.UnitZ, _ => new Vec3d(1, -1, 0.8),
        };
        Camera.AnimateTo(ViewCube.RotationFor(dir), Camera.Target, Camera.Distance);
    }

    public void RestoreNamedView(NamedView v)
    {
        var dir = (v.Eye - v.Target).Normalized();
        Camera.Orthographic = v.Orthographic;
        Camera.AnimateTo(ViewCamera.LookRotation(dir, v.Up), v.Target, Vec3d.Distance(v.Eye, v.Target));
    }

    // ---------------- per-frame ----------------

    private List<BodyDraw> _bodies = new();
    /// <summary>The bodies as last drawn (for tests: what is shown, and how see-through).</summary>
    internal IReadOnlyList<BodyDraw> BodiesShown => _bodies;
    private List<GuideDraw> _guides = new();

    private IEnumerable<BodyDraw> VisibleBodies() => _bodies;

    // ---- the tool of a Cut, shown while its dialog is open ----
    // With Operation Cut (or Intersect) the body doing the cutting is not in the result, so the preview showed only
    // the hole it left: the tool could not be seen being sized and placed. While the dialog of a feature with an
    // Operation is open and the operation is Cut or Intersect, its tool is drawn see-through over the preview of
    // the result. It is drawn and nothing else: not picked, not measured, not part of the view's fit. With OK or
    // Cancel the dialog is gone and the tool with it.

    private List<BodyDraw> _cutTools = new();
    /// <summary>The tools drawn see-through this frame (for the open dialog's Cut or Intersect); empty otherwise.</summary>
    public IReadOnlyList<BodyDraw> ToolsShown => _cutTools;
    private static readonly Materials.PbrMaterial CutToolLook = new() { Name = "Cut tool", BaseColor = new(0.85f, 0.16f, 0.12f), Roughness = 0.6f };
    private static readonly Materials.PbrMaterial IntersectToolLook = new() { Name = "Intersect tool", BaseColor = new(0.12f, 0.35f, 0.85f), Roughness = 0.6f };
    private const float ToolOpacity = 0.28f;

    /// <summary>True for a feature that has an Operation and has it at Cut or Intersect.</summary>
    internal static bool CutsOrIntersects(Feature f) =>
        Core.Rna.RnaStruct.For(f.GetType()).Find("Operation")?.Get(f) is FeatureOperation.Cut or FeatureOperation.Intersect;

    private List<BodyDraw> ToolsOfTheOpenDialog(Core.Session.CadSession s)
    {
        var draws = new List<BodyDraw>();
        if (Wb.Dialog.Session is not { IsOpen: true } open || !CutsOrIntersects(open.Feature)) return draws;
        int n = 0;
        foreach (var tool in s.State.Tools)
        {
            if (tool.FeatureId != open.Feature.Id) continue;
            ShapeMesh mesh;
            try { mesh = tool.Mesh(s.Kernel, s.Evaluator.Tessellation); }
            catch (Kernel.KernelException) { continue; }
            draws.Add(new BodyDraw
            {
                Key = "\u0001tool:" + n++, Mesh = mesh, World = Mat4d.Identity, Opacity = ToolOpacity, Pickable = false,
                Material = tool.Operation == FeatureOperation.Cut ? CutToolLook : IntersectToolLook,
            });
        }
        return draws;
    }

    /// <summary>
    /// Builds this frame's draw lists from the evaluated state: one <see cref="BodyDraw"/> per visible body (display
    /// mesh, placement, material, selection and hover) and the origin and construction plane/axis guides.
    /// </summary>
    internal void BuildDrawLists()
    {
        var s = Wb.Session;
        var doc = s.Doc;
        var sel = s.Selection;
        // A context outside any recompute, only to read body meshes; the RemoveFeature just fills its "current
        // feature" slot.
        var ctx = new EvalContext(s.Kernel, doc, s.State, new RemoveFeature(), s.Result?.Parameters ?? ParameterTable.Build(doc), s.Evaluator.Tessellation);
        var list = new List<BodyDraw>();
        var sources = RefreshPoseSources();
        // The player's live pose replaces the stored one of its import while it is shown.
        var gltfLive = _player.Live && _playerKind == PlayerKind.Gltf;
        var live = gltfLive ? sources.FirstOrDefault(x => x.FeatureId == _player.FeatureId).Source : null;
        if (gltfLive && live == null) { _player.Live = false; _player.Playing = false; }
        // Components as shown: joint drives being previewed and the exploded view.
        var pose = CurrentPose();
        var posed = live != null ? PoseMeshes(live) : null;
        // While a feature dialog is open the bodies drawn are the preview of its result, but its inputs are picked from
        // the design as it was before the feature (CadSession.InputState). `staged` = the two differ.
        var input = PickState;
        bool staged = !ReferenceEquals(input, s.State);
        // A feature that works only inside a body (Wall Infill) shows nothing from outside: while its dialog is open the
        // bodies it changed are drawn see-through. (Found by using it in a real window: every setting was changed blind.)
        // (Held against the design as it was before the feature whatever is being picked just now: the dialog's active
        // input may be one that picks from what is shown, as Wall Infill's Aim Points does, and then nothing is "staged".)
        var before = s.InputState;
        bool inside = !ReferenceEquals(before, s.State) && Wb.Dialog.Session?.Feature is { WorksInside: true };
        // And the bodies a feature in the design asks to be shown that way for good (Wall Infill, Show Inside): those
        // features that are not suppressed and not rolled back past.
        var shownInside = new Dictionary<string, float>();
        foreach (var f in doc.Features.Take(doc.ActiveCount).Where(f => !f.Suppressed))
            foreach (var key in f.SeeThrough)
                shownInside[key] = shownInside.TryGetValue(key, out var o) ? Math.Min(o, f.SeeThroughOpacity) : f.SeeThroughOpacity;
        // The dialog's See through (while a hollow is being made): every body see-through, so every wall inside shows.
        float seeThrough = Wb.Dialog.SeeingThrough ? Editors.FeatureDialog.SeeThroughOpacity : 1;
        foreach (var b in s.State.Bodies)
        {
            if (!ExportOp.BodyIsVisible(doc, b)) continue;
            ShapeMesh mesh;
            ShapeMesh? inputMesh = null;
            bool changedInside = shownInside.ContainsKey(b.Key) || (inside && before.Body(b.Key) is { } earlier && !ReferenceEquals(earlier, b));
            float insideOpacity = shownInside.TryGetValue(b.Key, out var asked) ? asked : 0.3f;
            // A body the feature in the dialog made itself has no edges or faces that feature could take as inputs.
            bool ownResult = false;
            try
            {
                // A body from the glTF import being played shows the player's posed mesh for its part; any other body
                // its display mesh with its appearance applied.
                mesh = posed != null && ReferenceEquals(b.PoseSource, live) && (uint)b.PosePart < (uint)posed.Count && posed[b.PosePart] is { } pm
                    ? pm : b.Appearance(ctx.MeshOf(b));
                if (staged)
                {
                    // The same body before the feature: when the feature changed it, picks and highlights go to that
                    // earlier body (a rounded edge can only be picked, and shown as picked, on the body that still has it).
                    var was = input.Body(b.Key);
                    if (was == null) ownResult = true;
                    else if (!ReferenceEquals(was, b)) inputMesh = was.Mesh(s.Kernel, s.Evaluator.Tessellation);
                }
            }
            catch (Kernel.KernelException) { continue; }
            var key = b.Key;
            // Selected faces and edges of this body, as mesh indices for the renderer's highlight draws.
            var selFaces = sel.Items.Where(i => i.Kind == SelKind.Face && i.Key == key).Select(i => i.Index).ToHashSet();
            var selEdges = sel.Items.Where(i => i.Kind == SelKind.Edge && i.Key == key).Select(i => i.Index).ToHashSet();
            var meta = doc.Bodies.GetValueOrDefault(key);
            var material = RenderService.MaterialFor(doc, b);
            // A picture coloured by value (a flow section, streamlines: unlit, display-only) is not tinted while the
            // pointer is over it: the tint would change what its colours say, and such a picture often fills the view.
            bool picture = b.IsReference && material.Unlit;
            list.Add(new BodyDraw
            {
                Key = key, Mesh = mesh, World = pose.World(b.ComponentId), Material = material,
                Opacity = Math.Min(Math.Min((float)(meta?.Opacity ?? 1), changedInside ? insideOpacity : 1), seeThrough), Selected = sel.Contains(new SelItem(SelKind.Body, key)),
                Hover = !picture && _hover?.Kind == SelKind.Body && _hover.Key == key,
                SelectedFaces = selFaces, SelectedEdges = selEdges,
                HoverFace = !picture && _hover?.Kind == SelKind.Face && _hover.Key == key ? _hover.Index : -1,
                HoverEdge = !picture && _hover?.Kind == SelKind.Edge && _hover.Key == key ? _hover.Index : -1,
                Pickable = (meta?.Selectable ?? true) && !ownResult,
                InputMesh = inputMesh,
                Decals = doc.Decals.Count > 0 ? DecalService.ForBody(doc, key, mesh) : Array.Empty<Rendering.RenderDecal>(),
                FacePaint = FaceAppearance.For(doc, b, mesh)?.DrawList ?? Array.Empty<(Materials.PbrMaterial, int[])>(),
            });
        }
        _bodies = list;
        _cutTools = ToolsOfTheOpenDialog(s);
        if (_renderer != null) _renderer.Overlays = ThreadOverlays(s, list);
        // Guides: origin planes/axes when shown, construction geometry.
        var guides = new List<GuideDraw>();
        // Guide size from the model: 35% of the last bounds diagonal, at least 20 mm.
        var size = Math.Max(20, SceneBoundsQuick() * 0.35);
        // Origin planes and axes: shown unless hidden in the browser. Hidden, they still appear while a command's pick
        // filter is active (so they can be picked), or during a feature edit when one of them is selected.
        if (!doc.HiddenItems.Contains("origin") || Wb.PickFilter?.Contains(SelKind.OriginPlane) == true || sel.OfKind(SelKind.OriginPlane, SelKind.OriginAxis).Any())
        {
            bool show = !doc.HiddenItems.Contains("origin") || Wb.PickFilter != null;
            if (show || s.ActiveEdit != null)
            {
                foreach (var (name, frame) in new[] { ("XY", Frame3d.XY), ("XZ", Frame3d.XZ), ("YZ", Frame3d.YZ) })
                {
                    var item = new SelItem(SelKind.OriginPlane, name);
                    guides.Add(new GuideDraw(name, SelKind.OriginPlane, frame, size * 0.5, T.ConstructionPlane.WithAlpha(40), false, sel.Contains(item), _hover?.SameTarget(item) == true));
                }
                foreach (var (name, axis, col) in new[] { ("X", Vec3d.UnitX, T.AxisX), ("Y", Vec3d.UnitY, T.AxisY), ("Z", Vec3d.UnitZ, T.AxisZ) })
                {
                    var item = new SelItem(SelKind.OriginAxis, name);
                    guides.Add(new GuideDraw(name, SelKind.OriginAxis, Frame3d.FromNormal(Vec3d.Zero, axis), size * 0.7, col, true, sel.Contains(item), _hover?.SameTarget(item) == true));
                }
            }
        }
        foreach (var (id, c) in s.State.Construction)
        {
            if (doc.HiddenItems.Contains(id)) continue;
            var kind = c.Kind == ConstructionKind.Plane ? SelKind.ConstructionPlane : SelKind.ConstructionAxis;
            var item = new SelItem(kind, id);
            if (c.Kind == ConstructionKind.Plane)
                guides.Add(new GuideDraw(id, kind, c.Plane, c.Size * 0.5, T.ConstructionPlane, false, sel.Contains(item), _hover?.SameTarget(item) == true));
            else if (c.Kind == ConstructionKind.Axis)
                guides.Add(new GuideDraw(id, kind, Frame3d.FromNormal(c.Axis.Origin, c.Axis.Direction), c.Size, T.SketchConstruction, true, sel.Contains(item), _hover?.SameTarget(item) == true));
        }
        _guides = guides;
    }

    private (EvalState? State, string Visible, IReadOnlyList<OverlayLines> Lines) _threadOverlays = (null, "", Array.Empty<OverlayLines>());

    /// <summary>Cosmetic threads of the visible bodies as helix + end-ring polylines (recomputed when the evaluation changes).</summary>
    private IReadOnlyList<OverlayLines> ThreadOverlays(Core.Session.CadSession s, List<BodyDraw> visible)
    {
        if (s.State.Threads.Count == 0) return Array.Empty<OverlayLines>();
        var keys = string.Join(",", visible.Select(b => b.Key));
        if (ReferenceEquals(_threadOverlays.State, s.State) && _threadOverlays.Visible == keys) return _threadOverlays.Lines;
        var shown = visible.Select(b => b.Key).ToHashSet();
        var lines = new List<IReadOnlyList<Vec3d>>();
        foreach (var t in Core.Threads.ThreadService.Query(s.State, s.Doc, s.Kernel, s.Evaluator.Tessellation, resolveFaces: false))
            if (!t.Modeled && shown.Contains(t.BodyKey)) lines.AddRange(Core.Threads.ThreadService.DisplayLines(t));
        IReadOnlyList<OverlayLines> result = lines.Count == 0 ? Array.Empty<OverlayLines>() : new[] { new OverlayLines(lines, Col.Hex("#D98A1C"), 1.4f) };
        _threadOverlays = (s.State, keys, result);
        return result;
    }

    private string _drawSig = "";
    private double _quickBounds = 100;
    private double SceneBoundsQuick() => _quickBounds;

    /// <summary>GPU passes before the 2D frame (renders the 3D scene into an offscreen texture).</summary>
    public void PreRender(float scale)
    {
        _scale = scale;
        if (_rect.IsEmpty) return;
        _renderer ??= new ViewportRenderer(_gpu) { Mode = _mode };
        Camera.Viewport = _rect;
        // Camera transitions (ViewCube, Fit, Home) advance with the UI clock, in seconds.
        var animating = Camera.Update(Ui.In.Time);
        if (IsPlaying) TickPlayer();
        else _player.LastTick = -1;
        var vp = Camera.ViewProjection;
        if (!vp.Equals(_lastVp) || animating) { _dirty = true; _lastVp = vp; }
        // Pick filters (modal plane pick, dialog inputs) and visibility toggles change what is drawn without an evaluation.
        var filter = Wb.PickFilter;
        var doc = Wb.Session.Doc;
        var sig = (filter == null ? "-" : string.Join(",", filter.OrderBy(k => k))) + "|" + string.Join(",", doc.HiddenItems.OrderBy(x => x, StringComparer.Ordinal));
        // Browser eyes, opacity, selectability and appearances change the drawn bodies without an evaluation.
        foreach (var (k, m) in doc.Bodies)
            if (!m.Visible || m.Opacity != 1 || !m.Selectable || m.Material != null || m.Color != null)
                sig += $"|{k}:{(m.Visible ? 1 : 0)}{(m.Selectable ? 1 : 0)}{m.Opacity:R}{m.Material}{m.Color}";
        foreach (var c in doc.Components) if (!c.Visible) sig += "|c:" + c.Id;
        // A feature's Show Inside changes how its body is drawn and nothing else (the evaluation is not run again).
        foreach (var f in doc.Features.Take(doc.ActiveCount)) if (!f.Suppressed) foreach (var key in f.SeeThrough) sig += "|in:" + key;
        // The dialog's See through check box changes how every body is drawn and nothing else.
        if (Wb.Dialog.SeeingThrough) sig += "|see-through";
        var section = Wb.Session.Doc.Section;
        sig += section.Enabled ? $"|sec:{section.Plane},{section.Origin},{section.Normal},{section.Offset:R},{section.Flip},{section.Caps}" : "|sec:off";
        if (sig != _drawSig) { _dirty = true; _drawSig = sig; }
        // Nothing changed: the last offscreen image is reused (re-rendering is the expensive part of a frame).
        if (!_dirty) return;
        BuildDrawLists();
        _renderer.Section = section.Enabled ? (section.CutPlane, section.Caps) : null;
        if (section.Enabled) _sectionRange = SectionRange(section);
        var sk = Wb.Session.ActiveSketch;
        if (sk != null && Wb.Session.State.Sketches.TryGetValue(sk.Id, out var ev)) _renderer.GridFrame = ev.Frame;
        else _renderer.GridFrame = Frame3d.XY;
        // The target is sized in framebuffer pixels (logical size × UI scale) so the image is not resampled when
        // drawn.
        _renderer.Render(Camera, (int)(_rect.W * scale), (int)(_rect.H * scale), _cutTools.Count == 0 ? _bodies : _bodies.Concat(_cutTools).ToList(), _guides, T);
        // Uploaded meshes still in use: every drawn mesh, and the separate pick mesh of a body in a feature dialog.
        _renderer.Prune(_bodies.Select(b => b.Key).Concat(_bodies.Where(b => b.InputMesh != null).Select(b => b.PickKey)).Concat(_cutTools.Select(b => b.Key)));
        // The first time there are bodies, fit them into view without an animation.
        if (_firstFit && _bodies.Count > 0)
        {
            _firstFit = false; _lookFrom = null; FitAll(animate: false);
            if (_lookZoom > 1) ZoomToSolids(_lookZoom);
            _lookZoom = 1;
        }
        // Quick bounds from the mesh-local boxes (placements ignored): only used to size the guides.
        var box = Box3d.Empty; foreach (var b in _bodies) box.Add(b.Mesh.Bounds());
        _quickBounds = box.IsEmpty ? 100 : box.Diagonal;
        _dirty = false;
    }

    public override void Draw(Rect r)
    {
        _rect = r;
        var s = Wb.Session;
        Camera.Viewport = r;
        // The 3D image is drawn with v flipped (v = 1 at the top): GL textures start at the bottom-left, the UI at the
        // top-left. Before the first render there is only the background gradient.
        if (_renderer?.ColorTexture is > 0 and var tex) P.Image(tex, r, 0, 1, 1, 0, Col.White);
        else P.GradientRect(r, T.ViewTop, T.ViewBottom);
        P.PushClip(r);

        // Sketch overlays.
        _selView ??= new SelectionView(s.Selection);
        _selView.Hover = _hover;
        // Profiles of inactive sketches are shown while no feature is being edited, or when the command's pick filter
        // takes profiles.
        _selView.ProfilesPickable = Wb.PickFilter?.Contains(SelKind.Profile) == true || s.ActiveEdit == null;
        _selView.PointsPickable = Wb.PickFilter?.Contains(SelKind.SketchPoint) == true;
        var active = s.ActiveSketch;
        if (active != null && _statusSketch != active.Id) RefreshSketchStatus();
        foreach (var (id, sk) in s.State.Sketches)
        {
            if (s.Doc.HiddenItems.Contains(id) && id != active?.Id) continue;
            var isActive = id == active?.Id;
            var model = isActive ? active!.Model : sk.Model;
            var regions = isActive ? LiveRegions(active!) : sk.Regions;
            _sketchOverlay.Draw(P, T, Camera, new SketchDrawState
            {
                SketchId = id, Frame = sk.Frame, Model = model, Regions = regions, IsActive = isActive,
                FullyConstrained = isActive ? _sketchStatus : new HashSet<int>(), LengthUnit = s.Doc.DisplayLengthUnit,
                ShowProfiles = (s.Doc.FindFeature<SketchFeature>(id)?.ShowProfiles ?? true),
                ShowConstraints = (s.Doc.FindFeature<SketchFeature>(id)?.ShowConstraints ?? true),
            }, _selView);
        }
        if (active != null && s.State.Sketches.TryGetValue(active.Id, out var aev))
            // Tool previews are drawn in sketch coordinates, mapped to the screen through the sketch frame (sketch →
            // world) and the camera (world → screen).
            _tools?.Draw(P, T, q => Camera.Project(aev.Frame.PointAt(q)).Screen, Ui);

        DrawAssemblyOverlays(r);
        DrawMarkers();
        DrawLegends(r);
        DrawMarkerHandles();
        DrawRouteHandles();
        DrawMoveGizmo();
        // Input after the overlays (so their hit shapes are current) and before the ViewCube and bars.
        HandleInput(r);

        // ViewCube and navigation bar. What the corner shows is a preference (a car by default, Santa's sleigh at
        // Christmas until a shape is chosen; Box is the cube alone).
        _cube.Shape = ViewCubeShapes.Shown(Wb.Prefs.ViewCube, Wb.Prefs.ViewCubeChosen); _cube.BoxOnHover = Wb.Prefs.ViewCubeBoxOnHover;
        var cube = _cube.Draw(Ui, Camera, r);
        // The cube that comes up round a shape under the pointer fades in and out: keep drawing until it is done.
        if (_cube.Animating) Wb.RequestRedraw();
        // ViewCube results: a clicked zone or arrow animates to the new orientation, a cube drag orbits about the
        // target.
        if (cube.EyeDir is { } d) Camera.AnimateTo(ViewCube.RotationFor(d), Camera.Target, Camera.Distance);
        if (cube.Rotation is { } rot) Camera.AnimateTo(rot, Camera.Target, Camera.Distance);
        if (cube.Orbit is { } cd) { Camera.Orbit(cd.X, cd.Y); Wb.RequestRedraw(); }
        if (cube.Home) { Home(); FitAll(); }
        // Explode and joint motion use the animation bar too (glTF animations draw it below); the explode tool's panel.
        _assembledBar = false;
        AnimationBarVisible = active == null && (_poseSources.Count > 0 || AssemblyPlayerAvailable());
        if (_poseSources.Count == 0 && active == null && AssemblyPlayerAvailable()) DrawAnimationBar(r);
        DrawExplodePanel(r);
        DrawNavBar(r);
        if (_poseSources.Count > 0 && active == null) DrawAnimationBar(r);
        if (Presentation.Assembled != _assembledBar) { Presentation.Assembled = _assembledBar; Presentation.Touch(); _dirty = true; Wb.RequestRedraw(); }
        if (s.Doc.Section.Enabled) DrawSectionBar(r);
        if (active != null) DrawSketchPalette(r);
        DrawSelectionHint(r);
        DrawMeasure(r);
        P.PopClip();
    }

    // ---------------- the distance between two selected things ----------------

    private (EvalState State, SelItem A, SelItem B)? _measuredFor;
    private Measurement? _measured;

    /// <summary>
    /// With one edge or sketch curve selected, its length is written in the view's bottom right corner (a round one's
    /// diameter as well; <see cref="Measuring.DescribeOne"/>). While exactly two things are selected (bodies, faces,
    /// edges, sketch points and curves, planes, axes, in any pairing), the shortest distance between them is written there, as plain text with
    /// nothing behind it, and the nearest point of each is marked with the line between the two. It is worked out when
    /// the selection or the model changes, not every frame. Not while a command's dialog is open, where what is
    /// selected is the command's input.
    /// </summary>
    private void DrawMeasure(Rect r)
    {
        var s = Wb.Session;
        var items = s.Selection.Items;
        // One edge or sketch curve selected: its length (and a round one's diameter) in the same corner.
        if (items.Count == 1 && Wb.Dialog.Session == null && Measuring.DescribeOne(s, items[0], s.Doc.DisplayLengthUnit) is { } one)
        {
            _measuredFor = null; _measured = null;
            var oneSize = P.MeasureText(one, FontSize.Normal);
            P.Text(one, r.Right - 16 - oneSize.X, r.Bottom - 14 - oneSize.Y, T.Text, FontSize.Normal);
            return;
        }
        if (items.Count != 2 || Wb.Dialog.Session != null || !Measuring.CanMeasure(items[0]) || !Measuring.CanMeasure(items[1]))
        {
            _measuredFor = null; _measured = null;
            return;
        }
        // (A sketch that is being drawn changes under the same selection without the model being recomputed.)
        bool drawing = s.ActiveSketchId != null && (items[0].Key == s.ActiveSketchId || items[1].Key == s.ActiveSketchId);
        if (drawing || _measuredFor is not { } had || !ReferenceEquals(had.State, s.State) || had.A != items[0] || had.B != items[1])
        {
            _measuredFor = (s.State, items[0], items[1]);
            try { _measured = Measuring.Between(s, items[0], items[1]); }
            catch (Exception) { _measured = null; }
        }
        if (_measured is not { } m) return;
        var a = Camera.Project(m.A); var b = Camera.Project(m.B);
        if (a.Visible && b.Visible)
        {
            if (m.Distance > 0) P.Line(a.Screen, b.Screen, 1.5f, T.Accent);
            P.FillCircle(a.Screen, 3.5f, T.Accent);
            P.FillCircle(b.Screen, 3.5f, T.Accent);
        }
        var text = Measuring.Describe(m, s.Doc.DisplayLengthUnit);
        var size = P.MeasureText(text, FontSize.Normal);
        P.Text(text, r.Right - 16 - size.X, r.Bottom - 14 - size.Y, T.Text, FontSize.Normal);
    }

    // ---------------- model snaps while sketching ----------------

    private readonly record struct EdgeSnapPoint(Vec2d Pos, double Depth, ModelSnapKind Kind, string BodyKey, int Edge, TopoRef Topo, Vec2d[] Outline);
    private (EvalState State, string Sketch, Frame3d Frame, List<EdgeSnapPoint> Points)? _edgeSnaps;

    /// <summary>
    /// The visible bodies' edge ends, midpoints (straight edges and arcs) and circle centres nearest a sketch point, as
    /// seen on the sketch plane. Where several coincide on the plane (a box's top and bottom corners seen from above),
    /// the one nearest the plane wins.
    /// </summary>
    private ModelSnap? ModelSnapAt(Vec2d p, double tol)
    {
        var s = Wb.Session; var sk = s.ActiveSketch;
        if (sk == null || !s.State.Sketches.TryGetValue(sk.Id, out var ev)) return null;
        // The candidate points are cached per evaluation state, sketch and sketch plane.
        if (_edgeSnaps is not { } c || !ReferenceEquals(c.State, s.State) || c.Sketch != sk.Id || !c.Frame.Equals(ev.Frame))
        {
            c = (s.State, sk.Id, ev.Frame, EdgeSnapPoints(ev.Frame));
            _edgeSnaps = c;
        }
        // Nearest within the tolerance; among points at the same distance (coincident on the plane) the one nearest
        // the plane wins.
        EdgeSnapPoint? best = null; double bestD = tol;
        foreach (var e in c.Points)
        {
            var d = Vec2d.Distance(e.Pos, p);
            if (d > bestD + 1e-9) continue;
            if (best is { } b && Math.Abs(d - bestD) <= 1e-9 && e.Depth >= b.Depth) continue;
            best = e; bestD = Math.Min(bestD, d);
        }
        return best is { } r ? new ModelSnap(r.Pos, r.Kind, r.BodyKey, r.Edge, r.Topo, r.Outline) : null;
    }

    /// <summary>
    /// Every model snap candidate for a sketch plane: edge ends, midpoints and flat circle centres of the visible
    /// bodies, in sketch coordinates, each with its edge's smallest distance from the plane (Depth) and outline (for
    /// display).
    /// </summary>
    private List<EdgeSnapPoint> EdgeSnapPoints(Frame3d frame)
    {
        var s = Wb.Session; var doc = s.Doc;
        var ctx = new EvalContext(s.Kernel, doc, s.State, new RemoveFeature(), s.Result?.Parameters ?? ParameterTable.Build(doc), s.Evaluator.Tessellation);
        var list = new List<EdgeSnapPoint>();
        foreach (var b in s.State.Bodies)
        {
            if (!ExportOp.BodyIsVisible(doc, b)) continue;
            ShapeMesh mesh;
            try { mesh = ctx.MeshOf(b); }
            catch (Kernel.KernelException) { continue; }
            var w = ctx.ComponentToWorld(b.ComponentId);
            for (int i = 0; i < mesh.Edges.Count; i++)
            {
                var e = mesh.Edges[i];
                if (e.IsSeam || e.Points.Count < 2) continue;
                // Edge polyline in the sketch frame: X, Y on the plane, Z = distance from it (body-local → world →
                // sketch).
                var local = e.Points.Select(q => frame.ToLocal3(w.TransformPoint(q))).ToList();
                var pts = local.Select(q => new Vec2d(q.X, q.Y)).ToArray();
                double len = 0; for (int k = 1; k < pts.Length; k++) len += Vec2d.Distance(pts[k - 1], pts[k]);
                if (len < 1e-6) continue; // seen end-on from the sketch plane
                var topo = TopoRef.Edge(mesh, i);
                double depth = local.Min(q => Math.Abs(q.Z));
                void Add(Vec3d world, ModelSnapKind kind)
                {
                    var l = frame.ToLocal(world);
                    list.Add(new EdgeSnapPoint(l, depth, kind, b.Key, i, topo, pts));
                }
                bool closed = pts[0].ApproxEquals(pts[^1], 1e-9);
                // A circle or arc whose axis is parallel to the sketch normal looks round on the plane: its centre is
                // a snap point. Closed edges (full circles) have no ends or midpoint.
                bool flatCircle = e.Kind == CurveKind.Circle && Math.Abs(Math.Abs(Vec3d.Dot(w.TransformVector(e.Direction).Normalized(), frame.ZDir)) - 1) < 1e-6;
                if (flatCircle) Add(w.TransformPoint(e.Origin), ModelSnapKind.Center);
                if (closed) continue;
                Add(w.TransformPoint(e.Points[0]), ModelSnapKind.End);
                Add(w.TransformPoint(e.Points[^1]), ModelSnapKind.End);
                if (e.Kind == CurveKind.Line || e.Points.Count == 2 || flatCircle) Add(w.TransformPoint(e.Midpoint()), ModelSnapKind.Mid);
            }
        }
        return list;
    }

    private readonly Dictionary<string, (string Json, List<Region2d> Regions)> _liveRegions = new();

    private IReadOnlyList<Region2d> LiveRegions(SketchFeature sk)
    {
        // Regions of the live (being edited) model; recomputed only when the model changes.
        var json = sk.Model.ToJson();
        if (_liveRegions.TryGetValue(sk.Id, out var c) && c.Json == json) return c.Regions;
        List<Region2d> regions;
        try { regions = sk.Model.FindRegions(); } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { regions = new(); }
        _liveRegions[sk.Id] = (json, regions);
        return regions;
    }

    // ---------------- input ----------------

    private void HandleInput(Rect r)
    {
        var inp = Ui.In;
        var s = Wb.Session;
        bool over = Ui.IsMouseOver(r) && !inp.MouseConsumed;
        PointerOn = !over ? PointerPlace.Elsewhere : _navTool != NavTool.None ? PointerPlace.Handle : PointerPlace.View;
        var mouse = inp.Mouse;
        var nav = Wb.Prefs.Navigation;
        var active = s.ActiveSketch;
        SketchEval? sev = active != null && s.State.Sketches.TryGetValue(active.Id, out var se) ? se : null;
        Vec2d? sketchPt = null;
        // The cursor on the active sketch plane, in sketch coordinates: where the view ray through the mouse meets the
        // plane.
        if (sev != null && sev.Frame.Plane.Intersect(Camera.RayAt(mouse), out var t) )
            sketchPt = sev.Frame.ToLocal(Camera.RayAt(mouse).At(t));

        // ---- navigation ----
        bool orbitBtn, panBtn;
        // Mouse buttons: 0 left, 1 right, 2 middle. Fusion: middle drag pans, Shift + middle orbits; Blender: the
        // reverse.
        if (nav == NavigationStyle.Fusion) { orbitBtn = inp.Down[2] && inp.Shift; panBtn = inp.Down[2] && !inp.Shift; }
        else { orbitBtn = inp.Down[2] && !inp.Shift; panBtn = inp.Down[2] && inp.Shift; }
        if (_navTool != NavTool.None)
        {
            // Left button drives the navigation tool; right-click leaves it (no context menu).
            orbitBtn |= _navTool == NavTool.Orbit && inp.Down[0];
            panBtn |= _navTool == NavTool.Pan && inp.Down[0];
            if (over && inp.Pressed[0]) { _navigating = true; _navButton = 0; _navAnchor = mouse; _orbitPivot = PivotAt(mouse); }
            if (over && inp.Pressed[1]) { _navTool = NavTool.None; inp.MouseConsumed = true; Wb.RequestRedraw(); }
        }
        // The orbit pivot is fixed at the press: the model point under the cursor, or none (turn about the target).
        if (over && inp.Pressed[2]) { _navigating = true; _navButton = 2; _orbitPivot = PivotAt(mouse); }
        // Right button: dragging orbits about the point under the cursor; a click without moving is a right-click.
        bool rightClick = false;
        if (over && inp.Pressed[1] && !inp.MouseConsumed && _navTool == NavTool.None && !_navigating) { _rightArmed = true; _rightPress = mouse; }
        if (_rightArmed)
        {
            if (!inp.Down[1]) { _rightArmed = false; rightClick = true; }
            else if ((mouse - _rightPress).Length > 4) { _rightArmed = false; _navigating = true; _navButton = 1; _orbitPivot = PivotAt(_rightPress); }
        }
        orbitBtn |= _navButton == 1 && inp.Down[1];
        if (_navigating)
        {
            if (!inp.Down[_navButton]) _navigating = false;
            else
            {
                bool zoom = _navButton == 0 && _navTool == NavTool.Zoom;
                // Motion that arrived in the frame of the press happened before it: not part of the drag.
                var d = inp.Pressed[_navButton] ? new Vec2f(0, 0) : inp.MouseDelta;
                // Zoom tool: each pixel dragged down scales the distance by 1.006 (zooms out), about the press point.
                if (zoom) { if (d.Y != 0) Camera.ZoomAt(Math.Pow(1.006, d.Y), _navAnchor); }
                else if (orbitBtn) Camera.Orbit(d.X, d.Y, OrbitPivot());
                else if (panBtn) Camera.Pan(d.X, d.Y);
                Wb.Platform.SetCursor(zoom ? UiCursor.ResizeV : orbitBtn ? UiCursor.Move : UiCursor.Hand);
                inp.MouseConsumed = true;
                Wb.RequestRedraw();
            }
        }
        if (over && inp.WheelY != 0)
        {
            // Each wheel step scales the distance by 0.85 (positive steps zoom in), keeping the point under the cursor
            // fixed.
            Camera.ZoomAt(Math.Pow(0.85, inp.WheelY), mouse);
            inp.WheelY = 0;
            Wb.RequestRedraw();
        }
        if (_navigating) return;
        if (_navTool != NavTool.None)
        {
            Wb.Hint = $"{_navTool}: drag with the left mouse button · Esc or right-click to finish";
            if (over) Wb.Platform.SetCursor(_navTool == NavTool.Zoom ? UiCursor.ResizeV : _navTool == NavTool.Orbit ? UiCursor.Move : UiCursor.Hand);
            if (_hover != null) { _hover = null; _dirty = true; }
            return;
        }
        // Not navigating: the remaining stages get the mouse in priority order; one that takes it clears the hover.
        // Move/Copy handles.
        if (HandleMoveGizmo(over, mouse)) { PointerOn = PointerPlace.Handle; if (_hover != null) { _hover = null; _dirty = true; } return; }
        // The points of a Route Pipe whose dialog is open, and the picked one's handles.
        if (HandleRouteHandles(over, mouse)) { PointerOn = PointerPlace.Handle; if (_hover != null) { _hover = null; _dirty = true; } return; }
        // The X/Y/Z handles on the selected ball of an add-on workspace (a placed probe).
        if (HandleMarkerHandles(over, mouse)) { PointerOn = PointerPlace.Handle; if (_hover != null) { _hover = null; _dirty = true; } return; }
        // Joint drag handles and the explode tool's arrow.
        if (active == null && HandleAssemblyInput(over, mouse)) { PointerOn = PointerPlace.Handle; if (_hover != null) { _hover = null; _dirty = true; } return; }

        // ---- sketch tools ----
        // (A pick command running in a sketch — Project — takes the clicks instead of the sketch tools.)
        if (active != null && _tools != null && sketchPt is { } sp && s.ActiveModal is not IModalPickOperator)
        {
            // The tools get the cursor in sketch coordinates and the world size of one pixel there (pick and snap
            // tolerances).
            var px = Camera.PixelSize(sev!.Frame.PointAt(sp));
            if (over || inp.Down[0]) _tools.OnMove(sp, px);
            if (over && inp.Pressed[0] && !_tools.HasPrompt)
            {
                var consumed = _tools.OnPress(sp, inp.DoubleClick, inp.Mods);
                if (consumed) { inp.MouseConsumed = true; Wb.RequestRedraw(); }
                if (consumed && _tools.Tool == SketchTool.Select) return;
                if (consumed && _tools.Tool != SketchTool.Select) return;
            }
            if (inp.Released[0]) _tools.OnRelease(sp);
            if (rightClick && _tools.Tool != SketchTool.Select) { _tools.Cancel(); inp.MouseConsumed = true; return; }
            Wb.Hint = _tools.Hint;
            if (_tools.Tool != SketchTool.Select || _tools.BoxSelectRect != null)
            {
                Wb.RequestRedraw();
                if (_tools.Tool != SketchTool.Select) { if (!_tools.PromptHot) Wb.Platform.SetCursor(UiCursor.Crosshair); return; }
            }
            // A dimension's value label can be dragged.
            if ((_tools.DraggingLabel || (over && _tools.Hover.Kind == HitKind.Constraint)) && !_tools.PromptHot) Wb.Platform.SetCursor(UiCursor.Move);
            if (_tools.Hover.Kind != HitKind.None) { _hover = null; Wb.RequestRedraw(); return; }
        }
        else Wb.Hint = s.ActiveModal is IModalPickOperator mp ? mp.Prompt : s.ActiveModal is IModalPointOperator pp ? pp.Prompt : s.ActiveEdit != null ? "Pick inputs in the viewport · Enter = OK · Esc = Cancel" : null;

        if (over && s.ActiveModal is IModalPointOperator) Wb.Platform.SetCursor(UiCursor.Crosshair);

        // ---- pre-selection & selection ----
        // Hover picking only when the mouse moved half a pixel or the scene changed: a GPU pick may re-render the ID
        // buffer.
        if (over && (!_lastPickPos.Valid || (mouse - _lastPickPos.Pos).Length > 0.5f || _dirty))
        {
            _lastPickPos = (mouse, true);
            var h = PickAt(mouse);
            if (!Equals(h, _hover)) { _hover = h; _dirty = true; Wb.RequestRedraw(); }
        }
        else if (!over && _hover != null) { _hover = null; _dirty = true; }

        if (over && inp.Pressed[0])
        {
            _pressPos = mouse; _pressedHere = true;
            // A press on a ball that can be dragged (a placed probe) may be the start of dragging it.
            _dragMarker = s.ActiveEdit == null && s.ActiveModal == null && _navTool == NavTool.None && MarkerAt(mouse) is { DragOp: not null } grabbed ? grabbed : null;
        }
        if (_dragMarker != null && _pressedHere && inp.Down[0] && (mouse - _pressPos).Length >= 5)
        {
            // Being dragged: the ball is drawn under the cursor (DrawMarkers) until it is let go.
            _draggingMarker = true;
            Wb.Platform.SetCursor(UiCursor.Move);
            Wb.RequestRedraw();
        }
        if (_pressedHere && inp.Released[0])
        {
            _pressedHere = false;
            if (_draggingMarker && _dragMarker is { DragOp: { } dragOp } dragged)
            {
                // Let go: the ball's own command puts it where this line of sight says (one undo step).
                var ray = Camera.RayAt(mouse);
                var args = dragged.ClickArgs?.ToDictionary(kv => kv.Key, kv => kv.Value) ?? new Dictionary<string, object?>();
                args["ox"] = ray.Origin.X; args["oy"] = ray.Origin.Y; args["oz"] = ray.Origin.Z;
                args["dx"] = ray.Direction.X; args["dy"] = ray.Direction.Y; args["dz"] = ray.Direction.Z;
                Wb.Post(() => Wb.Call(dragOp, args));
                inp.MouseConsumed = true;
            }
            // Press and release within 5 px: a click. A longer drag of anything else selects nothing here.
            else if ((mouse - _pressPos).Length < 5)
            {
                // A command waiting for places in the view (Place Reading) gets the click as the ray under the cursor.
                if (s.ActiveModal is IModalPointOperator)
                {
                    s.HandleModal(new OpEvent { Type = "mouse_down", Key = "LeftMouse", Ray = Camera.RayAt(mouse), Hover = _hover, Shift = (inp.Mods & Mods.Shift) != 0, Ctrl = (inp.Mods & Mods.Ctrl) != 0 });
                    Wb.RequestRedraw();
                }
                // A ball of the open add-on workspace (a reading): its own command, not a pick of what is behind it.
                else if (MarkerAt(mouse) is { ClickOp: { } markerOp } marker && s.ActiveEdit == null && s.ActiveModal == null)
                {
                    var args = marker.ClickArgs?.ToDictionary(kv => kv.Key, kv => kv.Value);
                    Wb.Post(() => Wb.Call(markerOp, args));
                }
                // A pick a dialog's own rows are waiting for (a Move's Align rows, its origin) goes to them.
                else if (Wb.RowPick is { } rowPick)
                {
                    var at = mouse;
                    if (_hover != null) rowPick(_hover, p => Camera.Project(p) is { Visible: true } on ? (on.Screen - at).Length : double.MaxValue);
                    Wb.RequestRedraw();
                }
                else ClickSelect(_hover, inp.Mods, inp.DoubleClick);
                inp.MouseConsumed = true;
            }
        }
        if (!inp.Down[0]) { _dragMarker = null; _draggingMarker = false; }
        if (rightClick && !inp.MouseConsumed)
        {
            Ui.OpenMenu("viewctx", mouse, ContextMenu());
            inp.MouseConsumed = true;
        }
    }

    private Vec3d? OrbitPivot() => _orbitPivot;

    // ---------------- balls of an add-on workspace (where readings were taken) ----------------

    /// <summary>The balls drawn this frame, with where and how large on screen (for the click test).</summary>
    private readonly List<(Core.Registry.ViewMarker Marker, Vec2f At, float Radius)> _markers = new();
    // The ball pressed on that can be dragged, and whether the press has become a drag.
    private Core.Registry.ViewMarker? _dragMarker;
    private bool _draggingMarker;

    /// <summary>
    /// Draws the balls the open add-on workspace asks for (<see cref="Core.Registry.ViewMarker"/>): each at its place
    /// in the model, over the scene, so one behind a wall is still seen. Its size is its radius in the model, but
    /// never under a few pixels, so a reading far off is still a ball and not a speck. A strong one (the reading that
    /// is selected) is drawn last, with a white rim, a highlight, and its label beside it.
    /// </summary>
    private void DrawMarkers()
    {
        _markers.Clear();
        if (Wb.Addon is not { } addon || Wb.Session.ActiveSketch != null) return;
        foreach (var m in Core.Registry.UiRegistry.ViewMarkers(addon.Key, Wb.Session))
        {
            // (One being moved by an X/Y/Z handle is drawn where it has been moved to.)
            var place = MarkerPlace(m);
            var (at, depth, visible) = Camera.Project(place);
            if (!visible || depth < -1 || depth > 1) continue;
            float px = (float)(m.Radius / Math.Max(1e-9, Camera.PixelSize(place)));
            _markers.Add((m, at, Math.Clamp(px, m.Strong ? 9 : 4, 70)));
        }
        foreach (var (m, where, radius) in _markers.OrderBy(x => x.Marker.Strong))
        {
            // The ball being dragged is drawn under the cursor, with a thin line back to where it stands.
            var at = where;
            if (_draggingMarker && _dragMarker != null && m.At == _dragMarker.At && m.Label == _dragMarker.Label)
            {
                at = Ui.In.Mouse;
                P.Line(where, at, 1, Col.White.WithAlpha(0.9f));
                P.StrokeCircle(where, radius, 1, Col.White.WithAlpha(0.9f));
            }
            var c = m.Color;
            var col = new Col((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255), (byte)(c.A * 255));
            if (m.Strong)
            {
                P.FillCircle(at, radius + 3, Col.White);
                P.FillCircle(at, radius, col);
                // The light on a ball: a paler patch up and to the left.
                P.FillCircle(at - new Vec2f(radius * 0.32f, radius * 0.34f), radius * 0.36f, Col.White.WithAlpha(0.55f));
                P.StrokeCircle(at, radius + 3, 1, col.WithAlpha(0.8f));
            }
            else
            {
                P.FillCircle(at, radius, col);
                P.StrokeCircle(at, radius, 1, Col.White.WithAlpha(0.9f));
            }
            if (m.Label is not { Length: > 0 } label) continue;
            // The ball that carries X/Y/Z handles gets its label with them, clear of the arrows (DrawMarkerHandles).
            if (m.Strong && m.MoveOp != null && MarkerHandlesAllowed) continue;
            var size = P.MeasureText(label, FontSize.Small);
            MarkerLabel(label, new Rect(MathF.Round(at.X + radius + 8), MathF.Round(at.Y - 10), size.X + 12, 20), col);
        }
    }

    /// <summary>
    /// The colour scales the open add-on workspace asks for (<see cref="Core.Registry.ViewLegend"/>), down the left of
    /// the view: a white card with the title, the bar (low at the bottom) and its values beside it.
    /// </summary>
    private void DrawLegends(Rect r)
    {
        if (Wb.Addon is not { } addon || Wb.Session.ActiveSketch != null) return;
        float x = r.X + 14, y = r.Y + 14;
        foreach (var lg in Core.Registry.UiRegistry.ViewLegends(addon.Key, Wb.Session))
        {
            if (lg.Colors.Count == 0) continue;
            float barH = Math.Clamp(r.H * 0.42f, 90, 260), barW = 14;
            float labelW = lg.Ticks.Count == 0 ? 0 : lg.Ticks.Max(t => P.MeasureText(t.Label, FontSize.Small).X);
            float titleW = P.MeasureText(lg.Title, FontSize.Small).X;
            var card = new Rect(x, y, Math.Max(titleW, barW + 8 + labelW) + 20, barH + 46);
            if (card.Bottom > r.Bottom - 8) break;
            P.FillRoundRect(card, 6, Col.White.WithAlpha(0.92f));
            P.StrokeRoundRect(card, 6, 1, Col.Hex("#D6D1C7"));
            var ink = Col.Hex("#2A2722");
            P.TextIn(lg.Title, new Rect(card.X + 10, card.Y + 6, card.W - 20, 18), ink, HAlign.Left, FontSize.Small);
            var bar = new Rect(card.X + 10, card.Y + 32, barW, barH);
            // The bar: one band per colour, low at the bottom.
            int n = lg.Colors.Count;
            for (int i = 0; i < n; i++)
            {
                // (The colours are linear, as the pictures' are; the screen wants sRGB.)
                var (cr, cg, cb, _) = lg.Colors[i].ToSrgb8();
                float y1 = bar.Bottom - bar.H * (i + 1) / n, y0 = bar.Bottom - bar.H * i / n;
                P.FillRect(Rect.FromLTRB(bar.X, MathF.Floor(y1), bar.Right, MathF.Ceiling(y0)), new Col(cr, cg, cb, 255));
            }
            P.StrokeRect(bar, 1, Col.Hex("#8C867A"));
            foreach (var (at, label) in lg.Ticks)
            {
                float ty = bar.Bottom - bar.H * (float)Math.Clamp(at, 0, 1);
                P.FillRect(new Rect(bar.Right, MathF.Round(ty), 4, 1), Col.Hex("#8C867A"));
                P.TextIn(label, new Rect(bar.Right + 7, MathF.Round(ty) - 9, labelW + 4, 18), ink, HAlign.Left, FontSize.Small);
            }
            y = card.Bottom + 10;
        }
    }

    /// <summary>A ball's label: a small white chip with the ball's colour round it.</summary>
    private void MarkerLabel(string label, Rect chip, Col col)
    {
        P.FillRoundRect(chip, 4, Col.White.WithAlpha(0.94f));
        P.StrokeRoundRect(chip, 4, 1, col);
        P.TextIn(label, chip, Col.Hex("#2A2722"), HAlign.Center, FontSize.Small);
    }

    /// <summary>The ball under a screen point (the nearest centre within its radius and three pixels), or null.</summary>
    private Core.Registry.ViewMarker? MarkerAt(Vec2f mouse)
    {
        Core.Registry.ViewMarker? best = null; float bestD = float.MaxValue;
        foreach (var (m, at, radius) in _markers)
        {
            float d = (mouse - at).Length;
            if (d <= radius + 3 && d < bestD) { best = m; bestD = d; }
        }
        return best;
    }

    /// <summary>
    /// The visible model point under a screen position (nearest ray hit on the displayed bodies), or null over empty
    /// space, where orbiting turns about the view centre. Orbiting about the point the user grabbed keeps it in place,
    /// as in Fusion.
    /// </summary>
    private Vec3d? PivotAt(Vec2f screen)
    {
        // Brute force: every triangle of every displayed body that is at least half opaque, in world coordinates. Hits
        // on the removed side of an active section do not count.
        var ray = Camera.RayAt(screen);
        double best = double.MaxValue;
        foreach (var b in _bodies)
        {
            if (b.Opacity < 0.5f) continue;
            var m = b.Mesh;
            var bounds = m.Bounds();
            if (bounds.IsEmpty) continue;
            var pos = m.Positions; var idx = m.Indices;
            for (int t = 0; t + 2 < idx.Count; t += 3)
            {
                var p0 = b.World.TransformPoint(pos[idx[t]]); var p1 = b.World.TransformPoint(pos[idx[t + 1]]); var p2 = b.World.TransformPoint(pos[idx[t + 2]]);
                if (RayTriangle(ray, p0, p1, p2, out var d) && d < best && (_renderer?.Section is not { } sec || sec.Plane.SignedDistance(ray.At(d)) <= 0)) best = d;
            }
        }
        return best < double.MaxValue ? ray.At(best) : null;
    }

    /// <summary>
    /// Möller–Trumbore ray/triangle test: true when the ray hits triangle abc in front of its origin, with
    /// <paramref name="t"/> the distance along the (unit) ray direction.
    /// </summary>
    private static bool RayTriangle(Ray3d ray, Vec3d a, Vec3d b, Vec3d c, out double t)
    {
        t = 0;
        var e1 = b - a; var e2 = c - a;
        var pv = Vec3d.Cross(ray.Direction, e2);
        var det = Vec3d.Dot(e1, pv);
        // det ≈ 0: the ray runs parallel to the triangle's plane.
        if (Math.Abs(det) < 1e-14) return false;
        var inv = 1 / det;
        var tv = ray.Origin - a;
        // u and v are the hit's barycentric coordinates; outside 0..1 (or u + v > 1) the ray passes beside the
        // triangle.
        var u = Vec3d.Dot(tv, pv) * inv;
        if (u < 0 || u > 1) return false;
        var qv = Vec3d.Cross(tv, e1);
        var v = Vec3d.Dot(ray.Direction, qv) * inv;
        if (v < 0 || u + v > 1) return false;
        t = Vec3d.Dot(e2, qv) * inv;
        return t > 0;
    }

    /// <summary>
    /// What is under a screen point: sketch curves, points, texts or profiles (tested on each sketch plane) when the
    /// context wants them, otherwise bodies, faces, edges and guides from the GPU ID buffer.
    /// </summary>
    private SelItem? PickAt(Vec2f mouse)
    {
        var s = Wb.Session;
        var filter = Wb.PickFilter;
        // Sketch profiles (2D test) when allowed.
        bool wantProfiles = filter == null ? s.ActiveSketch == null : filter.Contains(SelKind.Profile);
        bool wantSketchCurves = filter?.Contains(SelKind.SketchCurve) == true || filter?.Contains(SelKind.SketchPoint) == true;
        var ray = Camera.RayAt(mouse);
        if (wantSketchCurves || wantProfiles)
        {
            SelItem? best = null; double bestT = double.MaxValue;
            foreach (var (id, sk) in s.State.Sketches)
            {
                if (s.Doc.HiddenItems.Contains(id) && s.ActiveEdit == null) continue;
                if (!sk.Frame.Plane.Intersect(ray, out var t) || t < 0) continue;
                var p2 = sk.Frame.ToLocal(ray.At(t));
                if (wantSketchCurves)
                {
                    // Tolerances are 8 px for curves and points and 6 px for text, converted to sketch units at the
                    // hit point. Of several sketches, the one whose plane the ray meets first wins.
                    var hit = sk.Model.HitTest(p2, Camera.PixelSize(ray.At(t)) * 8);
                    if (hit.Kind == HitKind.Curve && filter!.Contains(SelKind.SketchCurve)) { if (t < bestT) { bestT = t; best = new SelItem(SelKind.SketchCurve, id, hit.Id); } continue; }
                    if (hit.Kind == HitKind.Point && filter!.Contains(SelKind.SketchPoint)) { if (t < bestT) { bestT = t; best = new SelItem(SelKind.SketchPoint, id, hit.Id); } continue; }
                }
                if (wantProfiles && TextPicking.TextAt(sk.Model, p2, Camera.PixelSize(ray.At(t)) * 6) is int textId && textId >= 0)
                {
                    // Clicking a letter takes the whole text (Fusion): one profile reference that survives text edits.
                    if (t <= bestT + 1e-6)
                    {
                        bestT = t;
                        best = new SelItem(SelKind.Profile, id, ProfileRef.TextIndexBase + textId, Profile: EvalContext.MakeTextProfileRef(id, sk.Model, textId));
                    }
                    continue;
                }
                if (wantProfiles)
                {
                    // Smallest containing region wins (islands over their surroundings).
                    int bestRegion = -1; double bestArea = double.MaxValue;
                    for (int i = 0; i < sk.Regions.Count; i++)
                        if (sk.Regions[i].Contains(p2)) { var a = sk.Regions[i].Area(0.05); if (a < bestArea) { bestArea = a; bestRegion = i; } }
                    if (bestRegion >= 0 && t <= bestT + 1e-6)
                    {
                        bestT = t;
                        best = new SelItem(SelKind.Profile, id, bestRegion, Profile: EvalContext.MakeProfileRef(id, sk.Regions, bestRegion));
                    }
                }
            }
            if (best != null && (filter == null || filter.Contains(best.Kind)))
            {
                // A profile only wins if no body face is in front of it.
                var faceHit = PickGpu(mouse, filter);
                if (faceHit == null || best.Kind != SelKind.Profile) return best;
                var b = PickState.Body(faceHit.Key);
                if (b != null && b.CachedMesh is { } mesh && mesh.Raycast(ray, out var ft, out _) && ft < bestT - 1e-6) return faceHit;
                return best;
            }
        }
        return PickGpu(mouse, filter);
    }

    /// <summary>
    /// The geometry that edges and faces are picked from and marked as selected on. Normally the design as it is.
    /// While a feature dialog is asking for edges or faces it is the design just before that feature
    /// (<see cref="CadSession.InputState"/>): the viewport goes on showing the preview of the result, but an edge
    /// being rounded exists only on the body before the round, and the preview's new edges are not valid inputs.
    /// Inputs that take whole bodies keep to what is shown (a body moved by the preview is clicked where it is seen).
    /// </summary>
    private EvalState PickState =>
        Wb.RowPick == null && Wb.PickFilter is { } f && (f.Contains(SelKind.Edge) || f.Contains(SelKind.Face)) ? Wb.Session.InputState : Wb.Session.State;

    /// <summary>
    /// The origin or construction plane, of the kinds a command takes, that a ray meets first within the square the
    /// plane is drawn as. For planes hidden behind a face that the command does not take (see PickGpu).
    /// </summary>
    private SelItem? PlaneUnder(Ray3d ray, HashSet<SelKind> filter)
    {
        SelItem? best = null; double bestT = double.MaxValue;
        foreach (var g in _guides)
        {
            if (g.IsAxis || !filter.Contains(g.Kind)) continue;
            if (!g.Frame.Plane.Intersect(ray, out var t) || t < 0 || t >= bestT) continue;
            var q = g.Frame.ToLocal(ray.At(t));
            if (Math.Abs(q.X) > g.Size || Math.Abs(q.Y) > g.Size) continue;
            bestT = t; best = new SelItem(g.Kind, g.Key);
        }
        return best;
    }

    /// <summary>
    /// Where something let go over the view at <paramref name="mouse"/> lands: on the ground (the XY plane) under the
    /// cursor, or, looking along the ground, at the depth of the view's target. Null when the cursor is not over the view.
    /// </summary>
    public Vec3d? DropPoint(Vec2f mouse)
    {
        if (_rect.IsEmpty || !_rect.Contains(mouse)) return null;
        var ray = Camera.RayAt(mouse);
        if (Math.Abs(ray.Direction.Z) > 1e-6)
        {
            var t = -ray.Origin.Z / ray.Direction.Z;
            if (t > 0 && t < 1e7) return ray.At(t);
        }
        return ray.At(Math.Max(0, Vec3d.Dot(Camera.Target - ray.Origin, ray.Direction)));
    }

    private SelItem? PickGpu(Vec2f mouse, HashSet<SelKind>? filter)
    {
        if (_renderer == null) return null;
        // Toolkit pixels (top-left origin) → ID-buffer pixels (framebuffer scale, bottom-left origin as in GL).
        int px = (int)((mouse.X - _rect.X) * _scale), py = (int)((_rect.Bottom - mouse.Y) * _scale);
        bool wantEdges = filter == null || filter.Contains(SelKind.Edge);
        bool wantFaces = filter == null || filter.Contains(SelKind.Face) || filter.Contains(SelKind.Body);
        // With a pick filter only some hits count: guides of a wanted kind, edges when edges or bodies are wanted,
        // faces when faces or bodies are wanted.
        bool Accept(PickResult r, GuideDraw? g) => filter == null || r.Kind switch
        {
            PickResult.Guide => g != null && filter.Contains(g.Kind),
            PickResult.Edge => wantEdges || filter.Contains(SelKind.Body),
            PickResult.Face => wantFaces,
            _ => true,
        };
        // Search 6 px around the cursor; edges are preferred when the command takes edges but not faces.
        var pick = _renderer.Pick(Camera, px, py, (int)(6 * _scale), preferEdges: filter?.Contains(SelKind.Edge) == true && !filter.Contains(SelKind.Face), out var bodyKey, out var guide, Accept);
        if (pick.IsNone) return null;
        var s = Wb.Session;
        if (pick.Kind == PickResult.Guide && guide != null)
        {
            if (filter != null && !filter.Contains(guide.Kind)) return null;
            return new SelItem(guide.Kind, guide.Key);
        }
        if (bodyKey == null) return null;
        // The mesh the ID buffer was drawn from: in a feature dialog, the body before the feature (InputState), so the
        // reference made below names an edge or face the feature can actually find among its inputs.
        var body = PickState.Body(bodyKey);
        if (body == null) return null;
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        if (filter != null && filter.Contains(SelKind.Body) && filter.Count == 1) return new SelItem(SelKind.Body, bodyKey);
        // A command that takes planes takes flat faces only, so a round face is not in its way: what is picked is
        // the plane behind it. (The origin planes of a dome lie inside the dome; without this none of them could
        // be clicked in the view, and each click answered "that face is not planar".)
        if (filter != null && (filter.Contains(SelKind.OriginPlane) || filter.Contains(SelKind.ConstructionPlane))
            && pick.Kind == PickResult.Face && pick.Element < mesh.Faces.Count && mesh.Faces[pick.Element].Kind != SurfaceKind.Plane)
            return PlaneUnder(Camera.RayAt(mouse), filter);
        // TopoRef keeps the edge's or face's index plus a position/direction hint, so a feature can re-find it after a
        // recompute renumbers the topology.
        if (pick.Kind == PickResult.Edge && wantEdges && pick.Element < mesh.Edges.Count)
            return new SelItem(SelKind.Edge, bodyKey, pick.Element, TopoRef.Edge(mesh, pick.Element));
        if (pick.Kind == PickResult.Face && pick.Element < mesh.Faces.Count)
        {
            if (filter == null || filter.Contains(SelKind.Face)) return new SelItem(SelKind.Face, bodyKey, pick.Element, TopoRef.Face(mesh, pick.Element));
            if (filter.Contains(SelKind.Body)) return new SelItem(SelKind.Body, bodyKey);
        }
        if (pick.Kind == PickResult.Edge && filter != null && filter.Contains(SelKind.Body)) return new SelItem(SelKind.Body, bodyKey);
        return null;
    }

    private void ClickSelect(SelItem? item, Mods mods, bool doubleClick)
    {
        var sel = Wb.Session.Selection;
        // A running modal operator (an interactive pick command) gets the click as an event instead of the selection
        // changing.
        if (Wb.Session.ActiveModal != null)
        {
            Wb.Session.HandleModal(new OpEvent { Type = "mouse_down", Key = "LeftMouse", Hover = item, Shift = (mods & Mods.Shift) != 0, Ctrl = (mods & Mods.Ctrl) != 0 });
            Wb.RequestRedraw();
            return;
        }
        // Shift or Ctrl toggles; while a feature dialog is open every click adds (inputs collect several items) and a
        // click on empty space keeps the selection.
        bool additive = (mods & (Mods.Shift | Mods.Ctrl)) != 0 || Wb.Dialog.Session != null;
        if (item == null) { if (!additive || Wb.Dialog.Session == null) sel.Clear(); return; }
        // Double-click a face selects its body; double-click an edge selects its tangent chain.
        if (doubleClick && item.Kind == SelKind.Face && Wb.PickFilter == null) item = new SelItem(SelKind.Body, item.Key);
        if (doubleClick && item.Kind == SelKind.Edge)
        {
            var b = PickState.Body(item.Key);
            if (b != null)
            {
                var mesh = b.Mesh(Wb.Session.Kernel, Wb.Session.Evaluator.Tessellation);
                foreach (var e in EdgeFeature.ExpandTangentChain(mesh, new List<int> { item.Index }))
                    sel.Add(new SelItem(SelKind.Edge, item.Key, e, TopoRef.Edge(mesh, e)));
                return;
            }
        }
        // A plane or axis input takes exactly one item: the click replaces it.
        if (Wb.Dialog.Session != null && Wb.Props.ActiveSelectionProp is { } prop &&
            prop.Meta.Subtype is Core.Rna.PropSubtype.PlaneSelection or Core.Rna.PropSubtype.AxisSelection)
        { sel.Set(item); return; }
        if (additive) sel.Toggle(item); else sel.Set(item);
    }

    internal IReadOnlyList<MenuEntry> ContextMenu()
    {
        var s = Wb.Session;
        var list = new List<MenuEntry>();
        if (s.LastCall != null) list.Add(new MenuEntry($"Repeat {Core.Ops.OperatorRegistry.Find(s.LastCall.IdName)?.Label}", () => Wb.Call("ed.repeat_last"), "repeat", "Shift+R"));
        list.Add(new MenuEntry("Undo", () => Wb.Call("ed.undo"), "undo", "Ctrl+Z", s.CanUndo));
        list.Add(MenuEntry.Separator);
        if (s.ActiveSketch != null)
        {
            list.Add(new MenuEntry("Finish Sketch", () => Wb.Call("sketch.finish"), "check"));
            list.Add(new MenuEntry("Line", () => SetSketchTool(SketchTool.Line), "line", "L"));
            list.Add(new MenuEntry("Rectangle", () => SetSketchTool(SketchTool.Rectangle), "rectangle", "R"));
            list.Add(new MenuEntry("Circle", () => SetSketchTool(SketchTool.Circle), "circle", "C"));
            list.Add(new MenuEntry("Dimension", () => SetSketchTool(SketchTool.Dimension), "dimension", "D"));
            list.Add(new MenuEntry("Trim", () => SetSketchTool(SketchTool.Trim), "trim", "T"));
            if (!s.Selection.IsEmpty) list.Add(new MenuEntry("Delete", () => Wb.Call("sketch.delete"), "delete", "Del"));
            return list;
        }
        list.Add(new MenuEntry("Create Sketch", () => Wb.Call("sketch.create", invoke: true), "sketch"));
        foreach (var op in new[] { "feature.press_pull", "feature.offset_face", "feature.extrude", "feature.fillet", "feature.chamfer", "feature.shell", "feature.hole" })
        {
            var info = Core.Ops.OperatorRegistry.Find(op);
            if (info != null) list.Add(new MenuEntry(info.Label, () => Wb.Call(op, invoke: true), info.Icon, Core.Registry.PlatformLimits.Shown(info.Shortcut), Wb.PollOk(op)));
        }
        list.Add(MenuEntry.Separator);
        var bodies = s.Selection.OfKind(SelKind.Body, SelKind.Face, SelKind.Edge).Select(i => i.Key).Distinct().ToList();
        if (bodies.Count > 0)
        {
            list.Add(new MenuEntry("Move/Copy", () => { s.Selection.Set(bodies.Select(b => new SelItem(SelKind.Body, b)).ToArray()); Wb.Call("feature.move", invoke: true); }, "move", "M"));
            // A body made into a component (several picked: one component of them all), and a flat pattern written out.
            if (Wb.ConvertToComponent(bodies) is { } convert) list.Add(convert);
            if (Wb.ExportFlatPatternOf(bodies) is { } flat) list.Add(flat);
            list.Add(new MenuEntry("Appearance…", () => Wb.ShowAppearance(), "appearance", "A"));
            // Faces: growing the selection to a whole run or to all faces alike, and taking face paint off.
            var faces = s.Selection.OfKind(SelKind.Face).Where(i => s.State.Body(i.Key) != null).ToList();
            if (faces.Count > 0)
            {
                list.Add(new MenuEntry("Select Smooth Run", () => Wb.Call("select.smooth_faces"), "select"));
                list.Add(new MenuEntry("Select Similar Faces", () => Wb.Call("select.similar_faces"), "select"));
                bool painted = faces.Any(i =>
                {
                    var b = s.State.Body(i.Key)!;
                    var p = FaceAppearance.For(s.Doc, b, b.Mesh(s.Kernel, s.Evaluator.Tessellation));
                    return p != null && p.FaceGroup.TryGetValue(i.Index, out var g) && p.Groups[g].User;
                });
                list.Add(new MenuEntry("Clear Face Appearance", () => Wb.Call("body.clear_face_appearance"), "appearance", null, painted));
            }
            list.Add(new MenuEntry("Show/Hide", () => Wb.Call("body.visibility", new() { ["bodies"] = bodies }), "eye", "V"));
            list.Add(new MenuEntry("Properties", () => { s.Selection.Set(bodies.Select(b => new SelItem(SelKind.Body, b)).ToArray()); Wb.Call("inspect.properties"); }, "inspect"));
            list.Add(new MenuEntry("Delete", () => Wb.Call("body.delete", new() { ["bodies"] = bodies }), "delete", "Del"));
        }
        list.Add(new MenuEntry("Find in Browser", () => Wb.Prefs.LeftEditor = SpaceType.Browser, "search"));
        list.Add(new MenuEntry("Fit", () => FitAll(), "fit", "F6"));
        return list;
    }

    /// <summary>
    /// Viewport keys in priority order: leaving a navigation tool, the explode tool, a pick command; in a sketch the
    /// tools and then the sketch shortcuts; then view keys (F6 fit, Home, Keypad 1/3/7 front/right/top and
    /// Keypad 5 orthographic as in Blender, Escape). Returns true when the key was used.
    /// </summary>
    public override bool HandleKey(KeyPress k)
    {
        var s = Wb.Session;
        if (_navTool != NavTool.None && k.Key == "Escape") { _navTool = NavTool.None; Wb.RequestRedraw(); return true; }
        if (_explodeTool && k.Key == "Escape" && s.ActiveModal == null) { ToggleExplodeTool(false); return true; }
        // A pick command (Project in a sketch) finishes on Enter or Esc before the sketch tools see the key.
        if (s.ActiveModal is IModalPickOperator or IModalPointOperator && k.Mods == Mods.None && k.Key is "Escape" or "Enter" or "KeypadEnter")
        { s.HandleModal(new OpEvent { Type = "key_down", Key = k.Key }); Wb.RequestRedraw(); return true; }
        if (s.ActiveSketch != null && _tools != null)
        {
            if (_tools.OnKey(k)) return true;
            if (k.Mods == Mods.None)
                switch (k.Key)
                {
                    case "L": SetSketchTool(SketchTool.Line); return true;
                    case "R": SetSketchTool(SketchTool.Rectangle); return true;
                    case "C": SetSketchTool(SketchTool.Circle); return true;
                    case "D": SetSketchTool(SketchTool.Dimension); return true;
                    case "T": SetSketchTool(SketchTool.Trim); return true;
                    case "P": Wb.Call("sketch.project", invoke: true); return true;
                    case "X": Wb.Call("sketch.toggle_construction"); return true;
                    case "Delete": case "Backspace": Wb.Call("sketch.delete"); return true;
                }
        }
        if (k.Mods == Mods.None)
            switch (k.Key)
            {
                case "F6": FitAll(); return true;
                case "Home": Home(); return true;
                case "Keypad1": SetView("front"); return true;
                case "Keypad3": SetView("right"); return true;
                case "Keypad7": SetView("top"); return true;
                case "Keypad5": Camera.Orthographic = !Camera.Orthographic; _dirty = true; return true;
                case "Escape" when s.ActiveModal != null: s.HandleModal(new OpEvent { Type = "key_down", Key = "Escape" }); return true;
                case "Escape" when s.ActiveSketch == null && Wb.Dialog.Session == null: s.Selection.Clear(); return true;
            }
        return false;
    }

    // ---------------- overlays ----------------

    /// <summary>Fusion's navigation bar, bottom centre: home, fit, orbit/pan/zoom tools, display mode, grid.</summary>
    private void DrawNavBar(Rect r)
    {
        var bar = new Rect(r.CenterX - 120, r.Bottom - 42, 240, 34);
        var prev = Ui.Layer; Ui.Layer = 40;
        Ui.Block(bar, 40);
        P.FillRoundRect(bar, 8, T.FloatingPanel);
        P.StrokeRoundRect(bar, 8, 1, T.PanelBorder);
        float x = bar.X + 6;
        void B(string icon, string tip, Action a, bool sel = false)
        {
            if (Ui.IconButton(new Rect(x, bar.Y + 3, 28, 28), icon, tip, sel, id: "nav:" + icon + tip)) a();
            x += 32;
        }
        B("home", "Home view", () => { Home(); FitAll(); });
        B("fit", "Fit all (F6)", () => FitAll());
        bool fusion = Wb.Prefs.Navigation == NavigationStyle.Fusion;
        B("orbit", "Orbit: drag with the left button (Esc to finish)\nAlso right-drag, " + (fusion ? "Shift + middle mouse" : "middle mouse") + " or drag the ViewCube", () => ToggleNav(NavTool.Orbit), _navTool == NavTool.Orbit);
        B("pan", "Pan: drag with the left button (Esc to finish)\nAlso " + (fusion ? "middle mouse" : "Shift + middle mouse"), () => ToggleNav(NavTool.Pan), _navTool == NavTool.Pan);
        B("zoom", "Zoom: drag up/down with the left button (Esc to finish)\nAlso the mouse wheel", () => ToggleNav(NavTool.Zoom), _navTool == NavTool.Zoom);
        B("display", "Display mode", () => Ui.OpenMenu("dispmode", new Vec2f(x - 32, bar.Y - 4 - 5 * 24), new[]
        {
            new MenuEntry("Shaded with Visible Edges", () => Mode = DisplayMode.ShadedWithEdges, Checked: Mode == DisplayMode.ShadedWithEdges),
            new MenuEntry("Shaded with Hidden Edges", () => Mode = DisplayMode.HiddenEdges, Checked: Mode == DisplayMode.HiddenEdges),
            new MenuEntry("Shaded", () => Mode = DisplayMode.Shaded, Checked: Mode == DisplayMode.Shaded),
            new MenuEntry("Wireframe", () => Mode = DisplayMode.Wireframe, Checked: Mode == DisplayMode.Wireframe),
            new MenuEntry("Orthographic", () => { Camera.Orthographic = !Camera.Orthographic; _dirty = true; }, Checked: Camera.Orthographic),
        }, 220));
        B("grid", "Toggle grid", () => { if (_renderer != null) { _renderer.ShowGrid = !_renderer.ShowGrid; _dirty = true; } }, _renderer?.ShowGrid ?? true);
        Ui.Layer = prev;
    }

    // ---------------- section analysis ----------------

    private (double Min, double Max) _sectionRange = (-50, 50);

    /// <summary>Offsets along the section's base normal that span the visible bodies.</summary>
    private (double Min, double Max) SectionRange(SectionSetting sec)
    {
        var n = sec.BaseNormal; var o = sec.BaseOrigin;
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (var b in _bodies)
        {
            var box = BoundsOf(b.Mesh);
            if (box.IsEmpty) continue;
            // The 8 corners of the body's local box (bit 0 = X max, bit 1 = Y max, bit 2 = Z max), placed in world and
            // projected onto the normal; 2% padding on the result.
            for (int i = 0; i < 8; i++)
            {
                var c = b.World.TransformPoint(new Vec3d((i & 1) != 0 ? box.Max.X : box.Min.X, (i & 2) != 0 ? box.Max.Y : box.Min.Y, (i & 4) != 0 ? box.Max.Z : box.Min.Z));
                double d = Vec3d.Dot(c - o, n);
                lo = Math.Min(lo, d); hi = Math.Max(hi, d);
            }
        }
        if (!double.IsFinite(lo)) return (-50, 50);
        double pad = Math.Max(1e-3, (hi - lo) * 0.02);
        return (lo - pad, hi + pad);
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShapeMesh, System.Runtime.CompilerServices.StrongBox<Box3d>> _bounds = new();
    private Box3d BoundsOf(ShapeMesh m) => _bounds.GetValue(m, x => new System.Runtime.CompilerServices.StrongBox<Box3d>(x.Bounds())).Value;

    /// <summary>Section analysis bar, top centre: cutting plane, offset slider, flip, caps and close.</summary>
    private void DrawSectionBar(Rect r)
    {
        var s = Wb.Session;
        var sec = s.Doc.Section;
        float w = Math.Min(600, r.W - 40);
        var bar = new Rect(r.CenterX - w / 2, r.Y + 12, w, 34);
        var prev = Ui.Layer; Ui.Layer = 40;
        Ui.Block(bar, 40);
        P.FillRoundRect(bar, 8, T.FloatingPanel);
        P.StrokeRoundRect(bar, 8, 1, T.PanelBorder);
        float x = bar.X + 10, y = bar.Y + 3;
        Icons.Draw(P, "section", new Rect(x, y + 5, 18, 18), T.IconColor);
        x += 24;
        var label = sec.Plane == "Custom" ? "Face/Plane" : sec.Plane + " plane";
        var drop = new Rect(x, y + 2, 112, 24);
        if (Ui.Button(drop, label, "chevron_down", tooltip: "Cutting plane", idOverride: "sec:plane"))
        {
            void Use(string plane) { Wb.Call("inspect.section", new() { ["plane"] = plane }); _dirty = true; }
            var items = new List<MenuEntry>
            {
                new("XY plane (cut along Z)", () => Use("XY"), Checked: sec.Plane == "XY"),
                new("XZ plane (cut along Y)", () => Use("XZ"), Checked: sec.Plane == "XZ"),
                new("YZ plane (cut along X)", () => Use("YZ"), Checked: sec.Plane == "YZ"),
                new("Selected face or plane", () => { Wb.Call("inspect.section", new()); _dirty = true; },
                    Enabled: s.Selection.Items.Any(i => i.Kind is SelKind.Face or SelKind.OriginPlane or SelKind.ConstructionPlane), Checked: sec.Plane == "Custom"),
            };
            Ui.OpenMenu("sec:menu", new Vec2f(drop.X, drop.Bottom + 4), items, 220);
        }
        x += 118;
        // Offset track.
        // The slider takes the width left after the fixed-size controls on its right (value, flip, caps, close).
        float right = bar.Right - 10 - 28 - 4 - 66 - 4 - 28 - 6 - 84;
        var track = new Rect(x + 6, y, Math.Max(40, right - x - 12), 28);
        var (lo, hi) = _sectionRange;
        if (sec.Offset < lo) lo = sec.Offset;
        if (sec.Offset > hi) hi = sec.Offset;
        double span = Math.Max(1e-9, hi - lo);
        var (hov, held, _) = Ui.Behavior(Ui.Id("sec:track"), track);
        float frac = (float)Math.Clamp((sec.Offset - lo) / span, 0, 1);
        var line = new Rect(track.X, track.CenterY - 2, track.W, 4);
        P.FillRoundRect(line, 2, T.FieldBorder);
        P.FillRoundRect(new Rect(line.X, line.Y, line.W * frac, line.H), 2, T.Accent);
        P.FillCircle(new Vec2f(track.X + track.W * frac, track.CenterY), hov || held ? 7 : 6, held ? T.Accent : Col.White);
        P.StrokeCircle(new Vec2f(track.X + track.W * frac, track.CenterY), hov || held ? 7 : 6, 1.5f, T.Accent);
        if (held)
        {
            // The track maps linearly onto the bodies' extent along the normal (widened to include an offset typed
            // outside it).
            double off = lo + Math.Clamp((Ui.In.Mouse.X - track.X) / track.W, 0, 1) * span;
            if (off != sec.Offset) { sec.Offset = off; _dirty = true; Wb.RequestRedraw(); }
        }
        x = track.Right + 6;
        // The offset is stored in mm and shown in inches when the document displays inches.
        P.TextIn(Wb.Session.Doc.DisplayLengthUnit == "in" ? $"{sec.Offset / 25.4:0.000} in" : $"{sec.Offset:0.00} mm", new Rect(x, y, 84, 28), T.TextDim, HAlign.Center, FontSize.Small);
        x += 84 + 6;
        if (Ui.IconButton(new Rect(x, y, 28, 28), "mirror", "Flip: keep the other side", sec.Flip, id: "sec:flip")) { sec.Flip = !sec.Flip; _dirty = true; }
        x += 32;
        bool caps = sec.Caps;
        if (Ui.Checkbox(new Rect(x, y + 4, 66, 20), "Caps", ref caps, "Fill the cut faces (hatched)")) { sec.Caps = caps; _dirty = true; }
        x += 70;
        if (Ui.IconButton(new Rect(x, y, 28, 28), "close", "Turn the section off", id: "sec:close")) { Wb.Call("inspect.section", new() { ["enabled"] = false }); _dirty = true; }
        Ui.Layer = prev;
    }

    // ---------------- animation player ----------------

    /// <summary>State of the glTF animation player: which import, animation and time are shown.</summary>
    private sealed class PosePlayer
    {
        public string FeatureId = "";
        public int Animation;
        public double Time;
        public bool Playing;
        /// <summary>The player's pose is shown instead of the pose stored in the import feature.</summary>
        public bool Live;
        public double LastTick = -1;
        public (Kernel.IPoseSource Source, int Animation, double Time, IReadOnlyList<ShapeMesh?> Meshes)? Cache;
    }

    private readonly PosePlayer _player = new();
    private List<(string FeatureId, string Name, Kernel.IPoseSource Source)> _poseSources = new();

    private List<(string FeatureId, string Name, Kernel.IPoseSource Source)> RefreshPoseSources()
    {
        var s = Wb.Session;
        var sources = new List<(string FeatureId, string Name, Kernel.IPoseSource Source)>();
        foreach (var b in s.State.Bodies)
            if (b.PoseSource is { Animations.Count: > 0 } ps && !sources.Any(x => ReferenceEquals(x.Source, ps)))
                sources.Add((b.CreatedBy, s.Doc.FindFeature(b.CreatedBy)?.Name ?? b.CreatedBy, ps));
        return _poseSources = sources;
    }

    /// <summary>
    /// Scripted control of the animation player: show <paramref name="animation"/> (name or number; null = keep) at
    /// <paramref name="time"/> s, optionally playing. Returns an error message, or null.
    /// </summary>
    public string? ShowPose(string? feature, string? animation, double? time, bool? play)
    {
        var sources = RefreshPoseSources();
        if (sources.Count > 0 && _playerKind != PlayerKind.Gltf) { StopAssemblyLive(); _playerKind = PlayerKind.Gltf; }
        if (sources.Count == 0) return "Nothing in the document is animated.";
        var entry = string.IsNullOrEmpty(feature) ? sources.FirstOrDefault(x => x.FeatureId == _player.FeatureId)
            : sources.FirstOrDefault(x => x.FeatureId == feature || string.Equals(x.Name, feature, StringComparison.OrdinalIgnoreCase));
        if (entry.Source == null) entry = string.IsNullOrEmpty(feature) ? sources[0] : default;
        if (entry.Source == null) return $"No animated import '{feature}'.";
        int anim = -1;
        if (!string.IsNullOrEmpty(animation))
        {
            for (int i = 0; i < entry.Source.Animations.Count && anim < 0; i++) if (entry.Source.Animations[i].Name == animation) anim = i;
            if (anim < 0 && (!int.TryParse(animation, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out anim) || anim < 0 || anim >= entry.Source.Animations.Count))
                return $"No animation '{animation}'.";
        }
        if (entry.FeatureId != _player.FeatureId || anim >= 0) SelectPoseSource(entry.FeatureId, anim);
        if (time is { } t) _player.Time = Math.Max(0, t);
        _player.Live = true;
        if (play is { } p) _player.Playing = p;
        _player.LastTick = -1;
        _dirty = true;
        Wb.RequestRedraw();
        return null;
    }

    /// <summary>Stops the player and shows the poses stored in the imports.</summary>
    public void StopPose() { StopAssemblyLive(); _player.Live = false; _player.Playing = false; _dirty = true; Wb.RequestRedraw(); }

    private IReadOnlyList<ShapeMesh?>? PoseMeshes(Kernel.IPoseSource src)
    {
        if (_player.Cache is { } c && ReferenceEquals(c.Source, src) && c.Animation == _player.Animation && c.Time == _player.Time) return c.Meshes;
        if ((uint)_player.Animation >= (uint)src.Animations.Count) return null;
        try
        {
            var meshes = src.Pose(_player.Animation, _player.Time);
            _player.Cache = (src, _player.Animation, _player.Time, meshes);
            return meshes;
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException)
        {
            _player.Live = false; _player.Playing = false;
            Wb.Session.Report(ReportLevel.Warning, "Cannot pose the animation: " + e.Message);
            return null;
        }
    }

    private double PlayerDuration()
    {
        var src = _poseSources.FirstOrDefault(x => x.FeatureId == _player.FeatureId).Source;
        return src != null && (uint)_player.Animation < (uint)src.Animations.Count ? Math.Max(0, src.Animations[_player.Animation].Duration) : 0;
    }

    private void TickPlayer()
    {
        if (_playerKind != PlayerKind.Gltf) { TickAssemblyPlayer(); return; }
        double now = Ui.In.Time;
        if (_player.LastTick >= 0)
        {
            double dur = PlayerDuration();
            // Real elapsed time, at most 0.25 s per frame (a stall does not jump ahead), looping over the animation's
            // duration.
            double t = _player.Time + Math.Clamp(now - _player.LastTick, 0, 0.25);
            _player.Time = dur > 1e-9 ? t % dur : 0;
        }
        _player.LastTick = now;
        _dirty = true;
    }

    /// <summary>Animation index stored in an import feature (name or number), or −1 for the rest pose.</summary>
    private static int StoredAnimation(ImportFeature f, Kernel.IPoseSource src)
    {
        if (string.IsNullOrEmpty(f.Animation)) return -1;
        for (int i = 0; i < src.Animations.Count; i++) if (src.Animations[i].Name == f.Animation) return i;
        return int.TryParse(f.Animation, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var k) && k >= 0 && k < src.Animations.Count ? k : -1;
    }

    /// <summary>Points the player at an import, starting from the pose stored in it.</summary>
    private void SelectPoseSource(string featureId, int animation = -1)
    {
        var src = _poseSources.FirstOrDefault(x => x.FeatureId == featureId).Source;
        if (src == null) return;
        _player.FeatureId = featureId;
        var f = Wb.Session.Doc.FindFeature(featureId) as ImportFeature;
        int stored = f != null ? StoredAnimation(f, src) : -1;
        if (animation >= 0) { _player.Animation = animation; _player.Time = animation == stored ? f!.AnimationTime : 0; }
        else { _player.Animation = Math.Max(0, stored); _player.Time = stored >= 0 ? f!.AnimationTime : 0; }
        _player.Cache = null;
    }

    private void DrawAnimationBar(Rect r)
    {
        // Explode and joint motion share the bar (their own track, labels and Set Pose).
        if (_poseSources.Count == 0 || _playerKind != PlayerKind.Gltf) { DrawAssemblyBar(r); return; }
        if (_poseSources.All(x => x.FeatureId != _player.FeatureId)) { SelectPoseSource(_poseSources[0].FeatureId); _player.Live = false; _player.Playing = false; }
        var entry = _poseSources.First(x => x.FeatureId == _player.FeatureId);
        var src = entry.Source;
        var f = Wb.Session.Doc.FindFeature(entry.FeatureId) as ImportFeature;
        int stored = f != null ? StoredAnimation(f, src) : -1;
        // Not live: show what the import feature stores.
        int shownAnim = _player.Live ? _player.Animation : Math.Max(0, stored);
        double shownTime = _player.Live ? _player.Time : stored >= 0 ? f!.AnimationTime : 0;
        double dur = (uint)shownAnim < (uint)src.Animations.Count ? src.Animations[shownAnim].Duration : 0;

        float w = Math.Min(620, r.W - 40);
        var bar = new Rect(r.CenterX - w / 2, r.Bottom - 42 - 42, w, 34);
        var prev = Ui.Layer; Ui.Layer = 40;
        Ui.Block(bar, 40);
        P.FillRoundRect(bar, 8, T.FloatingPanel);
        P.StrokeRoundRect(bar, 8, 1, T.PanelBorder);
        float x = bar.X + 6, y = bar.Y + 3;
        if (Ui.IconButton(new Rect(x, y, 28, 28), IsPlaying ? "pause" : "play", IsPlaying ? "Pause" : "Play the animation", id: "anim:play"))
        {
            if (IsPlaying) _player.Playing = false;
            else
            {
                if (!_player.Live) { _player.Animation = shownAnim; _player.Time = shownTime; _player.Live = true; }
                if (dur > 0 && _player.Time >= dur - 1e-6) _player.Time = 0;
                _player.Playing = true; _player.LastTick = -1; _dirty = true;
            }
            Wb.RequestRedraw();
        }
        x += 32;
        string AnimLabel(int i) => i < 0 ? "Rest pose" : src.Animations[i].Name.Length > 0 ? src.Animations[i].Name : $"Animation {i}";
        var label = (_poseSources.Count > 1 ? entry.Name + ": " : "") + (_player.Live || stored >= 0 ? AnimLabel(shownAnim) : "Rest pose");
        var drop = new Rect(x, y + 2, 170, 24);
        if (Ui.Button(drop, Ellipsize(label, drop.W - 26), "chevron_down", tooltip: "Animation", idOverride: "anim:pick"))
        {
            var items = new List<MenuEntry>();
            foreach (var (fid, name, ps) in _poseSources)
                for (int i = 0; i < ps.Animations.Count; i++)
                {
                    int k = i; string id = fid;
                    var text = (_poseSources.Count > 1 ? name + ": " : "") + (ps.Animations[i].Name.Length > 0 ? ps.Animations[i].Name : $"Animation {i}")
                        + $"  ({ps.Animations[i].Duration:0.##} s)";
                    items.Add(new MenuEntry(text, () =>
                    {
                        SelectPoseSource(id, k);
                        _player.Live = true; _player.Playing = false; _dirty = true; Wb.RequestRedraw();
                    }, Checked: id == _player.FeatureId && k == shownAnim && (_player.Live || stored >= 0)));
                }
            items.AddRange(AssemblyMenuEntries());
            Ui.OpenMenu("anim:menu", new Vec2f(drop.X, bar.Y - 4 - Math.Min(12, items.Count) * 24), items, 240);
        }
        x += 176;
        // Scrub track.
        // The scrub track takes the width left after the time readout, Set Pose and close.
        float right = bar.Right - 6 - 28 - 4 - 78 - 6 - 92;
        var track = new Rect(x + 6, y, Math.Max(40, right - x - 12), 28);
        var (hov, held, _) = Ui.Behavior(Ui.Id("anim:scrub"), track);
        float frac = dur > 0 ? (float)Math.Clamp(shownTime / dur, 0, 1) : 0;
        var line = new Rect(track.X, track.CenterY - 2, track.W, 4);
        P.FillRoundRect(line, 2, T.FieldBorder);
        P.FillRoundRect(new Rect(line.X, line.Y, line.W * frac, line.H), 2, T.Accent);
        P.FillCircle(new Vec2f(track.X + track.W * frac, track.CenterY), hov || held ? 7 : 6, held ? T.Accent : Col.White);
        P.StrokeCircle(new Vec2f(track.X + track.W * frac, track.CenterY), hov || held ? 7 : 6, 1.5f, T.Accent);
        if (held && dur > 0)
        {
            double t = Math.Clamp((Ui.In.Mouse.X - track.X) / track.W, 0, 1) * dur;
            if (!_player.Live) { _player.Animation = shownAnim; _player.Live = true; }
            _player.Playing = false;
            if (t != _player.Time) { _player.Time = t; _dirty = true; }
        }
        x = track.Right + 6;
        P.TextIn($"{shownTime:0.00} / {dur:0.00} s", new Rect(x, y, 92, 28), T.TextDim, HAlign.Center, FontSize.Small);
        x += 92 + 6;
        // Set Pose is offered when the shown pose differs from the one stored in the import feature.
        bool differs = _player.Live && (shownAnim != stored || Math.Abs(shownTime - (f?.AnimationTime ?? 0)) > 1e-6);
        if (Ui.Button(new Rect(x, y + 2, 78, 24), "Set Pose", enabled: differs && !IsPlaying,
            tooltip: "Store this pose in the import, so bodies, renders and exports use it", idOverride: "anim:set"))
        {
            // The animation is stored by name when the name is unique, else by number.
            var name = src.Animations[shownAnim].Name;
            if (Wb.Call("insert.set_pose", new() { ["feature"] = entry.FeatureId, ["animation"] = name.Length > 0 && src.Animations.Count(a => a.Name == name) == 1 ? name : shownAnim.ToString(System.Globalization.CultureInfo.InvariantCulture), ["time"] = shownTime }))
            { _player.Live = false; _player.Playing = false; _player.Cache = null; }
        }
        x += 82;
        if (Ui.IconButton(new Rect(x, y, 28, 28), "close", "Back to the stored pose", enabled: _player.Live, id: "anim:reset"))
        {
            _player.Live = false; _player.Playing = false; _dirty = true;
        }
        Ui.Layer = prev;
    }

    /// <summary>Shortens text with a trailing ellipsis to fit a width in pixels.</summary>
    private string Ellipsize(string text, float width)
    {
        if (P.MeasureText(text, FontSize.Normal).X <= width) return text;
        while (text.Length > 1 && P.MeasureText(text + "…", FontSize.Normal).X > width) text = text[..^1];
        return text + "…";
    }

    private void ToggleNav(NavTool tool)
    {
        _navTool = _navTool == tool ? NavTool.None : tool;
        _navigating = false;
        Wb.RequestRedraw();
    }

    /// <summary>
    /// Fusion's sketch palette at the right of the view: Look At, construction and snap modes, display toggles, the
    /// degrees of freedom left and Finish Sketch.
    /// </summary>
    private void DrawSketchPalette(Rect r)
    {
        if (_tools == null) return;
        var s = Wb.Session;
        var sk = s.ActiveSketch!;
        var pr = new Rect(r.Right - 230, r.Y + 160, 214, 254);
        if (Wb.Dialog.Session != null) return;
        var prev = Ui.Layer; Ui.Layer = 45;
        Ui.Block(pr, 45);
        P.Shadow(pr, 8, 12, T.Shadow);
        P.FillRoundRect(pr, 8, T.FloatingPanel);
        P.StrokeRoundRect(pr, 8, 1, T.PanelBorder);
        var title = new Rect(pr.X, pr.Y, pr.W, 30);
        P.FillRoundRect(title, 8, T.Accent, Corners.Top);
        P.TextIn("SKETCH PALETTE", title.Inset(10, 0), Col.White, HAlign.Left, FontSize.Small);
        var l = new Layout(Ui, new Rect(pr.X + 10, 0, pr.W - 20, 0), title.Bottom + 6) { RowH = 22, Spacing = 2 };
        if (Ui.Button(l.Row(), "Look At", "camera", tooltip: "Look straight at the sketch plane"))
            if (s.State.Sketches.TryGetValue(sk.Id, out var ev)) LookAt(ev.Frame);
        bool cons = _tools.ConstructionMode;
        if (Ui.Checkbox(l.Row(), "Construction", ref cons)) _tools.ConstructionMode = cons;
        bool snap = _tools.SnapEnabled;
        if (Ui.Checkbox(l.Row(), "Snap", ref snap)) _tools.SnapEnabled = snap;
        bool prof = sk.ShowProfiles;
        if (Ui.Checkbox(l.Row(), "Show Profile", ref prof)) { sk.ShowProfiles = prof; Wb.RequestRedraw(); }
        bool showCons = sk.ShowConstraints;
        if (Ui.Checkbox(l.Row(), "Show Constraints", ref showCons, tooltip: "Constraint symbols (selected geometry's constraints still show when off)")) { sk.ShowConstraints = showCons; Wb.RequestRedraw(); }
        bool grid = _renderer?.ShowGrid ?? true;
        if (Ui.Checkbox(l.Row(), "Sketch Grid", ref grid) && _renderer != null) { _renderer.ShowGrid = grid; _dirty = true; }
        var status = s.State.Sketches.TryGetValue(sk.Id, out var se) ? se.Solve : null;
        var dofText = status == null ? "" : status.DegreesOfFreedom == 0 ? "Fully constrained" : $"{status.DegreesOfFreedom} degrees of freedom";
        l.Label(dofText, status?.DegreesOfFreedom == 0 ? T.Success : T.TextDim, FontSize.Small);
        if (Ui.Button(l.Row(26), "Finish Sketch", "check", ButtonStyle.Primary)) Wb.Call("sketch.finish");
        Ui.Layer = prev;
    }

    private void DrawSelectionHint(Rect r)
    {
        var filter = Wb.PickFilter;
        if (filter == null || Wb.Dialog.Session == null) return;
        var text = "Select: " + string.Join(", ", filter.Select(k => k switch
        {
            SelKind.Profile => "profiles", SelKind.Face => "faces", SelKind.Edge => "edges", SelKind.Body => "bodies",
            SelKind.OriginPlane or SelKind.ConstructionPlane => "planes", SelKind.OriginAxis or SelKind.ConstructionAxis => "axes",
            SelKind.SketchCurve => "sketch curves", SelKind.SketchPoint => "sketch points", _ => k.ToString(),
        }).Distinct());
        var m = P.MeasureText(text, FontSize.Small);
        var box = new Rect(r.X + 12, r.Y + 12, m.X + 20, 24);
        P.FillRoundRect(box, 12, T.Accent.WithAlpha(220));
        P.TextIn(text, box, Col.White, HAlign.Center, FontSize.Small);
    }
}
