using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

/// <summary>
/// How a dimension is drawn, in sketch coordinates: its lines, arcs and arrowheads and the centre of its value label.
/// Built by <see cref="SketchModel.LayoutDimension"/>; the viewport only projects and strokes it.
/// </summary>
public sealed class DimensionLayout
{
    /// <summary>Centre of the value label.</summary>
    public Vec2d Label { get; init; }
    /// <summary>Dimension lines and leaders.</summary>
    public List<(Vec2d A, Vec2d B)> Lines { get; } = new();
    /// <summary>Extension (witness) lines from the geometry out to the dimension line or arc.</summary>
    public List<(Vec2d A, Vec2d B)> Extensions { get; } = new();
    /// <summary>Dimension arcs (angular dimensions).</summary>
    public List<ArcSeg2d> Arcs { get; } = new();
    /// <summary>
    /// Arc extension lines: continuation of a measured arc (or of an angle's dimension arc) out to a leader or label that
    /// lies beyond its ends.
    /// </summary>
    public List<ArcSeg2d> ExtensionArcs { get; } = new();
    /// <summary>Arrowheads: the tip and the unit direction the arrow points in.</summary>
    public List<(Vec2d Tip, Vec2d Dir)> Arrows { get; } = new();
}

public sealed partial class SketchModel
{
    /// <summary>Distance (screen pixels) of the automatic label of a dimension that was never placed.</summary>
    private const double AutoLabelPixels = 24;
    /// <summary>Overshoot (screen pixels) of extension lines past the dimension line.</summary>
    private const double ExtensionPixels = 4;

    // ------------------------------------------------------------------ label frame

    /// <summary>
    /// Frame in which a dimension's <see cref="SkConstraint.LabelPlacement"/> (x, y) is stored: label = Origin + U·x + V·y.
    /// Linear dimensions: the midpoint of the measured points, U along the measured direction (sketch X for a horizontal,
    /// Y for a vertical distance) and V = U turned 90° counter-clockwise, so x slides the label along the dimension and y
    /// is the dimension line's offset — the frame turns with the geometry. Radius/diameter: the centre and the sketch
    /// axes. Angle: the vertex (intersection of the two lines) and the sketch axes.
    /// </summary>
    public (Vec2d Origin, Vec2d U, Vec2d V) DimensionFrame(SkConstraint c)
    {
        switch (c.Type)
        {
            case SkConstraintType.Distance:
            case SkConstraintType.HorizontalDistance:
            case SkConstraintType.VerticalDistance:
                {
                    var (a, b) = LinearPoints(c);
                    var (u, v) = LinearAxes(c, a, b);
                    return ((a + b) * 0.5, u, v);
                }
            case SkConstraintType.Radius:
            case SkConstraintType.Diameter:
                return (Pos(Curve(c.Refs[0]).PointIds[0]), Vec2d.UnitX, Vec2d.UnitY);
            case SkConstraintType.Angle:
                {
                    var (l1, l2) = AngleLines(c);
                    var o = AngleVertex(l1, l2) ?? (l1.A + l1.B + l2.A + l2.B) * 0.25;
                    return (o, Vec2d.UnitX, Vec2d.UnitY);
                }
        }
        throw new ArgumentException($"{c.Type} is not a dimension.");
    }

