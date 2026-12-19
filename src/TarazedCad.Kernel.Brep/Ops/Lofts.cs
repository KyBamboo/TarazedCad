// Loft: a solid through a row of outlines (sections), each on its own plane.
//
// Every side of an outline is paired with the same-numbered side of the next outline, and between each pair runs one
// face. With "ruled" asked for, or with only two sections, the faces between two consecutive sections are made of the
// straight lines joining matching points of the two sides: a flat face where two straight sides lie in one plane, a
// cylinder or cone where two matching arcs share an axis, a ruled surface otherwise. With three or more sections
// and "smooth" asked for, each side of the outline gets one surface through all the sections, curved from
// section to section. The first and last sections close the solid as flat faces; holes in the outlines run through
// it, each lofted the same way.
//
// What pairs with what: the outlines are first all made to run the same way round as seen along the loft (an outline
// drawn on a plane that faces the other way is walked backwards), then each outline is started at the corner that
// brings its corners nearest, in all, to the corners of the outline before it.
//
// A side that is a line, a circular or elliptic arc, or a spline is taken as it is: the surface is built on the
// curves themselves (see LoftSurface), so the sections' edges stay exact lines and circles, the surface passes
// through them exactly, and matching points are the same fraction of the way along each side (by angle, on an arc).
//
// Outlines that do not have the same number of sides (a square to a circle, a hexagon to a rectangle) are first
// given the same number: sides are cut in two where the other outline has a corner (see Paired). A loft closed
// into a ring carries on from the last section round to the first, and has no flat ends.
//
// Not covered, and refused (the combined kernel then hands the loft to OpenCascade): a section lying edge-on to the
// way the loft runs. The result must pass the kernel's validity check, and its faces may not pass through each
// other.

using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

internal static class Lofts
{
    private static KernelException NotYet(string what) => new($"The Tarazed kernel cannot loft {what} yet.");

