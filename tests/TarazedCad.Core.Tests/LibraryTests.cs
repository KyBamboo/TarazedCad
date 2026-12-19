using System.IO.Compression;
using System.Text.Json;
using TarazedCad.Core.IO;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Testing;

/// <summary>
/// The library (stage two of item 8): one folder of designs, saving by name, the trash, version stamps, autosaves under
/// the library. Every test uses a library in a temporary folder; nothing touches the user's Documents.
/// </summary>
public static class LibraryTests
{
    private static string TempDir() => Path.Combine(Path.GetTempPath(), "tarazedcad-library-test-" + Guid.NewGuid().ToString("N"));

    /// <summary>A window's set of designs with a library in a temporary folder (the folder is made on first use).</summary>
    private static (DocumentSet Set, Library Lib, string Dir) Make()
    {
        var kernel = KernelFactory.CreateMeshKernel();
        var dir = TempDir();
        var set = new DocumentSet(new CadSession(kernel), () => new CadSession(kernel)) { Library = new Library(Path.Combine(dir, "Library")) };
        return (set, set.Library!, dir);
    }

    private static void Box(CadSession s, string length = "40 mm") =>
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = length, ["width"] = "30 mm", ["height"] = "10 mm" }), s);

    private static Dictionary<string, object?> A(params (string Key, object? Value)[] args) => args.ToDictionary(a => a.Key, a => a.Value);

    /// <summary>What a session said last (its messages go here when no window listens).</summary>
    private static Func<string> Hear(CadSession s)
    {
        string last = "";
        s.Reported += (_, m) => last = m;
        return () => last;
    }

    private sealed class Chooser : IUiHost
    {
        public string? Answer;
        public List<string> Asked { get; } = new();
        public void Report(ReportLevel level, string message) { }
        public void ShowFeatureDialog(FeatureEditSession session) { }
        public void EnterSketch(string sketchFeatureId) { }
        public void ExitSketch() { }
        public string? PickFile(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName = null) { Asked.Add(title); return Answer; }
        public void Redraw() { }
    }

    [Test]
    public static void TheDefaultLibraryIsTarazedCadLibraryInDocuments()
    {
        var root = Library.DefaultRoot();
        Assert.Equal("TarazedCad Library", Path.GetFileName(root));
        var parent = Path.GetDirectoryName(root)!;
        if (OperatingSystem.IsWindows()) Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), parent);
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Assert.True(parent == Path.Combine(home, "Documents") && Directory.Exists(parent) || parent == home, "~/Documents when there is one, else ~: " + parent);
        }
        // A library is only a place until it is used: nothing is made on disk by naming it.
        var (set, lib, dir) = Make();
        try
        {
            Assert.False(Directory.Exists(lib.Root), "not made before it is used");
            Assert.Equal(0, lib.List().Count);
            Assert.Equal("", set.LibraryFolder, "new designs go to the library's top");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public static void SavingANewDesignPutsItInTheLibraryByNameWithNoChooser()
    {
        var (set, lib, dir) = Make();
        try
        {
            int used = 0;
            set.LibraryUsed += () => used++;
            var s = set.Active.Session;
            var chooser = new Chooser();
            s.Ui = chooser;
            Box(s);
            s.Doc.Name = "Hinge Plate";
            Assert.Equal(OpStatus.Finished, s.Call("wm.save", null, invoke: true));
            Assert.Equal(0, chooser.Asked.Count, "no file chooser");
            Assert.Equal(Path.Combine(lib.Root, "Hinge Plate.apx"), s.FilePath);
            Assert.True(File.Exists(s.FilePath!));
            Assert.Equal("Hinge Plate.apx", set.Active.LibraryPath);
            Assert.False(set.Active.OutsideLibrary);
            Assert.True(used >= 1, "the window hears that the library was used (it keeps the folder then)");

            // Into the current folder; a name that is taken is numbered.
            Kernels.Ok(s.Call("library.new_folder", A(("name", "Brackets"))), s);
            Kernels.Ok(s.Call("library.folder", A(("folder", "Brackets"))), s);
            Assert.Equal("Brackets", set.LibraryFolder);
            for (int i = 0; i < 3; i++)
            {
                Assert.Equal(OpStatus.Finished, s.Call("wm.new"));
                Box(set.Active.Session);
                set.Active.Session.Doc.Name = "Hinge Plate";
                Assert.Equal(OpStatus.Finished, set.Active.Session.Call("wm.save", null, invoke: true));
            }
            Assert.Equal("Hinge Plate.apx,Hinge Plate 2.apx,Hinge Plate 3.apx",
                string.Join(",", set.Items.Skip(1).Select(d => d.LibraryPath![(d.LibraryPath!.IndexOf('/') + 1)..])));
            Assert.True(set.Items.Skip(1).All(d => d.LibraryPath!.StartsWith("Brackets/")), "all in Brackets");

            // Characters a file name cannot hold.
            Assert.Equal(OpStatus.Finished, s.Call("wm.new"));
            var odd = set.Active.Session;
            Box(odd);
            odd.Doc.Name = "a/b:c*?\"<>|d. ";
            Assert.Equal(OpStatus.Finished, odd.Call("wm.save"));
            Assert.Equal("Brackets/a_b_c______d.apx", set.Active.LibraryPath);
            Assert.Equal("CON_", Library.SafeName("CON"));
            Assert.Equal("Untitled", Library.SafeName("  ..  "));
            Assert.Equal("hidden", Library.SafeName(".hidden"));

            // A design that has a file saves to it, as before: no new file.
            int before = Directory.GetFiles(lib.FullPath("Brackets")).Length;
            Box(odd, "50 mm");
            Assert.Equal(OpStatus.Finished, odd.Call("wm.save", null, invoke: true));
            Assert.Equal(before, Directory.GetFiles(lib.FullPath("Brackets")).Length);
            Assert.Equal("Brackets/a_b_c______d.apx", set.Active.LibraryPath);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public static void SaveOutsideLibraryGoesThroughTheChooserAndSaveACopyStaysInTheLibrary()
    {
        var (set, lib, dir) = Make();
        try
        {
            var s = set.Active.Session;
            var chooser = new Chooser { Answer = Path.Combine(dir, "elsewhere", "Bracket.apx") };
            s.Ui = chooser;
            Box(s);
            Directory.CreateDirectory(Path.Combine(dir, "elsewhere"));
            Assert.Equal(OpStatus.Finished, s.Call("library.save_outside", null, invoke: true));
            Assert.Equal("Save Outside Library", chooser.Asked.Single(), "the system's chooser was asked");
            Assert.True(File.Exists(chooser.Answer));
            Assert.True(set.Active.OutsideLibrary && set.Active.LibraryPath == null, "saved outside the library");
            // Cancelled: nothing happens.
            chooser.Answer = null;
            Assert.Equal(OpStatus.Cancelled, s.Call("library.save_outside", null, invoke: true));

            // Save As in a window with a library asks for the copy's name in the window (no dialog); with nobody to
            // show the field it falls back to the chooser, as before.
            int asked = 0;
            set.CopyNameAsked += _ => asked++;
            chooser.Asked.Clear();
            Assert.Equal(OpStatus.Finished, s.Call("wm.save_as", null, invoke: true));
            Assert.Equal(1, asked);
            Assert.Equal(0, chooser.Asked.Count, "no chooser");
            // The copy: a file in the library; the tab keeps its own file.
            var keep = s.FilePath;
            var said = Hear(s);
            Kernels.Ok(s.Call("library.save_copy", A(("name", "Bracket v2"))), s);
            Assert.True(File.Exists(Path.Combine(lib.Root, "Bracket v2.apx")), said());
            Assert.Equal(keep, s.FilePath, "the tab is still its own file");
            Assert.Equal("Bracket v2", ApxArchive.Read(Path.Combine(lib.Root, "Bracket v2.apx")).Document.Name, "the copy carries its new name");
            Assert.True(s.Doc.Name != "Bracket v2", "this design's name is unchanged");
            // A design with no file: Save a Copy is its first save, under the name given.
            Assert.Equal(OpStatus.Finished, s.Call("wm.new"));
            var fresh = set.Active.Session;
            Box(fresh);
            Kernels.Ok(fresh.Call("library.save_copy", A(("name", "Spacer"))), fresh);
            Assert.Equal("Spacer.apx", set.Active.LibraryPath);
            Assert.Equal("Spacer", fresh.Doc.Name);
            Assert.False(fresh.IsDirty);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public static void AutosavesGoUnderTheLibraryAndRecoveryReadsTheOldAndNewPlaces()
    {
        var (set, lib, dir) = Make();
        var oldDir = Path.Combine(dir, "appfolder-autosave");
        try
        {
            var a = set.Active;
            set.StartAutosave(oldDir, TimeSpan.FromMinutes(2));
            Box(a.Session);
            a.Session.Doc.Name = "alpha";
            var t0 = DateTime.UtcNow;
            set.TickAutosave(t0, TimeSpan.FromMinutes(2));
            Assert.True(a.Autosave!.ArchivePath.StartsWith(oldDir), "before the library is chosen: the old place");
            var oldFile = a.Autosave.ArchivePath;
            Assert.True(File.Exists(oldFile));

            // The library is chosen: autosaves move into <library>/.autosave (hidden there).
            set.MoveAutosave(lib.EnsureAutosaveDirectory());
            Assert.Equal(Path.Combine(lib.Root, ".autosave"), Path.GetDirectoryName(a.Autosave!.ArchivePath));
            Assert.True(File.Exists(a.Autosave.ArchivePath), "an unsaved design is written in the new place at once");
            Assert.False(File.Exists(oldFile), "and its old autosave is gone");
            Assert.Equal(0, lib.List().Count, ".autosave is not listed in the library");
            Assert.Null(lib.RelativeOf(a.Autosave.ArchivePath), "an autosave is not a design of the library");

            // A crash left one design in each place (an older run's in the old place, this run's in the new).
            Assert.Equal(OpStatus.Finished, a.Session.Call("wm.new"));
            var b = set.Active; Box(b.Session); Box(b.Session, "60 mm"); b.Session.Doc.Name = "beta";
            set.TickAutosave(t0.AddMinutes(5), TimeSpan.FromMinutes(2));
            void Orphan(OpenDocument doc, string where)
            {
                Directory.CreateDirectory(where);
                var orphan = Path.Combine(where, $"autosave-999999-{doc.Serial}.apx");
                File.Copy(doc.Autosave!.ArchivePath, orphan);
                File.WriteAllText(Path.ChangeExtension(orphan, ".json"),
                    File.ReadAllText(doc.Autosave.InfoPath).Replace($"\"ProcessId\":{Environment.ProcessId}", "\"ProcessId\":999999"));
            }
            Orphan(a, oldDir);
            Orphan(b, lib.AutosaveDirectory);

            var (next, _, _) = Make();
            next.Library = lib;
            next.StartAutosave(lib.AutosaveDirectory, TimeSpan.FromMinutes(2));
            var (recovered, problems) = next.RecoverOrphans(new[] { lib.AutosaveDirectory, oldDir });
            Assert.Equal(0, problems.Count);
            Assert.Equal("beta,alpha", string.Join(",", recovered.Select(d => d.Title)), "both places are read, the library's first");
            Assert.True(next.Items.All(d => d.Unsaved && d.Recovered));
            Assert.Equal(0, Autosave.FindOrphans(oldDir).Count + Autosave.FindOrphans(lib.AutosaveDirectory).Count, "no orphan is left in either place");
            Assert.True(next.Items.All(d => d.Autosave!.ArchivePath.StartsWith(lib.AutosaveDirectory)), "they autosave in the library's folder now");
            set.ClearAutosaves(); next.ClearAutosaves();
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public static void FoldersRenameMoveTrashAndRestore()
    {
        var (set, lib, dir) = Make();
        try
        {
            var s = set.Active.Session;
            var said = Hear(s);
            Box(s); s.Doc.Name = "Hinge";
            Assert.Equal(OpStatus.Finished, s.Call("wm.save"));
            Kernels.Ok(s.Call("library.new_folder", A(("name", "Brackets"))), s);
            Kernels.Ok(s.Call("library.new_folder", A(("name", "Brackets"))), s);
            Assert.Equal("Brackets/,Brackets 2/,Hinge", string.Join(",", lib.List().Select(e => e.IsFolder ? e.Name + "/" : e.Name)), "a taken folder name is numbered");

            // Rename: a folder, and the open design (its tab follows: the next save goes to the new name).
            Kernels.Ok(s.Call("library.rename", A(("path", "Brackets 2"), ("name", "Old parts"))), s);
            Kernels.Ok(s.Call("library.rename", A(("path", "Hinge.apx"), ("name", "Door hinge"))), s);
            Assert.Equal("Door hinge.apx", set.Active.LibraryPath, "the open design follows its file");
            Assert.Equal(OpStatus.Cancelled, s.Call("library.rename", A(("path", "Brackets"), ("name", "Old parts"))));
            Assert.True(said().Contains("already in this folder"), said());

            // Move: the design into a folder, then the folder into another; the open design follows both times.
            Kernels.Ok(s.Call("library.move", A(("path", "Door hinge.apx"), ("folder", "Brackets"))), s);
            Assert.Equal("Brackets/Door hinge.apx", set.Active.LibraryPath);
            Kernels.Ok(s.Call("library.move", A(("path", "Brackets"), ("folder", "Old parts"))), s);
            Assert.Equal("Old parts/Brackets/Door hinge.apx", set.Active.LibraryPath);
            Assert.Equal(OpStatus.Cancelled, s.Call("library.move", A(("path", "Old parts"), ("folder", "Old parts/Brackets"))), "not into itself");
            Box(s, "70 mm");
            Assert.Equal(OpStatus.Finished, s.Call("wm.save"));
            Assert.True(File.Exists(lib.FullPath("Old parts/Brackets/Door hinge.apx")) && !File.Exists(lib.FullPath("Door hinge.apx")), "saved where it is now");

            // Trash: refused while the design is open (in it or in a folder that holds it); fine once closed.
            Assert.Equal(OpStatus.Cancelled, s.Call("library.trash", A(("path", "Old parts"))));
            Assert.True(said().Contains("close its tab first"), said());
            Assert.Equal(OpStatus.Finished, s.Call("wm.new"));
            set.Close(set.Items[0]);
            var t = set.Active.Session;
            Kernels.Ok(t.Call("library.trash", A(("path", "Old parts/Brackets/Door hinge.apx"))), t);
            Assert.False(File.Exists(lib.FullPath("Old parts/Brackets/Door hinge.apx")), "gone from the library");
            Assert.True(File.Exists(Path.Combine(lib.TrashDirectory, "Door hinge.apx")), "kept in .trash: nothing is deleted");
            Kernels.Ok(t.Call("library.trash", A(("path", "Old parts"))), t);
            Assert.Equal("Old parts,Door hinge.apx", string.Join(",", lib.TrashItems().Select(e => e.Name)), "the latest first");
            Assert.Equal(0, lib.List().Count(e => e.Name.StartsWith('.')), ".trash is never listed");

            // Restore: back where it came from; the folder it came from is made again when it is gone.
            Kernels.Ok(t.Call("library.restore", A(("name", "Door hinge.apx"))), t);
            Assert.True(File.Exists(lib.FullPath("Old parts/Brackets/Door hinge.apx")), "back in its folder (made again)");
            Kernels.Ok(t.Call("library.restore", A(("name", "Old parts"))), t);
            Assert.True(Directory.Exists(lib.FullPath("Old parts 2")), "a folder whose name is taken now comes back numbered");
            Assert.Equal(0, lib.TrashItems().Count);

            // A design put in the library by another program appears in the listing, and changes its signature.
            var sig = lib.Signature();
            File.Copy(lib.FullPath("Old parts/Brackets/Door hinge.apx"), lib.FullPath("From outside.apx"));
            Assert.True(lib.List().Any(e => e.Name == "From outside"), "a file added outside the program is listed");
            Assert.NotEqual(sig, lib.Signature());
            File.WriteAllText(lib.FullPath("notes.txt"), "not a design");
            Assert.False(lib.List().Any(e => e.Name.StartsWith("notes")), "only designs are listed");

            // Nothing leads out of the library.
            Assert.Throws<ArgumentException>(() => lib.FullPath("../outside.apx"));
            Assert.Equal(OpStatus.Cancelled, t.Call("library.trash", A(("path", "../x.apx"))));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public static void EverySaveStampsAVersionIdAndAHashThatReadWithoutLoadingTheDesign()
    {
        var (set, lib, dir) = Make();
        try
        {
            var s = set.Active.Session;
            Box(s); s.Doc.Name = "Bracket";
            Assert.Equal(OpStatus.Finished, s.Call("wm.save"));
            var one = lib.Read("Bracket.apx");
            Assert.True(one.Exists && one.Version is { Length: 32 } && one.Hash is { Length: 64 }, $"{one}");
            Box(s, "55 mm");
            Assert.Equal(OpStatus.Finished, s.Call("wm.save"));
            var two = lib.Read("Bracket.apx");
            Assert.True(two.Version != one.Version && two.Hash != one.Hash, "a changed design: new version, new hash");
            Assert.Equal(OpStatus.Finished, s.Call("wm.save"));
            var three = lib.Read("Bracket.apx");
            Assert.True(three.Version != two.Version, "every save is a version of its own");
            Assert.Equal(two.Hash, three.Hash, "the same content has the same hash");
            var item = lib.Item("Bracket.apx")!;
            Assert.True(item.Version == three.Version && item.Hash == three.Hash && item.SavedUtc is { } when && (DateTime.UtcNow - when).TotalMinutes < 5, $"{item}");
            Assert.Equal(new LibraryStamp(null, null, false), lib.Read("Nothing here.apx"), "a missing file: Exists is false");

            // Read without loading: the design inside is spoiled, the stamp still reads (only the manifest is opened).
            var path = lib.FullPath("Bracket.apx");
            var spoiled = lib.FullPath("Spoiled.apx");
            File.Copy(path, spoiled);
            using (var zip = ZipFile.Open(spoiled, ZipArchiveMode.Update))
            {
                zip.GetEntry("document.json")!.Delete();
                using var w = new StreamWriter(zip.CreateEntry("document.json").Open());
                w.Write("{ this is not a design");
            }
            Assert.Throws<Exception>(() => ApxArchive.Read(spoiled), "the design itself cannot be loaded");
            Assert.Equal(three.Hash, lib.Read("Spoiled.apx").Hash, "but its stamp reads");

            // Files from before the stamps: the hash is worked out from the content (the same hash), no version id.
            var old = lib.FullPath("Old.apx");
            File.Copy(path, old);
            using (var zip = ZipFile.Open(old, ZipArchiveMode.Update))
            {
                var me = zip.GetEntry("manifest.json")!;
                Dictionary<string, string> manifest;
                using (var r = new StreamReader(me.Open())) manifest = JsonSerializer.Deserialize<Dictionary<string, string>>(r.ReadToEnd())!;
                manifest.Remove("versionId"); manifest.Remove("contentHash");
                me.Delete();
                using var w = new StreamWriter(zip.CreateEntry("manifest.json").Open());
                w.Write(JsonSerializer.Serialize(manifest));
            }
            var oldStamp = lib.Read("Old.apx");
            Assert.True(oldStamp.Exists && oldStamp.Version == null && oldStamp.Hash == three.Hash, $"{oldStamp}");
            Assert.Equal(2, ApxArchive.Read(old).Document.Features.Count, "an old file still opens");

            // New files stay readable by older builds: the same format name and archive version, two more keys.
            var c = ApxArchive.Read(path);
            Assert.True(c.Manifest["format"] == "apexcad-design" && c.Manifest["archiveVersion"] == "1", "format and archive version unchanged");
            Assert.True(c.Manifest.ContainsKey("versionId") && c.Manifest.ContainsKey("contentHash"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public static void ADesignOutsideTheLibraryWorksAsBeforeAndMovesIn()
    {
        var (set, lib, dir) = Make();
        try
        {
            var s = set.Active.Session;
            var outside = Path.Combine(dir, "Desktop", "Bracket.apx");
            Box(s);
            Assert.Equal(OpStatus.Finished, s.Call("wm.save", A(("file_path", outside))));
            Assert.True(set.Active.OutsideLibrary && set.Active.LibraryPath == null);
            Box(s, "45 mm");
            Assert.Equal(OpStatus.Finished, s.Call("wm.save", null, invoke: true));
            Assert.Equal(outside, s.FilePath, "it saves to its own file, as today");

            // Opening an outside design works as today; a new design is not "outside" (it has no file).
            Assert.Equal(OpStatus.Finished, s.Call("wm.new"));
            Assert.False(set.Active.OutsideLibrary);
            set.Activate(set.Items[0]);

            Kernels.Ok(s.Call("library.new_folder", A(("name", "Parts"))), s);
            Kernels.Ok(s.Call("library.folder", A(("folder", "Parts"))), s);
            Kernels.Ok(s.Call("library.move_into"), s);
            Assert.False(File.Exists(outside), "the file was moved, not copied");
            Assert.Equal("Parts/Bracket.apx", set.Active.LibraryPath);
            Assert.False(set.Active.OutsideLibrary);
            Assert.True(ReferenceEquals(set.Active.Session, s), "the same tab, the same design");
            Assert.Equal(2, s.Doc.Features.Count);
            Box(s, "47 mm");
            Assert.Equal(OpStatus.Finished, s.Call("wm.save"));
            Assert.Equal(3, ApxArchive.Read(lib.FullPath("Parts/Bracket.apx")).Document.Features.Count, "it saves in its new place");
            Assert.Equal(OpStatus.Cancelled, s.Call("library.move_into"), "already in the library");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public static void WithoutALibraryTheCommandsAreRefusedWithTheReason()
    {
        // A script run, a test, the browser page: one design, no set, no library.
        var s = new CadSession(KernelFactory.CreateMeshKernel());
        var said = Hear(s);
        foreach (var op in new[] { "library.list", "library.new_folder", "library.trash", "library.save_copy", "library.save_outside", "library.move_into", "library.reveal", "wm.library_root" })
        {
            Assert.Equal(OpStatus.Cancelled, s.Call(op), op);
            Assert.True(said().Contains("no library"), op + ": " + said());
        }
        // Save with no file asks for one there, as it always did.
        Assert.Equal(OpStatus.Cancelled, s.Call("wm.save"));
        Assert.True(said().Contains("Choose a file name"), said());
        // A window's set with no library given behaves as stage one did.
        var kernel = KernelFactory.CreateMeshKernel();
        var set = new DocumentSet(new CadSession(kernel), () => new CadSession(kernel));
        Assert.Equal(OpStatus.Cancelled, set.Active.Session.Call("library.list"));
        Assert.Null(set.Active.LibraryPath);
        Assert.False(set.Active.OutsideLibrary);
    }
}
