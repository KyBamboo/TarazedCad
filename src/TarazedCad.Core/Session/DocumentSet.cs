using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;

namespace TarazedCad.Core.Session;

/// <summary>
/// One design open in the window: its session (the design, its timeline, selection, undo and file), its own autosave
/// slot, and whatever the window keeps for it while another tab is in front (the view, the workspace).
/// </summary>
public sealed class OpenDocument
{
    internal OpenDocument(CadSession session, int serial) { Session = session; Serial = serial; }

    public CadSession Session { get; }
    /// <summary>A number no other document of this run has: it names the autosave slot.</summary>
    public int Serial { get; }
    /// <summary>This document's autosave, once autosaving has started (<see cref="DocumentSet.StartAutosave"/>).</summary>
    public Autosave? Autosave { get; internal set; }
    /// <summary>What the window remembers for this tab while it is not in front. The core never looks inside.</summary>
    public object? ViewState { get; set; }
    /// <summary>The set this document is open in.</summary>
    internal DocumentSet? Owner { get; set; }
    /// <summary>
    /// Where the design lives inside the library, as a path relative to the library's folder ('/' between folders);
    /// null while it is new, saved somewhere else, or when the window has no library.
    /// </summary>
    public string? LibraryPath => Owner?.Library?.RelativeOf(Session.FilePath);
    /// <summary>True for a design that has a file of its own outside the library (its tab carries a mark).</summary>
    public bool OutsideLibrary => Owner?.Library != null && Session.FilePath != null && LibraryPath == null;
    /// <summary>True for a design brought back from an autosave after a crash, until it is saved.</summary>
    public bool Recovered { get; internal set; }

    /// <summary>The name on the tab.</summary>
    public string Title => Session.Doc.Name.Length > 0 ? Session.Doc.Name : "Untitled";
    public bool Unsaved => Session.IsDirty;
}

/// <summary>What to do with a tab that was asked to close while it has unsaved changes.</summary>
public enum CloseAnswer { Save, Discard, Keep }

/// <summary>
/// The designs open in one window, as tabs: which one is in front, and the rules for opening and closing them.
/// </summary>
/// <remarks>
/// A session that belongs to a set knows it (<see cref="CadSession.Documents"/>), so New and Open make a tab instead
/// of replacing the design. A host with one design (the browser page, a script run, a test) has no set and behaves as
/// it always did.
///
/// Closing never throws a session away while something may still be using it: a closed session waits in a list until
/// the host calls <see cref="DisposeClosed"/> at a quiet moment (the window does so between frames).
/// </remarks>
public sealed class DocumentSet
{
    private readonly List<OpenDocument> _items = new();
    private readonly List<CadSession> _closed = new();
    private readonly Func<CadSession> _factory;
    private int _nextSerial = 1;
    private string? _autosaveDirectory;
    private TimeSpan _autosaveInterval;

    /// <param name="first">The design the window starts with.</param>
    /// <param name="factory">Makes the session of a new tab (an empty design on the same kernel).</param>
    public DocumentSet(CadSession first, Func<CadSession> factory)
    {
        _factory = factory;
        Active = Adopt(first);
    }

    public IReadOnlyList<OpenDocument> Items => _items;
    /// <summary>The tab in front. There is always one.</summary>
    public OpenDocument Active { get; private set; }
    public int ActiveIndex => _items.IndexOf(Active);

    /// <summary>A tab was added (not yet in front).</summary>
    public event Action<OpenDocument>? Added;
    /// <summary>A tab was closed; its session is disposed at the next <see cref="DisposeClosed"/>.</summary>
    public event Action<OpenDocument>? Removed;
    /// <summary>Another tab came to the front: the one that was, the one that is.</summary>
    public event Action<OpenDocument, OpenDocument>? ActiveChanged;

