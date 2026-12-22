// A round (or a chamfer) along a curved edge of any shape, or along any edge that ends at a sharp corner, by rolling a ball along it.
//
// The fillets in Blend.cs are made of exact pieces: a cylinder along a straight edge, a piece of a ring round a
// circle. Along any other curved edge (the ellipse where a slanted face cuts a cylinder, the rim of a lofted body,
// the edge of a ball cut flat) the round has no such formula. It is what a ball of the fillet's radius sweeps out
// as it rolls along the edge touching both faces: where the ball touches each face it leaves a curve, and at every
// moment the round's cross-section is the arc of the ball's great circle from the one touching point to the other.
//
// How. The ball is put down at many places along the edge. At each, three things fix where its centre is: it is the
// radius away from one face, the radius away from the other, and in the plane square to the edge there; that is
// solved by Newton's method (each face's normal at the nearest point says which way the distance grows). The two
// nearest points are where the ball touches, and with the centre they give the arc exactly. The round is then the
// loft surface through those arcs (LoftSurface, of the kind that is carried from each arc to the next by its few
// neighbours only): exact at every one of them, and between them as near the true rolled surface as asked, since
// arcs are added, where they are needed and only there, until the surface passes within 2e-8 mm of balls put down
// a quarter and three quarters of the way between each two. (A spline edge bends unevenly: a few dozen arcs do for
// most of it, and for a short way at a knot, or where the edge ends and is carried on straight, they may have to
// be a hundred times closer together. The surface is told where the bend changes at a stroke, LoftSurface.Kinks,
// and works out its slopes on each side of such a place from that side alone.)
//
// The body is then changed directly, with no boolean: each of the two faces loses the strip between the edge and
// the curve where the ball touched it (its outline gets that curve in place of the edge), and the round goes in
// between the two curves. A face that closes on itself (a cylinder) has a seam ending on the old edge; it is cut
// back, or run on, to end on the new curve, and the new faces are divided there, so that every corner is a corner
// of all the faces that meet at it.
//
// Covered so far: a run of one or more edges between the same two faces, passing smoothly through the corners
// along it, where nothing else meets those corners but the two faces' own seams. The run may close on itself (the
// saddle where a hole crosses a round bar: one edge, or two where the bar's seam crosses it), or end at each end at
// a corner where other faces come in. There the ball is rolled on past the end, along the edge's curve carried
// on smoothly, until it is clear of those faces, and the round is cut off by them: the
// curve where round and face meet becomes the round's end and replaces the corner in the face's outline, and the
// face's edges with the run's two faces are cut back to it. (The face may be where the body ends, a cut
// face or the flat on a boss, and the round leaves the body through it; or a wall standing across the run, the
// flat wall of a D-shaped pocket at the end of its floor, and the round runs into the body behind it.) Picking
// any edge of a run rounds all of it.
//
// Ends over more faces than one. At a corner of three faces one other face comes in and the end is one curve on
// it. At the point of a pyramid two come in, and the round leaves through one and then the other: its end is a
// curve on each, meeting on the edge between the two, which is cut back to there. Nor does the end have to stay on
// the faces at the corner. The second of two rounds at such a point crosses the first, comes out through the first
// one's own end and runs on over the face that end lies on. So the end is followed wherever it goes: found at places
// across the round as the place where the surface leaves through the faces known so far; where such a place lies off
// its face (past one of the face's edges), the face on the far side of that edge is taken in and the end found
// again. Then every edge of the body the end crosses is cut back to the crossing, the edges left between two
// crossings on the cut-away side go altogether, and each face the end passes over gets its stretch of the end in
// the gap (see where the faces are rebuilt, at the foot of Run).
//
// Exact where it can be. Along a circle between two faces turned about the circle's own axis (flat and square to
// it, a cylinder, a cone) the ball's centre goes round that axis and the round is a piece of a ring; along a
// straight edge between flat faces it goes straight and the round is a piece of a cylinder. Those surfaces are
// then used as they are, in place of the loft through the arcs (RingSheet, RodSheet below), and everything else
// here goes on the same. Blend.cs makes these rounds itself where the edge is a whole circle or carries on
// smoothly into the next; they come here where an arc ends at a sharp corner (the round rim of a boss with a flat
// on it, the floor of a D-shaped pocket, the rim of a half hole at the edge of a plate), because running the
// round out through the face at the corner is this file's work.
//
// Two rounds at one corner. When the edge next round such a corner is rounded too (the flat's own edge on that
// boss), its round does not run out through a face but through the first round: the two cross each other, in a
// curve from the face both edges lie on (where the lines along which the two rounds leave that face cross) to the
// far side. This is done as the second round's end, with the first round for its third face (see RunsOut): the
// first round, made alone, ended on the flat in a curve of its own, and where both rounds leave the flat's wall
// neighbour at one height the crossing ends exactly at that curve's far corner and uses it up.
//
// Chains. A fillet is expected to follow its edge on through every corner where the next edge simply carries on:
// round the top of a plate whose outline is lines, arcs and splines joined smoothly, though each piece of the
// outline has a side face of its own. Such a chain is rolled as one round (Chain below): each edge of it lies
// between its own two faces, and at a corner where the run passes to a new face the ball touching the old pair of
// faces is the very ball touching the new pair (the new face is the old one carried on: a prism's flat side
// running into its curved side, the ball touching both on the line they share). The round is divided there, the
// edge between the two side faces is cut back to end where the ball touches it, and each side face gets its own
// stretch of the curve the ball leaves. Picking any edge of a chain rounds the whole chain.
//
// Corners the run turns. Round the mouth of a pocket the edges do not carry on into each other: at each sharp corner
// of the mouth two of them meet at an angle, both on the top face, and the pocket's upright inside edge comes up
// between the two walls. A ball rolled along the first edge touches the top and the first wall; at the corner that
// wall ends. Run out through the second wall there, as an end, the round would stop in a line across the corner
// (two rounds mitred, which is what OpenCascade makes of it). The ball does something else: with one point of it on
// the upright edge and still touching the top, it swings round that edge until it touches the second wall, and
// rolls on. What it sweeps in swinging joins the two rounds without a line anywhere. So where both edges at such a
// corner are picked, the run goes round it (Chain, Turn), with the swing as a stretch of its own between the two
// edges. Where the upright edge is straight and square to the top, the ball's point on it stays where it is and the
// swing is a piece of a ring whose tube reaches its own axis, coming to a point there; the straight stretches
// either side are pieces of cylinders, and the whole round is exact. Where that edge leans or is curved (the floor
// of a pocket with a round back, coming out through a flat side), the ball comes to it at one place and leaves it
// at another: each rolled stretch then ends not at the corner but where its touching point on the wall reaches the
// edge, a little before the corner or beyond it; the swing is a lofted surface like any other stretch, its side on
// the edge being the stretch of the edge the ball's point has gone along; and of the two walls, the one that
// reaches nearer the corner gets that stretch into its outline. Along that stretch the pocket's inside edge is
// still an edge, between that wall and the swing: it does not stop short but closes up, from its full angle where
// the second round takes over to nothing where the ball left the first wall. (The same the other way about. Round
// the foot of a block that stands on another the edges are inside ones and the upright edge between two of them
// is an outside one: the ball, outside the body now, swings round that edge resting on the lower block's top.)
// In a body with both kinds of run, those that turn no corner are rolled first (see BrepKernel.Blended): a run
// that turns often ends against one of the others, and crossing a round that is already there is the order that
// is worked out.
//
// Faces that end where the edge ends. To run a round out through the face at a corner the ball is rolled on past
// the corner, touching the two faces' surfaces beyond where the faces themselves stop. A plane or a cylinder goes
// on for ever; a spline pushed along a line does not go past the spline's ends, and for the ball it is carried on
// there straight: the spline by its tangent at the end, its side face by the flat that touches it there
// (Straightened, and Onward and Carried in Run). Straight, and not by the formula of the spline's last piece,
// because that formula is only good between the piece's own knots. Past the end it goes its own way, and for a
// sketched spline through a few points, which often leaves its corner at a shallow angle or in a tight bend, that
// way is to curl back within a few millimetres: the ball then never got clear of the face at the corner, or swept
// something no surface could follow. Carried on straight, edge and side face go on for ever like a line and a
// plane, and joined to the spline they are still smooth in direction; only the bend stops short at the end, and
// the round has a line across it there where its own bend changes (a kink in curvature, not in direction: nothing
// to see or feel). A round along such an edge alone is therefore the round of the spline with its two tangent rays
// for ends, and what it takes off the body has an exact figure, which SplineEndTests holds it to. (A spline with
// weights, or one whose knots are not gathered at its ends, is still carried on by its last piece; sketches make
// neither.) This is for a corner the spline leaves on the body's side of the neighbouring edge's line. A spline
// fitted through points often swings out past that line first: the corner then turns the other way, the upright
// edge under it is an inside edge, and the run has a corner to turn there (above), which it does where the
// neighbouring edge is picked too.
//
// Chamfers. The same machinery with a different cross-section (flat): at each place along the edge, not a ball's
// arc but the straight line between the two points, one on each face, that are the chamfer's size from the
// edge's point in the plane square to the edge. Where the faces are straight in that plane (the top and the
// upright sides of an extruded sketch) that is the usual chamfer, and two of them meet at a sharp corner in the
// usual mitre; where a face is curved in that plane the size is the straight distance to the edge. With two
// distances the point on the first face is the one distance from the edge and the point on the second the other.
// Along a straight edge between flat faces the chamfer is a piece of a plane and is made as one (SlabSheet).
//
// Not yet (refused; the combined kernel then lets OpenCascade do it): a run that ends at a corner it could turn,
// the edge round the corner not being picked (part of a pocket's mouth: an outside edge that ends where an inside
// edge comes up; and the edge of a fitted spline alone, where the spline has swung out past its corner); a corner to turn where more edges meet than the run's two and the one swung round, or an edge
// swung round at both its ends; a chamfer round such a corner (chamfers do not turn: where Blend has a form for the
// edges their flats meet in a line there, as before); two rounds that leave the
// face beside the corner at different heights (the top edge of a curved side and the upright edge at its end,
// rounded together); a chain that passes onto a face that only shares a tangent plane with the one before it and
// bends differently, next to a seam (elsewhere the ball is followed onto the next face where its touching point
// crosses the edge between the two, a little before the corner or after it); a round
// whose run-out is so long that it reaches the next corner of the face it runs out over (an edge that leaves its
// corner at 3 degrees, with a round of 2: the tail is as long as the plate); a round
// carried on in a later feature along the end of an earlier one of the same radius; two edges between the same two
// faces that meet at a kink. The result must pass the validity check, its faces may not pass through each other,
// and the ball must have touched each face inside the face all the way round.

using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

internal static class Rolling
{
    /// <summary>
    /// Said by a caller whose round came out with its last corner less closely made than the rest of it
    /// (BrepKernel.FlushCorners, RolledTrue): the arcs put in next to a round's end, to bring the surface's
    /// direction there to the rolled one's, are then put no closer together than a ten-thousandth of the stretch.
    /// Off as a rule (a millionth).
    /// </summary>
    /// <remarks>
    /// The surface leaves its last arc at a slope worked out from the arcs next to it, and where that slope is not
    /// the rolled surface's to a third of a millionth of a radian an arc is put in half way to the next, again and
    /// again. Each ball is where it should be to a ten-thousand-millionth of a millimetre or so, and a slope taken
    /// from arcs three millionths of a millimetre apart is then good to no more than a few hundred-thousandths of
    /// a radian: at some radii the arcs crowded in to the limit and the direction at the end got worse for it, not
    /// better (the ball its own normal points to there was 0.00002 to 0.00006 mm out, on the inside round of a
    /// corner on a cone at radii 0.4 to 0.6). Kept a ten-thousandth of the stretch apart, the same corners are
    /// right to under 0.00001. Only said after the round as made before has been measured and found out, so a
    /// round that was made before has the arcs it had.
    /// </remarks>
    [ThreadStatic] internal static bool EndsApart;

    /// <summary>
    /// Said by a caller that lets the ball carry on from a ring onto the side the ring runs into (the third way of
    /// BrepKernel.OnARoundSide): a ball on a face lent by the neighbouring edge is then held against the ball on
    /// the edge's own faces at the same place, and looked for again from there if it is far from it. See where it
    /// is asked, in the putting of a ball. Off as a rule, so that every round made before is made as it was.
    /// </summary>
    [ThreadStatic] internal static bool LentBesideOwn;

    /// <summary>
    /// Said for the second go of a boss part of which was picked (BrepKernel.RoundABoss): a round that stops with a
    /// flat end where the edge beyond was not picked (see End.Stops) may do so where its faces are not flat (see
    /// End.Open). Without it such a stop is refused, as it always was: every other round is made as it was.
    /// </summary>
    [ThreadStatic] internal static bool StopsOnRound;

    private static KernelException NotYet(string why) => new("The Tarazed kernel cannot round here yet: " + why + ".");

    /// <summary>
    /// Set on a refusal in the words of something this kernel cannot do yet, where what was found is in truth
    /// that the round does not fit: a round all the way round a closed run (which has no end where it could pass
    /// over onto another face) that leaves a face beside it with an outline crossing itself. The words are left
    /// as they are here, because the ways a round is made that are turned to after this one go by them; whoever
    /// answers for the whole of what was asked says it as it is (see BrepKernel.Fillet).
    /// </summary>
    internal const string NoRoom = "TarazedCad.Rolling.NoRoom";

    /// <summary>
    /// Said, and nothing else done, by <see cref="Rolled"/> while <see cref="EndsAlone"/> is asking: the run was
    /// taken as far as the test of its open ends (nothing fitted, nothing cut), and this is how that came out.
    /// </summary>
    private sealed class EndsTried : Exception
    {
        /// <summary>The corner at which the ball, rolled on past the end of the run, does not come clear; null where it does at both ends.</summary>
        public Vertex? NotClearAt;
    }
    [ThreadStatic] private static bool _onlyTheEnds;
    /// <summary>
    /// Whether a face at an open end that the round's end takes away whole, edge on edge, goes with it: the end's
    /// curve over it lies along one of its own edges, from corner to corner (a wall cut square to the edge, which
    /// is the chamfer's own cross-section: see BrepKernel.PatchedCorners). The round's face then takes that edge
    /// for its side there, and the wall is gone; else it would be left as a face of no width. Set only by that
    /// way, so that nothing made before is made another way.
    /// </summary>
    [ThreadStatic] internal static bool WallsTakenWhole;
    /// <summary>
    /// The surfaces of the patches a corner was cut back (or filled up) to, by BrepKernel.PatchedCorners. An edge
    /// whose run ends on one of them is rolled, whatever its kind: its chamfer has to end on the patch, and only the
    /// rolled chamfer finds where it meets a surface of any kind there (an exact tool runs on past a corner only where
    /// every edge there is of one kind). Set only by that way, so that nothing made before is made another way.
    /// </summary>
    [ThreadStatic] internal static List<Surface>? Patches;

    /// <summary>Whether an edge's run ends on one of <see cref="Patches"/>: one of its ends is a corner of such a face.</summary>
    internal static bool EndsOnPatch(BrepShape shape, Edge e)
    {
        if (Patches is not { Count: > 0 } patches) return false;
        var ends = Run(shape, e) is { } run && !run.Closed ? new[] { run.Links[0].From, run.Links[^1].Forward ? run.Links[^1].E.V1 : run.Links[^1].E.V0 } : new[] { e.V0, e.V1 };
        return shape.Faces.Any(f => patches.Any(p => ReferenceEquals(p, f.Surface)) && f.Loops.Any(l => l.Coedges.Any(c => ends.Any(v => ReferenceEquals(c.Start, v)))));
    }

    /// <summary>
    /// Whether a round of this radius along an edge's run, taken by itself on the body as it is, can end where
    /// the run ends by running out through the face across each open end: the ball, rolled on past the corner,
    /// comes clear of that face (see RunOut). True, and no corner; false, and the corner where it does not;
    /// null where the question does not come up (the run is refused for something else before that, or closes).
    ///
    /// Costs what a refusal costs and less: the run is laid out and the ball rolled past its ends; no surface is
    /// fitted and nothing is cut. It is asked only to say truthfully why a round was refused (BrepKernel.Fillet).
    /// </summary>
    internal static (bool Ends, Vertex? At)? EndsAlone(BrepKernel k, BrepShape shape, Edge e, double r, Func<Edge, bool>? known, Func<Edge, bool>? picked)
    {
        bool was = _onlyTheEnds;
        _onlyTheEnds = true;
        try { Rolled(k, shape, e, r, null, known, false, null, picked, false, 0, 0); return null; }
        catch (EndsTried tried) { return (tried.NotClearAt == null, tried.NotClearAt); }
        catch (KernelException) { return null; }
        finally { _onlyTheEnds = was; }
    }
    private static KernelException DoesNotFit(string why) => new($"The fillet does not fit: {why}.");

    /// <summary>
    /// The surfaces of rounds that were found to fold over on themselves between their two sides (see where a
    /// round's surface is made); read and cleared by BrepKernel.Fillet. (v155.) The run that found one goes on
    /// as it always did. If the body the round ends with has a face on such a surface, the round is refused in
    /// <see cref="FoldsOverWords"/>: until now such a body was handed out. If it has not (that run came to
    /// nothing further on and the body was made another way, or the round is refused for something else, in
    /// the words it always had), the fold has nothing to say. So nothing is made or refused differently from
    /// before except a body with a folded round in it.
    /// </summary>
    [ThreadStatic] internal static List<Surface>? Folded;

    /// <summary>What a round is refused with whose body has a face found out by <see cref="Folded"/>.</summary>
    internal const string FoldsOverWords = "The fillet does not fit: the ball's path bends more tightly than the ball is round, and the round would fold over on itself.";



    /// <summary>The ball at one place along the edge: where, its centre, and where it touches each face (with the (u, v) there).</summary>
    /// <param name="Flat">A chamfer's cross-section instead: no ball, just the straight cut from A to B (see Run's flat).</param>
    private sealed record Ball(double T, Vec3d C, Vec3d A, Vec3d B, Vec2d UvA, Vec2d UvB, bool Flat = false)
    {
        /// <summary>
        /// Set on the ball at the very end of a round that narrows to a point there (see End.Fades): its two
        /// touching points are one and the same, so its arc has no width, and no plane of its own either. This is
        /// the direction the arc had just before it closed up, from the first side to the second.
        /// </summary>
        public Vec3d? Side { get; init; }

        /// <summary>
        /// The cross-section of the round there: the arc about the centre from the one touching point to the other,
        /// and its angle. Of a chamfer: the straight line from the one point to the other, its parameter running
        /// from 0 to 1.
        /// </summary>
        public (Curve3 Arc, double Angle) Section()
        {
            if (Flat) return (new Line3(A, B - A), 1);
            Vec3d x = A - C, w = B - C;
            double r = x.Length;
            if (Side is { } side) return (new Ellipse3(C, x, side * r), 0);
            var y = (w - x * (Vec3d.Dot(x, w) / (r * r))).Normalized() * r;
            return (new Ellipse3(C, x, y), Math.Atan2(Vec3d.Cross(x, w).Length, Vec3d.Dot(x, w)));
        }
    }

    /// <summary>
    /// One edge of the run the ball rolls along: which way it is run, the two faces it lies between (the first and
    /// the second side of the run; they may change from one edge of a run to the next, see Chain), where it lies on
    /// each, and where along the run it starts.
    /// </summary>
    private sealed record Link(Edge E, bool Forward, Face A, Face B, Coedge OnA, Coedge OnB, double Start)
    {
        /// <summary>
        /// The stretch of the edge's own parameter the ball is rolled along: the whole edge, unless the run turns a
        /// corner at one of its ends (see <see cref="Turn"/>), which takes a little off there or puts a little on.
        /// </summary>
        public double Lo { get; init; } = E.T0;
        public double Hi { get; init; } = E.T1;
        /// <summary>Set for a link that is no edge of the run at all but the ball's swing round a corner between two of them.</summary>
        public Turn? Pivot { get; init; }
        /// <summary>Set for a link that takes a chamfer across the foot of another chamfer (see <see cref="Rolling.Bridge"/>). Its edge is that foot.</summary>
        public Bridge? Bridge { get; init; }
        public double Length => Pivot != null ? Pivot.Angle : Hi - Lo;
        public Vertex From => Forward ? E.V0 : E.V1;
        /// <summary>The edge's own parameter a distance into the link.</summary>
        public double T(double into) => Forward ? Lo + into : Hi - into;
        /// <summary>
        /// Set for a place along the edge where the ball touches, on the first side (or the second), not the edge's
        /// own face but the face beside the next edge of the run or the one before (A or B is then that face): the
        /// edge's own face there, and about where on the other one the ball touches. See Rolled, at Meeting.
        /// </summary>
        public (Face Own, Vec2d Near)? LentA { get; init; }
        public (Face Own, Vec2d Near)? LentB { get; init; }
        /// <summary>
        /// Set for a link that is the edge beyond a stop, which was not picked: none of it is rolled (the link has
        /// no length and stands at the corner), and the edge stays in the body whole. It is in the run so that the
        /// run can pass onto its face before the stop: see <see cref="End.Landed"/>.
        /// </summary>
        public bool Beyond { get; init; }
    }

    /// <summary>
    /// A corner the run turns. Two edges of the run meet there at an angle, both on one face (the common face) and
    /// each with another face on its far side; those two other faces meet in a third edge that comes up to the
    /// corner bent the other way (round the mouth of a pocket: the top face is the common one, the two walls the
    /// others, and the pocket's upright inside edge the third). A ball rolled along the first edge touches the
    /// common face and the first wall. At the corner the wall ends at the third edge. The ball cannot go on along
    /// the wall, and it is not yet touching the second wall: it swings round the third edge, still touching the
    /// common face, with one point of it on that edge, until it comes to touch the second wall, and rolls on along
    /// the second edge. What it sweeps while it swings is the piece of the round that takes the run round the
    /// corner without a crease: where the third edge is straight and square to the common face, a piece of a ring
    /// whose tube reaches its own axis, coming to a point on that edge.
    /// </summary>
    private sealed class Turn
    {
        public required Vertex Corner;
        /// <summary>The third edge, which the ball swings round (the rim of the two faces that end there).</summary>
        public required Edge Rim;
        /// <summary>Whether the rim is on the run's second side (the common face then being its first).</summary>
        public required bool RimIsB;
        public required Face Common;
        /// <summary>How far the ball swings (the angle between the directions from the rim to its centre at the start and at the end).</summary>
        public double Angle = 1;
        /// <summary>From the rim to the ball's centre, at the start of the swing and at its end.</summary>
        public Vec3d N1, N2;
        /// <summary>The rim's own parameter where the ball touches it, at the start and at the end.</summary>
        public double Tau1, Tau2;
        /// <summary>Where the ball touches the common face at the start (to look from).</summary>
        public Vec2d Uv;
        /// <summary>The ball touches the rim at one place all through the swing (the rim square to the common face there).</summary>
        public bool Pole => Math.Abs(Tau2 - Tau1) <= 1e-9 * (Rim.T1 - Rim.T0);
    }

    /// <summary>
    /// How a chamfer gets round a corner where its two edges meet an edge bent the other way that was chamfered
    /// first (the foot of a block standing on a curved floor, all round the block, after the block's upright edges:
    /// two inside edges along the floor and the upright outside edge between them). The upright edge's chamfer has
    /// cut the corner off: where the corner was there is now that chamfer's own foot on the floor, a short edge
    /// from the one floor edge to the other, with the chamfer's two side lines going up from its ends.
    ///
    /// The run comes along the first floor edge with its cut square to the edge, one end on the block's side, the
    /// other on the floor. It leaves that edge where the cut's end on the block's side reaches the upright
    /// chamfer's side line (the block's side ends there), and it joins the second floor edge where the cut there
    /// has its end on the chamfer's other side line. Between the two the cut is carried straight across: its upper
    /// end over the upright chamfer's face, its lower end over the floor, each along the line from where it was to
    /// where it has to be that is straight in that face's own measure (its u and v: on a flat face a straight
    /// line, round a cone a line that climbs evenly as it turns), a like part of the way along both. What it
    /// sweeps is the four-sided patch that joins the two chamfers under the third. OpenCascade draws the patch's
    /// upper and lower sides the same way. (Where the three faces are flat and square to one another the patch is
    /// the flat facet through the corner that Blend makes.)
    /// </summary>
    private sealed class Bridge
    {
        /// <summary>Whether the other chamfer's face is on the run's second side (the face the edges share then being on its first).</summary>
        public required bool FootIsB;
        /// <summary>The cut the run leaves the edge before with, and the one it joins the edge after with: where its end on each side is on that side's face here (u, v), and the edge's own point.</summary>
        public Vec2d A1, B1, A2, B2;
        public Vec3d P1, P2;
    }

    /// <summary>
    /// One stretch of the round as a piece of surface. Whatever it is made of, the rest of this file speaks to it in
    /// the same two numbers: across, 0 on the first face's side to 1 on the second's (round the ball's arc, by
    /// angle), and along, 0 at the stretch's start to 1 at its end.
    /// </summary>
    private abstract class Sheet
    {
        public abstract Surface S { get; }
        /// <summary>The surface's own (u, v) at a place given as (across, along).</summary>
        public abstract Vec2d Own(double across, double along);
        /// <summary>The other way: (across, along) of the surface's own (u, v).</summary>
        public abstract Vec2d Place(Vec2d uv);
        public Vec3d At(double across, double along) { var uv = Own(across, along); return S.At(uv.X, uv.Y); }
        public Vec3d Normal(double across, double along) { var uv = Own(across, along); return S.Normal(uv.X, uv.Y); }
        /// <summary>The place nearest a point, looked for from a place near it.</summary>
        public Vec2d Find(Vec3d p, double across, double along) => Place(S.Inverse(p, Own(across, along)));
        /// <summary>The line down one side of the sheet (across = 0, or 1 for the second), as a curve. Null where that side is a single point (the pole of a ring that reaches its own axis).</summary>
        public abstract Curve3? Side(bool second);
        /// <summary>That curve's own parameter at a place along the sheet.</summary>
        public abstract double SideAt(double along);
        /// <summary>An edge down one side, as it lies on the sheet.</summary>
        public abstract Coedge OnSide(Edge e, bool forward, bool second);
        /// <summary>The ball's arc at the sheet's start or end (the edge's parameter is the angle from the first face's side), as it lies on the sheet.</summary>
        /// <param name="whole">The whole arc's angle, where the edge is only a part of the arc (0: the edge is all of it).</param>
        public abstract Coedge OnArc(Edge arc, bool forward, bool atEnd, double whole = 0);
    }

    /// <summary>A stretch made as the loft surface through the ball's arcs: its (u, v) are (across, along) themselves.</summary>
    private sealed class LoftSheet : Sheet
    {
        private readonly LoftSurface _loft;
        public LoftSheet(LoftSurface loft) { _loft = loft; }
        public override Surface S => _loft;
        public override Vec2d Own(double across, double along) => new(across, along);
        public override Vec2d Place(Vec2d uv) => uv;
        public override Curve3? Side(bool second) => _loft.LineAlongV(second ? 1 : 0);
        public override double SideAt(double along) => along;
        public override Coedge OnSide(Edge e, bool forward, bool second) => Make.Iso(e, forward, false, second ? 1 : 0);
        public override Coedge OnArc(Edge arc, bool forward, bool atEnd, double whole = 0) => Make.Iso(arc, forward, true, atEnd ? 1 : 0, 1 / (whole > 0 ? whole : arc.T1 - arc.T0));
    }

    /// <summary>
    /// A stretch that is exactly a piece of a ring (a torus): the ball's centre goes round an axis, which it does
    /// along a circle between two faces that are themselves turned about that axis. The ring's u is the angle about
    /// the axis, counted from where the whole run starts; its v the angle round the tube.
    /// </summary>
    private sealed class RingSheet : Sheet
    {
        private readonly TorusSurface _ring;
        // The stretch: u from _u0 to _u1; across it, v from _vA (the first face's side) to _vB.
        private readonly double _u0, _u1, _vA, _vB;
        public RingSheet(TorusSurface ring, double u0, double u1, double vA, double vB) { _ring = ring; _u0 = u0; _u1 = u1; _vA = vA; _vB = vB; }
        public override Surface S => _ring;
        public override Vec2d Own(double across, double along) => new(_u0 + along * (_u1 - _u0), _vA + across * (_vB - _vA));
        public override Vec2d Place(Vec2d uv) => new((uv.Y - _vA) / (_vB - _vA), (uv.X - _u0) / (_u1 - _u0));
        // A line of constant v on a ring is a circle about its axis; the circle's parameter is u itself.
        public override Curve3? Side(bool second)
        {
            double v = second ? _vB : _vA, rho = _ring.R + _ring.Rt * Math.Cos(v);
            // (On the ring's own axis: no circle, a point.)
            if (Math.Abs(rho) <= 1e-12 * (Math.Abs(_ring.R) + _ring.Rt)) return null;
            return new Ellipse3(_ring.O + _ring.C * (_ring.Rt * Math.Sin(v)), _ring.A * rho, _ring.B * rho);
        }
        public override double SideAt(double along) => _u0 + along * (_u1 - _u0);
        public override Coedge OnSide(Edge e, bool forward, bool second) => Make.Iso(e, forward, true, second ? _vB : _vA);
        // The arc runs round the tube at one u: v goes from _vA to _vB while the arc's own angle goes from 0 to its end.
        public override Coedge OnArc(Edge arc, bool forward, bool atEnd, double whole = 0) => Make.Iso(arc, forward, false, atEnd ? _u1 : _u0, (_vB - _vA) / (whole > 0 ? whole : arc.T1 - arc.T0), _vA);
    }

    /// <summary>
    /// A stretch that is exactly a piece of a cylinder: the ball's centre goes straight, which it does along a
    /// straight edge between two flat faces (or a flat face and a cylinder lying along the edge). The cylinder's
    /// u is the angle round it, counted from the first face's side; its v the distance along, from where the whole
    /// run starts.
    /// </summary>
    private sealed class RodSheet : Sheet
    {
        private readonly CylinderSurface _rod;
        private readonly double _v0, _v1, _uB;
        public RodSheet(CylinderSurface rod, double v0, double v1, double uB) { _rod = rod; _v0 = v0; _v1 = v1; _uB = uB; }
        public override Surface S => _rod;
        public override Vec2d Own(double across, double along) => new(across * _uB, _v0 + along * (_v1 - _v0));
        public override Vec2d Place(Vec2d uv) => new(uv.X / _uB, (uv.Y - _v0) / (_v1 - _v0));
        // A line of constant u on a cylinder is straight; its parameter is v itself.
        public override Curve3? Side(bool second)
        {
            double u = second ? _uB : 0;
            return new Line3(_rod.O + _rod.A * Math.Cos(u) + _rod.B * Math.Sin(u), _rod.C);
        }
        public override double SideAt(double along) => _v0 + along * (_v1 - _v0);
        public override Coedge OnSide(Edge e, bool forward, bool second) => Make.Iso(e, forward, false, second ? _uB : 0);
        public override Coedge OnArc(Edge arc, bool forward, bool atEnd, double whole = 0) => Make.Iso(arc, forward, true, atEnd ? _v1 : _v0, _uB / (whole > 0 ? whole : arc.T1 - arc.T0));
    }

    /// <summary>
    /// A stretch that is exactly flat: the chamfer along a straight edge between two flat faces. The plane's u runs
    /// across, 0 on the first face's side to 1 on the second's; its v is the distance along, from where the whole
    /// run starts.
    /// </summary>
    private sealed class SlabSheet : Sheet
    {
        private readonly PlaneSurface _plane;
        private readonly double _v0, _v1;
        public SlabSheet(PlaneSurface plane, double v0, double v1) { _plane = plane; _v0 = v0; _v1 = v1; }
        public override Surface S => _plane;
        public override Vec2d Own(double across, double along) => new(across, _v0 + along * (_v1 - _v0));
        public override Vec2d Place(Vec2d uv) => new(uv.X, (uv.Y - _v0) / (_v1 - _v0));
        // A line of constant u on the plane is straight; its parameter is v itself.
        public override Curve3? Side(bool second) => new Line3(_plane.O + _plane.X * (second ? 1 : 0), _plane.Y);
        public override double SideAt(double along) => _v0 + along * (_v1 - _v0);
        public override Coedge OnSide(Edge e, bool forward, bool second) => Make.Iso(e, forward, false, second ? 1 : 0);
        // (The cut across runs from 0 to 1, as u does.)
        public override Coedge OnArc(Edge arc, bool forward, bool atEnd, double whole = 0) => Make.Iso(arc, forward, true, atEnd ? _v1 : _v0, 1 / (whole > 0 ? whole : arc.T1 - arc.T0));
    }

