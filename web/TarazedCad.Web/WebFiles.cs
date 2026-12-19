using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using TarazedCad.Core.Session;
using TarazedCad.Platform;
using TarazedCad.UI.Screen;

namespace TarazedCad.Web;

// Files in the browser. A page cannot see the user's disk: the browser shows its own picker and hands over one
// file's bytes, or takes bytes and saves them. So the program keeps working on paths, as on the desktop, in the
// runtime's own in-memory file system, and this part carries files across:
//
//   to open     the page's picker (or a file dropped on the page) -> bytes -> written under /files -> the operator
//               that asked is run again with that path (Workbench.PickFile, ILaterDialogs), exactly as from the
//               Workbench's own file browser.
//   to save     the page's "save as" picker where the browser has one (the name comes back, and a handle stays with
//               the page) or no question at all where it has none -> the operator writes /files/<name> as on the
//               desktop -> the written bytes go to the page, which writes them through the handle or downloads them.
//               A later plain Save rewrites the same path, is noticed here, and goes the same way.
//   to keep     the program's own folder (preferences, autosaves: AppFolder) is copied into the browser's storage
//               for this site whenever a file in it changes, and copied back before the interface starts.
//
// The picker and the confirm box answer later, when the user has answered them; nothing here waits.
public static partial class WebHost
{
    /// <summary>Where files from and for the user's computer are in the runtime's file system.</summary>
    private const string FilesRoot = "/files";

    private static int _asked;
    /// <summary>Pickers shown and not yet answered: what to do with the path, and whether it is to save.</summary>
    private static readonly Dictionary<int, (bool Save, Action<string> Chosen)> Picks = new();
    /// <summary>Questions shown and not yet answered.</summary>
    private static readonly Dictionary<int, Action> Questions = new();

    /// <summary>
    /// A file under <see cref="FilesRoot"/> whose every new content goes to the page: <c>Token</c> names the handle
    /// the page keeps for it (0: none, the page downloads), <c>Stamp</c> is the content last handed over.
    /// </summary>
    private sealed class Outgoing { public int Token; public (long Length, long Ticks)? Stamp; }
    private static readonly Dictionary<string, Outgoing> Watched = new(StringComparer.Ordinal);

    /// <summary>The program's own folder as it was last copied into the browser's storage: path below it -> content stamp.</summary>
    private static readonly Dictionary<string, (long Length, long Ticks)> Stored = new(StringComparer.Ordinal);
    /// <summary>And what was in each file then (a sum of its bytes): a file written again with the same content is not copied again.</summary>
    private static readonly Dictionary<string, ulong> StoredSum = new(StringComparer.Ordinal);
    private static double _lastKept = double.NegativeInfinity, _lastPrefs = double.NegativeInfinity;
    private static Autosave? _autosave;
    /// <summary>The design has been changed by the user since the page built or opened it (the sample the page starts with is not "unsaved work").</summary>
    private static bool _touched, _dirtyShown;
    private static string? _recovery;
    /// <summary>The last thing that went wrong with files, said once.</summary>
    private static string? _lastTrouble;

    // ---------------------------------------------------------------- asked by the Workbench

    private sealed partial class Services : ILaterDialogs
    {
        public bool PickFileLater(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, Action<string> chosen)
        {
            if (_sweeping) return SweepPick(title, save, filters, defaultName, chosen);
            int id = ++_asked;
            Picks[id] = (save, chosen);
            // "Label|.ext,.ext" a line: what the browser's picker wants ("*.step;*.stp" is ".step,.stp" there; a
            // pattern that is not a plain extension is left out, and "all files" is the picker's own).
            var types = filters.Select(f => f.Label + "|" + string.Join(",", f.Pattern.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => p.StartsWith("*.", StringComparison.Ordinal) && p.Length > 2 && !p[2..].Contains('*')).Select(p => p[1..])));
            PickFile(id, save, title, defaultName ?? "", string.Join("\n", types));
            return true;
        }

