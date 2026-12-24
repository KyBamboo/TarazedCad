// Hollowing a round post that has parts joined onto its side (stage 3, after Retarget and ThinWalls).
//
// A shell is the body less a copy of itself with every face moved in by the wall. Moving the faces in works while
// the body keeps its make-up: the same faces meeting along the same edges. An igloo does not keep it. Its body is
// a post with a domed top and a block (the entrance) run into its side, the block's top higher than where the dome
// begins. Hollowed with a thin wall, the inside of the block's top still runs into the inside of the dome, as
// outside. From a wall of 17.38 mm on it does not: it has come down below where the dome begins and ends on the
// post's side instead. From 26.29 on the block is too narrow to have an inside at all, and the hollow is the post's
// alone. Each of those is a different make-up, and none of them is the body's.
//
// What the hollow is does not change at any of those walls, if it is said part by part: the inside of the post
// (its faces moved in), together with the inside of the block (its faces moved in, and carried on into the post as
// far as they go). Where the two insides run into each other is wherever it turns out to be. That is how it is
// made here:
//
// 1. The wall is a round cylinder among the body's faces with the body inside it. Everything outside that
//    cylinder, taken whole and endless, is cut off: those are the parts joined on, each ending in a face on the
//    cylinder where it was cut.
// 2. The post without its parts is the body's cross-section through the axis, on a side where no part is in the
//    way, turned once round the axis. (It has to lie wholly in the body, or that side had something in the way,
//    and another side is tried.) So it has whatever the post has above and below the cylinder: a dome, a cone, a
//    flat top.
// 3. The post's inside is its faces moved in, as for any body.
// 4. Each part's inside is its faces moved in, but for the face where it was cut off: that one is moved the other
//    way, towards the axis, by more than the wall, so that the part's inside reaches through the post's wall into
//    the post's inside. A part with thin walls has them left solid; one that is thin all over has no inside.
//    How far the cut face is moved does not matter so long as it ends up inside the post's inside all over, and
//    that is checked: nothing of it may show when the post's inside is taken away from the part's.
// 5. A part may reach in past the cylinder above or below it (the block's top where it lies over the dome's
//    shoulder). That bit is neither outside the cylinder nor in the post without its parts; it is covered because
//    the part's faces are carried on inward. It is checked that there is nothing else of the kind: the post
//    together with the parts carried on inward must be the body.
// 6. The hollow is the insides together. Every corner of its mesh must be at least the wall from the body's skin,
//    as in ThinWalls, and the body less the hollow must draw closed.
//
// The joints come out as they do when faces are moved: sharp. In the inside corner where a part meets the post the
// two insides are each carried on until they meet, so the wall is thicker there than elsewhere, never thinner.
//
// The same along a flat face (v81). Two blocks set side by side, one taller and narrower than the other: where
// the taller one's side stands on the lower one's top, four faces meet in one corner, and two of them lie in one
// plane and look opposite ways. Moved in, those two part, and the corner is no corner any more. A boss on a
// plate, a step, an L are the same kind of body: something stands on a flat face. There the cut is the face's
// plane. What lies behind the plane is the one piece, whole across the plane where the other stood on it (so its
// face there is moved in like any face); what stands in front of the plane are the parts, each with a face where
// it was cut off, which is moved the other way, into the first piece, by the wall and a share of that piece's
// depth. No turning is needed and nothing is left over. Any flat face of the body that has some of the body in
// front of its plane will do as the cut; they are tried largest first, and the first that comes out is taken.
//
// A piece that cannot be hollowed by moving its faces in is itself taken apart the same way (two deep at most,
// and no more than a set number of cuts in all, so that a body this is not for is given up on soon), and failing
// that has its thin walls left solid (ThinWalls).
//
// Not covered: parts joined onto a dome only, a round wall that is a hole's (the body outside the cylinder), a
// post that is not the same all the way round apart from its parts. Those are refused, and the refusal that sent
// the shell here stands.

using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

internal static class JoinedOn
{
    private static KernelException NotYet(string what) => new($"The Tarazed kernel cannot make this shell yet: {what}.");

