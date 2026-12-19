using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// Volume, area, centroid and inertia of a shape, computed from the exact surfaces (not from triangles).
/// </summary>
/// <remarks>
/// <para>
/// The divergence theorem turns each volume integral into an integral over the skin: the volume is the integral of
/// p·n/3 over the faces, ∫x dV that of x²/2·nₓ, and so on. On a face, n dA = (∂S/∂u × ∂S/∂v) du dv, so each becomes an
/// integral of some F(u, v) over the face's region of the (u, v) plane.
/// </para>
/// <para>
/// That region is bounded by curves (the pcurves), not triangles. Green's theorem turns the region integral into one
/// round its boundary: ∬F du dv = ∮G dv, where G(u, v) = ∫F du from a fixed u up to the boundary point. Both the inner
/// integral (along u) and the outer one (along each boundary curve) are done with Gauss–Legendre points, which are
/// exact for polynomials and converge very fast for the sines and cosines of the round surfaces; the outer one is
/// refined until it stops changing. The result is good to about 1e-11 of the value on analytic faces.
/// </para>
/// <para>
/// On one kind of face the two directions change places: a face of straight lines between two curves, one of them
/// a spline of very many pieces (the side a tapered extrude leaves along a spline or an ellipse, whose top edge is
/// a spline fitted to the curve moved in). Along u such a surface has a knot every fraction of a millimetre, and
/// the inner integral, which has to stop at every one, would be done afresh from one end of the face to wherever
/// the boundary is, for every point of the boundary: millions of points for one face. Along v it is a straight
/// line. There the inner integral runs along v instead, H(u, v) = ∫F dv from a fixed v, and ∬F du dv = −∮H du.
/// </para>
/// </remarks>
internal static class MassProps
{
    // The integrands F, in order: area, volume, first moments x y z, second moments xx yy zz, products xy yz zx.
    private const int N = 11;
    // And twelve more, which a face measured by itself needs (see Kept): the integrals of nx, ny, nz; of x·nx, y·ny,
    // z·nz; of xy·nx, yz·ny, zx·nz; and of y·nx, z·ny, x·nz.
    private const int M = 23;

    /// <summary>
    /// A curved face's integrals, measured once and kept: about a point of the face's own, not about the middle of
    /// the body it happens to be in, so that they hold in every body the face is in. A cut leaves most faces of a
    /// body as they were, and every boolean measures the body before and after to see that the result is possible;
    /// a bar swept with a twist, cut in two and joined was measured five times over, face by face, and measuring
    /// it cost more than making it. Moved to the body's middle, the eleven integrals are sums of these twenty-three
    /// (the powers of x + d multiplied out).
    /// </summary>
    /// <remarks>
    /// Kept with the surface, under the face's outline: the traces its boundary runs along and from where to where
    /// on each. A face turned inside out has the same, and so has a face rebuilt on the pieces of its own edges
    /// (an edge divided where another body's corner lies on it): the pieces are put together again here. A face
    /// with another outline on the same surface (what is left of it after a cut) is another entry.
    /// </remarks>
    private sealed class KeptFace
    {
        public required (Curve2 Trace, double From, double To)[][] Outline; public required Vec3d About; public required double[] Sums;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Surface, List<KeptFace>> Kept = new();

    /// <summary>A face's outline as the traces it runs along, pieces of one trace that follow each other put together, each loop from its least piece on and the loops in order.</summary>
    private static (Curve2 Trace, double From, double To)[][] Outline(Face face)
    {
        static int Number(Curve2 c) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(c);
        static bool Same(double a, double b) => Math.Abs(a - b) <= 1e-12 * (1 + Math.Abs(a));
        var loops = new List<(Curve2 Trace, double From, double To)[]>();
        foreach (var loop in face.Loops)
        {
            var runs = new List<(Curve2 Trace, double From, double To)>();
            foreach (var c in loop.Coedges)
            {
                double from = c.Forward ? c.Edge.T0 : c.Edge.T1, to = c.Forward ? c.Edge.T1 : c.Edge.T0;
                if (runs.Count > 0 && ReferenceEquals(runs[^1].Trace, c.Pcurve) && Same(runs[^1].To, from) && (runs[^1].To > runs[^1].From) == (to > from)) runs[^1] = (c.Pcurve, runs[^1].From, to);
                else runs.Add((c.Pcurve, from, to));
            }
            // (And the last with the first, where the loop was begun in the middle of a trace.)
            if (runs.Count > 1 && ReferenceEquals(runs[^1].Trace, runs[0].Trace) && Same(runs[^1].To, runs[0].From) && (runs[^1].To > runs[^1].From) == (runs[0].To > runs[0].From))
            {
                runs[0] = (runs[0].Trace, runs[^1].From, runs[0].To);
                runs.RemoveAt(runs.Count - 1);
            }
            int least = 0;
            for (int i = 1; i < runs.Count; i++)
                if (Number(runs[i].Trace) < Number(runs[least].Trace) || Number(runs[i].Trace) == Number(runs[least].Trace) && runs[i].From < runs[least].From) least = i;
            loops.Add(runs.Skip(least).Concat(runs.Take(least)).ToArray());
        }
        return loops.OrderBy(l => l.Length == 0 ? 0 : Number(l[0].Trace)).ThenBy(l => l.Length == 0 ? 0 : l[0].From).ToArray();
    }

