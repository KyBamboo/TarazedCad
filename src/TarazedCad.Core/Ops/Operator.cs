using System.Reflection;
using TarazedCad.Core.Data;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Ops;

// The command system. Every user action in TarazedCad (New, Extrude, Undo, Select All, a sketch line, ...) is an
// "operator": a small class with a dotted id such as "wm.save" or "feature.box", a label, optional default shortcut,
// and arguments declared as [Prop] properties. The design follows Blender's operator system; see the summary on
// Operator below for the life cycle and for how menus, shortcuts and scripts all reach the same code.

/// <summary>Behaviour switches of an operator, set in its <see cref="OperatorAttribute"/>.</summary>
[Flags]
public enum OpFlags
{
    None = 0,
    /// <summary>Log calls to the journal (Blender's REGISTER).</summary>
    Register = 1,
    /// <summary>Push an undo step after a successful call (Blender's UNDO).</summary>
    Undo = 2,
    /// <summary>Hidden from operator search and menus (still callable).</summary>
    Internal = 4,
    /// <summary>Shows its properties as an adjustable "last operation" panel after running.</summary>
    Redo = 8,
}

/// <summary>
/// Declares an operator (Blender's bpy.types.Operator). Tools, menu items, buttons, keyboard shortcuts,
/// console commands and scripts all go through operators, so every action is scriptable, journaled and
/// undoable in one place.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class OperatorAttribute : Attribute
{
    public OperatorAttribute(string idName, string label) { IdName = idName; Label = label; }
    /// <summary>"category.name", e.g. "sketch.line" or "param.add".</summary>
    public string IdName { get; }
    public string Label { get; }
    public string Description { get; set; } = "";
    public string Icon { get; set; } = "";
    /// <summary>
    /// Defaults to journaled and undoable. File, view and selection commands override it (often with
    /// <see cref="OpFlags.Register"/> alone, or <see cref="OpFlags.None"/> for undo/redo themselves) so they do
    /// not add undo steps.
    /// </summary>
    public OpFlags Flags { get; set; } = OpFlags.Register | OpFlags.Undo;
    /// <summary>Default keyboard shortcut, e.g. "Ctrl+Z", "Shift+R", "E".</summary>
    public string? Shortcut { get; set; }
}

/// <summary>
/// Result of an operator call. Finished: it did its work (undo step and journal entry follow). Cancelled: nothing
/// changed, or it failed and reported why. RunningModal: it is waiting for viewport input and will receive events
/// through <see cref="Operator.Modal"/> until it returns Finished or Cancelled. PassThrough: a modal operator did not
/// use the event, so the UI handles it normally (also returned when no modal operator is running).
/// </summary>
public enum OpStatus { Finished, Cancelled, RunningModal, PassThrough }

/// <summary>
/// Severity of a message from <see cref="OpContext.Report"/>; Warning and Error are also written to the journal.
/// </summary>
public enum ReportLevel { Info, Warning, Error }

/// <summary>Toolkit-neutral input event delivered to modal operators.</summary>
public sealed record OpEvent
{
    public string Type { get; init; } = "";           // "mouse_move", "mouse_down", "mouse_up", "key_down", "key_up", "wheel"
    public string Key { get; init; } = "";            // "LeftMouse", "Escape", "Enter", "A", ...
    public double X { get; init; }
    public double Y { get; init; }
    public bool Shift { get; init; }
    public bool Ctrl { get; init; }
    public bool Alt { get; init; }
    /// <summary>World-space ray under the cursor (viewport events).</summary>
    public Ray3d? Ray { get; init; }
    /// <summary>Item under the cursor (viewport pre-selection).</summary>
    public SelItem? Hover { get; init; }
    /// <summary>Cursor projected onto the active sketch plane (sketch tools).</summary>
    public Vec2d? SketchPoint { get; init; }
    public bool IsDoubleClick { get; init; }
}

/// <summary>
/// A modal operator that waits for the user to pick something in the viewport (e.g. Create Sketch waiting
/// for a plane). The UI restricts picking to <see cref="PickKinds"/> and forwards the pick as a mouse_down
/// event whose <see cref="OpEvent.Hover"/> is the picked item.
/// </summary>
public interface IModalPickOperator
{
    IReadOnlySet<SelKind> PickKinds { get; }
    string Prompt { get; }
}

/// <summary>
/// A modal operator that waits for clicks at places in the 3D view rather than on things (Place Reading): each click
/// comes as a mouse_down event with the <see cref="OpEvent.Ray"/> under the cursor, whatever is or is not under it.
/// </summary>
public interface IModalPointOperator
{
    string Prompt { get; }
}

