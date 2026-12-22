using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// The corner where three chamfers of one kind meet (all three edges outside ones, or all three inside ones).
//
// Each chamfer leaves a side line on each of its edge's two faces. On each of the corner's three faces two such
// lines cross, those of the two chamfers that touch the face: three crossing points, one on each face.
//
// The corner has one of two forms, and Foot says which.
//
// The flat facet through the three crossing points. Each chamfer ends on it, in the line (or curve) in which its own
// surface meets the facet's plane, from the crossing point on its one face to the one on its other; two chamfers
// touch each other only in the crossing point they share. Between three flat faces that stand square to one
// another this is the three-sided facet the exact tools make (Blend, "cornerAt").
//
// Or two of the chamfers end square, each on its own cross-section, and are joined by a four-sided patch across the
// end of the third. That is the join BrepKernel.OverFeet makes with Rolling.Bridge, the third edge done first and
// the other two after it as one run; nothing of it is in this file but the choice.
//
// Both are what OpenCascade makes, and Foot's rule for which is OpenCascade's own, measured on its bodies.
//
// With a curved face at the corner the exact tools have no form for the facet, and the chamfers cannot simply be
// made one after another and the facet cut afterwards: the second chamfer would have to cross the first in a curve
// that ends exactly on the third edge, in the very corner the first one left there, and two cones do not combine
// through such a point.
//
// So the facet comes first. The three crossing points are worked out from the body as it is (each from two side
// lines, which are measured as the chamfers themselves measure them), and the corner is cut off by the plane
// through them (or, at an inside corner, filled up to it). That plane lies well outside the three points: it
// crosses each edge about twice the chamfer's size from the corner. Each edge now ends on a flat face, where every
// way of chamfering knows how to end: the chamfer runs out through the facet, and takes that corner of it off
// along the line from one crossing point to the next. What is left of the facet when all three are made is the
// three-sided face between the three points.
internal static class CornerFacet
{
    /// <summary>
    /// Whether the corner is not to have a flat facet but two of its chamfers joined by a patch across the third
    /// (Rolling.Bridge), and across which: that edge, the "foot" (it is done first, the other two after it as one
    /// run, see BrepKernel.OverFeet). Null for the flat facet.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each edge's chamfer has two side lines, and each of them is crossed by the side line of one of the other two
    /// chamfers: at two places along the edge, one for each of its faces.
    /// </para>
    /// <para>
    /// Which edge. The first of the three, in the order the body lists its edges, that is crossed by neither of
    /// the other two "from behind": take the other two, a and b, and the face they share; each of them must be
    /// crossed on its other face (by this edge's chamfer) no nearer the corner than on the shared face (by each
    /// other's). Then a and b can each end square, on the cross-section where this edge's side line comes in, and
    /// the patch runs from the one cross-section to the other across this edge's end. Between flat faces that is
    /// the edge across from the face with the widest angle. Where two edges would do (two faces equally wide),
    /// it is the first in the body's order and no other: a body and its mirror image get different corners.
    /// </para>
    /// <para>
    /// Patch or facet. The patch has four corners: the two points where this edge's side lines cross a's and b's,
    /// and the other ends of a's and b's cross-sections there, both on the face a and b share. Its fourth side
    /// joins those last two. Where a and b are crossed at the same place on both their faces the two are one
    /// point, the fourth side has no length, and the patch is the flat facet. The patch is made where the fourth
    /// side is at least three tenths of the longer of the patch's two diagonals (<see cref="Share"/>); under
    /// that, the flat facet through the three crossing points.
    /// </para>
    /// <para>
    /// All of this is read off OpenCascade's bodies, not its documentation, which says nothing of it (v117). A
    /// wedge between flat faces whose top face angle is swept changes from facet to patch between 110.555 and
    /// 110.556 degrees, and on the sharp side between 69.379 and 69.378; at both the ratio passes 0.3 in the
    /// fifth decimal place, whatever the chamfer's size. With curved faces the change was bracketed on a post
    /// with a flat at three chamfer sizes and on a bore through a block's side, on both sides of square: 0.3
    /// lies inside every bracket. With this rule those bodies, on both sides of each change, have OpenCascade's
    /// form at every corner and its volume to a ten-thousandth of a cubic millimetre; so have a cone with a flat
    /// and a block with a round pocket, at several places each. (One exception, which is not in the rule but in
    /// the order of work: BrepKernel.Thirds.) The order of the body's edges is the order OpenCascade is given
    /// them in; the order they are picked in makes no difference to it (tried).
    /// </para>
    /// </remarks>
    public static Edge? Foot(BrepShape body, Vertex corner, IReadOnlyList<Edge> edges, double size) => Feet(body, corner, edges, size).FirstOrDefault();

