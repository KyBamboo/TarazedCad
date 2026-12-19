using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;
using TarazedCad.Rendering;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// The configuration table (Fusion's Configurations / SolidWorks design table): one column per design variant plus the
/// base design ("Default"), one line per item that varies, grouped by kind (parameters, suppression, feature options,
/// appearance, visibility, document) in collapsible sections. Cells take unit-aware expressions or choices; an empty
/// cell inherits the base design. Every configuration is checked in the background and failing ones are shown in red.
/// </summary>
/// <remarks>
/// Screen layout, like a spreadsheet with a frozen first column and header row: the item labels (LabelW px) stay put
/// on the left, the configuration columns (CfgW px each) scroll sideways with <c>_hscroll</c> (Shift+wheel or the bar
/// at the bottom), and the lines scroll vertically through Ui's scroll region "cfgrows"; the header row of
/// configuration names scrolls sideways only. Changes are config.* operator calls; cell edits and anything that adds
/// or removes lines or columns are posted to run after the frame (Wb.Post), since they change the table being drawn.
/// </remarks>
public sealed class ConfigurationsEditor : Editor
{
    private const float RowH = 26, LabelW = 240, CfgW = 160, AddCfgW = 150, HeaderH = 30, GroupH = 24;
    /// <summary>Collapsed sections ("info" or a column kind).</summary>
    private readonly HashSet<string> _collapsed = new();

    private readonly Dictionary<string, ConfigCheck> _checks = new();      // row id ("" = base) → last check
    private readonly HashSet<string> _fresh = new();                        // checks made for the current state
    private readonly Queue<string> _pending = new();
    /// <summary>History state the checks were scheduled for; a new state (any edit, undo) makes them outdated.</summary>
    private long _checkedHead = -1;
    private bool _autoCheck = true;
    private float _hscroll;
    private string? _renaming;
    private string _renameText = "";
    private bool _showExport;
    private string _pattern = "{name}_{partnumber}.step";
    private int _format;
    private string _folder = "";
    private bool _selectedOnly;
    private int _dxfSketch;
    private readonly HashSet<string> _exportRows = new();
    private string? _exportResult;

    // Export formats: the label shown, the value of config.export_all's "format" argument and the file extension,
    // by the same index (3 = DXF of a sketch; 5 and up are the drawing exports).
    private static readonly string[] Formats = { "STEP", "STL", "OBJ", "DXF (sketch)", "PNG render", "Drawing PDF", "Drawing DXF" };
    private static readonly string[] FormatOps = { "Step", "Stl", "Obj", "Dxf", "Png", "DrawingPdf", "DrawingDxf" };
    private static readonly string[] FormatExts = { "step", "stl", "obj", "dxf", "png", "pdf", "dxf" };

    public ConfigurationsEditor(Workbench wb) : base(wb) { }
    public override SpaceType Type => SpaceType.Configurations;
    public override string Title => "Configurations";
    public override string Icon => "config";

    public void ShowExport() { _showExport = true; Wb.RequestRedraw(); }

    // ---------------- header ----------------

    public override void DrawHeader(Rect r)
    {
        float x = r.X;
        Rect Next(float w) { var b = new Rect(x, r.Y + 2, w, r.H - 4); x += w + 4; return b; }
        if (Ui.Button(Next(132), "Configuration", "plus", ButtonStyle.Flat, Wb.PollOk("config.add"), "Add a configuration (copies the active configuration's values)", idOverride: "cfg:addrow"))
            ConfigUi.AddConfiguration(Wb);
        var cb = Next(96);
        if (Ui.Button(cb, "Item", "plus", ButtonStyle.Flat, Wb.PollOk("config.add_column"), "Choose an item that varies between configurations", idOverride: "cfg:addcol"))
            Ui.OpenMenu("cfg:addcolmenu", new Vec2f(cb.X, cb.Bottom + 2), ConfigUi.AddColumnMenu(Wb), 220);
        if (Ui.Button(Next(70), "Check", "inspect", ButtonStyle.Flat, Wb.Session.Doc.Configurations != null, "Evaluate every configuration now and show which fail", idOverride: "cfg:check"))
            CheckAllNow();
        if (Ui.Button(Next(80), "Export", "export", ButtonStyle.Flat, Wb.Session.Doc.Configurations is { Rows.Count: > 0 }, "Export every (or selected) configuration to STEP, STL, OBJ, DXF, a PNG render or its drawing (PDF/DXF)", _showExport, "cfg:export"))
            _showExport = !_showExport;
        var ar = Next(110);
        if (ar.W > 40) Ui.Checkbox(ar, "Auto-check", ref _autoCheck, "Re-evaluate every configuration after each change (one per frame) to flag the ones that fail");
    }

    // ---------------- checks ----------------

    /// <summary>
    /// Background checking, spread over frames: when the design changes, every configuration except the active one
    /// (whose result is the live design) is queued, and one is evaluated per frame while auto-check is on and no
    /// command or sketch is being edited. Old results stay shown, marked outdated, until re-checked.
    /// </summary>
    private void ScheduleChecks()
    {
        var s = Wb.Session;
        var t = s.Doc.Configurations;
        if (t == null) { _checks.Clear(); _fresh.Clear(); _pending.Clear(); return; }
        if (s.History.HeadId != _checkedHead)
        {
            _checkedHead = s.History.HeadId;
            _fresh.Clear(); _pending.Clear();
            foreach (var id in t.Rows.Select(r => r.Id).Prepend("")) if (id != (t.Active ?? "")) _pending.Enqueue(id);
            foreach (var k in _checks.Keys.Where(k => k != "" && t.FindRow(k) == null).ToList()) _checks.Remove(k);
        }
        if (!_autoCheck || _pending.Count == 0 || s.ActiveEdit != null || s.ActiveSketchId != null) return;
        RunCheck(_pending.Dequeue());
        Wb.RequestRedraw();
    }

    private void RunCheck(string rowId)
    {
        var s = Wb.Session;
        var t = s.Doc.Configurations;
        if (t == null) return;
        var row = rowId.Length == 0 ? null : t.FindRow(rowId);
        if (rowId.Length > 0 && row == null) return;
        // Evaluates the design as that configuration would make it (row null = the base design) and records the
        // outcome; this runs on the UI thread, which is why only one is done per frame.
        _checks[rowId] = ConfigEngine.Check(s.Evaluator, s.Doc, row);
        _fresh.Add(rowId);
    }

    private void CheckAllNow()
    {
        var t = Wb.Session.Doc.Configurations;
        if (t == null) return;
        ScheduleChecks();
        _pending.Clear();
        foreach (var id in t.Rows.Select(r => r.Id).Prepend("")) if (id != (t.Active ?? "")) RunCheck(id);
        var failed = _checks.Values.Where(c => !c.Ok).Select(c => c.Name).ToList();
        Wb.Session.Report(failed.Count == 0 ? Core.Ops.ReportLevel.Info : Core.Ops.ReportLevel.Warning,
            failed.Count == 0 ? $"All {t.Rows.Count + 1} configurations compute." : $"Failing configurations: {string.Join(", ", failed)}");
    }

