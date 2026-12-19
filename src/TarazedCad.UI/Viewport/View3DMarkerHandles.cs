using TarazedCad.Core.Registry;
using TarazedCad.Mathematics;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>
/// X/Y/Z handles on the selected ball of an add-on workspace (a placed probe), like those of a component being moved:
/// an arrow along each axis and a square for each plane, in the axes' colours, starting just outside the ball. An
/// arrow moves the ball along its axis only, a square in its plane only; the ball follows the mouse while it is
/// dragged, with the coordinates it would get beside the cursor, and where it is let go its own command
/// (<see cref="ViewMarker.MoveOp"/>) puts it there: one undo step. Esc while dragging leaves it where it was.
/// The ball itself can still be grabbed and slid about (<see cref="ViewMarker.DragOp"/>).
/// </summary>
public sealed partial class View3DEditor
{
    private sealed class MarkerMove
    {
        public GizmoPart Part;
        public ViewMarker Marker = null!;
        /// <summary>Dir: the arrow's axis or the square's normal. Start: where the press ray met the square's plane.</summary>
        public Vec3d Dir, Start;
        /// <summary>Arrows: the place along the axis nearest the press ray (mm from the ball).</summary>
        public double Param0;
        /// <summary>Where the ball stands now, while dragged (model mm).</summary>
        public Vec3d At;
        public string Readout = "";
    }

    private MarkerMove? _markerMove;
    private GizmoPart _markerHandleHover;
    /// <summary>The ball that carries the handles this frame, and the handles as drawn (for the hit test).</summary>
    private ViewMarker? _handleMarker;
    private readonly List<(GizmoPart Part, Vec2f[] Pts, bool Closed)> _markerHandleShapes = new();

    /// <summary>The same ball as last frame's (balls are made afresh each frame: its place and label say which it is).</summary>
    private static bool SameMarker(ViewMarker a, ViewMarker b) => a.At == b.At && a.Label == b.Label && a.MoveOp == b.MoveOp;

    /// <summary>Where a ball is drawn: its own place, or where it is being dragged to by a handle.</summary>
    private Vec3d MarkerPlace(ViewMarker m) => _markerMove is { } mv && SameMarker(mv.Marker, m) ? mv.At : m.At;

    /// <summary>Handles are shown only when nothing else has the view: no dialog, no command picking, no sketch, no navigation tool.</summary>
    private bool MarkerHandlesAllowed
    {
        get { var s = Wb.Session; return s.ActiveEdit == null && s.ActiveModal == null && s.ActiveSketch == null && _navTool == NavTool.None; }
    }

