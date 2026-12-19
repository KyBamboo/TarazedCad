using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Rna;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Session;

// Linked models (Features/LinkedModelFeature): taking a copy of another design, telling where each link's source
// stands, and the commands (insert.linked_model, link.update, link.break, link.open_source, link.replace, link.status).

/// <summary>
/// Where the sources of a design's linked models stand. The window calls <see cref="Refresh"/> when a design is
/// opened, when its tab comes to the front, when any tab saves and when the Library panel rescans; each call reads only
/// the small manifest of each source file (Library.Read), never the design. Nothing here asks the user anything: the
/// state goes on the link (its marks and tooltips) and at most one line goes to the status line per opened design.
/// </summary>
public static class LinkStatus
{
    /// <summary>A copy of a design for a link: the STEP bytes, the stamp of the save it came from, and what it holds.</summary>
    public sealed record SourceCopy(byte[] Step, ApxArchive.Stamp Stamp, string Name, int Solids, int LeftOutMeshes, int LeftOutFlats);

    /// <summary>
    /// Loads the design at <paramref name="fullPath"/> in a scratch session on <paramref name="kernel"/> (nothing is
    /// shown, the open designs are not touched), builds it, and writes its visible solid bodies with their component
    /// tree into a STEP file, as File > Export STEP would. Flat patterns (the bodies a sheet metal Flat Pattern lays
    /// out beside the part) are left out: they are the part laid flat for making it, not part of it. Throws when the
    /// file cannot be read or has no visible solid.
    /// </summary>
    public static SourceCopy Take(IGeometryKernel kernel, string fullPath)
    {
        // The stamp first: a save that lands between the two reads makes the copy newer than its stamp, so the next
        // refresh offers an update rather than hiding one.
        var stamp = ApxArchive.ReadStamp(fullPath);
        using var scratch = new CadSession(kernel);
        scratch.Open(fullPath);
        var doc = scratch.Doc;
        var name = doc.Name.Length > 0 && doc.Name != "Untitled" ? doc.Name : Path.GetFileNameWithoutExtension(fullPath);
        var visible = scratch.State.Bodies.Where(b => ExportOp.BodyIsVisible(doc, b)).ToList();
        // A flat pattern's body: the one its record names, or any body a Flat Pattern feature made.
        var flatKeys = scratch.State.FlatPatterns.Values.Select(f => f.FlatBodyKey).Where(k => !string.IsNullOrEmpty(k)).ToHashSet();
        bool IsFlat(EvalBody b) => flatKeys.Contains(b.Key) || doc.FindFeature(b.CreatedBy) is SheetFlatPatternFeature;
        int flats = visible.Count(IsFlat);
        visible = visible.Where(b => !IsFlat(b)).ToList();
        var solids = visible.Where(b => b.Shape != null).ToList();
        if (solids.Count == 0)
            throw new InvalidDataException(visible.Count > 0 ? $"{name} has only display-mesh bodies: there is no solid to link." : $"{name} has no visible bodies to link.");
        var ctxEval = new EvalContext(kernel, doc, scratch.State, new RemoveFeature(), scratch.Result!.Parameters, scratch.Evaluator.Tessellation);
        var tree = ExportOp.ExportTree(doc, ctxEval, solids, scratch.Evaluator.Tessellation);
        tree.Name = name;
        var dir = Path.Combine(Path.GetTempPath(), "TarazedCad", "links");
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".step");
        try
        {
            kernel.ExportStep(tmp, tree);
            return new SourceCopy(File.ReadAllBytes(tmp), stamp, name, solids.Count, visible.Count - solids.Count, flats);
        }
        finally { try { File.Delete(tmp); } catch (IOException) { } }
    }

    /// <summary>Where a link's source file is now (in the library first, then its recorded file), or null when it is gone.</summary>
    public static string? SourceFullPath(LinkedModelFeature f, Library? lib)
    {
        if (lib != null && f.SourcePath.Length > 0)
        {
            try { var p = lib.FullPath(f.SourcePath); if (File.Exists(p)) return p; } catch (ArgumentException) { }
            // A source of the library that is gone from it is gone (its old file IS that path), unless the link also
            // remembers a file outside this library (a link made with another library chosen).
            if (f.SourceFile.Length > 0 && lib.RelativeOf(f.SourceFile) == null && File.Exists(f.SourceFile)) return f.SourceFile;
            return null;
        }
        return f.SourceFile.Length > 0 && File.Exists(f.SourceFile) ? f.SourceFile : null;
    }

    /// <summary>Why linked models are not made (or updated) on the browser page: its platform limits give this reason.</summary>
    public const string NoLibraryHere = "The browser version has no library: linked models are made and updated in the desktop app.";

    /// <summary>True on a host that has no files to link from (the browser page).</summary>
    public static bool NotHere => PlatformLimits.Unavailable?.Invoke("insert.linked_model") != null;

    /// <summary>
    /// Looks at every link of the session's design and sets its <see cref="LinkedModelFeature.State"/>. Returns true
    /// when a state changed (the window redraws). The first time something is worth saying after the design was opened,
    /// one line goes to the status line (<paramref name="say"/> false: not now, the design is not in front; it is said
    /// when it comes to the front).
    /// </summary>
    public static bool Refresh(CadSession s, bool say = true)
    {
        var links = s.Doc.Features.OfType<LinkedModelFeature>().ToList();
        if (links.Count == 0) return false;
        var lib = s.Documents?.Library;
        bool notHere = NotHere, changed = false;
        foreach (var f in links)
        {
            var (state, tip) = notHere ? (LinkState.NotHere, $"{f.SourceName}: source not available here (the local copy is used)") : Look(s, f, lib);
            if (state != f.State || tip != f.StateTip) { f.State = state; f.StateTip = tip; changed = true; }
        }
        if (say) SayOnce(s, links);
        return changed;
    }

    private static (LinkState, string?) Look(CadSession s, LinkedModelFeature f, Library? lib)
    {
        // A link made where there was no library (a script) to a file that lies in this library is a library link.
        if (lib != null && f.SourcePath.Length == 0 && f.SourceFile.Length > 0 && lib.RelativeOf(f.SourceFile) is { } inside) f.SourcePath = inside;
        var full = SourceFullPath(f, lib);
        if (full == null && lib != null && f.SourcePath.Length > 0 && Follow(s, f, lib)) full = SourceFullPath(f, lib);
        if (full == null)
            return (LinkState.Missing, f.SourcePath.Length > 0 && lib != null
                ? $"{f.SourceName} is not in the library any more: the local copy is used"
                : $"{f.SourceName} is not at {f.SourceFile} any more: the local copy is used");
        ApxArchive.Stamp now;
        try { now = ApxArchive.ReadStamp(full); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return (LinkState.Missing, $"{f.SourceName} cannot be read now: the local copy is used");
        }
        if (Same(f, now)) return (LinkState.Current, null);
        var when = now.SavedUtc is { } t ? " " + t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
        return (LinkState.UpdateAvailable, $"{f.SourceName} was saved again{when}");
    }

    /// <summary>
    /// Same source content: the same content hash (saved again without a change is no new version), or the same save.
    /// </summary>
    public static bool Same(LinkedModelFeature f, ApxArchive.Stamp now) =>
        (f.SourceHash.Length > 0 && now.ContentHash == f.SourceHash) || (f.SourceVersion != null && now.VersionId == f.SourceVersion);

    // ---------------- following a moved source ----------------

    // Version id -> library paths, per library root, read at most every few seconds (a missing source is looked for
    // on every refresh, and the library panel refreshes every 2 s).
    private static readonly Dictionary<string, (DateTime When, Dictionary<string, List<string>> ByVersion)> VersionIndex = new();
    private static readonly object IndexGate = new();

    /// <summary>
    /// The source was moved or renamed outside the app: the one design of the library (not its trash or autosaves)
    /// that is the same save becomes the link's source. False when there is none or more than one.
    /// </summary>
    private static bool Follow(CadSession s, LinkedModelFeature f, Library lib)
    {
        if (f.SourceVersion == null) return false;
        var hits = ByVersion(lib).TryGetValue(f.SourceVersion, out var l) ? l : null;
        if (hits is not { Count: 1 }) return false;
        var was = f.SourcePath;
        f.SourcePath = hits[0];
        f.SourceFile = lib.FullPath(hits[0]);
        s.Report(ReportLevel.Info, $"{f.SourceName} moved in the library: the link follows it from {was} to {hits[0]}.");
        return true;
    }

    private static Dictionary<string, List<string>> ByVersion(Library lib)
    {
        lock (IndexGate)
        {
            if (VersionIndex.TryGetValue(lib.Root, out var cached) && DateTime.UtcNow - cached.When < TimeSpan.FromSeconds(5)) return cached.ByVersion;
            var map = new Dictionary<string, List<string>>();
            int seen = 0;
            void Walk(string dir)
            {
                IEnumerable<string> files, dirs;
                try { files = Directory.EnumerateFiles(dir, "*" + ApxArchive.Extension).ToList(); dirs = Directory.EnumerateDirectories(dir).ToList(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
                foreach (var file in files)
                {
                    if (++seen > 5000) return;
                    try
                    {
                        if (ApxArchive.ReadStamp(file).VersionId is { } v && lib.RelativeOf(file) is { } rel)
                            (map.TryGetValue(v, out var list) ? list : map[v] = new List<string>()).Add(rel);
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { }
                }
                foreach (var d in dirs)
                {
                    var n = Path.GetFileName(d);
                    // The library's own folders (.trash, .autosave) and hidden ones are not part of the library.
                    if (n.StartsWith('.')) continue;
                    Walk(d);
                }
            }
            if (Directory.Exists(lib.Root)) Walk(lib.Root);
            VersionIndex[lib.Root] = (DateTime.UtcNow, map);
            return map;
        }
    }

    /// <summary>Forgets what was read of the library's designs (after the app itself moved, saved or trashed one).</summary>
    public static void Forget() { lock (IndexGate) VersionIndex.Clear(); }

    // ---------------- the one status line per opened design ----------------

    private sealed class Said { public string? Path; public bool Done; }
    private static readonly ConditionalWeakTable<CadSession, Said> SaidFor = new();

    /// <summary>A design was opened in the session: its links are looked at, and may say one line again.</summary>
    public static void Opened(CadSession s)
    {
        var said = SaidFor.GetOrCreateValue(s);
        said.Path = s.FilePath; said.Done = false;
        foreach (var f in s.Doc.Features.OfType<LinkedModelFeature>()) { f.State = LinkState.Unknown; f.StateTip = null; }
        Refresh(s);
    }

    private static void SayOnce(CadSession s, List<LinkedModelFeature> links)
    {
        var said = SaidFor.GetOrCreateValue(s);
        if (said.Path != s.FilePath) { said.Path = s.FilePath; said.Done = false; }
        if (said.Done) return;
        int newer = links.Count(f => f.State == LinkState.UpdateAvailable), gone = links.Count(f => f.State == LinkState.Missing);
        if (newer + gone == 0) return;
        said.Done = true;
        var parts = new List<string>();
        if (newer > 0) parts.Add(newer == 1 ? $"{links.First(f => f.State == LinkState.UpdateAvailable).SourceName} has a newer version" : $"{newer} linked models have newer versions");
        if (gone > 0) parts.Add(gone == 1 ? $"{links.First(f => f.State == LinkState.Missing).SourceName} is not in the library any more (its local copy is used)" : $"{gone} linked models are not in the library any more (their local copies are used)");
        s.Report(ReportLevel.Info, $"{(s.Doc.Name.Length > 0 ? s.Doc.Name : "This design")}: {string.Join("; ", parts)}.");
    }

    // ---------------- loops ----------------

    /// <summary>
    /// The chain of designs that linking <paramref name="sourceFull"/> into the design at <paramref name="selfFull"/>
    /// would close into a loop ("Shelf", "Bracket", "Shelf"), or null when there is none. Each design on the way is
    /// read from its file (its links only).
    /// </summary>
    public static List<string>? Loop(string? selfFull, string selfName, string sourceFull, Library? lib)
    {
        if (selfFull == null) return null;
        var self = Norm(selfFull);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var chain = new List<string> { selfName };
        return Walk(sourceFull) ? chain : null;

        bool Walk(string file)
        {
            var key = Norm(file);
            Document doc;
            try { doc = ApxArchive.Read(file).Document; }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or NotSupportedException) { return false; }
            chain.Add(doc.Name.Length > 0 ? doc.Name : Path.GetFileNameWithoutExtension(file));
            if (key == self) return true;
            if (seen.Add(key))
                foreach (var l in doc.Features.OfType<LinkedModelFeature>())
                    if (SourceFullPath(l, lib) is { } next && Walk(next)) return true;
            chain.RemoveAt(chain.Count - 1);
            return false;
        }
    }

    private static string Norm(string path)
    {
        var full = Path.GetFullPath(path);
        return OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? full.ToLowerInvariant() : full;
    }

    internal static bool SamePath(string? a, string? b) => a != null && b != null && Norm(a) == Norm(b);
}

/// <summary>Shared by the link commands: which link is meant, and taking a new copy into it.</summary>
public abstract class LinkOperator : Operator
{
    [Prop("Feature", Description = "The linked model (feature id or name); empty = the selected one, or the only one.")] public string Feature { get; set; } = "";

    public override bool Poll(OpContext ctx)
    {
        PollMessage = "The design has no linked model.";
        return ctx.Doc.Features.OfType<LinkedModelFeature>().Any();
    }

    /// <summary>The link named, else the one whose feature, body or component is selected, else the only one.</summary>
    protected LinkedModelFeature? Find(OpContext ctx)
    {
        var all = ctx.Doc.Features.OfType<LinkedModelFeature>().ToList();
        if (Feature.Length > 0) return all.FirstOrDefault(f => f.Id == Feature) ?? all.FirstOrDefault(f => f.Name == Feature) ?? all.FirstOrDefault(f => f.SourceName == Feature);
        foreach (var item in ctx.Selection.Items)
        {
            if (item.Kind == SelKind.Feature && all.FirstOrDefault(f => f.Id == item.Key) is { } byFeature) return byFeature;
            if (item.Kind == SelKind.Body && ctx.Session.State.Bodies.FirstOrDefault(b => b.Key == item.Key) is { } body && all.FirstOrDefault(f => f.Id == body.CreatedBy) is { } byBody) return byBody;
            if (item.Kind == SelKind.Component && all.FirstOrDefault(f => f.OwnedComponents().Contains(item.Key)) is { } byComp) return byComp;
        }
        return all.Count == 1 ? all[0] : null;
    }

    protected OpStatus NotFound(OpContext ctx) =>
        Fail(ctx, Feature.Length > 0 ? $"No linked model '{Feature}'." : "Select the linked model (its feature, a body or its component).");

    /// <summary>Resolves what a user or script typed: a library path ("parts/Bracket"), a file, with or without ".apx".</summary>
    internal static string? Resolve(OpContext ctx, string typed)
    {
        typed = typed.Trim().Trim('"');
        if (typed.Length == 0) return null;
        var withExt = typed.EndsWith(ApxArchive.Extension, StringComparison.OrdinalIgnoreCase) ? typed : typed + ApxArchive.Extension;
        if (Path.IsPathRooted(typed)) return File.Exists(typed) ? Path.GetFullPath(typed) : File.Exists(withExt) ? Path.GetFullPath(withExt) : null;
        if (ctx.Session.Documents?.Library is { } lib)
            try { var p = lib.FullPath(withExt); if (File.Exists(p)) return p; } catch (ArgumentException) { }
        return File.Exists(typed) ? Path.GetFullPath(typed) : File.Exists(withExt) ? Path.GetFullPath(withExt) : null;
    }

    /// <summary>
    /// Refusals before a copy is taken of <paramref name="full"/>: a design linking itself or closing a loop. Null
    /// when the link may be made.
    /// </summary>
    internal static string? Refusal(OpContext ctx, string full)
    {
        if (LinkStatus.SamePath(ctx.Session.FilePath, full)) return "A design cannot link to itself.";
        var lib = ctx.Session.Documents?.Library;
        var self = ctx.Doc.Name.Length > 0 ? ctx.Doc.Name : "This design";
        if (LinkStatus.Loop(ctx.Session.FilePath, self, full, lib) is { } chain)
            return $"That would make a loop of links: {string.Join(" → ", chain)}.";
        return null;
    }

    /// <summary>One line when the source is open in a tab with changes not saved yet: the saved file is what is linked.</summary>
    internal static void SayUnsaved(OpContext ctx, string full, string name)
    {
        if (ctx.Session.Documents?.FindByPath(full) is { Unsaved: true } open && !ReferenceEquals(open.Session, ctx.Session))
            ctx.Report(ReportLevel.Info, $"{name} has unsaved changes in its tab: the saved file is linked.");
    }

    /// <summary>Takes a copy of <paramref name="full"/>, or says why not (null).</summary>
    internal static LinkStatus.SourceCopy? TakeCopy(OpContext ctx, string full, out string? problem)
    {
        problem = null;
        try { return LinkStatus.Take(ctx.Session.Kernel, full); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or KernelException or NotSupportedException or FeatureException)
        {
            problem = $"Cannot link {Path.GetFileNameWithoutExtension(full)}: {e.Message}";
            return null;
        }
    }

    /// <summary>
    /// Puts a new copy into the link: a new attachment (attachments are never overwritten: undo still finds the old
    /// copy), the components synced, the new stamp and source. Returns the copy's tree as read back.
    /// </summary>
    internal static ImportedDocument Store(OpContext ctx, LinkedModelFeature f, LinkStatus.SourceCopy copy, string full, Mat4d? placement)
    {
        var id = IdGen.New("a");
        ctx.Doc.Attachments[id] = copy.Step;
        f.AttachmentId = id;
        f.SourceName = copy.Name;
        var lib = ctx.Session.Documents?.Library;
        f.SourcePath = lib?.RelativeOf(full) ?? "";
        f.SourceFile = full;
        f.SourceVersion = copy.Stamp.VersionId;
        f.SourceHash = copy.Stamp.ContentHash;
        f.SourceSaved = copy.Stamp.SavedUtc;
        f.LeftOutMeshes = copy.LeftOutMeshes;
        f.LeftOutFlats = copy.LeftOutFlats;
        // Read back once here (and kept in the import cache under the attachment id), so the components exist before
        // the feature is evaluated.
        var imported = ImportCache.Step(ctx.Session.Kernel, id, copy.Step, f.CopyFileName, ctx.Session.Evaluator.Tessellation);
        f.SyncComponents(ctx.Doc, imported, placement);
        return imported;
    }

    internal static string Note(LinkStatus.SourceCopy copy) =>
        (copy.LeftOutFlats > 0 ? $" {LinkedModelFeature.FlatsNote(copy.LeftOutFlats)}" : "") +
        (copy.LeftOutMeshes > 0 ? $" {copy.LeftOutMeshes} display-mesh bod{(copy.LeftOutMeshes == 1 ? "y was" : "ies were")} left out (only solids are linked)." : "");
}

[Operator("insert.linked_model", "Insert Linked Model...", Description = "Link another design: its bodies come in as one read-only component, kept as a local copy in this design; the link is marked when the source is saved again or gone.", Icon = "link")]
public sealed class InsertLinkedModelOp : Operator
{
    [Prop("Path", Subtype = PropSubtype.FilePath, Description = "The design to link: its path in the library (\"parts/Bracket\") or its file.")] public string Path { get; set; } = "";
    [Prop("At", Description = "Where it goes: \"x, y, z\" in mm (empty = the origin).")] public string At { get; set; } = "";
    /// <summary>(The name a file chooser that answers later hands the chosen file back under.)</summary>
    [Prop("File Path", Subtype = PropSubtype.FilePath, Hidden = true)] public string FilePath { get; set; } = "";

    /// <summary>The link made by the last run.</summary>
    public LinkedModelFeature? Result { get; private set; }

    public override bool Poll(OpContext ctx) { PollMessage = "Finish the sketch first."; return ctx.Session.ActiveSketchId == null; }

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (Path.Length == 0 && FilePath.Length == 0)
        {
            var lib = ctx.Session.Documents?.Library;
            var start = lib != null ? System.IO.Path.Combine(lib.FullPath(ctx.Session.Documents!.LibraryFolder), "") : null;
            var p = ctx.Ui?.PickFile("Insert Linked Model", false, new[] { ("TarazedCad design", "*.apx") }, start);
            if (p == null) return OpStatus.Cancelled;
            Path = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (LinkStatus.NotHere) return Fail(ctx, LinkStatus.NoLibraryHere);
        var typed = Path.Length > 0 ? Path : FilePath;
        if (typed.Trim().Length == 0) return Fail(ctx, "Which design? Give its path in the library or its file.");
        var full = LinkOperator.Resolve(ctx, typed);
        if (full == null) return Fail(ctx, $"No design at {typed}.");
        if (!full.EndsWith(ApxArchive.Extension, StringComparison.OrdinalIgnoreCase)) return Fail(ctx, $"{System.IO.Path.GetFileName(full)} is not a TarazedCad design (.apx).");
        if (LinkOperator.Refusal(ctx, full) is { } no) return Fail(ctx, no);
        Vec3d at = Vec3d.Zero;
        if (At.Trim().Length > 0 && !TryPoint(At, out at)) return Fail(ctx, $"'{At}' is not a point: give \"x, y, z\" in mm.");
        var copy = LinkOperator.TakeCopy(ctx, full, out var problem);
        if (copy == null) return Fail(ctx, problem!);
        LinkOperator.SayUnsaved(ctx, full, copy.Name);
        var f = new LinkedModelFeature();
        f.ComponentId = ctx.Doc.FindComponent(f.ComponentId)?.Id ?? ctx.Doc.Root.Id;
        LinkOperator.Store(ctx, f, copy, full, Mat4d.Translate(at.X, at.Y, at.Z));
        if (string.IsNullOrEmpty(f.Name)) f.Name = UniqueName(ctx.Doc, copy.Name);
        ctx.Doc.InsertFeature(f);
        ctx.Session.Recompute();
        Result = f;
        if (f.Health == FeatureHealth.Error) return Fail(ctx, f.HealthMessage ?? "The linked model failed.");
        LinkStatus.Refresh(ctx.Session);
        ctx.Report(ReportLevel.Info, $"Linked {copy.Name}: {copy.Solids} bod{(copy.Solids == 1 ? "y" : "ies")}, read-only (break the link to change them).{LinkOperator.Note(copy)}");
        return OpStatus.Finished;
    }

    private static string UniqueName(Document doc, string stem)
    {
        var name = stem; int k = 2;
        while (doc.Features.Any(x => x.Name == name)) name = $"{stem} {k++}";
        return name;
    }

    internal static bool TryPoint(string text, out Vec3d p)
    {
        p = Vec3d.Zero;
        var parts = text.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is < 2 or > 3) return false;
        var v = new double[3];
        for (int i = 0; i < parts.Length; i++)
        {
            var s = parts[i].EndsWith("mm", StringComparison.OrdinalIgnoreCase) ? parts[i][..^2] : parts[i];
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return false;
        }
        p = new Vec3d(v[0], v[1], v[2]);
        return true;
    }

    public override string UndoLabel => $"Link {System.IO.Path.GetFileNameWithoutExtension(Path.Length > 0 ? Path : FilePath)}";
}