    /// <summary>
    /// A spline with a straight piece put on at each end, along its direction there and at the speed it has there
    /// (so that its parameter runs on evenly past the old ends): the same curve between its old ends, to the last
    /// digit. Null for a spline that has weights or does not start and end at its first and last poles.
    /// </summary>
    /// <param name="reach">How long each straight piece is.</param>
    internal static BSpline3? Straightened(BSpline3 c, double reach)
    {
        int p = c.Degree, n = c.Poles.Length;
        if (c.Weights != null || p < 1) return null;
        for (int i = 1; i <= p; i++)
            if (c.Knots[i] != c.Knots[0] || c.Knots[n + i] != c.Knots[n]) return null;
        double a = c.First, b = c.Last;
        Vec3d d0 = c.Deriv(a), d1 = c.Deriv(b);
        if (!(d0.Length > 1e-12 * reach) || !(d1.Length > 1e-12 * reach)) return null;
        double before = reach / d0.Length, after = reach / d1.Length;
        // A straight piece of a spline of degree p: p + 1 poles evenly along it. The knot where it joins the curve
        // is p deep, which leaves the curve's own pieces as they were.
        var knots = new List<double>();
        for (int i = 0; i <= p; i++) knots.Add(a - before);
        for (int i = 0; i < p; i++) knots.Add(a);
        for (int i = p + 1; i < n; i++) knots.Add(c.Knots[i]);
        for (int i = 0; i < p; i++) knots.Add(b);
        for (int i = 0; i <= p; i++) knots.Add(b + after);
        var poles = new List<Vec3d>();
        for (int k = p; k >= 1; k--) poles.Add(c.Poles[0] - d0 * (before * k / p));
        poles.AddRange(c.Poles);
        for (int k = 1; k <= p; k++) poles.Add(c.Poles[n - 1] + d1 * (after * k / p));
        return new BSpline3(p, knots.ToArray(), poles.ToArray());
    }

