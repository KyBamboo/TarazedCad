using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Screen;

// The library, the window's side (the rules are the core's Library and LibraryOps):
//  - the first-start line under the tabs, "Your library: <folder> [Use this] [Choose another folder...]", shown until
//    the folder is chosen (ignored, the first save into the library uses the folder shown and keeps it);
//  - keeping the chosen folder in the preferences (LibraryRoot) and moving the autosaves into <library>/.autosave;
//  - the name field of Save a Copy in Library (drawn by the Library panel);
//  - the Library tab of the left dock.
// A window without a library (the browser page, a test that gives none) draws none of this.
public sealed partial class Workbench
{
    /// <summary>The window's library, or null (the browser page, a window that was given none).</summary>
    public Library? Library => Documents?.Library;

    // Whether the first-start line shows, and its own state: the folder being typed when no chooser is available.
    private bool _libraryAsk;
    private string? _libraryTyping;
    private string? _libraryProblem;

    /// <summary>Height of the first-start line (0 when it is not shown).</summary>
    internal float LibraryBarHeight => _libraryAsk && Library != null ? 34 : 0;

    /// <summary>Shows the first-start line (the host does at the first start; wm.library_root ask=True does it again).</summary>
    public void AskLibraryRoot() { if (Library == null) return; _libraryAsk = true; _libraryTyping = null; _libraryProblem = null; RequestRedraw(); }

    /// <summary>Where the first-start line's buttons were drawn: Use this, Choose another folder (for tests).</summary>
    internal Rect LibraryUseRect { get; private set; }
    internal Rect LibraryChooseRect { get; private set; }

    /// <summary>Hooks the library's events of a set of designs (called from UseDocuments).</summary>
    private void UseLibraryOf(DocumentSet set)
    {
        set.LibraryChosen += lib => KeepLibrary(lib);
        // The first time something is written into the library, the folder shown is the one kept.
        set.LibraryUsed += () => { if (set.Library is { } lib && string.IsNullOrEmpty(Prefs.LibraryRoot)) KeepLibrary(lib); };
        set.LibraryRootAsked += AskLibraryRoot;
        set.CopyNameAsked += doc => { if (ReferenceEquals(doc, set.Active)) StartCopyName(); };
    }

