using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Dxf;

/// <summary>2D affine map p ↦ M·p + T with M = [[A, B], [C, D]].</summary>
public readonly record struct Affine2(double A, double B, double C, double D, double Tx, double Ty)
{
    public static readonly Affine2 Identity = new(1, 0, 0, 1, 0, 0);
    public static Affine2 Translation(Vec2d t) => new(1, 0, 0, 1, t.X, t.Y);
    public static Affine2 Rotation(double angle) { var c = Math.Cos(angle); var s = Math.Sin(angle); return new(c, -s, s, c, 0, 0); }
    public static Affine2 Scale(double sx, double sy) => new(sx, 0, 0, sy, 0, 0);
    public static Affine2 Scale(double s) => new(s, 0, 0, s, 0, 0);

    public Vec2d Apply(Vec2d p) => new(A * p.X + B * p.Y + Tx, C * p.X + D * p.Y + Ty);
    public Vec2d ApplyVector(Vec2d v) => new(A * v.X + B * v.Y, C * v.X + D * v.Y);
    public double Determinant => A * D - B * C;
    public bool IsMirroring => Determinant < 0;
    public bool IsIdentity => this == Identity;

    /// <summary>True when the map is a rotation/reflection times a uniform scale (circles stay circles).</summary>
    public bool IsSimilarity(double relTol = 1e-9)
    {
        // Columns orthogonal and equally long.
        double c1 = A * A + C * C, c2 = B * B + D * D, dot = A * B + C * D;
        double s = Math.Max(c1, c2);
        return s > 0 && Math.Abs(c1 - c2) <= relTol * s && Math.Abs(dot) <= relTol * s;
    }

    /// <summary>Uniform scale factor of a similarity (√|det| in general).</summary>
    public double ScaleFactor => Math.Sqrt(Math.Abs(Determinant));

    /// <summary>Applies this map first, then <paramref name="next"/> (returns next ∘ this).</summary>
    public Affine2 Then(Affine2 next) => next * this;

    // Matrix product: (m * n)(p) = m(n(p)), i.e. n is applied first.
    public static Affine2 operator *(Affine2 m, Affine2 n) => new(
        m.A * n.A + m.B * n.C, m.A * n.B + m.B * n.D,
        m.C * n.A + m.D * n.C, m.C * n.B + m.D * n.D,
        m.A * n.Tx + m.B * n.Ty + m.Tx, m.C * n.Tx + m.D * n.Ty + m.Ty);
}

/// <summary>Exact curve constructions and transforms used by the DXF reader and writer.</summary>
public static class DxfGeometry
{
    // ------------------------------------------------------------------ conics

    /// <summary>
    /// Curve P(t) = c + u·cos t + v·sin t for t from <paramref name="t0"/> over <paramref name="sweep"/> (signed; |sweep| ≥ 2π is
    /// the full curve). Returns a circle/arc when u and v are perpendicular and equally long, otherwise an ellipse.
    /// </summary>
    public static Curve2d? Conic(Vec2d c, Vec2d u, Vec2d v, double t0, double sweep)
    {
        double lu = u.Length, lv = v.Length;
        double scale = Math.Max(lu, lv);
        if (!(scale > 0) || !double.IsFinite(scale)) return null;
        bool full = Math.Abs(sweep) >= MathX.TwoPi - 1e-10;
        if (full) sweep = Math.Sign(sweep == 0 ? 1 : sweep) * MathX.TwoPi;
        double cross = Vec2d.Cross(u, v);
        if (Math.Abs(cross) <= 1e-12 * scale * scale) return null; // degenerate: seen edge-on
        if (Math.Abs(lu - lv) <= 1e-10 * scale && Math.Abs(Vec2d.Dot(u, v)) <= 1e-10 * scale * scale)
        {
            // sigma = −1 when v is clockwise of u (a mirrored map): the parameter then runs clockwise in the plane.
            double sigma = Math.Sign(cross);
            double r = 0.5 * (lu + lv);
            if (full) return new CircleSeg2d(c, r);
            return new ArcSeg2d(c, r, u.Angle + sigma * t0, sigma * sweep);
        }
        // Principal axes.
        // u and v are conjugate semi-diameters, generally not perpendicular. Shifting the parameter by ts with
        // tan(2·ts) = 2u·v / (u·u − v·v) gives the pair a, b that are perpendicular: the ellipse's own semi-axes.
        double ts = 0.5 * Math.Atan2(2 * Vec2d.Dot(u, v), Vec2d.Dot(u, u) - Vec2d.Dot(v, v));
        var a = u * Math.Cos(ts) + v * Math.Sin(ts);
        var b = -u * Math.Sin(ts) + v * Math.Cos(ts);
        if (a.Length < b.Length) { (a, b) = (b, -a); ts += MathX.HalfPi; }
        double sg = Math.Sign(Vec2d.Cross(a, b));
        double start = sg * (t0 - ts);
        if (full) start = 0;
        return new EllipseSeg2d(c, a.Length, b.Length, a.Angle, full ? 0 : MathX.WrapAngle(start), sg * sweep);
    }

