using System.Globalization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;

namespace TarazedCad.Core.Ops;

// Sketch commands. Coordinates are 2D sketch coordinates in mm, in the sketch plane's own frame (its X and Y axes),
// not world coordinates. Entities are addressed by their integer ids within the sketch (curves, points and
// constraints share one id space); scripts pass several as text such as "3, 5, 8".
// After each edit the sketch's constraint solver is run (SketchModel.Solve), which moves the geometry so that all
// constraints and dimensions hold, then the design is recomputed so profiles and dependent features update.

/// <summary>Helpers shared by sketch operators.</summary>
public static class SketchEditing
{
    /// <summary>Re-solves the active sketch in place using current parameter values.</summary>
    public static SolveResult Solve(CadSession s, SketchFeature sk)
    {
        // Order matters: new dimensions first get model parameter names (d5, ...), then the parameter table is
        // rebuilt so every dimension expression has a current value, then the solver reads those values.
        sk.AssignDimensionParams(s.Doc);
        ParameterTable.Build(s.Doc); // refresh dimension expression values
        sk.UpdateTexts(sk.Model);    // parametric text heights, fitted text frames
        return sk.Model.Solve(sk.DimensionValue);
    }

    /// <summary>Finishes an interactive sketch edit: solve, re-evaluate, record an undo step.</summary>
    public static void CommitEdit(CadSession s, string label)
    {
        if (s.ActiveSketch is { } sk) Solve(s, sk);
        s.Recompute();
        s.Commit(label);
    }

    /// <summary>
    /// Entity ids from script text: "3, 5 8;12" (commas, semicolons or spaces); throws FormatException on bad text.
    /// </summary>
    public static List<int> ParseIds(string ids) =>
        ids.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToList();

    /// <summary>
    /// Points from script text: "x,y; x,y; ..." in mm, parentheses optional ("(0,0); (10,5)"); plain numbers only.
    /// </summary>
    public static List<Vec2d> ParsePoints(string pts) =>
        pts.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p =>
        {
            var c = p.Trim('(', ')').Split(',', StringSplitOptions.TrimEntries);
            return new Vec2d(double.Parse(c[0], CultureInfo.InvariantCulture), double.Parse(c[1], CultureInfo.InvariantCulture));
        }).ToList();
}

/// <summary>Base for operators that require sketch mode.</summary>
public abstract class SketchOperator : Operator
{
    public override bool Poll(OpContext ctx)
    {
        if (ctx.Session.ActiveSketch != null) return true;
        PollMessage = "Only available while editing a sketch.";
        return false;
    }

    protected static SketchModel Model(OpContext ctx) => ctx.Session.ActiveSketch!.Model;

    /// <summary>Solves after a change; reports conflicts.</summary>
    /// <remarks>
    /// An over-constrained or inconsistent sketch is a warning, not a failure: the edit stays (and is undoable), so
    /// the user can remove the conflicting constraint.
    /// </remarks>
    protected static OpStatus Solved(OpContext ctx)
    {
        var r = SketchEditing.Solve(ctx.Session, ctx.Session.ActiveSketch!);
        if (r.Status is SolveStatus.OverConstrained or SolveStatus.Inconsistent)
            ctx.Report(ReportLevel.Warning, $"Sketch is over-constrained ({string.Join(", ", r.ConflictingConstraints)}).");
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
}

[Operator("sketch.create", "Create Sketch", Description = "Create a sketch on a plane or planar face and start editing it.", Icon = "sketch")]
public sealed class CreateSketchOp : Operator, IModalPickOperator
{
    public IReadOnlySet<SelKind> PickKinds { get; } = new HashSet<SelKind> { SelKind.OriginPlane, SelKind.ConstructionPlane, SelKind.Face };
    public string Prompt => "Select a plane or planar face for the sketch (Esc to cancel)";

    /// <summary>Started from the app (toolbar, menu, shortcut) rather than a script.</summary>
    private bool _interactive;

