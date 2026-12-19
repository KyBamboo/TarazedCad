namespace TarazedCad.Platform;

/// <summary>Translation tables from native key codes to <see cref="Key"/>.</summary>
public static class KeyMap
{
    /// <summary>Maps a GLFW key token (GLFW_KEY_*) to <see cref="Key"/>.</summary>
    public static Key FromGlfw(int k)
    {
        if (k >= 65 && k <= 90) return Key.A + (k - 65);
        if (k >= 48 && k <= 57) return Key.D0 + (k - 48);
        if (k >= 290 && k <= 301) return Key.F1 + (k - 290);
        if (k >= 320 && k <= 329) return Key.Numpad0 + (k - 320);
        return k switch
        {
            32 => Key.Space,
            39 => Key.Apostrophe,
            44 => Key.Comma,
            45 => Key.Minus,
            46 => Key.Period,
            47 => Key.Slash,
            59 => Key.Semicolon,
            61 => Key.Equal,
            91 => Key.LeftBracket,
            92 => Key.Backslash,
            93 => Key.RightBracket,
            96 => Key.GraveAccent,
            256 => Key.Escape,
            257 => Key.Enter,
            258 => Key.Tab,
            259 => Key.Backspace,
            260 => Key.Insert,
            261 => Key.Delete,
            262 => Key.Right,
            263 => Key.Left,
            264 => Key.Down,
            265 => Key.Up,
            266 => Key.PageUp,
            267 => Key.PageDown,
            268 => Key.Home,
            269 => Key.End,
            280 => Key.CapsLock,
            281 => Key.ScrollLock,
            282 => Key.NumLock,
            283 => Key.PrintScreen,
            284 => Key.Pause,
            330 => Key.NumpadDecimal,
            331 => Key.NumpadDivide,
            332 => Key.NumpadMultiply,
            333 => Key.NumpadSubtract,
            334 => Key.NumpadAdd,
            335 => Key.NumpadEnter,
            336 => Key.NumpadEqual,
            340 => Key.LeftShift,
            341 => Key.LeftControl,
            342 => Key.LeftAlt,
            343 => Key.LeftSuper,
            344 => Key.RightShift,
            345 => Key.RightControl,
            346 => Key.RightAlt,
            347 => Key.RightSuper,
            348 => Key.Menu,
            _ => Key.Unknown,
        };
    }

    /// <summary>
    /// Maps a Win32 virtual-key code to <see cref="Key"/>. <paramref name="extended"/> is bit 24 of the key message
    /// lParam (distinguishes numpad Enter, right Ctrl/Alt). <paramref name="scanCode"/> (bits 16-23) separates left
    /// and right Shift.
    /// </summary>
    public static Key FromWin32(int vk, bool extended, int scanCode)
    {
        if (vk >= 0x41 && vk <= 0x5A) return Key.A + (vk - 0x41);
        if (vk >= 0x30 && vk <= 0x39) return Key.D0 + (vk - 0x30);
        if (vk >= 0x70 && vk <= 0x7B) return Key.F1 + (vk - 0x70);
        if (vk >= 0x60 && vk <= 0x69) return Key.Numpad0 + (vk - 0x60);
        return vk switch
        {
            0x08 => Key.Backspace,
            0x09 => Key.Tab,
            0x0D => extended ? Key.NumpadEnter : Key.Enter,
            0x10 => scanCode == 0x36 ? Key.RightShift : Key.LeftShift, // VK_SHIFT
            0x11 => extended ? Key.RightControl : Key.LeftControl,     // VK_CONTROL
            0x12 => extended ? Key.RightAlt : Key.LeftAlt,             // VK_MENU
            0x13 => Key.Pause,
            0x14 => Key.CapsLock,
            0x1B => Key.Escape,
            0x20 => Key.Space,
            0x21 => Key.PageUp,
            0x22 => Key.PageDown,
            0x23 => Key.End,
            0x24 => Key.Home,
            0x25 => Key.Left,
            0x26 => Key.Up,
            0x27 => Key.Right,
            0x28 => Key.Down,
            0x2C => Key.PrintScreen,
            0x2D => Key.Insert,
            0x2E => Key.Delete,
            0x5B => Key.LeftSuper,
            0x5C => Key.RightSuper,
            0x5D => Key.Menu,
            0x6A => Key.NumpadMultiply,
            0x6B => Key.NumpadAdd,
            0x6D => Key.NumpadSubtract,
            0x6E => Key.NumpadDecimal,
            0x6F => Key.NumpadDivide,
            0x90 => Key.NumLock,
            0x91 => Key.ScrollLock,
            0xA0 => Key.LeftShift,
            0xA1 => Key.RightShift,
            0xA2 => Key.LeftControl,
            0xA3 => Key.RightControl,
            0xA4 => Key.LeftAlt,
            0xA5 => Key.RightAlt,
            0xBA => Key.Semicolon,    // VK_OEM_1
            0xBB => Key.Equal,        // VK_OEM_PLUS
            0xBC => Key.Comma,        // VK_OEM_COMMA
            0xBD => Key.Minus,        // VK_OEM_MINUS
            0xBE => Key.Period,       // VK_OEM_PERIOD
            0xBF => Key.Slash,        // VK_OEM_2
            0xC0 => Key.GraveAccent,  // VK_OEM_3
            0xDB => Key.LeftBracket,  // VK_OEM_4
            0xDC => Key.Backslash,    // VK_OEM_5
            0xDD => Key.RightBracket, // VK_OEM_6
            0xDE => Key.Apostrophe,   // VK_OEM_7
            _ => Key.Unknown,
        };
    }

    /// <summary>Human-readable key name for shortcut display ("Ctrl", "F5", "Num +", ...).</summary>
    public static string DisplayName(Key key) => key switch
    {
        >= Key.A and <= Key.Z => ((char)('A' + (key - Key.A))).ToString(),
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.F1 and <= Key.F12 => "F" + (key - Key.F1 + 1),
        >= Key.Numpad0 and <= Key.Numpad9 => "Num " + (key - Key.Numpad0),
        Key.NumpadDecimal => "Num .",
        Key.NumpadDivide => "Num /",
        Key.NumpadMultiply => "Num *",
        Key.NumpadSubtract => "Num -",
        Key.NumpadAdd => "Num +",
        Key.NumpadEnter => "Num Enter",
        Key.NumpadEqual => "Num =",
        Key.Apostrophe => "'",
        Key.Comma => ",",
        Key.Minus => "-",
        Key.Period => ".",
        Key.Slash => "/",
        Key.Semicolon => ";",
        Key.Equal => "=",
        Key.LeftBracket => "[",
        Key.Backslash => "\\",
        Key.RightBracket => "]",
        Key.GraveAccent => "`",
        Key.PageUp => "Page Up",
        Key.PageDown => "Page Down",
        Key.LeftShift or Key.RightShift => "Shift",
        Key.LeftControl or Key.RightControl => "Ctrl",
        Key.LeftAlt or Key.RightAlt => OperatingSystem.IsMacOS() ? "Option" : "Alt",
        Key.LeftSuper or Key.RightSuper => OperatingSystem.IsMacOS() ? "Cmd" : "Win",
        _ => key.ToString(),
    };
}
