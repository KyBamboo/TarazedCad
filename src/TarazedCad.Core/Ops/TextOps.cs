using System.Globalization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Text;
using TarazedCad.Util;

namespace TarazedCad.Core.Ops;

/// <summary>Three-state switch for edit operators: leave the value, or set it on/off.</summary>
public enum TriState { Keep, On, Off }

/// <summary>Alignment argument of <see cref="SketchEditTextOp"/> (Keep = unchanged).</summary>
public enum TextHAlignArg { Keep, Left, Center, Right }

/// <summary>Alignment argument of <see cref="SketchEditTextOp"/> (Keep = unchanged).</summary>
public enum TextVAlignArg { Keep, Bottom, Middle, Top }

internal static class TextOpUtil
{
    public static ParameterTable Table(OpContext ctx) => ctx.Session.Result?.Parameters ?? ParameterTable.Build(ctx.Doc);

    // Evaluate an argument against the design's parameters: lengths to mm, angles to radians (bare numbers are mm
    // and degrees). Errors are rethrown as ArgumentException with the field name, for the operator's message.
    public static double Length(OpContext ctx, string text, string what)
    {
        try { return Table(ctx).Evaluate(text, UnitKind.Length); }
        catch (ExpressionException e) { throw new ArgumentException($"{what}: {e.Message}"); }
    }

    public static double Angle(OpContext ctx, string text, string what)
    {
        try { return Table(ctx).Evaluate(text, UnitKind.Angle); }
        catch (ExpressionException e) { throw new ArgumentException($"{what}: {e.Message}"); }
    }

    /// <summary>Unescapes "\n" typed in single-line fields and scripts.</summary>
    public static string Lines(string s) => s.Replace("\\n", "\n");

    /// <summary>Finds a sketch by id or name; empty = the active sketch.</summary>
    public static SketchFeature? Sketch(OpContext ctx, string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return ctx.Session.ActiveSketch;
        var id = SelectItemOp.ResolveKey(ctx, key);
        return ctx.Doc.FindFeature<SketchFeature>(id);
    }

    /// <summary>Text picked in the sketch selection (a frame edge or corner stands for its text).</summary>
    public static int SelectedText(OpContext ctx, SketchFeature sk)
    {
        // A whole-text profile, or any curve/point of a text's frame, picks that text; otherwise a sketch with
        // exactly one text uses it. 0 = none found.
        foreach (var s in ctx.Selection.Items)
        {
            if (s.Key != sk.Id) continue;
            if (s.Kind == SelKind.Profile && s.Profile?.TextId is int tid && tid != 0) return tid;
            if (s.Kind is SelKind.SketchCurve or SelKind.SketchPoint && sk.Model.TextOwning(s.Index) is { } t) return t.Id;
        }
        return sk.Model.Texts.Count == 1 ? sk.Model.Texts[0].Id : 0;
    }
}

/// <summary>
/// Sketch text (Create → Text): places text whose alignment point is at (X, Y), rotated by Angle. The frame is fitted
/// to the text unless Width/Frame Height are given (then (X, Y) is the frame's bottom-left corner). Height is the cap
/// height and may be an expression ("5 mm", "lbl_h"); it becomes a model parameter. Font "Hershey Simplex" gives
/// single-line text for engraving with a cutter (Emboss → Engrave Strokes).
/// </summary>
[Operator("sketch.text", "Text", Description = "Add sketch text (font outlines become profiles; Hershey Simplex is single-line for engraving).", Icon = "text")]
public sealed class SketchTextOp : SketchOperator
{
    [Prop("Text", Subtype = PropSubtype.Multiline)] public string Text { get; set; } = "TEXT";
    [Prop("X")] public double X { get; set; }
    [Prop("Y")] public double Y { get; set; }
    [Prop("Height", Description = "Cap height; an expression such as \"5 mm\" or \"lbl_h\".")] public string Height { get; set; } = "5 mm";
    [Prop("Font")] public string Font { get; set; } = FontCatalog.DefaultFamily;
    [Prop("Bold")] public bool Bold { get; set; }
    [Prop("Italic")] public bool Italic { get; set; }
    [Prop("Letter Spacing", Description = "Extra space between characters, % of the height.")] public double Spacing { get; set; }
    [Prop("Line Spacing", Description = "Baseline pitch, % of the font's line height.")] public double LineSpacing { get; set; } = 100;
    [Prop("Horizontal")] public SkTextHAlign HAlign { get; set; } = SkTextHAlign.Left;
    [Prop("Vertical")] public SkTextVAlign VAlign { get; set; } = SkTextVAlign.Bottom;
    [Prop("Angle", Description = "Rotation of the text direction (\"30 deg\").")] public string Angle { get; set; } = "0 deg";
    [Prop("Width", Description = "Frame width (0 = fit to the text).")] public double Width { get; set; }
    [Prop("Frame Height", Description = "Frame height (0 = fit to the text).")] public double FrameHeight { get; set; }
    [Prop("Construction")] public bool Construction { get; set; }

