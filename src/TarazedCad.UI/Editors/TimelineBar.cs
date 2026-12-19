using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// Fusion's parametric timeline: one icon per feature in evaluation order, the roll-back marker, playback
/// controls, drag-to-reorder, double-click to edit, context menu (suppress, rename, delete, roll here).
/// </summary>
/// <remarks>
/// Layout, left to right: four playback buttons, the lane of feature cells (30 px each, scrolled sideways with the
/// wheel), and the feature count. The marker is drawn in the gap before the cell of the first rolled-back feature:
/// marker position k means features 0..k-1 are evaluated and the rest are rolled back (greyed). The document stores
/// "at the end" as Marker = -1.
///
/// The bar shows one lane of the timeline: the design's features in Design, an add-on workspace's own in that
/// workspace (Flow). A lane's features stand together in the document, the design's first, so the bar draws the
/// stretch [start, start + count) and works in positions within it; <see cref="Absolute"/> turns one into the
/// document's marker. Rolling the design back rolls every later lane back with it (they are worked out from the
/// design); rolling an add-on's lane back leaves the design whole.
/// </remarks>
public sealed class TimelineBar
{
    private readonly Workbench _wb;
    private bool _draggingMarker;
    /// <summary>Marker position shown while it is dragged (0..feature count).</summary>
    private int _markerPreview = -1;
    private int _markerBeforeDrag;
    /// <summary>Id of the feature being dragged to a new place in the timeline (null = none).</summary>
    private string? _dragFeature;
    private float _dragStartX;
    /// <summary>Gap the dragged feature would be dropped into (0 = before the first feature).</summary>
    private int _dropIndex = -1;
    private float _scrollX;
    /// <summary>How far the row of features is scrolled: kept for each tab while another is in front.</summary>
    internal float ScrollX { get => _scrollX; set => _scrollX = Math.Max(0, value); }

    public TimelineBar(Workbench wb) { _wb = wb; }