    private void DrawMarkerHandles()
    {
        _markerHandleShapes.Clear();
        _handleMarker = null;
        if (!MarkerHandlesAllowed) { _markerMove = null; return; }
        // The selected ball that can be moved: one at most.
        (ViewMarker Marker, Vec2f At, float Radius)? found = null;
        foreach (var x in _markers)
            if (x.Marker is { Strong: true, MoveOp: not null }) found = x;
        if (found is not { } sel) { _markerMove = null; return; }
        if (_markerMove != null && !SameMarker(_markerMove.Marker, sel.Marker)) _markerMove = null;
        _handleMarker = sel.Marker;
        var c = MarkerPlace(sel.Marker);
        double px = Camera.PixelSize(c);
        // From just outside the ball, 78 px long: the handles keep their size on screen at any zoom.
        double r0 = (sel.Radius + 6) * px, len = r0 + 78 * px;
        Col Hl(GizmoPart part, Col col) => _markerHandleHover == part || _markerMove?.Part == part ? T.Preselect : col;
        Vec2f S(Vec3d p) => Camera.Project(p).Screen;
        // While one handle is dragged only that one is drawn.
        bool Shown(GizmoPart part) => _markerMove == null || _markerMove.Part == part;

        // Where the ball stood before this drag: a thin ring, and a line from there.
        if (_markerMove is { } moving && (moving.At - moving.Marker.At).Length > 1e-9)
        {
            var was = S(moving.Marker.At);
            P.StrokeCircle(was, sel.Radius, 1, Col.White.WithAlpha(0.9f));
            P.Line(was, S(c), 1, Col.White.WithAlpha(0.9f));
        }
        // Plane squares, coloured by the axis they do not move along, between the two arrows of their plane.
        for (int i = 0; i < 3; i++)
        {
            var (_, u, v, col) = GizmoAxis(i);
            var part = (GizmoPart)((int)GizmoPart.PlaneYZ + i);
            if (!Shown(part)) continue;
            double a = r0 + 10 * px, b = r0 + 30 * px;
            var q = new[] { S(c + u * a + v * a), S(c + u * b + v * a), S(c + u * b + v * b), S(c + u * a + v * b) };
            if (Area(q) < 40) continue; // seen edge-on
            P.FillPolygon(q, Hl(part, col).WithAlpha(_markerHandleHover == part ? 170 : 110));
            P.Polyline(q, 1.2f, Hl(part, col), closed: true);
            _markerHandleShapes.Add((part, q, true));
        }
        // Axis arrows, each named at its tip.
        for (int i = 0; i < 3; i++)
        {
            var (n, _, _, col) = GizmoAxis(i);
            var part = (GizmoPart)((int)GizmoPart.AxisX + i);
            if (!Shown(part)) continue;
            Vec2f from = S(c + n * r0), tip = S(c + n * len);
            if ((tip - from).Length < 12) continue; // pointing at the camera
            var hc = Hl(part, col);
            P.Line(from, tip, 5.5f, Col.White.WithAlpha(190));
            P.Line(from, tip, _markerHandleHover == part ? 4f : 3f, hc);
            Arrowhead(from, tip, hc);
            var dir = (tip - from) * (1f / (tip - from).Length);
            P.TextIn(AxisName(part), new Rect(tip.X + dir.X * 12 - 8, tip.Y + dir.Y * 12 - 8, 16, 16), hc, HAlign.Center, FontSize.Small);
            _markerHandleShapes.Add((part, new[] { from, tip }, false));
        }
        // The ball's label, where no handle is in its way: right of the ball, else left of it, under it, over it.
        if (sel.Marker.Label is { Length: > 0 } label && _markerMove == null)
        {
            var size = P.MeasureText(label, FontSize.Small);
            float w = size.X + 12, gap = sel.Radius + 8;
            var at = sel.At;
            var places = new[]
            {
                new Rect(MathF.Round(at.X + gap), MathF.Round(at.Y - 10), w, 20), new Rect(MathF.Round(at.X - gap - w), MathF.Round(at.Y - 10), w, 20),
                new Rect(MathF.Round(at.X - w / 2), MathF.Round(at.Y + gap), w, 20), new Rect(MathF.Round(at.X - w / 2), MathF.Round(at.Y - gap - 20), w, 20),
            };
            // Free of the handles: no point along an arrow or round a square (one every few pixels) lies in the chip.
            bool Free(Rect chip)
            {
                var room = chip.Inset(-6);
                foreach (var (_, pts, closed) in _markerHandleShapes)
                    for (int i = closed ? 0 : 1; i < pts.Length; i++)
                    {
                        Vec2f a = pts[(i + pts.Length - 1) % pts.Length], b = pts[i];
                        int steps = Math.Max(1, (int)((b - a).Length / 5));
                        for (int k = 0; k <= steps; k++)
                            if (room.Contains(a + (b - a) * ((float)k / steps))) return false;
                    }
                return true;
            }
            var mc = sel.Marker.Color;
            MarkerLabel(label, places.FirstOrDefault(Free, places[2]), new Col((byte)(mc.R * 255), (byte)(mc.G * 255), (byte)(mc.B * 255), (byte)(mc.A * 255)));
        }
        if (_markerMove is { Readout.Length: > 0 } d)
        {
            var size = P.MeasureText(d.Readout, FontSize.Small);
            var chip = new Rect(Ui.In.Mouse.X + 16, Ui.In.Mouse.Y + 14, size.X + 12, 20);
            P.FillRoundRect(chip, 4, T.FloatingPanel); P.StrokeRoundRect(chip, 4, 1, T.PanelBorder);
            P.TextIn(d.Readout, chip.Inset(6, 0), T.Text, HAlign.Left, FontSize.Small);
        }
    }

    /// <summary>The handle under the mouse: a square if the pointer is inside one and not right on an arrow, else the nearest arrow within 7 px.</summary>
    private GizmoPart MarkerHandleHit(Vec2f mouse)
    {
        GizmoPart best = GizmoPart.None; float bestD = 7;
        foreach (var (part, pts, closed) in _markerHandleShapes)
        {
            if (closed) continue;
            var d = SegmentDistance(mouse, pts[0], pts[1]);
            if (d < bestD) { bestD = d; best = part; }
        }
        foreach (var (part, pts, closed) in _markerHandleShapes)
            if (closed && InsidePolygon(mouse, pts) && bestD > 3.5f) return part;
        return best;
    }

