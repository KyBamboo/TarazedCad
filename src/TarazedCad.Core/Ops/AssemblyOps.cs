using System.Globalization;
using TarazedCad.Core.Assemble;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Ops;

// Assembly commands: components, joints and the exploded view. A joint ties component 1 (the part that moves) to
// component 2 (the part it attaches to); the assembly solver then places component 1 so the two joint origins
// coincide, and the joint's drive values (rotation, slide) move it along the allowed degrees of freedom. Grounded
// components never move. Explode steps are presentation only: they never change component placements.

/// <summary>Lookups shared by the assembly operators.</summary>
internal static class AssemblyOpUtil
{
    // An evaluation context for read-only queries (body names, component-to-world placements); RemoveFeature is just
    // a throwaway "current feature".
    public static EvalContext Context(OpContext ctx) =>
        new(ctx.Session.Kernel, ctx.Doc, ctx.Session.State, new RemoveFeature(), ctx.Session.Result?.Parameters ?? ParameterTable.Build(ctx.Doc), ctx.Session.Evaluator.Tessellation);

    public static ParameterTable Params(OpContext ctx) => ctx.Session.Result?.Parameters ?? ParameterTable.Build(ctx.Doc);

    /// <summary>Component by id or name; a body key or name gives the body's component.</summary>
    public static ComponentData? Component(OpContext ctx, string key)
    {
        var c = AssemblySolver.FindComponent(ctx.Doc, key);
        if (c != null) return c;
        var ec = Context(ctx);
        var b = ctx.Session.State.Body(key) ?? ctx.Session.State.Bodies.FirstOrDefault(x => string.Equals(ec.BodyName(x), key, StringComparison.OrdinalIgnoreCase));
        return b != null ? ctx.Doc.FindComponent(b.ComponentId) : null;
    }

    /// <summary>Components named in a list, or (empty list) the selected components and the components of selected bodies.</summary>
    public static List<ComponentData> Components(OpContext ctx, IReadOnlyList<string> keys)
    {
        var list = new List<ComponentData>();
        if (keys.Count > 0)
        {
            foreach (var k in keys)
            {
                var c = Component(ctx, k) ?? throw new ArgumentException($"No component '{k}'.");
                if (!list.Contains(c)) list.Add(c);
            }
            return list;
        }
        foreach (var it in ctx.Selection.Items)
        {
            ComponentData? c = it.Kind == SelKind.Component ? ctx.Doc.FindComponent(it.Key)
                : it.Kind is SelKind.Body or SelKind.Face or SelKind.Edge && ctx.Session.State.Body(it.Key) is { } b ? ctx.Doc.FindComponent(b.ComponentId) : null;
            if (c != null && c.ParentId != null && !list.Contains(c)) list.Add(c);
        }
        return list;
    }

    /// <summary>Joint feature by id or name.</summary>
    public static JointFeature? Joint(Document doc, string key) =>
        doc.FindFeature(key) as JointFeature ?? doc.Features.OfType<JointFeature>().FirstOrDefault(f => string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>"60%", "0.6" (fraction) or "60" (percent).</summary>
    public static double Fraction(string text)
    {
        var t = text.Trim();
        bool pct = t.EndsWith('%');
        if (pct) t = t[..^1].Trim();
        // A bare number above 1 is read as a percentage, so "1" means 100 % and "1.5" means 1.5 %.
        var v = double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (pct || v > 1) v /= 100;
        return Math.Clamp(v, 0, 1);
    }

    public static ExplodeData Explode(Document doc) => doc.Explode ??= new ExplodeData();
}

// ============================== components ==============================

[Operator("component.from_bodies", "New Component", Description = "Make a component from bodies (they stay where they are) so joints and explode steps move them as one part.", Icon = "component_new")]
public sealed class ComponentFromBodiesOp : Operator
{
    [Prop("Name")] public string Name { get; set; } = "";
    [Prop("Bodies", Description = "Body keys or names, or features whose bodies to take; empty = the selection.")] public List<string> Bodies { get; set; } = new();
    [Prop("Parent")] public string Parent { get; set; } = "root";