    // A plane already given or selected: create the sketch at once. Otherwise (interactive only) wait in modal mode
    // for the user to click a plane or planar face; the UI limits picking to PickKinds.
    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        _interactive = ctx.Ui != null;
        // What is selected already is taken as the place to sketch, as Execute takes it: the last plane or face.
        // In the app a face that is not flat does not count (a dome left selected by the command before): the
        // command then asks for a plane, as it does with nothing selected, rather than failing on that face.
        var chosen = ctx.Selection.Items.LastOrDefault(i => i.Kind is SelKind.Face or SelKind.ConstructionPlane or SelKind.OriginPlane);
        bool flat = chosen is not { Kind: SelKind.Face } || ctx.Ui == null || IsFlat(ctx, chosen);
        var hasPlane = !string.IsNullOrEmpty(Plane) || (chosen != null && flat);
        if (hasPlane || ctx.Ui == null) return Execute(ctx);
        ctx.Selection.Clear();
        ctx.Report(ReportLevel.Info, Prompt);
        return OpStatus.RunningModal;
    }

    private static bool IsFlat(OpContext ctx, SelItem face)
    {
        if (ctx.Session.State.Body(face.Key) is not { } body) return false;
        var mesh = body.Mesh(ctx.Session.Kernel, ctx.Session.Evaluator.Tessellation);
        return face.Index >= 0 && face.Index < mesh.Faces.Count && mesh.Faces[face.Index].Kind == SurfaceKind.Plane;
    }

    // Esc cancels; a click on a pickable item selects it and tries Execute. If that fails (e.g. a curved face),
    // keep waiting for another pick instead of ending the command.
    public override OpStatus Modal(OpContext ctx, OpEvent ev)
    {
        if (ev.Type == "key_down" && ev.Key == "Escape") return OpStatus.Cancelled;
        if (ev.Type != "mouse_down" || ev.Hover is not { } item || !PickKinds.Contains(item.Kind)) return OpStatus.RunningModal;
        ctx.Selection.Set(item);
        var st = Execute(ctx);
        return st == OpStatus.Finished ? OpStatus.Finished : OpStatus.RunningModal;
    }

    /// <summary>"XY", "XZ", "YZ", a construction plane feature id, or empty to use the selection.</summary>
    [Prop("Plane")] public string Plane { get; set; } = "";

    /// <summary>Which of its body's faces a sketch is put on (<see cref="TopoNote"/>), from the body as it now stands.</summary>
    public static TopoNote? FaceNote(CadSession s, string bodyKey, int face) =>
        s.State.Body(bodyKey) is { } body ? TopoNote.OfFace(body.Mesh(s.Kernel, s.Evaluator.Tessellation), face, body.Placed) : null;
    /// <summary>On a body face, project its edges into the new sketch (always when started from the app).</summary>
    [Prop("Project Edges")] public bool ProjectEdges { get; set; }

    public override bool Poll(OpContext ctx) { PollMessage = "Finish the current sketch first."; return ctx.Session.ActiveSketchId == null && ctx.Session.ActiveEdit == null; }

