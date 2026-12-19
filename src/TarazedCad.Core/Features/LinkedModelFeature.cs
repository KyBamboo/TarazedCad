using System.Text.Json.Serialization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

/// <summary>Where a linked model's source stands compared with the copy the link holds (see <see cref="Session.LinkStatus"/>).</summary>
public enum LinkState
{
    /// <summary>Not looked at yet.</summary>
    Unknown,
    /// <summary>The source is as it was when the copy was taken.</summary>
    Current,
    /// <summary>The source was saved again since: Update to Latest Version takes the new one.</summary>
    UpdateAvailable,
    /// <summary>The source is not where the link says (deleted, trashed or moved where it cannot be followed): the copy is used.</summary>
    Missing,
    /// <summary>This host has no files to look in (the browser page): the copy is used, and nothing is marked.</summary>
    NotHere,
}

/// <summary>
/// Another design's bodies brought in as a linked model: one component named after the source design, holding a LOCAL
/// COPY of the source's visible solid bodies. The copy is a STEP file the session's kernel wrote from the source when
/// the link was made (or last updated); it is kept in this design (an attachment, saved inside the .apx like any
/// inserted STEP file) and read back the way Insert File reads STEP, so the link builds from the copy alone and never
/// needs the source. The link remembers where the source is (its path in the library, else its file) and the stamp of
/// the save it copied (version id and content hash), so the window can tell when the source was saved again or is gone.
/// The bodies are read-only: later features may use them but not change them (break the link to change them).
/// </summary>
[Feature("linked_model", "Linked Model", Category = "Insert", Icon = "link", Order = 11, Hidden = true,
    Description = "Another design's bodies, linked: a local copy kept in this design, with a mark when the source design was saved again or is gone.")]
public sealed class LinkedModelFeature : Feature, IDialogNote, IFeatureCommands, IFeatureMark
{
    [Prop("Source", ReadOnly = true, Order = -60, Description = "The design the bodies come from.")] public string SourceName { get; set; } = "";
    [Prop("Library Path", ReadOnly = true, Order = -59, Description = "Where the source design is in the library (empty when it is outside the library).")]
    public string SourcePath { get; set; } = "";
    [Prop("File", ReadOnly = true, Order = -58, Description = "The source design's file when the link was made or last updated.")]
    public string SourceFile { get; set; } = "";
    /// <summary>The source's save that the copy was taken from (its manifest's versionId; null for a file from before the stamps).</summary>
    public string? SourceVersion { get; set; }
    /// <summary>The source's content hash when the copy was taken.</summary>
    public string SourceHash { get; set; } = "";
    /// <summary>When that save was made (UTC).</summary>
    public DateTime? SourceSaved { get; set; }
    /// <summary>The local copy: a STEP file in <see cref="Document.Attachments"/>.</summary>
    public string AttachmentId { get; set; } = "";
    /// <summary>The component named after the source; its placement is where the linked model sits.</summary>
    public string TopComponentId { get; set; } = "";
    /// <summary>Node path in the copy's tree ("0", "0/1") → component id ("" = the top when the copy has several roots).</summary>
    public Dictionary<string, string> NodeComponents { get; set; } = new();
    /// <summary>Display-mesh bodies of the source that are not in the copy (a STEP file carries solids only).</summary>
    public int LeftOutMeshes { get; set; }
    /// <summary>Flat patterns of the source left out of the copy (the part laid flat for making it, not part of it).</summary>
    public int LeftOutFlats { get; set; }

    /// <summary>"1 flat pattern left out (...)": what the link's note and the insert report say.</summary>
    public static string FlatsNote(int n) =>
        $"{n} flat pattern{(n == 1 ? "" : "s")} left out (a flat pattern is the part laid flat for making it, not part of it).";

    /// <summary>Where the source stands (refreshed by the window; not saved).</summary>
    [JsonIgnore] public LinkState State { get; set; }
    /// <summary>One line about <see cref="State"/> for tooltips (null when there is nothing to say).</summary>
    [JsonIgnore] public string? StateTip { get; set; }

    /// <summary>A blue up-arrow when the source was saved again, a yellow triangle when the source is gone.</summary>
    [JsonIgnore] public string? MarkIcon => State switch { LinkState.UpdateAvailable => "link_update", LinkState.Missing => "warning", _ => null };
    [JsonIgnore] public string? MarkTip => State == LinkState.NotHere ? null : StateTip;

    [JsonIgnore]
    public IEnumerable<(string Label, string Operator, string Icon)> Commands => new[]
    {
        ("Update to Latest Version", "link.update", "link_update"),
        ("Break Link", "link.break", "unlink"),
        ("Open Source in a Tab", "link.open_source", "open"),
        ("Replace Source…", "link.replace", "link"),
    };

    /// <summary>The copy's file name (only its extension matters to the reader).</summary>
    public string CopyFileName => (SourceName.Length > 0 ? SourceName : "Linked") + ".step";

    public override string? MissingInput() => string.IsNullOrEmpty(AttachmentId) ? "No local copy." : null;

    public override string Summary() => $"Linked {SourceName}";