    /// <summary>Status of a row: the live evaluation for the active one, the background check for the others.</summary>
    private (bool Failed, string Text, string Tip, bool Stale, Dictionary<string, string> CellErrors, Dictionary<string, string> Values) Status(ConfigurationTable t, ConfigRow? row)
    {
        var s = Wb.Session;
        // Row ids: "" is the base design, and t.Active is null while the base design is active.
        var id = row?.Id ?? "";
        if (id == (t.Active ?? ""))
        {
            // The active configuration is what the design shows now: its parameter values and failures come from the
            // live evaluation.
            var cellErrors = new Dictionary<string, string>();
            var values = new Dictionary<string, string>();
            if (s.Result != null)
                foreach (var c in t.Columns.Where(c => c.Kind == ConfigColumnKind.Parameter))
                {
                    var e = s.Result.Parameters.Find(c.Target);
                    if (e?.Error != null) cellErrors[c.Id] = $"{c.Target}: {e.Error}";
                    else if (e != null) values[c.Id] = ConfigEngine.FormatValue(e.BaseValue, e.Unit, s.Doc.DisplayLengthUnit);
                }
            var failures = s.Doc.Features.Where(f => f.Health == FeatureHealth.Error).ToList();
            var text = failures.Count > 0 ? $"{failures[0].Name} failed" + (failures.Count > 1 ? $" (+{failures.Count - 1})" : "") : $"active · {s.State.Bodies.Count} bod{(s.State.Bodies.Count == 1 ? "y" : "ies")}";
            var tip = failures.Count > 0 ? string.Join("\n", failures.Select(f => $"{f.Name}: {f.HealthMessage}")) : "The design shows this configuration.";
            return (failures.Count > 0 || cellErrors.Count > 0, cellErrors.Count > 0 && failures.Count == 0 ? cellErrors.Values.First() : text, tip, false, cellErrors, values);
        }
        if (!_checks.TryGetValue(id, out var ck)) return (false, _autoCheck ? "checking…" : "not checked", "Press Check to evaluate this configuration.", true, new(), new());
        var stale = !_fresh.Contains(id);
        var summary = ck.Ok ? $"ok · {ck.Bodies} bod{(ck.Bodies == 1 ? "y" : "ies")}" + (double.IsNaN(ck.Volume) ? "" : $" · {ck.Volume / 1000:0.#} cm³") : ck.Failures.Count > 0 ? $"{ck.Failures[0].Feature} failed" + (ck.Failures.Count > 1 ? $" (+{ck.Failures.Count - 1})" : "") : ck.CellErrors.Values.First();
        var detail = ck.Ok ? $"Computes in {ck.Milliseconds:F0} ms." : string.Join("\n", ck.Failures.Select(f => $"{f.Feature}: {f.Message}").Concat(ck.CellErrors.Values));
        return (!ck.Ok, summary, detail + (stale ? "\n(outdated: the design changed since this check)" : ""), stale, ck.CellErrors, ck.Values);
    }

    // ---------------- table ----------------

    public override void Draw(Rect r)
    {
        P.FillRect(r, T.Panel);
        var s = Wb.Session;
        var doc = s.Doc;
        var t = doc.Configurations;
        ScheduleChecks();
        var area = r;
        area = DrawBanner(area, t);
        if (_showExport && t is { Rows.Count: > 0 }) area = DrawExportStrip(area, t);
        if (t == null || (t.Rows.Count == 0 && t.Columns.Count == 0)) { DrawEmpty(area); return; }

        // Columns: the base design, then each configuration. Lines: what varies, grouped by kind.
        // (Note the naming: in the data a configuration is a "row" and an item a "column"; on screen it is transposed.)
        var configs = t.Rows.ToList().Prepend(null).ToList();
        var status = configs.Select(c => Status(t, c)).ToList();
        // label = the frozen item column; view = the part of the screen the configuration columns scroll through.
        var label = new Rect(area.X + 4, area.Y, LabelW, area.H);
        var view = Rect.FromLTRB(label.Right, area.Y, area.Right - 8, area.Bottom - 10);
        float scrollW = configs.Count * CfgW + AddCfgW;
        _hscroll = Math.Clamp(_hscroll, 0, Math.Max(0, scrollW - view.W));

        // Configuration headers (fixed vertically).
        var header = new Rect(area.X, area.Y, area.W, HeaderH);
        P.FillRect(header, T.PanelHeader);
        P.FillRect(header.TakeBottom(1), T.PanelBorder);
        P.TextIn("Item", new Rect(label.X + 8, header.Y, LabelW - 12, HeaderH), T.TextDim, HAlign.Left, FontSize.Small);
        P.PushClip(Rect.FromLTRB(view.X, header.Y, view.Right, header.Bottom));
        float hx = view.X - _hscroll;
        for (int i = 0; i < configs.Count; i++) { ConfigHeader(new Rect(hx, header.Y, CfgW, HeaderH), t, configs[i], status[i]); hx += CfgW; }
        var addRect = new Rect(hx + 4, header.Y + 3, AddCfgW - 8, HeaderH - 6);
        if (Ui.Button(addRect, "Configuration", "plus", ButtonStyle.Flat, Wb.PollOk("config.add"), "Add a configuration (copies the active configuration's values)", idOverride: "cfg:addrow2"))
            ConfigUi.AddConfiguration(Wb);
        P.PopClip();

        // Lines (scroll vertically).
        var body = Rect.FromLTRB(area.X, header.Bottom, area.Right, area.Bottom - 10);
        var off = Ui.BeginScroll(body, "cfgrows");
        float y = body.Y + 2 - off;
        y = Group("info", "Configuration", "config", 3, y, body);
        if (!_collapsed.Contains("info"))
        {
            y = Line(y, body, view, label, "status", "Status", "inspect", "Whether each configuration computes (checked in the background).", null, configs, (rect, i) => StatusCell(rect, configs[i], status[i]));
            y = Line(y, body, view, label, "pn", "Part Number", "info", "Part number of each configuration (title blocks, exports).", null, configs,
                (rect, i) => TextCell(rect, t, configs[i], ConfigEngine.PartNumberColumn, status[i].CellErrors, status[i].Values));
            y = Line(y, body, view, label, "desc", "Description", "info", "Description of each configuration.", null, configs,
                (rect, i) => TextCell(rect, t, configs[i], ConfigEngine.DescriptionColumn, status[i].CellErrors, status[i].Values));
        }
        foreach (var kind in Enum.GetValues<ConfigColumnKind>())
        {
            var cols = t.Columns.Where(c => c.Kind == kind).ToList();
            if (cols.Count == 0) continue;
            var key = kind.ToString();
            y = Group(key, KindTitle(kind), ConfigUi.KindIcon(doc, cols[0]), cols.Count, y, body);
            if (_collapsed.Contains(key)) continue;
            foreach (var c in cols)
                y = Line(y, body, view, label, "col:" + c.Id, null, null, null, c, configs, (rect, i) => Cell(rect, t, configs[i], c, status[i].CellErrors, status[i].Values));
        }
        // Add an item.
        var ar = new Rect(label.X + 4, y + 3, 120, RowH - 6);
        if (ar.Bottom > body.Y && ar.Y < body.Bottom
            && Ui.Button(ar, "Item", "plus", ButtonStyle.Flat, Wb.PollOk("config.add_column"), "Add something that varies: parameter, suppression, feature option, appearance, visibility or document property", idOverride: "cfg:addcol2"))
            Ui.OpenMenu("cfg:addcolmenu", new Vec2f(ar.X, ar.Bottom + 2), ConfigUi.AddColumnMenu(Wb), 220);
        y += RowH;
        // Sideways scrolling: a horizontal wheel or Shift + the vertical wheel. Taken before EndScroll, which would
        // otherwise use the wheel to scroll the lines.
        if (Ui.IsMouseOver(body) && (Ui.In.Shift && Ui.In.WheelY != 0 || Ui.In.WheelX != 0))
        {
            _hscroll -= (Ui.In.WheelX != 0 ? Ui.In.WheelX : Ui.In.WheelY) * 40;
            Ui.In.WheelX = 0; Ui.In.WheelY = 0;
            Wb.RequestRedraw();
        }
        Ui.EndScroll(body, "cfgrows", y + off - body.Y + 6);
        DrawHScrollbar(new Rect(view.X, area.Bottom - 8, view.W, 6), scrollW, view.W);
    }