    /// <summary>How much taking apart is still allowed: cuts in all, and how deep a piece of a piece may go.</summary>
    internal sealed class Budget
    {
        public int Cuts = 14;
        public int Depth;
        public const int Deepest = 2;
        /// <summary>
        /// How many pieces could not be hollowed with their thin walls left solid either (v197): one count for the
        /// whole shell, kept by every budget made from this one. Each such try cuts layers out of a body whose faces have
        /// already refused to move, up to twenty seconds of following curves, and where it fails for one way of taking the
        /// body apart it fails for the others: some forty tries of it, 19 minutes, before the refusal was given.
        /// (A count and not a clock, so that what is made does not go by how quick the computer is.)
        /// </summary>
        public int[] Failed = new int[1];
        public const int FailedMost = 3;
    }

    /// <summary>The body hollowed part by part (see the top of this file), or a <see cref="KernelException"/> where it is not a body with parts joined onto a round wall or a flat face, or a step does not come out.</summary>
    public static BrepShape Shell(BrepKernel k, BrepShape body, IReadOnlyList<Face> open, double thickness)
    {
        double size = Bounds.Of(body).Size.Length;
        var hollow = Apart(k, body, open, thickness, null, new Budget());

        // Every corner of the hollow's mesh at least the wall from the body's skin (but for the faces opened),
        // as in ThinWalls; and the body less the hollow has to draw closed.
        var kept = new ProximitySet();
        var skin = k.MeshToJudge(body, TessellationOptions.Default);
        var faces = body.Faces.ToList();
        for (int t = 0; t < skin.TriangleCount; t++)
        {
            int f = skin.TriangleFace[t];
            if (f >= 0 && f < faces.Count && open.Any(o => ReferenceEquals(o, faces[f]))) continue;
            var (a, b, c) = skin.Triangle(t);
            kept.AddTriangle(a, b, c, f);
        }
        double atLeast = thickness - 4 * TessellationOptions.Default.LinearDeflection - 1e-6 * (1 + size);
        if (kept.Count > 0)
            foreach (var p in k.MeshToJudge(hollow, TessellationOptions.Default).Positions)
                if (kept.Closest(p)!.Value.Distance < atLeast) throw NotYet("hollowed part by part, the wall came out too thin somewhere");
        var made = (BrepShape)k.Boolean(BooleanOp.Subtract, body, new[] { hollow });
        if (!ThinWalls.DrawsClosed(k.MeshToJudge(made, TessellationOptions.Default))) throw NotYet("hollowed part by part, the body did not come out closed");
        return made;
    }

