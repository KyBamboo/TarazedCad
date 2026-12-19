using TarazedCad.Core.Data;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Testing;

/// <summary>
/// Several designs open in one window (DocumentSet): each tab is a session of its own, and the set holds the rules
/// for opening, switching and closing. No window is needed for any of this.
/// </summary>
public static class DocumentSetTests
{
    private static (DocumentSet Set, List<CadSession> Made) Make()
    {
        var kernel = KernelFactory.CreateMeshKernel();
        var made = new List<CadSession>();
        var first = new CadSession(kernel);
        made.Add(first);
        var set = new DocumentSet(first, () => { var s = new CadSession(kernel); made.Add(s); return s; });
        return (set, made);
    }

    private static void Box(CadSession s, string length = "40 mm") =>
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = length, ["width"] = "30 mm", ["height"] = "10 mm" }), s);

    private static void Cylinder(CadSession s) =>
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "10 mm", ["height"] = "30 mm" }), s);

    private static string TempDir() => Path.Combine(Path.GetTempPath(), "tarazedcad-tabs-test-" + Guid.NewGuid().ToString("N"));

    [Test]
    public static void TwoTabsKeepTheirOwnTimelineSelectionAndUndo()
    {
        var (set, _) = Make();
        var a = set.Active;
        Box(a.Session);
        Assert.Equal(OpStatus.Finished, a.Session.Call("wm.new"));
        Assert.Equal(2, set.Items.Count, "New Design is a new tab");
        var b = set.Active;
        Assert.True(!ReferenceEquals(a, b) && ReferenceEquals(b, set.Items[1]), "the new tab is in front, at the end of the row");
        Cylinder(b.Session); Cylinder(b.Session);
        Assert.Equal(1, a.Session.Doc.Features.Count, "the first design was not touched");
        Assert.Equal(2, b.Session.Doc.Features.Count);

        // Selection: each design has its own.
        var body = a.Session.State.Bodies[0];
        a.Session.Selection.Set(new SelItem(SelKind.Body, body.Key));
        Assert.Equal(1, a.Session.Selection.Items.Count);
        Assert.Equal(0, b.Session.Selection.Items.Count, "selecting in one tab selects nothing in the other");

        // Undo: each design has its own steps.
        Assert.Equal(OpStatus.Finished, b.Session.Call("ed.undo"));
        Assert.Equal(1, b.Session.Doc.Features.Count);
        Assert.Equal(1, a.Session.Doc.Features.Count, "undo in one tab leaves the other alone");
        Assert.True(a.Session.CanUndo && !a.Session.CanRedo && b.Session.CanRedo, "and the stacks are separate");

        // The timeline marker is the design's: rolled back in one, not in the other.
        Kernels.Ok(b.Session.Call("ed.redo"), b.Session);
        Kernels.Ok(b.Session.Call("timeline.move_marker", new Dictionary<string, object?> { ["position"] = 1 }), b.Session);
        set.Activate(a);
        set.Activate(b);
        Assert.Equal(1, b.Session.Doc.ActiveCount, "the marker is where it was left");
        Assert.Equal(1, a.Session.Doc.ActiveCount);
        Assert.True(ReferenceEquals(set.Of(a.Session), a) && ReferenceEquals(set.Of(b.Session), b));
    }

    [Test]
    public static void OpeningUsesAnUntouchedNewDesignElseANewTabAndAFileOpenTwiceIsOneTab()
    {
        var dir = TempDir();
        Directory.CreateDirectory(dir);
        try
        {
            string one = Path.Combine(dir, "one.apx"), two = Path.Combine(dir, "two.apx");
            using (var w = new CadSession(KernelFactory.CreateMeshKernel())) { Box(w); w.Save(one); }
            using (var w = new CadSession(KernelFactory.CreateMeshKernel())) { Box(w); Cylinder(w); w.Save(two); }

            var (set, _) = Make();
            var first = set.Active;
            Assert.True(first.Session.IsPristine, "the window starts with a new design nobody has touched");
            Kernels.Ok(first.Session.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = one }), first.Session);
            Assert.Equal(1, set.Items.Count, "the untouched new design's tab was used");
            Assert.Equal("one", set.Active.Title);
            Assert.True(!set.Active.Unsaved && !set.Active.Session.IsPristine);

            Kernels.Ok(first.Session.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = two }), first.Session);
            Assert.Equal(2, set.Items.Count, "the next file opens in a new tab");
            Assert.Equal("two", set.Active.Title, "and comes to the front");
            Assert.Equal(1, first.Session.Doc.Features.Count, "the design that was in front is whole");
            Assert.Equal(2, set.Active.Session.Doc.Features.Count);

            // The same file again, asked from either tab: its tab comes to the front, no third tab.
            Kernels.Ok(set.Active.Session.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = one }), set.Active.Session);
            Assert.Equal(2, set.Items.Count, "a file that is open is not opened twice");
            Assert.True(ReferenceEquals(set.Active, first), "its tab came to the front");
            Kernels.Ok(first.Session.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = Path.Combine(dir, ".", "two.apx") }), first.Session);
            Assert.Equal("two", set.Active.Title, "the path is compared in full, however it was written");
            Assert.Equal(2, set.Items.Count);

            // A file that cannot be read leaves no empty tab behind and the tab in front stays.
            string bad = Path.Combine(dir, "bad.apx");
            File.WriteAllText(bad, "this is not a design");
            var front = set.Active;
            bool threw = false;
            OpStatus status = OpStatus.Finished;
            try { status = front.Session.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = bad }); }
            catch (Exception) { threw = true; }
            Assert.True(threw || status == OpStatus.Cancelled, "the bad file is refused");
            Assert.Equal(2, set.Items.Count, "no stray tab");
            Assert.True(ReferenceEquals(set.Active, front), "the tab in front did not change");

            // A touched design that was never saved is not replaced either.
            Assert.Equal(OpStatus.Finished, front.Session.Call("wm.tab_new"));
            Box(set.Active.Session);
            Kernels.Ok(set.Active.Session.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = one }), set.Active.Session);
            Assert.Equal(3, set.Items.Count);
            Assert.Equal(1, set.Items[2].Session.Doc.Features.Count, "the unsaved design is still there");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public static void ASampleOpensInItsOwnTab()
    {
        if (SampleLibrary.Directory == null) return;
        var kernel = KernelFactory.Create(KernelChoice.TarazedOnly, out _);
        var first = new CadSession(kernel);
        var set = new DocumentSet(first, () => new CadSession(kernel));
        Box(first);
        Kernels.Ok(first.Call("wm.open_sample", new Dictionary<string, object?> { ["name"] = "fillets" }), first);
        Assert.Equal(2, set.Items.Count, "the sample was built in a tab of its own");
        Assert.Equal("fillets", set.Active.Title);
        Assert.Equal(6, set.Active.Session.Doc.Features.Count);
        Assert.Equal(1, first.Doc.Features.Count, "the design that was in front is whole");
        foreach (var d in set.Items) d.Session.Dispose();
    }

    [Test]
    public static void ClosingAnUnsavedTabAsksInTheTabAndEachAnswerDoesItsThing()
    {
        var dir = TempDir();
        Directory.CreateDirectory(dir);
        try
        {
            var (set, _) = Make();
            var a = set.Active;
            Box(a.Session);
            var b = set.NewTab();
            Box(b.Session);
            var c = set.NewTab();
            Box(c.Session);
            var d = set.NewTab(); // untouched

            // A tab with nothing unsaved closes at once.
            Assert.True(set.Close(d) && set.Items.Count == 3 && set.Asking == null, "nothing to ask");
            Assert.True(ReferenceEquals(set.Active, c), "the neighbour took its place");

            // Unsaved: it asks, in its own tab, and nothing is closed.
            Assert.Equal(OpStatus.Finished, c.Session.Call("wm.tab_close", new Dictionary<string, object?> { ["index"] = 1 }));
            Assert.True(ReferenceEquals(set.Asking, a) && ReferenceEquals(set.Active, a) && set.Items.Count == 3, "the tab asks and is in front");
            // Keep: still there, no longer asking.
            Assert.True(!set.Answer(a, CloseAnswer.Keep) && set.Asking == null && set.Items.Contains(a), "Keep keeps");
            Assert.Equal(1, a.Session.Doc.Features.Count);
            // Going to another tab while one asks also means keep.
            set.Close(a);
            set.Activate(b);
            Assert.True(set.Asking == null && set.Items.Contains(a), "leaving the question is not an answer to close");

            // Save that could not be done (no file name given): the tab stays, unsaved.
            set.Close(a);
            Assert.True(!set.Answer(a, CloseAnswer.Save, _ => false) && set.Items.Contains(a) && a.Unsaved, "a Save that was backed out of closes nothing");
            // Save: saved, then closed.
            set.Close(a);
            string file = Path.Combine(dir, "a.apx");
            Assert.True(set.Answer(a, CloseAnswer.Save, doc => { doc.Session.Save(file); return true; }), "Save saves and closes");
            Assert.True(File.Exists(file) && !set.Items.Contains(a) && set.Items.Count == 2);

            // Discard: closed, nothing written.
            set.Close(b);
            Assert.True(set.Answer(b, CloseAnswer.Discard) && !set.Items.Contains(b) && set.Items.Count == 1, "Discard closes");
            // By script: the answer goes with the command.
            Assert.Equal(OpStatus.Finished, c.Session.Call("wm.tab_close", new Dictionary<string, object?> { ["unsaved"] = "discard" }));
            // The window always has a design: the last tab closed leaves a new, empty one.
            Assert.Equal(1, set.Items.Count);
            Assert.True(!set.Items.Contains(c) && set.Active.Session.IsPristine, "a fresh design is left");
            Assert.Equal(OpStatus.Cancelled, set.Active.Session.Call("wm.tab_close", new Dictionary<string, object?> { ["unsaved"] = "maybe" }));
            set.DisposeClosed();
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public static void ACommandRunningAgainstATabThatIsThenClosedDoesNotCrash()
    {
        var (set, _) = Make();
        var a = set.Active;
        Box(a.Session);
        var b = set.NewTab(activate: false);
        // The command is started in A and closes A itself: the call must finish against A's own session.
        Assert.Equal(OpStatus.Finished, a.Session.Call("wm.tab_close", new Dictionary<string, object?> { ["unsaved"] = "discard" }));
        Assert.True(!set.Items.Contains(a) && ReferenceEquals(set.Active, b));
        // Until the host says it is a quiet moment the session is whole: a command still unwinding can use it.
        Assert.Equal(1, a.Session.Doc.Features.Count);
        Cylinder(a.Session);
        Assert.Equal(2, a.Session.State.Bodies.Count, "the closed session still answers");
        Assert.True(a.Session.Documents == null, "and no longer belongs to the window");
        // Its commands for tabs now say why not, instead of acting on a window it has left.
        Assert.Equal(OpStatus.Cancelled, a.Session.Call("wm.tab_next"));
        set.DisposeClosed();
        Assert.Equal(1, set.Items.Count);
    }

    [Test]
    public static void TabCommandsSwitchSelectMoveAndListAndASingleDesignRefusesThem()
    {
        var (set, _) = Make();
        var a = set.Active;
        a.Session.Doc.Name = "alpha";
        var b = set.NewTab(); b.Session.Doc.Name = "beta";
        var c = set.NewTab(); c.Session.Doc.Name = "gamma";
        Assert.Equal(OpStatus.Finished, c.Session.Call("wm.tab_next"));
        Assert.True(ReferenceEquals(set.Active, a), "next goes round at the end");
        Assert.Equal(OpStatus.Finished, a.Session.Call("wm.tab_prev"));
        Assert.True(ReferenceEquals(set.Active, c), "and previous at the start");
        Assert.Equal(OpStatus.Finished, c.Session.Call("wm.tab_select", new Dictionary<string, object?> { ["index"] = 2 }));
        Assert.True(ReferenceEquals(set.Active, b));
        Assert.Equal(OpStatus.Finished, b.Session.Call("wm.tab_select", new Dictionary<string, object?> { ["name"] = "Gamma" }));
        Assert.True(ReferenceEquals(set.Active, c), "by name");
        Assert.Equal(OpStatus.Cancelled, c.Session.Call("wm.tab_select", new Dictionary<string, object?> { ["index"] = 9 }));
        Assert.Equal(OpStatus.Cancelled, c.Session.Call("wm.tab_select", new Dictionary<string, object?> { ["name"] = "delta" }));
        // Moving a tab changes the order, not which one is in front.
        Assert.Equal(OpStatus.Finished, c.Session.Call("wm.tab_move", new Dictionary<string, object?> { ["from"] = 3, ["to"] = 1 }));
        Assert.Equal("gamma,alpha,beta", string.Join(",", set.Items.Select(d => d.Title)));
        Assert.True(ReferenceEquals(set.Active, c));
        var said = new List<string>();
        c.Session.Reported += (_, text) => said.Add(text);
        Assert.Equal(OpStatus.Finished, c.Session.Call("wm.tab_list"));
        Assert.True(said.Any(l => l.Contains("1 gamma") && l.Contains("[front]") && l.Contains("3 beta")), "the list: " + string.Join(" | ", said));

        // A session that is nobody's tab (a script run, the browser page): the commands say why not and do nothing.
        using var alone = new CadSession(KernelFactory.CreateMeshKernel());
        var why = new List<string>();
        alone.Reported += (_, text) => why.Add(text);
        foreach (var op in new[] { "wm.tab_new", "wm.tab_close", "wm.tab_next", "wm.tab_prev", "wm.tab_select", "wm.tab_move", "wm.tab_list" })
            Assert.Equal(OpStatus.Cancelled, alone.Call(op), op);
        Assert.True(why.Count == 7 && why.All(l => l.Contains("one design")), "each says why: " + string.Join(" | ", why.Distinct()));
        // And New there is what it always was: the design is replaced.
        Box(alone);
        Assert.Equal(OpStatus.Finished, alone.Call("wm.new"));
        Assert.Equal(0, alone.Doc.Features.Count);
    }

    [Test]
    public static void EveryTabAutosavesToItsOwnSlotAndTwoComeBackAfterACrash()
    {
        var dir = TempDir();
        try
        {
            var (set, _) = Make();
            var a = set.Active;
            set.StartAutosave(dir, TimeSpan.FromMinutes(2));
            var b = set.NewTab();
            var c = set.NewTab(); // stays untouched
            Assert.True(a.Autosave != null && b.Autosave != null && c.Autosave != null, "tabs opened later autosave too");
            Assert.True(a.Autosave!.ArchivePath != b.Autosave!.ArchivePath, "each has a file of its own");
            a.Session.Doc.Name = "alpha"; Box(a.Session);
            b.Session.Doc.Name = "beta"; Box(b.Session); Cylinder(b.Session);
            var t0 = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
            set.TickAutosave(t0, TimeSpan.FromMinutes(2));
            Assert.True(File.Exists(a.Autosave.ArchivePath) && File.Exists(b.Autosave.ArchivePath), "both unsaved designs are written");
            Assert.True(!File.Exists(c.Autosave!.ArchivePath), "the untouched one is not");
            // A change in one tab rewrites that tab's file only.
            var stampB = File.GetLastWriteTimeUtc(b.Autosave.ArchivePath);
            Cylinder(a.Session);
            Thread.Sleep(30);
            set.TickAutosave(t0.AddMinutes(3), TimeSpan.FromMinutes(2));
            Assert.Equal(stampB, File.GetLastWriteTimeUtc(b.Autosave.ArchivePath), "the other tab's autosave was left alone");
            Assert.Equal(0, Autosave.FindOrphans(dir).Count, "this run is alive");

            // Pretend the run died: the same files under a process id that is not running.
            foreach (var doc in new[] { a, b })
            {
                var orphan = Path.Combine(dir, $"autosave-999999-{doc.Serial}.apx");
                File.Copy(doc.Autosave!.ArchivePath, orphan);
                File.WriteAllText(Path.ChangeExtension(orphan, ".json"),
                    File.ReadAllText(doc.Autosave.InfoPath).Replace($"\"ProcessId\":{Environment.ProcessId}", "\"ProcessId\":999999"));
            }
            Assert.Equal(2, Autosave.FindOrphans(dir).Count);

            // The next start: a window with one untouched design.
            var (next, _) = Make();
            next.StartAutosave(dir, TimeSpan.FromMinutes(2));
            var (recovered, problems) = next.RecoverOrphans(dir);
            Assert.Equal(0, problems.Count);
            Assert.Equal(2, recovered.Count, "every unsaved design comes back");
            Assert.Equal(2, next.Items.Count, "each in its own tab (the untouched first tab was used for one)");
            Assert.Equal("alpha,beta", string.Join(",", next.Items.Select(d => d.Title)), "in the order their tabs stood");
            Assert.True(ReferenceEquals(next.Active, next.Items[1]), "the last one in front");
            Assert.True(next.Items.All(d => d.Unsaved && d.Recovered), "marked unsaved");
            Assert.Equal(2, next.Items.First(d => d.Title == "beta").Session.Doc.Features.Count);
            Assert.Equal(2, next.Items.First(d => d.Title == "alpha").Session.Doc.Features.Count, "with the last autosaved change");
            Assert.Equal(0, Autosave.FindOrphans(dir).Count, "the crashed run's files are gone");
            Assert.True(next.Items.All(d => File.Exists(d.Autosave!.ArchivePath)), "and each is already in this run's own slot");

            // Dropping a recovered design does not delete it outright: it is set aside.
            var beta = next.Items.First(d => d.Title == "beta");
            next.Close(beta, discard: true);
            Assert.True(Directory.Exists(Path.Combine(dir, "declined")) && Directory.GetFiles(Path.Combine(dir, "declined"), "beta*.apx").Length == 1, "set aside in declined");
            // Saving one makes it an ordinary design again and removes its autosave.
            var alpha = next.Items.First(d => d.Title == "alpha");
            string file = Path.Combine(dir, "alpha.apx");
            alpha.Session.Save(file);
            next.TickAutosave(t0.AddMinutes(9), TimeSpan.FromMinutes(2));
            Assert.True(!alpha.Recovered && !File.Exists(alpha.Autosave!.ArchivePath), "saved: no autosave left");
            // A normal exit clears every slot.
            set.ClearAutosaves();
            Assert.True(!File.Exists(a.Autosave.ArchivePath) && !File.Exists(b.Autosave.ArchivePath));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public static void ClosingTheWindowWithUnsavedTabsAsksOnceAndNeverWithNothingUnsaved()
    {
        var dir = TempDir();
        Directory.CreateDirectory(dir);
        try
        {
            var (clean, _) = Make();
            clean.NewTab();
            Assert.True(clean.RequestQuit() && !clean.QuitAsking, "nothing unsaved: the window closes");

            var (set, _) = Make();
            var a = set.Active; a.Session.Doc.Name = "alpha"; Box(a.Session);
            var b = set.NewTab(); b.Session.Doc.Name = "beta"; Box(b.Session);
            set.NewTab();
            Assert.True(!set.RequestQuit() && set.QuitAsking, "unsaved designs: it asks and stays");
            Assert.Equal("alpha,beta", string.Join(",", set.UnsavedItems.Select(d => d.Title)));
            Assert.True(!set.AnswerQuit(CloseAnswer.Keep) && !set.QuitAsking && !set.QuitAgreed, "Keep working stays");
            // Save all, one of them backed out of: stays, and the one that was saved is saved.
            set.RequestQuit();
            Assert.True(!set.AnswerQuit(CloseAnswer.Save, doc =>
            {
                if (doc.Title == "beta") return false;
                doc.Session.Save(Path.Combine(dir, doc.Title + ".apx"));
                return true;
            }) && !set.QuitAgreed, "a save that was backed out of keeps the window");
            Assert.True(!a.Unsaved && b.Unsaved && ReferenceEquals(set.Active, b), "the design still unsaved is in front");
            // Save all, all saved: the window may close.
            set.RequestQuit();
            Assert.True(set.AnswerQuit(CloseAnswer.Save, doc => { doc.Session.Save(Path.Combine(dir, doc.Title + ".apx")); return true; }) && set.QuitAgreed);
            Assert.True(set.RequestQuit(), "and closing again does not ask again");

            var (other, _) = Make();
            Box(other.Active.Session);
            Assert.True(!other.RequestQuit());
            Assert.True(other.AnswerQuit(CloseAnswer.Discard) && other.RequestQuit(), "Quit without saving leaves");
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>
    /// No leak when tabs close: a sample is opened in a new tab and the tab closed, thirty times; the managed memory
    /// in use afterwards is near what it was after the first round (which pays for everything loaded once).
    /// </summary>
    [Test]
    public static void ThirtyTabsOpenedAndClosedLeaveMemoryWhereItWas()
    {
        if (SampleLibrary.Directory == null) return;
        var kernel = KernelFactory.Create(KernelChoice.TarazedOnly, out _);
        var first = new CadSession(kernel);
        var set = new DocumentSet(first, () => new CadSession(kernel));
        Box(first);
        void Round()
        {
            Kernels.Ok(first.Call("wm.open_sample", new Dictionary<string, object?> { ["name"] = "bracket" }), first);
            Assert.Equal(2, set.Items.Count);
            Assert.True(set.Close(set.Active, discard: true));
            set.DisposeClosed();
        }
        static long Used()
        {
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            return GC.GetTotalMemory(forceFullCollection: true);
        }
        Round(); Round();
        long before = Used();
        for (int i = 0; i < 30; i++) Round();
        long after = Used();
        double grewMb = (after - before) / 1048576.0;
        Console.WriteLine($"    30 tabs opened and closed: managed memory {before / 1048576.0:F1} MB -> {after / 1048576.0:F1} MB ({grewMb:+0.0;-0.0} MB)");
        Assert.True(grewMb < 3, $"memory grew by {grewMb:F1} MB over 30 open/close rounds");
        Assert.Equal(1, set.Items.Count);
        first.Dispose();
    }
}