    public override OpStatus Execute(OpContext ctx)
    {
        var keys = Bodies.Count > 0 ? ResolveBodies(ctx) : ctx.Selection.OfKind(SelKind.Body, SelKind.Face, SelKind.Edge).Select(s => s.Key).Distinct().ToList();
        if (keys.Count == 0) return Fail(ctx, "Select the bodies for the new component.");
        var parent = AssemblySolver.FindComponent(ctx.Doc, Parent) ?? ctx.Doc.Root;
        var name = string.IsNullOrWhiteSpace(Name) ? ctx.Doc.NextName("Component") : Name.Trim();
        var c = new ComponentData { Id = IdGen.New("c"), Name = name, ParentId = parent.Id };
        // Placed like its parent so the bodies keep their coordinates.
        ctx.Doc.Components.Add(c);
        // Moving the bodies is itself a timeline feature, so it stays parametric: the bodies are re-assigned to the
        // component every time the timeline is evaluated.
        var f = new ComponentFromBodiesFeature { Bodies = keys, Component = c.Id, Name = name + " Component" };
        ctx.Doc.InsertFeature(f);
        ctx.Session.Recompute();
        if (f.Health == FeatureHealth.Error) ctx.Report(ReportLevel.Warning, $"{f.Name}: {f.HealthMessage}");
        ctx.Selection.Set(new SelItem(SelKind.Component, c.Id));
        return OpStatus.Finished;
    }

    private List<string> ResolveBodies(OpContext ctx)
    {
        var s = ctx.Session;
        var ec = AssemblyOpUtil.Context(ctx);
        var keys = new List<string>();
        foreach (var raw in Bodies)
        {
            var k = raw.Trim();
            if (s.State.HasBody(k)) { keys.Add(k); continue; }
            var byName = s.State.Bodies.FirstOrDefault(b => string.Equals(ec.BodyName(b), k, StringComparison.OrdinalIgnoreCase));
            if (byName != null) { keys.Add(byName.Key); continue; }
            var f = SetFeaturePropertyOp.FindByIdOrName(ctx.Doc, k);
            if (f != null)
            {
                // Every body the feature made or split (same key test as select.bodies).
                var derived = s.State.Bodies.Where(b => b.Key.Split('/').Any(seg => seg.StartsWith(f.Id + ".", StringComparison.Ordinal) || seg == f.Id)).Select(b => b.Key).ToList();
                if (derived.Count == 0) throw new ArgumentException($"{f.Name} has no bodies.");
                keys.AddRange(derived);
                continue;
            }
            throw new ArgumentException($"No body or feature '{k}'.");
        }
        return keys.Distinct().ToList();
    }

    public override string UndoLabel => $"New Component {Name}".TrimEnd();
}

[Operator("component.ground", "Ground", Description = "Fix a component in place (joints move the other components to it), or free it.", Icon = "ground")]
public sealed class GroundComponentOp : Operator
{
    [Prop("Component")] public string Component { get; set; } = "";
    [Prop("Grounded")] public bool Grounded { get; set; } = true;
    [Prop("Toggle")] public bool Toggle { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var comps = AssemblyOpUtil.Components(ctx, Component.Length > 0 ? new[] { Component } : Array.Empty<string>());
        if (comps.Count == 0) return Fail(ctx, "Select a component to ground.");
        foreach (var c in comps) c.Grounded = Toggle ? !c.Grounded : Grounded;
        // Grounding changes which side of each joint may move, so joints are re-solved; joints that fail after the
        // change are reported.
        ctx.Session.Recompute();
        var failed = ctx.Doc.Features.OfType<JointFeature>().Where(j => j.Health == FeatureHealth.Error).ToList();
        if (failed.Count > 0) ctx.Report(ReportLevel.Warning, string.Join(" ", failed.Select(j => j.HealthMessage)));
        return OpStatus.Finished;
    }

