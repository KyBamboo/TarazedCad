using System.Globalization;
using System.Text;

namespace TarazedCad.UI.Toolkit;

[Flags]
public enum Mods { None = 0, Shift = 1, Ctrl = 2, Alt = 4, Super = 8 }

/// <summary>A key press delivered to the UI (key names are toolkit-neutral: "A", "Enter", "Left", "F3", ...).</summary>
public readonly record struct KeyPress(string Key, Mods Mods, bool Repeat)
{
    public bool Is(string key, Mods mods = Mods.None) => string.Equals(Key, key, StringComparison.OrdinalIgnoreCase) && Mods == mods;
    /// <summary>Chord text like "Ctrl+Shift+S" (matches UiRegistry chords).</summary>
    public string Chord
    {
        get
        {
            var sb = new StringBuilder();
            if ((Mods & Mods.Ctrl) != 0) sb.Append("Ctrl+");
            if ((Mods & Mods.Shift) != 0) sb.Append("Shift+");
            if ((Mods & Mods.Alt) != 0) sb.Append("Alt+");
            sb.Append(Key.Length == 1 ? Key.ToUpperInvariant() : Key);
            return sb.ToString();
        }
    }
}

/// <summary>Input snapshot for one UI frame.</summary>
/// <remarks>
/// Filled by the host's input bridge before each frame. Positions are logical pixels from the window's top-left.
/// The button arrays are indexed 0 = left, 1 = right, 2 = middle: <see cref="Down"/> is the held state, while
/// <see cref="Pressed"/> and <see cref="Released"/> are edges that are true only in the frame the change happened.
/// Widgets "consume" input by clearing it (wheel, keys) or setting the Consumed flags, so a widget drawn later in the
/// frame, or the 3D viewport underneath, does not act on it a second time.
/// </remarks>
public sealed class UiInput
{
    public Vec2f Mouse;
    public Vec2f MouseDelta;
    public readonly bool[] Down = new bool[3];
    public readonly bool[] Pressed = new bool[3];
    public readonly bool[] Released = new bool[3];
    /// <summary>Set with the second left press within 0.4 s and 6 px of the first (worked out by the host).</summary>
    public bool DoubleClick;
    public float WheelX, WheelY;
    public Mods Mods;
    /// <summary>
    /// The modifier keys that were down at the moment a mouse button went down this frame. A frame reads the keys as
    /// they are when it is drawn, which can be after a quick Ctrl+click has already let go of Ctrl (a slow frame, or
    /// a click sent by a program); the press itself says what was held, and the frame's keys include it.
    /// </summary>
    public Mods PressedMods;
    public readonly List<KeyPress> Keys = new();
    /// <summary>Characters typed this frame (already translated by the keyboard layout), for text fields.</summary>
    public readonly StringBuilder Text = new();
    /// <summary>Clock in seconds; used for double clicks, tooltip delay, caret blink and toast lifetimes.</summary>
    public double Time;
    /// <summary>Set when a widget consumed the mouse this frame (stops viewport navigation underneath).</summary>
    public bool MouseConsumed;
    public bool KeyboardConsumed;

    public bool Shift => (Mods & Mods.Shift) != 0;
    public bool Ctrl => (Mods & Mods.Ctrl) != 0;
    public bool Alt => (Mods & Mods.Alt) != 0;
    public bool AnyPressed => Pressed[0] || Pressed[1] || Pressed[2];

    public void BeginFrame()
    {
        for (int i = 0; i < 3; i++) { Pressed[i] = false; Released[i] = false; }
        PressedMods = Mods.None;
        DoubleClick = false; WheelX = WheelY = 0; MouseDelta = new Vec2f(0, 0);
        Keys.Clear(); Text.Clear(); MouseConsumed = false; KeyboardConsumed = false;
    }

    /// <summary>Takes a key press out of the queue (so only one handler acts on it).</summary>
    public bool TakeKey(string key, Mods mods = Mods.None)
    {
        for (int i = 0; i < Keys.Count; i++)
            if (Keys[i].Is(key, mods)) { Keys.RemoveAt(i); KeyboardConsumed = true; return true; }
        return false;
    }
}

public enum ButtonStyle { Normal, Primary, Flat, Toolbar, Tab, Menu, Danger }

/// <summary>A popup menu entry.</summary>
public sealed record MenuEntry(string Label, Action? OnClick = null, string? Icon = null, string? Shortcut = null, bool Enabled = true, bool Checked = false, bool IsSeparator = false, IReadOnlyList<MenuEntry>? Children = null, string? Tooltip = null)
{
    public static MenuEntry Separator => new("", IsSeparator: true);
}

/// <summary>
/// Immediate-mode widget core (Blender's UI handlers + ImGui-style ids). Widgets are drawn and processed in
/// one call; layers (base, floating panels, popups) resolve overlap using last frame's rectangles.
/// </summary>
/// <remarks>
/// <para>
/// How immediate mode works here. The toolkit keeps no tree of widget objects. Each frame the host calls
/// <see cref="BeginFrame"/>, then <c>Workbench.Frame</c> redraws the whole window from code, top to bottom, then
/// <see cref="EndFrame"/>. A call such as <c>if (ui.Button(rect, "OK")) ...</c> draws the button and, in the same call,
/// tests this frame's mouse input against its rectangle; it returns true on the frame the click completes, so the caller
/// acts on it right there. This is the model of Dear ImGui (and of Blender's own UI code).
/// </para>
/// <para>
/// Identity and state. A widget is known by a 32-bit hash of a string id (<see cref="Id(string)"/>), seeded by the top
/// of the id stack so the same label inside different <see cref="PushId(string)"/> scopes gives different ids. The few
/// things that must survive from one frame to the next live in fields and dictionaries keyed by that hash: the widget
/// under the mouse (<see cref="Hot"/>), the one holding a mouse button (<see cref="Active"/>), the text field that has
/// the keyboard (<see cref="Focus"/>), scroll offsets, open popups. The values being edited (a distance, a checkbox's
/// bool) stay in the caller's own data and are passed in by <c>ref</c> or returned, every frame.
/// </para>
/// <para>
/// Overlap. Widgets are processed in drawing order, so one drawn early cannot know that a floating panel drawn later
/// covers it. Layers solve this: a floating panel calls <see cref="Block"/> with its rectangle and layer number (Drawing
/// panel 10, feature dialog 50, modal panels 90, file browser 95, popups 100), and in the next frame
/// <see cref="IsMouseOver"/> ignores the mouse for widgets on lower layers under that rectangle. The one-frame lag is
/// not noticeable.
/// </para>
/// <para>
/// Redraw. The host renders only when there was input or a redraw was asked for; widgets that change on their own
/// (caret blink, tooltip delay, open menus) set <see cref="NeedsRedraw"/>.
/// </para>
/// </remarks>
public sealed class Ui
{
    public Ui(IPainter painter, Theme theme) { P = painter; Theme = theme; }

    public IPainter P { get; set; }
    public Theme Theme { get; set; }
    public UiInput In { get; } = new();
    /// <summary>Clipboard bridge (set by the window).</summary>
    public Func<string?> GetClipboard { get; set; } = () => null;
    public Action<string> SetClipboard { get; set; } = _ => { };
    /// <summary>Evaluates number-field text (expressions with units); returns base value or throws.</summary>
    public Func<string, NumberFormat, double>? EvaluateNumber { get; set; }