    public override OpStatus Execute(OpContext ctx)
    {
        PlaneRef? plane = Plane.ToUpperInvariant() switch
        {
            "XY" => PlaneRef.XY,
            "XZ" => PlaneRef.XZ,
            "YZ" => PlaneRef.YZ,
            "" => null,
            _ => ctx.Doc.FindFeature(Plane) is ConstructionPlaneFeature ? PlaneRef.OfConstruction(Plane) : null,
        };
        if (plane == null)
        {
            var sel = ctx.Selection.Items.LastOrDefault(i => i.Kind is SelKind.Face or SelKind.ConstructionPlane or SelKind.OriginPlane);
            plane = sel?.Kind switch
            {
                SelKind.Face when sel.Topo != null => PlaneRef.OfFace(sel.Key, sel.Topo.Value, FaceNote(ctx.Session, sel.Key, sel.Index)),
                SelKind.ConstructionPlane => PlaneRef.OfConstruction(sel.Key),
                SelKind.OriginPlane => sel.Key switch { "XZ" => PlaneRef.XZ, "YZ" => PlaneRef.YZ, _ => PlaneRef.XY },
                _ => null,
            };
        }
        if (plane == null)
        {
            if (!string.IsNullOrEmpty(Plane)) return Fail(ctx, $"Unknown plane '{Plane}'.");
            if (ctx.Ui != null) { ctx.Report(ReportLevel.Info, "Select a plane or planar face for the sketch."); return OpStatus.Cancelled; }
            plane = PlaneRef.XY;
        }
        // Insert and evaluate to find out whether the plane works (a face that is not planar is an error); on
        // failure take the sketch out again so nothing is left behind.
        // (The name counters are put back too: a try that failed must not use up a number, or the first sketch that
        // works after two that did not is called Sketch3.)
        var counters = new Dictionary<string, int>(ctx.Doc.NameCounters);
        var f = new SketchFeature { Plane = plane };
        ctx.Doc.InsertFeature(f);
        ctx.Session.Recompute();
        if (f.Health == FeatureHealth.Error)
        {
            ctx.Doc.RemoveFeature(f.Id);
            ctx.Doc.NameCounters = counters;
            ctx.Session.Recompute();
            return Fail(ctx, f.HealthMessage ?? "Cannot sketch there.");
        }
        ctx.Session.ActiveSketchId = f.Id;
        // On a body face, its edges come in as projected (reference) geometry, as in Fusion: corners and edges to snap
        // and constrain to, linked so they follow the body. Always when started in the app; scripts ask for it
        // (project_edges=True), so their profile numbering stays as it was.
        if ((_interactive || ProjectEdges) && plane.Kind == PlaneRefKind.Face && plane.BodyKey != null && plane.Face is { } faceRef)
        {
            // The face reference is resolved against the current mesh (its stored index may be stale).
            var body = ctx.Session.State.Body(plane.BodyKey);
            var faceIndex = body == null ? -1 : TopoResolver.Resolve(body.Mesh(ctx.Session.Kernel, ctx.Session.Evaluator.Tessellation), faceRef);
            if (faceIndex >= 0 && SketchProjection.Project(ctx.Session, f, SketchProjection.FaceEdges(ctx.Session, plane.BodyKey, faceIndex)) > 0)
            {
                SketchEditing.Solve(ctx.Session, f);
                ctx.Session.Recompute();
            }
        }
        ctx.Selection.Clear();
        ctx.Ui?.EnterSketch(f.Id);
        return OpStatus.Finished;
    }
}

[Operator("sketch.edit", "Edit Sketch", Description = "Enter sketch mode (rolls the timeline to the sketch).", Icon = "sketch", Flags = OpFlags.Register)]
public sealed class EditSketchOp : Operator
{
    [Prop("Sketch")] public string Sketch { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var f = ctx.Doc.FindFeature<SketchFeature>(Sketch) ?? ctx.Doc.Features.OfType<SketchFeature>().FirstOrDefault(x => x.Name == Sketch);
        if (f == null) return Fail(ctx, "Sketch not found.");
        // Roll the timeline back to just after the sketch (later features are not evaluated while it is edited) and
        // remember where the marker was; sketch.finish puts it back.
        var i = ctx.Doc.IndexOf(f.Id);
        ctx.Session.SketchMarkerBefore = ctx.Doc.Marker;
        ctx.Doc.Marker = i + 1 >= ctx.Doc.Features.Count ? -1 : i + 1;
        ctx.Session.ActiveSketchId = f.Id;
        ctx.Selection.Clear();
        ctx.Session.Recompute();
        ctx.Ui?.EnterSketch(f.Id);
        return OpStatus.Finished;
    }
}

[Operator("sketch.finish", "Finish Sketch", Icon = "check", Shortcut = "Ctrl+Enter")]
public sealed class FinishSketchOp : SketchOperator
{
    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        var sk = s.ActiveSketch!;
        SketchEditing.Solve(s, sk);
        s.ActiveSketchId = null;
        if (s.SketchMarkerBefore is { } m) { ctx.Doc.Marker = m; s.SketchMarkerBefore = null; }
        ctx.Selection.Clear();
        s.Recompute();
        ctx.Ui?.ExitSketch();
        return OpStatus.Finished;
    }
}

[Operator("sketch.line", "Line", Description = "Add a line (sketch coordinates, mm).", Icon = "line")]
public sealed class SketchLineOp : SketchOperator
{
    [Prop("X1")] public double X1 { get; set; }
    [Prop("Y1")] public double Y1 { get; set; }
    [Prop("X2")] public double X2 { get; set; } = 10;
    [Prop("Y2")] public double Y2 { get; set; }
    [Prop("Construction")] public bool Construction { get; set; }
    public int CreatedId { get; private set; }
    public override OpStatus Execute(OpContext ctx)
    {
        if (new Vec2d(X1, Y1).ApproxEquals(new Vec2d(X2, Y2), 1e-9)) return Fail(ctx, "Line has zero length.");
        CreatedId = Model(ctx).AddLine(new Vec2d(X1, Y1), new Vec2d(X2, Y2), Construction);
        return Solved(ctx);
    }
}