    public override string UndoLabel => Grounded ? "Ground" : "Unground";
}

// ============================== joints ==============================

[Operator("assembly.joint", "Joint", Description = "Joint two components. Origins: origin | x | y | z | face +Z | edge +Z -Y [start|end] | circle +Z | cylinder | point x y z, optionally after 'body <name>'.", Icon = "joint")]
public sealed class AssemblyJointOp : Operator
{
    [Prop("Name")] public string Name { get; set; } = "";
    [Prop("Type")] public JointType Type { get; set; } = JointType.Rigid;
    [Prop("Component 1", Description = "The part that moves.")] public string Component1 { get; set; } = "";
    [Prop("Origin 1")] public string Origin1 { get; set; } = "";
    [Prop("Component 2", Description = "The part it attaches to.")] public string Component2 { get; set; } = "";
    [Prop("Origin 2")] public string Origin2 { get; set; } = "";
    [Prop("Axis")] public MotionAxis Axis { get; set; } = MotionAxis.Z;
    [Prop("Angle", Description = "Alignment angle about the joint axis.")] public string Angle { get; set; } = "0 deg";
    [Prop("Offset", Description = "Alignment offset along the joint axis.")] public string Offset { get; set; } = "0 mm";
    [Prop("Flip")] public bool Flip { get; set; }
    [Prop("Rotation", Description = "Drive angle (revolute, cylindrical, planar).")] public string Rotation { get; set; } = "0 deg";
    [Prop("Slide", Description = "Drive distance (slider, cylindrical, planar).")] public string Slide { get; set; } = "0 mm";
    [Prop("Slide 2")] public string Slide2 { get; set; } = "0 mm";
    [Prop("Min", Description = "Lower limit of the primary drive value (empty = none).")] public string Min { get; set; } = "";
    [Prop("Max", Description = "Upper limit of the primary drive value (empty = none).")] public string Max { get; set; } = "";
    [Prop("As Built", Description = "Keep the components where they are (the origin only sets the motion axis).")] public bool AsBuilt { get; set; }

    public JointFeature? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var doc = ctx.Doc;
        var ec = AssemblyOpUtil.Context(ctx);
        // Start from the selection (picked faces/edges become the origins), then let each side named in the call
        // replace what the selection gave for that side.
        var f = new JointFeature { Type = Type, Axis = Axis, Flip = Flip, AsBuilt = AsBuilt };
        f.InitFromSelection(ctx.Selection, ctx.Session.State, doc);
        if (Origin1.Length > 0 || Component1.Length > 0) { f.Origin1 = null; f.Component1 = ""; }
        if (Origin2.Length > 0 || Component2.Length > 0) { f.Origin2 = null; f.Component2 = ""; }
        if (!Side(ctx, ec, Component1, Origin1, f, first: true, out var err)) return Fail(ctx, err!);
        if (!Side(ctx, ec, Component2, Origin2, f, first: false, out err)) return Fail(ctx, err!);
        if (f.MissingInput() is { } missing) return Fail(ctx, missing);
        f.Angle = Angle; f.Offset = Offset; f.Rotation = Rotation; f.Slide = Slide; f.Slide2 = Slide2;
        // Min/Max limit the joint's primary drive: the rotation of revolute and cylindrical joints, else the slide.
        if (Min.Length > 0 || Max.Length > 0)
        {
            bool rot = Type is JointType.Revolute or JointType.Cylindrical;
            if (rot) { f.RotationLimits = true; if (Min.Length > 0) f.RotationMin = Min; if (Max.Length > 0) f.RotationMax = Max; }
            else if (f.HasSlide) { f.SlideLimits = true; if (Min.Length > 0) f.SlideMin = Min; if (Max.Length > 0) f.SlideMax = Max; }
        }
        if (Name.Length > 0) f.Name = Name.Trim();
        // As-built: record where the parts are relative to each other now, so the joint holds them there.
        if (AsBuilt) f.BuiltRelative = AsBuiltJointOp.Relative(ctx, ec, f);
        doc.InsertFeature(f);
        ctx.Session.Recompute();
        Created = f;
        if (f.Health == FeatureHealth.Error) ctx.Report(ReportLevel.Warning, $"{f.Name}: {f.HealthMessage}");
        return OpStatus.Finished;
    }

