using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>
/// A Route Pipe while its dialog is open, drawn over the model: the pipe's middle line, the section's outline at
/// every point and at both ends of every bend, and a dot on each point with its number. Clicking a dot picks the
/// point (the same pick as its number in the dialog); the picked point carries X/Y/Z handles like those of a
/// component being moved, an arrow along each axis and a square for each plane. Dragging one moves the point, and
/// the pipe is worked out again as it goes. Shift moves in steps of 10 mm; Esc while dragging puts the point back.
/// A ring round the picked point turns the arc it is reached by, or the twist of a many-sided pipe, by dragging
/// round it. Ctrl+click on a body puts the picked point where the click meets that body, or exactly on a corner,
/// the middle of an edge, the middle of a flat face or an edge of the face it meets when the mouse is within a few
/// pixels of one; with Ctrl held a small ring shows where that would be.
/// </summary>
/// <remarks>
/// Where the route cannot be made as it stands (two points too close for a bend, say) the middle line is drawn
/// straight from point to point in red, with no outlines: the points can still be picked and moved out of it.
/// </remarks>
public sealed partial class View3DEditor
{
    private sealed class RouteMove
    {
        public GizmoPart Part;
        public int Index;
        public Vec3d Dir, Start, From, At;
        public double Param0;
        public string Readout = "";
    }

    /// <summary>A turn of the ring round the picked point: an arc's angle or the twist, in degrees.</summary>
    private sealed class RouteTurn
    {
        public int Index;
        public string What = "";
        public double From, Sum, Last, Now;
    }

    private RouteMove? _routeMove;
    private RouteTurn? _routeTurn;
    private bool _routeRingHover;
    /// <summary>Where a Ctrl+click would put the picked point just now, and on what; null when Ctrl is not held over a body.</summary>
    private (Vec3d At, string What)? _routeSnap;
    /// <summary>The ring as drawn this frame: its middle and radius on the screen, and what it turns ("arc" or "twist").</summary>
    private (Vec2f Centre, float Radius, string What)? _routeRing;
    private GizmoPart _routeHover;
    private int _routeHoverDot = -1;
    private readonly List<(GizmoPart Part, Vec2f[] Pts, bool Closed)> _routeShapes = new();
    private readonly List<(int Index, Vec2f At)> _routeDots = new();

    /// <summary>The route's dots, handles and ring as drawn last (screen places): for a test to click and drag them.</summary>
    public IReadOnlyList<(int Index, Vec2f At)> RouteDotsDrawn => _routeDots;
    public IEnumerable<(string Part, Vec2f[] Pts)> RouteHandlesDrawn => _routeShapes.Select(x => (x.Part.ToString(), x.Pts));
    public (Vec2f Centre, float Radius, string What)? RouteRingDrawn => _routeRing;
    public (Vec3d At, string What)? RouteSnapShown => _routeSnap;

    /// <summary>The Route Pipe whose dialog is open, if one is.</summary>
    private RoutePipeFeature? RouteBeingEdited =>
        Wb.Session.ActiveSketch == null && Wb.Dialog.Session is { IsOpen: true, Feature: RoutePipeFeature f } ? f : null;

    private static List<RoutePipeFeature.RoutePoint>? RoutePoints(RoutePipeFeature f)
    {
        try { return RoutePipeFeature.Parse(f.Points); } catch (FeatureException) { return null; }
    }