    public int CreatedId { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var text = TextOpUtil.Lines(Text ?? "");
        if (text.Trim().Length == 0) return Fail(ctx, "Enter some text.");
        double h, ang;
        try { h = TextOpUtil.Length(ctx, Height, "Height"); ang = TextOpUtil.Angle(ctx, Angle, "Angle"); }
        catch (ArgumentException e) { return Fail(ctx, e.Message); }
        if (!(h > 0)) return Fail(ctx, "Text height must be positive.");
        var m = Model(ctx);
        // A fixed frame (width and/or height in sketch mm) when either is given; null = frame fitted to the text.
        // The height text is passed along as the expression so the size stays parametric.
        Vec2d? frame = Width > 0 || FrameHeight > 0 ? new Vec2d(Math.Max(Width, 0), Math.Max(FrameHeight, 0)) : null;
        CreatedId = m.AddText(text, new Vec2d(X, Y), h, string.IsNullOrWhiteSpace(Font) ? FontCatalog.DefaultFamily : Font, ang, HAlign, VAlign, frame,
            Bold, Italic, Spacing, Height.Trim());
        var t = m.Text(CreatedId);
        t.LineSpacing = LineSpacing > 0 ? LineSpacing : 100;
        t.Construction = Construction;
        if (frame != null && ang != 0) m.SetTextAngle(CreatedId, ang);
        var st = Solved(ctx);
        if (m.TextGeometryOf(t).Note is { } note) ctx.Report(ReportLevel.Warning, note);
        return st;
    }
}

/// <summary>
/// Changes a sketch text. Empty strings and Keep leave a value unchanged. Text = 0 edits the selected text (or the only
/// text of the sketch). Sketch = "" uses the active sketch; naming another sketch edits it without entering it.
/// </summary>
[Operator("sketch.edit_text", "Edit Text", Description = "Change the content, font, size, spacing, alignment or angle of sketch text.", Icon = "text")]
public sealed class SketchEditTextOp : Operator
{
    [Prop("Sketch")] public string Sketch { get; set; } = "";
    [Prop("Text Id")] public int TextId { get; set; }
    [Prop("Text", Subtype = PropSubtype.Multiline)] public string Text { get; set; } = "";
    [Prop("Font")] public string Font { get; set; } = "";
    [Prop("Height")] public string Height { get; set; } = "";
    [Prop("Bold")] public TriState Bold { get; set; }
    [Prop("Italic")] public TriState Italic { get; set; }
    [Prop("Letter Spacing")] public string Spacing { get; set; } = "";
    [Prop("Line Spacing")] public string LineSpacing { get; set; } = "";
    [Prop("Horizontal")] public TextHAlignArg HAlign { get; set; }
    [Prop("Vertical")] public TextVAlignArg VAlign { get; set; }
    [Prop("Angle")] public string Angle { get; set; } = "";
    [Prop("Fit Frame")] public TriState FitFrame { get; set; }
    [Prop("Construction")] public TriState Construction { get; set; }

    public override bool Poll(OpContext ctx)
    {
        if (ctx.Session.ActiveSketch != null || !string.IsNullOrWhiteSpace(Sketch)) return true;
        PollMessage = "Edit a sketch or name the sketch.";
        return false;
    }

