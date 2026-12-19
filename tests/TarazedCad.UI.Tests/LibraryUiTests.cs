using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Testing;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

/// <summary>
/// The library in the window: the first-start line, the Library panel, Save a Copy in Library, the mark on tabs of
/// designs outside the library, and the page (no library at all). The whole window runs with a painter and a graphics
/// layer that draw nothing; the library is in a temporary folder and the preferences in a temporary file.
/// </summary>
public static class LibraryUiTests
{
    internal sealed class Platform : IPlatformServices
    {
        public List<string> Asked { get; } = new();
        public string? Answer;
        public string? GetClipboard() => null;
        public void SetClipboard(string text) { }
        public string? FileDialog(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, out bool available)
        { Asked.Add(title); available = true; return Answer; }
        public void SetCursor(UiCursor cursor) { }
        public void SetTitle(string title) { }
        public void RequestClose() { }
    }

    internal sealed class Window : IDisposable
    {
        public required Workbench Wb;
        public required Ui Ui;
        public required DocumentSet? Set;
        public required Platform Platform;
        public required List<string> Said;
        public required AddonWorkspaceTests.NoPainter Painter;
        public required string Dir;
        public required string? KeptPrefs;
        public Rect Screen = new(0, 0, 1440, 900);
        public Library Lib => Set!.Library!;
        public LibraryEditor Panel => (LibraryEditor)Wb.EditorOf(SpaceType.Library);

        public void Frame(Action? input = null)
        {
            Painter.Said!.Clear();
            Ui.In.BeginFrame();
            Ui.In.Time += 0.016;
            input?.Invoke();
            Ui.BeginFrame();
            Wb.Frame(Screen);
            Ui.EndFrame();
        }

        public void Click(Rect r, int button = 0, bool twice = false)
        {
            Frame(() => { Ui.In.Mouse = new Vec2f(r.CenterX, r.CenterY); });
            Frame(() => { Ui.In.Pressed[button] = true; Ui.In.Down[button] = true; });
            Frame(() => { Ui.In.Down[button] = false; Ui.In.Released[button] = true; });
            if (twice)
            {
                Frame(() => { Ui.In.Pressed[button] = true; Ui.In.Down[button] = true; Ui.In.DoubleClick = true; });
                Frame(() => { Ui.In.Down[button] = false; Ui.In.Released[button] = true; Ui.In.DoubleClick = true; });
            }
            Frame(); Frame();
        }

        public void Drag(Rect from, Rect to)
        {
            Frame(() => { Ui.In.Mouse = new Vec2f(from.CenterX, from.CenterY); });
            Frame(() => { Ui.In.Pressed[0] = true; Ui.In.Down[0] = true; });
            for (int i = 1; i <= 4; i++)
            {
                float k = i / 4f;
                Frame(() => { Ui.In.Down[0] = true; Ui.In.Mouse = new Vec2f(from.CenterX + (to.CenterX - from.CenterX) * k, from.CenterY + (to.CenterY - from.CenterY) * k); });
            }
            Frame(() => { Ui.In.Down[0] = false; Ui.In.Released[0] = true; });
            Frame(); Frame();
        }

        public void Key(string key, Mods mods = Mods.None)
        {
            Frame(() => { Ui.In.Mods = mods; Ui.In.Keys.Add(new KeyPress(key, mods, false)); });
            Frame(() => Ui.In.Mods = Mods.None);
            Frame(); Frame();
        }

        public void Type(string text) { Frame(() => Ui.In.Text.Append(text)); Frame(); }

        public Rect Row(string path) => Panel.Rows.First(r => r.Path == path).Rect;

        public void Dispose()
        {
            Preferences.FileOverride = KeptPrefs;
            if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
        }
    }

