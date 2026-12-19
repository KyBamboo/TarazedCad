using TarazedCad.Core.Assemble;
using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>
/// Move/Copy handles (Fusion's move manipulator). Arrows and squares move along the world X/Y/Z axes and planes (the
/// dialog's distances); the centre dot moves in the screen plane. In Free Move, rings turn the bodies about their centre
/// and their own (turned) X/Y/Z axes, like Fusion's: the rings follow the bodies, the turn is written back as the dialog's
/// X/Y/Z Angle, and while one is dragged a dial shows the turn. Typing in the dialog still works; the handles follow it.
/// With Align rows the handles show only what the rows leave free: the slides that are left (one arrow, or two and
/// the square between them) and the one turn that is left (one ring about its axis). While the dialog's Origin button
/// is down the arrows, squares and dot move the move's origin instead, and the bodies stay still.
/// </summary>
public sealed partial class View3DEditor
{
    // Handles: arrows along X/Y/Z, plane squares named by the plane they move in, Free Move rings about the bodies'
    // own X/Y/Z axes, and the centre dot.
    private enum GizmoPart { None, AxisX, AxisY, AxisZ, PlaneYZ, PlaneXZ, PlaneXY, RotX, RotY, RotZ, Centre }

    private sealed class GizmoDrag
    {
        public GizmoPart Part;
        /// <summary>
        /// Centre: handle position at the press; T0: X/Y/Z distances at the press (mm); Dir: arrow direction, plane
        /// normal or ring axis (world); Start: where the press ray met the drag plane.
        /// </summary>
        public Vec3d Centre, T0, Dir, Start;
        /// <summary>Arrow drags: position along the axis line closest to the press ray (mm from the centre).</summary>
        public double Param0;
        // Rings: local axis index, rotation at the start, angles last written (rad), turn so far (rad, unwrapped),
        // last raw angle, shown (snapped) turn (rad).
        public int Ring;
        public Quatd Q0;
        public (double X, double Y, double Z) Start0, Prev;
        public double Accum, LastAngle, Shown;
        /// <summary>
        /// Rings: vector from the centre to where the press ray met the ring plane (angle 0 of the turn).
        /// </summary>
        public Vec3d V0;
        public Vec2f StartMouse, ScreenCentre;
        /// <summary>
        /// Ring seen edge-on: the turn is the screen angle of the mouse about the projected centre instead.
        /// </summary>
        public bool ScreenMode;
        public string Readout = "";
        /// <summary>The ring left by the Align rows: a turn about a world axis (<see cref="Dir"/>), not about one of the bodies' own.</summary>
        public bool WorldRing;
        /// <summary>The directions this handle moves along (an arrow: one; a square or the dot: two or three), each a unit vector.</summary>
        public Vec3d[] Along = Array.Empty<Vec3d>();
        /// <summary>The origin is what is dragged; Whole is the move at the press (it does not change while the origin moves).</summary>
        public bool Origin;
        public Mat4d Whole = Mat4d.Identity;
    }

    private GizmoDrag? _gizmoDrag;
    private GizmoPart _gizmoHover;
    /// <summary>
    /// A press on a handle while a click in the view is being waited for (the origin, an Align pick): it becomes a
    /// drag of the handle once the mouse has moved, and let go where it was pressed it is the click, on what lies
    /// under the handle (a hole the arrow lies across).
    /// </summary>
    private (GizmoPart Part, Vec2f At)? _gizmoPending;
    /// <summary>Free Move pivot as last worked out, keyed by feature, bodies and copy flag.</summary>
    private (string Key, Vec3d Pivot)? _gizmoPivot;
    /// <summary>Screen geometry of the handles as last drawn (hit testing): arrows/arcs as polylines, planes as quads.</summary>
    private readonly List<(GizmoPart Part, Vec2f[] Pts, bool Closed)> _gizmoShapes = new();
    private Vec2f? _gizmoCentreScreen;
    /// <summary>What each handle drawn moves along: an arrow its direction, a square its two, the dot its two or three; a ring its axis.</summary>
    private readonly Dictionary<GizmoPart, Vec3d[]> _gizmoAlong = new();
    private bool _gizmoWorldRing;
    private static readonly Col GizmoOther = Col.Hex("#8A5BD6"), GizmoOrigin = Col.Hex("#E8912D");

    private static readonly Col GizmoX = Col.Hex("#E0453A"), GizmoY = Col.Hex("#3FA34D"), GizmoZ = Col.Hex("#2F7FE0");