    /// <summary>
    /// The tab that was asked to close with unsaved changes and waits for an answer (<see cref="Answer"/>), or null.
    /// The window shows the three choices inside that tab; nothing is closed until one is chosen.
    /// </summary>
    public OpenDocument? Asking { get; private set; }
    /// <summary>
    /// True while the window was asked to close with unsaved designs open and waits for <see cref="AnswerQuit"/>.
    /// </summary>
    public bool QuitAsking { get; private set; }
    /// <summary>Set once the window may close: nothing unsaved, or the user chose to leave.</summary>
    public bool QuitAgreed { get; private set; }

    public IEnumerable<OpenDocument> UnsavedItems => _items.Where(d => d.Unsaved);
    public OpenDocument? Of(CadSession session) => _items.FirstOrDefault(d => ReferenceEquals(d.Session, session));

    private OpenDocument Adopt(CadSession session)
    {
        var doc = new OpenDocument(session, _nextSerial++) { Owner = this };
        session.Documents = this;
        _items.Add(doc);
        session.Saved += () => SourceSaved(session);
        if (_autosaveDirectory != null) doc.Autosave = new Autosave(session, _autosaveDirectory, _autosaveInterval, doc.Serial);
        return doc;
    }

    // ---------------- opening ----------------

    /// <summary>A new, empty design in a new tab at the end of the row; it comes to the front unless told otherwise.</summary>
    public OpenDocument NewTab(bool activate = true)
    {
        var doc = Adopt(_factory());
        Added?.Invoke(doc);
        if (activate) Activate(doc);
        return doc;
    }

    /// <summary>
    /// The tab a design about to be opened goes into: the one in front when it is a new design nobody has touched
    /// (so starting the program and opening a file does not leave an empty tab behind), otherwise a new tab, which is
    /// not brought to the front yet. <paramref name="isNew"/> says which it was.
    /// </summary>
    public OpenDocument TargetForOpen(out bool isNew)
    {
        isNew = !Active.Session.IsPristine;
        return isNew ? NewTab(activate: false) : Active;
    }

    /// <summary>The tab that has this file open, or null. Paths are compared in full; letter case counts only where the file system's does.</summary>
    public OpenDocument? FindByPath(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        var how = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return _items.FirstOrDefault(d => d.Session.FilePath is { } p && string.Equals(Path.GetFullPath(p), full, how));
    }

    /// <summary>
    /// Takes back a tab that <see cref="TargetForOpen"/> made when the file then could not be read: it is removed
    /// without a question, and the tab that was in front stays there.
    /// </summary>
    public void Abandon(OpenDocument doc)
    {
        if (ReferenceEquals(doc, Active) || !_items.Contains(doc)) return;
        Remove(doc);
    }

    // ---------------- switching ----------------

    public void Activate(OpenDocument doc)
    {
        if (ReferenceEquals(doc, Active) || !_items.Contains(doc)) return;
        var was = Active;
        Active = doc;
        // An unanswered "save?" in another tab does not follow the user around: leaving it means keep.
        if (Asking != null && !ReferenceEquals(Asking, doc)) Asking = null;
        ActiveChanged?.Invoke(was, doc);
    }

    /// <summary>Tab number <paramref name="index"/>, counted from 1 as the user sees them. False when there is none.</summary>
    public bool Select(int index)
    {
        if (index < 1 || index > _items.Count) return false;
        Activate(_items[index - 1]);
        return true;
    }

    /// <summary>The next tab to the right (or the left for -1), going round at the ends.</summary>
    public void Step(int by)
    {
        if (_items.Count < 2) return;
        int n = _items.Count;
        Activate(_items[((ActiveIndex + by) % n + n) % n]);
    }

    /// <summary>Moves a tab to another place in the row (both counted from 0). Which tab is in front does not change.</summary>
    public bool Move(int from, int to)
    {
        if (from < 0 || from >= _items.Count || to < 0 || to >= _items.Count) return false;
        if (from == to) return true;
        var doc = _items[from];
        _items.RemoveAt(from);
        _items.Insert(to, doc);
        return true;
    }

    // ---------------- closing ----------------

