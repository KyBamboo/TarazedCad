using TarazedCad.Core.IO;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// The Library panel (a tab of the left dock, beside the Browser): the library's folders and designs as one tree,
/// with each design's last change. Every change is a library command (LibraryOps), so the panel and scripts do the
/// same; nothing pops up: a note or a refusal shows as one line at the top of the panel.
/// </summary>
/// <remarks>
/// Click a folder to make it the current one (new designs are saved there); click its arrow to open or fold it.
/// Double-click a design to open it (one that is open already comes to the front). Drag a design or folder onto a
/// folder to move it. Right-click for Open, Rename, Move to Trash, Show in File Manager, New Folder. F2 renames and
/// Delete moves to the trash. The trash view (header) lists what was put there, each with Restore. The panel reads the
/// folders again when something is done here and every two seconds while it is shown, so files added by another
/// program appear. Designs carry no thumbnail picture yet (no .apx has one: the program does not write them), so
/// the rows show the name and the time of the last change.
/// </remarks>
public sealed class LibraryEditor : Editor
{
    public LibraryEditor(Workbench wb) : base(wb) { }
    public override SpaceType Type => SpaceType.Library;
    public override string Title => "Library";
    public override string Icon => "folder";

    private readonly HashSet<string> _open = new() { "" };
    private readonly Dictionary<string, IReadOnlyList<LibraryEntry>> _listing = new();
    private string _signature = "";
    private double _lastCheck = double.NegativeInfinity;
    private string? _selected;
    private string _shownFolder = "";
    private bool _trashView;
    private float _scroll;
    private string? _renaming;
    private string _renameText = "";
    // A row being dragged (its path), where the press was, and whether it has moved far enough to be a drag.
    private string? _drag;
    private Vec2f _dragFrom;
    private bool _dragging;
    // The one line at the top: what was done, or why not. A trashed item can be restored from it.
    private (string Text, bool Error, string? RestoreName)? _note;

    /// <summary>Rows drawn in the last frame: path ("" = the library itself), rectangle, folder or not (for tests).</summary>
    internal List<(string Path, Rect Rect, bool Folder)> Rows { get; } = new();
    /// <summary>The trash rows of the last frame with their Restore buttons (for tests).</summary>
    internal List<(string Name, Rect Restore)> TrashRows { get; } = new();
    internal Rect MoveIntoRect { get; private set; }
    internal Rect CopySaveRect { get; private set; }
    internal Rect NewFolderRect { get; private set; }
    internal Rect TrashToggleRect { get; private set; }
    internal Rect SaveOutsideRect { get; private set; }
    internal (string Text, bool Error, string? RestoreName)? Note => _note;
    internal bool TrashView { get => _trashView; set => _trashView = value; }

    /// <summary>Reads the folders again at the next frame.</summary>
    public void Rescan() { _listing.Clear(); _signature = ""; Wb.RequestRedraw(); }

    // The open folders stay as they are from tab to tab: the library is the window's, not the design's.

    /// <summary>
    /// The panel's own row of buttons, at the top of the panel (the dock's header holds the Browser and Library tabs and
    /// has no room left): New Folder on the left; Save Outside Library, the trash and Show in File Manager on the right.
    /// </summary>
    private void DrawToolbar(Rect row)
    {
        var nf = new Rect(row.X, row.Y + 2, Math.Min(112, row.W - 80), 22);
        NewFolderRect = nf;
        if (Ui.Button(nf, "New Folder", "plus", tooltip: "A new folder in the current folder", idOverride: "lib:newfolder")) Run("library.new_folder", new(), startRename: true);
        float x = row.Right;
        Rect Next() { x -= 24; return new Rect(x, row.Y + 2, 22, 22); }
        var reveal = Next();
        if (Ui.IconButton(reveal, "open", "Show in the file manager", id: "lib:reveal")) Run("library.reveal", new() { ["path"] = _selected ?? Wb.Documents!.LibraryFolder });
        TrashToggleRect = Next();
        if (Ui.IconButton(TrashToggleRect, "delete", _trashView ? "Back to the library" : "The library's trash: what was moved there, to restore", selected: _trashView, id: "lib:trashview")) { _trashView = !_trashView; _note = null; }
        SaveOutsideRect = Next();
        if (Ui.IconButton(SaveOutsideRect, "export", "Save Outside Library… (a file anywhere, with the system's file chooser)", id: "lib:saveoutside")) Wb.Post(() => Wb.Call("library.save_outside", invoke: true));
    }