    /// <summary>Arc (or line when the bulge is ~0) of a polyline segment with DXF bulge = tan(included angle / 4), positive = CCW.</summary>
    public static Curve2d? BulgeSegment(Vec2d p1, Vec2d p2, double bulge)
    {
        var d = p2 - p1; double c = d.Length;
        if (!(c > 0)) return null;
        if (Math.Abs(bulge) < 1e-12) return new LineSeg2d(p1, p2);
        // DXF group 42 bulge: |bulge| = sagitta / half-chord; 1 is a semicircle, negative runs clockwise. From the
        // chord length c, the centre lies h = c(1 − b²)/(4b) from the chord midpoint, to the left for positive b, and
        // the radius is c(1 + b²)/(4|b|).
        double theta = 4 * Math.Atan(bulge);
        double h = c * (1 - bulge * bulge) / (4 * bulge);
        var center = (p1 + p2) * 0.5 + d.Perp() / c * h;
        double r = c * (1 + bulge * bulge) / (4 * Math.Abs(bulge));
        return new ArcSeg2d(center, r, (p1 - center).Angle, theta);
    }

    /// <summary>Bulge of an arc from its sweep (tan(sweep/4)).</summary>
    public static double Bulge(double sweep) => Math.Tan(sweep / 4);

    // ------------------------------------------------------------------ transforms

    /// <summary>Exact image of a curve under an affine map (circles become ellipses under non-uniform scale). Null if degenerate.</summary>
    public static Curve2d? Transform(Curve2d c, Affine2 m)
    {
        if (m.IsIdentity) return c;
        switch (c)
        {
            case LineSeg2d l:
                {
                    var a = m.Apply(l.A); var b = m.Apply(l.B);
                    return a == b ? null : new LineSeg2d(a, b);
                }
            // Conics: map the centre and two perpendicular radius vectors; the images are conjugate semi-diameters of
            // the mapped curve, from which Conic recovers a circle, arc or ellipse exactly.
            case CircleSeg2d ci:
                {
                    var sweep = ci.Clockwise ? -MathX.TwoPi : MathX.TwoPi;
                    var u = Vec2d.FromAngle(ci.StartAngle, ci.Radius);
                    var r = Conic(m.Apply(ci.Center), m.ApplyVector(u), m.ApplyVector(u.Perp()), 0, sweep);
                    return r is CircleSeg2d cc ? new CircleSeg2d(cc.Center, cc.Radius) : r;
                }
            case ArcSeg2d ar:
                {
                    var u = new Vec2d(ar.Radius, 0); var v = new Vec2d(0, ar.Radius);
                    return Conic(m.Apply(ar.Center), m.ApplyVector(u), m.ApplyVector(v), ar.StartAngle, ar.Sweep);
                }
            case EllipseSeg2d e:
                {
                    var u = Vec2d.FromAngle(e.Rotation, e.MajorRadius); var v = Vec2d.FromAngle(e.Rotation + MathX.HalfPi, e.MinorRadius);
                    return Conic(m.Apply(e.Center), m.ApplyVector(u), m.ApplyVector(v), e.StartParam, e.Sweep);
                }
            case SplineSeg2d s:
                return new SplineSeg2d(s.ControlPoints.Select(m.Apply).ToList(), s.Degree, new List<double>(s.Knots), s.Weights.Count > 0 ? new List<double>(s.Weights) : null);
            default:
                return c.Transformed(m.Apply);
        }
    }

    // ------------------------------------------------------------------ B-splines