    /// <summary>
    /// The library's folder is chosen: it is kept in the preferences, the first-start line goes, and the autosaves
    /// move into &lt;library&gt;/.autosave.
    /// </summary>
    private void KeepLibrary(Library lib)
    {
        Prefs.LibraryRoot = lib.Root;
        Prefs.Save();
        _libraryAsk = false; _libraryTyping = null; _libraryProblem = null;
        if (Documents is { AutosaveDirectory: not null } set)
        {
            try { set.MoveAutosave(lib.EnsureAutosaveDirectory()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Report(ReportLevel.Warning, $"Autosaves stay where they were: {e.Message}"); }
        }
        (EditorOf(SpaceType.Library) as Editors.LibraryEditor)?.Rescan();
        RequestRedraw();
    }

    /// <summary>"Use this" on the first-start line: the folder shown is the library.</summary>
    internal void UseShownLibrary()
    {
        if (Documents is not { Library: { } lib } set) return;
        try { set.ChooseLibrary(lib.Root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { _libraryProblem = e.Message; }
        RequestRedraw();
    }

    /// <summary>
    /// Asks for another folder for the library with the system's folder chooser; where there is none, the first-start
    /// line comes back as a field to type the folder in. (Also Edit > Preferences > Library > Change….)
    /// </summary>
    internal void ChooseLibraryFolder()
    {
        if (Library is not { } lib) return;
        var start = Directory.Exists(lib.Root) ? lib.Root : Path.GetDirectoryName(lib.Root);
        var chosen = Chooser(start, out bool available);
        if (!available) { _libraryAsk = true; _libraryTyping = lib.Root; Ui.FocusText("lib:typing", lib.Root); RequestRedraw(); return; }
        if (chosen != null) Call("wm.library_root", new() { ["path"] = chosen });
    }

    /// <summary>The folder chooser (the system's); for tests, what a chooser would answer.</summary>
    internal Func<string?, (string? Folder, bool Available)>? FolderChooser { get; set; }

    private string? Chooser(string? start, out bool available)
    {
        if (FolderChooser is { } fake) { var (f, a) = fake(start); available = a; return f; }
        return TarazedCad.Platform.Dialogs.NativeDialogs.PickFolder("Choose the library's folder", start, out available);
    }

    /// <summary>
    /// The first-start line, under the tabs: which folder will be the library, and the two choices. No dialog: the
    /// work goes on around it, and the first save uses the folder shown if nothing was chosen.
    /// </summary>
    private void DrawLibraryBar(Rect r)
    {
        var lib = Library!;
        var t = Ui.Theme; var p = Ui.P;
        p.FillRect(r, Col.Lerp(t.Panel, t.Accent, 0.10f));
        p.FillRect(r.TakeBottom(1), t.PanelBorder);
        Icons.Draw(p, "folder", new Rect(r.X + 10, r.CenterY - 8, 16, 16), t.Accent);
        float bx = r.Right - 8;
        // Right end: a cross to put the question away for now (the first save uses the folder shown).
        var later = new Rect(bx - 22, r.CenterY - 10, 20, 20);
        if (Ui.IconButton(later, "close", "Decide later: the first save into the library uses this folder", id: "lib:later")) { _libraryAsk = false; RequestRedraw(); }
        bx = later.X - 8;
        if (_libraryTyping != null)
        {
            // No folder chooser on this system: the folder is typed.
            var cancel = new Rect(bx - 64, r.CenterY - 12, 64, 24);
            if (Ui.Button(cancel, "Cancel", idOverride: "lib:typecancel")) { _libraryTyping = null; _libraryProblem = null; }
            var use = new Rect(cancel.X - 8 - 56, r.CenterY - 12, 56, 24);
            LibraryUseRect = use; LibraryChooseRect = Rect.Empty;
            var label = new Rect(r.X + 34, r.Y, 150, r.H);
            p.TextIn("Library folder:", label, t.Text);
            var field = new Rect(label.Right, r.CenterY - 12, Math.Max(80, use.X - 8 - label.Right), 24);
            var typed = _libraryTyping ?? "";
            if (Ui.TextField(field, "lib:typing", ref typed)) _libraryTyping = typed;
            // (The field's own text while it is being typed in: Use takes what is in it.)
            var now = Ui.EditingText("lib:typing") ?? _libraryTyping ?? "";
            if (Ui.Button(use, "Use", style: ButtonStyle.Primary, idOverride: "lib:typeuse") && now.Trim().Length > 0)
            {
                var folder = now.Trim();
                Post(() => Call("wm.library_root", new() { ["path"] = folder }));
            }
            return;
        }
        var choose = new Rect(bx - 168, r.CenterY - 12, 168, 24);
        var useBtn = new Rect(choose.X - 8 - 84, r.CenterY - 12, 84, 24);
        LibraryUseRect = useBtn; LibraryChooseRect = choose;
        if (Ui.Button(useBtn, "Use this", style: ButtonStyle.Primary, tooltip: "Keep designs in this folder", idOverride: "lib:use")) Post(UseShownLibrary);
        if (Ui.Button(choose, "Choose another folder…", tooltip: "Pick the library's folder with the system's folder chooser", idOverride: "lib:choose")) Post(ChooseLibraryFolder);
        var text = _libraryProblem ?? $"Your library: {lib.Root}";
        var tr = new Rect(r.X + 34, r.Y, Math.Max(10, useBtn.X - r.X - 42), r.H);
        p.PushClip(tr);
        p.TextIn(text, tr, _libraryProblem != null ? t.Error : t.Text);
        p.PopClip();
        Ui.SetTooltip(Ui.Id("lib:text"), "Designs you save go into this folder, in folders of your own, with no file dialog.\nSave Outside Library… (File menu) saves anywhere else.", tr);
        Ui.Behavior(Ui.Id("lib:text"), tr);
    }

    // ---------------- Save a Copy in Library ----------------

    /// <summary>The name being typed for a copy (Save a Copy in Library), or null when none is asked for.</summary>
    internal string? CopyName { get; set; }

    /// <summary>Opens the Library panel with the name field of Save a Copy in Library, filled with "&lt;name&gt; copy".</summary>
    internal void StartCopyName()
    {
        if (Library == null) return;
        ShowLibraryPanel();
        var name = (Session.Doc.Name.Length > 0 ? Session.Doc.Name : "Untitled") + (Session.FilePath != null ? " copy" : "");
        CopyName = name;
        Ui.FocusText("lib:copyname", name);
        RequestRedraw();
    }

    /// <summary>The left dock shows the Library panel (in the Design workspace, where the dock is).</summary>
    public void ShowLibraryPanel()
    {
        if (Library == null) return;
        if (Workspace != Workspace.Design || Addon != null) OpenWorkspace(Workspace.Design);
        Prefs.LeftEditor = SpaceType.Library;
        RequestRedraw();
    }

    /// <summary>The editors the left dock offers: the Browser, and the Library where the window has one.</summary>
    internal SpaceType[] LeftDockChoices => Library != null ? new[] { SpaceType.Browser, SpaceType.Library } : new[] { SpaceType.Browser };
}
