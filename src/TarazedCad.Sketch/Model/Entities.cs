using System.Text.Json;
using System.Text.Json.Serialization;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

/// <summary>Kinds of sketch curves. See <see cref="SkCurve.PointIds"/> for the point layout of each type.</summary>
public enum SkCurveType { Line, Circle, Arc, Ellipse, Spline }

/// <summary>A sketch point. Points are shared by curves through <see cref="SkCurve.PointIds"/>.</summary>
public sealed class SkPoint
{
    public int Id { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    /// <summary>Fixed points never move during solving or dragging (Fusion's "fix" lock on a point).</summary>
    public bool Fixed { get; set; }
    /// <summary>Projected/reference geometry: implicitly fixed and drawn in the reference colour.</summary>
    public bool IsReference { get; set; }

    [JsonIgnore] public Vec2d Position => new(X, Y);

    /// <summary>Moves the point (no constraint solving).</summary>
    public void MoveTo(Vec2d p) { X = p.X; Y = p.Y; }

    public override string ToString() => $"Point#{Id}{Position}{(Fixed ? " fixed" : "")}";
}

/// <summary>
/// Control-point (NURBS) definition of a spline. When <see cref="SkCurve.Nurbs"/> is set, the spline's
/// <see cref="SkCurve.PointIds"/> are its control points (the knot vector is clamped, so the first and last control points
/// are the curve's end points; a closed spline repeats its first point id).
/// </summary>
public sealed class SkNurbs
{
    public int Degree { get; set; } = 3;
    /// <summary>Clamped, non-decreasing knot vector normalised to [0, 1]; count = control points + degree + 1.</summary>
    public List<double> Knots { get; set; } = new();
    /// <summary>One positive weight per control point, or empty for a non-rational spline.</summary>
    public List<double> Weights { get; set; } = new();
    public SkNurbs Clone() => new() { Degree = Degree, Knots = new List<double>(Knots), Weights = new List<double>(Weights) };
}

/// <summary>
/// A sketch curve. Point layout by type: Line [start, end]; Circle [center] + <see cref="Radius"/>;
/// Arc [center, start, end] travelling counter-clockwise when <see cref="Ccw"/> (the arc radius is
/// |start − center|; <see cref="Radius"/> is kept in sync after each solve); Ellipse [center, majorAxisEnd]
/// + <see cref="MinorRadius"/>; Spline: interpolated fit points (cubic, <see cref="Geometry.SplineSeg2d.Interpolate"/>),
/// or control points when <see cref="Nurbs"/> is set (exact NURBS, e.g. imported from DXF).
/// </summary>
public sealed class SkCurve
{
    public int Id { get; set; }
    public SkCurveType Type { get; set; }
    public List<int> PointIds { get; set; } = new();
    public double Radius { get; set; }
    public double MinorRadius { get; set; }
    public bool Ccw { get; set; } = true;
    /// <summary>Construction curves are ignored by profile detection.</summary>
    public bool Construction { get; set; }
    /// <summary>Projected/reference curve (fixed).</summary>
    public bool IsReference { get; set; }
    /// <summary>Splines only: control-point definition (null = fit-point spline).</summary>
    public SkNurbs? Nurbs { get; set; }

    /// <summary>True for curves with a centre point at <c>PointIds[0]</c> (circle, arc, ellipse).</summary>
    [JsonIgnore] public bool HasCenter => Type is SkCurveType.Circle or SkCurveType.Arc or SkCurveType.Ellipse;
    /// <summary>True for open curves that have a start and an end point (line, arc, open spline).</summary>
    [JsonIgnore] public bool HasEnds => Type is SkCurveType.Line or SkCurveType.Arc || (Type == SkCurveType.Spline && PointIds.Count >= 2 && PointIds[0] != PointIds[^1]);
    /// <summary>Start point id (lines, arcs, splines) or -1.</summary>
    [JsonIgnore] public int StartPointId => Type switch { SkCurveType.Line => PointIds[0], SkCurveType.Arc => PointIds[1], SkCurveType.Spline => PointIds[0], _ => -1 };
    /// <summary>End point id (lines, arcs, splines) or -1.</summary>
    [JsonIgnore] public int EndPointId => Type switch { SkCurveType.Line => PointIds[1], SkCurveType.Arc => PointIds[2], SkCurveType.Spline => PointIds[^1], _ => -1 };