    public static List<Solid> Run(IReadOnlyList<PlanarProfile> sections, LoftOptions options)
    {
        if (sections == null || sections.Count < 2) throw new KernelException("Loft needs at least two sections.");
        var matched = LoftSections.Match(sections);
        int count = matched.Count;
        bool ring = options.Closed;
        if (ring && count < 3) throw new KernelException("A loft closed into a ring needs at least three sections.");
        bool smooth = !options.Ruled && count > 2;
        var solids = new List<Solid>();
        for (int r = 0; r < matched[0].Regions.Count; r++)
        {
            // Which way the loft runs at each section (from the middle of the outline to the middle of the next),
            // and on which side of the section's plane that is.
            var centres = matched.Select(s => LoftSections.Centroid3(s.Plane, s.Regions[r].Outer)).ToArray();
            var along = new bool[count];
            for (int k = 0; k < count; k++)
            {
                var travel = ring ? centres[(k + 1) % count] - centres[k] : k + 1 < count ? centres[k + 1] - centres[k] : centres[k] - centres[k - 1];
                double side = Vec3d.Dot(matched[k].Plane.ZDir, travel);
                if (Math.Abs(side) < 1e-6 * travel.Length || travel.Length < 1e-9) throw NotYet("through a section that lies edge-on to the way the loft runs");
                along[k] = side > 0;
            }

            var faces = new List<Face>();
            var firstLoops = new List<List<(Edge, bool)>>(); var lastLoops = new List<List<(Edge, bool)>>();
            int loops = 1 + matched[0].Regions[r].Holes.Count;
            for (int l = 0; l < loops; l++)
            {
                // The outline's sides on every section, all running the same way round as seen along the loft and
                // starting at matching corners.
                var rings = new List<List<(Edge Edge, bool Forward, Curve2d Source)>>();
                var middles = new List<Vec3d>();
                // (The way the loft passes through each section: its plane's normal, on the side the loft goes to.)
                var heading = Enumerable.Range(0, count).Select(k => matched[k].Plane.ZDir * (along[k] ? 1 : -1)).ToList();
                for (int k = 0; k < count; k++)
                {
                    var region = matched[k].Regions[r];
                    var loop = l == 0 ? region.Outer : region.Holes[l - 1];
                    middles.Add(LoftSections.Centroid3(matched[k].Plane, loop));
                    if (along[k] != along[0]) loop = loop.Reversed();
                    rings.Add(Make.ProfileEdges(matched[k].Plane, loop));
                }
                if (rings.All(x => x.Count == rings[0].Count) && rings[0].Count > 1)
                {
                    // The same number of sides, and corners to go by: each outline is started at the corner that
                    // brings its corners nearest, in all, to those of the outline before it, each corner seen from
                    // its own outline's middle and the earlier outline turned as the loft's direction has turned
                    // between the two (sections round a bend or a ring face different ways).
                    for (int k = 1; k < count; k++)
                    {
                        var edges = rings[k]; var before = rings[k - 1];
                        var carry = Carry(heading[k - 1], heading[k]);
                        var was = before.Select(x => carry.TransformVector(Start(x).P - middles[k - 1])).ToArray();
                        int m = edges.Count, best = 0; double least = double.MaxValue;
                        for (int shift = 0; shift < m; shift++)
                        {
                            double sum = 0;
                            for (int i = 0; i < m; i++) sum += Vec3d.DistanceSquared(Start(edges[(i + shift) % m]).P - middles[k], was[i]);
                            if (sum < least - 1e-12 * (1 + least)) { least = sum; best = shift; }
                        }
                        if (best != 0) rings[k] = Enumerable.Range(0, m).Select(i => edges[(i + best) % m]).ToList();
                    }
                }
                else rings = Paired(rings, middles, heading);
                int sides = rings[0].Count;
                // The outside of the faces between the sections is to the right of the way the outline runs, seen
                // with the loft coming towards the eye (the solid is on the outline's left; for a hole's outline,
                // which runs the other way round, the solid is still on its left).
                double rightIsOut = along[0] ? 1 : -1;

                if (smooth && ring)
                {
                    // Round a ring, one surface for each side of the outline, through every section and on round
                    // through the first again. It is carried from section to section the local way (see
                    // LoftSurface), which looks two sections to either side of each: so the row of sections is
                    // written out with the last two before the first and the first three after the last, and at
                    // the section where the ring closes the surface arrives exactly as it set out.
                    var round = new List<List<(Edge Edge, bool Forward, Curve2d Source)>>();
                    for (int k = -2; k <= count + 2; k++) round.Add(rings[((k % count) + count) % count]);
                    double[] stations = Stations(round);
                    double from = stations[2], to = stations[2 + count];
                    var surfaces = new List<LoftSurface>();
                    for (int i = 0; i < sides; i++)
                        surfaces.Add(new LoftSurface(round.Select(x => x[i].Edge.Curve!).ToList(),
                            round.Select(x => x[i].Forward ? x[i].Edge.T0 : x[i].Edge.T1).ToArray(),
                            round.Select(x => x[i].Forward ? x[i].Edge.T1 : x[i].Edge.T0).ToArray(), stations, 3, local: true));
                    // The edge round the ring at each corner of the outline: it comes back to the corner it left.
                    var rails = new List<Edge>();
                    for (int i = 0; i < sides; i++)
                        rails.Add(new Edge(surfaces[i].LineAlongV(0), from, to, Start(rings[0][i]), Start(rings[0][i])));
                    for (int i = 0; i < sides; i++)
                    {
                        var loop = new Loop(new[]
                        {
                            OnSection(rings[0][i].Edge, rings[0][i].Forward, from, true),
                            Make.Iso(rails[(i + 1) % sides], true, false, 1),
                            OnSection(rings[0][i].Edge, rings[0][i].Forward, to, false),
                            Make.Iso(rails[i], false, false, 0),
                        });
                        faces.Add(Face.Make(surfaces[i], along[0], new[] { loop }));
                    }
                }
                else if (smooth)
                {
                    // One surface for each side of the outline, through all the sections. The sections sit at the
                    // same stations of v on every one of them, so neighbouring surfaces share their edge exactly.
                    double[] stations = Stations(rings);
                    int degree = Math.Min(3, count - 1);
                    var surfaces = new List<LoftSurface>();
                    for (int i = 0; i < sides; i++)
                        surfaces.Add(new LoftSurface(rings.Select(ring => ring[i].Edge.Curve!).ToList(),
                            rings.Select(ring => ring[i].Forward ? ring[i].Edge.T0 : ring[i].Edge.T1).ToArray(),
                            rings.Select(ring => ring[i].Forward ? ring[i].Edge.T1 : ring[i].Edge.T0).ToArray(), stations, degree));
                    // The edge up through the sections at each corner of the outline: the line of the surface that
                    // starts there, at its u = 0 (which is the line at u = 1 of the surface that ends there).
                    var rails = new List<Edge>();
                    for (int i = 0; i < sides; i++)
                        rails.Add(new Edge(surfaces[i].LineAlongV(0), 0, 1, Start(rings[0][i]), Start(rings[^1][i])));
                    for (int i = 0; i < sides; i++)
                    {
                        var s = surfaces[i];
                        var loop = new Loop(new[]
                        {
                            OnSection(rings[0][i].Edge, rings[0][i].Forward, 0, true),
                            Make.Iso(rails[(i + 1) % sides], true, false, 1),
                            OnSection(rings[^1][i].Edge, rings[^1][i].Forward, 1, false),
                            Make.Iso(rails[i], false, false, 0),
                        });
                        faces.Add(Face.Make(s, along[0], new[] { loop }));
                    }
                }
                else
                {
                    // Between each two consecutive sections (round a ring: and between the last and the first), one
                    // face for each side of the outline. The straight edge from each corner to the matching corner
                    // of the next section is shared by the two faces that meet there.
                    for (int k = 0; k + 1 < count || (ring && k < count); k++)
                    {
                        var next = rings[(k + 1) % count];
                        var rails = new List<Edge>();
                        for (int i = 0; i < sides; i++) rails.Add(Make.Line(Start(rings[k][i]), Start(next[i])));
                        for (int i = 0; i < sides; i++)
                            faces.Add(Ruled(rings[k][i].Edge, rings[k][i].Forward, next[i].Edge, next[i].Forward, rails[i], rails[(i + 1) % sides], rightIsOut));
                    }
                }
                firstLoops.Add(rings[0].Select(x => (x.Edge, x.Forward)).ToList());
                lastLoops.Add(rings[^1].Select(x => (x.Edge, x.Forward)).ToList());
            }
            if (!ring)
            {
                // The two ends: the first section faces back against the way the loft runs, the last one along it.
                faces.Add(Make.Planar(new PlaneSurface(matched[0].Plane), !along[0], firstLoops));
                faces.Add(Make.Planar(new PlaneSurface(matched[^1].Plane), along[^1], lastLoops));
            }
            solids.Add(new Solid(faces));
        }
        return solids;
    }

