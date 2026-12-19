using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// Rounding every edge of a flat face that narrows to nothing: the top of a wall whose two sides run into each
/// other without a kink (a straight side and a round one that touches it, the sliver between a circle and the
/// corner it sits in). Near such a tip the face is narrower than two radii, so the rounds along its two sides
/// have no room to end on the face side by side, and the usual way (Blend.cs, Rolling.cs), which ends each round
/// on the face, declines.
///
/// What is made here is each round cut by the other. Every edge gets the plain tool of its round, the piece a
/// ball leaves in the edge's corner, run on past both ends of the edge (a prism along a straight edge, a ring
/// about the axis of a round wall along an arc), and all the tools are taken from the body together. Where the
/// face is wide the rounds end on it as always. Where it is narrower than two radii they cross in a ridge that
/// starts on the face, where its width is exactly two radii, and sinks to one radius below the face at the tip.
/// Between a round along a straight edge and a round along an arc touching it, that ridge is known exactly (see
/// Ridge in Booleans.cs).
///
/// It is tried only when the usual way has declined, and only for the plain case: a flat face with one outline of
/// straight lines and arcs, every edge of it picked, every edge an outside edge, every wall square to the face
/// (flat walls and round walls whose axis stands upright on the face), and no corner of the outline turning inwards
/// (the inside corner of an L: there the rounds meet in a mitre, and a tool run on past the corner would cut across
/// the other arm). Two checks make sure the tools find nothing
/// they should not: the column under the face, one radius deep, must be solid in the body (walls at least that
/// deep); and in the box that holds all the tools, from the face down one radius, the body must be that column
/// and no more (nothing beside a tip for a tool running past it to cut).
///
/// A radius that is small beside the body is done on a piece of the body: the column under the face, two radii
/// deep, is cut out with its slab, rounded on its own and put back (the Boolean judges what is inside what by the
/// size of the bodies it is given, and on the whole body the pieces a small round leaves are too small for it).
///
/// Known limit. A face with an inside edge among its edges (the ceiling of a notch: straight edges outside, the
/// arc inside) is not done. Where such a ceiling is narrower than the radius, the ball in the corner of ceiling and
/// side would have to touch the ceiling beyond the notch's wall, where there is no ceiling; plain tools would
/// leave a slot in the solid there and a fin under it. It stays declined, as before.
/// </summary>
internal static class Pinched
{
    /// <returns>The body with the face's edges rounded, or null when this is not the case described above.</returns>
    public static BrepShape? Run(BrepKernel k, BrepShape body, IReadOnlyList<int> edges, double r)
    {
        try { return Try(k, body, edges, r); }
        catch (KernelException) { return null; }      // a Boolean that could not be done: the first refusal stands
    }