    public override void Draw(Rect r)
    {
        var lib = Wb.Library;
        var set = Wb.Documents;
        P.FillRect(r, T.Panel);
        Rows.Clear(); TrashRows.Clear();
        MoveIntoRect = Rect.Empty; CopySaveRect = Rect.Empty;
        if (lib == null || set == null)
        {
            P.TextIn("This window has no library.", r.Inset(10, 8).TakeTop(20), T.TextDim);
            return;
        }
        Watch(lib);
        // The current folder (chosen here, by a script, or where a copy goes) is shown open, with its parents.
        if (set.LibraryFolder != _shownFolder)
        {
            _shownFolder = set.LibraryFolder;
            var parts = _shownFolder.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i <= parts.Length; i++) _open.Add(string.Join('/', parts.Take(i)));
            Rescan();
        }
        var area = r.Inset(6, 6);
        DrawToolbar(area.TakeTop(26));
        area = area.CutTop(32);

        // The design in front has a file outside the library: offer to move it in.
        if (set.Active.OutsideLibrary && Wb.Session.FilePath is { } outside)
        {
            var row = area.TakeTop(46); area = area.CutTop(50);
            P.FillRoundRect(row, 4, Col.Lerp(T.Panel, T.Warning, 0.15f));
            P.PushClip(row.Inset(8, 0));
            P.TextIn($"{Path.GetFileName(outside)} is outside the library.", new Rect(row.X + 8, row.Y + 2, row.W - 16, 20), T.Text, HAlign.Left, FontSize.Small);
            P.PopClip();
            MoveIntoRect = new Rect(row.X + 8, row.Bottom - 22, Math.Min(150, row.W - 16), 19);
            if (Ui.Button(MoveIntoRect, "Move into library", "folder", tooltip: $"Move the file into {FolderSaid(set.LibraryFolder)}; the tab goes on with it there.\n{outside}", idOverride: "lib:moveinto"))
                Run("library.move_into", new());
        }

        // Save a Copy in Library: the name is typed here.
        if (Wb.CopyName is { } copyName)
        {
            var row = area.TakeTop(50); area = area.CutTop(54);
            P.FillRoundRect(row, 4, Col.Lerp(T.Panel, T.Accent, 0.10f));
            P.TextIn($"{(Wb.Session.FilePath != null ? "Save a copy" : "Save")} in {FolderSaid(set.LibraryFolder)} as:", new Rect(row.X + 8, row.Y + 2, row.W - 16, 20), T.Text, HAlign.Left, FontSize.Small);
            var cancel = new Rect(row.Right - 26, row.Bottom - 25, 22, 22);
            CopySaveRect = new Rect(cancel.X - 54, row.Bottom - 25, 50, 22);
            var field = new Rect(row.X + 8, row.Bottom - 25, Math.Max(40, CopySaveRect.X - row.X - 12), 22);
            var text = copyName;
            bool save = false;
            if (Ui.TextField(field, "lib:copyname", ref text))
            {
                Wb.CopyName = text;
                if (Ui.TextEndKey is "Enter" or "KeypadEnter") save = true;
                if (Ui.TextEndKey == "Escape") Wb.CopyName = null;
            }
            if (Ui.Button(CopySaveRect, "Save", style: ButtonStyle.Primary, idOverride: "lib:copysave")) save = true;
            if (Ui.IconButton(cancel, "close", "Cancel", id: "lib:copycancel")) Wb.CopyName = null;
            if (save)
            {
                var name = (Ui.EditingText("lib:copyname") ?? Wb.CopyName ?? text).Trim();
                Wb.CopyName = null;
                Ui.DropFocus();
                if (name.Length > 0) Run("library.save_copy", new() { ["name"] = name });
            }
        }