    /// <summary>Fills one side of the joint from a component name and an origin spec (empty = keep what the selection gave).</summary>
    internal static bool Side(OpContext ctx, EvalContext ec, string component, string spec, JointFeature f, bool first, out string? error)
    {
        error = null;
        if (component.Length == 0 && spec.Length == 0) return true;
        var c = component.Length > 0 ? AssemblyOpUtil.Component(ctx, component) : null;
        if (component.Length > 0 && c == null) { error = $"No component '{component}'."; return false; }
        if (c == null) { error = $"Name component {(first ? 1 : 2)} for the origin '{spec}'."; return false; }
        try
        {
            var (r, snap) = JointGeometry.FromSpec(ec, c.Id, spec);
            // Geometry on a body implies its component; name it only for origin axes and points.
            var comp = r is { Kind: AxisRefKind.Face or AxisRefKind.Edge } ? "" : c.Id;
            if (first) { f.Origin1 = r; f.Snap1 = snap; f.Component1 = comp; }
            else { f.Origin2 = r; f.Snap2 = snap; f.Component2 = comp; }
        }
        catch (ArgumentException e) { error = $"{c.Name}: {e.Message}"; return false; }
        return true;
    }

    public override string UndoLabel => Name.Length > 0 ? $"Joint {Name}" : "Joint";
}

[Operator("assembly.as_built_joint", "As-built Joint", Description = "Joint two components where they are now (select two components or bodies of two components).", Icon = "joint_asbuilt")]
public sealed class AsBuiltJointOp : Operator
{
    [Prop("Name")] public string Name { get; set; } = "";
    [Prop("Type")] public JointType Type { get; set; } = JointType.Rigid;
    [Prop("Component 1", Description = "The part that moves with the joint.")] public string Component1 { get; set; } = "";
    [Prop("Component 2", Description = "The part it is attached to.")] public string Component2 { get; set; } = "";
    [Prop("Origin", Description = "Joint origin on component 2 (motion axis), e.g. 'edge +Z +Y'; empty = component 2's origin.")] public string Origin { get; set; } = "";
    [Prop("Axis")] public MotionAxis Axis { get; set; } = MotionAxis.Z;

