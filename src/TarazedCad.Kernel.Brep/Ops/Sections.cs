using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// Where a plane cuts each kind of surface: the whole curves of intersection, before they are trimmed to a face.
/// </summary>
/// <remarks>
/// <para>
/// Every surface here is "a standard shape placed by three vectors" (a cylinder is the unit cylinder in the frame
/// O; A, B, C), so the work is done in that frame: a plane n·p = d reads there (n·A, n·B, n·C)·l = d − n·O, the
/// standard shape is cut, and the resulting line or ellipse is carried back by the same three vectors. That is exact
/// for squashed and sheared surfaces too, because lines and ellipses stay lines and ellipses.
/// </para>
/// <para>
/// Wherever it can be done, the curve is given the surface's own parameter (a circle round a cylinder runs by the
/// cylinder's angle u, a ruling by its height v), so its trace in the (u, v) plane is a straight line.
/// </para>
/// <para>
/// A cone cut along a parabola or hyperbola gives exact conic arcs (curves of the second degree with a weight), and a
/// torus cut at a slant, which is a curve of the fourth degree with no simpler form, a spline that follows it (see
/// <see cref="Trace"/>). Not covered yet, and refused with a <see cref="KernelException"/>: a turned curve's surface
/// cut by a plane that neither contains the axis nor is square to it, and a torus cut where the curve crosses itself.
/// </para>
/// </remarks>
internal static class Sections
{
    /// <summary>Relative size below which a number counts as zero in the unit-sized local frames.</summary>
    private const double Eps = 1e-12;
    /// <summary>How near to exactly touching (in the unit-sized local frames) counts as touching and not as two cuts a hair apart.</summary>
    private const double Touch = 1e-10;

    /// <summary>
    /// Whether the plane through <paramref name="through"/> with the unit normal <paramref name="n"/> is one that a
    /// turned curve's surface can be cut by here: square to its axis, or holding it. (Any other is refused by Of.)
    /// </summary>
    public static bool Covers(RevolutionSurface r, Vec3d n, Vec3d through)
    {
        Vec3d o = r.Local.TransformPoint(Vec3d.Zero), x = r.Local.TransformVector(Vec3d.UnitX), y = r.Local.TransformVector(Vec3d.UnitY), z = r.Local.TransformVector(Vec3d.UnitZ);
        var (nl, dl) = Local(o, x, y, z, n, Vec3d.Dot(n, through));
        double flat = Math.Sqrt(nl.X * nl.X + nl.Y * nl.Y), len = nl.Length;
        return flat <= Eps * len || Math.Abs(nl.Z) <= Eps * len && Math.Abs(dl) <= Eps * len * Math.Max(1, o.Length);
    }

