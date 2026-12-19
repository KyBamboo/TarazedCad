using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

/// <summary>
/// Settings > Features in the window, run frame by frame over a painter that draws nothing.
///   By default every set is on and the window is as it was: the SHEET METAL group, Create > Sheet Metal, the Render
///   and Drawing workspaces.
///   Sheet Metal off (by a click on its box in the settings): its toolbar group and its submenu are gone, with no
///   separator left standing; its commands say the set is off; the tool tray still builds; an Edge Flange of it still
///   opens for editing, with the quiet line at the dialog's foot.
///   Drawings off: no Drawing in the workspace list, and the command that opens it refuses.
///   Rendering switched off while in Render: the window is in Design.
///   A loaded add-on has a row of its own; off hides its workspace and leaves it if it was open.
///   The switch is kept in the preferences file and read back by the next window; a file from before has all on.
///   A set the platform cannot run is greyed with the platform's reason.
/// The preferences are kept in a scratch file for the length of each test, never in the user's own.
/// </summary>
public static class FeatureSetsUiTests
{
    /// <summary>A scratch preferences file, and everything on again when the test is over.</summary>
    private sealed class Scratch : IDisposable
    {
        public string File { get; } = Path.Combine(Path.GetTempPath(), $"tarazed_prefs_{Guid.NewGuid():N}.json");
        public Scratch() { Preferences.FileOverride = File; FeatureSets.TurnAllOn(); }
        public void Dispose()
        {
            FeatureSets.TurnAllOn();
            Preferences.FileOverride = null;
            try { System.IO.File.Delete(File); } catch (IOException) { }
        }
    }

    private static (Workbench Wb, Ui Ui, CadSession Session, Action<Action?> Frame, Action<float, float> Click) Make(bool exact = false)
    {
        var ui = new Ui(new AddonWorkspaceTests.NoPainter(), Theme.Light);
        var session = new CadSession(exact ? KernelFactory.Create(KernelChoice.Auto, out _) : KernelFactory.CreateMeshKernel());
        var wb = new Workbench(session, ui, new AddonWorkspaceTests.NoPlatform());
        var screen = new Rect(0, 0, 1440, 900);
        void Frame(Action? input = null)
        {
            ui.In.BeginFrame();
            ui.In.Time += 0.016;
            input?.Invoke();
            ui.BeginFrame();
            wb.Frame(screen);
            ui.EndFrame();
        }
        void Click(float x, float y)
        {
            Frame(() => { ui.In.Mouse = new Vec2f(x, y); });
            Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
            Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
            Frame(null);
        }
        return (wb, ui, session, Frame, Click);
    }

    /// <summary>
    /// Turns the wheel over the Browser until the row of the Features list (a set's id, or "all" for the button) is in
    /// view, as a user does with a long list; returns where it is then.
    /// </summary>
    private static Rect Reach(Ui ui, Action<Action?> frame, string row)
    {
        for (int i = 0; i < 60; i++)
        {
            var r = FeaturesUi.Drawn[row];
            if (r.Y > 140 && r.Bottom < 700) return r;
            float turn = r.Bottom >= 700 ? -2 : 2;
            frame(() => { ui.In.Mouse = new Vec2f(120, 420); ui.In.WheelY = turn; });
            frame(null);
        }
        throw new AssertionException($"the row '{row}' could not be brought into view: {FeaturesUi.Drawn[row]}");
    }

    private static List<string> Labels(IEnumerable<MenuEntry> menu) => menu.Where(m => !m.IsSeparator).Select(m => m.Label).ToList();
    private static bool TidySeparators(IReadOnlyList<MenuEntry> menu) =>
        menu.Count == 0 || (!menu[0].IsSeparator && !menu[^1].IsSeparator && !Enumerable.Range(1, menu.Count - 1).Any(i => menu[i].IsSeparator && menu[i - 1].IsSeparator));

