using TarazedCad.Mathematics;
using SG = TarazedCad.Step.Geometry;

namespace TarazedCad.Kernel.Brep;

// STEP import, part 2: the file's curves and surfaces as this kernel's, and the repairs to where things lie.
//
// The STEP reader has curve and surface classes of its own (TarazedCad.Step.Geometry, in the file's length unit, made
// for drawing a mesh). Here each becomes the matching curve or surface of this kernel, in millimetres. A surface the
// file describes in a roundabout way is recognised for what it is: a straight line turned about an axis is a
// cylinder or a cone, a circle turned about an axis a ball or a ring, a line pushed along a direction a plane. (The
// kernel's operations know those surfaces well, and their faces can be handed to OpenCascade as what they are.)
//
// The repairs work from one idea: the surfaces of the faces are taken as true, and everything else is made to agree
// with them. A corner belongs where its faces meet, so it is moved there. An edge belongs where its two faces meet,
// so an edge whose curve is not there is drawn again: points along the file's curve are each brought onto both
// faces, and the edge becomes the straight line or the circle through them if they lie on one, otherwise a smooth
// spline through them with more points added until it stays on both faces everywhere.
//
// That idea runs out where the file's faces do not meet at all in the place the file says they do, which files
// from other programs do have: a rounded corner whose cylinder stops a quarter of a micron short of the flat it
// should run into (or pokes that far through it: two faces that should touch along a line then cross in two lines,
// a hundredth of a millimetre to either side); four flat faces round one corner that have no one point in common;
// a step a hundredth of a millimetre high that the program writing the file drew as one corner. Those programs
// work with a tolerance on each edge and corner and never notice. Here such a corner and the edges at it are kept
// where the file has them, each edge with the gap measured along it (Edge.Slack: how far the edge is from its two
// faces at the worst). That is allowed up to `Loose`; the solid is then a proper one in everything but those gaps,
// and the import's warnings say how many edges and how wide.

internal sealed partial class StepSolid
{
    // ------------------------------------------------------------------------------------------------ curves

    /// <summary>
    /// The file's curve as a curve of this kernel (millimetres); null for a kind there is no match for.
    /// <paramref name="reversed"/>: the file wraps the curve in a "run it backwards" marker; the curve given back runs
    /// its own way and the caller turns the edge instead. <paramref name="start"/> and <paramref name="end"/>: the
    /// edge's two corners (millimetres), for a curve that has no ends of its own (without them, as for the curve a
    /// surface is turned or pushed from, there is no match for such a curve).
    /// </summary>
    private Curve3? CurveOf(SG.Curve3? c, out bool reversed) => CurveOf(c, null, null, out reversed);

    private Curve3? CurveOf(SG.Curve3? c, Vec3d? from, Vec3d? to, out bool reversed)
    {
        reversed = false;
        while (c is SG.ReversedCurve back) { reversed = !reversed; c = back.Base; }
        double k = _mm;
        switch (c)
        {
            // A hyperbola or a parabola has no end, and this kernel has no curve of either kind: the stretch
            // between the edge's two corners is taken, which a spline of degree 2 with one weight draws exactly.
            // (Its middle pole is where the tangents at the two ends cross. For a hyperbola from t0 to t1 that is
            // the point at their mean drawn in towards the centre by cosh of half their difference, and that same
            // number is the pole's weight; for a parabola the weight is 1.)
            case SG.HyperbolaCurve h when from is { } start && to is { } end:
            {
                double t0 = h.Project(start / k), t1 = h.Project(end / k);
                if (t0 > t1) (t0, t1) = (t1, t0);
                if (!(t1 - t0 > 1e-12)) return null;
                double mid = 0.5 * (t0 + t1), w = Math.Cosh(0.5 * (t1 - t0));
                var pole = h.F.O + (h.F.X * (h.A * Math.Cosh(mid)) + h.F.Y * (h.B * Math.Sinh(mid))) / w;
                return new BSpline3(2, new double[] { 0, 0, 0, 1, 1, 1 }, new[] { h.At(t0) * k, pole * k, h.At(t1) * k }, new[] { 1, w, 1 });
            }
            case SG.ParabolaCurve q when from is { } start && to is { } end:
            {
                double t0 = q.Project(start / k), t1 = q.Project(end / k);
                if (t0 > t1) (t0, t1) = (t1, t0);
                if (!(t1 - t0 > 1e-12)) return null;
                var pole = q.F.O + q.F.X * (q.Focal * t0 * t1) + q.F.Y * (q.Focal * (t0 + t1));
                return new BSpline3(2, new double[] { 0, 0, 0, 1, 1, 1 }, new[] { q.At(t0) * k, pole * k, q.At(t1) * k });
            }
            case SG.LineCurve l: return new Line3(l.O * k, l.Dir);
            case SG.CircleCurve o when o.R > 0: return new Ellipse3(o.F.O * k, o.F.X * (o.R * k), o.F.Y * (o.R * k));
            case SG.EllipseCurve o when o.A > 0 && o.B > 0: return new Ellipse3(o.F.O * k, o.F.X * (o.A * k), o.F.Y * (o.B * k));
            case SG.BSplineCurve b: return new BSpline3(b.B.Degree, b.B.Knots, b.P.Select(p => p * k).ToArray(), b.W);
            case SG.PolylineCurve p when p.P.Length >= 2:
            {
                // Straight pieces from point to point: a spline of degree 1 through the points, one unit of
                // parameter per piece.
                int n = p.P.Length;
                var knots = new double[n + 2];
                for (int i = 0; i < n; i++) knots[i + 1] = i;
                knots[n + 1] = n - 1;
                return new BSpline3(1, knots, p.P.Select(q => q * k).ToArray());
            }
            default: return null;
        }
    }

    // ------------------------------------------------------------------------------------------------ surfaces

    private readonly Dictionary<SG.Surface3, (Surface? Surface, bool Turned)> _surfaces = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The file's surface as a surface of this kernel (millimetres); null for a kind there is no match for.
    /// <paramref name="turned"/>: our surface's own normal points the other way from the file's. Faces of the file on
    /// the same surface get the same surface object here.
    /// </summary>
    private Surface? SurfaceOf(SG.Surface3? s, out bool turned)
    {
        turned = false;
        if (s == null) return null;
        if (_surfaces.TryGetValue(s, out var known)) { turned = known.Turned; return known.Surface; }
        double k = _mm;
        Surface? made = s switch
        {
            SG.PlaneSurface p => new PlaneSurface(p.F.O * k, p.F.X, p.F.Y),
            SG.CylinderSurface c when c.R > 0 => new CylinderSurface(c.F.O * k, c.F.X * (c.R * k), c.F.Y * (c.R * k), c.F.Z),
            // STEP measures a cone's v along its slanted side; here v is the height, and the radius grows by tan α per unit of it.
            SG.ConeSurface c when Math.Abs(Math.Cos(c.Alpha)) > 1e-9 => new ConeSurface(c.F.O * k, c.F.X, c.F.Y, c.F.Z, c.R0 * k, Math.Tan(c.Alpha)),
            SG.SphereSurface c when c.R > 0 => new SphereSurface(c.F.O * k, c.F.X * (c.R * k), c.F.Y * (c.R * k), c.F.Z * (c.R * k)),
            SG.TorusSurface t when t.Minor > 0 && t.Major > 0 => Ring(t, out turned),
            SG.RevolutionSurface r => Revolved(r, out turned),
            SG.ExtrusionSurface x => Extruded(x),
            SG.BSplineSurface b => Spline(b, out turned),
            SG.OffsetSurface o => Offset(o, out turned),
            _ => null,
        };
        _surfaces[s] = (made, turned);
        return made;
    }

    /// <summary>
    /// An offset surface: the surface a fixed distance off the basis as this kernel has it. The distance is along
    /// the file's normal of the basis; where ours points the other way (the basis was turned), the distance
    /// changes sign with it.
    /// </summary>
    /// <remarks>
    /// A plane, a round cylinder, cone, ball or ring moved out is again one of its own kind, and is made as that:
    /// a plane further along, a cylinder or ball of another radius, a cone of the same slope (wider by the
    /// distance over the cosine of its half angle at every height), a ring with a thicker or thinner tube. Off a
    /// free-form surface (a spline: the inside of a blown bottle), a curve pushed along a line or a curve turned
    /// about an axis, there is no simpler kind to be, and it is this kernel's own offset surface: the basis and
    /// the distance, exact.
    /// </remarks>
    private string? _offsetWhy;

    /// <summary>
    /// Declines a face on an offset surface that has a crease within the face: the offset is as far in as the basis
    /// bends there, and what the file describes is no smooth surface. Asked over the face's own stretch of (u, v)
    /// only, from its finished boundary.
    /// </summary>
    private void FoldCheck(F f)
    {
        if (f.S is not OffsetSurface o) return;
        double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
        foreach (var loop in _bounds[f])
            foreach (var p in Polygon(loop))
            {
                u0 = Math.Min(u0, p.X); u1 = Math.Max(u1, p.X); v0 = Math.Min(v0, p.Y); v1 = Math.Max(v1, p.Y);
            }
        if (!(u1 > u0) || !(v1 > v0)) return;
        // (Further in than the basis bends all over the face is no fold: the offset has come out the other side,
        // as at the small rounds of a hollowed bottle. Only a crease within the face is.)
        if (o.Creases(u0, u1, v0, v1))
            throw Declined($"one of its faces lies on an offset by {Math.Abs(o.D):0.###} mm of a surface that bends exactly that tightly within the face (the offset has a crease there)");
    }

