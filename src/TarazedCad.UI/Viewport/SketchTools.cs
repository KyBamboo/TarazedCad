using TarazedCad.Core.Data;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

public enum SketchTool { Select, Line, Rectangle, CenterRectangle, Circle, Arc, Polygon, Slot, Spline, Point, Trim, Extend, Fillet, Dimension, Text }

public enum ModelSnapKind { End, Mid, Center }

/// <summary>
/// A model edge's end, midpoint or (circle) centre under the cursor, in sketch coordinates; the edge is projected into
/// the sketch when a click uses it (Fusion's auto-project), so the new point is tied to the model.
/// </summary>
public sealed record ModelSnap(Vec2d Position, ModelSnapKind Kind, string BodyKey, int Edge, TopoRef Topo, Vec2d[] Outline);

/// <summary>
/// Interactive sketch tools (Fusion's sketch commands): click-to-place drawing with point snapping, curve
/// attachment and horizontal/vertical inference, trim/extend/fillet, the dimension tool with value entry,
/// and select-and-drag with live constraint solving.
/// </summary>
/// <remarks>
/// The viewport drives it: <see cref="OnMove"/> each frame the mouse is over the view (or the button is held), with
/// the cursor on the sketch plane (sketch coordinates, mm) and the size of one screen pixel there,
/// <see cref="OnPress"/> and <see cref="OnRelease"/> for the left button, <see cref="OnKey"/> for keys and
/// <see cref="Draw"/> for the previews. Each finished shape is solved, re-evaluated and recorded as one undo step
/// (<c>SketchEditing.CommitEdit</c>).
/// </remarks>
public sealed class SketchToolController
{
    private readonly Workbench _wb;
    /// <summary>Placed points of the current command: position and what each click snapped to.</summary>
    private readonly List<SketchSnap> _clicks = new();
    /// <summary>
    /// First point of the current line chain; a line ending back on it closes the loop and ends the chain.
    /// </summary>
    private int _chainStart = -1;
    private Vec2d _cursor;
    /// <summary>What the cursor snaps to now (point, sketch origin, curve, origin axis or nothing).</summary>
    private SketchSnap _snap;
    /// <summary>
    /// "H" or "V" while the line or slot being drawn is within 2.5° of horizontal or vertical (or a typed line angle
    /// lies along an axis); the line then gets that constraint.
    /// </summary>
    private string? _inference;
    /// <summary>Sketch size of one screen pixel at the cursor (from the last <see cref="OnMove"/>).</summary>
    private double _px = 0.1;
    // drag (select tool)
    private int _dragId = -1; private Vec2d _dragFrom; private bool _dragMoved; private bool _boxSelect; private Vec2d _boxStart;
    // dimension label drag (select tool): grab offset from the cursor to the label centre
    private int _dimDrag = -1; private Vec2d _dimGrab;
    // dimension tool
    private readonly List<int> _dimRefs = new();
    // value prompt
    private string? _promptLabel; private string _promptText = ""; private Vec2d _promptAt; private Action<string>? _promptDone;
    /// <summary>Where the value card was dragged to (screen offset from its anchor); kept for the session.</summary>
    private static Vec2f s_promptOffset;
    private Vec2f _promptGrab;

    /// <summary>Dimension whose value label is under a screen point (set by the viewport from the overlay), or -1.</summary>
    public Func<Vec2f, int>? LabelAt { get; set; }
    /// <summary>Model edge end/midpoint/centre near a sketch point within a tolerance (set by the viewport), or null.</summary>
    public Func<Vec2d, double, ModelSnap?>? ModelSnapAt { get; set; }
    /// <summary>The model snap the cursor is on (with <see cref="SketchSnap.External"/> in <see cref="_snap"/>).</summary>
    private ModelSnap? _modelSnap;
    /// <summary>True while the mouse is over the value card (the viewport keeps its own cursor off it).</summary>
    public bool PromptHot { get; private set; }
    /// <summary>True while a dimension label is being dragged.</summary>
    public bool DraggingLabel => _dimDrag >= 0;

    public SketchToolController(Workbench wb) { _wb = wb; }

    // text (the TEXT panel; dragging a text by its glyphs moves its whole frame)
    private SketchTextDialog? _textDialog;
    private int _textDrag = -1;
    public SketchTextDialog TextDialog => _textDialog ??= new SketchTextDialog(_wb);

    public SketchTool Tool { get; private set; } = SketchTool.Select;
    public int PolygonSides { get; set; } = 6;
    public bool SnapEnabled { get; set; } = true;
    public bool ConstructionMode { get; set; }
    public SketchHit Hover { get; private set; }
    public bool HasPrompt => _promptDone != null;

    private CadSession S => _wb.Session;
    private SketchModel? Model => S.ActiveSketch?.Model;

    public string Hint => Tool switch
    {
        SketchTool.Select => "Click to select · drag points, curves or dimension values · double-click a dimension to edit · D dimension · L line · R rectangle · C circle",
        SketchTool.Line => _clicks.Count == 0 ? "Line: click the start point" : "Line: click the next point, or type the length (Tab: angle, Enter locks) · Esc ends the chain",
        SketchTool.Rectangle => _clicks.Count == 0 ? "Rectangle: click the first corner" : "Rectangle: click the opposite corner, or type the width (Tab: height, Enter locks a value)",
        SketchTool.CenterRectangle => _clicks.Count == 0 ? "Center rectangle: click the centre" : "Click a corner, or type the width (Tab: height, Enter locks a value)",
        SketchTool.Circle => _clicks.Count == 0 ? "Circle: click the centre" : "Circle: click to set the size, or type the diameter and press Enter",
        SketchTool.Arc => _clicks.Count switch { 0 => "Arc: click the start point", 1 => "Arc: click the end point", _ => "Arc: click a point on the arc" },
        SketchTool.Polygon => _clicks.Count == 0 ? $"Polygon ({PolygonSides} sides, +/- to change): click the centre" : "Polygon: click a vertex, or type the diameter and press Enter",
        SketchTool.Slot => _clicks.Count switch { 0 => "Slot: click the first centre", 1 => "Slot: click the second centre", _ => "Slot: click to set the width" },
        SketchTool.Spline => "Spline: click fit points · Enter or double-click to finish",
        SketchTool.Point => "Point: click to place",
        SketchTool.Trim => "Trim: click the curve segment to remove",
        SketchTool.Extend => "Extend: click near the end of a curve",
        SketchTool.Fillet => "Fillet: click a corner point shared by two curves",
        SketchTool.Dimension => _dimRefs.Count == 0 || Model == null ? "Dimension: click a line, circle, arc or point"
            : _dimRefs.Count == 1 ? $"Dimension: click a second line, circle or point, or click empty space to place the {DimensionKind(Model)}"
            : $"Dimension: click to place the {DimensionKind(Model)} · Esc to start over",
        SketchTool.Text => "Text: click where the text goes (its bottom-left corner) · edit content, font and size in the TEXT panel",
        _ => "",
    };

    public void SetTool(SketchTool t)
    {
        Cancel();
        Tool = t;
        if (t == SketchTool.Dimension) StartDimensionFromSelection();
        _wb.RequestRedraw();
    }

    /// <summary>
    /// Dimension tool started with sketch geometry already selected (Fusion): a single circle or arc gets its
    /// diameter/radius at once — the value card opens beside it, no extra click; other selections (a line, two
    /// entities) become the picked entities, so the next click places the dimension.
    /// </summary>
    private void StartDimensionFromSelection()
    {
        var m = Model;
        if (m == null) return;
        var ids = S.Selection.OfKind(SelKind.SketchCurve, SelKind.SketchPoint)
            .Where(x => x.Key == S.ActiveSketchId).Select(x => x.Index).Distinct().Where(m.Exists).ToList();
        if (ids.Count == 0 || ids.Count > 2) return;
        if (ids.Count == 1 && m.Curves.FirstOrDefault(x => x.Id == ids[0]) is { Type: SkCurveType.Circle or SkCurveType.Arc } cv)
        {
            // Automatic label: outside the curve on the side a new radial dimension uses (45°, or the arc's middle).
            var centre = m.Point(cv.PointIds[0]).Position;
            var r = m.CurveRadius(cv);
            var dir = cv.Type == SkCurveType.Arc && m.ToCurve2d(cv.Id) is ArcSeg2d arc
                ? Vec2d.FromAngle(arc.StartAngle + arc.Sweep / 2) : Vec2d.FromAngle(Math.PI / 4);
            _dimRefs.Add(cv.Id);
            DimensionPress(m, centre + dir * (r + 40 * _px));
            return;
        }
        _dimRefs.AddRange(ids);
    }

    public void Cancel()
    {
        _clicks.Clear(); _chainStart = -1; _dimRefs.Clear(); _dragId = -1; _dimDrag = -1; _boxSelect = false;
        _promptDone = null; _promptLabel = null;
    }