    /// <summary>
    /// What a shell cuts out of a body, made part by part: along a round wall the body is inside of, or failing
    /// that along a flat face with some of the body in front of it.
    /// </summary>
    /// <param name="outBy">How far each face to be opened is moved outward where that is not the thickness (the cut faces of a piece that is itself being taken apart); null for none.</param>
    internal static BrepShape Apart(BrepKernel k, BrepShape body, IReadOnlyList<Face> open, double thickness, IReadOnlyDictionary<Face, double>? outBy, Budget budget)
    {
        double size = Bounds.Of(body).Size.Length, fine = 1e-7 * (1 + size);
        var opened = new HashSet<Face>(open, ReferenceEqualityComparer.Instance);
        KernelException? last = null;
        // (Of several cuts that did not do, the one that got furthest speaks.)
        void Said(KernelException e) { if (last == null || last.Message.Contains("nothing is joined onto")) last = e; }

        // Each round cylinder the body is inside of, once.
        var tried = new List<CylinderSurface>();
        foreach (var face in body.Faces)
        {
            if (opened.Contains(face) || face.Surface is not CylinderSurface wall || !wall.TryRound(out var axis, out double radius)) continue;
            if (tried.Any(x => Same(x, wall, fine))) continue;
            tried.Add(wall);
            var uv = face.Loops[0].Coedges[0].UvStart;
            var away = wall.At(uv.X, uv.Y) - wall.O;
            away -= axis * Vec3d.Dot(away, axis);
            // (A hole's wall: the body is outside it.)
            if (Vec3d.Dot(face.Outward(uv.X, uv.Y), away) <= 0) continue;
            if (!(thickness < radius)) continue;
            // (A post's side goes more than half way round it. A round on an edge is a cylinder too, a quarter of
            // one: not looked at, or every round of every body would be cut along and turned before it was found
            // not to be a post.)
            double low = double.MaxValue, high = double.MinValue;
            foreach (var l in face.Loops)
                foreach (var (a, b) in PlaneSplit.Polygon(l)) { low = Math.Min(low, Math.Min(a.X, b.X)); high = Math.Max(high, Math.Max(a.X, b.X)); }
            if (!(high - low > Math.PI)) continue;
            if (budget.Cuts-- <= 0) break;
            try { return Round(k, body, open, outBy, thickness, wall, axis, radius, size, fine, budget); }
            catch (KernelException e) { Said(e); }
        }

        // Each flat face's plane, the largest face first, once.
        var planes = new List<(Vec3d N, double D)>();
        foreach (var face in body.Faces.Where(f => f.Surface is PlaneSurface && !opened.Contains(f)).OrderByDescending(Area))
        {
            var (n, d) = Plane(face);
            if (planes.Any(x => Vec3d.Dot(x.N, n) > 1 - 1e-12 && Math.Abs(x.D - d) <= fine)) continue;
            planes.Add((n, d));
            // (Nothing of the body in front of it: no cut to make, and none counted.)
            if (!body.Edges().Any(e => Vec3d.Dot(e.V0.P, n) - d > fine || (e.Curve != null && Vec3d.Dot(e.At(0.5 * (e.T0 + e.T1)), n) - d > fine))) continue;
            if (budget.Cuts-- <= 0) break;
            try { return Flat(k, body, open, outBy, thickness, n, d, fine, budget); }
            catch (KernelException e) { Said(e); }
        }
        throw last ?? NotYet("the body is not one with parts joined onto a round wall or a flat face");
    }

    /// <summary>A flat face's plane: the way it looks, and how far along that it lies.</summary>
    private static (Vec3d N, double D) Plane(Face face)
    {
        var plane = (PlaneSurface)face.Surface;
        var n = Vec3d.Cross(plane.X, plane.Y).Normalized();
        if (!face.Sense) n = -n;
        return (n, Vec3d.Dot(n, plane.O));
    }

    /// <summary>A flat face's size, near enough to put the faces in order: the area inside its outer outline as drawn in the plane.</summary>
    private static double Area(Face face)
    {
        double twice = 0;
        foreach (var (a, b) in PlaneSplit.Polygon(face.Loops[0])) twice += a.X * b.Y - b.X * a.Y;
        return Math.Abs(twice);
    }

    /// <summary>
    /// The faces of a piece that lie on a face of the body that is to be opened (the same surface, looking the
    /// same way), with how far each goes out where that is not the thickness.
    /// </summary>
    private static (List<Face> Open, Dictionary<Face, double> OutBy) Carried(BrepShape piece, IReadOnlyList<Face> open, IReadOnlyDictionary<Face, double>? outBy, double fine)
    {
        var faces = new List<Face>();
        var far = new Dictionary<Face, double>(ReferenceEqualityComparer.Instance);
        foreach (var f in piece.Faces)
            foreach (var o in open)
            {
                if (!Same(o.Surface, f.Surface, fine)) continue;
                if (f.Surface is PlaneSurface && Vec3d.Dot(Plane(o).N, Plane(f).N) < 0) continue;
                faces.Add(f);
                if (outBy != null && outBy.TryGetValue(o, out double d)) far[f] = d;
                break;
            }
        return (faces, far);
    }

    /// <summary>One piece's inside: its faces moved in, the cut faces among those to be opened moved out as far as said; a piece that will not go that way is taken apart in its turn.</summary>
    private static BrepShape Piece(BrepKernel k, BrepShape piece, List<Face> open, Dictionary<Face, double> outBy, double thickness, Budget budget) =>
        k.Inside(piece, open, thickness, outBy, new Budget { Cuts = budget.Cuts, Depth = budget.Depth + 1, Failed = budget.Failed }, spent => budget.Cuts = spent);