    public JointFeature? Created { get; private set; }

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        var st = Execute(ctx);
        // Let the user pick the type, the origin and the motion axis right away.
        if (st == OpStatus.Finished && ctx.Ui != null && Created != null) ctx.Session.BeginFeatureEdit(Created, isNew: false);
        return st;
    }

    public override OpStatus Execute(OpContext ctx)
    {
        var ec = AssemblyOpUtil.Context(ctx);
        List<ComponentData> comps;
        if (Component1.Length > 0 && Component2.Length > 0)
        {
            var c1 = AssemblyOpUtil.Component(ctx, Component1); var c2 = AssemblyOpUtil.Component(ctx, Component2);
            if (c1 == null || c2 == null) return Fail(ctx, $"No component '{(c1 == null ? Component1 : Component2)}'.");
            comps = new List<ComponentData> { c1, c2 };
        }
        else comps = AssemblyOpUtil.Components(ctx, Array.Empty<string>());
        if (comps.Count < 2 || comps[0] == comps[1]) return Fail(ctx, "Select two components (or bodies of two components) for an as-built joint.");
        var f = new JointFeature { Type = Type, Axis = Axis, AsBuilt = true, Component1 = comps[0].Id, Component2 = comps[1].Id };
        if (Origin.Length > 0)
        {
            try { (f.Origin2, f.Snap2) = JointGeometry.FromSpec(ec, comps[1].Id, Origin); }
            catch (ArgumentException e) { return Fail(ctx, $"{comps[1].Name}: {e.Message}"); }
        }
        // No origin given: a selected face or edge sets the motion axis on whichever of the two components it
        // belongs to.
        else if (ctx.Selection.Items.FirstOrDefault(i => i.Kind is SelKind.Face or SelKind.Edge && i.Topo != null) is { } pick &&
                 ctx.Session.State.Body(pick.Key) is { } pb)
        {
            var r = pick.Kind == SelKind.Face ? AxisRef.OfFace(pick.Key, pick.Topo!.Value) : AxisRef.OfEdge(pick.Key, pick.Topo!.Value);
            if (pb.ComponentId == comps[1].Id) f.Origin2 = r; else if (pb.ComponentId == comps[0].Id) f.Origin1 = r;
        }
        if (Name.Length > 0) f.Name = Name.Trim();
        f.BuiltRelative = Relative(ctx, ec, f);
        ctx.Doc.InsertFeature(f);
        ctx.Session.Recompute();
        Created = f;
        if (f.Health == FeatureHealth.Error) ctx.Report(ReportLevel.Warning, $"{f.Name}: {f.HealthMessage}");
        return OpStatus.Finished;
    }

    /// <summary>Component 1's current placement in component 2's coordinates.</summary>
    internal static Mat4d Relative(OpContext ctx, EvalContext ec, JointFeature f)
    {
        // Each side's component: the body's component when the origin is on a face or edge, else the named one.
        // Relative = (2→world)⁻¹ · (1→world), i.e. maps component 1's coordinates into component 2's.
        string C(AxisRef? o, string comp) => o is { Kind: AxisRefKind.Face or AxisRefKind.Edge } && ctx.Session.State.Body(o.BodyKey!) is { } b ? b.ComponentId
            : AssemblySolver.FindComponent(ctx.Doc, comp)?.Id ?? comp;
        return ec.ComponentToWorld(C(f.Origin2, f.Component2)).Inverse() * ec.ComponentToWorld(C(f.Origin1, f.Component1));
    }

    public override string UndoLabel => "As-built Joint";
}

