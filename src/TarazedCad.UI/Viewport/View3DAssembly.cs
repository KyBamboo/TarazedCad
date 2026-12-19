using System.Globalization;
using TarazedCad.Core.Assemble;
using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Mathematics;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>
/// Assembly side of the 3D view: the shown pose (joint drives being previewed, exploded view), trail lines, joint glyphs
/// with drag handles that drive the joint, the interactive explode tool, and the joint / explode sources of the
/// animation player bar (shared with glTF animations).
/// </summary>
public sealed partial class View3DEditor
{
    /// <summary>What the animation bar plays: a glTF animation, the explode steps, or a joint's motion.</summary>
    private enum PlayerKind { Gltf, Explode, Joint }

    /// <summary>
    /// Live display state of the assembly (previewed joint drives, explode amount, pending explode step).
    /// </summary>
    private AssemblyPresentation Presentation => AssemblyPresentation.For(Wb.Session);
    private AssemblyPose CurrentPose() => Presentation.Pose(Wb.Session);

    /// <summary>Joint whose browser row is hovered (its glyph is shown).</summary>
    public string? HoverJoint { get => _hoverJoint; set { if (_hoverJoint != value) { _hoverJoint = value; Wb.RequestRedraw(); } } }
    private string? _hoverJoint;

    // ---------------- overlays ----------------

    /// <summary>
    /// A joint drag handle as drawn this frame: joint, degree of freedom, screen position, world origin and axis,
    /// value.
    /// </summary>
    private sealed record JointHandle(string JointId, JointDof Dof, Vec2f Screen, Vec3d Origin, Vec3d Axis, double Value);
    private readonly List<JointHandle> _jointHandles = new();

    private void DrawAssemblyOverlays(Rect r)
    {
        _jointHandles.Clear();
        var s = Wb.Session;
        if (s.ActiveSketch != null) return;
        var pose = CurrentPose();
        if (s.Doc.Explode is { ShowTrails: true } && pose.Trails.Count > 0) DrawTrails(pose);
        if (s.State.FlatPatterns.Count > 0) DrawBendLines(pose);
        // Joint glyphs only for joints that are selected, hovered in the browser, dragged, edited, or driven by the
        // bar.
        var shown = new HashSet<string>(s.Selection.OfKind(SelKind.Feature).Select(i => i.Key));
        if (_hoverJoint != null) shown.Add(_hoverJoint);
        if (_jointDrag != null) shown.Add(_jointDrag.JointId);
        if (s.ActiveEdit?.Feature is JointFeature ej) shown.Add(ej.Id);
        if (_playerKind == PlayerKind.Joint && (_player.Live || _motionOpen) && _asmJoint != null) shown.Add(_asmJoint);
        foreach (var j in s.State.Joints)
            if (shown.Contains(j.Id)) DrawJointGlyph(j, pose, j.Id == _hoverJoint || j.Id == _jointDrag?.JointId);
        if (_explodeTool) DrawExplodeArrow(pose);
    }

    private void DrawTrails(AssemblyPose pose)
    {
        var col = Col.Hex("#2B3138").WithAlpha(200);
        var light = Col.White.WithAlpha(150);
        // Each explode trail as a dashed path, drawn twice (light halo under dark dashes) so it reads on any
        // background, with a dot at its start.
        foreach (var t in pose.Trails)
        {
            for (int i = 1; i < t.Points.Count; i++)
            {
                var a = Camera.Project(t.Points[i - 1]); var b = Camera.Project(t.Points[i]);
                if (!a.Visible || !b.Visible) continue;
                Dashed(a.Screen, b.Screen, light, 3f, 7, 4);
                Dashed(a.Screen, b.Screen, col, 1.4f, 7, 4);
            }
            var p0 = Camera.Project(t.Points[0]);
            if (p0.Visible) { P.FillCircle(p0.Screen, 2.6f, light); P.FillCircle(p0.Screen, 1.8f, col); }
        }
    }

    /// <summary>
    /// The bend lines of each sheet metal flat pattern, on its flat body: where the press brake folds the blank. A
    /// bend UP (toward the face you are looking at when the pattern lies top face up) is long green dashes, a bend
    /// DOWN short red ones, the colours the DXF's two layers have. Drawn over the model like the explode trails, so
    /// they show from either side of the blank.
    /// </summary>
    private void DrawBendLines(AssemblyPose pose)
    {
        var s = Wb.Session;
        var halo = Col.White.WithAlpha(170);
        Col up = Col.Hex("#1B7F3B"), down = Col.Hex("#C0392B");
        foreach (var flat in s.State.FlatPatterns.Values)
        {
            if (flat.FlatBodyKey.Length == 0 || s.State.Body(flat.FlatBodyKey) is not { } body || !Core.Ops.ExportOp.BodyIsVisible(s.Doc, body)) continue;
            var world = pose.World(body.ComponentId);
            foreach (var bend in flat.Bends)
                foreach (var piece in bend.Pieces)
                {
                    var a = Camera.Project(world.TransformPoint(flat.Placed.PointAt(piece.A)));
                    var b = Camera.Project(world.TransformPoint(flat.Placed.PointAt(piece.B)));
                    if (!a.Visible || !b.Visible) continue;
                    float dash = bend.Up ? 11 : 4, gap = bend.Up ? 5 : 4;
                    Dashed(a.Screen, b.Screen, halo, 3f, dash, gap);
                    Dashed(a.Screen, b.Screen, bend.Up ? up : down, 1.4f, dash, gap);
                }
        }
    }

    /// <summary>Dashed screen line from a to b (dash and gap in pixels).</summary>
    private void Dashed(Vec2f a, Vec2f b, Col c, float width, float dash, float gap)
    {
        var d = b - a;
        var len = d.Length;
        if (len < 0.5f) return;
        var u = new Vec2f(d.X / len, d.Y / len);
        for (float s = 0; s < len; s += dash + gap)
        {
            var e = Math.Min(len, s + dash);
            P.Line(new Vec2f(a.X + u.X * s, a.Y + u.Y * s), new Vec2f(a.X + u.X * e, a.Y + u.Y * e), width, c);
        }
    }

