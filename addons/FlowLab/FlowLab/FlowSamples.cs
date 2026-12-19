using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;

namespace FlowLab;

// The Flow samples open showing their flow. Working a study out takes minutes, too long to wait for when a sample is
// opened, so each sample ships the result beside its script (samples/flow/<name>.flow): the script builds the design
// and its study, then hands the study that file. The file holds the key of what it was worked out from (the settings
// and the design's triangles), and it is taken only if the key is the study's own: a sample changed since its result
// was made opens with its study marked "not run yet" and says so, never with the flow of another shape.

[Operator("flow.use_stored", "Use Stored Result", Description = "Give a study a result worked out earlier and kept in a file (the Flow samples): taken only if it is for this very design and these settings.", Icon = "flow_results", Flags = OpFlags.Register | OpFlags.Internal)]
public sealed class FlowUseStoredOp : Operator
{
    [Prop("Study", Description = "The study by name; empty = the selected one, or the last.")] public string Study { get; set; } = "";
    [Prop("File", Subtype = PropSubtype.FilePath, Description = "The result file (beside the script that names it).")] public string File { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var session = ctx.Session;
        var study = Studies.Find(session, Study);
        if (study == null) return Fail(ctx, $"There is no flow study '{Study}'.");
        if (study.CurrentKey == null) { session.Recompute(); study = session.Doc.FindFeature(study.Id) as FlowStudyFeature ?? study; }
        if (study.CurrentKey == null) return Fail(ctx, $"{study.Name} cannot be set up: {study.HealthMessage ?? "see the study"}.");
        if (string.IsNullOrWhiteSpace(File) || !System.IO.File.Exists(File))
        {
            ctx.Report(ReportLevel.Warning, $"{study.Name}: its stored result ({Path.GetFileName(File)}) is not here; Run works it out.");
            return OpStatus.Finished;
        }
        var bytes = System.IO.File.ReadAllBytes(File);
        var stored = FlowStore.Unpack(bytes);
        if (stored == null) return Fail(ctx, $"{Path.GetFileName(File)} is not a flow result this version can read.");
        if (stored.Value.Key != study.CurrentKey)
        {
            ctx.Report(ReportLevel.Warning, $"{study.Name}: the stored result in {Path.GetFileName(File)} was worked out for another version of this design or other settings, so it is not used; Run works it out.");
            return OpStatus.Finished;
        }
        FlowStore.Put(session.Doc, study.AttachmentId, bytes, stored.Value.Key, stored.Value.Result);
        study.ResultStamp = stored.Value.Key + ":stored";
        session.Recompute();
        ctx.Report(ReportLevel.Info, $"{study.Name}: {FlowSummary.State(stored.Value.Result)}. {FlowSummary.Numbers(stored.Value.Result)}");
        return OpStatus.Finished;
    }
}

[Operator("flow.save_stored", "Save Result to File", Description = "Write a study's result, with the key of what it was worked out from, to a file that flow.use_stored reads (how the Flow samples' results are made).", Icon = "flow_results", Flags = OpFlags.Register | OpFlags.Internal)]
public sealed class FlowSaveStoredOp : Operator
{
    [Prop("Study", Description = "The study by name; empty = the selected one, or the last.")] public string Study { get; set; } = "";
    [Prop("File", Subtype = PropSubtype.FilePath, Description = "Where to write it.")] public string File { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var session = ctx.Session;
        var study = Studies.Find(session, Study);
        if (study == null) return Fail(ctx, $"There is no flow study '{Study}'.");
        if (study.ResultState != StudyResultState.UpToDate || !session.Doc.Attachments.TryGetValue(study.AttachmentId, out var bytes))
            return Fail(ctx, $"{study.Name} has no result for the design as it is: run it first.");
        if (string.IsNullOrWhiteSpace(File)) return Fail(ctx, "Say which file to write.");
        var dir = Path.GetDirectoryName(Path.GetFullPath(File));
        if (dir != null) Directory.CreateDirectory(dir);
        System.IO.File.WriteAllBytes(File, bytes);
        ctx.Report(ReportLevel.Info, $"{study.Name}: result written to {File} ({bytes.Length / 1024.0:N0} KB).");
        return OpStatus.Finished;
    }
}
