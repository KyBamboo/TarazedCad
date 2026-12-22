using System.Text.Json.Serialization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Util;

namespace TarazedCad.Core.Features;

/// <summary>Link from projected sketch geometry to the body edge it came from (Fusion "Project").</summary>
public sealed class ProjectionLink
{
    public BodyTopoRef Source { get; set; } = new("", default);
    /// <summary>
    /// Which of the body's edges it was, by its place among them (v193; see <see cref="TopoNote"/>): found by this
    /// while the note fits the body, by <see cref="Source"/>'s point otherwise. Null in designs saved before.
    /// </summary>
    public TopoNote? Note { get; set; }
    public List<int> CurveIds { get; set; } = new();
}

/// <summary>
/// A 2D sketch on a plane. Dimensions become model parameters (d1, d2, ...) and can reference user
/// parameters. Evaluation solves a copy of the sketch with current parameter values and finds its
/// closed profiles.
/// </summary>
[Feature("sketch", "Sketch", Category = "Sketch", Icon = "sketch", Order = 0, Description = "Create a 2D sketch on a plane or planar face.")]
public sealed class SketchFeature : Feature
{
    // Expr objects for the dimensions and text heights (keyed by constraint / text id), kept so ExtraExpressions hands
    // out the same instances while the text is unchanged: ParameterTable writes the evaluated values onto them and
    // DimensionValue reads them back during the solve.
    private readonly Dictionary<int, Expr> _dimExprs = new();
    private readonly Dictionary<int, Expr> _textExprs = new();

    [Prop("Plane", Subtype = PropSubtype.PlaneSelection, Description = "Origin plane, construction plane or planar face.")]
    public PlaneRef Plane { get; set; } = PlaneRef.XY;

    /// <summary>
    /// The sketch as last edited (curves, points, constraints, texts in sketch coordinates, mm). Never solved in place:
    /// evaluation solves a clone with the current parameter values.
    /// </summary>
    public SketchModel Model { get; set; } = new();

    /// <summary>Constraint id → model parameter name for each dimension.</summary>
    public Dictionary<int, string> DimensionParams { get; set; } = new();

    public List<ProjectionLink> Projections { get; set; } = new();

    [Prop("Show Profiles")] public bool ShowProfiles { get; set; } = true;
    [Prop("Show Constraints", Description = "Constraint symbols on the canvas; when off only the selected geometry's constraints show.")]
    public bool ShowConstraints { get; set; } = true;

    public override void OnInserted(Document doc) => AssignDimensionParams(doc);

    /// <summary>Gives every dimension constraint a model parameter name (call after adding dimensions).</summary>
    public void AssignDimensionParams(Document doc)
    {
        foreach (var c in Model.Constraints)
            if (c.IsDimension && !DimensionParams.ContainsKey(c.Id))
                DimensionParams[c.Id] = doc.NextModelParamName();
        // Text heights are model parameters too (keyed by the text id; ids share the sketch id space).
        foreach (var t in Model.Texts)
            if (!DimensionParams.ContainsKey(t.Id))
                DimensionParams[t.Id] = doc.NextModelParamName();
        foreach (var id in DimensionParams.Keys.ToList())
            if (!Model.Exists(id)) DimensionParams.Remove(id);
    }

    public static UnitKind DimensionKind(SkConstraint c) => c.Type == SkConstraintType.Angle ? UnitKind.Angle : UnitKind.Length;

    protected override IEnumerable<(string Label, Expr Expr, UnitKind Kind)> ExtraExpressions()
    {
        // Only driving dimensions are parameters (driven/reference dimensions just display a measured value). A
        // dimension without expression text uses its stored value written out with its unit.
        foreach (var c in Model.Constraints)
        {
            if (!c.IsDimension || !c.Driving) continue;
            var text = string.IsNullOrWhiteSpace(c.Expression) ? FormatValue(c) : c.Expression!;
            DimensionParams.TryGetValue(c.Id, out var pname);
            if (!_dimExprs.TryGetValue(c.Id, out var e) || e.Text != text.Trim() || e.ParamName != pname)
                _dimExprs[c.Id] = e = new Expr(text, pname);
            yield return ($"{c.Type} dimension", e, DimensionKind(c));
        }
        foreach (var t in Model.Texts)
        {
            var text = TextHeightText(t);
            DimensionParams.TryGetValue(t.Id, out var pname);
            if (!_textExprs.TryGetValue(t.Id, out var e) || e.Text != text.Trim() || e.ParamName != pname)
                _textExprs[t.Id] = e = new Expr(text, pname);
            yield return ("Text height", e, UnitKind.Length);
        }
    }