    /// <summary>
    /// Centre of a dimension's value label (sketch coordinates). <paramref name="pixelSize"/> (mm per screen pixel) only
    /// sizes the automatic placement of a label that was never placed.
    /// </summary>
    public Vec2d DimensionLabel(SkConstraint c, double pixelSize)
    {
        var (o, u, v) = DimensionFrame(c);
        if (c.LabelPlacement is { } lp) return o + u * lp.X + v * lp.Y;
        var gap = AutoLabelPixels * pixelSize;
        switch (c.Type)
        {
            case SkConstraintType.Radius:
            case SkConstraintType.Diameter:
                {
                    var (_, r, dir) = RadialGeometry(c);
                    return o + dir * (r + gap);
                }
            case SkConstraintType.Angle:
                {
                    var (l1, l2) = AngleLines(c);
                    if (AngleVertex(l1, l2) is not { } vx) return o + Vec2d.UnitY * gap;
                    var (d1, d2) = (l1.Direction(), l2.Direction());
                    var bis = (d1 + d2).Normalized();
                    var reach = Math.Min(Reach(l1, vx), Reach(l2, vx));
                    return vx + bis * Math.Max(2 * gap, 0.6 * reach);
                }
            default:
                // The gap between concentric circles: the label sits on the radial line between them, so the
                // arrows land on the two circles.
                if (c.Type == SkConstraintType.Distance && ConstraintRules.IsRadialDistance(this, c.Refs)) return o;
                return o + v * gap;
        }
    }

    /// <summary>Places a dimension's value label at a sketch point. Display only: the dimension's value does not change.</summary>
    public void SetDimensionLabel(SkConstraint c, Vec2d label)
    {
        var (o, u, v) = DimensionFrame(c);
        var d = label - o;
        c.LabelPlacement = new Vec2d(Vec2d.Dot(d, u), Vec2d.Dot(d, v));
        c.LabelOffset = Vec2d.Zero;
    }

    // ------------------------------------------------------------------ layout

    /// <summary>
    /// Lines, arcs and arrowheads of a dimension for its current label position (Fusion's dimension graphics). Linear: the
    /// dimension line runs at the label's offset between two extension lines and reaches out to a label dragged past them.
    /// Radius: one leader from the label towards the centre, its arrowhead on the arc; diameter: a line through the centre
    /// with arrowheads on both sides. A leader that misses an arc's span lands on the arc's circle and an arc extension
    /// line joins it to the nearer arc end. Angle: an arc through the label between the two lines (in the vertical-angle
    /// sector nearer the label), extension lines where the arc lies past the line segments.
    /// </summary>
    public DimensionLayout LayoutDimension(SkConstraint c, double pixelSize)
    {
        var label = DimensionLabel(c, pixelSize);
        var lay = new DimensionLayout { Label = label };
        var ext = ExtensionPixels * pixelSize;
        switch (c.Type)
        {
            case SkConstraintType.Radius:
            case SkConstraintType.Diameter:
                LayoutRadial(c, lay, label, ext);
                break;
            case SkConstraintType.Angle:
                LayoutAngle(c, lay, label, ext);
                break;
            default:
                LayoutLinear(c, lay, label, ext);
                break;
        }
        return lay;
    }

    private void LayoutLinear(SkConstraint c, DimensionLayout lay, Vec2d label, double ext)
    {
        var (a, b) = LinearPoints(c);
        var (u, v) = LinearAxes(c, a, b);
        var o = (a + b) * 0.5;
        double ta = Vec2d.Dot(a - o, u), tb = Vec2d.Dot(b - o, u);
        double na = Vec2d.Dot(a - o, v), nb = Vec2d.Dot(b - o, v);
        double s = Vec2d.Dot(label - o, u), h = Vec2d.Dot(label - o, v);
        var da = o + u * ta + v * h; var db = o + u * tb + v * h;
        if (Math.Abs(h - na) > 1e-12) lay.Extensions.Add((a, da + v * (Math.Sign(h - na) * ext)));
        if (Math.Abs(h - nb) > 1e-12) lay.Extensions.Add((b, db + v * (Math.Sign(h - nb) * ext)));
        // The dimension line spans the extension lines and reaches out to a label dragged past one of them.
        double lo = Math.Min(Math.Min(ta, tb), s), hi = Math.Max(Math.Max(ta, tb), s);
        lay.Lines.Add((o + u * lo + v * h, o + u * hi + v * h));
        if (Math.Abs(tb - ta) > 1e-12)
        {
            lay.Arrows.Add((da, u * Math.Sign(ta - tb)));
            lay.Arrows.Add((db, u * Math.Sign(tb - ta)));
        }
    }

