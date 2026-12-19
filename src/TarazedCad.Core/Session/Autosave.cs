using System.Diagnostics;
using System.Text.Json;
using TarazedCad.Core.IO;

namespace TarazedCad.Core.Session;

/// <summary>An autosave left behind by an TarazedCad process that did not exit normally.</summary>
public sealed record RecoveryFile(string ArchivePath, string InfoPath, string DocumentName, string? OriginalPath, DateTime SavedAtUtc, int ProcessId);

/// <summary>
/// Periodic crash-recovery copies of the open design. While the design has unsaved changes, the full archive
/// (document, history, journal) is written every <see cref="Interval"/> to <c>autosave-&lt;pid&gt;.apx</c> in the
/// autosave folder, next to a small JSON note naming the design. Saving the design, or quitting normally, deletes them;
/// a crash leaves them for <see cref="FindOrphans"/> to offer at the next start. Autosaving never touches the design's
/// own file, its dirty flag or its version list.
/// </summary>
public sealed class Autosave
{
    private readonly CadSession _session;
    // Set by any session change, cleared by a write: avoids rewriting an identical autosave every interval.
    private bool _changed;
    // UTC time of the last write attempt (successful or not); MinValue so the first change is saved at once.
    private DateTime _lastWrite = DateTime.MinValue;

    // Which of this process's designs it is (one window, several tabs); null for a host with a single design.
    private readonly int? _slot;

    /// <param name="slot">
    /// The design's number among those this process has open, so each tab autosaves to a file of its own; null where
    /// there is one design.
    /// </param>
    public Autosave(CadSession session, string directory, TimeSpan interval, int? slot = null)
    {
        _slot = slot;
        _session = session;
        // A design that already has unsaved changes when autosaving starts (built by a script before the window
        // opened, say) is written at the first tick, not only after its next change.
        _changed = session.IsDirty;
        Directory = directory;
        Interval = interval;
        _session.Changed += () => _changed = true;
        _session.DocumentReplaced += () => _changed = true;
    }

    /// <summary>Folder for autosaves: …/TarazedCad/autosave next to the preferences.</summary>
    public static string DefaultDirectory
    {
        get
        {
            return Path.Combine(AppFolder.Path, "autosave");
        }
    }

    public string Directory { get; }
    /// <summary>Time between autosaves; zero or negative turns autosave off.</summary>
    public TimeSpan Interval { get; set; }
    // One autosave per running process (named by process id), so several TarazedCad windows never overwrite each
    // other, and within a window one per tab (the slot number).
    public string ArchivePath => Path.Combine(Directory, _slot is { } n ? $"autosave-{Environment.ProcessId}-{n}.apx" : $"autosave-{Environment.ProcessId}.apx");
    public string InfoPath => Path.ChangeExtension(ArchivePath, ".json");
    /// <summary>UTC time of the last autosave, or null.</summary>
    public DateTime? LastSaved { get; private set; }

    /// <summary>
    /// Call regularly (e.g. once per UI loop): writes an autosave when the design has unsaved changes made since the
    /// last one and the interval has passed; removes the autosave once the design is saved. Returns true when it wrote.
    /// </summary>
    public bool Tick(DateTime utcNow)
    {
        // Not dirty means saved (or nothing done yet): the autosave is no longer needed.
        if (!_session.IsDirty)
        {
            if (LastSaved != null) Clear();
            _changed = false;
            return false;
        }
        // Skipped while a feature dialog is open: the document then holds an uncommitted preview.
        if (Interval <= TimeSpan.Zero || !_changed || utcNow - _lastWrite < Interval || _session.ActiveEdit != null) return false;
        return WriteNow(utcNow);
    }