[Operator("sketch.rectangle", "Rectangle", Description = "Two-point rectangle.", Icon = "rectangle")]
public sealed class SketchRectangleOp : SketchOperator
{
    [Prop("X1")] public double X1 { get; set; }
    [Prop("Y1")] public double Y1 { get; set; }
    [Prop("X2")] public double X2 { get; set; } = 20;
    [Prop("Y2")] public double Y2 { get; set; } = 10;
    [Prop("Centered")] public bool Centered { get; set; }
    public override OpStatus Execute(OpContext ctx)
    {
        if (Math.Abs(X2 - X1) < 1e-9 || Math.Abs(Y2 - Y1) < 1e-9) return Fail(ctx, "Rectangle has zero size.");
        if (Centered) Model(ctx).AddCenterRectangle(new Vec2d(X1, Y1), new Vec2d(X2, Y2));
        else Model(ctx).AddRectangle(new Vec2d(X1, Y1), new Vec2d(X2, Y2));
        return Solved(ctx);
    }
}

[Operator("sketch.circle", "Circle", Description = "Circle from its centre (X, Y) and radius.", Icon = "circle")]
public sealed class SketchCircleOp : SketchOperator
{
    [Prop("X")] public double X { get; set; }
    [Prop("Y")] public double Y { get; set; }
    [Prop("Radius", Min = 1e-9)] public double Radius { get; set; } = 5;
    [Prop("Construction")] public bool Construction { get; set; }
    public override OpStatus Execute(OpContext ctx) { Model(ctx).AddCircle(new Vec2d(X, Y), Radius, Construction); return Solved(ctx); }
}

[Operator("sketch.arc", "Three-Point Arc", Icon = "arc")]
public sealed class SketchArcOp : SketchOperator
{
    [Prop("X1")] public double X1 { get; set; }
    [Prop("Y1")] public double Y1 { get; set; }
    [Prop("Xm")] public double Xm { get; set; } = 5;
    [Prop("Ym")] public double Ym { get; set; } = 5;
    [Prop("X2")] public double X2 { get; set; } = 10;
    [Prop("Y2")] public double Y2 { get; set; }
    public override OpStatus Execute(OpContext ctx)
    {
        Model(ctx).AddArcThreePoint(new Vec2d(X1, Y1), new Vec2d(Xm, Ym), new Vec2d(X2, Y2));
        return Solved(ctx);
    }
}

[Operator("sketch.polygon", "Polygon", Icon = "polygon")]
public sealed class SketchPolygonOp : SketchOperator
{
    [Prop("Center X")] public double X { get; set; }
    [Prop("Center Y")] public double Y { get; set; }
    [Prop("Radius", Min = 1e-9)] public double Radius { get; set; } = 10;
    [Prop("Sides", Min = 3, Max = 200)] public int Sides { get; set; } = 6;
    [Prop("Inscribed")] public bool Inscribed { get; set; } = true;
    // The second point fixes size and rotation: one vertex (inscribed) or one edge midpoint (circumscribed) lies
    // on the +X side of the centre at Radius.
    public override OpStatus Execute(OpContext ctx)
    {
        Model(ctx).AddPolygon(new Vec2d(X, Y), new Vec2d(X + Radius, Y), Sides, Inscribed);
        return Solved(ctx);
    }
}

[Operator("sketch.slot", "Slot", Icon = "slot")]
public sealed class SketchSlotOp : SketchOperator
{
    [Prop("X1")] public double X1 { get; set; }
    [Prop("Y1")] public double Y1 { get; set; }
    [Prop("X2")] public double X2 { get; set; } = 20;
    [Prop("Y2")] public double Y2 { get; set; }
    [Prop("Width", Min = 1e-9)] public double Width { get; set; } = 6;
    public override OpStatus Execute(OpContext ctx) { Model(ctx).AddSlot(new Vec2d(X1, Y1), new Vec2d(X2, Y2), Width); return Solved(ctx); }
}