    /// <summary>
    /// The Move handles as last drawn, for a test to count and to drag: each by its name (AxisX.., PlaneXY.., RotX..,
    /// Centre), a point on it on the screen, and what it moves along (an arrow's direction, a ring's axis).
    /// </summary>
    internal IReadOnlyList<(string Part, Vec2f At, Vec3d[] Along)> MoveHandles
    {
        get
        {
            var list = new List<(string, Vec2f, Vec3d[])>();
            foreach (var (part, pts, closed) in _gizmoShapes)
            {
                // A square by its middle; an arrow three quarters of the way to its tip; a ring by its grab dot.
                Vec2f at = closed ? new Vec2f(pts.Average(p => p.X), pts.Average(p => p.Y)) : pts.Length == 2 ? pts[0] + (pts[1] - pts[0]) * 0.75f : pts[pts.Length / 2];
                list.Add((part.ToString(), at, _gizmoAlong.TryGetValue(part, out var along) ? along : Array.Empty<Vec3d>()));
            }
            if (_gizmoCentreScreen is { } c && _gizmoAlong.ContainsKey(GizmoPart.Centre)) list.Add(("Centre", c, _gizmoAlong[GizmoPart.Centre]));
            return list;
        }
    }

    private MoveFeature? GizmoFeature =>
        Wb.Session.ActiveSketch == null && Wb.Dialog.Session is { IsOpen: true, Feature: MoveFeature { Bodies.Count: > 0 } mf } ? mf : null;

    private static double Val(Core.Expressions.Expr e) => double.IsNaN(e.Value) ? 0 : e.Value;
    private static Vec3d Translation(MoveFeature mf) => new(Val(mf.Dx), Val(mf.Dy), Val(mf.Dz));
    /// <summary>Free Move X/Y/Z angles (radians).</summary>
    private static (double X, double Y, double Z) Angles(MoveFeature mf) => (Val(mf.Rx), Val(mf.Ry), Val(mf.Rz));
    private static Vec3d Unit(int i) => (i % 3) switch { 0 => Vec3d.UnitX, 1 => Vec3d.UnitY, _ => Vec3d.UnitZ };
    private static Col GizmoCol(int i) => i switch { 0 => GizmoX, 1 => GizmoY, _ => GizmoZ };

    /// <summary>Centre of the bodies' boxes as the viewport shows them now (world).</summary>
    private Vec3d? BodiesCentre(MoveFeature mf)
    {
        var s = Wb.Session;
        var pose = CurrentPose();
        var box = Box3d.Empty;
        foreach (var k in mf.Bodies)
        {
            var b = s.State.Body(k);
            if (b == null) continue;
            box.Add(AssemblyPose.MeshBounds(b.Mesh(s.Kernel, s.Evaluator.Tessellation)).Transformed(pose.World(b.ComponentId)));
        }
        return box.IsEmpty ? null : box.Center;
    }

    /// <summary>
    /// Point the Free Move angles turn about: the bodies' centre before the move. While the angles are zero it is worked
    /// out again (bodies may change) and stored in the feature, so typed or dragged angles turn about what the handles show.
    /// </summary>
    private Vec3d? FreePivot(MoveFeature mf)
    {
        // An origin put somewhere by hand stays there.
        if (mf.OriginSet && mf.Pivot is { } own) return own;
        var key = mf.Id + "|" + string.Join(",", mf.Bodies) + "|" + mf.Copy + "|" + mf.AlignRows.Count;
        if (_gizmoPivot is { } cached && cached.Key == key) return mf.Pivot ?? cached.Pivot;
        var (x, y, z) = Angles(mf);
        Vec3d unturned;
        if (mf.AlignRows.Count > 0)
        {
            // With Align rows the bodies shown are where the rows have put them: the centre is taken from the bodies
            // as they are before the move, as the feature itself takes it.
            var s = Wb.Session;
            try { unturned = mf.DefaultPivot(new Core.Eval.EvalContext(s.Kernel, s.Doc, s.InputState, mf, s.Result?.Parameters ?? Core.Eval.ParameterTable.Build(s.Doc), s.Evaluator.Tessellation)); }
            catch (FeatureException) { return null; }
        }
        else
        {
            if (BodiesCentre(mf) is not { } c) return null;
            unturned = mf.Copy ? c : c - Translation(mf);
        }
        Vec3d pivot;
        if (Math.Abs(x) < 1e-12 && Math.Abs(y) < 1e-12 && Math.Abs(z) < 1e-12) { pivot = unturned; mf.Pivot = pivot; }
        else pivot = mf.Pivot ?? unturned; // already turned: keep the centre it turns about
        _gizmoPivot = (key, pivot);
        return pivot;
    }