    /// <summary>A desktop window with a library in a temporary folder (<paramref name="library"/> false: the browser page).</summary>
    internal static Window Make(bool library = true)
    {
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad-libui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var kept = Preferences.FileOverride;
        Preferences.FileOverride = Path.Combine(dir, "preferences.json");
        var painter = new AddonWorkspaceTests.NoPainter { Said = new List<string>() };
        var ui = new Ui(painter, Theme.Light);
        var kernel = KernelFactory.CreateMeshKernel();
        var session = new CadSession(kernel);
        var view = new View3DEditor(null, new RoutePipeDialogTests.NoGpu());
        var platform = new Platform();
        var wb = new Workbench(session, ui, platform, view);
        DocumentSet? set = null;
        if (library)
        {
            set = new DocumentSet(session, () => new CadSession(kernel)) { Library = new Library(Path.Combine(dir, "Documents", "TarazedCad Library")) };
            wb.UseDocuments(set);
        }
        var w = new Window { Wb = wb, Ui = ui, Set = set, Platform = platform, Said = painter.Said!, Painter = painter, Dir = dir, KeptPrefs = kept };
        w.Frame(); w.Frame();
        return w;
    }

    private static void Box(CadSession s, string length = "40 mm") =>
        Assert.Equal(OpStatus.Finished, s.Call("feature.box", new Dictionary<string, object?> { ["length"] = length, ["width"] = "30 mm", ["height"] = "10 mm" }));

    [Test]
    public static void TheFirstStartLineShowsTheDefaultAndUseThisKeepsIt()
    {
        using var w = Make();
        Assert.Equal(0f, w.Wb.LibraryBarHeight, "not shown unless the host asks (it never does in script and screenshot runs)");
        w.Wb.AskLibraryRoot();
        w.Frame(); w.Frame();
        Assert.Equal(34f, w.Wb.LibraryBarHeight);
        Assert.True(w.Said.Any(s => s == $"Your library: {w.Lib.Root}"), "the line names the folder: " + string.Join(" | ", w.Said.Take(40)));
        Assert.True(w.Said.Contains("Use this") && w.Said.Contains("Choose another folder…"));
        Assert.False(Directory.Exists(w.Lib.Root), "nothing is made on disk before the user agrees");
        w.Click(w.Wb.LibraryUseRect);
        Assert.Equal(w.Lib.Root, w.Wb.Prefs.LibraryRoot, "kept in the preferences");
        Assert.True(File.ReadAllText(Preferences.FilePath).Contains("TarazedCad Library"), "and written to the preferences file");
        Assert.True(Directory.Exists(w.Lib.Root), "the folder is made now");
        Assert.Equal(0f, w.Wb.LibraryBarHeight, "the line goes");
    }

    [Test]
    public static void IgnoredTheFirstSaveUsesTheFolderShownWithNoDialog()
    {
        using var w = Make();
        w.Wb.AskLibraryRoot();
        w.Frame();
        Box(w.Wb.Session);
        w.Wb.Session.Doc.Name = "Bracket";
        w.Key("S", Mods.Ctrl);
        Assert.Equal(0, w.Platform.Asked.Count, "no file dialog");
        Assert.True(File.Exists(Path.Combine(w.Lib.Root, "Bracket.apx")), "saved by name in the library");
        Assert.Equal(w.Lib.Root, w.Wb.Prefs.LibraryRoot, "the folder shown is kept from now on");
        Assert.Equal(0f, w.Wb.LibraryBarHeight, "and the line goes");
        Assert.True(w.Said.Any(s => s.StartsWith("Saved Bracket.apx in the library")), "the status line says where");
    }