    /// <summary>
    /// Converts a B-spline with an arbitrary (possibly unclamped / periodic-style) knot vector into the equivalent clamped
    /// B-spline over its domain [U[p], U[n]] by knot insertion (exact, rational splines supported). Knots are normalised to [0, 1].
    /// </summary>
    public static SplineSeg2d Clamp(IReadOnlyList<Vec2d> ctrl, int degree, IReadOnlyList<double> knots, IReadOnlyList<double>? weights)
    {
        int n = ctrl.Count, p = degree;
        if (p < 1 || n < p + 1) throw new ArgumentException($"A degree {p} spline needs at least {p + 1} control points (has {n}).");
        if (knots.Count != n + p + 1) throw new ArgumentException($"Knot count {knots.Count} does not match {n} control points of degree {p} (expected {n + p + 1}).");
        bool rational = weights != null && weights.Count == n && weights.Any(w => Math.Abs(w - weights[0]) > 1e-12 * Math.Abs(weights[0]));
        var U = knots.ToList();
        for (int i = 1; i < U.Count; i++) if (U[i] < U[i - 1]) throw new ArgumentException("Knot vector is not non-decreasing.");
        // Plan: insert the domain ends a and b as knots until each appears p times. The curve is then split there, and
        // the control points between those knots (with a and b repeated p + 1 times) describe the same curve, clamped.
        // Points are kept as (x·w, y·w, w) during insertion so rational splines are handled the same way.
        double a = U[p], b = U[n];
        if (!(b > a)) throw new ArgumentException("Spline knot domain is empty.");
        double eps = 1e-10 * Math.Max(Math.Abs(b - a), Math.Max(Math.Abs(a), Math.Abs(b)) * 1e-6);
        // Snap knots that differ from the domain ends by noise.
        for (int i = 0; i < U.Count; i++) { if (Math.Abs(U[i] - a) <= eps) U[i] = a; if (Math.Abs(U[i] - b) <= eps) U[i] = b; }
        var P = new List<(double X, double Y, double W)>(n);
        for (int i = 0; i < n; i++)
        {
            var w = rational ? weights![i] : 1.0;
            if (!(w > 0)) throw new ArgumentException("Spline weights must be positive.");
            P.Add((ctrl[i].X * w, ctrl[i].Y * w, w));
        }
        InsertToMultiplicity(U, P, p, a);
        InsertToMultiplicity(U, P, p, b);
        int k = U.FindLastIndex(x => x == a);
        int j = U.FindIndex(x => x == b);
        var newKnots = new List<double>();
        for (int i = 0; i <= p; i++) newKnots.Add(a);
        for (int i = k + 1; i <= j - 1; i++) newKnots.Add(U[i]);
        for (int i = 0; i <= p; i++) newKnots.Add(b);
        var Q = P.GetRange(k - p, j - k + p);
        var span = b - a;
        var norm = newKnots.Select(x => (x - a) / span).ToList();
        for (int i = 0; i <= p; i++) { norm[i] = 0; norm[^(i + 1)] = 1; }
        var cps = Q.Select(q => new Vec2d(q.X / q.W, q.Y / q.W)).ToList();
        return new SplineSeg2d(cps, p, norm, rational ? Q.Select(q => q.W).ToList() : null);
    }

    /// <summary>
    /// Periodic B-spline in AutoCAD's AcGe form (n control points, n + 1 knots, period = last − first knot): unrolled into the
    /// equivalent standard B-spline (control point j's basis starts at knot j) and clamped.
    /// </summary>
    public static SplineSeg2d Periodic(IReadOnlyList<Vec2d> ctrl, int degree, IReadOnlyList<double> knots, IReadOnlyList<double>? weights)
    {
        int n = ctrl.Count, p = degree;
        if (knots.Count != n + 1 || n < p + 1) throw new ArgumentException("Periodic spline needs n control points and n + 1 knots.");
        var spacing = new double[n];
        for (int i = 0; i < n; i++) spacing[i] = knots[i + 1] - knots[i];
        // Knots: p periodic values before k0, k0..kn, p after kn.
        var U = new List<double>();
        double v = knots[0];
        var before = new List<double>();
        for (int i = 0; i < p; i++) { v -= spacing[(n - 1 - i % n + n) % n]; before.Insert(0, v); }
        U.AddRange(before);
        U.AddRange(knots);
        v = knots[n];
        for (int i = 0; i < p; i++) { v += spacing[i % n]; U.Add(v); }
        // Control points wrap around: the unrolled spline has n + p of them, the first p being copies of the last p.
        var Q = new List<Vec2d>(); var W = weights != null && weights.Count == n ? new List<double>() : null;
        for (int i = 0; i < n + p; i++) { int j = ((i - p) % n + n) % n; Q.Add(ctrl[j]); W?.Add(weights![j]); }
        return Clamp(Q, p, U, W);
    }

