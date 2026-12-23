using System.Globalization;
using TarazedCad.Core.Assemble;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Features;

/// <summary>
/// Fusion's Joint: connects two components through joint origins snapped to their geometry. Component 1 moves so its
/// origin meets origin 2 (faces mate face to face; edges and axes line up), turned by the alignment angle, pushed by the
/// offset and flipped on request; the joint type leaves the motion it allows, set by the drive values (rotation, slide)
/// within optional limits. Joints are solved together from the grounded components outwards (see
/// <see cref="AssemblySolver"/>); a joint that closes a loop fails with a message instead of moving anything.
/// <para>An as-built joint keeps the components where they are: their relative placement is frozen when it is created
/// and the joint origin only defines the motion axis.</para>
/// </summary>
[Feature("joint", "Joint", Category = "Assemble", Icon = "joint", Order = 10,
    Description = "Connect two components through joint origins on their geometry: component 1 moves to component 2, keeping the motion the joint type allows.")]
public sealed class JointFeature : Feature
{
    [Prop("Type", Order = -60)] public JointType Type { get; set; } = JointType.Rigid;
    [Prop("Origin 1", Subtype = PropSubtype.AxisSelection, Order = -50,
        Description = "Joint origin on the part that moves: a planar face (centre), a round face (axis), a circular edge (centre), a straight edge (midpoint) or an origin axis.")]
    public AxisRef? Origin1 { get; set; }
    [Prop("Snap 1", Order = -49, Description = "Where on a straight edge or round face origin 1 sits.")] public JointSnap Snap1 { get; set; }
    [Prop("Component 1", Order = -48, Description = "Component that moves (taken from the picked geometry; name it for origin axes).")] public string Component1 { get; set; } = "";
    [Prop("Origin 2", Subtype = PropSubtype.AxisSelection, Order = -40, Description = "Joint origin on the part it attaches to.")] public AxisRef? Origin2 { get; set; }
    [Prop("Snap 2", Order = -39)] public JointSnap Snap2 { get; set; }
    [Prop("Component 2", Order = -38, Description = "Component it attaches to (taken from the picked geometry; name it for origin axes).")] public string Component2 { get; set; } = "";

    [Prop("Motion Axis", Order = -30, ShowIf = "Type!=Rigid", Description = "Axis of the joint origin used for the rotation, the slide or the plane normal.")]
    public MotionAxis Axis { get; set; } = MotionAxis.Z;
    [Prop("Rotation", Subtype = PropSubtype.Angle, Order = -29, ShowIf = "Type=Revolute|Cylindrical|Planar", Description = "Drive value: angle of the joint.")]
    public Expr Rotation { get; set; } = "0 deg";
    [Prop("Slide", Subtype = PropSubtype.Distance, Order = -28, ShowIf = "Type=Slider|Cylindrical|Planar", Description = "Drive value: travel of the joint.")]
    public Expr Slide { get; set; } = "0 mm";
    [Prop("Slide 2", Subtype = PropSubtype.Distance, Order = -27, ShowIf = "Type=Planar", Description = "Second in-plane travel of a planar joint.")]
    public Expr Slide2 { get; set; } = "0 mm";
    [Prop("Rotation Limits", Order = -20, ShowIf = "Type=Revolute|Cylindrical|Planar")] public bool RotationLimits { get; set; }
    [Prop("Minimum Angle", Subtype = PropSubtype.Angle, Order = -19, ShowIf = "RotationLimits & Type=Revolute|Cylindrical|Planar")] public Expr RotationMin { get; set; } = "0 deg";
    [Prop("Maximum Angle", Subtype = PropSubtype.Angle, Order = -18, ShowIf = "RotationLimits & Type=Revolute|Cylindrical|Planar")] public Expr RotationMax { get; set; } = "90 deg";
    [Prop("Slide Limits", Order = -17, ShowIf = "Type=Slider|Cylindrical|Planar")] public bool SlideLimits { get; set; }
    [Prop("Minimum Distance", Subtype = PropSubtype.Distance, Order = -16, ShowIf = "SlideLimits & Type=Slider|Cylindrical|Planar")] public Expr SlideMin { get; set; } = "0 mm";
    [Prop("Maximum Distance", Subtype = PropSubtype.Distance, Order = -15, ShowIf = "SlideLimits & Type=Slider|Cylindrical|Planar")] public Expr SlideMax { get; set; } = "50 mm";

    [Prop("Angle", Subtype = PropSubtype.Angle, Order = -10, ShowIf = "!AsBuilt", Description = "Alignment: turns component 1 about the joint axis.")] public Expr Angle { get; set; } = "0 deg";
    [Prop("Offset", Subtype = PropSubtype.Distance, Order = -9, ShowIf = "!AsBuilt", Description = "Alignment: gap along the joint axis.")] public Expr Offset { get; set; } = "0 mm";
    [Prop("Flip", Order = -8, ShowIf = "!AsBuilt", Description = "Reverse component 1 on the joint axis (faces normally mate face to face; edges and axes line up).")] public bool Flip { get; set; }
    [Prop("As-built", Order = -7, ReadOnly = true, ShowIf = "AsBuilt", Description = "The components stay where they were when the joint was made; the origin only sets the motion axis.")]
    public bool AsBuilt { get; set; }
    /// <summary>As-built: component 1's placement in component 2's coordinates when the joint was made (null = take it now).</summary>
    public Mat4d? BuiltRelative { get; set; }

