using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Session;
using TarazedCad.Testing;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Toolkit;

/// <summary>
/// Linked models in the window: the marks follow the source (another tab's save, a tab coming to the front, the
/// Library panel's rescan), the dropdown, dragging a design from the Library panel into the view, the menus, and the
/// page. The window draws nothing (see LibraryUiTests); the library is in a temporary folder.
/// </summary>
public static class LinkUiTests
{
    private static Dictionary<string, object?> A(params (string Key, object? Value)[] args) => args.ToDictionary(a => a.Key, a => a.Value);

    private static void Ok(OpStatus st) => Assert.Equal(OpStatus.Finished, st);

    /// <summary>Bracket (saved as <paramref name="path"/>) in the first tab, Shelf (saved, empty) in a second tab in front.</summary>
    private static (CadSession Bracket, CadSession Shelf) Two(LibraryUiTests.Window w, string path = "Bracket.apx")
    {
        var lib = w.Lib;
        Ok(w.Wb.Session.Call("wm.library_root", A(("path", lib.Root))));
        var bracket = w.Set!.Active.Session;
        Ok(bracket.Call("feature.box", A(("length", "40 mm"), ("width", "30 mm"), ("height", "10 mm"))));
        bracket.Doc.Name = "Bracket";
        bracket.Save(lib.FullPath(path));
        var shelf = w.Set.NewTab().Session;
        shelf.Doc.Name = "Shelf";
        shelf.Save(lib.FullPath("Shelf.apx"));
        w.Frame(); w.Frame();
        return (bracket, shelf);
    }

    [Test]
    public static void TheMarksFollowTheSourceWithoutADialog()
    {
        using var w = LibraryUiTests.Make();
        var (bracket, shelf) = Two(w);
        Ok(shelf.Call("insert.linked_model", A(("path", "Bracket"))));
        var link = shelf.Doc.Features.OfType<LinkedModelFeature>().Single();
        Assert.Equal(LinkState.Current, link.State);
        Assert.Null(TimelineBar.LinkMark(link), "no mark while current");

        // Saved again in the other tab: the mark is there at once.
        Ok(bracket.Call("feature.box", A(("length", "5 mm"), ("width", "5 mm"), ("height", "5 mm"))));
        w.Set!.Activate(w.Set.Of(bracket)!);
        Ok(bracket.Call("wm.save"));
        Assert.Equal("link_update", TimelineBar.LinkMark(link));
        Assert.True(link.StateTip!.StartsWith("Bracket was saved again"), link.StateTip);

        // Changed behind the window's back (another program, another computer): seen when the tab comes to the front.
        Ok(shelf.Call("link.update", A(("feature", link.Id))));
        Assert.Null(TimelineBar.LinkMark(link));
        using (var other = new CadSession(shelf.Kernel))
        {
            other.Open(w.Lib.FullPath("Bracket.apx"));
            Ok(other.Call("feature.box", A(("length", "7 mm"), ("width", "7 mm"), ("height", "7 mm"))));
            other.Save();
        }
        Assert.Null(TimelineBar.LinkMark(link), "not seen yet");
        w.Set.Activate(w.Set.Of(shelf)!);
        w.Frame();
        Assert.Equal("link_update", TimelineBar.LinkMark(link), "seen on the tab switch");

        // Trashed: the Library panel's rescan (every 2 s) shows the warning; the design still builds; never a dialog.
        Ok(shelf.Call("wm.library_panel"));
        w.Frame();
        var trashed = w.Lib.Trash("Bracket.apx");
        for (int i = 0; i < 3; i++) w.Frame(() => w.Ui.In.Time += 1.1);
        Assert.Equal("warning", TimelineBar.LinkMark(link));
        Assert.Equal("Bracket is not in the library any more: the local copy is used", link.StateTip);
        Assert.Equal(FeatureHealth.Ok, link.Health);
        w.Lib.Restore(trashed);
        for (int i = 0; i < 3; i++) w.Frame(() => w.Ui.In.Time += 1.1);
        Assert.Equal("link_update", TimelineBar.LinkMark(link), "restored: the warning goes");
        Assert.Equal(0, w.Platform.Asked.Count, "no file dialog");

        // The dropdown of the timeline entry and the Browser row.
        var labels = w.Wb.FeatureContextMenu(link).Select(m => m.Label).ToList();
        foreach (var want in new[] { "Update to Latest Version", "Break Link", "Open Source in a Tab", "Replace Source…" })
            Assert.True(labels.Contains(want), $"{want}: {string.Join(" | ", labels)}");
        // Break Link from the menu: plain bodies.
        w.Wb.FeatureContextMenu(link).First(m => m.Label == "Break Link").OnClick!();
        w.Frame();
        Assert.True(shelf.Doc.FindFeature(link.Id) is ImportFeature, "broken");
    }

