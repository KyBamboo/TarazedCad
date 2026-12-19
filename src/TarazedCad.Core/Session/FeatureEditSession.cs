using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Serialization;

namespace TarazedCad.Core.Session;

/// <summary>
/// A feature command dialog in progress (Fusion's command panel / Blender's redo panel): the feature is
/// live in the timeline, every property change re-evaluates for a preview, OK commits one undo step,
/// Cancel restores the document exactly. Editing an existing feature rolls the timeline back to it
/// while the dialog is open, like Fusion.
/// </summary>
public sealed class FeatureEditSession
{
    private readonly CadSession _session;
    // The whole document as JSON when the dialog opened: Cancel restores from it, so live previews leave no trace.
    private readonly string _before;
    // Marker to restore on OK when editing an existing feature (the dialog rolls the timeline back to it).
    private readonly int _markerBefore;
    // Set once by Commit or Cancel; later calls (and Preview) do nothing.
    private bool _done;
    // Whether Preview has run once: the first run is the dialog opening, the later ones are changes of an input.
    private bool _previewed;

    internal FeatureEditSession(CadSession session, Feature feature, bool isNew)
    {
        _session = session; Feature = feature; IsNew = isNew;
        _before = Json.Serialize(session.Doc, compact: true);
        _markerBefore = session.Doc.Marker;
    }

    public Feature Feature { get; private set; }
    public bool IsNew { get; }
    public bool IsOpen => !_done;
    public string Title => IsNew ? Feature.Info.DisplayName : $"Edit {Feature.Name}";
    public RnaStruct Rna => RnaStruct.For(Feature.GetType());
    /// <summary>Last evaluation message for this feature (shown in the dialog).</summary>
    public string? Message => Feature.HealthMessage ?? Feature.MissingInput();
    public FeatureHealth Health => Feature.Health;
    public event Action? Updated;

    internal void Start()
    {
        var doc = _session.Doc;
        if (IsNew)
        {
            doc.InsertFeature(Feature);
            if (Feature is SketchFeature sk) sk.AssignDimensionParams(doc);
        }
        else
        {
            // Roll back to just after the edited feature, so later features are not evaluated while it changes.
            var i = doc.IndexOf(Feature.Id);
            if (i < 0) throw new InvalidOperationException("Feature is not in the timeline.");
            doc.Marker = i + 1 >= doc.Features.Count ? -1 : i + 1;
        }
        Preview();
        _session.Ui?.ShowFeatureDialog(this);
    }

    /// <summary>Sets a property by identifier and refreshes the preview.</summary>
    public void Set(string property, object? value)
    {
        Rna.Get(property).Set(Feature, value);
        Preview();
    }

    /// <summary>Re-evaluates after direct changes to <see cref="Feature"/> (e.g. viewport selection).</summary>
    public void Preview()
    {
        if (_done) return;
        var result = _session.Recompute();
        // What the feature settles from its inputs as they now stand (Feature.OnInputs); if that changed it, once more.
        var what = _previewed ? InputsEvent.Changed : IsNew ? InputsEvent.Made : InputsEvent.Opened;
        _previewed = true;
        if (result.Before.TryGetValue(Feature.Id, out var before) && Feature.OnInputs(_session.Doc, before, what)) _session.Recompute();
        Updated?.Invoke();
    }

    /// <summary>
    /// OK: restores the marker, finalises the feature and records one undo step and journal entry for the whole dialog.
    /// </summary>
    public void Commit()
    {
        if (_done) return;
        _done = true;
        var doc = _session.Doc;
        if (!IsNew) doc.Marker = _markerBefore;
        if (Feature is SketchFeature sk) sk.AssignDimensionParams(doc);
        if (IsNew) Feature.OnCreated(doc);
        Feature.OnCommitted(doc);
        _session.Selection.Clear(); // Fusion clears the inputs' selection when a command finishes
        _session.ActiveEdit = null;
        _session.Recompute();
        _session.Commit(IsNew ? Feature.Info.DisplayName : $"Edit {Feature.Name}");
        _session.EndFeatureEdit(Feature, committed: true);
        _session.JournalFeature(Feature, IsNew);
        if (Feature.Health == FeatureHealth.Error) _session.Report(ReportLevel.Warning, $"{Feature.Name}: {Feature.HealthMessage}");
        Updated?.Invoke();
    }

    public void Cancel()
    {
        if (_done) return;
        _done = true;
        _session.ActiveEdit = null;
        // Restore the exact document state from before the dialog opened.
        var restored = Json.Deserialize<Data.Document>(_before);
        RestoreDocument(restored);
        _session.EndFeatureEdit(Feature, committed: false);
        Updated?.Invoke();
    }

