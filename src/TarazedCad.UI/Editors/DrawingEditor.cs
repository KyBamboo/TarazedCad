using System.Runtime.CompilerServices;
using TarazedCad.Core.Drawings;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Serialization;
using TarazedCad.Drafting;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

public enum DrawingTool { Select, BaseView, ProjectedView, SectionView, OffsetSection, HalfSection, BrokenOut, DetailView, Dimension, HoleCallout, Note, FeatureControl, Datum, PickFront, FoldDimension }

/// <summary>
/// The Drawing workspace canvas: a sheet of paper with pan (middle/right drag) and zoom (wheel), sheet tabs, selection and
/// dragging of views, dimensions, notes, feature control frames and datum symbols, and the view (base, projected, full /
/// offset / half / broken-out section, detail), dimension, callout, note and GD&amp;T tools. Everything it changes goes
/// through drawing.* operators (undo, journal, scripts); the PDF/DXF writers and this canvas draw the same graphics.
/// </summary>
/// <remarks>
/// <para>
/// Coordinates: the sheet is in paper millimetres with the origin at the bottom-left corner of the paper and y up,
/// as on a printed drawing. The canvas maps that to screen pixels with a zoom <c>_z</c> (pixels per paper mm) and an
/// offset; <see cref="S"/> goes from paper to screen, <see cref="M"/> back.
/// </para>
/// <para>
/// Each frame: compose the sheet into a flat list of graphics (cached until anything it depends on changes), paint
/// it, draw the active tool's previews, handle the mouse, then the sheet tabs and the floating properties panel.
/// Tools are small state machines driven by clicks collected in <c>_clicks</c>; the last click calls a drawing.*
/// operator. Drags move the item's data live for feedback, then put it back and make the same change through an
/// operator on release, so that each drag is one undo step.
/// </para>
/// </remarks>
public sealed class DrawingEditor : Editor
{
    public DrawingEditor(Workbench wb) : base(wb)
    {
        // The drawing engine computes view geometry (hidden-line removal) in the background and signals each update;
        // bumping the version makes the next frame recompose the sheet. It may fire on another thread.
        // (Every design the window opens has an engine of its own; all of them are listened to.)
        wb.Adopted += s =>
        {
            DrawingEngine.For(s).Updated += () => { Interlocked.Increment(ref _engineVersion); wb.RequestRedraw(); };
            s.DocumentReplaced += () => { if (ReferenceEquals(s, wb.Session)) Forget(); };
        };
    }

    /// <summary>The design on the sheet is another one now: what was composed, selected or in hand belonged to the old one.</summary>
    private void Forget() { _key = null; _selection.Clear(); CancelTool(); }

    public override void RestoreTabState(object? state) => Forget();

    public override SpaceType Type => SpaceType.Drawing;
    public override string Title => "Drawing";
    public override string Icon => "drawing_sheet";

    public DrawingTool Tool { get; private set; }
    public string? ActiveToolId => Tool switch
    {
        DrawingTool.BaseView => "drawing.tool_base_view", DrawingTool.ProjectedView => "drawing.tool_projected_view",
        DrawingTool.SectionView => "drawing.tool_section_view", DrawingTool.DetailView => "drawing.tool_detail_view",
        DrawingTool.OffsetSection => "drawing.tool_offset_section", DrawingTool.HalfSection => "drawing.tool_half_section", DrawingTool.BrokenOut => "drawing.tool_broken_out",
        DrawingTool.Dimension => "drawing.tool_dimension", DrawingTool.HoleCallout => "drawing.tool_hole_callout", DrawingTool.Note => "drawing.tool_note",
        DrawingTool.FeatureControl => "drawing.tool_feature_control", DrawingTool.Datum => "drawing.tool_datum",
        DrawingTool.FoldDimension => "drawing.tool_fold_dimensions",
        _ => null,
    };

    /// <summary>Orientation used by the base view tool.</summary>
    public string BaseOrientation { get; set; } = "front";
    public string BaseScale { get; set; } = "auto";
    public string? SheetId { get; set; }

    private int _engineVersion;
    private int _sheetCount;
    private float _panelContent = 300;
    private Vec2f[] _fillBuffer = new Vec2f[64];
    private DrawingData Data => Wb.Session.Doc.Drawing;
    private DrawingSheet? Sheet => Data.Sheets.FirstOrDefault(s => s.Id == SheetId) ?? Data.Sheets.FirstOrDefault();

    // ---- view transform: screen = (ox + x·z, oy − y·z) ----
    // (_ox, _oy) is the screen position of the paper's origin; the minus sign flips paper y-up to screen y-down.
    private double _z, _ox, _oy;
    private bool _fitRequested = true;
    private string? _fitSheet;
    private Rect _canvas;
    private Vec2f S(Vec2d p) => new((float)(_ox + p.X * _z), (float)(_oy - p.Y * _z));
    private Vec2d M(Vec2f s) => new((s.X - _ox) / _z, (_oy - s.Y) / _z);
    /// <summary>Where a point of the paper (mm) is on the screen as the sheet is shown now: for clicking a spot on it.</summary>
    public Vec2f ScreenOf(Vec2d sheetPoint) => S(sheetPoint);

    // ---- composed sheet cache ----
    // _g: everything to paint (curves, hatches, fills, text, each tagged with the item it belongs to);
    // _layout: where views, dimensions and annotations ended up, for hit testing and snapping.
    private SheetGraphics? _g;
    private SheetLayout? _layout;
    private string? _key;
    // Hatch lines per hatch region, computed once; the weak table drops them with the composed graphics.
    private readonly ConditionalWeakTable<SheetHatch, List<(Vec2d, Vec2d)>> _hatchCache = new();

    // ---- selection and dragging ----
    private readonly HashSet<string> _selection = new();
    private string? _hover;
    private string? _dragItem;
    private Vec2f _pressAt;
    private bool _pressed, _dragging;
    private Vec2d _dragOrigin;
    private (double Offset, double Shift, double Angle) _dimOrigin;
    private bool _panning;

    // ---- tool state ----
    /// <summary>Id of the view the active tool works on (the parent of a projected or section view...).</summary>
    private string? _toolView;
    /// <summary>Points clicked so far by the active tool (paper mm), with what each one snapped to.</summary>
    private readonly List<(Vec2d P, SnapHit? Hit)> _clicks = new();
    /// <summary>Snap target under the mouse this frame (drawn as a marker), if any.</summary>
    private SnapHit? _snap;
    private string _noteText = "";
    private Vec2d? _noteAt, _noteLeader;
    /// <summary>Settings of the feature control frame tool (edited in the panel, copied into each new frame).</summary>
    private readonly DrawingFeatureControl _fcfTemplate = new() { Characteristic = GdtCharacteristic.Position, Tolerance = 0.1, Diameter = true, Modifier = MaterialCondition.MMC, Datum1 = "A", Datum2 = "B", Datum3 = "C" };
    private string _datumLetter = "";
    private Vec2d _gdtOffsetOrigin, _gdtPositionOrigin;

    public void SetTool(DrawingTool t)
    {
        CancelTool();
        Tool = t;
        if (t is DrawingTool.ProjectedView or DrawingTool.SectionView or DrawingTool.DetailView or DrawingTool.OffsetSection or DrawingTool.HalfSection or DrawingTool.BrokenOut)
            _toolView = _selection.Where(x => x.StartsWith("view:", StringComparison.Ordinal)).Select(x => x[5..]).FirstOrDefault();
        Wb.RequestRedraw();
    }

    public void CancelTool()
    {
        Tool = DrawingTool.Select;
        _toolView = null; _clicks.Clear(); _snap = null; _noteAt = null; _noteLeader = null;
    }

    public void Fit() { _fitRequested = true; Wb.RequestRedraw(); }

    public IReadOnlyCollection<string> Selection => _selection;

    /// <summary>Show the sheet / title block / standard properties when nothing is selected.</summary>
    public bool ShowSheetProperties { get; set; }

    /// <summary>Selects drawing items ("view:ID", "dim:ID", "note:ID", or bare ids / view names).</summary>
    public void Select(IEnumerable<string> items)
    {
        _selection.Clear();
        foreach (var raw in items)
        {
            if (raw.Contains(':')) { _selection.Add(raw); continue; }
            if (Data.FindView(raw) is { } fv) { _selection.Add("view:" + fv.View.Id); SheetId = fv.Sheet.Id; }
            else if (Data.FindDimension(raw) is { } fd) { _selection.Add("dim:" + raw); SheetId = fd.Sheet.Id; }
            else if (Data.FindNote(raw) is { } fn) { _selection.Add("note:" + raw); SheetId = fn.Sheet.Id; }
            else if (Data.FindFeatureControl(raw) is { } ff) { _selection.Add("gdt:" + raw); SheetId = ff.Sheet.Id; }
            else if (Data.FindDatum(raw) is { } fdt) { _selection.Add("datum:" + raw); SheetId = fdt.Sheet.Id; }
        }
        Wb.RequestRedraw();
    }

    // ------------------------------------------------------------------ frame

    public override void Draw(Rect r)
    {
        _canvas = r;
        var s = Wb.Session;
        P.FillRect(r, T.ViewBottom.Darken(0.12f));
        P.PushClip(r);
        var tabs = r.TakeBottom(28);
        var area = r.CutBottom(28);
        var sheet = Sheet;
        if (sheet == null)
        {
            DrawEmpty(area);
            DrawTabs(tabs);
            P.PopClip();
            return;
        }
        // A sheet added (toolbar, script) becomes the current one.
        if (Data.Sheets.Count > _sheetCount && _sheetCount > 0) { SheetId = Data.Sheets[^1].Id; sheet = Data.Sheets[^1]; }
        _sheetCount = Data.Sheets.Count;
        if (SheetId != sheet.Id) { SheetId = sheet.Id; _fitRequested = true; }
        Compose(sheet);
        var (W, H) = sheet.Paper;
        // Fit the paper (W × H mm) into the canvas with a 20 px margin, centred, on request or when the sheet or its
        // size or orientation changed.
        if (_fitRequested || _fitSheet != sheet.Id + sheet.Size + sheet.Orientation || _z <= 0)
        {
            _z = Math.Max(0.05, Math.Min((area.W - 40) / W, (area.H - 40) / H));
            _ox = area.X + (area.W - W * _z) / 2; _oy = area.Y + (area.H + H * _z) / 2;
            _fitRequested = false; _fitSheet = sheet.Id + sheet.Size + sheet.Orientation;
        }
        // Paper.
        var paper = Rect.FromLTRB(S(new Vec2d(0, H)).X, S(new Vec2d(0, H)).Y, S(new Vec2d(W, 0)).X, S(new Vec2d(W, 0)).Y);
        P.Shadow(paper, 2, 16, T.Shadow);
        P.FillRect(paper, Col.White);
        if (_g != null) Paint(_g);
        DrawToolOverlay();
        HandleInput(area);
        DrawTabs(tabs);
        DrawStatusOverlay(area);
        P.PopClip();
        DrawPanel(area);
    }