    /// <summary>
    /// Cubic B-spline through fit points the way AutoCAD/BricsCAD build a SPLINE that only stores fit points: chord-length
    /// parameters, "natural" knots (the interior parameters) and two extra conditions — the given end tangents (scaled by
    /// the total chord length) or, without tangents, zero second derivatives at both ends. Same construction as ezdxf's
    /// fit_points_to_cad_cv.
    /// </summary>
    public static SplineSeg2d CadFitSpline(IReadOnlyList<Vec2d> fitIn, Vec2d? startTangent = null, Vec2d? endTangent = null)
    {
        var fit = new List<Vec2d>();
        foreach (var q in fitIn) if (fit.Count == 0 || Vec2d.Distance(fit[^1], q) > 1e-12 * Math.Max(1, q.Length)) fit.Add(q);
        if (fit.Count < 2) throw new ArgumentException("A fit-point spline needs two distinct fit points.");
        // n + 1 fit points give n + 1 interpolation rows; the two end conditions bring the square system to n + 3
        // unknown control points (nc), solved for X and Y separately.
        int n = fit.Count - 1, p = 3, nc = n + 3;
        var t = new double[n + 1];
        double total = 0;
        for (int i = 1; i <= n; i++) total += Vec2d.Distance(fit[i], fit[i - 1]);
        for (int i = 1; i <= n; i++) t[i] = t[i - 1] + Vec2d.Distance(fit[i], fit[i - 1]) / total;
        t[n] = 1;
        var U = new List<double> { 0, 0, 0, 0 };
        for (int i = 1; i < n; i++) U.Add(t[i]);
        U.AddRange(new double[] { 1, 1, 1, 1 });
        var A = new double[nc, nc];
        var bx = new double[nc]; var by = new double[nc];
        int row = 0;
        void Basis(double u, Vec2d rhs)
        {
            for (int c = 0; c < nc; c++) A[row, c] = SplineSeg2d.BasisFunction(U, p, c, u, nc);
            bx[row] = rhs.X; by[row] = rhs.Y; row++;
        }
        bool tangents = startTangent is { } st && endTangent is { } et && st.LengthSquared > 0 && et.LengthSquared > 0;
        Basis(t[0], fit[0]);
        // A clamped B-spline's start derivative is p / U[p+1] · (P1 − P0), hence the row P1 − P0 = D0 · U[p+1] / p.
        // Without a tangent, the row instead sets the second derivative at the start (a weighted P0, P1, P2) to zero.
        if (tangents)
        {
            var s = startTangent!.Value.Normalized() * total;
            A[row, 0] = -1; A[row, 1] = 1; var r = s * (U[p + 1] / p); bx[row] = r.X; by[row] = r.Y; row++;
        }
        else
        {
            double up1 = U[p + 1], up2 = U[p + 2], f = p * (p - 1) / up1;
            A[row, 0] = f / up1; A[row, 1] = -f * (up1 + up2) / (up1 * up2); A[row, 2] = f / up2; row++;
        }
        for (int i = 1; i < n; i++) Basis(t[i], fit[i]);
        if (tangents)
        {
            var e = endTangent!.Value.Normalized() * total;
            A[row, nc - 2] = -1; A[row, nc - 1] = 1; var r = e * ((1 - U[^(p + 2)]) / p); bx[row] = r.X; by[row] = r.Y; row++;
        }
        else
        {
            int m = U.Count - 1;
            double ump1 = U[m - p - 1], ump2 = U[m - p - 2], f = p * (p - 1) / (1 - ump1);
            A[row, nc - 3] = f / (1 - ump2); A[row, nc - 2] = -f * (2 - ump1 - ump2) / (1 - ump1) / (1 - ump2); A[row, nc - 1] = f / (1 - ump1); row++;
        }
        Basis(t[n], fit[n]);
        var x = LinearAlgebra.SolveDense((double[,])A.Clone(), bx);
        var y = LinearAlgebra.SolveDense(A, by);
        var cps = new List<Vec2d>(nc);
        for (int i = 0; i < nc; i++) cps.Add(new Vec2d(x[i], y[i]));
        return new SplineSeg2d(cps, p, U);
    }

