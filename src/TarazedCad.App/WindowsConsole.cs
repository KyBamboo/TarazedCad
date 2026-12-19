using System.Runtime.InteropServices;
using System.Text;

namespace TarazedCad.App;

/// <summary>
/// On Windows the app is a GUI-subsystem executable (no console window when started from Explorer). Started from a
/// terminal it attaches to that terminal so batch output (--script, --render, --help) is visible; with output
/// redirected to a file or pipe it writes UTF-8 there. Messages contain "—" and "×", which the legacy console code
/// page would mangle.
/// <para>
/// Started without any console (double-clicked), output goes to <c>TarazedCad.log</c> next to the executable (or in
/// %LOCALAPPDATA%\TarazedCad when that folder is not writable), and a start-up failure is shown in a message box
/// instead of the process silently disappearing.
/// </para>
/// </summary>
internal static partial class WindowsConsole
{
    // ATTACH_PARENT_PROCESS: attach to the console of the process that started this one (the terminal).
    private const int AttachParentProcess = -1;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(IntPtr hwnd, string text, string caption, uint type);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetStdHandle(int which);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(IntPtr handle);

    // STD_OUTPUT_HANDLE and STD_ERROR_HANDLE for GetStdHandle.
    private const int StdOutput = -11, StdError = -12;

    /// <summary>
    /// True when the standard handle is a real file, pipe or console. Started from Explorer a GUI-subsystem process has
    /// none, and .NET then reports the stream as "redirected" (GetFileType of a null handle is not FILE_TYPE_CHAR).
    /// </summary>
    private static bool HasStdHandle(int which)
    {
        var h = GetStdHandle(which);
        return h != IntPtr.Zero && h != new IntPtr(-1) && GetFileType(h) != 0 /* FILE_TYPE_UNKNOWN */;
    }

    /// <summary>Path of the log file (no console, or an interactive session); null otherwise.</summary>
    public static string? LogPath { get; private set; }

    private static ErrorTracker? s_errors;

    private static bool s_outRedirected, s_errRedirected;

    public static void Configure()
    {
        if (!OperatingSystem.IsWindows()) return;
        var utf8 = new UTF8Encoding(false);
        try { s_outRedirected = HasStdHandle(StdOutput) && Console.IsOutputRedirected; s_errRedirected = HasStdHandle(StdError) && Console.IsErrorRedirected; }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { s_outRedirected = Console.IsOutputRedirected; s_errRedirected = Console.IsErrorRedirected; }
        // TARAZEDCAD_NO_ATTACH=1: behave as if started from Explorer even under a console process (CI check of the log).
        if (!(s_outRedirected && s_errRedirected) && Environment.GetEnvironmentVariable("TARAZEDCAD_NO_ATTACH") != "1")
        {
            try { AttachConsole(AttachParentProcess); }
            catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { }
        }
        try
        {
            // Setting the encoding throws IOException when no console is attached at all.
            Console.OutputEncoding = utf8;
            return;
        }
        catch (IOException) { } // no console attached
        if (s_outRedirected) Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
        if (s_errRedirected) Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
        if (s_outRedirected || s_errRedirected) return;

        // Double-clicked: no console and nothing redirected. Keep a log and remember errors for a message box.
        StartLog(tee: false);
    }

    /// <summary>
    /// Interactive sessions keep a log next to the executable even when a console is attached or output is redirected:
    /// it is what gets looked at when something goes wrong on a user's machine, and a launcher (an antivirus sandbox, a
    /// shortcut) can hand the process a console or pipes nobody reads. The failure message box is still only shown when
    /// output is not redirected (a redirected run is a script or CI job that must not block).
    /// </summary>
    public static void EnsureLog()
    {
        if (!OperatingSystem.IsWindows() || LogPath != null) return;
        StartLog(tee: true);
    }

