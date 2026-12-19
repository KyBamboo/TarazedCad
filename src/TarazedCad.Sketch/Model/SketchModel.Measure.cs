using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

public sealed partial class SketchModel
{
    private Vec2d Pos(int pointId) => Point(pointId).Position;

    /// <summary>Major radius of an ellipse (|majorAxisEnd − centre|).</summary>
    public double EllipseMajorRadius(SkCurve c) => Vec2d.Distance(Pos(c.PointIds[0]), Pos(c.PointIds[1]));

    /// <summary>True when both entities are circles/arcs sharing their centre (a distance between them is their gap).</summary>
    public bool AreConcentric(int a, int b) =>
        TryCurve(a) is { Type: SkCurveType.Circle or SkCurveType.Arc } ca && TryCurve(b) is { Type: SkCurveType.Circle or SkCurveType.Arc } cb
        && ConstraintRules.Concentric(this, ca, cb);

    /// <summary>
    /// The current value a new dimension of this type on these entities would have (circles and arcs stand for their
    /// centre — except two concentric ones, whose gap is measured — as in <see cref="AddDimension"/>). Throws
    /// <see cref="ArgumentException"/> when the entities don't fit the type.
    /// </summary>
    public double MeasureNew(SkConstraintType type, params int[] refs) =>
        MeasureDimension(new SkConstraint { Type = type, Refs = ConstraintRules.Normalize(this, type, refs) });

    /// <summary>
    /// Current measured value of a dimension in base units (mm; radians for angles; Diameter = diameter).
    /// Works for driving and reference dimensions alike.
    /// </summary>
    /// <remarks>
    /// Values are unsigned magnitudes; the side or turning direction is kept separately in
    /// <see cref="SkConstraint.Sense"/>. Line-to-line distance is measured from the midpoint of the first line to
    /// the second line; the angle is the unsigned angle between the two line directions (start → end), in [0, π].
    /// </remarks>
    public double MeasureDimension(SkConstraint c)
    {
        var r = c.Refs;
        switch (c.Type)
        {
            case SkConstraintType.Distance:
                if (r.Count == 1) { var l = Curve(r[0]); return Vec2d.Distance(Pos(l.PointIds[0]), Pos(l.PointIds[1])); }
                if (IsPoint(r[0]) && IsPoint(r[1])) return Vec2d.Distance(Pos(r[0]), Pos(r[1]));
                // Two concentric circles/arcs: the radial gap between them.
                if (ConstraintRules.IsRadialDistance(this, r)) return Math.Abs(CurveRadius(Curve(r[1])) - CurveRadius(Curve(r[0])));
                {
                    var line = Curve(r[1]);
                    var a = Pos(line.PointIds[0]); var d = (Pos(line.PointIds[1]) - a).Normalized();
                    Vec2d q;
                    if (IsPoint(r[0])) q = Pos(r[0]);
                    else { var l0 = Curve(r[0]); q = (Pos(l0.PointIds[0]) + Pos(l0.PointIds[1])) * 0.5; }
                    return Math.Abs(Vec2d.Cross(d, q - a));
                }
            case SkConstraintType.HorizontalDistance:
            case SkConstraintType.VerticalDistance:
                {
                    Vec2d a, b;
                    if (r.Count == 1) { var l = Curve(r[0]); a = Pos(l.PointIds[0]); b = Pos(l.PointIds[1]); }
                    else { a = Pos(r[0]); b = Pos(r[1]); }
                    return Math.Abs(c.Type == SkConstraintType.HorizontalDistance ? b.X - a.X : b.Y - a.Y);
                }
            case SkConstraintType.Radius:
            case SkConstraintType.Diameter:
                {
                    var cv = Curve(r[0]);
                    var rad = cv.Type == SkCurveType.Ellipse ? cv.MinorRadius : CurveRadius(cv);
                    return c.Type == SkConstraintType.Diameter ? 2 * rad : rad;
                }
            case SkConstraintType.Angle:
                {
                    var l0 = Curve(r[0]); var l1 = Curve(r[1]);
                    var d0 = Pos(l0.PointIds[1]) - Pos(l0.PointIds[0]); var d1 = Pos(l1.PointIds[1]) - Pos(l1.PointIds[0]);
                    return Math.Abs(Math.Atan2(Vec2d.Cross(d0, d1), Vec2d.Dot(d0, d1)));
                }
        }
        return 0;
    }
}