    private Func<SkConstraint, double> Eval => S.ActiveSketch!.DimensionValue;

    private void Commit(string label)
    {
        SketchEditing.CommitEdit(S, label);
        _wb.RequestRedraw();
    }

    // ---------------- input ----------------

    public void OnMove(Vec2d p, double pixelSize)
    {
        _px = pixelSize;
        var m = Model; if (m == null) return;
        _cursor = p;
        // Hit and snap tolerance: 8 px in sketch units.
        var tol = pixelSize * 8;
        _snap = new SketchSnap(p); _inference = null; _modelSnap = null;
        Hover = m.HitTest(p, tol);
        // Dimension labels are picked by their drawn box (screen space), after points and before curves.
        if (Tool == SketchTool.Select && Hover.Kind != HitKind.Point && LabelAt?.Invoke(_wb.Ui.In.Mouse) is >= 0 and var label)
            Hover = new SketchHit(HitKind.Constraint, label, 0);
        // Selecting and picking tools do not snap; with the button held they drag a text, a dimension label or
        // geometry.
        if (Tool is SketchTool.Select or SketchTool.Trim or SketchTool.Extend or SketchTool.Dimension or SketchTool.Fillet)
        {
            if (_textDrag >= 0 && _wb.Ui.In.Down[0] && m.IsText(_textDrag))
            {
                if (!_dragMoved && Vec2d.Distance(p, _dragFrom) > pixelSize * 3) _dragMoved = true;
                if (_dragMoved) { m.MoveText(_textDrag, p - _dragFrom); _dragFrom = p; _wb.RequestRedraw(); }
                return;
            }
            if (_dimDrag >= 0 && _wb.Ui.In.Down[0] && m.IsConstraint(_dimDrag))
            {
                // Moves the label only (live; one undo step on release): the value never changes.
                if (!_dragMoved && Vec2d.Distance(p, _dragFrom) > pixelSize * 3) _dragMoved = true;
                if (_dragMoved) { m.SetDimensionLabel(m.Constraint(_dimDrag), p + _dimGrab); _wb.RequestRedraw(); }
                return;
            }
            if (_dragId >= 0 && _wb.Ui.In.Down[0])
            {
                if (!_dragMoved && Vec2d.Distance(p, _dragFrom) > pixelSize * 3) _dragMoved = true;
                if (_dragMoved)
                {
                    // Moves the point or curve by the cursor step and re-solves the sketch at once; the undo step is
                    // made on release.
                    m.Drag(_dragId, _dragFrom, p, Eval);
                    _dragFrom = p;
                    _wb.View3D?.RefreshSketchStatus();
                    _wb.RequestRedraw();
                }
            }
            return;
        }
        // Points (and the sketch origin) first, then curves.
        if (SnapEnabled)
        {
            // Sketch points, the origin and line/arc midpoints first; then the model's edge ends, midpoints and centres
            // (which beat merely lying on a sketch curve).
            _snap = m.Snap(p, tol);
            if (!_snap.IsPoint && ModelSnapAt?.Invoke(p, tol) is { } ms) { _modelSnap = ms; _snap = new SketchSnap(ms.Position, External: true); }
            if (_snap.IsPoint) _cursor = _snap.Position;
        }
        // Horizontal / vertical inference relative to the last click.
        if (_clicks.Count > 0 && !_snap.IsPoint && Tool is SketchTool.Line or SketchTool.Slot)
        {
            var a = _clicks[^1].Position; var d = _cursor - a;
            if (d.Length > pixelSize * 10)
            {
                // Within 2.5° of horizontal or vertical (and longer than 10 px): the cursor moves onto that line.
                if (Math.Abs(d.Y) < Math.Abs(d.X) * Math.Tan(MathX.Rad(2.5))) { _cursor = new Vec2d(_cursor.X, a.Y); _inference = "H"; }
                else if (Math.Abs(d.X) < Math.Abs(d.Y) * Math.Tan(MathX.Rad(2.5))) { _cursor = new Vec2d(a.X, _cursor.Y); _inference = "V"; }
            }
        }
        // Origin axes last. Not along the inferred direction: a horizontal line snapped onto the X axis would be both
        // horizontal and have both ends on the axis (redundant).
        if (SnapEnabled && !_snap.IsPoint && _snap.CurveId < 0
            && SketchModel.SnapToAxis(_cursor, tol, allowX: _inference != "H", allowY: _inference != "V") is { } axis)
        {
            _snap = axis; _cursor = axis.Position;
        }
        _snap = _snap with { Position = _cursor };
    }

    /// <summary>Mouse press in the viewport (sketch coordinates). Returns true if consumed.</summary>
    public bool OnPress(Vec2d p, bool doubleClick, Mods mods)
    {
        var m = Model; if (m == null) return false;
        if (HasPrompt) return true;
        switch (Tool)
        {
            case SketchTool.Select: return SelectPress(m, p, doubleClick, mods);
            case SketchTool.Trim:
                if (Hover.Kind == HitKind.Curve) { if (m.Trim(Hover.Id, p)) Commit("Trim"); else S.Report(ReportLevel.Info, "Nothing to trim there."); }
                return true;
            case SketchTool.Extend:
                if (Hover.Kind == HitKind.Curve) { if (m.Extend(Hover.Id, p)) Commit("Extend"); else S.Report(ReportLevel.Info, "Nothing to extend to."); }
                return true;
            case SketchTool.Fillet:
                if (Hover.Kind == HitKind.Point)
                {
                    var pid = Hover.Id;
                    Prompt("Fillet radius", Fmt(2), m.Point(pid).Position, text =>
                    {
                        var r = Evaluate(LengthInput(text), Util.UnitKind.Length);
                        if (r > 0 && m.FilletCorner(pid, r).Count > 0) Commit("Sketch Fillet");
                        else S.Report(ReportLevel.Warning, "Could not fillet that corner.");
                    });
                }
                return true;
            case SketchTool.Dimension: return DimensionPress(m, p);
            case SketchTool.Text: PlaceText(m, _cursor); return true;
        }
        // Drawing tools. Every placed point is attached to what its click snapped to (an existing point, the sketch
        // origin, a curve or an origin axis) by SketchModel.Attach. A size typed in the value boxes wins over the mouse
        // (the point then goes where the typed sizes put it, not onto the snap).
        var click = HudApplies ? new SketchSnap(HudTarget()) : _snap with { Position = AsShown(_snap, _cursor) };
        if (Tool == SketchTool.Spline && doubleClick) { FinishSpline(m); return true; }
        PlaceClick(m, click);
        return true;
    }