    private void DrawRouteHandles()
    {
        _routeShapes.Clear(); _routeDots.Clear(); _routeRing = null;
        if (RouteBeingEdited is not { } f || RoutePoints(f) is not { Count: >= 1 } points) { _routeMove = null; return; }
        Vec2f S(Vec3d p) => Camera.Project(p).Screen;
        var line = T.Accent; var red = new Col(214, 64, 64);
        List<RoutePipeFeature.Piece>? pieces = null;
        if (points.Count >= 2)
            try { pieces = RoutePipeFeature.Route(points, f.ShownSize, f.KeepGirth, Math.Max(f.ShownBend, 0.75 * f.ShownSize)); } catch (FeatureException) { }
        if (pieces == null)
            for (int i = 1; i < points.Count; i++) P.Line(S(points[i - 1].P), S(points[i].P), 2, red);
        else
        {
            // The middle line: a straight piece as it is, an arc in steps of six degrees.
            foreach (var piece in pieces)
            {
                int steps = piece.IsArc ? Math.Max(4, (int)Math.Ceiling(piece.Turn / 0.105)) : 1;
                var pts = new Vec2f[steps + 1];
                for (int k = 0; k <= steps; k++)
                    pts[k] = S(piece.IsArc ? piece.Centre + Mat4d.RotateAbout(Vec3d.Zero, piece.Normal, piece.Turn * k / steps).TransformVector(piece.A - piece.Centre) : k == 0 ? piece.A : piece.B);
                P.Polyline(pts, 4f, Col.White.WithAlpha(170));
                P.Polyline(pts, 2f, line);
            }
            // The section's outline where every piece starts, and where the last one ends.
            int sides = f.Sides == 0 ? 36 : f.Sides;
            foreach (var (at, x, way, size) in RoutePipeFeature.Stations(pieces, f.ShownAngle))
            {
                var y = Vec3d.Cross(way, x);
                var ring = new Vec2f[sides];
                for (int k = 0; k < sides; k++)
                {
                    double a = 2 * Math.PI * k / sides;
                    ring[k] = S(at + (x * Math.Cos(a) + y * Math.Sin(a)) * (size / 2));
                }
                P.Polyline(ring, 3f, Col.White.WithAlpha(150), closed: true);
                P.Polyline(ring, 1.5f, line, closed: true);
            }
        }
        // A dot on each point, with its number.
        int picked = RoutePipeRows.Selected;
        for (int i = 0; i < points.Count; i++)
        {
            var at = S(points[i].P);
            bool strong = i == picked || i == _routeHoverDot;
            P.FillCircle(at, strong ? 6.5f : 5f, Col.White);
            P.FillCircle(at, strong ? 5f : 3.5f, i == picked ? T.Preselect : line);
            P.TextIn((i + 1).ToString(), new Rect(at.X + 7, at.Y - 18, 22, 16), T.Text, HAlign.Left, FontSize.Small);
            _routeDots.Add((i, at));
        }
        if (picked < 0 || picked >= points.Count) { _routeMove = null; return; }
        // The picked point's handles (as a placed probe's: see DrawMarkerHandles).
        var c = points[picked].P;
        double px = Camera.PixelSize(c);
        double r0 = 12 * px, len = r0 + 78 * px;
        Col Hl(GizmoPart part, Col col) => _routeHover == part || _routeMove?.Part == part ? T.Preselect : col;
        bool Shown(GizmoPart part) => _routeMove == null || _routeMove.Part == part;
        for (int i = 0; i < 3; i++)
        {
            var (_, u, v, col) = GizmoAxis(i);
            var part = (GizmoPart)((int)GizmoPart.PlaneYZ + i);
            if (!Shown(part)) continue;
            double a = r0 + 10 * px, b = r0 + 30 * px;
            var q = new[] { S(c + u * a + v * a), S(c + u * b + v * a), S(c + u * b + v * b), S(c + u * a + v * b) };
            if (Area(q) < 40) continue;
            P.FillPolygon(q, Hl(part, col).WithAlpha(_routeHover == part ? 170 : 110));
            P.Polyline(q, 1.2f, Hl(part, col), closed: true);
            _routeShapes.Add((part, q, true));
        }
        for (int i = 0; i < 3; i++)
        {
            var (n, _, _, col) = GizmoAxis(i);
            var part = (GizmoPart)((int)GizmoPart.AxisX + i);
            if (!Shown(part)) continue;
            Vec2f from = S(c + n * r0), tip = S(c + n * len);
            if ((tip - from).Length < 12) continue;
            var hc = Hl(part, col);
            P.Line(from, tip, 5.5f, Col.White.WithAlpha(190));
            P.Line(from, tip, _routeHover == part ? 4f : 3f, hc);
            Arrowhead(from, tip, hc);
            var dir = (tip - from) * (1f / (tip - from).Length);
            P.TextIn(AxisName(part), new Rect(tip.X + dir.X * 12 - 8, tip.Y + dir.Y * 12 - 8, 16, 16), hc, HAlign.Center, FontSize.Small);
            _routeShapes.Add((part, new[] { from, tip }, false));
        }
        // The ring: turns the arc this point is reached by about the line from the point before, or else the twist
        // of a many-sided pipe over the piece that arrives here. A knob on it shows where the angle stands.
        string? what = picked > 0 && points[picked].Arrives == "arc" ? "arc" : picked > 0 && f.Sides != 0 ? "twist" : null;
        if (what != null && _routeMove == null)
        {
            var centre = S(c); const float radius = 58;
            double degrees = _routeTurn?.Now ?? (what == "arc" ? points[picked].Angle : points[picked].Twist);
            bool strong = _routeRingHover || _routeTurn != null;
            var ink = strong ? T.Preselect : new Col(120, 120, 120);
            P.StrokeCircle(centre, radius, strong ? 5f : 4f, Col.White.WithAlpha(170));
            P.StrokeCircle(centre, radius, strong ? 2.5f : 1.5f, ink);
            double a = degrees * Math.PI / 180;
            var knob = new Vec2f(centre.X + radius * (float)Math.Cos(a), centre.Y - radius * (float)Math.Sin(a));
            P.FillCircle(knob, 6.5f, Col.White); P.FillCircle(knob, 5f, ink);
            _routeRing = (centre, radius, what);
            if (_routeTurn != null)
            {
                string text = $"{(what == "arc" ? "arc turned" : "twist")} {Fmt(degrees, 0)} deg";
                var size = P.MeasureText(text, FontSize.Small);
                var chip = new Rect(Ui.In.Mouse.X + 16, Ui.In.Mouse.Y + 14, size.X + 12, 20);
                P.FillRoundRect(chip, 4, T.FloatingPanel); P.StrokeRoundRect(chip, 4, 1, T.PanelBorder);
                P.TextIn(text, chip.Inset(6, 0), T.Text, HAlign.Left, FontSize.Small);
            }
        }
        // Where a Ctrl+click would put the point: a small ring there.
        if (_routeSnap is { } snapAt)
        {
            var at = S(snapAt.At);
            P.StrokeCircle(at, 7, 3.5f, Col.White.WithAlpha(200));
            P.StrokeCircle(at, 7, 1.8f, T.Preselect);
        }
        if (_routeMove is { Readout.Length: > 0 } d)
        {
            var size = P.MeasureText(d.Readout, FontSize.Small);
            var chip = new Rect(Ui.In.Mouse.X + 16, Ui.In.Mouse.Y + 14, size.X + 12, 20);
            P.FillRoundRect(chip, 4, T.FloatingPanel); P.StrokeRoundRect(chip, 4, 1, T.PanelBorder);
            P.TextIn(d.Readout, chip.Inset(6, 0), T.Text, HAlign.Left, FontSize.Small);
        }
    }

