using System.Collections.Concurrent;
using FlowLab;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Session;
using TarazedCad.Flow;
using TarazedCad.Testing;

namespace TarazedCad.FlowLab.Tests;

/// <summary>
/// The Flow workspace, run through a session as the window runs it: the workspace and its feature set, both studies
/// made by script, a run stored in the design and kept by save and open, the mark when the design changes, and a run
/// in the background stopped part way.
/// </summary>
public static class WorkspaceTests
{
    private static readonly object Loaded = AddonLoader.LoadAssembly(typeof(FlowAddon).Assembly.Location);

    internal static CadSession Session()
    {
        _ = Loaded;
        return new CadSession(KernelFactory.Create(KernelChoice.TarazedOnly, out _));
    }

    private static void Ok(OpStatus st, CadSession s, string what)
    {
        Assert.True(st == OpStatus.Finished, $"{what}: {st} ({s.Journal.Entries.LastOrDefault()?.Message})");
        foreach (var f in s.Doc.Features) Assert.True(f.Health != FeatureHealth.Error, $"{what}: {f.Name} failed: {f.HealthMessage}");
    }

    // A 60 x 30 x 30 block with a 10 mm bore straight through it along X.
    internal static void Block(CadSession s)
    {
        Ok(s.Call("feature.box", new { length = "60 mm", width = "30 mm", height = "30 mm", name = "Block" }), s, "block");
        Ok(s.Call("feature.route_pipe", new { points = "-35 0 15\n35 0 15", operation = "Cut", section = "Round", size = "10 mm" }), s, "bore");
    }

    private static PipeFlowFeature Pipe(CadSession s, int budget = 12_000)
    {
        Ok(s.Call("feature.flow_pipe", new { inlet_side = "MinusX", outlet_side = "PlusX", given = "Speed", speed = 0.004, cell_budget = budget, name = "Bore" }), s, "pipe flow");
        return s.Doc.Features.OfType<PipeFlowFeature>().Single();
    }

    [Test]
    public static void TheWorkspaceIsThereAndItsFeatureSetHidesIt()
    {
        _ = Loaded;
        Assert.True(UiRegistry.FindWorkspace("Flow") is { Lane: "flow" }, "the Flow workspace");
        var set = FeatureSets.Find("Flow Simulation");
        Assert.True(set != null, "a feature set named Flow Simulation");
        Assert.Equal("addon:FlowLab", set!.Id);
        Assert.True(FeatureSets.WorkspaceOn("Flow"), "on to start with");
        FeatureSets.Set(set.Id, false);
        try
        {
            Assert.True(!FeatureSets.WorkspaceOn("Flow"), "off hides the workspace");
            Assert.True(FeatureSets.WhyOff("flow.run") is { } why && why.Contains("Flow Simulation"), "its commands say why");
        }
        finally { FeatureSets.Set(set.Id, true); }
        Assert.True(FeatureSets.WorkspaceOn("Flow"), "back on");
    }

    [Test]
    public static void BothStudiesAreMadeByScript()
    {
        using var s = Session();
        Block(s);
        var pipe = Pipe(s);
        Ok(s.Call("feature.flow_wind_tunnel", new { speed = 5.0, direction = "PlusY", cell_budget = 30_000, name = "Tunnel" }), s, "wind tunnel");
        var tunnel = s.Doc.Features.OfType<WindTunnelFeature>().Single();
        Assert.Equal("flow", pipe.Lane);
        Assert.Equal("flow", tunnel.Lane);
        Assert.True(pipe.Setup is PipeFlowSetup && tunnel.Setup is WindTunnelSetup, "both set up from the design");
        Assert.Equal(StudyResultState.NotRun, pipe.ResultState);
        Assert.Equal("flow_stale", pipe.MarkIcon);
        Assert.True(pipe.MarkTip!.Contains("not run yet"), pipe.MarkTip);
        // A study that cannot be worked out says why in a plain sentence when Run is asked (no pop-up).
        Ok(s.Call("feature.flow_pipe", new { inlet_side = "MinusX", outlet_side = "MinusX", name = "Same" }), s, "same side made");
        var st = s.Call("flow.run", new { study = "Same", wait = true });
        var said = s.Journal.Entries.LastOrDefault()?.Message ?? "";
        Console.WriteLine($"    {st}: {said}");
        Assert.True(st != OpStatus.Finished && said.Contains("same opening"), said);
    }