[Operator("assembly.drive_joint", "Drive Joint", Description = "Set a joint's drive value (angle or distance; clamped to its limits) and move the parts.", Icon = "joint_drive")]
public sealed class DriveJointOp : Operator
{
    [Prop("Joint")] public string Joint { get; set; } = "";
    [Prop("Value", Description = "Expression, e.g. \"90 deg\" or \"12 mm\".")] public string Value { get; set; } = "";
    [Prop("Degree of Freedom", Description = "Auto: the joint's main motion (rotation for revolute/cylindrical, slide for slider/planar) or the one the value's unit fits.")]
    public JointDof Dof { get; set; } = JointDof.Auto;

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        // From the toolbar: scrub the selected (or only) movable joint in the player bar; Set Pose drives it.
        if (Value.Length == 0 && ctx.Ui != null)
        {
            var movable = ctx.Doc.Features.OfType<JointFeature>().Where(f => f.Type != JointType.Rigid && f.Health != FeatureHealth.Error).ToList();
            var sel = ctx.Selection.OfKind(SelKind.Feature).Select(s => ctx.Doc.FindFeature(s.Key)).OfType<JointFeature>().FirstOrDefault(f => f.Type != JointType.Rigid);
            var j = sel ?? (movable.Count == 1 ? movable[0] : null);
            if (j == null) return Fail(ctx, movable.Count == 0 ? "There is no joint that can move." : "Select the joint to drive (browser or timeline).");
            ctx.Selection.Set(new SelItem(SelKind.Feature, j.Id));
            // Nothing changes yet (no undo step): the bar's Set Pose or a drag stores the value.
            ctx.Session.Call("view3d.motion", new Dictionary<string, object?> { ["source"] = j.Id });
            return OpStatus.Cancelled;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        var j = (Joint.Length > 0 ? AssemblyOpUtil.Joint(ctx.Doc, Joint) : null)
            ?? (Joint.Length == 0 ? ctx.Selection.OfKind(SelKind.Feature).Select(s => ctx.Doc.FindFeature(s.Key)).OfType<JointFeature>().FirstOrDefault() : null);
        if (j == null) return Fail(ctx, Joint.Length > 0 ? $"No joint '{Joint}'." : "Select a joint to drive.");
        if (j.Type == JointType.Rigid) return Fail(ctx, $"{j.Name} is rigid: it has nothing to drive.");
        var table = AssemblyOpUtil.Params(ctx);
        var dof = Dof;
        // Auto: pick the degree of freedom from the value's unit. An angle drives rotation and a length the slide
        // (when the joint has that motion); a bare number goes to the joint's main motion (rotation for revolute and
        // cylindrical joints, else slide).
        if (dof == JointDof.Auto)
        {
            bool isAngle = TryUnit(table, Value, UnitKind.Angle), isLength = TryUnit(table, Value, UnitKind.Length);
            dof = j.HasRotation && isAngle && (!isLength || j.Type is JointType.Revolute or JointType.Cylindrical) ? JointDof.Rotation
                : j.HasSlide && isLength ? JointDof.Slide
                : j.Type is JointType.Revolute or JointType.Cylindrical ? JointDof.Rotation : JointDof.Slide;
        }
        if (dof == JointDof.Rotation && !j.HasRotation || dof is JointDof.Slide && !j.HasSlide || dof == JointDof.Slide2 && j.Type != JointType.Planar)
            return Fail(ctx, $"A {j.Type.ToString().ToLowerInvariant()} joint has no {dof.ToString().ToLowerInvariant()}.");
        var unit = dof == JointDof.Rotation ? UnitKind.Angle : UnitKind.Length;
        double value;
        try { value = table.Evaluate(Value, unit); }
        catch (Expressions.ExpressionException e) { return Fail(ctx, $"{Value}: {e.Message}"); }
        // The text is stored (not the number), so a drive written with parameters stays parametric; WithText keeps
        // the drive's model parameter name. Any live (dragged, unsaved) drive value of this joint is dropped.
        switch (dof)
        {
            case JointDof.Rotation: j.Rotation = j.Rotation.WithText(Value); break;
            case JointDof.Slide: j.Slide = j.Slide.WithText(Value); break;
            default: j.Slide2 = j.Slide2.WithText(Value); break;
        }
        AssemblyPresentation.For(ctx.Session).LiveDrives.Remove(j.Id);
        AssemblyPresentation.For(ctx.Session).Touch();
        ctx.Session.Recompute();
        if (j.Health == FeatureHealth.Error) { ctx.Report(ReportLevel.Warning, $"{j.Name}: {j.HealthMessage}"); return OpStatus.Finished; }
        // The solver clamps drives to the joint limits; if the solved value differs from the request, say so.
        var solved = ctx.Session.State.Joints.FirstOrDefault(x => x.Id == j.Id);
        if (solved != null)
        {
            var shown = dof == JointDof.Rotation ? solved.Values.Rotation : dof == JointDof.Slide ? solved.Values.Slide : solved.Values.Slide2;
            if (Math.Abs(shown - value) > 1e-9)
                ctx.Report(ReportLevel.Info, $"{j.Name}: {Value} is outside the limits; held at {JointFeature.Format(shown, unit == UnitKind.Angle)}.");
        }
        return OpStatus.Finished;
    }

    private static bool TryUnit(ParameterTable t, string text, UnitKind kind)
    {
        try
        {
            var q = t.EvaluateQuantity(text);
            return kind == UnitKind.Angle ? q.Angle == 1 && q.Length == 0 : q.Length == 1 && q.Angle == 0;
        }
        catch (Expressions.ExpressionException) { return false; }
    }

    public override string UndoLabel => $"Drive {Joint}".TrimEnd();
}

// ============================== exploded view ==============================

