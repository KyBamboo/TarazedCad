using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TarazedCad.Platform.Dialogs;

/// <summary>
/// Native open/save file dialogs and a yes/no confirmation. Windows uses the common dialogs (comdlg32), macOS drives
/// <c>osascript</c>, and Linux uses <c>zenity</c> then <c>kdialog</c>. When no dialog facility exists every method returns
/// null with <c>available = false</c> (or null from <see cref="Confirm"/>) and the caller should fall back to an in-app dialog.
/// A cancelled dialog returns null with <c>available = true</c>.
/// Filters are (label, pattern) pairs where the pattern lists globs separated by semicolons, e.g. <c>("STEP", "*.step;*.stp")</c>.
/// </summary>
public static class NativeDialogs
{
    /// <summary>Directory the next dialog starts in (updated after every successful selection).</summary>
    public static string? InitialDirectory { get; set; }

    /// <summary>True when some native dialog backend appears usable on this machine.</summary>
    public static bool IsAvailable => OperatingSystem.IsWindows() || (HasDisplay() && Backend() != DialogBackend.None);

    /// <summary>Shows an open-file dialog.</summary>
    /// <param name="title">Dialog title.</param>
    /// <param name="filters">File type filters.</param>
    /// <param name="available">False when no native dialog could be shown.</param>
    /// <param name="idle">Called repeatedly (about every 50 ms) while an external dialog process is running, so the caller can keep pumping window events.</param>
    public static string? OpenFile(string title, IReadOnlyList<(string Label, string Pattern)> filters, out bool available, Action? idle = null) =>
        Show(false, title, filters, null, out available, idle);

    /// <summary>Shows a save-file dialog with an optional default file name; the dialog asks before overwriting.</summary>
    public static string? SaveFile(string title, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, out bool available, Action? idle = null) =>
        Show(true, title, filters, defaultName, out available, idle);

    /// <summary>
    /// Asks a question with an accept and a cancel button. Returns true when accepted, false when cancelled and null when
    /// no native dialog is available.
    /// </summary>
    public static bool? Confirm(string title, string message, string acceptLabel = "OK", string cancelLabel = "Cancel", Action? idle = null)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return WindowsConfirm(title, message);
            if (OperatingSystem.IsMacOS())
            {
                if (!Run("osascript", new[] { "-e", MacConfirmScript(title, message, acceptLabel, cancelLabel) }, idle, out var code, out var stdout, out _)) return null;
                return MacConfirmAccepted(code, stdout, acceptLabel);
            }
            if (!HasDisplay()) return null;
            switch (Backend())
            {
                case DialogBackend.Zenity:
                {
                    // zenity --question exits 0 for OK and 1 for Cancel; a 1 can also come from failing to open the
                    // display, hence the stderr check. Any other code is a failure.
                    if (!Run("zenity", new[] { "--question", "--title=" + title, "--text=" + message, "--ok-label=" + acceptLabel, "--cancel-label=" + cancelLabel },
                            idle, out var code, out _, out var err)) return null;
                    if (code != 0 && code != 1) return null;
                    if (code == 1 && LooksLikeNoDisplay(err)) return null;
                    return code == 0;
                }
                case DialogBackend.KDialog:
                {
                    // kdialog --warningcontinuecancel exits 0 for Continue and non-zero for Cancel.
                    if (!Run("kdialog", new[] { "--title", title, "--warningcontinuecancel", message, "--continue-label", acceptLabel, "--cancel-label", cancelLabel },
                            idle, out var code, out _, out var err)) return null;
                    if (code != 0 && LooksLikeNoDisplay(err)) return null;
                    return code == 0;
                }
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        return null;
    }