    private static bool SameOutline((Curve2 Trace, double From, double To)[][] a, (Curve2 Trace, double From, double To)[][] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i].Length != b[i].Length) return false;
            for (int j = 0; j < a[i].Length; j++)
                if (!ReferenceEquals(a[i][j].Trace, b[i][j].Trace) || Math.Abs(a[i][j].From - b[i][j].From) > 1e-12 * (1 + Math.Abs(a[i][j].From)) || Math.Abs(a[i][j].To - b[i][j].To) > 1e-12 * (1 + Math.Abs(a[i][j].To))) return false;
        }
        return true;
    }

    /// <summary>
    /// Measured once for each shape and kept with it (a shape never changes once made): the kernel's own checks
    /// ask for a body's volume several times over, and measuring costs more than most operations do.
    /// </summary>
    public static MassProperties Compute(BrepShape shape) => shape.Measured ??= Measure(shape);

    private static MassProperties Measure(BrepShape shape)
    {
        // Moments are taken about a point inside the shape's extent, which keeps the numbers small and accurate.
        var box = Bounds.Of(shape);
        var o = box.IsEmpty ? Vec3d.Zero : box.Center;
        var total = new double[N];
        var part = new double[N];
        // (Each solid's own volume is kept as well: the check of a shape of several solids asks for every one's.)
        var volumes = new double[shape.Solids.Count];
        for (int si = 0; si < shape.Solids.Count; si++)
            foreach (var face in shape.Solids[si].Faces)
            {
                Array.Clear(part);
                FaceIntegrals(face, o, part);
                total[0] += part[0];
                for (int i = 1; i < N; i++) total[i] += face.Sense ? part[i] : -part[i];
                volumes[si] += face.Sense ? part[1] : -part[1];
            }
        shape.SolidVolumes = volumes;
        double vol = total[1], area = total[0];
        if (Math.Abs(vol) < 1e-300) return new MassProperties(0, area, o, new double[9]);
        var cl = new Vec3d(total[2], total[3], total[4]) / vol;
        double xx = total[5] - vol * cl.X * cl.X, yy = total[6] - vol * cl.Y * cl.Y, zz = total[7] - vol * cl.Z * cl.Z;
        double xy = total[8] - vol * cl.X * cl.Y, yz = total[9] - vol * cl.Y * cl.Z, zx = total[10] - vol * cl.Z * cl.X;
        // Inertia tensor about the centroid (row-major 3 × 3, unit density): Ixx = ∫(y² + z²) dV, products negated.
        var inertia = new[] { yy + zz, -xy, -zx, -xy, xx + zz, -yz, -zx, -yz, xx + yy };
        return new MassProperties(vol, area, o + cl, inertia);
    }

    /// <summary>
    /// Adds the integrals of the N integrands over one face (relative to the natural normal), taken about
    /// <paramref name="o"/>, to <paramref name="sum"/>. A flat polygon and a patch of straight lines are added up
    /// directly; any other face is measured by itself once (Alone) and moved here.
    /// </summary>
    private static void FaceIntegrals(Face face, Vec3d o, double[] sum)
    {
        if (FlatPolygon(face, o, sum) || StraightPatch(face, o, sum)) return;
        if (face.Loops.Count == 0) return;
        var outline = Outline(face);
        var list = Kept.GetOrCreateValue(face.Surface);
        KeptFace? kept;
        lock (list) kept = list.FirstOrDefault(x => SameOutline(x.Outline, outline));
        if (kept == null)
        {
            var first = face.Loops[0].Coedges[0].UvStart;
            var about = face.Surface.At(first.X, first.Y);
            var sums = new double[M];
            // (How large the face is, for what "settled" means where a number is next to nothing: from its edges.
            // The box of the face itself would do no better, and finding how far a spline surface bulges between
            // its edges took a sixth of the time such a face took to measure.)
            var around = Box3d.Empty;
            foreach (var l in face.Loops)
                foreach (var c in l.Coedges)
                {
                    if (c.Edge.IsDegenerate) { around.Add(c.Edge.V0.P); continue; }
                    var own = Bounds.Of(c.Edge); around.Add(own.Min); around.Add(own.Max);
                }
            double size = around.IsEmpty ? 0 : around.Diagonal;
            if (!(size > 1e-9)) size = Bounds.Of(face).Diagonal;
            Alone(face, about, sums, Math.Max(size, 1e-300));
            kept = new KeptFace { Outline = outline, About = about, Sums = sums };
            // (No more than a few outlines to a surface are kept: a plate cut a hundred times over has had a hundred.)
            lock (list) { if (list.Count >= 16) list.RemoveAt(0); list.Add(kept); }
        }
        // From the face's own point to the body's: each coordinate is the face's own plus d.
        var d = kept.About - o; var k = kept.Sums;
        sum[0] += k[0];
        sum[1] += k[1] + (d.X * k[11] + d.Y * k[12] + d.Z * k[13]) / 3;
        sum[2] += k[2] + d.X * k[14] + d.X * d.X / 2 * k[11];
        sum[3] += k[3] + d.Y * k[15] + d.Y * d.Y / 2 * k[12];
        sum[4] += k[4] + d.Z * k[16] + d.Z * d.Z / 2 * k[13];
        sum[5] += k[5] + 2 * d.X * k[2] + d.X * d.X * k[14] + d.X * d.X * d.X / 3 * k[11];
        sum[6] += k[6] + 2 * d.Y * k[3] + d.Y * d.Y * k[15] + d.Y * d.Y * d.Y / 3 * k[12];
        sum[7] += k[7] + 2 * d.Z * k[4] + d.Z * d.Z * k[16] + d.Z * d.Z * d.Z / 3 * k[13];
        sum[8] += k[8] + d.Y * k[2] + d.X * k[17] + d.X * d.Y * k[14] + d.X * d.X / 2 * k[20] + d.X * d.X * d.Y / 2 * k[11];
        sum[9] += k[9] + d.Z * k[3] + d.Y * k[18] + d.Y * d.Z * k[15] + d.Y * d.Y / 2 * k[21] + d.Y * d.Y * d.Z / 2 * k[12];
        sum[10] += k[10] + d.X * k[4] + d.Z * k[19] + d.Z * d.X * k[16] + d.Z * d.Z / 2 * k[22] + d.Z * d.Z * d.X / 2 * k[13];
    }

    /// <summary>The twenty-three integrals over one face by itself (relative to the natural normal), about a point of its own.</summary>
    /// <param name="size">The face's size (its box's diagonal): what "settled" is measured against where a piece's own share is next to nothing.</param>
    private static void Alone(Face face, Vec3d o, double[] sum, double size)
    {
        // What each of the numbers is at most about, for a face this size: an area, an area times a length (the
        // volume's share), times a length squared (the shares of the moments that give the centroid), times a
        // length cubed (of those of inertia); and for the twelve more, the same by the powers in them.
        var scale = new double[M];
        for (int q = 0; q < M; q++) scale[q] = Math.Pow(size, q == 0 ? 2 : q == 1 ? 3 : q <= 4 ? 4 : q <= 10 ? 5 : q <= 13 ? 2 : q <= 16 ? 3 : q <= 19 ? 4 : 3);
        var s = face.Surface;
        // Which way the inner integral runs (see the remarks above), and where it starts from: the first corner
        // of the boundary, so that a boundary piece that keeps to that line contributes nothing at all.
        bool alongV = AlongV(face);
        var first = face.Loops[0].Coedges[0].UvStart;
        double from = alongV ? first.Y : first.X;
        var g = new double[M]; var prev = new double[M]; var cur = new double[M];
        var (gx, gw) = Geo.GaussLegendre(10);
        var (g6x, g6w) = Geo.GaussLegendre(6);
        // Along u, a surface whose sections are arcs asks for a panel of sixteen points to every 45° of them, which
        // is safe for any such surface and twice what most need. Whether panels twice as wide do for this face is
        // found out once, at the three places of its boundary furthest from where the inner integral starts: if
        // they give there what the narrow ones give, to the last digit kept, they are used all over the face.
        double wider = 1;
        if (!alongV && !double.IsInfinity(s.UPanel))
        {
            var far = face.Loops.SelectMany(l => l.Coedges).SelectMany(c => new[] { 0.25, 0.5, 0.75 }.Select(part => c.Pcurve.At(c.Edge.T0 + part * (c.Edge.T1 - c.Edge.T0))))
                .OrderByDescending(uv => Math.Abs(uv.X - from)).Take(3).ToList();
            bool same = far.Count > 0;
            foreach (var uv in far)
            {
                Inner(s, o, alongV, from, uv.X, uv.Y, prev);
                Inner(s, o, alongV, from, uv.X, uv.Y, cur, 2);
                if (!Settled(prev, cur, scale)) same = false;
            }
            if (same) wider = 2;
        }
        // One panel of a boundary piece, from a to b, with a rule of the given points, added into "into".
        void Panel(Coedge c, double a, double b, double[] x, double[] w, double[] into)
        {
            for (int i = 0; i < x.Length; i++)
            {
                double t = 0.5 * (a + b) + 0.5 * (b - a) * x[i];
                var uv = c.Pcurve.At(t);
                // (A projected trace is asked its direction where its place is already known, not to look for it again.)
                var rate = c.Pcurve is ProjectedCurve2 traced ? traced.Deriv(t, uv) : c.Pcurve.Deriv(t);
                double d = alongV ? -rate.X : rate.Y;
                if (d == 0) continue;
                Inner(s, o, alongV, from, uv.X, uv.Y, g, wider);
                double wt = 0.5 * (b - a) * w[i] * d;
                for (int q = 0; q < M; q++) into[q] += wt * g[q];
            }
        }
        foreach (var loop in face.Loops)
            for (int ci = 0; ci < loop.Coedges.Count; ci++)
            {
                var c = loop.Coedges[ci];
                // Where this piece ends a hair away from where the next begins (an edge that is a fitted spline
                // passes its corner within the tolerance, not through it), the gap is closed with a straight step.
                // Tiny as it is, it makes the region a closed one, so that two faces sharing such an edge have
                // between them exactly the area the edge divides and nothing is counted twice or left out.
                Vec2d gapFrom = c.UvEnd, gapTo = loop.Coedges[(ci + 1) % loop.Coedges.Count].UvStart;
                // (What the outer integral is taken against: dv, or −du where the inner one runs along v.)
                double step = alongV ? gapFrom.X - gapTo.X : gapTo.Y - gapFrom.Y;
                if (Math.Abs(step) > 1e-14 * (1 + Math.Abs(alongV ? gapFrom.X : gapFrom.Y)) && Vec2d.Distance(gapFrom, gapTo) < 1e-4 * (1 + gapFrom.Length))
                    for (int i = 0; i < gx.Length; i++)
                    {
                        var uv = gapFrom + (gapTo - gapFrom) * (0.5 + 0.5 * gx[i]);
                        Inner(s, o, alongV, from, uv.X, uv.Y, g);
                        double w = 0.5 * gw[i] * step;
                        for (int q = 0; q < M; q++) sum[q] += w * g[q];
                    }
                // A boundary piece along which v does not change contributes nothing to ∮G dv (nor one along
                // which u does not change to ∮H du).
                if (c.Pcurve is Line2 straight && (alongV ? straight.D.X : straight.D.Y) == 0) continue;
                var cuts = new SortedSet<double> { c.Edge.T0, c.Edge.T1 };
                foreach (var b in c.Pcurve.Breaks(c.Edge.T0, c.Edge.T1)) cuts.Add(b);
                // (The knots of the edge's own curve matter only where its trace was worked out from that curve.
                // Any other trace is as smooth as it is itself, whatever the edge's curve is made of: a helix on a
                // cylinder, a spline of a hundred pieces, is one straight piece here.)
                if (c.Edge.Curve != null && c.Pcurve is ProjectedCurve2) foreach (var b in c.Edge.Curve.Breaks(c.Edge.T0, c.Edge.T1)) cuts.Add(b);
                // On a surface made of splines the integrand is smooth only between the surface's knots: the
                // boundary piece is also cut where it crosses one, in u or in v. (Left out, a piece that crosses
                // the knots of a thread's flank takes all the panels there are and is still not settled.)
                if (s is FreeSurface) foreach (var b in KnotCrossings(s, c)) cuts.Add(b);
                var cut = cuts.ToArray();
                // A boundary piece in many short stretches (along a fitted surface's knots, hundreds of them where a
                // profile is swept with a twist) is not measured stretch by stretch with ten points, then twenty to
                // see that the ten were enough: that was three quarters of the time such a body took to make. The
                // stretches are alike, so it is found out once, on five of them, how few points do (four, six or
                // ten: that one panel of them and two agree to the 1e-12 asked), and the rest are measured with
                // one panel of that many. Every fourth is still measured twice over and compared; the first that
                // does not agree puts all the stretches after it back to ten points and the full check.
                double[]? fx = null, fw = null;
                bool trusted = false;
                if (cut.Length > 9)
                {
                    int pieces = cut.Length - 1;
                    foreach (int points in new[] { 4, 6, 10 })
                    {
                        var (x, w) = Geo.GaussLegendre(points);
                        bool does = true;
                        foreach (int k in new[] { 0, 1, pieces / 2, pieces - 2, pieces - 1 }.Distinct())
                        {
                            Array.Clear(prev); Array.Clear(cur);
                            double a = cut[k], b = cut[k + 1], m = 0.5 * (a + b);
                            Panel(c, a, b, x, w, prev); Panel(c, a, m, x, w, cur); Panel(c, m, b, x, w, cur);
                            if (!Settled(prev, cur, scale)) { does = false; break; }
                        }
                        if (does) { fx = x; fw = w; trusted = true; break; }
                    }
                }
                for (int k = 0; k + 1 < cut.Length; k++)
                {
                    if (trusted)
                    {
                        Array.Clear(cur);
                        Panel(c, cut[k], cut[k + 1], fx!, fw!, cur);
                        if (k % 4 == 2)
                        {
                            Array.Copy(cur, prev, M); Array.Clear(cur);
                            double m = 0.5 * (cut[k] + cut[k + 1]);
                            Panel(c, cut[k], m, fx!, fw!, cur); Panel(c, m, cut[k + 1], fx!, fw!, cur);
                            if (!Settled(prev, cur, scale)) trusted = false;
                        }
                        if (trusted) { for (int q = 0; q < M; q++) sum[q] += c.Forward ? cur[q] : -cur[q]; continue; }
                    }
                    // Panels are doubled until the result settles (to 1e-12 of its size): two against four, sixty
                    // places asked at the least. A piece that has been cut at all (at the knots of a fitted curve,
                    // or where it crosses the knots of a spline surface) is in short smooth stretches, which one
                    // panel of ten points nearly always measures to that: so that is tried first, and only where it
                    // fails are the panels doubled, from one against two. So is a piece on a spline surface that
                    // crosses none of its knots: between knots such a surface is a polynomial. Any other piece in
                    // one stretch (a whole circle, a helix) goes straight to two against four.
                    bool have = false;
                    if (cut.Length > 2 || s is FreeSurface)
                    {
                        // (One panel of ten points against one of six: where the six already give what the ten
                        // give, the ten are right, and sixteen places have been asked.)
                        Array.Clear(prev); Array.Clear(cur);
                        Panel(c, cut[k], cut[k + 1], g6x, g6w, prev);
                        Panel(c, cut[k], cut[k + 1], gx, gw, cur);
                        if (Settled(prev, cur, scale)) { for (int q = 0; q < M; q++) sum[q] += c.Forward ? cur[q] : -cur[q]; continue; }
                        Array.Copy(cur, prev, M); have = true;
                    }
                    for (int panels = 2; panels <= 128; panels *= 2)
                    {
                        Array.Clear(cur);
                        for (int j = 0; j < panels; j++)
                            Panel(c, cut[k] + (cut[k + 1] - cut[k]) * j / panels, cut[k] + (cut[k + 1] - cut[k]) * (j + 1) / panels, gx, gw, cur);
                        if (have && Settled(prev, cur, scale)) break;
                        Array.Copy(cur, prev, M); have = true;
                    }
                    for (int q = 0; q < M; q++) sum[q] += c.Forward ? cur[q] : -cur[q];
                }
            }
    }

    /// <summary>
    /// The integrals over a flat face with straight edges only (a polygon, with or without holes), added up directly.
    /// False for any other face.
    /// </summary>
    /// <remarks>
    /// Each outline is cut into triangles from its first corner; those of a hole, and those that lie outside a
    /// polygon that is not convex, count as negative, so that what is left is the polygon. On a triangle every
    /// integrand is a polynomial of the third degree at most (the normal is the same all over the face), and seven
    /// points add such a polynomial up exactly. A body of flat faces (a box, a plate, anything made from a mesh)
    /// is measured in a hundredth of the time following its boundaries takes.
    /// </remarks>
    private static bool FlatPolygon(Face face, Vec3d o, double[] sum)
    {
        if (face.Surface is not PlaneSurface plane) return false;
        foreach (var l in face.Loops)
            foreach (var c in l.Coedges)
                if (c.Edge.IsDegenerate || c.Edge.Curve is not Line3 || c.Pcurve is not Line2) return false;
        var natural = Vec3d.Cross(plane.X, plane.Y);
        double length = natural.Length;
        if (!(length > 0)) return false;
        var unit = natural / length;
        // Radon's seven points on a triangle (exact to the fifth degree): the middle, and three each at two distances
        // from the corners.
        double r = Math.Sqrt(15), a1 = (6 - r) / 21, a2 = (6 + r) / 21, w0 = 9.0 / 40, w1 = (155 - r) / 1200, w2 = (155 + r) / 1200;
        var g = new double[N];
        // The polygon's corners are where the edges' traces in the plane begin and end, not where the corners of the
        // body are: a corner may lie off the plane by the modelling tolerance (the end of a round that was worked
        // out by a search), and a face is its surface within its traces, here as on every other kind of face. Where
        // one trace ends a hair from where the next begins, the step between the two is a side of the polygon.
        var corners = new List<Vec3d>();
        foreach (var l in face.Loops)
        {
            corners.Clear();
            foreach (var c in l.Coedges)
            {
                Vec2d from = c.UvStart, to = c.UvEnd;
                corners.Add(plane.O + plane.X * from.X + plane.Y * from.Y - o);
                corners.Add(plane.O + plane.X * to.X + plane.Y * to.Y - o);
            }
            var first = corners[0];
            for (int i = 1; i + 1 < corners.Count; i++)
            {
                Vec3d b = corners[i], c = corners[i + 1];
                // The triangle's area, counted against the face's own normal: negative where it runs the other way round.
                double area = Vec3d.Dot(Vec3d.Cross(b - first, c - first), unit) / 2;
                if (area == 0) continue;
                // The integrands take n = Su × Sv and add up over (u, v): that is the unit normal over the face's area.
                Integrands(g, w0 * area, (first + b + c) / 3, unit);
                foreach (var (at, weight) in new[] { (a1, w1), (a2, w2) })
                {
                    double far = 1 - 2 * at;
                    Integrands(g, weight * area, first * far + b * at + c * at, unit);
                    Integrands(g, weight * area, first * at + b * far + c * at, unit);
                    Integrands(g, weight * area, first * at + b * at + c * far, unit);
                }
            }
        }
        for (int q = 0; q < N; q++) sum[q] += g[q];
        return true;
    }

    /// <summary>
    /// The integrals over a face that is a whole rectangle of (u, v) on a surface of straight lines between two
    /// splines without weights (the wall under one piece of an outline wrapped round a cylinder, the side of a ruled
    /// loft), added up directly. False for any other face.
    /// </summary>
    /// <remarks>
    /// Between two knots such a surface is a polynomial: of the splines' degree d along u, of the first degree along
    /// v. So is every integrand but the area's (of degree 5d − 1 along u at most, of the fourth along v), and Gauss's
    /// rule with enough points adds a polynomial up exactly: no boundary to follow, nothing to refine. A body with
    /// some hundreds of such walls (lettering embossed on a cylinder) is measured in a tenth of the time. The area's
    /// integrand is the root of a polynomial that is nowhere near nothing; the same points measure it to a
    /// million-millionth.
    /// </remarks>
    private static bool StraightPatch(Face face, Vec3d o, double[] sum)
    {
        if (face.Surface is not LoftSurface { VDegree: 1, Curves.Count: 2 } s || face.Loops.Count != 1) return false;
        int degree = 0;
        foreach (var c in s.Curves)
            if (c is BSpline3 { Weights: null } spline) degree = Math.Max(degree, spline.Degree);
            else if (c is Line3) degree = Math.Max(degree, 1);
            else return false;
        // The sides: each along one parameter line, and together the rectangle's whole boundary, once round. (A
        // side may be in several pieces: the helix along a thread's flank is divided where it passes the seam of
        // the shaft.)
        double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
        foreach (var c in face.Loops[0].Coedges)
            foreach (var p in new[] { c.UvStart, c.UvEnd })
            {
                u0 = Math.Min(u0, p.X); u1 = Math.Max(u1, p.X); v0 = Math.Min(v0, p.Y); v1 = Math.Max(v1, p.Y);
            }
        double hair = 1e-12 * (1 + Math.Abs(u0) + Math.Abs(u1) + Math.Abs(v0) + Math.Abs(v1));
        if (!(u1 - u0 > 1e3 * hair) || !(v1 - v0 > 1e3 * hair)) return false;
        double alongU = 0, alongV = 0;
        foreach (var c in face.Loops[0].Coedges)
        {
            if (c.Pcurve is not Line2) return false;
            Vec2d a = c.UvStart, b = c.UvEnd;
            bool level = Math.Abs(a.Y - b.Y) <= hair && (Math.Abs(a.Y - v0) <= hair || Math.Abs(a.Y - v1) <= hair);
            bool upright = Math.Abs(a.X - b.X) <= hair && (Math.Abs(a.X - u0) <= hair || Math.Abs(a.X - u1) <= hair);
            if (level) alongU += Math.Abs(a.X - b.X); else if (upright) alongV += Math.Abs(a.Y - b.Y); else return false;
        }
        int sides = face.Loops[0].Coedges.Count;
        if (Math.Abs(alongU - 2 * (u1 - u0)) > sides * hair || Math.Abs(alongV - 2 * (v1 - v0)) > sides * hair) return false;
        var (xu, wu) = Geo.GaussLegendre((5 * degree + 1) / 2 + 1);
        var (xv, wv) = Geo.GaussLegendre(6);
        var g = new double[N];
        double from = u0;
        var stops = s.UBreaks(u0, u1).ToList();
        stops.Add(u1);
        Curve3 first = s.Curves[0], second = s.Curves[1];
        double rate0 = s.To[0] - s.From[0], rate1 = s.To[1] - s.From[1];
        foreach (double to in stops)
        {
            for (int i = 0; i < xu.Length; i++)
            {
                // The two curves at this u, once: across, the surface is the straight line between their points
                // (and the way it runs along u the straight blend of the ways they run).
                // (On a surface that closes on itself a face may run on past the seam: there the curves start again.)
                double u = 0.5 * (from + to) + 0.5 * (to - from) * xu[i], within = s.UClosed ? u - Math.Floor(u) : u;
                first.Eval(s.From[0] + within * rate0, out var a, out var da);
                second.Eval(s.From[1] + within * rate1, out var b, out var db);
                da *= rate0; db *= rate1;
                Vec3d across = b - a;
                for (int j = 0; j < xv.Length; j++)
                {
                    double v = 0.5 * (v0 + v1) + 0.5 * (v1 - v0) * xv[j];
                    Integrands(g, 0.25 * (to - from) * (v1 - v0) * wu[i] * wv[j], a + across * v - o, Vec3d.Cross(da + (db - da) * v, across));
                }
            }
            from = to;
        }
        for (int q = 0; q < N; q++) sum[q] += g[q];
        return true;
    }

    /// <summary>Adds the eleven integrands at one point of a surface (p from the point the moments are taken about, n = Su × Sv), with a weight.</summary>
    private static void Integrands(double[] g, double wt, Vec3d p, Vec3d n)
    {
        g[0] += wt * n.Length;
        g[1] += wt * Vec3d.Dot(p, n) / 3;
        g[2] += wt * p.X * p.X / 2 * n.X; g[3] += wt * p.Y * p.Y / 2 * n.Y; g[4] += wt * p.Z * p.Z / 2 * n.Z;
        g[5] += wt * p.X * p.X * p.X / 3 * n.X; g[6] += wt * p.Y * p.Y * p.Y / 3 * n.Y; g[7] += wt * p.Z * p.Z * p.Z / 3 * n.Z;
        g[8] += wt * p.X * p.X * p.Y / 2 * n.X; g[9] += wt * p.Y * p.Y * p.Z / 2 * n.Y; g[10] += wt * p.Z * p.Z * p.X / 2 * n.Z;
        if (g.Length <= N) return;
        g[11] += wt * n.X; g[12] += wt * n.Y; g[13] += wt * n.Z;
        g[14] += wt * p.X * n.X; g[15] += wt * p.Y * n.Y; g[16] += wt * p.Z * n.Z;
        g[17] += wt * p.X * p.Y * n.X; g[18] += wt * p.Y * p.Z * n.Y; g[19] += wt * p.Z * p.X * n.Z;
        g[20] += wt * p.Y * n.X; g[21] += wt * p.Z * n.Y; g[22] += wt * p.X * n.Z;
    }

    /// <summary>
    /// Whether a face's inner integral runs along v: on a cylinder, and on a surface of straight lines between two
    /// curves (straight along v, so nothing to stop at).
    /// </summary>
    private static bool AlongV(Face face)
    {
        // A cylinder is straight along v as well, and there every integrand is a polynomial of the third degree at
        // most: three points add it up exactly, where along u it takes sixteen for every eighth of a turn (and the
        // face left between the turns of a thread goes many times round).
        if (face.Surface is CylinderSurface) return true;
        // Between two curves the surface is straight along v: eight points add any stretch of it up, where along u
        // every knot of the two curves is a place to stop at.
        if (Ruled(face.Surface)) return true;
        // The offset of a surface that is straight along v (a spline side, a squashed cylinder, a surface of
        // straight lines between two curves) has no knots along v either, and along u every knot of the basis: a
        // side fitted to a tapered outline has hundreds, and the inner integral would walk them all again for
        // every point of the boundary. Along v it is one smooth stretch.
        return face.Surface is OffsetSurface { Basis: ExtrusionSurface or CylinderSurface } || face.Surface is OffsetSurface off && Ruled(off.Basis);
    }

    /// <summary>
    /// A surface of straight lines between two curves: this kernel's own (a loft through two sections), or the
    /// same thing as a spline surface, which is what such a loft is once it has been to a STEP file and back (two
    /// rows of control points, joined by straight lines, no weights).
    /// </summary>
    private static bool Ruled(Surface s) =>
        s is LoftSurface { VDegree: 1, Curves.Count: 2 } || (s is BSplineSurface { VDegree: 1, Weights: null } b && b.Poles.GetLength(1) == 2);

    /// <summary>The parameters at which a boundary piece crosses a knot line of its (spline) surface.</summary>
    private static List<double> KnotCrossings(Surface s, Coedge c)
    {
        var found = new List<double>();
        double t0 = c.Edge.T0, t1 = c.Edge.T1;
        int n = 32;
        var steps = new List<double>(n + 1);
        List<Vec2d> at;
        // (A projected trace has been followed already, at forty-nine places: where the piece is all of it, those
        // are the places looked at, and the trace is not asked again, which costs a search of the surface each time.)
        if (c.Pcurve is ProjectedCurve2 traced && traced.Followed(t0, t1) is { } table)
        {
            n = table.Length - 1;
            for (int i = 0; i <= n; i++) steps.Add(i == n ? t1 : t0 + (t1 - t0) * i / n);
            at = table.ToList();
        }
        else
        {
            for (int i = 0; i <= n; i++) steps.Add(i == n ? t1 : t0 + (t1 - t0) * i / n);
            at = steps.Select(c.Pcurve.At).ToList();
        }
        foreach (bool alongU in new[] { true, false })
        {
            double lo = at.Min(p => alongU ? p.X : p.Y), hi = at.Max(p => alongU ? p.X : p.Y);
            if (!(hi - lo > 1e-12)) continue;
            foreach (double knot in alongU ? s.UBreaks(lo, hi) : s.VBreaks(lo, hi))
            {
                if (c.Pcurve is Line2 line)
                {
                    double d = alongU ? line.D.X : line.D.Y, p = alongU ? line.P.X : line.P.Y, t = (knot - p) / d;
                    if (t > t0 && t < t1) found.Add(t);
                }
                else
                {
                    // (From the places already looked at: asking a trace on a spline surface where it is costs a
                    // search of the surface each time, and there may be a dozen knots to ask about.)
                    double F(double x) { var uv = c.Pcurve.At(x); return (alongU ? uv.X : uv.Y) - knot; }
                    double fa = (alongU ? at[0].X : at[0].Y) - knot;
                    for (int i = 1; i <= n; i++)
                    {
                        double fb = (alongU ? at[i].X : at[i].Y) - knot;
                        if (fb == 0) { if (i < n) found.Add(steps[i]); }
                        else if (fa != 0 && (fa < 0) != (fb < 0))
                        {
                            // (Closed in on from what the trace says at the two places now, not from what was
                            // kept of it. And the place found is given to a part in 2^36 of the piece, a hundred
                            // thousand times finer than a cut at a knot needs to be: the trace of a body that has
                            // been moved and the trace of the same body read from a file differ in their last
                            // digit, halving went by the trace's sign alone and found the same place for both,
                            // this goes by its values and would find two places a last digit apart, and the same
                            // body would then be measured to a different last digit.)
                            double fromA = F(steps[i - 1]), fromB = F(steps[i]);
                            double t = fromA == 0 ? steps[i - 1] : fromB == 0 ? steps[i] : (fromA < 0) != (fromB < 0) ? Geo.Root(steps[i - 1], fromA, steps[i], fromB, F) : double.NaN;
                            const double grain = 68719476736.0;
                            if (!double.IsNaN(t) && t1 != t0) t = t0 + Math.Round((t - t0) / (t1 - t0) * grain) / grain * (t1 - t0);
                            if (t > t0 && t < t1) found.Add(t);
                        }
                        fa = fb;
                    }
                }
            }
        }
        return found;
    }

    /// <summary>
    /// Whether doubling the panels changed nothing that matters: each number to 1e-12 of itself, or, where a piece's
    /// share of a number is next to nothing (a moment about the body's middle passes through zero along the way),
    /// to 1e-15 of what that number is for the whole body. (Without the second, such a share can never settle:
    /// it is the difference of two large numbers, good to their last digit only, and a curve of two hundred pieces
    /// would have every piece measured with all the panels there are.)
    /// </summary>
    private static bool Settled(double[] a, double[] b, double[] scale)
    {
        for (int q = 0; q < a.Length; q++)
            if (Math.Abs(a[q] - b[q]) > 1e-12 * Math.Max(Math.Abs(b[q]), 1e-9) + 1e-14 + 1e-15 * scale[q]) return false;
        return true;
    }

    /// <summary>
    /// G(u, v) = ∫ F(s, v) ds from <paramref name="from"/> to u, in panels no wider than the surface asks for. Or,
    /// along v, H(u, v) = ∫ F(u, s) ds from <paramref name="from"/> to v.
    /// </summary>
    /// <param name="wider">How many times wider than the surface asks for the panels along u may be (see Alone, which finds out).</param>
    private static void Inner(Surface s, Vec3d o, bool alongV, double from, double u, double v, double[] g, double wider = 1)
    {
        Array.Clear(g);
        double to = alongV ? v : u;
        if (to == from) return;
        double lo = Math.Min(from, to), hi = Math.Max(from, to), sign = to > from ? 1 : -1;
        // (An offset surface is smooth along v but no polynomial there, unless its basis is pushed straight along
        // v, a spline side or a squashed cylinder, when it is one too: sixteen points, and four panels where the
        // basis's lines turn as they go, between two curves.)
        bool twisting = s is OffsetSurface { Basis: LoftSurface or BSplineSurface };
        // (Along u a surface of straight lines between two of its sections' ends, the side of a flat-sided profile
        // swept with a twist, is as straight as the others are along v: eight points there too.)
        var (x, w) = Geo.GaussLegendre(alongV ? (s is CylinderSurface ? 3 : s is OffsetSurface ? 16 : 8) : s is LoftSurface { StraightAlongU: true } ? 8 : 16);
        double a = lo;
        // Walk the knots of the surface (if it has any) between lo and hi, and split each stretch into panels.
        // (Along v the surface is straight: every integrand but the area's is a polynomial there, of the fourth
        // degree at most, and the area's is the root of one that is never near nothing. Eight points measure that
        // to the last digit; on a cylinder, where the area's is a polynomial too, three.)
        var stops = (alongV ? s.VBreaks(lo, hi) : s.UBreaks(lo, hi)).ToList();
        stops.Add(hi);
        foreach (var b in stops)
        {
            int panels = alongV ? (twisting ? 4 : 1) : double.IsInfinity(s.UPanel) ? 1 : Math.Max(1, (int)Math.Ceiling((b - a) / (s.UPanel * wider) - 1e-9));
            for (int j = 0; j < panels; j++)
            {
                double pa = a + (b - a) * j / panels, pb = a + (b - a) * (j + 1) / panels;
                for (int i = 0; i < x.Length; i++)
                {
                    double t = 0.5 * (pa + pb) + 0.5 * (pb - pa) * x[i], wt = 0.5 * (pb - pa) * w[i] * sign;
                    Vec3d p, su, sv;
                    if (alongV) s.Eval(u, t, out p, out su, out sv); else s.Eval(t, v, out p, out su, out sv);
                    Integrands(g, wt, p - o, Vec3d.Cross(su, sv));
                }
            }
            a = b;
        }
    }
}

