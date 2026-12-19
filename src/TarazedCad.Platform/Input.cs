namespace TarazedCad.Platform;

/// <summary>
/// Backend-independent key identifiers. Letter and punctuation keys identify the key that produces that
/// character on a US layout for GLFW and the layout-mapped virtual key on Win32; use <see cref="InputEventType.Char"/>
/// events, not key codes, for text entry.
/// </summary>
public enum Key
{
    Unknown = 0,

    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,

    /// <summary>Top-row digit 0.</summary>
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,

    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,

    Left, Right, Up, Down,
    Home, End, PageUp, PageDown,
    Insert, Delete, Backspace, Tab, Enter, Escape, Space,

    Numpad0, Numpad1, Numpad2, Numpad3, Numpad4, Numpad5, Numpad6, Numpad7, Numpad8, Numpad9,
    NumpadDecimal, NumpadDivide, NumpadMultiply, NumpadSubtract, NumpadAdd, NumpadEnter, NumpadEqual,

    /// <summary>' key.</summary>
    Apostrophe,
    /// <summary>, key.</summary>
    Comma,
    /// <summary>- key.</summary>
    Minus,
    /// <summary>. key.</summary>
    Period,
    /// <summary>/ key.</summary>
    Slash,
    /// <summary>; key.</summary>
    Semicolon,
    /// <summary>= key.</summary>
    Equal,
    /// <summary>[ key.</summary>
    LeftBracket,
    /// <summary>\ key.</summary>
    Backslash,
    /// <summary>] key.</summary>
    RightBracket,
    /// <summary>` key.</summary>
    GraveAccent,

    LeftShift, RightShift, LeftControl, RightControl, LeftAlt, RightAlt, LeftSuper, RightSuper,

    CapsLock, NumLock, ScrollLock, PrintScreen, Pause, Menu,
}

/// <summary>Modifier key state. Super is the Windows key on Windows and Command on macOS.</summary>
[Flags]
public enum KeyModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    Super = 8,
}

/// <summary>Mouse buttons. Button4/Button5 are the "back"/"forward" side buttons (XBUTTON1/XBUTTON2 on Win32).</summary>
public enum MouseButton
{
    Left = 0,
    Right = 1,
    Middle = 2,
    Button4 = 3,
    Button5 = 4,
}

/// <summary>Standard cursor shapes. <see cref="Hidden"/> hides the cursor while it is over the window's client area.</summary>
public enum CursorShape
{
    Arrow,
    IBeam,
    Crosshair,
    Hand,
    /// <summary>Horizontal (west-east) resize arrows.</summary>
    ResizeH,
    /// <summary>Vertical (north-south) resize arrows.</summary>
    ResizeV,
    /// <summary>Four-way move/resize arrows.</summary>
    ResizeAll,
    NotAllowed,
    Hidden,
}

/// <summary>Kind of <see cref="InputEvent"/>.</summary>
public enum InputEventType
{
    /// <summary>Key pressed (or auto-repeated, see <see cref="InputEvent.IsRepeat"/>).</summary>
    KeyDown,
    KeyUp,
    /// <summary>Text input: <see cref="InputEvent.CodePoint"/> is a Unicode scalar value (never a control character).</summary>
    Char,
    MouseDown,
    MouseUp,
    /// <summary>Cursor moved: X/Y is the new position, DeltaX/DeltaY the change since the previous move (logical pixels).</summary>
    MouseMove,
    /// <summary>Wheel/touchpad scroll: DeltaY &gt; 0 scrolls up (away from the user), DeltaX &gt; 0 scrolls right. One wheel notch = 1.0.</summary>
    Scroll,
    /// <summary>Window resized: X/Y = new logical size, DeltaX/DeltaY = new framebuffer size in physical pixels. Also sent when the content scale changes.</summary>
    Resize,
    /// <summary>Files dropped onto the window: <see cref="InputEvent.Paths"/> holds absolute paths, X/Y the drop position.</summary>
    FileDrop,
    /// <summary>The user asked to close the window; <see cref="IPlatformWindow.ShouldClose"/> has been set (the app may reset it).</summary>
    Close,
    /// <summary>Keyboard focus changed: X = 1 when focus was gained, 0 when lost (see <see cref="InputEvent.Focused"/>).</summary>
    FocusChange,
}