    /// <summary>
    /// The curves in which the plane n·p = d (n a unit vector) cuts the surface. Lines are endless; ellipses are whole
    /// (parameter 0 … 2π). <paramref name="v0"/> … <paramref name="v1"/> and <paramref name="u0"/> … <paramref name="u1"/>:
    /// the part of the surface the face uses (only needed for swept curves, which are searched numerically).
    /// </summary>
    /// <param name="touching">Also give the line or circle along which the plane only touches the surface (a plane
    /// lying against a cylinder), which is no cut but is where two bodies resting on each other meet.</param>
    /// <param name="tol">How closely a curve that has no formula of its own (a ring cut at a slant) must follow the
    /// surface and the plane.</param>
    public static List<Curve3> Of(Surface s, Vec3d n, double d, double u0, double u1, double v0, double v1, bool touching = false, double tol = 0, List<Vec3d>? crossings = null)
    {
        var cuts = new List<Curve3>();
        switch (s)
        {
            case PlaneSurface p:
                {
                    var normal = Vec3d.Cross(p.X, p.Y);
                    var dir = Vec3d.Cross(normal, n);
                    if (dir.Length <= Eps * normal.Length) break; // parallel
                    // A point of the line: from O along the in-plane direction square to the line, until n·p = d.
                    var w = Vec3d.Cross(normal, dir);
                    cuts.Add(new Line3(p.O + w * ((d - Vec3d.Dot(n, p.O)) / Vec3d.Dot(n, w)), dir.Normalized()));
                    break;
                }
            case CylinderSurface c:
                Cylinder(cuts, c.O, c.A, c.B, c.C, n, d, touching);
                break;
            case ConeSurface k:
                if (Math.Abs(k.DR) < 1e-300) Cylinder(cuts, k.O, k.A * k.R0, k.B * k.R0, k.C, n, d, touching);
                else Cone(cuts, k, n, d, touching, u0, u1, v0, v1);
                break;
            case SphereSurface sp:
                {
                    var (nl, dl) = Local(sp.O, sp.A, sp.B, sp.C, n, d);
                    double len = nl.Length, dist = dl / len;
                    // Misses, or only touches. A ball that dips into the plane by less than the tolerance touches it:
                    // the ball a round's corner is shaped with is set against three faces of a body, and where those
                    // are a thousand-millionth of a turn off square (as faces from a sketch are) it stands that much
                    // of its radius through one of them. The circle it would cut there is the root of that across,
                    // thousands of times the tolerance, round the very point where the ball's own edges end.
                    double least = Math.Min(sp.A.Length, Math.Min(sp.B.Length, sp.C.Length));
                    if (Math.Abs(dist) >= 1 - Math.Max(Touch, least > 0 ? tol / least : 0)) break;
                    var unit = nl / len;
                    double rho = Math.Sqrt(1 - dist * dist);
                    // Square to the polar axis the circle is a parallel and runs by the longitude u.
                    bool parallel = Math.Sqrt(nl.X * nl.X + nl.Y * nl.Y) <= Eps * len;
                    Vec3d e1 = parallel ? Vec3d.UnitX : Vec3d.Cross(Vec3d.UnitZ, unit).Normalized();
                    Vec3d e2 = parallel ? Vec3d.UnitY : Vec3d.Cross(unit, e1);
                    cuts.Add(Place(sp.O, sp.A, sp.B, sp.C, unit * dist, e1 * rho, e2 * rho));
                    break;
                }
            case TorusSurface t:
                {
                    var (nl, dl) = Local(t.O, t.A, t.B, t.C, n, d);
                    double flat = Math.Sqrt(nl.X * nl.X + nl.Y * nl.Y), len = nl.Length;
                    if (flat <= Eps * len)
                    {
                        // Square to the axis at height h: the tube is cut where r·sin v = h, twice; each a circle
                        // round the axis of radius R + r·cos v.
                        double h = dl / nl.Z, q = h / t.Rt;
                        if (Math.Abs(Math.Abs(q) - 1) <= Touch)
                        {
                            // Lying on the ring: the circle along its top (or underneath).
                            if (touching) cuts.Add(Place(t.O, t.A, t.B, t.C, new Vec3d(0, 0, h), Vec3d.UnitX * t.R, Vec3d.UnitY * t.R));
                            break;
                        }
                        if (Math.Abs(q) >= 1) break;
                        double va = Math.Asin(q);
                        foreach (double v in new[] { va, Math.PI - va })
                        {
                            double rho = t.R + t.Rt * Math.Cos(v);
                            if (Math.Abs(rho) > Eps * (Math.Abs(t.R) + Math.Abs(t.Rt))) cuts.Add(Place(t.O, t.A, t.B, t.C, new Vec3d(0, 0, h), Vec3d.UnitX * rho, Vec3d.UnitY * rho));
                        }
                    }
                    else if (Math.Abs(nl.Z) <= Eps * len && Math.Abs(dl) <= Eps * len * (Math.Abs(t.R) + Math.Abs(t.Rt)))
                    {
                        // Through the axis: the tube's own circle on each side, running by v.
                        double ua = Math.Atan2(-nl.X, nl.Y);
                        foreach (double u in new[] { ua, ua + Math.PI })
                        {
                            var radial = new Vec3d(Math.Cos(u), Math.Sin(u), 0);
                            cuts.Add(Place(t.O, t.A, t.B, t.C, radial * t.R, radial * t.Rt, Vec3d.UnitZ * t.Rt));
                        }
                    }
                    else
                    {
                        // At a slant: a curve of the fourth degree, followed along the tube's circles. The circle at
                        // u is cut where (R + r·cos v)·g + nz·r·sin v = d, with g = nx·cos u + ny·sin u: twice, at
                        // equal angles either side of the direction (r·g, r·nz), or not at all.
                        double[]? Roots(double u)
                        {
                            double g = nl.X * Math.Cos(u) + nl.Y * Math.Sin(u);
                            double a = t.Rt * g, b = t.Rt * nl.Z, c = dl - t.R * g, reach = Math.Sqrt(a * a + b * b);
                            if (!(reach > Math.Abs(c))) return Array.Empty<double>();
                            double towards = Math.Atan2(b, a), spread = Math.Acos(c / reach);
                            return new[] { towards - spread, towards + spread };
                        }
                        double unit = n.Length, size = (t.A.Length + t.B.Length + t.C.Length) * (Math.Abs(t.R) + Math.Abs(t.Rt)) / 3;
                        double within = tol > 0 ? tol : 1e-8 * size;
                        // Or the other way: followed along the circles round the axis. The one at v (radius
                        // ρ = R + r·cos v, height r·sin v) is cut where ρ·flat·cos(u − φ) = d − nz·r·sin v, φ
                        // being where the plane's normal points: twice, at equal angles either side of φ, or not
                        // at all. That is the way to go when the plane passes close by the axis and nearly along
                        // it: the cut then goes all the way round the tube within a sliver of u (two near circles,
                        // each crossed by the tube's circles at hardly any u at all: looked for by u, they are
                        // not found), while every circle round the axis meets the plane.
                        double towardsNormal = Math.Atan2(nl.Y, nl.X);
                        double[]? RootsRound(double v)
                        {
                            double rho = t.R + t.Rt * Math.Cos(v), c = (dl - nl.Z * t.Rt * Math.Sin(v)) / (rho * flat);
                            if (!(Math.Abs(c) < 1)) return Array.Empty<double>();
                            double spread = Math.Acos(c);
                            return new[] { towardsNormal - spread, towardsNormal + spread };
                        }
                        const int looks = 720;
                        int Reached(Func<double, double[]?> roots) { int k = 0; for (int i = 0; i < looks; i++) if (roots(MathX.TwoPi * i / looks) is { Length: 2 }) k++; return k; }
                        int byTube = Reached(Roots);
                        bool round = byTube < looks / 4 && Reached(RootsRound) > byTube;
                        Func<Vec3d, double> off = p => Math.Max(Math.Abs(Vec3d.Dot(n, p) - d) / unit, Math.Abs(t.Offset(p, new Vec2d(double.NaN, double.NaN))));
                        var traced = round
                            ? Trace.Closed(RootsRound, (v, u) => t.At(u, v), MathX.TwoPi, off, within, whole: true, turn: MathX.TwoPi, pinches: crossings)
                            : Trace.Closed(Roots, (u, v) => t.At(u, v), MathX.TwoPi, off, within, whole: true, turn: MathX.TwoPi, pinches: crossings);
                        if (traced == null) throw new KernelException("The Tarazed kernel cannot cut a torus where the cut crosses itself or only touches it.");
                        cuts.AddRange(traced);
                    }
                    break;
                }
            case RevolutionSurface r:
                {
                    Vec3d o = r.Local.TransformPoint(Vec3d.Zero), x = r.Local.TransformVector(Vec3d.UnitX), y = r.Local.TransformVector(Vec3d.UnitY), z = r.Local.TransformVector(Vec3d.UnitZ);
                    var (nl, dl) = Local(o, x, y, z, n, d);
                    double flat = Math.Sqrt(nl.X * nl.X + nl.Y * nl.Y), len = nl.Length;
                    if (flat <= Eps * len)
                    {
                        // Square to the axis: a circle for each place the generating curve reaches that height.
                        foreach (double v in r.Gen.PlaneRoots(Vec3d.UnitZ, dl / nl.Z, v0, v1))
                        {
                            var g = r.Gen.At(v);
                            if (g.X * g.X + g.Y * g.Y > 1e-24) cuts.Add(Place(o, x, y, z, new Vec3d(0, 0, g.Z), new Vec3d(g.X, g.Y, 0), new Vec3d(-g.Y, g.X, 0)));
                        }
                    }
                    else if (Math.Abs(nl.Z) <= Eps * len && Math.Abs(dl) <= Eps * len * Math.Max(1, o.Length))
                    {
                        // Through the axis: the generating curve itself, turned to each side.
                        double ua = Math.Atan2(-nl.X, nl.Y);
                        foreach (double u in new[] { ua, ua + Math.PI }) cuts.Add(r.Gen.Transformed(r.Local * Mat4d.Rotate(Vec3d.UnitZ, u)));
                    }
                    else throw new KernelException("The Tarazed kernel cannot cut a turned curve's surface at a slant yet.");
                    break;
                }
            case ExtrusionSurface x:
                {
                    double along = Vec3d.Dot(n, x.D);
                    if (Math.Abs(along) <= Eps * x.D.Length)
                    {
                        // Parallel to the sweep: a straight line wherever the basis curve passes through the plane.
                        foreach (double u in x.Basis.PlaneRoots(n, d, u0, u1)) cuts.Add(new Line3(x.Basis.At(u), x.D));
                    }
                    else
                    {
                        // Otherwise the basis curve pushed along D onto the plane: p + D·(d − n·p)/(n·D), an affine
                        // map, so the result is a curve of the same kind with the same parameter u.
                        var k = x.D / along;
                        var m = new Mat4d(
                            1 - k.X * n.X, -k.X * n.Y, -k.X * n.Z, k.X * d,
                            -k.Y * n.X, 1 - k.Y * n.Y, -k.Y * n.Z, k.Y * d,
                            -k.Z * n.X, -k.Z * n.Y, 1 - k.Z * n.Z, k.Z * d,
                            0, 0, 0, 1);
                        cuts.Add(x.Basis.Transformed(m));
                    }
                    break;
                }
            default: throw new KernelException("The Tarazed kernel cannot cut this kind of surface yet.");
        }
        return cuts;
    }

