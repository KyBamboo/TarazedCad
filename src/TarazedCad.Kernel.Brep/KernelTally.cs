using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// A count of where the combined kernel's work was done: for every operation asked of the
/// <see cref="HybridKernel"/>, whether the Tarazed kernel did it, declined it (and why, so that OpenCascade was asked),
/// or was not asked because the body was OpenCascade's already. It answers the question "what still needs
/// OpenCascade, and how often" from real use, where the test suites can only answer it for what they happen to try.
/// </summary>
/// <remarks>
/// Counting is always on and costs next to nothing. The counts are written out only where <see cref="StorePath"/>
/// is set: the app sets it to a file next to its preferences when its window is open, and the environment variable
/// TARAZEDCAD_KERNEL_TALLY names a file for any other run (a test suite, a script). The file is plain text, one line
/// for each operation, outcome and reason with how many times it happened, added up over every run that wrote to
/// it. Nothing in it but operation names and the Tarazed kernel's own reasons: no file names, no dimensions (the
/// numbers in a reason are replaced by "#", so that "radius 3.5 is too large" and "radius 4 is too large" are one
/// line).
/// </remarks>
public static class KernelTally
{
    /// <summary>The Tarazed kernel did the operation.</summary>
    public const string ByTarazed = "tarazed";
    /// <summary>The Tarazed kernel declined the operation, for the reason given, and OpenCascade was asked.</summary>
    public const string HandedOver = "handed over";
    /// <summary>The body was OpenCascade's already (something earlier was handed over), so the Tarazed kernel was not asked.</summary>
    public const string AlreadyOpenCascade = "already OpenCascade's";
    /// <summary>A STEP file of which the Tarazed kernel built some bodies and OpenCascade supplied others.</summary>
    public const string InPart = "in part";

    /// <summary>One line of the tally.</summary>
    public readonly record struct Row(string Operation, string Outcome, string Reason, long Count);

    /// <summary>What has been counted since the counts were last written out.</summary>
    private static readonly ConcurrentDictionary<(string Operation, string Outcome, string Reason), long> Counts = new();
    private static readonly object Gate = new();
    private static long _lastSaved;

    /// <summary>The file the counts are added to; null (nothing is written) unless set here or by TARAZEDCAD_KERNEL_TALLY.</summary>
    public static string? StorePath { get; set; } = Environment.GetEnvironmentVariable("TARAZEDCAD_KERNEL_TALLY") is { Length: > 0 } path ? path : null;

    // Whatever has been counted is written out when the program ends, however it ends short of a crash.
    static KernelTally() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Save();

    private static readonly Regex Number = new(@"[-+]?\d+(\.\d+)?([eE][-+]?\d+)?", RegexOptions.Compiled);

    /// <summary>A reason without its numbers, on one line and of a sensible length: reasons that differ only in a dimension are the same reason.</summary>
    public static string Plain(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return "";
        string line = reason.Split('\n')[0].Replace('\t', ' ').Trim();
        line = Number.Replace(line, "#");
        return line.Length <= 200 ? line : line[..200] + "…";
    }

    internal static void Count(string operation, string outcome, string? reason = null)
    {
        Counts.AddOrUpdate((operation, outcome, Plain(reason)), 1, (_, n) => n + 1);
        // Written out now and then as well as at the end, where something was handed over: a run that ends badly
        // has then lost little of what it had to tell.
        if (outcome != ByTarazed && StorePath != null && Environment.TickCount64 - Interlocked.Read(ref _lastSaved) > 30_000) Save();
    }

    /// <summary>What has been counted and not yet written out, the most frequent first.</summary>
    public static IReadOnlyList<Row> Pending() => Sorted(Counts.Select(c => new Row(c.Key.Operation, c.Key.Outcome, c.Key.Reason, c.Value)));

    private static List<Row> Sorted(IEnumerable<Row> rows) =>
        rows.OrderByDescending(r => r.Count).ThenBy(r => r.Operation, StringComparer.Ordinal).ThenBy(r => r.Outcome, StringComparer.Ordinal).ThenBy(r => r.Reason, StringComparer.Ordinal).ToList();

    /// <summary>The counts in a tally file (none if there is no such file, or it cannot be read).</summary>
    public static IReadOnlyList<Row> Read(string path)
    {
        var rows = new List<Row>();
        try
        {
            foreach (var line in File.ReadAllLines(path))
            {
                if (line.StartsWith('#')) continue;
                var parts = line.Split('\t');
                if (parts.Length >= 3 && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long count))
                    rows.Add(new Row(parts[1], parts[2], parts.Length > 3 ? parts[3] : "", count));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return rows;
    }

    /// <summary>
    /// Adds what has been counted to the file at <see cref="StorePath"/> (nothing happens when that is null), and
    /// starts counting again from nothing. A file that cannot be written is left alone: the counts are kept for
    /// the next try.
    /// </summary>
    public static void Save()
    {
        if (StorePath is not { } path) return;
        lock (Gate)
        {
            Interlocked.Exchange(ref _lastSaved, Environment.TickCount64);
            var taken = new List<Row>();
            foreach (var key in Counts.Keys.ToList())
                if (Counts.TryRemove(key, out long n)) taken.Add(new Row(key.Operation, key.Outcome, key.Reason, n));
            if (taken.Count == 0) return;
            try
            {
                var total = new Dictionary<(string, string, string), long>();
                foreach (var row in Read(path).Concat(taken))
                    total[(row.Operation, row.Outcome, row.Reason)] = total.GetValueOrDefault((row.Operation, row.Outcome, row.Reason)) + row.Count;
                var lines = new List<string>
                {
                    "# TarazedCad: where the kernel's work was done, added up over every run. Columns: count, operation, outcome, reason.",
                    $"# Outcomes: \"{ByTarazed}\" = done by the Tarazed kernel; \"{HandedOver}\" = declined by it for the reason given, done by OpenCascade;",
                    $"# \"{AlreadyOpenCascade}\" = not asked, the body came from OpenCascade; \"{InPart}\" = a STEP file read by both.",
                };
                lines.AddRange(Sorted(total.Select(t => new Row(t.Key.Item1, t.Key.Item2, t.Key.Item3, t.Value)))
                    .Select(r => string.Join("\t", r.Count.ToString(CultureInfo.InvariantCulture), r.Operation, r.Outcome, r.Reason)));
                if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
                string temp = path + ".tmp";
                File.WriteAllLines(temp, lines);
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                foreach (var row in taken) Counts.AddOrUpdate((row.Operation, row.Outcome, row.Reason), row.Count, (_, n) => n + row.Count);
            }
        }
    }
}