    [Test]
    public static void ByDefaultEverySetIsOnAndTheWindowIsAsItWas()
    {
        using var scratch = new Scratch();
        var (wb, _, session, frame, _) = Make();
        using var _s = session;
        frame(null); frame(null);
        Assert.Equal(0, FeatureSets.Off.Count);
        Assert.True(wb.ToolbarGroups("Design").Any(g => g.Name == "SHEET METAL"), "the SHEET METAL group");
        Assert.True(Labels(wb.BuildMenu("create")).Contains("Sheet Metal"), string.Join(", ", Labels(wb.BuildMenu("create"))));
        Assert.Equal("Design, Render, Drawing", string.Join(", ", Labels(wb.WorkspaceMenu()).Take(3)));
        Assert.True(wb.BottomTabs().Contains(SpaceType.Configurations));
        Assert.True(Labels(wb.BuildMenu("edit")).Contains("Features..."), "Edit > Features...");
        var rows = FeaturesUi.Rows().Where(r => !r.Set.IsAddon).ToList();
        Assert.Equal("Sheet Metal, Drawings, Rendering, Joints and Motion, Hardware and Threads, Electronics (KiCad), Route Pipe, Configurations, 3D Print", string.Join(", ", rows.Select(r => r.Set.Name)));
        Assert.True(rows.All(r => r.On && r.Unavailable == null), "all ticked, none greyed");
        Assert.True(rows.All(r => r.Set.Description.Length is > 10 and <= 34 && r.Set.Detail.Length > r.Set.Description.Length), "each with its one short line, and a sentence for the tooltip");
        // Every command a set names is a command the program has (the window's own included).
        foreach (var set in FeatureSets.BuiltIn)
        {
            foreach (var op in set.Operators) Assert.True(OperatorRegistry.Find(op) != null, $"{set.Id} names {op}, which is no command");
            foreach (var prefix in set.OperatorPrefixes) Assert.True(OperatorRegistry.All.Any(o => o.IdName.StartsWith(prefix, StringComparison.Ordinal)), $"{set.Id}: nothing starts with {prefix}");
        }
        Assert.False(File.Exists(scratch.File), "nothing was switched, so nothing was written");
    }