    private static string KindTitle(ConfigColumnKind k) => k switch
    {
        ConfigColumnKind.Parameter => "Parameters",
        ConfigColumnKind.Suppression => "Suppression",
        ConfigColumnKind.FeatureProperty => "Feature Options",
        ConfigColumnKind.Appearance => "Appearance",
        ConfigColumnKind.Visibility => "Visibility",
        _ => "Document",
    };

    /// <summary>Section header line (click to collapse or expand).</summary>
    private float Group(string key, string title, string icon, int count, float y, Rect body)
    {
        var gr = new Rect(body.X + 2, y, body.W - 12, GroupH);
        if (gr.Bottom > body.Y && gr.Y < body.Bottom)
        {
            var id = Ui.Id("cfg:grp:" + key);
            var (hov, _, clicked) = Ui.Behavior(id, gr);
            P.FillRect(gr, hov ? T.ButtonHover : T.PanelHeader.Lighten(0.02f));
            bool open = !_collapsed.Contains(key);
            Icons.Draw(P, open ? "chevron_down" : "chevron_right", new Rect(gr.X + 6, gr.CenterY - 6, 12, 12), T.TextDim);
            Icons.Draw(P, icon, new Rect(gr.X + 22, gr.CenterY - 7, 14, 14), T.IconColor);
            P.TextIn($"{title}  ({count})", new Rect(gr.X + 42, gr.Y, gr.W - 48, gr.H), T.Text, HAlign.Left, FontSize.Small);
            Ui.SetTooltip(id, open ? "Click to collapse" : "Click to expand", gr);
            if (clicked) { if (!_collapsed.Remove(key)) _collapsed.Add(key); Wb.RequestRedraw(); }
        }
        return y + GroupH;
    }

    /// <summary>One line: the item's label (frozen) and a cell per configuration (scrolling).</summary>
    private float Line(float y, Rect body, Rect view, Rect label, string key, string? text, string? icon, string? tip, ConfigColumn? column,
        List<ConfigRow?> configs, Action<Rect, int> cell)
    {
        var t = Wb.Session.Doc.Configurations!;
        var lr = new Rect(label.X, y, view.Right - label.X, RowH);
        // Lines outside the visible part are skipped (but still take their height).
        if (lr.Bottom < body.Y || lr.Y > body.Bottom + 20) return y + RowH;
        var nr = new Rect(label.X + 18, y + 2, LabelW - 22, RowH - 4);
        if (column != null) ItemLabel(nr, column);
        else
        {
            Icons.Draw(P, icon!, new Rect(nr.X + 4, nr.CenterY - 7, 14, 14), T.IconColor);
            P.TextIn(text!, new Rect(nr.X + 22, nr.Y, nr.W - 24, nr.H), T.Text, HAlign.Left, FontSize.Small);
            var id = Ui.Id("cfg:lbl:" + key);
            Ui.Behavior(id, nr);
            Ui.SetTooltip(id, tip, nr);
        }
        // Cells are clipped to the scrolling area, so a column scrolled left disappears under the label column.
        P.PushClip(Rect.FromLTRB(view.X, Math.Max(view.Y, lr.Y), view.Right, lr.Bottom));
        float x = view.X - _hscroll;
        for (int i = 0; i < configs.Count; i++)
        {
            var cr = new Rect(x, y, CfgW, RowH);
            if ((configs[i]?.Id) == t.Active) P.FillRect(cr, T.RowSelected);
            cell(cr, i);
            x += CfgW;
        }
        P.PopClip();
        P.FillRect(new Rect(lr.X, lr.Bottom - 1, lr.W, 1), T.Separator);
        return y + RowH;
    }

    private void StatusCell(Rect r, ConfigRow? row, (bool Failed, string Text, string Tip, bool Stale, Dictionary<string, string> CellErrors, Dictionary<string, string> Values) st)
    {
        var sr = r.Inset(6, 0);
        var sid = Ui.Id("cfg:status:" + (row?.Id ?? "base"));
        Ui.Behavior(sid, sr);
        var scol = st.Failed ? (st.Stale ? T.Error.WithAlpha(150) : T.Error) : st.Stale ? T.TextDim : T.Success;
        Icons.Draw(P, st.Failed ? "error" : st.Stale ? "dot" : "check", new Rect(sr.X, sr.CenterY - 7, 14, 14), scol);
        P.TextIn(P.Fit(st.Text, sr.W - 20, FontSize.Small), sr.CutLeft(18), st.Failed ? scol : T.TextDim, HAlign.Left, FontSize.Small);
        Ui.SetTooltip(sid, st.Tip, sr);
    }

    private Rect DrawBanner(Rect r, ConfigurationTable? t)
    {
        var b = r.TakeTop(26);
        var active = t?.ActiveRow;
        var bg = active != null ? T.Accent.WithAlpha(40) : T.PanelHeader;
        P.FillRect(b, bg);
        Icons.Draw(P, "config", new Rect(b.X + 8, b.CenterY - 8, 16, 16), T.IconColor);
        string msg;
        if (t == null || t.Rows.Count == 0) msg = "No configurations. A configuration is a variant of this design (band, size, connector option) defined by the values in this table.";
        else if (active != null)
            msg = $"\"{active.Name}\" is active. Edits to items listed here go to \"{active.Name}\"; all other edits change the base design ({t.BaseName}) and every configuration that inherits it.";
        else msg = $"The base design ({t.BaseName}) is active: edits change it and every configuration that inherits the value (empty cells, shown as ↳).";
        P.TextIn(P.Fit(msg, b.W - 40, FontSize.Small), new Rect(b.X + 30, b.Y, b.W - 36, b.H), T.Text, HAlign.Left, FontSize.Small);
        Ui.SetTooltip(Ui.Id("cfg:banner"), msg, b);
        Ui.Behavior(Ui.Id("cfg:banner"), b);
        return r.CutTop(26);
    }