    /// <summary>
    /// Closes a tab. One with unsaved changes is not closed: it starts asking (<see cref="Asking"/>) and false is
    /// returned, unless <paramref name="discard"/> says the changes may go.
    /// </summary>
    public bool Close(OpenDocument doc, bool discard = false)
    {
        if (!_items.Contains(doc)) return false;
        if (doc.Unsaved && !discard)
        {
            // The question is asked in the tab itself, so that tab has to be the one on screen.
            Activate(doc);
            Asking = doc;
            return false;
        }
        Remove(doc);
        return true;
    }

    /// <summary>
    /// The answer to a tab that is asking. Save needs <paramref name="save"/>: it saves the design and says whether
    /// it did (the user may back out of choosing a file name, and then the tab stays, still unsaved, no longer asking).
    /// Returns true when the tab is closed.
    /// </summary>
    public bool Answer(OpenDocument doc, CloseAnswer answer, Func<OpenDocument, bool>? save = null)
    {
        if (ReferenceEquals(Asking, doc)) Asking = null;
        if (!_items.Contains(doc)) return false;
        switch (answer)
        {
            case CloseAnswer.Keep: return false;
            case CloseAnswer.Discard: Remove(doc); return true;
            default:
                if (doc.Unsaved && (save == null || !save(doc) || doc.Unsaved)) return false;
                Remove(doc);
                return true;
        }
    }

    private void Remove(OpenDocument doc)
    {
        int at = _items.IndexOf(doc);
        if (at < 0) return;
        if (ReferenceEquals(Asking, doc)) Asking = null;
        // The window always has a design: closing the last tab leaves a new, empty one.
        if (_items.Count == 1)
        {
            var fresh = Adopt(_factory());
            Added?.Invoke(fresh);
        }
        bool wasActive = ReferenceEquals(doc, Active);
        _items.RemoveAt(at);
        if (wasActive)
        {
            // The neighbour on the right takes its place, or the one on the left at the end of the row.
            Active = _items[Math.Min(at, _items.Count - 1)];
            ActiveChanged?.Invoke(doc, Active);
        }
        // Its autosave goes with it: it was saved, or the user chose to drop the changes. A design that came back
        // from a crash and is dropped unsaved is not deleted outright: its autosave is set aside in the autosave
        // folder's "declined" subfolder, as a recovery that was turned down always has been.
        if (doc.Recovered && doc.Unsaved && doc.Autosave is { LastSaved: { } when } slot && File.Exists(slot.ArchivePath))
            Autosave.SetAside(new RecoveryFile(slot.ArchivePath, slot.InfoPath, doc.Title, doc.Session.FilePath, when, Environment.ProcessId));
        doc.Autosave?.Clear();
        doc.Autosave = null;
        doc.ViewState = null;
        doc.Session.Documents = null;
        _closed.Add(doc.Session);
        Removed?.Invoke(doc);
    }

    /// <summary>
    /// Lets go of the sessions of closed tabs. Called by the host when no command can still be running against one
    /// of them (the window: at the start of a frame).
    /// </summary>
    public void DisposeClosed()
    {
        if (_closed.Count == 0) return;
        foreach (var s in _closed) s.Dispose();
        _closed.Clear();
    }

    // ---------------- closing the window ----------------

    /// <summary>
    /// The window was asked to close. True when it may: nothing is unsaved (or leaving was already agreed). Otherwise
    /// the set starts asking (<see cref="QuitAsking"/>) and the window stays.
    /// </summary>
    public bool RequestQuit()
    {
        if (QuitAgreed || !UnsavedItems.Any()) { QuitAgreed = true; QuitAsking = false; return true; }
        QuitAsking = true;
        return false;
    }

    /// <summary>
    /// The answer to the window's close question. Save saves every unsaved design in turn with <paramref name="save"/>
    /// and agrees to leave only if all of them were saved; Discard leaves at once; Keep stays.
    /// </summary>
    public bool AnswerQuit(CloseAnswer answer, Func<OpenDocument, bool>? save = null)
    {
        QuitAsking = false;
        if (answer == CloseAnswer.Keep) return false;
        if (answer == CloseAnswer.Save)
        {
            foreach (var doc in UnsavedItems.ToList())
            {
                Activate(doc);
                if (save == null || !save(doc) || doc.Unsaved) return false;
            }
        }
        QuitAgreed = true;
        return true;
    }

