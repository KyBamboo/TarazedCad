using TarazedCad.Mathematics;

namespace TarazedCad.Geometry;

/// <summary>
/// Exact boolean operations (union, difference, intersection) on planar regions bounded by lines, circular arcs and circles.
/// Lines and arcs stay lines and arcs in the result (no polygonisation), so outlines built from them — drawing section cuts,
/// laser-cut panels — can be written to DXF exactly. Ellipses and splines that touch another boundary are replaced
/// by fine polylines (0.1 µm chord); ones that touch nothing are kept as they are.
/// <para>
/// Method: every boundary is split where it meets another one (including collinear and co-circular overlaps), each piece is
/// classified by its midpoint as inside / outside the other operand or lying on its boundary in the same or opposite
/// direction, the pieces the operation keeps are chained into loops (at a vertex where loops touch, the sharpest left turn,
/// so touching loops stay separate) and the loops are sorted into outer boundaries (counter-clockwise) and holes.
/// Regions that only share edges (pieces laid side by side) merge into one outline with the shared edges removed.
/// </para>
/// </summary>
public static class ExactRegionBoolean
{
    /// <summary>Default welding / on-boundary tolerance in model units (1 nm for mm models).</summary>
    public const double DefaultTolerance = 1e-6;

    // ------------------------------------------------------------------ public API

    /// <summary>Union of any number of regions (they may overlap or share edges).</summary>
    public static List<Region2d> Union(IEnumerable<Region2d> regions, double tol = DefaultTolerance)
    {
        var list = regions.Where(r => r != null).ToList();
        if (list.Count == 0) return new();
        var owners = list.Select(r => Edges(r, tol)).ToList();
        PrepareFreeform(owners, tol);
        var pieces = Split(owners, tol);
        // A piece survives if no other region covers it. A piece shared with a neighbour running the opposite way
        // (OppositeOn) is an internal seam between two regions that touch, so it is dropped from both.
        var kept = new List<Curve2d>();
        for (int i = 0; i < owners.Count; i++)
            foreach (var p in pieces[i])
            {
                bool keep = true;
                for (int j = 0; j < owners.Count && keep; j++)
                {
                    if (j == i) continue;
                    var st = Classify(p, owners[j], tol);
                    if (st is Status.Inside or Status.OppositeOn) keep = false;
                    else if (st == Status.SameOn && j < i) keep = false; // a duplicate edge: the lower index keeps it
                }
                if (keep) kept.Add(p);
            }
        return Assemble(kept, tol);
    }

    /// <summary>Union of two sets of regions.</summary>
    public static List<Region2d> Union(IEnumerable<Region2d> a, IEnumerable<Region2d> b, double tol = DefaultTolerance) => Union(a.Concat(b), tol);

    /// <summary>Material of <paramref name="a"/> not covered by <paramref name="b"/>.</summary>
    public static List<Region2d> Difference(IEnumerable<Region2d> a, IEnumerable<Region2d> b, double tol = DefaultTolerance)
    {
        var la = a.ToList(); var lb = b.ToList();
        if (la.Count == 0) return new();
        var ua = la.Count == 1 ? la : Union(la, tol);
        var ub = lb.Count <= 1 ? lb : Union(lb, tol);
        if (ub.Count == 0) return ua.Select(r => r.Normalized()).ToList();
        var ba = Box(ua); var bb = Box(ub);
        if (!Overlap(ba, bb, tol)) return ua.Select(r => r.Normalized()).ToList();
        var ea = ua.SelectMany(r => Edges(r, tol)).ToList();
        var eb = ub.SelectMany(r => Edges(r, tol)).ToList();
        var owners = new List<List<Curve2d>> { ea, eb };
        PrepareFreeform(owners, tol);
        var pieces = Split(owners, tol);
        var kept = new List<Curve2d>();
        // A's boundary survives where B does not cover it: outside B, or on an edge where B lies on the other side
        // (OppositeOn). B's boundary inside A becomes new boundary of the result, reversed so the material (what is
        // left of A) is still on its left.
        foreach (var p in pieces[0])
        {
            var st = Classify(p, owners[1], tol);
            if (st is Status.Outside or Status.OppositeOn) kept.Add(p);
        }
        foreach (var p in pieces[1])
            if (Classify(p, owners[0], tol) == Status.Inside) kept.Add(p.Reversed());
        return Assemble(kept, tol);
    }