    [Test]
    public static void ChooseAnotherFolderUsesTheChooserOrATypedFolder()
    {
        using var w = Make();
        var other = Path.Combine(w.Dir, "My Designs");
        w.Wb.FolderChooser = _ => (other, true);
        w.Wb.AskLibraryRoot();
        w.Frame();
        w.Click(w.Wb.LibraryChooseRect);
        Assert.Equal(Path.GetFullPath(other), w.Lib.Root);
        Assert.Equal(w.Lib.Root, w.Wb.Prefs.LibraryRoot);
        Assert.Equal(0f, w.Wb.LibraryBarHeight);

        // No chooser on this system: the line turns into a field to type the folder in.
        var typed = Path.Combine(w.Dir, "Typed");
        w.Wb.FolderChooser = _ => (null, false);
        w.Wb.AskLibraryRoot();
        w.Frame();
        w.Click(w.Wb.LibraryChooseRect);
        Assert.Equal(34f, w.Wb.LibraryBarHeight);
        Assert.True(w.Said.Contains("Library folder:"), "the field to type in");
        w.Frame(() => { for (int i = 0; i < 400; i++) w.Ui.In.Keys.Add(new KeyPress("Backspace", Mods.None, false)); });
        w.Type(typed);
        w.Click(w.Wb.LibraryUseRect);
        Assert.Equal(Path.GetFullPath(typed), w.Lib.Root);
        Assert.True(Directory.Exists(typed));
    }

