using System.Text.Json;
using System.Text.Json.Serialization;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

/// <summary>
/// Parametric 2D sketch: points, curves, geometric constraints and dimensions, plus the solver,
/// profile detection and editing tools. All ids (points, curves, constraints) share one id space
/// allocated from <see cref="NextId"/>, so an id identifies exactly one entity and ids stay stable across
/// edits and serialisation. Units: millimetres and radians.
/// </summary>
public sealed partial class SketchModel
{
    public List<SkPoint> Points { get; set; } = new();
    public List<SkCurve> Curves { get; set; } = new();
    public List<SkConstraint> Constraints { get; set; } = new();
    /// <summary>Next id to hand out. Always greater than every id in use.</summary>
    public int NextId { get; set; } = 1;

    // ------------------------------------------------------------------ lookup

    // Lazily built id → entity dictionary for one list. It is rebuilt when the list instance, its count or the model
    // version differs from when it was built; the public lists may be replaced or edited directly by callers.
    private sealed class IdIndex<T> where T : class
    {
        public List<T>? List; public int Count = -1; public int Version = -1;
        public readonly Dictionary<int, T> Map = new();
    }

    private readonly IdIndex<SkPoint> _pointIdx = new();
    private readonly IdIndex<SkCurve> _curveIdx = new();
    private readonly IdIndex<SkConstraint> _consIdx = new();
    private int _version;

    /// <summary>Invalidates id lookups and cached analysis. Called by every mutating method; call it after editing the lists directly.</summary>
    public void Touch() { _version++; _analysisCache = null; }

    private T? Lookup<T>(IdIndex<T> idx, List<T> list, int id, Func<T, int> getId) where T : class
    {
        if (!ReferenceEquals(idx.List, list) || idx.Count != list.Count || idx.Version != _version)
        {
            idx.Map.Clear();
            foreach (var e in list) idx.Map[getId(e)] = e;
            idx.List = list; idx.Count = list.Count; idx.Version = _version;
        }
        if (idx.Map.TryGetValue(id, out var v) && getId(v) == id) return v;
        // Lists edited in place with the same count: fall back to a scan and rebuild next time.
        foreach (var e in list) if (getId(e) == id) { idx.Version = -1; return e; }
        return null;
    }

    internal SkPoint? TryPoint(int id) => Lookup(_pointIdx, Points, id, p => p.Id);
    internal SkCurve? TryCurve(int id) => Lookup(_curveIdx, Curves, id, c => c.Id);
    internal SkConstraint? TryConstraint(int id) => Lookup(_consIdx, Constraints, id, c => c.Id);

    public SkPoint Point(int id) => TryPoint(id) ?? throw new KeyNotFoundException($"Sketch point {id} does not exist.");
    public SkCurve Curve(int id) => TryCurve(id) ?? throw new KeyNotFoundException($"Sketch curve {id} does not exist.");
    public SkConstraint Constraint(int id) => TryConstraint(id) ?? throw new KeyNotFoundException($"Sketch constraint {id} does not exist.");
    public bool Exists(int id) => TryPoint(id) != null || TryCurve(id) != null || TryConstraint(id) != null || TryText(id) != null;
    public bool IsPoint(int id) => TryPoint(id) != null;
    public bool IsCurve(int id) => TryCurve(id) != null;
    public bool IsConstraint(int id) => TryConstraint(id) != null;

    private int NewId()
    {
        // Guard against lists edited directly with ids at or above NextId.
        if (_version != _maxIdVersion)
        {
            int max = 0;
            foreach (var p in Points) max = Math.Max(max, p.Id);
            foreach (var c in Curves) max = Math.Max(max, c.Id);
            foreach (var c in Constraints) max = Math.Max(max, c.Id);
            foreach (var t in Texts) max = Math.Max(max, t.Id);
            if (NextId <= max) NextId = max + 1;
            _maxIdVersion = _version;
        }
        // Touch below bumps the version to exactly this value, so consecutive NewId calls skip the scan; any other
        // mutation in between bumps it further and re-enables the scan.
        _maxIdVersion = _version + 1;
        Touch();
        return NextId++;
    }
    private int _maxIdVersion = -1;