    private void DrawJointGlyph(SolvedJoint j, AssemblyPose pose, bool hot)
    {
        var frame = j.BaseFrame(pose.World(j.Component2));
        var o = frame.Translation;
        var po = Camera.Project(o);
        if (!po.Visible) return;
        var ps = Camera.PixelSize(o);
        // Glyph size: 30 px at the joint origin's depth. maxX and minY track its screen extent for placing the label.
        double R = 30 * ps;
        float maxX = po.Screen.X, minY = po.Screen.Y;
        void Grow(Vec2f p) { maxX = Math.Max(maxX, p.X); minY = Math.Min(minY, p.Y); }
        var X = frame.AxisX.Normalized(); var Y = frame.AxisY.Normalized(); var Z = frame.AxisZ.Normalized();
        var ink = Col.Hex("#1E2A36");
        var accent = hot ? T.Preselect : Icons.Orange;
        // Origin disc in the joint's XY plane, Z (blue) and X (red) axes.
        var ring = new Vec2f[33];
        for (int i = 0; i <= 32; i++)
        {
            var a = i * Math.PI * 2 / 32;
            ring[i] = Camera.Project(o + (X * Math.Cos(a) + Y * Math.Sin(a)) * (R * 0.55)).Screen;
        }
        P.Polyline(ring, 3.2f, Col.White.WithAlpha(220));
        P.Polyline(ring, 1.6f, ink);
        foreach (var q in ring) Grow(q);
        // Motion axis through the origin (the hinge line of a revolute joint).
        var aw = frame.TransformVector(SolvedJoint.AxisVector(j.Axis)).Normalized();
        if (j.Type != JointType.Rigid)
        {
            var a0 = Camera.Project(o - aw * (R * 2.2)); var a1 = Camera.Project(o + aw * (R * 2.2));
            if (a0.Visible && a1.Visible) { Dashed(a0.Screen, a1.Screen, Col.White.WithAlpha(200), 3.5f, 6, 3); Dashed(a0.Screen, a1.Screen, accent, 1.6f, 6, 3); Grow(a0.Screen); Grow(a1.Screen); }
        }
        Axis(o, Z, R * 1.5, T.AxisZ);
        Axis(o, X, R * 0.9, T.AxisX);
        Grow(Camera.Project(o + Z * (R * 1.5)).Screen); Grow(Camera.Project(o + X * (R * 0.9)).Screen);
        P.FillCircle(po.Screen, 3.5f, Col.White); P.FillCircle(po.Screen, 2.4f, accent);

        // Motion handle: an arc arrow about the rotation axis, an arrow along the slide.
        string valueText = "";
        if (j.HasRotation)
        {
            // u, v span the plane square to the motion axis; the handle is a 270° arc in it, with the arrowhead (the
            // grab point) at its end.
            var u = (aw.AnyPerpendicular() - aw * Vec3d.Dot(aw.AnyPerpendicular(), aw)).Normalized();
            var v = Vec3d.Cross(aw, u);
            var pts = new Vec2f[25];
            for (int i = 0; i <= 24; i++)
            {
                var a = i * Math.PI * 1.5 / 24;
                pts[i] = Camera.Project(o + (u * Math.Cos(a) + v * Math.Sin(a)) * (R * 1.25)).Screen;
            }
            P.Polyline(pts, 4f, Col.White.WithAlpha(200));
            P.Polyline(pts, 2.2f, accent);
            Arrowhead(pts[^2], pts[^1], accent);
            P.FillCircle(pts[^1], 5, Col.White); P.FillCircle(pts[^1], 3.5f, accent);
            foreach (var q in pts) Grow(q);
            var value = (_jointDrag?.JointId == j.Id && _jointDrag.Dof == JointDof.Rotation ? _jointDrag.Value : null) ?? LiveValue(j, JointDof.Rotation);
            _jointHandles.Add(new JointHandle(j.Id, JointDof.Rotation, pts[^1], o, aw, value));
            valueText = $"{MathX.Deg(value):0.#}°";
        }
        if (j.HasSlide)
        {
            // A planar joint's handle points along the axis after its motion axis (X → Y, Y → Z, Z → X), in the joint
            // frame.
            var dir = j.Type == JointType.Planar ? frame.TransformVector(j.Axis switch { MotionAxis.X => Vec3d.UnitY, MotionAxis.Y => Vec3d.UnitZ, _ => Vec3d.UnitX }).Normalized() : aw;
            var a = Camera.Project(o - dir * (R * 0.4)).Screen; var b = Camera.Project(o + dir * (R * 2.1)).Screen;
            P.Line(a, b, 4f, Col.White.WithAlpha(200));
            P.Line(a, b, 2.2f, accent);
            Arrowhead(a, b, accent);
            Arrowhead(b, a, accent);
            P.FillCircle(b, 5, Col.White); P.FillCircle(b, 3.5f, accent);
            Grow(a); Grow(b);
            var value = (_jointDrag?.JointId == j.Id && _jointDrag.Dof == JointDof.Slide ? _jointDrag.Value : null) ?? LiveValue(j, JointDof.Slide);
            _jointHandles.Add(new JointHandle(j.Id, JointDof.Slide, b, o, dir, value));
            valueText = (valueText.Length > 0 ? valueText + ", " : "") + Core.Expressions.UnitText.FormatLength(value, Wb.Session.Doc.DisplayLengthUnit);
        }
        // Label clear of the glyph, to its upper right.
        Label(j, valueText, new Vec2f(maxX + 6, minY - 4));
    }

    private void Label(SolvedJoint j, string value, Vec2f at)
    {
        var text = value.Length > 0 ? $"{j.Name}  {value}" : j.Name;
        var m = P.MeasureText(text, FontSize.Small);
        var box = new Rect(at.X, at.Y, m.X + 12, 18);
        P.FillRoundRect(box, 9, T.FloatingPanel.WithAlpha(235));
        P.StrokeRoundRect(box, 9, 1, T.PanelBorder);
        P.TextIn(text, box, T.Text, HAlign.Center, FontSize.Small);
    }

