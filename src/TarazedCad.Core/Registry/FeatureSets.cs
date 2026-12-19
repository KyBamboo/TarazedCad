using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;

namespace TarazedCad.Core.Registry;

/// <summary>
/// A bundle of tools a user can switch off in Settings > Features: Sheet Metal, Drawings, an add-on. It owns
/// commands by their ids; a toolbar button, a menu entry, a workspace tab or a panel of an off set is not drawn, and
/// its commands, reached another way, say that the set is off.
/// </summary>
/// <remarks>
/// Off never touches a design: features of an off set evaluate, save and open as before, and an existing one can
/// still be edited from the timeline. Only the tools that make new ones are put away.
/// </remarks>
public sealed class FeatureSet
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>A few words, shown under the checkbox: short enough for one line of a narrow panel.</summary>
    public required string Description { get; init; }
    /// <summary>The same in a full sentence (the checkbox's tooltip, the reference); empty = the description says it all.</summary>
    public string Detail { get; init; } = "";
    /// <summary>Every command whose id starts with one of these belongs to the set ("sheet.", "feature.sheet_").</summary>
    public IReadOnlyList<string> OperatorPrefixes { get; init; } = Array.Empty<string>();
    /// <summary>Commands that belong to the set by their exact id.</summary>
    public IReadOnlyCollection<string> Operators { get; init; } = Array.Empty<string>();
    /// <summary>Workspaces of the set: "Render", "Drawing", or an add-on workspace's key.</summary>
    public IReadOnlyCollection<string> Workspaces { get; init; } = Array.Empty<string>();
    /// <summary>Panels of the set, by title: the bottom tab "Configurations".</summary>
    public IReadOnlyCollection<string> Panels { get; init; } = Array.Empty<string>();
    /// <summary>For an add-on: the DLL it comes from. Null for the program's own sets.</summary>
    public string? AddonPath { get; init; }
    /// <summary>For an add-on: false while it is only remembered (switched off, so not loaded at this start).</summary>
    public bool Loaded { get; init; } = true;
    /// <summary>For an add-on whose DLL failed to load: why.</summary>
    public string? Error { get; init; }
    /// <summary>For an add-on that is only remembered: the feature types it brings (so a design that needs it can ask for it).</summary>
    public IReadOnlyCollection<string> FeatureTypes { get; init; } = Array.Empty<string>();

    public bool IsAddon => AddonPath != null;

    /// <summary>Whether the command belongs to this set.</summary>
    public bool Owns(string operatorId) =>
        Operators.Contains(operatorId) || OperatorPrefixes.Any(p => operatorId.StartsWith(p, StringComparison.Ordinal));

    /// <summary>Whether a feature of this type (its id in a design file: "sheet_flange") was made by this set's tools.</summary>
    public bool OwnsFeatureType(string featureId) => FeatureTypes.Contains(featureId) || Owns("feature." + featureId);
}

/// <summary>What the preferences remember of an add-on, so it can be listed (and asked for) while it is not loaded.</summary>
public sealed class AddonMemo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Path { get; set; } = "";
    public List<string> Features { get; set; } = new();
}

