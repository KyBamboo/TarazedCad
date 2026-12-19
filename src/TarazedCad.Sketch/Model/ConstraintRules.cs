using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

/// <summary>Validation and normalisation of constraint references, and the initial <see cref="SkConstraint.Sense"/>.</summary>
internal static class ConstraintRules
{
    private static ArgumentException Bad(SkConstraintType t, string why) => new($"{t}: {why}");

    /// <summary>
    /// Validates the references of a constraint and returns them in canonical order (see <see cref="SkConstraint"/>).
    /// Circles, arcs and ellipses in point-based distance dimensions are replaced by their centre point.
    /// </summary>
    public static List<int> Normalize(SketchModel m, SkConstraintType type, int[] refs)
    {
        if (refs == null || refs.Length == 0) throw Bad(type, "select the geometry to constrain.");
        foreach (var r in refs)
            if (m.TryPoint(r) == null && m.TryCurve(r) == null) throw Bad(type, $"sketch entity {r} does not exist.");
        if (type != SkConstraintType.Fix && refs.Distinct().Count() != refs.Length) throw Bad(type, "the same entity was selected twice.");

        bool IsP(int id) => m.TryPoint(id) != null;
        SkCurve? C(int id) => m.TryCurve(id);
        bool IsLine(int id) => C(id)?.Type == SkCurveType.Line;
        bool IsCirc(int id) => C(id)?.Type is SkCurveType.Circle or SkCurveType.Arc;
        bool IsEll(int id) => C(id)?.Type == SkCurveType.Ellipse;
        bool HasCenter(int id) => C(id)?.HasCenter == true;
        int CenterOrPoint(int id) => IsP(id) ? id : HasCenter(id) ? C(id)!.PointIds[0] : -1;
        void Count(int n) { if (refs.Length != n) throw Bad(type, $"needs {n} reference(s), got {refs.Length}."); }

        switch (type)
        {
            case SkConstraintType.Coincident:
            case SkConstraintType.PointOnCurve:
                {
                    Count(2);
                    if (IsP(refs[0]) && IsP(refs[1]))
                    {
                        if (type == SkConstraintType.PointOnCurve) throw Bad(type, "select a point and a curve.");
                        return new() { refs[0], refs[1] };
                    }
                    int p = IsP(refs[0]) ? refs[0] : IsP(refs[1]) ? refs[1] : -1;
                    if (p < 0) throw Bad(type, "select a point and a curve (or two points).");
                    var c = C(p == refs[0] ? refs[1] : refs[0])!;
                    if (c.PointIds.Contains(p))
                    {
                        // Defining points that are not already on the curve (ellipse major-axis end) are still fine.
                        bool onCurveAlready = c.Type switch
                        {
                            SkCurveType.Line => true,
                            SkCurveType.Arc => true,
                            SkCurveType.Spline => true,
                            SkCurveType.Ellipse => c.PointIds.IndexOf(p) != 0,
                            _ => true,
                        };
                        if (onCurveAlready || c.PointIds[0] == p) throw Bad(type, "the point already belongs to that curve.");
                    }
                    return new() { p, c.Id };
                }
            case SkConstraintType.Horizontal:
            case SkConstraintType.Vertical:
                if (refs.Length == 1)
                {
                    if (IsLine(refs[0]) || IsEll(refs[0])) return new() { refs[0] };
                    throw Bad(type, "select a line, an ellipse or two points.");
                }
                Count(2);
                {
                    int a = CenterOrPoint(refs[0]), b = CenterOrPoint(refs[1]);
                    if (a < 0 || b < 0 || a == b) throw Bad(type, "select a line, an ellipse or two points.");
                    return new() { a, b };
                }
            case SkConstraintType.Parallel:
            case SkConstraintType.Perpendicular:
            case SkConstraintType.Collinear:
            case SkConstraintType.Angle:
                Count(2);
                if (!IsLine(refs[0]) || !IsLine(refs[1])) throw Bad(type, "select two lines.");
                return new() { refs[0], refs[1] };
            case SkConstraintType.Tangent:
                {
                    Count(2);
                    var a = C(refs[0]); var b = C(refs[1]);
                    if (a == null || b == null) throw Bad(type, "select two curves.");
                    if (a.Type == SkCurveType.Line && b.Type == SkCurveType.Line) throw Bad(type, "two lines cannot be tangent (use collinear).");
                    if (a.Type == SkCurveType.Spline || b.Type == SkCurveType.Spline)
                    {
                        if (SharedEndPoint(a, b) < 0) throw Bad(type, "a spline can only be made tangent at an end point it shares with the other curve.");
                    }
                    // Line first, then circular, then the rest: keeps the equation builders simple.
                    int Rank(SkCurve c) => c.Type switch { SkCurveType.Line => 0, SkCurveType.Circle or SkCurveType.Arc => 1, SkCurveType.Ellipse => 2, _ => 3 };
                    return Rank(a) <= Rank(b) ? new() { a.Id, b.Id } : new() { b.Id, a.Id };
                }
            case SkConstraintType.Equal:
                Count(2);
                if (IsLine(refs[0]) && IsLine(refs[1])) return new() { refs[0], refs[1] };
                if (IsCirc(refs[0]) && IsCirc(refs[1])) return new() { refs[0], refs[1] };
                if (IsEll(refs[0]) && IsEll(refs[1])) return new() { refs[0], refs[1] };
                throw Bad(type, "select two lines, two circles/arcs or two ellipses.");
            case SkConstraintType.Concentric:
                Count(2);
                if (HasCenter(refs[0]) && HasCenter(refs[1])) return new() { refs[0], refs[1] };
                if (IsP(refs[0]) && HasCenter(refs[1])) { if (C(refs[1])!.PointIds[0] == refs[0]) throw Bad(type, "that point is already the centre."); return new() { refs[0], refs[1] }; }
                if (IsP(refs[1]) && HasCenter(refs[0])) { if (C(refs[0])!.PointIds[0] == refs[1]) throw Bad(type, "that point is already the centre."); return new() { refs[1], refs[0] }; }
                throw Bad(type, "select two circles/arcs/ellipses, or a point and one.");
            case SkConstraintType.Midpoint:
                {
                    Count(2);
                    int p = IsP(refs[0]) ? refs[0] : IsP(refs[1]) ? refs[1] : -1;
                    int c = p == refs[0] ? refs[1] : refs[0];
                    if (p < 0 || !(IsLine(c) || C(c)?.Type == SkCurveType.Arc)) throw Bad(type, "select a point and a line or arc.");
                    var cc = C(c)!;
                    if (cc.StartPointId == p || cc.EndPointId == p) throw Bad(type, "an end point cannot be the midpoint.");
                    return new() { p, c };
                }
            case SkConstraintType.Symmetric:
                {
                    Count(3);
                    // The symmetry line is the last line selected.
                    int axis = IsLine(refs[2]) ? refs[2] : -1;
                    if (axis < 0) throw Bad(type, "select two entities and then the symmetry line.");
                    int a = refs[0], b = refs[1];
                    if (IsP(a) && IsP(b)) return new() { a, b, axis };
                    if (IsLine(a) && IsLine(b)) return new() { a, b, axis };
                    if (IsCirc(a) && IsCirc(b)) return new() { a, b, axis };
                    throw Bad(type, "select two points, two lines or two circles/arcs, then the symmetry line.");
                }
            case SkConstraintType.Fix:
                return refs.Distinct().ToList();
            case SkConstraintType.Distance:
                if (refs.Length == 1)
                {
                    if (IsLine(refs[0])) return new() { refs[0] };
                    throw Bad(type, "select a line, two points, a point and a line, or two lines.");
                }
                Count(2);
                {
                    if (IsLine(refs[0]) && IsLine(refs[1])) return new() { refs[0], refs[1] };
                    // Two concentric circles/arcs (a ring or a tube wall): the radial distance between them, as in
                    // Fusion. Non-concentric circles fall through to centre-to-centre below.
                    if (IsCirc(refs[0]) && IsCirc(refs[1]) && Concentric(m, C(refs[0])!, C(refs[1])!)) return new() { refs[0], refs[1] };
                    int a = CenterOrPoint(refs[0]), b = CenterOrPoint(refs[1]);
                    if (a >= 0 && b >= 0) { if (a == b) throw Bad(type, "the two points are the same."); return new() { a, b }; }
                    if (a >= 0 && IsLine(refs[1])) return new() { a, refs[1] };
                    if (b >= 0 && IsLine(refs[0])) return new() { b, refs[0] };
                    throw Bad(type, "select a line, two points, a point and a line, or two lines.");
                }
            case SkConstraintType.HorizontalDistance:
            case SkConstraintType.VerticalDistance:
                if (refs.Length == 1)
                {
                    if (IsLine(refs[0])) return new() { refs[0] };
                    throw Bad(type, "select a line or two points.");
                }
                Count(2);
                {
                    int a = CenterOrPoint(refs[0]), b = CenterOrPoint(refs[1]);
                    if (a < 0 || b < 0 || a == b) throw Bad(type, "select a line or two points.");
                    return new() { a, b };
                }
            case SkConstraintType.Radius:
            case SkConstraintType.Diameter:
                Count(1);
                if (IsCirc(refs[0]) || IsEll(refs[0])) return new() { refs[0] };
                throw Bad(type, "select a circle, arc or ellipse.");
        }
        throw Bad(type, "unsupported constraint type.");
    }