    /// <summary>Puts a point of the route somewhere else and has the pipe worked out again.</summary>
    private void MoveRoutePoint(RoutePipeFeature f, int index, Vec3d to, bool dragging = false)
    {
        if (RoutePoints(f) is not { } points || index >= points.Count) return;
        points[index] = points[index] with { P = to };
        f.Points = RoutePipeFeature.Format(points);
        RouteChanged(dragging);
    }

    /// <summary>True while the route's points have been changed by a drag and the pipe has not been worked out for them yet.</summary>
    private bool _routeBehind;
    /// <summary>How many times the pipe has been worked out for a change made in the view (for tests).</summary>
    public int RouteWorkedOut { get; private set; }

    /// <summary>
    /// The route has been changed from the view. Working the pipe out (and cutting it from the bodies it meets) takes
    /// far longer than a frame (seconds, through two shells), so a drag does not do it at every step of the mouse,
    /// which made the handles crawl: while dragging only the lines drawn over the model follow, and the pipe is
    /// worked out when the mouse lets go. (Not when it merely rests: the working out holds the whole window still,
    /// and a pause to look would freeze the handle in the hand.) A change that is not a drag works it out at once.
    /// </summary>
    private void RouteChanged(bool dragging)
    {
        if (dragging) _routeBehind = true;
        else WorkRouteOut();
        Wb.RequestRedraw();
    }

    private void WorkRouteOut()
    {
        _routeBehind = false;
        RouteWorkedOut++;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Wb.Dialog.Session?.Preview();
        RoutePipeRows.WholeMs = clock.Elapsed.TotalMilliseconds;
        Wb.RequestRedraw();
    }

