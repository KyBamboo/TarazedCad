using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// Fillets and chamfers (start of stage 3), with one distance or two, on the two kinds of edge most designs have: a straight edge between two
// flat faces, and a circle or an arc of one between two faces turned about its axis, each a flat face square to the
// axis, a cylinder or a cone (the rim of a hole, a boss or a post; the mouth and the foot of a countersink; either
// end of a taper; the rounded corner of a plate), and on runs of these that go smoothly into each other (the whole
// top outline of a plate with rounded corners, the mouth of a slot).
//
// How. Rounding an outside (convex) edge takes away a sliver of the body: what lies between the two faces and the
// round surface that replaces the corner. Rounding an inside (concave) edge adds the same shape on the other side.
// That sliver is made as a body of its own (the "tool"): its cross-section is the corner with the arc (or, for a
// chamfer, the straight cut) across it, swept along a straight edge or turned about the axis of a round one. Then
// the tool is cut from the body or joined to it with the ordinary boolean (Booleans.cs), which already knows
// faces lying on each other and surfaces that only touch; here every contact is of that kind: the tool's flat sides
// lie on the body's faces, and its round side touches them along its own two edges.
//
// At the ends of a straight edge the tool has to stop where the body's other faces are. There are three cases.
// No other chosen edge at that corner: the tool is cut back by the planes of the other faces there (and made longer
// first where they lean over the edge). One other chosen edge at that corner: the two rounds run into each other,
// and where two rounds of one radius cross is a flat plane, the mitre plane half way between the two edges through
// the corner; each tool is run past the corner and cut by it, so the two end on each other exactly. All three edges
// of a square corner chosen (the corner of a block, or of a pocket): the corner becomes part of a ball, as it does
// when a ball is rolled along the edges; the three edge tools stop one radius short of the corner and a fourth
// tool, the corner cube less the ball, deals with the rest. For chamfers the corner tool is the cube cut by the
// plane through three of its corners, which leaves the small three-sided facet a chamfered block has there.
// So no two tools ever share any volume; they only lie against each other.
// (Two rounds are run into each other like this only where the third edge at the corner is of their own kind, an
// outside edge between two outside edges. Where it is of the other kind, as at the sharp corners of a pocket's mouth
// or round the foot of a block standing on another, a round does not stop in a line across the corner but turns it:
// that is the rolling ball's work, see Rolling.cs, and the kernel sends such edges there before anything reaches
// this file. A chamfer there is still mitred here.)
//
// A smooth run. Where an edge carries on as another without a bend, the faces beside it running smoothly into the
// faces beside the other (a plate's straight side into its rounded corner), a round along the one has at that
// corner the very cross-section of a round along the other. Both tools end square there, on each other, and the two
// round faces (a cylinder and a piece of a ring) run smoothly into each other along the arc they share. An edge
// that carries on like this takes the next one with it, and that one the next: picking one edge rounds the run.
//
// Whether it fits is checked three ways, and refused if not. Each face beside an edge must be whole as far as the
// cut reaches along it (no step, hole or far side of the face in the way). No two tools may lie on the same piece
// of a face (edges either side of a thin wall). And the volume must come out exactly: the tools cut from the body
// take away their whole volume, the tools joined to it add theirs.
//
// A face that stops short (v88, for a tool that takes away; a round edge had the first half of this since v70).
// Where the face is whole along some of the edge and stops short of the cut along the rest, the cut is still made.
// If something of the body is joined on there, beyond the face's plane (a lower block against the side of a taller
// one, its top nearer the edge than the cut is deep; the rounded corner under a sharp overhanging one), that part
// is carried on into the tool, so the cut ends on it and leaves no slit beside it (HeldBack). If the face just
// ends, at an outside edge with nothing beyond (a hole near the edge; the top of a wall that thins to nothing where
// a round wall comes out to touch a flat one), the tool reaches out past that edge into empty space, takes nothing
// there, and the cut ends on the body's own face beyond the edge. Such a tool is counted by what it has in common
// with the body, which has to be one piece (a bite out of something across a gap is refused). A face too narrow
// all the way along is refused as before.
//
// An edge that ends where a round wall touches a flat one (a cusp: the faces at the corner do not cross, one runs
// along the edge). The tool ends square at the corner where the body goes on beyond it, and runs on a little past
// the corner into empty space where it does not. See Straight.
//
// A round along any other edge (an ellipse where a slanted face cuts a cylinder, the rim of a ball cut flat or of
// a lofted body, the saddle where a hole crosses a round bar, a straight edge between a flat face and a curved
// one) is not made here but by rolling a ball along it: see Rolling.cs. So is the round along an arc of a circle
// that ends at a sharp corner (the round rim of a boss with a flat on it): it is the same piece of a ring as
// here, but it has to run out through the face at the corner, or cross the round of the next edge there, and
// that is Rolling's work. (The kernel sends such arcs there before anything reaches this file; the chamfer along
// one is made here, by a tool that runs on past the corner.)
//
// A chamfer with two distances. The cross-section's straight cut leaves the edge's first face at the one distance
// and its second at the other; everything else is the same tool. Which face is the first: for a picked edge, the one
// that comes first among the body's faces (OpenCascade's rule, so that a body handed over is chamfered the same way
// round); along a smooth run, the face that stands where the first face of the edge before it stood. Two such
// chamfers at a corner are mitred as before where each is the other's mirror image in the mitre plane (the same
// distance on the face they share, and the same on their other faces). Where they are not, there is no mitre plane:
// the two are simply two flat cuts through each other, and each tool is run on past the corner to take what is there
// (see Past). Three at a square corner leave a three-sided facet through the three points where the chamfers' lines
// cross on the corner's faces, pair by pair; the corner's tool is the block that holds those points, cut by the
// facet's plane, and the edges' tools run right up to the corner through it. (Tools that share what they take are
// counted by what each has in common with the body as it is by then, not by their own volume.)
//
// Corners of more than three faces (the point of a pyramid). One picked edge that ends there: where the faces are
// flat its tool is cut back by the planes of all the others, as at any corner; where one is curved the tool runs on
// past the corner (Past), which is right at a corner whose edges are all outside ones, or all inside ones, however
// many faces meet there: the body is then on the inner side of every face (or the empty space is), so a tool that
// has got clear of any one of them takes nothing more. Two picked edges there: both tools run past the corner and
// through each other, so the two rounds (or chamfers) cross, each cut off by the other. (OpenCascade often puts a
// small curved patch of its own between two such rounds instead, so its body differs a little; the tests hold this
// against the same rounds rolled, see Rolling.cs, which shares no code with the tools here.)
//
// Not covered yet, and refused with a KernelException (the combined kernel then lets OpenCascade do it): a round
// along arcs of different radius running into each other, an outside edge and an inside edge at one corner (there
// one round has to bend round the other; the kernel does what it can of that itself, see BrepKernel.InTwoGoes and,
// for chamfers, OutsideFirst), three edges at a corner that is not square, more than two edges at a
// corner of more than three faces (they need a patch of their own between them), two rounds at a corner of three
// flat faces that stand at different angles, and two chamfers that are not each other's mirror image at a corner
// where an edge of the other kind comes in.
internal static class Blend
{
    internal static KernelException NotYet(string why) => new("The Tarazed kernel cannot round or chamfer here yet: " + why + ".");