    private static string TextHeightText(SkText t) => string.IsNullOrWhiteSpace(t.HeightExpression)
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{t.Height:G10} mm") : t.HeightExpression!;

    /// <summary>Evaluated height (mm) of a sketch text using the last parameter evaluation.</summary>
    public double TextHeightValue(SkText t)
    {
        if (_textExprs.TryGetValue(t.Id, out var e) && !double.IsNaN(e.Value) && e.Text == TextHeightText(t).Trim())
        {
            if (e.Error != null) throw new ExpressionException(e.Error);
            return e.Value;
        }
        return ExpressionEvaluator.EvaluateConstant(TextHeightText(t), UnitKind.Length);
    }

    /// <summary>
    /// Applies parametric text heights to <paramref name="model"/> (this sketch's model or a clone of it) and refits
    /// auto-sized text frames. Returns problems to report (bad height expressions).
    /// </summary>
    public List<string> UpdateTexts(SketchModel model)
    {
        var problems = new List<string>();
        foreach (var t in model.Texts)
        {
            try
            {
                var h = TextHeightValue(t);
                if (h > 0 && !double.IsInfinity(h)) t.Height = h;
                else problems.Add($"Text \"{t.Text}\": the height must be positive.");
            }
            catch (ExpressionException ex) { problems.Add($"Text \"{t.Text}\" height: {ex.Message}"); }
        }
        model.FitTextFrames();
        return problems;
    }

    private static string FormatValue(SkConstraint c) => c.Type == SkConstraintType.Angle
        ? $"{MathX.Deg(c.Value):G10} deg" : $"{c.Value:G10} mm";

    /// <summary>Evaluated value of a dimension (base units) using the last parameter evaluation.</summary>
    /// <remarks>
    /// Passed to the solver as the target value of each dimension; falls back to evaluating the text on its own (no
    /// parameter references) when the table has not run yet.
    /// </remarks>
    public double DimensionValue(SkConstraint c)
    {
        if (_dimExprs.TryGetValue(c.Id, out var e) && !double.IsNaN(e.Value))
        {
            if (e.Error != null) throw new ExpressionException(e.Error);
            return e.Value;
        }
        var text = string.IsNullOrWhiteSpace(c.Expression) ? FormatValue(c) : c.Expression!;
        return ExpressionEvaluator.EvaluateConstant(text, DimensionKind(c));
    }

    public override void Evaluate(EvalContext ctx)
    {
        // Order matters: text sizes and projected geometry are updated first, so the constraint solve (which moves the
        // free geometry to satisfy the dimensions) sees their new positions; regions are found on the solved result.
        var frame = ctx.ResolvePlane(Plane);
        var model = Model.Clone();
        foreach (var problem in UpdateTexts(model)) ctx.Warning(problem);
        UpdateProjections(ctx, model, frame);
        var solve = model.Solve(DimensionValue);
        if (solve.Status is SolveStatus.OverConstrained or SolveStatus.Inconsistent)
            ctx.Warning($"Sketch is over-constrained ({solve.ConflictingConstraints.Count} conflicting constraint(s)).");
        else if (solve.Status == SolveStatus.Failed)
            ctx.Warning("Sketch solve did not converge.");
        var regions = model.FindRegions();
        foreach (var t in model.Texts)
            if (model.TextGeometryOf(t).Note is { } note) ctx.Warning($"Text \"{t.Text}\": {note}");
        ctx.State.Sketches[Id] = new SketchEval { Frame = frame, Model = model, Regions = regions, Solve = solve, Visible = !ctx.Doc.HiddenItems.Contains(Id) };
    }

