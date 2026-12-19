using System.Text.Json;
using TarazedCad.Core.IO;

namespace TarazedCad.Core.Session;

/// <summary>
/// The stamp of a design in the library, read without loading it: the id of the save that wrote it (null for a file
/// from before the stamps), the hash of its content, and whether the file is there at all.
/// </summary>
public readonly record struct LibraryStamp(string? Version, string? Hash, bool Exists);

/// <summary>What is known of one design in the library, for the next stage's links: where it is and which save it is.</summary>
public sealed record LibraryItem(string RelativePath, string? Version, string? Hash, DateTime? SavedUtc);

/// <summary>A row of the library: a folder or a design, by its path relative to the library ('/' between folders).</summary>
public sealed record LibraryEntry(string RelativePath, string Name, bool IsFolder, DateTime ModifiedUtc);

/// <summary>Something in the library's trash: its name there, where it came from, and when it was put there.</summary>
public sealed record TrashEntry(string Name, string From, bool IsFolder, DateTime TrashedUtc);

/// <summary>
/// The library: one folder on disk that holds the user's designs in folders of their own. This class has every rule
/// about its files (where a new design goes, names, moving, the trash); the window only draws them.
/// </summary>
/// <remarks>
/// Paths given to and returned by the library are relative to its folder, with '/' between folder names on every
/// system, so that a path kept in a design (the next stage's links) means the same on Windows and Linux. "" is the
/// library's own folder. Two folders inside it are the library's own and are never listed: <c>.autosave</c> and
/// <c>.trash</c>. Nothing is ever deleted for good: Trash moves into <c>.trash</c>, Restore moves back.
/// </remarks>
public sealed class Library
{
    public const string AutosaveFolderName = ".autosave";
    public const string TrashFolderName = ".trash";
    public const string DefaultFolderName = "TarazedCad Library";
    private const string TrashIndexName = "index.json";