    // ---------------- autosave ----------------

    /// <summary>
    /// Starts autosaving: every tab, the ones opened later too, gets its own slot in <paramref name="directory"/>.
    /// </summary>
    /// <summary>
    /// The library of this window (Workbench: the folder chosen at the first start, or the default one), or null
    /// where there is none. A design that was never saved is saved into it by name, with no file chooser.
    /// </summary>
    public Library? Library { get; set; }

    /// <summary>The library folder new designs are saved into (the Library panel's selection; "" = the library's top).</summary>
    public string LibraryFolder
    {
        get => Library != null && Library.FolderExists(_libraryFolder) ? _libraryFolder : "";
        set => _libraryFolder = Library.Normalize(value);
    }
    private string _libraryFolder = "";

    /// <summary>
    /// Something was written into the library (a design saved by name, a copy, a folder...). The window keeps the
    /// library's folder as chosen from then on, and moves the autosaves into it.
    /// </summary>
    public event Action? LibraryUsed;
    internal void UseLibrary() { Library?.Ensure(); LibraryUsed?.Invoke(); }

    /// <summary>The user chose the library's folder (wm.library_root, the first-start line, Preferences).</summary>
    public event Action<Library>? LibraryChosen;

    /// <summary>
    /// Makes <paramref name="root"/> the library (made when missing). Nothing is moved: designs in the old library
    /// stay where they are and open as designs outside the library.
    /// </summary>
    public Library ChooseLibrary(string root)
    {
        var lib = new Library(root);
        lib.Ensure();
        Library = lib;
        _libraryFolder = "";
        LibraryChosen?.Invoke(lib);
        return lib;
    }

    /// <summary>Asked to show the first-start choice of the library's folder again (wm.library_root ask=True).</summary>
    public event Action? LibraryRootAsked;
    internal bool AskLibraryRoot() { LibraryRootAsked?.Invoke(); return LibraryRootAsked != null; }

    /// <summary>
    /// Asked for the name of a copy to save in the library (Save a Copy in Library, Ctrl+Shift+S): the window opens a
    /// name field in its Library panel. False when nobody shows one (then the command needs a name).
    /// </summary>
    public event Action<OpenDocument>? CopyNameAsked;
    internal bool AskCopyName(OpenDocument doc) { CopyNameAsked?.Invoke(doc); return CopyNameAsked != null; }

    /// <summary>
    /// A design or folder of the library was renamed or moved from <paramref name="oldPath"/> to <paramref name="newPath"/>:
    /// every open design that was there (or inside it) follows, so its next save goes to its new place.
    /// </summary>
    internal void Repoint(string oldPath, string newPath)
    {
        if (Library is not { } lib) return;
        foreach (var doc in _items)
        {
            if (doc.LibraryPath is not { } rel) continue;
            string? moved = rel == oldPath ? newPath : rel.StartsWith(oldPath + "/", StringComparison.Ordinal) ? newPath + rel[oldPath.Length..] : null;
            if (moved != null) doc.Session.MovedTo(lib.FullPath(moved));
        }
        // Linked models whose source was there follow it too (the library knows where it went).
        foreach (var doc in _items)
            foreach (var link in doc.Session.Doc.Features.OfType<Features.LinkedModelFeature>())
            {
                var rel = link.SourcePath;
                string? moved = rel.Length == 0 ? null : rel == oldPath ? newPath : rel.StartsWith(oldPath + "/", StringComparison.Ordinal) ? newPath + rel[oldPath.Length..] : null;
                if (moved == null) continue;
                link.SourcePath = moved;
                link.SourceFile = lib.FullPath(moved);
            }
        LinkStatus.Forget();
    }

