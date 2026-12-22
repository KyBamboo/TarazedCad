using System.Reflection;
using System.Text.Json.Serialization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Util;

namespace TarazedCad.Core.Features;

/// <summary>
/// Declares a timeline feature type. A new modelling tool is one class:
/// <code>
/// [Feature("my_boss", "Boss", Category = "Create", Icon = "boss")]
/// public sealed class BossFeature : Feature
/// {
///     [Prop("Height", Subtype = PropSubtype.Distance)] public Expr Height { get; set; } = "10 mm";
///     public override void Evaluate(EvalContext ctx) { ... ctx.ApplyOperation(tool, Operation, Targets); }
/// }
/// </code>
/// The registry turns it into an operator ("feature.my_boss"), a toolbar/menu entry, a properties
/// dialog with live preview, a timeline icon, model parameters, journal entries and undo steps.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class FeatureAttribute : Attribute
{
    public FeatureAttribute(string idName, string displayName) { IdName = idName; DisplayName = displayName; }
    /// <summary>Script id; the generated operator is "feature.&lt;IdName&gt;".</summary>
    public string IdName { get; }
    public string DisplayName { get; }
    /// <summary>Toolbar group: Create, Modify, Construct, Assemble, Insert, Sketch.</summary>
    public string Category { get; set; } = "Create";
    public string Icon { get; set; } = "feature";
    public string Description { get; set; } = "";
    /// <summary>Ordering within the toolbar group.</summary>
    public int Order { get; set; } = 100;
    /// <summary>Keyboard shortcut for the generated operator, e.g. "E" or "Shift+R".</summary>
    public string? Shortcut { get; set; }
    /// <summary>Hidden from toolbars (still scriptable).</summary>
    public bool Hidden { get; set; }
    /// <summary>
    /// A feature type TarazedCad no longer has, kept only so designs saved with it still open (see
    /// <see cref="RetiredFeature"/>): it gets no operator, menu entry or script call.
    /// </summary>
    public bool Retired { get; set; }
    /// <summary>
    /// The lane of the timeline the feature belongs to: "" is the design itself (sketches, solids, joints); an add-on
    /// workspace that keeps its own history gives its features its own lane ("rf"). Each workspace shows only its
    /// lane, and a design's features always come before those of the other lanes (see <see cref="Data.Document"/>).
    /// </summary>
    public string Lane { get; set; } = "";
}

public sealed record FeatureInfo(Type Type, string IdName, string DisplayName, string Category, string Icon, string Description, int Order, string? Shortcut, bool Hidden)
{
    public string OperatorId => "feature." + IdName;
    /// <summary>The timeline lane of the type (see <see cref="FeatureAttribute.Lane"/>); "" is the design.</summary>
    public string Lane { get; init; } = "";
}

/// <summary>Registry of feature types (built-ins + add-ons).</summary>
public static class FeatureRegistry
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, FeatureInfo> ById = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Type, FeatureInfo> ByType = new();
    public static event Action? Changed;

    static FeatureRegistry() => RegisterAssembly(typeof(FeatureRegistry).Assembly);

    public static IReadOnlyCollection<FeatureInfo> All { get { lock (Gate) return ById.Values.OrderBy(i => i.Category).ThenBy(i => i.Order).ToList(); } }

    public static void RegisterAssembly(Assembly asm)
    {
        foreach (var t in asm.GetTypes())
            if (!t.IsAbstract && typeof(Feature).IsAssignableFrom(t) && t.GetCustomAttribute<FeatureAttribute>() != null)
                Register(t, raiseEvent: false);
        Changed?.Invoke();
    }

    public static FeatureInfo Register(Type t, bool raiseEvent = true)
    {
        var a = t.GetCustomAttribute<FeatureAttribute>() ?? throw new ArgumentException($"{t.Name} lacks [Feature].");
        if (t.GetConstructor(Type.EmptyTypes) == null) throw new ArgumentException($"{t.Name} needs a public parameterless constructor.");
        var info = new FeatureInfo(t, a.IdName, a.DisplayName, a.Category, a.Icon, a.Description, a.Order, a.Shortcut, a.Hidden) { Lane = a.Lane };
        // A retired type is known only by its class (for its info and its JSON type tag), so it is never listed, created
        // by id or given an operator.
        lock (Gate) { if (!a.Retired) ById[a.IdName] = info; ByType[t] = info; }
        // The JSON layer writes each feature with its IdName as a type tag (see Discriminators); rebuild that mapping.
        Serialization.Json.InvalidateTypeInfo();
        if (raiseEvent) Changed?.Invoke();
        return info;
    }

    public static FeatureInfo InfoFor(Type t) { lock (Gate) return ByType.TryGetValue(t, out var i) ? i : Register(t); }
    public static FeatureInfo? Find(string idName) { lock (Gate) return ById.TryGetValue(idName, out var i) ? i : null; }
    /// <summary>
    /// True when a file may name this kind as a feature's type tag and be read here: a type registered under it,
    /// retired ones included (they read as placeholders).
    /// </summary>
    public static bool KnowsTag(string idName) { lock (Gate) return ById.ContainsKey(idName) || ByType.Values.Any(i => i.IdName == idName); }
    public static Feature Create(string idName) => (Feature)Activator.CreateInstance((Find(idName) ?? throw new KeyNotFoundException($"Unknown feature '{idName}'.")).Type)!;
    /// <summary>
    /// Each type with its JSON type tag. A tag names one type only: when a type registered later took over a tag (an
    /// add-on bringing back a retired feature, or replacing a type), the older type is left out and files go to the new one.
    /// </summary>
    internal static IEnumerable<(Type Type, string Id)> Discriminators()
    {
        lock (Gate)
            return ByType.Where(kv => !ById.TryGetValue(kv.Value.IdName, out var live) || live.Type == kv.Key).Select(kv => (kv.Key, kv.Value.IdName)).ToList();
    }
}

