using System.Globalization;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

/// <summary>Options for building a <see cref="SolverSystem"/>.</summary>
internal sealed class BuildOptions
{
    /// <summary>Dimension expression evaluator (base units). Null → built-in "number [unit]" parser, else the stored value.</summary>
    public Func<SkConstraint, double>? Eval;
    /// <summary>Constraint ids not enforced (conflicts being isolated).</summary>
    public HashSet<int>? Ignore;
    /// <summary>Additional constraint not stored in the model (used by WouldOverConstrain).</summary>
    public SkConstraint? Extra;
    /// <summary>Points being dragged: their parameters get a small scale so the solver prefers to move other geometry.</summary>
    public HashSet<int>? DraggedPoints;
    /// <summary>Circles/ellipses whose radius is being dragged.</summary>
    public HashSet<int>? DraggedRadii;
}

/// <summary>
/// The constraint system of a sketch: parameters (point coordinates, circle radii, ellipse minor radii and auxiliary
/// curve parameters) and scalar equations. Fixed, projected and Fix-constrained geometry become constants.
/// </summary>
/// <remarks>
/// Every unknown is one double in <see cref="Val"/> (sketch coordinates, mm). Each point contributes two (x, y), each
/// circle one (radius) and each ellipse one (minor radius); an arc has no radius unknown because its radius is the
/// distance from centre to start point. Auxiliary unknowns are added for contact positions on ellipses and splines.
/// Every constraint becomes one or more scalar residual equations f(params) = 0 (<see cref="Eqs"/>); the solve drives
/// all residuals to zero. Residuals are kept in length units (mm) so a single tolerance applies to all of them: angular
/// residuals (sine, cosine or angle error) are multiplied by the sketch size <see cref="Lref"/>, which turns them into
/// roughly "how far the far end of the sketch is off".
/// </remarks>
internal sealed partial class SolverSystem
{
    /// <summary>
    /// Column scale given to dragged parameters. The solver takes the smallest step in scaled units, so
    /// a real move of a dragged parameter costs (1 / 0.05)² = 400 times more than the same move of an
    /// ordinary one: other geometry gives way first and the dragged point stays close to the cursor.
    /// </summary>
    public const double DragScale = 0.05;

    public readonly SketchModel Model;
    // Per-parameter lists filled while building, copied into the arrays below at the end of Build.
    private readonly List<double> _val = new(), _scale = new(), _lo = new(), _hi = new();
    private readonly List<bool> _free = new();
    private readonly List<int> _owner = new();
    /// <summary>Current value of each parameter (mm for coordinates
    /// and radii, radians or curve parameter otherwise).</summary>
    public double[] Val = Array.Empty<double>();
    /// <summary>False for parameters held constant (fixed, reference or Fix-constrained geometry).</summary>
    public bool[] Free = Array.Empty<bool>();
    /// <summary>
    /// Column scale per parameter: the solver works in scaled unknowns u, with real value change = u × Scale.
    /// Coordinates use 1, dragged ones <see cref="DragScale"/>, and curve parameters 1 / (curve size), so that one
    /// scaled unit moves the contact point by about 1 mm.
    /// </summary>
    public double[] Scale = Array.Empty<double>();
    /// <summary>Box bounds applied by clamping after each step (radii
    /// stay positive, spline parameters stay in [0, 1]).</summary>
    public double[] Lo = Array.Empty<double>(), Hi = Array.Empty<double>();
    /// <summary>Entity id owning each parameter (point / curve), −1 for auxiliary parameters.</summary>
    public int[] Owner = Array.Empty<int>();

    public readonly List<SolverEq> Eqs = new();
    public readonly Dictionary<int, (int X, int Y)> PointParams = new();
    /// <summary>Circle radius or ellipse minor-radius parameter by curve id.</summary>
    public readonly Dictionary<int, int> RadiusParams = new();
    public readonly List<int> InvalidDimensions = new();
    /// <summary>Evaluated value of every enforced driving dimension.</summary>
    public readonly Dictionary<int, double> DrivingValues = new();
    /// <summary>Constraint ids that produced equations, in creation order.</summary>
    public readonly List<int> EnforcedConstraints = new();
    private readonly Dictionary<int, SplineData> _splines = new();

    /// <summary>Characteristic sketch size (bounds diagonal) used to scale angular residuals and tolerances.</summary>
    public double Size;
    public double Lref => Size;
    /// <summary>Convergence tolerance on residuals (mm).</summary>
    public double Tol;

    private SolverSystem(SketchModel m) { Model = m; }

    public int ParamCount => Val.Length;

    private int NewParam(double v, bool free, int owner, double scale = 1, double lo = double.NegativeInfinity, double hi = double.PositiveInfinity)
    {
        _val.Add(v); _free.Add(free); _owner.Add(owner); _scale.Add(scale); _lo.Add(lo); _hi.Add(hi);
        return _val.Count - 1;
    }

    // ------------------------------------------------------------------ build