    /// <summary>Where the handles sit: Free Move — the pivot plus the distances; Rotate — on the bodies (a copy: the originals plus the distances).</summary>
    private Vec3d? GizmoCentre(MoveFeature mf)
    {
        var t = Translation(mf);
        if (mf.Type == MoveType.FreeMove)
        {
            if (FreePivot(mf) is not { } p) return null;
            // With Align rows the origin is where the rows and the values together have brought it.
            return mf.AlignRows.Count > 0 && mf.Solved is { } solved ? solved.Transform.TransformPoint(p) : p + t;
        }
        if (BodiesCentre(mf) is not { } c) return null;
        return mf.Copy ? c + t : c;
    }

    private static (Vec3d Dir, Vec3d U, Vec3d V, Col Col) GizmoAxis(int i) => (Unit(i), Unit(i + 1), Unit(i + 2), GizmoCol(i));

    private void DrawMoveGizmo()
    {
        _gizmoShapes.Clear();
        _gizmoCentreScreen = null;
        var mf = GizmoFeature;
        if (mf == null) { _gizmoDrag = null; _gizmoPivot = null; return; }
        if (GizmoCentre(mf) is not { } c) return;
        var cs = Camera.Project(c);
        if (!cs.Visible) return;
        // Arrow length 120 px at the centre's depth: the handles keep their screen size at any zoom.
        var len = 120 * Camera.PixelSize(c);
        var turning = _gizmoDrag is { Part: >= GizmoPart.RotX and <= GizmoPart.RotZ };
        Col Hl(GizmoPart part, Col col) => _gizmoHover == part || _gizmoDrag?.Part == part ? T.Preselect : col;
        Vec2f S(Vec3d p) => Camera.Project(p).Screen;

        // What can move: everything; or what the Align rows leave; or, while the origin is being moved, the origin
        // (anywhere, and no turning).
        bool origin = MoveRows.OriginMode && mf.Type == MoveType.FreeMove;
        var freedom = origin || mf.Type != MoveType.FreeMove || mf.AlignRows.Count == 0 ? MoveFreedom.All : mf.Solved?.Freedom ?? MoveFreedom.All;
        int turns = origin || mf.Type != MoveType.FreeMove ? 0 : freedom.Turns;
        var axes = freedom.Slide;
        bool world = axes.Count == 3;
        _gizmoAlong.Clear();
        _gizmoWorldRing = turns == 1;
        // An arrow along a world axis keeps that axis's colour; any other direction has one of its own.
        Col AxisCol(Vec3d d) => origin ? GizmoOrigin : Math.Abs(d.X) > 1 - 1e-9 ? GizmoX : Math.Abs(d.Y) > 1 - 1e-9 ? GizmoY : Math.Abs(d.Z) > 1 - 1e-9 ? GizmoZ : GizmoOther;

        // Plane squares (coloured by their normal), under the arrows; hidden while turning.
        if (!turning)
            for (int i = 0; i < (world ? 3 : axes.Count == 2 ? 1 : 0); i++)
            {
                // All three world planes; or the one plane the rows leave.
                Vec3d u = world ? Unit(i + 1) : axes[0], v = world ? Unit(i + 2) : axes[1];
                var normal = world ? Unit(i) : Vec3d.Cross(u, v).Normalized();
                var col = AxisCol(normal);
                var part = world ? (GizmoPart)((int)GizmoPart.PlaneYZ + i) : GizmoPart.PlaneXY;
                // Each square spans 20–40% of the arrow length along the plane's two axes.
                double a = 0.2 * len, b = 0.4 * len;
                var q = new[] { S(c + u * a + v * a), S(c + u * b + v * a), S(c + u * b + v * b), S(c + u * a + v * b) };
                if (Area(q) < 40) continue; // seen edge-on
                P.FillPolygon(q, Hl(part, col).WithAlpha(_gizmoHover == part ? 150 : 90));
                P.Polyline(q, 1.2f, Hl(part, col), closed: true);
                _gizmoShapes.Add((part, q, true));
                _gizmoAlong[part] = new[] { u, v };
            }
        // Rotation rings (Free Move): a quarter arc between the ring's two other axes, turned with the bodies (local).
        // With one turn left by the rows: the one ring about its axis.
        if (turns > 0)
        {
            var (ax, ay, az) = Angles(mf);
            var frame = MoveFeature.FreeRotation(ax, ay, az);
            var r = 0.68 * len;
            for (int i = 0; i < 3; i++)
            {
                var part = (GizmoPart)((int)GizmoPart.RotX + i);
                if (turns == 1 && i != 2) continue;
                if (turning && _gizmoDrag!.Part != part) continue;
                Vec3d n, u, v; Col col;
                if (turns == 1)
                {
                    n = freedom.TurnAxis; u = n.AnyPerpendicular().Normalized(); v = Vec3d.Cross(n, u).Normalized();
                    col = AxisCol(n);
                }
                else
                {
                    n = frame.Rotate(Unit(i)); u = frame.Rotate(Unit(i + 1)); v = frame.Rotate(Unit(i + 2));
                    col = GizmoCol(i);
                }
                if (_gizmoDrag is { } dd && dd.Part == part && !dd.ScreenMode) DrawDial(c, n, dd, r, col);
                var pts = new Vec2f[13];
                for (int k = 0; k <= 12; k++)
                {
                    // 13 points from 12° to 78° between the ring's two other (turned) axes; the middle one carries a
                    // grab dot.
                    var t = MathX.Rad(12 + 66.0 * k / 12);
                    pts[k] = S(c + (u * Math.Cos(t) + v * Math.Sin(t)) * r);
                }
                if (PolyLength(pts) < 25) continue; // seen edge-on
                var hc = Hl(part, col);
                P.Polyline(pts, 5f, Col.White.WithAlpha(190));
                P.Polyline(pts, 3f, hc);
                P.FillCircle(pts[6], 5, Col.White); P.FillCircle(pts[6], 3.6f, hc);
                _gizmoShapes.Add((part, pts, false));
                _gizmoAlong[part] = new[] { n };
            }
        }
        // Axis arrows (the distances): world X/Y/Z, or the slides the rows leave; hidden while turning.
        if (!turning)
            for (int i = 0; i < axes.Count; i++)
            {
                var n = axes[i]; var col = AxisCol(n);
                var part = (GizmoPart)((int)GizmoPart.AxisX + i);
                var a = cs.Screen; var tip = S(c + n * len);
                if ((tip - a).Length < 14) continue; // pointing at the camera
                var hc = Hl(part, col);
                P.Line(a, tip, 5.5f, Col.White.WithAlpha(190));
                P.Line(a, tip, _gizmoHover == part ? 4f : 3f, hc);
                Arrowhead(a, tip, hc);
                _gizmoShapes.Add((part, new[] { a, tip }, false));
                _gizmoAlong[part] = new[] { n };
            }
        // No dot when nothing, or one line only, is left to slide along.
        if (axes.Count < 2)
        {
            if (axes.Count == 0 && turns == 0) { P.FillCircle(cs.Screen, 5, Col.Hex("#30363D")); P.FillCircle(cs.Screen, 3, Col.Hex("#F2F2F2")); }
            DrawGizmoReadout();
            return;
        }
        _gizmoAlong[GizmoPart.Centre] = world ? new[] { Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ } : new[] { axes[0], axes[1] };
        // Centre: free move in the screen plane.
        var cc = Hl(GizmoPart.Centre, origin ? GizmoOrigin : Col.Hex("#F2F2F2"));
        P.FillCircle(cs.Screen, 7, Col.Hex("#30363D")); P.FillCircle(cs.Screen, 5, cc);
        _gizmoCentreScreen = cs.Screen;
        DrawGizmoReadout();
    }