    public bool HasRotation => Type is JointType.Revolute or JointType.Cylindrical or JointType.Planar;
    public bool HasSlide => Type is JointType.Slider or JointType.Cylindrical or JointType.Planar;

    public override string? MissingInput()
    {
        if (Origin1 == null && string.IsNullOrWhiteSpace(Component1)) return "Pick the joint origin on component 1 (the part that moves).";
        if (Origin2 == null && string.IsNullOrWhiteSpace(Component2)) return "Pick the joint origin on component 2 (the part it attaches to).";
        return null;
    }

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        var picks = selection.Items.Where(i => i.Kind is SelKind.Face or SelKind.Edge && i.Topo != null).ToList();
        if (picks.Count > 0) Origin1 = ToAxis(picks[0]);
        if (picks.Count > 1) Origin2 = ToAxis(picks[1]);
        var comps = selection.OfKind(SelKind.Component).ToList();
        if (comps.Count > 0 && picks.Count == 0) Component1 = comps[0].Key;
        if (comps.Count > 1 && picks.Count < 2) Component2 = comps[1].Key;
        return picks.Count > 0 || comps.Count > 0;
    }

    private static AxisRef ToAxis(SelItem s) => s.Kind == SelKind.Face ? AxisRef.OfFace(s.Key, s.Topo!.Value) : AxisRef.OfEdge(s.Key, s.Topo!.Value);

    public override string Summary()
    {
        var what = AsBuilt ? $"As-built {Type.ToString().ToLowerInvariant()} joint" : $"{Type} joint";
        var value = Type switch
        {
            JointType.Revolute => $" at {Rotation.Text}",
            JointType.Slider => $" at {Slide.Text}",
            JointType.Cylindrical => $" at {Rotation.Text}, {Slide.Text}",
            JointType.Planar => $" at {Slide.Text}, {Slide2.Text}, {Rotation.Text}",
            _ => "",
        };
        return what + value;
    }

    /// <summary>Resolves the joint at this point of the timeline (origins on the current geometry, drive values, limits).</summary>
    public SolvedJoint Resolve(EvalContext ctx)
    {
        var o1 = JointGeometry.Resolve(ctx, Origin1, Snap1, Component1, "Origin 1");
        var o2 = JointGeometry.Resolve(ctx, Origin2, Snap2, Component2, "Origin 2");
        if (o1.ComponentId == o2.ComponentId)
            throw new FeatureException($"Both joint origins are on {ctx.Doc.FindComponent(o1.ComponentId)?.Name ?? o1.ComponentId}: pick geometry of two different components (bodies must be in components — use New Component from Bodies).");
        double? rmin = null, rmax = null, smin = null, smax = null;
        if (HasRotation && RotationLimits)
        {
            rmin = ctx.Angle(RotationMin, "Minimum angle"); rmax = ctx.Angle(RotationMax, "Maximum angle");
            if (rmin > rmax) throw new FeatureException("The minimum angle is larger than the maximum angle.");
        }
        if (HasSlide && SlideLimits)
        {
            smin = ctx.Length(SlideMin, "Minimum distance"); smax = ctx.Length(SlideMax, "Maximum distance");
            if (smin > smax) throw new FeatureException("The minimum distance is larger than the maximum distance.");
        }
        // Drive values in base units (radians, mm); motions the type does not have are 0.
        var raw = new JointValues(HasRotation ? ctx.Angle(Rotation, "Rotation") : 0, HasSlide ? ctx.Length(Slide, "Slide") : 0,
            Type == JointType.Planar ? ctx.Length(Slide2, "Slide 2") : 0);
        // Joint origin frames, each in its own component's local coordinates: the solver places the components so that
        // frame 1 sits on frame 2 (after offset, motion, angle and mate flip).
        Mat4d f1 = o1.Frame, f2 = o2.Frame;
        double offset = 0, angle = 0;
        bool mate = false;
        if (AsBuilt)
        {
            // Component 1 in component 2's coordinates, frozen at creation (or as placed right now).
            var rel = BuiltRelative ?? ctx.ComponentToWorld(o2.ComponentId).Inverse() * ctx.ComponentToWorld(o1.ComponentId);
            // Only one picked origin defines the joint; the other frame is derived from it through the frozen relative
            // placement, so the two frames coincide exactly when the components are as built.
            if (Origin2 != null || Origin1 == null) f1 = rel.Inverse() * f2;
            else f2 = rel * f1;
        }
        else
        {
            offset = ctx.Length(Offset, "Offset");
            angle = ctx.Angle(Angle, "Angle");
            // Two face origins mate face to face (Z axes opposed); edges and axes line up (Z axes together). Flip swaps
            // between the two.
            mate = (o1.Normal && o2.Normal) ^ Flip;
        }
        var j = new SolvedJoint
        {
            Id = Id, Name = Name, Type = Type, Component1 = o1.ComponentId, Component2 = o2.ComponentId, Frame1 = f1, Frame2 = f2,
            Offset = offset, Angle = angle, Mate = mate, Axis = Axis, RotationMin = rmin, RotationMax = rmax, SlideMin = smin, SlideMax = smax,
            AsBuilt = AsBuilt, Values = raw,
        };
        return j with { Values = j.Clamp(raw) };
    }

    public override void Evaluate(EvalContext ctx)
    {
        // Every joint so far is solved again together with this one (joints interact through shared components), and
        // the placements in the state are replaced by the new solution; a failure leaves the previous ones untouched.
        var joint = Resolve(ctx);
        var all = ctx.State.Joints.Where(x => x.Id != Id).Append(joint).ToList();
        var solution = AssemblySolver.Solve(ctx.Doc, all);
        if (solution.Errors.Count > 0)
            throw new FeatureException(solution.Errors.TryGetValue(Id, out var mine) ? mine : solution.Errors.Values.First());
        ctx.State.Joints.Clear();
        ctx.State.Joints.AddRange(all);
        ctx.State.Placements.Clear();
        foreach (var (k, v) in solution.Placements) ctx.State.Placements[k] = v;
    }

    /// <summary>Expression text for a drive value in display units.</summary>
    public static string Format(double value, bool angle) => angle
        ? MathX.Deg(value).ToString("0.###", CultureInfo.InvariantCulture) + " deg"
        : value.ToString("0.###", CultureInfo.InvariantCulture) + " mm";
}

