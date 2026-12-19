using System.Globalization;
using System.Text.RegularExpressions;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO.Kicad;
using TarazedCad.Core.Rna;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Ops;

/// <summary>
/// Inserts a KiCad 6+ board (.kicad_pcb) as a live reference: board body, a component per footprint with its 3D models,
/// and named outline / mounting-hole / connector references (see <see cref="KicadBoardFeature"/>).
/// </summary>
[Operator("insert.kicad", "Insert KiCad Board...", Description = "Insert a KiCad 6+ board (.kicad_pcb): board body with holes, footprint components with 3D models, and outline, mounting-hole and connector references for enclosure design.", Icon = "pcb")]
public sealed class InsertKicadOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";
    [Prop("Origin", Description = "KiCad point placed at the design origin.")] public KicadOrigin Origin { get; set; } = KicadOrigin.BoardCenter;
    [Prop("3D Model Folders", Description = "Folders for ${KICAD*_3DMODEL_DIR} model paths, ';'-separated (the board's folder and KICAD*_3DMODEL_DIR environment variables are searched too).")]
    public string ModelFolders { get; set; } = "";
    [Prop("Components", Description = "Footprint components with 3D models or placeholders.")] public bool Components { get; set; } = true;
    [Prop("Connector Prefixes")] public string ConnectorPrefixes { get; set; } = "J,P";
    [Prop("Minimum Hole", Subtype = PropSubtype.Distance)] public string MinHole { get; set; } = "0.6 mm";

    /// <summary>The inserted feature (after a successful run).</summary>
    public string? FeatureId { get; private set; }

    public override bool Poll(OpContext ctx) { PollMessage = "Finish the sketch first."; return ctx.Session.ActiveSketchId == null; }

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            var p = ctx.Ui?.PickFile("Insert KiCad Board", false, new[] { ("KiCad board", "*.kicad_pcb") });
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (!File.Exists(FilePath)) return Fail(ctx, $"File not found: {FilePath}");
        var full = Path.GetFullPath(FilePath);
        var name = Path.GetFileName(full);
        var bytes = File.ReadAllBytes(full);
        KicadBoard board;
        try { board = KicadBoard.Read(bytes); }
        catch (KicadFormatException e) { return Fail(ctx, $"Cannot read {name}: {e.Message}"); }

        // Steps: build the feature, store the board file as an attachment (the design stays self-contained), create
        // the board and footprint components, find and embed the 3D model files, then insert and evaluate. If the
        // evaluation fails, everything added is taken out again so the design is as before.
        var f = new KicadBoardFeature
        {
            FileName = name, SourcePath = full, OriginMode = Origin, ModelFolders = ModelFolders, Components = Components,
            ConnectorPrefixes = ConnectorPrefixes, MinHole = MinHole, SourceTime = File.GetLastWriteTimeUtc(full),
        };
        // The KiCad point (KiCad coordinates: mm, Y pointing down the page) that becomes the design's origin.
        var origin = KicadSync.OriginFor(board, Origin, out var originProblem);
        if (originProblem != null) return Fail(ctx, $"{name}: {originProblem}");
        f.Origin = origin;
        f.AttachmentId = IdGen.New("a");
        ctx.Doc.Attachments[f.AttachmentId] = bytes;
        f.Name = KicadSync.UniqueFeatureName(ctx.Doc, f.BoardName);
        KicadSync.SyncComponents(ctx.Doc, f, board, null);
        f.ComponentId = f.BoardComponentId;
        var models = KicadSync.FindModels(ctx.Doc, f, board, Path.GetDirectoryName(full));
        models.Apply(ctx.Doc, f);
        int found = models.Found;
        var missing = models.Missing;
        ctx.Doc.InsertFeature(f);
        ctx.Session.Recompute();
        if (f.Health == FeatureHealth.Error)
        {
            var msg = f.HealthMessage ?? "Import failed.";
            ctx.Doc.RemoveFeature(f.Id);
            KicadSync.RemoveComponents(ctx.Doc, f);
            ctx.Session.Recompute();
            return Fail(ctx, $"{name}: {msg}");
        }
        // The board's derived references (outline sketches, planes, axes) only exist after evaluation, so they are
        // hidden afterwards.
        KicadSync.HideNewReferences(ctx.Session.State, ctx.Doc, f);
        FeatureId = f.Id;
        ctx.Report(ReportLevel.Info, KicadSync.Describe(board, f, found, missing));
        if (missing.Count > 0) ctx.Report(ReportLevel.Warning, KicadSync.MissingModelsMessage(f));
        foreach (var w in board.Warnings.Take(2)) ctx.Report(ReportLevel.Warning, $"{name}: {w}");
        if (f.Health == FeatureHealth.Warning && f.HealthMessage != null) ctx.Report(ReportLevel.Warning, $"{name}: {f.HealthMessage}");
        return OpStatus.Finished;
    }

    public override string UndoLabel => $"Insert {Path.GetFileName(FilePath)}";
}