[Operator("link.update", "Update to Latest Version", Description = "Take a new copy of a linked model's source as it is saved now: the placement stays, later features rebuild.", Icon = "link_update")]
public sealed class LinkUpdateOp : LinkOperator
{
    [Prop("Force", Description = "Take a new copy even when the source did not change.")] public bool Force { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        if (LinkStatus.NotHere) return Fail(ctx, LinkStatus.NoLibraryHere);
        var f = Find(ctx);
        if (f == null) return NotFound(ctx);
        var lib = ctx.Session.Documents?.Library;
        var full = LinkStatus.SourceFullPath(f, lib);
        if (full == null)
        {
            LinkStatus.Refresh(ctx.Session);
            full = LinkStatus.SourceFullPath(f, lib);
        }
        if (full == null) return Fail(ctx, $"{f.SourceName} is not in the library any more: the local copy is used. Replace Source points the link to another design.");
        if (!Force)
        {
            try
            {
                if (LinkStatus.Same(f, ApxArchive.ReadStamp(full)))
                {
                    ctx.Report(ReportLevel.Info, $"{f.SourceName} is up to date.");
                    LinkStatus.Refresh(ctx.Session);
                    return OpStatus.Cancelled;
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { return Fail(ctx, $"Cannot read {f.SourceName}: {e.Message}"); }
        }
        if (Refusal(ctx, full) is { } no) return Fail(ctx, no);
        var copy = TakeCopy(ctx, full, out var problem);
        if (copy == null) return Fail(ctx, problem!);
        SayUnsaved(ctx, full, copy.Name);
        Store(ctx, f, copy, full, null);
        ctx.Session.Recompute();
        LinkStatus.Refresh(ctx.Session);
        if (f.Health == FeatureHealth.Error) return Fail(ctx, f.HealthMessage ?? "The linked model failed.");
        ctx.Report(ReportLevel.Info, $"Updated {f.Name} to the save of {copy.Stamp.SavedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "now"}.{Note(copy)}");
        return OpStatus.Finished;
    }
}

[Operator("link.replace", "Replace Source...", Description = "Point a linked model to another design and take a copy of it; the placement stays.", Icon = "link")]
public sealed class LinkReplaceOp : LinkOperator
{
    [Prop("Path", Subtype = PropSubtype.FilePath, Description = "The new source: its path in the library or its file.")] public string Path { get; set; } = "";
    [Prop("File Path", Subtype = PropSubtype.FilePath, Hidden = true)] public string FilePath { get; set; } = "";

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (Path.Length == 0 && FilePath.Length == 0)
        {
            var lib = ctx.Session.Documents?.Library;
            var p = ctx.Ui?.PickFile("Replace Source", false, new[] { ("TarazedCad design", "*.apx") }, lib != null ? System.IO.Path.Combine(lib.Root, "") : null);
            if (p == null) return OpStatus.Cancelled;
            Path = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (LinkStatus.NotHere) return Fail(ctx, LinkStatus.NoLibraryHere);
        var f = Find(ctx);
        if (f == null) return NotFound(ctx);
        var typed = Path.Length > 0 ? Path : FilePath;
        if (typed.Trim().Length == 0) return Fail(ctx, "Which design? Give its path in the library or its file.");
        var full = Resolve(ctx, typed);
        if (full == null) return Fail(ctx, $"No design at {typed}.");
        if (Refusal(ctx, full) is { } no) return Fail(ctx, no);
        var copy = TakeCopy(ctx, full, out var problem);
        if (copy == null) return Fail(ctx, problem!);
        SayUnsaved(ctx, full, copy.Name);
        var oldName = f.SourceName;
        Store(ctx, f, copy, full, null);
        // The component named after the old source takes the new source's name.
        if (ctx.Doc.FindComponent(f.TopComponentId) is { } top && top.Name == oldName) top.Name = copy.Name;
        ctx.Session.Recompute();
        LinkStatus.Refresh(ctx.Session);
        if (f.Health == FeatureHealth.Error) return Fail(ctx, f.HealthMessage ?? "The linked model failed.");
        ctx.Report(ReportLevel.Info, $"{f.Name} now links {copy.Name}.{Note(copy)}");
        return OpStatus.Finished;
    }
}

[Operator("link.break", "Break Link", Description = "A linked model's bodies become ordinary bodies of this design (an inserted STEP copy): they can be changed, and the source is no longer followed.", Icon = "unlink")]
public sealed class LinkBreakOp : LinkOperator
{
    public override OpStatus Execute(OpContext ctx)
    {
        var f = Find(ctx);
        if (f == null) return NotFound(ctx);
        var i = ctx.Doc.Features.IndexOf(f);
        // Same id: the bodies keep their keys, so later features keep their references.
        ctx.Doc.Features[i] = f.AsImport();
        ctx.Session.Recompute();
        ctx.Report(ReportLevel.Info, $"{f.Name} is no longer linked to {f.SourceName}: its bodies are ordinary bodies now.");
        return OpStatus.Finished;
    }
}

[Operator("link.open_source", "Open Source in a Tab", Description = "Open a linked model's source design in a tab of its own.", Icon = "open", Flags = OpFlags.Register)]
public sealed class LinkOpenSourceOp : LinkOperator
{
    public override OpStatus Execute(OpContext ctx)
    {
        if (LinkStatus.NotHere) return Fail(ctx, LinkStatus.NoLibraryHere);
        var f = Find(ctx);
        if (f == null) return NotFound(ctx);
        var full = LinkStatus.SourceFullPath(f, ctx.Session.Documents?.Library);
        if (full == null) return Fail(ctx, $"{f.SourceName} is not in the library any more: the local copy is used.");
        if (ctx.Session.Documents == null) return Fail(ctx, "Tabs belong to the desktop window: open the source with wm.open.");
        // (wm.open in a window with tabs: a design that is open already comes to the front.)
        return ctx.Session.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = full }) == OpStatus.Finished ? OpStatus.Finished : OpStatus.Cancelled;
    }
}

