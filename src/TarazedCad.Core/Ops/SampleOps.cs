using TarazedCad.Core.Rna;
using TarazedCad.Core.Scripting;

namespace TarazedCad.Core.Ops;

/// <summary>The sample scripts shipped in the <c>samples</c> folder next to the application.</summary>
public static class SampleLibrary
{
    /// <summary>The samples folder: next to the executable, else in the working directory.</summary>
    public static string? Directory
    {
        get
        {
            foreach (var dir in new[] { Path.Combine(AppContext.BaseDirectory, "samples"), Path.Combine(System.IO.Directory.GetCurrentDirectory(), "samples") })
                if (System.IO.Directory.Exists(dir)) return dir;
            return null;
        }
    }

    /// <summary>Sample scripts (file names), sorted.</summary>
    public static IReadOnlyList<string> Names() => Directory is { } d
        ? System.IO.Directory.GetFiles(d, "*.apxs").Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList()
        : Array.Empty<string>();

    /// <summary>
    /// The script's first comment line with "TarazedCad sample:" stripped and the first letter capitalised, or null.
    /// </summary>
    public static string? Description(string name)
    {
        try
        {
            var first = File.ReadLines(Path.Combine(Directory!, name)).FirstOrDefault(l => l.TrimStart().StartsWith('#'))?.TrimStart('#', ' ');
            if (string.IsNullOrWhiteSpace(first)) return null;
            foreach (var prefix in new[] { "TarazedCad sample:", "Sample:" })
                if (first.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) first = first[prefix.Length..].Trim();
            return first.Length > 0 ? char.ToUpperInvariant(first[0]) + first[1..] : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// A short name for lists with little room (the Welcome dialog): the description's part before " - " ("Rocket - a
    /// model rocket by revolve and pattern" gives "Rocket"); a sample that has none goes by its file name ("Fillets").
    /// </summary>
    public static string ShortName(string name)
    {
        var d = Description(name);
        int dash = d?.IndexOf(" - ", StringComparison.Ordinal) ?? -1;
        if (dash > 0 && dash <= 24) return d![..dash];
        var stem = Path.GetFileNameWithoutExtension(name).Replace('_', ' ');
        return stem.Length > 0 ? char.ToUpperInvariant(stem[0]) + stem[1..] : name;
    }

    /// <summary>
    /// The samples the Welcome dialog shows on its front, by file name without ".apxs"; the others are one click
    /// away, behind "More examples". (This line is the one to change.)
    /// </summary>
    public static readonly string[] Featured = { "rocket", "airplane" };

    /// <summary>The featured samples that are there, as file names, in the order of <see cref="Featured"/>.</summary>
    public static IReadOnlyList<string> FeaturedNames()
    {
        var names = Names();
        return Featured.Select(f => names.FirstOrDefault(n => Path.GetFileNameWithoutExtension(n).Equals(f, StringComparison.OrdinalIgnoreCase))).OfType<string>().ToList();
    }

    /// <summary>
    /// The samples in the order a newcomer should meet them (the simple ones first), then any others by name.
    /// </summary>
    public static IReadOnlyList<string> InOrder()
    {
        var first = new[] { "rocket", "chair", "desk", "house", "airplane", "satellite", "boat", "flashlight", "vise", "pillow_block", "flange", "bracket", "swing_arm", "tilt_stand", "hinged_box", "sheet_tray", "board_case", "polyhedra", "flow_pipe", "flow_car", "flow_enclosure", "fillets" };
        int Rank(string n) { int i = Array.IndexOf(first, Path.GetFileNameWithoutExtension(n).ToLowerInvariant()); return i < 0 ? first.Length : i; }
        return Names().OrderBy(Rank).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Menu label: the description without its trailing "(…)" remark, at most 56 characters (the whole description is
    /// the entry's tooltip); else the file name.
    /// </summary>
    public static string Label(string name)
    {
        var d = Description(name);
        if (d == null) return Path.GetFileNameWithoutExtension(name).Replace('_', ' ');
        // Only a remark that starts after the first 8 characters is cut, so a label is never reduced to a stub.
        var paren = d.IndexOf(" (", StringComparison.Ordinal);
        if (paren > 8) d = d[..paren];
        return d.Length > 56 ? d[..55].TrimEnd() + "…" : d;
    }
}

[Operator("wm.open_sample", "Open Sample", Description = "Build one of the shipped sample designs in a new design (its files are written next to the sample).", Icon = "open", Flags = OpFlags.Register)]
public sealed class OpenSampleOp : Operator
{
    [Prop("Name", Description = "Sample script, e.g. board_case.apxs.")] public string Name { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var dir = SampleLibrary.Directory;
        if (dir == null) return Fail(ctx, "The samples folder was not found next to TarazedCad.");
        var name = Name.EndsWith(".apxs", StringComparison.OrdinalIgnoreCase) ? Name : Name + ".apxs";
        var path = Path.Combine(dir, name);
        if (!File.Exists(path)) return Fail(ctx, $"No sample '{Name}'. Available: {string.Join(", ", SampleLibrary.Names())}.");
        var s = ctx.Session;
        if (s.Documents is { } tabs)
        {
            // In a window with tabs the sample is built in a tab of its own (or in the one in front when that is a
            // new design nobody has touched). The tab comes to the front first: the script is then run where the
            // user sees it, as it always was.
            var doc = tabs.TargetForOpen(out _);
            tabs.Activate(doc);
            s = doc.Session;
        }
        else
        {
            if (!DiscardGuard.Allows(ctx, "open the sample")) return OpStatus.Cancelled;
            s.New();
        }
        // Outputs the sample writes (PDF, DXF, STEP) go next to the sample rather than wherever the app was started.
        // The working directory is process-wide, so it is restored in finally even if the script throws.
        // continueOnError: a failing step is reported and the rest of the sample still builds.
        var cwd = Environment.CurrentDirectory;
        string output;
        try
        {
            Environment.CurrentDirectory = dir;
            output = new ConsoleInterpreter(s).ExecuteScriptFile(path, continueOnError: true);
        }
        finally { Environment.CurrentDirectory = cwd; }
        s.Doc.Name = Path.GetFileNameWithoutExtension(name);
        var errors = output.Split('\n').Where(l => l.StartsWith("Error", StringComparison.Ordinal)).ToList();
        if (errors.Count > 0) s.Report(ReportLevel.Warning, $"{name}: {errors.Count} step(s) failed — {errors[0]}");
        else s.Report(ReportLevel.Info, $"Built sample {name} ({s.Doc.Features.Count} features)." + (s.OffSetsNote() is { } note ? " " + note : ""));
        s.Ui?.HomeView();
        s.Ui?.Redraw();
        return OpStatus.Finished;
    }

    public override string UndoLabel => "Open Sample";
}

[Operator("wm.look", "Look From", Description = "Turn the view to look at the design from a direction (x,y,z from the design toward the eye; Z is up) and fit it: a sample's own opening view. Without a window it does nothing.", Icon = "camera", Flags = OpFlags.Register | OpFlags.Internal)]
public sealed class LookFromOp : Operator
{
    [Prop("Direction", Description = "x,y,z from the design toward the eye, e.g. -1,-1,0.6: from the front left, a little above.")] public string Direction { get; set; } = "1,-1,0.8";
    [Prop("Zoom", Min = 1, Max = 10, Description = "How much closer than fitting everything drawn (1 = fitted), toward the design's own solids.")] public double Zoom { get; set; } = 1;

    public override OpStatus Execute(OpContext ctx)
    {
        // Checked with or without a window, so a sample with a bad direction fails in a batch run too.
        var parts = Direction.Split(',', StringSplitOptions.TrimEntries);
        var v = new double[3];
        if (parts.Length != 3 || Enumerable.Range(0, 3).Any(i => !double.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v[i])))
            return Fail(ctx, $"The direction '{Direction}' is not three numbers x,y,z.");
        var d = new TarazedCad.Mathematics.Vec3d(v[0], v[1], v[2]);
        if (!(d.Length > 1e-9)) return Fail(ctx, "The direction has no length.");
        ctx.Ui?.LookFrom(d.Normalized(), Zoom);
        return OpStatus.Finished;
    }
}

[Operator("wm.workspace", "Open Workspace", Description = "Open a workspace by name (Design, Render, Drawing, or an add-on's, such as Flow), as the workspace switcher does. Without a window it does nothing.", Icon = "open", Flags = OpFlags.Register | OpFlags.Internal)]
public sealed class OpenWorkspaceOp : Operator
{
    [Prop("Name", Description = "Design, Render, Drawing, or an add-on workspace's name (Flow).")] public string Name { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        if (ctx.Ui == null) return OpStatus.Finished;
        return ctx.Ui.OpenWorkspaceNamed(Name.Trim()) ? OpStatus.Finished : Fail(ctx, $"There is no workspace '{Name}' (or it is turned off in Settings > Features).");
    }
}
