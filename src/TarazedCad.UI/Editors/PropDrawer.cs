using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;
using TarazedCad.Core.Data;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Imaging;
using TarazedCad.Rendering;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.Util;

namespace TarazedCad.UI.Editors;

/// <summary>
/// Draws RNA properties with the right widget for their type and subtype (Blender's layout.prop()).
/// Selection-type properties render as selection chips that bind viewport picking to the property.
/// </summary>
/// <remarks>
/// "RNA" here is the property system: every [Prop] property of a feature, operator or settings object is described
/// by an <see cref="RnaProperty"/> (label, type, unit, limits, visibility) and can be read and written by name. Any
/// panel can therefore show any object without code of its own: bool → checkbox, enum → dropdown, expression →
/// text field showing its evaluated value, number → number field in display units, colour → swatch and hex text,
/// string → text field (or a dropdown when the owner offers fixed choices), selection → chip.
/// Each Draw call writes the new value into the owner and returns true; the caller decides what a change means
/// (a preview in a dialog, a Commit in the Properties panel).
/// </remarks>
public sealed class PropDrawer
{
    private readonly Workbench _wb;
    public PropDrawer(Workbench wb) { _wb = wb; }

    /// <summary>Property whose selection chip is active (viewport picks feed it).</summary>
    public RnaProperty? ActiveSelectionProp { get; set; }

    /// <summary>Value field that takes keyboard focus the next time it is drawn (with its text selected).</summary>
    public RnaProperty? FocusRequest { get; set; }

    /// <summary>
    /// Seconds of no typing after which a value being typed is applied without leaving the box (0 = only on Enter,
    /// Tab or clicking elsewhere). Set by command dialogs, whose changes are previews until OK.
    /// </summary>
    public double LiveDelay { get; set; }

    /// <summary>Draws all visible properties of an object. Returns true if any value changed.</summary>
    public bool DrawAll(Layout l, object owner, string idPrefix, Func<RnaProperty, bool>? filter = null, bool readOnly = false)
    {
        bool changed = false;
        foreach (var p in RnaStruct.For(owner.GetType()).Properties)
        {
            if (!p.IsVisible(owner)) continue;
            if (filter != null && !filter(p)) continue;
            changed |= Draw(l, owner, p, idPrefix, readOnly);
        }
        return changed;
    }

    public static bool IsSelectionProp(RnaProperty p) => p.Meta.Subtype is PropSubtype.ProfileSelection or PropSubtype.TopoSelection or PropSubtype.BodySelection
        or PropSubtype.PlaneSelection or PropSubtype.AxisSelection or PropSubtype.PathSelection or PropSubtype.PointSelection;