    /// <summary>
    /// The edges across which two of the corner's chamfers could be joined by a patch: first the one
    /// <see cref="Foot"/> names, then any other that would also do (there is at most one: where the first cannot
    /// be built in its turn, see BrepKernel.Thirds). Empty where the corner gets the flat facet.
    /// </summary>
    /// <param name="wide">Whether the side lines' crossings are looked for far out (<see cref="WideCrossing"/>): only by <see cref="BrepKernel"/>'s last way with such corners, so that what was made before stays as it was.</param>
    public static List<Edge> Feet(BrepShape body, Vertex corner, IReadOnlyList<Edge> edges, double size, bool wide = false)
    {
        var feet = new List<Edge>();
        if (Reaches(body, corner, edges, size, wide) is not { } reach) return feet;
        var (far, at, points, uses) = reach;
        double scale = Math.Max(1, Bounds.Of(body).Diagonal);
        bool first = true;
        // Whether two chamfers joined across edge f would make a patch (its fourth side long enough), or the flat
        // facet; null where a cross-section's end is not found.
        bool? Patched(int f)
        {
            int a = (f + 1) % 3, b = (f + 2) % 3;
            // The patch's four corners: where this edge's side lines cross the other two's (one on each of its
            // faces), and the other end of each of those two chamfers' cross-sections there, both on the face
            // the two share.
            var shared = uses[a].First(u => uses[b].Any(o => ReferenceEquals(u.F, o.F))).F;
            if (Side(shared.Surface, edges[a], uses[a].First(u => ReferenceEquals(u.F, shared)).C, at[a, f], null, corner, size, scale) is not { } endA) return null;
            if (Side(shared.Surface, edges[b], uses[b].First(u => ReferenceEquals(u.F, shared)).C, at[b, f], null, corner, size, scale) is not { } endB) return null;
            double side = Vec3d.Distance(endA, endB), across = Math.Max(Vec3d.Distance(endA, points[b, f]), Vec3d.Distance(endB, points[a, f]));
            return side >= Share * across;
        }
        for (int f = 0; f < 3; f++)
        {
            int a = (f + 1) % 3, b = (f + 2) % 3;
            // (Each of the other two crossed by this one's side line no nearer the corner than by each other's.)
            if (Math.Min(far[a, f] - far[a, b], far[b, f] - far[b, a]) < -1e-6 * size) continue;
            if (Patched(f) is not { } patch) return feet;
            // (The first edge that will do decides: not good enough for a patch, and the corner has its facet,
            // whatever another edge would have made of it.)
            if (first && !patch) return feet;
            first = false;
            if (patch) feet.Add(edges[f]);
        }
        // No edge will do: each is crossed from behind by one of the others. (With a curved face only: between
        // flat faces the edge across from the widest face always will. It takes three reaches that are nearly
        // alike, each a little short of the next: a bore that comes up through a tilted top next to the block's
        // side.) OpenCascade then takes the first edge all the same and asks the same question of it (read in its
        // source, v120). On every such corner found, 3 with a chamfer of 0.8 and 3 with one of 2, the answer was
        // the facet, as it must be while the reaches are that alike: the fourth side is then short. Asked here in
        // the same way, so that the two agree where it is not.
        if (first && Patched(0) == true) feet.Add(edges[0]);
        return feet;
    }

