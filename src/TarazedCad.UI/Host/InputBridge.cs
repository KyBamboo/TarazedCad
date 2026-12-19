using TarazedCad.Platform;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Host;

/// <summary>
/// Translates platform <see cref="InputEvent"/>s into the toolkit's per-frame <see cref="UiInput"/> snapshot:
/// button edges, double-click detection, wheel, key names ("A", "Enter", "Keypad1", "Grave"...), text and modifiers.
/// </summary>
internal sealed class InputBridge
{
    private const double DoubleClickSeconds = 0.4;
    private const float DoubleClickDistance = 6f;

    private readonly UiInput _in;
    /// <summary>Time and position of the last left press, for double-click detection (0.4 s, 6 px).</summary>
    private double _lastClickTime = -10;
    private Vec2f _lastClickPos;

    public InputBridge(UiInput input) { _in = input; }

    /// <summary>Position conversion factor: toolkit logical pixels per platform logical pixel.</summary>
    public float PositionScale { get; set; } = 1f;

    /// <summary>Files dropped since the last call to <see cref="TakeDrops"/>.</summary>
    private readonly List<string> _drops = new();

    public IReadOnlyList<string> TakeDrops()
    {
        if (_drops.Count == 0) return Array.Empty<string>();
        var r = _drops.ToArray();
        _drops.Clear();
        return r;
    }

    /// <summary>Converts platform modifiers; on macOS Command acts as Control for shortcuts.</summary>
    public static Mods ToMods(KeyModifiers m)
    {
        var r = Mods.None;
        if ((m & KeyModifiers.Shift) != 0) r |= Mods.Shift;
        if ((m & KeyModifiers.Control) != 0) r |= Mods.Ctrl;
        if ((m & KeyModifiers.Alt) != 0) r |= Mods.Alt;
        if ((m & KeyModifiers.Super) != 0) r |= OperatingSystem.IsMacOS() ? Mods.Ctrl : Mods.Super;
        return r;
    }

    /// <summary>
    /// True when applying the event now would merge it into an edge that is already pending in this frame (two presses or
    /// two releases of the same button), so the caller should render a frame first.
    /// </summary>
    /// <remarks>
    /// Every button edge gets a frame of its own, and motion, keys and text that follow an edge wait for the next frame.
    /// A person's click always spans several frames, so this only matters for events that arrive in one burst — a
    /// slow frame, a touchpad tap, remote-control or automation tools — and makes them behave like real input: a press
    /// is seen at its own position before the drag motion, the field a click focuses receives the Ctrl+V typed right
    /// after it, and a drag's motion is applied while the button is still down, not in the frame of its release.
    /// </remarks>
    public bool Conflicts(in InputEvent e)
    {
        switch (e.Type)
        {
            case InputEventType.MouseDown:
                return ButtonIndex(e.Button) is not null && AnyEdge();
            case InputEventType.MouseUp:
                // Drag motion gets its frame with the button still down, then the release.
                return ButtonIndex(e.Button) is not null && (AnyEdge() || _in.MouseDelta.X != 0 || _in.MouseDelta.Y != 0);
            case InputEventType.MouseMove:
            case InputEventType.KeyDown:
            case InputEventType.Char:
            case InputEventType.Scroll:
                return AnyEdge();
            default:
                return false;
        }
    }

    private bool AnyEdge()
    {
        for (int i = 0; i < 3; i++)
            if (_in.Pressed[i] || _in.Released[i]) return true;
        return false;
    }

    private static int? ButtonIndex(MouseButton b) => b is MouseButton.Left or MouseButton.Right or MouseButton.Middle ? (int)b : null;