    [Test]
    public static void ThePanelListsFoldersAndDesignsAndMovesTrashesAndRestores()
    {
        using var w = Make();
        var s = w.Wb.Session;
        Assert.Equal(OpStatus.Finished, s.Call("wm.library_root", new Dictionary<string, object?> { ["path"] = w.Lib.Root }));
        Assert.Equal(OpStatus.Finished, s.Call("library.new_folder", new Dictionary<string, object?> { ["name"] = "Brackets" }));
        Box(s); s.Doc.Name = "Hinge";
        Assert.Equal(OpStatus.Finished, s.Call("wm.save"));
        Assert.Equal(OpStatus.Finished, s.Call("wm.new"));
        Box(w.Set!.Active.Session, "60 mm"); w.Set.Active.Session.Doc.Name = "Spacer";
        Assert.Equal(OpStatus.Finished, w.Set.Active.Session.Call("wm.save"));
        Assert.Equal(OpStatus.Finished, w.Set.Active.Session.Call("wm.tab_close"));
        Assert.Equal(OpStatus.Finished, s.Call("wm.library_panel"));
        w.Frame(); w.Frame();
        Assert.Equal(SpaceType.Library, w.Wb.Prefs.LeftEditor, "the Library tab of the left dock is in front");
        Assert.True(w.Wb.LeftDockTabRects.Select(t => t.Editor).SequenceEqual(new[] { SpaceType.Browser, SpaceType.Library }), "dock tabs: " + string.Join(",", w.Wb.LeftDockTabRects.Select(t => t.Editor)));
        Assert.Equal(",Brackets,Hinge.apx,Spacer.apx", string.Join(",", w.Panel.Rows.Select(r => r.Path)), "the library row, its folder, its designs");

        // A click on a folder makes it the current one: new designs are saved there.
        w.Click(w.Row("Brackets"));
        Assert.Equal("Brackets", w.Set.LibraryFolder);

        // Double-click opens a design in a tab of its own; again, the open tab comes to the front.
        w.Click(w.Row("Spacer.apx"), twice: true);
        Assert.Equal(2, w.Set.Items.Count);
        Assert.Equal("Spacer.apx", w.Set.Active.LibraryPath);
        w.Set.Activate(w.Set.Items[0]);
        w.Frame();
        w.Click(w.Row("Spacer.apx"), twice: true);
        Assert.Equal(2, w.Set.Items.Count, "no second tab");
        Assert.Equal("Spacer.apx", w.Set.Active.LibraryPath);

        // Drag a design onto a folder: it moves there, and the open design follows.
        w.Drag(w.Row("Spacer.apx"), w.Row("Brackets"));
        Assert.True(File.Exists(w.Lib.FullPath("Brackets/Spacer.apx")), w.Panel.Note?.Text ?? "no note: the move did not run");
        Assert.Equal("Brackets/Spacer.apx", w.Set.Active.LibraryPath);

        // Delete moves a closed design to the trash; the note line offers Restore.
        w.Set.Activate(w.Set.Items[0]);
        Assert.Equal(OpStatus.Finished, w.Wb.Session.Call("wm.tab_close", new Dictionary<string, object?> { ["index"] = 2 }));
        w.Frame();
        w.Click(w.Row("Hinge.apx"));
        // (Hinge is open in the first tab: the trash is refused, in the panel's own line.)
        w.Key("Delete");
        Assert.True(w.Panel.Note is { Error: true } n && n.Text.Contains("close its tab first"), w.Panel.Note?.Text ?? "no note");
        Assert.True(File.Exists(w.Lib.FullPath("Hinge.apx")), "Hinge stays");
        w.Frame(() => { w.Ui.In.Mouse = new Vec2f(w.Row("Brackets").CenterX, w.Row("Brackets").CenterY); });
        w.Click(w.Row("Brackets"));
        w.Frame();
        // The current folder is shown open; its arrow folds it and opens it again.
        Assert.True(w.Panel.Rows.Any(r => r.Path == "Brackets/Spacer.apx"), "the current folder is open: " + string.Join(",", w.Panel.Rows.Select(r => r.Path)));
        var arrow = w.Row("Brackets");
        w.Click(new Rect(arrow.X + 4 + 14, arrow.CenterY - 7, 14, 14));
        Assert.False(w.Panel.Rows.Any(r => r.Path == "Brackets/Spacer.apx"), "folded");
        w.Click(new Rect(arrow.X + 4 + 14, arrow.CenterY - 7, 14, 14));
        Assert.True(w.Panel.Rows.Any(r => r.Path == "Brackets/Spacer.apx"), "open again: " + string.Join(",", w.Panel.Rows.Select(r => r.Path)));
        // Select Spacer, Delete.
        w.Click(w.Row("Brackets/Spacer.apx"));
        w.Key("Delete");
        Assert.False(File.Exists(w.Lib.FullPath("Brackets/Spacer.apx")), w.Panel.Note?.Text ?? "");
        Assert.True(w.Panel.Note is { Error: false, RestoreName: "Spacer.apx" }, w.Panel.Note?.ToString() ?? "");
        // The trash view lists it with Restore; Restore puts it back where it was.
        w.Click(w.Panel.TrashToggleRect);
        Assert.True(w.Panel.TrashView && w.Panel.TrashRows.Count == 1, "one thing in the trash");
        w.Click(w.Panel.TrashRows[0].Restore);
        Assert.True(File.Exists(w.Lib.FullPath("Brackets/Spacer.apx")), "restored to its folder");
        w.Click(w.Panel.TrashToggleRect);
        Assert.False(w.Panel.TrashView);

        // A design added by another program appears within a few seconds.
        File.Copy(w.Lib.FullPath("Hinge.apx"), w.Lib.FullPath("From outside.apx"));
        w.Frame(() => w.Ui.In.Time += 3);
        w.Frame();
        Assert.True(w.Panel.Rows.Any(r => r.Path == "From outside.apx"), string.Join(",", w.Panel.Rows.Select(r => r.Path)));

        // New Folder: made in the current folder, its name ready to type over.
        w.Click(w.Row(""));
        w.Click(w.Panel.NewFolderRect);
        Assert.True(w.Ui.IsEditingText, "the new folder's name is being edited: " + (w.Panel.Note?.Text ?? "no note") + " / " + string.Join(",", w.Panel.Rows.Select(r => r.Path)) + " / " + w.Panel.NewFolderRect);
        w.Type("Plates");
        w.Key("Enter");
        Assert.True(Directory.Exists(w.Lib.FullPath("Plates")), w.Panel.Note?.Text ?? string.Join(",", w.Lib.List().Select(e => e.Name)));
        Assert.False(Directory.Exists(w.Lib.FullPath("New Folder")));
    }