    /// <summary>
    /// Builds the parameters and equations for the sketch as it stands: constant entities first, then one parameter
    /// block per point and per circle/ellipse, then the implicit equations every arc and elliptical arc needs, then the
    /// constraints in creation (id) order. That order matters: conflict detection treats later rows as the newer ones.
    /// </summary>
    public static SolverSystem Build(SketchModel m, BuildOptions o)
    {
        var s = new SolverSystem(m);
        var b = m.Bounds();
        var diag = b.IsEmpty ? 0 : b.Size.Length;
        s.Size = diag > 1e-9 ? diag : 1;
        // Relative tolerance: 1e-9 of the sketch diagonal, never below 1e-9 mm (a 100 mm sketch converges to 1e-7 mm).
        s.Tol = 1e-9 * Math.Max(1, s.Size);

        bool Ignored(SkConstraint c) => o.Ignore != null && o.Ignore.Contains(c.Id);

        // Constant entities: Fix constraints, reference geometry.
        var fixedEnt = new HashSet<int>();
        void FixEntity(int id)
        {
            fixedEnt.Add(id);
            if (m.TryCurve(id) is { } cv) foreach (var p in cv.PointIds) fixedEnt.Add(p);
        }
        foreach (var c in m.Constraints)
            if (c.Type == SkConstraintType.Fix && !Ignored(c)) foreach (var r in c.Refs) FixEntity(r);
        if (o.Extra is { Type: SkConstraintType.Fix } ex) foreach (var r in ex.Refs) FixEntity(r);
        foreach (var cv in m.Curves) if (cv.IsReference) FixEntity(cv.Id);

        // Two parameters (x, y) per point. Constant points still get parameters
        // so equations can read them uniformly; they are simply never varied.
        foreach (var p in m.Points)
        {
            bool free = !(p.Fixed || p.IsReference || fixedEnt.Contains(p.Id));
            double sc = o.DraggedPoints != null && o.DraggedPoints.Contains(p.Id) ? DragScale : 1;
            s.PointParams[p.Id] = (s.NewParam(p.X, free, p.Id, sc), s.NewParam(p.Y, free, p.Id, sc));
        }
        // One radius parameter per circle and one minor-radius parameter per ellipse, bounded below by a tiny positive
        // length so a radius can never pass through zero and flip the curve inside out.
        foreach (var cv in m.Curves)
        {
            bool free = !(fixedEnt.Contains(cv.Id) || cv.IsReference);
            double sc = o.DraggedRadii != null && o.DraggedRadii.Contains(cv.Id) ? DragScale : 1;
            if (cv.Type == SkCurveType.Circle) s.RadiusParams[cv.Id] = s.NewParam(cv.Radius, free, cv.Id, sc, 1e-9 * s.Size);
            else if (cv.Type == SkCurveType.Ellipse) s.RadiusParams[cv.Id] = s.NewParam(cv.MinorRadius, free, cv.Id, sc, 1e-9 * s.Size);
        }

        // Implicit curve equations.
        // Owner −1: never dropped by conflict isolation. An arc is stored as centre, start and end points, which is
        // one coordinate too many: |end − centre| = |start − centre| keeps the end on the circle. An elliptical arc's
        // two end points must lie on its ellipse.
        foreach (var cv in m.Curves)
        {
            if (cv.Type == SkCurveType.Arc)
                s.Add(-1, s.Cat(s.Pt(cv.PointIds[0]), s.Pt(cv.PointIds[1]), s.Pt(cv.PointIds[2])),
                    v => (V(v, 4) - V(v, 0)).Length() - (V(v, 2) - V(v, 0)).Length());
            else if (cv.Type == SkCurveType.Ellipse && cv.PointIds.Count >= 4)
            {
                s.PointOnEllipse(-1, cv.PointIds[2], cv);
                s.PointOnEllipse(-1, cv.PointIds[3], cv);
            }
        }

        foreach (var c in m.Constraints.OrderBy(c => c.Id))
        {
            if (Ignored(c) || c.Type == SkConstraintType.Fix) continue;
            s.EmitChecked(c, o);
        }
        if (o.Extra != null && o.Extra.Type != SkConstraintType.Fix) s.EmitChecked(o.Extra, o);

        s.Val = s._val.ToArray(); s.Free = s._free.ToArray(); s.Scale = s._scale.ToArray(); s.Owner = s._owner.ToArray();
        s.Lo = s._lo.ToArray(); s.Hi = s._hi.ToArray();
        return s;
    }