    /// <summary>Material common to <paramref name="a"/> and <paramref name="b"/>.</summary>
    public static List<Region2d> Intersection(IEnumerable<Region2d> a, IEnumerable<Region2d> b, double tol = DefaultTolerance)
    {
        var la = a.ToList(); var lb = b.ToList();
        if (la.Count == 0 || lb.Count == 0) return new();
        var ua = la.Count == 1 ? la : Union(la, tol);
        var ub = lb.Count == 1 ? lb : Union(lb, tol);
        if (!Overlap(Box(ua), Box(ub), tol)) return new();
        var owners = new List<List<Curve2d>> { ua.SelectMany(r => Edges(r, tol)).ToList(), ub.SelectMany(r => Edges(r, tol)).ToList() };
        PrepareFreeform(owners, tol);
        var pieces = Split(owners, tol);
        var kept = new List<Curve2d>();
        // Keep each operand's boundary where it lies inside the other. A shared edge with both materials on the same
        // side (SameOn) is kept once, from A only.
        foreach (var p in pieces[0])
        {
            var st = Classify(p, owners[1], tol);
            if (st is Status.Inside or Status.SameOn) kept.Add(p);
        }
        foreach (var p in pieces[1])
            if (Classify(p, owners[0], tol) == Status.Inside) kept.Add(p);
        return Assemble(kept, tol);
    }

    /// <summary>Exact area of a region (lines, arcs and circles exactly; other curves from a fine polyline).</summary>
    public static double Area(Region2d r) => Math.Abs(SignedArea(r.Outer)) - r.Holes.Sum(h => Math.Abs(SignedArea(h)));

    public static double Area(IEnumerable<Region2d> rs) => rs.Sum(Area);

    /// <summary>Exact signed area of a closed loop (positive = counter-clockwise).</summary>
    public static double SignedArea(Loop2d loop)
    {
        double a = 0;
        foreach (var s in loop.Segments)
        {
            switch (s)
            {
                // Shoelace term for the straight edge (area of the triangle it makes with the origin).
                case LineSeg2d l: a += 0.5 * Vec2d.Cross(l.A, l.B); break;
                // Arc = its chord (shoelace term) plus the circular segment between chord and arc, r²(θ − sin θ)/2,
                // which carries the sign of the sweep.
                case ArcSeg2d c:
                    a += 0.5 * Vec2d.Cross(c.Start, c.End) + 0.5 * c.Radius * c.Radius * (c.Sweep - Math.Sin(c.Sweep));
                    break;
                case CircleSeg2d c:
                    a += (c.Clockwise ? -1 : 1) * Math.PI * c.Radius * c.Radius; break;
                default:
                    var pl = s.Polyline(1e-5);
                    for (int i = 1; i < pl.Count; i++) a += 0.5 * Vec2d.Cross(pl[i - 1], pl[i]);
                    break;
            }
        }
        return a;
    }

    /// <summary>True when <paramref name="p"/> is inside the material of the regions (non-zero winding).</summary>
    public static bool Contains(IEnumerable<Region2d> rs, Vec2d p, double tol = DefaultTolerance)
    {
        var edges = rs.SelectMany(r => Edges(r, tol, keepFreeform: true)).ToList();
        return Winding(edges, p) != 0;
    }

    /// <summary>The parts of segment a–b that lie inside the regions (e.g. a line clipped to a cut-out outline).</summary>
    public static List<LineSeg2d> ClipLine(IEnumerable<Region2d> rs, Vec2d a, Vec2d b, double tol = DefaultTolerance)
    {
        var edges = rs.SelectMany(r => Edges(r, tol)).ToList();
        var line = new LineSeg2d(a, b);
        // Cut the line at every boundary crossing, then keep the sub-spans whose midpoint is strictly inside the
        // material (not on an edge), merging neighbours that meet end to end.
        var ts = new List<double> { 0, 1 };
        foreach (var e in edges) ts.AddRange(Intersections(line, e, tol).Select(x => x.T));
        ts = ts.Where(t => t >= 0 && t <= 1).OrderBy(t => t).ToList();
        var result = new List<LineSeg2d>();
        double len = Vec2d.Distance(a, b);
        for (int i = 1; i < ts.Count; i++)
        {
            if ((ts[i] - ts[i - 1]) * len < tol) continue;
            var m = line.PointAt(0.5 * (ts[i] + ts[i - 1]));
            if (OnBoundary(m, edges, tol) != null) continue;
            if (Winding(edges, m) == 0) continue;
            var p0 = line.PointAt(ts[i - 1]); var p1 = line.PointAt(ts[i]);
            if (result.Count > 0 && result[^1].B.ApproxEquals(p0, tol)) result[^1] = new LineSeg2d(result[^1].A, p1);
            else result.Add(new LineSeg2d(p0, p1));
        }
        return result;
    }

    /// <summary>Bounding box of a set of regions.</summary>
    public static Box2d Box(IEnumerable<Region2d> rs)
    {
        var b = Box2d.Empty;
        foreach (var r in rs) b.Add(r.Bounds());
        return b;
    }

    // ------------------------------------------------------------------ edges

    // Where a piece of one boundary lies relative to another operand. SameOn / OppositeOn: it coincides with that
    // operand's boundary, running the same way (both materials on the same side) or the opposite way (materials on
    // opposite sides, i.e. the two regions only touch along it).
    private enum Status { Outside, Inside, SameOn, OppositeOn }