    // ---- outlines that do not have the same sides ----

    /// <summary>
    /// The outlines made to have the same number of sides, side for side. Used where they do not have it as drawn
    /// (a square to a circle, a hexagon to a rectangle), and for outlines of one closed curve each, which have no
    /// corner to be started at.
    ///
    /// Where each outline starts: the first that has corners as drawn; each one after it (and, going back, each one
    /// before it) at the point that lies, from its own middle, the way the start of its neighbour lies from that
    /// one's middle (its nearest corner to that, or on an outline of one closed curve the nearest point of the
    /// curve, where the curve is then begun).
    ///
    /// Which corners go together: the outline with the most corners gives the list. Each other outline's corners
    /// are given places in that list, in order, as near as can be to where the list's own corners lie (each seen
    /// from its outline's middle and against its outline's size). A place in the list that an outline has no corner
    /// for gets a point on the side that passes it, as far along that side as the place lies between the two
    /// places its ends were given: there the side is cut in two.
    /// </summary>
    private static List<List<(Edge Edge, bool Forward, Curve2d Source)>> Paired(List<List<(Edge Edge, bool Forward, Curve2d Source)>> rings, List<Vec3d> middles, List<Vec3d> heading)
    {
        int count = rings.Count;
        rings = rings.ToList();
        // How big each outline is: its length round.
        var lengths = rings.Select(x => x.Select(side => Long(side.Edge, side.Edge.T0, side.Edge.T1)).ToArray()).ToList();
        var round = lengths.Select(x => x.Sum()).ToArray();
        // 1. Starts. Outwards from the first outline that has corners, to those after it and to those before it:
        // one closed curve has no start of its own, and takes it from an outline that has.
        int cornered = Math.Max(0, rings.FindIndex(x => x.Count > 1));
        foreach (int k in Enumerable.Range(cornered + 1, count - cornered - 1).Concat(Enumerable.Range(0, cornered).Reverse()))
        {
            int by = k > cornered ? k - 1 : k + 1;
            var aim = middles[k] + Carry(heading[by], heading[k]).TransformVector(Start(rings[by][0]).P - middles[by]) * (round[k] / round[by]);
            if (rings[k].Count == 1 && rings[k][0].Edge is { Curve: Ellipse3 closedCurve } whole && ReferenceEquals(whole.V0, whole.V1))
            {
                // One closed circle or ellipse: begun at the point nearest the aim.
                double t = closedCurve.ParamOf(aim, whole.T0);
                var at = new Vertex(closedCurve.At(t));
                rings[k] = new() { (new Edge(closedCurve, t, t + (whole.T1 - whole.T0), at, at), rings[k][0].Forward, rings[k][0].Source) };
            }
            else if (rings[k].Count > 1)
            {
                int m = rings[k].Count, best = 0; double least = double.MaxValue;
                for (int i = 0; i < m; i++) { double d = Vec3d.DistanceSquared(Start(rings[k][i]).P, aim); if (d < least) { least = d; best = i; } }
                if (best != 0)
                {
                    rings[k] = Enumerable.Range(0, m).Select(i => rings[k][(i + best) % m]).ToList();
                    lengths[k] = Enumerable.Range(0, m).Select(i => lengths[k][(i + best) % m]).ToArray();
                }
            }
        }
        // 2. The list of places: the corners of the outline that has most, each by how far round its outline it is
        // (0 … 1 from the start) and where it lies from the outline's middle, against the outline's size.
        int lead = Enumerable.Range(0, count).OrderByDescending(k => rings[k].Count).First(), places = rings[lead].Count;
        double[] Fractions(int k) { var f = new double[rings[k].Count]; double run = 0; for (int i = 0; i < f.Length; i++) { f[i] = run / round[k]; run += lengths[k][i]; } return f; }
        // (Seen as from the first outline: turned back as the loft's direction has turned from section to section
        // on the way, one step at a time. Straight from one to the other would not do round a ring, where two
        // sections can face opposite ways.)
        var toFirst = new Mat4d[count];
        toFirst[0] = Mat4d.Identity;
        for (int k = 1; k < count; k++) toFirst[k] = toFirst[k - 1] * Carry(heading[k], heading[k - 1]);
        Vec3d[] Seen(int k) => rings[k].Select(side => toFirst[k].TransformVector(Start(side).P - middles[k]) / round[k]).ToArray();
        var listAt = Fractions(lead); var listSeen = Seen(lead);
        for (int k = 0; k < count; k++)
        {
            if (k == lead) continue;
            int m = rings[k].Count;
            var seen = Seen(k);
            // The outline's corners 0 … m − 1 given places p(0) < p(1) < … (round the list, starting anywhere), so
            // that corners and places lie nearest in all. By trying every place for corner 0 and, for each, the
            // cheapest way to hand out the places after it in order.
            double cheapest = double.MaxValue; int[] given = new int[m];
            for (int first = 0; first < places; first++)
            {
                // cost[i, j]: corners 0 … i placed, corner i at place first + j (round the list).
                var cost = new double[m, places]; var back = new int[m, places];
                for (int i = 0; i < m; i++) for (int j = 0; j < places; j++) cost[i, j] = double.MaxValue;
                cost[0, 0] = Vec3d.DistanceSquared(seen[0], listSeen[first]);
                for (int i = 1; i < m; i++)
                    for (int j = i; j <= places - (m - i); j++)
                    {
                        double least = double.MaxValue; int from = -1;
                        for (int q = i - 1; q < j; q++) if (cost[i - 1, q] < least) { least = cost[i - 1, q]; from = q; }
                        if (from < 0) continue;
                        cost[i, j] = least + Vec3d.DistanceSquared(seen[i], listSeen[(first + j) % places]);
                        back[i, j] = from;
                    }
                int end = -1; double total = double.MaxValue;
                for (int j = m - 1; j < places; j++) if (cost[m - 1, j] < total) { total = cost[m - 1, j]; end = j; }
                if (end < 0 || total >= cheapest - 1e-12 * (1 + cheapest)) continue;
                cheapest = total;
                for (int i = m - 1, j = end; i >= 0; j = back[i, j], i--) given[i] = (first + j) % places;
            }
            // Each side, from the place its start was given to the place its end was given, cut at the places between.
            var sides = new List<(Edge Edge, bool Forward, Curve2d Source)>();
            int startsAt = -1;
            for (int i = 0; i < m; i++)
            {
                int from = given[i], to = given[(i + 1) % m];
                int between = ((to - from) % places + places) % places;
                if (between == 0) between = places;   // (one corner only: its one side goes all the way round the list)
                double Round(double f) => f - Math.Floor(f);
                double span = Round(listAt[to] - listAt[from]);
                if (span <= 0) span = 1;
                var cuts = new List<double>();
                for (int step = 1; step < between; step++) cuts.Add(Round(listAt[(from + step) % places] - listAt[from]) / span);
                var pieces = Cut(rings[k][i], cuts);
                for (int step = 0; step < between; step++)
                {
                    if ((from + step) % places == 0) startsAt = sides.Count;
                    sides.Add(pieces[step]);
                }
            }
            rings[k] = Enumerable.Range(0, sides.Count).Select(i => sides[(i + startsAt) % sides.Count]).ToList();
        }
        return rings;
    }

