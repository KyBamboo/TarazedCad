using System.Globalization;
using TarazedCad.Core.Ops;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Text;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>
/// Floating TEXT command panel (Fusion's Text dialog) for creating or editing sketch text. Changes preview live on the
/// sketch; OK records one <c>sketch.edit_text</c> call (undo step and journal entry), Cancel restores the text (and for
/// a text just placed with the Text tool, removes it again).
/// </summary>
public sealed class SketchTextDialog
{
    private readonly Workbench _wb;
    /// <summary>
    /// Text being edited (−1: closed); _isNew: the Text tool just placed it (Cancel then removes it).
    /// </summary>
    private int _textId = -1;
    private bool _isNew;
    /// <summary>The text as it was when the panel opened (its frame points in _originalPts), for Restore.</summary>
    private SkText? _original;
    private List<Vec2d> _originalPts = new();
    /// <summary>Field texts: content (line breaks typed as \n), height expression and font family.</summary>
    private string _content = "", _height = "", _font = "";
    private double _spacing, _lineSpacing = 100, _angleDeg;
    /// <summary>Where the panel was dragged to, relative to its home at the viewport's top-left corner.</summary>
    private Vec2f _offset;
    private bool _dragging;
    private Vec2f _dragAnchor;
    // Font and height of the last committed text, used for the next one (kept for the session).
    private static string? s_lastFont;
    private static string s_lastHeight = "5 mm";
    private List<string>? _families;

    public SketchTextDialog(Workbench wb) { _wb = wb; }

    public bool IsOpen => _textId >= 0;
    public int TextId => _textId;
    public Rect Rect { get; private set; }

    /// <summary>Font and height the Text tool uses for the next text (what was last committed).</summary>
    public static string NextFont => s_lastFont ?? FontCatalog.DefaultFamily;
    public static string NextHeight => s_lastHeight;

    private SketchModel? Model => _wb.Session.ActiveSketch?.Model;

    public void Open(int textId, bool isNew)
    {
        var m = Model;
        if (m?.TryText(textId) is not { } t) return;
        _textId = textId; _isNew = isNew;
        _original = t.Clone();
        _originalPts = t.PointIds.Select(id => m.Point(id).Position).ToList();
        _content = t.Text.Replace("\n", "\\n");
        // Shown in the design's display unit; a bare number typed here means that unit (see UnitText).
        var unit = _wb.Session.Doc.DisplayLengthUnit;
        _height = string.IsNullOrWhiteSpace(t.HeightExpression) ? Core.Expressions.UnitText.FormatLength(t.Height, unit)
            : Core.Expressions.UnitText.LengthForDisplay(t.HeightExpression!, unit);
        _font = t.Font;
        _spacing = t.LetterSpacing; _lineSpacing = t.LineSpacing;
        _angleDeg = MathX.Deg(m.FrameOf(t).Angle);
        _families = null;
        _wb.Ui.FocusText("textdlg:content", _content);
        _wb.RequestRedraw();
    }

    /// <summary>Closes without committing (sketch finished, document replaced...).</summary>
    public void Abandon() { _textId = -1; _original = null; }

    /// <summary>
    /// Puts the text back as it was when the panel opened (previews edit the sketch model directly).
    /// </summary>
    private void Restore()
    {
        var m = Model;
        if (m == null || _original == null || m.TryText(_textId) is not { } t) return;
        t.Text = _original.Text; t.Font = _original.Font; t.Bold = _original.Bold; t.Italic = _original.Italic; t.Height = _original.Height;
        t.HeightExpression = _original.HeightExpression; t.LetterSpacing = _original.LetterSpacing; t.LineSpacing = _original.LineSpacing;
        t.HAlign = _original.HAlign; t.VAlign = _original.VAlign; t.FitFrame = _original.FitFrame; t.Construction = _original.Construction;
        for (int i = 0; i < Math.Min(_originalPts.Count, t.PointIds.Count); i++) m.Point(t.PointIds[i]).MoveTo(_originalPts[i]);
        m.Touch();
    }

    /// <summary>The height text as stored: a bare number gets the design's display unit.</summary>
    private string HeightInput(string text)
    {
        var table = _wb.Session.Result?.Parameters ?? Core.Eval.ParameterTable.Build(_wb.Session.Doc);
        return Core.Expressions.UnitText.LengthFromInput(text, _wb.Session.Doc.DisplayLengthUnit, table.EvaluateQuantity);
    }

    private double? EvalHeight(string text)
    {
        try
        {
            var table = _wb.Session.Result?.Parameters ?? Core.Eval.ParameterTable.Build(_wb.Session.Doc);
            var h = table.Evaluate(HeightInput(text), Util.UnitKind.Length);
            return h > 0 && !double.IsInfinity(h) ? h : null;
        }
        catch (Core.Expressions.ExpressionException) { return null; }
    }

