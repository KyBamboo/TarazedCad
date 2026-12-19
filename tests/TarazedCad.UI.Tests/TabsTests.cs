using TarazedCad.Core.Data;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

/// <summary>
/// Several designs in one window: the row of tabs under the app bar, each tab with its own view, workspace and
/// selection, the "save?" question asked inside the tab, and the bar that asks when the window is closed. The whole
/// window is run here with a painter and a graphics layer that draw nothing; the mouse and the keys are real input.
/// </summary>
public static class TabsTests
{
    private sealed class Platform : IPlatformServices
    {
        public string Title = "";
        public int CloseRequests;
        public string? GetClipboard() => null;
        public void SetClipboard(string text) { }
        public string? FileDialog(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, out bool available) { available = false; return null; }
        public void SetCursor(UiCursor cursor) { }
        public void SetTitle(string title) => Title = title;
        public void RequestClose() => CloseRequests++;
    }

    private sealed class Window
    {
        public required Workbench Wb;
        public required Ui Ui;
        public required DocumentSet? Set;
        public required View3DEditor View;
        public required Platform Platform;
        public required List<string> Said;
        public required AddonWorkspaceTests.NoPainter Painter;
        public Rect Screen = new(0, 0, 1440, 900);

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

        public void Click(Rect r, int button = 0) => Click(r.CenterX, r.CenterY, button);

        public void Click(float x, float y, int button = 0)
        {
            Frame(() => { Ui.In.Mouse = new Vec2f(x, y); });
            Frame(() => { Ui.In.Pressed[button] = true; Ui.In.Down[button] = true; });
            Frame(() => { Ui.In.Down[button] = false; Ui.In.Released[button] = true; });
            Frame();
            Frame();
        }

        public void Key(string key, Mods mods = Mods.None)
        {
            Frame(() => { Ui.In.Mods = mods; Ui.In.Keys.Add(new KeyPress(key, mods, false)); });
            Frame(() => Ui.In.Mods = Mods.None);
            Frame();
        }

        public Rect TabOf(OpenDocument doc) => Wb.TabRects.First(t => ReferenceEquals(t.Doc, doc)).Tab;
        public Rect CloseOf(OpenDocument doc) => Wb.TabRects.First(t => ReferenceEquals(t.Doc, doc)).Close;
        public Rect Answer(CloseAnswer a) => Wb.TabAnswerRects.First(t => t.Answer == a).Rect;
    }

    /// <summary>A window as the desktop makes it (with tabs), or as the browser page does (<paramref name="tabs"/> false: one design).</summary>
    private static Window Make(bool tabs = true)
    {
        var painter = new AddonWorkspaceTests.NoPainter { Said = new List<string>() };
        var ui = new Ui(painter, Theme.Light);
        var kernel = KernelFactory.CreateMeshKernel();
        var session = new CadSession(kernel);
        var view = new View3DEditor(null, new RoutePipeDialogTests.NoGpu());
        var platform = new Platform();
        var wb = new Workbench(session, ui, platform, view);
        DocumentSet? set = null;
        if (tabs)
        {
            set = new DocumentSet(session, () => new CadSession(kernel));
            wb.UseDocuments(set);
        }
        var w = new Window { Wb = wb, Ui = ui, Set = set, View = view, Platform = platform, Said = painter.Said!, Painter = painter };
        w.Frame(); w.Frame();
        return w;
    }