    /// <summary>Adds a drawing-tool click and creates the shape once it has all its clicks (with dimensions for typed sizes).</summary>
    private void PlaceClick(SketchModel m, SketchSnap click)
    {
        if (click.External) click = ResolveModelSnap(m, click);
        // Typed sizes become driving dimensions of the new shape (Fusion); captured before the click resets the boxes.
        _placedTexts = Enumerable.Range(0, _hud.Count).Select(AppliedText).ToList();
        if (Tool == SketchTool.Line && Applied(1) is { } typedAngle)
        {
            // A typed angle along an axis keeps the horizontal/vertical constraint; any other angle is geometry only.
            var deg = Math.Round(MathX.Deg(typedAngle), 6);
            // Normalised to 0–360° (C#'s % keeps the sign of the dividend).
            deg = ((deg % 360) + 360) % 360;
            _inference = deg is 0 or 180 ? "H" : deg is 90 or 270 ? "V" : null;
        }
        _clicks.Add(click);
        switch (Tool)
        {
            case SketchTool.Point:
                {
                    var id = m.AddPoint(click.Position);
                    m.Attach(id, click);
                    _clicks.Clear(); Commit("Point");
                    break;
                }
            case SketchTool.Line when _clicks.Count == 2:
                {
                    var (a, b) = (_clicks[0], _clicks[1]);
                    // A second click on the first point (within 2 px) is ignored.
                    if (Vec2d.Distance(a.Position, b.Position) < _px * 2) { _clicks.RemoveAt(1); break; }
                    // An existing end point is shared (chains); anything else gets a new point attached to its snap.
                    var pa = a.PointId >= 0 ? a.PointId : m.AddPoint(a.Position);
                    var pb = b.PointId >= 0 ? b.PointId : m.AddPoint(b.Position);
                    if (a.PointId < 0) m.Attach(pa, a);
                    if (b.PointId < 0) m.Attach(pb, b);
                    var line = m.AddLine(pa, pb, ConstructionMode);
                    if (_inference == "H") m.AddConstraint(SkConstraintType.Horizontal, line);
                    else if (_inference == "V") m.AddConstraint(SkConstraintType.Vertical, line);
                    TypedDimension(m, 0, SkConstraintType.Distance, pa, pb);
                    if (_chainStart < 0) _chainStart = pa;
                    Commit("Line");
                    _clicks.Clear();
                    if (pb == _chainStart) { _chainStart = -1; break; } // closed loop ends the chain
                    _clicks.Add(new SketchSnap(m.Point(pb).Position, PointId: pb));
                    break;
                }
            case SketchTool.Rectangle when _clicks.Count == 2:
                if (Area(_clicks[0].Position, _clicks[1].Position))
                {
                    var ids = m.AddRectangle(_clicks[0].Position, _clicks[1].Position);
                    // Corner 1 starts the first line; the opposite corner ends the second.
                    m.Attach(m.Curve(ids[0]).PointIds[0], _clicks[0]);
                    m.Attach(m.Curve(ids[1]).PointIds[1], _clicks[1]);
                    TypedRectangleDimensions(m, ids);
                    Commit("Rectangle");
                }
                _clicks.Clear(); break;
            case SketchTool.CenterRectangle when _clicks.Count == 2:
                if (Area(_clicks[0].Position, _clicks[1].Position))
                {
                    var ids = m.AddCenterRectangle(_clicks[0].Position, _clicks[1].Position);
                    // The centre point is the midpoint of the first diagonal; the clicked corner ends the second edge.
                    var center = m.Constraints.Last(k => k.Type == SkConstraintType.Midpoint && k.Refs[1] == ids[4]).Refs[0];
                    m.Attach(center, _clicks[0]);
                    m.Attach(m.Curve(ids[1]).PointIds[1], _clicks[1]);
                    TypedRectangleDimensions(m, ids);
                    Commit("Center Rectangle");
                }
                _clicks.Clear(); break;
            case SketchTool.Circle when _clicks.Count == 2:
                {
                    var r = Vec2d.Distance(_clicks[0].Position, _clicks[1].Position);
                    if (r > _px)
                    {
                        var cid = m.AddCircle(_clicks[0].Position, r, ConstructionMode);
                        m.Attach(m.Curve(cid).PointIds[0], _clicks[0]);
                        TypedDimension(m, 0, SkConstraintType.Diameter, cid);
                        Commit("Circle");
                    }
                    _clicks.Clear(); break;
                }
            case SketchTool.Arc when _clicks.Count == 3:
                {
                    // Clicks: start, end, then a point on the arc.
                    if (ArcSeg2d.FromThreePoints(_clicks[0].Position, _clicks[2].Position, _clicks[1].Position) == null) { _clicks.RemoveAt(2); break; }
                    var arc = m.AddArcThreePoint(_clicks[0].Position, _clicks[2].Position, _clicks[1].Position, ConstructionMode);
                    var pts = m.Curve(arc).PointIds;
                    m.Attach(pts[1], _clicks[0]);
                    m.Attach(pts[2], _clicks[1]);
                    // A third click on a point (or the origin) makes the arc pass through it.
                    var through = _clicks[2].Origin ? m.OriginPoint() : _clicks[2].PointId;
                    if (through >= 0) m.AddConstraint(SkConstraintType.PointOnCurve, through, arc);
                    Commit("Arc");
                    _clicks.Clear(); break;
                }
            case SketchTool.Polygon when _clicks.Count == 2:
                if (Vec2d.Distance(_clicks[0].Position, _clicks[1].Position) > _px)
                {
                    var ids = m.AddPolygon(_clicks[0].Position, _clicks[1].Position, PolygonSides);
                    // Centre of the construction circle; the first vertex is the clicked one.
                    m.Attach(m.Curve(ids[^1]).PointIds[0], _clicks[0]);
                    m.Attach(m.Curve(ids[0]).PointIds[0], _clicks[1]);
                    TypedDimension(m, 0, SkConstraintType.Diameter, ids[^1]);
                    Commit("Polygon");
                }
                _clicks.Clear(); break;
            case SketchTool.Slot when _clicks.Count == 3:
                {
                    // Slot width: twice the third click's distance from the line through the two centres.
                    var w = 2 * DistanceToLine(_clicks[2].Position, _clicks[0].Position, _clicks[1].Position);
                    if (w > _px && Vec2d.Distance(_clicks[0].Position, _clicks[1].Position) > _px)
                    {
                        var ids = m.AddSlot(_clicks[0].Position, _clicks[1].Position, w);
                        var axis = m.Curve(ids[4]).PointIds; // construction centre line: [centre 1, centre 2]
                        m.Attach(axis[0], _clicks[0]);
                        m.Attach(axis[1], _clicks[1]);
                        Commit("Slot");
                    }
                    _clicks.Clear(); break;
                }
        }
        _placedTexts = null;
        _wb.RequestRedraw();
    }

    /// <summary>True when the corners are more than a pixel apart in both X and Y (a real rectangle).</summary>
    private bool Area(Vec2d a, Vec2d b) => Math.Abs(a.X - b.X) > _px && Math.Abs(a.Y - b.Y) > _px;

    /// <summary>
    /// Perpendicular distance from p to the line through a and b (2D cross product with the unit direction).
    /// </summary>
    private static double DistanceToLine(Vec2d p, Vec2d a, Vec2d b)
    {
        var d = (b - a).Normalized();
        return Math.Abs(Vec2d.Cross(d, p - a));
    }

    public void OnRelease(Vec2d p)
    {
        var m = Model; if (m == null) return;
        if (_boxSelect)
        {
            _boxSelect = false;
            var box = Box2d.Empty; box.Add(_boxStart); box.Add(p);
            bool crossing = p.X < _boxStart.X; // right-to-left = crossing (Fusion)
            var ids = m.EntitiesInBox(box, crossing).ToList();
            var items = ids.Select(id => new SelItem(m.Points.Any(pt => pt.Id == id) ? SelKind.SketchPoint : SelKind.SketchCurve, S.ActiveSketchId!, id)).ToArray();
            if (_wb.Ui.In.Shift || _wb.Ui.In.Ctrl) foreach (var i in items) S.Selection.Add(i);
            else S.Selection.Set(items);
            _wb.RequestRedraw();
            return;
        }
        if (_dragId >= 0)
        {
            if (_dragMoved) Commit("Drag");
            _dragId = -1; _dragMoved = false;
        }
        if (_dimDrag >= 0)
        {
            // One undo step per drag; a click without moving only selects.
            var id = _dimDrag; _dimDrag = -1;
            if (_dragMoved && m.IsConstraint(id)) S.Call("sketch.move_dimension_label", new Dictionary<string, object?> { ["constraint"] = id, ["label"] = p + _dimGrab });
            _dragMoved = false;
            _wb.RequestRedraw();
        }
        if (_textDrag >= 0)
        {
            if (_dragMoved) Commit("Move Text");
            _textDrag = -1; _dragMoved = false;
        }
    }

    public (Vec2d A, Vec2d B)? BoxSelectRect => _boxSelect ? (_boxStart, _cursor) : null;

    private bool SelectPress(SketchModel m, Vec2d p, bool doubleClick, Mods mods)
    {
        var h = Hover;
        if (h.Kind == HitKind.None && m.HitText(p, _px * 6) is var hitText && hitText >= 0)
            return TextPress(m, hitText, p, doubleClick, mods);
        if (h.Kind == HitKind.Curve && doubleClick && m.TextOwning(h.Id) is { } frameOf) { TextDialog.Open(frameOf.Id, false); return true; }
        if (h.Kind == HitKind.None)
        {
            if (mods == Mods.None) S.Selection.Clear();
            _boxSelect = true; _boxStart = p; _cursor = p;
            return false; // let the viewport pick profiles/bodies too
        }
        var kind = h.Kind switch { HitKind.Point => SelKind.SketchPoint, HitKind.Curve => SelKind.SketchCurve, _ => SelKind.SketchConstraint };
        var item = new SelItem(kind, S.ActiveSketchId!, h.Id);
        if (doubleClick && kind == SelKind.SketchConstraint && m.Constraint(h.Id).IsDimension) { EditDimension(m, h.Id); return true; }
        if ((mods & (Mods.Shift | Mods.Ctrl)) != 0) S.Selection.Toggle(item);
        else if (!S.Selection.Contains(item)) S.Selection.Set(item);
        if (kind != SelKind.SketchConstraint) { _dragId = h.Id; _dragFrom = p; _dragMoved = false; }
        else if (m.Constraint(h.Id).IsDimension)
        {
            // Dragging a dimension's value label moves the label (grabbed where it was pressed, so it does not jump).
            _dimDrag = h.Id; _dimGrab = m.DimensionLabel(m.Constraint(h.Id), _px) - p; _dragFrom = p; _dragMoved = false;
        }
        _wb.RequestRedraw();
        return true;
    }