    [Test]
    public static void SheetMetalOffByAClickPutsItsToolsAwayAndLeavesTheDesignWhole()
    {
        if (SampleLibrary.Directory == null) return;   // running outside the repository / package
        using var scratch = new Scratch();
        // What the tool tray measures with everything on.
        double volumeOn;
        using (var on = new CadSession(KernelFactory.Create(KernelChoice.Auto, out _)))
        {
            new ConsoleInterpreter(on).ExecuteScript(File.ReadAllText(Path.Combine(SampleLibrary.Directory!, "sheet_tray.apxs")));
            volumeOn = on.State.Bodies.Where(b => b.Shape != null).Sum(b => on.Kernel.MassProperties(b.Shape!).Volume);
            Assert.Equal(11, on.Doc.Features.Count);
        }
        var (wb, ui, session, frame, click) = Make(exact: true);
        using var _s = session;
        // Edit > Features... opens the settings at the list; a click on Sheet Metal's box switches it off.
        Assert.True(wb.Call("wm.features"), "Edit > Features...");
        frame(null); frame(null);
        Assert.True(FeaturesUi.Drawn.ContainsKey("sheet_metal") && FeaturesUi.Drawn.ContainsKey("all"), "the list is drawn: " + string.Join(", ", FeaturesUi.Drawn.Keys));
        var createBefore = wb.BuildMenu("create");
        int groupsBefore = wb.ToolbarGroups("Design").Count;
        var box = Reach(ui, frame, "sheet_metal");
        click(box.X + 8, box.CenterY);
        Assert.False(FeatureSets.IsOn("sheet_metal"), "the click switched it off");
        Assert.Equal("Sheet Metal is off.", wb.StatusMessage);
        Assert.True(File.ReadAllText(scratch.File).Contains("\"sheet_metal\""), "and it is in the preferences at once");

        var groups = wb.ToolbarGroups("Design");
        Assert.False(groups.Any(g => g.Name == "SHEET METAL"), "no SHEET METAL group");
        Assert.Equal(groupsBefore - 1, groups.Count);
        Assert.False(groups.Any(g => g.Operators.Any(o => o.StartsWith("sheet.") || o.StartsWith("feature.sheet_") || o == "export.flat_pattern")), "none of its commands in any group");
        var create = wb.BuildMenu("create");
        Assert.False(Labels(create).Contains("Sheet Metal"), "no Create > Sheet Metal");
        Assert.Equal(Labels(createBefore).Count - 1, Labels(create).Count);
        Assert.True(TidySeparators(create), "no separator left standing at an end or beside another");
        foreach (var menu in new[] { "file", "edit", "create", "modify", "inspect", "insert", "view" })
        {
            var entries = wb.BuildMenu(menu);
            Assert.True(TidySeparators(entries), menu + ": separators");
            Assert.False(entries.Any(e => e.Children is { Count: 0 }), menu + ": no empty submenu");
        }

        // Its commands, reached another way, say that the set is off.
        Assert.False(wb.Call("sheet.rule", invoke: true));
        Assert.Equal("Sheet Metal is turned off: Settings > Features.", wb.StatusMessage);
        Assert.False(wb.Call("feature.sheet_edge_flange", invoke: true));
        Assert.True(wb.Dialog.Session == null, "no dialog for a new Edge Flange");
        Assert.False(wb.PollOk("feature.sheet_hem", out var why));
        Assert.Equal("Sheet Metal is turned off: Settings > Features.", why);

        // The tool tray is opened as File > Open Sample opens it: it builds, and one line says what it uses.
        Assert.True(wb.Call("wm.open_sample", new() { ["name"] = "sheet_tray" }), "the sample opens");
        for (int i = 0; i < 4; i++) frame(null);
        Assert.Equal(11, session.Doc.Features.Count);
        Assert.Empty(session.Doc.Features.Where(f => f.Health is TarazedCad.Core.Features.FeatureHealth.Error or TarazedCad.Core.Features.FeatureHealth.Warning).Select(f => $"{f.Name}: {f.HealthMessage}"));
        Assert.True(wb.StatusMessage!.EndsWith("This design uses Sheet Metal, which is turned off in Settings > Features."), wb.StatusMessage);
        Assert.False(FeatureSets.IsOn("sheet_metal"), "and nothing was switched on");
        double volume = session.State.Bodies.Where(b => b.Shape != null).Sum(b => session.Kernel.MassProperties(b.Shape!).Volume);
        Assert.Equal(volumeOn, volume, "the same volume as with everything on, to the last digit");

        // An Edge Flange that is there opens for editing from the timeline, with the quiet line at the foot; OK keeps the change.
        Assert.True(wb.Call("timeline.edit_feature", new() { ["feature"] = "End Walls" }, invoke: true), "Edit Feature");
        frame(null); frame(null);
        Assert.True(wb.Dialog.Session is { IsNew: false }, "the dialog is open");
        var flange = (TarazedCad.Core.Features.SheetEdgeFlangeFeature)wb.Dialog.Session!.Feature;
        Assert.Equal("Sheet Metal is off (Settings > Features)", FeatureDialog.OffNote(flange));
        flange.Height = "30 mm";
        wb.Dialog.Commit();
        frame(null);
        Assert.True(wb.Dialog.Session == null);
        double taller = session.State.Bodies.Where(b => b.Shape != null).Sum(b => session.Kernel.MassProperties(b.Shape!).Volume);
        Assert.True(taller > volume + 100, $"the end walls grew: {volume} -> {taller}");
        Assert.Empty(session.Doc.Features.Where(f => f.Health is TarazedCad.Core.Features.FeatureHealth.Error).Select(f => $"{f.Name}: {f.HealthMessage}"));

        // Turn all on (the button under the list): the group and the submenu are back.
        Assert.True(wb.Call("wm.features"));
        frame(null); frame(null);
        var all = Reach(ui, frame, "all");
        click(all.CenterX, all.CenterY);
        Assert.Equal(0, FeatureSets.Off.Count);
        Assert.True(wb.ToolbarGroups("Design").Any(g => g.Name == "SHEET METAL"));
        Assert.True(Labels(wb.BuildMenu("create")).Contains("Sheet Metal"));
        Assert.True(FeatureDialog.OffNote(flange) == null);
        Assert.False(File.ReadAllText(scratch.File).Contains("\"sheet_metal\""), "and the preferences say so");
    }

    [Test]
    public static void DrawingsOffHasNoDrawingWorkspace()
    {
        using var scratch = new Scratch();
        var (wb, _, session, frame, _) = Make();
        using var _s = session;
        Assert.True(wb.Call("prefs.feature", new() { ["id"] = "drawings", ["on"] = false }));
        frame(null);
        Assert.Equal("Design, Render", string.Join(", ", Labels(wb.WorkspaceMenu()).Take(2)));
        Assert.False(Labels(wb.WorkspaceMenu()).Contains("Drawing"), "no Drawing in the workspace list");
        Assert.False(wb.Call("workspace.set", new() { ["workspace"] = "Drawing" }));
        Assert.Equal("Drawings is turned off: Settings > Features.", wb.StatusMessage);
        Assert.False(wb.Call("workspace.open", new() { ["name"] = "drawing" }));
        Assert.Equal(Workspace.Design, wb.Workspace);
        Assert.False(wb.Call("drawing.new_sheet", invoke: true));
        Assert.Equal("Drawings is turned off: Settings > Features.", wb.StatusMessage);
        // Render is another set and is still there.
        Assert.True(wb.Call("workspace.open", new() { ["name"] = "render" }));
        Assert.Equal(Workspace.Render, wb.Workspace);
    }