/// <summary>
/// Re-reads an inserted KiCad board from disk (Update from File): footprint components keep their ids and names follow
/// the references, moved parts move, new ones are added and removed ones deleted; the outline, mounting-hole and
/// connector references keep their names, so holes and cut-outs built on them recompute. Reports what changed.
/// </summary>
[Operator("insert.kicad_resync", "Update from File", Description = "Re-read an inserted KiCad board from its file, keeping component and reference names; reports added, removed and moved footprints.", Icon = "refresh")]
public sealed class KicadResyncOp : Operator
{
    [Prop("Feature", Description = "KiCad board feature (id or name); empty = the selected or only one.")] public string Feature { get; set; } = "";
    [Prop("File Path", Subtype = PropSubtype.FilePath, Description = "Read this file instead (it becomes the board's source).")] public string FilePath { get; set; } = "";
    [Prop("Origin", Description = "Empty keeps the origin; BoardCenter, AuxOrigin, GridOrigin or PageOrigin sets it anew (BoardCenter re-centres).")]
    public string Origin { get; set; } = "";
    [Prop("Force", Description = "Re-read even when the file did not change.")] public bool Force { get; set; }

    /// <summary>What the last run changed.</summary>
    public KicadSyncReport? Result { get; private set; }

    public override bool Poll(OpContext ctx)
    {
        PollMessage = "The design has no KiCad board.";
        return ctx.Doc.Features.OfType<KicadBoardFeature>().Any();
    }

    public override OpStatus Execute(OpContext ctx)
    {
        var f = Find(ctx);
        if (f == null) return Fail(ctx, Feature.Length > 0 ? $"No KiCad board '{Feature}'." : "Select the KiCad board to update.");
        var path = FilePath.Length > 0 ? FilePath : f.SourcePath;
        if (!File.Exists(path)) return Fail(ctx, $"{f.Name}: the board file {path} was not found (pass file_path to point to its new location).");
        var full = Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(full);
        KicadBoard board;
        try { board = KicadBoard.Read(bytes); }
        catch (KicadFormatException e) { return Fail(ctx, $"Cannot read {Path.GetFileName(full)}: {e.Message}"); }
        // The previously embedded copy: byte-compared to detect "file unchanged", and parsed so footprints can be
        // matched old-to-new (moved, renamed, removed). A copy that no longer parses is simply not used for matching.
        KicadBoard? old = null;
        bool same = false;
        if (ctx.Doc.Attachments.TryGetValue(f.AttachmentId, out var oldBytes))
        {
            same = oldBytes.AsSpan().SequenceEqual(bytes);
            try { old = KicadCache.Board(f.AttachmentId, oldBytes); } catch (KicadFormatException) { }
        }
        var origin = f.Origin;
        var mode = f.OriginMode;
        if (Origin.Trim().Length > 0)
        {
            if (!Enum.TryParse(Origin.Replace(" ", ""), true, out mode)) return Fail(ctx, $"Unknown origin '{Origin}' (BoardCenter, AuxOrigin, GridOrigin, PageOrigin).");
            origin = KicadSync.OriginFor(board, mode, out var problem);
            if (problem != null) return Fail(ctx, problem);
        }
        bool originChanged = !origin.Equals(f.Origin);
        // Decide whether anything changes before touching the design: an operator that changes nothing returns
        // Cancelled, so no undo step or history version is recorded (Blender semantics).
        var models = KicadSync.FindModels(ctx.Doc, f, board, Path.GetDirectoryName(full));
        bool pathChanged = full != f.SourcePath;
        if (same && !originChanged && !pathChanged && models.SameAs(f) && !Force)
        {
            Result = new KicadSyncReport(new(), new(), new(), new(), models.Found, models.Missing, Unchanged: true);
            ctx.Report(ReportLevel.Info, $"{f.Name} is up to date with {f.FileName}.");
            return OpStatus.Cancelled;
        }
        // Attachments are append-only (undo snapshots share them), so new content gets a new id instead of
        // overwriting the old bytes; undoing the update then still finds the old board.
        if (!same) { f.AttachmentId = IdGen.New("a"); ctx.Doc.Attachments[f.AttachmentId] = bytes; }
        f.SourcePath = full; f.FileName = Path.GetFileName(full); f.SourceTime = File.GetLastWriteTimeUtc(full);
        f.Origin = origin; f.OriginMode = mode;
        var report = KicadSync.SyncComponents(ctx.Doc, f, board, old);
        models.Apply(ctx.Doc, f);
        var missing = models.Missing;
        report = report with { ModelsFound = models.Found, MissingModels = missing };
        Result = report;
        ctx.Session.Recompute();
        KicadSync.HideNewReferences(ctx.Session.State, ctx.Doc, f);
        ctx.Report(f.Health == FeatureHealth.Error ? ReportLevel.Error : ReportLevel.Info, $"Updated {f.Name} from {f.FileName}: {report.Summary()}");
        if (missing.Count > 0) ctx.Report(ReportLevel.Warning, KicadSync.MissingModelsMessage(f));
        // Only features after the board in the timeline can depend on it.
        var broken = ctx.Doc.Features.Skip(ctx.Doc.IndexOf(f.Id) + 1).Where(x => x.Health == FeatureHealth.Error).Select(x => x.Name).ToList();
        if (broken.Count > 0) ctx.Report(ReportLevel.Warning, $"Features that no longer compute: {string.Join(", ", broken.Take(5))}.");
        return OpStatus.Finished;
    }