    public void EditDimension(SketchModel m, int constraintId)
    {
        var c = m.Constraint(constraintId);
        // The card starts with the dimension's expression, or its value (angles are stored in radians, shown in
        // degrees).
        // Lengths are shown in the design's display unit ("12.7 mm" reads "0.5 in" in an inch design); a formula is
        // shown as written.
        bool angle = c.Type == SkConstraintType.Angle;
        var initial = c.Expression is { } ex ? (angle ? ex : Core.Expressions.UnitText.LengthForDisplay(ex, Unit))
            : angle ? $"{MathX.Deg(c.Value):0.###} deg" : Fmt(c.Value);
        var param = S.ActiveSketch!.DimensionParams.GetValueOrDefault(c.Id);
        Prompt(param != null ? $"{param} =" : "Value", initial, m.DimensionLabel(c, _px), text =>
        {
            if (text.Trim() == initial.Trim()) return; // unchanged: keep the stored expression exactly
            S.Call("sketch.set_dimension", new Dictionary<string, object?> { ["constraint"] = constraintId, ["value"] = angle ? text : LengthInput(text) });
            _wb.View3D?.RefreshSketchStatus();
        });
    }

    /// <summary>
    /// Dimension tool click: the first one or two clicks pick entities, the next one places the dimension, whose type
    /// follows from what was picked; the value card then asks for the value.
    /// </summary>
    private bool DimensionPress(SketchModel m, Vec2d p)
    {
        var h = Hover;
        if (h.Kind is HitKind.Point or HitKind.Curve && _dimRefs.Count < 2 && !_dimRefs.Contains(h.Id))
        {
            _dimRefs.Add(h.Id);
            // A single circle/arc is placed immediately on the next click; lines wait for a second pick or placement.
            return true;
        }
        if (_dimRefs.Count == 0) return true;
        var plan = PlanDimension(m, _dimRefs.ToArray(), p, report: true);
        _dimRefs.Clear();
        if (plan is not { } d) return true;
        var place = p;
        bool angle = d.Type == SkConstraintType.Angle;
        Prompt("Dimension", d.Initial, place, text =>
        {
            // The label goes where the placing click was; it is part of the dimension's undo step. A bare number
            // typed for a length means the design's display unit.
            S.Call("sketch.dimension", new Dictionary<string, object?> { ["type"] = d.Type.ToString(), ["entities"] = string.Join(",", d.Refs), ["value"] = angle ? text : LengthInput(text), ["label"] = place });
            _wb.View3D?.RefreshSketchStatus();
        });
        return true;
    }

    /// <summary>
    /// What a placing click at <paramref name="p"/> makes from the picked entities: its type, the value card's initial
    /// text (the current measurement, so accepting it moves nothing) and the references; null when they cannot be
    /// dimensioned together (reported when <paramref name="report"/> is set).
    /// </summary>
    /// <remarks>
    /// One circle → diameter; one arc → radius; one line → its length; two lines → the angle between them, or their
    /// distance when parallel; two concentric circles/arcs → the gap between them; otherwise point/centre to
    /// point/centre or to a line. A length between two points, or a line's length, follows Fusion's placement rule:
    /// a label above or below the pair (within its width) gives the horizontal distance, one beside it (within its
    /// height) the vertical distance, and one off to a corner the aligned (true) distance.
    /// </remarks>
    private (SkConstraintType Type, string Initial, int[] Refs)? PlanDimension(SketchModel m, int[] refs, Vec2d p, bool report)
    {
        SkCurve? C(int id) => m.Curves.FirstOrDefault(x => x.Id == id);
        try
        {
            if (refs.Length == 1 && C(refs[0]) is { } c1)
            {
                switch (c1.Type)
                {
                    case SkCurveType.Circle: return (SkConstraintType.Diameter, Fmt(2 * c1.Radius), refs);
                    case SkCurveType.Arc: return (SkConstraintType.Radius, Fmt(m.CurveRadius(c1)), refs);
                    case SkCurveType.Line: return PlacedLinear(m, new[] { c1.PointIds[0], c1.PointIds[1] }, p);
                    default:
                        if (report) S.Report(ReportLevel.Info, "That curve cannot be dimensioned.");
                        return null;
                }
            }
            if (refs.Length == 2 && C(refs[0]) is { Type: SkCurveType.Line } la && C(refs[1]) is { Type: SkCurveType.Line } lb)
            {
                // Two lines: the angle between them, or the distance between them when they are parallel (Fusion).
                if (LinesParallel(m, la, lb)) return (SkConstraintType.Distance, Fmt(m.MeasureNew(SkConstraintType.Distance, refs)), refs);
                // The angle the dimension measures (between the lines' directions), so accepting it moves nothing.
                return (SkConstraintType.Angle, $"{MathX.Deg(m.MeasureNew(SkConstraintType.Angle, refs)):0.##} deg", refs);
            }
            // Point to point, point to line (perpendicular), centre to centre, centre to line, or the gap between two
            // concentric circles. MeasureNew applies the same rules as the dimension itself and throws when the pair
            // cannot be dimensioned.
            var value = m.MeasureNew(SkConstraintType.Distance, refs);
            if (refs.Length == 2 && m.IsPoint(refs[0]) && m.IsPoint(refs[1])) return PlacedLinear(m, refs, p);
            return (SkConstraintType.Distance, Fmt(value), refs);
        }
        catch (ArgumentException e)
        {
            if (report) S.Report(ReportLevel.Info, $"Those can't be dimensioned together ({e.Message}).");
            return null;
        }
    }

    /// <summary>
    /// A length between two points (or a line's end points) placed at <paramref name="p"/>: horizontal, vertical or
    /// aligned by where the label is relative to the box the two points span (see <see cref="PlanDimension"/>).
    /// </summary>
    private (SkConstraintType, string, int[]) PlacedLinear(SketchModel m, int[] pts, Vec2d p)
    {
        var a = m.Point(pts[0]).Position; var b = m.Point(pts[1]).Position;
        var d = b - a;
        if (Math.Abs(d.X) > _px && Math.Abs(d.Y) > _px)
        {
            bool inX = p.X > Math.Min(a.X, b.X) && p.X < Math.Max(a.X, b.X);
            bool inY = p.Y > Math.Min(a.Y, b.Y) && p.Y < Math.Max(a.Y, b.Y);
            if (inX && !inY) return (SkConstraintType.HorizontalDistance, Fmt(Math.Abs(d.X)), pts);
            if (inY && !inX) return (SkConstraintType.VerticalDistance, Fmt(Math.Abs(d.Y)), pts);
        }
        return (SkConstraintType.Distance, Fmt(d.Length), pts);
    }

    /// <summary>The design's display unit for lengths ("mm", "in", ...).</summary>
    private string Unit => S.Doc.DisplayLengthUnit;

    /// <summary>A length in mm as value-card text in the display unit ("12.5 mm", "0.4921 in").</summary>
    private string Fmt(double mm) => Core.Expressions.UnitText.FormatLength(mm, Unit);

    /// <summary>Typed length text as it is stored: a bare number means the display unit (see UnitText).</summary>
    private string LengthInput(string text) =>
        Core.Expressions.UnitText.LengthFromInput(text, Unit, (S.Result?.Parameters ?? Core.Eval.ParameterTable.Build(S.Doc)).EvaluateQuantity);

    /// <summary>
    /// A click on a model edge's end, midpoint or centre: projects the edge into the sketch (once) and snaps to the
    /// projected point, or to the projected line's midpoint (a midpoint constraint), so the new geometry follows the model.
    /// </summary>
    private SketchSnap ResolveModelSnap(SketchModel m, SketchSnap click)
    {
        var ms = _modelSnap; var sk = S.ActiveSketch;
        if (ms == null || sk == null) return new SketchSnap(click.Position);
        List<int> ids;
        try { ids = SketchProjection.EnsureProjected(S, sk, ms.BodyKey, ms.Edge, ms.Topo); }
        catch (Exception e) when (e is Kernel.KernelException or InvalidOperationException) { return new SketchSnap(click.Position); }
        if (ids.Count == 0) return new SketchSnap(click.Position);
        if (ms.Kind == ModelSnapKind.Mid && ids.FirstOrDefault(id => m.Curve(id).Type is SkCurveType.Line or SkCurveType.Arc, -1) is >= 0 and var mid)
            return new SketchSnap(m.ToCurve2d(mid).PointAt(0.5), MidCurveId: mid);
        var near = ids.SelectMany(id => m.Curve(id).PointIds).Distinct().OrderBy(q => Vec2d.Distance(m.Point(q).Position, ms.Position)).First();
        return Vec2d.Distance(m.Point(near).Position, ms.Position) <= Math.Max(_px * 2, 1e-6)
            ? new SketchSnap(m.Point(near).Position, PointId: near) : new SketchSnap(click.Position);
    }

    /// <summary>Lines within half a degree of parallel (or anti-parallel) are dimensioned by their distance.</summary>
    private static bool LinesParallel(SketchModel m, SkCurve a, SkCurve b)
    {
        var d1 = m.Point(a.PointIds[1]).Position - m.Point(a.PointIds[0]).Position;
        var d2 = m.Point(b.PointIds[1]).Position - m.Point(b.PointIds[0]).Position;
        if (d1.Length < 1e-12 || d2.Length < 1e-12) return false;
        return Math.Abs(Vec2d.Cross(d1.Normalized(), d2.Normalized())) < Math.Sin(MathX.Rad(0.5));
    }

