using System.Collections;
using System.Globalization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Serialization;
using TarazedCad.Kernel;

namespace TarazedCad.Core.Session;

/// <summary>Operators that take free-form arguments instead of their own [Prop]s (e.g. generated feature commands).</summary>
public interface IArgumentSink
{
    void ApplyArgs(IReadOnlyDictionary<string, object?> args);
    /// <summary>Arguments to record in the journal after execution.</summary>
    IReadOnlyDictionary<string, object?> RecordedArgs { get; }
}

/// <summary>
/// One open design: document (DNA), kernel, evaluator (depsgraph), selection, undo, persistent history and
/// journal. This is the UI-independent application core — the GUI, the console, scripts and tests all
/// drive a CadSession through operators.
/// </summary>
/// <remarks>
/// Terms: the document ("DNA") is the saved data of the design (see Data/Document.cs). The geometry kernel builds and
/// combines solids. The evaluator, Blender's "depsgraph" (dependency graph), replays the timeline on the kernel to
/// produce the evaluated state (bodies, sketch profiles), reusing cached results for features whose inputs did not
/// change. The data flow is one-way: operators edit <see cref="Doc"/>, <see cref="Recompute"/> rebuilds
/// <see cref="Result"/> from it, and <see cref="Commit"/> records the edited document as an undo step.
/// </remarks>
public sealed partial class CadSession : IDisposable
{
    // A new session starts with one history state and one undo step ("New design"), so the first edit has
    // something to undo back to, then evaluates the document once.
    public CadSession(IGeometryKernel kernel, Document? document = null)
    {
        Kernel = kernel;
        Evaluator = new Evaluator(kernel);
        Background = new BackgroundRecompute(this);
        Selection.Namer = NamePicked;
        Doc = document ?? new Document();
        var json = Snapshot();
        var root = History.Append("New design", json, HistoryKind.Open, Doc.Features.Count);
        Undo.Reset(json, root.Id, "New design");
        Recompute();
    }

    public IGeometryKernel Kernel { get; }
    public Evaluator Evaluator { get; }
    /// <summary>How a feature dialog's preview is worked out apart from the window, when the window asks for it.</summary>
    public BackgroundRecompute Background { get; }
    /// <summary>
    /// The design being edited. Replaced as a whole by undo, redo, open and new (see <see cref="DocumentReplaced"/>).
    /// </summary>
    public Document Doc { get => _doc; private set { _doc = value; _doc.ShownLane = _shownLane; } }
    private Document _doc = null!;
    private string? _shownLane;
    /// <summary>
    /// Which lane's display bodies are shown beside the design's own (see <see cref="Document.ShownLane"/>): set by
    /// the window as the workspace changes, and carried over to every document that replaces this one (undo, open).
    /// </summary>
    public string? ShownLane { get => _shownLane; set { _shownLane = value; _doc.ShownLane = value; } }
    /// <summary>
    /// Output of the last <see cref="Recompute"/>: evaluated bodies, sketches, parameters and messages.
    /// </summary>
    public EvalResult? Result { get; private set; }
    /// <summary>The evaluated geometry; an empty state (not null) before the first recompute.</summary>
    public EvalState State => Result?.State ?? new EvalState();
    /// <summary>
    /// The geometry the open feature dialog takes its inputs from: the design just before the feature being edited,
    /// without that feature's own preview. Outside a dialog it is <see cref="State"/>.
    /// </summary>
    /// <remarks>
    /// While a Fillet dialog is open, <see cref="State"/> already holds the rounded body (the preview). The edges the
    /// user picks are edges of the body before the round: a picked edge is gone from the preview, and the preview has
    /// edges of its own (the borders of the round) that the fillet cannot take. So everything that picks, numbers or
    /// highlights a dialog's inputs reads this state; only the picture of the result comes from <see cref="State"/>.
    /// </remarks>
    public EvalState InputState =>
        ActiveEdit is { IsOpen: true } edit && Result != null && Result.Before.TryGetValue(edit.Feature.Id, out var before) ? before : State;
    public Selection Selection { get; } = new();