    private void LayoutRadial(SkConstraint c, DimensionLayout lay, Vec2d label, double ext)
    {
        var cv = Curve(c.Refs[0]);
        var center = Pos(cv.PointIds[0]);
        bool diameter = c.Type == SkConstraintType.Diameter;
        if (cv.Type == SkCurveType.Ellipse)
        {
            // Minor radius: along the minor axis, on the label's side.
            var minor = (Pos(cv.PointIds[1]) - center).Normalized().Perp();
            if (Vec2d.Dot(label - center, minor) < 0) minor = -minor;
            RadialLeader(lay, center, minor, cv.MinorRadius, label, diameter);
            return;
        }
        var (_, r, autoDir) = RadialGeometry(c);
        var w = label - center;
        var dir = w.Length > r * 1e-9 ? w / w.Length : autoDir;
        RadialLeader(lay, center, dir, r, label, diameter);
        if (cv.Type == SkCurveType.Arc && ToCurve2d(cv) is ArcSeg2d arc)
        {
            AddArcExtension(lay, arc, dir.Angle, ext);
            if (diameter) AddArcExtension(lay, arc, dir.Angle + Math.PI, ext);
        }
    }

    /// <summary>
    /// Radius: a leader from the label to the rim point (the label outside the curve), or from the centre through the label
    /// (inside), arrowhead on the rim. Diameter: the line through the centre with arrowheads on both rim points, extended
    /// out to a label beyond the rim.
    /// </summary>
    private static void RadialLeader(DimensionLayout lay, Vec2d center, Vec2d dir, double r, Vec2d label, bool diameter)
    {
        var rim = center + dir * r;
        bool outside = Vec2d.Distance(label, center) > r;
        if (diameter)
        {
            var rim2 = center - dir * r;
            lay.Lines.Add((rim2, rim));
            if (outside) lay.Lines.Add((rim, label));
            lay.Arrows.Add((rim, dir));
            lay.Arrows.Add((rim2, -dir));
            return;
        }
        if (outside)
        {
            lay.Lines.Add((label, rim));
            var d = rim - label;
            lay.Arrows.Add((rim, d.LengthSquared > 1e-24 ? d.Normalized() : -dir));
        }
        else
        {
            lay.Lines.Add((center, rim));
            lay.Arrows.Add((rim, dir));
        }
    }

    /// <summary>
    /// When <paramref name="angle"/> lies outside the arc's span, adds an arc extension line along the arc's circle from the
    /// nearer arc end to that angle (plus a small overshoot), like Fusion and AutoCAD do for a leader that misses the arc.
    /// </summary>
    private static void AddArcExtension(DimensionLayout lay, ArcSeg2d arc, double angle, double ext)
    {
        // Counter-clockwise form [a0, a0 + sweep].
        double a0 = arc.Sweep >= 0 ? arc.StartAngle : arc.StartAngle + arc.Sweep;
        double sweep = Math.Abs(arc.Sweep);
        if (sweep >= MathX.TwoPi - 1e-12) return;
        var rel = MathX.WrapAngle(angle - a0);
        if (rel <= sweep + 1e-12) return;
        double past = rel - sweep, before = MathX.TwoPi - rel;
        double over = arc.Radius > 0 ? Math.Min(ext / arc.Radius, 0.2) : 0;
        if (past <= before) lay.ExtensionArcs.Add(new ArcSeg2d(arc.Center, arc.Radius, a0 + sweep, past + over));
        else lay.ExtensionArcs.Add(new ArcSeg2d(arc.Center, arc.Radius, a0, -(before + over)));
    }