    /// <summary>What a placing click makes from the picked entities (for the hint): "angle", "distance", "diameter", ...</summary>
    private string DimensionKind(SketchModel m)
    {
        var curves = _dimRefs.Select(id => m.Curves.FirstOrDefault(c => c.Id == id)).ToList();
        if (_dimRefs.Count == 1)
            return curves[0]?.Type switch { SkCurveType.Circle => "diameter", SkCurveType.Arc => "radius", SkCurveType.Line => "length", _ => "dimension" };
        if (curves[0] is { Type: SkCurveType.Line } a && curves[1] is { Type: SkCurveType.Line } b) return LinesParallel(m, a, b) ? "distance between the parallel lines" : "angle";
        if (m.AreConcentric(_dimRefs[0], _dimRefs[1])) return "gap between the circles";
        return "distance";
    }

    /// <summary>Pick tools (Dimension, Trim, Extend, Fillet): the entity under the cursor and the ones already picked.</summary>
    private void DrawPicks(IPainter p, Theme t, Func<Vec2d, Vec2f> S)
    {
        var m = Model; if (m == null) return;
        void Mark(int id, Col col)
        {
            if (m.IsCurve(id)) p.Polyline(m.ToCurve2d(id).Polyline(_px).Select(S).ToArray(), 3.2f, col);
            else if (m.IsPoint(id)) { var s = S(m.Point(id).Position); p.FillCircle(s, 5.5f, col); }
        }
        if (Tool == SketchTool.Dimension) foreach (var id in _dimRefs) Mark(id, t.Selected);
        if (Hover.Kind is HitKind.Point or HitKind.Curve && !_dimRefs.Contains(Hover.Id) && (Tool != SketchTool.Fillet || Hover.Kind == HitKind.Point))
            Mark(Hover.Id, t.Preselect);
        // With entities picked, the dimension a click would place follows the cursor (its kind and current value),
        // so it is clear that the next click places it. Not while the cursor is over another pickable entity.
        if (Tool == SketchTool.Dimension && _dimRefs.Count > 0 && !HasPrompt
            && !(Hover.Kind is HitKind.Point or HitKind.Curve && !_dimRefs.Contains(Hover.Id) && _dimRefs.Count < 2)
            && PlanDimension(m, _dimRefs.ToArray(), _cursor, report: false) is { } d)
        {
            var text = d.Type switch { SkConstraintType.Diameter => "⌀" + d.Initial, SkConstraintType.Radius => "R" + d.Initial, _ => d.Initial };
            var at = S(_cursor) + new Vec2f(14, -26);
            var size = p.MeasureText(text, FontSize.Small);
            var box = new Rect(at.X, at.Y, size.X + 12, size.Y + 6);
            p.FillRoundRect(box, 4, t.FloatingPanel);
            p.StrokeRoundRect(box, 4, 1, t.Preselect);
            p.TextIn(text, box, t.Text, HAlign.Center, FontSize.Small);
        }
    }

    private void FinishSpline(SketchModel m)
    {
        var clicks = _clicks.ToList();
        for (int i = clicks.Count - 1; i > 0; i--) if (clicks[i].Position.ApproxEquals(clicks[i - 1].Position, _px * 2)) clicks.RemoveAt(i);
        if (clicks.Count >= 2)
        {
            var id = m.AddSpline(clicks.Select(c => c.Position).ToList(), ConstructionMode);
            // Fit points follow the clicks (a closed spline repeats its first point: attach that one once).
            var fit = m.Curve(id).PointIds;
            var done = new HashSet<int>();
            for (int i = 0; i < fit.Count && i < clicks.Count; i++) if (done.Add(fit[i])) m.Attach(fit[i], clicks[i]);
            Commit("Spline");
        }
        _clicks.Clear();
    }

    public bool OnKey(KeyPress k)
    {
        if (HasPrompt) return false;
        if (_textDialog is { IsOpen: true } dlg)
        {
            if (k.Key is "Enter" or "KeypadEnter") dlg.Commit();
            else if (k.Key == "Escape") dlg.Cancel();
            return true; // the TEXT panel owns the keyboard
        }
        switch (k.Key)
        {
            case "Escape":
                if (_clicks.Count > 0 || _dimRefs.Count > 0 || _chainStart >= 0) { _clicks.Clear(); _dimRefs.Clear(); _chainStart = -1; }
                else if (Tool != SketchTool.Select) Tool = SketchTool.Select;
                else return false;
                _wb.RequestRedraw();
                return true;
            case "Enter":
            case "KeypadEnter":
                if (Tool == SketchTool.Spline && Model != null) { FinishSpline(Model); return true; }
                return false;
            case "Equal" or "KeypadAdd" when Tool == SketchTool.Polygon: PolygonSides = Math.Min(64, PolygonSides + 1); return true;
            case "Minus" or "KeypadSubtract" when Tool == SketchTool.Polygon: PolygonSides = Math.Max(3, PolygonSides - 1); return true;
        }
        return false;
    }

    /// <summary>
    /// Evaluates a typed expression ("2 mm", "d1 / 2") with the document's parameters: lengths in mm, angles in
    /// radians.
    /// </summary>
    private double Evaluate(string text, Util.UnitKind kind)
    {
        try { return (S.Result?.Parameters ?? Core.Eval.ParameterTable.Build(S.Doc)).Evaluate(text, kind); }
        catch (Core.Expressions.ExpressionException e) { S.Report(ReportLevel.Error, e.Message); return double.NaN; }
    }

    // ---------------- value prompt ----------------

    /// <summary>
    /// Opens the floating value card at a sketch point; <paramref name="done"/> receives the text on Enter.
    /// </summary>
    private void Prompt(string label, string initial, Vec2d at, Action<string> done)
    {
        _promptLabel = label; _promptText = initial; _promptAt = at; _promptDone = done;
        _wb.Ui.FocusText("sketch:prompt", initial);
    }

    // ---------------- drawing ----------------

    /// <summary>
    /// Draws the tool previews, snap glyph, box selection, value boxes and value card; <paramref name="S"/> maps
    /// sketch coordinates to screen pixels.
    /// </summary>
    public void Draw(IPainter p, Theme t, Func<Vec2d, Vec2f> S, Ui ui)
    {
        var col = ConstructionMode ? t.SketchConstruction : t.SketchCurve;
        UpdateHud(ui);
        // Sizes typed in the value boxes override the mouse.
        var c = _hud.Count > 0 ? HudTarget() : _cursor;
        void L(Vec2d a, Vec2d b) => p.Line(S(a), S(b), 1.6f, col);
        switch (Tool)
        {
            case SketchTool.Line when _clicks.Count == 1:
                L(_clicks[0].Position, c);
                break;
            case SketchTool.Rectangle when _clicks.Count == 1:
                {
                    var a = _clicks[0].Position;
                    L(a, new Vec2d(c.X, a.Y)); L(new Vec2d(c.X, a.Y), c); L(c, new Vec2d(a.X, c.Y)); L(new Vec2d(a.X, c.Y), a);
                    break;
                }
            case SketchTool.CenterRectangle when _clicks.Count == 1:
                {
                    var o = _clicks[0].Position; var d = c - o;
                    var a = o - d; L(a, new Vec2d(c.X, a.Y)); L(new Vec2d(c.X, a.Y), c); L(c, new Vec2d(a.X, c.Y)); L(new Vec2d(a.X, c.Y), a);
                    break;
                }
            case SketchTool.Circle when _clicks.Count == 1:
                {
                    var r = Vec2d.Distance(_clicks[0].Position, c);
                    if (r > 0) p.Polyline(new CircleSeg2d(_clicks[0].Position, r).Polyline(_px).Select(S).ToArray(), 1.6f, col);
                    break;
                }
            case SketchTool.Arc when _clicks.Count >= 1:
                if (_clicks.Count == 1) L(_clicks[0].Position, c);
                else if (ArcSeg2d.FromThreePoints(_clicks[0].Position, c, _clicks[1].Position) is { } arc) p.Polyline(arc.Polyline(_px).Select(S).ToArray(), 1.6f, col);
                break;
            case SketchTool.Polygon when _clicks.Count == 1:
                {
                    var o = _clicks[0].Position; var r = Vec2d.Distance(o, c); var a0 = (c - o).Angle;
                    if (r > 0) p.Polyline(Loop2d.RegularPolygon(o, r, PolygonSides, a0).ToPolygon().Select(S).ToArray(), 1.6f, col, closed: true);
                    break;
                }
            case SketchTool.Slot when _clicks.Count >= 1:
                L(_clicks[0].Position, _clicks.Count > 1 ? _clicks[1].Position : c);
                break;
            case SketchTool.Spline when _clicks.Count >= 1:
                {
                    var pts = _clicks.Select(k => k.Position).Append(c).ToList();
                    for (int i = pts.Count - 1; i > 0; i--) if (pts[i].ApproxEquals(pts[i - 1], 1e-9)) pts.RemoveAt(i);
                    if (pts.Count >= 2) p.Polyline(SplineSeg2d.Interpolate(pts).Polyline(_px).Select(S).ToArray(), 1.6f, col);
                    foreach (var k in _clicks) p.FillCircle(S(k.Position), 3, col);
                    break;
                }
        }
        if (Tool is SketchTool.Dimension or SketchTool.Trim or SketchTool.Extend or SketchTool.Fillet) DrawPicks(p, t, S);
        // Snap glyph: a box on a point or the sketch origin, a ring on a curve or an origin axis.
        if (DrawsSnap && !HudApplies)
        {
            if (_modelSnap is { } ms && _snap.External)
            {
                // The model edge it belongs to, faintly, and the glyph: a box on an end, a triangle on a midpoint, a ring on a centre.
                if (ms.Outline.Length >= 2) p.Polyline(ms.Outline.Select(S).ToArray(), 1.4f, t.Preselect.WithAlpha(170));
                var s = S(_snap.Position);
                if (ms.Kind == ModelSnapKind.Mid) Triangle(p, s, t.Accent);
                else if (ms.Kind == ModelSnapKind.Center) { p.StrokeCircle(s, 6, 1.5f, t.Accent); p.FillCircle(s, 2, t.Accent); }
                else p.StrokeRoundRect(new Rect(s.X - 6, s.Y - 6, 12, 12), 2, 1.5f, t.Accent);
            }
            else if (_snap.MidCurveId >= 0) Triangle(p, S(_snap.Position), t.Accent);
            else if (_snap.IsPoint) { var s = S(_snap.Position); p.StrokeRoundRect(new Rect(s.X - 6, s.Y - 6, 12, 12), 2, 1.5f, t.Accent); }
            else if (_snap.CurveId >= 0 || _snap.Axis != SketchAxis.None) { var s = S(c); p.StrokeCircle(s, 5, 1.5f, t.Accent); }
        }
        if (_boxSelect)
        {
            var a = S(_boxStart); var b = S(_cursor);
            var r = Rect.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
            bool crossing = _cursor.X < _boxStart.X;
            p.FillRect(r, (crossing ? t.Success : t.Accent).WithAlpha(30));
            p.StrokeRect(r, 1, crossing ? t.Success : t.Accent);
        }
        // Value boxes of the shape being drawn.
        if (_hud.Count > 0 && _clicks.Count > 0) DrawHud(p, t, S, ui, c);
        // Value prompt.
        PromptHot = false;
        if (_promptDone != null) DrawPrompt(p, t, S, ui);
        _textDialog?.Draw(p.CurrentClip);
    }