    // ------------------------------------------------------------------ creation

    public int AddPoint(Vec2d p, bool isFixed = false)
    {
        var id = NewId();
        Points.Add(new SkPoint { Id = id, X = p.X, Y = p.Y, Fixed = isFixed });
        return id;
    }

    public int AddLine(Vec2d a, Vec2d b, bool construction = false) => AddLine(AddPoint(a), AddPoint(b), construction);

    public int AddLine(int pointA, int pointB, bool construction = false)
    {
        Point(pointA); Point(pointB);
        if (pointA == pointB) throw new ArgumentException("A line needs two different points.");
        var id = NewId();
        Curves.Add(new SkCurve { Id = id, Type = SkCurveType.Line, PointIds = new() { pointA, pointB }, Construction = construction });
        return id;
    }

    public int AddCircle(Vec2d center, double radius, bool construction = false)
    {
        if (!(radius > 0)) throw new ArgumentException("Circle radius must be positive.");
        var c = AddPoint(center);
        return AddCircle(c, radius, construction);
    }

    /// <summary>Adds a circle around an existing centre point.</summary>
    public int AddCircle(int centerPoint, double radius, bool construction = false)
    {
        Point(centerPoint);
        if (!(radius > 0)) throw new ArgumentException("Circle radius must be positive.");
        var id = NewId();
        Curves.Add(new SkCurve { Id = id, Type = SkCurveType.Circle, PointIds = new() { centerPoint }, Radius = radius, Construction = construction });
        return id;
    }

    /// <summary>Centre-point arc from <paramref name="start"/> to <paramref name="end"/> (end is projected onto the start radius).</summary>
    public int AddArc(Vec2d center, Vec2d start, Vec2d end, bool ccw = true, bool construction = false)
    {
        var r = Vec2d.Distance(center, start);
        if (!(r > 0)) throw new ArgumentException("Arc start must differ from its centre.");
        var dir = (end - center).Normalized();
        if (dir.LengthSquared == 0) dir = (start - center).Normalized();
        var e = center + dir * r;
        return AddArc(AddPoint(center), AddPoint(start), AddPoint(e), ccw, construction);
    }

    /// <summary>Arc on existing points [centre, start, end].</summary>
    public int AddArc(int center, int start, int end, bool ccw = true, bool construction = false)
    {
        Point(center); Point(start); Point(end);
        if (center == start || center == end) throw new ArgumentException("Arc end points must differ from its centre.");
        var id = NewId();
        var r = Vec2d.Distance(Point(center).Position, Point(start).Position);
        Curves.Add(new SkCurve { Id = id, Type = SkCurveType.Arc, PointIds = new() { center, start, end }, Ccw = ccw, Radius = r, Construction = construction });
        return id;
    }

    public int AddArcThreePoint(Vec2d start, Vec2d mid, Vec2d end, bool construction = false)
    {
        var arc = ArcSeg2d.FromThreePoints(start, mid, end) ?? throw new ArgumentException("Three-point arc points are collinear.");
        return AddArc(AddPoint(arc.Center), AddPoint(start), AddPoint(end), arc.Sweep > 0, construction);
    }

    public int AddEllipse(Vec2d center, Vec2d majorAxisEnd, double minorRadius, bool construction = false)
    {
        if (!(minorRadius > 0) || Vec2d.Distance(center, majorAxisEnd) <= 0) throw new ArgumentException("Ellipse radii must be positive.");
        var id0 = AddPoint(center); var id1 = AddPoint(majorAxisEnd);
        var id = NewId();
        Curves.Add(new SkCurve { Id = id, Type = SkCurveType.Ellipse, PointIds = new() { id0, id1 }, MinorRadius = minorRadius, Radius = Vec2d.Distance(center, majorAxisEnd), Construction = construction });
        return id;
    }

