namespace TarazedCad.Core.Registry;

/// <summary>
/// What the machine the program runs on cannot do, for the commands and the menus to ask. The desktop sets nothing
/// here: every command is available and every shortcut is shown (but for the one command that only another host
/// has: <see cref="InstallOperator"/>). A host that lacks something says so once at
/// start-up (the browser version: no other programs to start, no window to close, keys the browser keeps for
/// itself), and the commands concerned are greyed out with the reason as their tooltip, and say the reason if
/// they are started some other way (a shortcut, the command search, a script).
/// </summary>
public static class PlatformLimits
{
    /// <summary>Given an operator's id, why it cannot be used on this platform; null when it can.</summary>
    public static Func<string, string?>? Unavailable { get; set; }

    /// <summary>
    /// Given a key chord as the menus would show it ("Ctrl+N"), whether the platform ever delivers it. A chord that
    /// never arrives is not shown beside its command.
    /// </summary>
    public static Func<string, bool>? ChordArrives { get; set; }

    /// <summary>
    /// One more line for the Welcome dialog, from a host that has something to say about itself (the browser version:
    /// nothing to install, the designs stay on the visitor's computer). Null on the desktop.
    /// </summary>
    public static string? WelcomeLine { get; set; }

    /// <summary>
    /// True in the browser version (the web host sets it). What only the page has goes by it: the Welcome dialog's
    /// "Try our desktop version" button, and its Christmas garland in the season (Screen.Season). False on the desktop.
    /// </summary>
    public static bool InBrowser { get; set; }

    /// <summary>True where the pointer is a finger: the Welcome dialog then explains the finger gestures, not the mouse.</summary>
    public static bool Touch { get; set; }

    /// <summary>
    /// How this platform opens a web address for the user (the browser version: a new tab). Null on the desktop,
    /// where the address is handed to the system and its own browser opens it.
    /// </summary>
    public static Action<string>? OpenLink { get; set; }

    /// <summary>
    /// True where the program has one thread and that thread also draws the frames (the browser version: a page's
    /// worker). Long work that the desktop gives to other threads, a render above all, is then done in slices between
    /// the frames (the host calls for a slice whenever it has nothing else to do). False on the desktop.
    /// </summary>
    public static bool OneThread { get; set; }

    /// <summary>The command that installs the program as an app of its own (Help > Install TarazedCad...).</summary>
    public const string InstallOperator = "wm.install";

    /// <summary>
    /// How this platform installs the program as an app of its own: its own window, an icon among the system's apps
    /// (the browser version, where the browser offers it: the page shows the browser's own question). Null on the
    /// desktop, which is the installed program already.
    /// </summary>
    public static Action? Install { get; set; }

    /// <summary>
    /// True while the platform offers to install now. The browser version sets it when the browser says the page can
    /// be installed, and clears it once it has been (or when the visitor has said no: the browser asks once a visit).
    /// </summary>
    public static bool CanInstall { get; set; }

    /// <summary>Why the operator cannot be used here, or null.</summary>
    public static string? WhyNot(string operatorId) =>
        operatorId == InstallOperator && !(CanInstall && Install != null)
            ? Install == null ? "This is the desktop program: it is installed already."
                : "The browser is not offering to install this page as an app now. Chrome and Edge do, once a visit; it may be installed already."
            : Unavailable?.Invoke(operatorId);

    /// <summary>The chord to show beside a command: the chord itself, or null where the platform never delivers it.</summary>
    public static string? Shown(string? chord) => chord == null || ChordArrives == null || ChordArrives(chord) ? chord : null;
}
