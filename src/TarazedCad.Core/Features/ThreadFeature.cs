using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Threads;
using TarazedCad.Geometry;

namespace TarazedCad.Core.Features;

/// <summary>
/// Objects whose string properties take one of a fixed list of values (shown as drop-downs by the property panels,
/// e.g. thread sizes that depend on the chosen standard). Return null for a free-text property.
/// </summary>
public interface IPropChoices
{
    IReadOnlyList<string>? ChoicesFor(string propertyName);
}

/// <summary>
/// Features with a list (<see cref="IPropChoices"/>) whose entries are kept somewhere they can be changed (a sheet
/// metal Rule): the dialog draws a small button beside the list that runs the operator, with the chosen entry as the
/// named argument.
/// </summary>
public interface IPropChoiceEditor
{
    (string Operator, string Argument, string Tip)? ChoiceEditor(string propertyName);
}

/// <summary>Features that show a short explanation in their command dialog (part description, table values).</summary>
public interface IDialogNote
{
    string? DialogNote { get; }
}

/// <summary>
/// Features that settle something while they are built which they show afterwards (the corners an Edge Flange closed,
/// said in its dialog). A result taken from the evaluator's cache (Undo, Cancel, the timeline rolled back) does not
/// build the feature again, so the evaluator keeps what was settled with the result and gives it back with it.
/// </summary>
public interface IBuildState
{
    /// <summary>What the last build settled; null before a build, or when the build failed.</summary>
    object? BuildState { get; set; }
}

/// <summary>
/// Features whose dialog note offers one change at a click: a button under the note sets an input to a value, as
/// choosing it in its list would. The dialog's OK keeps it as one undo step with the rest of the edit; Cancel drops it.
/// </summary>
public interface IDialogNoteAction
{
    /// <summary>The button's words, the input it sets (its property name) and the value; null: no button just now.</summary>
    (string Label, string Property, string Value)? NoteAction { get; }
}

/// <summary>
/// Features with a value that follows another until one of its own is typed (a hollow Cylinder's End Thickness
/// follows its Wall Thickness). Whether it follows is kept as a state, not worked out from the two texts: the dialog
/// draws a following value as an empty field showing, greyed, what it comes to; emptying the field (or setting the
/// property to an empty text from a script) makes it follow again.
/// </summary>
public interface IFollowingValues
{
    /// <summary>Null: the property is not one that follows anything. True: it follows. False: it has a typed value of its own.</summary>
    bool? Following(string propertyName);
    /// <summary>Drops the property's own value: it follows again.</summary>
    void Follow(string propertyName);
}

/// <summary>
/// Features whose dialog has rules of its own for an input: one that is shown but cannot be changed just now, a list
/// that shows a value under another heading, an edit the feature takes in its own way (the Polyhedron's Shape
/// leads: Faces goes only through the counts the shape has). Scripts and saved designs set the properties as ever.
/// </summary>
public interface IDialogRules
{
    /// <summary>True when the dialog shows this input but it cannot be changed (a Cuboctahedron's Faces is 14).</summary>
    bool DialogLocked(string propertyName);
    /// <summary>What a list shows as chosen for this input, where that is not the value itself; null: the value.</summary>
    string? DialogShown(string propertyName);
    /// <summary>
    /// An edit made at the dialog. True: the feature took it (in its own way). False: the property is set as usual.
    /// <paramref name="typed"/>: the value was typed (not dragged or picked), so a change made to it is worth a word.
    /// </summary>
    bool DialogSet(string propertyName, object? value, bool typed);
}

public enum ThreadSide { Auto, Internal, External }

/// <summary>
/// Thread on cylindrical faces (Fusion Modify ▸ Thread). Holes get internal threads, shafts external ones. Cosmetic
/// (default) stores the spec on the face and draws a thread indication; Modeled cuts the ISO 68-1 basic profile.
/// Query the result with <see cref="ThreadService"/>.
/// </summary>
[Feature("thread", "Thread", Category = "Modify", Icon = "thread", Order = 25, Description = "Cosmetic or modelled ISO metric / unified threads on holes and shafts.")]
public sealed class ThreadFeature : Feature, IPropChoices, IDialogNote
{
    public const string Auto = "Auto";

