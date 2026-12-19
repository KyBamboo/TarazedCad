using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Session;
using TarazedCad.Testing;

/// <summary>
/// Settings > Features in the core: a feature set that is switched off puts its tools away and nothing else.
///   Every command of the set, reached directly or by a line typed in the Console, answers "X is turned off:
///   Settings > Features." and does nothing: refused, never an exception.
///   A design made with the set still builds from its script, with the same features and the same volume to the
///   last digit; it saves, opens again, and an existing feature of the set can still be changed.
///   Opening such a design says so in one line and switches nothing on.
///   The core's own commands (box, sketch, save, components) are in no set.
/// </summary>
public static class FeatureSetsTests
{
    private static string Sample(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "samples", name))) return Path.Combine(d.FullName, "samples", name);
        throw new FileNotFoundException("samples/" + name);
    }

    /// <summary>Builds a sample from its script in a scratch folder (it may write a DXF or a PDF beside itself).</summary>
    private static CadSession Build(string sample)
    {
        var s = new CadSession(Kernels.All().Last().Create());
        string old = Directory.GetCurrentDirectory();
        string tmp = Path.Combine(Path.GetTempPath(), "tarazed_feature_sets"); Directory.CreateDirectory(tmp);
        Directory.SetCurrentDirectory(tmp);
        try
        {
            var output = new ConsoleInterpreter(s).ExecuteScript(File.ReadAllText(Sample(sample)));
            Assert.False(output.Contains("Error"), output);
            Assert.False(output.Contains("turned off"), output);
        }
        finally { Directory.SetCurrentDirectory(old); }
        Assert.Empty(s.Doc.Features.Where(f => f.Health is FeatureHealth.Error or FeatureHealth.Warning).Select(f => $"{f.Name}: {f.HealthMessage}"));
        return s;
    }

    private static double Volume(CadSession s) => s.State.Bodies.Where(b => b.Shape != null).Sum(b => s.Kernel.MassProperties(b.Shape!).Volume);

    [Test]
    public static void EverythingIsOnByDefaultAndTheCoreIsInNoSet()
    {
        Assert.Equal(0, FeatureSets.Off.Count);
        Assert.Equal(9, FeatureSets.BuiltIn.Count);
        foreach (var set in FeatureSets.BuiltIn) Assert.True(FeatureSets.IsOn(set.Id), set.Id);
        foreach (var op in new[] { "feature.box", "feature.extrude", "feature.fillet", "sketch.line", "wm.save", "wm.open", "wm.open_sample", "component.new", "timeline.edit_feature",
                     "timeline.set_property", "inspect.measure", "export.file", "body.decal", "prefs.feature", "ed.undo" })
            Assert.True(FeatureSets.OwnerOf(op) == null, op + " is the core's");
        Assert.Equal("sheet_metal", FeatureSets.OwnerOf("feature.sheet_edge_flange")?.Id);
        Assert.Equal("sheet_metal", FeatureSets.OwnerOf("sheet.rule")?.Id);
        Assert.Equal("sheet_metal", FeatureSets.OwnerOf("export.flat_pattern")?.Id);
        Assert.Equal("joints", FeatureSets.OwnerOf("assembly.drive_joint")?.Id);
        Assert.Equal("hardware", FeatureSets.OwnerOf("feature.thread")?.Id);
        Assert.Equal("configurations", FeatureSets.OwnerOf("config.add")?.Id);
        // No command is in two sets, and every command a set names by its exact id is a command the core has.
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        foreach (var op in OperatorRegistry.All)
            Assert.True(FeatureSets.BuiltIn.Count(set => set.Owns(op.IdName)) <= 1, op.IdName + " is in more than one set");
        var uiOwn = new[] { "view3d.motion", "view3d.explode_tool", "wm.configurations" };   // registered by the window
        foreach (var set in FeatureSets.BuiltIn)
            foreach (var op in set.Operators.Where(o => !uiOwn.Contains(o)))
                Assert.True(OperatorRegistry.Find(op) != null, $"{set.Id} names {op}, which is no command");
        Assert.Equal("Sheet Metal is turned off: Settings > Features.", FeatureSets.Message(FeatureSets.Find("sheet_metal")!));
        Assert.Equal("sheet_metal", FeatureSets.Find("Sheet Metal")?.Id, "found by name too");
        Assert.True(FeatureSets.WhyOff("feature.sheet_flange") == null);
    }

    [Test]
    public static void ASetThatIsOffRefusesItsCommandsAndTheDesignStillBuildsTheSame()
    {
        if (SampleLibrary.Directory == null) return;   // running outside the repository / package
        double volumeOn; int featuresOn, bodiesOn;
        using (var on = Build("sheet_tray.apxs")) { volumeOn = Volume(on); featuresOn = on.Doc.Features.Count; bodiesOn = on.State.Bodies.Count; }
        Assert.True(FeatureSets.Set("sheet_metal", false));
        try
        {
            // The sample is the design's own making: it builds with the set off, to the same volume exactly.
            using var s = Build("sheet_tray.apxs");
            Assert.Equal(featuresOn, s.Doc.Features.Count);
            Assert.Equal(bodiesOn, s.State.Bodies.Count);
            Assert.Equal(volumeOn, Volume(s), "the same volume to the last digit");
            Assert.Equal("This design uses Sheet Metal, which is turned off in Settings > Features.", s.OffSetsNote());

            // Every command of the set says that it is off and does nothing. None throws.
            var said = new List<(ReportLevel Level, string Message)>();
            s.Reported += (l, m) => said.Add((l, m));
            var set = FeatureSets.Find("sheet_metal")!;
            int tried = 0;
            foreach (var op in OperatorRegistry.All.Where(o => set.Owns(o.IdName)).ToList())
            {
                said.Clear();
                int before = s.Doc.Features.Count;
                Assert.Equal(OpStatus.Cancelled, s.Call(op.IdName), op.IdName);
                Assert.Equal(OpStatus.Cancelled, s.Call(op.IdName, invoke: true), op.IdName + " (invoked)");
                Assert.True(said.Count == 2 && said.All(x => x.Level == ReportLevel.Warning && x.Message == "Sheet Metal is turned off: Settings > Features."), op.IdName + ": " + string.Join(" | ", said));
                Assert.Equal(before, s.Doc.Features.Count);
                tried++;
            }
            Assert.True(tried >= 12, $"rule, the flanges, bend, hem, unfold, refold, flat pattern, its DXF: {tried}");
            // A line typed in the Console is a user asking: refused the same way.
            said.Clear();
            new ConsoleInterpreter(s).Execute("ops.sheet.rule(name=\"Thin\", thickness=0.5)");
            Assert.True(said.Any(x => x.Message == "Sheet Metal is turned off: Settings > Features."), string.Join(" | ", said));
            Assert.False(s.Doc.SheetMetalRules.Any(r => r.Name == "Thin"), "nothing was made");
            // The core's own commands go on as ever.
            Assert.Equal(OpStatus.Finished, s.Call("feature.box", new Dictionary<string, object?> { ["name"] = "Block" }));
            Assert.Equal(OpStatus.Finished, s.Call("ed.undo"));

            // An existing feature of the set can still be changed, and the design rebuilds.
            Assert.Equal(OpStatus.Finished, s.Call("timeline.set_property", new Dictionary<string, object?> { ["feature"] = "End Walls", ["property"] = "height", ["value"] = "30" }));
            Assert.Empty(s.Doc.Features.Where(f => f.Health is FeatureHealth.Error).Select(f => $"{f.Name}: {f.HealthMessage}"));
            Assert.True(Math.Abs(Volume(s) - volumeOn) > 1, "the end walls grew");
            Assert.Equal(OpStatus.Finished, s.Call("ed.undo"));
            Assert.Equal(volumeOn, Volume(s));

            // It saves and opens again, whole; opening says the one line and switches nothing on.
            string file = Path.Combine(Path.GetTempPath(), "tarazed_feature_sets", "tray_off.apx");
            s.Save(file);
            using var again = new CadSession(Kernels.All().Last().Create());
            var notes = new List<string>();
            again.Reported += (_, m) => notes.Add(m);
            again.Open(file);
            Assert.Equal(featuresOn, again.Doc.Features.Count);
            Assert.Near(volumeOn, Volume(again), 1e-6);
            Assert.Empty(again.Doc.Features.Where(f => f.Health is FeatureHealth.Error or FeatureHealth.Warning).Select(f => $"{f.Name}: {f.HealthMessage}"));
            Assert.True(notes.Contains("This design uses Sheet Metal, which is turned off in Settings > Features."), string.Join(" | ", notes));
            Assert.False(FeatureSets.IsOn("sheet_metal"), "opening the design did not switch the set on");
        }
        finally { FeatureSets.TurnAllOn(); }
        Assert.Equal(0, FeatureSets.Off.Count);
        // On again: the command is taken as before, and a design says nothing.
        using var back = Build("sheet_tray.apxs");
        Assert.True(back.OffSetsNote() == null);
        Assert.Equal(volumeOn, Volume(back));
    }

    [Test]
    public static void WithDrawingsOffTheHouseStillBuildsItsSheets()
    {
        if (SampleLibrary.Directory == null) return;
        int sheetsOn, viewsOn; double volumeOn;
        using (var on = Build("house.apxs")) { sheetsOn = on.Doc.Drawing.Sheets.Count; viewsOn = on.Doc.Drawing.Sheets.Sum(x => x.Views.Count); volumeOn = Volume(on); }
        Assert.True(sheetsOn > 0 && viewsOn > 0, "the house has drawing sheets");
        FeatureSets.Set("drawings", false);
        try
        {
            using var s = Build("house.apxs");
            Assert.Equal(sheetsOn, s.Doc.Drawing.Sheets.Count);
            Assert.Equal(viewsOn, s.Doc.Drawing.Sheets.Sum(x => x.Views.Count));
            Assert.Equal(volumeOn, Volume(s));
            var said = new List<string>();
            s.Reported += (_, m) => said.Add(m);
            Assert.Equal(OpStatus.Cancelled, s.Call("drawing.new_sheet"));
            Assert.Equal("Drawings is turned off: Settings > Features.", said.Last());
            Assert.Equal(sheetsOn, s.Doc.Drawing.Sheets.Count);
        }
        finally { FeatureSets.TurnAllOn(); }
    }

    [Test]
    public static void TheCommandSwitchesASetAndAll()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        var said = new List<(ReportLevel Level, string Message)>();
        s.Reported += (l, m) => said.Add((l, m));
        int changes = 0;
        Action count = () => changes++;
        FeatureSets.Changed += count;
        try
        {
            Assert.Equal(OpStatus.Finished, s.Call("prefs.feature", new Dictionary<string, object?> { ["id"] = "route_pipe", ["on"] = false }));
            Assert.Equal("Route Pipe is off.", said.Last().Message);
            Assert.True(changes > 0, "listeners are told");
            Assert.Equal("route_pipe", string.Join(",", FeatureSets.Off));
            Assert.Equal(OpStatus.Cancelled, s.Call("feature.route_pipe"));
            // By its name, as the list shows it.
            Assert.Equal(OpStatus.Finished, s.Call("prefs.feature", new Dictionary<string, object?> { ["id"] = "Route Pipe", ["on"] = true }));
            Assert.Equal(0, FeatureSets.Off.Count);
            // A name that is no set is refused with the list of what there is.
            Assert.Equal(OpStatus.Cancelled, s.Call("prefs.feature", new Dictionary<string, object?> { ["id"] = "warp_drive", ["on"] = false }));
            Assert.True(said.Last().Level == ReportLevel.Error && said.Last().Message.Contains("sheet_metal") && said.Last().Message.Contains("print3d"), said.Last().Message);
            Assert.Equal(0, FeatureSets.Off.Count);
            // All off, all on. The command that switches them is the core's and is never off itself.
            Assert.Equal(OpStatus.Finished, s.Call("prefs.feature", new Dictionary<string, object?> { ["id"] = "all", ["on"] = false }));
            Assert.Equal(FeatureSets.All.Count, FeatureSets.Off.Count);
            Assert.Equal(OpStatus.Cancelled, s.Call("export.3d_print"));
            Assert.Equal(OpStatus.Finished, s.Call("prefs.feature", new Dictionary<string, object?> { ["id"] = "all", ["on"] = true }));
            Assert.Equal(0, FeatureSets.Off.Count);
            // From a script, as a line.
            new ConsoleInterpreter(s).Execute("ops.prefs.feature(id=\"hardware\", on=False)");
            Assert.False(FeatureSets.IsOn("hardware"));
        }
        finally { FeatureSets.Changed -= count; FeatureSets.TurnAllOn(); }
    }
}