    /// <summary>Draws one property as a label/widget row; true when the user changed it (already written).</summary>
    /// <remarks><paramref name="idPrefix"/> makes the widget ids unique per owner ("dlg:" + feature id).</remarks>
    public bool Draw(Layout l, object owner, RnaProperty p, string idPrefix, bool readOnly = false)
    {
        var ui = _wb.Ui;
        var id = idPrefix + ":" + p.Identifier;
        var value = p.Get(owner);
        readOnly |= !p.CanWrite;
        // A feature with rules of its own for its dialog (IDialogRules): an input shown but locked just now.
        var rules = owner as Core.Features.IDialogRules;
        readOnly |= rules?.DialogLocked(p.Name) == true;

        if (IsSelectionProp(p)) return DrawSelectionChip(l, owner, p, id);

        if (p.IsBool)
        {
            // The checkbox sits in the widget column (its own label beside it), lined up with the other rows' fields.
            var r = l.Row();
            var lw = r.W * 0.42f;
            var b = (bool)value!;
            var changed = ui.Checkbox(new Rect(r.X + lw, r.Y, r.W - lw, r.H), p.Label, ref b, p.Description, enabled: !readOnly);
            if (changed) p.Set(owner, b);
            return changed;
        }

        var (lbl, w) = l.PropRow(p.Label);
        if (p.IsEnum)
        {
            var names = p.EnumNames;
            var idx = Array.IndexOf(names, value?.ToString());
            var display = p.EnumLabels.ToList();
            var ni = ui.Dropdown(w, id, idx, display, p.Description, enabled: !readOnly);
            if (ni != idx && ni >= 0) { p.Set(owner, names[ni]); return true; }
            return false;
        }
        if (p.IsExpr)
        {
            var e = (Expr)value!;
            bool scrubbed = false;
            // Lengths follow the design's display unit: a plain value ("20 mm") is shown converted ("0.7874 in"), and
            // a bare number typed into it means the display unit. The stored text only changes when the user edits it,
            // so switching units never moves geometry (see UnitText).
            var unit = _wb.Session.Doc.DisplayLengthUnit;
            bool isLength = p.UnitKind == UnitKind.Length;
            var shown = isLength ? UnitText.LengthForDisplay(e.Text, unit) : e.Text;
            // Drag on the label to change a plain number (Unity); expressions with parameters are left alone.
            if (!readOnly && Literal.Match(shown) is { Success: true } lit
                && double.TryParse(lit.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                && Scrub(lbl, id, n, integer: false, out var released) is { } nv)
            {
                var litUnit = lit.Groups[2].Value;
                if (litUnit.Length == 0 && p.UnitKind is UnitKind.None or UnitKind.Length) nv = Math.Clamp(nv, p.Meta.Min, p.Meta.Max);
                var newText = FormatScrub(nv) + (litUnit.Length > 0 ? " " + litUnit : "");
                bool moved = newText != shown;
                if (moved) { e = e.WithText(newText); p.Set(owner, e); _scrubChanged = true; shown = newText; }
                scrubbed = ScrubReport(moved, released); // the field below is still drawn (no early return: it would flicker)
            }
            // A formula ("d1 * 2") keeps its text and its value is shown to its right ("= 40 mm"); a plain value is
            // shown in the field itself, so it gets no "= ..." readout.
            // A value that follows another until one is typed (IFollowingValues, e.g. a Cylinder's End Thickness): while
            // it follows, its field is empty and shows, greyed, what it comes to. Typing gives it a value of its own
            // (which stays, also when equal to what it followed); emptying the field makes it follow again.
            bool? follows = (owner as Core.Features.IFollowingValues)?.Following(p.Name);
            var text = follows == true ? "" : shown;
            var before = text;
            var valueText = UnitText.IsPlainValue(shown) ? null : FormatValue(p, e);
            var fieldRect = valueText == null ? w : w.CutRight(Math.Min(90, w.W * 0.4f));
            if (e.Error != null) ui.P.StrokeRoundRect(fieldRect, ui.Theme.Rounding, 1.5f, ui.Theme.Error);
            bool focus = ReferenceEquals(FocusRequest, p) && !readOnly;
            if (focus) FocusRequest = null;
            if (!readOnly && ui.TextField(fieldRect, id, ref text, placeholder: follows == true ? shown : null, autoFocus: focus, textColor: e.Error != null ? ui.Theme.Error : null, liveDelay: LiveDelay))
            {
                if (follows != null && string.IsNullOrWhiteSpace(text))
                {
                    if (follows == true) return false;
                    p.Set(owner, ""); // (an empty text: RnaProperty.Set has it follow again)
                    return true;
                }
                if (text != before)
                {
                    var stored = isLength ? UnitText.LengthFromInput(text, unit, EvaluateQuantity) : text;
                    p.Set(owner, e.WithText(stored));
                    return true;
                }
            }
            else if (readOnly) ui.P.TextIn(follows == true ? shown : text, fieldRect.Inset(6, 0), ui.Theme.TextDim);
            if (valueText != null)
                ui.P.TextIn("= " + valueText, w.TakeRight(Math.Min(90, w.W * 0.4f)).Inset(4, 0), ui.Theme.TextDim, HAlign.Right, FontSize.Small);
            if (e.ParamName != null)
            {
                var tagId = ui.Id(id + ":tag");
                ui.SetTooltip(tagId, $"Model parameter {e.ParamName}" + (e.Error != null ? $"\n{e.Error}" : ""), w);
            }
            return scrubbed;
        }
        if (p.IsNumber)
        {
            // Plain numbers: lengths are stored in mm and shown in the document's display unit, angles stored in
            // radians and shown in degrees; the property's own limits clamp what can be typed or dragged.
            var fmt = p.UnitKind switch
            {
                UnitKind.Length => NumberFormat.Length(_wb.Session.Doc.DisplayLengthUnit) with { Min = p.Meta.Min, Max = p.Meta.Max },
                UnitKind.Angle => NumberFormat.Angle with { Min = p.Meta.Min, Max = p.Meta.Max },
                _ => p.IsInteger ? NumberFormat.Integer(p.Meta.Min, p.Meta.Max) : new NumberFormat("", p.Meta.Precision, p.Meta.Step > 0 ? p.Meta.Step : 0.05, p.Meta.Min, p.Meta.Max),
            };
            var d = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
            // Drag on the label to change the value (Unity), in the units the field shows.
            bool scrubbed = false;
            if (!readOnly && Scrub(lbl, id, d / fmt.DisplayScale, p.IsInteger, out var released) is { } sv)
            {
                var nd = Math.Clamp(p.IsInteger ? Math.Round(sv) : sv * fmt.DisplayScale, fmt.Min, fmt.Max);
                bool moved = nd != d;
                if (moved)
                {
                    // (The feature may take the edit its own way: a Polyhedron's Faces goes to the nearest count
                    // its shape has, so what was set is read back.)
                    if (rules?.DialogSet(p.Name, p.IsInteger ? Math.Round(nd) : nd, typed: false) != true) p.Set(owner, p.IsInteger ? Math.Round(nd) : nd);
                    nd = Convert.ToDouble(p.Get(owner), CultureInfo.InvariantCulture);
                    moved = nd != d; d = nd;
                    if (moved) _scrubChanged = true;
                }
                scrubbed = ScrubReport(moved, released);
            }
            // Typed (the field's text was being edited, or was left by a click elsewhere) or dragged in the field.
            bool typed = ui.EditingText(id + ":text") != null || ui.CommitPending(id + ":text");
            double before = d;
            if (ui.NumberField(w, id, ref d, fmt, enabled: !readOnly, liveDelay: LiveDelay))
            {
                if (rules?.DialogSet(p.Name, d, typed) != true) { p.Set(owner, d); return true; }
                // (A drag resting on a count the shape has not asks for it again every frame: nothing has changed.)
                return typed || Convert.ToDouble(p.Get(owner), CultureInfo.InvariantCulture) != before;
            }
            return scrubbed;
        }
        if (p.Meta.Subtype == PropSubtype.Material)
        {
            var mats = MaterialLibrary.All.Select(m => m.Name).ToList();
            var cur = value as string;
            var idx = cur == null ? -1 : mats.IndexOf(cur);
            var ni = ui.Dropdown(w, id, idx, mats);
            if (ni != idx && ni >= 0) { p.Set(owner, mats[ni]); return true; }
            return false;
        }
        if (p.IsColor)
        {
            // Colours are stored as linear RGBA; the swatch and the hex text are the sRGB form.
            var c = (ColorRgba)value!;
            var (r8, g8, b8, _) = c.ToSrgb8();
            ui.P.FillRoundRect(w.TakeLeft(w.H * 1.6f), 3, new Col(r8, g8, b8));
            var hex = c.ToHex();
            if (ui.TextField(w.CutLeft(w.H * 1.6f + 4), id, ref hex)) { try { p.Set(owner, hex); return true; } catch (FormatException) { } }
            return false;
        }
        if (p.IsString && owner is Core.Features.IPropChoices pc && pc.ChoicesFor(p.Name) is { Count: > 0 } choices)
        {
            // Values from a fixed list (thread sizes of the chosen standard, hardware parts...).
            var ci = -1;
            var chosen = rules?.DialogShown(p.Name) ?? (string?)value;
            for (int i = 0; i < choices.Count; i++) if (string.Equals(choices[i], chosen, StringComparison.OrdinalIgnoreCase)) { ci = i; break; }
            // A list whose entries can be changed somewhere (a sheet metal Rule): a small button beside it goes there,
            // with the chosen entry.
            if ((owner as Core.Features.IPropChoiceEditor)?.ChoiceEditor(p.Name) is { } editor)
            {
                var br = new Rect(w.Right - w.H, w.Y, w.H, w.H);
                w = new Rect(w.X, w.Y, w.W - w.H - 4, w.H);
                if (ui.IconButton(br, "edit", editor.Tip, id: id + ":edit"))
                {
                    var args = new Dictionary<string, object?> { [editor.Argument] = chosen ?? "" };
                    _wb.Post(() => _wb.Call(editor.Operator, args, invoke: true));
                }
            }
            var ni = ui.Dropdown(w, id, ci, choices, p.Description, enabled: !readOnly);
            if (ni != ci && ni >= 0)
            {
                if (rules?.DialogSet(p.Name, choices[ni], typed: false) != true) p.Set(owner, choices[ni]);
                return true;
            }
            return false;
        }
        if (p.IsString)
        {
            var str = (string?)value ?? "";
            if (readOnly) { ui.P.TextIn(str, w.Inset(6, 0), ui.Theme.TextDim); return false; }
            if (ui.TextField(w, id, ref str) && str != (string?)value) { p.Set(owner, str); return true; }
            return false;
        }
        // Fallback: read-only text.
        ui.P.TextIn(p.Format(owner), w.Inset(6, 0), ui.Theme.TextDim);
        return false;
    }

    // ---------------- label scrubbing (Unity) ----------------

    /// <summary>A plain number with an optional unit ("20", "0 mm", "2.5in", "15 deg"): the only expressions a label drag edits.</summary>
    private static readonly Regex Literal = new(@"^\s*([-+]?(?:\d+\.?\d*|\.\d+))\s*([A-Za-z°""']*)\s*$", RegexOptions.Compiled);

    private string? _scrubId;
    private double _scrubValue, _scrubSens;
    private bool _scrubMoved, _scrubChanged;
    private float _scrubX;

    /// <summary>
    /// Dragging left/right on a property's label changes its number, as in Unity's inspector: the step per pixel grows with
    /// the size of the value (√|v| × 0.03, at least 0.03); Shift is 10× finer, Ctrl 10× coarser. Returns the value while
    /// a drag is under way (null otherwise); <paramref name="released"/> is set on the frame the drag ends.
    /// </summary>
    private double? Scrub(Rect label, string id, double current, bool integer, out bool released)
    {
        var ui = _wb.Ui;
        released = false;
        var (hov, held, _) = ui.Behavior(ui.Id(id + ":scrub"), label);
        if (hov || held) _wb.Platform.SetCursor(UiCursor.ResizeH);
        if (hov && ui.In.Pressed[0])
        {
            // This property's own box loses focus without committing its old text (which would undo the drag).
            if (ui.EditingText(id) != null || ui.EditingText(id + ":text") != null) ui.DropFocus();
            _scrubId = id; _scrubValue = current; _scrubX = ui.In.Mouse.X; _scrubMoved = false; _scrubChanged = false;
            _scrubSens = Math.Max(integer ? 0.1 : 0.03, Math.Sqrt(Math.Abs(current)) * 0.03);
        }
        if (_scrubId != id) return null;
        if (!held) { _scrubId = null; released = true; return _scrubMoved ? _scrubValue : null; }
        if (!_scrubMoved && Math.Abs(ui.In.Mouse.X - _scrubX) > 2) _scrubMoved = true;
        if (!_scrubMoved) return null;
        // Cursor hidden and held in place from here on, so the drag does not stop at the edge of the screen.
        ui.HoldMouseEndless();
        _scrubFactor = ui.In.Shift ? 0.1 : ui.In.Ctrl ? 10 : 1;
        _scrubValue += ui.In.MouseDelta.X * _scrubSens * _scrubFactor;
        _wb.RequestRedraw();
        return _scrubValue;
    }

    private double _scrubFactor = 1;

    /// <summary>The scrubbed number rounded to the step size (0.03 per pixel → 2 decimals).</summary>
    private string FormatScrub(double v)
    {
        var step = _scrubSens * _scrubFactor;
        var decimals = (int)Math.Clamp(Math.Ceiling(-Math.Log10(step)), 0, 4);
        var r = Math.Round(v, decimals);
        if (r == 0) r = 0; // no "-0"
        return r.ToString("0." + new string('#', Math.Max(decimals, 0)), CultureInfo.InvariantCulture).TrimEnd('.');
    }

    /// <summary>
    /// Whether a scrub step counts as a change for the caller: every step in command dialogs (their edits are live
    /// previews), but only once at the end elsewhere, where a change is an undo step.
    /// </summary>
    private bool ScrubReport(bool movedThisFrame, bool released)
    {
        if (LiveDelay > 0) return movedThisFrame;
        if (released && _scrubChanged) { _scrubChanged = false; return true; }
        return false;
    }

    /// <summary>Evaluates typed text against the design's parameters (used to give bare numbers the display unit).</summary>
    private Quantity EvaluateQuantity(string text) =>
        (_wb.Session.Result?.Parameters ?? Core.Eval.ParameterTable.Build(_wb.Session.Doc)).EvaluateQuantity(text);

    private string? FormatValue(RnaProperty p, Expr e)
    {
        if (double.IsNaN(e.Value)) return null;
        return p.UnitKind switch
        {
            UnitKind.Length => UnitText.FormatLength(e.Value, _wb.Session.Doc.DisplayLengthUnit),
            UnitKind.Angle => Units.Format(e.Value, "deg", 2),
            _ => Math.Round(e.Value, 4).ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    /// <summary>"IsoLeft" → "Iso Left": a space before each capital that follows a non-capital.</summary>
    public static string RnaDisplay(string enumName) => RnaPropertyHumanize(enumName);
    private static string RnaPropertyHumanize(string s)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && char.IsUpper(s[i]) && !char.IsUpper(s[i - 1])) sb.Append(' ');
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    /// <summary>Selection chip: shows what is selected for the input; click to make it the active input; × clears.</summary>
    private bool DrawSelectionChip(Layout l, object owner, RnaProperty p, string id)
    {
        var ui = _wb.Ui; var t = ui.Theme;
        var (_, w) = l.PropRow(p.Label);
        var value = p.Get(owner);
        int count = value switch
        {
            IList list => list.Count,
            PlaneRef or AxisRef => 1,
            Core.Features.PathRef pr => pr.CurveIds.Count + pr.Edges.Count,
            null => 0,
            _ => 1,
        };
        string text = value switch
        {
            PlaneRef pr => pr.ToString(),
            AxisRef ar => ar.ToString(),
            _ => count == 0 ? "Select" : $"{count} selected",
        };
        // Only one chip is active at a time; viewport picks go to it (see Workbench.OnSelectionChanged).
        bool active = ActiveSelectionProp?.Name == p.Name;
        var uid = ui.Id(id + ":chip");
        var (hov, _, clicked) = ui.Behavior(uid, w);
        var bg = active ? t.Accent : hov ? t.ButtonHover : t.Button;
        ui.P.FillRoundRect(w, t.Rounding, bg);
        ui.P.StrokeRoundRect(w, t.Rounding, 1, active ? t.Accent : t.ButtonBorder);
        Icons.Draw(ui.P, "select", new Rect(w.X + 4, w.CenterY - 8, 16, 16), active ? Col.White : t.IconColor);
        ui.P.TextIn(text, new Rect(w.X + 24, w.Y, w.W - 48, w.H), active ? t.TextOnAccent : count == 0 ? t.TextDim : t.Text);
        bool changed = false;
        if (count > 0 && value is IList || value is Core.Features.PathRef { IsEmpty: false })
        {
            var xr = new Rect(w.Right - 22, w.CenterY - 9, 18, 18);
            Icons.Draw(ui.P, "close", xr.Inset(2), active ? Col.White : t.TextDim);
            // A click on the × (inside the chip's own click) clears the input to a new empty value of its type.
            if (clicked && xr.Inset(-2).Contains(ui.In.Mouse))
            {
                p.Set(owner, Activator.CreateInstance(p.Type));
                clicked = false; changed = true;
                ActiveSelectionProp = p;
                _wb.SelectionInputChanged();
            }
        }
        if (clicked) { ActiveSelectionProp = p; _wb.SelectionInputChanged(); }
        ui.SetTooltip(uid, p.Description.Length > 0 ? p.Description : $"Click, then pick {p.Label.ToLowerInvariant()} in the viewport", w);
        return changed;
    }
}