    private void Axis(Vec3d o, Vec3d d, double len, Col c)
    {
        var a = Camera.Project(o); var b = Camera.Project(o + d * len);
        if (!a.Visible || !b.Visible) return;
        P.Line(a.Screen, b.Screen, 2f, c);
        Arrowhead(a.Screen, b.Screen, c);
    }

    private void Arrowhead(Vec2f from, Vec2f tip, Col c)
    {
        var d = tip - from;
        var len = d.Length;
        if (len < 1e-3f) return;
        var u = new Vec2f(d.X / len, d.Y / len); var n = new Vec2f(-u.Y, u.X);
        P.FillTriangle(tip, new Vec2f(tip.X - u.X * 9 + n.X * 4.5f, tip.Y - u.Y * 9 + n.Y * 4.5f), new Vec2f(tip.X - u.X * 9 - n.X * 4.5f, tip.Y - u.Y * 9 - n.Y * 4.5f), c);
    }

    /// <summary>A joint's drive value as shown (live preview or stored).</summary>
    private double LiveValue(SolvedJoint j, JointDof dof)
    {
        var v = Presentation.LiveDrives.TryGetValue(j.Id, out var live) ? live : j.Values;
        return dof switch { JointDof.Rotation => v.Rotation, JointDof.Slide2 => v.Slide2, _ => v.Slide };
    }

    private static JointValues With(JointValues v, JointDof dof, double x) => dof switch
    {
        JointDof.Rotation => v with { Rotation = x },
        JointDof.Slide2 => v with { Slide2 = x },
        _ => v with { Slide = x },
    };

    // ---------------- dragging a joint ----------------

    /// <summary>A joint handle drag in progress (the same ring and arrow maths as the Move/Copy handles).</summary>
    private sealed class JointDrag
    {
        public required string JointId; public required JointDof Dof; public required Vec3d Origin; public required Vec3d Axis;
        public double Start; public double? Value; public Vec3d V0; public double T0; public double Accum; public double LastAngle;
        public Vec2f ScreenCentre; public Vec2f StartMouse; public bool ScreenMode;
    }
    private JointDrag? _jointDrag;

    /// <summary>Joint drag handles, the explode arrow and the explode tool's clicks. Returns true when it used the mouse.</summary>
    private bool HandleAssemblyInput(bool over, Vec2f mouse)
    {
        var inp = Ui.In;
        if (_jointDrag != null)
        {
            if (!inp.Down[0]) FinishJointDrag();
            else UpdateJointDrag(mouse);
            inp.MouseConsumed = true;
            Wb.RequestRedraw();
            return true;
        }
        if (_exDrag != null)
        {
            if (!inp.Down[0]) _exDrag = null;
            else
            {
                // Explode distance: the distance at the press plus the travel along the arrow's axis, rounded to
                // 0.1 mm.
                var t = AxisParam(Camera.RayAt(mouse), _exDrag.Value.Origin, _exDrag.Value.Dir);
                _exDistance = Math.Round((_exDrag.Value.D0 + t - _exDrag.Value.T0) * 10) / 10;
            }
            inp.MouseConsumed = true;
            Wb.RequestRedraw();
            return true;
        }
        if (!over) return false;
        if (_exHandle is { } eh && (mouse - eh.Screen).Length < 12)
        {
            Wb.Platform.SetCursor(UiCursor.Hand);
            Wb.Hint = "Drag the arrow to set the explode distance";
            if (inp.Pressed[0])
            {
                _exDrag = (eh.Origin, eh.Dir, AxisParam(Camera.RayAt(mouse), eh.Origin, eh.Dir), _exDistance);
                inp.MouseConsumed = true;
            }
            return true;
        }
        var hit = _jointHandles.Where(h => (mouse - h.Screen).Length < 12).OrderBy(h => (mouse - h.Screen).Length).FirstOrDefault();
        if (hit == null) return false;
        var name = Wb.Session.State.Joints.FirstOrDefault(x => x.Id == hit.JointId)?.Name ?? "joint";
        Wb.Platform.SetCursor(UiCursor.Hand);
        Wb.Hint = $"Drag to drive {name} ({(hit.Dof == JointDof.Rotation ? "rotation" : "slide")})";
        if (inp.Pressed[0]) { StartJointDrag(hit, mouse); inp.MouseConsumed = true; }
        return true;
    }

    private void StartJointDrag(JointHandle h, Vec2f mouse)
    {
        // The handle takes over from a preview on the bar (the bar then follows the drag, and the stored value after it).
        if (_playerKind == PlayerKind.Joint && _player.Live) { _player.Live = false; _player.Playing = false; }
        var d = new JointDrag { JointId = h.JointId, Dof = h.Dof, Origin = h.Origin, Axis = h.Axis, Start = h.Value, StartMouse = mouse };
        var ray = Camera.RayAt(mouse);
        if (h.Dof == JointDof.Rotation)
        {
            d.ScreenCentre = Camera.Project(h.Origin).Screen;
            d.ScreenMode = Math.Abs(Vec3d.Dot(ray.Direction, h.Axis)) < 0.2;
            if (!d.ScreenMode && new Plane3d(h.Origin, h.Axis).Intersect(ray, out var t)) d.V0 = ray.At(t) - h.Origin;
            else d.ScreenMode = true;
            d.LastAngle = 0;
        }
        else d.T0 = AxisParam(ray, h.Origin, h.Axis);
        _jointDrag = d;
    }