    /// <summary>Applies one event to the input snapshot. Returns true when it may change what the UI shows.</summary>
    public bool Apply(in InputEvent e, double now)
    {
        float k = PositionScale;
        switch (e.Type)
        {
            case InputEventType.MouseMove:
                _in.Mouse = new Vec2f((float)e.X * k, (float)e.Y * k);
                // Deltas add up over all motion events of the frame (UiInput.BeginFrame resets them).
                _in.MouseDelta = new Vec2f(_in.MouseDelta.X + (float)e.DeltaX * k, _in.MouseDelta.Y + (float)e.DeltaY * k);
                return true;

            case InputEventType.MouseDown:
            {
                _in.Mouse = new Vec2f((float)e.X * k, (float)e.Y * k);
                if (ButtonIndex(e.Button) is not { } i) return false;
                _in.Down[i] = true;
                _in.Pressed[i] = true;
                _in.PressedMods |= ToMods(e.Modifiers);
                if (i == 0)
                {
                    var dx = _in.Mouse.X - _lastClickPos.X; var dy = _in.Mouse.Y - _lastClickPos.Y;
                    if (now - _lastClickTime <= DoubleClickSeconds && dx * dx + dy * dy <= DoubleClickDistance * DoubleClickDistance)
                    {
                        _in.DoubleClick = true;
                        _lastClickTime = -10; // a third click starts a new sequence
                    }
                    else
                    {
                        _lastClickTime = now;
                        _lastClickPos = _in.Mouse;
                    }
                }
                return true;
            }

            case InputEventType.MouseUp:
            {
                _in.Mouse = new Vec2f((float)e.X * k, (float)e.Y * k);
                if (ButtonIndex(e.Button) is not { } i) return false;
                _in.Down[i] = false;
                _in.Released[i] = true;
                return true;
            }

            case InputEventType.Scroll:
                // Wheel deltas count steps (notches), not pixels, so they are not scaled.
                _in.WheelX += (float)e.DeltaX;
                _in.WheelY += (float)e.DeltaY;
                return true;

            case InputEventType.KeyDown:
            {
                var name = KeyName(e.Key);
                if (name == null) return false;
                _in.Keys.Add(new KeyPress(name, ToMods(e.Modifiers), e.IsRepeat));
                return true;
            }

            case InputEventType.Char:
                // Control combinations are shortcuts, not text (AltGr arrives as Ctrl+Alt on Windows and must still type).
                if ((e.Modifiers & KeyModifiers.Control) != 0 && (e.Modifiers & KeyModifiers.Alt) == 0) return false;
                if ((e.Modifiers & KeyModifiers.Super) != 0 && OperatingSystem.IsMacOS()) return false;
                _in.Text.Append(e.Text);
                return true;

            case InputEventType.FileDrop:
                if (e.Paths != null) _drops.AddRange(e.Paths.Where(p => !string.IsNullOrEmpty(p)));
                return true;

            case InputEventType.FocusChange:
                // Losing focus releases held buttons: their up events would go to the other window.
                if (!e.Focused)
                    for (int i = 0; i < 3; i++)
                        if (_in.Down[i]) { _in.Down[i] = false; _in.Released[i] = true; }
                return true;

            case InputEventType.Resize:
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// Toolkit key name for a platform key: letters "A".."Z", digits "0".."9", "F1".., "Enter", "Escape", "Tab", "Space",
    /// "Backspace", "Delete", arrows, "Keypad0".."Keypad9", "KeypadEnter", "KeypadAdd", "Equal", "Minus", "Grave"... Null for modifier keys.
    /// </summary>
    public static string? KeyName(Key key)
    {
        if (key >= Key.A && key <= Key.Z) return ((char)('A' + (key - Key.A))).ToString();
        if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key >= Key.F1 && key <= Key.F12) return "F" + (key - Key.F1 + 1);
        if (key >= Key.Numpad0 && key <= Key.Numpad9) return "Keypad" + (key - Key.Numpad0);
        return key switch
        {
            Key.Left => "Left", Key.Right => "Right", Key.Up => "Up", Key.Down => "Down",
            Key.Home => "Home", Key.End => "End", Key.PageUp => "PageUp", Key.PageDown => "PageDown",
            Key.Insert => "Insert", Key.Delete => "Delete", Key.Backspace => "Backspace", Key.Tab => "Tab",
            Key.Enter => "Enter", Key.Escape => "Escape", Key.Space => "Space",
            Key.NumpadDecimal => "KeypadDecimal", Key.NumpadDivide => "KeypadDivide", Key.NumpadMultiply => "KeypadMultiply",
            Key.NumpadSubtract => "KeypadSubtract", Key.NumpadAdd => "KeypadAdd", Key.NumpadEnter => "KeypadEnter", Key.NumpadEqual => "KeypadEqual",
            Key.Apostrophe => "Apostrophe", Key.Comma => "Comma", Key.Minus => "Minus", Key.Period => "Period", Key.Slash => "Slash",
            Key.Semicolon => "Semicolon", Key.Equal => "Equal", Key.LeftBracket => "LeftBracket", Key.Backslash => "Backslash",
            Key.RightBracket => "RightBracket", Key.GraveAccent => "Grave",
            Key.CapsLock => "CapsLock", Key.NumLock => "NumLock", Key.ScrollLock => "ScrollLock", Key.PrintScreen => "PrintScreen",
            Key.Pause => "Pause", Key.Menu => "Menu",
            _ => null, // Unknown and the modifier keys themselves (the modifier state travels in Mods)
        };
    }
}