    /// <summary>
    /// A design was saved: every other open design looks again at where its linked models stand (one of them may link
    /// the design just saved), and <see cref="LinksChanged"/> says so when a mark changed.
    /// </summary>
    private void SourceSaved(CadSession saver)
    {
        LinkStatus.Forget();
        bool changed = false;
        foreach (var d in _items)
            if (!ReferenceEquals(d.Session, saver)) changed |= LinkStatus.Refresh(d.Session, say: ReferenceEquals(d, Active));
        if (changed) LinksChanged?.Invoke();
    }

    /// <summary>A linked model's mark changed in one of the open designs (the window redraws).</summary>
    public event Action? LinksChanged;

    /// <summary>Looks again at the linked models of every open design (the Library panel's rescan); true when a mark changed.</summary>
    public bool RefreshLinks()
    {
        bool changed = false;
        foreach (var d in _items) changed |= LinkStatus.Refresh(d.Session, say: ReferenceEquals(d, Active));
        if (changed) LinksChanged?.Invoke();
        return changed;
    }

    /// <summary>The open design whose file is <paramref name="relativePath"/> or inside that folder of the library, or null.</summary>
    public OpenDocument? OpenIn(string relativePath)
    {
        var p = Library.Normalize(relativePath);
        return _items.FirstOrDefault(d => d.LibraryPath is { } rel && (rel == p || rel.StartsWith(p + "/", StringComparison.Ordinal)));
    }

    /// <summary>Where the tabs autosave to now (null before autosaving started).</summary>
    public string? AutosaveDirectory => _autosaveDirectory;

    /// <summary>
    /// Moves autosaving to another folder (the library's .autosave once the library is chosen): each tab's old autosave
    /// file is removed and the next one is written in the new place (at once for a design with unsaved changes).
    /// </summary>
    public void MoveAutosave(string directory)
    {
        // (Before autosaving started there is nothing to move: StartAutosave is given the place.)
        if (_autosaveDirectory == null || string.Equals(Path.GetFullPath(directory), Path.GetFullPath(_autosaveDirectory), StringComparison.Ordinal)) return;
        _autosaveDirectory = directory;
        foreach (var doc in _items)
        {
            doc.Autosave?.Clear();
            doc.Autosave = new Autosave(doc.Session, directory, _autosaveInterval, doc.Serial);
            if (doc.Unsaved) doc.Autosave.WriteNow(DateTime.UtcNow);
        }
    }

    public void StartAutosave(string directory, TimeSpan interval)
    {
        _autosaveDirectory = directory;
        _autosaveInterval = interval;
        foreach (var doc in _items) doc.Autosave ??= new Autosave(doc.Session, directory, interval, doc.Serial);
    }

    /// <summary>Call regularly: each tab's autosave writes when its own design has changes not yet written.</summary>
    public void TickAutosave(DateTime utcNow, TimeSpan interval)
    {
        _autosaveInterval = interval;
        foreach (var doc in _items)
        {
            if (doc.Autosave == null) continue;
            doc.Autosave.Interval = interval;
            doc.Autosave.Tick(utcNow);
            if (!doc.Unsaved) doc.Recovered = false;
        }
    }

    /// <summary>Deletes every tab's autosave (a normal exit: each design was saved or knowingly left).</summary>
    public void ClearAutosaves()
    {
        foreach (var doc in _items) doc.Autosave?.Clear();
    }