    /// <summary>A drag has ended: the pipe is worked out for where the point was left, if it has not been already.</summary>
    private void RouteDragOver()
    {
        if (_routeBehind) WorkRouteOut();
        Wb.RequestRedraw();
    }

    /// <summary>A drag was put back with Esc, the points already as they were: the pipe, never worked out in the drag, still fits them.</summary>
    private void RouteDragPutBack()
    {
        _routeBehind = false;
        Wb.RequestRedraw();
    }

    /// <summary>Sets the arc angle or the twist of a point (degrees) and has the pipe worked out again.</summary>
    private void TurnRoutePoint(RoutePipeFeature f, int index, string what, double degrees, bool dragging = false)
    {
        if (RoutePoints(f) is not { } points || index >= points.Count) return;
        points[index] = what == "arc" ? points[index] with { Angle = degrees } : points[index] with { Twist = degrees };
        f.Points = RoutePipeFeature.Format(points);
        RouteChanged(dragging);
    }

    /// <summary>
    /// Where a Ctrl+click at the mouse would put a point: on the nearest body on show under it (never the pipe's
    /// own), and there, if the mouse is within a few pixels of one, on something exact of the face it meets: a
    /// corner of the face, the middle of one of its edges, the middle of the face if it is flat, or the nearest
    /// place on an edge, in that order. Otherwise just where the click meets the face. Null over empty space.
    /// </summary>
    private (Vec3d At, string What)? RouteSnap(RoutePipeFeature f, Vec2f mouse)
    {
        var ray = Camera.RayAt(mouse);
        double nearest = double.MaxValue; ShapeMesh? on = null; int triangle = -1;
        foreach (var body in Wb.Session.State.Bodies)
        {
            if (body.CreatedBy == f.Id || !Core.Ops.ExportOp.BodyIsVisible(Wb.Session.Doc, body)) continue;
            // (Its triangles are asked for, not taken only if already made: a body the pipe cuts is a new body after
            // every change to the route, and its triangles may not have been made yet when the click comes. Until
            // v128 that made Ctrl+click do nothing on the very body being cut.)
            var mesh = body.Mesh(Wb.Session.Kernel, Wb.Session.Evaluator.Tessellation);
            if (mesh.Raycast(ray, out double t, out int tri) && t > 0 && t < nearest) { nearest = t; on = mesh; triangle = tri; }
        }
        if (on == null) return null;
        var hit = ray.At(nearest);
        int face = triangle >= 0 && triangle < on.TriangleFace.Count ? on.TriangleFace[triangle] : -1;
        if (face < 0) return (hit, "on the face");
        float Away(Vec3d p) => (Camera.Project(p).Screen - mouse).Length;
        (Vec3d At, string What)? best = null; float least = float.MaxValue;
        void Offer(Vec3d p, string what, float within) { float d = Away(p); if (d <= within && d < least) { least = d; best = (p, what); } }
        var edges = on.Edges.Where(e => !e.IsSeam && (e.FaceA == face || e.FaceB == face) && e.Points.Count >= 2).ToList();
        // Corners first: an edge's two ends, where it is not a closed one.
        foreach (var e in edges)
            if (Vec3d.Distance(e.Points[0], e.Points[^1]) > 1e-9) { Offer(e.Points[0], "on the corner", 10); Offer(e.Points[^1], "on the corner", 10); }
        if (best != null) return best;
        // The middle of an edge, by its length.
        foreach (var e in edges)
        {
            double length = 0; for (int k = 1; k < e.Points.Count; k++) length += Vec3d.Distance(e.Points[k - 1], e.Points[k]);
            double half = length / 2;
            for (int k = 1; k < e.Points.Count; k++)
            {
                double step = Vec3d.Distance(e.Points[k - 1], e.Points[k]);
                if (half <= step && step > 0) { Offer(e.Points[k - 1] + (e.Points[k] - e.Points[k - 1]) * (half / step), "on the middle of the edge", 9); break; }
                half -= step;
            }
        }
        if (best != null) return best;
        // The middle of a flat face: of its triangles, by their areas.
        if (face < on.Faces.Count && on.Faces[face].Kind == SurfaceKind.Plane)
        {
            Vec3d sum = Vec3d.Zero; double area = 0;
            for (int t = 0; t < on.TriangleFace.Count; t++)
            {
                if (on.TriangleFace[t] != face) continue;
                var (a, b, c) = on.Triangle(t);
                double w = Vec3d.Cross(b - a, c - a).Length / 2;
                sum += (a + b + c) * (w / 3); area += w;
            }
            if (area > 0) Offer(sum / area, "on the middle of the face", 10);
            if (best != null) return best;
        }
        // The nearest place on an edge.
        foreach (var e in edges)
            for (int k = 1; k < e.Points.Count; k++)
            {
                Vec3d a = e.Points[k - 1], d = e.Points[k] - a;
                double along = d.LengthSquared > 0 ? Math.Clamp(Vec3d.Dot(hit - a, d) / d.LengthSquared, 0, 1) : 0;
                Offer(a + d * along, "on the edge", 7);
            }
        return best ?? (hit, "on the face");
    }