    private void UpdateJointDrag(Vec2f mouse)
    {
        var d = _jointDrag!;
        var j = Wb.Session.State.Joints.FirstOrDefault(x => x.Id == d.JointId);
        if (j == null) { _jointDrag = null; return; }
        var ray = Camera.RayAt(mouse);
        double value;
        if (d.Dof == JointDof.Rotation)
        {
            double angle;
            if (!d.ScreenMode && new Plane3d(d.Origin, d.Axis).Intersect(ray, out var t))
            {
                var v1 = ray.At(t) - d.Origin;
                angle = Math.Atan2(Vec3d.Dot(Vec3d.Cross(d.V0, v1), d.Axis), Vec3d.Dot(d.V0, v1));
            }
            else
            {
                // Edge-on: turn by the screen angle about the projected origin (sign from the axis direction).
                var start = d.StartMouse - d.ScreenCentre; var now = mouse - d.ScreenCentre;
                angle = -Math.Atan2(start.X * now.Y - start.Y * now.X, start.X * now.X + start.Y * now.Y) * Math.Sign(Vec3d.Dot(d.Axis, Camera.Back) + 1e-9);
            }
            // Unwrap so dragging round more than half a turn keeps counting.
            var delta = angle - d.LastAngle;
            if (delta > Math.PI) delta -= 2 * Math.PI; else if (delta < -Math.PI) delta += 2 * Math.PI;
            d.Accum += delta; d.LastAngle = angle;
            value = d.Start + d.Accum;
            // Snap to whole degrees.
            value = MathX.Rad(Math.Round(MathX.Deg(value)));
        }
        // Slide: the start value plus the travel along the axis, rounded to 0.1 mm.
        else value = Math.Round((d.Start + AxisParam(ray, d.Origin, d.Axis) - d.T0) * 10) / 10;
        // The joint clamps the value to its limits. The live drive previews the pose; nothing is recorded until
        // release.
        var vals = j.Clamp(With(Presentation.LiveDrives.TryGetValue(j.Id, out var cur) ? cur : j.Values, d.Dof, value));
        d.Value = d.Dof == JointDof.Rotation ? vals.Rotation : d.Dof == JointDof.Slide ? vals.Slide : vals.Slide2;
        Presentation.LiveDrives[j.Id] = vals;
        Presentation.Touch();
        _dirty = true;
    }

    private void FinishJointDrag()
    {
        var d = _jointDrag!;
        _jointDrag = null;
        if (d.Value is not { } v || Math.Abs(v - d.Start) < 1e-12)
        {
            Presentation.LiveDrives.Remove(d.JointId); Presentation.Touch(); _dirty = true;
            return;
        }
        // A drag that changed the value becomes one assembly.drive_joint call (one undo step).
        Wb.Call("assembly.drive_joint", new() { ["joint"] = d.JointId, ["value"] = JointFeature.Format(v, d.Dof == JointDof.Rotation), ["dof"] = d.Dof.ToString() });
        Presentation.LiveDrives.Remove(d.JointId); Presentation.Touch(); _dirty = true;
    }

    /// <summary>Parameter along an axis line of the point closest to a ray.</summary>
    private static double AxisParam(Ray3d ray, Vec3d origin, Vec3d dir)
    {
        // Closest points of two lines, axis origin + s·dir and ray origin + t·rayDir: the standard 2×2 solution for s.
        // Parallel lines (den ≈ 0) give 0.
        var w = origin - ray.Origin;
        double a = Vec3d.Dot(dir, dir), b = Vec3d.Dot(dir, ray.Direction), c = Vec3d.Dot(ray.Direction, ray.Direction);
        double d = Vec3d.Dot(dir, w), e = Vec3d.Dot(ray.Direction, w);
        var den = a * c - b * b;
        if (Math.Abs(den) < 1e-12) return 0;
        return (b * e - c * d) / den;
    }

    // ---------------- explode tool ----------------

    private bool _explodeTool;
    private int _exAxis = 2;
    private bool _exReverse;
    private double _exDistance = 20;
    private double _exRotation;
    private string _exSig = "";
    private (Vec2f Screen, Vec3d Origin, Vec3d Dir)? _exHandle;
    private (Vec3d Origin, Vec3d Dir, double T0, double D0)? _exDrag;

    public bool ExplodeToolActive => _explodeTool;

    /// <summary>Opens or closes the interactive explode tool (pick parts, drag the arrow or type a distance, Add Step).</summary>
    public void ToggleExplodeTool(bool? on = null)
    {
        _explodeTool = on ?? !_explodeTool;
        if (!_explodeTool) { Presentation.PendingStep = null; Presentation.Touch(); _exSig = ""; _exHandle = null; }
        _dirty = true;
        Wb.RequestRedraw();
    }

    private Vec3d ExplodeDirection() => (_exAxis switch { 0 => Vec3d.UnitX, 1 => Vec3d.UnitY, _ => Vec3d.UnitZ }) * (_exReverse ? -1 : 1);

    /// <summary>Components of the selection (selected components and the components of selected bodies), root excluded.</summary>
    private List<ComponentData> SelectedComponents()
    {
        var s = Wb.Session;
        var list = new List<ComponentData>();
        foreach (var it in s.Selection.Items)
        {
            ComponentData? c = it.Kind == SelKind.Component ? s.Doc.FindComponent(it.Key)
                : it.Kind is SelKind.Body or SelKind.Face or SelKind.Edge && s.State.Body(it.Key) is { } b ? s.Doc.FindComponent(b.ComponentId) : null;
            if (c != null && c.ParentId != null && !list.Contains(c)) list.Add(c);
        }
        return list;
    }

    /// <summary>Keeps the pending step (preview) in line with the tool's inputs.</summary>
    private void SyncPendingStep()
    {
        var comps = _explodeTool ? SelectedComponents() : new List<ComponentData>();
        // A signature of the inputs: the preview step is rebuilt only when it changes.
        var sig = comps.Count == 0 ? "" : string.Join(",", comps.Select(c => c.Id)) + $"|{_exAxis}|{_exReverse}|{_exDistance:R}|{_exRotation:R}";
        if (sig == _exSig) return;
        _exSig = sig;
        Presentation.PendingStep = comps.Count == 0 ? null : new ExplodeStep
        {
            Id = "pending", Name = "Pending", Components = comps.Select(c => c.Id).ToList(), Direction = ExplodeDirection(), Distance = _exDistance,
            Angle = MathX.Rad(_exRotation), Axis = ExplodeDirection(),
        };
        Presentation.Touch();
        _dirty = true;
    }