    private Surface? Offset(SG.OffsetSurface o, out bool turned)
    {
        var basis = SurfaceOf(o.Basis, out turned);
        if (basis == null) { _offsetWhy = $"an offset of a surface this kernel does not have ({o.Basis.GetType().Name})"; return null; }
        double d = (turned ? -o.D : o.D) * _mm;
        // Which way a round surface's own normal points: away from its axis (or centre) when its three directions
        // are a right hand's, towards it when a left hand's.
        static double Hand(Vec3d a, Vec3d b, Vec3d c) => Vec3d.Dot(Vec3d.Cross(a, b), c) < 0 ? -1 : 1;
        Surface? Not(string what) { _offsetWhy = what; return null; }
        switch (basis)
        {
            case PlaneSurface flat:
                return new PlaneSurface(flat.O + Vec3d.Cross(flat.X, flat.Y).Normalized() * d, flat.X, flat.Y);
            case CylinderSurface c when c.TryRound(out _, out double r):
            {
                double to = r + Hand(c.A, c.B, c.C) * d;
                if (!(to > 1e-9)) return Not($"an offset by {Math.Abs(d):0.###} mm of a cylinder of radius {r:0.###} mm, as far in as its axis or further");
                return new CylinderSurface(c.O, c.A * (to / r), c.B * (to / r), c.C);
            }
            case SphereSurface b when b.TryRound(out double r):
            {
                double to = r + Hand(b.A, b.B, b.C) * d;
                if (!(to > 1e-9)) return Not($"an offset by {Math.Abs(d):0.###} mm of a ball of radius {r:0.###} mm, as far in as its centre or further");
                return new SphereSurface(b.O, b.A * (to / r), b.B * (to / r), b.C * (to / r));
            }
            case ConeSurface k when k.TryRound(out _) && k.DR != 0:
            {
                // In millimetres the radius at v is a·(R0 + v·DR) and the height rise·v. Moved out by d square to
                // the slanted side, the radius at each height is d / cos α more, α the half angle: the same cone,
                // slid along its axis. (The part where the radius is positive, which is where a file's faces are.)
                double a = k.A.Length, rise = k.C.Length, tan = a * k.DR / rise;
                double r0 = k.R0 + Hand(k.A, k.B, k.C) * d * Math.Sqrt(1 + tan * tan) / a;
                // (Kept measured from this side of its tip: started at the tip itself if the tip has passed the start.)
                return r0 >= 0 ? new ConeSurface(k.O, k.A, k.B, k.C, r0, k.DR) : new ConeSurface(k.O + k.C * (-r0 / k.DR), k.A, k.B, k.C, 0, k.DR);
            }
            case TorusSurface t when t.TryRound(out double scale) && t.R > t.Rt:
            {
                double to = t.Rt + Hand(t.A, t.B, t.C) * d / scale;
                if (!(to > 1e-9 / scale) || !(to < t.R)) return Not($"an offset by {Math.Abs(d):0.###} mm of a ring that leaves it no ring (its tube {t.Rt * scale:0.###} mm, the ring {t.R * scale:0.###} mm)");
                return new TorusSurface(t.O, t.A, t.B, t.C, t.R, to);
            }
            case FreeSurface free:
                // (Whether it folds over itself is asked face by face, over the part each face uses: FoldCheck. A
                // basis often runs on past its faces, and bends tightly out there where nothing lies on it.)
                return new OffsetSurface(free, d, free.UFirst, free.ULast, free.VFirst, free.VLast);
            case ExtrusionSurface { Basis: BSpline3 pushed } swept:
                // From end to end of the curve; how far along the push the solid reaches is known once its edges
                // are (SetReach).
                return Reaching(new OffsetSurface(swept, d, pushed.First, pushed.Last, -1, 1));
            case ExtrusionSurface { Basis: Ellipse3 oval } swept:
                // An ellipse pushed along a line is this kernel's cylinder with unequal axes, which knows it goes round.
                return Reaching(new OffsetSurface(new CylinderSurface(oval.O, oval.A, oval.B, swept.D), d, 0, MathX.TwoPi, -1, 1));
            case RevolutionSurface { Gen: BSpline3 turnedCurve } round:
                return new OffsetSurface(round, d, 0, MathX.TwoPi, turnedCurve.First, turnedCurve.Last);
            default:
                return Not($"an offset of a {basis.GetType().Name}, which is not made yet");
        }
    }

    /// <summary>Offset surfaces off a curve pushed along a line: how far along the push they are used is still to be set.</summary>
    private readonly List<OffsetSurface> _reaching = new();
    private OffsetSurface Reaching(OffsetSurface s) { _reaching.Add(s); return s; }

    /// <summary>
    /// Gives each offset of a pushed curve its stretch along the push: as far as the solid reaches that way, and
    /// a tenth more at each end. (A pushed curve goes on for ever along its line; an offset surface is measured,
    /// searched and stepped along in proportion to the stretch it is used over, and has to be told it.)
    /// </summary>
    private void SetReach()
    {
        if (_reaching.Count == 0) return;
        var points = new List<Vec3d>();
        foreach (var v in _vertices.Values) points.Add(v.Root.P);
        foreach (var e in _edges.Values)
        {
            if (e.Guide == null && !(e.T1 > e.T0)) continue;
            for (int k = 1; k < 8; k++) points.Add(e.At(k / 8.0));
        }
        foreach (var s in _reaching)
        {
            // S(u, v) = C(u) + v·D, and the offset moves a point square to D: a point's v is how far along D it
            // lies beyond the curve's point. Between the least and the most that can be for any point of the solid.
            var (curve, along, from, to) = s.Basis switch
            {
                ExtrusionSurface x => (x.Basis, x.D, s.UFirst, s.ULast),
                CylinderSurface c => ((Curve3)new Ellipse3(c.O, c.A, c.B), c.C, 0.0, MathX.TwoPi),
                _ => throw Declined("one of its faces lies on an offset surface that could not be measured"),
            };
            double dd = along.LengthSquared, cLow = double.MaxValue, cHigh = double.MinValue, pLow = double.MaxValue, pHigh = double.MinValue;
            for (int k = 0; k <= 64; k++) { double h = Vec3d.Dot(curve.At(from + (to - from) * k / 64), along) / dd; cLow = Math.Min(cLow, h); cHigh = Math.Max(cHigh, h); }
            foreach (var p in points) { double h = Vec3d.Dot(p, along) / dd; pLow = Math.Min(pLow, h); pHigh = Math.Max(pHigh, h); }
            if (!(pHigh >= pLow)) continue;
            double low = pLow - cHigh, high = pHigh - cLow, more = 0.1 * Math.Max(high - low, 1e-6);
            s.Reach(low - more, high + more);
        }
    }

    /// <summary>
    /// A ring. One whose tube is wider than the ring itself passes through itself on the axis, and STEP says which
    /// part a face is on: the outer part (shaped like an apple) or the inner (like a lemon). Ours describes the lemon
    /// as the same ring seen from the far side of the axis (a negative ring radius), with its normal pointing into
    /// the tube where STEP's points out of it.
    /// </summary>
    private Surface Ring(SG.TorusSurface t, out bool turned)
    {
        double k = _mm;
        turned = t.Minor >= t.Major && t.Inner;
        return new TorusSurface(t.F.O * k, t.F.X, t.F.Y, t.F.Z, (turned ? -t.Major : t.Major) * k, t.Minor * k);
    }

    /// <summary>A curve turned about an axis: a cylinder, cone, ball or ring where it is one, else a surface of revolution.</summary>
    private Surface? Revolved(SG.RevolutionSurface r, out bool turned)
    {
        turned = false;
        var gen = CurveOf(r.C, out _);
        if (gen == null) return null;
        Vec3d o = r.O * _mm, z = r.A.Normalized(), x = z.AnyPerpendicular().Normalized(), y = Vec3d.Cross(z, x);
        var local = Mat4d.FromBasis(o, x, y, z);
        var plain = new RevolutionSurface(local, gen.Transformed(local.Inverse()));

        // From a point to the axis: the part of (p − o) square to the axis.
        Vec3d FromAxis(Vec3d p) { var rel = p - o; return rel - z * Vec3d.Dot(rel, z); }
        Surface? simple = null;
        if (gen is Line3 line)
        {
            var d = line.D.Normalized();
            double along = Vec3d.Dot(d, z);
            var foot = FromAxis(line.P);
            if (Math.Abs(Math.Abs(along) - 1) < 1e-12)
            {
                // Parallel to the axis: a cylinder.
                double radius = foot.Length;
                if (radius > 1e-9) { var ax = foot / radius; simple = new CylinderSurface(o, ax * radius, Vec3d.Cross(z, ax) * radius, z); }
            }
            else if (Math.Abs(along) > 1e-9 && Math.Abs(Vec3d.Dot(Vec3d.Cross(z, d), line.P - o)) <= 1e-10 * (1 + (line.P - o).Length))
            {
                // Leaning, and in one plane with the axis: a cone. Described from a point of the line that is not
                // on the axis: its distance from the axis, its height, and how fast the distance grows with height.
                var q = foot.Length > 1e-6 ? line.P : line.P + d;
                var out_ = FromAxis(q);
                double radius = out_.Length;
                if (radius > 1e-9)
                {
                    var ax = out_ / radius;
                    simple = new ConeSurface(o + z * Vec3d.Dot(q - o, z), ax, Vec3d.Cross(z, ax), z, radius, Vec3d.Dot(d, ax) / along);
                }
            }
        }
        else if (gen is Ellipse3 circle && circle.IsCircle(out double rc))
        {
            var normal = Vec3d.Cross(circle.A, circle.B).Normalized();
            var rel = circle.O - o;
            // The circle's plane holds the axis: a ball when its centre is on the axis, a ring when the whole circle is to one side.
            if (Math.Abs(Vec3d.Dot(normal, z)) < 1e-12 && Math.Abs(Vec3d.Dot(normal, rel)) <= 1e-10 * (1 + rel.Length))
            {
                var foot = FromAxis(circle.O);
                double major = foot.Length;
                if (major <= 1e-10 * rc) simple = new SphereSurface(circle.O, x * rc, y * rc, z * rc);
                else if (major > rc * (1 + 1e-9)) { var ax = foot / major; simple = new TorusSurface(o + z * Vec3d.Dot(rel, z), ax, Vec3d.Cross(z, ax), z, major, rc); }
            }
        }
        if (simple == null) return plain;
        // Does the simpler surface's normal point the same way as the turned curve's? Asked at a point that is not on the axis.
        foreach (double v in gen is Line3 ? new[] { 0.0, 1, -1, 2.5 } : new[] { 0.3, 1.3, 2.3 })
        {
            plain.Eval(0.7, v, out var p, out var su, out var sv);
            var n = Vec3d.Cross(su, sv);
            if (n.Length <= 1e-9 * su.Length * sv.Length || su.Length <= 1e-9) continue;
            var uv = simple.Inverse(p, new Vec2d(double.NaN, double.NaN));
            turned = Vec3d.Dot(n, simple.Normal(uv.X, uv.Y)) < 0;
            return simple;
        }
        return plain;
    }