    /// <summary>
    /// For a corner between three flat faces that is to have the patch: the piece of the corner that comes away
    /// (or, at an inside corner, is filled in) before any of its three edges is chamfered. Null where it cannot
    /// be made.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With a and b the two edges whose chamfers end square and f the one they are joined across: the piece has
    /// the corner itself; the points pa, pb on a and b where their chamfers end, and pf on f; the ends A, B of
    /// those two cross-sections on the face a and b share, and their other ends Qa, Qb, which are where f's side
    /// lines cross a's and b's. Its faces: a part of each of the corner's three faces; the two cross-sections
    /// (pa, A, Qa) and (pb, B, Qb), each square to its edge; a flat wall (pf, Qa, Qb) across f; and the patch
    /// (A, Qa, Qb, B), which is flat if the four lie in a plane and otherwise the surface of straight lines from
    /// each point of A-Qa to the matching point of B-Qb. That is OpenCascade's patch between flat faces: it fills
    /// the four straight sides.
    /// </para>
    /// <para>
    /// With the piece gone each of the three edges ends on a flat wall, and its chamfer, made by the exact tools
    /// like any other, takes that wall away exactly: a's chamfer has the cross-section (pa, A, Qa), f's meets its
    /// wall in the line Qa-Qb. What is left of the piece on the body is the patch alone. Nothing here waits for
    /// another corner, which is the point: done by rolling two chamfers across the foot of the third
    /// (BrepKernel.OverFeet), corners can wait for one another in a ring.
    /// </para>
    /// </remarks>
    public static (Solid Piece, Surface Patch, List<Surface> Walls)? Patch(BrepShape body, Vertex corner, IReadOnlyList<Edge> edges, Edge foot, double size)
    {
        if (Reaches(body, corner, edges, size) is not { } reach) return null;
        var (_, at, points, uses) = reach;
        if (edges.Any(e => e.Curve is not Line3) || uses.Any(u => u.Any(x => x.F.Surface is not PlaneSurface))) return null;
        int f = -1;
        for (int i = 0; i < 3; i++) if (ReferenceEquals(edges[i], foot)) f = i;
        if (f < 0) return null;
        int a = (f + 1) % 3, b = (f + 2) % 3;
        double scale = Math.Max(1, Bounds.Of(body).Diagonal), least = 1e-6 * size;
        Vec3d Away(int i) => (ReferenceEquals(edges[i].V0, corner) ? edges[i].Curve!.Deriv(edges[i].T0) : -edges[i].Curve!.Deriv(edges[i].T1)).Normalized();
        Face Shared(int i, int j) => uses[i].First(u => uses[j].Any(o => ReferenceEquals(u.F, o.F))).F;
        var top = Shared(a, b);
        if (Side(top.Surface, edges[a], uses[a].First(u => ReferenceEquals(u.F, top)).C, at[a, f], null, corner, size, scale) is not { } endA) return null;
        if (Side(top.Surface, edges[b], uses[b].First(u => ReferenceEquals(u.F, top)).C, at[b, f], null, corner, size, scale) is not { } endB) return null;
        Vec3d pa = edges[a].Curve!.At(at[a, f]), pb = edges[b].Curve!.At(at[b, f]), pf = edges[f].Curve!.At(at[f, a]), qa = points[a, f], qb = points[b, f];
        var all = new[] { corner.P, pa, pb, pf, endA, endB, qa, qb };
        for (int i = 0; i < all.Length; i++)
            for (int j = i + 1; j < all.Length; j++)
                if (Vec3d.Distance(all[i], all[j]) < least) return null;

        Vertex V = new(corner.P), Pa = new(pa), Pb = new(pb), Pf = new(pf), A = new(endA), B = new(endB), Qa = new(qa), Qb = new(qb);
        var made = new Dictionary<(Vertex, Vertex), Edge>();
        (Edge, bool) E(Vertex from, Vertex to)
        {
            if (made.TryGetValue((from, to), out var e)) return (e, true);
            if (made.TryGetValue((to, from), out e)) return (e, false);
            return (made[(from, to)] = Make.Line(from, to), true);
        }
        // (The patch's four sides first, each the way the patch's surface runs.)
        Edge low = E(A, Qa).Item1, high = E(B, Qb).Item1, left = E(A, B).Item1, right = E(Qa, Qb).Item1;
        // A flat face through its corners in order, its outward side the one the given direction points to.
        Face? Flat(Vec3d outward, params Vertex[] round)
        {
            var n = Vec3d.Cross(round[1].P - round[0].P, round[2].P - round[0].P);
            if (!(n.Length > 1e-9 * size * size)) return null;
            n = n.Normalized();
            if (Vec3d.Dot(n, outward) < 0) n = -n;
            if (round.Any(v => Math.Abs(Vec3d.Dot(n, v.P - round[0].P)) > 1e-9 * scale)) return null;
            return Make.Planar(Make.Plane(round[0].P, n, round[1].P - round[0].P), true, new[] { Enumerable.Range(0, round.Length).Select(i => E(round[i], round[(i + 1) % round.Length])) });
        }
        // Each of the corner's faces: the piece lies on the side of it that the third edge leaves on.
        var faces = new List<Face?>
        {
            Flat(-Away(f), V, Pa, A, B, Pb),
            Flat(-Away(b), V, Pf, Qa, Pa),
            Flat(-Away(a), V, Pb, Qb, Pf),
        };
        var crossA = Flat(Away(a), Pa, A, Qa);
        var crossB = Flat(Away(b), Pb, Qb, B);
        var wall = Flat(pf - corner.P, Pf, Qb, Qa);
        faces.Add(crossA); faces.Add(crossB); faces.Add(wall);
        if (faces.Any(x => x == null)) return null;

        // The patch: flat if its four corners lie in a plane (to OpenCascade's own measure, a ten-millionth).
        var centre = (endA + endB + qa + qb) * 0.25;
        var across = Vec3d.Cross(qa - endA, qb - endA);
        Face patch;
        if (across.Length > 1e-9 * size * size && Math.Abs(Vec3d.Dot(across.Normalized(), endB - endA)) < 1e-7)
        {
            if (Flat(centre - corner.P, A, Qa, Qb, B) is not { } level) return null;
            patch = level;
        }
        else
        {
            // S(u, v) = (1 - v) (A + u (Qa - A)) + v (B + u (Qb - B)).
            var surface = new LoftSurface(new Curve3[] { low.Curve!, high.Curve! }, new[] { 0.0, 0.0 }, new[] { 1.0, 1.0 }, new[] { 0.0, 1.0 }, 1);
            var natural = Vec3d.Cross((qa - endA) + (qb - endB), (endB - endA) + (qb - qa));
            patch = Make.Rect(surface, Vec3d.Dot(natural, centre - corner.P) > 0, 0, 1, 0, 1, low, right, high, left);
        }
        faces.Add(patch);
        return (new Solid(faces.Select(x => x!).ToArray()), patch.Surface, new List<Surface> { crossA!.Surface, crossB!.Surface, wall!.Surface });
    }