    [Test]
    public static void SaveACopyInLibraryAsksTheNameInThePanel()
    {
        using var w = Make();
        var s = w.Wb.Session;
        Box(s); s.Doc.Name = "Bracket";
        Assert.Equal(OpStatus.Finished, s.Call("wm.save"));
        var file = s.FilePath;
        // The File menu: Save a Copy in Library (with Save As's key) and Save Outside Library; no Save As.
        var menu = w.Wb.BuildMenu("file");
        Assert.True(menu.Any(m => m.Label == "Save a Copy in Library..." && m.Shortcut == "Ctrl+Shift+S"), string.Join(" | ", menu.Select(m => m.Label + " " + m.Shortcut)));
        Assert.True(menu.Any(m => m.Label == "Save Outside Library..."));
        Assert.False(menu.Any(m => m.Label == "Save As..."));

        w.Key("S", Mods.Ctrl | Mods.Shift);
        Assert.Equal(0, w.Platform.Asked.Count, "no dialog");
        Assert.Equal(SpaceType.Library, w.Wb.Prefs.LeftEditor, "the Library panel shows the name field");
        Assert.Equal("Bracket copy", w.Wb.CopyName);
        Assert.True(w.Ui.IsEditingText);
        w.Type("Bracket long");
        w.Key("Enter");
        Assert.True(File.Exists(Path.Combine(w.Lib.Root, "Bracket long.apx")), w.Panel.Note?.Text ?? "no note");
        Assert.Equal(file, s.FilePath, "the tab keeps its own file");
        Assert.Null(w.Wb.CopyName);
    }

    [Test]
    public static void ADesignOutsideTheLibraryIsMarkedAndMovesIn()
    {
        using var w = Make();
        var s = w.Wb.Session;
        Box(s);
        var outside = Path.Combine(w.Dir, "Desktop", "Plate.apx");
        w.Platform.Answer = outside;
        Assert.Equal(OpStatus.Finished, s.Call("library.save_outside", null, invoke: true));
        Assert.Equal("Save Outside Library", w.Platform.Asked.Single(), "the system's chooser");
        w.Frame(); w.Frame();
        Assert.Equal(1, w.Wb.OutsideMarkRects.Count, "the tab carries the mark");
        Assert.Equal(OpStatus.Finished, s.Call("wm.library_panel"));
        w.Frame(); w.Frame();
        Assert.True(w.Panel.MoveIntoRect.W > 0, "the panel offers Move into library");
        Assert.True(w.Said.Any(t => t == "Plate.apx is outside the library."));
        w.Click(w.Panel.MoveIntoRect);
        Assert.False(File.Exists(outside));
        Assert.Equal(Path.Combine(w.Lib.Root, "Plate.apx"), s.FilePath, "the tab goes on with the file in its new place");
        Assert.Equal(0, w.Wb.OutsideMarkRects.Count, "no mark any more");
        Assert.Equal(0f, w.Panel.MoveIntoRect.W);
    }

    [Test]
    public static void ThePageShowsNoLibrary()
    {
        using var w = Make(library: false);
        w.Wb.AskLibraryRoot();
        w.Frame();
        Assert.Equal(0f, w.Wb.LibraryBarHeight, "no first-start line");
        Assert.Equal(0, w.Wb.LeftDockTabRects.Count, "no Library tab: the left panel is the Browser alone, as before");
        Assert.True(w.Said.Contains("Browser") && !w.Said.Contains("Library"), "the Browser's title, no Library");
        var menu = w.Wb.BuildMenu("file");
        Assert.True(menu.Any(m => m.Label == "Save As..."), "Save As is there");
        Assert.False(menu.Any(m => m.Label.Contains("Library")), string.Join(" | ", menu.Select(m => m.Label)));
        string said = "";
        w.Wb.Session.Reported += (_, m) => said = m;
        Assert.Equal(OpStatus.Cancelled, w.Wb.Session.Call("library.list"));
        Assert.True(said.Contains("no library"), said);
        Assert.Equal(OpStatus.Cancelled, w.Wb.Session.Call("wm.library_panel"));
    }
}