    /// <summary>
    /// Brings back what crashed runs left in each of <paramref name="directories"/> (the library's .autosave and the
    /// place autosaves were kept before there was a library), in that order. A folder named twice is read once.
    /// </summary>
    public (IReadOnlyList<OpenDocument> Recovered, IReadOnlyList<string> Problems) RecoverOrphans(IEnumerable<string> directories)
    {
        var recovered = new List<OpenDocument>();
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in directories)
        {
            if (!seen.Add(Path.GetFullPath(d))) continue;
            var (r, p) = RecoverOrphans(d);
            recovered.AddRange(r); problems.AddRange(p);
        }
        return (recovered, problems);
    }

    /// <summary>
    /// Brings back what a crashed run left in <paramref name="directory"/>: every autosave opens in a tab of its own,
    /// marked unsaved, and is written to this run's slot at once (so a second crash does not lose it) before the old
    /// file is removed. Nothing is asked. Returns the recovered tabs and a line for each autosave that could not be read.
    /// </summary>
    public (IReadOnlyList<OpenDocument> Recovered, IReadOnlyList<string> Problems) RecoverOrphans(string directory)
    {
        var done = new List<OpenDocument>();
        var problems = new List<string>();
        // In the order the tabs stood in the run that crashed: by that run, then by the tab's slot number.
        foreach (var file in Autosave.FindOrphans(directory).OrderBy(f => f.ProcessId).ThenBy(f => SlotOf(f.ArchivePath)).ThenBy(f => f.SavedAtUtc))
        {
            var doc = TargetForOpen(out bool isNew);
            try
            {
                doc.Session.OpenRecovered(file.ArchivePath, file.OriginalPath);
                doc.Recovered = true;
                // Written under this run's name first; only then is the crashed run's file let go.
                if (doc.Autosave == null || doc.Autosave.WriteNow(DateTime.UtcNow)) Autosave.Discard(file);
                done.Add(doc);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                if (isNew) Abandon(doc);
                problems.Add($"Could not open the autosave {file.ArchivePath}: {e.Message}");
            }
        }
        if (done.Count > 0) Activate(done[^1]);
        return (done, problems);
    }

    /// <summary>The tab number in an autosave's file name ("autosave-1234-3.apx" is 3); 0 for a name without one.</summary>
    private static int SlotOf(string archivePath)
    {
        var name = Path.GetFileNameWithoutExtension(archivePath);
        int dash = name.LastIndexOf('-');
        return dash > "autosave".Length && int.TryParse(name[(dash + 1)..], out int n) ? n : 0;
    }
}

// ============================== tab commands ==============================

/// <summary>What the tab commands share: finding the set, and saying why there is none.</summary>
public abstract class TabOperator : Operator
{
    protected const string NoTabs = "Tabs belong to the desktop window: this session has one design.";

    protected static DocumentSet? Set(OpContext ctx) => ctx.Session.Documents;

    protected OpStatus NoSet(OpContext ctx) => Fail(ctx, NoTabs);
}

[Operator("wm.tab_new", "New Tab", Description = "Start a new, empty design in a new tab.", Icon = "new", Flags = OpFlags.Register, Shortcut = "Ctrl+T")]
public sealed class TabNewOp : TabOperator
{
    public override OpStatus Execute(OpContext ctx)
    {
        if (Set(ctx) is not { } set) return NoSet(ctx);
        set.NewTab();
        return OpStatus.Finished;
    }
}

[Operator("wm.tab_close", "Close Tab", Description = "Close a design's tab. One with unsaved changes asks in the tab itself: Save, Discard or Keep.", Icon = "close", Flags = OpFlags.Register, Shortcut = "Ctrl+W")]
public sealed class TabCloseOp : TabOperator
{
    [Prop("Tab", Description = "Which tab, counted from 1; 0 is the one in front.")] public int Index { get; set; }
    [Prop("Unsaved", Description = "What to do with unsaved changes: ask (in the tab), save, discard or keep.")] public string Unsaved { get; set; } = "ask";

    public override OpStatus Execute(OpContext ctx)
    {
        if (Set(ctx) is not { } set) return NoSet(ctx);
        if (Index < 0 || Index > set.Items.Count) return Fail(ctx, $"There is no tab {Index}: {set.Items.Count} open.");
        var doc = Index == 0 ? set.Of(ctx.Session) ?? set.Active : set.Items[Index - 1];
        switch (Unsaved.Trim().ToLowerInvariant())
        {
            case "ask" or "": set.Close(doc); break;
            case "discard": set.Close(doc, discard: true); break;
            case "keep": set.Answer(doc, CloseAnswer.Keep); break;
            case "save": set.Answer(doc, CloseAnswer.Save, TabSave.Now); break;
            default: return Fail(ctx, $"Unsaved is ask, save, discard or keep, not '{Unsaved}'.");
        }
        return OpStatus.Finished;
    }
}