    /// <param name="round">True for a fillet of radius <paramref name="size"/>, false for a chamfer of that distance along both faces.</param>
    /// <param name="size2">
    /// For a chamfer with two distances: the distance along the second face of each edge, <paramref name="size"/>
    /// being the distance along the first. The first face of a picked edge is the one that comes first among the
    /// body's faces (OpenCascade's rule, and the mesh kernel's), unless <paramref name="firstOn"/> names it.
    /// </param>
    /// <param name="firstOn">For a chamfer with two distances: for an edge, the surface of the face its first distance is measured on (asked only for the edges picked).</param>
    /// <param name="anyWall">
    /// Whether a straight edge may end on a round cone, a ball or a ring that goes on behind the corner, as it may on
    /// a round post (see <see cref="Ended"/>). Asked for by the kernel where a chamfer's other edges at such a
    /// corner are done afterwards (BrepKernel.OverFeet).
    /// </param>
    /// <param name="mayTake">
    /// Whether an edge that was not picked may be taken along by one that carries on as it (any may, when not given).
    /// Where it may not, the round stops at the end of its own edge with a flat end square to it. Asked for by the
    /// kernel where the edge beyond was made by rounds done just before (BrepKernel.InsideFirst).
    /// </param>
    public static BrepShape Run(BrepKernel k, BrepShape shape, IReadOnlyList<int> edges, double size, bool round, double? size2 = null, Func<Edge, Surface?>? firstOn = null, bool anyWall = false, Func<Edge, bool>? mayTake = null)
    {
        if (!(size > 0) || size2 is <= 0) throw new KernelException(round ? "The fillet radius must be positive." : "The chamfer distance must be positive.");
        double other = round ? size : size2 ?? size;
        // (Two distances that are the same are one distance.)
        bool uneven = Math.Abs(other - size) > 1e-12 * size;
        var all = shape.Edges();
        var chosen = new List<Edge>();
        foreach (int i in edges)
        {
            if (i < 0 || i >= all.Count) throw new KernelException($"Edge {i} does not exist (the shape has {all.Count} edges).");
            if (!chosen.Contains(all[i])) chosen.Add(all[i]);
        }
        if (chosen.Count == 0) return shape;

        // Which faces each edge lies between, and which faces and edges meet at each corner.
        var uses = new Dictionary<Edge, List<(Face F, Coedge C)>>(ReferenceEqualityComparer.Instance);
        var facesAt = new Dictionary<Vertex, List<Face>>(ReferenceEqualityComparer.Instance);
        var edgesAt = new Dictionary<Vertex, List<Edge>>(ReferenceEqualityComparer.Instance);
        foreach (var f in shape.Faces)
            foreach (var c in f.Loops.SelectMany(l => l.Coedges))
            {
                if (!uses.TryGetValue(c.Edge, out var list)) uses[c.Edge] = list = new();
                list.Add((f, c));
                foreach (var v in new[] { c.Edge.V0, c.Edge.V1 })
                {
                    if (!facesAt.TryGetValue(v, out var fs)) facesAt[v] = fs = new();
                    if (!fs.Contains(f)) fs.Add(f);
                    if (c.Edge.IsDegenerate) continue;
                    if (!edgesAt.TryGetValue(v, out var es)) edgesAt[v] = es = new();
                    if (!es.Contains(c.Edge)) es.Add(c.Edge);
                }
            }

        // An edge that carries on smoothly as another (the straight side of a plate into its rounded corner, round
        // the outline of a slot) takes that one with it, and so on along the chain: a round that stopped part way
        // along a smooth run would end in a step. (OpenCascade's fillet does the same.)
        //
        // A chamfer with two distances has a first side and a second. For a picked edge the first side is its face
        // that comes first among the body's faces; an edge taken along by another has its sides from that one (the
        // face that stands where the other's first face stood), so that the chamfer does not change hands part way
        // along a run. Where two picked edges of one run disagree, the one picked first decides.
        var firstFace = new Dictionary<Edge, Face>(ReferenceEqualityComparer.Instance);
        int picked = chosen.Count;
        for (int p = 0; p < picked; p++)
        {
            if (firstFace.ContainsKey(chosen[p])) continue;
            if (uses.TryGetValue(chosen[p], out var own) && own.Count == 2)
                firstFace[chosen[p]] = firstOn?.Invoke(chosen[p]) is { } named && ReferenceEquals(own[1].F.Surface, named) && !ReferenceEquals(own[0].F.Surface, named) ? own[1].F : own[0].F;
            var front = new Stack<Edge>();
            front.Push(chosen[p]);
            while (front.Count > 0)
            {
                var edge = front.Pop();
                foreach (var v in new[] { edge.V0, edge.V1 })
                    foreach (var next in edgesAt.TryGetValue(v, out var around) ? around : new List<Edge>())
                    {
                        if (firstFace.ContainsKey(next) || !CarriesOn(edge, next, v, uses)) continue;
                        if (!chosen.Contains(next))
                        {
                            if (mayTake != null && !mayTake(next)) continue;
                            chosen.Add(next);
                        }
                        if (firstFace.TryGetValue(edge, out var lead0)) firstFace[next] = Standing(edge, lead0, next, v, uses);
                        front.Push(next);
                    }
            }
        }
        // How far the cut reaches along each of an edge's two faces (a chamfer's; a round's follows from its radius
        // and the angle between the faces, and is worked out where the tool is made).
        (double On1, double On2) Cut(Edge e, List<(Face F, Coedge C)> between) =>
            !uneven || !firstFace.TryGetValue(e, out var f1) || ReferenceEquals(f1, between[0].F) ? (size, other) : (other, size);

        // Outside and inside edges meeting at one corner (the mouth of a pocket and its upright edges; the foot of a
        // boss and its upright edges). Where two of the one kind meet one of the other, the one goes first: its
        // round turns the corner the two had between them into a smooth bend (an arc where the new round face meets
        // the face the two share), and the two then go round it as one smooth run. So the work is done in two
        // goes, all the edges of the one kind and then, on the body that leaves, the edges of the other kind,
        // found again by where they lie (the first go has shortened them). Not worked out here: one of each kind
        // at a corner (the kernel has ways of its own for that: BrepKernel.InTwoGoes and InsideFirst for rounds,
        // OutsideFirst for chamfers), and corners that ask for different orders.
        bool? first = null;
        var isOutside = new Dictionary<Edge, bool>(ReferenceEqualityComparer.Instance);
        foreach (var e in chosen)
            if (!e.IsDegenerate && uses.TryGetValue(e, out var beside) && beside.Count == 2 && !ReferenceEquals(beside[0].F, beside[1].F))
                try { isOutside[e] = Corner(e, beside).Convex; } catch (KernelException) { }
        foreach (var (v, es) in edgesAt)
        {
            var here = es.Where(e => chosen.Contains(e) && isOutside.ContainsKey(e)).ToList();
            int outer = here.Count(e => isOutside[e]), inner = here.Count - outer;
            if (outer == 0 || inner == 0) continue;
            if (outer == inner) throw NotYet("one outside edge and one inside edge meet at a corner");
            bool fewer = outer < inner;
            if (first is { } already && already != fewer) throw NotYet("outside and inside edges meet at corners that ask for different orders");
            first = fewer;
        }
        if (first is { } lead)
        {
            var lead1 = chosen.Where(e => isOutside.TryGetValue(e, out bool o) && o == lead).ToList();
            var later = chosen.Where(e => !lead1.Contains(e)).ToList();
            // Chamfers leave no smooth bend to go round. At such a corner the chamfer of the one edge and those of
            // the two others are joined by a flat facet through the corner itself, square to the middle direction
            // of the corner's three faces (see Facets). That is worked out where the three faces are flat and
            // stand square to one another, every edge of the corner is chosen and the chamfer has one size.
            var facets = new List<(BrepShape Solid, bool Add)>();
            if (!round)
            {
                if (uneven) throw NotYet("an outside edge and an inside edge meet at a corner");
                foreach (var (v, es) in edgesAt)
                {
                    var here = es.Where(e => chosen.Contains(e) && isOutside.ContainsKey(e)).ToList();
                    int outer = here.Count(e => isOutside[e]);
                    if (outer == 0 || outer == here.Count) continue;
                    if (es.Count != 3 || here.Count != 3 || facesAt[v].Count != 3 || !facesAt[v].All(f => f.Surface is PlaneSurface) || !es.All(e => e.Curve is Line3))
                        throw NotYet("an outside edge and an inside edge meet at a corner");
                    Vec3d Away(Edge e) => (ReferenceEquals(e.V0, v) ? e.V1.P - e.V0.P : e.V0.P - e.V1.P).Normalized();
                    var odd = here.Single(e => isOutside[e] == lead);
                    var like = here.Where(e => !ReferenceEquals(e, odd)).ToList();
                    Vec3d a = Away(like[0]), b = Away(like[1]), c = Away(odd);
                    if (Math.Abs(Vec3d.Dot(a, b)) > 1e-9 || Math.Abs(Vec3d.Dot(a, c)) > 1e-9 || Math.Abs(Vec3d.Dot(b, c)) > 1e-9)
                        throw NotYet("an outside edge and an inside edge meet at a corner");
                    // (Each of the two like edges has to be longer than the facet reaches along it.)
                    if (here.Any(e => Vec3d.Distance(e.V0.P, e.V1.P) <= 2 * size * (1 + 1e-9))) throw DoesNotFit(round, "an edge is no longer than what the corners at its ends take up");
                    facets.Add((Facet(k, v.P, a, b, c, size), lead));
                }
            }
            var half = Run(k, shape, lead1.Select(e => all.IndexOf(e)).ToList(), size, round, anyWall: anyWall);
            foreach (var (solid, add) in facets) half = k.CombineUnchecked(add ? BooleanOp.Union : BooleanOp.Subtract, half, solid);
            var pieces = new List<int>();
            var now = half.Edges();
            double near = 1e-7 * (size + Bounds.Of(shape).Size.Length);
            for (int i = 0; i < now.Count; i++)
            {
                var x = now[i];
                if (x.IsDegenerate) continue;
                // A piece of one of the edges still to do: its ends and its middle lie on that edge, within its ends.
                bool Along(Edge e) => e.Curve!.GetType() == x.Curve!.GetType() && new[] { x.T0, 0.5 * (x.T0 + x.T1), x.T1 }.All(t =>
                {
                    var point = x.At(t);
                    double on = e.Curve.ParamOf(point, 0.5 * (e.T0 + e.T1)), slack = 1e-9 * (1 + Math.Abs(e.T1 - e.T0));
                    return on > e.T0 - slack && on < e.T1 + slack && Vec3d.Distance(e.Curve.At(on), point) <= near;
                });
                if (later.Any(Along)) pieces.Add(i);
            }
            if (pieces.Count == 0) throw NotYet("the edges left to do could not be found again after the first ones were done");
            return Run(k, half, pieces, size, round, anyWall: anyWall);
        }

        // Corners where chosen edges meet. One carrying on as the other: both tools simply end there, on each other.
        // Two that bend: their rounds meet in a mitre, the plane half way between the two edges. All three: the
        // corner itself is shaped (part of a ball, or a chamfer's three-sided facet). The last two are worked out
        // here only for the plain case, three flat faces, the edges all outside ones or all inside.
        var cornerAt = new List<Vertex>();
        var mitreAt = new Dictionary<Vertex, List<Edge>>(ReferenceEqualityComparer.Instance);
        var joinAt = new Dictionary<Vertex, List<Edge>>(ReferenceEqualityComparer.Instance);
        var ends = new Ends { FacesAt = facesAt, AnyWall = anyWall };
        // A corner of three faces or more where every edge is of the given kind (all outside or all inside): the
        // body there is all on the inner side of every one of its faces (or, inside, the empty space is).
        ends.Plain = (v, convex) => edgesAt.TryGetValue(v, out var round3) && round3.Count >= 3 && facesAt[v].Count == round3.Count && round3.All(x =>
        {
            if (!uses.TryGetValue(x, out var u) || u.Count != 2 || ReferenceEquals(u[0].F, u[1].F) || ReferenceEquals(x.V0, x.V1)) return false;
            try { return Corner(x, u, ReferenceEquals(x.V0, v) ? x.T0 : x.T1).Convex == convex; } catch (KernelException) { return false; }
        });
        foreach (var (v, es) in edgesAt)
        {
            var here = es.Where(chosen.Contains).ToList();
            if (here.Count < 2) continue;
            if (here.Count == 2 && CarriesOn(here[0], here[1], v, uses)) { joinAt[v] = here; continue; }
            // Two edges at a corner with a curved face (the round rim of a boss and the edge of the flat on it), every
            // edge there an outside one or every one an inside one: their tools run past the corner and through each
            // other (see Past).
            // The same for two edges at a corner of more faces than three, whatever the faces (the point of a pyramid).
            if (here.Count == 2 && (facesAt[v].Count > 3 || !facesAt[v].All(f => f.Surface is PlaneSurface)) && isOutside.TryGetValue(here[0], out bool kind) && ends.Plain(v, kind)) { ends.LooseAt.Add(v); continue; }
            // Three or more at such a corner would need a patch of their own between them (at a corner of three
            // faces that is the ball or the facet below; with more faces there is in general no ball that touches
            // them all).
            if (here.Count > 2 && facesAt[v].Count > 3) throw NotYet("more than two of the edges meet at a corner of more than three faces");
            if (es.Count != 3 || facesAt[v].Count != 3 || !facesAt[v].All(f => f.Surface is PlaneSurface)
                || !here.All(e => e.Curve is Line3 && uses.TryGetValue(e, out var u) && u.Count == 2 && !ReferenceEquals(u[0].F, u[1].F)))
                throw NotYet("the edges meet at a corner that is not simply three flat faces");
            var corners = here.Select(e => Corner(e, uses[e])).ToList();
            if (corners.Any(c => c.Convex != corners[0].Convex)) throw NotYet("an outside edge and an inside edge meet at a corner");
            if (here.Count == 3)
            {
                var normals = facesAt[v].Select(f => f.Outward(0, 0).Normalized()).ToList();
                bool square = Math.Abs(Vec3d.Dot(normals[0], normals[1])) < 1e-9 && Math.Abs(Vec3d.Dot(normals[1], normals[2])) < 1e-9 && Math.Abs(Vec3d.Dot(normals[0], normals[2])) < 1e-9;
                if (!square) throw NotYet("three edges meet in a corner that is not square");
                cornerAt.Add(v);
                if (uneven) ends.Through.Add(v);
            }
            else
            {
                // The mitre plane is half way between the two rounds only when both edges have the same angle
                // between their faces; otherwise the rounds meet along a curve that does not end at the corner.
                bool sameAngle = Math.Abs(Vec3d.Dot(corners[0].Into1, corners[0].Into2) - Vec3d.Dot(corners[1].Into1, corners[1].Into2)) <= 1e-9;
                // Two chamfers likewise only when each is the other's mirror image in that plane: the same distance
                // on the face the two edges share, and the same on their other faces. Two chamfers that are not
                // (two distances, turned differently on the two edges; or different angles) are simply two flat cuts
                // through each other: each tool runs on past the corner and takes what is there (see Past), which
                // is right where the corner is an outside one all round, or an inside one all round.
                var shared = uses[here[0]].Select(x => x.F).First(f => uses[here[1]].Any(x => ReferenceEquals(x.F, f)));
                (double Shared, double Other) On(Edge e) { var c = Cut(e, uses[e]); return ReferenceEquals(uses[e][0].F, shared) ? c : (c.On2, c.On1); }
                bool mirrored = Math.Abs(On(here[0]).Shared - On(here[1]).Shared) <= 1e-12 * size && Math.Abs(On(here[0]).Other - On(here[1]).Other) <= 1e-12 * size;
                if (!round && !(sameAngle && mirrored))
                {
                    if (!ends.Plain(v, corners[0].Convex)) throw NotYet("two chamfers that are not each other's mirror image meet at a corner with an edge of the other kind");
                    ends.LooseAt.Add(v);
                    continue;
                }
                // Two rounds with different angles between their faces. Both have the one radius and both touch
                // the face they share, so their axes lie in one plane and cross: the rounds still meet in a flat
                // curve, but in a plane through the crossing of the axes, not the one half way between them at the
                // corner, and one round ends against its far face before the other does. The round that ends first
                // leaves the other to run on to that face. That is what two tools running past the corner and
                // through each other give (as for the chamfers above), where the corner is an outside one all
                // round or an inside one all round.
                if (!sameAngle)
                {
                    if (!ends.Plain(v, corners[0].Convex)) throw NotYet("two edges meet at a corner with different angles between their faces, with an edge of the other kind");
                    ends.LooseAt.Add(v);
                    continue;
                }
                mitreAt[v] = here;
            }
        }

        var tools = new List<(BrepShape Tool, bool Remove, bool Loose)>();
        // What each tool lies on, face by face, to see that no two of them want the same piece of a face.
        var claims = new List<Claim>();
        foreach (var v in cornerAt)
        {
            // Along each of the three edges from the corner: for an outside corner these span the body there, for an
            // inside corner the empty space. The cube of one radius (or one chamfer distance) between them holds
            // everything the corner and the ends of the three edges lose (or, inside, gain).
            var into = edgesAt[v].Select(e => ((ReferenceEquals(e.V0, v) ? e.V1.P : e.V0.P) - v.P).Normalized()).ToList();
            if (Vec3d.Dot(Vec3d.Cross(into[0], into[1]), into[2]) < 0) (into[0], into[1]) = (into[1], into[0]);
            bool outside = Corner(edgesAt[v][0], uses[edgesAt[v][0]]).Convex;
            bool through = ends.Through.Contains(v);
            // How far along each of the three edges the corner's tool reaches. The cube of one radius or distance;
            // for a chamfer with two distances, a block: on each face the two chamfers beside it each leave a line,
            // and the two lines cross at a point that is one chamfer's reach along the one edge and the other's
            // along the other. The block holds all three of those points.
            var sides = new[] { size, size, size };
            var crossings = new List<Vec3d>();
            if (through)
            {
                sides = new double[3];
                // (The edge that runs out of the corner along a direction, and how far its chamfer reaches along a face.)
                Edge Along(Vec3d d) => edgesAt[v].First(e => Vec3d.Dot(((ReferenceEquals(e.V0, v) ? e.V1.P : e.V0.P) - v.P).Normalized(), d) > 0.999999);
                double Reach(Edge e, Face f) { var c = Cut(e, uses[e]); return ReferenceEquals(uses[e][0].F, f) ? c.On1 : c.On2; }
                foreach (var f in facesAt[v])
                {
                    var normal = f.Outward(0, 0).Normalized();
                    var lying = Enumerable.Range(0, 3).Where(i => Math.Abs(Vec3d.Dot(into[i], normal)) < 1e-6).ToList();
                    if (lying.Count != 2) throw NotYet("the corner's faces are not as expected");
                    // Along the one edge by the other edge's chamfer, and the other way about.
                    double a = Reach(Along(into[lying[1]]), f), b = Reach(Along(into[lying[0]]), f);
                    crossings.Add(v.P + into[lying[0]] * a + into[lying[1]] * b);
                    sides[lying[0]] = Math.Max(sides[lying[0]], a); sides[lying[1]] = Math.Max(sides[lying[1]], b);
                }
            }
            var frame = new Frame3d(v.P, into[0], into[1]);
            Shape Cube() => k.Box(frame, sides[0], sides[1], sides[2]);
            var diagonal = into[0] + into[1] + into[2];
            Shape? tool;
            if (round)
                // Less the ball that touches all three faces. The cube and its ball are made with their corner at
                // the origin and their sides along the axes, always from the same round numbers, and the finished
                // tool is then moved to the corner; they are not put together in place. In a body from a sketch
                // the three edges are a million millionth of a turn off square to each other, which a cube cannot
                // be: a ball placed by the edges stands that much through one of the cube's faces, where it should
                // only touch, and cuts it in a circle a few millionths of a millimetre across round the very
                // corner its own edges end in. And a ball has a top and a seam of its own, which the cube's faces
                // pass through exactly only when the two stand the same way.
                tool = k.Transform(k.Boolean(BooleanOp.Subtract, k.Box(Frame3d.XY, size, size, size), new[] { k.Sphere(new Vec3d(size, size, size), size) }), frame.ToMatrix());
            else if (through)
            {
                // The facet between the three chamfers passes through those three points. What is on the corner's
                // side of it goes, with what the three chamfers themselves take there (their tools run right up to
                // the corner, through this one).
                var facet = Vec3d.Cross(crossings[1] - crossings[0], crossings[2] - crossings[0]);
                if (!(facet.Length > 1e-12 * size * size)) throw NotYet("the corner could not be shaped");
                if (Vec3d.Dot(facet, v.P - crossings[0]) > 0) facet = -facet;
                tool = k.Split(Cube(), new Plane3d(crossings[0], facet.Normalized())).Negative;
            }
            else
                // Three chamfers leave a three-sided facet between them: it passes through the three corners of the
                // cube next to its far corner. What is on the near side of it goes.
                tool = k.Split(Cube(), new Plane3d(v.P + into[0] * (2 * size), diagonal.Normalized())).Negative;
            tools.Add(((BrepShape)(tool ?? throw NotYet("the corner could not be shaped")), outside, through));
            // Each of the three faces has to be whole over the square the cube stands on.
            foreach (var f in facesAt[v])
            {
                var normal = f.Outward(0, 0).Normalized();
                var inFace = Enumerable.Range(0, 3).Where(i => Math.Abs(Vec3d.Dot(into[i], normal)) < 1e-6).ToList();
                if (inFace.Count != 2) throw NotYet("the corner's faces are not as expected");
                var square = inFace.SelectMany(i => new[] { (v.P, into[i]), (v.P + into[i] * sides[i], -into[i]) }).ToList();
                if (Reaches(f, null, square, null, sides.Max(), 1e-7 * size)) throw DoesNotFit(round, "a face at the corner is not whole where the corner is shaped");
                claims.Add(new Claim(f, square, default, 0, 0, false, !through, outside));
            }
        }
        foreach (var e in chosen)
        {
            if (e.IsDegenerate || !uses.TryGetValue(e, out var between) || between.Count != 2 || ReferenceEquals(between[0].F, between[1].F)) throw NotYet("an edge does not lie between two faces");
            tools.Add(e.Curve switch
            {
                Line3 when between.All(x => x.F.Surface is PlaneSurface) => Straight(k, shape, e, between, size, round, Cut(e, between), facesAt, cornerAt, mitreAt, joinAt, ends, claims),
                Ellipse3 => Rim(k, shape, e, between, size, round, Cut(e, between), joinAt, ends, claims),
                _ => throw NotYet("only straight edges between flat faces and circles between flat faces, cylinders and cones on one axis are covered"),
            });
        }

        // Two edges too close together on one face (either side of a thin wall, a boss close to the body's edge)
        // would have their tools lie over each other there; neither round would come out as meant.
        double fine = 1e-7 * (size + Bounds.Of(shape).Size.Length);
        for (int i = 0; i < claims.Count; i++)
            for (int j = i + 1; j < claims.Count; j++)
                if (Overlap(claims[i], claims[j], fine)) throw DoesNotFit(round, "two of the edges are too close together on a face for it");

        // Corners first, so that the edge tools find their ends lying on what those left. The steps in between are
        // not checked one by one (checking a body costs several times what combining it does); the last result is,
        // and exactly: no two tools share any volume, so together they take away and add just their own.
        var result = shape;
        double before = MassProps.Compute(shape).Volume, want = before, moved = 0;
        foreach (var (tool, remove, loose) in tools)
        {
            double piece = MassProps.Compute(tool).Volume;
            moved += piece;
            // A tool that runs past the end of its edge takes away only what it has in common with the body as it
            // is by then (and adds only the rest of itself).
            if (loose)
            {
                double common = 0;
                try { common = MassProps.Compute(k.CombineUnchecked(BooleanOp.Intersect, result, tool)).Volume; } catch (KernelException) { }
                piece = remove ? common : piece - common;
            }
            want += remove ? -piece : piece;
            result = k.CombineUnchecked(remove ? BooleanOp.Subtract : BooleanOp.Union, result, tool);
        }
        if (BrepKernel.Problem(result) is { } problem) throw new KernelException($"The {k.Name}'s result did not come out right ({problem})");
        if (Math.Abs(MassProps.Compute(result).Volume - want) > 1e-8 * (before + moved)) throw DoesNotFit(round, "it is too large for the faces beside the edge");
        return result;
    }