public enum FeatureHealth { Ok, Warning, Error, Suppressed, RolledBack }

/// <summary>How a body-producing feature combines its result with existing bodies (Fusion's Operation).</summary>
public enum FeatureOperation { NewBody, Join, Cut, Intersect }

/// <summary>Raised by features for user-facing modelling errors (shown on the timeline in red).</summary>
public sealed class FeatureException : Exception
{
    public FeatureException(string message) : base(message) { }
}

/// <summary>
/// Base class of every timeline feature. Features are DNA: their [Prop] properties are plain data,
/// serialised to JSON, and <see cref="Evaluate"/> turns them into geometry in an <see cref="EvalContext"/>.
/// Evaluate must be deterministic and must not modify the feature or the document.
/// ("DNA" is Blender's word for the plain data saved in the .apx file. The [Prop] attributes also feed the property
/// system, which lets the properties dialog, scripts, undo and configurations read and write any property by name.)
/// Determinism matters twice: the evaluator caches results by feature content, and new bodies are keyed by feature id
/// plus creation order, so the same inputs must create the same bodies in the same order.
/// </summary>
/// <summary>When <see cref="Feature.OnInputs"/> is called.</summary>
public enum InputsEvent
{
    /// <summary>The feature is new: a script made it, or its dialog has just opened with what was selected.</summary>
    Made,
    /// <summary>An existing feature's dialog has just opened (or a script is about to change one of its inputs).</summary>
    Opened,
    /// <summary>An input was changed, in the dialog or by a script.</summary>
    Changed,
}

public abstract class Feature
{
    public string Id { get; set; } = "";
    [Prop("Name", Subtype = PropSubtype.Name, Order = -1000, Hidden = true)] public string Name { get; set; } = "";
    /// <summary>Suppressed features are skipped by the evaluator (Fusion "Suppress Feature").</summary>
    public bool Suppressed { get; set; }
    /// <summary>Component that receives new bodies.</summary>
    public string ComponentId { get; set; } = "root";
    public string? Note { get; set; }
    /// <summary>
    /// What was hidden when the feature went into the timeline (body keys and component ids); null when nothing was.
    /// A Join, Cut or Intersect with no bodies chosen leaves these alone (EvalContext.ApplyOperation; the author's
    /// ruling of 21 Dec 2026: "If a body is non-visible join or cut bypasses the obj"). Taken once, so that showing or
    /// hiding a body afterwards, to look inside, does not change what the feature made.
    /// </summary>
    public List<string>? HiddenWhenMade { get; set; }

    // Written by the evaluator after each run for the timeline display; not saved and not part of the cache key.
    [JsonIgnore] public FeatureHealth Health { get; set; } = FeatureHealth.Ok;
    [JsonIgnore] public string? HealthMessage { get; set; }
    [JsonIgnore] public double LastEvalMs { get; set; }

    [JsonIgnore] public FeatureInfo Info => FeatureRegistry.InfoFor(GetType());
    /// <summary>The timeline lane the feature lives in: "" for the design, an add-on workspace's own otherwise.</summary>
    [JsonIgnore] public string Lane => Info.Lane;
    /// <summary>
    /// Whether what this feature draws is on show just now. True for a design's features. An add-on whose workspace
    /// looks at one group of its features at a time (one study's pictures, not the last
    /// study's as well) says no for the others. The feature is worked out either way; this is asked wherever a
    /// body's visibility is (<see cref="Ops.ExportOp.BodyIsVisible"/>).
    /// </summary>
    public virtual bool Shown(Data.Document doc) => true;
    /// <summary>
    /// Where a new feature of this kind should go in the timeline when nothing says otherwise; null = at the marker,
    /// as features do. For a feature that others read only if it stands above them: a coupler added after the
    /// transmitter still has to come before it, or the transmitter never sees what the coupler read.
    /// </summary>
    public virtual int? PreferredIndex(Data.Document doc) => null;