    private void DrawExplodeArrow(AssemblyPose pose)
    {
        _exHandle = null;
        var s = Wb.Session;
        var comps = SelectedComponents();
        if (comps.Count == 0) return;
        var box = Box3d.Empty;
        foreach (var b in s.State.Bodies)
            if (comps.Any(c => AssemblySolver.IsInside(s.Doc, b.ComponentId, c.Id)) && b.CachedMesh is { } m) box.Add(AssemblyPose.MeshBounds(m).Transformed(pose.World(b.ComponentId)));
        if (box.IsEmpty) return;
        var dir = ExplodeDirection();
        var o = box.Center;
        var ps = Camera.PixelSize(o);
        // A 70 px arrow from the parts' centre (as shown, with the pending move) along the explode direction.
        var a = Camera.Project(o); var tip = Camera.Project(o + dir * (70 * ps));
        if (!a.Visible || !tip.Visible) return;
        var c = _exDrag != null ? T.Preselect : Icons.Orange;
        P.Line(a.Screen, tip.Screen, 5f, Col.White.WithAlpha(200));
        P.Line(a.Screen, tip.Screen, 3f, c);
        Arrowhead(a.Screen, tip.Screen, c);
        P.FillCircle(tip.Screen, 6, Col.White); P.FillCircle(tip.Screen, 4.5f, c);
        // The drag line runs through the centre as it would be without the pending move.
        _exHandle = (tip.Screen, o - dir * _exDistance, dir);
    }

    private void DrawExplodePanel(Rect r)
    {
        if (!_explodeTool) return;
        SyncPendingStep();
        if (Wb.Dialog.Session != null) return;
        var s = Wb.Session;
        var pr = new Rect(r.Right - 250, r.Y + 160, 234, 300);
        var prev = Ui.Layer; Ui.Layer = 45;
        Ui.Block(pr, 45);
        P.Shadow(pr, 8, 12, T.Shadow);
        P.FillRoundRect(pr, 8, T.FloatingPanel);
        P.StrokeRoundRect(pr, 8, 1, T.PanelBorder);
        var title = new Rect(pr.X, pr.Y, pr.W, 30);
        P.FillRoundRect(title, 8, T.Accent, Corners.Top);
        P.TextIn("EXPLODE STEP", title.Inset(10, 0), Col.White, HAlign.Left, FontSize.Small);
        var l = new Layout(Ui, new Rect(pr.X + 10, 0, pr.W - 20, 0), title.Bottom + 6) { RowH = 24, Spacing = 4 };
        var comps = SelectedComponents();
        l.Label(comps.Count == 0 ? "Click the parts to move (Ctrl adds)" : string.Join(", ", comps.Select(c => c.Name)), comps.Count == 0 ? T.TextDim : T.Text, FontSize.Small);
        var (_, dw) = l.PropRow("Direction");
        var ni = Ui.Segmented(dw, "ex:axis", _exAxis, new[] { "X", "Y", "Z" });
        if (ni != _exAxis) { _exAxis = ni; Wb.RequestRedraw(); }
        var rev = _exReverse;
        var rr = l.Row();
        if (Ui.Checkbox(new Rect(rr.X + rr.W * 0.42f, rr.Y, rr.W * 0.58f, rr.H), "Reverse", ref rev)) _exReverse = rev;
        var (_, lw) = l.PropRow("Distance");
        var dist = _exDistance;
        if (Ui.NumberField(lw, "ex:dist", ref dist, NumberFormat.Length(s.Doc.DisplayLengthUnit))) _exDistance = dist;
        var (_, aw) = l.PropRow("Rotation");
        var rot = MathX.Rad(_exRotation);
        if (Ui.NumberField(aw, "ex:rot", ref rot, NumberFormat.Angle)) _exRotation = MathX.Deg(rot);
        l.Label("Drag the orange arrow or type a distance.", T.TextDim, FontSize.Small);
        l.Space(2);
        var row = l.Row(26);
        var half = (row.W - 6) / 2;
        bool can = comps.Count > 0 && (Math.Abs(_exDistance) > 1e-9 || Math.Abs(_exRotation) > 1e-9);
        if (Ui.Button(new Rect(row.X, row.Y, half, row.H), "Add Step", "plus", ButtonStyle.Primary, can, "Store this move as the next explode step", idOverride: "ex:add"))
        {
            var dir = ExplodeDirection();
            Wb.Call("assembly.explode_step", new()
            {
                ["components"] = comps.Select(c => c.Id).ToList(), ["direction"] = $"{dir.X};{dir.Y};{dir.Z}",
                ["distance"] = JointFeature.Format(_exDistance, false), ["rotation"] = JointFeature.Format(MathX.Rad(_exRotation), true),
                ["axis"] = $"{dir.X};{dir.Y};{dir.Z}", ["show"] = true,
            });
            s.Selection.Clear();
            _exSig = "";
        }
        if (Ui.Button(new Rect(row.X + half + 6, row.Y, half, row.H), "Done", "check", ButtonStyle.Normal, true, "Close the explode tool", idOverride: "ex:done"))
            ToggleExplodeTool(false);
        var row2 = l.Row(24);
        if (Ui.Button(new Rect(row2.X, row2.Y, half, row2.H), "Auto", "auto_explode", ButtonStyle.Normal, true, "Auto explode the top-level components", idOverride: "ex:auto"))
            Wb.Call("assembly.auto_explode");
        if (Ui.Button(new Rect(row2.X + half + 6, row2.Y, half, row2.H), "Collapse", "explode_reset", ButtonStyle.Normal, s.Doc.Explode is { Amount: > 0 }, "Show the assembly collapsed (steps are kept)", idOverride: "ex:reset"))
            Wb.Call("assembly.explode_reset");
        var steps = s.Doc.Explode?.Steps.Count ?? 0;
        l.Label(steps == 0 ? "No explode steps yet." : $"{steps} step{(steps == 1 ? "" : "s")} · play them with the bar below", T.TextDim, FontSize.Small);
        Ui.Layer = prev;
    }