    /// <summary>
    /// Evaluates a driving dimension and emits the equations of one constraint. Reference (driven) dimensions
    /// produce no equations. A dimension that cannot be evaluated or is out of range (angle outside [0, π],
    /// length not positive) is recorded in <see cref="InvalidDimensions"/> and skipped for this solve.
    /// </summary>
    private void EmitChecked(SkConstraint c, BuildOptions o)
    {
        double value = 0;
        if (c.IsDimension)
        {
            if (!c.Driving) return;
            try { value = o.Eval != null ? o.Eval(c) : ParseOrStored(c); }
            catch (Exception) { InvalidDimensions.Add(c.Id); return; }
            // Angles are unsigned magnitudes in radians; the direction comes from the constraint's Sense.
            bool angle = c.Type == SkConstraintType.Angle;
            if (!double.IsFinite(value) || (angle ? value < -1e-12 || value > Math.PI + 1e-9 : value <= 0))
            {
                InvalidDimensions.Add(c.Id);
                return;
            }
            DrivingValues[c.Id] = value;
        }
        try
        {
            int before = Eqs.Count;
            Emit(c, value);
            if (Eqs.Count > before) EnforcedConstraints.Add(c.Id);
        }
        catch (Exception e) when (e is KeyNotFoundException or ArgumentException or InvalidOperationException or InvalidCastException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            // Dangling references (lists edited directly): ignore the constraint.
        }
    }