    /// <summary>Id of the widget the mouse was over in the last frame (0 = none); drives hover tooltips.</summary>
    public uint Hot { get; private set; }
    /// <summary>Id of the widget that took the mouse press and keeps it until release (a drag, a held button).</summary>
    public uint Active { get; private set; }
    /// <summary>Id of the text field that has the keyboard (0 = none).</summary>
    public uint Focus { get; private set; }
    /// <summary>Layer the widgets drawn now belong to (0 = base); callers raise it around floating panels.</summary>
    public int Layer { get; set; }
    public bool NeedsRedraw { get; set; }

    private readonly Stack<uint> _idStack = new();
    private readonly List<(Rect Rect, int Layer)> _blockersLast = new(), _blockersNow = new();
    private uint _hotNext;
    private string? _tooltip; private uint _tooltipId; private double _hoverStart; private Vec2f _tooltipAnchor;
    private readonly List<Popup> _popups = new();
    private readonly List<Action> _deferred = new();

    // ---------------- frame ----------------

    /// <summary>
    /// A drag asked this frame for the endless mouse: the cursor hidden and held in place, so the drag can go on past
    /// the edge of the screen. The host passes it to the window after each frame. Such a drag must go by
    /// <see cref="UiInput.MouseDelta"/>, because the mouse position no longer changes.
    /// </summary>
    public bool EndlessMouseWanted { get; private set; }

    /// <summary>Asks for the endless mouse for this frame (see <see cref="EndlessMouseWanted"/>); call it every frame of the drag.</summary>
    public void HoldMouseEndless() => EndlessMouseWanted = true;

    public void BeginFrame()
    {
        EndlessMouseWanted = false;
        _hotNext = 0;
        TextEndKey = null;
        _focusDrawn = false;
        // (Tab to the next field lasts the frame it was pressed in; Shift+Tab to the one before is taken up in the next.)
        _tabOn = null; _fieldBefore = null;
        _tabBack = _tabBackNext; _tabBackNext = 0;
        // The rectangles blocked while drawing the last frame become the ones hit tests use in this frame; open popups
        // always block, on the top layer.
        _blockersLast.Clear(); _blockersLast.AddRange(_blockersNow); _blockersNow.Clear();
        // (A submenu blocks what lies under it as its menu does: otherwise a click on a submenu entry that happens
        // to lie over a button also presses that button, which then opens its own menu in the entry's place.)
        foreach (var p in _popups)
            for (var open = p; open != null; open = open.Child) _blockersLast.Add((open.Rect, 100));
        _idStack.Clear();
        Layer = 0;
    }

    public void EndFrame()
    {
        // Deferred layers (floating panels) then popups then tooltip.
        foreach (var d in _deferred.ToList()) d();
        _deferred.Clear();
        DrawPopups();
        // Hover moved to another widget: restart the tooltip delay.
        if (Hot != _hotNext) { Hot = _hotNext; _hoverStart = In.Time; _tooltip = null; }
        // Safety release: the widget that held the mouse was not drawn this frame (its panel closed), so nothing saw the
        // button come up.
        if (Active != 0 && !In.Down[0] && !In.Down[1] && !In.Down[2] && !_activeKeepAlive) Active = 0;
        _activeKeepAlive = false;
        DrawTooltip();
        // A left press anywhere other than the focused field commits that field. The field has already been drawn this
        // frame, so CommitFocus parks its text in _pendingCommit and the field returns it on the next frame.
        if (In.Pressed[0] && Focus != 0 && !_focusTouched) { CommitFocus?.Invoke(); Focus = 0; CommitFocus = null; }
        // A focused field that was not drawn this frame went away with its panel or dialog (closed by a shortcut, a
        // timeline edit, an undo...): drop the focus, otherwise it keeps swallowing every keyboard shortcut.
        else if (Focus != 0 && _edit != null && !_focusDrawn && !_focusTouched) { Focus = 0; _edit = null; CommitFocus = null; }
        _focusTouched = false;
    }

    /// <summary>
    /// The key that ended text editing in a field this frame ("Enter", "KeypadEnter", "Escape" or "Tab"), or null. Lets
    /// a dialog treat Enter in a value box as OK and Escape as Cancel, as Fusion does, instead of only committing the box.
    /// </summary>
    public string? TextEndKey { get; private set; }
    private bool _focusDrawn;

    private bool _activeKeepAlive;
    private bool _focusTouched;
    /// <summary>Called when the focused text field loses focus by clicking elsewhere.</summary>
    private Action? CommitFocus;

    /// <summary>Runs drawing code after the base layer (floating panels, overlays).</summary>
    public void Defer(Action a) => _deferred.Add(a);

    /// <summary>Registers a rectangle that blocks input to lower layers (e.g. a floating panel) for the next frame.</summary>
    public void Block(Rect r, int layer) => _blockersNow.Add((r, layer));

    public bool HasPopups => _popups.Count > 0;

    // ---------------- ids ----------------

    /// <summary>
    /// Widget id of a string: 32-bit FNV-1a over its UTF-16 characters, starting from the id on top of the
    /// <see cref="PushId(string)"/> stack (or the FNV offset basis). 0 means "no widget", so a hash of 0 becomes 1.
    /// </summary>
    public uint Id(string s)
    {
        uint h = _idStack.Count > 0 ? _idStack.Peek() : 2166136261;
        foreach (var c in s) { h ^= c; h *= 16777619; }
        return h == 0 ? 1 : h;
    }

    public uint Id(string s, int index) => Id(s + "#" + index.ToString(CultureInfo.InvariantCulture));
    public void PushId(string s) => _idStack.Push(Id(s));
    public void PushId(int i) => _idStack.Push(Id("#" + i));
    public void PopId() => _idStack.Pop();

    // ---------------- hit testing ----------------

    /// <summary>True when the mouse is over r and no higher layer (floating panel, popup) covers it.</summary>
    public bool IsMouseOver(Rect r)
    {
        if (!r.Contains(In.Mouse)) return false;
        if (!P.CurrentClip.Contains(In.Mouse)) return false;
        foreach (var (br, layer) in _blockersLast)
            if (layer > Layer && br.Contains(In.Mouse)) return false;
        return true;
    }

    /// <summary>Basic press/release button behaviour. Returns (hovered, held, clicked).</summary>
    public (bool Hovered, bool Held, bool Clicked) Behavior(uint id, Rect r, int button = 0)
    {
        // While another widget holds the mouse (a drag in progress) nothing else highlights or takes the press.
        // A press makes this widget Active; a click is the release that follows while the mouse is still over it,
        // so pressing on a button and sliding off before releasing cancels it.
        var hovered = IsMouseOver(r) && (Active == 0 || Active == id);
        if (hovered) _hotNext = id;
        bool clicked = false;
        if (hovered && In.Pressed[button]) { Active = id; In.MouseConsumed = true; }
        var held = Active == id && In.Down[button];
        if (Active == id)
        {
            In.MouseConsumed = true;
            if (In.Released[button]) { if (hovered) clicked = true; Active = 0; }
        }
        return (hovered, held, clicked);
    }

    public void SetTooltip(uint id, string? text, Rect anchor)
    {
        // Empty or whitespace-only tooltips show nothing (no empty box).
        if (string.IsNullOrWhiteSpace(text) || Hot != id || Active != 0) return;
        _tooltip = text.Trim(); _tooltipId = id; _tooltipAnchor = new Vec2f(anchor.X, anchor.Bottom + 4); _tooltipAbove = anchor.Y - 4;
        _tooltipInPopup = _drawingPopups;
    }