    /// <summary>
    /// Rebuilds the sheet's graphics when anything they depend on changed: the drawing data, body and component
    /// settings, the evaluated model (compared by object identity: each recompute makes a new one) or a background
    /// view update.
    /// wait: false returns at once with views that are still computing marked as such.
    /// </summary>
    private void Compose(DrawingSheet sheet)
    {
        var s = Wb.Session;
        // The drawing data is serialized and hashed every frame, so any edit to it (even a live drag) is noticed.
        var key = $"{sheet.Id}|{Json.HashText(Json.Serialize(Data, compact: true))}|{Json.Hash(s.Doc.Bodies)}|{Json.Hash(s.Doc.Components)}|{RuntimeHelpers.GetHashCode(s.State)}|{_engineVersion}";
        if (key == _key && _g != null) return;
        try
        {
            _g = SheetComposer.Compose(s, sheet, wait: false, out var layout);
            _layout = layout;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or Kernel.KernelException)
        {
            s.Report(Core.Ops.ReportLevel.Error, "Drawing: " + e.Message);
        }
        _key = key;
    }

    private void DrawEmpty(Rect area)
    {
        var msg = "This design has no drawing sheets yet.";
        P.TextIn(msg, new Rect(area.X, area.CenterY - 50, area.W, 24), T.Text, HAlign.Center, FontSize.Large);
        P.TextIn("A sheet holds views of the model, dimensions, notes and the title block; export it as PDF or DXF.", new Rect(area.X, area.CenterY - 22, area.W, 20), T.TextDim, HAlign.Center, FontSize.Small);
        var b = new Rect(area.CenterX - 110, area.CenterY + 8, 220, 34);
        if (Ui.Button(b, "New Sheet (ANSI B)", "drawing_sheet", ButtonStyle.Primary, tooltip: "Add a 17 × 11 in sheet, then place the base view"))
        {
            Wb.Call("drawing.new_sheet");
            SheetId = Data.Sheets.LastOrDefault()?.Id;
            SetTool(DrawingTool.BaseView);
        }
        var b2 = new Rect(area.CenterX - 110, b.Bottom + 8, 220, 30);
        if (Ui.Button(b2, "New Sheet (ISO A3)", "drawing_sheet", ButtonStyle.Normal))
        {
            Wb.Call("drawing.new_sheet", new() { ["size"] = "A3" });
            SheetId = Data.Sheets.LastOrDefault()?.Id;
            SetTool(DrawingTool.BaseView);
        }
    }

    // ------------------------------------------------------------------ painting

    private static readonly Col Ink = Col.Hex("#1A1A1A");

    private Col ColorFor(string? tag)
    {
        if (tag == null) return Ink;
        var item = ItemOf(tag);
        if (item != null && _selection.Contains(item)) return T.Accent;
        if (item != null && item == _hover) return T.AccentHover;
        if (item != null && item.StartsWith("dim:", StringComparison.Ordinal) && _layout != null && _layout.Dimensions.TryGetValue(item[4..], out var d) && d.Dangling) return T.Error;
        if (item != null && (item.StartsWith("gdt:", StringComparison.Ordinal) || item.StartsWith("datum:", StringComparison.Ordinal)) && _layout != null)
        {
            var id = item[(item.IndexOf(':') + 1)..];
            if (_layout.Problems.Any(p => p.Contains(id + " lost", StringComparison.Ordinal) || p.Contains("(" + id + ")", StringComparison.Ordinal))) return T.Error;
        }
        return Ink;
    }

    /// <summary>Selection key of a graphics tag: "view:ID" (also for its cutting-plane marker), "dim:ID", "note:ID", "gdt:ID", "datum:ID".</summary>
    private static string? ItemOf(string tag)
    {
        if (tag.StartsWith("view:", StringComparison.Ordinal)) { var i = tag.IndexOf(':', 5); return i < 0 ? tag : tag[..i]; }
        if (tag.StartsWith("dim:", StringComparison.Ordinal) || tag.StartsWith("note:", StringComparison.Ordinal) || tag.StartsWith("gdt:", StringComparison.Ordinal) || tag.StartsWith("datum:", StringComparison.Ordinal)) return tag;
        return null;
    }

    /// <summary>Paints sheet graphics, each item coloured by its tag (selected, hovered, broken reference).</summary>
    private void Paint(SheetGraphics g, Col? overrideColor = null)
    {
        // The visible part of the paper in mm, to skip curves entirely off screen when zoomed in.
        var clip = P.CurrentClip;
        var view = Box2d.Empty;
        view.Add(M(new Vec2f(clip.X, clip.Y))); view.Add(M(new Vec2f(clip.Right, clip.Bottom)));
        foreach (var it in g.Items)
        {
            var col = overrideColor ?? ColorFor(it.Tag);
            switch (it)
            {
                case SheetHatch h:
                    {
                        if (!_hatchCache.TryGetValue(h, out var lines)) { lines = Hatching.Lines(h.Loops, h.AngleDeg, h.Spacing, h.ClipCenter, h.ClipRadius); _hatchCache.AddOrUpdate(h, lines); }
                        // Line widths are in paper mm, scaled with the zoom but never thinner than a hairline.
                        float w = Math.Max(0.6f, (float)(DraftStyles.For(LineClass.Hatch).Width * _z));
                        foreach (var (a, b) in lines) P.Line(S(a), S(b), w, col.WithAlpha(200));
                        break;
                    }
                case SheetCurve c:
                    {
                        var bb = c.Curve.Bounds();
                        if (!bb.Overlaps(view, 1)) continue;
                        var st = DraftStyles.For(c.Class);
                        DrawCurve(c.Curve, st, col);
                        break;
                    }
                case SheetFill f:
                    {
                        // Solid fills (GD&T symbol glyphs, datum triangles), every point; the buffer grows to the largest
                        // fill seen and is reused.
                        int n = f.Polygon.Count;
                        if (_fillBuffer.Length < n) _fillBuffer = new Vec2f[Math.Max(n, _fillBuffer.Length * 2)];
                        for (int i = 0; i < n; i++) _fillBuffer[i] = S(f.Polygon[i]);
                        P.FillPolygon(_fillBuffer.AsSpan(0, n), col);
                        break;
                    }
                case SheetText t:
                    DrawText(t, col);
                    break;
            }
        }
    }

    private void DrawCurve(Curve2d c, LineStyle st, Col col)
    {
        float w = Math.Max(0.8f, (float)(st.Width * _z));
        // Curves are flattened to a polyline that stays within 0.35 screen pixels of the true curve at this zoom.
        List<Vec2d> pts = c is LineSeg2d l ? new() { l.A, l.B } : c.Polyline(Math.Max(1e-3, 0.35 / _z));
        if (pts.Count < 2) return;
        // A dash pattern shorter than 4 px on screen would only flicker: draw the line solid.
        if (st.Dash == null || st.Dash.Sum() * _z < 4)
        {
            Span<Vec2f> sp = pts.Count <= 512 ? stackalloc Vec2f[pts.Count] : new Vec2f[pts.Count];
            for (int i = 0; i < pts.Count; i++) sp[i] = S(pts[i]);
            P.Polyline(sp, w, col);
            return;
        }
        // Dashes along the polyline (pattern in paper mm).
        // The pattern alternates drawn and gap lengths, starting with a dash; k is the current element and left what
        // remains of it. It carries on across polyline segments, so dashes run round corners.
        var dash = st.Dash;
        int k = 0; double left = dash[0]; bool on = true;
        for (int i = 1; i < pts.Count; i++)
        {
            var a = pts[i - 1]; var b = pts[i];
            double len = Vec2d.Distance(a, b), pos = 0;
            while (pos < len)
            {
                double step = Math.Min(left, len - pos);
                if (on && step > 0) P.Line(S(Vec2d.Lerp(a, b, pos / len)), S(Vec2d.Lerp(a, b, (pos + step) / len)), w, col);
                pos += step; left -= step;
                if (left <= 1e-9) { k = (k + 1) % dash.Length; left = dash[k]; on = !on; }
            }
        }
    }

    /// <summary>
    /// Sheet text drawn with the UI font but placed and sized like the drafting font the PDF and DXF use, so the canvas
    /// matches the export: each run is mapped from the UI font's layout box onto the drafting font's box (width
    /// <c>run.Width</c>, cap height <c>t.Height</c> mm), rotated and placed on the paper. Drafting symbols the font
    /// lacks (counterbore, countersink, depth, GD&amp;T characteristics) are drawn as strokes instead.
    /// </summary>
    private void DrawText(SheetText t, Col col)
    {
        // Cap height on screen in pixels; t.Height is in paper mm.
        double capPx = t.Height * _z;
        var origin = t.Position + DraftFont.AnchorOffset(t.Text, t.Height, t.H, t.V).Rotate(t.Rotation);
        if (capPx < 2.5)
        {
            // Too small to read: a grey bar where the text is.
            var end = origin + new Vec2d(DraftFont.Width(t.Text, t.Height), 0).Rotate(t.Rotation);
            P.Line(S(origin + new Vec2d(0, t.Height / 2).Rotate(t.Rotation)), S(end + new Vec2d(0, t.Height / 2).Rotate(t.Rotation)), (float)Math.Max(1, capPx * 0.6), col.WithAlpha(110));
            return;
        }
        // The UI font size nearest the result, for the cleanest glyphs; em is that size in pixels (the painter's 11, 13,
        // 16, 20 px) and capLayout its cap height, taken as 72 % of the em. The baseline is where a cap-height glyph
        // sits when centred in the line height.
        var size = capPx >= 11 ? FontSize.Title : capPx >= 8 ? FontSize.Large : capPx >= 6 ? FontSize.Normal : FontSize.Small;
        double em = size switch { FontSize.Title => 20, FontSize.Large => 16, FontSize.Normal => 13, _ => 11 };
        double capLayout = em * 0.72;
        float lh = P.LineHeight(size);
        double baseline = (lh + capLayout) / 2;
        foreach (var run in DraftFont.Runs(t.Text, t.Height))
        {
            var at = origin + new Vec2d(run.X, 0).Rotate(t.Rotation);
            if (run.Symbol != '\0')
            {
                float sw = Math.Max(0.8f, (float)(DraftFont.SymbolWeight(t.Height) * _z));
                foreach (var stroke in DraftFont.SymbolStrokes(run.Symbol, t.Height))
                    for (int i = 1; i < stroke.Count; i++) P.Line(S(at + stroke[i - 1].Rotate(t.Rotation)), S(at + stroke[i].Rotate(t.Rotation)), sw, col);
                continue;
            }
            // Scale factors from UI layout pixels to paper mm: sx stretches the run to the drafting font's width, sy maps
            // the cap height. The warp below takes a point q of the laid-out text (y down from its top) to paper
            // coordinates (y up from the baseline), rotates it with the text, and then to the screen.
            double layoutW = Math.Max(1e-3, P.MeasureText(run.Text, size).X);
            double sx = run.Width / layoutW, sy = t.Height / capLayout;
            var rot = t.Rotation;
            P.TextWarped(run.Text, size, q =>
            {
                var local = new Vec2d(q.X * sx, -(q.Y - baseline) * sy);
                return S(at + local.Rotate(rot));
            }, col);
        }
    }