    /// <summary>A curve pushed along a direction: a plane for a straight line, a cylinder for a circle pushed square to itself.</summary>
    private Surface? Extruded(SG.ExtrusionSurface x)
    {
        var basis = CurveOf(x.C, out _);
        if (basis == null) return null;
        var d = x.D.Normalized();
        if (basis is Line3 line)
        {
            var ax = line.D.Normalized();
            var n = Vec3d.Cross(ax, d);
            // (The plane's normal ax × (n × ax) = n is the swept surface's own, line direction × push direction.)
            return n.Length > 1e-12 ? new PlaneSurface(line.P, ax, Vec3d.Cross(n.Normalized(), ax)) : null;
        }
        // A cylinder's formula is the swept circle's own, point for point: O + A·cos u + B·sin u + D·v.
        if (basis is Ellipse3 circle && circle.IsCircle(out _) && Vec3d.Cross(Vec3d.Cross(circle.A, circle.B).Normalized(), d).Length < 1e-12)
            return new CylinderSurface(circle.O, circle.A, circle.B, d);
        return new ExtrusionSurface(basis, d);
    }

    /// <summary>
    /// A spline surface. This kernel's can close on themselves in u only, so one that closes in v is read with u and
    /// v swapped (which turns its normal over); one that closes both ways is not read. One with a side shrunk to
    /// a point along an end of u is swapped as well.
    /// </summary>
    private Surface? Spline(SG.BSplineSurface b, out bool turned)
    {
        turned = false;
        int nu = b.P.GetLength(0), nv = b.P.GetLength(1);
        var poles = new Vec3d[nu, nv];
        var box = Box3d.Empty;
        for (int i = 0; i < nu; i++)
            for (int j = 0; j < nv; j++) { poles[i, j] = b.P[i, j] * _mm; box.Add(poles[i, j]); }
        // Closed the way this kernel judges it: the first and last rows of control points are the same.
        double same = 1e-10 * Math.Max(box.Diagonal, 1e-12);
        bool closedU = nu >= 4, closedV = nv >= 4;
        for (int j = 0; j < nv && closedU; j++) closedU = Vec3d.Distance(poles[0, j], poles[nu - 1, j]) <= same;
        for (int i = 0; i < nu && closedV; i++) closedV = Vec3d.Distance(poles[i, 0], poles[i, nv - 1]) <= same;
        if (closedU && closedV) return null;
        // A side shrunk to a point (a three-sided patch: one whole row of control points in one place) is wanted
        // at an end of v as well, where this kernel has its poles: a boundary that passes the point there gets the
        // collapsed edge that takes it from one line of the surface to another. Shrunk along an end of u, the
        // boundary would pass the point with nothing between its two edges; this kernel takes that for joined (it
        // is, on the surface), but OpenCascade, handed the face, follows the boundary in (u, v), finds it open
        // and calls the solid invalid. So such a patch is read with u and v swapped too.
        bool Shrunk(bool alongU, int row)
        {
            Vec3d first = alongU ? poles[row, 0] : poles[0, row];
            for (int k = 1; k < (alongU ? nv : nu); k++)
                if (Vec3d.Distance(alongU ? poles[row, k] : poles[k, row], first) > same) return false;
            return true;
        }
        bool pointAtU = !closedU && !closedV && (Shrunk(true, 0) || Shrunk(true, nu - 1)) && !Shrunk(false, 0) && !Shrunk(false, nv - 1);
        if (!closedV && !pointAtU) return new BSplineSurface(b.BU.Degree, b.BV.Degree, b.BU.Knots, b.BV.Knots, poles, b.W);
        var swapped = new Vec3d[nv, nu];
        double[,]? weights = b.W == null ? null : new double[nv, nu];
        for (int i = 0; i < nu; i++)
            for (int j = 0; j < nv; j++) { swapped[j, i] = poles[i, j]; if (weights != null) weights[j, i] = b.W![i, j]; }
        turned = true;
        return new BSplineSurface(b.BV.Degree, b.BU.Degree, b.BV.Knots, b.BU.Knots, swapped, weights);
    }

    // ------------------------------------------------------------------------------------------------ onto the faces

    /// <summary>
    /// A point brought onto all the given surfaces at once, by the shortest step that would do it if each were flat
    /// where the point is nearest to it, repeated. (One surface: its nearest point. Two: a point of the line they
    /// meet in. Three: the point they meet in.) <paramref name="near"/> remembers each surface's (u, v) between calls.
    /// </summary>
    /// <returns>The point, and how far it still is from the furthest of the surfaces.</returns>
    private (Vec3d P, double Off) Onto(Vec3d x, IReadOnlyList<Surface> on, Vec2d[] near)
    {
        double off = 0, before = double.MaxValue;
        int stalled = 0;
        for (int it = 0; it < 40; it++)
        {
            // Each surface asks for the point to move d along its normal n. All of them at once, as nearly as can
            // be: the step s that makes the sum of (n·s − d)² smallest, which is the solution of (Σ n nᵀ) s = Σ n d.
            double a00 = 0, a01 = 0, a02 = 0, a11 = 0, a12 = 0, a22 = 0;
            var rhs = Vec3d.Zero;
            off = 0;
            for (int i = 0; i < on.Count; i++)
            {
                near[i] = on[i].Inverse(x, near[i]);
                var gap = on[i].At(near[i].X, near[i].Y) - x;
                double far = gap.Length;
                off = Math.Max(off, far);
                if (far <= 1e-14 * _size) continue;
                // Along the surface's normal there; straight towards its nearest point where that is not the same
                // thing (at the tip of a cone, say, where there is no one normal).
                var n = on[i].Normal(near[i].X, near[i].Y);
                double d = Vec3d.Dot(gap, n);
                // (A cone answers "where is this point" with the place at the point's own height, which is not
                // its nearest: the way there leans from the normal by the cone's half angle, sixty degrees and
                // more on a wide countersink. The step along the normal is the right one all the same; it lands
                // on the cone's own line through that place. Only at the tip is there no normal to go by.)
                bool leaning = on[i] is ConeSurface cone && Math.Abs(cone.R0 + near[i].Y * cone.DR) * cone.A.Length > 1e-6 * _size && Math.Abs(d) > 1e-3 * far;
                if (!(Math.Abs(d) > 0.5 * far) && !leaning) { n = gap / far; d = far; }
                a00 += n.X * n.X; a01 += n.X * n.Y; a02 += n.X * n.Z; a11 += n.Y * n.Y; a12 += n.Y * n.Z; a22 += n.Z * n.Z;
                rhs += n * d;
            }
            // There, or as near as the surfaces' own arithmetic allows (well inside the tolerance and no longer improving).
            if (off <= 1e-13 * _size || (off <= 0.01 * _tol && off > 0.5 * before)) break;
            // No nearer than it was, three times running: the surfaces have no point in common near here (they stop
            // short of each other), and the place between them has been reached.
            stalled = off > 0.9 * before ? stalled + 1 : 0;
            if (stalled >= 3) break;
            before = off;
            // A little is added to the diagonal: where the surfaces leave a direction free (along the line two of
            // them meet in) the step then has no part in that direction, and where two are nearly parallel it
            // does not run off sideways.
            double damp = 1e-6 * (a00 + a11 + a22);
            a00 += damp; a11 += damp; a22 += damp;
            double c00 = a11 * a22 - a12 * a12, c01 = a02 * a12 - a01 * a22, c02 = a01 * a12 - a02 * a11;
            double det = a00 * c00 + a01 * c01 + a02 * c02;
            if (!(Math.Abs(det) > 0)) break;
            double c11 = a00 * a22 - a02 * a02, c12 = a01 * a02 - a00 * a12, c22 = a00 * a11 - a01 * a01;
            x += new Vec3d(
                (c00 * rhs.X + c01 * rhs.Y + c02 * rhs.Z) / det,
                (c01 * rhs.X + c11 * rhs.Y + c12 * rhs.Z) / det,
                (c02 * rhs.X + c12 * rhs.Y + c22 * rhs.Z) / det);
        }
        return (x, off);
    }