    private bool _drawingPopups, _tooltipInPopup;
    /// <summary>Top of the hovered item less a gap: where a tooltip goes when there is no room below it.</summary>
    private float _tooltipAbove;

    private void DrawTooltip()
    {
        if (string.IsNullOrWhiteSpace(_tooltip) || Hot != _tooltipId || In.Time - _hoverStart < 0.55) { if (_tooltip != null) NeedsRedraw = true; return; }
        // No tooltip over a press or a drag: it would hang there, unmoving, while the thing is dragged.
        if (Active != 0) return;
        // An open menu hides the tooltips of what is under it (the button that opened it would cover its first entry).
        if (_popups.Count > 0 && !_tooltipInPopup) return;
        var maxW = 340f;
        var h = P.TextWrapped(_tooltip, new Rect(0, 0, maxW, 1000), Theme.TooltipText, FontSize.Small, draw: false);
        var w = Math.Min(maxW, _tooltip.Split('\n').Max(l => P.MeasureText(l, FontSize.Small).X)) + 14;
        var clip = P.CurrentClip;
        var x = Math.Max(clip.X + 4, Math.Min(_tooltipAnchor.X, clip.Right - w - 4));
        var y = _tooltipAnchor.Y;
        // No room below (the timeline, the status bar): show it above the item instead of cut off by the window edge.
        if (y + h + 10 > clip.Bottom - 4) y = Math.Max(clip.Y + 4, _tooltipAbove - (h + 10));
        var r = new Rect(x, y, w, h + 10);
        P.Shadow(r, 4, 8, Theme.Shadow);
        P.FillRoundRect(r, 4, Theme.Tooltip);
        P.StrokeRoundRect(r, 4, 1, Theme.PanelBorder);
        P.TextWrapped(_tooltip, new Rect(x + 7, y + 5, w - 14, h), Theme.TooltipText, FontSize.Small);
    }

    // ---------------- basic drawing helpers ----------------

    public void Label(Rect r, string text, Col? color = null, HAlign align = HAlign.Left, FontSize size = FontSize.Normal) =>
        P.TextIn(text, r, color ?? Theme.Text, align, size);

    public void Icon(Rect r, string icon, Col? color = null, bool disabled = false) => Icons.Draw(P, icon, r, color ?? Theme.IconColor, disabled);

    // ---------------- buttons ----------------

    /// <summary>
    /// Push button; returns true in the frame it is clicked. Its id comes from the label and icon, so two buttons with
    /// the same text in one id scope need <paramref name="idOverride"/> (or <see cref="PushId(string)"/>) to stay apart.
    /// </summary>
    public bool Button(Rect r, string label, string? icon = null, ButtonStyle style = ButtonStyle.Normal, bool enabled = true, string? tooltip = null, bool selected = false, string? idOverride = null)
    {
        var id = Id(idOverride ?? ("btn:" + label + icon));
        var (hov, held, clicked) = enabled ? Behavior(id, r) : (false, false, false);
        if (!enabled && tooltip != null && IsMouseOver(r)) _hotNext = id; // a disabled button still shows its tooltip
        var t = Theme;
        Col bg, fg = enabled ? t.Text : t.TextDisabled, border = t.ButtonBorder;
        switch (style)
        {
            case ButtonStyle.Primary:
                bg = held ? t.Accent.Darken(0.15f) : hov ? t.AccentHover : t.Accent; fg = t.TextOnAccent; border = bg; break;
            case ButtonStyle.Danger:
                bg = held ? t.Error.Darken(0.15f) : hov ? t.Error.Lighten(0.15f) : t.Error; fg = Col.White; border = bg; break;
            case ButtonStyle.Flat:
            case ButtonStyle.Toolbar:
            case ButtonStyle.Menu:
                bg = selected ? t.RowSelected : held ? t.ButtonPressed : hov ? t.ButtonHover : Col.Transparent; border = Col.Transparent; break;
            case ButtonStyle.Tab:
                bg = selected ? t.Button : hov ? t.ButtonHover : Col.Transparent; border = selected ? t.PanelBorder : Col.Transparent; break;
            default:
                bg = selected ? t.ButtonPressed : held ? t.ButtonPressed : hov ? t.ButtonHover : t.Button; break;
        }
        if (!bg.IsTransparent) P.FillRoundRect(r, t.Rounding, bg);
        if (!border.IsTransparent) P.StrokeRoundRect(r, t.Rounding, 1, border);
        if (style == ButtonStyle.Tab && selected) P.FillRect(new Rect(r.X + 4, r.Bottom - 2.5f, r.W - 8, 2.5f), t.Accent);

        if (style == ButtonStyle.Toolbar && icon != null)
        {
            // Big icon above a small label (Fusion toolbar).
            var isz = Math.Min(r.H - 18, 30);
            Icons.Draw(P, icon, new Rect(r.CenterX - isz / 2, r.Y + 3, isz, isz), t.IconColor, !enabled);
            if (label.Length > 0) P.TextIn(label, new Rect(r.X, r.Bottom - 16, r.W, 14), fg, HAlign.Center, FontSize.Small);
        }
        else
        {
            var content = r.Inset(6, 0);
            float iconSize = Math.Min(r.H - 6, 18);
            if (icon != null && label.Length == 0)
                Icons.Draw(P, icon, new Rect(r.CenterX - iconSize / 2, r.CenterY - iconSize / 2, iconSize, iconSize), style == ButtonStyle.Primary ? Col.White : t.IconColor, !enabled);
            else
            {
                var tw = P.MeasureText(label).X + (icon != null ? iconSize + 5 : 0);
                float x = style is ButtonStyle.Menu or ButtonStyle.Flat ? content.X : Math.Max(content.X, r.CenterX - tw / 2);
                if (icon != null)
                {
                    Icons.Draw(P, icon, new Rect(x, r.CenterY - iconSize / 2, iconSize, iconSize), style == ButtonStyle.Primary ? Col.White : t.IconColor, !enabled);
                    x += iconSize + 5;
                }
                P.TextIn(label, new Rect(x, r.Y, content.Right - x, r.H), fg);
            }
        }
        SetTooltip(id, tooltip, r);
        return clicked;
    }

    public bool IconButton(Rect r, string icon, string? tooltip = null, bool selected = false, bool enabled = true, Col? tint = null, string? id = null)
    {
        var uid = Id(id ?? ("ibtn:" + icon + tooltip));
        var (hov, held, clicked) = enabled ? Behavior(uid, r) : (false, false, false);
        if (selected || hov || held) P.FillRoundRect(r, Theme.Rounding, selected ? Theme.RowSelected : held ? Theme.ButtonPressed : Theme.ButtonHover);
        var s = Math.Min(r.W, r.H) - 6;
        Icons.Draw(P, icon, new Rect(r.CenterX - s / 2, r.CenterY - s / 2, s, s), tint ?? Theme.IconColor, !enabled);
        SetTooltip(uid, tooltip, r);
        return clicked;
    }