    [Test]
    public static void RenderingSwitchedOffWhileInRenderLandsInDesign()
    {
        using var scratch = new Scratch();
        var (wb, _, session, frame, _) = Make();
        using var _s = session;
        wb.OpenWorkspace(Workspace.Render);
        frame(null);
        Assert.Equal(Workspace.Render, wb.Workspace);
        Assert.True(wb.Call("prefs.feature", new() { ["id"] = "rendering", ["on"] = false }));
        Assert.Equal(Workspace.Design, wb.Workspace, "the workspace that went is left for Design");
        frame(null); frame(null);
        Assert.False(Labels(wb.WorkspaceMenu()).Contains("Render"));
        Assert.False(wb.ToolbarGroups("Design").Any(g => g.Operators.Any(o => o.StartsWith("render."))));
        // The same for Drawing.
        wb.OpenWorkspace(Workspace.Drawing);
        frame(null);
        Assert.True(wb.Call("prefs.feature", new() { ["id"] = "drawings", ["on"] = false }));
        Assert.Equal(Workspace.Design, wb.Workspace);
        frame(null);
    }

    [Test]
    public static void ConfigurationsOffPutsItsTabAway()
    {
        using var scratch = new Scratch();
        var (wb, _, session, frame, _) = Make();
        using var _s = session;
        wb.Prefs.BottomDockOpen = true; wb.Prefs.BottomEditor = SpaceType.Configurations;
        frame(null);
        Assert.True(wb.Call("prefs.feature", new() { ["id"] = "configurations", ["on"] = false }));
        frame(null); frame(null);
        Assert.False(wb.BottomTabs().Contains(SpaceType.Configurations), "no Configurations tab");
        Assert.True(wb.Prefs.BottomEditor != SpaceType.Configurations, "the open tab that went is left for another");
        Assert.False(wb.Call("wm.configurations"));
        Assert.Equal("Configurations is turned off: Settings > Features.", wb.StatusMessage);
    }