    // ---------------- player bar: explode and joint motion ----------------

    private PlayerKind _playerKind = PlayerKind.Gltf;
    private string? _asmJoint;
    private JointDof _asmDof = JointDof.Rotation;
    /// <summary>
    /// Bar position 0–1. For a joint it maps linearly onto _asmFrom.._asmTo (radians or mm); for the explode steps it
    /// is the explode amount itself.
    /// </summary>
    private double _asmPos, _asmFrom, _asmTo = 1;
    /// <summary>Playback direction, +1 or −1 (playback runs back and forth).</summary>
    private int _asmSign = 1;
    /// <summary>The bar was opened for joint motion (Motion command, or a selected joint).</summary>
    private bool _motionOpen;
    /// <summary>Set while the bar shows a joint this frame: the view then shows the assembled pose (no explode).</summary>
    private bool _assembledBar;
    /// <summary>The animation/explode/joint player bar was drawn in the last frame (overlays above it move up).</summary>
    public bool AnimationBarVisible { get; private set; }

    /// <summary>
    /// Sources for the bar: "explode" when there are explode steps, and "joint:&lt;id&gt;" per movable joint.
    /// </summary>
    private List<(string Key, string Label)> AssemblySources()
    {
        var s = Wb.Session;
        var list = new List<(string, string)>();
        if (s.Doc.Explode is { Steps.Count: > 0 } ex) list.Add(("explode", $"Exploded view ({ex.Steps.Count} step{(ex.Steps.Count == 1 ? "" : "s")})"));
        foreach (var j in s.State.Joints)
            if (j.Type != JointType.Rigid) list.Add(("joint:" + j.Id, $"Joint: {j.Name}"));
        return list;
    }

    private SolvedJoint? SelectedMovableJoint()
    {
        var s = Wb.Session;
        var ids = s.Selection.OfKind(SelKind.Feature).Select(i => i.Key).ToHashSet();
        return s.State.Joints.FirstOrDefault(j => ids.Contains(j.Id) && j.Type != JointType.Rigid);
    }

    /// <summary>Whether the bar has an assembly source to show (explode steps, a selected or opened joint, live playback).</summary>
    private bool AssemblyPlayerAvailable()
    {
        var s = Wb.Session;
        if (s.ActiveSketch != null) return false;
        if (s.Doc.Explode is { Steps.Count: > 0 }) return true;
        if (_playerKind != PlayerKind.Gltf && _player.Live) return true;
        return (_motionOpen || SelectedMovableJoint() != null) && s.State.Joints.Any(j => j.Type != JointType.Rigid);
    }

    private void SelectAssemblySource(string key)
    {
        var s = Wb.Session;
        StopAssemblyLive();
        if (key == "explode") { _playerKind = PlayerKind.Explode; _asmJoint = null; return; }
        var id = key.StartsWith("joint:", StringComparison.Ordinal) ? key[6..] : key;
        var j = s.State.Joints.FirstOrDefault(x => x.Id == id);
        if (j == null) return;
        _playerKind = PlayerKind.Joint;
        _asmJoint = j.Id;
        _asmDof = j.PrimaryDof;
        var v = LiveValue(j, _asmDof);
        double? lo = _asmDof == JointDof.Rotation ? j.RotationMin : j.SlideMin, hi = _asmDof == JointDof.Rotation ? j.RotationMax : j.SlideMax;
        // Bar range: the joint's limits when both are set; otherwise from min(0, value) over a full turn (rotation) or
        // at least 20 mm (slide).
        if (lo is { } a && hi is { } b && b - a > 1e-9) { _asmFrom = a; _asmTo = b; }
        else if (_asmDof == JointDof.Rotation) { _asmFrom = lo ?? Math.Min(0, v); _asmTo = hi ?? _asmFrom + 2 * Math.PI; }
        else { _asmFrom = lo ?? Math.Min(0, v); _asmTo = hi ?? Math.Max(_asmFrom + 20, v); }
    }

    private string CurrentAssemblyKey() => _playerKind == PlayerKind.Explode ? "explode" : "joint:" + _asmJoint;

    private double StoredAssemblyPos()
    {
        var s = Wb.Session;
        if (_playerKind == PlayerKind.Explode) return s.Doc.Explode?.Amount ?? 0;
        var j = s.State.Joints.FirstOrDefault(x => x.Id == _asmJoint);
        if (j == null || _asmTo - _asmFrom < 1e-12) return 0;
        var v = _asmDof == JointDof.Rotation ? j.Values.Rotation : _asmDof == JointDof.Slide ? j.Values.Slide : j.Values.Slide2;
        return Math.Clamp((v - _asmFrom) / (_asmTo - _asmFrom), 0, 1);
    }

    private double PosValue(double pos) => _asmFrom + pos * (_asmTo - _asmFrom);

    private string FormatAssemblyPos(double pos) => _playerKind == PlayerKind.Explode
        ? $"{pos * 100:0} %"
        : _asmDof == JointDof.Rotation ? $"{MathX.Deg(PosValue(pos)):0.0}°" : Core.Expressions.UnitText.FormatLength(PosValue(pos), Wb.Session.Doc.DisplayLengthUnit);

    private void ApplyAssemblyLive()
    {
        var live = Presentation;
        if (_playerKind == PlayerKind.Explode) live.LiveExplode = _asmPos;
        else if (_asmJoint != null && Wb.Session.State.Joints.FirstOrDefault(x => x.Id == _asmJoint) is { } j)
            live.LiveDrives[j.Id] = j.Clamp(With(j.Values, _asmDof, PosValue(_asmPos)));
        live.Touch();
        _dirty = true;
    }

    private void StopAssemblyLive()
    {
        var live = Presentation;
        if (live.LiveExplode != null || (_asmJoint != null && live.LiveDrives.ContainsKey(_asmJoint)))
        {
            live.LiveExplode = null;
            if (_asmJoint != null) live.LiveDrives.Remove(_asmJoint);
            live.Touch();
            _dirty = true;
        }
        if (_playerKind != PlayerKind.Gltf) { _player.Live = false; _player.Playing = false; }
    }