    /// <summary>The handles of the selected ball: hover, press and drag. Returns true when it used the mouse.</summary>
    private bool HandleMarkerHandles(bool over, Vec2f mouse)
    {
        var inp = Ui.In;
        if (_handleMarker is not { MoveOp: { } moveOp } marker) { _markerMove = null; _markerHandleHover = GizmoPart.None; return false; }
        if (_markerMove is { } mv)
        {
            if (inp.TakeKey("Escape")) { _markerMove = null; Wb.RequestRedraw(); }
            else if (!inp.Down[0])
            {
                // Let go: the ball's own command puts it there (one undo step).
                _markerMove = null;
                if ((mv.At - mv.Marker.At).Length > 1e-9)
                {
                    var args = mv.Marker.ClickArgs?.ToDictionary(kv => kv.Key, kv => kv.Value) ?? new Dictionary<string, object?>();
                    args["tx"] = mv.At.X; args["ty"] = mv.At.Y; args["tz"] = mv.At.Z;
                    Wb.Post(() => Wb.Call(moveOp, args));
                }
                Wb.RequestRedraw();
            }
            else UpdateMarkerMove(mv, mouse);
            inp.MouseConsumed = true;
            Wb.Platform.SetCursor(UiCursor.Move);
            return true;
        }
        var hit = over ? MarkerHandleHit(mouse) : GizmoPart.None;
        if (hit != _markerHandleHover) { _markerHandleHover = hit; Wb.RequestRedraw(); }
        if (hit == GizmoPart.None) return false;
        Wb.Platform.SetCursor(UiCursor.Move);
        Wb.Hint = hit is GizmoPart.AxisX or GizmoPart.AxisY or GizmoPart.AxisZ
            ? $"Drag to move along {AxisName(hit)} · Shift: steps of 10 mm · Esc: leave it"
            : $"Drag to move in the {AxisName(hit)} plane · Shift: steps of 10 mm · Esc: leave it";
        if (inp.Pressed[0])
        {
            var d = new MarkerMove { Part = hit, Marker = marker, At = marker.At };
            var ray = Camera.RayAt(mouse);
            if (hit is GizmoPart.AxisX or GizmoPart.AxisY or GizmoPart.AxisZ)
            {
                d.Dir = Unit(hit - GizmoPart.AxisX);
                d.Param0 = AxisParam(ray, marker.At, d.Dir);
                _markerMove = d;
            }
            else
            {
                d.Dir = Unit(hit - GizmoPart.PlaneYZ);
                if (new Plane3d(marker.At, d.Dir).Intersect(ray, out var t)) { d.Start = ray.At(t); _markerMove = d; }
            }
            inp.MouseConsumed = true;
        }
        return true;
    }

    private void UpdateMarkerMove(MarkerMove d, Vec2f mouse)
    {
        var ray = Camera.RayAt(mouse);
        var from = d.Marker.At;
        Vec3d delta;
        bool axis = d.Part is >= GizmoPart.AxisX and <= GizmoPart.AxisZ;
        if (axis) delta = d.Dir * (AxisParam(ray, from, d.Dir) - d.Param0);
        else
        {
            if (!new Plane3d(from, d.Dir).Intersect(ray, out var t)) return;
            delta = ray.At(t) - d.Start;
        }
        // The coordinates this handle moves end on whole millimetres (Shift: on tens); the others stay as they are.
        double step = Ui.In.Shift ? 10.0 : 1.0;
        double Snap(double v) => Math.Round(v / step) * step;
        bool mx = d.Part is GizmoPart.AxisX or GizmoPart.PlaneXY or GizmoPart.PlaneXZ;
        bool my = d.Part is GizmoPart.AxisY or GizmoPart.PlaneXY or GizmoPart.PlaneYZ;
        bool mz = d.Part is GizmoPart.AxisZ or GizmoPart.PlaneXZ or GizmoPart.PlaneYZ;
        var to = from + delta;
        d.At = new Vec3d(mx ? Snap(to.X) : from.X, my ? Snap(to.Y) : from.Y, mz ? Snap(to.Z) : from.Z);
        // Beside the cursor: the coordinates being moved, in the design's unit.
        var unit = Wb.Session.Doc.DisplayLengthUnit;
        var k = Util.Units.Get(unit).ToBase; int dec = unit == "mm" ? 1 : 4;
        var parts = new List<string>();
        if (mx) parts.Add($"X {Fmt(d.At.X / k, dec)}");
        if (my) parts.Add($"Y {Fmt(d.At.Y / k, dec)}");
        if (mz) parts.Add($"Z {Fmt(d.At.Z / k, dec)}");
        d.Readout = string.Join("  ", parts) + " " + unit;
        Wb.RequestRedraw();
    }
}
