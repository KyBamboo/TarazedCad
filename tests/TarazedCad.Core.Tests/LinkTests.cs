using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Linked models (stage three of item 8): another design's bodies as a local copy that builds alone, marked when the
/// source is saved again or gone; update, break, loops, the unsaved-source rule, read-only bodies, the page. Every
/// test uses a library in a temporary folder.
/// </summary>
public static class LinkTests
{
    private static Dictionary<string, object?> A(params (string Key, object? Value)[] args) => args.ToDictionary(a => a.Key, a => a.Value);

    /// <summary>A window's set of designs on <paramref name="kernel"/> with a library in a temporary folder.</summary>
    private static (DocumentSet Set, Library Lib, string Dir) Make(IGeometryKernel kernel)
    {
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad-link-test-" + Guid.NewGuid().ToString("N"));
        var set = new DocumentSet(new CadSession(kernel), () => new CadSession(kernel)) { Library = new Library(Path.Combine(dir, "Library")) };
        set.Library!.Ensure();
        return (set, set.Library!, dir);
    }

    /// <summary>Each kernel in turn, with its own temporary library (removed afterwards).</summary>
    private static void ForEachKernel(Action<DocumentSet, Library, string> test)
    {
        foreach (var (name, create) in Kernels.All())
        {
            var (set, lib, dir) = Make(create());
            try { test(set, lib, name); }
            catch (Exception e) when (e is not SkipException) { throw new AssertionException($"[{name} kernel] {e.Message}\n{e.StackTrace}"); }
            finally { foreach (var d in set.Items.ToList()) d.Session.Dispose(); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }
    }

    /// <summary>The mesh kernel only (the rules, not the geometry).</summary>
    private static void WithMesh(Action<DocumentSet, Library> test)
    {
        var (set, lib, dir) = Make(KernelFactory.CreateMeshKernel());
        try { test(set, lib); }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    /// <summary>"Bracket": a 40 x 30 x 10 block with a 20 x 10 x 10 block on it, saved as parts/Bracket.apx.</summary>
    private static CadSession Bracket(DocumentSet set, Library lib, string path = "parts/Bracket.apx", string name = "Bracket")
    {
        var s = set.NewTab().Session;
        s.Doc.Name = name;
        Kernels.Block(s, 40, 30, "10 mm");
        s.Save(lib.FullPath(path));
        return s;
    }

    private static CadSession Shelf(DocumentSet set, Library lib, string path = "Shelf.apx")
    {
        var s = set.NewTab().Session;
        s.Doc.Name = Path.GetFileNameWithoutExtension(path);
        s.Save(lib.FullPath(path));
        return s;
    }

    private static Func<List<string>> Hear(CadSession s)
    {
        var said = new List<string>();
        s.Reported += (_, m) => said.Add(m);
        return () => said;
    }

    private static LinkedModelFeature Link(CadSession s, string path = "parts/Bracket", string at = "")
    {
        Kernels.Ok(s.Call("insert.linked_model", A(("path", path), ("at", at))), s);
        return s.Doc.Features.OfType<LinkedModelFeature>().Last();
    }

    private static Vec3d WorldMin(CadSession s, EvalBody b)
    {
        var box = s.Kernel.Bounds(b.Shape!).Transformed(EvalContext.ComponentToWorld(s.Doc, s.State, b.ComponentId));
        return box.Min;
    }

    [Test]
    public static void ALinkBuildsFromItsLocalCopyAloneEvenWhenTheSourceIsGone()
    {
        ForEachKernel((set, lib, kernel) =>
        {
            var bracket = Bracket(set, lib);
            var want = Kernels.Volume(bracket);
            var shelf = Shelf(set, lib);
            var link = Link(shelf, at: "100, 0, 5");
            Assert.Equal(FeatureHealth.Ok, link.Health, link.HealthMessage);
            Assert.RelNear(want, Kernels.Volume(shelf), 1e-6, "the copy holds the bracket's volume");
            Assert.Equal("parts/Bracket.apx", link.SourcePath);
            Assert.Equal(LinkState.Current, link.State);
            var top = shelf.Doc.FindComponent(link.TopComponentId)!;
            Assert.Equal("Bracket", top.Name, "one component named after the source");
            var body = shelf.State.Bodies.Single(b => b.CreatedBy == link.Id);
            var min = WorldMin(shelf, body);
            Assert.Near(100, min.X, 1e-6, "placed at the drop point (x)"); Assert.Near(5, min.Z, 1e-6, "placed at the drop point (z)");
            shelf.Save();
            // The source goes away: the design opened again builds from the copy, the same volume, not an error.
            File.Delete(lib.FullPath("parts/Bracket.apx"));
            using var again = new CadSession(shelf.Kernel);
            again.Open(lib.FullPath("Shelf.apx"));
            var l2 = again.Doc.Features.OfType<LinkedModelFeature>().Single();
            Assert.Equal(FeatureHealth.Ok, l2.Health, l2.HealthMessage);
            Assert.RelNear(want, Kernels.Volume(again), 1e-6, "builds from the copy alone");
            Assert.Equal(LinkState.Missing, l2.State, "the source is not there");
        });
    }

    [Test]
    public static void ASheetMetalPartIsLinkedWithoutItsFlatPattern()
    {
        var (set, lib, dir) = Make(Kernels.All().Last().Create());
        try
        {
            // The bracket sample: the folded part and, beside it, its flat pattern.
            var bracket = set.NewTab().Session;
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "samples", "bracket.apxs"))) d = d.Parent;
            string old = Directory.GetCurrentDirectory();
            Directory.SetCurrentDirectory(dir);
            try { new TarazedCad.Core.Scripting.ConsoleInterpreter(bracket).ExecuteScript(File.ReadAllText(Path.Combine(d!.FullName, "samples", "bracket.apxs"))); }
            finally { Directory.SetCurrentDirectory(old); }
            var flatKey = bracket.State.FlatPatterns.Values.Single().FlatBodyKey;
            Assert.Equal(2, bracket.State.Bodies.Count, "part and flat pattern");
            var part = bracket.State.Bodies.Single(b => b.Key != flatKey);
            var want = bracket.Kernel.MassProperties(part.Shape!).Volume;
            bracket.Save(lib.FullPath("parts/Bracket.apx"));
            var shelf = Shelf(set, lib);
            var said = Hear(shelf);
            var link = Link(shelf);
            Assert.Equal(1, shelf.State.Bodies.Count(b => b.CreatedBy == link.Id), "the folded part only");
            Assert.RelNear(want, Kernels.Volume(shelf), 1e-6, "the folded part's volume");
            Assert.Equal(1, link.LeftOutFlats);
            Assert.True(said().Any(m => m.Contains("1 flat pattern left out")), string.Join(" | ", said()));
            Assert.True(link.DialogNote!.Contains("1 flat pattern left out"), link.DialogNote);
        }
        finally { foreach (var x in set.Items.ToList()) x.Session.Dispose(); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public static void TheStampSaysSameNewerOrMissing()
    {
        WithMesh((set, lib) =>
        {
            var bracket = Bracket(set, lib);
            var shelf = Shelf(set, lib);
            var heard = Hear(shelf);
            var link = Link(shelf);
            Assert.Equal(LinkState.Current, link.State);
            // Saved again without a change: the same content, no new version.
            bracket.Save();
            Assert.Equal(LinkState.Current, link.State, "same content hash = nothing");
            // Changed and saved: the other tab's save marks the link at once (DocumentSet listens to every save).
            Kernels.Ok(bracket.Call("feature.box", A(("length", "5 mm"), ("width", "5 mm"), ("height", "5 mm"))), bracket);
            bracket.Save();
            Assert.Equal(LinkState.UpdateAvailable, link.State, "a newer save");
            Assert.True(link.StateTip!.StartsWith("Bracket was saved again"), link.StateTip);
            // Trashed: missing (a warning, not an error), the copy still builds.
            var trashed = lib.Trash("parts/Bracket.apx");
            set.RefreshLinks();
            Assert.Equal(LinkState.Missing, link.State, "trashed = not in the library");
            Assert.Equal("Bracket is not in the library any more: the local copy is used", link.StateTip);
            shelf.Recompute();
            Assert.Equal(FeatureHealth.Ok, link.Health);
            // Restored: back where it was, the warning goes.
            lib.Restore(trashed);
            set.RefreshLinks();
            Assert.Equal(LinkState.UpdateAvailable, link.State, "restored (still the newer save)");
            // One status line when the design is opened, never a dialog.
            shelf.Save();
            heard().Clear();
            shelf.Open(lib.FullPath("Shelf.apx"));
            var l2 = shelf.Doc.Features.OfType<LinkedModelFeature>().Single();
            Assert.Equal(LinkState.UpdateAvailable, l2.State);
            Assert.Equal(1, heard().Count(m => m.Contains("Bracket has a newer version")), string.Join(" | ", heard()));
            set.RefreshLinks();
            Assert.Equal(1, heard().Count(m => m.Contains("newer version")), "once per open");
        });
    }

    [Test]
    public static void UpdateReplacesTheCopyKeepsThePlacementAndUndoes()
    {
        ForEachKernel((set, lib, kernel) =>
        {
            var bracket = Bracket(set, lib);
            var shelf = Shelf(set, lib);
            var link = Link(shelf, at: "0, 50, 0");
            var before = Kernels.Volume(shelf);
            // The user moves the linked model afterwards (its component).
            var top = shelf.Doc.FindComponent(link.TopComponentId)!;
            top.Transform = Mat4d.Translate(10, 50, 0);
            shelf.Recompute();
            Kernels.Ok(bracket.Call("feature.box", A(("length", "5 mm"), ("width", "5 mm"), ("height", "5 mm"))), bracket);
            bracket.Save();
            var want = Kernels.Volume(bracket);
            Assert.Equal(LinkState.UpdateAvailable, link.State);
            var oldCopy = link.AttachmentId;
            Kernels.Ok(shelf.Call("link.update", A(("feature", link.Id))), shelf);
            link = shelf.Doc.Features.OfType<LinkedModelFeature>().Single();
            Assert.Equal(LinkState.Current, link.State);
            Assert.NotEqual(oldCopy, link.AttachmentId);
            Assert.RelNear(want, Kernels.Volume(shelf), 1e-6, "the new copy");
            top = shelf.Doc.FindComponent(link.TopComponentId)!;
            Assert.True(top.Transform.ApproxEquals(Mat4d.Translate(10, 50, 0), 1e-12), "the placement stays");
            // Nothing new: up to date, no undo step.
            Assert.Equal(OpStatus.Cancelled, shelf.Call("link.update", A(("feature", link.Id))));
            Kernels.Ok(shelf.Call("ed.undo"), shelf);
            link = shelf.Doc.Features.OfType<LinkedModelFeature>().Single();
            Assert.Equal(oldCopy, link.AttachmentId, "undo returns the old copy");
            Assert.RelNear(before, Kernels.Volume(shelf), 1e-6, "and its volume");
        });
    }

    [Test]
    public static void BreakLinkMakesOrdinaryBodiesAndUndoes()
    {
        WithMesh((set, lib) =>
        {
            Bracket(set, lib);
            var shelf = Shelf(set, lib);
            var link = Link(shelf);
            var key = shelf.State.Bodies.Single(b => b.CreatedBy == link.Id).Key;
            var v = Kernels.Volume(shelf);
            Kernels.Ok(shelf.Call("link.break", A(("feature", link.Id))), shelf);
            var plain = shelf.Doc.FindFeature(link.Id);
            Assert.True(plain is ImportFeature, "an ordinary inserted copy now");
            Assert.Equal(key, shelf.State.Bodies.Single().Key, "same body key");
            Assert.RelNear(v, Kernels.Volume(shelf), 1e-9);
            Kernels.Ok(shelf.Call("ed.undo"), shelf);
            Assert.True(shelf.Doc.FindFeature(link.Id) is LinkedModelFeature, "undo brings the link back");
            Kernels.Ok(shelf.Call("ed.redo"), shelf);
            Assert.True(shelf.Doc.FindFeature(link.Id) is ImportFeature, "redo breaks it again");
            // Now it may be cut: chosen under Bodies, as an inserted part is (the author's ruling of 21 Dec 2026: "Step/STL
            // parts I insert are changed only when picked, like linked models already are").
            Kernels.Ok(shelf.Call("sketch.create", new { Plane = "XY" }), shelf);
            Kernels.Ok(shelf.Call("sketch.rectangle", new { X1 = 5.0, Y1 = 5.0, X2 = 15.0, Y2 = 15.0 }), shelf);
            var sk = shelf.ActiveSketchId!;
            Kernels.Ok(shelf.Call("sketch.finish"), shelf);
            var copy = shelf.State.Bodies.Where(b => b.Shape != null && b.CreatedBy == link.Id).Select(b => b.Key).ToList();
            Assert.True(copy.Count > 0, "the copy's bodies");
            Kernels.Ok(shelf.Call("select.item", new { Kind = "Profile", Key = sk, Index = 0 }), shelf);
            Kernels.Ok(shelf.Call("feature.extrude", A(("distance", "10 mm"), ("operation", "Cut"))), shelf);
            var cut = (ExtrudeFeature)shelf.Doc.Features.Last();
            Assert.True(cut.Health == FeatureHealth.Warning && cut.HealthMessage!.Contains("chosen under Bodies"), "not chosen, the copy is left alone: " + cut.HealthMessage);
            Assert.RelNear(v, Kernels.Volume(shelf), 1e-9, "left alone");
            cut.TargetBodies = copy;
            shelf.Recompute();
            Assert.Equal(FeatureHealth.Ok, cut.Health, cut.HealthMessage);
            Assert.True(Kernels.Volume(shelf) < v - 1, "cut");
        });
    }

    [Test]
    public static void ALinkedBodyRefusesACutButAPassingCutLeavesItAlone()
    {
        WithMesh((set, lib) =>
        {
            Bracket(set, lib);
            var shelf = Shelf(set, lib);
            Kernels.Block(shelf, 40, 30, "10 mm");               // own body under the link
            var link = Link(shelf, at: "0, 0, 0");               // the same block, linked, in the same place
            var v = Kernels.Volume(shelf);
            Kernels.Ok(shelf.Call("sketch.create", new { Plane = "XY" }), shelf);
            Kernels.Ok(shelf.Call("sketch.rectangle", new { X1 = 5.0, Y1 = 5.0, X2 = 15.0, Y2 = 15.0 }), shelf);
            var sk = shelf.ActiveSketchId!;
            Kernels.Ok(shelf.Call("sketch.finish"), shelf);
            Kernels.Ok(shelf.Call("select.item", new { Kind = "Profile", Key = sk, Index = 0 }), shelf);
            // Automatic targets: the cut goes through both; only the own block is cut.
            Kernels.Ok(shelf.Call("feature.extrude", A(("distance", "10 mm"), ("operation", "Cut"))), shelf);
            var cut = shelf.Doc.Features.Last();
            Assert.Equal(FeatureHealth.Ok, cut.Health, cut.HealthMessage);
            Assert.Near(v - 1000, Kernels.Volume(shelf), 1e-6, "one 10 x 10 x 10 hole: the linked block is left alone");
            // Aimed at the linked body: refused with the reason.
            var linked = shelf.State.Bodies.Single(b => b.CreatedBy == link.Id).Key;
            var ext = (ExtrudeFeature)cut;
            ext.TargetBodies = new List<string> { linked };
            shelf.Recompute();
            Assert.Equal(FeatureHealth.Error, ext.Health);
            Assert.Equal("This body is linked from Bracket: break the link to change it.", ext.HealthMessage);
            ext.TargetBodies = new List<string>();
            shelf.Recompute();
            // Deleting it (a Remove feature) is refused the same way.
            var said = new List<string>();
            shelf.Reported += (_, m) => said.Add(m);
            shelf.Call("body.delete", A(("bodies", new List<string> { linked })));
            Assert.True(shelf.State.Bodies.Any(b => b.Key == linked), "still there");
            Assert.True(said.Concat(shelf.Doc.Features.Select(f => f.HealthMessage ?? "")).Any(m => m.Contains("linked from Bracket")), string.Join(" | ", said));
        });
    }

    [Test]
    public static void SelfLinksAndLoopsAreRefusedWithTheChain()
    {
        WithMesh((set, lib) =>
        {
            var bracket = Bracket(set, lib);
            Assert.Equal(OpStatus.Cancelled, bracket.Call("insert.linked_model", A(("path", "parts/Bracket"))));
            Assert.True(bracket.Journal.Entries.Any(j => j.Message?.Contains("cannot link to itself") == true), "self");
            var shelf = Shelf(set, lib);
            Link(shelf);
            shelf.Save();
            // Bracket now links Shelf, which links Bracket: a loop.
            var said = Hear(bracket);
            Assert.Equal(OpStatus.Cancelled, bracket.Call("insert.linked_model", A(("path", "Shelf"))));
            Assert.True(said().Any(m => m.Contains("Bracket → Shelf → Bracket")), string.Join(" | ", said()));
            Assert.Equal(0, bracket.Doc.Features.OfType<LinkedModelFeature>().Count());
        });
    }

    [Test]
    public static void AnUnsavedSourceTabLinksTheSavedFileAndSaysSo()
    {
        WithMesh((set, lib) =>
        {
            var bracket = Bracket(set, lib);
            var saved = Kernels.Volume(bracket);
            Kernels.Ok(bracket.Call("feature.box", A(("length", "5 mm"), ("width", "5 mm"), ("height", "5 mm"))), bracket);
            Assert.True(bracket.IsDirty);
            var shelf = Shelf(set, lib);
            var said = Hear(shelf);
            Link(shelf);
            Assert.RelNear(saved, Kernels.Volume(shelf), 1e-9, "the saved file, not the tab's changes");
            Assert.True(said().Any(m => m == "Bracket has unsaved changes in its tab: the saved file is linked."), string.Join(" | ", said()));
        });
    }

    [Test]
    public static void OpenSourceInATabAndMovesInTheLibraryAreFollowed()
    {
        WithMesh((set, lib) =>
        {
            var bracket = Bracket(set, lib);
            var shelf = Shelf(set, lib);
            var link = Link(shelf);
            // Open Source in a Tab: already open, so its tab comes to the front.
            set.Activate(set.Of(shelf)!);
            Kernels.Ok(shelf.Call("link.open_source", A(("feature", link.Id))), shelf);
            Assert.True(ReferenceEquals(set.Active.Session, bracket), "the source's tab");
            // Closed, then opened from the link: a new tab.
            Assert.True(set.Close(set.Of(bracket)!, discard: true));
            set.DisposeClosed();
            int before = set.Items.Count;
            Kernels.Ok(shelf.Call("link.open_source", A(("feature", link.Id))), shelf);
            Assert.Equal(before + 1, set.Items.Count);
            Assert.True(set.FindByPath(lib.FullPath("parts/Bracket.apx")) != null);
            // Moved by the app's own library commands: the link follows (the library knows where it went).
            Directory.CreateDirectory(lib.FullPath("old"));
            Kernels.Ok(shelf.Call("library.move", A(("path", "parts/Bracket.apx"), ("folder", "old"))), shelf);
            Assert.Equal("old/Bracket.apx", link.SourcePath);
            set.RefreshLinks();
            Assert.Equal(LinkState.Current, link.State);
            // Moved behind the app's back: found again by its save's version id.
            Directory.CreateDirectory(lib.FullPath("elsewhere"));
            File.Move(lib.FullPath("old/Bracket.apx"), lib.FullPath("elsewhere/Bracket2.apx"));
            LinkStatus.Forget();
            set.RefreshLinks();
            Assert.Equal("elsewhere/Bracket2.apx", link.SourcePath);
            Assert.Equal(LinkState.Current, link.State);
        });
    }

    [Test]
    public static void ThePageOpensADesignWithLinksAndBuildsFromTheCopy()
    {
        WithMesh((set, lib) =>
        {
            Bracket(set, lib);
            var shelf = Shelf(set, lib);
            Link(shelf);
            var v = Kernels.Volume(shelf);
            shelf.Save();
            var was = PlatformLimits.Unavailable;
            PlatformLimits.Unavailable = id => id is "insert.linked_model" or "link.update" or "link.replace" or "link.open_source" ? LinkStatus.NoLibraryHere : null;
            try
            {
                // The page: one session, no set, no library.
                using var page = new CadSession(KernelFactory.CreateMeshKernel());
                page.Open(lib.FullPath("Shelf.apx"));
                var l = page.Doc.Features.OfType<LinkedModelFeature>().Single();
                Assert.Equal(FeatureHealth.Ok, l.Health, l.HealthMessage);
                Assert.RelNear(v, Kernels.Volume(page), 1e-9);
                Assert.Equal(LinkState.NotHere, l.State, "no mark");
                Assert.Equal("Bracket: source not available here (the local copy is used)", l.StateTip);
                var said = Hear(page);
                Assert.Equal(OpStatus.Cancelled, page.Call("insert.linked_model", A(("path", lib.FullPath("parts/Bracket.apx")))));
                Assert.True(said().Any(m => m.Contains("browser version has no library")), string.Join(" | ", said()));
            }
            finally { PlatformLimits.Unavailable = was; }
        });
    }

    [Test]
    public static void ADesignWithoutLinksIsUnaffectedAndLinkStatusSaysSo()
    {
        WithMesh((set, lib) =>
        {
            var bracket = Bracket(set, lib);
            var json = TarazedCad.Core.Serialization.Json.Serialize(bracket.Doc);
            Assert.False(json.Contains("linked_model"), "nothing new in a design without links");
            var op = new LinkStatusOp();
            var said = Hear(bracket);
            Kernels.Ok(bracket.Call("link.status"), bracket);
            Assert.True(said().Any(m => m == "The design has no linked models."), string.Join(" | ", said()));
            Assert.Equal(OpStatus.Cancelled, bracket.Call("link.update"));
        });
    }
}