    /// <summary>Expression-valued properties with their unit kinds (model parameters).</summary>
    public IEnumerable<(string Label, Expr Expr, UnitKind Kind)> ExpressionProps()
    {
        // Unitless properties with the Count subtype (pattern quantities) are reported as UnitKind.Count.
        foreach (var p in RnaStruct.For(GetType()).Properties)
            if (p.IsExpr && p.Get(this) is Expr e)
                yield return (p.Label, e, p.UnitKind == UnitKind.None && p.Meta.Subtype == PropSubtype.Count ? UnitKind.Count : p.UnitKind);
        foreach (var extra in ExtraExpressions()) yield return extra;
    }

    /// <summary>
    /// Additional parametric values not exposed as plain [Prop] Expr (e.g. sketch dimensions). Must return
    /// the same Expr instances on every call while the text is unchanged (the evaluator caches values on them).
    /// </summary>
    protected virtual IEnumerable<(string Label, Expr Expr, UnitKind Kind)> ExtraExpressions() => Array.Empty<(string, Expr, UnitKind)>();

    public IEnumerable<Expr> Expressions() => ExpressionProps().Select(x => x.Expr);

    /// <summary>Hook after the feature is inserted into a document (allocate names, ids).</summary>
    public virtual void OnInserted(Document doc) { }

    /// <summary>
    /// Components this feature created and fills (an inserted file's tree, a board's parts, hardware). They go when the
    /// feature is deleted, and deleting all of them deletes the feature.
    /// </summary>
    public virtual IEnumerable<string> OwnedComponents() => Array.Empty<string>();

    /// <summary>
    /// Lets go of some of <see cref="OwnedComponents"/> (they are being deleted while the rest stay): their bodies go
    /// to the parent component. Features that own a single component never get this (they are deleted instead).
    /// </summary>
    public virtual void ReleaseComponents(ISet<string> ids) { }

    /// <summary>Hook when a new feature is committed (dialog OK or script call), e.g. to hide consumed sketches.</summary>
    public virtual void OnCreated(Document doc) { }

    /// <summary>
    /// Hook every time the feature's dialog is closed with OK, for a new feature (after <see cref="OnCreated"/>) and
    /// for one being edited, and when a script makes one: for what has to be written down as it stands at that
    /// moment (Route Pipe: which bodies are hidden, and so to be left alone).
    /// </summary>
    public virtual void OnCommitted(Document doc) { }

    /// <summary>
    /// Hook for a feature that settles something from its inputs as they stand when they are given, and not at every
    /// recompute (Combine: whether its tools are every copy of a pattern, which it then follows). Called with the state
    /// the feature starts from. Returns true when it changed the feature, which is then recomputed.
    /// </summary>
    public virtual bool OnInputs(Document doc, EvalState before, InputsEvent what) => false;

    /// <summary>Builds geometry. Throw <see cref="FeatureException"/>/<see cref="Kernel.KernelException"/> for user errors.</summary>
    public abstract void Evaluate(EvalContext ctx);

    /// <summary>
    /// True for a feature whose whole effect is inside the body, where nothing of it shows from outside (Wall
    /// Infill's hollows). While such a feature's dialog is open the viewport draws the bodies it changed
    /// see-through, so that what the settings do can be seen as they are changed.
    /// </summary>
    [JsonIgnore] public virtual bool WorksInside => false;

    /// <summary>
    /// The bodies (by key) this feature asks to be drawn see-through for as long as it is in the design, whether
    /// or not its dialog is open: Wall Infill with Show Inside ticked. Only how the viewport draws them.
    /// </summary>
    [JsonIgnore] public virtual IEnumerable<string> SeeThrough => Array.Empty<string>();
    /// <summary>How opaque the <see cref="SeeThrough"/> bodies are drawn (0..1): 0.3, unless the feature needs what is
    /// inside them to read at full strength (a flow study's coloured section).</summary>
    [JsonIgnore] public virtual float SeeThroughOpacity => 0.3f;

    /// <summary>
    /// Fills inputs from the current selection when the user starts the command (e.g. Extrude picks the
    /// selected profiles, Fillet the selected edges). Return false when nothing suitable is selected.
    /// </summary>
    public virtual bool InitFromSelection(Selection selection, EvalState state, Document doc) => false;

    /// <summary>Message describing missing inputs, or null when the feature can evaluate.</summary>
    public virtual string? MissingInput() => null;

    /// <summary>
    /// Names the state this feature was last brought to by the evaluator: a hash of this feature and every feature
    /// before it (the evaluator's cache key). It is set on every pass, also when the result came from the cache and
    /// <see cref="Evaluate"/> was not called. A feature that keeps results of its own beside the bodies (an add-on's
    /// tables, say) keeps them under this, so that after an undo, or a value put back, it finds the results that
    /// belong to the state it is in now and not those of the last time Evaluate ran.
    /// </summary>
    [JsonIgnore] public string? EvalKey { get; internal set; }

    /// <summary>Short description for the timeline tooltip.</summary>
    public virtual string Summary() => Info.DisplayName;

    public override string ToString() => $"{Name} ({Info.DisplayName})";
}