    /// <summary>
    /// Whether an edge is of a kind made here exactly: straight between two flat faces, or a circle between two
    /// faces that are each flat, a cylinder or a cone. (Any other closed curved edge is for <see cref="Rolling"/>.)
    /// </summary>
    internal static bool Covers(Edge e, List<(Face F, Coedge C)> between) => e.Curve switch
    {
        Line3 => between.All(x => x.F.Surface is PlaneSurface),
        Ellipse3 c => c.IsCircle(out _) && between.All(x => x.F.Surface is PlaneSurface or CylinderSurface or ConeSurface),
        _ => false,
    };

    /// <summary>What Straight and Rim need to know about the ends of edges that is worked out once for all of them.</summary>
    private sealed class Ends
    {
        /// <summary>Corners where two chosen edges meet with a curved face and their tools run through each other.</summary>
        public HashSet<Vertex> LooseAt = new(ReferenceEqualityComparer.Instance);
        /// <summary>Corners shaped by a tool of their own that the edges' tools run right into (the corner of a chamfer with two distances).</summary>
        public HashSet<Vertex> Through = new(ReferenceEqualityComparer.Instance);
        public Func<Vertex, bool, bool> Plain = (_, _) => false;
        public Dictionary<Vertex, List<Face>> FacesAt = new();
        /// <summary>Whether an edge may end on a round cone, a ball or a ring that goes on behind the corner (see <see cref="Ended"/>).</summary>
        public bool AnyWall;
    }

    /// <summary>
    /// An edge that ends at a corner on a face of any kind (a straight edge running into a cylinder, an arc into a
    /// flat side), where every edge of the corner is an outside one, or every one an inside one. Past that face
    /// there is then none of the body near the corner (or, inside, nothing but the body), so the tool may simply
    /// run on past the corner and be left as it is: what sticks out takes nothing away. Two such tools at one
    /// corner run through each other, and what both take away is what the two rounds would. This gives how far
    /// past the corner the tool has to run to be clear of the face, judged by the face's slope at the corner and
    /// doubled for its bending. <see cref="Clear"/> then makes sure.
    /// </summary>
    /// <param name="beyond">Along the edge, out past the corner.</param>
    /// <param name="offsets">The far corners of the tool's cross-section, from the edge.</param>
    private static double Past(Face ending, Vertex v, Vec3d beyond, IEnumerable<Vec3d> offsets, double reach)
    {
        double lean = Lean(ending, v, beyond, out var n);
        if (lean < 0.05) throw NotYet("an edge ends on a face that runs along it");
        return 2 * offsets.Max(q => Math.Abs(Vec3d.Dot(n, q))) / lean + 0.25 * reach;
    }

    /// <summary>How squarely a face at a corner stands across a direction out of the corner (1: square to it; 0: along it), and the face's outward direction there.</summary>
    private static double Lean(Face ending, Vertex v, Vec3d beyond, out Vec3d n)
    {
        var uv = ending.Surface.Inverse(v.P, new Vec2d(double.NaN, double.NaN));
        n = ending.Outward(uv.X, uv.Y).Normalized();
        return Math.Abs(Vec3d.Dot(n, beyond));
    }

    /// <summary>
    /// Of the faces that come in at a corner where an edge ends (one at a corner of three faces, more at the point
    /// of a pyramid), the one that stands most squarely across the edge. Where every edge of the corner is an
    /// outside one the body there is on the inner side of every face, so a tool that is clear of any one of them
    /// is clear of the body (and the same inside out for inside edges): the tool is run past this one.
    /// </summary>
    private static Face Across(List<Face> others, Vertex v, Vec3d beyond)
    {
        if (others.Count == 0) throw NotYet("an edge ends at a corner with no other face");
        return others.OrderByDescending(f => Lean(f, v, beyond, out _)).First();
    }

    /// <summary>Makes sure the end of a tool that runs past a corner lies wholly on the far side of the face there (the side the edge is not on).</summary>
    private static void Clear(Face ending, Vertex v, Vec3d onEdge, IEnumerable<Vec3d> end, double tol, bool round)
    {
        var uv = ending.Surface.Inverse(v.P, new Vec2d(double.NaN, double.NaN));
        double own = ending.Surface.Offset(onEdge, uv);
        foreach (var p in end)
        {
            double side = ending.Surface.Offset(p, uv);
            if (Math.Abs(own) <= tol || Math.Abs(side) <= tol || side * own > 0) throw DoesNotFit(round, "it is too large for the corner where the edge ends");
        }
    }

