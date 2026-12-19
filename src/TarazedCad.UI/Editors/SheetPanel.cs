using TarazedCad.Core.Charts;
using TarazedCad.Core.Registry;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// A panel that shows a sheet of rows an add-on builds from the design (a list of readings, say: where each was taken
/// and what it read). A click selects a row; a click on a cell of the selected row that can be changed, or a
/// double-click on one of any row, types over it (Enter or Tab keeps it, Tab going on to the next such cell; Esc
/// leaves it); Delete removes the selected row. Every one of these goes to the add-on as a command, so each is an
/// undo step, and the sheet is built again from the design for the next frame.
/// </summary>
public sealed class SheetPanel : Editor
{
    private readonly string _workspace, _key;
    private (string Key, int Column)? _edit;
    private string _editText = "";
    private int _serial;
    private Sheet? _last;

    public SheetPanel(Workbench wb, string workspace, string key) : base(wb) { _workspace = workspace; _key = key; }
    public override SpaceType Type => SpaceType.Panel;
    private PanelDef? Def => UiRegistry.Panels(_workspace).FirstOrDefault(p => p.Key == _key);
    public override string Title => Def?.Title ?? _key;
    public override string Icon => Def?.Icon ?? "menu";
    private string ScrollId => "sheet:" + _workspace + "/" + _key;
    private string FieldId(string key, int column) => $"sheetcell:{_workspace}/{_key}:{key}:{column}";

    private void StartEdit(Sheet.Row row, int column)
    {
        _edit = (row.Key, column);
        _editText = row.Cells[column];
        Ui.FocusText(FieldId(row.Key, column), _editText);
    }

    /// <summary>
    /// The sheet's own commands (Place Reading, Generate Flux) as a row of buttons along the top of the panel, each
    /// with its name, so they are found without knowing the toolbar. One still running in the view stays lit.
    /// </summary>
    private void DrawButtons(Rect r, Sheet sheet)
    {
        P.FillRect(r, T.Panel);
        P.FillRect(r.TakeBottom(1), T.PanelBorder);
        float x = r.X + 6;
        foreach (var b in sheet.Buttons)
        {
            float w = P.MeasureText(b.Label).X + 38;
            if (x + w > r.Right) break;
            bool ok = Wb.PollOk(b.Operator, out var why);
            bool running = Wb.Session.ActiveModal?.Info.IdName == b.Operator;
            if (Ui.Button(new Rect(x, r.Y + 4, w, r.H - 9), b.Label, b.Icon, ButtonStyle.Normal, ok, (b.Tooltip ?? b.Label) + (!ok && why != null ? "\n" + why : ""), running, idOverride: "sheetbtn:" + _key + ":" + b.Operator))
            { var op = b.Operator; Wb.Post(() => Wb.Call(op, invoke: true)); }
            x += w + 6;
        }
    }

    /// <summary>
    /// The sheet's own values (which way north is) in a row under the buttons: a label, a box to type in, and what
    /// the value stands for. Typed over, it goes to the add-on as a command.
    /// </summary>
    private void DrawFields(Rect r, Sheet sheet)
    {
        P.FillRect(r, T.Panel);
        P.FillRect(r.TakeBottom(1), T.PanelBorder);
        float x = r.X + 8;
        foreach (var f in sheet.Fields)
        {
            float lw = P.MeasureText(f.Label, FontSize.Small).X;
            var lr = new Rect(x, r.Y, lw, r.H - 1);
            P.TextIn(f.Label, lr, T.TextDim, HAlign.Left, FontSize.Small);
            x += lw + 6;
            var box = new Rect(x, r.Y + 3, Math.Min(f.Width, Math.Max(40, r.Right - x - 8)), r.H - 7);
            var fid = $"sheetfield:{_workspace}/{_key}:{f.Operator}";
            if (_fieldEdit == fid)
            {
                var text = f.Value;
                if (Ui.TextField(box, fid, ref text))
                {
                    // Kept (Enter, Tab, or a click elsewhere): hand it to the add-on, which changes the design.
                    _fieldEdit = null;
                    if (text.Trim() != f.Value.Trim()) { var op = f.Operator; var value = text.Trim(); Wb.Post(() => Wb.Call(op, new() { ["value"] = value })); }
                }
                else if (Ui.EditingText(fid) == null) _fieldEdit = null;   // Esc: left as it was
            }
            else
            {
                // Not being typed in: the value in its box. A click types over it, all of it selected (it is one
                // short number: the next one typed replaces it).
                var (hov, _, clicked) = Ui.Behavior(Ui.Id(fid + ":box"), box);
                P.FillRoundRect(box, T.Rounding, hov ? T.FieldHover : T.Field);
                P.StrokeRoundRect(box, T.Rounding, 1, T.FieldBorder);
                P.TextIn(f.Value, box.Inset(6, 0), T.Text, HAlign.Left);
                if (clicked) { _fieldEdit = fid; Ui.FocusText(fid, f.Value); }
            }
            x += box.W + 6;
            float sw = P.MeasureText(f.Suffix, FontSize.Small).X;
            if (f.Suffix.Length > 0) P.TextIn(f.Suffix, new Rect(x, r.Y, Math.Max(0, Math.Min(sw, r.Right - x - 4)), r.H - 1), T.TextDim, HAlign.Left, FontSize.Small);
            if (f.Tooltip != null) { var tip = Ui.Id(fid + ":tip"); Ui.Behavior(tip, lr); Ui.SetTooltip(tip, f.Tooltip, lr); }
            x += sw + 14;
        }
    }

