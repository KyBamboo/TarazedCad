using System.IO.Compression;
using System.Text;
using System.Text.Json.Serialization;

namespace TarazedCad.Core.Session;

/// <summary>
/// In-session undo stack of full document snapshots (Blender's "global/memfile undo"). Snapshots are
/// compact JSON; evaluation results are cached by content hash so stepping is instant.
/// </summary>
/// <remarks>
/// Each step carries the lane of the workspace it was taken in ("" = the design; an add-on workspace's own, "rf").
/// Undo in a workspace takes back that workspace's last step, even when the other workspace has done things since:
/// Ctrl+Z in Design does not take back a step made in an add-on's workspace, and the other way round.
///
/// The stack stays one line of steps with one position in it, as it always was, and while every step is of the one
/// lane nothing here is different. When the step to take back is not the last one, it is first carried to the end:
/// the steps after it are worked out again without it (<see cref="DocumentMerge.Rebase"/>), and it becomes the last
/// step, ending in the very state the document is in. Then it is undone the ordinary way. Redo does the mirror of
/// that: the workspace's first undone step is carried forward to be the next one, then redone.
/// </remarks>
public sealed class UndoStack
{
    private readonly List<UndoStep> _steps = new();

    /// <summary>
    /// One undo state: the document JSON after the labelled action, and the history state it corresponds to
    /// (0 = none yet: a state that was worked out here when a step was carried past it).
    /// </summary>
    public sealed record UndoStep(string Label, string Json, DateTime Time, long HistoryId, string Lane = "");

    // Oldest first. Steps after Current are the redo branch; pushing a new step discards them (the persistent
    // history keeps them, though).
    public IReadOnlyList<UndoStep> Steps => _steps;
    /// <summary>Index of the step matching the current document.</summary>
    public int Current { get; private set; } = -1;
    /// <summary>Maximum steps kept; the oldest are dropped first.</summary>
    public int Capacity { get; set; } = 256;
    // Step 0 is the oldest kept state (at first, the state the session started from); undo cannot go below it.
    public bool CanUndo => Current > 0;
    public bool CanRedo => Current >= 0 && Current < _steps.Count - 1;
    // A step's label names the action that produced it, so "Undo X" names the current step, "Redo Y" the next one.
    public string? UndoLabel => CanUndo ? _steps[Current].Label : null;
    public string? RedoLabel => CanRedo ? _steps[Current + 1].Label : null;

    public void Reset(string json, long historyId, string label = "Original")
    {
        _steps.Clear();
        _steps.Add(new UndoStep(label, json, DateTime.Now, historyId));
        Current = 0;
    }

    public void Push(string label, string json, long historyId, string lane = "")
    {
        // Truncate the redo branch, append, then trim from the front to stay within Capacity.
        if (Current >= 0 && Current < _steps.Count - 1) _steps.RemoveRange(Current + 1, _steps.Count - Current - 1);
        _steps.Add(new UndoStep(label, json, DateTime.Now, historyId, lane));
        if (_steps.Count > Capacity) _steps.RemoveRange(0, _steps.Count - Capacity);
        Current = _steps.Count - 1;
    }

    public UndoStep? Undo() => CanUndo ? _steps[--Current] : null;
    public UndoStep? Redo() => CanRedo ? _steps[++Current] : null;

    public UndoStep? JumpTo(int index)
    {
        if (index < 0 || index >= _steps.Count) return null;
        Current = index;
        return _steps[index];
    }

    public void SetHistoryId(int index, long id) => _steps[index] = _steps[index] with { HistoryId = id };

    /// <summary>
    /// The step undo would take back in a workspace: the last done step of that lane (null = of any lane: the last
    /// step). -1 = that workspace has nothing to undo.
    /// </summary>
    public int LastOf(string? lane)
    {
        for (int i = Current; i > 0; i--) if (lane == null || _steps[i].Lane == lane) return i;
        return -1;
    }

    /// <summary>The step redo would do again in a workspace: the first undone step of that lane; -1 = none.</summary>
    public int NextOf(string? lane)
    {
        for (int i = Current + 1; i < _steps.Count; i++) if (lane == null || _steps[i].Lane == lane) return i;
        return -1;
    }