[Operator("link.status", "Linked Models", Description = "List the design's linked models and where each source stands (current, newer version, missing).", Icon = "link", Flags = OpFlags.Register)]
public sealed class LinkStatusOp : Operator
{
    /// <summary>The links as listed by the last run.</summary>
    public List<(string Name, string Source, LinkState State, string? Tip)> Result { get; } = new();

    public override OpStatus Execute(OpContext ctx)
    {
        LinkStatus.Refresh(ctx.Session);
        Result.Clear();
        var links = ctx.Doc.Features.OfType<LinkedModelFeature>().ToList();
        if (links.Count == 0) { ctx.Report(ReportLevel.Info, "The design has no linked models."); return OpStatus.Finished; }
        foreach (var f in links)
        {
            var where = f.SourcePath.Length > 0 ? f.SourcePath : f.SourceFile;
            Result.Add((f.Name, where, f.State, f.StateTip));
            var state = f.State switch
            {
                LinkState.Current => "current",
                LinkState.UpdateAvailable => "newer version",
                LinkState.Missing => "missing",
                LinkState.NotHere => "source not available here",
                _ => "unknown",
            };
            ctx.Report(f.State == LinkState.Missing ? ReportLevel.Warning : ReportLevel.Info, $"{f.Name}: {where}: {state}{(f.StateTip != null && f.State != LinkState.NotHere ? $" ({f.StateTip})" : "")}");
        }
        return OpStatus.Finished;
    }
}