    public override string ToString() => $"{Type}#{Id}[{string.Join(",", PointIds)}]{(Construction ? " construction" : "")}";
}

/// <summary>Geometric constraints followed by dimensional constraints (from <see cref="Distance"/> on).</summary>
public enum SkConstraintType
{
    Coincident, PointOnCurve, Horizontal, Vertical, Parallel, Perpendicular, Tangent, Equal, Concentric, Midpoint, Collinear, Symmetric, Fix,
    Distance, HorizontalDistance, VerticalDistance, Radius, Diameter, Angle,
}

/// <summary>
/// A geometric constraint or a dimension. Reference layouts (points P, curves C):
/// Coincident (P,P) or (P,C); PointOnCurve (P,C); Horizontal/Vertical (line | ellipse major axis | P,P);
/// Parallel/Perpendicular/Collinear/Angle (line,line); Tangent (line|arc|circle|ellipse|spline pairs);
/// Equal (line,line | arc/circle pair | ellipse pair); Concentric (centred curves or P + centred curve);
/// Midpoint (P, line|arc); Symmetric (P,P,line | C,C,line); Fix (any entities);
/// Distance (line length | P,P | P,line | line,line); Horizontal/VerticalDistance (line | P,P);
/// Radius/Diameter (circle|arc|ellipse minor radius). Circles, arcs and ellipses stand for their centre in
/// point-based distance dimensions.
/// </summary>
public sealed class SkConstraint
{
    public int Id { get; set; }
    public SkConstraintType Type { get; set; }
    public List<int> Refs { get; set; } = new();
    /// <summary>Dimension expression (e.g. "25 mm", "d1*2", "30 deg"). Evaluated by the solver's callback.</summary>
    public string? Expression { get; set; }
    /// <summary>Last evaluated (driving) or measured (reference) value in base units: mm, or radians for angles. Diameter stores the diameter.</summary>
    public double Value { get; set; }
    /// <summary>False for reference (driven) dimensions: measured after solving, never enforced.</summary>
    public bool Driving { get; set; } = true;
    /// <summary>
    /// Where the value label sits, in the dimension's own frame (<see cref="SketchModel.DimensionFrame"/>): for linear
    /// dimensions X slides the label along the measured direction and Y is the offset of the dimension line; radial and
    /// angular dimensions store the label's offset from the centre / vertex. Null = automatic placement. Display only:
    /// never changes the dimension's value. Set with <see cref="SketchModel.SetDimensionLabel"/>.
    /// </summary>
    public Vec2d? LabelPlacement { get; set; }

