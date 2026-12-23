using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Data;

public enum PlaneRefKind { OriginXY, OriginXZ, OriginYZ, Construction, Face, Custom }

/// <summary>Reference to a plane: an origin plane, a construction plane feature, a planar body face, or an explicit frame.</summary>
public sealed record PlaneRef
{
    public PlaneRefKind Kind { get; init; } = PlaneRefKind.OriginXY;
    /// <summary>Construction plane feature id (Kind = Construction).</summary>
    public string? FeatureId { get; init; }
    /// <summary>Body key (Kind = Face).</summary>
    public string? BodyKey { get; init; }
    public TopoRef? Face { get; init; }
    /// <summary>
    /// Which of the body's faces it was, by its place among them (Kind = Face; v193): it is found by this while the
    /// note fits the body, however far the face has moved, and by <see cref="Face"/>'s point otherwise. Null in designs
    /// saved before.
    /// </summary>
    public TopoNote? FaceNote { get; init; }
    /// <summary>Explicit frame (Kind = Custom).</summary>
    public Frame3d? Frame { get; init; }
    /// <summary>Flip the plane normal.</summary>
    public bool Flip { get; init; }

    public static PlaneRef XY => new() { Kind = PlaneRefKind.OriginXY };
    public static PlaneRef XZ => new() { Kind = PlaneRefKind.OriginXZ };
    public static PlaneRef YZ => new() { Kind = PlaneRefKind.OriginYZ };
    public static PlaneRef OfConstruction(string id) => new() { Kind = PlaneRefKind.Construction, FeatureId = id };
    public static PlaneRef OfFace(string bodyKey, TopoRef face, TopoNote? note = null) => new() { Kind = PlaneRefKind.Face, BodyKey = bodyKey, Face = face, FaceNote = note };
    public static PlaneRef OfFrame(Frame3d f) => new() { Kind = PlaneRefKind.Custom, Frame = f };

    public override string ToString() => Kind switch
    {
        PlaneRefKind.OriginXY => "XY Plane",
        PlaneRefKind.OriginXZ => "XZ Plane",
        PlaneRefKind.OriginYZ => "YZ Plane",
        PlaneRefKind.Construction => $"Plane {FeatureId}",
        PlaneRefKind.Face => $"Face of {BodyKey}",
        _ => "Custom plane",
    };
}

public enum AxisRefKind { OriginX, OriginY, OriginZ, Construction, Edge, Face, SketchLine, Custom }

/// <summary>Reference to an axis: origin axes, construction axis, straight/circular edge, cylindrical face, sketch line, or explicit.</summary>
public sealed record AxisRef
{
    public AxisRefKind Kind { get; init; } = AxisRefKind.OriginZ;
    /// <summary>Construction axis feature id (Kind = Construction) or sketch feature id (Kind = SketchLine).</summary>
    public string? FeatureId { get; init; }
    /// <summary>Body key (Kind = Edge or Face).</summary>
    public string? BodyKey { get; init; }
    /// <summary>The edge (Kind = Edge) or cylindrical face (Kind = Face) the axis is taken from.</summary>
    public TopoRef? Topo { get; init; }
    /// <summary>Curve id of the line inside the sketch (Kind = SketchLine).</summary>
    public int SketchCurveId { get; init; }
    /// <summary>Explicit axis (Kind = Custom).</summary>
    public Axis3d? Axis { get; init; }
    /// <summary>Reverse the axis direction.</summary>
    public bool Flip { get; init; }

    public static AxisRef X => new() { Kind = AxisRefKind.OriginX };
    public static AxisRef Y => new() { Kind = AxisRefKind.OriginY };
    public static AxisRef Z => new() { Kind = AxisRefKind.OriginZ };
    public static AxisRef OfSketchLine(string sketchId, int curveId) => new() { Kind = AxisRefKind.SketchLine, FeatureId = sketchId, SketchCurveId = curveId };
    public static AxisRef OfEdge(string bodyKey, TopoRef edge) => new() { Kind = AxisRefKind.Edge, BodyKey = bodyKey, Topo = edge };
    public static AxisRef OfFace(string bodyKey, TopoRef face) => new() { Kind = AxisRefKind.Face, BodyKey = bodyKey, Topo = face };
    public static AxisRef OfAxis(Axis3d a) => new() { Kind = AxisRefKind.Custom, Axis = a };

    public override string ToString() => Kind switch
    {
        AxisRefKind.OriginX => "X Axis",
        AxisRefKind.OriginY => "Y Axis",
        AxisRefKind.OriginZ => "Z Axis",
        AxisRefKind.SketchLine => $"Sketch line {SketchCurveId}",
        AxisRefKind.Edge => $"Edge of {BodyKey}",
        AxisRefKind.Face => $"Axis of face of {BodyKey}",
        AxisRefKind.Construction => $"Axis {FeatureId}",
        _ => "Custom axis",
    };
}

/// <summary>
/// A closed profile (region) of a sketch, referenced by index with a centroid hint so it can be
/// re-found after the sketch changes (the region list is re-sorted on every solve).
/// </summary>
/// <param name="SketchId">Id of the sketch feature.</param>
/// <param name="Region">Index into the sketch's region list when the profile was picked (-1 for a whole text).</param>
/// <param name="Hint">Region centroid in sketch coordinates (mm) when picked (whole text: its frame centre).</param>
/// <param name="Area">
/// Region area (mm²) when picked; with the centroid it identifies the region again (EvalContext.MatchRegion).
/// </param>
public sealed record ProfileRef(string SketchId, int Region, Vec2d Hint, double Area)
{
    /// <summary>
    /// Non-zero: the whole sketch text with this id (every filled glyph region, counters left open) instead of one
    /// region. Survives edits of the text's content, font and size.
    /// </summary>
    public int TextId { get; init; }

    /// <summary>
    /// The ids of the sketch curves around the region's outside when it was picked, in increasing order (v194): the
    /// region is found again by them first, so something drawn inside it later (a circle in its middle, whose centre
    /// is where the region's was) leaves the pick on the region around it, now with a hole, and does not hand it to
    /// the new island. Null in designs saved before.
    /// </summary>
    public IReadOnlyList<int>? Curves { get; init; }

    // Two references to the same region are equal whatever list objects hold their curve ids.
    public bool Equals(ProfileRef? o) => o is not null && SketchId == o.SketchId && Region == o.Region && Hint.Equals(o.Hint) && Area.Equals(o.Area) && TextId == o.TextId
        && (Curves == null ? o.Curves == null : o.Curves != null && Curves.SequenceEqual(o.Curves));
    public override int GetHashCode() => HashCode.Combine(SketchId, Region, Hint, Area, TextId, Curves?.Count ?? -1);

    // 2^24 = 16 777 216: far above any real region count, so a SelItem index at or above it can only mean a text.
    /// <summary>Selection index used for a whole-text profile: <c>TextIndexBase + textId</c>.</summary>
    public const int TextIndexBase = 1 << 24;

    public override string ToString() => TextId != 0 ? $"{SketchId}/text {TextId}" : $"{SketchId}/profile {Region}";
}

/// <summary>A face or edge of a specific body.</summary>
public sealed record BodyTopoRef(string BodyKey, TopoRef Topo)
{
    public override string ToString() => $"{BodyKey}:{Topo.Kind}{Topo.Index}";
}

/// <summary>A point of a sketch (hole centres, construction points).</summary>
public sealed record SketchPointRef(string SketchId, int PointId);