    [JsonIgnore]
    public string? DialogNote
    {
        get
        {
            var parts = new List<string>();
            if (StateTip != null) parts.Add(StateTip.EndsWith('.') ? StateTip : StateTip + ".");
            if (SourceSaved is { } t) parts.Add($"Copy of the save of {t.ToLocalTime():yyyy-MM-dd HH:mm}.");
            if (LeftOutFlats > 0) parts.Add(FlatsNote(LeftOutFlats));
            if (LeftOutMeshes > 0) parts.Add($"{LeftOutMeshes} display-mesh bod{(LeftOutMeshes == 1 ? "y is" : "ies are")} not linked (only solids are).");
            parts.Add("Linked bodies are read-only: break the link to change them.");
            return string.Join(" ", parts);
        }
    }

    public override void Evaluate(EvalContext ctx)
    {
        if (!ctx.Doc.Attachments.ContainsKey(AttachmentId))
            throw new FeatureException($"The local copy of {SourceName} is missing from the design.");
        // The copy is read exactly as Insert File reads a STEP file (same cache, same component and colour handling).
        AsImport().Evaluate(ctx);
    }

    /// <summary>
    /// The same bodies as an ordinary inserted STEP file: what the link evaluates through, and what Break Link puts in
    /// its place (same id, so the bodies keep their keys and later features keep their references).
    /// </summary>
    public ImportFeature AsImport() => new()
    {
        Id = Id, Name = Name, ComponentId = ComponentId, Suppressed = Suppressed, Note = Note,
        AttachmentId = AttachmentId, FileName = CopyFileName, Format = ImportFormat.Step,
        NodeComponents = new Dictionary<string, string>(NodeComponents), ConvertMeshes = true,
    };

    public override IEnumerable<string> OwnedComponents() =>
        NodeComponents.Values.Append(TopComponentId).Where(id => id.Length > 0).Distinct();

    public override void ReleaseComponents(ISet<string> ids)
    {
        foreach (var k in NodeComponents.Where(kv => ids.Contains(kv.Value)).Select(kv => kv.Key).ToList()) NodeComponents.Remove(k);
        if (ids.Contains(TopComponentId)) TopComponentId = "";
    }

    /// <summary>
    /// Makes (or, on an update, re-uses) the components mirroring the copy's tree: the top one named after the source,
    /// the copy's sub-assemblies below it. <paramref name="placement"/> is where a new link goes; null keeps the top
    /// component's placement (an update). Components of the old copy that the new one has no node for are released, and
    /// removed when nothing else fills them.
    /// </summary>
    public void SyncComponents(Document doc, ImportedDocument copy, Mat4d? placement)
    {
        var old = new Dictionary<string, string>(NodeComponents);
        NodeComponents.Clear();
        var roots = copy.Roots;
        var top = TopComponentId.Length > 0 ? doc.FindComponent(TopComponentId) : null;
        if (top == null)
        {
            var parent = doc.FindComponent(ComponentId)?.Id ?? doc.Root.Id;
            var stem = SourceName.Length > 0 ? SourceName : "Linked";
            var name = stem; int k = 2;
            while (doc.Components.Any(c => c.ParentId == parent && c.Name == name)) name = $"{stem} {k++}";
            top = new ComponentData { Id = Util.IdGen.New("c"), Name = name, ParentId = parent, IsImported = true };
            doc.Components.Add(top);
            TopComponentId = top.Id;
            placement ??= Mat4d.Identity;
        }
        // A single root is the top component itself (its placement, if any, goes into the top's); several roots hang below it.
        if (placement is { } at) top.Transform = roots.Count == 1 ? at * roots[0].Transform : at;
        if (roots.Count == 1)
        {
            NodeComponents["0"] = top.Id;
            int i = 0;
            foreach (var child in roots[0].Children) Make(child, $"0/{i++}", top.Id);
        }
        else
        {
            NodeComponents[""] = top.Id;
            int r = 0;
            foreach (var root in roots) Make(root, r++.ToString(), top.Id);
        }
        var gone = old.Values.Except(NodeComponents.Values).Where(id => id != top.Id).ToHashSet();
        if (gone.Count > 0)
        {
            var used = ComponentTree.Used(doc, new[] { this });
            ComponentTree.Remove(doc, gone.Where(id => !used.Contains(id)).ToHashSet());
        }

        void Make(ImportedNode node, string path, string parentId)
        {
            var comp = old.TryGetValue(path, out var id) && id != top.Id ? doc.FindComponent(id) : null;
            if (comp == null)
            {
                comp = new ComponentData { Id = Util.IdGen.New("c"), ParentId = parentId, IsImported = true };
                doc.Components.Add(comp);
            }
            comp.Name = string.IsNullOrWhiteSpace(node.Name) ? SourceName : node.Name;
            comp.ParentId = parentId;
            comp.Transform = node.Transform;
            NodeComponents[path] = comp.Id;
            int i = 0;
            foreach (var c in node.Children) Make(c, $"{path}/{i++}", comp.Id);
        }
    }

    /// <summary>The source that made a body, when the body comes from a linked model (null for every other body).</summary>
    public static LinkedModelFeature? Of(Document doc, EvalBody body) => doc.FindFeature(body.CreatedBy) as LinkedModelFeature;

    /// <summary>What a feature that tries to change a linked body is told.</summary>
    public static string ReadOnlyMessage(string sourceName) => $"This body is linked from {sourceName}: break the link to change it.";
}
