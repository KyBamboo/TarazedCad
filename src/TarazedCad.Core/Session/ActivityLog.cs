using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;

namespace TarazedCad.Core.Session;

/// <summary>
/// Writes what was done in a session, and what came of it, to the application log (TarazedCad.log next to the program),
/// so that "it went wrong" can be looked up afterwards instead of remembered.
/// </summary>
/// <remarks>
/// Three kinds of line, each with the time of day:
/// <list type="bullet">
/// <item>every finished command in the form the console replays, e.g. <c>ops.feature.fillet(radius="2 mm", edges=[…])</c>
/// — pasting the line into the console repeats it;</item>
/// <item>every warning and error shown in the status bar;</item>
/// <item>every feature that failed or gave a warning, with its settings — also while its dialog was still open. A
/// fillet that fails in the preview and is then cancelled leaves nothing in the design or the journal; here it leaves
/// the failure and the settings it failed with. A dialog closed with Cancel is noted as well.</item>
/// </list>
/// A preview is recomputed on every change in its dialog; a failure is written once per distinct message and settings,
/// not once per recompute.
/// </remarks>
public sealed class ActivityLog
{
    private readonly CadSession _session;
    private readonly TextWriter _out;
    // Feature id → what was last written about it (health, message and settings). A feature is written again only when
    // this text changes.
    private readonly Dictionary<string, string> _written = new();

    public ActivityLog(CadSession session, TextWriter output)
    {
        _session = session; _out = output;
        session.Journal.Added += OnJournal;
        session.Evaluated += OnEvaluated;
        session.FeatureEditEnded += OnEditEnded;
    }

    private void Line(string text) => _out.WriteLine($"{DateTime.Now:HH:mm:ss} {text}");

    // A finished command or a reported message. Reports carry their text in Message; commands print as a script call.
    private void OnJournal(JournalEntry e)
    {
        if (e.Operator == "report") Line($"{e.Status.ToLowerInvariant()}: {e.Message}");
        else Line(e.Status is "Finished" or "" ? e.ToScript() : $"{e.ToScript()}  [{e.Status}]");
    }

    // After every recompute: features whose outcome is a failure or a warning, and features that had one and are fine
    // again. Unchanged outcomes are not repeated.
    private void OnEvaluated(EvalResult result)
    {
        foreach (var status in result.Statuses)
        {
            if (_session.Doc.FindFeature(status.FeatureId) is not { } f) continue;
            bool bad = status.Health is FeatureHealth.Error or FeatureHealth.Warning;
            // A feature still waiting for its first input ("Select edges.") is not a failure worth a line.
            if (bad && f.MissingInput() != null) bad = false;
            if (!bad)
            {
                // Only said when it follows a failure of the same feature, and only for a feature that actually ran.
                if (status.Health == FeatureHealth.Ok && _written.Remove(f.Id)) Line($"{f.Name}: ok now, with {Settings(f)}");
                continue;
            }
            var text = $"{status.Health}|{status.Message}|{Settings(f)}";
            if (_written.TryGetValue(f.Id, out var last) && last == text) continue;
            _written[f.Id] = text;
            var where = _session.ActiveEdit?.Feature == f ? " (in its dialog)" : "";
            var what = status.Health == FeatureHealth.Error ? "FAILED" : "warning";
            Line($"{f.Name} ({f.Info.DisplayName}){where} {what}: {status.Message}");
            Line($"    with {Settings(f)}");
        }
    }

    private void OnEditEnded(Feature f, bool committed)
    {
        // OK is already in the log as the command itself (the journal entry); Cancel would otherwise leave no trace.
        if (!committed) Line($"{f.Info.DisplayName} dialog cancelled; it had {Settings(f)}");
        if (!committed) _written.Remove(f.Id);
    }

    /// <summary>A feature's settings as the arguments of its script call: radius="2 mm", edges=[…].</summary>
    private static string Settings(Feature f) =>
        string.Join(", ", Rna.Rna.Snapshot(f).Select(kv => $"{kv.Key}={CadSession.ScriptLiteral(kv.Value)}"));
}