    /// <summary>Applies the panel's fields to the text in the sketch model (live, no undo step).</summary>
    private void Preview(SketchModel m, SkText t)
    {
        t.Text = _content.Replace("\\n", "\n");
        if (t.Text.Trim().Length == 0) t.Text = _original?.Text ?? "TEXT";
        t.Font = string.IsNullOrWhiteSpace(_font) ? FontCatalog.DefaultFamily : _font.Trim();
        if (EvalHeight(_height) is { } h) { t.Height = h; t.HeightExpression = HeightInput(_height.Trim()); }
        t.LetterSpacing = _spacing;
        t.LineSpacing = _lineSpacing > 0 ? _lineSpacing : 100;
        m.FitTextFrame(t);
        if (Math.Abs(MathX.Deg(m.FrameOf(t).Angle) - _angleDeg) > 1e-9) m.SetTextAngle(t.Id, MathX.Rad(_angleDeg));
        m.Touch();
        _wb.RequestRedraw();
    }

    public void Commit()
    {
        var m = Model;
        if (m?.TryText(_textId) is not { } t) { Abandon(); return; }
        // Record the final state as one operator call on top of the original.
        var args = new Dictionary<string, object?>
        {
            ["text_id"] = t.Id, ["text"] = t.Text.Replace("\n", "\\n"), ["font"] = t.Font,
            ["height"] = t.HeightExpression ?? string.Create(CultureInfo.InvariantCulture, $"{t.Height:G10} mm"),
            ["bold"] = t.Bold ? "On" : "Off", ["italic"] = t.Italic ? "On" : "Off",
            ["spacing"] = t.LetterSpacing.ToString("G10", CultureInfo.InvariantCulture), ["line_spacing"] = t.LineSpacing.ToString("G10", CultureInfo.InvariantCulture),
            ["h_align"] = t.HAlign.ToString(), ["v_align"] = t.VAlign.ToString(),
            ["angle"] = string.Create(CultureInfo.InvariantCulture, $"{_angleDeg:G10} deg"),
            ["fit_frame"] = t.FitFrame ? "On" : "Off", ["construction"] = t.Construction ? "On" : "Off",
        };
        s_lastFont = t.Font; s_lastHeight = args["height"]!.ToString()!;
        // Undo the live preview first, so the operator (sketch.edit_text, a named undoable command) starts from the
        // original state and records the whole change as one undo step.
        Restore();
        _textId = -1;
        _wb.Session.Call("sketch.edit_text", args);
        _wb.View3D?.RefreshSketchStatus();
        _wb.RequestRedraw();
    }

    public void Cancel()
    {
        Restore();
        bool wasNew = _isNew;
        _textId = -1;
        if (wasNew) _wb.Session.UndoStep(); // remove the text the Text tool placed
        _wb.Session.Recompute();
        _wb.RequestRedraw();
    }

    /// <summary>
    /// Installed font families, with the default family and the text's own font added near the top if missing.
    /// </summary>
    private List<string> Families(string current)
    {
        if (_families != null && _families.Contains(current, StringComparer.OrdinalIgnoreCase)) return _families;
        var list = FontCatalog.Families().ToList();
        if (!list.Contains(FontCatalog.DefaultFamily, StringComparer.OrdinalIgnoreCase)) list.Insert(1, FontCatalog.DefaultFamily);
        if (!list.Contains(current, StringComparer.OrdinalIgnoreCase)) list.Insert(1, current);
        return _families = list;
    }