    private void DrawEmpty(Rect r)
    {
        var x = r.X + 16; var y = r.Y + 14;
        P.TextWrapped("Add configurations (columns) and the items that vary (one line each): parameters such as length, feature suppression (a fin bank), "
                      + "feature options (hole or connector cutout type), appearances, visibility and part numbers. Then switch with the selector "
                      + "next to the design name, and export all variants at once.", new Rect(x, y, Math.Min(760, r.W - 32), 60), T.TextDim, FontSize.Small);
        y += 58;
        if (Ui.Button(new Rect(x, y, 170, 28), "Add Configuration", "plus", ButtonStyle.Primary, Wb.PollOk("config.add"), idOverride: "cfg:empty:add")) ConfigUi.AddConfiguration(Wb);
        var cr = new Rect(x + 180, y, 150, 28);
        if (Ui.Button(cr, "Add Item", "plus", ButtonStyle.Normal, Wb.PollOk("config.add_column"), idOverride: "cfg:empty:col"))
            Ui.OpenMenu("cfg:addcolmenu", new Vec2f(cr.X, cr.Bottom + 2), ConfigUi.AddColumnMenu(Wb), 220);
    }

    private void DrawHScrollbar(Rect r, float content, float view)
    {
        if (content <= view) return;
        var max = content - view;
        var w = Math.Max(30, r.W * view / content);
        var bar = new Rect(r.X + (r.W - w) * (_hscroll / max), r.Y, w, r.H);
        var id = Ui.Id("cfg:hbar");
        var (hov, held, _) = Ui.Behavior(id, bar.Inset(0, -3));
        if (held) { _hscroll = Math.Clamp(_hscroll + Ui.In.MouseDelta.X * content / r.W, 0, max); Wb.RequestRedraw(); }
        P.FillRoundRect(bar, 3, hov || held ? T.Scrollbar.WithAlpha((byte)Math.Min(255, T.Scrollbar.A * 2)) : T.Scrollbar);
    }

    private void ItemLabel(Rect r, ConfigColumn c)
    {
        var s = Wb.Session;
        var exists = ConfigEngine.TryRead(s.Doc, c, out _);
        var label = ConfigEngine.Label(s.Doc, c, s.State);
        var id = Ui.Id("cfg:colh:" + c.Id);
        var (hov, _, clicked) = Ui.Behavior(id, r.Inset(1, 2));
        if (hov) P.FillRoundRect(r.Inset(1, 2), 3, T.ButtonHover);
        Icons.Draw(P, ConfigUi.KindIcon(s.Doc, c), new Rect(r.X + 5, r.CenterY - 7, 14, 14), exists ? T.IconColor : T.Error);
        P.TextIn(P.Fit(exists ? label : label + " (missing)", r.W - 42, FontSize.Small), new Rect(r.X + 22, r.Y, r.W - 40, r.H), exists ? T.Text : T.Error, HAlign.Left, FontSize.Small);
        Icons.Draw(P, "chevron_down", new Rect(r.Right - 17, r.CenterY - 6, 12, 12), T.TextDim);
        var unit = c.Kind == ConfigColumnKind.Parameter ? ConfigEngine.ParameterUnit(s.Doc, c.Target) : Util.UnitKind.None;
        Ui.SetTooltip(id, $"{label}\n{ConfigText.Kind(c.Kind)} · script key: {ConfigEngine.Key(s.Doc, c, s.State)}"
                          + (unit is Util.UnitKind.Length or Util.UnitKind.Angle ? $" · {unit}" : "")
                          + (exists ? "" : "\nThe item this line controls was deleted; its cells are ignored.") + "\nClick for options.", r);
        if (clicked)
        {
            var entries = new List<MenuEntry>();
            if (c.Kind is ConfigColumnKind.Suppression or ConfigColumnKind.FeatureProperty && s.Doc.FindFeature(c.Target) is { } f)
                entries.Add(new MenuEntry($"Edit {f.Name}", () => Wb.Call("timeline.edit_feature", new() { ["feature"] = f.Id }, invoke: true), "edit"));
            if (c.Kind is ConfigColumnKind.Appearance or ConfigColumnKind.Visibility && s.State.Body(c.Target) != null)
                entries.Add(new MenuEntry("Select Body", () => { s.Selection.Set(new SelItem(SelKind.Body, c.Target)); Wb.OnSelectionChangedByUser(); }, "select"));
            entries.Add(new MenuEntry("Clear Values (all inherit)", () => Wb.Post(() => ClearColumn(c)), "eye_off", Enabled: s.Doc.Configurations!.Rows.Any(row => ConfigEngine.Cell(row, c) != null)));
            entries.Add(MenuEntry.Separator);
            entries.Add(new MenuEntry("Remove From Table", () => Wb.Post(() => Wb.Call("config.remove_column", new() { ["column"] = c.Id })), "delete"));
            Ui.OpenMenu("cfg:colmenu", new Vec2f(r.X, r.Bottom + 2), entries, 200);
        }
    }

    private void ClearColumn(ConfigColumn c)
    {
        var t = Wb.Session.Doc.Configurations;
        if (t == null) return;
        foreach (var row in t.Rows.Where(row => ConfigEngine.Cell(row, c) != null).ToList())
            Wb.Call("config.set_cell", new() { ["config"] = row.Name, ["column"] = c.Id, ["value"] = "" });
    }