    private void LayoutAngle(SkConstraint c, DimensionLayout lay, Vec2d label, double ext)
    {
        var (l1, l2) = AngleLines(c);
        if (AngleVertex(l1, l2) is not { } vx)
        {
            // Parallel lines: no vertex to draw an arc around.
            lay.Lines.Add(((l1.A + l1.B) * 0.5, label));
            lay.Lines.Add(((l2.A + l2.B) * 0.5, label));
            return;
        }
        var (d1, d2) = (l1.Direction(), l2.Direction());
        var w = label - vx;
        var R = w.Length;
        if (R < 1e-9) return;
        // The measured angle is the one between the line directions; its vertical angle (both rays reversed) is equal.
        // Draw in whichever of the two sectors is nearer the label.
        var sign = Vec2d.Dot(w, d1 + d2) >= 0 ? 1 : -1;
        var e1 = d1 * sign; var e2 = d2 * sign;
        var a1 = e1.Angle;
        var sweep = Math.Atan2(Vec2d.Cross(e1, e2), Vec2d.Dot(e1, e2));
        var arc = new ArcSeg2d(vx, R, a1, sweep);
        lay.Arcs.Add(arc);
        var dirSign = Math.Sign(sweep) == 0 ? 1 : Math.Sign(sweep);
        lay.Arrows.Add((vx + e1 * R, -Vec2d.FromAngle(a1).Perp() * dirSign));
        lay.Arrows.Add((vx + e2 * R, Vec2d.FromAngle(a1 + sweep).Perp() * dirSign));
        AddArcExtension(lay, arc, w.Angle, ext);
        // Extension lines where the arc lies beyond (or short of) a line segment.
        foreach (var (seg, e) in new[] { (l1, e1), (l2, e2) })
        {
            double ta = Vec2d.Dot(seg.A - vx, e), tb = Vec2d.Dot(seg.B - vx, e);
            double lo = Math.Min(ta, tb), hi = Math.Max(ta, tb);
            if (R > hi + 1e-9) lay.Extensions.Add((vx + e * hi, vx + e * (R + ext)));
            else if (R < lo - 1e-9) lay.Extensions.Add((vx + e * Math.Max(0, R - ext), vx + e * lo));
        }
    }

    // ------------------------------------------------------------------ measured geometry

    /// <summary>The two measured points of a linear dimension (line ends, points, or a point and its foot on a line).</summary>
    private (Vec2d A, Vec2d B) LinearPoints(SkConstraint c)
    {
        var r = c.Refs;
        if (r.Count == 1)
        {
            var l = Curve(r[0]);
            return (Pos(l.PointIds[0]), Pos(l.PointIds[1]));
        }
        if (ConstraintRules.IsRadialDistance(this, r))
        {
            // Concentric circles: measured along the sketch X axis from the shared centre, from one circle out to the
            // other, so the dimension reads as the gap between them.
            var c0 = Curve(r[0]); var c1 = Curve(r[1]);
            var centre = Pos(c0.PointIds[0]);
            return (centre + Vec2d.UnitX * CurveRadius(c0), centre + Vec2d.UnitX * CurveRadius(c1));
        }
        Vec2d a = IsPoint(r[0]) ? Pos(r[0]) : Mid(Curve(r[0]));
        if (IsPoint(r[1])) return (a, Pos(r[1]));
        var line = Curve(r[1]);
        var la = Pos(line.PointIds[0]); var d = (Pos(line.PointIds[1]) - la).Normalized();
        return (a, la + d * Vec2d.Dot(a - la, d)); // point (or line midpoint) to line: foot of the perpendicular
    }

    private Vec2d Mid(SkCurve line) => (Pos(line.PointIds[0]) + Pos(line.PointIds[1])) * 0.5;

    private static (Vec2d U, Vec2d V) LinearAxes(SkConstraint c, Vec2d a, Vec2d b)
    {
        var u = c.Type switch
        {
            SkConstraintType.HorizontalDistance => Vec2d.UnitX,
            SkConstraintType.VerticalDistance => Vec2d.UnitY,
            _ => (b - a).Normalized(),
        };
        if (u.LengthSquared < 0.5) u = Vec2d.UnitX;
        return (u, u.Perp());
    }