    /// <summary>Re-projects linked body edges so projected geometry follows upstream changes.</summary>
    private void UpdateProjections(EvalContext ctx, SketchModel model, Frame3d frame)
    {
        foreach (var link in Projections)
        {
            try
            {
                var (body, mesh, idx) = ctx.ResolveTopo(link.Source.BodyKey, link.Source.Topo, link.Note);
                var world = ctx.ComponentToWorld(body.ComponentId);
                var curves = ProjectEdge(mesh.Edges[idx], world, frame);
                // Update in place only when the edge still projects to the same number and kinds of curves; otherwise
                // the old projection stays as it was. Points are moved directly (projected points are fixed for the
                // solver).
                if (curves.Count != link.CurveIds.Count) continue;
                for (int i = 0; i < curves.Count; i++)
                {
                    var id = link.CurveIds[i];
                    if (!model.Exists(id)) continue;
                    var sc = model.Curve(id);
                    switch (curves[i])
                    {
                        case LineSeg2d l when sc.Type == SkCurveType.Line:
                            Move(model, sc.PointIds[0], l.A); Move(model, sc.PointIds[1], l.B); break;
                        case CircleSeg2d c when sc.Type == SkCurveType.Circle:
                            Move(model, sc.PointIds[0], c.Center); sc.Radius = c.Radius; break;
                        case ArcSeg2d a when sc.Type == SkCurveType.Arc:
                            {
                                // The sketch arc runs from PointIds[1] to PointIds[2] in its own sense (Ccw); a projected
                                // clockwise arc was stored counter-clockwise with its ends swapped (AddReferenceCurves).
                                // The ends are matched to that sense, whichever way the edge runs now; writing them the
                                // other way round would turn the arc into the rest of its circle.
                                var (from, to) = (a.Sweep > 0) == sc.Ccw ? (a.Start, a.End) : (a.End, a.Start);
                                Move(model, sc.PointIds[0], a.Center); Move(model, sc.PointIds[1], from); Move(model, sc.PointIds[2], to);
                                break;
                            }
                    }
                }
            }
            catch (FeatureException) { ctx.Warning("A projected edge is no longer available."); }
        }
    }

    private static void Move(SketchModel m, int pointId, Vec2d p) { var pt = m.Point(pointId); pt.X = p.X; pt.Y = p.Y; }

    /// <summary>Projects a body edge (world transform applied) onto a sketch plane as 2D curves.</summary>
    public static List<Curve2d> ProjectEdge(MeshEdge e, Mat4d world, Frame3d frame)
    {
        // Orthographic projection along the sketch normal: the edge's display points, component → world → sketch (u,
        // v).
        var result = new List<Curve2d>();
        var pts = e.Points.Select(p => frame.ToLocal(world.TransformPoint(p))).ToList();
        if (pts.Count < 2) return result;
        if (e.Kind == CurveKind.Line || pts.Count == 2) { result.Add(new LineSeg2d(pts[0], pts[^1])); return result; }
        if (e.Kind == CurveKind.Circle)
        {
            // A circle stays a circle (or arc) only when its axis is parallel to the sketch normal; a tilted circle
            // projects to an ellipse and falls through to the spline fit below.
            var axis = world.TransformVector(e.Direction).Normalized();
            if (Math.Abs(Math.Abs(Vec3d.Dot(axis, frame.ZDir)) - 1) < 1e-6)
            {
                var c = frame.ToLocal(world.TransformPoint(e.Origin));
                var closed = pts[0].ApproxEquals(pts[^1], 1e-6);
                if (closed) result.Add(new CircleSeg2d(c, Vec2d.Distance(c, pts[0])));
                else if (ArcSeg2d.FromThreePoints(pts[0], pts[pts.Count / 2], pts[^1]) is { } arc) result.Add(arc);
                return result;
            }
        }
        // General curve: fit an interpolating spline through the projected samples.
        // About a dozen evenly spaced samples plus both exact end points, so the spline still meets its neighbours.
        var fit = new List<Vec2d> { pts[0] };
        var step = Math.Max(1, pts.Count / 12);
        for (int i = step; i < pts.Count - 1; i += step) fit.Add(pts[i]);
        fit.Add(pts[^1]);
        result.Add(SplineSeg2d.Interpolate(fit));
        return result;
    }

    public override string Summary() => $"Sketch on {Plane}, {Model.Curves.Count} curve(s), {Model.Constraints.Count} constraint(s)";
}