    /// <summary>
    /// How short the patch's fourth side may be, as a share of the longer of its two diagonals, before the corner
    /// gets the flat facet instead. Measured on OpenCascade's bodies, see <see cref="Foot"/>; since v120 also
    /// read in OpenCascade's source, which has this number and this comparison (the rule only was taken, no code).
    /// </summary>
    private const double Share = 0.3;

    /// <summary>
    /// For a corner's three edges, by pairs ([i, j]: edge i, on the face it shares with edge j): how far from the
    /// corner edge i is crossed there by edge j's side line, at which place along it, and the crossing point
    /// itself; with each edge's two faces. Null where two side lines do not cross.
    /// </summary>
    internal static (double[,] Far, double[,] At, Vec3d[,] Points, List<List<(Face F, Coedge C)>> Uses)? Reaches(BrepShape body, Vertex corner, IReadOnlyList<Edge> edges, double size, bool wide = false)
    {
        double scale = Math.Max(1, Bounds.Of(body).Diagonal);
        var uses = edges.Select(e => Rolling.Between(body, e)).ToList();
        if (edges.Count != 3 || uses.Any(u => u.Count != 2)) return null;
        var far = new double[3, 3];
        var at = new double[3, 3];
        var points = new Vec3d[3, 3];
        for (int i = 0; i < 3; i++)
            for (int j = i + 1; j < 3; j++)
            {
                var shared = uses[i].Where(a => uses[j].Any(b => ReferenceEquals(a.F, b.F))).ToList();
                if (shared.Count != 1) return null;
                var face = shared[0].F;
                var other = uses[j].First(b => ReferenceEquals(b.F, face)).C;
                if ((wide ? WideCrossing(face, edges[i], shared[0].C, edges[j], other, corner, size, scale) : Crossing(face, edges[i], shared[0].C, null, edges[j], other, null, corner, size, scale)) is not { } point) return null;
                far[i, j] = Vec3d.Distance(edges[i].Curve!.At(point.T1), corner.P);
                far[j, i] = Vec3d.Distance(edges[j].Curve!.At(point.T2), corner.P);
                at[i, j] = point.T1; at[j, i] = point.T2;
                points[i, j] = points[j, i] = point.P;
            }
        return (far, at, points, uses);
    }