    public bool Checkbox(Rect r, string label, ref bool value, string? tooltip = null, bool enabled = true)
    {
        var id = Id("chk:" + label);
        var (hov, _, clicked) = enabled ? Behavior(id, r) : (false, false, false);
        if (clicked) value = !value;
        var box = new Rect(r.X + 1, r.CenterY - 7, 14, 14);
        P.FillRoundRect(box, 3, value ? Theme.Accent : hov ? Theme.FieldHover : Theme.Field);
        P.StrokeRoundRect(box, 3, 1, value ? Theme.Accent : Theme.FieldBorder);
        // (A white tick drawn here: the "check" icon has a fixed green of its own, which does not show on the accent.)
        if (value)
        {
            Span<Vec2f> tick = stackalloc[] { new Vec2f(box.X + 3.2f, box.CenterY + 0.3f), new Vec2f(box.X + 5.9f, box.Bottom - 3.8f), new Vec2f(box.Right - 3, box.Y + 3.8f) };
            P.Polyline(tick, 1.7f, Col.White);
        }
        if (label.Length > 0) P.TextIn(label, new Rect(box.Right + 6, r.Y, r.W - 22, r.H), enabled ? Theme.Text : Theme.TextDisabled);
        SetTooltip(id, tooltip, r);
        return clicked;
    }

    /// <summary>Segmented toggle (one of several options).</summary>
    public int Segmented(Rect r, string id, int index, IReadOnlyList<string> labels)
    {
        var w = r.W / labels.Count;
        for (int i = 0; i < labels.Count; i++)
        {
            var cr = new Rect(r.X + i * w, r.Y, w, r.H);
            var uid = Id(id, i);
            var (hov, _, clicked) = Behavior(uid, cr);
            var corners = labels.Count == 1 ? Corners.All : i == 0 ? Corners.Left : i == labels.Count - 1 ? Corners.Right : Corners.None;
            P.FillRoundRect(cr, Theme.Rounding, i == index ? Theme.Accent : hov ? Theme.ButtonHover : Theme.Button, corners);
            P.StrokeRoundRect(cr, Theme.Rounding, 1, i == index ? Theme.Accent : Theme.ButtonBorder, corners);
            P.TextIn(labels[i], cr, i == index ? Theme.TextOnAccent : Theme.Text, HAlign.Center, FontSize.Small);
            if (clicked) index = i;
        }
        return index;
    }

    // ---------------- text editing ----------------

    /// <summary>
    /// Editing state of the one focused text field. <see cref="Cursor"/> and <see cref="Anchor"/> are character
    /// indices (0 = before the first character); the selection is the range between them, empty when they are equal.
    /// </summary>
    private sealed class TextEdit
    {
        public uint Id;
        public StringBuilder Buf = new();
        public int Cursor, Anchor;
        /// <summary>Horizontal scroll in pixels that keeps the caret visible in a field narrower than its text.</summary>
        public float Scroll;
        /// <summary>Text as of the last frame and when it last changed (live updates while typing).</summary>
        public string? Seen;
        public double ChangedAt = double.NegativeInfinity;
        /// <summary>Text last handed to the caller (on focus: the initial text).</summary>
        public string? Delivered;
    }

    private TextEdit? _edit;

    /// <summary>Whether a text field currently has keyboard focus.</summary>
    public bool IsEditingText => Focus != 0 && _edit != null;
    /// <summary>True when the field with this id was left by a click elsewhere last frame and its text is about to be handed back to it (see TextField).</summary>
    public bool CommitPending(string id) => _pendingCommit is { } p && p.Id == Id(id);

    /// <summary>
    /// Keeps the focused text field focused through this frame's mouse press — a press on the drag handle of the panel the
    /// field sits in — instead of committing the field as a click elsewhere does.
    /// </summary>
    public void KeepFocus() => _focusTouched = true;

    /// <summary>The text being typed in the field with this id while it has keyboard focus, else null.</summary>
    public string? EditingText(string id)
    {
        var uid = Id(id);
        return Focus == uid && _edit != null && _edit.Id == uid ? _edit.Buf.ToString() : null;
    }

    /// <summary>
    /// Replaces the text of the focused field with this id and selects it (so typing still replaces it): a value box that
    /// follows the mouse until something is typed. Does nothing when that field is not focused.
    /// </summary>
    public void ReplaceEditingText(string id, string text)
    {
        var uid = Id(id);
        if (Focus != uid || _edit == null || _edit.Id != uid) return;
        _edit.Buf.Clear().Append(text);
        _edit.Anchor = 0; _edit.Cursor = text.Length; _edit.Scroll = 0;
    }

    /// <summary>Takes keyboard focus away from the focused text field without committing what was typed.</summary>
    public void DropFocus() { Focus = 0; _edit = null; CommitFocus = null; }

    /// <summary>Focuses the text field with this id (e.g. to start editing on double-click).</summary>
    public void FocusText(string id, string initial, bool selectAll = true)
    {
        var uid = Id(id);
        // (Whoever asks for a field by name has its own idea of where Tab goes: the sketch tools' value boxes.)
        _tabOn = null; _tabBack = _tabBackNext = 0;
        Focus = uid;
        _edit = new TextEdit { Id = uid, Buf = new StringBuilder(initial), Cursor = initial.Length, Anchor = selectAll ? 0 : initial.Length };
        _focusTouched = true;
    }

