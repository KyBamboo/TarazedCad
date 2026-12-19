using TarazedCad.Core.Charts;
using TarazedCad.Core.Data;
using TarazedCad.Core.Registry;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// A panel that shows a flow chart an add-on builds from the design (a measuring setup, say: the boxes on the bench
/// and the cables between them). The chart is built again every time the panel is drawn, so it always shows
/// the design as it stands. Drag to move the chart about; the wheel scrolls it. A node that stands for a feature is a
/// button: a click opens that feature for editing; a node for something not made yet starts the command that makes it.
/// </summary>
/// <remarks>
/// Drawn in Flow Designer's light theme whatever the program's own theme: it is a sheet of paper in the window, and
/// the same chart saved as a picture looks the same.
/// </remarks>
public sealed class ChartPanel : Editor
{
    private readonly string _workspace, _key;
    private Vec2f _pan;
    private Vec2f _dragFrom, _panFrom;
    private bool _dragging;

    public ChartPanel(Workbench wb, string workspace, string key) : base(wb) { _workspace = workspace; _key = key; }
    public override SpaceType Type => SpaceType.Panel;
    private PanelDef? Def => UiRegistry.Panels(_workspace).FirstOrDefault(p => p.Key == _key);
    public override string Title => Def?.Title ?? _key;
    public override string Icon => Def?.Icon ?? "feature";