    /// <summary>Writes the autosave immediately (atomically: temp file, then rename). Returns false on an I/O error.</summary>
    public bool WriteNow(DateTime utcNow)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            // Write to a temporary name and rename over the old autosave, so a crash mid-write leaves the previous
            // complete autosave rather than a truncated one. The info note is written after the archive.
            var tmp = ArchivePath + ".tmp";
            ApxArchive.Write(tmp, _session.Doc, _session.History, _session.Journal, null);
            File.Move(tmp, ArchivePath, overwrite: true);
            var info = new AutosaveInfo
            {
                ProcessId = Environment.ProcessId, ProcessStartUtc = OwnStartUtc(),
                DocumentName = _session.Doc.Name, OriginalPath = _session.FilePath, SavedAtUtc = utcNow,
            };
            File.WriteAllText(InfoPath, JsonSerializer.Serialize(info));
            _lastWrite = utcNow; _changed = false; LastSaved = utcNow;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _lastWrite = utcNow; // retry after the next interval rather than on every frame
            return false;
        }
    }

    /// <summary>Deletes this process's autosave (after a save or a normal exit).</summary>
    public void Clear()
    {
        TryDelete(ArchivePath); TryDelete(InfoPath); TryDelete(ArchivePath + ".tmp");
        LastSaved = null;
    }

    /// <summary>Autosaves in <paramref name="directory"/> whose process is no longer running, newest first.</summary>
    public static IReadOnlyList<RecoveryFile> FindOrphans(string directory)
    {
        var list = new List<RecoveryFile>();
        if (!System.IO.Directory.Exists(directory)) return list;
        foreach (var infoPath in System.IO.Directory.GetFiles(directory, "autosave-*.json"))
        {
            AutosaveInfo? info;
            try { info = JsonSerializer.Deserialize<AutosaveInfo>(File.ReadAllText(infoPath)); }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { continue; }
            var archive = Path.ChangeExtension(infoPath, ".apx");
            if (info == null || !File.Exists(archive) || IsRunning(info)) continue;
            list.Add(new RecoveryFile(archive, infoPath, info.DocumentName, info.OriginalPath, info.SavedAtUtc, info.ProcessId));
        }
        return list.OrderByDescending(f => f.SavedAtUtc).ToList();
    }

    /// <summary>
    /// Opens a recovered design: the autosave's content under the design's original file name (or untitled), marked
    /// unsaved so the next save writes it back. The autosave files are then deleted.
    /// </summary>
    public static void Recover(CadSession session, RecoveryFile file)
    {
        session.OpenRecovered(file.ArchivePath, file.OriginalPath);
        Discard(file);
    }

    public static void Discard(RecoveryFile file) { TryDelete(file.ArchivePath); TryDelete(file.InfoPath); }

    /// <summary>
    /// Moves an autosave the user did not want right now into the "declined" subfolder (not offered again; the newest
    /// ten are kept). Returns the new archive path, or null when it could not be moved.
    /// </summary>
    public static string? SetAside(RecoveryFile file)
    {
        try
        {
            var dir = Path.Combine(Path.GetDirectoryName(file.ArchivePath)!, "declined");
            System.IO.Directory.CreateDirectory(dir);
            // "<design> 2026-05-01 143012.apx": readable and sortable; no colons, which Windows file names forbid.
            var name = $"{Sanitize(file.DocumentName)} {file.SavedAtUtc.ToLocalTime():yyyy-MM-dd HHmmss}.apx";
            var target = Path.Combine(dir, name);
            File.Move(file.ArchivePath, target, overwrite: true);
            TryDelete(file.InfoPath);
            foreach (var old in new DirectoryInfo(dir).GetFiles("*.apx").OrderByDescending(f => f.LastWriteTimeUtc).Skip(10)) TryDelete(old.FullName);
            return target;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string Sanitize(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return s.Length == 0 ? "Untitled" : s;
    }

    // True when the process that wrote the autosave is still alive, so its file is in use and not an orphan. When
    // either start time is unknown it errs towards "running" (never offers a live session's file for recovery).
    private static bool IsRunning(AutosaveInfo info)
    {
        if (info.ProcessId == Environment.ProcessId) return true;
        try
        {
            // GetProcessById throws ArgumentException when no process has that id (caught below: not running).
            using var p = Process.GetProcessById(info.ProcessId);
            if (p.HasExited) return false;
            // Process ids are reused: only the same process (same start time) counts as still running.
            var start = ProcessStartUtc(p);
            return start == null || info.ProcessStartUtc == null || Math.Abs((start.Value - info.ProcessStartUtc.Value).TotalSeconds) < 2;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    /// <summary>When this process started, or null where there is no process to ask (in a browser).</summary>
    private static DateTime? OwnStartUtc()
    {
        try { using var own = Process.GetCurrentProcess(); return ProcessStartUtc(own); }
        catch (PlatformNotSupportedException) { return null; }
    }

    private static DateTime? ProcessStartUtc(Process p)
    {
        try { return p.StartTime.ToUniversalTime(); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private sealed class AutosaveInfo
    {
        public int ProcessId { get; set; }
        public DateTime? ProcessStartUtc { get; set; }
        public string DocumentName { get; set; } = "";
        public string? OriginalPath { get; set; }
        public DateTime SavedAtUtc { get; set; }
    }
}