    /// <summary>The least turn that takes one direction to another: what carries a section's outline over to the next section's plane for comparing.</summary>
    private static Mat4d Carry(Vec3d from, Vec3d to)
    {
        var axis = Vec3d.Cross(from, to);
        double sin = axis.Length, cos = Vec3d.Dot(from, to);
        // (Facing the same way: no turn. Facing opposite ways there is no least turn; none is made.)
        return sin < 1e-12 ? Mat4d.Identity : Mat4d.Rotate(axis / sin, Math.Atan2(sin, cos));
    }

    /// <summary>How long an edge's curve is between two of its parameters.</summary>
    private static double Long(Edge e, double from, double to)
    {
        if (e.Curve is Line3 line) return line.D.Length * Math.Abs(to - from);
        if (e.Curve is Ellipse3 circle && circle.IsCircle(out double radius)) return radius * Math.Abs(to - from);
        const int n = 128;
        double sum = 0;
        for (int i = 0; i <= n; i++) sum += e.Curve!.Deriv(from + (to - from) * i / n).Length * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
        return Math.Abs(to - from) * sum / (3 * n);
    }

    /// <summary>
    /// A side cut into pieces at given fractions of its length (increasing, between 0 and 1), counted the way the
    /// outline runs along it. The pieces in the outline's order, sharing a new corner at each cut.
    /// </summary>
    private static List<(Edge Edge, bool Forward, Curve2d Source)> Cut((Edge Edge, bool Forward, Curve2d Source) side, List<double> fractions)
    {
        var (e, forward, source) = side;
        if (fractions.Count == 0) return new() { side };
        double begin = forward ? e.T0 : e.T1, end = forward ? e.T1 : e.T0, whole = Long(e, e.T0, e.T1);
        // The parameter at each cut: where the length from the side's start reaches the fraction asked for.
        var at = new List<double> { begin };
        foreach (double f in fractions)
        {
            double lo = begin, hi = end;
            for (int it = 0; it < 60; it++)
            {
                double mid = 0.5 * (lo + hi);
                if (Long(e, begin, mid) < f * whole) lo = mid; else hi = mid;
            }
            at.Add(0.5 * (lo + hi));
        }
        at.Add(end);
        var corners = new List<Vertex> { forward ? e.V0 : e.V1 };
        for (int i = 1; i < at.Count - 1; i++) corners.Add(new Vertex(e.At(at[i])));
        corners.Add(forward ? e.V1 : e.V0);
        var pieces = new List<(Edge, bool, Curve2d)>();
        for (int i = 0; i + 1 < at.Count; i++)
            pieces.Add((forward ? new Edge(e.Curve, at[i], at[i + 1], corners[i], corners[i + 1]) : new Edge(e.Curve, at[i + 1], at[i], corners[i + 1], corners[i]), forward, source));
        return pieces;
    }