    [Test]
    public static void ARunIsStoredAndKeptBySaveAndOpen()
    {
        string path = Path.Combine(Path.GetTempPath(), $"flow-{Guid.NewGuid():N}.apx");
        try
        {
            string key;
            double drop;
            using (var s = Session())
            {
                Block(s);
                var pipe = Pipe(s);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Ok(s.Call("flow.run", new { study = "Bore", wait = true }), s, "run");
                pipe = s.Doc.Features.OfType<PipeFlowFeature>().Single();
                Assert.Equal(StudyResultState.UpToDate, pipe.ResultState);
                Assert.True(pipe.MarkIcon == null, "no mark once up to date");
                var r = pipe.Result!;
                drop = r.Number(FlowNumbers.PressureDrop);
                key = pipe.CurrentKey!;
                Console.WriteLine($"    {r.Count} fluid cells, {FlowSummary.Numbers(r)} ({FlowSummary.State(r)}, {sw.Elapsed.TotalSeconds:0.0} s)");
                Assert.True(drop > 0, "a pressure drop");
                // Drawn: a section, streamlines.
                var drawn = s.State.Bodies.Where(b => b.CreatedBy == pipe.Id).Select(b => b.SourceName ?? "").ToList();
                Assert.True(drawn.Any(n => n.Contains("section")) && drawn.Any(n => n.Contains("streamlines")), string.Join(", ", drawn));
                s.Save(path);
            }
            using (var t = Session())
            {
                t.Open(path);
                var pipe = t.Doc.Features.OfType<PipeFlowFeature>().Single();
                Assert.Equal(StudyResultState.UpToDate, pipe.ResultState);
                Assert.Equal(key, pipe.CurrentKey!);
                Assert.Equal(drop, pipe.Result!.Number(FlowNumbers.PressureDrop));
            }
        }
        finally { File.Delete(path); }
    }

    [Test]
    public static void ChangingTheDesignMarksTheResultOutOfDate()
    {
        using var s = Session();
        Block(s);
        Pipe(s, 8_000);
        Ok(s.Call("flow.run", new { study = "Bore", wait = true }), s, "run");
        var box = s.Doc.Features.First(f => f.Name == "Block");
        Ok(s.Call("timeline.set_property", new { feature = box.Id, property = "height", value = "34 mm" }), s, "taller block");
        var pipe = s.Doc.Features.OfType<PipeFlowFeature>().Single();
        Assert.Equal(StudyResultState.OutOfDate, pipe.ResultState);
        Assert.Equal("flow_stale", pipe.MarkIcon);
        Assert.Equal("out of date — Run again", pipe.MarkTip);
        Assert.True(s.State.Bodies.Any(b => b.CreatedBy == pipe.Id), "the old result stays drawn");
        // A display setting is not part of the key: hiding the streamlines leaves it out of date, not more so.
        Ok(s.Call("flow.toggle_streamlines", new { study = "Bore" }), s, "streamlines off");
        Assert.Equal(StudyResultState.OutOfDate, s.Doc.Features.OfType<PipeFlowFeature>().Single().ResultState);
    }

    /// <summary>A host that keeps what is posted to it until the test hands it over (the window's thread, in a test).</summary>
    private sealed class PostingHost : IUiHost
    {
        public readonly ConcurrentQueue<Action> Posted = new();
        public readonly List<string> Said = new();
        public void Report(ReportLevel level, string message) { lock (Said) Said.Add(message); }
        public void ShowFeatureDialog(FeatureEditSession session) { }
        public void EnterSketch(string sketchFeatureId) { }
        public void ExitSketch() { }
        public string? PickFile(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName = null) => null;
        public void Redraw() { }
        public void Post(Action action) => Posted.Enqueue(action);
        public int Pump() { int n = 0; while (Posted.TryDequeue(out var a)) { a(); n++; } return n; }
    }

    [Test]
    public static void ARunInTheBackgroundShowsProgressAndStopKeepsWhatItHas()
    {
        using var s = Session();
        var host = new PostingHost();
        Block(s);
        Pipe(s, 60_000);
        s.Ui = host;
        var old = FlowJobs.PreviewEvery;
        FlowJobs.PreviewEvery = 1;
        try
        {
            Ok(s.Call("flow.run", new { study = "Bore" }), s, "run in the background");
            var pipe = s.Doc.Features.OfType<PipeFlowFeature>().Single();
            Assert.True(pipe.Running != null, "running");
            Thread.Sleep(2500);
            host.Pump();
            pipe = s.Doc.Features.OfType<PipeFlowFeature>().Single();
            Assert.True(pipe.Running is > 0 and < 1, $"progress {pipe.Running}");
            Assert.True(pipe.Busy == pipe.Running, "the timeline's bar");
            Assert.True(pipe.Result != null, "a preview is drawn while it runs");
            Assert.Equal(RunState.Running, pipe.Result!.State);
            Ok(s.Call("flow.stop", new { study = "Bore" }), s, "stop");
            Assert.True(FlowJobs.Wait(s, pipe.Id, TimeSpan.FromSeconds(30)), "the run ends");
            host.Pump();
            pipe = s.Doc.Features.OfType<PipeFlowFeature>().Single();
            Assert.True(pipe.Running == null, "no longer running");
            Assert.Equal(RunState.Stopped, pipe.Result!.State);
            Assert.True(pipe.Result.Notes.Any(n => n.StartsWith("Stopped after")), string.Join(" | ", pipe.Result.Notes));
            Assert.True(s.IsDirty, "the design needs saving");
            Console.WriteLine($"    stopped after {pipe.Result.Number(FlowNumbers.Steps):0} steps; said: {host.Said.LastOrDefault()}");
        }
        finally { FlowJobs.PreviewEvery = old; s.Ui = null; }
    }