    /// <summary>
    /// Legacy label placement (files written before <see cref="LabelPlacement"/>): offset in sketch axes from the old label
    /// anchor. Converted to <see cref="LabelPlacement"/> when a sketch is loaded and no longer written.
    /// </summary>
    [JsonConverter(typeof(Vec2dJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Vec2d LabelOffset { get; set; }

    /// <summary>
    /// Configuration captured when the constraint was created so the solver never flips the geometry to the mirror
    /// solution: side of a point/centre relative to a line, external/internal tangency, sign of a horizontal/vertical
    /// distance or angle, end-point pairing of symmetric lines. 0 = take it from the current geometry.
    /// </summary>
    public int Sense { get; set; }

    [JsonIgnore] public bool IsDimension => Type >= SkConstraintType.Distance;

    public override string ToString() => $"{Type}#{Id}({string.Join(",", Refs)}){(IsDimension ? $" = {Expression ?? Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}{(Driving ? "" : " (ref)")}" : "")}";
}

/// <summary>Outcome of a solve.</summary>
public enum SolveStatus
{
    /// <summary>All constraints satisfied and no degrees of freedom left.</summary>
    Solved,
    /// <summary>All constraints satisfied; <see cref="SolveResult.DegreesOfFreedom"/> &gt; 0.</summary>
    UnderConstrained,
    /// <summary>
    /// Contradicting constraints that are structurally redundant (e.g. two different length dimensions on one line).
    /// Typically fixed by deleting one or turning a dimension into a reference dimension.
    /// </summary>
    OverConstrained,
    /// <summary>Independent constraints with no real solution (e.g. triangle sides 1, 1, 10; impossible tangency).</summary>
    Inconsistent,
    /// <summary>The solver did not converge and no conflicting set could be isolated.</summary>
    Failed,
}

/// <summary>Result of <see cref="SketchModel.Solve"/>, <see cref="SketchModel.Drag"/> or <see cref="SketchModel.AnalyzeStatus"/>.</summary>
public sealed class SolveResult
{
    public SolveStatus Status { get; set; }
    /// <summary>Unknowns minus Jacobian rank, over the whole sketch.</summary>
    public int DegreesOfFreedom { get; set; }
    /// <summary>Total Levenberg–Marquardt iterations.</summary>
    public int Iterations { get; set; }
    /// <summary>Largest absolute residual (mm-scaled) of the enforced equations after solving.</summary>
    public double Residual { get; set; }
    /// <summary>
    /// Minimal conflicting constraint sets (union) when <see cref="Status"/> is OverConstrained/Inconsistent.
    /// The newest constraint of each set was ignored so the rest of the sketch could still be solved.
    /// </summary>
    public List<int> ConflictingConstraints { get; set; } = new();
    /// <summary>
    /// Driving dimensions whose expression could not be evaluated (the callback threw, unknown unit, negative size…).
    /// They were treated as reference dimensions for this solve.
    /// </summary>
    public List<int> InvalidDimensions { get; set; } = new();
    /// <summary>Point and curve ids with no remaining freedom (Fusion draws these black instead of blue).</summary>
    public HashSet<int> FullyConstrainedEntities { get; set; } = new();
    /// <summary>Wall-clock time of the call in milliseconds.</summary>
    public double ElapsedMs { get; set; }

    [JsonIgnore] public bool Ok => Status is SolveStatus.Solved or SolveStatus.UnderConstrained;
    public override string ToString() => $"{Status} dof={DegreesOfFreedom} it={Iterations} res={Residual:G3}{(ConflictingConstraints.Count > 0 ? " conflicts=[" + string.Join(",", ConflictingConstraints) + "]" : "")}";
}

public enum HitKind { None, Point, Curve, Constraint }

/// <summary>Result of <see cref="SketchModel.HitTest"/>.</summary>
public readonly record struct SketchHit(HitKind Kind, int Id, double Distance)
{
    public static readonly SketchHit None = new(HitKind.None, -1, double.PositiveInfinity);
}

/// <summary>Origin axis of a sketch (<see cref="SketchSnap.Axis"/>).</summary>
public enum SketchAxis { None, X, Y }

/// <summary>
/// Result of <see cref="SketchModel.Snap"/>: where a tool click lands and what the new point is attached to
/// (<see cref="SketchModel.Attach"/>) — an existing point, the sketch origin, a curve or an origin axis, or nothing.
/// </summary>
public readonly record struct SketchSnap(Vec2d Position, int PointId = -1, int CurveId = -1, bool Origin = false, SketchAxis Axis = SketchAxis.None,
    int MidCurveId = -1, bool External = false)
{
    /// <summary>
    /// Snapped onto a point — an existing one, the origin, the midpoint of a line or arc (<see cref="MidCurveId"/>), or a
    /// point outside the sketch such as a model vertex (<see cref="External"/>, resolved by the tool before attaching):
    /// the position is exact and no inference applies.
    /// </summary>
    public bool IsPoint => PointId >= 0 || Origin || MidCurveId >= 0 || External;
}

/// <summary>Serialises <see cref="Vec2d"/> as a two-element array (same format as the core document serializer).</summary>
public sealed class Vec2dJsonConverter : JsonConverter<Vec2d>
{
    public override Vec2d Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartObject)
        {
            double x = 0, y = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var name = reader.GetString()?.ToLowerInvariant(); reader.Read();
                if (name == "x") x = reader.GetDouble(); else if (name == "y") y = reader.GetDouble(); else reader.Skip();
            }
            return new Vec2d(x, y);
        }
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Expected [x, y].");
        reader.Read(); var a = reader.GetDouble();
        reader.Read(); var b = reader.GetDouble();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) { }
        return new Vec2d(a, b);
    }

    public override void Write(Utf8JsonWriter writer, Vec2d value, JsonSerializerOptions options)
    {
        writer.WriteStartArray(); writer.WriteNumberValue(value.X); writer.WriteNumberValue(value.Y); writer.WriteEndArray();
    }
}