    /// <summary>Value of the drag next to the cursor.</summary>
    private void DrawGizmoReadout()
    {
        if (_gizmoDrag is { Readout.Length: > 0 } d)
        {
            var m2 = P.MeasureText(d.Readout, FontSize.Small);
            var br = new Rect(Ui.In.Mouse.X + 16, Ui.In.Mouse.Y + 14, m2.X + 12, 20);
            P.FillRoundRect(br, 4, T.FloatingPanel); P.StrokeRoundRect(br, 4, 1, T.PanelBorder);
            P.TextIn(d.Readout, br.Inset(6, 0), T.Text, HAlign.Left, FontSize.Small);
        }
    }

    /// <summary>Fusion-style protractor while a ring is dragged: the full circle with 15° ticks and the turn so far as a wedge.</summary>
    private void DrawDial(Vec3d c, Vec3d n, GizmoDrag d, double r, Col col)
    {
        // Basis of the ring plane with e1 through the press point, so angle 0 is where the drag started.
        var e1 = (d.V0 - n * Vec3d.Dot(d.V0, n)).Normalized();
        var e2 = Vec3d.Cross(n, e1);
        Vec2f At(double ang, double rad) => Camera.Project(c + (e1 * Math.Cos(ang) + e2 * Math.Sin(ang)) * rad).Screen;
        var circle = new Vec2f[73];
        for (int k = 0; k <= 72; k++) circle[k] = At(2 * Math.PI * k / 72, r);
        P.Polyline(circle, 3f, Col.White.WithAlpha(150));
        P.Polyline(circle, 1.4f, col.WithAlpha(220));
        for (int k = 0; k < 24; k++)
        {
            var ang = 2 * Math.PI * k / 24;
            // Ticks every 15°, longer every 30° and longest every 90°.
            var inner = k % 6 == 0 ? 0.84 : k % 2 == 0 ? 0.9 : 0.94;
            P.Line(At(ang, r * inner), At(ang, r), k % 6 == 0 ? 1.6f : 1f, col.WithAlpha(200));
        }
        if (Math.Abs(d.Shown) > 1e-9)
        {
            // The wedge from angle 0 to the turn so far, one point per 3°.
            int steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(d.Shown) / MathX.Rad(3)));
            var wedge = new Vec2f[steps + 2];
            wedge[0] = Camera.Project(c).Screen;
            for (int k = 0; k <= steps; k++) wedge[k + 1] = At(d.Shown * k / steps, r);
            P.FillPolygon(wedge, col.WithAlpha(60));
            P.Line(wedge[0], wedge[1], 1.4f, col.WithAlpha(200));
            P.Line(wedge[0], wedge[^1], 2f, col);
        }
    }

    /// <summary>Area of a screen polygon in px² (shoelace formula).</summary>
    private static float Area(Vec2f[] q)
    {
        float a = 0;
        for (int i = 0; i < q.Length; i++) { var p = q[i]; var n = q[(i + 1) % q.Length]; a += p.X * n.Y - n.X * p.Y; }
        return Math.Abs(a) / 2;
    }

    private static float PolyLength(Vec2f[] pts)
    {
        float l = 0;
        for (int i = 1; i < pts.Length; i++) l += (pts[i] - pts[i - 1]).Length;
        return l;
    }

    /// <summary>Distance from <paramref name="p"/> to segment ab (the projection is clamped to the ends).</summary>
    private static float SegmentDistance(Vec2f p, Vec2f a, Vec2f b)
    {
        var ab = b - a; var ap = p - a;
        var l2 = ab.X * ab.X + ab.Y * ab.Y;
        var t = l2 < 1e-6f ? 0 : Math.Clamp((ap.X * ab.X + ap.Y * ab.Y) / l2, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    /// <summary>Even-odd point-in-polygon test (crossings of a horizontal ray).</summary>
    private static bool InsidePolygon(Vec2f p, Vec2f[] q)
    {
        bool inside = false;
        for (int i = 0, j = q.Length - 1; i < q.Length; j = i++)
            if ((q[i].Y > p.Y) != (q[j].Y > p.Y) && p.X < (q[j].X - q[i].X) * (p.Y - q[i].Y) / (q[j].Y - q[i].Y) + q[i].X) inside = !inside;
        return inside;
    }

    /// <summary>Handle under the mouse: the centre, then a plane square (unless right on a line), then the nearest arrow or arc within 7 px.</summary>
    private GizmoPart GizmoHit(Vec2f mouse)
    {
        if (_gizmoCentreScreen is { } cs && (mouse - cs).Length <= 9) return GizmoPart.Centre;
        GizmoPart best = GizmoPart.None; float bestD = 7;
        foreach (var (part, pts, closed) in _gizmoShapes)
        {
            if (closed) continue;
            for (int i = 1; i < pts.Length; i++)
            {
                var d = SegmentDistance(mouse, pts[i - 1], pts[i]);
                if (d < bestD) { bestD = d; best = part; }
            }
        }
        // Inside a plane square wins unless the pointer is right on an arrow or arc (the squares sit between them).
        foreach (var (part, pts, closed) in _gizmoShapes)
            if (closed && InsidePolygon(mouse, pts) && bestD > 3.5f) return part;
        return best;
    }

    /// <summary>Move/Copy handles: hover, press and drag. Returns true when it used the mouse.</summary>
    private bool HandleMoveGizmo(bool over, Vec2f mouse)
    {
        var inp = Ui.In;
        var mf = GizmoFeature;
        if (mf == null) { _gizmoDrag = null; _gizmoPending = null; _gizmoHover = GizmoPart.None; return false; }
        if (_gizmoPending is { } pending)
        {
            if (!inp.Down[0])
            {
                _gizmoPending = null;
                if (Wb.RowPick is { } rowPick && PickAt(mouse) is { } under)
                    rowPick(under, p => Camera.Project(p) is { Visible: true } on ? (on.Screen - mouse).Length : double.MaxValue);
                Wb.RequestRedraw();
            }
            else if ((mouse - pending.At).Length >= 4) { _gizmoPending = null; StartGizmoDrag(mf, pending.Part, pending.At); }
            inp.MouseConsumed = true;
            return true;
        }
        if (_gizmoDrag != null)
        {
            if (!inp.Down[0]) { _gizmoDrag = null; Wb.RequestRedraw(); }
            else UpdateGizmoDrag(mf, mouse);
            inp.MouseConsumed = true;
            Wb.Platform.SetCursor(UiCursor.Move);
            return true;
        }
        var hit = over ? GizmoHit(mouse) : GizmoPart.None;
        if (hit != _gizmoHover) { _gizmoHover = hit; Wb.RequestRedraw(); }
        if (hit == GizmoPart.None) return false;
        Wb.Platform.SetCursor(UiCursor.Move);
        bool originHint = MoveRows.OriginMode && mf.Type == MoveType.FreeMove, rows = mf.AlignRows.Count > 0 && !originHint;
        Wb.Hint = hit switch
        {
            _ when originHint => "Drag to move the origin (the bodies stay still) · or click a corner, a hole, an edge or a face to put it there · Shift: whole mm",
            GizmoPart.AxisX or GizmoPart.AxisY or GizmoPart.AxisZ => rows ? "Drag to slide the way the Align rows leave free · Shift: whole mm" : $"Drag to move along {AxisName(hit)} · Shift: whole mm",
            GizmoPart.PlaneYZ or GizmoPart.PlaneXZ or GizmoPart.PlaneXY => rows ? "Drag to slide in the plane the Align rows leave free · Shift: whole mm" : $"Drag to move in the {AxisName(hit)} plane · Shift: whole mm",
            GizmoPart.Centre => rows ? "Drag to slide in the plane the Align rows leave free · Shift: whole mm" : "Drag to move freely (in the screen plane) · Shift: whole mm",
            _ => _gizmoWorldRing ? "Drag to turn about the axis the Align rows leave free · Shift: 15° steps" : $"Drag to turn about the bodies' {AxisName(hit)} axis · Shift: 15° steps",
        };
        if (inp.Pressed[0])
        {
            if (Wb.RowPick != null) _gizmoPending = (hit, mouse); else StartGizmoDrag(mf, hit, mouse);
            inp.MouseConsumed = true;
        }
        return true;
    }

    private static string AxisName(GizmoPart p) => p switch
    {
        GizmoPart.AxisX or GizmoPart.RotX => "X",
        GizmoPart.AxisY or GizmoPart.RotY => "Y",
        GizmoPart.AxisZ or GizmoPart.RotZ => "Z",
        GizmoPart.PlaneYZ => "YZ",
        GizmoPart.PlaneXZ => "XZ",
        GizmoPart.PlaneXY => "XY",
        _ => "",
    };

    private void StartGizmoDrag(MoveFeature mf, GizmoPart part, Vec2f mouse)
    {
        if (GizmoCentre(mf) is not { } c) return;
        if (!_gizmoAlong.TryGetValue(part, out var along)) return;
        var d = new GizmoDrag { Part = part, Centre = c, T0 = Translation(mf), StartMouse = mouse, Along = along };
        d.Origin = MoveRows.OriginMode && mf.Type == MoveType.FreeMove;
        // (The move as it stands: moving the origin leaves it as it is, so this holds for the whole drag.)
        if (d.Origin) d.Whole = mf.Solved?.Transform ?? Mat4d.Identity;
        var ray = Camera.RayAt(mouse);
        switch (part)
        {
            case GizmoPart.AxisX: case GizmoPart.AxisY: case GizmoPart.AxisZ:
                d.Dir = along[0];
                d.Param0 = AxisParam(ray, c, d.Dir);
                break;
            case GizmoPart.PlaneYZ: case GizmoPart.PlaneXZ: case GizmoPart.PlaneXY: case GizmoPart.Centre:
                // A square drags on the plane through the centre that its two directions span; the centre dot on the
                // plane facing the camera, or (two slides left by the rows) on the plane they span.
                d.Dir = along.Length == 3 ? Camera.Back : Vec3d.Cross(along[0], along[1]).Normalized();
                if (!new Plane3d(c, d.Dir).Intersect(ray, out var t)) return;
                d.Start = ray.At(t);
                break;
            default:
                if (mf.Type != MoveType.FreeMove) return;
                var (ax, ay, az) = Angles(mf);
                d.Ring = part - GizmoPart.RotX;
                d.Q0 = MoveFeature.FreeRotation(ax, ay, az);
                d.WorldRing = _gizmoWorldRing;
                d.Dir = d.WorldRing ? along[0] : d.Q0.Rotate(Unit(d.Ring));
                d.Start0 = d.Prev = (ax, ay, az);
                d.ScreenCentre = Camera.Project(c).Screen;
                // Ring plane nearly edge-on (the view ray within about 11.5° of the plane): hits on it would be
                // unstable, so the turn is measured in screen space.
                d.ScreenMode = Math.Abs(Vec3d.Dot(ray.Direction, d.Dir)) < 0.2;
                if (!d.ScreenMode && new Plane3d(c, d.Dir).Intersect(ray, out var tr)) d.V0 = ray.At(tr) - c;
                else d.ScreenMode = true;
                if (d.V0.Length < 1e-9) d.ScreenMode = true;
                break;
        }
        _gizmoDrag = d;
    }

    private void UpdateGizmoDrag(MoveFeature mf, Vec2f mouse)
    {
        var d = _gizmoDrag!;
        var ray = Camera.RayAt(mouse);
        bool changed = false;
        if (d.Part is >= GizmoPart.RotX and <= GizmoPart.RotZ)
        {
            double angle;
            if (!d.ScreenMode && new Plane3d(d.Centre, d.Dir).Intersect(ray, out var t))
            {
                var v1 = ray.At(t) - d.Centre;
                // Signed angle from V0 to the current hit about the ring axis (atan2 of the cross and dot products),
                // −π..π.
                angle = Math.Atan2(Vec3d.Dot(Vec3d.Cross(d.V0, v1), d.Dir), Vec3d.Dot(d.V0, v1));
            }
            else
            {
                var a0 = d.StartMouse - d.ScreenCentre; var a1 = mouse - d.ScreenCentre;
                // Screen angle from the press to the mouse about the projected centre: negated because screen y points
                // down, and signed by whether the axis faces the camera.
                angle = -Math.Atan2(a0.X * a1.Y - a0.Y * a1.X, a0.X * a1.X + a0.Y * a1.Y) * Math.Sign(Vec3d.Dot(d.Dir, Camera.Back) + 1e-9);
            }
            // Unwrap: add the change since the last frame, taken in −π..π, so turns past ±180° keep counting.
            var delta = angle - d.LastAngle;
            if (delta > Math.PI) delta -= 2 * Math.PI; else if (delta < -Math.PI) delta += 2 * Math.PI;
            d.Accum += delta; d.LastAngle = angle;
            // The turn snaps to 1° (Shift: 15°).
            var stepDeg = Ui.In.Shift ? 15.0 : 1.0;
            var turned = Math.Round(MathX.Deg(d.Accum) / stepDeg) * stepDeg;
            d.Shown = MathX.Rad(turned);
            // Turn about the bodies' own axis (right-multiply), or about the world axis the rows leave (left-multiply),
            // then read the result back as X/Y/Z angles.
            var q = (d.WorldRing ? Quatd.FromAxisAngle(d.Dir, d.Shown) * d.Q0 : d.Q0 * Quatd.FromAxisAngle(Unit(d.Ring), d.Shown)).Normalized();
            var (nx, ny, nz) = MoveFeature.FreeAngles(q, d.Prev.X, d.Prev.Y, d.Prev.Z);
            double Clean(double v) => Math.Round(MathX.Deg(v), 3);
            var vals = new[] { Clean(nx), Clean(ny), Clean(nz) };
            var start = new[] { d.Start0.X, d.Start0.Y, d.Start0.Z };
            d.Prev = (MathX.Rad(vals[0]), MathX.Rad(vals[1]), MathX.Rad(vals[2]));
            for (int i = 0; i < 3; i++) changed |= SetAngle(mf, i, vals[i]);
            // Only its own angle changed (the usual case): show that angle; else the turn.
            bool own = !d.WorldRing && Enumerable.Range(0, 3).All(i => i == d.Ring || Math.Abs(vals[i] - Clean(start[i])) < 1e-6);
            d.Readout = own ? $"{AxisName(d.Part)} {Fmt(vals[d.Ring], 2)}°" : d.WorldRing ? $"turn {Fmt(turned, 2)}°" : $"{AxisName(d.Part)} turn {Fmt(turned, 2)}°";
        }
        else
        {
            // Distances snap to 0.1 mm (Shift: whole mm).
            var step = Ui.In.Shift ? 1.0 : 0.1;
            double Snap(double v) => Math.Round(v / step) * step;
            Vec3d delta;
            // Arrow: travel along its axis. Square or centre: offset of the plane hit from the press point.
            if (d.Part is >= GizmoPart.AxisX and <= GizmoPart.AxisZ) delta = d.Dir * (AxisParam(ray, d.Centre, d.Dir) - d.Param0);
            else
            {
                if (!new Plane3d(d.Centre, d.Dir).Intersect(ray, out var t)) return;
                delta = ray.At(t) - d.Start;
            }
            // Only along what this handle moves along, each part rounded to the step.
            // (Along a world axis the value itself lands on the step, as it always did: 12.3, not 12.34 + 0.1s.)
            var moved = Vec3d.Zero;
            var from = d.Origin ? d.Centre : d.T0;
            foreach (var a in d.Along)
            {
                double along = Vec3d.Dot(delta, a), at = Vec3d.Dot(from, a);
                bool axis = Math.Abs(a.X) > 1 - 1e-9 || Math.Abs(a.Y) > 1 - 1e-9 || Math.Abs(a.Z) > 1 - 1e-9;
                moved += a * (axis ? Snap(at + along) - at : Snap(along));
            }
            // Only the components this handle can change are written; the others keep their text.
            bool mx = d.Along.Any(a => Math.Abs(a.X) > 1e-9), my = d.Along.Any(a => Math.Abs(a.Y) > 1e-9), mz = d.Along.Any(a => Math.Abs(a.Z) > 1e-9);
            if (d.Origin)
            {
                // The origin goes there (kept as the point before the move that the move brings there); the bodies stay.
                var to = d.Whole.Inverse().TransformPoint(d.Centre + moved);
                if (mf.Pivot is not { } was || !was.ApproxEquals(to, 1e-9)) { MoveRows.SetOrigin(Wb, mf, to); changed = true; }
            }
            else
            {
                var tNew = d.T0 + moved;
                if (mx) changed |= SetLen(mf, 0, tNew.X);
                if (my) changed |= SetLen(mf, 1, tNew.Y);
                if (mz) changed |= SetLen(mf, 2, tNew.Z);
            }
            // The readout is in the design's display unit (the feature's stored values stay in mm).
            var unit = Wb.Session.Doc.DisplayLengthUnit;
            var k = Util.Units.Get(unit).ToBase; var dec = unit == "mm" ? 2 : 4;
            var name = Math.Abs(d.Dir.X) > 1 - 1e-9 ? "X" : Math.Abs(d.Dir.Y) > 1 - 1e-9 ? "Y" : Math.Abs(d.Dir.Z) > 1 - 1e-9 ? "Z" : "slide";
            d.Readout = d.Along.Length == 1
                ? $"{(d.Origin ? "origin " : "")}{name} {Fmt(Vec3d.Dot(moved, d.Dir) / k, dec)} {unit}"
                : $"{(d.Origin ? "origin " : "")}Δ {Fmt(moved.X / k, dec)}, {Fmt(moved.Y / k, dec)}, {Fmt(moved.Z / k, dec)} {unit}";
        }
        if (changed) Wb.Dialog.Session?.Preview();
        Wb.RequestRedraw();
    }

    private static string Fmt(double v, int decimals)
    {
        var r = Math.Round(v, decimals);
        if (r == 0) r = 0;
        return r.ToString("0." + new string('#', decimals), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Writes X/Y/Z Distance (i = 0/1/2) as "n mm" (keeping its model parameter); true when the text changed.</summary>
    private static bool SetLen(MoveFeature mf, int i, double mm)
    {
        var e = i == 0 ? mf.Dx : i == 1 ? mf.Dy : mf.Dz;
        var text = Fmt(mm, 3) + " mm";
        if (e.Text == text) return false;
        var ne = e.WithText(text);
        ne.Value = mm;
        if (i == 0) mf.Dx = ne; else if (i == 1) mf.Dy = ne; else mf.Dz = ne;
        return true;
    }

    /// <summary>Writes X/Y/Z Angle (i = 0/1/2) as "n deg" (keeping its model parameter); true when the text changed.</summary>
    private static bool SetAngle(MoveFeature mf, int i, double deg)
    {
        var e = i == 0 ? mf.Rx : i == 1 ? mf.Ry : mf.Rz;
        var text = Fmt(deg, 3) + " deg";
        if (e.Text == text) return false;
        var ne = e.WithText(text);
        ne.Value = MathX.Rad(deg);
        if (i == 0) mf.Rx = ne; else if (i == 1) mf.Ry = ne; else mf.Rz = ne;
        return true;
    }
}