/// <summary>The bounding box of a shape, from its exact curves and surfaces.</summary>
internal static class Bounds
{
    public static Box3d Of(BrepShape shape)
    {
        var box = Box3d.Empty;
        foreach (var e in shape.Edges()) if (!e.IsDegenerate) { var own = Of(e); box.Add(own.Min); box.Add(own.Max); }
        foreach (var f in shape.Faces)
        {
            foreach (var l in f.Loops) foreach (var c in l.Coedges) if (c.Edge.IsDegenerate) box.Add(c.Edge.V0.P);
            AddInterior(ref box, f);
        }
        return box;
    }

    /// <summary>The box of one face: of its edges and of what its surface adds between them.</summary>
    public static Box3d Of(Face f)
    {
        var box = Box3d.Empty;
        foreach (var l in f.Loops)
            foreach (var c in l.Coedges)
            {
                if (c.Edge.IsDegenerate) { box.Add(c.Edge.V0.P); continue; }
                var own = Of(c.Edge); box.Add(own.Min); box.Add(own.Max);
            }
        AddInterior(ref box, f);
        return box;
    }

    /// <summary>
    /// The box of one edge, from its exact curve. Kept with the edge: a cut asks for the box of every face of both
    /// bodies, each edge is in two of them, and the box of a spline (a helix of a hundred control points) takes a
    /// search along it.
    /// </summary>
    public static Box3d Of(Edge e)
    {
        if (e.Box is { } known) return known;
        var box = Box3d.Empty;
        if (e.IsDegenerate) box.Add(e.V0.P); else AddCurve(ref box, e.Curve!, e.T0, e.T1);
        e.Box = box;
        return box;
    }