    public Library(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("The library needs a folder.", nameof(root));
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    /// <summary>The library's folder (full path).</summary>
    public string Root { get; }

    /// <summary>Where the library's autosaves go: <c>&lt;library&gt;/.autosave</c>.</summary>
    public string AutosaveDirectory => Path.Combine(Root, AutosaveFolderName);
    public string TrashDirectory => Path.Combine(Root, TrashFolderName);

    /// <summary>
    /// The library's folder when the user has not chosen one: "TarazedCad Library" in Documents (Windows: My
    /// Documents; elsewhere ~/Documents when there is one, else the home folder).
    /// </summary>
    public static string DefaultRoot()
    {
        string? docs = null;
        if (OperatingSystem.IsWindows()) docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home)) home = Environment.GetEnvironmentVariable("HOME");
            if (!string.IsNullOrEmpty(home)) docs = Directory.Exists(Path.Combine(home, "Documents")) ? Path.Combine(home, "Documents") : home;
        }
        if (string.IsNullOrEmpty(docs)) docs = Environment.CurrentDirectory;
        return Path.Combine(docs, DefaultFolderName);
    }

    private static StringComparison PathCase =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // ---------------- paths ----------------

    /// <summary>
    /// The path of <paramref name="fullPath"/> inside the library ('/' between folders), or null when it is outside
    /// it (or in the library's own .autosave or .trash, which are not part of it).
    /// </summary>
    public string? RelativeOf(string? fullPath)
    {
        if (string.IsNullOrEmpty(fullPath)) return null;
        string full;
        try { full = Path.GetFullPath(fullPath); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        var prefix = Root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, PathCase)) return null;
        var rel = full[prefix.Length..].Replace(Path.DirectorySeparatorChar, '/');
        if (rel.Length == 0 || IsOwnFolder(rel)) return null;
        return rel;
    }

    /// <summary>True when the path lies in the library's own .autosave or .trash.</summary>
    private static bool IsOwnFolder(string rel)
    {
        var first = rel.Split('/')[0];
        return string.Equals(first, AutosaveFolderName, StringComparison.OrdinalIgnoreCase) || string.Equals(first, TrashFolderName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The full path of a path inside the library. Refuses a path that would lead out of it.</summary>
    public string FullPath(string relativePath)
    {
        var rel = Normalize(relativePath);
        if (rel.Length == 0) return Root;
        var full = Path.GetFullPath(Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(Root + Path.DirectorySeparatorChar, PathCase)) throw new ArgumentException($"\"{relativePath}\" is not inside the library.");
        return full;
    }

    /// <summary>A relative path with '/' only, no leading or trailing '/', and no "." parts.</summary>
    public static string Normalize(string? relativePath)
    {
        if (string.IsNullOrEmpty(relativePath)) return "";
        var parts = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".");
        return string.Join('/', parts);
    }

    /// <summary>The folder part of a relative path ("" for something at the library's top).</summary>
    public static string FolderOf(string relativePath)
    {
        var rel = Normalize(relativePath);
        int i = rel.LastIndexOf('/');
        return i < 0 ? "" : rel[..i];
    }

    /// <summary>The last part of a relative path, without ".apx".</summary>
    public static string NameOf(string relativePath)
    {
        var rel = Normalize(relativePath);
        var last = rel[(rel.LastIndexOf('/') + 1)..];
        return last.EndsWith(ApxArchive.Extension, StringComparison.OrdinalIgnoreCase) ? last[..^ApxArchive.Extension.Length] : last;
    }

    private static string Join(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    // ---------------- names ----------------

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// A design or folder name made fit to be a file name on every system: characters a file name cannot hold
    /// (\ / : * ? " &lt; &gt; | and control characters) become '_', spaces and dots at the ends go, a name Windows
    /// keeps for itself (CON, NUL, COM1...) gets a '_', and nothing at all becomes "Untitled". A leading '.' is
    /// dropped (it would hide the file).
    /// </summary>
    public static string SafeName(string? name)
    {
        var chars = (name ?? "").Select(c => c < 32 || "\\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c).ToArray();
        var s = new string(chars).Trim().TrimEnd('.').TrimStart('.').Trim();
        if (s.Length > 120) s = s[..120].TrimEnd();
        if (s.Length == 0) return "Untitled";
        var stem = s.Split('.')[0];
        if (Reserved.Contains(stem)) s = s.Insert(stem.Length, "_");
        return s;
    }

    /// <summary>
    /// A name in <paramref name="directory"/> that is not taken: <paramref name="name"/> itself, else "name 2",
    /// "name 3"... (<paramref name="extension"/> after each, "" for a folder).
    /// </summary>
    public static string FreeName(string directory, string name, string extension)
    {
        bool Taken(string n) => File.Exists(Path.Combine(directory, n + extension)) || Directory.Exists(Path.Combine(directory, n + extension));
        if (!Taken(name)) return name;
        for (int i = 2; ; i++)
            if (!Taken($"{name} {i}")) return $"{name} {i}";
    }

    /// <summary>
    /// Where a design that was never saved goes when it is saved by name: <c>&lt;library&gt;/&lt;folder&gt;/&lt;name&gt;.apx</c>,
    /// the name made safe and numbered when taken. The folder is made if it is missing. Returns the full path.
    /// </summary>
    public string NewDesignPath(string folder, string designName)
    {
        var dir = FullPath(Normalize(folder));
        Directory.CreateDirectory(dir);
        var name = FreeName(dir, SafeName(designName), ApxArchive.Extension);
        return Path.Combine(dir, name + ApxArchive.Extension);
    }

    // ---------------- reading ----------------

    /// <summary>
    /// The stamp of the design at <paramref name="relativePath"/>: the id of the save that wrote it and the hash of
    /// its content, read from the file's manifest without loading the design. A file that is missing gives
    /// Exists = false; one that cannot be read gives Exists = true with no version and no hash.
    /// </summary>
    public LibraryStamp Read(string relativePath)
    {
        string full;
        try { full = FullPath(relativePath); } catch (ArgumentException) { return new LibraryStamp(null, null, false); }
        if (!File.Exists(full)) return new LibraryStamp(null, null, false);
        try
        {
            var s = ApxArchive.ReadStamp(full);
            return new LibraryStamp(s.VersionId, s.ContentHash, true);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { return new LibraryStamp(null, null, true); }
    }

    /// <summary>Where a design is and which save it is (null when there is no such design).</summary>
    public LibraryItem? Item(string relativePath)
    {
        string full;
        try { full = FullPath(relativePath); } catch (ArgumentException) { return null; }
        if (!File.Exists(full)) return null;
        try
        {
            var s = ApxArchive.ReadStamp(full);
            return new LibraryItem(Normalize(relativePath), s.VersionId, s.ContentHash, s.SavedUtc);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return new LibraryItem(Normalize(relativePath), null, null, null);
        }
    }

    /// <summary>
    /// What one folder of the library holds: its folders (by name), then its designs (by name). The library's own
    /// folders, hidden files and files that are not designs are left out. A folder that is missing holds nothing.
    /// </summary>
    public IReadOnlyList<LibraryEntry> List(string folder = "")
    {
        var rel = Normalize(folder);
        var dir = FullPath(rel);
        var list = new List<LibraryEntry>();
        if (!Directory.Exists(dir)) return list;
        try
        {
            foreach (var d in Directory.EnumerateDirectories(dir).Select(d => new DirectoryInfo(d)).Where(d => !d.Name.StartsWith('.'))
                         .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
                list.Add(new LibraryEntry(Join(rel, d.Name), d.Name, true, d.LastWriteTimeUtc));
            foreach (var f in Directory.EnumerateFiles(dir, "*" + ApxArchive.Extension).Select(f => new FileInfo(f))
                         .Where(f => !f.Name.StartsWith('.') && f.Extension.Equals(ApxArchive.Extension, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
                list.Add(new LibraryEntry(Join(rel, f.Name), f.Name[..^f.Extension.Length], false, f.LastWriteTimeUtc));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>True when there is a folder at <paramref name="relativePath"/> ("" is the library itself).</summary>
    public bool FolderExists(string relativePath)
    {
        try { return Directory.Exists(FullPath(relativePath)); } catch (ArgumentException) { return false; }
    }

    /// <summary>
    /// A short fingerprint of a folder's listing (names and times), cheap to take: when it changes, something was
    /// added, removed or changed there, by this program or another.
    /// </summary>
    public string Signature(string folder = "")
    {
        var sb = new System.Text.StringBuilder();
        foreach (var e in List(folder)) sb.Append(e.Name).Append(e.IsFolder ? '/' : '|').Append(e.ModifiedUtc.Ticks).Append(';');
        return sb.ToString();
    }

    // ---------------- changes ----------------

    /// <summary>Makes a folder in <paramref name="parent"/> called <paramref name="name"/> (numbered when taken). Returns its path.</summary>
    public string NewFolder(string parent, string name = "New Folder")
    {
        var p = Normalize(parent);
        var dir = FullPath(p);
        if (!Directory.Exists(dir)) throw new IOException($"There is no folder \"{p}\" in the library.");
        var n = FreeName(dir, SafeName(name), "");
        Directory.CreateDirectory(Path.Combine(dir, n));
        return Join(p, n);
    }

    /// <summary>
    /// Gives a design or folder a new name in the same folder. A design keeps its ".apx". Refused when the name is
    /// taken (nothing is numbered: the user chose this name). Returns the new path.
    /// </summary>
    public string Rename(string relativePath, string newName)
    {
        var rel = Normalize(relativePath);
        if (rel.Length == 0) throw new IOException("The library's own folder cannot be renamed here: choose another folder in Preferences.");
        var full = FullPath(rel);
        bool folder = Directory.Exists(full);
        if (!folder && !File.Exists(full)) throw new IOException($"\"{NameOf(rel)}\" is not in the library any more.");
        var safe = SafeName(newName);
        var target = Join(FolderOf(rel), safe + (folder ? "" : ApxArchive.Extension));
        if (string.Equals(target, rel, StringComparison.Ordinal)) return rel;
        var targetFull = FullPath(target);
        // (A change of case only is a rename of the same entry on Windows and macOS.)
        bool sameEntry = string.Equals(target, rel, StringComparison.OrdinalIgnoreCase) && PathCase == StringComparison.OrdinalIgnoreCase;
        if (!sameEntry && (File.Exists(targetFull) || Directory.Exists(targetFull)))
            throw new IOException($"\"{safe}\" is already in this folder: choose another name.");
        if (folder) Directory.Move(full, targetFull); else File.Move(full, targetFull);
        return target;
    }

    /// <summary>
    /// Moves a design or folder into <paramref name="toFolder"/> (numbered when the name is taken there). A folder
    /// cannot go into itself or a folder of its own. Returns the new path.
    /// </summary>
    public string Move(string relativePath, string toFolder)
    {
        var rel = Normalize(relativePath);
        var to = Normalize(toFolder);
        if (rel.Length == 0) throw new IOException("The library's own folder cannot be moved.");
        var full = FullPath(rel);
        bool folder = Directory.Exists(full);
        if (!folder && !File.Exists(full)) throw new IOException($"\"{NameOf(rel)}\" is not in the library any more.");
        if (string.Equals(FolderOf(rel), to, StringComparison.Ordinal)) return rel;
        if (folder && (to == rel || to.StartsWith(rel + "/", StringComparison.Ordinal))) throw new IOException($"\"{NameOf(rel)}\" cannot go into a folder of its own.");
        var dir = FullPath(to);
        if (!Directory.Exists(dir)) throw new IOException($"There is no folder \"{to}\" in the library.");
        var ext = folder ? "" : ApxArchive.Extension;
        var name = FreeName(dir, NameOf(rel), ext);
        var target = Join(to, name + ext);
        if (folder) Directory.Move(full, FullPath(target)); else File.Move(full, FullPath(target));
        return target;
    }

    /// <summary>
    /// Brings a design file from outside the library into <paramref name="toFolder"/> (moved, not copied; numbered
    /// when the name is taken). Returns its path in the library.
    /// </summary>
    public string MoveIn(string fullPath, string toFolder)
    {
        if (!File.Exists(fullPath)) throw new IOException($"{Path.GetFileName(fullPath)} is not there any more.");
        if (RelativeOf(fullPath) is { } already) return already;
        var to = Normalize(toFolder);
        var dir = FullPath(to);
        Directory.CreateDirectory(dir);
        var name = FreeName(dir, SafeName(Path.GetFileNameWithoutExtension(fullPath)), ApxArchive.Extension);
        var target = Join(to, name + ApxArchive.Extension);
        File.Move(fullPath, FullPath(target));
        return target;
    }

    private sealed class TrashRecord
    {
        public string Name { get; set; } = "";
        public string From { get; set; } = "";
        public DateTime When { get; set; }
    }

    private List<TrashRecord> LoadTrashIndex()
    {
        var path = Path.Combine(TrashDirectory, TrashIndexName);
        try { return File.Exists(path) ? JsonSerializer.Deserialize<List<TrashRecord>>(File.ReadAllText(path)) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    private void SaveTrashIndex(List<TrashRecord> index)
    {
        Directory.CreateDirectory(TrashDirectory);
        File.WriteAllText(Path.Combine(TrashDirectory, TrashIndexName), JsonSerializer.Serialize(index, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// Puts a design or folder in the library's trash (<c>.trash</c>), remembering where it was. Never a delete: the
    /// trash keeps it until it is restored or the user empties the folder by hand. Returns its name in the trash.
    /// </summary>
    public string Trash(string relativePath)
    {
        var rel = Normalize(relativePath);
        if (rel.Length == 0) throw new IOException("The library's own folder cannot go to the trash.");
        var full = FullPath(rel);
        bool folder = Directory.Exists(full);
        if (!folder && !File.Exists(full)) throw new IOException($"\"{NameOf(rel)}\" is not in the library any more.");
        Directory.CreateDirectory(TrashDirectory);
        MarkHidden(TrashDirectory);
        var ext = folder ? "" : ApxArchive.Extension;
        var name = FreeName(TrashDirectory, NameOf(rel), ext) + ext;
        if (folder) Directory.Move(full, Path.Combine(TrashDirectory, name)); else File.Move(full, Path.Combine(TrashDirectory, name));
        var index = LoadTrashIndex();
        index.RemoveAll(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        index.Add(new TrashRecord { Name = name, From = FolderOf(rel), When = DateTime.UtcNow });
        SaveTrashIndex(index);
        return name;
    }

    /// <summary>What the trash holds, the latest first. Something put there by hand comes back to the library's top.</summary>
    public IReadOnlyList<TrashEntry> TrashItems()
    {
        var list = new List<TrashEntry>();
        if (!Directory.Exists(TrashDirectory)) return list;
        var index = LoadTrashIndex();
        try
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(TrashDirectory))
            {
                var name = Path.GetFileName(path);
                if (name == TrashIndexName || name.StartsWith('.')) continue;
                bool folder = Directory.Exists(path);
                if (!folder && !name.EndsWith(ApxArchive.Extension, StringComparison.OrdinalIgnoreCase)) continue;
                var rec = index.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
                list.Add(new TrashEntry(name, rec?.From ?? "", folder, rec?.When ?? (folder ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path))));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list.OrderByDescending(e => e.TrashedUtc).ToList();
    }

    /// <summary>
    /// Brings something back from the trash into the folder it came from (made again if it was removed meanwhile;
    /// numbered when its name is taken there). Returns its path in the library.
    /// </summary>
    public string Restore(string trashName)
    {
        var src = Path.Combine(TrashDirectory, Path.GetFileName(trashName));
        bool folder = Directory.Exists(src);
        if (!folder && !File.Exists(src)) throw new IOException($"\"{trashName}\" is not in the trash.");
        var index = LoadTrashIndex();
        var rec = index.FirstOrDefault(r => string.Equals(r.Name, Path.GetFileName(trashName), StringComparison.OrdinalIgnoreCase));
        var from = Normalize(rec?.From);
        string dir;
        try { dir = FullPath(from); } catch (ArgumentException) { from = ""; dir = Root; }
        Directory.CreateDirectory(dir);
        var ext = folder ? "" : ApxArchive.Extension;
        var stem = folder ? Path.GetFileName(src) : Path.GetFileNameWithoutExtension(src);
        var name = FreeName(dir, stem, ext) + ext;
        if (folder) Directory.Move(src, Path.Combine(dir, name)); else File.Move(src, Path.Combine(dir, name));
        if (rec != null) { index.Remove(rec); SaveTrashIndex(index); }
        return Join(from, name);
    }

    /// <summary>
    /// Makes the library's folder when it is missing. Called when the library is first used, not before: nothing is
    /// made in Documents until the user agrees or saves.
    /// </summary>
    public void Ensure()
    {
        Directory.CreateDirectory(Root);
    }

    /// <summary>The library's autosave folder, made and hidden (Windows) when it is missing.</summary>
    public string EnsureAutosaveDirectory()
    {
        Directory.CreateDirectory(AutosaveDirectory);
        MarkHidden(AutosaveDirectory);
        return AutosaveDirectory;
    }

    /// <summary>The Hidden attribute on Windows (elsewhere the leading dot hides the folder already).</summary>
    private static void MarkHidden(string directory)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var info = new DirectoryInfo(directory);
            if ((info.Attributes & FileAttributes.Hidden) == 0) info.Attributes |= FileAttributes.Hidden;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