    private bool HandleRouteHandles(bool over, Vec2f mouse)
    {
        var inp = Ui.In;
        if (RouteBeingEdited is not { } f) { _routeBehind = false; _routeMove = null; _routeTurn = null; _routeSnap = null; _routeRingHover = false; _routeHover = GizmoPart.None; _routeHoverDot = -1; return false; }
        if (_routeTurn is { } turn)
        {
            if (inp.TakeKey("Escape")) { _routeTurn = null; TurnRoutePoint(f, turn.Index, turn.What, turn.From, dragging: true); RouteDragPutBack(); }
            else if (!inp.Down[0] || _routeRing is not { } ring) { _routeTurn = null; RouteDragOver(); }
            else
            {
                // How far the mouse has gone round the point since the last frame, the short way; added up, so the
                // ring can be taken round more than once.
                double at = Math.Atan2(-(mouse.Y - ring.Centre.Y), mouse.X - ring.Centre.X), step = at - turn.Last;
                if (step > Math.PI) step -= 2 * Math.PI; else if (step < -Math.PI) step += 2 * Math.PI;
                turn.Last = at; turn.Sum += step * 180 / Math.PI;
                double snap = inp.Shift ? 15 : 1, now = Math.Round((turn.From + turn.Sum) / snap) * snap;
                if (now != turn.Now) { turn.Now = now; TurnRoutePoint(f, turn.Index, turn.What, now, dragging: true); }
            }
            inp.MouseConsumed = true;
            return true;
        }
        if (_routeMove is { } mv)
        {
            if (inp.TakeKey("Escape")) { _routeMove = null; MoveRoutePoint(f, mv.Index, mv.From, dragging: true); RouteDragPutBack(); }
            else if (!inp.Down[0]) { _routeMove = null; RouteDragOver(); }
            else
            {
                var ray = Camera.RayAt(mouse);
                Vec3d delta; bool axis = mv.Part is >= GizmoPart.AxisX and <= GizmoPart.AxisZ;
                if (axis) delta = mv.Dir * (AxisParam(ray, mv.From, mv.Dir) - mv.Param0);
                else if (new Plane3d(mv.From, mv.Dir).Intersect(ray, out var t)) delta = ray.At(t) - mv.Start;
                else delta = mv.At - mv.From;
                double step = inp.Shift ? 10.0 : 0.5;
                double Snap(double v) => Math.Round(v / step) * step;
                bool mx = mv.Part is GizmoPart.AxisX or GizmoPart.PlaneXY or GizmoPart.PlaneXZ;
                bool my = mv.Part is GizmoPart.AxisY or GizmoPart.PlaneXY or GizmoPart.PlaneYZ;
                bool mz = mv.Part is GizmoPart.AxisZ or GizmoPart.PlaneXZ or GizmoPart.PlaneYZ;
                var to = mv.From + delta;
                var at = new Vec3d(mx ? Snap(to.X) : mv.From.X, my ? Snap(to.Y) : mv.From.Y, mz ? Snap(to.Z) : mv.From.Z);
                if ((at - mv.At).Length > 1e-9)
                {
                    mv.At = at;
                    mv.Readout = $"X {Fmt(at.X, 1)}  Y {Fmt(at.Y, 1)}  Z {Fmt(at.Z, 1)} mm";
                    MoveRoutePoint(f, mv.Index, at, dragging: true);
                }
            }
            inp.MouseConsumed = true;
            Wb.Platform.SetCursor(UiCursor.Move);
            return true;
        }
        // A handle of the picked point first, then a dot.
        GizmoPart hit = GizmoPart.None;
        if (over)
        {
            float best = 7;
            foreach (var (part, pts, closed) in _routeShapes)
                if (!closed && SegmentDistance(mouse, pts[0], pts[1]) is var dist && dist < best) { best = dist; hit = part; }
            foreach (var (part, pts, closed) in _routeShapes)
                if (closed && best > 3.5f && InsidePolygon(mouse, pts)) { hit = part; break; }
        }
        int dot = -1;
        if (over && hit == GizmoPart.None)
            foreach (var (index, at) in _routeDots)
                if ((at - mouse).Length < 9) dot = index;
        // The ring, where neither a handle nor a dot is under the mouse.
        bool onRing = over && hit == GizmoPart.None && dot < 0 && _routeRing is { } rr && Math.Abs((mouse - rr.Centre).Length - rr.Radius) < 6;
        if (hit != _routeHover || dot != _routeHoverDot || onRing != _routeRingHover) { _routeHover = hit; _routeHoverDot = dot; _routeRingHover = onRing; Wb.RequestRedraw(); }
        int chosen = RoutePipeRows.Selected;
        if (onRing && _routeRing is { } hot)
        {
            Wb.Hint = (hot.What == "arc" ? "Drag round to turn the arc about the line from the point before" : "Drag round to twist the section over the piece that arrives here") + " · Shift: steps of 15 degrees · Esc: put it back";
            if (inp.Pressed[0] && RoutePoints(f) is { } list && chosen >= 0 && chosen < list.Count)
            {
                double from = hot.What == "arc" ? list[chosen].Angle : list[chosen].Twist;
                _routeTurn = new RouteTurn { Index = chosen, What = hot.What, From = from, Now = from, Last = Math.Atan2(-(mouse.Y - hot.Centre.Y), mouse.X - hot.Centre.X) };
                inp.MouseConsumed = true;
            }
            return true;
        }
        // Ctrl held with a point picked: where a click would put it is shown, and a click puts it there.
        var landing = over && hit == GizmoPart.None && dot < 0 && chosen >= 0 && inp.Ctrl ? RouteSnap(f, mouse) : null;
        if (landing?.At != _routeSnap?.At) { _routeSnap = landing; Wb.RequestRedraw(); }
        if (landing is { } target)
        {
            Wb.Hint = $"Ctrl+click: put point {chosen + 1} {target.What}";
            if (inp.Pressed[0])
            {
                MoveRoutePoint(f, chosen, new Vec3d(Math.Round(target.At.X, 4), Math.Round(target.At.Y, 4), Math.Round(target.At.Z, 4)));
                inp.MouseConsumed = true;
            }
            return true;
        }
        if (hit == GizmoPart.None && dot < 0) return false;
        if (hit == GizmoPart.None)
        {
            Wb.Hint = $"Click to pick point {dot + 1}: its handles move it";
            if (inp.Pressed[0]) { RoutePipeRows.Selected = dot; inp.MouseConsumed = true; Wb.RequestRedraw(); }
            return true;
        }
        Wb.Platform.SetCursor(UiCursor.Move);
        Wb.Hint = hit is GizmoPart.AxisX or GizmoPart.AxisY or GizmoPart.AxisZ
            ? $"Drag to move the point along {AxisName(hit)} · Shift: steps of 10 mm · Esc: put it back"
            : $"Drag to move the point in the {AxisName(hit)} plane · Shift: steps of 10 mm · Esc: put it back";
        if (inp.Pressed[0] && RoutePoints(f) is { } points && RoutePipeRows.Selected is var picked && picked >= 0 && picked < points.Count)
        {
            var from = points[picked].P;
            var d = new RouteMove { Part = hit, Index = picked, From = from, At = from };
            var ray = Camera.RayAt(mouse);
            if (hit is GizmoPart.AxisX or GizmoPart.AxisY or GizmoPart.AxisZ)
            {
                d.Dir = Unit(hit - GizmoPart.AxisX);
                d.Param0 = AxisParam(ray, from, d.Dir);
                _routeMove = d;
            }
            else
            {
                d.Dir = Unit(hit - GizmoPart.PlaneYZ);
                if (new Plane3d(from, d.Dir).Intersect(ray, out var t)) { d.Start = ray.At(t); _routeMove = d; }
            }
            inp.MouseConsumed = true;
        }
        return true;
    }
}