    /// <summary>Centre, radius and automatic label direction (arc middle; 45° on a circle; minor axis of an ellipse).</summary>
    private (Vec2d Center, double Radius, Vec2d AutoDir) RadialGeometry(SkConstraint c)
    {
        var cv = Curve(c.Refs[0]);
        var center = Pos(cv.PointIds[0]);
        switch (cv.Type)
        {
            case SkCurveType.Arc:
                {
                    var arc = (ArcSeg2d)ToCurve2d(cv);
                    return (center, arc.Radius, Vec2d.FromAngle(arc.StartAngle + arc.Sweep / 2));
                }
            case SkCurveType.Ellipse:
                return (center, cv.MinorRadius, (Pos(cv.PointIds[1]) - center).Normalized().Perp());
            default:
                return (center, cv.Radius, Vec2d.FromAngle(Math.PI / 4));
        }
    }

    private (LineSeg2d L1, LineSeg2d L2) AngleLines(SkConstraint c)
    {
        var a = Curve(c.Refs[0]); var b = Curve(c.Refs[1]);
        return (new LineSeg2d(Pos(a.PointIds[0]), Pos(a.PointIds[1])), new LineSeg2d(Pos(b.PointIds[0]), Pos(b.PointIds[1])));
    }

    /// <summary>Intersection of the two (infinite) lines, or null when they are parallel.</summary>
    private static Vec2d? AngleVertex(LineSeg2d l1, LineSeg2d l2)
    {
        var d1 = l1.Direction(); var d2 = l2.Direction();
        var cr = Vec2d.Cross(d1, d2);
        if (Math.Abs(cr) < 1e-9) return null;
        return l1.A + d1 * (Vec2d.Cross(l2.A - l1.A, d2) / cr);
    }

    /// <summary>Distance from the vertex to the farther end of a segment.</summary>
    private static double Reach(LineSeg2d l, Vec2d vx) => Math.Max(Vec2d.Distance(l.A, vx), Vec2d.Distance(l.B, vx));

    // ------------------------------------------------------------------ legacy labels

    /// <summary>
    /// Converts <see cref="SkConstraint.LabelOffset"/> (sketch-axes offset from the old label anchor: the mean of the old
    /// "dimension points") of sketches saved before <see cref="SkConstraint.LabelPlacement"/> so labels stay where they were.
    /// </summary>
    private void MigrateLegacyLabels()
    {
        foreach (var c in Constraints)
        {
            if (!c.IsDimension || c.LabelOffset.LengthSquared == 0) continue;
            try { if (c.LabelPlacement == null) SetDimensionLabel(c, LegacyLabelAnchor(c) + c.LabelOffset); }
            catch (Exception e) when (e is KeyNotFoundException or ArgumentException or InvalidOperationException or InvalidCastException or IndexOutOfRangeException) { }
            c.LabelOffset = Vec2d.Zero;
        }
    }

    private Vec2d LegacyLabelAnchor(SkConstraint c)
    {
        switch (c.Type)
        {
            case SkConstraintType.Radius:
            case SkConstraintType.Diameter:
                {
                    var cv = Curve(c.Refs[0]);
                    var center = Pos(cv.PointIds[0]);
                    var r = cv.Type == SkCurveType.Arc ? Vec2d.Distance(center, Pos(cv.PointIds[1])) : cv.Radius;
                    // Old points: centre and the rim at 45° (diameter: both rims at 45°/225°).
                    return c.Type == SkConstraintType.Radius ? center + Vec2d.FromAngle(Math.PI / 4, r / 2) : center;
                }
            case SkConstraintType.Angle:
                {
                    var (l1, l2) = AngleLines(c);
                    return (l1.A + l1.B + l2.A + l2.B) * 0.25;
                }
            default:
                {
                    var (a, b) = LinearPoints(c);
                    return (a + b) * 0.5;
                }
        }
    }
}

internal static class LineSegExtensions
{
    public static Vec2d Direction(this LineSeg2d l)
    {
        var d = (l.B - l.A).Normalized();
        return d.LengthSquared > 0.5 ? d : Vec2d.UnitX;
    }
}