    // Copies back the parts of the document a feature dialog changes, into the same Document object rather than
    // replacing it as undo does (so no DocumentReplaced event). Other parts (render settings, drawings, decals, ...)
    // are left as they are.
    private void RestoreDocument(Data.Document restored)
    {
        var doc = _session.Doc;
        doc.Features = restored.Features;
        doc.Marker = restored.Marker;
        doc.Parameters = restored.Parameters;
        doc.Components = restored.Components;
        doc.NextModelParam = restored.NextModelParam;
        doc.NameCounters = restored.NameCounters;
        doc.Bodies = restored.Bodies;
        // Sheet metal rules are not put back by a Cancel (a rule changed in the browser while a dialog is open is
        // the user's and stays). But the starting rules a sheet tool gave a design that had none, the moment it was
        // started, go again with the cancelled tool if nobody touched them: the document is as it was.
        if (restored.SheetMetalRules.Count == 0 && doc.SheetMetalRules.Count > 0
            && Json.Serialize(doc.SheetMetalRules, compact: true) == Json.Serialize(Sheet.SheetMetalRule.Defaults(), compact: true))
            doc.SheetMetalRules.Clear();
        _session.Recompute();
    }
}

/// <summary>
/// The generated operator behind every feature type ("feature.extrude", "feature.fillet", ...).
/// Invoke opens the command dialog with inputs taken from the selection; Execute (scripts) creates the
/// feature from the given arguments and commits it.
/// </summary>
public sealed class FeatureCommandOperator : Operator, IArgumentSink
{
    private readonly FeatureInfo _info;
    private Dictionary<string, object?> _args = new();
    private Feature? _created;

    public FeatureCommandOperator(FeatureInfo info) { _info = info; }

    // The operator has no [Prop]s of its own (its arguments are the feature type's), so CadSession hands it the raw
    // arguments, which are applied to the feature once it exists.
    public void ApplyArgs(IReadOnlyDictionary<string, object?> args) => _args = new Dictionary<string, object?>(args);
    public IReadOnlyDictionary<string, object?> RecordedArgs => _created != null ? Rna.Rna.Snapshot(_created) : _args;

    public override bool Poll(OpContext ctx)
    {
        if (ctx.Session.ActiveSketchId != null && _info.Category != "Sketch") { PollMessage = "Finish the sketch first."; return false; }
        return true;
    }

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        // Pre-fill inputs from the selection (selected profile, edges, bodies), then let explicit arguments (e.g.
        // a menu entry's preset mode) override them.
        var f = (Feature)Activator.CreateInstance(_info.Type)!;
        f.InitFromSelection(ctx.Selection, ctx.Session.State, ctx.Doc);
        if (_args.Count > 0) Rna.Rna.Apply(f, _args);
        if (ctx.Ui == null) return Execute(ctx);
        _created = f;
        ctx.Session.BeginFeatureEdit(f, isNew: true);
        return OpStatus.RunningModal;
    }

    public override OpStatus Execute(OpContext ctx)
    {
        var f = _created ?? (Feature)Activator.CreateInstance(_info.Type)!;
        if (_created == null)
        {
            // A script that names its own geometric inputs (an argument whose name mentions profile, edge, body/bodies
            // or face) must not also pick up whatever happens to be selected; otherwise the selection fills them.
            var hasInputs = _args.Keys.Any(k => k.Contains("profile", StringComparison.OrdinalIgnoreCase) || k.Contains("edge", StringComparison.OrdinalIgnoreCase) || k.Contains("bod", StringComparison.OrdinalIgnoreCase) || k.Contains("face", StringComparison.OrdinalIgnoreCase));
            if (!hasInputs) f.InitFromSelection(ctx.Selection, ctx.Session.State, ctx.Doc);
            Rna.Rna.Apply(f, _args);
        }
        _created = f;
        // The state the new feature starts from: the design as computed up to the timeline marker, where it goes in.
        var before = ctx.Session.State;
        ctx.Doc.InsertFeature(f);
        if (f is SketchFeature sk) sk.AssignDimensionParams(ctx.Doc);
        f.OnInputs(ctx.Doc, before, InputsEvent.Made);
        f.OnCreated(ctx.Doc);
        f.OnCommitted(ctx.Doc);
        ctx.Session.Recompute();
        if (f.Health == FeatureHealth.Error) ctx.Report(ReportLevel.Warning, $"{f.Name}: {f.HealthMessage}");
        return OpStatus.Finished;
    }

    public override string UndoLabel => _info.DisplayName;
}