    private KicadBoardFeature? Find(OpContext ctx)
    {
        // Which board: the named one; else one whose feature or derived reference is selected; else the owner of a
        // selected body; else the only (or last) board in the timeline.
        var all = ctx.Doc.Features.OfType<KicadBoardFeature>().ToList();
        if (Feature.Length > 0)
            return all.FirstOrDefault(x => x.Id == Feature) ?? all.FirstOrDefault(x => string.Equals(x.Name, Feature, StringComparison.OrdinalIgnoreCase));
        var sel = ctx.Selection.Items.Select(i => i.Kind == SelKind.Feature ? i.Key : DerivedReferences.TryParse(i.Key, out var fid, out _) ? fid : null)
            .Select(id => all.FirstOrDefault(x => x.Id == id)).FirstOrDefault(x => x != null);
        if (sel != null) return sel;
        // A selected body of the board or of a footprint component.
        foreach (var i in ctx.Selection.Items)
            if (ctx.Session.State.Body(i.Key) is { } b && all.FirstOrDefault(x => b.CreatedBy == x.Id) is { } owner) return owner;
        return all.Count == 1 ? all[0] : all.LastOrDefault();
    }
}

/// <summary>What an update changed.</summary>
public sealed record KicadSyncReport(List<string> Added, List<string> Removed, List<(string Reference, double Distance, double Rotation, bool Flipped)> Moved,
    List<(string From, string To)> Renamed, int ModelsFound = 0, List<string>? MissingModels = null, bool Unchanged = false)
{
    public string Summary()
    {
        var parts = new List<string>();
        if (Moved.Count > 0)
            parts.Add($"{Moved.Count} moved (" + string.Join(", ", Moved.Take(6).Select(m =>
                m.Reference + (m.Distance > 1e-6 ? $" {m.Distance.ToString("0.###", CultureInfo.InvariantCulture)} mm" : "")
                + (Math.Abs(m.Rotation) > 1e-9 ? $" {m.Rotation.ToString("0.#", CultureInfo.InvariantCulture)}°" : "") + (m.Flipped ? " flipped" : ""))) + (Moved.Count > 6 ? ", …" : "") + ")");
        if (Added.Count > 0) parts.Add($"{Added.Count} added ({string.Join(", ", Added.Take(8))}{(Added.Count > 8 ? ", …" : "")})");
        if (Removed.Count > 0) parts.Add($"{Removed.Count} removed ({string.Join(", ", Removed.Take(8))}{(Removed.Count > 8 ? ", …" : "")})");
        if (Renamed.Count > 0) parts.Add($"{Renamed.Count} renamed ({string.Join(", ", Renamed.Take(6).Select(r => r.From + "→" + r.To))})");
        if (parts.Count == 0) parts.Add("no footprint changes");
        var missing = MissingModels ?? new List<string>();
        parts.Add($"{ModelsFound} model file(s)" + (missing.Count > 0 ? $", {missing.Count} missing ({string.Join(", ", missing.Take(4).Select(Path.GetFileName))}{(missing.Count > 4 ? ", …" : "")})" : ""));
        return string.Join("; ", parts) + ".";
    }
}

/// <summary>Shared steps of inserting and updating a KiCad board.</summary>
public static class KicadSync
{
    /// <summary>
    /// The KiCad point (KiCad coordinates, mm, Y down) that becomes the design origin: the board's auxiliary (drill
    /// and place) origin, its grid origin, the page corner (0,0), or by default the centre of the board outline's
    /// bounding box (of the footprint positions when there is no outline).
    /// </summary>
    public static Vec2d OriginFor(KicadBoard board, KicadOrigin mode, out string? problem)
    {
        problem = null;
        switch (mode)
        {
            case KicadOrigin.AuxOrigin: return board.AuxOrigin;
            case KicadOrigin.GridOrigin: return board.GridOrigin;
            case KicadOrigin.PageOrigin: return Vec2d.Zero;
            default:
                {
                    // Measured in world orientation (Y up, zero origin), then converted back to KiCad coordinates.
                    var geo = new KicadGeometry(board, Vec2d.Zero);
                    var regions = geo.Outline(out _);
                    var box = TarazedCad.Mathematics.Box2d.Empty;
                    foreach (var r in regions) box.Add(r.Bounds());
                    if (box.IsEmpty)
                    {
                        foreach (var fp in board.Footprints) box.Add(geo.ToWorld(fp.Position));
                        if (box.IsEmpty) { problem = "The board has no outline and no footprints."; return Vec2d.Zero; }
                    }
                    var c = geo.ToKicad(box.Center);
                    // Keep KiCad's 1 nm grid so positions stay exact decimal millimetres.
                    return new Vec2d(Math.Round(c.X, 6), Math.Round(c.Y, 6));
                }
        }
    }

    public static string UniqueFeatureName(Document doc, string stem)
    {
        var name = stem; int k = 2;
        while (doc.Features.Any(x => x.Name == name)) name = $"{stem} {k++}";
        return name;
    }

    /// <summary>
    /// Creates or updates the board component and one child component per footprint (named by reference, placed like
    /// KiCad places it). Footprints are matched by UUID, then by reference; components of removed footprints are deleted.
    /// </summary>
    public static KicadSyncReport SyncComponents(Document doc, KicadBoardFeature f, KicadBoard board, KicadBoard? old)
    {
        var bc = doc.FindComponent(f.BoardComponentId);
        if (bc == null)
        {
            bc = new ComponentData { Id = IdGen.New("c"), Name = UniqueComponentName(doc, f.BoardName), ParentId = doc.FindComponent(f.ComponentId)?.Id ?? doc.Root.Id, IsImported = true };
            doc.Components.Add(bc);
            f.BoardComponentId = bc.Id;
        }
        // Footprint Key = its KiCad UUID (or reference when it has none). The previous board's footprints are indexed
        // by key and by reference (GroupBy/First tolerates duplicates); map collects key → component id afresh.
        var geo = new KicadGeometry(board, f.Origin);
        var oldByKey = old?.Footprints.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First()) ?? new();
        var oldByRef = old?.Footprints.GroupBy(x => x.Reference).ToDictionary(g => g.Key, g => g.First()) ?? new();
        var map = new Dictionary<string, string>();
        var added = new List<string>(); var moved = new List<(string, double, double, bool)>(); var renamed = new List<(string, string)>();
        var usedComponents = new HashSet<string>();
        foreach (var fp in board.Footprints)
        {
            KicadFootprint? prev = oldByKey.GetValueOrDefault(fp.Key);
            string? id = f.FootprintComponents.GetValueOrDefault(fp.Key);
            if ((id == null || doc.FindComponent(id) == null) && oldByRef.TryGetValue(fp.Reference, out var byRef) && !board.Footprints.Any(o => o != fp && o.Key == byRef.Key))
            {
                // Same reference, new UUID (footprint replaced in KiCad): keep the component.
                prev ??= byRef;
                id = f.FootprintComponents.GetValueOrDefault(byRef.Key);
            }
            // A component can serve only one footprint; a second claim on it gets a new component.
            var comp = id != null && !usedComponents.Contains(id) ? doc.FindComponent(id) : null;
            if (comp == null)
            {
                comp = new ComponentData { Id = IdGen.New("c"), Name = fp.Reference, ParentId = bc.Id, IsImported = true };
                doc.Components.Add(comp);
                if (old != null) added.Add(fp.Reference);
            }
            else if (prev != null)
            {
                if (prev.Reference != fp.Reference) renamed.Add((prev.Reference, fp.Reference));
                var d = Vec2d.Distance(prev.Position, fp.Position);
                var rot = NormalizeDegrees(fp.Angle - prev.Angle);
                if (d > 1e-6 || Math.Abs(rot) > 1e-9 || prev.Side != fp.Side) moved.Add((fp.Reference, d, rot, prev.Side != fp.Side));
            }
            // Name, parent and placement are always rewritten from the board file: KiCad owns them.
            usedComponents.Add(comp.Id);
            comp.Name = fp.Reference;
            comp.ParentId = bc.Id;
            comp.Transform = geo.FootprintPlacement(fp);
            map[fp.Key] = comp.Id;
        }
        var removed = new List<string>();
        foreach (var (key, cid) in f.FootprintComponents)
        {
            if (usedComponents.Contains(cid)) continue;
            var c = doc.FindComponent(cid);
            removed.Add(oldByKey.GetValueOrDefault(key)?.Reference ?? c?.Name ?? key);
            RemoveComponentTree(doc, cid);
            // Body overrides (appearance, visibility) of the removed footprint's bodies go too.
            var prefix = $"{f.Id}.fp.{key}.";
            foreach (var k in doc.Bodies.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList()) doc.Bodies.Remove(k);
        }
        f.FootprintComponents = map;
        return new KicadSyncReport(added, removed, moved, renamed);
    }

    // Angle difference wrapped into (-180°, 180°], so a turn from 350° to 10° reads as +20°.
    private static double NormalizeDegrees(double a)
    {
        a %= 360;
        if (a > 180) a -= 360;
        if (a <= -180) a += 360;
        return a;
    }

    private static string UniqueComponentName(Document doc, string stem)
    {
        var name = stem; int k = 2;
        while (doc.Components.Any(c => c.Name == name)) name = $"{stem} {k++}";
        return name;
    }

    private static void RemoveComponentTree(Document doc, string id)
    {
        foreach (var child in doc.Components.Where(c => c.ParentId == id).Select(c => c.Id).ToList()) RemoveComponentTree(doc, child);
        doc.Components.RemoveAll(c => c.Id == id);
    }

    /// <summary>Removes the board and footprint components of a feature (failed insert).</summary>
    public static void RemoveComponents(Document doc, KicadBoardFeature f)
    {
        if (f.BoardComponentId.Length > 0) RemoveComponentTree(doc, f.BoardComponentId);
    }

    /// <summary>Model files found for a board: attachment per model path (new files carry their bytes until applied).</summary>
    public sealed class ModelResolution
    {
        /// <summary>Model path as written in the board → attachment id holding the file's bytes.</summary>
        public Dictionary<string, string> Attachments { get; } = new();
        /// <summary>Model path as written in the board → the file it was resolved to on disk.</summary>
        public Dictionary<string, string> Sources { get; } = new();
        /// <summary>Model paths for which no file and no earlier embedded copy was found.</summary>
        public List<string> Missing { get; } = new();
        /// <summary>
        /// Attachment id → bytes of files not embedded yet (added to the document by <see cref="Apply"/>).
        /// </summary>
        public Dictionary<string, byte[]> NewFiles { get; } = new();
        /// <summary>Number of distinct model files embedded.</summary>
        public int Found { get; set; }

        /// <summary>True when applying would not change the feature.</summary>
        public bool SameAs(KicadBoardFeature f) =>
            NewFiles.Count == 0 && Missing.SequenceEqual(f.MissingModels)
            && Attachments.Count == f.ModelAttachments.Count && Attachments.All(kv => f.ModelAttachments.TryGetValue(kv.Key, out var v) && v == kv.Value)
            && Sources.Count == f.ModelSources.Count && Sources.All(kv => f.ModelSources.TryGetValue(kv.Key, out var v) && v == kv.Value);

        public void Apply(Document doc, KicadBoardFeature f)
        {
            foreach (var (id, bytes) in NewFiles) doc.Attachments[id] = bytes;
            f.ModelAttachments = new Dictionary<string, string>(Attachments);
            f.ModelSources = new Dictionary<string, string>(Sources);
            f.MissingModels = new List<string>(Missing);
        }
    }

    /// <summary>
    /// Finds every footprint model file (one attachment per distinct file; unchanged files keep their attachment). A
    /// model that cannot be found keeps the copy embedded earlier, if any. Changes nothing until applied.
    /// </summary>
    public static ModelResolution FindModels(Document doc, KicadBoardFeature f, KicadBoard board, string? boardDir)
    {
        var folders = f.ModelFolders.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        var r = new ModelResolution();
        // Resolved file on disk → attachment id, so several model paths that resolve to one file share one copy.
        var byFile = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in board.Footprints.SelectMany(fp => fp.Models).Where(m => !m.Hidden).Select(m => m.Path).Distinct())
        {
            var file = KicadModels.Resolve(path, boardDir, folders);
            byte[]? bytes = null;
            if (file != null && !byFile.ContainsKey(file))
            {
                try { bytes = File.ReadAllBytes(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { file = null; }
            }
            if (file == null)
            {
                if (f.ModelAttachments.TryGetValue(path, out var kept) && doc.Attachments.ContainsKey(kept))
                {
                    r.Attachments[path] = kept;
                    r.Sources[path] = f.ModelSources.GetValueOrDefault(path, path);
                }
                else r.Missing.Add(path);
                continue;
            }
            if (!byFile.TryGetValue(file, out var id))
            {
                bytes ??= File.ReadAllBytes(file);
                // Reuse an embedded copy with the same content (this path's previous file, or another model path's).
                id = f.ModelAttachments.Values.Distinct().FirstOrDefault(a => doc.Attachments.TryGetValue(a, out var pb) && pb.AsSpan().SequenceEqual(bytes))
                     ?? r.NewFiles.FirstOrDefault(kv => kv.Value.AsSpan().SequenceEqual(bytes)).Key;
                if (id == null) { id = IdGen.New("a"); r.NewFiles[id] = bytes; }
                byFile[file] = id;
            }
            r.Attachments[path] = id;
            r.Sources[path] = file;
        }
        r.Found = r.Attachments.Values.Distinct().Count();
        return r;
    }

    /// <summary>
    /// New board-wide references (outline sketches, board planes, the Mounting Holes sketch) start hidden; per-part
    /// references (a refdes axis with its face sketch, which share one key and one eye) stay visible. Remembers every key.
    /// </summary>
    public static void HideNewReferences(EvalState state, Document doc, KicadBoardFeature f)
    {
        // KnownReferences remembers every key seen before, so a reference the user chose to show is not hidden
        // again on the next update.
        var known = f.KnownReferences.ToHashSet();
        var refs = DerivedReferences.Of(state, f.Id).ToList();
        var axes = refs.Where(r => r.Kind == nameof(ConstructionKind.Axis)).Select(r => r.Key).ToHashSet();
        foreach (var (key, _, kind) in refs)
        {
            if (!known.Add(key)) continue;
            if (!axes.Contains(key)) doc.HiddenItems.Add(key);
            f.KnownReferences.Add(key);
        }
    }

    /// <summary>Which footprints show placeholders because their model files were not found, and how to fix it.</summary>
    public static string MissingModelsMessage(KicadBoardFeature f)
    {
        var files = f.MissingModels.Select(Path.GetFileName).ToList();
        return $"{f.FileName}: {files.Count} 3D model file(s) not found, placeholders used: {string.Join(", ", files.Take(6))}{(files.Count > 6 ? ", …" : "")}. "
             + "Set the board's 3D Model Folders (or KICADn_3DMODEL_DIR) and run Update from File.";
    }

    public static string Describe(KicadBoard board, KicadBoardFeature f, int found, List<string> missing)
    {
        var geo = new KicadGeometry(board, f.Origin);
        var mounts = KicadBoardFeature.MountingHoles(board, geo);
        var connectors = board.Footprints.Where(f.IsConnector).Select(x => x.Reference).ToList();
        var by = board.GeneratorVersion.Length > 0 ? $"KiCad {board.GeneratorVersion}" : $"format {board.Version}";
        var s = $"Inserted {f.FileName} ({by}, {board.Thickness.ToString("0.###", CultureInfo.InvariantCulture)} mm): {board.Footprints.Count} footprint(s), "
              + $"{mounts.Count} mounting hole(s){(mounts.Count > 0 ? " (" + string.Join(", ", mounts.Take(6).Select(m => m.Name)) + ")" : "")}, "
              + $"{connectors.Count} connector(s){(connectors.Count > 0 ? " (" + string.Join(", ", connectors.Take(8)) + ")" : "")}; {found} model file(s) embedded";
        if (missing.Count > 0) s += $", {missing.Count} missing (placeholders): {string.Join(", ", missing.Take(5).Select(Path.GetFileName))}{(missing.Count > 5 ? ", …" : "")}";
        return s + ".";
    }
}

/// <summary>
/// Finds KiCad 3D model files. Paths may use ${KIPRJMOD} (the board's folder), ${KICADn_3DMODEL_DIR} / ${KISYS3DMOD}
/// (the configured model folders, the matching environment variables, then the standard KiCad install folders) or any
/// environment variable; relative paths are tried against the board's folder and the model folders. A .wrl model is
/// replaced by the .step/.stp of the same name when one exists (KiCad's libraries ship both; STEP is exact).
/// </summary>
public static class KicadModels
{
    // A leading path variable, ${NAME} or $(NAME), plus the separator after it; for
    // "${KICAD8_3DMODEL_DIR}/Lib.3dshapes/x.wrl" group 1 is KICAD8_3DMODEL_DIR. (The brackets need not match.)
    private static readonly Regex Var = new(@"^\$[\{\(]([A-Za-z0-9_]+)[\}\)][/\\]?", RegexOptions.Compiled);

    /// <summary>
    /// The user's KiCad 3D model folders (application preference, ';'-separated), searched for every board after the
    /// board's own 3D Model Folders. Set by the UI from its preferences.
    /// </summary>
    public static string PreferenceFolders { get; set; } = "";

    /// <summary>The first existing file for a footprint's model path (full path), or null.</summary>
    public static string? Resolve(string modelPath, string? boardDir, IReadOnlyList<string> folders)
    {
        folders = folders.Concat(PreferenceFolders.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Distinct().ToList();
        foreach (var c in Candidates(modelPath, boardDir, folders))
            foreach (var v in Variants(c))
                if (File.Exists(v)) return Path.GetFullPath(v);
        // Last resort: the file name anywhere below the board's folder (projects often carry their own model folder).
        if (boardDir != null)
        {
            var stem = Path.GetFileNameWithoutExtension(modelPath.Replace('\\', '/'));
            return ProjectModels(boardDir)[stem].Where(File.Exists)
                .OrderBy(p => Path.GetExtension(p).ToLowerInvariant() is ".step" or ".stp" ? 0 : 1).ThenBy(p => p.Length).FirstOrDefault();
        }
        return null;
    }

    private static readonly Dictionary<string, (DateTime At, ILookup<string, string> Files)> ProjectIndex = new();

    /// <summary>Model files below a board's folder by file stem (4 levels, at most 50 000 files looked at, cached for 10 s).</summary>
    private static ILookup<string, string> ProjectModels(string dir)
    {
        lock (ProjectIndex)
        {
            if (ProjectIndex.TryGetValue(dir, out var hit) && (DateTime.UtcNow - hit.At).TotalSeconds < 10) return hit.Files;
            var files = new List<string>();
            try
            {
                if (Directory.Exists(dir))
                {
                    var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
                    int seen = 0;
                    foreach (var f in Directory.EnumerateFiles(dir, "*", opts))
                    {
                        if (++seen > 50000) break;
                        if (Path.GetExtension(f).ToLowerInvariant() is ".step" or ".stp" or ".wrl") files.Add(f);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var lookup = files.ToLookup(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase);
            ProjectIndex[dir] = (DateTime.UtcNow, lookup);
            return lookup;
        }
    }

    /// <summary>Candidate paths in search order (before extension variants).</summary>
    public static IEnumerable<string> Candidates(string modelPath, string? boardDir, IReadOnlyList<string> folders)
    {
        // Lazily yields each distinct candidate once (seen); Resolve stops at the first that exists, so the order
        // below is the search priority.
        var p = modelPath.Trim().Replace('\\', '/');
        var m = Var.Match(p);
        var seen = new HashSet<string>();
        IEnumerable<string> Under(IEnumerable<string?> roots, string rest)
        {
            foreach (var r in roots)
                if (!string.IsNullOrWhiteSpace(r))
                {
                    var c = Path.Combine(r, rest);
                    if (seen.Add(c)) yield return c;
                }
        }
        string rest;
        if (m.Success)
        {
            var name = m.Groups[1].Value;
            rest = p[m.Length..];
            if (name == "KIPRJMOD") foreach (var c in Under(new[] { boardDir }, rest)) yield return c;
            else if (name == "KISYS3DMOD" || Regex.IsMatch(name, @"^KICAD\d*_3DMODEL_DIR$"))
                foreach (var c in Under(ModelRoots(name, folders), rest)) yield return c;
            else
                foreach (var c in Under(new[] { Environment.GetEnvironmentVariable(name) }.Concat(folders), rest)) yield return c;
        }
        else if (Path.IsPathRooted(p))
        {
            if (seen.Add(p)) yield return p;
            rest = Path.GetFileName(p);
        }
        else
        {
            rest = p;
            foreach (var c in Under(new[] { boardDir }.Concat(folders).Concat(ModelRoots("", folders)), rest)) yield return c;
        }
        // The library folder and file name, or the bare file name, next to the board and in the model folders.
        var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var tails = new List<string>();
        if (parts.Length >= 2) tails.Add(Path.Combine(parts[^2], parts[^1]));
        if (parts.Length >= 1) tails.Add(parts[^1]);
        foreach (var tail in tails)
            foreach (var c in Under(new[] { boardDir }.Concat(folders), tail)) yield return c;
    }

    // Folders a ${KICADn_3DMODEL_DIR} path may live under, in order: the user's folders, the variable named in the
    // path, the same variable for every KiCad version newest first (so a path written by one version still finds
    // another version's libraries), the old KISYS3DMOD, then the default install folders. Unset variables yield null,
    // which Candidates skips.
    private static IEnumerable<string?> ModelRoots(string variable, IReadOnlyList<string> folders)
    {
        foreach (var f in folders) yield return f;
        if (variable.Length > 0) yield return Environment.GetEnvironmentVariable(variable);
        for (int v = 12; v >= 6; v--) yield return Environment.GetEnvironmentVariable($"KICAD{v}_3DMODEL_DIR");
        yield return Environment.GetEnvironmentVariable("KISYS3DMOD");
        // Standard install locations.
        yield return "/usr/share/kicad/3dmodels";
        yield return "/usr/local/share/kicad/3dmodels";
        yield return "/Applications/KiCad/KiCad.app/Contents/SharedSupport/3dmodels";
        foreach (var ver in new[] { "10.0", "9.0", "8.0", "7.0", "6.0" })
            yield return $@"C:\Program Files\KiCad\{ver}\share\kicad\3dmodels";
    }

    /// <summary>STEP files first for .wrl references; case variants of the extension for case-sensitive file systems.</summary>
    private static IEnumerable<string> Variants(string path)
    {
        var ext = Path.GetExtension(path);
        var stem = path[..^ext.Length];
        var lower = ext.ToLowerInvariant();
        if (lower is ".wrl" or ".vrml")
        {
            foreach (var e in new[] { ".step", ".stp", ".STEP", ".STP" }) yield return stem + e;
            yield return path;
            yield return stem + (ext == lower ? ext.ToUpperInvariant() : lower);
        }
        else
        {
            yield return path;
            if (lower is ".step" or ".stp")
                foreach (var e in new[] { ".step", ".stp", ".STEP", ".STP" }) if (e != ext) yield return stem + e;
        }
    }
}