    /// <summary>Boundary of a region as lines and arcs with the material on the left (outer CCW, holes CW).</summary>
    private static List<Curve2d> Edges(Region2d r, double tol, bool keepFreeform = false)
    {
        var n = r.Normalized();
        var list = new List<Curve2d>();
        void Add(Loop2d loop)
        {
            foreach (var s in loop.Segments)
            {
                switch (s)
                {
                    case LineSeg2d l when Vec2d.Distance(l.A, l.B) > tol: list.Add(l); break;
                    case LineSeg2d: break;
                    case ArcSeg2d a when a.Radius > tol && Math.Abs(a.Sweep) * a.Radius > tol: list.AddRange(SplitArc(a)); break;
                    case ArcSeg2d: break;
                    // A circle has no end points to split at, so it becomes two half arcs.
                    case CircleSeg2d c:
                        {
                            double sw = c.Clockwise ? -Math.PI : Math.PI;
                            list.Add(new ArcSeg2d(c.Center, c.Radius, c.StartAngle, sw));
                            list.Add(new ArcSeg2d(c.Center, c.Radius, c.StartAngle + sw, sw));
                            break;
                        }
                    default:
                        if (keepFreeform) { list.Add(s); break; }
                        list.Add(s); // replaced by a polyline in PrepareFreeform when it touches something
                        break;
                }
            }
        }
        Add(n.Outer);
        foreach (var h in n.Holes) Add(h);
        return list;
    }