    private static void AddCurve(ref Box3d box, Curve3 c, double a, double b)
    {
        box.Add(c.At(a)); box.Add(c.At(b));
        switch (c)
        {
            case Line3: break;
            case Ellipse3 e:
                // Along axis k the ellipse is O + cos t·A[k] + sin t·B[k]: its extremes are at t = atan2(B[k], A[k]) and
                // half a turn on.
                for (int k = 0; k < 3; k++)
                {
                    double t0 = Math.Atan2(e.B[k], e.A[k]);
                    for (int m = -4; m <= 4; m++) { double t = t0 + m * Math.PI; if (t > a && t < b) box.Add(e.At(t)); }
                }
                break;
            default:
                // Free-form: fine samples, then each sample that tops its neighbours is refined by golden section.
                {
                    // (The curve is asked where it is once at each sample, not eighteen times: for each of the three
                    // axes, either way, at the sample and at the one before and the one after.)
                    var ts = c.Sample(a, b, 1e-3, 0.05);
                    var at = new Vec3d[ts.Count];
                    for (int i = 0; i < ts.Count; i++) box.Add(at[i] = c.At(ts[i]));
                    for (int k = 0; k < 3; k++)
                        foreach (var sgn in new[] { 1.0, -1.0 })
                            for (int i = 1; i + 1 < ts.Count; i++)
                            {
                                double here = sgn * at[i][k];
                                if (!(here >= sgn * at[i - 1][k] && here >= sgn * at[i + 1][k])) continue;
                                double f(double t) => sgn * c.At(t)[k];
                                box.Add(c.At(Golden(f, ts[i - 1], ts[i + 1], 1e-7 * (ts[i + 1] - ts[i - 1]))));
                            }
                }
                break;
        }
    }