    /// <summary>
    /// Single-line text field. Returns true when the edit is committed (Enter, Tab or focus loss) and puts the
    /// result in <paramref name="text"/>. Escape cancels. With <paramref name="liveDelay"/> &gt; 0 it also returns the
    /// text, still editing, once typing has paused that many seconds (live preview of a value being typed).
    /// </summary>
    public bool TextField(Rect r, string id, ref string text, string? placeholder = null, bool mono = false, bool autoFocus = false, Col? textColor = null, string? display = null, double liveDelay = 0)
    {
        var uid = Id(id);
        if (_pendingCommit is { } pend && pend.Id == uid && Focus != uid)
        {
            // Focus moved elsewhere last frame: deliver the edited text as a commit.
            text = pend.Text; _pendingCommit = null;
            P.FillRoundRect(r, Theme.Rounding, Theme.Field);
            P.StrokeRoundRect(r, Theme.Rounding, 1, Theme.FieldBorder);
            P.TextIn(text, r.Inset(6, 0), textColor ?? Theme.Text, HAlign.Left, FontSize.Normal, mono);
            return true;
        }
        var (hov, _, _) = Behavior(uid, r);
        bool focused = Focus == uid;
        // Taking focus copies the caller's text into the edit buffer with all of it selected; the caller's string is
        // only replaced when the edit is committed, so Escape leaves it untouched.
        // Tab in the field above this one, or Shift+Tab in the one below: see where a field commits, further down.
        bool tabbed = !focused && ((_tabOn is { } above && SameColumn(above, r) && r.Y > above.Y) || _tabBack == uid);
        if (tabbed) { _tabOn = null; _tabBack = 0; }
        if (!focused && (tabbed || autoFocus || (hov && In.Pressed[0])))
        {
            // Moving straight from one field to another commits the first one's edit (its text is parked and handed
            // back when that field is next drawn), instead of dropping it.
            if (Focus != 0 && Focus != uid) CommitFocus?.Invoke();
            Focus = uid; focused = true; _focusTouched = true;
            _edit = new TextEdit { Id = uid, Buf = new StringBuilder(text), Cursor = text.Length, Anchor = 0 };
        }
        bool committed = false;
        var t = Theme;
        P.FillRoundRect(r, t.Rounding, focused ? t.Field : hov ? t.FieldHover : t.Field);
        P.StrokeRoundRect(r, t.Rounding, focused ? 1.5f : 1, focused ? t.FieldFocus : t.FieldBorder);
        var inner = r.Inset(6, 0);
        P.PushClip(inner);
        if (focused && _edit != null && _edit.Id == uid)
        {
            _focusTouched |= In.Pressed[0] && hov;
            _focusDrawn = true;
            var e = _edit;
            var commit = HandleTextKeys(e, out var cancel);
            // Mouse placement.
            if (hov && In.Pressed[0])
            {
                e.Cursor = CaretFromX(e, In.Mouse.X - inner.X + e.Scroll, mono);
                if (!In.Shift) e.Anchor = e.Cursor;
                _activeKeepAlive = true;
            }
            else if (Active == uid && In.Down[0])
            {
                e.Cursor = CaretFromX(e, In.Mouse.X - inner.X + e.Scroll, mono);
            }
            var s = e.Buf.ToString();
            // Scroll just enough to keep the caret inside the visible part of the field.
            var caretX = P.MeasureText(s[..e.Cursor], FontSize.Normal, mono).X;
            if (caretX - e.Scroll > inner.W - 2) e.Scroll = caretX - inner.W + 2;
            if (caretX - e.Scroll < 0) e.Scroll = caretX;
            var lh = P.LineHeight(FontSize.Normal, mono);
            var ty = r.Y + (r.H - lh) / 2;
            if (e.Anchor != e.Cursor)
            {
                int a = Math.Min(e.Anchor, e.Cursor), b = Math.Max(e.Anchor, e.Cursor);
                var x0 = P.MeasureText(s[..a], FontSize.Normal, mono).X; var x1 = P.MeasureText(s[..b], FontSize.Normal, mono).X;
                P.FillRect(new Rect(inner.X + x0 - e.Scroll, ty, x1 - x0, lh), t.SelectionBg);
            }
            P.Text(s, inner.X - e.Scroll, ty, textColor ?? t.Text, FontSize.Normal, mono);
            // Caret blinks once a second (shown for the first half); the field keeps asking for frames meanwhile.
            if (((int)(In.Time * 2)) % 2 == 0) P.FillRect(new Rect(inner.X + caretX - e.Scroll, ty, 1.5f, lh), t.Text);
            NeedsRedraw = true;
            // Seen/ChangedAt time the last keystroke; Delivered is what the caller last received, so a live update is
            // sent once per pause rather than every frame.
            e.Delivered ??= text;
            if (e.Seen == null) e.Seen = s;
            else if (e.Seen != s) { e.Seen = s; e.ChangedAt = In.Time; }
            if (cancel) { Focus = 0; _edit = null; CommitFocus = null; }
            else if (commit)
            {
                text = s; committed = true; Focus = 0; _edit = null; CommitFocus = null;
                // Tab goes on to the next field of the same form, Shift+Tab back to the one before. This toolkit
                // draws every frame afresh and keeps no list of its fields, so "the same form" is told by eye: a
                // field drawn at the same left edge and the same width, which is how the rows of a dialog or of
                // the Properties panel are laid out. The next one is drawn later this same frame and takes the
                // focus as it is drawn; the one before has been drawn already and takes it next frame. Lists and
                // tick boxes between two fields are passed over. After the last field Tab only commits, as before.
                if (TextEndKey == "Tab")
                {
                    if (!In.Shift) _tabOn = r;
                    else if (_fieldBefore is { } before && SameColumn(before.R, r)) _tabBackNext = before.Id;
                }
            }
            else
            {
                // Still editing: arm the click-elsewhere commit (see EndFrame) with the text as it stands now.
                var current = s;
                CommitFocus = () => { _pendingCommit = (uid, current); };
                if (liveDelay > 0 && s != e.Delivered && In.Time - e.ChangedAt >= liveDelay)
                {
                    e.Delivered = s;
                    text = s;
                    committed = true;
                }
            }
        }
        else
        {
            var shown = display ?? text;
            if (shown.Length == 0 && placeholder != null) P.TextIn(placeholder, inner, t.TextDisabled, HAlign.Left, FontSize.Normal, mono);
            else P.TextIn(shown, inner, textColor ?? t.Text, HAlign.Left, FontSize.Normal, mono);
        }
        P.PopClip();
        _fieldBefore = (uid, r);
        return committed;
    }

    private (uint Id, string Text)? _pendingCommit;
    /// <summary>Tab traversal between text fields: see where a field commits in <see cref="TextField"/>.</summary>
    private Rect? _tabOn;
    private (uint Id, Rect R)? _fieldBefore;
    private uint _tabBack, _tabBackNext;
    private static bool SameColumn(Rect a, Rect b) => Math.Abs(a.X - b.X) < 1.5f && Math.Abs(a.W - b.W) < 1.5f;