    public override void Draw(Rect r)
    {
        if (Def?.Sheet is not { } build) return;
        Sheet sheet;
        try { sheet = build(Wb.Session); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException)
        { P.TextIn("The list could not be drawn: " + e.Message, r.Inset(12, 0), T.Error); return; }
        _last = sheet;
        // Still being worked out (a search under way): drawn again shortly, so what it finds shows as it is found.
        if (sheet.Busy) Wb.RequestRedraw();
        if (sheet.Buttons.Count > 0) { DrawButtons(r.TakeTop(34), sheet); r = r.CutTop(34); }
        if (sheet.Fields.Count > 0) { DrawFields(r.TakeTop(28), sheet); r = r.CutTop(28); }
        // Column edges: each its own width, the last taking what is left of the panel.
        var cols = sheet.Columns;
        var x0 = new float[cols.Count + 1];
        x0[0] = r.X + 6;
        for (int c = 0; c < cols.Count; c++) x0[c + 1] = c == cols.Count - 1 ? Math.Max(x0[c] + 30, r.Right - 10) : x0[c] + cols[c].Width;
        Rect Cell(int c, float y, float h) => new(x0[c], y, x0[c + 1] - x0[c], h);

        // Column titles.
        var head = r.TakeTop(22);
        P.FillRect(head, T.PanelHeader);
        P.FillRect(head.TakeBottom(1), T.PanelBorder);
        for (int c = 0; c < cols.Count; c++)
            P.TextIn(cols[c].Title, Cell(c, head.Y, head.H).Inset(4, 0), T.TextDim, cols[c].Right ? HAlign.Right : HAlign.Left, FontSize.Small);
        // The footer line stays in place under the rows.
        var body = r.CutTop(22);
        if (sheet.Footer.Length > 0)
        {
            var foot = body.TakeBottom(22);
            body = body.CutBottom(22);
            P.FillRect(foot, T.PanelHeader);
            P.FillRect(foot.TakeTop(1), T.PanelBorder);
            P.TextIn(sheet.Footer, foot.Inset(8, 0), T.TextDim, HAlign.Left, FontSize.Small);
        }
        if (sheet.Rows.Count == 0)
        {
            // Nothing yet: say what to do, a line at a time.
            float ey = body.Y + 14;
            foreach (var line in sheet.Empty.Split('\n')) { P.TextIn(line, new Rect(body.X + 12, ey, body.W - 24, 18), T.TextDim); ey += 20; }
            _edit = null;
            return;
        }

        // A cell the add-on asks to have typed in (the level of a reading just placed): once for each request.
        if (sheet.EditSerial != _serial)
        {
            _serial = sheet.EditSerial;
            if (sheet.EditCell is { } want && sheet.Rows.FirstOrDefault(row => row.Key == want.Key) is { } wanted && want.Column < wanted.Cells.Length)
            {
                StartEdit(wanted, want.Column);
                int at = sheet.Rows.IndexOf(wanted);
                Ui.ScrollTo(ScrollId, Math.Max(0, (at + sheet.Sections.Count(s => s.BeforeRow <= at)) * T.RowHeight - body.H / 2));
            }
        }

        float off = Ui.BeginScroll(body, ScrollId);
        float y = body.Y - off;
        float rh = T.RowHeight;
        for (int i = 0; i < sheet.Rows.Count; i++)
        {
            foreach (var sec in sheet.Sections.Where(s => s.BeforeRow == i))
            {
                var sr = new Rect(body.X, y, body.W, rh);
                P.FillRect(sr, T.PanelHeader.WithAlpha(150));
                P.TextIn(sec.Title, new Rect(sr.X + 8, sr.Y, sr.W - 16, sr.H), T.Text, HAlign.Left, FontSize.Small);
                if (sec.Detail != null) P.TextIn(sec.Detail, new Rect(sr.X + 8, sr.Y, sr.W - 16, sr.H), T.TextDim, HAlign.Right, FontSize.Small);
                y += rh;
            }
            var row = sheet.Rows[i];
            var rr = new Rect(body.X, y, body.W, rh);
            bool visible = rr.Bottom >= body.Y && rr.Y <= body.Bottom;
            bool selected = row.Key == sheet.SelectedKey;
            var id = Ui.Id("sheetrow:" + _key + ":" + row.Key);
            var (hov, _, clicked) = visible ? Ui.Behavior(id, rr) : (false, false, false);
            if (selected) P.FillRect(rr, T.RowSelected); else if (hov) P.FillRect(rr, T.RowHover);
            if (selected) P.FillRect(new Rect(rr.X, rr.Y, 3, rr.H), T.Accent);
            for (int c = 0; c < cols.Count && c < row.Cells.Length; c++)
            {
                var cr = Cell(c, y, rh);
                bool editable = row.Editable != null && c < row.Editable.Length && row.Editable[c];
                if (_edit is { } ed && ed.Key == row.Key && ed.Column == c)
                {
                    var fid = FieldId(row.Key, c);
                    var text = _editText;
                    if (Ui.TextField(cr.Inset(1, 2), fid, ref text))
                    {
                        // Kept (Enter, Tab, or a click elsewhere): hand it to the add-on, which changes the design.
                        _edit = null;
                        bool tab = Ui.TextEndKey == "Tab";
                        string key = row.Key; int column = c; string value = text.Trim();
                        if (sheet.EditOp is { } editOp && value != row.Cells[c].Trim())
                        {
                            var args = new Dictionary<string, object?> { ["key"] = key, ["column"] = column, ["value"] = value };
                            if (cols[c].Field is { } field) args["field"] = field;
                            Wb.Post(() => Wb.Call(editOp, args));
                        }
                        if (tab) _tabFrom = (row.Key, c);
                    }
                    else if (Ui.EditingText(fid) == null) _edit = null;   // Esc: left as it was
                    continue;
                }
                if (c == 0 && row.Swatch is { } sw)
                {
                    P.FillCircle(new Vec2f(cr.X + 9, cr.CenterY), 4.5f, new Col((byte)(sw.R * 255), (byte)(sw.G * 255), (byte)(sw.B * 255), 255));
                    cr = cr.CutLeft(16);
                }
                var cellText = row.Cells[c];
                bool blank = editable && cellText.Length == 0;
                P.TextIn(blank ? "type…" : cellText, cr.Inset(4, 0), blank ? T.TextDisabled : editable ? T.Text : T.TextDim, cols[c].Right ? HAlign.Right : HAlign.Left);
                // Typing over a cell: a double-click anywhere, or one click on a cell of the row already selected.
                if (editable && clicked && cr.Contains(Ui.In.Mouse) && (selected || Ui.In.DoubleClick)) { StartEdit(row, c); clicked = false; }
            }
            if (clicked && !selected && sheet.SelectOp is { } selOp) { string key = row.Key; Wb.Post(() => Wb.Call(selOp, new() { ["key"] = key })); }
            y += rh;
        }
        // Tab out of a cell goes on to the next one that can be typed in (the next row's, after the last of a row),
        // passing over the columns that stand aside.
        if (_tabFrom != null && _edit == null)
        {
            var from = _tabFrom.Value; _tabFrom = null;
            int ri = sheet.Rows.FindIndex(row => row.Key == from.Key);
            for (int k = ri; k >= 0 && k < sheet.Rows.Count && _edit == null; k++)
                for (int c = k == ri ? from.Column + 1 : 0; c < sheet.Rows[k].Cells.Length; c++)
                    if (sheet.Rows[k].Editable is { } e && c < e.Length && e[c] && !(c < cols.Count && cols[c].Aside)) { StartEdit(sheet.Rows[k], c); break; }
        }
        Ui.EndScroll(body, ScrollId, y + off - body.Y + 4);
    }

    private (string Key, int Column)? _tabFrom;
    /// <summary>The value above the rows that is being typed in, by its field id.</summary>
    private string? _fieldEdit;

    public override bool HandleKey(KeyPress k)
    {
        if (_last is not { DeleteOp: { } del, SelectedKey: { } key } || k.Mods != Mods.None || k.Key is not ("Delete" or "Backspace")) return false;
        Wb.Post(() => Wb.Call(del, new() { ["key"] = key }));
        return true;
    }
}