    /// <summary>
    /// The block that cuts a corner back to its facet (or fills it up to it): what lies on the corner's side of the
    /// facet's plane, as far round as the corner reaches, with the plane (unit normal towards the corner, and its
    /// distance). Null where the corner has no such facet: the side lines do not cross near it, or an edge is
    /// shorter than the facet reaches along it.
    /// </summary>
    /// <remarks>
    /// How far round: to where the plane crosses each of the three edges, and a quarter more. The block must not
    /// reach far: beside an edge that bends away from the plane (the rim of a hole, seen from the body's side) the
    /// plane comes back into skin that no chamfer takes. Whether it did is seen on the finished body
    /// (BrepKernel.Facetted): nothing of the block may be left on it but the three-sided facet.
    /// An edge that bends away so much that the plane never crosses it, or only a long way off, has no block:
    /// the edge would have to leave the block through its side, and neither way of chamfering ends an edge
    /// there (tried: the exact tools find the face beside the edge too narrow where the block has cut into it).
    /// </remarks>
    /// <param name="edges">The corner's three edges.</param>
    public static (BrepShape Block, Vec3d N, double D)? Block(BrepKernel k, BrepShape body, Vertex corner, IReadOnlyList<Edge> edges, double size)
    {
        double scale = Math.Max(1, Bounds.Of(body).Diagonal);
        var uses = edges.Select(e => Rolling.Between(body, e)).ToList();
        if (edges.Count != 3 || uses.Any(u => u.Count != 2)) return null;

        // An edge that will be rolled, and whose curve does not go on by its own formula past the end the block
        // gives it (a conic cut out of a cone, kept as a weighted spline): the rolled chamfer carries such an edge
        // on past its end by its slope and bend there, not along the curve it was cut back from, and the two are
        // a few hundred-thousandths of a millimetre apart where the chamfer's side comes to the facet. Its side
        // line is measured here the same way, from the end the facet's plane gives it; that end depends on the
        // plane, so the plane is worked out a few times over.
        var carried = edges.Select(e => e.Curve is BSpline3 spline && Rolling.Straightened(spline, 100 * size) == null).ToArray();
        var ends = new double?[3];
        Vec3d n = default, foot = default;
        var points = new List<Vec3d>();
        double d = 0, high = 0, wide = 0;
        for (int pass = 0; pass < (carried.Any(c => c) ? 4 : 1); pass++)
        {
            // The crossing point on each face: of the side lines of the two edges that lie on it.
            points.Clear();
            for (int i = 0; i < 3; i++)
                for (int j = i + 1; j < 3; j++)
                {
                    var shared = uses[i].Where(a => uses[j].Any(b => ReferenceEquals(a.F, b.F))).ToList();
                    if (shared.Count != 1) return null;
                    var face = shared[0].F;
                    if (Crossing(face, edges[i], shared[0].C, ends[i], edges[j], uses[j].First(b => ReferenceEquals(b.F, face)).C, ends[j], corner, size, scale) is not { } point) return null;
                    points.Add(point.P);
                }

            // The plane through the three, its normal towards the corner.
            n = Vec3d.Cross(points[1] - points[0], points[2] - points[0]);
            if (!(n.Length > 1e-6 * size * size)) return null;
            n = n.Normalized();
            high = Vec3d.Dot(n, corner.P - points[0]);
            if (high < 0) { n = -n; high = -high; }
            if (!(high > 1e-3 * size)) return null;
            d = Vec3d.Dot(n, points[0]);

            // How far round. The plane has to cross each edge, no farther off than four times the chamfer, and short
            // of the edge's far end by a tenth of the chamfer at least (the edge has to have something left to be
            // chamfered along).
            foot = corner.P - n * high;
            wide = points.Max(Round);
            for (int i = 0; i < 3; i++)
            {
                var e = edges[i];
                bool atStart = ReferenceEquals(e.V0, corner);
                double from = atStart ? e.T0 : e.T1, to = atStart ? e.T1 : e.T0;
                double Off(double t) => Vec3d.Dot(n, e.Curve!.At(t)) - d;
                double a = from, b = from;
                for (int step = 1; step <= 256 && Off(b) > 0; step++) { a = b; b = from + (to - from) * step / 256; }
                if (Off(b) > 0) return null;
                for (int it = 0; it < 80; it++) { double m = 0.5 * (a + b); if (Off(m) > 0) a = m; else b = m; }
                var cut = e.Curve!.At(b);
                if (Round(cut) > 4 * size || Vec3d.Distance(cut, e.Curve.At(to)) < 0.1 * size) return null;
                wide = Math.Max(wide, Round(cut));
                if (carried[i]) ends[i] = b;
            }
        }
        double Round(Vec3d p) { var off = p - foot; return (off - n * Vec3d.Dot(off, n)).Length; }
        wide = 1.25 * wide + 0.25 * size;

        // From the plane up past the corner, and that far round.
        Vec3d x = (points[1] - points[0]).Normalized(), y = Vec3d.Cross(n, x);
        return ((BrepShape)k.Box(new Frame3d(foot - x * wide - y * wide, x, y), 2 * wide, 2 * wide, high + size), n, d);
    }

    /// <summary>
    /// Where the side lines of two edges' chamfers cross on the face the two edges share, near the corner they
    /// meet at. Null where they do not cross between the corner and the edges' far ends.
    /// </summary>
    /// <param name="end1">Where the first edge will end, if it is one that is carried on from there by slope and bend (see <see cref="Side"/>).</param>
    /// <param name="from1">Where along the first edge to start looking (with <paramref name="from2"/> for the second): by default a chamfer's size from the corner along each.</param>
    private static (Vec3d P, double T1, double T2)? Crossing(Face face, Edge e1, Coedge on1, double? end1, Edge e2, Coedge on2, double? end2, Vertex corner, double size, double scale, double? from1 = null, double? from2 = null)
    {
        var s = face.Surface;
        double Start(Edge e) => ReferenceEquals(e.V0, corner) ? e.T0 + size / Math.Max(e.Curve!.Deriv(e.T0).Length, 1e-12) : e.T1 - size / Math.Max(e.Curve!.Deriv(e.T1).Length, 1e-12);
        double t1 = Math.Clamp(from1 ?? Start(e1), e1.T0, e1.T1), t2 = Math.Clamp(from2 ?? Start(e2), e2.T0, e2.T1);
        double h1 = 1e-6 * (e1.T1 - e1.T0), h2 = 1e-6 * (e2.T1 - e2.T0);
        for (int it = 0; it < 60; it++)
        {
            if (Side(s, e1, on1, t1, end1, corner, size, scale) is not { } p1 || Side(s, e2, on2, t2, end2, corner, size, scale) is not { } p2) return null;
            var apart = p1 - p2;
            if (apart.Length <= 1e-12 * scale) return ((p1 + p2) * 0.5, t1, t2);
            // (The ten-thousand-millionth the two may be apart at the end is from the slopes being measured, not worked out.)
            if (it > 8 && apart.Length <= 1e-10 * scale) return ((p1 + p2) * 0.5, t1, t2);
            // How each side line's point moves with its place along its edge; then the step that would bring the
            // two together if both went on straight.
            if (Side(s, e1, on1, t1 + h1, end1, corner, size, scale) is not { } a1 || Side(s, e1, on1, t1 - h1, end1, corner, size, scale) is not { } b1) return null;
            if (Side(s, e2, on2, t2 + h2, end2, corner, size, scale) is not { } a2 || Side(s, e2, on2, t2 - h2, end2, corner, size, scale) is not { } b2) return null;
            Vec3d d1 = (a1 - b1) / (2 * h1), d2 = (a2 - b2) / (2 * h2);
            double m11 = Vec3d.Dot(d1, d1), m12 = -Vec3d.Dot(d1, d2), m22 = Vec3d.Dot(d2, d2), r1 = -Vec3d.Dot(apart, d1), r2 = Vec3d.Dot(apart, d2), det = m11 * m22 - m12 * m12;
            if (!(Math.Abs(det) > 1e-12 * m11 * m22)) return null;
            t1 += (r1 * m22 - r2 * m12) / det; t2 += (m11 * r2 - m12 * r1) / det;
            if (t1 < e1.T0 || t1 > e1.T1 || t2 < e2.T0 || t2 > e2.T1) return null;
        }
        return null;
    }