    public void Draw(Rect r)
    {
        var ui = _wb.Ui; var p = ui.P; var t = ui.Theme; var s = _wb.Session; var doc = s.Doc;
        p.FillRect(r, t.TimelineBg);
        p.FillRect(new Rect(r.X, r.Y, r.W, 1), t.PanelBorder);

        // Playback controls.
        // ActiveCount = number of features before the marker; Move(-1) means "to the end".
        float bx = r.X + 8, by = r.CenterY - 12;
        var (start, count) = doc.LaneRange(_wb.Lane);
        _start = start; _count = count;
        int active = Math.Clamp(doc.ActiveCount - start, 0, count);
        if (ui.IconButton(new Rect(bx, by, 24, 24), "first", "Roll to the beginning", enabled: active > 0)) Move(0);
        bx += 26;
        if (ui.IconButton(new Rect(bx, by, 24, 24), "prev", "Step back", enabled: active > 0)) Move(active - 1);
        bx += 26;
        if (ui.IconButton(new Rect(bx, by, 24, 24), "next", "Step forward", enabled: active < count)) Move(active + 1);
        bx += 26;
        if (ui.IconButton(new Rect(bx, by, 24, 24), "last", "Roll to the end", enabled: active < count)) Move(count);
        bx += 34;

        var lane = Rect.FromLTRB(bx, r.Y + 6, r.Right - 70, r.Bottom - 6);
        p.FillRoundRect(lane, 4, t.Panel);
        p.StrokeRoundRect(lane, 4, 1, t.PanelBorder);
        const float cell = 30;
        var contentW = count * cell + 20;
        if (ui.IsMouseOver(lane) && (ui.In.WheelY != 0 || ui.In.WheelX != 0))
        {
            _scrollX -= (ui.In.WheelY + ui.In.WheelX) * 40; ui.In.WheelY = 0; ui.In.WheelX = 0;
        }
        _scrollX = Math.Clamp(_scrollX, 0, Math.Max(0, contentW - lane.W));
        p.PushClip(lane);
        float x0 = lane.X + 8 - _scrollX;
        var shownMarker = _draggingMarker ? _markerPreview : active;

        // An add-on's lane with nothing in it yet says whose history it is, so the empty bar is not taken for Design's.
        if (count == 0 && _wb.Addon is { } addon)
            p.TextIn($"{addon.Label} history: nothing yet. What is done in this workspace is listed here, apart from the design's.", lane.Inset(14, 0), t.TextDisabled, HAlign.Left, FontSize.Small);
        for (int i = 0; i < count; i++)
        {
            var f = doc.Features[start + i];
            var cr = new Rect(x0 + i * cell, lane.CenterY - 12, 26, 24);
            var id = ui.Id("tl:" + f.Id);
            var (hov, held, clicked) = ui.Behavior(id, cr);
            bool rolledBack = i >= shownMarker;
            bool selected = s.Selection.Contains(new SelItem(SelKind.Feature, f.Id)) || s.ActiveEdit?.Feature == f || s.ActiveSketchId == f.Id;
            var baseCol = f.Suppressed ? t.FeatureRolledBack : f.Health switch
            {
                FeatureHealth.Error => t.FeatureError,
                FeatureHealth.Warning => t.FeatureWarning,
                _ => t.FeatureOk,
            };
            if (rolledBack) baseCol = t.FeatureRolledBack;
            var bg = selected ? t.RowSelected : hov ? t.RowHover : t.Panel;
            p.FillRoundRect(cr, 4, bg);
            if (f.Health is FeatureHealth.Error or FeatureHealth.Warning && !rolledBack) p.StrokeRoundRect(cr, 4, 1.5f, baseCol);
            Icons.Draw(p, f.Info.Icon, cr.Inset(4, 3), rolledBack || f.Suppressed ? t.TextDisabled : t.IconColor, rolledBack || f.Suppressed);
            if (f.Suppressed) p.Line(new Vec2f(cr.X + 3, cr.Bottom - 3), new Vec2f(cr.Right - 3, cr.Y + 3), 1.5f, t.Error);
            // A feature's mark (a linked model's newer version or missing source, a flow study out of date), and a thin
            // bar along the cell's foot while it works in the background.
            if (LinkMark(f) is { } mark) Icons.Draw(p, mark, new Rect(cr.Right - 10, cr.Y - 2, 12, 12), t.IconColor);
            if (f is IFeatureMark { Busy: { } busy })
            {
                var bar = new Rect(cr.X + 2, cr.Bottom - 3, cr.W - 4, 2);
                p.FillRect(bar, t.TextDisabled);
                p.FillRect(new Rect(bar.X, bar.Y, bar.W * (float)Math.Clamp(busy, 0, 1), bar.H), t.Accent);
            }

            // Press on a cell and move more than 6 px sideways: the press becomes a reorder drag instead of a click.
            if (held && _dragFeature == null && Math.Abs(ui.In.Mouse.X - _dragStartX) > 6 && ui.In.Pressed[0] == false && ui.Active == id) { _dragFeature = f.Id; }
            if (hov && ui.In.Pressed[0]) _dragStartX = ui.In.Mouse.X;
            if (clicked && _dragFeature == null)
            {
                if (ui.In.DoubleClick) _wb.Call("timeline.edit_feature", new() { ["feature"] = f.Id }, invoke: true);
                else { s.Selection.Set(new SelItem(SelKind.Feature, f.Id)); _wb.RequestRedraw(); }
            }
            if (hov && ui.In.Pressed[1]) ui.OpenMenu("tlctx", ui.In.Mouse, _wb.FeatureContextMenu(f));
            var tip = $"{f.Name} — {f.Info.DisplayName}\n{f.Summary()}" + (f.HealthMessage != null ? $"\n⚠ {f.HealthMessage}" : "") +
                      (f is IFeatureMark { MarkTip: { } markTip } ? $"\n{markTip}" : "") +
                      (f.LastEvalMs > 0 ? $"\nCompute: {f.LastEvalMs:F1} ms" : "");
            ui.SetTooltip(id, tip, cr);
        }

        // Feature drag & drop (reorder).
        if (_dragFeature != null)
        {
            // Nearest gap between cells to the mouse, shown as an accent bar.
            var rel = ui.In.Mouse.X - x0;
            _dropIndex = Math.Clamp((int)Math.Round(rel / cell), 0, count);
            var dx = x0 + _dropIndex * cell - 3;
            p.FillRect(new Rect(dx, lane.Y + 4, 2, lane.H - 8), t.Accent);
            if (!ui.In.Down[0])
            {
                // Gap index to the feature's new index: taking it out first shifts the later gaps left by one.
                var from = doc.IndexOf(_dragFeature) - start;
                var to = _dropIndex > from ? _dropIndex - 1 : _dropIndex;
                if (from >= 0 && to != from) _wb.Call("timeline.reorder", new() { ["feature"] = _dragFeature, ["index"] = start + to });
                _dragFeature = null;
            }
        }

        // Marker.
        var mx = x0 + shownMarker * cell - 3;
        var markerRect = new Rect(mx - 5, lane.Y + 1, 10, lane.H - 2);
        var mid = ui.Id("tl:marker");
        var (mhov, mheld, _) = ui.Behavior(mid, markerRect.Inset(-3, 0));
        if (mhov && ui.In.Pressed[0] && !_draggingMarker) { _draggingMarker = true; _markerPreview = active; _markerBeforeDrag = doc.Marker; }
        if (_draggingMarker)
        {
            var np = Math.Clamp((int)Math.Round((ui.In.Mouse.X - x0) / cell), 0, count);
            if (np != _markerPreview)
            {
                _markerPreview = np;
                // Live roll-back preview without an undo step.
                doc.Marker = Absolute(np);
                s.Recompute();
            }
            if (!ui.In.Down[0])
            {
                // Released: put the original marker back and make the move once through the operator, so the whole
                // drag is a single undo step.
                _draggingMarker = false;
                var final = doc.Marker;
                doc.Marker = _markerBeforeDrag;
                if (final != _markerBeforeDrag) _wb.Call("timeline.move_marker", new() { ["position"] = final });
                else s.Recompute();
            }
        }
        var mc = mhov || _draggingMarker ? t.AccentHover : t.Marker;
        p.FillRect(new Rect(mx - 1, lane.Y + 2, 3, lane.H - 4), mc);
        p.FillTriangle(new Vec2f(mx - 6, lane.Y + 2), new Vec2f(mx + 7, lane.Y + 2), new Vec2f(mx + 0.5f, lane.Y + 9), mc);
        ui.SetTooltip(mid, "Timeline marker — drag to roll the design back", markerRect);
        p.PopClip();

        // Settings at right.
        var info = count == 1 ? "1 feature" : $"{count} features";
        p.TextIn(info, new Rect(lane.Right + 6, r.Y, r.Right - lane.Right - 8, r.H), t.TextDim, HAlign.Center, FontSize.Small);
    }

    // The lane on show, as it stood in the document at the last draw.
    private int _start, _count;

    /// <summary>
    /// A marker position within the lane on show (0..count) as the document's marker. The end of the design's lane, or
    /// of the last lane, is "at the end" (-1): everything is worked out. The start of an add-on's lane is the end of
    /// the design: the design whole, nothing of the add-on's yet.
    /// </summary>
    private int Absolute(int position)
    {
        var doc = _wb.Session.Doc;
        if (position >= _count) return _wb.Lane.Length == 0 || _start + _count >= doc.Features.Count ? -1 : _start + _count;
        return _start + position;
    }

    private void Move(int position) => _wb.Call("timeline.move_marker", new() { ["position"] = Absolute(position) });

    /// <summary>The mark a feature carries (Browser rows use it too): "link_update", "warning", "flow_stale", or null.</summary>
    internal static string? LinkMark(Feature f) => f is IFeatureMark m ? m.MarkIcon : null;
}