[Operator("assembly.explode", "Explode", Description = "Set how far the exploded view is played: 0 (assembled) to 1 or 100% (every explode step done).", Icon = "explode")]
public sealed class ExplodeAmountOp : Operator
{
    [Prop("Amount", Description = "0–1 or a percentage, e.g. \"60%\".")] public string Amount { get; set; } = "100%";

    public override OpStatus Execute(OpContext ctx)
    {
        double v;
        try { v = AssemblyOpUtil.Fraction(Amount); }
        catch (FormatException) { return Fail(ctx, $"'{Amount}' is not an amount (0–1 or a percentage)."); }
        var data = AssemblyOpUtil.Explode(ctx.Doc);
        if (data.Steps.Count == 0) ctx.Report(ReportLevel.Warning, "There are no explode steps yet (assembly.explode_step or assembly.auto_explode).");
        data.Amount = v;
        // AssemblyPresentation holds view-only state outside the document (values shown instead of the stored ones,
        // e.g. while a slider is dragged); clearing the live amount makes the stored one show, and Touch bumps its
        // version so cached poses are rebuilt.
        var live = AssemblyPresentation.For(ctx.Session);
        live.LiveExplode = null; live.Touch();
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }

    public override string UndoLabel => "Explode";
}

[Operator("assembly.explode_step", "Explode Step", Description = "Add an explode step: move components along a direction (and optionally turn them about an axis through their centre).", Icon = "explode")]
public sealed class ExplodeStepOp : Operator
{
    [Prop("Components", Description = "Component names or ids; empty = the selection.")] public List<string> Components { get; set; } = new();
    [Prop("Direction", Description = "+X, -Y, +Z … or x;y;z.")] public string Direction { get; set; } = "+Z";
    [Prop("Distance")] public string Distance { get; set; } = "20 mm";
    [Prop("Rotation", Description = "Turn about Axis through each component's centre.")] public string Rotation { get; set; } = "0 deg";
    [Prop("Axis")] public string Axis { get; set; } = "+Z";
    [Prop("Name")] public string Name { get; set; } = "";
    [Prop("Show", Description = "Show the exploded view with every step done.")] public bool Show { get; set; }

    public ExplodeStep? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var comps = AssemblyOpUtil.Components(ctx, Components);
        if (comps.Count == 0) return Fail(ctx, "Select the components to explode.");
        if (comps.Any(c => c.ParentId == null)) return Fail(ctx, "The root component cannot be exploded; put the bodies in components first.");
        var table = AssemblyOpUtil.Params(ctx);
        double dist, rot;
        Vec3d dir, axis;
        try
        {
            dist = table.Evaluate(Distance, UnitKind.Length);
            rot = table.Evaluate(Rotation, UnitKind.Angle);
            dir = JointGeometry.Dir(Direction); axis = JointGeometry.Dir(Axis);
        }
        catch (Exception e) when (e is Expressions.ExpressionException or ArgumentException) { return Fail(ctx, e.Message); }
        var data = AssemblyOpUtil.Explode(ctx.Doc);
        var step = new ExplodeStep
        {
            Id = IdGen.New("x"), Name = Name.Length > 0 ? Name.Trim() : $"Step {data.NextStep}", Components = comps.Select(c => c.Id).ToList(),
            Direction = dir, Distance = dist, Angle = rot, Axis = axis,
        };
        data.NextStep++;
        data.Steps.Add(step);
        if (Show) data.Amount = 1;
        AssemblyPresentation.For(ctx.Session).Touch();
        Created = step;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }

    public override string UndoLabel => "Explode Step";
}

[Operator("assembly.auto_explode", "Auto Explode", Description = "Explode components away from the assembly along its dominant axis in disassembly order, without overlaps.", Icon = "auto_explode")]
public sealed class AutoExplodeOp : Operator
{
    [Prop("Levels", Description = "One: the top-level components. All: every component with bodies.")] public ExplodeLevels Levels { get; set; } = ExplodeLevels.One;
    [Prop("Components", Description = "Only these components (empty = all at the chosen levels).")] public List<string> Components { get; set; } = new();
    [Prop("Spacing", Description = "Gap between parts; 0 = automatic.")] public string Spacing { get; set; } = "0 mm";
    [Prop("Replace", Description = "Replace the existing explode steps (else append).")] public bool Replace { get; set; } = true;
    [Prop("Show", Description = "Show the result fully exploded.")] public bool Show { get; set; } = true;