public enum OffsetPlaneMode
{
    Offset,
    AtAngle,
    Midplane,
    /// <summary>Tangent to a tube (cylindrical face or circular edge), turned an angle round it.</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "Tangent to Tube")] TangentToFace,
    /// <summary>Across a tube or axis (its cross-section), tilted by an angle: miter cuts.</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "Across Tube")] AcrossAxis,
}

/// <summary>
/// Construction plane: offset from a plane, at an angle about an axis, midway between two planes, tangent to a tube at an
/// angle round it, or across a tube (its cross-section) tilted by an angle.
/// </summary>
[Feature("construction_plane", "Construction Plane", Category = "Construct", Icon = "plane", Order = 10, Description = "Offset plane, plane at angle, midplane, tangent to a tube or across a tube.")]
public sealed class ConstructionPlaneFeature : Feature
{
    [Prop("Type")] public OffsetPlaneMode Mode { get; set; } = OffsetPlaneMode.Offset;
    [Prop("Plane", Subtype = PropSubtype.PlaneSelection, ShowIf = "Mode=Offset|Midplane")] public PlaneRef Reference { get; set; } = PlaneRef.XY;
    [Prop("Second Plane", Subtype = PropSubtype.PlaneSelection, ShowIf = "Mode=Midplane")] public PlaneRef Reference2 { get; set; } = PlaneRef.XY;
    [Prop("Distance", Subtype = PropSubtype.Distance, ShowIf = "Mode=Offset")] public Expr Distance { get; set; } = "10 mm";
    [Prop("Axis", Subtype = PropSubtype.AxisSelection, ShowIf = "Mode=AtAngle|AcrossAxis", Description = "An axis, a straight or circular edge, or a tube's (cylindrical) face.")]
    public AxisRef Axis { get; set; } = AxisRef.X;
    [Prop("Tube", Subtype = PropSubtype.AxisSelection, ShowIf = "Mode=TangentToFace", Description = "The tube's outside or inside (cylindrical) face, or a circular edge of it.")]
    public AxisRef? Tube { get; set; }
    [Prop("Angle", Subtype = PropSubtype.Angle, ShowIf = "Mode=AtAngle|TangentToFace|AcrossAxis",
        Description = "At Angle: about the axis. Tangent to Tube: round the tube from its top (from +X for an upright tube). Across Tube: tilt from square, leaning to the top (a miter).")]
    public Expr Angle { get; set; } = "45 deg";
    [Prop("Position", Subtype = PropSubtype.Distance, ShowIf = "Mode=TangentToFace|AcrossAxis",
        Description = "Along the tube. Tangent to Tube: from the middle of the picked face (or from the picked edge). Across Tube: from the axis's start (a tube face's start is its base end).")]
    public Expr Along { get; set; } = "0 mm";

    public override string? MissingInput() =>
        Mode == OffsetPlaneMode.TangentToFace && Tube?.Kind is not (AxisRefKind.Face or AxisRefKind.Edge) ? "Pick the tube's round face or a circular edge of it." : null;