    // ------------------------------------------------------------------ input

    private PlacedView? ViewUnder(Vec2d p) => _layout == null ? null : DrawingSnap.ViewAt(_layout.Views.Values, p, 3);

    /// <summary>Item under a sheet point: GD&amp;T, dimensions and notes before views.</summary>
    private string? ItemAt(Vec2d p)
    {
        if (_layout == null) return null;
        // 4 screen pixels of slack, in paper mm. Among overlapping frames (or dimensions) the smallest box wins.
        double pad = 4 / _z;
        string? best = null; double area = double.MaxValue;
        foreach (var (id, b) in _layout.Annotations)
        {
            if (b.IsEmpty || !b.Contains(p, pad)) continue;
            var a = (b.Max.X - b.Min.X + 1) * (b.Max.Y - b.Min.Y + 1);
            if (a < area) { area = a; best = (Data.FindDatum(id) != null ? "datum:" : "gdt:") + id; }
        }
        if (best != null) return best;
        foreach (var (id, d) in _layout.Dimensions)
        {
            if (d.Bounds.IsEmpty || !d.Bounds.Contains(p, pad)) continue;
            var a = (d.Bounds.Max.X - d.Bounds.Min.X + 1) * (d.Bounds.Max.Y - d.Bounds.Min.Y + 1);
            if (a < area) { area = a; best = "dim:" + id; }
        }
        if (best != null) return best;
        foreach (var (id, b) in _layout.Notes)
            if (!b.IsEmpty && b.Contains(p, pad)) return "note:" + id;
        // Cutting-plane markers select their section view.
        if (_g != null)
            foreach (var it in _g.Items)
                if (it.Tag != null && it.Tag.EndsWith(":marker", StringComparison.Ordinal) && SheetGraphics.ItemBounds(it).Contains(p, pad)) return ItemOf(it.Tag);
        var v = ViewUnder(p);
        return v != null ? "view:" + v.View.Id : null;
    }

    private void HandleInput(Rect area)
    {
        var inp = Ui.In;
        bool over = Ui.IsMouseOver(area) && !inp.MouseConsumed;
        var mouse = inp.Mouse;
        var pm = M(mouse);
        // Zoom at the cursor, pan with the middle or right button.
        if (over && inp.WheelY != 0)
        {
            // 18 % per wheel notch. The origin is moved so the paper point under the cursor stays under it:
            // mouse − o is that point's offset in pixels, which scales with the zoom.
            double f = Math.Pow(1.18, inp.WheelY);
            double nz = Math.Clamp(_z * f, 0.05, 200);
            _ox = mouse.X - (mouse.X - _ox) * nz / _z; _oy = mouse.Y - (mouse.Y - _oy) * nz / _z; _z = nz;
            inp.WheelY = 0; Wb.RequestRedraw();
        }
        if (over && (inp.Pressed[2] || inp.Pressed[1])) { _panning = true; _pressAt = mouse; }
        if (_panning)
        {
            if (!inp.Down[2] && !inp.Down[1])
            {
                _panning = false;
                // A right click without moving: cancel the tool, or the context menu.
                if (inp.Released[1] && (mouse - _pressAt).Length < 4)
                {
                    if (Tool != DrawingTool.Select) CancelTool();
                    else ContextMenu(pm);
                }
            }
            else { _ox += inp.MouseDelta.X; _oy += inp.MouseDelta.Y; inp.MouseConsumed = true; Wb.RequestRedraw(); return; }
        }
        if (Tool != DrawingTool.Select) { ToolInput(over, pm); return; }

        // ---- select and drag ----
        if (over && !_pressed)
        {
            var h = ItemAt(pm);
            if (h != _hover) { _hover = h; Wb.RequestRedraw(); }
        }
        else if (!over && _hover != null && !_pressed) { _hover = null; Wb.RequestRedraw(); }
        Wb.Hint = null;
        // Press: select (Shift/Ctrl toggles; on empty paper without Shift, clears) and remember where the item was;
        // moving over 3 px turns the press into a drag; release ends it.
        if (over && inp.Pressed[0])
        {
            _pressed = true; _dragging = false; _pressAt = mouse;
            _dragItem = _hover;
            if (_dragItem == null) { if (!inp.Shift) _selection.Clear(); }
            else
            {
                if (inp.Shift || inp.Ctrl) { if (!_selection.Remove(_dragItem)) _selection.Add(_dragItem); }
                else if (!_selection.Contains(_dragItem)) { _selection.Clear(); _selection.Add(_dragItem); }
                BeginDrag(_dragItem);
            }
            inp.MouseConsumed = true;
            Wb.RequestRedraw();
        }
        if (_pressed && inp.Down[0] && _dragItem != null)
        {
            if (!_dragging && (mouse - _pressAt).Length > 3) _dragging = true;
            if (_dragging) { DragTo(_dragItem, pm, M(_pressAt)); Wb.RequestRedraw(); }
            inp.MouseConsumed = true;
        }
        if (_pressed && !inp.Down[0])
        {
            if (_dragging && _dragItem != null) EndDrag(_dragItem, pm, M(_pressAt));
            _pressed = false; _dragging = false; _dragItem = null;
        }
    }

    private void BeginDrag(string item)
    {
        if (item.StartsWith("view:", StringComparison.Ordinal) && Data.FindView(item[5..]) is { } fv) _dragOrigin = fv.View.Position;
        else if (item.StartsWith("note:", StringComparison.Ordinal) && Data.FindNote(item[5..]) is { } fn) _dragOrigin = fn.Note.Position;
        else if (item.StartsWith("dim:", StringComparison.Ordinal) && Data.FindDimension(item[4..]) is { } fd) _dimOrigin = (fd.Dim.Offset, fd.Dim.TextShift, fd.Dim.LeaderAngle);
        else if (GdtOffset(item) is { } off && _layout != null && _layout.AnnotationPositions.TryGetValue(item[(item.IndexOf(':') + 1)..], out var pos))
        { _gdtOffsetOrigin = off; _gdtPositionOrigin = pos; }
    }

    /// <summary>Offset of a selected frame or datum symbol (null for other items).</summary>
    private Vec2d? GdtOffset(string item) =>
        item.StartsWith("gdt:", StringComparison.Ordinal) && Data.FindFeatureControl(item[4..]) is { } ff ? ff.Frame.Offset :
        item.StartsWith("datum:", StringComparison.Ordinal) && Data.FindDatum(item[6..]) is { } fd ? fd.Datum.Offset : null;

    private void SetGdtOffset(string item, Vec2d v)
    {
        if (item.StartsWith("gdt:", StringComparison.Ordinal) && Data.FindFeatureControl(item[4..]) is { } ff) ff.Frame.Offset = v;
        else if (item.StartsWith("datum:", StringComparison.Ordinal) && Data.FindDatum(item[6..]) is { } fd) fd.Datum.Offset = v;
    }

    /// <summary>
    /// Live drag feedback: writes the moved position straight into the drawing data (no undo step yet). Views and
    /// notes move by the mouse travel; a dimension is re-placed so its line or text follows the mouse.
    /// </summary>
    private void DragTo(string item, Vec2d p, Vec2d start)
    {
        var delta = p - start;
        if (item.StartsWith("view:", StringComparison.Ordinal) && Data.FindView(item[5..]) is { } fv) fv.View.Position = _dragOrigin + delta;
        else if (item.StartsWith("note:", StringComparison.Ordinal) && Data.FindNote(item[5..]) is { } fn) fn.Note.Position = _dragOrigin + delta;
        else if (item.StartsWith("dim:", StringComparison.Ordinal) && Data.FindDimension(item[4..]) is { } fd && _layout != null && _layout.Views.TryGetValue(fd.Dim.ViewId, out var pv))
            DimensionPlacement.MoveTo(pv, fd.Dim, p);
        else if (GdtOffset(item) != null) SetGdtOffset(item, _gdtOffsetOrigin + delta);
    }

    /// <summary>Puts the original values back and applies the final ones through an operator (undo, journal).</summary>
    private void EndDrag(string item, Vec2d p, Vec2d start)
    {
        if (item.StartsWith("view:", StringComparison.Ordinal) && Data.FindView(item[5..]) is { } fv)
        {
            var target = fv.View.Position; fv.View.Position = _dragOrigin;
            Wb.Call("drawing.move", new() { ["item"] = fv.View.Id, ["position"] = target });
        }
        else if (item.StartsWith("note:", StringComparison.Ordinal) && Data.FindNote(item[5..]) is { } fn)
        {
            var target = fn.Note.Position; fn.Note.Position = _dragOrigin;
            Wb.Call("drawing.move", new() { ["item"] = fn.Note.Id, ["position"] = target });
        }
        else if (item.StartsWith("dim:", StringComparison.Ordinal) && Data.FindDimension(item[4..]) is { } fd)
        {
            var d = fd.Dim;
            var (o, sh, a) = (d.Offset, d.TextShift, d.LeaderAngle);
            (d.Offset, d.TextShift, d.LeaderAngle) = _dimOrigin;
            Wb.Call("drawing.edit_dimension", new() { ["dimension"] = d.Id, ["offset"] = o, ["text_shift"] = sh, ["leader_angle"] = MathX.Deg(a) });
        }
        else if (GdtOffset(item) != null)
        {
            // Frames and datum symbols store an offset from where they attach; drawing.move takes the absolute position
            // the drag ended at (the start position from the layout plus the mouse travel).
            SetGdtOffset(item, _gdtOffsetOrigin);
            Wb.Call("drawing.move", new() { ["item"] = item[(item.IndexOf(':') + 1)..], ["position"] = _gdtPositionOrigin + (p - start) });
        }
    }