[Operator("sketch.spline", "Spline", Description = "Fit-point spline: points=\"x,y; x,y; ...\".", Icon = "spline")]
public sealed class SketchSplineOp : SketchOperator
{
    [Prop("Points")] public string Points { get; set; } = "0,0; 10,5; 20,0";
    public override OpStatus Execute(OpContext ctx)
    {
        var pts = SketchEditing.ParsePoints(Points);
        if (pts.Count < 2) return Fail(ctx, "A spline needs at least two points.");
        Model(ctx).AddSpline(pts);
        return Solved(ctx);
    }
}

[Operator("sketch.point", "Point", Icon = "point")]
public sealed class SketchPointOp : SketchOperator
{
    [Prop("X")] public double X { get; set; }
    [Prop("Y")] public double Y { get; set; }
    public override OpStatus Execute(OpContext ctx) { Model(ctx).AddPoint(new Vec2d(X, Y)); return Solved(ctx); }
}

[Operator("sketch.constrain", "Add Constraint", Description = "Add a geometric constraint between sketch entities (ids).", Icon = "constraint")]
public sealed class SketchConstrainOp : SketchOperator
{
    [Prop("Type")] public SkConstraintType Type { get; set; } = SkConstraintType.Horizontal;
    [Prop("Entities")] public string Entities { get; set; } = "";

    /// <summary>
    /// Available only when the selected sketch geometry can take this constraint (the toolbar and menus grey it out
    /// otherwise, with the reason as the message). Scripts that name their entities are validated when they run.
    /// </summary>
    public override bool Poll(OpContext ctx)
    {
        if (!base.Poll(ctx)) return false;
        if (Entities.Length > 0) return true;
        var label = Info?.Label ?? Type.ToString();
        var ids = SelectedEntities(ctx);
        if (ids.Count == 0) { PollMessage = $"{label}: select the sketch geometry to constrain first."; return false; }
        if (Model(ctx).CanConstrain(Type, ids, out var why)) return true;
        PollMessage = why ?? $"{label} cannot be applied to the selection.";
        return false;
    }

    public override OpStatus Execute(OpContext ctx)
    {
        var ids = Entities.Length > 0 ? SketchEditing.ParseIds(Entities) : SelectedEntities(ctx);
        if (ids.Count == 0) return Fail(ctx, "Select sketch entities.");
        Model(ctx).AddConstraint(Type, ids.ToArray());
        return Solved(ctx);
    }

    internal static List<int> SelectedEntities(OpContext ctx) =>
        ctx.Selection.OfKind(SelKind.SketchCurve, SelKind.SketchPoint).Where(s => s.Key == ctx.Session.ActiveSketchId).Select(s => s.Index).ToList();
}

[Operator("sketch.dimension", "Sketch Dimension", Description = "Add a driving dimension; the value may be an expression using parameters.", Icon = "dimension")]
public sealed class SketchDimensionOp : SketchOperator
{
    [Prop("Type")] public SkConstraintType Type { get; set; } = SkConstraintType.Distance;
    [Prop("Entities")] public string Entities { get; set; } = "";
    [Prop("Value")] public string Value { get; set; } = "10 mm";
    [Prop("Label", Description = "Sketch point (mm) of the value label; empty = automatic.")] public Vec2d? Label { get; set; }
    public int CreatedId { get; private set; }
    public override OpStatus Execute(OpContext ctx)
    {
        var ids = Entities.Length > 0 ? SketchEditing.ParseIds(Entities) : SketchConstrainOp.SelectedEntities(ctx);
        if (ids.Count == 0) return Fail(ctx, "Select sketch entities to dimension.");
        // Driving dimension: its value moves the geometry. Driven (reference) dimension: it only displays the
        // current value. A new dimension that would over-constrain the sketch is added as driven instead.
        var m = Model(ctx);
        var driving = !m.WouldOverConstrain(Type, ids.ToArray());
        var id = CreatedId = m.AddDimension(Type, Value, ids.ToArray());
        if (!driving)
        {
            m.Constraint(id).Driving = false;
            ctx.Report(ReportLevel.Info, "The sketch is already constrained there: added a driven (reference) dimension.");
        }
        // Placed before solving: the label is stored in the dimension's frame, so it moves with the geometry the new value drives.
        if (Label is { } at) m.SetDimensionLabel(m.Constraint(id), at);
        return Solved(ctx);
    }
}