    /// <summary>The corner a side of the outline starts at, the way the outline runs.</summary>
    internal static Vertex Start((Edge Edge, bool Forward, Curve2d Source) side) => side.Forward ? side.Edge.V0 : side.Edge.V1;

    /// <summary>
    /// Where along v each section sits, from 0 at the first to 1 at the last: in proportion to how far apart the
    /// sections are, measured from each corner of the outline to the matching corner of the next section and
    /// averaged over the corners (for an outline of one closed curve, which has no corners: over four points
    /// spaced evenly round it). Sections far apart get a long stretch of v, close ones a short one, which keeps the
    /// surface from bulging between them.
    /// </summary>
    private static double[] Stations(List<List<(Edge Edge, bool Forward, Curve2d Source)>> rings)
    {
        int count = rings.Count, sides = rings[0].Count;
        // The points measured between, on each section: fraction f of the way along side i.
        var marks = new List<(int Side, double F)>();
        if (sides > 1) for (int i = 0; i < sides; i++) marks.Add((i, 0));
        else foreach (double f in new[] { 0, 0.25, 0.5, 0.75 }) marks.Add((0, f));
        Vec3d At(int k, (int Side, double F) mark)
        {
            var (e, forward, _) = rings[k][mark.Side];
            return e.At(forward ? e.T0 + mark.F * (e.T1 - e.T0) : e.T1 - mark.F * (e.T1 - e.T0));
        }
        var sum = new double[count];
        int used = 0;
        foreach (var mark in marks)
        {
            double total = 0;
            var steps = new double[count];
            for (int k = 1; k < count; k++) total += steps[k] = Vec3d.Distance(At(k, mark), At(k - 1, mark));
            if (!(total > 0)) continue;
            used++;
            for (int k = 1; k < count; k++) sum[k] += steps[k] / total;
        }
        if (used == 0) throw new KernelException("Loft: the sections all lie in one place.");
        var stations = new double[count];
        double run = 0;
        for (int k = 1; k < count; k++) { run += sum[k] / used; stations[k] = run; }
        for (int k = 1; k < count; k++) stations[k] = k == count - 1 ? 1 : stations[k] / run;
        for (int k = 1; k < count; k++)
            if (!(stations[k] > stations[k - 1] + 1e-9)) throw new KernelException("Loft: two sections lie in the same place.");
        return stations;
    }