    public override void Draw(Rect r)
    {
        P.FillRect(r, Col.Hex(FlowChart.Paper));
        if (Def?.Chart is not { } build) return;
        FlowChart chart;
        try { chart = build(Wb.Session); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or KeyNotFoundException)
        { P.TextIn("The chart could not be drawn: " + e.Message, r.Inset(12, 0), T.Error); return; }
        if (chart.Busy) Wb.RequestRedraw();
        var m = FlowChart.Metrics.Screen;
        var lay = chart.Arrange(m);
        float notesH = chart.Notes.Count * 16 + (chart.Notes.Count > 0 ? 8 : 0);
        float contentW = (float)lay.Width, contentH = (float)lay.NotesY - 12 + notesH;

        // Moving the chart: drag anywhere on it, or the wheel (Shift: sideways). It cannot be moved out of sight, and a
        // chart narrower than the panel sits in its middle.
        var id = Ui.Id("chart:" + _workspace + "/" + _key);
        var (hov, held, _) = Ui.Behavior(id, r);
        if (hov && Ui.In.Pressed[0]) { _dragging = true; _dragFrom = Ui.In.Mouse; _panFrom = _pan; }
        if (_dragging && held) _pan = _panFrom + (Ui.In.Mouse - _dragFrom);
        if (!Ui.In.Down[0]) _dragging = false;
        if (Ui.IsMouseOver(r) && (Ui.In.WheelY != 0 || Ui.In.WheelX != 0))
        {
            if (Ui.In.Shift) _pan = new Vec2f(_pan.X + Ui.In.WheelY * 40, _pan.Y); else _pan = new Vec2f(_pan.X + Ui.In.WheelX * 40, _pan.Y + Ui.In.WheelY * 40);
            Ui.In.WheelY = 0; Ui.In.WheelX = 0; Wb.RequestRedraw();
        }
        _pan = new Vec2f(contentW <= r.W ? 0 : Math.Clamp(_pan.X, r.W - contentW, 0), contentH <= r.H ? 0 : Math.Clamp(_pan.Y, r.H - contentH, 0));
        float ox = r.X + _pan.X + (contentW < r.W ? (r.W - contentW) / 2 : 0), oy = r.Y + _pan.Y;
        Vec2f At(double x, double y) => new(MathF.Round(ox + (float)x), MathF.Round(oy + (float)y));
        Rect Box(double x, double y, double w, double h) { var a = At(x, y); return new Rect(a.X, a.Y, (float)w, (float)h); }
        bool moved = (Ui.In.Mouse - _dragFrom).Length > 4;

        // What the chart is of, in its top left corner.
        P.TextIn(chart.Title + (chart.Sub.Length > 0 ? "   ·   " + chart.Sub : ""), new Rect(ox + (float)m.Left, oy + 2, Math.Max(contentW, r.W) - 2 * (float)m.Left, 16), Col.Hex(FlowChart.Dim), HAlign.Left, FontSize.Small);

        // Containers: a panel outlined in the container's colour, its title on a tinted strip along the top.
        foreach (var g in lay.Panels)
        {
            var (tint, edge, _) = FlowChart.RoleOf(g.Group.Role);
            var gr = Box(g.X, g.Y, g.W, g.H);
            P.FillRoundRect(gr, 8, Col.Hex(FlowChart.GroupFill));
            P.StrokeRoundRect(gr, 8, 1.2f, Col.Hex(edge));
            var strip = new Rect(gr.X + 6, gr.Y + 5, gr.W - 12, 16);
            P.FillRoundRect(strip, 5, Col.Hex(tint));
            P.TextIn(g.Group.Title, strip.Inset(8, 0), Col.Hex(edge), HAlign.Left, FontSize.Small);
        }

        // Connectors, then their labels on top of every line.
        var wire = Col.Hex(FlowChart.WireColor);
        foreach (var w in lay.Wires)
        {
            for (int k = 1; k < w.Points.Length; k++)
            {
                Vec2f a = At(w.Points[k - 1].X, w.Points[k - 1].Y), b = At(w.Points[k].X, w.Points[k].Y);
                if (!w.Link.Dashed) { P.Line(a, b, 1.5f, wire); continue; }
                // Dashes of 6 with gaps of 5, as the saved picture has them.
                float len = (b - a).Length;
                if (len < 1) continue;
                var dir = (b - a) * (1 / len);
                for (float d = 0; d < len; d += 11) P.Line(a + dir * d, a + dir * Math.Min(len, d + 6), 1.5f, wire);
            }
            // The arrow head, pointing along the last stretch.
            Vec2f tip = At(w.Points[^1].X, w.Points[^1].Y), from = At(w.Points[^2].X, w.Points[^2].Y);
            var along = tip - from;
            if (along.Length > 0.5f)
            {
                along = along * (1 / along.Length);
                var across = new Vec2f(-along.Y, along.X);
                P.FillTriangle(tip, tip - along * 8 + across * 4, tip - along * 8 - across * 4, wire);
            }
        }
        foreach (var w in lay.Wires)
        {
            if (w.Link.Label.Length == 0) continue;
            float tw = P.MeasureText(w.Link.Label, FontSize.Small).X + 8;
            var c = At(w.LabelX, w.LabelY);
            var chip = new Rect(MathF.Round(c.X - tw / 2), c.Y - 9, tw, 18);
            P.FillRoundRect(chip, 4, Col.White);
            P.TextIn(w.Link.Label, chip, Col.Hex(FlowChart.Ink), HAlign.Center, FontSize.Small);
        }

        // Nodes: a heading in the node's colour, the rest below it, all centred.
        var sel = Wb.Session.Selection;
        foreach (var b in lay.Boxes)
        {
            var n = b.Node;
            var (fill, edge, text) = FlowChart.RoleOf(n.Role);
            var br = Box(b.X, b.Y, b.W, b.H);
            bool acts = n.Feature != null || n.Operator != null;
            bool over = acts && Ui.IsMouseOver(br) && r.Contains(Ui.In.Mouse);
            bool selected = n.Selected || (n.Feature != null && (sel.Contains(new SelItem(SelKind.Feature, n.Feature)) || Wb.Session.ActiveEdit?.Feature.Id == n.Feature));
            float round = n.Pill ? br.H / 2 : 8;
            P.FillRoundRect(br, round, Col.Hex(fill));
            P.StrokeRoundRect(br, round, selected ? 2.6f : over ? 2.4f : 1.6f, selected ? T.Accent : Col.Hex(edge));
            var lines = n.Lines.Where(l => l.Length > 0).ToList();
            float lh = 15, ty = br.Y + (br.H - lines.Count * lh) / 2;
            for (int i = 0; i < lines.Count; i++)
            {
                bool head = i == 0 && !n.Pill && lines.Count > 1;
                P.TextIn(lines[i], new Rect(br.X + 6, ty, br.W - 12, lh), Col.Hex(head ? edge : text), HAlign.Center, FontSize.Small);
                ty += lh;
            }
            if (!over) continue;
            Wb.Platform.SetCursor(UiCursor.Hand);
            Ui.SetTooltip(Ui.Id("chartnode:" + n.Id), n.Feature != null ? "Click to change this" : n.Args != null ? "Click to select this" : "Click to set this up", br);
            // A click, not the end of a drag that moved the chart.
            if (Ui.In.Released[0] && !moved)
            {
                var feature = n.Feature; var op = n.Operator; var args = n.Args;
                Wb.Post(() =>
                {
                    if (feature != null) Wb.Call("timeline.edit_feature", new() { ["feature"] = feature }, invoke: true);
                    else if (op != null && args != null) Wb.Call(op, args.ToDictionary(kv => kv.Key, kv => kv.Value));
                    else if (op != null) Wb.Call(op, invoke: true);
                });
            }
        }
        float ny = oy + (float)lay.NotesY - 12;
        foreach (var note in chart.Notes)
        {
            P.TextIn("• " + note, new Rect(ox + (float)m.Left, ny, Math.Max(contentW, r.W) - 2 * (float)m.Left, 16), Col.Hex(FlowChart.NoteColor), HAlign.Left, FontSize.Small);
            ny += 16;
        }
    }
}