[Operator("sketch.move_dimension_label", "Move Dimension", Description = "Move a dimension's value label (display only; the value does not change).", Icon = "dimension")]
public sealed class SketchMoveDimensionLabelOp : SketchOperator
{
    [Prop("Constraint")] public int Constraint { get; set; }
    [Prop("Label", Description = "Sketch point (mm) of the value label; empty = automatic placement.")] public Vec2d? Label { get; set; }
    public override OpStatus Execute(OpContext ctx)
    {
        var m = Model(ctx);
        if (!m.IsConstraint(Constraint) || m.Constraint(Constraint) is not { IsDimension: true } c) return Fail(ctx, "Dimension not found.");
        if (Label is { } at) m.SetDimensionLabel(c, at);
        else c.LabelPlacement = null;
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
}

[Operator("sketch.set_dimension", "Edit Dimension", Icon = "dimension")]
public sealed class SketchSetDimensionOp : SketchOperator
{
    [Prop("Constraint")] public int Constraint { get; set; }
    [Prop("Value")] public string Value { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var m = Model(ctx);
        if (!m.Exists(Constraint)) return Fail(ctx, "Dimension not found.");
        m.Constraint(Constraint).Expression = Value;
        return Solved(ctx);
    }
}

[Operator("sketch.delete", "Delete Sketch Entities", Icon = "delete", Shortcut = "Delete")]
public sealed class SketchDeleteOp : SketchOperator
{
    [Prop("Entities")] public string Entities { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var ids = Entities.Length > 0 ? SketchEditing.ParseIds(Entities)
            : ctx.Selection.OfKind(SelKind.SketchCurve, SelKind.SketchPoint, SelKind.SketchConstraint).Select(s => s.Index).ToList();
        if (ids.Count == 0) return Fail(ctx, "Select sketch entities to delete.");
        // Ids already gone are skipped (deleting a curve also deletes end points no other curve uses).
        var m = Model(ctx);
        foreach (var id in ids) if (m.Exists(id)) m.Delete(id);
        ctx.Selection.Clear();
        return Solved(ctx);
    }
}

[Operator("sketch.toggle_construction", "Normal/Construction", Icon = "construction", Shortcut = "X")]
public sealed class SketchToggleConstructionOp : SketchOperator
{
    [Prop("Curves")] public string Curves { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        // Construction curves are reference geometry: shown, but ignored when profiles are detected.
        var ids = Curves.Length > 0 ? SketchEditing.ParseIds(Curves) : ctx.Selection.OfKind(SelKind.SketchCurve).Select(s => s.Index).ToList();
        var m = Model(ctx);
        foreach (var id in ids) if (m.Exists(id) && m.Curves.Any(c => c.Id == id)) m.Curve(id).Construction = !m.Curve(id).Construction;
        return Solved(ctx);
    }
}

[Operator("sketch.trim", "Trim", Description = "Remove the curve segment nearest the pick point.", Icon = "trim")]
public sealed class SketchTrimOp : SketchOperator
{
    [Prop("Curve")] public int Curve { get; set; }
    [Prop("X")] public double X { get; set; }
    [Prop("Y")] public double Y { get; set; }
    public override OpStatus Execute(OpContext ctx) => Model(ctx).Trim(Curve, new Vec2d(X, Y)) ? Solved(ctx) : Fail(ctx, "Nothing to trim there.");
}

[Operator("sketch.extend", "Extend", Icon = "extend")]
public sealed class SketchExtendOp : SketchOperator
{
    [Prop("Curve")] public int Curve { get; set; }
    [Prop("X")] public double X { get; set; }
    [Prop("Y")] public double Y { get; set; }
    public override OpStatus Execute(OpContext ctx) => Model(ctx).Extend(Curve, new Vec2d(X, Y)) ? Solved(ctx) : Fail(ctx, "Nothing to extend to.");
}

[Operator("sketch.fillet", "Sketch Fillet", Icon = "fillet")]
public sealed class SketchFilletOp : SketchOperator
{
    [Prop("Point")] public int Point { get; set; }
    [Prop("Radius", Min = 1e-9)] public double Radius { get; set; } = 2;
    public override OpStatus Execute(OpContext ctx) => Model(ctx).FilletCorner(Point, Radius).Count > 0 ? Solved(ctx) : Fail(ctx, "Select a corner shared by two curves.");
}

[Operator("sketch.offset", "Offset", Icon = "offset", Shortcut = "O")]
public sealed class SketchOffsetOp : SketchOperator
{
    [Prop("Curves")] public string Curves { get; set; } = "";
    [Prop("Distance")] public double Distance { get; set; } = 2;
    public override OpStatus Execute(OpContext ctx)
    {
        var ids = Curves.Length > 0 ? SketchEditing.ParseIds(Curves) : ctx.Selection.OfKind(SelKind.SketchCurve).Select(s => s.Index).ToList();
        if (ids.Count == 0) return Fail(ctx, "Select curves to offset.");
        Model(ctx).Offset(ids, Distance);
        return Solved(ctx);
    }
}

[Operator("sketch.mirror", "Sketch Mirror", Icon = "mirror")]
public sealed class SketchMirrorOp : SketchOperator
{
    [Prop("Curves")] public string Curves { get; set; } = "";
    [Prop("Mirror Line")] public int MirrorLine { get; set; }
    public override OpStatus Execute(OpContext ctx)
    {
        var ids = SketchEditing.ParseIds(Curves);
        if (ids.Count == 0) return Fail(ctx, "Specify curves to mirror.");
        Model(ctx).Mirror(ids, MirrorLine);
        return Solved(ctx);
    }
}

[Operator("sketch.circular_pattern", "Sketch Circular Pattern", Icon = "pattern_circ")]
public sealed class SketchCircularPatternOp : SketchOperator
{
    [Prop("Curves")] public string Curves { get; set; } = "";
    [Prop("Center X")] public double X { get; set; }
    [Prop("Center Y")] public double Y { get; set; }
    [Prop("Count", Min = 2)] public int Count { get; set; } = 6;
    [Prop("Total Angle", Subtype = PropSubtype.Angle)] public double Angle { get; set; } = Math.PI * 2;
    public override OpStatus Execute(OpContext ctx)
    {
        Model(ctx).CircularPattern(SketchEditing.ParseIds(Curves), new Vec2d(X, Y), Count, Angle);
        return Solved(ctx);
    }
}

[Operator("sketch.project", "Project", Description = "Project body edges or faces into the sketch (linked to the body): with nothing selected, pick them in the viewport — Enter or Esc when done.", Icon = "project", Shortcut = "P")]
public sealed class SketchProjectOp : SketchOperator, IModalPickOperator
{
    private int _added;
    public IReadOnlySet<SelKind> PickKinds { get; } = new HashSet<SelKind> { SelKind.Edge, SelKind.Face };
    public string Prompt => "Project: pick body edges or faces to bring into the sketch · Enter or Esc when done";

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (ctx.Selection.Items.Any(i => i.Kind is SelKind.Edge or SelKind.Face) || ctx.Ui == null) return Execute(ctx);
        ctx.Selection.Clear();
        _added = 0;
        ctx.Report(ReportLevel.Info, Prompt);
        return OpStatus.RunningModal;
    }