    [Test]
    public static void DraggingADesignFromTheLibraryIntoTheViewLinksItThere()
    {
        using var w = LibraryUiTests.Make();
        var (_, shelf) = Two(w);
        Ok(shelf.Call("wm.library_panel"));
        w.Frame(); w.Frame();
        var row = w.Row("Bracket.apx");
        var view = w.Wb.View3D!;
        // A point over the view, well right of the docks.
        var target = new Rect(w.Screen.W * 0.6f, w.Screen.H * 0.5f, 2, 2);
        var at = view.DropPoint(new Vec2f(target.CenterX, target.CenterY));
        Assert.NotNull(at, "the point is over the view");
        w.Drag(row, target);
        var link = shelf.Doc.Features.OfType<LinkedModelFeature>().SingleOrDefault();
        Assert.NotNull(link, "dropped on the view: linked");
        var top = shelf.Doc.FindComponent(link!.TopComponentId)!;
        var t = top.Transform.TransformPoint(TarazedCad.Mathematics.Vec3d.Zero);
        Assert.Near(at!.Value.X, t.X, 1e-3); Assert.Near(at.Value.Y, t.Y, 1e-3); Assert.Near(0, t.Z, 1e-3);
        Assert.True(w.Set!.Library!.Read("Bracket.apx").Exists, "the design stays where it was in the library");
    }

    [Test]
    public static void TheMenusOfferInsertLinkedModelButNotOnThePage()
    {
        using var w = LibraryUiTests.Make();
        IEnumerable<MenuEntry> All(IEnumerable<MenuEntry> m) => m.SelectMany(e => new[] { e }.Concat(e.Children != null ? All(e.Children) : Enumerable.Empty<MenuEntry>()));
        Assert.True(All(w.Wb.BuildMenu("file")).Any(m => m.Label == "Insert Linked Model..."), "File > Import");
        var was = PlatformLimits.Unavailable;
        PlatformLimits.Unavailable = id => id is "insert.linked_model" or "link.update" or "link.replace" or "link.open_source" ? LinkStatus.NoLibraryHere : null;
        try
        {
            Assert.False(All(w.Wb.BuildMenu("file")).Any(m => m.Label == "Insert Linked Model..."), "not listed on the page");
        }
        finally { PlatformLimits.Unavailable = was; }
    }

    [Test]
    public static void ThePageOpensADesignWithLinksWithNoMark()
    {
        string shelfFile;
        using (var w = LibraryUiTests.Make())
        {
            var (_, shelf) = Two(w);
            Ok(shelf.Call("insert.linked_model", A(("path", "Bracket"))));
            Ok(shelf.Call("wm.save"));
            shelfFile = Path.Combine(Path.GetTempPath(), "tarazedcad-linkui-" + Guid.NewGuid().ToString("N") + ".apx");
            File.Copy(shelf.FilePath!, shelfFile);
        }
        var was = PlatformLimits.Unavailable;
        PlatformLimits.Unavailable = id => id is "insert.linked_model" or "link.update" or "link.replace" or "link.open_source" ? LinkStatus.NoLibraryHere : null;
        try
        {
            using var page = LibraryUiTests.Make(library: false);
            Ok(page.Wb.Session.Call("wm.open", A(("file_path", shelfFile))));
            page.Frame(); page.Frame();
            var link = page.Wb.Session.Doc.Features.OfType<LinkedModelFeature>().Single();
            Assert.Equal(FeatureHealth.Ok, link.Health, link.HealthMessage);
            Assert.Equal(1, page.Wb.Session.State.Bodies.Count);
            Assert.Equal(LinkState.NotHere, link.State);
            Assert.Null(TimelineBar.LinkMark(link), "no warning symbol on the page");
        }
        finally { PlatformLimits.Unavailable = was; File.Delete(shelfFile); }
    }
}