    /// <summary>Maximum of f on [a, b] (one hump) by golden-section search.</summary>
    private static double Golden(Func<double, double> f, double a, double b, double within = 0)
    {
        const double gr = 0.6180339887498949;
        double c = b - gr * (b - a), d = a + gr * (b - a), fc = f(c), fd = f(d);
        for (int i = 0; i < 60 && b - a > Math.Max(within, 1e-13 * Math.Max(1, Math.Abs(a))); i++)
        {
            if (fc > fd) { b = d; d = c; fd = fc; c = b - gr * (b - a); fc = f(c); }
            else { a = c; c = d; fc = fd; d = a + gr * (b - a); fd = f(d); }
        }
        return 0.5 * (a + b);
    }

    /// <summary>
    /// Points inside a face where it reaches furthest along an axis (the top of a dome): only surfaces curved both ways
    /// have them; elsewhere the extremes are on the boundary edges.
    /// </summary>
    private static void AddInterior(ref Box3d box, Face f)
    {
        var s = f.Surface;
        if (s is PlaneSurface or CylinderSurface or ConeSurface or ExtrusionSurface) return;
        // (Nor has a surface of straight lines between two curves: along a line the furthest point is one of its ends.)
        if (s is LoftSurface { VDegree: 1, Curves.Count: 2 }) return;
        // (Looked for once for a face, and kept with it: a face does not change.)
        if (f.Bulge is not { } bulge)
        {
            bulge = Box3d.Empty;
            Interior(ref bulge, f);
            f.Bulge = bulge;
        }
        if (!bulge.IsEmpty) { box.Add(bulge.Min); box.Add(bulge.Max); }
    }