    /// <summary>
    /// Whether a face's outline crosses itself: two sides of it (of one loop or of two), not next to each other,
    /// that cut clean through each other in the face's own (u, v). Curved sides are taken as rows of short chords.
    /// </summary>
    internal static bool CrossesItself(Face f)
    {
        var sides = new List<(Vec2d A, Vec2d B, int Loop, int At, int Of)>();
        for (int l = 0; l < f.Loops.Count; l++)
        {
            var polygon = PlaneSplit.Polygon(f.Loops[l]);
            for (int i = 0; i < polygon.Count; i++) sides.Add((polygon[i].A, polygon[i].B, l, i, polygon.Count));
        }
        // (Sorted by where each side starts in u, so that only sides whose spans in u overlap are compared.)
        sides.Sort((x, y) => Math.Min(x.A.X, x.B.X).CompareTo(Math.Min(y.A.X, y.B.X)));
        for (int i = 0; i < sides.Count; i++)
        {
            var p = sides[i];
            double right = Math.Max(p.A.X, p.B.X);
            Vec2d d = p.B - p.A;
            for (int j = i + 1; j < sides.Count && Math.Min(sides[j].A.X, sides[j].B.X) <= right; j++)
            {
                var q = sides[j];
                // (Not sides that follow one another, or all but: they share a corner, and round a sharp bend two
                // chords next but one may just touch.)
                if (p.Loop == q.Loop) { int apart = Math.Abs(p.At - q.At); if (Math.Min(apart, p.Of - apart) <= 2) continue; }
                Vec2d e = q.B - q.A;
                double det = Vec2d.Cross(d, e);
                if (Math.Abs(det) <= 1e-12 * d.Length * e.Length) continue;
                double s = Vec2d.Cross(q.A - p.A, e) / det, t = Vec2d.Cross(q.A - p.A, d) / det;
                if (s > 1e-6 && s < 1 - 1e-6 && t > 1e-6 && t < 1 - 1e-6) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// How far on in u, and in v, a surface comes round to the same place (nothing where it does not): a turn of a
    /// cylinder, a ball or a ring; the whole length of a closed spline that was pulled out straight into a face.
    /// </summary>
    private static (double U, double V) RoundIn(Surface s) =>
        (s.UPeriod > 0 ? s.UPeriod : s is ExtrusionSurface { Basis: BSpline3 { ComesRound: true } ring } ? ring.Last - ring.First : 0, s.VPeriod > 0 ? s.VPeriod : 0);

    internal static List<(Face F, Coedge C)> Between(BrepShape shape, Edge e) =>
        shape.Faces.SelectMany(f => f.Loops.SelectMany(l => l.Coedges).Where(c => ReferenceEquals(c.Edge, e)).Select(c => (f, c))).ToList();

    /// <summary>
    /// The run of edges an edge belongs to: from edge to edge between the same two faces, either round to where it
    /// began (closed) or from one corner where a third face comes in to another. Null when the edge does not lie
    /// between two faces.
    /// </summary>
    private static (List<Link> Links, bool Closed)? Run(BrepShape shape, Edge e)
    {
        var between = Between(shape, e);
        if (e.IsDegenerate || e.Curve == null || between.Count != 2 || ReferenceEquals(between[0].F, between[1].F)) return null;
        Face fa = between[0].F, fb = between[1].F;
        Coedge? On(Face f, Edge x) => f.Loops.SelectMany(l => l.Coedges).FirstOrDefault(c => ReferenceEquals(c.Edge, x));
        // The edges both faces have (a face's own seam is not one of them).
        var shared = fa.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).Where(x => !x.IsDegenerate && x.Curve != null && On(fb, x) != null && fa.Loops.SelectMany(l => l.Coedges).Count(c => ReferenceEquals(c.Edge, x)) == 1).Distinct().ToList();
        // From the edge onwards to where the run ends or closes, then (if it did not close) back from the edge
        // the other way; an edge is run forwards when it leaves the corner the run arrived at by its own start.
        var onward = new List<(Edge E, bool Forward)> { (e, true) };
        bool closed = false;
        foreach (bool ahead in new[] { true, false })
        {
            Edge edge = e;
            var end = ahead ? e.V1 : e.V0;
            for (int guard = 0; guard <= shared.Count && !closed; guard++)
            {
                if (ahead && ReferenceEquals(end, e.V0)) { closed = true; break; }
                var next = shared.Where(x => !ReferenceEquals(x, edge) && (ReferenceEquals(x.V0, end) || ReferenceEquals(x.V1, end)) && onward.All(l => !ReferenceEquals(l.E, x))).ToList();
                if (next.Count != 1) break;
                edge = next[0];
                bool leavesByStart = ReferenceEquals(edge.V0, end);
                if (ahead) onward.Add((edge, leavesByStart)); else onward.Insert(0, (edge, !leavesByStart));
                end = leavesByStart ? edge.V1 : edge.V0;
            }
            if (closed) break;
        }
        var links = new List<Link>();
        double at = 0;
        foreach (var (edge, forward) in onward) { links.Add(new Link(edge, forward, fa, fb, On(fa, edge)!, On(fb, edge)!, at)); at += edge.T1 - edge.T0; }
        return (links, closed);
    }

    /// <summary>
    /// The chain of edges an edge belongs to, as a fillet is expected to follow it: on through every corner where
    /// the next edge simply carries on (no bend, the faces beside it standing as the faces beside this one: the same
    /// face, or the next face running smoothly out of it), whatever faces it then lies between. The top edge of a
    /// plate with a rounded outline is one chain all the way round, though every piece of the outline has a side
    /// face of its own. (Where there is a choice, an edge between the same two faces is followed first, as Run does.)
    /// </summary>
    /// <param name="known">If given: the chain passes only along edges this says yes to (see <see cref="Run(BrepKernel, BrepShape, Edge, double, Dictionary{Edge, Edge}?, Func{Edge, bool}?)"/>).</param>
    /// <param name="picked">
    /// If given: which edges were picked to be rounded. The chain then also turns corners (see <see cref="Turn"/>)
    /// from one picked edge to the next. (An edge that merely carries on takes the round with it whether picked or
    /// not; an edge round a corner does so only if it was asked for.)
    /// </param>
    /// <param name="bridged">
    /// If given (for a chamfer): which edges are the foot of a chamfer made before, across which the run is carried
    /// from the edge on one side of it to the edge on the other (see <see cref="Bridge"/>).
    /// </param>
    private static (List<Link> Links, bool Closed)? Chain(BrepShape shape, Edge e, Func<Edge, bool>? known = null, Func<Edge, bool>? picked = null, Func<Edge, bool>? bridged = null)
    {
        var uses = new Dictionary<Edge, List<(Face F, Coedge C)>>(ReferenceEqualityComparer.Instance);
        List<(Face F, Coedge C)> Uses(Edge x) => uses.TryGetValue(x, out var have) ? have : uses[x] = Between(shape, x);
        bool Proper(Edge x) => !x.IsDegenerate && x.Curve != null && Uses(x).Count == 2 && !ReferenceEquals(Uses(x)[0].F, Uses(x)[1].F);
        if (!Proper(e)) return null;
        var all = shape.Edges();
        // The face's outward direction at a corner of one of its edges.
        Vec3d Out(Face f, Edge x, Vertex corner)
        {
            var uv = Uses(x).First(u => ReferenceEquals(u.F, f)).C.Pcurve.At(ReferenceEquals(x.V0, corner) ? x.T0 : x.T1);
            return f.Outward(uv.X, uv.Y).Normalized();
        }
        var onward = new List<(Edge E, bool Forward, Face A, Face B)> { (e, true, Uses(e)[0].F, Uses(e)[1].F) };
        bool closed = false;
        // The feet the chain is carried across, each with the face of the chamfer it is the foot of.
        var feet = new Dictionary<Edge, Face>(ReferenceEqualityComparer.Instance);
        // The way on from an edge across a foot, or from a foot: at a corner of three edges, the next edge lies on
        // one of this edge's two faces (the face the run keeps, on the same side) and the third edge there lies
        // between the two faces that change places. Onto a foot from an edge that is none, and off a foot onto an
        // edge that is none.
        (Edge Next, Face A, Face B)? Across(Edge edge, Face a, Face b, Vertex end)
        {
            if (bridged == null) return null;
            var here = all.Where(x => (ReferenceEquals(x.V0, end) || ReferenceEquals(x.V1, end)) && !x.IsDegenerate).ToList();
            if (here.Count != 3 || !here.All(Proper) || !here.Any(x => ReferenceEquals(x, edge))) return null;
            bool onFoot = feet.ContainsKey(edge);
            foreach (var x in here)
            {
                if (ReferenceEquals(x, edge) || bridged(x) == onFoot || onward.Any(l => !ReferenceEquals(l.E, e) && ReferenceEquals(l.E, x))) continue;
                var third = here.First(y => !ReferenceEquals(y, edge) && !ReferenceEquals(y, x));
                if (bridged(third)) return null;
                bool keepsA = Uses(x).Any(u => ReferenceEquals(u.F, a)), keepsB = Uses(x).Any(u => ReferenceEquals(u.F, b));
                if (keepsA == keepsB) continue;
                Face kept = keepsA ? a : b, left = keepsA ? b : a, come = Uses(x).Select(u => u.F).First(f => !ReferenceEquals(f, kept));
                // (Off a foot the face left is the other chamfer's; onto one, the face come to is.)
                if (onFoot && !ReferenceEquals(left, feet[edge])) continue;
                if (!Uses(third).Any(u => ReferenceEquals(u.F, left)) || !Uses(third).Any(u => ReferenceEquals(u.F, come))) continue;
                if (!onFoot && !ReferenceEquals(x, e)) feet[x] = come;
                return (x, keepsA ? a : come, keepsA ? come : b);
            }
            return null;
        }
        var turns = new List<(Edge One, Edge Other, Edge Rim, Vertex Corner)>();
        // Whether the run can turn the corner from one edge to another: both on one face, the faces on their far
        // sides meeting in the corner's one other edge, which is bent the other way than these two and was not
        // itself picked. Gives that third edge.
        Edge? TurnsTo(Edge from, Edge to, Vertex corner)
        {
            if (picked == null || !picked(to) || !picked(from) || ReferenceEquals(from, to)) return null;
            var here = all.Where(x => (ReferenceEquals(x.V0, corner) || ReferenceEquals(x.V1, corner)) && !x.IsDegenerate).ToList();
            if (here.Count != 3 || !here.All(Proper)) return null;
            var rim = here.First(x => !ReferenceEquals(x, from) && !ReferenceEquals(x, to));
            if (picked(rim)) return null;
            var common = Uses(from).Select(u => u.F).Where(f => Uses(to).Any(u => ReferenceEquals(u.F, f))).ToList();
            if (common.Count != 1) return null;
            Face before = Uses(from).Select(u => u.F).First(f => !ReferenceEquals(f, common[0])), after = Uses(to).Select(u => u.F).First(f => !ReferenceEquals(f, common[0]));
            if (!Uses(rim).Any(u => ReferenceEquals(u.F, before)) || !Uses(rim).Any(u => ReferenceEquals(u.F, after))) return null;
            bool? Kind(Edge x)
            {
                try { return Blend.Corner(x, Uses(x), ReferenceEquals(x.V0, corner) ? x.T0 : x.T1).Convex; }
                catch (KernelException) { return null; }
            }
            bool? kind = Kind(from);
            return kind != null && Kind(to) == kind && Kind(rim) == !kind ? rim : null;
        }
        foreach (bool ahead in new[] { true, false })
        {
            var (edge, _, a, b) = onward[0];
            var end = ahead ? e.V1 : e.V0;
            for (int guard = 0; guard <= all.Count && !closed; guard++)
            {
                if (ahead && ReferenceEquals(end, e.V0))
                {
                    // Back where it began: closed, if it comes in there as it went out (else it has two ends at one corner).
                    closed = ReferenceEquals(edge, e) || Blend.CarriesOn(edge, e, end, uses) || (ReferenceEquals(a, onward[0].A) && ReferenceEquals(b, onward[0].B));
                    // (Or turns the corner there into the edge it began with.)
                    if (!closed && onward.Count > 2 && TurnsTo(edge, e, end) is { } last) { turns.Add((edge, e, last, end)); closed = true; }
                    // (Or comes off a foot there onto the edge it began with.)
                    if (!closed && onward.Count > 2 && feet.ContainsKey(edge) && Across(edge, a, b, end) is { } back && ReferenceEquals(back.Next, e) && ReferenceEquals(back.A, onward[0].A) && ReferenceEquals(back.B, onward[0].B)) closed = true;
                    break;
                }
                var around = all.Where(x => !ReferenceEquals(x, edge) && (ReferenceEquals(x.V0, end) || ReferenceEquals(x.V1, end)) && Proper(x) && onward.All(l => !ReferenceEquals(l.E, x)) && (known == null || known(x))).ToList();
                var same = around.Where(x => Uses(x).Any(u => ReferenceEquals(u.F, a)) && Uses(x).Any(u => ReferenceEquals(u.F, b))).ToList();
                Edge? next = same.Count == 1 ? same[0] : null;
                Face na = a, nb = b;
                if (next == null && same.Count == 0)
                {
                    var on = around.Where(x => Blend.CarriesOn(edge, x, end, uses)).ToList();
                    if (on.Count == 1)
                    {
                        next = on[0];
                        // Which of its faces is on which side: the one that is the same face as before, or else the
                        // one that stands at the corner as the face before it did.
                        Face f1 = Uses(next)[0].F, f2 = Uses(next)[1].F;
                        bool keep = ReferenceEquals(f1, a) || ReferenceEquals(f2, b) || (!ReferenceEquals(f2, a) && !ReferenceEquals(f1, b)
                            && Vec3d.Dot(Out(f1, next, end), Out(a, edge, end)) > Vec3d.Dot(Out(f2, next, end), Out(a, edge, end)));
                        (na, nb) = keep ? (f1, f2) : (f2, f1);
                    }
                }
                if (next == null && same.Count == 0)
                {
                    // Round a corner, to another picked edge.
                    var round = around.Select(x => (Edge: x, Rim: TurnsTo(edge, x, end))).Where(x => x.Rim != null).ToList();
                    if (round.Count == 1)
                    {
                        next = round[0].Edge;
                        turns.Add((edge, next, round[0].Rim!, end));
                        // (The face the two edges share keeps its side.)
                        Face f1 = Uses(next)[0].F, f2 = Uses(next)[1].F;
                        (na, nb) = ReferenceEquals(f1, a) || ReferenceEquals(f2, b) ? (f1, f2) : (f2, f1);
                    }
                }
                // Across the foot of a chamfer made before, or off it.
                if (next == null && same.Count == 0 && Across(edge, a, b, end) is { } over && !ReferenceEquals(over.Next, e)) (next, na, nb) = over;
                if (next == null) break;
                bool leavesByStart = ReferenceEquals(next.V0, end);
                if (ahead) onward.Add((next, leavesByStart, na, nb)); else onward.Insert(0, (next, !leavesByStart, na, nb));
                (edge, a, b) = (next, na, nb);
                end = leavesByStart ? next.V1 : next.V0;
            }
            if (closed) break;
        }
        var links = new List<Link>();
        double at = 0;
        for (int n = 0; n < onward.Count; n++)
        {
            var (edge, forward, a, b) = onward[n];
            links.Add(new Link(edge, forward, a, b, Uses(edge).First(u => ReferenceEquals(u.F, a)).C, Uses(edge).First(u => ReferenceEquals(u.F, b)).C, at) { Bridge = feet.TryGetValue(edge, out var foot) ? new Bridge { FootIsB = ReferenceEquals(foot, b) } : null });
            at += edge.T1 - edge.T0;
            // After an edge the run turns a corner from: the swing round that corner, as a link of its own (how
            // far it goes is worked out when the ball is rolled, see Run; one stands in until then).
            if (n + 1 == onward.Count && !closed) break;
            var next = onward[(n + 1) % onward.Count];
            int found = turns.FindIndex(t => (ReferenceEquals(t.One, edge) && ReferenceEquals(t.Other, next.E)) || (ReferenceEquals(t.Other, edge) && ReferenceEquals(t.One, next.E)));
            if (found < 0) continue;
            var rim = turns[found].Rim;
            bool rimIsB = ReferenceEquals(a, next.A);
            if (!rimIsB && !ReferenceEquals(b, next.B)) return null;
            var turn = new Turn { Corner = turns[found].Corner, Rim = rim, RimIsB = rimIsB, Common = rimIsB ? a : b };
            // (Its edge is a stand-in with the rim's shape: no edge of the body, so that nothing takes it for one of the run's.)
            links.Add(new Link(new Edge(rim.Curve, rim.T0, rim.T1, rim.V0, rim.V1), true, a, b, links[^1].OnA, links[^1].OnB, at) { Pivot = turn });
            at += turn.Angle;
        }
        return (links, closed);
    }

    /// <summary>
    /// The edges to round together when one is picked. Where every edge of its chain has an exact round of its own
    /// (straight edges between flat faces, circles: Blend's), the edge is rolled only where it ends at a sharp
    /// corner, and then with the edges between its own two faces, as before. Where any edge of the chain has none
    /// (a spline, an ellipse, an edge of a swept or free-form face), the whole chain is rolled as one round.
    /// </summary>
    private static (List<Link> Links, bool Closed)? Picked(BrepShape shape, Edge e, Func<Edge, bool>? known = null, Func<Edge, bool>? picked = null)
    {
        if (Chain(shape, e, known, picked) is not { } chain) return null;
        return chain.Links.Any(l => l.Pivot != null || !Blend.Covers(l.E, Between(shape, l.E))) ? chain : Run(shape, e);
    }

    /// <summary>Whether this is an edge for the rolled round: one of a run of edges between two faces, and not of a kind Blend makes exactly.</summary>
    /// <param name="flat">For a chamfer: Blend makes every chamfer it has an exact form for, sharp ends and all, so only chains with an edge it has none for come here.</param>
    /// <param name="picked">For a round: the edges picked (see <see cref="Chain"/>). A run that turns a corner from one of them to another is rolled.</param>
    public static bool Wants(BrepShape shape, Edge e, Func<Edge, bool>? known = null, bool flat = false, Func<Edge, bool>? picked = null)
    {
        if (Chain(shape, e, known, flat ? null : picked) is not { } chain || chain.Links.Count > 64) return false;
        if (chain.Links.Any(l => l.Pivot != null || !Blend.Covers(l.E, Between(shape, l.E)))) return true;
        if (flat) return false;
        if (Run(shape, e) is not { } run) return false;
        // An arc of a circle is Blend's where it is a whole circle or carries on smoothly at its ends as other edges
        // (the rounded corner of a plate). Where an end is a sharp corner, the round has to run out through the face
        // that comes in there, which is what is done here (and with the exact ring for its surface, see RingSheet).
        if (e.Curve is not Ellipse3 || run.Closed) return false;
        var uses = new Dictionary<Edge, List<(Face F, Coedge C)>>(ReferenceEqualityComparer.Instance);
        List<(Face F, Coedge C)> Uses(Edge x) => uses.TryGetValue(x, out var have) ? have : uses[x] = Between(shape, x);
        bool Sharp(Edge last, Vertex corner)
        {
            Uses(last);
            foreach (var x in shape.Edges())
            {
                if (ReferenceEquals(x, last) || x.IsDegenerate || !(ReferenceEquals(x.V0, corner) || ReferenceEquals(x.V1, corner))) continue;
                Uses(x);
                if (Blend.CarriesOn(last, x, corner, uses)) return false;
            }
            return true;
        }
        Link head = run.Links[0], tail = run.Links[^1];
        return Sharp(head.E, head.From) || Sharp(tail.E, tail.Forward ? tail.E.V1 : tail.E.V0);
    }

    /// <summary>Whether the run an edge belongs to turns a corner from one picked edge to the next (see <see cref="Turn"/>).</summary>
    public static bool Turns(BrepShape shape, Edge e, Func<Edge, bool>? known, Func<Edge, bool> picked) =>
        Chain(shape, e, known, picked) is { } chain && chain.Links.Any(l => l.Pivot != null);

    /// <summary>The edges of the run an edge belongs to (all rounded together when any one of them is picked).</summary>
    public static List<Edge> RunOf(BrepShape shape, Edge e, Func<Edge, bool>? known = null, Func<Edge, bool>? picked = null) =>
        Picked(shape, e, known, picked) is { } run ? run.Links.Where(l => l.Pivot == null).Select(l => l.E).ToList() : new List<Edge> { e };

    /// <summary>
    /// An end of a run that does not close: the corner, the other faces that meet there (one, at a corner of three
    /// faces; any number), and the edges the first and the last of them have with the run's faces.
    /// </summary>
    private sealed class End
    {
        public required Vertex Corner; public required Edge WithA, WithB;
        /// <summary>
        /// The faces the round may run out through: to begin with those at the corner, in their order round it from
        /// the run's first face to its second; then also any face beyond them that the end is found to reach.
        /// </summary>
        public required List<Face> Fan;
        /// <summary>The one other face, at a corner of three.</summary>
        public Face Third => Fan[0];
        /// <summary>The run's two faces at this end.</summary>
        public required Face A, B;
        /// <summary>
        /// Where the round's end runs, from the first face's side to the second's: a curve on each face it passes
        /// over in turn (<see cref="Over"/>), one ending where the next begins, on the edge between the two faces.
        /// </summary>
        public List<Edge> Across = new();
        /// <summary>For each of those curves, whether it is a face's own edge running the other way (see WallsTakenWhole).</summary>
        public List<bool> AcrossBackwards = new();
        public List<Face> Over = new();
        /// <summary>For each of those curves, a place on the round's surface about half way along it (across, along).</summary>
        public List<Vec2d> Middles = new();
        /// <summary>
        /// The edges of the body that the end crosses, in order: the edge between the run's first face and the first
        /// face the end passes over, the edge between each face it passes over and the next, and the edge between
        /// the last and the run's second face; each with the corner the end has on it (a new one; or the edge's own
        /// far corner, where the end comes in exactly there and uses the edge up).
        /// </summary>
        public List<(Edge E, Vertex J)> Crossed = new();
        /// <summary>
        /// Where the face at the end is another round (see <see cref="Smooth"/>): its edges, and those of them along
        /// which it runs smoothly into a face that is also a way out here. Past such an edge that face speaks, not
        /// the round's surface carried on.
        /// </summary>
        public List<Edge>? ThirdEdges, HandsOver;
        /// <summary>The parameter along the round's two side lines at which the end curve meets them.</summary>
        public double OnA, OnB;
        /// <summary>
        /// Set where the third face is itself a round that runs smoothly into one of the run's two faces (the round
        /// of another edge of that face, made before): true when that face is the first, false when the second.
        /// The two rounds then cross each other; see RunsOut.
        /// </summary>
        public bool? Smooth;
        /// <summary>
        /// How the third face ends the run. False: the body ends there (the third face's edges with the two faces are
        /// outside edges: a cut face, the flat on a boss) and the round leaves the body through it. True: the third
        /// face stands across the run as a wall (those edges are inside ones: the flat wall of a D-shaped pocket at
        /// the end of its floor) and the round runs into the body behind it.
        /// </summary>
        public bool Wall;
        /// <summary>
        /// The round does not run out through a face here: it narrows to a point at the corner itself. That is how
        /// a round ends where its two faces run into each other smoothly, both of them into the one face at the
        /// corner as well: the upright corner of a block whose bottom edges were rounded first, carried on down
        /// the line where the two bottom rounds meet. That line starts as a square corner and ends, at the bottom
        /// face, as no corner at all; the ball's two touching points come together as it gets there. Nothing is
        /// cut back and no face at the corner changes; the round's own face has three sides there instead of four.
        /// </summary>
        public bool Fades;
        /// <summary>
        /// The round stops at the corner with a flat end, square to the run. That is how it ends where the edge
        /// beyond carries on smoothly but was not asked for, and the ball rolled on would not come out through
        /// anything: the inside round along the top of a lower block beside a taller one, where the lower block's
        /// outside edge was rounded first. That round left an arc on the taller block's side, which the inside
        /// round follows; at the arc's end the upright inside edge below carries straight on, and it was not
        /// picked. One of the run's two faces is flat there and goes on past the corner (<see cref="CapSide"/> is
        /// drawn on it, from where the ball touches it to the corner); the other runs smoothly into the face at
        /// the corner along an edge they share (<see cref="StopSeam"/>), which the ball touches at its last place
        /// and which is cut back to there (<see cref="CapSeam"/> is the piece between). The flat end has those
        /// two and the ball's last arc for its sides.
        /// </summary>
        public bool Stops;
        public Edge? StopSeam, CapSeam, CapSide;
        /// <summary>
        /// Of a round that stops: its faces there are not flat (the inside round at the foot of a boss on a cone,
        /// following the arc the round of the boss's rim leaves on the cone, to where the boss's flat top begins and
        /// its edge with the cone was not picked). The rule is the same: it stops at the corner with a flat end,
        /// and the flat end is a cross-section of the round, the plane of one ball's arc. Between flat faces that
        /// ball is the one put down at the corner, its plane is square to the edge there, and it touches the round
        /// it has been following on that round's last line. Between faces that bend, the planes of the balls'
        /// arcs are not square to the edge (they are square to the way the ball's centre goes), and the one ball
        /// whose plane passes through the corner is put down a little before the corner or a little after it: the
        /// run is rolled as far as that ball. Its plane cuts each of the run's two faces in a curve from where the
        /// ball touches that face to the corner (<see cref="CapSide"/> on the face that goes on past the corner,
        /// <see cref="CapSeam"/> on the other), and the flat end has those two and the ball's arc for its sides.
        /// Nothing at the corner is cut back and no other face changes: the edge beyond starts at the corner as it
        /// did.
        /// </summary>
        public bool Open;
        /// <summary>
        /// The round ends at the corner on the ball that lies in it. That is how the third round of a corner ends
        /// when the other two were made first, one after the other: the bottom corner of a block whose upright
        /// edge was rounded, then one bottom edge (its round crossed the first in a line across the corner, from
        /// the corner itself to where the two rounds run into each other on the block's side), and now the other
        /// bottom edge. Each of this run's two faces runs smoothly into one of those rounds at the corner. The
        /// ball rolled to the end of the edge touches both faces on the edges they share with the rounds
        /// (<see cref="WithA"/>, <see cref="WithB"/>, cut back to there), and it lies in both rounds, touching
        /// each along an arc from that point to the far end of the line in which they cross
        /// (<see cref="ArcA"/> on the round next to the first face, <see cref="ArcB"/> on the other). The corner
        /// becomes the piece of the ball between those two arcs and this round's own last arc; the line the two
        /// rounds crossed in (<see cref="Spoke"/>) goes, with what lay beyond the arcs.
        /// </summary>
        public bool Meets;
        public Edge? Spoke, ArcA, ArcB;
        /// <summary>Of a round that stops: whether the flat face that goes on past the corner is the run's first.</summary>
        public bool SideIsA;
        /// <summary>The edge that carries the run on at this corner and was not picked (where the round stops: see <see cref="Stops"/>).</summary>
        public Edge? Carries;
        /// <summary>
        /// Of a round that stops (see <see cref="Open"/>): the ball has left the round it was following before it
        /// comes to the stop. The round of the rim runs into the face at the corner along a line; the ball that
        /// follows the arc that round left touches the round, and where the arc comes up to the corner at a slant
        /// its touching point reaches that line some way before the corner. From there on the ball is rolled on
        /// the face at the corner itself, as it would be along the edge beyond, and the flat end is still the
        /// plane of the ball's arc through the corner: the arc of the ball put down at the corner between that
        /// face and the face that goes on past. The edge beyond is then a link of the run with no length (see
        /// Link.Beyond): the run passes onto its face as it passes from any face to the next, and stops at its
        /// start. A and B here are that edge's two faces.
        /// </summary>
        public bool Landed;
    }

    /// <param name="replaced">If given: every edge the round cut back at a corner (an edge of the face at an open end, a face's seam) is entered with the shorter edge that stands in its place in the result.</param>
    /// <param name="known">
    /// If given: which edges a chain may pass along. When several edges are rounded in one go, a round made first
    /// leaves new edges behind, and the end of such a round on the face beside it leaves the corner in the very
    /// direction the next picked edge arrives in. That is not an edge for the next round to carry on along (the two
    /// rounds are to meet at the corner, each cut off by the other); the caller says so by naming the edges the body
    /// had before any of the rounds.
    /// </param>
    /// <param name="flat">
    /// A chamfer instead of a round, of the size <paramref name="r"/>. Everything is done the same way, only the
    /// cross-section at each place along the edge is not a ball's arc but a straight cut: from the point of the one
    /// face to the point of the other that are each the chamfer's size away from the edge, in the plane square to
    /// the edge there. The chamfer is the surface through those lines.
    /// </param>
    /// <param name="r2">
    /// For a chamfer with two distances: the distance on the second face of the picked edge (the one that comes
    /// later among the body's faces), <paramref name="r"/> being the distance on its first. Along a chain each side
    /// keeps its distance.
    /// </param>
    /// <param name="picked">For a round: the edges picked, so that the run may turn corners from one to the next (see <see cref="Turn"/>).</param>
    /// <param name="bridged">For a chamfer: the edges that are the foot of a chamfer made before, across which this one is carried (see <see cref="Bridge"/>).</param>
    /// <param name="crossed">
    /// With <paramref name="whole"/>: the edges, among those the run may not pass along, that are the end of a round
    /// made just before on another picked edge. Where one of those carries the run on at its end, the round does
    /// not stop with a flat end (see End.Stops): it crosses the other round, see RunsOut.
    /// </param>
    public static BrepShape Run(BrepKernel k, BrepShape shape, Edge e, double r, Dictionary<Edge, Edge>? replaced = null, Func<Edge, bool>? known = null, bool flat = false, double? r2 = null, Func<Edge, bool>? picked = null, bool whole = false, Func<Edge, bool>? bridged = null, Func<Edge, bool>? crossed = null)
    {
        BrepShape Attempt(BrepShape on, bool seamsLooked)
        {
            try { return Rolled(k, on, e, r, replaced, known, flat, r2, picked, whole, 0, 0, bridged, crossed, seamsLooked); }
            // The round is made in stretches, divided at each corner along the run and wherever its line on a face
            // crosses that face's seam, and the curve in which it runs out through the face across its end is looked
            // for on the last stretch. Where a division falls close to the end and the round leaves the body at a
            // slant, that curve reaches back past the division: one side of the last stretch is outside the body all
            // the way along. (A post standing through a ball near the ball's pole, rounded where they meet: the edge
            // comes up to the post's flat end almost along it.) The division nearest the end is then taken out, and
            // the next: the round's face there is one stretch, and a corner that a seam or the edge between two faces
            // needs is a corner part way along that face's side.
            catch (KernelException declined) when (declined.Message.Contains("does not run out cleanly through the face at the end of the edge"))
            {
                // (Whatever comes of the attempts, what was said first stands where none of them is made.)
                foreach (var (atStart, atEnd) in new[] { (0, 1), (1, 0), (1, 1), (0, 2), (2, 0) })
                    try { return Rolled(k, on, e, r, replaced, known, flat, r2, picked, whole, atStart, atEnd, bridged, crossed, seamsLooked); }
                    catch (KernelException) { }
                throw;
            }
        }
        try { return Attempt(shape, false); }
        // Refused, or not come out sound. One cause the round cannot deal with by itself is a seam of one of the
        // two faces in its way: one that ends on the edge but is crossed far from where it ends, or one the edge
        // never meets (the ball touches far from a knife edge). Where a seam lies is no part of the body's shape,
        // so where the faces' seams can be turned to the far side of their surfaces from the edge (see Seams) and
        // a seam was the cause, the round is made on the body with its seams turned.
        //   Only then: a round that is made without this is made exactly as it was before there was this, on the
        // faces as they are. (So the looking for a crossed seam is left out of the first attempt, and done only
        // to find out why that attempt failed.)
        catch (KernelException declined)
        {
            const string far = "a seam that the round does not cross near the edge's corner", unmet = "a seam that the round crosses and the edge does not meet";
            if (flat || Seams.Away(k, shape, e) is not { } turned) throw;
            bool seam = declined.Message.Contains(far);
            if (!seam)
                try { Attempt(shape, true); }
                catch (KernelException why) { seam = why.Message.Contains(unmet); }
            if (!seam) throw;
            try { return Attempt(turned, true); }
            catch (KernelException) { }
            throw;
        }
    }

    /// <summary>How near an edge comes to a point: the nearest of points along it, then the nearest point there.</summary>
    private static double NearTo(Edge x, Vec3d p)
    {
        double best = double.MaxValue, at = x.T0;
        for (int j = 0; j <= 16; j++)
        {
            double t = x.T0 + (x.T1 - x.T0) * j / 16, d = Vec3d.Distance(x.Curve!.At(t), p);
            if (d < best) { best = d; at = t; }
        }
        double near = x.Curve!.ParamOf(p, at);
        if (near >= Math.Min(x.T0, x.T1) && near <= Math.Max(x.T0, x.T1)) best = Math.Min(best, Vec3d.Distance(x.Curve.At(near), p));
        return best;
    }

    /// <param name="mergeStart">How many of the round's divisions next to its start are taken out (see <see cref="Run"/>).</param>
    /// <param name="mergeEnd">The same next to its end.</param>
    /// <param name="seamsLooked">Whether to look for a seam that the round's line on a face crosses and the run's corners do not account for, and decline with that as the reason (see <see cref="Run"/>).</param>
    private static BrepShape Rolled(BrepKernel k, BrepShape shape, Edge e, double r, Dictionary<Edge, Edge>? replaced, Func<Edge, bool>? known, bool flat, double? r2, Func<Edge, bool>? picked, bool whole, int mergeStart, int mergeEnd, Func<Edge, bool>? bridged = null, Func<Edge, bool>? crossed = null, bool seamsLooked = false, Edge? overStart = null, Edge? overEnd = null)
    {
        if (!(r > 0) || r2 is <= 0) throw new KernelException(flat ? "The chamfer distance must be positive." : "The fillet radius must be positive.");
        // The chamfer's distance on each side; from here on r is the greater of the two (how large the cut is, for
        // everything that only asks about that).
        double reachA = r, reachB = flat ? r2 ?? r : r;
        r = Math.Max(reachA, reachB);
        // (whole: the run as far as it carries on, even where every edge of it has an exact round of its own and the
        // exact way would be asked for the rest: for a caller that has to say where the run may go, see BrepKernel.InTwoGoes.)
        if ((whole ? Chain(shape, e, known, flat ? null : picked, flat && r2 == null ? bridged : null) : Picked(shape, e, known, flat ? null : picked)) is not { } run) throw NotYet("an edge that does not lie between two faces");
        var (links, closed) = run;
        // A stop that the ball comes to on the face at the corner, having left the round it followed (see End.Landed):
        // the edge beyond is in the run as a link of no length, standing at the corner.
        if (overStart != null || overEnd != null)
        {
            if (closed || links.Count == 0) throw NotYet("a round that stops where the edge beyond was not picked, on a run that closes");
            links = links.ToList();
            Link Standing(Edge x, Link beside, bool atStart)
            {
                var corner = atStart ? beside.From : (beside.Forward ? beside.E.V1 : beside.E.V0);
                var uses = Between(shape, x);
                var other = NotYet("a round that stops where the edge beyond was not picked, and the edge beyond does not lie between the face at the corner and one of the round's own");
                if (ReferenceEquals(x.V0, x.V1) || uses.Count != 2 || ReferenceEquals(uses[0].F, uses[1].F) || !(ReferenceEquals(x.V0, corner) || ReferenceEquals(x.V1, corner))) throw other;
                bool keepsA = uses.Any(u => ReferenceEquals(u.F, beside.A)), keepsB = uses.Any(u => ReferenceEquals(u.F, beside.B));
                if (keepsA == keepsB) throw other;
                var come = uses.First(u => !ReferenceEquals(u.F, keepsA ? beside.A : beside.B));
                var kept = uses.First(u => ReferenceEquals(u.F, keepsA ? beside.A : beside.B));
                // (Which way it lies along the run, and the one place of it that is in the run: its end at the corner.)
                bool forward = atStart ? ReferenceEquals(x.V1, corner) : ReferenceEquals(x.V0, corner);
                double at = ReferenceEquals(x.V0, corner) ? x.T0 : x.T1;
                return new Link(x, forward, keepsA ? kept.F : come.F, keepsA ? come.F : kept.F, keepsA ? kept.C : come.C, keepsA ? come.C : kept.C, atStart ? 0 : links.Sum(l => l.Length)) { Lo = at, Hi = at, Beyond = true };
            }
            if (overEnd is { } beyondEnd) links.Add(Standing(beyondEnd, links[^1], false));
            if (overStart is { } beyondStart) links.Insert(0, Standing(beyondStart, links[0], true));
        }
        // One pair of faces all along (the usual run), or a chain that passes from face to face?
        bool uniform = links.All(l => ReferenceEquals(l.A, links[0].A) && ReferenceEquals(l.B, links[0].B));
        bool convex = Blend.Corner(e, Between(shape, e)).Convex;
        int count = links.Count;
        double length = links.Sum(l => l.Length), size = Math.Max(1, Bounds.Of(shape).Diagonal);
        // How near the true rolled surface the round has to be: a hundred-millionth of the body's size, and never
        // more than 2e-8 mm. (Its edges are also the two faces' edges, and a body handed to OpenCascade declares
        // its edges to lie on their faces within 1e-7 mm.)
        double fit = Math.Min(1e-8 * size, 2e-8);
        Vec3d Heading(Link l, double into) => l.E.Curve!.Deriv(l.T(into)).Normalized() * (l.Forward ? 1 : -1);

        // Where two edges of the run join (or the one edge closes on itself): what else meets that corner may only
        // be the seam of either face (the edge of a face that closes on itself, used by that face twice), and the
        // run must pass through the corner without a kink.
        // Where the run passes from one face to the next on a side (a chain), the edge between those two faces
        // meets the corner as well: the two faces run into each other smoothly across it.
        var seamsA = new Edge?[count]; var seamsB = new Edge?[count];
        var joinsA = new Edge?[count]; var joinsB = new Edge?[count];
        for (int i = closed ? 0 : 1; i < count; i++)
        {
            var corner = links[i].From;
            var last = links[(i + count - 1) % count];
            // Where the run turns a corner (see Turn) the ball's swing is a link of its own between the two edges:
            // nothing may meet that corner but the two edges and the rim the ball swings round.
            if (links[i].Pivot is { } turning)
            {
                foreach (var x in shape.Edges())
                    if ((ReferenceEquals(x.V0, turning.Corner) || ReferenceEquals(x.V1, turning.Corner)) && !ReferenceEquals(x, turning.Rim) && !links.Any(l => ReferenceEquals(l.E, x)))
                        throw NotYet("a corner the run turns where more edges meet than the two of the run and one other");
                continue;
            }
            if (last.Pivot != null) continue;
            foreach (var f in shape.Faces)
                foreach (var loop in f.Loops)
                    foreach (var c in loop.Coedges)
                    {
                        if (links.Any(l => ReferenceEquals(l.E, c.Edge)) || !(ReferenceEquals(c.Edge.V0, corner) || ReferenceEquals(c.Edge.V1, corner))) continue;
                        bool twice = loop.Coedges.Count(x => ReferenceEquals(x.Edge, c.Edge)) == 2;
                        bool onA = ReferenceEquals(f, links[i].A) || ReferenceEquals(f, last.A), onB = ReferenceEquals(f, links[i].B) || ReferenceEquals(f, last.B);
                        var beside = Between(shape, c.Edge);
                        bool Joins(Face one, Face other) => !ReferenceEquals(one, other) && beside.Count == 2 && beside.Any(x => ReferenceEquals(x.F, one)) && beside.Any(x => ReferenceEquals(x.F, other));
                        if (twice && onA) seamsA[i] = c.Edge;
                        else if (twice && onB) seamsB[i] = c.Edge;
                        else if (Joins(last.A, links[i].A)) joinsA[i] = c.Edge;
                        else if (Joins(last.B, links[i].B)) joinsB[i] = c.Edge;
                        else throw NotYet("a curved edge with other edges meeting it at a corner along its run");
                    }
            if ((seamsA[i] != null && joinsA[i] != null) || (seamsB[i] != null && joinsB[i] != null)) throw NotYet("a corner along the run where a face both ends and has its seam");
            if (!ReferenceEquals(last.A, links[i].A) && joinsA[i] == null || !ReferenceEquals(last.B, links[i].B) && joinsB[i] == null) throw NotYet("a corner along the run where the faces beside it do not join in one edge");
            // (Onto the foot of another chamfer, or off it, the run does turn: see Bridge. There the edge between the
            // two faces that change places is wanted, on the side where they do.)
            if ((links[i].Bridge ?? last.Bridge) is { } over)
            {
                if ((over.FootIsB ? joinsB[i] : joinsA[i]) == null || (over.FootIsB ? joinsA[i] : joinsB[i]) != null || seamsA[i] != null || seamsB[i] != null) throw NotYet("a chamfer carried across the foot of another where more edges meet than its side line");
                continue;
            }
            if (Vec3d.Dot(Heading(last, last.Length), Heading(links[i], 0)) < 0.9999) throw NotYet("a run of curved edges with a kink in it");
        }

        // Where a run that does not close ends: at a corner where other faces come in between the run's two, one
        // after another round the corner (one at a corner of three faces, the usual case; two at the point of a
        // four-sided pyramid), every edge between them bent the same way (all outside edges, or all inside ones).
        // The round runs out through those faces.
        End? Ending(Vertex corner, Link link)
        {
            if (closed) return null;
            Face fa = link.A, fb = link.B;
            Surface sa = fa.Surface, sb = fb.Surface;
            // Round the corner from the first face to the second, by way of the edges that end there: from a face
            // over its one other edge at the corner to the face on that edge's far side.
            bool AtCorner(Edge x) => ReferenceEquals(x.V0, corner) || ReferenceEquals(x.V1, corner);
            Edge? Onward(Face f, Edge from)
            {
                var others = f.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).Where(x => AtCorner(x) && !ReferenceEquals(x, from)).Distinct().ToList();
                return others.Count == 1 && others[0].Curve != null && !others[0].IsDegenerate ? others[0] : null;
            }
            var fan = new List<Face>(); var spokes = new List<Edge>();
            Edge? withA = Onward(fa, link.E), withB = null, edge = withA;
            var face = fa;
            for (int guard = 0; edge != null && guard < 32; guard++)
            {
                var beside = Between(shape, edge);
                if (beside.Count != 2 || ReferenceEquals(beside[0].F, beside[1].F)) { edge = null; break; }
                face = ReferenceEquals(beside[0].F, face) ? beside[1].F : beside[0].F;
                if (ReferenceEquals(face, fb)) { withB = edge; break; }
                if (ReferenceEquals(face, fa) || fan.Any(f => ReferenceEquals(f, face))) { edge = null; break; }
                if (fan.Count > 0) spokes.Add(edge);
                fan.Add(face);
                edge = Onward(face, edge);
            }
            if (withA == null || withB == null || fan.Count == 0 || ReferenceEquals(withA, withB) || !ReferenceEquals(Onward(fb, link.E), withB))
                throw NotYet("a curved edge that ends at a corner where the faces do not simply follow one another round it");
            // Does the face next to one of the two run smoothly into it at the corner (the same tangent plane there)?
            // Then it is not a face that cuts the round off but, in the cases this is meant for, the round of the
            // next edge round the corner.
            Vec3d NormalAt(Surface surface) { var uv = surface.Inverse(corner.P, new Vec2d(double.NaN, double.NaN)); return surface.Normal(uv.X, uv.Y).Normalized(); }
            bool smoothA = Vec3d.Cross(NormalAt(fan[0].Surface), NormalAt(sa)).Length < 1e-7, smoothB = Vec3d.Cross(NormalAt(fan[^1].Surface), NormalAt(sb)).Length < 1e-7;
            if (smoothA && smoothB)
            {
                // Both at once, with the one face: the two faces run into each other there too, and the edge
                // between them has smoothed away to nothing by the time it gets to the corner. The round narrows
                // to a point (see End.Fades). Only for a round, and only where the edge arrives across the face's
                // own edges there, not along one of them.
                // (And only at the end of a run of several edges: the edge that narrows is rolled its own way, see
                // Narrowing, from the ball at its other end, which the edge before it has to supply.)
                // With two faces at the corner, one for each of the run's two to run into, it is a corner whose
                // other two rounds are made already (see End.Meets; whether they are is seen when the ball is
                // there, in RunsOut).
                if (!flat && fan.Count == 2 && spokes.Count == 1 && !ReferenceEquals(spokes[0].V0, spokes[0].V1))
                    return new End { Corner = corner, A = fa, B = fb, Fan = fan, WithA = withA, WithB = withB, Wall = false, Meets = true, Spoke = spokes[0] };
                if (flat || fan.Count != 1 || links.Count < 2) throw NotYet("an edge that ends where its two faces run into each other smoothly");
                return new End { Corner = corner, A = fa, B = fb, Fan = fan, WithA = withA, WithB = withB, Wall = false, Fades = true };
            }
            if ((smoothA || smoothB) && fan.Count > 1) throw NotYet("an edge that ends at a corner of more than three faces where one of them runs smoothly into the next");
            // The other faces' own edges say how they end the run: all outside edges, and the body stops at those
            // faces; all inside edges, and they stand across the run as a wall. One of each (the round rim of a
            // pocket's mouth ending at the upright inside corner of its wall): one of the two faces goes on past
            // the corner, and the round would have to turn the corner with it.
            bool? Kind(Edge x)
            {
                try { return Blend.Corner(x, Between(shape, x), ReferenceEquals(x.V0, corner) ? x.T0 : x.T1).Convex; }
                catch (KernelException) { return null; }
            }
            var kinds = new[] { smoothA ? null : Kind(withA), smoothB ? null : Kind(withB) }.Where(x => x != null).Distinct().ToList();
            // One of each, and one face across the end (the foot of a block that stands out of a post, along one
            // side of the block: at the block's corner the post goes on and the block's side does not). That one
            // face still cuts the round off, and which way is told by where the edge is heading as it ends: out
            // through the face, or into the body behind it. On the side whose edge is bent the other way the face
            // grows, or its edge with the run's face there runs on a little past the corner, to meet the round's
            // end (CutBack).
            bool? wall = kinds.Count == 1 ? kinds[0] == false : null;
            if (kinds.Count == 2 && fan.Count == 1 && !smoothA && !smoothB)
            {
                bool atStart = ReferenceEquals(link.From, corner);
                double t = link.T(atStart ? 0 : link.Length);
                var leaving = link.E.Curve!.Deriv(t).Normalized() * (link.Forward == atStart ? -1 : 1);
                var uv = fan[0].Surface.Inverse(corner.P, new Vec2d(double.NaN, double.NaN));
                double outward = Vec3d.Dot(leaving, fan[0].Outward(uv.X, uv.Y).Normalized());
                if (Math.Abs(outward) > 0.05) wall = outward < 0;
            }
            if (wall == null) throw NotYet("an edge that ends at a corner where an outside edge and an inside edge come in (the round would have to turn the corner)");
            if (kinds.Count == 1 && spokes.Any(x => Kind(x) != kinds[0])) throw NotYet("an edge that ends at a corner where an outside edge and an inside edge come in (the round would have to turn the corner)");
            // Where the face at the end is the round of another edge, it is the body's skin only across its own
            // width: past its far side line the face it runs into there takes over (the flat top that a round rim
            // runs into). This round may reach that far, so that face is one it may run out through as well. (It is
            // the face the other round runs smoothly into that also meets this run's other face; the other round's
            // own next stretch, which it runs into smoothly too, is not meant.)
            if (smoothA || smoothB)
            {
                var other = smoothA ? fb : fa;
                foreach (var c in fan[0].Loops.SelectMany(l => l.Coedges))
                {
                    if (c.Edge.IsDegenerate || c.Edge.Curve == null) continue;
                    var beside = Between(shape, c.Edge);
                    if (beside.Count != 2) continue;
                    var far = ReferenceEquals(beside[0].F, fan[0]) ? beside[1].F : beside[0].F;
                    if (ReferenceEquals(far, fan[0]) || ReferenceEquals(far, fa) || ReferenceEquals(far, fb) || fan.Any(f => ReferenceEquals(f, far))) continue;
                    if (!far.Loops.SelectMany(l => l.Coedges).Any(x => other.Loops.SelectMany(l => l.Coedges).Any(y => ReferenceEquals(x.Edge, y.Edge)))) continue;
                    bool smooth = false;
                    try { Blend.Corner(c.Edge, beside); } catch (KernelException) { smooth = true; }
                    if (smooth) fan.Add(far);
                }
            }
            // Asked for the whole run, and at this corner an edge carries it on that the caller said it may not pass
            // along (one that was not picked): the round stops here with a flat end, see End.Stops. Only where one
            // of the run's two faces runs smoothly into the one face at the corner. (And not where the edge is the
            // end of another picked edge's round, made just before: the two rounds cross there.)
            bool stops = false; Edge? carries = null;
            if (whole && known != null && !flat && (smoothA || smoothB) && fan.Count == 1)
            {
                var beside = new Dictionary<Edge, List<(Face F, Coedge C)>>(ReferenceEqualityComparer.Instance) { [link.E] = Between(shape, link.E) };
                foreach (var x in new[] { withA, withB })
                {
                    beside[x] = Between(shape, x);
                    if (!known(x) && !(crossed != null && crossed(x)) && Blend.CarriesOn(link.E, x, corner, beside)) { stops = true; carries = x; }
                }
            }
            // The edge that carries the run on at this corner is bent the other way: an inside edge that runs on,
            // without a kink, as an outside one (round the foot of a horn that stands on the corner of a plate,
            // its inner wall touching the plate's side: the foot's inside edge runs on as the plate's own outside
            // edge). No round passes from the one kind to the other, and rolled on, the ball would never be clear
            // of the face at the corner, which only touches its path. The round stops there with a flat end too.
            if (!flat && (smoothA ^ smoothB) && fan.Count == 1 && !stops)
            {
                var runsOn = smoothA ? withB : withA;
                Vec3d Away(Edge x) => x.Curve!.Deriv(ReferenceEquals(x.V0, corner) ? x.T0 : x.T1).Normalized() * (ReferenceEquals(x.V0, corner) ? 1 : -1);
                if (!ReferenceEquals(runsOn.V0, runsOn.V1) && Vec3d.Dot(Away(link.E), Away(runsOn)) < -1 + 1e-9 && Kind(runsOn) is { } bent && bent != convex) stops = true;
            }
            return new End { Corner = corner, A = fa, B = fb, Fan = fan, WithA = withA, WithB = withB, Smooth = smoothA ? true : smoothB ? false : null, Wall = wall.Value, Stops = stops, Carries = carries };
        }
        // (The end at a stop the ball comes to on the face at the corner, see End.Landed: at the corner where the edge
        // beyond starts, between that edge's own two faces; the face left behind is the round that was followed.)
        End Past(Link beyond, Link beside) => new End
        {
            Corner = ReferenceEquals(beyond.E.V0, beside.E.V0) || ReferenceEquals(beyond.E.V0, beside.E.V1) ? beyond.E.V0 : beyond.E.V1, A = beyond.A, B = beyond.B,
            Fan = new List<Face> { ReferenceEquals(beyond.A, beside.A) ? beside.B : beside.A }, WithA = beyond.E, WithB = beyond.E, Wall = false, Stops = true, Open = true, Landed = true, Carries = beyond.E,
        };
        End? startEnd = links[0].Beyond ? Past(links[0], links[1]) : Ending(links[0].From, links[0]);
        End? endEnd = links[^1].Beyond ? Past(links[^1], links[^2]) : Ending(links[^1].Forward ? links[^1].E.V1 : links[^1].E.V0, links[^1]);

        // ---- the ball at one place ----

        // The distance from each face's surface, counted along the surface's own normal, that the centre has to be
        // at: inside the body for an outside edge, outside it for an inside one.
        Dictionary<double, Ball> balls = new();
        // (For a round that narrows to a point at an end: the ball at the other end of the edge it narrows along, see Narrowing.)
        var joins = new Dictionary<End, Ball>(ReferenceEqualityComparer.Instance);
        // (Which edge of the run each ball was put down on: its faces are the ones the ball touches.)
        Dictionary<double, Link> ballOn = new();
        // (Whether the run is carried across the foot of another chamfer anywhere, see Bridge.)
        bool bridges = links.Any(l => l.Bridge != null);
        // (The stretches of the run, next to a corner where a side passes to a new face that bends differently, along
        // which the ball touches that side's face of the neighbouring edge. See Meeting.)
        var lent = new List<(double From, double To, bool First, Face F, Vec2d Near)>();
        Link LinkAt(double at)
        {
            double along = closed ? at - Math.Floor(at / length) * length : Math.Clamp(at, 0, length);
            var link = links.LastOrDefault(l => l.Start <= along) ?? links[0];
            foreach (var x in lent)
            {
                if (!(along >= x.From && along < x.To)) continue;
                link = x.First ? link with { A = x.F, LentA = (link.A, x.Near) } : link with { B = x.F, LentB = (link.B, x.Near) };
            }
            return link;
        }
        Ball At(double at) => balls.TryGetValue(at, out var have) ? have : On(at, LinkAt(at));
        // An edge's curve, and a face's surface, as the ball is led along them past where they end (to run a round
        // out through the face at a corner the ball is rolled on past the corner; a round that turns a corner
        // starts its swing a little before the corner or beyond it). A line, a circle or an ellipse goes on by its
        // own formula, and so does a plane, a cylinder or a cone. A spline does not: past its last knot its formula
        // is that of its last piece run on, a cubic that keeps the bend it had at the end and adds to it, and
        // within a few radii it has curled round, back through the body or into itself. A sketched spline through a
        // few points that leaves a corner in a tight bend, or at a shallow angle (the ball then has a long way to
        // go before it is clear of the face at the corner), did that. So a spline is carried on straight, along
        // its direction at its end, and the side face pushed out of it (the upright side of an extruded sketch)
        // as the flat face that direction and the push span. The way on is then smooth in direction but not in
        // bend: the round has a cylinder's bend beyond the end and the edge's own before it.
        Dictionary<object, object> onward = new(ReferenceEqualityComparer.Instance);
        Curve3 Onward(Curve3 curve)
        {
            if (curve is not BSpline3 spline) return curve;
            if (!onward.TryGetValue(curve, out var have)) onward[curve] = have = Straightened(spline, 100 * r) ?? curve;
            return (Curve3)have;
        }
        Surface Carried(Surface surface)
        {
            if (surface is not ExtrusionSurface { Basis: BSpline3 basis } swept) return surface;
            if (!onward.TryGetValue(surface, out var have)) onward[surface] = have = ReferenceEquals(Onward(basis), basis) ? surface : new ExtrusionSurface(Onward(basis), swept.D);
            return (Surface)have;
        }
        // The edge of the run along which the round narrows to a point (see End.Fades), if the given edge is it:
        // the first edge of a run that starts that way, the last of one that ends that way.
        End? Narrows(Link link) => startEnd is { Fades: true } && ReferenceEquals(link.E, links[0].E) ? startEnd
            : endEnd is { Fades: true } && ReferenceEquals(link.E, links[^1].E) ? endEnd : null;
        // The ball along such an edge. It is not put down the usual way, with its centre in the plane square to the
        // edge at a point of the edge: the edge here is the line where two earlier rounds meet, as tightly bent as
        // those rounds are, and the ball's centre goes a much shorter way round inside it (for a ball nearly the
        // size of those rounds, hardly any way at all). The planes square to the edge then fan out past the
        // centre's path, and for the middle of the edge there is no ball to be found in them. Instead the ball's
        // centre is led straight: from where it is at the pointed end to where it is at the edge's other end, in
        // planes square to the line between those two places, a given part of the way along. Every ball found
        // that way touches both faces, which is all the round's surface is made from; which place along the edge
        // each one is counted as belonging to does not matter.
        //   At the pointed end itself no looking is needed, and none would work (the two faces have the same
        // tangent plane there, and "touching both" no longer says where sideways the centre is): the ball touches
        // both faces at the corner, so its centre is one radius in from the corner, square to the faces. Which
        // way across the round is, there, is taken from a ball a little way before.
        Ball Narrowing(double at, Link link, double into, End end, bool keep)
        {
            bool first = ReferenceEquals(end, startEnd);
            double tip = link.T(first ? 0 : link.Length), far = first ? link.Length : 0;
            Vec2d tipA = link.OnA.Pcurve.At(tip), tipB = link.OnB.Pcurve.At(tip);
            var centre = end.Corner.P + link.A.Outward(tipA.X, tipA.Y).Normalized() * (convex ? -r : r);
            if (!joins.TryGetValue(end, out var join)) joins[end] = join = Put(double.NaN, link, link.T(far), link.E.At(link.T(far)), Heading(link, far), false);
            double part = first ? into / link.Length : 1 - into / link.Length;
            // (At the edge's other end: the very ball the edge before, or after, ends on.)
            if (part >= 1 - 1e-12) return Put(at, link, link.T(far), link.E.At(link.T(far)), Heading(link, far), keep);
            var line = join.C - centre;
            if (!(line.Length > 1e-9 * size)) throw DoesNotFit("the ball does not move along the edge");
            if (part > 1e-12) return Put(at, link, link.T(into), centre + line * part, line.Normalized(), keep, centre + line * part);
            var before = Put(double.NaN, link, link.T(first ? 0.02 * link.Length : 0.98 * link.Length), centre + line * 0.02, line.Normalized(), false, centre + line * 0.02);
            Vec3d x = (end.Corner.P - centre).Normalized(), across = before.B - before.A;
            across = (across - x * Vec3d.Dot(across, x)).Normalized();
            var pointed = new Ball(at, centre, end.Corner.P, end.Corner.P, tipA, tipB) { Side = across };
            if (keep) { balls[at] = pointed; ballOn[at] = link; }
            return pointed;
        }
        // The ball at a place along the run, touching the two faces of a given edge of the run (the edge the place
        // falls on; at a corner where the run passes to new faces, either of the two edges that meet there).
        Ball On(double at, Link link, bool keep = true)
        {
            // A place along the run: the edge it falls on and that edge's parameter there. Round a closed run any
            // number of times. Past the end of one that does not close (the two faces' surfaces go on there, the
            // edge does not) the edge's curve is carried on: a line or an ellipse by its own formula, a spline as
            // the curve that leaves its end with the same direction and the same bend. What matters is that the
            // way on is smooth: the ball touches both faces wherever it is put, but a jolt in the path it is led
            // along would be a jolt in the round.
            double along = closed ? at - Math.Floor(at / length) * length : Math.Clamp(at, 0, length), past = closed ? 0 : at - along;
            // (A place given as the end of an edge, a whole turn on from its start on a closed run, is still on that edge.)
            if (closed && along < link.Start) along += length;
            double into = Math.Clamp(along - link.Start, 0, link.Length), t = link.T(into);
            if (link.Pivot != null) return Swing(at, link, into, keep);
            if (link.Bridge != null) return AcrossFoot(at, link, into, keep);
            // (An edge next to such a foot may be rolled a little past its own end, see Bridge: on its curve carried on.
            // Within the run, that is. A place past the run's end is further down, where the curve is carried on by
            // how far past it is. The far end of an edge that starts beside a foot comes out at its own end, give
            // or take the last digit, and when it came out a digit beyond, this took it and the "how far past" was
            // dropped: the ball stood still at the end however far it was sent on, never came clear of the face
            // there, and the chamfer was declined as one "that does not run out through the face at the end".)
            if (bridges && past == 0 && (t < link.E.T0 || t > link.E.T1)) return Put(at, link, t, Onward(link.E.Curve!).At(t), Onward(link.E.Curve!).Deriv(t).Normalized() * (link.Forward ? 1 : -1), keep);
            if (!closed && past == 0 && Narrows(link) is { } narrow) return Narrowing(at, link, into, narrow, keep);
            Vec3d p = link.E.At(t), heading = Heading(link, into);
            if (past != 0)
            {
                double step = link.Forward ? past : -past;
                var on = Onward(link.E.Curve!);
                if (on is BSpline3 && ReferenceEquals(on, link.E.Curve))
                {
                    // (A spline that could not be carried on straight: by its direction and bend at the end.)
                    Vec3d d1 = on.Deriv(t), d2 = on.Deriv2(t);
                    p += d1 * step + d2 * (0.5 * step * step);
                    heading = (d1 + d2 * step).Normalized() * (link.Forward ? 1 : -1);
                }
                else { p = on.At(t + step); heading = on.Deriv(t + step).Normalized() * (link.Forward ? 1 : -1); }
            }
            return Put(at, link, t, p, heading, keep);
        }
        // The ball at a place along an edge given by the edge's own parameter (which may lie beyond the edge's ends:
        // its curve goes on there, see Onward).
        Ball Roll(Link link, double t) => Put(double.NaN, link, t, Onward(link.E.Curve!).At(t), Onward(link.E.Curve!).Deriv(t).Normalized() * (link.Forward ? 1 : -1), false);
        // The ball put down at a point of the edge's curve, touching the edge's two faces, its centre in the plane
        // square to the given heading.
        // (Or, where a first guess for the centre is given: in the plane through the given point, whatever point
        // that is, square to the heading. See Narrowing.)
        Ball Put(double at, Link link, double t, Vec3d p, Vec3d heading, bool keep, Vec3d? guess = null, Ball? beside = null)
        {
            // (Only where LentBesideOwn is said.) On a face lent by the neighbouring edge the ball is looked for from
            // the point of that face nearest the edge's point (below). That is the right place to start where the lent face is a patch that ends
            // at the edge, as a fitted round does. A ring goes on all the way round its tube, and from an edge's
            // point under it the nearest of it is its underside: the ball found then touches the ring from below,
            // radii away from the one that has just left the edge's own face (the ball carried on from the round
            // of a floor's rim down the side of the cone that round runs into: the round is a ring, and the ball
            // found was 2.6 mm off). So a ball on a lent face that is more than half its radius from the ball on
            // the edge's own faces at the same place is looked for once more from that ball. (Along a lent
            // stretch the two are never far apart: they are one ball at its end.)
            if (LentBesideOwn && !flat && guess == null && beside == null && (link.LentA != null || link.LentB != null))
            {
                Ball? own = null, lentOn = null;
                var plain = link;
                if (link.LentA is { } pa) plain = plain with { A = pa.Own, LentA = null };
                if (link.LentB is { } pb) plain = plain with { B = pb.Own, LentB = null };
                try { own = Put(double.NaN, plain, t, p, heading, false); } catch (KernelException) { }
                try { lentOn = Put(at, link, t, p, heading, false, null, own ?? new Ball(double.NaN, p, p, p, default, default)); } catch (KernelException) when (own != null) { }
                if (own != null && (lentOn == null || Vec3d.Distance(lentOn.C, own.C) > 0.5 * r)) lentOn = Put(at, link, t, p, heading, false, own.C, own);
                if (keep) { balls[at] = lentOn!; ballOn[at] = link; }
                return lentOn!;
            }
            // (Called from there: "beside" that is not a ball at all, to say only that this is the second call;
            // or the ball on the edge's own faces, to start from.)
            bool from = beside != null && guess != null;
            Face fa = link.A, fb = link.B;
            Surface sa = Carried(fa.Surface), sb = Carried(fb.Surface);
            double wantA = (fa.Sense ? 1 : -1) * (convex ? -r : r), wantB = (fb.Sense ? 1 : -1) * (convex ? -r : r);
            Vec2d uvA = link.OnA.Pcurve.At(t), uvB = link.OnB.Pcurve.At(t);
            // (On a face lent by the neighbouring edge the edge has no line of its own: the point of that face
            // nearest the edge's point, then.)
            if (link.LentA is { } lentA) uvA = sa.Inverse(from ? beside!.A : p, lentA.Near);
            if (link.LentB is { } lentB) uvB = sb.Inverse(from ? beside!.B : p, lentB.Near);
            if (flat)
            {
                // A chamfer: on each face, the point in the plane square to the edge that is the chamfer's size
                // from the edge's point. Looked for from that far into the face along its tangent plane; each step
                // then moves the point within the surface's tangent plane where it is, by what would put it in
                // the plane and at the distance if the surface were flat there.
                var run = link.E.Curve!.Deriv(t).Normalized();
                // Along an edge that is a curve fitted to a cut, the edge's point is first moved onto the cut
                // itself: the point of both faces in that plane. The fitted curve is within a ten-millionth of a
                // millimetre of the cut and weaves about it, and sides measured out from a point that weaves
                // weave with it: by 5e-8 mm near the end of a cut between a ring and an oval hole through it,
                // more than the chamfer's surface may be off, and no number of cross-sections follows a weave.
                if (link.E.Curve is BSpline3 { Weights: null, Degree: 3 } && link.LentA == null && link.LentB == null && guess == null)
                    for (int it = 0; it < 8; it++)
                    {
                        Vec2d nearA = Nearest(sa, p, uvA), nearB = Nearest(sb, p, uvB);
                        Vec3d na = sa.Normal(nearA.X, nearA.Y).Normalized(), nb = sb.Normal(nearB.X, nearB.Y).Normalized();
                        double offA = Vec3d.Dot(p - sa.At(nearA.X, nearA.Y), na), offB = Vec3d.Dot(p - sb.At(nearB.X, nearB.Y), nb);
                        (uvA, uvB) = (nearA, nearB);
                        if (Math.Max(Math.Abs(offA), Math.Abs(offB)) <= 1e-13 * (size + r)) break;
                        // (Moved in that plane: along each normal as it lies in it, by what puts the point on both.)
                        Vec3d ea = na - heading * Vec3d.Dot(na, heading), eb = nb - heading * Vec3d.Dot(nb, heading);
                        double m11 = Vec3d.Dot(ea, na), m12 = Vec3d.Dot(eb, na), m21 = Vec3d.Dot(ea, nb), m22 = Vec3d.Dot(eb, nb), det = m11 * m22 - m12 * m21;
                        if (Math.Abs(det) < 1e-9) break;
                        p += ea * ((-offA * m22 + offB * m12) / det) + eb * ((offA * m21 - offB * m11) / det);
                    }
                (Vec3d P, Vec2d Uv) Set(Surface s, Vec2d uv, bool forward, double r)
                {
                    // (A face lies to the left of its boundary, seen with the surface's own normal up.)
                    var into = Vec3d.Cross(s.Normal(uv.X, uv.Y).Normalized(), forward ? run : -run).Normalized();
                    var x = p + into * r;
                    for (int it = 0; ; it++)
                    {
                        uv = Nearest(s, x, uv);
                        Vec3d q = s.At(uv.X, uv.Y), n = s.Normal(uv.X, uv.Y).Normalized(), reach = q - p;
                        double far = reach.Length, offPlane = Vec3d.Dot(reach, heading), offSize = far - r;
                        if (Math.Max(Math.Abs(offPlane), Math.Abs(offSize)) <= 1e-13 * (size + r)) return (q, uv);
                        // Two directions in the tangent plane: along the edge's heading laid into it, and square to that.
                        var e1 = heading - n * Vec3d.Dot(heading, n);
                        if (it >= 60 || !(e1.Length > 1e-6) || !(far > 0)) throw DoesNotFit("a face beside the edge is not wide enough for it");
                        e1 = e1.Normalized();
                        Vec3d e2 = Vec3d.Cross(n, e1), away = reach / far;
                        double a11 = Vec3d.Dot(heading, e1), a12 = Vec3d.Dot(heading, e2), a21 = Vec3d.Dot(away, e1), a22 = Vec3d.Dot(away, e2), det = a11 * a22 - a12 * a21;
                        if (Math.Abs(det) < 1e-9) throw DoesNotFit("a face beside the edge is not wide enough for it");
                        x = q + e1 * ((-offPlane * a22 + offSize * a12) / det) + e2 * ((offPlane * a21 - offSize * a11) / det);
                    }
                }
                // (Which way into a lent face: the way into the edge's own face. The two have the one outward
                // normal there; their surfaces' own normals agree or not as the faces' senses do.)
                var (onA, atA) = Set(sa, uvA, link.OnA.Forward == (link.LentA is not { } la || la.Own.Sense == fa.Sense), reachA);
                var (onB, atB) = Set(sb, uvB, link.OnB.Forward == (link.LentB is not { } lb || lb.Own.Sense == fb.Sense), reachB);
                // (In place of a ball's centre, for the few things that ask where the inside is: the edge's point
                // seen through the cut, as far behind it as the point is in front.)
                var cut = new Ball(at, onA + onB - p, onA, onB, atA, atB, true);
                if (keep) { balls[at] = cut; ballOn[at] = link; }
                return cut;
            }
            // A first guess: where the centre would be if both faces were flat.
            Vec3d outA = fa.Outward(uvA.X, uvA.Y).Normalized(), outB = fb.Outward(uvB.X, uvB.Y).Normalized();
            var c = guess ?? p + (outA + outB) * ((convex ? -r : r) / (1 + Vec3d.Dot(outA, outB)));
            for (int it = 0; ; it++)
            {
                uvA = Nearest(sa, c, uvA); uvB = Nearest(sb, c, uvB);
                Vec3d footA = sa.At(uvA.X, uvA.Y), footB = sb.At(uvB.X, uvB.Y), nA = sa.Normal(uvA.X, uvA.Y).Normalized(), nB = sb.Normal(uvB.X, uvB.Y).Normalized();
                double dA = Vec3d.Dot(c - footA, nA) - wantA, dB = Vec3d.Dot(c - footB, nB) - wantB, dT = Vec3d.Dot(c - p, heading);
                if (Math.Max(Math.Abs(dA), Math.Max(Math.Abs(dB), Math.Abs(dT))) <= 1e-13 * (size + r))
                {
                    // (It must be touching, not just at the right height over the surface's tangent plane.)
                    if (Math.Abs(Vec3d.Distance(c, footA) - r) > 1e-9 * (size + r) || Math.Abs(Vec3d.Distance(c, footB) - r) > 1e-9 * (size + r)) throw DoesNotFit("the ball cannot touch both faces all the way along the edge");
                    var ball = new Ball(at, c, footA, footB, uvA, uvB);
                    if (keep) { balls[at] = ball; ballOn[at] = link; }
                    return ball;
                }
                // Three equations, three unknowns: the step that would put all three right if the faces were flat.
                double det = Vec3d.Dot(nA, Vec3d.Cross(nB, heading));
                if (it >= 60 || Math.Abs(det) < 1e-9) throw DoesNotFit("the ball cannot touch both faces all the way along the edge");
                c -= (Vec3d.Cross(nB, heading) * dA + Vec3d.Cross(heading, nA) * dB + Vec3d.Cross(nA, nB) * dT) / det;
            }
        }
        // A chamfer's cut on its way across the foot of another chamfer (see Bridge), a given part of the way: each
        // of its two ends that part of the way along its face, from where it was when the run left the edge before
        // to where it is when the run joins the edge after, straight in the face's own (u, v).
        Ball AcrossFoot(double at, Link link, double into, bool keep)
        {
            var bridge = link.Bridge!;
            double part = Math.Clamp(into / link.Length, 0, 1);
            Surface sa = link.A.Surface, sb = link.B.Surface;
            Vec2d uvA = bridge.A1 + (bridge.A2 - bridge.A1) * part, uvB = bridge.B1 + (bridge.B2 - bridge.B1) * part;
            Vec3d onA = sa.At(uvA.X, uvA.Y), onB = sb.At(uvB.X, uvB.Y);
            var cut = new Ball(at, onA + onB - (bridge.P1 + (bridge.P2 - bridge.P1) * part), onA, onB, uvA, uvB, true);
            if (keep) { balls[at] = cut; ballOn[at] = link; }
            return cut;
        }
        // The ball as it swings round a corner the run turns (see Turn), a given angle into the swing: it touches the
        // common face, and one point of it is on the rim. From that point to its centre it has turned the given
        // angle from where it started (kept square to the rim); which point of the rim it is, is found so that the
        // ball touches the common face.
        Ball Swing(double at, Link link, double into, bool keep)
        {
            var turn = link.Pivot!;
            var rim = turn.Rim.Curve!;
            var common = turn.Common.Surface;
            double want = (turn.Common.Sense ? 1 : -1) * (convex ? -r : r), angle = Math.Clamp(into, 0, turn.Angle);
            var axis = Vec3d.Cross(turn.N1, turn.N2).Normalized();
            var turned = turn.N1 * Math.Cos(angle) + Vec3d.Cross(axis, turn.N1) * Math.Sin(angle);
            var uv = turn.Uv;
            (double Off, Vec3d C, Vec3d Foot) Try(double tau)
            {
                Vec3d q = rim.At(tau), along = rim.Deriv(tau).Normalized(), n = (turned - along * Vec3d.Dot(turned, along)).Normalized(), c = q + n * r;
                uv = Nearest(common, c, uv);
                Vec3d foot = common.At(uv.X, uv.Y), normal = common.Normal(uv.X, uv.Y).Normalized();
                return (Vec3d.Dot(c - foot, normal) - want, c, foot);
            }
            // (The secant method, from where the rim's point would be if it moved evenly.)
            double span = turn.Rim.T1 - turn.Rim.T0, t0 = turn.Tau1 + (turn.Tau2 - turn.Tau1) * (angle / turn.Angle), t1 = t0 + 1e-4 * span;
            var g0 = Try(t0); var g1 = Try(t1);
            for (int it = 0; it < 60 && Math.Abs(g1.Off) > 1e-13 * (size + r) && g1.Off != g0.Off; it++)
            {
                double next = t1 - g1.Off * (t1 - t0) / (g1.Off - g0.Off);
                (t0, g0) = (t1, g1);
                t1 = next; g1 = Try(t1);
            }
            if (Math.Abs(g1.Off) > 1e-11 * (size + r) || Math.Abs(Vec3d.Distance(g1.C, g1.Foot) - r) > 1e-9 * (size + r)) throw DoesNotFit("the ball cannot swing round a corner of the run");
            var point = rim.At(t1);
            var ball = turn.RimIsB ? new Ball(at, g1.C, g1.Foot, point, uv, new Vec2d(t1, 0)) : new Ball(at, g1.C, point, g1.Foot, new Vec2d(t1, 0), uv);
            if (keep) { balls[at] = ball; ballOn[at] = link; }
            return ball;
        }
        // The (u, v) of the point of a surface nearest to c. A surface's Inverse gives that on most surfaces, but on a
        // cone it gives the point at c's own height along the axis, which is not the nearest. From any point of the
        // surface, though, the foot of the perpendicular from c on the tangent plane there is nearer the truth (on a
        // cone it is the truth: the tangent plane holds the whole straight line down the cone through that point).
        Vec2d Nearest(Surface surface, Vec3d c, Vec2d near)
        {
            var uv = Inverse(surface, c, near);
            // (A few steps on a cone; on a cylinder that has been squashed into an oval, as many as it takes.)
            for (int again = 0; again < 40; again++)
            {
                Vec3d foot = surface.At(uv.X, uv.Y), n = surface.Normal(uv.X, uv.Y).Normalized(), on = c - n * Vec3d.Dot(c - foot, n);
                if (Vec3d.Distance(on, foot) <= 1e-10 * (size + r)) break;
                uv = Inverse(surface, on, uv);
            }
            return uv;
        }
        // A surface's own Inverse, but on past the end of a surface that stops where its curve stops: a spline
        // pushed along a line has no surface beyond the spline's ends, and the ball rolled past the end of an edge
        // there (to run the round out through the face at the corner) needs one. The spline's last piece is a
        // polynomial, which carries on by its own formula; its nearest point to c is looked for along that, from
        // the end, by Newton's method.
        Vec2d Inverse(Surface surface, Vec3d c, Vec2d near)
        {
            var uv = surface.Inverse(c, near);
            if (surface is not ExtrusionSurface { Basis: BSpline3 spline } swept) return uv;
            double range = spline.Last - spline.First, t = uv.X, dd = swept.D.LengthSquared;
            if (t > spline.First + 1e-9 * range && t < spline.Last - 1e-9 * range) return uv;
            double end = t;
            // (Square to the push direction: the spline and c as seen along it.)
            Vec3d Flat(Vec3d w) => w - swept.D * (Vec3d.Dot(w, swept.D) / dd);
            for (int it = 0; it < 30; it++)
            {
                Vec3d off = Flat(c - spline.At(t)), d1 = Flat(spline.Deriv(t)), d2 = Flat(spline.Deriv2(t));
                double slope = Vec3d.Dot(d1, d1) - Vec3d.Dot(off, d2);
                if (!(slope > 0)) break;
                double step = Vec3d.Dot(off, d1) / slope;
                t += step;
                if (Math.Abs(t - end) > 0.5 * range) return uv;      // too far on to trust the last piece's formula
                if (Math.Abs(step) <= 1e-14 * range) break;
            }
            // (Only ever further out: inside its range the surface's own answer stands.)
            if (end <= spline.First + 1e-9 * range ? t >= end : t <= end) return uv;
            return new Vec2d(t, Vec3d.Dot(c - spline.At(t), swept.D) / dd);
        }
        // How far outside a face of the body a point is (inside: negative).
        static double Beyond(Face f, Vec3d p) => f.Surface.Offset(p, new Vec2d(double.NaN, double.NaN)) * (f.Sense ? 1 : -1);
        // How far a point of the round has left the stretch where the round is wanted, by passing through a face
        // at an end: out of the body where the body ends at those faces, into the body behind them where they
        // are a wall across the run (see End.Wall). (Where the edges between those faces are all bent the one way,
        // a point has left as soon as it is through any one of them: the farthest through counts.)
        // (The faces' outlines in their own (u, v), as they are asked for: see Inside.)
        Dictionary<Face, List<(Vec2d A, Vec2d B)>> outlines = new(ReferenceEqualityComparer.Instance);
        double Gone(End end, Vec3d p) => end.Fan.Max(f => Left(end, f, p));
        // How far a point has left through one of those faces. The round of another edge counts only across its own
        // width: a point whose nearest place on that round's surface lies off the round's face, past an edge along
        // which the round runs into a face that is itself a way out here, has not left through the round.
        double Left(End end, Face f, Vec3d p)
        {
            if (end.Smooth != null && ReferenceEquals(f, end.Third))
            {
                end.ThirdEdges ??= f.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).Where(x => !x.IsDegenerate && x.Curve != null).Distinct().ToList();
                end.HandsOver ??= end.ThirdEdges.Where(x => Between(shape, x).Any(u => !ReferenceEquals(u.F, f) && end.Fan.Skip(1).Any(g => ReferenceEquals(g, u.F)))).ToList();
                if (end.HandsOver.Count > 0)
                {
                    var uv = f.Surface.Inverse(p, new Vec2d(double.NaN, double.NaN));
                    if (!Inside(f, uv))
                    {
                        // Off the other round's face: past which of its edges?
                        var foot = f.Surface.At(uv.X, uv.Y);
                        Edge? nearest = null; double least = double.MaxValue;
                        foreach (var x in end.ThirdEdges)
                        {
                            double t = Math.Clamp(x.Curve!.ParamOf(foot, 0.5 * (x.T0 + x.T1)), x.T0, x.T1), d = Vec3d.Distance(x.At(t), foot);
                            if (d < least) { least = d; nearest = x; }
                        }
                        if (nearest != null && end.HandsOver.Any(x => ReferenceEquals(x, nearest))) return -size;
                    }
                }
            }
            return Beyond(f, p) * (end.Wall ? -1 : 1);
        }
        // (Whether a place of a face's surface is on the face.)
        bool Inside(Face f, Vec2d uv)
        {
            if (!outlines.TryGetValue(f, out var polygon)) outlines[f] = polygon = f.Loops.SelectMany(l => PlaneSplit.Polygon(l)).ToList();
            return Within(polygon, f.Surface, uv);
        }
        // How far past an open end the ball has to be rolled for its whole arc to be clear of the faces at the corner.
        // (In steps of the radius along the edge's direction at its end; the run is measured by the edges' own
        // parameters, so a step is the radius over the speed of the end edge's curve there.)
        double RunOut(End? end, bool atStart)
        {
            // (A round that narrows to a point at the corner ends there: it is not rolled on past it.)
            if (end == null || end.Fades) return 0;
            // (Nor one that stops there with a flat end, see End.Stops, or on the ball in the corner, see End.Meets.)
            if (end.Stops || end.Meets) return 0;
            {
                var link = atStart ? links[0] : links[^1];
                double step = r / link.E.Curve!.Deriv(link.T(atStart ? 0 : link.Length)).Length, last = double.NegativeInfinity;
                for (int steps = 1; steps <= 24; steps++)
                {
                    double past = steps * step;
                    var (arc, angle) = At(atStart ? -past : length + past).Section();
                    var gone = new[] { 0, 0.25, 0.5, 0.75, 1 }.Select(u => Gone(end, arc.At(u * angle))).ToList();
                    if (gone.All(g => g > 0.1 * r)) return past;
                    // The ball has to be on its way out through the face with every step. Where it is not (round a
                    // circle it may be heading away from the face first, to come out through it a long way round, at
                    // some other place altogether), the round does not end at this corner by running out.
                    if (gone.Sum() < last) break;
                    last = gone.Sum();
                }
                // Not clear by a tenth of the radius at any whole step: looked for again in quarter steps and by
                // less, for a face the edge leaves at a shallow angle. (Along an arc whose wall the face at its end
                // all but touches, the ball's path swings out through that face and back within a step or two, and
                // is never far outside it: at 13 degrees, with a radius a quarter of the arc's, by a tenth of the
                // radius at most.) The first way is tried first so that what it finds stays what it was.
                last = double.NegativeInfinity;
                for (int steps = 1; steps <= 96; steps++)
                {
                    double past = 0.25 * steps * step;
                    var (arc, angle) = At(atStart ? -past : length + past).Section();
                    var gone = new[] { 0, 0.25, 0.5, 0.75, 1 }.Select(u => Gone(end, arc.At(u * angle))).ToList();
                    if (gone.All(g => g > 0.03 * r)) return past;
                    if (gone.Sum() < last) break;
                    last = gone.Sum();
                }
            }
            if (_onlyTheEnds) throw new EndsTried { NotClearAt = end!.Corner };
            throw NotYet("a round that does not run out through the face at the end of the edge");
        }
        // ---- the corners the run turns ----

        // At such a corner the ball leaves the edge it came along where its touching point on that edge's far face
        // reaches the rim (the face ends there); it joins the next edge where its touching point on that edge's far
        // face has come to the rim. Between the two it swings. Where the rim is square to the common face those
        // places are at the corner itself; where it leans, a little before or beyond the corner (the edges' own
        // curves are carried on for that). The two edges are rolled between those places only.
        for (int i = 0; i < count; i++)
        {
            if (links[i].Pivot is not { } turn) continue;
            int prevAt = (i + count - 1) % count, nextAt = (i + 1) % count;
            var rim = turn.Rim.Curve!;
            Coedge RimOn(Face f) => f.Loops.SelectMany(l => l.Coedges).First(c => ReferenceEquals(c.Edge, turn.Rim));
            (double T, Ball Ball) Reach(Link link, bool atItsEnd)
            {
                // (Whether the corner is at the end of the edge's own parameter range, or at its start.)
                bool up = link.Forward == atItsEnd;
                var face = turn.RimIsB ? link.B : link.A;
                var on = RimOn(face);
                double corner = up ? link.E.T1 : link.E.T0, step = 0.25 * r / link.E.Curve!.Deriv(corner).Length * (up ? 1 : -1);
                // How far inside its face (from the rim, along the face) the ball's touching point is.
                (double In, Ball Ball) Inside(double t)
                {
                    var ball = Roll(link, t);
                    var x = turn.RimIsB ? ball.B : ball.A; var uv = turn.RimIsB ? ball.UvB : ball.UvA;
                    double tau = rim.ParamOf(x, 0.5 * (turn.Rim.T0 + turn.Rim.T1));
                    // (A face lies to the left of its boundary, seen with the surface's own normal up.)
                    var into = Vec3d.Cross(face.Surface.Normal(uv.X, uv.Y).Normalized(), rim.Deriv(tau).Normalized() * (on.Forward ? 1 : -1)).Normalized();
                    return (Vec3d.Dot(x - rim.At(tau), into), ball);
                }
                double a = corner; var ga = Inside(a);
                double b = a; var gb = ga;
                // (Looked for outwards from the corner if the point is still inside the face there, inwards if not.)
                double way = ga.In > 0 ? step : -step;
                for (int n = 1; gb.In * ga.In > 0; n++)
                {
                    if (n > 24) throw NotYet("a corner the run turns where the ball does not come to the edge it has to swing round");
                    (a, ga) = (b, gb);
                    b = corner + way * n; gb = Inside(b);
                }
                // (Between the two: the secant's guess where it falls well inside, the middle otherwise.)
                for (int it = 0; it < 200 && Math.Min(Math.Abs(ga.In), Math.Abs(gb.In)) > 1e-13 * (size + r) && a != b; it++)
                {
                    double m = b - gb.In * (b - a) / (gb.In - ga.In);
                    if (!(Math.Abs(m - a) > 0.05 * Math.Abs(b - a) && Math.Abs(m - b) > 0.05 * Math.Abs(b - a))) m = 0.5 * (a + b);
                    var gm = Inside(m);
                    if (gm.In * ga.In > 0) (a, ga) = (m, gm); else (b, gb) = (m, gm);
                }
                if (Math.Abs(ga.In) < Math.Abs(gb.In)) { b = a; gb = ga; }
                if (Math.Abs(gb.In) > 1e-10 * (size + r)) throw NotYet("a corner the run turns where the ball does not come to the edge it has to swing round");
                return (b, gb.Ball);
            }
            var (t1, ball1) = Reach(links[prevAt], true);
            var (t2, ball2) = Reach(links[nextAt], false);
            Vec3d rim1 = turn.RimIsB ? ball1.B : ball1.A, rim2 = turn.RimIsB ? ball2.B : ball2.A;
            turn.Tau1 = rim.ParamOf(rim1, 0.5 * (turn.Rim.T0 + turn.Rim.T1)); turn.Tau2 = rim.ParamOf(rim2, turn.Tau1);
            turn.N1 = (ball1.C - rim1).Normalized(); turn.N2 = (ball2.C - rim2).Normalized();
            turn.Angle = Math.Atan2(Vec3d.Cross(turn.N1, turn.N2).Length, Vec3d.Dot(turn.N1, turn.N2));
            turn.Uv = turn.RimIsB ? ball1.UvA : ball1.UvB;
            if (!(turn.Angle > 1e-3) || turn.Angle > Math.PI - 1e-3) throw NotYet("a corner the run turns where the two faces that end there stand nearly in one plane");
            // (Both touching points must be on the rim itself, between its ends.)
            foreach (double tau in new[] { turn.Tau1, turn.Tau2 })
                if (tau < turn.Rim.T0 - 1e-9 * (turn.Rim.T1 - turn.Rim.T0) || tau > turn.Rim.T1 + 1e-9 * (turn.Rim.T1 - turn.Rim.T0)) throw DoesNotFit("it is too large for the edge at a corner the run turns");
            links[prevAt] = links[prevAt].Forward ? links[prevAt] with { Hi = t1 } : links[prevAt] with { Lo = t1 };
            links[nextAt] = links[nextAt].Forward ? links[nextAt] with { Lo = t2 } : links[nextAt] with { Hi = t2 };
        }
        // ---- across the foot of another chamfer ----

        // The edge before such a foot is rolled as far as the place where its cut's end on the face that stops
        // there comes to that face's edge with the other chamfer; the edge after, from the like place on. (Near
        // the corner where the edge meets the foot: before it where the other chamfer's side line leans back over
        // the edge, beyond it where the line leans away, the edge's own curve carried on for that.)
        for (int i = 0; i < count; i++)
        {
            if (links[i].Bridge is not { } bridge) continue;
            if (!closed && (i == 0 || i == count - 1)) throw NotYet("a chamfer that ends on the foot of another");
            int prevAt = (i + count - 1) % count, nextAt = (i + 1) % count;
            if (links[prevAt].Bridge != null || links[nextAt].Bridge != null || links[prevAt].Pivot != null || links[nextAt].Pivot != null) throw NotYet("a chamfer carried across the feet of two others at once");
            (double T, Ball Ball) Comes(Link link, bool atItsEnd, Edge line)
            {
                // (Whether the corner is at the end of the edge's own parameter range, or at its start.)
                bool up = link.Forward == atItsEnd;
                var face = bridge.FootIsB ? link.B : link.A;
                var on = face.Loops.SelectMany(l => l.Coedges).First(c => ReferenceEquals(c.Edge, line));
                double corner = up ? link.E.T1 : link.E.T0, step = 0.25 * r / link.E.Curve!.Deriv(corner).Length * (up ? 1 : -1);
                // How far inside its face (from that edge, along the face) the cut's end is.
                (double In, Ball Ball) Inside(double t)
                {
                    var ball = Roll(link, t);
                    var x = bridge.FootIsB ? ball.B : ball.A; var uv = bridge.FootIsB ? ball.UvB : ball.UvA;
                    double tau = line.Curve!.ParamOf(x, 0.5 * (line.T0 + line.T1));
                    // (A face lies to the left of its boundary, seen with the surface's own normal up.)
                    var into = Vec3d.Cross(face.Surface.Normal(uv.X, uv.Y).Normalized(), line.Curve.Deriv(tau).Normalized() * (on.Forward ? 1 : -1)).Normalized();
                    return (Vec3d.Dot(x - line.Curve.At(tau), into), ball);
                }
                double a = corner; var ga = Inside(a);
                double b = a; var gb = ga;
                // (Looked for outwards from the corner if the end is still inside the face there, inwards if not.)
                double way = ga.In > 0 ? step : -step;
                for (int n = 1; gb.In * ga.In > 0; n++)
                {
                    if (n > 24) throw NotYet("a chamfer whose side does not come to the side of the chamfer it is carried across");
                    (a, ga) = (b, gb);
                    b = corner + way * n; gb = Inside(b);
                }
                for (int it = 0; it < 200 && Math.Min(Math.Abs(ga.In), Math.Abs(gb.In)) > 1e-13 * (size + r) && a != b; it++)
                {
                    double m = b - gb.In * (b - a) / (gb.In - ga.In);
                    if (!(Math.Abs(m - a) > 0.05 * Math.Abs(b - a) && Math.Abs(m - b) > 0.05 * Math.Abs(b - a))) m = 0.5 * (a + b);
                    var gm = Inside(m);
                    if (gm.In * ga.In > 0) (a, ga) = (m, gm); else (b, gb) = (m, gm);
                }
                if (Math.Abs(ga.In) < Math.Abs(gb.In)) { b = a; gb = ga; }
                if (Math.Abs(gb.In) > 1e-10 * (size + r)) throw NotYet("a chamfer whose side does not come to the side of the chamfer it is carried across");
                return (b, gb.Ball);
            }
            var lines = bridge.FootIsB ? joinsB : joinsA;
            var (t1, cut1) = Comes(links[prevAt], true, lines[i]!);
            var (t2, cut2) = Comes(links[nextAt], false, lines[nextAt]!);
            // (The edge's own point there, as the cut was measured from it.)
            (bridge.P1, bridge.P2) = (cut1.A + cut1.B - cut1.C, cut2.A + cut2.B - cut2.C);
            // (Each end of the cut has to move on across the foot.)
            if (Vec3d.Distance(cut1.A, cut2.A) <= 1e-6 * r || Vec3d.Distance(cut1.B, cut2.B) <= 1e-6 * r) throw NotYet("a chamfer carried across the foot of another that is no wider than a point");
            // Where those ends are on the foot's own two faces: on the face the edges share, where the cuts have
            // them (the second on the same turn of the face as the first); on the other chamfer's face, the same
            // points looked for from where the foot starts.
            Vec2d At1(Surface surface, Vec3d p, Vec2d from) { var uv = Nearest(surface, p, from); if (Vec3d.Distance(surface.At(uv.X, uv.Y), p) > 1e-9 * size) throw NotYet("a chamfer whose side does not come to the side of the chamfer it is carried across"); return uv; }
            var foot = links[i];
            double t0 = foot.T(0);
            bridge.A1 = At1(foot.A.Surface, cut1.A, bridge.FootIsB ? cut1.UvA : foot.OnA.Pcurve.At(t0)); bridge.A2 = At1(foot.A.Surface, cut2.A, bridge.A1);
            bridge.B1 = At1(foot.B.Surface, cut1.B, bridge.FootIsB ? foot.OnB.Pcurve.At(t0) : cut1.UvB); bridge.B2 = At1(foot.B.Surface, cut2.B, bridge.B1);
            links[prevAt] = links[prevAt].Forward ? links[prevAt] with { Hi = t1 } : links[prevAt] with { Lo = t1 };
            links[nextAt] = links[nextAt].Forward ? links[nextAt] with { Lo = t2 } : links[nextAt] with { Hi = t2 };
        }
        if (links.Any(l => l.Pivot != null || l.Bridge != null))
        {
            double from = 0;
            for (int i = 0; i < count; i++)
            {
                if (!links[i].Beyond && !(links[i].Length > 1e-9 * (links[i].E.T1 - links[i].E.T0))) throw DoesNotFit("an edge is no longer than what the corners at its ends take up");
                links[i] = links[i] with { Start = from };
                from += links[i].Length;
            }
            length = from;
        }
        // A round that stops with a flat end where its faces are not flat (see End.Open): the run is rolled to the
        // ball whose arc lies in a plane through the corner, and not to the ball put down at the corner.
        if (StopsOnRound && !flat && !closed)
        {
            bool moved = false;
            Edge? needStart = null, needEnd = null;
            foreach (bool first in new[] { true, false })
            {
                var stop = first ? startEnd : endEnd;
                if (stop is not { Stops: true } || stop.Landed) continue;
                int li = first ? 0 : count - 1;
                var link = links[li];
                if (link.Pivot != null || link.Bridge != null) continue;
                double t0 = link.T(first ? 0 : link.Length);
                var curve = link.E.Curve!;
                Ball Down(double t)
                {
                    // (Past the edge's own end: on its curve carried on, as a ball rolled on past a corner is led.)
                    bool beyond = t < link.E.T0 || t > link.E.T1;
                    var along = beyond ? Onward(curve) : curve;
                    return Put(double.NaN, link, t, along.At(t), along.Deriv(t).Normalized() * (link.Forward ? 1 : -1), false);
                }
                // How far the corner is from the plane of a ball's arc.
                double Off(Ball b) => Vec3d.Dot(stop.Corner.P - b.C, Vec3d.Cross(b.A - b.C, b.B - b.C).Normalized());
                var here = Down(t0);
                bool sideIsA = stop.Smooth == false;
                var seam = sideIsA ? stop.WithB : stop.WithA;
                // (Between flat faces it is the ball at the corner, touching the shared edge: the stop as it always was.)
                {
                    Vec3d onSeam = sideIsA ? here.B : here.A;
                    double on = seam.Curve!.ParamOf(onSeam, 0.5 * (seam.T0 + seam.T1));
                    if ((sideIsA ? stop.A : stop.B).Surface is PlaneSurface && Vec3d.Distance(seam.At(on), onSeam) <= 2e-8 * size + fit && Math.Abs(Off(here)) <= 2e-8 * size + fit) continue;
                }
                // Whether a ball has left the round it follows: it touches that round's surface off the round's face,
                // past the line along which the round runs into the face at the corner.
                var followed = sideIsA ? stop.B : stop.A;
                bool OffTheRound(Ball b)
                {
                    var p = sideIsA ? b.B : b.A;
                    if (Inside(followed, followed.Surface.Inverse(p, new Vec2d(double.NaN, double.NaN)))) return false;
                    Edge? nearest = null; double least = double.MaxValue;
                    foreach (var x in followed.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).Where(x => !x.IsDegenerate && x.Curve != null).Distinct())
                    {
                        double t = Math.Clamp(x.Curve!.ParamOf(p, 0.5 * (x.T0 + x.T1)), x.T0, x.T1), d = Vec3d.Distance(x.At(t), p);
                        if (d < least) { least = d; nearest = x; }
                    }
                    return ReferenceEquals(nearest, seam) && least > 1e-6 * r;
                }
                // The ball at the corner has: from that line on the true ball is rolled on the face at the corner
                // (see End.Landed). Taken where that face is flat and the face that goes on past is a cone that
                // stands square to it: the flat end is then the arc of the ball put down at the corner between
                // those two, in the plane through the corner and the cone's axis, and no end of the run is moved
                // (so the run may turn corners on its way, as any other does). Held against the rule's own sum
                // there (StopTests: the wall of a hole in a block with a cone standing in it) and nowhere else: an
                // upright post in the cone's place would be the same thing, and nothing has been held against it.
                if (OffTheRound(here))
                {
                    var on = (sideIsA ? stop.A : stop.B).Surface;
                    bool square = stop.Carries != null && stop.Fan[0].Surface is PlaneSurface level && on is ConeSurface cone && Vec3d.Cross(cone.C.Normalized(), Vec3d.Cross(level.X, level.Y).Normalized()).Length <= 1e-9;
                    if (!square) throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, and comes onto the face at the corner before it stops, other than onto a flat that a cone stands square to");
                    if (first) needStart = stop.Carries; else needEnd = stop.Carries;
                    continue;
                }
                // (Held against the rule's own sum, and so taken, only where the face at the corner is flat and the
                // face that goes on past it is a cylinder or a cone that stands square to the flat (a boss with a
                // flat top standing out of the side of an upright post or cone: StopTests); or, where the round
                // runs beside the round of a straight edge here (a lug's: a round cylinder), a round cone that
                // stands along the flat, or a ball, on which every flat is the same but for how far from the
                // middle it cuts (LugTests). A boss on a ball, whose rim's round is not a straight edge's, is not
                // among them: nothing holds it yet.)
                {
                    var past = (sideIsA ? stop.A : stop.B).Surface;
                    bool held = false;
                    if (stop.Fan[0].Surface is PlaneSurface top)
                    {
                        var normal = Vec3d.Cross(top.X, top.Y).Normalized();
                        bool lug = (sideIsA ? stop.B : stop.A).Surface is CylinderSurface beside && beside.TryRound(out _, out _);
                        if (past is CylinderSurface post) held = Vec3d.Cross(post.C.Normalized(), normal).Length <= 1e-9;
                        else if (past is ConeSurface cone) held = Vec3d.Cross(cone.C.Normalized(), normal).Length <= 1e-9 || (lug && cone.TryRound(out _) && Math.Abs(Vec3d.Dot(cone.C.Normalized(), normal)) <= 1e-9);
                        else if (past is SphereSurface ball) held = lug && ball.TryRound(out _);
                    }
                    if (!held)
                        throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, other than beside a flat on the side of a cylinder or cone that stands square to it, or, next to a straight edge's round, beside a flat on a ball or along a cone");
                }
                double speed = curve.Deriv(t0).Length;
                if (!(speed > 0)) throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, on an edge that stands still at the corner");
                double step = 0.05 * r / speed, g0 = Off(here), lo = double.NaN, hi = double.NaN, glo = 0, ghi = 0;
                // (Looked for both ways along the edge, a twentieth of the radius at a time, up to one radius.)
                for (int nth = 1; nth <= 20 && double.IsNaN(lo); nth++)
                    foreach (int way in new[] { -1, 1 })
                    {
                        double t = t0 + way * nth * step, nearer = t0 + way * (nth - 1) * step;
                        double g, gb;
                        try { g = Off(Down(t)); gb = nth == 1 ? g0 : Off(Down(nearer)); }
                        catch (KernelException) { continue; }
                        if (g == 0 || (g < 0) != (gb < 0)) { lo = nearer; hi = t; glo = gb; ghi = g; break; }
                    }
                if (double.IsNaN(lo)) throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, where no cross-section of the round passes through the corner");
                for (int it = 0; it < 100 && Math.Abs(hi - lo) > 1e-14 * (1 + Math.Abs(t0)); it++)
                {
                    double mid = lo - glo * (hi - lo) / (ghi - glo);
                    if (!(Math.Abs(mid - lo) > 0.05 * Math.Abs(hi - lo) && Math.Abs(mid - hi) > 0.05 * Math.Abs(hi - lo))) mid = 0.5 * (lo + hi);
                    double gm = Off(Down(mid));
                    if ((gm < 0) == (glo < 0)) { lo = mid; glo = gm; } else { hi = mid; ghi = gm; }
                }
                double found = Math.Abs(glo) <= Math.Abs(ghi) ? lo : hi;
                if (Math.Abs(Off(Down(found))) > 2e-8 * size + fit) throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, where no cross-section of the round passes through the corner");
                // (The ball found must still be on the round it follows: one that touches it past its line with the
                // face at the corner touches nothing that is there.)
                if (OffTheRound(Down(found))) throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, and comes onto the face at the corner between the corner and where it stops");
                bool low = first == link.Forward;
                links[li] = low ? link with { Lo = found } : link with { Hi = found };
                if (!(links[li].Length > 0.5 * link.Length)) throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, on an edge too short for it");
                stop.Open = true; moved = true;
            }
            // (Made again with the edge beyond in the run, standing at the corner: see End.Landed.)
            if (needStart != null || needEnd != null)
                return Rolled(k, shape, e, r, replaced, known, flat, r2, picked, whole, mergeStart, mergeEnd, bridged, crossed, seamsLooked, overStart ?? needStart, overEnd ?? needEnd);
            if (moved)
            {
                if (links.Any(l => l.Pivot != null || l.Bridge != null)) throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, on a run that turns a corner");
                double from = 0;
                for (int i = 0; i < count; i++) { links[i] = links[i] with { Start = from }; from += links[i].Length; }
                length = from;
                balls.Clear(); ballOn.Clear();
            }
        }
        double before0 = RunOut(startEnd, true), after1 = RunOut(endEnd, false);
        if (_onlyTheEnds) throw new EndsTried();