    private static void Triangle(IPainter p, Vec2f c, Col col)
    {
        var a = new Vec2f(c.X, c.Y - 7); var b = new Vec2f(c.X - 6.5f, c.Y + 5); var d = new Vec2f(c.X + 6.5f, c.Y + 5);
        p.Polyline(new[] { a, b, d }, 1.5f, col, closed: true);
    }

    /// <summary>Tools that place points show the snap glyph.</summary>
    private bool DrawsSnap => Tool is not (SketchTool.Select or SketchTool.Trim or SketchTool.Extend or SketchTool.Dimension or SketchTool.Fillet);

    /// <summary>
    /// The value card (dimension value, fillet radius): drawn at its anchor plus the offset it was last dragged to, kept
    /// inside the viewport. Dragging anywhere on it except the value field moves it; the field keeps focus meanwhile.
    /// </summary>
    private void DrawPrompt(IPainter p, Theme t, Func<Vec2d, Vec2f> S, Ui ui)
    {
        const float w = 196, h = 30;
        var view = p.CurrentClip;
        var at = S(_promptAt);
        var home = new Vec2f(at.X - w / 2, at.Y - h / 2);
        // (Never over the view cube's corner: moved off it, to its left or below.)
        Rect Place(Vec2f off) => new Rect(
            Math.Clamp(home.X + off.X, view.X + 4, Math.Max(view.X + 4, view.Right - w - 4)),
            Math.Clamp(home.Y + off.Y, view.Y + 4, Math.Max(view.Y + 4, view.Bottom - h - 4)), w, h).KeptOff(_wb.View3D?.CubeCorner ?? Rect.Empty, view);
        var prev = ui.Layer; ui.Layer = 60;
        var box = Place(s_promptOffset);
        var field = new Rect(box.X + 78, box.Y + 3, box.W - 84, box.H - 6);
        var cardId = ui.Id("sketch:prompt:card");
        if (ui.Active == cardId || !field.Contains(ui.In.Mouse))
        {
            var (hov, held, _) = ui.Behavior(cardId, box);
            if (held && ui.In.Pressed[0]) { _promptGrab = ui.In.Mouse - new Vec2f(box.X - home.X, box.Y - home.Y); ui.KeepFocus(); }
            if (held)
            {
                // Store the clamped offset so dragging back from an edge moves the card at once.
                var moved = Place(ui.In.Mouse - _promptGrab);
                s_promptOffset = new Vec2f(moved.X - home.X, moved.Y - home.Y);
                box = moved;
                field = new Rect(box.X + 78, box.Y + 3, box.W - 84, box.H - 6);
            }
            if (hov || held) { PromptHot = true; _wb.Platform.SetCursor(UiCursor.Move); }
        }
        ui.Block(box, 60);
        p.Shadow(box, 6, 10, t.Shadow);
        p.FillRoundRect(box, 6, t.FloatingPanel);
        p.StrokeRoundRect(box, 6, 1, t.PanelBorder);
        // Grip dots: the card is a drag handle.
        for (int gx = 0; gx < 2; gx++)
            for (int gy = 0; gy < 3; gy++)
                p.FillCircle(new Vec2f(box.X + 8 + gx * 4, box.CenterY - 4 + gy * 4), 1.1f, t.TextDim);
        p.TextIn(_promptLabel ?? "", new Rect(box.X + 17, box.Y, 60, box.H), t.TextDim, HAlign.Left, FontSize.Small);
        var text = _promptText;
        if (ui.TextField(field, "sketch:prompt", ref text))
        {
            var done = _promptDone!; _promptDone = null;
            done(text);
        }
        else if (!ui.IsEditingText) _promptDone = null; // Escape or focus lost
        ui.Layer = prev;
    }

    // ---------------- typed sizes while drawing (Fusion's value boxes) ----------------

    /// <summary>One value box of the shape being drawn: locked values stay put when the mouse moves.</summary>
    private sealed class HudField
    {
        public required string Name;
        public bool Angle;
        public bool Locked;
        public string Text = "";
        public double Value;
    }

    private List<HudField> _hud = new();
    private (SketchTool Tool, int Clicks, Vec2d Anchor)? _hudKey;
    /// <summary>Field being typed in (keyboard focus), the last field used (Tab and typing go on from it), and a counter
    /// that gives each shape fresh field ids so a commit left over from the previous shape never reaches the next one.</summary>
    private int _hudFocus = -1, _hudCurrent = -1, _hudSerial;
    private string _hudLive = "", _hudFocusInitial = "";
    private double? _hudLiveValue;
    /// <summary>Typed text per box captured when the shape is placed (becomes the dimension expressions).</summary>
    private List<string?>? _placedTexts;

    private string HudId(int i) => $"sketch:hud:{_hudSerial}:{i}";

    /// <summary>Value boxes for the tool and click state: line length/angle, rectangle width/height, circle or polygon diameter.</summary>
    private List<(string Name, bool Angle)> HudSpec() => _clicks.Count != 1 ? new() : Tool switch
    {
        SketchTool.Line => new() { ("Length", false), ("Angle", true) },
        SketchTool.Rectangle or SketchTool.CenterRectangle => new() { ("Width", false), ("Height", false) },
        SketchTool.Circle or SketchTool.Polygon => new() { ("Diameter", false) },
        _ => new(),
    };

    /// <summary>Value of box <paramref name="i"/> when it overrides the mouse: locked, or being typed in (and edited).</summary>
    private double? Applied(int i)
    {
        if (i < 0 || i >= _hud.Count) return null;
        if (_hud[i].Locked) return _hud[i].Value;
        return i == _hudFocus && _hudLive.Trim() != _hudFocusInitial.Trim() ? _hudLiveValue : null;
    }

    private string? AppliedText(int i) =>
        Applied(i) == null ? null : _hud[i].Locked ? _hud[i].Text : _hudLive.Trim();

    private bool HudApplies
    {
        get { for (int i = 0; i < _hud.Count; i++) if (Applied(i) != null) return true; return false; }
    }