    private static BrepShape Flat(BrepKernel k, BrepShape body, IReadOnlyList<Face> open, IReadOnlyDictionary<Face, double>? outBy, double thickness, Vec3d n, double d, double fine, Budget budget)
    {
        var (front, behind) = k.Split(body, new Plane3d(n * d, n));
        if (front == null || behind is not BrepShape under) throw NotYet("nothing is joined onto the flat face");
        // How deep the piece behind the plane goes: its cut-off parts' insides are carried in a share of that.
        double depth = 0;
        foreach (var e in under.Edges()) depth = Math.Max(depth, d - Vec3d.Dot(e.V0.P, n));
        if (!(depth > 2 * thickness)) throw NotYet("what lies behind the flat face is too thin to have an inside");

        var (underOpen, underOut) = Carried(under, open, outBy, fine);
       
        var inside = Piece(k, under, underOpen, underOut, thickness, budget);
       

        var insides = new List<BrepShape>();
        foreach (BrepShape part in k.Solids(front))
        {
            var cut = part.Faces.Where(f => f.Surface is PlaneSurface && Vec3d.Dot(Plane(f).N, n) < -1 + 1e-12 && Math.Abs(Plane(f).D + d) <= fine).ToList();
            if (cut.Count == 0) throw NotYet("a piece of the body in front of the flat face is not joined onto it");
            var (others, far) = Carried(part, open, outBy, fine);
            others.RemoveAll(cut.Contains);
            bool done = false;
            KernelException? why = null;
            foreach (double share in new[] { 0.5, 0.25, 0.75, 0.1 })
            {
                double into = thickness + share * (depth - 2 * thickness);
                var outNow = new Dictionary<Face, double>(far, ReferenceEqualityComparer.Instance);
                foreach (var f in cut) outNow[f] = into;
                try
                {
                    BrepShape? own;
                    try { own = Piece(k, part, others.Concat(cut).ToList(), outNow, thickness, budget); }
                    // (Thin all over: no inside, and nothing to check.)
                    catch (KernelException e) when (e.Message.StartsWith("Shell:")) { own = null; }
                    if (own != null)
                    {
                        // Its end must be inside the first piece's inside all over: nothing of the moved cut face
                        // left when that inside is taken away.
                        BrepShape? shows = null;
                        try { shows = (BrepShape)k.Boolean(BooleanOp.Subtract, own, new[] { inside }); }
                        catch (KernelException e) when (e.Message.Contains("got nothing out of")) { }
                        if (shows != null && shows.Faces.Any(f => f.Surface is PlaneSurface flat && Math.Abs(Vec3d.Dot(Plane(f).N, n)) > 1 - 1e-12 && Math.Abs(Vec3d.Dot(flat.O, n) - (d - into)) <= fine))
                        { why = NotYet("a part's inside does not reach the inside of what it stands on"); continue; }
                        insides.Add(own);
                    }
                    done = true;
                    break;
                }
                catch (KernelException e) { why = e; }
            }
            if (!done) throw why ?? NotYet("a part's inside could not be made");
        }
        return insides.Count == 0 ? inside : (BrepShape)k.Boolean(BooleanOp.Union, inside, insides);
    }