        // ---- where the new faces are divided ----

        // Where the curve the ball leaves on a face crosses that face's seam: the place along the run, near the
        // corner the seam ends at, at which the ball touches the face on the seam's own line of constant u.
        double? Crossing(Face f, Edge? seam, bool first, double corner)
        {
            if (seam == null) return null;
            var line = f.Loops.SelectMany(l => l.Coedges).First(c => ReferenceEquals(c.Edge, seam)).Pcurve as Line2;
            // The seam is one of the face's own lines: of constant u (a cylinder's, a ball's, the one round a ring's
            // tube) or of constant v (the one round a ring's axis). What comes round to itself across it is that
            // coordinate, after one turn of the surface, or, on a closed spline pulled out straight, after the
            // spline's whole length.
            bool upright = line != null && line.D.X == 0, level = line != null && line.D.Y == 0 && !upright;
            double turn = upright ? RoundIn(f.Surface).U : level ? RoundIn(f.Surface).V : 0;
            if (line == null || !(upright || level) || !(turn > 0)) throw NotYet("a face whose seam is not one of its own lines");
            double Off(double at)
            {
                var uv = first ? At(at).UvA : At(at).UvB;
                double u = upright ? uv.X - line.P.X : uv.Y - line.P.Y;
                return u - Math.Round(u / turn) * turn;
            }
            // Where the secant method strays (below): the crossing looked for step by step, away from the corner
            // both ways, to the first place where the ball's point passes from one side of the seam to the other
            // (not where it comes round to the seam's far side, half a turn off, which is no crossing).
            double? Sought()
            {
                double Beside(double at)
                {
                    var ball = On(at, LinkAt(at), keep: false);
                    var uv = first ? ball.UvA : ball.UvB;
                    double u = upright ? uv.X - line.P.X : uv.Y - line.P.Y;
                    return u - Math.Round(u / turn) * turn;
                }
                double step = length / 200, here = Beside(corner);
                double[] at = { corner, corner }, was = { here, here };
                for (int n = 1; n <= 100; n++)
                    for (int way = 0; way < 2; way++)
                    {
                        double a = at[way], ga = was[way], b = corner + (way == 0 ? n : -n) * step, gb = Beside(b);
                        at[way] = b; was[way] = gb;
                        if (!(ga * gb <= 0) || Math.Abs(ga) + Math.Abs(gb) > 0.25 * turn) continue;
                        for (int it = 0; it < 100 && Math.Abs(b - a) > 1e-14 * length; it++)
                        {
                            double m = 0.5 * (a + b), gm = Beside(m);
                            if (ga * gm <= 0) (b, gb) = (m, gm); else (a, ga) = (m, gm);
                        }
                        double found = Math.Abs(ga) < Math.Abs(gb) ? a : b;
                        return Math.Abs(Off(found)) <= 1e-10 * turn ? found : null;
                    }
                return null;
            }
            // The secant method, from the corner.
            double t0 = corner, g0 = Off(t0);
            if (Math.Abs(g0) <= 1e-13 * turn) return t0;
            double t1 = corner + length / 256, g1 = Off(t1);
            for (int it = 0; it < 60 && Math.Abs(g1) > 1e-13 * turn && g1 != g0; it++)
            {
                double next = t1 - g1 * (t1 - t0) / (g1 - g0);
                if (Math.Abs(next - corner) > 0.25 * length) return Sought() ?? throw NotYet("a seam that the round does not cross near the edge's corner");
                (t0, g0) = (t1, g1);
                (t1, g1) = (next, Off(next));
            }
            if (Math.Abs(g1) > 1e-10 * turn) throw NotYet("a seam that the round does not cross cleanly");
            return t1;
        }
        // Where the curve the ball leaves on a side passes from one face of a chain to the next: the place along the
        // run, near the corner, at which the ball touches that side on the edge between the two faces. At the corner
        // itself, where that edge lies in the plane the ball's arc is in there (the upright edges of an extruded
        // outline, under its top edge). Not otherwise: the flank of a thread is made in pieces that join along
        // straight lines through the axis, the ball rolled along the thread's edge leans with the thread, and it
        // touches the flank on such a line a hundredth of a millimetre along the run from where the line starts.
        double? Meeting(Edge? join, bool first, double corner)
        {
            if (join == null) return null;
            // How far to the side of the join the ball touches: measured across the join, along the way the run goes.
            var heading = Heading(LinkAt(corner), 0);
            bool fromStart = Vec3d.Distance(join.At(join.T0), At(corner).C) <= Vec3d.Distance(join.At(join.T1), At(corner).C);
            double Off(double at)
            {
                // (A ball put down to look with, not one of the round's own: the last ones looked with are a
                // hundred-millionth of the run from the place found, nearer the edge between the faces than a
                // face's outline is known.)
                var ball = balls.TryGetValue(at, out var have) ? have : On(at, LinkAt(at), keep: false);
                var p = first ? ball.A : ball.B;
                double t = join.Curve!.ParamOf(p, fromStart ? join.T0 : join.T1);
                var along = join.Curve.Deriv(t).Normalized();
                var across = heading - along * Vec3d.Dot(heading, along);
                return Vec3d.Dot(p - join.Curve.At(t), across.Normalized());
            }
            // The secant method, from the corner. (How far from the corner the place may be: a quarter of the run,
            // or anywhere along the edge before the corner or the edge after it. The ball's touching point passes
            // the edge between the two faces well away from the corner where the run meets that edge at a slant.)
            int afterAt = Math.Max(0, links.FindLastIndex(l => l.Start <= corner));
            double reachOn = links[afterAt].Length, reachBack = afterAt > 0 || closed ? links[(afterAt + count - 1) % count].Length : 0;
            double t0 = corner, g0 = Off(t0);
            if (Math.Abs(g0) <= 1e-10 * size) return t0;
            double t1 = corner - g0, g1 = Off(t1);
            for (int it = 0; it < 60 && Math.Abs(g1) > 1e-12 * size && g1 != g0; it++)
            {
                double next = t1 - g1 * (t1 - t0) / (g1 - g0);
                if (Math.Abs(next - corner) > 0.25 * length && !(next >= corner - reachBack && next <= corner + reachOn)) throw NotYet("an edge between two faces beside the run that the round does not cross near the corner it starts at");
                (t0, g0) = (t1, g1);
                (t1, g1) = (next, Off(next));
            }
            if (Math.Abs(g1) > 1e-10 * size) throw NotYet("an edge between two faces beside the run that the round does not cross cleanly");
            return t1;
        }
        // The new faces are divided wherever a seam is crossed (each face's outline has to have a corner where its
        // seam ends), at every old corner along the run that has no seam, and, on a closed run, at two places at
        // least so that no new face closes on itself. Two crossings that fall together (the usual case: both seams
        // in one plane with the corner) are one place.
        var cuts = new List<double>();
        double Apart(double x, double y) { double d = Math.Abs(x - y); if (!closed) return d; d %= length; return Math.Min(d, length - d); }
        double Cut(double at, bool swing = false)
        {
            if (closed) at -= Math.Floor(at / length) * length;
            foreach (double have in cuts)
            {
                if (Apart(have, at) <= 1e-9 * length) return have;
                // (The two ends of a swing round a corner are as close together as they are.)
                // (Two that are close but apart leave a stretch between them, a round face of its own a few
                // thousandths of a millimetre long: so it is at the bottom of a thread, where the edge between two
                // pieces of the flank and the edge between two pieces of the groove's floor start at one corner and
                // lean differently. Closer than a hundred-thousandth of the run they are not told apart safely.)
                if (!swing && Apart(have, at) < 1e-5 * length) throw NotYet("two seams that the round crosses very close together");
            }
            cuts.Add(at);
            return at;
        }
        var cutsA = new double[count]; var cutsB = new double[count];
        for (int i = closed ? 0 : 1; i < count; i++)
        {
            var prior = links[(i + count - 1) % count];
            // Where the run turns a corner: divided where the swing starts and where it ends. The ball the edge
            // before leaves off with has to be the very ball the swing starts with, and so at its end.
            if (links[i].Pivot != null || prior.Pivot != null || links[i].Bridge != null || prior.Bridge != null)
            {
                cutsA[i] = cutsB[i] = Cut(links[i].Start, swing: true);
                Ball here = On(links[i].Start, links[i], keep: false), there = On(i == 0 ? length : links[i].Start, prior, keep: false);
                if (Vec3d.Distance(here.C, there.C) > 1e-9 * size || Vec3d.Distance(here.A, there.A) > 1e-9 * size || Vec3d.Distance(here.B, there.B) > 1e-9 * size)
                    throw NotYet("a corner the run turns where the ball's swing does not meet the rounds either side of it");
                continue;
            }
            double? crossA = Crossing(links[i].A, seamsA[i], true, links[i].Start), crossB = Crossing(links[i].B, seamsB[i], false, links[i].Start);
            // (Where the run passes to a new face on a side, that side is divided where the ball touches the edge
            // between the two faces: at the corner itself, or next to it.)
            double? meetA = Meeting(joinsA[i], true, links[i].Start), meetB = Meeting(joinsB[i], false, links[i].Start);
            cutsA[i] = Cut(meetA ?? crossA ?? crossB ?? meetB ?? links[i].Start);
            cutsB[i] = Cut(meetB ?? crossB ?? crossA ?? meetA ?? links[i].Start);
            if (joinsA[i] == null && joinsB[i] == null) continue;
            // At such a corner the round along the edge before and the round along the edge after must be one
            // round: the ball touching the faces of the one has to be the ball touching the faces of the other.
            // It is, where the new face is the old one carried on (a prism's flat side running into its curved
            // side: the ball touches both on the line they share).
            // (Where one of the faces is itself a fitted surface, a round made before, the two balls can agree no
            // better than that surface is known, which is to `fit`: a ball rolled from the round an outside edge was
            // given on to the cone that round runs into touches the two 0.00000003 mm apart where they share
            // their tangent plane. Four times the fit is allowed there, still within what an edge may be off its
            // face. Between faces that are exact, as before.)
            bool fitted = new[] { links[i].A, links[i].B, prior.A, prior.B }.Any(f => f.Surface is LoftSurface);
            double agree = 1e-10 * size + (fitted ? 4 * fit : 0);
            // (And with Blend.BesideRounds said, the second go of rounds in two goes: where the ball touches such
            // a fitted round is its centre brought down onto the round, and moves with the round's direction
            // there, which is good to a third of a millionth of a radian. The two balls' centres agreed to
            // 0.000000005 to 0.00000002 mm where the inside round of a boss passes from the boss's side onto
            // the round of its rim, and their touching points to 0.00000008 to 0.00000014: within the four fits
            // at one radius and outside them at the next. The touching points are allowed a millionth of the
            // radius more, as Blend.CarriesOn allows the faces a millionth; the centres what they were.)
            double touch = agree + (fitted && Blend.BesideRounds ? 1e-6 * r : 0);
            bool Same(Ball x, Ball y) => Vec3d.Distance(x.C, y.C) <= agree && Vec3d.Distance(x.A, y.A) <= touch && Vec3d.Distance(x.B, y.B) <= touch;
            if (Same(On(links[i].Start, links[i], keep: false), On(i == 0 ? length : links[i].Start, prior, keep: false))) continue;
            // Where two faces only share a tangent plane along their common edge and bend differently beyond it
            // (a flat top and the bead round it, where a hole comes up through both), the ball's touching point
            // passes from the one to the other a little before the corner or a little after it: where it is on
            // the edge between them, the place Meeting has found. Between that place and the corner the ball is on
            // one edge of the run and touches, on that side, the face beside the other: the next edge's face from
            // the meeting place on, if that comes before the corner, or the last edge's face up to it, if it
            // comes after. There, where the two faces have the one tangent plane, the ball that touches the one
            // is the ball that touches the other, and the two rounds are one.
            double corner = links[i].Start;
            var differs = NotYet("a run that passes onto a face that bends differently from the one before it");
            // (Not next to a seam as well: where the ball crosses that was worked out with the edges' own faces.)
            if (seamsA[i] != null || seamsB[i] != null) throw differs;
            var met = new List<double>();
            foreach (var (meet, join, first) in new[] { (meetA, joinsA[i], true), (meetB, joinsB[i], false) })
            {
                if (meet is not { } at || join == null || Math.Abs(at - corner) <= 1e-9 * length) continue;
                // (The face lent, and where on it the corner is: by the line the edge between the two faces has on it.)
                var face = at < corner ? (first ? links[i].A : links[i].B) : (first ? prior.A : prior.B);
                var on = face.Loops.SelectMany(l => l.Coedges).First(c => ReferenceEquals(c.Edge, join));
                var near = on.Pcurve.At(ReferenceEquals(join.V0, links[i].From) ? join.T0 : join.T1);
                double from = Math.Min(at, corner), to = Math.Max(at, corner);
                // (Before the start of a closed run is the end of its last turn.)
                if (closed && from < 0) { from += length; to += length; at += length; }
                if (!(from >= 0 && to <= length)) throw differs;
                lent.Add((from, to, first, face, near));
                met.Add(at);
            }
            if (met.Count == 0) throw differs;
            // (The balls put down there so far touched the edges' own faces.)
            foreach (double key in balls.Keys.ToList())
            {
                double along = closed ? key - Math.Floor(key / length) * length : key;
                if (lent.Skip(lent.Count - met.Count).Any(x => along >= x.From - 1e-9 * length && along <= x.To + 1e-9 * length)) { balls.Remove(key); ballOn.Remove(key); }
            }
            foreach (double at in met)
            {
                double nudge = 1e-6 * Math.Abs(at - corner - (closed && at - corner > 0.5 * length ? length : 0));
                if (!Same(On(at, LinkAt(at - nudge), keep: false), On(at, LinkAt(at + nudge), keep: false))) throw differs;
            }
        }
        if (closed && cuts.Count == 1) Cut(cuts[0] + length / 2);
        cuts.Sort();
        if (!closed && cuts.Any(c => c <= 1e-3 * length * (links.Any(l => l.Pivot != null) ? 1e-3 : 1) || c >= length * (1 - 1e-3 * (links.Any(l => l.Pivot != null) ? 1e-3 : 1)))) throw NotYet("a seam that the round crosses at the very end of the edge");
        // Divisions taken out again next to an open end (see Run): each with whether the first side, and the
        // second, still needs a corner there (a seam or the edge between two faces ends at it).
        var marks = new List<(double At, bool OnA, bool OnB)>();
        if (mergeStart + mergeEnd > 0)
        {
            if (closed || links.Any(l => l.Pivot != null) || cuts.Count < mergeStart + mergeEnd) throw NotYet("a round with no division to take out");
            bool Needs(double cut, bool first) => Enumerable.Range(1, count - 1).Any(i => Apart(first ? cutsA[i] : cutsB[i], cut) <= 1e-9 * length && ((first ? seamsA[i] : seamsB[i]) != null || (first ? joinsA[i] : joinsB[i]) != null));
            var out_ = cuts.Take(mergeStart).Concat(cuts.Skip(cuts.Count - mergeEnd)).ToList();
            foreach (double cut in out_) marks.Add((cut, Needs(cut, true), Needs(cut, false)));
            cuts.RemoveAll(out_.Contains);
        }
        // The stretches the round is made in: from each division to the next (round again to the first, on a
        // closed run; from before the start and to past the end, on one that is not).
        var bounds = new List<double>(cuts);
        if (closed) bounds.Add(cuts[0] + length);
        else { bounds.Insert(0, -before0); bounds.Add(length + after1); }
        int pieces = bounds.Count - 1;
        // A seam of a face beside the run that the run's own corners do not account for: the line the ball leaves
        // on that face crosses it somewhere between two divisions. (A seam the edge never meets, where the ball
        // touches the face far from the edge.) The round's face and the face's new outline would both have to be
        // divided there and are not: said here, so that the seam can be turned out of the way first (see Seams).
        if (seamsLooked) foreach (bool first in new[] { true, false })
            foreach (var face in links.Select(l => first ? l.A : l.B).Distinct<Face>(ReferenceEqualityComparer.Instance))
            {
                var outline = face.Loops.SelectMany(l => l.Coedges).ToList();
                var (roundU, roundV) = RoundIn(face.Surface);
                var seams = new List<(bool Upright, double At, double Turn, double From, double To, double Other)>();
                foreach (var c in outline)
                {
                    if (c.Edge.IsDegenerate || c.Pcurve is not Line2 line || outline.Count(x => ReferenceEquals(x.Edge, c.Edge)) != 2) continue;
                    bool upright = line.D.X == 0, level = line.D.Y == 0 && !upright;
                    double turn = upright ? roundU : level ? roundV : 0;
                    if (!(turn > 0)) continue;
                    Vec2d p0 = line.At(c.Edge.T0), p1 = line.At(c.Edge.T1);
                    double a0 = upright ? p0.Y : p0.X, a1 = upright ? p1.Y : p1.X;
                    seams.Add((upright, upright ? line.P.X : line.P.Y, turn, Math.Min(a0, a1), Math.Max(a0, a1), upright ? roundV : roundU));
                }
                if (seams.Count == 0) continue;
                for (int i = 0; i < pieces; i++)
                {
                    Vec2d? lastUv = null;
                    for (int j = 0; j <= 24; j++)
                    {
                        double at = bounds[i] + (bounds[i + 1] - bounds[i]) * j / 24;
                        var link = LinkAt(at);
                        if (link.Pivot != null || link.Bridge != null || !ReferenceEquals(first ? link.A : link.B, face)) { lastUv = null; continue; }
                        if (!closed && (at < 0 || at > length)) { lastUv = null; continue; }
                        var ball = On(at, link, keep: false);
                        var uv = first ? ball.UvA : ball.UvB;
                        if (lastUv is { } was)
                            foreach (var seam in seams)
                            {
                                double Off(Vec2d x) { double w = (seam.Upright ? x.X : x.Y) - seam.At; return w - Math.Round(w / seam.Turn) * seam.Turn; }
                                double g0 = Off(was), g1 = Off(uv);
                                if (Math.Abs(g0) <= 1e-9 * seam.Turn || Math.Abs(g1) <= 1e-9 * seam.Turn || g0 * g1 > 0 || Math.Abs(g0) + Math.Abs(g1) > 0.5 * seam.Turn) continue;
                                // (Where along the seam's line: on the seam itself, or past where it ends?)
                                double along = 0.5 * ((seam.Upright ? was.Y : was.X) + (seam.Upright ? uv.Y : uv.X));
                                if (seam.Other > 0) along = seam.From + (along - seam.From) - Math.Floor((along - seam.From) / seam.Other) * seam.Other;
                                if (along < seam.From || along > seam.To) continue;
                                throw NotYet("a seam that the round crosses and the edge does not meet");
                            }
                        lastUv = uv;
                    }
                }
            }
        // Which stretch starts at a division.
        int Index(double cut) => closed ? cuts.FindIndex(x => Apart(x, cut) <= 1e-9 * length) : 1 + cuts.FindIndex(x => Apart(x, cut) <= 1e-9 * length);