    private void TickAssemblyPlayer()
    {
        double now = Ui.In.Time;
        if (_player.LastTick >= 0)
        {
            var steps = Wb.Session.Doc.Explode?.Steps.Count ?? 1;
            // One sweep takes 0.9 s per explode step (2–8 s), or 3 s over a joint's range.
            double duration = _playerKind == PlayerKind.Explode ? Math.Clamp(steps * 0.9, 2, 8) : 3;
            var p = _asmPos + _asmSign * Math.Clamp(now - _player.LastTick, 0, 0.25) / duration;
            // Back and forth: explode then collapse, open then close.
            if (p > 1) { p = 2 - p; _asmSign = -1; }
            if (p < 0) { p = -p; _asmSign = 1; }
            _asmPos = Math.Clamp(p, 0, 1);
        }
        _player.LastTick = now;
        ApplyAssemblyLive();
    }

    /// <summary>Menu entries of the assembly sources (appended to the glTF animations in the bar's drop-down).</summary>
    private IEnumerable<MenuEntry> AssemblyMenuEntries()
    {
        foreach (var (key, label) in AssemblySources())
        {
            var k = key;
            yield return new MenuEntry(label, () =>
            {
                if (_playerKind == PlayerKind.Gltf && _player.Live) { _player.Live = false; _player.Playing = false; }
                SelectAssemblySource(k);
                _asmPos = StoredAssemblyPos();
                _motionOpen = true;
                Wb.RequestRedraw();
            }, k == "explode" ? "explode" : "joint_drive", Checked: _playerKind != PlayerKind.Gltf && k == CurrentAssemblyKey());
        }
    }

    /// <summary>The glTF animations as drop-down entries (choosing one switches the bar back to glTF).</summary>
    private IEnumerable<MenuEntry> GltfMenuEntries()
    {
        foreach (var (fid, name, ps) in _poseSources)
            for (int i = 0; i < ps.Animations.Count; i++)
            {
                int k = i; string id = fid;
                var text = (_poseSources.Count > 1 ? name + ": " : "") + (ps.Animations[i].Name.Length > 0 ? ps.Animations[i].Name : $"Animation {i}") + $"  ({ps.Animations[i].Duration:0.##} s)";
                yield return new MenuEntry(text, () =>
                {
                    StopAssemblyLive();
                    _playerKind = PlayerKind.Gltf;
                    SelectPoseSource(id, k);
                    _player.Live = true; _player.Playing = false; _dirty = true; Wb.RequestRedraw();
                });
            }
    }

    /// <summary>The player bar for explode and joint sources (same layout as the glTF one).</summary>
    private void DrawAssemblyBar(Rect r)
    {
        var s = Wb.Session;
        var sources = AssemblySources();
        if (sources.Count == 0) { _playerKind = PlayerKind.Gltf; return; }
        // A selected joint becomes the source while nothing plays; else keep a valid source.
        if (!_player.Live && SelectedMovableJoint() is { } sel && (_playerKind != PlayerKind.Joint || _asmJoint != sel.Id)) SelectAssemblySource("joint:" + sel.Id);
        if (_playerKind == PlayerKind.Gltf || sources.All(x => x.Key != CurrentAssemblyKey())) SelectAssemblySource(sources[0].Key);
        var label = sources.FirstOrDefault(x => x.Key == CurrentAssemblyKey()).Label ?? "";
        _assembledBar = _playerKind == PlayerKind.Joint;
        double shown = _player.Live ? _asmPos : StoredAssemblyPos();
        // A joint handle being dragged in the view drives the bar too.
        if (_playerKind == PlayerKind.Joint && _jointDrag is { Value: { } dv } jd && jd.JointId == _asmJoint && jd.Dof == _asmDof && _asmTo - _asmFrom > 1e-12)
            shown = Math.Clamp((dv - _asmFrom) / (_asmTo - _asmFrom), 0, 1);

        float w = Math.Min(620, r.W - 40);
        var bar = new Rect(r.CenterX - w / 2, r.Bottom - 42 - 42, w, 34);
        var prev = Ui.Layer; Ui.Layer = 40;
        Ui.Block(bar, 40);
        P.FillRoundRect(bar, 8, T.FloatingPanel);
        P.StrokeRoundRect(bar, 8, 1, T.PanelBorder);
        float x = bar.X + 6, y = bar.Y + 3;
        if (Ui.IconButton(new Rect(x, y, 28, 28), IsPlaying ? "pause" : "play", IsPlaying ? "Pause" : _playerKind == PlayerKind.Explode ? "Play the explode steps" : "Animate the joint between its limits", id: "anim:play"))
        {
            if (IsPlaying) _player.Playing = false;
            else
            {
                if (!_player.Live) { _asmPos = shown; _player.Live = true; }
                _asmSign = _asmPos >= 1 - 1e-6 ? -1 : _asmPos <= 1e-6 ? 1 : _asmSign;
                _player.Playing = true; _player.LastTick = -1; _dirty = true;
            }
            Wb.RequestRedraw();
        }
        x += 32;
        var drop = new Rect(x, y + 2, 170, 24);
        if (Ui.Button(drop, Ellipsize(label, drop.W - 26), "chevron_down", tooltip: "What to play", idOverride: "anim:pick"))
        {
            var items = GltfMenuEntries().Concat(AssemblyMenuEntries()).ToList();
            Ui.OpenMenu("anim:menu", new Vec2f(drop.X, bar.Y - 4 - Math.Min(12, items.Count) * 24), items, 240);
        }
        x += 176;
        float right = bar.Right - 6 - 28 - 4 - 78 - 6 - 92;
        var track = new Rect(x + 6, y, Math.Max(40, right - x - 12), 28);
        var (hov, held, _) = Ui.Behavior(Ui.Id("anim:scrub"), track);
        float frac = (float)Math.Clamp(shown, 0, 1);
        var line = new Rect(track.X, track.CenterY - 2, track.W, 4);
        P.FillRoundRect(line, 2, T.FieldBorder);
        P.FillRoundRect(new Rect(line.X, line.Y, line.W * frac, line.H), 2, T.Accent);
        if (_playerKind == PlayerKind.Explode && s.Doc.Explode is { Steps.Count: > 1 } ex)
            for (int i = 1; i < ex.Steps.Count; i++) P.FillRect(new Rect(track.X + track.W * i / ex.Steps.Count - 0.5f, track.CenterY - 5, 1, 10), T.TextDim.WithAlpha(120));
        P.FillCircle(new Vec2f(track.X + track.W * frac, track.CenterY), hov || held ? 7 : 6, held ? T.Accent : Col.White);
        P.StrokeCircle(new Vec2f(track.X + track.W * frac, track.CenterY), hov || held ? 7 : 6, 1.5f, T.Accent);
        if (held)
        {
            var p = Math.Clamp((Ui.In.Mouse.X - track.X) / track.W, 0, 1);
            bool first = !_player.Live;
            _player.Live = true; _player.Playing = false;
            if (first || Math.Abs(p - _asmPos) > 1e-9) { _asmPos = p; ApplyAssemblyLive(); }
        }
        x = track.Right + 6;
        P.TextIn(FormatAssemblyPos(shown), new Rect(x, y, 92, 28), T.TextDim, HAlign.Center, FontSize.Small);
        x += 92 + 6;
        bool differs = _player.Live && Math.Abs(shown - StoredAssemblyPos()) > 1e-6;
        if (Ui.Button(new Rect(x, y + 2, 78, 24), "Set Pose", enabled: differs && !IsPlaying,
            tooltip: _playerKind == PlayerKind.Explode ? "Store this explode amount (renders use it)" : "Store this drive value in the joint", idOverride: "anim:set"))
        {
            bool ok = _playerKind == PlayerKind.Explode
                ? Wb.Call("assembly.explode", new() { ["amount"] = (shown * 100).ToString("0.###", CultureInfo.InvariantCulture) + "%" })
                : Wb.Call("assembly.drive_joint", new() { ["joint"] = _asmJoint, ["value"] = JointFeature.Format(PosValue(shown), _asmDof == JointDof.Rotation), ["dof"] = _asmDof.ToString() });
            if (ok) StopAssemblyLive();
        }
        x += 82;
        if (Ui.IconButton(new Rect(x, y, 28, 28), "close", "Back to the stored pose", enabled: _player.Live || _motionOpen, id: "anim:reset"))
        {
            StopAssemblyLive();
            _motionOpen = false;
        }
        Ui.Layer = prev;
    }