    /// <summary>
    /// True when two circles/arcs share their centre: the same centre point, or centres at the same place (within a
    /// millionth of the larger radius).
    /// </summary>
    public static bool Concentric(SketchModel m, SkCurve a, SkCurve b)
    {
        if (a.PointIds[0] == b.PointIds[0]) return true;
        var tol = 1e-6 * Math.Max(1, Math.Max(m.CurveRadius(a), m.CurveRadius(b)));
        return Vec2d.Distance(m.Point(a.PointIds[0]).Position, m.Point(b.PointIds[0]).Position) <= tol;
    }

    /// <summary>True when a distance dimension's two references are circles/arcs (the concentric radial distance).</summary>
    public static bool IsRadialDistance(SketchModel m, IReadOnlyList<int> r) =>
        r.Count == 2 && m.TryCurve(r[0])?.Type is SkCurveType.Circle or SkCurveType.Arc
                     && m.TryCurve(r[1])?.Type is SkCurveType.Circle or SkCurveType.Arc;

    /// <summary>Point id shared by the end points of two curves, or -1.</summary>
    public static int SharedEndPoint(SkCurve a, SkCurve b)
    {
        int[] Ends(SkCurve c) => c.HasEnds ? new[] { c.StartPointId, c.EndPointId } : Array.Empty<int>();
        foreach (var p in Ends(a)) if (Ends(b).Contains(p)) return p;
        return -1;
    }

