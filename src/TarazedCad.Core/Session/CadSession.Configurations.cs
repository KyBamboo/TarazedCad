using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Ops;

namespace TarazedCad.Core.Session;

/// <summary>Configuration (design variant) support of a session.</summary>
public sealed partial class CadSession
{
    /// <summary>Edits stored in the active configuration by the last undo step (shown by the UI).</summary>
    public IReadOnlyList<ConfigCapture> LastConfigurationCaptures { get; private set; } = Array.Empty<ConfigCapture>();

    /// <summary>
    /// Applies the edit rule of configurations before an undo step is recorded: changed items that have a column in the
    /// configuration table are stored in the active configuration's cells; everything else stays a base-design edit.
    /// </summary>
    private void CaptureConfigurationEdits()
    {
        var captured = ConfigEngine.CaptureEdits(Doc);
        LastConfigurationCaptures = captured;
        if (captured.Count == 0) return;
        var row = captured[0].Row.Name;
        var what = string.Join(", ", captured.Select(c => $"{ConfigEngine.Label(Doc, c.Column, State)} = {c.Value}"));
        Report(ReportLevel.Info, $"Stored in configuration \"{row}\": {what} (configured item; the base design is unchanged).");
    }

    /// <summary>
    /// Runs <paramref name="body"/> with another document (e.g. a configuration variant from
    /// <see cref="ConfigEngine.Variant"/>) evaluated in place of the design, sharing the evaluator cache. The design, its
    /// selection and its undo history are untouched; the design is re-evaluated afterwards (a cache hit).
    /// </summary>
    public T WithTemporaryDocument<T>(Document temporary, Func<T> body)
    {
        var doc = Doc;
        var selection = Selection.Items.ToArray();
        // Imported files are shared, not copied: attachments are large and append-only within a session.
        temporary.Attachments = doc.Attachments;
        // Doc is swapped directly (no DocumentReplaced event, no undo step): this is a temporary evaluation only.
        Doc = temporary;
        try
        {
            Recompute();
            return body();
        }
        finally
        {
            Doc = doc;
            Recompute();
            // The temporary recompute pruned items missing from the variant; put back those that exist in the design.
            Selection.Set(selection.Where(Exists).ToArray());
        }
    }
}