    /// <summary>The point the shape's next click goes to: the mouse, with typed sizes applied (direction from the mouse).</summary>
    private Vec2d HudTarget()
    {
        var c = _cursor;
        if (_hud.Count == 0 || _clicks.Count == 0) return c;
        var a = _clicks[0].Position; var d = c - a;
        var dir = d.Length > 1e-12 ? d / d.Length : new Vec2d(1, 0);
        switch (Tool)
        {
            case SketchTool.Line:
                {
                    var ang = Applied(1); var len = Applied(0);
                    if (ang is { } t) dir = Vec2d.FromAngle(t);
                    var l = len ?? (ang != null ? Math.Max(0, Vec2d.Dot(d, dir)) : d.Length);
                    return a + dir * l;
                }
            case SketchTool.Rectangle:
            case SketchTool.CenterRectangle:
                {
                    double k = Tool == SketchTool.CenterRectangle ? 0.5 : 1;
                    // The corner stays in the mouse's quadrant; a centre rectangle's typed sizes are halved (they span
                    // both sides).
                    double sx = d.X < 0 ? -1 : 1, sy = d.Y < 0 ? -1 : 1;
                    var w = Applied(0) is { } W ? W * k : Math.Abs(d.X);
                    var h = Applied(1) is { } H ? H * k : Math.Abs(d.Y);
                    return a + new Vec2d(sx * w, sy * h);
                }
            case SketchTool.Circle:
            case SketchTool.Polygon:
                return Applied(0) is { } D ? a + dir * (D / 2) : c;
        }
        return c;
    }

    /// <summary>
    /// Where a click of the mouse puts the shape's point: where the mouse is, moved the hair it takes for the
    /// shape to have just the sizes its boxes show.
    /// </summary>
    /// <remarks>
    /// The boxes show a size to two places of a millimetre (four of an inch), and the mouse is never on a round
    /// number: a circle drawn by hand came out 100.99867 across and read 101. Whatever was then made to fit it by
    /// the number read (a round of 50.5 on a post of 50.49934) did not fit. So a click that is not snapped onto
    /// anything gives the shape the sizes shown: 101. The point lands within half the last place shown of the
    /// mouse, 0.005 mm, which cannot be seen. A click snapped onto a point, a curve or an axis goes where it
    /// snapped; a size that would round to nothing is left as it is.
    /// </remarks>
    private Vec2d AsShown(SketchSnap snap, Vec2d cursor)
    {
        if (_hud.Count == 0 || _clicks.Count == 0 || snap.IsPoint || snap.CurveId >= 0 || snap.Axis != SketchAxis.None) return cursor;
        return ShownTarget(Tool, _clicks[0].Position, cursor, Unit == "mm" ? 0.01 : 1e-4 * Util.Units.Get(Unit).ToBase);
    }

    /// <summary>The point nearest <paramref name="cursor"/> that gives a shape begun at <paramref name="first"/> sizes that are whole numbers of <paramref name="step"/> (see <see cref="AsShown"/>): a line's length, a rectangle's sides, a circle's or polygon's diameter.</summary>
    internal static Vec2d ShownTarget(SketchTool tool, Vec2d first, Vec2d cursor, double step)
    {
        double Even(double size) { double even = Math.Round(size / step) * step; return even > 0 ? even : size; }
        var d = cursor - first;
        switch (tool)
        {
            case SketchTool.Line:
                return d.Length > 1e-12 ? first + d * (Even(d.Length) / d.Length) : cursor;
            case SketchTool.Rectangle:
                return first + new Vec2d(Math.Sign(d.X) * Even(Math.Abs(d.X)), Math.Sign(d.Y) * Even(Math.Abs(d.Y)));
            // (These two show the size across: twice what lies between the first point and the mouse.)
            case SketchTool.CenterRectangle:
                return first + new Vec2d(Math.Sign(d.X) * Even(2 * Math.Abs(d.X)) / 2, Math.Sign(d.Y) * Even(2 * Math.Abs(d.Y)) / 2);
            case SketchTool.Circle:
            case SketchTool.Polygon:
                return d.Length > 1e-12 ? first + d * (Even(2 * d.Length) / 2 / d.Length) : cursor;
            default:
                return cursor;
        }
    }

    /// <summary>What box <paramref name="i"/> shows while it follows the mouse.</summary>
    private string MouseText(int i)
    {
        if (_clicks.Count == 0) return "";
        var a = _clicks[0].Position; var c = HudTarget(); var d = c - a;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        double v = (Tool, i) switch
        {
            (SketchTool.Line, 0) => d.Length,
            (SketchTool.Line, _) => MathX.Deg(d.Length > 1e-12 ? d.Angle : 0),
            (SketchTool.Rectangle, 0) => Math.Abs(d.X),
            (SketchTool.Rectangle, _) => Math.Abs(d.Y),
            (SketchTool.CenterRectangle, 0) => 2 * Math.Abs(d.X),
            (SketchTool.CenterRectangle, _) => 2 * Math.Abs(d.Y),
            _ => 2 * d.Length,
        };
        // Lengths in the display unit (bare, like what one would type: a bare number means that unit).
        if (!_hud[i].Angle) return (v / Util.Units.Get(Unit).ToBase).ToString(Unit == "mm" ? "0.##" : "0.####", inv);
        return v.ToString("0.#", inv);
    }