[Operator("wm.tab_next", "Next Tab", Description = "Bring the next tab to the front.", Flags = OpFlags.Register, Shortcut = "Ctrl+Tab")]
public sealed class TabNextOp : TabOperator
{
    public override OpStatus Execute(OpContext ctx)
    {
        if (Set(ctx) is not { } set) return NoSet(ctx);
        set.Step(1);
        return OpStatus.Finished;
    }
}

[Operator("wm.tab_prev", "Previous Tab", Description = "Bring the tab before this one to the front.", Flags = OpFlags.Register, Shortcut = "Ctrl+Shift+Tab")]
public sealed class TabPrevOp : TabOperator
{
    public override OpStatus Execute(OpContext ctx)
    {
        if (Set(ctx) is not { } set) return NoSet(ctx);
        set.Step(-1);
        return OpStatus.Finished;
    }
}

[Operator("wm.tab_select", "Go to Tab", Description = "Bring a tab to the front by its place in the row or by its design's name.", Flags = OpFlags.Register)]
public sealed class TabSelectOp : TabOperator
{
    [Prop("Tab", Description = "Which tab, counted from 1.")] public int Index { get; set; }
    [Prop("Name", Description = "Or the design's name.")] public string Name { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        if (Set(ctx) is not { } set) return NoSet(ctx);
        if (Name.Length > 0)
        {
            var doc = set.Items.FirstOrDefault(d => string.Equals(d.Title, Name, StringComparison.OrdinalIgnoreCase));
            if (doc == null) return Fail(ctx, $"No tab is called '{Name}'. Open: {string.Join(", ", set.Items.Select(d => d.Title))}.");
            set.Activate(doc);
            return OpStatus.Finished;
        }
        return set.Select(Index) ? OpStatus.Finished : Fail(ctx, $"There is no tab {Index}: {set.Items.Count} open.");
    }
}

[Operator("wm.tab_move", "Move Tab", Description = "Move a tab to another place in the row.", Flags = OpFlags.Register)]
public sealed class TabMoveOp : TabOperator
{
    [Prop("From", Description = "The tab to move, counted from 1; 0 is the one in front.")] public int From { get; set; }
    [Prop("To", Description = "Its new place, counted from 1.")] public int To { get; set; } = 1;

    public override OpStatus Execute(OpContext ctx)
    {
        if (Set(ctx) is not { } set) return NoSet(ctx);
        int from = From == 0 ? set.ActiveIndex : From - 1;
        return set.Move(from, To - 1) ? OpStatus.Finished : Fail(ctx, $"Tabs are numbered 1 to {set.Items.Count}.");
    }
}

[Operator("wm.tab_list", "List Tabs", Description = "Say which designs are open, in the order of their tabs.", Flags = OpFlags.Register)]
public sealed class TabListOp : TabOperator
{
    [Prop("Memory", Description = "Also say how much memory the program's own data takes with these designs open (it tidies up first, which takes a moment).")]
    public bool Memory { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        if (Set(ctx) is not { } set) return NoSet(ctx);
        string memory = "";
        if (Memory)
        {
            for (int i = 0; i < 2; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            memory = $" ({GC.GetTotalMemory(forceFullCollection: true) / 1048576.0:F1} MB of managed memory in use)";
        }
        ctx.Report(ReportLevel.Info, $"Tabs{memory}: " + string.Join(", ", set.Items.Select((d, i) =>
            $"{i + 1} {d.Title}{(d.Unsaved ? " (unsaved)" : "")}{(ReferenceEquals(d, set.Active) ? " [front]" : "")}")));
        return OpStatus.Finished;
    }
}

/// <summary>Saving a tab's design for the close questions: the Save command, run against that tab's own session.</summary>
public static class TabSave
{
    /// <summary>
    /// Saves <paramref name="doc"/> as the Save command does (a design with no file yet asks for a name) and says
    /// whether it is saved now.
    /// </summary>
    public static bool Now(OpenDocument doc)
    {
        doc.Session.Call("wm.save", (IReadOnlyDictionary<string, object?>?)null, invoke: true);
        return !doc.Session.IsDirty;
    }
}