    /// <summary>
    /// Started with a tube's (cylindrical) face selected: a plane tangent to it; with a plane, face or construction plane
    /// selected: an offset of it.
    /// </summary>
    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        if (selection.Items.Count != 1) return false;
        var it = selection.Items[0];
        switch (it.Kind)
        {
            case SelKind.Face when it.Topo is { } topo:
                var mesh = state.Body(it.Key)?.CachedMesh;
                if (mesh != null && (uint)it.Index < (uint)mesh.Faces.Count && mesh.Faces[it.Index].Kind == SurfaceKind.Cylinder)
                {
                    Mode = OffsetPlaneMode.TangentToFace; Tube = AxisRef.OfFace(it.Key, topo); Angle = new Expr("0 deg", Angle.ParamName);
                    return true;
                }
                if (mesh != null && (uint)it.Index < (uint)mesh.Faces.Count && mesh.Faces[it.Index].Kind != SurfaceKind.Plane) return false;
                // Noted as a sketch's face is (v193), so the plane stays on it when the part is moved, resized or turned.
                Reference = PlaneRef.OfFace(it.Key, topo, mesh != null ? TopoNote.OfFace(mesh, it.Index, state.Body(it.Key)!.Placed) : null);
                return true;
            case SelKind.ConstructionPlane: Reference = PlaneRef.OfConstruction(it.Key); return true;
            case SelKind.OriginPlane: Reference = it.Key switch { "XZ" => PlaneRef.XZ, "YZ" => PlaneRef.YZ, _ => PlaneRef.XY }; return true;
        }
        return false;
    }

    public override void Evaluate(EvalContext ctx)
    {
        Frame3d f;
        switch (Mode)
        {
            case OffsetPlaneMode.Offset:
                f = ctx.ResolvePlane(Reference).Offset(ctx.Length(Distance, "Distance"));
                break;
            case OffsetPlaneMode.AtAngle:
                {
                    var a = ctx.ResolveAxis(Axis);
                    // Start from a plane containing the axis, then rotate about it.
                    // Frame Y = the axis and X = Y × n, so the frame's normal X × Y comes out as n. The angle's zero is
                    // AnyPerpendicular's choice of direction, not a picked reference plane.
                    var normal0 = a.Direction.AnyPerpendicular();
                    var y = a.Direction;
                    var n = Vec3d.RotateAround(normal0, a.Direction, ctx.Angle(Angle));
                    var x = Vec3d.Cross(y, n).Normalized();
                    f = new Frame3d(a.Origin, x, y);
                    break;
                }
            case OffsetPlaneMode.TangentToFace:
                {
                    // Tangent along the line of the tube's surface at the angle; sketch X runs along the tube.
                    var (a, radius, centre) = TubeOf(ctx, Tube ?? throw new FeatureException("Pick the tube's round face or a circular edge of it."));
                    // n = outward radial direction at the angle; the plane touches the tube at o (on the surface,
                    // radius out from the axis) and its normal is n (X = d, Y = n × d gives X × Y = n).
                    var d = a.Direction.Normalized();
                    var n = Vec3d.RotateAround(TubeZero(d), d, ctx.Angle(Angle));
                    var o = centre + d * ctx.Length(Along, "Position") + n * radius;
                    f = new Frame3d(o, d, Vec3d.Cross(n, d).Normalized());
                    break;
                }
            case OffsetPlaneMode.AcrossAxis:
                {
                    // Square across the axis, then tilted about the hinge line so it leans toward the tube's top.
                    var a = ctx.ResolveAxis(Axis);
                    var d = a.Direction.Normalized();
                    // The hinge is square to both the axis and the "top" direction; the normal starts along the axis
                    // and is turned about the hinge by the angle (frame X = hinge, normal = n).
                    var hinge = Vec3d.Cross(d, TubeZero(d)).Normalized();
                    var n = Vec3d.RotateAround(d, hinge, ctx.Angle(Angle));
                    var o = a.Origin + d * ctx.Length(Along, "Position");
                    f = new Frame3d(o, hinge, Vec3d.Cross(n, hinge).Normalized());
                    break;
                }
            case OffsetPlaneMode.Midplane:
                {
                    // Origin halfway between plane 1's origin and its foot on plane 2; normal = the average of the two
                    // normals, plane 2's flipped first if it faces the other way. Exact for parallel planes; for angled
                    // ones the normal bisects the angle between the two normals.
                    var p1 = ctx.ResolvePlane(Reference); var p2 = ctx.ResolvePlane(Reference2);
                    var o = (p1.Origin + p2.Plane.Project(p1.Origin)) * 0.5;
                    var n = (p1.ZDir + (Vec3d.Dot(p1.ZDir, p2.ZDir) >= 0 ? p2.ZDir : -p2.ZDir)).Normalized();
                    if (n.IsZero()) n = p1.ZDir;
                    f = Frame3d.FromNormal(o, n, p1.XDir);
                    break;
                }
            default:
                f = ctx.ResolvePlane(Reference);
                break;
        }
        // Display size only (mm): 60 % of the model's bounding-box diagonal, at least 30.
        var size = Math.Max(30, ctx.State.Bounds(ctx.Kernel) is var b && !b.IsEmpty ? b.Diagonal * 0.6 : 50);
        ctx.State.Construction[Id] = new ConstructionEval { Kind = ConstructionKind.Plane, Plane = f, Size = size };
    }

    /// <summary>
    /// Where angles round a tube start: its top (world +Z square to the axis), or +X for an upright tube.
    /// </summary>
    public static Vec3d TubeZero(Vec3d axis)
    {
        var d = axis.Normalized();
        var up = Math.Abs(Vec3d.Dot(d, Vec3d.UnitZ)) > 0.999 ? Vec3d.UnitX : Vec3d.UnitZ;
        return (up - d * Vec3d.Dot(up, d)).Normalized();
    }

    /// <summary>
    /// The axis and radius of a tube picked by a cylindrical face or a circular edge, and the point on the axis the plane
    /// starts from: the middle of the face's length, or the picked edge's centre.
    /// </summary>
    private static (Axis3d Axis, double Radius, Vec3d Centre) TubeOf(EvalContext ctx, AxisRef r)
    {
        const string pick = "Pick the tube's round face or a circular edge of it.";
        if (r.Kind is not (AxisRefKind.Face or AxisRefKind.Edge)) throw new FeatureException(pick);
        var a = ctx.ResolveAxis(r);
        var (body, mesh, i) = ctx.ResolveTopo(r.BodyKey!, r.Topo!.Value);
        var world = ctx.ComponentToWorld(body.ComponentId);
        double radius; Vec3d centre;
        if (r.Kind == AxisRefKind.Face)
        {
            if (mesh.Faces[i].Kind != SurfaceKind.Cylinder) throw new FeatureException(pick);
            radius = mesh.Faces[i].Radius;
            // Middle of the face along the axis, from its circular boundary edges.
            // Each end circle's centre is projected onto the axis (signed distance from the axis origin); the middle of
            // the extremes is the centre. Without circular edges the axis origin is used.
            var ends = mesh.Edges.Where(e => (e.FaceA == i || e.FaceB == i) && e.Kind == CurveKind.Circle)
                .Select(e => Vec3d.Dot(world.TransformPoint(e.Origin) - a.Origin, a.Direction.Normalized())).ToList();
            centre = a.Origin + a.Direction.Normalized() * (ends.Count > 0 ? (ends.Min() + ends.Max()) / 2 : 0);
        }
        else
        {
            var e = mesh.Edges[i];
            if (e.Kind != CurveKind.Circle) throw new FeatureException(pick);
            radius = e.Radius;
            centre = world.TransformPoint(e.Origin);
        }
        if (!(radius > 0)) throw new FeatureException("The tube's radius is not known.");
        // (a component's scale is not supported: placements are rigid)
        return (a, radius, centre);
    }
}