    /// <summary>
    /// Whether any part of a face's outline comes inside a region of the face: the region is either what lies on the
    /// inward side of every one of some planes, or what a test says. The edge being rounded is left out, and so is
    /// a round face's seam, which is not an outline at all.
    /// </summary>
    /// <param name="fine">Curved edges are tried at points no farther apart than a fraction of this.</param>
    private static bool Reaches(Face f, Edge? except, List<(Vec3d At, Vec3d Inward)>? planes, Func<Vec3d, bool>? test, double fine, double margin, IReadOnlyCollection<Vertex>? notAt = null)
    {
        var edges = f.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).ToList();
        foreach (var edge in edges.Distinct())
        {
            if (ReferenceEquals(edge, except) || edge.IsDegenerate || edges.Count(x => ReferenceEquals(x, edge)) > 1) continue;
            // (Edges at a corner the tool runs past: they are what ends it there.)
            if (notAt != null && notAt.Any(v => ReferenceEquals(v, edge.V0) || ReferenceEquals(v, edge.V1))) continue;
            if (planes != null && edge.Curve is Line3)
            {
                // A straight edge: the stretch of it on the inward side of all the planes, found exactly.
                Vec3d a = edge.V0.P, step = edge.V1.P - a;
                double low = 0, high = 1;
                foreach (var (at, inward) in planes)
                {
                    // Inside where rise·t + level > 0.
                    double level = Vec3d.Dot(inward, a - at) - margin, rise = Vec3d.Dot(inward, step);
                    if (Math.Abs(rise) < 1e-14 * (1 + step.Length)) { if (level <= 0) { high = -1; break; } continue; }
                    double t = -level / rise;
                    if (rise > 0) low = Math.Max(low, t); else high = Math.Min(high, t);
                }
                if ((high - low) * step.Length > margin) return true;
                continue;
            }
            // A curved edge: points along it, close enough together not to step over the region.
            double length = 0;
            var last = edge.At(edge.T0);
            for (int i = 1; i <= 16; i++) { var p = edge.At(edge.T0 + (edge.T1 - edge.T0) * i / 16); length += Vec3d.Distance(last, p); last = p; }
            int n = (int)Math.Clamp(Math.Ceiling(8 * length / fine), 16, 8192);
            for (int i = 0; i <= n; i++)
            {
                var p = edge.At(edge.T0 + (edge.T1 - edge.T0) * i / n);
                if (test != null ? test(p) : planes!.All(w => Vec3d.Dot(w.Inward, p - w.At) > margin)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The piece of a face one tool lies on. On a flat face: what is on the inward side of every one of some planes
    /// (the strip beside a straight edge, the square at a corner), or the ring between two distances from a centre
    /// (beside a round edge). On a cylinder: the band between two heights along its axis.
    /// </summary>
    /// <param name="Exact">False for the ring or band beside an arc, which is only the part of it between the arc's ends: the whole ring or band stands for it, which is too much.</param>
    /// <param name="Remove">Whether the tool is cut from the body (an outside edge) or joined to it.</param>
    private sealed record Claim(Face Face, List<(Vec3d At, Vec3d Inward)>? Planes, Vec3d Centre, double From, double To, bool Band, bool Exact, bool Remove);

    /// <summary>Whether two tools lie on the same piece of one face (more than just side by side).</summary>
    private static bool Overlap(Claim a, Claim b, double fine)
    {
        if (!ReferenceEquals(a.Face, b.Face)) return false;
        // The ring or band beside an arc is claimed whole, more than the tool lies on, so it would be found to lie
        // over the strip of the very edge the arc carries on as. Between two tools that are both cut from the body,
        // or both joined to it, it is left out: those two would share volume too, and the volume check at the end
        // sees that. A tool cut from the body and one joined to it share none; for them the claim is what tells,
        // and claiming too much only refuses a case that might have been done.
        if ((!a.Exact || !b.Exact) && a.Remove == b.Remove) return false;
        if (a.Band || b.Band) return a.Band && b.Band && Math.Min(a.To, b.To) - Math.Max(a.From, b.From) > fine;
        if (a.Planes != null && b.Planes != null)
        {
            var both = Outline(a.Face, a.Planes.Concat(b.Planes).ToList(), fine);
            double area = 0;
            for (int i = 1; i + 1 < both.Count; i++) area += Vec3d.Cross(both[i] - both[0], both[i + 1] - both[0]).Length / 2;
            return area > fine * fine;
        }
        if (a.Planes == null && b.Planes == null)
        {
            // Two rings: the distances from the second's centre that the first covers, against the second's own.
            double apart = Vec3d.Distance(a.Centre, b.Centre);
            double nearest = Math.Max(0, Math.Max(apart - a.To, a.From - apart)), farthest = apart + a.To;
            return nearest < b.To - fine && farthest > b.From + fine;
        }
        // A ring and a strip: the distances from the ring's centre that the strip covers, against the ring's.
        var (ring, strip) = a.Planes == null ? (a, b) : (b, a);
        var outline = Outline(strip.Face, strip.Planes!, fine);
        if (outline.Count < 3) return false;
        var normal = strip.Face.Outward(0, 0).Normalized();
        double least = double.MaxValue, most = 0;
        bool around = true;
        for (int i = 0; i < outline.Count; i++)
        {
            Vec3d p = outline[i], q = outline[(i + 1) % outline.Count], side = q - p;
            most = Math.Max(most, Vec3d.Distance(p, ring.Centre));
            double t = side.LengthSquared > 0 ? Math.Clamp(Vec3d.Dot(ring.Centre - p, side) / side.LengthSquared, 0, 1) : 0;
            least = Math.Min(least, Vec3d.Distance(p + side * t, ring.Centre));
            // (Outline goes anticlockwise seen against the normal: the centre is inside when left of every side.)
            if (Vec3d.Dot(Vec3d.Cross(side, ring.Centre - p), normal) < 0) around = false;
        }
        if (around) least = 0;
        return least < ring.To - fine && most > ring.From + fine;
    }

    /// <summary>The corners, in order round, of the piece of a flat face on the inward side of every one of some planes, by more than <paramref name="fine"/> (empty when there is none).</summary>
    private static List<Vec3d> Outline(Face f, List<(Vec3d At, Vec3d Inward)> planes, double fine)
    {
        var normal = f.Outward(0, 0).Normalized();
        var x = Vec3d.Cross(normal, Math.Abs(normal.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY).Normalized();
        var y = Vec3d.Cross(normal, x);
        // A square far larger than anything asked about, cut down by one plane after another.
        var centre = planes[0].At;
        double far = 4 * planes.Max(w => Vec3d.Distance(w.At, centre)) + 4e7 * fine;
        var corners = new List<Vec3d> { centre - x * far - y * far, centre + x * far - y * far, centre + x * far + y * far, centre - x * far + y * far };
        foreach (var (at, inward) in planes)
        {
            var kept = new List<Vec3d>();
            for (int i = 0; i < corners.Count; i++)
            {
                Vec3d p = corners[i], q = corners[(i + 1) % corners.Count];
                double hp = Vec3d.Dot(inward, p - at) - fine, hq = Vec3d.Dot(inward, q - at) - fine;
                if (hp >= 0) kept.Add(p);
                if ((hp >= 0) != (hq >= 0)) kept.Add(p + (q - p) * (hp / (hp - hq)));
            }
            corners = kept;
            if (corners.Count < 3) return new List<Vec3d>();
        }
        return corners;
    }

    private static KernelException DoesNotFit(bool round, string why) => new($"The {(round ? "fillet" : "chamfer")} does not fit: {why}.");

    /// <summary>
    /// Whether one edge simply carries on as another at a corner they share: they leave it in opposite directions
    /// (no bend), both are outside edges or both inside, and the faces beside the one stand there exactly as the
    /// faces beside the other (the same face, or one running smoothly into the next: a flat side into a rounded
    /// corner). Then a round along the first has, at that corner, the very cross-section of a round along the
    /// second, and their tools end on each other.
    /// </summary>
    /// <remarks>
    /// "Exactly" is a ten-millionth, which flat faces, posts, cones, balls and rings meet. A round the rolling ball
    /// has left is a fitted surface. Where it ends on a face it is made to leave its last arc as the rolled one
    /// does to a third of a millionth of a radian where its sections could be put in close enough, and to no
    /// better than a few hundred-thousandths where they crowd (see Rolling.EndsApart); what such a round is
    /// held to before a body is handed out is a hundred-thousandth of a millimetre at the ball's middle
    /// (BrepKernel.RolledTrue), a hundred-thousandth of a radian at radius 1. The arc it leaves on the face it
    /// ends on carries on from the edge beyond to that and no better: on the second go of rounds in two goes the
    /// faces beside the two stood 0.00000013 to 0.0000014 apart over six bodies and nine radii, and where that
    /// was more than a ten-millionth the inside round did not follow the arc. Where <see cref="BesideRounds"/>
    /// is said and one of the four faces is such a round, a hundred-thousandth is allowed.
    /// </remarks>
    internal static bool CarriesOn(Edge a, Edge b, Vertex v, Dictionary<Edge, List<(Face F, Coedge C)>> uses)
    {
        // A closed edge (a full circle) has one corner that is both its ends: nothing carries on from it.
        if (ReferenceEquals(a, b) || ReferenceEquals(a.V0, a.V1) || ReferenceEquals(b.V0, b.V1) || a.IsDegenerate || b.IsDegenerate) return false;
        if (!uses.TryGetValue(a, out var besideA) || !uses.TryGetValue(b, out var besideB)) return false;
        if (besideA.Count != 2 || besideB.Count != 2 || ReferenceEquals(besideA[0].F, besideA[1].F) || ReferenceEquals(besideB[0].F, besideB[1].F)) return false;
        double ta = ReferenceEquals(a.V0, v) ? a.T0 : a.T1, tb = ReferenceEquals(b.V0, v) ? b.T0 : b.T1;
        (Vec3d Along, Vec3d Into1, Vec3d Into2, bool Convex) ca, cb;
        // (An edge along which its two faces run into each other smoothly has no corner to round.)
        try { ca = Corner(a, besideA, ta); cb = Corner(b, besideB, tb); }
        catch (KernelException) { return false; }
        Vec3d awayA = ReferenceEquals(a.V0, v) ? ca.Along : -ca.Along, awayB = ReferenceEquals(b.V0, v) ? cb.Along : -cb.Along;
        if (Vec3d.Dot(awayA, awayB) > -1 + 1e-9 || ca.Convex != cb.Convex) return false;
        double within = BesideRounds && besideA.Concat(besideB).Any(u => u.F.Surface is LoftSurface) ? 1e-5 : 1e-7;
        bool Same(Vec3d p, Vec3d q) => Vec3d.Distance(p, q) < within;
        return (Same(ca.Into1, cb.Into1) && Same(ca.Into2, cb.Into2)) || (Same(ca.Into1, cb.Into2) && Same(ca.Into2, cb.Into1));
    }

    /// <summary>
    /// Said by a caller whose second go rolls inside edges after the outside edges' rounds are made, where a
    /// face of the body is round (BrepKernel.RoundABoss): one edge may then carry on as another beside a round the
    /// ball left to that round's own accuracy, see <see cref="CarriesOn"/>. Off as a rule, so that every chain of
    /// edges made out before is made out as it was.
    /// </summary>
    [ThreadStatic] internal static bool BesideRounds;

    /// <summary>
    /// Set while a round's straight edges are let end on a cone, a ball or a ring because that was all that
    /// stopped them (BrepKernel.Blended, v151): such a wall then has to take the whole of the tool in, or the
    /// edge is refused in the words it was refused in before (see Straight). Not set, nothing is asked of a wall
    /// that was not asked before.
    /// </summary>
    [ThreadStatic] internal static bool WallsWhole;

    /// <summary>
    /// Where one edge carries on as another (see <see cref="CarriesOn"/>): the face beside the second that stands at
    /// their corner where a given face beside the first stands (that very face, or the one it runs smoothly into).
    /// </summary>
    internal static Face Standing(Edge a, Face ofA, Edge b, Vertex v, Dictionary<Edge, List<(Face F, Coedge C)>> uses)
    {
        var besideA = uses[a]; var besideB = uses[b];
        if (ReferenceEquals(besideB[0].F, ofA)) return besideB[0].F;
        if (ReferenceEquals(besideB[1].F, ofA)) return besideB[1].F;
        double ta = ReferenceEquals(a.V0, v) ? a.T0 : a.T1, tb = ReferenceEquals(b.V0, v) ? b.T0 : b.T1;
        var ca = Corner(a, besideA, ta); var cb = Corner(b, besideB, tb);
        var into = ReferenceEquals(besideA[0].F, ofA) ? ca.Into1 : ca.Into2;
        return Vec3d.Distance(into, cb.Into1) <= Vec3d.Distance(into, cb.Into2) ? besideB[0].F : besideB[1].F;
    }

    /// <summary>Into each of the two faces from the edge, square to it; the faces' outward directions; and whether the edge is an outside one.</summary>
    /// <param name="at">Where along the edge (its parameter); the middle when not given. The directions change along a round edge.</param>
    internal static (Vec3d Along, Vec3d Into1, Vec3d Into2, bool Convex) Corner(Edge e, List<(Face F, Coedge C)> between, double? at = null)
    {
        double tm = at ?? 0.5 * (e.T0 + e.T1);
        var along = e.Curve!.Deriv(tm).Normalized();
        // An edge that is a curve fitted to a cut runs where its two faces meet only to the kernel's tolerance, and
        // its direction is out by more: a hundred-thousandth of a radian at an end, which is more than two edges
        // may differ by and still be one carrying on as the other. Where the faces stand at an angle to each
        // other the cut's own direction is known from them: square to both their normals.
        if (e.Curve is BSpline3 { Weights: null } && between.Count == 2)
        {
            Vec2d uvA = between[0].C.Pcurve.At(tm), uvB = between[1].C.Pcurve.At(tm);
            var square = Vec3d.Cross(between[0].F.Surface.Normal(uvA.X, uvA.Y).Normalized(), between[1].F.Surface.Normal(uvB.X, uvB.Y).Normalized());
            if (square.Length > 1e-3) along = square.Normalized() * (Vec3d.Dot(square, along) < 0 ? -1 : 1);
        }
        Vec3d Into((Face F, Coedge C) x)
        {
            var uv = x.C.Pcurve.At(tm);
            // A face lies to the left of its boundary as seen with the surface's own normal up.
            return Vec3d.Cross(x.F.Surface.Normal(uv.X, uv.Y), x.C.Forward ? along : -along).Normalized();
        }
        Vec3d d1 = Into(between[0]), d2 = Into(between[1]);
        var uv2 = between[1].C.Pcurve.At(tm);
        double behind = Vec3d.Dot(d1, between[1].F.Outward(uv2.X, uv2.Y).Normalized());
        if (Math.Abs(behind) < 1e-9) throw NotYet("the two faces run into each other smoothly along the edge");
        // An outside edge: the first face goes on behind the plane of the second.
        return (along, d1, d2, behind < 0);
    }

    /// <summary>The corner's cross-section with the arc or the straight cut across it, in a plane with axes x, y: the corner at the origin, one side along x, the other along <paramref name="side"/>.</summary>
    /// <param name="cut">For a chamfer: how far from the corner the cut leaves the first side and the second.</param>
    private static Region2d Section(Vec2d side, double size, bool round, (double On1, double On2) cut)
    {
        var x = new Vec2d(1, 0);
        double half = 0.5 * Math.Acos(Math.Clamp(Vec2d.Dot(x, side), -1, 1));
        // Where the cut leaves each side: for a fillet, where a circle of that radius touching both sides touches.
        double reach1 = round ? size / Math.Tan(half) : cut.On1, reach2 = round ? reach1 : cut.On2;
        Vec2d t1 = x * reach1, t2 = side * reach2;
        Curve2d across;
        if (round)
        {
            var centre = (x + side).Normalized() * (size / Math.Sin(half));
            // The shorter way round from one touching point to the other.
            double turn = MathX.WrapAngle((t2 - centre).Angle - (t1 - centre).Angle);
            across = ArcSeg2d.FromCenterStartEnd(centre, t1, t2, turn < Math.PI);
        }
        else across = new LineSeg2d(t1, t2);
        // Anticlockwise: as written when the second side is to the left of the first, else the other way round.
        if (side.Y > 0) return new Region2d(new Loop2d(new LineSeg2d(Vec2d.Zero, t1), across, new LineSeg2d(t2, Vec2d.Zero)));
        return new Region2d(new Loop2d(new LineSeg2d(Vec2d.Zero, t2), across.Reversed(), new LineSeg2d(t1, Vec2d.Zero)));
    }

    /// <summary>
    /// A tool that has run past the end of its edge through a round wall, cut off by the wall: what is left is the
    /// part on the side of the wall's surface that the edge is on. The wall's surface is taken whole, as a solid
    /// cylinder long enough to pass right through the tool; the tool keeps what is outside it where the edge is
    /// outside (a box against a round post), what is inside it where the edge is inside (a rib inside a tube).
    /// </summary>
    /// <param name="keep">A point of the edge, away from its ends.</param>
    /// <param name="span">A length greater than the tool is in any direction.</param>
    /// <remarks>
    /// The same for a round cone (the solid cone between two heights that hold the tool, no further than its
    /// tip), a ball and a ring, where the caller allows them (<see cref="Ends.AnyWall"/>).
    /// </remarks>
    private static Shape Ended(BrepKernel k, Shape tool, Surface wall, Vec3d keep, double span)
    {
        var curved = NotYet("the edge ends on a curved face");
        Shape solid; bool outside;
        if (wall is CylinderSurface post)
        {
            if (!post.TryRound(out var axis, out double radius)) throw curved;
            // The axis point level with the edge, and from there far enough both ways.
            var level = post.O + axis * Vec3d.Dot(keep - post.O, axis);
            outside = Vec3d.Distance(keep, level) > radius;
            var across = Math.Abs(axis.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY;
            var x = (across - axis * Vec3d.Dot(across, axis)).Normalized();
            solid = k.Cylinder(new Frame3d(level - axis * (2 * span), x, Vec3d.Cross(axis, x)), radius, 4 * span);
        }
        else if (wall is ConeSurface cone)
        {
            if (!cone.TryRound(out var axis)) throw curved;
            // The cone's own measure along its axis (v) at the edge's level, and far enough both ways from there;
            // the radius there is (R0 + v DR) times the length of A.
            double a = cone.A.Length, c = cone.C.Length, level = Vec3d.Dot(keep - cone.O, cone.C) / (c * c), low = level - 2 * span / c, high = level + 2 * span / c;
            double Radius(double v) => (cone.R0 + v * cone.DR) * a;
            if (!(Radius(level) > 1e-9 * span)) throw curved;
            // (Not past the tip, where the cone's other half begins.)
            if (Radius(low) < 0) low = -cone.R0 / cone.DR;
            if (Radius(high) < 0) high = -cone.R0 / cone.DR;
            var foot = cone.O + cone.C * level;
            outside = Vec3d.Distance(keep, foot) > Radius(level);
            var x = cone.A / a;
            solid = k.Cone(new Frame3d(cone.O + cone.C * low, x, Vec3d.Cross(axis, x)), Math.Max(0, Radius(low)), Math.Max(0, Radius(high)), (high - low) * c);
        }
        else if (wall is SphereSurface ball)
        {
            if (!ball.TryRound(out double radius)) throw curved;
            outside = Vec3d.Distance(keep, ball.O) > radius;
            solid = k.Sphere(ball.O, radius);
        }
        else if (wall is TorusSurface ring)
        {
            if (!ring.TryRound(out double scale) || !(ring.R > ring.Rt)) throw curved;
            Vec3d axis = ring.C / scale, from = keep - ring.O;
            double up = Vec3d.Dot(from, axis), out_ = (from - axis * up).Length - ring.R * scale;
            outside = Math.Sqrt(out_ * out_ + up * up) > ring.Rt * scale;
            var x = ring.A / scale;
            solid = k.Torus(new Frame3d(ring.O, x, Vec3d.Cross(axis, x)), ring.R * scale, ring.Rt * scale);
        }
        else throw curved;
        try { return k.Boolean(outside ? BooleanOp.Subtract : BooleanOp.Intersect, tool, new[] { solid }); }
        catch (KernelException) { throw curved; }
    }

    /// <summary>Whether a face at the end of an edge is a wall the edge's tool can be ended on exactly (see <see cref="Ended"/>).</summary>
    private static bool IsWall(Surface s, bool any) => s is CylinderSurface post ? post.TryRound(out _, out _)
        : any && (s is ConeSurface cone ? cone.TryRound(out _) : s is SphereSurface ball ? ball.TryRound(out _) : s is TorusSurface ring && ring.TryRound(out _) && ring.R > ring.Rt);

    private static (BrepShape Tool, bool Remove, bool Loose) Straight(BrepKernel k, BrepShape body, Edge e, List<(Face F, Coedge C)> between, double size, bool round, (double On1, double On2) cut,
        Dictionary<Vertex, List<Face>> facesAt, List<Vertex> cornerAt, Dictionary<Vertex, List<Edge>> mitreAt, Dictionary<Vertex, List<Edge>> joinAt, Ends ends, List<Claim> claims)
    {
        var (along, d1, d2, convex) = Corner(e, between);
        Vec3d from = e.V0.P, to = e.V1.P;
        if (Vec3d.Dot(to - from, along) < 0) along = -along;
        double length = Vec3d.Distance(from, to);
        var frame = new Frame3d(from, d1, Vec3d.Cross(along, d1));
        var side = new Vec2d(Vec3d.Dot(d2, frame.XDir), Vec3d.Dot(d2, frame.YDir));
        var section = Section(side, size, round, cut);
        // How far the cut reaches along each face from the edge (and the greater of the two, for everything that
        // only asks about how large the tool is).
        double reach1 = round ? size / Math.Tan(0.5 * Math.Acos(Math.Clamp(Vec3d.Dot(d1, d2), -1, 1))) : cut.On1, reach2 = round ? reach1 : cut.On2, reach = Math.Max(reach1, reach2);
        // The far points of the cross-section, as offsets from the edge: what an end plane has to clear.
        var far = new[] { Vec3d.Zero, d1 * reach1, d2 * reach2 };

        // Each end. At a shaped corner the tool stops one radius short. Where one other chosen edge meets this one,
        // the tool runs past the corner and is cut by the mitre plane between the two edges. Elsewhere it runs on far
        // enough to be cut back by the planes of the other faces that meet there. Every cut keeps the side the edge
        // itself is on.
        double start = 0, end = length, cutBack = 0;
        var runsPast = new List<Vertex>();
        // (Where it runs past a corner through a flat face: the corner and that face's outward direction.)
        var pastFlat = new List<(Vec3d At, Vec3d Normal)>();
        var cuts = new List<(Vec3d At, Vec3d Normal)>();
        var walls = new List<(Face Wall, Vertex At)>();
        var middle = (from + to) * 0.5;
        foreach (var (v, isStart) in new[] { (e.V0, true), (e.V1, false) })
        {
            // (At the corner of a chamfer with two distances the tool goes right up to the corner instead: the corner's
            // own tool is not a cube there and takes part of what this one does, see Run.)
            if (cornerAt.Contains(v)) { if (ends.Through.Contains(v)) continue; if (isStart) start = size; else end = length - size; continue; }
            // Where the edge carries on as another chosen one, the tool ends square at the corner, on the other's.
            if (joinAt.ContainsKey(v)) continue;
            if (mitreAt.TryGetValue(v, out var pair))
            {
                var other = pair.First(x => !ReferenceEquals(x, e));
                Vec3d away = isStart ? along : -along, otherAway = ((ReferenceEquals(other.V0, v) ? other.V1.P : other.V0.P) - v.P).Normalized();
                double open = 1 - Vec3d.Dot(away, otherAway);
                if (open < 1e-6) throw NotYet("two edges leave a corner in the same direction");
                // A point of the cross-section at offset q from the edge meets the mitre plane this far along the
                // edge from the corner (behind the corner when negative).
                var where = far.Select(q => Vec3d.Dot(q, otherAway) / open).ToList();
                cutBack += Math.Max(0, where.Max());
                // Past the corner by what the plane needs and a little more, so that it never passes through the
                // tool's own end.
                double past = Math.Max(0, -where.Min()) + reach;
                if (isStart) start = -past; else end = length + past;
                cuts.Add((v.P, (away - otherAway).Normalized()));
                continue;
            }
            var others = facesAt[v].Where(f => !ReferenceEquals(f, between[0].F) && !ReferenceEquals(f, between[1].F)).ToList();
            if (ends.LooseAt.Contains(v) || (others.Any(f => f.Surface is not PlaneSurface) && ends.Plain(v, convex)))
            {
                // The edge runs into a face that is not flat, or meets another chosen edge there: the tool runs on
                // past the corner (see Past).
                Vec3d beyond = isStart ? -along : along;
                var across = Across(others, v, beyond);
                double past = Past(across, v, beyond, far, reach);
                if (isStart) start = -past; else end = length + past;
                Clear(across, v, v.P - beyond * (0.05 * reach), far.Append(Vec3d.Zero).Select(q => v.P + beyond * past + q), 1e-7 * (reach + length), round);
                runsPast.Add(v);
                if (across.Surface is PlaneSurface) pastFlat.Add((v.P, across.Outward(0, 0).Normalized()));
                continue;
            }
            // The one other face at the corner runs along the edge there and into one of the edge's own two faces
            // without a kink (the round inner wall of a horn that stands on the corner of a plate, where it touches
            // the plate's side: the plate's top edge ends at the horn's foot, and the wall is the plate's own side
            // carried on). The edge does not run into that face, it simply comes to its end beside it: the tool
            // ends square at the corner, as at a face square to the edge. (Whether the edge's faces are whole as far
            // as the tool reaches is asked below as for any edge: where the wall bends in over one of them, as it
            // does along the top of the horn itself, the cut does not fit and that is said.)
            if (others.Count == 1 && others[0].Surface is not PlaneSurface && Lean(others[0], v, along, out var atCorner) < 1e-6
                && between.Any(x => x.F.Surface is PlaneSurface flatSide && Vec3d.Cross(Vec3d.Cross(flatSide.X, flatSide.Y).Normalized(), atCorner).Length < 1e-7))
            {
                // Square at the corner where the body goes on beyond it, in the corner the tool would take (the
                // plate under the horn's foot): one step further and the tool would cut into that. Where there is
                // nothing beyond (the tip of the horn's own top, where the horn has thinned to nothing), the tool
                // runs on past the corner instead, a little way into the empty space: ending exactly at the tip it
                // would have its end face lie along the very line in which the wall touches the side, with no
                // width of the body to cut, and nothing can be made of that. Asked with a small block set just
                // past the corner, inside the tool's cross-section.
                Vec3d beyond = isStart ? -along : along, inTool = (d1 * reach1 + d2 * reach2) * 0.2;
                double probe = 0.05 * reach;
                var block = k.Box(new Frame3d(v.P + beyond * (2 * probe) + inTool - (along + d1 + d2) * (0.5 * probe), d1, Vec3d.Cross(along, d1)), probe, probe, probe);
                double there = 0;
                try { there = MassProps.Compute((BrepShape)k.Boolean(BooleanOp.Intersect, body, new[] { block })).Volume; } catch (KernelException) { }
                if (there > 0.5 * MassProps.Compute((BrepShape)block).Volume) continue;
                if (isStart) start = -reach; else end = length + reach;
                runsPast.Add(v);
                continue;
            }
            double extra = 0;
            var planes = new List<(Vec3d At, Vec3d Normal)>();
            // A round face at the end, at a corner that is not all outside edges or all inside ones (the edge of a
            // box where the box stands against a round wall: the wall goes on behind the box). The tool cannot
            // simply run on there, it would cut into the wall. It runs past the corner and is then cut off by the
            // wall's own surface (see Ended), so that it ends on the wall exactly.
            if (others.Count == 1 && IsWall(others[0].Surface, ends.AnyWall))
            {
                Vec3d beyond = isStart ? -along : along;
                double past = Past(others[0], v, beyond, far, reach);
                if (isStart) start = -past; else end = length + past;
                walls.Add((others[0], v));
                continue;
            }
            foreach (var f in facesAt[v])
            {
                if (ReferenceEquals(f, between[0].F) || ReferenceEquals(f, between[1].F)) continue;
                if (f.Surface is not PlaneSurface) throw NotYet("the edge ends on a curved face");
                var n = f.Outward(0, 0).Normalized();
                double lean = Math.Abs(Vec3d.Dot(n, along));
                if (lean < 1e-6) throw NotYet("a face at the end of the edge runs along it");
                extra = Math.Max(extra, far.Max(q => Math.Abs(Vec3d.Dot(n, q))) / lean);
                planes.Add((v.P, n));
            }
            // Faces square to the edge end the tool where it is, and there is nothing to cut back.
            if (extra <= 1e-9 * (size + length)) continue;
            cuts.AddRange(planes);
            if (isStart) start = -1.5 * extra; else end = length + 1.5 * extra;
        }
        if (cutBack >= length * (1 - 1e-9)) throw DoesNotFit(round, "the edge is shorter than what is taken off at its ends");
        if (!(end - start > 1e-9 * (size + length))) throw DoesNotFit(round, "the edge is no longer than the corners at its ends");

        // Both faces have to be whole over the strip the tool lies on: from the edge as far as the cut reaches,
        // between the ends. (Otherwise the tool would bridge a step, a hole or the face's far side, and the volume
        // check further on cannot always tell.)
        // (A tool that shares what it takes with the tool of a corner is no more exact about it than one that runs past.)
        bool shares = new[] { e.V0, e.V1 }.Any(v => cornerAt.Contains(v) && ends.Through.Contains(v));
        // The faces that stop short of where the tool ends on them (see below).
        var shortOf = new List<Face>();
        foreach (var (face, into, wide) in new[] { (between[0].F, d1, reach1), (between[1].F, d2, reach2) })
        {
            // (Where the tool runs past a corner, or ends on a round wall there, the strip is taken to end at the corner.)
            bool Beyond(Vertex at) => runsPast.Any(v => ReferenceEquals(v, at)) || walls.Any(w => ReferenceEquals(w.At, at));
            double stripStart = Beyond(e.V0) ? 0 : start, stripEnd = Beyond(e.V1) ? length : end;
            var strip = new List<(Vec3d At, Vec3d Inward)> { (from, into), (from + into * wide, -into), (from + along * stripStart, along), (from + along * stripEnd, -along) };
            foreach (var (at, normal) in cuts) strip.Add((at, Vec3d.Dot(normal, middle - at) > 0 ? normal : -normal));
            if (Reaches(face, e, strip, null, wide, 1e-7 * (reach + length), runsPast.Concat(walls.Select(w => w.At)).ToList()))
            {
                // The face stops short of where the tool ends on it. For a tool that takes away, that is made of in
                // one of two ways, as beside a round edge (see Rim and HeldBack). Something of the body is joined
                // on there, on the far side of the face's plane (the underside of an overhanging corner, narrowing
                // to nothing where the rounded corner below comes out to the side: past its edge the body below
                // goes on): that part is carried on into the tool, so the cut ends on it. Or the face just ends,
                // at an outside edge with nothing beyond (the top of a wall thinner than the cut is wide): the
                // tool reaches out past that edge into empty space and takes nothing there, so what is cut is
                // the tool as far as the body goes, ending on the body's own face beyond the edge. Either way the
                // tool no longer takes its whole volume, and is counted by what it has in common with the body.
                // (A tool that adds would be left hanging in the air or buried: that does not fit.)
                if (!convex) throw DoesNotFit(round, "a face beside the edge is not wide enough for it");
                // And only where the face is wide enough for the cut along some of the edge (a tenth of it, at
                // least), and stops short along the rest: a face that is too narrow all the way (a round larger
                // than the block is high) has no cut that fits anywhere, and that is still said.
                bool wideSomewhere = false;
                for (int part = 0; part < 10 && !wideSomewhere; part++)
                {
                    double a = stripStart + (stripEnd - stripStart) * part / 10, b = stripStart + (stripEnd - stripStart) * (part + 1) / 10;
                    var piece = new List<(Vec3d At, Vec3d Inward)> { (from, into), (from + into * wide, -into), (from + along * a, along), (from + along * b, -along) };
                    wideSomewhere = !Reaches(face, e, piece, null, wide, 1e-7 * (reach + length), runsPast.Concat(walls.Select(w => w.At)).ToList());
                }
                if (!wideSomewhere) throw DoesNotFit(round, "a face beside the edge is not wide enough for it");
                shortOf.Add(face);
            }
            claims.Add(new Claim(face, strip, default, 0, 0, false, runsPast.Count == 0 && !shares && walls.Count == 0 && shortOf.Count == 0, convex));
        }

        var tool = k.Extrude(new PlanarProfile(frame, section), start, end);
        foreach (var (at, normal) in cuts)
        {
            var (positive, negative) = k.Split(tool, new Plane3d(at, normal));
            var kept = Vec3d.Dot(normal, middle - at) > 0 ? positive : negative;
            tool = kept ?? throw NotYet("the end of the edge could not be shaped");
        }
        foreach (var (wall, at) in walls)
        {
            tool = Ended(k, tool, wall.Surface, middle, size + reach + length);
            // On a cone, a ball or a ring, let in because that was all that stopped the edge (WallsWhole; where
            // a caller of before allows such a wall with Ends.AnyWall, nothing more is asked): the wall has to take
            // the whole of the tool in, so that the tool ends on the wall and nowhere else. Where the cut is
            // wider than the wall reaches (a ring's side falling away from under a wide round), or runs on
            // through the wall and out at its back, a piece of the tool's own flat end is still there, or a
            // second piece of tool: that is not the edge ending on the wall, and is not made.
            if (!WallsWhole || wall.Surface is CylinderSurface) continue;
            bool atStart = ReferenceEquals(at, e.V0);
            var cap = from + along * (atStart ? start : end);
            double near = 1e-7 * (size + reach + length);
            var ended = (BrepShape)tool;
            if (ended.Solids.Count != 1 || ended.Faces.Any(f => f.Surface is PlaneSurface flat && Vec3d.Cross(Vec3d.Cross(flat.X, flat.Y).Normalized(), along).Length < 1e-9 && Math.Abs(Vec3d.Dot(flat.O - cap, along)) <= near))
                throw NotYet("the edge ends on a curved face");
        }
        foreach (var face in shortOf)
        {
            // (The body is behind the face: the box that is "the body's side" stands on the face's plane, inward.)
            var inward = -face.Outward(0, 0).Normalized();
            tool = HeldBack(k, body, tool, face, middle, inward, new Vec2d(0, 1), 1.05 * reach + 1e-6 * (reach + length), round);
        }
        if (shortOf.Count > 0)
        {
            // What the tool takes has to be in one piece, the piece along the edge. Reaching out past the end of
            // a face it may find another part of the body across a gap (the far wall of a slot narrower than the
            // cut is wide), and take a bite out of that: then the cut does not fit.
            Shape taken;
            try { taken = k.CombineUnchecked(BooleanOp.Intersect, body, (BrepShape)tool); }
            catch (KernelException) { throw DoesNotFit(round, "a face beside the edge is not wide enough for it"); }
            if (((BrepShape)taken).Solids.Count() != 1) throw DoesNotFit(round, "a face beside the edge is not wide enough for it");
        }
        // A tool that adds and runs past a corner is meant to end up buried there: behind the face across the
        // edge's end there is nothing but the body. Near the corner, that is. Where the body behind that face is
        // thinner than the tool runs on (the back of a slot whose wall comes to an end at the body's side close
        // by), the tool comes out again on the far side and would leave a lump there, in front of the side, and
        // the sum of volumes further on cannot tell: it only counts what is added. What such a tool adds is one
        // piece, the piece along its edge. Where it is more, the tool is ended on the plane of the face it ran
        // through instead, which is where the filling ends in any case.
        if (!convex && pastFlat.Count > 0 && ((BrepShape)k.CombineUnchecked(BooleanOp.Subtract, (BrepShape)tool, body)).Solids.Count() > 1)
            foreach (var (at, normal) in pastFlat)
            {
                var (positive, negative) = k.Split(tool, new Plane3d(at, normal));
                tool = (Vec3d.Dot(normal, middle - at) > 0 ? positive : negative) ?? throw NotYet("the end of the edge could not be shaped");
            }
        return ((BrepShape)tool, convex, runsPast.Count > 0 || shares || walls.Count > 0 || shortOf.Count > 0);
    }

    /// <summary>
    /// What lies under the facet at a corner of three flat faces, square to one another, where one edge is an
    /// outside edge and two are inside edges, or the other way about, and all three are chamfered. Along the two
    /// like edges (directions a and b away from the corner) the chamfers start one chamfer's size from the corner;
    /// along the odd one (c) too. Between them the corner is closed by a flat facet through the corner point,
    /// square to a + b - c: it meets the face the two like edges lie in along a line through the corner, the two
    /// like chamfers where they start, and the odd chamfer where that starts. The solid is the part of the cube of
    /// twice the size about the corner (on the odd edge's side of that face) behind the facet: four corners, at
    /// a - b, b - a, a + b and a + b + 2c times the size. It is joined on after the odd edge's chamfer has cut the
    /// corner away, or taken away after it has filled it; the like edges' chamfers then end flat against it and
    /// cover what shows of its sides. (This is the corner OpenCascade makes; the two bodies have one volume to
    /// the ninth decimal place.)
    /// </summary>
    private static BrepShape Facet(BrepKernel k, Vec3d corner, Vec3d a, Vec3d b, Vec3d c, double size)
    {
        // (A right-handed frame with its third direction against the odd edge's.)
        if (Vec3d.Dot(Vec3d.Cross(a, b), c) > 0) (a, b) = (b, a);
        var cube = k.Box(new Frame3d(corner - a * size - b * size + c * (2 * size), a, b), 2 * size, 2 * size, 2 * size);
        var (behind, _) = k.Split(cube, new Plane3d(corner, (a + b - c).Normalized()));
        return (BrepShape)(behind ?? throw NotYet("an outside edge and an inside edge meet at a corner"));
    }

    private static (BrepShape Tool, bool Remove, bool Loose) Rim(BrepKernel k, BrepShape body, Edge e, List<(Face F, Coedge C)> between, double size, bool round, (double On1, double On2) cut,
        Dictionary<Vertex, List<Edge>> joinAt, Ends ends, List<Claim> claims)
    {
        var circle = (Ellipse3)e.Curve!;
        double radius = circle.A.Length;
        bool isCircle = Math.Abs(circle.B.Length - radius) <= 1e-9 * radius && Math.Abs(Vec3d.Dot(circle.A, circle.B)) <= 1e-9 * radius * radius;
        if (!isCircle) throw NotYet("among round edges only circles are covered");
        // A full circle, or an arc of one: the arc's tool is turned through the arc's own angle and ends flat at
        // both ends, which is right where the edge carries on there as another chosen one (the rounded corner of
        // a plate between its straight sides) and not worked out yet for anything else.
        double sweep = e.T1 - e.T0;
        bool whole = ReferenceEquals(e.V0, e.V1) && Math.Abs(sweep - MathX.TwoPi) <= 1e-9;
        if (!whole && (!(sweep > 1e-9) || sweep > MathX.TwoPi - 1e-9)) throw NotYet("a round edge that is neither a circle nor an arc of one");
        var axis = Vec3d.Cross(circle.A, circle.B).Normalized();
        var centre = circle.O;

        // Seen in the half-plane through the axis and a point of the edge (x away from the axis, y along it), the
        // corner is at (radius, 0) and each face leaves it along a line: a flat face square to the axis towards the
        // axis or away from it, a cylinder up or down, a cone at its slant. Those two directions are all the
        // cross-section needs.
        var (_, into1, into2, convex) = Corner(e, between);
        // (Corner looks at the middle of the edge, half way round: the direction away from the axis there.)
        double middle = 0.5 * (e.T0 + e.T1);
        var outward = (e.At(middle) - centre).Normalized();
        Vec2d g1 = new Vec2d(Vec3d.Dot(into1, outward), Vec3d.Dot(into1, axis)).Normalized(), g2 = new Vec2d(Vec3d.Dot(into2, outward), Vec3d.Dot(into2, axis)).Normalized();
        double angle = Math.Acos(Math.Clamp(Vec2d.Dot(g1, g2), -1, 1));
        // How far along each face the cut reaches from the edge.
        double reach1 = round ? size / Math.Tan(0.5 * angle) : cut.On1, reach2 = round ? reach1 : cut.On2;
        // Right to the axis (see ToTheMiddle): then it is made to reach the axis exactly. (Round a whole circle.
        // Along an arc that is nearly so, it is refused as it always was.)
        // And along an arc where a round reaches the axis to the last digit, not just nearly: the arc that a round
        // of this very size left at a corner, when an edge that runs into it is rounded after it (one edge of a
        // block rounded, then the next with the same radius: the second round carries on along the arc the first
        // left on the face they share). The tool turned about the axis is then a piece of a ball, the same piece
        // that three edges of the corner rounded together have between them. Until v114 this was refused as
        // reaching the middle of the round face.
        bool toAxis = whole || (round && Math.Abs(radius + Math.Min(0, Math.Min(g1.X * reach1, g2.X * reach2))) <= 1e-7 * (radius + Math.Max(reach1, reach2)));
        if (toAxis && ToTheMiddle(radius, g1, reach1, g2, reach2, round, convex) is { } flat)
        {
            if (round) { size = radius * Math.Tan(0.5 * angle); reach1 = reach2 = radius; }
            else if (flat == 1) reach1 = radius;
            else reach2 = radius;
            cut = (reach1, reach2);
        }
        double reach = Math.Max(reach1, reach2), margin = 1e-7 * (radius + reach);
        // Each face must be that line turned about the axis, as far as the cut reaches: a flat face square to the
        // axis, a cylinder or a cone on it. (Asked of the surface itself, at points of the strip the tool will lie
        // on; a ball, a ring or a tilted face fails it.)
        foreach (var (face, g, wide) in new[] { (between[0].F, g1, reach1), (between[1].F, g2, reach2) })
            for (int i = 0; i < 5; i++)
            {
                double t = e.T0 + sweep * (i + 0.5) / 5;
                var dir = (circle.A * Math.Cos(t) + circle.B * Math.Sin(t)).Normalized();
                foreach (double far in new[] { 0.5 * wide, wide })
                {
                    var onStrip = centre + dir * (radius + g.X * far) + axis * (g.Y * far);
                    if (Math.Abs(face.Surface.Offset(onStrip, face.Surface.Inverse(e.At(t), new Vec2d(double.NaN, double.NaN)))) > margin)
                        throw NotYet("a round edge must lie between flat faces, cylinders and cones that share its axis");
                }
            }
        // (The least distance from the axis that the tool comes to: nothing, where it reaches the axis exactly.)
        double least = Math.Max(0, radius + Math.Min(0, Math.Min(g1.X * reach1, g2.X * reach2)));
        if (!toAxis && least <= margin) throw DoesNotFit(round, "it reaches the middle of the round face");

        // Both faces have to be whole where the tool lies on them: each over the strip one reach wide beside the
        // circle (a ring on a flat face, a band on a cylinder or cone).
        Vec3d Out(Vec3d p) { var q = p - centre; return q - axis * Vec3d.Dot(q, axis); }
        // (For an arc, only between its two ends as seen from the axis.)
        Vec3d alongA = circle.A.Normalized(), alongB = circle.B.Normalized();
        bool Within(Vec3d p)
        {
            if (whole) return true;
            var q = Out(p);
            double turned = MathX.WrapAngle(Math.Atan2(Vec3d.Dot(q, alongB), Vec3d.Dot(q, alongA)) - e.T0), slack = margin / radius;
            return turned > slack && turned < sweep - slack;
        }
        // The ends of an arc: square where it carries on as another chosen edge; elsewhere the tool is turned on past
        // the corner (see Past), if the corner is one where that is right.
        double from = e.T0, to = e.T1;
        var runsPast = new List<Vertex>();
        if (!whole)
            foreach (var (v, isStart) in new[] { (e.V0, true), (e.V1, false) })
            {
                if (joinAt.ContainsKey(v)) continue;
                // (Right to the axis is made only where both ends are square.)
                if (least <= margin) throw DoesNotFit(round, "it reaches the middle of the round face");
                var others = ends.FacesAt[v].Where(f => !ReferenceEquals(f, between[0].F) && !ReferenceEquals(f, between[1].F)).ToList();
                if (others.Count == 0 || !(ends.LooseAt.Contains(v) || ends.Plain(v, convex)))
                    throw NotYet("a round edge ends at a corner where it does not carry on smoothly as another, and that is not a plain outside or inside corner");
                double t = isStart ? e.T0 : e.T1;
                var dir = (circle.A * Math.Cos(t) + circle.B * Math.Sin(t)).Normalized();
                var beyond = Vec3d.Cross(axis, dir) * (isStart ? -1 : 1);
                others = new List<Face> { Across(others, v, beyond) };
                double turn = Past(others[0], v, beyond, new[] { dir * (g1.X * reach1) + axis * (g1.Y * reach1), dir * (g2.X * reach2) + axis * (g2.Y * reach2) }, reach) / least;
                if (isStart) from -= turn; else to += turn;
                double at = isStart ? from : to;
                var there = (circle.A * Math.Cos(at) + circle.B * Math.Sin(at)).Normalized();
                Vec3d At(double r, double z) => centre + there * r + axis * z;
                Clear(others[0], v, e.At(t + (isStart ? 1 : -1) * 0.05 * reach / radius), new[] { At(radius, 0), At(radius + g1.X * reach1, g1.Y * reach1), At(radius + g2.X * reach2, g2.Y * reach2) }, margin, round);
                runsPast.Add(v);
            }
        if (!whole && to - from > MathX.TwoPi - 1e-6) throw DoesNotFit(round, "it runs right round into itself");
        // (For chamfers only. The round's tool would be a piece of a ring, and where that is cut off by the face at
        // the corner, or runs through the round of the next edge, the boolean does not come out clean. Rounds along
        // such arcs are made in Rolling.cs instead, which builds the ring's end directly; BrepKernel sends them
        // there, so this is reached only by a caller that comes here straight.)
        if (runsPast.Count > 0 && round) throw NotYet("a round along an arc that ends at a sharp corner");
        // The same axis direction for every rim on it, whichever way round each circle runs (heights along it are
        // what two rims of one cylinder or cone are compared by).
        var up = (Math.Abs(axis.X) > 1e-9 ? axis.X : Math.Abs(axis.Y) > 1e-9 ? axis.Y : axis.Z) < 0 ? -axis : axis;
        // Faces that are not whole there, with the other face's line and how near the edge their outline comes.
        var covered = new List<(Face Face, Vec2d Line, Vec2d Other, double Nearest)>();
        foreach (var (face, g, wide, other) in new[] { (between[0].F, g1, reach1, g2), (between[1].F, g2, reach2, g1) })
        {
            // How far along the face's line from the corner a point of the face is.
            double Along(Vec3d p) => (Out(p).Length - radius) * g.X + Vec3d.Dot(p - centre, axis) * g.Y;
            bool OnStrip(Vec3d p)
            {
                double along = Along(p);
                return along > margin && along < wide - margin && Within(p);
            }
            if (Reaches(face, e, null, OnStrip, wide, margin, runsPast))
            {
                // The face stops short of where the tool ends on it. Where it stops because another part of the
                // body is joined on there (a block run into a post below its rim, nearer the rim than the round is
                // wide), the tool is held back by that part further down (see HeldBack). That is done for a tool
                // that takes away, on a whole circle or an arc that ends square, beside a flat face or a cylinder.
                if (!convex || runsPast.Count > 0 || face.Surface is not (PlaneSurface or CylinderSurface)) throw DoesNotFit(round, "a face beside the edge is not wide enough for it");
                double nearest = wide;
                var outline = face.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).ToList();
                foreach (var edge in outline.Distinct())
                {
                    if (ReferenceEquals(edge, e) || edge.IsDegenerate || outline.Count(x => ReferenceEquals(x, edge)) > 1) continue;
                    for (int i = 0; i <= 512; i++)
                    {
                        var p = edge.At(edge.T0 + (edge.T1 - edge.T0) * i / 512);
                        if (OnStrip(p)) nearest = Math.Min(nearest, Along(p));
                    }
                }
                covered.Add((face, g, other, nearest));
            }
            if (face.Surface is PlaneSurface)
                claims.Add(new Claim(face, null, centre, Math.Min(radius, radius + g.X * wide), Math.Max(radius, radius + g.X * wide), false, whole, convex));
            else
            {
                double rimHeight = Vec3d.Dot(centre, up), bandEnd = rimHeight + g.Y * Vec3d.Dot(axis, up) * wide;
                claims.Add(new Claim(face, null, default, Math.Min(rimHeight, bandEnd), Math.Max(rimHeight, bandEnd), true, whole, convex));
            }
        }

        // The cross-section in that half-plane, moved out to the corner and turned so that its first side lies
        // along the first face's line.
        var first = (circle.A * Math.Cos(from) + circle.B * Math.Sin(from)).Normalized();
        var frame = new Frame3d(centre, first, axis);
        Vec2d across = new(-g1.Y, g1.X);
        var corner = Section(new Vec2d(Vec2d.Dot(g2, g1), Vec2d.Dot(g2, across)), size, round, cut);
        Vec2d Place(Vec2d p) => new Vec2d(radius, 0) + g1 * p.X + across * p.Y;
        double turned = Math.Atan2(g1.Y, g1.X);
        var moved = new List<Curve2d>();
        foreach (var s in corner.Outer.Segments)
            moved.Add(s switch
            {
                LineSeg2d l => new LineSeg2d(Place(l.A), Place(l.B)),
                ArcSeg2d a => new ArcSeg2d(Place(a.Center), a.Radius, a.StartAngle + turned, a.Sweep),
                _ => throw NotYet("the cross-section could not be placed"),
            });
        var tool = k.Revolve(new PlanarProfile(frame, new Region2d(new Loop2d(moved))), new Axis3d(circle.O, axis), whole ? MathX.TwoPi : to - from);
        foreach (var (face, line, other, nearest) in covered)
        {
            // How deep the tool goes into the body from this face, from where the face's outline comes nearest the
            // edge onward: the farthest from the face's line of the points of the cross-section that are at least
            // that far along it. (The cross-section is widest at the corner and narrows to nothing at the end of
            // its reach, so that is the depth just where the face stops.)
            Vec2d cornerAt = new(radius, 0);
            double deep = 0;
            foreach (var piece in moved)
                for (int i = 0; i <= 256; i++)
                {
                    double t = i / 256.0;
                    Vec2d q = piece switch
                    {
                        LineSeg2d l => l.A + (l.B - l.A) * t,
                        ArcSeg2d a => a.Center + new Vec2d(Math.Cos(a.StartAngle + a.Sweep * t), Math.Sin(a.StartAngle + a.Sweep * t)) * a.Radius,
                        _ => cornerAt,
                    } - cornerAt;
                    if (Vec2d.Dot(q, line) >= 0.98 * nearest - margin) deep = Math.Max(deep, Math.Abs(q.X * line.Y - q.Y * line.X));
                }
            // (A little more than that: the outline was only tried at points. More than is needed changes nothing
            // in what comes out, but the further the part is carried in, the sooner it stops being carried on at
            // all: a block's sides no longer reach a post's side moved in past them.)
            tool = HeldBack(k, body, tool, face, centre, axis, other, 1.05 * deep + 1e-6 * (radius + reach), round);
        }
        return ((BrepShape)tool, convex, runsPast.Count > 0);
    }

    /// <summary>
    /// Whether a rim's round or chamfer reaches the middle of the flat face inside the rim, and if so which of the
    /// two faces that is (1 or 2); null when it stops short of the middle. Refuses one that would go past it.
    /// </summary>
    /// <remarks>
    /// A post of radius 50 with its top rim rounded 50: the round takes the whole flat top away and leaves half a
    /// ball, a dome. Chamfered 50 across the top, the post ends in a point. The floor of a hole of radius 10
    /// rounded 10 is the ball end a ball-nosed cutter leaves. The tool for it is the same
    /// cross-section turned about the axis, only now it touches the axis, so what it sweeps there is a ball (or a
    /// cone with its point) and not a ring with a hole.
    /// <para>
    /// A round a little under the post's radius leaves a flat spot in the middle, and one over it cannot be made at
    /// all: a ball bigger than the post does not touch its side. So the size has to be the radius exactly, and what
    /// is typed may not be: a circle drawn by hand at 50.4993 mm read 50.5 while it was drawn (lengths are shown to
    /// two places there; since v80 a shape drawn by hand gets the size shown, but designs drawn before have what
    /// they have). For that reason a size within <see cref="Shown"/> of the radius is taken to be the radius
    /// (and never by more than a thousandth of it). What comes out is then the dome on the post as it is, 50.4993,
    /// not the 50.5 typed.
    /// </para>
    /// <para>
    /// Further past the middle than that, it is refused for good: no other kernel is asked. (Until v79 the exact
    /// case was refused as well, as reaching the middle of the face, and OpenCascade was asked. The author's post of
    /// 50.5 rounded 50.5 came back from it as a body that passed as valid and was not one: it measured
    /// 665,403.672 mm³ where the dome is 663,016.088, a cut against the right dome found 192,765 mm³ more in it
    /// than that, and no shell could be made of it at any wall.)
    /// </para>
    /// </remarks>
    /// <param name="radius">The rim's radius.</param>
    /// <param name="g1">In the half-plane through the axis (x away from it, y along it), the direction in which the first face leaves the rim.</param>
    /// <param name="reach1">How far along the first face the cut reaches.</param>
    /// <param name="convex">Whether the rim is an outside edge (the top of a post) and not an inside one (the floor of a hole).</param>
    private static int? ToTheMiddle(double radius, Vec2d g1, double reach1, Vec2d g2, double reach2, bool round, bool convex)
    {
        double near = Math.Min(Shown, 1e-3 * radius);
        int? found = null;
        foreach (var (which, g, wide) in new[] { (1, g1, reach1), (2, g2, reach2) })
        {
            // Only a face heading for the axis can reach it.
            if (!(g.X < -1e-9)) continue;
            double left = radius + g.X * wide;
            if (left > near) continue;
            // (A cone comes to its own point there, which is not worked out; nor is a size right at the limit on one.)
            bool square = Math.Abs(g.Y) <= 1e-9;
            if (left < -near || !square)
            {
                if (!square) throw DoesNotFit(round, "it reaches the middle of the round face");
                var refusal = new KernelException($"The {(round ? "fillet" : "chamfer")} does not fit: it would go past the middle of the round face it is on. " +
                    $"The largest that fits there is {(round ? radius * Math.Tan(0.5 * Math.Acos(Math.Clamp(Vec2d.Dot(g1, g2), -1, 1))) : radius).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} mm" +
                    (!round ? ", which brings the face to a point." : convex ? ", which rounds the face away altogether (a dome)." : ", which rounds the face away altogether (a ball end)."));
                refusal.Data[ForGood] = true;
                throw refusal;
            }
            found = which;
        }
        return found;
    }
    /// <summary>Half of the last place a length is shown to while it is drawn (two places of a millimetre).</summary>
    private const double Shown = 0.005;
    private const string ForGood = "TarazedCad.Blend.PastTheMiddle";
    /// <summary>Whether a refusal says that the round or chamfer asked for cannot be made at all (no kernel can make it), not that this kernel cannot make it yet.</summary>
    public static bool CannotBe(KernelException refusal) => refusal.Data.Contains(ForGood);
    /// <summary>A refusal of that kind (see <see cref="CannotBe"/>): it is the answer, and is not handed to another kernel to try.</summary>
    public static KernelException Never(string message)
    {
        var refusal = new KernelException(message);
        refusal.Data[ForGood] = true;
        return refusal;
    }

    /// <summary>
    /// A rim's tool with the piece taken out of it that lies under a part of the body joined onto the face beside
    /// the rim, so that the round or chamfer ends on that part.
    /// </summary>
    /// <remarks>
    /// A post 70 high with a block 45.39 high run into its side, and the post's top rim rounded 27.9: the round
    /// comes down the post's side to 42.1, lower than the block's top. There the post has no side: the block is
    /// joined on. Taking the whole ring away would cut a slit between the round and the block, a fifth of a
    /// millimetre wide at the top and 3.3 deep. What is wanted is what every CAD program makes: the block's top
    /// (and the rounds on its edges) carried on into the post until they meet the round.
    /// <para>
    /// So: the part of the body on the far side of the face's surface is cut off (for a post's side, all that lies
    /// outside the cylinder; for a flat face, all that stands on it). Its faces that lie on that surface are where
    /// it was joined on; they are moved into the body by a little more than the tool is deep there (OffsetFaces,
    /// which carries the faces round them on as their own surfaces). What comes out is taken from the tool.
    /// </para>
    /// <para>
    /// When nothing is joined on there (the face just ends: a step, a notch) the tool is left as it is; Run then
    /// finds that it took away less than its volume and says the round does not fit.
    /// </para>
    /// </remarks>
    /// <param name="wall">The face that stops short.</param>
    /// <param name="centre">The rim's centre.</param>
    /// <param name="axis">The rim's axis.</param>
    /// <param name="other">In the half-plane through the axis (x away from it, y along it), the direction in which the rim's other face leaves the rim: the body lies on that side of <paramref name="wall"/>.</param>
    /// <param name="deep">How far the joined-on part is carried into the body.</param>
    private static BrepShape HeldBack(BrepKernel k, BrepShape body, Shape tool, Face wall, Vec3d centre, Vec3d axis, Vec2d other, double deep, bool round)
    {
        double size = Bounds.Of(body).Size.Length, fine = 1e-7 * (1 + size);
        // Two directions square to the axis and to each other.
        var x = Vec3d.Cross(axis, Math.Abs(axis.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY).Normalized();
        var y = Vec3d.Cross(axis, x);
        Shape beyond;
        Func<Face, bool> joined;
        try
        {
            if (wall.Surface is CylinderSurface cylinder)
            {
                // All of space inside the cylinder, as far as the body goes; the body is inside it where the other
                // face leaves the rim towards the axis, and outside it where that face leaves away from the axis (the
                // rim of a hole).
                double r = cylinder.A.Length;
                var inside = k.Cylinder(new Frame3d(centre - axis * (2 * size), x, y), r, 4 * size);
                beyond = k.Boolean(other.X < 0 ? BooleanOp.Subtract : BooleanOp.Intersect, body, new[] { inside });
                joined = f => f.Surface is CylinderSurface c && Math.Abs(c.A.Length - r) <= fine && Vec3d.Cross(c.C.Normalized(), axis).Length <= 1e-9
                    && Vec3d.Cross(c.O - centre, axis).Length <= fine;
            }
            else
            {
                // All of space on the body's side of the flat face (the side the other face leaves the rim on).
                var corner = centre - x * (2 * size) - y * (2 * size) - (other.Y > 0 ? default : axis * (4 * size));
                beyond = k.Boolean(BooleanOp.Subtract, body, new[] { k.Box(new Frame3d(corner, x, y), 4 * size, 4 * size, 4 * size) });
                joined = f => f.Surface is PlaneSurface && f.Loops.SelectMany(l => l.Coedges).All(c => Math.Abs(Vec3d.Dot(c.Edge.V0.P - centre, axis)) <= fine && Math.Abs(Vec3d.Dot(c.Edge.V1.P - centre, axis)) <= fine);
            }
        }
        // (Nothing of the body on the far side at all.)
        catch (KernelException) { return (BrepShape)tool; }
        var faces = ((BrepShape)beyond).Faces.ToList();
        var at = Enumerable.Range(0, faces.Count).Where(i => joined(faces[i])).ToList();
        // Nothing joined on: the face just ends there.
        if (at.Count == 0) return (BrepShape)tool;
        Shape carried;
        try { carried = k.OffsetFaces(beyond, at, deep); }
        catch (KernelException why) { throw NotYet("a part joined onto the face beside the edge could not be carried on to meet the " + (round ? "round" : "cut") + " (" + why.Message.TrimEnd('.') + ")"); }
        var held = (BrepShape)k.Boolean(BooleanOp.Subtract, tool, new[] { carried });
        if (!held.Solids.Any()) throw DoesNotFit(round, "a face beside the edge is not wide enough for it");
        return held;
    }
}