    /// <summary>
    /// Scripted control of the player for assembly sources: "explode" or a joint (name or id); position 0–1 or a drive
    /// value; optionally playing. Returns an error message, or null.
    /// </summary>
    public string? ShowMotion(string? source, double? position, string? value, bool? play)
    {
        var s = Wb.Session;
        var sources = AssemblySources();
        if (sources.Count == 0) return "Nothing to animate: add explode steps or a revolute/slider joint.";
        string key;
        if (string.IsNullOrWhiteSpace(source)) key = _playerKind != PlayerKind.Gltf && sources.Any(x => x.Key == CurrentAssemblyKey()) ? CurrentAssemblyKey() : SelectedMovableJoint() is { } sj ? "joint:" + sj.Id : sources[0].Key;
        else if (source.Equals("explode", StringComparison.OrdinalIgnoreCase)) key = "explode";
        else
        {
            var j = s.State.Joints.FirstOrDefault(x => x.Id == source || string.Equals(x.Name, source, StringComparison.OrdinalIgnoreCase));
            if (j == null) return $"No joint '{source}'.";
            key = "joint:" + j.Id;
        }
        if (sources.All(x => x.Key != key)) return key == "explode" ? "There are no explode steps." : "That joint cannot move (rigid or failing).";
        if (_playerKind == PlayerKind.Gltf && _player.Live) { _player.Live = false; _player.Playing = false; }
        if (_playerKind == PlayerKind.Gltf || key != CurrentAssemblyKey()) SelectAssemblySource(key);
        _motionOpen = true;
        _asmPos = StoredAssemblyPos();
        if (position is { } p) _asmPos = Math.Clamp(p, 0, 1);
        if (!string.IsNullOrWhiteSpace(value) && _playerKind == PlayerKind.Joint)
        {
            var table = s.Result?.Parameters ?? TarazedCad.Core.Eval.ParameterTable.Build(s.Doc);
            double v;
            try { v = table.Evaluate(value, _asmDof == JointDof.Rotation ? TarazedCad.Util.UnitKind.Angle : TarazedCad.Util.UnitKind.Length); }
            catch (TarazedCad.Core.Expressions.ExpressionException e) { return e.Message; }
            if (v < Math.Min(_asmFrom, _asmTo) || v > Math.Max(_asmFrom, _asmTo)) { _asmFrom = Math.Min(_asmFrom, v); _asmTo = Math.Max(_asmTo, v); }
            // Equal limits leave a range of zero: the joint has one position, the start of the bar.
            _asmPos = _asmTo - _asmFrom > 1e-12 ? (v - _asmFrom) / (_asmTo - _asmFrom) : 0;
        }
        _player.Live = position != null || !string.IsNullOrWhiteSpace(value) || play == true;
        if (play is { } pl) _player.Playing = pl;
        _player.LastTick = -1;
        if (_player.Live) ApplyAssemblyLive();
        Wb.RequestRedraw();
        return null;
    }

    /// <summary>Closes the assembly preview and shows the stored pose.</summary>
    public void StopMotion() { StopAssemblyLive(); _motionOpen = false; Wb.RequestRedraw(); }

    private void OnAssemblyDocumentReplaced()
    {
        _jointDrag = null; _exDrag = null; _exSig = "";
        Presentation.ClearLive();
        if (_playerKind != PlayerKind.Gltf) { _player.Live = false; _player.Playing = false; }
    }
}