    /// <summary>
    /// Carries a done step to the end of the done steps, so that it is the one <see cref="Undo"/> takes back: each
    /// step after it becomes its state without that step's change, and the carried step ends in the state the last
    /// one had (the document as it is). The redo branch is left as it is; it follows that same state.
    /// </summary>
    /// <param name="rebase">(state, from, to): the state with the change from → to made to it.</param>
    public void CarryToEnd(int index, Func<string, string, string, string> rebase)
    {
        if (index <= 0 || index >= Current) return;
        var carried = _steps[index];
        string after = carried.Json, before = _steps[index - 1].Json;
        var end = _steps[Current];
        for (int k = index + 1; k <= Current; k++)
            _steps[k - 1] = _steps[k] with { Json = rebase(_steps[k].Json, after, before), HistoryId = 0 };
        _steps[Current] = carried with { Json = end.Json, HistoryId = end.HistoryId };
    }

    /// <summary>
    /// Carries an undone step forward to be the next one <see cref="Redo"/> does: it becomes the current state with
    /// its change made to it, and each undone step it passed becomes its state with that change as well.
    /// </summary>
    public void CarryToNext(int index, Func<string, string, string, string> rebase)
    {
        if (index <= Current + 1 || index >= _steps.Count) return;
        var carried = _steps[index];
        string before = _steps[index - 1].Json, after = carried.Json;
        // From the far end back, so each state read is still the one it was.
        for (int k = index - 1; k > Current; k--)
            _steps[k + 1] = k == index - 1 ? _steps[k] with { Json = after, HistoryId = carried.HistoryId }      // everything up to and with the carried step: as it was
                                           : _steps[k] with { Json = rebase(_steps[k].Json, before, after), HistoryId = 0 };
        _steps[Current + 1] = carried with { Json = rebase(_steps[Current].Json, before, after), HistoryId = 0 };
    }
}

/// <summary>
/// Why a history state was recorded: an ordinary edit, restoring an older state, a version, or opening/creating.
/// </summary>
public enum HistoryKind { Edit, Restore, Version, Open }

/// <summary>One persisted state of the design.</summary>
public sealed class HistoryEntry
{
    public long Id { get; set; }
    /// <summary>State this one was derived from (branches appear when editing after undo).</summary>
    public long? ParentId { get; set; }
    public DateTime Time { get; set; }
    public string Label { get; set; } = "";
    public HistoryKind Kind { get; set; }
    /// <summary>Version name ("v3") when this state was saved as a version.</summary>
    public string? Version { get; set; }
    public string? Comment { get; set; }
    public string User { get; set; } = Environment.UserName;
    public int FeatureCount { get; set; }
    /// <summary>GZip-compressed document JSON.</summary>
    [JsonIgnore] public byte[] Data { get; set; } = Array.Empty<byte>();

    public string ReadJson()
    {
        using var ms = new MemoryStream(Data);
        using var gz = new GZipStream(ms, CompressionMode.Decompress);
        using var sr = new StreamReader(gz, Encoding.UTF8);
        return sr.ReadToEnd();
    }

    public static byte[] Compress(string json)
    {
        using var ms = new MemoryStream();
        // The inner using closes the GZip stream before ToArray, which flushes its final block; Fastest because a
        // state is compressed on every commit.
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest)) gz.Write(Encoding.UTF8.GetBytes(json));
        return ms.ToArray();
    }
}

/// <summary>
/// Complete, persistent modification history: every committed state of the design is kept (including
/// states later undone, which form branches), saved inside the .apx file and restorable at any time —
/// across sessions. Saving marks a state as a named version (Fusion's version history).
/// </summary>
public sealed class HistoryStore
{
    private readonly List<HistoryEntry> _entries = new();
    private long _nextId = 1;
    // Uncompressed JSON of the head state, kept to detect a commit that changed nothing without decompressing.
    private string? _lastJson;

    public IReadOnlyList<HistoryEntry> Entries => _entries;
    /// <summary>Id of the state the document currently corresponds to.</summary>
    public long HeadId { get; set; }
    public int VersionCount => _entries.Count(e => e.Version != null);
    public event Action? Changed;