    /// <summary>
    /// Elliptical arc (extension of the ellipse layout: [centre, majorAxisEnd, start, end] with <see cref="SkCurve.Ccw"/>).
    /// Start and end are projected onto the ellipse.
    /// </summary>
    public int AddEllipticalArc(Vec2d center, Vec2d majorAxisEnd, double minorRadius, Vec2d start, Vec2d end, bool ccw = true, bool construction = false)
    {
        var a = Vec2d.Distance(center, majorAxisEnd);
        if (!(minorRadius > 0) || a <= 0) throw new ArgumentException("Ellipse radii must be positive.");
        var e = new EllipseSeg2d(center, a, minorRadius, (majorAxisEnd - center).Angle);
        var s = e.PointAt(CurveMath.EllipseParamOf(e, start) / MathX.TwoPi);
        var t = e.PointAt(CurveMath.EllipseParamOf(e, end) / MathX.TwoPi);
        var ids = new List<int> { AddPoint(center), AddPoint(majorAxisEnd), AddPoint(s), AddPoint(t) };
        var id = NewId();
        Curves.Add(new SkCurve { Id = id, Type = SkCurveType.Ellipse, PointIds = ids, MinorRadius = minorRadius, Radius = a, Ccw = ccw, Construction = construction });
        return id;
    }

    public int AddSpline(IReadOnlyList<Vec2d> fitPoints, bool construction = false)
    {
        if (fitPoints.Count < 2) throw new ArgumentException("A spline needs at least two fit points.");
        var ids = new List<int>();
        for (int i = 0; i < fitPoints.Count; i++)
        {
            // A closed spline repeats its first point id.
            if (i == fitPoints.Count - 1 && i >= 3 && fitPoints[i].ApproxEquals(fitPoints[0], 1e-9)) ids.Add(ids[0]);
            else ids.Add(AddPoint(fitPoints[i]));
        }
        return AddSpline(ids, construction);
    }

    /// <summary>Spline through existing fit points.</summary>
    public int AddSpline(List<int> fitPointIds, bool construction = false)
    {
        if (fitPointIds.Count < 2) throw new ArgumentException("A spline needs at least two fit points.");
        foreach (var p in fitPointIds) Point(p);
        var id = NewId();
        Curves.Add(new SkCurve { Id = id, Type = SkCurveType.Spline, PointIds = new(fitPointIds), Construction = construction });
        return id;
    }

    /// <summary>
    /// Control-point (NURBS) spline, exact: new points at the control points (a closed spline — first and last control
    /// points equal — shares its end point). The knot vector must be clamped; it is normalised to [0, 1].
    /// </summary>
    public int AddControlPointSpline(SplineSeg2d spline, bool construction = false)
    {
        var cps = spline.ControlPoints;
        var ids = new List<int>(cps.Count);
        var size = Math.Max(1e-9, spline.Bounds().Size.Length);
        for (int i = 0; i < cps.Count; i++)
        {
            if (i == cps.Count - 1 && i >= 2 && cps[i].ApproxEquals(cps[0], 1e-12 * size)) ids.Add(ids[0]);
            else ids.Add(AddPoint(cps[i]));
        }
        return AddControlPointSpline(ids, spline.Degree, spline.Knots, spline.Weights.Count == cps.Count ? spline.Weights : null, construction);
    }

    /// <summary>Control-point spline on existing points (see <see cref="SkNurbs"/>).</summary>
    public int AddControlPointSpline(List<int> controlPointIds, int degree, IReadOnlyList<double> knots, IReadOnlyList<double>? weights = null, bool construction = false)
    {
        var nurbs = MakeNurbs(controlPointIds.Count, degree, knots, weights);
        foreach (var p in controlPointIds) Point(p);
        var id = NewId();
        Curves.Add(new SkCurve { Id = id, Type = SkCurveType.Spline, PointIds = new(controlPointIds), Construction = construction, Nurbs = nurbs });
        return id;
    }