    /// <summary>Column header of a configuration: activate marker, name (double-click renames, right-click for options), status.</summary>
    private void ConfigHeader(Rect hr, ConfigurationTable t, ConfigRow? row,
        (bool Failed, string Text, string Tip, bool Stale, Dictionary<string, string> CellErrors, Dictionary<string, string> Values) st)
    {
        var key = row?.Id ?? "base";
        var name = row?.Name ?? t.BaseName;
        bool active = (row?.Id) == t.Active;
        if (active) { P.FillRect(hr, T.RowSelected); P.FillRect(new Rect(hr.X + 2, hr.Bottom - 3, hr.W - 4, 3), T.Accent); }
        if (st.Failed) P.FillRect(hr, T.Error.WithAlpha(st.Stale ? (byte)22 : (byte)48));
        float x = hr.X + 2;
        // Activate marker.
        var mr = new Rect(x, hr.Y, 22, hr.H);
        var mid = Ui.Id("cfg:act:" + key);
        var (mh, _, mclick) = Ui.Behavior(mid, mr);
        var c0 = new Vec2f(mr.CenterX, mr.CenterY);
        P.StrokeCircle(c0, 6, 1.4f, active ? T.Accent : mh ? T.Text : T.TextDim);
        if (active) P.FillCircle(c0, 3.5f, T.Accent);
        Ui.SetTooltip(mid, active ? $"\"{name}\" is active" : $"Activate \"{name}\"", mr);
        if (mclick && !active) Wb.Call("config.activate", new() { ["config"] = name });
        x += 22;
        if (_showExport && _selectedOnly)
        {
            bool on = _exportRows.Contains(key);
            Ui.PushId("cfg:exp:" + key);
            if (Ui.Checkbox(new Rect(x, hr.Y + 4, 20, hr.H - 8), "", ref on, "Export this configuration")) { if (on) _exportRows.Add(key); else _exportRows.Remove(key); }
            Ui.PopId();
            x += 22;
        }
        var nr = Rect.FromLTRB(x, hr.Y + 3, hr.Right - 4, hr.Bottom - 3);
        if (_renaming == key)
        {
            if (Ui.TextField(nr, "cfg:rename:" + key, ref _renameText, autoFocus: true))
            {
                if (_renameText.Trim().Length > 0 && _renameText.Trim() != name) Wb.Call("config.rename", new() { ["config"] = name, ["new_name"] = _renameText.Trim() });
                _renaming = null;
            }
            else if (!Ui.IsEditingText) _renaming = null;
            return;
        }
        var nid = Ui.Id("cfg:name:" + key);
        var (nh, _, nclick) = Ui.Behavior(nid, nr);
        if (nh) P.FillRoundRect(nr, 3, T.RowHover);
        if (st.Failed || !st.Stale)
            Icons.Draw(P, st.Failed ? "error" : "check", new Rect(nr.Right - 16, nr.CenterY - 7, 14, 14), st.Failed ? (st.Stale ? T.Error.WithAlpha(150) : T.Error) : T.Success.WithAlpha(170));
        P.TextIn(P.Fit(row == null ? $"{name} (base)" : name, nr.W - 24, FontSize.Small), nr.Inset(4, 0).CutRight(16), st.Failed && !st.Stale ? T.Error : row == null ? T.TextDim : T.Text, HAlign.Left, FontSize.Small);
        Ui.SetTooltip(nid, (st.Failed ? st.Tip + "\n\n" : "") + (row == null ? "The base design: values every configuration inherits where its cell is empty.\nDouble-click to rename, right-click for options." : (row.Description.Length > 0 ? row.Description + "\n" : "") + "Click the circle to activate. Double-click to rename, right-click for options."), nr);
        if (nclick && Ui.In.DoubleClick) { _renaming = key; _renameText = name; Ui.FocusText("cfg:rename:" + key, name); }
        else if (nclick && !active && row != null && Ui.In.Ctrl) Wb.Call("config.activate", new() { ["config"] = name });
        if (nh && Ui.In.Pressed[1]) Ui.OpenMenu("cfg:rowmenu", Ui.In.Mouse, RowMenu(t, row));
    }

    private IReadOnlyList<MenuEntry> RowMenu(ConfigurationTable t, ConfigRow? row)
    {
        var name = row?.Name ?? t.BaseName;
        var key = row?.Id ?? "base";
        var list = new List<MenuEntry>
        {
            new("Activate", () => Wb.Call("config.activate", new() { ["config"] = name }), "config", Enabled: (row?.Id) != t.Active),
            new("Rename", () => { _renaming = key; _renameText = name; Ui.FocusText("cfg:rename:" + key, name); }, "rename"),
            new("Duplicate", () => Wb.Post(() => Wb.Call("config.add", new() { ["name"] = ConfigEngine.UniqueName(t, name + " copy "), ["copy_from"] = name, ["part_number"] = "" })), "plus"),
            new("Check", () => { RunCheck(row?.Id ?? ""); Wb.RequestRedraw(); }, "inspect"),
        };
        if (row != null)
        {
            list.Add(MenuEntry.Separator);
            list.Add(new MenuEntry("Remove", () => Wb.Post(() => Wb.Call("config.remove", new() { ["config"] = name })), "delete"));
        }
        return list;
    }

    /// <summary>Sets one cell through config.set_cell after the frame; an empty value clears it (inherit).</summary>
    private void Commit(ConfigurationTable t, ConfigRow? row, ConfigColumn c, string value) =>
        Wb.Post(() => Wb.Call("config.set_cell", new() { ["config"] = row?.Name ?? t.BaseName, ["column"] = c.Id, ["value"] = value }));

    /// <summary>Free-text cells (part number, description, expressions, text and number properties).</summary>
    private void TextCell(Rect r, ConfigurationTable t, ConfigRow? row, ConfigColumn c, Dictionary<string, string> errors, Dictionary<string, string> values)
    {
        var s = Wb.Session;
        var fr = r.Inset(3, 3);
        var id = $"cfg:cell:{row?.Id ?? "base"}:{c.Id}";
        // The base column shows the design's own value; a configuration's cell is its override, or null to inherit,
        // in which case the base value is displayed greyed after "↳" while the edit text stays empty.
        var cell = row != null ? ConfigEngine.Cell(row, c) : ConfigEngine.BaseText(s.Doc, c);
        if (row == null && cell == ConfigEngine.NoneValue) cell = null;
        var baseText = ConfigEngine.BaseText(s.Doc, c);
        bool inherit = row != null && cell == null;
        var text = cell ?? "";
        errors.TryGetValue(c.Id, out var err);
        string? display = inherit ? (baseText is null or ConfigEngine.NoneValue ? "" : "↳ " + baseText) : null;
        if (Ui.TextField(fr, id, ref text, placeholder: row == null ? "—" : null, textColor: err != null ? T.Error : inherit ? T.TextDim : null, display: display))
        {
            if (text.Trim() != (cell ?? "").Trim()) Commit(t, row, c, text.Trim());
        }
        var tip = err ?? (c.Kind == ConfigColumnKind.Parameter && values.TryGetValue(c.Id, out var v) ? $"= {v}" : null);
        if (inherit) tip = (tip != null ? tip + "\n" : "") + $"Inherits the base design ({baseText}). Type a value to override it here.";
        else if (row != null && c.Kind == ConfigColumnKind.Parameter) tip = (tip != null ? tip + "\n" : "") + "Unit-aware expression; clear it to inherit the base design.";
        Ui.SetTooltip(Ui.Id(id), tip, fr);
        if (c.Kind == ConfigColumnKind.Parameter && !inherit && err == null && values.TryGetValue(c.Id, out var value) && !SameNumber(text, value) && fr.W > 90)
        {
            // Evaluated value of an expression cell, right-aligned.
            P.TextIn(value, fr.Inset(6, 0), T.TextDim, HAlign.Right, FontSize.Small);
        }
    }

    private static bool SameNumber(string expr, string value) => string.Equals(expr.Replace(" ", ""), value.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);