    public override bool HandleKey(KeyPress k)
    {
        if (k.Is("Escape"))
        {
            if (Tool != DrawingTool.Select) CancelTool(); else _selection.Clear();
            Wb.RequestRedraw(); return true;
        }
        if (k.Is("Delete") || k.Is("Backspace"))
        {
            // Never falls through to the modelling keymap (Delete removes bodies there).
            if (Tool == DrawingTool.Select && _selection.Count > 0) DeleteSelection();
            return true;
        }
        if ((k.Is("Enter") || k.Is("KeypadEnter")) && Tool is DrawingTool.BrokenOut or DrawingTool.OffsetSection) { FinishPointTool(); return true; }
        if (k.Is("Home") || k.Is("F")) { Fit(); return true; }
        if (k.Is("D")) { SetTool(DrawingTool.Dimension); return true; }
        return false;
    }

    private void DeleteSelection()
    {
        var ids = _selection.Select(x => x[(x.IndexOf(':') + 1)..]).ToList();
        _selection.Clear();
        Wb.Call("drawing.delete", new() { ["items"] = ids });
    }

    private void ContextMenu(Vec2d p)
    {
        var item = ItemAt(p);
        var entries = new List<MenuEntry>();
        if (item != null)
        {
            if (!_selection.Contains(item)) { _selection.Clear(); _selection.Add(item); }
            if (item.StartsWith("view:", StringComparison.Ordinal))
            {
                var id = item[5..];
                entries.Add(new MenuEntry("Projected View", () => { SetTool(DrawingTool.ProjectedView); _toolView = id; }, "drawing_projected"));
                entries.Add(new MenuEntry("Section View", () => { SetTool(DrawingTool.SectionView); _toolView = id; }, "drawing_section"));
                entries.Add(new MenuEntry("Offset Section", () => { SetTool(DrawingTool.OffsetSection); _toolView = id; }, "drawing_offset_section"));
                entries.Add(new MenuEntry("Half Section", () => { SetTool(DrawingTool.HalfSection); _toolView = id; }, "drawing_half_section"));
                if (Data.FindView(id) is { } bv && bv.View.Kind is DrawingViewKind.Base or DrawingViewKind.Projected)
                    entries.Add(new MenuEntry("Broken-Out Section", () => { SetTool(DrawingTool.BrokenOut); _toolView = id; }, "drawing_broken_out"));
                entries.Add(new MenuEntry("Detail View", () => { SetTool(DrawingTool.DetailView); _toolView = id; }, "drawing_detail"));
                entries.Add(new MenuEntry("Overall Dimensions", () => Wb.Call("drawing.auto_dimension", new() { ["view"] = id }), "dimension"));
                if (_layout != null && _layout.Views.TryGetValue(id, out var bendView) && bendView.Geometry is { BendLines.Count: > 0 })
                    entries.Add(new MenuEntry("Fold Dimensions", () => SetTool(DrawingTool.FoldDimension), "dimension"));
                if (Data.FindView(id) is { } front && front.View.Kind == DrawingViewKind.Base)
                {
                    entries.Add(new MenuEntry("Pick the Front Face", () => { SetTool(DrawingTool.PickFront); _toolView = id; }, "select"));
                    entries.Add(new MenuEntry("Turn Left 90°", () => Wb.Call("drawing.edit_view", new() { ["view"] = id, ["turn"] = "+90" })));
                    entries.Add(new MenuEntry("Turn Right 90°", () => Wb.Call("drawing.edit_view", new() { ["view"] = id, ["turn"] = "-90" })));
                }
                if (Data.FindView(id) is { } fv)
                    entries.Add(new MenuEntry(fv.View.HiddenLines ? "Hide Hidden Lines" : "Show Hidden Lines", () => Wb.Call("drawing.edit_view", new() { ["view"] = id, ["hidden_lines"] = !fv.View.HiddenLines }), "eye"));
                entries.Add(MenuEntry.Separator);
            }
            if (item.StartsWith("dim:", StringComparison.Ordinal) && Data.FindDimension(item[4..]) is { } fdm)
            {
                var did = fdm.Dim.Id;
                bool basic = fdm.Dim.Tolerance == ToleranceKind.Basic;
                entries.Add(new MenuEntry(basic ? "Not Basic" : "Basic Dimension", () => Wb.Call("drawing.edit_dimension", new() { ["dimension"] = did, ["tolerance"] = basic ? "None" : "Basic" }), "dimension"));
                entries.Add(new MenuEntry("Feature Control Frame", () => { var id2 = PlaceFrame(new() { ["dimension"] = did }); if (id2 != null) Select(new[] { id2 }); }, "drawing_fcf"));
                entries.Add(new MenuEntry("Datum Feature", () => { var id2 = Call("drawing.datum", new() { ["dimension"] = did }); if (id2 != null) Select(new[] { id2 }); }, "drawing_datum"));
                entries.Add(MenuEntry.Separator);
            }
            entries.Add(new MenuEntry("Delete", DeleteSelection, "delete", "Del"));
        }
        else
        {
            entries.Add(new MenuEntry("Base View", () => SetTool(DrawingTool.BaseView), "drawing_base"));
            entries.Add(new MenuEntry("Note", () => SetTool(DrawingTool.Note), "drawing_note"));
            entries.Add(new MenuEntry("Feature Control Frame", () => SetTool(DrawingTool.FeatureControl), "drawing_fcf"));
            entries.Add(new MenuEntry("Datum Feature", () => SetTool(DrawingTool.Datum), "drawing_datum"));
            entries.Add(MenuEntry.Separator);
            entries.Add(new MenuEntry("Fit Sheet", Fit, "fit", "Home"));
            entries.Add(new MenuEntry("Export PDF...", () => Wb.Call("drawing.export_pdf", invoke: true), "drawing_pdf"));
            entries.Add(new MenuEntry("Export DXF...", () => Wb.Call("drawing.export_dxf", invoke: true), "dxf_export"));
        }
        Ui.OpenMenu("drawctx", Ui.In.Mouse, entries, 190);
        Wb.RequestRedraw();
    }

    // ------------------------------------------------------------------ tools

    /// <summary>Snap radius: 8 screen pixels, in paper mm at the current zoom.</summary>
    private double SnapMm => 8 / _z;

    /// <summary>Snap target near <paramref name="p"/>: vertices and centres first, then circles, then lines.</summary>
    private SnapHit? SnapAt(Vec2d p, PlacedView pv, bool points = true, bool circles = true, bool lines = true)
    {
        if (points && DrawingSnap.Points(pv, p, SnapMm).FirstOrDefault() is { } h) return h;
        if (circles && DrawingSnap.Circle(pv, p, SnapMm * 0.75) is { } c) return c;
        if (lines && DrawingSnap.Line(pv, p, SnapMm * 0.75) is { } l) return l;
        return null;
    }

    private PlacedView? ToolView => _toolView != null && _layout != null && _layout.Views.TryGetValue(_toolView, out var v) ? v : null;

    /// <summary>
    /// Mouse input of the active tool, called every frame with the mouse in paper mm. Each tool is a small state
    /// machine whose state is the number of points in <c>_clicks</c>: the hint tells the user what the next click
    /// means, and the last click calls the operator and ends the tool (projected views, dimensions, hole callouts and
    /// GD&amp;T stay in their tool for the next one).
    /// </summary>
    /// <summary>
    /// A base view's front: the side of the part it shows (the six sides, the two isometric corners and the design's named
    /// views), its quarter turns, and a face picked in it. Every change goes through drawing.edit_view, which carries the
    /// views projected from it along and keeps its dimensions measuring what they measured.
    /// </summary>
    private void FrontRows(Layout l, DrawingView v)
    {
        var values = DrawingView.Sides.Concat(new[] { "iso", "iso-left" }).Concat(Wb.Session.Doc.Views.Select(n => "view:" + n.Name)).ToList();
        var labels = values.Select(o => o.StartsWith("view:", StringComparison.Ordinal) ? o[5..] + " (named view)" : o == "iso-left" ? "Isometric (Left)" : o == "iso" ? "Isometric" : char.ToUpperInvariant(o[0]) + o[1..]).ToList();
        int cur = values.FindIndex(o => string.Equals(o, v.Orientation, StringComparison.OrdinalIgnoreCase));
        if (cur < 0) { values.Add(v.Orientation); labels.Add("A face picked"); cur = values.Count - 1; }
        var (_, w1) = l.PropRow("Side Shown");
        var si = Ui.Dropdown(w1, "frontside:" + v.Id, cur, labels);
        if (si >= 0 && si != cur) Wb.Call("drawing.edit_view", new() { ["view"] = v.Id, ["orientation"] = values[si] });
        var (_, w2) = l.PropRow("Turn");
        float bw = Math.Min(30f, w2.W / 3);
        Ui.Label(new Rect(w2.X, w2.Y, w2.W - 2 * bw - 4, w2.H), $"{v.Turn}°");
        if (Ui.Button(new Rect(w2.Right - 2 * bw - 2, w2.Y, bw, w2.H), "↺", null, ButtonStyle.Flat, tooltip: "Turn the view 90° anticlockwise", idOverride: "turnl:" + v.Id))
            Wb.Call("drawing.edit_view", new() { ["view"] = v.Id, ["turn"] = "+90" });
        if (Ui.Button(new Rect(w2.Right - bw, w2.Y, bw, w2.H), "↻", null, ButtonStyle.Flat, tooltip: "Turn the view 90° clockwise", idOverride: "turnr:" + v.Id))
            Wb.Call("drawing.edit_view", new() { ["view"] = v.Id, ["turn"] = "-90" });
        var (_, w3) = l.PropRow("Front Face");
        if (Ui.Button(w3, "Pick a Face", "select", ButtonStyle.Normal, tooltip: "Click a flat face of the part in this view: the view then looks straight at it", idOverride: "pickfront:" + v.Id))
        { SetTool(DrawingTool.PickFront); _toolView = v.Id; }
    }