    /// <summary>
    /// Where the side lines of two edges' chamfers cross on the face the two edges share, looked for further out
    /// than <see cref="Crossing"/> looks: where they cross at a shallow angle a long way from the corner (one edge
    /// leaving the corner close along the other), the search from a chamfer's size out does not come to it. Each
    /// side line is followed out over the half of its edge next to the corner, the two places where they come
    /// closest are taken, and the search starts from there. Null where they still do not cross.
    /// </summary>
    internal static (Vec3d P, double T1, double T2)? WideCrossing(Face face, Edge e1, Coedge on1, Edge e2, Coedge on2, Vertex corner, double size, double scale)
    {
        if (Crossing(face, e1, on1, null, e2, on2, null, corner, size, scale) is { } near) return near;
        const int n = 160;
        List<(double T, Vec3d P)> Line(Edge e, Coedge on)
        {
            var line = new List<(double, Vec3d)>();
            double from = ReferenceEquals(e.V0, corner) ? e.T0 : e.T1, middle = 0.5 * (e.T0 + e.T1);
            for (int i = 1; i <= n; i++)
            {
                double t = from + (middle - from) * i / n;
                if (Side(face.Surface, e, on, t, null, corner, size, scale) is { } p) line.Add((t, p));
            }
            return line;
        }
        var one = Line(e1, on1);
        var two = Line(e2, on2);
        if (one.Count < 2 || two.Count < 2) return null;
        // (The two pieces of the side lines that come closest: segment against segment.)
        double best = double.MaxValue, s1 = 0, s2 = 0;
        for (int i = 0; i + 1 < one.Count; i++)
            for (int j = 0; j + 1 < two.Count; j++)
            {
                var (x, y) = Closest(one[i].P, one[i + 1].P, two[j].P, two[j + 1].P);
                double d = Vec3d.Distance(one[i].P + (one[i + 1].P - one[i].P) * x, two[j].P + (two[j + 1].P - two[j].P) * y);
                if (d < best) { best = d; s1 = one[i].T + (one[i + 1].T - one[i].T) * x; s2 = two[j].T + (two[j + 1].T - two[j].T) * y; }
            }
        return Crossing(face, e1, on1, null, e2, on2, null, corner, size, scale, s1, s2);
    }