    /// <summary>
    /// A face or edge picked, with the name it has on its body in the geometry picks are made on
    /// (<see cref="InputState"/>), so what is made from it finds it again by name (Eval.TopoNames).
    /// </summary>
    private SelItem NamePicked(SelItem item)
    {
        if (item.Kind is not (SelKind.Face or SelKind.Edge) || item.Topo is not { Name: null } topo || topo.Index < 0) return item;
        if (InputState.Body(item.Key) is not { Shape: not null } body) return item;
        try
        {
            var name = TopoNames.Of(body, topo.Kind, topo.Index, Kernel, Evaluator.Tessellation);
            return name == null ? item : item with { Topo = topo with { Name = name } };
        }
        // Naming never stops a pick: without a name it is found by where it was, as before.
        catch (KernelException) { return item; }
    }
    public UndoStack Undo { get; } = new();
    public HistoryStore History { get; } = new();
    public Journal Journal { get; } = new();
    /// <summary>The user interface, or null for a headless session (scripts, tests, batch export).</summary>
    public IUiHost? Ui { get; set; }
    public string? FilePath { get; private set; }
    public bool IsDirty { get; private set; }
    /// <summary>
    /// The window's open designs, when this session is one of its tabs; null where there is one design (the browser
    /// page, a script run, a test). With a set, New and Open make a tab instead of replacing this design.
    /// </summary>
    public DocumentSet? Documents { get; internal set; }
    /// <summary>A new design nobody has touched: no file, no changes, nothing in the timeline. Opening a file may use its tab.</summary>
    public bool IsPristine => FilePath == null && !IsDirty && Doc.Features.Count == 0 && ActiveEdit == null && ActiveSketchId == null;
    /// <summary>Sketch feature being edited (sketch mode), or null.</summary>
    public string? ActiveSketchId { get; set; }
    /// <summary>Timeline marker to restore when sketch editing ends (editing rolls back to the sketch).</summary>
    public int? SketchMarkerBefore { get; set; }
    /// <summary>Open feature command dialog, or null.</summary>
    public FeatureEditSession? ActiveEdit { get; internal set; }
    /// <summary>The operator waiting for viewport input (e.g. Create Sketch waiting for a plane), or null.</summary>
    public Operator? ActiveModal { get; private set; }
    // Kept from the call that started the modal operator: the context is passed to each Modal call, and the call
    // record (id and arguments) is used for the undo step and journal entry once it finishes.
    private OpContext? _modalContext;
    private OperatorCallRecord? _modalCall;

    /// <summary>Last finished operator call (for "Repeat Last", Shift+R).</summary>
    public OperatorCallRecord? LastCall { get; private set; }

    /// <summary>
    /// Raised when <see cref="Doc"/> becomes a different object (undo/redo, open, new); anything holding the old
    /// object must read <see cref="Doc"/> again.
    /// </summary>
    public event Action? DocumentReplaced;
    /// <summary>
    /// Raised after a commit, undo/redo, open, save or finished operator (autosave, for one, listens to it).
    /// </summary>
    public event Action? Changed;
    /// <summary>Raised after every recompute with the new result.</summary>
    public event Action<EvalResult>? Evaluated;
    public event Action<ReportLevel, string>? Reported;
    /// <summary>Raised when a feature dialog has closed: the feature it was about, and true for OK, false for Cancel.</summary>
    public event Action<Feature, bool>? FeatureEditEnded;
    /// <summary>The design was written to its file (Save). Other open designs that link it look again.</summary>
    public event Action? Saved;

    public SketchFeature? ActiveSketch => ActiveSketchId != null ? Doc.FindFeature<SketchFeature>(ActiveSketchId) : null;

    // ---------------- evaluation ----------------

    private double _recomputeMs;
    private int _recomputes;

    /// <summary>Time spent recomputing (and how many times) since the last call — for diagnosing slow UI frames.</summary>
    public (double Ms, int Count) TakeRecomputeTime()
    {
        var r = (_recomputeMs, _recomputes);
        _recomputeMs = 0; _recomputes = 0;
        return r;
    }