    /// <summary>
    /// Caret index nearest to <paramref name="x"/> (pixels from the text start); measures every prefix, which is
    /// cheap enough for one-line fields.
    /// </summary>
    private int CaretFromX(TextEdit e, float x, bool mono)
    {
        var s = e.Buf.ToString();
        int best = 0; float bestD = float.MaxValue;
        for (int i = 0; i <= s.Length; i++)
        {
            var d = Math.Abs(P.MeasureText(s[..i], FontSize.Normal, mono).X - x);
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    private bool HandleTextKeys(TextEdit e, out bool cancel)
    {
        cancel = false;
        bool commit = false;
        void DeleteSelection()
        {
            if (e.Anchor == e.Cursor) return;
            int a = Math.Min(e.Anchor, e.Cursor), b = Math.Max(e.Anchor, e.Cursor);
            e.Buf.Remove(a, b - a); e.Cursor = e.Anchor = a;
        }
        if (In.Text.Length > 0)
        {
            DeleteSelection();
            var txt = In.Text.ToString().Replace("\r", "").Replace("\n", "");
            e.Buf.Insert(e.Cursor, txt); e.Cursor += txt.Length; e.Anchor = e.Cursor;
            In.Text.Clear();
        }
        foreach (var k in In.Keys.ToList())
        {
            bool shift = (k.Mods & Mods.Shift) != 0, ctrl = (k.Mods & Mods.Ctrl) != 0;
            bool handled = true;
            // Left/Right without Shift collapse an existing selection where the caret is instead of moving; with Shift
            // the anchor stays put and the selection grows. Ctrl moves by words.
            switch (k.Key)
            {
                case "Left": e.Cursor = ctrl ? WordLeft(e) : Math.Max(0, e.Cursor - (e.Anchor != e.Cursor && !shift ? 0 : 1)); if (!shift) e.Anchor = e.Cursor; break;
                case "Right": e.Cursor = ctrl ? WordRight(e) : Math.Min(e.Buf.Length, e.Cursor + (e.Anchor != e.Cursor && !shift ? 0 : 1)); if (!shift) e.Anchor = e.Cursor; break;
                case "Home": e.Cursor = 0; if (!shift) e.Anchor = 0; break;
                case "End": e.Cursor = e.Buf.Length; if (!shift) e.Anchor = e.Cursor; break;
                case "Backspace":
                    if (e.Anchor != e.Cursor) DeleteSelection();
                    else if (e.Cursor > 0) { var from = ctrl ? WordLeft(e) : e.Cursor - 1; e.Buf.Remove(from, e.Cursor - from); e.Cursor = e.Anchor = from; }
                    break;
                case "Delete":
                    if (e.Anchor != e.Cursor) DeleteSelection();
                    else if (e.Cursor < e.Buf.Length) e.Buf.Remove(e.Cursor, 1);
                    break;
                case "Enter": case "KeypadEnter": case "Tab": commit = true; TextEndKey = k.Key; break;
                case "Escape": cancel = true; TextEndKey = k.Key; break;
                case "A" when ctrl: e.Anchor = 0; e.Cursor = e.Buf.Length; break;
                case "C" when ctrl:
                case "X" when ctrl:
                    if (e.Anchor != e.Cursor)
                    {
                        int a = Math.Min(e.Anchor, e.Cursor), b = Math.Max(e.Anchor, e.Cursor);
                        SetClipboard(e.Buf.ToString(a, b - a));
                        if (k.Key == "X") DeleteSelection();
                    }
                    break;
                case "V" when ctrl:
                    var clip = GetClipboard()?.Replace("\r", "").Replace("\n", " ");
                    if (!string.IsNullOrEmpty(clip)) { DeleteSelection(); e.Buf.Insert(e.Cursor, clip); e.Cursor += clip.Length; e.Anchor = e.Cursor; }
                    break;
                default: handled = false; break;
            }
            // Plain keys are always swallowed (typing "E" must not start Extrude); Ctrl chords the field does not use
            // are left in the queue for other handlers.
            if (handled || !ctrl) { In.Keys.Remove(k); In.KeyboardConsumed = true; }
        }
        return commit;
    }

    private static int WordLeft(TextEdit e)
    {
        int i = e.Cursor;
        while (i > 0 && char.IsWhiteSpace(e.Buf[i - 1])) i--;
        while (i > 0 && !char.IsWhiteSpace(e.Buf[i - 1])) i--;
        return i;
    }

    private static int WordRight(TextEdit e)
    {
        int i = e.Cursor;
        while (i < e.Buf.Length && !char.IsWhiteSpace(e.Buf[i])) i++;
        while (i < e.Buf.Length && char.IsWhiteSpace(e.Buf[i])) i++;
        return i;
    }

    // ---------------- number fields ----------------

    private uint _dragId; private double _dragStartValue; private float _dragTravel; private bool _dragMoved;

    /// <summary>
    /// Blender-style number field: drag horizontally to scrub, click to type (expressions with units allowed),
    /// arrows step. Returns true when the value changed (during drags it changes continuously).
    /// </summary>
    /// <remarks>
    /// <paramref name="value"/> is in base units (millimetres, radians); <paramref name="fmt"/> converts for display.
    /// The field has two faces: while its companion text field ("id:text") has focus it is drawn as that text field;
    /// otherwise it is a scrub box. Typed text goes through <see cref="EvaluateNumber"/> (expressions, units) and is
    /// clamped to the format's range; text that does not evaluate is dropped and the old value kept.
    /// </remarks>
    public bool NumberField(Rect r, string id, ref double value, NumberFormat fmt, string? label = null, bool enabled = true, double liveDelay = 0)
    {
        var uid = Id(id);
        var textId = id + ":text";
        var tuid = Id(textId);
        // Text committed last frame by clicking elsewhere (see EndFrame).
        if (_pendingCommit is { } pending && pending.Id == tuid)
        {
            _pendingCommit = null;
            try
            {
                var v = Math.Clamp(EvaluateNumber != null ? EvaluateNumber(pending.Text, fmt) : fmt.Parse(pending.Text), fmt.Min, fmt.Max);
                if (v != value) { value = v; return true; }
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException or Core.Expressions.ExpressionException) { }
        }
        if (Focus == tuid)
        {
            var text = fmt.FormatForEdit(value);
            if (TextField(r, textId, ref text, autoFocus: true, liveDelay: liveDelay))
            {
                try
                {
                    var v = EvaluateNumber != null ? EvaluateNumber(text, fmt) : fmt.Parse(text);
                    v = Math.Clamp(v, fmt.Min, fmt.Max);
                    if (v != value) { value = v; return true; }
                }
                catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException or Core.Expressions.ExpressionException) { }
            }
            return false;
        }
        var (hov, held, _) = enabled ? Behavior(uid, r) : (false, false, false);
        bool changed = false;
        // Scrubbing: one DragStep, added to the base-unit value, per 4 px of travel from the press point (Shift 0.1x,
        // Ctrl 10x). The first 3 px do nothing, so a plain click (press and release without moving) opens the text
        // editor instead.
        // The travel is added up from the mouse's steps, not read off its position: once the drag is under way the
        // cursor is hidden and held in place (the endless mouse), so the drag does not stop at the edge of the screen.
        if (hov && In.Pressed[0]) { _dragId = uid; _dragStartValue = value; _dragTravel = 0; _dragMoved = false; }
        else if (_dragId == uid && held) _dragTravel += In.MouseDelta.X;
        if (_dragId == uid && held)
        {
            var dx = _dragTravel;
            if (Math.Abs(dx) > 3) _dragMoved = true;
            if (_dragMoved)
            {
                HoldMouseEndless();
                // DragStep is in display units (1° for angles, 0.5 mm or 0.01 in for lengths), so it is scaled to the
                // base unit the value is held in.
                var step = fmt.DragStep * fmt.DisplayScale * (In.Shift ? 0.1 : In.Ctrl ? 10 : 1);
                var nv = Math.Clamp(_dragStartValue + Math.Round(dx / 4) * step, fmt.Min, fmt.Max);
                if (nv != value) { value = nv; changed = true; }
            }
        }
        if (_dragId == uid && In.Released[0])
        {
            if (!_dragMoved && hov) { Focus = tuid; _focusTouched = true; _edit = new TextEdit { Id = tuid, Buf = new StringBuilder(fmt.FormatForEdit(value)), Cursor = fmt.FormatForEdit(value).Length, Anchor = 0 }; }
            _dragId = 0;
        }
        var t = Theme;
        P.FillRoundRect(r, t.Rounding, hov || held ? t.FieldHover : t.Field);
        P.StrokeRoundRect(r, t.Rounding, 1, held ? t.FieldFocus : t.FieldBorder);
        var shown = fmt.Format(value);
        if (label != null)
        {
            P.TextIn(label, r.Inset(6, 0), t.TextDim, HAlign.Left, FontSize.Small);
            P.TextIn(shown, r.Inset(6, 0), enabled ? t.Text : t.TextDisabled, HAlign.Right);
        }
        else P.TextIn(shown, r.Inset(6, 0), enabled ? t.Text : t.TextDisabled, HAlign.Left);
        if (hov && !held) P.Text("‹", r.X + 1, r.CenterY - P.LineHeight(FontSize.Small) / 2, t.TextDim, FontSize.Small);
        return changed;
    }

    // ---------------- dropdowns & popups ----------------

    /// <summary>
    /// An open menu. Only one root menu is open at a time (<see cref="_popups"/> holds it); submenus hang off it as a
    /// chain through <see cref="Child"/>. Popups are drawn last, on layer 100, from <see cref="EndFrame"/>.
    /// </summary>
    private sealed class Popup
    {
        public uint Id;
        /// <summary>Where it was drawn last frame (sized to its entries and kept on screen).</summary>
        public Rect Rect;
        public Vec2f Anchor;
        public float MinWidth;
        public List<MenuEntry> Entries = new();
        /// <summary>True until drawn once, so the press that opened it is not taken as a click outside.</summary>
        public bool OpenedThisFrame;
        /// <summary>Index of the entry whose submenu is open (-1 = none).</summary>
        public int SubOpen = -1;
        public Popup? Child;
        /// <summary>Type-to-filter text of a searchable menu (null = not searchable).</summary>
        public string? Filter;
        public bool Searchable;
    }

    /// <summary>Opens a popup menu at a position (context menus, dropdowns).</summary>
    public void OpenMenu(string id, Vec2f anchor, IReadOnlyList<MenuEntry> entries, float minWidth = 0, bool searchable = false)
    {
        // Clicking the button of the menu that is open (same menu, same place) closes it: the press already closed it as a
        // click outside the menu, so the click that follows must not open it again.
        if (_closedByPress is { } c && c.Id == Id(id) && (c.Anchor - anchor).Length < 2 && In.Time - c.Time < 1.0)
        {
            _closedByPress = null;
            In.MouseConsumed = true;
            return;
        }
        _closedByPress = null;
        _popups.Clear();
        _popups.Add(new Popup { Id = Id(id), Anchor = anchor, Entries = entries.ToList(), MinWidth = minWidth, OpenedThisFrame = true, Searchable = searchable, Filter = searchable ? "" : null });
        In.MouseConsumed = true;
    }

    private (uint Id, Vec2f Anchor, double Time)? _closedByPress;

    public void CloseMenus() => _popups.Clear();
    public bool IsMenuOpen(string id) => _popups.Any(p => p.Id == Id(id));

    /// <summary>Dropdown selector for an option list; returns the (possibly new) index.</summary>
    public int Dropdown(Rect r, string id, int index, IReadOnlyList<string> options, string? tooltip = null, bool enabled = true)
    {
        var uid = Id("dd:" + id);
        var (hov, held, clicked) = enabled ? Behavior(uid, r) : (false, false, false);
        var t = Theme;
        P.FillRoundRect(r, t.Rounding, held ? t.ButtonPressed : hov ? t.ButtonHover : t.Button);
        P.StrokeRoundRect(r, t.Rounding, 1, t.ButtonBorder);
        var label = index >= 0 && index < options.Count ? options[index] : "";
        P.TextIn(label, r.Inset(7, 0).CutRight(14), enabled ? t.Text : t.TextDisabled);
        Icons.Draw(P, "chevron_down", new Rect(r.Right - 18, r.CenterY - 7, 14, 14), t.TextDim);
        int result = index;
        // The choice arrives a frame or more later: the menu entry's action stores it in _dropdownResult under this
        // dropdown's id, and the next call of this dropdown returns it.
        if (clicked)
        {
            var entries = new List<MenuEntry>();
            for (int i = 0; i < options.Count; i++)
            {
                var k = i;
                entries.Add(new MenuEntry(options[i], () => { _dropdownResult = (uid, k); }, Checked: i == index));
            }
            OpenMenu("dd:" + id, new Vec2f(r.X, r.Bottom + 2), entries, r.W, searchable: options.Count > 15);
        }
        if (_dropdownResult is { } dr && dr.Id == uid) { result = dr.Index; _dropdownResult = null; }
        SetTooltip(uid, tooltip, r);
        return result;
    }

    private (uint Id, int Index)? _dropdownResult;

    private void DrawPopups()
    {
        if (_popups.Count == 0) return;
        var prevLayer = Layer;
        Layer = 100;
        var root = _popups[0];
        _drawingPopups = true;
        bool clicked;
        try { clicked = DrawPopup(root, 0); }
        finally { _drawingPopups = false; }
        Layer = prevLayer;
        // Click outside closes.
        if (!clicked && !root.OpenedThisFrame && (In.Pressed[0] || In.Pressed[1]) && !AnyPopupContains(root, In.Mouse))
        {
            _closedByPress = (root.Id, root.Anchor, In.Time);
            _popups.Clear();
            In.MouseConsumed = true;
        }
        if (_popups.Count > 0 && In.TakeKey("Escape")) _popups.Clear();
        root.OpenedThisFrame = false;
        NeedsRedraw = true;
    }

    private static bool AnyPopupContains(Popup p, Vec2f m) => p.Rect.Contains(m) || (p.Child != null && AnyPopupContains(p.Child, m));

    private bool DrawPopup(Popup pop, int depth)
    {
        var t = Theme;
        var entries = pop.Entries;
        if (pop.Filter != null)
        {
            foreach (var k in In.Keys.ToList())
                if (k.Key == "Backspace" && pop.Filter.Length > 0) { pop.Filter = pop.Filter[..^1]; In.Keys.Remove(k); }
            if (In.Text.Length > 0) { pop.Filter += In.Text.ToString(); In.Text.Clear(); }
            // While filtering, submenus are flattened so a search finds nested commands too.
            if (pop.Filter.Length > 0)
                entries = FlattenEntries(pop.Entries).Where(e => e.Label.Contains(pop.Filter, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        // Width fits the longest label plus check/icon column, shortcut and submenu arrow; height is capped to the
        // window and the menu is shifted to stay on screen.
        float row = 24, sepH = 7;
        float w = pop.MinWidth;
        foreach (var e in entries)
            if (!e.IsSeparator)
                w = Math.Max(w, P.MeasureText(e.Label).X + 28 + 24 + (e.Shortcut != null ? P.MeasureText(e.Shortcut, FontSize.Small).X + 24 : 0) + (e.Children != null ? 16 : 0));
        float h = entries.Sum(e => e.IsSeparator ? sepH : row) + 8 + (pop.Filter != null ? row + 4 : 0);
        var screen = P.CurrentClip;
        h = Math.Min(h, screen.H - 20);
        var x = Math.Min(pop.Anchor.X, screen.Right - w - 4); var y = pop.Anchor.Y;
        if (y + h > screen.Bottom - 4) y = Math.Max(4, screen.Bottom - h - 4);
        pop.Rect = new Rect(Math.Max(4, x), y, w, h);
        P.Shadow(pop.Rect, 6, 12, t.Shadow);
        P.FillRoundRect(pop.Rect, 6, t.Menu);
        P.StrokeRoundRect(pop.Rect, 6, 1, t.PanelBorder);
        float cy = pop.Rect.Y + 4;
        bool clicked = false;
        if (pop.Filter != null)
        {
            var fr = new Rect(pop.Rect.X + 6, cy, w - 12, row);
            P.FillRoundRect(fr, 4, t.Field); P.StrokeRoundRect(fr, 4, 1, t.FieldFocus);
            Icons.Draw(P, "search", new Rect(fr.X + 4, fr.Y + 4, 16, 16), t.TextDim);
            P.TextIn(pop.Filter.Length > 0 ? pop.Filter : "Search…", fr.CutLeft(24), pop.Filter.Length > 0 ? t.Text : t.TextDisabled);
            cy += row + 4;
        }
        P.PushClip(pop.Rect);
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (e.IsSeparator) { P.FillRect(new Rect(pop.Rect.X + 8, cy + sepH / 2, w - 16, 1), t.Separator); cy += sepH; continue; }
            var rr = new Rect(pop.Rect.X + 4, cy, w - 8, row);
            var uid = Id("menu:" + depth + ":" + i + e.Label);
            var over = rr.Contains(In.Mouse);
            var hov = over && e.Enabled;
            if (hov) P.FillRoundRect(rr, 4, t.MenuHover);
            if (over) _hotNext = uid; // greyed-out entries still show their tooltip (why they are unavailable)
            if (e.Checked) Icons.Draw(P, "check", new Rect(rr.X + 2, rr.CenterY - 8, 16, 16), t.Accent);
            else if (e.Icon != null) Icons.Draw(P, e.Icon, new Rect(rr.X + 2, rr.CenterY - 8, 16, 16), t.IconColor, !e.Enabled);
            P.TextIn(e.Label, new Rect(rr.X + 24, rr.Y, rr.W - 24, rr.H), e.Enabled ? t.Text : t.TextDisabled);
            if (e.Shortcut != null) P.TextIn(e.Shortcut, rr.Inset(8, 0), t.TextDim, HAlign.Right, FontSize.Small);
            if (e.Children != null)
            {
                Icons.Draw(P, "chevron_right", new Rect(rr.Right - 16, rr.CenterY - 7, 14, 14), t.TextDim);
                if (hov && pop.SubOpen != i) { pop.SubOpen = i; pop.Child = new Popup { Anchor = new Vec2f(rr.Right + 2, rr.Y - 4), Entries = e.Children.ToList() }; }
            }
            else if (hov && pop.SubOpen >= 0 && pop.Child != null && !pop.Child.Rect.Contains(In.Mouse)) { pop.SubOpen = -1; pop.Child = null; }
            if (e.Tooltip != null) SetTooltip(uid, e.Tooltip, rr);
            // An entry fires when the left button is released over it. The menus are closed before the action runs, so
            // the action may open another menu.
            if (hov && In.Released[0] && !pop.OpenedThisFrame && e.Children == null)
            {
                _popups.Clear();
                e.OnClick?.Invoke();
                In.MouseConsumed = true;
                clicked = true;
                break;
            }
            if (hov && In.Pressed[0]) In.MouseConsumed = true;
            cy += row;
        }
        P.PopClip();
        if (!clicked && pop.Filter is { Length: > 0 } && In.TakeKey("Enter"))
        {
            var first = entries.FirstOrDefault(e => !e.IsSeparator && e.Enabled && e.OnClick != null);
            if (first != null) { _popups.Clear(); first.OnClick!(); clicked = true; }
        }
        if (!clicked && pop.Child != null && _popups.Count > 0) clicked = DrawPopup(pop.Child, depth + 1);
        return clicked;
    }

    private static IEnumerable<MenuEntry> FlattenEntries(IEnumerable<MenuEntry> items)
    {
        foreach (var e in items)
        {
            if (e.Children != null) foreach (var c in FlattenEntries(e.Children)) yield return c;
            else if (!e.IsSeparator) yield return e;
        }
    }

    // ---------------- scrolling ----------------

    /// <summary>Scroll offset in pixels of each scrolling region, by region id (kept across frames).</summary>
    private readonly Dictionary<uint, float> _scroll = new();

    /// <summary>Begins a vertically scrolling region; returns the scroll offset to subtract from content y.</summary>
    /// <remarks>
    /// Usage: <c>off = BeginScroll(r, id)</c>, draw the content starting at <c>r.Y - off</c>, then
    /// <c>EndScroll(r, id, contentHeight)</c>. The content height is only known after drawing, so the wheel and the
    /// scrollbar are handled in <see cref="EndScroll"/>, and a change is shown in the next frame.
    /// </remarks>
    public float BeginScroll(Rect r, string id)
    {
        var uid = Id("scroll:" + id);
        _scroll.TryGetValue(uid, out var s);
        _scrollDrawn[uid] = s;
        P.PushClip(r);
        return s;
    }

    /// <summary>Offset each scroll region was drawn with this frame (to notice when EndScroll moves it).</summary>
    private readonly Dictionary<uint, float> _scrollDrawn = new();

    /// <summary>Ends a scrolling region given the total content height; handles wheel and the scrollbar.</summary>
    public void EndScroll(Rect r, string id, float contentHeight)
    {
        var uid = Id("scroll:" + id);
        _scroll.TryGetValue(uid, out var s);
        var max = Math.Max(0, contentHeight - r.H);
        if (IsMouseOver(r) && In.WheelY != 0) { s -= In.WheelY * 40; In.WheelY = 0; NeedsRedraw = true; }
        if (max > 0)
        {
            // Thumb length is the visible fraction of the content (at least 24 px); dragging it by one pixel scrolls
            // contentHeight / r.H pixels of content.
            var barH = Math.Max(24, r.H * r.H / contentHeight);
            var bar = new Rect(r.Right - 6, r.Y + (r.H - barH) * (s / max), 4, barH);
            var bid = Id("scrollbar:" + id);
            var (hov, held, _) = Behavior(bid, bar.Inset(-3, 0));
            if (held) { s += In.MouseDelta.Y * contentHeight / r.H; }
            P.FillRoundRect(bar, 2, hov || held ? Theme.Scrollbar.WithAlpha((byte)Math.Min(255, Theme.Scrollbar.A * 2)) : Theme.Scrollbar);
        }
        s = Math.Clamp(s, 0, max);
        _scroll[uid] = s;
        // Content was drawn at another offset (scrolled, clamped after a resize, ScrollTo): draw it again.
        if (_scrollDrawn.TryGetValue(uid, out var drawn) && drawn != s) NeedsRedraw = true;
        P.PopClip();
    }

    public void ScrollTo(string id, float offset) => _scroll[Id("scroll:" + id)] = Math.Max(0, offset);
}

/// <summary>Display/parse rules for number fields.</summary>
/// <remarks>
/// Values are held in base units and shown as value / <c>DisplayScale</c>: a length field showing inches has
/// DisplayScale 25.4 (mm per inch), an angle field DisplayScale π/180 (radians per degree). <c>Precision</c> is the
/// maximum number of decimals shown; trailing zeros are dropped. <c>DragStep</c> is in display units.
/// </remarks>
public sealed record NumberFormat(string Unit = "", int Precision = 3, double DragStep = 1, double Min = double.NegativeInfinity, double Max = double.PositiveInfinity, double DisplayScale = 1)
{
    public string Format(double v)
    {
        var d = v / DisplayScale;
        var s = Math.Round(d, Precision).ToString("0." + new string('#', Math.Max(1, Precision)), CultureInfo.InvariantCulture);
        return Unit.Length > 0 ? $"{s} {Unit}" : s;
    }
    public string FormatForEdit(double v) => Format(v);
    public double Parse(string s)
    {
        s = s.Trim();
        if (Unit.Length > 0 && s.EndsWith(Unit, StringComparison.OrdinalIgnoreCase)) s = s[..^Unit.Length].Trim();
        return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture) * DisplayScale;
    }
    /// <summary>
    /// A length field in <paramref name="unit"/>: 3 decimals in millimetres, 4 in larger units; dragging steps by about
    /// half a millimetre, rounded down to a round number of the unit (0.5 mm, 0.01 in, 0.05 cm).
    /// </summary>
    public static NumberFormat Length(string unit = "mm")
    {
        var toBase = TarazedCad.Util.Units.Get(unit).ToBase;
        return new(unit, unit == "mm" ? 3 : 4, RoundStep(0.5 / toBase), DisplayScale: toBase);
    }

    /// <summary>The largest 1, 2 or 5 × 10ⁿ not above <paramref name="v"/> (0.0197 → 0.01, 0.5 → 0.5).</summary>
    private static double RoundStep(double v)
    {
        var e = Math.Pow(10, Math.Floor(Math.Log10(v)));
        var m = v / e;
        return (m >= 5 ? 5 : m >= 2 ? 2 : 1) * e;
    }
    public static NumberFormat Angle => new("deg", 2, 1, DisplayScale: Math.PI / 180);
    public static NumberFormat Plain(int precision = 3, double step = 0.1) => new("", precision, step);
    public static NumberFormat Integer(double min = int.MinValue, double max = int.MaxValue) => new("", 0, 1, min, max);
}