/// <summary>
/// The feature sets and which of them are switched off (Settings > Features). Everything is on unless said otherwise.
/// The program's own sets are declared here, in one place; each loaded add-on is a set of its own, made by
/// <see cref="AddonLoader"/> from what the add-on registered.
/// </summary>
public static class FeatureSets
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> OffIds = new(StringComparer.Ordinal);
    private static readonly List<FeatureSet> Addons = new();
    /// <summary>Raised when a set is switched, or an add-on's set appears.</summary>
    public static event Action? Changed;
    /// <summary>
    /// True when what is off was given for this run alone (the program's --features-off): the preferences are then
    /// neither asked nor written, so a test run leaves the user's own choice as it was.
    /// </summary>
    public static bool Pinned { get; set; }

    /// <summary>The program's own sets. The core (sketch, create and modify, inspect, files, the timeline, components) is in none of them.</summary>
    public static readonly IReadOnlyList<FeatureSet> BuiltIn = new FeatureSet[]
    {
        new() { Id = "sheet_metal", Name = "Sheet Metal", Description = "Flanges, bends, hems, flat pattern", Detail = "Folded parts: the rule, flanges, bends, hems, unfold and refold, the flat pattern and its DXF.",
                OperatorPrefixes = new[] { "sheet.", "feature.sheet_" }, Operators = new[] { "export.flat_pattern" } },
        new() { Id = "drawings", Name = "Drawings", Description = "Sheets, views, dimensions, PDF", Detail = "The Drawing workspace: sheets, views, dimensions, PDF and DXF.",
                OperatorPrefixes = new[] { "drawing." }, Workspaces = new[] { "Drawing" } },
        new() { Id = "rendering", Name = "Rendering", Description = "Pictures and animations", Detail = "The Render workspace: pictures and animations of the design.",
                OperatorPrefixes = new[] { "render." }, Workspaces = new[] { "Render" } },
        new() { Id = "joints", Name = "Joints and Motion", Description = "Joints, motion, exploded views", Detail = "Joints between components, driving them, and exploded views. Components themselves stay.",
                OperatorPrefixes = new[] { "assembly." }, Operators = new[] { "feature.joint", "view3d.motion", "view3d.explode_tool" } },
        new() { Id = "hardware", Name = "Hardware and Threads", Description = "Screws, nuts, threads, cutouts", Detail = "Screws, nuts and washers from the library, threads, and panel cutouts.",
                Operators = new[] { "insert.hardware", "feature.hardware", "feature.thread", "inspect.threads", "feature.panel_cutout" } },
        new() { Id = "electronics", Name = "Electronics (KiCad)", Description = "KiCad circuit boards", Detail = "Bringing in a KiCad circuit board and keeping it up to date.",
                Operators = new[] { "insert.kicad", "insert.kicad_resync", "feature.kicad_board" } },
        new() { Id = "route_pipe", Name = "Route Pipe", Description = "A pipe through points in space", Detail = "A pipe through points in space, added or cut.",
                Operators = new[] { "feature.route_pipe" } },
        new() { Id = "configurations", Name = "Configurations", Description = "Variants of a design in a table", Detail = "Variants of one design in a table: sizes, options, part numbers.",
                OperatorPrefixes = new[] { "config." }, Operators = new[] { "wm.configurations" }, Panels = new[] { "Configurations" } },
        new() { Id = "print3d", Name = "3D Print", Description = "Send the bodies to a slicer", Detail = "Sending the bodies to a slicer program (OrcaSlicer, Bambu Studio, PrusaSlicer, Cura).",
                Operators = new[] { "export.3d_print" } },
    };

    /// <summary>Every set: the program's own, then one for each add-on (loaded or only remembered), by name.</summary>
    public static IReadOnlyList<FeatureSet> All { get { lock (Gate) return BuiltIn.Concat(Addons.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)).ToList(); } }

    public static FeatureSet? Find(string? idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName)) return null;
        var key = idOrName.Trim();
        return All.FirstOrDefault(s => s.Id.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? All.FirstOrDefault(s => s.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsOn(string id) { lock (Gate) return !OffIds.Contains(id); }
    /// <summary>The ids that are off, sorted (what the preferences keep). An id of a set not known now is kept: its add-on may come back.</summary>
    public static IReadOnlyList<string> Off { get { lock (Gate) return OffIds.OrderBy(i => i, StringComparer.Ordinal).ToList(); } }

    /// <summary>
    /// Switches a set. Turning on an add-on that is only remembered loads it now; false when that could not be done
    /// (its DLL is gone or does not load: the set then says why).
    /// </summary>
    public static bool Set(string id, bool on)
    {
        FeatureSet? addon;
        lock (Gate)
        {
            if (on) OffIds.Remove(id); else OffIds.Add(id);
            addon = Addons.FirstOrDefault(a => a.Id == id);
        }
        bool ok = true;
        if (on && addon is { Loaded: false, AddonPath: { } path }) ok = AddonLoader.LoadAssembly(path).All(a => a.Error == null);
        Changed?.Invoke();
        return ok;
    }

    /// <summary>Sets which sets are off, all at once (the preferences at start-up; "all" in a test run). Loads nothing.</summary>
    public static void SetOff(IEnumerable<string> ids)
    {
        lock (Gate) { OffIds.Clear(); foreach (var i in ids) OffIds.Add(i); }
        Changed?.Invoke();
    }

    public static void TurnAllOn() { foreach (var id in Off) Set(id, true); }

    /// <summary>The set a command belongs to, or null for the core's.</summary>
    public static FeatureSet? OwnerOf(string operatorId) => All.FirstOrDefault(s => s.Owns(operatorId));
    public static FeatureSet? OwnerOfWorkspace(string key) => All.FirstOrDefault(s => s.Workspaces.Contains(key));
    public static FeatureSet? OwnerOfPanel(string title) => All.FirstOrDefault(s => s.Panels.Contains(title));
    public static FeatureSet? OwnerOfFeatureType(string featureId) => All.FirstOrDefault(s => s.OwnsFeatureType(featureId));

    /// <summary>Why the command cannot be used now: its set is switched off. Null when it can.</summary>
    public static string? WhyOff(string operatorId)
    {
        lock (Gate) if (OffIds.Count == 0) return null;
        return OwnerOf(operatorId) is { } set && !IsOn(set.Id) ? Message(set) : null;
    }

    /// <summary>What a command of an off set says.</summary>
    public static string Message(FeatureSet set) => $"{set.Name} is turned off: Settings > Features.";

    public static bool WorkspaceOn(string key) => OwnerOfWorkspace(key) is not { } set || IsOn(set.Id);
    public static bool PanelOn(string title) => OwnerOfPanel(title) is not { } set || IsOn(set.Id);

    /// <summary>The off sets that features of the design were made with, by name (for the one-line note when such a design is opened).</summary>
    public static IReadOnlyList<string> UsedButOff(Data.Document doc)
    {
        lock (Gate) if (OffIds.Count == 0) return Array.Empty<string>();
        return doc.Features.Select(f => OwnerOfFeatureType(f.Info.IdName)).Where(s => s != null && !IsOn(s.Id)).Select(s => s!.Name).Distinct().ToList();
    }

    // ---------------- add-ons ----------------

    /// <summary>The id of an add-on's set: "addon:" and its DLL's name ("addon:FlowLab").</summary>
    public static string AddonId(string dllPath) => "addon:" + Path.GetFileNameWithoutExtension(dllPath);

    /// <summary>
    /// Makes (or completes) the set of an add-on from what its DLL registered. Called by <see cref="AddonLoader"/>.
    /// Loading the same DLL again adds to what is already known of it and never takes away.
    /// </summary>
    internal static void RegisterAddon(string path, string name, string description, IEnumerable<string> operators, IEnumerable<string> workspaces, IEnumerable<string> featureTypes, string? error)
    {
        var id = AddonId(path);
        lock (Gate)
        {
            var had = Addons.FirstOrDefault(a => a.Id == id);
            var ops = new HashSet<string>(operators, StringComparer.Ordinal);
            var ws = new HashSet<string>(workspaces, StringComparer.Ordinal);
            var types = new HashSet<string>(featureTypes, StringComparer.Ordinal);
            if (had != null) { ops.UnionWith(had.Operators); ws.UnionWith(had.Workspaces); types.UnionWith(had.FeatureTypes); Addons.Remove(had); }
            // (A name is kept from the first loading: the second finds nothing new and would have only the file's name.
            // So is the remembered name of one that now fails to load.)
            bool keepName = had != null && (error != null ? had.Name.Length > 0 : had.Loaded && had.Error == null);
            Addons.Add(new FeatureSet
            {
                Id = id, Name = keepName ? had!.Name : name, Description = keepName ? had!.Description : description, Operators = ops, Workspaces = ws, FeatureTypes = types,
                AddonPath = path, Loaded = error == null, Error = error,
            });
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Lists an add-on that is switched off and so was not loaded at this start, from what the preferences remember
    /// of it. Turning it on loads it (<see cref="Set"/>).
    /// </summary>
    public static void Remember(AddonMemo memo, string path)
    {
        lock (Gate)
        {
            if (Addons.Any(a => a.Id == memo.Id)) return;
            Addons.Add(new FeatureSet { Id = memo.Id, Name = memo.Name.Length > 0 ? memo.Name : Path.GetFileNameWithoutExtension(path), Description = memo.Description, AddonPath = path, Loaded = false, FeatureTypes = memo.Features.ToList() });
        }
        Changed?.Invoke();
    }

    /// <summary>What to remember of the add-ons known now (kept in the preferences so an add-on that is off can still be listed).</summary>
    public static List<AddonMemo> Memos()
    {
        lock (Gate)
            return Addons.Where(a => a.AddonPath != null).OrderBy(a => a.Id, StringComparer.Ordinal)
                .Select(a => new AddonMemo { Id = a.Id, Name = a.Name, Description = a.Description, Path = a.AddonPath!, Features = a.FeatureTypes.OrderBy(t => t, StringComparer.Ordinal).ToList() }).ToList();
    }

    /// <summary>
    /// A design is about to be read that has a feature of this type, and no such type is registered: if a
    /// switched-off add-on that was not loaded brings it, the add-on is loaded now (its tools stay hidden: it is
    /// still off), because without its types the design cannot be read at all. True when something was loaded.
    /// </summary>
    public static bool LoadFor(string featureType)
    {
        FeatureSet? set;
        lock (Gate) set = Addons.FirstOrDefault(a => !a.Loaded && a.Error == null && a.FeatureTypes.Contains(featureType));
        if (set?.AddonPath == null) return false;
        return AddonLoader.LoadAssembly(set.AddonPath).All(a => a.Error == null);
    }

    /// <summary>Takes an add-on's set off the list (its DLL was removed; a test's own). What it registered stays registered.</summary>
    public static void Forget(string id)
    {
        lock (Gate) { Addons.RemoveAll(a => a.Id == id); OffIds.Remove(id); }
        Changed?.Invoke();
    }
}

/// <summary>Switches a feature set on or off (Settings > Features does the same).</summary>
[Operator("prefs.feature", "Switch a Feature Set", Description = "Turn a set of tools on or off (Settings > Features): its buttons, menu entries and workspace go or come back. Designs made with it are not touched.",
    Icon = "gear", Flags = OpFlags.None)]
public sealed class FeatureSetOp : Operator
{
    [Prop("Set", Description = "The set's id or name (sheet_metal, drawings, rendering, joints, hardware, electronics, route_pipe, configurations, print3d, addon:<dll>), or \"all\".")]
    public string Id { get; set; } = "";
    [Prop("On")] public bool On { get; set; } = true;

    public override OpStatus Execute(OpContext ctx)
    {
        if (Id.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            if (On) FeatureSets.TurnAllOn(); else foreach (var s in FeatureSets.All) FeatureSets.Set(s.Id, false);
            ctx.Session.Report(ReportLevel.Info, On ? "Every feature set is on." : "Every feature set is off.");
            return OpStatus.Finished;
        }
        if (FeatureSets.Find(Id) is not { } set)
        {
            ctx.Session.Report(ReportLevel.Error, $"No feature set '{Id}'. There are: {string.Join(", ", FeatureSets.All.Select(s => s.Id))}.");
            return OpStatus.Cancelled;
        }
        bool ok = FeatureSets.Set(set.Id, On);
        // (Read again: an add-on that was just loaded has a new entry.)
        var now = FeatureSets.Find(set.Id) ?? set;
        if (!ok) { ctx.Session.Report(ReportLevel.Warning, $"{now.Name} could not be loaded{(now.Error != null ? ": " + now.Error : "")}."); return OpStatus.Cancelled; }
        ctx.Session.Report(ReportLevel.Info, $"{now.Name} is {(On ? "on" : "off")}.");
        return OpStatus.Finished;
    }
}