    /// <summary>
    /// Re-evaluates the document (cheap when little changed: the evaluator reuses cached feature results), then drops
    /// selected items that no longer exist and tells listeners and the UI.
    /// </summary>
    public EvalResult Recompute()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Result = Evaluator.Evaluate(Doc);
        // Old picks found exactly as they were made are filled in with what a pick keeps now (v194).
        PickUpgrades.Apply(Doc, Result);
        _recomputeMs += clock.Elapsed.TotalMilliseconds; _recomputes++;
        Selection.Prune(Exists);
        Evaluated?.Invoke(Result);
        Ui?.Redraw();
        return Result;
    }

    /// <summary>True if a selection item still refers to something in the evaluated state.</summary>
    public bool Exists(SelItem s) => s.Kind switch
    {
        // In a feature dialog the selection is the feature's input: bodies of the state before it count too (a body
        // the preview has used up, such as the tool of a Combine, is still selected as its input).
        SelKind.Body or SelKind.Face or SelKind.Edge => State.HasBody(s.Key) || InputState.HasBody(s.Key),
        SelKind.Profile or SelKind.SketchCurve or SelKind.SketchPoint or SelKind.SketchConstraint or SelKind.Sketch => Doc.FindFeature(s.Key) != null,
        SelKind.Feature or SelKind.ConstructionPlane or SelKind.ConstructionAxis => Doc.FindFeature(s.Key) != null,
        SelKind.Component => Doc.FindComponent(s.Key) != null,
        _ => true,
    };

    // ---------------- snapshots, undo, history ----------------

    /// <summary>The whole document as compact JSON: the unit of undo, history and change detection.</summary>
    public string Snapshot() => Json.Serialize(Doc, compact: true);

    /// <summary>Swaps in a document deserialised from an undo or history snapshot and re-evaluates it.</summary>
    private void ReplaceDocument(Document doc)
    {
        doc.Attachments = Doc.Attachments; // attachments are append-only and shared by all states
        doc.Kept = Doc.Kept;               // so are features kept unworked (kinds nothing here knows)
        // The file a design is saved as is not part of its modelling history: undoing past a Save As must not
        // rename the document back to "Untitled".
        if (FilePath != null) doc.Name = Doc.Name;
        doc.SortLanes();
        Doc = doc;
        if (ActiveSketchId != null && Doc.FindFeature<SketchFeature>(ActiveSketchId) == null) { ActiveSketchId = null; Ui?.ExitSketch(); }
        DocumentReplaced?.Invoke();
        Recompute();
    }

    // Labels of undo steps held back while a feature dialog was open (see Commit).
    private readonly List<string> _heldBack = new();

    /// <summary>Records the current document as a new undo step and history state.</summary>
    /// <remarks>
    /// While a feature dialog is open the document holds the dialog's unfinished feature, so a step taken then (a body
    /// shown or hidden, a joint driven, a rename) would keep that feature, and undo or redo could bring it back after
    /// Cancel. Such steps are held back instead: OK records everything in the dialog's own step, and Cancel records one
    /// step for what is left of those changes once the document is restored (<see cref="EndFeatureEdit"/>).
    /// </remarks>
    public void Commit(string label, HistoryKind kind = HistoryKind.Edit)
    {
        if (ActiveEdit != null)
        {
            _heldBack.Add(label);
            IsDirty = true;
            Changed?.Invoke();
            return;
        }
        CaptureConfigurationEdits(); // edits of configured items go to the active configuration (CadSession.Configurations.cs)
        var json = Snapshot();
        var e = History.Append(label, json, kind, Doc.Features.Count);
        // The step belongs to the workspace it was taken in: that workspace's undo takes it back.
        Undo.Push(label, json, e.Id, ShownLane ?? "");
        IsDirty = true;
        Changed?.Invoke();
    }

    // Undo and redo as the open workspace has them: its own steps only (see UndoStack). With no window (scripts,
    // tests: ShownLane is null) there is one workspace and every step is its own.
    public bool CanUndo => Undo.LastOf(ShownLane) > 0;
    public bool CanRedo => Undo.NextOf(ShownLane) > 0;
    public string? UndoLabel => Undo.LastOf(ShownLane) is > 0 and var i ? Undo.Steps[i].Label : null;
    public string? RedoLabel => Undo.NextOf(ShownLane) is > 0 and var i ? Undo.Steps[i].Label : null;

    /// <summary>The document is now the state of an undo step: that state becomes the history's head.</summary>
    private void HeadAt(UndoStack.UndoStep s, string label)
    {
        if (s.HistoryId != 0) { History.MoveHead(s.HistoryId, s.Json); return; }
        // A state worked out when a step was carried past another workspace's: it is recorded now that it is reached.
        var e = History.Append(label, s.Json, HistoryKind.Edit, Doc.Features.Count);
        Undo.SetHistoryId(Undo.Current, e.Id);
    }

    public bool UndoStep()
    {
        // With a feature dialog open, Undo cancels the dialog instead of stepping back.
        if (ActiveEdit != null) { ActiveEdit.Cancel(); return true; }
        // This workspace's last step. If the other workspace has done things since, the step is first carried past
        // them to the end, so that taking it back leaves what they did.
        int mine = Undo.LastOf(ShownLane);
        if (mine <= 0) return false;
        Undo.CarryToEnd(mine, DocumentMerge.Rebase);
        var s = Undo.Undo();
        if (s == null) return false;
        // The step just undone is the one after the new current step; its label is what the message names.
        var label = Undo.Steps[Undo.Current + 1].Label;
        ReplaceDocument(Json.Deserialize<Document>(s.Json));
        HeadAt(s, $"Undo {label}");
        IsDirty = true;
        Report(ReportLevel.Info, $"Undo {label}");
        Changed?.Invoke();
        return true;
    }

    public bool RedoStep()
    {
        int mine = Undo.NextOf(ShownLane);
        if (mine <= 0) return false;
        Undo.CarryToNext(mine, DocumentMerge.Rebase);
        var s = Undo.Redo();
        if (s == null) return false;
        ReplaceDocument(Json.Deserialize<Document>(s.Json));
        HeadAt(s, $"Redo {s.Label}");
        IsDirty = true;
        Report(ReportLevel.Info, $"Redo {s.Label}");
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Jumps straight to undo step <paramref name="index"/> (0 = the oldest kept step), backward or forward.
    /// </summary>
    public bool UndoJump(int index)
    {
        var s = Undo.JumpTo(index);
        if (s == null) return false;
        ReplaceDocument(Json.Deserialize<Document>(s.Json));
        HeadAt(s, s.Label);
        IsDirty = true;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Restores any recorded state (even from earlier sessions or abandoned branches) as a new state.</summary>
    public void RestoreHistory(long id)
    {
        var e = History.Find(id) ?? throw new ArgumentException($"No history state #{id}.");
        ReplaceDocument(Json.Deserialize<Document>(e.ReadJson()));
        Commit($"Restore {(e.Version ?? "#" + e.Id)}: {e.Label}", HistoryKind.Restore);
    }

    /// <summary>Document as it was in a history state (read-only preview).</summary>
    public Document PeekHistory(long id) => Json.Deserialize<Document>((History.Find(id) ?? throw new ArgumentException($"No history state #{id}.")).ReadJson());

    // ---------------- operators ----------------

    private int _replaying;
    /// <summary>
    /// For as long as the returned object lives, a design's own script is being run (a sample, a script file): its
    /// lines are the design, so none of them is refused because its feature set is switched off.
    /// </summary>
    public IDisposable Replaying() { _replaying++; return new ReplayScope(this); }
    private sealed class ReplayScope(CadSession s) : IDisposable { private bool _done; public void Dispose() { if (!_done) { _done = true; s._replaying--; } } }

    /// <summary>
    /// Convenience overload: <paramref name="args"/> may be a dictionary or an anonymous object such as
    /// <c>new { distance = "10 mm" }</c>, whose property names become argument names.
    /// </summary>
    public OpStatus Call(string idName, object? args = null, bool invoke = false, OpEvent? ev = null, OpContext? ctx = null)
        => Call(idName, ToDictionary(args), invoke, ev, ctx);

    /// <summary>
    /// Runs an operator: poll → set properties → execute (or invoke) → undo step + journal entry. This is
    /// the single entry point used by buttons, shortcuts, menus, the console and scripts.
    /// </summary>
    public OpStatus Call(string idName, IReadOnlyDictionary<string, object?>? args, bool invoke = false, OpEvent? ev = null, OpContext? ctx = null)
    {
        // Starting a command interactively ends any modal operator still waiting for input; non-interactive calls
        // (invoke = false: scripts, and operators calling other operators) leave it running.
        if (ActiveModal != null && invoke) CancelModal();
        // A command this platform cannot carry out (PlatformLimits: none on the desktop) says why and does nothing.
        if (Registry.PlatformLimits.WhyNot(idName) is { } whyNot)
        {
            Report(ReportLevel.Warning, whyNot);
            return OpStatus.Cancelled;
        }
        // A command of a feature set that is switched off (Settings > Features) says so and does nothing. Not while
        // a design's own script is being run (Replaying): that is the design being built, not a user making something
        // new, and a design made with a set opens whether the set is on or off.
        if (_replaying == 0 && Registry.FeatureSets.WhyOff(idName) is { } whyOff)
        {
            Report(ReportLevel.Warning, whyOff);
            return OpStatus.Cancelled;
        }
        var op = OperatorRegistry.Create(idName);
        ctx ??= new OpContext(this);
        // 1. Arguments. Bad values (unknown name, unparsable number or expression, wrong JSON) end the call with an
        // error report instead of an exception, so a typo in a script line just fails that line.
        try
        {
            if (args is { Count: > 0 })
            {
                if (op is IArgumentSink sink) sink.ApplyArgs(args);
                else Rna.Rna.Apply(op, args);
                ResolveScriptRelativePaths(op);
            }
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidCastException or ExpressionException or System.Text.Json.JsonException or KeyNotFoundException or OverflowException)
        {
            Report(ReportLevel.Error, $"{op.Info.Label}: {e.Message}");
            return OpStatus.Cancelled;
        }
        // 2. Poll: polled after the arguments are set, so an operator can decide from them (e.g. a constraint with
        // explicit entity ids does not need a selection).
        if (!op.Poll(ctx))
        {
            Report(ReportLevel.Warning, op.PollMessage ?? $"{op.Info.Label} is not available here.");
            return OpStatus.Cancelled;
        }
        // 3. Run. The listed exception types are the expected failures (bad geometry, kernel errors, missing files);
        // they become an error report and a cancelled call. Anything else is a bug and propagates.
        OpStatus status;
        try { status = invoke ? op.Invoke(ctx, ev) : op.Execute(ctx); }
        catch (Exception e) when (e is FeatureException or KernelException or ExpressionException or InvalidOperationException or ArgumentException or IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException or KeyNotFoundException)
        {
            Report(ReportLevel.Error, $"{op.Info.Label}: {e.Message}");
            status = OpStatus.Cancelled;
        }
        var record = new OperatorCallRecord(idName, args ?? new Dictionary<string, object?>());
        // 4. A modal operator is parked until HandleModal sees it finish. A feature command that opened a dialog
        // also returns RunningModal, but the dialog (ActiveEdit) owns it from here and commits it itself, so it is
        // not parked as the modal operator.
        if (status == OpStatus.RunningModal)
        {
            if (ActiveEdit == null || op is not FeatureCommandOperator)
            {
                ActiveModal = op; _modalContext = ctx; _modalCall = record;
            }
            return status;
        }
        Finish(op, status, record);
        return status;
    }

    /// <summary>Feeds an input event to the running modal operator. Returns PassThrough if none is running.</summary>
    public OpStatus HandleModal(OpEvent ev)
    {
        if (ActiveModal == null || _modalContext == null) return OpStatus.PassThrough;
        OpStatus st;
        try { st = ActiveModal.Modal(_modalContext, ev); }
        catch (Exception e) when (e is FeatureException or KernelException or InvalidOperationException or ArgumentException)
        {
            Report(ReportLevel.Error, e.Message);
            st = OpStatus.Cancelled;
        }
        if (st is OpStatus.Finished or OpStatus.Cancelled)
        {
            var op = ActiveModal; var call = _modalCall!;
            ActiveModal = null; _modalContext = null; _modalCall = null;
            if (st == OpStatus.Cancelled) op.Cancel(new OpContext(this));
            Finish(op, st, call);
        }
        return st;
    }

    public void CancelModal()
    {
        if (ActiveModal == null) return;
        var op = ActiveModal;
        ActiveModal = null; _modalContext = null; _modalCall = null;
        op.Cancel(new OpContext(this));
        Ui?.Redraw();
    }

    /// <summary>
    /// 5. After a finished call: undo step (Undo flag), journal entry (Register flag) and the Repeat Last record.
    /// Cancelled calls record nothing.
    /// </summary>
    private void Finish(Operator op, OpStatus status, OperatorCallRecord call)
    {
        if (status != OpStatus.Finished) return;
        if ((op.Info.Flags & OpFlags.Undo) != 0) Commit(op.UndoLabel);
        // The journal records the operator's final property values (including ones it filled in itself, such as a
        // file path picked in a dialog), not just the arguments it was called with, so the line replays exactly.
        IReadOnlyDictionary<string, object?> recorded = op is IArgumentSink s ? s.RecordedArgs : Rna.Rna.Snapshot(op);
        if ((op.Info.Flags & OpFlags.Register) != 0)
            Journal.Add(new JournalEntry
            {
                Time = DateTime.Now, Operator = op.Info.IdName, Label = op.Info.Label, Status = status.ToString(),
                Args = recorded.ToDictionary(kv => kv.Key, kv => ScriptLiteral(kv.Value)),
                HistoryId = (op.Info.Flags & OpFlags.Undo) != 0 ? History.HeadId : null,
            });
        // Repeat Last (Shift+R) repeats modelling commands, like Fusion: not file, view or selection commands.
        // The flag test keeps operators that have Undo and not Internal.
        if ((op.Info.Flags & (OpFlags.Internal | OpFlags.Undo)) == OpFlags.Undo) LastCall = call with { Args = recorded };
        Changed?.Invoke();
    }

    /// <summary>Journals a feature dialog commit (called by <see cref="FeatureEditSession"/>).</summary>
    /// <remarks>
    /// A new feature is journaled as its own "feature.x" call with the final dialog values, so replaying the journal
    /// recreates it without the dialog. An edit is journaled under "timeline.edit_feature" for the record.
    /// </remarks>
    internal void JournalFeature(Feature f, bool isNew)
    {
        var args = Rna.Rna.Snapshot(f);
        Journal.Add(new JournalEntry
        {
            Time = DateTime.Now, Operator = isNew ? f.Info.OperatorId : "timeline.edit_feature", Label = isNew ? f.Info.DisplayName : $"Edit {f.Name}",
            Status = "Finished", Args = args.ToDictionary(kv => kv.Key, kv => ScriptLiteral(kv.Value)), HistoryId = History.HeadId,
        });
        LastCall = new OperatorCallRecord(f.Info.OperatorId, args);
    }

    /// <summary>
    /// Sends a message to listeners and the status bar; warnings and errors are also kept in the journal.
    /// </summary>
    public void Report(ReportLevel level, string message)
    {
        Reported?.Invoke(level, message);
        Ui?.Report(level, message);
        if (level != ReportLevel.Info)
            Journal.Add(new JournalEntry { Time = DateTime.Now, Operator = "report", Label = level.ToString(), Status = level.ToString(), Message = message });
    }

    /// <summary>Formats a value the way the console parser reads it back.</summary>
    /// <remarks>
    /// Python-style literals (None, True, False, double-quoted strings with backslash escapes). Numbers use "R"
    /// (round-trip) formatting so the replayed value is bit-identical; enums and expressions become quoted text; any
    /// other type (lists, references, vectors) is written as compact JSON, which the parser passes through as text.
    /// </remarks>
    public static string ScriptLiteral(object? v) => v switch
    {
        null => "None",
        string s => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\t", "\\t") + "\"",
        bool b => b ? "True" : "False",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        int or long => Convert.ToString(v, CultureInfo.InvariantCulture)!,
        Enum e => "\"" + e + "\"",
        Expr x => "\"" + x.Text.Replace("\"", "\\\"") + "\"",
        _ => Json.Serialize(v, compact: true),
    };

    // Normalises the argument forms Call accepts: null, a typed dictionary, a non-generic dictionary (keys turned
    // into strings), or any other object, whose public properties become the arguments (anonymous objects).
    private static IReadOnlyDictionary<string, object?>? ToDictionary(object? args)
    {
        switch (args)
        {
            case null: return null;
            case IReadOnlyDictionary<string, object?> d: return d;
            case IDictionary dict:
                {
                    var r = new Dictionary<string, object?>();
                    foreach (DictionaryEntry kv in dict) r[kv.Key.ToString()!] = kv.Value;
                    return r;
                }
            default:
                return args.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(args));
        }
    }

    // ---------------- features ----------------

    /// <summary>
    /// Called by <see cref="FeatureEditSession"/> once its dialog has closed (ActiveEdit is null again): after OK the
    /// held-back steps are part of the dialog's step; after Cancel what is left of them gets one step of its own, unless
    /// the restore took all of it back.
    /// </summary>
    internal void EndFeatureEdit(Feature feature, bool committed)
    {
        FeatureEditEnded?.Invoke(feature, committed);
        if (_heldBack.Count == 0) return;
        var label = string.Join(", ", _heldBack.Distinct());
        _heldBack.Clear();
        if (!committed && Undo.Current >= 0 && Snapshot() != Undo.Steps[Undo.Current].Json) Commit(label);
    }

    /// <summary>Opens a feature command dialog session (new or existing feature).</summary>
    public FeatureEditSession BeginFeatureEdit(Feature f, bool isNew)
    {
        ActiveEdit?.Cancel();
        var s = new FeatureEditSession(this, f, isNew);
        ActiveEdit = s;
        s.Start();
        return s;
    }

    /// <summary>Inserts and commits a feature non-interactively (scripts).</summary>
    public Feature AddFeature(Feature f, string? undoLabel = null)
    {
        Doc.InsertFeature(f);
        if (f is SketchFeature sk) sk.AssignDimensionParams(Doc);
        Recompute();
        Commit(undoLabel ?? f.Info.DisplayName);
        return f;
    }

    // ---------------- files ----------------

    /// <summary>
    /// Replaces the design with an empty one and clears everything tied to the old one (history, journal, caches).
    /// Does not ask about unsaved changes; the wm.new operator does that first.
    /// </summary>
    public void New()
    {
        ActiveEdit?.Cancel();
        CancelModal();
        ActiveSketchId = null;
        Doc = new Document();
        FilePath = null;
        Selection.Clear();
        History.Clear(); Journal.Clear();
        Evaluator.ClearCache();
        ImportCache.Clear();
        var json = Snapshot();
        var e = History.Append("New design", json, HistoryKind.Open, 0);
        Undo.Reset(json, e.Id, "New design");
        IsDirty = false;
        DocumentReplaced?.Invoke();
        Recompute();
        Changed?.Invoke();
    }

    /// <summary>
    /// Loads an .apx archive: the document plus its saved history and journal, so states from earlier sessions stay
    /// restorable. The undo stack starts fresh (undo does not cross an open). The archive is read before anything is
    /// cleared, so a file that fails to read leaves the current design untouched.
    /// </summary>
    public void Open(string path) => Open(path, nameFromFile: true);

    /// <summary>An archive read and put in order as opening does it (so that what is worked out from it beforehand is found again).</summary>
    internal static ApxArchive.Contents ReadDesign(string path)
    {
        var archive = ApxArchive.Read(path);
        // A design saved before the timeline had lanes may have an add-on's features among the design's.
        archive.Document.SortLanes();
        // Empty components left behind when an inserted file was deleted by an older version.
        ComponentTree.PruneOrphans(archive.Document);
        return archive;
    }

    private void Open(string path, bool nameFromFile, bool workedOut = false)
    {
        var archive = ReadDesign(path);
        ActiveEdit?.Cancel();
        CancelModal();
        ActiveSketchId = null;
        Selection.Clear();
        Doc = archive.Document;
        FilePath = path;
        // A design that was never given a name of its own is called after its file, as Save does: the window's title
        // said "Untitled" with a named file open.
        if (nameFromFile && (string.IsNullOrEmpty(Doc.Name) || Doc.Name == "Untitled")) Doc.Name = Path.GetFileNameWithoutExtension(path);
        History.Load(archive.History, archive.HistoryHead);
        Journal.Load(archive.Journal);
        // (A design worked out beforehand, DesignCheck, is there in the cache.)
        if (!workedOut) Evaluator.ClearCache();
        var json = Snapshot();
        var e = History.Append($"Open {Path.GetFileName(path)}", json, HistoryKind.Open, Doc.Features.Count);
        Undo.Reset(json, e.Id, "Open");
        IsDirty = false;
        DocumentReplaced?.Invoke();
        Recompute();
        Changed?.Invoke();
        if (OffSetsNote() is { } note) Report(ReportLevel.Info, note);
        if (archive.LeftOut.Count > 0) Report(ReportLevel.Warning, KeptNote(archive.LeftOut.Select(l => l.Name).ToList()));
        // Linked models: where each source stands now (marks, and at most one status line).
        LinkStatus.Opened(this);
    }

    /// <summary>
    /// One line for a design that was made with a feature set that is switched off now (Settings > Features), or null.
    /// The design is whole all the same: only the tools to make more are put away. Nothing is switched on by itself.
    /// </summary>
    public string? OffSetsNote()
    {
        var names = Registry.FeatureSets.UsedButOff(Doc);
        return names.Count == 0 ? null
            : $"This design uses {string.Join(" and ", names)}, which {(names.Count == 1 ? "is" : "are")} turned off in Settings > Features.";
    }

    /// <summary>
    /// Opens an autosave as the design it was made from: the content of <paramref name="archivePath"/>, under
    /// <paramref name="originalPath"/> (null = untitled), marked as having unsaved changes.
    /// </summary>
    public void OpenRecovered(string archivePath, string? originalPath)
    {
        // (Not named after the autosave's own file: after its original's, if it has one and no name of its own.)
        Open(archivePath, nameFromFile: false);
        FilePath = originalPath;
        if (originalPath != null && (string.IsNullOrEmpty(Doc.Name) || Doc.Name == "Untitled")) Doc.Name = Path.GetFileNameWithoutExtension(originalPath);
        IsDirty = true;
        Changed?.Invoke();
    }

    /// <summary>
    /// Opens a design that <see cref="DesignCheck"/> has worked out, without working it out again: untitled, and with
    /// unsaved changes or (<paramref name="unsaved"/> false: a copy kept of a design that was saved) without.
    /// </summary>
    public void OpenChecked(string archivePath, string? name, bool unsaved)
    {
        Open(archivePath, nameFromFile: false, workedOut: true);
        FilePath = null;
        if (!string.IsNullOrEmpty(name) && (string.IsNullOrEmpty(Doc.Name) || Doc.Name == "Untitled")) Doc.Name = name;
        IsDirty = unsaved;
        Changed?.Invoke();
    }

    /// <summary>Saves to an .apx archive; every save records a named version.</summary>
    public HistoryEntry Save(string? path = null, string? versionComment = null)
    {
        path ??= FilePath ?? throw new InvalidOperationException("No file name yet.");
        // MarkVersion needs a head state; make one if the history is empty.
        if (History.Find(History.HeadId) is null) History.Append("Save", Snapshot(), HistoryKind.Edit, Doc.Features.Count);
        var version = History.MarkVersion(versionComment);
        if (string.IsNullOrEmpty(Doc.Name) || Doc.Name == "Untitled") Doc.Name = Path.GetFileNameWithoutExtension(path);
        ApxArchive.Write(path, Doc, History, Journal, ThumbnailProvider?.Invoke());
        FilePath = path;
        IsDirty = false;
        Changed?.Invoke();
        Saved?.Invoke();
        return version;
    }

    /// <summary>
    /// Writes a copy of the design to <paramref name="path"/>, named <paramref name="name"/> in the copy. This session
    /// keeps its own file and stays as it is (nothing is marked saved).
    /// </summary>
    public void SaveCopy(string path, string? name = null)
    {
        var keep = Doc.Name;
        try
        {
            if (!string.IsNullOrEmpty(name)) Doc.Name = name;
            ApxArchive.Write(path, Doc, History, Journal, ThumbnailProvider?.Invoke());
        }
        finally { Doc.Name = keep; }
    }

    /// <summary>The design's file was moved or renamed (in the library, by this program): its next save goes there.</summary>
    public void MovedTo(string path)
    {
        FilePath = path;
        Changed?.Invoke();
    }

    /// <summary>Folder of the script being run (null outside scripts): relative input files are also looked up there.</summary>
    public string? ScriptDirectory { get; set; }

    /// <summary>
    /// File-path inputs given relative to the running script (e.g. a sample's own data files) resolve against the script's
    /// folder when they do not exist relative to the working directory. Paths that exist nowhere (outputs) are untouched.
    /// </summary>
    private void ResolveScriptRelativePaths(object op)
    {
        if (ScriptDirectory == null) return;
        foreach (var p in Rna.RnaStruct.For(op.GetType()).Properties)
        {
            if (p.Meta.Subtype != Rna.PropSubtype.FilePath || p.Get(op) is not string path || path.Length == 0 || Path.IsPathRooted(path) || File.Exists(path)) continue;
            var candidate = Path.Combine(ScriptDirectory, path);
            if (File.Exists(candidate)) p.Set(op, Path.GetFullPath(candidate));
        }
    }

    /// <summary>Optional PNG thumbnail embedded on save (set by the UI).</summary>
    public Func<byte[]?>? ThumbnailProvider { get; set; }

    public void Dispose() { IsClosed = true; ActiveEdit?.Cancel(); Evaluator.ClearCache(); }

    /// <summary>What opening a design with features of an add-on that is not here says.</summary>
    public static string KeptNote(IReadOnlyList<string> names)
    {
        string who = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        return names.Count == 1
            ? $"{who} comes from an add-on that is not here (the browser version has Flow only): it is kept in the file unchanged but not worked out here."
            : $"{who} come from an add-on that is not here (the browser version has Flow only): they are kept in the file unchanged but not worked out here.";
    }

    /// <summary>True once the session is closed (its tab shut): work still going on for it in the background stops.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>
    /// The design changed in a way that is not a modelling step (an add-on stored a result worked out in the background):
    /// it needs saving, but there is nothing to undo.
    /// </summary>
    public void MarkDirty() { IsDirty = true; Changed?.Invoke(); }
}

public sealed record OperatorCallRecord(string IdName, IReadOnlyDictionary<string, object?> Args);