    /// <summary>
    /// A cone cut along a parabola or a hyperbola (the plane is as steep as the cone's side, or steeper): the arcs of
    /// it that lie in the given stretch of the cone, each exactly, as a conic arc.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Such a curve runs off to infinity, so only the part in the face's own (u, v) rectangle (and a little beyond)
    /// is made. It is followed by the cone's rulings: the ruling at u meets the plane at the height
    /// v = (d − R0·g) / (DR·g + nz), g = nx·cos u + ny·sin u, and not at all where that denominator vanishes (the one
    /// or two directions in which the curve runs off). The arcs are the runs of u for which v stays in the rectangle.
    /// </para>
    /// <para>
    /// An arc of a conic is exactly a three-point curve of the second degree with a weight on its middle point (1
    /// for a parabola, more for a hyperbola): its ends, the point where the tangents at the ends cross, and the
    /// weight that makes it pass through one more point of the true curve.
    /// </para>
    /// </remarks>
    private static void Open(List<Curve3> cuts, ConeSurface k, Vec3d nl, double dl, double u0, double u1, double v0, double v1)
    {
        double Down(double u) => k.DR * (nl.X * Math.Cos(u) + nl.Y * Math.Sin(u)) + nl.Z;
        double Height(double u) => (dl - k.R0 * (nl.X * Math.Cos(u) + nl.Y * Math.Sin(u))) / Down(u);
        Vec3d Local(double u) { double v = Height(u), r = k.R0 + k.DR * v; return new Vec3d(r * Math.Cos(u), r * Math.Sin(u), v); }
        Vec3d World(Vec3d l) => k.O + k.A * l.X + k.B * l.Y + k.C * l.Z;
        // Along the curve: square to the plane's normal and to the cone's (the gradient of x² + y² − (R0 + DR·z)²).
        Vec3d Along(Vec3d l) => Vec3d.Cross(nl, new Vec3d(l.X, l.Y, -k.DR * (k.R0 + k.DR * l.Z)));

        double margin = 0.02 * (v1 - v0) + 1e-9 * (Math.Abs(v0) + Math.Abs(v1)), lo = v0 - margin, hi = v1 + margin;
        // Not past the tip: beyond it is the cone's other half, which has the curve's other branch.
        double tip = -k.R0 / k.DR;
        if (tip > 0.5 * (v0 + v1)) hi = Math.Min(hi, tip); else lo = Math.Max(lo, tip);
        double from = u0 - 0.02, to = u1 + 0.02;
        if (to - from > MathX.TwoPi) { from = u0; to = u0 + MathX.TwoPi; }
        bool Within(double u) { if (Math.Abs(Down(u)) <= 1e-12 * nl.Length * (1 + Math.Abs(k.DR))) return false; double v = Height(u); return v >= lo && v <= hi; }
        // Where a run of rulings inside the rectangle begins or ends, between a ruling inside and one outside.
        double Edge(double inside, double outside)
        {
            for (int it = 0; it < 80; it++) { double mid = 0.5 * (inside + outside); if (Within(mid)) inside = mid; else outside = mid; }
            return inside;
        }
        // The rulings at which the curve can enter or leave the rectangle: where it is at the rectangle's lower or
        // upper height, v = h, which is g = (d - h nz) / (R0 + h DR), and where it runs off, g = -nz / DR; with
        // g = |(nx, ny)| cos(u - phi), two rulings each at most. Between two of them next to each other the curve is
        // inside all the way or outside all the way, however short the stretch. (It can be very short: a plane that
        // passes close by the tip cuts the cone nearly along a ruling, and the whole height of the rectangle is
        // crossed within a small part of a degree. Rulings taken at even steps stepped over that, and the cut was
        // left out: the chamfer of a rim next to a corner's facet, when the facet's plane came within a tenth of a
        // millimetre of the chamfer cone's tip.) Even steps are kept in as well.
        const int steps = 1440;
        var marks = new List<double>();
        for (int i = 0; i <= steps; i++) marks.Add(from + (to - from) * i / steps);
        double flat = Math.Sqrt(nl.X * nl.X + nl.Y * nl.Y), phi = Math.Atan2(nl.Y, nl.X);
        void Mark(double over, double under)
        {
            if (!(Math.Abs(under) > 1e-300) || !(Math.Abs(over / under) <= flat)) return;
            double spread = Math.Acos(Math.Clamp(over / under / flat, -1, 1));
            foreach (double at in new[] { phi - spread, phi + spread })
                for (double u = at + MathX.TwoPi * Math.Ceiling((from - at) / MathX.TwoPi); u <= to; u += MathX.TwoPi) marks.Add(u);
        }
        Mark(dl - lo * nl.Z, k.R0 + lo * k.DR);
        Mark(dl - hi * nl.Z, k.R0 + hi * k.DR);
        Mark(-nl.Z, k.DR);
        marks.Sort();
        // The stretches between marks, by a ruling in the middle of each; stretches inside that follow one another
        // are one run.
        var stretches = new List<(double A, double B, bool In)>();
        for (int i = 0; i + 1 < marks.Count; i++)
            if (marks[i + 1] > marks[i]) stretches.Add((marks[i], marks[i + 1], Within(0.5 * (marks[i] + marks[i + 1]))));
        for (int i = 0; i < stretches.Count; i++)
        {
            if (!stretches[i].In) continue;
            int j = i;
            while (j + 1 < stretches.Count && stretches[j + 1].In) j++;
            double Middle(int at) => 0.5 * (stretches[at].A + stretches[at].B);
            double ua = i == 0 ? from : Edge(Middle(i), Middle(i - 1)), ub = j == stretches.Count - 1 ? to : Edge(Middle(j), Middle(j + 1));
            i = j;
            if (!(ub - ua > 1e-9)) continue;
            // A long arc is made in pieces, so that the tangents at the ends of each cross well; the pieces are
            // one curve, its parameter running from 0 to their number.
            int pieces = Math.Max(1, (int)Math.Ceiling((ub - ua) / 1.0));
            var poles = new List<Vec3d>(); var weights = new List<double>(); var knots = new List<double> { 0, 0, 0 };
            for (int m = 0; m < pieces; m++)
            {
                double a = ua + (ub - ua) * m / pieces, b = ua + (ub - ua) * (m + 1) / pieces;
                Vec3d p0 = Local(a), p2 = Local(b), t0 = Along(p0), t2 = Along(p2);
                // Where the tangents cross: p0 + s·t0 = p2 + r·t2, solved in the plane.
                var across = Vec3d.Cross(t0, t2);
                if (!(across.LengthSquared > 1e-24 * t0.LengthSquared * t2.LengthSquared))
                {
                    // The tangents at the two ends do not cross: the piece is straight to a million-millionth of
                    // its length (the plane passes that close by the tip, and the curve is a ruling to within
                    // that). A straight piece then: the middle point on the chord, with no weight.
                    if (!(Vec3d.Cross(t0, p2 - p0).LengthSquared <= 1e-20 * t0.LengthSquared * (p2 - p0).LengthSquared)) throw new KernelException("The Tarazed kernel cannot cut this cone (the cut is too flat to follow).");
                    if (m == 0) { poles.Add(World(p0)); weights.Add(1); }
                    poles.Add(World((p0 + p2) * 0.5)); weights.Add(1);
                    poles.Add(World(p2)); weights.Add(1);
                    knots.Add(m + 1); knots.Add(m + 1);
                    continue;
                }
                var p1 = p0 + t0 * (Vec3d.Dot(Vec3d.Cross(p2 - p0, t2), across) / across.LengthSquared);
                // The point of the true curve on the line from the chord's middle to that crossing gives the weight.
                Vec3d mid = (p0 + p2) * 0.5, side = Vec3d.Cross(nl, p1 - mid);
                double ia = a, ib = b;
                bool positive = Vec3d.Dot(p0 - mid, side) > 0;
                for (int it = 0; it < 80; it++)
                {
                    double um = 0.5 * (ia + ib);
                    if ((Vec3d.Dot(Local(um) - mid, side) > 0) == positive) ia = um; else ib = um;
                }
                double part = Vec3d.Distance(Local(0.5 * (ia + ib)), mid) / Vec3d.Distance(p1, mid);
                if (!(part > 0 && part < 1)) throw new KernelException("The Tarazed kernel cannot cut this cone (the cut is too flat to follow).");
                if (m == 0) { poles.Add(World(p0)); weights.Add(1); }
                poles.Add(World(p1)); weights.Add(part / (1 - part));
                poles.Add(World(p2)); weights.Add(1);
                knots.Add(m + 1); knots.Add(m + 1);
            }
            knots.Add(pieces);
            cuts.Add(new BSpline3(2, knots.ToArray(), poles.ToArray(), weights.ToArray()));
        }
    }