    private double? TryEval(string text, bool angle)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            var v = (S.Result?.Parameters ?? Core.Eval.ParameterTable.Build(S.Doc)).Evaluate(angle ? text : LengthInput(text), angle ? Util.UnitKind.Angle : Util.UnitKind.Length);
            return double.IsFinite(v) && (angle || v > 0) ? v : null;
        }
        catch (Exception e) when (e is Core.Expressions.ExpressionException or ArgumentException or KeyNotFoundException) { return null; }
    }

    /// <summary>
    /// Per frame, before the boxes are drawn: resets them for a new shape; with no box focused, typing a number starts the
    /// next unlocked box, Tab / Shift+Tab focus the next / previous box and Enter places the shape when a size is locked.
    /// </summary>
    private void UpdateHud(Ui ui)
    {
        var spec = HudSpec();
        (SketchTool, int, Vec2d)? key = spec.Count == 0 ? null : (Tool, _clicks.Count, _clicks[0].Position);
        if (!Equals(key, _hudKey))
        {
            _hudKey = key;
            _hud = spec.Select(f => new HudField { Name = f.Name, Angle = f.Angle }).ToList();
            _hudFocus = -1; _hudCurrent = -1; _hudSerial++; _hudLive = ""; _hudFocusInitial = ""; _hudLiveValue = null;
        }
        if (_hud.Count == 0 || ui.IsEditingText || HasPrompt || _textDialog is { IsOpen: true }) return;
        if (ui.In.Text.Length > 0 && (char.IsDigit(ui.In.Text[0]) || ui.In.Text[0] is '.' or '('))
        {
            // The box's field inserts the typed character itself when it is drawn this frame.
            int j = -1;
            // The next unlocked box after the last one used, wrapping round; the double modulo keeps the index
            // positive when _hudCurrent is −1.
            for (int n = 1; n <= _hud.Count && j < 0; n++) { var k = ((_hudCurrent + n) % _hud.Count + _hud.Count) % _hud.Count; if (!_hud[k].Locked) j = k; }
            FocusHud(ui, j < 0 ? 0 : j, "", selectAll: false);
        }
        else if (ui.In.TakeKey("Tab", Mods.Shift)) FocusHud(ui, Step(-1), null);
        else if (ui.In.TakeKey("Tab")) FocusHud(ui, Step(1), null);
        else if (_hud.Any(f => f.Locked) && (ui.In.TakeKey("Enter") || ui.In.TakeKey("KeypadEnter"))) FinishFromHud();
    }

    private int Step(int dir) => _hudCurrent < 0 ? (dir > 0 ? 0 : _hud.Count - 1) : ((_hudCurrent + dir) % _hud.Count + _hud.Count) % _hud.Count;

    /// <summary>Gives box <paramref name="i"/> the keyboard: its locked value or the mouse value, selected so typing replaces it.</summary>
    private void FocusHud(Ui ui, int i, string? initial, bool selectAll = true)
    {
        var shown = initial ?? (_hud[i].Locked ? _hud[i].Text : MouseText(i));
        ui.FocusText(HudId(i), shown, selectAll);
        _hudFocus = i; _hudCurrent = i; _hudFocusInitial = shown; _hudLive = shown; _hudLiveValue = TryEval(shown, _hud[i].Angle);
    }

    /// <summary>Places the shape's last click where the typed sizes put it (Enter with sizes locked).</summary>
    private void FinishFromHud()
    {
        if (Model is { } m && _clicks.Count > 0 && _hud.Count > 0) PlaceClick(m, new SketchSnap(HudTarget()));
    }

    /// <summary>
    /// A box's field ended editing: Enter locks the value (and places the shape once every size is locked), Tab locks a
    /// typed value and moves to the next box (Shift+Tab: previous), a click elsewhere keeps a typed value. An emptied box
    /// unlocks (follows the mouse again). Returns true when the shape was placed.
    /// </summary>
    private bool HudCommit(Ui ui, int i, string text, string? endKey)
    {
        var f = _hud[i];
        bool edited = text.Trim() != _hudFocusInitial.Trim();
        bool enter = endKey is "Enter" or "KeypadEnter";
        _hudFocus = -1; _hudCurrent = i; _hudLive = ""; _hudLiveValue = null;
        if (string.IsNullOrWhiteSpace(text)) f.Locked = false;
        else if (enter || edited)
        {
            // The stored text (it becomes the dimension's expression) carries the display unit for a bare number.
            if (TryEval(text, f.Angle) is { } v) { f.Locked = true; f.Value = v; f.Text = f.Angle ? text.Trim() : LengthInput(text.Trim()); }
            else
            {
                S.Report(ReportLevel.Warning, $"{f.Name}: '{text.Trim()}' is not a valid {(f.Angle ? "angle" : "positive length")}.");
                FocusHud(ui, i, text, selectAll: false);
                return false;
            }
        }
        if (endKey == "Tab") { FocusHud(ui, Step(ui.In.Shift ? -1 : 1), null); return false; }
        if (enter && _hud.All(h => h.Locked)) { FinishFromHud(); return true; }
        return false;
    }

    /// <summary>Adds a driving dimension for a typed size (driven when the shape is already constrained there).</summary>
    private void TypedDimension(SketchModel m, int field, SkConstraintType type, params int[] refs) => TypedDimension(m, field, type, null, refs);

    private void TypedDimension(SketchModel m, int field, SkConstraintType type, Vec2d? label, params int[] refs)
    {
        if (_placedTexts == null || field >= _placedTexts.Count || _placedTexts[field] is not { } expr) return;
        // A typed size that would over-constrain the shape (already fixed by its snaps) becomes a driven (reference)
        // dimension.
        var driving = !m.WouldOverConstrain(type, refs);
        var id = m.AddDimension(type, expr, refs);
        if (!driving) m.Constraint(id).Driving = false;
        if (label is { } at) m.SetDimensionLabel(m.Constraint(id), at);
    }

    /// <summary>Typed rectangle sizes: width on the first (horizontal) edge, height on the second, labels outside the box.</summary>
    private void TypedRectangleDimensions(SketchModel m, List<int> ids)
    {
        var e0 = m.Curve(ids[0]).PointIds; var e1 = m.Curve(ids[1]).PointIds;
        var a = m.Point(e0[0]).Position; var b = m.Point(e1[1]).Position; // opposite corners
        var mid = (a + b) * 0.5; var gap = 22 * _px;
        TypedDimension(m, 0, SkConstraintType.Distance, new Vec2d(mid.X, a.Y + Math.Sign(a.Y - mid.Y) * gap), e0.ToArray());
        TypedDimension(m, 1, SkConstraintType.Distance, new Vec2d(b.X + Math.Sign(b.X - mid.X) * gap, mid.Y), e1.ToArray());
    }

    /// <summary>
    /// The value boxes beside the shape (width under/over the edge at the cursor, height beside the other edge, line
    /// length at its middle, diameter and angle by the cursor). Locked boxes get an accent frame and a padlock.
    /// </summary>
    private void DrawHud(IPainter p, Theme t, Func<Vec2d, Vec2f> S, Ui ui, Vec2d target)
    {
        const float W = 70, H = 20;
        var a = _clicks[0].Position;
        var view = p.CurrentClip;
        Rect At(Vec2f ctr) => new(Math.Clamp(ctr.X - W / 2, view.X + 4, Math.Max(view.X + 4, view.Right - W - 22)),
                                  Math.Clamp(ctr.Y - H / 2, view.Y + 4, Math.Max(view.Y + 4, view.Bottom - H - 4)), W, H);
        static Vec2f Away(Vec2f from, Vec2f to, float dist)
        {
            var d = to - from; var l = d.Length;
            return l > 0.5f ? to + d * (dist / l) : to + new Vec2f(0, dist);
        }
        var rects = new Rect[_hud.Count];
        var st = S(target);
        switch (Tool)
        {
            case SketchTool.Line:
                {
                    var sa = S(a); var mid = (sa + st) * 0.5f; var d = st - sa; var l = d.Length;
                    var n = l > 0.5f ? new Vec2f(d.Y / l, -d.X / l) : new Vec2f(0, -1);
                    // The line's normal, turned to point up on screen (y down), so the length box sits above the line.
                    if (n.Y > 0) n = n * -1;
                    rects[0] = At(mid + n * 18);
                    rects[1] = At(st + new Vec2f(W / 2 + 14, H / 2 + 12));
                    break;
                }
            case SketchTool.Rectangle:
            case SketchTool.CenterRectangle:
                {
                    var o = Tool == SketchTool.CenterRectangle ? a - (target - a) : a;
                    var center = S((o + target) * 0.5);
                    rects[0] = At(Away(center, S(new Vec2d((o.X + target.X) / 2, target.Y)), H / 2 + 8));
                    rects[1] = At(Away(center, S(new Vec2d(target.X, (o.Y + target.Y) / 2)), W / 2 + 8));
                    break;
                }
            default:
                rects[0] = At(st + new Vec2f(W / 2 + 14, H / 2 + 12));
                break;
        }
        var prev = ui.Layer; ui.Layer = 55;
        for (int i = 0; i < _hud.Count; i++)
        {
            var f = _hud[i]; var id = HudId(i); var r = rects[i];
            ui.Block(r.Inset(-2), 55);
            var shown = f.Locked ? f.Text : MouseText(i);
            // A box that has focus but nothing typed yet keeps following the mouse (still selected, so typing replaces it).
            if (i == _hudFocus && !f.Locked && _hudLive.Trim() == _hudFocusInitial.Trim() && shown != _hudLive)
            {
                ui.ReplaceEditingText(id, shown);
                _hudLive = _hudFocusInitial = shown; _hudLiveValue = TryEval(shown, f.Angle);
            }
            var text = shown;
            if (ui.TextField(r, id, ref text, display: shown, textColor: f.Locked || _hudFocus == i ? t.Text : t.TextDim))
            {
                if (HudCommit(ui, i, text, ui.TextEndKey)) break; // the shape was placed: the boxes are gone
            }
            else if (ui.EditingText(id) is { } live)
            {
                if (_hudFocus != i) { _hudFocus = i; _hudCurrent = i; _hudFocusInitial = live; }
                if (live != _hudLive) { _hudLive = live; _hudLiveValue = TryEval(live, f.Angle); }
            }
            else if (_hudFocus == i) { _hudFocus = -1; _hudLive = ""; _hudLiveValue = null; } // Escape: unchanged
            if (f.Locked)
            {
                p.StrokeRoundRect(r.Inset(-1.5f), 4, 1.5f, t.Accent);
                SketchOverlay.DrawGlyph(p, SkConstraintType.Fix, new Rect(r.Right + 3, r.CenterY - 7.5f, 15, 15), t.Accent);
            }
        }
        ui.Layer = prev;
    }

    // ---------------- text ----------------

    /// <summary>Text tool click: places "TEXT" (last font and height) with its frame corner at the point and opens the panel.</summary>
    private void PlaceText(SketchModel m, Vec2d at)
    {
        if (TextDialog.IsOpen) TextDialog.Commit();
        var before = m.Texts.Select(t => t.Id).ToHashSet();
        var st = S.Call("sketch.text", new Dictionary<string, object?>
        {
            ["text"] = "TEXT", ["x"] = at.X, ["y"] = at.Y, ["height"] = SketchTextDialog.NextHeight, ["font"] = SketchTextDialog.NextFont,
        });
        var created = m.Texts.FirstOrDefault(t => !before.Contains(t.Id));
        if (st == OpStatus.Finished && created != null)
        {
            Tool = SketchTool.Select;
            S.Selection.Set(created.CurveIds.Select(c => new SelItem(SelKind.SketchCurve, S.ActiveSketchId!, c)).ToArray());
            TextDialog.Open(created.Id, isNew: true);
        }
        _wb.RequestRedraw();
    }

    /// <summary>Click on a text's glyphs: select it (its frame), start moving it; double-click opens the TEXT panel.</summary>
    private bool TextPress(SketchModel m, int textId, Vec2d p, bool doubleClick, Mods mods)
    {
        var t = m.Text(textId);
        if (doubleClick) { TextDialog.Open(textId, false); return true; }
        var items = t.CurveIds.Select(c => new SelItem(SelKind.SketchCurve, S.ActiveSketchId!, c)).ToArray();
        if ((mods & (Mods.Shift | Mods.Ctrl)) != 0) foreach (var i in items) S.Selection.Toggle(i);
        else S.Selection.Set(items);
        _textDrag = textId; _dragFrom = p; _dragMoved = false;
        _wb.RequestRedraw();
        return true;
    }
}