/// <summary>
/// One input event. Positions are in logical pixels (physical pixels / content scale) with the origin at the
/// top-left of the client area. Fields that do not apply to an event type are zero/default.
/// </summary>
public readonly record struct InputEvent(
    InputEventType Type,
    Key Key,
    MouseButton Button,
    KeyModifiers Modifiers,
    double X,
    double Y,
    double DeltaX,
    double DeltaY,
    int CodePoint,
    bool IsRepeat,
    string[]? Paths)
{
    /// <summary>For <see cref="InputEventType.FocusChange"/>: true when the window gained focus.</summary>
    public bool Focused => Type == InputEventType.FocusChange && X != 0;

    /// <summary>For <see cref="InputEventType.Char"/>: the code point as a string (handles supplementary planes).</summary>
    public string Text => Type == InputEventType.Char && CodePoint > 0 ? char.ConvertFromUtf32(CodePoint) : string.Empty;

    /// <summary>Creates a key event.</summary>
    public static InputEvent KeyEvent(bool down, Key key, KeyModifiers mods, bool repeat) =>
        new(down ? InputEventType.KeyDown : InputEventType.KeyUp, key, default, mods, 0, 0, 0, 0, 0, repeat, null);

    /// <summary>Creates a text-input event.</summary>
    public static InputEvent CharEvent(int codePoint, KeyModifiers mods) =>
        new(InputEventType.Char, Key.Unknown, default, mods, 0, 0, 0, 0, codePoint, false, null);

    /// <summary>Creates a mouse button event at a logical position.</summary>
    public static InputEvent MouseButtonEvent(bool down, MouseButton button, KeyModifiers mods, double x, double y) =>
        new(down ? InputEventType.MouseDown : InputEventType.MouseUp, Key.Unknown, button, mods, x, y, 0, 0, 0, false, null);

    /// <summary>Creates a cursor move event.</summary>
    public static InputEvent MouseMoveEvent(KeyModifiers mods, double x, double y, double dx, double dy) =>
        new(InputEventType.MouseMove, Key.Unknown, default, mods, x, y, dx, dy, 0, false, null);

    /// <summary>Creates a scroll event at the current cursor position.</summary>
    public static InputEvent ScrollEvent(KeyModifiers mods, double x, double y, double dx, double dy) =>
        new(InputEventType.Scroll, Key.Unknown, default, mods, x, y, dx, dy, 0, false, null);

    /// <summary>Creates a resize event.</summary>
    public static InputEvent ResizeEvent(double logicalW, double logicalH, int fbW, int fbH) =>
        new(InputEventType.Resize, Key.Unknown, default, KeyModifiers.None, logicalW, logicalH, fbW, fbH, 0, false, null);

    /// <summary>Creates a file-drop event.</summary>
    public static InputEvent FileDropEvent(string[] paths, double x, double y, KeyModifiers mods) =>
        new(InputEventType.FileDrop, Key.Unknown, default, mods, x, y, 0, 0, 0, false, paths);

    /// <summary>Creates a close-request event.</summary>
    public static InputEvent CloseEvent() =>
        new(InputEventType.Close, Key.Unknown, default, KeyModifiers.None, 0, 0, 0, 0, 0, false, null);

    /// <summary>Creates a focus-change event.</summary>
    public static InputEvent FocusEvent(bool focused) =>
        new(InputEventType.FocusChange, Key.Unknown, default, KeyModifiers.None, focused ? 1 : 0, 0, 0, 0, 0, false, null);
}