    /// <summary>
    /// A section's edge as it lies on the loft surface built through it: along the line v = <paramref name="v"/>,
    /// with u running 0 … 1 the way the outline runs, at the edge's own rate (u is the edge's parameter rescaled).
    /// </summary>
    internal static Coedge OnSection(Edge e, bool forward, double v, bool first)
    {
        // (The loop runs along the first section the way the outline does, and back along the last one.)
        bool loopForward = first ? forward : !forward;
        double range = e.T1 - e.T0;
        return forward ? Make.Iso(e, loopForward, true, v, 1 / range, -e.T0 / range) : Make.Iso(e, loopForward, true, v, -1 / range, e.T1 / range);
    }

    /// <summary>
    /// The face of straight lines between a side of one section and the matching side of the next, between the two
    /// straight edges <paramref name="left"/> (at the sides' starts) and <paramref name="right"/> (at their ends).
    /// </summary>
    internal static Face Ruled(Edge a, bool aForward, Edge b, bool bForward, Edge left, Edge right, double rightIsOut)
    {
        // The outward direction near the middle of the face: to the right of the way the outline runs, seen with
        // the loft coming towards the eye.
        double ta = 0.5 * (a.T0 + a.T1);
        var run = a.Curve!.Deriv(ta) * (aForward ? 1 : -1);
        var rise = b.At(0.5 * (b.T0 + b.T1)) - a.At(ta);
        var outward = Vec3d.Cross(run, rise) * rightIsOut;
        double size = Math.Max(Vec3d.Distance(left.V0.P, right.V1.P), Vec3d.Distance(left.V1.P, right.V0.P));
        var outline = new[] { (a, aForward), (right, true), (b, !bForward), (left, false) };

        // Two straight sides in one plane: a flat face.
        if (a.Curve is Line3 && b.Curve is Line3)
        {
            Vec3d p = left.V0.P, x = right.V0.P - p, n = Vec3d.Cross(x, left.V1.P - p);
            if (n.Length < 1e-12 * size * size) n = Vec3d.Cross(x, right.V1.P - p);
            if (n.Length > 1e-12 * size * size)
            {
                n = n.Normalized();
                if (Math.Abs(Vec3d.Dot(left.V1.P - p, n)) <= 1e-10 * size && Math.Abs(Vec3d.Dot(right.V1.P - p, n)) <= 1e-10 * size)
                {
                    if (Vec3d.Dot(n, outward) < 0) n = -n;
                    return Make.Planar(Make.Plane(p, n, x), true, new[] { outline });
                }
            }
        }

        // Two arcs of circles about one axis, starting at the same angle and turning the same way: a cylinder or a
        // cone, with the angle as u (the arcs' own parameter) and v from 0 on the first arc to 1 on the second.
        if (a.Curve is Ellipse3 ca && b.Curve is Ellipse3 cb && ca.IsCircle(out double ra) && cb.IsCircle(out double rb) && aForward == bForward
            && Math.Abs(a.T0 - b.T0) <= 1e-12 && Math.Abs(a.T1 - b.T1) <= 1e-12)
        {
            Vec3d axis = Vec3d.Cross(ca.A, ca.B).Normalized(), c = cb.O - ca.O;
            bool sameTurn = Vec3d.Distance(ca.A / ra, cb.A / rb) <= 1e-10 && Vec3d.Distance(ca.B / ra, cb.B / rb) <= 1e-10;
            bool onAxis = (c - axis * Vec3d.Dot(c, axis)).Length <= 1e-10 * size && c.Length > 1e-9 * size;
            if (sameTurn && onAxis)
            {
                Surface round = Math.Abs(ra - rb) <= 1e-10 * size
                    ? new CylinderSurface(ca.O, ca.A, ca.B, c)
                    : new ConeSurface(ca.O, ca.A / ra, ca.B / ra, c, ra, rb - ra);
                double uStart = aForward ? a.T0 : a.T1, uEnd = aForward ? a.T1 : a.T0;
                var loop = new Loop(new[]
                {
                    Make.Iso(a, aForward, true, 0), Make.Iso(right, true, false, uEnd), Make.Iso(b, !bForward, true, 1), Make.Iso(left, false, false, uStart),
                });
                bool sense = Vec3d.Dot(round.Normal(ta, 0.5), outward) > 0;
                return Face.Make(round, sense, new[] { loop });
            }
        }

        // Anything else: the surface of straight lines from each point of the one side to the point the same
        // fraction of the way along the other.
        var s = new LoftSurface(new[] { a.Curve!, b.Curve! }, new[] { aForward ? a.T0 : a.T1, bForward ? b.T0 : b.T1 }, new[] { aForward ? a.T1 : a.T0, bForward ? b.T1 : b.T0 }, new double[] { 0, 1 }, 1);
        var ring = new Loop(new[]
        {
            OnSection(a, aForward, 0, true), Make.Iso(right, true, false, 1), OnSection(b, bForward, 1, false), Make.Iso(left, false, false, 0),
        });
        return Face.Make(s, Vec3d.Dot(s.Normal(0.5, 0.5), outward) > 0, new[] { ring });
    }
}