    public HistoryEntry? Find(long id) => _entries.FirstOrDefault(e => e.Id == id);

    /// <summary>Records a new state derived from the current head and makes it the head.</summary>
    public HistoryEntry Append(string label, string json, HistoryKind kind, int featureCount)
    {
        // Identical consecutive states (e.g. a no-op edit) are not duplicated.
        if (_lastJson == json && Find(HeadId) is { } same && kind == HistoryKind.Edit) return same;
        var e = new HistoryEntry
        {
            Id = _nextId++, ParentId = HeadId == 0 ? null : HeadId, Time = DateTime.Now, Label = label, Kind = kind,
            FeatureCount = featureCount, Data = HistoryEntry.Compress(json),
        };
        _entries.Add(e);
        HeadId = e.Id;
        _lastJson = json;
        Changed?.Invoke();
        return e;
    }

    /// <summary>Moves the head without creating a state (undo/redo).</summary>
    public void MoveHead(long id, string json) { HeadId = id; _lastJson = json; Changed?.Invoke(); }

    /// <summary>Names the head state as the next version.</summary>
    public HistoryEntry MarkVersion(string? comment)
    {
        var head = Find(HeadId) ?? throw new InvalidOperationException("No history yet.");
        if (head.Version == null) head.Version = $"v{VersionCount + 1}";
        if (!string.IsNullOrWhiteSpace(comment)) head.Comment = comment;
        Changed?.Invoke();
        return head;
    }

    /// <summary>Chain of states from the first entry to <paramref name="id"/>.</summary>
    public List<HistoryEntry> Lineage(long id)
    {
        var list = new List<HistoryEntry>();
        var e = Find(id);
        while (e != null) { list.Insert(0, e); e = e.ParentId is { } p ? Find(p) : null; }
        return list;
    }

    /// <summary>
    /// Replaces the history with one read from a file; new ids continue after the highest loaded one.
    /// </summary>
    internal void Load(IEnumerable<HistoryEntry> entries, long head)
    {
        _entries.Clear();
        _entries.AddRange(entries.OrderBy(e => e.Id));
        _nextId = _entries.Count == 0 ? 1 : _entries.Max(e => e.Id) + 1;
        HeadId = head;
        _lastJson = Find(head)?.ReadJson();
        Changed?.Invoke();
    }

    internal void Clear() { _entries.Clear(); _nextId = 1; HeadId = 0; _lastJson = null; Changed?.Invoke(); }
}

/// <summary>Journal line: an operator call (Blender's Info editor log).</summary>
public sealed class JournalEntry
{
    public DateTime Time { get; set; }
    public string Operator { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>Arguments as display/script text, keyed by identifier.</summary>
    public Dictionary<string, string> Args { get; set; } = new();
    public string Status { get; set; } = "";
    /// <summary>Text of a report entry (Operator = "report"); null for operator calls.</summary>
    public string? Message { get; set; }
    /// <summary>History state the call produced (undoable calls only), so the journal can link to it.</summary>
    public long? HistoryId { get; set; }

    /// <summary>Console-replayable form: ops.feature.extrude(distance="10 mm", flip=false)</summary>
    public string ToScript()
    {
        var args = string.Join(", ", Args.Select(kv => $"{kv.Key}={kv.Value}"));
        return $"ops.{Operator}({args})";
    }
}

/// <summary>Persistent log of operator calls and reports.</summary>
public sealed class Journal
{
    private readonly List<JournalEntry> _entries = new();
    public IReadOnlyList<JournalEntry> Entries => _entries;
    /// <summary>Maximum entries kept (oldest dropped first); the journal is saved in the .apx file.</summary>
    public int Capacity { get; set; } = 20000;
    public event Action<JournalEntry>? Added;

    public void Add(JournalEntry e)
    {
        _entries.Add(e);
        if (_entries.Count > Capacity) _entries.RemoveRange(0, _entries.Count - Capacity);
        Added?.Invoke(e);
    }

    internal void Load(IEnumerable<JournalEntry> entries) { _entries.Clear(); _entries.AddRange(entries); }
    internal void Clear() => _entries.Clear();
}