/// <summary>Construction axis through a sketch line, straight edge, circular edge or cylindrical face.</summary>
[Feature("construction_axis", "Construction Axis", Category = "Construct", Icon = "axis", Order = 20, Description = "Axis through an edge, cylinder or sketch line.")]
public sealed class ConstructionAxisFeature : Feature
{
    [Prop("Reference", Subtype = PropSubtype.AxisSelection)] public AxisRef Reference { get; set; } = AxisRef.Z;

    public override void Evaluate(EvalContext ctx)
    {
        var a = ctx.ResolveAxis(Reference);
        ctx.State.Construction[Id] = new ConstructionEval { Kind = ConstructionKind.Axis, Axis = a, Size = 60 };
    }
}

/// <summary>Construction point at explicit coordinates (or a sketch point).</summary>
[Feature("construction_point", "Construction Point", Category = "Construct", Icon = "point", Order = 30)]
public sealed class ConstructionPointFeature : Feature
{
    [Prop("X", Subtype = PropSubtype.Distance)] public Expr X { get; set; } = "0 mm";
    [Prop("Y", Subtype = PropSubtype.Distance)] public Expr Y { get; set; } = "0 mm";
    [Prop("Z", Subtype = PropSubtype.Distance)] public Expr Z { get; set; } = "0 mm";
    public SketchPointRef? SketchPoint { get; set; }

    public override void Evaluate(EvalContext ctx)
    {
        Vec3d p;
        if (SketchPoint != null)
        {
            var sk = ctx.Sketch(SketchPoint.SketchId);
            if (!sk.Model.Exists(SketchPoint.PointId)) throw new FeatureException("The sketch point was deleted.");
            p = sk.Frame.PointAt(sk.Model.Point(SketchPoint.PointId).Position);
        }
        else p = new Vec3d(ctx.Length(X), ctx.Length(Y), ctx.Length(Z));
        ctx.State.Construction[Id] = new ConstructionEval { Kind = ConstructionKind.Point, Point = p, Size = 5 };
    }
}