/// <summary>
/// Fusion's "Create Components from Bodies": moves bodies into a component at this point of the timeline, keeping them
/// where they are. Joints and explode steps then move them as one part.
/// </summary>
[Feature("component_from_bodies", "Component from Bodies", Category = "Assemble", Icon = "component", Order = 1, Hidden = true,
    Description = "Move bodies into a component (they stay in place) so joints and explode steps move them together.")]
public sealed class ComponentFromBodiesFeature : Feature
{
    [Prop("Bodies", Subtype = PropSubtype.BodySelection)] public List<string> Bodies { get; set; } = new();
    [Prop("Component", ReadOnly = true)] public string Component { get; set; } = "";

    public override string? MissingInput() => Bodies.Count == 0 ? "Select the bodies for the component." : null;

    public override IEnumerable<string> OwnedComponents() => Component.Length > 0 ? new[] { Component } : Array.Empty<string>();

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Bodies = selection.OfKind(SelKind.Body, SelKind.Face, SelKind.Edge).Select(s => s.Key).Distinct().ToList();
        return Bodies.Count > 0;
    }

    public override string Summary() => $"{Bodies.Count} bod{(Bodies.Count == 1 ? "y" : "ies")} into a component";

    public override void Evaluate(EvalContext ctx)
    {
        var target = ctx.Doc.FindComponent(Component) ?? throw new FeatureException($"The component '{Component}' no longer exists.");
        // Body coordinates relative to the component as it was made (placed like its parent): moving the component later
        // (Move Component, joints) carries the bodies along.
        var toLocal = (target.ParentId != null ? ctx.ComponentToWorld(target.ParentId) : Mat4d.Identity).Inverse();
        foreach (var key in Bodies)
        {
            var b = ctx.Body(key);
            if (b.ComponentId == target.Id) continue;
            // Old component coordinates → world → new component coordinates. The key stays, so later features and the
            // body's settings still find it. An animated mesh's pose source only fits its old coordinates, so it is
            // dropped when the body actually moves.
            var m = toLocal * ctx.ComponentToWorld(b.ComponentId);
            bool same = m.ApproxEquals(Mat4d.Identity, 1e-12);
            var shape = b.Shape == null || same ? b.Shape : ctx.Kernel.Transform(b.Shape, m);
            var display = b.Shape == null ? (same ? b.CachedMesh : b.CachedMesh?.Transformed(m)) : null;
            var moved = new EvalBody(b.Key, shape, target.Id, b.CreatedBy, b.Order, display)
            {
                SourceColor = b.SourceColor, SourceName = b.SourceName, SourceMaterial = b.SourceMaterial,
                SourceMesh = same ? b.SourceMesh : b.SourceMesh?.Transformed(m),
                PoseSource = same ? b.PoseSource : null, PosePart = same ? b.PosePart : -1,
                SourceFaceColors = same ? b.SourceFaceColors : b.SourceFaceColorsMoved(m),
                FacePaint = same ? b.FacePaint : b.FacePaintMoved(m), Placed = same ? b.Placed : m * b.Placed,
            };
            // Moved as a whole into its new component's coordinates: its faces and edges keep their names (TopoNames).
            moved.NameOrigin = new NameOrigin(b, Id, null, m);
            ctx.State.ReplaceBody(moved);
        }
    }
}
