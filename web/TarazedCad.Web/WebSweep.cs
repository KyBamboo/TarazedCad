using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices.JavaScript;
using System.Text;
using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.UI.Screen;

namespace TarazedCad.Web;

/// <summary>
/// The sweep: a test's way of trying every command the interface offers, in one page load (the page asks for it
/// only under ?test=1; see worker.js). "list" names everything registered: operators, menus, toolbars, workspaces,
/// panels, shortcuts. "run &lt;id&gt;" starts one operator the way a menu click does, on the sample design as it
/// was first built, with something suitable selected, and says in one line what happened: it ran, it opened a
/// dialog, it asked for a file, it refused with a message, or it threw. Nothing here is reached by a visitor.
/// </summary>
public static partial class WebHost
{
    /// <summary>True while the sweep runs: file pickers and questions are answered here, not shown by the page.</summary>
    private static bool _sweeping;
    private static readonly List<string> SweepSaid = new();
    private static bool _sweepTouched = true;                    // the design may differ from the sample as built
    private static string _sweepSample = "rocket";
    private static bool _sweepHooked;

    [JSExport]
    internal static string Sweep(string command)
    {
        if (_wb == null || _session == null) return "not ready";
        if (command == "list") return SweepList();
        if (command.StartsWith("run ", StringComparison.Ordinal)) return SweepRun(command[4..].Trim());
        // "picture": where the Render workspace's picture stands (the render in slices). "picture full|quick|cancel": the answer to its question.
        if (command == "picture")
        {
            var v = _wb.RenderView;
            return FormattableString.Invariant($"{v.StatusText}|fraction={v.SlicedFraction:F3}|sliced={v.IsSliced}|asking={v.IsAsking}|question={v.QuestionText?.Line}/{v.QuestionText?.Quick}|image={(v.LastImage is { } i ? i.Width + "x" + i.Height : "none")}|slices={_slices}|in slices={_sliceSeconds:F2} s|longest={_sliceLongest * 1000:F0} ms|last={_sliceLast:F2} s|frames={_framesDrawn + _framesAfter}");
        }
        if (command.StartsWith("picture ", StringComparison.Ordinal))
        {
            var v = _wb.RenderView;
            if (command.EndsWith("cancel", StringComparison.Ordinal)) v.AnswerCancel(); else v.Answer(asAsked: command.EndsWith("full", StringComparison.Ordinal));
            _wb.RequestRedraw(); RequestFrame();
            return "answered";
        }
        if (command.StartsWith("render ", StringComparison.Ordinal)) return SweepRender(command[7..].Split(' '));
        // "fault n": the next n frames throw while being drawn (what a mistake in a panel would do).
        if (command.StartsWith("fault ", StringComparison.Ordinal)) { _testFaults = int.Parse(command[6..], CultureInfo.InvariantCulture); _wb.RequestRedraw(); RequestFrame(); return "the next " + _testFaults + " frames throw"; }
        // "console <line>": a line as typed into the Console. "said": what the status line was last told.
        if (command.StartsWith("console ", StringComparison.Ordinal)) return SweepConsole(command[8..]);
        if (command == "said") return _lastSaid;
        // "readfile <path>": a file in the page's own folders, as base64 (a test takes a design saved here to the desktop).
        if (command.StartsWith("readfile ", StringComparison.Ordinal)) { var f = command[9..].Trim(); return File.Exists(f) ? Convert.ToBase64String(File.ReadAllBytes(f)) : "no file " + f; }
        // "flow": each flow study as it stands (WebFlow.cs). "flowbench cells seconds": the flow solver's speed in this page.
        if (command == "flow") return SweepFlow();
        if (command.StartsWith("flowbench", StringComparison.Ordinal)) return SweepFlowBench(command.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray());
        // "features": Settings > Features as it stands: what is off, the Design toolbar's groups as drawn, and each
        // row of the list (id, ticked or not, where its box was last drawn, the platform's reason when greyed).
        if (command == "features")
        {
            var rows = UI.Editors.FeaturesUi.Rows().Select(r => FormattableString.Invariant(
                $"{r.Set.Id}:{(r.On ? "on" : "off")}:{(UI.Editors.FeaturesUi.Drawn.TryGetValue(r.Set.Id, out var at) ? FormattableString.Invariant($"{at.X + 8:F0},{at.CenterY:F0}") : "-")}{(r.Unavailable != null ? ":" + r.Unavailable : "")}"));
            string all = UI.Editors.FeaturesUi.Drawn.TryGetValue("all", out var b) ? FormattableString.Invariant($"{b.CenterX:F0},{b.CenterY:F0}") : "-";
            return $"off={string.Join(",", FeatureSets.Off)}|workspace={_wb.Workspace}|groups={string.Join(",", _wb.ToolbarGroups("Design").Select(g => g.Name))}|all={all}|{string.Join("|", rows)}";
        }
        // "viewcube": the 3D view's corner as it stands: the shape and the box under the pointer as the preferences
        // have them, where the shape was last drawn (centre and half-size), how much of the box shows, the view named
        // under the pointer, and the direction the 3D view looks from.
        if (command == "viewcube")
        {
            var cube = _view3d!.Cube; var eye = _view3d.Camera.Back;
            return FormattableString.Invariant(
                $"shape={_wb.Prefs.ViewCube}|box_on_hover={(_wb.Prefs.ViewCubeBoxOnHover ? "on" : "off")}|centre={cube.Drawn.Centre.X:F0},{cube.Drawn.Centre.Y:F0}|half={cube.Drawn.HalfSize:F0}|box_shown={cube.BoxShown:F2}|hover={cube.HoverView ?? "-"}|eye={eye.X:F3},{eye.Y:F3},{eye.Z:F3}");
        }
        // "memory": what the program holds, in megabytes, after a collection.
        if (command == "memory") { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); return FormattableString.Invariant($"{GC.GetTotalMemory(true) / 1e6:F1} MB managed"); }
        return "unknown: " + command;
    }

    /// <summary>The path tracer on the CPU, in one go: "render W H samples [device]". Says how long it took, or what it threw.</summary>
    private static string SweepRender(string[] a)
    {
        var session = _session!;
        var settings = Core.RenderBridge.RenderService.Settings(session.Doc.Render);
        settings.Width = int.Parse(a[0]); settings.Height = int.Parse(a[1]); settings.SamplesPerPixel = int.Parse(a[2]);
        settings.Device = a.Length > 3 && a[3] == "auto" ? Rendering.RenderDevice.Auto : Rendering.RenderDevice.Cpu;
        var clock = Stopwatch.StartNew();
        try
        {
            var scene = Core.RenderBridge.RenderService.ViewScene(session, _view3d!.RenderCamera(settings.Width / (double)settings.Height));
            double built = clock.Elapsed.TotalSeconds;
            using var tracer = new Rendering.PathTracer(scene, settings);
            double prepared = clock.Elapsed.TotalSeconds;
            int passes = 0;
            tracer.RenderProgressive((image, progress) => passes++, CancellationToken.None);
            return FormattableString.Invariant($"rendered {settings.Width}x{settings.Height} {settings.SamplesPerPixel} spp on {tracer.Device}: scene {built:F2} s, prepared {prepared - built:F2} s, traced {clock.Elapsed.TotalSeconds - prepared:F2} s in {passes} passes, {tracer.TriangleCount} triangles, denoise {settings.Denoise}");
        }
        catch (Exception e) { return $"threw {e.GetType().Name}: {e.Message} @ {(e.StackTrace ?? "").Split('\n').Take(3).Aggregate("", (x, y) => x + " | " + y.Trim())}"; }
    }

    private static string SweepList()
    {
        var s = new StringBuilder();
        foreach (var o in OperatorRegistry.All)
            s.Append("op\t").Append(o.IdName).Append('\t').Append(o.Label).Append('\t').Append(o.Shortcut ?? "").Append('\n');
        foreach (string id in UiRegistry.MenuIds.OrderBy(x => x, StringComparer.Ordinal))
            foreach (var m in UiRegistry.Menu(id))
                if (!m.Separator)
                    s.Append("menu\t").Append(id).Append('\t').Append(m.Label).Append('\t').Append(m.OperatorId ?? (m.SubMenu != null ? ">" + m.SubMenu : ""))
                     .Append('\t').Append(m.Args == null ? "" : string.Join(",", m.Args.Select(a => a.Key + "=" + a.Value))).Append('\n');
        foreach (var w in UiRegistry.Workspaces) s.Append("workspace\t").Append(w.Key).Append('\t').Append(w.Label).Append('\n');
        foreach (string w in new[] { "Design", "Render", "Drawing", "Sketch" }.Concat(UiRegistry.Workspaces.Select(x => x.Key)).Distinct())
        {
            foreach (var g in UiRegistry.Toolbar(w))
                s.Append("toolbar\t").Append(w).Append('\t').Append(g.Name).Append('\t').Append(string.Join(" ", g.Operators)).Append('\n');
            foreach (var p in UiRegistry.Panels(w)) s.Append("panel\t").Append(w).Append('\t').Append(p.Key).Append('\t').Append(p.Title).Append('\n');
        }
        foreach (var k in UiRegistry.KeyMap.OrderBy(k => k.Chord, StringComparer.Ordinal))
            s.Append("key\t").Append(k.Chord).Append('\t').Append(k.OperatorId).Append('\t').Append(k.Context).Append('\n');
        s.Append("addons\t").Append(AddonLoader.Addons.Count).Append('\n');
        return s.ToString();
    }

    /// <summary>A line as typed into the Console: what it printed, what was reported meanwhile, how long it took.</summary>
    private static string SweepConsole(string line)
    {
        var reports = new List<string>();
        void Heard(ReportLevel level, string text) => reports.Add($"{level}: {text}");
        var clock = Stopwatch.StartNew();
        _session!.Reported += Heard;
        string said;
        try { said = new Core.Scripting.ConsoleInterpreter(_session).Execute(line); }
        finally { _session.Reported -= Heard; }
        _wb!.RequestRedraw();
        RequestFrame();
        return FormattableString.Invariant($"{said.Trim()} | {string.Join(" / ", reports)} [{clock.Elapsed.TotalSeconds:F1} s]");
    }

    /// <summary>What the host itself last told the status line (a frame given up), for the tests.</summary>
    private static string _lastSaid = "";

    /// <summary>The selections an operator is tried with, in turn, until it says it can run.</summary>
    private static readonly string[] SweepContexts = { "nothing", "body", "face", "edge", "two bodies", "feature", "in a sketch" };

    private static string SweepRun(string id)
    {
        var info = OperatorRegistry.Find(id);
        if (info == null) return "missing\tno such operator";
        var session = _session!;
        var wb = _wb!;
        if (!_sweepHooked)
        {
            _sweepHooked = true;
            session.Reported += (level, text) => { if (_sweeping) SweepSaid.Add($"{level}: {text}"); };
            session.Evaluated += _ => _sweepTouched = true;
            session.DocumentReplaced += () => _sweepTouched = true;
        }
        var clock = Stopwatch.StartNew();
        _sweeping = true;
        // Tried with nothing selected first, then with each selection in turn until it does more than refuse:
        // what is reported is the best it did (a finished run or a complete dialog over a dialog that still
        // wants input, over a refusal), and with what selected.
        string context = "nothing", outcome = "";
        int best = -1;
        foreach (string c in SweepContexts)
        {
            bool sketchOp = id.StartsWith("sketch.", StringComparison.Ordinal) || id == "select.text";
            if (c == "in a sketch" && !sketchOp) continue;
            string said;
            int rank;
            try { rank = SweepOnce(id, info, c, out said); }
            catch (Exception e)
            {
                rank = 9;
                said = $"threw\t{e.GetType().Name}: {e.Message} @ {(e.StackTrace ?? "").Split('\n').FirstOrDefault()?.Trim()}";
                _sweepTouched = true;
            }
            // Whatever it opened is put away again, as Escape and a click elsewhere would.
            try { SweepPutAway(); } catch (Exception e) { rank = 9; said = $"threw\tputting away: {e.GetType().Name}: {e.Message}"; _sweepTouched = true; }
            if (rank > best) { best = rank; outcome = said; context = c; }
            if (best >= 3) break;
        }
        _sweeping = false;
        return FormattableString.Invariant($"{outcome.Replace('\n', ' ')}\t{context}\t{clock.Elapsed.TotalMilliseconds:F0}");
    }

    /// <summary>One try with one selection. Returns how far it got: 1 refused, 2 a dialog that wants more, 3 it did something.</summary>
    private static int SweepOnce(string id, OperatorInfo info, string context, out string outcome)
    {
        var session = _session!;
        var wb = _wb!;
        SweepFresh();
        // The workspace its tools live in, then the selection.
        wb.Workspace = info.Category == "drawing" ? Workspace.Drawing : info.Category == "render" ? Workspace.Render : Workspace.Design;
        SweepSelect(context);
        SweepSaid.Clear();
        var probe = OperatorRegistry.Create(id);
        if (!probe.Poll(new OpContext(session)))
        {
            string refusal = probe.PollMessage ?? "";
            wb.Call(id, null, invoke: true);                     // (as a click would: the refusal is what the status line shows)
            outcome = "refused\t" + (SweepSaid.Count > 0 ? string.Join(" / ", SweepSaid) : refusal.Length > 0 ? refusal : "(no message)");
            return 1;
        }
        int features = session.Doc.Features.Count;
        var workspace = wb.Workspace;
        bool ok = wb.Call(id, null, invoke: true);
        var notes = new List<string>();
        int rank = 3;
        for (int i = 0; i < 3; i++) Frame();
        SweepSettle();
        if (session.ActiveEdit is { } edit)
        {
            // A feature's dialog: what it says is missing, then OK as the button would.
            string missing = edit.Message ?? "";
            notes.Add($"\"{edit.Title}\"" + (missing.Length > 0 ? $" wants: {missing}" : ""));
            if (missing.Length > 0) rank = 2;
            SweepSaid.Clear();
            var feature = edit.Feature;
            try
            {
                edit.Commit();
                notes.Add(edit.IsOpen ? "OK kept it open" : session.Doc.Features.Count > features ? "OK added the feature" : "OK closed it");
                if (!edit.IsOpen && feature.Health == FeatureHealth.Error) { notes.Add("the feature failed: " + feature.HealthMessage); rank = Math.Min(rank, 2); }
            }
            catch (Exception e) when (e is FeatureException or InvalidOperationException or ArgumentException) { notes.Add("OK refused: " + e.Message); rank = 2; }
            outcome = "dialog";
        }
        else if (session.ActiveModal != null) outcome = "tool";
        else if (_ui!.HasPopups) outcome = "popup";
        else if (SweepSaid.Any(n => n.StartsWith("saved ", StringComparison.Ordinal))) outcome = "saved";
        else if (SweepSaid.Any(n => n.StartsWith("asks for a file", StringComparison.Ordinal))) outcome = "asks for a file";
        else if (SweepSaid.Any(n => n.StartsWith("asks:", StringComparison.Ordinal))) outcome = "asks";
        else if (ok) outcome = "ran";
        else { outcome = "refused"; rank = 1; }
        if (wb.Workspace != workspace) notes.Add("workspace now " + wb.Workspace);
        if (session.Doc.Features.Count != features && outcome != "dialog") notes.Add($"features {features} -> {session.Doc.Features.Count}");
        notes.AddRange(SweepSaid);
        for (int i = 0; i < 2; i++) Frame();
        outcome += "\t" + string.Join(" / ", notes);
        return rank;
    }

    /// <summary>
    /// A dialog's preview still being worked out between frames (CadSession.Background) is worked out to its end
    /// before the dialog is read and OK pressed, as a visitor would wait for it: the page's own loop works it a slice
    /// at a time between frames, but the sweep is one call long and that loop does not run meanwhile. (Without this
    /// a preview of more than a few hundredths of a second still said "Working it out…" when the sweep read the
    /// dialog, OK only waited for it, and the operator was tried again with every selection.) At most a minute.
    /// </summary>
    private static void SweepSettle()
    {
        var clock = Stopwatch.StartNew();
        while (_session!.Background.Busy && clock.Elapsed.TotalSeconds < 60)
        {
            Core.Session.SlicedWork.Slice(0.040);
            Frame();
        }
    }

    private static void SweepPutAway()
    {
        var session = _session!;
        session.ActiveEdit?.Cancel();
        session.CancelModal();
        for (int i = 0; i < 2; i++)
        {
            Key(true, "Escape", 0, false); Key(false, "Escape", 0, false);
            Frame(); Frame();
        }
        if (session.ActiveSketchId != null) { _wb!.Call("sketch.finish"); _sweepTouched = true; }
        if (_wb!.Workspace != Workspace.Design) _wb.Workspace = Workspace.Design;
    }

    /// <summary>The sample as it was built, if anything has changed it since.</summary>
    private static void SweepFresh()
    {
        if (!_sweepTouched && !_session!.IsDirty) return;
        _session!.Open(Path.Combine(FilesRoot, _sweepSample + ".apx"));
        Frame();
        _wb!.Workspace = Workspace.Design;
        _sweepTouched = false;
    }

    private static void SweepSelect(string what)
    {
        var session = _session!;
        if (session.ActiveSketchId != null && what != "in a sketch") { _wb!.Call("sketch.finish"); _sweepTouched = true; }
        var bodies = session.State.Bodies.ToList();
        string first = bodies.Count > 0 ? bodies[0].Key : "";
        session.Selection.Clear();
        switch (what)
        {
            case "body": if (bodies.Count > 0) session.Selection.Set(new SelItem(SelKind.Body, first)); break;
            case "two bodies": session.Selection.Set(bodies.Take(2).Select(b => new SelItem(SelKind.Body, b.Key)).ToArray()); break;
            case "face":
                session.Call("select.faces", new Dictionary<string, object?> { ["Body"] = first, ["Normal"] = "+Z" });
                if (session.Selection.Count > 1) session.Selection.Set(session.Selection.Items[0]);
                break;
            case "edge":
                session.Call("select.edges", new Dictionary<string, object?> { ["Body"] = first, ["Kind"] = "z" });
                if (session.Selection.Count > 1) session.Selection.Set(session.Selection.Items[0]);
                break;
            case "feature":
                if (session.Doc.Features.Count > 0) session.Selection.Set(new SelItem(SelKind.Feature, session.Doc.Features[^1].Id));
                break;
            case "in a sketch":
                if (session.ActiveSketchId == null && session.Doc.Features.OfType<SketchFeature>().FirstOrDefault() is { } sketch)
                {
                    _wb!.Call("sketch.edit", new() { ["sketch"] = sketch.Id });
                    _sweepTouched = true;
                    Frame();
                }
                break;
        }
    }

    /// <summary>
    /// A file picker during the sweep. To save: the command is given a path at once, so that what it writes can be
    /// weighed (the file stays in the worker; nothing is handed to the page). To open: noted, and left unanswered.
    /// </summary>
    private static bool SweepPick(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, Action<string> chosen)
    {
        if (!save) { SweepSaid.Add($"asks for a file to open: \"{title}\""); return true; }
        string extension = filters.Count > 0 ? filters[0].Pattern.Split(';')[0].Trim().TrimStart('*') : "";
        string name = string.IsNullOrEmpty(defaultName) ? "sweep" + extension : defaultName!;
        if (Path.GetExtension(name).Length == 0) name += extension;
        string folder = Path.Combine(FilesRoot, "sweep");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, Safe(name));
        if (File.Exists(path)) File.Delete(path);
        try { chosen(path); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { SweepSaid.Add("Error: " + e.Message); }
        SweepSaid.Add(File.Exists(path) ? $"saved {name}: {new FileInfo(path).Length} bytes" : $"asked where to save \"{title}\" and wrote nothing");
        if (File.Exists(path)) File.Delete(path);
        return true;
    }
}