    /// <summary>
    /// The system's folder chooser, opened at <paramref name="start"/> where the system allows. Null when cancelled;
    /// <paramref name="available"/> is false where there is no chooser (no display, no zenity or kdialog).
    /// </summary>
    public static string? PickFolder(string title, string? start, out bool available, Action? idle = null)
    {
        available = true;
        var dir = !string.IsNullOrEmpty(start) && Directory.Exists(start) ? start : StartDirectory();
        try
        {
            if (OperatingSystem.IsWindows()) return WindowsFolder(title);
            if (OperatingSystem.IsMacOS())
            {
                var script = $"POSIX path of (choose folder with prompt {AppleQuote(title)} default location (POSIX file {AppleQuote(dir)}))";
                if (!Run("osascript", new[] { "-e", script }, idle, out var mc, out var mo, out _)) { available = false; return null; }
                if (mc != 0 || FirstLine(mo) is not { } chosen) return null;
                // ("choose folder" ends the path with '/'; the root stays "/".)
                return chosen.Length > 1 ? chosen.TrimEnd('/') : chosen;
            }
            if (!HasDisplay()) { available = false; return null; }
            switch (Backend())
            {
                case DialogBackend.Zenity:
                {
                    if (!Run("zenity", new[] { "--file-selection", "--directory", "--title=" + title, "--filename=" + dir + Path.DirectorySeparatorChar }, idle, out var code, out var stdout, out var stderr)) { available = false; return null; }
                    if (code == 0) return FirstLine(stdout);
                    if (LooksLikeNoDisplay(stderr)) available = false;
                    return null;
                }
                case DialogBackend.KDialog:
                {
                    if (!Run("kdialog", new[] { "--title", title, "--getexistingdirectory", dir }, idle, out var code, out var stdout, out var stderr)) { available = false; return null; }
                    available = !(code != 0 && LooksLikeNoDisplay(stderr));
                    return code == 0 ? FirstLine(stdout) : null;
                }
                default: available = false; return null;
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or DllNotFoundException or EntryPointNotFoundException)
        {
            available = false;
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BrowseInfo
    {
        public IntPtr Owner;
        public IntPtr Root;
        public IntPtr DisplayName;
        public IntPtr Title;
        public uint Flags;
        public IntPtr Callback;
        public IntPtr Param;
        public int Image;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHBrowseForFolderW")]
    private static extern IntPtr SHBrowseForFolder(ref BrowseInfo bi);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetPathFromIDListW")]
    private static extern bool SHGetPathFromIDList(IntPtr pidl, IntPtr path);

    /// <summary>The Windows folder chooser (the program's main thread is a single-threaded COM apartment, as it needs).</summary>
    private static string? WindowsFolder(string title)
    {
        const uint BIF_RETURNONLYFSDIRS = 0x1, BIF_NEWDIALOGSTYLE = 0x40;
        IntPtr name = IntPtr.Zero, titlePtr = IntPtr.Zero, path = IntPtr.Zero, pidl = IntPtr.Zero;
        try
        {
            name = Marshal.AllocHGlobal(260 * 2);
            path = Marshal.AllocHGlobal(1024 * 2);
            titlePtr = Marshal.StringToHGlobalUni(title);
            var bi = new BrowseInfo { Owner = GetForegroundWindow(), DisplayName = name, Title = titlePtr, Flags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE };
            pidl = SHBrowseForFolder(ref bi);
            if (pidl == IntPtr.Zero) return null;
            return SHGetPathFromIDList(pidl, path) ? Marshal.PtrToStringUni(path) : null;
        }
        finally
        {
            if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
            if (name != IntPtr.Zero) Marshal.FreeHGlobal(name);
            if (path != IntPtr.Zero) Marshal.FreeHGlobal(path);
            if (titlePtr != IntPtr.Zero) Marshal.FreeHGlobal(titlePtr);
        }
    }

    private static string? Show(bool save, string title, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, out bool available, Action? idle)
    {
        available = true;
        filters ??= Array.Empty<(string, string)>();
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var r = WindowsDialog(save, title, filters, defaultName);
                if (r != null) Remember(r);
                return r;
            }
            if (OperatingSystem.IsMacOS())
            {
                var r = MacDialog(save, title, filters, defaultName, idle, out available);
                if (r != null) Remember(r);
                return r;
            }
            if (!HasDisplay()) { available = false; return null; }
            string? result;
            switch (Backend())
            {
                case DialogBackend.Zenity: result = Zenity(save, title, filters, defaultName, idle, out available); break;
                case DialogBackend.KDialog: result = KDialog(save, title, filters, defaultName, idle, out available); break;
                default: available = false; return null;
            }
            if (result != null) Remember(result);
            return result;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or DllNotFoundException or EntryPointNotFoundException)
        {
            available = false;
            return null;
        }
    }

    private static void Remember(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) InitialDirectory = dir;
        }
        catch (ArgumentException) { }
    }

    /// <summary>
    /// Where a dialog opens: the last used folder if it still exists, else Documents, else the current directory.
    /// </summary>
    private static string StartDirectory()
    {
        var d = InitialDirectory;
        if (!string.IsNullOrEmpty(d) && Directory.Exists(d)) return d;
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return !string.IsNullOrEmpty(docs) && Directory.Exists(docs) ? docs : Environment.CurrentDirectory;
    }