        if (_note is { } note)
        {
            var row = area.TakeTop(24); area = area.CutTop(28);
            float rw = 0;
            if (note.RestoreName is { } rn)
            {
                rw = 64;
                if (Ui.Button(new Rect(row.Right - rw, row.Y + 2, rw, 20), "Restore", "undo", idOverride: "lib:noterestore")) Run("library.restore", new() { ["name"] = rn });
            }
            var tr = new Rect(row.X + 2, row.Y, row.W - rw - 8, row.H);
            P.PushClip(tr);
            P.TextIn(note.Text, tr, note.Error ? T.Error : T.TextDim, HAlign.Left, FontSize.Small);
            P.PopClip();
            Ui.SetTooltip(Ui.Id("lib:note"), note.Text, tr);
            Ui.Behavior(Ui.Id("lib:note"), tr);
        }

        if (_trashView) { DrawTrash(lib, area); return; }

        // The tree: the library's own row, then every open folder's folders and designs.
        const float rowH = 22;
        var rows = new List<(LibraryEntry? Entry, int Depth)> { (null, 0) };
        if (_open.Contains("")) AddRows(lib, "", 1, rows);
        float contentH = rows.Count * rowH;
        if (Ui.IsMouseOver(area) && Ui.In.WheelY != 0) { _scroll -= Ui.In.WheelY * 44; Ui.In.WheelY = 0; }
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, contentH - area.H));
        P.PushClip(area);
        float y = area.Y - _scroll;
        string? dropOn = null;
        foreach (var (entry, depth) in rows)
        {
            var rr = new Rect(area.X, y, area.W, rowH);
            y += rowH;
            if (rr.Bottom < area.Y || rr.Y > area.Bottom) continue;
            var path = entry?.RelativePath ?? "";
            bool folder = entry?.IsFolder ?? true;
            Rows.Add((path, rr, folder));
            if (DrawRow(lib, set, entry, depth, rr) && folder) dropOn = path;
        }
        P.PopClip();
        if (rows.Count == 1 && lib.List("").Count == 0)
            P.TextIn("Nothing here yet: Save (Ctrl+S) puts a new design here, no dialog.", new Rect(area.X + 6, area.Y + rowH + 4, area.W - 12, 20), T.TextDim, HAlign.Left, FontSize.Small);

        // A drag ends over a folder: the design or folder moves there.
        if (_drag != null)
        {
            if (Ui.In.Down[0])
            {
                if ((Ui.In.Mouse - _dragFrom).Length > 6) _dragging = true;
                if (_dragging)
                {
                    // Over the 3D view a design says what letting go does there.
                    bool overView = !_drag.EndsWith(ApxArchive.Extension, StringComparison.OrdinalIgnoreCase) ? false : Wb.View3D?.DropPoint(Ui.In.Mouse) != null;
                    P.TextIn(overView ? $"Link {Library.NameOf(_drag)} here" : Library.NameOf(_drag), new Rect(Ui.In.Mouse.X + 14, Ui.In.Mouse.Y - 6, 220, 18), overView ? T.Text : T.TextDim, HAlign.Left, FontSize.Small);
                    Wb.RequestRedraw();
                }
            }
            else
            {
                var from = _drag; var into = dropOn;
                bool moved = _dragging;
                _drag = null; _dragging = false;
                if (moved && into != null && into != from && Library.FolderOf(from) != into)
                    Run("library.move", new() { ["path"] = from, ["folder"] = into });
                // A design let go over the 3D view: it is linked into the design in front, where it was dropped.
                else if (moved && into == null && from.EndsWith(ApxArchive.Extension, StringComparison.OrdinalIgnoreCase)
                         && Wb.View3D?.DropPoint(Ui.In.Mouse) is { } at)
                    Wb.Call("insert.linked_model", new() { ["path"] = from, ["at"] = FormattableString.Invariant($"{at.X:0.###}, {at.Y:0.###}, {at.Z:0.###}") });
            }
        }
    }

    /// <summary>A folder as a message says it: "the library" or "Brackets".</summary>
    private static string FolderSaid(string folder) => folder.Length == 0 ? "the library" : folder;

    private void AddRows(Library lib, string folder, int depth, List<(LibraryEntry? Entry, int Depth)> rows)
    {
        foreach (var e in Listing(lib, folder))
        {
            rows.Add((e, depth));
            if (e.IsFolder && _open.Contains(e.RelativePath)) AddRows(lib, e.RelativePath, depth + 1, rows);
        }
    }

    private IReadOnlyList<LibraryEntry> Listing(Library lib, string folder)
    {
        if (!_listing.TryGetValue(folder, out var list)) _listing[folder] = list = lib.List(folder);
        return list;
    }

    /// <summary>
    /// Every two seconds: has anything changed in the open folders (by this program or another)? Then they are read
    /// again. Cheap: one listing of each open folder, no file is opened.
    /// </summary>
    private void Watch(Library lib)
    {
        double now = Ui.In.Time;
        if (_listing.Count > 0 && now - _lastCheck < 2) return;
        _lastCheck = now;
        var sig = string.Join("\n", _open.OrderBy(f => f, StringComparer.Ordinal).Select(f => f + ":" + lib.Signature(f)));
        if (sig != _signature) { _signature = sig; _listing.Clear(); Wb.RequestRedraw(); }
        // The linked models of the open designs: a source saved again, trashed or restored shows on their marks.
        if (Wb.Documents?.RefreshLinks() == true) Wb.RequestRedraw();
    }

    /// <summary>Draws one row; true while a drag is over it.</summary>
    private bool DrawRow(Library lib, DocumentSet set, LibraryEntry? entry, int depth, Rect r)
    {
        var path = entry?.RelativePath ?? "";
        bool folder = entry?.IsFolder ?? true;
        uint id = Ui.Id("lib:row:" + path);
        var (hov, _, clicked) = Ui.Behavior(id, r);
        bool current = folder && path == set.LibraryFolder;
        bool selected = _selected == path || (_selected == null && current);
        // (By position: while the mouse holds the dragged row, no other row counts as hovered.)
        bool dragOver = _dragging && folder && r.Contains(Ui.In.Mouse) && _drag != path;
        if (dragOver) P.FillRoundRect(r, 3, Col.Lerp(T.Panel, T.Accent, 0.30f));
        else if (selected) P.FillRoundRect(r, 3, T.SelectionBg);
        else if (hov) P.FillRoundRect(r, 3, T.ButtonHover);
        float x = r.X + 4 + depth * 14;
        var chevron = new Rect(x, r.CenterY - 7, 14, 14);
        bool isOpen = folder && _open.Contains(path);
        if (folder && (entry == null || Listing(lib, path).Count > 0 || isOpen))
            Icons.Draw(P, isOpen ? "chevron_down" : "chevron_right", chevron, T.IconColor);
        x += 16;
        Icons.Draw(P, folder ? "folder" : "file", new Rect(x, r.CenterY - 8, 16, 16), folder ? T.Accent : T.IconColor);
        x += 20;
        string label = entry == null ? "Library" : entry.Name;
        // An open design is marked: its name in the tab row.
        bool openNow = !folder && set.Items.Any(d => d.LibraryPath == path);
        string? when = entry is { IsFolder: false } ? When(entry.ModifiedUtc) : null;
        float whenW = when != null ? P.MeasureText(when, FontSize.Small).X + 8 : 0;
        var textRect = new Rect(x, r.Y, Math.Max(10, r.Right - x - whenW - 4), r.H);
        if (_renaming == path && entry != null)
        {
            if (Ui.TextField(textRect.Inset(0, 1), "lib:rename", ref _renameText, autoFocus: true))
            {
                var name = _renameText.Trim();
                _renaming = null;
                if (Ui.TextEndKey != "Escape" && name.Length > 0 && name != entry.Name) Run("library.rename", new() { ["path"] = path, ["name"] = name });
            }
            else if (!Ui.IsEditingText) _renaming = null;
        }
        else
        {
            P.PushClip(textRect);
            P.TextIn(label, textRect, T.Text, HAlign.Left, FontSize.Normal);
            P.PopClip();
            if (when != null) P.TextIn(when, new Rect(r.Right - whenW - 4, r.Y, whenW, r.H), T.TextDim, HAlign.Right, FontSize.Small);
            if (openNow) P.FillCircle(new Vec2f(x - 24, r.CenterY), 2.5f, T.Accent);
        }
        string tip = entry == null ? $"{lib.Root}\nNew designs are saved in the folder chosen here." :
            folder ? $"{path}\nClick: new designs are saved here." : $"{path}\nLast changed {entry.ModifiedUtc.ToLocalTime():g}. Double-click to open." + (openNow ? "\nOpen in a tab." : "");
        Ui.SetTooltip(id, tip, r);

        if (hov && Ui.In.Pressed[0] && _renaming != path)
        {
            bool onChevron = folder && chevron.Inset(-3).Contains(Ui.In.Mouse);
            if (onChevron) { if (!_open.Remove(path)) _open.Add(path); Rescan(); }
            else
            {
                _selected = path;
                if (folder) set.LibraryFolder = path;
                if (entry != null) { _drag = path; _dragFrom = Ui.In.Mouse; _dragging = false; }
            }
        }
        if (clicked && Ui.In.DoubleClick && !_dragging)
        {
            if (!folder) Run("library.open", new() { ["path"] = path });
            else if (!_open.Remove(path)) _open.Add(path);
        }
        if (hov && Ui.In.Pressed[1]) { _selected = path; Ui.OpenMenu("lib:ctx", Ui.In.Mouse, Menu(set, entry)); }
        return dragOver;
    }

    private List<MenuEntry> Menu(DocumentSet set, LibraryEntry? entry)
    {
        var list = new List<MenuEntry>();
        var path = entry?.RelativePath ?? "";
        bool folder = entry?.IsFolder ?? true;
        if (!folder) list.Add(new MenuEntry("Open", () => Run("library.open", new() { ["path"] = path }), "open"));
        if (folder) list.Add(new MenuEntry("New Folder Here", () => { set.LibraryFolder = path; Run("library.new_folder", new() { ["parent"] = path }, startRename: true); }, "plus"));
        if (entry != null)
        {
            list.Add(new MenuEntry("Rename", () => StartRename(entry), "rename", "F2"));
            list.Add(new MenuEntry("Move to Trash", () => Trash(path), "delete", "Delete"));
        }
        list.Add(new MenuEntry("Show in File Manager", () => Run("library.reveal", new() { ["path"] = path }), "open"));
        return list;
    }

    private void StartRename(LibraryEntry entry)
    {
        _renaming = entry.RelativePath;
        _renameText = entry.Name;
        Ui.FocusText("lib:rename", entry.Name);
    }

    private void Trash(string path) => Run("library.trash", new() { ["path"] = path });

    public override bool HandleKey(KeyPress key)
    {
        if (Wb.Library is not { } lib || _trashView || _selected is not { Length: > 0 } sel || Ui.IsEditingText) return false;
        if (key.Key == "F2" && key.Mods == Mods.None)
        {
            var entry = Listing(lib, Library.FolderOf(sel)).FirstOrDefault(e => e.RelativePath == sel);
            if (entry != null) StartRename(entry);
            return true;
        }
        if (key.Key == "Delete" && key.Mods == Mods.None) { Trash(sel); return true; }
        return false;
    }

    /// <summary>The trash: what was moved there, the latest first, each with Restore. Nothing in it is deleted by the program.</summary>
    private void DrawTrash(Library lib, Rect area)
    {
        var head = area.TakeTop(36);
        P.TextIn("Trash", new Rect(head.X + 4, head.Y, head.W, 18), T.Text);
        P.TextIn("Nothing here is deleted by TarazedCad. Restore puts it back where it was.", new Rect(head.X + 4, head.Y + 17, head.W - 8, 16), T.TextDim, HAlign.Left, FontSize.Small);
        var list = area.CutTop(40);
        var items = lib.TrashItems();
        if (items.Count == 0) { P.TextIn("The trash is empty.", new Rect(list.X + 4, list.Y, list.W, 20), T.TextDim, HAlign.Left, FontSize.Small); return; }
        float y = list.Y;
        P.PushClip(list);
        foreach (var e in items)
        {
            var rr = new Rect(list.X, y, list.W, 24);
            y += 26;
            Icons.Draw(P, e.IsFolder ? "folder" : "file", new Rect(rr.X + 4, rr.CenterY - 8, 16, 16), T.IconColor);
            var restore = new Rect(rr.Right - 66, rr.Y + 2, 64, 20);
            TrashRows.Add((e.Name, restore));
            var tr = new Rect(rr.X + 24, rr.Y, restore.X - rr.X - 28, rr.H);
            P.PushClip(tr);
            P.TextIn($"{Library.NameOf(e.Name)}  ·  from {FolderSaid(e.From)}", tr, T.Text, HAlign.Left, FontSize.Small);
            P.PopClip();
            if (Ui.Button(restore, "Restore", idOverride: "lib:restore:" + e.Name)) Run("library.restore", new() { ["name"] = e.Name });
        }
        P.PopClip();
    }

    /// <summary>"14:05" today, "Dec 3" this year, "2025-12-03" before.</summary>
    private static string When(DateTime utc)
    {
        var t = utc.ToLocalTime(); var now = DateTime.Now;
        if (t.Date == now.Date) return t.ToString("HH:mm");
        if (t.Year == now.Year) return t.ToString("MMM d");
        return t.ToString("yyyy-MM-dd");
    }

    /// <summary>
    /// Runs a library command after this frame, and shows what it said in the panel's note line. A design that was
    /// moved to the trash can be restored from that line.
    /// </summary>
    private void Run(string op, Dictionary<string, object?> args, bool startRename = false)
    {
        Wb.Post(() =>
        {
            var session = Wb.Session;
            var parent = Library.Normalize(args.TryGetValue("parent", out var p) && p is string ps && ps.Length > 0 ? ps : Wb.Documents?.LibraryFolder);
            // (For a new folder: the folders there before, so the new one is known after.)
            var before = startRename && Wb.Library is { } l0 ? l0.List(parent).Select(e => e.RelativePath).ToHashSet() : null;
            (ReportLevel Level, string Text)? said = null;
            void Hear(ReportLevel l, string m) => said = (l, m);
            session.Reported += Hear;
            bool ok;
            try { ok = Wb.Call(op, args); }
            finally { session.Reported -= Hear; }
            string? restore = null;
            if (ok && op == "library.trash" && Wb.Library is { } lib)
                restore = lib.TrashItems().FirstOrDefault()?.Name;
            _note = said is { } s ? (s.Text, s.Level >= ReportLevel.Warning || !ok, restore) : null;
            Rescan();
            if (ok && before != null && Wb.Library is { } l2)
            {
                // The new folder: open its parent and let its name be typed over at once.
                _open.Add(parent);
                if (l2.List(parent).FirstOrDefault(e => e.IsFolder && !before.Contains(e.RelativePath)) is { } made) { _selected = made.RelativePath; StartRename(made); }
            }
        });
    }
}