    /// <summary>Inserts knot u until it has multiplicity ≥ p (Boehm's algorithm on homogeneous points).</summary>
    private static void InsertToMultiplicity(List<double> U, List<(double X, double Y, double W)> P, int p, double u)
    {
        int guard = 0;
        while (U.Count(x => x == u) < p && guard++ <= p)
        {
            int n = P.Count;
            // Span k: U[k] ≤ u < U[k+1] within [p, n-1]; for the domain end use the last non-empty span.
            // One Boehm insertion: control points 0..k−p and k..n−1 are kept (the latter shifted up by one); the p new
            // points between are blends of neighbours by α = (u − U[i]) / (U[i+p] − U[i]).
            int k = -1;
            for (int i = p; i < n; i++) if (U[i] <= u && u < U[i + 1]) { k = i; break; }
            if (k < 0) for (int i = n - 1; i >= p; i--) if (U[i] < U[i + 1] && U[i] <= u) { k = i; break; }
            if (k < 0) return;
            var Qp = new List<(double, double, double)>(n + 1);
            for (int i = 0; i <= n; i++)
            {
                if (i <= k - p) Qp.Add(P[i]);
                else if (i >= k + 1) Qp.Add(P[i - 1]);
                else
                {
                    var den = U[i + p] - U[i];
                    var al = den == 0 ? 0 : (u - U[i]) / den;
                    Qp.Add(((1 - al) * P[i - 1].X + al * P[i].X, (1 - al) * P[i - 1].Y + al * P[i].Y, (1 - al) * P[i - 1].W + al * P[i].W));
                }
            }
            U.Insert(k + 1, u);
            P.Clear(); P.AddRange(Qp);
        }
    }

    /// <summary>
    /// If the spline is (numerically) a circular arc or circle, returns it as one; also returns lines for straight degree-1
    /// or collinear splines. Otherwise null.
    /// </summary>
    public static Curve2d? AsCircular(SplineSeg2d s, double relTol = 1e-9)
    {
        const int N = 24;
        var pts = new Vec2d[N + 1];
        for (int i = 0; i <= N; i++) pts[i] = s.PointAt((double)i / N);
        var size = 0.0;
        foreach (var q in pts) size = Math.Max(size, Vec2d.Distance(q, pts[0]));
        if (!(size > 0)) return null;
        bool closed = Vec2d.Distance(pts[0], pts[N]) <= 1e-9 * size;
        // Circle through three well-spread samples, then every sample must sit on it within relTol and turn the same
        // way round the centre. A radius over 10⁶ × the curve size is really a straight line: no arc returned.
        var arc = closed
            ? ArcSeg2d.FromThreePoints(pts[0], pts[N / 3], pts[2 * N / 3])
            : ArcSeg2d.FromThreePoints(pts[0], pts[N / 2], pts[N]);
        if (arc == null || arc.Radius > 1e6 * size) return null;
        double tol = relTol * Math.Max(arc.Radius, size);
        double sign = 0;
        for (int i = 0; i <= N; i++)
        {
            if (Math.Abs(Vec2d.Distance(pts[i], arc.Center) - arc.Radius) > tol) return null;
            if (i > 0)
            {
                var cr = Vec2d.Cross(pts[i - 1] - arc.Center, pts[i] - arc.Center);
                if (Math.Abs(cr) < 1e-15 * arc.Radius * arc.Radius) continue;
                if (sign == 0) sign = Math.Sign(cr);
                else if (Math.Sign(cr) != sign) return null;
            }
        }
        // Extra check at intermediate parameters (control points could hide wiggles between samples).
        for (int i = 0; i < N; i++)
        {
            var q = s.PointAt((i + 0.37) / N);
            if (Math.Abs(Vec2d.Distance(q, arc.Center) - arc.Radius) > tol) return null;
        }
        if (closed) return new CircleSeg2d(arc.Center, arc.Radius);
        // Sweep from the sampled turning direction.
        double sweep = 0;
        for (int i = 1; i <= N; i++) sweep += MathX.WrapAngleSigned((pts[i] - arc.Center).Angle - (pts[i - 1] - arc.Center).Angle);
        return new ArcSeg2d(arc.Center, arc.Radius, (pts[0] - arc.Center).Angle, sweep);
    }

    /// <summary>
    /// Maximum distance between two curves (two-sided): <paramref name="samples"/> points of each curve projected onto the
    /// other with a dense search refined by golden-section steps (accurate to ~1e-12 of the curve size).
    /// </summary>
    public static double Deviation(Curve2d a, Curve2d b, int samples = 64)
    {
        double worst = 0;
        for (int i = 0; i <= samples; i++)
        {
            worst = Math.Max(worst, DistanceTo(b, a.PointAt((double)i / samples)));
            worst = Math.Max(worst, DistanceTo(a, b.PointAt((double)i / samples)));
        }
        return worst;
    }