    /// <summary>Sense captured from the current geometry (see <see cref="SkConstraint.Sense"/>).</summary>
    public static int InitialSense(SketchModel m, SkConstraint c)
    {
        try { return ComputeSense(m, c); }
        catch (Exception e) when (e is KeyNotFoundException or ArgumentException or InvalidOperationException) { return 0; }
    }

    internal static int Sign(double v) => v < 0 ? -1 : 1;

    internal static int ComputeSense(SketchModel m, SkConstraint c)
    {
        Vec2d P(int id) => m.Point(id).Position;
        var r = c.Refs;
        switch (c.Type)
        {
            case SkConstraintType.Tangent:
                {
                    var a = m.Curve(r[0]); var b = m.Curve(r[1]);
                    if (a.Type == SkCurveType.Line && b.Type is SkCurveType.Circle or SkCurveType.Arc or SkCurveType.Ellipse)
                    {
                        var A = P(a.PointIds[0]); var d = (P(a.PointIds[1]) - A).Normalized();
                        return Sign(Vec2d.Cross(d, P(b.PointIds[0]) - A));
                    }
                    if (a.Type is SkCurveType.Circle or SkCurveType.Arc && b.Type is SkCurveType.Circle or SkCurveType.Arc)
                    {
                        double ra = m.CurveRadius(a), rb = m.CurveRadius(b);
                        var d = Vec2d.Distance(P(a.PointIds[0]), P(b.PointIds[0]));
                        if (Math.Abs(d - (ra + rb)) <= Math.Abs(d - Math.Abs(ra - rb))) return 1;
                        return ra >= rb ? 2 : -2;
                    }
                    return 0;
                }
            case SkConstraintType.Distance:
                // Concentric circles: which one is larger (the gap is measured outward from the first).
                if (IsRadialDistance(m, r)) return Sign(m.CurveRadius(m.Curve(r[1])) - m.CurveRadius(m.Curve(r[0])));
                if (r.Count == 2 && m.IsCurve(r[1]))
                {
                    var l = m.Curve(r[1]);
                    var A = P(l.PointIds[0]); var d = (P(l.PointIds[1]) - A).Normalized();
                    Vec2d q;
                    if (m.IsPoint(r[0])) q = P(r[0]);
                    else { var l0 = m.Curve(r[0]); q = (P(l0.PointIds[0]) + P(l0.PointIds[1])) * 0.5; }
                    return Sign(Vec2d.Cross(d, q - A));
                }
                return 0;
            case SkConstraintType.HorizontalDistance:
            case SkConstraintType.VerticalDistance:
                {
                    Vec2d a, b;
                    if (r.Count == 1) { var l = m.Curve(r[0]); a = P(l.PointIds[0]); b = P(l.PointIds[1]); }
                    else { a = P(r[0]); b = P(r[1]); }
                    return Sign(c.Type == SkConstraintType.HorizontalDistance ? b.X - a.X : b.Y - a.Y);
                }
            case SkConstraintType.Angle:
                {
                    var l0 = m.Curve(r[0]); var l1 = m.Curve(r[1]);
                    var d0 = P(l0.PointIds[1]) - P(l0.PointIds[0]); var d1 = P(l1.PointIds[1]) - P(l1.PointIds[0]);
                    return Sign(Vec2d.Cross(d0, d1));
                }
            case SkConstraintType.Symmetric:
                {
                    var a = m.TryCurve(r[0]); var b = m.TryCurve(r[1]);
                    if (a?.Type != SkCurveType.Line || b?.Type != SkCurveType.Line) return 0;
                    var ax = m.Curve(r[2]);
                    var A = P(ax.PointIds[0]); var n = (P(ax.PointIds[1]) - A).Normalized().Perp();
                    Vec2d Mir(Vec2d p) => p - n * (2 * Vec2d.Dot(p - A, n));
                    var a0 = Mir(P(a.PointIds[0])); var a1 = Mir(P(a.PointIds[1]));
                    var b0 = P(b.PointIds[0]); var b1 = P(b.PointIds[1]);
                    var same = Vec2d.Distance(a0, b0) + Vec2d.Distance(a1, b1);
                    var cross = Vec2d.Distance(a0, b1) + Vec2d.Distance(a1, b0);
                    return same <= cross ? 1 : -1;
                }
        }
        return 0;
    }
}