    /// <summary>The individual globs of a filter pattern ("*.step;*.stp" gives "*.step" and "*.stp").</summary>
    private static IEnumerable<string> Globs(string pattern) =>
        pattern.Split(new[] { ';', ' ', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The extension of the first plain "*.ext" glob, used as the save dialog's default extension.</summary>
    private static string? FirstExtension(IReadOnlyList<(string Label, string Pattern)> filters)
    {
        foreach (var (_, pat) in filters)
            foreach (var g in Globs(pat))
                if (g.StartsWith("*.", StringComparison.Ordinal) && g.Length > 2 && g.IndexOf('*', 2) < 0)
                    return g[2..];
        return null;
    }

    // ------------------------------------------------------------------ process helpers (Linux, macOS)

    private enum DialogBackend { None, Zenity, KDialog }
    private static DialogBackend? s_backend;

    /// <summary>The Linux dialog tool to use, looked up once: zenity (GTK) first, then kdialog (KDE).</summary>
    private static DialogBackend Backend()
    {
        if (s_backend is { } b) return b;
        b = FindInPath("zenity") != null ? DialogBackend.Zenity : FindInPath("kdialog") != null ? DialogBackend.KDialog : DialogBackend.None;
        s_backend = b;
        return b;
    }

    private static bool HasDisplay()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) return true;
        // An X11 (DISPLAY) or Wayland (WAYLAND_DISPLAY) session must exist for a dialog to appear.
        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
    }