    /// <summary>Draws the panel at the top left of the viewport, never over the view cube; returns true while it is open.</summary>
    public bool Draw(Rect viewport)
    {
        var m = Model;
        if (_textId < 0) return false;
        if (m?.TryText(_textId) is not { } t) { Abandon(); return false; }
        var ui = _wb.Ui; var p = ui.P; var th = ui.Theme;
        const float w = 330;
        float rowH = th.RowHeight + 4;
        var geo = m.TextGeometryOf(t);
        var note = geo.Note;
        // Height: title bar, 11 rows, the font note when there is one, and the button row.
        float h = 34 + 8 + rowH * 11 + (note != null ? 46 : 0) + 44;
        // Left side: the sketch palette and the ViewCube own the right side of the view in sketch mode.
        var x = Math.Clamp(viewport.X + 16 + _offset.X, viewport.X + 4, Math.Max(viewport.X + 4, viewport.Right - w - 4));
        var y = Math.Clamp(viewport.Y + 16 + _offset.Y, viewport.Y + 4, Math.Max(viewport.Y + 4, viewport.Bottom - h - 4));
        // (In a narrow view, or dragged there, it is moved off the cube's corner.)
        Rect = new Rect(x, y, w, h).KeptOff(_wb.View3D?.CubeCorner ?? Rect.Empty, viewport);
        ui.Block(Rect, 50);
        var prevLayer = ui.Layer; ui.Layer = 50;
        p.Shadow(Rect, 8, 16, th.Shadow);
        p.FillRoundRect(Rect, 8, th.FloatingPanel);
        p.StrokeRoundRect(Rect, 8, 1, th.PanelBorder);
        var title = new Rect(Rect.X, Rect.Y, w, 34);
        p.FillRoundRect(title, 8, th.Accent, Corners.Top);
        Icons.Draw(p, "text", new Rect(title.X + 10, title.CenterY - 9, 18, 18), Col.White);
        p.TextIn(_isNew ? "TEXT" : "EDIT TEXT", new Rect(title.X + 34, title.Y, w - 70, title.H), Col.White, HAlign.Left, FontSize.Normal);
        var (_, theld, _) = ui.Behavior(ui.Id("textdlg:title"), title.CutRight(30));
        if (theld && !_dragging && ui.In.Pressed[0]) { _dragging = true; _dragAnchor = ui.In.Mouse - _offset; }
        if (_dragging) { _offset = ui.In.Mouse - _dragAnchor; if (!ui.In.Down[0]) _dragging = false; }
        if (ui.IconButton(new Rect(title.Right - 30, title.Y + 5, 24, 24), "close", "Cancel (Esc)", tint: Col.White)) { Cancel(); ui.Layer = prevLayer; return false; }

        float cy = title.Bottom + 8;
        float lx = Rect.X + 12, lw = 104, fx = lx + lw, fw = w - 24 - lw;
        Rect Row() { var r = new Rect(fx, cy, fw, th.RowHeight); cy += rowH; return r; }
        void Label(string s) => p.TextIn(s, new Rect(lx, cy, lw - 6, th.RowHeight), th.TextDim, HAlign.Left, FontSize.Small);
        bool changed = false;

        Label("Text");
        var content = _content;
        if (ui.TextField(Row(), "textdlg:content", ref content, "\\n starts a new line", liveDelay: 0.25)) { _content = content; changed = true; }
        Label("Font");
        var fams = Families(t.Font);
        int fi = fams.FindIndex(f => f.Equals(t.Font, StringComparison.OrdinalIgnoreCase));
        int nfi = ui.Dropdown(Row(), "textdlg:font", fi, fams, "Installed font families; Hershey Simplex is single-line (engraving with a cutter).");
        if (nfi != fi && nfi >= 0) { _font = fams[nfi]; changed = true; }
        Label("Height");
        var hText = _height;
        var hr = Row();
        bool hOk = EvalHeight(_height) != null;
        if (ui.TextField(hr, "textdlg:height", ref hText, "5 mm, lbl_h ...", textColor: hOk ? null : th.Error, liveDelay: 0.4)) { _height = hText; changed = true; }
        // Styles the family really has (no synthetic bold/italic).
        var (hasB, hasI, hasBI) = t.IsStrokeFont ? (false, false, false) : FontCatalog.StylesOf(t.Font);
        var sr = Row();
        bool bold = t.Bold, italic = t.Italic;
        if (ui.Checkbox(new Rect(sr.X, sr.Y, sr.W / 2, sr.H), "Bold", ref bold, hasB || hasBI ? null : "This family has no bold face", enabled: hasB || hasBI || t.Bold)) { t.Bold = bold; changed = true; }
        if (ui.Checkbox(new Rect(sr.X + sr.W / 2, sr.Y, sr.W / 2, sr.H), "Italic", ref italic, hasI || hasBI ? null : "This family has no italic face", enabled: hasI || hasBI || t.Italic)) { t.Italic = italic; changed = true; }
        p.TextIn("Style", new Rect(lx, sr.Y, lw - 6, th.RowHeight), th.TextDim, HAlign.Left, FontSize.Small);
        Label("Letter spacing");
        var sp = _spacing;
        if (ui.NumberField(Row(), "textdlg:spacing", ref sp, new NumberFormat("%", 1, 1), liveDelay: 0.3)) { _spacing = sp; changed = true; }
        Label("Line spacing");
        var ls = _lineSpacing;
        if (ui.NumberField(Row(), "textdlg:linesp", ref ls, new NumberFormat("%", 1, 5, 10, 1000), liveDelay: 0.3)) { _lineSpacing = ls; changed = true; }
        Label("Horizontal");
        var hn = Enum.GetNames<SkTextHAlign>();
        int hi = ui.Dropdown(Row(), "textdlg:halign", (int)t.HAlign, hn);
        if (hi != (int)t.HAlign && hi >= 0) { t.HAlign = (SkTextHAlign)hi; changed = true; }
        Label("Vertical");
        var vn = Enum.GetNames<SkTextVAlign>();
        int vi = ui.Dropdown(Row(), "textdlg:valign", (int)t.VAlign, vn);
        if (vi != (int)t.VAlign && vi >= 0) { t.VAlign = (SkTextVAlign)vi; changed = true; }
        Label("Angle");
        var ang = _angleDeg;
        if (ui.NumberField(Row(), "textdlg:angle", ref ang, new NumberFormat("°", 2, 1), liveDelay: 0.3)) { _angleDeg = ang; changed = true; }
        var fr = Row();
        bool fit = t.FitFrame, cons = t.Construction;
        if (ui.Checkbox(new Rect(fr.X, fr.Y, fr.W / 2, fr.H), "Fit frame", ref fit, "Resize the frame to the text (keeps the alignment point)")) { t.FitFrame = fit; changed = true; }
        if (ui.Checkbox(new Rect(fr.X + fr.W / 2, fr.Y, fr.W / 2, fr.H), "Construction", ref cons, "Reference text: no profiles")) { t.Construction = cons; changed = true; }
        p.TextIn("Frame", new Rect(lx, fr.Y, lw - 6, th.RowHeight), th.TextDim, HAlign.Left, FontSize.Small);
        var info = Row();
        p.TextIn($"{geo.FontName} · {(t.IsStrokeFont ? $"{geo.Strokes.Count} strokes" : $"{geo.Contours.Count} contours, {geo.CurveCount} curves")}",
            new Rect(lx, info.Y, w - 24, info.H), th.TextDim, HAlign.Left, FontSize.Small);
        if (note != null)
        {
            var nr = new Rect(Rect.X + 12, cy, w - 24, 40);
            p.FillRoundRect(nr, 4, th.Warning.WithAlpha(28));
            Icons.Draw(p, "warning", new Rect(nr.X + 6, nr.CenterY - 8, 16, 16), th.Warning);
            p.TextWrapped(note, new Rect(nr.X + 28, nr.Y + 3, nr.W - 32, nr.H), th.Text, FontSize.Small);
            cy += 46;
        }
        if (changed) Preview(m, t);
        var br = new Rect(Rect.X + 12, Rect.Bottom - 38, w - 24, 28);
        if (ui.Button(new Rect(br.Right - 170, br.Y, 80, br.H), "OK", style: ButtonStyle.Primary, tooltip: "Commit (Enter)")) { Commit(); ui.Layer = prevLayer; return false; }
        if (ui.Button(new Rect(br.Right - 84, br.Y, 84, br.H), "Cancel", tooltip: "Discard (Esc)")) { Cancel(); ui.Layer = prevLayer; return false; }
        if (ui.TextEndKey == "Escape") { Cancel(); ui.Layer = prevLayer; return false; }
        if (!ui.IsEditingText && !ui.HasPopups)
        {
            if (ui.In.TakeKey("Enter") || ui.In.TakeKey("KeypadEnter")) { Commit(); ui.Layer = prevLayer; return false; }
            if (ui.In.TakeKey("Escape")) { Cancel(); ui.Layer = prevLayer; return false; }
        }
        ui.Layer = prevLayer;
        return true;
    }
}