    private static void Box(CadSession s) =>
        Assert.Equal(OpStatus.Finished, s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "10 mm" }));

    [Test]
    public static void TheDesktopHasARowOfTabsAndThePageHasNone()
    {
        var w = Make();
        Assert.Equal(30f, w.Wb.TabStripHeight, "the row is there with one design too: it is where + lives");
        Assert.Equal(1, w.Wb.TabRects.Count);
        Assert.True(w.Wb.TabNewRect.W > 0, "the + button");
        float top = w.Wb.TabRects[0].Tab.Y;
        Assert.True(top > 34 && top < 64, "under the app bar: " + top);

        // The page: a Workbench that was never given a set of designs. No row, no room kept for one, and the
        // commands for tabs say why not.
        var page = Make(tabs: false);
        Assert.Equal(0f, page.Wb.TabStripHeight);
        Assert.Equal(0f, page.Wb.QuitBarHeight);
        Assert.True(page.Wb.Documents == null && page.Wb.TabRects.Count == 0 && page.Wb.TabNewRect.W == 0, "nothing of the tabs is drawn");
        Box(page.Wb.Session);
        Assert.True(!page.Wb.Call("wm.tab_new"), "refused");
        Assert.True(page.Wb.StatusMessage?.Contains("one design") == true, "with a reason: " + page.Wb.StatusMessage);
        page.Frame();
        Assert.Equal(1, page.Wb.Session.Doc.Features.Count);
    }

    [Test]
    public static void EachTabKeepsItsOwnViewWorkspaceSelectionAndTimeline()
    {
        var w = Make();
        var set = w.Set!;
        var a = set.Active;
        a.Session.Doc.Name = "alpha";
        Box(a.Session); Box(a.Session);
        w.Frame();
        // Tab A: a view of its own, the Render workspace, a body selected, the timeline rolled back.
        w.View.Camera.StopAnimation();
        w.View.Camera.Distance = 123; w.View.Camera.Target = new Vec3d(5, 6, 7); w.View.Camera.Orthographic = true;
        w.View.Mode = DisplayMode.Wireframe;
        w.Wb.OpenWorkspace(Workspace.Render);
        a.Session.Selection.Set(new SelItem(SelKind.Body, a.Session.State.Bodies[0].Key));
        Assert.Equal(OpStatus.Finished, a.Session.Call("timeline.move_marker", new Dictionary<string, object?> { ["position"] = 1 }));
        w.Frame();

        // A new tab: a new design in the home view, in Design, nothing selected.
        Assert.True(w.Wb.Call("wm.new"));
        w.Frame();
        var b = set.Active;
        Assert.True(ReferenceEquals(w.Wb.Session, b.Session) && !ReferenceEquals(a, b), "the window shows the new tab's design");
        Assert.Equal(Workspace.Design, w.Wb.Workspace, "a new tab starts in Design");
        Assert.Equal(DisplayMode.Wireframe, w.View.Mode, "the way of drawing is not reset by a new tab");
        Assert.Equal(0, b.Session.Selection.Count);
        Assert.Equal(0, b.Session.Doc.Features.Count);
        b.Session.Doc.Name = "beta";
        Box(b.Session);
        w.View.Camera.StopAnimation();
        w.View.Camera.Distance = 777; w.View.Camera.Target = new Vec3d(1, 1, 1); w.View.Camera.Orthographic = false;
        w.View.Mode = DisplayMode.Shaded;
        w.Frame();
        Assert.True(w.Platform.Title.StartsWith("beta", StringComparison.Ordinal), "the title is the design in front: " + w.Platform.Title);
        Assert.True(w.Said.Contains("alpha") && w.Said.Contains("beta"), "both names are on the row");

        // Back to A: its view, workspace, selection and timeline position, as they were left.
        Assert.True(w.Wb.Call("wm.tab_select", new Dictionary<string, object?> { ["index"] = 1 }));
        w.Frame();
        Assert.True(ReferenceEquals(w.Wb.Session, a.Session));
        Assert.Equal(123.0, w.View.Camera.Distance);
        Assert.Equal(new Vec3d(5, 6, 7), w.View.Camera.Target);
        Assert.True(w.View.Camera.Orthographic);
        Assert.Equal(DisplayMode.Wireframe, w.View.Mode);
        Assert.Equal(Workspace.Render, w.Wb.Workspace);
        Assert.Equal(1, a.Session.Selection.Count, "the selection is the design's own");
        Assert.Equal(1, a.Session.Doc.ActiveCount, "and so is the timeline marker");
        Assert.True(w.Platform.Title.StartsWith("alpha", StringComparison.Ordinal), w.Platform.Title);
        // Undo and redo are the tab's: A can undo its marker move and boxes, and B's box is not in A's list.
        Assert.True(a.Session.CanUndo);
        Assert.True(w.Wb.Call("ed.undo"));
        Assert.Equal(1, b.Session.Doc.Features.Count, "undo in A did nothing to B");

        // And B again.
        Assert.True(w.Wb.Call("wm.tab_next"));
        w.Frame();
        Assert.True(ReferenceEquals(w.Wb.Session, b.Session));
        Assert.Equal(777.0, w.View.Camera.Distance);
        Assert.True(!w.View.Camera.Orthographic);
        Assert.Equal(DisplayMode.Shaded, w.View.Mode);
        Assert.Equal(Workspace.Design, w.Wb.Workspace);
    }

    [Test]
    public static void TabsAreClickedClosedAndAddedWithTheMouse()
    {
        var w = Make();
        var set = w.Set!;
        var a = set.Active; a.Session.Doc.Name = "alpha";
        // "+": a new design in a new tab.
        w.Click(w.Wb.TabNewRect);
        Assert.Equal(2, set.Items.Count, "+ made a tab");
        var b = set.Active; b.Session.Doc.Name = "beta";
        w.Click(w.Wb.TabNewRect);
        var c = set.Active; c.Session.Doc.Name = "gamma";
        w.Frame();
        Assert.Equal(3, w.Wb.TabRects.Count);
        // A click on a tab brings it to the front.
        w.Click(w.TabOf(a).X + 20, w.TabOf(a).CenterY);
        Assert.True(ReferenceEquals(set.Active, a) && ReferenceEquals(w.Wb.Session, a.Session), "the clicked tab is in front");
        // The cross closes a tab that has nothing unsaved, at once.
        w.Click(w.CloseOf(a));
        Assert.True(!set.Items.Contains(a) && set.Items.Count == 2 && set.Asking == null, "closed without a question");
        Assert.True(ReferenceEquals(w.Wb.Session, set.Active.Session), "the window shows the tab that took its place");
        // The middle button closes too.
        w.Click(w.TabOf(c).X + 20, w.TabOf(c).CenterY, button: 2);
        Assert.True(!set.Items.Contains(c) && set.Items.Count == 1, "middle-click closed it");
        Assert.True(ReferenceEquals(set.Active, b));
    }

    [Test]
    public static void ClosingAnUnsavedTabAsksInsideTheTabAndNothingPopsUp()
    {
        var w = Make();
        var set = w.Set!;
        var a = set.Active; a.Session.Doc.Name = "alpha";
        Box(a.Session);
        var b = set.NewTab(); b.Session.Doc.Name = "beta";
        Box(b.Session);
        w.Frame(); w.Frame();
        float plain = w.TabOf(b).W;

        // The cross on the unsaved tab: the tab itself offers Save, Discard and Keep; it is not closed.
        w.Click(w.CloseOf(b));
        Assert.True(ReferenceEquals(set.Asking, b) && set.Items.Contains(b), "it asks, and is still there");
        Assert.True(w.TabOf(b).W > plain + 150, "the tab widened to hold the choices");
        Assert.Equal(3, w.Wb.TabAnswerRects.Count);
        Assert.True(w.Said.Contains("Save") && w.Said.Contains("Discard") && w.Said.Contains("Keep"), "the three choices are on the row");
        Assert.True(w.Wb.TabAnswerRects.All(r => w.TabOf(b).Contains(new Vec2f(r.Rect.CenterX, r.Rect.CenterY))), "inside the tab");
        Assert.True(!w.Wb.WelcomeOpen && !w.Ui.HasPopups, "no dialog and no menu came up");

        // A stray click elsewhere (the 3D view) is Keep: nothing is lost.
        w.Click(900, 500);
        Assert.True(set.Asking == null && set.Items.Contains(b) && b.Unsaved, "a click elsewhere keeps the tab");
        // Esc is Keep.
        w.Click(w.CloseOf(b));
        Assert.True(ReferenceEquals(set.Asking, b));
        w.Key("Escape");
        Assert.True(set.Asking == null && set.Items.Contains(b), "Esc keeps the tab");
        // Keep.
        w.Click(w.CloseOf(b));
        w.Click(w.Answer(CloseAnswer.Keep));
        Assert.True(set.Asking == null && set.Items.Contains(b) && b.Session.Doc.Features.Count == 1, "Keep keeps the tab and the work");

        // Save, for a design that has a file: saved there, then closed.
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad-tabs-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "beta.apx");
            b.Session.Save(file);
            Box(b.Session);
            Assert.True(b.Unsaved);
            w.Frame();
            w.Click(w.CloseOf(b));
            Assert.True(ReferenceEquals(set.Asking, b));
            w.Click(w.Answer(CloseAnswer.Save));
            Assert.True(!set.Items.Contains(b) && set.Items.Count == 1, "Save saved and closed");
            using var check = new CadSession(KernelFactory.CreateMeshKernel());
            check.Open(file);
            Assert.Equal(2, check.Doc.Features.Count, "what was saved is the design with its last change");
        }
        finally { Directory.Delete(dir, true); }

        // Discard: closed, and the window is left with a new, empty design (it always has one).
        w.Frame();
        w.Click(w.CloseOf(a));
        Assert.True(ReferenceEquals(set.Asking, a));
        w.Click(w.Answer(CloseAnswer.Discard));
        Assert.True(!set.Items.Contains(a) && set.Items.Count == 1 && set.Active.Session.IsPristine, "Discard closed it");
        Assert.True(ReferenceEquals(w.Wb.Session, set.Active.Session));
    }

    [Test]
    public static void TheKeysSwitchCloseAndOpenTabs()
    {
        var w = Make();
        var set = w.Set!;
        var a = set.Active;
        w.Key("N", Mods.Ctrl);
        Assert.Equal(2, set.Items.Count, "Ctrl+N opens a new tab");
        var b = set.Active;
        w.Key("T", Mods.Ctrl);
        Assert.Equal(3, set.Items.Count, "and so does Ctrl+T");
        var c = set.Active;
        w.Key("Tab", Mods.Ctrl);
        Assert.True(ReferenceEquals(set.Active, a), "Ctrl+Tab goes to the next tab, round the end");
        w.Key("Tab", Mods.Ctrl);
        Assert.True(ReferenceEquals(set.Active, b));
        w.Key("Tab", Mods.Ctrl | Mods.Shift);
        Assert.True(ReferenceEquals(set.Active, a), "Ctrl+Shift+Tab goes back");
        w.Key("Tab", Mods.Ctrl | Mods.Shift);
        Assert.True(ReferenceEquals(set.Active, c));
        Assert.True(ReferenceEquals(w.Wb.Session, c.Session), "the window follows");
        w.Key("W", Mods.Ctrl);
        Assert.True(!set.Items.Contains(c) && set.Items.Count == 2, "Ctrl+W closes the tab in front");
        // Ctrl+W on an unsaved tab asks in the tab.
        Box(set.Active.Session);
        w.Key("W", Mods.Ctrl);
        Assert.True(set.Asking != null && set.Items.Count == 2, "Ctrl+W on an unsaved tab asks");
        w.Key("Escape");
        Assert.True(set.Asking == null && set.Items.Count == 2);
    }

    [Test]
    public static void SwitchingTabsCancelsAnOpenFeatureDialogAndNothingHalfDoneIsLeft()
    {
        var w = Make();
        var set = w.Set!;
        var a = set.Active;
        Box(a.Session);
        var b = set.NewTab(activate: false);
        w.Frame();
        Assert.True(w.Wb.Call("feature.box", null, invoke: true));
        w.Frame();
        Assert.True(w.Wb.Dialog.Session != null && a.Session.ActiveEdit != null, "the Box dialog is open in tab A");
        set.Activate(b);
        w.Frame();
        Assert.True(w.Wb.Dialog.Session == null, "the dialog went with its tab");
        Assert.True(a.Session.ActiveEdit == null, "cancelled in the design it belonged to");
        Assert.Equal(1, a.Session.Doc.Features.Count, "nothing half done is left in the timeline");
        Assert.Equal(0, b.Session.Doc.Features.Count, "and nothing leaked into the other design");
        set.Activate(a);
        w.Frame();
        Assert.True(w.Wb.Dialog.Session == null && a.Session.Doc.Features.Count == 1);
        // A sketch tool in hand does not come along to another design either: it is put down.
        w.View.Tools!.SetTool(SketchTool.Line);
        Assert.Equal("sketch.tool_line", w.View.ActiveToolId);
        set.Activate(b);
        w.Frame();
        Assert.True(w.View.ActiveToolId == null, "the tool went back to Select");
        // A design opened by a command while another is in front is listened to: its message reaches the status line.
        b.Session.Report(ReportLevel.Info, "from the other tab");
        Assert.Equal("from the other tab", w.Wb.StatusMessage);
    }

    [Test]
    public static void ClosingTheWindowWithUnsavedDesignsShowsOneBarNotADialog()
    {
        var w = Make();
        var set = w.Set!;
        var a = set.Active; a.Session.Doc.Name = "alpha"; Box(a.Session);
        var b = set.NewTab(); b.Session.Doc.Name = "beta"; Box(b.Session);
        w.Frame();
        Assert.Equal(0f, w.Wb.QuitBarHeight);
        // The window is asked to close (the host asks the set, as HostRuntime does).
        Assert.True(!set.RequestQuit(), "it stays");
        w.Frame(); w.Frame();
        Assert.Equal(34f, w.Wb.QuitBarHeight, "a bar under the tabs");
        Assert.True(w.Said.Any(s => s.Contains("2 designs have unsaved changes") && s.Contains("alpha") && s.Contains("beta")), "it lists them: " + string.Join(" | ", w.Said.Where(s => s.Contains("unsaved"))));
        Assert.Equal(3, w.Wb.QuitAnswerRects.Count);
        Assert.True(!w.Ui.HasPopups, "nothing popped up");
        // Keep working: the bar goes, nothing closes.
        w.Click(w.Wb.QuitAnswerRects.First(r => r.Answer == CloseAnswer.Keep).Rect);
        Assert.True(!set.QuitAsking && w.Wb.QuitBarHeight == 0 && w.Platform.CloseRequests == 0, "Keep working");
        Assert.Equal(2, set.Items.Count);
        // Quit without saving: the window is told to close, and the set agrees.
        set.RequestQuit();
        w.Frame(); w.Frame();
        w.Click(w.Wb.QuitAnswerRects.First(r => r.Answer == CloseAnswer.Discard).Rect);
        Assert.Equal(1, w.Platform.CloseRequests, "the window is asked to close");
        Assert.True(set.RequestQuit(), "and this time it may");
    }

    [Test]
    public static void ATabIsDraggedAlongTheRow()
    {
        var w = Make();
        var set = w.Set!;
        var a = set.Active; a.Session.Doc.Name = "alpha";
        var b = set.NewTab(); b.Session.Doc.Name = "beta";
        var c = set.NewTab(); c.Session.Doc.Name = "gamma";
        w.Frame(); w.Frame();
        var from = w.TabOf(a); var to = w.TabOf(c);
        w.Frame(() => w.Ui.In.Mouse = new Vec2f(from.X + 20, from.CenterY));
        w.Frame(() => { w.Ui.In.Pressed[0] = true; w.Ui.In.Down[0] = true; });
        // (A tab gives way once the mouse is past its middle: the drag ends a little beyond the last tab's.)
        float end = to.CenterX + 12;
        for (int i = 1; i <= 6; i++)
        {
            float x = from.X + 20 + (end - from.X - 20) * i / 6f;
            w.Frame(() => { w.Ui.In.Down[0] = true; w.Ui.In.Mouse = new Vec2f(x, from.CenterY); });
        }
        // Held still, nothing swaps back and forth under the mouse.
        for (int i = 0; i < 5; i++) w.Frame(() => { w.Ui.In.Down[0] = true; });
        Assert.Equal("beta,gamma,alpha", string.Join(",", set.Items.Select(d => d.Title)), "while still held");
        w.Frame(() => { w.Ui.In.Down[0] = false; w.Ui.In.Released[0] = true; });
        w.Frame();
        Assert.Equal("beta,gamma,alpha", string.Join(",", set.Items.Select(d => d.Title)), "the dragged tab took the place it was dropped on");
        Assert.True(ReferenceEquals(set.Active, a), "and is the one in front");
    }

    [Test]
    public static void ManyTabsShrinkAndThenScroll()
    {
        var w = Make();
        var set = w.Set!;
        for (int i = 0; i < 40; i++) set.NewTab().Session.Doc.Name = "design number " + i;
        w.Frame(); w.Frame();
        Assert.Equal(41, w.Wb.TabRects.Count);
        Assert.True(w.Wb.TabRects.All(t => t.Tab.W >= 70 && t.Tab.W <= 210), "no tab is narrower than it can be read");
        var front = w.TabOf(set.Active);
        Assert.True(front.X >= 0 && front.Right <= 1440 - 30, "the tab in front is in sight: " + front.X + ".." + front.Right);
        Assert.True(w.Wb.TabNewRect.Right <= 1440, "and + is too");
        set.Select(1);
        w.Frame(); w.Frame();
        front = w.TabOf(set.Active);
        Assert.True(front.X >= 0 && front.Right <= 1440 - 30, "going to the first tab scrolls it into sight: " + front.X);
    }

    /// <summary>
    /// No leak when tabs close, in the whole window: thirty tabs are opened, worked in, shown and closed. Afterwards
    /// none of their sessions is still held by anything (the window, an editor, the 3D view), and the managed memory
    /// in use is where it was.
    /// </summary>
    [Test]
    public static void ThirtyTabsOpenedShownAndClosedAreAllLetGo()
    {
        var w = Make();
        var set = w.Set!;
        var closed = new List<WeakReference>();
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void Round()
        {
            var doc = set.NewTab();
            Box(doc.Session); Box(doc.Session);
            doc.Session.Selection.Set(new SelItem(SelKind.Body, doc.Session.State.Bodies[0].Key));
            w.Frame(); w.Frame();
            w.Wb.OpenWorkspace(Workspace.Drawing);
            w.Frame();
            w.Wb.OpenWorkspace(Workspace.Design);
            closed.Add(new WeakReference(doc.Session));
            Assert.True(set.Close(doc, discard: true));
            w.Frame(); w.Frame();
        }
        static long Used()
        {
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            return GC.GetTotalMemory(forceFullCollection: true);
        }
        Round(); Round();
        closed.Clear();
        long before = Used();
        for (int i = 0; i < 30; i++) Round();
        w.Frame(); w.Frame();
        long after = Used();
        int alive = closed.Count(r => r.IsAlive);
        double grewMb = (after - before) / 1048576.0;
        Console.WriteLine($"    30 tabs opened, shown and closed in the window: {alive} of their sessions still held; managed memory {before / 1048576.0:F1} MB -> {after / 1048576.0:F1} MB ({grewMb:+0.0;-0.0} MB)");
        Assert.Equal(0, alive, "sessions of closed tabs still held");
        Assert.True(grewMb < 2, $"memory grew by {grewMb:F1} MB");
        Assert.Equal(1, set.Items.Count);
    }
}