    /// <summary>Distance from a point to a curve (dense sampling + golden-section refinement of the parameter).</summary>
    public static double DistanceTo(Curve2d c, Vec2d p, int samples = 256)
    {
        var d = new double[samples + 1];
        for (int i = 0; i <= samples; i++) d[i] = Vec2d.Distance(c.PointAt((double)i / samples), p);
        // Refine around the few closest samples: covers near-ties and both sides of a closed curve's seam.
        double result = double.MaxValue;
        foreach (var best in Enumerable.Range(0, samples + 1).OrderBy(i => d[i]).Take(4))
        {
            double lo = Math.Max(0, (best - 1.0) / samples), hi = Math.Min(1, (best + 1.0) / samples);
            // Golden-section search: each step keeps 61.8 % of the bracket, so 90 steps shrink it by about 1e-19,
            // below double precision; it assumes one minimum inside the bracket.
            for (int k = 0; k < 90; k++)
            {
                double m1 = lo + (hi - lo) * 0.381966, m2 = lo + (hi - lo) * 0.618034;
                if (Vec2d.Distance(c.PointAt(m1), p) < Vec2d.Distance(c.PointAt(m2), p)) hi = m2; else lo = m1;
            }
            result = Math.Min(result, Math.Min(d[best], Vec2d.Distance(c.PointAt(0.5 * (lo + hi)), p)));
        }
        return result;
    }

    /// <summary>
    /// Polyline through points of the curve whose chords stay within <paramref name="tolerance"/> of it (adaptive bisection
    /// in parameter, checked at the quarter points of every chord; lines and arcs use their exact segment counts).
    /// </summary>
    public static List<Vec2d> Flatten(Curve2d c, double tolerance)
    {
        tolerance = Math.Max(tolerance, 1e-12);
        switch (c)
        {
            case LineSeg2d l: return new List<Vec2d> { l.A, l.B };
            case ArcSeg2d or CircleSeg2d:
                {
                    double r = c is ArcSeg2d a ? a.Radius : ((CircleSeg2d)c).Radius;
                    double sweep = c is ArcSeg2d a2 ? Math.Abs(a2.Sweep) : MathX.TwoPi;
                    double step = 2 * Math.Acos(Math.Max(-1, 1 - tolerance / r));
                    int n = Math.Clamp((int)Math.Ceiling(sweep / Math.Max(step, 1e-6)), c is CircleSeg2d ? 8 : 1, 100000);
                    var pts = new List<Vec2d>(n + 1);
                    for (int i = 0; i <= n; i++) pts.Add(c.PointAt((double)i / n));
                    return pts;
                }
        }
        // Start from 16 equal parameter spans (so a curve that doubles back is not missed by one chord) and halve any
        // span whose chord is off the curve by more than the tolerance, at most 24 levels deep.
        const int N0 = 16;
        var result = new List<Vec2d> { c.PointAt(0) };
        void Rec(double t0, Vec2d p0, double t1, Vec2d p1, int depth)
        {
            double tm = 0.5 * (t0 + t1);
            var pm = c.PointAt(tm);
            bool ok = depth >= 24;
            if (!ok)
            {
                ok = true;
                foreach (var f in new[] { 0.25, 0.5, 0.75 })
                {
                    var q = f == 0.5 ? pm : c.PointAt(t0 + (t1 - t0) * f);
                    if (SegmentDistance(q, p0, p1) > tolerance) { ok = false; break; }
                }
            }
            if (ok) { result.Add(p1); return; }
            Rec(t0, p0, tm, pm, depth + 1);
            Rec(tm, pm, t1, p1, depth + 1);
        }
        var prev = result[0];
        for (int i = 1; i <= N0; i++)
        {
            double t0 = (double)(i - 1) / N0, t1 = (double)i / N0;
            var p1 = c.PointAt(t1);
            Rec(t0, prev, t1, p1, 0);
            prev = p1;
        }
        return result;
    }

    private static double SegmentDistance(Vec2d p, Vec2d a, Vec2d b)
    {
        var d = b - a; var l2 = d.LengthSquared;
        var t = l2 > 0 ? MathX.Clamp(Vec2d.Dot(p - a, d) / l2, 0, 1) : 0;
        return Vec2d.Distance(p, a + d * t);
    }
}