    private void Cell(Rect r, ConfigurationTable t, ConfigRow? row, ConfigColumn c, Dictionary<string, string> errors, Dictionary<string, string> values)
    {
        var s = Wb.Session;
        if (!ConfigEngine.TryRead(s.Doc, c, out _)) { P.TextIn("—", r.Inset(8, 0), T.TextDisabled, HAlign.Left, FontSize.Small); return; }
        // Items with a fixed set of values get a dropdown; parameters and free text or number options a text cell.
        List<string>? choices = c.Kind switch
        {
            ConfigColumnKind.Suppression => new() { "suppressed", "unsuppressed" },
            ConfigColumnKind.Visibility => new() { "visible", "hidden" },
            ConfigColumnKind.Appearance => MaterialLibrary.All.Select(m => m.Name).Prepend(ConfigEngine.DefaultAppearance).ToList(),
            ConfigColumnKind.FeatureProperty when s.Doc.FindFeature(c.Target) is { } f && RnaStruct.For(f.GetType()).Find(c.Property ?? "") is { } p && (p.IsEnum || p.IsBool) =>
                p.IsBool ? new() { "true", "false" } : p.EnumNames.ToList(),
            _ => null,
        };
        if (choices == null) { TextCell(r, t, row, c, errors, values); return; }
        var cell = row != null ? ConfigEngine.Cell(row, c) : ConfigEngine.BaseText(s.Doc, c);
        var baseText = ConfigEngine.BaseText(s.Doc, c) ?? "";
        // A configuration's list starts with "↳ <base value>" (inherit), so its choices are shifted down by one; an
        // empty cell selects that first entry. The base design's own list has no inherit entry.
        var options = row != null ? choices.Prepend("↳ " + baseText).ToList() : choices;
        int idx = cell == null ? 0 : choices.FindIndex(x => string.Equals(x, cell, StringComparison.OrdinalIgnoreCase)) + (row != null ? 1 : 0);
        var fr = r.Inset(3, 3);
        var id = $"cfg:dd:{row?.Id ?? "base"}:{c.Id}";
        if (c.Kind == ConfigColumnKind.Appearance)
        {
            // Swatch of the effective material.
            var mat = (cell ?? baseText) is { } mn && mn != ConfigEngine.DefaultAppearance ? MaterialLibrary.All.FirstOrDefault(m => m.Name == mn) : null;
            if (mat != null)
            {
                var (r8, g8, b8, _) = mat.BaseColor.ToSrgb8();
                P.FillCircle(new Vec2f(fr.X + 7, fr.CenterY), 5, new Col(r8, g8, b8));
                P.StrokeCircle(new Vec2f(fr.X + 7, fr.CenterY), 5, 1, T.PanelBorder);
            }
            fr = fr.CutLeft(15);
        }
        errors.TryGetValue(c.Id, out var err);
        var tip = err ?? (row != null && cell == null ? $"Inherits the base design ({baseText})." : null);
        var ni = Ui.Dropdown(fr, id, idx, options, tip);
        if (ni != idx && ni >= 0)
        {
            var value = row != null && ni == 0 ? "" : options[ni];
            Commit(t, row, c, value);
        }
        if (row != null && cell == null) P.FillRoundRect(fr, T.Rounding, T.Panel.WithAlpha(110)); // dim inherited choices
        if (err != null) P.StrokeRoundRect(fr, T.Rounding, 1.5f, T.Error);
    }

    // ---------------- export ----------------

    private Rect DrawExportStrip(Rect r, ConfigurationTable t)
    {
        var s = Wb.Session;
        var strip = r.TakeTop(34);
        P.FillRect(strip, T.PanelHeader.Lighten(0.02f));
        P.FillRect(strip.TakeBottom(1), T.PanelBorder);
        float x = strip.X + 10, y = strip.Y + 5, h = 24;
        void Lbl(string text, float w) { P.TextIn(text, new Rect(x, strip.Y, w, strip.H), T.TextDim, HAlign.Left, FontSize.Small); x += w; }
        Lbl("Name", 38);
        Ui.TextField(new Rect(x, y, 210, h), "cfg:xpattern", ref _pattern, "{name}_{partnumber}");
        Ui.SetTooltip(Ui.Id("cfg:xpattern"), "File name pattern: {name} {partnumber} {description} {index} {design}", new Rect(x, y, 210, h));
        x += 218;
        Lbl("Format", 46);
        var nf = Ui.Dropdown(new Rect(x, y, 116, h), "cfg:xformat", _format, Formats);
        if (nf != _format) { _format = nf; _pattern = Path.ChangeExtension(_pattern, FormatExts[nf]); }
        x += 124;
        var sketches = s.Doc.Features.OfType<SketchFeature>().Select(f => f.Name).ToList();
        if (_format == 3)
        {
            Lbl("Sketch", 44);
            _dxfSketch = Math.Clamp(Ui.Dropdown(new Rect(x, y, 120, h), "cfg:xsketch", Math.Clamp(_dxfSketch, 0, Math.Max(0, sketches.Count - 1)), sketches.Count > 0 ? sketches : new List<string> { "(no sketches)" }), 0, Math.Max(0, sketches.Count - 1));
            x += 128;
        }
        Lbl("Folder", 42);
        if (_folder.Length == 0 && s.FilePath != null) _folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(s.FilePath)) ?? ".", "configurations");
        Ui.TextField(new Rect(x, y, 220, h), "cfg:xfolder", ref _folder, "(current folder)");
        x += 228;
        Ui.Checkbox(new Rect(x, y, 112, h), "Selected only", ref _selectedOnly, "Tick the configurations to export in the table");
        x += 118;
        // What gets exported: with "Selected only" the ticked columns (the base design can be ticked too), otherwise
        // every configuration but not the base design.
        var rows = t.Rows.Select(row => (row.Id, row.Name)).Prepend(("base", t.BaseName)).Where(rw => !_selectedOnly || _exportRows.Contains(rw.Item1)).ToList();
        if (!_selectedOnly) rows = rows.Where(rw => rw.Item1 != "base").ToList();
        bool drawing = _format >= 5;
        bool can = rows.Count > 0 && (_format != 3 || sketches.Count > 0) && (!drawing || s.Doc.Drawing.Sheets.Count > 0);
        var tip = drawing && s.Doc.Drawing.Sheets.Count == 0 ? "The design has no drawing sheets (Drawing workspace)" : drawing ? "The drawing of each configuration, its part number in the title block (the design itself is not changed)" : "Export the configurations (the design itself is not changed)";
        if (Ui.Button(new Rect(x, y, 96, h), $"Export {rows.Count}", "export", ButtonStyle.Primary, can, tip, idOverride: "cfg:xgo"))
        {
            var before = s.Journal.Entries.Count;
            var args = new Dictionary<string, object?>
            {
                ["pattern"] = _pattern, ["format"] = FormatOps[_format], ["folder"] = _folder,
                ["configs"] = string.Join(", ", rows.Select(rw => rw.Item2)),
            };
            if (_format == 3 && sketches.Count > 0) args["sketch"] = sketches[Math.Clamp(_dxfSketch, 0, sketches.Count - 1)];
            // The summary shown next to the button is the last report the export wrote to the journal.
            Wb.Post(() =>
            {
                Wb.Call("config.export_all", args);
                _exportResult = s.Journal.Entries.Skip(before).LastOrDefault(j => j.Operator == "report")?.Message;
            });
        }
        x += 104;
        if (_exportResult != null) P.TextIn(P.Fit(_exportResult, strip.Right - x - 8, FontSize.Small), new Rect(x, strip.Y, strip.Right - x - 8, strip.H), T.TextDim, HAlign.Left, FontSize.Small);
        return r.CutTop(34);
    }
}