    /// <summary>
    /// Validates a NURBS definition (count + degree + 1 knots, non-decreasing, clamped: the first and last degree + 1
    /// knots equal) and normalises the knots to [0, 1]. Weights that are all equal are dropped, since a uniform weight
    /// gives the same curve as a non-rational spline.
    /// </summary>
    internal static SkNurbs MakeNurbs(int count, int degree, IReadOnlyList<double> knots, IReadOnlyList<double>? weights)
    {
        if (degree < 1 || count < degree + 1) throw new ArgumentException($"A degree {degree} spline needs at least {degree + 1} control points.");
        if (knots.Count != count + degree + 1) throw new ArgumentException($"Knot count {knots.Count} does not match {count} control points of degree {degree}.");
        for (int i = 1; i < knots.Count; i++) if (!(knots[i] >= knots[i - 1])) throw new ArgumentException("Knots must be non-decreasing.");
        double a = knots[0], b = knots[^1];
        if (!(b > a)) throw new ArgumentException("Empty knot range.");
        for (int i = 0; i <= degree; i++)
            if (Math.Abs(knots[i] - a) > 1e-12 * (b - a) || Math.Abs(knots[^(i + 1)] - b) > 1e-12 * (b - a)) throw new ArgumentException("The knot vector must be clamped.");
        var norm = knots.Select(k => (k - a) / (b - a)).ToList();
        for (int i = 0; i <= degree; i++) { norm[i] = 0; norm[^(i + 1)] = 1; }
        var w = new List<double>();
        if (weights != null && weights.Count == count && weights.Any(x => Math.Abs(x - weights[0]) > 1e-15 * Math.Abs(weights[0])))
        {
            if (weights.Any(x => !(x > 0))) throw new ArgumentException("Spline weights must be positive.");
            w.AddRange(weights);
        }
        return new SkNurbs { Degree = degree, Knots = norm, Weights = w };
    }

    /// <summary>Axis-aligned rectangle: 4 lines sharing corner points, horizontal/vertical constraints. Returns [bottom, right, top, left] (first line starts at <paramref name="corner1"/>).</summary>
    public List<int> AddRectangle(Vec2d corner1, Vec2d corner2)
    {
        var p0 = AddPoint(corner1); var p1 = AddPoint(new Vec2d(corner2.X, corner1.Y));
        var p2 = AddPoint(corner2); var p3 = AddPoint(new Vec2d(corner1.X, corner2.Y));
        var l0 = AddLine(p0, p1); var l1 = AddLine(p1, p2); var l2 = AddLine(p2, p3); var l3 = AddLine(p3, p0);
        AddConstraint(SkConstraintType.Horizontal, l0); AddConstraint(SkConstraintType.Horizontal, l2);
        AddConstraint(SkConstraintType.Vertical, l1); AddConstraint(SkConstraintType.Vertical, l3);
        return new() { l0, l1, l2, l3 };
    }

    /// <summary>Centre rectangle: the 4 edge lines, then two construction diagonals whose midpoint is the centre point.</summary>
    public List<int> AddCenterRectangle(Vec2d center, Vec2d corner)
    {
        var d = corner - center;
        var ids = AddRectangle(center - d, corner);
        var c = AddPoint(center);
        var pts = ids.Select(l => Curve(l).PointIds[0]).ToList();
        var d0 = AddLine(pts[0], pts[2], true); var d1 = AddLine(pts[1], pts[3], true);
        AddConstraint(SkConstraintType.Midpoint, c, d0);
        ids.Add(d0); ids.Add(d1);
        return ids;
    }