    private void ToolInput(bool over, Vec2d p)
    {
        var inp = Ui.In;
        bool click = over && inp.Pressed[0];
        if (click) inp.MouseConsumed = true;
        if (over) Wb.Platform.SetCursor(UiCursor.Crosshair);
        var sheet = Sheet!;
        switch (Tool)
        {
            case DrawingTool.BaseView:
                Wb.Hint = $"Click on the sheet to place the {BaseOrientation} view (orientation and scale in the panel) · Esc ends";
                if (click)
                {
                    Wb.Call("drawing.base_view", new() { ["sheet"] = sheet.Id, ["orientation"] = BaseOrientation, ["position"] = p, ["scale"] = BaseScale });
                    var v = sheet.Views.LastOrDefault();
                    // Like Fusion: continue with projected views of the new base view.
                    SetTool(DrawingTool.ProjectedView);
                    _toolView = v?.Id;
                }
                break;
            case DrawingTool.FoldDimension:
                {
                    // Click an edge of a flat blank: every fold line along it is dimensioned from it. The tool stays on
                    // for the edge of the folds the other way.
                    Wb.Hint = "Click the edge of the flat blank to measure the folds from (the edge set against the back gauge) · Esc ends";
                    if (!click) break;
                    var under = ViewUnder(p);
                    if (under == null) break;
                    Wb.Call("drawing.fold_dimensions", new() { ["view"] = under.View.Id, ["edge_at"] = p });
                    break;
                }
            case DrawingTool.PickFront:
                {
                    // A click on a flat face of the part in the base view makes that face the front.
                    var target = ToolView;
                    Wb.Hint = target == null ? "Click the base view whose front to pick" : $"Click a flat face of the part in {target.View.Name}: the view then looks straight at it · Esc ends";
                    if (!click) break;
                    if (target == null) { _toolView = ViewUnder(p)?.View.Id; break; }
                    if (Wb.Call("drawing.edit_view", new() { ["view"] = target.View.Id, ["front_face"] = p })) SetTool(DrawingTool.Select);
                    break;
                }
            case DrawingTool.ProjectedView:
                {
                    var parent = ToolView;
                    Wb.Hint = parent == null ? "Click the view to project from" : $"Click to place projected views of {parent.View.Name} (diagonal = isometric) · Esc ends";
                    if (!click) break;
                    if (parent == null) { _toolView = ViewUnder(p)?.View.Id; break; }
                    // A click on the parent itself does nothing; the operator works out the projection direction from
                    // where the click is relative to the parent.
                    if (ViewUnder(p)?.View.Id == parent.View.Id) break;
                    Wb.Call("drawing.projected_view", new() { ["parent"] = parent.View.Id, ["position"] = p });
                    break;
                }
            case DrawingTool.SectionView:
                {
                    var parent = ToolView;
                    if (parent == null) { Wb.Hint = "Click the view to cut"; if (click) _toolView = ViewUnder(p)?.View.Id; break; }
                    var q = _clicks.Count == 1 ? Straighten(_clicks[0].P, p) : p;
                    Wb.Hint = _clicks.Count switch
                    {
                        0 => "Click the start of the cutting line (through a hole centre or vertex snaps)",
                        1 => "Click the end of the cutting line (snaps horizontal/vertical)",
                        _ => "Click where the section view goes (its side sets the direction of sight)",
                    };
                    if (_clicks.Count < 2 && over) _snap = DrawingSnap.Points(parent, p, SnapMm).FirstOrDefault();
                    if (!click) break;
                    if (_clicks.Count == 0) _clicks.Add((_snap?.Sheet ?? p, _snap));
                    else if (_clicks.Count == 1) _clicks.Add((q, null));
                    else
                    {
                        Wb.Call("drawing.section_view", new() { ["parent"] = parent.View.Id, ["start"] = _clicks[0].P, ["end"] = _clicks[1].P, ["position"] = p });
                        CancelTool();
                    }
                    break;
                }
            case DrawingTool.DetailView:
                {
                    var parent = ToolView;
                    if (parent == null) { Wb.Hint = "Click the view to magnify"; if (click) _toolView = ViewUnder(p)?.View.Id; break; }
                    Wb.Hint = _clicks.Count switch { 0 => "Click the centre of the detail", 1 => "Click to set the radius", _ => "Click where the detail view goes" };
                    if (!click) break;
                    if (_clicks.Count < 2) _clicks.Add((p, null));
                    else
                    {
                        Wb.Call("drawing.detail_view", new() { ["parent"] = parent.View.Id, ["center"] = _clicks[0].P, ["radius"] = Math.Max(1, Vec2d.Distance(_clicks[0].P, _clicks[1].P)), ["position"] = p });
                        CancelTool();
                    }
                    break;
                }
            case DrawingTool.OffsetSection:
                {
                    var parent = ToolView;
                    if (parent == null) { Wb.Hint = "Offset section: click the view to cut"; if (click) _toolView = ViewUnder(p)?.View.Id; break; }
                    bool inside = parent.SheetBounds.Contains(p, 2);
                    Wb.Hint = _clicks.Count < 2
                        ? "Click the features the cut passes through (hole centres and vertices snap)"
                        : "Click more features, or click outside the view where the section goes (its side sets the direction of sight) · Enter places it below/right";
                    if (over && inside) _snap = DrawingSnap.Points(parent, p, SnapMm).FirstOrDefault(); else _snap = null;
                    if (!click) break;
                    if (inside) _clicks.Add((_snap?.Sheet ?? p, _snap));
                    else if (_clicks.Count >= 2) { PlaceOffsetSection(parent, p); CancelTool(); }
                    break;
                }
            case DrawingTool.HalfSection:
                {
                    var parent = ToolView;
                    if (parent == null) { Wb.Hint = "Half section: click the view to cut"; if (click) _toolView = ViewUnder(p)?.View.Id; break; }
                    var q = _clicks.Count == 1 ? Straighten(_clicks[0].P, p) : p;
                    Wb.Hint = _clicks.Count switch
                    {
                        0 => "Click the axis where the cut turns (a hole or boss centre snaps)",
                        1 => "Click the outer end of the half to cut (snaps horizontal/vertical)",
                        _ => "Click where the half section goes (its side sets the direction of sight)",
                    };
                    if (_clicks.Count < 1 && over) _snap = DrawingSnap.Points(parent, p, SnapMm).FirstOrDefault();
                    else _snap = null;
                    if (!click) break;
                    if (_clicks.Count == 0) _clicks.Add((_snap?.Sheet ?? p, _snap));
                    else if (_clicks.Count == 1) _clicks.Add((q, null));
                    else
                    {
                        Wb.Call("drawing.section_view", new() { ["parent"] = parent.View.Id, ["type"] = "Half", ["start"] = _clicks[0].P, ["end"] = _clicks[1].P, ["position"] = p });
                        CancelTool();
                    }
                    break;
                }
            case DrawingTool.BrokenOut:
                {
                    var parent = ToolView;
                    if (parent == null)
                    {
                        Wb.Hint = "Broken-out section: click a base or projected view";
                        if (click && ViewUnder(p) is { } pv0 && pv0.View.Kind is DrawingViewKind.Base or DrawingViewKind.Projected) _toolView = pv0.View.Id;
                        break;
                    }
                    bool closing = _clicks.Count >= 3 && Vec2d.Distance(p, _clicks[0].P) < SnapMm;
                    Wb.Hint = _clicks.Count < 3 ? "Click points of the boundary around the area to break out" : "Click more points · click the first point or press Enter to close (depth: half way, then set it in the panel)";
                    if (!click) break;
                    if (closing) FinishPointTool();
                    else _clicks.Add((p, null));
                    break;
                }
            case DrawingTool.FeatureControl: GdtInput(over, click, p, frame: true); break;
            case DrawingTool.Datum: GdtInput(over, click, p, frame: false); break;
            case DrawingTool.Dimension: DimensionInput(over, click, p); break;
            case DrawingTool.HoleCallout:
                {
                    var pv = ToolView ?? ViewUnder(p);
                    if (_clicks.Count == 0)
                    {
                        Wb.Hint = "Click a hole (a circle seen along its axis)";
                        _snap = pv != null && over ? DrawingSnap.Circle(pv, p, SnapMm) : null;
                        if (click && _snap != null && pv != null) { _clicks.Add((p, _snap)); _toolView = pv.View.Id; }
                    }
                    else
                    {
                        Wb.Hint = "Click to place the callout";
                        if (click && ToolView is { } v && _clicks[0].Hit is { } hit && RefResolver.TryCircle(v, hit.Ref, out var circle))
                        {
                            // Leader from the hole centre towards the click: its angle (degrees) and how far the text
                            // sits beyond the hole's edge (paper mm, at least 2; the radius is scaled by the view scale).
                            var c = v.ToSheet(circle.Center); var w = p - c;
                            Wb.Call("drawing.hole_callout", new() { ["view"] = v.View.Id, ["point"] = _clicks[0].P, ["leader_angle"] = MathX.Deg(w.Angle), ["offset"] = Math.Max(2, w.Length - circle.Radius * v.Scale) });
                            CancelTool(); Tool = DrawingTool.HoleCallout;
                        }
                    }
                    break;
                }
            case DrawingTool.Note:
                {
                    if (_noteAt != null) { Wb.Hint = "Type the note · Enter places it · Esc cancels"; break; }
                    var pv = ViewUnder(p);
                    _snap = pv != null && over && _noteLeader == null ? SnapAt(p, pv, circles: false) : null;
                    Wb.Hint = _noteLeader == null ? "Click a point for the leader arrow (or empty paper for a note without leader)" : "Click where the note text goes";
                    if (!click) break;
                    if (_noteLeader == null && _snap != null) _noteLeader = _snap.Sheet;
                    else { _noteAt = p; _noteText = ""; Ui.FocusText("drawnote", ""); }
                    break;
                }
        }
        Wb.RequestRedraw();
    }

    /// <summary>Enter or a click on the first point: closes the broken-out boundary, or places the offset section.</summary>
    private void FinishPointTool()
    {
        var parent = ToolView;
        if (parent == null) return;
        if (Tool == DrawingTool.BrokenOut && _clicks.Count >= 3)
        {
            var id = Call("drawing.broken_out_section", new() { ["view"] = parent.View.Id, ["boundary"] = _clicks.Select(c => c.P).ToList() });
            CancelTool();
            if (id != null) Select(new[] { "view:" + parent.View.Id });
        }
        else if (Tool == DrawingTool.OffsetSection && _clicks.Count >= 2)
        {
            var b = parent.SheetBounds;
            PlaceOffsetSection(parent, new Vec2d(b.Max.X + 60, b.Center.Y));
            CancelTool();
        }
    }

    /// <summary>Offset section through the clicked points; the side of <paramref name="at"/> picks where the view goes.</summary>
    private void PlaceOffsetSection(PlacedView parent, Vec2d at)
    {
        var pts = _clicks.Select(c => c.P).ToList();
        var box = Box2d.Empty; foreach (var q in pts) box.Add(q);
        bool horizontal = box.Max.X - box.Min.X >= box.Max.Y - box.Min.Y;
        var c = parent.SheetBounds.IsEmpty ? parent.Position : parent.SheetBounds.Center;
        string side = horizontal ? (at.Y >= c.Y ? "top" : "bottom") : (at.X >= c.X ? "right" : "left");
        Wb.Call("drawing.section_view", new() { ["parent"] = parent.View.Id, ["type"] = "Offset", ["points"] = pts, ["orientation"] = horizontal ? "horizontal" : "vertical", ["side"] = side, ["position"] = at });
    }