    public override OpStatus Execute(OpContext ctx)
    {
        var sk = TextOpUtil.Sketch(ctx, Sketch);
        if (sk == null) return Fail(ctx, string.IsNullOrWhiteSpace(Sketch) ? "No sketch is being edited." : $"No sketch '{Sketch}'.");
        var m = sk.Model;
        int id = TextId != 0 ? TextId : TextOpUtil.SelectedText(ctx, sk);
        var t = m.TryText(id);
        if (t == null) return Fail(ctx, id == 0 ? "Select a text (click its frame)." : $"Sketch text {id} does not exist.");
        // Every value is read and checked before the text changes: a refused call returns Cancelled, which records no
        // undo step, so a half-applied edit would stay in the sketch with nothing to take it back.
        string? text = Text.Length > 0 ? TextOpUtil.Lines(Text) : null;
        double? height = null, letterSpacing = null, lineSpacing = null, angle = null;
        try
        {
            if (Height.Trim().Length > 0) height = TextOpUtil.Length(ctx, Height, "Height");
            // Spacings are percentages; a trailing '%' is optional. A bad number throws FormatException (caught below).
            if (Spacing.Trim().Length > 0) letterSpacing = double.Parse(Spacing.Trim().TrimEnd('%'), CultureInfo.InvariantCulture);
            if (LineSpacing.Trim().Length > 0) lineSpacing = double.Parse(LineSpacing.Trim().TrimEnd('%'), CultureInfo.InvariantCulture);
            if (Angle.Trim().Length > 0) angle = TextOpUtil.Angle(ctx, Angle, "Angle");
        }
        catch (Exception e) when (e is ArgumentException or FormatException) { return Fail(ctx, e.Message); }
        if (height is { } hv && !(hv > 0)) return Fail(ctx, "Text height must be positive.");
        if (lineSpacing is { } lv && !(lv > 0)) return Fail(ctx, "Line spacing must be positive.");
        if ((text ?? t.Text).Trim().Length == 0) return Fail(ctx, "Text cannot be empty.");

        if (text != null) t.Text = text;
        if (Font.Trim().Length > 0) t.Font = Font.Trim();
        if (height is { } h) { t.Height = h; t.HeightExpression = Height.Trim(); }
        if (Bold != TriState.Keep) t.Bold = Bold == TriState.On;
        if (Italic != TriState.Keep) t.Italic = Italic == TriState.On;
        if (letterSpacing is { } sp) t.LetterSpacing = sp;
        if (lineSpacing is { } ls) t.LineSpacing = ls;
        // The *Arg enums are the sketch enums with Keep prepended, so subtracting 1 maps Left → Left, etc.
        if (HAlign != TextHAlignArg.Keep) t.HAlign = (SkTextHAlign)(HAlign - 1);
        if (VAlign != TextVAlignArg.Keep) t.VAlign = (SkTextVAlign)(VAlign - 1);
        if (FitFrame != TriState.Keep) t.FitFrame = FitFrame == TriState.On;
        if (Construction != TriState.Keep) t.Construction = Construction == TriState.On;
        if (angle is { } a) m.SetTextAngle(t.Id, a);
        // The text's fields were set directly, so Touch invalidates the model's cached lookups and analysis.
        m.Touch();
        SketchEditing.Solve(ctx.Session, sk);
        ctx.Session.Recompute();
        if (m.TextGeometryOf(t).Note is { } note) ctx.Report(ReportLevel.Warning, note);
        return OpStatus.Finished;
    }
}

/// <summary>Selects a whole sketch text as a profile (scripts: then call feature.extrude or feature.emboss).</summary>
[Operator("select.text", "Select Text", Description = "Select a sketch text as one profile (all its letters).", Flags = OpFlags.None)]
public sealed class SelectTextOp : Operator
{
    [Prop("Sketch")] public string Sketch { get; set; } = "";
    [Prop("Text Id", Description = "0 = the first text of the sketch.")] public int TextId { get; set; }
    [Prop("All", Description = "Select every (non-construction) text of the sketch.")] public bool All { get; set; }
    [Prop("Extend")] public bool Extend { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var sk = TextOpUtil.Sketch(ctx, Sketch);
        if (sk == null) return Fail(ctx, $"No sketch '{Sketch}'.");
        // The evaluated (solved) sketch supplies the text's current frame for the profile reference; a sketch after
        // the timeline marker has no evaluated state.
        if (!ctx.Session.State.Sketches.TryGetValue(sk.Id, out var ev)) return Fail(ctx, $"{sk.Name} is not evaluated at this point of the timeline.");
        var texts = All ? ev.Model.Texts.Where(x => !x.Construction).ToList()
            : (TextId != 0 ? ev.Model.TryText(TextId) : ev.Model.Texts.FirstOrDefault()) is { } one ? new List<SkText> { one } : new List<SkText>();
        if (texts.Count == 0) return Fail(ctx, TextId != 0 ? $"{sk.Name} has no text {TextId}." : $"{sk.Name} has no text.");
        if (!Extend) ctx.Selection.Clear();
        foreach (var t in texts)
            ctx.Selection.Add(new SelItem(SelKind.Profile, sk.Id, ProfileRef.TextIndexBase + t.Id, Profile: EvalContext.MakeTextProfileRef(sk.Id, ev.Model, t.Id)));
        return OpStatus.Finished;
    }
}

/// <summary>Lists the font families usable for sketch text (console: ops.sketch.list_fonts()).</summary>
[Operator("sketch.list_fonts", "List Fonts", Description = "Report the font families available for sketch text.", Flags = OpFlags.None)]
public sealed class ListFontsOp : Operator
{
    [Prop("Filter")] public string Filter { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var names = FontCatalog.Families().Where(n => Filter.Length == 0 || n.Contains(Filter, StringComparison.OrdinalIgnoreCase)).ToList();
        var def = FontCatalog.Resolve(FontCatalog.DefaultFamily, false, false);
        ctx.Report(ReportLevel.Info, $"{names.Count} font families (default {FontCatalog.DefaultFamily} → {def.Face?.Family ?? def.Font?.FamilyName ?? "none"}): {string.Join(", ", names.Take(80))}{(names.Count > 80 ? ", ..." : "")}");
        return OpStatus.Finished;
    }
}