        // ---- the round, piece by piece ----

        // (For the second go of rounds in two goes, see below where what is fitted is held back: whether a stretch
        // needed more than the 40 goes of any other round, and how far past the middle of the ball path's bend the
        // edge lies.)
        bool manyGoes = false; double pastTheBend = 0;
        var surfaces = new List<Sheet>();
        // (Where along its stretch's surface each division that was taken out lies, on a lofted stretch.)
        var alongOf = new Dictionary<double, double>();
        // (For each stretch, the centre of a ball part way along it and where along the stretch's surface that
        // ball's arc lies: which side of the surface is the outside is told from the two.)
        var middles = new List<Vec3d>();
        var facing = new List<double>();
        // (For each stretch, also where along its surface the middle of the run is: a place safely inside the body.)
        var inside = new List<double>();

        // A run along one circle whose two faces are turned about the circle's own axis (flat and square to it, a
        // cylinder, a cone): the ball's centre goes round that axis, and the round is a piece of a ring, exactly.
        // Tried first; the ring is taken only if balls put down along the whole run are found to lie on it.
        if (uniform && !flat && !closed && Ring() is { } ring)
        {
            for (int i = 0; i < pieces; i++)
            {
                double from = bounds[i], to = bounds[i + 1], mid = Math.Clamp(0.5 * length, from, to);
                surfaces.Add(new RingSheet(ring.Surface, from - bounds[0], to - bounds[0], ring.VA, ring.VB));
                middles.Add(At(0.5 * (from + to)).C); facing.Add(0.5);
                inside.Add((mid - from) / (to - from));
            }
            // (Balls all along the run, for the check further on that each touches its faces inside them.)
            for (int j = 0; j <= 32; j++) At(length * j / 32);
        }
        // The same for a straight edge along which the ball's centre goes straight: a piece of a cylinder, exactly.
        else if (uniform && !flat && !closed && Rod() is { } rod)
        {
            for (int i = 0; i < pieces; i++)
            {
                double from = bounds[i], to = bounds[i + 1], mid = Math.Clamp(0.5 * length, from, to);
                surfaces.Add(new RodSheet(rod.Surface, (from - bounds[0]) * rod.Pace, (to - bounds[0]) * rod.Pace, rod.UB));
                middles.Add(At(0.5 * (from + to)).C); facing.Add(0.5);
                inside.Add((mid - from) / (to - from));
            }
            for (int j = 0; j <= 32; j++) At(length * j / 32);
        }
        // And for a chamfer along a straight edge between flat faces: the cut is the same straight line all the way,
        // moved along, and the chamfer is a piece of a plane, exactly.
        else if (uniform && flat && !closed && Slab() is { } slab)
        {
            for (int i = 0; i < pieces; i++)
            {
                double from = bounds[i], to = bounds[i + 1], mid = Math.Clamp(0.5 * length, from, to);
                surfaces.Add(new SlabSheet(slab.Surface, (from - bounds[0]) * slab.Pace, (to - bounds[0]) * slab.Pace));
                middles.Add(At(0.5 * (from + to)).C); facing.Add(0.5);
                inside.Add((mid - from) / (to - from));
            }
            for (int j = 0; j <= 32; j++) At(length * j / 32);
        }
        (PlaneSurface Surface, double Pace)? Slab()
        {
            if (links.Any(l => l.E.Curve is not Line3)) return null;
            double start = bounds[0], whole = bounds[^1] - bounds[0];
            Ball first = At(start), last = At(start + whole);
            Vec3d way = last.A - first.A, across = first.B - first.A;
            // How far the cut moves for each unit of the run's own measure (the edges' parameters).
            double pace = way.Length / whole;
            if (!(pace > 1e-9 * size) || !(across.Length > 1e-9 * size)) return null;
            way = way.Normalized();
            if (Vec3d.Cross(across.Normalized(), way).Length < 1e-6) return null;
            var surface = new PlaneSurface(first.A, across, way);
            for (int j = 0; j <= 8; j++)
            {
                double at = start + whole * j / 8, v = (at - start) * pace;
                var ball = At(at);
                if (Vec3d.Distance(surface.At(0, v), ball.A) > 1e-10 * size || Vec3d.Distance(surface.At(1, v), ball.B) > 1e-10 * size) return null;
            }
            return (surface, pace);
        }
        (CylinderSurface Surface, double Pace, double UB)? Rod()
        {
            if (links.Any(l => l.E.Curve is not Line3)) return null;
            double start = bounds[0], whole = bounds[^1] - bounds[0];
            Ball first = At(start), last = At(start + whole);
            var way = last.C - first.C;
            // How far the centre goes for each unit of the run's own measure (the edges' parameters).
            double pace = way.Length / whole;
            if (!(pace > 1e-9 * size)) return null;
            way = way.Normalized();
            // u = 0 where the ball touches the first face; u grows towards where it touches the second.
            Vec3d x = first.A - first.C, w = first.B - first.C, y = Vec3d.Cross(way, x);
            double uB = Math.Atan2(Vec3d.Dot(w, y), Vec3d.Dot(w, x));
            if (!(Math.Abs(uB) > 1e-6) || Math.Abs(uB) > Math.PI - 1e-6 || Math.Abs(Vec3d.Dot(x, way)) > 1e-10 * size) return null;
            var surface = new CylinderSurface(first.C, x, y, way);
            for (int j = 0; j <= 8; j++)
            {
                double at = start + whole * j / 8, v = (at - start) * pace;
                var ball = At(at);
                if (Vec3d.Distance(surface.At(0, v), ball.A) > 1e-10 * size || Vec3d.Distance(surface.At(uB, v), ball.B) > 1e-10 * size) return null;
            }
            return (surface, pace, uB);
        }
        (TorusSurface Surface, double VA, double VB)? Ring()
        {
            if (links[0].E.Curve is not Ellipse3 circle || !circle.IsCircle(out double radius)) return null;
            if (links.Any(l => l.E.Curve is not Ellipse3 other || !other.IsCircle(out double same) || Math.Abs(same - radius) > 1e-12 * size
                || Vec3d.Distance(other.O, circle.O) > 1e-12 * size || Vec3d.Cross(Vec3d.Cross(other.A, other.B).Normalized(), Vec3d.Cross(circle.A, circle.B).Normalized()).Length > 1e-12)) return null;
            double start = bounds[0], turn = bounds[^1] - bounds[0];
            if (turn > MathX.TwoPi - 1e-6) return null;
            var first = At(start);
            var axis = Vec3d.Cross(circle.A, circle.B).Normalized();
            // From the axis out to the ball's centre: the ring's own radius, and where its u starts.
            var toCentre = first.C - circle.O;
            var outward = toCentre - axis * Vec3d.Dot(toCentre, axis);
            double major = outward.Length;
            if (!(major > 1e-9 * size)) return null;
            outward /= major;
            // u has to grow the way the ball rolls.
            if (Vec3d.Dot(Vec3d.Cross(axis, outward), At(start + 0.01 * turn).C - first.C) < 0) axis = -axis;
            var surface = new TorusSurface(first.C - outward * major, outward, Vec3d.Cross(axis, outward), axis, major, r);
            // Round the tube: where the ball touches the first face and the second, the shorter way from one to the other.
            double Tube(Vec3d touch) => Math.Atan2(Vec3d.Dot(touch - first.C, axis), Vec3d.Dot(touch - first.C, outward));
            double vA = Tube(first.A), vB = vA + MathX.WrapAngle(Tube(first.B) - vA);
            if (vB - vA > Math.PI) vB -= MathX.TwoPi;
            if (!(Math.Abs(vB - vA) > 1e-6)) return null;
            // Both side lines must be proper circles about the axis (not on it, nor past it on a ring whose tube
            // reaches across its own axis).
            if (major + r * Math.Cos(vA) <= 1e-9 * size || major + r * Math.Cos(vB) <= 1e-9 * size) return null;
            for (int j = 0; j <= 8; j++)
            {
                double at = start + turn * j / 8;
                var ball = At(at);
                if (Vec3d.Distance(surface.At(at - start, vA), ball.A) > 1e-10 * size || Vec3d.Distance(surface.At(at - start, vB), ball.B) > 1e-10 * size) return null;
            }
            return (surface, vA, vB);
        }
        // In a run that turns corners, the pieces that have an exact form get it one by one: a straight stretch of
        // which the ball's centre goes straight is a piece of a cylinder; a swing about a rim that is touched at one
        // point all through is a piece of a ring whose tube reaches its own axis, that point being its pole.
        Sheet? Exact(double from, double to)
        {
            var link = LinkAt(0.5 * (from + to));
            Ball first = At(from), last = At(to);
            if (link.Pivot is { } turn)
            {
                if (!turn.Pole) return null;
                var axis = Vec3d.Cross(turn.N1, turn.N2).Normalized();
                var pole = turn.RimIsB ? first.B : first.A;
                var ring = new TorusSurface(pole, turn.N1, Vec3d.Cross(axis, turn.N1), axis, r, r);
                // Round the tube: from where the ball touches the common face to the pole, the shorter way.
                Vec3d touch = (turn.RimIsB ? first.A : first.B) - pole;
                double v = Math.Atan2(Vec3d.Dot(touch, axis) / r, Vec3d.Dot(touch, turn.N1) / r - 1), vPole = v > 0 ? Math.PI : -Math.PI;
                if (!(Math.Abs(v) > 1e-6) || Math.Abs(Math.Abs(v) - Math.PI) < 1e-6) return null;
                for (int j = 0; j <= 4; j++)
                {
                    var ball = At(from + (to - from) * j / 4);
                    if (Vec3d.Distance(ring.At(turn.Angle * j / 4, v), turn.RimIsB ? ball.A : ball.B) > 1e-10 * size || Vec3d.Distance(turn.RimIsB ? ball.B : ball.A, pole) > 1e-10 * size) return null;
                }
                return turn.RimIsB ? new RingSheet(ring, 0, turn.Angle, v, vPole) : new RingSheet(ring, 0, turn.Angle, vPole, v);
            }
            if (link.E.Curve is not Line3) return null;
            var way = last.C - first.C;
            double far = way.Length;
            if (!(far > 1e-9 * size)) return null;
            way /= far;
            // u = 0 where the ball touches the first face; u grows towards where it touches the second.
            Vec3d x = first.A - first.C, w = first.B - first.C, y = Vec3d.Cross(way, x);
            double uB = Math.Atan2(Vec3d.Dot(w, y), Vec3d.Dot(w, x));
            if (!(Math.Abs(uB) > 1e-6) || Math.Abs(uB) > Math.PI - 1e-6 || Math.Abs(Vec3d.Dot(x, way)) > 1e-10 * size) return null;
            var rod = new CylinderSurface(first.C, x, y, way);
            for (int j = 0; j <= 8; j++)
            {
                var ball = At(from + (to - from) * j / 8);
                double along = far * j / 8;
                if (Vec3d.Distance(rod.At(0, along), ball.A) > 1e-10 * size || Vec3d.Distance(rod.At(uB, along), ball.B) > 1e-10 * size) return null;
            }
            return new RodSheet(rod, 0, far, uB);
        }
        for (int i = 0; i < pieces && surfaces.Count < pieces; i++)
        {
            double from = bounds[i], to = bounds[i + 1];
            if (!flat && links.Any(l => l.Pivot != null) && Exact(from, to) is { } exact)
            {
                surfaces.Add(exact);
                middles.Add(At(0.5 * (from + to)).C); facing.Add(0.5);
                inside.Add((Math.Clamp(0.5 * length, from, to) - from) / (to - from));
                continue;
            }
            // The loft through the ball's arcs. Arcs are put in until the surface is the rolled one everywhere:
            // between each two arcs, balls put down a quarter and three quarters of the way from the one to the
            // other must lie on it, both touching points and the middle of the arc between them. (Two places, not
            // the one half way: the surface leaves each arc at a slope worked out from the arcs round about, and
            // where the slopes at both ends of a stretch are out by the same amount, which is what happens next to
            // a place where the bend changes at a stroke, the surface is out everywhere between them but exactly
            // half way.) Where it does not, an arc is added between those two, and only there: a spline edge bends
            // unevenly (most at a knot, where its third derivative jumps, and where it is carried on straight past
            // its end its bend stops short), and a surface that is right along most of the edge with a few dozen
            // arcs may need them a hundred times closer together for a short way.
            var places = Enumerable.Range(0, 17).Select(j => from + (to - from) * j / 16).ToList();
            // The places where the bend changes at a stroke get an arc of their own, and the surface is told of
            // them (LoftSurface.Kinks): the ends of an edge that is carried on beyond them, and the knots of a
            // spline edge.
            var strokes = new List<double>();
            if (!closed) { strokes.Add(0); strokes.Add(length); }
            foreach (var link in links)
            {
                if (link.Pivot != null || link.Bridge != null || link.E.Curve is not BSpline3 spline) continue;
                // (Not the knots of a curve that was fitted to a cut, which has hundreds of them and changes its
                // bend at none: what jumps there is its own closeness to the cut, a millionth of a micrometre.
                // Along such a curve the arcs start out evenly and are added to where the surface asks for them,
                // as along any other edge.)
                if (spline.Spans > 48) continue;
                foreach (double knot in spline.Breaks(link.Lo, link.Hi))
                {
                    // (On a closed run a stretch may reach round past the run's start: the knot is then met a
                    // whole turn on as well.)
                    double at = link.Start + (link.Forward ? knot - link.Lo : link.Hi - knot);
                    strokes.Add(at);
                    if (closed) for (at += length; at < to; at += length) strokes.Add(at);
                }
            }
            strokes = strokes.Where(x => x > from + 1e-9 * (to - from) && x < to - 1e-9 * (to - from)).ToList();
            // An arc that all but falls on a stroke gives way to it. (One of the even arcs, that is, not an earlier
            // stroke: with knots closer together than a sixty-fourth of the stretch each one used to take out the
            // one before it, and a stretch along a fitted curve was left with its two ends and its last knot, fewer
            // arcs than a surface can be put through.)
            var even = places.ToList();
            foreach (double stroke in strokes)
            {
                places.RemoveAll(x => x != from && x != to && even.Contains(x) && Math.Abs(x - stroke) < (to - from) / 64);
                if (!places.Any(x => Math.Abs(x - stroke) <= 1e-9 * (to - from))) places.Add(stroke);
            }
            // (And an arc where a division was taken out and a corner is still wanted on a side: the corner is
            // then a point of the surface's own side line.)
            foreach (var mark in marks)
            {
                if (!(mark.At > from && mark.At < to) || places.Any(x => Math.Abs(x - mark.At) <= 1e-9 * (to - from))) continue;
                places.RemoveAll(x => x != from && x != to && !strokes.Any(stroke => Math.Abs(stroke - x) <= 1e-9 * (to - from)) && Math.Abs(x - mark.At) < (to - from) / 64);
                places.Add(mark.At);
            }
            places.Sort();
            // (A chamfer along a curve fitted to a cut is held to 6e-8 mm, three times as much. Its two sides are
            // measured out in the plane square to the edge, and the direction of a fitted curve wavers by a
            // hundred-thousandth of a radian, most near its ends: the flat between the sides twists with it by up
            // to 4e-8 mm, within a few hundred-thousandths of a millimetre of the curve's end, and no number of
            // cross-sections follows that. A ball is none the worse for it: set down a little askew it still
            // touches both faces along the same two lines.)
            double near = flat && links.Any(l => l.Pivot == null && l.E.Curve is BSpline3 { Weights: null, Degree: 3 }) ? 3 * fit : fit;
            LoftSurface? made = null;
            for (int round = 0; made == null; round++)
            {
                int arcs = places.Count - 1;
                // (A chamfer is allowed many goes. Where its cross-sections have to stand closer together all along
                // a stretch than the first go put them, the later goes add them a pair at a time, at the two
                // places where the close ones stop: a chamfer along 5 mm of a rim took 64 goes to come to its 130
                // sections, and until v114 it was given up after 40. A round still is: the one round known to
                // need more, at the foot of a lens, gets its surface that way and then has no end that closes.
                // Since v154 a round on the second go of rounds in two goes (Blend.BesideRounds) is allowed as many
                // as a chamfer, and only there: round the foot of a cone joined onto a drilled block, every edge
                // at 0.8, one stretch of 4.35 mm was given up at 40 goes with 196 arcs while it was still getting
                // on. Its arcs 0.034 mm apart are just close enough where they stand evenly (out by 1.96 of the
                // 2 hundred-millionths allowed: the surface leans the same wrong way at both arcs of a gap and
                // most of that cancels) and not where the gap next door has been halved (2.45). So one gap that
                // is out puts the next one out, a gap a go on each side, and the halving walks along the stretch:
                // done at 57 goes with 228 arcs, every gap then within the same 2 hundred-millionths as any
                // other round's. The first 40 goes are the ones every round had, so nothing made within them is
                // fitted differently.)
                if (round > (flat || Blend.BesideRounds ? 400 : 40) || arcs > 4096) throw NotYet("a round that could not be followed closely enough");
                // (A stretch of a closed run ends on the very ball the next one starts on.)
                var row = Enumerable.Range(0, arcs + 1).Select(j => j == arcs ? At(closed ? cuts[(i + 1) % pieces] : to) : At(places[j])).ToList();
                var sections = row.Select(b => b.Section()).ToList();
                // (Not asked of the one arc with no width at all, at the end of a round that narrows to a point.)
                bool Pointed(int j) => !closed && ((j == 0 && i == 0 && startEnd is { Fades: true }) || (j == arcs && i == pieces - 1 && endEnd is { Fades: true }));
                if (!flat && sections.Where((s, j) => !Pointed(j)).Any(s => !(s.Angle > 1e-6) || s.Angle > Math.PI - 1e-6)) throw DoesNotFit("the faces run into each other too smoothly, or fold back, somewhere along the edge");
                // Each arc's place along the surface: by how far the ball's centre has come.
                var stations = new double[arcs + 1];
                for (int j = 1; j <= arcs; j++) stations[j] = stations[j - 1] + Vec3d.Distance(row[j].C, row[j - 1].C);
                if (!(stations[arcs] > 1e-9 * size)) throw DoesNotFit("the ball does not move along the edge");
                for (int j = 1; j <= arcs; j++)
                    if (!(stations[j] > stations[j - 1])) throw DoesNotFit("the ball does not move along the edge");
                for (int j = 1; j <= arcs; j++) stations[j] = j == arcs ? 1 : stations[j] / stations[arcs];
                // The lines along the two sides must run on the way the edge does. Where a side's line turns back
                // on itself the round or chamfer is larger than the bend of the edge there (a ball of radius 7 in
                // a bend of radius 6; a chamfer that reaches across a round post beyond its middle): the surface
                // would fold over itself.
                for (int j = 1; j <= arcs; j++)
                {
                    double middle = 0.5 * (places[j - 1] + places[j]);
                    var link = LinkAt(middle);
                    if (link.Pivot != null || link.Bridge != null) continue;
                    var way = Heading(link, Math.Clamp((closed ? middle - Math.Floor(middle / length) * length : Math.Clamp(middle, 0, length)) - link.Start, 0, link.Length));
                    Vec3d stepA = row[j].A - row[j - 1].A, stepB = row[j].B - row[j - 1].B;
                    if ((stepA.Length > 1e-9 * size && Vec3d.Dot(stepA, way) < 0) || (stepB.Length > 1e-9 * size && Vec3d.Dot(stepB, way) < 0))
                        throw DoesNotFit("it is larger than the bend of the edge");
                }
                // And so must the round between its sides. (v155.) Each arc lies in the plane square to the way the
                // ball's centre is going, so a place part of the way round the arc has to move on, square to that
                // plane, the way the centre does from one arc to the next. Where the centre's path bends more
                // tightly than the ball is round, towards the round's own side, the middle of the arc goes
                // backwards while both sides still go forwards, and the surface through the arcs is folded over
                // on itself there: two sheets of the one face a few thousandths of a millimetre apart. (Round the
                // rim of a groove that a ring cuts into a post, by 1.6: near the two ends of the rim its faces
                // stand at 18 degrees to each other, the ball's arc there is 161 degrees long and its centre
                // six ball's radii from the edge, and as the faces open and close along the edge that centre
                // swings about: its path turns with a bend of 0.05 mm, and the middle of the arc is 1.0 to
                // 1.2 times as far from the centre, towards the middle of that turn, as the turn's middle
                // is. Measured on the balls as they are set down, each touching both faces, not on anything
                // fitted through them.) A smooth round of that radius is not there to be made; a smaller one
                // is. Measured square to the arcs' planes, and not along the centre's step: what a place
                // moves round its arc from one arc to the next is no folding.
                bool folds = false;
                if (!flat)
                    for (int j = 1; j <= arcs; j++)
                    {
                        double middle = 0.5 * (places[j - 1] + places[j]);
                        var link = LinkAt(middle);
                        if (link.Pivot != null || link.Bridge != null) continue;
                        var on = row[j].C - row[j - 1].C;
                        Vec3d Square(Ball b)
                        {
                            var n = Vec3d.Cross(b.A - b.C, b.B - b.C);
                            return n.Length > 1e-9 * size * size ? n.Normalized() * Math.Sign(Vec3d.Dot(n, on)) : on.Normalized();
                        }
                        var square = Square(row[j - 1]) + Square(row[j]);
                        foreach (double part in new[] { 0.25, 0.5, 0.75 })
                        {
                            var step = sections[j].Arc.At(part * sections[j].Angle) - sections[j - 1].Arc.At(part * sections[j - 1].Angle);
                            // (Noted, and the run goes on as it always did: see Folded for what becomes of it.)
                            if (Vec3d.Dot(step, square) < -2e-6 * on.Length) folds = true;
                        }
                    }
                var kinks = Enumerable.Range(1, arcs - 1).Where(j => strokes.Any(x => Math.Abs(x - places[j]) <= 1e-9 * (to - from))).ToList();
                var surface = new LoftSurface(sections.Select(s => (Curve3)s.Arc).ToList(), new double[arcs + 1], sections.Select(s => s.Angle).ToArray(), stations, 3, local: true, kinks);
                var more = new List<double>();
                for (int j = 0; j < arcs; j++)
                {
                    double middle = 0.5 * (places[j] + places[j + 1]), worst = 0;
                    foreach (double part in new[] { 0.25, 0.75 })
                    {
                        var (arc, angle) = At(places[j] + (places[j + 1] - places[j]) * part).Section();
                        double v = stations[j] + (stations[j + 1] - stations[j]) * part;
                        foreach (double u in new[] { 0, 0.5, 1 })
                        {
                            var p = arc.At(u * angle);
                            var uv = surface.Inverse(p, new Vec2d(u, v));
                            worst = Math.Max(worst, Vec3d.Distance(surface.At(uv.X, uv.Y), p));
                        }
                        if (worst > near) break;
                    }
                    if (worst <= near) continue;
                    // (No closer together than a millionth of the stretch: past that the edge itself is at fault.)
                    if (!(places[j + 1] - places[j] > 1e-6 * (to - from))) throw NotYet("a round that could not be followed closely enough");
                    more.Add(middle);
                }
                // And at its two ends the surface must leave its last arc the way the rolled one does, to a third of
                // a millionth of a radian: the next piece of the round starts on that same arc (a cylinder, a ring,
                // another surface like this one), and where the two leave it in different directions a line shows
                // along the join. The rolled surface's direction there is known without rolling: it touches the
                // ball all along the arc, so square to it is the line from the ball's centre. (The slope at an
                // end arc is worked out from the arcs on one side of it only, and is the least sure of them all;
                // an arc put in next to the end is what improves it.)
                if (!flat)
                    foreach (int end in new[] { 0, arcs })
                    {
                        int j = end == 0 ? 0 : arcs - 1;
                        double middle = 0.5 * (places[j] + places[j + 1]);
                        // (Where the round narrows to a point the surface has no direction to compare.)
                        if (Pointed(end)) continue;
                        // (Or, with EndsApart said, a ten-thousandth of it: see there.)
                        if (more.Contains(middle) || !(places[j + 1] - places[j] > (EndsApart ? 1e-4 : 1e-6) * (to - from))) continue;
                        // (Part of the way through a swing round a leaning edge this does not hold: the ball's point
                        // on the edge is moving along it, and what the arc sweeps is no longer what the ball
                        // touches. At the swing's own two ends it does, the ball touching the wall there.)
                        var link = LinkAt(middle);
                        if (link.Pivot != null)
                        {
                            // (How far the end arc is into the swing; on a closed run, whole turns apart.)
                            double into = places[end] - link.Start;
                            if (closed) into -= Math.Round((into - 0.5 * link.Length) / length) * length;
                            if (Math.Abs(into) > 1e-9 * length && Math.Abs(into - link.Length) > 1e-9 * length) continue;
                        }
                        var (arc, angle) = sections[end];
                        // (Not asked at the side of a swing that lies along the edge swung round: there the patch
                        // closes up to nothing at this very arc, and has no direction to compare.)
                        foreach (double u in link.Pivot is { } swung ? new[] { swung.RimIsB ? 0 : 1, 0.5 } : new[] { 0, 0.5, 1 })
                        {
                            var square = surface.Normal(u, stations[end]);
                            var true_ = (arc.At(u * angle) - row[end].C).Normalized();
                            if (Vec3d.Cross(square, true_).Length <= 3e-7) continue;
                            more.Add(middle);
                            break;
                        }
                    }
                if (more.Count > 0) { places.AddRange(more); places.Sort(); continue; }
                // (The arc in the middle of the row, and its own ball: the surface's v does not go evenly with the
                // edge's length where the edge bends unevenly, and the ball half way along the edge may be more
                // than its radius from the arc half way along the surface.)
                foreach (var mark in marks)
                    if (places.FindIndex(x => Math.Abs(x - mark.At) <= 1e-9 * (to - from)) is >= 0 and var arcAt) alongOf[mark.At] = stations[arcAt];
                if (!flat && Blend.BesideRounds)
                {
                    manyGoes |= round > 40;
                    for (int j = 1; j < arcs; j++)
                    {
                        var link = LinkAt(places[j]);
                        if (link.Pivot != null || link.Bridge != null || link.LentA != null || link.LentB != null) continue;
                        double along = closed ? places[j] - Math.Floor(places[j] / length) * length : Math.Clamp(places[j], 0, length);
                        var onEdge = link.E.Curve!.At(link.T(Math.Clamp(along - link.Start, 0, link.Length)));
                        double behind = Vec3d.Distance(row[j].C, row[j - 1].C), ahead = Vec3d.Distance(row[j + 1].C, row[j].C);
                        // (Which way the ball's path bends there and how sharply: one over the radius of the bend, towards its middle.)
                        var bend = ((row[j + 1].C - row[j].C) / ahead - (row[j].C - row[j - 1].C) / behind) / (0.5 * (behind + ahead));
                        pastTheBend = Math.Max(pastTheBend, Vec3d.Dot(onEdge - row[j].C, bend));
                    }
                }
                made = surface; middles.Add(row[arcs / 2].C); facing.Add(stations[arcs / 2]);
                if (folds) (Folded ??= new List<Surface>()).Add(surface);
                int nearest = Enumerable.Range(0, arcs + 1).OrderBy(j => Math.Abs(places[j] - Math.Clamp(0.5 * length, from, to))).First();
                inside.Add(stations[nearest]);
            }
            surfaces.Add(new LoftSheet(made));
        }
        // What the more goes of v154 hand out is held back where the ball's cross-sections run into each other well
        // before they reach the edge. The planes of the ball's arcs all pass through the middle of the bend of the
        // ball's path; where the edge lies beyond that middle (its distance from the ball's centre, taken towards
        // the middle, times the bend, is more than 1) the planes cross between the ball and the edge. That by
        // itself does no harm to the round, and nothing here measures the body as wrong. But the figure such a
        // body is held against (BossTests.ByTheRule, a sum over those very cross-sections) cannot hold it once
        // they cross far enough: on a slot plate with a cone through the wall of its hole, where the ball swings
        // round the hole's lower rim, it settles on the kernel's figure with the edge up to 1.32 times as far as
        // the middle (radius 0.8: both -37.38705) and no longer at 1.35 (0.9; at 1.2, 1.52, sum and kernel are
        // 0.0005 to 0.0013 apart and the sum does not settle). So the line is drawn at a third beyond: a round
        // that is only made by the more goes and crosses further than that is not handed out. It is a line
        // between the last body held and the first not held, on one kind of body, and no law.
        if (manyGoes && pastTheBend > 4.0 / 3) throw NotYet("a round whose cross-sections run into each other well before the edge, on the second go of two");
        // The ball must have touched each face inside the face, along the run (near an open end the third face
        // takes over, and what is left of the faces there is settled by the checks on the finished body).
        // (On a face that closes on itself the touching point may be a turn away from where the outline is drawn.)
        var polygons = new Dictionary<Face, List<(Vec2d A, Vec2d B)>>(ReferenceEqualityComparer.Instance);
        List<(Vec2d A, Vec2d B)> Outline(Face f) => polygons.TryGetValue(f, out var have) ? have : polygons[f] = f.Loops.SelectMany(l => PlaneSplit.Polygon(l)).ToList();
        static bool Within(List<(Vec2d A, Vec2d B)> polygon, Surface s, Vec2d uv)
        {
            if (PlaneSplit.Inside(polygon, uv)) return true;
            // (A turn on or back, either way round: a ring closes both ways. Or as many turns as it takes to come
            // to where the outline is drawn: the floor of a thread's groove winds round its shaft, its outline
            // runs on from one turn into the next, and the surface's own answer for a place on it may be two
            // turns back from there. Looked for one turn either way only, every place of a round's end on such
            // a floor was taken to lie off it.)
            var (turnU, turnV) = RoundIn(s);
            int fromU = -1, toU = 1, fromV = -1, toV = 1;
            if (polygon.Count > 0 && turnU > 0) { fromU = Math.Min(fromU, (int)Math.Floor((polygon.Min(x => x.A.X) - uv.X) / turnU)); toU = Math.Max(toU, (int)Math.Ceiling((polygon.Max(x => x.A.X) - uv.X) / turnU)); }
            if (polygon.Count > 0 && turnV > 0) { fromV = Math.Min(fromV, (int)Math.Floor((polygon.Min(x => x.A.Y) - uv.Y) / turnV)); toV = Math.Max(toV, (int)Math.Ceiling((polygon.Max(x => x.A.Y) - uv.Y) / turnV)); }
            for (int i = fromU; i <= toU; i++)
                for (int j = fromV; j <= toV; j++)
                {
                    if ((i == 0 && j == 0) || (i != 0 && !(turnU > 0)) || (j != 0 && !(turnV > 0))) continue;
                    if (PlaneSplit.Inside(polygon, new Vec2d(uv.X + i * turnU, uv.Y + j * turnV))) return true;
                }
            return false;
        }
        // (On a chain, a ball at the very corner between two edges touches its face on that face's edge with the
        // next: such balls are left out, the ones on either side of them speak for the faces.)
        foreach (var ball in balls.Values)
        {
            var on = ballOn[ball.T];
            // (A ball in its swing round a corner touches one face and an edge.)
            if (on.Pivot != null || on.Bridge != null) continue;
            if (!closed && !(ball.T > 0.15 * length && ball.T < 0.85 * length)) continue;
            // (On a closed run a ball may have been put down a whole turn on from the corner it is at.)
            if (!uniform && links.Any(l => Apart(ball.T, l.Start) <= 1e-9 * length || Apart(ball.T, l.Start + l.Length) <= 1e-9 * length)) continue;
            // (And so does a ball at the place next to such a corner where a side passes to its next face: it touches
            // that side on the edge between the two. See Meeting.)
            if (Enumerable.Range(0, count).Any(i => (joinsA[i] != null && Apart(cutsA[i], ball.T) <= 1e-9 * length) || (joinsB[i] != null && Apart(cutsB[i], ball.T) <= 1e-9 * length))) continue;
            // (Off its face, but through one of the faces at an end already: that is the round running out there
            // on a slant, on one side before the other, as it does along the foot of a block that stands out of a
            // round post. The end curve takes it from there. Not at the middle of the run, which has to be whole.)
            bool HasLeft(Vec3d p) => Math.Abs(ball.T - 0.5 * length) > 0.05 * length && ((startEnd is { Fades: false, Stops: false, Meets: false } && Gone(startEnd, p) > 0) || (endEnd is { Fades: false, Stops: false, Meets: false } && Gone(endEnd, p) > 0));
            // (Or, on a chain, on the face of the edge before or the edge after: next to a corner where the edge
            // between two faces of a side leans away from the ball's arc, the ball is on the one edge while it still
            // touches, or already touches, the face that lies beside the other. See Meeting.)
            int link = links.FindIndex(l => ReferenceEquals(l.E, on.E) && l.Pivot == null);
            bool OnNext(bool first, Vec3d p)
            {
                bool Touches(Face f)
                {
                    var uv = f.Surface.Inverse(p, new Vec2d(double.NaN, double.NaN));
                    return Vec3d.Distance(f.Surface.At(uv.X, uv.Y), p) <= 1e-9 * size + 4 * fit && Within(Outline(f), f.Surface, uv);
                }
                // (A ball put down on a neighbour's face, right where it passes to the edge's own.)
                if ((first ? on.LentA : on.LentB) is { } lender && Touches(lender.Own)) return true;
                foreach (int step in new[] { -1, 1 })
                {
                    int other = closed ? (link + step + count) % count : link + step;
                    if (link < 0 || other < 0 || other >= count || links[other].Pivot != null) continue;
                    var (mine, f) = first ? (on.A, links[other].A) : (on.B, links[other].B);
                    if (ReferenceEquals(f, mine) || (step < 0 ? link : other) is var at && (first ? joinsA[at] : joinsB[at]) == null) continue;
                    if (Touches(f)) return true;
                }
                return false;
            }
            if ((!Within(Outline(on.A), on.A.Surface, ball.UvA) && !HasLeft(ball.A) && !OnNext(true, ball.A)) || (!Within(Outline(on.B), on.B.Surface, ball.UvB) && !HasLeft(ball.B) && !OnNext(false, ball.B))) throw DoesNotFit("a face beside the edge is not wide enough for it");
        }