    // Stays modal so several edges or faces can be picked in a row; each pick is projected and solved at once. Enter
    // or Esc ends the command: Finished (one undo step for all picks) if anything was projected, else Cancelled.
    public override OpStatus Modal(OpContext ctx, OpEvent ev)
    {
        if (ev.Type == "key_down" && ev.Key is "Escape" or "Enter" or "KeypadEnter")
            return _added > 0 ? OpStatus.Finished : OpStatus.Cancelled;
        if (ev.Type != "mouse_down" || ev.Hover is not { Topo: not null } item || !PickKinds.Contains(item.Kind)) return OpStatus.RunningModal;
        var s = ctx.Session;
        var sk = s.ActiveSketch!;
        var n = item.Kind == SelKind.Face
            ? SketchProjection.Project(s, sk, SketchProjection.FaceEdges(s, item.Key, item.Index))
            : SketchProjection.Project(s, sk, new[] { (item.Key, item.Index, item.Topo!.Value) });
        _added += n;
        Solved(ctx);
        ctx.Report(ReportLevel.Info, n > 0 ? $"Projected {n} curve(s) · pick more, Enter or Esc when done" : "Already projected.");
        return OpStatus.RunningModal;
    }

    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        var sk = s.ActiveSketch!;
        var edges = ctx.Selection.OfKind(SelKind.Edge).Where(e => e.Topo != null).ToList();
        var faces = ctx.Selection.OfKind(SelKind.Face).Where(f => f.Topo != null).ToList();
        if (edges.Count == 0 && faces.Count == 0) return Fail(ctx, "Select body edges or faces to project.");
        int added = SketchProjection.Project(s, sk, edges.Select(e => (e.Key, e.Index, e.Topo!.Value)));
        foreach (var f in faces) added += SketchProjection.Project(s, sk, SketchProjection.FaceEdges(s, f.Key, f.Index));
        ctx.Selection.Clear();
        ctx.Report(ReportLevel.Info, $"Projected {added} curve(s).");
        return Solved(ctx);
    }
}