    /// <summary>The plane n·p = d in the frame (O; A, B, C): its normal and offset there.</summary>
    private static (Vec3d N, double D) Local(Vec3d o, Vec3d a, Vec3d b, Vec3d c, Vec3d n, double d) =>
        (new Vec3d(Vec3d.Dot(n, a), Vec3d.Dot(n, b), Vec3d.Dot(n, c)), d - Vec3d.Dot(n, o));

    /// <summary>An ellipse given in the frame (O; A, B, C), carried into space.</summary>
    private static Ellipse3 Place(Vec3d o, Vec3d a, Vec3d b, Vec3d c, Vec3d centre, Vec3d ea, Vec3d eb)
    {
        Vec3d V(Vec3d l) => a * l.X + b * l.Y + c * l.Z;
        return new Ellipse3(o + V(centre), V(ea), V(eb));
    }

    /// <summary>The unit cylinder (cos u, sin u, v) in the frame (O; A, B, C) against the plane.</summary>
    private static void Cylinder(List<Curve3> cuts, Vec3d o, Vec3d a, Vec3d b, Vec3d c, Vec3d n, double d, bool touching = false)
    {
        var (nl, dl) = Local(o, a, b, c, n, d);
        double flat = Math.Sqrt(nl.X * nl.X + nl.Y * nl.Y), len = nl.Length;
        if (Math.Abs(nl.Z) <= Eps * len)
        {
            // Parallel to the axis: the rulings at the angles where nx·cos u + ny·sin u = d. Their parameter is v.
            double q = dl / flat;
            double phi = Math.Atan2(nl.Y, nl.X);
            if (Math.Abs(Math.Abs(q) - 1) <= Touch)
            {
                // Lying against the cylinder: the one ruling they share.
                double at = q > 0 ? phi : phi + Math.PI;
                if (touching) cuts.Add(new Line3(o + a * Math.Cos(at) + b * Math.Sin(at), c));
                return;
            }
            if (Math.Abs(q) >= 1) return; // misses
            double delta = Math.Acos(q);
            foreach (double u in new[] { phi - delta, phi + delta }) cuts.Add(new Line3(o + a * Math.Cos(u) + b * Math.Sin(u), c));
        }
        // Otherwise v = (d − nx·cos u − ny·sin u)/nz: an ellipse whose parameter is the cylinder's own angle u
        // (a circle when the plane is square to the axis).
        else cuts.Add(new Ellipse3(o + c * (dl / nl.Z), a - c * (nl.X / nl.Z), b - c * (nl.Y / nl.Z)));
    }