        public bool ConfirmLater(string title, string message, string acceptLabel, Action accepted)
        {
            if (_sweeping) { SweepSaid.Add($"asks: \"{message}\" [{acceptLabel}]"); return true; }
            int id = ++_asked;
            Questions[id] = accepted;
            ConfirmBox(id, message);
            return true;
        }
    }

    // ---------------------------------------------------------------- answers from the page

    /// <summary>
    /// The picker was answered. To open: the file's name and bytes (already written by <see cref="Incoming"/>).
    /// To save: the name to save under. <paramref name="token"/> names the handle the page keeps for the file,
    /// 0 if it has none. <paramref name="name"/> empty: the user gave up.
    /// </summary>
    [JSExport]
    internal static void Picked(int id, string name, int token)
    {
        if (!Picks.Remove(id, out var pick) || name.Length == 0) return;
        string path = Path.Combine(FilesRoot, Safe(name));
        Directory.CreateDirectory(FilesRoot);
        if (pick.Save) Watched[path] = new Outgoing { Token = token, Stamp = null };           // whatever is written goes out
        else if (!File.Exists(path)) { Say($"The file {name} did not arrive."); return; }
        else Watched[path] = new Outgoing { Token = token, Stamp = Stamp(path) };               // as it came: nothing to send back yet
        Run(() => pick.Chosen(path));
    }

    /// <summary>The question was answered.</summary>
    [JSExport]
    internal static void Confirmed(int id, bool yes)
    {
        if (!Questions.Remove(id, out var accepted) || !yes) return;
        Run(accepted);
    }

    /// <summary>
    /// The bytes of a file coming in (picked to open, or dropped on the page), written under <see cref="FilesRoot"/>.
    /// Returns the path. The worker has put the bytes into the runtime's memory at <paramref name="at"/> (see
    /// worker.js): this takes them from there, and frees that memory.
    /// </summary>
    [JSExport]
    internal static string Incoming(string name, IntPtr at, int length)
    {
        Directory.CreateDirectory(FilesRoot);
        string path = Path.Combine(FilesRoot, Safe(name));
        try
        {
            unsafe { using var file = File.Create(path); file.Write(new ReadOnlySpan<byte>((void*)at, length)); }
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(at); }
        return path;
    }

    /// <summary>Room in the runtime's memory for a file coming in: the worker copies the bytes there and calls <see cref="Incoming"/> or <see cref="Restore"/>.</summary>
    [JSExport]
    internal static IntPtr Room(int length) => System.Runtime.InteropServices.Marshal.AllocHGlobal(Math.Max(1, length));

    /// <summary>
    /// Files were dropped on the page at this place (their bytes already written: the paths, one a line). As on
    /// the desktop: a design is opened, anything else is inserted into the design.
    /// </summary>
    [JSExport]
    internal static void Dropped(string paths)
    {
        if (_wb == null) return;
        foreach (var p in paths.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            Watched[p] = new Outgoing { Token = 0, Stamp = Stamp(p) };
            _wb.Post(() =>
            {
                var args = new Dictionary<string, object?> { ["file_path"] = p };
                if (string.Equals(Path.GetExtension(p), ".apx", StringComparison.OrdinalIgnoreCase)) _wb.Call("wm.open", args);
                else _wb.Call("insert.file", args);
            });
        }
        RequestFrame();
    }

    /// <summary>
    /// The installed app was started with this file (a double click on a design in the system's file manager: the
    /// manifest's file_handlers), or was handed it while running. Its bytes are written already (the path); the page
    /// keeps the handle under <paramref name="token"/>, so a later Save writes back to the same file where the
    /// browser allows, exactly as for a file opened through the picker. It is opened as File > Open would: with the
    /// usual question if there is unsaved work. The Welcome dialog, if it is up, goes: the visitor came for the file.
    /// </summary>
    [JSExport]
    internal static void Launched(string path, int token)
    {
        if (_wb == null) return;
        Watched[path] = new Outgoing { Token = token, Stamp = Stamp(path) };
        _wb.CloseWelcomeDialog();
        _wb.Post(() => _wb.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = path }));
        _wb.RequestRedraw();
        RequestFrame();
    }

    private static void Run(Action what)
    {
        try { what(); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            _wb?.Report(Core.Ops.ReportLevel.Error, e.Message);
        }
        HandOver();
        _wb?.RequestRedraw();
        RequestFrame();
    }

    /// <summary>A file name with nothing in it that would lead out of the folder.</summary>
    private static string Safe(string name)
    {
        name = Path.GetFileName(name.Replace('\\', '/'));
        return name.Length == 0 || name == "." || name == ".." ? "file" : name;
    }

    private static (long Length, long Ticks) Stamp(string path)
    {
        var info = new FileInfo(path);
        return (info.Length, info.LastWriteTimeUtc.Ticks);
    }

    // ---------------------------------------------------------------- out to the user's computer

    /// <summary>
    /// Hands to the page every watched file that has been written since it was last handed over. Called after
    /// anything that may have saved: an operator run again with its path, and every frame (a plain Save writes the
    /// design's own path with no picker in between).
    /// </summary>
    private static void HandOver()
    {
        // The design's own file is watched even if it got its path some other way (the Workbench's file browser).
        if (_session?.FilePath is { } own && own.StartsWith(FilesRoot + "/", StringComparison.Ordinal) && !Watched.ContainsKey(own) && File.Exists(own))
            Watched[own] = new Outgoing { Token = 0, Stamp = Stamp(own) };
        foreach (var (path, o) in Watched)
        {
            if (!File.Exists(path)) continue;
            var now = Stamp(path);
            if (o.Stamp == now) continue;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (IOException) { continue; }                                   // still being written: next time
            o.Stamp = now;
            Deliver(o.Token, Path.GetFileName(path), bytes);
        }
    }

    // ---------------------------------------------------------------- what outlives the page

    /// <summary>
    /// A file of the program's own folder as the browser's storage has it, put back before the interface starts
    /// (<paramref name="below"/>: its path below the folder, with forward slashes). The bytes are in the runtime's
    /// memory at <paramref name="at"/>, as for <see cref="Incoming"/>.
    /// </summary>
    [JSExport]
    internal static void Restore(string below, IntPtr at, int length)
    {
        try
        {
            if (below.Split('/').Any(part => part is "" or "." or "..")) return;
            string path = Path.Combine(AppFolder.Path, below);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            unsafe { using var file = File.Create(path); file.Write(new ReadOnlySpan<byte>((void*)at, length)); }
            Stored[below] = Stamp(path);
            unsafe { StoredSum[below] = Sum(new ReadOnlySpan<byte>((void*)at, length)); }
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(at); }
    }

    /// <summary>
    /// Copies what has changed in the program's own folder into the browser's storage, and takes out of it what is
    /// gone. A handful of small files (the preferences, an autosave and its note): looked over at most once a second.
    /// </summary>
    private static void Keep(double now, bool atOnce = false)
    {
        if (!atOnce && now - _lastKept < 1) return;
        _lastKept = now;
        string root = AppFolder.Path;
        if (!Directory.Exists(root)) return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (path.EndsWith(".tmp", StringComparison.Ordinal)) continue;        // half written
            string below = Path.GetRelativePath(root, path).Replace('\\', '/');
            seen.Add(below);
            var stamp = Stamp(path);
            if (Stored.TryGetValue(below, out var had) && had == stamp) continue;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (IOException) { continue; }
            Stored[below] = stamp;
            ulong sum = Sum(bytes);
            if (StoredSum.TryGetValue(below, out var was) && was == sum) continue;
            StoredSum[below] = sum;
            Store(below, bytes);
        }
        foreach (var gone in Stored.Keys.Where(k => !seen.Contains(k)).ToList()) { Stored.Remove(gone); StoredSum.Remove(gone); Unstore(gone); }
    }

    /// <summary>A sum of a file's bytes (FNV-1a), to tell whether its content has changed.</summary>
    private static ulong Sum(ReadOnlySpan<byte> bytes)
    {
        ulong h = 14695981039346656037;
        foreach (byte b in bytes) { h ^= b; h *= 1099511628211; }
        return h;
    }

    /// <summary>
    /// An autosave left in the browser's storage by a page that was closed, or crashed, with unsaved changes: what
    /// to ask the user ("" if there is none). The desktop tells a crashed TarazedCad from a running one by its
    /// process; a page has no such thing, and whatever autosave is there when it starts is from before.
    /// </summary>
    [JSExport]
    internal static string Recovery()
    {
        _recovery = null;
        string dir = Autosave.DefaultDirectory;
        if (!Directory.Exists(dir)) return "";
        foreach (var note in Directory.GetFiles(dir, "autosave-*.json").OrderByDescending(File.GetLastWriteTimeUtc))
        {
            if (!File.Exists(Path.ChangeExtension(note, ".apx"))) continue;
            string name = "Untitled"; DateTime when = File.GetLastWriteTimeUtc(note);
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(note));
                if (doc.RootElement.TryGetProperty("DocumentName", out var n) && n.GetString() is { Length: > 0 } s) name = s;
                if (doc.RootElement.TryGetProperty("SavedAtUtc", out var t) && t.TryGetDateTime(out var at)) when = at;
            }
            catch (Exception e) when (e is JsonException or IOException) { continue; }
            _recovery = note;
            when = when.ToLocalTime();
            return $"TarazedCad was closed while \"{name}\" had unsaved changes (autosaved {when:HH:mm} on {when:yyyy-MM-dd}).\n\nOpen the recovered copy?";
        }
        return "";
    }

    /// <summary>The answer to <see cref="Recovery"/>: opens the autosave in place of the sample, or sets it aside (the "declined" folder, as on the desktop).</summary>
    [JSExport]
    internal static string Recover(bool yes)
    {
        if (_recovery == null || _session == null) return "";
        string note = _recovery, archive = Path.ChangeExtension(note, ".apx");
        _recovery = null;
        string name = "", original = "";
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(note));
            if (doc.RootElement.TryGetProperty("DocumentName", out var n)) name = n.GetString() ?? "";
            if (doc.RootElement.TryGetProperty("OriginalPath", out var o)) original = o.GetString() ?? "";
        }
        catch (Exception e) when (e is JsonException or IOException) { }
        // The file the design was first opened from was in the last page's memory and is gone: the recovered design is untitled until it is saved.
        var file = new RecoveryFile(archive, note, name, null, File.GetLastWriteTimeUtc(note), 0);
        if (!yes) { Autosave.SetAside(file); return ""; }
        try
        {
            Autosave.Recover(_session, file);
            _touched = true;
            return $"Recovered \"{(name.Length > 0 ? name : "Untitled")}\". Save it to keep it.";
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            return $"Could not open the autosave: {e.Message}";
        }
    }

    /// <summary>After the Workbench is set up: autosaving starts, and the design counts as untouched.</summary>
    private static void StartKeeping()
    {
        if (_session == null || _wb == null) return;
        _session.Changed += () => _touched = true;
        _autosave = new Autosave(_session, Autosave.DefaultDirectory, TimeSpan.FromMinutes(Math.Max(0, _wb.Prefs.AutosaveMinutes)));
    }

    /// <summary>Each frame: what was saved goes out, the autosave has its turn, the program's folder is kept, and the page hears whether there is unsaved work.</summary>
    private static void AfterFrame(double now)
    {
        if (_session == null || _wb == null) return;
        HandOver();
        if (_autosave != null)
        {
            _autosave.Interval = TimeSpan.FromMinutes(Math.Max(0, _wb.Prefs.AutosaveMinutes));
            _autosave.Tick(DateTime.UtcNow);
        }
        // The desktop writes the preferences when it closes. A page is not told in time that it is being closed, so
        // they are written every few seconds (and copied into the browser's storage only if they have changed).
        if (now - _lastPrefs > 5)
        {
            _lastPrefs = now;
            try { _wb.Prefs.Save(); } catch (IOException) { }
        }
        Keep(now);
        bool dirty = _touched && _session.IsDirty;
        if (!_session.IsDirty) _touched = false;                  // saved, or a design just opened: untouched again
        if (dirty != _dirtyShown) { _dirtyShown = dirty; ShowDirty(dirty); }
    }

    /// <summary>For the tests: writes the autosave now, whatever the interval, and keeps it. Returns whether it wrote.</summary>
    [JSExport]
    internal static bool AutosaveNow()
    {
        bool wrote = _autosave?.WriteNow(DateTime.UtcNow) ?? false;
        Keep(0, atOnce: true);
        return wrote;
    }

    private static void Say(string what) => _wb?.Report(Core.Ops.ReportLevel.Warning, what);

    /// <summary>Has the page show its picker: to open a file, or (where the browser has one) to say where to save. <paramref name="types"/>: "Label|.ext,.ext" a line.</summary>
    [JSImport("pickFile", "tarazed-host")]
    private static partial void PickFile(int id, bool save, string title, string suggestedName, string types);
    /// <summary>Has the page ask a yes-or-no question.</summary>
    [JSImport("confirmBox", "tarazed-host")]
    private static partial void ConfirmBox(int id, string message);
    /// <summary>Hands a saved file to the page: written through the handle <paramref name="token"/> names, or downloaded.</summary>
    [JSImport("deliver", "tarazed-host")]
    private static partial void Deliver(int token, string name, [JSMarshalAs<JSType.MemoryView>] Span<byte> bytes);
    /// <summary>Puts a file of the program's own folder into the browser's storage.</summary>
    [JSImport("store", "tarazed-host")]
    private static partial void Store(string below, [JSMarshalAs<JSType.MemoryView>] Span<byte> bytes);
    /// <summary>Takes a file out of the browser's storage.</summary>
    [JSImport("unstore", "tarazed-host")]
    private static partial void Unstore(string below);
    /// <summary>Tells the page whether there is unsaved work (it asks before it is left, then).</summary>
    [JSImport("showDirty", "tarazed-host")]
    private static partial void ShowDirty(bool dirty);
}