    private static string? FindInPath(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir, exe);
                if (File.Exists(full)) return full;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    /// <summary>Heuristic: stderr text that means the tool ran but could not reach a display.</summary>
    private static bool LooksLikeNoDisplay(string stderr) =>
        stderr.Contains("cannot open display", StringComparison.OrdinalIgnoreCase) || stderr.Contains("Cannot connect to display", StringComparison.OrdinalIgnoreCase) ||
        stderr.Contains("could not connect to display", StringComparison.OrdinalIgnoreCase) || stderr.Contains("no display", StringComparison.OrdinalIgnoreCase) ||
        stderr.Contains("Failed to open display", StringComparison.OrdinalIgnoreCase) || stderr.Contains("Gtk-WARNING", StringComparison.Ordinal) && stderr.Contains("display", StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs a tool, pumping <paramref name="idle"/> while it runs. False when the program could not be started.</summary>
    private static bool Run(string exe, IEnumerable<string> args, Action? idle, out int exitCode, out string stdout, out string stderr)
    {
        exitCode = -1; stdout = stderr = string.Empty;
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process? p;
        try { p = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception) { return false; }
        if (p == null) return false;
        using (p)
        {
            // Read both pipes asynchronously: a child that fills a pipe nobody reads would block forever.
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            // Poll every 50 ms so the caller can keep its own window responsive while the dialog is open.
            while (!p.WaitForExit(50)) idle?.Invoke();
            p.WaitForExit(); // flush the async readers
            exitCode = p.ExitCode;
            stdout = o.GetAwaiter().GetResult();
            stderr = e.GetAwaiter().GetResult();
        }
        return true;
    }

    private static string? FirstLine(string s)
    {
        var line = s.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim('\r', '\n');
        return string.IsNullOrWhiteSpace(line) ? null : line;
    }

    // ------------------------------------------------------------------ Linux: zenity / kdialog

    private static string? Zenity(bool save, string title, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, Action? idle, out bool available)
    {
        var args = new List<string> { "--file-selection", "--title=" + title };
        var start = StartDirectory();
        // --filename: for a save, a full path pre-fills the file name; for an open, a trailing separator opens the
        // folder with no file selected.
        if (save)
        {
            args.Add("--save");
            args.Add("--confirm-overwrite");
            args.Add("--filename=" + Path.Combine(start, string.IsNullOrEmpty(defaultName) ? "" : defaultName));
        }
        else args.Add("--filename=" + start + Path.DirectorySeparatorChar);
        // zenity filter syntax: "Label | *.a *.b".
        foreach (var (label, pattern) in filters)
            args.Add($"--file-filter={label} | {string.Join(' ', Globs(pattern))}");
        if (filters.Count > 0) args.Add("--file-filter=All files | *");

        if (!Run("zenity", args, idle, out var code, out var stdout, out var stderr)) { available = false; return null; }
        available = true;
        if (code == 0) return FirstLine(stdout);
        if (LooksLikeNoDisplay(stderr)) available = false; // exit code 1 alone means "cancelled"
        return null;
    }

    private static string? KDialog(bool save, string title, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, Action? idle, out bool available)
    {
        // kdialog filter syntax: one "*.a *.b|Label" entry per line.
        var filter = string.Join('\n', filters.Select(f => $"{string.Join(' ', Globs(f.Pattern))}|{f.Label}").Append("*|All files"));
        var start = save ? Path.Combine(StartDirectory(), defaultName ?? "") : StartDirectory();
        var args = new List<string> { "--title", title, save ? "--getsavefilename" : "--getopenfilename", start, filter };
        if (!Run("kdialog", args, idle, out var code, out var stdout, out var stderr)) { available = false; return null; }
        available = !(code != 0 && LooksLikeNoDisplay(stderr));
        return code == 0 ? FirstLine(stdout) : null;
    }

    // ------------------------------------------------------------------ macOS: osascript

    /// <summary>
    /// The AppleScript behind <see cref="Confirm"/>: a "display dialog" that prints the name of the button clicked.
    /// </summary>
    /// <remarks>
    /// Only a button named exactly "Cancel" counts as cancel by itself; any other button, such as "Set Aside", just
    /// returns, so osascript exits 0 for both buttons. "cancel button" marks ours: clicking it (or Esc) raises error -128
    /// ("User canceled") and osascript exits non-zero.
    /// </remarks>
    internal static string MacConfirmScript(string title, string message, string acceptLabel, string cancelLabel) =>
        $"button returned of (display dialog {AppleQuote(message)} with title {AppleQuote(title)} " +
        $"buttons {{{AppleQuote(cancelLabel)}, {AppleQuote(acceptLabel)}}} default button {AppleQuote(cancelLabel)} " +
        $"cancel button {AppleQuote(cancelLabel)} with icon caution)";

    /// <summary>
    /// Accepted only when osascript exited 0 and printed the accept button's name; a cancel (error -128), any other
    /// failure or any other answer counts as not accepted.
    /// </summary>
    internal static bool MacConfirmAccepted(int exitCode, string stdout, string acceptLabel) =>
        exitCode == 0 && stdout.TrimEnd('\r', '\n') == acceptLabel;

    /// <summary>An AppleScript string literal: backslashes and double quotes escaped, wrapped in quotes.</summary>
    private static string AppleQuote(string s) => "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string? MacDialog(bool save, string title, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, Action? idle, out bool available)
    {
        string script;
        var dir = StartDirectory();
        if (save)
        {
            // "choose file name" returns a file reference; "POSIX path of" turns it into a /Users/... path.
            script = $"POSIX path of (choose file name with prompt {AppleQuote(title)}" +
                     (string.IsNullOrEmpty(defaultName) ? "" : $" default name {AppleQuote(defaultName)}") +
                     $" default location (POSIX file {AppleQuote(dir)}))";
        }
        else
        {
            // "of type" takes bare extensions (step, not *.step); patterns with other wildcards cannot be expressed
            // and are left out.
            var exts = filters.SelectMany(f => Globs(f.Pattern)).Where(g => g.StartsWith("*.", StringComparison.Ordinal) && g.Length > 2 && g.IndexOf('*', 2) < 0)
                .Select(g => AppleQuote(g[2..])).Distinct().ToList();
            script = $"POSIX path of (choose file with prompt {AppleQuote(title)}" +
                     (exts.Count > 0 ? $" of type {{{string.Join(", ", exts)}}}" : "") +
                     $" default location (POSIX file {AppleQuote(dir)}))";
        }
        if (!Run("osascript", new[] { "-e", script }, idle, out var code, out var stdout, out _)) { available = false; return null; }
        available = true;
        return code == 0 ? FirstLine(stdout) : null;
    }

    // ------------------------------------------------------------------ Windows: comdlg32

    /// <summary>
    /// The OPENFILENAMEW block of the Open / Save As dialogs, with every pointer as IntPtr because the strings are
    /// marshalled by hand below.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct OpenFileName
    {
        public uint StructSize;
        public IntPtr Owner;
        public IntPtr Instance;
        public IntPtr Filter;
        public IntPtr CustomFilter;
        public uint MaxCustomFilter;
        public uint FilterIndex;
        public IntPtr File;
        public uint MaxFile;
        public IntPtr FileTitle;
        public uint MaxFileTitle;
        public IntPtr InitialDir;
        public IntPtr Title;
        public uint Flags;
        public ushort FileOffset;
        public ushort FileExtension;
        public IntPtr DefExt;
        public IntPtr CustData;
        public IntPtr Hook;
        public IntPtr TemplateName;
        public IntPtr Reserved;
        public uint ReservedDword;
        public uint FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetOpenFileNameW", SetLastError = true)]
    private static extern bool GetOpenFileName(ref OpenFileName ofn);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetSaveFileNameW", SetLastError = true)]
    private static extern bool GetSaveFileName(ref OpenFileName ofn);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBox(IntPtr hwnd, string text, string caption, uint type);

    private const uint OFN_OVERWRITEPROMPT = 0x2, OFN_HIDEREADONLY = 0x4, OFN_NOCHANGEDIR = 0x8, OFN_PATHMUSTEXIST = 0x800,
        OFN_FILEMUSTEXIST = 0x1000, OFN_EXPLORER = 0x80000;

    private static string? WindowsDialog(bool save, string title, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName)
    {
        // Filter string: "description\0pattern\0" pairs ended by an extra \0. Open dialogs with several filters get
        // an "All supported files" entry first.
        var sb = new StringBuilder();
        if (filters.Count > 1 && !save)
        {
            var all = string.Join(';', filters.SelectMany(f => Globs(f.Pattern)).Distinct());
            sb.Append("All supported files (").Append(all).Append('\0').Append(all).Append('\0');
        }
        foreach (var (label, pattern) in filters)
        {
            var pat = string.Join(';', Globs(pattern));
            sb.Append(label).Append(" (").Append(pat).Append(")\0").Append(pat).Append('\0');
        }
        sb.Append("All files (*.*)\0*.*\0\0");

        // The dialog writes the chosen path into this buffer; 32768 characters allows long paths.
        const int MaxFile = 32768;
        IntPtr filter = IntPtr.Zero, file = IntPtr.Zero, titlePtr = IntPtr.Zero, dirPtr = IntPtr.Zero, extPtr = IntPtr.Zero;
        try
        {
            var filterStr = sb.ToString();
            // The filter contains NULs, so it is copied by hand into unmanaged memory with an explicit final NUL
            // (StringToHGlobalUni would stop at the first NUL).
            filter = Marshal.AllocHGlobal((filterStr.Length + 1) * 2);
            Marshal.Copy(filterStr.ToCharArray(), 0, filter, filterStr.Length);
            Marshal.WriteInt16(filter, filterStr.Length * 2, 0);

            file = Marshal.AllocHGlobal(MaxFile * 2);
            // Zero-filled, so the buffer is an empty string unless a default name is copied in (at most MAX_PATH,
            // 260).
            for (int i = 0; i < MaxFile; i++) Marshal.WriteInt16(file, i * 2, 0);
            if (save && !string.IsNullOrEmpty(defaultName))
            {
                var n = defaultName.Length > 260 ? defaultName[..260] : defaultName;
                Marshal.Copy(n.ToCharArray(), 0, file, n.Length);
            }
            titlePtr = Marshal.StringToHGlobalUni(title);
            dirPtr = Marshal.StringToHGlobalUni(StartDirectory());
            var ext = FirstExtension(filters);
            // DefExt is appended when the user types a name without an extension.
            if (save && ext != null) extPtr = Marshal.StringToHGlobalUni(ext);

            var ofn = new OpenFileName
            {
                StructSize = (uint)Marshal.SizeOf<OpenFileName>(),
                // The owner window becomes disabled while the dialog is open, and the dialog appears over it.
                Owner = GetForegroundWindow(),
                Filter = filter,
                FilterIndex = 1,
                File = file,
                MaxFile = MaxFile,
                InitialDir = dirPtr,
                Title = titlePtr,
                DefExt = extPtr,
                Flags = OFN_EXPLORER | OFN_NOCHANGEDIR | OFN_HIDEREADONLY | OFN_PATHMUSTEXIST | (save ? OFN_OVERWRITEPROMPT : OFN_FILEMUSTEXIST),
            };
            bool ok = save ? GetSaveFileName(ref ofn) : GetOpenFileName(ref ofn);
            return ok ? Marshal.PtrToStringUni(file) : null;
        }
        finally
        {
            if (filter != IntPtr.Zero) Marshal.FreeHGlobal(filter);
            if (file != IntPtr.Zero) Marshal.FreeHGlobal(file);
            if (titlePtr != IntPtr.Zero) Marshal.FreeHGlobal(titlePtr);
            if (dirPtr != IntPtr.Zero) Marshal.FreeHGlobal(dirPtr);
            if (extPtr != IntPtr.Zero) Marshal.FreeHGlobal(extPtr);
        }
    }

    private static bool? WindowsConfirm(string title, string message)
    {
        // The Windows message box has fixed Yes / No buttons, so the accept and cancel labels are not used here; No
        // is the default button.
        const uint MB_YESNO = 0x4, MB_ICONWARNING = 0x30, MB_DEFBUTTON2 = 0x100, MB_SETFOREGROUND = 0x10000;
        int r = MessageBox(GetForegroundWindow(), message, title, MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2 | MB_SETFOREGROUND);
        return r == 6; // IDYES
    }
}