    /// <summary>The cone ((R0 + v·DR)·cos u, (R0 + v·DR)·sin u, v) in its frame against the plane.</summary>
    private static void Cone(List<Curve3> cuts, ConeSurface k, Vec3d n, double d, bool touching, double u0, double u1, double v0, double v1)
    {
        var (nl, dl) = Local(k.O, k.A, k.B, k.C, n, d);
        double flat = Math.Sqrt(nl.X * nl.X + nl.Y * nl.Y), len = nl.Length;
        double tip = -k.R0 / k.DR; // the height v of the tip
        if (flat <= Eps * len)
        {
            // Square to the axis: a circle, running by u (none at the tip itself).
            double v = dl / nl.Z, r = k.R0 + v * k.DR;
            if (Math.Abs(r) > Eps * (Math.Abs(k.R0) + Math.Abs(k.DR))) cuts.Add(new Ellipse3(k.O + k.C * v, k.A * r, k.B * r));
            return;
        }
        if (Math.Abs(nl.Z * tip - dl) <= Eps * len * (1 + Math.Abs(tip)))
        {
            // Through the tip: the rulings where DR·(nx·cos u + ny·sin u) + nz = 0, each a line whose parameter is v.
            double q = -nl.Z / (k.DR * flat);
            double phi = Math.Atan2(nl.Y, nl.X);
            if (Math.Abs(Math.Abs(q) - 1) <= Touch)
            {
                // Lying against the cone: the one ruling they share.
                if (!touching) return;
                double at = q > 0 ? phi : phi + Math.PI;
                var shared = k.A * Math.Cos(at) + k.B * Math.Sin(at);
                cuts.Add(new Line3(k.O + shared * k.R0, shared * k.DR + k.C));
                return;
            }
            if (Math.Abs(q) >= 1) return;
            double delta = Math.Acos(q);
            foreach (double u in new[] { phi - delta, phi + delta })
            {
                var radial = k.A * Math.Cos(u) + k.B * Math.Sin(u);
                cuts.Add(new Line3(k.O + radial * k.R0, radial * k.DR + k.C));
            }
            return;
        }
        // A closed curve only when the plane crosses every ruling on one side of the tip: |nz| > |DR|·|(nx, ny)|.
        if (Math.Abs(nl.Z) <= Math.Abs(k.DR) * flat * (1 + 1e-9)) { Open(cuts, k, nl, dl, u0, u1, v0, v1); return; }

        // The ellipse, by the usual treatment of a conic. With the plane as P0 + s·e1 + t·e2 the cone
        // x² + y² − (R0 + DR·z)² = 0 becomes a·s² + 2b·st + c·t² + 2f·s + 2g·t + h = 0; its centre is where the
        // gradient vanishes, its axes are the eigenvectors of [[a, b], [b, c]].
        var unit = nl / len;
        Vec3d p0 = unit * (dl / len), e1 = unit.AnyPerpendicular(), e2 = Vec3d.Cross(unit, e1);
        Vec3d Q(Vec3d w) => new(w.X, w.Y, -k.DR * k.DR * w.Z);
        var lin = new Vec3d(0, 0, -k.R0 * k.DR);
        double a = Vec3d.Dot(e1, Q(e1)), b = Vec3d.Dot(e1, Q(e2)), c = Vec3d.Dot(e2, Q(e2));
        double f = Vec3d.Dot(e1, Q(p0) + lin), g = Vec3d.Dot(e2, Q(p0) + lin);
        double h = Vec3d.Dot(p0, Q(p0)) + 2 * Vec3d.Dot(lin, p0) - k.R0 * k.R0;
        double det = a * c - b * b;
        double s0 = (-f * c + g * b) / det, t0 = (-g * a + f * b) / det;
        double atCentre = h + f * s0 + g * t0;
        // Eigenvalues and eigenvectors of the symmetric 2×2 matrix.
        double mean = 0.5 * (a + c), diff = Math.Sqrt(0.25 * (a - c) * (a - c) + b * b);
        double l1 = mean + diff, l2 = mean - diff;
        double ang = 0.5 * Math.Atan2(2 * b, a - c);
        Vec3d w1 = e1 * Math.Cos(ang) + e2 * Math.Sin(ang), w2 = e2 * Math.Cos(ang) - e1 * Math.Sin(ang);
        double r1 = -atCentre / l1, r2 = -atCentre / l2;
        if (!(r1 > 0) || !(r2 > 0)) return; // no real curve (the plane passes the cone by)
        cuts.Add(Place(k.O, k.A, k.B, k.C, p0 + e1 * s0 + e2 * t0, w1 * Math.Sqrt(r1), w2 * Math.Sqrt(r2)));
    }
}