    /// <summary>Runs an operator and returns the id it created (null when it failed).</summary>
    /// <remarks>
    /// Operators do not return what they made, so this watches the drawing's id counter: if it moved, the new item is
    /// the frame, datum or broken-out section whose id ends in the number NextId − 1. Only those kinds are searched.
    /// </remarks>
    private string? Call(string op, Dictionary<string, object?> args)
    {
        int before = Data.NextId;
        Wb.Call(op, args);
        if (Data.NextId == before) return null;
        var n = (Data.NextId - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        static string Num(string x) => new(x.SkipWhile(c => !char.IsDigit(c)).ToArray());
        return Data.Sheets.SelectMany(sh => sh.FeatureControls.Select(f => f.Id).Concat(sh.Datums.Select(d => d.Id)).Concat(sh.Views.SelectMany(v => v.BreakOuts.Select(b => b.Id))))
            .FirstOrDefault(x => Num(x) == n);
    }

    /// <summary>A feature control frame from the tool's settings, attached as <paramref name="args"/> say.</summary>
    private string? PlaceFrame(Dictionary<string, object?> args)
    {
        var f = _fcfTemplate;
        // The template's settings become the operator's text arguments: material condition "MMC"/"LMC"/"" and the
        // datum list as "A, B(M), C" (a datum's modifier as its first letter in brackets).
        static string M(MaterialCondition m) => m switch { MaterialCondition.MMC => "MMC", MaterialCondition.LMC => "LMC", _ => "" };
        static string D(IEnumerable<(string Letter, MaterialCondition Modifier)> ds) => string.Join(", ", ds.Select(x => x.Modifier == MaterialCondition.None ? x.Letter : $"{x.Letter}({M(x.Modifier)[0]})"));
        bool datums = GdtGlyphs.TakesDatums(f.Characteristic);
        args["characteristic"] = f.Characteristic.ToString();
        args["tolerance"] = f.Tolerance;
        args["diameter"] = f.Diameter;
        args["modifier"] = M(f.Modifier);
        args["datums"] = datums ? D(f.DatumsOf(1)) : "";
        args["projected"] = f.ProjectedHeight;
        args["free_state"] = f.FreeState;
        args["tangent_plane"] = f.TangentPlane;
        args["rows"] = f.Rows.ToString();
        // Two-row frames: a composite frame repeats the characteristic in its second row, a two-segment frame has its own.
        if (f.Rows != FcfRows.Single)
        {
            args["characteristic2"] = (f.Rows == FcfRows.TwoSegment ? f.Characteristic2 : f.Characteristic).ToString();
            args["tolerance2"] = f.Tolerance2; args["diameter2"] = f.Diameter2; args["modifier2"] = M(f.Modifier2);
            args["datums2"] = D(f.DatumsOf(2));
        }
        if (f.Above.Length > 0) args["above"] = f.Above;
        if (f.Below.Length > 0) args["below"] = f.Below;
        return Call("drawing.feature_control_frame", args);
    }

    /// <summary>
    /// Feature control frame / datum tool: the first click attaches (a dimension: placed at once under it; an edge or hole:
    /// the leader target; empty paper: a free frame), the second places the frame or letter box.
    /// </summary>
    private void GdtInput(bool over, bool click, Vec2d p, bool frame)
    {
        string what = frame ? "feature control frame" : "datum symbol";
        if (_clicks.Count == 0)
        {
            var dimItem = ItemAt(p);
            var pv = ViewUnder(p);
            _snap = pv != null && over && dimItem?.StartsWith("dim:", StringComparison.Ordinal) != true ? (frame ? SnapAt(p, pv) : SnapAt(p, pv, points: false, circles: false)) : null;
            Wb.Hint = frame ? "Click a dimension (frame under it), an edge or hole (leader), or empty paper (free frame) · settings in the panel"
                            : "Click the datum feature: an edge or silhouette, or a feature-of-size dimension";
            if (!click) return;
            if (dimItem != null && dimItem.StartsWith("dim:", StringComparison.Ordinal))
            {
                var args = new Dictionary<string, object?> { ["dimension"] = dimItem[4..] };
                if (!frame && _datumLetter.Trim().Length > 0) args["letter"] = _datumLetter.Trim();
                var id = frame ? PlaceFrame(args) : Call("drawing.datum", args);
                var keep = Tool; CancelTool(); Tool = keep;
                if (id != null) { _selection.Clear(); _selection.Add((frame ? "gdt:" : "datum:") + id); }
                return;
            }
            if (_snap != null && pv != null) { _toolView = pv.View.Id; _clicks.Add((OnTarget(pv, _snap, p), _snap)); return; }
            if (frame && pv == null)
            {
                var id = PlaceFrame(new() { ["sheet"] = Sheet!.Id, ["position"] = p });
                var keep = Tool; CancelTool(); Tool = keep;
                if (id != null) { _selection.Clear(); _selection.Add("gdt:" + id); }
            }
            return;
        }
        Wb.Hint = $"Click where the {what} goes";
        if (!click || ToolView is not { } view) return;
        var a = new Dictionary<string, object?> { ["view"] = view.View.Id, ["point"] = _clicks[0].P, ["position"] = p };
        string? made;
        if (frame) made = PlaceFrame(a);
        else
        {
            if (_datumLetter.Trim().Length > 0) a["letter"] = _datumLetter.Trim();
            made = Call("drawing.datum", a);
        }
        var k = Tool; CancelTool(); Tool = k;
        if (made != null) { _selection.Clear(); _selection.Add((frame ? "gdt:" : "datum:") + made); }
    }

    /// <summary>
    /// The clicked spot moved onto what it snapped to (the click projected onto an edge, onto a circle toward the click,
    /// or the vertex), so the operator's own 3 mm snap finds the same geometry at any zoom.
    /// </summary>
    private static Vec2d OnTarget(PlacedView pv, SnapHit hit, Vec2d p)
    {
        if (hit.Kind is "edge" or "silhouette" && RefResolver.TryLine(pv, hit.Ref, out var a2, out var b2))
        {
            // Closest point of the segment: parameter t = (p − a)·ab / |ab|², clamped to the segment's ends.
            var a = pv.ToSheet(a2); var b = pv.ToSheet(b2); var ab = b - a;
            double l2 = Vec2d.Dot(ab, ab);
            return l2 > 1e-12 ? a + ab * MathX.Clamp(Vec2d.Dot(p - a, ab) / l2, 0, 1) : a;
        }
        if (hit.Kind is "circle" or "arc" && RefResolver.TryCircle(pv, hit.Ref, out var c))
        {
            // The circle's radius is in model mm; times the view scale it is paper mm.
            var cs = pv.ToSheet(c.Center); var d = p - cs;
            return d.Length > 1e-9 ? cs + d.Normalized() * (c.Radius * pv.Scale) : cs + new Vec2d(c.Radius * pv.Scale, 0);
        }
        return hit.Sheet;
    }

    /// <summary>Snaps the second point of a line to horizontal/vertical when within 6°.</summary>
    private static Vec2d Straighten(Vec2d a, Vec2d b)
    {
        var d = b - a;
        if (Math.Abs(d.Y) < Math.Abs(d.X) * Math.Tan(MathX.Rad(6))) return new Vec2d(b.X, a.Y);
        if (Math.Abs(d.X) < Math.Abs(d.Y) * Math.Tan(MathX.Rad(6))) return new Vec2d(a.X, b.Y);
        return b;
    }

    /// <summary>Smart dimension: a point and a point (linear), a circle (diameter/radius), an edge (its length), two edges (angle).</summary>
    private void DimensionInput(bool over, bool click, Vec2d p)
    {
        var pv = ToolView ?? ViewUnder(p);
        if (pv == null || pv.Geometry == null)
        {
            Wb.Hint = "Dimension: pick vertices, circles or edges in a view";
            if (click) CancelTool();
            return;
        }
        _snap = over ? SnapAt(p, pv) : null;
        var first = _clicks.Count > 0 ? _clicks[0].Hit : null;
        var second = _clicks.Count > 1 ? _clicks[1].Hit : null;
        Wb.Hint = _clicks.Count switch
        {
            0 => "Dimension: click a vertex, hole centre, circle or edge",
            1 when first!.Kind is "circle" or "arc" => "Click to place the " + (first.Kind == "arc" ? "radius" : "diameter"),
            1 when first!.Kind is "edge" or "silhouette" => "Click another edge for an angle, or empty space to place the length",
            1 => "Click the second vertex or centre",
            _ => "Click to place (above/below: horizontal · left/right: vertical · between: aligned)",
        };
        if (!click) return;
        if (_clicks.Count == 0)
        {
            if (_snap == null) return;
            _toolView = pv.View.Id;
            _clicks.Add((_snap.Sheet, _snap));
            return;
        }
        var view = ToolView!;
        var args = new Dictionary<string, object?> { ["view"] = view.View.Id, ["snap"] = Math.Max(0.5, SnapMm), ["text_position"] = p };
        if (first!.Kind is "circle" or "arc")
        {
            args["kind"] = first.Kind == "arc" ? "radius" : "diameter";
            args["points"] = new List<Vec2d> { _clicks[0].P };
            Commit(args); return;
        }
        if (first.Kind is "edge" or "silhouette")
        {
            if (_clicks.Count == 1 && _snap != null && _snap.Kind is "edge" or "silhouette" && _snap.Ref.Index != first.Ref.Index)
            {
                _clicks.Add((_snap.Sheet, _snap)); return;
            }
            if (second != null)
            {
                args["kind"] = "angle";
                args["points"] = new List<Vec2d> { _clicks[0].P, _clicks[1].P };
                Commit(args); return;
            }
            RefResolver.TryLine(view, first.Ref, out var a2, out var b2);
            var a = view.ToSheet(a2); var b = view.ToSheet(b2);
            args["kind"] = Math.Abs(a.Y - b.Y) < 1e-6 ? "horizontal" : Math.Abs(a.X - b.X) < 1e-6 ? "vertical" : "aligned";
            args["points"] = new List<Vec2d> { _clicks[0].P };
            args["snap"] = Math.Max(0.5, SnapMm * 0.75);
            Commit(args); return;
        }
        // Point to point.
        if (_clicks.Count == 1)
        {
            if (_snap == null || _snap.Kind is not ("vertex" or "center")) return;
            _clicks.Add((_snap.Sheet, _snap)); return;
        }
        var p1 = _clicks[0].P; var p2 = _clicks[1].P;
        args["kind"] = LinearKind(p1, p2, p);
        args["points"] = new List<Vec2d> { p1, p2 };
        args["snap"] = 0.05;
        Commit(args);
    }

    /// <summary>
    /// Orientation of a point-to-point dimension from where the mouse places it: horizontal or vertical when the two
    /// points line up, else horizontal when the mouse is above or below both points, vertical when it is left or
    /// right of both, aligned (along the line between them) in between.
    /// </summary>
    private static string LinearKind(Vec2d p1, Vec2d p2, Vec2d m)
    {
        double minY = Math.Min(p1.Y, p2.Y), maxY = Math.Max(p1.Y, p2.Y), minX = Math.Min(p1.X, p2.X), maxX = Math.Max(p1.X, p2.X);
        if (Math.Abs(p1.Y - p2.Y) < 1e-6) return "horizontal";
        if (Math.Abs(p1.X - p2.X) < 1e-6) return "vertical";
        if (m.Y > maxY || m.Y < minY) return "horizontal";
        if (m.X > maxX || m.X < minX) return "vertical";
        return "aligned";
    }

    private void Commit(Dictionary<string, object?> args)
    {
        Wb.Call("drawing.dimension", args);
        var keep = Tool;
        CancelTool();
        Tool = keep; // stay in the tool for the next dimension
    }

    /// <summary>Snap markers, rubber bands and previews of the active tool.</summary>
    private void DrawToolOverlay()
    {
        var mouse = M(Ui.In.Mouse);
        var acc = T.Accent;
        if (ToolView is { } tv && !tv.SheetBounds.IsEmpty)
        {
            var b = tv.SheetBounds;
            var r = Rect.FromLTRB(S(new Vec2d(b.Min.X, b.Max.Y)).X - 4, S(new Vec2d(b.Min.X, b.Max.Y)).Y - 4, S(new Vec2d(b.Max.X, b.Min.Y)).X + 4, S(new Vec2d(b.Max.X, b.Min.Y)).Y + 4);
            P.StrokeRoundRect(r, 3, 1, acc.WithAlpha(120));
        }
        if (_snap is { } s)
        {
            var c = S(s.Sheet);
            if (s.Kind is "vertex" or "center") { P.StrokeCircle(c, 5, 1.5f, acc); if (s.Kind == "center") { P.Line(c - new Vec2f(4, 0), c + new Vec2f(4, 0), 1, acc); P.Line(c - new Vec2f(0, 4), c + new Vec2f(0, 4), 1, acc); } }
            else P.FillCircle(S(mouse), 3, acc);
            P.Text(s.Kind, c.X + 8, c.Y + 6, acc, FontSize.Small);
        }
        foreach (var (pt, _) in _clicks) P.FillCircle(S(pt), 3.5f, acc);
        // The full boundary of a selected view's broken-out sections (the sheet shows it only where it breaks material).
        foreach (var sel in _selection.Where(x => x.StartsWith("view:", StringComparison.Ordinal)))
            if (Data.FindView(sel[5..]) is { } sv && _layout != null && _layout.Views.TryGetValue(sv.View.Id, out var spv))
                foreach (var b in sv.View.BreakOuts)
                {
                    var poly = b.Polygon().Select(spv.ToSheet).ToList();
                    for (int i = 0; i < poly.Count; i++) P.Line(S(poly[i]), S(poly[(i + 1) % poly.Count]), 1, acc.WithAlpha(150));
                }
        switch (Tool)
        {
            case DrawingTool.SectionView when _clicks.Count >= 1:
                {
                    var a = _clicks[0].P; var b = _clicks.Count > 1 ? _clicks[1].P : Straighten(a, mouse);
                    P.Line(S(a), S(b), 2, acc);
                    break;
                }
            case DrawingTool.OffsetSection when _clicks.Count >= 1 && ToolView is { } op:
                {
                    var pts = _clicks.Select(c => op.FromSheet(c.P)).ToList();
                    if (op.SheetBounds.Contains(mouse, 2)) pts.Add(op.FromSheet(_snap?.Sheet ?? mouse));
                    if (pts.Count >= 2)
                    {
                        var box = Box2d.Empty; foreach (var q in pts) box.Add(q);
                        var e = box.Max.X - box.Min.X >= box.Max.Y - box.Min.Y ? new Vec2d(1, 0) : new Vec2d(0, 1);
                        var path = SectionCuts.OffsetPath(pts, e).Select(op.ToSheet).ToList();
                        for (int i = 1; i < path.Count; i++) P.Line(S(path[i - 1]), S(path[i]), 2, acc);
                    }
                    break;
                }
            case DrawingTool.HalfSection when _clicks.Count >= 1:
                {
                    var a = _clicks[0].P; var b = _clicks.Count > 1 ? _clicks[1].P : Straighten(a, mouse);
                    P.Line(S(a), S(b), 2, acc);
                    if (_clicks.Count > 1 && Vec2d.Distance(a, b) > 1e-6)
                    {
                        // The leg along the line of sight goes to the side the view will be placed on.
                        var n = (b - a).Normalized().Perp();
                        if (Vec2d.Dot(n, mouse - a) < 0) n = -n;
                        P.Line(S(a), S(a + n * 15), 2, acc.WithAlpha(150));
                    }
                    break;
                }
            case DrawingTool.BrokenOut when _clicks.Count >= 1:
                {
                    var pts = _clicks.Select(c => c.P).Append(mouse).ToList();
                    var poly = pts.Count >= 3 ? new DrawingBreakOut { Boundary = pts }.Polygon() : pts;
                    for (int i = 1; i <= poly.Count; i++) if (i < poly.Count || pts.Count >= 3) P.Line(S(poly[i - 1]), S(poly[i % poly.Count]), 1.5f, acc);
                    if (_clicks.Count >= 3 && Vec2d.Distance(mouse, _clicks[0].P) < SnapMm) P.StrokeCircle(S(_clicks[0].P), 7, 1.5f, acc);
                    break;
                }
            case DrawingTool.FeatureControl or DrawingTool.Datum when _clicks.Count >= 1:
                P.Line(S(_clicks[0].P), S(mouse), 1, acc);
                break;
            case DrawingTool.DetailView when _clicks.Count >= 1:
                {
                    var c = _clicks[0].P; double r = _clicks.Count > 1 ? Vec2d.Distance(c, _clicks[1].P) : Vec2d.Distance(c, mouse);
                    P.StrokeCircle(S(c), (float)(r * _z), 1.5f, acc);
                    break;
                }
            case DrawingTool.ProjectedView when ToolView is { } parent && !parent.SheetBounds.IsEmpty:
                {
                    // Which view a click here would make. Third-angle projection (ASME) puts the right view on the
                    // right; first-angle (ISO) puts it on the left, so the names swap. Diagonals give an isometric.
                    var d = DrawingOpsUtilSnap8(mouse - parent.Position);
                    string label = d.X != 0 && d.Y != 0 ? "Isometric" : d.X > 0 ? "Right" : d.X < 0 ? "Left" : d.Y > 0 ? "Top" : "Bottom";
                    if (Data.Settings.Projection == ProjectionAngle.First && !(d.X != 0 && d.Y != 0)) label = label switch { "Right" => "Left", "Left" => "Right", "Top" => "Bottom", _ => "Top" };
                    P.Line(S(parent.Position), S(mouse), 1, acc.WithAlpha(140));
                    P.Text(label, S(mouse).X + 10, S(mouse).Y + 10, acc, FontSize.Normal);
                    break;
                }
            case DrawingTool.Dimension when _clicks.Count >= 1 && ToolView is { } dv:
                DrawDimensionPreview(dv, mouse);
                break;
            case DrawingTool.Note when _noteLeader is { } tip && _noteAt == null:
                P.Line(S(tip), S(mouse), 1, acc);
                break;
        }
        if (Tool == DrawingTool.Note && _noteAt is { } at)
        {
            if (_noteLeader is { } tip2) P.Line(S(tip2), S(at), 1, acc);
            var sp = S(at);
            var r = new Rect(sp.X, sp.Y - 2, 260, 26);
            Ui.Layer = 20;
            if (Ui.TextField(r, "drawnote", ref _noteText, "Note text (\\n = new line)", autoFocus: true))
            {
                if (_noteText.Trim().Length > 0)
                {
                    var args = new Dictionary<string, object?> { ["sheet"] = Sheet!.Id, ["text"] = _noteText.Replace("\\n", "\n"), ["position"] = at, ["height"] = Data.Settings.TextHeight };
                    if (_noteLeader is { } l) args["leader"] = l;
                    Wb.Call("drawing.note", args);
                }
                CancelTool();
            }
            if (Ui.TextEndKey == "Escape") CancelTool();
            Ui.Layer = 0;
        }
    }

    /// <summary>A direction rounded to the nearest of 8 compass directions, as a vector of −1/0/+1 components.</summary>
    private static Vec2d DrawingOpsUtilSnap8(Vec2d d)
    {
        double a = Math.Round(d.Angle / (Math.PI / 4)) * (Math.PI / 4);
        var v = Vec2d.FromAngle(a);
        return new Vec2d(Math.Abs(v.X) < 1e-9 ? 0 : Math.Sign(v.X), Math.Abs(v.Y) < 1e-9 ? 0 : Math.Sign(v.Y));
    }

    /// <summary>Draws the dimension being placed with the real dimension graphics, in the accent colour.</summary>
    private void DrawDimensionPreview(PlacedView pv, Vec2d mouse)
    {
        var first = _clicks[0].Hit; var second = _clicks.Count > 1 ? _clicks[1].Hit : null;
        if (first == null) return;
        var dim = new DrawingDimension { Id = "preview", ViewId = pv.View.Id };
        if (first.Kind is "circle" or "arc") { dim.Kind = first.Kind == "arc" ? DimensionKind.Radius : DimensionKind.Diameter; dim.Refs.Add(first.Ref); }
        else if (first.Kind is "edge" or "silhouette")
        {
            dim.Refs.Add(first.Ref);
            if (second != null) { dim.Kind = DimensionKind.Angle; dim.Refs.Add(second.Ref); }
            else
            {
                RefResolver.TryLine(pv, first.Ref, out var a2, out var b2);
                var a = pv.ToSheet(a2); var b = pv.ToSheet(b2);
                dim.Kind = Math.Abs(a.Y - b.Y) < 1e-6 ? DimensionKind.Horizontal : Math.Abs(a.X - b.X) < 1e-6 ? DimensionKind.Vertical : DimensionKind.Aligned;
            }
        }
        else
        {
            if (second == null) { P.Line(S(_clicks[0].P), S(mouse), 1, T.Accent); return; }
            dim.Refs.Add(first.Ref); dim.Refs.Add(second.Ref);
            dim.Kind = LinearKind(_clicks[0].P, _clicks[1].P, mouse) switch { "horizontal" => DimensionKind.Horizontal, "vertical" => DimensionKind.Vertical, _ => DimensionKind.Aligned };
        }
        DimensionPlacement.MoveTo(pv, dim, mouse);
        var g = new SheetGraphics();
        try { SheetComposer.DrawDimension(g, Data, pv, dim, Array.Empty<HoleCalloutRecord>(), "preview"); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return; }
        Paint(g, T.Accent);
    }

    // ------------------------------------------------------------------ chrome inside the canvas

    private void DrawTabs(Rect r)
    {
        P.FillRect(r, T.PanelHeader);
        P.FillRect(r.TakeTop(1), T.PanelBorder);
        float x = r.X + 6;
        foreach (var s in Data.Sheets.ToList())
        {
            var label = $"{s.Name}  ·  {(s.IsAnsi ? "ANSI " + s.SizeLetter : s.SizeLetter)}";
            var w = P.MeasureText(label).X + 18;
            var br = new Rect(x, r.Y + 3, w, r.H - 5);
            bool sel = s.Id == Sheet?.Id;
            if (Ui.Button(br, label, null, ButtonStyle.Tab, selected: sel, idOverride: "sheettab:" + s.Id)) { SheetId = s.Id; _selection.Clear(); CancelTool(); _fitRequested = true; }
            if (Ui.IsMouseOver(br) && Ui.In.Pressed[1])
            {
                var sid = s.Id;
                Ui.OpenMenu("sheetctx", Ui.In.Mouse, new[]
                {
                    new MenuEntry("Delete Sheet", () => Wb.Call("drawing.delete_sheet", new() { ["sheet"] = sid }), "delete"),
                    new MenuEntry("Landscape", () => Wb.Call("drawing.edit_sheet", new() { ["sheet"] = sid, ["orientation"] = "Landscape" })),
                    new MenuEntry("Portrait", () => Wb.Call("drawing.edit_sheet", new() { ["sheet"] = sid, ["orientation"] = "Portrait" })),
                }, 170);
                Ui.In.MouseConsumed = true;
            }
            x += w + 2;
        }
        if (Ui.Button(new Rect(x + 4, r.Y + 4, 24, r.H - 7), "", "plus", ButtonStyle.Flat, tooltip: "New sheet (same size as the current one)", idOverride: "sheettab:new"))
        {
            var cur = Sheet;
            Wb.Call("drawing.new_sheet", cur == null ? null : new() { ["size"] = cur.Size.ToString(), ["orientation"] = cur.Orientation.ToString() });
            SheetId = Data.Sheets.LastOrDefault()?.Id;
            _fitRequested = true;
        }
        var pr = new Rect(r.Right - 150, r.Y + 3, 92, r.H - 5);
        if (Ui.Button(pr, "Properties", "gear", ButtonStyle.Tab, selected: ShowSheetProperties, tooltip: "Sheet, title block and drafting standard (selected items always show theirs)", idOverride: "sheettab:props"))
            ShowSheetProperties = !ShowSheetProperties;
        // 100 % = paper at true size on a 96 dpi screen (96 / 25.4 logical px per mm).
        var zoom = $"{_z / (96 / 25.4) * 100:F0}%";
        P.TextIn(zoom, new Rect(r.Right - 52, r.Y, 46, r.H), T.TextDim, HAlign.Right, FontSize.Small);
    }

    private void DrawStatusOverlay(Rect area)
    {
        if (_layout == null) return;
        var msgs = new List<(string, Col)>();
        if (_layout.Computing) msgs.Add(("Updating views…", T.TextDim));
        foreach (var p in _layout.Problems.Take(3)) msgs.Add((p, T.Error));
        float y = area.Y + 8;
        foreach (var (m, c) in msgs) { P.TextIn(m, new Rect(area.X + 10, y, area.W - 320, 18), c, HAlign.Left, FontSize.Small); y += 18; }
        if (_layout.Computing) Wb.RequestRedraw();
    }

    /// <summary>Properties of the selection (or the sheet, title block and standard), floating at the right of the canvas.</summary>
    private void DrawPanel(Rect area)
    {
        var sheet = Sheet;
        if (sheet == null) return;
        if (_selection.Count != 1 && Tool is not (DrawingTool.BaseView or DrawingTool.FeatureControl or DrawingTool.Datum) && !ShowSheetProperties) return;
        float pw = 290;
        // Sized to last frame's content.
        var panel = new Rect(area.Right - pw - 10, area.Y + 10, pw, Math.Clamp(_panelContent + 18, 80, area.H - 20));
        // Deferred: drawn after the rest of the window (Ui.EndFrame), on layer 10, so it sits over the canvas and the
        // canvas under it does not react to its clicks. Changes made in it are committed as one "Edit Drawing" step.
        Ui.Defer(() =>
        {
            var prev = Ui.Layer; Ui.Layer = 10;
            Ui.Block(panel, 10);
            P.Shadow(panel, 6, 14, T.Shadow);
            P.FillRoundRect(panel, 6, T.FloatingPanel);
            P.StrokeRoundRect(panel, 6, 1, T.PanelBorder);
            var body = panel.Inset(10, 8);
            P.PushClip(panel.Inset(1));
            var off = Ui.BeginScroll(body, "drawprops");
            var l = new Layout(Ui, body, body.Y - off);
            bool changed = false;
            if (Tool == DrawingTool.BaseView)
            {
                l.Heading("BASE VIEW");
                var orients = new[] { "front", "back", "top", "bottom", "left", "right", "iso", "iso-left" };
                var (_, w1) = l.PropRow("Orientation");
                var oi = Ui.Dropdown(w1, "basedir", Array.IndexOf(orients, BaseOrientation), orients.Select(o => PropDrawer.RnaDisplay(char.ToUpperInvariant(o[0]) + o[1..])).ToList());
                if (oi >= 0) BaseOrientation = orients[oi];
                var scales = new[] { "auto", "2:1", "1:1", "1:2", "1:4", "1:5", "1:10" };
                var (_, w2) = l.PropRow("Scale");
                var si = Ui.Dropdown(w2, "basescale", Array.IndexOf(scales, BaseScale), scales);
                if (si >= 0) BaseScale = scales[si];
                l.Wrapped("Selected bodies are drawn; with nothing selected, every visible body.");
            }
            if (Tool == DrawingTool.FeatureControl)
            {
                l.Heading("FEATURE CONTROL FRAME");
                Wb.Props.DrawAll(l, _fcfTemplate, "fcftool");
                l.Wrapped(GdtGraphics.Describe(_fcfTemplate, Data.Settings, plain: true));
            }
            if (Tool == DrawingTool.Datum)
            {
                l.Heading("DATUM FEATURE");
                var (_, w3) = l.PropRow("Letter");
                Ui.TextField(w3, "datumletter", ref _datumLetter, Data.NextDatumLetter());
                l.Wrapped("Empty: the next free letter (I, O and Q are skipped).");
            }
            var sel = _selection.Count == 1 ? _selection.First() : null;
            if (sel != null && sel.StartsWith("view:", StringComparison.Ordinal) && Data.FindView(sel[5..]) is { } fv)
            {
                l.Heading("VIEW · " + fv.View.Name.ToUpperInvariant());
                if (fv.View.Kind == DrawingViewKind.Base) FrontRows(l, fv.View);
                changed |= Wb.Props.DrawAll(l, fv.View, "dv:" + fv.View.Id);
                if (_layout != null && _layout.Views.TryGetValue(fv.View.Id, out var pv) && pv.Geometry != null)
                    l.Wrapped($"{pv.Geometry.Hlr.Curves.Count} curves · hidden-line removal {pv.Geometry.Hlr.Milliseconds:F0} ms");
                foreach (var b in fv.View.BreakOuts.ToList())
                {
                    l.Heading("BROKEN-OUT SECTION");
                    changed |= Wb.Props.DrawAll(l, b, "db:" + b.Id);
                    var bid = b.Id;
                    if (Ui.Button(l.Row(24), "Remove Broken-Out Section", "delete", ButtonStyle.Flat, idOverride: "brkdel:" + bid))
                        Wb.Call("drawing.delete", new() { ["items"] = new List<string> { bid } });
                }
            }
            else if (sel != null && sel.StartsWith("gdt:", StringComparison.Ordinal) && Data.FindFeatureControl(sel[4..]) is { } ffc)
            {
                l.Heading("FEATURE CONTROL FRAME");
                l.Wrapped(GdtGraphics.Describe(ffc.Frame, Data.Settings, plain: true));
                changed |= Wb.Props.DrawAll(l, ffc.Frame, "dg:" + ffc.Frame.Id);
                l.Wrapped(ffc.Frame.DimensionId != null ? "Attached under a dimension; drag to nudge it." : ffc.Frame.ViewId != null ? "Leader to view geometry; it follows the model and the view." : "Free on the sheet.");
            }
            else if (sel != null && sel.StartsWith("datum:", StringComparison.Ordinal) && Data.FindDatum(sel[6..]) is { } fdt)
            {
                l.Heading("DATUM FEATURE " + fdt.Datum.Letter);
                changed |= Wb.Props.DrawAll(l, fdt.Datum, "dd2:" + fdt.Datum.Id);
                l.Wrapped(fdt.Datum.DimensionId != null ? "On a feature-of-size dimension (its axis or centre plane)." : "Triangle on the surface or its extension line; drag along it.");
            }
            else if (sel != null && sel.StartsWith("dim:", StringComparison.Ordinal) && Data.FindDimension(sel[4..]) is { } fd)
            {
                l.Heading("DIMENSION");
                if (_layout != null && _layout.Dimensions.TryGetValue(fd.Dim.Id, out var dr))
                    l.Wrapped((dr.Dangling ? "Reference lost: " : "Value: ") + dr.Text.Replace("\n", "  "), dr.Dangling ? T.Error : T.Text);
                changed |= Wb.Props.DrawAll(l, fd.Dim, "dd:" + fd.Dim.Id);
            }
            else if (sel != null && sel.StartsWith("note:", StringComparison.Ordinal) && Data.FindNote(sel[5..]) is { } fn)
            {
                l.Heading("NOTE");
                changed |= Wb.Props.DrawAll(l, fn.Note, "dn:" + fn.Note.Id);
            }
            else if (Tool == DrawingTool.Select)
            {
                if (l.Panel("drawsheet", "Sheet", true, "drawing_sheet")) changed |= Wb.Props.DrawAll(l, sheet, "ds:" + sheet.Id);
                if (l.Panel("drawtitle", "Title Block", true, "drawing_title")) changed |= Wb.Props.DrawAll(l, Data.TitleBlock, "dt");
                if (l.Panel("drawstd", "Drafting Standard", false, "gear")) changed |= Wb.Props.DrawAll(l, Data.Settings, "dst");
            }
            Ui.EndScroll(body, "drawprops", l.Y + off - body.Y);
            if (Math.Abs(_panelContent - (l.Y + off - body.Y)) > 0.5f) { _panelContent = l.Y + off - body.Y; Wb.RequestRedraw(); }
            P.PopClip();
            if (changed) { Wb.Session.Commit("Edit Drawing"); Wb.RequestRedraw(); }
            Ui.Layer = prev;
        });
    }
}