    private static BrepShape Round(BrepKernel k, BrepShape body, IReadOnlyList<Face> open, IReadOnlyDictionary<Face, double>? outBy, double thickness, CylinderSurface wall, Vec3d axis, double radius, double size, double fine, Budget budget)
    {
        // Two directions square to the axis and to each other; the axis as a line through a point of it.
        var x = Vec3d.Cross(axis, Math.Abs(axis.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY).Normalized();
        var y = Vec3d.Cross(axis, x);
        var on = wall.O;

        // 1. The parts: all of the body outside the cylinder.
        var within = k.Cylinder(new Frame3d(on - axis * (2 * size), x, y), radius, 4 * size);
        List<BrepShape> parts;
        try { parts = k.Solids(k.Boolean(BooleanOp.Subtract, body, new[] { within })).Cast<BrepShape>().ToList(); }
        catch (KernelException) { parts = new(); }
        if (parts.Count == 0) throw NotYet("nothing is joined onto the round wall");
        double whole = k.MassProperties(body).Volume;

        // 2. The post without them: the cross-section on a side where no part is, turned round the axis. The side
        // right across from the parts first, then round from there.
        var middle = Vec3d.Zero;
        foreach (var part in parts) middle += k.MassProperties(part).Centroid / parts.Count;
        var towards = middle - on;
        towards -= axis * Vec3d.Dot(towards, axis);
        towards = towards.Length > fine ? towards.Normalized() : x;
        BrepShape? post = null;
        foreach (double turn in new[] { 180.0, 135, 225, 90, 270, 45, 315 })
        {
            var d = Mat4d.RotateAbout(Vec3d.Zero, axis, MathX.Rad(turn)).TransformVector(towards).Normalized();
            try
            {
                if (Section(k, body, on, axis, d, fine) is not { } turned) continue;
                // (Wholly in the body: what it has in common with the body is all of it.)
                double all = k.MassProperties(turned).Volume;
                if (!(all > 1e-9 * whole) || Math.Abs(k.MassProperties(k.Boolean(BooleanOp.Intersect, turned, new[] { body })).Volume - all) > 1e-9 * (all + whole)) continue;
                post = turned;
                break;
            }
            catch (KernelException) { }
        }
        if (post == null) throw NotYet("the post without the parts joined onto it could not be made out");

        // 3. The post's inside.
        var (postOpen, postOut) = Carried(post, open, outBy, fine);
        var inside = Piece(k, post, postOpen, postOut, thickness, budget);

        // 4. Each part's inside, reaching into the post's.
        var insides = new List<BrepShape>();
        foreach (var part in parts)
        {
            var cut = part.Faces.Where(f => Same(f.Surface, wall, fine)).ToList();
            if (cut.Count == 0) throw NotYet("a piece of the body outside the round wall is not joined onto it");
            var (others, farther) = Carried(part, open, outBy, fine);
            others.RemoveAll(cut.Contains);
            bool done = false;
            KernelException? why = null;
            // How far in the cut face goes: the wall and a share of what is left to the axis.
            foreach (double share in new[] { 0.5, 0.25, 0.75, 0.12, 0.9 })
            {
                double far = thickness + share * (radius - thickness);
                var outNow = new Dictionary<Face, double>(farther, ReferenceEqualityComparer.Instance);
                foreach (var f in cut) outNow[f] = far;
                try
                {
                    BrepShape? own;
                    try { own = Piece(k, part, others.Concat(cut).ToList(), outNow, thickness, budget); }
                    // (Thin all over: no inside, and nothing to check.)
                    catch (KernelException e) when (e.Message.StartsWith("Shell:")) { own = null; }
                    if (own != null)
                    {
                        // Its end must be inside the post's inside all over: nothing of the moved cut face left
                        // when the post's inside is taken away.
                        BrepShape? shows = null;
                        try { shows = (BrepShape)k.Boolean(BooleanOp.Subtract, own, new[] { inside }); }
                        catch (KernelException e) when (e.Message.Contains("got nothing out of")) { }
                        if (shows != null && shows.Faces.Any(f => f.Surface is CylinderSurface c && c.TryRound(out var a, out double r) && Math.Abs(r - (radius - far)) <= fine
                                && Vec3d.Cross(a, axis).Length <= 1e-9 && Vec3d.Cross(c.O - on, axis).Length <= fine))
                        { why = NotYet("a part's inside does not reach the post's"); continue; }
                        insides.Add(own);
                    }
                    done = true;
                    break;
                }
                catch (KernelException e) { why = e; }
            }
            if (!done) throw why ?? NotYet("a part's inside could not be made");
        }

        // 5. What the body has inside the cylinder besides the post must lie in the parts as carried on. There is
        // nothing of the kind where the post and the parts as cut off make up the body between them. Where there
        // is, each part is carried on inward as it is (its cut face moved in as far as it will go; not as far as
        // its inside's was: the part is wider than its inside, and its sides miss a cylinder that its inside's
        // sides still meet), and the post with the parts so carried on must be the body.
        double pieces = k.MassProperties(post).Volume + parts.Sum(part => k.MassProperties(part).Volume);
        if (Math.Abs(pieces - whole) > 1e-7 * whole)
        {
            var carried = new List<BrepShape>();
            foreach (var part in parts)
                foreach (double share in new[] { 0.6, 0.4, 0.25, 0.15, 0.08, 0.04 })
                    try
                    {
                        var moved = new Dictionary<Face, Surface>(ReferenceEqualityComparer.Instance);
                        foreach (var f in part.Faces.Where(f => Same(f.Surface, wall, fine))) moved[f] = Retarget.Grown(f, share * radius * (f.Sense ? 1 : -1));
                        carried.Add(Retarget.Run(k, part, moved));
                        break;
                    }
                    catch (KernelException) { }
            if (carried.Count < parts.Count || Math.Abs(k.MassProperties(k.Boolean(BooleanOp.Union, post, carried)).Volume - whole) > 1e-7 * whole)
                throw NotYet("something stands on the post that is not part of what is joined onto its side");
        }

        // 6. All the insides together.
        return insides.Count == 0 ? inside : (BrepShape)k.Boolean(BooleanOp.Union, inside, insides);
    }

    /// <summary>
    /// The body's cross-section in the half-plane from the axis towards a direction, turned once round the axis;
    /// null where the body has nothing there.
    /// </summary>
    private static BrepShape? Section(BrepKernel k, BrepShape body, Vec3d on, Vec3d axis, Vec3d towards, double fine)
    {
        // The quarter of the body between the half-plane and the one square to it: its flat face in the half-plane's
        // own plane is the cross-section.
        var square = Vec3d.Cross(axis, towards).Normalized();
        if (k.Split(body, new Plane3d(on, square)).Positive is not { } half) return null;
        if (k.Split(half, new Plane3d(on, towards)).Positive is not BrepShape quarter) return null;
        var faces = quarter.Faces.ToList();
        var turned = new List<Shape>();
        for (int i = 0; i < faces.Count; i++)
        {
            if (faces[i].Surface is not PlaneSurface plane || Vec3d.Cross(Vec3d.Cross(plane.X, plane.Y).Normalized(), square).Length > 1e-9) continue;
            if (faces[i].Loops.SelectMany(l => l.Coedges).Any(c => Math.Abs(Vec3d.Dot(c.Start.P - on, square)) > fine)) continue;
            turned.Add(k.Revolve(k.FaceProfile(quarter, i), new Axis3d(on, axis), MathX.TwoPi));
        }
        if (turned.Count == 0) return null;
        return (BrepShape)(turned.Count == 1 ? turned[0] : k.Boolean(BooleanOp.Union, turned[0], turned.Skip(1).ToList()));
    }

    /// <summary>Whether two surfaces are the same plane, round cylinder or ball (which is all that is asked here).</summary>
    private static bool Same(Surface a, Surface b, double fine)
    {
        switch (a, b)
        {
            case (PlaneSurface p, PlaneSurface q):
                {
                    Vec3d n = Vec3d.Cross(p.X, p.Y).Normalized(), m = Vec3d.Cross(q.X, q.Y).Normalized();
                    return Vec3d.Cross(n, m).Length <= 1e-9 && Math.Abs(Vec3d.Dot(q.O - p.O, n)) <= fine;
                }
            case (CylinderSurface p, CylinderSurface q):
                return p.TryRound(out var pa, out double pr) && q.TryRound(out var qa, out double qr) && Math.Abs(pr - qr) <= fine
                    && Vec3d.Cross(pa, qa).Length <= 1e-9 && Vec3d.Cross(q.O - p.O, pa).Length <= fine;
            case (SphereSurface p, SphereSurface q):
                return p.TryRound(out double sr) && q.TryRound(out double tr) && Math.Abs(sr - tr) <= fine && Vec3d.Distance(p.O, q.O) <= fine;
            default:
                return false;
        }
    }
}