/// <summary>
/// Registry entry for one operator: its declared metadata plus <see cref="Factory"/>, which makes a fresh instance
/// for each call (operators are single-use objects; their [Prop] values are that call's arguments). For generated
/// operators <see cref="Type"/> is the shared class (e.g. <c>FeatureCommandOperator</c>) and the factory closes over
/// what makes each one different.
/// </summary>
public sealed record OperatorInfo(string IdName, string Label, string Description, string Icon, OpFlags Flags, string? Shortcut, Type Type, Func<Operator> Factory)
{
    /// <summary>
    /// The part of the id before the first dot ("sketch" for "sketch.line"); used to group menus and keymaps.
    /// </summary>
    public string Category => IdName.Contains('.') ? IdName[..IdName.IndexOf('.')] : "";
    /// <summary>The operator's arguments as seen by the property system (one entry per [Prop] property).</summary>
    public RnaStruct Rna => RnaStruct.For(Type);
}

/// <summary>Base class of all operators. Properties marked [Prop] are the operator's arguments.</summary>
/// <remarks>
/// <para>
/// An operator is a named, undoable command, modelled on Blender's operators. It has an id ("category.name", e.g.
/// "feature.box" or "sketch.line"), a label and flags from its [Operator] attribute, and arguments declared as [Prop]
/// properties. Because the arguments go through the property system, the same declaration gives a dialog field, a
/// script keyword (snake_case: <c>FilePath</c> becomes <c>file_path</c>) and a journal entry.
/// </para>
/// <para>
/// Every call goes through <c>CadSession.Call</c>, which runs these steps in order:
/// 1. <see cref="OperatorRegistry.Create"/> makes a fresh instance from the id;
/// 2. the given arguments are written into its [Prop] properties by name (converted from text, numbers or JSON);
/// 3. <see cref="Poll"/> ("poll": can it run here and now?) is asked, and the call stops with
///    <see cref="PollMessage"/> if not;
/// 4. <see cref="Invoke"/> (interactive: may ask for a file, open a dialog, or start waiting for viewport picks)
///    or <see cref="Execute"/> (non-interactive: do the work with the arguments as given) runs;
/// 5. on <see cref="OpStatus.Finished"/>, an operator with <see cref="OpFlags.Undo"/> records one undo step labelled
///    <see cref="UndoLabel"/>, and one with <see cref="OpFlags.Register"/> gets a journal line that can be replayed
///    as a console command.
/// </para>
/// <para>
/// How the different entry points reach it: a menu item or toolbar button holds an operator id (plus fixed
/// arguments) registered in <see cref="Registry.UiRegistry"/>; clicking it calls CadSession.Call with invoke = true. A
/// keyboard shortcut is looked up in <see cref="Registry.UiRegistry.KeyMap"/> (filled from each operator's
/// <see cref="OperatorAttribute.Shortcut"/>) and makes the same call. A console or script line such as
/// <c>ops.feature.box(width="20 mm")</c> is parsed by <see cref="Scripting.ConsoleInterpreter"/> into an id and an
/// argument dictionary and calls it with invoke = false, so <see cref="Execute"/> runs without asking the user
/// anything. All three therefore share the same checks, undo and journal handling.
/// </para>
/// </remarks>
public abstract class Operator
{
    public OperatorInfo Info { get; internal set; } = null!;
    /// <summary>Reason shown when <see cref="Poll"/> returns false.</summary>
    public string? PollMessage { get; protected set; }

    /// <summary>Whether the operator can run in this context (greys out buttons, filters search).</summary>
    public virtual bool Poll(OpContext ctx) => true;

    /// <summary>Interactive entry point (buttons, shortcuts). Default runs <see cref="Execute"/>.</summary>
    public virtual OpStatus Invoke(OpContext ctx, OpEvent? ev) => Execute(ctx);

    /// <summary>Non-interactive entry point (scripts, redo, journal replay).</summary>
    public abstract OpStatus Execute(OpContext ctx);

    /// <summary>Receives events while <see cref="Invoke"/> returned RunningModal.</summary>
    public virtual OpStatus Modal(OpContext ctx, OpEvent ev) => OpStatus.Finished;

    /// <summary>
    /// Clean-up when a modal operator is cancelled (Esc, or another command started); override to undo any preview.
    /// </summary>
    public virtual void Cancel(OpContext ctx) { }

    /// <summary>Label for the undo/history entry (defaults to the operator label).</summary>
    public virtual string UndoLabel => Info.Label;

    /// <summary>
    /// Reports <paramref name="message"/> as an error and returns Cancelled, so no undo step is recorded.
    /// </summary>
    protected static OpStatus Fail(OpContext ctx, string message)
    {
        ctx.Report(ReportLevel.Error, message);
        return OpStatus.Cancelled;
    }
}