        // ---- where the round runs out through the face at an open end ----

        // The curve in which the round's surface there meets the faces at the end (one curve on each, see End),
        // from the round's first side (u = 0) to its second: for each u, the v at which the surface passes out
        // through a face, found between a place inside the body and the surface's far end outside it. Each curve
        // is given as a straight line or an arc of a circle where it is one (a face square to the edge: the curve
        // is then the ball's own arc), as a spline through the points with the directions the two surfaces share
        // there otherwise.
        void RunsOut(End? open, bool atStart)
        {
            if (open is not { } end) return;
            // (A round that narrows to a point: its two side lines run their whole length, to the corner.)
            if (end.Fades) { end.OnA = end.OnB = atStart ? 0 : 1; return; }
            if (end.Meets)
            {
                // The ball at the corner. It has to touch each of the run's faces on the edge that face shares
                // with the round next to it, be as far from the far end of the line the two rounds cross in as
                // it is large, and lie in both rounds from its touching points to there: then it is the ball
                // both of them were rolled with, at the place where all three edges' balls are one.
                var last = At(atStart ? 0 : length);
                double slack = 2e-8 * size + fit;
                var other = NotYet("an edge that ends where its two faces run into each other smoothly");
                Vertex Touching(Edge seam, Vec3d point)
                {
                    double at = seam.Curve!.ParamOf(point, 0.5 * (seam.T0 + seam.T1));
                    if (Vec3d.Distance(seam.At(at), point) > slack || !(at > seam.T0 + 1e-9 * (seam.T1 - seam.T0) && at < seam.T1 - 1e-9 * (seam.T1 - seam.T0))) throw other;
                    return new Vertex(seam.At(at));
                }
                Vertex onA = Touching(end.WithA, last.A), onB = Touching(end.WithB, last.B);
                var far = ReferenceEquals(end.Spoke!.V0, end.Corner) ? end.Spoke.V1 : end.Spoke.V0;
                if (Math.Abs(Vec3d.Distance(far.P, last.C) - r) > slack) throw other;
                // The arc of the ball from a touching point to that far end, which has to lie in the round given
                // (on its surface, the two with one tangent plane all along).
                Edge Great(Vertex from, Face round)
                {
                    Vec3d x = from.P - last.C, w = far.P - last.C;
                    var y = w - x * (Vec3d.Dot(x, w) / Vec3d.Dot(x, x));
                    if (y.Length < 1e-6 * r) throw other;
                    y = y.Normalized() * x.Length;
                    double angle = Math.Atan2(Vec3d.Cross(x, w).Length, Vec3d.Dot(x, w));
                    var arc = new Ellipse3(last.C, x, y);
                    foreach (double part in new[] { 0.25, 0.5, 0.75 })
                    {
                        var point = arc.At(part * angle);
                        var uv = round.Surface.Inverse(point, new Vec2d(double.NaN, double.NaN));
                        if (Vec3d.Distance(round.Surface.At(uv.X, uv.Y), point) > slack) throw other;
                        if (Vec3d.Cross(round.Surface.Normal(uv.X, uv.Y).Normalized(), (point - last.C).Normalized()).Length > 1e-6) throw other;
                    }
                    return new Edge(arc, 0, angle, from, far);
                }
                end.ArcA = Great(onA, end.Fan[0]); end.ArcB = Great(onB, end.Fan[^1]);
                var (lastArc, lastAngle) = last.Section();
                end.Across.Add(new Edge(lastArc, 0, lastAngle, onA, onB));
                end.OnA = end.OnB = atStart ? 0 : 1;
                return;
            }
            if (end.Stops)
            {
                // The ball at the corner: where it touches the flat face that goes on, and where it touches the
                // other, which has to be on the edge that face shares with the face at the corner.
                var last = At(atStart ? 0 : length);
                bool sideIsA = end.Smooth == false;
                var seam = sideIsA ? end.WithB : end.WithA;
                Vec3d onSeam = sideIsA ? last.B : last.A, onSide = sideIsA ? last.A : last.B;
                var heading = Heading(atStart ? links[0] : links[^1], atStart ? 0 : links[^1].Length);
                if (end.Open)
                {
                    // Between faces that are not flat (see End.Open): the last ball is the one whose arc lies in a
                    // plane through the corner; that plane's curve on each of the run's two faces, from where the
                    // ball touches the face to the corner, is a side of the flat end.
                    var flatWay = Vec3d.Cross(last.A - last.C, last.B - last.C).Normalized();
                    if (Math.Abs(Vec3d.Dot(end.Corner.P - last.C, flatWay)) > 2e-8 * size + fit) throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, where no cross-section of the round passes through the corner");
                    Vertex vA = new(last.A), vB = new(last.B);
                    Edge CapOn(Face f, Vertex from)
                    {
                        var chord = end.Corner.P - from.P;
                        double far = chord.Length;
                        if (!(far > 1e-6 * r)) throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, whose flat end has no width");
                        if (f.Surface is PlaneSurface) return new Edge(new Line3(from.P, chord), 0, 1, from, end.Corner);
                        // (The plane's curve on the face: at each part of the way along the straight line from the
                        // touching point to the corner, the point of the face in the plane, square to that line.)
                        Vec3d e1 = chord / far, e2 = Vec3d.Cross(flatWay, e1).Normalized();
                        var guess = f.Surface.Inverse(from.P, new Vec2d(double.NaN, double.NaN));
                        (Vec3d P, Vec3d N) Cut(double w)
                        {
                            var q = from.P + chord * w;
                            var uv = guess;
                            for (int it = 0; it < 60; it++)
                            {
                                uv = f.Surface.Inverse(q, uv);
                                Vec3d foot = f.Surface.At(uv.X, uv.Y), n = f.Surface.Normal(uv.X, uv.Y).Normalized();
                                double h = Vec3d.Dot(q - foot, n), slope = Vec3d.Dot(n, e2);
                                if (Math.Abs(h) < 1e-14 * (1 + size)) return (foot + n * h, n);
                                if (!(Math.Abs(slope) > 0.05)) break;
                                q -= e2 * (h / slope);
                            }
                            throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, whose flat end's side on a face cannot be followed");
                        }
                        Vec3d Rate(double w)
                        {
                            var n = Cut(w).N;
                            var way = Vec3d.Cross(flatWay, n);
                            double with = Vec3d.Dot(way, e1);
                            if (!(Math.Abs(with) > 0.05 * way.Length)) throw NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, whose flat end's side on a face cannot be followed");
                            return way * (far / with);
                        }
                        var line = Followed.Spline(w => Cut(w).P, Rate, null, 0, 1, Array.Empty<double>(), fit,
                            () => NotYet("a round that stops where the edge beyond was not picked, between faces that are not flat, whose flat end's side on a face cannot be followed"));
                        return new Edge(line, 0, 1, from, end.Corner);
                    }
                    Edge capA = CapOn(end.A, vA), capB = CapOn(end.B, vB);
                    end.CapSide = sideIsA ? capA : capB; end.CapSeam = sideIsA ? capB : capA;
                    var (openArc, openAngle) = last.Section();
                    end.Across.Add(new Edge(openArc, 0, openAngle, vA, vB));
                    end.StopSeam = seam; end.SideIsA = sideIsA; end.OnA = end.OnB = atStart ? 0 : 1;
                    return;
                }
                // (How near "on the edge" is: the edge is where two faces touch without crossing, and a place worked
                // out as where they touch is only good to the square root of what arithmetic keeps, some 1e-8 of the
                // body's size. The body's own corners along such an edge are that far out of line with each other.)
                double at = seam.Curve!.ParamOf(onSeam, 0.5 * (seam.T0 + seam.T1)), slack = 2e-8 * size + fit;
                if (Vec3d.Distance(seam.At(at), onSeam) > slack || !(at > seam.T0 + 1e-9 * (seam.T1 - seam.T0) && at < seam.T1 - 1e-9 * (seam.T1 - seam.T0)))
                    throw NotYet("a round that stops where the edge beyond was not picked, and whose last arc does not come to the edge the faces there share");
                if ((sideIsA ? end.A : end.B).Surface is not PlaneSurface)
                    throw NotYet("a round that stops where the edge beyond was not picked, against a face that is not flat");
                // (Its flat end is square to the run: both touching points and the piece of the shared edge have to be in that plane.)
                foreach (var point in new[] { onSeam, onSide, seam.At(0.5 * (at + (ReferenceEquals(seam.V0, end.Corner) ? seam.T0 : seam.T1))) })
                    if (Math.Abs(Vec3d.Dot(point - end.Corner.P, heading)) > slack) throw NotYet("a round that stops where the edge beyond was not picked, whose end is not flat");
                // (The new corner on the shared edge is the edge's own point there.)
                Vertex vSide = new(onSide), vSeam = new(seam.At(at));
                end.CapSeam = ReferenceEquals(seam.V0, end.Corner) ? seam.Part(seam.T0, at, end.Corner, vSeam) : seam.Part(at, seam.T1, vSeam, end.Corner);
                end.CapSide = new Edge(new Line3(onSide, end.Corner.P - onSide), 0, 1, vSide, end.Corner);
                var (arc, angle) = last.Section();
                end.Across.Add(new Edge(arc, 0, angle, sideIsA ? vSide : vSeam, sideIsA ? vSeam : vSide));
                end.StopSeam = seam; end.SideIsA = sideIsA; end.OnA = end.OnB = atStart ? 0 : 1;
                return;
            }
            Sheet s = surfaces[atStart ? 0 : pieces - 1];
            double vIn = inside[atStart ? 0 : pieces - 1], vOut = atStart ? 0 : 1;
            // The place between two others at which a number that is negative at the first and positive at the
            // second passes through zero.
            double Zero(Func<double, double> g, double a, double b, double ga, double gb)
            {
                for (int it = 0; it < 200 && Math.Abs(b - a) > 1e-15; it++)
                {
                    // (The secant's guess where it falls well inside the bracket, the middle otherwise.)
                    double m = a - ga * (b - a) / (gb - ga);
                    if (!(Math.Abs(m - a) > 0.05 * Math.Abs(b - a) && Math.Abs(m - b) > 0.05 * Math.Abs(b - a))) m = 0.5 * (a + b);
                    double gm = g(m);
                    if (gm == 0) return m;
                    if (gm < 0) { a = m; ga = gm; } else { b = m; gb = gm; }
                }
                return 0.5 * (a + b);
            }
            // Where the third face is the round of the next edge round the corner (it runs smoothly into one of this
            // round's two faces, and so does this round): the two rounds are both the same ball's doing, each along
            // its own edge, and there is one place where the ball lies in the corner touching all three faces. On
            // the face the two rounds share, the lines along which they leave it cross under that ball; from there
            // the curve in which the rounds cross each other runs to the far side. Up to that ball this round lies
            // outside the other's tube all along (it would look as if it had left through it long before), so the
            // other round counts as a way out only from that ball on, where every point of this round's arc but the
            // shared one is inside the other's tube.
            double shared = end.Smooth == true ? 0 : 1, vShared = vIn;
            if (end.Smooth != null && flat) throw NotYet("a chamfer that ends where a face beside it runs smoothly into the face across its end");
            if (end.Smooth != null)
            {
                // The ball in the corner: where this round's side line on the shared face crosses the other round's
                // edge with that face. (Told by which side of that edge the line's point is on, within the face.)
                var (face, edge) = end.Smooth == true ? (end.A, end.WithA) : (end.B, end.WithB);
                double Side(double along)
                {
                    var p = s.At(shared, along);
                    double t = edge.Curve!.ParamOf(p, 0.5 * (edge.T0 + edge.T1));
                    var uv = face.Surface.Inverse(p, new Vec2d(double.NaN, double.NaN));
                    return Vec3d.Dot(p - edge.Curve.At(t), Vec3d.Cross(face.Surface.Normal(uv.X, uv.Y), edge.Curve.Deriv(t)).Normalized());
                }
                double sIn = Side(vIn), sOut = Side(vOut);
                if (!(sIn * sOut < 0)) throw NotYet("a round that does not cross the round of the next edge at the corner");
                vShared = sIn < 0 ? Zero(Side, vIn, vOut, sIn, sOut) : Zero(x => -Side(x), vIn, vOut, -sIn, -sOut);
            }
            // How far a point of the round's surface has left through each face at the end (see Gone), and the
            // farthest of those.
            double Through1(Face f, double v, Vec3d p) =>
                end.Smooth != null && ReferenceEquals(f, end.Third) && (atStart ? v > vShared : v < vShared) ? -size : Left(end, f, p);
            double Out(double u, double v) { var p = s.At(u, v); return end.Fan.Max(f => Through1(f, v, p)); }
            // (An end that runs out through one of the patches a corner was cut back or filled up to (Patches): the
            // patch is a ruled surface that twists, and the round's line along the run, at one place across it, may
            // pass through its surface carried on past the patch's outline before and after it reaches the patch
            // itself; the patch's own crossing is the one nearest the run's end. So there the way out is looked for
            // from the far end inwards, as below. At 70.4 of the list, a slot's rim chamfered up to the patch on a
            // ball, the line crosses three times, and the place taken jumped from one crossing to another.)
            bool fromTheEnd = Patches is { Count: > 0 } patches && end.Fan.Any(f => patches.Any(x => ReferenceEquals(x, f.Surface)));
            // Where the round's surface passes out through the faces at the end, at one place across it, and the
            // direction there of the curve in which it meets the face it passes through.
            (double V, Vec3d P) Where(double u)
            {
                // (Under the ball in the corner the two rounds touch the shared face, and each other, at one point.)
                if (end.Smooth != null && u == shared) return (vShared, s.At(u, vShared));
                double a = vIn, b = vOut, ga = Out(u, a), gb = Out(u, b);
                if (!(gb > 0)) throw NotYet("a round that does not run out cleanly through the face at the end of the edge");
                if (!(ga < 0) || fromTheEnd)
                {
                    // A face at the end that is curved (the round of another edge, run out through here) is the
                    // body's skin only as far as that face goes; its surface goes on, and a place well inside the
                    // body along this run may lie outside that surface all the same. So the way out is then looked
                    // for from the far end inwards, in steps small against the radius: the first place that is
                    // inside everything.
                    int n = (int)Math.Clamp(Math.Ceiling(Vec3d.Distance(s.At(u, a), s.At(u, b)) / (0.05 * r)), 64, 4096);
                    bool found = false;
                    for (int j = 1; j <= n && !found; j++)
                    {
                        double x = vOut + (vIn - vOut) * j / n, g = Out(u, x);
                        if (g < 0) { (a, ga, found) = (x, g, true); } else { (b, gb) = (x, g); }
                    }
                    if (!found) throw NotYet("a round that does not run out cleanly through the face at the end of the edge");
                }
                double v = Zero(x => Out(u, x), a, b, ga, gb);
                return (v, s.At(u, v));
            }
            (double V, Vec3d P, Vec3d Along) Through(double u, Face through)
            {
                var (v, p) = Where(u);
                return (v, p, end.Smooth != null && u == shared ? Vec3d.Zero : Shared(u, v, through));
            }
            Vec3d Shared(double u, double v, Face through)
            {
                var uvThird = through.Surface.Inverse(s.At(u, v), new Vec2d(double.NaN, double.NaN));
                return Vec3d.Cross(s.Normal(u, v), through.Surface.Normal(uvThird.X, uvThird.Y)).Normalized();
            }

            // Which faces the end passes over. Tried at places across the round: each has left the body through
            // one of the faces at the corner (the one it is farthest through, see Gone), and should then lie on
            // that face. Where it does not (it lies on the face's surface, but off the face, past one of its edges),
            // the body is bounded there by the face on the far side of that edge: the end runs on over that face
            // too, which is taken in with the others and the places are looked for again. (The second of two
            // rounds at the point of a pyramid: it crosses the first, comes out through the first one's own end
            // and goes on over the face that end lies on.)
            const int grid = 32;
            double tiny = 1e-9 * size + 4 * fit;
            // Whether a point lies on an edge that two faces share (between the edge's ends).
            // (An edge that is a curve fitted to a cut runs where its two faces meet only to the tolerance the
            // bodies were combined to, a hundred-millionth of their size, and the round's end comes to where the
            // faces really meet. Within that of such an edge it is on it. Held to the tighter measure, the end of
            // a round between a knob's post and an oval post through its bead, 1.4 ten-millionths of a millimetre
            // from the edge the oval has with the bead where 1.25 were allowed, was taken to lie off the bead's
            // face, and a face 10 mm away was taken in as the one it had passed onto.)
            bool OnShared(Face one, Face other, Vec3d p)
            {
                foreach (var edge in one.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).Distinct())
                {
                    if (edge.IsDegenerate || edge.Curve == null || !other.Loops.SelectMany(l => l.Coedges).Any(c => ReferenceEquals(c.Edge, edge))) continue;
                    double t = Math.Clamp(edge.Curve.ParamOf(p, 0.5 * (edge.T0 + edge.T1)), edge.T0, edge.T1);
                    if (Vec3d.Distance(edge.At(t), p) <= (edge.Curve is BSpline3 { Weights: null } ? Math.Max(tiny, 1e-8 * size) : tiny)) return true;
                }
                return false;
            }
            List<(double U, double V, Vec3d P, Face On)> Sampled() => Enumerable.Range(0, grid + 1).Select(j =>
            {
                double u = (double)j / grid;
                var (v, p) = Where(u);
                return (u, v, p, end.Smooth != null && u == shared ? end.Third : end.Fan.MaxBy(f => Through1(f, v, p))!);
            }).ToList();
            var samples = Sampled();
            for (int grow = 0; ; grow++)
            {
                Face? more = null;
                // (Only where the end lies on the faces it runs out through: a round that takes material off and
                // leaves the body there, or one that adds it against a wall. The other two ways about, an inside
                // edge's round leaving the body or an outside edge's running into a wall, the end lies beyond the
                // face's outline, which grows to take it in.)
                foreach (var x in convex == end.Wall ? samples.Take(0) : samples)
                {
                    // (The first and the last place should lie on the edge their face has with the run's own face
                    // on that side; the others inside their face.)
                    var uv = x.On.Surface.Inverse(x.P, new Vec2d(double.NaN, double.NaN));
                    if (x.U > 0 && x.U < 1 ? Within(Outline(x.On), x.On.Surface, uv) : OnShared(x.U == 0 ? end.A : end.B, x.On, x.P)) continue;
                    double most = tiny;
                    foreach (var c in x.On.Loops.SelectMany(l => l.Coedges))
                    {
                        if (c.Edge.IsDegenerate || c.Edge.Curve == null) continue;
                        var beside = Between(shape, c.Edge);
                        if (beside.Count != 2) continue;
                        var g = ReferenceEquals(beside[0].F, x.On) ? beside[1].F : beside[0].F;
                        if (ReferenceEquals(g, x.On) || ReferenceEquals(g, end.A) || ReferenceEquals(g, end.B) || end.Fan.Any(f => ReferenceEquals(f, g))) continue;
                        // (Only a face across an edge of the outline near the place that lies outside it. A long face
                        // has faces across its far edges too, and measured against their surfaces carried on, a place
                        // here can seem far beyond one of them: on a knob with a ring, the chamfer of another of the
                        // ring's edges, which meets the knob's wall eleven millimetres away, was taken for the face a
                        // chamfer's end runs out through, and then that end found no way out at all.)
                        if (NearTo(c.Edge, x.P) > 5 * Math.Max(r, r2 ?? r)) continue;
                        double beyond = Beyond(g, x.P) * (end.Wall ? -1 : 1);
                        if (!(beyond > most)) continue;
                        // (Only over an edge bent the way the others at this end are.)
                        bool? kind = null;
                        try { kind = Blend.Corner(c.Edge, beside).Convex; } catch (KernelException) { }
                        if (kind != !end.Wall) continue;
                        most = beyond; more = g;
                    }
                    if (more != null) break;
                }
                if (more == null) break;
                if (grow >= 8) throw NotYet("a round whose end runs over more faces than could be followed");
                end.Fan.Add(more);
                samples = Sampled();
            }
            // (The very first and last place lie on two of these faces at once when the end comes in exactly at a
            // corner: they go with the face of the place next to them, if they are on that face's edge too.)
            if (!ReferenceEquals(samples[0].On, samples[1].On) && OnShared(end.A, samples[1].On, samples[0].P)) samples[0] = (samples[0].U, samples[0].V, samples[0].P, samples[1].On);
            if (!ReferenceEquals(samples[grid].On, samples[grid - 1].On) && OnShared(end.B, samples[grid - 1].On, samples[grid].P)) samples[grid] = (samples[grid].U, samples[grid].V, samples[grid].P, samples[grid - 1].On);
            // The faces in the order the end passes over them, and between which places it passes from each to the next.
            var over = new List<Face>(); var changes = new List<int>();
            for (int j = 0; j <= grid; j++)
            {
                if (over.Count > 0 && ReferenceEquals(over[^1], samples[j].On)) continue;
                if (over.Any(f => ReferenceEquals(f, samples[j].On))) throw NotYet("a round whose end passes over a face at the corner twice");
                if (over.Count > 0) changes.Add(j);
                over.Add(samples[j].On);
            }
            // The edge two faces share nearest a point.
            Edge Common(Face x, Face y, Vec3d near)
            {
                Edge? best = null; double least = double.MaxValue;
                foreach (var edge in x.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).Distinct())
                {
                    if (edge.IsDegenerate || edge.Curve == null || !y.Loops.SelectMany(l => l.Coedges).Any(c => ReferenceEquals(c.Edge, edge))) continue;
                    double t = Math.Clamp(edge.Curve.ParamOf(near, 0.5 * (edge.T0 + edge.T1)), edge.T0, edge.T1), d = Vec3d.Distance(edge.At(t), near);
                    if (d < least) { least = d; best = edge; }
                }
                return best ?? throw NotYet("a round whose end passes between two faces that share no edge");
            }
            // Where the end passes from one face to the next it crosses the edge between them: the place along that
            // edge where its point is on the round's surface, looked for near where the end was found to change faces.
            (double U, double V, Vec3d P) Crossing(Edge edge, double u, double v, Vec3d near)
            {
                var at = new Vec2d(u, v);
                // How far a point of the edge is from the surface (by the surface's own normal at the nearest point).
                double Off(double t)
                {
                    var p = edge.At(t);
                    at = s.Find(p, Math.Clamp(at.X, 0, 1), Math.Clamp(at.Y, 0, 1));
                    return Vec3d.Dot(p - s.At(at.X, at.Y), s.Normal(at.X, at.Y).Normalized());
                }
                const int steps = 64;
                double span = edge.T1 - edge.T0, guess = Math.Clamp(edge.Curve!.ParamOf(near, 0.5 * (edge.T0 + edge.T1)), edge.T0, edge.T1);
                // (Tried all along the edge, from the guess outwards both ways: the nearest place where it changes sides.)
                double a = guess, da = Off(a), b = a, db = da;
                bool found = da == 0;
                for (int j = 1; j <= steps && !found; j++)
                    foreach (int way in new[] { 1, -1 })
                    {
                        double from = Math.Clamp(guess + way * span * (j - 1) / steps, edge.T0, edge.T1), to = Math.Clamp(guess + way * span * j / steps, edge.T0, edge.T1);
                        if (from == to) continue;
                        at = new Vec2d(u, v);
                        double dFrom = Off(from), dTo = Off(to);
                        if (dFrom * dTo > 0) continue;
                        (a, da, b, db, found) = (from, dFrom, to, dTo, true);
                        break;
                    }
                if (!found) throw DoesNotFit("it reaches past the end of an edge at the corner where the edge ends");
                for (int it = 0; it < 100 && Math.Abs(b - a) > 1e-14 * Math.Abs(span) && da != db; it++)
                {
                    double m = a - da * (b - a) / (db - da);
                    if (!(Math.Abs(m - a) > 0.05 * Math.Abs(b - a) && Math.Abs(m - b) > 0.05 * Math.Abs(b - a))) m = 0.5 * (a + b);
                    double dm = Off(m);
                    if (dm == 0) { a = b = m; break; }
                    if (dm * da > 0) { a = m; da = dm; } else { b = m; db = dm; }
                }
                double t = 0.5 * (a + b);
                if (Math.Abs(Off(t)) > tiny) throw NotYet("a round whose end could not be followed over an edge at the corner");
                var p = edge.At(t);
                if (Vec3d.Distance(p, edge.V0.P) <= tiny || Vec3d.Distance(p, edge.V1.P) <= tiny) throw NotYet("a round whose end passes through a corner of the body");
                return (at.X, at.Y, p);
            }
            var between = new List<Edge>(); var crossings = new List<(double U, double V, Vec3d P)>();
            for (int i = 0; i + 1 < over.Count; i++)
            {
                var (before, after) = (samples[changes[i] - 1], samples[changes[i]]);
                var middle = (before.P + after.P) * 0.5;
                between.Add(Common(over[i], over[i + 1], middle));
                crossings.Add(Crossing(between[i], 0.5 * (before.U + after.U), 0.5 * (before.V + after.V), middle));
            }
            // The stretches of the end, one on each face: from one crossing to the next, across the round.
            var marks = new List<double> { 0 };
            marks.AddRange(crossings.Select(x => x.U));
            marks.Add(1);
            for (int i = 1; i < marks.Count; i++)
                if (!(marks[i] - marks[i - 1] > 1e-6)) throw NotYet("a round that does not pass over the faces at the corner one after another");
            var first = Through(0, over[0]); var lastPoint = Through(1, over[^1]);
            end.OnA = first.V; end.OnB = lastPoint.V;
            // The end starts on the edge the run's first face has with the first face passed over, and ends on the
            // edge the last has with the run's second face (at a corner of three faces: the third face's two edges
            // there). It may come in exactly at such an edge's far corner. Where two rounds cross and both leave the
            // face on the far side at one height (the usual case) it does; so it does where two chamfers of one size
            // meet at a corner (the second's side on the face they do not share comes in at the very corner the
            // first's end left there). That edge is then used up: the end takes that corner for its own, and the
            // edge goes from the two faces it was in.
            Edge edge0 = Common(end.A, over[0], first.P), edge1 = Common(over[^1], end.B, lastPoint.P);
            Vertex? Corner(Edge edge, Vec3d p) => Vec3d.Distance(p, edge.V0.P) <= tiny ? edge.V0 : Vec3d.Distance(p, edge.V1.P) <= tiny ? edge.V1 : null;
            var joints = new List<Vertex> { Corner(edge0, first.P) ?? new Vertex(first.P) };
            joints.AddRange(crossings.Select(x => new Vertex(x.P)));
            joints.Add(Corner(edge1, lastPoint.P) ?? new Vertex(lastPoint.P));
            end.Crossed.Add((edge0, joints[0]));
            for (int i = 0; i < between.Count; i++) end.Crossed.Add((between[i], joints[i + 1]));
            end.Crossed.Add((edge1, joints[^1]));
            for (int piece = 0; piece < over.Count; piece++)
            {
                var through = over[piece];
                double u0 = marks[piece], u1 = marks[piece + 1];
                // (Its two ends: where the whole end curve starts or ends, or a crossing, taken as found.)
                (double V, Vec3d P, Vec3d Along) head = piece == 0 ? first : (crossings[piece - 1].V, crossings[piece - 1].P, Shared(crossings[piece - 1].U, crossings[piece - 1].V, through));
                (double V, Vec3d P, Vec3d Along) tail = piece == over.Count - 1 ? lastPoint : (crossings[piece].V, crossings[piece].P, Shared(crossings[piece].U, crossings[piece].V, through));
                Curve3? curve = null; double t0 = 0, t1 = 0;
                // The places across the round at which the end is found: eight stretches to begin with, and more
                // where the curve through them is not yet the end (see below).
                var spots = Enumerable.Range(0, 9).Select(j => u0 + (u1 - u0) * j / 8).ToList();
                for (int round = 0; curve == null; round++)
                {
                    int n = spots.Count - 1;
                    if (round > 40 || n > 4096) throw NotYet("a round whose end on the face beside it could not be followed closely enough");
                    var points = Enumerable.Range(0, n + 1).Select(j => j == 0 ? head : j == n ? tail : Through(spots[j], through)).ToList();
                    // (At the point where two rounds touch, their surfaces have no line in common to give the curve's
                    // direction. The curve has one there all the same: what the directions at the points before it
                    // tend to, taken from the two nearest by carrying their change on one step.)
                    for (int j = 0; j <= n; j += n)
                        if (points[j].Along.Length < 0.5)
                        {
                            Vec3d near = points[j == 0 ? 1 : n - 1].Along, next = points[j == 0 ? 2 : n - 2].Along;
                            if (Vec3d.Dot(near, next) < 0) next = -next;
                            points[j] = (points[j].V, points[j].P, (near * 2 - next).Normalized());
                        }
                    // An arc of a circle? Its plane, centre and radius from the first, middle and last points.
                    Vec3d a = points[0].P, m = points[n / 2].P, c = points[n].P, am = m - a, ac = c - a, cross = Vec3d.Cross(am, ac);
                    // (Or straight, as the end of a chamfer on a flat face is.)
                    if (round == 0 && ac.Length > 1e-9 * size && points.All(x => Vec3d.Cross(x.P - a, ac).Length <= 1e-10 * size * ac.Length))
                    {
                        curve = new Line3(a, ac); t0 = 0; t1 = 1;
                        break;
                    }
                    if (round == 0 && cross.Length > 1e-9 * am.Length * ac.Length)
                    {
                        var normal = cross.Normalized();
                        var centre = a + (Vec3d.Cross(cross, am) * ac.LengthSquared + Vec3d.Cross(ac, cross) * am.LengthSquared) / (2 * cross.LengthSquared);
                        double radius = Vec3d.Distance(a, centre);
                        if (points.All(x => Math.Abs(Vec3d.Dot(x.P - centre, normal)) <= 1e-10 * size && Math.Abs(Vec3d.Distance(x.P, centre) - radius) <= 1e-10 * size))
                        {
                            var circle = new Ellipse3(centre, a - centre, Vec3d.Cross(normal, a - centre));
                            curve = circle; t0 = 0; t1 = circle.ParamOf(c, 1);
                            if (t1 < 0) t1 += MathX.TwoPi;
                            break;
                        }
                    }
                    // A spline: a cubic piece from each point to the next, leaving and arriving along the shared
                    // directions; near enough when half way along each piece it is on both surfaces. A piece that
                    // is not gets a point in its middle, and only that piece: where the end crosses a line at
                    // which one of the two surfaces changes its bend at a stroke (the round of an edge that was
                    // carried on straight past its end), the curve bends at a stroke too, and the pieces either
                    // side of that place have to be a hundred times shorter than the rest.
                    var knots = new List<double> { 0, 0, 0, 0 };
                    var poles = new List<Vec3d> { points[0].P };
                    double run = 0;
                    for (int j = 1; j <= n; j++)
                    {
                        double h = Vec3d.Distance(points[j - 1].P, points[j].P);
                        Vec3d d0 = points[j - 1].Along * Math.Sign(Vec3d.Dot(points[j - 1].Along, points[j].P - points[j - 1].P)), d1 = points[j].Along * Math.Sign(Vec3d.Dot(points[j].Along, points[j].P - points[j - 1].P));
                        run += h;
                        poles.Add(points[j - 1].P + d0 * (h / 3)); poles.Add(points[j].P - d1 * (h / 3)); poles.Add(points[j].P);
                        for (int x = 0; x < (j == n ? 4 : 3); x++) knots.Add(run);
                    }
                    var spline = new BSpline3(3, knots.ToArray(), poles.ToArray());
                    var more = new List<double>();
                    double at = 0;
                    for (int j = 1; j <= n; j++)
                    {
                        double h = Vec3d.Distance(points[j - 1].P, points[j].P);
                        var p = spline.At(at + 0.5 * h);
                        var uv = s.Find(p, 0.5 * (spots[j - 1] + spots[j]), 0.5 * (points[j - 1].V + points[j].V));
                        at += h;
                        if (Math.Max(Vec3d.Distance(s.At(uv.X, uv.Y), p), Math.Abs(Beyond(through, p))) <= fit) continue;
                        if (!(spots[j] - spots[j - 1] > 1e-7 * (u1 - u0))) throw NotYet("a round whose end on the face beside it could not be followed closely enough");
                        more.Add(0.5 * (spots[j - 1] + spots[j]));
                    }
                    if (more.Count > 0) { spots.AddRange(more); spots.Sort(); continue; }
                    curve = spline; t0 = 0; t1 = run;
                }
                // (A piece of next to no length, where the end only just reaches round onto another face: not followed.)
                if (!(t1 > t0)) throw NotYet("a round whose end only just reaches onto another face at the corner");
                // (Where the curve lies along an edge of the face from one of its corners to the other, and walls
                // taken whole are asked for: that edge itself, see WallsTakenWhole.)
                Edge? along = null;
                if (WallsTakenWhole)
                {
                    Vertex j0 = joints[piece], j1 = joints[piece + 1];
                    foreach (var c in through.Loops.SelectMany(l => l.Coedges))
                    {
                        var x = c.Edge;
                        if (x.Curve == null || x.IsDegenerate || !((ReferenceEquals(x.V0, j0) && ReferenceEquals(x.V1, j1)) || (ReferenceEquals(x.V0, j1) && ReferenceEquals(x.V1, j0)))) continue;
                        bool lies = true;
                        for (int k = 1; k < 8 && lies; k++)
                        {
                            var q = curve.At(t0 + (t1 - t0) * k / 8.0);
                            double tq = Math.Clamp(x.Curve.ParamOf(q, 0.5 * (x.T0 + x.T1)), x.T0, x.T1);
                            lies = Vec3d.Distance(x.At(tq), q) <= 1e-6 * (1 + r);
                        }
                        if (lies) { along = x; break; }
                    }
                }
                end.Across.Add(along ?? new Edge(curve, t0, t1, joints[piece], joints[piece + 1]));
                end.AcrossBackwards.Add(along != null && !ReferenceEquals(along.V0, joints[piece]));
                end.Over.Add(through);
                end.Middles.Add(new Vec2d(0.5 * (u0 + u1), 0.5 * (head.V + tail.V)));
            }
        }
        RunsOut(startEnd, true); RunsOut(endEnd, false);

        // ---- the new corners, edges and faces ----

        // At each division: a corner on each side, and across the round the ball's arc there.
        var cornersA = new Vertex[pieces + 1]; var cornersB = new Vertex[pieces + 1]; var across = new Edge[pieces + 1];
        // (The swing round a corner that a stretch is, if it is one.)
        Turn? SwingOf(int piece) => LinkAt(0.5 * (bounds[piece] + bounds[piece + 1])).Pivot;
        for (int i = 0; i <= pieces; i++)
        {
            if (closed && i == pieces) continue;
            if (!closed && (i == 0 || i == pieces))
            {
                // (Across an open end go the end's own curves, see Across below.)
                var end = i == 0 ? startEnd! : endEnd!;
                // (Where the round narrows to a point both sides end at the body's own corner there.)
                if (end.Fades) { cornersA[i] = cornersB[i] = end.Corner; continue; }
                // (A face's own edge used for the end's curve may run the other way: see WallsTakenWhole.)
                bool firstBack = end.AcrossBackwards.Count > 0 && end.AcrossBackwards[0], lastBack = end.AcrossBackwards.Count > 0 && end.AcrossBackwards[^1];
                cornersA[i] = firstBack ? end.Across[0].V1 : end.Across[0].V0; cornersB[i] = lastBack ? end.Across[^1].V0 : end.Across[^1].V1;
                continue;
            }
            cornersA[i] = new Vertex(At(bounds[i]).A); cornersB[i] = new Vertex(At(bounds[i]).B);
        }
        // (A swing about one point of its rim starts and ends at that point: one corner, not two.)
        for (int i = 0; i < pieces; i++)
            if (SwingOf(i) is { Pole: true } pole)
            {
                int next = closed ? (i + 1) % pieces : i + 1;
                if (pole.RimIsB) cornersB[next] = cornersB[i]; else cornersA[next] = cornersA[i];
            }
        if (closed) { cornersA[pieces] = cornersA[0]; cornersB[pieces] = cornersB[0]; }
        for (int i = 0; i <= pieces; i++)
        {
            if (closed && i == pieces) { across[i] = across[0]; continue; }
            if (!closed && (i == 0 || i == pieces)) continue;
            var (arc, angle) = At(bounds[i]).Section();
            across[i] = new Edge(arc, 0, angle, cornersA[i], cornersB[i]);
        }
        // A swing that comes to its rim at one place and leaves it at another only a few thousandths of a millimetre
        // on has its two arcs arrive along the rim almost on top of each other: the corner at the end of the one
        // then lies on the other arc, to within the modelling tolerance, without being one of its ends. That arc is
        // made in two pieces, divided at that corner.
        var halves = new Dictionary<int, (Edge Head, Edge Tail, double Whole)>();
        for (int i = 0; i < pieces; i++)
        {
            if (SwingOf(i) is not { Pole: false } turn) continue;
            int j = closed ? (i + 1) % pieces : i + 1;
            var corners = turn.RimIsB ? cornersB : cornersA;
            foreach (var (corner, at) in new[] { (corners[i], j), (corners[j], i) })
            {
                var arc = across[at];
                double t = arc.Curve!.ParamOf(corner.P, turn.RimIsB ? arc.T1 : arc.T0);
                if (!(t > arc.T0 + 1e-12 && t < arc.T1 - 1e-12) || Vec3d.Distance(arc.At(t), corner.P) > 1e-7 * size) continue;
                halves[at] = (new Edge(arc.Curve, arc.T0, t, arc.V0, corner), new Edge(arc.Curve, t, arc.T1, corner, arc.V1), arc.T1 - arc.T0);
                if (closed && at == 0) halves[pieces] = halves[0];
            }
        }
        // Along it on each side: the first and last lines of each stretch's surface (as far as the end curve, on
        // the stretches at an open end). On the rim's side of a swing round a corner that line is the stretch of
        // the rim the ball has touched (as the surface has it: the ball's point slows to a stop on the rim as the
        // swing ends, so the rim's own measure would not do for it), or nothing but a point.
        double FromOn(int i, bool onA) => !closed && i == 0 ? (onA ? startEnd!.OnA : startEnd!.OnB) : 0;
        double ToOn(int i, bool onA) => !closed && i == pieces - 1 ? (onA ? endEnd!.OnA : endEnd!.OnB) : 1;
        // A division that was taken out (see Run) leaves a corner part way along a stretch's side, on each side
        // that needs one: the place where the ball touches that side there, a point of the side's own line.
        var extra = Enumerable.Range(0, pieces).Select(_ => new List<(double At, double Along, Vertex? A, Vertex? B)>()).ToList();
        foreach (var (at, onA, onB) in marks)
        {
            int g = Enumerable.Range(0, pieces).First(i => bounds[i] < at && at < bounds[i + 1]);
            double along = surfaces[g] is LoftSheet ? alongOf[at] : (at - bounds[g]) / (bounds[g + 1] - bounds[g]);
            extra[g].Add((at, along, onA ? new Vertex(At(at).A) : null, onB ? new Vertex(At(at).B) : null));
        }
        foreach (var list in extra) list.Sort((x, y) => x.At.CompareTo(y.At));
        // The corner on a side at a division: the stretches' own, or the one left where the division was taken out.
        Vertex CornerOn(bool second, double cut)
        {
            foreach (var list in extra)
                foreach (var x in list)
                    if (Apart(x.At, cut) <= 1e-9 * length) return (second ? x.B : x.A) ?? throw NotYet("a division taken out of the round where an edge has to end");
            return (second ? cornersB : cornersA)[Index(cut)];
        }
        // A side of a stretch: one edge from corner to corner, or one from each corner to the next where the
        // stretch has corners part way along it. With them, where along the run each of those edges starts.
        List<(Edge E, double From)> Along(Sheet s, int i, bool second)
        {
            var corners = second ? cornersB : cornersA;
            if (SwingOf(i) is { Pole: true } turn && turn.RimIsB == second) return new() { (new Edge(null, s.SideAt(0), s.SideAt(1), corners[i], corners[i]), bounds[i]) };
            double first = FromOn(i, !second), last = ToOn(i, !second);
            var stops = new List<(double At, double Along, Vertex V)> { (bounds[i], first, corners[i]) };
            foreach (var x in extra[i])
            {
                if ((second ? x.B : x.A) is not { } corner) continue;
                // (A corner the round has run out before it reaches, on that side, is not a corner of the round.)
                if (!(x.Along > first + 1e-9 && x.Along < last - 1e-9)) throw NotYet("a seam that the round crosses past where it runs out");
                stops.Add((x.At, x.Along, corner));
            }
            stops.Add((bounds[i + 1], last, corners[i + 1]));
            var side = s.Side(second);
            return Enumerable.Range(0, stops.Count - 1).Select(j => (new Edge(side, s.SideAt(stops[j].Along), s.SideAt(stops[j + 1].Along), stops[j].V, stops[j + 1].V), stops[j].At)).ToList();
        }
        var alongA = surfaces.Select((s, i) => Along(s, i, false)).ToList();
        var alongB = surfaces.Select((s, i) => Along(s, i, true)).ToList();
        var faces = new List<Face>();
        for (int i = 0; i < pieces; i++)
        {
            var s = surfaces[i];
            // Across the round at a division the edge is the ball's arc, a line of the surface (its u the arc's
            // angle as a part of the whole); at an open end it is the end curve, wherever on the surface that lies.
            // (An open end may be several curves, one on each face the round runs out through.)
            List<Coedge> Across(int at, bool forward)
            {
                bool open = !closed && (at == 0 || at == pieces);
                if (!open && halves.TryGetValue(at, out var two))
                    return forward ? new List<Coedge> { s.OnArc(two.Head, true, at != i, two.Whole), s.OnArc(two.Tail, true, at != i, two.Whole) }
                        : new List<Coedge> { s.OnArc(two.Tail, false, at != i, two.Whole), s.OnArc(two.Head, false, at != i, two.Whole) };
                if (!open) return new List<Coedge> { s.OnArc(across[at], forward, at != i) };
                var end = at == 0 ? startEnd! : endEnd!;
                // (Where the round narrows to a point: an edge of no length, there only so that the face's outline
                // closes on the surface, whose whole last line is that one point.)
                if (end.Fades) return new List<Coedge> { s.OnArc(new Edge(null, 0, 1, end.Corner, end.Corner), forward, at != i) };
                // (Where the round stops with a flat end, or on the ball in the corner: the ball's own last arc, a
                // line of the surface.)
                if (end.Stops || end.Meets) return new List<Coedge> { s.OnArc(end.Across[0], forward, at != i) };
                var list = end.Across.Select((edge, n) =>
                {
                    var middle = s.S.Inverse(edge.At(0.5 * (edge.T0 + edge.T1)), s.Own(end.Middles[n].X, end.Middles[n].Y));
                    bool backwards = n < end.AcrossBackwards.Count && end.AcrossBackwards[n];
                    return new Coedge(edge, forward != backwards, PlaneSplit.Pcurve(s.S, edge.Curve!, edge.T0, edge.T1, middle));
                }).ToList();
                if (!forward) list.Reverse();
                return list;
            }
            var loop = new Loop(Across(i, true).Concat(alongB[i].Select(x => s.OnSide(x.E, true, true))).Concat(Across(i + 1, false)).Concat(Enumerable.Reverse(alongA[i]).Select(x => s.OnSide(x.E, false, false))).ToList());
            // The outside of an outside edge's round is away from the ball's centre; of an inside edge's, towards it.
            var away = (s.At(0.5, facing[i]) - middles[i]) * (convex ? 1 : -1);
            faces.Add(Face.Make(s.S, Vec3d.Dot(s.Normal(0.5, facing[i]), away) > 0, new[] { loop }));
        }

        // The edges that are cut back (or run on) to a new corner: each face's seams, to where the new curve on
        // that face crosses them; at an open end, every edge the end curve crosses (see further on), to where the
        // end curve crosses it.
        var shorter = new Dictionary<Edge, Edge>();
        // How far from the edge the round lies on its faces, at the widest of its two ends: the radius where the
        // faces stand square to each other, more where they meet at a sharper angle (five times the radius between
        // a post's wall and a hole cut through it near its side, 23 degrees apart).
        double reach = r;
        if (!closed)
            foreach (var (ball, on) in new[] { (At(0), links[0].E.At(links[0].T(0))), (At(length), links[^1].E.At(links[^1].T(links[^1].Length))) })
                reach = Math.Max(reach, Math.Max(Vec3d.Distance(ball.A, on), Vec3d.Distance(ball.B, on)));
        void CutBack(Edge old, Vertex corner, Vertex to)
        {
            var was = shorter.GetValueOrDefault(old, old);
            bool atStart = ReferenceEquals(old.V0, corner);
            double t = old.Curve!.ParamOf(to.P, atStart ? old.T0 : old.T1);
            // (Run on past its corner: a line or a circle, which go on by their own formula over the two faces they
            // lie between, or a curve that was fitted to a cut and is only part used here, as far as it was fitted;
            // and not far, a few times the round's own reach at most.)
            bool goesOn = old.Curve is Line3 or Ellipse3 || (old.Curve is BSpline3 fitted && t >= fitted.First && t <= fitted.Last);
            bool runsOn = goesOn && (atStart ? t < was.T0 && t > was.T0 - 4 * reach / Math.Max(old.Curve.Deriv(was.T0).Length, 1e-12) : t > was.T1 && t < was.T1 + 4 * reach / Math.Max(old.Curve.Deriv(was.T1).Length, 1e-12));
            // (The new corner lies where the ball touches the edge's two faces, on the line in which they meet. A
            // line or a circle is that line. An edge that is a spline fitted to a cut is only close to it, closer
            // than the body's tolerance, a ten-millionth of its size, and the corner may be as far from the spline as
            // the spline is from the line: a fifth of that tolerance is allowed it. Held to what a line is held to,
            // such an edge was missed by two ten-millionths of a millimetre where one and a quarter were allowed.)
            double onIt = Math.Max(1e-9 * size + 4 * fit, old.Curve is BSpline3 ? 2e-8 * size : 0);
            if (Vec3d.Distance(old.Curve.At(t), to.P) > onIt || (!runsOn && (t < was.T0 || t > was.T1))) throw NotYet("an edge that the round does not end on");
            if (runsOn && (t < was.T0 || t > was.T1))
            {
                // What it runs on over has to be there: the one of its two faces that the round lies against (the
                // other, across the end, grows to meet the round). Along a round post that face goes on past the
                // corner. On the flat top of a body it may not: the top's own outline can pass close by, and the
                // edge carried on would leave the face through it.
                double end = atStart ? was.T0 : was.T1;
                bool there = false;
                foreach (var (f, c) in Between(shape, old))
                {
                    if (!links.Any(l => ReferenceEquals(l.A, f) || ReferenceEquals(l.B, f))) continue;
                    var near = c.Pcurve.At(end);
                    there = Enumerable.Range(1, 4).All(j => Within(Outline(f), f.Surface, f.Surface.Inverse(old.Curve.At(end + (t - end) * j / 4), near)));
                    if (there) break;
                }
                if (!there) throw NotYet("an edge that the round does not end on");
            }
            var now = atStart ? was.Part(t, was.T1, to, was.V1) : was.Part(was.T0, t, was.V0, to);
            if (!(now.T1 - now.T0 > 1e-9 * (old.T1 - old.T0))) throw DoesNotFit("it uses a face beside the edge up entirely");
            shorter[old] = now;
        }
        // At a corner the run turns: the rim now starts where the ball stopped touching it. Where the ball came to
        // the rim at one place and left it at another, the two faces that used to end at the corner now end at
        // different places along the rim: the stretch between belongs to the swing's face and to the one of the two
        // that reaches nearer the corner.
        var pieced = new List<(Face F, Edge Rim, Edge Piece)>();
        for (int i = 0; i < count; i++)
        {
            if (links[i].Pivot is not { } turn) continue;
            int piece = Index(cutsA[i]);
            var corners = turn.RimIsB ? cornersB : cornersA;
            double atCorner = ReferenceEquals(turn.Rim.V0, turn.Corner) ? turn.Rim.T0 : turn.Rim.T1;
            bool firstFarther = Math.Abs(turn.Tau1 - atCorner) > Math.Abs(turn.Tau2 - atCorner);
            CutBack(turn.Rim, turn.Corner, turn.Pole || firstFarther ? corners[piece] : corners[piece + 1]);
            if (turn.Pole) continue;
            Link nearer = firstFarther ? links[(i + 1) % count] : links[(i + count - 1) % count];
            pieced.Add((turn.RimIsB ? nearer.B : nearer.A, turn.Rim, (turn.RimIsB ? alongB : alongA)[piece][0].E));
        }
        for (int i = closed ? 0 : 1; i < count; i++)
        {
            if (seamsA[i] is { } seamA) CutBack(seamA, links[i].From, CornerOn(false, cutsA[i]));
            if (seamsB[i] is { } seamB) CutBack(seamB, links[i].From, CornerOn(true, cutsB[i]));
            // (The edge between two faces of a chain, likewise: it now ends where the ball touches it.)
            if (joinsA[i] is { } joinA) CutBack(joinA, links[i].From, CornerOn(false, cutsA[i]));
            if (joinsB[i] is { } joinB) CutBack(joinB, links[i].From, CornerOn(true, cutsB[i]));
        }
        // At an open end the round takes a piece off the body's skin: what lies between the old edge's corner and
        // the end curve, on the run's two faces and on every face the end passes over. On each of those faces that
        // is a stretch of the face's outline, from one edge the end crosses to the next: the crossed edges are cut
        // back to where the end crosses them, and the edges between them (if any) go altogether. Which way round
        // each outline that stretch lies is followed from face to face: on the run's first face it starts at the
        // old corner and leads away from the run's own edge to the first crossed edge; on the next face it starts
        // with the part of that edge just cut off, and so on, to the run's second face, where it must arrive at the
        // old corner again.
        var gone = new List<Edge>();
        foreach (var (end, link) in new[] { (startEnd, links[0]), (endEnd, links[^1]) })
        {
            // (Where the round narrows to a point nothing at the corner is cut back or goes.)
            if (end == null || end.Fades) continue;
            // (Where it stops with a flat end: only the shared edge is cut back, to where the ball touches it.)
            // (Between faces that are not flat nothing is cut back: see End.Open.)
            if (end.Stops) { if (!end.Open) CutBack(end.StopSeam!, end.Corner, end.SideIsA ? end.Across[0].V1 : end.Across[0].V0); continue; }
            // (Where it ends on the ball in the corner: both faces' edges with the rounds there are cut back to
            // where the ball touches them, and the line those two rounds crossed in goes.)
            if (end.Meets)
            {
                CutBack(end.WithA, end.Corner, end.Across[0].V0);
                CutBack(end.WithB, end.Corner, end.Across[0].V1);
                gone.Add(end.Spoke!);
                continue;
            }
            var cutFrom = new Dictionary<Edge, Vertex>(ReferenceEqualityComparer.Instance);
            int had = gone.Count;
            // Along a face's outline from one of its edges, away from it by the given corner, to the edge crossed
            // next: the edges passed on the way are used up; the crossed edge is cut back from the corner by which
            // it was reached (or used up as well, where the end comes in at its far corner). That corner is given back.
            Vertex Follow(Face f, Edge from, Vertex by, (Edge E, Vertex J) to)
            {
                var loop = f.Loops.FirstOrDefault(l => l.Coedges.Any(c => ReferenceEquals(c.Edge, from))) ?? throw NotYet("a round whose end could not be followed round the corner");
                var round = loop.Coedges.ToList();
                int n = round.Count, i = round.FindIndex(c => ReferenceEquals(c.Edge, from));
                bool forward = ReferenceEquals(round[i].End, by);
                for (int guard = 1; guard < n; guard++)
                {
                    i = (i + (forward ? 1 : n - 1)) % n;
                    var c = round[i];
                    Vertex near = forward ? c.Start : c.End, far = forward ? c.End : c.Start;
                    if (!ReferenceEquals(c.Edge, to.E))
                    {
                        if (links.Any(l => ReferenceEquals(l.E, c.Edge))) break;
                        if (!gone.Any(x => ReferenceEquals(x, c.Edge))) gone.Add(c.Edge);
                        continue;
                    }
                    // (An edge reached a second time, from the face on its other side: cut the same way.)
                    if (cutFrom.TryGetValue(c.Edge, out var before)) { if (!ReferenceEquals(before, near)) break; return near; }
                    cutFrom[c.Edge] = near;
                    if (ReferenceEquals(far, to.J)) gone.Add(c.Edge);
                    else if (ReferenceEquals(near, to.J)) break;
                    else CutBack(c.Edge, near, to.J);
                    return near;
                }
                throw NotYet("a round whose end could not be followed round the corner");
            }
            var by = Follow(end.A, link.E, end.Corner, end.Crossed[0]);
            for (int n = 0; n < end.Over.Count; n++) by = Follow(end.Over[n], end.Crossed[n].E, by, end.Crossed[n + 1]);
            Follow(end.B, link.E, end.Corner, end.Crossed[^1]);
            // (An edge that goes altogether goes from both its faces: both must be faces rebuilt here.)
            foreach (var x in gone.Skip(had))
                if (Between(shape, x).Any(u => !ReferenceEquals(u.F, end.A) && !ReferenceEquals(u.F, end.B) && !end.Over.Any(f => ReferenceEquals(f, u.F))))
                    throw NotYet("a round whose end takes in an edge of a face it does not pass over");
        }

        // Each of the two faces with every edge of the run replaced by the curve the ball left on the face beside it.
        Face Trimmed(Face f, double[] own, List<List<(Edge E, double From)>> sides, bool second)
        {
            // (The side's edges one after another along the run, and where each starts.)
            var along = sides.SelectMany(x => x).Select(x => x.E).ToList();
            var starts = sides.SelectMany(x => x).Select(x => x.From).Append(bounds[^1]).ToList();
            int total = along.Count;
            // (The first of them that starts at a division or after it.)
            int Flat(double cut) => closed ? Index(cut) : starts.Take(total).Count(x => x < cut - 1e-9 * length);
            Surface s = f.Surface;
            // Whether the divisions on this side come round the run in another order than the corners they belong
            // to: going from each corner's division on to the next corner's, round a closed run, takes more than
            // one turn. (Where the ball touches a face far from the edge, a seam that ends on the edge is crossed
            // far from where it ends, and may be crossed beyond the run's next corner. A window with a knife edge
            // for a rim does that: the ball touches ten times its radius away.)
            bool tangled = false;
            if (closed && count > 1)
            {
                double round = 0;
                for (int i = 0; i < count; i++) { double gap = own[(i + 1) % count] - own[i]; round += gap - Math.Floor(gap / length) * length; }
                tangled = round > 1.5 * length;
            }
            var loops = new List<Loop>();
            foreach (var loop in f.Loops)
            {
                if (!loop.Coedges.Any(c => shorter.ContainsKey(c.Edge) || gone.Any(x => ReferenceEquals(x, c.Edge)) || links.Any(l => ReferenceEquals(l.E, c.Edge)))) { loops.Add(loop); continue; }
                var list = new List<Coedge>();
                if (tangled)
                {
                    // The divisions do not follow one another round the run as the corners they belong to do (see
                    // where "tangled" is worked out). Then an edge of the run is not stood in for by the stretches
                    // between its own two divisions. What holds is this: each unbroken row of the run's edges in the
                    // outline, from one edge that is not of the run (a seam that ends on the run) to the next, is
                    // stood in for by the stretches between the divisions of the two corners the row lies between.
                    int LinkOf(Coedge c) => links.FindIndex(l => ReferenceEquals(l.E, c.Edge));
                    var all = loop.Coedges.ToList();
                    int other = all.FindIndex(c => LinkOf(c) < 0);
                    if (other > 0) all = all.Skip(other).Concat(all.Take(other)).ToList();
                    for (int n = 0; n < all.Count;)
                    {
                        var c = all[n];
                        if (LinkOf(c) < 0)
                        {
                            n++;
                            if (gone.Any(x => ReferenceEquals(x, c.Edge))) continue;
                            if (pieced.Any(x => ReferenceEquals(x.F, f) && ReferenceEquals(x.Rim, c.Edge))) throw NotYet("a seam that the round does not cross near the edge's corner");
                            list.Add(shorter.TryGetValue(c.Edge, out var cut) ? new Coedge(cut, c.Forward, c.Pcurve) : c);
                            continue;
                        }
                        int m = n;
                        while (m + 1 < all.Count && LinkOf(all[m + 1]) >= 0) m++;
                        var row = all.GetRange(n, m - n + 1);
                        n = m + 1;
                        bool with = row[0].Forward == links[LinkOf(row[0])].Forward;
                        if (row.Any(x => (x.Forward == links[LinkOf(x)].Forward) != with)) throw NotYet("a seam that the round does not cross near the edge's corner");
                        // (In the order of the run: its first edge and its last.)
                        int head = LinkOf(with ? row[0] : row[^1]), tail = LinkOf(with ? row[^1] : row[0]);
                        for (int j = 0; j + 1 < row.Count; j++)
                            if ((LinkOf(with ? row[j] : row[row.Count - 1 - j]) + 1) % count != LinkOf(with ? row[j + 1] : row[row.Count - 2 - j])) throw NotYet("a seam that the round does not cross near the edge's corner");
                        int begin = Flat(own[head]), stop = Flat(own[(tail + 1) % count]);
                        int number = (stop - begin + total) % total;
                        if (number == 0) { if (row.Count != count) throw NotYet("a seam that the round does not cross near the edge's corner"); number = total; }
                        // (Where on the face each stretch lies, on the same turn of the surface as the row it stands
                        // in for: near the place of the row's nearest point.)
                        var places = row.SelectMany(x => Enumerable.Range(0, 9).Select(q => x.Edge.T0 + (x.Edge.T1 - x.Edge.T0) * q / 8).Select(t => (P: x.Edge.At(t), Uv: x.Pcurve.At(t)))).ToList();
                        var stretch = new List<Coedge>();
                        for (int q = 0; q < number; q++)
                        {
                            var edge = along[(begin + q) % total];
                            var middle = edge.At(0.5 * (edge.T0 + edge.T1));
                            var near = places.MinBy(x => Vec3d.Distance(x.P, middle)).Uv;
                            stretch.Add(new Coedge(edge, true, PlaneSplit.Pcurve(s, edge.Curve!, edge.T0, edge.T1, s.Inverse(middle, near))));
                        }
                        if (!with) { stretch.Reverse(); stretch = stretch.Select(x => x.Reversed()).ToList(); }
                        list.AddRange(stretch);
                    }
                }
                else foreach (var c in loop.Coedges)
                {
                    int i = links.FindIndex(l => ReferenceEquals(l.E, c.Edge));
                    if (i < 0)
                    {
                        if (gone.Any(x => ReferenceEquals(x, c.Edge))) continue;
                        // (The rim at a corner the run turns: for the face that reaches nearer the corner, in two
                        // pieces, the stretch the ball touched and what is left of the rim beyond it.)
                        var kept = shorter.TryGetValue(c.Edge, out var cut) ? new Coedge(cut, c.Forward, c.Pcurve) : c;
                        var parts = pieced.Where(x => ReferenceEquals(x.F, f) && ReferenceEquals(x.Rim, c.Edge)).Select(x => x.Piece).ToList();
                        if (parts.Count == 0) { list.Add(kept); continue; }
                        if (parts.Count > 1) throw NotYet("an edge that the run swings round at both its ends");
                        // (The stretch joins what is left of the rim at the end the rim was cut back to.)
                        var part = parts[0];
                        bool follows = ReferenceEquals(kept.End, part.V0) || ReferenceEquals(kept.End, part.V1);
                        var joint = follows ? kept.End : kept.Start;
                        var hint = c.Pcurve.At(Math.Clamp(c.Edge.Curve!.ParamOf(part.At(0.5 * (part.T0 + part.T1)), 0.5 * (c.Edge.T0 + c.Edge.T1)), c.Edge.T0, c.Edge.T1));
                        var onFace = new Coedge(part, follows == ReferenceEquals(part.V0, joint), PlaneSplit.Pcurve(s, part.Curve!, part.T0, part.T1, s.Inverse(part.At(0.5 * (part.T0 + part.T1)), hint)));
                        if (follows) { list.Add(kept); list.Add(onFace); } else { list.Add(onFace); list.Add(kept); }
                        continue;
                    }
                    // (The edge beyond a stop, see Link.Beyond, stays in the outline whole: after the stretch that
                    // comes up to its corner, or before it, as the run goes. One edge may be the edge beyond both
                    // stops, where it joins the run's two ends: a stretch on each side of it then.)
                    bool EdgeFirst(int at) => (at == 0) == (c.Forward == links[at].Forward);
                    var stands = links[i].Beyond ? Enumerable.Range(0, count).Where(at => links[at].Beyond && ReferenceEquals(links[at].E, c.Edge)).OrderBy(at => EdgeFirst(at) ? 1 : 0).ToList() : new List<int> { i };
                    bool edgeIn = !links[i].Beyond;
                    foreach (int at in stands)
                    {
                        i = at;
                        // The stretches of the new curve that stand in for this edge: from the division at its start
                        // to the one at its end (all of them, for a closed run of one edge). Where the run turns a
                        // corner after this edge, the face the two edges share gets the swing's stretch as well.
                        bool swings = (closed || i + 1 < count) && links[(i + 1) % count].Pivot is { } after && after.RimIsB != second;
                        int end = swings ? i + 2 : i + 1;
                        int begin = !closed && i == 0 ? 0 : Flat(own[i]), stop = !closed && end >= count ? total : Flat(own[end % count]);
                        int number = closed ? (stop - begin + total) % total : stop - begin;
                        if (closed && number == 0) number = total;
                        var stretch = new List<Coedge>();
                        for (int n = 0; n < number; n++)
                        {
                            int g = closed ? (begin + n) % total : begin + n;
                            // Where on the face the stretch lies, on the same turn of the surface as the edge it stands
                            // in for: near the old edge's own place at the nearest point of it. (The stretch's middle
                            // may fall a little before the old edge's start or after its end: the nearer end then.)
                            double into = 0.5 * (starts[g] + starts[g + 1]) - links[i].Start;
                            if (closed)
                            {
                                into -= Math.Floor(into / length) * length;
                                if (into > links[i].Length && length - into < into - links[i].Length) into -= length;
                            }
                            var near = c.Pcurve.At(links[i].T(Math.Clamp(into, 0, links[i].Length)));
                            var edge = along[g];
                            var mid = s.Inverse(edge.At(0.5 * (edge.T0 + edge.T1)), near);
                            stretch.Add(new Coedge(edge, true, PlaneSplit.Pcurve(s, edge.Curve!, edge.T0, edge.T1, mid)));
                        }
                        // (The outline may run against the way the run was followed.)
                        if (c.Forward != links[i].Forward) { stretch.Reverse(); stretch = stretch.Select(x => x.Reversed()).ToList(); }
                        if (!edgeIn && EdgeFirst(i)) { list.Add(c); edgeIn = true; }
                        list.AddRange(stretch);
                    }
                    if (!edgeIn) list.Add(c);
                }
                // Where the round stops with a flat end, the flat face that goes on past the corner has a gap in its
                // outline between where the ball touched it and the corner: the flat end's side on it goes there.
                // (Between faces that are not flat, see End.Open, the run's other face has such a gap too.)
                foreach (var (stop, other) in new[] { (startEnd, false), (endEnd, false), (startEnd, true), (endEnd, true) })
                {
                    if (stop is not { Stops: true } || (other && !stop.Open) || !ReferenceEquals(stop.SideIsA != other ? stop.A : stop.B, f)) continue;
                    var side = other ? stop.CapSeam! : stop.CapSide!;
                    for (int n = 0; n < list.Count; n++)
                    {
                        Coedge before = list[n], after = list[(n + 1) % list.Count];
                        bool with = ReferenceEquals(before.End, side.V0) && ReferenceEquals(after.Start, side.V1), against = ReferenceEquals(before.End, side.V1) && ReferenceEquals(after.Start, side.V0);
                        if (!with && !against) continue;
                        var middle = s.Inverse(side.At(0.5 * (side.T0 + side.T1)), before.UvEnd);
                        list.Insert(n + 1, new Coedge(side, with, PlaneSplit.Pcurve(s, side.Curve!, side.T0, side.T1, middle)));
                        break;
                    }
                }
                loops.Add(new Loop(list));
            }
            return new Face(s, f.Sense, loops);
        }
        // A face at an open end: its edges there cut back or gone, and its stretch of the end curve in the gap that
        // leaves in its outline, run from the one cut-back edge's new end to the other's.
        Face? Capped(Face f)
        {
            var mine = new List<Edge>();
            foreach (var x in new[] { startEnd, endEnd })
                for (int n = 0; x != null && n < x.Over.Count; n++)
                    if (ReferenceEquals(x.Over[n], f)) mine.Add(x.Across[n]);
            // (And the face at a corner where the round stops with a flat end: the piece of its edge that was cut back
            // is still in its outline, as a side of that flat end now.)
            foreach (var x in new[] { startEnd, endEnd })
                if (x is { Stops: true, Open: false } && ReferenceEquals(x.Fan[0], f)) mine.Add(x.CapSeam!);
            // (And the two rounds at a corner where this one ends on the ball: each ends on its arc of the ball now.)
            foreach (var x in new[] { startEnd, endEnd })
            {
                if (x is not { Meets: true }) continue;
                if (ReferenceEquals(x.Fan[0], f)) mine.Add(x.ArcA!);
                if (ReferenceEquals(x.Fan[^1], f)) mine.Add(x.ArcB!);
            }
            if (mine.Count == 0 && !f.Loops.SelectMany(l => l.Coedges).Any(c => shorter.ContainsKey(c.Edge) || gone.Any(x => ReferenceEquals(x, c.Edge)))) return f;
            var loops = new List<Loop>();
            foreach (var loop in f.Loops)
            {
                if (!loop.Coedges.Any(c => shorter.ContainsKey(c.Edge) || gone.Any(x => ReferenceEquals(x, c.Edge)))) { loops.Add(loop); continue; }
                var kept = loop.Coedges.Where(c => !gone.Any(x => ReferenceEquals(x, c.Edge))).Select(c => shorter.TryGetValue(c.Edge, out var cut) ? new Coedge(cut, c.Forward, c.Pcurve) : c).ToList();
                if (kept.Count == 0) throw DoesNotFit("it uses the face at the end of the edge up entirely");
                var list = new List<Coedge>();
                for (int n = 0; n < kept.Count; n++)
                {
                    Coedge c = kept[n], next = kept[(n + 1) % kept.Count];
                    list.Add(c);
                    if (ReferenceEquals(c.End, next.Start)) continue;
                    var edge = mine.FirstOrDefault(x => (ReferenceEquals(x.V0, c.End) && ReferenceEquals(x.V1, next.Start)) || (ReferenceEquals(x.V1, c.End) && ReferenceEquals(x.V0, next.Start)))
                        ?? throw NotYet("a face at the end of the edge whose outline the round leaves open");
                    var middle = f.Surface.Inverse(edge.At(0.5 * (edge.T0 + edge.T1)), c.UvEnd);
                    list.Add(new Coedge(edge, ReferenceEquals(edge.V0, c.End), PlaneSplit.Pcurve(f.Surface, edge.Curve!, edge.T0, edge.T1, middle)));
                }
                // (A wall taken whole: what is left of its outline is one edge, there and back. See WallsTakenWhole.)
                if (WallsTakenWhole && list.Count == 2 && ReferenceEquals(list[0].Edge, list[1].Edge)) continue;
                loops.Add(new Loop(list));
            }
            if (loops.Count == 0) return null;
            return new Face(f.Surface, f.Sense, loops);
        }
        // The flat end of a round that stops (see End.Stops): in the plane of the ball's last arc, with the arc, the
        // piece of the shared edge and the line on the flat face for its three sides. It looks the way the run was
        // going where the round adds to the body (the body is behind it), back along the run where it takes away.
        foreach (var (stop, first) in new[] { (startEnd, true), (endEnd, false) })
        {
            if (stop is not { Stops: true }) continue;
            var lastBall = At(first ? 0 : length);
            var lastArc = stop.Across[0];
            Vec3d ex = (lastBall.A - lastBall.C).Normalized(), w = lastBall.B - lastBall.C, ey = (w - ex * Vec3d.Dot(ex, w)).Normalized();
            var endPlane = new PlaneSurface(stop.Corner.P, ex, ey);
            Coedge OnEnd(Edge e, bool forward) => new(e, forward, PlaneSplit.Pcurve(endPlane, e.Curve!, e.T0, e.T1, endPlane.Inverse(e.At(0.5 * (e.T0 + e.T1)), new Vec2d(double.NaN, double.NaN))));
            Edge fromB = stop.SideIsA ? stop.CapSeam! : stop.CapSide!, toA = stop.SideIsA ? stop.CapSide! : stop.CapSeam!;
            var endLoop = new Loop(new List<Coedge> { OnEnd(lastArc, true), OnEnd(fromB, ReferenceEquals(fromB.V0, lastArc.V1)), OnEnd(toA, ReferenceEquals(toA.V1, lastArc.V0)) });
            var leavingWay = Heading(first ? links[0] : links[^1], first ? 0 : links[^1].Length) * (first ? -1 : 1);
            faces.Add(Face.Make(endPlane, Vec3d.Dot(Vec3d.Cross(ex, ey), leavingWay * (convex ? -1 : 1)) > 0, new[] { endLoop }));
        }
        // The piece of the ball in a corner where the round ends against two others (see End.Meets): between this
        // round's last arc and the two arcs in which the ball lies in the others. Its surface is set so that the
        // piece lies across the middle of it, away from the two points where a ball's lines of longitude meet and
        // from the line where they begin and end.
        foreach (var (meet, first) in new[] { (startEnd, true), (endEnd, false) })
        {
            if (meet is not { Meets: true }) continue;
            var centre = At(first ? 0 : length).C;
            Edge own = meet.Across[0], arcA = meet.ArcA!, arcB = meet.ArcB!;
            Vec3d a = (own.V0.P - centre).Normalized(), b = (own.V1.P - centre).Normalized(), q = (arcA.V1.P - centre).Normalized();
            var middle = (a + b + q).Normalized();
            var pole = a - b;
            pole = (pole - middle * Vec3d.Dot(pole, middle)).Normalized();
            var ball = new SphereSurface(centre, middle * r, Vec3d.Cross(pole, middle) * r, pole * r);
            Coedge OnBall(Edge e, bool forward) => new(e, forward, PlaneSplit.Pcurve(ball, e.Curve!, e.T0, e.T1, ball.Inverse(e.At(0.5 * (e.T0 + e.T1)), new Vec2d(0, 0))));
            // (Round it: this round's arc from its first side to its second, on along the second side's arc to the
            // far corner, and back along the first side's.)
            var outline = new Loop(new List<Coedge> { OnBall(own, true), OnBall(arcB, true), OnBall(arcA, false) });
            faces.Add(Face.Make(ball, convex, new[] { outline }));
        }

        // Every face beside the run, on either side (one each on a plain run, several along a chain).
        var trimmed = new Dictionary<Face, Face>(ReferenceEqualityComparer.Instance);
        foreach (var l in links)
        {
            if (!trimmed.ContainsKey(l.A)) trimmed[l.A] = Trimmed(l.A, cutsA, alongA, false);
            if (!trimmed.ContainsKey(l.B)) trimmed[l.B] = Trimmed(l.B, cutsB, alongB, true);
        }

        var solids = shape.Solids.Select(solid => solid.Faces.Any(trimmed.ContainsKey)
            ? new Solid(solid.Faces.Select(f => trimmed.TryGetValue(f, out var now) ? now : Capped(f)).Where(f => f != null).Select(f => f!).Concat(faces))
            : solid).ToList();
        var result = new BrepShape(k, solids);
        if (BrepKernel.Problem(result) is { } problem) throw new KernelException($"The {k.Name}'s round did not come out right ({problem})");
        if (Retarget.PassThrough(k, result)) throw DoesNotFit("it is too large for the faces beside the edge");
        // No face that was made or changed may have an outline that crosses itself: the line a round leaves on a
        // face has run out over the face's own edge then (near the end of the picked edge, where a ball's touching
        // points are not each asked whether they are on the face), and what was made is not a body.
        var oldFaces = new HashSet<Face>(shape.Solids.SelectMany(x => x.Faces), ReferenceEqualityComparer.Instance);
        if (result.Solids.SelectMany(x => x.Faces).Any(f => !oldFaces.Contains(f) && CrossesItself(f)))
        {
            // (Near an open end the round might pass over that edge onto the face beyond, which is not worked out:
            // "cannot yet". A closed run has no end: its round has to lie on its two faces all the way round, and
            // one of them is not wide enough for it. See NoRoom for why the words stay.)
            var over = NotYet("a round that runs out over the edge of a face beside it");
            if (closed) over.Data[NoRoom] = true;
            throw over;
        }
        double before = MassProps.Compute(shape).Volume, after = MassProps.Compute(result).Volume;
        if (convex ? !(after < before) : !(after > before)) throw DoesNotFit("it is too large for the faces beside the edge");
        if (replaced != null) foreach (var (old, now) in shorter) replaced[old] = now;
        return result;
    }
}