    /// <summary>Rotated rectangle from an edge (p0→p1) and a point giving the height. Perpendicular + parallel constraints.</summary>
    public List<int> AddThreePointRectangle(Vec2d p0, Vec2d p1, Vec2d p2)
    {
        var e = p1 - p0;
        if (e.Length <= 0) throw new ArgumentException("Rectangle edge has zero length.");
        var n = e.Normalized().Perp();
        var h = Vec2d.Dot(p2 - p1, n);
        if (Math.Abs(h) <= 1e-12) throw new ArgumentException("Rectangle has zero height.");
        var a = AddPoint(p0); var b = AddPoint(p1); var c = AddPoint(p1 + n * h); var d = AddPoint(p0 + n * h);
        var l0 = AddLine(a, b); var l1 = AddLine(b, c); var l2 = AddLine(c, d); var l3 = AddLine(d, a);
        AddConstraint(SkConstraintType.Perpendicular, l0, l1);
        AddConstraint(SkConstraintType.Parallel, l0, l2);
        AddConstraint(SkConstraintType.Parallel, l1, l3);
        return new() { l0, l1, l2, l3 };
    }

    /// <summary>
    /// Regular polygon. Inscribed: vertices on a construction circle through <paramref name="vertex"/>, equal sides.
    /// Circumscribed: <paramref name="vertex"/> is an edge midpoint; edges tangent to a construction incircle and vertices on a
    /// concentric construction circumcircle. Returns the edge lines followed by the construction circle id(s).
    /// </summary>
    public List<int> AddPolygon(Vec2d center, Vec2d vertex, int sides, bool inscribed = true)
    {
        if (sides < 3) throw new ArgumentException("A polygon needs at least 3 sides.");
        var r0 = Vec2d.Distance(center, vertex);
        if (r0 <= 0) throw new ArgumentException("Polygon size is zero.");
        // Circumscribed: r0 is the apothem (centre to edge midpoint), so the vertex radius is r0 / cos(π/n) and the
        // vertices are rotated back half a sector so that an edge midpoint lands on the given point.
        double rot = (vertex - center).Angle, R = r0;
        if (!inscribed) { R = r0 / Math.Cos(Math.PI / sides); rot -= Math.PI / sides; }
        var cp = AddPoint(center);
        var pts = new List<int>();
        for (int i = 0; i < sides; i++) pts.Add(AddPoint(center + Vec2d.FromAngle(rot + MathX.TwoPi * i / sides, R)));
        var lines = new List<int>();
        for (int i = 0; i < sides; i++) lines.Add(AddLine(pts[i], pts[(i + 1) % sides]));
        if (inscribed)
        {
            var circ = AddCircle(cp, R, true);
            foreach (var p in pts) AddConstraint(SkConstraintType.PointOnCurve, p, circ);
            for (int i = 1; i < sides; i++) AddConstraint(SkConstraintType.Equal, lines[0], lines[i]);
            lines.Add(circ);
        }
        else
        {
            var inner = AddCircle(cp, r0, true);
            var outer = AddCircle(cp, R, true);
            foreach (var l in lines) AddConstraint(SkConstraintType.Tangent, l, inner);
            foreach (var p in pts) AddConstraint(SkConstraintType.PointOnCurve, p, outer);
            lines.Add(inner); lines.Add(outer);
        }
        return lines;
    }

    /// <summary>
    /// Centre-to-centre slot. Returns [line c1→c2 side, end arc at c2, line back, end arc at c1, construction centre line].
    /// Tangent constraints at the four joints and equal arcs; DOF = 5 (two centres and the width).
    /// </summary>
    public List<int> AddSlot(Vec2d c1, Vec2d c2, double width)
    {
        var len = Vec2d.Distance(c1, c2);
        if (len <= 0 || !(width > 0)) throw new ArgumentException("Slot needs distinct centres and a positive width.");
        var dir = (c2 - c1) / len; var n = dir.Perp(); var r = width / 2;
        var pc1 = AddPoint(c1); var pc2 = AddPoint(c2);
        var p0 = AddPoint(c1 - n * r); var p1 = AddPoint(c2 - n * r); var p2 = AddPoint(c2 + n * r); var p3 = AddPoint(c1 + n * r);
        var l0 = AddLine(p0, p1);
        var a2 = AddArc(pc2, p1, p2, true);
        var l1 = AddLine(p2, p3);
        var a1 = AddArc(pc1, p3, p0, true);
        var cl = AddLine(pc1, pc2, true);
        AddConstraint(SkConstraintType.Tangent, l0, a2);
        AddConstraint(SkConstraintType.Tangent, a2, l1);
        AddConstraint(SkConstraintType.Tangent, l1, a1);
        AddConstraint(SkConstraintType.Tangent, a1, l0);
        AddConstraint(SkConstraintType.Equal, a1, a2);
        return new() { l0, a2, l1, a1, cl };
    }