    /// <summary>
    /// The "nowhere in particular" to start asking a surface for a point's (u, v) from. Most surfaces take "not a
    /// number" for that; a swept or turned curve searches round the place it is given, so it is given zero.
    /// </summary>
    private static Vec2d Blind(Surface s) => s is ExtrusionSurface or RevolutionSurface ? new Vec2d(0, 0) : new Vec2d(double.NaN, double.NaN);
    private static Vec2d[] NoHints(IReadOnlyList<Surface> on) => on.Select(Blind).ToArray();

    private readonly HashSet<V> _moved = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The widest gap between an edge and its faces that is kept as the file has it (see the file's header): a
    /// twentieth of a millimetre (<see cref="Strict"/>), less on a solid smaller than five millimetres (a hundredth of
    /// its size). Wider than that, the solid is read as a mesh as before; or, where loose solids are asked for
    /// (StepIn.LooseSolids), built a second time allowing up to <see cref="Loosest"/> and marked as built loosely.
    /// </summary>
    private double Loose => Math.Min(_limit, 0.01 * _size);

    /// <summary>The widest gap kept on an ordinary reading, mm.</summary>
    public const double Strict = 0.05;
    /// <summary>
    /// The widest gap kept on a loose reading, mm. (Set by the one file of the 177 counted that needed it, v143: its
    /// worst corner is 0.101 mm from where its faces meet. Above it the faces of that file start to lose real
    /// features 0.1 mm wide, and the volume starts to depend on the limit.)
    /// </summary>
    public const double Loosest = 0.11;

    /// <summary>
    /// The solid was declined because a corner or an edge is further from its faces than <see cref="Loose"/> allows:
    /// a reading with a wider limit could build it (the other reasons it may be declined would stand).
    /// </summary>
    public bool DeclinedForGaps { get; private set; }

    private KernelException Gap(string why) { DeclinedForGaps = true; return Declined(why); }

    /// <summary>Corners whose faces have no point in common where the file has the corner.</summary>
    private readonly HashSet<V> _looseCorners = new(ReferenceEqualityComparer.Instance);
    /// <summary>Those of them that were moved to a place where their faces do meet.</summary>
    private readonly HashSet<V> _met = new(ReferenceEqualityComparer.Instance);

    /// <summary>How many edges are kept beside their faces, and the widest gap among them (mm).</summary>
    public int LooseEdges { get; private set; }
    public double WidestGap { get; private set; }

    /// <summary>How far a point is from the furthest of some surfaces.</summary>
    private static double Beside(Vec3d p, IReadOnlyList<Surface> on)
    {
        double far = 0;
        foreach (var s in on)
        {
            var uv = s.Inverse(p, Blind(s));
            far = Math.Max(far, Vec3d.Distance(s.At(uv.X, uv.Y), p));
        }
        return far;
    }

    /// <summary>Every corner is put where the faces round it meet.</summary>
    private void HealCorners()
    {
        var on = new Dictionary<V, List<Surface>>(ReferenceEqualityComparer.Instance);
        void Add(V v, Surface s)
        {
            if (!on.TryGetValue(v, out var list)) on[v] = list = new List<Surface>();
            if (!list.Contains(s)) list.Add(s);
        }
        foreach (var f in _faces)
            foreach (var l in f.Loops)
            {
                if (l.Point != null) Add(l.Point, f.S);
                foreach (var (e, _) in l.Items) { Add(e.A, f.S); Add(e.B, f.S); }
            }
        int moved = 0;
        foreach (var (v, list) in on)
        {
            // A corner at a pole or tip belongs exactly there (the seam and the collapsed edge end at it), not
            // merely somewhere on the surface nearby.
            var start = v.P;
            foreach (var pole in list.SelectMany(Poles))
                if (Vec3d.Distance(pole, v.P) <= Reach && Vec3d.Distance(pole, v.P) > 0) { start = pole; break; }
            var (p, off) = Onto(start, list, NoHints(list));
            double shift = Vec3d.Distance(p, v.P);
            if (off > 0.3 * _tol || shift > Reach)
            {
                // The faces do not meet where the file has the corner (see the file's header). The corner stays where
                // the file has it, or goes to the place nearest to all the faces if that is next to it and nearer to
                // them (not to a true meeting point far off along two faces that only just cross). Its edges are
                // measured for their gap when they are healed.
                // (Next to a pole or tip of one of the faces, it is that point: the edges into it end there. Next to
                // it by as little as the faces are apart here, that is: the small end of a taper is corners near a
                // tip that are not at it.)
                double apart = Beside(v.P, list);
                foreach (var pole in list.SelectMany(Poles))
                    if (Vec3d.Distance(pole, v.P) <= Math.Min(Loose, 4 * apart + Reach) && Beside(pole, list) <= Loose
                        && !on.Keys.Any(o => !ReferenceEquals(o, v) && Vec3d.Distance(o.P, pole) <= Math.Max(Near, Vec3d.Distance(pole, v.P))))
                    { (p, off, shift) = (pole, 0, 0); if (pole != v.P) { v.P = pole; _moved.Add(v); } break; }
                // (How far the file's corner is from its faces: no further than from the place they meet, plus
                // what that place itself is off them. Asked of each face on its own, a spline surface can answer
                // with a point of it that is not its nearest, and the corner then seems eight times further off
                // than the meeting place next to it.)
                double here = Math.Min(Beside(v.P, list), shift + off);
                bool better = off < here && shift <= 2 * here + Reach;
                // (Only where the file's own corner is not far beside its faces, twice what a loose edge is
                // allowed at most: further off, the file is not trusted, however well its faces meet somewhere else.)
                if (here > 2 * Loose || (better ? off : here) > Loose) throw Gap($"one of its corners is not where its faces meet (off by {Math.Max(off, shift):G3} mm)");
                _looseCorners.Add(v);
                if (!better || shift == 0) continue;
                v.P = p;
                _moved.Add(v);
                // (Moved to a place where its faces do meet: only further from where the file had it than a
                // corner is moved without remark. An edge into it that cannot be kept as the file has it has a
                // line of meeting to be drawn on after all.)
                if (off <= 0.3 * _tol) _met.Add(v);
                continue;
            }
            if (shift == 0) continue;
            if (shift > EndTol) moved++;
            v.P = p;
            _moved.Add(v);
        }
        Repaired("corners moved to where their faces meet", moved);
    }

    /// <summary>
    /// An edge with a corner of the solid lying on it part way along is divided there, and the corner is the
    /// corner of both halves. (A rib whose end comes down exactly on the edge of a wall: the file gives the wall's
    /// edge whole, from one end of the wall to the other, and the rib's corner as a corner of the rib only. This
    /// kernel wants every corner that is on an edge to be one of the edge's own: a display mesh is closed only if
    /// both faces at an edge are drawn with the same points along it, and the solid is refused otherwise.)
    /// </summary>
    private void DivideAtCorners()
    {
        var corners = new HashSet<V>(ReferenceEqualityComparer.Instance);
        foreach (var f in _faces)
            foreach (var l in f.Loops)
            {
                if (l.Point != null) corners.Add(l.Point);
                foreach (var (e, _) in l.Items) { corners.Add(e.A); corners.Add(e.B); }
            }
        // Which skin each edge and corner belongs to (faces joined through the edges they share are one skin). A
        // corner of one skin on an edge of another is not a corner left out of an edge: the two skins touch, and
        // the "solid" is several bodies that lean on each other, written as one (an assembly exported as a single
        // solid with every part after the first called a hollow in it). That is no solid of this kernel's: the
        // skins are passed up, for each to be read again by itself as a body of its own (StepIn.Read).
        var skin = new int[_faces.Count];
        for (int i = 0; i < skin.Length; i++) skin[i] = i;
        int Skin(int i) { while (skin[i] != i) i = skin[i] = skin[skin[i]]; return i; }
        var faceOf = new Dictionary<E, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < _faces.Count; i++)
            foreach (var l in _faces[i].Loops)
                foreach (var (e, _) in l.Items)
                {
                    if (faceOf.TryGetValue(e, out int other)) skin[Skin(i)] = Skin(other);
                    else faceOf[e] = i;
                }
        var skinsAt = new Dictionary<V, HashSet<int>>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < _faces.Count; i++)
            foreach (var l in _faces[i].Loops)
            {
                void At(V v) => (skinsAt.TryGetValue(v, out var set) ? set : skinsAt[v] = new HashSet<int>()).Add(Skin(i));
                if (l.Point != null) At(l.Point);
                foreach (var (e, _) in l.Items) { At(e.A); At(e.B); }
            }
        // A pole of a ball that one of the ball's own edges runs through is a corner too, though the file has none
        // there. (Half a ball standing on its side: its rim is a half circle that passes over the ball's pole, and
        // the file gives the rim as one edge. In the ball's own longitude and latitude that edge goes up one line
        // of longitude to the pole and comes down another, half a turn away: two straight stretches with a jump
        // between them, which no one trace can follow. Divided at the pole, each half is a plain line of
        // longitude, and the jump is the collapsed edge every boundary through a pole gets.) The same on a spline
        // surface that ends in a point.
        for (int i = 0; i < _faces.Count; i++)
        {
            if (_faces[i].S is not (SphereSurface or FreeSurface)) continue;
            foreach (var pole in Poles(_faces[i].S))
                foreach (var l in _faces[i].Loops)
                    foreach (var (e, _) in l.Items)
                    {
                        if (e.Curve == null || e.Guide != null || !(e.T1 > e.T0)) continue;
                        if (Vec3d.Distance(pole, e.A.P) <= Near || Vec3d.Distance(pole, e.B.P) <= Near) continue;
                        int nearest = 0;
                        double least = double.MaxValue;
                        for (int k = 0; k <= 16; k++)
                        {
                            double d = Vec3d.DistanceSquared(e.Curve.At(e.T0 + (e.T1 - e.T0) * k / 16), pole);
                            if (d < least) { least = d; nearest = k; }
                        }
                        double t = e.Curve.ParamOf(pole, e.T0 + (e.T1 - e.T0) * nearest / 16);
                        if (!(t > e.T0) || !(t < e.T1)) t = e.Curve.ParamOf(pole, 0.5 * (e.T0 + e.T1));
                        if (!(t > e.T0) || !(t < e.T1) || Vec3d.Distance(e.Curve.At(t), pole) > _tol) continue;
                        // (One corner for a pole, however many edges and faces pass through it.)
                        var at = corners.FirstOrDefault(v => Vec3d.Distance(v.P, pole) <= Near);
                        if (at == null) { corners.Add(at = new V { P = pole }); skinsAt[at] = new HashSet<int>(); }
                        skinsAt[at].Add(Skin(i));
                    }
        }