    [Test]
    public static void AnAddOnThatIsOffIsNotLoadedAtStartAndOneThatFailsStaysListedWithItsError()
    {
        using var scratch = new Scratch();
        // A folder of add-ons as the program finds it at start: one that is switched off, one that is no add-on at all.
        string dir = Path.Combine(Path.GetTempPath(), $"tarazed_addons_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string off = Path.Combine(dir, "Quiet.dll"), broken = Path.Combine(dir, "Broken.dll");
            File.WriteAllText(off, "never read");
            File.WriteAllText(broken, "this is not a .NET assembly");
            FeatureSets.SetOff(new[] { "addon:Quiet" });
            var memo = new AddonMemo { Id = "addon:Quiet", Name = "Quiet Tools", Description = "Tools that keep quiet.", Path = off, Features = new() { "quiet_thing" } };
            var found = AddonLoader.LoadDirectory(dir, new[] { memo });
            var quiet = found.Single(a => a.Path == off);
            Assert.True(quiet.Skipped && quiet.Error == null && quiet.Name == "Quiet Tools", "not loaded (its file was never opened as an assembly), listed by its remembered name");
            Assert.True(found.Single(a => a.Path == broken).Error != null, "the other failed to load");
            var rows = FeaturesUi.Rows();
            var q = rows.Single(r => r.Set.Id == "addon:Quiet");
            Assert.True(!q.On && !q.Set.Loaded && q.Set.Error == null && q.Set.Description == "Tools that keep quiet.");
            Assert.True(q.Set.OwnsFeatureType("quiet_thing"), "what it brings is remembered, so a design that needs it can ask for it");
            var b = rows.Single(r => r.Set.Id == "addon:Broken");
            Assert.True(b.Set.Error is { Length: > 0 } && !b.Set.Loaded, "listed with its error: " + b.Set.Error);
            // The list draws with both; turning the quiet one on tries to load it now and says why it could not.
            var (wb, _, session, frame, _) = Make();
            using var _s = session;
            FeatureSets.SetOff(new[] { "addon:Quiet" });   // (the new window read the scratch preferences: all on)
            wb.Call("wm.features");
            frame(null); frame(null);
            Assert.True(FeaturesUi.Drawn.ContainsKey("addon:Quiet") && FeaturesUi.Drawn.ContainsKey("addon:Broken"));
            Assert.False(wb.Call("prefs.feature", new() { ["id"] = "addon:Quiet", ["on"] = true }), "its file is no assembly: it could not be loaded");
            Assert.True(wb.StatusMessage!.StartsWith("Quiet") && wb.StatusMessage.Contains("could not be loaded"), wb.StatusMessage);
            Assert.True(FeatureSets.Find("addon:Quiet")!.Error != null, "and its row says why from now on");
            frame(null);
        }
        finally { FeatureSets.Forget("addon:Quiet"); FeatureSets.Forget("addon:Broken"); try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Test]
    public static void TheSwitchIsKeptInThePreferencesAndAFileFromBeforeHasAllOn()
    {
        using var scratch = new Scratch();
        {
            var (wb, _, session, frame, _) = Make();
            using var _s = session;
            Assert.True(wb.Call("prefs.feature", new() { ["id"] = "sheet_metal", ["on"] = false }));
            Assert.True(wb.Call("prefs.feature", new() { ["id"] = "print3d", ["on"] = false }));
            frame(null);
            Assert.Equal("print3d,sheet_metal", string.Join(",", wb.Prefs.FeaturesOff));
        }
        string written = File.ReadAllText(scratch.File);
        Assert.True(written.Contains("\"FeaturesOff\"") && written.Contains("\"sheet_metal\"") && written.Contains("\"print3d\""), written);
        // The program is closed and started again: the next window reads the file, and the sets are off from its first frame.
        string kept = scratch.File + ".kept";
        File.Copy(scratch.File, kept, overwrite: true);
        FeatureSets.TurnAllOn();
        try
        {
            Preferences.FileOverride = kept;
            var (wb, _, session, frame, _) = Make();
            using var _s = session;
            Assert.False(FeatureSets.IsOn("sheet_metal"));
            Assert.False(FeatureSets.IsOn("print3d"));
            Assert.True(FeatureSets.IsOn("drawings"));
            frame(null);
            Assert.False(wb.ToolbarGroups("Design").Any(g => g.Name == "SHEET METAL" || g.Name == "MAKE"), "still off after the restart");
            // A preferences file written before there were feature sets has no such key: everything is on.
            File.WriteAllText(kept, "{ \"Theme\": \"Light\", \"UiScale\": 1, \"RecentFiles\": [] }");
            var (wb2, _, session2, frame2, _) = Make();
            using var _s2 = session2;
            Assert.Equal(0, FeatureSets.Off.Count);
            Assert.Equal(0, wb2.Prefs.FeaturesOff.Count);
            frame2(null);
            Assert.True(wb2.ToolbarGroups("Design").Any(g => g.Name == "SHEET METAL"));
        }
        finally { Preferences.FileOverride = scratch.File; try { File.Delete(kept); } catch (IOException) { } }
    }

    [Test]
    public static void ASetThePlatformCannotRunIsGreyedWithThePlatformsReason()
    {
        using var scratch = new Scratch();
        var (wb, ui, session, frame, click) = Make();
        using var _s = session;
        var before = PlatformLimits.Unavailable;
        // As the page says it: it has no slicer to send bodies to.
        PlatformLimits.Unavailable = op => op == "export.3d_print" ? "A page in a browser cannot start a slicer. Export an STL or 3MF and open it there." : null;
        try
        {
            var rows = FeaturesUi.Rows();
            var print = rows.Single(r => r.Set.Id == "print3d");
            Assert.False(print.On, "its box is not ticked");
            Assert.Equal("A page in a browser cannot start a slicer. Export an STL or 3MF and open it there.", print.Unavailable);
            Assert.True(rows.Where(r => r.Set.Id != "print3d").All(r => r.Unavailable == null && r.On), "the others are as ever");
            // A click on the greyed box does nothing.
            wb.Call("wm.features");
            frame(null); frame(null);
            var box = Reach(ui, frame, "print3d");
            click(box.X + 8, box.CenterY);
            Assert.True(FeatureSets.IsOn("print3d"), "nothing was switched");
            Assert.Equal(0, FeatureSets.Off.Count);
            // (The same click on a row that is not greyed does switch: the click lands where the boxes are.)
            box = Reach(ui, frame, "route_pipe");
            click(box.X + 8, box.CenterY);
            Assert.False(FeatureSets.IsOn("route_pipe"));
        }
        finally { PlatformLimits.Unavailable = before; }
        Assert.True(FeaturesUi.Rows().Single(r => r.Set.Id == "print3d") is { On: true, Unavailable: null });
    }
}