    public override OpStatus Execute(OpContext ctx)
    {
        double spacing;
        try { spacing = AssemblyOpUtil.Params(ctx).Evaluate(Spacing, UnitKind.Length); }
        catch (Expressions.ExpressionException e) { return Fail(ctx, e.Message); }
        HashSet<string>? only = null;
        if (Components.Count > 0) only = AssemblyOpUtil.Components(ctx, Components).Select(c => c.Id).ToHashSet();
        var steps = AutoExplode.Compute(ctx.Session, Levels, only, spacing);
        if (steps.Count == 0) return Fail(ctx, "Nothing to explode: put the parts in components first (New Component).");
        var data = AssemblyOpUtil.Explode(ctx.Doc);
        if (Replace) data.Steps.Clear();
        data.Steps.AddRange(steps);
        if (Show) data.Amount = 1;
        AssemblyPresentation.For(ctx.Session).ClearLive();
        ctx.Report(ReportLevel.Info, $"Auto explode: {steps.Count} step(s) along {(Math.Abs(steps[0].Direction.Z) > 0.5 ? "Z" : Math.Abs(steps[0].Direction.Y) > 0.5 ? "Y" : "X")}.");
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }

    public override string UndoLabel => "Auto Explode";
}

[Operator("assembly.explode_reset", "Reset Explode", Description = "Show the assembly collapsed again (the steps are kept unless Clear is set).", Icon = "explode_reset")]
public sealed class ExplodeResetOp : Operator
{
    [Prop("Clear", Description = "Also delete every explode step.")] public bool Clear { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        if (Clear) ctx.Doc.Explode = null;
        else if (ctx.Doc.Explode != null) ctx.Doc.Explode.Amount = 0;
        AssemblyPresentation.For(ctx.Session).ClearLive();
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }

    public override string UndoLabel => Clear ? "Clear Explode" : "Reset Explode";
}

[Operator("assembly.explode_remove_step", "Remove Explode Step", Icon = "delete")]
public sealed class ExplodeRemoveStepOp : Operator
{
    [Prop("Step", Description = "Step id, name or number (1 = first).")] public string Step { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var steps = ctx.Doc.Explode?.Steps;
        if (steps == null || steps.Count == 0) return Fail(ctx, "There are no explode steps.");
        // Id or name first; only then a 1-based step number, so a step named "2" is found by name.
        var i = steps.FindIndex(s => s.Id == Step || string.Equals(s.Name, Step, StringComparison.OrdinalIgnoreCase));
        if (i < 0 && int.TryParse(Step, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= steps.Count) i = n - 1;
        if (i < 0) return Fail(ctx, $"No explode step '{Step}'.");
        steps.RemoveAt(i);
        AssemblyPresentation.For(ctx.Session).Touch();
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}

[Operator("assembly.trail_lines", "Trail Lines", Description = "Show trail lines in the viewport and/or in renders.", Icon = "trail")]
public sealed class TrailLinesOp : Operator
{
    [Prop("Show", Description = "Dashed trail lines in the viewport.")] public bool Show { get; set; } = true;
    [Prop("Render", Description = "Thin dark dashes in path-traced renders.")] public bool Render { get; set; }
    [Prop("Thickness", Subtype = PropSubtype.Distance, Min = 0, Max = 20, Description = "Rendered thickness; 0 = keep.")] public double Thickness { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var data = AssemblyOpUtil.Explode(ctx.Doc);
        data.ShowTrails = Show; data.RenderTrails = Render;
        if (Thickness > 0) data.TrailDiameter = Thickness;
        AssemblyPresentation.For(ctx.Session).Touch();
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}