    /// <summary>The places (each from 0 to 1) along segments p0-p1 and q0-q1 where they come closest.</summary>
    private static (double S, double T) Closest(Vec3d p0, Vec3d p1, Vec3d q0, Vec3d q1)
    {
        Vec3d d1 = p1 - p0, d2 = q1 - q0, r = p0 - q0;
        double a = Vec3d.Dot(d1, d1), e = Vec3d.Dot(d2, d2), f = Vec3d.Dot(d2, r);
        if (a <= 1e-30 && e <= 1e-30) return (0, 0);
        double s, t;
        if (a <= 1e-30) { s = 0; t = Math.Clamp(f / e, 0, 1); }
        else
        {
            double c = Vec3d.Dot(d1, r);
            if (e <= 1e-30) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
            else
            {
                double b = Vec3d.Dot(d1, d2), denom = a * e - b * b;
                s = denom > 1e-30 ? Math.Clamp((b * f - c * e) / denom, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
                else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0, 1); }
            }
        }
        return (s, t);
    }

    /// <summary>
    /// The four corners of the patch that joins the chamfers of edges a and b across the end of the third edge f's
    /// chamfer (see <see cref="Patch"/>): Qa and Qb, where f's side lines cross a's and b's on the faces f shares
    /// with each; A and B, the other ends of a's and b's cross-sections there, on the face a and b share. With
    /// where along a and b those cross-sections are. The crossings are looked for far out (<see cref="WideCrossing"/>).
    /// Null where any is not found.
    /// </summary>
    internal static (Vec3d A, Vec3d Qa, Vec3d Qb, Vec3d B, double Ta, double Tb)? PatchCorners(BrepShape body, Vertex corner, Edge f, Edge a, Edge b, double size)
    {
        double scale = Math.Max(1, Bounds.Of(body).Diagonal);
        List<(Face F, Coedge C)> uf = Rolling.Between(body, f), ua = Rolling.Between(body, a), ub = Rolling.Between(body, b);
        if (uf.Count != 2 || ua.Count != 2 || ub.Count != 2) return null;
        (Face F, Coedge C1, Coedge C2)? Shared(List<(Face F, Coedge C)> one, List<(Face F, Coedge C)> two)
        {
            var both = one.Where(x => two.Any(y => ReferenceEquals(x.F, y.F))).ToList();
            return both.Count == 1 ? (both[0].F, both[0].C, two.First(y => ReferenceEquals(y.F, both[0].F)).C) : null;
        }
        if (Shared(uf, ua) is not { } fa || Shared(uf, ub) is not { } fb || Shared(ua, ub) is not { } ab) return null;
        if (WideCrossing(fa.F, f, fa.C1, a, fa.C2, corner, size, scale) is not { } qa) return null;
        if (WideCrossing(fb.F, f, fb.C1, b, fb.C2, corner, size, scale) is not { } qb) return null;
        if (Side(ab.F.Surface, a, ab.C1, qa.T2, null, corner, size, scale) is not { } endA) return null;
        if (Side(ab.F.Surface, b, ab.C2, qb.T2, null, corner, size, scale) is not { } endB) return null;
        return (endA, qa.P, qb.P, endB, qa.T2, qb.T2);
    }

    /// <summary>
    /// The two long sides of the patch whose corners <see cref="PatchCorners"/> gives, each from the a side (x = 0) to
    /// the b side (x = 1): on the face a and b share, from A to B, straight in that face's own measure; and on the
    /// third edge f's chamfer, from Qa to Qb, straight in the chamfer's own measure (along f, and across from the
    /// one side line to the other). The patch is the surface of straight lines between the two, from each point of
    /// the one to the point a like part of the way along the other, each part taken in its own face's measure, as
    /// Rolling.Bridge carries its cut across (the author's rule for the patch, v158). (OpenCascade joins them by a
    /// like part of their lengths: where the sides go evenly in their measures, as at 100.4, 101.4 and 166.4 of the
    /// list, the same patch; at 70.4, on a ball, up to 0.016 mm apart inside it, the sides the same.)
    /// Past x = 0 and x = 1 each goes on straight, by its slope there. On a ball, "its own measure" is the ball's
    /// longitude and latitude round the axis it was built with, changing in step (the author's ruling, 21 Dec 2026:
    /// the rule of cylinders, cones and rings; a great circle, ruled the day before, was not what was asked).
    /// </summary>
    internal static (Func<double, Vec3d> OnShared, Func<double, Vec3d> OnThird)? PatchSides(BrepShape body, Vertex corner, Edge f, Edge a, Edge b, double size)
    {
        double scale = Math.Max(1, Bounds.Of(body).Diagonal);
        List<(Face F, Coedge C)> uf = Rolling.Between(body, f), ua = Rolling.Between(body, a), ub = Rolling.Between(body, b);
        if (uf.Count != 2 || ua.Count != 2 || ub.Count != 2) return null;
        var shared = ua.FirstOrDefault(x => ub.Any(y => ReferenceEquals(x.F, y.F)));
        var fa = uf.FirstOrDefault(x => ua.Any(y => ReferenceEquals(x.F, y.F)));
        var fb = uf.FirstOrDefault(x => ub.Any(y => ReferenceEquals(x.F, y.F)));
        if (shared.F == null || fa.F == null || fb.F == null) return null;
        if (WideCrossing(fa.F, f, fa.C, a, ua.First(x => ReferenceEquals(x.F, fa.F)).C, corner, size, scale) is not { } qa) return null;
        if (WideCrossing(fb.F, f, fb.C, b, ub.First(x => ReferenceEquals(x.F, fb.F)).C, corner, size, scale) is not { } qb) return null;
        if (Side(shared.F.Surface, a, shared.C, qa.T2, null, corner, size, scale) is not { } pA) return null;
        if (Side(shared.F.Surface, b, ub.First(x => ReferenceEquals(x.F, shared.F)).C, qb.T2, null, corner, size, scale) is not { } pB) return null;
        var s = shared.F.Surface;
        var none = new Vec2d(double.NaN, double.NaN);
        var uvA = s.Inverse(pA, none);
        var uvB = s.Inverse(pB, uvA);
        if (s.UPeriod > 0) uvB = new Vec2d(uvB.X - s.UPeriod * Math.Round((uvB.X - uvA.X) / s.UPeriod), uvB.Y);
        if (s.VPeriod > 0) uvB = new Vec2d(uvB.X, uvB.Y - s.VPeriod * Math.Round((uvB.Y - uvA.Y) / s.VPeriod));
        if (Vec3d.Distance(s.At(uvA.X, uvA.Y), pA) > 1e-7 * scale || Vec3d.Distance(s.At(uvB.X, uvB.Y), pB) > 1e-7 * scale) return null;
        Vec3d Shared(double x) => s.At(uvA.X + x * (uvB.X - uvA.X), uvA.Y + x * (uvB.Y - uvA.Y));
        double tA = qa.T1, tB = qb.T1;
        Vec3d? Third(double x)
        {
            double t = tA + x * (tB - tA);
            if (Side(fa.F.Surface, f, fa.C, t, null, corner, size, scale) is not { } up || Side(fb.F.Surface, f, fb.C, t, null, corner, size, scale) is not { } down) return null;
            return up * (1 - x) + down * x;
        }
        if (Third(0) is not { } t0 || Third(1) is not { } t1 || Vec3d.Distance(t0, qa.P) > 1e-7 * scale || Vec3d.Distance(t1, qb.P) > 1e-7 * scale) return null;
        // (Past its ends each goes on by its own measure: the slab the patch is part of reaches a little past the
        // two cross-sections, and a side carried on straight there would bend at a stroke at the patch's corners,
        // which is where the third chamfer's end comes to. Only where the third edge's faces give out (it may end
        // before the second's crossing is passed by that much) does its side go on straight.)
        for (int k = 0; k <= 8; k++) if (Third(k / 8.0) == null) return null;
        Vec3d Carried(double x)
        {
            if (Third(x) is { } p) return p;
            const double h = 1e-4;
            double end = x < 0 ? 0 : 1, back = x < 0 ? h : 1 - h;
            Vec3d at = Third(end)!.Value, slope = (at - Third(back)!.Value) / (end - back);
            return at + slope * (x - end);
        }
        return (Shared, Carried);
    }

    /// <summary>
    /// The point of a chamfer's side line on a face at a place along the chamfer's edge: the point of the face in
    /// the plane square to the edge there that is the chamfer's size from the edge's point. Measured as the rolled
    /// chamfer measures it (Rolling.Put), which along an arc or a straight edge is also where the exact tools'
    /// cross-section ends.
    /// </summary>
    /// <param name="end">
    /// If given: where the edge will end on the facet's plane. Between there and the corner the edge's point and
    /// direction are not the curve's own but the curve carried on from that end by its slope and bend there, as
    /// the rolled chamfer carries on an edge whose curve has no formula past its end (Rolling.On).
    /// </param>
    private static Vec3d? Side(Surface s, Edge e, Coedge on, double t, double? end, Vertex corner, double size, double scale)
    {
        Vec3d p = e.Curve!.At(t), run = e.Curve.Deriv(t).Normalized();
        var uv = on.Pcurve.At(t);
        if (end is { } last && (ReferenceEquals(e.V0, corner) ? t < last : t > last))
        {
            double step = t - last;
            Vec3d d1 = e.Curve.Deriv(last), d2 = e.Curve.Deriv2(last);
            p = e.Curve.At(last) + d1 * step + d2 * (0.5 * step * step);
            run = (d1 + d2 * step).Normalized();
            uv = on.Pcurve.At(last);
        }
        var into = Vec3d.Cross(s.Normal(uv.X, uv.Y).Normalized(), on.Forward ? run : -run).Normalized();
        var x = p + into * size;
        for (int it = 0; it < 60; it++)
        {
            uv = Nearest(s, x, uv, scale);
            Vec3d q = s.At(uv.X, uv.Y), n = s.Normal(uv.X, uv.Y).Normalized(), reach = q - p;
            double far = reach.Length, offPlane = Vec3d.Dot(reach, run), offSize = far - size;
            if (Math.Max(Math.Abs(offPlane), Math.Abs(offSize)) <= 1e-13 * (scale + size)) return q;
            var e1 = run - n * Vec3d.Dot(run, n);
            if (!(e1.Length > 1e-6) || !(far > 0)) return null;
            e1 = e1.Normalized();
            Vec3d e2 = Vec3d.Cross(n, e1), away = reach / far;
            double a11 = Vec3d.Dot(run, e1), a12 = Vec3d.Dot(run, e2), a21 = Vec3d.Dot(away, e1), a22 = Vec3d.Dot(away, e2), det = a11 * a22 - a12 * a21;
            if (Math.Abs(det) < 1e-9) return null;
            x = q + e1 * ((-offPlane * a22 + offSize * a12) / det) + e2 * ((offPlane * a21 - offSize * a11) / det);
        }
        return null;
    }

    /// <summary>The (u, v) of the point of a surface nearest to c (a surface's own answer, then the foot of the perpendicular on the tangent plane there, as often as needed: see Rolling.Nearest).</summary>
    private static Vec2d Nearest(Surface surface, Vec3d c, Vec2d near, double scale)
    {
        var uv = surface.Inverse(c, near);
        for (int again = 0; again < 40; again++)
        {
            Vec3d foot = surface.At(uv.X, uv.Y), n = surface.Normal(uv.X, uv.Y).Normalized(), on = c - n * Vec3d.Dot(c - foot, n);
            if (Vec3d.Distance(on, foot) <= 1e-10 * scale) break;
            uv = surface.Inverse(on, uv);
        }
        return uv;
    }
}