    private static BrepShape? Try(BrepKernel k, BrepShape body, IReadOnlyList<int> edges, double r)
    {
        var all = body.Edges();
        if (edges.Any(i => i < 0 || i >= all.Count)) return null;
        var picked = new HashSet<Edge>(edges.Select(i => all[i]), ReferenceEqualityComparer.Instance);
        if (picked.Count < 2 || picked.Any(e => e.Curve == null)) return null;
        // Each edge's two faces.
        var uses = new Dictionary<Edge, List<(Face F, Coedge C)>>(ReferenceEqualityComparer.Instance);
        foreach (var f in body.Faces)
            foreach (var loop in f.Loops)
                foreach (var c in loop.Coedges)
                {
                    if (!uses.TryGetValue(c.Edge, out var u)) uses[c.Edge] = u = new();
                    u.Add((f, c));
                }
        if (picked.Any(e => !uses.TryGetValue(e, out var u) || u.Count != 2 || ReferenceEquals(u[0].F, u[1].F))) return null;
        // The one flat face whose outline is exactly the picked edges.
        var face = body.Faces.FirstOrDefault(f => f.Surface is PlaneSurface && f.Loops.Count == 1 && f.Loops[0].Coedges.Count == picked.Count
                                                  && f.Loops[0].Coedges.All(c => picked.Contains(c.Edge)));
        if (face == null) return null;
        var up = face.Outward(0, 0).Normalized();
        var outline = face.Loops[0].Coedges;
        double size = Brep.Bounds.Of(body).Diagonal;

        // The face seen from outside: a frame on it, its outline as lines and arcs, and the tools edge by edge.
        var origin = outline[0].Start.P;
        var across = up.AnyPerpendicular().Normalized();
        var frame = new Frame3d(origin, across, Vec3d.Cross(up, across));
        Vec2d Flat(Vec3d p) => new(Vec3d.Dot(p - origin, frame.XDir), Vec3d.Dot(p - origin, frame.YDir));
        var drawn = new List<Curve2d>();
        var tools = new List<Shape>();
        double past = 2 * r;      // how far each tool runs on beyond its edge's ends
        foreach (var c in outline)
        {
            var e = c.Edge;
            var between = uses[e];
            var wall = ReferenceEquals(between[0].F, face) ? between[1].F : between[0].F;
            var corner = Blend.Corner(e, between, 0.5 * (e.T0 + e.T1));
            if (!corner.Convex) return null;
            var (intoFace, intoWall) = ReferenceEquals(between[0].F, face) ? (corner.Into1, corner.Into2) : (corner.Into2, corner.Into1);
            // The wall goes straight down from the face.
            if ((intoWall.Normalized() + up).Length > 1e-9) return null;
            // The piece the ball leaves in a square corner: across is into the face, down is down the wall.
            var piece = new Region2d(new Loop2d(new Curve2d[] { new LineSeg2d(new(0, 0), new(r, 0)), ArcSeg2d.FromCenterStartEnd(new(r, r), new(r, 0), new(0, r), false), new LineSeg2d(new(0, r), new(0, 0)) }));
            switch (e.Curve)
            {
                case Line3 when wall.Surface is PlaneSurface:
                {
                    Vec3d from = e.V0.P, to = e.V1.P, along = (to - from).Normalized();
                    double length = Vec3d.Distance(from, to);
                    var section = new Frame3d(from, intoFace.Normalized(), -up);
                    // The prism is pushed along the section's own normal, which is the edge's direction or its opposite.
                    bool forward = Vec3d.Dot(section.ZDir, along) > 0;
                    tools.Add(forward ? k.Extrude(new PlanarProfile(section, piece), -past, length + past) : k.Extrude(new PlanarProfile(section, piece), -(length + past), past));
                    drawn.Add(new LineSeg2d(Flat(c.Start.P), Flat(c.End.P)));
                    break;
                }
                case Ellipse3 circle when wall.Surface is CylinderSurface round && round.TryRound(out var axis, out double radius):
                {
                    var turn = Vec3d.Cross(circle.A, circle.B).Normalized();      // the arc's parameter runs counter-clockwise about this
                    if (Math.Abs(circle.A.Length - radius) > 1e-9 * size || Math.Abs(circle.B.Length - radius) > 1e-9 * size || Math.Abs(Vec3d.Dot(circle.A, circle.B)) > 1e-9 * radius * radius
                        || Vec3d.Cross(turn, up).Length > 1e-9 || Vec3d.Cross(axis.Normalized(), up).Length > 1e-9) return null;
                    double sweep = e.T1 - e.T0, extra = past / radius;
                    if (!(sweep > 0) || sweep + 2 * extra > 2 * Math.PI - 1e-6) return null;
                    // Into the face is outwards from the wall's axis, or inwards: the same all along the arc.
                    var outwards = (circle.At(0.5 * (e.T0 + e.T1)) - circle.O).Normalized();
                    double side = Vec3d.Dot(intoFace.Normalized(), outwards) > 0 ? 1 : -1;
                    if (side < 0 && !(radius > r * (1 + 1e-9))) return null;
                    // The ring is turned about the wall's axis the way its section faces: counter-clockwise about "up"
                    // when the face lies outside the wall, clockwise when inside. It starts beyond whichever end of
                    // the arc that way of turning leaves from.
                    var about = up * side;
                    var start = Vec3d.Dot(turn, about) > 0 ? circle.At(e.T0 - extra) : circle.At(e.T1 + extra);
                    var section = new Frame3d(start, (start - circle.O).Normalized() * side, -up);
                    tools.Add(k.Revolve(new PlanarProfile(section, piece), new Axis3d(circle.O, about), sweep + 2 * extra));
                    // On the face's own drawing the arc turns counter-clockwise if its parameter does, seen from outside, and the outline runs with it.
                    drawn.Add(ArcSeg2d.FromCenterStartEnd(Flat(circle.O), Flat(c.Start.P), Flat(c.End.P), (Vec3d.Dot(turn, up) > 0) == c.Forward));
                    break;
                }
                default: return null;
            }
        }

        // Round the outline every corner must turn the way the outline does (an outside corner of the face), or not
        // turn at all, or turn right back (a tip). At a corner that turns the other way, the inside corner of an L,
        // a tool run on past the end of its edge would cut across the face's other arm, where the rounds should
        // instead meet in a mitre: not this case.
        Vec3d Heading(Coedge c, bool atEnd)
        {
            var at = atEnd ? c.End.P : c.Start.P;
            if (c.Edge.Curve is Ellipse3 circle)
            {
                var round = Vec3d.Cross(Vec3d.Cross(circle.A, circle.B), at - circle.O).Normalized();
                return c.Forward ? round : -round;
            }
            return (c.End.P - c.Start.P).Normalized();
        }
        // Which way the outline runs, seen from outside: by the area it encloses on the face's own drawing (corners,
        // and the middle of each arc), counter-clockwise if that is positive.
        var around = new List<Vec2d>();
        foreach (var c in outline)
        {
            around.Add(Flat(c.Start.P));
            if (c.Edge.Curve is Ellipse3) around.Add(Flat(c.Edge.Curve.At(0.5 * (c.Edge.T0 + c.Edge.T1))));
        }
        double enclosed = 0;
        for (int i = 0; i < around.Count; i++) enclosed += Vec2d.Cross(around[i], around[(i + 1) % around.Count]);
        double way = enclosed > 0 ? 1 : -1;
        for (int i = 0; i < outline.Count; i++)
            if (way * Vec3d.Dot(Vec3d.Cross(Heading(outline[i], true), Heading(outline[(i + 1) % outline.Count], false)), up) < -1e-9) return null;

        // The column under the face, one radius deep, must be all solid: walls at least that deep, nothing hollow.
        var column = (BrepShape)k.Extrude(new PlanarProfile(frame, new Region2d(new Loop2d(drawn.ToArray()))), -r, 0);
        double Volume(Shape s) => MassProps.Compute((BrepShape)s).Volume;
        double whole = Volume(body), under = Volume(column);
        if (!(under > 0) || Math.Abs(Volume(k.Boolean(BooleanOp.Intersect, column, new Shape[] { body })) - under) > 1e-8 * under) return null;

        // The tools run on past the face's corners and through its far walls: there must be nothing of the body for
        // them to find there. In the box that holds all the tools, from the face down one radius, the body must be
        // the column and no more.
        double lowX = double.MaxValue, highX = double.MinValue, lowY = double.MaxValue, highY = double.MinValue;
        foreach (var tool in tools)
        {
            var box = Brep.Bounds.Of((BrepShape)tool);
            foreach (double x in new[] { box.Min.X, box.Max.X })
                foreach (double y in new[] { box.Min.Y, box.Max.Y })
                    foreach (double z in new[] { box.Min.Z, box.Max.Z })
                    {
                        var at = Flat(new Vec3d(x, y, z));
                        lowX = Math.Min(lowX, at.X); highX = Math.Max(highX, at.X); lowY = Math.Min(lowY, at.Y); highY = Math.Max(highY, at.Y);
                    }
        }
        var slab = k.Box(new Frame3d(origin + frame.XDir * lowX + frame.YDir * lowY - up * r, frame.XDir, frame.YDir), highX - lowX, highY - lowY, r);
        if (Math.Abs(Volume(k.Boolean(BooleanOp.Intersect, body, new[] { slab })) - under) > 1e-8 * under) return null;

        // Taken together, or one after another in one order or another: what is left is the same body whichever
        // way, but the cuts the Boolean has to work out on the way are not, and near a tip several curves leave one
        // point almost in one direction, which it does not always get through. The first way that comes out whole
        // is taken.
        var rings = tools.Where((_, i) => outline[i].Edge.Curve is Ellipse3).ToList();
        var prisms = tools.Where((_, i) => outline[i].Edge.Curve is Line3).ToList();
        BrepShape? made = null;
        foreach (var order in new[] { null, rings.Concat(prisms).ToList(), prisms.Concat(rings).ToList(), Enumerable.Reverse(tools).ToList() })
        {
            try
            {
                var tried = body;
                if (order == null) tried = (BrepShape)k.Boolean(BooleanOp.Subtract, body, tools);
                else foreach (var tool in order) tried = (BrepShape)k.Boolean(BooleanOp.Subtract, tried, new[] { tool });
                if (tried.Solids.Count == 1 && Volume(tried) < whole) { made = tried; break; }
            }
            catch (KernelException) { }
        }
        // Not through on the body itself: the same on a small piece of it. The Boolean judges what is inside what by
        // the size of the bodies it is given, and a round that is small beside the whole body leaves pieces too
        // small for it to judge. So the column under the face, two radii deep, is taken out of the body with its
        // slab, rounded on its own (it is the size of the face, not of the body), and put back.
        if (made == null)
        {
            var deep = (BrepShape)k.Extrude(new PlanarProfile(frame, new Region2d(new Loop2d(drawn.ToArray()))), -2 * r, 0);
            double deepVolume = Volume(deep);
            var deepSlab = k.Box(new Frame3d(origin + frame.XDir * lowX + frame.YDir * lowY - up * (2 * r), frame.XDir, frame.YDir), highX - lowX, highY - lowY, 2 * r);
            if (Math.Abs(Volume(k.Boolean(BooleanOp.Intersect, body, new[] { deepSlab })) - deepVolume) > 1e-8 * deepVolume) return null;
            BrepShape? local = null;
            foreach (var order in new[] { null, rings.Concat(prisms).ToList(), prisms.Concat(rings).ToList(), Enumerable.Reverse(tools).ToList() })
            {
                try
                {
                    var tried = deep;
                    if (order == null) tried = (BrepShape)k.Boolean(BooleanOp.Subtract, deep, tools);
                    else foreach (var tool in order) tried = (BrepShape)k.Boolean(BooleanOp.Subtract, tried, new[] { tool });
                    if (tried.Solids.Count == 1 && Volume(tried) < deepVolume) { local = tried; break; }
                }
                catch (KernelException) { }
            }
            if (local == null) return null;
            var rest = k.Boolean(BooleanOp.Subtract, body, new[] { deepSlab });
            var joined = (BrepShape)k.Boolean(BooleanOp.Union, rest, new Shape[] { local });
            // Put back, the body is what it was less what the tools took from the column.
            if (joined.Solids.Count != 1 || Math.Abs(Volume(joined) - (whole - (deepVolume - Volume(local)))) > 1e-8 * whole) return null;
            made = joined;
        }
        return made;
    }
}