    /// <summary>Arcs longer than a half turn are split so intersection and on-arc tests stay simple.</summary>
    private static IEnumerable<ArcSeg2d> SplitArc(ArcSeg2d a)
    {
        // The −1e-9 keeps an exact half turn (or full turn) from being split one time too many by round-off.
        int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(a.Sweep) / Math.PI - 1e-9));
        double step = a.Sweep / n;
        for (int i = 0; i < n; i++) yield return new ArcSeg2d(a.Center, a.Radius, a.StartAngle + i * step, step);
    }

    /// <summary>Ellipses and splines whose bounding box meets another operand's become polylines (exact elsewhere).</summary>
    private static void PrepareFreeform(List<List<Curve2d>> owners, double tol)
    {
        var boxes = owners.Select(o => { var b = Box2d.Empty; foreach (var c in o) b.Add(c.Bounds()); return b; }).ToList();
        for (int i = 0; i < owners.Count; i++)
        {
            if (!owners[i].Any(c => c is not (LineSeg2d or ArcSeg2d))) continue;
            var replaced = new List<Curve2d>();
            foreach (var c in owners[i])
            {
                if (c is LineSeg2d or ArcSeg2d) { replaced.Add(c); continue; }
                var cb = c.Bounds();
                bool touches = false;
                for (int j = 0; j < owners.Count && !touches; j++) if (j != i && Overlap(cb, boxes[j], tol)) touches = true;
                if (!touches) { replaced.Add(c); continue; }
                // 1e-4 mm = 0.1 µm chord tolerance, as stated in the class summary.
                var pl = c.Polyline(1e-4);
                for (int k = 1; k < pl.Count; k++) if (Vec2d.Distance(pl[k - 1], pl[k]) > tol) replaced.Add(new LineSeg2d(pl[k - 1], pl[k]));
            }
            owners[i] = replaced;
        }
    }

    private static bool Overlap(Box2d a, Box2d b, double tol) =>
        a.Min.X <= b.Max.X + tol && b.Min.X <= a.Max.X + tol && a.Min.Y <= b.Max.Y + tol && b.Min.Y <= a.Max.Y + tol;

    // ------------------------------------------------------------------ splitting

    /// <summary>Splits every edge of every owner where it meets an edge of another owner.</summary>
    private static List<List<Curve2d>> Split(List<List<Curve2d>> owners, double tol)
    {
        var all = new List<(int Owner, int Index, Curve2d C, Box2d B)>();
        for (int i = 0; i < owners.Count; i++)
            for (int k = 0; k < owners[i].Count; k++)
            {
                var b = owners[i][k].Bounds();
                all.Add((i, k, owners[i][k], b));
            }
        // cuts[owner][edge] collects the parameters (0..1) where that edge must be split. Every pair of edges from
        // different owners is tested (O(n²), with a bounding-box reject first); edges of the same owner never cross.
        var cuts = owners.Select(o => o.Select(_ => new List<double>()).ToList()).ToList();
        for (int x = 0; x < all.Count; x++)
            for (int y = x + 1; y < all.Count; y++)
            {
                var (oa, ia, ca, ba) = all[x]; var (ob, ib, cb, bb) = all[y];
                if (oa == ob || !Overlap(ba, bb, tol)) continue;
                if (ca is not (LineSeg2d or ArcSeg2d) || cb is not (LineSeg2d or ArcSeg2d)) continue;
                foreach (var (t, u) in Intersections(ca, cb, tol))
                {
                    cuts[oa][ia].Add(t);
                    cuts[ob][ib].Add(u);
                }
            }
        var result = new List<List<Curve2d>>();
        for (int i = 0; i < owners.Count; i++)
        {
            var list = new List<Curve2d>();
            for (int k = 0; k < owners[i].Count; k++) list.AddRange(SplitCurve(owners[i][k], cuts[i][k], tol));
            result.Add(list);
        }
        return result;
    }

    private static IEnumerable<Curve2d> SplitCurve(Curve2d c, List<double> ts, double tol)
    {
        if (c is not (LineSeg2d or ArcSeg2d) || ts.Count == 0) { yield return c; yield break; }
        double len = c is LineSeg2d l0 ? l0.Length : Math.Abs(((ArcSeg2d)c).Sweep) * ((ArcSeg2d)c).Radius;
        // Parameters are compared as lengths (t × len) so that cuts closer than tol to an end or to each other are
        // merged; that stops sliver pieces shorter than the tolerance.
        var sorted = ts.Where(t => t * len > tol && (1 - t) * len > tol).OrderBy(t => t).ToList();
        var pts = new List<double> { 0 };
        foreach (var t in sorted) if ((t - pts[^1]) * len > tol) pts.Add(t);
        if ((1 - pts[^1]) * len <= tol && pts.Count > 1) pts.RemoveAt(pts.Count - 1);
        pts.Add(1);
        for (int i = 1; i < pts.Count; i++) yield return Sub(c, pts[i - 1], pts[i]);
    }

    private static Curve2d Sub(Curve2d c, double t0, double t1) => c switch
    {
        LineSeg2d l => new LineSeg2d(t0 == 0 ? l.A : l.PointAt(t0), t1 == 1 ? l.B : l.PointAt(t1)),
        ArcSeg2d a => new ArcSeg2d(a.Center, a.Radius, a.StartAngle + a.Sweep * t0, a.Sweep * (t1 - t0)),
        _ => c,
    };

    /// <summary>
    /// Parameters (on a, on b) where two lines/arcs meet: crossings, touching end points and the ends of overlaps.
    /// </summary>
    private static List<(double T, double U)> Intersections(Curve2d a, Curve2d b, double tol)
    {
        var r = new List<(double, double)>();
        // End points lying on the other curve (T-junctions, shared vertices, the ends of collinear/co-circular overlaps).
        foreach (var (p, t) in new[] { (a.Start, 0.0), (a.End, 1.0) })
            if (Project(b, p, tol) is { } u) r.Add((t, u));
        foreach (var (p, u) in new[] { (b.Start, 0.0), (b.End, 1.0) })
            if (Project(a, p, tol) is { } t) r.Add((t, u));
        // Proper crossings.
        switch (a, b)
        {
            case (LineSeg2d la, LineSeg2d lb):
                {
                    // Solve la.A + t·d1 = lb.A + u·d2 with 2D cross products. den / (|d1||d2|) is the sine of the angle
                    // between the lines; parallel lines are skipped (their overlaps came from the end-point tests).
                    var d1 = la.B - la.A; var d2 = lb.B - lb.A;
                    var den = Vec2d.Cross(d1, d2);
                    if (Math.Abs(den) > 1e-12 * d1.Length * d2.Length)
                    {
                        var w = lb.A - la.A;
                        double t = Vec2d.Cross(w, d2) / den, u = Vec2d.Cross(w, d1) / den;
                        if (t > -1e-12 && t < 1 + 1e-12 && u > -1e-12 && u < 1 + 1e-12) r.Add((Math.Clamp(t, 0, 1), Math.Clamp(u, 0, 1)));
                    }
                    break;
                }
            case (LineSeg2d la, ArcSeg2d ab): foreach (var (t, u) in LineArc(la, ab, tol)) r.Add((t, u)); break;
            case (ArcSeg2d aa, LineSeg2d lb): foreach (var (t, u) in LineArc(lb, aa, tol)) r.Add((u, t)); break;
            case (ArcSeg2d aa, ArcSeg2d ab): foreach (var x in ArcArc(aa, ab, tol)) r.Add(x); break;
        }
        return r;
    }

    private static IEnumerable<(double T, double U)> LineArc(LineSeg2d l, ArcSeg2d a, double tol)
    {
        // |l.A + t·d − centre|² = r² expands to the quadratic A·t² + B·t + C = 0; real roots are where the infinite
        // line meets the circle, then each is checked against the segment (0..1) and the arc's sweep.
        var d = l.B - l.A; var f = l.A - a.Center;
        double A = Vec2d.Dot(d, d), B = 2 * Vec2d.Dot(f, d), C = Vec2d.Dot(f, f) - a.Radius * a.Radius;
        double disc = B * B - 4 * A * C;
        if (A <= 0) yield break;
        // Near-tangency: treat as one touching point.
        if (disc < 0) { if (disc > -1e-12 * B * B - 1e-24) disc = 0; else yield break; }
        double sq = Math.Sqrt(disc);
        var roots = sq < 1e-14 * Math.Abs(B) + 1e-300 ? new[] { -B / (2 * A) } : new[] { (-B - sq) / (2 * A), (-B + sq) / (2 * A) };
        foreach (var t in roots)
        {
            if (t < -1e-12 || t > 1 + 1e-12) continue;
            var p = l.A + d * t;
            if (ArcParam(a, p, tol) is { } u) yield return (Math.Clamp(t, 0, 1), u);
        }
    }

    private static IEnumerable<(double T, double U)> ArcArc(ArcSeg2d a, ArcSeg2d b, double tol)
    {
        var d = b.Center - a.Center; var dist = d.Length;
        if (dist < tol && Math.Abs(a.Radius - b.Radius) < tol) yield break; // co-circular: end points handle overlaps
        if (dist < 1e-15 || dist > a.Radius + b.Radius + tol || dist < Math.Abs(a.Radius - b.Radius) - tol) yield break;
        // Circle-circle: the crossings lie on the line perpendicular to the centre line at distance x from a's
        // centre, h either side of it (Pythagoras on both radii). h ≈ 0 means the circles just touch.
        double x = (dist * dist + a.Radius * a.Radius - b.Radius * b.Radius) / (2 * dist);
        double h2 = a.Radius * a.Radius - x * x;
        double h = h2 > 0 ? Math.Sqrt(h2) : 0;
        var ex = d / dist; var ey = ex.Perp();
        var pts = h < tol * 1e-3 ? new[] { a.Center + ex * x } : new[] { a.Center + ex * x + ey * h, a.Center + ex * x - ey * h };
        foreach (var p in pts)
            if (ArcParam(a, p, tol) is { } t && ArcParam(b, p, tol) is { } u) yield return (t, u);
    }

    /// <summary>Parameter of the point of <paramref name="c"/> nearest <paramref name="p"/> when within tolerance.</summary>
    private static double? Project(Curve2d c, Vec2d p, double tol)
    {
        switch (c)
        {
            case LineSeg2d l:
                {
                    var d = l.B - l.A; var L2 = d.LengthSquared;
                    if (L2 <= 0) return null;
                    var t = Vec2d.Dot(p - l.A, d) / L2;
                    var len = Math.Sqrt(L2);
                    // tol / len converts the length tolerance into parameter units for the end-overrun check.
                    if (t < -tol / len || t > 1 + tol / len) return null;
                    t = Math.Clamp(t, 0, 1);
                    return Vec2d.Distance(l.A + d * t, p) <= tol ? t : null;
                }
            case ArcSeg2d a:
                {
                    if (Math.Abs(Vec2d.Distance(p, a.Center) - a.Radius) > tol) return null;
                    return ArcParam(a, p, tol);
                }
            default: return null;
        }
    }

    /// <summary>Parameter (0..1) of a point on an arc's circle when it lies within the arc's sweep (with tolerance).</summary>
    private static double? ArcParam(ArcSeg2d a, Vec2d p, double tol)
    {
        // rel = angle travelled from the start in the arc's own direction, in [0, 2π). The length tolerance becomes an
        // angle by dividing by the radius.
        var ang = (p - a.Center).Angle;
        double rel = a.Sweep >= 0 ? MathX.WrapAngle(ang - a.StartAngle) : MathX.WrapAngle(a.StartAngle - ang);
        double sweep = Math.Abs(a.Sweep);
        double angTol = tol / Math.Max(a.Radius, 1e-12);
        if (rel > sweep + angTol)
        {
            if (rel > MathX.TwoPi - angTol) rel = 0; // just before the start
            else return null;
        }
        return Math.Clamp(rel / sweep, 0, 1);
    }

    // ------------------------------------------------------------------ classification

    // After splitting, a piece is wholly inside, outside or on the other boundary, so its midpoint decides for all.
    private static Status Classify(Curve2d piece, List<Curve2d> other, double tol)
    {
        var m = piece.PointAt(0.5);
        var on = OnBoundary(m, other, tol);
        if (on is { } edge)
        {
            var t1 = piece.TangentAt(0.5);
            var u = Project(edge, m, tol) ?? 0.5;
            var t2 = edge.TangentAt(u);
            return Vec2d.Dot(t1, t2) >= 0 ? Status.SameOn : Status.OppositeOn;
        }
        return Winding(other, m) != 0 ? Status.Inside : Status.Outside;
    }

    private static Curve2d? OnBoundary(Vec2d p, List<Curve2d> edges, double tol)
    {
        foreach (var e in edges)
        {
            if (e is LineSeg2d or ArcSeg2d) { if (Project(e, p, tol) != null) return e; }
            else if (DistanceToPolyline(e.Polyline(1e-5), p) <= tol) return e;
        }
        return null;
    }

    private static double DistanceToPolyline(List<Vec2d> pl, Vec2d p)
    {
        double best = double.MaxValue;
        for (int i = 1; i < pl.Count; i++)
        {
            var d = pl[i] - pl[i - 1]; var L2 = d.LengthSquared;
            var t = L2 > 0 ? Math.Clamp(Vec2d.Dot(p - pl[i - 1], d) / L2, 0, 1) : 0;
            best = Math.Min(best, Vec2d.Distance(pl[i - 1] + d * t, p));
        }
        return best;
    }

    /// <summary>Winding number of the closed boundary (material-on-left edges) around a point not on it.</summary>
    private static int Winding(List<Curve2d> edges, Vec2d p)
    {
        // Ray casting along a generic direction; retried with another direction when the ray grazes a vertex or a tangent.
        double[] angles = { 0.3711, 1.1937, 2.4161, 3.7319, 5.0273, 0.9123 };
        foreach (var ang in angles)
        {
            var dir = Vec2d.FromAngle(ang);
            if (TryWinding(edges, p, dir, out var w)) return w;
        }
        // Fallback: polygon winding from fine polylines.
        // (The direction angles above are arbitrary non-round radians, chosen so a ray is unlikely to run exactly
        // along an axis-aligned edge or through a vertex on a round coordinate.)
        int wn = 0;
        foreach (var e in edges)
        {
            var pl = e.Polyline(1e-5);
            for (int i = 1; i < pl.Count; i++) wn += SegmentWinding(pl[i - 1], pl[i], p);
        }
        return wn;
    }

    // Dan Sunday's winding-number test for one edge: +1 for an upward crossing with p on its left, −1 for a
    // downward crossing with p on its right, against a horizontal ray from p towards +X.
    private static int SegmentWinding(Vec2d a, Vec2d b, Vec2d p)
    {
        if (a.Y <= p.Y) { if (b.Y > p.Y && Vec2d.Cross(b - a, p - a) > 0) return 1; }
        else if (b.Y <= p.Y && Vec2d.Cross(b - a, p - a) < 0) return -1;
        return 0;
    }

    // Sums signed crossings of the ray p + t·dir (t > 0) with every edge: +1 where the edge crosses from right to
    // left of the ray, −1 the other way. Returns false (try another direction) when the ray hits an end point, runs
    // along a line or touches an arc tangentially, since those crossings cannot be counted reliably.
    private static bool TryWinding(List<Curve2d> edges, Vec2d p, Vec2d dir, out int w)
    {
        w = 0;
        const double eps = 1e-9;
        foreach (var e in edges)
        {
            switch (e)
            {
                case LineSeg2d l:
                    {
                        var d = l.B - l.A;
                        var den = Vec2d.Cross(dir, d);
                        if (Math.Abs(den) < 1e-14 * d.Length)
                        {
                            // Parallel: a problem only when collinear with the ray ahead of p.
                            if (Math.Abs(Vec2d.Cross(l.A - p, dir)) < 1e-9 * Math.Max(1, d.Length) && (Vec2d.Dot(l.A - p, dir) > 0 || Vec2d.Dot(l.B - p, dir) > 0)) return false;
                            continue;
                        }
                        var ap = l.A - p;
                        double t = Vec2d.Cross(ap, d) / den;   // along the ray
                        double s = Vec2d.Cross(ap, dir) / den; // along the segment
                        if (t <= 0) continue;
                        if (s < -eps || s > 1 + eps) continue;
                        if (s < eps || s > 1 - eps) return false; // through a vertex
                        w += den > 0 ? 1 : -1;
                        break;
                    }
                case ArcSeg2d a:
                    {
                        // dir is unit length, so the ray/circle quadratic is t² + B·t + C = 0.
                        var f = p - a.Center;
                        double B = 2 * Vec2d.Dot(f, dir), C = f.LengthSquared - a.Radius * a.Radius;
                        double disc = B * B - 4 * C;
                        if (disc < 0) continue;
                        double sq = Math.Sqrt(disc);
                        if (sq < 1e-9 * Math.Max(1, a.Radius)) return false; // tangent
                        foreach (var t in new[] { (-B - sq) / 2, (-B + sq) / 2 })
                        {
                            if (t <= 0) continue;
                            var q = p + dir * t;
                            var ang = (q - a.Center).Angle;
                            double rel = a.Sweep >= 0 ? MathX.WrapAngle(ang - a.StartAngle) : MathX.WrapAngle(a.StartAngle - ang);
                            double sw = Math.Abs(a.Sweep);
                            double angEps = 1e-9;
                            if (rel > sw + angEps && rel < MathX.TwoPi - angEps) continue;
                            if (rel < angEps || rel > MathX.TwoPi - angEps || Math.Abs(rel - sw) < angEps) return false; // through an end
                            // Direction of travel along the arc at the hit, which gives the crossing's sign.
                            var radial = (q - a.Center) / a.Radius;
                            var tan = a.Sweep >= 0 ? radial.Perp() : -radial.Perp();
                            w += Vec2d.Cross(dir, tan) > 0 ? 1 : -1;
                        }
                        break;
                    }
                default:
                    {
                        var pl = e.Polyline(1e-5);
                        for (int i = 1; i < pl.Count; i++)
                        {
                            var d = pl[i] - pl[i - 1];
                            var den = Vec2d.Cross(dir, d);
                            if (Math.Abs(den) < 1e-14 * d.Length) continue;
                            var ap = pl[i - 1] - p;
                            double t = Vec2d.Cross(ap, d) / den, s = Vec2d.Cross(ap, dir) / den;
                            if (t <= 0 || s < 0 || s >= 1) continue;
                            w += den > 0 ? 1 : -1;
                        }
                        break;
                    }
            }
        }
        return true;
    }

    // ------------------------------------------------------------------ assembling loops

    /// <summary>Chains oriented pieces into closed loops and groups them into regions.</summary>
    private static List<Region2d> Assemble(List<Curve2d> pieces, double tol)
    {
        pieces = pieces.Where(p => p is not LineSeg2d l || Vec2d.Distance(l.A, l.B) > tol).ToList();
        if (pieces.Count == 0) return new();
        // Weld end points.
        // End points within 2·tol share one vertex. They are bucketed in a grid of 8·tol cells; since the cell is
        // larger than the match distance, checking the 3x3 block of cells around a point finds every candidate.
        var verts = new List<Vec2d>();
        var grid = new Dictionary<(long, long), List<int>>();
        double cell = Math.Max(tol * 8, 1e-12);
        int Vertex(Vec2d p)
        {
            long cx = (long)Math.Floor(p.X / cell), cy = (long)Math.Floor(p.Y / cell);
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    if (grid.TryGetValue((cx + dx, cy + dy), out var l))
                        foreach (var i in l) if (Vec2d.Distance(verts[i], p) <= 2 * tol) return i;
            verts.Add(p);
            if (!grid.TryGetValue((cx, cy), out var list)) grid[(cx, cy)] = list = new();
            list.Add(verts.Count - 1);
            return verts.Count - 1;
        }
        var closedAlone = new List<Curve2d>();
        var edges = new List<(int From, int To, Curve2d C)>();
        foreach (var p in pieces)
        {
            if (p.IsClosed) { closedAlone.Add(p); continue; }
            int a = Vertex(p.Start), b = Vertex(p.End);
            if (a == b && p is LineSeg2d) continue;
            edges.Add((a, b, p));
        }
        var outgoing = new Dictionary<int, List<int>>();
        for (int i = 0; i < edges.Count; i++)
        {
            if (!outgoing.TryGetValue(edges[i].From, out var l)) outgoing[edges[i].From] = l = new();
            l.Add(i);
        }
        var used = new bool[edges.Count];
        var loops = new List<Loop2d>();
        for (int s = 0; s < edges.Count; s++)
        {
            if (used[s]) continue;
            var chain = new List<int> { s };
            used[s] = true;
            int guard = 0;
            bool closed = false;
            while (guard++ < edges.Count + 2)
            {
                var cur = edges[chain[^1]];
                if (cur.To == edges[chain[0]].From) { closed = true; break; }
                if (!outgoing.TryGetValue(cur.To, out var outs)) break;
                // At a vertex with several ways on, take the sharpest left turn (signed angle from the incoming to the
                // outgoing tangent, in (−π, π]); with material on the left this hugs the material next to the walk and
                // keeps loops that only touch at a corner separate.
                int best = -1; double bestTurn = double.NegativeInfinity;
                var din = cur.C.TangentAt(1);
                foreach (var o in outs)
                {
                    if (used[o]) continue;
                    var dout = edges[o].C.TangentAt(0);
                    var turn = Math.Atan2(Vec2d.Cross(din, dout), Vec2d.Dot(din, dout));
                    if (turn > bestTurn) { bestTurn = turn; best = o; }
                }
                if (best < 0) break;
                used[best] = true;
                chain.Add(best);
            }
            if (!closed) continue; // open fragment from numerical noise: dropped
            var segs = chain.Select(i => edges[i].C).ToList();
            // Snap consecutive end points exactly (lines) so loops are closed chains.
            loops.Add(new Loop2d(Simplify(SnapChain(segs, verts, chain.Select(i => edges[i].From).ToList()), tol)));
        }
        foreach (var c in closedAlone) loops.Add(new Loop2d(c));
        // Outer (CCW) and holes (CW).
        var outers = new List<(Loop2d L, double A)>();
        var holes = new List<(Loop2d L, double A)>();
        foreach (var l in loops)
        {
            var a = SignedArea(l);
            if (Math.Abs(a) < tol * tol) continue;
            if (a > 0) outers.Add((l, a)); else holes.Add((l, -a));
        }
        // Outers are sorted smallest first, so the first larger outer that contains a hole is its immediate owner
        // (an island inside a hole inside an outer gets the right parent).
        var regions = outers.OrderBy(o => o.A).Select(o => (o.L, o.A, Holes: new List<Loop2d>())).ToList();
        foreach (var (h, ha) in holes)
        {
            var probe = InteriorProbe(h);
            int owner = -1;
            for (int i = 0; i < regions.Count; i++)
                if (regions[i].A > ha && Winding(Edges(new Region2d(regions[i].L), tol, true), probe) != 0) { owner = i; break; }
            if (owner >= 0) regions[owner].Holes.Add(h);
        }
        return regions.OrderByDescending(r => r.A).Select(r => new Region2d(r.L, r.Holes)).ToList();
    }

    /// <summary>A point on the loop (midpoint of its longest segment) used to find the outer boundary containing a hole.</summary>
    private static Vec2d InteriorProbe(Loop2d l)
    {
        var s = l.Segments.OrderByDescending(x => x.Length).First();
        return s.PointAt(0.5);
    }

    // Rebuilds lines between the welded vertices so consecutive lines share bit-identical end points. Arcs are
    // kept as they are (moving an end would change the centre or radius), so their ends may differ by up to 2·tol.
    private static List<Curve2d> SnapChain(List<Curve2d> segs, List<Vec2d> verts, List<int> from)
    {
        var r = new List<Curve2d>(segs.Count);
        for (int i = 0; i < segs.Count; i++)
        {
            var a = verts[from[i]]; var b = verts[from[(i + 1) % segs.Count]];
            r.Add(segs[i] is LineSeg2d ? new LineSeg2d(a, b) : segs[i]);
        }
        return r;
    }

    /// <summary>Merges consecutive collinear lines and consecutive co-circular arcs.</summary>
    private static List<Curve2d> Simplify(List<Curve2d> segs, double tol)
    {
        if (segs.Count < 2) return segs;
        var r = new List<Curve2d>(segs);
        bool changed = true;
        while (changed && r.Count > 1)
        {
            changed = false;
            for (int i = 0; i < r.Count && r.Count > 1; i++)
            {
                var a = r[i]; var b = r[(i + 1) % r.Count];
                Curve2d? merged = null;
                // Lines: same direction and lb's far end within tol of la's line. Arcs: same circle, same direction,
                // and together still short of a full turn. Pairs wrap round, so the last and first can merge.
                if (a is LineSeg2d la && b is LineSeg2d lb)
                {
                    var d1 = la.B - la.A; var d2 = lb.B - lb.A;
                    if (Vec2d.Dot(d1, d2) > 0 && Math.Abs(Vec2d.Cross(d1.Normalized(), lb.B - la.A)) <= tol) merged = new LineSeg2d(la.A, lb.B);
                }
                else if (a is ArcSeg2d aa && b is ArcSeg2d ab && aa.Center.ApproxEquals(ab.Center, tol) && Math.Abs(aa.Radius - ab.Radius) <= tol
                         && Math.Sign(aa.Sweep) == Math.Sign(ab.Sweep) && Math.Abs(aa.Sweep + ab.Sweep) < MathX.TwoPi - 1e-9)
                    merged = new ArcSeg2d(aa.Center, aa.Radius, aa.StartAngle, aa.Sweep + ab.Sweep);
                if (merged == null) continue;
                int j = (i + 1) % r.Count;
                if (j > i) { r[i] = merged; r.RemoveAt(j); }
                else { r[i] = merged; r.RemoveAt(0); }
                changed = true;
                break;
            }
        }
        // A loop that became two half arcs of one circle stays two arcs (fine for DXF); a full circle loop of one arc → circle.
        if (r.Count == 1 && r[0] is ArcSeg2d full && Math.Abs(Math.Abs(full.Sweep) - MathX.TwoPi) < 1e-9)
            return new List<Curve2d> { new CircleSeg2d(full.Center, full.Radius, full.StartAngle, full.Sweep < 0) };
        if (r.Count == 2 && r[0] is ArcSeg2d h1 && r[1] is ArcSeg2d h2 && h1.Center.ApproxEquals(h2.Center, tol) && Math.Abs(h1.Radius - h2.Radius) <= tol
            && Math.Abs(Math.Abs(h1.Sweep + h2.Sweep) - MathX.TwoPi) < 1e-9)
            return new List<Curve2d> { new CircleSeg2d(h1.Center, h1.Radius, h1.StartAngle, h1.Sweep < 0) };
        return r;
    }
}