    [Prop("Faces", Subtype = PropSubtype.TopoSelection, Order = -50, Description = "Cylindrical faces: holes get internal, shafts external threads.")]
    public List<BodyTopoRef> Faces { get; set; } = new();
    [Prop("Thread Type")] public ThreadStandard Standard { get; set; } = ThreadStandard.MetricCoarse;
    [Prop("Size", Description = "Auto picks the size that fits the face: by tap drill for holes, by major diameter for shafts.")]
    public string Size { get; set; } = Auto;
    [Prop("Class", Description = "Tolerance class (6H/6g metric, 2B/2A unified). Auto uses the default for the side.")]
    public string ThreadClass { get; set; } = Auto;
    [Prop("Side")] public ThreadSide Side { get; set; } = ThreadSide.Auto;
    [Prop("Full Length")] public bool FullLength { get; set; } = true;
    [Prop("Length", Subtype = PropSubtype.Distance, ShowIf = "!FullLength")] public Expr Length { get; set; } = "6 mm";
    [Prop("Modeled", Description = "Cut true helical thread geometry (ISO 68-1 basic profile) instead of a cosmetic thread.")]
    public bool Modeled { get; set; }
    [Prop("Left Hand")] public bool LeftHanded { get; set; }
    [Prop("Flip Start", Description = "Start the thread at the other end of the face.")] public bool Flip { get; set; }

    public override string? MissingInput() => Faces.Count == 0 ? "Select cylindrical faces (holes or shafts)." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Faces = selection.OfKind(SelKind.Face).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        return Faces.Count > 0;
    }

    public IReadOnlyList<string>? ChoicesFor(string propertyName) => propertyName switch
    {
        nameof(Size) => ThreadTables.Names(Standard).Prepend(Auto).ToList(),
        // Internal classes unless the side is External; with Auto the external classes are offered as well.
        nameof(ThreadClass) => ThreadTables.Classes(Standard, Side != ThreadSide.External).Concat(Side == ThreadSide.Auto ? ThreadTables.Classes(Standard, false) : Array.Empty<string>()).Prepend(Auto).ToList(),
        _ => null,
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public string? DialogNote
    {
        get
        {
            var s = ThreadTables.Find(Size, Standard);
            if (s == null) return Size == Auto ? "Size is chosen from the face diameter." : $"Unknown {Standard} size '{Size}'.";
            return $"{s.Name}: major Ø{s.MajorDiameter:0.###}, basic minor Ø{s.BasicMinorDiameter:0.###}, pitch {s.Pitch:0.####} mm; tap drill {s.TapDrillLabel}.";
        }
    }

    /// <summary>The size for a face: the chosen one, or the best fit when Size is Auto.</summary>
    public ThreadSize SizeFor(double faceDiameter, bool isInternal)
    {
        if (!string.Equals(Size, Auto, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(Size))
            return ThreadTables.Find(Size, Standard) ?? ThreadTables.Find(Size) ?? throw new FeatureException($"Unknown thread size '{Size}' for {Standard}.");
        return isInternal ? ThreadTables.ClosestByHole(Standard, faceDiameter) : ThreadTables.ClosestByMajor(Standard, faceDiameter);
    }

    public override void Evaluate(EvalContext ctx)
    {
        double length = FullLength ? 0 : ctx.Length(Length, "Length");
        if (!FullLength && length <= 0) throw new FeatureException("Thread length must be positive.");
        // Measure every face first: a modelled thread renumbers its body's faces.
        var jobs = new List<(string Key, CylinderFace Cyl)>();
        foreach (var f in Faces)
        {
            var body = ctx.Body(f.BodyKey);
            if (body.Shape == null) throw new FeatureException($"{ctx.BodyName(body)} is reference geometry and cannot be threaded.");
            var mesh = ctx.MeshOf(body);
            var idx = ThreadGeometry.ResolveCylinder(mesh, f.Topo);
            if (idx < 0) throw new FeatureException($"A selected face of {ctx.BodyName(body)} is not cylindrical or can no longer be found. Re-select it.");
            var cyl = ThreadGeometry.Analyze(mesh, idx) ?? throw new FeatureException($"Face {idx} of {ctx.BodyName(body)} is not cylindrical.");
            if (jobs.Any(j => j.Key == body.Key && j.Cyl.Face == idx)) continue;
            jobs.Add((body.Key, cyl));
        }
        foreach (var (key, cyl) in jobs)
        {
            // Auto side: a concave cylinder (a bore) is internal, a convex one (a shaft) external. Auto size matches a
            // bore to the tap drill and a shaft to the major diameter.
            bool isInternal = Side == ThreadSide.Auto ? cyl.Internal : Side == ThreadSide.Internal;
            var size = SizeFor(2 * cyl.Radius, isInternal);
            var cls = string.Equals(ThreadClass, Auto, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(ThreadClass) ? null : ThreadClass;
            ThreadGeometry.Apply(ctx, key, cyl, new ThreadRequest
            {
                Size = size, ThreadClass = cls, Internal = isInternal, Modeled = Modeled, LeftHanded = LeftHanded,
                FullLength = FullLength, Length = length, Flip = Flip,
            });
        }
    }

    public override string Summary() => $"Thread {(Size == Auto ? Standard.ToString() : Size)} ({(Modeled ? "modelled" : "cosmetic")})";
}