/// <summary>Body edges projected into a sketch as reference geometry linked to the edge (Fusion "Project").</summary>
public static class SketchProjection
{
    /// <summary>Projects the edges (skipping ones already projected into this sketch); returns the number of curves added.</summary>
    public static int Project(CadSession s, SketchFeature sk, IEnumerable<(string BodyKey, int Edge, TopoRef Topo)> edges)
    {
        // The sketch plane's frame (world placement of the sketch's 2D axes) from the last evaluation; each edge is
        // taken to world coordinates with its component's placement and then flattened onto that plane.
        var frame = s.State.Sketches.TryGetValue(sk.Id, out var ev) ? ev.Frame : Frame3d.XY;
        var ectx = new EvalContext(s.Kernel, s.Doc, s.State, sk, s.Result!.Parameters, s.Evaluator.Tessellation);
        int added = 0;
        foreach (var (bodyKey, edge, picked) in edges)
        {
            if (sk.Projections.Any(l => l.Source.BodyKey == bodyKey && (l.Source.Topo with { Name = null }).Equals(picked with { Name = null }))) continue;
            var body = s.State.Body(bodyKey);
            if (body == null) continue;
            var mesh = ectx.MeshOf(body);
            // Unsigned compare: one test rejects both negative and too-large indices.
            if ((uint)edge >= (uint)mesh.Edges.Count) continue;
            // The edge's name with it (v194), so the curves follow that edge after a change further back.
            var topo = picked.Name != null ? picked : picked with { Name = TopoNames.Of(body, TopoKind.Edge, edge, s.Kernel, s.Evaluator.Tessellation) };
            var curves = SketchFeature.ProjectEdge(mesh.Edges[edge], ectx.ComponentToWorld(body.ComponentId), frame);
            if (curves.Count == 0) continue;
            // The link remembers which body edge the new curves came from, so re-evaluation can move them when the
            // body changes (and so the same edge is not projected twice).
            var ids = sk.Model.AddReferenceCurves(curves);
            sk.Projections.Add(new ProjectionLink { Source = new BodyTopoRef(bodyKey, topo), Note = TopoNote.OfEdge(mesh, edge, body.Placed), CurveIds = ids });
            added += ids.Count;
        }
        return added;
    }

    /// <summary>
    /// The sketch curves standing for a body edge, projecting it first if it isn't in the sketch yet (snapping to a model
    /// vertex or edge midpoint while drawing). Empty when the edge can't be projected.
    /// </summary>
    public static List<int> EnsureProjected(CadSession s, SketchFeature sk, string bodyKey, int edge, TopoRef topo)
    {
        // The same edge whether or not either was given its name (Project names the edges it links).
        ProjectionLink? Link() => sk.Projections.FirstOrDefault(l => l.Source.BodyKey == bodyKey && (l.Source.Topo with { Name = null }).Equals(topo with { Name = null }));
        if (Link() == null) Project(s, sk, new[] { (bodyKey, edge, topo) });
        return Link()?.CurveIds.Where(sk.Model.IsCurve).ToList() ?? new List<int>();
    }

    /// <summary>The boundary edges of a body face (no seams).</summary>
    public static List<(string BodyKey, int Edge, TopoRef Topo)> FaceEdges(CadSession s, string bodyKey, int face)
    {
        var body = s.State.Body(bodyKey);
        if (body == null) return new();
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        var list = new List<(string, int, TopoRef)>();
        // An edge bounds the face when the face is on either side of it (FaceA/FaceB are the two adjacent faces).
        for (int i = 0; i < mesh.Edges.Count; i++)
            if ((mesh.Edges[i].FaceA == face || mesh.Edges[i].FaceB == face) && !mesh.Edges[i].IsSeam)
                list.Add((bodyKey, i, TopoRef.Edge(mesh, i)));
        return list;
    }
}