    // ------------------------------------------------------------------ constraints

    /// <summary>
    /// Whether a constraint of <paramref name="type"/> can be added to these entities (in selection order), by the same
    /// rules <see cref="AddConstraint"/> applies; <paramref name="why"/> is the reason when it cannot.
    /// </summary>
    public bool CanConstrain(SkConstraintType type, IReadOnlyList<int> refs, out string? why)
    {
        try { ConstraintRules.Normalize(this, type, refs.ToArray()); why = null; return true; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { why = e.Message; return false; }
    }

    /// <summary>
    /// Adds a geometric constraint (or a dimension holding the current measured value). References are validated and
    /// normalised (e.g. point first for point/curve pairs). Throws <see cref="ArgumentException"/> for invalid combinations.
    /// </summary>
    public int AddConstraint(SkConstraintType type, params int[] refs)
    {
        var norm = ConstraintRules.Normalize(this, type, refs);
        var c = new SkConstraint { Type = type, Refs = norm };
        c.Sense = ConstraintRules.InitialSense(this, c);
        if (c.IsDimension)
        {
            c.Value = MeasureDimension(c);
            c.Expression = FormatDimension(c.Type, c.Value);
        }
        c.Id = NewId();
        Constraints.Add(c);
        return c.Id;
    }

    /// <summary>Adds a driving dimension with the given expression (e.g. "25 mm", "30 deg", "width/2").</summary>
    public int AddDimension(SkConstraintType type, string expression, params int[] refs)
    {
        if (type < SkConstraintType.Distance) throw new ArgumentException($"{type} is not a dimension type.");
        var norm = ConstraintRules.Normalize(this, type, refs);
        var c = new SkConstraint { Type = type, Refs = norm, Expression = expression };
        c.Sense = ConstraintRules.InitialSense(this, c);
        c.Value = MeasureDimension(c);
        c.Id = NewId();
        Constraints.Add(c);
        return c.Id;
    }

    internal static string FormatDimension(SkConstraintType type, double value) => type == SkConstraintType.Angle
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{MathX.Deg(value):G10} deg")
        : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{value:G10} mm");

    // ------------------------------------------------------------------ deletion

    /// <summary>
    /// Deletes a point, curve or constraint. Deleting a curve also removes its points not used by any other curve and every
    /// constraint referencing a removed entity. Deleting a point removes the curves built on it.
    /// </summary>
    public void Delete(int id)
    {
        var removedEntities = new HashSet<int>();
        if (TryConstraint(id) is { } con) { Constraints.Remove(con); Touch(); return; }
        if (TryText(id) is { } txt) DeleteTextInternal(txt, removedEntities);
        else if (TextOwning(id) is { } owner && owner.CurveIds.Contains(id)) DeleteTextInternal(owner, removedEntities); // a frame edge stands for its text
        else if (TryCurve(id) is { } crv) DeleteCurveInternal(crv, removedEntities);
        else if (TryPoint(id) is { } pt)
        {
            foreach (var c in Curves.Where(c => c.PointIds.Contains(pt.Id)).ToList()) DeleteCurveInternal(c, removedEntities);
            if (Points.Remove(pt)) removedEntities.Add(pt.Id);
        }
        else throw new KeyNotFoundException($"Sketch entity {id} does not exist.");
        DeleteTextsReferencing(removedEntities);
        Constraints.RemoveAll(c => c.Refs.Any(removedEntities.Contains));
        Touch();
    }

    private void DeleteCurveInternal(SkCurve crv, HashSet<int> removed)
    {
        if (!Curves.Remove(crv)) return;
        removed.Add(crv.Id);
        foreach (var pid in crv.PointIds.Distinct())
        {
            if (Curves.Any(c => c.PointIds.Contains(pid))) continue;
            var p = Points.FirstOrDefault(q => q.Id == pid);
            if (p != null) { Points.Remove(p); removed.Add(pid); }
        }
        Touch();
    }

    /// <summary>Removes points used by no curve and referenced by no constraint (housekeeping after editing tools).</summary>
    internal void RemoveUnusedPoint(int pid)
    {
        if (Curves.Any(c => c.PointIds.Contains(pid))) return;
        if (Constraints.Any(c => c.Refs.Contains(pid))) return;
        var p = TryPoint(pid);
        if (p != null) { Points.Remove(p); Touch(); }
    }

    // ------------------------------------------------------------------ geometry

    /// <summary>Radius of a circle/arc (arcs: |start − centre|).</summary>
    public double CurveRadius(SkCurve c) => c.Type == SkCurveType.Arc
        ? Vec2d.Distance(Point(c.PointIds[0]).Position, Point(c.PointIds[1]).Position) : c.Radius;

    public Curve2d ToCurve2d(int curveId) => ToCurve2d(Curve(curveId));

    public Curve2d ToCurve2d(SkCurve c)
    {
        Vec2d P(int i) => Point(c.PointIds[i]).Position;
        switch (c.Type)
        {
            case SkCurveType.Line: return new LineSeg2d(P(0), P(1));
            case SkCurveType.Circle: return new CircleSeg2d(P(0), c.Radius);
            case SkCurveType.Arc: return ArcSeg2d.FromCenterStartEnd(P(0), P(1), P(2), c.Ccw);
            case SkCurveType.Ellipse:
                {
                    var center = P(0); var v = P(1) - center;
                    var full = new EllipseSeg2d(center, v.Length, c.MinorRadius, v.Angle);
                    if (c.PointIds.Count < 4) return full;
                    // Elliptical arc: parametric angles of the start and end points; counter-clockwise sweep in
                    // (0, 2π] (coincident ends mean a full turn), made negative for a clockwise arc.
                    var t0 = CurveMath.EllipseParamOf(full, P(2)); var t1 = CurveMath.EllipseParamOf(full, P(3));
                    var sweep = MathX.WrapAngle(t1 - t0);
                    if (sweep < 1e-12) sweep = MathX.TwoPi;
                    if (!c.Ccw) sweep -= MathX.TwoPi;
                    return new EllipseSeg2d(center, v.Length, c.MinorRadius, v.Angle, t0, sweep);
                }
            case SkCurveType.Spline:
                {
                    var fit = c.PointIds.Select(id => Point(id).Position).ToList();
                    if (c.Nurbs is { } nb)
                    {
                        if (nb.Knots.Count != fit.Count + nb.Degree + 1 || fit.Count < nb.Degree + 1)
                            throw new InvalidOperationException($"Spline {c.Id} has an invalid control-point definition.");
                        return new SplineSeg2d(fit, nb.Degree, new List<double>(nb.Knots), nb.Weights.Count == fit.Count ? new List<double>(nb.Weights) : null);
                    }
                    if (fit.Count < 2) throw new InvalidOperationException($"Spline {c.Id} has fewer than two fit points.");
                    return SplineSeg2d.Interpolate(fit);
                }
            default: throw new InvalidOperationException($"Unknown curve type {c.Type}.");
        }
    }

    /// <summary>Non-construction curves (the input to profile detection).</summary>
    public IEnumerable<(int CurveId, Curve2d Curve)> ProfileCurves()
    {
        foreach (var c in Curves)
        {
            if (c.Construction) continue;
            Curve2d g;
            try { g = ToCurve2d(c); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException) { continue; }
            yield return (c.Id, g);
        }
        foreach (var tc in TextProfileCurves()) yield return tc;
    }

    /// <summary>Axis-aligned bounds of all points and curves.</summary>
    /// <remarks>
    /// Conservative: circles, arcs and ellipses add the full square of their largest radius, and splines are bounded by
    /// their points only. The solver uses the diagonal of this box as its length scale.
    /// </remarks>
    public Box2d Bounds()
    {
        var b = Box2d.Empty;
        foreach (var p in Points) b.Add(p.Position);
        foreach (var c in Curves)
            if (c.Type is SkCurveType.Circle or SkCurveType.Arc or SkCurveType.Ellipse)
            {
                var ctr = Point(c.PointIds[0]).Position;
                var r = c.Type == SkCurveType.Ellipse ? Math.Max(c.MinorRadius, Vec2d.Distance(ctr, Point(c.PointIds[1]).Position)) : CurveRadius(c);
                b.Add(ctr - new Vec2d(r, r)); b.Add(ctr + new Vec2d(r, r));
            }
        return b;
    }

    // ------------------------------------------------------------------ serialisation

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter(), new Vec2dJsonConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(new SketchDto { Points = Points, Curves = Curves, Constraints = Constraints, Texts = Texts.Count > 0 ? Texts : null, NextId = NextId }, JsonOpts);

    public static SketchModel FromJson(string json)
    {
        var dto = JsonSerializer.Deserialize<SketchDto>(json, JsonOpts) ?? throw new JsonException("Empty sketch JSON.");
        var m = new SketchModel { Points = dto.Points ?? new(), Curves = dto.Curves ?? new(), Constraints = dto.Constraints ?? new(), Texts = dto.Texts ?? new(), NextId = dto.NextId };
        int max = 0;
        foreach (var p in m.Points) max = Math.Max(max, p.Id);
        foreach (var c in m.Curves) { max = Math.Max(max, c.Id); c.PointIds ??= new(); }
        foreach (var c in m.Constraints) { max = Math.Max(max, c.Id); c.Refs ??= new(); }
        foreach (var t in m.Texts) { max = Math.Max(max, t.Id); t.PointIds ??= new(); t.CurveIds ??= new(); t.Text ??= ""; t.Font ??= ""; }
        if (m.NextId <= max) m.NextId = max + 1;
        m.MigrateLegacyLabels();
        return m;
    }

    private sealed class SketchDto
    {
        public List<SkPoint>? Points { get; set; }
        public List<SkCurve>? Curves { get; set; }
        public List<SkConstraint>? Constraints { get; set; }
        public List<SkText>? Texts { get; set; }
        public int NextId { get; set; } = 1;
    }

    /// <summary>Deep copy (same ids).</summary>
    public SketchModel Clone()
    {
        var m = new SketchModel { NextId = NextId };
        m.Points = Points.Select(p => new SkPoint { Id = p.Id, X = p.X, Y = p.Y, Fixed = p.Fixed, IsReference = p.IsReference }).ToList();
        m.Curves = Curves.Select(c => new SkCurve
        {
            Id = c.Id, Type = c.Type, PointIds = new List<int>(c.PointIds), Radius = c.Radius, MinorRadius = c.MinorRadius,
            Ccw = c.Ccw, Construction = c.Construction, IsReference = c.IsReference, Nurbs = c.Nurbs?.Clone(),
        }).ToList();
        m.Constraints = Constraints.Select(CloneConstraint).ToList();
        m.Texts = Texts.Select(t => t.Clone()).ToList();
        m.CopyTextCachesFrom(this);
        return m;
    }

    internal static SkConstraint CloneConstraint(SkConstraint c) => new()
    {
        Id = c.Id, Type = c.Type, Refs = new List<int>(c.Refs), Expression = c.Expression, Value = c.Value,
        Driving = c.Driving, LabelPlacement = c.LabelPlacement, LabelOffset = c.LabelOffset, Sense = c.Sense,
    };

    public override string ToString() => $"Sketch({Points.Count} points, {Curves.Count} curves, {Constraints.Count} constraints)";
}