    private static void StartLog(bool tee)
    {
        var log = OpenLog(new UTF8Encoding(false));
        if (log == null && tee) return;
        TextWriter output = log ?? TextWriter.Null;
        var errors = output;
        // With tee, the console (or pipe) and the log both get the output. Standard error always passes through the
        // ErrorTracker, which keeps its text for the failure message box.
        if (tee) { output = new TeeWriter(Console.Out, output); errors = new TeeWriter(Console.Error, log!); }
        s_errors = new ErrorTracker(errors);
        Console.SetOut(output);
        Console.SetError(s_errors);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Console.Error.WriteLine("Unhandled exception: " + e.ExceptionObject);
            Finish(70);
        };
        var how = !tee ? "no console" : s_outRedirected || s_errRedirected ? "output redirected" : "console attached";
        Console.WriteLine($"TarazedCad started {DateTime.Now:yyyy-MM-dd HH:mm:ss} from {AppContext.BaseDirectory} ({how}){UI.Host.StartupClock.Stamp()}");
    }

    private static StreamWriter? OpenLog(Encoding encoding)
    {
        // TarazedCad.log next to the exe; TarazedCad-<pid>.log when another instance has it open; else the user's local data.
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TarazedCad");
        foreach (var (dir, name) in new[] { (AppContext.BaseDirectory, "TarazedCad.log"), (AppContext.BaseDirectory, $"TarazedCad-{Environment.ProcessId}.log"), (local, "TarazedCad.log") })
        {
            try
            {
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, name);
                KeepEarlierLogs(path);
                var w = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read), encoding) { AutoFlush = true };
                LogPath = path;
                return w;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>How many logs of earlier runs are kept next to the current one.</summary>
    private const int EarlierLogs = 5;

    /// <summary>
    /// Before a new log is started, the logs of the runs before it move up one place: TarazedCad.log becomes
    /// TarazedCad.1.log, TarazedCad.1.log becomes TarazedCad.2.log, and so on; the oldest (TarazedCad.5.log) is dropped. Starting
    /// the program again therefore no longer wipes the log of the run in which something went wrong.
    /// </summary>
    private static void KeepEarlierLogs(string path)
    {
        // "…/TarazedCad.log" → "…/TarazedCad.<n>.log"
        string Numbered(int n) => Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}.{n}{Path.GetExtension(path)}");
        try
        {
            if (!File.Exists(path)) return;
            // The last log is moved aside first. If that fails (another running TarazedCad still has it open) nothing
            // else is touched.
            var aside = path + ".moving";
            File.Move(path, aside, overwrite: true);
            // Then the numbered ones, oldest first, so each move lands on a free name.
            for (int n = EarlierLogs - 1; n >= 1; n--)
                if (File.Exists(Numbered(n))) File.Move(Numbered(n), Numbered(n + 1), overwrite: true);
            File.Move(aside, Numbered(1), overwrite: true);
        }
        // A log that is open in another running TarazedCad, or a read-only folder: the new log then goes where OpenLog
        // tries next, and the earlier logs stay as they are.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Called with the exit code: when the app ran without a console and failed, shows what went wrong (the error
    /// output) in a message box, since there is nowhere else to see it.
    /// </summary>
    public static void Finish(int exitCode)
    {
        if (!OperatingSystem.IsWindows() || s_errors == null || exitCode == 0 || s_outRedirected || s_errRedirected) return;
        var text = s_errors.Text.Trim();
        if (text.Length == 0) text = $"TarazedCad stopped with exit code {exitCode}.";
        if (text.Length > 3000) text = "…" + text[^3000..];
        if (LogPath != null) text += $"\n\nLog: {LogPath}";
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_NO_MESSAGEBOX") == "1") return; // unattended (CI)
        try { MessageBox(IntPtr.Zero, text, "TarazedCad", 0x10 /* MB_ICONERROR */ | 0x10000 /* MB_SETFOREGROUND */); }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { }
        s_errors = null; // once
    }

    /// <summary>Writes to two writers (console and log).</summary>
    private sealed class TeeWriter : TextWriter
    {
        private readonly TextWriter _a, _b;
        public TeeWriter(TextWriter a, TextWriter b) { _a = a; _b = b; }
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) { _a.Write(value); _b.Write(value); }
        public override void Write(string? value) { _a.Write(value); _b.Write(value); }
        public override void WriteLine(string? value) { _a.WriteLine(value); _b.WriteLine(value); }
        public override void Flush() { _a.Flush(); _b.Flush(); }
    }

    /// <summary>Writes through to the log and keeps the error text for <see cref="Finish"/>.</summary>
    private sealed class ErrorTracker : TextWriter
    {
        private readonly TextWriter _inner;
        private readonly StringBuilder _text = new();
        public ErrorTracker(TextWriter inner) { _inner = inner; }
        public override Encoding Encoding => Encoding.UTF8;
        public string Text { get { lock (_text) return _text.ToString(); } }
        public override void Write(char value) { lock (_text) _text.Append(value); _inner.Write(value); }
        public override void Write(string? value) { lock (_text) _text.Append(value); _inner.Write(value); }
        public override void WriteLine(string? value) { lock (_text) _text.AppendLine(value); _inner.WriteLine(value); }
        public override void Flush() => _inner.Flush();
    }
}