    [Test]
    public static void ARunWhoseDesignIsClosedStopsByItself()
    {
        var s = Session();
        var host = new PostingHost();
        Block(s);
        Pipe(s, 60_000);
        s.Ui = host;
        Ok(s.Call("flow.run", new { study = "Bore" }), s, "run in the background");
        var id = s.Doc.Features.OfType<PipeFlowFeature>().Single().Id;
        Thread.Sleep(500);
        s.Dispose();
        Assert.True(FlowJobs.Wait(s, id, TimeSpan.FromSeconds(30)), "the run ends when its design is closed");
        int before = s.Doc.Attachments.Count;
        host.Pump();
        Assert.Equal(before, s.Doc.Attachments.Count, "nothing handed to a closed design");
    }

    // A design holding flow studies opened where the add-on is not (the browser version): the study is kept aside,
    // the rest opens, and saving there writes the study back unchanged with its stored result.
    [Test]
    public static void ADesignWithStudiesOpensWithoutTheAddonAndKeepsThem()
    {
        string path = Path.Combine(Path.GetTempPath(), $"flow-{Guid.NewGuid():N}.apx");
        string again = Path.Combine(Path.GetTempPath(), $"flow-{Guid.NewGuid():N}.apx");
        try
        {
            string studyJson, key;
            double drop;
            using (var s = Session())
            {
                Block(s);
                Pipe(s, 8_000);
                Ok(s.Call("flow.run", new { study = "Bore", wait = true }), s, "run");
                var pipe = s.Doc.Features.OfType<PipeFlowFeature>().Single();
                studyJson = TarazedCad.Core.Serialization.Json.Serialize<Feature>(pipe, compact: true);
                key = pipe.CurrentKey!; drop = pipe.Result!.Number(FlowNumbers.PressureDrop);
                s.Save(path);
            }
            // Read as a program without FlowLab would: its feature kinds unknown.
            var contents = ApxArchive.ReadWithout(path, new[] { "flow_pipe", "flow_wind_tunnel" });
            Assert.Equal(1, contents.LeftOut.Count);
            Assert.Equal("Bore", contents.LeftOut[0].Name);
            Assert.True(contents.Document.Features.All(f => f is not FlowStudyFeature), "the study is not among the features worked out");
            Assert.True(contents.Document.Features.Any(f => f.Name == "Block"), "the design is there");
            Assert.Equal(1, contents.Document.Kept.Count);
            Console.WriteLine("    " + CadSession.KeptNote(contents.LeftOut.Select(l => l.Name).ToList()));
            // A change made there (the block made taller), then saved there.
            var box = contents.Document.Features.First(f => f.Name == "Block");
            TarazedCad.Core.Rna.RnaStruct.For(box.GetType()).Properties.First(p => p.Name == "Height").Set(box, (TarazedCad.Core.Expressions.Expr)"34 mm");
            ApxArchive.Write(again, contents.Document, new HistoryStore(), new Journal(), null);
            // Read back with the add-on: the study is back, the same as it was, with its result; the change is there.
            using var t = Session();
            t.Open(again);
            var back = t.Doc.Features.OfType<PipeFlowFeature>().Single();
            Assert.Equal(studyJson, TarazedCad.Core.Serialization.Json.Serialize<Feature>(back, compact: true));
            Assert.Equal(t.Doc.Features.Count - 1, t.Doc.IndexOf(back.Id), "in its place: last, in the Flow lane");
            Assert.Equal(drop, back.Result!.Number(FlowNumbers.PressureDrop));
            Assert.Equal(StudyResultState.OutOfDate, back.ResultState);     // the block changed while it was away
            Assert.True(t.Doc.Features.Any(f => f.Name == "Block"), "the design");
        }
        finally { File.Delete(path); File.Delete(again); }
    }
}