    /// <summary>Built-in evaluation of simple dimension expressions ("25", "25 mm", "1.5 in", "30 deg").</summary>
    internal static double ParseOrStored(SkConstraint c)
    {
        var e = c.Expression?.Trim();
        if (string.IsNullOrEmpty(e)) return c.Value;
        // Leading number (digits, sign, decimal point, exponent), then an optional unit suffix. A bare number is mm for
        // lengths and degrees for angles; results are mm or radians. Anything unrecognised keeps the stored value.
        int i = 0;
        while (i < e.Length && (char.IsDigit(e[i]) || e[i] is '.' or '-' or '+' or 'e' or 'E')) i++;
        if (i == 0 || !double.TryParse(e[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)) return c.Value;
        var unit = e[i..].Trim().ToLowerInvariant();
        bool angle = c.Type == SkConstraintType.Angle;
        double f = unit switch
        {
            "" => angle ? Math.PI / 180 : 1,
            "mm" => 1, "cm" => 10, "m" => 1000, "in" or "\"" => 25.4, "ft" or "'" => 304.8, "um" or "µm" => 1e-3,
            "deg" or "°" => Math.PI / 180, "rad" => 1,
            _ => double.NaN,
        };
        return double.IsNaN(f) ? c.Value : num * f;
    }

    // ------------------------------------------------------------------ helpers
    // Equations are written against a local input span v: the parameter indices passed as "slots" are copied into v in
    // the same order, so V(v, 0) is the first point in the slot list, V(v, 2) the second, and so on. The offsets used
    // in the lambdas below always mirror the Cat(...) call that built their slot list.

    /// <summary>Reads two consecutive local inputs as a 2D point or vector.</summary>
    internal static AdVec V(ReadOnlySpan<Ad> v, int i) => new(v[i], v[i + 1]);

    /// <summary>Slot pair (x, y) of a point.</summary>
    internal int[] Pt(int pid) { var (x, y) = PointParams[pid]; return new[] { x, y }; }
    /// <summary>Concatenates slot lists in order.</summary>
    internal int[] Cat(params int[][] parts) => parts.SelectMany(p => p).ToArray();
    internal int R(int curveId) => RadiusParams[curveId];

    /// <summary>Adds one residual equation owned by constraint
    /// <paramref name="cons"/> (−1 for implicit equations).</summary>
    internal void Add(int cons, int[] slots, AdFn fn)
    {
        if (slots.Length > Ad.Max) throw new InvalidOperationException("Equation has too many inputs.");
        Eqs.Add(new AdEq { Cons = cons, Slots = slots, Fn = fn });
    }

    private Vec2d PosNow(int pid) { var (x, y) = PointParams[pid]; return new Vec2d(_val[x], _val[y]); }

    private SkCurve Cv(int id) => Model.Curve(id);
    private bool IsPt(int id) => PointParams.ContainsKey(id);
    private static bool IsCircular(SkCurve c) => c.Type is SkCurveType.Circle or SkCurveType.Arc;

    /// <summary>Slots of a circle (centre, radius) or arc (centre, start).</summary>
    private int[] CircSlots(SkCurve c) => c.Type == SkCurveType.Circle ? Cat(Pt(c.PointIds[0]), new[] { R(c.Id) }) : Cat(Pt(c.PointIds[0]), Pt(c.PointIds[1]));
    private static int CircLen(SkCurve c) => c.Type == SkCurveType.Circle ? 3 : 4;

    /// <summary>Centre and radius from the inputs at <paramref name="off"/> laid out as
    /// <see cref="CircSlots"/>.</summary>
    internal static void ReadCirc(ReadOnlySpan<Ad> v, int off, bool arc, out AdVec c, out Ad r)
    {
        c = V(v, off);
        r = arc ? (V(v, off + 2) - c).Length() : v[off + 2];
    }

    /// <summary>Five slots of an ellipse: centre (x, y), major-axis end point (x, y), minor radius.</summary>
    private int[] EllSlots(SkCurve e) => Cat(Pt(e.PointIds[0]), Pt(e.PointIds[1]), new[] { R(e.Id) });

    /// <summary>
    /// Ellipse from the inputs at <paramref name="off"/>: centre c, unit major-axis direction mhat, major radius a
    /// (centre to major-axis end) and minor radius b.
    /// </summary>
    internal static void ReadEll(ReadOnlySpan<Ad> v, int off, out AdVec c, out AdVec mhat, out Ad a, out Ad b)
    {
        c = V(v, off);
        var m = V(v, off + 2) - c;
        a = m.Length();
        mhat = m / a;
        b = v[off + 4];
    }

    private int[] LineSlots(SkCurve l) => Cat(Pt(l.PointIds[0]), Pt(l.PointIds[1]));

    /// <summary>Signed distance of q from the line through a with direction d (positive on the left).</summary>
    internal static Ad SignedDist(in AdVec a, in AdVec d, in AdVec q) => AdVec.Cross(d, q - a) / d.Length();

    // ------------------------------------------------------------------ constraint equations

    /// <summary>
    /// Writes the residual equations of one constraint. Each equation is zero when the constraint holds; the number of
    /// equations is the number of degrees of freedom the constraint removes (coincident two, horizontal one, …).
    /// <paramref name="value"/> is the evaluated dimension in mm or radians (Diameter: the diameter).
    /// </summary>
    private void Emit(SkConstraint c, double value)
    {
        var r = c.Refs;
        int k = c.Id;
        double lref = Lref;
        switch (c.Type)
        {
            // Point on point: Δx = 0 and Δy = 0. Point on curve: one distance-to-curve equation.
            case SkConstraintType.Coincident:
                if (IsPt(r[1]))
                {
                    var sl = Cat(Pt(r[0]), Pt(r[1]));
                    Add(k, sl, v => v[0] - v[2]);
                    Add(k, sl, v => v[1] - v[3]);
                }
                else PointOn(k, r[0], Cv(r[1]));
                break;
            case SkConstraintType.PointOnCurve:
                PointOn(k, r[0], Cv(r[1]));
                break;
            case SkConstraintType.Horizontal:
            case SkConstraintType.Vertical:
                {
                    // One curve (line, or ellipse whose first two points are centre and major-axis end) or two points:
                    // equal y for horizontal, equal x for vertical.
                    int[] sl = r.Count == 1 ? Cat(Pt(Cv(r[0]).PointIds[0]), Pt(Cv(r[0]).PointIds[1])) : Cat(Pt(r[0]), Pt(r[1]));
                    if (c.Type == SkConstraintType.Horizontal) Add(k, sl, v => v[1] - v[3]);
                    else Add(k, sl, v => v[0] - v[2]);
                    break;
                }
            // Parallel: sine of the angle between the directions, cross(d1, d2) / (|d1| |d2|) = 0. Perpendicular: the
            // cosine, dot / (|d1| |d2|) = 0. Dividing by the lengths makes the residual independent of line length;
            // multiplying by lref converts it to mm. Parallel accepts both same and opposite directions.
            case SkConstraintType.Parallel:
                Add(k, Cat(LineSlots(Cv(r[0])), LineSlots(Cv(r[1]))), v =>
                {
                    var d1 = V(v, 2) - V(v, 0); var d2 = V(v, 6) - V(v, 4);
                    return AdVec.Cross(d1, d2) / (d1.Length() * d2.Length()) * lref;
                });
                break;
            case SkConstraintType.Perpendicular:
                Add(k, Cat(LineSlots(Cv(r[0])), LineSlots(Cv(r[1]))), v =>
                {
                    var d1 = V(v, 2) - V(v, 0); var d2 = V(v, 6) - V(v, 4);
                    return AdVec.Dot(d1, d2) / (d1.Length() * d2.Length()) * lref;
                });
                break;
            case SkConstraintType.Collinear:
                {
                    // Both end points of the second line at zero distance from the (infinite) first line.
                    var a = LineSlots(Cv(r[0])); var bl = Cv(r[1]);
                    foreach (var pid in new[] { bl.PointIds[0], bl.PointIds[1] })
                        Add(k, Cat(a, Pt(pid)), v => SignedDist(V(v, 0), V(v, 2) - V(v, 0), V(v, 4)));
                    break;
                }
            case SkConstraintType.Tangent:
                Tangent(c);
                break;
            case SkConstraintType.Equal:
                {
                    var a = Cv(r[0]); var b = Cv(r[1]);
                    // Lines: equal lengths. Ellipses: equal major radii (inputs 0–4
                    // and 5–9) and equal minor radii. Circles/arcs: equal radii.
                    if (a.Type == SkCurveType.Line)
                        Add(k, Cat(LineSlots(a), LineSlots(b)), v => (V(v, 2) - V(v, 0)).Length() - (V(v, 6) - V(v, 4)).Length());
                    else if (a.Type == SkCurveType.Ellipse)
                    {
                        Add(k, Cat(EllSlots(a), EllSlots(b)), v => (V(v, 2) - V(v, 0)).Length() - (V(v, 7) - V(v, 5)).Length());
                        Add(k, new[] { R(a.Id), R(b.Id) }, v => v[0] - v[1]);
                    }
                    else
                    {
                        bool aa = a.Type == SkCurveType.Arc, ba = b.Type == SkCurveType.Arc; int la = CircLen(a);
                        Add(k, Cat(CircSlots(a), CircSlots(b)), v =>
                        {
                            ReadCirc(v, 0, aa, out _, out var ra); ReadCirc(v, la, ba, out _, out var rb);
                            return ra - rb;
                        });
                    }
                    break;
                }
            case SkConstraintType.Concentric:
                {
                    int pa = IsPt(r[0]) ? r[0] : Cv(r[0]).PointIds[0];
                    int pb = Cv(r[1]).PointIds[0];
                    var sl = Cat(Pt(pa), Pt(pb));
                    Add(k, sl, v => v[0] - v[2]);
                    Add(k, sl, v => v[1] - v[3]);
                    break;
                }
            case SkConstraintType.Midpoint:
                {
                    var cv = Cv(r[1]);
                    if (cv.Type == SkCurveType.Line)
                    {
                        var sl = Cat(Pt(r[0]), LineSlots(cv));
                        Add(k, sl, v => v[0] - (v[2] + v[4]) * 0.5);
                        Add(k, sl, v => v[1] - (v[3] + v[5]) * 0.5);
                    }
                    else
                    {
                        // Arc (inputs: point, centre, start, end): the point is on the arc's circle and equally far
                        // from start and end, i.e. on the chord's perpendicular bisector. That has two solutions on
                        // the circle; the current geometry decides which one the solver lands on.
                        var sl = Cat(Pt(r[0]), Pt(cv.PointIds[0]), Pt(cv.PointIds[1]), Pt(cv.PointIds[2]));
                        Add(k, sl, v => (V(v, 0) - V(v, 2)).Length() - (V(v, 4) - V(v, 2)).Length());
                        Add(k, sl, v => (V(v, 0) - V(v, 4)).Length() - (V(v, 0) - V(v, 6)).Length());
                    }
                    break;
                }
            case SkConstraintType.Symmetric:
                {
                    var axis = LineSlots(Cv(r[2]));
                    if (IsPt(r[0])) SymmetricPoints(k, r[0], r[1], axis);
                    else
                    {
                        var a = Cv(r[0]); var b = Cv(r[1]);
                        if (a.Type == SkCurveType.Line)
                        {
                            // Sense picks the end-point pairing (start↔start or start↔end) captured at creation, so
                            // the mirrored line is never flipped end for end.
                            int sense = c.Sense != 0 ? c.Sense : ConstraintRules.ComputeSense(Model, c);
                            SymmetricPoints(k, a.PointIds[0], sense >= 0 ? b.PointIds[0] : b.PointIds[1], axis);
                            SymmetricPoints(k, a.PointIds[1], sense >= 0 ? b.PointIds[1] : b.PointIds[0], axis);
                        }
                        else
                        {
                            // Circles/arcs: mirrored centres and equal radii.
                            SymmetricPoints(k, a.PointIds[0], b.PointIds[0], axis);
                            bool aa = a.Type == SkCurveType.Arc, ba = b.Type == SkCurveType.Arc; int la = CircLen(a);
                            Add(k, Cat(CircSlots(a), CircSlots(b)), v =>
                            {
                                ReadCirc(v, 0, aa, out _, out var ra); ReadCirc(v, la, ba, out _, out var rb);
                                return ra - rb;
                            });
                        }
                    }
                    break;
                }
            case SkConstraintType.Distance:
                {
                    double val = value;
                    if (r.Count == 1)
                        Add(k, LineSlots(Cv(r[0])), v => (V(v, 2) - V(v, 0)).Length() - val);
                    else if (IsPt(r[0]) && IsPt(r[1]))
                        Add(k, Cat(Pt(r[0]), Pt(r[1])), v => (V(v, 2) - V(v, 0)).Length() - val);
                    else if (ConstraintRules.IsRadialDistance(Model, r))
                    {
                        // Concentric circles/arcs: (second radius − first radius) × the side seen at creation = value,
                        // so the larger circle stays the larger one. Their centres are kept together by whatever made
                        // them concentric (a shared centre point or a coincident constraint), not by this equation.
                        int sense = c.Sense != 0 ? c.Sense : ConstraintRules.ComputeSense(Model, c);
                        var ca = Cv(r[0]); var cb = Cv(r[1]);
                        bool arcA = ca.Type == SkCurveType.Arc, arcB = cb.Type == SkCurveType.Arc;
                        int offB = CircLen(ca);
                        Add(k, Cat(CircSlots(ca), CircSlots(cb)), v =>
                        {
                            ReadCirc(v, 0, arcA, out _, out var ra);
                            ReadCirc(v, offB, arcB, out _, out var rb);
                            return (rb - ra) * sense - val;
                        });
                    }
                    else
                    {
                        // Point to line, or line to line: signed perpendicular distance from line r[1], multiplied by
                        // the side (Sense) recorded at creation so the point cannot jump to the mirror side. Line to
                        // line measures the midpoint of r[0]; the lines are expected to be parallel already.
                        int sense = c.Sense != 0 ? c.Sense : ConstraintRules.ComputeSense(Model, c);
                        var line = LineSlots(Cv(r[1]));
                        if (IsPt(r[0]))
                            Add(k, Cat(line, Pt(r[0])), v => SignedDist(V(v, 0), V(v, 2) - V(v, 0), V(v, 4)) * sense - val);
                        else
                            Add(k, Cat(line, LineSlots(Cv(r[0]))), v => SignedDist(V(v, 0), V(v, 2) - V(v, 0), (V(v, 4) + V(v, 6)) * 0.5) * sense - val);
                    }
                    break;
                }
            case SkConstraintType.HorizontalDistance:
            case SkConstraintType.VerticalDistance:
                {
                    // Signed Δx or Δy times the sign it had at creation, so the second point stays on the same side.
                    double val = value;
                    int sense = c.Sense != 0 ? c.Sense : ConstraintRules.ComputeSense(Model, c);
                    int[] sl = r.Count == 1 ? LineSlots(Cv(r[0])) : Cat(Pt(r[0]), Pt(r[1]));
                    if (c.Type == SkConstraintType.HorizontalDistance) Add(k, sl, v => (v[2] - v[0]) * sense - val);
                    else Add(k, sl, v => (v[3] - v[1]) * sense - val);
                    break;
                }
            case SkConstraintType.Radius:
            case SkConstraintType.Diameter:
                {
                    var cv = Cv(r[0]);
                    double target = c.Type == SkConstraintType.Diameter ? value / 2 : value;
                    if (cv.Type == SkCurveType.Ellipse) Add(k, new[] { R(cv.Id) }, v => v[0] - target);
                    else
                    {
                        bool arc = cv.Type == SkCurveType.Arc;
                        Add(k, CircSlots(cv), v => { ReadCirc(v, 0, arc, out _, out var rr); return rr - target; });
                    }
                    break;
                }
            case SkConstraintType.Angle:
                {
                    // atan2(cross, dot) is the signed angle from d1 to d2 in (−π, π] (counter-clockwise positive). The
                    // target gets the sign seen at creation; the error is wrapped into (−π, π] so the solver turns the
                    // short way, then scaled by lref into mm.
                    int sense = c.Sense != 0 ? c.Sense : ConstraintRules.ComputeSense(Model, c);
                    double target = value * sense;
                    Add(k, Cat(LineSlots(Cv(r[0])), LineSlots(Cv(r[1]))), v =>
                    {
                        var d1 = V(v, 2) - V(v, 0); var d2 = V(v, 6) - V(v, 4);
                        var th = Ad.Atan2(AdVec.Cross(d1, d2), AdVec.Dot(d1, d2));
                        return Ad.WrapSigned(th - target) * lref;
                    });
                    break;
                }
        }
    }

    /// <summary>
    /// p2 is the mirror image of p1 in the axis line: the midpoint of p1–p2 lies on the axis (first equation) and the
    /// segment p1–p2 is perpendicular to the axis (second equation: its projection on the axis direction is zero).
    /// </summary>
    private void SymmetricPoints(int k, int p1, int p2, int[] axis)
    {
        var sl = Cat(axis, Pt(p1), Pt(p2));
        Add(k, sl, v =>
        {
            var a = V(v, 0); var d = V(v, 2) - a;
            return SignedDist(a, d, (V(v, 4) + V(v, 6)) * 0.5);
        });
        Add(k, sl, v =>
        {
            var d = V(v, 2) - V(v, 0);
            return AdVec.Dot(V(v, 6) - V(v, 4), d) / d.Length();
        });
    }

    /// <summary>Point lies on a curve (lines and circles are treated as infinite line / full circle).</summary>
    private void PointOn(int k, int pid, SkCurve cv)
    {
        switch (cv.Type)
        {
            case SkCurveType.Line:
                Add(k, Cat(LineSlots(cv), Pt(pid)), v => SignedDist(V(v, 0), V(v, 2) - V(v, 0), V(v, 4)));
                break;
            case SkCurveType.Circle:
            case SkCurveType.Arc:
                {
                    bool arc = cv.Type == SkCurveType.Arc;
                    Add(k, Cat(CircSlots(cv), Pt(pid)), v =>
                    {
                        ReadCirc(v, 0, arc, out var c, out var rr);
                        int o = arc ? 4 : 3;
                        return (V(v, o) - c).Length() - rr;
                    });
                    break;
                }
            case SkCurveType.Ellipse:
                PointOnEllipse(k, pid, cv);
                break;
            case SkCurveType.Spline:
                PointOnSpline(k, pid, cv);
                break;
        }
    }

    /// <summary>
    /// Point on ellipse. The point is expressed in the ellipse's own axes and divided by the radii (u along the major
    /// axis / a, w along the minor axis / b), so it is on the ellipse when √(u² + w²) = 1. The result is multiplied by
    /// √(ab) to give a length (exactly the radial distance for a circle). This is an algebraic distance, not the true
    /// shortest distance, which has no closed form for an ellipse.
    /// </summary>
    private void PointOnEllipse(int k, int pid, SkCurve e)
    {
        Add(k, Cat(EllSlots(e), Pt(pid)), v =>
        {
            ReadEll(v, 0, out var c, out var mh, out var a, out var b);
            var q = V(v, 5) - c;
            var u = AdVec.Dot(q, mh) / a; var w = AdVec.Dot(q, mh.Perp()) / b;
            return (Ad.Sqrt(u * u + w * w) - 1) * Ad.Sqrt(a * b);
        });
    }

    // ------------------------------------------------------------------ tangency

    /// <summary>
    /// Tangency equations. If the two curves meet at a shared (or coincident) end point, tangency
    /// is "directions parallel at that point". Otherwise a closed-form distance condition is used
    /// where one exists (line–circle, line–ellipse, circle–circle); ellipse–circle and
    /// ellipse–ellipse need extra unknowns for the contact position. References arrive ordered
    /// line, then circle/arc, then ellipse, then spline (<see cref="ConstraintRules.Normalize"/>).
    /// </summary>
    private void Tangent(SkConstraint con)
    {
        int k = con.Id;
        var a = Cv(con.Refs[0]); var b = Cv(con.Refs[1]);
        double lref = Lref;
        if (SharedTangentPoints(a, b, out var pa, out var pb))
        {
            SharedPointTangent(k, a, pa, b, pb);
            return;
        }
        // Line–circle: signed distance of the centre from the line
        // equals the radius, on the side (±1) it was on at creation.
        if (a.Type == SkCurveType.Line && IsCircular(b))
        {
            int sense = con.Sense != 0 ? con.Sense : ConstraintRules.ComputeSense(Model, con);
            bool arc = b.Type == SkCurveType.Arc;
            Add(k, Cat(LineSlots(a), CircSlots(b)), v =>
            {
                ReadCirc(v, 4, arc, out var c, out var rr);
                return SignedDist(V(v, 0), V(v, 2) - V(v, 0), c) - rr * sense;
            });
            return;
        }
        // Line–ellipse: for a line with unit normal n, the ellipse touches it when the centre's signed distance equals
        // the ellipse's support distance h = √(a²(n·m̂)² + b²(n·m̂⊥)²), the half-width of the ellipse measured along n.
        if (a.Type == SkCurveType.Line && b.Type == SkCurveType.Ellipse)
        {
            int sense = con.Sense != 0 ? con.Sense : ConstraintRules.ComputeSense(Model, con);
            Add(k, Cat(LineSlots(a), EllSlots(b)), v =>
            {
                var A = V(v, 0); var d = V(v, 2) - A;
                ReadEll(v, 4, out var c, out var mh, out var ea, out var eb);
                var n = d.Normalized().Perp();
                var sd = AdVec.Dot(n, c - A);
                var nm = AdVec.Dot(n, mh); var nn = AdVec.Dot(n, mh.Perp());
                var h = Ad.Sqrt(ea * ea * nm * nm + eb * eb * nn * nn);
                return sd * sense - h;
            });
            return;
        }
        // Circle–circle: centre distance = r1 + r2 (external, sense 1), r1 − r2 (b inside a, sense 2) or r2 − r1
        // (a inside b, sense −2). Which case applies was decided from the geometry at creation.
        if (IsCircular(a) && IsCircular(b))
        {
            int sense = con.Sense != 0 ? con.Sense : ConstraintRules.ComputeSense(Model, con);
            bool aa = a.Type == SkCurveType.Arc, ba = b.Type == SkCurveType.Arc; int la = CircLen(a);
            Add(k, Cat(CircSlots(a), CircSlots(b)), v =>
            {
                ReadCirc(v, 0, aa, out var c1, out var r1); ReadCirc(v, la, ba, out var c2, out var r2);
                var d = (c2 - c1).Length();
                return sense switch { 2 => d - (r1 - r2), -2 => d - (r2 - r1), _ => d - (r1 + r2) };
            });
            return;
        }
        if (a.Type == SkCurveType.Spline || b.Type == SkCurveType.Spline)
            throw new ArgumentException("Spline tangency needs a shared end point.");
        // Ellipse with circle/arc or ellipse: auxiliary contact parameters.
        // Circle–ellipse: a new unknown θ is the ellipse's parametric angle at the contact point
        // p(θ) = c + m̂ a cos θ + m̂⊥ b sin θ. Two equations: p lies on the circle, and the ellipse tangent dp/dθ is
        // perpendicular to the radius vector p − centre (normalised dot product, scaled by lref). θ starts at the best
        // of 144 samples (2.5° apart) so Levenberg–Marquardt begins near the right contact.
        if (IsCircular(a) && b.Type == SkCurveType.Ellipse)
        {
            var e = b; bool arc = a.Type == SkCurveType.Arc; int la = CircLen(a);
            var ctr = PosNow(a.PointIds[0]); var rad = Model.CurveRadius(a);
            double best = 0, bestErr = double.MaxValue;
            for (int i = 0; i < 144; i++)
            {
                var th = MathX.TwoPi * i / 144;
                var p = EllipsePoint(e, th);
                var err = Math.Abs(Vec2d.Distance(p, ctr) - rad);
                if (err < bestErr) { bestErr = err; best = th; }
            }
            // Scale 1 / a: one scaled unit of θ moves the contact point by about 1 mm.
            var tp = NewParam(best, true, -1, 1 / Math.Max(Model.EllipseMajorRadius(e), 1e-9));
            var sl = Cat(CircSlots(a), EllSlots(e), new[] { tp });
            // Input offsets: circle at 0 (3 or 4 inputs), ellipse at la (5 inputs), θ right after.
            int eo = la, to = la + 5;
            Add(k, sl, v =>
            {
                ReadCirc(v, 0, arc, out var c, out var rr);
                ReadEll(v, eo, out var ec, out var mh, out var ea, out var eb);
                var p = ec + mh * (ea * Ad.Cos(v[to])) + mh.Perp() * (eb * Ad.Sin(v[to]));
                return (p - c).Length() - rr;
            });
            Add(k, sl, v =>
            {
                ReadCirc(v, 0, arc, out var c, out _);
                ReadEll(v, eo, out var ec, out var mh, out var ea, out var eb);
                var p = ec + mh * (ea * Ad.Cos(v[to])) + mh.Perp() * (eb * Ad.Sin(v[to]));
                var dp = mh * (-(ea * Ad.Sin(v[to]))) + mh.Perp() * (eb * Ad.Cos(v[to]));
                var q = p - c;
                return AdVec.Dot(dp, q) / (dp.Length() * q.Length()) * lref;
            });
            return;
        }
        // Ellipse–ellipse: one contact angle per ellipse (θ1, θ2, initialised from the
        // closest pair on a 72 × 72 grid of 5° samples) and three equations: the two
        // contact points coincide in x and in y, and the tangents there are parallel.
        if (a.Type == SkCurveType.Ellipse && b.Type == SkCurveType.Ellipse)
        {
            double b1 = 0, b2 = 0, bestD = double.MaxValue;
            for (int i = 0; i < 72; i++)
                for (int j = 0; j < 72; j++)
                {
                    var t1 = MathX.TwoPi * i / 72; var t2 = MathX.TwoPi * j / 72;
                    var d = Vec2d.Distance(EllipsePoint(a, t1), EllipsePoint(b, t2));
                    if (d < bestD) { bestD = d; b1 = t1; b2 = t2; }
                }
            var p1 = NewParam(b1, true, -1, 1 / Math.Max(Model.EllipseMajorRadius(a), 1e-9));
            var p2 = NewParam(b2, true, -1, 1 / Math.Max(Model.EllipseMajorRadius(b), 1e-9));
            var sl = Cat(EllSlots(a), EllSlots(b), new[] { p1, p2 });
            static void Pts(ReadOnlySpan<Ad> v, int off, int ti, out AdVec p, out AdVec dp)
            {
                ReadEll(v, off, out var c, out var mh, out var ea, out var eb);
                p = c + mh * (ea * Ad.Cos(v[ti])) + mh.Perp() * (eb * Ad.Sin(v[ti]));
                dp = mh * (-(ea * Ad.Sin(v[ti]))) + mh.Perp() * (eb * Ad.Cos(v[ti]));
            }
            Add(k, sl, v => { Pts(v, 0, 10, out var pa, out _); Pts(v, 5, 11, out var pb, out _); return pa.X - pb.X; });
            Add(k, sl, v => { Pts(v, 0, 10, out var pa, out _); Pts(v, 5, 11, out var pb, out _); return pa.Y - pb.Y; });
            Add(k, sl, v =>
            {
                Pts(v, 0, 10, out _, out var da); Pts(v, 5, 11, out _, out var db);
                return AdVec.Cross(da, db) / (da.Length() * db.Length()) * lref;
            });
            return;
        }
        throw new ArgumentException("Unsupported tangency.");
    }

    /// <summary>Point at parametric angle <paramref name="th"/>
    /// (radians) on an ellipse, from current parameter values.</summary>
    private Vec2d EllipsePoint(SkCurve e, double th)
    {
        var c = PosNow(e.PointIds[0]); var m = PosNow(e.PointIds[1]) - c;
        var a = m.Length; var mh = m / Math.Max(a, 1e-300);
        var b = _val[R(e.Id)];
        return c + mh * (a * Math.Cos(th)) + mh.Perp() * (b * Math.Sin(th));
    }
}