        // The corners by where they are, in cubes as wide as the longest edge is long or a hundredth of the
        // solid, whichever is less: an edge asks only the cubes its own box reaches.
        double cube = Math.Max(0.01 * _size, 4 * _tol);
        var cubes = new Dictionary<(long, long, long), List<V>>();
        static long Cell(double x, double cube) => (long)Math.Floor(x / cube);
        foreach (var v in corners)
        {
            var key = (Cell(v.P.X, cube), Cell(v.P.Y, cube), Cell(v.P.Z, cube));
            (cubes.TryGetValue(key, out var list) ? list : cubes[key] = new List<V>()).Add(v);
        }
        var parts = new Dictionary<E, List<E>>(ReferenceEqualityComparer.Instance);
        foreach (var e in _edges.Values.ToList())
        {
            if (e.Curve == null || e.Guide != null || !(e.T1 > e.T0)) continue;
            // Where the edge is: its points at sixteen places, and each stretch between them stays within its own
            // length of both its ends.
            var along = new Vec3d[17];
            var box = Box3d.Empty;
            for (int k = 0; k <= 16; k++) box.Add(along[k] = e.Curve.At(e.T0 + (e.T1 - e.T0) * k / 16));
            double pad = e.Curve is Line3 ? 2 * _tol : Vec3d.Distance(box.Min, box.Max) / 8 + 2 * _tol;
            // (An edge whose box reaches more cubes than there are corners asks every corner instead.)
            long x0 = Cell(box.Min.X - pad, cube), x1 = Cell(box.Max.X + pad, cube), y0 = Cell(box.Min.Y - pad, cube), y1 = Cell(box.Max.Y + pad, cube), z0 = Cell(box.Min.Z - pad, cube), z1 = Cell(box.Max.Z + pad, cube);
            IEnumerable<V> Nearby()
            {
                if ((double)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > corners.Count) { foreach (var v in corners) yield return v; yield break; }
                for (long x = x0; x <= x1; x++)
                    for (long y = y0; y <= y1; y++)
                        for (long z = z0; z <= z1; z++)
                            if (cubes.TryGetValue((x, y, z), out var list))
                                foreach (var v in list) yield return v;
            }
            Stretches? fine = e.Curve is Line3 ? null : new Stretches(e.Curve, e.T0, e.T1, _size);
            List<(double T, V At)>? on = null;
            foreach (var v in Nearby())
            {
                if (ReferenceEquals(v, e.A) || ReferenceEquals(v, e.B)) continue;
                var p = v.P;
                if (p.X < box.Min.X - pad || p.X > box.Max.X + pad || p.Y < box.Min.Y - pad || p.Y > box.Max.Y + pad || p.Z < box.Min.Z - pad || p.Z > box.Max.Z + pad) continue;
                // (Near the curve at all: a thread's edge winds round the whole screw, the box of it holds every
                // corner the screw has, and each was looked for along it, three hundred thousand searches for
                // corners that were nowhere near.)
                if (fine != null && !fine.Value.Near(p, 2 * _tol)) continue;
                // From the nearest of the sixteen places.
                int nearest = 0;
                for (int k = 1; k <= 16; k++) if (Vec3d.DistanceSquared(along[k], p) < Vec3d.DistanceSquared(along[nearest], p)) nearest = k;
                double t = e.Curve.ParamOf(p, e.T0 + (e.T1 - e.T0) * nearest / 16);
                // (On a whole circle the place nearest its start may be given as just before the start, a turn
                // back: asked again from the middle, it is given within the edge.)
                if (!(t > e.T0) || !(t < e.T1)) t = e.Curve.ParamOf(p, 0.5 * (e.T0 + e.T1));
                if (!(t > e.T0) || !(t < e.T1) || Vec3d.Distance(e.Curve.At(t), p) > _tol) continue;
                // (Not a corner that is at one of the edge's own ends as nearly as corners are told apart: those
                // are joined, or were found too far apart to be.)
                if (Vec3d.Distance(p, e.A.P) <= Near || Vec3d.Distance(p, e.B.P) <= Near) continue;
                if (faceOf.TryGetValue(e, out int face) && !skinsAt[v].Contains(Skin(face)))
                    throw new SeveralBodies(AsRead(Enumerable.Range(0, _faces.Count).GroupBy(Skin)), touching: true);
                (on ??= new List<(double, V)>()).Add((t, v));
            }
            if (on == null) continue;
            on.Sort((a, b) => a.T.CompareTo(b.T));
            var pieces = new List<E>();
            double from = e.T0; V start = e.A;
            foreach (var (t, v) in on)
            {
                if (!(t > from)) continue;
                pieces.Add(new E { Curve = e.Curve, T0 = from, T1 = t, A = start, B = v, Uses = e.Uses, Slack = e.Slack });
                from = t; start = v;
            }
            pieces.Add(new E { Curve = e.Curve, T0 = from, T1 = e.T1, A = start, B = e.B, Uses = e.Uses, Slack = e.Slack });
            parts[e] = pieces;
        }
        if (parts.Count == 0) return;
        Repaired("edges divided at a corner that lies on them", parts.Count);
        foreach (var f in _faces)
            foreach (var l in f.Loops)
            {
                if (!l.Items.Any(i => parts.ContainsKey(i.Edge))) continue;
                var items = new List<(E Edge, bool Fwd)>();
                foreach (var (e, fwd) in l.Items)
                {
                    if (!parts.TryGetValue(e, out var pieces)) { items.Add((e, fwd)); continue; }
                    // (Run backwards, the halves come in the other order.)
                    foreach (var piece in fwd ? pieces : Enumerable.Reverse(pieces)) items.Add((piece, fwd));
                }
                l.Items = items;
            }
        long made = _edges.Count == 0 ? 0 : Math.Min(0, _edges.Keys.Min());
        foreach (var (e, pieces) in parts)
        {
            foreach (var id in _edges.Where(kv => ReferenceEquals(kv.Value, e)).Select(kv => kv.Key).ToList()) _edges.Remove(id);
            foreach (var piece in pieces) _edges[--made] = piece;
        }
    }


    /// <summary>The points at which a surface shrinks to nothing: a cone's tip, a ball's poles, where a self-crossing ring meets its axis, a spline surface's collapsed end.</summary>
    private IEnumerable<Vec3d> Poles(Surface s)
    {
        switch (s)
        {
            case SphereSurface b: yield return b.O + b.C; yield return b.O - b.C; break;
            case ConeSurface k when k.DR != 0: yield return k.O + k.C * (-k.R0 / k.DR); break;
            case TorusSurface t when t.Rt >= Math.Abs(t.R):
            {
                double v = Math.Acos(-t.R / t.Rt);
                yield return t.O + t.C * (t.Rt * Math.Sin(v)); yield return t.O - t.C * (t.Rt * Math.Sin(v));
                break;
            }
            case FreeSurface f:
                foreach (double v in new[] { f.VFirst, f.VLast })
                    if (Collapsed(s, new Vec2d(f.UFirst, v)) && Collapsed(s, new Vec2d(0.5 * (f.UFirst + f.ULast), v))) yield return s.At(f.UFirst, v);
                break;
        }
    }

    /// <summary>Every edge is checked against its two faces and its corners, and drawn again if it is not where they are.</summary>
    private void HealEdges()
    {
        var on = new Dictionary<E, List<Surface>>(ReferenceEqualityComparer.Instance);
        foreach (var f in _faces)
            foreach (var l in f.Loops)
                foreach (var (e, _) in l.Items)
                {
                    if (!on.TryGetValue(e, out var list)) on[e] = list = new List<Surface>();
                    if (!list.Contains(f.S)) list.Add(f.S);
                }
        int redrawn = 0, nudged = 0;
        foreach (var (e, list) in on)
        {
            bool free = _noCurve.Contains(e);
            var (curve, t0, t1, guide) = (e.Curve, e.T0, e.T1, e.Guide);
            // An edge at a corner whose faces do not meet there cannot lie on its faces all the way: it is not drawn
            // again (there is no line of meeting to draw it on) but kept, with its gap.
            bool atLoose = _looseCorners.Contains(e.A) || _looseCorners.Contains(e.B);
            try
            {
                if (e.Guide == null)
                {
                    Reanchor(e);
                    if (Fits(e, list)) continue;
                    if (Nudged(e, list) || AlongTheSurface(e, list)) { nudged++; continue; }
                    if (atLoose) throw Gap("one of its edges is not where its faces meet");
                    var was = e.Curve!;
                    double a = e.T0, b = e.T1;
                    e.Guide = s => was.At(a + (b - a) * s);
                }
                else if (atLoose && !free) throw Gap("one of its edges is not where its faces meet");
                Redraw(e, list, free, fit: false);
                redrawn++;
            }
            catch (KernelException)
            {
                // Not where its faces meet, and not to be drawn where they do (they do not, near enough; or more
                // edges of this solid would be fitted splines than it can carry): the file's own curve, made to
                // end at its corners, if that is beside the faces by no more than is allowed.
                (e.Curve, e.T0, e.T1, e.Guide) = (curve, t0, t1, guide);
                if (Kept(e, list)) continue;
                // Too far from its faces to be kept: drawn where they meet after all, as a fitted spline if it has
                // to be (what a file needs whose faces are sound and whose edges are rough).
                (e.Curve, e.T0, e.T1, e.Guide) = (curve, t0, t1, guide);
                bool noMeeting = (_looseCorners.Contains(e.A) && !_met.Contains(e.A)) || (_looseCorners.Contains(e.B) && !_met.Contains(e.B));
                if (noMeeting && !free) throw;
                if (e.Guide == null)
                {
                    Reanchor(e);
                    var was = e.Curve!;
                    double a = e.T0, b = e.T1;
                    e.Guide = s => was.At(a + (b - a) * s);
                }
                // From further off than the first time, if the edge is: as rough an edge as that (an arc where
                // a cylinder meets a spline surface in no arc, a quarter of a millimetre out half way along)
                // lies no nearer to the true line than its gap, and the line is looked for up to four gaps away.
                // Its corners are where the faces meet (it is not at a loose one), so the line found runs from
                // the one to the other. Not for a gap of more than a fiftieth of the solid's size: a file that
                // far out is not rough but wrong.
                double gap = Gap(e, list);
                Redraw(e, list, free, fit: true, gap <= 0.02 * _size ? Math.Max(Reach, 4 * gap) : Reach);
                redrawn++;
                if (gap > Loose) Repaired("edges further from their faces than is kept drawn where the faces meet");
            }
        }
        Repaired("edges moved to end at their corners", nudged);
        Repaired("edges drawn again where their faces meet", redrawn);
    }

    /// <summary>The widest gap between an edge as it stands and its faces, asked at 33 places along it.</summary>
    private static double Gap(E e, List<Surface> on)
    {
        double gap = 0;
        foreach (var s in on)
        {
            var near = Blind(s);
            for (int k = 0; k <= 32; k++)
            {
                var p = e.At(k / 32.0);
                near = s.Inverse(p, near);
                gap = Math.Max(gap, Vec3d.Distance(s.At(near.X, near.Y), p));
            }
        }
        return gap;
    }

    /// <summary>
    /// Keeps an edge where the file has it although its faces do not meet there: the file's curve, moved just
    /// enough to end at its corners, with the widest gap between it and its faces as the edge's slack. False when
    /// the gap is wider than <see cref="Loose"/>.
    /// </summary>
    private bool Kept(E e, List<Surface> on)
    {
        if (e.Guide == null) Reanchor(e);
        if (e.Guide != null || !(Ended(e) || Slid(e)))
        {
            // No curve of a kind that can simply be moved (an ellipse, a spline with weights, no curve at all): a
            // smooth curve through points of what there is, each moved by its share of what the two ends have to
            // move by to reach the corners. As few pieces as follow it closely (every piece is a stretch more to
            // measure whenever the solid is measured).
            Func<double, Vec3d> along = e.Guide ?? (s => e.Curve!.At(e.T0 + (e.T1 - e.T0) * s));
            Vec3d da = e.A.P - along(0), db = e.B.P - along(1);
            if (Math.Max(da.Length, db.Length) > Loose) return false;
            Vec3d At(double s) => along(s) + da * (1 - s) + db * s;
            const double h = 1e-4;
            Vec3d Slope(double s) { double lo = Math.Max(0, s - h), hi = Math.Min(1, s + h); return (At(hi) - At(lo)) / (hi - lo); }
            BSpline3? fitted = null;
            for (int pieces = 4; pieces <= 32; pieces *= 2)
            {
                var knots = new List<double> { 0, 0, 0, 0 };
                var poles = new List<Vec3d> { e.A.P };
                for (int i = 1; i <= pieces; i++)
                {
                    double s0 = (double)(i - 1) / pieces, s1 = (double)i / pieces;
                    poles.Add((i == 1 ? e.A.P : At(s0)) + Slope(s0) * ((s1 - s0) / 3)); poles.Add((i == pieces ? e.B.P : At(s1)) - Slope(s1) * ((s1 - s0) / 3)); poles.Add(i == pieces ? e.B.P : At(s1));
                    for (int k = 0; k < (i == pieces ? 4 : 3); k++) knots.Add(s1);
                }
                fitted = new BSpline3(3, knots.ToArray(), poles.ToArray());
                double strays = 0;
                for (int i = 0; i < pieces; i++) strays = Math.Max(strays, Vec3d.Distance(fitted.At((i + 0.5) / pieces), At((i + 0.5) / pieces)));
                if (strays <= _tol) break;
            }
            e.Curve = fitted; e.T0 = 0; e.T1 = 1;
        }
        e.Guide = null;
        if (!(e.T1 > e.T0)) return false;
        double gap = Math.Max(Vec3d.Distance(e.Curve!.At(e.T0), e.A.P), Vec3d.Distance(e.Curve.At(e.T1), e.B.P));
        foreach (var s in on)
        {
            var near = Blind(s);
            for (int k = 0; k <= 32; k++)
            {
                var p = e.Curve.At(e.T0 + (e.T1 - e.T0) * k / 32);
                near = s.Inverse(p, near);
                gap = Math.Max(gap, Vec3d.Distance(s.At(near.X, near.Y), p));
            }
        }
        if (gap > Loose) return false;
        // (A little over what was measured: the check looks at other places along the edge.)
        e.Slack = 1.25 * gap + 0.3 * _tol;
        LooseEdges++;
        WidestGap = Math.Max(WidestGap, gap);
        return true;
    }

    /// <summary>
    /// A seam (an edge with the same face on both sides) that runs along one of the surface's own lines of constant
    /// u, as nearly every seam does, is made exactly that line between its corners. False when the corners are not
    /// on one such line.
    /// </summary>
    private bool AlongTheSurface(E e, List<Surface> on)
    {
        if (on.Count != 1 || ReferenceEquals(e.A, e.B)) return false;
        var s = on[0];
        // The line through the middle of the edge (at a pole every such line passes, so the corners cannot say which).
        var middle = e.Curve!.At(0.5 * (e.T0 + e.T1));
        if (Iso(s, false, s.Inverse(middle, Blind(s)).X) is not { } line) return false;
        double ta = line.ParamOf(e.A.P, double.NaN), tb = line.ParamOf(e.B.P, ta);
        if (Vec3d.Distance(line.At(ta), e.A.P) > EndTol || Vec3d.Distance(line.At(tb), e.B.P) > EndTol || ta == tb) return false;
        var (was, t0, t1) = (e.Curve, e.T0, e.T1);
        // The edge keeps the way it runs (from A to B). Where that is against the surface's line, the line is turned
        // round: the same curve with its parameter negated.
        if (tb < ta)
        {
            Curve3? back = line switch
            {
                Line3 l => new Line3(l.P, -l.D),
                Ellipse3 c => new Ellipse3(c.O, c.A, -c.B),
                BSpline3 b => new BSpline3(b.Degree, b.Knots.Reverse().Select(k => -k).ToArray(), b.Poles.Reverse().ToArray(), b.Weights?.Reverse().ToArray()),
                _ => null,
            };
            if (back == null) return false;
            line = back; ta = -ta; tb = -tb;
        }
        e.Curve = line; e.T0 = ta; e.T1 = tb;
        if (Fits(e, on)) return true;
        (e.Curve, e.T0, e.T1) = (was, t0, t1);
        return false;
    }

    /// <summary>
    /// The gentlest repair of an edge: the same kind of curve, moved just enough to end at its corners (the straight
    /// line through the two corners; the circle of the same radius, facing the same way, through them; the spline
    /// with its two end points put on them). Taken when that curve then lies on the edge's faces; false when it does
    /// not, or the curve is of another kind.
    /// </summary>
    /// <remarks>
    /// This is what a file written with too few digits needs: its lines are still lines and its circles circles,
    /// only a hair off. It also keeps an edge along which two faces touch without crossing (the side of a rounded
    /// corner) where the file has it: the line in which two such faces "meet" is not something that can be found
    /// from the faces to any accuracy, so there the file's own curve is the best there is.
    /// </remarks>
    private bool Nudged(E e, List<Surface> on)
    {
        var (was, t0, t1) = (e.Curve, e.T0, e.T1);
        if (!Ended(e)) return false;
        if (Fits(e, on)) return true;
        (e.Curve, e.T0, e.T1) = (was, t0, t1);
        return false;
    }

    /// <summary>
    /// A stretch of a spline (without weights) moved to end at its corners: every control point by its share of what
    /// the two ends have to move by, which moves every point of the curve by its own share (a spline's control
    /// points stand for places along it, and what is added to them evenly along is added to the curve evenly along).
    /// The curve keeps its pieces. False for any other curve.
    /// </summary>
    private bool Slid(E e)
    {
        if (e.Curve is not BSpline3 { Weights: null } b || ReferenceEquals(e.A, e.B) || !(e.T1 > e.T0)) return false;
        Vec3d da = e.A.P - b.At(e.T0), db = e.B.P - b.At(e.T1);
        var poles = (Vec3d[])b.Poles.Clone();
        for (int i = 0; i < poles.Length; i++)
        {
            // The place along the curve a control point stands for: the mean of the knots it spans.
            double at = 0;
            for (int k = 1; k <= b.Degree; k++) at += b.Knots[i + k];
            double s = (at / b.Degree - e.T0) / (e.T1 - e.T0);
            poles[i] += da * (1 - s) + db * s;
        }
        e.Curve = new BSpline3(b.Degree, b.Knots, poles);
        return true;
    }

    /// <summary>The edge's curve moved to end at its corners (see <see cref="Nudged"/>); false for a kind of curve that is not moved so.</summary>
    private bool Ended(E e)
    {
        bool closed = ReferenceEquals(e.A, e.B);
        double t0 = e.T0, t1 = e.T1;
        switch (e.Curve)
        {
            case Line3 when !closed:
                e.Curve = new Line3(e.A.P, e.B.P - e.A.P); e.T0 = 0; e.T1 = 1;
                break;
            case Ellipse3 c when c.IsCircle(out double r):
            {
                var n = Vec3d.Cross(c.A, c.B).Normalized();
                Vec3d centre;
                if (closed) centre = c.O + (e.A.P - c.At(e.T0));        // slid over to pass through its one corner
                else
                {
                    // Through both corners: the centre is on the line square to the chord through its middle, as
                    // far from it as the radius asks (a chord longer than the diameter makes the radius half the
                    // chord), on the side the file's centre is.
                    var chord = e.B.P - e.A.P;
                    double half = 0.5 * chord.Length;
                    if (!(half > 0)) return false;
                    chord /= 2 * half;
                    n = (n - chord * Vec3d.Dot(n, chord)).Normalized();
                    var side = Vec3d.Cross(n, chord);
                    double rise = Math.Sqrt(Math.Max(0, r * r - half * half));
                    var middle = (e.A.P + e.B.P) * 0.5;
                    centre = Vec3d.Dot(c.O - middle, side) >= 0 ? middle + side * rise : middle - side * rise;
                }
                var circle = new Ellipse3(centre, e.A.P - centre, Vec3d.Cross(n, e.A.P - centre));
                double sweep = closed ? MathX.TwoPi : circle.ParamOf(e.B.P, t1 - t0);
                if (!(sweep > 0)) sweep += MathX.TwoPi;
                e.Curve = circle; e.T0 = 0; e.T1 = sweep;
                break;
            }
            case BSpline3 b when e.T0 == b.First && e.T1 == b.Last && b.Knots[0] == b.Knots[b.Degree] && b.Knots[^1] == b.Knots[b.Poles.Length]:
            {
                // (A spline whose knots are stacked at both ends starts and ends at its first and last control points.)
                var poles = (Vec3d[])b.Poles.Clone();
                poles[0] = e.A.P; poles[^1] = e.B.P;
                e.Curve = new BSpline3(b.Degree, b.Knots, poles, b.Weights);
                break;
            }
            default: return false;
        }
        return true;
    }

    /// <summary>How many edges have been drawn again as fitted splines (see <see cref="Redraw"/>).</summary>
    private int _fitted;

    /// <summary>Edges the file gave no usable curve for (their guide is only a straight run between the corners).</summary>
    private readonly HashSet<E> _noCurve = new(ReferenceEqualityComparer.Instance);

    /// <summary>The edge's parameters again, at corners that have been moved.</summary>
    private void Reanchor(E e)
    {
        if (!_moved.Contains(e.A) && !_moved.Contains(e.B)) return;
        bool closed = ReferenceEquals(e.A, e.B);
        switch (e.Curve)
        {
            case Line3 line:
                e.T0 = line.ParamOf(e.A.P, e.T0); e.T1 = line.ParamOf(e.B.P, e.T1);
                break;
            case Ellipse3 round:
                e.T0 = round.ParamOf(e.A.P, e.T0);
                e.T1 = closed ? e.T0 + MathX.TwoPi : round.ParamOf(e.B.P, e.T1);
                break;
            case BSpline3 spline when !closed:
            {
                // (Only a small change is taken: at the join of a closed spline the search can answer with the other end.)
                double span = e.T1 - e.T0, ta = spline.ParamOf(e.A.P, e.T0), tb = spline.ParamOf(e.B.P, e.T1);
                if (Math.Abs(ta - e.T0) < 0.25 * span) e.T0 = ta;
                if (Math.Abs(tb - e.T1) < 0.25 * span) e.T1 = tb;
                break;
            }
        }
    }

    /// <summary>True when the edge's curve ends at its corners and lies on all its faces.</summary>
    /// <param name="hints">Where on each face the edge is, about, if that is known (else each face is asked blind).</param>
    private bool Fits(E e, List<Surface> on, Vec2d[]? hints = null)
    {
        var c = e.Curve!;
        if (!(e.T1 > e.T0)) return false;
        if (Vec3d.Distance(c.At(e.T0), e.A.P) > EndTol || Vec3d.Distance(c.At(e.T1), e.B.P) > EndTol) return false;
        for (int i = 0; i < on.Count; i++)
        {
            var s = on[i];
            var near = hints?[i] ?? Blind(s);
            for (int k = 1; k < 8; k++)
            {
                var p = c.At(e.T0 + (e.T1 - e.T0) * k / 8);
                near = s.Inverse(p, near);
                if (Vec3d.Distance(s.At(near.X, near.Y), p) > 0.3 * _tol) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Draws the edge again as the line in which its faces meet, from corner to corner, following its guide.
    /// </summary>
    /// <param name="free">The guide is only a straight run between the corners (the file had no curve): points may be
    /// brought onto the faces from as far as it takes.</param>
    /// <param name="fit">Whether the edge may be drawn as a fitted spline, where the line of meeting is no
    /// straight line, circle or ellipse. (That is the last resort: a fitted spline has a hundred pieces and more,
    /// each to be gone along whenever the solid is measured or drawn. An edge that is only a little beside its
    /// faces is better kept as the file has it: see <see cref="Kept"/>.)</param>
    /// <param name="reach">How far from the edge as it stands the line of meeting may be (<see cref="Reach"/>
    /// unless said).</param>
    private void Redraw(E e, List<Surface> on, bool free, bool fit, double reach = double.NaN)
    {
        if (double.IsNaN(reach)) reach = Reach;
        bool closed = ReferenceEquals(e.A, e.B);
        var near = NoHints(on);
        KernelException Lost() => Declined("one of its edges is not where its faces meet");
        Vec3d Exact(Vec3d guess)
        {
            var (p, off) = Onto(guess, on, near);
            // (From far off the steps may run out before the place is reached: taken up again from where they stopped.)
            for (int again = 0; again < 4 && off > 0.2 * _tol && off < 1e-3 * _size; again++) (p, off) = Onto(p, on, near);
            if (off > 0.2 * _tol || (!free && Vec3d.Distance(p, guess) > reach)) throw Lost();
            return p;
        }

        const int pieces = 16;
        var points = new List<Vec3d> { e.A.P };
        for (int i = 1; i < pieces; i++) points.Add(Exact(e.At((double)i / pieces)));
        points.Add(e.B.P);
        // How nearly the points have to lie on a line, circle or ellipse for the edge to be taken as one: about as
        // nearly as they lie on the faces. (The curve is checked against the faces afterwards, whatever it is.)
        double within = 0.03 * _tol;

        if (!closed && StraightThrough(points, within)) { e.Curve = new Line3(e.A.P, e.B.P - e.A.P); e.T0 = 0; e.T1 = 1; }
        else if (CircleThrough(points, closed, within) is { } arc) { e.Curve = arc.Circle; e.T0 = 0; e.T1 = arc.Sweep; }
        else if (EllipseThrough(points, closed, within) is { } oval) { e.Curve = oval.Ellipse; e.T0 = 0; e.T1 = oval.Sweep; }
        else
        {
            // (Each such edge costs every later measurement of the solid dearly, a hundred or more pieces of curve
            // to integrate along. A file that needs more than a few is not one to repair edge by edge.)
            if (!fit) throw Lost();
            if (++_fitted > 12) throw Declined("too many of its edges are not where its faces meet");
            // A smooth spline through the points, each piece leaving and arriving along the edge's direction there;
            // where it strays from the faces half way between two points, the exact point there is added.
            BSpline3? fitted = null;
            double length = 0;
            for (int round = 0; round < 14 && fitted == null; round++)
            {
                if (points.Count > 4000) throw Lost();
                var dirs = Directions(points, on, closed);
                var knots = new List<double> { 0, 0, 0, 0 };
                var poles = new List<Vec3d> { points[0] };
                length = 0;
                for (int i = 1; i < points.Count; i++)
                {
                    double h = Vec3d.Distance(points[i - 1], points[i]);
                    length += h;
                    poles.Add(points[i - 1] + dirs[i - 1] * (h / 3)); poles.Add(points[i] - dirs[i] * (h / 3)); poles.Add(points[i]);
                    for (int k = 0; k < (i == points.Count - 1 ? 4 : 3); k++) knots.Add(length);
                }
                var spline = new BSpline3(3, knots.ToArray(), poles.ToArray());
                var more = new List<(int At, Vec3d Point)>();
                double at = 0;
                for (int i = 1; i < points.Count; i++)
                {
                    double h = Vec3d.Distance(points[i - 1], points[i]);
                    var guess = spline.At(at + 0.5 * h);
                    var (exact, off) = Onto(guess, on, near);
                    if (off > 0.2 * _tol) throw Lost();
                    if (Vec3d.Distance(exact, guess) > 0.2 * _tol) more.Add((i, exact));
                    at += h;
                }
                if (more.Count == 0) { fitted = spline; break; }
                for (int m = more.Count - 1; m >= 0; m--) points.Insert(more[m].At, more[m].Point);
            }
            if (fitted == null || !(length > 0)) throw Lost();
            e.Curve = fitted; e.T0 = 0; e.T1 = length;
        }
        e.Guide = null;
        // (Each face asked from where the points just brought onto it were: asked blind, a spline surface that
        // the edge lies a little past the end of answers with its own last line.)
        if (!Fits(e, on, near)) throw Lost();
    }

    /// <summary>True when all the points lie on the straight line from the first to the last.</summary>
    internal static bool StraightThrough(List<Vec3d> points, double within)
    {
        Vec3d first = points[0], dir = points[^1] - first;
        double length = dir.Length;
        if (!(length > 100 * within)) return false;
        dir /= length;
        foreach (var x in points)
            if ((x - first - dir * Vec3d.Dot(x - first, dir)).Length > within) return false;
        return true;
    }

    /// <summary>
    /// The circle all the points lie on, starting at the first point (parameter 0) and turning the way the points
    /// run, with the angle it turns through to the last point (a full turn for a closed edge); null when they do not
    /// lie on a circle.
    /// </summary>
    internal static (Ellipse3 Circle, double Sweep)? CircleThrough(List<Vec3d> points, bool closed, double within)
    {
        int n = points.Count - 1;
        // Three points well apart give the plane, the centre and the radius; all the points must then fit.
        Vec3d a = points[0], b = points[closed ? n / 3 : n / 2], c = points[closed ? 2 * n / 3 : n];
        Vec3d ab = b - a, ac = c - a, cross = Vec3d.Cross(ab, ac);
        if (!(cross.Length > 1e-9 * ab.Length * ac.Length)) return null;
        var normal = cross.Normalized();
        var centre = a + (Vec3d.Cross(cross, ab) * ac.LengthSquared + Vec3d.Cross(ac, cross) * ab.LengthSquared) / (2 * cross.LengthSquared);
        double radius = Vec3d.Distance(a, centre);
        foreach (var x in points)
            if (Math.Abs(Vec3d.Dot(x - centre, normal)) > within || Math.Abs(Vec3d.Distance(x, centre) - radius) > within) return null;
        // (a, b, c run counter-clockwise about the normal their cross product gave.)
        var circle = new Ellipse3(centre, a - centre, Vec3d.Cross(normal, a - centre));
        return (circle, closed ? MathX.TwoPi : circle.ParamOf(points[n], Math.PI));
    }

    /// <summary>
    /// The ellipse all the points lie on (a flat cut slanting through a cylinder or cone), starting at the first point
    /// (parameter 0) and turning the way the points run, with the angle to the last point; null when they do not
    /// lie on an ellipse.
    /// </summary>
    internal static (Ellipse3 Ellipse, double Sweep)? EllipseThrough(List<Vec3d> points, bool closed, double within)
    {
        int n = points.Count - 1;
        // The plane: through the first point, square to the direction three well-spread points give. All points in it?
        Vec3d a = points[0], b = points[closed ? n / 3 : n / 2], c = points[closed ? 2 * n / 3 : n];
        var normal = Vec3d.Cross(b - a, c - a);
        if (!(normal.Length > 1e-9 * (b - a).Length * (c - a).Length)) return null;
        normal = normal.Normalized();
        Vec3d ex = (b - a).Normalized(), ey = Vec3d.Cross(normal, ex);
        double size = 0;
        var flat = new List<Vec2d>();
        foreach (var p in points)
        {
            if (Math.Abs(Vec3d.Dot(p - a, normal)) > within) return null;
            flat.Add(new Vec2d(Vec3d.Dot(p - a, ex), Vec3d.Dot(p - a, ey)));
            size = Math.Max(size, flat[^1].Length);
        }
        if (!(size > 0)) return null;
        // In the plane, scaled to about unit size: the curve A·x² + B·xy + C·y² + D·x + E·y + F = 0 with A + C = 1
        // through five of the points (five equations for A, B, D, E, F once C = 1 − A is put in).
        var q = flat.Select(p => p / size).ToList();
        var five = Enumerable.Range(0, 5).Select(i => q[closed ? i * n / 5 : i * n / 4]).ToList();
        var m = new double[5, 6];
        for (int i = 0; i < 5; i++)
        {
            double x = five[i].X, y = five[i].Y;
            m[i, 0] = x * x - y * y; m[i, 1] = x * y; m[i, 2] = x; m[i, 3] = y; m[i, 4] = 1; m[i, 5] = -y * y;
        }
        // (Elimination with the largest entry of each column brought up first.)
        for (int col = 0; col < 5; col++)
        {
            int best = col;
            for (int r = col + 1; r < 5; r++) if (Math.Abs(m[r, col]) > Math.Abs(m[best, col])) best = r;
            if (!(Math.Abs(m[best, col]) > 1e-12)) return null;
            for (int k = 0; k < 6; k++) (m[col, k], m[best, k]) = (m[best, k], m[col, k]);
            for (int r = 0; r < 5; r++)
            {
                if (r == col) continue;
                double f = m[r, col] / m[col, col];
                for (int k = col; k < 6; k++) m[r, k] -= f * m[col, k];
            }
        }
        double A = m[0, 5] / m[0, 0], B = m[1, 5] / m[1, 1], D = m[2, 5] / m[2, 2], E = m[3, 5] / m[3, 3], F = m[4, 5] / m[4, 4], C = 1 - A;
        // An ellipse (not a hyperbola or parabola), and every point on it: the curve's value at a point over its
        // slope there is how far off the point is.
        double disc = 4 * A * C - B * B;
        if (!(disc > 1e-9)) return null;
        foreach (var p in q)
        {
            double value = A * p.X * p.X + B * p.X * p.Y + C * p.Y * p.Y + D * p.X + E * p.Y + F;
            double slope = new Vec2d(2 * A * p.X + B * p.Y + D, B * p.X + 2 * C * p.Y + E).Length;
            if (!(slope > 0) || Math.Abs(value) / slope * size > within) return null;
        }
        // Centre (where the slope vanishes), then the two axes: the directions in which A·x² + B·xy + C·y² is
        // largest and smallest, each as long as brings the curve's value from the centre's to zero.
        double x0 = (B * E - 2 * C * D) / disc, y0 = (B * D - 2 * A * E) / disc;
        double k0 = -(A * x0 * x0 + B * x0 * y0 + C * y0 * y0 + D * x0 + E * y0 + F);
        double mean = 0.5 * (A + C), spread = Math.Sqrt(0.25 * (A - C) * (A - C) + 0.25 * B * B), l1 = mean + spread, l2 = mean - spread;
        if (!(k0 > 0) || !(l2 > 0)) return null;
        double turn = 0.5 * Math.Atan2(B, A - C);
        Vec2d d1 = new(Math.Cos(turn), Math.Sin(turn)), d2 = new(-d1.Y, d1.X);
        Vec3d In3(Vec2d v) => (ex * v.X + ey * v.Y) * size;
        Vec3d centre = a + In3(new Vec2d(x0, y0)), major = In3(d1) * Math.Sqrt(k0 / l1), minor = In3(d2) * Math.Sqrt(k0 / l2);
        // Described from the first point: an ellipse can be written from any of its points P as
        // centre + (P − centre)·cos t + W·sin t, where W is what P turns into a quarter of the way round.
        var along = new Ellipse3(centre, major, minor);
        double t0 = along.ParamOf(a, 0);
        Vec3d first = along.At(t0) - centre, quarter = along.At(t0 + Math.PI / 2) - centre;
        // (Turning the way the points run: towards the second point.)
        if (Vec3d.Dot(quarter, points[1] - a) < 0) quarter = -quarter;
        var ellipse = new Ellipse3(centre, first, quarter);
        if (Vec3d.Distance(ellipse.At(0), a) > within) return null;
        return (ellipse, closed ? MathX.TwoPi : ellipse.ParamOf(points[n], Math.PI));
    }

    /// <summary>
    /// The direction the edge runs in at each point: square to both faces' normals where two faces cross; where the
    /// faces touch instead (or there is only one, on a seam) the direction from the point before to the point after,
    /// laid into the face.
    /// </summary>
    internal static List<Vec3d> Directions(List<Vec3d> points, List<Surface> on, bool closed)
    {
        int n = points.Count - 1;
        var dirs = new List<Vec3d>(points.Count);
        var near = NoHints(on);
        for (int i = 0; i <= n; i++)
        {
            // Roughly: from the neighbours (round the join of a closed edge; from three points at an open end).
            Vec3d rough;
            if (closed && (i == 0 || i == n)) rough = points[1] - points[n - 1];
            else if (i == 0) rough = n >= 2 ? points[1] * 4 - points[0] * 3 - points[2] : points[1] - points[0];
            else if (i == n) rough = n >= 2 ? points[n] * 3 - points[n - 1] * 4 + points[n - 2] : points[n] - points[n - 1];
            else rough = points[i + 1] - points[i - 1];

            var normals = new List<Vec3d>();
            for (int k = 0; k < on.Count; k++)
            {
                near[k] = on[k].Inverse(points[i], near[k]);
                normals.Add(on[k].Normal(near[k].X, near[k].Y));
            }
            Vec3d dir = Vec3d.Zero;
            if (normals.Count == 2)
            {
                var cross = Vec3d.Cross(normals[0], normals[1]);
                if (cross.Length > 1e-4) dir = Vec3d.Dot(cross, rough) < 0 ? -cross : cross;
            }
            if (dir.Length == 0)
            {
                dir = rough;
                foreach (var normal in normals) dir -= normal * Vec3d.Dot(dir, normal);
            }
            dirs.Add(dir.Length > 0 ? dir.Normalized() : rough.Normalized());
        }
        return dirs;
    }
}