/// <summary>Opens the TEXT panel for a sketch text of the sketch being edited (the selected one, or <see cref="TextId"/>).</summary>
[Core.Ops.Operator("sketch.text_panel", "Edit Text...", Description = "Open the TEXT panel for the selected sketch text (or the given text id).", Icon = "text", Flags = Core.Ops.OpFlags.None)]
public sealed class TextPanelOp : Ops.UiOperator
{
    [Core.Rna.Prop("Text Id")] public int TextId { get; set; }

    /// <summary>
    /// Poll: whether the command can run now (a sketch with text is being edited); PollMessage says why not.
    /// </summary>
    public override bool Poll(Core.Ops.OpContext ctx)
    {
        PollMessage = "Edit a sketch with text.";
        return Wb != null && ctx.Session.ActiveSketch?.Model.Texts.Count > 0;
    }

    public override Core.Ops.OpStatus Execute(Core.Ops.OpContext ctx)
    {
        var sk = ctx.Session.ActiveSketch!;
        // TextId 0 means none was given: the text owning a selected curve or point, else the sketch's first text.
        int id = TextId;
        if (id == 0)
            foreach (var s in ctx.Selection.Items)
                if (s.Key == sk.Id && s.Kind is Core.Data.SelKind.SketchCurve or Core.Data.SelKind.SketchPoint && sk.Model.TextOwning(s.Index) is { } t) { id = t.Id; break; }
        if (id == 0 && sk.Model.Texts.Count > 0) id = sk.Model.Texts[0].Id;
        if (!sk.Model.IsText(id)) return Fail(ctx, "Select a text (click its letters or frame).");
        Wb!.View3D?.Tools?.TextDialog.Open(id, false);
        return Core.Ops.OpStatus.Finished;
    }
}