/// <summary>Configuration menus and markers shared by the table, the app bar, the browser, the timeline and the parameters.</summary>
public static class ConfigUi
{
    public static string KindIcon(Document doc, ConfigColumn c) => c.Kind switch
    {
        ConfigColumnKind.Parameter => "param",
        ConfigColumnKind.Suppression => "suppress",
        ConfigColumnKind.FeatureProperty => doc.FindFeature(c.Target)?.Info.Icon ?? "feature",
        ConfigColumnKind.Appearance => "appearance",
        ConfigColumnKind.Visibility => "eye",
        _ => "info",
    };

    private static bool Has(Document doc, ConfigColumnKind kind, string target, string? prop = null) =>
        doc.Configurations?.Columns.Any(c => c.Kind == kind && c.Target == target && c.Property == prop) ?? false;

    /// <summary>
    /// Adds an item (a "column" in the data) after the frame and, when that worked, opens the table so the user sees
    /// the new line. <paramref name="target"/> is a parameter name, feature id, body key or document key by kind.
    /// </summary>
    private static void AddColumn(Workbench wb, ConfigColumnKind kind, string target, string? prop = null)
    {
        wb.Post(() =>
        {
            if (wb.Call("config.add_column", new() { ["kind"] = ConfigText.Kind(kind), ["target"] = target, ["property"] = prop ?? "" })) wb.ShowConfigurations();
        });
    }

    /// <summary>Adds a configuration named "ConfigurationN" that starts with the active configuration's values.</summary>
    public static void AddConfiguration(Workbench wb)
    {
        var t = wb.Session.Doc.Configurations;
        var name = t == null ? "Configuration1" : ConfigEngine.UniqueName(t, "Configuration");
        var copy = t?.ActiveRow?.Name ?? "";
        wb.Post(() => { if (wb.Call("config.add", new() { ["name"] = name, ["copy_from"] = copy })) wb.ShowConfigurations(); });
    }

    private static List<MenuEntry> OrNone(List<MenuEntry> l) => l.Count > 0 ? l : new List<MenuEntry> { new("(none)", Enabled: false) };

    /// <summary>"Add column" menu: from the selection, parameters, timeline features, bodies and document properties.</summary>
    public static List<MenuEntry> AddColumnMenu(Workbench wb)
    {
        var s = wb.Session;
        var doc = s.Doc;
        var table = s.Result?.Parameters ?? ParameterTable.Build(doc);
        var list = new List<MenuEntry>();
        // From the selection first.
        foreach (var item in s.Selection.Items.Take(4))
        {
            if (item.Kind is SelKind.Body or SelKind.Face && s.State.Body(item.Key) is { } b)
            {
                list.Add(new MenuEntry($"Appearance of {wb.BodyName(b)}", () => AddColumn(wb, ConfigColumnKind.Appearance, b.Key), "appearance", Enabled: !Has(doc, ConfigColumnKind.Appearance, b.Key)));
                list.Add(new MenuEntry($"Visibility of {wb.BodyName(b)}", () => AddColumn(wb, ConfigColumnKind.Visibility, b.Key), "eye", Enabled: !Has(doc, ConfigColumnKind.Visibility, b.Key)));
            }
            else if (item.Kind is SelKind.Feature or SelKind.Sketch or SelKind.ConstructionPlane or SelKind.ConstructionAxis && doc.FindFeature(item.Key) is { } f)
                list.Add(new MenuEntry($"Suppress {f.Name}", () => AddColumn(wb, ConfigColumnKind.Suppression, f.Id), "suppress", Enabled: !Has(doc, ConfigColumnKind.Suppression, f.Id)));
        }
        if (list.Count > 0) list.Add(MenuEntry.Separator);

        // Submenus by kind; anything already in the table is greyed out. User parameters are the named ones of the
        // Parameters list; model parameters are the dimensions and inputs of features (d1, d2...).
        var user = doc.Parameters.Select(p => new MenuEntry($"{p.Name}  = {p.Expression}", () => AddColumn(wb, ConfigColumnKind.Parameter, p.Name), "param", Enabled: !Has(doc, ConfigColumnKind.Parameter, p.Name))).ToList();
        list.Add(new MenuEntry("User Parameter", Icon: "param", Children: OrNone(user)));
        var model = doc.Features
            .Select(f => (f, ps: table.Entries.Where(e => e.Source == ParameterSource.Model && e.FeatureId == f.Id).ToList()))
            .Where(x => x.ps.Count > 0)
            .Select(x => new MenuEntry(x.f.Name, Icon: x.f.Info.Icon, Children: x.ps.Select(e =>
                new MenuEntry($"{e.Name}  {e.PropertyLabel} = {e.Expression}", () => AddColumn(wb, ConfigColumnKind.Parameter, e.Name), Enabled: !Has(doc, ConfigColumnKind.Parameter, e.Name))).ToList()))
            .ToList();
        list.Add(new MenuEntry("Model Parameter", Icon: "dimension", Children: OrNone(model)));
        var supp = doc.Features.Select(f => new MenuEntry(f.Name, () => AddColumn(wb, ConfigColumnKind.Suppression, f.Id), f.Info.Icon, Enabled: !Has(doc, ConfigColumnKind.Suppression, f.Id))).ToList();
        list.Add(new MenuEntry("Feature Suppression", Icon: "suppress", Children: OrNone(supp)));
        var opts = doc.Features
            .Select(f => (f, props: RnaStruct.For(f.GetType()).Properties.Where(ConfigEngine.IsConfigurableProperty).ToList()))
            .Where(x => x.props.Count > 0)
            .Select(x => new MenuEntry(x.f.Name, Icon: x.f.Info.Icon, Children: x.props.Select(p =>
                new MenuEntry($"{p.Label}  = {p.Format(x.f)}", () => AddColumn(wb, ConfigColumnKind.FeatureProperty, x.f.Id, p.Identifier), Enabled: !Has(doc, ConfigColumnKind.FeatureProperty, x.f.Id, p.Identifier))).ToList()))
            .ToList();
        list.Add(new MenuEntry("Feature Option", Icon: "gear", Children: OrNone(opts)));
        var bodies = s.State.Bodies;
        list.Add(new MenuEntry("Appearance", Icon: "appearance", Children: OrNone(bodies.Select(b =>
            new MenuEntry(wb.BodyName(b), () => AddColumn(wb, ConfigColumnKind.Appearance, b.Key), "body", Enabled: !Has(doc, ConfigColumnKind.Appearance, b.Key))).ToList())));
        var vis = bodies.Select(b => new MenuEntry(wb.BodyName(b), () => AddColumn(wb, ConfigColumnKind.Visibility, b.Key), "body", Enabled: !Has(doc, ConfigColumnKind.Visibility, b.Key)))
            .Concat(doc.Components.Where(c => c.ParentId != null).Select(c => new MenuEntry(c.Name, () => AddColumn(wb, ConfigColumnKind.Visibility, c.Id), "component", Enabled: !Has(doc, ConfigColumnKind.Visibility, c.Id)))).ToList();
        list.Add(new MenuEntry("Visibility", Icon: "eye", Children: OrNone(vis)));
        var keys = new[] { "Revision", "Finish", "Material", "Customer", "Drawing" }
            .Concat(doc.Metadata.Keys.Where(k => k is not ("PartNumber" or "Description")))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(k => new MenuEntry(k, () => AddColumn(wb, ConfigColumnKind.DocumentProperty, k), "info", Enabled: !Has(doc, ConfigColumnKind.DocumentProperty, k))).ToList();
        list.Add(new MenuEntry("Document Property", Icon: "info", Children: keys));
        return list;
    }