/// <summary>Execution context handed to operators (Blender's bpy.context).</summary>
/// <remarks>
/// The session and shortcuts to its document, selection and UI host. <see cref="Ui"/> is null in headless runs
/// (scripts, tests, batch export), which is how operators know not to ask the user anything.
/// </remarks>
public sealed class OpContext
{
    public OpContext(CadSession session) { Session = session; }
    public CadSession Session { get; }
    public Document Doc => Session.Doc;
    public Selection Selection => Session.Selection;
    public IUiHost? Ui => Session.Ui;
    /// <summary>Free-form context values set by the UI (active area, view matrices, ...).</summary>
    public Dictionary<string, object?> Extra { get; } = new();
    public void Report(ReportLevel level, string message) => Session.Report(level, message);
}

/// <summary>Registry of operators: discovered by attribute, plus generated ones (feature commands).</summary>
public static class OperatorRegistry
{
    // Every access takes this lock, so registering (start-up, UI, add-ons) and lookups may run on different threads.
    private static readonly object Gate = new();
    // Keyed by id, case-insensitive ("Feature.Box" finds "feature.box"); registering an existing id replaces it.
    private static readonly Dictionary<string, OperatorInfo> Ops = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Raised after operators are added (UiRegistry then adds their default shortcuts to its keymap).</summary>
    public static event Action? Changed;

    // Runs on first use of the registry: every [Operator] class in this assembly, one "feature.*" operator per feature
    // type (re-run whenever a feature type is registered), and one "sketch.constrain_*" operator per constraint type.
    static OperatorRegistry()
    {
        RegisterAssembly(typeof(OperatorRegistry).Assembly);
        Features.FeatureRegistry.Changed += RegisterFeatureOperators;
        RegisterFeatureOperators();
        RegisterConstraintOperators();
    }

    /// <summary>One-click constraint commands: "sketch.constrain_horizontal" etc. (apply to the sketch selection).</summary>
    private static void RegisterConstraintOperators()
    {
        foreach (var t in Enum.GetValues<Sketching.SkConstraintType>())
        {
            if (t >= Sketching.SkConstraintType.Distance) continue; // dimensions use sketch.dimension
            // Copy for the lambda below: each factory must capture its own constraint type.
            var type = t;
            var id = "sketch.constrain_" + Rna.RnaProperty.ToSnake(t.ToString());
            Register(new OperatorInfo(id, Rna.RnaProperty.Humanize(t.ToString()), $"Add a {t} constraint to the selected sketch geometry.", "constraint_" + t.ToString().ToLowerInvariant(),
                OpFlags.Register | OpFlags.Undo, null, typeof(SketchConstrainOp), () => new SketchConstrainOp { Type = type }), raise: false);
        }
    }

    /// <summary>
    /// Snapshot of every registered operator, sorted by id (a copy, so callers can enumerate without the lock).
    /// </summary>
    public static IReadOnlyCollection<OperatorInfo> All { get { lock (Gate) return Ops.Values.OrderBy(o => o.IdName).ToList(); } }
    public static OperatorInfo? Find(string idName) { lock (Gate) return Ops.TryGetValue(idName, out var o) ? o : null; }

    /// <summary>
    /// Registers every concrete <see cref="Operator"/> subclass in <paramref name="asm"/> that carries an
    /// <see cref="OperatorAttribute"/> (this assembly at start-up, the UI assembly, add-on DLLs).
    /// </summary>
    public static void RegisterAssembly(Assembly asm)
    {
        foreach (var t in asm.GetTypes())
        {
            if (t.IsAbstract || !typeof(Operator).IsAssignableFrom(t)) continue;
            var a = t.GetCustomAttribute<OperatorAttribute>();
            if (a == null) continue;
            Register(new OperatorInfo(a.IdName, a.Label, a.Description, a.Icon, a.Flags, a.Shortcut, t, () => (Operator)Activator.CreateInstance(t)!), raise: false);
        }
        Changed?.Invoke();
    }

    public static void Register(OperatorInfo info, bool raise = true)
    {
        lock (Gate) Ops[info.IdName] = info;
        if (raise) Changed?.Invoke();
    }

    /// <summary>
    /// A new, single-use instance of the operator, with <see cref="Operator.Info"/> set; throws for an unknown id.
    /// </summary>
    public static Operator Create(string idName)
    {
        var info = Find(idName) ?? throw new KeyNotFoundException($"Unknown operator '{idName}'.");
        var op = info.Factory();
        op.Info = info;
        return op;
    }

    /// <summary>Every feature type gets "feature.&lt;id&gt;" automatically.</summary>
    private static void RegisterFeatureOperators()
    {
        foreach (var fi in Features.FeatureRegistry.All)
        {
            var info = fi;
            Register(new OperatorInfo(fi.OperatorId, fi.DisplayName, fi.Description, fi.Icon, OpFlags.Register | OpFlags.Undo, fi.Shortcut,
                typeof(FeatureCommandOperator), () => new FeatureCommandOperator(info)), raise: false);
        }
        Changed?.Invoke();
    }
}