    private static void Interior(ref Box3d box, Face f)
    {
        var s = f.Surface;
        // (u, v) box of the face and a coarse polygon of its boundary for the inside test.
        var poly = new List<List<Vec2d>>();
        double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
        foreach (var l in f.Loops)
        {
            var ring = new List<Vec2d>();
            foreach (var c in l.Coedges)
            {
                const int n = 24;
                for (int i = 0; i < n; i++)
                {
                    double t = c.Forward ? c.Edge.T0 + (c.Edge.T1 - c.Edge.T0) * i / n : c.Edge.T1 - (c.Edge.T1 - c.Edge.T0) * i / n;
                    var p = c.Pcurve.At(t);
                    ring.Add(p);
                    u0 = Math.Min(u0, p.X); u1 = Math.Max(u1, p.X); v0 = Math.Min(v0, p.Y); v1 = Math.Max(v1, p.Y);
                }
            }
            poly.Add(ring);
        }
        bool Inside(double u, double v)
        {
            bool inside = false;
            foreach (var r in poly)
                for (int i = 0, j = r.Count - 1; i < r.Count; j = i++)
                    if (r[i].Y > v != r[j].Y > v && u < (r[j].X - r[i].X) * (v - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X) inside = !inside;
            return inside;
        }
        var rim = Box3d.Empty;
        foreach (var l in f.Loops)
            foreach (var c in l.Coedges)
            {
                if (c.Edge.IsDegenerate) { rim.Add(c.Edge.V0.P); continue; }
                var own = Of(c.Edge); rim.Add(own.Min); rim.Add(own.Max);
            }
        // A grid over the box; each grid point that tops its eight neighbours along an axis is refined by a few rounds
        // of golden section in u and v in turn.
        int gu = 48, gv = 48;
        // (A spline surface is a polynomial between its knots, of its own degree each way, and a face of it that
        // lies within a span or two has no more tops than that allows: the grid then has twice as many steps to
        // a span as the degree and one more, sixteen at the least, where forty-eight were taken whatever the
        // face. A thread read from a file is hundreds of such faces, each a span or two of a quintic.)
        // (Not a weighted one, which is a quotient of two such and may turn more sharply.)
        if (s is BSplineSurface { Weights: null } spline)
        {
            static int Steps(double[] knots, int degree, double from, double to)
            {
                int spans = 0;
                for (int i = 0; i + 1 < knots.Length; i++)
                    if (knots[i + 1] > knots[i] && knots[i + 1] > from && knots[i] < to) spans++;
                return Math.Clamp(Math.Max(1, spans) * 2 * (degree + 1), 16, 48);
            }
            gu = Steps(spline.UKnots, spline.UDegree, u0, u1); gv = Steps(spline.VKnots, spline.VDegree, v0, v1);
        }
        var pts = new Vec3d[gu + 1, gv + 1];
        for (int i = 0; i <= gu; i++)
            for (int j = 0; j <= gv; j++) pts[i, j] = s.At(u0 + (u1 - u0) * i / gu, v0 + (v1 - v0) * j / gv);
        double du = (u1 - u0) / gu, dv = (v1 - v0) / gv;
        for (int k = 0; k < 3; k++)
            foreach (var sgn in new[] { 1.0, -1.0 })
                for (int i = 0; i <= gu; i++)
                    for (int j = 0; j <= gv; j++)
                    {
                        double here = sgn * pts[i, j][k], drop = 0;
                        bool top = true;
                        for (int a = -1; a <= 1 && top; a++)
                            for (int b = -1; b <= 1 && top; b++)
                            {
                                int ii = i + a, jj = j + b;
                                if ((a == 0 && b == 0) || ii < 0 || ii > gu || jj < 0 || jj > gv) continue;
                                double there = sgn * pts[ii, jj][k];
                                drop = Math.Max(drop, here - there);
                                // Equal neighbours (a whole row of the grid is one point at a pole): only the first of
                                // them is followed up.
                                if (there > here || (there == here && (ii < i || (ii == i && jj < j)))) top = false;
                            }
                        if (!top) continue;
                        // A top that cannot reach past the face's own edges adds nothing to any box the face is in
                        // (the edges are in it already) and is not followed up. How much higher than the grid's
                        // point the surface can stand near it: no more than it falls from that point to the lowest
                        // of the points round it, and for a rounded top a quarter of that.
                        if (!rim.IsEmpty && here + drop <= (sgn > 0 ? rim.Max[k] : -rim.Min[k])) continue;
                        double u = u0 + du * i, v = v0 + dv * j;
                        // (In u and v in turn until neither moves by a millionth of a step of the grid: at a top the
                        // surface is level, and that far from it it stands a million-millionth of a step lower.)
                        for (int round = 0; round < 6; round++)
                        {
                            double uu = u, vv = v;
                            u = Golden(x => sgn * s.At(x, vv)[k], Math.Max(u0, uu - du), Math.Min(u1, uu + du), 1e-7 * du);
                            double un = u;
                            v = Golden(y => sgn * s.At(un, y)[k], Math.Max(v0, vv - dv), Math.Min(v1, vv + dv), 1e-7 * dv);
                            if (Math.Abs(u - uu) <= 1e-6 * du && Math.Abs(v - vv) <= 1e-6 * dv) break;
                        }
                        if (Inside(u, v)) box.Add(s.At(u, v));
                    }
    }
}