    /// <summary>Configuration switcher menu (app bar, browser).</summary>
    public static List<MenuEntry> SwitchMenu(Workbench wb)
    {
        var t = wb.Session.Doc.Configurations;
        var list = new List<MenuEntry>();
        var baseName = t?.BaseName ?? "Default";
        list.Add(new MenuEntry($"{baseName}  (base design)", () => Activate(wb, baseName), "config", Checked: t?.Active == null, Tooltip: "The base design: values every configuration inherits"));
        foreach (var row in t?.Rows ?? new List<ConfigRow>())
        {
            var name = row.Name;
            list.Add(new MenuEntry(row.PartNumber.Length > 0 ? $"{name}   ·  {row.PartNumber}" : name, () => Activate(wb, name), "config", Checked: row.Id == t!.Active,
                Tooltip: row.Description.Length > 0 ? row.Description : null));
        }
        list.Add(MenuEntry.Separator);
        list.Add(new MenuEntry("New Configuration", () => AddConfiguration(wb), "plus", Enabled: wb.PollOk("config.add")));
        list.Add(new MenuEntry("Configurations Table…", () => wb.ShowConfigurations(), "config"));
        list.Add(new MenuEntry("Export Configurations…", () => wb.ShowConfigurations(export: true), "export", Enabled: t is { Rows.Count: > 0 }));
        return list;
    }

    private static void Activate(Workbench wb, string name) => wb.Post(() => wb.Call("config.activate", new() { ["config"] = name }));

    /// <summary>"Configure" submenu for a timeline feature: suppression, options and its parameters as columns.</summary>
    public static MenuEntry FeatureMenu(Workbench wb, Feature f)
    {
        var doc = wb.Session.Doc;
        var items = new List<MenuEntry>
        {
            new("Suppression", () => AddColumn(wb, ConfigColumnKind.Suppression, f.Id), "suppress", Enabled: !Has(doc, ConfigColumnKind.Suppression, f.Id)),
        };
        foreach (var p in RnaStruct.For(f.GetType()).Properties.Where(ConfigEngine.IsConfigurableProperty))
            items.Add(new MenuEntry(p.Label, () => AddColumn(wb, ConfigColumnKind.FeatureProperty, f.Id, p.Identifier), "gear", Enabled: !Has(doc, ConfigColumnKind.FeatureProperty, f.Id, p.Identifier)));
        var ps = f.ExpressionProps().Where(x => x.Expr.ParamName != null).ToList();
        if (ps.Count > 0) items.Add(MenuEntry.Separator);
        foreach (var (label, expr, _) in ps)
            items.Add(new MenuEntry($"{label} ({expr.ParamName})", () => AddColumn(wb, ConfigColumnKind.Parameter, expr.ParamName!), "param", Enabled: !Has(doc, ConfigColumnKind.Parameter, expr.ParamName!)));
        return new MenuEntry("Vary by Configuration", Icon: "config", Children: items);
    }

    /// <summary>"Vary by configuration" submenu for a body (browser).</summary>
    public static MenuEntry BodyMenu(Workbench wb, string bodyKey)
    {
        var doc = wb.Session.Doc;
        return new MenuEntry("Vary by Configuration", Icon: "config", Children: new List<MenuEntry>
        {
            new("Appearance", () => AddColumn(wb, ConfigColumnKind.Appearance, bodyKey), "appearance", Enabled: !Has(doc, ConfigColumnKind.Appearance, bodyKey)),
            new("Visibility", () => AddColumn(wb, ConfigColumnKind.Visibility, bodyKey), "eye", Enabled: !Has(doc, ConfigColumnKind.Visibility, bodyKey)),
        });
    }

    /// <summary>
    /// Marker at the right of a parameter's name in the Parameters editor: configured parameters show where edits go;
    /// others offer (on hover) to become a column. Returns the rest of the name cell.
    /// </summary>
    public static Rect ParameterBadge(Workbench wb, Rect nameCell, string paramName)
    {
        var doc = wb.Session.Doc;
        var t = doc.Configurations;
        var col = t?.Columns.FirstOrDefault(c => c.Kind == ConfigColumnKind.Parameter && string.Equals(c.Target, paramName, StringComparison.OrdinalIgnoreCase));
        var r = new Rect(nameCell.Right - 20, nameCell.CenterY - 9, 18, 18);
        if (col != null)
        {
            var row = t!.ActiveRow;
            var own = row != null && ConfigEngine.Cell(row, col) != null;
            var tip = row != null
                ? $"Varies by configuration. Edits go to \"{row.Name}\" ({(own ? "its own value" : "it inherits the base value now; an edit gives it its own")}); the base design keeps {ConfigEngine.BaseText(doc, col)}.\nClick to open the configuration table."
                : $"Varies by configuration. \"{t.BaseName}\" (the base design) is active: edits change the base value that configurations without their own value inherit.\nClick to open the configuration table.";
            if (wb.Ui.IconButton(r, "config", tip, selected: own, tint: wb.Ui.Theme.Accent, id: "pcfg:" + paramName)) wb.ShowConfigurations();
        }
        else if (wb.Ui.IsMouseOver(nameCell) && wb.PollOk("config.add_column"))
        {
            if (wb.Ui.IconButton(r, "config", "Vary by configuration (add it to the configuration table)", tint: wb.Ui.Theme.TextDim, id: "pcfg:" + paramName))
                AddColumn(wb, ConfigColumnKind.Parameter, paramName);
        }
        return nameCell.CutRight(22);
    }
}

[Operator("wm.configurations", "Configurations", Description = "Open the configuration table: design variants, their values, checks and batch export.", Icon = "config", Flags = OpFlags.None)]
public sealed class ConfigurationsPanelOp : Ops.UiOperator
{
    [Prop("Export", Description = "Open the export options.")] public bool Export { get; set; }
    public override OpStatus Execute(OpContext ctx) { Wb!.ShowConfigurations(Export); return OpStatus.Finished; }
}
